using Microsoft.Extensions.DependencyInjection;
using TinyClips.App;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.Core.Tests
{
    public sealed class RegionSelectControllerTests
    {
        [Fact]
        public async Task SnapResetsBetweenSelectionsAndExcludesTheSavedMagnifier()
        {
            var settings = new CaptureSettings(new MemorySettings()) { RegionMagnifierEnabled = true };
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(settings)
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            var monitors = new[] { Monitor(0, 1), Monitor(800, 2) };
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(monitors, cancellation.Token);
            var left = RegionSelectWindow.Windows[0];
            Assert.All(RegionSelectWindow.Windows, window => Assert.True(window.Magnifier));

            left.SnapKey();
            Assert.False(settings.RegionMagnifierEnabled);
            Assert.All(RegionSelectWindow.Windows, window => Assert.True(window.SnapMode));
            Assert.All(RegionSelectWindow.Windows, window => Assert.False(window.Magnifier));
            left.MagnifierKey();
            Assert.True(settings.RegionMagnifierEnabled);
            Assert.All(RegionSelectWindow.Windows, window => Assert.False(window.SnapMode));
            Assert.All(RegionSelectWindow.Windows, window => Assert.True(window.Magnifier));
            left.SnapKey();
            Assert.False(settings.RegionMagnifierEnabled);
            cancellation.Cancel();
            Assert.Null(await selection);

            using var nextCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var next = RegionSelectController.RunAsync(monitors, nextCancellation.Token);
            Assert.All(RegionSelectWindow.Windows, window => Assert.False(window.SnapMode));
            RegionSelectWindow.Windows[0].MagnifierKey();
            nextCancellation.Cancel();
            Assert.Null(await next);

            using var lastCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var last = RegionSelectController.RunAsync(monitors, lastCancellation.Token);
            Assert.All(RegionSelectWindow.Windows, window => Assert.False(window.SnapMode));
            Assert.All(RegionSelectWindow.Windows, window => Assert.True(window.Magnifier));
            lastCancellation.Cancel();
            Assert.Null(await last);
        }

        [Fact]
        public async Task EnterInFocusedOverlayCommitsTheHighlightedMonitor()
        {
            var firstFrame = new CapturedFrame(new byte[4], 1, 1);
            var secondFrame = new CapturedFrame(new byte[4], 1, 1);
            var settings = new CaptureSettings(new MemorySettings());
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(settings)
                .AddSingleton<IScreenCaptureService>(new FakeCapture(firstFrame, secondFrame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            RegionSelectWindow.Windows.Clear();
            var monitors = new[] { Monitor(0, 1), Monitor(800, 2) };
            var selection = RegionSelectController.RunAsync(monitors, TestContext.Current.CancellationToken);
            var left = RegionSelectWindow.Windows[0];
            var right = RegionSelectWindow.Windows[1];

            left.SnapKey();
            left.PressEnter();
            Assert.False(selection.IsCompleted);

            right.Hover(1010, 125);
            var probe = Assert.IsType<RegionSnapProbe>(RegionSnapProbe.Current);
            var bounds = new PixelRect(930, 80, 400, 300);
            probe.Publish(new RegionSnapTarget(
                new[] { new RegionSnapElement(bounds, RegionSnapRole.Pane) }, 0), 1010, 125);
            Assert.Null(left.Highlight);
            Assert.Equal(new PixelRect(130, 80, 400, 300), right.Highlight);

            right.IsDragging = true;
            left.PressEnter();
            Assert.False(selection.IsCompleted);
            right.IsDragging = false;
            left.PressEnter();

            var result = Assert.IsType<RegionSelectResult>(
                await selection.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal((nint)2, result.HMonitor);
            Assert.Equal(new PixelRect(130, 80, 400, 300), result.Region);
            Assert.Same(secondFrame, result.Backdrop);
            Assert.True(left.Closed);
            Assert.True(right.Closed);
        }

        private static MonitorInfo Monitor(int x, nint handle) => new()
        {
            DeviceName = $"monitor-{handle}",
            X = x,
            Y = 0,
            Width = 800,
            Height = 600,
            WorkAreaX = x,
            WorkAreaY = 0,
            WorkAreaWidth = 800,
            WorkAreaHeight = 600,
            DpiX = 96,
            DpiY = 96,
            IsPrimary = handle == 1,
            HMonitor = handle,
        };

        private sealed class MemorySettings : ISettingsService
        {
            private readonly Dictionary<string, object?> _values = [];
            public AppTheme Theme { get; set; }
            public string SaveDirectory { get; set; } = string.Empty;
            public T Get<T>(string key, T defaultValue) =>
                _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;
            public void Set<T>(string key, T value) => _values[key] = value;
        }

        private sealed class FakeCapture(CapturedFrame first, CapturedFrame second) : IScreenCaptureService
        {
            public void WarmUp() { }
            public Task<CapturedFrame> CaptureMonitorAsync(
                nint hMonitor, PixelRect? region = null, bool includeCursor = false,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(hMonitor == 1 ? first : second);
            public Task<CapturedFrame> CaptureAsync(
                CaptureTarget target, PixelRect? region = null, bool includeCursor = false,
                CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
        }
    }
}

namespace Microsoft.UI.Dispatching
{
    internal enum DispatcherQueuePriority { Low }

    internal sealed class DispatcherQueue
    {
        public bool HasThreadAccess => true;
        public static DispatcherQueue GetForCurrentThread() => new();
        public bool TryEnqueue(Action callback) { callback(); return true; }
        public bool TryEnqueue(DispatcherQueuePriority priority, Action callback) => TryEnqueue(callback);
    }
}

namespace TinyClips.App
{
    internal static class App
    {
        public static IServiceProvider Services { get; set; } = null!;
    }

    internal static class CaptureFlowTrace
    {
        public static void Mark(string message) { }
    }

    internal sealed record WindowPickerCandidate(nint Hwnd, WindowPickerTarget Target);

    internal static class WindowEnumerator
    {
        public static IReadOnlyList<WindowPickerCandidate> GetWindows() => [];
    }

    internal readonly record struct RegionSnapProbeResult(long Token, int X, int Y, RegionSnapTarget? Target);

    internal sealed class RegionSnapProbe : IDisposable
    {
        private readonly Action<RegionSnapProbeResult> _onResult;
        private long _token;
        public static RegionSnapProbe? Current { get; private set; }

        public RegionSnapProbe(IReadOnlyList<WindowPickerTarget> targets, Action<RegionSnapProbeResult> onResult)
        {
            _onResult = onResult;
            Current = this;
        }

        public long Request(int x, int y) => ++_token;
        public void Publish(RegionSnapTarget target, int x, int y) =>
            _onResult(new RegionSnapProbeResult(_token, x, y, target));
        public void Dispose() { }
    }

    internal sealed class RegionSelectWindow
    {
        private readonly MonitorInfo _monitor;
        private readonly CapturedFrame? _frame;
        private readonly Action<RegionSelectResult?> _complete;
        private readonly Action<bool> _magnifierKey;
        private readonly Action<bool> _snapKey;
        private readonly Action<int, int> _hover;
        private readonly Action _enter;
        private bool _snapMode;

        public static List<RegionSelectWindow> Windows { get; } = [];
        public nint WindowHandle { get; }
        public bool IsDragging { get; set; }
        public bool HasSnapHighlight => _snapMode && Highlight is not null;
        public bool SnapMode => _snapMode;
        public bool Magnifier { get; private set; }
        public PixelRect? Highlight { get; private set; }
        public bool Closed { get; private set; }

        public RegionSelectWindow(
            MonitorInfo monitor, Task<CapturedFrame?> backdrop, Action<RegionSelectResult?> complete,
            Action<bool> magnifierKey, Action deactivated, Action<bool> snapKey,
            Action<int, int> hover, Action<int> step, Action enter)
        {
            _monitor = monitor;
            _frame = backdrop.GetAwaiter().GetResult();
            _complete = complete;
            _magnifierKey = magnifierKey;
            _snapKey = snapKey;
            _hover = hover;
            _enter = enter;
            WindowHandle = 100 + Windows.Count;
            Windows.Add(this);
        }

        public void SetMagnifierActive(bool active, bool allowed) => Magnifier = active && allowed;
        public void SetSnapMode(bool active)
        {
            _snapMode = active;
            if (!active) Highlight = null;
        }
        public void SetSnapHighlight(PixelRect? bounds, string? label)
        {
            if (_snapMode && !IsDragging) Highlight = bounds;
        }
        public void CompleteSnap()
        {
            if (_snapMode && !IsDragging && Highlight is { } bounds)
            {
                _complete(new RegionSelectResult(_monitor.HMonitor, bounds, _frame));
            }
        }
        public void MagnifierKey() => _magnifierKey(false);
        public void SnapKey() => _snapKey(false);
        public void Hover(int x, int y) => _hover(x, y);
        public void PressEnter()
        {
            if (_snapMode && !IsDragging) _enter();
        }
        public void Activate() { }
        public void CloseFromController() => Closed = true;
    }
}
