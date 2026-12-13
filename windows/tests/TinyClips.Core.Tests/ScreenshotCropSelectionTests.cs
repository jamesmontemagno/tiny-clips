using TinyClips.Core.Capture;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotCropSelectionTests
{
    // The screenshot is offset inside a larger frame, at half its source size.
    private static readonly RectD Image = new(30, 20, 200, 100);

    [Theory]
    [InlineData(-50, 5, 90, 60, 30, 20, 60, 40)]
    [InlineData(280, 140, 90, 60, 90, 60, 140, 60)]
    [InlineData(280, 5, 90, 60, 90, 20, 140, 40)]
    [InlineData(-50, 70, 280, 40, 30, 40, 200, 30)]
    [InlineData(50, 140, 80, -50, 50, 20, 30, 100)]
    [InlineData(-50, -50, 280, 140, 30, 20, 200, 100)]
    [InlineData(50, 40, 90, 60, 50, 40, 40, 20)]
    public void FromDrag_ClipsPreviewAndPixelsInEitherDirection(
        double x1, double y1, double x2, double y2, int left, int top, int width, int height)
    {
        var start = new PointD(x1, y1);
        var end = new PointD(x2, y2);
        var selection = ScreenshotCropSelection.FromDrag(start, end, Image, 400, 200);

        Assert.NotNull(selection);
        Assert.Equal(new RectD(left, top, width, height), selection.Value.CanvasBounds);
        Assert.Equal(new PixelRect((left - 30) * 2, (top - 20) * 2, width * 2, height * 2), selection.Value.Pixels);
        Assert.Equal(selection, ScreenshotCropSelection.FromDrag(end, start, Image, 400, 200));
    }

    [Theory]
    [InlineData(-40, 40, 25, 100)]
    [InlineData(240, 140, 230, 0)]
    [InlineData(-50, 5, 280, 20)]
    [InlineData(50, 140, 120, 125)]
    [InlineData(50, 40, 50, 40)]
    [InlineData(50, 40, 50, 100)]
    [InlineData(50, 40, 100, 40)]
    [InlineData(0, 40, 30.1, 100)]
    public void FromDrag_IgnoresMarginsAndEmptyPixelSelections(double x1, double y1, double x2, double y2)
    {
        Assert.Null(ScreenshotCropSelection.FromDrag(new(x1, y1), new(x2, y2), Image, 400, 200));
    }

    [Fact]
    public void FromDrag_RoundsEdgesRatherThanExtentsAtFractionalScale()
    {
        var selection = ScreenshotCropSelection.FromDrag(new(1, 1), new(100, 100), new(0, 0, 10, 10), 15, 15);

        Assert.NotNull(selection);
        Assert.Equal(new PixelRect(2, 2, 13, 13), selection.Value.Pixels);
    }
}
