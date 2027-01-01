namespace TinyClips.Core.Editing;

public enum CalloutEdge
{
    Top,
    Right,
    Bottom,
    Left,
}

/// <summary>Pointer base points in clockwise order around the body.</summary>
public readonly record struct CalloutAttachment(CalloutEdge Edge, PointD First, PointD Second);

public readonly record struct CalloutArc(PointD Center, double RadiusX, double RadiusY, double Start, double Sweep)
{
    public PointD At(double fraction) => new(
        Center.X + RadiusX * Math.Cos(Start + Sweep * fraction),
        Center.Y + RadiusY * Math.Sin(Start + Sweep * fraction));
}

/// <summary>A line, quadratic curve, or clockwise elliptical arc (at most half a turn).</summary>
public readonly record struct CalloutPathSegment(PointD End, PointD? Control = null, CalloutArc? Arc = null);

/// <summary>One closed contour, shared by live preview and flattened output.</summary>
public sealed record CalloutPath(PointD Start, IReadOnlyList<CalloutPathSegment> Segments);

/// <summary>Callout pointer placement in top-left source-image coordinates.</summary>
public static class CalloutGeometry
{
    public static double TextFactor(CalloutShape shape) => shape switch
    {
        CalloutShape.Oval => 1 / Math.Sqrt(2),
        CalloutShape.Thought => 0.56,
        _ => 1,
    };

    public static RectD TextArea(RectD body, CalloutShape shape, TextBoxStyle style)
    {
        var factor = TextFactor(shape);
        var inset = style.Padding + style.BorderWidth / 2;
        var width = Math.Max(0, body.Width * factor - 2 * inset);
        var height = Math.Max(0, body.Height * factor - 2 * inset);
        return new(body.Center.X - width / 2, body.Center.Y - height / 2, width, height);
    }

    public static double BodyExtent(double textExtent, CalloutShape shape, TextBoxStyle style) =>
        (textExtent + 2 * style.Padding + style.BorderWidth) / TextFactor(shape);

    /// <summary>Conservative visual bounds of the rotated contour including its centered outline.</summary>
    public static RectD VisualBounds(RectD body, PointD tip, double radius, double pointerWidth,
        double rotation, double outlineWidth, CalloutShape shape = CalloutShape.Rectangle)
    {
        var center = body.Center;
        var points = new List<PointD>();
        if (shape != CalloutShape.Oval)
            points.AddRange(RotatableAnnotationGeometry.Corners(body, rotation));
        else
        {
            // Only the oval is bounded by the rotated inscribed ellipse.
            var (sin, cos) = Math.SinCos(rotation * Math.PI / 180);
            var dx = double.Hypot(body.Width * cos, body.Height * sin) / 2;
            var dy = double.Hypot(body.Width * sin, body.Height * cos) / 2;
            points.Add(new(center.X - dx, center.Y - dy));
            points.Add(new(center.X + dx, center.Y + dy));
        }
        if (HasPointer(body, tip, radius, pointerWidth, shape))
        {
            if (shape == CalloutShape.Thought)
            {
                foreach (var dot in ThoughtDots(body, tip, pointerWidth))
                {
                    var c = RotatableAnnotationGeometry.Rotate(dot.Center, center, rotation);
                    points.Add(new(c.X - dot.Radius, c.Y - dot.Radius));
                    points.Add(new(c.X + dot.Radius, c.Y + dot.Radius));
                }
            }
            else
                points.Add(RotatableAnnotationGeometry.Rotate(tip, center, rotation));
        }
        var half = Math.Max(0, outlineWidth) / 2;
        var left = points.Min(p => p.X) - half;
        var top = points.Min(p => p.Y) - half;
        return new RectD(left, top, points.Max(p => p.X) + half - left, points.Max(p => p.Y) + half - top);
    }

    /// <summary>Rebases a local tip when the body center changes while keeping its visual position.</summary>
    public static PointD RebaseTip(PointD tip, RectD oldBody, RectD newBody, double rotation)
    {
        var world = RotatableAnnotationGeometry.Rotate(tip, oldBody.Center, rotation);
        return RotatableAnnotationGeometry.Rotate(world, newBody.Center, -rotation);
    }

    private static double EllipseDistance(RectD b, PointD p) =>
        double.Hypot((p.X - b.Center.X) / (b.Width / 2), (p.Y - b.Center.Y) / (b.Height / 2));

    public static bool HasPointer(RectD body, PointD tip, double radius, double width, CalloutShape shape) =>
        shape == CalloutShape.Rectangle ? Attachment(body, tip, radius, width) is not null
            : width > 0 && body.Width > 0 && body.Height > 0 && EllipseDistance(body, tip) > 1;

    public static IReadOnlyList<CalloutPath> Contours(RectD body, PointD tip, double radius,
        double pointerWidth, CalloutShape shape)
    {
        if (body.Width <= 0 || body.Height <= 0) return [];
        if (shape == CalloutShape.Rectangle) return [BuildPath(body, tip, radius, pointerWidth)];
        var c = body.Center;
        var rx = body.Width / 2;
        var ry = body.Height / 2;

        if (shape == CalloutShape.Oval)
        {
            var angle = Math.Atan2((tip.Y - c.Y) / ry, (tip.X - c.X) / rx);
            var delta = 0d;
            if (HasPointer(body, tip, radius, pointerWidth, shape))
            {
                var tangent = double.Hypot(rx * Math.Sin(angle), ry * Math.Cos(angle));
                delta = Math.Min(Math.PI / 3, Math.Asin(Math.Min(1, pointerWidth / (2 * tangent))));
                delta = Math.Min(delta, Math.Acos(1 / EllipseDistance(body, tip)));
            }
            return [EllipsePath(c, rx, ry, angle, delta, tip)];
        }

        var paths = new List<CalloutPath> { ThoughtCloudGeometry.Build(body) };
        foreach (var dot in ThoughtDots(body, tip, pointerWidth))
            paths.Add(EllipsePath(dot.Center, dot.Radius, dot.Radius, 0, 0, default));
        return paths;
    }

    // Replace the small arc facing the tip with two lines. There is no separate triangle
    // to double-paint translucent fill or leave an outline across the pointer base.
    private static CalloutPath EllipsePath(PointD center, double rx, double ry, double angle, double delta, PointD tip)
    {
        var first = new CalloutArc(center, rx, ry, angle + delta, Math.PI - delta);
        var second = first with { Start = angle + Math.PI };
        var start = first.At(0);
        var segments = new List<CalloutPathSegment>
        {
            new(first.At(1), Arc: first),
            new(delta > 0 ? second.At(1) : start, Arc: second),
        };
        if (delta > 0)
        {
            segments.Add(new(tip));
            segments.Add(new(start));
        }
        return new(start, segments);
    }

    private static IEnumerable<(PointD Center, double Radius)> ThoughtDots(RectD body, PointD tip, double width)
    {
        var distance = EllipseDistance(body, tip);
        if (width <= 0 || !(distance > 1)) yield break;
        var c = body.Center;
        var boundary = new PointD(c.X + (tip.X - c.X) / distance, c.Y + (tip.Y - c.Y) / distance);
        var gap = RotatableAnnotationGeometry.Distance(boundary, tip);
        var radius = Math.Min(width / 2, gap * 0.14);
        PointD Along(double fraction) => new(boundary.X + (tip.X - boundary.X) * fraction,
            boundary.Y + (tip.Y - boundary.Y) * fraction);
        if (radius <= 0) yield break;
        yield return (Along(0.22), radius);
        yield return (Along(0.55), radius * 0.66);
        yield return (Along(1 - radius * 0.40 / gap), radius * 0.40);
    }

    /// <summary>Test each filled contour separately; the spaces between thought dots are not a tail.</summary>
    public static bool Contains(RectD body, PointD tip, double radius, double width, CalloutShape shape,
        PointD point, double tolerance)
    {
        var reach = tolerance + (shape == CalloutShape.Thought ? width / 2 : 0);
        if (point.X < Math.Min(body.Left, tip.X) - reach || point.X > Math.Max(body.Right, tip.X) + reach ||
            point.Y < Math.Min(body.Top, tip.Y) - reach || point.Y > Math.Max(body.Bottom, tip.Y) + reach) return false;
        foreach (var path in Contours(body, tip, radius, width, shape))
        {
            var polygon = new List<PointD> { path.Start };
            foreach (var segment in path.Segments)
            {
                var start = polygon[^1];
                // Flatten only for picking, to subpixel accuracy at normal screenshot sizes.
                if (segment.Arc is { } arc)
                {
                    var n = Math.Clamp((int)Math.Ceiling(arc.Sweep * Math.Sqrt(Math.Max(arc.RadiusX, arc.RadiusY))), 2, 512);
                    for (var i = 1; i < n; i++) polygon.Add(arc.At((double)i / n));
                }
                else if (segment.Control is { } control)
                {
                    var deviation = double.Hypot(start.X - 2 * control.X + segment.End.X,
                        start.Y - 2 * control.Y + segment.End.Y);
                    var n = Math.Clamp((int)Math.Ceiling(Math.Sqrt(deviation)), 1, 512);
                    for (var i = 1; i < n; i++)
                        polygon.Add(ArrowGeometry.PointOnCurve(start, control, segment.End, (double)i / n));
                }
                polygon.Add(segment.End);
            }
            if (ArrowGeometry.OutlineContains(polygon, point, tolerance)) return true;
        }
        return false;
    }

    public static CalloutPath BuildPath(RectD body, PointD tip, double cornerRadius, double pointerWidth)
    {
        var radius = Math.Clamp(cornerRadius, 0, Math.Min(body.Width, body.Height) / 2);
        var attachment = Attachment(body, tip, radius, pointerWidth);
        var segments = new List<CalloutPathSegment>();
        void Line(PointD point) => segments.Add(new(point));
        void Corner(PointD control, PointD end) => segments.Add(new(end, control));
        void Edge(CalloutEdge edge, PointD end)
        {
            if (attachment is { } a && a.Edge == edge)
            {
                Line(a.First);
                Line(tip);
                Line(a.Second);
            }
            Line(end);
        }

        var left = body.X;
        var top = body.Y;
        var right = left + body.Width;
        var bottom = top + body.Height;
        Edge(CalloutEdge.Top, new(right - radius, top));
        Corner(new(right, top), new(right, top + radius));
        Edge(CalloutEdge.Right, new(right, bottom - radius));
        Corner(new(right, bottom), new(right - radius, bottom));
        Edge(CalloutEdge.Bottom, new(left + radius, bottom));
        Corner(new(left, bottom), new(left, bottom - radius));
        Edge(CalloutEdge.Left, new(left, top + radius));
        Corner(new(left, top), new(left + radius, top));
        return new CalloutPath(new(left + radius, top), segments);
    }

    /// <summary>
    /// Finds an attachment on a straight section of the rounded body. Returns no attachment
    /// when the tip is in or on the body, or when the edge has no usable straight section.
    /// </summary>
    public static CalloutAttachment? Attachment(RectD body, PointD tip, double cornerRadius, double pointerWidth)
    {
        if (!double.IsFinite(body.X) || !double.IsFinite(body.Y)
            || !double.IsFinite(body.Width) || !double.IsFinite(body.Height)
            || !double.IsFinite(tip.X) || !double.IsFinite(tip.Y)
            || !double.IsFinite(cornerRadius) || !double.IsFinite(pointerWidth)
            || body.Width <= 0 || body.Height <= 0 || pointerWidth <= 0)
        {
            return null;
        }

        var left = body.X;
        var top = body.Y;
        var right = left + body.Width;
        var bottom = top + body.Height;
        if (!double.IsFinite(right) || !double.IsFinite(bottom))
        {
            return null;
        }
        if (tip.X >= left && tip.X <= right && tip.Y >= top && tip.Y <= bottom)
        {
            return null;
        }

        var radius = Math.Clamp(cornerRadius, 0, Math.Min(body.Width, body.Height) / 2);
        var dx = Math.Max(Math.Max(left - tip.X, tip.X - right), 0);
        var dy = Math.Max(Math.Max(top - tip.Y, tip.Y - bottom), 0);
        if (dy >= dx)
        {
            var half = Math.Min(pointerWidth / 2, Math.Max(0, body.Width / 2 - radius));
            if (half <= 0)
            {
                return null;
            }
            // Not Math.Clamp: on a fractional-pixel body a pointer that fills the straight edge
            // can leave the upper bound one rounding step below the lower one.
            var x = Math.Max(left + radius + half, Math.Min(tip.X, right - radius - half));
            return tip.Y < top
                ? new(CalloutEdge.Top, new(x - half, top), new(x + half, top))
                : new(CalloutEdge.Bottom, new(x + half, bottom), new(x - half, bottom));
        }

        var verticalHalf = Math.Min(pointerWidth / 2, Math.Max(0, body.Height / 2 - radius));
        if (verticalHalf <= 0)
        {
            return null;
        }
        var y = Math.Max(top + radius + verticalHalf, Math.Min(tip.Y, bottom - radius - verticalHalf));
        return tip.X > right
            ? new(CalloutEdge.Right, new(right, y - verticalHalf), new(right, y + verticalHalf))
            : new(CalloutEdge.Left, new(left, y + verticalHalf), new(left, y - verticalHalf));
    }
}
