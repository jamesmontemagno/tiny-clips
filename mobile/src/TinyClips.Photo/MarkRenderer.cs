using System.Runtime.CompilerServices;

namespace TinyClips.Photo;

internal static class MarkRenderer
{
    public static SKRect Skia(this RectD r) => new((float)r.Left, (float)r.Top, (float)r.Right, (float)r.Bottom);
    public static SKPoint Skia(this PointD p) => new((float)p.X, (float)p.Y);
    public static SKColor Skia(this InkColor c) => new(c.R, c.G, c.B, c.A);
    public static byte Alpha(double opacity) => (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);

    public static void Draw(SKCanvas canvas, Layer layer)
    {
        var m = layer.Mark;
        var bounds = m.Bounds.Skia();
        using var restore = new SKAutoCanvasRestore(canvas);
        if (m.IsRotated) canvas.RotateDegrees((float)m.Rotation, bounds.MidX, bounds.MidY);
        using var fill = new SKPaint { Color = m.Color.Skia(), IsAntialias = true };
        switch (m.Tool)
        {
            case EditTool.Arrow or EditTool.Line or EditTool.Pen:
                DrawStroke(canvas, m);
                break;
            case EditTool.Shape or EditTool.Rectangle or EditTool.Ellipse:
                DrawShape(canvas, m);
                break;
            case EditTool.Counter:
                canvas.DrawOval(bounds, fill);
                PhotoText.Draw(canvas, m with { Text = m.Number.ToString(), Color = m.TextColor, Bold = true },
                    PhotoTools.Centered(m.Bounds.Center, bounds.Width * .74, bounds.Height * .68), fit: true);
                break;
            case EditTool.Emoji:
                PhotoText.Draw(canvas, m with { Bold = false, Color = InkColor.Black }, m.Bounds, fit: true);
                break;
            case EditTool.Text or EditTool.Callout:
                DrawLabel(canvas, m);
                break;
            case EditTool.Pointer:
                DrawPointer(canvas, m);
                break;
            case EditTool.Image:
                using (var pixels = (layer.Image ?? throw new InvalidDataException("Missing overlay.")).Bitmap())
                {
                    var a = m.ImageAppearance;
                    var shadow = a.DropShadow;
                    using var filter = shadow.Enabled ? Shadow(shadow.OffsetX, shadow.OffsetY, shadow.Blur, shadow.Opacity) : null;
                    using var paint = new SKPaint { ImageFilter = filter, Color = SKColors.White.WithAlpha(Alpha(a.Opacity)) };
                    canvas.SaveLayer(bounds, paint);
                    using var clip = new SKRoundRect(bounds, (float)a.CornerRadius);
                    canvas.ClipRoundRect(clip, antialias: true);
                    canvas.DrawBitmap(pixels, bounds, new SKSamplingOptions(SKFilterMode.Linear));
                    canvas.Restore();
                }
                break;
        }
    }

    private static SKImageFilter Shadow(double x, double y, double blur, double opacity) =>
        SKImageFilter.CreateDropShadow((float)x, (float)y, (float)blur * .5f, (float)blur * .5f, SKColors.Black.WithAlpha(Alpha(opacity)));

    private static void Poly(SKPathBuilder path, IReadOnlyList<PointD> points, bool closed = true)
    {
        if (points.Count == 0) return;
        path.MoveTo(points[0].Skia());
        for (int i = 1; i < points.Count; i++) path.LineTo(points[i].Skia());
        if (closed) path.Close();
    }

    public static SKShader? Gradient(AnnotationGradient? gradient, SKRect bounds, AnnotationSnapshot? mark = null)
    {
        if (gradient is null) return null;
        var width = Math.Max(1, bounds.Width);
        var height = Math.Max(1, bounds.Height);
        var ends = ScreenshotGradientMath.Endpoints(gradient.Angle ?? 45, width, height);
        SKPoint Pixel(PointD p) => new((float)(bounds.Left + p.X * width), (float)(bounds.Top + p.Y * height));
        var start = Pixel(ends.Start);
        var end = Pixel(ends.End);
        if (gradient.Angle is null && mark is { Tool: EditTool.Arrow or EditTool.Line, Points.Length: >= 2 })
        {
            start = PhotoTools.Point(mark.Points[0]).Skia();
            end = PhotoTools.Point(mark.Points[^1]).Skia();
        }
        return SKShader.CreateLinearGradient(start, end, new[] { gradient.Start.Skia(), gradient.End.Skia() }, SKShaderTileMode.Clamp);
    }

    private static SKShader? StrokeShader(AnnotationSnapshot m, SKRect bounds) =>
        Gradient(m.StrokeGradient ?? (m.Gradient is { } preset ? AnnotationGradient.For(preset) : null), bounds, m);

    internal static bool HasStroke(EditTool tool) => tool == EditTool.Pen || tool.UsesAlignment();

    // Layout and selection share the bounds of unchanged snapshots, never the native paths.
    private static readonly ConditionalWeakTable<AnnotationSnapshot, AnnotationStrokeBounds> StrokeExtents = new();

    internal static AnnotationStrokeBounds? StrokeBounds(AnnotationSnapshot m) =>
        HasStroke(m.Tool) ? StrokeExtents.GetValue(m, MeasureStroke) : null;

    private static RectD Bounds(SKRect rect) => new(rect.Left, rect.Top, rect.Width, rect.Height);

    private static AnnotationStrokeBounds MeasureStroke(AnnotationSnapshot m)
    {
        using var path = StrokePath(m);
        var outset = AnnotationOverflowMath.StrokeOutset(m);
        using var edge = outset > 0 ? StrokeEdge(path, m, outset) : null;
        if (m.IsRotated)
        {
            var box = m.Bounds.Skia();
            var rotation = SKMatrix.CreateRotationDegrees((float)m.Rotation, box.MidX, box.MidY);
            path.Transform(rotation);
            edge?.Transform(rotation);
        }
        var ink = path.TightBounds;
        // Shape paths follow the border; pen, line and arrow paths already include their width.
        var body = m.Tool switch
        {
            EditTool.Arrow when m.Arrow.Bend != 0 => ArrowCenterlineBounds(m),
            EditTool.Arrow or EditTool.Line or EditTool.Pen => ScreenshotAnnotationHitTest.NormalizeBounds(m.Bounds),
            _ => Bounds(ink),
        };
        if (edge is not null) ink.Union(edge.TightBounds);
        return new(body, Bounds(ink));
    }

    private static RectD ArrowCenterlineBounds(AnnotationSnapshot m)
    {
        var start = PhotoTools.Point(m.Points[0]);
        var end = PhotoTools.Point(m.Points[^1]);
        using var builder = new SKPathBuilder();
        builder.MoveTo(start.Skia());
        builder.QuadTo(ArrowGeometry.Control(start, end, m.Arrow.Bend).Skia(), end.Skia());
        using var curve = builder.Detach();
        return Bounds(curve.TightBounds);
    }

    // While drawing, grab only the rendered path (including a hollow shape's interior) and a small halo.
    internal static bool HitsStroke(AnnotationSnapshot m, PointD point)
    {
        const int tolerance = 6;
        if (m.IsRotated) point = RotatableAnnotationGeometry.Rotate(point, m.Bounds.Center, -m.Rotation);
        var p = point.Skia();
        using var path = StrokePath(m);
        if ((m.Tool != EditTool.Shape || m.Shape.IsClosed()) && path.Contains(p.X, p.Y)) return true;
        using var edge = StrokeEdge(path, m, AnnotationOverflowMath.StrokeOutset(m), tolerance);
        return edge.Contains(p.X, p.Y);
    }

    private static SKPath StrokeEdge(SKPath path, AnnotationSnapshot m, double outset, double tolerance = 0)
    {
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = (float)(2 * (outset + tolerance)),
            StrokeJoin = outset > 0 ? (SKStrokeJoin)m.LineJoin : SKStrokeJoin.Round,
            StrokeMiter = (float)ShapeGeometry.MiterLimit, StrokeCap = (SKStrokeCap)m.StartCap,
        };
        return paint.GetFillPath(path);
    }

    private static SKPath StrokePath(AnnotationSnapshot m)
    {
        if (m.Tool is EditTool.Shape or EditTool.Rectangle or EditTool.Ellipse) return ShapePath(m, ShapeOf(m));
        var points = m.Points.Select(PhotoTools.Point).ToArray();
        var first = points[0];
        var last = points[^1];
        using var builder = new SKPathBuilder();
        if (points.All(p => p == first)) builder.AddCircle((float)first.X, (float)first.Y, (float)m.Thickness / 2);
        else if (m.Tool == EditTool.Pen)
        {
            var outline = PenGeometry.Outline(points, m.Thickness);
            if (outline.Count < 3) return builder.Detach();
            builder.MoveTo(outline[0].Skia());
            for (var i = 0; i < outline.Count; i++)
            {
                var p = outline[i];
                var next = outline[(i + 1) % outline.Count];
                builder.QuadTo(p.Skia(), new SKPoint((float)((p.X + next.X) / 2), (float)((p.Y + next.Y) / 2)));
            }
            builder.Close();
        }
        else Poly(builder, m.Tool == EditTool.Arrow
            ? ArrowGeometry.Build(first, last, m.Thickness, m.Arrow, m.StartCap, m.LineJoin, sizeScale: m.SizeScale).Points
            : LineGeometry.Outline(first, last, m.Thickness, m.StartCap, m.EndCap));
        return builder.Detach();
    }

    private static void DrawStroke(SKCanvas canvas, AnnotationSnapshot m)
    {
        using var path = StrokePath(m);
        using var shader = StrokeShader(m, path.Bounds);
        using var fill = new SKPaint { Color = shader is null ? m.Color.Skia() : SKColors.White, Shader = shader, IsAntialias = true };
        canvas.DrawPath(path, fill);
        if (m.Tool.UsesOutline()) Outline(canvas, path, m.OutlineColor, m.OutlineWidth, m.StrokeAlignment, m.LineJoin);
    }

    private static ShapeKind ShapeOf(AnnotationSnapshot m) => m.Tool switch
    {
        EditTool.Rectangle => ShapeKind.Rectangle,
        EditTool.Ellipse => ShapeKind.Ellipse,
        _ => m.Shape,
    };

    private static SKPath ShapePath(AnnotationSnapshot m, ShapeKind shape)
    {
        var bounds = m.Bounds.Skia();
        using var builder = new SKPathBuilder();
        if (shape == ShapeKind.Rectangle) builder.AddRoundRect(bounds, (float)m.CornerRadius, (float)m.CornerRadius);
        else if (shape == ShapeKind.Ellipse) builder.AddOval(bounds);
        else
        {
            var geometry = ShapeGeometry.Outline(shape, m.Bounds, m.ShapeOptions);
            foreach (var points in geometry.Subpaths) Poly(builder, points, geometry.IsClosed);
            if (geometry.Curves.Count > 0)
            {
                builder.MoveTo(geometry.Start.Skia());
                foreach (var c in geometry.Curves) builder.CubicTo(c.Control1.Skia(), c.Control2.Skia(), c.End.Skia());
                builder.Close();
            }
        }
        return builder.Detach();
    }

    private static void DrawShape(SKCanvas canvas, AnnotationSnapshot m)
    {
        var shape = ShapeOf(m);
        var bounds = m.Bounds.Skia();
        using var path = ShapePath(m, shape);
        if (shape.IsFillable())
        {
            using var shader = Gradient(m.FillGradient, bounds);
            using var paint = new SKPaint { Color = shader is null ? m.FillColor.Skia() : SKColors.White, Shader = shader, IsAntialias = true };
            canvas.DrawPath(path, paint);
        }
        using var stroke = StrokeShader(m, bounds);
        Outline(canvas, path, m.Color, m.Thickness, shape.IsClosed() ? m.StrokeAlignment : StrokeAlignment.Center, m.LineJoin, stroke, m.StartCap);
    }

    private static void Outline(SKCanvas canvas, SKPath path, InkColor color, double width, StrokeAlignment align = StrokeAlignment.Center,
        StrokeJoin join = StrokeJoin.Round, SKShader? shader = null, StrokeCap cap = StrokeCap.Round)
    {
        if (width <= 0) return;
        using var restore = new SKAutoCanvasRestore(canvas);
        if (align != StrokeAlignment.Center)
        {
            canvas.ClipPath(path, align == StrokeAlignment.Inside ? SKClipOperation.Intersect : SKClipOperation.Difference, true);
            width *= 2;
        }
        using var paint = new SKPaint
        {
            IsAntialias = true, Color = shader is null ? color.Skia() : SKColors.White, Shader = shader,
            Style = SKPaintStyle.Stroke, StrokeWidth = (float)width, StrokeMiter = (float)ShapeGeometry.MiterLimit,
            StrokeJoin = (SKStrokeJoin)join, StrokeCap = (SKStrokeCap)cap,
        };
        canvas.DrawPath(path, paint);
    }

    private static void DrawPointer(SKCanvas canvas, AnnotationSnapshot m)
    {
        var pointer = m.Pointer ?? PointerAppearance.Default;
        var box = PointerGeometry.Fit(m.Bounds);
        using var builder = new SKPathBuilder();
        Poly(builder, [.. PointerGeometry.Outline(pointer.Style).Select(p => new PointD(box.X + p.X * box.Width, box.Y + p.Y * box.Height))]);
        using var path = builder.Detach();
        var shadow = pointer.Shadow;
        using var filter = shadow.Enabled ? Shadow(shadow.OffsetX, shadow.OffsetY, shadow.Blur, shadow.Opacity) : null;
        using var layer = new SKPaint { ImageFilter = filter, Color = SKColors.White.WithAlpha(Alpha(pointer.Opacity)) };
        using var fill = new SKPaint { Color = pointer.Fill.Skia(), IsAntialias = true };
        canvas.SaveLayer(layer);
        canvas.DrawPath(path, fill);
        Outline(canvas, path, pointer.Stroke, pointer.StrokeWidth);
        canvas.Restore();
    }

    private static void DrawLabel(SKCanvas canvas, AnnotationSnapshot m)
    {
        var box = m.TextBoxStyle;
        var area = m.Bounds;
        using var builder = new SKPathBuilder();
        if (m.Tool == EditTool.Text) builder.AddRoundRect(box.DecoratedBounds(m.Bounds).Skia(), (float)box.CornerRadius, (float)box.CornerRadius);
        else
        {
            foreach (var contour in CalloutGeometry.Contours(m.Bounds, PhotoTools.Point(m.Points[0]), box.CornerRadius, m.PointerWidth, m.CalloutShape))
            {
                builder.MoveTo(contour.Start.Skia());
                foreach (var s in contour.Segments)
                {
                    if (s.Arc is { } arc)
                    {
                        var oval = PhotoTools.Centered(arc.Center, arc.RadiusX * 2, arc.RadiusY * 2).Skia();
                        var degrees = (float)(arc.Sweep * 180 / Math.PI);
                        var from = (float)(arc.Start * 180 / Math.PI);
                        builder.ArcTo(oval, from, degrees / 2, false);
                        builder.ArcTo(oval, from + degrees / 2, degrees / 2, false);
                    }
                    else if (s.Control is { } control) builder.QuadTo(control.Skia(), s.End.Skia());
                    else builder.LineTo(s.End.Skia());
                }
                builder.Close();
            }
            area = m.CalloutInk.Apply(CalloutGeometry.TextArea(m.Bounds, m.CalloutShape, box));
        }
        using var path = builder.Detach();
        using var fill = new SKPaint { Color = box.BackgroundColor.Skia(), IsAntialias = true };
        canvas.DrawPath(path, fill);
        Outline(canvas, path, box.BorderColor, box.BorderWidth);
        PhotoText.Draw(canvas, m, area);
    }
}
