using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.Infrastructure;
using TinyClips.App.RecordingSetup;
using TinyClips.Core.Capture;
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

    private bool _finishRequested;
    private string _stopHintText = "Stop from tray";
    private bool _closed;
    private bool _paused;
    private bool _hasSegmentCue;
    private readonly CameraTakeMonitor? _cameraMonitor;
    private readonly DispatcherQueueTimer? _cameraRestartCountdownTimer;
    private readonly int _cameraRestartCountdownSeconds;
    private int _cameraRestartCountdownRemaining;
    private readonly FloatingWindowDragger _dragger;

    public RecordingIndicatorWindow(
        string stopHint,
        CameraTakeMonitor? cameraMonitor = null,
        int cameraRestartCountdownSeconds = 0)
    {
        InitializeComponent();
        _cameraMonitor = cameraMonitor;
        WindowCaptureVisibility.Register(this, alwaysExcluded: cameraMonitor is not null);
        _cameraRestartCountdownSeconds = cameraMonitor is null ? 0 : Math.Max(0, cameraRestartCountdownSeconds);
        if (_cameraRestartCountdownSeconds > 0)
        {
            _cameraRestartCountdownTimer = DispatcherQueue.CreateTimer();
            _cameraRestartCountdownTimer.Interval = TimeSpan.FromSeconds(1);
            _cameraRestartCountdownTimer.Tick += OnCameraRestartCountdownTick;
        }
        if (cameraMonitor is not null)
        {
            CameraMonitorHost.Content = cameraMonitor;
            CameraMonitorHost.Visibility = Visibility.Visible;
            Grid.SetRowSpan(ControlsBar, 1);
            Grid.SetRow(ControlsBar, 1);
        }

        UpdateStopHint(stopHint);

        ConfigurePresenter();
        _dragger = new FloatingWindowDragger(AppWindow);
        Closed += OnClosed;
    }

    public Action? StopRequested { get; set; }
    public Action? PauseRequested { get; set; }
    public Action? ResumeRequested { get; set; }
    public Action? RestartRequested { get; set; }
    public Action? DiscardRequested { get; set; }
    public Action<bool>? SystemAudioMuteChanged { get; set; }
    public Action<bool>? MicrophoneMuteChanged { get; set; }

    private bool _systemAudioMuted;
    private bool _microphoneMuted;

    public void ShowNear()
    {
        ShowNear(null, null);
    }

    public void ShowNear(MonitorInfo? monitor, PixelRect? regionInVirtualDesktop)
    {
        PositionNearMonitorWorkArea(monitor, regionInVirtualDesktop);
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

    public void SetStopEnabled(bool enabled)
    {
        if (!enabled)
        {
            StopCameraRestartCountdown();
        }
        SetControlsEnabled(enabled && !_finishRequested && !IsCameraRestartCountdownRunning);
    }

    /// <summary>Says which plan segment is being recorded, such as "Segment 2 of 5 — Demo". Set before it is shown.</summary>
    public void SetSegmentCue(string? cue)
    {
        _hasSegmentCue = !string.IsNullOrWhiteSpace(cue);
        SegmentCueText.Text = _hasSegmentCue ? cue : string.Empty;
        SegmentCueText.Visibility = _hasSegmentCue ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(SegmentCueText, _hasSegmentCue ? cue : null);
        AutomationProperties.SetName(SegmentCueText, _hasSegmentCue ? $"Recording {cue}" : string.Empty);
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
        HotKeyText.Text = paused ? "Paused" : _stopHintText;
    }

    public void UpdateStopHint(string stopHint)
    {
        _stopHintText = string.IsNullOrWhiteSpace(stopHint)
            ? "Stop with button or tray"
            : $"Stop: {stopHint}";
        if (!_paused)
        {
            HotKeyText.Text = _stopHintText;
        }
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
        SystemAudioMuteChanged = null;
        MicrophoneMuteChanged = null;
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

    private void OnRestartClick(object sender, RoutedEventArgs e)
    {
        if (_finishRequested || IsCameraRestartCountdownRunning)
        {
            return;
        }
        if (_cameraMonitor is not null && _cameraRestartCountdownTimer is not null)
        {
            _cameraRestartCountdownRemaining = _cameraRestartCountdownSeconds;
            _cameraMonitor.ShowCountdown(_cameraRestartCountdownRemaining);
            SetControlsEnabled(false);
            DiscardButton.IsEnabled = true;
            PauseRequested?.Invoke();
            _cameraRestartCountdownTimer.Start();
            return;
        }

        CompleteWith(RestartRequested);
    }

    private void OnCameraRestartCountdownTick(DispatcherQueueTimer sender, object args)
    {
        if (--_cameraRestartCountdownRemaining <= 0)
        {
            CompleteWith(RestartRequested);
            return;
        }

        _cameraMonitor?.ShowCountdown(_cameraRestartCountdownRemaining);
    }

    internal bool IsCameraRestartCountdownRunning => _cameraRestartCountdownTimer?.IsRunning == true;

    private void StopCameraRestartCountdown()
    {
        _cameraRestartCountdownTimer?.Stop();
        _cameraMonitor?.HideCountdown();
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
        StopCameraRestartCountdown();
        SetControlsEnabled(false);
        StopRequested = null;
        PauseRequested = null;
        ResumeRequested = null;
        RestartRequested = null;
        DiscardRequested = null;
        SystemAudioMuteChanged = null;
        MicrophoneMuteChanged = null;
        callback?.Invoke();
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
    }

    private void UpdateAudioControlVisuals()
    {
        SystemAudioIcon.Glyph = _systemAudioMuted ? "\uE74F" : "\uE767";
        var systemAudioState = _systemAudioMuted ? "muted" : "recording";
        ToolTipService.SetToolTip(SystemAudioButton, $"System audio {systemAudioState}");
        AutomationProperties.SetName(SystemAudioButton, $"System audio {systemAudioState}");

        MicrophoneIcon.Glyph = _microphoneMuted ? "\uE74F" : "\uE720";
        var microphoneState = _microphoneMuted ? "muted" : "recording";
        ToolTipService.SetToolTip(MicrophoneButton, $"Microphone {microphoneState}");
        AutomationProperties.SetName(MicrophoneButton, $"Microphone {microphoneState}");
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

    private void PositionNearMonitorWorkArea(MonitorInfo? monitor, PixelRect? regionInVirtualDesktop)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var target = AppWindowPlacement.PrepareForTargetMonitor(AppWindow, hwnd, monitor);
        var work = target.WorkArea;
        var cameraTake = CameraMonitorHost.Content is CameraTakeMonitor;
        var width = AppWindowPlacement.DipToPixels(_hasSegmentCue || cameraTake ? SegmentWidthDip : WidthDip, target.Scale);
        var height = AppWindowPlacement.DipToPixels(HeightDip + (cameraTake ? 210 : 0), target.Scale);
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

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        if (_cameraRestartCountdownTimer is not null)
        {
            _cameraRestartCountdownTimer.Tick -= OnCameraRestartCountdownTick;
            _cameraRestartCountdownTimer.Stop();
        }
        _cameraMonitor?.Disconnect();
        StopRequested = null;
        PauseRequested = null;
        ResumeRequested = null;
        RestartRequested = null;
        DiscardRequested = null;
        SystemAudioMuteChanged = null;
        MicrophoneMuteChanged = null;
    }

}
