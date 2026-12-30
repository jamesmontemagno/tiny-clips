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
    private readonly Button _reload = new() { Content = AppText.Get("SavedStyleReload") };
    private bool _hasStylesRequest;
    private Guid? _requestedStyle;

    public ScreenshotStylesPanel()
    {
        _view.Configure(
            "Screenshot",
            AppText.Get("ShotPrefHeading.Text"),
            AppText.Get("SearchScreenshotDetail"),
            AppText.Get("SearchScreenshotStyles"),
            AppText.Get("SavedStyleScreenshotEmpty"));
        AutomationProperties.SetAutomationId(_view.NewStyleButton, "NewScreenshotStyle");
        AutomationProperties.SetName(_view.NewStyleButton, AppText.Get("SavedStyleNewScreenshot"));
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
        Describe(style.Style),
        IsDefault: false,
        () => new ScreenshotStyleThumbnail(style.Style) { Width = 94, Height = 54 },
        () => BeginStyleEdit(style),
        [
            new(StyleRowCommandKind.Rename, AppText.Get("LibraryRenameAction"), () => BeginRename(style)),
            new(StyleRowCommandKind.Duplicate, AppText.Get("StudioControlDuplicateText.Text"), () => Change(() => _styles.Duplicate(style), AppText.Format("SavedStyleDuplicated", style.Name))),
            new(StyleRowCommandKind.Delete, AppText.Get("SavedStyleDeleteAction"), () => ConfirmDelete(style)),
        ]);

    private static string Describe(ScreenshotLookStyle style)
    {
        var canvas = style.Canvas;
        var parts = new List<string>
        {
            canvas.Backdrop switch
            {
                LookBackdrop.Solid => AppText.Get("SavedStyleSolidBackdrop"),
                LookBackdrop.Gradient => AppText.Get("SavedStyleGradientBackdrop"),
                LookBackdrop.Keep => AppText.Get("SavedStyleKeepBackground"),
                _ => AppText.Get("SavedStyleNoBackdrop"),
            },
        };
        var frame = canvas.Frame.Preset switch
        {
            ExportFramePreset.Square => "1:1",
            ExportFramePreset.LandscapeFourByThree => "4:3",
            ExportFramePreset.LandscapeSixteenByNine => "16:9",
            ExportFramePreset.PortraitThreeByFour => "3:4",
            ExportFramePreset.PortraitNineBySixteen => "9:16",
            _ => null,
        };
        if (frame is not null) parts.Add(frame);
        if (Math.Round(canvas.Padding) is var padding and > 0) parts.Add(AppText.Format("SavedStylePadding", padding));
        if (Math.Round(canvas.Corners) is var corners and > 0) parts.Add(AppText.Format("SavedStyleCorners", corners));
        if (canvas.Shadow > 0) parts.Add(AppText.Get("InspectorScreenShadowSlider.Title"));
        return string.Join(" · ", parts);
    }

    private void BeginStyleEdit(ScreenshotLook? style) =>
        _view.ShowHost(new ScreenshotStyleEditor(_styles, style, selected =>
        {
            _view.CloseHost();
            if (selected is not null)
            {
                Done(AppText.Get("SavedStyleScreenshotSaved"));
            }
        }));

    private void BeginRename(ScreenshotLook style) =>
        _view.ShowNamePrompt(AppText.Get("SavedStyleNameBox.Header"), AppText.Get("LibraryRename"), style.Name, maxLength: 0, name =>
        {
            if (NameProblem(style, name) is { } problem)
            {
                return problem;
            }

            _view.CloseHost();
            Change(() => _styles.Rename(style, name), AppText.Format("LibraryRenamed", name));
            return null;
        });

    private string? NameProblem(ScreenshotLook style, string name)
    {
        if (name.Length == 0 || name.Any(char.IsControl))
        {
            return AppText.Get("SavedStyleOneLine");
        }

        var taken = name.Equals("Custom", StringComparison.OrdinalIgnoreCase)
            || _styles.Looks.Any(saved => saved.Id != style.Id && saved.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return taken ? AppText.Get("SavedStyleDuplicate") : null;
    }

    private void ConfirmDelete(ScreenshotLook style) =>
        _view.ShowConfirmDelete(
            AppText.Format("SavedStyleDeleteQuestion", style.Name),
            AppText.Get("SavedStyleScreenshotDeleteHelp"),
            () => Change(() => _styles.Delete(style), AppText.Format("SavedStyleDeleted", style.Name)));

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
            _view.Report(InfoBarSeverity.Error, AppText.Get("SavedStyleAccessFailed"), ErrorMessage(ex));
            _view.SetUnavailable(true);
            return false;
        }
    }

    // Core uses InvalidDataException for both validation and catalog errors.
    internal static string ErrorMessage(Exception error) => error is not InvalidDataException ? error.Message : error.Message switch
    {
        "This style has changed. Reopen Styles and try again." or
        "Saved styles have changed. Reopen Styles and try again." => AppText.Get("SavedStyleChanged"),
        "Enter a name on one line." => AppText.Get("SavedStyleOneLine"),
        "That style name is already in use. Choose another name." => AppText.Get("SavedStyleDuplicate"),
        _ => AppText.Get("SavedStyleInvalidCatalog"),
    };
}
