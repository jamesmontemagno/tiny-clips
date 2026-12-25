using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Editing;

namespace TinyClips.App.Settings.Sections;

/// <summary>
/// The saved screenshot styles on the Styles page, in the same list as the Studio styles: a row per
/// style with a preview, the header buttons, and one inline panel at a time for the editor, a rename
/// or a delete confirmation.
/// </summary>
public sealed partial class ScreenshotStylesPanel : UserControl
{
    private readonly ScreenshotLookCatalog _styles = App.Services.GetRequiredService<ScreenshotLookCatalog>();
    private readonly StyleListView _view = new();
    private readonly Button _reload = new() { Content = "Reload styles" };
    private bool _hasStylesRequest;
    private Guid? _requestedStyle;

    public ScreenshotStylesPanel()
    {
        _view.Configure(
            "Screenshot",
            "Screenshot",
            "Set independent defaults for the canvas and each tool. Choose a saved style in the screenshot editor.",
            "Screenshot styles",
            "No saved screenshot styles yet. Select New style to create one.");
        AutomationProperties.SetAutomationId(_view.NewStyleButton, "NewScreenshotStyle");
        AutomationProperties.SetName(_view.NewStyleButton, "New screenshot style");
        _view.NewStyleButton.Click += (_, _) => BeginStyleEdit(null);
        AutomationProperties.SetAutomationId(_reload, "ReloadScreenshotStyles");
        _reload.Click += (_, _) => OnReloadStyles();
        _view.Status.IsOpen = false;
        Content = _view;

        Loaded += OnStylesLoaded;
        Unloaded += (_, _) => _styles.Changed -= OnStylesChanged;
    }

    public void NotifyWindowClosed()
    {
        Loaded -= OnStylesLoaded;
        _styles.Changed -= OnStylesChanged;
        _hasStylesRequest = false;
        (_view.HostContent as ScreenshotStyleEditor)?.CloseDraft();
        _view.CloseHost(restoreFocus: false);
    }

    internal void RequestStylesFocus(Guid? styleId)
    {
        _requestedStyle = styleId;
        _hasStylesRequest = true;
        QueueStylesFocus();
    }

    private void OnStylesLoaded(object sender, RoutedEventArgs e)
    {
        _styles.Changed += OnStylesChanged;
        OnReloadStyles();
        QueueStylesFocus();
    }

    private void QueueStylesFocus()
    {
        if (!_hasStylesRequest || !IsLoaded) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_hasStylesRequest || !IsLoaded) return;
            _hasStylesRequest = false;
            if (_view.HostContent is ScreenshotStyleEditor draft)
            {
                draft.FocusDraft();
                return;
            }

            if (_view.Status.IsOpen && _reload.IsEnabled)
            {
                _reload.Focus(FocusState.Keyboard);
                _reload.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
                return;
            }

            var key = _requestedStyle?.ToString("D");
            if (!_view.FocusRow(key, StyleFocusPart.Edit))
            {
                _view.NewStyleButton.Focus(FocusState.Keyboard);
                _view.NewStyleButton.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
            }
        });
    }

    private void OnReloadStyles()
    {
        if (TryStyleAction(_styles.Reload))
        {
            _view.Status.IsOpen = false;
        }

        RefreshStyles();
    }

    private void OnStylesChanged(object? sender, EventArgs e) => RefreshStyles();

    private void RefreshStyles()
    {
        _view.SetRows(_styles.Looks.Select(BuildRow).ToList());
    }

    private StyleRowModel BuildRow(ScreenshotLook style) => new(
        style.Id.ToString("D"),
        style.Name,
        ScreenshotLookSummary.Describe(style.Style),
        IsDefault: false,
        () => new ScreenshotStyleThumbnail(style.Style) { Width = 94, Height = 54 },
        () => BeginStyleEdit(style),
        [
            new(StyleRowCommandKind.Rename, "Rename…", () => BeginRename(style)),
            new(StyleRowCommandKind.Duplicate, "Duplicate", () => Change(() => _styles.Duplicate(style), $"Duplicated “{style.Name}”")),
            new(StyleRowCommandKind.Delete, "Delete…", () => ConfirmDelete(style)),
        ]);

    private void BeginStyleEdit(ScreenshotLook? style) =>
        _view.ShowHost(new ScreenshotStyleEditor(_styles, style, selected =>
        {
            _view.CloseHost();
            if (selected is not null)
            {
                Done("Your screenshot style is saved.");
            }
        }));

    private void BeginRename(ScreenshotLook style) =>
        _view.ShowNamePrompt("Style name", "Rename", style.Name, maxLength: 0, name =>
        {
            if (NameProblem(style, name) is { } problem)
            {
                return problem;
            }

            _view.CloseHost();
            Change(() => _styles.Rename(style, name), $"Renamed to “{name}”");
            return null;
        });

    private string? NameProblem(ScreenshotLook style, string name)
    {
        if (name.Length == 0 || name.Any(char.IsControl))
        {
            return "Enter a name on one line.";
        }

        var taken = name.Equals("Custom", StringComparison.OrdinalIgnoreCase)
            || _styles.Looks.Any(saved => saved.Id != style.Id && saved.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return taken ? "That style name is already in use. Choose another name." : null;
    }

    private void ConfirmDelete(ScreenshotLook style) =>
        _view.ShowConfirmDelete(
            $"Delete “{style.Name}”?",
            "Open screenshots keep their current style.",
            () => Change(() => _styles.Delete(style), $"Deleted “{style.Name}”"));

    private void Change(Action action, string done)
    {
        if (TryStyleAction(action))
        {
            Done(done);
        }
    }

    private void Done(string message)
    {
        _view.Status.IsClosable = true;
        _view.Status.ActionButton = null;
        _view.Report(InfoBarSeverity.Success, message, string.Empty);
    }

    private bool TryStyleAction(Action action)
    {
        try
        {
            action();
            _view.SetUnavailable(false);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _view.Status.IsClosable = false;
            _view.Status.ActionButton = _reload;
            _view.Report(InfoBarSeverity.Error, "Could not access saved styles", ex.Message);
            _view.SetUnavailable(true);
            return false;
        }
    }
}
