using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using TinyClips.Core.Editing;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>Draw the same contours and source-pixel text layout as the editor preview.
/// The caller owns the session's rotation, scale and output transform.</summary>
internal static class CalloutPainter
{
    public static void Draw(CanvasDrawingSession ds, AnnotationSnapshot a)
    {
        static Vector2 V(PointD p) => new((float)p.X, (float)p.Y);
        var b = new RectD(a.Bounds.X, a.Bounds.Y, a.Bounds.Width, a.Bounds.Height);
        var tip = a.Points.Length == 1 ? new PointD(a.Points[0].X, a.Points[0].Y) : b.Center;
        using var builder = new CanvasPathBuilder(ds);
        builder.SetFilledRegionDetermination(CanvasFilledRegionDetermination.Winding);
        foreach (var contour in CalloutGeometry.Contours(b, tip, a.TextBoxStyle.CornerRadius, a.PointerWidth, a.CalloutShape))
        {
            builder.BeginFigure(V(contour.Start));
            foreach (var segment in contour.Segments)
            {
                if (segment.Arc is { } arc)
                    builder.AddArc(V(segment.End), (float)arc.RadiusX, (float)arc.RadiusY, 0,
                        CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
                else if (segment.Control is { } control)
                    builder.AddQuadraticBezier(V(control), V(segment.End));
                else builder.AddLine(V(segment.End));
            }
            builder.EndFigure(CanvasFigureLoop.Closed);
        }
        using var geometry = CanvasGeometry.CreatePath(builder);
        ds.FillGeometry(geometry, a.TextBoxStyle.BackgroundColor);
        if (a.TextBoxStyle.BorderWidth > 0 && a.TextBoxStyle.BorderColor.A > 0)
        {
            using var stroke = new CanvasStrokeStyle { LineJoin = CanvasLineJoin.Round };
            ds.DrawGeometry(geometry, a.TextBoxStyle.BorderColor, (float)a.TextBoxStyle.BorderWidth, stroke);
        }

        var area = a.CalloutInk.Apply(CalloutGeometry.TextArea(b, a.CalloutShape, a.TextBoxStyle));
        using var format = CalloutTextMetrics.Format(a.FontFamily, a.FontSize, a.Bold, a.Italic);
        if (!a.UsesCalloutSoftWrap) format.WordWrapping = CanvasWordWrapping.NoWrap;
        using var layout = new CanvasTextLayout(ds, a.Text, format, (float)area.Width, 0);
        if (a.Underline) layout.SetUnderline(0, a.Text.Length, true);
        if (a.Strikethrough) layout.SetStrikethrough(0, a.Text.Length, true);
        ds.DrawTextLayout(layout, new Vector2((float)area.X, (float)area.Y), a.Color);
    }
}
