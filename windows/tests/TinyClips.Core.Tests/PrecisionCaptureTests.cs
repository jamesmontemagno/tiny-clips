using System.Globalization;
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
    public void SwatchesKeepTheSampleAndDistinctNeighborsAtChannelLimits()
    {
        foreach (var sample in new SampledColor[] { new(0, 0, 0), new(255, 255, 255), new(255, 0, 12), new(35, 87, 220) })
        {
            var colors = sample.Swatches().ToArray();
            Assert.Equal(7, colors.Distinct().Count());
            Assert.Contains(sample, colors);
            Assert.True(colors.Zip(colors.Skip(1)).All(pair =>
                pair.First.Red <= pair.Second.Red && pair.First.Green <= pair.Second.Green && pair.First.Blue <= pair.Second.Blue));
        }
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
        Assert.Equal("15 × 20 px · 300 px² · 12 × 16 DIP · 192 DIP² · Diagonal: 25 px · 20 DIP",
            PrecisionCapture.Measure(new PixelRect(100, 200, 15, 20), 1.25));
    }

    [Fact]
    public void LiveMeasurementIsOneInvariantLineAndKeepsPixelAndDipUnits()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");

            var readout = PrecisionCapture.Measure(new PixelRect(0, 0, 15, 20), 1.2);

            Assert.Equal("15 × 20 px · 300 px² · 12.5 × 16.67 DIP · 208.33 DIP² · Diagonal: 25 px · 20.83 DIP", readout);
            Assert.DoesNotContain(Environment.NewLine, readout);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void ListsEveryCopyableValueOfAnAreaAtFullScale()
    {
        var measurement = PrecisionMeasurement.Create(new PixelRect(240, 120, 1280, 720), 1);

        Assert.Equal("1280 × 720", measurement.Size);
        Assert.Equal("16:9", measurement.AspectRatio);
        Assert.Equal("1.78", measurement.AspectDecimal);
        Assert.Equal("16:9 aspect ratio", measurement.AspectCaption);
        Assert.Null(measurement.ScaleCaption);
        Assert.False(measurement.IsScaled);
        Assert.Equal(
            ["Width", "Height", "Size", "Aspect ratio", "Area", "Diagonal", "Position", "Region", "Edges"],
            measurement.Rows.Select(row => row.Label));
        Assert.Equal(
            ["1280", "720", "1280 × 720", "16:9", "921600", "1468.6", "240, 120", "240, 120, 1280, 720", "240, 120, 1520, 840"],
            measurement.Rows.Select(row => row.CopyText));
        Assert.Equal("921,600", measurement.Rows.Single(row => row.Label == "Area").Value);
        Assert.Equal("Copy width, 1280 pixels", measurement.Rows.First().AccessibleName);
        Assert.Equal(
            "Copy edges, left 240, top 120, right 1520, bottom 840 pixels",
            measurement.Rows.Last().AccessibleName);
    }

    [Fact]
    public void ShowsDipBesideSizeOnlyWhenTheDisplayIsScaled()
    {
        var measurement = PrecisionMeasurement.Create(new PixelRect(240, 120, 1280, 720), 1.25);

        Assert.True(measurement.IsScaled);
        Assert.Equal("1024 × 576 DIP at 125% scale", measurement.ScaleCaption);
        var rows = measurement.Rows.ToArray();
        Assert.Equal("Size in DIP", rows[3].Label);
        Assert.Equal("1024 × 576", rows[3].CopyText);
        Assert.Equal("DIP at 125%", rows[3].Unit);
        Assert.Equal("Copy size in device-independent pixels, 1024 by 576 at 125 percent scale", rows[3].AccessibleName);
        Assert.Equal("1280", rows[0].CopyText);
        Assert.Equal("921600", rows.Single(row => row.Label == "Area").CopyText);

        var fractional = PrecisionMeasurement.Create(new PixelRect(0, 0, 1281, 721), 1.5);
        Assert.Equal("854 × 480.67 DIP at 150% scale", fractional.ScaleCaption);

        foreach (var scale in new[] { 1.0, 1.004, 0, double.NaN, -2 })
        {
            Assert.DoesNotContain(PrecisionMeasurement.Create(new PixelRect(0, 0, 20, 20), scale).Rows, row => row.Label == "Size in DIP");
        }
    }

    [Theory]
    [InlineData(1920, 1080, "16:9", "1.78", true)]
    [InlineData(3440, 1440, "43:18", "2.39", true)]
    [InlineData(2560, 1080, "64:27", "2.37", true)]
    [InlineData(1080, 1920, "9:16", "0.56", true)]
    [InlineData(1000, 1000, "1:1", null, true)]
    [InlineData(1366, 768, "1.78:1", null, false)]
    [InlineData(768, 1366, "1:1.78", null, false)]
    public void ReducesTheAspectRatioOrFallsBackToADecimalOne(int width, int height, string ratio, string? decimalRatio, bool isExact)
    {
        var measurement = PrecisionMeasurement.Create(new PixelRect(0, 0, width, height), 1);

        Assert.Equal(ratio, measurement.AspectRatio);
        Assert.Equal(decimalRatio, measurement.AspectDecimal);
        var row = measurement.Rows.Single(row => row.Label == "Aspect ratio");
        Assert.Equal(ratio, row.CopyText);
        Assert.Equal(isExact ? decimalRatio : "approx.", row.Unit);
    }

    [Fact]
    public void CopiesEveryValueAsOneLineEach()
    {
        var measurement = PrecisionMeasurement.Create(new PixelRect(240, 120, 1280, 720), 1.25);

        Assert.Equal(
            string.Join(Environment.NewLine,
                "Width: 1280 px",
                "Height: 720 px",
                "Size: 1280 × 720 px",
                "Size in DIP at 125%: 1024 × 576",
                "Aspect ratio: 16:9 (1.78)",
                "Area: 921600 px²",
                "Diagonal: 1468.6 px",
                "Position (x, y): 240, 120 px",
                "Region (x, y, width, height): 240, 120, 1280, 720 px",
                "Edges (left, top, right, bottom): 240, 120, 1520, 840 px"),
            measurement.CopyAll());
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
