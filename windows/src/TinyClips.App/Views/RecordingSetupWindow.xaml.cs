using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.RecordingSetup;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using WinRT.Interop;
using VirtualKey = Windows.System.VirtualKey;

namespace TinyClips.App;

public sealed record RecordingSetupResult(
    bool RecordSystemAudio,
    bool RecordMicrophone,
    string SelectedMicrophoneId,
    bool WebcamEnabled,
    string SelectedWebcamId,
    WebcamShape WebcamShape,
    WebcamSizePreset WebcamSizePreset,
    WebcamCornerPosition WebcamCornerPosition,
    double? WebcamCornerRadius,
    bool? ShowMouseClicks,
    GifTakeDuration GifDuration = GifTakeDuration.Manual,
    bool RecordStudioShortcuts = false);

/// <summary>
/// The plan segment a Studio recording is for: where it is in the plan, the devices it asks for
/// instead of the saved ones (null keeps those), and what it asks for that is not here.
/// </summary>
public sealed record RecordingSetupSegment(
    string Cue,
    bool? RecordSystemAudio,
    bool? RecordMicrophone,
    string? MicrophoneId,
    bool? WebcamEnabled,
    string? WebcamId,
    IReadOnlyList<string> Notices);

/// <summary>
/// Pre-recording setup panel shown after target selection and before countdown.
/// </summary>
/// <remarks>
/// This window owns placement (DPI-safe positioning near the capture target/monitor), drag
/// movement, key handling, completion/double-fire guarding, and top-level capture result
/// coordination. Device selection UI (microphone/webcam toggles, device pickers, and webcam
/// option flyouts) is delegated to <see cref="RecordingSetup.AudioDeviceControl"/> and
/// <see cref="RecordingSetup.WebcamOptionsControl"/>, which cache their flyout menu items so
/// ordinary selection changes update in place instead of rebuilding the flyouts. Permission
/// decisions (which need this window's close guard and cross-control coordination — e.g. enabling
/// the webcam also requests microphone access) stay here.
/// </remarks>
public sealed partial class RecordingSetupWindow : Window
{
    private const int TopOffsetDip = 24;
    private const int RegionOutsideOffsetDip = 12;

    private readonly TaskCompletionSource<RecordingSetupResult?> _result = new();
    private readonly CaptureType _captureType;
    private readonly IAudioDeviceService _audioDevices;
    private readonly IWebcamDeviceEnumerator _webcamDevices;
    private readonly IMediaDevicePermissionService _mediaPermissions;
    private readonly IWebcamCaptureService _previewCapture = new WebcamCaptureService();
    private readonly SemaphoreSlim _previewGate = new(1, 1);
    private CancellationTokenSource _previewCts = new();
    private readonly SemaphoreSlim _microphonePreviewGate = new(1, 1);
    private readonly DispatcherQueueTimer _microphonePreviewTimer;
    private MicrophoneInputMonitor? _microphonePreview;
    private string? _previewMicrophoneId;
    private bool _reopenDefaultMicrophonePreview;
    private int _microphonePreviewRevision;
    private bool _microphoneAccessDenied;

    private bool _completed;
    private bool _closed;
    private RecordingSetupResult? _pendingResult;
    private bool _suppressEvents;
    // Null when the panel doesn't offer the choice: a Studio recording keeps clicks as a layer
    // and never draws them into its video, so there is nothing to pick and nothing to save.
    private bool? _showMouseClicks;
    private readonly bool _isStudioRecording;
    private readonly RecordingSetupSegment? _segment;
    private readonly bool _cameraOnly;
    private readonly CameraTakeMonitor? _cameraMonitor;
    private Func<AppWindow?>? _getTeleprompterWindow;
    private bool _cameraDenied;
    private bool _microphonePermissionPending;
    private bool _webcamPermissionPending;
    private GifCapacity? _gifCapacity;
    private GifTakeDuration _gifDuration = GifTakeDuration.Manual;

    private readonly FloatingWindowDragger _dragger;

    private RecordingSetupWindow(
        CaptureType captureType,
        ICaptureSettings settings,
        IAudioDeviceService audioDevices,
        IWebcamDeviceEnumerator webcamDevices,
        IMediaDevicePermissionService mediaPermissions,
        bool isStudioRecording,
        string? windowAreaSummary,
        RecordingSetupSegment? segment,
        bool cameraOnly = false,
        bool hasScript = false)
    {
        InitializeComponent();
        RootGrid.RequestedTheme = settings.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        WindowCaptureVisibility.Register(this, alwaysExcluded: cameraOnly);

        _captureType = captureType;
        _audioDevices = audioDevices;
        _webcamDevices = webcamDevices;
        _mediaPermissions = mediaPermissions;
        _cameraOnly = cameraOnly && captureType == CaptureType.Video;
        _isStudioRecording = captureType == CaptureType.Video && (isStudioRecording || _cameraOnly);
        _showMouseClicks = _cameraOnly
            ? null
            : _isStudioRecording
                ? settings.StudioShowClickHighlights
                : settings.ShouldShowMouseClickVisuals(captureType);
        _segment = _isStudioRecording ? segment : null;

        _microphonePreviewTimer = DispatcherQueue.CreateTimer();
        _microphonePreviewTimer.Interval = TimeSpan.FromMilliseconds(100);
        _microphonePreviewTimer.Tick += OnMicrophonePreviewTick;
        AudioDevices.MicrophoneToggleRequested += OnMicrophoneToggleRequested;
        AudioDevices.MicrophoneSourceChanged += OnMicrophoneSourceChanged;
        WebcamOptions.WebcamToggleRequested += OnWebcamToggleRequested;
        WebcamOptions.PreviewSourceChanged += OnPreviewSourceChanged;
        AudioDevices.ReadinessChanged += OnSelectionReadinessChanged;
        WebcamOptions.ReadinessChanged += OnSelectionReadinessChanged;

        if (_cameraOnly)
        {
            CameraCard.Visibility = Visibility.Visible;
            CameraCard.Width = 460;
            CameraCue.Text = segment?.Cue ?? AppText.Get("DeviceSetupCameraTake");
            CameraScriptHint.Visibility = hasScript ? Visibility.Visible : Visibility.Collapsed;
            _cameraMonitor = new CameraTakeMonitor();
            CameraMonitorHost.Content = _cameraMonitor;
            Toolbar.Children.Remove(WebcamOptions);
            CameraDeviceHost.Content = WebcamOptions;
            Toolbar.Children.Remove(AudioDevices);
            CameraMicHost.Content = AudioDevices;
            ToolbarDivider.Visibility = Visibility.Collapsed;
            Toolbar.HorizontalAlignment = HorizontalAlignment.Right;
            CancelButton.Width = double.NaN;
            CancelButton.Padding = new Thickness(12, 0, 12, 0);
            CancelButton.Content = AppText.Get("GeneralCancel");

            // The camera and microphone are switched on once access is confirmed, so nothing
            // starts (or fails) before the person has agreed to it.
            AudioDevices.Initialize(false, false, _segment?.MicrophoneId ?? settings.SelectedMicrophoneId);
            WebcamOptions.Initialize(
                captureType,
                false,
                _segment?.WebcamId ?? settings.SelectedWebcamId,
                WebcamShape.Rectangle,
                WebcamSizePreset.Medium,
                settings.WebcamCornerPosition,
                null);
        }
        else
        {
            if (_captureType == CaptureType.Video)
            {
                RecordingSettingsButton.Visibility = Visibility.Visible;
                var settingsHint = _isStudioRecording
                    ? AppText.Get("DeviceSetupStudioSettingsHint")
                    : AppText.Get("DeviceSetupSettingsHint");
                ToolTipService.SetToolTip(RecordingSettingsButton, settingsHint);
                AutomationProperties.SetHelpText(RecordingSettingsButton, settingsHint);
                AudioDevices.UseMicrophoneMenu(MicrophoneMenu);
            }

            AudioDevices.Initialize(
                _segment?.RecordSystemAudio ?? settings.RecordAudio,
                _segment?.RecordMicrophone ?? settings.RecordMicrophone,
                _segment?.MicrophoneId ?? settings.SelectedMicrophoneId);
            WebcamOptions.Initialize(
                captureType,
                _segment?.WebcamEnabled ?? settings.WebcamEnabled,
                _segment?.WebcamId ?? settings.SelectedWebcamId,
                settings.WebcamShape,
                settings.WebcamSizePreset,
                settings.WebcamCornerPosition,
                settings.WebcamCornerRadius,
                RecordingSettings);
        }

        ConfigurePresenter();
        _dragger = new FloatingWindowDragger(AppWindow);
        _dragger.DragCompleted += OnDragCompleted;
        AppWindowPlacement.TrackRasterizationScale(this, RootGrid, scale => ResizeToContent(scale, refit: true));
        if (windowAreaSummary is not null)
        {
            WindowAreaSummary.Visibility = Visibility.Visible;
            WindowAreaSize.Text = windowAreaSummary;
        }
        ConfigureForCaptureType();
        UpdateMouseClicksVisual();
        UpdateStartButtonEnabled();

        Closed += OnClosed;
        Activated += OnSetupActivated;
    }

    /// <param name="isStudioRecording">
    /// The recording was started with Studio recording and opens in Tiny Clips Studio. The
    /// caller decides that; this panel only says so.
    /// </param>
    /// <param name="segment">The plan segment a Studio recording is for, if any.</param>
    /// <param name="gifCapacity">How long a GIF of this target can run; null when it couldn't be measured.</param>
    /// <param name="gifNotice">Why setup came back, such as a choice that no longer fits.</param>
    public static Task<RecordingSetupResult?> RunAsync(
        CaptureType captureType,
        ICaptureSettings settings,
        IAudioDeviceService audioDevices,
        IWebcamDeviceEnumerator webcamDevices,
        IMediaDevicePermissionService mediaPermissions,
        MonitorInfo? monitor,
        PixelRect? regionInVirtualDesktop,
        bool isStudioRecording = false,
        string? windowAreaSummary = null,
        RecordingSetupSegment? segment = null,
        GifCapacity? gifCapacity = null,
        string? gifNotice = null)
    {
        var window = new RecordingSetupWindow(
            captureType,
            settings,
            audioDevices,
            webcamDevices,
            mediaPermissions,
            isStudioRecording,
            windowAreaSummary,
            segment);
        window.ConfigureGifDuration(gifCapacity, gifNotice);
        window.ShowNear(monitor, regionInVirtualDesktop);
        CaptureFlowTrace.Mark("setup: panel shown");
        if (captureType == CaptureType.Video)
        {
            _ = window.LoadMicrophonesAsync();
            _ = window.LoadWebcamsAsync();
        }

        return window._result.Task;
    }

    /// <summary>
    /// Opens the panel for a camera-only take: the camera and microphone are what is recorded, there
    /// is no screen, and nothing starts until the person confirms. Resolves with the choices made,
    /// or null when they cancel (or <paramref name="cancellationToken"/> is canceled).
    /// </summary>
    public static Task<RecordingSetupResult?> RunCameraTakeAsync(
        ICaptureSettings settings,
        IAudioDeviceService audioDevices,
        IWebcamDeviceEnumerator webcamDevices,
        IMediaDevicePermissionService mediaPermissions,
        MonitorInfo? monitor,
        RecordingSetupSegment segment,
        bool hasScript,
        CancellationToken cancellationToken,
        Func<AppWindow?>? getTeleprompterWindow = null)
    {
        var window = new RecordingSetupWindow(
            CaptureType.Video,
            settings,
            audioDevices,
            webcamDevices,
            mediaPermissions,
            isStudioRecording: true,
            windowAreaSummary: null,
            segment,
            cameraOnly: true,
            hasScript: hasScript)
        {
            _getTeleprompterWindow = getTeleprompterWindow,
        };
        window.ShowNear(monitor, null);
        CaptureFlowTrace.Mark("setup: camera take panel shown");
        _ = window.LoadMicrophonesAsync();
        _ = window.LoadWebcamsAsync();
        _ = window.RequestCameraTakeAccessAsync();

        if (cancellationToken.CanBeCanceled)
        {
            var dispatcher = window.DispatcherQueue;
            var registration = cancellationToken.Register(() => dispatcher.TryEnqueue(() => window.Complete(null)));
            _ = window._result.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        }

        return window._result.Task;
    }

    /// <summary>Asks for camera access, then microphone access when the take wants sound, as soon as
    /// the panel opens: the camera is the point of this take, so there is nothing to wait for.</summary>
    private async Task RequestCameraTakeAccessAsync()
    {
        var wantMicrophone = _segment?.RecordMicrophone ?? true;
        _webcamPermissionPending = true;
        AudioDevices.IsMicrophoneToggleEnabled = false;
        UpdateStartButtonEnabled();
        try
        {
            var cameraAllowed = await _mediaPermissions.RequestCameraAccessAsync();
            if (_closed)
            {
                return;
            }

            var microphoneAllowed = wantMicrophone && await _mediaPermissions.RequestMicrophoneAccessAsync();
            if (_closed)
            {
                return;
            }

            _cameraDenied = !cameraAllowed;
            _microphoneAccessDenied = wantMicrophone && !microphoneAllowed;
            WebcamOptions.SetWebcamAllowed(cameraAllowed);
            AudioDevices.SetMicrophoneAllowed(microphoneAllowed);

            string? notice = null;
            if (!cameraAllowed)
            {
                _cameraMonitor?.HidePreview(AppText.Get("NoticeCameraAccessOff"));
                notice = AppText.Get("NoticeEnableWindowsCamera");
            }
            else if (wantMicrophone && !microphoneAllowed)
            {
                notice = AppText.Get("NoticeEnableWindowsMicrophone");
            }

            if (notice is not null)
            {
                CameraOnlyNotice.Text = notice;
                CameraOnlyNotice.Visibility = Visibility.Visible;
                ResizeToContent();
            }
        }
        finally
        {
            _webcamPermissionPending = false;
            if (!_closed)
            {
                AudioDevices.IsMicrophoneToggleEnabled = !_microphonePermissionPending;
                UpdateStartButtonEnabled();
                _ = RefreshMicrophonePreviewAsync();
            }
        }
    }

    private void ConfigureForCaptureType()
    {
        var isVideo = _captureType != CaptureType.Gif;
        AudioDevices.SetVisibleForVideo(isVideo);
        WebcamOptions.SetVisibleForVideo(isVideo);
        // Collapse the hosts too: an empty host still takes the toolbar's spacing on each side.
        AudioDevices.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        WebcamOptions.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        MouseClicksToggle.Visibility = _showMouseClicks is null ? Visibility.Collapsed : Visibility.Visible;
        if (_cameraOnly)
        {
            AudioDevices.SetSystemAudioVisible(false);
            WebcamOptions.ConfigureCameraOnly();
            AutomationProperties.SetHelpText(StartButton, AppText.Get("DeviceSetupCameraRecordHint"));
        }
        else if (_isStudioRecording)
        {
            // An ordinary recording shows nothing of this.
            StudioRecordingLabel.Visibility = Visibility.Visible;
            StudioShortcuts.Visibility = Visibility.Visible;

            // Read after the Record button's name, which changes with the devices being ready.
            AutomationProperties.SetHelpText(StartButton, AppText.Get("DeviceSetupStudioRecordHint"));
        }

        if (_segment is { } segment)
        {
            StudioRecordingText.Text = segment.Cue;
            AutomationProperties.SetName(StudioRecordingText, _cameraOnly
                ? AppText.Format("DeviceSetupCameraCue", segment.Cue)
                : AppText.Format("DeviceSetupStudioCue", segment.Cue));
            ToolTipService.SetToolTip(StudioRecordingLabel, AppText.Format("DeviceSetupSegmentTip", segment.Cue));
            AutomationProperties.SetHelpText(StartButton, AppText.Format("DeviceSetupSegmentRecordHint", segment.Cue));
        }

        if (_segment is { Notices.Count: > 0 } needsChoice)
        {
            var notices = string.Join(Environment.NewLine, needsChoice.Notices);
            SegmentNoticeText.Text = notices;
            SegmentNoticeButton.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(SegmentNoticeButton, notices);
            AutomationProperties.SetName(SegmentNoticeButton, AppText.Format("DeviceSetupSegmentNotices", notices));
        }
    }

    private async Task LoadMicrophonesAsync()
    {
        AudioDevices.SetMicrophoneLoading(true);
        try
        {
            var microphones = await Task.Run(() => _audioDevices.GetMicrophones());
            if (_closed)
            {
                return;
            }

            AudioDevices.SetMicrophones(microphones);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Microphone enumeration failed: {ex}");
            if (_closed)
            {
                return;
            }

            AudioDevices.SetMicrophones(Array.Empty<AudioInputDevice>());
        }
        finally
        {
            if (!_closed)
            {
                AudioDevices.SetMicrophoneLoading(false);
            }
        }
    }

    private async Task LoadWebcamsAsync()
    {
        WebcamOptions.SetWebcamsLoading(true);
        try
        {
            var webcams = await _webcamDevices.GetWebcamDevicesAsync();
            if (_closed)
            {
                return;
            }

            WebcamOptions.SetWebcams(webcams);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Webcam enumeration failed: {ex}");
            if (_closed)
            {
                return;
            }

            WebcamOptions.SetWebcams(Array.Empty<WebcamDeviceInfo>());
        }
        finally
        {
            if (!_closed)
            {
                WebcamOptions.SetWebcamsLoading(false);
            }
        }
    }

    // Where the user dragged the setup panel, kept until the app quits. The camera-only layout is a
    // different size, so it keeps its own spot.
    private static DraggedPanelPosition? _draggedScreenSetup;
    private static DraggedPanelPosition? _draggedCameraTakeSetup;

    private DraggedPanelPosition? DraggedPosition
    {
        get => _cameraOnly ? _draggedCameraTakeSetup : _draggedScreenSetup;
        set
        {
            if (_cameraOnly) _draggedCameraTakeSetup = value;
            else _draggedScreenSetup = value;
        }
    }

    private void ShowNear(MonitorInfo? monitor, PixelRect? regionInVirtualDesktop)
    {
        if (!TryPlaceAtDraggedPosition())
        {
            PositionNearMonitorWorkArea(monitor, regionInVirtualDesktop);
        }

        // Making room for the teleprompter is not a drag, so it is never remembered.
        MoveClearOfTeleprompter();
        Activate();
        RootGrid.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// Reopens where the user last dragged this panel, sized for that display's current scale and
    /// kept fully on it. False when there is no drag yet or that display is gone.
    /// </summary>
    private bool TryPlaceAtDraggedPosition()
    {
        if (DraggedPosition is not { } saved ||
            RecordingControlPlacement.FindMonitor(saved, GetMonitors()) is not { } monitor)
        {
            return false;
        }

        var hwnd = WindowNative.GetWindowHandle(this);
        var target = AppWindowPlacement.PrepareForTargetMonitor(AppWindow, hwnd, monitor);
        var (width, height) = MeasureInPixels(target.WorkArea, target.Scale);
        var placed = RecordingControlPlacement.Place(saved, monitor, width, height);
        AppWindow.MoveAndResize(new RectInt32(placed.X, placed.Y, placed.Width, placed.Height));
        return true;
    }

    private void RememberDraggedPosition()
    {
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        if (RecordingControlPlacement.CaptureDrag(
                new PixelRect(position.X, position.Y, size.Width, size.Height), GetMonitors()) is { } dragged)
        {
            DraggedPosition = dragged;
        }
    }

    private static IReadOnlyList<MonitorInfo> GetMonitors() =>
        App.Services.GetRequiredService<IMonitorService>().GetMonitors();

    private (int Width, int Height) MeasureInPixels(RectInt32 work, double scale)
    {
        if (_cameraOnly)
        {
            CameraCard.Width = Math.Min(CameraCard.Width, Math.Max(1, work.Width / scale - 28));
        }
        FitNoteToToolbar();
        RootGrid.UpdateLayout();
        RootGrid.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return (
            (int)Math.Ceiling(RootGrid.DesiredSize.Width * scale) + 2,
            (int)Math.Ceiling(RootGrid.DesiredSize.Height * scale) + 2);
    }

    private void MoveClearOfTeleprompter()
    {
        if (_getTeleprompterWindow?.Invoke() is { } teleprompter)
        {
            AppWindowPlacement.MoveClearOfTeleprompter(AppWindow, WindowNative.GetWindowHandle(this), teleprompter);
        }
    }

    private void PositionNearMonitorWorkArea(MonitorInfo? monitor, PixelRect? regionInVirtualDesktop)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var target = AppWindowPlacement.PrepareForTargetMonitor(AppWindow, hwnd, monitor);
        var work = target.WorkArea;
        var scale = target.Scale;
        var (width, height) = MeasureInPixels(work, scale);
        var topOffset = AppWindowPlacement.DipToPixels(TopOffsetDip, scale);
        var regionOutsideOffset = AppWindowPlacement.DipToPixels(RegionOutsideOffsetDip, scale);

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

    private void ConfigurePresenter()
    {
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
    }

    private async void OnMicrophoneToggleRequested(object? sender, EventArgs e)
    {
        if (_microphonePermissionPending)
        {
            return;
        }

        _microphonePermissionPending = true;
        AudioDevices.IsMicrophoneToggleEnabled = false;
        UpdateStartButtonEnabled();
        try
        {
            var allowed = await _mediaPermissions.RequestMicrophoneAccessAsync();
            if (!_closed)
            {
                _microphoneAccessDenied = !allowed;
                AudioDevices.SetMicrophoneAllowed(allowed);
            }
        }
        finally
        {
            _microphonePermissionPending = false;
            if (!_closed)
            {
                AudioDevices.IsMicrophoneToggleEnabled = !_webcamPermissionPending;
                UpdateStartButtonEnabled();
                _ = RefreshMicrophonePreviewAsync();
            }
        }
    }

    private void OnWebcamToggleRequested(object? sender, EventArgs e) => _ = HandleWebcamToggleRequestAsync();

    private async Task HandleWebcamToggleRequestAsync()
    {
        if (_webcamPermissionPending)
        {
            return;
        }

        _webcamPermissionPending = true;
        WebcamOptions.IsWebcamToggleEnabled = false;
        AudioDevices.IsMicrophoneToggleEnabled = false;
        UpdateStartButtonEnabled();
        try
        {
            var isCameraAllowed = await _mediaPermissions.RequestCameraAccessAsync();
            if (_closed)
            {
                return;
            }

            var isMicrophoneAllowed = await _mediaPermissions.RequestMicrophoneAccessAsync();
            if (_closed)
            {
                return;
            }

            WebcamOptions.SetWebcamAllowed(isCameraAllowed);
            _microphoneAccessDenied = !isMicrophoneAllowed;
            AudioDevices.SetMicrophoneAllowed(isMicrophoneAllowed);
        }
        finally
        {
            _webcamPermissionPending = false;
            if (!_closed)
            {
                WebcamOptions.IsWebcamToggleEnabled = true;
                AudioDevices.IsMicrophoneToggleEnabled = !_microphonePermissionPending;
                UpdateStartButtonEnabled();
                _ = RefreshMicrophonePreviewAsync();
            }
        }
    }

    private void OnMouseClicksToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        _showMouseClicks = MouseClicksToggle.IsChecked == true;
        UpdateMouseClicksVisual();
    }

    private void OnSelectionReadinessChanged(object? sender, EventArgs e)
    {
        UpdateStartButtonEnabled();
        _ = RefreshMicrophonePreviewAsync();
    }

    private void OnMicrophoneSourceChanged(object? sender, EventArgs e) => _ = RefreshMicrophonePreviewAsync();

    private void OnSetupActivated(object sender, WindowActivatedEventArgs args)
    {
        if (!_closed && args.WindowActivationState != WindowActivationState.Deactivated)
        {
            if (_mediaPermissions.HasMicrophoneAccess)
            {
                _microphoneAccessDenied = false;
            }
            // System default may have changed in Windows Settings; reopen so the meter follows
            // the endpoint recording will resolve.
            _reopenDefaultMicrophonePreview = true;
            _ = RefreshMicrophonePreviewAsync();
        }
    }

    private async Task RefreshMicrophonePreviewAsync()
    {
        var revision = ++_microphonePreviewRevision;
        await _microphonePreviewGate.WaitAsync();
        try
        {
            if (revision != _microphonePreviewRevision)
            {
                return;
            }

            var enabled = !_closed && !_completed && _captureType == CaptureType.Video
                && AudioDevices.RecordMicrophone && AudioDevices.IsMicrophoneSelectionReady
                && !_microphonePermissionPending && !_webcamPermissionPending;
            var deviceId = AudioDevices.SelectedMicrophoneId;
            var reopenDefault = _reopenDefaultMicrophonePreview && string.IsNullOrEmpty(deviceId);
            _reopenDefaultMicrophonePreview = false;
            if (enabled && !reopenDefault && _microphonePreview is not null && _previewMicrophoneId == deviceId
                && _mediaPermissions.HasMicrophoneAccess)
            {
                return;
            }

            _microphonePreviewTimer.Stop();
            var previous = _microphonePreview;
            _microphonePreview = null;
            _previewMicrophoneId = null;
            if (previous is not null)
            {
                await Task.Run(previous.Dispose);
            }

            if (!enabled || _closed || _completed || revision != _microphonePreviewRevision)
            {
                if (!_closed)
                {
                    ShowMicrophoneInputReading(_microphoneAccessDenied
                        ? new(0, AppText.Get("NoticeWindowsMicrophoneOff"), true)
                        : null);
                }
                return;
            }

            ShowMicrophoneInputReading(new(0, AppText.Get("DeviceSetupMicStarting")));
            if (!_mediaPermissions.HasMicrophoneAccess)
            {
                var allowed = await _mediaPermissions.RequestMicrophoneAccessAsync();
                if (_closed || _completed || revision != _microphonePreviewRevision)
                {
                    return;
                }
                if (!allowed)
                {
                    _microphoneAccessDenied = true;
                    ShowMicrophoneInputReading(new(0, AppText.Get("NoticeWindowsMicrophoneOff"), true));
                    return;
                }
            }
            _microphoneAccessDenied = false;

            var monitor = new MicrophoneInputMonitor(deviceId);
            try
            {
                await Task.Run(monitor.Start);
            }
            catch
            {
                monitor.Dispose();
                throw;
            }
            if (_closed || _completed || revision != _microphonePreviewRevision)
            {
                await Task.Run(monitor.Dispose);
                return;
            }

            _microphonePreview = monitor;
            _previewMicrophoneId = deviceId;
            _microphonePreviewTimer.Start();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Microphone preview failed: {ex}");
            if (!_closed && !_completed && revision == _microphonePreviewRevision)
            {
                ShowMicrophoneInputReading(new(0, AppText.Get("NoticeMicrophonePreviewFailed"), true));
            }
        }
        finally
        {
            _microphonePreviewGate.Release();
        }
    }

    private void OnMicrophonePreviewTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_closed && !_completed && _microphonePreview is { } monitor)
        {
            var reading = monitor.Read();
            // The Core monitor reports invariant status text, not resource keys.
            var status = reading.Status switch
            {
                "Starting microphone…" => AppText.Get("DeviceSetupMicStarting"),
                "Listening" => AppText.Get("DeviceSetupListening"),
                "No input detected" => AppText.Get("DeviceSetupNoInput"),
                "Microphone unavailable. Check its connection or choose another input." => AppText.Get("DeviceSetupMicDisconnected"),
                "Microphone data couldn't be read. Choose another input." => AppText.Get("DeviceSetupMicReadError"),
                _ => reading.Status,
            };
            ShowMicrophoneInputReading(reading with { Status = status });
            if (reading.Failed)
            {
                Debug.WriteLine($"Microphone preview failed: {reading.Status}");
                _microphonePreviewTimer.Stop();
                _ = ReleaseFailedMicrophonePreviewAsync(monitor);
            }
        }
    }

    private async Task ReleaseFailedMicrophonePreviewAsync(MicrophoneInputMonitor monitor)
    {
        await _microphonePreviewGate.WaitAsync();
        try
        {
            if (ReferenceEquals(_microphonePreview, monitor))
            {
                _microphonePreview = null;
                _previewMicrophoneId = null;
                await Task.Run(monitor.Dispose);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Microphone preview cleanup failed: {ex}");
            if (!_closed)
            {
                ShowMicrophoneInputReading(new(0, AppText.Get("NoticeMicrophonePreviewStopFailed"), true));
            }
        }
        finally
        {
            _microphonePreviewGate.Release();
        }
    }

    private void OnPreviewSourceChanged(object? sender, EventArgs e) => _ = RefreshSetupPreviewAsync();

    private void ShowMicrophoneInputReading(MicrophoneInputReading? reading)
    {
        if (AudioDevices.ShowMicrophoneInput(reading) && !_closed)
        {
            ResizeToContent();
        }
    }

    private async Task RefreshSetupPreviewAsync()
    {
        if (_cameraMonitor is not null && !_cameraDenied)
        {
            _cameraMonitor.HidePreview(AppText.Get("DeviceSetupCameraWaiting.Text"));
        }
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _previewCts, cancellation);
        previous.Cancel();
        previous.Dispose();

        await _previewGate.WaitAsync();
        try
        {
            if (_previewCapture.IsRunning)
            {
                await _previewCapture.StopAsync();
            }

            if (_closed || cancellation.IsCancellationRequested ||
                !WebcamOptions.WebcamEnabled ||
                !WebcamOptions.IsWebcamSelectionReady)
            {
                if (!_closed)
                {
                    WebcamOptions.HidePreview();
                    ResizeToContent();
                }
                return;
            }

            // Avoid starting MediaCapture after a setup panel that was immediately dismissed.
            await Task.Delay(150, cancellation.Token);
            _previewCapture.SetPreserveSourceAspect(_cameraOnly);
            await _previewCapture.StartAsync(
                WebcamOptions.SelectedWebcamId,
                ResolvePreviewSize(WebcamOptions.WebcamSizePreset),
                cancellation.Token);

            if (_closed || cancellation.IsCancellationRequested)
            {
                await _previewCapture.StopAsync();
                return;
            }

            if (_cameraMonitor is { } cameraMonitor)
            {
                cameraMonitor.ShowPreview(_previewCapture);
            }
            else
            {
                WebcamOptions.ShowPreview(_previewCapture);
            }
            ResizeToContent();
        }
        catch (OperationCanceledException)
        {
            // A newer selection or window dismissal superseded this start.
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Webcam setup preview failed: {ex}");
            if (!_closed)
            {
                _cameraMonitor?.HidePreview(AppText.Get("NoticeCameraPreviewUnavailable"));
                WebcamOptions.HidePreview();
                ResizeToContent();
            }
        }
        finally
        {
            _previewGate.Release();
        }
    }

    private static BitmapSize ResolvePreviewSize(WebcamSizePreset preset) => preset switch
    {
        WebcamSizePreset.Small => new BitmapSize { Width = 640, Height = 360 },
        WebcamSizePreset.Large => new BitmapSize { Width = 1280, Height = 720 },
        _ => new BitmapSize { Width = 960, Height = 540 },
    };

    /// <summary>
    /// Wraps the GIF duration note to the toolbar's own width so a long capacity notice never
    /// widens the panel and leaves a gap after Cancel.
    /// </summary>
    private void FitNoteToToolbar()
    {
        if (GifDurationNote.Visibility != Visibility.Visible)
        {
            return;
        }

        Toolbar.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        GifDurationNote.MaxWidth = Math.Max(160, Toolbar.DesiredSize.Width - GifDurationNote.Margin.Left);
    }

    private void OnDragCompleted()
    {
        ResizeToContent(refit: true, avoidTeleprompter: false);
        RememberDraggedPosition();
        MoveClearOfTeleprompter();
    }

    private void ResizeToContent(double? rasterizationScale = null, bool refit = false, bool avoidTeleprompter = true)
    {
        var scale = rasterizationScale ?? AppWindowPlacement.GetScaleForWindow(WindowNative.GetWindowHandle(this));
        var work = (_cameraOnly || refit)
            ? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea
            : default;
        if (_cameraOnly && refit)
        {
            CameraCard.Width = Math.Min(460, Math.Max(1, work.Width / scale - 28));
        }

        FitNoteToToolbar();
        RootGrid.UpdateLayout();
        RootGrid.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = (int)Math.Ceiling(RootGrid.DesiredSize.Width * scale) + 2;
        var height = (int)Math.Ceiling(RootGrid.DesiredSize.Height * scale) + 2;
        if (refit && _dragger.IsDragging)
        {
            _dragger.ResizeDuringDrag(width, height);
        }
        else if ((_cameraOnly || refit) && !_dragger.IsDragging)
        {
            var position = AppWindow.Position;
            AppWindow.MoveAndResize(AppWindowPlacement.ClampToWorkArea(work, position.X, position.Y, width, height));
            if (avoidTeleprompter)
            {
                MoveClearOfTeleprompter();
            }
        }
        else
        {
            AppWindow.Resize(new SizeInt32(width, height));
        }
    }

    /// <summary>
    /// GIF setup gates only on the chosen duration fitting the measured target (its device
    /// controls are hidden and forced off in <see cref="OnStart"/>). For video, Start stays
    /// disabled only while an *enabled* audio or webcam source's selection is still
    /// unresolved/loading — a disabled source never blocks Start.
    /// </summary>
    private bool IsReadyToStart =>
        _captureType == CaptureType.Gif
            ? _gifCapacity?.Fits(_gifDuration) == true
            : !_microphonePermissionPending
            && !_webcamPermissionPending
            && AudioDevices.IsMicrophoneSelectionReady
            && WebcamOptions.IsWebcamSelectionReady
            && (!_cameraOnly || WebcamOptions.WebcamEnabled);

    private void UpdateStartButtonEnabled()
    {
        var isReady = IsReadyToStart;
        StartButton.IsEnabled = isReady;

        if (isReady)
        {
            ToolTipService.SetToolTip(
                StartButton,
                _cameraOnly
                    ? AppText.Get("DeviceSetupStartCameraTip")
                    : _isStudioRecording
                        ? AppText.Get("DeviceSetupStartStudioTip")
                        : AppText.Get("DeviceSetupStartTip"));
            AutomationProperties.SetName(StartButton, AppText.Get("DeviceSetupStart"));
        }
        else
        {
            var reason = _captureType == CaptureType.Gif
                ? AppText.Get("DeviceSetupStartGifUnavailable")
                : _cameraOnly && _cameraDenied
                ? AppText.Get("NoticeStartCameraOff")
                : AppText.Get("NoticeWaitingForDevices");
            ToolTipService.SetToolTip(StartButton, reason);
            AutomationProperties.SetName(StartButton, reason);
        }
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        // Defensive: keeps Enter (see OnKeyDown) from bypassing a disabled Start button if
        // readiness changed in the same tick a key/click was already in flight.
        if (!IsReadyToStart)
        {
            return;
        }

        Complete(new RecordingSetupResult(
            _captureType == CaptureType.Video && AudioDevices.RecordSystemAudio,
            _captureType == CaptureType.Video && AudioDevices.RecordMicrophone,
            AudioDevices.SelectedMicrophoneId,
            _captureType == CaptureType.Video && WebcamOptions.WebcamEnabled,
            WebcamOptions.SelectedWebcamId,
            WebcamOptions.WebcamShape,
            WebcamOptions.WebcamSizePreset,
            WebcamOptions.WebcamCornerPosition,
            WebcamOptions.WebcamCornerRadiusOrNull,
            _showMouseClicks,
            _gifDuration,
            _isStudioRecording && !_cameraOnly && StudioShortcuts.IsChecked == true));
    }

    /// <summary>
    /// Fills the GIF Duration menu from the measured capacity. Choices that don't fit are
    /// disabled, and the reason is shown under the toolbar rather than only on hover.
    /// </summary>
    private void ConfigureGifDuration(GifCapacity? capacity, string? notice)
    {
        if (_captureType != CaptureType.Gif)
        {
            return;
        }

        _gifCapacity = capacity;
        GifDurationButton.Visibility = Visibility.Visible;
        GifManualItem.Text = capacity is { CanRecord: true }
            ? AppText.Format("DeviceSetupManualLimit", GifSeconds(capacity.ManualLimitSeconds))
            : AppText.Get("DeviceSetupManual");
        ConfigureGifPreset(GifFiveItem, GifTakeDuration.FiveSeconds);
        ConfigureGifPreset(GifTenItem, GifTakeDuration.TenSeconds);

        string? note;
        if (capacity is null)
        {
            note = AppText.Get("DeviceSetupGifMeasureFailed");
        }
        else
        {
            note = GifUnavailableReason(capacity, GifTakeDuration.FiveSeconds)
                ?? GifUnavailableReason(capacity, GifTakeDuration.TenSeconds);
        }

        if (notice is not null)
        {
            // A retry may carry the Core reason for the previous choice.
            if (notice == "The selected target changed and couldn't be measured.")
            {
                notice = AppText.Get("DeviceSetupGifTargetChanged");
            }
            else if (capacity is not null)
            {
                if (notice == capacity.UnavailableReason(GifTakeDuration.FiveSeconds))
                    notice = GifUnavailableReason(capacity, GifTakeDuration.FiveSeconds) ?? notice;
                else if (notice == capacity.UnavailableReason(GifTakeDuration.TenSeconds))
                    notice = GifUnavailableReason(capacity, GifTakeDuration.TenSeconds) ?? notice;
            }

            note = note is null || note == notice ? notice : AppText.Format("DeviceSetupGifNotes", notice, note);
        }

        GifDurationNote.Text = note ?? string.Empty;
        GifDurationNote.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
        SelectGifDuration(GifTakeDuration.Manual);
    }

    private static string GifSeconds(double seconds) => seconds is > 0 and < 1
        ? AppText.Get("DeviceSetupSubsecond")
        : AppText.Format("DeviceSetupSeconds", Math.Floor(Math.Max(0, seconds)));

    private static string SpokenManualLimit(double seconds) => seconds < 1
        ? AppText.Get("DeviceSetupManualSubsecondSpoken")
        : AppText.Format("DeviceSetupManualLimitSpoken", AppText.Count("DeviceSetupSecondsSpoken", Math.Floor(seconds)));

    private static string? GifUnavailableReason(GifCapacity? capacity, GifTakeDuration duration)
    {
        if (capacity is null || capacity.Fits(duration))
        {
            return null;
        }

        return capacity.CanRecord && duration.Seconds() is { } seconds
            ? AppText.Format("DeviceSetupGifLimit", GifSeconds(capacity.ManualLimitSeconds), capacity.FramesPerSecond, GifSeconds(seconds))
            : AppText.Get("DeviceSetupGifTooLarge");
    }

    private void ConfigureGifPreset(RadioMenuFlyoutItem item, GifTakeDuration duration)
    {
        var reason = GifUnavailableReason(_gifCapacity, duration);
        var available = _gifCapacity?.Fits(duration) == true;
        var label = GifSeconds(duration.Seconds() ?? 0);
        item.IsEnabled = available;
        item.Text = available ? label : AppText.Format("DeviceSetupGifUnavailable", label);
        AutomationProperties.SetHelpText(item, available ? AppText.Format("DeviceSetupGifPresetHint", label) : reason ?? string.Empty);
        ToolTipService.SetToolTip(item, available ? null : reason);
    }

    private void OnGifDurationClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<GifTakeDuration>(tag, out var duration))
        {
            SelectGifDuration(duration);
            ResizeToContent();
        }
    }

    private void SelectGifDuration(GifTakeDuration duration)
    {
        _gifDuration = duration;
        GifManualItem.IsChecked = duration == GifTakeDuration.Manual;
        GifFiveItem.IsChecked = duration == GifTakeDuration.FiveSeconds;
        GifTenItem.IsChecked = duration == GifTakeDuration.TenSeconds;
        var seconds = duration.Seconds();
        GifDurationText.Text = seconds.HasValue ? GifSeconds(seconds.Value) : GifManualItem.Text;
        var detail = seconds.HasValue
            ? AppText.Count("DeviceSetupSecondsSpoken", seconds.Value)
            : _gifCapacity is { CanRecord: true } capacity
                ? SpokenManualLimit(capacity.ManualLimitSeconds)
                : AppText.Get("DeviceSetupManual");
        AutomationProperties.SetName(GifDurationButton, AppText.Format("DeviceSetupGifDuration", detail));
        UpdateStartButtonEnabled();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Complete(null);

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (RecordingSettings.IsOpen || GifDurationMenu.IsOpen ||
            (e.Key == VirtualKey.Enter && e.OriginalSource is DropDownButton))
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Enter when !_cameraOnly || ReferenceEquals(e.OriginalSource, RootGrid):
                OnStart(sender, e);
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                Complete(null);
                e.Handled = true;
                break;
        }
    }

    private void Complete(RecordingSetupResult? result)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        _pendingResult = result;
        ClosePanel();
    }

    private void ClosePanel()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        Close();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        ++_microphonePreviewRevision;
        _microphonePreviewTimer.Stop();
        _microphonePreviewTimer.Tick -= OnMicrophonePreviewTick;
        Activated -= OnSetupActivated;
        AudioDevices.MicrophoneToggleRequested -= OnMicrophoneToggleRequested;
        AudioDevices.MicrophoneSourceChanged -= OnMicrophoneSourceChanged;
        WebcamOptions.WebcamToggleRequested -= OnWebcamToggleRequested;
        WebcamOptions.PreviewSourceChanged -= OnPreviewSourceChanged;
        AudioDevices.ReadinessChanged -= OnSelectionReadinessChanged;
        WebcamOptions.ReadinessChanged -= OnSelectionReadinessChanged;
        _previewCts.Cancel();
        _cameraMonitor?.Disconnect();
        WebcamOptions.HidePreview();
        if (!_completed)
        {
            _completed = true;
        }

        _ = CompleteAfterPreviewCleanupAsync();
    }

    private async Task CompleteAfterPreviewCleanupAsync()
    {
        try
        {
            await _microphonePreviewGate.WaitAsync();
            try
            {
                var microphone = _microphonePreview;
                _microphonePreview = null;
                if (microphone is not null)
                {
                    await Task.Run(microphone.Dispose);
                }
            }
            finally
            {
                _microphonePreviewGate.Release();
            }

            await _previewGate.WaitAsync();
            try
            {
                await _previewCapture.DisposeAsync();
            }
            finally
            {
                _previewGate.Release();
            }

            _previewCts.Dispose();
            _result.TrySetResult(_pendingResult);
        }
        catch (Exception ex)
        {
            _result.TrySetException(ex);
        }
    }

    private void UpdateMouseClicksVisual()
    {
        if (_showMouseClicks is not { } showMouseClicks)
        {
            return;
        }

        _suppressEvents = true;
        try
        {
            MouseClicksToggle.IsChecked = showMouseClicks;
        }
        finally
        {
            _suppressEvents = false;
        }

        var label = _isStudioRecording
            ? (showMouseClicks ? AppText.Get("DeviceSetupStudioClicksOn") : AppText.Get("DeviceSetupStudioClicksOff"))
            : (showMouseClicks ? AppText.Get("DeviceSetupClicksOn") : AppText.Get("DeviceSetupClicksOff"));
        ToolTipService.SetToolTip(MouseClicksToggle, label);
        AutomationProperties.SetName(MouseClicksToggle, label);
    }

    // Drag-anywhere support: interactive controls mark pointer events handled; dragging
    // only begins on the setup panel background.
    // Delegates to FloatingWindowDragger which anchors movement to absolute cursor position.
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerPressed(sender, e);

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerMoved(sender, e);

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerReleased(sender, e);

    private void OnPointerCaptureEnded(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerCaptureEnded(sender, e);
}
