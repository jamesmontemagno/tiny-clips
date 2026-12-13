using TinyClips.Core.Capture;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotCropSelectionTests
{
    // The screenshot is offset inside a larger frame, at half its source size.
    private static readonly RectD Image = new(30, 20, 200, 100);
    private static readonly ScreenshotCropLayout Layout = new(Image, 400, 200, 1);

    [Theory]
    [InlineData(30, 20, CropDragMode.TopLeft, 40, 20, 360, 180)]
    [InlineData(130, 20, CropDragMode.Top, 0, 20, 400, 180)]
    [InlineData(230, 20, CropDragMode.TopRight, 0, 20, 360, 180)]
    [InlineData(30, 70, CropDragMode.Left, 40, 0, 360, 200)]
    [InlineData(230, 70, CropDragMode.Right, 0, 0, 360, 200)]
    [InlineData(30, 120, CropDragMode.BottomLeft, 40, 0, 360, 180)]
    [InlineData(130, 120, CropDragMode.Bottom, 0, 0, 400, 180)]
    [InlineData(230, 120, CropDragMode.BottomRight, 0, 0, 360, 180)]
    public void InitialHandles_TrimOnlyTheirOwnEdges(int x, int y, CropDragMode mode,
        int left, int top, int width, int height)
    {
        var start = new PointD(x, y);
        var end = new PointD(x + (x < 130 ? 20 : -20), y + (y < 70 ? 10 : -10));
        Assert.Equal(Image, Layout.Bounds(null));
        Assert.Equal(mode, Layout.HitTest(start, null));
        Assert.Equal(new PixelRect(left, top, width, height), Layout.Drag(mode, null, start, end));
    }

    [Fact]
    public void InteriorDrawsThenMovesAndResizesTheSelection()
    {
        var start = new PointD(60, 30);
        var mode = Layout.HitTest(start, null);
        Assert.Equal(CropDragMode.Draw, mode);
        var crop = Layout.Drag(mode, null, start, new(160, 80));
        Assert.Equal(new PixelRect(60, 20, 200, 100), crop);
        Assert.Equal(CropDragMode.Move, Layout.HitTest(new(110, 55), crop));
        var moved = Layout.Drag(CropDragMode.Move, crop, new(110, 55), new(-40, 140));
        Assert.Equal(new PixelRect(0, 100, 200, 100), moved);
        Assert.Equal(new RectD(30, 70, 100, 50), Layout.Bounds(moved));
        Assert.Equal(CropDragMode.TopRight, Layout.HitTest(new(130, 70), moved));
        Assert.Equal(new PixelRect(0, 80, 220, 120),
            Layout.Drag(CropDragMode.TopRight, moved, new(130, 70), new(140, 60)));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1)]
    [InlineData(4)]
    public void HandleHitAreaStaysInScreenDipsAndKeepsTheGrabOffset(double zoom)
    {
        var layout = Layout with { Zoom = zoom };
        var start = new PointD(30 - 4 / zoom, 70);
        Assert.Equal(CropDragMode.Left, layout.HitTest(start, null));
        Assert.Equal(CropDragMode.Draw, layout.HitTest(new(30 - 9 / zoom, 70), null));
        Assert.Equal(new PixelRect(20, 0, 380, 200),
            layout.Drag(CropDragMode.Left, null, start, new(start.X + 10, 40)));
    }

    [Fact]
    public void MarginBetweenGripsAndTinyImageCenterStillStartNewSelections()
    {
        Assert.Equal(CropDragMode.Left, Layout.HitTest(new(32, 45), null));
        Assert.Equal(CropDragMode.Draw, Layout.HitTest(new(27, 45), null));
        Assert.Equal(new PixelRect(0, 50, 400, 100),
            Layout.Drag(CropDragMode.Draw, null, new(27, 45), new(237, 95)));
        var tiny = Layout with { Image = new RectD(0, 0, 20, 12) };
        Assert.Equal(CropDragMode.Draw, tiny.HitTest(new(10, 6), null));
    }

    [Fact]
    public void OverlappingHandlesOnOnePixelSelectionChooseTheCloserCorner()
    {
        var crop = new PixelRect(200, 100, 1, 1);
        Assert.Equal(CropDragMode.TopLeft, Layout.HitTest(new(128, 68), crop));
        Assert.Equal(CropDragMode.BottomRight, Layout.HitTest(new(133, 73), crop));
    }

    [Fact]
    public void FullImageIsNotAPendingCropAndKeyboardStepsUseSourcePixels()
    {
        Assert.Null(Layout.Drag(CropDragMode.Left, null, new(30, 70), new(20, 60)));
        Assert.Null(Layout.Drag(CropDragMode.Draw, null, new(0, 0), new(260, 140)));
        var crop = Layout.Adjust(CropDragMode.BottomRight, null, -1, 0);
        Assert.Equal(new PixelRect(0, 0, 399, 200), crop);
        Assert.Null(Layout.Adjust(CropDragMode.BottomRight, crop, 1, 0));
        Assert.Equal(new PixelRect(0, 0, 1, 1), Layout.Adjust(CropDragMode.BottomRight, crop, -500, -500));
    }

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
