using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.Core.Studio;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace TinyClips.App.Settings.Sections;

/// <summary>
/// The saved Studio styles on the Styles page: a row per style with a swatch and a Default badge, the
/// header actions, and one inline panel at a time for the editor, a rename, a delete confirmation, an
/// import that needs another name, or the screenshot style picker.
/// </summary>
public sealed partial class StudioStylesPanel : UserControl
{
    private readonly StudioStyleCatalog _catalog = App.Services.GetRequiredService<StudioStyleCatalog>();
    private readonly Func<nint> _windowHandle;
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly Border _host = new();
    private readonly InfoBar _status = new() { IsClosable = true };
    private readonly Button _new = new() { Content = "New style" };
    private readonly Button _fromScreenshot = new() { Content = "New from screenshot style…" };
    private readonly Button _import = new() { Content = "Import…" };
    private Button? _lastRowAction;

    public StudioStylesPanel(Func<nint> windowHandle)
    {
        _windowHandle = windowHandle;
        AutomationProperties.SetAutomationId(_new, "NewStudioStyleButton");
        AutomationProperties.SetName(_new, "New Studio style");
        _new.Click += (_, _) => ShowEditor(null, null, null);
        AutomationProperties.SetAutomationId(_fromScreenshot, "NewStudioStyleFromScreenshotButton");
        AutomationProperties.SetName(_fromScreenshot, "New Studio style from a screenshot style");
        _fromScreenshot.Click += (_, _) => ShowHost(new StudioStyleFromScreenshotPicker(
            (style, name) => ShowEditor(null, style, name),
            CloseHost));
        AutomationProperties.SetAutomationId(_import, "ImportStudioStyleButton");
        AutomationProperties.SetName(_import, "Import a Studio style file");
        _import.Click += async (_, _) => await ImportAsync();

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(_new);
        header.Children.Add(_fromScreenshot);
        header.Children.Add(_import);

        AutomationProperties.SetAutomationId(_status, "StudioStylesStatus");
        _status.IsOpen = false;

        AutomationProperties.SetAutomationId(_rows, "StudioStyleList");
        AutomationProperties.SetName(_rows, "Studio styles");

        var root = new StackPanel { Spacing = 12 };
        root.Children.Add(header);
        root.Children.Add(_status);
        root.Children.Add(_host);
        root.Children.Add(_rows);
        Content = root;

        Loaded += (_, _) =>
        {
            _catalog.Changed += OnCatalogChanged;
            Refresh();
        };
        Unloaded += (_, _) => _catalog.Changed -= OnCatalogChanged;
    }

    public void NotifyWindowClosed()
    {
        _catalog.Changed -= OnCatalogChanged;
        CloseHost();
    }

    private void OnCatalogChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(Refresh);

    private void Refresh()
    {
        _rows.Children.Clear();
        if (_catalog.LoadError is { } error)
        {
            Report(InfoBarSeverity.Error, "Saved styles couldn't be read", error);
        }

        var styles = _catalog.Styles;
        if (styles.Length == 0)
        {
            _rows.Children.Add(new TextBlock
            {
                Text = "No saved Studio styles yet. Create one here, or save the look of a project from Studio.",
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var defaultId = _catalog.DefaultStyle?.Id;
        foreach (var saved in styles)
        {
            _rows.Children.Add(BuildRow(saved, saved.Id == defaultId));
        }
    }

    private UIElement BuildRow(StudioSavedStyle saved, bool isDefault)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(8, 6, 8, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var swatch = StudioStyleVisuals.Swatch(saved.Style, $"{saved.Name} preview");
        grid.Children.Add(swatch);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = saved.Name, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        if (isDefault)
        {
            var badge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
                Child = new TextBlock
                {
                    Text = "Default",
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"],
                },
            };
            AutomationProperties.SetName(badge, "Default style");
            title.Children.Add(badge);
        }

        text.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(saved.Description))
        {
            text.Children.Add(new TextBlock
            {
                Text = saved.Description,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
        }

        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var edit = RowButton("Edit", $"Edit {saved.Name}", "Edit" + saved.IdText);
        edit.Click += (_, _) => { _lastRowAction = edit; ShowEditor(saved, null, null); };
        var makeDefault = RowButton(isDefault ? "Clear default" : "Make default", (isDefault ? "Clear default style " : "Make default style ") + saved.Name, "Default" + saved.IdText);
        makeDefault.Click += (_, _) => Try(() => _catalog.SetDefault(isDefault ? null : saved.Id), isDefault ? "Default cleared" : $"“{saved.Name}” is the default for new projects");

        var more = RowButton("More", $"More actions for {saved.Name}", "More" + saved.IdText);
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("Rename…", () => ShowRename(saved)));
        menu.Items.Add(MenuItem("Duplicate", () => Try(() => _catalog.Duplicate(saved.Id), $"Duplicated “{saved.Name}”")));
        menu.Items.Add(MenuItem("Export…", async () => await ExportAsync(saved)));
        menu.Items.Add(MenuItem("Delete…", () => ShowDelete(saved)));
        more.Flyout = menu;

        actions.Children.Add(edit);
        actions.Children.Add(makeDefault);
        actions.Children.Add(more);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);
        return grid;
    }

    private static Button RowButton(string label, string name, string id)
    {
        var button = new Button { Content = label };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, "StudioStyle" + id);
        return button;
    }

    private static MenuFlyoutItem MenuItem(string label, Action click)
    {
        var item = new MenuFlyoutItem { Text = label };
        AutomationProperties.SetName(item, label.TrimEnd('…'));
        item.Click += (_, _) => click();
        return item;
    }

    private static MenuFlyoutItem MenuItem(string label, Func<Task> click)
    {
        var item = new MenuFlyoutItem { Text = label };
        AutomationProperties.SetName(item, label.TrimEnd('…'));
        item.Click += async (_, _) => await click();
        return item;
    }

    private void ShowHost(UIElement content)
    {
        _host.Child = content;
        _new.IsEnabled = _fromScreenshot.IsEnabled = _import.IsEnabled = false;
    }

    private void CloseHost()
    {
        _host.Child = null;
        _new.IsEnabled = _fromScreenshot.IsEnabled = _import.IsEnabled = true;
        _lastRowAction?.Focus(FocusState.Programmatic);
        _lastRowAction = null;
    }

    private void ShowEditor(StudioSavedStyle? original, StudioStyle? start, string? name)
    {
        ShowHost(new StudioStyleEditor(_catalog, original, start, name, saved =>
        {
            CloseHost();
            if (saved is not null)
            {
                Report(InfoBarSeverity.Success, "Style saved", "Your Studio style is saved.");
            }
        }));
    }

    // A one-line prompt shared by Rename and an import whose name is taken.
    private void ShowNamePrompt(string title, string accept, string initial, Func<string, string?> commit)
    {
        var name = new TextBox { Header = title, Text = initial, MaxLength = StudioStyleFile.MaxNameLength, MinWidth = 260 };
        AutomationProperties.SetName(name, title);
        AutomationProperties.SetAutomationId(name, "StudioStyleNamePrompt");
        var error = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
        };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        var ok = new Button { Content = accept, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var cancel = new Button { Content = "Cancel" };
        AutomationProperties.SetAutomationId(cancel, "CancelStudioStyleNamePrompt");
        void Commit()
        {
            var problem = commit(name.Text.Trim());
            if (problem is null)
            {
                return;
            }

            error.Text = problem;
            error.Visibility = Visibility.Visible;
            (FrameworkElementAutomationPeer.FromElement(error) ?? FrameworkElementAutomationPeer.CreatePeerForElement(error))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            name.Focus(FocusState.Programmatic);
        }

        ok.Click += (_, _) => Commit();
        cancel.Click += (_, _) => CloseHost();
        name.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                Commit();
            }
            else if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                CloseHost();
            }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(name);
        panel.Children.Add(error);
        panel.Children.Add(buttons);
        ShowHost(panel);
        name.Focus(FocusState.Programmatic);
        name.SelectAll();
    }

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
                CloseHost();
                Report(InfoBarSeverity.Success, "Style renamed", $"Renamed to “{name}”.");
                return null;
            }
            catch (StudioStyleCatalogException ex)
            {
                return ex.Error == StudioStyleCatalogError.NameInUse ? $"A style named “{name}” already exists." : ex.Message;
            }
        });

    private void ShowDelete(StudioSavedStyle saved)
    {
        var message = new TextBlock { Text = $"Delete “{saved.Name}”? Projects that already use it keep their look.", TextWrapping = TextWrapping.Wrap };
        var delete = new Button { Content = "Delete style" };
        AutomationProperties.SetAutomationId(delete, "ConfirmDeleteStudioStyle");
        delete.Click += (_, _) =>
        {
            CloseHost();
            Try(() => _catalog.Delete(saved.Id), $"Deleted “{saved.Name}”");
        };
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => CloseHost();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(delete);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(message);
        panel.Children.Add(buttons);
        panel.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                CloseHost();
            }
        };
        ShowHost(panel);
        cancel.Focus(FocusState.Programmatic);
    }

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

        TryImport(text, null);
    }

    private void TryImport(string text, string? name)
    {
        try
        {
            var saved = _catalog.Import(text, name);
            CloseHost();
            Report(InfoBarSeverity.Success, "Style imported", $"Imported “{saved.Name}”.");
        }
        catch (StudioStyleCatalogException ex) when (ex.Error == StudioStyleCatalogError.NameInUse)
        {
            string suggested;
            try
            {
                var existing = StudioStyleFile.Read(text).Name;
                suggested = StudioStyleDraft.SuggestName(existing, _catalog.Styles.Select(style => style.Name));
            }
            catch (StudioStyleInvalidException)
            {
                suggested = StudioStyleDraft.SuggestName(null, _catalog.Styles.Select(style => style.Name));
            }

            Report(InfoBarSeverity.Warning, "That name is already used", "Choose another name to import this style.");
            ShowNamePrompt("Name for the imported style", "Import", suggested, newName =>
                StudioStyleFile.NameProblem(newName) is { } problem
                    ? problem
                    : ImportAs(text, newName));
        }
        catch (Exception ex) when (ex is StudioStyleCatalogException or StudioStyleInvalidException)
        {
            Report(InfoBarSeverity.Error, "Style couldn't be imported", ex.Message);
        }
    }

    private string? ImportAs(string text, string name)
    {
        try
        {
            var saved = _catalog.Import(text, name);
            CloseHost();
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

    private void Report(InfoBarSeverity severity, string title, string message)
    {
        _status.Severity = severity;
        _status.Title = title;
        _status.Message = message;
        _status.IsOpen = true;
        AutomationProperties.SetName(_status, $"{title}. {message}".Trim());
        (FrameworkElementAutomationPeer.FromElement(_status) ?? FrameworkElementAutomationPeer.CreatePeerForElement(_status))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
