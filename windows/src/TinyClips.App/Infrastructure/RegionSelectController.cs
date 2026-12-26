using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using TinyClips.Core.Capture;
using TinyClips.Core.Services;

namespace TinyClips.App;

public enum PrecisionTool { Color, Measure, Barcode }

/// <summary>
/// The user's region choice. <see cref="Backdrop"/> is the frozen monitor frame that was shown
/// behind the overlay (null when backdrop capture failed); <see cref="Region"/> is relative to it.
/// </summary>
public readonly record struct RegionSelectResult(nint HMonitor, PixelRect Region, CapturedFrame? Backdrop)
{
    internal CapturedFrame CropFrozen()
    {
        if (Backdrop is not { } frame || Region.X < 0 || Region.Y < 0
            || Region.Width <= 0 || Region.Height <= 0
            || Region.X > frame.Width - Region.Width || Region.Y > frame.Height - Region.Height)
        {
            throw new FreezeCaptureException();
        }

        return frame.Crop(Region);
    }
}

internal sealed class FreezeCaptureException()
    : Exception("Could not freeze the screen. Check your displays and try again.")
{
}

public static class RegionSelectController
{
    /// <summary>
    /// Starts capturing a frozen frame of each monitor. One task per monitor is returned (never
    /// aggregated) so each overlay can reveal as soon as its own frame arrives rather than waiting
    /// for the slowest monitor. Failures resolve to null rather than faulting.
    /// Capture must start before overlay windows are created: on a static screen, Windows Graphics
    /// Capture delivers no frame until something composites, and that is what those windows do.
    /// </summary>
    public static IReadOnlyList<Task<CapturedFrame?>> CaptureBackdropsAsync(
        IReadOnlyList<MonitorInfo> monitors, CancellationToken cancellationToken = default)
    {
        var capture = App.Services.GetRequiredService<IScreenCaptureService>();
        return monitors.Select(async monitor =>
        {
            try
            {
                return (CapturedFrame?)await capture.CaptureMonitorAsync(
                    monitor.HMonitor, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Region backdrop capture failed for {monitor.DeviceName}: {ex}");
                return null;
            }
        }).ToArray();
    }

    internal static CapturedFrame RequireFrozenFrame(MonitorInfo? monitor, CapturedFrame? frame)
    {
        if (monitor is null || frame is null || frame.Width != monitor.Width || frame.Height != monitor.Height)
        {
            throw new FreezeCaptureException();
        }

        return frame;
    }

    internal static async Task<IReadOnlyDictionary<nint, CapturedFrame>> CaptureFrozenMonitorFramesAsync(
        IReadOnlyList<MonitorInfo> monitors,
        Func<MonitorInfo, Action> showCaptureHelper,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (monitors.Count == 0)
        {
            throw new FreezeCaptureException();
        }

        CaptureFlowTrace.Mark("screenshot: countdown ended; freezing displays");
        var closeHelpers = new List<Action>(monitors.Count);
        using var capture = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            var pending = CaptureBackdropsAsync(monitors, capture.Token);
            // The picker cannot take focus until the frames arrive. Give WGC a composition
            // event on each static desktop after all capture sessions have started.
            foreach (var monitor in monitors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                closeHelpers.Add(showCaptureHelper(monitor));
            }

            var frames = await Task.WhenAll(pending).WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var frozen = new Dictionary<nint, CapturedFrame>(monitors.Count);
            for (var index = 0; index < monitors.Count; index++)
            {
                var monitor = monitors[index];
                frozen.Add(monitor.HMonitor, RequireFrozenFrame(monitor, frames[index]));
            }

            CaptureFlowTrace.Mark($"screenshot: froze {frozen.Count} displays");
            return frozen;
        }
        finally
        {
            foreach (var close in closeHelpers)
            {
                close();
            }
            capture.Cancel();
        }
    }

    /// <summary>
    /// Shows the region overlay on every monitor. The overlay windows are created immediately after
    /// capture starts and paint the backdrop when it arrives.
    /// </summary>
    public static async Task<RegionSelectResult?> RunAsync(
        IReadOnlyList<MonitorInfo> monitors,
        CancellationToken cancellationToken = default,
        bool requireFrozenBackdrop = false,
        IReadOnlyDictionary<nint, CapturedFrame>? frozenBackdrops = null,
        PrecisionTool? precisionTool = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (monitors.Count == 0)
        {
            if (requireFrozenBackdrop)
            {
                throw new FreezeCaptureException();
            }
            return null;
        }

        var backdrops = frozenBackdrops is null
            ? CaptureBackdropsAsync(monitors, cancellationToken)
            : monitors.Select(monitor => Task.FromResult(
                frozenBackdrops.TryGetValue(monitor.HMonitor, out var frame) ? frame : (CapturedFrame?)null)).ToArray();

        CaptureFlowTrace.Mark("region: overlay windows creating");

        var completion = new TaskCompletionSource<RegionSelectResult?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var windows = new List<RegionSelectWindow>(monitors.Count);
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        var completed = 0;
        var magnifierActive = false;
        var snapActive = false;
        var settings = App.Services.GetRequiredService<ICaptureSettings>();
        var confirmRegionSelection = precisionTool is null && settings.ConfirmRegionSelectionAfterDragging;
        var showInstructions = precisionTool is not null || settings.ShowRegionCaptureInstructions;
        var cursorAvailable = GetCursorPos(out var cursor);
        var cursorMonitor = cursorAvailable
            ? Array.FindIndex(monitors.ToArray(), monitor =>
                cursor.X >= monitor.X && cursor.X < monitor.X + monitor.Width
                && cursor.Y >= monitor.Y && cursor.Y < monitor.Y + monitor.Height)
            : -1;
        RegionSelectWindow? initialActive = null;
        RegionSelectWindow? selectionOwner = null;

        void SetMagnifierActive(bool active)
        {
            if (completed != 0)
            {
                return;
            }

            magnifierActive = active;
            var interactionWindow = selectionOwner ?? initialActive;
            foreach (var window in windows)
            {
                window.SetMagnifierActive(active, interactionWindow is null || window == interactionWindow);
            }
        }

        void SetInputOwner(RegionSelectWindow owner)
        {
            foreach (var window in windows)
            {
                window.SetInputOwner(window == owner);
            }

            // Space shows the magnifiers even with M off, so the owner needs permission either way.
            SetMagnifierActive(magnifierActive);
        }

        RegionSelectWindow? KeyboardOwner() =>
            completed != 0 ? null : selectionOwner ?? initialActive;

        bool TryClaimMonitor(RegionSelectWindow window)
        {
            if (completed != 0)
            {
                return false;
            }

            if (selectionOwner is { } owner && owner != window && !owner.CanTransferMonitor)
            {
                owner.Activate();
                return false;
            }

            selectionOwner = window;
            SetInputOwner(window);
            return true;
        }

        void OnKeyboardSelectionStarted(RegionSelectWindow window)
        {
            if (!TryClaimMonitor(window))
            {
                return;
            }

            if (snapActive)
            {
                SetSnapActive(false);
            }
        }

        void OnSelectionReview() => SetSnapActive(false);

        void OnPrecisionKeyChanged(bool down)
        {
            // Hover can transfer the pointer without moving keyboard focus. Balance every hide
            // on release, even if the pointer never moves again.
            var dragging = windows.FirstOrDefault(window => window.IsDragging);
            foreach (var window in windows)
            {
                if (!down)
                {
                    window.EndPrecisionPointer();
                }
                else if (dragging is null || window == dragging)
                {
                    window.BeginPrecisionPointer();
                }
            }
        }

        void OnMagnifierKeyDown(bool isRepeat)
        {
            var active = RegionMagnifierInteraction.ActiveAfterKeyDown(magnifierActive, isRepeat);
            if (!isRepeat && completed == 0)
            {
                settings.RegionMagnifierEnabled = active;
            }

            if (active && snapActive)
            {
                SetSnapActive(false);
            }

            SetMagnifierActive(active);
        }

        // Snap-to-content (S) lasts only for this region selection.
        RegionSnapProbe? snapProbe = null;
        var snapSelection = new RegionSnapSelection();
        long snapToken = 0;
        (int X, int Y) snapPoint = default;

        void ShowSnap()
        {
            var level = snapSelection.Selected;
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
            snapSelection.Update(null);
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
            if (selectionOwner is { } targetWindow)
            {
                var point = targetWindow.AimDesktopPoint;
                OnHover(targetWindow, point.X, point.Y);
            }
            else if (GetCursorPos(out var cursor))
            {
                var sourceIndex = Array.FindIndex(monitors.ToArray(), monitor =>
                    cursor.X >= monitor.X && cursor.X < monitor.X + monitor.Width
                    && cursor.Y >= monitor.Y && cursor.Y < monitor.Y + monitor.Height);
                if (sourceIndex >= 0)
                {
                    OnHover(windows[sourceIndex], cursor.X, cursor.Y);
                }
            }
        }

        void ApplySnapResult(RegionSnapProbe probe, RegionSnapProbeResult result)
        {
            if (completed != 0 || !snapActive || probe != snapProbe || result.Token != snapToken)
            {
                return;
            }

            snapSelection.Update(result.Target);
            snapPoint = (result.X, result.Y);
            ShowSnap();
        }

        void OnHover(RegionSelectWindow source, int x, int y)
        {
            if (completed != 0)
            {
                return;
            }

            if (source != KeyboardOwner() && source.CanTransferMonitor
                && (selectionOwner is null || selectionOwner.CanTransferMonitor))
            {
                TryClaimMonitor(source);
            }

            if (completed == 0 && snapActive && snapProbe is { } probe
                && (selectionOwner is null || selectionOwner == source || selectionOwner.CanTransferMonitor))
            {
                snapSelection.Move(x, y);
                snapToken = probe.Request(x, y);
            }
        }

        void OnSnapStep(int delta)
        {
            if (completed != 0 || !snapActive)
            {
                return;
            }

            snapSelection.Step(delta);
            ShowSnap();
        }

        bool OnSnapWheel(RegionSelectWindow window, int delta)
        {
            if (completed != 0 || !snapActive || windows.Any(candidate => candidate.IsDragging)
                || !window.CanTransferMonitor || !window.HasSnapHighlight)
            {
                return false;
            }

            OnSnapStep(delta);
            return true;
        }

        void OnSnapCommit()
        {
            if (completed == 0 && snapActive && !windows.Any(window => window.IsDragging))
            {
                var target = selectionOwner is { CanTransferMonitor: false } owner
                    ? owner.HasSnapHighlight ? owner : null
                    : windows.FirstOrDefault(window => window.HasSnapHighlight);
                target?.CompleteSnap();
            }
        }

        void OnSnapKeyDown(bool isRepeat)
        {
            var active = RegionSnapGeometry.ActiveAfterKeyDown(snapActive, isRepeat);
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
                    OnPrecisionKeyChanged(false);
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
            var fallbackIndex = monitors.Count - 1;
            var focusedIndex = cursorMonitor >= 0 ? cursorMonitor : fallbackIndex;
            for (var i = 0; i < monitors.Count; i++)
            {
                var monitor = monitors[i];
                var hasPointer = cursorAvailable
                    && cursor.X >= monitor.X && cursor.X < monitor.X + monitor.Width
                    && cursor.Y >= monitor.Y && cursor.Y < monitor.Y + monitor.Height;
                var initialX = hasPointer || cursorAvailable && monitors.Count == 1
                    ? Math.Clamp(cursor.X - monitor.X, 0, monitor.Width)
                    : monitor.Width / 2;
                var initialY = hasPointer || cursorAvailable && monitors.Count == 1
                    ? Math.Clamp(cursor.Y - monitor.Y, 0, monitor.Height)
                    : monitor.Height / 2;
                windows.Add(new RegionSelectWindow(
                    monitor, backdrops[i], Complete, OnMagnifierKeyDown, OnDeactivated,
                    OnSnapKeyDown, OnHover, OnSnapStep, OnSnapWheel, OnSnapCommit,
                    KeyboardOwner, TryClaimMonitor, OnKeyboardSelectionStarted, OnSelectionReview,
                    OnPrecisionKeyChanged, confirmRegionSelection, showInstructions, initialX, initialY,
                    requireFrozenBackdrop, precisionTool));
            }

            if (requireFrozenBackdrop)
            {
                var ready = await Task.WhenAll(windows.Select(window => window.PrepareFrozenAsync()))
                    .WaitAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (completed != 0)
                {
                    return null;
                }

                if (ready.Any(success => !success))
                {
                    throw new FreezeCaptureException();
                }

                CaptureFlowTrace.Mark("region: all frozen backdrops ready before activation");
                foreach (var window in windows)
                {
                    window.AllowFrozenReveal();
                }
            }

            initialActive = windows[focusedIndex];
            SetInputOwner(initialActive);
            SetMagnifierActive(precisionTool == PrecisionTool.Color || settings.RegionMagnifierEnabled);

            for (var i = 0; i < windows.Count; i++)
            {
                if (i != focusedIndex)
                {
                    windows[i].Activate();
                }
            }

            windows[focusedIndex].Activate();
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
