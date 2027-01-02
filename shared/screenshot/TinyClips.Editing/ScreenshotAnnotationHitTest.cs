using System.Numerics;
#if WINDOWS
using Windows.Foundation;
#endif

namespace TinyClips.Core.Editing;

/// <summary>Body hit testing in image pixels. The canvas tests its visible handles in DIPs first.</summary>
public static class ScreenshotAnnotationHitTest
{
    public static T? FindBody<T>(EditTool tool, IReadOnlyList<T> annotations, T? selected, Point pixel,
        Func<int, bool>? hitsInk = null) where T : ScreenshotAnnotation
    {
        if (tool is EditTool.Crop or EditTool.Background) return null;
        if (tool is not (EditTool.Select or EditTool.Text or EditTool.Magnify or EditTool.Spotlight or EditTool.Image))
        {
            // A drawing tool can adjust its selection, never pick another item underneath.
            return selected is not null && Contains(selected, pixel, useLineOutline: true) ? selected : null;
        }

        if (tool == EditTool.Select && annotations.Any(a => a.Tool == EditTool.Image))
        {
            var mask = annotations.LastOrDefault(a => a.Tool == EditTool.Redact && a.RedactStyle == RedactionStyle.Solid
                && Contains(a, pixel, useLineOutline: false));
            if (mask is not null) return mask;
        }
        T? lens = null;
        T? spotlight = null;
        for (var i = annotations.Count - 1; i >= 0; i--)
        {
            var annotation = annotations[i];
            if (tool == EditTool.Text && annotation.Tool is not (EditTool.Text or EditTool.Callout)) continue;
            if (tool == EditTool.Magnify && annotation.Tool != EditTool.Magnify) continue;
            if (tool == EditTool.Spotlight && annotation.Tool != EditTool.Spotlight) continue;
            if (tool == EditTool.Image && annotation.Tool != EditTool.Image) continue;
            // Ink beyond the touch bounds (e.g. a miter tip) competes in the same layer order.
            if (!Contains(annotation, pixel, useLineOutline: false) && hitsInk?.Invoke(i) != true) continue;
            // Spotlights are drawn below everything, lenses below all other annotations.
            if (annotation.Tool == EditTool.Spotlight)
            {
                spotlight ??= annotation;
                continue;
            }
            if (annotation.Tool != EditTool.Magnify) return annotation;
            lens ??= annotation;
        }
        return lens ?? spotlight;
    }

    private static bool Contains(ScreenshotAnnotation ann, Point pixel, bool useLineOutline)
    {
        var b = InteractionBounds(ann);
        var point = new PointD(pixel.X, pixel.Y);
        // Only the spotlight's opening responds; the tinted area never intercepts a click.
        if (ann.Tool == EditTool.Spotlight) return SpotlightGeometry.InOpening(pixel, b, ann.Spotlight.Sanitized().Shape);
        if (ann.Tool == EditTool.Magnify)
            return RotatableAnnotationGeometry.Distance(point, new(b.X + b.Width / 2, b.Y + b.Height / 2)) <= b.Width / 2;
        if (ann.Tool == EditTool.Callout && ann.Points.Count == 1)
        {
            point = RotatableAnnotationGeometry.Rotate(point, new RectD(b.X, b.Y, b.Width, b.Height).Center, -ann.Rotation);
            var tip = new PointD(ann.Points[0].X, ann.Points[0].Y);
            return CalloutGeometry.Contains(new RectD(b.X, b.Y, b.Width, b.Height), tip,
                ann.TextBoxStyle.CornerRadius, ann.PointerWidth, ann.CalloutShape, point, ann.TextBoxStyle.BorderWidth / 2 + 6);
        }
        if (ann.Tool is EditTool.Emoji or EditTool.Pointer || ann.IsRotated)
        {
            return RotatableAnnotationGeometry.Contains(point, new RectD(b.X, b.Y, b.Width, b.Height),
                ann.Rotation, padding: ann.Thickness + 6);
        }

        var pad = ann.Thickness + ann.OutlineWidth + 6;
        if (ann.Tool == EditTool.Arrow || (useLineOutline && ann.Tool == EditTool.Line))
        {
            // Endpoints are tested by the canvas. A press far from the visible shaft of a
            // selected diagonal line must start a drawing, even within its axis-aligned bounds.
            // Explicit Select keeps its more forgiving historical bounds test for lines.
            var (s, e) = Segment(ann);
            var start = new PointD(s.X, s.Y);
            var end = new PointD(e.X, e.Y);
            if (ann.Tool == EditTool.Arrow && ArrowGeometry.DistanceToCurve(point, start, end, ann.Arrow.Bend) <= pad)
                return true;
            var outline = ann.Tool == EditTool.Line
                ? LineGeometry.Outline(start, end, ann.Thickness, ann.StartCap, ann.EndCap)
                : ArrowGeometry.Build(start, end, ann.Thickness, ann.Arrow, ann.StartCap, ann.LineJoin, sizeScale: ann.SizeScale).Points;
            var reach = ann.StrokeAlignment == StrokeAlignment.Inside ? 0 : ann.OutlineWidth;
            return ArrowGeometry.OutlineContains(outline, point, reach + 6);
        }

        return new Rect(b.X - pad, b.Y - pad, b.Width + pad * 2, b.Height + pad * 2).Contains(pixel);
    }

    public static Rect InteractionBounds(ScreenshotAnnotation ann)
    {
        var bounds = NormalizeBounds(ann.Bounds);
        return ann.Tool == EditTool.Text ? ann.TextBoxStyle.DecoratedBounds(bounds) : bounds;
    }

    public static Rect NormalizeBounds(Rect b) =>
        new(b.Width < 0 ? b.X + b.Width : b.X, b.Height < 0 ? b.Y + b.Height : b.Y,
            Math.Abs(b.Width), Math.Abs(b.Height));

    public static (Vector2 Start, Vector2 End) Segment(ScreenshotAnnotation ann)
    {
        if (ann.Points.Count >= 2) return (ann.Points[0], ann.Points[^1]);
        var start = new Vector2((float)ann.Bounds.X, (float)ann.Bounds.Y);
        return (start, start);
    }
}
