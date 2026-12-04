using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.System;
using Windows.UI;
using TinyClips.Core.Capture;
using WinRT.Interop;

namespace TinyClips.App;

/// <summary>
/// A full-screen, borderless overlay that lets the user rubber-band a rectangle on one
/// monitor and reports a monitor-relative region in physical pixels.
/// </summary>
public sealed partial class RegionSelectWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;
    private const int MagnifierPixels = 16;
    private const double MagnifierSize = 160;
    private const double MagnifierWidth = 180;
    private const double MagnifierHeight = 204;
    private const double SnapClickSlop = 4;
    private const string DefaultHint = "Drag to select a region · S to snap · M to toggle magnifier · Esc to cancel";
    private const string SnapHint = "Click to capture the highlighted area · Scroll or ↑ ↓ for larger or smaller · Drag for a custom region · S to stop snapping · Esc to cancel";

    private readonly MonitorInfo _monitor;
    private readonly Task<CapturedFrame?> _backdropTask;
    private readonly Action<RegionSelectResult?> _onComplete;
    private readonly Action<bool> _onMagnifierKeyDown;
    private readonly Action _onDeactivated;
    private readonly Action<bool> _onSnapKeyDown;
    private readonly Action<int, int> _onHover;
    private readonly Action<int> _onSnapStep;
    private readonly Action _onSnapCommit;
    private readonly nint _hwnd;
    private CapturedFrame? _backdropFrame;
    private Point _start;
    private Point _current;
    private bool _dragging;
    private bool _completed;
    private bool _closedByController;
    private bool _rootLoaded;
    private bool _backdropReady;
    private bool _revealed;
    private bool _magnifierActive;
    private bool _magnifierAllowed = true;
    private bool _magnifierFailed;
    private bool _magnifierFailureLogged;
    private bool _freeform;
    private bool _snapMode;
    private PixelRect? _snapRect;
    private string? _snapLabel;

    internal RegionSelectWindow(
        MonitorInfo monitor,
        Task<CapturedFrame?> backdropTask,
        Action<RegionSelectResult?> onComplete,
        Action<bool> onMagnifierKeyDown,
        Action onDeactivated,
        Action<bool> onSnapKeyDown,
        Action<int, int> onHover,
        Action<int> onSnapStep,
        Action onSnapCommit)
    {
        _monitor = monitor;
        _backdropTask = backdropTask;
        _onComplete = onComplete;
        _onMagnifierKeyDown = onMagnifierKeyDown;
        _onDeactivated = onDeactivated;
        _onSnapKeyDown = onSnapKeyDown;
        _onHover = onHover;
        _onSnapStep = onSnapStep;
        _onSnapCommit = onSnapCommit;

        InitializeComponent();
        WindowCaptureVisibility.Register(this);

        ConfigurePresenter();
        _hwnd = WindowNative.GetWindowHandle(this);
        SetWindowAlpha(_hwnd, 0);
        AppWindow.Move(new PointInt32(monitor.X, monitor.Y));
        AppWindow.Resize(new SizeInt32(monitor.Width, monitor.Height));

        RootGrid.Loaded += OnRootGridLoaded;
        Activated += OnActivated;
        Closed += OnClosed;
        _ = ShowBackdropWhenReadyAsync();
    }

    /// <summary>Shows the overlay on the given monitor and resolves with the chosen region.</summary>
    public static async Task<PixelRect?> RunAsync(MonitorInfo monitor)
    {
        var result = await RegionSelectController.RunAsync(new[] { monitor });
        return result?.Region;
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            _onDeactivated();
        }
        else
        {
            FocusSurface.Focus(FocusState.Programmatic);
        }
    }

    private void OnRootGridLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnRootGridLoaded;
        _rootLoaded = true;
        FocusSurface.Focus(FocusState.Programmatic);
        TryReveal();
        if (_magnifierActive)
        {
            SetMagnifierActive(true, _magnifierAllowed);
        }
    }

    /// <summary>
    /// Paints the pre-captured monitor snapshot behind the dim overlay so the user sees a true
    /// view of the screen, with only the area outside the selection darkened. The pixel upload
    /// happens off the UI thread; only the (async) source assignment runs here.
    /// </summary>
    private async Task ShowBackdropWhenReadyAsync()
    {
        try
        {
            var frame = await _backdropTask;
            if (_completed || _closedByController)
            {
                return;
            }

            _backdropFrame = frame;
            if (frame is null)
            {
                _backdropReady = true;
                TryReveal();
                if (_magnifierActive)
                {
                    SetMagnifierActive(true, _magnifierAllowed);
                }
                return;
            }

            CaptureFlowTrace.Mark($"region: backdrop frame available ({frame.Width}x{frame.Height})");
            using var softwareBitmap = await Task.Run(() => SoftwareBitmap.CreateCopyFromBuffer(
                frame.BgraPixels.AsBuffer(),
                BitmapPixelFormat.Bgra8,
                frame.Width,
                frame.Height,
                BitmapAlphaMode.Premultiplied));
            if (_completed || _closedByController)
            {
                return;
            }

            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(softwareBitmap);
            if (_completed || _closedByController)
            {
                return;
            }
            Backdrop.Source = source;
            CaptureFlowTrace.Mark("region: backdrop source set");
        }
        catch (Exception ex)
        {
            _backdropFrame = null;
            CaptureFlowTrace.Mark($"region: backdrop paint failed ({ex.GetType().Name})");
            System.Diagnostics.Debug.WriteLine($"Region backdrop paint failed: {ex}");
        }

        _backdropReady = true;
        TryReveal();
        if (_magnifierActive)
        {
            SetMagnifierActive(true, _magnifierAllowed);
        }
    }

    private void TryReveal()
    {
        if (_revealed || !_rootLoaded || !_backdropReady)
        {
            return;
        }

        _revealed = true;
        // Let the backdrop source commit to the visual tree before lifting the alpha, otherwise
        // the first presented frame can be the bare dim without the screen snapshot behind it.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_completed || _closedByController)
            {
                return;
            }

            SetWindowAlpha(_hwnd, 255);
            CaptureFlowTrace.Mark("region: overlay revealed");
        });
    }

    private void OnOverlaySizeChanged(object sender, SizeChangedEventArgs e)
    {
        FullDim.Width = e.NewSize.Width;
        FullDim.Height = e.NewSize.Height;
        if (_snapRect is { } snap && !_dragging)
        {
            SetSnapHighlight(snap, _snapLabel);
        }
        if (_magnifierActive)
        {
            SetMagnifierActive(true, _magnifierAllowed);
        }
    }

    private void ConfigurePresenter()
    {
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);

        AppWindow.IsShownInSwitchers = false;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _start = e.GetCurrentPoint(OverlayCanvas).Position;
        _current = _start;
        _dragging = true;
        RootGrid.CapturePointer(e.Pointer);

        // Over a snap highlight the press may be a click on that area; the freeform rectangle
        // only takes over once the pointer actually drags.
        if (_snapRect is null)
        {
            BeginFreeform();
        }

        UpdateMagnifier(_current);
    }

    private void BeginFreeform()
    {
        _freeform = true;
        ClearSnapHighlight();
        Canvas.SetLeft(SelectionRect, _start.X);
        Canvas.SetTop(SelectionRect, _start.Y);
        SelectionRect.Width = 0;
        SelectionRect.Height = 0;
        SelectionRect.Visibility = Visibility.Visible;

        // Swap the uniform dim for the hole-punch panels so the selection stays clear.
        FullDim.Visibility = Visibility.Collapsed;
        TopDim.Visibility = Visibility.Visible;
        BottomDim.Visibility = Visibility.Visible;
        LeftDim.Visibility = Visibility.Visible;
        RightDim.Visibility = Visibility.Visible;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _current = e.GetCurrentPoint(OverlayCanvas).Position;
        if (!_dragging)
        {
            if (_snapMode)
            {
                var hoverScale = CurrentScale;
                _onHover(
                    _monitor.X + (int)Math.Floor(_current.X * hoverScale),
                    _monitor.Y + (int)Math.Floor(_current.Y * hoverScale));
            }

            UpdateMagnifier(_current);
            return;
        }

        if (!_freeform)
        {
            if (Math.Abs(_current.X - _start.X) < SnapClickSlop && Math.Abs(_current.Y - _start.Y) < SnapClickSlop)
            {
                UpdateMagnifier(_current);
                return;
            }

            BeginFreeform();
        }

        var scale = CurrentScale;
        var region = RegionSelectionGeometry.Selection(
            _start.X, _start.Y, _current.X, _current.Y, scale, _monitor.Width, _monitor.Height);
        var x = region.X / scale;
        var y = region.Y / scale;
        var width = region.Width / scale;
        var height = region.Height / scale;

        Canvas.SetLeft(SelectionRect, x);
        Canvas.SetTop(SelectionRect, y);
        SelectionRect.Width = width;
        SelectionRect.Height = height;

        UpdateDimPanels(x, y, width, height);
        UpdateMagnifier(_current);
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            Magnifier.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Positions the four dim panels so that everything except the selection rectangle is
    /// darkened, giving a clear, un-dimmed view of the area being captured.
    /// </summary>
    private void UpdateDimPanels(double x, double y, double width, double height)
    {
        var w = OverlayCanvas.ActualWidth;
        var h = OverlayCanvas.ActualHeight;

        Canvas.SetLeft(TopDim, 0);
        Canvas.SetTop(TopDim, 0);
        TopDim.Width = w;
        TopDim.Height = Math.Max(0, y);

        Canvas.SetLeft(BottomDim, 0);
        Canvas.SetTop(BottomDim, y + height);
        BottomDim.Width = w;
        BottomDim.Height = Math.Max(0, h - (y + height));

        Canvas.SetLeft(LeftDim, 0);
        Canvas.SetTop(LeftDim, y);
        LeftDim.Width = Math.Max(0, x);
        LeftDim.Height = height;

        Canvas.SetLeft(RightDim, x + width);
        Canvas.SetTop(RightDim, y);
        RightDim.Width = Math.Max(0, w - (x + width));
        RightDim.Height = height;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        RootGrid.ReleasePointerCapture(e.Pointer);

        if (!_freeform)
        {
            Complete(_snapRect);
            return;
        }

        var point = e.GetCurrentPoint(OverlayCanvas).Position;
        var current = new Point(
            Math.Clamp(point.X, 0, OverlayCanvas.ActualWidth),
            Math.Clamp(point.Y, 0, OverlayCanvas.ActualHeight));
        var width = Math.Abs(current.X - _start.X);
        var height = Math.Abs(current.Y - _start.Y);

        if (width < 2 || height < 2)
        {
            Complete(null);
            return;
        }

        var region = RegionSelectionGeometry.Selection(
            _start.X, _start.Y, current.X, current.Y, CurrentScale, _monitor.Width, _monitor.Height);
        Complete(region.Width > 0 && region.Height > 0 ? region : null);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Complete(null);
        }
        else if (e.Key == VirtualKey.M)
        {
            e.Handled = true;
            _onMagnifierKeyDown(e.KeyStatus.WasKeyDown);
        }
        else if (e.Key == VirtualKey.S)
        {
            e.Handled = true;
            var repeat = e.KeyStatus.WasKeyDown;
            _onSnapKeyDown(repeat);
            if (!repeat)
            {
                Announce(_snapMode ? "Snapping on" : "Snapping off");
            }
        }
        else if (_snapMode && !_dragging && e.Key is VirtualKey.Up or VirtualKey.Down)
        {
            e.Handled = true;
            _onSnapStep(e.Key == VirtualKey.Up ? 1 : -1);
        }
        else if (_snapMode && !_dragging && e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _onSnapCommit();
        }
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (!_snapMode || _dragging)
        {
            return;
        }

        var delta = e.GetCurrentPoint(OverlayCanvas).Properties.MouseWheelDelta;
        if (delta != 0)
        {
            e.Handled = true;
            _onSnapStep(delta > 0 ? 1 : -1);
        }
    }

    /// <summary>Turns snap mode on or off for this overlay; the controller drives the highlight.</summary>
    internal void SetSnapMode(bool active)
    {
        _snapMode = active;
        HintText.Text = active ? SnapHint : DefaultHint;
        if (!active)
        {
            ClearSnapHighlight();
        }
    }

    /// <summary>
    /// Highlights a monitor-local physical-pixel area as the snap target, or clears it. Ignored
    /// while the pointer is down so a late probe result cannot move a click or drag.
    /// </summary>
    internal void SetSnapHighlight(PixelRect? local, string? label)
    {
        if (_completed || _closedByController || _dragging || !_snapMode)
        {
            return;
        }

        if (local is not { } rect || rect.Width <= 0 || rect.Height <= 0)
        {
            ClearSnapHighlight();
            return;
        }

        _snapRect = rect;
        var scale = CurrentScale;
        var x = rect.X / scale;
        var y = rect.Y / scale;
        var width = rect.Width / scale;
        var height = rect.Height / scale;

        Canvas.SetLeft(SnapRect, x);
        Canvas.SetTop(SnapRect, y);
        SnapRect.Width = width;
        SnapRect.Height = height;
        SnapRect.Visibility = Visibility.Visible;

        SnapLabelText.Text = label ?? string.Empty;
        Canvas.SetLeft(SnapLabel, x + 8);
        Canvas.SetTop(SnapLabel, y + 8);
        SnapLabel.Visibility = string.IsNullOrEmpty(label) ? Visibility.Collapsed : Visibility.Visible;

        FullDim.Visibility = Visibility.Collapsed;
        TopDim.Visibility = Visibility.Visible;
        BottomDim.Visibility = Visibility.Visible;
        LeftDim.Visibility = Visibility.Visible;
        RightDim.Visibility = Visibility.Visible;
        UpdateDimPanels(x, y, width, height);

        if (!string.Equals(label, _snapLabel, StringComparison.Ordinal))
        {
            _snapLabel = label;
            if (!string.IsNullOrEmpty(label))
            {
                Announce(label);
            }
        }
    }

    private void ClearSnapHighlight()
    {
        _snapRect = null;
        _snapLabel = null;
        SnapRect.Visibility = Visibility.Collapsed;
        SnapLabel.Visibility = Visibility.Collapsed;
        if (!_dragging)
        {
            FullDim.Visibility = Visibility.Visible;
            TopDim.Visibility = Visibility.Collapsed;
            BottomDim.Visibility = Visibility.Collapsed;
            LeftDim.Visibility = Visibility.Collapsed;
            RightDim.Visibility = Visibility.Collapsed;
        }
    }

    private void Announce(string message)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(FocusSurface);
        peer?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent,
            message,
            "TinyClipsRegionSnap");
    }

    internal nint WindowHandle => _hwnd;
    internal bool IsDragging => _dragging;
    internal bool HasSnapHighlight => _snapMode && _snapRect is not null;

    internal void CompleteSnap()
    {
        if (_snapMode && !_dragging && _snapRect is { } snap)
        {
            Complete(snap);
        }
    }

    internal void SetMagnifierActive(bool active, bool allowed)
    {
        _magnifierActive = active;
        _magnifierAllowed = allowed;
        if (!active || !allowed)
        {
            Magnifier.Visibility = Visibility.Collapsed;
            return;
        }

        if (_dragging)
        {
            UpdateMagnifier(_current);
        }
        else if (GetCursorPos(out var cursor)
            && cursor.X >= _monitor.X && cursor.X < _monitor.X + _monitor.Width
            && cursor.Y >= _monitor.Y && cursor.Y < _monitor.Y + _monitor.Height)
        {
            _current = new Point((cursor.X - _monitor.X) / CurrentScale, (cursor.Y - _monitor.Y) / CurrentScale);
            UpdateMagnifier(_current);
        }
    }

    private double CurrentScale => RootGrid.XamlRoot?.RasterizationScale is > 0 and var scale
        ? scale
        : _monitor.ScaleFactor;

    private void UpdateMagnifier(Point position)
    {
        if (!_magnifierActive || !_magnifierAllowed || _completed || _closedByController
            || !_rootLoaded || !_backdropReady || OverlayCanvas.ActualWidth <= 0 || OverlayCanvas.ActualHeight <= 0)
        {
            return;
        }

        var scale = CurrentScale;
        var frame = _backdropFrame;
        var available = !_magnifierFailed && frame is not null
            && frame.Width == _monitor.Width && frame.Height == _monitor.Height
            && AppWindow.Size.Width == _monitor.Width && AppWindow.Size.Height == _monitor.Height
            && Math.Abs((OverlayCanvas.ActualWidth * scale) - _monitor.Width) <= 2
            && Math.Abs((OverlayCanvas.ActualHeight * scale) - _monitor.Height) <= 2;

        if (!available && !_magnifierFailureLogged)
        {
            _magnifierFailureLogged = true;
            CaptureFlowTrace.Mark($"region: magnifier unavailable for {_monitor.DeviceName} (missing or mismatched backdrop/display geometry)");
            System.Diagnostics.Debug.WriteLine($"Region magnifier unavailable for {_monitor.DeviceName}: missing or mismatched backdrop/display geometry.");
            var peer = FrameworkElementAutomationPeer.FromElement(FocusSurface);
            peer?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.ImportantMostRecent,
                "Magnifier unavailable. You can still select a region.",
                "TinyClipsRegionMagnifier");
        }

        var x = Math.Clamp(position.X, 0, Math.Max(0, OverlayCanvas.ActualWidth));
        var y = Math.Clamp(position.Y, 0, Math.Max(0, OverlayCanvas.ActualHeight));
        var location = RegionSelectionGeometry.PlaceMagnifier(
            x, y, OverlayCanvas.ActualWidth, OverlayCanvas.ActualHeight,
            MagnifierWidth, MagnifierHeight, 20);
        Canvas.SetLeft(Magnifier, location.X);
        Canvas.SetTop(Magnifier, location.Y);
        MagnifierUnavailable.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
        MagnifierCanvas.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (available)
        {
            var boundary = RegionSelectionGeometry.Boundary(x, y, scale, frame!.Width, frame.Height);
            MagnifierCoordinates.Text = $"{boundary.X}, {boundary.Y} px";
            MagnifierCanvas.Invalidate();
        }
        else
        {
            MagnifierCoordinates.Text = string.Empty;
        }

        Magnifier.Visibility = Visibility.Visible;
    }

    private void OnMagnifierDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var frame = _backdropFrame;
        if (!_magnifierActive || frame is null || _magnifierFailed)
        {
            return;
        }

        try
        {
            var scale = CurrentScale;
            var edge = RegionSelectionGeometry.Boundary(_current.X, _current.Y, scale, frame.Width, frame.Height);
            var pixel = RegionSelectionGeometry.PixelAt(_current.X, _current.Y, scale, frame.Width, frame.Height);
            var bounds = RegionSelectionGeometry.SampleBounds(edge.X, edge.Y, frame.Width, frame.Height, MagnifierPixels);
            var sample = frame.Crop(bounds);
            using var bitmap = CanvasBitmap.CreateFromBytes(
                sender, sample.BgraPixels, sample.Width, sample.Height, DirectXPixelFormat.B8G8R8A8UIntNormalized);
            var drawing = args.DrawingSession;
            drawing.Antialiasing = CanvasAntialiasing.Aliased;
            drawing.DrawImage(bitmap, new Rect(0, 0, MagnifierSize, MagnifierSize),
                new Rect(0, 0, sample.Width, sample.Height), 1, CanvasImageInterpolation.NearestNeighbor);

            var cellWidth = MagnifierSize / sample.Width;
            var cellHeight = MagnifierSize / sample.Height;
            if (_dragging && _freeform)
            {
                var selection = RegionSelectionGeometry.Selection(
                    _start.X, _start.Y, _current.X, _current.Y, scale, frame.Width, frame.Height);
                var left = Math.Max(selection.X, bounds.X);
                var top = Math.Max(selection.Y, bounds.Y);
                var right = Math.Min(selection.X + selection.Width, bounds.X + bounds.Width);
                var bottom = Math.Min(selection.Y + selection.Height, bounds.Y + bounds.Height);
                if (right > left && bottom > top)
                {
                    drawing.FillRectangle(
                        (float)((left - bounds.X) * cellWidth), (float)((top - bounds.Y) * cellHeight),
                        (float)((right - left) * cellWidth), (float)((bottom - top) * cellHeight),
                        Color.FromArgb(48, 0, 165, 255));
                }
            }

            var grid = Color.FromArgb(100, 0, 0, 0);
            for (var i = 1; i < sample.Width; i++)
            {
                var x = (float)(i * cellWidth);
                drawing.DrawLine(x, 0, x, (float)MagnifierSize, grid, 1);
            }

            for (var i = 1; i < sample.Height; i++)
            {
                var y = (float)(i * cellHeight);
                drawing.DrawLine(0, y, (float)MagnifierSize, y, grid, 1);
            }

            var pixelX = (float)((pixel.X - bounds.X) * cellWidth);
            var pixelY = (float)((pixel.Y - bounds.Y) * cellHeight);
            drawing.DrawRectangle(pixelX, pixelY, (float)cellWidth, (float)cellHeight, Colors.Yellow, 1);
            var edgeX = Math.Clamp((float)((edge.X - bounds.X) * cellWidth), 0.5f, (float)MagnifierSize - 0.5f);
            var edgeY = Math.Clamp((float)((edge.Y - bounds.Y) * cellHeight), 0.5f, (float)MagnifierSize - 0.5f);
            drawing.DrawLine(edgeX, 0, edgeX, (float)MagnifierSize, Colors.Black, 3);
            drawing.DrawLine(0, edgeY, (float)MagnifierSize, edgeY, Colors.Black, 3);
            drawing.DrawLine(edgeX, 0, edgeX, (float)MagnifierSize, Colors.White, 1);
            drawing.DrawLine(0, edgeY, (float)MagnifierSize, edgeY, Colors.White, 1);
        }
        catch (Exception ex)
        {
            _magnifierFailed = true;
            CaptureFlowTrace.Mark($"region: magnifier rendering failed for {_monitor.DeviceName} ({ex.GetType().Name})");
            System.Diagnostics.Debug.WriteLine($"Region magnifier rendering failed for {_monitor.DeviceName}: {ex}");
            DispatcherQueue.TryEnqueue(() => UpdateMagnifier(_current));
        }
    }

    private void Complete(PixelRect? region)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        _dragging = false;
        _magnifierActive = false;
        RootGrid.ReleasePointerCaptures();
        _onComplete(region is { } selected
            ? new RegionSelectResult(_monitor.HMonitor, selected, _backdropFrame)
            : null);
        Close();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _magnifierActive = false;
        MagnifierCanvas.Draw -= OnMagnifierDraw;
        MagnifierCanvas.RemoveFromVisualTree();
        RootGrid.Loaded -= OnRootGridLoaded;
        Activated -= OnActivated;
        Closed -= OnClosed;
        if (_closedByController || _completed)
        {
            return;
        }

        _completed = true;
        _dragging = false;
        _onComplete(null);
    }

    internal void CloseFromController()
    {
        if (_closedByController || _completed)
        {
            return;
        }

        _closedByController = true;
        Close();
    }

    private static void SetWindowAlpha(nint hwnd, byte alpha)
    {
        var exStyle = (long)GetWindowLongPtr(hwnd);
        SetWindowLongPtr(hwnd, (nint)(exStyle | WsExLayered));
        SetLayeredWindowAttributes(hwnd, 0, alpha, LwaAlpha);
    }

    // 32/64-bit-safe GetWindowLongPtr / SetWindowLongPtr wrappers.
    private static nint GetWindowLongPtr(nint hwnd) =>
        nint.Size == 8 ? GetWindowLongPtr64(hwnd, GwlExStyle) : GetWindowLong32(hwnd, GwlExStyle);

    private static nint SetWindowLongPtr(nint hwnd, nint value) =>
        nint.Size == 8 ? SetWindowLongPtr64(hwnd, GwlExStyle, value) : SetWindowLong32(hwnd, GwlExStyle, (int)value);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr64(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr64(nint hwnd, int index, nint value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(nint hwnd, int index, int value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out CursorPoint point);
}
