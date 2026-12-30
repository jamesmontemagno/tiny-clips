using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using TinyClips.App.Services.ClipsLibrary;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using WinRT.Interop;

namespace TinyClips.App;

/// <summary>Owns native dialogs when Tiny Clips is running with only its tray icon.</summary>
internal sealed class SavedClipDialogs(ICaptureSettings settings, SavedClipNotifications notifications)
{
    private Window? _owner;

    // The tray popup may not exist, and hides on deactivation. Keep a real top-level HWND
    // alive for Windows Share's deferred DataRequested, without opening the Library.
    private Window GetOwner()
    {
        if (_owner is not null) return _owner;
        var owner = new Window { Title = "Tiny Clips", Content = new Grid() };
        WindowCaptureVisibility.Register(owner);
        owner.Closed += (_, _) => _owner = null;
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(
            owner.AppWindow, WindowNative.GetWindowHandle(owner), 540, 440);
        return _owner = owner;
    }

    public void Close() => _owner?.Close();

    public void Share(string path)
    {
        var hwnd = WindowNative.GetWindowHandle(GetOwner());
        if (!ShareService.Share(hwnd, new[] { path }, Path.GetFileName(path)))
            throw new InvalidOperationException(AppText.Get("NoticeWindowsShareFailed"));
    }

    public Task SaveAsAsync(string path)
    {
        var owner = GetOwner();
        var extension = Path.GetExtension(path).ToLowerInvariant();

        async Task<string?> PickAsync()
        {
            // The App SDK picker returns a path, not a newly created or truncated StorageFile.
            var picker = new FileSavePicker(owner.AppWindow.Id)
            {
                SuggestedFolder = Path.GetDirectoryName(path),
                SuggestedFileName = Path.GetFileNameWithoutExtension(path) + " (copy)",
                DefaultFileExtension = extension,
                ShowOverwritePrompt = true,
            };
            picker.FileTypeChoices.Add(AppText.Format("NoticeFileType", extension[1..].ToUpperInvariant()), [extension]);
            return (await picker.PickSaveFileAsync())?.Path;
        }

        async Task<bool?> ConfirmAsync(string folder)
        {
            var confirmed = await CloudFolderWarning.ConfirmAsync(settings.WarnAboutCloudSyncedFolders,
                () => settings.WarnAboutCloudSyncedFolders = false, folder, CloudFolderSaveKind.Export,
                async dialog =>
                {
                    if (_owner != owner) return null;
                    try
                    {
                        owner.Activate();
                        dialog.XamlRoot = owner.Content.XamlRoot;
                        dialog.RequestedTheme = settings.Theme switch
                        {
                            AppTheme.Light => ElementTheme.Light,
                            AppTheme.Dark => ElementTheme.Dark,
                            _ => ElementTheme.Default,
                        };
                        return await dialog.ShowAsync();
                    }
                    finally
                    {
                        if (_owner == owner) owner.AppWindow.Hide();
                    }
                });
            return _owner == owner ? confirmed : null;
        }

        return notifications.SaveCopyAsync(path, PickAsync, ConfirmAsync);
    }
}
