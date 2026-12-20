using TinyClips.Core.Capture;

namespace TinyClips.Core.Editing;

public readonly record struct ScreenshotPinNativeLayout(double ImageWidthDip, double ImageHeightDip, PixelRect Viewport)
{
    public static ScreenshotPinNativeLayout Create(
        int pixelWidth, int pixelHeight, double scale, PixelRect workArea, int x, int y)
    {
        var width = Math.Min(pixelWidth, workArea.Width);
        var height = Math.Min(pixelHeight, workArea.Height);
        var viewport = new PixelRect(
            Math.Clamp(x, workArea.X, workArea.X + workArea.Width - width),
            Math.Clamp(y, workArea.Y, workArea.Y + workArea.Height - height),
            width, height);
        return new(pixelWidth / scale, pixelHeight / scale, viewport);
    }
}
