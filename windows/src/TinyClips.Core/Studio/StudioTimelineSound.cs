namespace TinyClips.Core.Studio;

/// <summary>Narration is placed in project time. Original-audio silences belong to the video's source time.</summary>
public static class StudioTimelineSound
{
    internal static void Validate(StudioProject project)
    {
        if (project.Audio.Silences is { Length: > 0 })
            throw new StudioProjectInvalidException("A silence must belong to a video clip.");
        var timeline = project.Timeline;
        var stashed = (project.Plan?.Segments ?? []).SelectMany(segment => segment.Takes).SelectMany(take => take.Clips ?? []);
        var videos = (timeline?.Clips ?? []).Concat(stashed);
        project.Audio.Cleanup?.Validate();
        foreach (var clip in videos) clip.Audio?.Cleanup?.Validate();
        if (project.SchemaVersion < 3)
        {
            if (timeline?.AudioSources is { Length: > 0 } || timeline?.AudioClips is { Length: > 0 }
                || videos.Any(clip => clip.Audio?.Silences is { Length: > 0 }))
                throw new StudioProjectInvalidException("Narration and silences require Studio project version 3.");
            return;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var durations = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var media in project.MediaSources ?? [])
        {
            ids.Add(media.Id);
            durations[media.Id] = media.Sources.Screen.Duration;
        }
        foreach (var clip in videos)
        {
            ids.Add(clip.Id);
            foreach (var range in clip.Audio?.Silences ?? [])
            {
                if (!durations.TryGetValue(clip.SourceId, out var duration) || !ValidInterval(range.Start, range.End, duration))
                    throw new StudioProjectInvalidException("A silence must be a non-empty interval inside the original recording.");
            }
        }

        var files = StudioProjectDestination.OwnedFiles(project with { Timeline = null });
        durations.Clear();
        foreach (var source in timeline?.AudioSources ?? [])
        {
            if (string.IsNullOrWhiteSpace(source.Id) || !ids.Add(source.Id) || !double.IsFinite(source.Duration) || source.Duration <= 0)
                throw new StudioProjectInvalidException("Narration sources require distinct IDs and a positive duration.");
            if (source.File is not { Length: > 14 } name || !name.StartsWith("narration-", StringComparison.Ordinal)
                || !name.EndsWith(".wav", StringComparison.Ordinal) || !name[10..^4].All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
                || !files.Add(name))
                throw new StudioProjectInvalidException("Each narration source needs its own project-relative narration-*.wav file.");
            durations.Add(source.Id, source.Duration);
        }
        foreach (var clip in timeline?.AudioClips ?? [])
        {
            clip.Cleanup?.Validate();
            if (string.IsNullOrWhiteSpace(clip.Id) || !ids.Add(clip.Id) || string.IsNullOrWhiteSpace(clip.SourceId)
                || !durations.TryGetValue(clip.SourceId, out var duration) || !ValidInterval(clip.SourceStart, clip.SourceEnd, duration)
                || !double.IsFinite(clip.ProjectEnd) || clip.ProjectStart < 0 || clip.ProjectEnd <= clip.ProjectStart
                || !double.IsFinite(clip.Volume) || clip.Volume is < 0 or > 1)
                throw new StudioProjectInvalidException("Invalid narration ID, source, timing or volume.");
        }
    }

    // Only interactive edits use the tenth-second grid. Reading, undo and automation keep exact source times.
    private static double Tenth(double time) => Math.Round(time * 10, MidpointRounding.AwayFromZero) / 10;
    private static double LatestStart(double end) => Math.Max(0, (Math.Floor(end * 10 + 1e-9) - 1) / 10);

    public static StudioTimeRange SilenceAt(double playhead, double duration)
    {
        var start = Math.Clamp(Tenth(playhead), 0, LatestStart(duration));
        return new() { Start = start, End = Math.Min(duration, Tenth(start + 1)) };
    }

    public static (double Start, double End) SilenceTiming(StudioTimeRange range, StudioLaneBlockPart part, double time, double duration)
    {
        if (time == (part == StudioLaneBlockPart.End ? range.End : range.Start)) return (range.Start, range.End);
        if (part == StudioLaneBlockPart.Start) return (Math.Clamp(Tenth(time), 0, LatestStart(range.End)), range.End);
        if (part == StudioLaneBlockPart.End)
        {
            var earliest = (Math.Ceiling(range.Start * 10 - 1e-9) + 1) / 10;
            return (range.Start, time >= duration ? duration : Math.Min(duration, Math.Max(earliest, Tenth(time))));
        }
        var length = range.End - range.Start;
        var last = duration - length;
        if (time >= last || Tenth(time) >= last) return (last, duration);
        var start = Math.Max(0, Tenth(time));
        return (start, start + length);
    }

    private static bool ValidInterval(double start, double end, double duration) =>
        double.IsFinite(start) && double.IsFinite(end) && start >= 0 && end > start && end <= duration;

    /// <summary>
    /// A narration after one part of it is dragged on its lane to a project time: the same bounds
    /// for the lane's transient draft and the committed edit. A moved narration starts before the
    /// end of the video. A dragged start trims or uncovers the audio from the source's beginning
    /// and keeps the end where it is. A dragged end trims or uncovers the audio up to the end of
    /// the source. The narration stays at least 0.01 seconds long.
    /// </summary>
    public static StudioAudioClip NarrationTiming(
        StudioAudioClip clip, StudioLaneBlockPart part, double time, double projectDuration, double sourceDuration)
    {
        ArgumentNullException.ThrowIfNull(clip);
        var start = clip.ProjectStart;
        var end = Math.Min(clip.ProjectEnd, projectDuration);
        if (part == StudioLaneBlockPart.Start)
        {
            var from = Math.Clamp(time, Math.Max(0, start - clip.SourceStart), Math.Max(start, end - MinimumNarration));
            return clip with { ProjectStart = from, SourceStart = Math.Max(0, clip.SourceStart + (from - start)) };
        }

        if (part == StudioLaneBlockPart.End)
        {
            var shortest = Math.Min(clip.SourceEnd, clip.SourceStart + MinimumNarration);
            return clip with { SourceEnd = Math.Clamp(clip.SourceStart + (time - start), shortest, Math.Max(shortest, sourceDuration)) };
        }

        return clip with { ProjectStart = Math.Clamp(time, 0, Math.Max(0, projectDuration - Math.Min(MinimumNarration, end - start))) };
    }

    private const double MinimumNarration = 0.01;

    private static void RequirePlacement(StudioProject project, double start)
    {
        if (!double.IsFinite(start) || start < 0 || project.Timeline is not { Clips.Length: > 0 }
            || start >= StudioTimelineProjection.Duration(project))
            throw new StudioProjectInvalidException("Place the narration before the end of the video.");
    }

    internal static StudioProject Add(StudioProject project, StudioNarrationSource source, string name, double start)
    {
        RequirePlacement(project, start);
        var timeline = project.Timeline!;
        var clip = new StudioAudioClip
        {
            Id = Guid.NewGuid().ToString("D"), SourceId = source.Id, Name = name, ProjectStart = start, SourceEnd = source.Duration,
        };
        var updated = project with
        {
            SchemaVersion = Math.Max(3, project.SchemaVersion),
            Timeline = timeline with { AudioSources = [.. timeline.AudioSources ?? [], source], AudioClips = [.. timeline.AudioClips ?? [], clip] },
        };
        Validate(updated);
        return updated;
    }

    public static StudioProject Edit(StudioProject project, string clipId, bool? muted = null, double? volume = null,
        StudioTimeRange[]? silences = null, double? projectStart = null, double? sourceStart = null, double? sourceEnd = null, bool remove = false) =>
        EditWithCleanup(project, clipId, muted, volume, silences, projectStart, sourceStart, sourceEnd, remove);

    internal static StudioProject EditWithCleanup(StudioProject project, string clipId, bool? muted = null, double? volume = null,
        StudioTimeRange[]? silences = null, double? projectStart = null, double? sourceStart = null, double? sourceEnd = null,
        bool remove = false, StudioVoiceCleanup? voiceCleanup = null, StudioVoiceCleanup? systemCleanup = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var hasTiming = projectStart.HasValue || sourceStart.HasValue || sourceEnd.HasValue;
        var hasCleanup = voiceCleanup is not null || systemCleanup is not null;
        if (remove == (muted.HasValue || volume.HasValue || silences is not null || hasTiming || hasCleanup))
            throw new StudioProjectInvalidException("Supply audio edits or remove a narration, not both.");
        if (volume.HasValue && (!double.IsFinite(volume.Value) || volume is < 0 or > 1))
            throw new StudioProjectInvalidException("Volume must be between 0 and 1.");

        var timeline = project.Timeline ?? throw new StudioProjectInvalidException("The project needs a video timeline.");
        var recordings = timeline.AudioClips ?? [];
        if (recordings.FirstOrDefault(clip => clip.Id == clipId) is { } recording)
        {
            if (silences is not null) throw new StudioProjectInvalidException("Silences apply to original video audio only.");
            if (systemCleanup is not null) throw new StudioProjectInvalidException("Computer audio cleanup applies to video clips only.");
            if (projectStart is { } start && start != recording.ProjectStart) RequirePlacement(project, start);
            var replacement = recording with
            {
                ProjectStart = projectStart ?? recording.ProjectStart, SourceStart = sourceStart ?? recording.SourceStart,
                SourceEnd = sourceEnd ?? recording.SourceEnd, Muted = muted ?? recording.Muted, Volume = volume ?? recording.Volume,
                Cleanup = voiceCleanup ?? recording.Cleanup,
            };
            timeline = timeline with { AudioClips = remove ? recordings.Where(clip => clip.Id != clipId).ToArray()
                : recordings.Select(clip => clip.Id == clipId ? replacement : clip).ToArray() };
        }
        else
        {
            var video = timeline.Clips.FirstOrDefault(clip => clip.Id == clipId)
                ?? throw new StudioProjectInvalidException("No such audio or video clip.");
            if (remove || hasTiming) throw new StudioProjectInvalidException("Audio timing and removal apply to narration only.");
            var audio = video.Audio ?? project.Audio;
            audio = audio with { Muted = muted ?? audio.Muted, Volume = volume ?? audio.Volume, Silences = silences ?? audio.Silences };
            if (hasCleanup)
                audio = audio with { Cleanup = (audio.Cleanup ?? new()) with
                {
                    Microphone = voiceCleanup ?? audio.Cleanup?.Microphone,
                    System = systemCleanup ?? audio.Cleanup?.System,
                } };
            timeline = timeline with { Clips = timeline.Clips.Select(clip => clip.Id == clipId ? clip with { Audio = audio } : clip).ToArray() };
        }
        var result = project with { SchemaVersion = silences is { Length: > 0 } ? Math.Max(3, project.SchemaVersion) : project.SchemaVersion, Timeline = timeline };
        Validate(result);
        return result;
    }
}
