using TinyClips.Core.Capture;
using ZXing;

namespace TinyClips.Core.Tests;

public sealed class PrecisionCaptureTests
{
    [Fact]
    public void ReadsFrozenBgraPixelAtFractionalDpi()
    {
        var frame = new CapturedFrame([100, 30, 50, 255, 255, 15, 1, 255, 2, 2, 2, 255], 3, 1);
        var (x, y) = RegionSelectionGeometry.PixelAt(1.4, 0, 1.25, frame.Width, frame.Height);
        Assert.Equal("#010FFF", PrecisionCapture.ReadColor(frame.Crop(new PixelRect(x, y, 1, 1)), PrecisionColorFormat.Hex));
    }

    [Fact]
    public void FormatsChannelsAndNormalizesHue()
    {
        Assert.Equal("#010FFF", PrecisionCapture.FormatColor(1, 15, 255, PrecisionColorFormat.Hex));
        Assert.Equal("rgb(1, 15, 255)", PrecisionCapture.FormatColor(1, 15, 255, PrecisionColorFormat.Rgb));
        Assert.Equal("hsl(0, 100%, 50%)", PrecisionCapture.FormatColor(255, 0, 1, PrecisionColorFormat.Hsl));
        Assert.Equal("hsl(0, 0%, 0%)", PrecisionCapture.FormatColor(0, 0, 0, PrecisionColorFormat.Hsl));
    }

    [Fact]
    public void MeasuresAreaAndDiagonalAtFractionalDpi()
    {
        Assert.Equal("15 × 20 px · 300 px²\n12 × 16 DIP · 192 DIP²\nDiagonal: 25 px · 20 DIP",
            PrecisionCapture.Measure(new PixelRect(100, 200, 15, 20), 1.25));
    }

    [Theory]
    [InlineData(BarcodeFormat.QR_CODE, "https://example.com/")]
    [InlineData(BarcodeFormat.CODE_128, "Tiny Clips")]
    public void ReadsCodeFromBgraCrop(BarcodeFormat format, string text)
    {
        var code = new MultiFormatWriter().encode(text, format, 240, 100);
        var width = code.Width + 16;
        var height = code.Height + 16;
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, byte.MaxValue);
        var frame = new CapturedFrame(pixels, width, height);
        Assert.Empty(PrecisionCapture.ReadBarcodes(frame));
        for (var y = 0; y < code.Height; y++)
        for (var x = 0; x < code.Width; x++)
            if (code[x, y])
                Array.Clear(pixels, ((y + 8) * width + x + 8) * 4, 3);

        Assert.Equal([text], PrecisionCapture.ReadBarcodes(frame.Crop(new PixelRect(8, 8, code.Width, code.Height))));
    }

    [Theory]
    [InlineData("https://example.com/test", true)]
    [InlineData("file:///tmp/test", false)]
    [InlineData("mailto:me@example.com", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("https://example.com@other.example/test", false)]
    public void LimitsOpenLinkToWebUrlsWithoutCredentials(string text, bool canOpen)
    {
        Assert.Equal(canOpen, PrecisionCapture.GetWebLink(text) is not null);
    }
}
