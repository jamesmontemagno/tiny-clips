using TinyClips.Core.Editing;
using Windows.UI;

namespace TinyClips.Core.Tests;

public sealed class CalloutAppearanceTests
{
    private static readonly Color Key = Color.FromArgb(70, 57, 197, 144);
    private static readonly Color OpaqueKey = Color.FromArgb(255, 57, 197, 144);
    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);

    [Theory]
    [InlineData(TextBoxPreset.Solid)]
    [InlineData(TextBoxPreset.Outline)]
    [InlineData(TextBoxPreset.Dark)]
    [InlineData(TextBoxPreset.Light)]
    public void ChipsUseOpaqueKeyAndTakeMetricsFromFontSizeWhenApplied(TextBoxPreset preset)
    {
        const double size = 64;
        var (style, text) = TextBoxStyle.Resolve(preset, Key, size);
        var expected = preset switch
        {
            TextBoxPreset.Solid => (OpaqueKey, White, 0d, TextBoxStyle.Ink),
            TextBoxPreset.Outline => (White, OpaqueKey, 3d, TextBoxStyle.Ink),
            TextBoxPreset.Dark => (TextBoxStyle.Ink, White, 0d, White),
            _ => (White, Color.FromArgb(255, 138, 143, 152), 1d, TextBoxStyle.Ink),
        };
        Assert.Equal(expected, (style.BackgroundColor, style.BorderColor, style.BorderWidth, text));
        Assert.Equal((26d, 19d), (style.Padding, style.CornerRadius));
        Assert.Equal(preset, CalloutAppearance.MatchingChip(null, style, text, Key, size));
        Assert.Equal(preset, CalloutAppearance.MatchingChip(CalloutShape.Rectangle, style, text, Key, size));
        Assert.Equal(TextBoxPreset.Custom, CalloutAppearance.MatchingChip(null, style with { Padding = 9 }, text, Key, size));
        var pinned = style with { Overrides = TextStyleOverrides.All };
        Assert.Equal(pinned, pinned.AtFontSize(28));
        Assert.Equal(preset, CalloutAppearance.MatchingChip(CalloutShape.Thought, pinned, text, Key, 28));
        Assert.Equal(TextBoxPreset.Custom, CalloutAppearance.MatchingChip(CalloutShape.Thought,
            (pinned with { Padding = 9 }).AsCustom(TextStyleOverrides.Padding), text, Key, 28));
    }

    [Fact]
    public void AutomaticStarterFollowsShapeWhereasPickingTheSameChipPinsIt()
    {
        var plain = CalloutAppearance.Starter(null, Key, 28);
        Assert.Equal((TextBoxStyle.Plain, OpaqueKey), plain);
        var solid = CalloutAppearance.Starter(CalloutShape.Oval, Key, 28);
        Assert.Equal(CalloutAppearance.Starter(CalloutShape.Rectangle, Key, 28), solid);
        var thought = CalloutAppearance.ForShape(CalloutShape.Thought, solid.Style, solid.TextColor, Key, 28);
        Assert.Equal(TextBoxStyle.Resolve(TextBoxPreset.Outline, Key, 28), thought);
        var pinned = solid.Style with { Overrides = TextStyleOverrides.All };
        Assert.Equal((pinned, solid.TextColor), CalloutAppearance.ForShape(CalloutShape.Thought, pinned, solid.TextColor, Key, 28));
        Assert.Equal(TextBoxPreset.Custom, CalloutAppearance.MatchingChip(CalloutShape.Rectangle, plain.Style, plain.TextColor, Key, 28));
        var dark = TextBoxStyle.Resolve(TextBoxPreset.Dark, TextBoxStyle.Ink, 28);
        Assert.Equal(TextBoxPreset.Dark, CalloutAppearance.MatchingChip(CalloutShape.Rectangle, dark.Style, dark.TextColor, TextBoxStyle.Ink, 28));
    }

    [Fact]
    public void UnadjustedSolidStarterKeepsReadableTextWhenItsSizeChangesButAChosenLookDoesNot()
    {
        var gray = Color.FromArgb(255, 148, 148, 148);
        var large = CalloutAppearance.Starter(CalloutShape.Rectangle, gray, 28);
        var small = CalloutAppearance.Starter(CalloutShape.Rectangle, gray, 16);
        Assert.Equal((White, TextBoxStyle.Ink), (large.TextColor, small.TextColor));
        Assert.Equal(TextBoxStyle.Ink, large.Style.TextColorAtFontSize(large.TextColor, 16));
        Assert.Equal(White, small.Style.TextColorAtFontSize(small.TextColor, 24));

        var pinned = large.Style with { Overrides = TextStyleOverrides.All };
        Assert.Equal(White, pinned.TextColorAtFontSize(White, 16));
        Assert.Equal(TextBoxPreset.Solid, CalloutAppearance.MatchingChip(CalloutShape.Rectangle, pinned, White, gray, 16));
        Assert.Equal(White, large.Style.WithExplicitForeground().TextColorAtFontSize(White, 16));
        var outline = CalloutAppearance.Starter(CalloutShape.Thought, gray, 28);
        Assert.Equal(TextBoxStyle.Ink, outline.Style.TextColorAtFontSize(outline.TextColor, 16));
    }

    [Theory]
    [InlineData(12, 8, 6, 24, 40)]
    [InlineData(28, 11, 8, 24, 40)]
    [InlineData(35, 14, 11, 26.25, 43.75)]
    [InlineData(64, 26, 19, 48, 80)]
    [InlineData(400, 48, 100, 120, 160)]
    public void EditorStartersScaleWithinTheirLimitsAndPlainTextStaysPlain(double size, double padding,
        double radius, double pointer, double length)
    {
        var box = CalloutAppearance.Starter(CalloutShape.Thought, Key, size).Style;
        Assert.Equal((padding, radius, pointer, length), (box.Padding, box.CornerRadius,
            CalloutAppearance.InitialPointerWidth(size), CalloutAppearance.InitialTailLength(size)));
        Assert.Equal(TextBoxStyle.Plain, TextBoxStyle.Plain.AtFontSize(size));
        var custom = (box with { BackgroundColor = Key }).AsCustom(TextStyleOverrides.Background);
        Assert.Equal(custom, custom.AtFontSize(size * 2));
        var changed = CalloutAppearance.ForShape(CalloutShape.Oval, custom, White, Key, size * 2, CalloutShape.Thought);
        Assert.Equal((padding, radius, Key), (changed.Style.Padding, changed.Style.CornerRadius, changed.Style.BackgroundColor));
    }
}
