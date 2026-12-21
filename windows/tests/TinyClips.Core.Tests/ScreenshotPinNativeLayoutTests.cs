using TinyClips.Core.Capture;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotPinNativeLayoutTests
{
    [Theory]
    [InlineData(-1920, -240)]
    [InlineData(2560, 160)]
    [InlineData(320, -1080)]
    [InlineData(-640, 1440)]
    public void RestoringInteractionUsesTheSecondaryDisplayOriginOnlyOnce(int x, int y)
    {
        var display = new PixelRect(x, y, 1920, 1080);
        var desktop = new PixelRect(x + 48, y + 8, 1872, 1072);
        var relative = new PixelRect(48, 8, 1872, 1072);

        foreach (var work in new[] { desktop, relative })
        {
            var area = ScreenshotPinNativeLayout.DesktopWorkArea(display, work);
            Assert.Equal(desktop, area);
            var pin = ScreenshotPinNativeLayout.Create(560, 320, 1.5, area, x + 150, y + 100);
            Assert.Equal(new PixelRect(x + 150, y + 100, 560, 320), pin.Viewport);
        }
    }

    [Theory]
    [InlineData(1.0, 3200, 1400)]
    [InlineData(1.25, 2560, 1120)]
    [InlineData(2.0, 1600, 700)]
    public void OversizedPinKeepsNativePixelsAndClampsViewportOnSecondaryDisplay(
        double scale, double widthDip, double heightDip)
    {
        var workArea = new PixelRect(-1440, 24, 1440, 876);
        var layout = ScreenshotPinNativeLayout.Create(3200, 1400, scale, workArea, -200, 780);

        Assert.Equal(widthDip, layout.ImageWidthDip);
        Assert.Equal(heightDip, layout.ImageHeightDip);
        Assert.Equal(workArea, layout.Viewport);
    }

    [Fact]
    public void FittingPinUsesImageDimensionsAndRemainsInsideWorkArea()
    {
        var layout = ScreenshotPinNativeLayout.Create(600, 400, 1.5,
            new PixelRect(-1440, 24, 1440, 876), -200, 780);

        Assert.Equal(new PixelRect(-600, 500, 600, 400), layout.Viewport);
    }
}
