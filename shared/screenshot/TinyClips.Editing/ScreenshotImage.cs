#if WINDOWS
using Windows.Foundation;
#endif

namespace TinyClips.Core.Editing;

public sealed record ScreenshotImageShadow(
    bool Enabled = false, double Blur = 4, double Opacity = 0.35, double OffsetX = 2, double OffsetY = 2);

public sealed record ScreenshotImageAppearance
{
    public double Opacity { get; init; } = 1;
    public double CornerRadius { get; init; }
    public ScreenshotImageShadow DropShadow { get; init; } = new();

    internal bool IsValid => Opacity is >= 0 and <= 1 && CornerRadius is >= 0 and <= 100 && DropShadow is
    {
        Blur: >= 0 and <= 100, Opacity: >= 0 and <= 1,
        OffsetX: >= -100 and <= 100, OffsetY: >= -100 and <= 100,
    };
}

public static class ScreenshotImageGeometry
{
    public static Rect Place(int width, int height, Rect frame)
    {
        var scale = Math.Min(1, Math.Min(frame.Width / (2 * width), frame.Height / (2 * height)));
        var w = width * scale;
        var h = height * scale;
        return new(frame.X + (frame.Width - w) / 2, frame.Y + (frame.Height - h) / 2, w, h);
    }

    public static Rect Resize(RectD original, double rotation, bool left, bool top, PointD pointer,
        int width, int height, bool lockAspect)
    {
        var opposite = new PointD(left ? original.Right : original.Left, top ? original.Bottom : original.Top);
        var anchor = RotatableAnnotationGeometry.Rotate(opposite, original.Center, rotation);
        var local = RotatableAnnotationGeometry.Rotate(pointer, anchor, -rotation);
        var dx = left ? -1 : 1;
        var dy = top ? -1 : 1;
        var w = (local.X - anchor.X) * dx;
        var h = (local.Y - anchor.Y) * dy;
        if (lockAspect)
        {
            // Project onto the source diagonal, not the possibly stretched drag-start rectangle.
            var scale = (w * width + h * height) / ((double)width * width + (double)height * height);
            scale = Math.Max(scale, 1.0 / Math.Min(width, height));
            w = width * scale;
            h = height * scale;
        }
        else
        {
            w = Math.Max(1, w);
            h = Math.Max(1, h);
        }

        var center = RotatableAnnotationGeometry.Rotate(new(anchor.X + dx * w / 2, anchor.Y + dy * h / 2), anchor, rotation);
        return new(center.X - w / 2, center.Y - h / 2, w, h);
    }
}
