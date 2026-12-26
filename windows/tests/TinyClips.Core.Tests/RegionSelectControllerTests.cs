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
        public async Task CountdownFreezeStartsAllCapturesBeforeHelpersAndRejectsResizedSelections()
        {
            var frame = new CapturedFrame(new byte[800 * 600 * 4], 800, 600);
            var delayed = new TaskCompletionSource<CapturedFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            var capture = new FakeCapture(frame, frame, delayed.Task);
            using var services = new ServiceCollection()
                .AddSingleton<IScreenCaptureService>(capture)
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            var monitors = new[] { Monitor(0, 1), Monitor(-800, 2) };
            var shown = new List<MonitorInfo>();
            var closed = new List<MonitorInfo>();
            var pending = RegionSelectController.CaptureFrozenMonitorFramesAsync(monitors, monitor =>
            {
                Assert.Equal(2, capture.Started);
                shown.Add(monitor);
                return () => closed.Add(monitor);
            }, TestContext.Current.CancellationToken);

            Assert.Equal(monitors, shown);
            Assert.Empty(closed);
            delayed.SetResult(frame);
            var frames = await pending;
            Assert.Equal(monitors, closed);
            var original = frames[2];
            Assert.Same(frame, RegionSelectController.RequireFrozenFrame(monitors[1], original));
            Assert.Throws<FreezeCaptureException>(() =>
                RegionSelectController.RequireFrozenFrame(monitors[1] with { Width = 640 }, original));
            Assert.Throws<FreezeCaptureException>(() =>
                RegionSelectController.RequireFrozenFrame(monitors[1] with { Height = 480 }, original));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task CountdownFreezeClosesHelpersOnCancellationOrSetupFailure(bool cancel)
        {
            var frame = new CapturedFrame(new byte[800 * 600 * 4], 800, 600);
            var delayed = new TaskCompletionSource<CapturedFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var services = new ServiceCollection()
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame, delayed.Task))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var closed = new List<nint>();
            var pending = RegionSelectController.CaptureFrozenMonitorFramesAsync(
                [Monitor(0, 1), Monitor(800, 2)], monitor =>
                {
                    if (!cancel && monitor.HMonitor == 2)
                    {
                        throw new InvalidOperationException("Cannot show helper");
                    }
                    return () => closed.Add(monitor.HMonitor);
                }, cancellation.Token);
            if (cancel)
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(
                    TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                Assert.Equal([1, 2], closed);
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
                Assert.Equal([1], closed);
            }
            delayed.SetResult(frame);
        }

        [Fact]
        public async Task FreezeWaitsForAllDisplaysAndSnapsToBoundsOnTheOriginalFrame()
        {
            var delayed = new TaskCompletionSource<CapturedFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = new CapturedFrame(new byte[800 * 600 * 4], 800, 600);
            var second = new CapturedFrame(new byte[800 * 600 * 4], 800, 600);
            second.BgraPixels[^4] = 73;
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()))
                .AddSingleton<IScreenCaptureService>(new FakeCapture(first, second, delayed.Task))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync([Monitor(0, 1), Monitor(-800, 2)],
                TestContext.Current.CancellationToken, requireFrozenBackdrop: true);
            Assert.Equal(2, RegionSelectWindow.Windows.Count);
            Assert.All(RegionSelectWindow.Windows, window => Assert.Equal(0, window.ActivationCount));
            delayed.SetResult(second);
            var left = RegionSelectWindow.Windows[1];
            await left.Activated.Task.WaitAsync(TestContext.Current.CancellationToken);
            left.SnapKey();
            Assert.True(left.SnapMode);
            left.Hover(-50, 550);
            var probe = Assert.IsType<RegionSnapProbe>(RegionSnapProbe.Current);
            var bounds = new PixelRect(-100, 500, 100, 100);
            probe.Publish(new RegionSnapTarget([new RegionSnapElement(bounds, RegionSnapRole.Pane)], 0), -50, 550);
            Assert.Equal(new PixelRect(700, 500, 100, 100), left.Highlight);
            left.PressEnter();
            var result = Assert.IsType<RegionSelectResult>(await selection.WaitAsync(
                TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(2, result.HMonitor);
            Assert.Same(second, result.Backdrop);
            Assert.Equal(73, result.CropFrozen().BgraPixels[^4]);
            Assert.Throws<FreezeCaptureException>(() => (result with { Region = new PixelRect(800, 599, 1, 1) }).CropFrozen());
            Assert.All(RegionSelectWindow.Windows, window => Assert.True(window.Closed));
        }

        [Fact]
        public async Task CancellingWhileFreezingClosesOverlaysWithoutWaitingForALateFrame()
        {
            var frame = new CapturedFrame(new byte[800 * 600 * 4], 800, 600);
            var delayed = new TaskCompletionSource<CapturedFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()))
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame, delayed.Task))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            RegionSelectWindow.Windows.Clear();
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var selection = RegionSelectController.RunAsync([Monitor(0, 1), Monitor(800, 2)],
                cancellation.Token, requireFrozenBackdrop: true);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => selection.WaitAsync(
                TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            delayed.SetResult(frame);
            Assert.All(RegionSelectWindow.Windows, window =>
            {
                Assert.True(window.Closed);
                Assert.Equal(0, window.ActivationCount);
            });
        }

        [Fact]
        public async Task FreezeRejectsMismatchedDisplayWithoutActivatingAnyOverlay()
        {
            var frame = new CapturedFrame(new byte[800 * 600 * 4], 800, 600);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()))
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, new CapturedFrame(new byte[4], 1, 1)))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            RegionSelectWindow.Windows.Clear();
            await Assert.ThrowsAsync<FreezeCaptureException>(() => RegionSelectController.RunAsync(
                [Monitor(0, 1), Monitor(800, 2)], TestContext.Current.CancellationToken, requireFrozenBackdrop: true));
            Assert.All(RegionSelectWindow.Windows, window =>
            {
                Assert.True(window.Closed);
                Assert.Equal(0, window.ActivationCount);
            });
        }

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
            Assert.All(RegionSelectWindow.Windows, window => Assert.Equal(window.IsInputOwner, window.Magnifier));

            left.SnapKey();
            Assert.False(settings.RegionMagnifierEnabled);
            Assert.All(RegionSelectWindow.Windows, window => Assert.True(window.SnapMode));
            Assert.All(RegionSelectWindow.Windows, window => Assert.False(window.Magnifier));
            left.MagnifierKey();
            Assert.True(settings.RegionMagnifierEnabled);
            Assert.All(RegionSelectWindow.Windows, window => Assert.False(window.SnapMode));
            Assert.All(RegionSelectWindow.Windows, window => Assert.Equal(window.IsInputOwner, window.Magnifier));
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
            Assert.All(RegionSelectWindow.Windows, window => Assert.Equal(window.IsInputOwner, window.Magnifier));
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

        [Fact]
        public async Task MonitorOwnershipCanTransferOnlyBeforeTheFirstCorner()
        {
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()))
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), Monitor(800, 2) }, cancellation.Token);
            var left = RegionSelectWindow.Windows[0];
            var right = RegionSelectWindow.Windows[1];

            left.StartKeyboardSelection();
            Assert.True(left.IsInputOwner);
            Assert.True(right.TryClaim());
            Assert.True(right.IsInputOwner);
            Assert.False(left.IsInputOwner);

            var activations = right.ActivationCount;
            right.State = RegionSelectionState.Anchored;
            Assert.False(left.TryClaim());
            Assert.Equal(++activations, right.ActivationCount);
            right.State = RegionSelectionState.Ready;
            Assert.False(left.TryClaim());
            Assert.Equal(++activations, right.ActivationCount);
            right.State = RegionSelectionState.Aiming;
            right.IsDragging = true;
            Assert.False(left.TryClaim());
            Assert.Equal(++activations, right.ActivationCount);
            right.IsDragging = false;
            Assert.True(left.TryClaim());
            Assert.Equal(activations, right.ActivationCount);

            cancellation.Cancel();
            Assert.Null(await selection);
        }

        [Fact]
        public async Task MagnifierPermissionFollowsTheOwnerWithTheMagnifierOff()
        {
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()) { RegionMagnifierEnabled = false })
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), Monitor(800, 2) }, cancellation.Token);
            var left = RegionSelectWindow.Windows[0];
            var right = RegionSelectWindow.Windows[1];

            // Space shows the magnifiers on the dragging overlay even when M is off.
            Assert.True(right.TryClaim());
            Assert.True(right.MagnifierAllowed);
            Assert.False(left.MagnifierAllowed);
            Assert.False(right.Magnifier);
            Assert.True(left.TryClaim());
            Assert.True(left.MagnifierAllowed);
            Assert.False(right.MagnifierAllowed);

            cancellation.Cancel();
            Assert.Null(await selection);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(PrecisionTool.Color)]
        public async Task CtrlStartsTheSlowPointerOnTheOverlayThatGetsTheMoves(PrecisionTool? tool)
        {
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()))
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), Monitor(800, 2) }, cancellation.Token,
                precisionTool: tool);
            var left = RegionSelectWindow.Windows[0];
            var right = RegionSelectWindow.Windows[1];
            Assert.All(RegionSelectWindow.Windows, window => Assert.Equal(tool, window.Tool));

            // Without a drag each overlay checks whether the cursor is on its display.
            Assert.True(left.TryClaim());
            left.PrecisionKey(true);
            Assert.Equal((1, 1), (left.PrecisionStarts, right.PrecisionStarts));

            // Hover moves ownership but not keyboard focus. No move follows Ctrl-up on the left.
            right.Hover(810, 10);
            Assert.True(right.IsInputOwner);
            left.PrecisionKey(false);
            Assert.Equal((1, 1), (left.PrecisionEnds, right.PrecisionEnds));

            // A drag captures the pointer, so only the dragging overlay gets the moves.
            right.IsDragging = true;
            left.PrecisionKey(true);
            Assert.Equal((1, 2), (left.PrecisionStarts, right.PrecisionStarts));
            left.Deactivate();
            Assert.Equal((2, 2), (left.PrecisionEnds, right.PrecisionEnds));

            cancellation.Cancel();
            Assert.Null(await selection);
        }

        [Fact]
        public async Task KeysOnAnyOverlayRouteToTheSelectionOwner()
        {
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()))
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), Monitor(800, 2) }, cancellation.Token);
            var left = RegionSelectWindow.Windows[0];
            var right = RegionSelectWindow.Windows[1];

            // Windows may leave focus on either overlay; both must reach the initial input owner.
            var initial = Assert.Single(RegionSelectWindow.Windows, window => window.IsInputOwner);
            Assert.Same(initial, left.KeyboardOwner);
            Assert.Same(initial, right.KeyboardOwner);

            var other = initial == left ? right : left;
            Assert.True(other.TryClaim());
            Assert.Same(other, left.KeyboardOwner);
            Assert.Same(other, right.KeyboardOwner);

            cancellation.Cancel();
            Assert.Null(await selection);
            Assert.Null(left.KeyboardOwner);
        }

        [Theory]
        [InlineData(800, 0, 96)]
        [InlineData(-800, 0, 144)]
        [InlineData(0, -600, 192)]
        public async Task HoverTransfersInputAndMagnifierBetweenMonitors(int x, int y, int dpi)
        {
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()) { RegionMagnifierEnabled = true })
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var secondMonitor = Monitor(x, 2) with { Y = y, DpiX = dpi, DpiY = dpi };
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), secondMonitor }, cancellation.Token);
            var first = RegionSelectWindow.Windows[0];
            var second = RegionSelectWindow.Windows[1];

            first.Hover(120, 150);
            Assert.True(first.IsInputOwner);
            Assert.True(first.Magnifier);
            Assert.False(second.IsInputOwner);
            Assert.False(second.Magnifier);

            second.Hover(x + 120, y + 150);
            Assert.False(first.IsInputOwner);
            Assert.False(first.Magnifier);
            Assert.True(second.IsInputOwner);
            Assert.True(second.Magnifier);
            Assert.Same(second, first.KeyboardOwner);
            Assert.Same(second, second.KeyboardOwner);

            second.StartKeyboardSelection();
            first.Hover(125, 155);
            Assert.True(first.IsInputOwner);
            Assert.True(first.Magnifier);
            Assert.False(second.IsInputOwner);
            Assert.False(second.Magnifier);
            Assert.Same(first, second.KeyboardOwner);

            cancellation.Cancel();
            Assert.Null(await selection);
        }

        [Theory]
        [InlineData(RegionSelectionState.Anchored, false)]
        [InlineData(RegionSelectionState.Ready, false)]
        [InlineData(RegionSelectionState.Aiming, true)]
        public async Task HoverCannotStealAnAnchoredReviewedOrDraggingSelection(RegionSelectionState state, bool dragging)
        {
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()) { RegionMagnifierEnabled = true })
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), Monitor(800, 2) }, cancellation.Token);
            var first = RegionSelectWindow.Windows[0];
            var second = RegionSelectWindow.Windows[1];
            Assert.True(first.TryClaim());
            first.State = state;
            first.IsDragging = dragging;
            var activations = first.ActivationCount;

            second.Hover(1010, 125);
            Assert.True(first.IsInputOwner);
            Assert.True(first.Magnifier);
            Assert.False(second.IsInputOwner);
            Assert.False(second.Magnifier);
            Assert.Same(first, second.KeyboardOwner);
            Assert.Equal(activations, first.ActivationCount);
            Assert.False(selection.IsCompleted);

            cancellation.Cancel();
            Assert.Null(await selection);
        }

        [Fact]
        public async Task SnapCanMoveToAnotherMonitorBeforeTheFirstCorner()
        {
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()))
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), Monitor(800, 2) }, TestContext.Current.CancellationToken);
            var left = RegionSelectWindow.Windows[0];
            var right = RegionSelectWindow.Windows[1];

            left.StartKeyboardSelection();
            left.SnapKey();
            right.Hover(1010, 125);
            var probe = Assert.IsType<RegionSnapProbe>(RegionSnapProbe.Current);
            probe.Publish(new RegionSnapTarget(
                new[] { new RegionSnapElement(new PixelRect(930, 80, 400, 300), RegionSnapRole.Pane) }, 0), 1010, 125);
            Assert.NotNull(right.Highlight);
            left.PressEnter();

            var result = Assert.IsType<RegionSelectResult>(
                await selection.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal((nint)2, result.HMonitor);
            Assert.Equal(new PixelRect(130, 80, 400, 300), result.Region);
        }

        [Fact]
        public async Task MouseReviewEndsSnappingAndIgnoresLateProbeResults()
        {
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()))
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), Monitor(800, 2) }, cancellation.Token);
            var left = RegionSelectWindow.Windows[0];
            var right = RegionSelectWindow.Windows[1];
            Assert.True(left.TryClaim());
            left.SnapKey();
            left.Hover(150, 125);
            var probe = Assert.IsType<RegionSnapProbe>(RegionSnapProbe.Current);
            var target = new RegionSnapTarget(
                new[] { new RegionSnapElement(new PixelRect(100, 80, 400, 300), RegionSnapRole.Pane) }, 0);
            probe.Publish(target, 150, 125);
            Assert.NotNull(left.Highlight);

            left.StartMouseReview();
            Assert.All(RegionSelectWindow.Windows, window => Assert.False(window.SnapMode));
            Assert.Null(left.Highlight);
            probe.Publish(target, 150, 125);
            Assert.Null(left.Highlight);
            Assert.Null(right.Highlight);

            cancellation.Cancel();
            Assert.Null(await selection);
        }

        [Fact]
        public async Task MouseWheelStepsSnapOnHoveredMonitor()
        {
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(new CaptureSettings(new MemorySettings()))
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), Monitor(800, 2) }, cancellation.Token);
            var left = RegionSelectWindow.Windows[0];
            var right = RegionSelectWindow.Windows[1];
            left.StartKeyboardSelection();
            left.SnapKey();
            right.Hover(1010, 125);
            var probe = Assert.IsType<RegionSnapProbe>(RegionSnapProbe.Current);
            var inner = new PixelRect(930, 80, 200, 200);
            var outer = new PixelRect(850, 50, 500, 400);
            probe.Publish(new RegionSnapTarget(
                new[] { new RegionSnapElement(inner, RegionSnapRole.Pane), new RegionSnapElement(outer, RegionSnapRole.Window) }, 0),
                1010, 125);
            Assert.False(left.IsInputOwner);
            Assert.True(right.IsInputOwner);
            Assert.Equal(new PixelRect(130, 80, 200, 200), right.Highlight);
            Assert.False(left.SnapWheel(1));
            Assert.True(right.SnapWheel(1));
            Assert.Equal(new PixelRect(50, 50, 500, 400), right.Highlight);
            left.IsDragging = true;
            Assert.False(right.SnapWheel(-1));
            left.IsDragging = false;
            right.IsDragging = true;
            Assert.False(right.SnapWheel(-1));
            right.IsDragging = false;
            right.State = RegionSelectionState.Ready;
            Assert.False(right.SnapWheel(-1));

            cancellation.Cancel();
            Assert.Null(await selection);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task InstructionsPreferenceIsSnapshottedForAllOverlays(bool showInstructions)
        {
            var settings = new CaptureSettings(new MemorySettings()) { ShowRegionCaptureInstructions = showInstructions };
            var frame = new CapturedFrame(new byte[4], 1, 1);
            using var services = new ServiceCollection()
                .AddSingleton<ICaptureSettings>(settings)
                .AddSingleton<IScreenCaptureService>(new FakeCapture(frame, frame))
                .BuildServiceProvider();
            TinyClips.App.App.Services = services;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            RegionSelectWindow.Windows.Clear();
            var selection = RegionSelectController.RunAsync(new[] { Monitor(0, 1), Monitor(800, 2) }, cancellation.Token);
            settings.ShowRegionCaptureInstructions = !showInstructions;
            Assert.All(RegionSelectWindow.Windows, window => Assert.Equal(showInstructions, window.ShowInstructions));
            cancellation.Cancel();
            Assert.Null(await selection);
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

        private sealed class FakeCapture(CapturedFrame first, CapturedFrame second, Task<CapturedFrame>? delayed = null) : IScreenCaptureService
        {
            public int Started { get; private set; }
            public void WarmUp() { }
            public Task<CapturedFrame> CaptureMonitorAsync(
                nint hMonitor, PixelRect? region = null, bool includeCursor = false,
                CancellationToken cancellationToken = default)
            {
                Started++;
                return hMonitor == 1 ? Task.FromResult(first) : delayed ?? Task.FromResult(second);
            }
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
        private readonly Task<CapturedFrame?> _backdrop;
        private readonly Action<RegionSelectResult?> _complete;
        private readonly Action<bool> _magnifierKey;
        private readonly Action<bool> _snapKey;
        private readonly Action<RegionSelectWindow, int, int> _hover;
        private readonly Func<RegionSelectWindow, int, bool> _snapWheel;
        private readonly Action _enter;
        private readonly Func<RegionSelectWindow?> _keyboardOwner;
        private readonly Func<RegionSelectWindow, bool> _tryClaimMonitor;
        private readonly Action<RegionSelectWindow> _keyboardSelectionStarted;
        private readonly Action _selectionReview;
        private readonly Action<bool> _precisionKey;
        private readonly Action _deactivated;
        private bool _snapMode;

        public static List<RegionSelectWindow> Windows { get; } = [];
        public nint WindowHandle { get; }
        public bool IsDragging { get; set; }
        public bool IsKeyboardOwned => false;
        public RegionSelectionState State { get; set; } = RegionSelectionState.Aiming;
        public bool CanTransferMonitor => !IsDragging && State == RegionSelectionState.Aiming;
        public bool IsInputOwner { get; private set; }
        public bool ShowInstructions { get; }
        public (int X, int Y) AimDesktopPoint => (_monitor.X + (_monitor.Width / 2), _monitor.Y + (_monitor.Height / 2));
        public bool HasSnapHighlight => _snapMode && Highlight is not null;
        public bool SnapMode => _snapMode;
        public bool Magnifier { get; private set; }
        public bool MagnifierAllowed { get; private set; }
        public PixelRect? Highlight { get; private set; }
        public bool Closed { get; private set; }
        public int ActivationCount { get; private set; }
        public int PrecisionStarts { get; private set; }
        public int PrecisionEnds { get; private set; }
        public PrecisionTool? Tool { get; }

        public RegionSelectWindow(
            MonitorInfo monitor, Task<CapturedFrame?> backdrop, Action<RegionSelectResult?> complete,
            Action<bool> magnifierKey, Action deactivated, Action<bool> snapKey,
            Action<RegionSelectWindow, int, int> hover, Action<int> step,
            Func<RegionSelectWindow, int, bool> snapWheel, Action enter,
            Func<RegionSelectWindow?> keyboardOwner,
            Func<RegionSelectWindow, bool> tryClaimMonitor,
            Action<RegionSelectWindow> keyboardSelectionStarted,
            Action selectionReview,
            Action<bool> precisionKey,
            bool confirmRegionSelection, bool showInstructions, int initialX, int initialY, bool requireFrozenBackdrop,
            PrecisionTool? precisionTool = null)
        {
            _monitor = monitor;
            _backdrop = backdrop;
            _complete = complete;
            _magnifierKey = magnifierKey;
            _snapKey = snapKey;
            _hover = hover;
            _snapWheel = snapWheel;
            _enter = enter;
            _keyboardOwner = keyboardOwner;
            _tryClaimMonitor = tryClaimMonitor;
            _keyboardSelectionStarted = keyboardSelectionStarted;
            _selectionReview = selectionReview;
            _precisionKey = precisionKey;
            _deactivated = deactivated;
            Tool = precisionTool;
            ShowInstructions = showInstructions;
            WindowHandle = 100 + Windows.Count;
            Windows.Add(this);
        }

        public void SetMagnifierActive(bool active, bool allowed)
        {
            Magnifier = active && allowed;
            MagnifierAllowed = allowed;
        }
        public void SetInputOwner(bool isOwner) => IsInputOwner = isOwner;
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
                Select(bounds);
            }
        }
        public void MagnifierKey() => _magnifierKey(false);
        public void SnapKey() => _snapKey(false);
        public bool TryClaim() => _tryClaimMonitor(this);
        public RegionSelectWindow? KeyboardOwner => _keyboardOwner();
        public void StartKeyboardSelection() => _keyboardSelectionStarted(this);
        public void StartMouseReview() => _selectionReview();
        public void PrecisionKey(bool down) => _precisionKey(down);
        public void Deactivate() => _deactivated();
        public void BeginPrecisionPointer() => PrecisionStarts++;
        public void EndPrecisionPointer() => PrecisionEnds++;
        public bool SnapWheel(int delta) => _snapWheel(this, delta);
        public void Hover(int x, int y) => _hover(this, x, y);
        public void PressEnter()
        {
            if (_snapMode && !IsDragging) _enter();
        }
        public void Select(PixelRect region) =>
            _complete(new RegionSelectResult(_monitor.HMonitor, region, _backdrop.GetAwaiter().GetResult()));
        public async Task<bool> PrepareFrozenAsync() =>
            await _backdrop is { } frame && frame.Width == _monitor.Width && frame.Height == _monitor.Height;
        public void AllowFrozenReveal() { }
        public TaskCompletionSource Activated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Activate()
        {
            ActivationCount++;
            Activated.TrySetResult();
        }
        public void CloseFromController() => Closed = true;
    }
}
