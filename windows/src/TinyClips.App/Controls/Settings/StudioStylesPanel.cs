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
    private readonly Button _reload = new() { Content = AppText.Get("SavedStyleReload") };
    private Guid? _requestedStyle;
    private bool _hasFocusRequest;

    public StudioStylesPanel(Func<nint> windowHandle)
    {
        _windowHandle = windowHandle;
        _view.Configure(
            "Studio",
            AppText.Get("PickerStudio"),
            AppText.Get("SearchStudioDetail"),
            AppText.Get("SearchStudioStyles"),
            AppText.Get("SavedStyleStudioEmpty"));

        AutomationProperties.SetAutomationId(_view.NewStyleButton, "NewStudioStyleButton");
        AutomationProperties.SetName(_view.NewStyleButton, AppText.Get("SavedStyleNewStudio"));
        _view.NewStyleButton.Click += (_, _) => ShowEditor(null, null, null);
        _view.FromScreenshotStyleButton.Visibility = Visibility.Visible;
        AutomationProperties.SetAutomationId(_view.FromScreenshotStyleButton, "NewStudioStyleFromScreenshotButton");
        AutomationProperties.SetName(_view.FromScreenshotStyleButton, AppText.Get("SavedStyleFromName"));
        _view.FromScreenshotStyleButton.Click += (_, _) => _view.ShowHost(new StudioStyleFromScreenshotPicker(
            (style, name) => ShowEditor(null, style, name),
            () => _view.CloseHost()));
        _view.ImportStyleButton.Visibility = Visibility.Visible;
        AutomationProperties.SetAutomationId(_view.ImportStyleButton, "ImportStudioStyleButton");
        AutomationProperties.SetName(_view.ImportStyleButton, AppText.Get("SavedStyleImportName"));
        _view.ImportStyleButton.Click += async (_, _) => await ImportAsync();

        AutomationProperties.SetAutomationId(_reload, "ReloadStudioStyles");
        AutomationProperties.SetName(_reload, AppText.Get("SavedStyleReloadStudio"));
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
        if (_catalog.LoadError is not null)
        {
            _view.Status.IsClosable = false;
            _view.Status.ActionButton = _reload;
            Report(InfoBarSeverity.Error, AppText.Get("SavedStyleAccessFailed"), AppText.Get("SavedStyleInvalidCatalog"));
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
        string.IsNullOrWhiteSpace(saved.Description) ? Describe(saved.Style) : saved.Description,
        isDefault,
        () =>
        {
            var sample = new StudioStyleSample { Width = 94, Height = 54, FrameRadius = 7 };
            sample.Show(saved.Style);
            return sample;
        },
        () => ShowEditor(saved, null, null),
        [
            new(StyleRowCommandKind.Default, isDefault ? AppText.Get("SavedStyleClearDefault") : AppText.Get("SavedStyleMakeDefault"), () =>
                Try(() => _catalog.SetDefault(isDefault ? null : saved.Id), isDefault ? AppText.Get("SavedStyleCleared") : AppText.Format("SavedStyleSet", saved.Name))),
            new(StyleRowCommandKind.Rename, AppText.Get("LibraryRenameAction"), () => ShowRename(saved)),
            new(StyleRowCommandKind.Duplicate, AppText.Get("StudioControlDuplicateText.Text"), () => Try(() => _catalog.Duplicate(saved.Id), AppText.Format("SavedStyleDuplicated", saved.Name))),
            new(StyleRowCommandKind.Export, AppText.Get("SavedStyleExportAction"), () => _ = ExportAsync(saved)),
            new(StyleRowCommandKind.Delete, AppText.Get("SavedStyleDeleteAction"), () => ShowDelete(saved)),
        ]);

    private static string Describe(StudioStyle style)
    {
        var parts = new List<string>
        {
            style.Canvas.Background.Style switch
            {
                StudioBackgroundStyle.Solid => AppText.Get("SavedStyleSolidBackground"),
                StudioBackgroundStyle.Gradient => AppText.Get("SavedStyleGradientBackground"),
                StudioBackgroundStyle.Image => AppText.Get("SavedStyleImageBackground"),
                _ => AppText.Get("SavedStyleNoBackground"),
            },
        };
        if (style.Canvas.Aspect != StudioCanvasAspect.Auto) parts.Add(StudioEditorModel.GetAspectName(style.Canvas.Aspect));
        parts.Add(AppText.Format("SavedStyleCameraShape", StudioStyleVisuals.ShapeName(style.Camera.Shape)));
        var pointer = style.Pointer;
        if (pointer.Size != new StudioStylePointer().Size)
        {
            var size = StudioPointerSizeScale.Format(pointer.Size);
            parts.Add(pointer.ClickBounce ? AppText.Format("SavedStyleBounceSize", size) : AppText.Format("SavedStylePointerSize", size));
        }
        else if (pointer.ClickBounce)
        {
            parts.Add(AppText.Get("SavedStyleBounce"));
        }
        return string.Join(" · ", parts);
    }

    private void ShowEditor(StudioSavedStyle? original, StudioStyle? start, string? name) =>
        _view.ShowHost(new StudioStyleEditor(_catalog, original, start, name, saved =>
        {
            _view.CloseHost();
            if (saved is not null)
            {
                Report(InfoBarSeverity.Success, AppText.Get("SavedStyleStudioSaved"), string.Empty);
            }
        }));

    private void ShowNamePrompt(string title, string accept, string initial, Func<string, string?> commit) =>
        _view.ShowNamePrompt(title, accept, initial, StudioStyleFile.MaxNameLength, commit);

    private void ShowRename(StudioSavedStyle saved) =>
        ShowNamePrompt(AppText.Get("SavedStyleNameBox.Header"), AppText.Get("LibraryRename"), saved.Name, name =>
        {
            if (StudioStyleFile.NameProblem(name) is not null)
            {
                return AppText.Get("SavedStyleStudioName");
            }

            try
            {
                _catalog.Rename(saved.Id, name);
                _view.CloseHost();
                Report(InfoBarSeverity.Success, AppText.Format("LibraryRenamed", name), string.Empty);
                return null;
            }
            catch (StudioStyleCatalogException ex)
            {
                return ErrorMessage(ex, name);
            }
        });

    private void ShowDelete(StudioSavedStyle saved) =>
        _view.ShowConfirmDelete(
            AppText.Format("SavedStyleDeleteQuestion", saved.Name),
            AppText.Get("SavedStyleStudioDeleteHelp"),
            () => Try(() => _catalog.Delete(saved.Id), AppText.Format("SavedStyleDeleted", saved.Name)));

    private async Task ExportAsync(StudioSavedStyle saved)
    {
        try
        {
            var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeChoices.Add(AppText.Get("SavedStyleFileType"), new[] { StudioStyleFile.FileExtension });
            picker.SuggestedFileName = StudioStyleFile.SuggestedFileName(saved.Name);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _windowHandle());
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await FileIO.WriteTextAsync(file, _catalog.Export(saved.Id));
            Report(InfoBarSeverity.Success, AppText.Format("SavedStyleExported", file.Path), string.Empty);
        }
        catch (Exception ex) when (ex is StudioStyleCatalogException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Report(InfoBarSeverity.Error, AppText.Get("SavedStyleExportFailed"), ErrorMessage(ex));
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
                Report(InfoBarSeverity.Error, AppText.Get("SavedStyleImportFailed"), AppText.Get("SavedStyleTooLarge"));
                return;
            }

            text = await FileIO.ReadTextAsync(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Report(InfoBarSeverity.Error, AppText.Get("SavedStyleImportFailed"), ex.Message);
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
            Report(InfoBarSeverity.Success, AppText.Format("SavedStyleImported", saved.Name), string.Empty);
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
                        Report(InfoBarSeverity.Success, AppText.Format("SavedStyleReplaced", replaced.Name), string.Empty);
                    }
                    catch (Exception replaceError) when (replaceError is StudioStyleCatalogException or StudioStyleInvalidException)
                    {
                        Report(InfoBarSeverity.Error, AppText.Get("SavedStyleReplaceFailed"), ErrorMessage(replaceError));
                    }
                    return;
                }

                if (choice != ContentDialogResult.Secondary)
                    return;
            }

            var suggested = StudioStyleDraft.SuggestName(conflictingName, _catalog.Styles.Select(style => style.Name));
            Report(InfoBarSeverity.Warning, AppText.Format("SavedStyleNameExists", conflictingName), AppText.Get("SavedStyleKeepBothHelp"));
            ShowNamePrompt(AppText.Get("SavedStyleImportedName"), AppText.Get("SavedStyleKeepBoth"), suggested, newName =>
                StudioStyleFile.NameProblem(newName) is not null
                    ? AppText.Get("SavedStyleStudioName")
                    : ImportAs(text, newName));
        }
        catch (Exception ex) when (ex is StudioStyleCatalogException or StudioStyleInvalidException)
        {
            Report(InfoBarSeverity.Error, AppText.Get("SavedStyleImportFailed"), ErrorMessage(ex));
        }
    }

    private async Task<ContentDialogResult> ShowImportConflictAsync(string existingName)
    {
        var dialog = new ContentDialog
        {
            Title = AppText.Format("SavedStyleReplaceQuestion", existingName),
            Content = AppText.Get("SavedStyleConflictHelp"),
            PrimaryButtonText = AppText.Get("StudioReplace.Content"),
            SecondaryButtonText = AppText.Get("SavedStyleKeepBoth"),
            CloseButtonText = AppText.Get("GeneralCancel"),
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
            Report(InfoBarSeverity.Success, AppText.Format("SavedStyleImported", saved.Name), string.Empty);
            return null;
        }
        catch (Exception ex) when (ex is StudioStyleCatalogException or StudioStyleInvalidException)
        {
            return ErrorMessage(ex, name);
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
            Report(InfoBarSeverity.Error, AppText.Get("SavedStyleActionFailed"), ErrorMessage(ex));
        }
    }

    internal static string ErrorMessage(Exception error, string? name = null) => error switch
    {
        StudioStyleCatalogException { Error: StudioStyleCatalogError.NameInUse } =>
            name is null ? AppText.Get("SavedStyleDuplicate") : AppText.Format("SavedStyleNameExists", name),
        StudioStyleCatalogException { Error: StudioStyleCatalogError.NotFound or StudioStyleCatalogError.Changed } =>
            AppText.Get("SavedStyleChanged"),
        StudioStyleCatalogException { Error: StudioStyleCatalogError.Unwritable } => AppText.Get("SavedStyleUnwritable"),
        StudioStyleCatalogException { Error: StudioStyleCatalogError.Invalid } invalid =>
            invalid.Message.StartsWith("The description", StringComparison.Ordinal) ? AppText.Get("SavedStyleDescriptionLimit") : AppText.Get("SavedStyleStudioName"),
        StudioStyleCatalogException => AppText.Get("SavedStyleInvalidCatalog"),
        StudioStyleInvalidException { IsNewerVersion: true } => AppText.Get("SavedStyleNewer"),
        StudioStyleInvalidException { Field: "name" } => AppText.Get("SavedStyleStudioName"),
        StudioStyleInvalidException { Field: "description" } => AppText.Get("SavedStyleDescriptionLimit"),
        StudioStyleInvalidException { Field: "" } invalid =>
            invalid.Message == "The style file is larger than 1 MB." ? AppText.Get("SavedStyleTooLarge") : AppText.Get("SavedStyleInvalidFile"),
        StudioStyleInvalidException invalid => AppText.Format("SavedStyleInvalidField", invalid.Field),
        _ => error.Message,
    };

    private void Report(InfoBarSeverity severity, string title, string message) => _view.Report(severity, title, message);
}
