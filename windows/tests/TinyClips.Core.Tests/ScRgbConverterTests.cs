using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

/// <summary>
/// HDR capture conversion (issue #718). The scRGB values are what an FP16 Windows.Graphics.Capture
/// frame held for a Chrome window showing the sRGB test page on a display in HDR mode with SDR
/// content brightness at 216 nits (SDR white scale 2.70).
/// </summary>
public sealed class ScRgbConverterTests
{
    private const float SdrWhite216Nits = 2.70f;

    // Measured scRGB value -> the sRGB gray the page actually draws.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "WFO2000", Justification = "xUnit member data intentionally returns independent mutable theory data on each discovery.")]
    public static TheoryData<float, byte> MeasuredGrays => new()
    {
        { 0.1384f, 64 },   // page background #404040
        { 1.9521f, 221 },  // card border #dddddd
        { 2.6270f, 252 },  // card #fcfcfc
        { 2.6992f, 255 },  // white
        { 0f, 0 },         // black
    };

    [Theory]
    [MemberData(nameof(MeasuredGrays))]
    public void DividingBySdrWhite_GivesTheGrayThePageDraws(float scRgb, byte expected)
    {
        var bgra = ConvertSinglePixel(scRgb, SdrWhite216Nits);

        Assert.Equal(new byte[] { expected, expected, expected, 255 }, bgra);
    }

    [Fact]
    public void ClampingWithoutSdrWhite_ReproducesTheWashedOutCapture()
    {
        // What the 8-bit WGC frame pool returned for the affected window: scRGB clamped to 1.0
        // without dividing by SDR white. 64 becomes 104 and the border and card clip to white.
        Assert.Equal(104, ConvertSinglePixel(0.1384f, sdrWhiteScale: 1f)[0]);
        Assert.Equal(255, ConvertSinglePixel(1.9521f, sdrWhiteScale: 1f)[0]);
        Assert.Equal(255, ConvertSinglePixel(2.6270f, sdrWhiteScale: 1f)[0]);
    }

    [Theory]
    [InlineData(1.0f)]  // SDR content brightness at its minimum, 80 nits
    [InlineData(6.0f)]  // and at its maximum, 480 nits
    public void EverySrgbGray_SurvivesTheRoundTripThroughHalfFloat(float sdrWhiteScale)
    {
        var lookup = ScRgbConverter.BuildLookup(sdrWhiteScale);
        for (var gray = 0; gray <= 255; gray++)
        {
            var scRgb = (Half)(SrgbToLinear(gray) * sdrWhiteScale);
            var actual = lookup[BitConverter.HalfToUInt16Bits(scRgb)];
            Assert.True(gray == actual, $"gray {gray} at SDR white {sdrWhiteScale} came back as {actual}");
        }
    }

    [Theory]
    [InlineData(-0.5f, 0)]   // wide-gamut colour outside sRGB has negative channels
    [InlineData(10f, 255)]   // HDR highlight above SDR white clips, as on an SDR display
    public void OutOfRangeValues_ClampToBlackOrWhite(float scRgb, byte expected)
    {
        Assert.Equal(expected, ConvertSinglePixel(scRgb, SdrWhite216Nits)[0]);
    }

    [Fact]
    public void ToBgra8_SwizzlesChannels_AndHonorsPitchAndRegion()
    {
        // 3x2 image with a padded row pitch; each pixel is a distinct RGB in SDR units.
        const int width = 3, height = 2, pitch = (width * ScRgbConverter.BytesPerPixel) + 8;
        var source = new byte[pitch * height];
        Put(source, pitch, 0, 0, 0, 0, 0, 1);
        Put(source, pitch, 1, 1, 1f, 0.5f, 0f, 1);  // red 255, green 188, blue 0
        Put(source, pitch, 2, 1, 0f, 0f, 1f, 1);

        var bgra = ScRgbConverter.ToBgra8(source, pitch, new PixelRect(1, 1, 2, 1), ScRgbConverter.BuildLookup(1f), 1f);

        Assert.Equal(new byte[] { 0, 188, 255, 255, 255, 0, 0, 255 }, bgra);
    }

    [Fact]
    public void ToBgra8_KeepsTransparentAndTranslucentPixels_Premultiplied()
    {
        // A window capture's rounded corners are transparent and its edges translucent; the 8-bit
        // path keeps that alpha for the PNG, so the FP16 path must too. FP16 is premultiplied in
        // linear light; the result is premultiplied in sRGB.
        const int pitch = 3 * ScRgbConverter.BytesPerPixel;
        var source = new byte[pitch];
        var gray64 = (float)SrgbToLinear(64) * SdrWhite216Nits;
        Put(source, pitch, 0, 0, 0, 0, 0, 0);                                  // corner
        Put(source, pitch, 1, 0, gray64 / 2, gray64 / 2, gray64 / 2, 0.5f);    // gray 64 at half coverage
        Put(source, pitch, 2, 0, SdrWhite216Nits / 2, 0, 0, 0.5f);             // red at half coverage

        var bgra = ScRgbConverter.ToBgra8(source, pitch, new PixelRect(0, 0, 3, 1), ScRgbConverter.BuildLookup(SdrWhite216Nits), SdrWhite216Nits);

        Assert.Equal(new byte[] { 0, 0, 0, 0, 32, 32, 32, 128, 0, 0, 128, 128 }, bgra);
    }

    [Fact]
    public void ToBgra8_EveryAlphaBitPattern_IsOpaqueTranslucentOrTransparentByItsValue()
    {
        // Alpha is classified by bit pattern rather than converted to float; check every pattern,
        // including subnormals, infinities, negative zero and NaNs, against its float value.
        var source = new byte[(ushort.MaxValue + 1) * ScRgbConverter.BytesPerPixel];
        for (var bits = 0; bits <= ushort.MaxValue; bits++)
        {
            BitConverter.TryWriteBytes(source.AsSpan((bits * ScRgbConverter.BytesPerPixel) + 6), (ushort)bits);
        }

        var bgra = ScRgbConverter.ToBgra8(source, source.Length, new PixelRect(0, 0, ushort.MaxValue + 1, 1), ScRgbConverter.BuildLookup(SdrWhite216Nits), SdrWhite216Nits);

        for (var bits = 0; bits <= ushort.MaxValue; bits++)
        {
            var alpha = (float)BitConverter.UInt16BitsToHalf((ushort)bits);
            var expected = alpha >= 1 ? 255 : alpha > 0 ? (byte)Math.Round(alpha * 255, MidpointRounding.AwayFromZero) : 0;
            Assert.True(expected == bgra[(bits * 4) + 3], $"alpha bits 0x{bits:X4} ({alpha}) gave {bgra[(bits * 4) + 3]}, expected {expected}");
        }
    }

    [Fact]
    public void ToBgra8_LargeRegion_ConvertedInParallelBands_MatchesRowByRow()
    {
        // Big enough to take the parallel path, with a height that is not a multiple of the band
        // size, a padded pitch and an offset region, so band edges and offsets are all exercised.
        const int width = 700, height = 450, pitch = (width * ScRgbConverter.BytesPerPixel) + 24;
        var region = new PixelRect(3, 5, 690, 401);
        Assert.True(region.Width * region.Height >= ScRgbConverter.ParallelThresholdPixels);

        var source = new byte[pitch * height];
        var random = new Random(718);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var alpha = random.Next(4) switch { 0 => 0f, 1 => random.NextSingle(), _ => 1f };
                Put(source, pitch, x, y, random.NextSingle() * 3 * alpha, random.NextSingle() * 3 * alpha, random.NextSingle() * 3 * alpha, alpha);
            }
        }

        var lookup = ScRgbConverter.BuildLookup(SdrWhite216Nits);
        var expected = new byte[region.Width * region.Height * 4];
        for (var row = 0; row < region.Height; row++)
        {
            ScRgbConverter.ConvertRow(
                source.AsSpan(((region.Y + row) * pitch) + (region.X * ScRgbConverter.BytesPerPixel), region.Width * ScRgbConverter.BytesPerPixel),
                expected.AsSpan(row * region.Width * 4, region.Width * 4),
                lookup,
                SdrWhite216Nits);
        }

        Assert.Equal(expected, ScRgbConverter.ToBgra8(source, pitch, region, lookup, SdrWhite216Nits));
    }

    private static byte[] ConvertSinglePixel(float scRgb, float sdrWhiteScale)
    {
        var source = new byte[ScRgbConverter.BytesPerPixel];
        for (var channel = 0; channel < 3; channel++)
        {
            BitConverter.TryWriteBytes(source.AsSpan(channel * 2), (Half)scRgb);
        }

        BitConverter.TryWriteBytes(source.AsSpan(6), (Half)1f);
        return ScRgbConverter.ToBgra8(source, ScRgbConverter.BytesPerPixel, new PixelRect(0, 0, 1, 1), ScRgbConverter.BuildLookup(sdrWhiteScale), sdrWhiteScale);
    }

    private static void Put(byte[] source, int pitch, int x, int y, float r, float g, float b, float a)
    {
        var o = (y * pitch) + (x * ScRgbConverter.BytesPerPixel);
        BitConverter.TryWriteBytes(source.AsSpan(o), (Half)r);
        BitConverter.TryWriteBytes(source.AsSpan(o + 2), (Half)g);
        BitConverter.TryWriteBytes(source.AsSpan(o + 4), (Half)b);
        BitConverter.TryWriteBytes(source.AsSpan(o + 6), (Half)a);
    }

    private static double SrgbToLinear(int gray)
    {
        var v = gray / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }
}
