using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using TinyClips.Tools.StudioWindowCheck.Host;
using Windows.UI;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

// The Export button of the header is the primary action, so it takes the accent look: its fill and
// its words are those of an accent button in each theme, and they follow the theme when it changes
// while the window is open. A contrast theme is not one this tool can switch to.
internal sealed partial class WindowChecks
{
    private void ExportButtonIsAccent()
    {
        Timeline.Mark("3: the Export button's accent");
        if (OpenReady(NewCameraProject("Export accent"), "the Export button's accent") is not { } editor)
        {
            return;
        }

        var steps = new List<string>();
        var all = true;
        foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light, ElementTheme.Dark })
        {
            var probe = OnUi(() =>
            {
                var content = (FrameworkElement)editor.Window.Content;
                content.RequestedTheme = theme;
                if (Descendant<SplitButton>(content, "StudioExportButton")?.Parent is not Panel panel)
                {
                    return null;
                }

                var element = (Border)XamlReader.Load(
                    "<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='0' Height='0' Background='{ThemeResource AccentFillColorDefaultBrush}' BorderBrush='{ThemeResource TextOnAccentFillColorPrimaryBrush}' />");
                panel.Children.Add(element);
                return element;
            });
            if (probe is null)
            {
                steps.Add($"{theme}: no Export button in a panel");
                all = false;
                continue;
            }

            Thread.Sleep(400);
            var (fill, text, wantedFill, wantedText) = OnUi(() =>
            {
                var content = (FrameworkElement)editor.Window.Content;
                var export = Descendant<SplitButton>(content, "StudioExportButton")!;
                var colors = (Color?[])[(export.Background as SolidColorBrush)?.Color, (export.Foreground as SolidColorBrush)?.Color, (probe.Background as SolidColorBrush)?.Color, (probe.BorderBrush as SolidColorBrush)?.Color];
                ((Panel)probe.Parent).Children.Remove(probe);
                return (colors[0], colors[1], colors[2], colors[3]);
            });
            var right = fill is not null && fill == wantedFill && text is not null && text == wantedText;
            all &= right;
            steps.Add($"{theme}: fill {fill} (accent {wantedFill}), words {text} (on accent {wantedText})");
        }

        _report.Check(
            "the Export button has the fill and the words of an accent button, in the dark theme and in the light one, and again when the theme is changed back while the window is open",
            all,
            string.Join("; ", steps));
        CloseQuietly(editor);
    }
}
