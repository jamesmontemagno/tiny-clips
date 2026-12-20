using TinyClips.Core.Capture;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotPinNativeLayoutTests
{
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
