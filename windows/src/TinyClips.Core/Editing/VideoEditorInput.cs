using System.Runtime.InteropServices;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;
using Vortice.MediaFoundation;
using Vortice.WIC;

namespace TinyClips.Core.Editing;

/// <summary>Source-clock inputs for the trimmer's frame and selection commands. No capture or output routing.</summary>
public static class VideoEditorInput
{
    private const string ShorterSelection = "Select 30 seconds or less to make a GIF.";

    public static void RequirePermanentOutput(string path)
    {
        var directory = StudioExportTarget.ResolvePath(TinyClipsTemporaryFiles.DirectoryPath);
        if (StudioExportTarget.ResolvePath(path).StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a folder outside Tiny Clips temporary storage.");
    }

    public static string? SelectionProblem(double start, double end, double duration)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end) || !double.IsFinite(duration) ||
            start < 0 || end <= start || end > duration)
            return "Set In before Out within the recording to make a GIF.";
        return end > start + 30 ? ShorterSelection : null;
    }

    internal static (TimeSpan Duration, TimeSpan[] Starts, TimeSpan[] SourceTimes) Schedule(
        double start, double end, double duration, double framesPerSecond)
    {
        if (SelectionProblem(start, end, duration) is { } reason) throw new ArgumentException(reason);
        if (!double.IsFinite(framesPerSecond) || framesPerSecond < 1)
            throw new ArgumentOutOfRangeException(nameof(framesPerSecond));

        var length = StudioRenderingMath.SecondsToMfTicks(end - start);
        if (length <= 0) throw new ArgumentException("The selection is shorter than one media tick.");
        var first = (decimal)start * TimeSpan.TicksPerSecond;
        var rate = Math.Min(framesPerSecond, 30);
        var starts = new List<TimeSpan>();
        var sourceTimes = new List<TimeSpan>();
        // Exclude one-bit addition noise at Out before converting to ticks. Round down only
        // after adding In so a fractional source position can't advance to the next picture.
        var cutoff = Math.BitDecrement(end);
        for (int i = 0; i == 0 || start + i / rate < cutoff; i++)
        {
            var ticks = i * TimeSpan.TicksPerSecond / (decimal)rate;
            if (ticks >= length) break;
            if (i == GifCapacity.MaxFrames) throw new ArgumentException(ShorterSelection);
            starts.Add(TimeSpan.FromTicks((long)ticks));
            sourceTimes.Add(TimeSpan.FromTicks((long)(first + ticks)));
        }
        return (TimeSpan.FromTicks(length), starts.ToArray(), sourceTimes.ToArray());
    }

    public static Task<CapturedFrame> ReadFrameAsync(StudioMediaFileIdentity identity, TimeSpan position,
        CancellationToken token) => Task.Run(() =>
    {
        using var reader = new Reader(identity, int.MaxValue, token);
        return reader.Read(position, token);
    }, token);

    public static async Task<ScreenshotTemporaryFileLease> PrepareAnnotationAsync(StudioMediaFileIdentity identity,
        TimeSpan position, ScreenshotTemporaryFileStore files, CancellationToken token)
    {
        var frame = await ReadFrameAsync(identity, position, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await PrepareAnnotationAsync(frame, files, token).ConfigureAwait(false);
    }

    /// <summary>A frame another editor already has, as an unsaved screenshot for the screenshot editor.</summary>
    public static async Task<ScreenshotTemporaryFileLease> PrepareAnnotationAsync(CapturedFrame frame,
        ScreenshotTemporaryFileStore files, CancellationToken token)
    {
        var png = await ScreenshotService.EncodeAsync(frame, ImageFormat.Png, 100, 1).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await PrepareAnnotationAsync(png, files, token).ConfigureAwait(false);
    }

    /// <summary>A PNG another editor drew, as an unsaved screenshot for the screenshot editor.</summary>
    public static async Task<ScreenshotTemporaryFileLease> PrepareAnnotationAsync(byte[] png,
        ScreenshotTemporaryFileStore files, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(png);
        var lease = files.Reserve("png");
        try
        {
            await using var output = files.OpenNewFile(lease);
            await output.WriteAsync(png, token).ConfigureAwait(false);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public static Task<GifEditorSource> PrepareGifAsync(StudioMediaFileIdentity identity,
        double start, double end, double duration, double framesPerSecond, int maxWidth, CancellationToken token)
    {
        var schedule = Schedule(start, end, duration, framesPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWidth);
        return Task.Run(() =>
        {
            var reader = new Reader(identity, maxWidth, token);
            try
            {
                // Prime the decoder before handing off: a broken video is a retryable trimmer error.
                reader.Prime(schedule.SourceTimes[0], token);
                return GifEditorSource.FromVideo(reader.Width, reader.Height, schedule.Starts, schedule.Duration,
                    "Video selection.gif", (index, cancellation) => new ValueTask<CapturedFrame>(Task.Run(
                        () => reader.Read(schedule.SourceTimes[index], cancellation), cancellation)), reader);
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }, token);
    }

    // GifEditorSource serializes reads and drains the last one before releasing the decoder.
    // The same Media Foundation cursor as Studio keeps current/next PTS, crops decoder padding,
    // and applies track rotation once. No Studio project, composition, or audio reader is involved.
    private sealed class Reader : IDisposable, IAsyncDisposable
    {
        private readonly FileStream _file;
        private readonly StudioMediaFoundation.Scope _foundation;
        private readonly StudioGraphicsDevice _graphics;
        private readonly IMFDXGIDeviceManager? _manager;
        private readonly StudioVideoSource _video;
        private readonly int _maxWidth;

        public int Width => Math.Min(_maxWidth, _video.Width);
        public int Height => Math.Max(1, (int)Math.Round((double)_video.Height * Width / _video.Width));

        public Reader(StudioMediaFileIdentity identity, int maxWidth, CancellationToken token)
        {
            _maxWidth = maxWidth;
            _file = StudioMediaFileIdentity.Open(identity.Path, out var current);
            try
            {
                if (current != identity) throw new IOException("The recording changed. Reopen it and try again.");
                token.ThrowIfCancellationRequested();
                _foundation = StudioMediaFoundation.Startup();
                _graphics = StudioGraphicsDevice.Create();
                if (!_graphics.IsSoftware && _graphics.VideoSupport)
                {
                    _manager = MediaFactory.MFCreateDXGIDeviceManager();
                    _manager.ResetDevice(_graphics.Device).CheckError();
                }
                _video = StudioVideoSource.Open(current.Path, "recording", _graphics, _manager);
                if (_video.Width <= 0 || _video.Height <= 0 || (long)_video.Width * _video.Height > Array.MaxLength / 4)
                    throw new InvalidDataException("The video frame is empty or too large.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public StudioGpuVideoFrame Prime(TimeSpan position, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var frame = _video.GetFrame(position.Ticks, token);
            // Studio encodes PTS + 1 in the texture stamp and otherwise holds the first frame before its PTS.
            if (frame.Stamp - 1 > position.Ticks)
                throw new InvalidDataException("The video has no picture at the selected time.");
            token.ThrowIfCancellationRequested();
            return frame;
        }

        public CapturedFrame Read(TimeSpan position, CancellationToken token)
        {
            var frame = Prime(position, token);
            byte[] pixels;
            lock (_graphics.Gate)
                pixels = _graphics.ReadTexture(frame.Texture, frame.Subresource);
            // MF's RGB32 has an unused fourth byte; the editors require opaque premultiplied BGRA.
            foreach (ref var pixel in MemoryMarshal.Cast<byte, uint>(pixels)) pixel |= 0xff000000;
            token.ThrowIfCancellationRequested();
            if (Width == frame.Width) return new(pixels, frame.Width, frame.Height);

            using var factory = new IWICImagingFactory();
            using var bitmap = factory.CreateBitmapFromMemory((uint)frame.Width, (uint)frame.Height,
                PixelFormat.Format32bppPBGRA, pixels, (uint)frame.Width * 4);
            using var scaler = factory.CreateBitmapScaler();
            scaler.Initialize(bitmap, (uint)Width, (uint)Height, BitmapInterpolationMode.Fant);
            var scaled = new byte[checked(Width * Height * 4)];
            scaler.CopyPixels((uint)Width * 4, scaled);
            return new(scaled, Width, Height);
        }

        public ValueTask DisposeAsync() => new(Task.Run(Dispose));

        public void Dispose()
        {
            _video?.Dispose();
            _manager?.Dispose();
            _graphics?.Dispose();
            _foundation?.Dispose();
            _file.Dispose();
        }
    }
}
