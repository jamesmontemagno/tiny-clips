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

            SetMagnifierActive(active);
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

            foreach (var window in windows)
            {
                window.CloseFromController();
            }
        }

        try
        {
            for (var i = 0; i < monitors.Count; i++)
            {
                windows.Add(new RegionSelectWindow(monitors[i], backdrops[i], Complete, OnMagnifierKeyDown, OnDeactivated));
            }

            SetMagnifierActive(settings.RegionMagnifierEnabled);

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
