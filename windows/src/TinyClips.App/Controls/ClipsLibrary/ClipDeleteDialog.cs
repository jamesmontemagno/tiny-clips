using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Services.ClipsLibrary;

namespace TinyClips.App.Controls.ClipsLibrary;

/// <summary>
/// Asks before clips go to the Recycle Bin, with a "Don't ask again" box that turns Confirm delete
/// off (<see cref="ClipDeleteConfirmation"/>). Shared by the Clips Library and Recent captures.
/// </summary>
internal static class ClipDeleteDialog
{
    public const string PrimaryButtonText = "Move to Recycle Bin";

    public static async Task<ClipDeleteAnswer> ShowAsync(
        XamlRoot xamlRoot, string title, string message, string automationId, ElementTheme theme = ElementTheme.Default)
    {
        var hint = new TextBlock
        {
            Text = "Clips will go straight to the Recycle Bin. You can turn confirmations back on in Settings \u203A Clips Library.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Margin = new Thickness(28, 2, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(hint, automationId + "DontAskAgainHint");
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Polite);

        var dontAskAgain = new CheckBox { Content = "Don't ask again", Margin = new Thickness(0, 12, 0, 0) };
        AutomationProperties.SetAutomationId(dontAskAgain, automationId + "DontAskAgain");
        AutomationProperties.SetHelpText(
            dontAskAgain,
            "Stops asking before clips are moved to the Recycle Bin. Turn it back on in Settings, Clips Library, Confirm delete.");
        dontAskAgain.Checked += (_, _) =>
        {
            hint.Visibility = Visibility.Visible;
            FrameworkElementAutomationPeer.FromElement(hint)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        };
        dontAskAgain.Unchecked += (_, _) => hint.Visibility = Visibility.Collapsed;

        var dialog = new ContentDialog
        {
            Title = title,
            Content = new StackPanel
            {
                MaxWidth = 420,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    dontAskAgain,
                    hint,
                },
            },
            PrimaryButtonText = PrimaryButtonText,
            PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot,
            RequestedTheme = theme,
        };
        AutomationProperties.SetAutomationId(dialog, automationId);

        var confirmed = await dialog.ShowAsync() == ContentDialogResult.Primary;
        return new ClipDeleteAnswer(confirmed, dontAskAgain.IsChecked == true);
    }
}
