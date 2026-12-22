using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using TinyClips.Core.Studio.Rendering;
using Windows.UI;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// Draws the primitives of a click effect (<see cref="StudioClickEffects"/>) on a Win2D surface, for the
/// style sample and the style tiles. The video draws the same primitives with Direct2D.
/// </summary>
internal static class StudioClickPrimitiveDrawing
{
    public static void Draw(CanvasDrawingSession session, IReadOnlyList<StudioClickPrimitive> primitives, Color color)
    {
        using var roundCaps = new CanvasStrokeStyle
        {
            StartCap = CanvasCapStyle.Round,
            EndCap = CanvasCapStyle.Round,
            DashCap = CanvasCapStyle.Round,
        };
        foreach (var primitive in primitives)
        {
            var tint = Color.FromArgb((byte)Math.Round(Math.Clamp(primitive.Alpha, 0, 1) * 255), color.R, color.G, color.B);
            var at = new Vector2((float)primitive.X, (float)primitive.Y);
            switch (primitive.Kind)
            {
                case StudioClickPrimitiveKind.Ring:
                    session.DrawCircle(at, (float)primitive.Radius, tint, (float)primitive.StrokeWidth);
                    break;
                case StudioClickPrimitiveKind.Disc:
                    session.FillCircle(at, (float)primitive.Radius, tint);
                    break;
                case StudioClickPrimitiveKind.Line:
                    session.DrawLine(at, new Vector2((float)primitive.X2, (float)primitive.Y2), tint, (float)primitive.StrokeWidth, roundCaps);
                    break;
                case StudioClickPrimitiveKind.Chip:
                    DrawChip(session, primitive, at, color);
                    break;
            }
        }
    }

    private static void DrawChip(CanvasDrawingSession session, StudioClickPrimitive chip, Vector2 center, Color color)
    {
        var (red, green, blue) = StudioClickEffects.RotateHue(color.R, color.G, color.B, chip.HueDegrees);
        var tint = Color.FromArgb((byte)Math.Round(Math.Clamp(chip.Alpha, 0, 1) * 255), red, green, blue);
        var restore = session.Transform;
        session.Transform = Matrix3x2.CreateRotation((float)chip.Rotation, center) * restore;
        try
        {
            session.FillRectangle((float)(chip.X - (chip.Width / 2)), (float)(chip.Y - (chip.Height / 2)), (float)chip.Width, (float)chip.Height, tint);
        }
        finally
        {
            session.Transform = restore;
        }
    }
}
