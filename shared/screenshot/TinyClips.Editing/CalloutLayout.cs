using System.Numerics;
#if WINDOWS
using Windows.Foundation;
using Windows.UI;
#endif

namespace TinyClips.Core.Editing;

/// <summary>Room inside the safe text area for ink that extends beyond the layout box,
/// e.g. an italic j. Zero for text without overhang.</summary>
public readonly record struct CalloutInkInsets(double Left, double Right, double Top)
{
    public RectD Apply(RectD area) => new(area.X + Left, area.Y + Top,
        Math.Max(0, area.Width - Left - Right), Math.Max(0, area.Height - Top));
}

public readonly record struct CalloutMeasurement(double Height, CalloutInkInsets Ink = default, bool UsesSoftWrap = true,
    double WidestLine = 0, int LineCount = 0);

/// <summary>Source-pixel placement, reflow and in-place conversion. The renderer supplies its
/// actual font measurement; automation uses strict fit, while interactive conversion may move
/// a bubble just enough to keep it on the image. Interactive edits may pass a wider
/// <c>fitBounds</c> (in image pixels) when the canvas can grow to fit annotations; omitting it
/// keeps the strict image-only fit.</summary>
public static class CalloutLayout
{
    public static bool TryReflow(ScreenshotAnnotation annotation, int width, int height,
        Func<ScreenshotAnnotation, double, CalloutMeasurement?> measure)
    {
        var old = Body(annotation);
        if (annotation.Points.Count != 1 || measure(annotation, old.Width) is not { } measured) return false;
        var body = old with { Height = measured.Height };
        var p = annotation.Points[0];
        var tip = CalloutGeometry.RebaseTip(new(p.X, p.Y), old, body, annotation.Rotation);
        return TryFit(annotation, body, tip, measured, width, height, allowMove: false);
    }

    public static double WidthCap(int imageWidth, TextBoxStyle style) =>
        Math.Min(imageWidth - style.BorderWidth, Math.Max(.6 * imageWidth, 160));

    public static double AutoWidth(ScreenshotAnnotation annotation, int imageWidth, double naturalWidth,
        Func<ScreenshotAnnotation, double, CalloutMeasurement?> measure)
    {
        var shape = annotation.CalloutShape;
        var style = annotation.TextBoxStyle;
        var cap = WidthCap(imageWidth, style);
        var minimum = CalloutGeometry.BodyExtent(0, shape, style) + 1;
        double Envelope(double text) => Math.Max(minimum, Math.Ceiling(CalloutGeometry.BodyExtent(text, shape, style)));
        var natural = Envelope(naturalWidth);
        if (natural <= cap) return natural;
        if (measure(annotation, cap) is not { UsesSoftWrap: true, WidestLine: > 0 } wrapped) return cap;

        // Wrap once at the cap; the resulting longest line, not the available space, owns
        // the width. Check the real layout again: bearings or rounding can push a glyph
        // onto an extra line when the box is tightened to its advance alone.
        var snug = Envelope(wrapped.WidestLine);
        if (snug >= cap) return cap;
        bool KeepsLines(double w) => measure(annotation, w) is { } m && m.LineCount <= wrapped.LineCount;
        if (KeepsLines(snug)) return snug;
        var fits = cap;
        while (fits - snug > 1)
        {
            var mid = Math.Floor((snug + fits) / 2);
            if (mid <= snug) break;
            if (KeepsLines(mid)) fits = mid; else snug = mid;
        }
        return fits;
    }

    public static bool TryPlace(ScreenshotAnnotation annotation, PointD center, int width, int height,
        Func<ScreenshotAnnotation, double, CalloutMeasurement?> measure, double naturalWidth)
    {
        var style = annotation.TextBoxStyle;
        double lastWidth = double.NaN;
        CalloutMeasurement? last = null;
        CalloutMeasurement? MeasureWidth(double w)
        {
            if (w != lastWidth) { lastWidth = w; last = measure(annotation, w); }
            return last;
        }
        var pointerWidth = annotation.HasExplicitCalloutPointerWidth
            ? annotation.PointerWidth : CalloutAppearance.InitialPointerWidth(annotation.FontSize);
        var preferredWidth = AutoWidth(annotation, width, naturalWidth, (_, w) => MeasureWidth(w));
        if (!CalloutCreationPlacement.TryCreate(width, height, center, style.BorderWidth, style.Padding,
            style.CornerRadius, pointerWidth, w => MeasureWidth(w)?.Height, out var placement,
            annotation.CalloutShape, preferredWidth, WidthCap(width, style), centerAtRequest: true,
            tailLength: CalloutAppearance.InitialTailLength(annotation.FontSize))) return false;

        if (MeasureWidth(placement.Body.Width) is not { } chosen) return false;
        var oldPointerWidth = annotation.PointerWidth;
        annotation.PointerWidth = pointerWidth;
        if (!TryFit(annotation, placement.Body, placement.Tip, chosen, width, height, allowMove: true))
        {
            annotation.PointerWidth = oldPointerWidth;
            return false;
        }
        annotation.IsCalloutAutoWidth = true;
        return true;
    }

    /// <summary>Never replaces the annotation in its list. A failed conversion is a no-op;
    /// the editor commits one history entry only after success.</summary>
    public static bool TryChangeShape(ScreenshotAnnotation annotation, CalloutShape? shape, int width, int height,
        Color key, Func<ScreenshotAnnotation, double, CalloutMeasurement?> measure, Action<ScreenshotAnnotation> measurePlain,
        Func<ScreenshotAnnotation, double> naturalWidth, RectD? fitBounds = null)
    {
        if (annotation.Tool is not (EditTool.Text or EditTool.Callout)) return false;
        if (shape == annotation.TextShape) return true;
        var before = annotation.CaptureSnapshot();
        (annotation.TextBoxStyle, annotation.Color) = CalloutAppearance.ForShape(shape,
            before.TextBoxStyle, before.Color, key, annotation.FontSize, annotation.TextShape);
        return TryFinishEdit(annotation, before, shape, width, height, measure, measurePlain, naturalWidth, fitBounds);
    }

    /// <summary>Finish an inspector or dialog transaction using its final text, font, and look.
    /// Layout is committed once, or all changes (including a shape change) are rolled back.</summary>
    public static bool TryFinishEdit(ScreenshotAnnotation annotation, AnnotationSnapshot before, CalloutShape? shape,
        int width, int height, Func<ScreenshotAnnotation, double, CalloutMeasurement?> measure,
        Action<ScreenshotAnnotation> measurePlain, Func<ScreenshotAnnotation, double> naturalWidth, RectD? fitBounds = null)
    {
        var area = FitArea(fitBounds, width, height);
        var old = new RectD(before.Bounds.X, before.Bounds.Y, before.Bounds.Width, before.Bounds.Height);
        if (annotation.FontSize != before.FontSize)
        {
            annotation.Color = annotation.TextBoxStyle.TextColorAtFontSize(annotation.Color, annotation.FontSize);
            annotation.TextBoxStyle = annotation.TextBoxStyle.AtFontSize(annotation.FontSize);
        }
        annotation.Tool = shape.HasValue ? EditTool.Callout : EditTool.Text;
        annotation.CalloutShape = shape ?? CalloutShape.Rectangle;
        if (shape is null)
        {
            annotation.Points.Clear();
            annotation.CalloutMinimumHeight = 0;
            annotation.IsCalloutAutoWidth = false;
            annotation.UsesCalloutSoftWrap = false;
            annotation.CalloutInk = default;
            measurePlain(annotation); // Restore native non-wrapping text bounds, not a bubble-sized hit target.
            if (before.Tool == EditTool.Text) return true;
            var measured = annotation.Bounds;
            annotation.Bounds = new(old.Center.X - measured.Width / 2, old.Center.Y - measured.Height / 2, measured.Width, measured.Height);
            var outer = annotation.TextBoxStyle.DecoratedBounds(annotation.Bounds);
            var corners = RotatableAnnotationGeometry.Corners(new(outer.X, outer.Y, outer.Width, outer.Height), annotation.Rotation);
            var x0 = corners.Min(p => p.X);
            var x1 = corners.Max(p => p.X);
            var y0 = corners.Min(p => p.Y);
            var y1 = corners.Max(p => p.Y);
            if (x1 - x0 > area.Width + .001 || y1 - y0 > area.Height + .001)
            {
                annotation.RestoreSnapshot(before);
                return false;
            }
            var dx = NudgeInside(x0, x1, area.Left, area.Right);
            var dy = NudgeInside(y0, y1, area.Top, area.Bottom);
            var b = annotation.Bounds;
            annotation.Bounds = new(b.X + dx, b.Y + dy, b.Width, b.Height);
            return true;
        }

        if (before.Tool == EditTool.Callout)
        {
            // Never route an existing callout through new-placement logic: its tip identifies
            // a particular feature in the screenshot, even if the body needs to rewrap.
            var desired = annotation.IsCalloutAutoWidth ? AutoWidth(annotation, width, naturalWidth(annotation), measure) : old.Width;
            if (TryRefitAtTarget(annotation, before, old.Center, desired, width, area, measure)) return true;
        }
        else
        {
            annotation.CalloutMinimumHeight = 0;
            if (TryPlace(annotation, old.Center, width, height, measure, naturalWidth(annotation))) return true;
        }
        annotation.RestoreSnapshot(before);
        return false;
    }

    /// <summary>Both a dragged handle and a keyboard width adjustment take ownership of width.
    /// Merely grabbing a handle, or a resize that cannot fit, does not switch off automatic sizing.</summary>
    public static bool TryResizeWidth(ScreenshotAnnotation a, double left, double newWidth, int width, int height,
        Func<ScreenshotAnnotation, double, CalloutMeasurement?> measure, RectD? fitBounds = null)
    {
        if (Math.Abs(newWidth - a.Bounds.Width) < .001) return true;
        var before = a.CaptureSnapshot();
        a.IsCalloutAutoWidth = false;
        if (TryRefitAtTarget(a, before, new(left + newWidth / 2, Body(a).Center.Y), newWidth, width,
            FitArea(fitBounds, width, height), measure))
            return true;
        a.RestoreSnapshot(before);
        return false;
    }

    private static bool TryRefitAtTarget(ScreenshotAnnotation a, AnnotationSnapshot before, PointD preferred,
        double desiredWidth, int width, RectD area, Func<ScreenshotAnnotation, double, CalloutMeasurement?> measure)
    {
        if (before.Points.Length != 1) return false;
        var old = new RectD(before.Bounds.X, before.Bounds.Y, before.Bounds.Width, before.Bounds.Height);
        var oldTip = new PointD(before.Points[0].X, before.Points[0].Y);
        var aim = RotatableAnnotationGeometry.Rotate(oldTip, old.Center, a.Rotation);
        var needsTail = a.PointerWidth > 0 && HasExposedTip(old, oldTip, before.TextBoxStyle, before.PointerWidth, before.CalloutShape);
        var style = a.TextBoxStyle;
        var cap = WidthCap(width, style);
        const double gap = 8;
        // Try the natural width and original center first. Only automatic bubbles may
        // rewrap at alternate widths when there is no room around their target.
        double[] widths = a.IsCalloutAutoWidth
            ? [desiredWidth, cap, Math.Min(old.Width, cap), cap * .75, Math.Min(cap, aim.X - area.Left - gap - style.BorderWidth),
               Math.Min(cap, area.Right - aim.X - gap - style.BorderWidth), desiredWidth * .75, desiredWidth * .5]
            : [desiredWidth];
        foreach (var w in widths.Distinct())
        {
            if (w <= CalloutGeometry.BodyExtent(0, a.CalloutShape, style) || measure(a, w) is not { } measured) continue;
            var h = measured.Height;
            var body = new RectD(preferred.X - w / 2, preferred.Y - h / 2, w, h);
            var envelope = CalloutGeometry.VisualBounds(body, body.Center, style.CornerRadius, 0,
                a.Rotation, style.BorderWidth, a.CalloutShape);
            if (envelope.Width > area.Width || envelope.Height > area.Height) continue;
            var rx = envelope.Width / 2;
            var ry = envelope.Height / 2;
            PointD Clamp(PointD c) => new(Math.Clamp(c.X, area.Left + rx, area.Right - rx), Math.Clamp(c.Y, area.Top + ry, area.Bottom - ry));
            PointD[] centers = [preferred,
                new(preferred.X, aim.Y - ry - gap), new(preferred.X, aim.Y + ry + gap),
                new(aim.X - rx - gap, preferred.Y), new(aim.X + rx + gap, preferred.Y),
                new(aim.X, aim.Y - ry - gap), new(aim.X, aim.Y + ry + gap),
                new(aim.X - rx - gap, aim.Y), new(aim.X + rx + gap, aim.Y),
                new(area.Left + rx, area.Top + ry), new(area.Right - rx, area.Top + ry),
                new(area.Left + rx, area.Bottom - ry), new(area.Right - rx, area.Bottom - ry)];
            foreach (var center in centers.Select(Clamp).Distinct().OrderBy(c => RotatableAnnotationGeometry.Distance(c, preferred)))
            {
                var placed = body with { X = center.X - w / 2, Y = center.Y - h / 2 };
                var local = RotatableAnnotationGeometry.Rotate(aim, placed.Center, -a.Rotation);
                var stored = new PointD((float)local.X, (float)local.Y);
                if (needsTail && !HasExposedTip(placed, stored, style, a.PointerWidth, a.CalloutShape))
                    continue;
                if (TryFit(a, placed, stored, measured, area, allowMove: false)) return true;
            }
        }
        return false;
    }

    private static bool HasExposedTip(RectD body, PointD tip, TextBoxStyle style, double width, CalloutShape shape)
    {
        if (!CalloutGeometry.HasPointer(body, tip, style.CornerRadius, width, shape)) return false;
        // The trail is measured from the ellipse, but a cloud puff can extend past that
        // ellipse. A dot buried inside the stroked cloud is not a surviving visible target.
        return shape != CalloutShape.Thought || !CalloutGeometry.Contains(body, body.Center,
            style.CornerRadius, 0, shape, tip, style.BorderWidth / 2);
    }

    private static RectD Body(ScreenshotAnnotation a) => new(a.Bounds.X, a.Bounds.Y, a.Bounds.Width, a.Bounds.Height);

    private static RectD FitArea(RectD? fitBounds, int width, int height) =>
        fitBounds is { Width: > 0, Height: > 0 } area ? area : new RectD(0, 0, width, height);

    private static double NudgeInside(double min, double max, double low, double high) =>
        min < low ? low - min : Math.Max(low - min, Math.Min(0, high - max));

    private static bool TryFit(ScreenshotAnnotation a, RectD body, PointD tip, CalloutMeasurement measurement, int width, int height, bool allowMove) =>
        TryFit(a, body, tip, measurement, new RectD(0, 0, width, height), allowMove);

    private static bool TryFit(ScreenshotAnnotation a, RectD body, PointD tip, CalloutMeasurement measurement, RectD area, bool allowMove)
    {
        const double tolerance = 0.001;
        RectD Bounds(RectD b, Vector2 p) => CalloutGeometry.VisualBounds(b, new(p.X, p.Y), a.TextBoxStyle.CornerRadius,
            a.PointerWidth, a.Rotation, a.TextBoxStyle.BorderWidth, a.CalloutShape);
        var storedTip = new Vector2((float)tip.X, (float)tip.Y);
        var visual = Bounds(body, storedTip);
        if (allowMove)
        {
            var dx = NudgeInside(visual.Left, visual.Right, area.Left, area.Right);
            var dy = NudgeInside(visual.Top, visual.Bottom, area.Top, area.Bottom);
            body = body with { X = body.X + dx, Y = body.Y + dy };
            storedTip = new((float)(tip.X + dx), (float)(tip.Y + dy));
            visual = Bounds(body, storedTip);
        }
        if (!(visual.Left >= area.Left - tolerance && visual.Top >= area.Top - tolerance &&
            visual.Right <= area.Right + tolerance && visual.Bottom <= area.Bottom + tolerance)) return false;
        a.Bounds = new Rect(body.X, body.Y, body.Width, body.Height);
        a.CalloutInk = measurement.Ink;
        a.UsesCalloutSoftWrap = measurement.UsesSoftWrap;
        a.Points.Clear();
        a.Points.Add(storedTip);
        return true;
    }
}
