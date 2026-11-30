using System.Globalization;
using System.Text.RegularExpressions;

namespace TinyClips.Core.Studio;

/// <summary>
/// Repairs a planned project so its timeline and plan agree (studio-project-format.md section 17.4).
/// The result depends only on the input, so both platforms produce the same project, and reconciling a
/// reconciled project changes nothing.
/// </summary>
public static partial class StudioPlanReconciler
{
    public static StudioProject Reconcile(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.Plan is null)
        {
            return project;
        }

        var mediaSources = project.MediaSources ?? [];
        var clips = (project.Timeline?.Clips ?? []).ToArray();
        var original = project.Plan.Segments;

        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var takesById = new Dictionary<string, StudioPlanTake>(StringComparer.Ordinal);
        var states = new Dictionary<string, SegmentState>(StringComparer.Ordinal);
        foreach (var segment in original)
        {
            usedIds.Add(segment.Id);
            foreach (var take in segment.Takes)
            {
                usedIds.Add(take.Id);
                takesById.TryAdd(take.Id, take);
            }

            states.TryAdd(segment.Id, new SegmentState(segment));
        }

        string Unique(string id)
        {
            var candidate = id;
            for (var suffix = 2; !usedIds.Add(candidate); suffix++)
            {
                candidate = string.Create(CultureInfo.InvariantCulture, $"{id}-{suffix}");
            }

            return candidate;
        }

        // A run tagged with an ID that is already a take's gets a new segment; later runs of that tag follow it.
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var runSegmentIds = new List<string>();
        foreach (var run in Runs(clips).ToArray())
        {
            var first = clips[run.Start];
            var runClips = clips.AsSpan(run.Start, run.Length).ToArray();
            var key = aliases.GetValueOrDefault(run.SegmentId, run.SegmentId);
            SegmentState state;
            string takeId;
            if (key.Length == 0 || !states.ContainsKey(key))
            {
                // Steps 2 and 3: an untagged run, or one whose segment no longer exists.
                var segmentId = key.Length > 0 && !usedIds.Contains(key) ? key : Unique("segment-" + first.Id);
                usedIds.Add(segmentId);
                if (key.Length > 0 && segmentId != key)
                {
                    aliases[key] = segmentId;
                }

                state = new SegmentState(new StudioPlanSegment
                {
                    Id = segmentId,
                    Title = first.Name ?? string.Empty,
                    Status = StudioSegmentStatus.Recorded,
                });
                states.Add(segmentId, state);
                takeId = ChooseTake(state, runClips);
            }
            else if (states[key].HasRun)
            {
                // Step 4: a segment's second run becomes a segment of its own.
                var from = states[key].Segment;
                var segmentId = Unique("segment-" + first.Id);
                state = new SegmentState(new StudioPlanSegment
                {
                    Id = segmentId,
                    Title = from.Title,
                    Notes = from.Notes,
                    Script = from.Script,
                    Status = StudioSegmentStatus.Recorded,
                    Capture = from.Capture,
                    Recording = from.Recording,
                    Layout = from.Layout,
                });
                states.Add(segmentId, state);
                takeId = Unique("take-" + first.Id);
                var take = new StudioPlanTake
                {
                    Id = takeId,
                    Name = "Take 1",
                    CreatedAt = project.ModifiedAt,
                    Origin = first.TakeId is { } taggedId && takesById.TryGetValue(taggedId, out var tagged)
                        ? tagged.Origin
                        : StudioTakeOrigin.Imported,
                    SourceIds = DistinctSources(runClips),
                };
                state.Takes.Add(take);
                takesById.TryAdd(takeId, take);
            }
            else
            {
                state = states[key];
                takeId = ChooseTake(state, runClips);
            }

            state.HasRun = true;
            state.Status = StudioSegmentStatus.Recorded;
            state.ActiveTakeId = takeId;
            runSegmentIds.Add(state.Segment.Id);
            for (var i = run.Start; i < run.Start + run.Length; i++)
            {
                if (clips[i].SegmentId != state.Segment.Id || clips[i].TakeId != takeId)
                {
                    clips[i] = clips[i] with { SegmentId = state.Segment.Id, TakeId = takeId };
                }
            }
        }

        string ChooseTake(SegmentState state, StudioTimelineClip[] runClips)
        {
            // Step 5: the run's first tag naming one of the segment's takes wins.
            foreach (var clip in runClips)
            {
                if (clip.TakeId is { Length: > 0 } tagged && state.Takes.Any(take => take.Id == tagged))
                {
                    return tagged;
                }
            }

            var recreated = runClips.Select(static clip => clip.TakeId)
                .FirstOrDefault(id => !string.IsNullOrEmpty(id) && !usedIds.Contains(id));
            var takeId = recreated ?? Unique("take-" + runClips[0].Id);
            usedIds.Add(takeId);
            var take = new StudioPlanTake
            {
                Id = takeId,
                Name = string.Create(CultureInfo.InvariantCulture, $"Take {NextTakeNumber(state.Takes)}"),
                CreatedAt = project.ModifiedAt,
                Origin = StudioTakeOrigin.Imported,
                SourceIds = DistinctSources(runClips),
            };
            state.Takes.Add(take);
            takesById.TryAdd(takeId, take);
            return takeId;
        }

        var durations = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var source in mediaSources)
        {
            durations.TryAdd(source.Id, source.Sources.Screen.Duration);
        }

        bool IsUsable(StudioTimelineClip clip) =>
            durations.TryGetValue(clip.SourceId ?? string.Empty, out var duration)
            && double.IsFinite(clip.SourceStart) && double.IsFinite(clip.SourceEnd)
            && clip.SourceStart >= 0 && clip.SourceEnd > clip.SourceStart && clip.SourceEnd <= duration;

        StudioPlanSegment Finish(SegmentState state)
        {
            var takes = state.Takes.Select(take =>
            {
                // Step 6: a take on the timeline has no stash; a stash keeps only clips that can still play.
                StudioTimelineClip[]? stash = null;
                if (!(state.HasRun && take.Id == state.ActiveTakeId) && take.Clips is { Length: > 0 })
                {
                    stash = take.Clips
                        .Where(IsUsable)
                        .Select(clip => clip.SegmentId == state.Segment.Id && clip.TakeId == take.Id
                            ? clip
                            : clip with { SegmentId = state.Segment.Id, TakeId = take.Id })
                        .ToArray();
                    if (stash.Length == 0)
                    {
                        stash = null;
                    }
                }

                return ReferenceEquals(stash, take.Clips) ? take : take with { Clips = stash };
            }).ToArray();

            var status = state.Status;
            var activeTakeId = state.ActiveTakeId;
            if (!state.HasRun)
            {
                // Steps 8 and 9: without clips a segment is not recorded, unless it was set aside on purpose.
                if (status is StudioSegmentStatus.Recorded or StudioSegmentStatus.NotRecorded)
                {
                    status = StudioSegmentStatus.NotRecorded;
                    activeTakeId = null;
                }
                else if (activeTakeId is not null && takes.All(take => take.Id != activeTakeId))
                {
                    activeTakeId = null;
                }
            }

            return state.Segment with { Status = status, ActiveTakeId = activeTakeId, Takes = takes };
        }

        // Step 10: segments with runs follow the timeline; the others stay after the run they followed.
        var hasRun = runSegmentIds.ToHashSet(StringComparer.Ordinal);
        var unanchored = new List<string>();
        var anchored = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? anchor = null;
        foreach (var segment in original)
        {
            if (hasRun.Contains(segment.Id))
            {
                anchor = segment.Id;
            }
            else if (anchor is null)
            {
                unanchored.Add(segment.Id);
            }
            else
            {
                if (!anchored.TryGetValue(anchor, out var followers))
                {
                    anchored[anchor] = followers = [];
                }

                followers.Add(segment.Id);
            }
        }

        var order = new List<string>(unanchored);
        foreach (var segmentId in runSegmentIds)
        {
            order.Add(segmentId);
            if (anchored.TryGetValue(segmentId, out var followers))
            {
                order.AddRange(followers);
            }
        }

        return project with
        {
            MediaSources = mediaSources,
            Timeline = (project.Timeline ?? new StudioTimeline()) with { Clips = clips },
            Plan = project.Plan with { Segments = order.Select(id => Finish(states[id])).ToArray() },
        };
    }

    private static IEnumerable<(string SegmentId, int Start, int Length)> Runs(StudioTimelineClip[] clips)
    {
        var start = 0;
        for (var i = 1; i <= clips.Length; i++)
        {
            if (i == clips.Length || (clips[i].SegmentId ?? string.Empty) != (clips[start].SegmentId ?? string.Empty))
            {
                if (i > start)
                {
                    yield return (clips[start].SegmentId ?? string.Empty, start, i - start);
                }

                start = i;
            }
        }
    }

    private static string[] DistinctSources(IEnumerable<StudioTimelineClip> clips) =>
        clips.Select(static clip => clip.SourceId).Where(static id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>One more than the highest N among takes named "Take N", or 1.</summary>
    internal static long NextTakeNumber(IEnumerable<StudioPlanTake> takes)
    {
        var highest = 0L;
        foreach (var take in takes)
        {
            var match = TakeNameRegex().Match(take.Name ?? string.Empty);
            if (match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                highest = Math.Max(highest, number);
            }
        }

        return highest == long.MaxValue ? highest : highest + 1;
    }

    [GeneratedRegex("^Take ([0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex TakeNameRegex();

    private sealed class SegmentState(StudioPlanSegment segment)
    {
        public StudioPlanSegment Segment { get; } = segment;
        public List<StudioPlanTake> Takes { get; } = [.. segment.Takes];
        public StudioSegmentStatus Status { get; set; } = segment.Status;
        public string? ActiveTakeId { get; set; } = segment.ActiveTakeId;
        public bool HasRun { get; set; }
    }
}
