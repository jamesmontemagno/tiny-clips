using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.Controls.Studio;
using TinyClips.App.Services.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Preview;
using Windows.UI.Core;
using StudioTimelineControl = TinyClips.App.Controls.Studio.StudioTimeline;
using VirtualKey = Windows.System.VirtualKey;

namespace TinyClips.App.Views.Studio;

/// <summary>
/// The Studio editor for one project: header, preview, inspector and timeline. The window shows
/// what <see cref="StudioViewModel"/> reports, asks the questions that closing needs, and passes
/// the keys on. What any of it means is decided in <see cref="StudioEditorSession"/>.
/// </summary>
public sealed partial class StudioWindow : Window
{
    // The inspector takes 408 of the width, of which 88 are its rail, and the preview has what
    // is left: 772 as the window opens.
    private const int DefaultWidthDip = 1180;
    private const int DefaultHeightDip = 760;

    // Below this the header's controls and the inspector crowd the preview out; the preview has
    // 572 then. A display that is 1024 effective pixels wide still holds the window.
    private const int MinimumWidthDip = 980;
    private const int MinimumHeightDip = 640;

    private readonly IStudioPreviewViewFactory _previewViews;
    private readonly ICaptureSettings _settings;
    private readonly IStudioProjectHost _projects;
    private readonly WindowChromeController _chromeController;
    private readonly StudioInspector _inspector;
    private readonly StudioStylesFlyout _stylesFlyout;
    private readonly StudioTimelineControl _timeline;
    private readonly StudioPlanPane _planPane;
    private readonly Action<StudioWindow, Task> _onClosed;
    private FrameworkElement? _previewView;
    private IStudioPreview? _boundPreview;
    private Task? _teardown;
    private FocusRequest _focusRequest;
    private bool _isActive;
    private bool _wasBusy;
    private bool _wasSavingProject;
    private bool _isPromptOpen;
    private bool _closeConfirmed;
    private bool _deleteOnClose;

    // True while Save from the closing question writes the folder, so the folder is not shown.
    private bool _isSavingToClose;
    private bool _isClosed;

    /// <param name="viewModel">The editor for the project this window shows.</param>
    /// <param name="previewViews">Makes the element the preview is drawn in.</param>
    /// <param name="settings">Where the app theme comes from, and whether Esc asks before it closes the window.</param>
    /// <param name="projects">Opens another project, shows the system's pickers, and shows a saved folder in Explorer.</param>
    /// <param name="onClosed">
    /// Called once when the window is closing for good, with a task that finishes when the
    /// project's files have been let go of and, if the user chose to delete the project, it is
    /// gone.
    /// </param>
    public StudioWindow(
        StudioViewModel viewModel,
        IStudioPreviewViewFactory previewViews,
        ICaptureSettings settings,
        IStudioProjectHost projects,
        Action<StudioWindow, Task> onClosed)
    {
        ViewModel = viewModel;
        _previewViews = previewViews;
        _settings = settings;
        _projects = projects;
        _onClosed = onClosed;

        InitializeComponent();
        WindowCaptureVisibility.Register(this);

        // The Project button has the picture of the Project panel, as the rail has it.
        ProjectMenuIcon.Glyph = StudioInspectorPanels.GetGlyph(StudioInspectorPanel.Project);
        _stylesFlyout = new StudioStylesFlyout(StylesButton, viewModel, OnManageStyles);

        _inspector = new StudioInspector(viewModel);
        InspectorHost.Child = _inspector;
        AudioImportStatus.LayoutUpdated += (_, _) => PlaceAudioImportStatus();
        _timeline = new StudioTimelineControl(viewModel);
        TimelineHost.Child = _timeline;
        _timeline.FrameActionRequested += OnFrameActionRequested;
        _timeline.HighlightActionRequested += OnHighlightActionRequested;
        var overlay = new StudioPreviewOverlay(viewModel);
        overlay.CameraPressed += (_, _) => DeselectAnnotationFromPreview();
        CanvasHost.Children.Add(overlay);
        ConnectClipStrip();
        _planPane = new StudioPlanPane(viewModel);
        ConnectPlanPane();

        // The message bar reads its message out when it opens, but only when it already has an
        // automation peer, which it otherwise gets when a screen reader happens to look at it.
        _ = FrameworkElementAutomationPeer.CreatePeerForElement(ErrorBar);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(AppWindow, hwnd, DefaultWidthDip, DefaultHeightDip);

        // WindowChromeController owns the icon, the minimum size in effective pixels, and keeping
        // that minimum right when the window moves to a display with another scale.
        _chromeController = new WindowChromeController(this, RootGrid, MinimumWidthDip, MinimumHeightDip);

        RootGrid.RequestedTheme = settings.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        AppTitleBar.Loaded += OnDecoratedControlLoaded;
        LoadingRing.Loaded += OnDecoratedControlLoaded;
        ErrorBar.SizeChanged += OnErrorBarSizeChanged;
        ViewModel.StateChanged += OnStateChanged;
        ViewModel.Announced += OnAnnounced;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.TimelineToggled += OnTimelineToggled;
        ViewModel.OpenProjectRequested += OnOpenProjectRequested;
        ViewModel.BackgroundImageRequested += OnBackgroundImageRequested;
        ViewModel.SaveProjectRequested += OnSaveProjectRequested;
        ViewModel.SaveProjectAsRequested += OnSaveProjectAsRequested;
        ViewModel.ChooseExportFile = ChooseExportFileAsync;
        ViewModel.ChooseCaptionFile = ChooseCaptionFileAsync;
        ViewModel.ChooseCaptionExportFile = ChooseCaptionExportFileAsync;
        ViewModel.ConfirmFinishedCaptionUpgrade = ConfirmFinishedCaptionUpgradeAsync;
        ViewModel.ConfirmHighlightUpgrade = ConfirmHighlightUpgradeAsync;
        ViewModel.IsWindowInFront = () => _isActive && !_isClosed;
        ViewModel.ChooseExportOptions = options => ChooseExportOptionsAsync(options, omitCaptions: false);
        ViewModel.ChooseExportWithoutCaptionsOptions = options => ChooseExportOptionsAsync(options, omitCaptions: true);
        ViewModel.ChooseAudioExportOptions = ChooseAudioExportOptionsAsync;
        ViewModel.ChooseAudioExportFile = ChooseAudioExportFileAsync;
        ViewModel.DeleteProjectRequested += OnDeleteProjectRequested;
        ViewModel.ProjectSaved += OnProjectSaved;
        ViewModel.ShowInLibraryRequested += OnShowInLibraryRequested;
        Activated += OnActivated;
        RootGrid.KeyDown += OnRootKeyDown;
        RootGrid.PreviewKeyDown += OnRootPreviewKeyDown;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnClosed;
        ViewModel.CanUseWindowClipboard = () => !_isClosed && !_isPromptOpen;
        try
        {
            ViewModel.AttachAnnotationClipboard(new StudioAnnotationClipboardService());
        }
        catch (Exception exception)
        {
            ViewModel.ShowError(AppText.Format("ProjectUIClipboardError", exception.Message));
        }

        // Queued, so the window is on screen saying "Opening" before the project is read. When the
        // Studio window service has started the load already, this returns the same task.
        DispatcherQueue.TryEnqueue(() => _ = ViewModel.LoadAsync());

        // A load started before this window existed may already have said the project cannot be
        // shown, before the window was listening.
        if (ViewModel.IsReady || ViewModel.IsUnavailable)
        {
            OnStateChanged(this, EventArgs.Empty);
        }
    }

    /// <summary>Where the keyboard focus is waiting to be put.</summary>
    private enum FocusRequest
    {
        None,

        /// <summary>The window has opened: on Play, or on the message when the project cannot be shown.</summary>
        Opened,

        /// <summary>
        /// An export or a save of the project as a folder started or ended: on its Cancel while
        /// it runs; afterwards on Export, or where the save was asked for.
        /// </summary>
        Export,
    }

    public StudioViewModel ViewModel { get; }

    /// <summary>True once the user chose to delete the project. The window is closing by then.</summary>
    public bool IsDeletingProject => _deleteOnClose;

    /// <summary>
    /// True from the moment the window is closing for good. What goes wrong from then on, the
    /// last save among it, has no message bar to be shown in.
    /// </summary>
    public bool IsClosing => _isClosed;

    /// <summary>
    /// Closes the window without asking anything, for when the app is exiting. The edits are saved
    /// and a running export is stopped by the time this returns; the task finishes when the
    /// project's files have been let go of.
    /// </summary>
    public Task CloseForExit()
    {
        var teardown = TearDown();
        CloseWithoutAsking();
        return teardown;
    }

    private void CloseWithoutAsking()
    {
        _closeConfirmed = true;
        Close();
    }

    // State

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        if (ViewModel.IsReady)
        {
            AttachPreviewView();
            UpdatePlan();

            // Space and the arrow keys start from Play.
            RequestFocus(FocusRequest.Opened);
            return;
        }

        DetachPreviewView();
        UpdatePlan();
        if (ViewModel.IsUnavailable)
        {
            // The focused element is what a screen reader reads, also in a window that has only
            // just opened, where a notice sent this early would not arrive.
            RequestFocus(FocusRequest.Opened);
        }
    }

    // Focus

    private void OnActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        _isActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (_isActive && !_isClosed)
        {
            // Retry format availability after a transient clipboard lock or another app's copy.
            ViewModel.RefreshAnnotationClipboard();
        }
        if (args.WindowActivationState == WindowActivationState.PointerActivated)
        {
            // The click that activated the window says where the focus goes.
            _focusRequest = FocusRequest.None;
        }
        else if (_isActive)
        {
            PlaceFocusLater();
        }
    }

    /// <summary>
    /// Asks for the keyboard focus to be put where the editor's state calls for.
    /// </summary>
    /// <remarks>
    /// Moving the focus also asks Windows for the keyboard focus, and Windows answers that by
    /// activating the window: it comes in front of the app's other windows, and of other apps
    /// when Windows lets it. A project that has finished opening or an export that has ended is
    /// no reason for that. So a window that is not the active one keeps the request, and the
    /// focus is put there when the user comes back to it.
    /// </remarks>
    private void RequestFocus(FocusRequest request)
    {
        _focusRequest = request;
        PlaceFocusLater();
    }

    // Later, so that what has only just become visible or enabled is laid out and can take focus.
    // Not once the window has closed: a question that the closing window takes away comes here.
    private void PlaceFocusLater()
    {
        if (!_isClosed && _isActive && _focusRequest != FocusRequest.None)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, PlaceFocus);
        }
    }

    private void PlaceFocus()
    {
        // A question that is open has the keyboard, and the request waits for its answer. Put
        // on a control under the question, the focus would take Esc away from the question, and
        // Enter or Space would press what is under it. The test is here, where the focus is
        // put, and not where it is asked for: an export can end behind the question about it,
        // and a question can open between the request and this, when the close button or Esc
        // follows the start or the end of an export at once.
        if (_isClosed || !_isActive || _isPromptOpen || _focusRequest == FocusRequest.None)
        {
            return;
        }

        var request = _focusRequest;
        _focusRequest = FocusRequest.None;
        if (ViewModel.IsUnavailable)
        {
            // The message has only just become visible, and has to be laid out to take focus.
            RootGrid.UpdateLayout();
            UnavailablePanel.Focus(FocusState.Programmatic);
        }
        else if (ViewModel.IsImportingAudio)
        {
            RootGrid.UpdateLayout();
            CancelAudioImportButton.Focus(FocusState.Programmatic);
        }
        else if (ViewModel.IsAddingNarration)
        {
            (ViewModel.IsRecordingNarration ? StopNarrationButton : CancelNarrationButton).Focus(FocusState.Programmatic);
        }
        else if (ViewModel.IsExporting)
        {
            // The editor under the overlay is disabled, so focus goes to the one thing that works.
            CancelExportButton.Focus(FocusState.Programmatic);
        }
        else if (ViewModel.IsSavingProject)
        {
            CancelSaveProjectButton.Focus(FocusState.Programmatic);
        }
        else if (ViewModel.IsPlanOnly && ViewModel.IsEditable
            && (request != FocusRequest.Export || !FocusAfterBusy()))
        {
            // Nothing is recorded yet, so there is nothing to play.
            if (!FocusPlan())
            {
                FocusTimelineEntry();
            }
        }
        else if (ViewModel.IsEditable
            && (request != FocusRequest.Export || !FocusAfterBusy()))
        {
            FocusTimelineEntry();
        }
    }

    // Where the keyboard goes when it is to be with the timeline: on Play, which is in the bar that
    // stands in for the timeline while that is put away.
    private bool FocusTimelineEntry() =>
        ViewModel.IsTimelineExpanded
            ? _timeline.FocusPlayButton()
            : CollapsedPlayPauseButton.Focus(FocusState.Programmatic);

    // The button that put the timeline away or brought it back has gone with what it was in. The
    // keyboard goes to the one that is there now, so it does not fall out of the window.
    private void OnTimelineToggled(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_isClosed || !_isActive || _isPromptOpen)
            {
                return;
            }

            RootGrid.UpdateLayout();
            if (ViewModel.IsTimelineExpanded)
            {
                _timeline.FocusHideButton();
            }
            else
            {
                ShowTimelineButton.Focus(FocusState.Programmatic);
            }
        });

    // Where the focus goes when the overlay has gone: after an export to Export, and after a
    // save of the project to where it was asked for, or to the Project button when that
    // cannot take it, as an item of a menu that has closed cannot.
    private bool FocusAfterBusy()
    {
        if (!_wasSavingProject)
        {
            return ExportButton.Focus(FocusState.Programmatic);
        }

        var askedFrom = _saveAskedFrom;
        _saveAskedFrom = null;
        return (askedFrom is { IsLoaded: true } && askedFrom.Focus(FocusState.Programmatic))
            || ProjectMenuButton.Focus(FocusState.Programmatic);
    }

    private void AttachPreviewView()
    {
        if (_previewView is not null || ViewModel.Preview is not { } preview)
        {
            return;
        }

        try
        {
            _previewView = _previewViews.Create(preview);
            _boundPreview = preview;

            // Under the overlay that holds the camera handle.
            CanvasHost.Children.Insert(0, _previewView);
        }
        catch (Exception ex)
        {
            _previewView = null;
            _boundPreview = null;
            ViewModel.ShowError(AppText.Format("ProjectUIPreviewError", ex.Message));
        }
    }

    /// <summary>The preview element leaves the tree before the preview it draws is disposed.</summary>
    private void DetachPreviewView()
    {
        _boundPreview = null;
        if (_previewView is { } view)
        {
            _previewView = null;
            CanvasHost.Children.Remove(view);

            // Not left to the Unloaded event, which comes later, and not at all once the window
            // has closed.
            (view as StudioPreviewPanel)?.Detach();
        }
    }

    // Settings opens on the Styles page with the Studio styles in view. The style in use, if any, has the focus.
    private static void OnManageStyles(Guid? styleId) =>
        (Application.Current as App)?.OpenSettingsWindow(
            global::TinyClips.App.Settings.SettingsSectionKind.Styles,
            focusStyles: true,
            styleId: styleId,
            studioStyles: true);

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        if (e.PropertyName == nameof(StudioViewModel.RecentProjects))
        {
            FillOpenRecent();
        }

        OnPlanPropertyChanged(e.PropertyName);

        // The project crossed between a single recording and a timeline, which replaces the
        // preview: the view that drew the old one is taken out first, as it is not disposed
        // under a view, and the new one is bound when it exists.
        if (e.PropertyName == nameof(StudioViewModel.Preview)
            && ViewModel.IsReady
            && !ReferenceEquals(_boundPreview, ViewModel.Preview))
        {
            DetachPreviewView();
            AttachPreviewView();
        }

        if (e.PropertyName is nameof(StudioViewModel.IsRecordingNarration) or nameof(StudioViewModel.IsImportingAudio))
        {
            _audioImportScrolled = false;
            RequestFocus(FocusRequest.Opened);
        }
        var isBusy = ViewModel.IsExporting || ViewModel.IsSavingProject || ViewModel.IsAddingNarration;
        if (isBusy == _wasBusy)
        {
            return;
        }

        // Focus goes to Cancel while the export or the save runs, and back to where it was
        // started when it is over.
        _wasBusy = isBusy;
        if (isBusy)
        {
            _wasSavingProject = ViewModel.IsSavingProject;
        }

        RequestFocus(FocusRequest.Export);
    }

    private void OnClipNameTrimmedChanged(TextBlock sender, IsTextTrimmedChangedEventArgs args) =>
        ToolTipService.SetToolTip(sender, sender.IsTextTrimmed ? sender.Text : null);

    private bool _audioImportScrolled;

    // Lays the import progress over the room the Audio panel keeps for it.
    private void PlaceAudioImportStatus()
    {
        if (_isClosed || !ViewModel.IsImportingAudio) return;
        var slot = _inspector.AudioImportPlaceholder;
        if (slot.ActualWidth <= 0 || slot.XamlRoot is null) return;
        if (!_audioImportScrolled)
        {
            _audioImportScrolled = true;
            slot.StartBringIntoView();
        }
        var origin = slot.TransformToVisual(EditorHost).TransformPoint(default);
        var margin = new Thickness(origin.X, origin.Y, 0, 0);
        if (!AudioImportStatus.Margin.Equals(margin)) AudioImportStatus.Margin = margin;
        if (AudioImportStatus.Width != slot.ActualWidth) AudioImportStatus.Width = slot.ActualWidth;
    }

    private void OnExportClick(SplitButton sender, SplitButtonClickEventArgs e) => _ = ViewModel.ExportAsync();

    private void OnExportVideoMenuClick(object sender, RoutedEventArgs e) => _ = ViewModel.ExportAsync();

    private void OnExportAudioMenuClick(object sender, RoutedEventArgs e) => _ = ViewModel.ExportAudioAsync();

    private void OnShowAudioExportInFolder(object sender, RoutedEventArgs e)
    {
        if (ViewModel.AudioExportedPath is { } path)
        {
            _projects.Reveal(path);
        }
    }

    private void OnOpenAudioExport(object sender, RoutedEventArgs e)
    {
        if (ViewModel.AudioExportedPath is not { } path) return;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            ViewModel.ShowError(AppText.Format("ProjectUIAudioError", ex.Message));
        }
    }

    // Never fails: what came of it is shown under the button and read out.
    private void OnSaveScreenRecordingClick(object sender, RoutedEventArgs e) => _ = ViewModel.SaveScreenRecordingAsync();

    // Screen readers

    /// <summary>
    /// The title bar shows the app icon, and the progress ring its animation, as an image without
    /// a name: something a screen reader stops on and can say nothing about. Both are decoration,
    /// so they are taken out of what a screen reader walks.
    /// </summary>
    private void OnDecoratedControlLoaded(object sender, RoutedEventArgs e)
    {
        var control = (FrameworkElement)sender;
        control.Loaded -= OnDecoratedControlLoaded;
        HideWhatSaysNothing(control);
    }

    /// <summary>
    /// The message bar has a text for a title, which this window does not use, and which is then
    /// an empty text to a screen reader. The bar builds its parts when it is first shown.
    /// </summary>
    private void OnErrorBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ErrorBar.SizeChanged -= OnErrorBarSizeChanged;
        HideWhatSaysNothing(ErrorBar);
    }

    /// <summary>Takes the images and texts without a name that a control is built of out of what a screen reader walks.</summary>
    private static void HideWhatSaysNothing(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);

            // Told by what it is to a screen reader, not by its type: that needs no cast, and a
            // cast can fail on a part read back from a template when the app is compiled ahead
            // of time.
            if (child is UIElement element
                && FrameworkElementAutomationPeer.CreatePeerForElement(element) is { } peer
                && peer.GetAutomationControlType() is AutomationControlType.Image or AutomationControlType.Text
                && string.IsNullOrEmpty(peer.GetName()))
            {
                AutomationProperties.SetAccessibilityView(element, AccessibilityView.Raw);
            }

            HideWhatSaysNothing(child);
        }
    }

    private void OnAnnounced(object? sender, StudioAnnouncementEventArgs e)
    {
        var kind = e.Kind switch
        {
            StudioAnnouncementKind.Completed => AutomationNotificationKind.ActionCompleted,
            StudioAnnouncementKind.Stopped => AutomationNotificationKind.ActionAborted,
            _ => AutomationNotificationKind.Other,
        };
        Announce(e.Message, e.ActivityId, kind, AutomationNotificationProcessing.MostRecent);
    }

    private void Announce(
        string message,
        string activityId,
        AutomationNotificationKind kind,
        AutomationNotificationProcessing processing)
    {
        if (_isClosed)
        {
            return;
        }

        // Raised from the title bar, which is there in every state of the window.
        var peer = FrameworkElementAutomationPeer.FromElement(AppTitleBar)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(AppTitleBar);
        peer?.RaiseNotificationEvent(kind, processing, message, activityId);
    }

    // Keys

    /// <summary>
    /// Keys arrive here only after the focused control has passed on them, so a focused slider
    /// keeps its arrow keys and a focused button keeps Space.
    /// </summary>
    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // While a question is open every key is the question's. The focus is kept on it, so no
        // key should come here then; one that does all the same runs nothing under it.
        if (_isPromptOpen)
        {
            return;
        }

        if (ViewModel.IsAddingNarration)
        {
            if (e.Key == VirtualKey.Escape) { ViewModel.CancelNarration(); e.Handled = true; }
            return;
        }
        var key = MapKey(e.Key);
        if (key != StudioShortcutKey.Other
            && RunShortcut(key, IsKeyDown(VirtualKey.Control), IsKeyDown(VirtualKey.Shift), e.KeyStatus.IsMenuKeyDown, e.KeyStatus.WasKeyDown) != StudioShortcutAction.None)
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Space, on its way down to the focused control, in the one place where that control has
    /// no use for it: the chosen item of the inspector's rail. A list takes Space to select the
    /// item that has the focus, which there is selected already, so the key would end with the
    /// list and never come to <see cref="OnRootKeyDown"/>. The window sends the keyboard focus
    /// to that item itself, when a panel or a control that had it goes away, and Space has to
    /// play from there as it does from a slider. Every other key on the rail is left to the list.
    /// </summary>
    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_isPromptOpen || e.Key != VirtualKey.Space)
        {
            return;
        }

        if (RunSpaceOnRail(IsKeyDown(VirtualKey.Control), IsKeyDown(VirtualKey.Shift), e.KeyStatus.IsMenuKeyDown, e.KeyStatus.WasKeyDown) != StudioShortcutAction.None)
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Does what Space means in this window while the keyboard focus is on the rail's chosen
    /// item, and returns what that was. <see cref="StudioShortcutAction.None"/> anywhere else,
    /// and for a Space that means nothing here, such as one with Ctrl or one that is being
    /// held: the key then goes on to the focused control.
    /// </summary>
    internal StudioShortcutAction RunSpaceOnRail(bool isControlDown, bool isShiftDown, bool isAltDown, bool isRepeat)
    {
        var focused = RootGrid.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
        return _inspector.IsChosenRailItem(focused)
            ? RunShortcut(StudioShortcutKey.Space, isControlDown, isShiftDown, isAltDown, isRepeat)
            : StudioShortcutAction.None;
    }

    /// <summary>
    /// Does what a key means in this window as it is now, and returns what that was:
    /// <see cref="StudioShortcutAction.None"/> for a key that is left alone.
    /// </summary>
    /// <param name="isRepeat">True when the key is being held and this is not its first press.</param>
    internal StudioShortcutAction RunShortcut(StudioShortcutKey key, bool isControlDown, bool isShiftDown, bool isAltDown, bool isRepeat)
    {
        var focused = RootGrid.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
        var input = new StudioShortcutInput(
            key,
            IsControlDown: isControlDown,
            IsShiftDown: isShiftDown,
            IsAltDown: isAltDown,
            IsRepeat: isRepeat,
            IsTextInputFocused: focused is TextBox or RichEditBox or PasswordBox or NumberBox,
            IsReady: ViewModel.IsReady,
            IsExporting: ViewModel.IsExporting)
        {
            IsSavingProject = ViewModel.IsSavingProject,
            IsTypeToSearchFocused = focused is ComboBox or ComboBoxItem,

            // Esc is a drop-down's only while its list is open. An open list closes on Esc itself
            // and marks the key as handled, so that press should never come here: this is for
            // the case that it does.
            IsDropDownOpen = focused is ComboBoxItem or ComboBox { IsDropDownOpen: true },
            HasSelectedZoom = ViewModel.HasSelectedZoom,
            HasSelectedCut = ViewModel.HasSelectedCut,
            HasSelectedSpeed = ViewModel.HasSelectedSpeed,
            HasSelectedAnnotation = ViewModel.HasSelectedAnnotation,
            HasSelectedSound = ViewModel.HasSelectedSound,
            CanCopyAnnotation = ViewModel.CanCopyAnnotation,
            CanPasteAnnotation = ViewModel.CanPasteAnnotation,

            // With the focus on the scene lane, Delete is about the scene the playhead is in.
            IsSceneFocused = focused is StudioSceneLane,

            // With the focus on the Highlights lane, Delete removes the selected highlight.
            IsHighlightFocused = focused is StudioHighlightLane && ViewModel.HasSelectedHighlight,

            // A drag keeps what it holds: Delete or a layout key in the middle of one would take
            // it away from under the pointer.
            IsDragging = ViewModel.IsInGesture,
        };

        var action = StudioShortcuts.Resolve(input);
        if (action is StudioShortcutAction.ZoomTimelineIn or StudioShortcutAction.ZoomTimelineOut or StudioShortcutAction.FitTimeline)
        {
            return _timeline.RunZoomAction(action) ? action : StudioShortcutAction.None;
        }

        if (action == StudioShortcutAction.RequestClose)
        {
            // The one key the editor cannot act on itself: it has no window to close.
            return RequestCloseByEscape() ? action : StudioShortcutAction.None;
        }

        if (action != StudioShortcutAction.None)
        {
            // What the key does may take away the control of the inspector that has the focus.
            // An export has the focus put where it belongs by itself. Opening a project and
            // saving this one come back here as requests, and the window asks what they need.
            var held = _inspector.AsPanelControl(focused);
            ViewModel.Run(action);
            if (!ViewModel.IsExporting)
            {
                _inspector.KeepFocusAfterKey(held);
                _timeline.KeepFocusAfterKey(focused as StudioLane);
            }
        }

        return action;
    }

    /// <summary>
    /// A press on the preview that nothing on it took: the picture away from every annotation,
    /// or the space around the picture. A left click, a touch or a pen lets go of the selected
    /// annotation, as Esc does.
    /// </summary>
    private void OnCanvasPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse
            && !e.GetCurrentPoint(CanvasBorder).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (DeselectAnnotationFromPreview())
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Lets go of the selected annotation for a press on the preview away from it, and returns
    /// whether there was one. Nothing changes while the project cannot be edited, as during an
    /// export. The keyboard focus stays where it is, unless it was on a control of the
    /// annotation that went away with it: then it goes to the rail, as after a key.
    /// </summary>
    internal bool DeselectAnnotationFromPreview()
    {
        if (!ViewModel.IsEditable || !ViewModel.HasSelectedAnnotation)
        {
            return false;
        }

        var focused = RootGrid.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
        var held = _inspector.AsPanelControl(focused);
        ViewModel.DeselectAnnotation();
        _inspector.KeepFocusAfterKey(held);
        return true;
    }

    internal static StudioShortcutKey MapKey(VirtualKey key) => key switch
    {
        VirtualKey.Space => StudioShortcutKey.Space,
        VirtualKey.Left => StudioShortcutKey.Left,
        VirtualKey.Right => StudioShortcutKey.Right,
        VirtualKey.Escape => StudioShortcutKey.Escape,
        VirtualKey.A => StudioShortcutKey.A,
        VirtualKey.C => StudioShortcutKey.C,
        VirtualKey.V => StudioShortcutKey.V,
        VirtualKey.T => StudioShortcutKey.T,
        VirtualKey.H => StudioShortcutKey.H,
        VirtualKey.B => StudioShortcutKey.B,
        VirtualKey.M => StudioShortcutKey.M,
        VirtualKey.D => StudioShortcutKey.D,
        VirtualKey.Home => StudioShortcutKey.Home,
        VirtualKey.End => StudioShortcutKey.End,
        VirtualKey.I => StudioShortcutKey.I,
        VirtualKey.O => StudioShortcutKey.O,
        VirtualKey.R => StudioShortcutKey.R,
        VirtualKey.S => StudioShortcutKey.S,
        VirtualKey.X => StudioShortcutKey.X,
        VirtualKey.Z => StudioShortcutKey.Z,
        VirtualKey.Y => StudioShortcutKey.Y,
        VirtualKey.E => StudioShortcutKey.E,
        VirtualKey.L => StudioShortcutKey.L,
        VirtualKey.Delete or VirtualKey.Back => StudioShortcutKey.Delete,

        VirtualKey.Add or (VirtualKey)187 => StudioShortcutKey.Plus,
        VirtualKey.Subtract or (VirtualKey)189 => StudioShortcutKey.Minus,
        VirtualKey.Number0 or VirtualKey.NumberPad0 => StudioShortcutKey.Digit0,

        // The number row, not the number pad.
        VirtualKey.Number1 => StudioShortcutKey.Digit1,
        VirtualKey.Number2 => StudioShortcutKey.Digit2,
        VirtualKey.Number3 => StudioShortcutKey.Digit3,
        VirtualKey.Number4 => StudioShortcutKey.Digit4,
        _ => StudioShortcutKey.Other,
    };

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // Closing

    /// <summary>
    /// What has to be asked when the user asks the window to close. The close button and Esc
    /// both come here, and to nothing else, so that Esc can never close what the close button
    /// would have asked about. Which question it is, is decided by
    /// <see cref="StudioCloseQuestions"/>, where it can be tested.
    /// </summary>
    private StudioCloseQuestion QuestionBeforeClosing(StudioCloseRequest request) =>
        StudioCloseQuestions.Resolve(request, ViewModel.GetClosePrompt(), ViewModel.IsReady, _settings.ConfirmEditorEscape);

    private Task AskBeforeClosingAsync(StudioCloseQuestion question) => question switch
    {
        StudioCloseQuestion.RunningExport => AskAboutRunningExportAsync(),
        StudioCloseQuestion.RunningProjectSave => AskAboutRunningProjectSaveAsync(),
        StudioCloseQuestion.Draft => AskAboutProjectAsync(isSaved: false),
        StudioCloseQuestion.UnsavedChanges => AskAboutProjectAsync(isSaved: true),
        StudioCloseQuestion.Escape => AskWhetherEscapeWasMeantAsync(),
        _ => Task.CompletedTask,
    };

    /// <summary>
    /// Guards the close button, Alt+F4 and a close from the system: anything that raises the
    /// AppWindow's Closing event.
    /// </summary>
    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed)
        {
            return;
        }

        if (FocusOpenGifEditor())
        {
            args.Cancel = true;
            return;
        }

        if (ViewModel.IsAddingNarration)
        {
            args.Cancel = true;
            RequestFocus(FocusRequest.Opened);
            return;
        }

        // No window closes from under a question. While one is open the close button waits for
        // its answer, also where closing by now asks nothing: Esc's question is asked there,
        // and an export can end behind the question about it.
        // The flyout on Export gives way, as it does to a click anywhere else.
        _exportOptionsFlyout?.Hide();
        var question = QuestionBeforeClosing(StudioCloseRequest.CloseButton);
        if (question == StudioCloseQuestion.None && !_isPromptOpen)
        {
            return;
        }

        args.Cancel = true;
        if (_isPromptOpen)
        {
            return;
        }

        await AskBeforeClosingAsync(question);
    }

    /// <summary>
    /// Esc asks the window to close, as its close button does. Returns false when the key is not
    /// the window's to act on: a question is open, and Esc belongs to that.
    /// </summary>
    /// <remarks>
    /// Window.Close does not raise the AppWindow's Closing event, so a key that called it would
    /// close past every question. This asks them itself.
    /// </remarks>
    private bool RequestCloseByEscape()
    {
        if (_isClosed || _isPromptOpen)
        {
            return false;
        }

        if (FocusOpenGifEditor())
        {
            return true;
        }

        var question = QuestionBeforeClosing(StudioCloseRequest.Escape);
        if (question == StudioCloseQuestion.None)
        {
            CloseWithoutAsking();
        }
        else
        {
            _ = AskBeforeClosingAsync(question);
        }

        return true;
    }

    /// <summary>Shows one question at a time: a window can hold only one dialog.</summary>
    private async Task<ContentDialogResult> ShowPromptAsync(ContentDialog dialog)
    {
        _isPromptOpen = true;
        try
        {
            dialog.XamlRoot = RootGrid.XamlRoot;
            dialog.RequestedTheme = RootGrid.RequestedTheme;
            return await dialog.ShowAsync();
        }
        finally
        {
            OnPromptClosed();
        }
    }

    /// <summary>
    /// A question has been answered. The keyboard focus that was asked for while it was open,
    /// and waited, is put where it belongs now.
    /// </summary>
    private void OnPromptClosed()
    {
        _isPromptOpen = false;
        PlaceFocusLater();
    }

    private async Task AskAboutRunningExportAsync()
    {
        var dialog = new ContentDialog
        {
            Title = AppText.Get("ProjectUIExportRunning"),
            Content = AppText.Get("ProjectUICloseExport"),
            PrimaryButtonText = AppText.Get("ProjectUIStopCloseButton"),
            CloseButtonText = AppText.Get("ProjectUIKeepExportingButton"),
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "StudioExportCloseDialog");

        void OnExportChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (_isClosed || ViewModel.IsExporting || !dialog.IsPrimaryButtonEnabled) return;

            // Keep the dialog and its keyboard focus, even if the export failed or was cancelled.
            dialog.Title = AppText.Get("ProjectUIExportEnded");
            dialog.Content = AppText.Get("ProjectUIEditsKept");
            dialog.CloseButtonText = AppText.Get("ProjectUIBack");
            dialog.IsPrimaryButtonEnabled = false;
            dialog.PrimaryButtonText = string.Empty;
        }

        ViewModel.PropertyChanged += OnExportChanged;
        try
        {
            if (await ShowPromptAsync(dialog) == ContentDialogResult.Primary && !_isClosed && ViewModel.IsExporting)
            {
                CloseWithoutAsking();
            }
        }
        finally
        {
            ViewModel.PropertyChanged -= OnExportChanged;
        }
    }

    /// <summary>
    /// The confirmation the other editors ask before Esc closes them, with Studio's words. The
    /// window closes only on its primary button.
    /// </summary>
    private async Task AskWhetherEscapeWasMeantAsync()
    {
        ViewModel.Pause();
        _isPromptOpen = true;
        bool confirmed;
        try
        {
            confirmed = await EditorEscapeConfirmation.ConfirmAsync(RootGrid, EditorEscapePrompt.CloseWithoutChanges, EditorEscapeSurface.Studio);
        }
        finally
        {
            OnPromptClosed();
        }

        // This question stands in only where closing asks nothing. Should closing have come to
        // need a question of its own while this one was open, the window stays.
        if (confirmed && !_isClosed && ViewModel.GetClosePrompt() == StudioClosePrompt.None)
        {
            CloseWithoutAsking();
        }
    }

    private async Task AskAboutProjectAsync(bool isSaved)
    {
        ViewModel.Pause();
        var dialog = new StudioClosePromptDialog(
            isSaved ? ViewModel.ClipName : null,
            offerCaptionlessExport: ViewModel.IsCaptionReviewRequired && ViewModel.CanExport);
        await ShowPromptAsync(dialog);
        if (_isClosed)
        {
            return;
        }

        switch (dialog.Choice)
        {
            case StudioClosePromptChoice.KeepAsDraft:
                CloseWithoutAsking();
                break;
            case StudioClosePromptChoice.Delete:
                _deleteOnClose = true;
                CloseWithoutAsking();
                break;
            case StudioClosePromptChoice.Save:
                await SaveAndCloseAsync();
                break;
            case StudioClosePromptChoice.DiscardChanges:
                ViewModel.DiscardChangesSinceProjectSave();
                CloseWithoutAsking();
                break;
            case StudioClosePromptChoice.ExportWithoutCaptions:
                // A movie-only export isn't a decision to save or discard the project. Leave
                // the editor open and require the same explicit options as the Export button.
                if (ViewModel.IsCaptionReviewRequired) await ViewModel.ExportAsync();
                break;
        }
    }

    /// <summary>Saves the project into its folder, and closes the window once that has worked.</summary>
    private async Task SaveAndCloseAsync()
    {
        string? projectFile;
        try
        {
            projectFile = ViewModel.SavedProjectFile;
        }
        catch (Exception ex)
        {
            Say(AppText.Format("ProjectUISaveError", ex.Message));
            return;
        }

        if (projectFile is null)
        {
            return;
        }

        _isSavingToClose = true;
        try
        {
            if (await ViewModel.SaveLinkedProjectAsync(projectFile) == StudioProjectFolderSaveOutcome.Saved && !_isClosed)
            {
                CloseWithoutAsking();
            }
        }
        finally
        {
            _isSavingToClose = false;
        }
    }

    private void OnClosed(object sender, WindowEventArgs args) => TearDown();

    /// <summary>Ends the editor, once. The window is closed, or about to be.</summary>
    private Task TearDown()
    {
        if (_teardown is { } started)
        {
            return started;
        }

        _isClosed = true;
        _kitLifetime?.Cancel();
        _handoff?.Cancel();
        _timeline.FrameActionRequested -= OnFrameActionRequested;
        _timeline.HighlightActionRequested -= OnHighlightActionRequested;
        ViewModel.DetachAnnotationClipboard();
        ViewModel.CanUseWindowClipboard = null;
        Closed -= OnClosed;
        Activated -= OnActivated;
        AppTitleBar.Loaded -= OnDecoratedControlLoaded;
        LoadingRing.Loaded -= OnDecoratedControlLoaded;
        ErrorBar.SizeChanged -= OnErrorBarSizeChanged;
        AppWindow.Closing -= OnAppWindowClosing;
        RootGrid.KeyDown -= OnRootKeyDown;
        RootGrid.PreviewKeyDown -= OnRootPreviewKeyDown;
        ViewModel.StateChanged -= OnStateChanged;
        ViewModel.Announced -= OnAnnounced;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.TimelineToggled -= OnTimelineToggled;
        ViewModel.OpenProjectRequested -= OnOpenProjectRequested;
        ViewModel.BackgroundImageRequested -= OnBackgroundImageRequested;
        ViewModel.SaveProjectRequested -= OnSaveProjectRequested;
        ViewModel.SaveProjectAsRequested -= OnSaveProjectAsRequested;
        ViewModel.ChooseExportFile = null;
        ViewModel.ChooseCaptionFile = null;
        ViewModel.ChooseCaptionExportFile = null;
        ViewModel.ConfirmFinishedCaptionUpgrade = null;
        ViewModel.ConfirmHighlightUpgrade = null;
        ViewModel.IsWindowInFront = null;
        ViewModel.ChooseExportOptions = null;
        ViewModel.ChooseExportWithoutCaptionsOptions = null;
        ViewModel.ChooseAudioExportOptions = null;
        ViewModel.ChooseAudioExportFile = null;
        _exportOptionsFlyout?.Hide();
        _exportOptionsAnswer?.TrySetResult(false);
        ViewModel.AddNarrationRequested -= OnAddNarration;
        ViewModel.AddMusicRequested -= OnAddMusic;
        ViewModel.AddImageOverlayRequested -= OnAddImageOverlay;
        ViewModel.AddVideoOverlayRequested -= OnAddVideoOverlay;
        _timeline.ClipStrip.AddRequested -= OnClipAddRequested;
        _timeline.ClipStrip.CanRecordSegment = null;
        DisconnectPlanPane();
        _clipsLifetime.Cancel();
        ViewModel.DeleteProjectRequested -= OnDeleteProjectRequested;
        ViewModel.ProjectSaved -= OnProjectSaved;
        ViewModel.ShowInLibraryRequested -= OnShowInLibraryRequested;
        DisconnectTakeNotice();

        _stylesFlyout.Dispose();
        _inspector.Detach();
        Bindings.StopTracking();
        WindowBindingsRelease.LetGo(this, Bindings);
        DetachPreviewView();
        var teardown = ViewModel.CloseAsync(_deleteOnClose);
        _teardown = teardown;
        _onClosed(this, teardown);
        return teardown;
    }
}
