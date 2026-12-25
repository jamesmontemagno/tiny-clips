using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.Controls.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Services;

namespace TinyClips.App.Views.Studio;

// The plan of a planned project: the pane beside the preview, what the canvas of a plan with
// nothing recorded yet offers, and Create plan from timeline. The pane edits the plan through the
// view model. The takes it asks for are recorded or brought in here, as the clip strip's are.
public sealed partial class StudioWindow
{
    private static readonly HashSet<string> PlanPropertyNames =
    [
        nameof(StudioViewModel.IsReady),
        nameof(StudioViewModel.IsEditable),
        nameof(StudioViewModel.IsPlanned),
        nameof(StudioViewModel.IsPlanOnly),
        nameof(StudioViewModel.CanAddClips),
        nameof(StudioViewModel.HasPlanTarget),
    ];

    private bool _wasPlanned;
    private bool _hasWidenedForPlan;

    // Prefer one pane when even the narrowest plan and the inspector would crowd the preview.
    private const double PreferredCanvasWidthDip = 480;

    // The width the user chose, which the pane has when the window has the room for it.
    private double _planPaneWidth = CaptureSettings.DefaultStudioPlanPaneWidth;

    private void ConnectPlanPane()
    {
        PlanPaneHost.Child = _planPane;
        _planPaneWidth = _settings.StudioPlanPaneWidth;
        PlanSplitter.ValueRequested += OnPlanSplitterValueRequested;
        PlanSplitter.Committed += OnPlanSplitterCommitted;
        EditorGrid.SizeChanged += OnPlanLayoutSizeChanged;
        InspectorHost.SizeChanged += OnPlanLayoutSizeChanged;
        ApplyPlanPaneWidth();
        _planPane.TakeRequested += OnPlanTakeRequested;
        _planPane.ChooseTemplateFile = ChooseTemplateFileAsync;
        _planPane.ChooseTemplateExportFile = ChooseTemplateExportFileAsync;
        _planPane.CanRecord = CanRecordSegment;
        _planPane.TryBeginPrompt = TryBeginPlanPrompt;
        _planPane.EndPrompt = OnPromptClosed;
    }

    private void DisconnectPlanPane()
    {
        PlanSplitter.ValueRequested -= OnPlanSplitterValueRequested;
        PlanSplitter.Committed -= OnPlanSplitterCommitted;
        EditorGrid.SizeChanged -= OnPlanLayoutSizeChanged;
        InspectorHost.SizeChanged -= OnPlanLayoutSizeChanged;
        _planPane.TakeRequested -= OnPlanTakeRequested;
        _planPane.Detach();
        _planPane.ChooseTemplateFile = null;
        _planPane.ChooseTemplateExportFile = null;
        _planPane.CanRecord = null;
        _planPane.TryBeginPrompt = null;
        _planPane.EndPrompt = null;
    }

    private bool CanRecordSegment() => !_isClosed && ViewModel.CanAddClips && _projects.CanRecordSegment;

    // Plan width

    private void OnPlanSplitterValueRequested(object? sender, double width)
    {
        _planPaneWidth = width;
        ApplyPlanPaneWidth();
    }

    private void OnPlanSplitterCommitted(object? sender, EventArgs e) => _settings.StudioPlanPaneWidth = _planPaneWidth;

    private void OnPlanLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (EditorGrid.Equals(sender) && e.NewSize.Width > 0 && e.NewSize.Width != e.PreviousSize.Width)
        {
            var narrow = e.NewSize.Width < CaptureSettings.MinStudioPlanPaneWidth + PlanDividerWidth
                + PreferredCanvasWidthDip + StudioViewModel.ExpandedInspectorWidth;
            if (!narrow) StudioFocus.Move(BothPanesToggleButton.FocusState, PlanToggleButton);
            var focused = RootGrid.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
            bool? focusInPlan = _planPane.HasFocus || PlanSplitter.Equals(focused) ? true
                : _inspector.AsPanelControl(focused) is not null ? false : null;
            ViewModel.SetNarrowPanes(narrow, focusInPlan);
        }
        ApplyPlanPaneWidth();
    }

    private double PlanDividerWidth => PlanSplitter.Width + PlanHost.BorderThickness.Right;

    /// <summary>
    /// Gives the pane the width the user chose, or the most the window can spare when that is more:
    /// what the inspector and a preview of a usable size leave. The chosen width is kept, so the
    /// pane is as wide as asked again when the window is.
    /// </summary>
    private void ApplyPlanPaneWidth()
    {
        var min = CaptureSettings.MinStudioPlanPaneWidth;
        var max = CaptureSettings.MaxStudioPlanPaneWidth;
        if (EditorGrid.ActualWidth > 0)
        {
            var previewWidth = ViewModel.OffersBothPanes && ViewModel.ShowBothPanes ? 320 : PreferredCanvasWidthDip;
            var room = EditorGrid.ActualWidth - InspectorHost.ActualWidth - previewWidth - PlanDividerWidth;
            max = Math.Clamp(room, min, max);
        }

        var width = Math.Clamp(_planPaneWidth, min, max);
        if (_planPane.Width != width)
        {
            _planPane.Width = width;
        }

        PlanSplitter.Update(min, max, width);
    }

    private bool TryBeginPlanPrompt()
    {
        if (_isClosed || _isPromptOpen)
        {
            return false;
        }

        _isPromptOpen = true;
        return true;
    }

    private void OnPlanPropertyChanged(string? propertyName)
    {
        if (propertyName == nameof(StudioViewModel.ShowBothPanes)) ApplyPlanPaneWidth();
        if (string.IsNullOrEmpty(propertyName) || PlanPropertyNames.Contains(propertyName))
        {
            UpdatePlan();
        }
    }

    /// <summary>
    /// Shows the plan when the project has one, and the canvas of a plan when there is nothing to
    /// preview yet. A project that has just become planned, by opening or by Create plan from
    /// timeline, shows its plan, on the segment to record next.
    /// </summary>
    private void UpdatePlan()
    {
        if (_isClosed)
        {
            return;
        }

        var isPlanned = ViewModel.IsPlanned;
        CanvasBorder.Visibility = ViewModel.IsPlanOnly ? Visibility.Collapsed : Visibility.Visible;
        PlanCanvasRecordButton.IsEnabled = CanRecordSegment();
        PlanCanvasImportButton.IsEnabled = ViewModel.CanAddClips;

        if (isPlanned == _wasPlanned)
        {
            return;
        }

        _wasPlanned = isPlanned;
        if (isPlanned)
        {
            ViewModel.IsPlanExpanded = true;
            _planPane.Refresh();
            ViewModel.SelectOpeningSegment();
            WidenForPlan();
        }
    }

    /// <summary>
    /// Makes room for the plan once, when the window is still the size it opened at: the plan is
    /// added to the width, and the window stays centred where it is, within its display.
    /// </summary>
    private void WidenForPlan()
    {
        if (_hasWidenedForPlan)
        {
            return;
        }

        _hasWidenedForPlan = true;
        if (AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored })
        {
            return;
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = AppWindowPlacement.GetScaleForWindow(hwnd);
        var current = AppWindow.Size;
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var openedWidth = Math.Min(AppWindowPlacement.DipToPixels(DefaultWidthDip, scale), workArea.Width);
        if (Math.Abs(current.Width - openedWidth) > 2)
        {
            // The user has sized the window already.
            return;
        }

        var planWidth = Math.Clamp(_planPaneWidth, CaptureSettings.MinStudioPlanPaneWidth, CaptureSettings.MaxStudioPlanPaneWidth) + PlanSplitter.Width;
        var width = Math.Min(workArea.Width, current.Width + AppWindowPlacement.DipToPixels(planWidth, scale));
        if (width <= current.Width)
        {
            return;
        }

        var position = AppWindow.Position;
        var bounds = AppWindowPlacement.ClampToWorkArea(
            workArea,
            position.X - ((width - current.Width) / 2),
            position.Y,
            width,
            current.Height);
        AppWindow.MoveAndResize(bounds);
    }

    private async void OnCreatePlanClick(object sender, RoutedEventArgs e)
    {
        if (!_isClosed && !_isPromptOpen && await ViewModel.CreatePlanFromTimelineAsync())
        {
            // The plan is shown by now. The keyboard goes to its segments, where the new plan is.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!_isClosed && _isActive && !_isPromptOpen)
                {
                    RootGrid.UpdateLayout();
                    _planPane.FocusSegments();
                }
            });
        }
    }

    // Focus

    /// <summary>
    /// Where the keyboard goes in a plan with nothing recorded yet, which has nothing to play: on
    /// the chosen segment, on Record for the next one when the plan is hidden, or on the plan's button.
    /// </summary>
    private bool FocusPlan()
    {
        RootGrid.UpdateLayout();
        return _planPane.FocusSegments()
            || (PlanCanvasRecordButton.IsEnabled && PlanCanvasRecordButton.Focus(FocusState.Programmatic))
            || PlanToggleButton.Focus(FocusState.Programmatic);
    }

    // Takes

    private void OnPlanTakeRequested(object? sender, StudioPlanTakeRequest request) =>
        _ = AddSegmentTakeAsync(request.SegmentId, request.Source);

    private void OnPlanCanvasRecordClick(object sender, RoutedEventArgs e) => RequestPlanTargetTake(StudioClipAddSource.Recording);

    private void OnPlanCanvasImportFilesClick(object sender, RoutedEventArgs e) => RequestPlanTargetTake(StudioClipAddSource.Files);

    private void OnPlanCanvasImportLibraryClick(object sender, RoutedEventArgs e) => RequestPlanTargetTake(StudioClipAddSource.Library);

    private void RequestPlanTargetTake(StudioClipAddSource source)
    {
        if (source == StudioClipAddSource.Recording && !CanRecordSegment())
        {
            return;
        }

        if (ViewModel.PlanTargetSegment is { } target)
        {
            _ = AddSegmentTakeAsync(target.Id, source);
        }
    }

    // Template files

    private async Task<string?> ChooseTemplateFileAsync()
    {
        if (_isClosed || _isPromptOpen)
        {
            return null;
        }

        _isPromptOpen = true;
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as Control;
        try
        {
            return await _projects.ChoosePlanTemplateFileAsync(this);
        }
        finally
        {
            _isPromptOpen = false;
            if (!_isClosed && _isActive)
            {
                focused?.Focus(FocusState.Programmatic);
            }
        }
    }

    private async Task<string?> ChooseTemplateExportFileAsync(string filename)
    {
        if (_isClosed || _isPromptOpen)
        {
            return null;
        }

        _isPromptOpen = true;
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as Control;
        try
        {
            return await _projects.ChoosePlanTemplateExportFileAsync(this, filename);
        }
        finally
        {
            _isPromptOpen = false;
            if (!_isClosed && _isActive)
            {
                focused?.Focus(FocusState.Programmatic);
            }
        }
    }
}
