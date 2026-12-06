namespace TinyClips.Core.Capture;

/// <summary>Maps region-picker coordinates to the physical pixels of one monitor.</summary>
public static class RegionSelectionGeometry
{
    public static (int X, int Y) Boundary(
        double x, double y, double scale, int frameWidth, int frameHeight)
    {
        ValidatePoint(x, y, scale, frameWidth, frameHeight);
        return (BoundaryOnAxis(x * scale, frameWidth), BoundaryOnAxis(y * scale, frameHeight));
    }

    public static (int X, int Y) PixelAt(
        double x, double y, double scale, int frameWidth, int frameHeight)
    {
        ValidatePoint(x, y, scale, frameWidth, frameHeight);
        return (
            (int)Math.Floor(Math.Clamp(x * scale, 0, frameWidth - 1)),
            (int)Math.Floor(Math.Clamp(y * scale, 0, frameHeight - 1)));
    }

    public static (int X, int Y) PixelAtEdge(int x, int y, int frameWidth, int frameHeight)
    {
        if (frameWidth <= 0 || frameHeight <= 0 || x < 0 || x > frameWidth || y < 0 || y > frameHeight)
        {
            throw new ArgumentOutOfRangeException(nameof(x), "The edge must be inside a positive frame.");
        }

        return (Math.Min(x, frameWidth - 1), Math.Min(y, frameHeight - 1));
    }

    public static PixelRect Selection(
        double startX, double startY, double endX, double endY,
        double scale, int frameWidth, int frameHeight)
    {
        var start = Boundary(startX, startY, scale, frameWidth, frameHeight);
        var end = Boundary(endX, endY, scale, frameWidth, frameHeight);
        return new PixelRect(
            Math.Min(start.X, end.X),
            Math.Min(start.Y, end.Y),
            Math.Abs(end.X - start.X),
            Math.Abs(end.Y - start.Y));
    }

    public static PixelRect SampleBounds(
        int boundaryX, int boundaryY, int frameWidth, int frameHeight, int sampleSize)
    {
        if (frameWidth <= 0 || frameHeight <= 0 || sampleSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleSize), "Frame and sample dimensions must be positive.");
        }

        if (boundaryX < 0 || boundaryX > frameWidth || boundaryY < 0 || boundaryY > frameHeight)
        {
            throw new ArgumentOutOfRangeException(nameof(boundaryX), "The boundary must be inside the frame.");
        }

        var width = Math.Min(sampleSize, frameWidth);
        var height = Math.Min(sampleSize, frameHeight);
        return new PixelRect(
            Math.Clamp(boundaryX - (width / 2), 0, frameWidth - width),
            Math.Clamp(boundaryY - (height / 2), 0, frameHeight - height),
            width,
            height);
    }

    public static (double X, double Y) PlaceMagnifier(
        double x, double y, double viewportWidth, double viewportHeight,
        double magnifierWidth, double magnifierHeight, double gap)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)
            || !double.IsFinite(viewportWidth) || !double.IsFinite(viewportHeight)
            || !double.IsFinite(magnifierWidth) || !double.IsFinite(magnifierHeight)
            || !double.IsFinite(gap) || viewportWidth <= 0 || viewportHeight <= 0
            || magnifierWidth <= 0 || magnifierHeight <= 0 || gap < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(viewportWidth), "Magnifier geometry must be finite and positive.");
        }

        return (
            PlaceOnAxis(x, viewportWidth, magnifierWidth, gap),
            PlaceOnAxis(y, viewportHeight, magnifierHeight, gap));
    }

    private static int BoundaryOnAxis(double position, int extent)
    {
        if (position <= 0)
        {
            return 0;
        }

        // The pointer cannot move past the last screen pixel to reach the outer edge.
        if (position >= extent - 1)
        {
            return extent;
        }

        return Math.Clamp((int)Math.Round(position), 0, extent);
    }

    private static double PlaceOnAxis(double point, double viewport, double size, double gap)
    {
        point = Math.Clamp(point, 0, viewport);
        var after = point + gap;
        var before = point - gap - size;
        var preferred = after + size <= viewport ? after : before;
        return Math.Clamp(preferred, 0, Math.Max(0, viewport - size));
    }

    private static void ValidatePoint(double x, double y, double scale, int width, int height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(scale)
            || scale <= 0 || width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), "Coordinates and frame dimensions must be valid.");
        }
    }
}
