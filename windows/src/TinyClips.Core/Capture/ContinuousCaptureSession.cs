using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace TinyClips.Core.Capture;

/// <summary>
/// A continuous Windows.Graphics.Capture session that pumps BGRA8 frames to a callback
/// at a steady target frame rate. WGC only raises FrameArrived when the screen content
/// changes, so a separate timer "pump" re-emits the most recently captured frame at the
/// target cadence — this keeps the encoded video at a true constant frame rate (no
/// stretched/squished playback on a static desktop) and lets a per-frame webcam overlay
/// stay smooth even when the screen itself is idle. Frames are delivered tightly packed
/// and cropped to the optional region; presentation timestamps are relative to the first
/// emitted frame. Capture starts on <see cref="Start"/>, but no frames are emitted until
/// <see cref="BeginEmitting"/> is called, so callers can warm up the encoder (and webcam)
/// first and keep capture/encoder warm-up out of the recorded timeline. Used by the video
/// and GIF recorders.
/// </summary>
internal sealed class ContinuousCaptureSession : IDisposable
{
    private readonly CaptureTarget _target;
    private readonly PixelRect? _region;
    private readonly bool _includeCursor;
    private readonly TimeSpan _frameInterval;
    private readonly object _sync = new();
    private readonly CpuFrameProcessingGate _processingGate = new();
    private readonly CpuCaptureBuffers _buffers = new();
    private readonly Action<CapturedFrame, TimeSpan>? _processBorrowedFrame;

    private ID3D11Device? _d3dDevice;
    private IDirect3DDevice? _device;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private ID3D11Texture2D? _stagingTexture;
    private ID3D11Texture2D? _sdrTexture;
    private HdrCapturePipeline? _hdr;
    private ID3D11DeviceContext? _context;

    private RecordingTimeline? _timeline;
    private Timer? _pump;
    private TimeSpan _lastEmittedPts = TimeSpan.MinValue;
    private bool _loggedFirstEmit;
    private int _fullWidth;
    private int _fullHeight;
    private volatile bool _running;
    private volatile bool _emittingPaused;
    private PixelRect _cropBounds;
    private CaptureOutputGeometry? _geometry;
    private WindowCaptureFrame? _windowFrame;
    internal WindowCaptureFrame? WindowFrame => Volatile.Read(ref _windowFrame);
    private long _sourceVersion;
    private int _readbackFailuresLogged;
    private int _processingFailuresLogged;

    /// <summary>Raised at the target frame rate: an owned BGRA8 snapshot + relative PTS, safe to retain.</summary>
    public event Action<CapturedFrame, TimeSpan>? FrameReady;

    /// <summary>
    /// Raised whenever WGC delivers a new frame (i.e. only when the screen content changes),
    /// independent of <see cref="BeginEmitting"/>. Consumers that only care about change —
    /// such as the scrolling capture — subscribe here and never start the steady-rate pump.
    /// Raised on the WGC frame-pool thread; handlers must return quickly.
    /// Snapshots may be retained but pixels must be treated as read-only (also the cached source).
    /// </summary>
    public event Action<CapturedFrame>? FrameArrived;

    /// <summary>Output width in pixels (region width, or full monitor width), rounded down to even.</summary>
    /// <summary>True when the pointer was asked to be left out and the capture session left it out of its frames.</summary>
    public bool CursorExcluded { get; private set; }

    public int OutputWidth { get; private set; }

    /// <summary>Output height in pixels (region height, or full monitor height), rounded down to even.</summary>
    public int OutputHeight { get; private set; }

    public CaptureOutputGeometry OutputGeometry =>
        _geometry ?? throw new InvalidOperationException("Capture geometry has not been initialized.");

    /// <summary>Presentation timestamp of the most recently emitted frame (MinValue if none).</summary>
    public TimeSpan LastEmittedPts => _lastEmittedPts;

    /// <summary>Frames handed to <see cref="FrameReady"/> since <see cref="BeginEmitting"/>.</summary>
    public long EmittedFrameCount => Interlocked.Read(ref _emittedFrameCount);

    private long _emittedFrameCount;

    /// <param name="processBorrowedFrame">
    /// Optional synchronous video consumer. Pixels are valid only until this callback returns;
    /// it must copy into encoder-owned memory before queueing or handing off a sample.
    /// Ordinary event subscribers always receive independently owned snapshots instead.
    /// </param>
    public ContinuousCaptureSession(CaptureTarget target, PixelRect? region, int targetFps, bool includeCursor, RecordingPerformanceMonitor? perf = null, Action<CapturedFrame, TimeSpan>? processBorrowedFrame = null, TimeSpan sourceLockWait = default)
    {
        _target = target;
        _region = region;
        _includeCursor = includeCursor;
        _perf = perf;
        _processBorrowedFrame = processBorrowedFrame;
        _sourceLockWait = sourceLockWait;
        var fps = Math.Clamp(targetFps, 1, 120);
        _frameInterval = TimeSpan.FromSeconds(1.0 / fps);
    }

    /// <summary>
    /// How long a pump tick may wait for a readback that holds the latest frame. Zero (video)
    /// skips the tick instead, keeping encoder pacing tight.
    /// </summary>
    private readonly TimeSpan _sourceLockWait;

    private readonly RecordingPerformanceMonitor? _perf;

    public void Start()
    {
        if (!GraphicsCaptureSession.IsSupported())
        {
            throw new NotSupportedException("Windows.Graphics.Capture is not supported on this device.");
        }

        var (d3dDevice, device) = WgcInterop.GetSharedDevice();
        _d3dDevice = d3dDevice;
        _device = device;
        _context = _d3dDevice.ImmediateContext;
        if (_perf is not null) { _perf.D3DDriver = WgcInterop.GetDeviceDriver(d3dDevice); }

        var item = _target.CreateItem()
            ?? throw new InvalidOperationException("Failed to create a GraphicsCaptureItem for the target.");

        var size = item.Size;
        _fullWidth = size.Width;
        _fullHeight = size.Height;

        var geometry = CaptureOutputGeometry.Calculate(size.Width, size.Height, _target.IsWindow ? null : _region);
        _geometry = geometry;
        _cropBounds = geometry.Encoded;
        OutputWidth = _cropBounds.Width;
        OutputHeight = _cropBounds.Height;
        if (_perf is not null) { _perf.Geometry = geometry; }

        _hdr = new HdrCapturePipeline(_target, d3dDevice, _perf, "CPU capture");
        _framePool = _hdr.CreatePool(_device, size);

        _session = _framePool.CreateCaptureSession(item);
        CursorExcluded = WgcInterop.TryConfigureSession(_session, _includeCursor);

        _running = true;
        _processingGate.Start();
        _framePool.FrameArrived += OnFrameArrived;
        _session.StartCapture();
        _hdr.StartTracking();
    }

    /// <summary>
    /// Begins emitting frames at the target cadence. The screen is captured (and the latest
    /// frame cached) from <see cref="Start"/>, but no frames are emitted — and the presentation
    /// clock does not start — until this is called. Callers invoke it only once the rest of the
    /// pipeline (encoder, webcam overlay) is ready to consume frames, so the recorded timeline
    /// starts cleanly at the real "recording started" moment instead of baking in capture /
    /// encoder / camera warm-up as dead pre-roll at the front of the clip.
    /// </summary>
    public void BeginEmitting(RecordingTimeline? timeline = null)
    {
        lock (_sync)
        {
            if (!_running || _pump is not null)
            {
                return;
            }

            _timeline = timeline ?? RecordingTimeline.StartNow();
            _loggedFirstEmit = false;
            _emittingPaused = false;
            _lastEmittedPts = TimeSpan.MinValue;
            Interlocked.Exchange(ref _emittedFrameCount, 0);

            // Steady-rate pump: re-emits the latest captured frame even when WGC is idle.
            _pump = new Timer(OnPump, null, TimeSpan.Zero, _frameInterval);
        }
    }

    /// <summary>
    /// Stops emitting frames. WGC keeps capturing into the cached latest frame so that, on
    /// resume, the pump can emit the current screen immediately instead of waiting for the next
    /// content change (which on a static desktop might never come).
    /// </summary>
    public void PauseEmitting()
    {
        _emittingPaused = true;
    }

    public void ResumeEmitting()
    {
        _emittingPaused = false;
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool pool, object? args)
    {
        if (!_running)
        {
            return;
        }

        var started = Stopwatch.GetTimestamp();
        try
        {
            using var frame = pool.TryGetNextFrame();
            if (frame is null)
            {
                return;
            }

            var arrived = FrameArrived;
            var contentSize = frame.ContentSize;
            CapturedFrame? captured = null;
            lock (_sync)
            {
                if (!_running || _context is null || _d3dDevice is null)
                {
                    return;
                }

                var hdr = _hdr;
                using var frameTexture = WgcInterop.GetTextureFromFrame(frame);
                var desc = frameTexture.Description;

                if (_stagingTexture is null ||
                    _stagingTexture.Description.Width != desc.Width ||
                    _stagingTexture.Description.Height != desc.Height)
                {
                    _stagingTexture?.Dispose();
                    _stagingTexture = null;
                    // Always BGRA8: HDR frames are converted to SDR on the GPU before the copy, so
                    // readback and every consumer keep 4 bytes per pixel.
                    _stagingTexture = _d3dDevice.CreateTexture2D(new Texture2DDescription
                    {
                        Width = desc.Width,
                        Height = desc.Height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Staging,
                        BindFlags = BindFlags.None,
                        CPUAccessFlags = CpuAccessFlags.Read,
                        MiscFlags = ResourceOptionFlags.None,
                    });
                }

                var frameReady = true;
                if (HdrCapturePipeline.IsFp16Texture(desc.Format))
                {
                    if (_sdrTexture is null ||
                        _sdrTexture.Description.Width != desc.Width ||
                        _sdrTexture.Description.Height != desc.Height)
                    {
                        _sdrTexture?.Dispose();
                        _sdrTexture = null;
                        _sdrTexture = hdr!.TryCreateTarget(_d3dDevice, desc.Width, desc.Height);
                    }

                    // A failure drops this frame and switches the pool to 8-bit.
                    frameReady = _sdrTexture is not null && hdr!.TryConvert(_context, frameTexture, _sdrTexture);
                    if (frameReady)
                    {
                        _context.CopyResource(_stagingTexture, _sdrTexture);
                    }
                }
                else
                {
                    _context.CopyResource(_stagingTexture, frameTexture);
                }

                if (frameReady)
                {
                    captured = ReadStaging(
                        (int)desc.Width, (int)desc.Height,
                        contentSize.Width, contentSize.Height,
                        arrived is not null);
                    Interlocked.Increment(ref _sourceVersion);
                }

                var resized = _processBorrowedFrame is not null &&
                    contentSize.Width > 0 && contentSize.Height > 0 &&
                    (contentSize.Width != _fullWidth || contentSize.Height != _fullHeight);
                if (resized)
                {
                    // The first resized frame still uses the old pool-sized surface. Recreate for
                    // subsequent full-resolution frames, while the encoder dimensions stay fixed.
                    _fullWidth = contentSize.Width;
                    _fullHeight = contentSize.Height;
                    hdr?.RequestRefresh();
                }

                if (hdr is not null && (resized || hdr.NeedsFormatChange))
                {
                    hdr.Recreate(pool, _device!, new Windows.Graphics.SizeInt32 { Width = _fullWidth, Height = _fullHeight });
                }
            }

            if (captured is not null)
            {
                arrived?.Invoke(captured);
            }
        }
        catch (Exception ex)
        {
            _perf?.ReadbackFailed();
            if (Interlocked.Increment(ref _readbackFailuresLogged) <= 3)
            {
                WebcamDiagnostics.Log($"CPU capture frame failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
        finally
        {
            _perf?.Record(RecordingStage.CaptureReadback, Stopwatch.GetTimestamp() - started);
        }
    }

    private void OnPump(object? state)
    {
        // Timer callbacks may overlap when compositing or WriteSample exceeds the interval.
        // Only one callback may own the reusable overlay buffer; Stop waits for its return.
        try
        {
            _processingGate.TryProcess(PumpFrame, _emittingPaused ? null : _perf);
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref _processingFailuresLogged) <= 3)
            {
                WebcamDiagnostics.Log($"CPU frame processing failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void PumpFrame()
    {
        // This method runs exclusively under the processing gate, so the emission count cannot
        // advance on another pump while attributing a failed production versus consumer handoff.
        var emittedBefore = EmittedFrameCount;
        try
        {
            EmitFrame();
        }
        catch
        {
            if (EmittedFrameCount == emittedBefore) { _perf?.ProductionFailed(); }
            else { _perf?.FrameNotSubmitted(); }
            throw;
        }
    }

    private void EmitFrame()
    {
        if (!_running || _emittingPaused)
        {
            return;
        }

        CapturedFrame? borrowed;
        CapturedFrame? snapshot;
        var ready = FrameReady;
        TimeSpan pts;
        long sourceVersion;

        if (!Monitor.TryEnter(_sync, _sourceLockWait))
        {
            _perf?.CpuSkippedTick();
            return;
        }

        var produce = Stopwatch.GetTimestamp();
        try
        {
            if (!_running || _emittingPaused)
            {
                return;
            }

            borrowed = _processBorrowedFrame is not null ? _buffers.CopyLatest(borrow: true) : null;
            snapshot = ready is not null ? _buffers.CopyLatest(borrow: false) : null;
            if (borrowed is null && snapshot is null)
            {
                // No screen frame captured yet; nothing to emit.
                _perf?.NoSourceFrameTick();
                return;
            }

            sourceVersion = Interlocked.Read(ref _sourceVersion);

            // Screen frames use the same QPC origin as webcam and audio.
            pts = _timeline?.Elapsed ?? TimeSpan.Zero;
            if (pts < TimeSpan.Zero)
            {
                pts = TimeSpan.Zero;
            }
            if (_lastEmittedPts != TimeSpan.MinValue && pts <= _lastEmittedPts)
            {
                pts = _lastEmittedPts + TimeSpan.FromTicks(1);
            }

            _lastEmittedPts = pts;
        }
        finally
        {
            Monitor.Exit(_sync);
        }

        _perf?.Record(RecordingStage.FrameProduce, Stopwatch.GetTimestamp() - produce);

        if (!_loggedFirstEmit)
        {
            _loggedFirstEmit = true;
            WebcamDiagnostics.Log($"First screen frame emitted: ptsMs={pts.TotalMilliseconds:F1}.");
        }

        Interlocked.Increment(ref _emittedFrameCount);
        _perf?.FrameEmitted(sourceVersion, pts);

        // Raise outside the lock so heavy per-frame compositing doesn't stall WGC delivery.
        if (borrowed is not null)
        {
            _processBorrowedFrame!(borrowed, pts);
        }

        if (snapshot is not null)
        {
            ready!(snapshot, pts);
        }
    }

    private unsafe CapturedFrame ReadStaging(int frameWidth, int frameHeight, int contentWidth, int contentHeight, bool publishSnapshot)
    {
        int x = _cropBounds.X, y = _cropBounds.Y;
        int width = OutputWidth, height = OutputHeight;

        if (_processBorrowedFrame is null)
        {
            width = Math.Clamp(width, 1, frameWidth - x);
            height = Math.Clamp(height, 1, frameHeight - y);
        }

        var mapped = _context!.Map(_stagingTexture!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var captured = _buffers.GetReadbackFrame(width, height, publishSnapshot);
            var pixels = captured.BgraPixels;
            var src = (byte*)mapped.DataPointer;
            int srcPitch = (int)mapped.RowPitch;
            int rowBytes = width * 4;

            if (_processBorrowedFrame is not null)
            {
                CpuVideoFrameReadback.CopyTo(
                    new ReadOnlySpan<byte>(src, checked(srcPitch * frameHeight)),
                    srcPitch, frameWidth, frameHeight, contentWidth, contentHeight, captured,
                    !_target.IsWindow && _region is not null ? _cropBounds : null,
                    letterbox: _target.IsWindow);
                if (_target.IsWindow)
                {
                    Volatile.Write(ref _windowFrame, WindowCaptureFrame.Create(
                        contentWidth, contentHeight, frameWidth, frameHeight, width, height,
                        letterbox: true, roundToPixels: true));
                }

                return captured;
            }

            fixed (byte* dst = pixels)
            {
                if (x == 0 && srcPitch == rowBytes)
                {
                    Buffer.MemoryCopy(src + ((long)y * srcPitch), dst, pixels.Length, (long)height * rowBytes);
                }
                else
                {
                    for (int row = 0; row < height; row++)
                    {
                        Buffer.MemoryCopy(
                            src + ((long)(y + row) * srcPitch) + (x * 4),
                            dst + ((long)row * rowBytes),
                            rowBytes,
                            rowBytes);
                    }
                }
            }

            return captured;
        }
        finally
        {
            _context!.Unmap(_stagingTexture!, 0);
        }
    }

    public void Stop()
    {
        _running = false;
        _pump?.Dispose();
        _pump = null;
        _processingGate.Stop();
        _timeline = null;
        lock (_sync)
        {
            if (_framePool is not null)
            {
                _framePool.FrameArrived -= OnFrameArrived;
            }

            _session?.Dispose();
            _session = null;
        }
    }

    public void Dispose()
    {
        Stop();
        lock (_sync)
        {
            _framePool?.Dispose();
            _framePool = null;
            _stagingTexture?.Dispose();
            _stagingTexture = null;
            _sdrTexture?.Dispose();
            _sdrTexture = null;
            _hdr?.Dispose();
            _hdr = null;
            // The device pair is process-shared (WgcInterop.GetSharedDevice); only drop our references.
            _device = null;
            _d3dDevice = null;
            _context = null;
            _buffers.Clear();
        }
    }
}
