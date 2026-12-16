using System.Numerics;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>Copies a Win2D geometry into a XAML <see cref="PathGeometry"/>, so the live canvas can
/// show exactly the area the export paints.</summary>
internal static class Win2DXamlGeometry
{
    public static PathGeometry From(CanvasGeometry geometry)
    {
        var receiver = new Receiver();
        geometry.SendPathTo(receiver);
        return receiver.Geometry;
    }

    private sealed partial class Receiver : ICanvasPathReceiver
    {
        private PathFigure? _figure;

        public PathGeometry Geometry { get; } = new() { FillRule = FillRule.Nonzero };

        public void BeginFigure(Vector2 startPoint, CanvasFigureFill figureFill)
        {
            _figure = new PathFigure { StartPoint = ToPoint(startPoint), IsFilled = true };
            Geometry.Figures.Add(_figure);
        }

        public void AddArc(Vector2 endPoint, float radiusX, float radiusY, float rotationAngle,
            CanvasSweepDirection sweepDirection, CanvasArcSize arcSize) =>
            _figure?.Segments.Add(new ArcSegment
            {
                Point = ToPoint(endPoint),
                Size = new Size(radiusX, radiusY),
                RotationAngle = rotationAngle * 180 / System.Math.PI,
                SweepDirection = sweepDirection == CanvasSweepDirection.Clockwise
                    ? SweepDirection.Clockwise
                    : SweepDirection.Counterclockwise,
                IsLargeArc = arcSize == CanvasArcSize.Large,
            });

        public void AddCubicBezier(Vector2 controlPoint1, Vector2 controlPoint2, Vector2 endPoint) =>
            _figure?.Segments.Add(new BezierSegment
            {
                Point1 = ToPoint(controlPoint1),
                Point2 = ToPoint(controlPoint2),
                Point3 = ToPoint(endPoint),
            });

        public void AddLine(Vector2 endPoint) =>
            _figure?.Segments.Add(new LineSegment { Point = ToPoint(endPoint) });

        public void AddQuadraticBezier(Vector2 controlPoint, Vector2 endPoint) =>
            _figure?.Segments.Add(new QuadraticBezierSegment
            {
                Point1 = ToPoint(controlPoint),
                Point2 = ToPoint(endPoint),
            });

        public void SetFilledRegionDetermination(CanvasFilledRegionDetermination filledRegionDetermination) =>
            Geometry.FillRule = filledRegionDetermination == CanvasFilledRegionDetermination.Alternate
                ? FillRule.EvenOdd
                : FillRule.Nonzero;

        public void SetSegmentOptions(CanvasFigureSegmentOptions figureSegmentOptions)
        {
        }

        public void EndFigure(CanvasFigureLoop figureLoop)
        {
            if (_figure is not null) _figure.IsClosed = figureLoop == CanvasFigureLoop.Closed;
            _figure = null;
        }

        private static Point ToPoint(Vector2 point) => new(point.X, point.Y);
    }
}
