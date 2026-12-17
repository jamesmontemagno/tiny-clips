using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
        return Win2DXamlGeometry.From(stroked);
    }
}
