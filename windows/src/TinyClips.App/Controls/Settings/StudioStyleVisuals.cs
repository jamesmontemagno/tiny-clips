using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.App.Settings.Sections;

/// <summary>Colors and brushes the Studio style pages and the flyout draw their swatches with.</summary>
internal static class StudioStyleVisuals
{
    /// <summary>A color of <c>#RRGGBB</c> or <c>#RRGGBBAA</c>, or <paramref name="fallback"/> for anything else.</summary>
    public static Color ParseColor(string? text, Color fallback)
    {
        if (text is not { Length: 7 or 9 } || text[0] != '#')
        {
            return fallback;
        }

        try
        {
            var red = Convert.ToByte(text.Substring(1, 2), 16);
            var green = Convert.ToByte(text.Substring(3, 2), 16);
            var blue = Convert.ToByte(text.Substring(5, 2), 16);
            var alpha = text.Length == 9 ? Convert.ToByte(text.Substring(7, 2), 16) : (byte)255;
            return Color.FromArgb(alpha, red, green, blue);
        }
        catch (FormatException)
        {
            return fallback;
        }
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static Brush BackgroundBrush(StudioStyleBackground background)
    {
        var black = Color.FromArgb(255, 0, 0, 0);
        var primary = ParseColor(background.Primary, black);
        switch (background.Style)
        {
            case StudioBackgroundStyle.None:
                return new SolidColorBrush(black);
            case StudioBackgroundStyle.Gradient:
                var ends = StudioRenderingMath.GradientEndpoints(1, 1, background.GradientDirectionDegrees);
                var brush = new LinearGradientBrush
                {
                    StartPoint = new Point(ends.StartX, ends.StartY),
                    EndPoint = new Point(ends.EndX, ends.EndY),
                };
                brush.GradientStops.Add(new GradientStop { Color = primary, Offset = 0 });
                brush.GradientStops.Add(new GradientStop { Color = ParseColor(background.Secondary, primary), Offset = 1 });
                return brush;
            default:
                return new SolidColorBrush(primary);
        }
    }

    /// <summary>A small picture of a style's background and screen card, for a row of a list.</summary>
    public static Border Swatch(StudioStyle style, string name)
    {
        var card = new Border
        {
            Width = 22,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(Math.Clamp(style.Screen.CornerRadius * 60, 0, 7)),
            Background = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
        };
        var swatch = new Border
        {
            Width = 44,
            Height = 30,
            CornerRadius = new CornerRadius(6),
            Background = BackgroundBrush(style.Canvas.Background),
            Child = card,
        };
        AutomationProperties.SetName(swatch, AppText.Format("SavedStylePreviewName", name));
        return swatch;
    }

    internal static string ShapeName(StudioCameraShape shape) => shape switch
    {
        StudioCameraShape.Circle => AppText.Get("VidPrefCircle.Content"),
        StudioCameraShape.RoundedRectangle => AppText.Get("VidPrefRounded.Content"),
        StudioCameraShape.Squircle => AppText.Get("SavedStyleSquircle"),
        _ => AppText.Get("VidPrefRectangle.Content"),
    };

    internal static string ClickName(StudioClickStyle style) => style switch
    {
        StudioClickStyle.Ripple => AppText.Get("SavedStyleRipple"),
        StudioClickStyle.Pulse => AppText.Get("SavedStylePulse"),
        StudioClickStyle.Target => AppText.Get("SavedStyleTarget"),
        StudioClickStyle.Burst => AppText.Get("SavedStyleBurst"),
        StudioClickStyle.Confetti => AppText.Get("SavedStyleConfetti"),
        _ => AppText.Get("SavedStyleRing"),
    };
}
