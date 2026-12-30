using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Extensions.DependencyInjection;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.Graphics;
using Windows.System;

namespace TinyClips.App;

/// <summary>The user's choice from the capture picker bar.</summary>
public sealed record CapturePickerResult(CapturePickerMode Mode, bool CountdownEnabled, int CountdownDuration, double VideoTimeLimitMinutes);

/// <summary>
/// A floating, borderless picker bar shown near the top of the primary display when a
/// capture starts. Lets the user choose Region / Screen / Window and a countdown, with
/// R / S / W / Esc keyboard shortcuts — mirroring the macOS CapturePickerPanel.
/// </summary>
public sealed partial class CapturePickerWindow : Window
{
    private static readonly int[] CountdownOptions = { 1, 2, 3, 5, 10 };
    private static readonly int[] LimitOptions = { 0, 1, 2, 5, 10, 15, 30 };
    private const int CornerRadiusDip = 8;

    // A single hidden instance is kept alive between captures: creating a WinUI window with an
    // acrylic backdrop costs 100-250 ms, which used to be paid on every hotkey press.
    private static CapturePickerWindow? _pooled;
    private static CapturePickerWindow? _active;

    // Where the user dragged the picker, kept until the app quits. Screenshots and recordings keep
    // separate spots, as on macOS.
    private static DraggedPanelPosition? _draggedScreenshotPicker;
    private static DraggedPanelPosition? _draggedRecordingPicker;
    private bool _isScreenshotPicker;

    private TaskCompletionSource<CapturePickerResult?> _result = new();
    private bool _countdownEnabled;
    private int _countdownDuration;
    private double _videoTimeLimitMinutes;
    private bool _completed;
    private bool _isShowing;
    private bool _pendingRegionApply;
    private int _windowWidth;
    private int _windowHeight;
    private double _windowScale = 1.0;
    private readonly MenuFlyoutSeparator _freezeBeforeSelectingSeparator = new();
    private readonly ToggleMenuFlyoutItem _freezeBeforeSelectingItem = new()
    {
        Text = AppText.Get("PickerFreeze"),
    };

    private readonly FloatingWindowDragger _dragger;

    private CapturePickerWindow()
    {
        InitializeComponent();
        Title = AppText.Get("PickerCaptureWindow.Title");
        WindowCaptureVisibility.Register(this);

        BuildTimerFlyout();
        BuildLimitFlyout();

        _dragger = new FloatingWindowDragger(AppWindow);
        _dragger.DragCompleted += RefitAfterDrag;
        // After the refit, so the spot kept is the one the panel ended up in.
        _dragger.DragCompleted += RememberDraggedPosition;
        AppWindowPlacement.TrackRasterizationScale(this, RootGrid, ResizeForScale);

        ConfigurePresenter();

        RootGrid.KeyDown += OnKeyDown;
        Activated += OnActivated;
        Closed += (_, _) =>
        {
            if (ReferenceEquals(_pooled, this))
            {
                _pooled = null;
            }

            Complete(null);
        };
    }

    private void Configure(CapturePickerIntent intent, bool countdownEnabled, int countdownDuration, double videoTimeLimitMinutes, bool isReplacement)
    {
        _countdownEnabled = countdownEnabled;
        _countdownDuration = countdownDuration <= 0 ? 3 : countdownDuration;
        _videoTimeLimitMinutes = videoTimeLimitMinutes < 0 ? 0 : videoTimeLimitMinutes;
        _completed = false;
        _result = new TaskCompletionSource<CapturePickerResult?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var captureType = intent.GetCaptureType();
        ModeIcon.Glyph = intent switch
        {
            CapturePickerIntent.Video or CapturePickerIntent.Studio => "\uE714",
            CapturePickerIntent.Gif => "\uE8B9",
            _ => "\uE722",
        };
        ModeLabel.Text = isReplacement ? AppText.Get("PickerReplacement") : intent switch
        {
            CapturePickerIntent.Screenshot => AppText.Get("PickerScreenshot"),
            CapturePickerIntent.Video => AppText.Get("PickerVideo"),
            CapturePickerIntent.Gif => AppText.Get("PickerGIF"),
            CapturePickerIntent.Studio => AppText.Get("PickerStudio"),
            _ => throw new ArgumentOutOfRangeException(nameof(intent), intent, null),
        };
        AutomationProperties.SetName(ModeLabel, AppText.Format("PickerModeName", ModeLabel.Text));

        UpdateTimerLabel();
        LimitButton.Visibility = captureType == CaptureType.Video ? Visibility.Visible : Visibility.Collapsed;
        var isScreenshot = captureType == CaptureType.Screenshot;
        _isScreenshotPicker = isScreenshot;
        ScrollButton.Visibility = isScreenshot && !isReplacement ? Visibility.Visible : Visibility.Collapsed;
        _freezeBeforeSelectingSeparator.Visibility = isScreenshot ? Visibility.Visible : Visibility.Collapsed;
        _freezeBeforeSelectingItem.Visibility = isScreenshot ? Visibility.Visible : Visibility.Collapsed;
        _freezeBeforeSelectingItem.IsChecked = App.Services.GetRequiredService<ICaptureSettings>().ScreenshotFreezeBeforeSelecting;
        UpdateLimitLabel();
    }

    private bool IsScrollingAvailable => ScrollButton.Visibility == Visibility.Visible;

    public static async Task<CapturePickerResult?> RunAsync(CapturePickerIntent intent, bool countdownEnabled, int countdownDuration, double videoTimeLimitMinutes = 0,
        bool isReplacement = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var window = _pooled;
        if (window is null || window._isShowing)
        {
            window = new CapturePickerWindow();
            _pooled ??= window;
        }

        window.Configure(intent, countdownEnabled, countdownDuration, videoTimeLimitMinutes, isReplacement);
        if (!window.TryPlaceAtDraggedPosition())
        {
            window.PositionNearTopOfPrimaryDisplay();
        }
        window._isShowing = true;
        _active = window;
        window._pendingRegionApply = true;
        var result = window._result;
        try
        {
            window.AppWindow.Show();
            window.Activate();
            CaptureFlowTrace.Mark("picker: activated");
            return await result.Task.WaitAsync(token);
        }
        finally
        {
            // Never close a later session reusing the same pooled window.
            if (ReferenceEquals(window._result, result)) window.Complete(null);
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            return;
        }

        if (_pendingRegionApply)
        {
            _pendingRegionApply = false;
            ApplyRoundedRegion();
        }

        RootGrid.Focus(FocusState.Programmatic);
    }

    private DraggedPanelPosition? DraggedPosition
    {
        get => _isScreenshotPicker ? _draggedScreenshotPicker : _draggedRecordingPicker;
        set
        {
            if (_isScreenshotPicker) _draggedScreenshotPicker = value;
            else _draggedRecordingPicker = value;
        }
    }

    /// <summary>
    /// Reopens where the user last dragged this picker, sized for that display's current scale and
    /// kept fully on it. False when there is no drag yet or that display is gone.
    /// </summary>
    private bool TryPlaceAtDraggedPosition()
    {
        if (DraggedPosition is not { } saved ||
            RecordingControlPlacement.FindMonitor(saved, GetMonitors()) is not { } monitor)
        {
            return false;
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var target = AppWindowPlacement.PrepareForTargetMonitor(AppWindow, hwnd, monitor);
        var (width, height) = MeasureInPixels(target.Scale);
        var placed = RecordingControlPlacement.Place(saved, monitor, width, height);
        SetBounds(new RectInt32(placed.X, placed.Y, placed.Width, placed.Height), target.Scale);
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

    private void PositionNearTopOfPrimaryDisplay()
    {
        // The pooled window may still sit on a previous primary monitor while hidden. Move it to
        // the target work area first so the DPI transition happens before measuring.
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var work = DisplayArea.Primary?.WorkArea
            ?? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var target = AppWindowPlacement.PrepareForTargetWorkArea(AppWindow, hwnd, work);
        var scale = target.Scale;

        var (width, height) = MeasureInPixels(scale);
        var x = work.X + ((work.Width - width) / 2);
        var y = work.Y + (int)(72 * scale);
        SetBounds(new RectInt32(x, y, width, height), scale);
    }

    private (int Width, int Height) MeasureInPixels(double scale)
    {
        RootGrid.UpdateLayout();
        RootGrid.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = (int)Math.Ceiling(RootGrid.DesiredSize.Width * scale);
        var height = (int)Math.Ceiling(RootGrid.DesiredSize.Height * scale);
        return (Math.Max(width, (int)(360 * scale)), Math.Max(height, (int)(64 * scale)));
    }

    private void RefitAfterDrag() =>
        ResizeForScale(AppWindowPlacement.GetScaleForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)));

    private void ResizeForScale(double scale)
    {
        var position = AppWindow.Position;
        var (width, height) = MeasureInPixels(scale);
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        if (_dragger.IsDragging)
        {
            _dragger.ResizeDuringDrag(width, height);
            UpdateWindowMetrics(scale);
        }
        else
        {
            SetBounds(AppWindowPlacement.ClampToWorkArea(work, position.X, position.Y, width, height), scale);
        }
        ApplyRoundedRegion();
    }

    private void SetBounds(RectInt32 bounds, double scale)
    {
        AppWindow.MoveAndResize(bounds);
        UpdateWindowMetrics(scale);
    }

    private void UpdateWindowMetrics(double scale)
    {
        _windowWidth = AppWindow.Size.Width;
        _windowHeight = AppWindow.Size.Height;
        _windowScale = scale;
    }

    private void ApplyRoundedRegion() =>
        OverlayWindowHelpers.ApplyRoundedRegion(
            WinRT.Interop.WindowNative.GetWindowHandle(this),
            _windowWidth, _windowHeight, _windowScale, CornerRadiusDip);

    private void BuildTimerFlyout()
    {
        var off = new MenuFlyoutItem { Text = AppText.Get("PickerOff") };
        off.Click += (_, _) =>
        {
            _countdownEnabled = false;
            UpdateTimerLabel();
        };
        TimerFlyout.Items.Add(off);
        TimerFlyout.Items.Add(new MenuFlyoutSeparator());

        foreach (var seconds in CountdownOptions)
        {
            var item = new MenuFlyoutItem { Text = AppText.Format("PickerCountdownShort", seconds) };
            item.Click += (_, _) =>
            {
                _countdownEnabled = true;
                _countdownDuration = seconds;
                UpdateTimerLabel();
            };
            TimerFlyout.Items.Add(item);
        }

        TimerFlyout.Items.Add(_freezeBeforeSelectingSeparator);
        _freezeBeforeSelectingItem.Click += (_, _) =>
        {
            App.Services.GetRequiredService<ICaptureSettings>().ScreenshotFreezeBeforeSelecting =
                _freezeBeforeSelectingItem.IsChecked;
        };
        TimerFlyout.Items.Add(_freezeBeforeSelectingItem);
    }

    private void UpdateTimerLabel()
    {
        TimerLabel.Text = _countdownEnabled
            ? AppText.Format("PickerCountdownShort", _countdownDuration)
            : AppText.Get("PickerOff");
        AutomationProperties.SetName(TimerButton, !_countdownEnabled
            ? AppText.Get("PickerCountdownOff")
            : AppText.Count("PickerCountdownSeconds", _countdownDuration));
        if (_isShowing) ResizeForScale(_windowScale);
    }

    private void BuildLimitFlyout()
    {
        foreach (var minutes in LimitOptions)
        {
            var item = new MenuFlyoutItem { Text = FormatTimeLimit(minutes) };
            item.Click += (_, _) =>
            {
                _videoTimeLimitMinutes = minutes;
                UpdateLimitLabel();
            };
            LimitFlyout.Items.Add(item);
        }
    }

    private static string FormatTimeLimit(double minutes) => minutes <= 0
        ? AppText.Get("PickerNoLimit")
        : AppText.Format("PickerLimitShort", minutes);

    private void UpdateLimitLabel()
    {
        LimitLabel.Text = FormatTimeLimit(_videoTimeLimitMinutes);
        AutomationProperties.SetName(LimitButton, _videoTimeLimitMinutes switch
        {
            <= 0 => AppText.Get("PickerLimitNone"),
            _ => AppText.Count("PickerLimitMinutes", _videoTimeLimitMinutes),
        });
        if (_isShowing) ResizeForScale(_windowScale);
    }

    private void ConfigurePresenter()
    {
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);

        AppWindow.IsShownInSwitchers = false;
    }

    private void OnRegion(object sender, RoutedEventArgs e) => Complete(CapturePickerMode.Region);

    private void OnScreen(object sender, RoutedEventArgs e) => Complete(CapturePickerMode.Screen);

    private void OnWindow(SplitButton sender, SplitButtonClickEventArgs e) => Complete(CapturePickerMode.Window);

    private void OnWindowOnly(object sender, RoutedEventArgs e) => Complete(CapturePickerMode.Window);

    private void OnWindowArea(object sender, RoutedEventArgs e) => Complete(CapturePickerMode.WindowArea);

    private void OnScrolling(object sender, RoutedEventArgs e) => Complete(CapturePickerMode.Scrolling);

    private void OnCancel(object sender, RoutedEventArgs e) => Complete(null);

    // Drag-anywhere support: the R / S / W / timer / cancel buttons handle their own
    // pointer events (marking them handled), so a drag only starts on the bar background.
    // Delegates to FloatingWindowDragger which anchors movement to absolute cursor position.
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerPressed(sender, e);

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerMoved(sender, e);

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerReleased(sender, e);

    private void OnPointerCaptureEnded(object sender, PointerRoutedEventArgs e) => _dragger.OnPointerCaptureEnded(sender, e);

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            Complete(null);
            return;
        }

        if (CapturePickerKeyboardShortcuts.ModeForKey(e.Key, IsScrollingAvailable) is { } mode)
        {
            Complete(mode);
        }
    }

    private void Complete(CapturePickerMode? mode)
    {
        if (_completed || (mode is { } choice && !IsScrollingAvailable && !choice.IsSingleScreenshot()))
        {
            return;
        }

        _completed = true;
        _isShowing = false;
        if (ReferenceEquals(_active, this))
        {
            _active = null;
        }

        _result.TrySetResult(mode is { } m ? new CapturePickerResult(m, _countdownEnabled, _countdownDuration, _videoTimeLimitMinutes) : null);

        // Hide rather than close so the next capture reuses this window instantly.
        if (ReferenceEquals(_pooled, this))
        {
            try
            {
                AppWindow.Hide();
                return;
            }
            catch
            {
                _pooled = null;
            }
        }

        Close();
    }

    /// <summary>Cancels the picker that is showing, as if the user pressed Esc.</summary>
    internal static void CancelActive() => _active?.Complete(null);

    /// <summary>Closes the cached instance (e.g. on app exit).</summary>
    internal static void ReleasePooled()
    {
        var pooled = _pooled;
        _pooled = null;
        pooled?.Close();
    }
}
