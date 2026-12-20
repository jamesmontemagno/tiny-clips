using System.Globalization;

namespace TinyClips.Core.Studio;

/// <summary>Whether a segment belongs in the video, is set aside for now, or is left out of this cut.</summary>
public enum StudioSegmentInclusion
{
    Include,
    Skip,
    Exclude,
}

/// <summary>The editable planning fields of a segment.</summary>
public sealed record StudioSegmentDetails
{
    public string Title { get; init; } = string.Empty;
    public string? Notes { get; init; }
    public string? Script { get; init; }
    public StudioPlanCapture? Capture { get; init; }
    public StudioPlanRecording? Recording { get; init; }
    public StudioLayout? Layout { get; init; }

    public static StudioSegmentDetails From(StudioPlanSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return new()
        {
            Title = segment.Title,
            Notes = segment.Notes,
            Script = segment.Script,
            Capture = segment.Capture,
            Recording = segment.Recording,
            Layout = segment.Layout,
        };
    }

    public static StudioSegmentDetails From(StudioPlanTemplateSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return new()
        {
            Title = segment.Title,
            Notes = segment.Notes,
            Script = segment.Script,
            Capture = segment.Capture,
            Recording = segment.Recording,
            Layout = segment.Layout,
        };
    }
}

/// <summary>
/// Plan operations on a v2 project. Each returns a reconciled project and leaves media files alone;
/// only <see cref="DeleteTake"/> drops media sources, which the caller then deletes from disk.
/// Invalid requests throw <see cref="StudioProjectInvalidException"/> with a message for the user.
/// </summary>
public static class StudioPlanEditing
{
    public static string NewSegmentId() => "segment-" + Guid.NewGuid().ToString("D");

    public static string NewTakeId() => "take-" + Guid.NewGuid().ToString("D");

    public static string DisplayTitle(StudioPlanSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return string.IsNullOrWhiteSpace(segment.Title) ? StudioPlanTemplate.UntitledSegment : segment.Title;
    }

    /// <summary>Turns an unplanned timeline into a plan: each run of clips from one source becomes a recorded segment.</summary>
    public static StudioProject CreatePlan(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.SchemaVersion < 2 || project.MediaSources is null || project.Timeline is null)
            throw new StudioProjectInvalidException("Convert this recording to a timeline project before planning it.");
        if (project.Plan is not null)
            throw new StudioProjectInvalidException("This project already has a plan.");

        var sources = SourcesById(project);
        var clips = project.Timeline.Clips.ToArray();
        var segments = new List<StudioPlanSegment>();
        for (var start = 0; start < clips.Length;)
        {
            var first = clips[start];
            var end = start + 1;
            while (end < clips.Length && clips[end].SourceId == first.SourceId) end++;
            var segmentId = "segment-" + first.Id;
            var takeId = "take-" + first.Id;
            for (var i = start; i < end; i++) clips[i] = clips[i] with { SegmentId = segmentId, TakeId = takeId };
            segments.Add(new StudioPlanSegment
            {
                Id = segmentId,
                Title = StudioPlanTemplate.Shorten(first.Name ?? string.Empty, StudioPlanTemplate.MaxTitleLength),
                Status = StudioSegmentStatus.Recorded,
                Takes =
                [
                    new StudioPlanTake
                    {
                        Id = takeId,
                        Name = "Take 1",
                        CreatedAt = project.ModifiedAt,
                        Origin = OriginOf(sources.GetValueOrDefault(first.SourceId)),
                        SourceIds = [first.SourceId],
                    },
                ],
                ActiveTakeId = takeId,
            });
            start = end;
        }

        return StudioPlanReconciler.Reconcile(project with
        {
            Plan = new StudioPlan { Segments = segments.ToArray() },
            Timeline = project.Timeline with { Clips = clips },
        });
    }

    public static StudioProject AddSegment(StudioProject project, StudioSegmentDetails details, int? index, out string segmentId)
    {
        ArgumentNullException.ThrowIfNull(details);
        var result = AddSegments(project, [details], index, out var ids);
        segmentId = ids[0];
        return result;
    }

    /// <summary>Adds segments still to record at a plan position, or at the end.</summary>
    public static StudioProject AddSegments(
        StudioProject project, IReadOnlyList<StudioSegmentDetails> details, int? index, out string[] segmentIds)
    {
        ArgumentNullException.ThrowIfNull(details);
        var plan = RequirePlan(project);
        var added = details.Select(item =>
        {
            var normalized = Normalize(item, null);
            return new StudioPlanSegment
            {
                Id = NewSegmentId(),
                Title = normalized.Title,
                Notes = normalized.Notes,
                Script = normalized.Script,
                Capture = normalized.Capture,
                Recording = normalized.Recording,
                Layout = normalized.Layout,
                Status = StudioSegmentStatus.NotRecorded,
            };
        }).ToArray();
        return InsertSegments(project, plan, added, index, out segmentIds);
    }

    public static StudioProject ApplyTemplate(StudioProject project, StudioPlanTemplate template, int? index, out string[] segmentIds)
    {
        ArgumentNullException.ThrowIfNull(template);
        var plan = RequirePlan(project);
        return InsertSegments(project, plan, template.CreateSegments(NewSegmentId), index, out segmentIds);
    }

    /// <summary>Changes a segment's planning fields. Its takes, status and timeline clips stay as they are.</summary>
    public static StudioProject UpdateSegment(StudioProject project, string segmentId, StudioSegmentDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        var plan = RequirePlan(project);
        var index = IndexOf(plan, segmentId);
        var previous = plan.Segments[index];
        var normalized = Normalize(details, previous);
        var updated = previous with
        {
            Title = normalized.Title,
            Notes = normalized.Notes,
            Script = normalized.Script,
            Capture = normalized.Capture,
            Recording = normalized.Recording,
            Layout = normalized.Layout,
        };
        return updated == previous ? project : StudioPlanReconciler.Reconcile(WithSegment(project, index, updated));
    }

    public static StudioProject SetHighlight(StudioProject project, string segmentId, string? id, string? name, StudioHighlightRange range)
    {
        var plan = RequirePlan(project);
        var index = IndexOf(plan, segmentId);
        var segment = plan.Segments[index];
        var highlights = (segment.Highlights ?? []).ToList();
        var existing = highlights.FindIndex(item => item.Id == id);
        if (id is not null && existing < 0) return project;
        if (name is null)
        {
            if (existing < 0) return project;
            highlights.RemoveAt(existing);
        }
        else
        {
            var updated = StudioStepHighlights.Mark(project, segmentId, id, name, range);
            if (existing < 0) highlights.Add(updated);
            else if (highlights[existing] == updated) return project;
            else highlights[existing] = updated;
        }
        return WithSegment(project, index, segment with { Highlights = highlights.ToArray() });
    }

    /// <summary>Moves a segment in the plan and its clips with it, keeping the timeline in plan order.</summary>
    public static StudioProject MoveSegment(StudioProject project, string segmentId, int index)
    {
        var plan = RequirePlan(project);
        var from = IndexOf(plan, segmentId);
        var to = Math.Clamp(index, 0, plan.Segments.Length - 1);
        if (from == to) return project;

        var segments = plan.Segments.ToList();
        var moving = segments[from];
        segments.RemoveAt(from);
        segments.Insert(to, moving);
        var timeline = TimelineOf(project);
        var known = segments.Select(static segment => segment.Id).ToHashSet(StringComparer.Ordinal);
        var clips = segments
            .SelectMany(segment => timeline.Clips.Where(clip => clip.SegmentId == segment.Id))
            .Concat(timeline.Clips.Where(clip => clip.SegmentId is null || !known.Contains(clip.SegmentId)))
            .ToList();
        return StudioPlanReconciler.Reconcile(project with
        {
            Plan = plan with { Segments = segments.ToArray() },
            Timeline = timeline with { Clips = FirstCut(clips) },
        });
    }

    /// <summary>Removes a segment and its clips. Its media stays in the project, so the removal can be undone.</summary>
    public static StudioProject RemoveSegment(StudioProject project, string segmentId)
    {
        var plan = RequirePlan(project);
        var index = IndexOf(plan, segmentId);
        var timeline = TimelineOf(project);
        return StudioPlanReconciler.Reconcile(project with
        {
            Plan = plan with { Segments = [.. plan.Segments[..index], .. plan.Segments[(index + 1)..]] },
            Timeline = timeline with { Clips = FirstCut(timeline.Clips.Where(clip => clip.SegmentId != segmentId).ToList()) },
        });
    }

    /// <summary>
    /// Skipping or excluding a segment takes its clips off the timeline and keeps them with the take;
    /// including it again puts that take back where the segment belongs.
    /// </summary>
    public static StudioProject SetSegmentInclusion(StudioProject project, string segmentId, StudioSegmentInclusion inclusion)
    {
        var plan = RequirePlan(project);
        var index = IndexOf(plan, segmentId);
        var segment = plan.Segments[index];
        switch (inclusion)
        {
            case StudioSegmentInclusion.Skip or StudioSegmentInclusion.Exclude:
                var status = inclusion == StudioSegmentInclusion.Skip ? StudioSegmentStatus.Skipped : StudioSegmentStatus.Excluded;
                if (segment.Status == status) return project;
                var parked = TakeOffTimeline(project, index);
                return StudioPlanReconciler.Reconcile(WithSegment(parked, index, parked.Plan!.Segments[index] with { Status = status }));
            case StudioSegmentInclusion.Include:
                if (segment.Status is not (StudioSegmentStatus.Skipped or StudioSegmentStatus.Excluded)) return project;
                var take = segment.ActiveTake ?? Newest(segment.Takes);
                var restored = take is null ? null : Restore(project, index, take.Id);
                return StudioPlanReconciler.Reconcile(restored ?? WithSegment(project, index, segment with
                {
                    Status = StudioSegmentStatus.NotRecorded,
                    ActiveTakeId = null,
                }));
            default:
                throw new ArgumentOutOfRangeException(nameof(inclusion));
        }
    }

    /// <summary>Makes a take the segment's active take, swapping it onto the timeline when the segment is recorded.</summary>
    public static StudioProject SelectTake(StudioProject project, string segmentId, string takeId)
    {
        var plan = RequirePlan(project);
        var index = IndexOf(plan, segmentId);
        var segment = plan.Segments[index];
        RequireTake(segment, takeId);
        var onTimeline = TimelineOf(project).Clips.Any(clip => clip.SegmentId == segmentId);
        if (segment.Status is StudioSegmentStatus.Skipped or StudioSegmentStatus.Excluded)
        {
            return segment.ActiveTakeId == takeId
                ? project
                : StudioPlanReconciler.Reconcile(WithSegment(project, index, segment with { ActiveTakeId = takeId }));
        }
        if (onTimeline && segment.ActiveTakeId == takeId) return project;

        var restored = Restore(TakeOffTimeline(project, index), index, takeId)
            ?? throw new StudioProjectInvalidException("This take's recordings are no longer in the project.");
        return StudioPlanReconciler.Reconcile(restored);
    }

    /// <summary>
    /// Deletes a take and drops the media sources nothing else uses. The next newest take replaces it on the
    /// timeline. The caller deletes <paramref name="removedSourceIds"/>' files, so this cannot be undone.
    /// </summary>
    public static StudioProject DeleteTake(StudioProject project, string segmentId, string takeId, out string[] removedSourceIds)
    {
        var plan = RequirePlan(project);
        var index = IndexOf(plan, segmentId);
        var segment = plan.Segments[index];
        var take = RequireTake(segment, takeId);
        var timeline = TimelineOf(project);
        var run = timeline.Clips.Where(clip => clip.SegmentId == segmentId).ToArray();
        var onTimeline = run.Length > 0 && (run.Any(clip => clip.TakeId == takeId) || segment.ActiveTakeId == takeId);
        var takes = segment.Takes.Where(item => item.Id != takeId).ToArray();
        var next = Newest(takes);
        var result = WithSegment(
            onTimeline ? project with { Timeline = timeline with { Clips = FirstCut(timeline.Clips.Where(clip => clip.SegmentId != segmentId).ToList()) } } : project,
            index,
            segment with
            {
                Takes = takes,
                Status = onTimeline ? StudioSegmentStatus.NotRecorded : segment.Status,
                ActiveTakeId = segment.ActiveTakeId == takeId ? next?.Id : segment.ActiveTakeId,
            });
        if (onTimeline && next is not null)
        {
            result = Restore(result, index, next.Id) ?? result;
        }

        var candidates = take.SourceIds
            .Concat(take.Clips?.Select(static clip => clip.SourceId) ?? [])
            .Concat(onTimeline ? run.Select(static clip => clip.SourceId) : [])
            .ToHashSet(StringComparer.Ordinal);
        var referenced = ReferencedSources(result);
        var removed = (result.MediaSources ?? []).Where(source => candidates.Contains(source.Id) && !referenced.Contains(source.Id)).ToArray();
        var removedIds = removed.Select(static source => source.Id).ToHashSet(StringComparer.Ordinal);
        removedSourceIds = [.. removedIds];
        if (removed.Length > 0)
        {
            var remaining = result.MediaSources!.Where(source => !removedIds.Contains(source.Id)).ToArray();
            result = result with { MediaSources = remaining, Sources = Reanchor(result, removed, remaining) };
        }
        return StudioPlanReconciler.Reconcile(result);
    }

    /// <summary>
    /// Lands a newly recorded or imported take on a segment. <paramref name="project"/> already holds the take's
    /// media sources; its previous take is kept with the segment.
    /// </summary>
    public static StudioProject LandTake(
        StudioProject project,
        string segmentId,
        IReadOnlyList<StudioTimelineClip> clips,
        StudioTakeOrigin origin,
        DateTimeOffset createdAt,
        out string takeId)
    {
        ArgumentNullException.ThrowIfNull(clips);
        var plan = RequirePlan(project);
        var index = IndexOf(plan, segmentId);
        if (clips.Count == 0) throw new StudioProjectInvalidException("The take has nothing to add to the timeline.");

        var sources = SourcesById(project);
        if (clips.Any(clip => !sources.ContainsKey(clip.SourceId)))
            throw new StudioProjectInvalidException("The take's recording is not in the project.");
        var parked = TakeOffTimeline(project, index);
        var segment = parked.Plan!.Segments[index];
        var id = NewTakeId();
        var name = DisplayTitle(segment);
        var run = clips.Select(clip => WithLayout(clip, segment.Layout, sources) with
        {
            Name = name,
            SegmentId = segmentId,
            TakeId = id,
        }).ToList();
        var take = new StudioPlanTake
        {
            Id = id,
            Name = string.Create(CultureInfo.InvariantCulture, $"Take {StudioPlanReconciler.NextTakeNumber(segment.Takes)}"),
            CreatedAt = createdAt,
            Origin = origin,
            SourceIds = run.Select(static clip => clip.SourceId).Distinct(StringComparer.Ordinal).ToArray(),
        };
        var remaining = TimelineOf(parked).Clips.ToList();
        remaining.InsertRange(Slot(remaining, parked.Plan, index), run);
        takeId = id;
        return StudioPlanReconciler.Reconcile(WithSegment(
            parked with { Timeline = TimelineOf(parked) with { Clips = FirstCut(remaining) } },
            index,
            segment with
            {
                Status = StudioSegmentStatus.Recorded,
                Takes = [.. segment.Takes, take],
                ActiveTakeId = id,
            }));
    }

    /// <summary>
    /// Places imported clips on a planned timeline. Each becomes a recorded segment of its own, inserted at a run
    /// boundary so no segment is split.
    /// </summary>
    public static StudioProject PlaceImports(
        StudioProject project, IReadOnlyList<StudioTimelineClip> imported, int index, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(imported);
        var plan = RequirePlan(project);
        var timeline = TimelineOf(project);
        var sources = SourcesById(project);
        var at = SnapInsertionIndex(timeline.Clips, index);
        var planAt = plan.Segments.Length;
        if (at < timeline.Clips.Length && timeline.Clips[at].SegmentId is { } nextId)
        {
            var found = Array.FindIndex(plan.Segments, segment => segment.Id == nextId);
            if (found >= 0) planAt = found;
        }

        var segments = new List<StudioPlanSegment>();
        var run = new List<StudioTimelineClip>();
        foreach (var clip in imported)
        {
            var segmentId = NewSegmentId();
            var takeId = NewTakeId();
            segments.Add(new StudioPlanSegment
            {
                Id = segmentId,
                Title = StudioPlanTemplate.Shorten(clip.Name ?? string.Empty, StudioPlanTemplate.MaxTitleLength),
                Status = StudioSegmentStatus.Recorded,
                Takes =
                [
                    new StudioPlanTake
                    {
                        Id = takeId,
                        Name = "Take 1",
                        CreatedAt = createdAt,
                        Origin = OriginOf(sources.GetValueOrDefault(clip.SourceId)),
                        SourceIds = [clip.SourceId],
                    },
                ],
                ActiveTakeId = takeId,
            });
            run.Add(clip with { SegmentId = segmentId, TakeId = takeId });
        }

        var clips = timeline.Clips.ToList();
        clips.InsertRange(at, run);
        return StudioPlanReconciler.Reconcile(project with
        {
            Plan = plan with { Segments = [.. plan.Segments[..planAt], .. segments, .. plan.Segments[planAt..]] },
            Timeline = timeline with { Clips = FirstCut(clips) },
        });
    }

    /// <summary>Moves an index that falls inside a segment's run to the end of that run.</summary>
    public static int SnapInsertionIndex(IReadOnlyList<StudioTimelineClip> clips, int index)
    {
        ArgumentNullException.ThrowIfNull(clips);
        var at = Math.Clamp(index, 0, clips.Count);
        while (at > 0 && at < clips.Count && clips[at - 1].SegmentId is { } segmentId && clips[at].SegmentId == segmentId)
        {
            at++;
        }
        return at;
    }

    /// <summary>The run boundary nearest a project time.</summary>
    public static int InsertionIndexAtProjectTime(StudioProject project, double projectTime)
    {
        ArgumentNullException.ThrowIfNull(project);
        var timeline = TimelineOf(project);
        if (timeline.Clips.Length == 0 || !double.IsFinite(projectTime)) return timeline.Clips.Length;
        var map = new StudioTimelineMap(timeline, project.MediaSources ?? []);
        var index = 0;
        for (var i = 0; i < map.Clips.Count; i++)
        {
            if (projectTime >= (map.Clips[i].ProjectStart + map.Clips[i].ProjectEnd) / 2) index = i + 1;
        }
        var snapped = SnapInsertionIndex(timeline.Clips, index);
        var runStart = index;
        while (runStart > 0 && runStart < timeline.Clips.Length && timeline.Clips[runStart - 1].SegmentId is { } segmentId
            && timeline.Clips[runStart].SegmentId == segmentId)
        {
            runStart--;
        }

        // Inside a run, choose whichever of its two boundaries is closer.
        if (snapped != index && runStart != index)
        {
            var start = map.Clips[runStart].ProjectStart;
            var end = map.Clips[snapped - 1].ProjectEnd;
            return projectTime - start < end - projectTime ? runStart : snapped;
        }
        return snapped;
    }

    public static string? FirstRunClipId(StudioProject project, string segmentId)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.Timeline?.Clips.FirstOrDefault(clip => clip.SegmentId == segmentId)?.Id;
    }

    /// <summary>
    /// The staged project with its imported clips taken off again, so a plan can put them where they go.
    /// Staging reads the proposal back through the format, which reconciles a plan, so each run of new
    /// clips arrives in a segment of its own; those segments go too, or their takes would keep the
    /// recordings referenced after the clips moved.
    /// </summary>
    public static StudioProject WithoutStagedClips(StudioPreparedTimelineEdit prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        var proposed = prepared.ProposedProject;
        var timeline = proposed.Timeline ?? throw new StudioProjectInvalidException("Nothing was added to the timeline.");
        var ids = prepared.ImportedClips.Select(clip => clip.Id).ToHashSet(StringComparer.Ordinal);
        var staged = timeline.Clips
            .Where(clip => ids.Contains(clip.Id) && clip.SegmentId is not null)
            .Select(clip => clip.SegmentId!)
            .ToHashSet(StringComparer.Ordinal);
        var kept = timeline.Clips
            .Where(clip => !ids.Contains(clip.Id) && clip.SegmentId is not null)
            .Select(clip => clip.SegmentId!)
            .ToHashSet(StringComparer.Ordinal);
        staged.ExceptWith(kept);
        var basis = proposed with { Timeline = timeline with { Clips = timeline.Clips.Where(clip => !ids.Contains(clip.Id)).ToArray() } };
        return basis.Plan is { } plan && staged.Count > 0
            ? basis with { Plan = plan with { Segments = plan.Segments.Where(segment => !staged.Contains(segment.Id)).ToArray() } }
            : basis;
    }

    /// <summary>The first and last timeline index of a segment's run, or null when it has no clips.</summary>
    public static (int Start, int End)? RunRange(StudioTimeline timeline, string segmentId)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        var start = Array.FindIndex(timeline.Clips, clip => clip.SegmentId == segmentId);
        if (start < 0) return null;
        var end = start;
        while (end + 1 < timeline.Clips.Length && timeline.Clips[end + 1].SegmentId == segmentId) end++;
        return (start, end);
    }

    internal static StudioSegmentDetails Normalize(StudioSegmentDetails details, StudioPlanSegment? previous)
    {
        ArgumentNullException.ThrowIfNull(details);
        // Only changed fields are checked, so a project with longer text from elsewhere stays editable.
        var title = details.Title ?? string.Empty;
        if (title != previous?.Title && StudioPlanTemplate.Length(title) > StudioPlanTemplate.MaxTitleLength)
        {
            throw new StudioProjectInvalidException(string.Create(CultureInfo.InvariantCulture,
                $"A segment title can be at most {StudioPlanTemplate.MaxTitleLength} characters."));
        }
        if (details.Layout is { } layout && layout != previous?.Layout && !Enum.IsDefined(layout))
        {
            throw new StudioProjectInvalidException("Choose a layout this version of TinyClips supports.");
        }

        return new StudioSegmentDetails
        {
            Title = title,
            Notes = Text(details.Notes, previous?.Notes, StudioPlanTemplate.MaxNotesLength, "Notes"),
            Script = Text(details.Script, previous?.Script, StudioPlanTemplate.MaxScriptLength, "A script"),
            Capture = details.Capture == previous?.Capture ? details.Capture : NormalizeCapture(details.Capture),
            Recording = details.Recording == previous?.Recording ? details.Recording : NormalizeRecording(details.Recording),
            Layout = details.Layout,
        };
    }

    private static StudioProject InsertSegments(
        StudioProject project, StudioPlan plan, StudioPlanSegment[] added, int? index, out string[] segmentIds)
    {
        if (added.Length == 0) throw new StudioProjectInvalidException("Add at least one segment.");
        if (plan.Segments.Length + added.Length > StudioPlanTemplate.MaxSegments)
        {
            throw new StudioProjectInvalidException(string.Create(CultureInfo.InvariantCulture,
                $"A plan can have at most {StudioPlanTemplate.MaxSegments} segments."));
        }
        var at = Math.Clamp(index ?? plan.Segments.Length, 0, plan.Segments.Length);
        segmentIds = added.Select(static segment => segment.Id).ToArray();
        return StudioPlanReconciler.Reconcile(project with
        {
            Plan = plan with { Segments = [.. plan.Segments[..at], .. added, .. plan.Segments[at..]] },
        });
    }

    /// <summary>Takes a segment's clips off the timeline and keeps them with the take they came from.</summary>
    private static StudioProject TakeOffTimeline(StudioProject project, int index)
    {
        var segment = project.Plan!.Segments[index];
        var timeline = TimelineOf(project);
        var run = timeline.Clips.Where(clip => clip.SegmentId == segment.Id).ToArray();
        if (run.Length == 0) return project;
        var takeId = run[0].TakeId is { } tagged && segment.Takes.Any(take => take.Id == tagged)
            ? tagged
            : segment.ActiveTakeId;
        return WithSegment(
            project with { Timeline = timeline with { Clips = FirstCut(timeline.Clips.Where(clip => clip.SegmentId != segment.Id).ToList()) } },
            index,
            segment with
            {
                Takes = segment.Takes.Select(take => take.Id == takeId ? take with { Clips = run } : take).ToArray(),
                ActiveTakeId = takeId,
            });
    }

    /// <summary>Puts a take on the timeline in its segment's slot, or returns null when none of its media remains.</summary>
    private static StudioProject? Restore(StudioProject project, int index, string takeId)
    {
        var segment = project.Plan!.Segments[index];
        var take = RequireTake(segment, takeId);
        var timeline = TimelineOf(project);
        var remaining = timeline.Clips.Where(clip => clip.SegmentId != segment.Id).ToList();
        var sources = SourcesById(project);
        var used = sources.Keys.Concat(remaining.Select(static clip => clip.Id)).ToHashSet(StringComparer.Ordinal);
        var run = new List<StudioTimelineClip>();
        foreach (var clip in take.Clips ?? [])
        {
            if (!IsUsable(clip, sources)) continue;
            var id = clip.Id;
            if (string.IsNullOrWhiteSpace(id) || !used.Add(id))
            {
                id = Guid.NewGuid().ToString("D");
                used.Add(id);
            }
            run.Add(clip with { Id = id, SegmentId = segment.Id, TakeId = take.Id });
        }
        if (run.Count == 0)
        {
            var source = take.SourceIds
                .Select(id => sources.GetValueOrDefault(id))
                .FirstOrDefault(static source => source is not null
                    && double.IsFinite(source.Sources.Screen.Duration) && source.Sources.Screen.Duration > 0);
            if (source is null) return null;
            run.Add(FreshClip(project, segment, take.Id, source));
        }

        remaining.InsertRange(Slot(remaining, project.Plan, index), run);
        return WithSegment(
            project with { Timeline = timeline with { Clips = FirstCut(remaining) } },
            index,
            segment with
            {
                Status = StudioSegmentStatus.Recorded,
                ActiveTakeId = take.Id,
                Takes = segment.Takes.Select(item => item.Id == take.Id ? item with { Clips = null } : item).ToArray(),
            });
    }

    /// <summary>Where a segment's clips go: after the nearest earlier segment that has clips, or first.</summary>
    private static int Slot(IReadOnlyList<StudioTimelineClip> clips, StudioPlan plan, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            var segmentId = plan.Segments[i].Id;
            for (var j = clips.Count - 1; j >= 0; j--)
            {
                if (clips[j].SegmentId == segmentId) return j + 1;
            }
        }
        return 0;
    }

    private static StudioTimelineClip FreshClip(StudioProject project, StudioPlanSegment segment, string takeId, StudioMediaSource source) => new()
    {
        Id = Guid.NewGuid().ToString("D"),
        SourceId = source.Id,
        Name = DisplayTitle(segment),
        SegmentId = segment.Id,
        TakeId = takeId,
        SourceEnd = source.Sources.Screen.Duration,
        Screen = project.Screen with { Crop = null },
        Camera = new(),
        Scenes =
        [
            new()
            {
                Layout = source.Sources.Camera is null ? StudioLayout.Screen : segment.Layout ?? StudioLayout.Bubble,
            },
        ],
        Zooms = [],
        Audio = new(),
        Overlays = new() { Branding = project.Overlays.Branding },
        Captions = new(),
    };

    private static StudioTimelineClip WithLayout(
        StudioTimelineClip clip, StudioLayout? layout, IReadOnlyDictionary<string, StudioMediaSource> sources)
    {
        if (layout is not { } chosen
            || !sources.TryGetValue(clip.SourceId, out var source)
            || source.Sources.Camera is null
            || clip.Scenes is { Length: > 1 })
        {
            return clip;
        }
        return clip with { Scenes = [(clip.Scenes is { Length: 1 } scenes ? scenes[0] : new StudioScene()) with { Layout = chosen }] };
    }

    private static StudioSources Reanchor(StudioProject project, StudioMediaSource[] removed, StudioMediaSource[] remaining)
    {
        // The root sources anchor the canvas and own their files, so move them off media that is going away.
        var file = project.Sources.Screen.File;
        if (!removed.Any(source => string.Equals(source.Sources.Screen.File, file, StringComparison.OrdinalIgnoreCase)))
        {
            return project.Sources;
        }
        var firstClipSource = project.Timeline?.Clips.FirstOrDefault()?.SourceId;
        return (remaining.FirstOrDefault(source => source.Id == firstClipSource) ?? remaining.FirstOrDefault())?.Sources
            ?? new StudioSources();
    }

    private static HashSet<string> ReferencedSources(StudioProject project)
    {
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clip in project.Timeline?.Clips ?? []) referenced.Add(clip.SourceId);
        foreach (var take in project.Plan?.Segments.SelectMany(static segment => segment.Takes) ?? [])
        {
            referenced.UnionWith(take.SourceIds);
            foreach (var clip in take.Clips ?? []) referenced.Add(clip.SourceId);
        }
        return referenced;
    }

    private static bool IsUsable(StudioTimelineClip clip, IReadOnlyDictionary<string, StudioMediaSource> sources) =>
        sources.TryGetValue(clip.SourceId ?? string.Empty, out var source)
        && double.IsFinite(clip.SourceStart) && double.IsFinite(clip.SourceEnd)
        && clip.SourceStart >= 0 && clip.SourceEnd > clip.SourceStart
        && clip.SourceEnd <= source.Sources.Screen.Duration;

    private static StudioTakeOrigin OriginOf(StudioMediaSource? source) =>
        source is not null && (source.Kind == StudioMediaSourceKind.NativeRecording
            || source.ExtensionData.ContainsKey(StudioTakeLinkage.TakeProjectIdKey))
            ? StudioTakeOrigin.Recorded
            : StudioTakeOrigin.Imported;

    private static StudioPlanTake? Newest(IReadOnlyList<StudioPlanTake> takes) =>
        takes.Count == 0 ? null : takes.Select(static (take, index) => (take, index)).MaxBy(static item => (item.take.CreatedAt, item.index)).take;

    private static StudioTimelineClip[] FirstCut(List<StudioTimelineClip> clips)
    {
        if (clips.Count > 0 && clips[0].TransitionIn != StudioClipTransition.Cut)
        {
            clips[0] = clips[0] with { TransitionIn = StudioClipTransition.Cut };
        }
        return clips.ToArray();
    }

    private static StudioProject WithSegment(StudioProject project, int index, StudioPlanSegment segment)
    {
        var segments = project.Plan!.Segments.ToArray();
        segments[index] = segment;
        return project with { Plan = project.Plan with { Segments = segments } };
    }

    private static StudioTimeline TimelineOf(StudioProject project) => project.Timeline ?? new StudioTimeline();

    private static Dictionary<string, StudioMediaSource> SourcesById(StudioProject project)
    {
        var sources = new Dictionary<string, StudioMediaSource>(StringComparer.Ordinal);
        foreach (var source in project.MediaSources ?? []) sources.TryAdd(source.Id, source);
        return sources;
    }

    private static StudioPlan RequirePlan(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.SchemaVersion < 2 || project.Plan is null)
            throw new StudioProjectInvalidException("This project doesn't have a plan.");
        return project.Plan;
    }

    private static int IndexOf(StudioPlan plan, string segmentId)
    {
        var index = Array.FindIndex(plan.Segments, segment => segment.Id == segmentId);
        return index >= 0 ? index : throw new StudioProjectInvalidException("That segment is no longer in the plan.");
    }

    private static StudioPlanTake RequireTake(StudioPlanSegment segment, string takeId) =>
        segment.Takes.FirstOrDefault(take => take.Id == takeId)
        ?? throw new StudioProjectInvalidException("That take is no longer in this segment.");

    private static string? Text(string? value, string? previous, int maximum, string label)
    {
        var text = string.IsNullOrEmpty(value) ? null : value;
        if (text is not null && text != previous && StudioPlanTemplate.Length(text) > maximum)
        {
            throw new StudioProjectInvalidException(string.Create(CultureInfo.InvariantCulture,
                $"{label} can be at most {maximum:N0} characters."));
        }
        return text;
    }

    private static string? Hint(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (StudioPlanTemplate.Length(value) > StudioPlanTemplate.MaxDeviceLength)
        {
            throw new StudioProjectInvalidException(string.Create(CultureInfo.InvariantCulture,
                $"{label} can be at most {StudioPlanTemplate.MaxDeviceLength} characters."));
        }
        return value;
    }

    private static StudioPlanCapture? NormalizeCapture(StudioPlanCapture? capture)
    {
        if (capture is null) return null;
        if (!Enum.IsDefined(capture.Mode))
            throw new StudioProjectInvalidException("Choose a capture mode this version of TinyClips supports.");
        var display = capture.Display is { } chosen ? chosen with { Name = Hint(chosen.Name, "A display name") } : null;
        if (display is { Index: < 0 }) throw new StudioProjectInvalidException("A display number can't be negative.");
        if (display is { Name: null, Index: null, ExtensionData.Count: 0 }) display = null;
        var window = capture.Window is { } target
            ? target with
            {
                AppName = Hint(target.AppName, "An app name"),
                TitleContains = Hint(target.TitleContains, "A window title"),
            }
            : null;
        if (window is { AppName: null, TitleContains: null, ExtensionData.Count: 0 }) window = null;
        if (capture.Region is { IsValid: false } && capture.Mode != StudioCaptureMode.Camera)
            throw new StudioProjectInvalidException("Choose a region inside the display.");
        // A camera-only segment records no display, window or region, so none is kept for it.
        var normalized = capture.Mode == StudioCaptureMode.Camera
            ? capture with { Display = null, Window = null, Region = null }
            : capture with { Display = display, Window = window };
        return normalized is { Mode: StudioCaptureMode.Ask, Display: null, Window: null, Region: null, ExtensionData.Count: 0 }
            ? null
            : normalized;
    }

    private static StudioPlanRecording? NormalizeRecording(StudioPlanRecording? recording)
    {
        if (recording is null) return null;
        var normalized = recording with
        {
            MicrophoneDevice = Hint(recording.MicrophoneDevice, "A microphone name"),
            CameraDevice = Hint(recording.CameraDevice, "A camera name"),
        };
        return normalized is { IsEmpty: true, ExtensionData.Count: 0 } ? null : normalized;
    }
}
