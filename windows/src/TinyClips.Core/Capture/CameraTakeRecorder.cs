using System.Diagnostics;
using TinyClips.Core.Models;
using Windows.Graphics.Imaging;

namespace TinyClips.Core.Capture;

/// <summary>What a camera-only take records.</summary>
public sealed record CameraTakeOptions
{
    /// <summary>The camera to record, or null for the system default.</summary>
    public string? CameraId { get; init; }

    public bool RecordMicrophone { get; init; } = true;

    /// <summary>The microphone to record, or null for the system default.</summary>
    public string? MicrophoneId { get; init; }

    public bool LimitMicrophone { get; init; }

    public TimeSpan AudioOffset { get; init; }

    public int TargetFps { get; init; } = 30;

    /// <summary>Checked before a device is opened; throws to refuse.</summary>
    public Action? ValidateDeviceAccess { get; init; }
}

/// <summary>
/// Records the camera and, if asked, the microphone into one MP4: a plain video, with no screen and
/// no Studio project around it. Video and audio share one clock, so a pause leaves no gap in either.
/// </summary>
public sealed class CameraTakeRecorder : IAsyncDisposable
{
    private const int AudioChunkFrames = AudioCaptureService.SampleRate / 50;
    private const int AudioPollMilliseconds = 4;
    private const int AudioStarvedMilliseconds = 2000;
    private const int MaxAudioDrainFrames = AudioCaptureService.SampleRate / 2;
    private const uint AudioBitrate = 192_000;
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(5);

    private readonly string _path;
    private readonly CameraTakeOptions _options;
    private readonly IWebcamCaptureService _webcam;
    private readonly bool _ownsWebcam;
    private readonly int _targetFps;
    private readonly TimeSpan _frameDuration;
    private readonly TimeSpan _minFrameSpacing;
    private readonly object _videoGate = new();
    private readonly object _stateGate = new();

    private RecordingTimeline? _timeline;
    private AudioCaptureService? _audio;
    private MfSinkWriterEncoder? _encoder;
    private Thread? _audioThread;
    private Task<string?>? _stopTask;
    private int _encodedWidth;
    private int _encodedHeight;
    private TimeSpan _lastPts;
    private long _framesWritten;
    private long _audioFramesWritten;
    private bool _webcamSubscribed;
    private bool _frameHandlerAttached;
    private volatile bool _audioStop;
    private volatile bool _paused;
    private volatile bool _discardRequested;
    private bool _started;
    private bool _disposed;
    private bool _videoFailed;
    private int _failureReported;

    public CameraTakeRecorder(string outputPath, CameraTakeOptions options, IWebcamCaptureService? webcam = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(options);
        _path = outputPath;
        _options = options;
        _ownsWebcam = webcam is null;
        _webcam = webcam ?? new WebcamCaptureService();
        _targetFps = Math.Clamp(options.TargetFps, 1, 60);
        _frameDuration = TimeSpan.FromSeconds(1.0 / _targetFps);
        _minFrameSpacing = TimeSpan.FromTicks(_frameDuration.Ticks * 3 / 4);
    }

    /// <summary>Raised once when the camera or the file stops working while recording.</summary>
    public event EventHandler<string>? CaptureFailed;

    public string OutputPath => _path;

    public bool IsRecording { get; private set; }

    public bool IsPaused => _paused;

    public bool HasAudio => _audio is not null;

    public IWebcamFrameSource PreviewFrames => _webcam;

    public bool CanMuteMicrophone => _audio?.CanMuteMicrophone == true;

    public long FramesWritten => Interlocked.Read(ref _framesWritten);

    /// <summary>How long has been recorded, not counting time paused.</summary>
    public TimeSpan Elapsed => _timeline?.Elapsed ?? TimeSpan.Zero;

    /// <summary>True once <see cref="PrepareAsync"/> has opened the devices; the camera feeds
    /// <see cref="PreviewFrames"/> from then on, but nothing is written until <see cref="Start"/>.</summary>
    public bool IsPrepared { get; private set; }

    /// <summary>
    /// Opens the camera, the microphone and the file without recording anything yet, so a countdown
    /// can run over the live preview. Throws <see cref="InvalidOperationException"/> with a sentence
    /// for the user when a device cannot be used, and leaves nothing running or on disk.
    /// </summary>
    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                throw new InvalidOperationException("The camera recording was already started.");
            }

            _started = true;
        }

        try
        {
            _options.ValidateDeviceAccess?.Invoke();
            if (_options.RecordMicrophone)
            {
                StartAudio();
            }

            _webcam.SetPreferredDirect3DDevice(null);
            _webcam.SetPreserveSourceAspect(true);
            _webcam.CaptureFailed += OnWebcamFailed;
            _webcamSubscribed = true;
            _options.ValidateDeviceAccess?.Invoke();
            await StartWebcamAsync(cancellationToken).ConfigureAwait(false);

            var first = await WaitForFirstFrameAsync(cancellationToken).ConfigureAwait(false);
            _audio?.EnsureRequestedSourcesRunning();
            _encodedWidth = first.Width - (first.Width % 2);
            _encodedHeight = first.Height - (first.Height % 2);
            _encoder = CreateEncoder(_encodedWidth, _encodedHeight, _audio is not null);
            cancellationToken.ThrowIfCancellationRequested();
            _audio?.EnsureRequestedSourcesRunning();
            IsPrepared = true;
            WebcamDiagnostics.Log($"Camera take ready: {_encodedWidth}x{_encodedHeight} @ {_targetFps} fps, audio={_audio is not null}, encoder={_encoder.Description}.");
        }
        catch
        {
            await TearDownAsync(deleteFile: true).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Starts writing the prepared camera and microphone to the file. Everything before this call,
    /// such as a countdown, is not part of the take.
    /// </summary>
    public void Start()
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsPrepared || IsRecording || _stopTask is not null)
            {
                throw new InvalidOperationException("The camera recording isn't ready to start.");
            }

            _audio?.EnsureRequestedSourcesRunning();

            // One origin for the camera, the microphone and the file.
            _timeline = RecordingTimeline.StartNow();
            _audio?.BeginTimeline(_timeline);
            _webcam.FrameArrived += OnFrameArrived;
            _frameHandlerAttached = true;
            if (_audio is not null)
            {
                _audioThread = new Thread(AudioLoop)
                {
                    IsBackground = true,
                    Name = "TinyClips.CameraTakeAudio",
                    Priority = ThreadPriority.AboveNormal,
                };
                _audioThread.Start();
            }

            IsRecording = true;
        }

        WebcamDiagnostics.Log("Camera take started.");
    }

    public void Pause()
    {
        if (!IsRecording || _paused)
        {
            return;
        }

        _timeline?.Pause();
        _audio?.Pause();
        _paused = true;
    }

    public void Resume()
    {
        if (!IsRecording || !_paused)
        {
            return;
        }

        _timeline?.Resume();
        _audio?.Resume();
        _paused = false;
    }

    public void SetMicrophoneMuted(bool muted) => _audio?.SetMicrophoneMuted(muted);

    /// <summary>
    /// Stops recording and finalizes the file. Returns its path, or null when nothing was kept: the
    /// take was discarded, or no frame ever reached the file. Calling it again returns the first
    /// call's result. Never throws.
    /// </summary>
    public Task<string?> StopAsync(bool discard = false)
    {
        if (discard)
        {
            _discardRequested = true;
        }

        lock (_stateGate)
        {
            _stopTask ??= StopCoreAsync();
            return _stopTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Task<string?>? stopping;
        lock (_stateGate)
        {
            stopping = _stopTask;
        }

        if (stopping is not null)
        {
            await stopping.ConfigureAwait(false);
        }
        else if (IsRecording)
        {
            await StopAsync(discard: true).ConfigureAwait(false);
        }
        else
        {
            await TearDownAsync(deleteFile: _started && _framesWritten == 0).ConfigureAwait(false);
        }

        if (_ownsWebcam)
        {
            try
            {
                await _webcam.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                WebcamDiagnostics.Log($"Camera take webcam dispose failed ({ex.GetType().Name}: {ex.Message}).");
            }
        }
    }

    private async Task<string?> StopCoreAsync()
    {
        IsRecording = false;
        _paused = false;

        // The microphone first, so the file's audio ends where the last video frame does.
        try
        {
            _audio?.Stop();
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Camera take microphone stop failed ({ex.GetType().Name}: {ex.Message}).");
        }

        _audioStop = true;
        var audioThread = _audioThread;
        if (audioThread is not null)
        {
            await Task.Run(() => audioThread.Join(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        }

        await TearDownAsync(deleteFile: false).ConfigureAwait(false);

        var keep = !_discardRequested && Interlocked.Read(ref _framesWritten) > 0;
        if (!keep)
        {
            DeleteFile();
            return null;
        }

        WebcamDiagnostics.Log($"Camera take finished: frames={_framesWritten}, audioFrames={_audioFramesWritten}.");
        return _path;
    }

    // Stops the camera, finalizes and closes the file, releases the microphone. Safe to run twice
    // and from a failed start.
    private async Task TearDownAsync(bool deleteFile)
    {
        if (_frameHandlerAttached)
        {
            _webcam.FrameArrived -= OnFrameArrived;
            _frameHandlerAttached = false;
        }

        if (_webcamSubscribed)
        {
            _webcam.CaptureFailed -= OnWebcamFailed;
            _webcamSubscribed = false;
        }

        try
        {
            if (_webcam.IsRunning)
            {
                await _webcam.StopAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Camera take webcam stop failed ({ex.GetType().Name}: {ex.Message}).");
        }

        _audioStop = true;
        if (_audioThread is { } thread && thread != Thread.CurrentThread)
        {
            await Task.Run(() => thread.Join(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        }

        await Task.Run(FinishEncoder).ConfigureAwait(false);

        try
        {
            _audio?.Dispose();
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Camera take audio dispose failed ({ex.GetType().Name}: {ex.Message}).");
        }

        if (deleteFile)
        {
            DeleteFile();
        }
    }

    private void FinishEncoder()
    {
        MfSinkWriterEncoder? encoder;
        lock (_videoGate)
        {
            encoder = _encoder;
            _encoder = null;
        }

        if (encoder is null)
        {
            return;
        }

        try
        {
            encoder.Finish();
        }
        catch (Exception ex)
        {
            _videoFailed = true;
            WebcamDiagnostics.Log($"Camera take could not be finalized (0x{(uint)ex.HResult:X8} {ex.GetType().Name}: {ex.Message}).");
        }

        try
        {
            encoder.Dispose();
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Camera take encoder teardown failed (0x{(uint)ex.HResult:X8} {ex.GetType().Name}: {ex.Message}).");
        }
    }

    private void DeleteFile()
    {
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WebcamDiagnostics.Log($"Camera take file could not be deleted ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    private void StartAudio()
    {
        var audio = new AudioCaptureService(
            captureSystem: false,
            captureMic: true,
            _options.MicrophoneId,
            _options.LimitMicrophone,
            _options.AudioOffset,
            _options.ValidateDeviceAccess);
        bool started;
        try
        {
            started = audio.TryStart(requireAllSources: true);
        }
        catch
        {
            audio.Dispose();
            throw;
        }

        if (!started)
        {
            audio.Dispose();
            throw new InvalidOperationException("The microphone couldn't start. Choose another microphone or turn the microphone off, then try again.");
        }

        _audio = audio;
    }

    private async Task StartWebcamAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _webcam.StartAsync(_options.CameraId, new BitmapSize { Width = 1920, Height = 1080 }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Camera take: webcam start threw 0x{(uint)ex.HResult:X8} {ex.GetType().Name}: {ex.Message}");
            throw new InvalidOperationException(DescribeCameraFailure(ex), ex);
        }
    }

    internal static string DescribeCameraFailure(Exception ex) =>
        ex is UnauthorizedAccessException || (uint)ex.HResult == 0x80070005
            ? "Camera access is blocked. Turn it on in Settings > Privacy & security > Camera, then try again."
            : $"The camera couldn't start ({ex.Message}). Check that it is connected and not in use by another app.";

    private async Task<WebcamFrame> WaitForFirstFrameAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < FirstFrameTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_webcam.TryGetLatestFrame(out var frame) && frame is { IsGpuFrame: false, Width: >= 2, Height: >= 2 })
            {
                return frame;
            }

            await Task.Delay(40, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("The camera didn't send any video. Check that it is connected and not in use by another app, then try again.");
    }

    private void OnWebcamFailed(object? sender, WebcamCaptureFailedEventArgs args)
    {
        WebcamDiagnostics.Log($"Camera take: webcam failed mid-recording (code={args.Code}, '{args.Message}').");
        ReportFailure(string.IsNullOrWhiteSpace(args.Message)
            ? "The camera stopped during the recording."
            : $"The camera stopped during the recording ({args.Message}).");
    }

    private void ReportFailure(string message)
    {
        if (Interlocked.Exchange(ref _failureReported, 1) == 0)
        {
            CaptureFailed?.Invoke(this, message);
        }
    }

    private void OnFrameArrived(object? sender, WebcamFrameArrivedEventArgs args)
    {
        var frame = args.Frame;
        var timeline = _timeline;
        if (timeline is null ||
            frame.IsGpuFrame ||
            frame.Width < 2 ||
            frame.Height < 2 ||
            frame.BgraPixels.Length < (long)frame.Width * frame.Height * 4)
        {
            return;
        }

        // A camera that gives its frames no time gets the time they arrived.
        var stamp = frame.Timestamp == TimeSpan.Zero ? RecordingTimeline.SystemRelativeNow() : frame.Timestamp;
        if (!timeline.TryNormalizeActive(stamp, out var pts))
        {
            return;
        }

        var failure = false;
        lock (_videoGate)
        {
            var encoder = _encoder;
            if (encoder is null || _videoFailed)
            {
                return;
            }

            // The audio is counted from the origin, so the video is stamped from it too; the first
            // frame is a little after it, not at it.
            if (_framesWritten > 0 && pts - _lastPts < _minFrameSpacing)
            {
                return;
            }

            // The file has one size. A camera that changes format mid-recording is ignored from then on.
            if (frame.Width - (frame.Width % 2) != _encodedWidth || frame.Height - (frame.Height % 2) != _encodedHeight)
            {
                return;
            }

            try
            {
                encoder.WriteVideoTopDown(frame.BgraPixels.Span, frame.Width * 4, pts, _frameDuration);
                _lastPts = pts;
                Interlocked.Increment(ref _framesWritten);
            }
            catch (Exception ex)
            {
                _videoFailed = true;
                failure = true;
                WebcamDiagnostics.Log($"Camera take encoder failed; the video ends here (0x{(uint)ex.HResult:X8} {ex.GetType().Name}: {ex.Message}).");
            }
        }

        if (failure)
        {
            ReportFailure("The recording stopped because the video couldn't be written.");
        }
    }

    private MfSinkWriterEncoder CreateEncoder(int width, int height, bool includeAudio)
    {
        var bitrate = (uint)Math.Clamp((long)width * height * _targetFps / 10, 2_000_000, 18_000_000);
        var device = WgcInterop.GetSharedDevice().D3D;
        try
        {
            return CreateEncoder(width, height, bitrate, device, includeAudio, enableHardwareTransforms: true);
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Camera take hardware encoder unavailable (0x{(uint)ex.HResult:X8} {ex.GetType().Name}: {ex.Message}); retrying with the software encoder.");
        }

        try
        {
            return CreateEncoder(width, height, bitrate, device, includeAudio, enableHardwareTransforms: false);
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Camera take encoder unavailable (0x{(uint)ex.HResult:X8} {ex.GetType().Name}: {ex.Message}).");
            throw new InvalidOperationException("The video couldn't be encoded on this device.", ex);
        }
    }

    private MfSinkWriterEncoder CreateEncoder(int width, int height, uint bitrate, Vortice.Direct3D11.ID3D11Device device, bool includeAudio, bool enableHardwareTransforms) =>
        MfSinkWriterEncoder.Create(
            _path,
            device,
            width,
            height,
            _targetFps,
            bitrate,
            VideoCodec.H264,
            includeAudio,
            AudioCaptureService.SampleRate,
            AudioCaptureService.Channels,
            AudioCaptureService.BitsPerSample,
            AudioBitrate,
            enableHardwareTransforms,
            topDownMemoryFrames: true,
            keepFrameTimes: true);

    // Pushes the microphone into the file. A chunk is written only once it has really been
    // captured, so the audio never runs ahead of the clock; a device that goes quiet for two
    // seconds is filled with silence so the track does not end short. After Stop it writes what was
    // captured before the device stopped.
    private void AudioLoop()
    {
        var audio = _audio;
        if (audio is null)
        {
            return;
        }

        try
        {
            var waitedMs = 0;
            while (!_audioStop)
            {
                if (_paused)
                {
                    waitedMs = 0;
                    Thread.Sleep(AudioPollMilliseconds);
                    continue;
                }

                if (audio.AvailableFrames < AudioChunkFrames)
                {
                    if (waitedMs < AudioStarvedMilliseconds)
                    {
                        Thread.Sleep(AudioPollMilliseconds);
                        waitedMs += AudioPollMilliseconds;
                        continue;
                    }

                    WriteAudio(new byte[AudioChunkFrames * AudioCaptureService.Channels * (AudioCaptureService.BitsPerSample / 8)]);
                    waitedMs = 0;
                    continue;
                }

                waitedMs = 0;
                if (audio.ReadChunk(AudioChunkFrames) is { Length: > 0 } chunk)
                {
                    WriteAudio(chunk);
                }
            }

            var budget = MaxAudioDrainFrames;
            while (budget > 0 && audio.AvailableFrames > 0)
            {
                var count = Math.Min(AudioChunkFrames, Math.Min(audio.AvailableFrames, budget));
                if (audio.ReadChunk(count) is not { Length: > 0 } chunk)
                {
                    break;
                }

                WriteAudio(chunk);
                budget -= count;
            }
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Camera take audio loop ended with {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void WriteAudio(byte[] pcm)
    {
        const int bytesPerFrame = AudioCaptureService.Channels * (AudioCaptureService.BitsPerSample / 8);
        var frames = pcm.Length / bytesPerFrame;
        var pts = TimeSpan.FromTicks(_audioFramesWritten * TimeSpan.TicksPerSecond / AudioCaptureService.SampleRate);
        var duration = TimeSpan.FromTicks(frames * TimeSpan.TicksPerSecond / AudioCaptureService.SampleRate);
        MfSinkWriterEncoder? encoder;
        lock (_videoGate)
        {
            encoder = _encoder;
        }

        if (encoder is null)
        {
            return;
        }

        try
        {
            encoder.WriteAudio(pcm, pts, duration);
            _audioFramesWritten += frames;
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Camera take audio write failed (0x{(uint)ex.HResult:X8} {ex.GetType().Name}: {ex.Message}).");
        }
    }
}
