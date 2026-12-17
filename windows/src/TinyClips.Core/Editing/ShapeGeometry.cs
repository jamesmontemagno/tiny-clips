namespace TinyClips.Core.Editing;

/// <summary>The shapes the Shape tool draws. Setting ids match the macOS app and the Agent API.</summary>
public enum ShapeKind
{
    Rectangle,
    Ellipse,
    Star,
    Triangle,
    Diamond,
    Polygon,
    Heart,
    Checkmark,
    XMark,
}

/// <summary>Star and polygon parameters, clamped to the ranges shared through <c>shared/screenshot/fixtures/shapes</c>.</summary>
public readonly record struct ShapeOptions
{
    public const int MinimumStarPoints = 4;
    public const int MaximumStarPoints = 12;
    public const int DefaultStarPoints = 5;
    public const double MinimumStarInnerRatio = 0.2;
    public const double MaximumStarInnerRatio = 0.9;
    public const double DefaultStarInnerRatio = 0.45;
    public const int MinimumPolygonSides = 5;
    public const int MaximumPolygonSides = 12;
    public const int DefaultPolygonSides = 6;

    public ShapeOptions(int starPoints, double starInnerRatio, int polygonSides)
    {
        StarPoints = Math.Clamp(starPoints, MinimumStarPoints, MaximumStarPoints);
        StarInnerRatio = ClampStarInnerRatio(starInnerRatio);
        PolygonSides = Math.Clamp(polygonSides, MinimumPolygonSides, MaximumPolygonSides);
    }

    public int StarPoints { get; init; }
    public double StarInnerRatio { get; init; }
    public int PolygonSides { get; init; }

    public static ShapeOptions Default => new(DefaultStarPoints, DefaultStarInnerRatio, DefaultPolygonSides);

    /// <summary>Resolves raw values: non-finite or missing take the default, integers round half away from zero.</summary>
    public static ShapeOptions Resolve(double? starPoints, double? starInnerRatio, double? polygonSides) => new(
        ClampStarPoints(starPoints),
        ClampStarInnerRatio(starInnerRatio),
        ClampPolygonSides(polygonSides));

    public static int ClampStarPoints(double? value) =>
        ClampInteger(value, MinimumStarPoints, MaximumStarPoints, DefaultStarPoints);

    public static int ClampPolygonSides(double? value) =>
        ClampInteger(value, MinimumPolygonSides, MaximumPolygonSides, DefaultPolygonSides);

    public static double ClampStarInnerRatio(double? value) =>
        value is { } v && double.IsFinite(v)
            ? Math.Clamp(v, MinimumStarInnerRatio, MaximumStarInnerRatio)
            : DefaultStarInnerRatio;

    private static int ClampInteger(double? value, int minimum, int maximum, int fallback) =>
        value is { } v && double.IsFinite(v)
            ? (int)Math.Clamp(Math.Round(v, MidpointRounding.AwayFromZero), minimum, maximum)
            : fallback;
}

/// <summary>The Shape tool's remembered choices: the last kind drawn and each shape's own options.</summary>
public readonly record struct ScreenshotShapeDefaults(ShapeKind Kind, ShapeOptions Options, double CornerRadius)
{
    public static ScreenshotShapeDefaults Default => new(ShapeKind.Rectangle, ShapeOptions.Default, 0);
}

/// <summary>One cubic Bézier segment of a curved outline.</summary>
public readonly record struct CubicSegment(PointD Control1, PointD Control2, PointD End);

/// <summary>
/// A shape's outline stretched to its bounds. Polygonal and open shapes use <see cref="Subpaths"/>;
/// the heart uses <see cref="Start"/> and <see cref="Curves"/>. Rectangles and ellipses keep their
/// own rectangle math and return neither.
/// </summary>
public sealed record ShapeOutline(
    ShapeKind Kind,
    bool IsClosed,
    IReadOnlyList<IReadOnlyList<PointD>> Subpaths,
    PointD Start,
    IReadOnlyList<CubicSegment> Curves);

/// <summary>Unit-box outlines (y-down) for every <see cref="ShapeKind"/>, matching the macOS renderer.</summary>
public static class ShapeGeometry
{
    public const double MaximumCornerRadius = 100;

    /// <summary>The miter limit both renderers use (Direct2D's default): a miter reaches at most this many half widths.</summary>
    public const double MiterLimit = 10;

    public static string SettingId(this ShapeKind kind) => kind.ToString().ToLowerInvariant();

    public static bool TryParseSettingId(string? id, out ShapeKind kind)
    {
        foreach (var candidate in Enum.GetValues<ShapeKind>())
        {
            if (string.Equals(candidate.SettingId(), id, StringComparison.Ordinal))
            {
                kind = candidate;
                return true;
            }
        }

        kind = ShapeKind.Rectangle;
        return false;
    }

    /// <summary>Checkmarks and X marks are open strokes: never filled and never stroke-aligned.</summary>
    public static bool IsClosed(this ShapeKind kind) => kind is not (ShapeKind.Checkmark or ShapeKind.XMark);

    public static bool IsFillable(this ShapeKind kind) => kind.IsClosed();

    /// <summary>The display name used by toolbars, inspectors and accessibility.</summary>
    public static string DisplayName(this ShapeKind kind) => kind switch
    {
        ShapeKind.XMark => "X mark",
        _ => kind.ToString(),
    };

    public static double ClampCornerRadius(double radius, double width, double height)
    {
        var limit = Math.Max(0, Math.Min(Math.Abs(width), Math.Abs(height)) / 2);
        return double.IsFinite(radius) ? Math.Clamp(radius, 0, limit) : 0;
    }

    /// <summary>
    /// The corner a drag from <paramref name="anchor"/> to <paramref name="point"/> reaches when
    /// Shift keeps a shape's sides equal, drawing it or dragging a corner: as far from the anchor
    /// on both axes as the farther of the two, toward the pointer. On an axis the pointer is level
    /// with the anchor, it goes the fallback way: 1 for right or down, -1 for left or up.
    /// </summary>
    public static PointD EvenSidedCorner(PointD anchor, PointD point, int fallbackX = 1, int fallbackY = 1)
    {
        var dx = point.X - anchor.X;
        var dy = point.Y - anchor.Y;
        var side = Math.Max(Math.Abs(dx), Math.Abs(dy));
        var signX = dx > 0 ? 1 : dx < 0 ? -1 : fallbackX < 0 ? -1 : 1;
        var signY = dy > 0 ? 1 : dy < 0 ? -1 : fallbackY < 0 ? -1 : 1;
        return new PointD(anchor.X + signX * side, anchor.Y + signY * side);
    }

    /// <summary>
    /// The side of an even-sided shape, turned about its center, whose corners are
    /// <paramref name="cornerDistance"/> from it: Shift while dragging a turned shape's corner.
    /// </summary>
    public static double EvenSideForCornerDistance(double cornerDistance) => Math.Abs(cornerDistance) * Math.Sqrt(2);

    /// <summary>
    /// Where a shape turned <paramref name="degrees"/> about the center of <paramref name="bounds"/>
    /// is stretched to when a corner is dragged to <paramref name="point"/> without Shift: it keeps
    /// its center and turn, and its dragged corner is under the pointer in its own frame, so its
    /// proportions follow the pointer. Each side is at least <paramref name="minimumSide"/>.
    /// </summary>
    public static RectD RotatedBoundsReaching(RectD bounds, double degrees, PointD point, double minimumSide = 2)
    {
        var center = bounds.Center;
        var local = RotatableAnnotationGeometry.Rotate(point, center, -degrees);
        var width = Math.Max(Math.Abs(local.X - center.X) * 2, minimumSide);
        var height = Math.Max(Math.Abs(local.Y - center.Y) * 2, minimumSide);
        return new RectD(center.X - (width / 2), center.Y - (height / 2), width, height);
    }

    public static ShapeOutline Outline(ShapeKind kind, RectD bounds, ShapeOptions options)
    {
        var clamped = new ShapeOptions(options.StarPoints, options.StarInnerRatio, options.PolygonSides);
        IReadOnlyList<IReadOnlyList<PointD>> Map(params (double X, double Y)[][] subpaths) =>
            subpaths.Select(path => (IReadOnlyList<PointD>)path.Select(p => Point(bounds, p.X, p.Y)).ToArray()).ToArray();

        switch (kind)
        {
            case ShapeKind.Triangle:
                return Polygonal(kind, Map([(0.5, 0), (1, 1), (0, 1)]));
            case ShapeKind.Diamond:
                return Polygonal(kind, Map([(0.5, 0), (1, 0.5), (0.5, 1), (0, 0.5)]));
            case ShapeKind.Polygon:
                return Polygonal(kind, Map(Radial(clamped.PolygonSides, _ => 0.5)));
            case ShapeKind.Star:
            {
                var inner = 0.5 * clamped.StarInnerRatio;
                return Polygonal(kind, Map(Radial(clamped.StarPoints * 2, k => k % 2 == 0 ? 0.5 : inner)));
            }
            case ShapeKind.Checkmark:
                return Polygonal(kind, Map([(0, 0.55), (0.36, 0.9), (1, 0.1)]));
            case ShapeKind.XMark:
                return Polygonal(kind, Map([(0, 0), (1, 1)], [(1, 0), (0, 1)]));
            case ShapeKind.Heart:
            {
                CubicSegment Curve(double c1x, double c1y, double c2x, double c2y, double ex, double ey) =>
                    new(Point(bounds, c1x, c1y), Point(bounds, c2x, c2y), Point(bounds, ex, ey));
                return new ShapeOutline(kind, true, [], Point(bounds, 0.5, 0.22),
                [
                    Curve(0.38, 0.02, 0, 0.04, 0, 0.36),
                    Curve(0, 0.62, 0.3, 0.8, 0.5, 1),
                    Curve(0.7, 0.8, 1, 0.62, 1, 0.36),
                    Curve(1, 0.04, 0.62, 0.02, 0.5, 0.22),
                ]);
            }
            default:
                return new ShapeOutline(kind, true, [], default, []);
        }
    }

    /// <summary>
    /// Conservative bounds of <paramref name="outline"/> stroked <paramref name="halfWidth"/> to each side.
    /// Mitered corners reach <c>halfWidth / sin(angle / 2)</c> past their vertex, capped at
    /// <see cref="MiterLimit"/> half widths, so a sharp star tip is not cut off. Round and bevel joins
    /// never reach past the half width. Open ends are covered by the half width on every side.
    /// </summary>
    public static RectD StrokedBounds(ShapeOutline outline, double halfWidth, StrokeJoin join)
    {
        var h = double.IsFinite(halfWidth) ? Math.Max(0, halfWidth) : 0;
        var points = outline.Subpaths.SelectMany(path => path)
            .Concat(outline.Curves.Count > 0 ? [outline.Start] : [])
            .Concat(outline.Curves.SelectMany(curve => new[] { curve.Control1, curve.Control2, curve.End }))
            .ToArray();
        if (points.Length == 0)
        {
            return default;
        }

        double minX = points.Min(p => p.X) - h, minY = points.Min(p => p.Y) - h;
        double maxX = points.Max(p => p.X) + h, maxY = points.Max(p => p.Y) + h;
        if (join == StrokeJoin.Miter && h > 0)
        {
            foreach (var (vertex, before, after) in Corners(outline))
            {
                var reach = MiterReach(vertex, before, after, h);
                minX = Math.Min(minX, vertex.X - reach);
                minY = Math.Min(minY, vertex.Y - reach);
                maxX = Math.Max(maxX, vertex.X + reach);
                maxY = Math.Max(maxY, vertex.Y + reach);
            }
        }

        return new RectD(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>How far a miter at <paramref name="vertex"/>, between edges toward the two neighbors, reaches from it.</summary>
    public static double MiterReach(PointD vertex, PointD before, PointD after, double halfWidth)
    {
        var (ax, ay) = (before.X - vertex.X, before.Y - vertex.Y);
        var (bx, by) = (after.X - vertex.X, after.Y - vertex.Y);
        var lengths = Math.Sqrt(ax * ax + ay * ay) * Math.Sqrt(bx * bx + by * by);
        var cap = MiterLimit * halfWidth;
        if (lengths <= 1e-12)
        {
            return halfWidth;
        }

        var angle = Math.Acos(Math.Clamp((ax * bx + ay * by) / lengths, -1, 1));
        var sine = Math.Sin(angle / 2);
        return sine <= halfWidth / cap ? cap : Math.Max(halfWidth, halfWidth / sine);
    }

    // Every joined vertex with the points that set its two edge directions: control points for the heart.
    private static IEnumerable<(PointD Vertex, PointD Before, PointD After)> Corners(ShapeOutline outline)
    {
        foreach (var path in outline.Subpaths)
        {
            var count = path.Count;
            for (var i = 0; i < count; i++)
            {
                if (!outline.IsClosed && (i == 0 || i == count - 1))
                {
                    continue;
                }

                yield return (path[i], path[(i + count - 1) % count], path[(i + 1) % count]);
            }
        }

        var curves = outline.Curves;
        for (var i = 0; i < curves.Count; i++)
        {
            var next = curves[(i + 1) % curves.Count];
            yield return (curves[i].End, curves[i].Control2, next.Control1);
        }
    }

    private static ShapeOutline Polygonal(ShapeKind kind, IReadOnlyList<IReadOnlyList<PointD>> subpaths) =>
        new(kind, kind.IsClosed(), subpaths, default, []);

    private static (double X, double Y)[] Radial(int count, Func<int, double> radius) =>
        Enumerable.Range(0, count).Select(k =>
        {
            var angle = -Math.PI / 2 + 2 * Math.PI * k / count;
            var r = radius(k);
            return (0.5 + r * Math.Cos(angle), 0.5 + r * Math.Sin(angle));
        }).ToArray();

    private static PointD Point(RectD bounds, double x, double y) =>
        new(bounds.X + x * bounds.Width, bounds.Y + y * bounds.Height);
}
