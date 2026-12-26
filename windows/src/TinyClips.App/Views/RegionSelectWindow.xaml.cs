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
    private const string DefaultHint = "Drag or use arrows · Space to start · Esc to cancel";
    private const string SnapHint = "Click to capture the highlighted area · Scroll or ↑ ↓ for larger or smaller · Drag for a custom region · S to stop snapping · Esc to cancel";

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
    private readonly Action _onPrecisionKeyDown;
    private readonly RegionSelectionInteraction _interaction;
    private readonly bool _confirmRegionSelection;
    private readonly bool _showInstructions;
    private readonly bool _requireFrozenBackdrop;
    private readonly PrecisionTool? _precisionTool;
    private readonly Task _backdropUpload;
    private bool _waitingForDisplays;
    private readonly nint _hwnd;
    private CapturedFrame? _backdropFrame;
    private Point _start;
    private Point _current;
    private Point? _lastMousePosition;
    private PixelRect? _mouseRegion;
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
    private (int X, int Y) _anchorEdge;
    private (int X, int Y)? _lastPointerEdge;
    /// <summary>How far the dragged corner is from the pointer, after Space moved the region into the frame.</summary>
    private (int X, int Y) _cornerOffset;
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
        Action onPrecisionKeyDown,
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
        _onPrecisionKeyDown = onPrecisionKeyDown;
        _confirmRegionSelection = confirmRegionSelection;
        _showInstructions = showInstructions;
        _requireFrozenBackdrop = requireFrozenBackdrop;
        _precisionTool = precisionTool;
        _waitingForDisplays = requireFrozenBackdrop;
        _interaction = new RegionSelectionInteraction(monitor.Width, monitor.Height, initialX, initialY);
        _settings = App.Services.GetRequiredService<TinyClips.Core.Services.ICaptureSettings>();
        _precision = new RegionPrecisionPointer(_settings.RegionSlowPointerPercent / 100.0);
        _aspect = RegionDragGeometry.AspectRatio(_settings.RegionAspectRatio);
        _current = new Point(initialX / monitor.ScaleFactor, initialY / monitor.ScaleFactor);
        if (GetCursorPos(out var cursor))
        {
            _lastMousePosition = new Point(cursor.X, cursor.Y);
        }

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
        _backdropUpload = ShowBackdropWhenReadyAsync();
    }

    internal static Action ShowCaptureHelper(MonitorInfo monitor)
    {
        var helper = new Window { Title = "Tiny Clips capture helper", Content = new Grid() };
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
                Announce("Screen frozen. Select a region to capture.");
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

        _start = e.GetCurrentPoint(OverlayCanvas).Position;
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && GetCursorPos(out var cursor))
        {
            _start = ScreenToOverlay(cursor.X, cursor.Y);
        }

        _current = _start;
        if (_precisionTool == PrecisionTool.Color)
        {
            var (_, pixel) = MagnifierTarget(_monitor.Width, _monitor.Height);
            SelectColor(pixel);
            return;
        }

        _anchorEdge = ToEdge(_start);
        _lastPointerEdge = null;
        _cornerOffset = (0, 0);
        _moveHeld = false;
        _dragging = true;
        RootGrid.CapturePointer(e.Pointer);
        _mouseRegion = null;

        // Over a snap highlight the press may be a click on that area; the freeform rectangle
        // only takes over once the pointer actually drags.
        if (_snapRect is null && _interaction.State is not (RegionSelectionState.Anchored or RegionSelectionState.Ready))
        {
            var startEdge = ToEdge(_start);
            _interaction.BeginMouseSelection(startEdge.X, startEdge.Y);
            BeginFreeform();
        }

        UpdateMagnifier(_current);
    }

    private void BeginFreeform()
    {
        if (_snapRect is not null
            || _interaction.State is RegionSelectionState.Anchored or RegionSelectionState.Ready
            || _interaction.IsKeyboardOwned)
        {
            var startEdge = ToEdge(_start);
            _interaction.BeginMouseSelection(startEdge.X, startEdge.Y);
        }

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
        UpdateSelectionHint();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_waitingForDisplays)
        {
            return;
        }

        _current = e.GetCurrentPoint(OverlayCanvas).Position;
        // WinUI can deliver a move late, after an arrow nudge or slow-pointer warp has already
        // moved the cursor; the real cursor position is the truth for the mouse.
        var isMouse = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
        if (isMouse && GetCursorPos(out var cursor))
        {
            cursor = ApplyPrecisionPointer(cursor, e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control));
            _current = ScreenToOverlay(cursor.X, cursor.Y);
        }

        if (!_dragging)
        {
            var pointerPosition = _current;
            var moved = isMouse && HasMouseMoved(_current);
            if (moved || _snapMode && _isInputOwner)
            {
                var hoverScale = CurrentScale;
                _onHover(this,
                    _monitor.X + (int)Math.Floor(pointerPosition.X * hoverScale),
                    _monitor.Y + (int)Math.Floor(pointerPosition.Y * hoverScale));
                _current = pointerPosition;
            }

            if (_isInputOwner)
            {
                var edge = ToEdge(_current);
                if (_interaction.State == RegionSelectionState.Ready)
                {
                    _current = PointForEdge(_interaction.Aim);
                }
                else if (!_interaction.IsKeyboardOwned || moved)
                {
                    _interaction.MoveByMouse(edge.X, edge.Y);
                    if (_interaction.IsKeyboardOwned && _interaction.State == RegionSelectionState.Anchored)
                    {
                        _current = PointForEdge(_interaction.Aim);
                    }

                    UpdateInteractionVisual();
                }
                else
                {
                    _current = PointForEdge(_interaction.Aim);
                }
            }

            UpdateMagnifier(_current);
            return;
        }

        UpdateDrag();
    }

    private void UpdateDrag()
    {
        var pointerEdge = ToEdge(_current);
        if (!_freeform)
        {
            if (Math.Abs(_current.X - _start.X) < SnapClickSlop && Math.Abs(_current.Y - _start.Y) < SnapClickSlop)
            {
                _lastPointerEdge = pointerEdge;
                UpdateMagnifier(_current);
                return;
            }

            BeginFreeform();
        }

        // Space moves the shown region with the pointer; at the frame it stops and keeps its size,
        // also when the frame had already shrunk it.
        PixelRect region;
        if (_moveHeld && _lastPointerEdge is { } previous)
        {
            var previousCorner = DragCorner(previous);
            var current = _mouseRegion ?? ShapedRegion(_anchorEdge, previousCorner);
            (region, _anchorEdge, var corner) = RegionDragGeometry.MoveRegion(
                current, _anchorEdge, previousCorner, pointerEdge.X - previous.X, pointerEdge.Y - previous.Y,
                IsKeyDown(VirtualKey.Menu), _monitor.Width, _monitor.Height);
            _cornerOffset = (corner.X - pointerEdge.X, corner.Y - pointerEdge.Y);
        }
        else
        {
            region = ShapedRegion(_anchorEdge, DragCorner(pointerEdge));
        }

        _lastPointerEdge = pointerEdge;
        _mouseRegion = region;
        RenderSelection(region);
        UpdateCoordinateReadout(region);
        UpdateCrosshair();
        UpdateSelectionHint();
        RefreshMagnifiers();
    }

    private PixelRect ShapedRegion((int X, int Y) anchor, (int X, int Y) corner) =>
        RegionDragGeometry.Region(
            anchor, corner,
            fromCenter: IsKeyDown(VirtualKey.Menu),
            ratio: IsKeyDown(VirtualKey.Shift) ? _aspect : null,
            _monitor.Width, _monitor.Height);

    private (int X, int Y) DragCorner((int X, int Y) pointer) =>
        (pointer.X + _cornerOffset.X, pointer.Y + _cornerOffset.Y);

    /// <summary>
    /// The region corner the magnifier and crosshair follow while dragging. A locked ratio or the
    /// frame can stop the region short of the pointer.
    /// </summary>
    private (int X, int Y) DraggedRegionCorner(PixelRect region, (int X, int Y) pointer) =>
        RegionDragGeometry.NearestCorner(region, DragCorner(pointer));

    private bool UsesStoredEdge =>
        _interaction.IsKeyboardOwned || _interaction.State is RegionSelectionState.Anchored or RegionSelectionState.Ready;

    /// <summary>
    /// After Space stopped the region at the frame, puts the pointer back on the dragged corner,
    /// so the drag carries on from where the region is.
    /// </summary>
    private void MovePointerToCorner()
    {
        if (_cornerOffset == (0, 0) || _lastPointerEdge is not { } pointer)
        {
            return;
        }

        var corner = DragCorner(pointer);
        var x = _monitor.X + Math.Clamp(corner.X, 0, _monitor.Width - 1);
        var y = _monitor.Y + Math.Clamp(corner.Y, 0, _monitor.Height - 1);
        if (!SetCursorPos(x, y))
        {
            return;
        }

        _precision.Rebase(x, y);
        _current = ScreenToOverlay(x, y);
        var moved = ToEdge(_current);
        _cornerOffset = (corner.X - moved.X, corner.Y - moved.Y);
        _lastPointerEdge = moved;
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
        Announce($"Shift locks the region to {_aspect.Id}");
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
    private CursorPoint ApplyPrecisionPointer(CursorPoint cursor, bool active)
    {
        if (!active)
        {
            EndPrecisionPointer();
            return cursor;
        }

        // The warp back would show as the cursor hopping a pixel and returning; hide it and let
        // the crosshair show the slowed position instead.
        SetCursorHidden(true);
        if (_precision.Next(cursor.X, cursor.Y) is { } target && SetCursorPos(target.X, target.Y))
        {
            return new CursorPoint { X = target.X, Y = target.Y };
        }

        return cursor;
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

    private void EndPrecisionPointer()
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

    private Point ScreenToOverlay(int x, int y) =>
        new((x - _monitor.X) / CurrentScale, (y - _monitor.Y) / CurrentScale);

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
        _current = ScreenToOverlay(x, y);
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
            _lastMousePosition = new Point(x, y);
            _precision.Rebase(x, y);
        }
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        // The next overlay hides the cursor itself; showing it here keeps the hides balanced.
        if (!_dragging)
        {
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

        if (_interaction.IsKeyboardOwned || _interaction.State is RegionSelectionState.Anchored or RegionSelectionState.Ready)
        {
            _current = PointForEdge(_interaction.Aim);
        }

        var region = _dragging && _freeform ? _mouseRegion : _interaction.Region;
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

        UpdateCoordinateReadout(region);
        UpdateCrosshair();
        UpdateSelectionHint();
        if (_magnifierActive)
        {
            UpdateMagnifier(_current);
        }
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

    private void UpdateCoordinateReadout(PixelRect? region)
    {
        SelectionReadoutPanel.Visibility = _isInputOwner && _showInstructions ? Visibility.Visible : Visibility.Collapsed;
        if (!_isInputOwner)
        {
            return;
        }

        var point = _dragging && _freeform ? ToEdge(_current) : _interaction.Aim;
        var width = region?.Width ?? 0;
        var height = region?.Height ?? 0;
        var text = _precisionTool == PrecisionTool.Measure && region is { } measurement
            ? PrecisionCapture.Measure(measurement, CurrentScale)
            : $"X {point.X} · Y {point.Y} · {width} × {height} capture px";
        if (IsMouseDragging && IsKeyDown(VirtualKey.Shift))
        {
            text += $" · {_aspect.Id}";
        }
        SelectionReadout.Text = text;
        AutomationProperties.SetName(SelectionReadout, text);
    }

    private void UpdateCrosshair()
    {
        VirtualCrosshair.Visibility = _isInputOwner ? Visibility.Visible : Visibility.Collapsed;
        if (!_isInputOwner)
        {
            return;
        }

        var point = UsesStoredEdge
            ? PointForEdge(_interaction.Aim)
            : IsMouseDragging && _mouseRegion is { } region
                ? PointForEdge(DraggedRegionCorner(region, ToEdge(_current)))
                : _current;
        var half = VirtualCrosshair.Width / 2;
        Canvas.SetLeft(VirtualCrosshair, point.X - half);
        Canvas.SetTop(VirtualCrosshair, point.Y - half);
    }

    private void UpdateSelectionHint()
    {
        HintPanel.Visibility = _showInstructions ? Visibility.Visible : Visibility.Collapsed;
        var verb = _precisionTool switch { PrecisionTool.Measure => "measure", PrecisionTool.Barcode => "scan", _ => "capture" };
        var text = _precisionTool == PrecisionTool.Color
            ? "Click or press Enter to copy color · Arrows to aim · Esc to cancel"
            : _snapMode
            ? SnapHint
            : _interaction.State switch
            {
                RegionSelectionState.Anchored =>
                    _confirmRegionSelection
                        ? "Move to the other corner · Space or click to finish · Enter to capture · Esc to cancel"
                        : $"Move to the other corner · Space or click to {verb} · Esc to cancel",
                RegionSelectionState.Ready =>
                    "Enter to capture · Esc to cancel",
                _ when _dragging =>
                    $"Space moves · Shift locks {_aspect.Id} (1–5 change) · Alt from center · Arrows nudge · Ctrl slows · "
                    + (_confirmRegionSelection ? "Release to review · Enter to capture" : $"Release to {verb}") + " · Esc cancels",
                _ when _interaction.IsKeyboardOwned =>
                    "Arrows to move · Shift for 10 px · Space to start · Esc to cancel",
                _ => (_precisionTool is null ? "" : $"Select an area to {verb} · ")
                    + DefaultHint + $" · Ctrl to slow · Shift locks {_aspect.Id} (1–5) · S to snap · M to magnify",
            };
        if (_requireFrozenBackdrop)
        {
            text = "Screen frozen · " + text;
        }
        HintText.Text = text;
        var readout = _isInputOwner ? SelectionReadout.Text : string.Empty;
        AutomationProperties.SetHelpText(FocusSurface,
            $"{text} Arrow keys move one capture pixel, also while dragging; hold Shift to move ten. Hold Ctrl to slow the mouse pointer. {readout}".Trim());
    }

    private (int X, int Y) ToEdge(Point point) =>
        RegionSelectionGeometry.Boundary(point.X, point.Y, CurrentScale, _monitor.Width, _monitor.Height);

    private Point PointForEdge((int X, int Y) edge) =>
        new(edge.X / CurrentScale, edge.Y / CurrentScale);

    private bool HasMouseMoved(Point point)
    {
        var screenPoint = new Point(
            _monitor.X + (point.X * CurrentScale),
            _monitor.Y + (point.Y * CurrentScale));
        var moved = _lastMousePosition is not { } previous
            || Math.Abs(screenPoint.X - previous.X) > 0.25
            || Math.Abs(screenPoint.Y - previous.Y) > 0.25;
        _lastMousePosition = screenPoint;
        return moved;
    }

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
            Announce("Display geometry changed. The region was cancelled so its capture-pixel coordinates are not reused on a different display.");
        }

        return valid;
    }

    internal void SetInputOwner(bool isOwner)
    {
        _isInputOwner = isOwner;
        // The ratio may have been picked on another display's overlay.
        _aspect = RegionDragGeometry.AspectRatio(_settings.RegionAspectRatio);
        if (isOwner && !_interaction.IsKeyboardOwned && _interaction.State == RegionSelectionState.Aiming)
        {
            _current = PointForEdge(_interaction.Aim);
        }
        UpdateInteractionVisual();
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

        // For the mouse, the last handled move already has the arrow nudges and the slowed pointer
        // in it; the real cursor may have moved on since the button went up.
        var point = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse
            ? _current
            : e.GetCurrentPoint(OverlayCanvas).Position;

        // The region is the last one drawn, so Space, Alt and Shift still apply at release.
        _dragging = true;
        _current = new Point(
            Math.Clamp(point.X, 0, OverlayCanvas.ActualWidth),
            Math.Clamp(point.Y, 0, OverlayCanvas.ActualHeight));
        UpdateDrag();
        _dragging = false;
        _moveHeld = false;
        RefreshMagnifiers();
        var minimum = _precisionTool is null ? 2 : 1;
        if (_mouseRegion is not { } region || region.Width < minimum || region.Height < minimum)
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
        _mouseRegion = region;
        _freeform = false;
        UpdateInteractionVisual();
        Announce($"Region ready: {region.X}, {region.Y}, {region.Width} by {region.Height} capture pixels. Press Enter to capture or Escape to cancel.");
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
                _onPrecisionKeyDown();
            }
            return;
        }

        if (e.Key is VirtualKey.Shift or VirtualKey.Menu)
        {
            // Alt alone would otherwise put the window into menu mode.
            e.Handled = e.Key == VirtualKey.Menu;
            if (IsMouseDragging)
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
                Announce(_snapMode ? "Snapping on" : "Snapping off");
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
                    RefreshMagnifiers();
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
                Announce($"First corner set at {_interaction.Aim.X}, {_interaction.Aim.Y} capture pixels. Move to the opposite corner and press Space.");
            }
            else if (!e.KeyStatus.WasKeyDown && priorState == RegionSelectionState.Anchored)
            {
                if (_interaction.State == RegionSelectionState.Ready)
                {
                    var region = _interaction.Region!.Value;
                    Announce($"Region ready: {region.X}, {region.Y}, {region.Width} by {region.Height} capture pixels. Press Enter to capture or Escape to cancel.");
                }
                else if (!changed)
                {
                    Announce("The selection is zero-size. Move the crosshair at least one pixel on both axes before setting the second corner.");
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
                EndPrecisionPointer();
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
            case VirtualKey.Shift or VirtualKey.Menu:
                e.Handled = e.Key == VirtualKey.Menu;
                if (IsMouseDragging)
                {
                    UpdateDrag();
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
        if (!active || !allowed)
        {
            Magnifier.Visibility = Visibility.Collapsed;
            return;
        }

        if (_interaction.IsKeyboardOwned || _interaction.State is RegionSelectionState.Anchored or RegionSelectionState.Ready)
        {
            _current = PointForEdge(_interaction.Aim);
            UpdateMagnifier(_current);
        }
        else if (_dragging)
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
    private void RefreshMagnifiers()
    {
        if (MagnifierShown)
        {
            UpdateMagnifier(_current);
        }
        else
        {
            Magnifier.Visibility = Visibility.Collapsed;
        }

        UpdateStartMagnifier();
    }

    private void UpdateStartMagnifier()
    {
        if (!ShowsMoveMagnifiers || !_magnifierAllowed || _completed || _closedByController
            || !_rootLoaded || !_backdropReady || _mouseRegion is not { } region
            || OverlayCanvas.ActualWidth <= 0 || OverlayCanvas.ActualHeight <= 0 || !MagnifierAvailable)
        {
            StartMagnifier.Visibility = Visibility.Collapsed;
            return;
        }

        var corner = RegionDragGeometry.OppositeCorner(region, DragCorner(ToEdge(_current))).Edge;
        var point = PointForEdge(corner);
        var location = RegionSelectionGeometry.PlaceMagnifier(
            point.X, point.Y, OverlayCanvas.ActualWidth, OverlayCanvas.ActualHeight,
            MagnifierWidth, MagnifierHeight, 20);
        Canvas.SetLeft(StartMagnifier, location.X);
        Canvas.SetTop(StartMagnifier, location.Y);
        StartMagnifierCanvas.Invalidate();
        StartMagnifier.Visibility = Visibility.Visible;
    }

    private void UpdateMagnifier(Point position)
    {
        if (!MagnifierShown || !_magnifierAllowed || _completed || _closedByController
            || !_rootLoaded || !_backdropReady || OverlayCanvas.ActualWidth <= 0 || OverlayCanvas.ActualHeight <= 0)
        {
            return;
        }

        if (!UsesStoredEdge && IsMouseDragging && _mouseRegion is { } region)
        {
            position = PointForEdge(DraggedRegionCorner(region, ToEdge(position)));
        }

        var available = MagnifierAvailable;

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
        if (!ShowsMoveMagnifiers || frame is null || _magnifierFailed || _mouseRegion is not { } region)
        {
            return;
        }

        var corner = RegionDragGeometry.OppositeCorner(region, DragCorner(ToEdge(_current)));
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
            var selectedRegion = _dragging && _freeform
                ? _mouseRegion
                : _interaction.Region;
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
            DispatcherQueue.TryEnqueue(() => UpdateMagnifier(_current));
        }
    }

    private ((int X, int Y) Edge, (int X, int Y) Pixel) MagnifierTarget(int width, int height)
    {
        var edge = UsesStoredEdge
            ? _interaction.Aim
            : RegionSelectionGeometry.Boundary(_current.X, _current.Y, CurrentScale, width, height);
        if (!UsesStoredEdge && _precisionTool == PrecisionTool.Color)
        {
            return (edge, RegionSelectionGeometry.PixelAt(_current.X, _current.Y, CurrentScale, width, height));
        }
        if (!UsesStoredEdge && IsMouseDragging && _mouseRegion is { } region)
        {
            edge = DraggedRegionCorner(region, edge);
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
