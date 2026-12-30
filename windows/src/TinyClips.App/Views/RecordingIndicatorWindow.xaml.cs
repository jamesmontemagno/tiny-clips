using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.Infrastructure;
using TinyClips.App.RecordingSetup;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace TinyClips.App;

/// <summary>
/// Small always-on-top panel shown while video or GIF recording is active.
/// </summary>
public sealed partial class RecordingIndicatorWindow : Window
{
    private const int WidthDip = 520;
    private const int SegmentWidthDip = 640;
    private const int HeightDip = 64;
    private const int TopOffsetDip = 24;
    private const int RegionOutsideOffsetDip = 12;
    private const int MarkMomentWidthDip = 64;
    private const int ActionLabelBudgetDip = 168;

    private bool _finishRequested;
    private string _stopHintText = string.Empty;
    private bool _closed;
    private bool _paused;
    private bool _hasSegmentCue;
    private bool _controlsEnabled = true;
    private bool _waitingToRecord;
    private bool _canMarkMoments;
    private readonly CameraTakeMonitor? _cameraMonitor;
    private DispatcherQueueTimer? _cameraCountdownTimer;
    private DispatcherQueueTimer? _clockTimer;
    private Action? _clockTick;
    private TaskCompletionSource<bool>? _cameraCountdown;
    private int _cameraCountdownRemaining;
    private readonly FloatingWindowDragger _dragger;
    private readonly nint _hwnd;
    private SubclassProc? _subclassProc;
    private MonitorInfo? _placementMonitor;
    private PixelRect? _placementRegion;
    private IReadOnlyList<MonitorInfo> _displayLayout = [];
    private bool _displayRefitQueued;

    public RecordingIndicatorWindow(string stopHint, CameraTakeMonitor? cameraMonitor = null)
    {
        InitializeComponent();
        RootGrid.RequestedTheme = App.Services.GetRequiredService<ICaptureSettings>().Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        _cameraMonitor = cameraMonitor;
        WindowCaptureVisibility.Register(this, alwaysExcluded: cameraMonitor is not null);
        if (cameraMonitor is not null)
        {
            CameraMonitorHost.Content = cameraMonitor;
            CameraMonitorHost.Visibility = Visibility.Visible;
            Grid.SetRowSpan(ControlsBar, 1);
            Grid.SetRow(ControlsBar, 1);
        }

        UpdateStopHint(stopHint);
        UpdateMarkToolTip();

        ConfigurePresenter();
        _dragger = new FloatingWindowDragger(AppWindow);
        _dragger.DragCompleted += OnDragCompleted;
        _hwnd = WindowNative.GetWindowHandle(this);
        _subclassProc = OnWindowMessage;
        if (!SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0))
        {
            _subclassProc = null;
        }

        Closed += OnClosed;
    }

    /// <summary>The panel's window, for leaving presses on it out of click rings.</summary>
    public nint Handle => _hwnd;

    public Action? StopRequested { get; set; }
    public Action? PauseRequested { get; set; }
    public Action? ResumeRequested { get; set; }
    public Action? RestartRequested { get; set; }
    public Action? DiscardRequested { get; set; }
    public Action? MarkMomentRequested { get; set; }
    public Action<bool>? SystemAudioMuteChanged { get; set; }
    public Action<bool>? MicrophoneMuteChanged { get; set; }

    /// <summary>
    /// Where the user last dragged these controls in this app session. Set before <see cref="ShowNear(MonitorInfo?, PixelRect?)"/>;
    /// when its display is gone, the controls use their usual place.
    /// </summary>
    public DraggedPanelPosition? RememberedPosition { get; set; }

    /// <summary>Raised when the user drags the panel somewhere new; never for moves the app makes.</summary>
    public Action<DraggedPanelPosition>? PositionDragged { get; set; }

    /// <summary>Raised after the panel moved itself because the displays changed while it was up.</summary>
    public Action? DisplayPlacementChanged { get; set; }

    private bool _systemAudioMuted;
    private bool _microphoneMuted;

    public void ShowNear()
    {
        ShowNear(null, null);
    }

    public void ShowNear(MonitorInfo? monitor, PixelRect? regionInVirtualDesktop)
    {
        _placementMonitor = monitor;
        _placementRegion = regionInVirtualDesktop;
        var monitors = GetMonitors();
        _displayLayout = monitors;
        Place(monitors, monitor, regionInVirtualDesktop);
        AppWindow.Show(false);

        // Exclude the floating panel from screen capture so it never appears in the
        // recorded video/GIF.
        var hwnd = WindowNative.GetWindowHandle(this);
    }

    public void MoveClearOfTeleprompter(AppWindow teleprompter)
    {
        AppWindowPlacement.MoveClearOfTeleprompter(AppWindow, WindowNative.GetWindowHandle(this), teleprompter);
    }

    public void UpdateElapsed(TimeSpan elapsed)
    {
        ElapsedText.Text = RecordingElapsedTime.Format(elapsed);
    }

    /// <summary>
    /// Runs <paramref name="tick"/> on this window's own dispatcher until <see cref="StopClock"/>
    /// or the window closes, so the elapsed time refreshes for as long as the panel is up.
    /// A failing tick is logged and the clock keeps running.
    /// </summary>
    public void StartClock(TimeSpan interval, Action tick)
    {
        StopClock();
        if (_closed)
        {
            return;
        }

        _clockTick = tick;
        _clockTimer = DispatcherQueue.CreateTimer();
        _clockTimer.Interval = interval;
        _clockTimer.IsRepeating = true;
        _clockTimer.Tick += OnClockTick;
        _clockTimer.Start();
    }

    public void StopClock()
    {
        if (_clockTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnClockTick;
        }

        _clockTimer = null;
        _clockTick = null;
    }

    /// <summary>Whether the clock is refreshing the elapsed time; for tests and diagnostics.</summary>
    internal bool IsClockRunning => _clockTimer?.IsRunning == true;

    private void OnClockTick(DispatcherQueueTimer sender, object args)
    {
        try
        {
            _clockTick?.Invoke();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Recording clock tick failed: {ex}");
            CaptureFlowTrace.Mark($"recording clock tick failed: {ex.GetType().Name}");
        }
    }

    /// <summary>Shows "3 s left" or "3 s to limit" beside the timer; null hides it.</summary>
    public void UpdateLimit(string? remaining)
    {
        LimitText.Visibility = remaining is null ? Visibility.Collapsed : Visibility.Visible;
        LimitText.Text = remaining ?? string.Empty;
        AutomationProperties.SetName(LimitText, remaining ?? string.Empty);
    }

    public void SetStopEnabled(bool enabled)
    {
        _controlsEnabled = enabled;
        if (!enabled)
        {
            StopCameraCountdown(completed: false);
        }
        UpdateControlsEnabled();
    }

    /// <summary>
    /// Shows that the camera take hasn't started recording yet: only Stop and Discard work, and the hint
    /// says to get ready. Clearing it brings back the controls of a recording.
    /// </summary>
    public void SetWaitingToRecord(bool waiting)
    {
        _waitingToRecord = waiting;
        UpdateHintText();
        UpdateControlsEnabled();
    }

    /// <summary>
    /// Counts down over the camera preview. Resolves true when it reaches zero, or false when the
    /// take ends first: it was discarded or stopped, or the window closed.
    /// </summary>
    public Task<bool> RunCameraCountdownAsync(int seconds)
    {
        if (_finishRequested || _closed)
        {
            return Task.FromResult(false);
        }

        if (_cameraMonitor is null || seconds <= 0)
        {
            return Task.FromResult(true);
        }

        StopCameraCountdown(completed: false);
        if (_cameraCountdownTimer is null)
        {
            _cameraCountdownTimer = DispatcherQueue.CreateTimer();
            _cameraCountdownTimer.Interval = TimeSpan.FromSeconds(1);
            _cameraCountdownTimer.Tick += OnCameraCountdownTick;
        }

        var countdown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _cameraCountdown = countdown;
        _cameraCountdownRemaining = seconds;
        _cameraMonitor.ShowCountdown(seconds);
        _cameraCountdownTimer.Start();
        return countdown.Task;
    }

    /// <summary>Says which plan segment is being recorded, such as "Segment 2 of 5 — Demo". Set before it is shown.</summary>
    public void SetSegmentCue(string? cue)
    {
        _hasSegmentCue = !string.IsNullOrWhiteSpace(cue);
        SegmentCueText.Text = _hasSegmentCue ? cue : string.Empty;
        SegmentCueText.Visibility = _hasSegmentCue && _cameraMonitor is null ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(SegmentCueText, _hasSegmentCue ? cue : null);
        var recordingCue = !string.IsNullOrWhiteSpace(cue) ? AppText.Format("SetupIndicatorCue", cue) : string.Empty;
        AutomationProperties.SetName(SegmentCueText, recordingCue);
        CameraSegmentCueText.Text = SegmentCueText.Text;
        CameraSegmentCueText.Visibility = _hasSegmentCue && _cameraMonitor is not null ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(CameraSegmentCueText, _hasSegmentCue ? cue : null);
        AutomationProperties.SetName(CameraSegmentCueText, recordingCue);
    }

    /// <summary>
    /// Offers Mark moment for a take that opens in Studio or the trimmer. The panel is left out of the
    /// recording first, even when Tiny Clips is included in captures, so its count is never
    /// recorded; when that fails, Mark moment is not offered. Returns whether it is offered.
    /// The panel widens about its center, or keeps the user's dragged spot, and stays inside the work area.
    /// </summary>
    public bool SetMarkMomentVisible(bool visible)
    {
        if (visible && !OverlayWindowHelpers.ExcludeFromCapture(_hwnd))
        {
            CaptureFlowTrace.Mark($"recording panel: Mark moment off, capture exclusion failed ({Marshal.GetLastWin32Error()})");
            visible = false;
        }

        if (_canMarkMoments == visible)
        {
            return visible;
        }

        _canMarkMoments = visible;
        MarkMomentButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ShowMomentCount(0);
        UpdateControlsEnabled();
        if (AppWindow.IsVisible && Content?.XamlRoot is { } root)
        {
            if (RememberedPosition is { } saved &&
                RecordingControlPlacement.FindMonitor(saved, GetMonitors()) is { } savedMonitor)
            {
                // Keep the dragged spot: a panel dragged while widened reopens exactly there.
                var (width, height) = PanelSize(savedMonitor.ScaleFactor);
                var placed = RecordingControlPlacement.Place(saved, savedMonitor, width, height);
                AppWindow.MoveAndResize(new RectInt32(placed.X, placed.Y, placed.Width, placed.Height));
                return visible;
            }

            var delta = (int)Math.Round(MarkMomentWidthDip * root.RasterizationScale) * (visible ? 1 : -1);
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            AppWindow.MoveAndResize(AppWindowPlacement.ClampToWorkArea(
                work, position.X - delta / 2, position.Y, size.Width + delta, size.Height));
        }

        return visible;
    }

    /// <summary>The panel's only visible confirmation: a count beside the flag. It never takes focus.</summary>
    public void ShowMomentCount(int count)
    {
        MarkMomentCount.Text = count > 0 ? count.ToString(System.Globalization.CultureInfo.CurrentCulture) : string.Empty;
        MarkMomentCount.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(MarkMomentButton, count == 0 ? string.Empty : AppText.Format("SetupIndicatorMarked", count));
    }

    /// <summary>Hides Restart for a recording that cannot start over in place. Set before it is shown.</summary>
    public void SetRestartVisible(bool visible)
    {
        RestartButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        PauseButton.Visibility = paused ? Visibility.Collapsed : Visibility.Visible;
        ResumeButton.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        UpdateHintText();
        UpdateControlsEnabled();
        UpdateMarkToolTip();
    }

    private void UpdateMarkToolTip()
    {
        ToolTipService.SetToolTip(MarkMomentButton, _paused ? AppText.Get("SetupMarkPaused") : AppText.Get("SetupMarkHelp"));
    }

    public void RestoreAfterFailedDiscard(bool paused)
    {
        _finishRequested = false;
        SetPaused(paused);
    }

    public void UpdateStopHint(string stopHint)
    {
        _stopHintText = string.IsNullOrWhiteSpace(stopHint)
            ? AppText.Get("SetupStopButtonOrTray")
            : AppText.Format("SetupIndicatorStopShortcut", stopHint);
        UpdateHintText();
    }

    private void UpdateHintText()
    {
        HotKeyText.Text = _waitingToRecord ? AppText.Get("SetupReady") : _paused ? AppText.Get("SetupPaused") : _stopHintText;
        ToolTipService.SetToolTip(HotKeyText, HotKeyText.Text);
    }

    public void ConfigureAudioControls(
        bool canMuteSystemAudio,
        bool systemAudioMuted,
        bool canMuteMicrophone,
        bool microphoneMuted)
    {
        SystemAudioButton.Visibility = canMuteSystemAudio ? Visibility.Visible : Visibility.Collapsed;
        MicrophoneButton.Visibility = canMuteMicrophone ? Visibility.Visible : Visibility.Collapsed;
        _systemAudioMuted = systemAudioMuted;
        _microphoneMuted = microphoneMuted;
        SystemAudioButton.IsChecked = systemAudioMuted;
        MicrophoneButton.IsChecked = microphoneMuted;
        UpdateAudioControlVisuals();
    }

    public void ClosePanel()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        StopRequested = null;
        PauseRequested = null;
        ResumeRequested = null;
        RestartRequested = null;
        DiscardRequested = null;
        MarkMomentRequested = null;
        SystemAudioMuteChanged = null;
        MicrophoneMuteChanged = null;
        PositionDragged = null;
        DisplayPlacementChanged = null;
        Close();
    }

    private void OnPauseClick(object sender, RoutedEventArgs e)
    {
        PauseRequested?.Invoke();
    }

    private void OnResumeClick(object sender, RoutedEventArgs e)
    {
        ResumeRequested?.Invoke();
    }

    private void OnMarkMomentClick(object sender, RoutedEventArgs e)
    {
        MarkMomentRequested?.Invoke();
    }

    private void OnRestartClick(object sender, RoutedEventArgs e)
    {
        CompleteWith(RestartRequested);
    }

    private void OnCameraCountdownTick(DispatcherQueueTimer sender, object args)
    {
        if (--_cameraCountdownRemaining <= 0)
        {
            StopCameraCountdown(completed: true);
            return;
        }

        _cameraMonitor?.ShowCountdown(_cameraCountdownRemaining);
    }

    private void StopCameraCountdown(bool completed)
    {
        _cameraCountdownTimer?.Stop();
        var countdown = _cameraCountdown;
        _cameraCountdown = null;
        if (countdown is not null)
        {
            _cameraMonitor?.HideCountdown();
            countdown.TrySetResult(completed);
        }
    }

    private void OnSystemAudioClick(object sender, RoutedEventArgs e)
    {
        _systemAudioMuted = SystemAudioButton.IsChecked == true;
        SystemAudioMuteChanged?.Invoke(_systemAudioMuted);
        UpdateAudioControlVisuals();
    }

    private void OnMicrophoneClick(object sender, RoutedEventArgs e)
    {
        _microphoneMuted = MicrophoneButton.IsChecked == true;
        MicrophoneMuteChanged?.Invoke(_microphoneMuted);
        UpdateAudioControlVisuals();
    }

    private void OnDiscardClick(object sender, RoutedEventArgs e)
    {
        CompleteWith(DiscardRequested);
    }

    private void OnStopClick(object sender, RoutedEventArgs e)
    {
        CompleteWith(StopRequested);
    }

    private void CompleteWith(Action? callback)
    {
        if (_finishRequested)
        {
            return;
        }

        _finishRequested = true;
        StopCameraCountdown(completed: false);
        SetControlsEnabled(false);
        // ClosePanel releases the callbacks. A failed discard may still need them.
        callback?.Invoke();
    }

    private void UpdateControlsEnabled()
    {
        var enabled = _controlsEnabled && !_finishRequested;
        SetControlsEnabled(enabled && !_waitingToRecord);
        if (_waitingToRecord)
        {
            DiscardButton.IsEnabled = enabled;
            StopButton.IsEnabled = enabled;
        }
    }

    private void SetControlsEnabled(bool enabled)
    {
        PauseButton.IsEnabled = enabled;
        ResumeButton.IsEnabled = enabled;
        RestartButton.IsEnabled = enabled;
        DiscardButton.IsEnabled = enabled;
        StopButton.IsEnabled = enabled;
        SystemAudioButton.IsEnabled = enabled;
        MicrophoneButton.IsEnabled = enabled;
        // Paused time is not in the video, so there is nothing to mark.
        MarkMomentButton.IsEnabled = enabled && !_paused;
    }

    private void UpdateAudioControlVisuals()
    {
        SystemAudioIcon.Glyph = _systemAudioMuted ? "\uE74F" : "\uE767";
        var systemAudioState = _systemAudioMuted ? AppText.Get("SetupSystemMuted") : AppText.Get("SetupSystemRecording");
        ToolTipService.SetToolTip(SystemAudioButton, systemAudioState);
        AutomationProperties.SetName(SystemAudioButton, systemAudioState);

        MicrophoneIcon.Glyph = _microphoneMuted ? "\uE74F" : "\uE720";
        var microphoneState = _microphoneMuted ? AppText.Get("SetupMicMuted") : AppText.Get("SetupMicRecording");
        ToolTipService.SetToolTip(MicrophoneButton, microphoneState);
        AutomationProperties.SetName(MicrophoneButton, microphoneState);
    }

    // Drag-anywhere support: pressing the Stop button is handled by the Button itself
    // (it marks the pointer event handled), so dragging only begins on the panel surface.
    // Delegates to FloatingWindowDragger which anchors movement to absolute cursor position.
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerPressed(sender, e);

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerMoved(sender, e);

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerReleased(sender, e);

    private void OnPointerCaptureEnded(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerCaptureEnded(sender, e);

    private void ConfigurePresenter()
    {
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);

        AppWindow.IsShownInSwitchers = false;
    }

    private static IReadOnlyList<MonitorInfo> GetMonitors() =>
        App.Services.GetRequiredService<IMonitorService>().GetMonitors();

    /// <summary>Uses the dragged spot when its display is still there, otherwise the usual place.</summary>
    private void Place(IReadOnlyList<MonitorInfo> monitors, MonitorInfo? monitor, PixelRect? regionInVirtualDesktop)
    {
        if (RememberedPosition is { } saved && RecordingControlPlacement.FindMonitor(saved, monitors) is { } savedMonitor)
        {
            var target = AppWindowPlacement.PrepareForTargetMonitor(AppWindow, _hwnd, savedMonitor);
            var (width, height) = PanelSize(target.Scale);
            var placed = RecordingControlPlacement.Place(saved, savedMonitor, width, height);
            AppWindow.MoveAndResize(new RectInt32(placed.X, placed.Y, placed.Width, placed.Height));
            return;
        }

        PositionNearMonitorWorkArea(monitor, regionInVirtualDesktop);
    }

    private void OnDragCompleted()
    {
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        var dragged = RecordingControlPlacement.CaptureDrag(
            new PixelRect(position.X, position.Y, size.Width, size.Height), GetMonitors());
        if (dragged is null)
        {
            return;
        }

        RememberedPosition = dragged;
        PositionDragged?.Invoke(dragged);
    }

    private void QueueDisplayRefit()
    {
        if (_displayRefitQueued || _closed)
        {
            return;
        }

        // Windows sends several of these per change; refit once they have all arrived.
        _displayRefitQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, RefitToDisplays);
    }

    /// <summary>
    /// Keeps the controls fully on screen when a display is added, removed, moved, rescaled, or its
    /// taskbar changes while they are up. This is not a drag, so nothing is remembered.
    /// </summary>
    private void RefitToDisplays()
    {
        _displayRefitQueued = false;
        if (_closed || !AppWindow.IsVisible)
        {
            return;
        }

        var monitors = GetMonitors();
        if (monitors.Count == 0 || RecordingControlPlacement.SameLayout(monitors, _displayLayout))
        {
            return;
        }

        _displayLayout = monitors;
        var shown = _placementMonitor;
        var monitor = shown is null
            ? null
            : monitors.FirstOrDefault(candidate =>
                string.Equals(candidate.DeviceName, shown.DeviceName, StringComparison.OrdinalIgnoreCase));
        // The recorded area is only where it was while its display has not moved or resized.
        if (monitor is null || shown is null ||
            monitor.X != shown.X || monitor.Y != shown.Y || monitor.Width != shown.Width || monitor.Height != shown.Height)
        {
            _placementRegion = null;
        }

        _placementMonitor = monitor;
        Place(monitors, monitor, _placementRegion);
        CaptureFlowTrace.Mark("recording panel: refit after display change");
        DisplayPlacementChanged?.Invoke();
    }

    private (int Width, int Height) PanelSize(double scale)
    {
        // Reserve the wider of Pause and Resume so switching states never moves the controls.
        var label = new TextBlock { FontFamily = PauseButton.FontFamily, FontSize = PauseButton.FontSize };
        double LabelWidth(Button button)
        {
            label.Text = button.Content as string ?? string.Empty;
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return label.DesiredSize.Width;
        }

        var labels = Math.Max(LabelWidth(PauseButton), LabelWidth(ResumeButton))
            + LabelWidth(RestartButton) + LabelWidth(DiscardButton) + LabelWidth(StopButton);
        var expansion = Math.Max(0, labels - ActionLabelBudgetDip);

        // The camera take adds its preview above the controls, so it is much taller.
        var cameraTake = CameraMonitorHost.Content is CameraTakeMonitor;
        var width = AppWindowPlacement.DipToPixels(
            (_hasSegmentCue || cameraTake ? SegmentWidthDip : WidthDip) + expansion + (_canMarkMoments ? MarkMomentWidthDip : 0), scale);
        var height = AppWindowPlacement.DipToPixels(HeightDip + (cameraTake ? 210 + (_hasSegmentCue ? 28 : 0) : 0), scale);
        return (width, height);
    }

    private void PositionNearMonitorWorkArea(MonitorInfo? monitor, PixelRect? regionInVirtualDesktop)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var target = AppWindowPlacement.PrepareForTargetMonitor(AppWindow, hwnd, monitor);
        var work = target.WorkArea;
        var (width, height) = PanelSize(target.Scale);
        var topOffset = AppWindowPlacement.DipToPixels(TopOffsetDip, target.Scale);
        var regionOutsideOffset = AppWindowPlacement.DipToPixels(RegionOutsideOffsetDip, target.Scale);
        var x = work.X + Math.Max(0, (work.Width - width) / 2);
        var y = work.Y + topOffset;

        if (regionInVirtualDesktop is { Width: > 0, Height: > 0 } region)
        {
            x = region.X + Math.Max(0, (region.Width - width) / 2);
            var preferredAbove = region.Y - height - regionOutsideOffset;
            var preferredBelow = region.Y + region.Height + regionOutsideOffset;
            if (preferredAbove >= work.Y)
            {
                y = preferredAbove;
            }
            else if (preferredBelow <= work.Y + Math.Max(0, work.Height - height))
            {
                y = preferredBelow;
            }
            else
            {
                y = region.Y + topOffset;
            }
        }

        AppWindow.MoveAndResize(AppWindowPlacement.ClampToWorkArea(work, x, y, width, height));
    }

    // -- Non-activating Mark moment -------------------------------------------

    private const uint WmMouseActivate = 0x0021;
    private const uint WmSettingChange = 0x001A;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmDpiChanged = 0x02E0;
    private const nint SpiSetWorkArea = 0x002F;
    private const nint MaNoActivate = 3;
    private const nuint SubclassId = 1;

    private delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data);

    /// <summary>
    /// A click on Mark moment leaves the app being recorded in front: the press does not
    /// activate the panel. Keyboard users who move to the panel still reach the button.
    /// Display, scale, and work-area changes refit the panel to the displays that remain.
    /// </summary>
    private nint OnWindowMessage(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == WmMouseActivate && IsPointerOverMarkMoment())
        {
            return MaNoActivate;
        }

        if (message is WmDisplayChange or WmDpiChanged || (message == WmSettingChange && wParam == SpiSetWorkArea))
        {
            QueueDisplayRefit();
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private bool IsPointerOverMarkMoment()
    {
        if (!_canMarkMoments || !MarkMomentButton.IsEnabled || Content?.XamlRoot is not { } root ||
            !GetCursorPos(out var cursor) || !ScreenToClient(_hwnd, ref cursor))
        {
            return false;
        }

        var scale = root.RasterizationScale;
        var bounds = MarkMomentButton.TransformToVisual(null)
            .TransformBounds(new Rect(0, 0, MarkMomentButton.ActualWidth, MarkMomentButton.ActualHeight));
        return bounds.Contains(new Point(cursor.X / scale, cursor.Y / scale));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint hwnd, ref NativePoint point);

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        if (_subclassProc is { } proc)
        {
            RemoveWindowSubclass(_hwnd, proc, SubclassId);
            _subclassProc = null;
        }
        StopClock();
        if (_cameraCountdownTimer is not null)
        {
            _cameraCountdownTimer.Tick -= OnCameraCountdownTick;
        }
        StopCameraCountdown(completed: false);
        _cameraMonitor?.Disconnect();
        StopRequested = null;
        PauseRequested = null;
        ResumeRequested = null;
        RestartRequested = null;
        DiscardRequested = null;
        MarkMomentRequested = null;
        SystemAudioMuteChanged = null;
        MicrophoneMuteChanged = null;
        PositionDragged = null;
        DisplayPlacementChanged = null;
    }

}
