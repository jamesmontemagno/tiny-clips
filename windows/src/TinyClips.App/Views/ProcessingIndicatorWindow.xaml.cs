using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using TinyClips.Core.Capture;
using Windows.Graphics;
using WinRT.Interop;
using TinyClips.Core.Models;

namespace TinyClips.App;

/// <summary>
/// Small always-on-top panel shown after the user stops a recording while the clip is being
/// encoded/finalized. Mirrors <see cref="RecordingIndicatorWindow"/>'s floating-panel recipe:
/// borderless, always-on-top, and positioned near the top of the primary work area.
/// </summary>
public sealed partial class ProcessingIndicatorWindow : Window
{
    private const int WidthDip = 260;
    private const int HeightDip = 64;
    private const int TopOffsetDip = 24;
    private const int RegionOutsideOffsetDip = 12;
    private const int CornerRadiusDip = 8;

    private bool _closed;
    private readonly DateTime _holdUntilUtc;

    /// <param name="title">
    /// Overrides "Processing…", such as "5 s complete" when a GIF ended by itself. A titled
    /// panel stays up long enough to read even when finishing is quick.
    /// </param>
    public ProcessingIndicatorWindow(CaptureType type, string? title = null)
    {
        InitializeComponent();
        WindowCaptureVisibility.Register(this);

        CaptionText.Text = type == CaptureType.Gif
            ? title is null ? AppText.Get("OverlayUIFinalizingGif") : AppText.Get("OverlayUIFinishingGif")
            : AppText.Get("OverlayUIFinalizingVideo");
        if (title is not null)
        {
            TitleText.Text = title;
            _holdUntilUtc = DateTime.UtcNow + TimeSpan.FromSeconds(1.5);
        }

        ConfigurePresenter();
        Closed += OnClosed;
    }

    /// <summary>How much longer a titled panel should stay up before it closes.</summary>
    public TimeSpan RemainingHold => _holdUntilUtc > DateTime.UtcNow ? _holdUntilUtc - DateTime.UtcNow : TimeSpan.Zero;

    public void ShowNear()
    {
        ShowNear(null, null);
    }

    public void ShowNear(MonitorInfo? monitor, PixelRect? regionInVirtualDesktop)
    {
        var scale = PositionNearMonitorWorkArea(monitor, regionInVirtualDesktop);
        AppWindow.Show(false);

        var hwnd = WindowNative.GetWindowHandle(this);

        // Clip the window to the card's rounded corners so the acrylic backdrop doesn't show as a
        // square frame around the rounded border. This runs after the first present: applying
        // SetWindowRgn beforehand can leave a WinUI surface blank (see CountdownWindow.RunAsync).
        var size = AppWindow.Size;
        OverlayWindowHelpers.ApplyRoundedRegion(hwnd, size.Width, size.Height, scale, CornerRadiusDip);
    }

    public void ClosePanel()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        Close();
    }

    private void ConfigurePresenter()
    {
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);

        AppWindow.IsShownInSwitchers = false;
    }

    private double PositionNearMonitorWorkArea(MonitorInfo? monitor, PixelRect? regionInVirtualDesktop)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var target = AppWindowPlacement.PrepareForTargetMonitor(AppWindow, hwnd, monitor);
        var work = target.WorkArea;
        var width = AppWindowPlacement.DipToPixels(WidthDip, target.Scale);
        var height = AppWindowPlacement.DipToPixels(HeightDip, target.Scale);
        var topOffset = AppWindowPlacement.DipToPixels(TopOffsetDip, target.Scale);
        var regionOutsideOffset = AppWindowPlacement.DipToPixels(RegionOutsideOffsetDip, target.Scale);
        var x = work.X + Math.Max(0, (work.Width - width) / 2);
        var y = work.Y + topOffset;

        // Mirror RecordingIndicatorWindow: sit just above the recorded region when there is room,
        // otherwise just below it, and only overlap the region as a last resort.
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
        return target.Scale;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
    }

}
