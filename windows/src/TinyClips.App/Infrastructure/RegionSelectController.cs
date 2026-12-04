using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using TinyClips.Core.Capture;
using TinyClips.Core.Services;

namespace TinyClips.App;

/// <summary>
/// The user's region choice. <see cref="Backdrop"/> is the frozen monitor frame that was shown
/// behind the overlay (null when backdrop capture failed); <see cref="Region"/> is relative to it.
/// </summary>
public readonly record struct RegionSelectResult(nint HMonitor, PixelRect Region, CapturedFrame? Backdrop);

public static class RegionSelectController
{
    /// <summary>
    /// Starts capturing a frozen frame of each monitor. One task per monitor is returned (never
    /// aggregated) so each overlay can reveal as soon as its own frame arrives rather than waiting
    /// for the slowest monitor. Failures resolve to null rather than faulting.
    /// Capture must start before overlay windows are created: on a static screen, Windows Graphics
    /// Capture delivers no frame until something composites, and that is what those windows do.
    /// </summary>
    public static IReadOnlyList<Task<CapturedFrame?>> CaptureBackdropsAsync(IReadOnlyList<MonitorInfo> monitors)
    {
        var capture = App.Services.GetRequiredService<IScreenCaptureService>();
        return monitors.Select(async monitor =>
        {
            try
            {
                return (CapturedFrame?)await capture.CaptureMonitorAsync(monitor.HMonitor).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Region backdrop capture failed for {monitor.DeviceName}: {ex}");
                return null;
            }
        }).ToArray();
    }

    /// <summary>
    /// Shows the region overlay on every monitor. The overlay windows are created immediately after
    /// capture starts and paint the backdrop when it arrives.
    /// </summary>
    public static async Task<RegionSelectResult?> RunAsync(
        IReadOnlyList<MonitorInfo> monitors,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (monitors.Count == 0)
        {
            return null;
        }

        var backdrops = CaptureBackdropsAsync(monitors);

        CaptureFlowTrace.Mark("region: overlay windows creating");

        var completion = new TaskCompletionSource<RegionSelectResult?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var windows = new List<RegionSelectWindow>(monitors.Count);
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        var completed = 0;
        var magnifierActive = false;
        var snapActive = false;
        var settings = App.Services.GetRequiredService<ICaptureSettings>();

        void SetMagnifierActive(bool active)
        {
            if (completed != 0 || magnifierActive == active)
            {
                return;
            }

            magnifierActive = active;
            var draggingWindow = windows.FirstOrDefault(window => window.IsDragging);
            foreach (var window in windows)
            {
                window.SetMagnifierActive(active, draggingWindow is null || window == draggingWindow);
            }
        }

        void OnMagnifierKeyDown(bool isRepeat)
        {
            var active = RegionMagnifierInteraction.ActiveAfterKeyDown(magnifierActive, isRepeat);
            if (!isRepeat && completed == 0)
            {
                settings.RegionMagnifierEnabled = active;
            }

            // The magnifier and snapping are mutually exclusive; turning one on turns the other off.
            if (active && snapActive)
            {
                if (!isRepeat)
                {
                    settings.RegionSnapEnabled = false;
                }

                SetSnapActive(false);
            }

            SetMagnifierActive(active);
        }

        // Snap-to-content (S): highlights the window or app pane under the pointer so a click
        // captures exactly that area. Off by default and remembered like the magnifier.
        RegionSnapProbe? snapProbe = null;
        RegionSnapTarget? snapTarget = null;
        var snapLevel = -1;
        long snapToken = 0;
        (int X, int Y) snapPoint = default;

        void ShowSnap()
        {
            var level = snapTarget is { } target && snapLevel >= 0 && snapLevel < target.Levels.Count
                ? target.Levels[snapLevel]
                : (RegionSnapElement?)null;
            for (var i = 0; i < windows.Count; i++)
            {
                var monitor = monitors[i];
                var monitorRect = new PixelRect(monitor.X, monitor.Y, monitor.Width, monitor.Height);
                if (level is { } element
                    && WindowPickerGeometry.Contains(monitorRect, snapPoint.X, snapPoint.Y)
                    && WindowPickerGeometry.ToMonitorLocal(element.Bounds, monitorRect) is { } local)
                {
                    windows[i].SetSnapHighlight(
                        local, $"{RegionSnapGeometry.Describe(element.Role)} · {local.Width} × {local.Height}");
                }
                else
                {
                    windows[i].SetSnapHighlight(null, null);
                }
            }
        }

        void SetSnapActive(bool active)
        {
            if (completed != 0 || snapActive == active)
            {
                return;
            }

            snapActive = active;
            snapProbe?.Dispose();
            snapProbe = null;
            snapTarget = null;
            snapLevel = -1;
            foreach (var window in windows)
            {
                window.SetSnapMode(active);
            }

            if (!active)
            {
                return;
            }

            // Window enumeration consults non-thread-safe capture policy state, so the z-ordered
            // snapshot is taken here on the UI thread; only UI Automation runs on the probe thread.
            IReadOnlyList<WindowPickerTarget> targets;
            try
            {
                var overlays = windows.Select(window => window.WindowHandle).ToHashSet();
                targets = WindowEnumerator.GetWindows()
                    .Where(candidate => !overlays.Contains(candidate.Hwnd))
                    .Select(candidate => candidate.Target)
                    .ToArray();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Region snap window enumeration failed: {ex}");
                targets = [];
            }

            RegionSnapProbe? probe = null;
            probe = new RegionSnapProbe(targets, result => dispatcher.TryEnqueue(() => ApplySnapResult(probe!, result)));
            snapProbe = probe;
            if (GetCursorPos(out var cursor))
            {
                OnHover(cursor.X, cursor.Y);
            }
        }

        void ApplySnapResult(RegionSnapProbe probe, RegionSnapProbeResult result)
        {
            if (completed != 0 || !snapActive || probe != snapProbe || result.Token != snapToken)
            {
                return;
            }

            var previous = snapTarget is { } current && snapLevel >= 0 && snapLevel < current.Levels.Count
                ? current.Levels[snapLevel].Bounds
                : (PixelRect?)null;
            snapTarget = result.Target;
            snapLevel = result.Target is { } target ? RegionSnapGeometry.Retain(target, previous) : -1;
            snapPoint = (result.X, result.Y);
            ShowSnap();
        }

        void OnHover(int x, int y)
        {
            if (completed == 0 && snapActive && snapProbe is { } probe)
            {
                snapToken = probe.Request(x, y);
            }
        }

        void OnSnapStep(int delta)
        {
            if (completed != 0 || !snapActive || snapTarget is not { } target)
            {
                return;
            }

            snapLevel = RegionSnapGeometry.Step(snapLevel, delta, target.Levels.Count);
            ShowSnap();
        }

        void OnSnapKeyDown(bool isRepeat)
        {
            var active = RegionSnapGeometry.ActiveAfterKeyDown(snapActive, isRepeat);
            if (!isRepeat && completed == 0)
            {
                settings.RegionSnapEnabled = active;
            }

            if (active && magnifierActive)
            {
                if (!isRepeat)
                {
                    settings.RegionMagnifierEnabled = false;
                }

                SetMagnifierActive(false);
            }

            SetSnapActive(active);
        }

        void OnDeactivated()
        {
            dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                var foreground = GetForegroundWindow();
                if (!windows.Any(window => window.WindowHandle == foreground))
                {
                    SetMagnifierActive(false);
                }
            });
        }

        void Complete(RegionSelectResult? result)
        {
            if (Interlocked.Exchange(ref completed, 1) != 0)
            {
                return;
            }

            completion.TrySetResult(result);
            snapProbe?.Dispose();
            snapProbe = null;

            foreach (var window in windows)
            {
                window.CloseFromController();
            }
        }

        try
        {
            for (var i = 0; i < monitors.Count; i++)
            {
                windows.Add(new RegionSelectWindow(
                    monitors[i], backdrops[i], Complete, OnMagnifierKeyDown, OnDeactivated,
                    OnSnapKeyDown, OnHover, OnSnapStep));
            }

            // Settings saved before the two became exclusive may have both on; snapping wins.
            SetMagnifierActive(settings.RegionMagnifierEnabled && !settings.RegionSnapEnabled);
            SetSnapActive(settings.RegionSnapEnabled);

            var cursorMonitor = GetCursorPos(out var cursor)
                ? Array.FindIndex(monitors.ToArray(), monitor =>
                    cursor.X >= monitor.X && cursor.X < monitor.X + monitor.Width
                    && cursor.Y >= monitor.Y && cursor.Y < monitor.Y + monitor.Height)
                : -1;
            for (var i = 0; i < windows.Count; i++)
            {
                if (i != cursorMonitor)
                {
                    windows[i].Activate();
                }
            }

            if (cursorMonitor >= 0)
            {
                windows[cursorMonitor].Activate();
            }
        }
        catch
        {
            snapProbe?.Dispose();
            snapProbe = null;
            foreach (var window in windows)
            {
                window.CloseFromController();
            }

            throw;
        }

        using var cancellationRegistration = cancellationToken.Register(() =>
        {
            if (dispatcher.HasThreadAccess)
            {
                Complete(null);
            }
            else if (!dispatcher.TryEnqueue(() => Complete(null)))
            {
                completion.TrySetCanceled(cancellationToken);
            }
        });

        CaptureFlowTrace.Mark("region: overlay windows activated");
        return await completion.Task;
    }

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
    private static extern nint GetForegroundWindow();
}
