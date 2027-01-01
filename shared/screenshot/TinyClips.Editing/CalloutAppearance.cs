#if WINDOWS
using Windows.UI;
#endif

namespace TinyClips.Core.Editing;

// None in the inspector means EditTool.Text, not a fourth kind of callout.
public enum CalloutShape { Rectangle, Oval, Thought }

[Flags]
public enum TextStyleOverrides
{
    None = 0, Foreground = 1, Background = 2, Border = 4, BorderWidth = 8, Padding = 16, Radius = 32,
    All = Foreground | Background | Border | BorderWidth | Padding | Radius,
}

public static class CalloutAppearance
{
    public static Color AgentKey => Color.FromArgb(255, 229, 52, 46);

    public static double InitialPointerWidth(double fontSize) => Math.Clamp(.75 * fontSize, 24, 120);
    public static double InitialTailLength(double fontSize) => Math.Clamp(1.25 * fontSize, 40, 160);

    public static bool ShowsRadius(CalloutShape? shape, TextBoxStyle style) =>
        shape == CalloutShape.Rectangle || (shape is null && (style.BackgroundColor.A > 0 || style.BorderWidth > 0));

    public static (TextBoxStyle Style, Color TextColor) Starter(CalloutShape? shape, Color key, double fontSize) =>
        TextBoxStyle.Resolve(shape switch
        {
            null => TextBoxPreset.Plain,
            CalloutShape.Thought => TextBoxPreset.Outline,
            _ => TextBoxPreset.Solid,
        }, key, fontSize);

    public static TextBoxPreset MatchingChip(CalloutShape? shape, TextBoxStyle current, Color text, Color key, double fontSize)
    {
        bool Matches(TextBoxPreset preset)
        {
            var candidate = TextBoxStyle.Resolve(preset, key, fontSize);
            var style = candidate.Style;
            var sameText = candidate.TextColor == text;
            // A chosen chip keeps the metrics and text color from the size at which it was
            // applied. A manual metric edit sets Preset to Custom, so cannot take this shortcut.
            if (current.Overrides == TextStyleOverrides.All && current.Preset == preset)
            {
                style = style with { Padding = current.Padding, CornerRadius = current.CornerRadius };
                var otherSize = fontSize >= TextBoxStyle.LargeTextSize ? 0 : TextBoxStyle.LargeTextSize;
                sameText |= TextBoxStyle.Resolve(preset, key, otherSize).TextColor == text;
            }
            return sameText && current with { Preset = preset, Overrides = 0 } == style;
        }
        var first = shape.HasValue ? TextBoxPreset.Solid : TextBoxPreset.Plain;
        // Dark and Solid have the same appearance when K is ink. Keep the actual choice.
        if (current.Preset >= first && current.Preset < TextBoxPreset.Custom && Matches(current.Preset)) return current.Preset;
        for (var preset = first; preset < TextBoxPreset.Custom; preset++)
            if (Matches(preset)) return preset;
        return TextBoxPreset.Custom;
    }

    /// <summary>Change only the automatic parts. Choosing a theme pins the whole theme;
    /// changing one swatch pins only that swatch, even when it matches a starter color.</summary>
    public static (TextBoxStyle Style, Color TextColor) ForShape(
        CalloutShape? shape, TextBoxStyle current, Color currentText, Color key, double fontSize, CalloutShape? from = null)
    {
        var (style, text) = Starter(shape, key, fontSize);
        var edits = current.Overrides;
        if (edits == TextStyleOverrides.All) return (current, currentText);
        var keepMetrics = edits != TextStyleOverrides.None && from.HasValue && shape.HasValue;
        bool Has(TextStyleOverrides field) => (edits & field) != 0;
        return (style with
        {
            Preset = edits == TextStyleOverrides.None || (shape is null && edits == TextStyleOverrides.Foreground)
                ? style.Preset : TextBoxPreset.Custom,
            BackgroundColor = Has(TextStyleOverrides.Background) ? current.BackgroundColor : style.BackgroundColor,
            BorderColor = Has(TextStyleOverrides.Border) ? current.BorderColor : style.BorderColor,
            BorderWidth = Has(TextStyleOverrides.BorderWidth) ? current.BorderWidth : style.BorderWidth,
            Padding = keepMetrics || Has(TextStyleOverrides.Padding) ? current.Padding : style.Padding,
            CornerRadius = keepMetrics || Has(TextStyleOverrides.Radius) ? current.CornerRadius : style.CornerRadius,
            Overrides = edits,
        }, Has(TextStyleOverrides.Foreground) ? currentText : text);
    }
}
