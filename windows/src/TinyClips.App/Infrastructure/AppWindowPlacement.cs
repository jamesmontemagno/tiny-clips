using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using TinyClips.Core.Capture;
using Windows.Graphics;

namespace TinyClips.App;

internal static class AppWindowPlacement
{
    private const double DefaultDpi = 96.0;
    private const int FloatingPanelGapDip = 12;

    public static void TrackRasterizationScale(Window window, FrameworkElement content, Action<double> scaleChanged)
    {
        XamlRoot? root = null;
        double scale = 0;
        var queued = false;
        var closed = false;

        void OnLoaded(object sender, RoutedEventArgs args)
        {
            if (content.XamlRoot is not { } current || ReferenceEquals(root, current))
            {
                return;
            }

            if (root is not null)
            {
                root.Changed -= OnRootChanged;
            }

            root = current;
            scale = root.RasterizationScale;
            root.Changed += OnRootChanged;
        }

        void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            if (queued || closed || scale == sender.RasterizationScale)
            {
                return;
            }

            // Root changes also fire during layout. Resize once, after XAML adopts the new scale.
            queued = window.DispatcherQueue.TryEnqueue(() =>
            {
                queued = false;
                if (closed || root is null || scale == root.RasterizationScale)
                {
                    return;
                }

                scale = root.RasterizationScale;
                if (window.AppWindow.IsVisible)
                {
                    scaleChanged(scale);
                }
            });
        }

        content.Loaded += OnLoaded;
        window.Closed += (_, _) =>
        {
            closed = true;
            content.Loaded -= OnLoaded;
            if (root is not null)
            {
                root.Changed -= OnRootChanged;
            }
        };
    }

    public static void MoveClearOfTeleprompter(AppWindow panel, nint hwnd, AppWindow teleprompter)
    {
        var position = panel.Position;
        var size = panel.Size;
        var promptPosition = teleprompter.Position;
        var promptSize = teleprompter.Size;
        var work = DisplayArea.GetFromWindowId(panel.Id, DisplayAreaFallback.Nearest).WorkArea;
        var bounds = TeleprompterPlacement.FindClearPanelBounds(
            new PixelRect(position.X, position.Y, size.Width, size.Height),
            new PixelRect(promptPosition.X, promptPosition.Y, promptSize.Width, promptSize.Height),
            new PixelRect(work.X, work.Y, work.Width, work.Height),
            DipToPixels(FloatingPanelGapDip, GetScaleForWindow(hwnd)));
        if (bounds is { } placed)
        {
            panel.Move(new PointInt32(placed.X, placed.Y));
        }
    }

    public static void CenterInCurrentWorkAreaAtDipSize(AppWindow appWindow, nint hwnd, int widthDip, int heightDip)
    {
        var scale = GetScaleForWindow(hwnd);
        var workArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Clamp(DipToPixels(widthDip, scale), 1, workArea.Width);
        var height = Math.Clamp(DipToPixels(heightDip, scale), 1, workArea.Height);
        var x = workArea.X + ((workArea.Width - width) / 2);
        var y = workArea.Y + ((workArea.Height - height) / 2);

        appWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    public static AppWindowTarget PrepareForTargetMonitor(AppWindow appWindow, nint hwnd, MonitorInfo? monitor)
    {
        if (monitor is { WorkAreaWidth: > 0, WorkAreaHeight: > 0 })
        {
            var workArea = new RectInt32(
                monitor.WorkAreaX,
                monitor.WorkAreaY,
                monitor.WorkAreaWidth,
                monitor.WorkAreaHeight);
            return PrepareForTargetWorkArea(appWindow, hwnd, workArea, monitor.ScaleFactor);
        }

        var fallbackArea = DisplayArea.Primary?.WorkArea
            ?? DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        return PrepareForTargetWorkArea(appWindow, hwnd, fallbackArea);
    }

    public static AppWindowTarget PrepareForTargetWorkArea(
        AppWindow appWindow,
        nint hwnd,
        RectInt32 workArea,
        double? targetScale = null)
    {
        // Callers use this while the window is hidden (or fully transparent). Moving first makes
        // WinUI process the per-monitor DPI transition before content is measured or sized.
        var transitionX = workArea.X + Math.Max(0, (workArea.Width - appWindow.Size.Width) / 2);
        var transitionY = workArea.Y + Math.Max(0, (workArea.Height - appWindow.Size.Height) / 2);
        appWindow.Move(new PointInt32(transitionX, transitionY));
        var scale = targetScale is > 0
            ? targetScale.Value
            : GetScaleForWindow(hwnd);
        return new AppWindowTarget(workArea, scale);
    }

    public static int DipToPixels(double valueDip, double scale) =>
        Math.Max(1, (int)Math.Round(valueDip * (scale > 0 ? scale : 1.0)));

    public static RectInt32 ClampToWorkArea(
        RectInt32 workArea,
        int x,
        int y,
        int width,
        int height)
    {
        width = Math.Clamp(width, 1, Math.Max(1, workArea.Width));
        height = Math.Clamp(height, 1, Math.Max(1, workArea.Height));
        x = Math.Clamp(x, workArea.X, workArea.X + Math.Max(0, workArea.Width - width));
        y = Math.Clamp(y, workArea.Y, workArea.Y + Math.Max(0, workArea.Height - height));
        return new RectInt32(x, y, width, height);
    }

    public static double GetScaleForWindow(nint hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        return dpi == 0 ? 1.0 : dpi / DefaultDpi;
    }

    public static void CenterInCurrentWorkAreaAtHalfSize(AppWindow appWindow)
    {
        var displayArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        var workArea = displayArea.WorkArea;
        var width = Math.Max(1, workArea.Width / 2);
        var height = Math.Max(1, workArea.Height * 3 / 4);
        var x = workArea.X + ((workArea.Width - width) / 2);
        var y = workArea.Y + ((workArea.Height - height) / 2);

        appWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}

internal readonly record struct AppWindowTarget(RectInt32 WorkArea, double Scale);
