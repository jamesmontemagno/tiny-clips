using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Studio;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace TinyClips.App.Settings.Sections;

/// <summary>
/// The saved Studio styles on the Styles page, in the same list as the screenshot styles: a row per
/// style with a preview and a Default badge, the header buttons, and one inline panel at a time for the
/// editor, a rename, a delete confirmation, an import that needs another name, or the screenshot style picker.
/// </summary>
public sealed partial class StudioStylesPanel : UserControl
{
    private readonly StudioStyleCatalog _catalog = App.Services.GetRequiredService<StudioStyleCatalog>();
    private readonly Func<nint> _windowHandle;
    private readonly StyleListView _view = new();
    private readonly Button _reload = new() { Content = "Reload styles" };
    private Guid? _requestedStyle;
    private bool _hasFocusRequest;

    public StudioStylesPanel(Func<nint> windowHandle)
    {
        _windowHandle = windowHandle;
        _view.Configure(
            "Studio",
            "Studio",
            "A Studio style is the look of a project: background, frame, screen card, camera, new marks, click highlights, pointer and captions.",
            "Studio styles",
            "No saved Studio styles yet. Create one here, or save the look of a project from Studio.");

        AutomationProperties.SetAutomationId(_view.NewStyleButton, "NewStudioStyleButton");
        AutomationProperties.SetName(_view.NewStyleButton, "New Studio style");
        _view.NewStyleButton.Click += (_, _) => ShowEditor(null, null, null);
        _view.FromScreenshotStyleButton.Visibility = Visibility.Visible;
        AutomationProperties.SetAutomationId(_view.FromScreenshotStyleButton, "NewStudioStyleFromScreenshotButton");
        AutomationProperties.SetName(_view.FromScreenshotStyleButton, "New Studio style from a screenshot style");
        _view.FromScreenshotStyleButton.Click += (_, _) => _view.ShowHost(new StudioStyleFromScreenshotPicker(
            (style, name) => ShowEditor(null, style, name),
            () => _view.CloseHost()));
        _view.ImportStyleButton.Visibility = Visibility.Visible;
        AutomationProperties.SetAutomationId(_view.ImportStyleButton, "ImportStudioStyleButton");
        AutomationProperties.SetName(_view.ImportStyleButton, "Import a Studio style file");
        _view.ImportStyleButton.Click += async (_, _) => await ImportAsync();

        AutomationProperties.SetAutomationId(_reload, "ReloadStudioStyles");
        AutomationProperties.SetName(_reload, "Reload saved Studio styles");
        _reload.Click += (_, _) => ReloadStyles();
        AutomationProperties.SetAutomationId(_view.Status, "StudioStylesStatus");
        _view.Status.IsClosable = true;
        Content = _view;

        Loaded += (_, _) =>
        {
            _catalog.Changed += OnCatalogChanged;
            Refresh();
            QueueFocus();
        };
        Unloaded += (_, _) => _catalog.Changed -= OnCatalogChanged;
    }

    public void NotifyWindowClosed()
    {
        _catalog.Changed -= OnCatalogChanged;
        _hasFocusRequest = false;
        _view.CloseHost(restoreFocus: false);
    }

    /// <summary>Scrolls to the Studio styles and puts the focus on <paramref name="styleId"/>'s Edit button, or on New style.</summary>
    internal void RequestStylesFocus(Guid? styleId)
    {
        _requestedStyle = styleId;
        _hasFocusRequest = true;
        QueueFocus();
    }

    private void QueueFocus()
    {
        if (!_hasFocusRequest || !IsLoaded)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_hasFocusRequest || !IsLoaded)
            {
                return;
            }

            _hasFocusRequest = false;
            if (_view.FocusRow(_requestedStyle?.ToString("D"), StyleFocusPart.Edit))
            {
                return;
            }

            var target = _view.NewStyleButton;
            if (target.IsEnabled)
            {
                target.Focus(FocusState.Keyboard);
                target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
            }
        });
    }

    private void OnCatalogChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(Refresh);

    private void Refresh()
    {
        if (_catalog.LoadError is { } error)
        {
            _view.Status.IsClosable = false;
            _view.Status.ActionButton = _reload;
            Report(InfoBarSeverity.Error, "Saved styles couldn't be read", error);
            _view.SetUnavailable(true);
            _view.SetRows([]);
            return;
        }

        _view.Status.ActionButton = null;
        _view.SetUnavailable(false);
        var defaultId = _catalog.DefaultStyle?.Id;
        _view.SetRows(_catalog.Styles.Select(saved => BuildRow(saved, saved.Id == defaultId)).ToList());
    }

    private void ReloadStyles()
    {
        _catalog.Reload();
        if (_catalog.LoadError is null)
        {
            _view.Status.IsOpen = false;
            _view.Status.IsClosable = true;
        }
        Refresh();
    }

    private StyleRowModel BuildRow(StudioSavedStyle saved, bool isDefault) => new(
        saved.IdText,
        saved.Name,
        string.IsNullOrWhiteSpace(saved.Description) ? StudioStyleSummary.Describe(saved.Style) : saved.Description,
        isDefault,
        () =>
        {
            var sample = new StudioStyleSample { Width = 94, Height = 54, FrameRadius = 7 };
            sample.Show(saved.Style);
            return sample;
        },
        () => ShowEditor(saved, null, null),
        [
            new(StyleRowCommandKind.Default, isDefault ? "Clear default" : "Make default", () =>
                Try(() => _catalog.SetDefault(isDefault ? null : saved.Id), isDefault ? "Default cleared" : $"“{saved.Name}” is the default for new projects")),
            new(StyleRowCommandKind.Rename, "Rename…", () => ShowRename(saved)),
            new(StyleRowCommandKind.Duplicate, "Duplicate", () => Try(() => _catalog.Duplicate(saved.Id), $"Duplicated “{saved.Name}”")),
            new(StyleRowCommandKind.Export, "Export…", () => _ = ExportAsync(saved)),
            new(StyleRowCommandKind.Delete, "Delete…", () => ShowDelete(saved)),
        ]);

    private void ShowEditor(StudioSavedStyle? original, StudioStyle? start, string? name) =>
        _view.ShowHost(new StudioStyleEditor(_catalog, original, start, name, saved =>
        {
            _view.CloseHost();
            if (saved is not null)
            {
                Report(InfoBarSeverity.Success, "Style saved", "Your Studio style is saved.");
            }
        }));

    private void ShowNamePrompt(string title, string accept, string initial, Func<string, string?> commit) =>
        _view.ShowNamePrompt(title, accept, initial, StudioStyleFile.MaxNameLength, commit);

    private void ShowRename(StudioSavedStyle saved) =>
        ShowNamePrompt("Style name", "Rename", saved.Name, name =>
        {
            if (StudioStyleFile.NameProblem(name) is { } problem)
            {
                return problem;
            }

            try
            {
                _catalog.Rename(saved.Id, name);
                _view.CloseHost();
                Report(InfoBarSeverity.Success, "Style renamed", $"Renamed to “{name}”.");
                return null;
            }
            catch (StudioStyleCatalogException ex)
            {
                return ex.Error == StudioStyleCatalogError.NameInUse ? $"A style named “{name}” already exists." : ex.Message;
            }
        });

    private void ShowDelete(StudioSavedStyle saved) =>
        _view.ShowConfirmDelete(
            $"Delete “{saved.Name}”?",
            "Projects that already use it keep their look.",
            () => Try(() => _catalog.Delete(saved.Id), $"Deleted “{saved.Name}”"));

    private async Task ExportAsync(StudioSavedStyle saved)
    {
        try
        {
            var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeChoices.Add("Tiny Clips Studio style", new[] { StudioStyleFile.FileExtension });
            picker.SuggestedFileName = StudioStyleFile.SuggestedFileName(saved.Name);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _windowHandle());
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await FileIO.WriteTextAsync(file, _catalog.Export(saved.Id));
            Report(InfoBarSeverity.Success, "Style exported", $"Saved to {file.Path}.");
        }
        catch (Exception ex) when (ex is StudioStyleCatalogException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Report(InfoBarSeverity.Error, "Style couldn't be exported", ex.Message);
        }
    }

    private async Task ImportAsync()
    {
        string text;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _windowHandle());
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size > StudioStyleFile.MaxFileBytes)
            {
                Report(InfoBarSeverity.Error, "Style couldn't be imported", "The file is too large to be a Studio style.");
                return;
            }

            text = await FileIO.ReadTextAsync(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Report(InfoBarSeverity.Error, "Style couldn't be imported", ex.Message);
            return;
        }

        await TryImportAsync(text, null);
    }

    private async Task TryImportAsync(string text, string? name)
    {
        try
        {
            var saved = _catalog.Import(text, name);
            _view.CloseHost();
            Report(InfoBarSeverity.Success, "Style imported", $"Imported “{saved.Name}”.");
        }
        catch (StudioStyleCatalogException ex) when (ex.Error == StudioStyleCatalogError.NameInUse)
        {
            var imported = StudioStyleFile.Read(text);
            var conflictingName = name ?? imported.Name;
            var existing = _catalog.FindByName(conflictingName);
            if (existing is not null)
            {
                var choice = await ShowImportConflictAsync(existing.Name);
                if (choice == ContentDialogResult.Primary)
                {
                    try
                    {
                        var replaced = _catalog.Edit(existing.Id, imported.Name, imported.Description, imported.Style);
                        _view.CloseHost();
                        Report(InfoBarSeverity.Success, "Style replaced", $"Replaced “{replaced.Name}”.");
                    }
                    catch (Exception replaceError) when (replaceError is StudioStyleCatalogException or StudioStyleInvalidException)
                    {
                        Report(InfoBarSeverity.Error, "Style couldn't be replaced", replaceError.Message);
                    }
                    return;
                }

                if (choice != ContentDialogResult.Secondary)
                    return;
            }

            var suggested = StudioStyleDraft.SuggestName(conflictingName, _catalog.Styles.Select(style => style.Name));
            Report(InfoBarSeverity.Warning, "That name is already used", "Choose another name to keep both styles.");
            ShowNamePrompt("Name for the imported style", "Keep both", suggested, newName =>
                StudioStyleFile.NameProblem(newName) is { } problem
                    ? problem
                    : ImportAs(text, newName));
        }
        catch (Exception ex) when (ex is StudioStyleCatalogException or StudioStyleInvalidException)
        {
            Report(InfoBarSeverity.Error, "Style couldn't be imported", ex.Message);
        }
    }

    private async Task<ContentDialogResult> ShowImportConflictAsync(string existingName)
    {
        var dialog = new ContentDialog
        {
            Title = $"Replace “{existingName}”?",
            Content = "Replace keeps the saved style ID. Keep both leaves the original intact and lets you rename the imported style.",
            PrimaryButtonText = "Replace",
            SecondaryButtonText = "Keep both",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _view.XamlRoot,
        };
        return await dialog.ShowAsync();
    }

    private string? ImportAs(string text, string name)
    {
        try
        {
            var saved = _catalog.Import(text, name);
            _view.CloseHost();
            Report(InfoBarSeverity.Success, "Style imported", $"Imported “{saved.Name}”.");
            return null;
        }
        catch (StudioStyleCatalogException ex) when (ex.Error == StudioStyleCatalogError.NameInUse)
        {
            return $"A style named “{name}” already exists.";
        }
        catch (Exception ex) when (ex is StudioStyleCatalogException or StudioStyleInvalidException)
        {
            return ex.Message;
        }
    }

    private void Try(Action action, string success)
    {
        try
        {
            action();
            Report(InfoBarSeverity.Success, success, string.Empty);
        }
        catch (StudioStyleCatalogException ex)
        {
            Report(InfoBarSeverity.Error, "That didn't work", ex.Message);
        }
    }

    private void Report(InfoBarSeverity severity, string title, string message) => _view.Report(severity, title, message);
}
