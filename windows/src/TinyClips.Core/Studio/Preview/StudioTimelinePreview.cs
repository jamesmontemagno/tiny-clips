using System.Diagnostics;
using NAudio.Wave;
using TinyClips.Core.Studio.Rendering;
using Vortice.Direct3D11;

namespace TinyClips.Core.Studio.Preview;

/// <summary>Project-clock preview using the same decoded composition and PCM as the exporter.</summary>
public sealed class StudioTimelinePreview : IStudioSurfacePreview, IStudioSourceSeek, IStudioTimelineAudioSettings
{
    private readonly object _commands = new();
    private readonly object _surfaceGate = new();
    private readonly object _soundGate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _close = new();
    private readonly StudioProjectPaths _paths;
    private readonly StudioPreviewOptions _options;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _worker;
    private StudioProject _project;
    private double _duration;
    private readonly double _fps;
    private double _position;
    private bool _playing;
    private volatile bool _disposed;
    private volatile bool _failed;
    private Task? _disposeTask;
    private long _revision;
    private StudioUnfadedAnnotation? _unfaded;
    private IStudioPreviewSurface? _surface;
    private bool _configured;
    private bool _redraw = true;
    private StudioGraphicsDevice? _graphics;
    private StudioTimelineRenderer? _renderer;
    private WaveOut? _wave;
    private StudioTimelineAudio? _liveAudio;
    private StudioProject? _audioSettingsDraft;
    private Exception? _audioFailure;
    private (string ClipId, double SourceTime)? _draft;
    private long _draftStamp;
    private long _draftFramesDrawn;
    private long _draftRequests;
    private long _draftApproximate;
    private long _draftRefined;
    private bool _draftOnShowIsApproximate;
    private readonly List<double> _draftLatencies = [];
    private (string ClipId, double SourceTime)? _lastDraftDrawn;

    /// <summary>How long the pointer rests on a handle before an approximate picture is replaced by the exact one.</summary>
    private const int RefineDelayMilliseconds = 120;

    /// <summary>The longest a decode ahead of a backward drag holds the device between two looks for the pointer's next request.</summary>
    private const int PrefetchSliceMilliseconds = 8;
    private const int MaxDraftLatencySamples = 8192;
    private StudioTimelinePreview(StudioProject project, StudioProjectPaths paths, StudioPreviewOptions options, double initialPosition)
    {
        _project = project;
        _paths = paths;
        _options = options;
        _duration = StudioTimelineProjection.Duration(project);
        _fps = FramesPerSecond(project);
        _position = Clamp(initialPosition);
        _worker = StudioWorker.Run("Tiny Clips Studio timeline", Run, _close.Token);
    }

    internal static async Task<StudioTimelinePreview> OpenAsync(StudioProject project, StudioProjectPaths paths,
        StudioPreviewOptions options, CancellationToken cancellationToken, double initialPosition = 0)
    {
        if (!double.IsFinite(initialPosition)) throw new ArgumentOutOfRangeException(nameof(initialPosition));
        cancellationToken.ThrowIfCancellationRequested();
        var preview = new StudioTimelinePreview(project, paths, options, initialPosition);
        try
        {
            await preview._ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return preview;
        }
        catch
        {
            await preview.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public double Position { get { lock (_commands) return _position; } }
    public bool IsPlaying { get { lock (_commands) return _playing; } }
    public event EventHandler? PositionChanged;
    public event EventHandler? IsPlayingChanged;
    public event EventHandler<StudioPreviewFailedEventArgs>? Failed;

    void IStudioTimelineAudioSettings.UpdateAudioSettings(StudioProject project)
    {
        lock (_commands)
        {
            if (_disposed || _failed) return;
            _audioSettingsDraft = project;
            _liveAudio?.UpdateAudioSettings(project);
        }
    }

    public void UpdateProject(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.SchemaVersion < 2) throw new ArgumentException("Reopen the preview to switch to source time.", nameof(project));
        var duration = StudioTimelineProjection.Duration(project);
        lock (_commands)
        {
            if (_disposed || _failed) return;
            _project = project;
            _audioSettingsDraft = null;
            _duration = duration;
            _position = Clamp(_position);
            _draft = null;
            _revision++;
        }
        PauseSound();
        Wake();
    }

    public void Seek(double sourceTime)
    {
        if (!double.IsFinite(sourceTime)) throw new ArgumentOutOfRangeException(nameof(sourceTime));
        lock (_commands)
        {
            if (_disposed || _failed) return;
            _position = Clamp(sourceTime);
            _draft = null;
            _revision++;
        }
        PauseSound();
        Wake();
    }

    bool IStudioSourceSeek.SeekSource(string clipId, double sourceTime)
    {
        ArgumentNullException.ThrowIfNull(clipId);
        if (!double.IsFinite(sourceTime)) throw new ArgumentOutOfRangeException(nameof(sourceTime));
        lock (_commands)
        {
            if (_disposed || _failed) return true;
            if (_playing || _project.Timeline?.Clips.Any(clip => string.Equals(clip.Id, clipId, StringComparison.Ordinal)) != true) return false;
            _draft = (clipId, sourceTime);
            _draftStamp = Stopwatch.GetTimestamp();
            _draftRequests++;
            _revision++;
        }
        Wake();
        return true;
    }

    /// <summary>How many pictures were drawn for <see cref="IStudioSourceSeek.SeekSource"/>.</summary>
    internal long DraftFramesDrawn => Interlocked.Read(ref _draftFramesDrawn);

    /// <summary>
    /// What the source seeks since the last reset cost, for the checks: the requests, the pictures
    /// drawn for them (so the requests that were replaced before they were drawn are the
    /// difference), how many of those came from the frames kept for a backward drag rather than
    /// the exact frame, how many times the exact frame then replaced one, and the milliseconds
    /// from each drawn request to its picture.
    /// </summary>
    internal StudioDraftStats TakeDraftStats()
    {
        lock (_commands)
        {
            var stats = new StudioDraftStats(_draftRequests, _draftLatencies.Count, _draftApproximate, _draftRefined, [.. _draftLatencies]);
            _draftRequests = 0;
            _draftApproximate = 0;
            _draftRefined = 0;
            _draftLatencies.Clear();
            return stats;
        }
    }
    /// <summary>How many frames are kept for the drag now, as of the last picture drawn: none once the drag is over.</summary>
    internal int DraftFramesHeld => _renderer?.ScrubFramesHeld ?? 0;

    /// <summary>The clip and the time in its recording of the last picture drawn for a source seek.</summary>
    internal (string ClipId, double SourceTime)? LastDraftDrawn { get { lock (_commands) return _lastDraftDrawn; } }

    /// <summary>Whether the last picture drawn for a source seek was a kept frame that stands in for the exact one, which is drawn once the pointer rests.</summary>
    internal bool DraftIsApproximate { get { lock (_commands) return _draftOnShowIsApproximate; } }

    private Capture.RecordingTimeline? _narrationClock;

    internal void PlayForNarration(double start, Capture.RecordingTimeline clock)
    {
        lock (_commands)
        {
            if (!_options.ForceMuted || _failed || _disposed)
                throw new InvalidOperationException("The narration preview is not ready.");
            _narrationClock = clock;
            _position = start;
            _playing = true;
            _draft = null;
            _revision++;
        }
        Wake();
    }

    public void Play()
    {
        lock (_commands)
        {
            if (_disposed || _failed || _playing) return;
            _playing = true;
            _draft = null;
            _revision++;
        }
        Wake();
    }

    public void Pause()
    {
        lock (_commands)
        {
            if (_disposed || _failed || !_playing) return;
            _playing = false;
            _revision++;
        }
        PauseSound();
        // A frame already drawing must not appear after Pause returns.
        lock (_surfaceGate) { }
        Wake();
    }

    public void SetPlaybackRate(double rate)
    {
        if (rate != 1) throw new ArgumentOutOfRangeException(nameof(rate), "Timeline playback applies each clip's speed itself.");
    }

    // Only a redraw: the revision stays, so the sound and the position are left as they are.
    public void SetUnfadedAnnotation(StudioUnfadedAnnotation? annotation)
    {
        lock (_commands)
        {
            if (_disposed || _failed || Equals(_unfaded, annotation)) return;
            _unfaded = annotation;
        }
        Wake();
    }

    public void AttachSurface(IStudioPreviewSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        lock (_surfaceGate)
        {
            if (_disposed || _failed || ReferenceEquals(surface, _surface)) return;
            ReleaseSurface();
            _surface = surface;
            surface.Invalidated += Invalidated;
            _redraw = true;
        }
        Wake();
    }

    public void DetachSurface(IStudioPreviewSurface surface)
    {
        lock (_surfaceGate)
            if (ReferenceEquals(surface, _surface)) ReleaseSurface();
    }

    private void Invalidated(object? sender, EventArgs args)
    {
        lock (_surfaceGate) _redraw = true;
        Wake();
    }

    private void ReleaseSurface()
    {
        if (_surface is not { } surface) return;
        surface.Invalidated -= Invalidated;
        if (_graphics is { } graphics)
        {
            lock (graphics.Gate)
            {
                graphics.Context.Flush();
                surface.ReleaseDeviceResources();
            }
        }
        _surface = null;
        _configured = false;
    }

    private double Clamp(double time) => ShownFrameStart(time, _fps, _duration);

    /// <summary>The frames a second the timeline preview shows <paramref name="project"/> at: the project's own rate.</summary>
    internal static double FramesPerSecond(StudioProject project) =>
        StudioRenderingMath.FrameRate(project.Sources.Screen.FrameRate).FramesPerSecond;

    /// <summary>
    /// Where the frame the timeline preview shows at project time <paramref name="time"/> starts:
    /// whole frames of the project, clamped to its last frame. The picture is drawn
    /// <see cref="ShownFrameSampleOffset"/> later, at the middle of that frame.
    /// </summary>
    internal static double ShownFrameStart(double time, double fps, double duration) =>
        Math.Clamp(Math.Floor(time * fps + 1e-9) / fps, 0, Math.Max(0, (Math.Ceiling(duration * fps) - 1) / fps));

    /// <summary>How far into a shown frame its picture is drawn, as the exporter samples it.</summary>
    internal static double ShownFrameSampleOffset(double fps) => 0.5 / fps;

    private bool Run()
    {
        StudioTimelineAudio? audio = null;
        IDisposable? startup = null;
        try
        {
            startup = StudioMediaFoundation.Startup();
            var graphics = StudioGraphicsDevice.Create(_options.SoftwareDevice);
            lock (_surfaceGate) _graphics = graphics;
            StudioProject? applied = null;
            var revision = -1L;
            var origin = 0d;
            var started = Stopwatch.GetTimestamp();
            var lastFrame = -1L;
            var lastPlaying = false;
            var clockRunning = false;
            var frameWait = Math.Max(1, (int)(500 / _fps));
            Action wake = Wake;
            var keepsFrames = false;
            var approximate = false;
            var refine = false;
            StudioUnfadedAnnotation? drawnUnfaded = null;
            while (!_close.IsCancellationRequested)
            {
                StudioProject project;
                double position;
                bool playing;
                long wanted;
                (string ClipId, double SourceTime)? draft;
                long draftStamp;
                StudioUnfadedAnnotation? unfaded;
                lock (_commands)
                {
                    project = _project;
                    position = _position;
                    playing = _playing;
                    wanted = _revision;
                    draft = _draft;
                    draftStamp = _draftStamp;
                    unfaded = _unfaded;
                }
                if (Volatile.Read(ref _audioFailure) is { } audioFailure)
                    throw new StudioExportException("The timeline sound could not be played.", audioFailure);
                var repositioned = wanted != revision;
                if (repositioned)
                {
                    StopSound();
                    clockRunning = false;
                    var updatedAnnotations = !playing && !lastPlaying && !ReferenceEquals(applied, project)
                        && _renderer?.TryUpdateAnnotations(project) == true;
                    if (!updatedAnnotations && !ReferenceEquals(applied, project))
                    {
                        if (project.SchemaVersion >= 2) StudioSourceFiles.RequireTimeline(project, _paths);
                        lock (_commands) _liveAudio = null;
                        audio?.Dispose();
                        audio = _options.ForceMuted ? null : new StudioTimelineAudio(project, _paths, _close.Token);
                        lock (_commands)
                        {
                            _liveAudio = audio;
                            if (_audioSettingsDraft is { } draftProject) audio?.UpdateAudioSettings(draftProject);
                        }
                        _renderer?.CancelFadePreparation();
                        lock (_surfaceGate)
                        lock (graphics.Gate)
                        {
                            _renderer?.Dispose();
                            _renderer = new StudioTimelineRenderer(project, _paths, graphics, _options.PersonFinderFactory);
                        }
                    }
                    applied = project;
                    origin = position;
                    revision = wanted;
                    lastFrame = -1;
                }
                if (draft is null && keepsFrames)
                {
                    // The drag is over: free the frames kept for it before anything else is drawn.
                    keepsFrames = approximate = refine = false;
                    lock (graphics.Gate) _renderer!.EndScrub();
                }
                var time = origin;
                if (playing && (clockRunning || _narrationClock is not null))
                {
                    lock (_soundGate)
                        time += _wave is { } wave
                            ? wave.GetPosition() / (double)(audio!.Format.SampleRate * audio.Format.BlockAlign)
                            : _narrationClock?.Elapsed.TotalSeconds ?? Stopwatch.GetElapsedTime(started).TotalSeconds;
                }
                var end = time >= _duration;
                var frame = (long)(Clamp(time) * _fps + 1e-6);
                var changed = frame != lastFrame;
                var shown = frame / _fps;
                var sampleTime = shown + ShownFrameSampleOffset(_fps);
                var ownsClock = playing && _narrationClock is null;
                StudioTimelineMapClip? pendingFade = null;
                if (draft is null)
                {
                    lock (graphics.Gate)
                        pendingFade = _renderer!.PrepareUpcomingFade(sampleTime, playing, repositioned,
                            _close.Token, wake, _options.BeforeFadeDecode, _options.Trace);
                }
                if (pendingFade is { } incoming && sampleTime >= incoming.ProjectStart)
                {
                    if (clockRunning)
                    {
                        // The lookahead was exhausted. Hold at the first incoming frame rather
                        // than letting either clock skip that half of the fade.
                        StopSound();
                        clockRunning = false;
                        origin = Clamp(Math.Ceiling(incoming.ProjectStart * _fps - 0.5) / _fps);
                    }
                    _wake.WaitOne(frameWait);
                    continue;
                }
                if (!_ready.Task.IsCompleted)
                {
                    // Opening proves an actual decoded picture even before a panel is attached.
                    var size = StudioCanvasMath.ExportSize(StudioCanvasMath.NaturalSize(project), 640);
                    using var target = graphics.CreateRenderTexture((int)size.Width, (int)size.Height);
                    lock (graphics.Gate)
                    {
                        _renderer!.Render(sampleTime, target, (int)size.Width, (int)size.Height, StudioRenderQuality.Preview, _close.Token);
                        _renderer.ForgetTarget(target);
                    }
                    _ready.TrySetResult();
                }
                lock (_surfaceGate)
                {
                    if (_surface is { } surface && (changed || _redraw || refine || !_configured || surface.NeedsConfigure
                        || !Equals(unfaded, drawnUnfaded)))
                    {
                        var drew = false;
                        lock (graphics.Gate)
                        {
                            if (!_configured || surface.NeedsConfigure)
                            {
                                graphics.Context.Flush();
                                surface.Configure(graphics.Device);
                                _configured = true;
                            }
                            _renderer!.UnfadedAnnotation = unfaded;
                            using var target = surface.AcquireTarget(out var width, out var height);
                            if (target is not null && width > 0 && height > 0)
                            {
                                try
                                {
                                    if (draft is { } source)
                                    {
                                        drew = _renderer!.RenderSource(source.ClipId, source.SourceTime, target, width, height,
                                            StudioRenderQuality.Preview, _close.Token, scrubbing: !refine);
                                        if (drew)
                                        {
                                            keepsFrames = true;
                                            approximate = !refine && _renderer.LastSourceApproximate;
                                            NoteDraftDrawn(source, draftStamp, approximate, refine);
                                        }
                                    }
                                    else
                                    {
                                        _renderer!.Render(sampleTime, target, width, height, StudioRenderQuality.Preview, _close.Token);
                                        drew = true;
                                    }
                                    graphics.Context.Flush();
                                }
                                finally { _renderer!.ForgetTarget(target); }
                            }
                        }
                        lock (_commands)
                        {
                            if (drew && wanted == _revision) surface.Present();
                        }
                        _redraw = false;
                        drawnUnfaded = unfaded;
                    }
                }
                refine = false;
                // A restart (including a late handoff) begins with its first picture ready.
                var startClock = ownsClock && !clockRunning && (pendingFade?.Entry is not { } join || sampleTime < join.Start);
                if (startClock && audio is { HasAudio: true })
                    audio.Seek(StudioRenderingMath.SecondsToSamples(origin, audio.Format.SampleRate));
                lock (_commands)
                {
                    if (wanted != _revision) continue;
                    if (startClock)
                    {
                        if (audio is { HasAudio: true }) StartSound(audio);
                        started = Stopwatch.GetTimestamp();
                        clockRunning = true;
                    }
                    _position = shown;
                    if (end && playing) _playing = playing = false;
                }
                if (end)
                {
                    PauseSound();
                    origin = shown;
                }
                if (changed && draft is null) PositionChanged?.Invoke(this, EventArgs.Empty);
                if (playing != lastPlaying) IsPlayingChanged?.Invoke(this, EventArgs.Empty);
                lastPlaying = playing;
                lastFrame = frame;
                if (draft is not null && !playing && keepsFrames)
                {
                    // Between the pointer's requests, decode the stretch before the kept frames, so
                    // that a drag that crosses into it finds it kept; and when the pointer rests,
                    // draw the exact picture if the one on show stands in for it.
                    var rest = Stopwatch.StartNew();
                    var woken = false;
                    var decoding = true;
                    while (decoding && !(approximate && rest.ElapsedMilliseconds >= RefineDelayMilliseconds))
                    {
                        if (woken = _wake.WaitOne(0)) break;
                        lock (graphics.Gate) decoding = _renderer!.PrefetchScrub(PrefetchSliceMilliseconds, _close.Token);
                    }
                    if (!woken)
                    {
                        woken = approximate
                            ? _wake.WaitOne(Math.Max(0, RefineDelayMilliseconds - (int)rest.ElapsedMilliseconds))
                            : _wake.WaitOne(Timeout.Infinite);
                        refine = approximate && !woken;
                    }
                }
                else
                {
                    _wake.WaitOne(playing ? frameWait : Timeout.Infinite);
                }
            }
        }
        catch (OperationCanceledException) when (_close.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _ready.TrySetException(ex);
            lock (_commands)
            {
                _playing = false;
                _failed = true;
            }
            IsPlayingChanged?.Invoke(this, EventArgs.Empty);
            Failed?.Invoke(this, new StudioPreviewFailedEventArgs($"The timeline preview failed: {ex.Message}", ex));
        }
        finally
        {
            StopSound();
            lock (_commands)
            {
                _liveAudio = null;
                _audioSettingsDraft = null;
            }
            audio?.Dispose();
            _renderer?.CancelFadePreparation();
            lock (_surfaceGate)
            {
                ReleaseSurface();
                if (_graphics is { } graphics)
                {
                    lock (graphics.Gate) _renderer?.Dispose();
                    graphics.Dispose();
                }
                _renderer = null;
                _graphics = null;
            }
            _ready.TrySetCanceled(_close.Token);
            startup?.Dispose();
        }
        return true;
    }

    private void NoteDraftDrawn((string ClipId, double SourceTime) source, long requestedAt, bool approximate, bool refined)
    {
        var milliseconds = Stopwatch.GetElapsedTime(requestedAt).TotalMilliseconds;
        lock (_commands)
        {
            _lastDraftDrawn = source;
            _draftOnShowIsApproximate = approximate;
            if (refined)
            {
                _draftRefined++;
            }
            else
            {
                if (approximate) _draftApproximate++;
                if (_draftLatencies.Count < MaxDraftLatencySamples) _draftLatencies.Add(milliseconds);
            }
        }
        if (!refined) Interlocked.Increment(ref _draftFramesDrawn);
    }

    private void StartSound(StudioTimelineAudio audio)
    {
        lock (_soundGate)
        {
            _wave = new WaveOut { BufferMilliseconds = 50, NumberOfBuffers = 2 };
            _wave.PlaybackStopped += (_, args) =>
            {
                if (args.Exception is { } ex) { Volatile.Write(ref _audioFailure, ex); Wake(); }
            };
            _wave.Init(new WaveSource(audio, audio.Format));
            if (_options.ZeroVolume) _wave.Volume = 0;
            _wave.Play();
        }
    }

    private void PauseSound() { lock (_soundGate) _wave?.Pause(); }
    private void StopSound()
    {
        lock (_soundGate)
        {
            _wave?.Dispose();
            _wave = null;
        }
    }

    private void Wake() { lock (_commands) { if (!_disposed) _wake.Set(); } }

    public ValueTask DisposeAsync()
    {
        lock (_commands)
            return new ValueTask(_disposeTask ??= CloseAsync());
    }

    private async Task CloseAsync()
    {
        _disposed = true;
        _playing = false;
        _close.Cancel();
        _wake.Set();
        await _worker.ConfigureAwait(false);
        _close.Dispose();
        _wake.Dispose();
    }

    internal sealed class WaveSource(IStudioPcmSource audio, StudioAudioFormat format) : IWaveProvider
    {
        private byte[] _block = [];
        private int _offset;
        public WaveFormat WaveFormat { get; } = new(format.SampleRate, format.BitsPerSample, format.Channels);
        public int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public int Read(Span<byte> buffer)
        {
            var written = 0;
            while (written < buffer.Length)
            {
                if (_offset >= _block.Length)
                {
                    if (!audio.TryRead(out _, out var pcm)) break;
                    _block = pcm.ToArray();
                    _offset = 0;
                }
                var take = Math.Min(buffer.Length - written, _block.Length - _offset);
                _block.AsSpan(_offset, take).CopyTo(buffer[written..]);
                _offset += take;
                written += take;
            }
            return written;
        }
    }
}

/// <summary>What the source seeks cost, as <see cref="StudioTimelinePreview.TakeDraftStats"/> reports it.</summary>
internal sealed record StudioDraftStats(long Requests, long Drawn, long Approximate, long Refined, double[] LatenciesMilliseconds)
{
    /// <summary>The requests that were replaced by a newer one before any picture was drawn for them.</summary>
    public long Coalesced => Math.Max(0, Requests - Drawn);
}
