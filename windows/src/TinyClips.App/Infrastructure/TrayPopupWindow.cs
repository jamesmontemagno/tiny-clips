using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace TinyClips.App;

// A lightweight, borderless "quick access" popup (PowerToys-style) shown next to the
// system tray icon. It light-dismisses when it loses focus and hosts custom WinUI content.
internal sealed class TrayPopupWindow : Window
{
    private readonly AppWindow _appWindow;
    private readonly nint _hwnd;
    private bool _hideRequested;

    public TrayPopupWindow(UIElement content)
    {
        Title = "Tiny Clips";
        _hwnd = WindowNative.GetWindowHandle(this);
        var id = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(id);

        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        _appWindow.SetPresenter(presenter);
        _appWindow.IsShownInSwitchers = false;

        SystemBackdrop = new DesktopAcrylicBackdrop();
        Content = content;

        WindowCaptureVisibility.Register(this);

        Activated += OnActivated;
        Closed += OnClosed;
        _appWindow.Hide();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated)
        {
            Hide();
        }
    }

    private void OnClosed(object sender, WindowEventArgs e)
    {
        // Unsubscribe so a stale Activated notification cannot reach a closed _appWindow.
        Activated -= OnActivated;
        Closed -= OnClosed;
    }

    public bool IsOpen => _appWindow.IsVisible;

    public void Hide()
    {
        // A hide already in progress waits for its flyouts to finish closing; a second request
        // (e.g. deactivation after a menu item opens another window) must not skip that wait.
        if (_hideRequested)
        {
            return;
        }

        _hideRequested = true;
        if (!_appWindow.IsVisible)
        {
            return;
        }

        // Hiding the window while one of its flyouts (Open folders / Recent) is still open
        // leaves an empty white frame on screen once the flyout finishes closing. Close the
        // flyouts first and hide the window only after they have gone.
        var openPopups = Content.XamlRoot is { } root
            ? VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            : [];
        if (openPopups.Count == 0)
        {
            _appWindow.Hide();
            return;
        }

        foreach (var popup in openPopups)
        {
            popup.Closed -= OnPopupClosed;
            popup.Closed += OnPopupClosed;
            popup.IsOpen = false;
        }
    }

    private void OnPopupClosed(object? sender, object e)
    {
        if (sender is Popup popup)
        {
            popup.Closed -= OnPopupClosed;
        }

        // Let the flyout finish closing (focus restore, owner reactivation) before hiding.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_hideRequested || !_appWindow.IsVisible)
            {
                return;
            }

            if (Content.XamlRoot is { } root && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Count > 0)
            {
                return;
            }

            _appWindow.Hide();
        });
    }

    public void Resize(double logicalWidth, double logicalHeight)
    {
        var scale = Content.XamlRoot?.RasterizationScale ?? 1;
        var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var position = _appWindow.Position;
        _appWindow.MoveAndResize(AppWindowPlacement.ClampToWorkArea(
            area, position.X, position.Y,
            AppWindowPlacement.DipToPixels(logicalWidth, scale),
            AppWindowPlacement.DipToPixels(logicalHeight, scale)));
    }

    // Shows the popup anchored just above-left of the cursor (the tray sits at the
    // bottom-right of the screen), clamped to the work area of the active monitor. The height
    // is what the content needs at this width: only now are its controls in the window, with
    // their templates and the text size chosen in Windows, so the height given is the fallback.
    public void ShowNearCursor(double logicalWidth, double logicalHeight)
    {
        if (MeasureContentHeight(logicalWidth) is var measured and > 0)
        {
            logicalHeight = measured;
        }

        RectInt32 area;
        if (GetCursorPos(out var pt))
        {
            area = DisplayArea.GetFromPoint(
                new PointInt32(pt.X, pt.Y),
                DisplayAreaFallback.Nearest).WorkArea;
        }
        else
        {
            area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            pt.X = area.X + area.Width;
            pt.Y = area.Y + area.Height;
        }

        var target = AppWindowPlacement.PrepareForTargetWorkArea(_appWindow, _hwnd, area);
        var width = AppWindowPlacement.DipToPixels(logicalWidth, target.Scale);
        var height = AppWindowPlacement.DipToPixels(logicalHeight, target.Scale);
        var rect = AppWindowPlacement.ClampToWorkArea(
            target.WorkArea,
            pt.X - width,
            pt.Y - height,
            width,
            height);

        _appWindow.MoveAndResize(rect);
        _hideRequested = false;
        _appWindow.Show();
        Activate();
        SetForegroundWindow(_hwnd);
    }

    private double MeasureContentHeight(double logicalWidth)
    {
        if (Content is not FrameworkElement root)
        {
            return 0;
        }

        try
        {
            root.InvalidateMeasure();
            root.Measure(new Windows.Foundation.Size(logicalWidth, double.PositiveInfinity));
            var height = Math.Ceiling(root.DesiredSize.Height);
            return double.IsFinite(height) ? height : 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine($"The tray popup's height could not be measured: {ex}");
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hwnd);
}
