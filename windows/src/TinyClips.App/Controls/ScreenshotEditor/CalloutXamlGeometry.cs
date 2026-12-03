using Microsoft.UI.Xaml.Media;
using TinyClips.Core.Editing;
using Windows.Foundation;

namespace TinyClips.App.ScreenshotEditor;

internal static class CalloutXamlGeometry
{
    public static PathGeometry Create(RectD body, PointD tip, TextBoxStyle style, double width, CalloutShape shape,
        double scale = 1, double offsetX = 0, double offsetY = 0)
    {
        Point Place(PointD p) => new(p.X * scale + offsetX, p.Y * scale + offsetY);
        var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        foreach (var contour in CalloutGeometry.Contours(body, tip, style.CornerRadius, width, shape))
        {
            var figure = new PathFigure { StartPoint = Place(contour.Start), IsClosed = true, IsFilled = true };
            foreach (var segment in contour.Segments)
            {
                var end = Place(segment.End);
                if (segment.Arc is { } arc)
                    figure.Segments.Add(new ArcSegment { Point = end, Size = new Size(arc.RadiusX * scale, arc.RadiusY * scale),
                        SweepDirection = SweepDirection.Clockwise, IsLargeArc = false });
                else if (segment.Control is { } control)
                    figure.Segments.Add(new QuadraticBezierSegment { Point1 = Place(control), Point2 = end });
                else
                    figure.Segments.Add(new LineSegment { Point = end });
            }
            geometry.Figures.Add(figure);
        }
        return geometry;
    }
}
