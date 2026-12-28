namespace TinyClips.Core.Capture;

/// <summary>
/// Where the user dragged a floating panel, in physical pixels at the time of the drag, with the
/// display it was on so the spot can be found again after the displays change.
/// </summary>
public sealed record DraggedPanelPosition(string MonitorDeviceName, PixelRect MonitorWorkArea, PixelRect Panel);

/// <summary>
/// Keeps the recording controls where the user dragged them for the rest of the app session, and
/// fully on screen when a display is rescaled, resized, moved, or disconnected.
/// </summary>
public static class RecordingControlPlacement
{
    /// <summary>The position of a panel the user just dragged, against the display it covers most.</summary>
    public static DraggedPanelPosition? CaptureDrag(PixelRect panel, IReadOnlyList<MonitorInfo> monitors)
    {
        MonitorInfo? best = null;
        long bestArea = 0;
        foreach (var monitor in monitors)
        {
            var area = IntersectionArea(panel, Bounds(monitor));
            if (area > bestArea)
            {
                best = monitor;
                bestArea = area;
            }
        }

        if (best is null)
        {
            var centerX = panel.X + (panel.Width / 2.0);
            var centerY = panel.Y + (panel.Height / 2.0);
            best = monitors
                .OrderBy(monitor => DistanceSquared(centerX, centerY, WorkArea(monitor)))
                .FirstOrDefault();
        }

        return best is null ? null : new DraggedPanelPosition(best.DeviceName, WorkArea(best), panel);
    }

    /// <summary>
    /// The display the dragged position belongs on now: the same device, or one with the same
    /// work area. Null when that display is gone, so the caller uses its default placement.
    /// </summary>
    public static MonitorInfo? FindMonitor(DraggedPanelPosition saved, IReadOnlyList<MonitorInfo> monitors)
    {
        return monitors.FirstOrDefault(monitor =>
                !string.IsNullOrEmpty(saved.MonitorDeviceName) &&
                string.Equals(monitor.DeviceName, saved.MonitorDeviceName, StringComparison.OrdinalIgnoreCase) &&
                monitor.WorkAreaWidth > 0 && monitor.WorkAreaHeight > 0)
            ?? monitors.FirstOrDefault(monitor => WorkArea(monitor) == saved.MonitorWorkArea && monitor.WorkAreaWidth > 0);
    }

    /// <summary>
    /// Puts a panel of the current size at the dragged spot on <paramref name="monitor"/>. Each edge
    /// keeps its share of the free space, so a panel left at an edge or centered stays there after
    /// the resolution, scale, work area, or panel size changes, and the panel always fits.
    /// </summary>
    public static PixelRect Place(DraggedPanelPosition saved, MonitorInfo monitor, int width, int height)
    {
        var work = WorkArea(monitor);
        width = Math.Clamp(width, 1, Math.Max(1, work.Width));
        height = Math.Clamp(height, 1, Math.Max(1, work.Height));
        var old = saved.MonitorWorkArea;
        var x = work.X + MapOffset(saved.Panel.X - old.X, old.Width - saved.Panel.Width, work.Width - width);
        var y = work.Y + MapOffset(saved.Panel.Y - old.Y, old.Height - saved.Panel.Height, work.Height - height);
        return new PixelRect(x, y, width, height);
    }

    /// <summary>Whether two monitor lists describe the same layout, ignoring handles.</summary>
    public static bool SameLayout(IReadOnlyList<MonitorInfo> a, IReadOnlyList<MonitorInfo> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => SameDisplay(pair.First, pair.Second));

    private static bool SameDisplay(MonitorInfo a, MonitorInfo b) =>
        string.Equals(a.DeviceName, b.DeviceName, StringComparison.OrdinalIgnoreCase) &&
        Bounds(a) == Bounds(b) && WorkArea(a) == WorkArea(b) && a.DpiX == b.DpiX && a.DpiY == b.DpiY;

    private static int MapOffset(int offset, int oldTravel, int newTravel)
    {
        if (newTravel <= 0)
        {
            return 0;
        }

        if (oldTravel <= 0 || oldTravel == newTravel)
        {
            return Math.Clamp(offset, 0, newTravel);
        }

        var share = Math.Clamp((double)offset / oldTravel, 0, 1);
        return (int)Math.Round(share * newTravel, MidpointRounding.AwayFromZero);
    }

    private static PixelRect WorkArea(MonitorInfo monitor) =>
        new(monitor.WorkAreaX, monitor.WorkAreaY, monitor.WorkAreaWidth, monitor.WorkAreaHeight);

    private static PixelRect Bounds(MonitorInfo monitor) =>
        new(monitor.X, monitor.Y, monitor.Width, monitor.Height);

    private static long IntersectionArea(PixelRect a, PixelRect b)
    {
        long width = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        long height = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        return width > 0 && height > 0 ? width * height : 0;
    }

    private static double DistanceSquared(double x, double y, PixelRect rect)
    {
        var dx = Math.Max(Math.Max(rect.X - x, 0), x - (rect.X + rect.Width));
        var dy = Math.Max(Math.Max(rect.Y - y, 0), y - (rect.Y + rect.Height));
        return (dx * dx) + (dy * dy);
    }
}
