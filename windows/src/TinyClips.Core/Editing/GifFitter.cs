using System.Runtime.InteropServices;
using SharpGen.Runtime.Win32;
using TinyClips.Core.Capture;
using Vortice.WIC;

namespace TinyClips.Core.Editing;

/// <summary>A decoded, verified GIF. Preview and publication share this private immutable payload.</summary>
public sealed class GifExport
{
    private readonly GifFile _file;
    public int Width => _file.Width;
    public int Height => _file.Height;
    public long ByteCount => _file.Bytes.LongLength;
    public IReadOnlyList<GifSample> Samples { get; }
    public GifFrameReader OpenReader() => new(_file);

    internal GifExport(GifFile file, GifSample[] samples)
    {
        _file = file;
        Samples = Array.AsReadOnly(samples);
    }

    public Task<string> SaveNewAsync(string path, CancellationToken token, Action? validateCommit = null) =>
        ScreenshotExportFile.WriteNewAsync(path, (stage, cancel) => File.WriteAllBytesAsync(stage, _file.Bytes, cancel), token, validateCommit);
}

public sealed record GifFitResult(GifExport? Winner, long SmallestBytes);

public static class GifFitter
{
    public static async Task<GifFitResult> MeasureAsync(GifEdit edit, GifFitLimit limit, CancellationToken token)
    {
        if (limit.Bytes <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
        var schedule = edit.Schedule();
        var smallest = long.MaxValue;
        if (edit.IsOriginal && edit.Source.File is { Loops: true } original &&
            Matches(original, new GifCandidate(original.Width, original.Height, schedule)))
        {
            smallest = original.Bytes.LongLength;
            if (smallest < limit.Bytes)
                return new(await VerifyAsync(original, schedule, token).ConfigureAwait(false), smallest);
        }

        var merged = new List<GifSample>();
        using (var reader = edit.Source.OpenReader())
        {
            CapturedFrame? previous = null;
            foreach (var sample in schedule)
            {
                var frame = (await reader.ReadAsync(sample.SourceIndex, token).ConfigureAwait(false)).Crop(edit.Bounds);
                if (previous is not null && frame.BgraPixels.AsSpan().SequenceEqual(previous.BgraPixels))
                    merged[^1] = merged[^1] with { Duration = merged[^1].Duration + sample.Duration };
                else
                    merged.Add(sample);
                previous = frame;
            }
        }

        foreach (var candidate in edit.Candidates(merged, limit.Priority))
        {
            token.ThrowIfCancellationRequested();
            var file = await EncodeAsync(edit, candidate, token).ConfigureAwait(false);
            smallest = Math.Min(smallest, file.Bytes.LongLength);
            if (file.Bytes.LongLength < limit.Bytes)
                return new(await VerifyAsync(file, candidate.Samples, token).ConfigureAwait(false), smallest);
        }
        return new(null, smallest);
    }

    public static async Task<GifExport> TrimAsync(GifEdit edit, CancellationToken token)
    {
        var candidate = new GifCandidate(edit.Bounds.Width, edit.Bounds.Height, GifEdit.SplitLongHolds(edit.Schedule()));
        var file = await EncodeAsync(edit, candidate, token).ConfigureAwait(false);
        return await VerifyAsync(file, candidate.Samples, token).ConfigureAwait(false);
    }

    private static bool Matches(GifFile file, GifCandidate candidate) =>
        file.Loops && file.Width == candidate.Width && file.Height == candidate.Height &&
        file.Frames.Length == candidate.Samples.Length &&
        file.Frames.Select((frame, i) => frame.Delay == candidate.Samples[i].Duration).All(match => match);

    private static async Task<GifExport> VerifyAsync(GifFile file, GifSample[] samples, CancellationToken token)
    {
        using var reader = new GifFrameReader(file);
        for (var i = 0; i < samples.Length; i++)
            await reader.ReadAsync(i, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new GifExport(file, samples);
    }

    private static async Task<GifFile> EncodeAsync(GifEdit edit, GifCandidate candidate, CancellationToken token)
    {
        using var stream = new MemoryStream();
        using var factory = new IWICImagingFactory();
        using var encoder = factory.CreateEncoder(ContainerFormat.Gif, stream, BitmapEncoderCacheOption.NoCache);
        using var reader = edit.Source.OpenReader();
        for (var i = 0; i < candidate.Samples.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var sample = candidate.Samples[i];
            var frame = (await reader.ReadAsync(sample.SourceIndex, token).ConfigureAwait(false)).Crop(edit.Bounds);
            EncodeFrame(factory, encoder, frame, candidate, checked((ushort)sample.Duration));
        }
        encoder.Commit();
        token.ThrowIfCancellationRequested();
        var bytes = stream.GetBuffer().AsSpan(0, checked((int)stream.Length));

        // The loop is a container extension, immediately after any global palette.
        var offset = 13 + ((bytes[10] & 128) == 0 ? 0 : 6 << (bytes[10] & 7));
        var result = new byte[bytes.Length + 19];
        bytes[..offset].CopyTo(result);
        "GIF89a"u8.CopyTo(result);
        result[offset] = 0x21;
        result[offset + 1] = 0xff;
        "\vNETSCAPE2.0\u0003\u0001\0\0\0"u8.CopyTo(result.AsSpan(offset + 2));
        bytes[offset..].CopyTo(result.AsSpan(offset + 19));
        var file = GifFile.Parse(result, token);
        if (!Matches(file, candidate))
            throw new InvalidDataException("The encoded GIF dimensions, loop or frame timing changed.");
        return file;
    }

    // Use the native WIC bitmap encoder directly: WinRT's automatic GIF palette flattens
    // transparent patches to opaque black and doesn't expose the palette index to the caller.
    private static void EncodeFrame(IWICImagingFactory factory, IWICBitmapEncoder encoder,
        CapturedFrame frame, GifCandidate candidate, ushort delay)
    {
        var transparent = MemoryMarshal.Cast<byte, uint>(frame.BgraPixels)
            .ContainsAnyExceptInRange(0xff000000u, uint.MaxValue);
        using var bitmap = factory.CreateBitmapFromMemory((uint)frame.Width, (uint)frame.Height,
            PixelFormat.Format32bppPBGRA, frame.BgraPixels, (uint)frame.Width * 4);
        using var scaler = factory.CreateBitmapScaler();
        var width = (uint)candidate.Width;
        var height = (uint)candidate.Height;
        scaler.Initialize(bitmap, width, height, BitmapInterpolationMode.Fant);
        using var palette = factory.CreatePalette();
        palette.InitializeFromBitmap(scaler, 256, transparent);
        using var converter = factory.CreateFormatConverter();
        converter.Initialize(scaler, PixelFormat.Format8bppIndexed, BitmapDitherType.None,
            palette, 50, BitmapPaletteType.Custom).CheckError();
        using var output = encoder.CreateNewFrame(out var options);
        using (options) output.Initialize(options).CheckError();
        output.SetSize(width, height).CheckError();
        output.SetPixelFormat(PixelFormat.Format8bppIndexed);
        output.SetPalette(palette);
        using var metadata = output.MetadataQueryWriter;
        metadata.SetMetadataByName("/grctlext/Delay", new Variant { Value = delay });
        metadata.SetMetadataByName("/grctlext/Disposal", new Variant { Value = (byte)2 });
        if (transparent)
        {
            var index = Array.FindIndex(palette.GetColors(), color => color >> 24 == 0);
            // SharpGen doesn't box Boolean. VARIANT_TRUE is a signed 16-bit -1.
            metadata.SetMetadataByName("/grctlext/TransparencyFlag",
                new Variant { Value = (short)-1, ElementType = VariantElementType.Bool });
            metadata.SetMetadataByName("/grctlext/TransparentColorIndex", new Variant { Value = checked((byte)index) });
        }
        output.WriteSource(converter).CheckError();
        output.Commit();
    }
}
