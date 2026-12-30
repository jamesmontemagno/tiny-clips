using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.Extensions.DependencyInjection;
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
    private const double SnapClickSlop = 4;

    private readonly MonitorInfo _monitor;
    private readonly Task<CapturedFrame?> _backdropTask;
    private readonly Action<RegionSelectResult?> _onComplete;
    private readonly Action<bool> _onMagnifierKeyDown;
    private readonly Action _onDeactivated;
    private readonly Action<bool> _onSnapKeyDown;
    private readonly Action<RegionSelectWindow, int, int> _onHover;
    private readonly Action<int> _onSnapStep;
    private readonly Func<RegionSelectWindow, int, bool> _onSnapWheel;
    private readonly Action _onSnapCommit;
    private readonly Func<RegionSelectWindow?> _keyboardOwner;
    private readonly Func<RegionSelectWindow, bool> _tryClaimMonitor;
    private readonly Action<RegionSelectWindow> _onKeyboardSelectionStarted;
    private readonly Action _onSelectionReview;
    private readonly Action<bool> _onPrecisionKeyChanged;
    private readonly RegionSelectionInteraction _interaction;
    private readonly bool _confirmRegionSelection;
    private readonly bool _showInstructions;
    private readonly bool _requireFrozenBackdrop;
    private readonly PrecisionTool? _precisionTool;
    private readonly Task _backdropUpload;
    private bool _waitingForDisplays;
    private readonly nint _hwnd;
    private CapturedFrame? _backdropFrame;
    private RegionPointerPosition _start;
    private RegionPointerPosition _current;
    private (int X, int Y)? _lastMousePosition;
    private ((int X, int Y) From, RegionPointerPosition To)? _mouseWarp;
    private RegionDrag _drag;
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
    private bool _isInputOwner;
    private PixelRect? _snapRect;
    private string? _snapLabel;
    private readonly RegionPrecisionPointer _precision;
    private readonly TinyClips.Core.Services.ICaptureSettings _settings;
    private bool _cursorHidden;
    private bool _moveHeld;
    private RegionAspectRatio _aspect;

    internal RegionSelectWindow(
        MonitorInfo monitor,
        Task<CapturedFrame?> backdropTask,
        Action<RegionSelectResult?> onComplete,
        Action<bool> onMagnifierKeyDown,
        Action onDeactivated,
        Action<bool> onSnapKeyDown,
        Action<RegionSelectWindow, int, int> onHover,
        Action<int> onSnapStep,
        Func<RegionSelectWindow, int, bool> onSnapWheel,
        Action onSnapCommit,
        Func<RegionSelectWindow?> keyboardOwner,
        Func<RegionSelectWindow, bool> tryClaimMonitor,
        Action<RegionSelectWindow> onKeyboardSelectionStarted,
        Action onSelectionReview,
        Action<bool> onPrecisionKeyChanged,
        bool confirmRegionSelection,
        bool showInstructions,
        int initialX,
        int initialY,
        bool requireFrozenBackdrop,
        PrecisionTool? precisionTool = null)
    {
        _monitor = monitor;
        _backdropTask = backdropTask;
        _onComplete = onComplete;
        _onMagnifierKeyDown = onMagnifierKeyDown;
        _onDeactivated = onDeactivated;
        _onSnapKeyDown = onSnapKeyDown;
        _onHover = onHover;
        _onSnapStep = onSnapStep;
        _onSnapWheel = onSnapWheel;
        _onSnapCommit = onSnapCommit;
        _keyboardOwner = keyboardOwner;
        _tryClaimMonitor = tryClaimMonitor;
        _onKeyboardSelectionStarted = onKeyboardSelectionStarted;
        _onSelectionReview = onSelectionReview;
        _onPrecisionKeyChanged = onPrecisionKeyChanged;
        _confirmRegionSelection = confirmRegionSelection;
        _showInstructions = showInstructions;
        _requireFrozenBackdrop = requireFrozenBackdrop;
        _precisionTool = precisionTool;
        _waitingForDisplays = requireFrozenBackdrop;
        _interaction = new RegionSelectionInteraction(monitor.Width, monitor.Height, initialX, initialY);
        _settings = App.Services.GetRequiredService<TinyClips.Core.Services.ICaptureSettings>();
        _precision = new RegionPrecisionPointer(_settings.RegionSlowPointerPercent / 100.0);
        _aspect = RegionDragGeometry.AspectRatio(_settings.RegionAspectRatio);
        _current = RegionSelectionGeometry.MousePosition(initialX, initialY, monitor.ScaleFactor, monitor.Width, monitor.Height);
        if (GetCursorPos(out var cursor))
        {
            _lastMousePosition = (cursor.X - monitor.X, cursor.Y - monitor.Y);
        }

        InitializeComponent();
        Title = AutomationProperties.GetName(FocusSurface);
        WindowCaptureVisibility.Register(this);

        ConfigurePresenter();
        _hwnd = WindowNative.GetWindowHandle(this);
        SetWindowAlpha(_hwnd, 0);
        AppWindow.Move(new PointInt32(monitor.X, monitor.Y));
        AppWindow.Resize(new SizeInt32(monitor.Width, monitor.Height));

        RootGrid.Loaded += OnRootGridLoaded;
        Activated += OnActivated;
        Closed += OnClosed;
        _backdropUpload = ShowBackdropWhenReadyAsync();
    }

    internal static Action ShowCaptureHelper(MonitorInfo monitor)
    {
        var helper = new Window { Title = AppText.Get("OverlayUIHelper"), Content = new Grid() };
        WindowCaptureVisibility.Register(helper, alwaysExcluded: true);
        try
        {
            var presenter = OverlappedPresenter.CreateForContextMenu();
            presenter.IsAlwaysOnTop = true;
            helper.AppWindow.SetPresenter(presenter);
            helper.AppWindow.IsShownInSwitchers = false;
            helper.AppWindow.MoveAndResize(new RectInt32(monitor.X, monitor.Y, 1, 1));
            var hwnd = WindowNative.GetWindowHandle(helper);
            if (!OverlayWindowHelpers.ExcludeFromCapture(hwnd))
            {
                throw new CaptureVisibilityException(Marshal.GetLastWin32Error(), excluded: true);
            }
            if (!SetWindowAlpha(hwnd, 0))
            {
                throw new FreezeCaptureException();
            }

            helper.AppWindow.Show(false);
            return helper.Close;
        }
        catch
        {
            helper.Close();
            throw;
        }
    }

    internal async Task<bool> PrepareFrozenAsync()
    {
        // Let a static desktop composite without taking focus from the open menu.
        // The layered window stays at alpha zero until every display is frozen.
        AppWindow.Show(false);
        await _backdropUpload;
        return !_closedByController && !_completed && _backdropFrame is not null
            && ValidateSelectionGeometry();
    }

    internal void AllowFrozenReveal()
    {
        _waitingForDisplays = false;
        TryReveal();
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
        else if (!_waitingForDisplays)
        {
            FocusSurface.Focus(FocusState.Programmatic);
        }
    }

    private void OnRootGridLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnRootGridLoaded;
        _rootLoaded = true;
        if (!_waitingForDisplays)
        {
            FocusSurface.Focus(FocusState.Programmatic);
        }
        UpdateInteractionVisual();
        TryReveal();
        if (_magnifierActive)
        {
            SetMagnifierActive(true, _magnifierAllowed);
        }
    }

    /// <summary>
    /// Paints the pre-captured monitor snapshot behind the dim overlay so the user sees a true
    /// view of the screen, with only the area outside the selection darkened.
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
            // CapturedFrame already has tightly packed BGRA8 pixels. Copy directly into the
            // XAML bitmap instead of staging a second full display through SetBitmapAsync.
            var source = new WriteableBitmap(frame.Width, frame.Height);
            using (var buffer = source.PixelBuffer.AsStream())
            {
                buffer.Write(frame.BgraPixels);
            }
            source.Invalidate();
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
        if (_waitingForDisplays || _revealed || !_rootLoaded || !_backdropReady)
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
            if (_requireFrozenBackdrop && _isInputOwner)
            {
                Announce(_precisionTool switch
                {
                    PrecisionTool.Color => AppText.Get("OverlayUIFrozenColor"),
                    PrecisionTool.Measure => AppText.Get("OverlayUIFrozenMeasure"),
                    PrecisionTool.Barcode => AppText.Get("OverlayUIFrozenScan"),
                    _ => AppText.Get("OverlayUIFrozenCapture"),
                });
            }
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
        UpdateInteractionVisual();
        if (_magnifierActive)
        {
            SetMagnifierActive(true, _magnifierAllowed);
        }
    }

    private void ConfigurePresenter()
    {
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);

        AppWindow.IsShownInSwitchers = false;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_waitingForDisplays || _completed || _closedByController || !_tryClaimMonitor(this))
        {
            return;
        }

        _start = _current = EventPosition(e);
        _mouseWarp = null;
        if (_precisionTool == PrecisionTool.Color)
        {
            SelectColor(_start.Pixel);
            return;
        }

        _drag = new RegionDrag(_start.Edge, _monitor.Width, _monitor.Height);
        _moveHeld = false;
        _dragging = true;
        RootGrid.CapturePointer(e.Pointer);

        // Over a snap highlight the press may be a click on that area; the freeform rectangle
        // only takes over once the pointer actually drags.
        if (_snapRect is null && _interaction.State is not (RegionSelectionState.Anchored or RegionSelectionState.Ready))
        {
            BeginFreeform();
        }

        UpdateMagnifier();
    }

    private void BeginFreeform()
    {
        _interaction.BeginMouseSelection(_start.Edge.X, _start.Edge.Y);
        _freeform = true;
        ClearSnapHighlight();
        Canvas.SetLeft(SelectionRect, _start.Dips.X);
        Canvas.SetTop(SelectionRect, _start.Dips.Y);
        SelectionRect.Width = 0;
        SelectionRect.Height = 0;
        SelectionRect.Visibility = Visibility.Visible;

        // Swap the uniform dim for the hole-punch panels so the selection stays clear.
        FullDim.Visibility = Visibility.Collapsed;
        TopDim.Visibility = Visibility.Visible;
        BottomDim.Visibility = Visibility.Visible;
        LeftDim.Visibility = Visibility.Visible;
        RightDim.Visibility = Visibility.Visible;
        UpdateSelectionHint();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_waitingForDisplays)
        {
            return;
        }

        // WinUI can deliver a move late, after an arrow nudge or slow-pointer warp has already
        // moved the cursor; the real cursor position is the truth for the mouse.
        var isMouse = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
        if (isMouse && GetCursorPos(out var cursor))
        {
            _current = ApplyPrecisionPointer(cursor, e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control));
        }
        else
        {
            _current = EventPosition(e);
        }

        if (!_dragging)
        {
            var pointerPosition = _current;
            var moved = isMouse && _lastMousePosition != pointerPosition.Pixel;
            if (isMouse)
            {
                _lastMousePosition = pointerPosition.Pixel;
            }
            if (moved || _snapMode && _isInputOwner)
            {
                _onHover(this, _monitor.X + pointerPosition.Pixel.X, _monitor.Y + pointerPosition.Pixel.Y);
                _current = pointerPosition;
            }

            if (_isInputOwner && _interaction.State != RegionSelectionState.Ready
                && (!_interaction.IsKeyboardOwned || moved))
            {
                _interaction.MoveByMouse(_current.Edge.X, _current.Edge.Y);
                UpdateInteractionVisual();
            }
            else if (_magnifierActive)
            {
                UpdateMagnifier();
            }

            return;
        }

        UpdateDrag();
    }

    private void UpdateDrag()
    {
        if (!_freeform)
        {
            if (Math.Abs(_current.Dips.X - _start.Dips.X) < SnapClickSlop
                && Math.Abs(_current.Dips.Y - _start.Dips.Y) < SnapClickSlop)
            {
                UpdateMagnifier();
                return;
            }

            BeginFreeform();
        }

        var region = _drag.Update(_current.Edge, _moveHeld, IsKeyDown(VirtualKey.C) || IsKeyDown(VirtualKey.Menu),
            IsKeyDown(VirtualKey.Shift) ? _aspect : null);
        RenderSelection(region);
        UpdateCrosshair();
        UpdateMagnifier();
        UpdateSelectionHint();
    }

    private bool UsesStoredEdge =>
        _interaction.IsKeyboardOwned || _interaction.State is RegionSelectionState.Anchored or RegionSelectionState.Ready;

    private (int X, int Y) EffectiveEdge =>
        UsesStoredEdge ? _interaction.Aim : IsMouseDragging ? _drag.ActiveEdge : _current.Edge;

    private Point CrosshairPosition => UsesStoredEdge || IsMouseDragging
        ? PointForEdge(EffectiveEdge)
        : new Point(_current.Dips.X, _current.Dips.Y);

    /// <summary>
    /// After Space stopped the region at the frame, puts the pointer back on the dragged corner,
    /// so the drag carries on from where the region is.
    /// </summary>
    private void MovePointerToCorner()
    {
        if (_drag.Corner == _drag.Pointer)
        {
            return;
        }

        var corner = _drag.Corner;
        var x = _monitor.X + Math.Clamp(corner.X, 0, _monitor.Width - 1);
        var y = _monitor.Y + Math.Clamp(corner.Y, 0, _monitor.Height - 1);
        if (!SetCursorPos(x, y))
        {
            return;
        }

        _precision.Rebase(x, y);
        _current = MousePosition(x, y);
        _drag.RebasePointer(_current.Edge);
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private bool IsMouseDragging => _dragging && _freeform;

    /// <summary>True while Space moves a dragged region; both corners then get a magnifier.</summary>
    private bool ShowsMoveMagnifiers => IsMouseDragging && _moveHeld;

    private void SetAspectRatio(int index)
    {
        _aspect = RegionDragGeometry.AspectRatios[index];
        _settings.RegionAspectRatio = _aspect.Id;
        Announce(AppText.Format("OverlayUILockRatio", _aspect.Id));
        if (IsMouseDragging)
        {
            UpdateDrag();
        }
        else
        {
            UpdateSelectionHint();
        }
    }

    /// <summary>
    /// While Ctrl is held, scales each physical mouse move down and warps the cursor to the slowed
    /// position, so the pointer can land on an exact capture pixel.
    /// </summary>
    private RegionPointerPosition ApplyPrecisionPointer(CursorPoint cursor, bool active)
    {
        var local = (cursor.X - _monitor.X, cursor.Y - _monitor.Y);
        if (_mouseWarp is { } warp && local != warp.To.Pixel)
        {
            _mouseWarp = null;
        }

        if (!active)
        {
            EndPrecisionPointer();
            return MousePosition(cursor.X, cursor.Y);
        }

        // The warp back would show as the cursor hopping a pixel and returning; hide it and let
        // the crosshair show the slowed position instead.
        SetCursorHidden(true);
        if (_precision.Next(cursor.X, cursor.Y) is { } target && SetCursorPos(target.X, target.Y))
        {
            var slowed = MousePosition(target.X, target.Y);
            _mouseWarp = (local, slowed);
            return slowed;
        }

        return MousePosition(cursor.X, cursor.Y);
    }

    /// <summary>
    /// Starts the slow pointer from where the cursor is when Ctrl goes down, so the first move
    /// after it is slowed too. Only the overlay that gets the moves needs it.
    /// </summary>
    internal void BeginPrecisionPointer()
    {
        if (_completed || _closedByController || !GetCursorPos(out var cursor))
        {
            return;
        }

        var onMonitor = cursor.X >= _monitor.X && cursor.X < _monitor.X + _monitor.Width
            && cursor.Y >= _monitor.Y && cursor.Y < _monitor.Y + _monitor.Height;
        if (!_dragging && !onMonitor)
        {
            return;
        }

        _precision.Reset();
        _precision.Next(cursor.X, cursor.Y);
    }

    internal void EndPrecisionPointer()
    {
        _precision.Reset();
        SetCursorHidden(false);
    }

    private void SetCursorHidden(bool hidden)
    {
        if (_cursorHidden == hidden)
        {
            return;
        }

        _cursorHidden = hidden;
        ShowCursor(!hidden);
    }

    private RegionPointerPosition MousePosition(int x, int y) =>
        RegionSelectionGeometry.MousePosition(x - _monitor.X, y - _monitor.Y, CurrentScale, _monitor.Width, _monitor.Height);

    private RegionPointerPosition EventPosition(PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(OverlayCanvas).Position;
        return RegionSelectionGeometry.PointerEvent(point.X, point.Y, CurrentScale, _monitor.Width, _monitor.Height,
            e.Pointer.PointerDeviceType == PointerDeviceType.Mouse, _mouseWarp);
    }

    /// <summary>
    /// Moves the real cursor by whole capture pixels during a mouse drag, so arrows fine-tune the
    /// corner under the pointer and releasing the button keeps the nudged position.
    /// </summary>
    private void NudgeDraggedPointer(int deltaX, int deltaY)
    {
        if (!GetCursorPos(out var cursor))
        {
            return;
        }

        var x = Math.Clamp(cursor.X + deltaX, _monitor.X, _monitor.X + _monitor.Width - 1);
        var y = Math.Clamp(cursor.Y + deltaY, _monitor.Y, _monitor.Y + _monitor.Height - 1);
        if (!SetCursorPos(x, y))
        {
            return;
        }

        _precision.Rebase(x, y);
        _current = MousePosition(x, y);
        UpdateDrag();
    }

    /// <summary>
    /// Keeps the real cursor on the keyboard crosshair, so a mouse press after nudging starts at
    /// the nudged pixel instead of wherever the pointer was left.
    /// </summary>
    private void MoveCursorToAim()
    {
        var x = _monitor.X + Math.Min(_interaction.Aim.X, _monitor.Width - 1);
        var y = _monitor.Y + Math.Min(_interaction.Aim.Y, _monitor.Height - 1);
        if (SetCursorPos(x, y))
        {
            var target = MousePosition(x, y) with { Edge = _interaction.Aim };
            _mouseWarp = (_lastMousePosition ?? target.Pixel, target);
            _lastMousePosition = target.Pixel;
            _precision.Rebase(x, y);
        }
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        // The next overlay hides the cursor itself; showing it here keeps the hides balanced.
        if (!_dragging)
        {
            _mouseWarp = null;
            EndPrecisionPointer();
        }

        if (!_dragging && !_interaction.IsKeyboardOwned && _interaction.State != RegionSelectionState.Ready)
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

    private void UpdateInteractionVisual()
    {
        if (_completed || _closedByController || OverlayCanvas.ActualWidth <= 0 || OverlayCanvas.ActualHeight <= 0)
        {
            return;
        }

        var region = IsMouseDragging ? _drag.Region : _interaction.Region;
        if (_dragging && _freeform || _interaction.State is RegionSelectionState.Anchored or RegionSelectionState.Ready)
        {
            if (region is { } selected)
            {
                RenderSelection(selected);
            }
        }
        else if (!_snapMode)
        {
            SelectionRect.Visibility = Visibility.Collapsed;
            FullDim.Visibility = Visibility.Visible;
            TopDim.Visibility = Visibility.Collapsed;
            BottomDim.Visibility = Visibility.Collapsed;
            LeftDim.Visibility = Visibility.Collapsed;
            RightDim.Visibility = Visibility.Collapsed;
        }

        UpdateCrosshair();
        UpdateMagnifier();
        UpdateSelectionHint();
    }

    private void RenderSelection(PixelRect region)
    {
        var scale = CurrentScale;
        var x = region.X / scale;
        var y = region.Y / scale;
        var width = region.Width / scale;
        var height = region.Height / scale;
        Canvas.SetLeft(SelectionRect, x);
        Canvas.SetTop(SelectionRect, y);
        SelectionRect.Width = width;
        SelectionRect.Height = height;
        SelectionRect.Visibility = Visibility.Visible;
        FullDim.Visibility = Visibility.Collapsed;
        TopDim.Visibility = Visibility.Visible;
        BottomDim.Visibility = Visibility.Visible;
        LeftDim.Visibility = Visibility.Visible;
        RightDim.Visibility = Visibility.Visible;
        UpdateDimPanels(x, y, width, height);
    }

    private void UpdateCoordinateReadout(bool edgeInMagnifier)
    {
        var region = IsMouseDragging ? _drag.Region : _interaction.Region;
        SelectionReadoutPanel.Visibility = _isInputOwner && _showInstructions && (!edgeInMagnifier || region is not null)
            ? Visibility.Visible : Visibility.Collapsed;
        if (!_isInputOwner)
        {
            return;
        }

        var point = EffectiveEdge;
        var width = region?.Width ?? 0;
        var height = region?.Height ?? 0;
        var dimensions = _precisionTool == PrecisionTool.Measure && region is not null
            ? MeasurementReadout(width, height, CurrentScale)
            : AppText.Format("OverlayUICapturePixels", width, height);
        if (IsMouseDragging && IsKeyDown(VirtualKey.Shift))
        {
            dimensions += $" · {_aspect.Id}";
        }
        var text = $"X {point.X} · Y {point.Y} · {dimensions}";
        SelectionReadout.Text = edgeInMagnifier || (_precisionTool == PrecisionTool.Measure && region is not null)
            ? dimensions : text;
        AutomationProperties.SetName(SelectionReadout, text);
    }

    private static string MeasurementReadout(int width, int height, double scale)
    {
        var area = (long)width * height;
        var diagonal = Math.Sqrt((double)width * width + (double)height * height);
        return AppText.Format("OverlayUIMeasureReadout", width, height, area, width / scale, height / scale,
            area / (scale * scale), diagonal, diagonal / scale);
    }

    private void UpdateCrosshair()
    {
        VirtualCrosshair.Visibility = _isInputOwner ? Visibility.Visible : Visibility.Collapsed;
        if (!_isInputOwner)
        {
            return;
        }

        var point = CrosshairPosition;
        var half = VirtualCrosshair.Width / 2;
        Canvas.SetLeft(VirtualCrosshair, point.X - half);
        Canvas.SetTop(VirtualCrosshair, point.Y - half);
    }

    private void UpdateSelectionHint()
    {
        HintPanel.Visibility = _showInstructions ? Visibility.Visible : Visibility.Collapsed;
        var hints = new List<string>();
        if (_requireFrozenBackdrop) hints.Add(AppText.Get("OverlayUIFrozen"));
        if (_precisionTool == PrecisionTool.Color)
        {
            hints.Add(AppText.Get("OverlayUIColorHint"));
        }
        else if (_snapMode)
        {
            hints.Add(_precisionTool switch
            {
                PrecisionTool.Measure => AppText.Get("OverlayUISnapMeasure"),
                PrecisionTool.Barcode => AppText.Get("OverlayUISnapScan"),
                _ => _confirmRegionSelection ? AppText.Get("OverlayUISnapReview") : AppText.Get("OverlayUISnapCapture"),
            });
            hints.Add(AppText.Get("OverlayUISnapHint"));
        }
        else if (_interaction.State == RegionSelectionState.Anchored)
        {
            hints.Add(AppText.Get("OverlayUIMoveCorner"));
            hints.Add(_precisionTool switch
            {
                PrecisionTool.Measure => AppText.Get("OverlayUIFinishMeasure"),
                PrecisionTool.Barcode => AppText.Get("OverlayUIFinishScan"),
                _ => _confirmRegionSelection ? AppText.Get("OverlayUIFinishReview") : AppText.Get("OverlayUIFinishCapture"),
            });
            if (_confirmRegionSelection) hints.Add(AppText.Get("OverlayUIConfirmCapture"));
        }
        else if (_interaction.State == RegionSelectionState.Ready)
        {
            hints.Add(AppText.Get("OverlayUIConfirmCapture"));
        }
        else if (_dragging)
        {
            hints.Add(AppText.Format("OverlayUIDragHint", _aspect.Id));
            hints.Add(_precisionTool switch
            {
                PrecisionTool.Measure => AppText.Get("OverlayUIReleaseMeasure"),
                PrecisionTool.Barcode => AppText.Get("OverlayUIReleaseScan"),
                _ => _confirmRegionSelection ? AppText.Get("OverlayUIReleaseReview") : AppText.Get("OverlayUIReleaseCapture"),
            });
            if (_confirmRegionSelection) hints.Add(AppText.Get("OverlayUIConfirmCapture"));
        }
        else if (_interaction.IsKeyboardOwned)
        {
            hints.Add(AppText.Get("OverlayUIAim"));
        }
        else
        {
            if (_precisionTool == PrecisionTool.Measure) hints.Add(AppText.Get("OverlayUISelectMeasure"));
            if (_precisionTool == PrecisionTool.Barcode) hints.Add(AppText.Get("OverlayUISelectScan"));
            hints.Add(AppText.Format("OverlayUIStartHint", _aspect.Id));
        }
        hints.Add(AppText.Get("OverlayUIEsc"));
        var text = string.Join(" · ", hints);
        HintText.Text = text;
        var readout = _isInputOwner ? AutomationProperties.GetName(SelectionReadout) : string.Empty;
        AutomationProperties.SetHelpText(FocusSurface,
            AppText.Format("OverlayUIKeyboardHelp", text, readout).Trim());
    }

    private Point PointForEdge((int X, int Y) edge) =>
        new(edge.X / CurrentScale, edge.Y / CurrentScale);

    private bool ValidateSelectionGeometry()
    {
        var current = App.Services.GetRequiredService<TinyClips.Core.Capture.IMonitorService>()
            .GetMonitors()
            .FirstOrDefault(monitor => monitor.HMonitor == _monitor.HMonitor);
        var valid = current is not null
            && current.X == _monitor.X && current.Y == _monitor.Y
            && current.Width == _monitor.Width && current.Height == _monitor.Height
            && current.DpiX == _monitor.DpiX && current.DpiY == _monitor.DpiY
            && AppWindow.Size.Width == _monitor.Width && AppWindow.Size.Height == _monitor.Height
            && (_backdropFrame is null
                || _backdropFrame.Width == current.Width && _backdropFrame.Height == current.Height)
            && (OverlayCanvas.ActualWidth <= 0
                || Math.Abs((OverlayCanvas.ActualWidth * CurrentScale) - current.Width) <= 2)
            && (OverlayCanvas.ActualHeight <= 0
                || Math.Abs((OverlayCanvas.ActualHeight * CurrentScale) - current.Height) <= 2);
        if (!valid)
        {
            Announce(AppText.Get("OverlayUIGeometryChanged"));
        }

        return valid;
    }

    internal void SetInputOwner(bool isOwner)
    {
        _isInputOwner = isOwner;
        // The ratio may have been picked on another display's overlay.
        _aspect = RegionDragGeometry.AspectRatio(_settings.RegionAspectRatio);
        UpdateInteractionVisual();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        // The last mouse move already includes arrows and slowing. Touch and pen supply
        // their final (possibly fractional) position with the release event.
        if (_freeform && e.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
        {
            _current = EventPosition(e);
            UpdateDrag();
        }
        _dragging = false;
        _mouseWarp = null;
        RootGrid.ReleasePointerCapture(e.Pointer);

        if (!_freeform)
        {
            if (_snapRect is { } snap)
            {
                SelectRegion(snap);
            }
            else if (_interaction.State == RegionSelectionState.Anchored)
            {
                FinishKeyboardSelection();
            }
            else if (_interaction.State != RegionSelectionState.Ready)
            {
                Complete(null);
            }
            return;
        }

        _moveHeld = false;
        UpdateMagnifier();
        var minimum = _precisionTool is null ? 2 : 1;
        if (_drag.Region is not { } region || region.Width < minimum || region.Height < minimum)
        {
            Complete(null);
            return;
        }

        SelectRegion(region);
    }

    private void SelectRegion(PixelRect? region)
    {
        if (region is not { Width: > 0, Height: > 0 } selected)
        {
            Complete(null);
            return;
        }

        if (!_confirmRegionSelection)
        {
            Complete(selected);
            return;
        }

        _onSelectionReview();
        if (!_interaction.ReviewMouseRegion(selected))
        {
            Complete(null);
            return;
        }

        ShowSelectionReview(selected);
    }

    private void ShowSelectionReview(PixelRect region)
    {
        _freeform = false;
        UpdateInteractionVisual();
        Announce(AppText.Format("OverlayUIReady", region.X, region.Y, region.Width, region.Height));
    }

    private void FinishKeyboardSelection()
    {
        if (!_interaction.FinishKeyboardSelection(_confirmRegionSelection))
        {
            return;
        }

        if (_interaction.State == RegionSelectionState.Complete)
        {
            Complete(_interaction.Region);
            return;
        }

        _onSelectionReview();
        ShowSelectionReview(_interaction.Region!.Value);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            _interaction.Cancel();
            Complete(null);
            return;
        }

        if (_waitingForDisplays || _completed || _closedByController || _keyboardOwner() is not { } owner)
        {
            return;
        }

        // Windows can leave focus on another display's overlay after they are all shown, so keys
        // go to the overlay that owns the selection and focus follows them there.
        if (owner != this)
        {
            owner.Activate();
        }

        owner.HandleKeyDown(e);
    }

    private void HandleKeyDown(KeyRoutedEventArgs e)
    {
        if (_completed || _closedByController)
        {
            return;
        }

        if (_precisionTool == PrecisionTool.Color)
        {
            if (e.Key is VirtualKey.M or VirtualKey.S)
            {
                e.Handled = true;
                return;
            }
            if (e.Key is VirtualKey.Space or VirtualKey.Enter)
            {
                e.Handled = true;
                var (_, pixel) = MagnifierTarget(_monitor.Width, _monitor.Height);
                SelectColor(pixel);
                return;
            }
        }

        if (e.Key == VirtualKey.M)
        {
            e.Handled = true;
            _onMagnifierKeyDown(e.KeyStatus.WasKeyDown);
            return;
        }

        if (e.Key == VirtualKey.Control)
        {
            if (!e.KeyStatus.WasKeyDown)
            {
                _onPrecisionKeyChanged(true);
            }
            return;
        }

        if (e.Key is VirtualKey.Shift or VirtualKey.Menu or VirtualKey.C)
        {
            // Alt alone would otherwise put the window into menu mode.
            e.Handled = e.Key != VirtualKey.Shift;
            if (IsMouseDragging && !e.KeyStatus.WasKeyDown)
            {
                UpdateDrag();
            }
            return;
        }

        var ratioIndex = e.Key switch
        {
            >= VirtualKey.Number1 and <= VirtualKey.Number5 => e.Key - VirtualKey.Number1,
            >= VirtualKey.NumberPad1 and <= VirtualKey.NumberPad5 => e.Key - VirtualKey.NumberPad1,
            _ => -1,
        };
        if (ratioIndex >= 0 && _precisionTool != PrecisionTool.Color)
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown)
            {
                SetAspectRatio(ratioIndex);
            }
            return;
        }

        if (e.Key == VirtualKey.S)
        {
            e.Handled = true;
            if (_interaction.State != RegionSelectionState.Aiming || _dragging)
            {
                return;
            }

            var repeat = e.KeyStatus.WasKeyDown;
            _onSnapKeyDown(repeat);
            if (!repeat)
            {
                Announce(_snapMode ? AppText.Get("OverlayUISnapOn") : AppText.Get("OverlayUISnapOff"));
            }
            return;
        }

        if (_snapMode && !_dragging && _interaction.State == RegionSelectionState.Aiming
            && e.Key is VirtualKey.Up or VirtualKey.Down)
        {
            e.Handled = true;
            _onSnapStep(e.Key == VirtualKey.Up ? 1 : -1);
            return;
        }

        if (e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)
        {
            e.Handled = true;
            var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            var delta = e.Key switch
            {
                VirtualKey.Left => (-1, 0),
                VirtualKey.Right => (1, 0),
                VirtualKey.Up => (0, -1),
                _ => (0, 1),
            };
            if (_dragging)
            {
                var step = shift ? 10 : 1;
                NudgeDraggedPointer(delta.Item1 * step, delta.Item2 * step);
                return;
            }

            if (_snapMode)
            {
                return;
            }

            _onKeyboardSelectionStarted(this);
            _interaction.MoveByKeyboard(delta.Item1, delta.Item2, shift);
            MoveCursorToAim();
            UpdateInteractionVisual();
            return;
        }

        if (e.Key == VirtualKey.Space)
        {
            e.Handled = true;
            if (_dragging)
            {
                if (IsMouseDragging && !_moveHeld)
                {
                    _moveHeld = true;
                    UpdateMagnifier();
                    UpdateSelectionHint();
                }

                return;
            }

            var priorState = _interaction.State;
            _onKeyboardSelectionStarted(this);
            var changed = _interaction.HandleSpace(
                e.KeyStatus.WasKeyDown,
                requireConfirmation: _confirmRegionSelection);
            if (_interaction.State == RegionSelectionState.Complete)
            {
                Complete(_interaction.Region);
                return;
            }

            UpdateInteractionVisual();
            if (!e.KeyStatus.WasKeyDown && priorState == RegionSelectionState.Aiming
                && _interaction.State == RegionSelectionState.Anchored)
            {
                Announce(AppText.Format("OverlayUIStartSet", _interaction.Aim.X, _interaction.Aim.Y));
            }
            else if (!e.KeyStatus.WasKeyDown && priorState == RegionSelectionState.Anchored)
            {
                if (_interaction.State == RegionSelectionState.Ready)
                {
                    var region = _interaction.Region!.Value;
                    Announce(AppText.Format("OverlayUIReady", region.X, region.Y, region.Width, region.Height));
                }
                else if (!changed)
                {
                    Announce(AppText.Get("OverlayUIChangeCorner"));
                }
            }
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            if (_snapMode && !_dragging && _interaction.State == RegionSelectionState.Aiming)
            {
                e.Handled = true;
                _onSnapCommit();
                return;
            }

            if (_interaction.State is RegionSelectionState.Ready)
            {
                e.Handled = true;
                if (!ValidateSelectionGeometry())
                {
                    Complete(null);
                }
                else if (_interaction.Confirm())
                {
                    Complete(_interaction.Region);
                }
            }
        }
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Control:
                _onPrecisionKeyChanged(false);
                break;
            case VirtualKey.Space when _moveHeld:
                e.Handled = true;
                _moveHeld = false;
                if (IsMouseDragging)
                {
                    MovePointerToCorner();
                    UpdateDrag();
                }
                break;
            case VirtualKey.Shift or VirtualKey.Menu or VirtualKey.C:
                e.Handled = e.Key != VirtualKey.Shift;
                if (_keyboardOwner() is { IsMouseDragging: true } owner)
                {
                    owner.UpdateDrag();
                }
                break;
        }
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(OverlayCanvas).Properties.MouseWheelDelta;
        if (delta != 0 && _onSnapWheel(this, delta > 0 ? 1 : -1))
        {
            e.Handled = true;
        }
    }

    /// <summary>Turns snap mode on or off for this overlay; the controller drives the highlight.</summary>
    internal void SetSnapMode(bool active)
    {
        _snapMode = active;
        if (!active)
        {
            ClearSnapHighlight();
        }
        UpdateSelectionHint();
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
        SnapLabel.Visibility = _showInstructions && !string.IsNullOrEmpty(label) ? Visibility.Visible : Visibility.Collapsed;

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
    internal bool IsKeyboardOwned => _interaction.IsKeyboardOwned;
    internal bool CanTransferMonitor => !_dragging && _interaction.State == RegionSelectionState.Aiming;
    internal (int X, int Y) AimDesktopPoint =>
        (_monitor.X + _interaction.Aim.X, _monitor.Y + _interaction.Aim.Y);
    internal bool HasSnapHighlight => _snapMode && _snapRect is not null;

    internal void CompleteSnap()
    {
        if (_snapMode && !_dragging && _snapRect is { } snap)
        {
            SelectRegion(snap);
        }
    }

    internal void SetMagnifierActive(bool active, bool allowed)
    {
        _magnifierActive = active;
        _magnifierAllowed = allowed;
        if (active && allowed && !UsesStoredEdge && !_dragging && GetCursorPos(out var cursor)
            && cursor.X >= _monitor.X && cursor.X < _monitor.X + _monitor.Width
            && cursor.Y >= _monitor.Y && cursor.Y < _monitor.Y + _monitor.Height)
        {
            _current = MousePosition(cursor.X, cursor.Y);
        }
        UpdateMagnifier();
    }

    private double CurrentScale => RootGrid.XamlRoot?.RasterizationScale is > 0 and var scale
        ? scale
        : _monitor.ScaleFactor;

    private bool MagnifierShown => _magnifierActive || ShowsMoveMagnifiers;

    private bool MagnifierAvailable
    {
        get
        {
            var scale = CurrentScale;
            var frame = _backdropFrame;
            return !_magnifierFailed && frame is not null
                && frame.Width == _monitor.Width && frame.Height == _monitor.Height
                && AppWindow.Size.Width == _monitor.Width && AppWindow.Size.Height == _monitor.Height
                && Math.Abs((OverlayCanvas.ActualWidth * scale) - _monitor.Width) <= 2
                && Math.Abs((OverlayCanvas.ActualHeight * scale) - _monitor.Height) <= 2;
        }
    }

    /// <summary>
    /// Shows the pointer magnifier when M turned it on or Space is moving the region, and the
    /// second magnifier on the opposite corner only while Space moves the region.
    /// </summary>
    private void UpdateMagnifier()
    {
        if (!MagnifierShown || !_magnifierAllowed || _completed || _closedByController
            || !_rootLoaded || !_backdropReady || OverlayCanvas.ActualWidth <= 0 || OverlayCanvas.ActualHeight <= 0)
        {
            Magnifier.Visibility = Visibility.Collapsed;
            StartMagnifier.Visibility = Visibility.Collapsed;
            UpdateCoordinateReadout(edgeInMagnifier: false);
            return;
        }

        var available = MagnifierAvailable;
        var showEdge = _showInstructions && available;
        var height = showEdge ? 204 : 180;
        UpdateCoordinateReadout(showEdge);
        MagnifierFooter.Visibility = StartMagnifierFooter.Visibility = showEdge ? Visibility.Visible : Visibility.Collapsed;
        if (showEdge)
        {
            var edge = EffectiveEdge;
            MagnifierFooter.Content = $"{edge.X}, {edge.Y} px";
        }

        if (!available && !_magnifierFailureLogged)
        {
            _magnifierFailureLogged = true;
            CaptureFlowTrace.Mark($"region: magnifier unavailable for {_monitor.DeviceName} (missing or mismatched backdrop/display geometry)");
            System.Diagnostics.Debug.WriteLine($"Region magnifier unavailable for {_monitor.DeviceName}: missing or mismatched backdrop/display geometry.");
            var peer = FrameworkElementAutomationPeer.FromElement(FocusSurface);
            peer?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.ImportantMostRecent,
                AppText.Get("OverlayUIMagnifierFallback"),
                "TinyClipsRegionMagnifier");
        }

        var position = CrosshairPosition;
        (double X, double Y) location;
        (double X, double Y)? secondary = null;
        if (ShowsMoveMagnifiers && available && _drag.Region is { } region)
        {
            var edge = RegionDragGeometry.OppositeCorner(region, _drag.ActiveEdge).Edge;
            var opposite = PointForEdge(edge);
            if (showEdge)
            {
                StartMagnifierFooter.Content = $"{edge.X}, {edge.Y} px";
            }
            (location, secondary) = RegionSelectionGeometry.PlaceMagnifiers(
                (position.X, position.Y), (opposite.X, opposite.Y), OverlayCanvas.ActualWidth, OverlayCanvas.ActualHeight,
                MagnifierWidth, height, 20);
        }
        else
        {
            location = RegionSelectionGeometry.PlaceMagnifier(
                position.X, position.Y, OverlayCanvas.ActualWidth, OverlayCanvas.ActualHeight,
                MagnifierWidth, height, 20);
        }
        if (secondary is { } start)
        {
            Canvas.SetLeft(StartMagnifier, start.X);
            Canvas.SetTop(StartMagnifier, start.Y);
            StartMagnifierCanvas.Invalidate();
        }
        StartMagnifier.Visibility = secondary is null ? Visibility.Collapsed : Visibility.Visible;
        Canvas.SetLeft(Magnifier, location.X);
        Canvas.SetTop(Magnifier, location.Y);
        MagnifierUnavailable.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
        MagnifierCanvas.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (available)
        {
            MagnifierCanvas.Invalidate();
        }

        Magnifier.Visibility = Visibility.Visible;
    }

    private void OnMagnifierDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var frame = _backdropFrame;
        if (!MagnifierShown || frame is null || _magnifierFailed)
        {
            return;
        }

        var (edge, pixel) = MagnifierTarget(frame.Width, frame.Height);
        DrawMagnifier(sender, args, frame, edge, pixel);
    }

    private void OnStartMagnifierDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var frame = _backdropFrame;
        if (!ShowsMoveMagnifiers || frame is null || _magnifierFailed || _drag.Region is not { } region)
        {
            return;
        }

        var corner = RegionDragGeometry.OppositeCorner(region, _drag.ActiveEdge);
        var pixel = (
            Math.Clamp(corner.Pixel.X, 0, frame.Width - 1),
            Math.Clamp(corner.Pixel.Y, 0, frame.Height - 1));
        DrawMagnifier(sender, args, frame, corner.Edge, pixel);
    }

    private void DrawMagnifier(
        CanvasControl sender, CanvasDrawEventArgs args, CapturedFrame frame, (int X, int Y) edge, (int X, int Y) pixel)
    {
        try
        {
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
            var selectedRegion = IsMouseDragging ? _drag.Region : _interaction.Region;
            if (selectedRegion is { } selection)
            {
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
            DispatcherQueue.TryEnqueue(UpdateMagnifier);
        }
    }

    private ((int X, int Y) Edge, (int X, int Y) Pixel) MagnifierTarget(int width, int height)
    {
        var edge = EffectiveEdge;
        if (!UsesStoredEdge && _precisionTool == PrecisionTool.Color)
        {
            return (edge, _current.Pixel);
        }
        if (IsMouseDragging && _drag.Region is { } region)
        {
            return (edge, RegionDragGeometry.CornerPixel(region, edge));
        }
        return (edge, RegionSelectionGeometry.PixelAtEdge(edge.X, edge.Y, width, height));
    }

    private void SelectColor((int X, int Y) pixel) => Complete(new PixelRect(pixel.X, pixel.Y, 1, 1));

    private void Complete(PixelRect? region)
    {
        if (_completed)
        {
            return;
        }

        if (region is not null && !ValidateSelectionGeometry())
        {
            region = null;
        }

        _completed = true;
        EndPrecisionPointer();
        if (region is null)
        {
            _interaction.Cancel();
        }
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
        EndPrecisionPointer();
        _magnifierActive = false;
        MagnifierCanvas.Draw -= OnMagnifierDraw;
        MagnifierCanvas.RemoveFromVisualTree();
        StartMagnifierCanvas.Draw -= OnStartMagnifierDraw;
        StartMagnifierCanvas.RemoveFromVisualTree();
        RootGrid.Loaded -= OnRootGridLoaded;
        Activated -= OnActivated;
        Closed -= OnClosed;
        if (_closedByController || _completed)
        {
            return;
        }

        _completed = true;
        _dragging = false;
        _interaction.Cancel();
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

    private static bool SetWindowAlpha(nint hwnd, byte alpha)
    {
        var exStyle = (long)GetWindowLongPtr(hwnd);
        SetWindowLongPtr(hwnd, (nint)(exStyle | WsExLayered));
        return SetLayeredWindowAttributes(hwnd, 0, alpha, LwaAlpha);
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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern int ShowCursor([MarshalAs(UnmanagedType.Bool)] bool show);
}
