using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Models;

namespace TinyClips.App.Settings.Sections;

public sealed partial class FilesAndSavingSettingsSection : UserControl, ISettingsSectionLifecycle
{
    private bool _closed;

    public SettingsViewModel ViewModel { get; }

    /// <summary>
    /// Raised when the user clicks Browse. The folder picker must be owned by the shell window
    /// (it needs an HWND via <c>WinRT.Interop.WindowNative</c>), so this section only requests it
    /// rather than showing a picker itself.
    /// </summary>
    public event Action<CaptureType>? BrowseSaveDirectoryRequested;

    public FilesAndSavingSettingsSection(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        var realizationScope = viewModel.BeginSectionRealization(SettingsSectionKind.FilesAndSaving);
        InitializeComponent();
        SectionLifecycle.HookFirstLoad(this, viewModel, realizationScope);
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        try
        {
            await ViewModel.EnsureTemporaryFilesInitializedAsync();
        }
        catch (InvalidOperationException)
        {
            // The UI thread stopped taking work (the window or app is closing) while the scan ran.
            // An async void handler must not let that escape and crash the app.
        }
    }

    public void NotifyWindowClosed()
    {
        _closed = true;
        Loaded -= OnLoaded;
    }

    private void OnBrowseScreenshotSaveDirectory(object sender, RoutedEventArgs e) =>
        BrowseSaveDirectoryRequested?.Invoke(CaptureType.Screenshot);

    private void OnBrowseVideoSaveDirectory(object sender, RoutedEventArgs e) =>
        BrowseSaveDirectoryRequested?.Invoke(CaptureType.Video);

    private void OnBrowseGifSaveDirectory(object sender, RoutedEventArgs e) =>
        BrowseSaveDirectoryRequested?.Invoke(CaptureType.Gif);

    /// <summary>
    /// Asks the window to show a folder picker for Save project, which needs the window's handle.
    /// </summary>
    public event EventHandler? ChooseStudioProjectFolderRequested;

    private void OnChooseStudioProjectFolder(object sender, RoutedEventArgs e) =>
        ChooseStudioProjectFolderRequested?.Invoke(this, EventArgs.Empty);

    private void OnUseDefaultStudioProjectFolder(object sender, RoutedEventArgs e) =>
        ViewModel.UseDefaultStudioProjectFolder();

    private void OnOpenTempFolder(object sender, RoutedEventArgs e) => ViewModel.OpenTempFolder();

    /// <summary>
    /// Shows one of this section's dialogs, and returns what was chosen. Returns null when it
    /// could not be shown: the section is no longer on a window, or another dialog is open in
    /// it. See <see cref="SettingsDialog"/> for why that has to be answered and not thrown.
    /// </summary>
    private Task<ContentDialogResult?> TryShowAsync(ContentDialog dialog) =>
        _closed ? Task.FromResult<ContentDialogResult?>(null) : SettingsDialog.TryShowAsync(dialog, XamlRoot);

    private async void OnPurgeTempFiles(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            await PurgeTempFilesAsync();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            if (await TryShowAsync(new ContentDialog
                {
                    Title = AppText.Get("ExtraPrefPurgeError"),
                    Content = AppText.Get("ExtraPrefPurgeRetry"),
                    CloseButtonText = AppText.Get("ExtraPrefOK"),
                }) is null && !_closed)
            {
                App.ShowMessageNotification(AppText.Get("ExtraPrefPurgeFailed"));
            }
        }
        finally
        {
            if (!_closed)
            {
                button.IsEnabled = true;
            }
        }
    }

    private async Task PurgeTempFilesAsync()
    {
        await ViewModel.EnsureTemporaryFilesInitializedAsync();
        if (_closed)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = AppText.Get("ExtraPrefPurgeTitle"),
            Content = ViewModel.IsTempFolderSummaryAvailable
                ? AppText.Format("ExtraPrefPurgeSummary", ViewModel.TempFolderSummary)
                : AppText.Get("ExtraPrefPurgeDetail"),
            PrimaryButtonText = AppText.Get("ExtraPrefPurge"),
            CloseButtonText = AppText.Get("GeneralCancel"),
            DefaultButton = ContentDialogButton.Close,
        };

        // Not shown, or not answered with Purge: nothing is deleted.
        if (await TryShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        var result = await ViewModel.PurgeTempFilesAsync();
        if (result.SkippedFileCount > 0)
        {
            var kept = AppText.Format("ExtraPrefPurged", result.RemovedFileCount, result.SkippedFileCount);
            var skippedDialog = new ContentDialog
            {
                Title = AppText.Get("ExtraPrefInUse"),
                Content = kept,
                CloseButtonText = AppText.Get("ExtraPrefOK"),
            };
            if (await TryShowAsync(skippedDialog) is null)
            {
                App.ShowMessageNotification($"{skippedDialog.Title}\n{kept}");
            }
        }
    }
}
