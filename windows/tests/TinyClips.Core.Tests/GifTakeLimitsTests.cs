using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class GifTakeLimitsTests
{
    private const ulong GiB = 1UL << 30;

    [Theory]
    [InlineData(640, 360, 16, 900, 90.0, true, true)]
    [InlineData(1920, 1080, 16, 129, 12.9, true, true)]
    [InlineData(1920, 1080, 8, 64, 6.4, true, false)]
    [InlineData(2560, 1440, 16, 72, 7.2, true, false)]
    [InlineData(3840, 2160, 16, 32, 3.2, false, false)]
    public void Capacity_MatchesPolicyTable(int width, int height, int ramGiB, int slots, double manual, bool five, bool ten)
    {
        var capacity = GifCapacity.Calculate(width, height, 10, (ulong)ramGiB * GiB);

        Assert.Equal(slots, capacity.Slots);
        Assert.Equal(manual, capacity.ManualLimitSeconds, 6);
        Assert.Equal(five, capacity.Fits(GifTakeDuration.FiveSeconds));
        Assert.Equal(ten, capacity.Fits(GifTakeDuration.TenSeconds));
        Assert.True(capacity.Fits(GifTakeDuration.Manual));
    }

    [Fact]
    public void Capacity_At4KAndFiveFps_AllowsFiveSeconds()
    {
        var capacity = GifCapacity.Calculate(3840, 2160, 5, 16 * GiB);

        Assert.True(capacity.Fits(GifTakeDuration.FiveSeconds));
        Assert.False(capacity.Fits(GifTakeDuration.TenSeconds));
        Assert.Equal("Manual · up to 6 s", capacity.ManualLabel);
        Assert.Equal("6 seconds", GifTakeText.SpokenSeconds(capacity.ManualLimitSeconds));
        Assert.Equal("<1 s", GifTakeText.Seconds(0.6));
    }

    [Fact]
    public void Capacity_ExactFitAndOneFrameShort()
    {
        const long bytesPerFrame = 1000;
        var budget = GifCapacity.ByteBudgetFor(16_000 * 16);
        Assert.Equal(16_000, budget);

        // 16 slots at 3 fps: 5 s needs ceil(15) = 15 slots and fits.
        Assert.True(GifCapacity.Calculate(bytesPerFrame, 3, 16_000 * 16).Fits(GifTakeDuration.FiveSeconds));
        // 15 slots at 3.2 fps: 5 s needs 16, one more than fits.
        var short1 = GifCapacity.Calculate(bytesPerFrame, 3.2, 15_000 * 16);
        Assert.Equal(15, short1.Slots);
        Assert.False(short1.Fits(GifTakeDuration.FiveSeconds));
        Assert.Equal(
            "Up to 4 s at 3.2 fps. For 5 s, select a smaller region or lower the GIF frame rate.",
            short1.UnavailableReason(GifTakeDuration.FiveSeconds));
    }

    [Fact]
    public void Capacity_WithNoRoomForOneFrame_BlocksEveryChoice()
    {
        var capacity = GifCapacity.Calculate(1_000_000, 10, 8_000_000);

        Assert.False(capacity.CanRecord);
        Assert.Null(capacity.PlanFor(GifTakeDuration.Manual));
        Assert.NotNull(capacity.UnavailableReason(GifTakeDuration.Manual));
    }

    [Fact]
    public void Gate_SteadyTenFps_KeepsFiftyFramesForFiveSeconds()
    {
        var plan = GifCapacity.Calculate(640, 360, 10, 16 * GiB).PlanFor(GifTakeDuration.FiveSeconds)!;
        var gate = new GifFrameGate(plan);
        var starts = new List<TimeSpan>();
        GifFrameDecision last = default;

        // A 3 ms-jittered pump that keeps running past the end, as a late timer would.
        for (var tick = 0; tick < 60; tick++)
        {
            var t = TimeSpan.FromMilliseconds(tick * 100 + (tick % 2 == 0 ? 3 : -3));
            last = gate.Offer(t < TimeSpan.Zero ? TimeSpan.Zero : t, 100);
            if (last.Kind == GifFrameDecisionKind.Accept)
            {
                starts.Add(last.Time);
            }
        }

        Assert.Equal(50, starts.Count);
        Assert.True(gate.IsClosed);
        Assert.Equal(TimeSpan.FromSeconds(4.9), starts[^1]);
        var timing = GifFrameTiming.Delays(starts, plan.Limit, 2);
        Assert.Equal(50, timing.Count);
        Assert.All(timing, frame => Assert.Equal(10, frame.DelayCentiseconds));
        Assert.Equal(500, timing.Sum(frame => frame.DelayCentiseconds));
    }

    [Fact]
    public void Gate_RejectsSecondSampleInOneSlot_AndStampsLateFramesWithTheirTime()
    {
        var plan = GifCapacity.Calculate(640, 360, 10, 16 * GiB).PlanFor(GifTakeDuration.Manual)!;
        var gate = new GifFrameGate(plan);

        Assert.Equal(TimeSpan.Zero, gate.Offer(TimeSpan.FromMilliseconds(20), 1).Time);
        Assert.Equal(GifFrameDecisionKind.Reject, gate.Offer(TimeSpan.FromMilliseconds(40), 1).Kind);
        // A static screen sends nothing for 1.2 s; the next frame keeps its real time.
        var late = gate.Offer(TimeSpan.FromMilliseconds(1300), 1);
        Assert.Equal(GifFrameDecisionKind.Accept, late.Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(1300), late.Time);
    }

    [Fact]
    public void Gate_BytesRunOut_StopsAtThatFrameBeforeTheFrameCap()
    {
        var plan = new GifTakePlan(GifTakeDuration.Manual, 90, 900, 10, ByteBudget: 250);
        var gate = new GifFrameGate(plan);

        Assert.Equal(GifFrameDecisionKind.Accept, gate.Offer(TimeSpan.Zero, 100).Kind);
        Assert.Equal(GifFrameDecisionKind.Accept, gate.Offer(TimeSpan.FromMilliseconds(100), 100).Kind);
        var full = gate.Offer(TimeSpan.FromMilliseconds(200), 100);

        Assert.Equal(GifFrameDecisionKind.LimitReached, full.Kind);
        Assert.Equal(GifLimitReason.Capacity, full.Reason);
        Assert.Equal(TimeSpan.FromMilliseconds(200), full.Time);
        Assert.Equal(2, gate.Count);
        Assert.Equal(GifFrameDecisionKind.Reject, gate.Offer(TimeSpan.FromMilliseconds(300), 1).Kind);
    }

    [Fact]
    public void Gate_FrameAfterTheEnd_ReportsTheLimitAtThePlannedEnd()
    {
        var plan = GifCapacity.Calculate(640, 360, 10, 16 * GiB).PlanFor(GifTakeDuration.FiveSeconds)!;
        var gate = new GifFrameGate(plan);
        gate.Offer(TimeSpan.Zero, 1);

        var late = gate.Offer(TimeSpan.FromSeconds(5.4), 1);

        Assert.Equal(GifFrameDecisionKind.LimitReached, late.Kind);
        Assert.Equal(GifLimitReason.Duration, late.Reason);
        Assert.Equal(TimeSpan.FromSeconds(5), late.Time);
    }

    [Fact]
    public void Timing_ThirtyFps_AddsUpToTheRealDuration()
    {
        var starts = Enumerable.Range(0, 150).Select(i => TimeSpan.FromSeconds(i / 30.0)).ToList();

        var timing = GifFrameTiming.Delays(starts, TimeSpan.FromSeconds(5), 2);

        Assert.Equal(150, timing.Count);
        Assert.Equal(500, timing.Sum(frame => frame.DelayCentiseconds));
        Assert.All(timing, frame => Assert.InRange(frame.DelayCentiseconds, 3, 4));
    }

    [Fact]
    public void Timing_FiftyFps_HonorsTheMinimumByFoldingShortFrames()
    {
        var starts = Enumerable.Range(0, 100).Select(i => TimeSpan.FromSeconds(i / 100.0)).ToList();

        var timing = GifFrameTiming.Delays(starts, TimeSpan.FromSeconds(1), 2);

        Assert.Equal(50, timing.Count);
        Assert.All(timing, frame => Assert.Equal(2, frame.DelayCentiseconds));
        Assert.Equal(100, timing.Sum(frame => frame.DelayCentiseconds));
    }

    [Fact]
    public void Timing_HoldsTheLastFrameThroughTheStopAndDropsAnyAfterIt()
    {
        var starts = new[] { TimeSpan.Zero, TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(3.1) };

        var timing = GifFrameTiming.Delays(starts, TimeSpan.FromSeconds(3), 2);

        Assert.Equal([0, 1, 2], timing.Select(frame => frame.SourceIndex));
        Assert.Equal([10, 240, 50], timing.Select(frame => frame.DelayCentiseconds));
    }

    [Fact]
    public void Timing_ASingleVeryShortFrame_UsesTheMinimum()
    {
        var timing = GifFrameTiming.Delays([TimeSpan.Zero], TimeSpan.FromMilliseconds(4), 2);

        Assert.Equal(2, Assert.Single(timing).DelayCentiseconds);
    }

    [Theory]
    [InlineData(0, "12 s to limit")]
    [InlineData(0.999, "12 s to limit")]
    [InlineData(1, "11 s to limit")]
    [InlineData(11.999, "1 s to limit")]
    [InlineData(12, "<1 s to limit")]
    [InlineData(13, "0 s to limit")]
    public void Text_FractionalLimitTicksAtWholeElapsedSeconds(double elapsed, string expected)
    {
        var plan = new GifTakePlan(GifTakeDuration.Manual, 12.9, 129, 10, 1);
        Assert.Equal(expected, GifTakeText.RemainingLabelForElapsed(TimeSpan.FromSeconds(elapsed), plan));
    }

    [Fact]
    public void Text_PresetsAndSubsecondLimits()
    {
        var preset = new GifTakePlan(GifTakeDuration.FiveSeconds, 5, 50, 10, 1);
        var manual = new GifTakePlan(GifTakeDuration.Manual, 0.6, 6, 10, 1);

        Assert.Equal("3 s left", GifTakeText.RemainingLabelForElapsed(TimeSpan.FromSeconds(2.8), preset));
        Assert.Equal("<1 s to limit", GifTakeText.RemainingLabelForElapsed(TimeSpan.FromSeconds(0.25), manual));
        Assert.Equal("5 s complete", GifTakeText.FinishingTitle(GifLimitReason.Duration, GifTakeDuration.FiveSeconds));
        Assert.Equal("GIF limit reached", GifTakeText.FinishingTitle(GifLimitReason.Capacity, GifTakeDuration.Manual));
    }

    [Fact]
    public void ManualStop_FreezesTheBoundaryBeforeAnyStopUi()
    {
        var source = ReadSource("Tray.App.cs");
        var stop = source.IndexOf("private async Task StopActiveRecordingAsync(", StringComparison.Ordinal);
        var branch = source.IndexOf("else if (gif.IsRecording)", stop, StringComparison.Ordinal);
        var freeze = source.IndexOf("gif.FreezeStopBoundary();", branch, StringComparison.Ordinal);
        var hide = source.IndexOf("HideRecordingIndicator();", branch, StringComparison.Ordinal);
        var processing = source.IndexOf("ShowProcessingIndicator(CaptureType.Gif", branch, StringComparison.Ordinal);

        Assert.True(branch > stop && freeze > branch, "The GIF stop branch must freeze its boundary.");
        Assert.True(freeze < hide && freeze < processing, "Stop UI work must not lengthen the GIF.");
    }

    [Fact]
    public void Take_StartsAtEmissionAfterHookAndBrandingSetup()
    {
        var source = ReadSource("Gif.RecordingService.cs");
        var start = source.IndexOf("public async Task StartAsync(", StringComparison.Ordinal);
        var hooks = source.IndexOf("StartMouseClickOverlay(captureTarget);", start, StringComparison.Ordinal);
        var branding = source.IndexOf("new BrandingOverlayCompositor()", start, StringComparison.Ordinal);
        var clock = source.IndexOf("RecordingTimeline.StartNow()", start, StringComparison.Ordinal);
        var deadline = source.IndexOf("new Timer(OnDeadline", start, StringComparison.Ordinal);
        var emit = source.IndexOf("_capture.BeginEmitting(timeline);", start, StringComparison.Ordinal);

        Assert.True(hooks > start && branding > hooks, "Hooks and branding are set up in StartAsync.");
        Assert.True(clock > branding && deadline > clock && emit > deadline, "The take clock starts after setup, right before emission.");
    }

    [Fact]
    public void RecordingClock_RunsOnThePanelThatShowsIt_AndStopsWithIt()
    {
        var source = ReadSource("Tray.App.cs");
        var start = source.IndexOf("private void StartRecordingTimer()", StringComparison.Ordinal);
        var startEnd = source.IndexOf("private void OnRecordingClockTick()", start, StringComparison.Ordinal);
        var startBody = source[start..startEnd];
        var stop = source.IndexOf("private void StopRecordingTimer()", StringComparison.Ordinal);
        var stopBody = source[stop..source.IndexOf("\n    }", stop, StringComparison.Ordinal)];

        Assert.Contains("_recordingClockOwner = _recordingIndicator;", startBody);
        Assert.Contains("_recordingClockOwner?.StartClock(interval, OnRecordingClockTick);", startBody);
        Assert.Contains("_recordingClockOwner?.StopClock();", stopBody);
        Assert.DoesNotContain("new DispatcherTimer", startBody);
    }

    [Fact]
    public void StartedRecording_EnablesStopAndTheClockFirst_AndCannotFailTheCapture()
    {
        var source = ReadSource("Tray.App.cs");
        var activate = source.IndexOf("private void ActivateRecordingIndicatorForStartedCapture(CaptureType type)", StringComparison.Ordinal);
        var body = source[activate..source.IndexOf("\n    }", activate, StringComparison.Ordinal)];
        var stop = body.IndexOf("(\"stop\",", StringComparison.Ordinal);
        var clock = body.IndexOf("(\"clock\", StartRecordingTimer)", StringComparison.Ordinal);
        var state = body.IndexOf("(\"recording state\", UpdateRecordingState)", stop, StringComparison.Ordinal);
        var optional = body.IndexOf("(\"audio controls\",", StringComparison.Ordinal);
        Assert.True(stop >= 0 && clock > stop && state > clock && optional > state, "Stop, the clock and the hotkeys come before optional UI.");
        Assert.Contains("RecordingActivation.Run(", body);

        // A throw once the recorder runs must not reach the handler that resets the take and
        // reports it unsaved.
        var started = source.IndexOf("catch (Exception ex) when (recordingStarted)", StringComparison.Ordinal);
        var cancelled = source.IndexOf("catch (OperationCanceledException)", started, StringComparison.Ordinal);
        Assert.True(started >= 0 && cancelled > started, "A started recording has its own handler, ahead of the failure handlers.");
        foreach (var mark in new[] { "video: StartAsync returned", "gif: StartAsync returned" })
        {
            var at = source.IndexOf(mark, StringComparison.Ordinal);
            var startCall = source.LastIndexOf(".StartAsync(", at, StringComparison.Ordinal);
            var afterStart = source[startCall..source.IndexOf("break;", at, StringComparison.Ordinal)];
            Assert.Contains("recordingStarted = true;", afterStart);
            Assert.DoesNotContain("UpdateRecordingState();", afterStart);
        }
    }

    [Fact]
    public void TrayToolTip_ShellRefusal_DoesNotStopTheRecordingStateUpdate()
    {
        var source = ReadSource("Tray.App.cs");
        var update = source.IndexOf("private void UpdateRecordingState()", StringComparison.Ordinal);
        var assign = source.IndexOf("icon.ToolTipText = ", update, StringComparison.Ordinal);
        var guard = source.LastIndexOf("try", assign, StringComparison.Ordinal);
        var between = string.Concat(source[guard..assign].Where(c => !char.IsWhiteSpace(c)));
        Assert.True(guard > update && between == "try{", "The tray tooltip is set inside a try so a shell refusal can't escape.");
    }

    [Fact]
    public void GifSetup_CollapsesTheDeviceHostsSoTheToolbarHasNoEmptyGaps()
    {
        var source = ReadSource("Recording.SetupWindow.cs");
        var configure = source.IndexOf("private void ConfigureForCaptureType()", StringComparison.Ordinal);
        var body = source[configure..source.IndexOf("\n    }", configure, StringComparison.Ordinal)];

        Assert.Contains("AudioDevices.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;", body);
        Assert.Contains("WebcamOptions.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;", body);
    }

    private static string ReadSource(string name)
    {
        using var stream = typeof(GifTakeLimitsTests).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}