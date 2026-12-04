using TinyClips.Core.Editing;
using Windows.UI;

namespace TinyClips.Core.Tests;

public sealed class CalloutConversionTests
{
    private static readonly Color PlainColor = Color.FromArgb(255, 255, 0, 0);
    private static readonly Color Ink = Color.FromArgb(255, 52, 33, 75);

    private static bool Convert(ScreenshotAnnotation text, CalloutShape? shape, int width = 900, int height = 600) =>
        CalloutLayout.TryChangeShape(text, shape, width, height, PlainColor,
            (a, w) => CalloutGeometry.TextArea(new(0, 0, w, 0), a.CalloutShape, a.TextBoxStyle).Width >= 40
                ? new CalloutMeasurement(Math.Ceiling(CalloutGeometry.BodyExtent(40, a.CalloutShape, a.TextBoxStyle))) : null,
            a => a.Bounds = new(a.Bounds.X, a.Bounds.Y, 100, 40), _ => 100);

    [Fact]
    public void ConversionPreservesIdentityOrderTypeAttributesAndUndoRedoRestoresTheWholeStyle()
    {
        var text = new ScreenshotAnnotation { Tool = EditTool.Text, Bounds = new(200, 150, 100, 40),
            Color = Ink, Text = "Note\nhere", FontFamily = "Georgia", FontSize = 32, Bold = true, Italic = true,
            Underline = true, Strikethrough = true, Rotation = 27, TextBoxStyle = TextBoxStyle.Plain.WithExplicitForeground() };
        ScreenshotAnnotation[] list = [new(), text, new()];
        var history = new AnnotationEditHistory<AnnotationSnapshot>(text.CaptureSnapshot(), EqualityComparer<AnnotationSnapshot>.Default);
        foreach (CalloutShape? shape in new CalloutShape?[] { CalloutShape.Rectangle, CalloutShape.Oval, CalloutShape.Thought, null })
        {
            Assert.True(Convert(text, shape));
            Assert.Same(text, list[1]);
            Assert.Equal(shape, text.TextShape);
            Assert.Equal((250d, 170d), (text.Bounds.X + text.Bounds.Width / 2, text.Bounds.Y + text.Bounds.Height / 2));
            Assert.Equal("Note\nhere", text.Text);
            Assert.Equal(("Georgia", 32d, 27d), (text.FontFamily, text.FontSize, text.Rotation));
            Assert.True(text.Bold && text.Italic && text.Underline && text.Strikethrough);
            Assert.Equal(Ink, text.Color);
            history.Record(text.CaptureSnapshot());
        }
        Assert.Equal(EditTool.Text, text.Tool);
        Assert.Empty(text.Points);
        Assert.Equal(0, text.TextBoxStyle.BackgroundColor.A);
        Assert.Equal(new Windows.Foundation.Rect(200, 150, 100, 40), text.Bounds);
        text.RestoreSnapshot(history.Undo());
        Assert.Equal(EditTool.Callout, text.Tool);
        Assert.Equal(CalloutShape.Thought, text.TextShape);
        Assert.Equal(3, text.TextBoxStyle.BorderWidth);
        Assert.Single(text.Points);
        text.RestoreSnapshot(history.Undo());
        Assert.Equal(CalloutShape.Oval, text.TextShape);
        Assert.Equal(0, text.TextBoxStyle.BorderWidth);
        text.RestoreSnapshot(history.Redo());
        Assert.Equal(CalloutShape.Thought, text.TextShape);
        Assert.Equal(TextStyleOverrides.Foreground, text.TextBoxStyle.Overrides);
        text.RestoreSnapshot(history.Redo());
        Assert.Equal(EditTool.Text, text.Tool);
        Assert.Null(text.TextShape);
        Assert.Empty(text.Points);
    }

    [Fact]
    public void ChangingShapeKeepsAimedWorldTipAtRotationAndExplicitFillButUpdatesAutomaticFields()
    {
        var previous = CalloutAppearance.Starter(CalloutShape.Rectangle, PlainColor, 28);
        var ann = new ScreenshotAnnotation { Tool = EditTool.Callout, Bounds = new(150, 120, 200, 65),
            Text = "Here", Rotation = 37, Color = previous.TextColor, PointerWidth = 39,
            TextBoxStyle = (previous.Style with { BackgroundColor = Ink }).AsCustom(TextStyleOverrides.Background) };
        ann.Points.Add(new(390, 285));
        PointD WorldTip() => RotatableAnnotationGeometry.Rotate(new(ann.Points[0].X, ann.Points[0].Y),
            new RectD(ann.Bounds.X, ann.Bounds.Y, ann.Bounds.Width, ann.Bounds.Height).Center, ann.Rotation);
        var aimed = WorldTip();
        Assert.True(Convert(ann, CalloutShape.Thought));
        Assert.Equal(aimed.X, WorldTip().X, 4);
        Assert.Equal(aimed.Y, WorldTip().Y, 4);
        Assert.Equal(39, ann.PointerWidth);
        Assert.Equal(Ink, ann.TextBoxStyle.BackgroundColor);
        var starter = CalloutAppearance.Starter(CalloutShape.Thought, PlainColor, ann.FontSize);
        Assert.Equal(starter.TextColor, ann.Color);
        Assert.Equal(starter.Style.BorderColor, ann.TextBoxStyle.BorderColor);
        Assert.Equal(3, ann.TextBoxStyle.BorderWidth);
    }

    [Fact]
    public void ExplicitThemeSurvivesConversionAndFailureLeavesTheOriginalUntouched()
    {
        var preset = TextBoxStyle.Resolve(TextBoxPreset.Light, Ink, 28);
        var text = new ScreenshotAnnotation { Tool = EditTool.Text, Text = "Large note", Bounds = new(50, 50, 100, 40),
            Color = preset.TextColor, TextBoxStyle = preset.Style with { Overrides = TextStyleOverrides.All } };
        var before = text.CaptureSnapshot();
        Assert.False(Convert(text, CalloutShape.Thought, 10, 10));
        Assert.Equal(before, text.CaptureSnapshot());
        Assert.True(Convert(text, CalloutShape.Thought));
        Assert.Equal(before.TextBoxStyle, text.TextBoxStyle);
        Assert.Equal(before.Color, text.Color);
        Assert.True(Convert(text, null));
        Assert.Equal(before.TextBoxStyle, text.TextBoxStyle);
        Assert.Empty(text.Points);
    }

    [Theory]
    [InlineData(CalloutShape.Rectangle, 0)]
    [InlineData(CalloutShape.Oval, 31)]
    public void RewrappedThoughtBodyMovesClearOfTheSameVisibleTarget(CalloutShape original, double rotation)
    {
        var body = new RectD(120, 95, 120, 20);
        var starter = CalloutAppearance.Starter(original, PlainColor, 14);
        var ann = new ScreenshotAnnotation { Tool = EditTool.Callout, CalloutShape = original, Text = "first\nsecond",
            Bounds = new(body.X, body.Y, body.Width, body.Height), TextBoxStyle = starter.Style, Color = starter.TextColor,
            FontSize = 14, Rotation = rotation };
        ann.Points.Add(new(180, 149));
        var target = RotatableAnnotationGeometry.Rotate(new(180, 149), body.Center, rotation);
        var ink = new CalloutInkInsets(1.5, 0.75, 0);
        Assert.True(CalloutLayout.TryChangeShape(ann, CalloutShape.Thought, 400, 200, PlainColor,
            (_, _) => new(104, ink), _ => throw new InvalidOperationException(), _ => 100));
        var fitted = new RectD(ann.Bounds.X, ann.Bounds.Y, ann.Bounds.Width, ann.Bounds.Height);
        var tip = new PointD(ann.Points[0].X, ann.Points[0].Y);
        var after = RotatableAnnotationGeometry.Rotate(tip, fitted.Center, rotation);
        Assert.Equal(target.X, after.X, 4);
        Assert.Equal(target.Y, after.Y, 4);
        Assert.Equal(ink, ann.CaptureSnapshot().CalloutInk);
        Assert.Equal(4, CalloutGeometry.Contours(fitted, tip, 0, ann.PointerWidth, ann.CalloutShape).Count);
        if (rotation == 0) Assert.True(fitted.Bottom < target.Y);
    }

    [Fact]
    public void ExpandedFitBoundsLetACalloutWithAnOutsideTipBeEditedAndResized()
    {
        var starter = CalloutAppearance.Starter(CalloutShape.Rectangle, PlainColor, 20);
        ScreenshotAnnotation Make()
        {
            var a = new ScreenshotAnnotation { Tool = EditTool.Callout, Bounds = new(200, 150, 160, 50), Text = "Edge",
                TextBoxStyle = starter.Style, Color = starter.TextColor, FontSize = 20 };
            a.Points.Add(new(460, 175)); // Tip 60 px past the right edge of a 400 px wide image.
            return a;
        }
        static CalloutMeasurement? Measure(ScreenshotAnnotation _, double w) => new(50);
        var expanded = new RectD(-400, -300, 1200, 900);

        // Image-only bounds reject the outside tip, so edits and width changes fail and roll back.
        var strict = Make();
        var strictBefore = strict.CaptureSnapshot();
        Assert.False(CalloutLayout.TryResizeWidth(strict, 200, 180, 400, 300, Measure));
        Assert.Equal(strictBefore.Bounds, strict.Bounds);
        Assert.Equal(new System.Numerics.Vector2(460, 175), Assert.Single(strict.Points));
        strict.Text = "Edge edit";
        Assert.False(CalloutLayout.TryFinishEdit(strict, strictBefore, CalloutShape.Rectangle, 400, 300, Measure,
            _ => throw new InvalidOperationException(), _ => 100));

        // Expansion-aware bounds keep the same aimed tip and accept both edits.
        var resized = Make();
        Assert.True(CalloutLayout.TryResizeWidth(resized, 200, 180, 400, 300, Measure, expanded));
        Assert.Equal(180, resized.Bounds.Width);
        Assert.Equal(new System.Numerics.Vector2(460, 175), resized.Points[0]);

        var edited = Make();
        var before = edited.CaptureSnapshot();
        edited.Text = "Edge edit";
        Assert.True(CalloutLayout.TryFinishEdit(edited, before, CalloutShape.Rectangle, 400, 300, Measure,
            _ => throw new InvalidOperationException(), _ => 100, expanded));
        Assert.Equal("Edge edit", edited.Text);
        Assert.Equal(new System.Numerics.Vector2(460, 175), edited.Points[0]);
    }

    [Fact]
    public void RefitDoesNotBuryAnOvalTipUnderACloudPuffOutsideItsEllipse()
    {
        var original = CalloutAppearance.Starter(CalloutShape.Oval, PlainColor, 28);
        var a = new ScreenshotAnnotation { Tool = EditTool.Callout, CalloutShape = CalloutShape.Oval,
            Bounds = new(10, 20, 300, 180), Text = "Aim", TextBoxStyle = original.Style, Color = original.TextColor };
        var old = new RectD(10, 20, 300, 180);
        var tip = new PointD(54, 45);
        a.Points.Add(new(54, 45));
        Assert.True(CalloutGeometry.HasPointer(old, tip, 6, 24, CalloutShape.Oval));
        Assert.True(CalloutGeometry.Contains(old, old.Center, 6, 0, CalloutShape.Thought, tip, 0));
        Assert.True(CalloutLayout.TryChangeShape(a, CalloutShape.Thought, 900, 600, PlainColor, (_, _) => new(180),
            _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException()));
        var placed = new RectD(a.Bounds.X, a.Bounds.Y, a.Bounds.Width, a.Bounds.Height);
        Assert.False(CalloutGeometry.Contains(placed, placed.Center, 6, 0, CalloutShape.Thought, tip, 1.5));
        Assert.Equal(new System.Numerics.Vector2(54, 45), a.Points[0]);
    }

    [Fact]
    public void TargetOnImageEdgeCannotAcceptNewOutlineAndDoesNotGetReaimed()
    {
        var starter = CalloutAppearance.Starter(CalloutShape.Rectangle, PlainColor, 28);
        var ann = new ScreenshotAnnotation { Tool = EditTool.Callout, Bounds = new(80, 60, 120, 60),
            Text = "Target", TextBoxStyle = starter.Style, Color = starter.TextColor };
        ann.Points.Add(new(0, 90)); // Legal for a zero-width rectangle outline, not for a stroked thought dot.
        var before = ann.CaptureSnapshot();
        Assert.False(Convert(ann, CalloutShape.Thought));
        Assert.Equal(before with { Points = default }, ann.CaptureSnapshot() with { Points = default });
        Assert.Equal(before.Points[0], Assert.Single(ann.Points));
    }

    [Theory]
    [InlineData(false, 24, 48)]
    [InlineData(true, 24, 24)]
    [InlineData(true, 0, 0)]
    public void NewPointerScalesUnlessTheUserOwnsItsSize(bool isExplicit, double initial, double expected)
    {
        var text = new ScreenshotAnnotation { Tool = EditTool.Text, Text = "Note", FontSize = 64,
            Bounds = new(200, 150, 100, 40), PointerWidth = initial, HasExplicitCalloutPointerWidth = isExplicit };
        var before = text.CaptureSnapshot();
        Assert.True(Convert(text, CalloutShape.Rectangle));
        Assert.Equal(expected, text.PointerWidth);
        var body = new RectD(text.Bounds.X, text.Bounds.Y, text.Bounds.Width, text.Bounds.Height);
        var tip = text.Points[0];
        if (expected > 0) Assert.Equal(80, tip.Y - body.Bottom);
        else Assert.Equal(body.Center, new PointD(tip.X, tip.Y));
        var placed = text.CaptureSnapshot();
        text.RestoreSnapshot(before);
        Assert.Equal((EditTool.Text, isExplicit, initial), (text.Tool, text.HasExplicitCalloutPointerWidth, text.PointerWidth));
        text.RestoreSnapshot(placed);
        Assert.Equal((isExplicit, expected), (text.HasExplicitCalloutPointerWidth, text.PointerWidth));
    }
}
