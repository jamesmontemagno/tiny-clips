using TinyClips.Core.Capture;

namespace TinyClips.Core.Editing;

/// <summary>The same crop in unzoomed canvas DIPs and source-image pixels.</summary>
public readonly record struct ScreenshotCropSelection(RectD CanvasBounds, PixelRect Pixels)
{
    public static ScreenshotCropSelection? FromDrag(
        PointD start, PointD end, RectD image, int pixelWidth, int pixelHeight)
    {
        // Intersect the drag rectangle with the screenshot, not its padded export frame.
        var left = Math.Max(image.Left, Math.Min(start.X, end.X));
        var top = Math.Max(image.Top, Math.Min(start.Y, end.Y));
        var right = Math.Min(image.Right, Math.Max(start.X, end.X));
        var bottom = Math.Min(image.Bottom, Math.Max(start.Y, end.Y));
        if (!(right > left && bottom > top) || pixelWidth <= 0 || pixelHeight <= 0)
            return null;

        // Round edges independently: rounding the origin and width can overshoot the last pixel.
        var x = (int)Math.Round((left - image.Left) / image.Width * pixelWidth);
        var y = (int)Math.Round((top - image.Top) / image.Height * pixelHeight);
        var endX = (int)Math.Round((right - image.Left) / image.Width * pixelWidth);
        var endY = (int)Math.Round((bottom - image.Top) / image.Height * pixelHeight);
        if (endX <= x || endY <= y) return null;

        return new ScreenshotCropSelection(
            new RectD(left, top, right - left, bottom - top),
            new PixelRect(x, y, endX - x, endY - y));
    }
}
