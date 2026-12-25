using System.Globalization;

namespace TinyClips.Core.Studio;

/// <summary>
/// The values the Studio style editor lets a person choose, and the rules that bring a draft inside
/// them (docs/studio-style-format.md, "Values use the clamps"). The padding, screen and camera ranges
/// are the ones the project editor clamps to, so a saved style never holds a value the editor would
/// change on apply.
/// </summary>
public static class StudioStyleDraft
{
    public const double PaddingMaximum = 0.4;
    public const double GradientDirectionMaximum = 360;
    public const double ScreenCornerRadiusMaximum = 0.2;
    public const double CameraCornerRadiusMaximum = 0.5;
    public const double CameraBorderWidthMaximum = 0.02;

    public const double ClickSizeMinimum = 10;
    public const double ClickSizeMaximum = 200;
    public const double ClickStrokeMinimum = 1;
    public const double ClickStrokeMaximum = 12;
    public const double ClickOpacityMinimum = 0.1;
    public const double ClickDurationMinimum = 0.1;
    public const double ClickDurationMaximum = 2;

    /// <summary>A new style: the built-in Studio look, never what an open project looks like.</summary>
    public static StudioStyle New() => new();

    /// <summary>
    /// The style with every value inside its range (a value that is not a finite number takes the built-in
    /// one) and every color in uppercase <c>#RRGGBB</c> form. A color that is not one keeps the built-in
    /// color. An image background becomes solid, or a gradient when it has a second color, and mark
    /// defaults are cleaned the way a project does. Run it wherever a style is read, imported, saved or applied.
    /// </summary>
    public static StudioStyle Normalize(StudioStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        var defaults = new StudioStyle();
        var background = style.Canvas.Background;
        var primary = Color(background.Primary, defaults.Canvas.Background.Primary);
        var secondary = background.Secondary is null
            ? null
            : Color(background.Secondary, defaults.Canvas.Background.Secondary ?? primary);
        return style with
        {
            Canvas = style.Canvas with
            {
                Padding = Clamp(style.Canvas.Padding, 0, PaddingMaximum, defaults.Canvas.Padding),
                Background = background with
                {
                    // An image is a file of one project; a style holds colors only.
                    Style = background.Style == StudioBackgroundStyle.Image
                        ? secondary is null ? StudioBackgroundStyle.Solid : StudioBackgroundStyle.Gradient
                        : background.Style,
                    Primary = primary,
                    Secondary = secondary,
                    GradientDirectionDegrees = Clamp(background.GradientDirectionDegrees, 0, GradientDirectionMaximum, defaults.Canvas.Background.GradientDirectionDegrees),
                },
                MarkDefaults = StudioMarkDefaults.Normalize(style.Canvas.MarkDefaults),
            },
            Screen = style.Screen with
            {
                CornerRadius = Clamp(style.Screen.CornerRadius, 0, ScreenCornerRadiusMaximum, defaults.Screen.CornerRadius),
                Shadow = Clamp(style.Screen.Shadow, 0, 1, defaults.Screen.Shadow),
            },
            Camera = style.Camera with
            {
                CornerRadius = Clamp(style.Camera.CornerRadius, 0, CameraCornerRadiusMaximum, defaults.Camera.CornerRadius),
                BorderWidth = Clamp(style.Camera.BorderWidth, 0, CameraBorderWidthMaximum, defaults.Camera.BorderWidth),
                BorderColor = Color(style.Camera.BorderColor, defaults.Camera.BorderColor),
                Shadow = Clamp(style.Camera.Shadow, 0, 1, defaults.Camera.Shadow),
            },
            Clicks = style.Clicks with
            {
                Color = Color(style.Clicks.Color, defaults.Clicks.Color),
                Size = Clamp(style.Clicks.Size, ClickSizeMinimum, ClickSizeMaximum, defaults.Clicks.Size),
                StrokeWidth = Clamp(style.Clicks.StrokeWidth, ClickStrokeMinimum, ClickStrokeMaximum, defaults.Clicks.StrokeWidth),
                Opacity = Clamp(style.Clicks.Opacity, ClickOpacityMinimum, 1, defaults.Clicks.Opacity),
                Duration = Clamp(style.Clicks.Duration, ClickDurationMinimum, ClickDurationMaximum, defaults.Clicks.Duration),
            },
            Pointer = style.Pointer with
            {
                Size = Clamp(style.Pointer.Size, StudioPointer.SmallestSize, StudioPointer.LargestSize, defaults.Pointer.Size),
                Smoothing = Clamp(style.Pointer.Smoothing, 0, 1, defaults.Pointer.Smoothing),
                IdleDelay = Clamp(style.Pointer.IdleDelay, StudioPointer.LeastIdleDelay, StudioPointer.MostIdleDelay, defaults.Pointer.IdleDelay),
                ClickBounceAmount = Clamp(
                    style.Pointer.ClickBounceAmount,
                    StudioCursorOverlay.MinimumClickBounceAmount,
                    StudioCursorOverlay.MaximumClickBounceAmount,
                    defaults.Pointer.ClickBounceAmount),
            },
        };
    }

    /// <summary>
    /// A name for a style that is free among <paramref name="taken"/> (compared ignoring case): the
    /// suggestion itself, then "X 2", "X 3" and on. A blank suggestion becomes "New style".
    /// </summary>
    public static string SuggestName(string? suggestion, IEnumerable<string> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        var stem = string.IsNullOrWhiteSpace(suggestion) ? "New style" : suggestion.Trim();
        if (stem.Length > StudioStyleFile.MaxNameLength - 6)
        {
            stem = stem[..(StudioStyleFile.MaxNameLength - 6)].TrimEnd();
        }

        var name = stem;
        for (var n = 2; used.Contains(name); n++)
        {
            name = string.Create(CultureInfo.InvariantCulture, $"{stem} {n}");
        }

        return name;
    }

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private static string Color(string? value, string fallback) => StudioStyleColor.Normalize(value) ?? fallback;
}
