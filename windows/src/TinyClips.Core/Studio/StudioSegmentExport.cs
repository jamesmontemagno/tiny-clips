namespace TinyClips.Core.Studio;

/// <summary>
/// One planned step, ready to render on its own (studio-project-format.md section 17.7). The
/// project is temporary: never save it, and never record its export as an export of the full project.
/// </summary>
public sealed record StudioSegmentStep(
    string SegmentId,
    string Title,
    double Origin,
    double Duration,
    IReadOnlyList<StudioAudioClip> OverlappingNarration,
    StudioProject Project);

public static class StudioSegmentExport
{
    public const string TakeProjectIdKey = "takeProjectId";

    /// <summary>The step without narration, or null when the segment has no included, recorded run to export.</summary>
    public static StudioSegmentStep? Find(StudioProject project, string segmentId)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.SchemaVersion < 2 || project.Plan is not { } plan || project.Timeline is not { Clips.Length: > 0 } timeline
            || project.MediaSources is not { } sources || string.IsNullOrWhiteSpace(segmentId))
            return null;
        var segment = plan.Segments.FirstOrDefault(entry => entry.Id == segmentId);
        if (segment is not { Status: StudioSegmentStatus.Recorded, ActiveTake: { } take }) return null;

        bool InRun(StudioTimelineClip clip) => clip.SegmentId == segment.Id && clip.TakeId == take.Id;
        var first = Array.FindIndex(timeline.Clips, InRun);
        if (first < 0) return null;
        var last = Array.FindLastIndex(timeline.Clips, InRun);
        if (timeline.Clips[first..(last + 1)].Any(clip => !InRun(clip))) return null;

        StudioTimelineMap full;
        try { full = StudioTimelineProjection.Map(project); }
        catch (StudioProjectInvalidException) { return null; }
        var origin = full.Clips[first].ProjectStart;

        var lane = timeline.Clips[first..(last + 1)];
        lane[0] = lane[0] with { TransitionIn = StudioClipTransition.Cut };
        var used = lane.Select(clip => clip.SourceId).ToHashSet(StringComparer.Ordinal);
        var media = sources.Where(source => used.Contains(source.Id))
            .Select(source => source with
            {
                ExtensionData = source.ExtensionData.Where(pair => pair.Key != TakeProjectIdKey)
                    .ToDictionary(pair => pair.Key, pair => pair.Value),
            })
            .ToArray();
        var stepTimeline = timeline with
        {
            Clips = lane,
            AudioSources = [],
            AudioClips = [],
            ExtensionData = new(timeline.ExtensionData),
        };
        var duration = new StudioTimelineMap(stepTimeline, media).Duration;
        var end = origin + duration;
        var overlapping = (timeline.AudioClips ?? [])
            .Where(clip => clip.Music is null && clip.ProjectStart < end && clip.ProjectEnd > origin)
            .ToArray();

        var step = project with
        {
            Plan = null,
            Exports = [],
            MediaSources = media,
            Timeline = stepTimeline with { FinishedCaptions = Slice(timeline.FinishedCaptions, origin, duration) },
        };
        return new(segment.Id, segment.Title, origin, duration, overlapping, step);
    }

    public static bool CanExport(StudioProject project, string segmentId) => Find(project, segmentId) is not null;

    /// <summary>The step with the chosen narration. Narration is left out unless chosen.</summary>
    public static StudioSegmentStep Build(StudioProject project, string segmentId, IEnumerable<string> narrationIds)
    {
        ArgumentNullException.ThrowIfNull(narrationIds);
        var step = Find(project, segmentId)
            ?? throw new StudioProjectInvalidException("Only an included, recorded segment can be exported on its own.");
        var chosen = narrationIds.ToHashSet(StringComparer.Ordinal);
        var voices = step.OverlappingNarration.Where(clip => chosen.Contains(clip.Id))
            .Select(clip =>
            {
                var lead = Math.Max(0, step.Origin - clip.ProjectStart);
                var start = Math.Max(0, clip.ProjectStart - step.Origin);
                var sourceStart = clip.SourceStart + lead;
                return clip with
                {
                    ProjectStart = start,
                    SourceStart = sourceStart,
                    SourceEnd = Math.Min(clip.SourceEnd, sourceStart + (step.Duration - start)),
                };
            })
            .ToArray();
        var voiceSources = voices.Select(clip => clip.SourceId).ToHashSet(StringComparer.Ordinal);
        var timeline = step.Project.Timeline!;
        return step with
        {
            Project = step.Project with
            {
                Timeline = timeline with
                {
                    AudioClips = voices,
                    AudioSources = (project.Timeline!.AudioSources ?? []).Where(source => voiceSources.Contains(source.Id)).ToArray(),
                },
            },
        };
    }

    /// <summary>
    /// Use the sliced finished captions for this export only, after the user listened to this step's
    /// mix. Fails when the mix is no longer the one that was reviewed.
    /// </summary>
    public static StudioProject MarkReviewed(StudioProject step, string reviewedMix)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.Timeline?.FinishedCaptions is not { } track)
            return step;
        if (StudioFinishedCaptionTrack.Fingerprint(step) != reviewedMix)
            throw new StudioProjectInvalidException("The step or its audio changed. Review the captions for this step again.");
        return step with { Timeline = step.Timeline with { FinishedCaptions = track with { ReviewedMix = reviewedMix } } };
    }

    private static StudioFinishedCaptions? Slice(StudioFinishedCaptions? track, double origin, double duration)
    {
        if (track is null) return null;
        var end = origin + duration;
        var cues = new List<StudioCaptionCue>();
        foreach (var cue in track.Cues)
        {
            double start, stop;
            var text = cue.Text;
            var words = cue.Words;
            if (cue.Words.Length > 0)
            {
                var kept = cue.Words.Where(word => (word.Start + word.End) / 2 is var middle && middle >= origin && middle < end).ToArray();
                if (kept.Length == 0) continue;
                if (kept.Length < cue.Words.Length)
                {
                    text = string.Join(' ', kept.Select(word => word.Text.Trim()));
                    start = Math.Max(origin, kept[0].Start);
                    stop = Math.Min(end, kept[^1].End);
                }
                else
                {
                    start = Math.Max(cue.Start, origin);
                    stop = Math.Min(cue.End, end);
                }
                words = kept.Select(word => word with
                {
                    Start = Math.Clamp(word.Start - origin, 0, duration),
                    End = Math.Clamp(word.End - origin, 0, duration),
                }).ToArray();
            }
            else
            {
                start = Math.Max(cue.Start, origin);
                stop = Math.Min(cue.End, end);
            }
            if (!(stop > start)) continue;
            cues.Add(cue with { Start = start - origin, End = stop - origin, Text = text, Words = words });
        }
        return track with { Cues = cues.ToArray() };
    }
}
