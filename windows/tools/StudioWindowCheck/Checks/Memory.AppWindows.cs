using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App;
using TinyClips.App.Views.ClipsLibrary;
using TinyClips.Core.Capture;
using TinyClips.Tools.StudioPreviewCheck;
using TinyClips.Tools.StudioWindowCheck.Host;
using WinRT.Interop;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

internal sealed partial class WindowChecks
{
    private sealed record ClosedAppWindow(string Kind, WeakReference<object> Window,
        WeakReference<object> Content, WeakReference<object> State);

    private void AppWindowsMemoryProbe()
    {
        Timeline.Mark("memory: real app windows, synthetic image and isolated Library");
        var image = Path.Combine(_services.ExportDirectory, "TinyClips memory fixture.png");
        PngWriter.WriteBgra(image, new byte[320 * 240 * 4], 320, 240);
        var closed = new List<ClosedAppWindow>();
        for (var cycle = 0; cycle < 3; cycle++)
        {
            closed.Add(ScreenshotEditorClosed(image));
            closed.Add(LibraryClosed());
            closed.Add(RegionSelectorClosed(closeBeforeBackdrop: false));
            closed.Add(RegionSelectorClosed(closeBeforeBackdrop: true));
        }

        foreach (var monitor in OnUi(() => TinyClips.App.App.Services.GetRequiredService<IMonitorService>().GetMonitors()))
        {
            CheckRegionSelection(monitor);
        }

        // Release framework state tied to the last presented window, just as the Studio probe does.
        PlainWindowClosed("after the app-window memory probes", ownTitleBar: false);
        var watch = Stopwatch.StartNew();
        do
        {
            Collect(1);
        }
        while (closed.Any(IsRetained) && watch.Elapsed < TimeSpan.FromSeconds(10));

        foreach (var group in closed.GroupBy(item => item.Kind))
        {
            var windows = group.Count(item => item.Window.TryGetTarget(out _));
            var contents = group.Count(item => item.Content.TryGetTarget(out _));
            var states = group.Count(item => item.State.TryGetTarget(out _));
            _report.Check($"{group.Key}: closed windows, content and state are collectible",
                windows + contents + states == 0,
                $"{group.Count()} closed; retained windows={windows}, content={contents}, state={states}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsRetained(ClosedAppWindow item) =>
        item.Window.TryGetTarget(out _) || item.Content.TryGetTarget(out _) || item.State.TryGetTarget(out _);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ClosedAppWindow ScreenshotEditorClosed(string image)
    {
        var window = OnUi(() => new ScreenshotEditorWindow(image));
        var tracked = OnUi(() => Track("screenshot editor", window,
            typeof(ScreenshotEditorWindow).GetField("_controller", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!));
        try
        {
            OnUi(() => _services.Windows.ActivateWindow(window));
            var loading = OnUi(() => window.InitialLoad);
            _report.Check("screenshot editor loaded its synthetic image before closing",
                loading.Wait(TimeSpan.FromSeconds(10)) && loading.Result == ScreenshotEditorLoadOutcome.Loaded);
        }
        finally
        {
            CloseAppWindow(window, "screenshot editor");
        }
        return tracked;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ClosedAppWindow LibraryClosed()
    {
        var window = OnUi(() => new ClipsLibraryWindow());
        var tracked = OnUi(() => Track("Clips Library", window, window.ViewModel));
        try
        {
            OnUi(() => _services.Windows.ActivateWindow(window));
            var loaded = Until(() => OnUi(() => !window.ViewModel.IsLoading && window.ViewModel.Clips.Count > 0),
                ready => ready, 10);
            _report.Check("Clips Library loaded the isolated fixture before closing", loaded);
            // Close with a debounce still pending, not just an unused view model.
            OnUi(() => window.ViewModel.SearchText = "memory fixture");
        }
        finally
        {
            CloseAppWindow(window, "Clips Library");
        }
        return tracked;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ClosedAppWindow RegionSelectorClosed(bool closeBeforeBackdrop)
    {
        var backdrop = new TaskCompletionSource<CapturedFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var frame = new CapturedFrame(new byte[320 * 240 * 4], 320, 240);
        if (!closeBeforeBackdrop)
        {
            backdrop.SetResult(frame);
        }
        var completions = 0;
        var monitor = new MonitorInfo
        {
            DeviceName = "synthetic", X = 0, Y = 0, Width = 320, Height = 240,
            WorkAreaX = 0, WorkAreaY = 0, WorkAreaWidth = 320, WorkAreaHeight = 240,
            DpiX = 96, DpiY = 96, IsPrimary = true, HMonitor = 0,
        };
        var window = OnUi(() =>
        {
            RegionSelectWindow? made = null;
            made = new RegionSelectWindow(monitor, backdrop.Task, _ => completions++,
                onMagnifierKeyDown: _ => { }, onDeactivated: () => { },
                onSnapKeyDown: _ => { }, onHover: (_, _, _) => { }, onSnapStep: _ => { },
                onSnapWheel: (_, _) => false,
                onSnapCommit: () => { }, keyboardOwner: () => made, tryClaimMonitor: _ => true,
                onKeyboardSelectionStarted: _ => { }, onSelectionReview: () => { }, onPrecisionKeyChanged: _ => { },
                confirmRegionSelection: false,
                showInstructions: true, initialX: 160, initialY: 120, requireFrozenBackdrop: false);
            // Production overlays are topmost; the probe must remain behind the user's windows.
            ((OverlappedPresenter)made.AppWindow.Presenter).IsAlwaysOnTop = false;
            return made;
        });
        var label = closeBeforeBackdrop ? "region selector closed before backdrop" : "region selector";
        var tracked = OnUi(() => Track(label, window, frame));
        var handle = OnUi(() => WindowNative.GetWindowHandle(window));
        try
        {
            OnUi(() => _services.Windows.ActivateWindow(window));
            if (!closeBeforeBackdrop)
            {
                var painted = Until(() => OnUi(() =>
                    ((FrameworkElement)window.Content).FindName("Backdrop") is Image { Source: not null }), ready => ready, 10);
                _report.Check("region selector painted its synthetic backdrop before closing", painted);
            }
        }
        finally
        {
            if (closeBeforeBackdrop)
            {
                OnUi(window.CloseFromController);
                backdrop.SetResult(frame);
            }
            else
            {
                OnUi(window.Close);
            }
            _report.Check($"{label}: completion callback count",
                completions == (closeBeforeBackdrop ? 0 : 1), $"callbacks={completions}");
            _report.Check($"{label}: native window closed",
                Until(() => !Native.Exists(handle), gone => gone, 5));
        }
        return tracked;
    }

    private void CheckRegionSelection(MonitorInfo monitor)
    {
        var region = new PixelRect(10, 10, 80, 60);
        RegionSelectResult? selection = null;
        var window = OnUi(() =>
        {
            RegionSelectWindow? made = null;
            made = new RegionSelectWindow(monitor, Task.FromResult<CapturedFrame?>(null), result => selection = result,
                onMagnifierKeyDown: _ => { }, onDeactivated: () => { },
                onSnapKeyDown: _ => { }, onHover: (_, _, _) => { }, onSnapStep: _ => { },
                onSnapWheel: (_, _) => false,
                onSnapCommit: () => { }, keyboardOwner: () => made, tryClaimMonitor: _ => true,
                onKeyboardSelectionStarted: _ => { }, onSelectionReview: () => { }, onPrecisionKeyChanged: _ => { },
                confirmRegionSelection: false,
                showInstructions: false, initialX: region.X, initialY: region.Y, requireFrozenBackdrop: false);
            ((OverlappedPresenter)made.AppWindow.Presenter).IsAlwaysOnTop = false;
            _services.Windows.ActivateWindow(made);
            return made;
        });
        try
        {
            var ready = Until(() => OnUi(() => ((FrameworkElement)window.Content).FindName("OverlayCanvas")
                is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 }), loaded => loaded, 10);
            _report.Check($"{monitor.DeviceName}: region selector laid out", ready);
            if (!ready)
            {
                return;
            }

            var (client, scale) = OnUi(() => (window.AppWindow.ClientSize, ((FrameworkElement)window.Content).XamlRoot.RasterizationScale));
            _report.Check($"{monitor.DeviceName}: region selector client area fills the display",
                client.Width == monitor.Width && client.Height == monitor.Height,
                $"client={client.Width}x{client.Height}, display={monitor.Width}x{monitor.Height}, scale={scale:P0}");
            OnUi(() =>
            {
                window.SetSnapMode(true);
                window.SetSnapHighlight(region, null);
                window.CompleteSnap();
            });
            _report.Check($"{monitor.DeviceName}: region selection completes in display pixels",
                selection is { } result && result.HMonitor == monitor.HMonitor && result.Region == region);
        }
        finally
        {
            OnUi(window.CloseFromController);
        }
    }

    private static ClosedAppWindow Track(string kind, Window window, object state) =>
        new(kind, new WeakReference<object>(window), new WeakReference<object>(window.Content), new WeakReference<object>(state));

    private void CloseAppWindow(Window window, string kind)
    {
        var handle = OnUi(() => WindowNative.GetWindowHandle(window));
        OnUi(window.Close);
        _report.Check($"{kind}: native window closed", Until(() => !Native.Exists(handle), gone => gone, 5));
    }
}
