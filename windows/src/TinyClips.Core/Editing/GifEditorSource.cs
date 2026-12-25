using System.Buffers.Binary;
using System.Runtime.InteropServices;
using TinyClips.Core.Capture;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace TinyClips.Core.Editing;

/// <summary>Where a GIF editor's selection came from, and so where closing the editor returns.</summary>
public enum GifSelectionOrigin
{
    Video,
    Studio,
}

/// <summary>
/// One immutable editor input. A video producer supplies indexed, replayable, upright premultiplied
/// BGRA frames, relative to the selection, and transfers its lease on acceptance. No video URL,
/// audio, speed or video completion callback crosses this boundary.
/// </summary>
public sealed class GifEditorSource : IAsyncDisposable
{
    private readonly Func<int, CancellationToken, ValueTask<CapturedFrame>>? _read;
    private readonly IAsyncDisposable? _lifetime;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;
    internal GifFile? File { get; }
    public bool IsVideo => File is null;
    public GifSelectionOrigin Origin { get; }
    public string SuggestedName { get; }
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<TimeSpan> Starts { get; }
    public int Count => Starts.Count;
    public TimeSpan Duration { get; }

    private GifEditorSource(int width, int height, TimeSpan[] starts, TimeSpan duration, string suggestedName,
        GifFile? file, Func<int, CancellationToken, ValueTask<CapturedFrame>>? read, IAsyncDisposable? lifetime,
        GifSelectionOrigin origin = GifSelectionOrigin.Video)
    {
        if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue ||
            (long)width * height > Array.MaxLength / 4)
            throw new ArgumentException("The GIF canvas is too large or empty.");
        if (starts.Length == 0 || starts[0] != TimeSpan.Zero || starts[^1] >= duration ||
            starts.Zip(starts.Skip(1)).Any(pair => pair.First >= pair.Second))
            throw new ArgumentException("Frame times must start at zero and increase up to the selection end.");
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedName);
        Width = width;
        Height = height;
        Starts = Array.AsReadOnly(starts);
        Duration = duration;
        SuggestedName = Path.GetFileName(suggestedName);
        if (file is null && (string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(SuggestedName)) ||
            SuggestedName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Supply a valid GIF name.", nameof(suggestedName));
        File = file;
        _read = read;
        _lifetime = lifetime;
        Origin = origin;
    }

    public static GifEditorSource FromVideo(int width, int height, IReadOnlyList<TimeSpan> starts, TimeSpan duration,
        string suggestedName, Func<int, CancellationToken, ValueTask<CapturedFrame>> readFrameAsync, IAsyncDisposable lifetime,
        GifSelectionOrigin origin = GifSelectionOrigin.Video)
    {
        ArgumentNullException.ThrowIfNull(readFrameAsync);
        ArgumentNullException.ThrowIfNull(lifetime);
        return new(width, height, starts.ToArray(), duration, suggestedName, null, readFrameAsync, lifetime, origin);
    }

    public static async Task<GifEditorSource> OpenAsync(string path, CancellationToken token)
    {
        var bytes = await System.IO.File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        var file = GifFile.Parse(bytes, token);
        var starts = new TimeSpan[file.Frames.Length];
        var duration = TimeSpan.Zero;
        for (var i = 0; i < starts.Length; i++)
        {
            starts[i] = duration;
            duration += TimeSpan.FromMilliseconds(Math.Max(2, file.Frames[i].Delay ?? 10) * 10);
        }
        return new(file.Width, file.Height, starts, duration, path, file, null, null);
    }

    public GifFrameReader OpenReader() => new(File, ReadVideoAsync);

    private async ValueTask<CapturedFrame> ReadVideoAsync(int index, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var frame = await _read!(index, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (frame.Width != Width || frame.Height != Height || frame.BgraPixels.Length != Width * Height * 4)
                throw new InvalidDataException($"Video frame {index + 1} does not match the selected canvas.");
            return frame;
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            if (_lifetime is not null) await _lifetime.DisposeAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}

/// <summary>Read container metadata without letting a decoder normalize missing or very short delays.</summary>
internal sealed record GifFile(byte[] Bytes, int Width, int Height, uint Background, bool Loops, GifFile.Frame[] Frames)
{
    internal readonly record struct Frame(PixelRect Rect, int? Delay, int Disposal, bool Transparent);

    internal static GifFile Parse(byte[] bytes, CancellationToken token)
    {
        var offset = 0;
        ReadOnlySpan<byte> Take(int length)
        {
            if (length > bytes.Length - offset) throw new InvalidDataException("The GIF is incomplete.");
            offset += length;
            return bytes.AsSpan(offset - length, length);
        }
        int Byte() => Take(1)[0];
        int Word() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        void SkipPalette(int flags)
        {
            if ((flags & 128) != 0) Take(6 << (flags & 7));
        }

        var signature = Take(6);
        if (!signature.SequenceEqual("GIF89a"u8) && !signature.SequenceEqual("GIF87a"u8))
            throw new InvalidDataException("This file is not a GIF.");
        var width = Word();
        var height = Word();
        var flags = Byte();
        var color = Byte();
        Byte();
        SkipPalette(flags);
        uint background = 0;
        var entry = 13 + color * 3;
        if (entry + 3 <= offset)
            background = 0xff000000u | (uint)bytes[entry] << 16 | (uint)bytes[entry + 1] << 8 | bytes[entry + 2];

        var frames = new List<Frame>();
        var loops = false;
        int? delay = null;
        var control = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            switch (Byte())
            {
                case 0x3b when frames.Count > 0 && width > 0 && height > 0:
                    return new(bytes, width, height, background, loops, frames.ToArray());
                case 0x21:
                    var label = Byte();
                    if (label == 0xf9)
                    {
                        if (Byte() != 4) throw new InvalidDataException("Invalid GIF frame controls.");
                        control = Byte();
                        delay = Word();
                        Byte();
                    }
                    else if (label == 0xff)
                    {
                        var name = Take(Byte());
                        if (name.SequenceEqual("NETSCAPE2.0"u8) || name.SequenceEqual("ANIMEXTS1.0"u8))
                            loops = Take(Byte()).SequenceEqual("\u0001\0\0"u8);
                    }
                    break;
                case 0x2c:
                    var rect = new PixelRect(Word(), Word(), Word(), Word());
                    if (rect.Width == 0 || rect.Height == 0 || rect.X + rect.Width > width || rect.Y + rect.Height > height)
                        throw new InvalidDataException("A GIF frame lies outside the canvas.");
                    frames.Add(new Frame(rect, delay, control >> 2 & 7, (control & 1) != 0));
                    delay = null;
                    control = 0;
                    SkipPalette(Byte());
                    Byte(); // LZW minimum code size
                    break;
                default:
                    throw new InvalidDataException("Invalid GIF block or missing frames.");
            }
            int size;
            while ((size = Byte()) != 0)
            {
                token.ThrowIfCancellationRequested();
                Take(size);
            }
        }
    }
}

/// <summary>One cursor per preview or encode. Only the post-disposal canvas is retained.</summary>
public sealed class GifFrameReader : IDisposable
{
    private readonly GifFile? _file;
    private readonly Func<int, CancellationToken, ValueTask<CapturedFrame>>? _read;
    private IRandomAccessStream? _stream;
    private BitmapDecoder? _decoder;
    private byte[]? _canvas;
    private int _next;

    internal GifFrameReader(GifFile? file, Func<int, CancellationToken, ValueTask<CapturedFrame>>? read = null)
    {
        _file = file;
        _read = read;
    }

    public async ValueTask<CapturedFrame> ReadAsync(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_file is not { } file) return await _read!(index, token).ConfigureAwait(false);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Frames.Length);
        if (_decoder is null)
        {
            _stream = new MemoryStream(file.Bytes, writable: false).AsRandomAccessStream();
            _decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.GifDecoderId, _stream);
            if (_decoder.FrameCount != file.Frames.Length) throw new InvalidDataException("GIF frame count mismatch.");
        }

        // A seek can start at the last self-contained key frame, but not at a patch or a
        // restore-previous frame: the latter needs its predecessor even if it fills the screen.
        var full = new PixelRect(0, 0, file.Width, file.Height);
        if (index < _next)
        {
            _next = 0;
            _canvas = null;
        }
        for (var i = index; i > _next; i--)
        {
            var key = file.Frames[i];
            if (key.Rect == full && !key.Transparent && key.Disposal != 3)
            {
                _next = i;
                break;
            }
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            var info = file.Frames[_next];
            var rect = info.Rect;
            var frame = await _decoder.GetFrameAsync((uint)_next);
            var data = await frame.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
            token.ThrowIfCancellationRequested();
            var pixels = data.DetachPixelData();
            if (pixels.Length != checked(rect.Width * rect.Height * 4))
                throw new InvalidDataException($"Could not decode GIF frame {_next + 1}.");
            if (rect != full || info.Transparent)
            {
                var composite = _canvas?.ToArray() ?? new byte[checked(file.Width * file.Height * 4)];
                var destination = MemoryMarshal.Cast<byte, uint>(composite);
                if (_canvas is null && !file.Frames[0].Transparent) destination.Fill(file.Background);
                var patch = MemoryMarshal.Cast<byte, uint>(pixels);
                for (var y = 0; y < rect.Height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    var row = destination.Slice((rect.Y + y) * file.Width + rect.X, rect.Width);
                    for (var x = 0; x < rect.Width; x++)
                    {
                        var color = patch[y * rect.Width + x];
                        if (color >> 24 != 0) row[x] = color;
                    }
                }
                pixels = composite;
            }

            if (info.Disposal == 2)
            {
                _canvas = pixels.ToArray();
                var canvas = MemoryMarshal.Cast<byte, uint>(_canvas);
                for (var y = 0; y < rect.Height; y++)
                    canvas.Slice((rect.Y + y) * file.Width + rect.X, rect.Width).Fill(info.Transparent ? 0 : file.Background);
            }
            else if (info.Disposal != 3)
            {
                _canvas = pixels;
            }
            if (_next++ == index) return new CapturedFrame(pixels, file.Width, file.Height);
        }
    }

    public void Dispose() => _stream?.Dispose();
}
