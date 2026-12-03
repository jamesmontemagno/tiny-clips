using System.Runtime.CompilerServices;

namespace TinyClips.Core.Capture;

/// <summary>
/// Converts an HDR desktop capture (<c>R16G16B16A16Float</c>, linear scRGB) to the 8-bit sRGB BGRA
/// pixels every other part of the app works with.
/// </summary>
/// <remarks>
/// <para>
/// With HDR on, Windows composes the desktop in scRGB, where SDR content sits at
/// <c>SDR white level / 80 nits</c> (2.70 at the default-ish 216 nits). A Windows.Graphics.Capture
/// frame pool in <c>B8G8R8A8UIntNormalized</c> is supposed to divide that back out, but for windows
/// that present through an FP16 swap chain (Chromium windows showing wide-gamut or HDR content)
/// it clamps instead. The result is a capture brightened by the SDR white factor in linear light,
/// with everything above about gray 164 clipped to white (issue #718).
/// </para>
/// <para>
/// Capturing FP16 and dividing by the monitor's SDR white level here gives the same pixels an SDR
/// capture would, for every window. HDR highlights above SDR white clip to white, as they would on
/// an SDR display.
/// </para>
/// <para>
/// Alpha is kept, so the transparent corners and translucent edges of a window capture stay as
/// they are in the 8-bit path. The capture is premultiplied in linear light; partially transparent
/// pixels are unpremultiplied, encoded and premultiplied again in sRGB, which is what the 8-bit
/// path and the PNG encoder use.
/// </para>
/// </remarks>
internal static class ScRgbConverter
{
    /// <summary>Bytes per pixel in an <c>R16G16B16A16Float</c> texture.</summary>
    public const int BytesPerPixel = 8;

    /// <summary>
    /// Builds a table from every 16-bit half-float bit pattern to its 8-bit sRGB value after
    /// dividing by <paramref name="sdrWhiteScale"/>. Negative values and NaN map to 0, values at
    /// or above SDR white map to 255.
    /// </summary>
    /// <param name="sdrWhiteScale">The monitor's SDR white level in units of 80 nits (scRGB 1.0).</param>
    public static byte[] BuildLookup(float sdrWhiteScale)
    {
        if (!(sdrWhiteScale > 0) || float.IsInfinity(sdrWhiteScale))
        {
            throw new ArgumentOutOfRangeException(nameof(sdrWhiteScale), sdrWhiteScale, "SDR white scale must be a positive, finite number.");
        }

        var lookup = new byte[ushort.MaxValue + 1];
        for (var bits = 0; bits <= ushort.MaxValue; bits++)
        {
            var value = (double)(float)BitConverter.UInt16BitsToHalf((ushort)bits);
            lookup[bits] = EncodeSrgb(value / sdrWhiteScale);
        }

        return lookup;
    }

    // Below this many pixels (a 512x512 region), handing rows to other threads costs more than it saves.
    internal const int ParallelThresholdPixels = 512 * 512;
    private const int RowsPerBand = 32;
    private const ushort HalfOneBits = 0x3C00;
    private const ushort HalfInfinityBits = 0x7C00;

    /// <summary>
    /// Converts a rectangle of a premultiplied <c>R16G16B16A16Float</c> image to tightly packed,
    /// premultiplied BGRA8.
    /// </summary>
    /// <param name="source">The image, starting at row 0.</param>
    /// <param name="sourcePitch">Bytes per source row.</param>
    /// <param name="region">The rectangle to convert, already clamped to the image.</param>
    /// <param name="lookup">A table from <see cref="BuildLookup"/>.</param>
    /// <param name="sdrWhiteScale">The scale <paramref name="lookup"/> was built with.</param>
    public static unsafe byte[] ToBgra8(ReadOnlySpan<byte> source, int sourcePitch, PixelRect region, byte[] lookup, float sdrWhiteScale)
    {
        var end = ((long)(region.Y + region.Height - 1) * sourcePitch) + ((long)(region.X + region.Width) * BytesPerPixel);
        if (region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0 || end > source.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(region), region, "Region must lie inside the source image.");
        }

        fixed (byte* image = source)
        {
            return ToBgra8(image, sourcePitch, region, lookup, sdrWhiteScale);
        }
    }

    /// <summary>
    /// Converts a rectangle of a mapped <c>R16G16B16A16Float</c> texture. Converts row by row, so no
    /// span covers the whole texture (which could exceed <see cref="int.MaxValue"/> bytes), and
    /// splits large regions into bands of rows that up to one worker per core convert in parallel.
    /// </summary>
    /// <param name="source">The image, starting at row 0, readable for the whole region.</param>
    /// <param name="sourcePitch">Bytes per source row.</param>
    /// <param name="region">The rectangle to convert, already clamped to the image.</param>
    /// <param name="lookup">A table from <see cref="BuildLookup"/>.</param>
    /// <param name="sdrWhiteScale">The scale <paramref name="lookup"/> was built with.</param>
    public static unsafe byte[] ToBgra8(byte* source, long sourcePitch, PixelRect region, byte[] lookup, float sdrWhiteScale)
    {
        var width = region.Width;
        var height = region.Height;
        var pixels = new byte[width * height * 4];
        var origin = (nint)(source + ((long)region.Y * sourcePitch) + ((long)region.X * BytesPerPixel));
        var bandCount = (height + RowsPerBand - 1) / RowsPerBand;
        var nextBand = -1;

        // Each worker takes the next band until none are left, so slower cores take fewer bands.
        // One call per worker, not per band or row: see the remarks on ConvertRow.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void ConvertBands()
        {
            int band;
            while ((band = Interlocked.Increment(ref nextBand)) < bandCount)
            {
                var end = Math.Min(height, (band + 1) * RowsPerBand);
                for (var row = band * RowsPerBand; row < end; row++)
                {
                    ConvertRow(
                        new ReadOnlySpan<byte>((byte*)(origin + (nint)(row * sourcePitch)), width * BytesPerPixel),
                        pixels.AsSpan(row * width * 4, width * 4),
                        lookup,
                        sdrWhiteScale);
                }
            }
        }

        if ((long)width * height < ParallelThresholdPixels)
        {
            ConvertBands();
        }
        else
        {
            Parallel.For(0, Math.Min(Environment.ProcessorCount, bandCount), _ => ConvertBands());
        }

        return pixels;
    }

    /// <summary>
    /// Converts one row of premultiplied <c>R16G16B16A16Float</c> pixels to premultiplied BGRA8.
    /// </summary>
    /// <param name="source">The row's pixels, <see cref="BytesPerPixel"/> bytes each.</param>
    /// <param name="destination">Four bytes per pixel.</param>
    /// <param name="lookup">A table from <see cref="BuildLookup"/>.</param>
    /// <param name="sdrWhiteScale">The scale <paramref name="lookup"/> was built with.</param>
    /// <remarks>
    /// Called for every row by every worker of a parallel conversion. Tiered compilation's
    /// call-counting stub serializes those threads until the method is promoted, which made the
    /// first parallel conversion in a process slower than a sequential one, so tiering is skipped.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ConvertRow(ReadOnlySpan<byte> source, Span<byte> destination, byte[] lookup, float sdrWhiteScale)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (lookup.Length != ushort.MaxValue + 1)
        {
            throw new ArgumentException("Lookup must have one entry per half-float bit pattern.", nameof(lookup));
        }

        var halves = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(source);
        for (int s = 0, d = 0; s + 3 < halves.Length; s += 4, d += 4)
        {
            // Alpha is classified by its bit pattern, so opaque and transparent pixels need no
            // half-to-float conversion: 1.0 through +infinity is opaque, the positive values
            // below 1.0 are translucent, and zero, negatives and NaN are transparent.
            var alphaBits = halves[s + 3];
            if (alphaBits is >= HalfOneBits and <= HalfInfinityBits)
            {
                destination[d] = lookup[halves[s + 2]];     // B
                destination[d + 1] = lookup[halves[s + 1]]; // G
                destination[d + 2] = lookup[halves[s]];     // R
                destination[d + 3] = 0xFF;
            }
            else if (alphaBits is > 0 and < HalfOneBits)
            {
                var alpha = (float)BitConverter.UInt16BitsToHalf(alphaBits);
                destination[d] = Premultiplied(halves[s + 2], alpha, sdrWhiteScale);
                destination[d + 1] = Premultiplied(halves[s + 1], alpha, sdrWhiteScale);
                destination[d + 2] = Premultiplied(halves[s], alpha, sdrWhiteScale);
                destination[d + 3] = (byte)Math.Round(alpha * 255, MidpointRounding.AwayFromZero);
            }
            else
            {
                // Alpha 0 (or NaN): fully transparent.
                destination.Slice(d, 4).Clear();
            }
        }
    }

    private static byte Premultiplied(ushort premultipliedHalf, float alpha, float sdrWhiteScale)
    {
        var linear = (float)BitConverter.UInt16BitsToHalf(premultipliedHalf) / alpha / sdrWhiteScale;
        var encoded = EncodeSrgb(linear) * alpha;
        return (byte)Math.Round(encoded, MidpointRounding.AwayFromZero);
    }

    /// <summary>Encodes linear light (1.0 = SDR white) with the sRGB transfer function.</summary>
    internal static byte EncodeSrgb(double linear)
    {
        if (double.IsNaN(linear) || linear <= 0)
        {
            return 0;
        }

        if (linear >= 1)
        {
            return 255;
        }

        var encoded = linear <= 0.0031308 ? linear * 12.92 : (1.055 * Math.Pow(linear, 1 / 2.4)) - 0.055;
        return (byte)Math.Round(encoded * 255, MidpointRounding.AwayFromZero);
    }
}
