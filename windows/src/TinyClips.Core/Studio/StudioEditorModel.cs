using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace TinyClips.Core.Studio;

/// <summary>
/// The parts of a project the Studio editor changes. Undo, redo, and "changed since export" work on
/// this, so they never touch the project's bookkeeping (exports, dates, name, sources).
/// </summary>
public sealed class StudioEditableState
{
    private static readonly StudioProject ComparisonShell = new();
    private string? _comparisonText;

    private StudioEditableState(StudioProject project)
    {
        SchemaVersion = project.SchemaVersion;
        Sources = project.SchemaVersion >= 2 ? project.Sources : null;
        Moments = project.SchemaVersion >= 2 ? null : project.Sources.Screen.Moments;
        MediaSources = project.MediaSources;
        OverlaySources = project.OverlaySources;
        Timeline = project.Timeline;
        Plan = project.Plan;
        Canvas = project.Canvas;
        Screen = project.Screen;
        Camera = project.Camera;
        Scenes = project.Scenes;
        Zooms = project.Zooms;
        Edits = project.Edits;
        Audio = project.Audio;
        Overlays = project.Overlays;
        Captions = project.Captions;
        Highlights = project.Highlights;
    }

    public int SchemaVersion { get; }

    /// <summary>The project's own sources, kept only for a timeline project. A single-source project leaves them to the store, except its <see cref="Moments"/>.</summary>
    public StudioSources? Sources { get; }

    /// <summary>
    /// A single recording's marks, which Clear all marks takes out. A timeline keeps its marks in
    /// <see cref="Sources"/> and <see cref="MediaSources"/>, so this is null for one.
    /// </summary>
    public double?[]? Moments { get; }

    public StudioMediaSource[]? MediaSources { get; }

    /// <summary>The images and videos image and video annotations name. Saved and undone with them.</summary>
    public StudioOverlaySource[]? OverlaySources { get; }

    public StudioTimeline? Timeline { get; }

    /// <summary>The project's plan, or null for an unplanned project.</summary>
    public StudioPlan? Plan { get; }

    public StudioCanvas Canvas { get; }

    public StudioScreenStyle Screen { get; }

    public StudioCameraStyle Camera { get; }

    public StudioScene[] Scenes { get; }

    public StudioZoom[] Zooms { get; }

    public StudioEdits Edits { get; }

    public StudioAudio Audio { get; }

    public StudioOverlays Overlays { get; }

    public StudioCaptions Captions { get; }

    /// <summary>The project's highlights (section 20), or null for none.</summary>
    public StudioProjectHighlight[]? Highlights { get; }

    public static StudioEditableState From(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return new StudioEditableState(project);
    }

    /// <summary>Returns <paramref name="project"/> with its editable parts replaced by these.</summary>
    public StudioProject ApplyTo(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project with
        {
            SchemaVersion = SchemaVersion,
            Sources = Sources ?? WithMoments(project.Sources),
            MediaSources = MediaSources,
            OverlaySources = OverlaySources,
            Timeline = Timeline,
            Plan = Plan,
            Canvas = Canvas,
            Screen = Screen,
            Camera = Camera,
            Scenes = Scenes,
            Zooms = Zooms,
            Edits = Edits,
            Audio = Audio,
            Overlays = Overlays,
            Captions = Captions,
            Highlights = Highlights,
        };
    }

    private StudioSources WithMoments(StudioSources sources) => ReferenceEquals(sources.Screen.Moments, Moments)
        ? sources
        : sources with { Screen = sources.Screen with { Moments = Moments } };

    /// <summary>
    /// True when both describe the same composition. The project records compare their arrays by
    /// reference, so equal content in different arrays needs this instead of <c>==</c>.
    /// </summary>
    public bool ContentEquals(StudioEditableState? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (SchemaVersion != other.SchemaVersion)
        {
            return false;
        }

        // Cheap and sufficient when nothing was replaced. It is never true for different content.
        if (Sources == other.Sources
            && ReferenceEquals(Moments, other.Moments)
            && ReferenceEquals(MediaSources, other.MediaSources)
            && ReferenceEquals(OverlaySources, other.OverlaySources)
            && Timeline == other.Timeline
            && ReferenceEquals(Plan, other.Plan)
            && Canvas == other.Canvas
            && Screen == other.Screen
            && Camera == other.Camera
            && ReferenceEquals(Scenes, other.Scenes)
            && ReferenceEquals(Zooms, other.Zooms)
            && Edits == other.Edits
            && Audio == other.Audio
            && Overlays == other.Overlays
            && Captions == other.Captions
            && ReferenceEquals(Highlights, other.Highlights))
        {
            return true;
        }

        return string.Equals(ComparisonText, other.ComparisonText, StringComparison.Ordinal);
    }

    // The shell has no valid timeline of its own, so this does not go through WriteProject, which
    // reads a timeline project back to check it.
    private string ComparisonText => _comparisonText ??=
        JsonSerializer.Serialize(ApplyTo(ComparisonShell), StudioJsonContext.Default.StudioProject);
}

/// <summary>
/// Where the canvas sits inside the preview control, and how to convert between the two. Both
/// spaces have their origin at the top left.
/// </summary>
public readonly record struct StudioEditorCanvasGeometry(StudioSize ViewSize, StudioSize CanvasSize, StudioFrameRect CanvasRectInView)
{
    /// <summary>Canvas pixels per unit of the view.</summary>
    public double CanvasPixelsPerViewUnit => CanvasRectInView.Width > 0 ? CanvasSize.Width / CanvasRectInView.Width : 1;

    /// <summary>The canvas point under a view point. False when the view point is outside the canvas.</summary>
    public bool TryGetCanvasPoint(double viewX, double viewY, out double canvasX, out double canvasY)
    {
        canvasX = 0;
        canvasY = 0;
        if (!(CanvasRectInView.Width > 0) || !(CanvasRectInView.Height > 0))
        {
            return false;
        }

        var x = (viewX - CanvasRectInView.X) / CanvasRectInView.Width * CanvasSize.Width;
        var y = (viewY - CanvasRectInView.Y) / CanvasRectInView.Height * CanvasSize.Height;
        if (!(x >= 0 && x <= CanvasSize.Width && y >= 0 && y <= CanvasSize.Height))
        {
            return false;
        }

        canvasX = x;
        canvasY = y;
        return true;
    }

    public (double X, double Y) GetViewPoint(double canvasX, double canvasY) => (
        CanvasRectInView.X + canvasX / Math.Max(1, CanvasSize.Width) * CanvasRectInView.Width,
        CanvasRectInView.Y + canvasY / Math.Max(1, CanvasSize.Height) * CanvasRectInView.Height);
}

/// <summary>What an edit to a zoom did.</summary>
/// <param name="Changed">Whether the project changed.</param>
/// <param name="Index">
/// Where the zoom is in <see cref="StudioProject.Zooms"/> now, or null when it is gone or there is
/// none. The list is kept in time order, so an edit can move a zoom.
/// </param>
public readonly record struct StudioZoomEditResult(bool Changed, int? Index);

/// <summary>
/// What the focus pad shows for a zoom. The pad stands for the part of the screen that can be
/// zoomed into, which is the screen crop, or the whole screen without one.
/// </summary>
/// <param name="AspectRatio">The pad's width divided by its height.</param>
/// <param name="Window">The part the zoom holds, from 0 to 1 across and down the pad.</param>
/// <param name="FocusX">Where the zoom looks, from 0 at the pad's left edge to 1 at its right.</param>
/// <param name="FocusY">Where the zoom looks, from 0 at the pad's top edge to 1 at its bottom.</param>
public readonly record struct StudioZoomPad(double AspectRatio, StudioFrameRect Window, double FocusX, double FocusY);

/// <summary>
/// What a press on a block of the zoom, cut, or speed lane takes hold of: the whole block, to
/// move it, or one of its ends, to change when it starts or stops.
/// </summary>
public enum StudioLaneBlockPart
{
    Body,
    Start,
    End,
}

/// <summary>
/// How one block of a lane whose blocks may overlap is drawn among the others. Blocks that
/// overlap, directly or through others between them, form a group that shows one label: the
/// selected block's when it is in the group, otherwise the one drawn on top. The others show only
/// their fill, so no words are painted over other words.
/// </summary>
/// <param name="Group">The first block of the group, in the order the blocks are given.</param>
/// <param name="Count">How many blocks are in the group: 1 when the block overlaps no other.</param>
/// <param name="ShowsLabel">Whether the block shows its mark and its words.</param>
public readonly record struct StudioLaneOverlap(int Group, int Count, bool ShowsLabel)
{
    public bool OverlapsOthers => Count > 1;
}

/// <summary>An edge of a crop.</summary>
public enum StudioCropEdge
{
    Left,
    Top,
    Right,
    Bottom,
}

/// <summary>
/// A crop as how much is cut off each edge, each a fraction of the frame. This is what the
/// inspector's four crop sliders show and change.
/// </summary>
public readonly record struct StudioCropInsets(double Left, double Top, double Right, double Bottom)
{
    /// <summary>The most two opposite edges can cut off together. A crop keeps 0.05 of the frame each way.</summary>
    public const double MaximumTotal = 0.95;

    public bool IsEmpty => Left == 0 && Top == 0 && Right == 0 && Bottom == 0;

    public double this[StudioCropEdge edge] => edge switch
    {
        StudioCropEdge.Left => Left,
        StudioCropEdge.Top => Top,
        StudioCropEdge.Right => Right,
        _ => Bottom,
    };

    /// <summary>The insets of a crop. A missing crop, or one that is not valid, cuts nothing off.</summary>
    public static StudioCropInsets From(StudioRect? crop) =>
        StudioCanvasMath.ValidCropOrNull(crop) is { } valid
            ? new StudioCropInsets(
                Tidy(valid.X),
                Tidy(valid.Y),
                Tidy(Math.Max(0, 1 - valid.X - valid.Width)),
                Tidy(Math.Max(0, 1 - valid.Y - valid.Height)))
            : default;

    /// <summary>
    /// These insets with one edge moved. The edge stops where it would leave less than 0.05 of the
    /// frame between it and the opposite edge. A value that is not a number changes nothing.
    /// </summary>
    public StudioCropInsets With(StudioCropEdge edge, double value)
    {
        if (!double.IsFinite(value))
        {
            return this;
        }

        return edge switch
        {
            StudioCropEdge.Left => this with { Left = Limit(value, Right) },
            StudioCropEdge.Top => this with { Top = Limit(value, Bottom) },
            StudioCropEdge.Right => this with { Right = Limit(value, Left) },
            _ => this with { Bottom = Limit(value, Top) },
        };
    }

    /// <summary>The crop rectangle, as x, y, width and height. Null when nothing is cut off.</summary>
    public (double X, double Y, double Width, double Height)? ToCrop() =>
        IsEmpty ? null : (Left, Top, Tidy(1 - Left - Right), Tidy(1 - Top - Bottom));

    private static double Limit(double value, double opposite) =>
        Tidy(Math.Max(0, Math.Min(value, MaximumTotal - opposite)));

    // Sums of fractions such as 1 - 0.07 - 0.2 carry binary noise. Six decimals is finer than a
    // pixel of any recording and keeps the stored numbers, and what is read back from them, plain.
    private static double Tidy(double value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);
}

/// <summary>
/// The Studio editor's state and every edit it can make, with undo. It has no UI or media types in
/// it so it can be unit tested. Not thread-safe: use it from one thread.
/// <para>
/// The layout controls change the current scene, which is the one the playhead is in. The owner
/// says where the playhead is with <see cref="SceneTime"/>. The stored scenes are kept as section
/// 6.1 of the project format reads them: in time order, each with a start of its own, the first at 0.
/// </para>
/// </summary>
public sealed partial class StudioEditorModel
{
    public const double MinimumDuration = 0.1;

    /// <summary>The shortest zoom the editor makes, in seconds. It is also the shortest suggestion (section 8).</summary>
    public const double MinimumZoomDuration = 0.3;

    /// <summary>How long a zoom is when it is added, in seconds, where there is room for it.</summary>
    public const double NewZoomDuration = 3;

    public const int MaximumUndoDepth = 100;

    private readonly List<StudioEditableState> _undoStack = [];
    private readonly List<StudioEditableState> _redoStack = [];
    private StudioEditableState? _groupedSnapshot;
    private StudioEditableState? _exportedState;
    private string? _selectedClipId;
    private StudioProject? _projection;
    private StudioProject? _projectionOf;
    private string? _projectionClipId;
    private StudioTimelineMap? _map;
    private StudioProject? _mapOf;

    public StudioEditorModel(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        Manifest = project;
        if (project.SchemaVersion >= 2)
        {
            // Fail here, once, so every later read of the timeline can rely on a valid one. A
            // plan with nothing recorded yet has no timeline to read.
            if (!IsPlanOnlyProject(project))
            {
                _ = TimelineMap;
            }
        }
        else
        {
            if (Project.Scenes is not { Length: > 0 })
            {
                Project = Project with
                {
                    Scenes = [new StudioScene { Start = 0, Layout = HasCamera ? StudioLayout.Bubble : StudioLayout.Screen }],
                };
            }

            Project = Project with
            {
                Scenes = NormalizeStoredScenes(Project.Scenes, SourceDuration),
                Zooms = SortStoredZooms(Project.Zooms),
                Edits = ClampedEdits(
                    Project.Edits with
                    {
                        Cuts = NormalizeStoredCuts(Project.Edits.Cuts, SourceDuration),
                        Speed = NormalizeStoredSpeed(Project.Edits.Speed, SourceDuration, keepingNormalRate: true),
                    },
                    Project.Edits.TrimStart,
                    Project.Edits.TrimEnd),
            };
        }

        _exportedState = project.Exports is { Length: > 0 } ? EditableState : null;
    }

    // The project and the timeline

    /// <summary>
    /// The whole project: for a timeline, every clip and the registry of sources. This is what is
    /// saved, exported, and handed to agents.
    /// </summary>
    public StudioProject Manifest { get; private set; }

    /// <summary>
    /// The project the inspectors and lanes edit: the manifest itself for a single recording, and
    /// for a timeline the selected clip in its own source time. Writing it puts the changes back
    /// into the manifest, so a selected clip is never mistaken for the whole project.
    /// </summary>
    public StudioProject Project
    {
        get
        {
            if (Manifest.SchemaVersion < 2)
            {
                return Manifest;
            }

            if (IsPlanOnly)
            {
                if (!ReferenceEquals(_projectionOf, Manifest) || _projectionClipId is not null)
                {
                    _projection = PlanOnlyProjection(Manifest);
                    _projectionOf = Manifest;
                    _projectionClipId = null;
                }

                return _projection!;
            }

            var id = SelectedClip!.Id;
            if (!ReferenceEquals(_projectionOf, Manifest) || _projectionClipId != id)
            {
                _projection = StudioTimelineProjection.ProjectForClip(Manifest, id);
                _projectionOf = Manifest;
                _projectionClipId = id;
            }

            return _projection!;
        }

        private set => Manifest = ComposeManifest(value);
    }

    public StudioEditableState EditableState => StudioEditableState.From(Manifest);

    public bool IsTimeline => Manifest.SchemaVersion >= 2;

    /// <summary>Whether the project has a plan of segments to record.</summary>
    public bool IsPlanned => Manifest.Plan is not null;

    /// <summary>
    /// A plan with nothing on its timeline yet. It has no preview, lanes or export until a take
    /// lands, and <see cref="Project"/> is then an empty stand-in that only carries the canvas.
    /// </summary>
    public bool IsPlanOnly => IsPlanOnlyProject(Manifest);

    internal static bool IsPlanOnlyProject(StudioProject project) =>
        project.SchemaVersion >= 2 && project.Plan is not null && project.Timeline is not { Clips.Length: > 0 };

    private static StudioProject PlanOnlyProjection(StudioProject manifest) => manifest with
    {
        SchemaVersion = 1,
        MediaSources = null,
        Timeline = null,
        Plan = null,
        Highlights = null,
        Scenes = [new StudioScene { Start = 0, Layout = StudioLayout.Screen }],
        Zooms = [],
        Edits = new StudioEdits(),
        Audio = new StudioAudio(),
        Overlays = new StudioOverlays(),
        Captions = new StudioCaptions(),
    };

    /// <summary>The clip the inspectors are editing. Null for a single recording.</summary>
    public StudioTimelineClip? SelectedClip =>
        IsTimeline && Manifest.Timeline is { Clips.Length: > 0 } timeline
            ? timeline.Clips.FirstOrDefault(clip => clip.Id == _selectedClipId) ?? timeline.Clips[0]
            : null;

    public string? SelectedClipId => SelectedClip?.Id;

    /// <summary>Where each clip sits in project time. Null for a single recording.</summary>
    public StudioTimelineMap? TimelineMap
    {
        get
        {
            if (!IsTimeline || IsPlanOnly)
            {
                return null;
            }

            if (!ReferenceEquals(_mapOf, Manifest))
            {
                _map = StudioTimelineProjection.Map(Manifest);
                _mapOf = Manifest;
            }

            return _map;
        }
    }

    /// <summary>The length of the project on its own timeline, with cuts, speed and joins applied.</summary>
    public double ProjectDuration => TimelineMap?.Duration ?? OutputDuration;

    /// <summary>Whether the selected clip is a flat video: no camera or click layers of its own.</summary>
    public bool IsFlatClip =>
        SelectedClip is { } clip
        && Manifest.MediaSources?.FirstOrDefault(source => source.Id == clip.SourceId)?.Kind == StudioMediaSourceKind.FlatVideo;

    /// <summary>
    /// Selects the clip the inspectors edit. A selection is not an edit, so it is not in the undo
    /// history. False when the clip is unknown or already selected.
    /// </summary>
    public bool SelectClip(string clipId)
    {
        if (!IsTimeline
            || string.Equals(SelectedClipId, clipId, StringComparison.Ordinal)
            || Manifest.Timeline?.Clips.All(clip => clip.Id != clipId) != false)
        {
            return false;
        }

        _typingInAnnotation = null;
        _choosingColorInAnnotation = null;
        _selectedClipId = clipId;
        return true;
    }

    /// <summary>Where a time on the project timeline is: the clip, and the time in its recording.</summary>
    public StudioTimelinePosition? GetSourcePosition(double projectTime, string? preferredClipId = null) =>
        TimelineMap?.SourcePositionAt(projectTime, preferredClipId);

    /// <summary>The project time of a source time in the selected clip.</summary>
    public double GetProjectTime(double sourceTime) =>
        SelectedClipId is { } id && TimelineMap?.ProjectTimeFor(id, sourceTime) is { } time ? time : GetOutputTime(sourceTime);

    // The selected clip's own state goes back into the clip it came from. The canvas belongs to
    // the project, so it is written to the root.
    private StudioProject ComposeManifest(StudioProject local)
    {
        if (Manifest.SchemaVersion < 2)
        {
            return local;
        }

        var current = Project;
        if (ReferenceEquals(local, current))
        {
            return Manifest;
        }

        if (IsPlanOnly)
        {
            return local.Canvas == current.Canvas ? Manifest : Manifest with { Canvas = local.Canvas };
        }

        var clip = SelectedClip!;
        var updated = clip with
        {
            Screen = local.Screen != current.Screen ? local.Screen : clip.Screen,
            Camera = local.Camera != current.Camera ? local.Camera : clip.Camera,
            Scenes = ReferenceEquals(local.Scenes, current.Scenes) ? clip.Scenes : local.Scenes,
            Zooms = ReferenceEquals(local.Zooms, current.Zooms) ? clip.Zooms : local.Zooms,
            Edits = local.Edits != current.Edits ? local.Edits : clip.Edits,
            Audio = local.Audio != current.Audio ? local.Audio : clip.Audio,
            Overlays = local.Overlays != current.Overlays ? local.Overlays : clip.Overlays,
            Captions = local.Captions != current.Captions ? local.Captions : clip.Captions,
        };
        var timeline = Manifest.Timeline!;
        return Manifest with
        {
            Canvas = local.Canvas,
            OverlaySources = local.OverlaySources != current.OverlaySources ? local.OverlaySources : Manifest.OverlaySources,
            Timeline = updated == clip
                ? timeline
                : timeline with { Clips = timeline.Clips.Select(item => item.Id == clip.Id ? updated : item).ToArray() },
        };
    }

    // State

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>
    /// Forgets every undo and redo step. Used after a change that cannot be undone, such as deleting a
    /// take's media, so no step can bring back a project whose files are gone.
    /// </summary>
    public void ClearHistory()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _groupedSnapshot = null;
    }

    public bool IsGroupingEdits => _groupedSnapshot is not null;

    public bool HasCamera => Project.Sources.Camera is not null;

    public bool HasNeverExported => Project.Exports is not { Length: > 0 };

    /// <summary>
    /// True when the composition differs from what was last exported, or nothing was exported yet.
    /// A project reopened after an export counts as unchanged until it is edited. Editing the plan's
    /// notes and titles changes nothing a video shows, so it does not count.
    /// </summary>
    public bool HasUnexportedChanges =>
        _exportedState is null
        || !_exportedState.ContentEquals(StudioEditableState.From(
            Manifest with { Plan = _exportedState.Plan, Highlights = _exportedState.Highlights }));

    /// <summary>The scene the playhead is in.</summary>
    public StudioScene CurrentScene => Project.Scenes[CurrentSceneIndex];

    /// <summary>
    /// The layout the current scene is drawn with once it has been entered: a project without a
    /// camera always shows the screen alone.
    /// </summary>
    public StudioLayout EffectiveLayout => HasCamera ? CurrentScene.Layout : StudioLayout.Screen;

    /// <summary>
    /// The look of this project as a style, for Save current as style: the selected clip's screen,
    /// camera and click rings, and the captions that are drawn (a finished caption track's, when it is
    /// the one in use). An image background becomes the colors under it, because the image is a file
    /// of this project.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "WFO2000", Justification = "A snapshot of the current editable project; caching would retain stale styles.")]
    public StudioStyle CurrentStyle => StudioStyle.FromProject(Project, EditingCaptionOverlay);

    // Time

    public double SourceDuration => Math.Max(0, Project.Sources.Screen.Duration);

    public double FrameDuration
    {
        get
        {
            var frameRate = Project.Sources.Screen.FrameRate;
            return double.IsFinite(frameRate) && frameRate > 0 ? 1 / frameRate : 1.0 / 30;
        }
    }

    /// <summary>
    /// One frame of the project: what a timeline steps by, at the frame rate the project's own
    /// canvas has rather than the selected recording's.
    /// </summary>
    public double ProjectFrameDuration
    {
        get
        {
            var frameRate = Manifest.Sources.Screen.FrameRate;
            return double.IsFinite(frameRate) && frameRate > 0 ? 1 / frameRate : FrameDuration;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "WFO2000", Justification = "The map must reflect the current edits and source duration, not a cached project.")]
    public StudioTimeMap TimeMap => new(SourceDuration, Project.Edits);

    public double OutputDuration => TimeMap.OutputDuration;

    public double TrimStart => Clamp(Project.Edits.TrimStart, TrimBounds.Start, TrimBounds.End);

    public double TrimEnd => Clamp(Project.Edits.TrimEnd ?? TrimBounds.End, TrimStart, TrimBounds.End);

    /// <summary>
    /// The source times a trim can be set between: the whole recording, or the part of it a
    /// timeline clip uses.
    /// </summary>
    public (double Start, double End) TrimBounds =>
        SelectedClip is { } clip
            ? (Math.Max(0, clip.SourceStart), Math.Min(SourceDuration, clip.SourceEnd))
            : (0, SourceDuration);

    public double GetSourceTime(double outputTime) => TimeMap.OutputToSource(outputTime);

    public double GetOutputTime(double sourceTime) => TimeMap.SourceToOutput(sourceTime);

    public double ClampSourceTime(double sourceTime) =>
        double.IsFinite(sourceTime) ? Clamp(sourceTime, 0, SourceDuration) : 0;

    /// <summary>
    /// Where the playhead can be: anywhere in the recording, or for a timeline clip only in the
    /// part of the recording the clip uses.
    /// </summary>
    public double ClampPlayhead(double sourceTime)
    {
        var time = ClampSourceTime(sourceTime);
        return IsTimeline ? Clamp(time, TrimBounds.Start, TrimBounds.End) : time;
    }

    /// <summary>
    /// Where playback starts when Play is pressed at <paramref name="sourceTime"/>: the same spot,
    /// the end of the cut it is in, or the start of the video when the playhead is outside what
    /// the video shows or already at its end.
    /// </summary>
    public double GetPlaybackStart(double sourceTime)
    {
        var time = ClampSourceTime(sourceTime);
        if (time < PlaybackStart || time >= PlaybackEnd - FrameDuration / 2)
        {
            return PlaybackStart;
        }

        return GetCutSkipTarget(time) ?? time;
    }

    /// <summary>Whether a playing preview has reached the end of the video and should stop.</summary>
    public bool IsAtPlaybackEnd(double sourceTime) => sourceTime >= PlaybackEnd - 1e-6;

    /// <summary>Formats seconds as minutes, seconds and tenths, such as <c>1:02.5</c>.</summary>
    public static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds))
        {
            return "0:00.0";
        }

        var tenths = (long)Math.Floor(Math.Min(Math.Max(0, seconds), 359_999) * 10);
        return string.Create(CultureInfo.InvariantCulture, $"{tenths / 600}:{tenths / 10 % 60:00}.{tenths % 10}");
    }

    // Undo

    /// <summary>Starts a gesture. Every edit until <see cref="CommitEditingGroup"/> becomes one undo step.</summary>
    public void BeginEditingGroup() => _groupedSnapshot ??= EditableState;

    public void CommitEditingGroup()
    {
        if (_groupedSnapshot is not { } snapshot)
        {
            return;
        }

        _groupedSnapshot = null;
        PushUndo(snapshot);
    }

    /// <summary>Puts the composition back to <paramref name="state"/>, as one step that can be undone.</summary>
    public void RestoreEditableState(StudioEditableState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _typingInAnnotation = null;
        _choosingColorInAnnotation = null;
        CommitEditingGroup();
        if (state.ContentEquals(EditableState))
        {
            return;
        }

        var current = EditableState;
        Manifest = state.ApplyTo(Manifest);
        PushUndo(current);
    }

    public void CancelEditingGroup()
    {
        if (_groupedSnapshot is not { } snapshot)
        {
            return;
        }

        _groupedSnapshot = null;
        Manifest = snapshot.ApplyTo(Manifest);
    }

    /// <summary>
    /// Takes back the last step. In the middle of a gesture, what the gesture has done so far is
    /// the step that is taken back, and the gesture goes on: whatever it does next is one step
    /// again, and not a step for every move of the pointer.
    /// </summary>
    public void Undo()
    {
        _typingInAnnotation = null;
        _choosingColorInAnnotation = null;
        var wasGrouping = IsGroupingEdits;
        CommitEditingGroup();
        if (_undoStack.Count > 0)
        {
            var previous = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            _redoStack.Add(EditableState);
            Manifest = previous.ApplyTo(Manifest);
        }

        if (wasGrouping)
        {
            BeginEditingGroup();
        }
    }

    /// <summary>
    /// Does the step that was last taken back again. A gesture goes on afterwards, as it does
    /// after <see cref="Undo"/>.
    /// </summary>
    public void Redo()
    {
        _typingInAnnotation = null;
        _choosingColorInAnnotation = null;
        var wasGrouping = IsGroupingEdits;
        CommitEditingGroup();
        if (_redoStack.Count > 0)
        {
            var next = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            _undoStack.Add(EditableState);
            Manifest = next.ApplyTo(Manifest);
        }

        if (wasGrouping)
        {
            BeginEditingGroup();
        }
    }

    // Layout and canvas

    /// <summary>Sets the layout of the current scene. Layouts that need a camera are ignored without one.</summary>
    public void SetLayout(StudioLayout layout)
    {
        // Without a camera the screen is always shown alone, so no choice changes what is drawn.
        if (!HasCamera)
        {
            return;
        }

        MutateScene(scene => scene with { Layout = layout });
    }

    public void SetCanvasAspect(StudioCanvasAspect aspect) =>
        Mutate(project => project with { Canvas = project.Canvas with { Aspect = aspect } });

    public void SetCanvasSize(StudioCanvasDimensions? size)
    {
        size?.Validate();
        Mutate(project => project with { Canvas = project.Canvas with { Size = size, Aspect = StudioCanvasAspect.Auto } });
    }

    public void SetCanvasPadding(double padding)
    {
        if (double.IsFinite(padding))
        {
            Mutate(project => project with { Canvas = project.Canvas with { Padding = Clamp(padding, 0, 0.4) } });
        }
    }

    /// <summary>Colors are <c>#RRGGBB</c>; anything else keeps the color that was there.</summary>
    public void SetBackground(
        StudioBackgroundStyle style,
        string? preset,
        string primary,
        string? secondary = null,
        string? image = null,
        double? gradientDirectionDegrees = null)
    {
        var current = Project.Canvas.Background;
        var newPrimary = NormalizeHex(primary) ?? current.Primary;
        var newSecondary = secondary is null ? null : NormalizeHex(secondary) ?? current.Secondary ?? newPrimary;
        var newImage = image is not null && IsPlainFileName(image) ? image : null;
        var newGradientDirectionDegrees = gradientDirectionDegrees is { } degrees && double.IsFinite(degrees)
            ? Math.Clamp(degrees, 0, 360)
            : current.GradientDirectionDegrees;
        Mutate(project => project with
        {
            Canvas = project.Canvas with
            {
                Background = project.Canvas.Background with
                {
                    Style = style,
                    Preset = preset,
                    Primary = newPrimary,
                    Secondary = newSecondary,
                    GradientDirectionDegrees = newGradientDirectionDegrees,
                    Image = newImage,
                },
            },
        });
    }

    // Screen and camera

    public void SetScreenCornerRadius(double value)
    {
        if (double.IsFinite(value))
        {
            Mutate(project => project with { Screen = project.Screen with { CornerRadius = Clamp(value, 0, 0.2) } });
        }
    }

    public void SetScreenShadow(double value)
    {
        if (double.IsFinite(value))
        {
            Mutate(project => project with { Screen = project.Screen with { Shadow = Clamp(value, 0, 1) } });
        }
    }

    public void SetCameraShape(StudioCameraShape shape) =>
        Mutate(project => project with { Camera = project.Camera with { Shape = shape } });

    public void SetCameraCornerRadius(double value)
    {
        if (double.IsFinite(value))
        {
            Mutate(project => project with { Camera = project.Camera with { CornerRadius = Clamp(value, 0, 0.5) } });
        }
    }

    public void SetCameraMirror(bool isMirrored) =>
        Mutate(project => project with { Camera = project.Camera with { Mirror = isMirrored } });

    /// <summary>
    /// Sets what happens to everything in the camera picture that is not a person: kept, blurred
    /// or taken away.
    /// </summary>
    public void SetCameraCutout(StudioCameraCutout cutout) =>
        Mutate(project => project with { Camera = project.Camera with { Cutout = cutout } });

    public void SetCameraBorderWidth(double value)
    {
        if (double.IsFinite(value))
        {
            Mutate(project => project with { Camera = project.Camera with { BorderWidth = Clamp(value, 0, 0.02) } });
        }
    }

    public void SetCameraBorderColor(string value)
    {
        if (NormalizeHex(value) is { } color)
        {
            Mutate(project => project with { Camera = project.Camera with { BorderColor = color } });
        }
    }

    public void SetCameraShadow(double value)
    {
        if (double.IsFinite(value))
        {
            Mutate(project => project with { Camera = project.Camera with { Shadow = Clamp(value, 0, 1) } });
        }
    }

    /// <summary>
    /// Shows only part of the screen. A rectangle that is not a valid crop (section 3 of the project
    /// format) is made one: its size is brought to between 0.05 and 1 first, and then it is moved
    /// back inside the frame. Null removes the crop. A rectangle with a member that is not a number
    /// is ignored.
    /// </summary>
    public void SetScreenCrop(StudioRect? crop)
    {
        if (crop is null || IsFinite(crop))
        {
            Mutate(project => project with { Screen = project.Screen with { Crop = crop is null ? null : ClampCrop(crop) } });
        }
    }

    public void ClearScreenCrop() => SetScreenCrop(null);

    /// <summary>Shows only part of the camera picture. The same rules as <see cref="SetScreenCrop"/>.</summary>
    public void SetCameraCrop(StudioRect? crop)
    {
        if (crop is null || IsFinite(crop))
        {
            Mutate(project => project with { Camera = project.Camera with { Crop = crop is null ? null : ClampCrop(crop) } });
        }
    }

    public void ClearCameraCrop() => SetCameraCrop(null);

    /// <summary>How much the screen crop cuts off each edge.</summary>
    public StudioCropInsets ScreenCropInsets => StudioCropInsets.From(Project.Screen.Crop);

    /// <summary>How much the camera crop cuts off each edge.</summary>
    public StudioCropInsets CameraCropInsets => StudioCropInsets.From(Project.Camera.Crop);

    /// <summary>
    /// Moves one edge of the screen crop to cut off <paramref name="value"/> of the frame. With
    /// nothing cut off any edge, the crop is removed. An edge that is put where it is leaves the
    /// crop as it is stored: a window hands a slider's value back when it has only shown it,
    /// and a crop that was not written by this editor would be rewritten by that.
    /// </summary>
    public void SetScreenCropInset(StudioCropEdge edge, double value)
    {
        var insets = ScreenCropInsets;
        var moved = insets.With(edge, value);
        if (moved != insets)
        {
            SetScreenCrop(WithInsets(Project.Screen.Crop, moved));
        }
    }

    /// <summary>Moves one edge of the camera crop. The same rules as <see cref="SetScreenCropInset"/>.</summary>
    public void SetCameraCropInset(StudioCropEdge edge, double value)
    {
        var insets = CameraCropInsets;
        var moved = insets.With(edge, value);
        if (moved != insets)
        {
            SetCameraCrop(WithInsets(Project.Camera.Crop, moved));
        }
    }

    public void SetCameraBubbleSize(double value)
    {
        if (double.IsFinite(value))
        {
            MutateScene(scene => scene with { Bubble = scene.Bubble with { Size = Clamp(value, 0.08, 0.6) } });
        }
    }

    /// <summary>Snaps the bubble to a corner, clearing any offset from dragging.</summary>
    public void SetCameraAnchor(StudioAnchor anchor) =>
        MutateScene(scene => scene with { Bubble = scene.Bubble with { Anchor = anchor, OffsetX = 0, OffsetY = 0 } });

    public void SetCameraBubbleOffsets(double x, double y) =>
        MutateScene(scene => scene with
        {
            Bubble = scene.Bubble with
            {
                OffsetX = double.IsFinite(x) ? Clamp(x, -1, 1) : 0,
                OffsetY = double.IsFinite(y) ? Clamp(y, -1, 1) : 0,
            },
        });

    public void SetSideBySide(StudioCameraSide cameraSide, double fraction)
    {
        if (double.IsFinite(fraction))
        {
            MutateScene(scene => scene with
            {
                Split = scene.Split with { CameraSide = cameraSide, CameraFraction = Clamp(fraction, 0.15, 0.6) },
            });
        }
    }

    // Bubble dragging

    /// <summary>
    /// Moves the camera bubble so its top-left corner is at the given point in canvas pixels, kept
    /// on the canvas. This inverts section 6.3 of the format spec: the bubble is anchored to the
    /// corner nearest its center and the rest becomes the offset.
    /// </summary>
    public void MoveBubbleTopLeft(double x, double y, double canvasWidth, double canvasHeight)
    {
        if (!HasCamera || !(canvasWidth > 0) || !(canvasHeight > 0) || !double.IsFinite(x) || !double.IsFinite(y))
        {
            return;
        }

        var sceneIndex = CurrentSceneIndex;
        if (GetBubbleRect(Project, sceneIndex, canvasWidth, canvasHeight) is not { } size)
        {
            return;
        }

        var left = Clamp(x, 0, Math.Max(0, canvasWidth - size.Width));
        var top = Clamp(y, 0, Math.Max(0, canvasHeight - size.Height));
        var isLeft = left + size.Width / 2 < canvasWidth / 2;
        var isTop = top + size.Height / 2 < canvasHeight / 2;
        var anchor = isTop
            ? (isLeft ? StudioAnchor.TopLeft : StudioAnchor.TopRight)
            : (isLeft ? StudioAnchor.BottomLeft : StudioAnchor.BottomRight);

        var anchored = WithScene(Project, sceneIndex, scene => scene with
        {
            Bubble = scene.Bubble with { Anchor = anchor, OffsetX = 0, OffsetY = 0 },
        });
        if (GetBubbleRect(anchored, sceneIndex, canvasWidth, canvasHeight) is not { } origin)
        {
            return;
        }

        MutateScene(scene => scene with
        {
            Bubble = scene.Bubble with
            {
                Anchor = anchor,
                OffsetX = (left - origin.X) / canvasWidth,
                OffsetY = (top - origin.Y) / canvasHeight,
            },
        });
    }

    public void MoveBubbleCenter(double x, double y, double canvasWidth, double canvasHeight)
    {
        if (HasCamera && canvasWidth > 0 && canvasHeight > 0 && GetBubbleRect(Project, CurrentSceneIndex, canvasWidth, canvasHeight) is { } size)
        {
            MoveBubbleTopLeft(x - size.Width / 2, y - size.Height / 2, canvasWidth, canvasHeight);
        }
    }

    /// <summary>
    /// The rectangle the current scene's bubble has at rest on a canvas of the given size,
    /// whatever its layout is.
    /// </summary>
    public StudioFrameRect? GetBubbleRect(double canvasWidth, double canvasHeight) =>
        canvasWidth > 0 && canvasHeight > 0 ? GetBubbleRect(Project, CurrentSceneIndex, canvasWidth, canvasHeight) : null;

    // Zooms
    //
    // The stored list is kept in time order and is never null, so a zoom's index identifies it
    // between two edits. Every edit that can move or remove a zoom says where it is afterwards.

    /// <summary>
    /// The zoom that contains <paramref name="sourceTime"/>, or null. A zoom contains its start
    /// and not its end, as in the layout.
    /// </summary>
    public int? GetZoomIndexAt(double sourceTime)
    {
        var zooms = Project.Zooms;
        for (var i = 0; i < zooms.Length; i++)
        {
            if (zooms[i].Start <= sourceTime && sourceTime < zooms[i].End)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// Adds a zoom that starts at <paramref name="sourceTime"/> and lasts
    /// <see cref="NewZoomDuration"/>, or until the next zoom or the end of the recording when that
    /// comes sooner. It looks at where the pointer is at that time, or at the center when the
    /// recording has no cursor samples.
    /// </summary>
    /// <returns>
    /// The new zoom's index. Unchanged with the index of the zoom that is already there, and
    /// unchanged with no index when there is no room for <see cref="MinimumZoomDuration"/>.
    /// </returns>
    public StudioZoomEditResult AddZoom(double sourceTime, StudioEvents? events)
    {
        if (!double.IsFinite(sourceTime))
        {
            return new StudioZoomEditResult(false, null);
        }

        var start = Clamp(sourceTime, 0, SourceDuration);
        if (GetZoomIndexAt(start) is { } existing)
        {
            return new StudioZoomEditResult(false, existing);
        }

        if (!TryGetNewZoomPlace(start, out var index, out var end))
        {
            return new StudioZoomEditResult(false, null);
        }

        // The same smoothing as a zoom that follows the pointer, taken once and kept as a point.
        var cursor = StudioPreparedCursorSamples.For(events);
        var (focusX, focusY) = cursor.Count > 0 ? cursor.MeanInCenteredSecond(start) : (0.5, 0.5);
        var added = new StudioZoom
        {
            Start = start,
            End = end,
            Focus = new StudioZoomFocus { X = Clamp(focusX, 0, 1), Y = Clamp(focusY, 0, 1) },
        };
        var zooms = Project.Zooms;
        StudioZoom[] updated = [.. zooms[..index], added, .. zooms[index..]];
        Mutate(project => project with { Zooms = updated });
        return new StudioZoomEditResult(true, index);
    }

    /// <summary>
    /// Whether <see cref="AddZoom"/> at this time has a zoom to answer with: a new one, or the one
    /// that is already there. False where less than <see cref="MinimumZoomDuration"/> fits.
    /// </summary>
    public bool CanAddZoom(double sourceTime)
    {
        if (!double.IsFinite(sourceTime))
        {
            return false;
        }

        var start = Clamp(sourceTime, 0, SourceDuration);
        return GetZoomIndexAt(start) is not null || TryGetNewZoomPlace(start, out _, out _);
    }

    public StudioZoomEditResult RemoveZoom(int index)
    {
        if (!TryGetZoom(index, out _))
        {
            return new StudioZoomEditResult(false, null);
        }

        var zooms = Project.Zooms;
        StudioZoom[] updated = [.. zooms[..index], .. zooms[(index + 1)..]];
        Mutate(project => project with { Zooms = updated });
        return new StudioZoomEditResult(true, null);
    }

    /// <summary>
    /// Moves a zoom's start. It stays at or after the end of the zoom before it, and at least
    /// <see cref="MinimumZoomDuration"/> before its own end. Moved up against the zoom before it,
    /// it takes exactly that zoom's end, which is what chains the two (section 6.8).
    /// </summary>
    public StudioZoomEditResult SetZoomStart(int index, double sourceTime) =>
        RetimeZoom(index, StudioLaneBlockPart.Start, sourceTime);

    /// <summary>
    /// Moves a zoom's end. It stays at least <see cref="MinimumZoomDuration"/> after its own start,
    /// and at or before the start of the next zoom and the end of the recording. Moved up against
    /// the next zoom, it takes exactly that zoom's start.
    /// </summary>
    public StudioZoomEditResult SetZoomEnd(int index, double sourceTime) =>
        RetimeZoom(index, StudioLaneBlockPart.End, sourceTime);

    public StudioZoomEditResult SetZoomScale(int index, double value) =>
        EditZoom(index, double.IsFinite(value), zoom => zoom with { Scale = Clamp(value, 1, 5) });

    public StudioZoomEditResult SetZoomFocusMode(int index, StudioZoomFocusMode mode) =>
        EditZoom(index, true, zoom => zoom with { Focus = zoom.Focus with { Mode = mode } });

    /// <summary>Where a zoom looks, as a point in the screen frame from 0 to 1.</summary>
    public StudioZoomEditResult SetZoomFocusPoint(int index, double x, double y) =>
        EditZoom(index, double.IsFinite(x) && double.IsFinite(y), zoom => zoom with
        {
            Focus = zoom.Focus with { X = Clamp(x, 0, 1), Y = Clamp(y, 0, 1) },
        });

    public StudioZoomEditResult SetZoomEaseIn(int index, double seconds) =>
        EditZoom(index, double.IsFinite(seconds), zoom => zoom with { EaseIn = Clamp(seconds, 0, 3) });

    public StudioZoomEditResult SetZoomEaseOut(int index, double seconds) =>
        EditZoom(index, double.IsFinite(seconds), zoom => zoom with { EaseOut = Clamp(seconds, 0, 3) });

    /// <summary>
    /// Moves a whole zoom so it starts at <paramref name="sourceTime"/>, keeping its length. It
    /// stays between the zoom before it and the zoom after it, or the ends of the recording. Moved
    /// up against a neighbour it takes exactly the neighbour's number, which chains the two.
    /// </summary>
    public StudioZoomEditResult MoveZoom(int index, double sourceTime) =>
        RetimeZoom(index, StudioLaneBlockPart.Body, sourceTime);

    /// <summary>
    /// Where a range on a lane goes when one part of it is dragged to <paramref name="time"/>:
    /// the same bounds for the lane's transient draft and the committed edit. The range stays
    /// between <paramref name="earliest"/> and <paramref name="latestEnd"/>, a dragged end keeps
    /// the range at least <paramref name="minimum"/> long, and a moved range keeps its length.
    /// Where both limits on a dragged start cannot be kept, the neighbour before decides, since
    /// ranges never overlap. Moved up against a neighbour the range takes exactly the
    /// neighbour's number, which chains the two. Null when a moved range has no room between
    /// its neighbours, which only a file written elsewhere can leave.
    /// </summary>
    public static (double Start, double End)? RangeTiming(
        double start, double end, double earliest, double latestEnd, double minimum, StudioLaneBlockPart part, double time)
    {
        if (part == StudioLaneBlockPart.Start)
        {
            return (Math.Max(earliest, Math.Min(time, end - minimum)), end);
        }

        if (part == StudioLaneBlockPart.End)
        {
            return (start, Math.Min(Math.Max(time, start + minimum), latestEnd));
        }

        var length = end - start;
        double movedStart;
        double movedEnd;
        if (time <= earliest)
        {
            movedStart = earliest;
            movedEnd = Math.Min(earliest + length, latestEnd);
        }
        else if (time + length >= latestEnd)
        {
            movedEnd = latestEnd;
            movedStart = Math.Max(earliest, latestEnd - length);
        }
        else
        {
            movedStart = time;
            movedEnd = time + length;
        }

        return movedEnd > movedStart ? (movedStart, movedEnd) : null;
    }

    /// <summary>
    /// Where a zoom goes when one part of it is dragged on the lane to a source time. Null for a
    /// zoom or a time that is not there, and where the zoom has no room to move.
    /// </summary>
    public (double Start, double End)? ZoomTiming(int index, StudioLaneBlockPart part, double sourceTime)
    {
        var zooms = Project.Zooms;
        return NeighborTiming(index, zooms.Length, at => (zooms[at].Start, zooms[at].End), MinimumZoomDuration, part, sourceTime);
    }

    private StudioZoomEditResult RetimeZoom(int index, StudioLaneBlockPart part, double sourceTime)
    {
        if (!TryGetZoom(index, out var zoom))
        {
            return new StudioZoomEditResult(false, null);
        }

        return ZoomTiming(index, part, sourceTime) is { } timing
            ? ReplaceZoom(index, zoom with { Start = timing.Start, End = timing.End })
            : new StudioZoomEditResult(false, index);
    }

    // RangeTiming for one of a time-ordered list of ranges that never overlap, between the range
    // before it, or 0, and the range after it, or the end of the recording.
    private (double Start, double End)? NeighborTiming(
        int index, int count, Func<int, (double Start, double End)> range, double minimum, StudioLaneBlockPart part, double sourceTime)
    {
        if (index < 0 || index >= count || !double.IsFinite(sourceTime))
        {
            return null;
        }

        var (start, end) = range(index);
        var earliest = index > 0 ? range(index - 1).End : 0;
        var latestEnd = index + 1 < count ? range(index + 1).Start : SourceDuration;
        return RangeTiming(start, end, earliest, latestEnd, minimum, part, sourceTime);
    }

    /// <summary>
    /// The zoom after the selected one, for stepping through the zooms. With nothing selected, the
    /// zoom at <paramref name="sourceTime"/> or the first one after it. Null when there is none.
    /// </summary>
    public int? GetZoomIndexAfter(int? selectedIndex, double sourceTime)
    {
        var zooms = Project.Zooms;
        if (selectedIndex is { } selected && selected >= 0 && selected < zooms.Length)
        {
            return selected + 1 < zooms.Length ? selected + 1 : null;
        }

        var index = Array.FindIndex(zooms, zoom => zoom.End > sourceTime);
        return index >= 0 ? index : null;
    }

    /// <summary>
    /// The zoom before the selected one. With nothing selected, the zoom at
    /// <paramref name="sourceTime"/> or the last one before it. Null when there is none.
    /// </summary>
    public int? GetZoomIndexBefore(int? selectedIndex, double sourceTime)
    {
        var zooms = Project.Zooms;
        if (selectedIndex is { } selected && selected >= 0 && selected < zooms.Length)
        {
            return selected > 0 ? selected - 1 : null;
        }

        var index = Array.FindLastIndex(zooms, zoom => zoom.Start <= sourceTime);
        return index >= 0 ? index : null;
    }

    /// <summary>
    /// Where the zoom at <paramref name="index"/> of <paramref name="before"/> is in
    /// <paramref name="after"/>, for an edit that did not say, such as undo. When the two lists
    /// differ in that one zoom at most, it is that zoom, changed: the same place. Otherwise it is
    /// the zoom that shares the most time with it, and among equals the one nearest to where it
    /// was. Null when there was no such zoom, or none shares any time with it.
    /// </summary>
    public static int? FindZoomFollowing(IReadOnlyList<StudioZoom> before, int index, IReadOnlyList<StudioZoom> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (index < 0 || index >= before.Count)
        {
            return null;
        }

        if (before.Count == after.Count)
        {
            var othersAreTheSame = true;
            for (var i = 0; i < before.Count && othersAreTheSame; i++)
            {
                othersAreTheSame = i == index || before[i] == after[i];
            }

            if (othersAreTheSame)
            {
                return index;
            }
        }

        var zoom = before[index];
        int? best = null;
        var bestShared = 0.0;
        for (var i = 0; i < after.Count; i++)
        {
            var shared = Math.Min(zoom.End, after[i].End) - Math.Max(zoom.Start, after[i].Start);
            if (!(shared > 0))
            {
                continue;
            }

            if (best is not { } current
                || shared > bestShared
                || (shared == bestShared && Math.Abs(i - index) < Math.Abs(current - index)))
            {
                best = i;
                bestShared = shared;
            }
        }

        return best;
    }

    /// <summary>
    /// A time at which a zoom has moved all the way in, to show it at: the end of its ease in. Kept
    /// a frame inside the zoom, which contains its start and not its end.
    /// </summary>
    public double? GetZoomLookTime(int index)
    {
        if (!TryGetZoom(index, out var zoom))
        {
            return null;
        }

        // The eases as the layout applies them (section 6.8 of the project format).
        var zooms = Project.Zooms;
        var nextIsChained = index + 1 < zooms.Length && zooms[index + 1].Start == zoom.End;
        var easeIn = Clamp(zoom.EaseIn, 0, 3);
        var easeOut = nextIsChained ? 0 : Clamp(zoom.EaseOut, 0, 3);
        var length = zoom.End - zoom.Start;
        if (easeIn + easeOut > length && easeIn + easeOut > 0)
        {
            easeIn *= length / (easeIn + easeOut);
        }

        var time = Math.Max(zoom.Start, Math.Min(zoom.Start + easeIn, zoom.End - FrameDuration));
        return ClampSourceTime(time);
    }

    /// <summary>What the focus pad shows for a zoom, with the point the zoom stores. Null when there is no such zoom.</summary>
    public StudioZoomPad? GetZoomPad(int index)
    {
        if (!TryGetZoom(index, out var zoom))
        {
            return null;
        }

        var area = ZoomArea;
        var focusX = Clamp(zoom.Focus.X, 0, 1);
        var focusY = Clamp(zoom.Focus.Y, 0, 1);
        var held = StudioZoomMath.HeldWindow(area, zoom.Scale, focusX, focusY);
        var screen = Project.Sources.Screen;
        var aspect = screen.Width > 0 && screen.Height > 0
            ? (screen.Width * area.Width) / (screen.Height * area.Height)
            : 16.0 / 9;
        return new StudioZoomPad(
            aspect,
            new StudioFrameRect(
                (held.X - area.X) / area.Width,
                (held.Y - area.Y) / area.Height,
                held.Width / area.Width,
                held.Height / area.Height),
            Clamp((focusX - area.X) / area.Width, 0, 1),
            Clamp((focusY - area.Y) / area.Height, 0, 1));
    }

    /// <summary>
    /// Points a zoom at a place on its focus pad, from 0 to 1 across and down the pad.
    /// </summary>
    public StudioZoomEditResult SetZoomFocusOnPad(int index, double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return new StudioZoomEditResult(false, TryGetZoom(index, out _) ? index : null);
        }

        var area = ZoomArea;
        return SetZoomFocusPoint(
            index,
            area.X + (Clamp(x, 0, 1) * area.Width),
            area.Y + (Clamp(y, 0, 1) * area.Height));
    }

    /// <summary>How many of the zooms are suggestions that have not been changed since they were made.</summary>
    public int SuggestedZoomCount => Project.Zooms.Count(static zoom => zoom.Origin == StudioZoomOrigin.Auto);

    /// <summary>
    /// Replaces the suggested zooms (<see cref="StudioZoomOrigin.Auto"/>) with
    /// <paramref name="suggestions"/> and leaves every other zoom as it is. One undo step.
    /// </summary>
    /// <returns>Whether the project changed.</returns>
    public bool ApplyZoomSuggestions(IReadOnlyList<StudioZoom> suggestions)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        var kept = Project.Zooms.Where(static zoom => zoom.Origin != StudioZoomOrigin.Auto);
        var suggested = suggestions
            .Where(static zoom => zoom is not null)
            .Select(static zoom => zoom with { Origin = StudioZoomOrigin.Auto });
        var updated = SortStoredZooms(kept.Concat(suggested));
        var before = Project;
        Mutate(project => project with { Zooms = updated });
        return !ReferenceEquals(before, Project);
    }

    // Trim, audio, overlays

    /// <summary>
    /// Sets the trim in source time. The kept range stays inside the recording, in order, and at
    /// least <see cref="MinimumDuration"/> long (or the whole recording when it is shorter). A
    /// trim that would leave less video than that, between the cuts and at the speed of what is
    /// left, is not made.
    /// </summary>
    public void SetTrim(double start, double? end)
    {
        if (ValidatedTrim(start, end) is { } edits)
        {
            Mutate(project => project with { Edits = edits });
        }
    }

    private StudioEdits? ValidatedTrim(double start, double? end)
    {
        var edits = ClampedEdits(Project.Edits, start, end);
        if ((edits.Cuts.Length > 0 || edits.Speed.Length > 0) && !LeavesEnoughVideo(edits))
        {
            return null;
        }

        return edits;
    }

    // The handle and the final edit must agree on clamping and on refusals due to cuts or speed.
    internal StudioEdits? TrimTiming(bool isStart, double value)
    {
        var (lower, upper) = TrimBounds;
        if (isStart)
        {
            var latest = Math.Max(lower, TrimEnd - Math.Min(MinimumDuration, SourceDuration));
            return ValidatedTrim(double.IsFinite(value) ? Math.Min(value, latest) : lower, Project.Edits.TrimEnd);
        }

        var start = TrimStart;
        var earliest = Math.Min(upper, start + Math.Min(MinimumDuration, SourceDuration));
        return ValidatedTrim(start, double.IsFinite(value) ? Math.Max(value, earliest) : upper);
    }

    /// <summary>Moves the trim start, leaving the end where it is.</summary>
    public void SetTrimStart(double value) => MoveTrimHandle(true, value);

    /// <summary>Moves the trim end, leaving the start where it is.</summary>
    public void SetTrimEnd(double value) => MoveTrimHandle(false, value);

    private void MoveTrimHandle(bool isStart, double value)
    {
        if (TrimTiming(isStart, value) is { } edits)
        {
            Mutate(project => project with { Edits = edits });
        }
    }

    public void SetMuted(bool isMuted) =>
        Mutate(project => project with { Audio = project.Audio with { Muted = isMuted } });

    internal bool ApplyAudioClipGainSample(string id, double volume)
    {
        if (!double.IsFinite(volume) || volume is < 0 or > 1)
            throw new StudioProjectInvalidException("Volume must be between 0 and 1.");
        if (_groupedSnapshot is null) return false;
        if (Manifest.Timeline is not { AudioClips: { } clips } timeline)
            throw new StudioProjectInvalidException("No such audio clip.");
        var index = Array.FindIndex(clips, clip => clip.Id == id);
        if (index < 0) throw new StudioProjectInvalidException("No such audio clip.");
        if (clips[index].Volume == volume) return false;
        var updated = (StudioAudioClip[])clips.Clone();
        updated[index] = clips[index] with { Volume = volume };
        Manifest = Manifest with { Timeline = timeline with { AudioClips = updated } };
        return true;
    }

    internal bool SetVoiceCleanup(bool system, string? narrationId, StudioVoiceCleanup settings)
    {
        settings.Validate();
        if (narrationId is not null && Manifest.Timeline is not { AudioClips: not null })
            throw new StudioProjectInvalidException("No such narration.");
        var current = Project.Audio.Cleanup;
        var next = (current ?? new()) with
        {
            Microphone = system ? current?.Microphone : settings,
            System = system ? settings : current?.System,
        };
        StudioProject candidate;
        if (narrationId is null)
        {
            candidate = ComposeManifest(Project with { Audio = Project.Audio with { Cleanup = next } });
        }
        else
        {
            var timeline = Manifest.Timeline!;
            var clips = (StudioAudioClip[])timeline.AudioClips!.Clone();
            var index = Array.FindIndex(clips, clip => clip.Id == narrationId);
            if (index < 0) throw new StudioProjectInvalidException("No such narration.");
            clips[index] = clips[index] with { Cleanup = settings };
            candidate = Manifest with { Timeline = timeline with { AudioClips = clips } };
        }
        if (_groupedSnapshot is null) return Commit(candidate);
        Manifest = candidate;
        return true;
    }

    /// <summary>
    /// How loud the video's sound is, from 0 (silent) to 1 (as recorded). Mute is left as it is,
    /// and a muted video stays silent. A value that is not a number changes nothing.
    /// </summary>
    /// <remarks>
    /// Kept to a millionth, which nobody hears: a slider that counts in steps hands over 7 times
    /// 0.05, which is 0.35000000000000003, and the project file should say 0.35.
    /// </remarks>
    public void SetVolume(double volume)
    {
        if (double.IsFinite(volume))
        {
            var stored = Math.Round(StudioSound.Volume(volume), 6, MidpointRounding.AwayFromZero);
            Mutate(project => project with { Audio = project.Audio with { Volume = stored } });
        }
    }

    public void SetClickRingsEnabled(bool isEnabled) => MutateClicks(clicks => clicks with { Enabled = isEnabled });

    public void SetClickRingColor(string color)
    {
        if (StudioMarkDefaults.NormalizeColor(color) is { } hex) MutateClicks(clicks => clicks with { Color = hex });
    }

    public void SetClickRingSize(double value)
    {
        if (double.IsFinite(value)) MutateClicks(clicks => clicks with { Size = Math.Clamp(value, StudioStyleDraft.ClickSizeMinimum, StudioStyleDraft.ClickSizeMaximum) });
    }

    public void SetClickRingStroke(double value)
    {
        if (double.IsFinite(value)) MutateClicks(clicks => clicks with { StrokeWidth = Math.Clamp(value, StudioStyleDraft.ClickStrokeMinimum, StudioStyleDraft.ClickStrokeMaximum) });
    }

    public void SetClickRingOpacity(double value)
    {
        if (double.IsFinite(value)) MutateClicks(clicks => clicks with { Opacity = Math.Clamp(value, StudioStyleDraft.ClickOpacityMinimum, 1) });
    }

    public void SetClickRingDuration(double value)
    {
        if (double.IsFinite(value)) MutateClicks(clicks => clicks with { Duration = Math.Clamp(value, StudioStyleDraft.ClickDurationMinimum, StudioStyleDraft.ClickDurationMaximum) });
    }

    public void SetClickStyle(StudioClickStyle style) => MutateClicks(clicks => clicks with { Style = style });

    private void MutateClicks(Func<StudioClickOverlay, StudioClickOverlay> change) =>
        Mutate(project => project with
        {
            Overlays = project.Overlays with { Clicks = change(project.Overlays.Clicks) },
        });

    public void SetBrandingEnabled(bool isEnabled) =>
        Mutate(project => project with { Overlays = project.Overlays with { Branding = isEnabled } });

    // The pointer Studio draws over a recording made without it (section 6.11).

    public void SetCursorEnabled(bool isEnabled) => MutateCursor(cursor => cursor with { Enabled = isEnabled });

    public void SetCursorClickBounce(bool enabled) => MutateCursor(cursor => cursor with { ClickBounce = enabled });

    public void SetCursorClickBounceStyle(StudioClickBounceStyle style) => MutateCursor(cursor => cursor with { ClickBounceStyle = style });

    /// <summary>How much the pointer grows or shrinks on a click, 0.1 to 0.8 of its size; other values are clamped. The default 0.35 is stored as none.</summary>
    public void SetCursorClickBounceAmount(double amount)
    {
        if (double.IsFinite(amount))
        {
            var stored = Math.Round(Math.Clamp(amount, StudioCursorOverlay.MinimumClickBounceAmount, StudioCursorOverlay.MaximumClickBounceAmount), 6, MidpointRounding.AwayFromZero);
            MutateCursor(cursor => cursor with { ClickBounceAmount = stored });
        }
    }

    /// <summary>How much larger than recorded the pointer is drawn. Kept as given; drawing clamps it to 0.25–10.</summary>
    public void SetCursorSize(double size)
    {
        if (double.IsFinite(size))
        {
            MutateCursor(cursor => cursor with { Size = size });
        }
    }

    /// <summary>How much the pointer's movement is smoothed. Kept as given; drawing clamps it to 0–1.</summary>
    public void SetCursorSmoothing(double smoothing)
    {
        if (double.IsFinite(smoothing))
        {
            MutateCursor(cursor => cursor with { Smoothing = smoothing });
        }
    }

    public void SetCursorHideWhenIdle(bool hide) => MutateCursor(cursor => cursor with { HideWhenIdle = hide });

    /// <summary>Seconds a resting pointer waits before it fades. Kept as given; drawing clamps it to 0.5–10.</summary>
    public void SetCursorIdleDelay(double seconds)
    {
        if (double.IsFinite(seconds))
        {
            MutateCursor(cursor => cursor with { IdleDelay = seconds });
        }
    }

    private void MutateCursor(Func<StudioCursorOverlay, StudioCursorOverlay> change) =>
        Mutate(project => project with
        {
            Overlays = project.Overlays with { Cursor = change(project.Overlays.Cursor) },
        });

    // Styles

    /// <summary>
    /// Copies <paramref name="style"/> into the project as one undo step; the project keeps no
    /// reference to it. <paramref name="sections"/> defaults to <see cref="StudioStyleSections.Default"/>.
    /// Crops, the canvas size, an image background, which layers are on, cues, annotations, scenes,
    /// zooms, edits and audio stay as they are. Nothing is recorded to undo when the project would
    /// not look different.
    /// </summary>
    /// <remarks>
    /// The canvas sections are written to the project. The others go through the same path as the
    /// inspector's controls, so a multi-clip project takes them on the selected clip, and the captions
    /// section goes to the finished caption track while that is the one in use. A project that is only
    /// a plan has nothing but a canvas.
    /// </remarks>
    public StudioStyleApplyResult ApplyStyle(StudioStyle style, IEnumerable<StudioStyleSection>? sections = null)
    {
        ArgumentNullException.ThrowIfNull(style);
        style = StudioStyleDraft.Normalize(style);
        _typingInAnnotation = null;
        _choosingColorInAnnotation = null;
        var application = StudioStyleApplier.Apply(Project, style, sections);
        var local = application.Project;
        var track = Manifest.Timeline?.FinishedCaptions is { Active: true } active ? active : null;
        var onTrack = track is not null && application.Applied.Contains(StudioStyleSection.Captions);
        if (onTrack)
        {
            local = local with { Overlays = local.Overlays with { Captions = Project.Overlays.Captions } };
        }

        var candidate = ComposeManifest(local);
        if (onTrack)
        {
            candidate = candidate with
            {
                Timeline = candidate.Timeline! with
                {
                    FinishedCaptions = track! with { Overlay = StudioStyleApplier.WithCaptionLook(track.Overlay, style.Captions) },
                },
            };
        }

        return new StudioStyleApplyResult(application.Applied, application.Skipped, Commit(candidate));
    }

    // Bookkeeping

    /// <summary>Records that <paramref name="exported"/> (the state that was rendered) is now saved as a video.</summary>
    public void MarkExported(StudioEditableState exported)
    {
        ArgumentNullException.ThrowIfNull(exported);
        _exportedState = exported;
    }

    /// <summary>
    /// Replaces the editable fields from a validated agent update as one undo step. A timeline
    /// update is the whole manifest: clips, joins and registry travel together with the edit.
    /// </summary>
    public void ApplyAutomationProject(StudioProject updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        if (!string.Equals(updated.Id, Project.Id, StringComparison.Ordinal))
        {
            throw new ArgumentException("The update belongs to another Studio project.", nameof(updated));
        }

        if (IsTimeline || updated.SchemaVersion >= 2)
        {
            AdoptManifest(updated);
            return;
        }

        Mutate(project => project with
        {
            Canvas = updated.Canvas,
            Screen = updated.Screen,
            Camera = updated.Camera,
            Scenes = updated.Scenes,
            Zooms = updated.Zooms,
            Edits = updated.Edits,
            Audio = updated.Audio,
            Overlays = updated.Overlays,
            Captions = updated.Captions,
        });
    }

    /// <summary>
    /// Takes the editable parts of <paramref name="updated"/>, a whole project of either kind, as
    /// one undo step. A selection that is no longer in the timeline moves to the clip that took
    /// its place. False when it changes nothing.
    /// </summary>
    public bool AdoptManifest(StudioProject updated, string? selectClipId = null)
    {
        ArgumentNullException.ThrowIfNull(updated);
        if (!string.Equals(updated.Id, Manifest.Id, StringComparison.Ordinal))
        {
            throw new ArgumentException("The update belongs to another Studio project.", nameof(updated));
        }

        if (updated.SchemaVersion >= 2)
        {
            if (!IsPlanOnlyProject(updated))
            {
                _ = StudioTimelineProjection.Map(updated);
            }
        }
        else if (IsTimeline)
        {
            throw new ArgumentException("A timeline project is updated with its whole timeline.", nameof(updated));
        }

        _typingInAnnotation = null;
        _choosingColorInAnnotation = null;
        var before = EditableState;
        var previousClip = SelectedClipId;
        var candidate = StudioEditableState.From(updated);
        var changed = !before.ContentEquals(candidate);
        if (changed)
        {
            Manifest = candidate.ApplyTo(Manifest);
            if (_groupedSnapshot is null)
            {
                PushUndo(before);
            }
        }

        if (selectClipId is not null)
        {
            _ = SelectClip(selectClipId);
        }

        return changed || previousClip != SelectedClipId;
    }

    /// <summary>Takes the fields the store or other windows own from the saved project, leaving edits alone.</summary>
    public void RefreshBookkeeping(StudioProject saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        Manifest = Manifest with
        {
            Exports = saved.Exports,
            ModifiedAt = saved.ModifiedAt,
            LastOpenedAt = saved.LastOpenedAt,
            KeepSources = saved.KeepSources,
            Name = saved.Name,
        };
    }

    // Geometry

    /// <summary>How wide the handle at each end of a lane block is.</summary>
    public const double LaneHandleWidth = 8;

    /// <summary>
    /// The narrowest block with room for a handle inside each end and something to move it by
    /// between them.
    /// </summary>
    public const double LaneHandleMinimumBlockWidth = 28;

    /// <summary>Whether a block has its handles inside its ends.</summary>
    public static bool LaneBlockHasInsideHandles(double blockWidth) =>
        double.IsFinite(blockWidth) && blockWidth >= LaneHandleMinimumBlockWidth;

    /// <summary>
    /// How far a block's handles stand out past each of its ends. A block with room has them
    /// inside. A narrower one gets them outside while it is selected, so a cut of one second in
    /// a long recording can still be made longer by dragging.
    /// </summary>
    public static double GetLaneHandleOutset(double blockWidth, bool isSelected) =>
        isSelected && !LaneBlockHasInsideHandles(blockWidth) ? LaneHandleWidth : 0;

    /// <summary>
    /// What a press at <paramref name="x"/> takes hold of, with x measured from the block's left
    /// edge: below 0 and past <paramref name="blockWidth"/> are the handles that stand outside a
    /// narrow selected block.
    /// </summary>
    public static StudioLaneBlockPart GetLaneBlockPart(double x, double blockWidth, bool isSelected)
    {
        if (LaneBlockHasInsideHandles(blockWidth))
        {
            if (x <= LaneHandleWidth)
            {
                return StudioLaneBlockPart.Start;
            }

            return x >= blockWidth - LaneHandleWidth ? StudioLaneBlockPart.End : StudioLaneBlockPart.Body;
        }

        if (!(GetLaneHandleOutset(blockWidth, isSelected) > 0))
        {
            return StudioLaneBlockPart.Body;
        }

        if (x < 0)
        {
            return StudioLaneBlockPart.Start;
        }

        return x > blockWidth ? StudioLaneBlockPart.End : StudioLaneBlockPart.Body;
    }

    /// <summary>
    /// How each block of a lane is drawn among those it overlaps. <paramref name="blocks"/> are
    /// where the blocks are drawn, as a left edge and a width, in drawing order: a later block is
    /// on top of an earlier one. Blocks that only touch do not overlap.
    /// </summary>
    public static StudioLaneOverlap[] GetLaneOverlaps(IReadOnlyList<(double Left, double Width)> blocks, int? selectedIndex)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        if (blocks.Count == 0)
        {
            return [];
        }

        var order = Enumerable.Range(0, blocks.Count)
            .OrderBy(index => blocks[index].Left)
            .ThenBy(index => index)
            .ToArray();
        var groups = new List<List<int>>();
        var groupRight = double.NegativeInfinity;
        foreach (var index in order)
        {
            var (left, width) = blocks[index];
            if (groups.Count > 0 && left < groupRight)
            {
                groups[^1].Add(index);
                groupRight = Math.Max(groupRight, left + width);
            }
            else
            {
                groups.Add([index]);
                groupRight = left + width;
            }
        }

        var overlaps = new StudioLaneOverlap[blocks.Count];
        foreach (var members in groups)
        {
            var first = members.Min();
            var owner = selectedIndex is { } selected && members.Contains(selected) ? selected : members.Max();
            foreach (var index in members)
            {
                overlaps[index] = new StudioLaneOverlap(first, members.Count, index == owner);
            }
        }

        return overlaps;
    }

    /// <summary>
    /// The blocks drawn at a place along a lane, the one a press there takes first: the selected
    /// block, then the others from the one drawn on top down.
    /// </summary>
    public static int[] GetLaneBlocksAt(double x, IReadOnlyList<(double Left, double Width)> blocks, int? selectedIndex)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var hits = new List<int>();
        for (var index = blocks.Count - 1; index >= 0; index--)
        {
            var (left, width) = blocks[index];
            if (x >= left && x < left + width)
            {
                hits.Add(index);
            }
        }

        if (selectedIndex is { } selected && hits.Remove(selected))
        {
            hits.Insert(0, selected);
        }

        return [.. hits];
    }

    /// <summary>What a block that overlaps others adds to what a screen reader says of it.</summary>
    public static string? GetLaneOverlapText(int count) => count switch
    {
        < 2 => null,
        2 => "Overlaps 1 other annotation",
        _ => string.Create(CultureInfo.InvariantCulture, $"Overlaps {count - 1} other annotations"),
    };

    /// <summary>The canvas aspect-fitted and centered in a view.</summary>
    public static StudioEditorCanvasGeometry GetCanvasGeometry(double viewWidth, double viewHeight, double canvasWidth, double canvasHeight)
    {
        var view = new StudioSize(viewWidth, viewHeight);
        var canvas = new StudioSize(canvasWidth, canvasHeight);
        if (!(viewWidth > 0) || !(viewHeight > 0) || !(canvasWidth > 0) || !(canvasHeight > 0))
        {
            return new StudioEditorCanvasGeometry(view, canvas, default);
        }

        var scale = Math.Min(viewWidth / canvasWidth, viewHeight / canvasHeight);
        var width = canvasWidth * scale;
        var height = canvasHeight * scale;
        return new StudioEditorCanvasGeometry(
            view,
            canvas,
            new StudioFrameRect((viewWidth - width) / 2, (viewHeight - height) / 2, width, height));
    }

    // Text for screen readers

    public static string GetSecondsText(double seconds) =>
        string.Create(CultureInfo.InvariantCulture, $"{(double.IsFinite(seconds) ? seconds : 0):0.0} seconds");

    public static string GetLayoutName(StudioLayout layout) => layout switch
    {
        StudioLayout.Screen => "Screen only",
        StudioLayout.Bubble => "Screen with camera bubble",
        StudioLayout.SideBySide => "Side by side",
        _ => "Camera only",
    };

    public static string GetAnchorName(StudioAnchor anchor) => anchor switch
    {
        StudioAnchor.TopLeft => "Top left",
        StudioAnchor.TopRight => "Top right",
        StudioAnchor.BottomLeft => "Bottom left",
        _ => "Bottom right",
    };

    public static string GetShapeName(StudioCameraShape shape) => shape switch
    {
        StudioCameraShape.Circle => "Circle",
        StudioCameraShape.RoundedRectangle => "Rounded rectangle",
        StudioCameraShape.Squircle => "Squircle",
        _ => "Rectangle",
    };

    /// <summary>What a choice for the camera's background is called.</summary>
    public static string GetCutoutName(StudioCameraCutout cutout) => cutout switch
    {
        StudioCameraCutout.Blur => "Blur",
        StudioCameraCutout.Remove => "Remove",
        _ => "Keep",
    };

    public static string GetAspectName(StudioCanvasAspect aspect) => aspect switch
    {
        StudioCanvasAspect.Square => "1:1",
        StudioCanvasAspect.Landscape4X3 => "4:3",
        StudioCanvasAspect.Landscape16X9 => "16:9",
        StudioCanvasAspect.Portrait3X4 => "3:4",
        StudioCanvasAspect.Portrait9X16 => "9:16",
        _ => "Auto",
    };

    /// <summary>For example "0:02.5 of 0:10.0".</summary>
    public string GetPlayheadText(double sourceTime) =>
        $"{FormatTime(GetOutputTime(sourceTime))} of {FormatTime(OutputDuration)}";

    // Private

    private void Mutate(Func<StudioProject, StudioProject> change)
    {
        _typingInAnnotation = null;
        _choosingColorInAnnotation = null;
        _ = Commit(ComposeManifest(change(Project)));
    }

    /// <summary>
    /// As <see cref="Mutate(Func{StudioProject, StudioProject})"/>, then changes the manifest itself
    /// in the same undo step, for what the selected clip's view does not carry, such as the
    /// project's version.
    /// </summary>
    private void Mutate(Func<StudioProject, StudioProject> change, Func<StudioProject, StudioProject> changeManifest)
    {
        _typingInAnnotation = null;
        _choosingColorInAnnotation = null;
        _ = Commit(changeManifest(ComposeManifest(change(Project))));
    }

    private bool Commit(StudioProject candidate)
    {
        var before = EditableState;
        if (before.ContentEquals(StudioEditableState.From(candidate)))
        {
            return false;
        }

        // An edit that would leave a clip with nothing to play has no place on a timeline.
        if (candidate.SchemaVersion >= 2 && !HasValidTimeline(candidate))
        {
            return false;
        }

        Manifest = candidate;
        if (_groupedSnapshot is null)
        {
            PushUndo(before);
        }

        return true;
    }

    private static bool HasValidTimeline(StudioProject project)
    {
        if (IsPlanOnlyProject(project))
        {
            return true;
        }

        try
        {
            _ = StudioTimelineProjection.Map(project);
            return true;
        }
        catch (StudioProjectInvalidException)
        {
            return false;
        }
    }

    private void MutateScene(Func<StudioScene, StudioScene> change)
    {
        var index = CurrentSceneIndex;
        Mutate(project => WithScene(project, index, change));
    }

    private StudioZoomEditResult EditZoom(int index, bool isValid, Func<StudioZoom, StudioZoom> change)
    {
        if (!TryGetZoom(index, out var zoom))
        {
            return new StudioZoomEditResult(false, null);
        }

        return isValid ? ReplaceZoom(index, change(zoom)) : new StudioZoomEditResult(false, index);
    }

    /// <summary>
    /// Puts <paramref name="edited"/> in the place of the zoom at <paramref name="index"/>. An edit
    /// that changes a suggested zoom makes it the user's own; one that changes nothing leaves it
    /// a suggestion.
    /// </summary>
    private StudioZoomEditResult ReplaceZoom(int index, StudioZoom edited)
    {
        var zooms = Project.Zooms;
        if (zooms[index] == edited)
        {
            return new StudioZoomEditResult(false, index);
        }

        var replacement = edited with { Origin = StudioZoomOrigin.Manual };
        var updated = (StudioZoom[])zooms.Clone();
        updated[index] = replacement;
        var before = Project;
        Mutate(project => project with { Zooms = SortStoredZooms(updated) });
        if (ReferenceEquals(before, Project))
        {
            return new StudioZoomEditResult(false, index);
        }

        var moved = Array.FindIndex(Project.Zooms, zoom => ReferenceEquals(zoom, replacement));
        return new StudioZoomEditResult(true, moved >= 0 ? moved : index);
    }

    private bool TryGetZoom(int index, [NotNullWhen(true)] out StudioZoom? zoom)
    {
        var zooms = Project.Zooms;
        zoom = index >= 0 && index < zooms.Length ? zooms[index] : null;
        return zoom is not null;
    }

    // The part of the screen a zoom works inside: the valid crop, or the whole frame (section 6.8).
    private StudioFrameRect ZoomArea => StudioCanvasMath.ValidCropOrNull(Project.Screen.Crop) is { } crop
        ? new StudioFrameRect(crop.X, crop.Y, crop.Width, crop.Height)
        : new StudioFrameRect(0, 0, 1, 1);

    // Where a zoom starting at a time that no zoom contains goes in the list, and where it ends:
    // after NewZoomDuration, or at the next zoom or the end of the recording when that comes
    // sooner. False when that leaves less than the shortest zoom.
    private bool TryGetNewZoomPlace(double start, out int index, out double end)
    {
        var zooms = Project.Zooms;
        index = Array.FindIndex(zooms, zoom => zoom.Start > start);
        if (index < 0)
        {
            index = zooms.Length;
        }

        var nextStart = index < zooms.Length ? zooms[index].Start : SourceDuration;
        end = Math.Min(start + NewZoomDuration, Math.Min(nextStart, SourceDuration));
        return end - start >= MinimumZoomDuration;
    }

    private static StudioProject WithScene(StudioProject project, int index, Func<StudioScene, StudioScene> change)
    {
        var scenes = (StudioScene[])project.Scenes.Clone();
        scenes[index] = change(scenes[index]);
        return project with { Scenes = scenes };
    }

    // In time order, and for equal starts in the order they were in: OrderBy is a stable sort.
    private static StudioZoom[] SortStoredZooms(IEnumerable<StudioZoom?>? zooms) =>
        (zooms ?? [])
            .OfType<StudioZoom>()
            .OrderBy(static zoom => zoom.Start)
            .ToArray();

    private static bool IsFinite(StudioRect rect) =>
        double.IsFinite(rect.X) && double.IsFinite(rect.Y) && double.IsFinite(rect.Width) && double.IsFinite(rect.Height);

    // The size first, then the position: a rectangle dragged past an edge stops there with its size.
    private static StudioRect ClampCrop(StudioRect crop)
    {
        var width = Clamp(crop.Width, 0.05, 1);
        var height = Clamp(crop.Height, 0.05, 1);
        return crop with
        {
            X = Clamp(crop.X, 0, 1 - width),
            Y = Clamp(crop.Y, 0, 1 - height),
            Width = width,
            Height = height,
        };
    }

    // The crop for a set of insets. It is made from the crop that is there, so members of it that
    // this version does not know are kept.
    private static StudioRect? WithInsets(StudioRect? current, StudioCropInsets insets) =>
        insets.ToCrop() is { } crop
            ? (current ?? new StudioRect()) with { X = crop.X, Y = crop.Y, Width = crop.Width, Height = crop.Height }
            : null;

    private void PushUndo(StudioEditableState snapshot)
    {
        if (snapshot.ContentEquals(EditableState))
        {
            return;
        }

        _undoStack.Add(snapshot);
        if (_undoStack.Count > MaximumUndoDepth)
        {
            _undoStack.RemoveRange(0, _undoStack.Count - MaximumUndoDepth);
        }

        _redoStack.Clear();
    }

    private StudioEdits ClampedEdits(StudioEdits edits, double trimStart, double? trimEnd)
    {
        var (lower, upper) = TrimBounds;
        var duration = upper - lower;
        if (!(duration > 0))
        {
            return edits with { TrimStart = lower, TrimEnd = null };
        }

        var minimum = Math.Min(MinimumDuration, duration);
        var startInput = double.IsFinite(trimStart) ? trimStart : lower;
        var endInput = trimEnd is { } requested && double.IsFinite(requested) ? requested : upper;
        var start = Clamp(startInput, lower, upper - minimum);
        var end = Clamp(endInput, lower + minimum, upper);
        if (end - start < minimum)
        {
            if (start + minimum <= upper)
            {
                end = start + minimum;
            }
            else
            {
                start = Math.Max(lower, end - minimum);
            }
        }

        return edits with { TrimStart = start, TrimEnd = Math.Abs(end - upper) < 1e-9 ? null : end };
    }

    /// <summary>
    /// The bubble rectangle the layout resolver produces for one scene of <paramref name="project"/>
    /// at rest, forcing the bubble layout so the answer does not depend on the layout currently shown.
    /// </summary>
    private static StudioFrameRect? GetBubbleRect(StudioProject project, int sceneIndex, double width, double height)
    {
        if (project.Scenes is not { Length: > 0 } scenes || sceneIndex < 0 || sceneIndex >= scenes.Length)
        {
            return null;
        }

        var scene = scenes[sceneIndex] with { Start = 0, Layout = StudioLayout.Bubble };
        return StudioLayoutResolver.Resolve(project with { Scenes = [scene] }, 0, width, height).Camera?.Rect;
    }

    private static string? NormalizeHex(string? value)
    {
        var text = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (text.StartsWith('#'))
        {
            text = text[1..];
        }

        if (text.Length is not (6 or 8) || !text.All(Uri.IsHexDigit))
        {
            return null;
        }

        return "#" + text[..6];
    }

    private static bool IsPlainFileName(string value) =>
        value.Length > 0 && value != "." && value != ".." && !value.Contains('/') && !value.Contains('\\');

    private static double Clamp(double value, double min, double max) => Math.Min(Math.Max(value, min), max);
}
