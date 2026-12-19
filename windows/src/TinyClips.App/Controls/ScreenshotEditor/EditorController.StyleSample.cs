using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Microsoft.UI.Text;
using TinyClips.Core.Editing;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.App.ScreenshotEditor;

internal sealed partial class EditorController
{
    // A fixed illustration in source pixels. No editor instance, bitmap or image path is involved.
    internal static void DrawStyleSample(CanvasDrawingSession target, Size available, ScreenshotLookStyle style)
    {
        if (available.Width <= 0 || available.Height <= 0) return;
        var (marks, canvas) = style;
        var frame = ExportFrameLayout.Create(640, 320, canvas.Padding, ExportFramePreset.Original,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center);
        var bounds = new Rect(0, 0, frame.FrameSize.Width, frame.FrameSize.Height);
        using var commands = new CanvasCommandList(target.Device);
        using (var ds = commands.CreateDrawingSession())
        {
            switch (canvas.Backdrop)
            {
                case LookBackdrop.Solid:
                    ds.FillRectangle(bounds, canvas.Primary!.Value);
                    break;
                case LookBackdrop.Gradient:
                    DrawCanvasGradient(ds, bounds, canvas.Primary!.Value, canvas.Secondary!.Value, canvas.Direction!.Value);
                    break;
                case LookBackdrop.Keep:
                    ds.FillRectangle(bounds, Color.FromArgb(255, 105, 119, 144));
                    break;
            }

            var radius = (float)canvas.Corners;
            using var card = CanvasGeometry.CreateRoundedRectangle(ds, frame.ImageBounds, radius, radius);
            if (canvas.Shadow > 0) DrawCardShadow(ds, card, canvas.Shadow);
            using var clip = ds.CreateLayer(1, card);
            ds.Transform = Matrix3x2.CreateTranslation((float)frame.ImageBounds.X, (float)frame.ImageBounds.Y);
            DrawSampleWindow(ds);

            void Draw(ScreenshotAnnotation mark)
            {
                marks.Restyle(mark, apply: true);
                DrawAnnotationToSession(ds, mark.CaptureSnapshot());
            }

            Draw(new() { Tool = EditTool.Rectangle, Bounds = new Rect(406, 78, 190, 96), CornerRadius = 20 });
            Draw(new()
            {
                Tool = EditTool.Arrow, Points = { new(334, 246), new(402, 178) },
                StrokeAlignment = StrokeAlignment.Outside,
            });
            Draw(new() { Tool = EditTool.Counter, Bounds = new Rect(42, 211, 70, 70), Number = 1 });
            Draw(new()
            {
                Tool = EditTool.Text, Text = "Start here", FontSize = 30, Bold = true, Bounds = new Rect(148, 226, 144, 40),
                TextBoxStyle = TextBoxStyle.Resolve(TextBoxPreset.Outline, marks.Ink, 30).Style,
            });
        }
        var scale = Math.Min(available.Width / bounds.Width, available.Height / bounds.Height);
        var width = bounds.Width * scale;
        var height = bounds.Height * scale;
        target.DrawImage(commands, new Rect((available.Width - width) / 2, (available.Height - height) / 2, width, height), bounds);
    }

    private static void DrawSampleWindow(CanvasDrawingSession ds)
    {
        var bar = Color.FromArgb(255, 232, 237, 246);
        var muted = Color.FromArgb(255, 192, 202, 220);
        var dark = Color.FromArgb(255, 41, 54, 80);
        ds.FillRectangle(0, 0, 640, 320, Colors.White);
        ds.FillRectangle(0, 0, 640, 50, bar);
        for (var i = 0; i < 3; i++) ds.FillCircle(32 + 23 * i, 25, 7, muted);
        ds.FillRoundedRectangle(200, 14, 240, 22, 11, 11, Colors.White);
        using var title = new CanvasTextFormat { FontSize = 34, FontWeight = FontWeights.Bold };
        ds.DrawText("Project files", 44, 78, dark, title);
        ds.FillRoundedRectangle(44, 139, 270, 10, 5, 5, muted);
        ds.FillRoundedRectangle(44, 164, 192, 10, 5, 5, bar);
        var button = new Rect(424, 96, 154, 60);
        ds.FillRoundedRectangle(button, 12, 12, dark);
        using var label = new CanvasTextFormat
        {
            FontSize = 29, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        ds.DrawText("Share", button, Colors.White, label);
    }
}
