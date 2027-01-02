#if WINDOWS
using Windows.Foundation;
#endif
using System.Numerics;

namespace TinyClips.Core.Editing;

/// <summary>Unstroked geometry and painted ink, both measured in source pixels after rotation.</summary>
public sealed record AnnotationStrokeBounds(RectD Body, RectD Ink);

/// <summary>
/// Extra canvas space, in image pixels, that annotations drawn past the screenshot edge need on
/// each side. Each frame side uses the larger of the even padding and this overflow, so padding that already fits is reused; the frame preset and alignment then apply.
/// </summary>
public readonly record struct AnnotationOverflow(double Left, double Top, double Right, double Bottom)
{
    public static AnnotationOverflow Zero => default;

    public bool IsZero => Left <= 0 && Top <= 0 && Right <= 0 && Bottom <= 0;

    /// <summary>Clamps every side to a finite, non-negative value.</summary>
    public AnnotationOverflow Sanitized() => new(Safe(Left), Safe(Top), Safe(Right), Safe(Bottom));

    public AnnotationOverflow Scale(double scale) => new(Left * scale, Top * scale, Right * scale, Bottom * scale);

    private static double Safe(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}

/// <summary>
/// Works out how far vector annotations reach past the image so the exported canvas can grow on
/// just those sides. Image-only tools (redaction) are ignored because they stay clipped to the image.
/// </summary>
public static class AnnotationOverflowMath
{
    /// <summary>Breathing room, in image pixels, kept between an overflowing annotation and the canvas edge.</summary>
    public const double DefaultMargin = 8;

    /// <summary>
    /// The per-side overflow for <paramref name="annotations"/> drawn on a
    /// <paramref name="imageWidth"/> × <paramref name="imageHeight"/> image. Each side is rounded
    /// up to whole pixels and capped at the image's size along that axis. When the renderer supplies
    /// <paramref name="strokeBounds"/>, cap placement but let the painted edge extend past that cap.
    /// </summary>
    public static AnnotationOverflow Compute(
        IEnumerable<AnnotationSnapshot> annotations,
        double imageWidth,
        double imageHeight,
        double margin = DefaultMargin,
        Func<AnnotationSnapshot, AnnotationStrokeBounds?>? strokeBounds = null)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return AnnotationOverflow.Zero;
        }

        double left = 0, top = 0, right = 0, bottom = 0;
        foreach (var annotation in annotations)
        {
            if (!annotation.Tool.CanOverflowImage()) continue;
            var stroke = strokeBounds?.Invoke(annotation);
            if ((stroke?.Ink ?? VisualBounds(annotation)) is not { } bounds) continue;
            var body = stroke?.Body ?? bounds;
            left = Math.Max(left, Side(-bounds.Left, imageWidth, body.Left - bounds.Left, margin));
            top = Math.Max(top, Side(-bounds.Top, imageHeight, body.Top - bounds.Top, margin));
            right = Math.Max(right, Side(bounds.Right - imageWidth, imageWidth, bounds.Right - body.Right, margin));
            bottom = Math.Max(bottom, Side(bounds.Bottom - imageHeight, imageHeight, bounds.Bottom - body.Bottom, margin));
        }

        return new AnnotationOverflow(left, top, right, bottom);
    }

    /// <summary>
    /// Conservative rendered bounds of one annotation in image pixels, including stroke, arrow
    /// heads, outlines, text box decoration, callout pointer, rotation and pointer shadow.
    /// Returns <c>null</c> when the annotation draws nothing measurable.
    /// </summary>
    public static RectD? VisualBounds(AnnotationSnapshot ann)
    {
        switch (ann.Tool)
        {
            case EditTool.Arrow:
            {
                var (start, end) = Segment(ann);
                var outline = ArrowGeometry.Build(start, end, ann.Thickness, ann.Arrow, ann.StartCap, ann.LineJoin, sizeScale: ann.SizeScale).Points;
                return Grow(outline.Count > 0 ? Union(outline) : Union([start, end]), StrokeOutset(ann));
            }
            case EditTool.Line:
            {
                var (start, end) = Segment(ann);
                var outline = LineGeometry.Outline(start, end, ann.Thickness, ann.StartCap, ann.EndCap);
                return Grow(outline.Count > 0 ? Union(outline) : Union([start, end]), StrokeOutset(ann));
            }
            case EditTool.Pen:
            {
                if (ann.Points.IsDefaultOrEmpty)
                {
                    return Rect(ann.Bounds);
                }
                return Grow(Union(ann.Points.Select(ToPoint)), Math.Max(0, ann.Thickness) / 2);
            }
            case EditTool.Rectangle:
            case EditTool.Ellipse:
            case EditTool.Shape when ann.Shape is ShapeKind.Rectangle or ShapeKind.Ellipse:
                return Rotated(Grow(Rect(ann.Bounds), Math.Max(0, ann.Thickness)), ann.IsRotated ? ann.Rotation : 0);
            case EditTool.Shape:
            {
                var body = Rect(ann.Bounds);
                var outline = ShapeGeometry.Outline(ann.Shape, body, ann.ShapeOptions);
                var stroked = ShapeGeometry.StrokedBounds(outline, StrokeOutset(ann), ann.LineJoin);
                var grown = Grow(body, Math.Max(0, ann.Thickness));
                var reach = Union([new PointD(grown.Left, grown.Top), new PointD(grown.Right, grown.Bottom),
                    new PointD(stroked.Left, stroked.Top), new PointD(stroked.Right, stroked.Bottom)]);
                // A miter can reach farther on one side, so turn the reach about the shape's own center as rendering does.
                return RotatedAbout(reach, body.Center, ann.IsRotated ? ann.Rotation : 0);
            }
            case EditTool.Text:
            {
                var decorated = Rect(ann.TextBoxStyle.DecoratedBounds(ann.Bounds));
                return Rotated(decorated, ann.IsRotated ? ann.Rotation : 0);
            }
            case EditTool.Callout:
            {
                var body = Rect(ann.Bounds);
                if (ann.Points.IsDefaultOrEmpty)
                {
                    return Rotated(Grow(body, ann.TextBoxStyle.BorderWidth / 2), ann.Rotation);
                }
                var tip = ToPoint(ann.Points[0]);
                return CalloutGeometry.VisualBounds(body, tip, ann.TextBoxStyle.CornerRadius, ann.PointerWidth,
                    ann.Rotation, ann.TextBoxStyle.BorderWidth, ann.CalloutShape);
            }
            case EditTool.Emoji:
                return Rotated(Rect(ann.Bounds), ann.IsRotated ? ann.Rotation : 0);
            case EditTool.Image:
            {
                var body = Rotated(Rect(ann.Bounds), ann.IsRotated ? ann.Rotation : 0);
                var shadow = ann.ImageAppearance.DropShadow;
                if (!shadow.Enabled || shadow.Opacity <= 0) return body;
                // ShadowEffect uses half the blur as sigma. Include its three-sigma reach.
                var reach = shadow.Blur * 1.5;
                return Union([new(body.Left, body.Top), new(body.Right, body.Bottom),
                    new(body.Left + shadow.OffsetX - reach, body.Top + shadow.OffsetY - reach),
                    new(body.Right + shadow.OffsetX + reach, body.Bottom + shadow.OffsetY + reach)]);
            }
            case EditTool.Pointer:
            {
                var pointer = ann.Pointer ?? PointerAppearance.Default;
                var body = Rotated(Grow(Rect(ann.Bounds), Math.Max(0, pointer.StrokeWidth) / 2), ann.IsRotated ? ann.Rotation : 0);
                var shadow = pointer.Shadow;
                if (!shadow.Enabled || shadow.Opacity <= 0)
                {
                    return body;
                }
                var blur = Math.Max(0, shadow.Blur);
                var shadowRect = Grow(new RectD(body.X + shadow.OffsetX, body.Y + shadow.OffsetY, body.Width, body.Height), blur);
                return Union([new PointD(body.Left, body.Top), new PointD(body.Right, body.Bottom),
                    new PointD(shadowRect.Left, shadowRect.Top), new PointD(shadowRect.Right, shadowRect.Bottom)]);
            }
            case EditTool.Magnify:
                return Rect(MagnifyLens.VisualBounds(ann.Bounds));
            case EditTool.Counter:
                return Rect(ann.Bounds);
            default:
                return null;
        }
    }

    private static double Side(double reach, double axis, double ink, double margin)
    {
        if (reach <= 0.001) return 0;
        // Fit and center can scale ink beyond the picker. Leave integer render dimensions room for two sides and a 16:9 preset.
        var limit = axis + Math.Ceiling(Math.Clamp(ink, 0, int.MaxValue / 4));
        return Math.Min(limit, Math.Ceiling(reach + Math.Max(0, margin)));
    }

    /// <summary>How far a border extends beyond the path, before accounting for joins.</summary>
    public static double StrokeOutset(AnnotationSnapshot ann)
    {
        var width = ann.Tool switch
        {
            EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape => ann.Thickness,
            EditTool.Arrow or EditTool.Line when ann.OutlineColor.A != 0 => ann.OutlineWidth,
            _ => 0,
        };
        if (width <= 0) return 0;
        if (!ann.Tool.UsesAlignment(ann.Shape)) return width / 2;
        return ann.StrokeAlignment switch
        {
            StrokeAlignment.Inside => 0,
            StrokeAlignment.Outside => width,
            _ => width / 2,
        };
    }

    private static (PointD Start, PointD End) Segment(AnnotationSnapshot ann)
    {
        if (!ann.Points.IsDefaultOrEmpty && ann.Points.Length >= 2)
        {
            return (ToPoint(ann.Points[0]), ToPoint(ann.Points[^1]));
        }
        var start = new PointD(ann.Bounds.X, ann.Bounds.Y);
        return (start, start);
    }

    private static PointD ToPoint(Vector2 p) => new(p.X, p.Y);

    private static RectD Rect(Rect rect)
    {
        var normalized = ScreenshotAnnotationHitTest.NormalizeBounds(rect);
        return new RectD(normalized.X, normalized.Y, normalized.Width, normalized.Height);
    }

    private static RectD Grow(RectD rect, double amount) =>
        new(rect.X - amount, rect.Y - amount, rect.Width + amount * 2, rect.Height + amount * 2);

    private static RectD Rotated(RectD rect, double degrees) =>
        Math.Abs(degrees) > 0.001 ? Union(RotatableAnnotationGeometry.Corners(rect, degrees)) : rect;

    private static RectD RotatedAbout(RectD rect, PointD center, double degrees) =>
        Math.Abs(degrees) > 0.001
            ? Union(new[]
            {
                new PointD(rect.Left, rect.Top), new PointD(rect.Right, rect.Top),
                new PointD(rect.Left, rect.Bottom), new PointD(rect.Right, rect.Bottom),
            }.Select(corner => RotatableAnnotationGeometry.Rotate(corner, center, degrees)))
            : rect;

    private static RectD Union(IEnumerable<PointD> points)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var p in points)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }
        return double.IsFinite(minX) ? new RectD(minX, minY, maxX - minX, maxY - minY) : default;
    }
}
