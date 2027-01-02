using System.Collections.Immutable;
using System.Numerics;

namespace TinyClips.Photo;

public static class PhotoTools
{
    public static ScreenshotLookStyle DefaultStyle(PhotoAsset source, PhotoLook? preferences = null)
    {
        var current = AutomaticStyle(Math.Min(source.Width, source.Height));
        if (preferences?.DefaultSide is not { } side) return current;
        var automatic = AutomaticStyle(side).Tools;
        var tools = current.Tools.RememberChanges(automatic, preferences.Style.Tools);
        // RememberChanges treats a label as one setting. Rebase its automatic metrics even after a color edit.
        LookText Label(CalloutShape? shape)
        {
            var label = tools.Labels.For(shape);
            var before = automatic.Labels.For(shape);
            if (label.Size != before.Size) return label;
            var next = current.Tools.Labels.For(shape);
            var box = label.Box;
            return label with { Size = next.Size, Box = box with
            {
                Padding = box.Overrides.HasFlag(TextStyleOverrides.Padding) ? box.Padding : next.Box.Padding,
                CornerRadius = box.Overrides.HasFlag(TextStyleOverrides.Radius) ? box.CornerRadius : next.Box.CornerRadius,
            } };
        }
        return current with { Tools = tools with { Redaction = RedactionStyle.Solid,
            Labels = new(Label(null), Label(CalloutShape.Rectangle), Label(CalloutShape.Oval), Label(CalloutShape.Thought)) } };
    }

    private static ScreenshotLookStyle AutomaticStyle(double side)
    {
        var ink = CalloutAppearance.AgentKey;
        var tools = ScreenshotLookTools.Default.WithPaint(new(ink, Math.Clamp(Math.Round(side / 80), 2, 40),
            default, InkColor.White, 0, InkColor.White, null, null, null));
        var size = Math.Clamp(Math.Round(side / 18), 10, 240);
        LookText Label(CalloutShape? shape) => new(ink, null, CalloutAppearance.Starter(shape, ink, size).Style,
            "sans-serif", size, true, false, false, false, null);
        return new(new(LookBackdrop.None, null, null, null, 0, 0, 0, LookFrame.Default), tools with
        {
            Labels = new(Label(null), Label(CalloutShape.Rectangle), Label(CalloutShape.Oval), Label(CalloutShape.Thought)),
            PointerSize = Math.Clamp(side / 9, 30, 600), Redaction = RedactionStyle.Solid,
        });
    }

    public static ScreenshotAnnotation Mutable(AnnotationSnapshot mark)
    {
        var mutable = new ScreenshotAnnotation();
        mutable.RestoreSnapshot(mark);
        return mutable;
    }

    public static RectD VisualBounds(AnnotationSnapshot mark) =>
        MarkRenderer.StrokeBounds(mark)?.Ink ?? ScreenshotCropFrame.VisualBounds(mark);

    public static Vector2 Vector(PointD p) => new((float)p.X, (float)p.Y);
    public static PointD Point(Vector2 p) => new(p.X, p.Y);
    public static RectD Box(PointD a, PointD b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
    public static RectD Centered(PointD center, double width, double height) => new(center.X - width / 2, center.Y - height / 2, width, height);

    public static AnnotationSnapshot Template(PhotoScene scene, EditTool tool, ShapeKind shape = ShapeKind.Rectangle,
        CalloutShape label = CalloutShape.Rectangle)
    {
        var tools = scene.Style.Tools;
        var stroke = tools.Strokes.For(tool, shape);
        var text = tools.Labels.For(tool == EditTool.Callout ? label : null);
        return new ScreenshotAnnotation
        {
            Tool = tool, Shape = shape, ShapeOptions = tools.Shapes, CornerRadius = tools.Radius,
            Arrow = tools.Arrow, Thickness = stroke.Width, StrokeAlignment = stroke.Position,
            StartCap = stroke.Start, EndCap = stroke.End, LineJoin = stroke.Join,
            OutlineColor = stroke.Outline, OutlineWidth = stroke.OutlineWidth,
            StrokeGradient = stroke.StrokeGradient, Gradient = stroke.Gradient, FillGradient = stroke.FillGradient,
            Color = tool switch
            {
                EditTool.Text or EditTool.Callout => text.Color, EditTool.Counter => tools.Counter.Ink,
                EditTool.Redact => InkColor.Black, _ => stroke.Ink,
            },
            FillColor = stroke.VisibleFill, TextColor = tools.Counter.Numeral,
            Pointer = tools.Pointer, Lens = tools.Lens, ImageAppearance = tools.Image,
            FontFamily = text.Font, FontSize = text.Size, Bold = text.Bold, Italic = text.Italic,
            TextBoxStyle = text.Box, Underline = text.Underline, Strikethrough = text.Strikethrough,
            CalloutShape = label, PointerWidth = text.PointerWidth ?? CalloutAppearance.InitialPointerWidth(text.Size),
            HasExplicitCalloutPointerWidth = text.PointerWidth.HasValue,
            Number = tool == EditTool.Counter ? scene.NextNumber : 1,
            RedactStyle = tools.Redaction, Redaction = tools.Strength, Text = tool == EditTool.Emoji ? tools.Emoji : "",
        }.CaptureSnapshot();
    }

    public static AnnotationSnapshot Place(PhotoScene scene, AnnotationSnapshot mark, PointD start, PointD end,
        IReadOnlyList<Vector2>? trail = null, bool snap = false, bool lockShape = true)
    {
        var area = scene.Image;
        var tools = scene.Style.Tools;
        var side = Math.Min(area.Width, area.Height);
        var tap = start == end;
        var evenShape = mark.Tool == EditTool.Shape && lockShape;
        if (!tap && (evenShape || mark.Tool == EditTool.Spotlight && snap)) end = ShapeGeometry.EvenSidedCorner(start, end);
        var bounds = tap ? Centered(end, side * .4, side * (evenShape ? .4 : .24)) : Box(start, end);
        var length = Math.Max(1, Math.Max(bounds.Width, bounds.Height));
        RectD Square(double initial) => Centered(bounds.Center, tap ? initial : length, tap ? initial : length);
        switch (mark.Tool)
        {
            case EditTool.Arrow:
            case EditTool.Line:
                if (tap) { start = new(bounds.Left, bounds.Bottom); end = new(bounds.Right, bounds.Top); }
                return Segment(mark, start, end, snap);
            case EditTool.Pen:
                return Path(mark, trail is { Count: > 0 } ? [.. trail] : [Vector(start), Vector(end)]);
            case EditTool.Counter: bounds = Square(side * .09 * tools.Counter.Scale); break;
            case EditTool.Magnify: bounds = Square(side * tools.LensSize / 100); break;
            case EditTool.Emoji: bounds = Square(side * .17); break;
            case EditTool.Pointer: bounds = PointerGeometry.Place(start, (mark.Pointer ?? tools.Pointer).Style, tap ? tools.PointerSize : length); break;
            case EditTool.Text:
            case EditTool.Callout:
                return PhotoText.Place(mark, bounds.Center, scene.Visible);
            case EditTool.Redact:
                bounds = Clip(bounds, area);
                break;
        }
        return mark with { Bounds = bounds with { Width = Math.Max(1, bounds.Width), Height = Math.Max(1, bounds.Height) } };
    }

    public static AnnotationSnapshot Segment(AnnotationSnapshot mark, PointD a, PointD b, bool snap)
    {
        if (snap)
        {
            var angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
            var distance = RotatableAnnotationGeometry.Distance(a, b);
            var step = Math.PI / 12;
            angle = Math.Round(angle / step) * step;
            b = new(a.X + Math.Cos(angle) * distance, a.Y + Math.Sin(angle) * distance);
        }
        return mark with { Points = [Vector(a), Vector(b)], Bounds = Box(a, b) };
    }

    public static RectD Clip(RectD box, RectD area)
    {
        var x = Math.Clamp(box.Left, area.Left, area.Right - 1);
        var y = Math.Clamp(box.Top, area.Top, area.Bottom - 1);
        return new(x, y, Math.Clamp(box.Right - x, 1, area.Right - x), Math.Clamp(box.Bottom - y, 1, area.Bottom - y));
    }

    private static AnnotationSnapshot Path(AnnotationSnapshot mark, ImmutableArray<Vector2> points) => mark with
    {
        Points = points, Bounds = Box(Point(points.Aggregate(Vector2.Min)), Point(points.Aggregate(Vector2.Max))),
    };

    public static AnnotationSnapshot Rotate(AnnotationSnapshot mark, double degrees) => mark.Tool == EditTool.Pen
        ? Path(mark, [.. mark.Points.Select(p => Vector(RotatableAnnotationGeometry.Rotate(Point(p), mark.Bounds.Center, degrees)))])
        : mark with { Rotation = RotatableAnnotationGeometry.NormalizeDegrees(degrees) };

    public static AnnotationSnapshot Resize(AnnotationSnapshot mark, RectD bounds)
    {
        var old = mark.Bounds;
        if (old == bounds) return mark;
        if (mark.Tool == EditTool.Callout)
        {
            var resized = PhotoText.FitCallout(mark with { Bounds = bounds, CalloutMinimumHeight = bounds.Height, IsCalloutAutoWidth = false });
            var tip = CalloutGeometry.RebaseTip(Point(mark.Points[0]), old, resized.Bounds, mark.Rotation);
            return resized with { Points = [Vector(tip)] };
        }
        if (mark.Tool == EditTool.Text)
            return PhotoText.MeasurePlain(mark with { Bounds = bounds, FontSize = Math.Clamp(mark.FontSize * bounds.Width / Math.Max(old.Width, 1), 8, 400) });
        if (mark.Points.IsEmpty) return mark with { Bounds = bounds };
        return mark with
        {
            Bounds = bounds,
            Points = [.. mark.Points.Select((p, i) => Vector(new(
                bounds.X + bounds.Width * (old.Width == 0 ? (i == 0 ? 0 : 1) : (p.X - old.X) / old.Width),
                bounds.Y + bounds.Height * (old.Height == 0 ? (i == 0 ? 0 : 1) : (p.Y - old.Y) / old.Height))))],
        };
    }

    public static ScreenshotLookTools Remember(ScreenshotLookTools tools, AnnotationSnapshot m, double side)
    {
        switch (m.Tool)
        {
            case EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Line or EditTool.Arrow or EditTool.Pen:
                var stroke = new LookStroke(m.Color, Math.Clamp(m.Thickness, 1, LookStroke.MaximumWidth), m.Tool.UsesFill(m.Shape) ? m.FillColor : null,
                    m.Tool.UsesFill(m.Shape) && m.FillColor.A != 0, m.StrokeAlignment, m.LineJoin, m.StartCap, m.EndCap,
                    m.OutlineColor, Math.Min(m.OutlineWidth, 20))
                    { Gradient = m.Gradient, StrokeGradient = m.StrokeGradient, FillGradient = m.FillGradient };
                return tools with
                {
                    Strokes = tools.Strokes.With(m.Tool, m.Shape, stroke), Arrow = m.Tool == EditTool.Arrow ? m.Arrow : tools.Arrow,
                    Shapes = m.Tool == EditTool.Shape ? m.ShapeOptions : tools.Shapes,
                    Radius = m.Tool == EditTool.Shape ? Math.Min(m.CornerRadius, 100) : tools.Radius,
                };
            case EditTool.Text or EditTool.Callout:
                CalloutShape? kind = m.Tool == EditTool.Callout ? m.CalloutShape : null;
                var box = m.TextBoxStyle.WithExplicitForeground() with { Padding = Math.Min(48, m.TextBoxStyle.Padding),
                    BorderWidth = Math.Min(12, m.TextBoxStyle.BorderWidth), CornerRadius = Math.Min(100, m.TextBoxStyle.CornerRadius) };
                var text = new LookText(m.Color, m.Color, box, m.FontFamily, Math.Clamp(m.FontSize, 8, 400),
                    m.Bold, m.Italic, m.Underline, m.Strikethrough, m.HasExplicitCalloutPointerWidth ? Math.Min(120, m.PointerWidth) : null);
                return tools with { Labels = tools.Labels.With(kind, text) };
            case EditTool.Counter: return tools with { Counter = new(m.Color, m.TextColor, Math.Clamp(m.Bounds.Width / (side * .09), .5, 4)) };
            case EditTool.Magnify: return tools with { Lens = m.Lens, LensSize = Math.Clamp(100 * m.Bounds.Width / side, 5, 100) };
            case EditTool.Redact: return tools with { Redaction = m.RedactStyle, Strength = m.Redaction };
            case EditTool.Image: return tools with { Image = m.ImageAppearance };
            case EditTool.Pointer when m.Pointer is { } p:
                return tools with { Pointer = p with { StrokeWidth = Math.Min(20, p.StrokeWidth), Shadow = PointerShadow.Default with { Enabled = p.Shadow.Enabled } },
                    PointerSize = Math.Clamp(m.Bounds.Width, EmojiAnnotationMath.MinimumSidePixels, 1000) };
            default: return tools;
        }
    }
}
