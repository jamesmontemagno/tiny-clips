namespace TinyClips.Core.Studio;

// Edits to the order, joins and extent of the clips. Each is one undo step. A single recording
// becomes a one-clip timeline the first time it is changed this way.
public sealed partial class StudioEditorModel
{
    private StudioProject? _momentsOf;
    private IReadOnlyList<StudioMoment> _moments = [];

    /// <summary>
    /// Whether a clip can be split at <paramref name="sourceTime"/> of the selected clip: the time
    /// is inside what plays, so both halves have something to show.
    /// </summary>
    public bool CanSplitClipAt(double sourceTime) =>
        double.IsFinite(sourceTime)
        && StudioTimelineEditing.ToTimelineProject(Manifest).Timeline is { } timeline
        && SplitTimeline(timeline, sourceTime) is not null;

    /// <summary>Splits the selected clip at <paramref name="sourceTime"/> and selects the second half.</summary>
    public bool SplitClip(double sourceTime) =>
        double.IsFinite(sourceTime) && EditTimeline(timeline => SplitTimeline(timeline, sourceTime));

    private (StudioTimeline Timeline, string? SelectClipId)? SplitTimeline(StudioTimeline timeline, double sourceTime)
    {
        if (timeline.Clips.Length == 0)
        {
            return null;
        }

        var clipId = SelectedClipId ?? timeline.Clips[0].Id;
        var index = Array.FindIndex(timeline.Clips, clip => clip.Id == clipId);
        return index >= 0 && StudioTimelineEditing.Split(timeline, clipId, sourceTime) is { } split
            ? (split, split.Clips[index + 1].Id)
            : null;
    }

    /// <summary>
    /// Moves a clip to <paramref name="index"/> in the order that results, and selects it. In a plan a clip
    /// stays inside its segment's run, so the index is kept to the run; segments move with MoveSegment.
    /// </summary>
    public bool MoveClip(string clipId, int index) =>
        EditTimeline(timeline =>
        {
            var from = Array.FindIndex(timeline.Clips, clip => clip.Id == clipId);
            if (from >= 0 && IsPlanned && timeline.Clips[from].SegmentId is { } segmentId
                && StudioPlanEditing.RunRange(timeline, segmentId) is { } run)
            {
                index = Math.Clamp(index, run.Start, run.End);
            }

            if (from < 0 || index < 0 || index >= timeline.Clips.Length || index == from)
            {
                return null;
            }

            return StudioTimelineEditing.Move(timeline, clipId, index) is { } moved ? (moved, clipId) : null;
        });

    /// <summary>
    /// Takes a clip out of the timeline. Its recording stays in the project. The last clip stays, except
    /// in a plan, where the timeline can go back to having nothing recorded.
    /// </summary>
    public bool RemoveClip(string clipId) =>
        EditTimeline(timeline =>
        {
            var index = Array.FindIndex(timeline.Clips, clip => clip.Id == clipId);
            var removed = index < 0
                ? null
                : IsPlanned
                    ? timeline with { Clips = timeline.Clips.Where(clip => clip.Id != clipId).ToArray() }
                    : StudioTimelineEditing.Remove(timeline, clipId);
            if (removed is null)
            {
                return null;
            }

            var keeping = SelectedClipId;
            var next = keeping is not null && keeping != clipId && removed.Clips.Any(clip => clip.Id == keeping)
                ? keeping
                : removed.Clips.Length == 0 ? null : removed.Clips[Math.Min(index, removed.Clips.Length - 1)].Id;
            return (removed, next);
        });

    /// <summary>Sets how a clip begins after the one before it. The first clip has no join.</summary>
    public bool SetClipTransition(string clipId, StudioClipTransition transition) =>
        EditTimeline(timeline =>
        {
            var clip = timeline.Clips.FirstOrDefault(item => item.Id == clipId);
            if (clip is null || clip.TransitionIn == transition
                || StudioTimelineEditing.SetTransition(timeline, clipId, transition) is not { } updated)
            {
                return null;
            }

            return (updated, clipId);
        });

    /// <summary>The join before a clip, or null for the first clip.</summary>
    public StudioClipTransition? GetClipTransition(string clipId)
    {
        var clips = Manifest.Timeline?.Clips;
        var index = clips is null ? -1 : Array.FindIndex(clips, clip => clip.Id == clipId);
        return index > 0 ? clips![index].TransitionIn : null;
    }

    /// <summary>
    /// How many marks the recordings in the project carry: the moments a person marked while
    /// recording, counted once for each recording even when several clips play it.
    /// </summary>
    public int MarkCount => CountMarks(Manifest);

    /// <summary>
    /// The marks the editor shows, in project time order: those the trim and cuts of each clip
    /// keep. A single recording's are under <see cref="StudioTimelineMap.SingleRecordingClipId"/>.
    /// </summary>
    public IReadOnlyList<StudioMoment> MarkedMoments
    {
        get
        {
            if (!ReferenceEquals(_momentsOf, Manifest))
            {
                _moments = IsTimeline
                    ? TimelineMap?.GetMoments(Manifest.MediaSources ?? []) ?? []
                    : StudioTimelineMap.GetMoments(Manifest.Sources.Screen, TimeMap);
                _momentsOf = Manifest;
            }

            return _moments;
        }
    }

    /// <summary>
    /// Takes every mark out of every recording of the project, as one undo step that leaves every
    /// other edit alone. Both places the marks are written in go: the project's own sources and
    /// the registry of recordings the clips play.
    /// </summary>
    /// <returns>How many marks were taken out. Zero, with nothing changed, when there were none.</returns>
    public int ClearMarks()
    {
        var cleared = MarkCount;
        return cleared > 0 && AdoptManifest(WithoutMarks(Manifest)) ? cleared : 0;
    }

    private static int CountMarks(StudioProject project)
    {
        if (project.MediaSources is { Length: > 0 } registry)
        {
            return registry.Sum(source => source.Sources.Screen.Moments?.Length ?? 0);
        }

        return project.Sources.Screen.Moments?.Length ?? 0;
    }

    private static StudioProject WithoutMarks(StudioProject project) => project with
    {
        Sources = WithoutMarks(project.Sources),
        MediaSources = project.MediaSources?.Select(source => source with { Sources = WithoutMarks(source.Sources) }).ToArray(),
    };

    private static StudioSources WithoutMarks(StudioSources sources) =>
        sources.Screen.Moments is null ? sources : sources with { Screen = sources.Screen with { Moments = null } };

    private bool EditTimeline(Func<StudioTimeline, (StudioTimeline Timeline, string? SelectClipId)?> change)
    {
        var project = StudioTimelineEditing.ToTimelineProject(Manifest);
        if (project.Timeline is not { } timeline || change(timeline) is not { } result)
        {
            return false;
        }

        try
        {
            var updated = project with { Timeline = result.Timeline };
            return AdoptManifest(IsPlanned ? StudioPlanReconciler.Reconcile(updated) : updated, result.SelectClipId);
        }
        catch (StudioProjectInvalidException)
        {
            return false;
        }
    }
}
