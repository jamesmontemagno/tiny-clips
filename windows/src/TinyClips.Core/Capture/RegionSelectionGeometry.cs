namespace TinyClips.Core.Capture;

/// <summary>Only layout and click slop use DIPs. The crop edge and the sampled pixel can differ.</summary>
public readonly record struct RegionPointerPosition(
    (double X, double Y) Dips, (int X, int Y) Edge, (int X, int Y) Pixel);

/// <summary>Maps region-picker coordinates to the physical pixels of one monitor.</summary>
public static class RegionSelectionGeometry
{
    public static RegionPointerPosition MousePosition(
        int x, int y, double scale, int frameWidth, int frameHeight)
    {
        ValidatePoint(x, y, scale, frameWidth, frameHeight);
        return new(
            (x / scale, y / scale),
            (BoundaryOnAxis(x, frameWidth), BoundaryOnAxis(y, frameHeight)),
            (Math.Clamp(x, 0, frameWidth - 1), Math.Clamp(y, 0, frameHeight - 1)));
    }

    public static RegionPointerPosition PointerEvent(
        double x, double y, double scale, int frameWidth, int frameHeight, bool mouse,
        ((int X, int Y) From, RegionPointerPosition To)? warp = null)
    {
        if (!mouse)
        {
            return new((x, y), Boundary(x, y, scale, frameWidth, frameHeight),
                PixelAt(x, y, scale, frameWidth, frameHeight));
        }

        // Recover the integer mouse pixel from the event's single-precision DIPs. A queued press
        // belongs to that pixel, not the live cursor, unless we just warped it ourselves.
        ValidatePoint(x, y, scale, frameWidth, frameHeight);
        var pixel = (X: (int)Math.Round(x * scale), Y: (int)Math.Round(y * scale));
        return warp is { } move && (pixel == move.From || pixel == move.To.Pixel)
            ? move.To
            : MousePosition(pixel.X, pixel.Y, scale, frameWidth, frameHeight);
    }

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

    public static ((double X, double Y) Primary, (double X, double Y)? Secondary) PlaceMagnifiers(
        (double X, double Y) primary, (double X, double Y) opposite,
        double viewportWidth, double viewportHeight, double width, double height, double gap)
    {
        bool Covers((double X, double Y) origin, (double X, double Y) point) =>
            point.X >= origin.X && point.X <= origin.X + width
            && point.Y >= origin.Y && point.Y <= origin.Y + height;

        void Candidates((double X, double Y) point, (double X, double Y) preferred,
            (double X, double Y) other, Span<(double X, double Y)> origins)
        {
            var right = Math.Max(0, viewportWidth - width);
            var bottom = Math.Max(0, viewportHeight - height);
            var x = Math.Clamp(preferred.X > point.X ? point.X - gap - width : point.X + gap, 0, right);
            var y = Math.Clamp(preferred.Y > point.Y ? point.Y - gap - height : point.Y + gap, 0, bottom);
            origins[0] = preferred;
            origins[1] = (x, preferred.Y);
            origins[2] = (preferred.X, y);
            origins[3] = (x, y);
            origins[4] = (Math.Min(right, other.X + width + gap), other.Y);
            origins[5] = (Math.Max(0, other.X - gap - width), other.Y);
            origins[6] = (other.X, Math.Min(bottom, other.Y + height + gap));
            origins[7] = (other.X, Math.Max(0, other.Y - gap - height));
            origins[8] = (0, 0);
            origins[9] = (right, 0);
            origins[10] = (0, bottom);
            origins[11] = (right, bottom);
        }

        var start = PlaceMagnifier(primary.X, primary.Y, viewportWidth, viewportHeight, width, height, gap);
        var end = PlaceMagnifier(opposite.X, opposite.Y, viewportWidth, viewportHeight, width, height, gap);
        Span<(double X, double Y)> first = stackalloc (double, double)[12];
        Span<(double X, double Y)> second = stackalloc (double, double)[12];
        Candidates(primary, start, end, first);
        Candidates(opposite, end, start, second);
        (double X, double Y)? fallback = null;
        foreach (var a in first)
        {
            if (Covers(a, primary) || Covers(a, opposite)) continue;
            fallback ??= a;
            foreach (var b in second)
            {
                if (Math.Abs(a.X - b.X) < width && Math.Abs(a.Y - b.Y) < height) continue;
                if (!Covers(b, primary) && !Covers(b, opposite)) return (a, b);
            }
        }

        // On very small displays leave the primary visible rather than painting over it.
        return (fallback ?? first[0], null);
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
