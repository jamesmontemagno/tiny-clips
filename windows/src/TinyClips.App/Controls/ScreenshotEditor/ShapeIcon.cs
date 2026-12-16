using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using TinyClips.Core.Editing;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>Outline icons for each <see cref="ShapeKind"/>, drawn from the same geometry the editor
/// renders. They are <see cref="PathIcon"/>s so they follow the button's foreground and theme.</summary>
internal static class ShapeIcon
{
    public static PathIcon Create(ShapeKind kind, ShapeOptions options, double size = 18) => new()
    {
        Data = CreateGeometry(kind, options, size),
        Width = size,
        Height = size,
    };

    private static Geometry CreateGeometry(ShapeKind kind, ShapeOptions options, double size)
    {
        var device = CanvasDevice.GetSharedDevice();
        const float stroke = 1.5f;
        var inset = 2.0;
        var box = new RectD(inset, inset, size - 2 * inset, size - 2 * inset);
        using var outline = kind switch
        {
            ShapeKind.Rectangle => CanvasGeometry.CreateRoundedRectangle(
                device, (float)box.X, (float)box.Y, (float)box.Width, (float)box.Height, 2, 2),
            ShapeKind.Ellipse => CanvasGeometry.CreateEllipse(
                device, (float)(box.X + box.Width / 2), (float)(box.Y + box.Height / 2),
                (float)box.Width / 2, (float)box.Height / 2),
            _ => EditorController.CreateShapeGeometry(device, ShapeGeometry.Outline(kind, box, options)),
        };
        using var style = new CanvasStrokeStyle
        {
            StartCap = CanvasCapStyle.Round,
            EndCap = CanvasCapStyle.Round,
            LineJoin = CanvasLineJoin.Round,
        };
        using var stroked = outline.Stroke(stroke, style);
        var receiver = new XamlPathReceiver();
        stroked.SendPathTo(receiver);
        return receiver.Geometry;
    }

    private sealed partial class XamlPathReceiver : ICanvasPathReceiver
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
