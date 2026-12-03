using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Services;

namespace TinyClips.App;

/// <summary>
/// Asks before a folder kept in sync by OneDrive, Dropbox, Google Drive, or another cloud
/// service is used for saving, because the sync client can lock files while they are written.
/// </summary>
internal static class CloudFolderWarning
{
    /// <summary>
    /// True when <paramref name="folder"/> may be used: the warning is off, the folder is not
    /// synced, or the user chose to use it anyway. False when the user wants another folder.
    /// Null when the warning could not be shown, for example because the window closed while
    /// the folder was being checked.
    /// </summary>
    /// <param name="isEnabled">Whether the warning is on.</param>
    /// <param name="turnOff">Turns the warning off, when "Don't warn me again" is checked.</param>
    /// <param name="show">
    /// Shows the dialog in the asking window; returns null, without throwing, when it cannot.
    /// </param>
    public static async Task<bool?> ConfirmAsync(
        bool isEnabled,
        Action turnOff,
        string? folder,
        CloudFolderSaveKind kind,
        Func<ContentDialog, Task<ContentDialogResult?>> show)
    {
        if (!isEnabled || string.IsNullOrWhiteSpace(folder)) return true;

        var provider = await Task.Run(() => CloudSyncFolderDetector.Default.Detect(folder));
        if (provider is not { } found) return true;

        var dontWarn = new CheckBox { Content = CloudSyncFolderText.DontWarnAgain };
        AutomationProperties.SetAutomationId(dontWarn, "CloudFolderWarningDontWarnCheckBox");

        var content = new StackPanel { Spacing = 12, MaxWidth = 420 };
        content.Children.Add(new TextBlock
        {
            Text = CloudSyncFolderText.GetMessage(found, kind),
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(new TextBlock
        {
            Text = folder,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        });
        content.Children.Add(dontWarn);

        var dialog = new ContentDialog
        {
            Title = CloudSyncFolderText.GetTitle(found),
            Content = content,
            PrimaryButtonText = CloudSyncFolderText.GetProceedButton(kind),
            CloseButtonText = CloudSyncFolderText.ChooseAnotherFolder,
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "CloudFolderWarningDialog");

        if (await show(dialog) is not { } answer) return null;
        if (dontWarn.IsChecked == true) turnOff();
        return answer == ContentDialogResult.Primary;
    }
}
