using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace TinyClips.Core.Studio.Rendering;

/// <summary>Composes each active clip before joining them. Preview can prime the next color fade's decoder.</summary>
internal sealed class StudioTimelineRenderer : IDisposable
{
    private const double FadeLookaheadSeconds = 1;
    private StudioProject _project;
    private readonly StudioProjectPaths _paths;
    private readonly StudioGraphicsDevice _graphics;
    private readonly IMFDXGIDeviceManager? _manager;
    private readonly StudioSceneRenderer _renderer;
    private readonly StudioFinishedCaptions? _finished;
    private readonly StudioCaptionTrack? _finishedCues;
    private readonly StudioTimelineMapClip[] _colorFades;
    private readonly Dictionary<string, Clip> _clips = [];
    private StudioTimelineMapClip? _preparedFade;
    private FadePreparation? _fadePreparation;
    private ID3D11Texture2D? _outgoing;
    private ID3D11Texture2D? _incoming;
    private int _width;
    private int _height;

    public StudioTimelineRenderer(StudioProject project, StudioProjectPaths paths, StudioGraphicsDevice graphics,
        Func<IStudioPersonFinder?>? personFinderFactory = null)
    {
        // Narrating a single recording needs edited project time before committing an upgrade.
        Map = StudioTimelineProjection.Map(StudioTimelineEditing.ToTimelineProject(project));
        _finished = project.Timeline?.FinishedCaptions is { Active: true } track ? track : null;
        _finishedCues = _finished?.Overlay.Enabled == true ? StudioCaptionTrack.For(project) : null;
        _colorFades = Map.Clips.Where(clip => clip.Entry is
            { Kind: StudioClipTransition.FadeThroughBlack or StudioClipTransition.FadeThroughWhite }).ToArray();
        _project = project;
        _paths = paths;
        _graphics = graphics;
        _renderer = new StudioSceneRenderer(graphics.Device, personFinderFactory);
        try
        {
            if (!graphics.IsSoftware)
            {
                _manager = MediaFactory.MFCreateDXGIDeviceManager();
                _manager.ResetDevice(graphics.Device).CheckError();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public StudioTimelineMap Map { get; }

    /// <summary>
    /// The annotation the paused editor draws without its fades, in the clip it belongs to (null for
    /// any clip). Set on the render worker by the preview; an export never sets it.
    /// </summary>
    public StudioUnfadedAnnotation? UnfadedAnnotation { get; set; }

    // Called on the render worker. Annotation edits need a new draw, not new decoders, a
    // new audio reader or a new time map. Anything else takes the normal rebuild path.
    public bool TryUpdateAnnotations(StudioProject project)
    {
        if (!OnlyClipAnnotationsChanged(_project, project))
        {
            return false;
        }
        foreach (var item in project.Timeline!.Clips)
        {
            if (_clips.TryGetValue(item.Id, out var clip))
            {
                _clips[item.Id] = WithOverlays(clip, item.Overlays ?? project.Overlays);
                CloseRemovedOverlayVideos(_clips[item.Id]);
            }
        }
        _project = project;
        return true;
    }

    // A video annotation that was deleted, or now plays another file, lets go of its decoder.
    // One that was only moved, resized or retimed keeps it.
    private void CloseRemovedOverlayVideos(Clip clip)
    {
        if (clip.OverlayVideos.Count == 0) return;
        var annotations = clip.Project.Overlays.Annotations;
        var wanted = new HashSet<(string, string)>();
        for (var index = 0; index < annotations.Length; index++)
        {
            if (annotations[index] is { Kind: StudioAnnotationKinds.Video, MediaSourceId: { } sourceId } annotation)
                wanted.Add(OverlayVideoKey(annotation, index, sourceId));
        }
        var removed = clip.OverlayVideos.Keys.Where(key => !wanted.Contains(key)).ToArray();
        if (removed.Length == 0) return;
        _renderer.ForgetSources();
        foreach (var key in removed)
        {
            clip.OverlayVideos.Remove(key, out var video);
            video?.Dispose();
        }
    }

    internal static bool OnlyClipAnnotationsChanged(StudioProject previous, StudioProject next)
    {
        if (previous.Timeline is not { } oldLane || next.Timeline is not { } lane
            || next with { Timeline = oldLane } != previous
            || lane with { Clips = oldLane.Clips } != oldLane || lane.Clips.Length != oldLane.Clips.Length)
        {
            return false;
        }
        for (var i = 0; i < lane.Clips.Length; i++)
        {
            var old = oldLane.Clips[i];
            var clip = lane.Clips[i];
            if (ReferenceEquals(old, clip)) continue;
            var oldOverlays = old.Overlays ?? previous.Overlays;
            var overlays = clip.Overlays ?? next.Overlays;
            if (clip with { Overlays = old.Overlays } != old
                || overlays with { Annotations = oldOverlays.Annotations } != oldOverlays)
            {
                return false;
            }
        }
        return true;
    }

    public void Render(double projectTime, ID3D11Texture2D target, int width, int height,
        StudioRenderQuality quality, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var frame = StudioTimelineFrame.At(Map, projectTime);
        RetainClips(frame, projectTime);
        if (frame.Layers.Length == 1 && frame.ColorOpacity == 0)
        {
            Draw(frame.Layers[0], target, width, height, quality, cancellationToken);
        }
        else
        {
            if (_width != width || _height != height)
            {
                ReleaseBuffers();
                _outgoing = _graphics.CreateRenderTexture(width, height);
                _incoming = _graphics.CreateRenderTexture(width, height);
                _width = width;
                _height = height;
            }
            Draw(frame.Layers[0], _outgoing!, width, height, quality, cancellationToken);
            if (frame.Layers.Length == 2)
            {
                Draw(frame.Layers[1], _incoming!, width, height, quality, cancellationToken);
            }
            _renderer.BlendTimeline(target, _outgoing!, frame.Layers.Length == 2 ? _incoming : null,
                width, height, frame.Layers[^1].Opacity, frame.ColorOpacity, frame.White);
        }

        // A finished cue belongs to the composed picture, never to either side of a dissolve.
        if (_finished is not null && _finishedCues?.TextAtOutputTime(projectTime) is { } text)
        {
            _renderer.DrawFinishedCaption(target, width, height, _finished, text);
        }
    }

    /// <summary>
    /// Draws one clip's picture at a time of its own recording, for a trim handle that is being
    /// dragged: no join, dissolve or finished caption, and no clip is closed. False when the
    /// timeline has no such clip.
    /// </summary>
    public bool RenderSource(string clipId, double sourceTime, ID3D11Texture2D target, int width, int height,
        StudioRenderQuality quality, CancellationToken cancellationToken, bool scrubbing = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = Map.Clips.FirstOrDefault(clip => string.Equals(clip.ClipId, clipId, StringComparison.Ordinal));
        if (entry is null) return false;
        LastSourceApproximate = !Draw(new StudioTimelineLayer(entry, Math.Max(0, sourceTime), 1), target, width, height, quality, cancellationToken, scrubbing);
        ScrubFramesHeld = _clips.Values.Sum(clip => clip.Screen.ScrubFramesKept + (clip.Camera?.ScrubFramesKept ?? 0));
        return true;
    }

    /// <summary>How many frames are kept for a backward drag across the open clips, as of the last <see cref="RenderSource"/>; read from other threads by the checks.</summary>
    public int ScrubFramesHeld { get; private set; }

    /// <summary>
    /// Decodes, for a little while, the stretch before what the sources keep for a backward drag
    /// (see <see cref="StudioVideoSource.PrefetchScrubFrames"/>). Hold the device gate.
    /// </summary>
    /// <returns>True when more remains to be decoded.</returns>
    public bool PrefetchScrub(int milliseconds, CancellationToken cancellationToken)
    {
        var more = false;
        foreach (var clip in _clips.Values)
        {
            more |= clip.Screen.PrefetchScrubFrames(milliseconds, cancellationToken);
            if (clip.Camera is { } camera)
            {
                more |= camera.PrefetchScrubFrames(milliseconds, cancellationToken);
            }
        }

        ScrubFramesHeld = _clips.Values.Sum(clip => clip.Screen.ScrubFramesKept + (clip.Camera?.ScrubFramesKept ?? 0));
        return more;
    }

    /// <summary>
    /// Whether the last <see cref="RenderSource"/> drew from the shrunken frames a backward drag
    /// keeps (see <see cref="StudioVideoSource.GetScrubFrame"/>) rather than the exact frame.
    /// </summary>
    public bool LastSourceApproximate { get; private set; }

    /// <summary>Frees the frames kept for a backward drag, once the drag is over. Hold the device gate.</summary>
    public void EndScrub()
    {
        LastSourceApproximate = false;
        ScrubFramesHeld = 0;
        _renderer.ForgetSources();
        foreach (var clip in _clips.Values)
        {
            clip.Screen.ReleaseScrubFrames();
            clip.Camera?.ReleaseScrubFrames();
        }
    }

    private void RetainClips(StudioTimelineFrame frame, double projectTime)
    {
        var wanted = frame.Layers.Select(layer => layer.Clip.ClipId).ToHashSet(StringComparer.Ordinal);
        if (_preparedFade is { } prepared)
        {
            if (IsApproachingFade(prepared, projectTime))
                wanted.Add(prepared.ClipId);
            else
                _preparedFade = null;
        }
        foreach (var id in _clips.Keys.Where(id => !wanted.Contains(id)).ToArray())
        {
            _renderer.ForgetSources();
            _clips[id].Dispose();
            _clips.Remove(id);
        }
    }

    // Called on the presentation worker. A pending result owns its readers until this worker
    // adopts them. The background worker never mutates the render cache or holds the device
    // gate while opening or decoding media; GetFrame takes the gate only for a texture transfer.
    public StudioTimelineMapClip? PrepareUpcomingFade(double time, bool playing, bool repositioned, CancellationToken cancellationToken,
        Action wake, Action<string, CancellationToken>? beforeDecode, Action<string>? trace)
    {
        if (_colorFades.Length == 0) return null;
        if (repositioned) RetainClips(StudioTimelineFrame.At(Map, time), time);
        var preparation = _fadePreparation;
        var incoming = !repositioned && playing && preparation is not null && !preparation.Cancellation.IsCancellationRequested
                && time >= preparation.Target.ProjectStart
            ? preparation.Target
            : _colorFades.FirstOrDefault(clip => IsApproachingFade(clip, time)
                || (playing && clip.Entry is { } join && time >= clip.ProjectStart
                    && time < join.End && !_clips.ContainsKey(clip.ClipId)));

        if (preparation is not null)
        {
            if (preparation.Target != incoming) preparation.Cancellation.Cancel();
            if (preparation.Result.IsCompleted)
            {
                _fadePreparation = null;
                var clip = preparation.Take();
                if (clip is not null)
                {
                    var overlays = _project.Timeline?.Clips.FirstOrDefault(item => item.Id == preparation.Target.ClipId)?.Overlays
                        ?? _project.Overlays;
                    if (_clips.TryAdd(preparation.Target.ClipId, WithOverlays(clip, overlays)))
                    {
                        _preparedFade = preparation.Target;
                        trace?.Invoke($"Timeline fade prepared: {preparation.Target.ClipId}");
                    }
                    else
                    {
                        clip.Dispose();
                    }
                }
            }
        }

        if (!playing || incoming is null || _clips.ContainsKey(incoming.ClipId)) return null;
        if (_fadePreparation is null)
        {
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var token = cancellation.Token;
            var project = _project;
            var result = StudioWorker.Run("Tiny Clips Studio fade decoder", () =>
            {
                token.ThrowIfCancellationRequested();
                beforeDecode?.Invoke(incoming.ClipId, token);
                token.ThrowIfCancellationRequested();
                var clip = OpenClip(project, incoming.ClipId);
                try
                {
                    var sourceTime = incoming.TimeMap.OutputToSource(0);
                    var size = StudioCanvasMath.NaturalSize(project);
                    Decode(clip, sourceTime, clip.Layout.Resolve(sourceTime, size.Width, size.Height), scrubbing: false, token);
                    token.ThrowIfCancellationRequested();
                    return clip;
                }
                catch
                {
                    clip.Dispose();
                    throw;
                }
            }, token);
            _fadePreparation = new(incoming, cancellation, result);
            _ = result.ContinueWith(_ => wake(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        return incoming;
    }

    // Drain outside the device gate before the preview can release its graphics device.
    public void CancelFadePreparation()
    {
        if (_fadePreparation is not { } preparation) return;
        _fadePreparation = null;
        preparation.Cancellation.Cancel();
        preparation.Take()?.Dispose();
    }

    private static bool IsApproachingFade(StudioTimelineMapClip clip, double time) =>
        clip.Entry is { } join && time >= join.Start - FadeLookaheadSeconds && time < clip.ProjectStart;

    private bool Draw(StudioTimelineLayer layer, ID3D11Texture2D target, int width, int height,
        StudioRenderQuality quality, CancellationToken cancellationToken, bool scrubbing = false)
    {
        var clip = GetClip(layer.Clip.ClipId);
        var resolved = clip.Layout.Resolve(layer.SourceTime, width, height);
        var (screenFrame, cameraFrame, exact) = Decode(clip, layer.SourceTime, resolved, scrubbing, cancellationToken);
        var overlayFrames = DecodeOverlayVideos(clip, layer, cancellationToken);
        _renderer.Render(new StudioRenderRequest(clip.Project, clip.Events, _paths.ProjectDirectory,
            layer.SourceTime, width, height, screenFrame, cameraFrame, target, resolved, quality, overlayFrames,
            UnfadedAnnotation is { } unfaded && (unfaded.ClipId is null || unfaded.ClipId == layer.Clip.ClipId) ? unfaded.AnnotationId : null),
            suppressSourceCaptions: _finished is not null);
        return exact;
    }

    // The picture of each video annotation showing at this time of the clip, on the clip's
    // edited clock (section 6.10). Each annotation has a decoder of its own, opened the first
    // time it shows, so two annotations of one file play at their own places. A file that is
    // missing or cannot be decoded is left out of the frame, as a missing image is.
    private Dictionary<int, StudioGpuVideoFrame>? DecodeOverlayVideos(Clip clip, StudioTimelineLayer layer, CancellationToken cancellationToken)
    {
        Dictionary<int, StudioGpuVideoFrame>? frames = null;
        var project = clip.Project;
        var annotations = project.Overlays.Annotations;
        for (var index = 0; index < annotations.Length; index++)
        {
            if (annotations[index] is not { Kind: StudioAnnotationKinds.Video, MediaSourceId: { } sourceId } annotation
                || project.OverlaySources?.FirstOrDefault(candidate => candidate.Id == sourceId) is not
                    { Kind: StudioOverlaySourceKind.Video, PlayableDuration: { } duration } registered
                || StudioVideoOverlayClock.MediaTime(layer.SourceTime, annotation, duration, layer.Clip.TimeMap) is not { } media)
            {
                continue;
            }

            var key = OverlayVideoKey(annotation, index, sourceId);
            if (!clip.OverlayVideos.TryGetValue(key, out var video))
            {
                video = OpenOverlayVideo(registered);
                clip.OverlayVideos[key] = video;
            }
            if (video is null) continue;

            try
            {
                (frames ??= [])[index] = video.GetFrame(StudioRenderingMath.SecondsToMfTicks(media), cancellationToken);
            }
            catch (StudioExportException error)
            {
                Capture.CaptureFlowTrace.Mark($"Studio video overlay {registered.File} stopped decoding: {error.Message}");
                _renderer.ForgetSources();
                video.Dispose();
                clip.OverlayVideos[key] = null;
            }
        }
        return frames;
    }

    private StudioVideoSource? OpenOverlayVideo(StudioOverlaySource registered)
    {
        var directory = _paths.ProjectDirectory;
        if (!StudioProjectJson.IsPlainFileName(registered.File) || StudioProjectFolder.IsLink(directory))
        {
            return null;
        }

        var path = Path.Combine(directory, registered.File);
        if (StudioProjectFolder.IsLink(path) || !File.Exists(path)) return null;
        try
        {
            return StudioVideoSource.Open(path, "video overlay", _graphics, _manager);
        }
        catch (Exception error) when (error is StudioExportException or IOException or UnauthorizedAccessException)
        {
            Capture.CaptureFlowTrace.Mark($"Studio video overlay {registered.File} could not be opened: {error.Message}");
            return null;
        }
    }

    private static (string AnnotationId, string SourceId) OverlayVideoKey(StudioAnnotation annotation, int index, string sourceId) =>
        (string.IsNullOrEmpty(annotation.Id) ? $"#{index}" : annotation.Id, sourceId);

    private Clip GetClip(string id)
    {
        if (_clips.TryGetValue(id, out var clip)) return clip;
        clip = OpenClip(_project, id);
        _clips.Add(id, clip);
        return clip;
    }

    private Clip OpenClip(StudioProject manifest, string id)
    {
        var single = manifest.SchemaVersion < 2;
        var project = single ? manifest : StudioTimelineProjection.ProjectForClip(manifest, id);
        var paths = single ? _paths : StudioTimelineProjection.PathsForClip(manifest, _paths, id);
        var events = single
            ? File.Exists(paths.EventsPath) ? StudioProjectJson.ReadEvents(File.ReadAllText(paths.EventsPath)) : new StudioEvents()
            : StudioTimelineProjection.EventsForClip(_project, _paths, id);
        var screen = StudioVideoSource.Open(paths.ScreenPath, "screen recording", _graphics, _manager);
        try
        {
            var sideways = screen.RotationDegrees is 90 or 270;
            project = project with
            {
                Sources = project.Sources with
                {
                    Screen = project.Sources.Screen with
                    {
                        Width = sideways ? screen.Height : screen.Width,
                        Height = sideways ? screen.Width : screen.Height,
                    },
                },
            };
            var layout = StudioLayoutPlan.Create(project, events);
            var camera = paths.CameraPath is { } cameraPath
                ? StudioVideoSource.Open(cameraPath, "camera recording", _graphics, _manager) : null;
            return new Clip(project, events, layout, screen, camera);
        }
        catch
        {
            screen.Dispose();
            throw;
        }
    }

    private static (StudioGpuVideoFrame? Screen, StudioGpuVideoFrame? Camera, bool Exact) Decode(
        Clip clip, double sourceTime, StudioResolvedFrame resolved, bool scrubbing, CancellationToken cancellationToken)
    {
        var exact = true;
        StudioGpuVideoFrame? screenFrame = null;
        if (resolved.Screen is not null)
        {
            var ticks = StudioRenderingMath.SecondsToMfTicks(sourceTime);
            var screenExact = true;
            screenFrame = scrubbing ? clip.Screen.GetScrubFrame(ticks, cancellationToken, out screenExact) : clip.Screen.GetFrame(ticks, cancellationToken);
            exact = screenExact;
        }

        StudioGpuVideoFrame? cameraFrame = null;
        if (clip.Camera is not null && resolved.Camera is { Visible: true } visible)
        {
            var ticks = StudioRenderingMath.SecondsToMfTicks(visible.SourceTime);
            var cameraExact = true;
            cameraFrame = scrubbing ? clip.Camera.GetScrubFrame(ticks, cancellationToken, out cameraExact) : clip.Camera.GetFrame(ticks, cancellationToken);
            exact &= cameraExact;
        }

        return (screenFrame, cameraFrame, exact);
    }

    public void ForgetTarget(ID3D11Texture2D target) => _renderer.ForgetTarget(target);

    private void ReleaseBuffers()
    {
        _renderer.ForgetSources();
        if (_outgoing is not null) _renderer.ForgetTarget(_outgoing);
        if (_incoming is not null) _renderer.ForgetTarget(_incoming);
        _outgoing?.Dispose();
        _incoming?.Dispose();
        _outgoing = _incoming = null;
    }

    public void Dispose()
    {
        CancelFadePreparation();
        ReleaseBuffers();
        _renderer.Dispose();
        foreach (var clip in _clips.Values) clip.Dispose();
        _clips.Clear();
        _manager?.Dispose();
    }

    private static Clip WithOverlays(Clip clip, StudioOverlays overlays) =>
        ReferenceEquals(clip.Project.Overlays, overlays) ? clip : clip with { Project = clip.Project with { Overlays = overlays } };

    private sealed record FadePreparation(StudioTimelineMapClip Target, CancellationTokenSource Cancellation, Task<Clip> Result)
    {
        public Clip? Take()
        {
            using (Cancellation)
            {
                try
                {
                    var clip = Result.GetAwaiter().GetResult();
                    if (!Cancellation.IsCancellationRequested) return clip;
                    clip.Dispose();
                }
                catch (OperationCanceledException) when (Cancellation.IsCancellationRequested) { }
                catch (Exception error) when (Cancellation.IsCancellationRequested)
                {
                    Capture.CaptureFlowTrace.Mark($"Discarded timeline fade decoder for {Target.ClipId}: {error.Message}");
                }
                return null;
            }
        }
    }

    private sealed record Clip(StudioProject Project, StudioEvents Events, StudioLayoutPlan Layout,
        StudioVideoSource Screen, StudioVideoSource? Camera) : IDisposable
    {
        /// <summary>
        /// A decoder per video annotation, opened the first time it shows; null for a file that
        /// could not be opened. Every copy <see cref="WithOverlays"/> makes shares it.
        /// </summary>
        public Dictionary<(string AnnotationId, string SourceId), StudioVideoSource?> OverlayVideos { get; init; } = [];

        public void Dispose()
        {
            foreach (var video in OverlayVideos.Values) video?.Dispose();
            OverlayVideos.Clear();
            Camera?.Dispose();
            Screen.Dispose();
        }
    }
}
