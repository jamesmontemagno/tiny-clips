using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.Controls.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Views.Studio;

// The project as a whole: the Project menu, and what Open project, Save project and Delete
// project ask before anything is done. The view model says that one of them was asked for,
// from the menu, the inspector or a key; the questions and the system's pickers are here.
public sealed partial class StudioWindow
{
    // Where the keyboard focus was when Save project was asked for, to put it back there.
    private Control? _saveAskedFrom;

    // The flyout on Export while it is open, and what is waiting for its answer.
    private Flyout? _exportOptionsFlyout;
    private TaskCompletionSource<bool>? _exportOptionsAnswer;

    // Opening

    /// <summary>
    /// The menu is brought up to date as it opens: what cannot be done just now is greyed, and
    /// Open recent lists what was read last. The projects are read again for the next time,
    /// and the list changes under the open menu when that finds another one.
    /// </summary>
    private void OnProjectMenuOpening(object? sender, object e) => PrepareProjectMenu();

    /// <summary>Brings the Project menu up to date, as its opening does.</summary>
    internal void PrepareProjectMenu()
    {
        SaveProjectItem.IsEnabled = ViewModel.CanSaveProject;
        SaveProjectAsItem.IsEnabled = ViewModel.CanSaveProject;
        ToolTipService.SetToolTip(SaveProjectItem, ViewModel.ProjectFolderHelp);
        ToolTipService.SetToolTip(SaveProjectAsItem, ViewModel.ProjectFolderHelp);
        AutomationProperties.SetHelpText(SaveProjectItem, ViewModel.ProjectFolderHelp);
        AutomationProperties.SetHelpText(SaveProjectAsItem, ViewModel.ProjectFolderHelp);
        DeleteProjectItem.IsEnabled = ViewModel.CanDeleteProject;

        // A planned project has its plan already.
        var createPlanVisibility = ViewModel.IsPlanned ? Visibility.Collapsed : Visibility.Visible;
        CreatePlanSeparator.Visibility = createPlanVisibility;
        CreatePlanItem.Visibility = createPlanVisibility;
        CreatePlanItem.IsEnabled = ViewModel.CanCreatePlan;
        FillOpenRecent();
        _ = ViewModel.RefreshRecentProjectsAsync();
    }

    private void FillOpenRecent()
    {
        OpenRecentItem.Items.Clear();
        var recent = ViewModel.RecentProjects;
        if (recent.Count == 0)
        {
            OpenRecentItem.Items.Add(new MenuFlyoutItem { Text = AppText.Get("StudioNoProjects"), IsEnabled = false });
            return;
        }

        foreach (var project in recent)
        {
            var item = new MenuFlyoutItem { Text = project.Title, Tag = project.Id };
            AutomationProperties.SetAutomationId(item, $"StudioOpenRecentProject_{project.Id}");
            item.Click += OnOpenRecentProjectClick;
            OpenRecentItem.Items.Add(item);
        }
    }

    private void OnOpenRecentProjectClick(object sender, RoutedEventArgs e)
    {
        if (!_isClosed && sender is FrameworkElement { Tag: string projectId })
        {
            OpenRecentProject(projectId);
        }
    }

    /// <summary>Opens another project of the store in its own editor, or brings that editor to the front.</summary>
    internal void OpenRecentProject(string projectId)
    {
        try
        {
            _projects.Open(projectId);
        }
        catch (Exception ex)
        {
            ViewModel.ShowError(AppText.Format("ProjectUIOpenError", ex.Message));
        }
    }

    private async void OnOpenProjectRequested(object? sender, EventArgs e)
    {
        if (_isClosed || _isPromptOpen)
        {
            return;
        }

        try
        {
            if (await _projects.ChooseProjectFileAsync(this) is { Length: > 0 } path)
            {
                await OpenProjectFileAsync(path);
            }
        }
        catch (Exception ex)
        {
            Say(AppText.Format("ProjectUIChooseError", ex.Message));
        }
    }

    private async void OnBackgroundImageRequested(object? sender, EventArgs e)
    {
        if (_isClosed || _isPromptOpen)
        {
            return;
        }

        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
                ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail,
            };
            foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".webp" })
            {
                picker.FileTypeFilter.Add(extension);
            }

            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file is not null && !_isClosed)
            {
                await ViewModel.ImportBackgroundImageAsync(file.Path);
            }
        }
        catch (Exception ex)
        {
            Say(AppText.Format("ProjectUIChooseBackgroundError", ex.Message));
        }
    }

    /// <summary>
    /// Opens a saved project from its <c>.tinyclips</c> file in an editor of its own. This
    /// editor stays as it is. Why a project could not be opened is said in this window's
    /// message bar, or by the app when this window has closed by then. Never fails.
    /// </summary>
    internal async Task OpenProjectFileAsync(string path)
    {
        var result = await _projects.OpenProjectFileAsync(path);
        if (result.Failure is { } failure)
        {
            Say(failure);
        }
    }

    private void Say(string message)
    {
        if (_isClosed)
        {
            _projects.Tell(message);
        }
        else
        {
            ViewModel.ShowError(message);
        }
    }

    // Saving

    private async void OnSaveProjectRequested(object? sender, EventArgs e)
        => await SaveProjectAsync(saveAs: false);

    private async void OnSaveProjectAsRequested(object? sender, EventArgs e)
        => await SaveProjectAsync(saveAs: true);

    private async Task SaveProjectAsync(bool saveAs)
    {
        if (_isClosed || _isPromptOpen)
        {
            return;
        }

        _saveAskedFrom = RootGrid.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
        try
        {
            if (!saveAs && ViewModel.SavedProjectFile is { } projectFile)
            {
                await ViewModel.SaveLinkedProjectAsync(projectFile);
            }
            else if (await AskWhereToSaveAsync() is { } target && !_isClosed)
            {
                await ViewModel.SaveProjectAsync(target);
            }
        }
        catch (Exception ex)
        {
            Say(AppText.Format("ProjectUISaveError", ex.Message));
        }
    }

    /// <summary>
    /// Asks for a name and a place until the project can be saved there, or the user gives
    /// up. A saved project that is in the way, and holds nothing else, is asked about; said
    /// no to, the name is asked for again. Null when nothing is to be saved.
    /// </summary>
    private async Task<StudioSaveTarget?> AskWhereToSaveAsync()
    {
        var name = ViewModel.SuggestedProjectFolderName;
        var place = ViewModel.ProjectSaveFolder;
        while (!_isClosed && ViewModel.CanSaveProject)
        {
            var dialog = new StudioSaveProjectDialog(name, place, ViewModel.CheckSaveTarget, () => _projects.ChooseSaveFolderAsync(this));
            var answer = await ShowPromptAsync(dialog);
            if (answer != ContentDialogResult.Primary || dialog.Target is not { } target)
            {
                return null;
            }

            name = dialog.FolderName;
            place = dialog.Place;
            if (_isClosed)
            {
                return null;
            }

            switch (await ConfirmCloudFolderAsync(Path.GetDirectoryName(target.Folder), CloudFolderSaveKind.Project))
            {
                case null: return null;
                case false: continue;
            }

            if (!target.Replaces || await AskWhetherToReplaceAsync(target))
            {
                return target;
            }
        }

        return null;
    }

    private async Task<bool> ConfirmFinishedCaptionUpgradeAsync(StudioFinishedCaptionDraft draft)
    {
        if (_isClosed || _isPromptOpen) return false;
        var message = AppText.Get("ProjectUICaptionUpgrade");
        if (draft.RequiresConversion) message += "\n\n" + AppText.Get("ProjectUIConvertRecording");
        if (draft.RequiresCopy) message += " " + AppText.Get("ProjectUICopyOriginal");
        var dialog = new ContentDialog
        {
            Title = draft.RequiresCopy ? AppText.Get("ProjectUIConvertCopy") : AppText.Get("ProjectUIUpgrade"),
            Content = message,
            PrimaryButtonText = draft.RequiresCopy ? AppText.Get("ProjectUICopyApply") :
                draft.RequiresConversion ? AppText.Get("ProjectUIConvertApply") : AppText.Get("ProjectUIUpgradeApply"),
            CloseButtonText = AppText.Get("GeneralCancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "StudioConfirmFinishedCaptionUpgrade");
        return await ShowPromptAsync(dialog) == ContentDialogResult.Primary && !_isClosed;
    }

    private async Task<bool> ConfirmHighlightUpgradeAsync(StudioHighlightUpgrade upgrade)
    {
        if (_isClosed || _isPromptOpen) return false;
        var message = AppText.Get("ProjectUIHighlightUpgrade");
        if (upgrade.ConvertsRecording) message += "\n\n" + AppText.Get("ProjectUIConvertRecording");
        if (upgrade.CopiesRecording) message += " " + AppText.Get("ProjectUICopyOriginal");
        var dialog = new ContentDialog
        {
            Title = upgrade.CopiesRecording ? AppText.Get("ProjectUIConvertCopy") : AppText.Get("ProjectUIUpgrade"),
            Content = message,
            PrimaryButtonText = upgrade.CopiesRecording ? AppText.Get("ProjectUICopyAddButton") :
                upgrade.ConvertsRecording ? AppText.Get("ProjectUIConvertAdd") : AppText.Get("ProjectUIUpgradeAddButton"),
            CloseButtonText = AppText.Get("GeneralCancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "StudioConfirmHighlightUpgrade");
        return await ShowPromptAsync(dialog) == ContentDialogResult.Primary && !_isClosed;
    }

    private async Task<string?> ChooseCaptionFileAsync()
    {
        if (_isClosed || _isPromptOpen) return null;
        _isPromptOpen = true;
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as Control;
        try
        {
            return await _projects.ChooseCaptionFileAsync(this);
        }
        finally
        {
            _isPromptOpen = false;
            if (!_isClosed && _isActive) focused?.Focus(FocusState.Programmatic);
        }
    }

    private async Task<string?> ChooseCaptionExportFileAsync(string folder, string filename, StudioCaptionFormat format)
    {
        while (true)
        {
            var path = await PickCaptionExportFileOnceAsync(folder, filename, format);
            if (path is null || _isClosed)
            {
                return path;
            }

            switch (await ConfirmCloudFolderAsync(Path.GetDirectoryName(path), CloudFolderSaveKind.Export))
            {
                case true: return path;
                case null: return null;
            }
        }
    }

    /// <summary>
    /// Warns when <paramref name="folder"/> is synced by OneDrive, Dropbox, Google Drive, or
    /// another cloud service. True when it may be used; false when another is to be chosen; null
    /// when Studio closed before it could ask. The prompt guard is held while the folder is
    /// checked off the UI thread, so no other question or close can slip in under the warning.
    /// </summary>
    private async Task<bool?> ConfirmCloudFolderAsync(string? folder, CloudFolderSaveKind kind)
    {
        if (_isClosed || _isPromptOpen) return null;
        _isPromptOpen = true;
        try
        {
            var confirmed = await CloudFolderWarning.ConfirmAsync(
                _settings.WarnAboutCloudSyncedFolders,
                () => _settings.WarnAboutCloudSyncedFolders = false,
                folder,
                kind,
                ShowCloudFolderWarningAsync);
            return _isClosed ? null : confirmed;
        }
        finally
        {
            OnPromptClosed();
        }
    }

    private async Task<ContentDialogResult?> ShowCloudFolderWarningAsync(ContentDialog dialog)
    {
        if (_isClosed) return null;
        try
        {
            dialog.XamlRoot = RootGrid.XamlRoot;
            dialog.RequestedTheme = RootGrid.RequestedTheme;
            return await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"The cloud folder warning could not be shown: {ex}");
            return null;
        }
    }

    private async Task<string?> PickCaptionExportFileOnceAsync(string folder, string filename, StudioCaptionFormat format)
    {
        if (_isClosed || _isPromptOpen) return null;
        _isPromptOpen = true;
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as Control;
        try
        {
            return await _projects.ChooseCaptionExportFileAsync(this, folder, filename, format);
        }
        finally
        {
            _isPromptOpen = false;
            if (!_isClosed && _isActive) focused?.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>
    /// Shows the resolution and quality in a flyout on Export, whatever asked for the export: the
    /// button or Ctrl+E. It counts as a question while it is
    /// open, so no key of the editor acts under it. The answer is given once the flyout has gone.
    /// </summary>
    private async Task<bool> ChooseExportOptionsAsync(StudioExportOptionsModel options, bool omitCaptions)
    {
        if (!_projects.AsksForExportOptions && !omitCaptions)
        {
            return true;
        }

        if (_isClosed || _isPromptOpen)
        {
            return false;
        }

        var answer = new TaskCompletionSource<bool>();
        var confirmed = false;
        var panel = new StudioExportOptionsPanel(options, ViewModel.FinishedCaptionsStale, omitCaptions)
        {
            RequestedTheme = RootGrid.RequestedTheme,
        };
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        panel.Answered += (_, goesOn) =>
        {
            confirmed = goesOn;
            flyout.Hide();
        };
        flyout.Opened += (_, _) => panel.FocusConfirm();
        flyout.Closed += (_, _) => answer.TrySetResult(confirmed);

        _isPromptOpen = true;
        _exportOptionsFlyout = flyout;
        _exportOptionsAnswer = answer;
        try
        {
            flyout.ShowAt(ExportButton);
            return await answer.Task;
        }
        finally
        {
            _exportOptionsFlyout = null;
            _exportOptionsAnswer = null;
            OnPromptClosed();
        }
    }

    private async Task<string?> ChooseExportFileAsync(string folder, string filename)
    {
        while (true)
        {
            var path = await PickExportFileOnceAsync(folder, filename);
            if (path is null || _isClosed)
            {
                return path;
            }

            switch (await ConfirmCloudFolderAsync(Path.GetDirectoryName(path), CloudFolderSaveKind.Export))
            {
                case true: return path;
                case null: return null;
            }
        }
    }

    /// <summary>
    /// Shows the audio format and quality in a flyout on Export. Unlike the video options it is
    /// always asked, because the format decides the file. It counts as a question while it is open.
    /// </summary>
    private async Task<bool> ChooseAudioExportOptionsAsync(StudioAudioExportOptionsModel options)
    {
        if (_isClosed || _isPromptOpen)
        {
            return false;
        }

        var answer = new TaskCompletionSource<bool>();
        var confirmed = false;
        var panel = new StudioAudioExportOptionsPanel(options)
        {
            RequestedTheme = RootGrid.RequestedTheme,
        };
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        panel.Answered += (_, goesOn) =>
        {
            confirmed = goesOn;
            flyout.Hide();
        };
        flyout.Opened += (_, _) => panel.FocusConfirm();
        flyout.Closed += (_, _) => answer.TrySetResult(confirmed);

        _isPromptOpen = true;
        _exportOptionsFlyout = flyout;
        _exportOptionsAnswer = answer;
        try
        {
            flyout.ShowAt(ExportButton);
            return await answer.Task;
        }
        finally
        {
            _exportOptionsFlyout = null;
            _exportOptionsAnswer = null;
            OnPromptClosed();
        }
    }

    private async Task<string?> ChooseAudioExportFileAsync(string folder, string filename, StudioAudioExportFormat format)
    {
        while (true)
        {
            var path = await PickAudioExportFileOnceAsync(folder, filename, format);
            if (path is null || _isClosed)
            {
                return path;
            }

            switch (await ConfirmCloudFolderAsync(Path.GetDirectoryName(path), CloudFolderSaveKind.Export))
            {
                case true: return path;
                case null: return null;
            }
        }
    }

    private async Task<string?> PickAudioExportFileOnceAsync(string folder, string filename, StudioAudioExportFormat format)
    {
        if (_isClosed || _isPromptOpen) return null;
        _isPromptOpen = true;
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as Control;
        try
        {
            return await _projects.ChooseAudioExportFileAsync(this, folder, filename, format);
        }
        finally
        {
            _isPromptOpen = false;
            if (!_isClosed && _isActive) focused?.Focus(FocusState.Programmatic);
        }
    }

    private async Task<string?> PickExportFileOnceAsync(string folder, string filename)
    {
        if (_isClosed || _isPromptOpen) return null;
        _isPromptOpen = true;
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as Control;
        try
        {
            return await _projects.ChooseExportFileAsync(this, folder, filename);
        }
        finally
        {
            _isPromptOpen = false;
            if (!_isClosed && _isActive) focused?.Focus(FocusState.Programmatic);
        }
    }

    private async Task<bool> AskWhetherToReplaceAsync(StudioSaveTarget target)
    {
        var folder = Path.TrimEndingDirectorySeparator(target.Folder);
        var name = Path.GetFileName(folder);
        var dialog = new ContentDialog
        {
            Title = AppText.Format("ProjectUIReplaceTitle", name),
            Content = AppText.Format("ProjectUIReplaceWarning", name, Path.GetDirectoryName(folder) ?? folder),
            PrimaryButtonText = AppText.Get("StudioReplace.Content"),
            CloseButtonText = AppText.Get("GeneralCancel"),
            DefaultButton = ContentDialogButton.Close,
        };

        return await ShowPromptAsync(dialog) == ContentDialogResult.Primary && !_isClosed;
    }

    private void OnProjectSaved(object? sender, StudioProjectSavedEventArgs e)
    {
        // Saved on the way out, the folder is not shown: the window is about to close.
        if (!_isClosed && !_isSavingToClose && e.IsFirstSave && _settings.StudioRevealAfterFirstSave)
        {
            _projects.Reveal(e.ProjectFilePath);
        }
    }

    private async Task AskAboutRunningProjectSaveAsync()
    {
        var dialog = new ContentDialog
        {
            Title = AppText.Get("ProjectUISaveRunning"),
            Content = AppText.Get("ProjectUICloseSave"),
            PrimaryButtonText = AppText.Get("ProjectUIStopCloseButton"),
            CloseButtonText = AppText.Get("ProjectUIKeepSaving"),
            DefaultButton = ContentDialogButton.Close,
        };

        if (await ShowPromptAsync(dialog) == ContentDialogResult.Primary && !_isClosed)
        {
            // Closing the session stops the save.
            CloseWithoutAsking();
        }
    }

    // Deleting

    /// <summary>
    /// Delete project asks first, with the project's name, and says what is not deleted. On
    /// yes the window closes, which stops an export that runs and deletes the project in the
    /// store, as choosing Delete does when a draft is closed.
    /// </summary>
    private async void OnDeleteProjectRequested(object? sender, EventArgs e)
    {
        if (_isClosed || _isPromptOpen || FocusOpenGifEditor())
        {
            return;
        }

        try
        {
            // Hold off other prompts while the takes are read.
            _isPromptOpen = true;
            string message;
            try
            {
                message = await ViewModel.GetDeleteProjectMessageAsync();
            }
            finally
            {
                _isPromptOpen = false;
            }

            if (_isClosed || !ViewModel.CanDeleteProject)
            {
                return;
            }

            var dialog = new ContentDialog
            {
                Title = ViewModel.DeleteProjectTitle,
                Content = message,
                PrimaryButtonText = AppText.Get("MenuRemoveProject"),
                CloseButtonText = AppText.Get("GeneralCancel"),
                DefaultButton = ContentDialogButton.Close,
            };

            if (await ShowPromptAsync(dialog) == ContentDialogResult.Primary && !_isClosed && ViewModel.CanDeleteProject)
            {
                _deleteOnClose = true;
                CloseWithoutAsking();
            }
        }
        catch (Exception ex)
        {
            Say(AppText.Format("ProjectUIDeleteError", ex.Message));
        }
    }
}
