using System;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.Core.Editing;
using Windows.System;
using Windows.UI.Core;

namespace TinyClips.App;

/// <summary>
/// Shared Esc-to-close pieces for the screenshot editor, Studio and the trimmers: recognizing a
/// plain Esc press and asking the user to confirm the close.
/// </summary>
internal static class EditorEscapeConfirmation
{
    /// <summary>
    /// True for Esc on its own. Ctrl+Esc, Alt+Esc and Shift+Esc belong to the system or mean
    /// something else, so they never close an editor.
    /// </summary>
    public static bool IsUnmodifiedEscape(KeyRoutedEventArgs e) =>
        e.Key == VirtualKey.Escape &&
        !IsDown(VirtualKey.Control) &&
        !IsDown(VirtualKey.Shift) &&
        !IsDown(VirtualKey.Menu);

    public static async Task<bool> ConfirmAsync(
        FrameworkElement owner, EditorEscapePrompt prompt, EditorEscapeSurface surface)
    {
        var discard = EditorEscape.IsDestructive(prompt);
        var dialog = new ContentDialog
        {
            Title = surface switch
            {
                EditorEscapeSurface.ScreenshotEditor => discard ? AppText.Get("EditorDiscardTitle") : AppText.Get("EditorCloseTitle"),
                EditorEscapeSurface.VideoTrimmer or EditorEscapeSurface.GifTrimmer =>
                    discard ? AppText.Get("TrimDiscardChangesTitle") : AppText.Get("TrimCloseTitle"),
                EditorEscapeSurface.Studio => AppText.Get("ProjectUIConfirmClose"),
                _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, null),
            },
            Content = surface switch
            {
                EditorEscapeSurface.ScreenshotEditor => discard ? AppText.Get("EditorDiscardAnnotations") : AppText.Get("EditorCloseSaved"),
                EditorEscapeSurface.VideoTrimmer => discard ? AppText.Get("TrimDiscardRecordingChanges") : AppText.Get("TrimCloseRecording"),
                EditorEscapeSurface.GifTrimmer => discard ? AppText.Get("TrimDiscardGifChanges") : AppText.Get("TrimCloseGif"),
                EditorEscapeSurface.Studio => AppText.Get("ProjectUICloseDescription"),
                _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, null),
            },
            PrimaryButtonText = surface switch
            {
                EditorEscapeSurface.ScreenshotEditor => discard ? AppText.Get("EditorDiscard") : AppText.Get("EditorCloseButton"),
                EditorEscapeSurface.VideoTrimmer or EditorEscapeSurface.GifTrimmer =>
                    discard ? AppText.Get("TrimDiscardChanges") : AppText.Get("TrimCloseTrimmer"),
                EditorEscapeSurface.Studio => AppText.Get("ProjectUICloseStudio"),
                _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, null),
            },
            CloseButtonText = surface switch
            {
                EditorEscapeSurface.ScreenshotEditor => AppText.Get("EditorCancel"),
                EditorEscapeSurface.VideoTrimmer or EditorEscapeSurface.GifTrimmer => AppText.Get("TrimCancel"),
                EditorEscapeSurface.Studio => AppText.Get("GeneralCancel"),
                _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, null),
            },
            // Losing work takes a deliberate choice; a close that loses nothing is one Enter away.
            DefaultButton = discard
                ? ContentDialogButton.Close
                : ContentDialogButton.Primary,
            XamlRoot = owner.XamlRoot,
            RequestedTheme = owner.RequestedTheme,
        };
        AutomationProperties.SetAutomationId(dialog, "EditorCloseConfirmationDialog");
        dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"];

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
