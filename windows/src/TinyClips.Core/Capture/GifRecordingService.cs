using System.Text;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace TinyClips.Core.Capture;

/// <summary>
/// Records a screen, window or region to an animated GIF. A continuous WGC capture session
/// emits frames on a pause-aware timeline; a <see cref="GifFrameGate"/> keeps at most one native
/// frame per cadence slot within the take's frame and memory allowance. A take ends on Stop, at
/// its chosen duration or at its capacity, and is then encoded with delays measured from that
/// timeline, an infinite-loop application extension and optional max-width downscaling.
/// </summary>
public sealed class GifRecordingService : IGifRecordingService
{
    // Browsers play shorter GIF delays as 100 ms, so Windows never writes less than 20 ms.
    private const int MinimumDelayCentiseconds = 2;

    private readonly IMonitorService _monitors;
    private readonly IClipStorageService _storage;
    private readonly ICaptureSettings _settings;
    private readonly IClipAnalyticsService _analytics;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _frameLock = new();
    private readonly object _stopLock = new();

    private ContinuousCaptureSession? _capture;
    private int _captureFps;
    private int _discardRequested;
    private Task<string?>? _stopTask;
    private CaptureTarget? _preparedTarget;
    private PixelRect? _preparedRegion;

    // One take: guarded by _frameLock.
    private List<(CapturedFrame Frame, TimeSpan Start)>? _frames;
    private GifFrameGate? _frameGate;
    private GifTakePlan? _plan;
    private RecordingTimeline? _timeline;
    private Timer? _deadline;
    private int _takeId;
    private bool _finishDecided;
    private TimeSpan? _stopBoundary;
    private GifLimitReason? _endReason;

    private MouseClickMonitor? _clickMonitor;
    private MouseClickOverlayStyle _clickStyle;
    private int _clickOriginX;
    private int _clickOriginY;
    private BrandingOverlayCompositor? _branding;

    public GifRecordingService(
        IMonitorService monitors,
        IClipStorageService storage,
        ICaptureSettings settings,
        IClipAnalyticsService analytics)
    {
        _monitors = monitors;
        _storage = storage;
        _settings = settings;
        _analytics = analytics;
    }

    public bool IsRecording { get; private set; }

    public bool IsPaused { get; private set; }

    public event EventHandler<string?>? RecordingCompleted;

    public event EventHandler? RecordingStopped;

    public event EventHandler<GifLimitReachedEventArgs>? LimitReached;

    public int CurrentTakeId
    {
        get
        {
            lock (_frameLock)
            {
                return _takeId;
            }
        }
    }

    public GifTakePlan? ActivePlan
    {
        get
        {
            lock (_frameLock)
            {
                return IsRecording ? _plan : null;
            }
        }
    }

    public TimeSpan Elapsed
    {
        get
        {
            lock (_frameLock)
            {
                if (_timeline is not { } timeline || _plan is not { } plan)
                {
                    return TimeSpan.Zero;
                }

                var elapsed = _stopBoundary ?? timeline.Elapsed;
                return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed > plan.Limit ? plan.Limit : elapsed;
            }
        }
    }

    public GifLimitReason? EndReason
    {
        get
        {
            lock (_frameLock)
            {
                return _endReason;
            }
        }
    }

    private int CaptureFramesPerSecond => (int)Math.Round(Math.Clamp(_settings.GifFrameRate, 1, 50));

    /// <summary>Physical memory as the runtime sees it, which honors container limits.</summary>
    private static ulong PhysicalMemoryBytes => (ulong)Math.Max(0, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    public GifCapacity MeasureCapacity(CaptureTarget? target = null, PixelRect? region = null)
    {
        var captureTarget = ResolveTarget(target);
        var item = captureTarget.CreateItem()
            ?? throw new InvalidOperationException("Tiny Clips couldn't measure the selected target.");
        var encoded = CaptureOutputGeometry.Calculate(item.Size.Width, item.Size.Height, captureTarget.IsWindow ? null : region).Encoded;
        return GifCapacity.Calculate(encoded.Width, encoded.Height, CaptureFramesPerSecond, PhysicalMemoryBytes);
    }

    public async Task PrepareAsync(CaptureTarget? target = null, PixelRect? region = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRecording)
            {
                throw new InvalidOperationException("A GIF recording is already in progress.");
            }

            var captureTarget = ResolveTarget(target);
            if (_preparedTarget is { } existing && Matches(existing, _preparedRegion, captureTarget, region)
                && _captureFps == CaptureFramesPerSecond)
            {
                return;
            }

            DiscardPreparedCore();
            PrepareCore(captureTarget, region);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DiscardPreparedAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsRecording)
            {
                DiscardPreparedCore();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StartAsync(
        CaptureTarget? target = null,
        PixelRect? region = null,
        GifTakeDuration duration = GifTakeDuration.Manual,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRecording)
            {
                throw new InvalidOperationException("A GIF recording is already in progress.");
            }

            var captureTarget = ResolveTarget(target);
            if (_preparedTarget is null || !Matches(_preparedTarget, _preparedRegion, captureTarget, region)
                || _captureFps != CaptureFramesPerSecond)
            {
                DiscardPreparedCore();
                PrepareCore(captureTarget, region);
            }
            else
            {
                CaptureFlowTrace.Mark("gif: using pre-warmed capture session");
            }

            // Recheck against the size the session actually captures, which can differ from
            // what setup measured if the window or display changed since.
            var encoded = _capture!.OutputGeometry.Encoded;
            var capacity = GifCapacity.Calculate(encoded.Width, encoded.Height, _captureFps, PhysicalMemoryBytes);
            var plan = capacity.PlanFor(duration)
                ?? throw new GifCapacityException(capacity.UnavailableReason(duration)
                    ?? "This GIF duration no longer fits the selected target.");

            Interlocked.Exchange(ref _discardRequested, 0);
            _preparedTarget = null;
            _preparedRegion = null;

            // Hooks first, so their setup isn't counted as recorded time.
            lock (_frameLock)
            {
                _timeline = null;
            }

            StartMouseClickOverlay(captureTarget);
            _branding = _settings.ShowBrandingOverlay ? new BrandingOverlayCompositor() : null;

            // The take starts when frames start flowing: clock, deadline and emission together.
            int takeId;
            RecordingTimeline timeline;
            lock (_frameLock)
            {
                takeId = ++_takeId;
                _frames = new List<(CapturedFrame, TimeSpan)>(Math.Min(plan.MaxFrames, 256));
                _frameGate = new GifFrameGate(plan);
                _plan = plan;
                _finishDecided = false;
                _stopBoundary = null;
                _endReason = null;
                timeline = RecordingTimeline.StartNow();
                _timeline = timeline;
                _deadline = new Timer(OnDeadline, takeId, plan.Limit, Timeout.InfiniteTimeSpan);
            }

            _capture.BeginEmitting(timeline);
            IsRecording = true;
            CaptureFlowTrace.Mark($"gif: recording started (emitting, limit {plan.LimitSeconds:0.##}s, {plan.MaxFrames} frames)");
        }
        finally
        {
            _gate.Release();
        }
    }

    private CaptureTarget ResolveTarget(CaptureTarget? target) => target ?? CaptureTarget.Monitor(
        (_monitors.GetPrimaryMonitor()
            ?? throw new InvalidOperationException("No monitor was found to record.")).HMonitor);

    private static bool Matches(CaptureTarget a, PixelRect? aRegion, CaptureTarget b, PixelRect? bRegion) =>
        a.HMonitor == b.HMonitor && a.Hwnd == b.Hwnd && aRegion == bRegion;

    private void PrepareCore(CaptureTarget captureTarget, PixelRect? region)
    {
        _captureFps = CaptureFramesPerSecond;
        _capture = new ContinuousCaptureSession(
            captureTarget,
            region,
            _captureFps,
            includeCursor: true,
            // A GIF has no encoder deadline, so a tick waits out a short readback instead of
            // dropping a frame slot. Kept well under half a frame interval.
            sourceLockWait: TimeSpan.FromMilliseconds(Math.Min(20, 400.0 / _captureFps)));
        _capture.FrameReady += OnFrameReady;
        try
        {
            _capture.Start();
        }
        catch
        {
            _capture.Dispose();
            _capture = null;
            throw;
        }

        _preparedTarget = captureTarget;
        _preparedRegion = region;
        CaptureFlowTrace.Mark("gif: capture session started");
    }

    private void DiscardPreparedCore()
    {
        _preparedTarget = null;
        _preparedRegion = null;
        if (!IsRecording && _capture is not null)
        {
            _capture.FrameReady -= OnFrameReady;
            _capture.Dispose();
            _capture = null;
        }
    }

    private void OnFrameReady(CapturedFrame frame, TimeSpan pts)
    {
        if (IsPaused)
        {
            return;
        }

        GifFrameDecision decision;
        int takeId;
        lock (_frameLock)
        {
            if (_frames is null || _frameGate is null || _finishDecided)
            {
                return;
            }

            takeId = _takeId;
            decision = _frameGate.Offer(pts, frame.BgraPixels.LongLength);
            if (decision.Kind == GifFrameDecisionKind.Accept)
            {
                // Stop waits for this pump callback, so the overlays below finish before encoding.
                _frames.Add((frame, decision.Time));
            }
        }

        if (decision.Kind == GifFrameDecisionKind.LimitReached)
        {
            DecideLimit(takeId, decision.Reason, decision.Time);
            return;
        }

        if (decision.Kind != GifFrameDecisionKind.Accept)
        {
            return;
        }

        if (_clickMonitor is { } monitor)
        {
            MouseClickOverlayCompositor.Draw(
                frame.BgraPixels,
                frame.Width,
                frame.Height,
                decision.Time.TotalSeconds,
                monitor.GetClicks(),
                _clickOriginX,
                _clickOriginY,
                _clickStyle);
        }

        _branding?.Draw(frame.BgraPixels, frame.Width, frame.Height);
    }

    private void OnDeadline(object? state)
    {
        var takeId = (int)state!;
        GifTakePlan plan;
        lock (_frameLock)
        {
            if (takeId != _takeId || _finishDecided || _plan is null || _timeline is not { } timeline || timeline.IsPaused)
            {
                return;
            }

            plan = _plan;
            var remaining = plan.Limit - timeline.Elapsed;
            if (remaining > TimeSpan.FromMilliseconds(1))
            {
                // Fired early (timer resolution): wait out the rest.
                _deadline?.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
        }

        DecideLimit(takeId, plan.IsPreset ? GifLimitReason.Duration : GifLimitReason.Capacity, plan.Limit);
    }

    /// <summary>The first terminal decision for a take wins; a stale take never acts.</summary>
    private void DecideLimit(int takeId, GifLimitReason reason, TimeSpan boundary)
    {
        GifLimitReachedEventArgs args;
        lock (_frameLock)
        {
            if (takeId != _takeId || _finishDecided || _plan is null)
            {
                return;
            }

            _finishDecided = true;
            _stopBoundary = boundary;
            _endReason = reason;
            _deadline?.Dispose();
            _deadline = null;
            args = new GifLimitReachedEventArgs(reason, _plan.Duration, takeId);
        }

        CaptureFlowTrace.Mark($"gif: limit reached ({reason}) at {boundary.TotalSeconds:0.###}s");
        // Raised off the capture pump and the frame lock; the handler runs the normal Stop.
        _ = Task.Run(() => LimitReached?.Invoke(this, args));
    }

    private void StartMouseClickOverlay(CaptureTarget target)
    {
        if (target.IsWindow || !_settings.ShouldShowMouseClickVisuals(CaptureType.Gif))
        {
            return;
        }

        var monitor = _monitors.GetMonitors().FirstOrDefault(m => m.HMonitor == target.HMonitor)
            ?? _monitors.GetPrimaryMonitor();
        if (monitor == null)
        {
            return;
        }

        var geometry = _capture?.OutputGeometry ?? throw new InvalidOperationException("Capture geometry has not been initialized.");
        (_clickOriginX, _clickOriginY) = geometry.GetDesktopOrigin(monitor.X, monitor.Y);
        _clickStyle = _settings.MouseClickOverlayStyleFor(CaptureType.Gif);
        // Clicks share the frames' active timeline; ones made before the take starts or while
        // paused are dropped.
        _clickMonitor = new MouseClickMonitor
        {
            TransformSample = sample =>
            {
                RecordingTimeline? timeline;
                lock (_frameLock)
                {
                    timeline = _timeline;
                }

                return timeline is not null && timeline.TryNormalizeActive(sample.SourceTimestamp, out var active)
                    ? sample with { TimeSeconds = active.TotalSeconds }
                    : null;
            },
        };
        _clickMonitor.Start();
    }

    public Task<string?> StopAsync() => StopAsync(discard: false);

    public void FreezeStopBoundary()
    {
        // A later timer, UI work or slow encode can't move the end once it is fixed here.
        lock (_frameLock)
        {
            if (IsRecording && !_finishDecided && _timeline is { } timeline && _plan is { } plan)
            {
                _finishDecided = true;
                var elapsed = timeline.Elapsed;
                _stopBoundary = elapsed > plan.Limit ? plan.Limit : elapsed;
                _deadline?.Dispose();
                _deadline = null;
            }
        }
    }

    public async Task PauseAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsRecording || IsPaused)
            {
                return;
            }

            lock (_frameLock)
            {
                if (_finishDecided)
                {
                    return;
                }

                _timeline?.Pause();
                _deadline?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }

            _capture?.PauseEmitting();
            IsPaused = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ResumeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsRecording || !IsPaused)
            {
                return;
            }

            lock (_frameLock)
            {
                if (_finishDecided)
                {
                    return;
                }

                _timeline?.Resume();
                if (_plan is { } plan && _timeline is { } timeline)
                {
                    var remaining = plan.Limit - timeline.Elapsed;
                    _deadline?.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
                }
            }

            _capture?.ResumeEmitting();
            IsPaused = false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CancelAsync()
    {
        await StopAsync(discard: true).ConfigureAwait(false);
    }

    private Task<string?> StopAsync(bool discard)
    {
        if (discard)
        {
            Interlocked.Exchange(ref _discardRequested, 1);
        }

        FreezeStopBoundary();

        lock (_stopLock)
        {
            // Overlapping stops join the one in progress instead of reporting nothing early.
            if (_stopTask is { IsCompleted: false } running)
            {
                return running;
            }

            _stopTask = StopCoreAsync(discard);
            return _stopTask;
        }
    }

    private async Task<string?> StopCoreAsync(bool discard)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsRecording)
            {
                IsPaused = false;
                DiscardPreparedCore();
                if (ConsumeDiscardRequested(discard))
                {
                    lock (_frameLock)
                    {
                        _frames = null;
                    }
                }

                return null;
            }

            _capture?.Stop();
            _clickMonitor?.Dispose();
            _clickMonitor = null;
            _branding = null;
            IsPaused = false;

            List<(CapturedFrame Frame, TimeSpan Start)> frames;
            TimeSpan boundary;
            lock (_frameLock)
            {
                frames = _frames ?? [];
                boundary = _stopBoundary ?? (frames.Count > 0 ? frames[^1].Start + TimeSpan.FromSeconds(1.0 / _captureFps) : TimeSpan.Zero);
                _frames = null;
                _frameGate = null;
                _deadline?.Dispose();
                _deadline = null;
                _finishDecided = true;
                _stopBoundary = boundary;
            }

            _capture?.Dispose();
            _capture = null;
            IsRecording = false;
            RecordingStopped?.Invoke(this, EventArgs.Empty);

            if (ConsumeDiscardRequested(discard))
            {
                return null;
            }

            if (frames.Count == 0)
            {
                throw new GifRecordingException("No frames were captured.");
            }

            var path = _storage.GenerateFilePath(CaptureType.Gif);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var bytes = await EncodeGifAsync(frames, boundary).ConfigureAwait(false);
            if (ConsumeDiscardRequested(discard))
            {
                return null;
            }

            await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
            if (ConsumeDiscardRequested(discard))
            {
                DeleteOutputFileIfPresent(path);
                return null;
            }

            _analytics.RecordCapture(CaptureType.Gif);
            RecordingCompleted?.Invoke(this, path);
            return path;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool ConsumeDiscardRequested(bool discard)
    {
        var latched = Interlocked.Exchange(ref _discardRequested, 0) == 1;
        return discard || latched;
    }

    private static void DeleteOutputFileIfPresent(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of discarded output.
        }
    }

    private async Task<byte[]> EncodeGifAsync(List<(CapturedFrame Frame, TimeSpan Start)> captured, TimeSpan boundary)
    {
        var timing = GifFrameTiming.Delays(captured.Select(f => f.Start).ToList(), boundary, MinimumDelayCentiseconds);
        var first = captured[timing[0].SourceIndex].Frame;
        var maxWidth = Math.Max(16, _settings.GifMaxWidth);

        uint scaledWidth = (uint)first.Width;
        uint scaledHeight = (uint)first.Height;
        if (first.Width > maxWidth)
        {
            var scale = (double)maxWidth / first.Width;
            scaledWidth = (uint)maxWidth;
            scaledHeight = (uint)Math.Max(1, Math.Round(first.Height * scale));
        }

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.GifEncoderId, stream);

        // Infinite-loop application extension (NETSCAPE2.0).
        try
        {
            var loopProps = new BitmapPropertySet
            {
                { "/appext/application", new BitmapTypedValue(Encoding.ASCII.GetBytes("NETSCAPE2.0"), PropertyType.UInt8Array) },
                { "/appext/data", new BitmapTypedValue(new byte[] { 3, 1, 0, 0, 0 }, PropertyType.UInt8Array) },
            };
            await encoder.BitmapProperties.SetPropertiesAsync(loopProps);
        }
        catch
        {
            // Loop metadata is best-effort; a non-looping GIF is still valid.
        }

        for (int i = 0; i < timing.Count; i++)
        {
            if (i > 0)
            {
                await encoder.GoToNextFrameAsync();
            }

            var frame = captured[timing[i].SourceIndex].Frame;
            var delayHundredths = (ushort)Math.Clamp(timing[i].DelayCentiseconds, MinimumDelayCentiseconds, ushort.MaxValue);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                (uint)frame.Width,
                (uint)frame.Height,
                96.0,
                96.0,
                frame.BgraPixels);

            if (scaledWidth != (uint)frame.Width || scaledHeight != (uint)frame.Height)
            {
                encoder.BitmapTransform.ScaledWidth = scaledWidth;
                encoder.BitmapTransform.ScaledHeight = scaledHeight;
                encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            }

            var delayProps = new BitmapPropertySet
            {
                { "/grctlext/Delay", new BitmapTypedValue(delayHundredths, PropertyType.UInt16) },
            };
            await encoder.BitmapProperties.SetPropertiesAsync(delayProps);
        }

        await encoder.FlushAsync();

        stream.Seek(0);
        var size = checked((int)stream.Size);
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)size);
        var result = new byte[size];
        reader.ReadBytes(result);
        return result;
    }
}
