using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Editing;
using Microsoft.Graphics.Canvas;

namespace TinyClips.App.Tests;

/// <summary>Exercise the shipping DirectWrite layout, not estimated character counts.</summary>
public sealed class CalloutTextLayoutTests
{
    private static ScreenshotAnnotation Thought(string text, int width = 1920, int height = 1080, bool italic = false, double size = 64)
    {
        var starter = CalloutAppearance.Starter(CalloutShape.Thought, CalloutAppearance.AgentKey, size);
        var a = new ScreenshotAnnotation { Tool = EditTool.Callout, CalloutShape = CalloutShape.Thought,
            TextBoxStyle = starter.Style, Color = starter.TextColor, Text = text, FontSize = size, Italic = italic };
        Assert.True(CalloutLayout.TryPlace(a, new(width / 2d, height / 2d), width, height,
            CalloutTextMetrics.Measure, CalloutTextMetrics.NaturalWidth(a)));
        Assert.True(a.IsCalloutAutoWidth);
        return a;
    }

    [Theory]
    [InlineData("Hello World")]
    [InlineData("Hello World\njazz")]
    public void LargeTextFitsItsWidestExplicitLineWithoutAnExtraBreak(string text)
    {
        var a = Thought(text);
        Assert.False(a.UsesCalloutSoftWrap);
        var natural = CalloutTextMetrics.NaturalWidth(a);
        Assert.Equal(Math.Ceiling(CalloutGeometry.BodyExtent(natural, a.CalloutShape, a.TextBoxStyle)), a.Bounds.Width);
        Assert.Equal(0, a.CalloutMinimumHeight);
        var before = a.CaptureSnapshot();
        a.FontSize = 32;
        Assert.True(Edit(a, before));
        Assert.False(a.UsesCalloutSoftWrap);
        Assert.True(a.Bounds.Width < before.Bounds.Width && a.Bounds.Height < before.Bounds.Height);
        Assert.Equal(before.Bounds.X + before.Bounds.Width / 2, a.Bounds.X + a.Bounds.Width / 2, 4);
        Assert.Equal(before.Bounds.Y + before.Bounds.Height / 2, a.Bounds.Y + a.Bounds.Height / 2, 4);
        Assert.Equal(before.Points[0], a.Points[0]);
    }

    [Fact]
    public void ExportPaintsBothWordsInOneBandAndLeavesGapsBetweenCloudDots()
    {
        var a = Thought("Hello World");
        using var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), 1920, 1080, 96);
        using (var ds = target.CreateDrawingSession())
        {
            ds.Clear(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            CalloutPainter.Draw(ds, a.CaptureSnapshot());
        }
        var b = new RectD(a.Bounds.X, a.Bounds.Y, a.Bounds.Width, a.Bounds.Height);
        var area = CalloutGeometry.TextArea(b, a.CalloutShape, a.TextBoxStyle);
        var w = (int)Math.Ceiling(area.Width);
        var h = (int)Math.Ceiling(area.Height);
        var pixels = target.GetPixelColors((int)area.Left, (int)area.Top, w, h);
        var ink = Enumerable.Range(0, pixels.Length)
            .Where(i => pixels[i] is { R: < 100, G: < 100, B: < 100, A: > 200 }).ToArray();
        Assert.NotEmpty(ink);
        Assert.True(ink.Max(i => i % w) - ink.Min(i => i % w) > .85 * area.Width);
        Assert.InRange(ink[^1] / w - ink[0] / w, a.FontSize / 2, a.FontSize);

        var tip = a.Points[0];
        var dots = CalloutGeometry.Contours(b, new(tip.X, tip.Y), a.TextBoxStyle.CornerRadius, a.PointerWidth, CalloutShape.Thought)
            .Skip(1).Select(c => c.Segments[0].Arc!.Value).ToArray();
        Assert.Equal(3, dots.Length);
        foreach (var dot in dots)
            Assert.True(target.GetPixelColors((int)dot.Center.X, (int)dot.Center.Y, 1, 1)[0].A > 240);
        // The middle and last dots have the widest gap, even with the 3px outline.
        Assert.Equal(0, target.GetPixelColors((int)((dots[1].Center.X + dots[2].Center.X) / 2),
            (int)((dots[1].Center.Y + dots[2].Center.Y) / 2), 1, 1)[0].A);
    }

    [Theory]
    [InlineData("A longer label explains the sequence without taking the entire width of the image.", 28)]
    [InlineData("Consideration Consideration", 64)]
    public void AutoWidthWrapsAtTheCapThenShrinksToTheWidestWrappedLine(string text, int fontSize)
    {
        var a = Thought(text, size: fontSize);
        var cap = CalloutLayout.WidthCap(1920, a.TextBoxStyle);
        var atCap = CalloutTextMetrics.Measure(a, cap)!.Value;
        var actual = CalloutTextMetrics.Measure(a, a.Bounds.Width)!.Value;
        Assert.True(a.UsesCalloutSoftWrap);
        Assert.Equal(2, atCap.LineCount);
        Assert.Equal(atCap.LineCount, actual.LineCount);
        Assert.Equal(atCap.WidestLine, actual.WidestLine, 3);
        Assert.Equal(Math.Ceiling(CalloutGeometry.BodyExtent(atCap.WidestLine, a.CalloutShape, a.TextBoxStyle)), a.Bounds.Width);
        Assert.True(a.Bounds.Width < cap);
        if (fontSize == 64) Assert.True(a.Bounds.Width < cap * .85);
        Assert.Equal(160, CalloutLayout.WidthCap(240, a.TextBoxStyle));
        Assert.Equal(97, CalloutLayout.WidthCap(100, a.TextBoxStyle));
    }

    [Theory]
    [InlineData("jazz staff\njf", false)]
    [InlineData("jazz staff after takeoff", true)]
    public void CenteredItalicInkOnEachLineStaysInsideTheSafeArea(string text, bool wraps)
    {
        var a = Thought(text, width: 1400, italic: true);
        Assert.Equal(wraps, a.UsesCalloutSoftWrap);
        using var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), 1920, 1080, 96);
        using (var ds = target.CreateDrawingSession())
        {
            ds.Clear(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            CalloutPainter.Draw(ds, a.CaptureSnapshot());
        }
        var b = new RectD(a.Bounds.X, a.Bounds.Y, a.Bounds.Width, a.Bounds.Height);
        var area = CalloutGeometry.TextArea(b, a.CalloutShape, a.TextBoxStyle);
        var x = (int)b.Left;
        var y = (int)b.Top;
        var w = (int)Math.Ceiling(b.Width);
        var pixels = target.GetPixelColors(x, y, w, (int)Math.Ceiling(b.Height));
        var ink = Enumerable.Range(0, pixels.Length)
            .Where(i => pixels[i] is { R: < 100, G: < 100, B: < 100, A: > 200 })
            .Select(i => (X: x + i % w, Y: y + i / w)).ToArray();
        Assert.NotEmpty(ink);
        Assert.All(ink, p =>
        {
            Assert.InRange(p.X, Math.Floor(area.Left), Math.Ceiling(area.Right));
            Assert.InRange(p.Y, Math.Floor(area.Top), Math.Ceiling(area.Bottom));
        });
        foreach (var line in new[] { ink.Where(p => p.Y < area.Center.Y), ink.Where(p => p.Y >= area.Center.Y) })
        {
            Assert.NotEmpty(line);
            Assert.InRange((line.Min(p => p.X) + line.Max(p => p.X)) / 2d, area.Center.X - 7, area.Center.X + 7);
        }
    }

    [Fact]
    public void StarterMetricsTrackFontButAnExistingPointerKeepsItsSizeAndTarget()
    {
        var a = Thought("Hello World");
        var b = a.Bounds;
        Assert.Equal((26d, 19d, 48d, 80d),
            (a.TextBoxStyle.Padding, a.TextBoxStyle.CornerRadius, a.PointerWidth, a.Points[0].Y - b.Bottom));
        var before = a.CaptureSnapshot();
        a.FontSize = 28;
        Assert.True(Edit(a, before));
        Assert.Equal((11d, 8d, 48d), (a.TextBoxStyle.Padding, a.TextBoxStyle.CornerRadius, a.PointerWidth));
        Assert.Equal(before.Points[0], a.Points[0]);
        var small = Thought("Hi", size: 28);
        Assert.Equal((24d, 40d), (small.PointerWidth, small.Points[0].Y - small.Bounds.Bottom));
    }

    [Fact]
    public void ManualWidthAppliesToLaterTextAndUndoRestoresAutomaticSizing()
    {
        var a = Thought("Hello World");
        var initial = a.CaptureSnapshot();
        var history = new AnnotationEditHistory<AnnotationSnapshot>(initial, EqualityComparer<AnnotationSnapshot>.Default);
        Assert.True(CalloutLayout.TryResizeWidth(a, a.Bounds.Left, a.Bounds.Width, 1920, 1080, CalloutTextMetrics.Measure));
        Assert.True(a.IsCalloutAutoWidth);
        Assert.True(CalloutLayout.TryResizeWidth(a, a.Bounds.Left, 330, 1920, 1080, CalloutTextMetrics.Measure));
        history.Record(a.CaptureSnapshot());
        Assert.False(a.IsCalloutAutoWidth);
        Assert.True(a.UsesCalloutSoftWrap);
        a.RestoreSnapshot(history.Undo());
        Assert.True(a.IsCalloutAutoWidth);
        Assert.False(a.UsesCalloutSoftWrap);
        Assert.Equal(initial.Bounds, a.Bounds);
        a.RestoreSnapshot(history.Redo());
        var before = a.CaptureSnapshot();
        a.Text = "Hi";
        Assert.True(Edit(a, before));
        Assert.False(a.IsCalloutAutoWidth);
        Assert.Equal(330, a.Bounds.Width);
        var copy = new ScreenshotAnnotation();
        copy.RestoreSnapshot(a.CaptureSnapshot());
        Assert.Equal((a.Bounds, a.IsCalloutAutoWidth), (copy.Bounds, copy.IsCalloutAutoWidth));
    }

    [Fact]
    public void AgentWidthAndMinimumHeightStayAuthoritative()
    {
        var input = System.Text.Json.Nodes.JsonNode.Parse("""
            [{"type":"callout","calloutShape":"thought","text":"Hello World","fontSize":64,
              "bounds":{"x":200,"y":150,"width":370,"height":354},"points":[{"x":420,"y":740}]}]
            """);
        var a = Assert.Single(TinyClips.Core.Automation.AutomationAnnotationParser.Parse(input, 1920, 1080));
        Assert.True(CalloutLayout.TryReflow(a, 1920, 1080, CalloutTextMetrics.Measure));
        Assert.True(a.UsesCalloutSoftWrap);
        Assert.False(a.IsCalloutAutoWidth);
        Assert.Equal(370, a.Bounds.Width);
        Assert.Equal((8d, 6d, 24d), (a.TextBoxStyle.Padding, a.TextBoxStyle.CornerRadius, a.PointerWidth));
        Assert.True(a.Bounds.Height >= 354);
        a.Text = "Hi";
        Assert.True(CalloutLayout.TryReflow(a, 1920, 1080, CalloutTextMetrics.Measure));
        Assert.Equal(354, a.Bounds.Height);
    }

    private static bool Edit(ScreenshotAnnotation a, AnnotationSnapshot before) =>
        CalloutLayout.TryFinishEdit(a, before, a.TextShape, 1920, 1080, CalloutTextMetrics.Measure,
            _ => throw new InvalidOperationException(), CalloutTextMetrics.NaturalWidth);

    [Fact]
    public void DialogCommitsFinalTextTypographyShapePointerAndStyleTogetherOrNotAtAll()
    {
        var a = Thought("Short note");
        var original = a.CaptureSnapshot();
        var history = new AnnotationEditHistory<AnnotationSnapshot>(original, EqualityComparer<AnnotationSnapshot>.Default);
        var dark = TextBoxStyle.Resolve(TextBoxPreset.Dark, CalloutAppearance.AgentKey, 39);
        a.Text = "New text"; a.FontSize = 39; a.Bold = true; a.Italic = true; a.PointerWidth = 36;
        a.TextBoxStyle = dark.Style with { Overrides = TextStyleOverrides.All }; a.Color = dark.TextColor;
        Assert.True(CalloutLayout.TryFinishEdit(a, original, CalloutShape.Oval, 1920, 1080, CalloutTextMetrics.Measure,
            _ => throw new InvalidOperationException(), CalloutTextMetrics.NaturalWidth));
        history.Record(a.CaptureSnapshot());
        var edited = a.CaptureSnapshot();
        a.RestoreSnapshot(history.Undo());
        Assert.False(history.CanUndo);
        Assert.Equal((original.Text, original.TextBoxStyle, original.Bounds, original.PointerWidth, original.CalloutShape),
            (a.Text, a.TextBoxStyle, a.Bounds, a.PointerWidth, a.CalloutShape));
        a.RestoreSnapshot(history.Redo());
        Assert.Equal(("New text", CalloutShape.Oval, true, true, 39d, 36d, TextBoxPreset.Dark),
            (a.Text, a.CalloutShape, a.Bold, a.Italic, a.FontSize, a.PointerWidth, a.TextBoxStyle.Preset));
        a.Text = "Would not fit"; a.FontSize = 400;
        Assert.False(CalloutLayout.TryFinishEdit(a, edited, CalloutShape.Thought, 20, 20, CalloutTextMetrics.Measure,
            _ => throw new InvalidOperationException(), CalloutTextMetrics.NaturalWidth));
        Assert.Equal(edited with { Points = default }, a.CaptureSnapshot() with { Points = default });
        Assert.Equal(edited.Points[0], a.Points[0]);
    }
}
