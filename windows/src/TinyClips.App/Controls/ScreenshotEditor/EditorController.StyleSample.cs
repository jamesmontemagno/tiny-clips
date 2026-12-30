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
    // A bounded illustration in source pixels. The document and its pixels never enter Settings.
    internal static void DrawStyleSample(CanvasDrawingSession target, Size available, ScreenshotLookStyle style,
        EditTool tool = EditTool.Background, ShapeKind kind = ShapeKind.Rectangle, CalloutShape? label = null)
    {
        if (available.Width <= 0 || available.Height <= 0) return;
        var tools = style.Tools;
        using var commands = new CanvasCommandList(target.Device);
        Rect bounds;
        using (var ds = commands.CreateDrawingSession())
        {
            bounds = tool == EditTool.Background
                ? DrawSampleCanvas(ds, tools, style.Canvas)
                : DrawSampleTool(ds, tools, tool, kind, label);
        }
        var scale = Math.Min(available.Width / bounds.Width, available.Height / bounds.Height);
        var width = bounds.Width * scale;
        var height = bounds.Height * scale;
        target.DrawImage(commands, new Rect((available.Width - width) / 2, (available.Height - height) / 2, width, height), bounds);
    }

    private static Rect DrawSampleCanvas(CanvasDrawingSession ds, ScreenshotLookTools tools, ScreenshotLookCanvas canvas)
    {
        var settings = canvas.Frame;
        var badge = NewCounter(tools.Counter, new Point(4, 236), 1).CaptureSnapshot();
        var overflow = settings.Expand ? AnnotationOverflowMath.Compute(new[] { badge }, 640, 320) : default;
        var frame = ExportFrameLayout.Create(640, 320, canvas.Padding, settings.Preset, settings.Horizontal, settings.Vertical, overflow);
        var bounds = new Rect(0, 0, frame.FrameSize.Width, frame.FrameSize.Height);
        switch (canvas.Backdrop)
        {
            case LookBackdrop.Solid:
                ds.FillRectangle(bounds, canvas.Primary!.Value);
                break;
            case LookBackdrop.Gradient:
                DrawCanvasGradient(ds, bounds, canvas.Primary!.Value, canvas.Secondary!.Value, canvas.Direction!.Value);
                break;
            case LookBackdrop.Keep:
                ds.FillRectangle(ScreenshotBackgroundLayout.Create(640, 480, frame.FrameSize, settings.Placement),
                    Color.FromArgb(255, 105, 119, 144));
                break;
        }

        var radius = (float)canvas.Corners;
        using var card = CanvasGeometry.CreateRoundedRectangle(ds, frame.ImageBounds, radius, radius);
        if (canvas.Shadow > 0) DrawCardShadow(ds, card, canvas.Shadow);
        var translate = Matrix3x2.CreateTranslation((float)frame.ImageBounds.X, (float)frame.ImageBounds.Y);
        using (ds.CreateLayer(1, card))
        {
            ds.Transform = translate;
            DrawSampleWindow(ds);
            if (!settings.Expand) DrawAnnotationToSession(ds, badge);
            DrawAnnotationToSession(ds, NewStroke(tools, EditTool.Rectangle, ShapeKind.Rectangle, new Rect(406, 78, 190, 96)).CaptureSnapshot());
            var arrow = NewStroke(tools, EditTool.Arrow, default, default);
            arrow.Points.Add(new(332, 247));
            arrow.Points.Add(new(400, 177));
            DrawAnnotationToSession(ds, arrow.CaptureSnapshot());
            DrawSampleLabel(ds, tools.Labels.Plain, null, new Rect(100, 181, 202, 114));
            ds.Transform = Matrix3x2.Identity;
        }
        if (settings.Expand)
        {
            ds.Transform = translate;
            DrawAnnotationToSession(ds, badge);
        }
        return bounds;
    }

    private static Rect DrawSampleTool(CanvasDrawingSession ds, ScreenshotLookTools tools, EditTool tool,
        ShapeKind kind, CalloutShape? shape)
    {
        DrawSampleWindow(ds);
        var area = new Rect(400, 38, 196, 176);
        var mark = NewStroke(tools, tool, kind, area);
        switch (tool)
        {
            case EditTool.Arrow:
            case EditTool.Line:
                mark.Points.Add(new(205, 203));
                mark.Points.Add(new(425, 137));
                break;
            case EditTool.Pen:
                Vector2[] path = [new(95, 205), new(133, 239), new(150, 240), new(204, 192), new(220, 195),
                    new(256, 234), new(280, 232), new(315, 190)];
                mark.Points.AddRange(path);
                break;
            case EditTool.Text:
                var box = new Rect(46, 179, 290, 132);
                DrawSampleLabel(ds, tools.Labels.For(shape), shape, box);
                return box;
            case EditTool.Counter:
                mark = NewCounter(tools.Counter, new Point(386, 141), 1);
                break;
            case EditTool.Pointer:
                mark = NewPointer(tools.Pointer, Math.Min(tools.PointerSize, 320), new Point(438, 122));
                break;
            case EditTool.Emoji:
                mark = NewEmoji(tools.Emoji, new Point(400, 105), 640, 320);
                break;
            case EditTool.Image:
                mark.Bounds = new Rect(180, 90, 280, 140);
                mark.ImageAppearance = tools.Image;
                using (var sample = new CanvasRenderTarget(ds.Device, 640, 320, 96))
                {
                    using (var pixels = sample.CreateDrawingSession()) DrawSampleWindow(pixels);
                    DrawImageAnnotation(ds, mark.CaptureSnapshot(), sample);
                }
                return CloseUp(mark);
            case EditTool.Magnify:
            case EditTool.Redact:
                mark = tool == EditTool.Magnify
                    ? NewLens(tools, new Point(171, 103), 640, 320)
                    : NewStroke(tools, tool, default, new Rect(40, 79, 201, 49));
                // Use the same redaction effects and lens rasterizer as export, on synthetic pixels only.
                using (var source = new CanvasRenderTarget(ds.Device, 640, 320, 96))
                {
                    using (var pixels = source.CreateDrawingSession()) DrawSampleWindow(pixels);
                    DrawAnnotation(ds, source, mark.CaptureSnapshot(), [], CancellationToken.None);
                }
                return CloseUp(mark);
        }
        DrawAnnotationToSession(ds, mark.CaptureSnapshot());
        return CloseUp(mark);
    }

    private static Rect CloseUp(Annotation mark)
    {
        var b = AnnotationOverflowMath.VisualBounds(mark.CaptureSnapshot()) ?? ToRectD(mark.Bounds);
        var w = Math.Max(196, b.Width + 40);
        var h = Math.Max(112, b.Height + 40);
        return new Rect(b.Center.X - w / 2, b.Center.Y - h / 2, w, h);
    }

    private static void DrawSampleLabel(CanvasDrawingSession ds, LookText label, CalloutShape? shape, Rect area)
    {
        var text = new AnnotationText(label.Size > 80 ? "Hi" : "Start here", label.Font, label.Size, label.Color,
            label.Bold, label.Italic, label.Underline, label.Strikethrough, label.Box, shape,
            label.PointerWidth ?? CalloutAppearance.InitialPointerWidth(label.Size), label.PointerWidth.HasValue);
        var mark = new Annotation { Tool = shape.HasValue ? EditTool.Callout : EditTool.Text, CalloutShape = shape ?? default };
        text.ApplyTo(mark);
        if (shape.HasValue)
        {
            if (!CalloutLayout.TryPlace(mark, new(2048, 2048), 4096, 4096, CalloutTextMetrics.Measure,
                CalloutTextMetrics.NaturalWidth(mark))) return;
        }
        else UpdateTextBounds(mark);
        var snapshot = mark.CaptureSnapshot();
        var b = AnnotationOverflowMath.VisualBounds(snapshot)!.Value;
        var scale = Math.Min(1.4, Math.Min(area.Width / (b.Width + 12), area.Height / (b.Height + 12)));
        var previous = ds.Transform;
        ds.Transform = Matrix3x2.CreateScale((float)scale) * Matrix3x2.CreateTranslation(
            (float)(area.X + area.Width / 2 - b.Center.X * scale),
            (float)(area.Y + area.Height / 2 - b.Center.Y * scale)) * previous;
        DrawAnnotationToSession(ds, snapshot);
        ds.Transform = previous;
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
