using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace TinyClips.Core.Capture;

/// <summary>What the HDR tracker should do after re-reading the display's SDR white scale.</summary>
internal enum HdrFormatDecision
{
    None,
    UpdateScale,
    SwitchToFp16,
    SwitchToBgra8,
}

/// <summary>
/// Keeps a recording's WGC frame pool in the right pixel format for the display it captures. On an
/// HDR display, 8-bit WGC frames come out washed out, so the pool is FP16 and every arrived frame
/// goes through <see cref="ScRgbToSdrConverter"/> before the rest of the pipeline (which stays BGRA8).
/// SDR displays keep the 8-bit pool and never create the converter. The display is re-checked about
/// once a second on the thread pool (the query takes milliseconds, too slow for the WGC thread), so
/// turning HDR on or off, changing the SDR brightness slider, or moving a window to another display
/// is followed mid-recording: the pool switches between FP16 and 8-bit on the next frame. Any FP16
/// failure falls back to 8-bit for the rest of the session: a recording must never fail because of HDR.
/// </summary>
internal sealed class HdrCapturePipeline : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>Replaces the display query, so tools and tests can force FP16 on an SDR display.</summary>
    internal static Func<CaptureTarget, float?>? ScaleQueryOverride { get; set; }

    private readonly CaptureTarget _target;
    private readonly ID3D11Device _device;
    private readonly RecordingPerformanceMonitor? _perf;
    private readonly string _owner;
    private readonly object _gate = new();
    private Timer? _timer;
    private ScRgbToSdrConverter? _converter;
    private float _scale = 1f;
    private volatile bool _desiredFp16;
    private bool _poolFp16;
    private bool _disabled;
    private bool _disposed;
    private int _polling;

    public HdrCapturePipeline(CaptureTarget target, ID3D11Device device, RecordingPerformanceMonitor? perf, string owner)
    {
        _target = target;
        _device = device;
        _perf = perf;
        _owner = owner;

        var scale = QueryScale(target);
        if (scale is not null)
        {
            TryEnableFp16(scale.Value);
        }
    }

    /// <summary>True while the pool should deliver FP16 frames.</summary>
    public bool IsFp16 => _desiredFp16;

    /// <summary>True when the tracker or a failure wants a different pool format than the pool has.</summary>
    public bool NeedsFormatChange => _desiredFp16 != _poolFp16;

    public static bool IsFp16Texture(Format format) => format == Format.R16G16B16A16_Float;

    internal static float? QueryScale(CaptureTarget target)
    {
        try
        {
            return ScaleQueryOverride is { } query ? query(target) : HdrCaptureFormat.SdrWhiteScaleFor(target);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Pure decision used by the tracker; see the class remarks for the policy.</summary>
    internal static HdrFormatDecision Decide(bool poolIsFp16, float currentScale, float? queried, out float newScale)
    {
        newScale = currentScale;
        if (queried is null)
        {
            // The display left HDR (or the window moved to an SDR display): back to the 8-bit
            // pool. FP16 frames still in flight before the recreate are converted with white = 1.0.
            if (!poolIsFp16)
            {
                return HdrFormatDecision.None;
            }

            newScale = 1f;
            return HdrFormatDecision.SwitchToBgra8;
        }

        newScale = queried.Value;
        if (!poolIsFp16)
        {
            return HdrFormatDecision.SwitchToFp16;
        }

        return queried.Value == currentScale ? HdrFormatDecision.None : HdrFormatDecision.UpdateScale;
    }

    /// <summary>Creates the frame pool in the current format, falling back to 8-bit if FP16 is refused.</summary>
    public Direct3D11CaptureFramePool CreatePool(IDirect3DDevice device, SizeInt32 size)
    {
        if (_desiredFp16)
        {
            try
            {
                var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.R16G16B16A16Float, 2, size);
                _poolFp16 = true;
                ReportFormat();
                return pool;
            }
            catch (Exception ex) when (ex is ArgumentException or COMException)
            {
                Disable("FP16 frame pool unavailable", ex);
            }
        }

        _poolFp16 = false;
        ReportFormat();
        return Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
    }

    /// <summary>
    /// Recreates the pool in the wanted format (applying any pending format change). Must run on
    /// the WGC frame-pool thread, as <see cref="Direct3D11CaptureFramePool.Recreate"/> requires.
    /// </summary>
    public void Recreate(Direct3D11CaptureFramePool pool, IDirect3DDevice device, SizeInt32 size)
    {
        var wantFp16 = _desiredFp16;
        if (wantFp16)
        {
            try
            {
                pool.Recreate(device, DirectXPixelFormat.R16G16B16A16Float, 2, size);
                SetPoolFormat(true);
                return;
            }
            catch (Exception ex) when (ex is ArgumentException or COMException)
            {
                Disable("FP16 frame pool recreate failed", ex);
            }
        }

        pool.Recreate(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
        SetPoolFormat(false);
    }

    /// <summary>
    /// Converts one FP16 frame into <paramref name="target"/>. Returns false (and switches the
    /// session to 8-bit) on failure; the caller drops that frame.
    /// </summary>
    public bool TryConvert(ID3D11DeviceContext context, ID3D11Texture2D source, ID3D11Texture2D target)
    {
        var converter = Volatile.Read(ref _converter);
        if (converter is null)
        {
            Disable("FP16 frame arrived without a converter", null);
            return false;
        }

        var started = Stopwatch.GetTimestamp();
        try
        {
            converter.Convert(context, source, target);
            _perf?.Record(RecordingStage.HdrConvert, Stopwatch.GetTimestamp() - started);
            return true;
        }
        catch (Exception ex)
        {
            _perf?.HdrConversionFailed();
            Disable("FP16 → SDR conversion failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Allocates the BGRA8 target an FP16 frame is converted into. Returns null (and switches the
    /// session to 8-bit) on failure; the caller drops that frame.
    /// </summary>
    public ID3D11Texture2D? TryCreateTarget(ID3D11Device device, uint width, uint height)
    {
        try
        {
            return ScRgbToSdrConverter.CreateTarget(device, width, height);
        }
        catch (Exception ex)
        {
            _perf?.HdrConversionFailed();
            Disable("HDR conversion target unavailable", ex);
            return null;
        }
    }

    /// <summary>Starts the background re-check of the display's HDR state.</summary>
    public void StartTracking()
    {
        lock (_gate)
        {
            if (_disposed || _timer is not null)
            {
                return;
            }

            _timer = new Timer(_ => Poll(), null, PollInterval, PollInterval);
        }
    }

    /// <summary>Re-checks the display soon (e.g. after the captured window was resized or moved).</summary>
    public void RequestRefresh() => ThreadPool.UnsafeQueueUserWorkItem(_ => Poll(), null);

    internal void Poll()
    {
        if (Interlocked.Exchange(ref _polling, 1) != 0)
        {
            return;
        }

        try
        {
            if (_disabled || _disposed)
            {
                return;
            }

            var queried = QueryScale(_target);
            float current;
            lock (_gate) { current = _scale; }
            var decision = Decide(_desiredFp16, current, queried, out var newScale);
            switch (decision)
            {
                case HdrFormatDecision.UpdateScale:
                    lock (_gate)
                    {
                        _scale = newScale;
                        if (_converter is not null) { _converter.SdrWhiteScale = newScale; }
                    }
                    ReportFormat();
                    WebcamDiagnostics.Log($"{_owner}: HDR SDR white scale is now {newScale:F3}.");
                    break;
                case HdrFormatDecision.SwitchToFp16:
                    if (TryEnableFp16(newScale))
                    {
                        WebcamDiagnostics.Log($"{_owner}: display is now HDR (SDR white scale {newScale:F3}); switching capture to FP16.");
                    }
                    break;
                case HdrFormatDecision.SwitchToBgra8:
                    lock (_gate)
                    {
                        // The converter is kept so returning to HDR needs no shader setup.
                        _scale = newScale;
                        if (_converter is not null) { _converter.SdrWhiteScale = newScale; }
                        _desiredFp16 = false;
                    }
                    WebcamDiagnostics.Log($"{_owner}: display is no longer HDR; switching capture to 8-bit.");
                    break;
            }
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"{_owner}: HDR display check failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    /// <summary>
    /// Readies the converter and asks for an FP16 pool in one step under the lock, so a failure
    /// that disables HDR on another thread cannot be undone by a late switch back to FP16.
    /// </summary>
    private bool TryEnableFp16(float scale)
    {
        lock (_gate)
        {
            if (_disabled || _disposed)
            {
                return false;
            }

            try
            {
                _converter ??= new ScRgbToSdrConverter(_device);
                _converter.SdrWhiteScale = scale;
                _scale = scale;
                _desiredFp16 = true;
                return true;
            }
            catch (Exception ex)
            {
                DisableLocked("HDR converter unavailable", ex);
                return false;
            }
        }
    }

    private void SetPoolFormat(bool fp16)
    {
        if (_poolFp16 != fp16)
        {
            _poolFp16 = fp16;
            _perf?.HdrFormatChanged();
        }

        ReportFormat();
    }

    private void ReportFormat()
    {
        if (_perf is null)
        {
            return;
        }

        _perf.CaptureFormat = _poolFp16 ? "fp16" : "bgra8";
        if (_poolFp16)
        {
            lock (_gate) { _perf.HdrSdrWhiteScale = _scale; }
        }
    }

    private void Disable(string reason, Exception? ex)
    {
        lock (_gate)
        {
            DisableLocked(reason, ex);
        }
    }

    private void DisableLocked(string reason, Exception? ex)
    {
        _desiredFp16 = false;
        if (_disabled)
        {
            return;
        }

        _disabled = true;
        var detail = ex is null ? string.Empty : $": {ex.GetType().Name}: {ex.Message}";
        WebcamDiagnostics.Log($"{_owner}: {reason}{detail}. Recording continues in 8-bit; HDR displays may look washed out.");
    }

    public void Dispose()
    {
        Timer? timer;
        lock (_gate)
        {
            _disposed = true;
            timer = _timer;
            _timer = null;
        }

        if (timer is not null)
        {
            using var done = new ManualResetEvent(false);
            if (timer.Dispose(done))
            {
                done.WaitOne(TimeSpan.FromSeconds(2));
            }
        }

        lock (_gate)
        {
            _converter?.Dispose();
            _converter = null;
        }
    }
}
