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
    private readonly Dictionary<string, Clip> _clips = [];
    private StudioTimelineMapClip? _preparedFade;
    private ID3D11Texture2D? _outgoing;
    private ID3D11Texture2D? _incoming;
    private int _width;
    private int _height;

    public StudioTimelineRenderer(StudioProject project, StudioProjectPaths paths, StudioGraphicsDevice graphics,
        Func<IStudioPersonFinder?>? personFinderFactory = null)
    {
        // Narrating a single recording needs edited project time before committing an upgrade.
        Map = StudioTimelineProjection.Map(StudioTimelineEditing.ToTimelineProject(project));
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
                var overlays = item.Overlays ?? project.Overlays;
                if (!ReferenceEquals(clip.Project.Overlays, overlays))
                {
                    _clips[item.Id] = clip with { Project = clip.Project with { Overlays = overlays } };
                }
            }
        }
        _project = project;
        return true;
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
        var wanted = frame.Layers.Select(layer => layer.Clip.ClipId).ToHashSet(StringComparer.Ordinal);
        if (_preparedFade is { } prepared)
        {
            if (frame.Layers.Length == 1 && IsApproachingFade(prepared, projectTime))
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
        if (frame.Layers.Length == 1 && frame.ColorOpacity == 0)
        {
            Draw(frame.Layers[0], target, width, height, quality, cancellationToken);
            return;
        }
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

    public void PrepareUpcomingFade(double projectTime, CancellationToken cancellationToken)
    {
        if (_preparedFade is not null) return;
        var incoming = Map.Clips.FirstOrDefault(clip => IsApproachingFade(clip, projectTime));
        if (incoming is null || (_clips.Count >= 2 && !_clips.ContainsKey(incoming.ClipId))) return;

        // Opening and seeking a cold decoder at the join can stall longer than the fade-in.
        // Prime at the first *edited* source time, which can be past a trim or leading cut.
        cancellationToken.ThrowIfCancellationRequested();
        var clip = GetClip(incoming.ClipId);
        var time = incoming.TimeMap.OutputToSource(0);
        var size = StudioCanvasMath.NaturalSize(_project);
        var resolved = clip.Layout.Resolve(time, size.Width, size.Height);
        Decode(clip, time, resolved, cancellationToken);
        _preparedFade = incoming;
    }

    private static bool IsApproachingFade(StudioTimelineMapClip clip, double time) =>
        clip.Entry is { Kind: StudioClipTransition.FadeThroughBlack or StudioClipTransition.FadeThroughWhite } join
            && time >= join.Start - FadeLookaheadSeconds && time < clip.ProjectStart;

    private void Draw(StudioTimelineLayer layer, ID3D11Texture2D target, int width, int height,
        StudioRenderQuality quality, CancellationToken cancellationToken)
    {
        var clip = GetClip(layer.Clip.ClipId);
        var resolved = clip.Layout.Resolve(layer.SourceTime, width, height);
        var (screenFrame, cameraFrame) = Decode(clip, layer.SourceTime, resolved, cancellationToken);
        _renderer.Render(new StudioRenderRequest(clip.Project, clip.Events, _paths.ProjectDirectory,
            layer.SourceTime, width, height, screenFrame, cameraFrame, target, resolved, quality));
    }

    private Clip GetClip(string id)
    {
        if (_clips.TryGetValue(id, out var clip)) return clip;

        var single = _project.SchemaVersion < 2;
        var project = single ? _project : StudioTimelineProjection.ProjectForClip(_project, id);
        var paths = single ? _paths : StudioTimelineProjection.PathsForClip(_project, _paths, id);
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
            clip = new Clip(project, events, layout, screen, camera);
            _clips.Add(id, clip);
            return clip;
        }
        catch
        {
            screen.Dispose();
            throw;
        }
    }

    private static (StudioGpuVideoFrame? Screen, StudioGpuVideoFrame? Camera) Decode(
        Clip clip, double sourceTime, StudioResolvedFrame resolved, CancellationToken cancellationToken)
    {
        StudioGpuVideoFrame? screenFrame = resolved.Screen is null ? null
            : clip.Screen.GetFrame(StudioRenderingMath.SecondsToMfTicks(sourceTime), cancellationToken);
        StudioGpuVideoFrame? cameraFrame = clip.Camera is not null && resolved.Camera is { Visible: true } visible
            ? clip.Camera.GetFrame(StudioRenderingMath.SecondsToMfTicks(visible.SourceTime), cancellationToken) : null;
        return (screenFrame, cameraFrame);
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
        ReleaseBuffers();
        _renderer.Dispose();
        foreach (var clip in _clips.Values) clip.Dispose();
        _clips.Clear();
        _manager?.Dispose();
    }

    private sealed record Clip(StudioProject Project, StudioEvents Events, StudioLayoutPlan Layout,
        StudioVideoSource Screen, StudioVideoSource? Camera) : IDisposable
    {
        public void Dispose()
        {
            Camera?.Dispose();
            Screen.Dispose();
        }
    }
}
