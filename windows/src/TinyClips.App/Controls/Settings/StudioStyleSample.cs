using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.Controls.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio.Rendering;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.App.Settings.Sections;

/// <summary>
/// An illustration of a Studio style: a backdrop, a screen card with a sample window, a placeholder
/// camera, sample marks, a click highlight and a caption. Where everything goes comes from
/// <see cref="StudioStyleSampleLayout"/>, so it follows the same layout code as the video. It is
/// drawn with Win2D here, as the screenshot style sample is, not by the video renderer.
/// </summary>
public sealed partial class StudioStyleSample : UserControl
{
    private static readonly Color Black = Color.FromArgb(255, 0, 0, 0);

    private readonly Border _host = new();
    private StudioStyle _style = new();
    private CanvasControl? _canvas;
    private bool _redrawQueued;

    public StudioStyleSample()
    {
        _host.CornerRadius = new CornerRadius(8);
        _host.Background = new SolidColorBrush(Color.FromArgb(255, 24, 24, 28));
        Content = _host;
        AutomationProperties.SetName(this, Describe(_style));
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>The corner radius of the illustration. A small one is for previews inside a list row.</summary>
    public double FrameRadius
    {
        get => _host.CornerRadius.TopLeft;
        set => _host.CornerRadius = new CornerRadius(value);
    }

    /// <summary>Shows <paramref name="style"/>. Many calls in one frame redraw once.</summary>
    public void Show(StudioStyle style)
    {
        _style = style;
        if (_redrawQueued)
        {
            return;
        }

        _redrawQueued = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnRendering;
        _redrawQueued = false;
        AutomationProperties.SetName(this, Describe(_style));
        _canvas?.Invalidate();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_canvas is not null)
        {
            return;
        }

        // Win2D lets go of its device only when the canvas leaves the tree.
        _canvas = new CanvasControl();
        _canvas.Draw += OnDraw;
        _host.Child = _canvas;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_redrawQueued)
        {
            CompositionTarget.Rendering -= OnRendering;
            _redrawQueued = false;
        }

        if (_canvas is not null)
        {
            _canvas.Draw -= OnDraw;
            _canvas.RemoveFromVisualTree();
            _host.Child = null;
            _canvas = null;
        }
    }

    private static string Describe(StudioStyle style)
    {
        var background = style.Canvas.Background.Style switch
        {
            StudioBackgroundStyle.None => AppText.Get("SavedStyleBlackBackground"),
            StudioBackgroundStyle.Gradient => AppText.Get("SavedStyleGradientBackground"),
            _ => AppText.Get("SavedStyleSolidBackground"),
        };
        var position = style.Captions.Position == StudioCaptionPosition.Top
            ? AppText.Get("InspectorCaptionsPositionTop.Content") : AppText.Get("InspectorCaptionsPositionBottom.Content");
        return AppText.Format("SavedStyleSampleSummary", background, StudioStyleVisuals.ClickName(style.Clicks.Style), position);
    }

    private static string SampleText(StudioResolvedAnnotation mark) =>
        mark.Kind == StudioAnnotationKinds.Callout ? AppText.Get("SavedStyleSampleClick") : AppText.Get("EditorText");

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (sender.ActualWidth <= 0 || sender.ActualHeight <= 0)
        {
            return;
        }

        var geometry = StudioStyleSampleLayout.Compute(StudioStyleDraft.Normalize(_style),
            (mark, width, height) => StudioAnnotationTextMeasure.LayoutBox(mark with { Text = SampleText(mark) }, width, height));
        var scale = Math.Min(sender.ActualWidth / geometry.CanvasWidth, sender.ActualHeight / geometry.CanvasHeight);
        var session = args.DrawingSession;
        var radius = (float)Math.Max(0, FrameRadius);
        using var frame = CanvasGeometry.CreateRoundedRectangle(session, new Rect(0, 0, sender.ActualWidth, sender.ActualHeight), radius, radius);
        using var layer = session.CreateLayer(1f, frame);
        session.Transform = Matrix3x2.CreateScale((float)scale) * Matrix3x2.CreateTranslation(
            (float)((sender.ActualWidth - (geometry.CanvasWidth * scale)) / 2),
            (float)((sender.ActualHeight - (geometry.CanvasHeight * scale)) / 2));
        try
        {
            Draw(session, geometry);
        }
        finally
        {
            session.Transform = Matrix3x2.Identity;
        }
    }

    private static void Draw(CanvasDrawingSession session, StudioStyleSampleGeometry geometry)
    {
        var canvas = new Rect(0, 0, geometry.CanvasWidth, geometry.CanvasHeight);
        using var clip = CanvasGeometry.CreateRectangle(session, canvas);
        using (session.CreateLayer(1f, clip))
        {
            DrawBackdrop(session, canvas, geometry.Background);
            if (geometry.Screen is { } screen)
            {
                DrawScreen(session, screen);
            }

            if (geometry.Camera is { } camera)
            {
                DrawCamera(session, camera, geometry.CameraBorderColor);
            }

            if (geometry.ClickPrimitives.Count > 0 && geometry.Screen is { } clickScreen)
            {
                var card = ToRect(clickScreen.Rect);
                using var cardClip = CanvasGeometry.CreateRoundedRectangle(session, card, (float)clickScreen.CornerRadius, (float)clickScreen.CornerRadius);
                using (session.CreateLayer(1f, cardClip))
                {
                    StudioClickPrimitiveDrawing.Draw(session, geometry.ClickPrimitives, StudioStyleVisuals.ParseColor(geometry.ClickColor, Black));
                }
            }

            if (geometry.Shape is { } shape)
            {
                DrawShape(session, shape.Resolved);
            }

            if (geometry.Arrow is { } arrow)
            {
                DrawArrow(session, arrow.Resolved);
            }

            if (geometry.Line is { } line)
            {
                DrawLine(session, line.Resolved);
            }

            if (geometry.Pointer is { } pointer)
            {
                DrawPointer(session, pointer.Resolved);
            }

            if (geometry.Callout is { Box: { } callout } calloutMark)
            {
                DrawBox(session, calloutMark.Resolved, callout);
            }

            if (geometry.Text is { Box: { } text } textMark)
            {
                DrawBox(session, textMark.Resolved, text);
            }

            DrawCaption(session, geometry);
        }
    }

    private static void DrawBackdrop(CanvasDrawingSession session, Rect canvas, StudioStyleBackground background)
    {
        switch (background.Style)
        {
            case StudioBackgroundStyle.None:
                session.FillRectangle(canvas, Black);
                break;
            case StudioBackgroundStyle.Gradient:
                var ends = StudioRenderingMath.GradientEndpoints(canvas.Width, canvas.Height, background.GradientDirectionDegrees);
                var primary = StudioStyleVisuals.ParseColor(background.Primary, Black);
                using (var brush = new CanvasLinearGradientBrush(session.Device, primary, StudioStyleVisuals.ParseColor(background.Secondary, primary))
                {
                    StartPoint = new Vector2((float)ends.StartX, (float)ends.StartY),
                    EndPoint = new Vector2((float)ends.EndX, (float)ends.EndY),
                })
                {
                    session.FillRectangle(canvas, brush);
                }

                break;
            default:
                session.FillRectangle(canvas, StudioStyleVisuals.ParseColor(background.Primary, Black));
                break;
        }
    }

    private static void DrawScreen(CanvasDrawingSession session, StudioResolvedScreen screen)
    {
        var rect = ToRect(screen.Rect);
        var radius = (float)screen.CornerRadius;
        using var card = CanvasGeometry.CreateRoundedRectangle(session, rect, radius, radius);
        DrawShadow(session, card, screen.Shadow);
        using (session.CreateLayer(1f, card))
        {
            DrawSampleWindow(session, rect);
        }
    }

    private static void DrawSampleWindow(CanvasDrawingSession session, Rect rect)
    {
        session.FillRectangle(rect, Color.FromArgb(255, 246, 247, 249));
        var bar = new Rect(rect.X, rect.Y, rect.Width, rect.Height * 0.09);
        session.FillRectangle(bar, Color.FromArgb(255, 226, 229, 235));
        var dot = (float)(bar.Height * 0.22);
        for (var i = 0; i < 3; i++)
        {
            session.FillCircle((float)(rect.X + (bar.Height * (0.7 + (i * 0.6)))), (float)(bar.Y + (bar.Height / 2)), dot,
                Color.FromArgb(255, 170, 176, 188));
        }

        var line = Color.FromArgb(255, 205, 210, 220);
        var left = rect.X + (rect.Width * 0.06);
        for (var i = 0; i < 6; i++)
        {
            var width = rect.Width * (i % 3 == 2 ? 0.34 : 0.58);
            session.FillRoundedRectangle(
                new Rect(left, rect.Y + (rect.Height * (0.18 + (i * 0.1))), width, rect.Height * 0.035),
                4,
                4,
                line);
        }

        session.FillRoundedRectangle(
            new Rect(rect.X + (rect.Width * 0.64), rect.Y + (rect.Height * 0.2), rect.Width * 0.3, rect.Height * 0.3),
            8,
            8,
            Color.FromArgb(255, 214, 224, 242));
    }

    private static void DrawCamera(CanvasDrawingSession session, StudioResolvedCamera camera, string borderColor)
    {
        var rect = ToRect(camera.Rect);
        using var shape = camera.Shape switch
        {
            StudioCameraShape.Circle => CanvasGeometry.CreateEllipse(session, (float)(rect.X + (rect.Width / 2)), (float)(rect.Y + (rect.Height / 2)), (float)(rect.Width / 2), (float)(rect.Height / 2)),
            StudioCameraShape.Rectangle => CanvasGeometry.CreateRectangle(session, rect),
            _ => CanvasGeometry.CreateRoundedRectangle(session, rect, (float)camera.CornerRadius, (float)camera.CornerRadius),
        };
        DrawShadow(session, shape, camera.Shadow);
        using (session.CreateLayer(1f, shape))
        {
            session.FillRectangle(rect, Color.FromArgb(255, 96, 112, 138));
            var head = (float)(Math.Min(rect.Width, rect.Height) * 0.2);
            session.FillCircle((float)(rect.X + (rect.Width / 2)), (float)(rect.Y + (rect.Height * 0.4)), head, Color.FromArgb(255, 205, 214, 230));
            session.FillEllipse(
                (float)(rect.X + (rect.Width / 2)),
                (float)(rect.Y + (rect.Height * 1.02)),
                (float)(rect.Width * 0.38),
                (float)(rect.Height * 0.3),
                Color.FromArgb(255, 205, 214, 230));
        }

        if (camera.BorderWidth > 0)
        {
            session.DrawGeometry(shape, StudioStyleVisuals.ParseColor(borderColor, Color.FromArgb(255, 255, 255, 255)), (float)camera.BorderWidth);
        }
    }

    private static void DrawShadow(CanvasDrawingSession session, CanvasGeometry geometry, StudioResolvedShadow shadow) =>
        DrawShadow(session, geometry, (float)shadow.Blur, shadow.Opacity, new Vector2(0, (float)shadow.OffsetY));

    private static void DrawShadow(CanvasDrawingSession session, CanvasGeometry geometry, float blur, double opacity, Vector2 offset)
    {
        if (!(blur > 0) || !(opacity > 0))
        {
            return;
        }

        using var list = new CanvasCommandList(session.Device);
        using (var inner = list.CreateDrawingSession())
        {
            inner.FillGeometry(geometry, Black);
        }

        using var effect = new ShadowEffect
        {
            Source = list,
            BlurAmount = blur,
            ShadowColor = Color.FromArgb((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), 0, 0, 0),
        };
        session.DrawImage(effect, offset);
    }

    private static ICanvasBrush MarkInk(CanvasDrawingSession session, StudioResolvedAnnotation mark, Vector2 start, Vector2 end, double opacity = 1)
    {
        var color = StudioStyleVisuals.ParseColor(mark.Fill, Black);
        var alpha = mark.Opacity * opacity;
        (start, end) = AnnotationGradient.VectorAxis(start, end, mark.GradientAngle, mark.IsStroke ? mark.Stroke : 0);
        return mark.GradientEnd is { } stop
            ? new CanvasLinearGradientBrush(session, color, StudioStyleVisuals.ParseColor(stop, color))
                { StartPoint = start, EndPoint = end, Opacity = (float)alpha }
            : new CanvasSolidColorBrush(session, WithOpacity(color, alpha));
    }

    private static void DrawArrow(CanvasDrawingSession session, StudioResolvedAnnotation arrow)
    {
        using var color = MarkInk(session, arrow, ToVector(arrow.Tail), ToVector(arrow.Anchor));
        var tip = ToVector(arrow.Anchor);
        var baseCenter = ToVector(arrow.HeadBase);
        var direction = tip - baseCenter;
        if (direction.LengthSquared() <= 0)
        {
            return;
        }

        direction = Vector2.Normalize(direction);
        var normal = new Vector2(-direction.Y, direction.X) * (float)arrow.HalfWidth;
        if (arrow.HasShaft)
        {
            session.DrawLine(ToVector(arrow.Tail), baseCenter, color, (float)arrow.Stroke, new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Flat });
        }

        using var head = new CanvasPathBuilder(session);
        head.BeginFigure(tip);
        head.AddLine(baseCenter + normal);
        head.AddLine(baseCenter - normal);
        head.EndFigure(CanvasFigureLoop.Closed);
        using var path = CanvasGeometry.CreatePath(head);
        session.FillGeometry(path, color);
    }

    private static void DrawShape(CanvasDrawingSession session, StudioResolvedAnnotation shape)
    {
        var rect = ToRect(shape.Rect);
        var start = new Vector2((float)rect.X, (float)rect.Y);
        var end = new Vector2((float)rect.Right, (float)rect.Bottom);
        if (shape.ShapeFill.Length > 0)
        {
            var inside = shape with { Fill = shape.ShapeFill, GradientEnd = shape.FillGradient?.End, GradientAngle = shape.FillGradient?.Angle };
            using var fill = MarkInk(session, inside, start, end, shape.ShapeFillOpacity);
            session.FillRectangle(rect, fill);
        }

        using var color = MarkInk(session, shape, start, end);
        session.DrawRectangle(rect, color, (float)shape.Stroke);
    }

    private static void DrawBox(CanvasDrawingSession session, StudioResolvedAnnotation mark, StudioAnnotationBox box)
    {
        var fill = WithOpacity(StudioStyleVisuals.ParseColor(mark.Fill, Black), mark.FillOpacity * mark.Opacity);
        var rect = ToRect(box.Box);
        if (box.Shape != StudioCalloutShape.Rectangle)
        {
            using var bubble = new CanvasPathBuilder(session);
            bubble.SetFilledRegionDetermination(CanvasFilledRegionDetermination.Winding);
            foreach (var contour in StudioAnnotationGeometry.GetCalloutContours(mark, box))
            {
                bubble.BeginFigure(ToVector(contour.Start));
                foreach (var segment in contour.Segments)
                {
                    if (segment.Arc is { } arc)
                    {
                        bubble.AddArc(ToVector(segment.End), (float)arc.RadiusX, (float)arc.RadiusY, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
                    }
                    else if (segment.Control is { } control)
                    {
                        bubble.AddQuadraticBezier(ToVector(control), ToVector(segment.End));
                    }
                    else
                    {
                        bubble.AddLine(ToVector(segment.End));
                    }
                }

                bubble.EndFigure(CanvasFigureLoop.Closed);
            }

            using var outline = CanvasGeometry.CreatePath(bubble);
            session.FillGeometry(outline, fill);
        }
        else
        {
            session.FillRoundedRectangle(rect, (float)mark.Radius, (float)mark.Radius, fill);
            if (box.HasPointer)
            {
                using var builder = new CanvasPathBuilder(session);
                builder.BeginFigure(ToVector(box.PointerA));
                builder.AddLine(ToVector(mark.Anchor));
                builder.AddLine(ToVector(box.PointerB));
                builder.EndFigure(CanvasFigureLoop.Closed);
                using var pointer = CanvasGeometry.CreatePath(builder);
                session.FillGeometry(pointer, fill);
            }
        }

        using var format = new CanvasTextFormat
        {
            FontFamily = "Segoe UI",
            FontSize = (float)mark.Font,
            WordWrapping = CanvasWordWrapping.NoWrap,
        };
        session.DrawText(SampleText(mark), ToRect(box.TextRect), WithOpacity(StudioStyleVisuals.ParseColor(mark.TextColor, Black), mark.Opacity), format);
    }

    private static void DrawLine(CanvasDrawingSession session, StudioResolvedAnnotation line)
    {
        using var color = MarkInk(session, line, ToVector(line.Tail), ToVector(line.Anchor), line.FillOpacity);
        session.DrawLine(ToVector(line.Anchor), ToVector(line.Tail), color, (float)line.Stroke, new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round });
    }

    private static void DrawPointer(CanvasDrawingSession session, StudioResolvedAnnotation pointer)
    {
        using var builder = new CanvasPathBuilder(session);
        var points = StudioAnnotationGeometry.GetPointerOutline(pointer.Anchor, pointer.PointerStyle, pointer.PointerSide);
        builder.BeginFigure(ToVector(points[0]));
        for (var i = 1; i < points.Length; i++)
        {
            builder.AddLine(ToVector(points[i]));
        }

        builder.EndFigure(CanvasFigureLoop.Closed);
        using var outline = CanvasGeometry.CreatePath(builder);
        using (session.CreateLayer((float)Math.Clamp(pointer.Opacity * pointer.FillOpacity, 0, 1)))
        {
            if (pointer.HasShadow)
            {
                var offset = new Vector2((float)pointer.Stroke);
                DrawShadow(session, outline, (float)pointer.Stroke, StudioAnnotationGeometry.PointerShadowOpacity, offset);
            }

            session.FillGeometry(outline, StudioStyleVisuals.ParseColor(pointer.Fill, Black));
            if (pointer.Stroke > 0)
            {
                session.DrawGeometry(outline, StudioStyleVisuals.ParseColor(pointer.TextColor, Black), (float)pointer.Stroke, new CanvasStrokeStyle { LineJoin = CanvasLineJoin.Round });
            }
        }
    }

    // The way the Captions page draws a look: the panel, the shadow, the outline, and the letters.
    private static void DrawCaption(CanvasDrawingSession session, StudioStyleSampleGeometry geometry)
    {
        var style = geometry.Caption.Style;
        using var format = new CanvasTextFormat
        {
            FontFamily = "Segoe UI",
            FontSize = (float)style.TextHeight,
            FontWeight = style.IsBold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
            WordWrapping = CanvasWordWrapping.NoWrap,
        };
        using var layout = new CanvasTextLayout(session, AppText.Get("SavedStyleSampleCaption"), format, (float)style.LongestLine, (float)geometry.CanvasHeight);
        var bounds = layout.LayoutBounds;
        var origin = new Vector2(
            (float)((geometry.CanvasWidth - bounds.Width) / 2 - bounds.X),
            (float)(style.TopOfText(geometry.Caption.Position, bounds.Height, geometry.CanvasHeight) - bounds.Y));
        if (style.PanelReach > 0)
        {
            var reach = (float)style.PanelReach;
            session.FillRectangle(
                origin.X + (float)bounds.X - reach,
                origin.Y + (float)bounds.Y - reach,
                (float)bounds.Width + (reach * 2),
                (float)bounds.Height + (reach * 2),
                ToColor(style.Panel));
        }

        if (style.OutlineWidth > 0 || style.ShadowOffset > 0)
        {
            using var letters = CanvasGeometry.CreateText(layout);
            using var stroke = new CanvasStrokeStyle
            {
                StartCap = CanvasCapStyle.Round,
                EndCap = CanvasCapStyle.Round,
                DashCap = CanvasCapStyle.Round,
                LineJoin = CanvasLineJoin.Round,
            };
            var strokeWidth = (float)(style.OutlineWidth * 2);
            if (style.ShadowOffset > 0)
            {
                var at = origin + new Vector2((float)style.ShadowOffset);
                var shadow = ToColor(style.Shadow with { Opacity = 1 });
                using (session.CreateLayer((float)style.Shadow.Opacity))
                {
                    if (strokeWidth > 0)
                    {
                        session.DrawGeometry(letters, at, shadow, strokeWidth, stroke);
                    }

                    session.FillGeometry(letters, at, shadow);
                }
            }

            if (style.OutlineWidth > 0)
            {
                using (session.CreateLayer((float)style.Outline.Opacity))
                {
                    session.DrawGeometry(letters, origin, ToColor(style.Outline with { Opacity = 1 }), strokeWidth, stroke);
                }
            }
        }

        session.DrawTextLayout(layout, origin, ToColor(style.Text));
    }

    private static Color WithOpacity(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Round(color.A * Math.Clamp(opacity, 0, 1)), color.R, color.G, color.B);

    private static Color ToColor(StudioCaptionPaint paint) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(paint.Opacity, 0, 1) * 255), paint.Red, paint.Green, paint.Blue);

    private static Rect ToRect(StudioFrameRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    private static Vector2 ToVector(StudioPoint point) => new((float)point.X, (float)point.Y);

    private static Vector2 ToVector(TinyClips.Core.Editing.PointD point) => new((float)point.X, (float)point.Y);
}
