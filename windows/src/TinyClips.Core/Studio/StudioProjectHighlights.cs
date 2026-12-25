using System.Globalization;

namespace TinyClips.Core.Studio;

/// <summary>
/// A highlight as the editor and agents see it: a project highlight (section 20) or a recorded
/// step's own (section 17.8), with its range in finished-video seconds.
/// </summary>
/// <param name="Tag">A, B, C… for a project highlight; the step's number for a step's.</param>
/// <param name="ColorIndex">Which of the highlight colors it is drawn in.</param>
/// <param name="Range">Where it is in the finished video, or null when it needs review.</param>
public sealed record StudioHighlightItem(
    string Id,
    string Name,
    string Tag,
    int ColorIndex,
    string? SegmentId,
    string? TakeId,
    StudioHighlightAnchor? In,
    StudioHighlightAnchor? Out,
    StudioHighlightRange? Range)
{
    public bool NeedsReview => Range is null;

    public bool IsStep => SegmentId is not null;

    public bool Is(string id, string? segmentId) =>
        string.Equals(Id, id, StringComparison.Ordinal) && string.Equals(SegmentId, segmentId, StringComparison.Ordinal);
}

/// <summary>Raised when a highlight that was named is not in the project, or not in that step.</summary>
public sealed class StudioHighlightNotFoundException(string message) : Exception(message);

/// <summary>
/// Highlights: named ranges of the finished video (studio-project-format.md section 20). They are
/// listed, resolved and changed here; the editor and the Agent API both go through these rules.
/// </summary>
public static class StudioProjectHighlights
{
    /// <summary>The longest GIF a highlight makes, in seconds of finished video.</summary>
    public const double MaxGifSeconds = 30;

    /// <summary>The longest range a highlight is given when it is not given one.</summary>
    public const double DefaultSeconds = 30;

    /// <summary>How many colors highlights take turns with.</summary>
    public const int ColorCount = 6;

    private const double EndTolerance = 1e-6;

    /// <summary>
    /// Every highlight of a timeline project: the project's own in the order they were added, then
    /// each step's in plan order. Empty for a single recording or a plan with nothing recorded yet.
    /// </summary>
    public static IReadOnlyList<StudioHighlightItem> List(StudioProject manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.SchemaVersion < 2 || manifest.Timeline is not { Clips.Length: > 0 } || manifest.MediaSources is null)
        {
            return [];
        }

        StudioTimelineMap map;
        try
        {
            map = StudioTimelineProjection.Map(manifest);
        }
        catch (StudioProjectInvalidException)
        {
            return [];
        }

        var items = new List<StudioHighlightItem>();
        foreach (var highlight in manifest.Highlights ?? [])
        {
            var index = items.Count;
            items.Add(new(highlight.Id, highlight.Name, Tag(index), index % ColorCount, null, null,
                highlight.In, highlight.Out, Resolve(map, highlight)));
        }

        if (manifest.Plan is { } plan)
        {
            for (var position = 0; position < plan.Segments.Length; position++)
            {
                var segment = plan.Segments[position];
                if (segment.Highlights is not { } own)
                {
                    continue;
                }

                var step = StudioSegmentExport.Find(manifest, segment.Id);
                var tag = (position + 1).ToString(CultureInfo.InvariantCulture);
                foreach (var highlight in own)
                {
                    StudioHighlightRange? range = step is not null && StudioStepHighlights.Resolve(step, segment, highlight) is { } local
                        ? new(local.Start + step.Origin, local.End + step.Origin)
                        : null;
                    var index = items.Count;
                    items.Add(new(highlight.Id, highlight.Name, tag, index % ColorCount, segment.Id, highlight.TakeId,
                        highlight.In, highlight.Out, range));
                }
            }
        }

        return items;
    }

    /// <summary>Where a project highlight is in the finished video, or null when it needs review.</summary>
    public static StudioHighlightRange? Resolve(StudioTimelineMap map, StudioProjectHighlight highlight)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(highlight);
        var start = StudioStepHighlights.ResolveAnchor(map, highlight.In, isOut: false);
        var end = StudioStepHighlights.ResolveAnchor(map, highlight.Out, isOut: true);
        return start is { } from && end is { } to && to > from ? new(from, to) : null;
    }

    /// <summary>
    /// A range for a highlight that needs review, which Fix proposes. An end that still resolves
    /// stays where it is; one that does not goes to the nearest kept time of its clip, or to the
    /// edge of the other end's clip when its own clip is gone. A step's highlight stays inside its
    /// step, and one with nothing left to go by is given the first 30 seconds of the step. All in
    /// finished-video seconds; null when nothing can be proposed.
    /// </summary>
    public static StudioHighlightRange? Repair(StudioProject manifest, StudioHighlightItem item)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(item);
        if (item.Range is { } range)
        {
            return range;
        }

        try
        {
            if (item.SegmentId is not { } segmentId)
            {
                return RepairOn(StudioTimelineProjection.Map(manifest), item.In, item.Out);
            }

            if (StudioSegmentExport.Find(manifest, segmentId) is not { } step || !(step.Duration > 0))
            {
                return null;
            }

            var local = RepairOn(StudioTimelineProjection.Map(step.Project), item.In, item.Out)
                ?? new StudioHighlightRange(0, Math.Min(step.Duration, DefaultSeconds));
            return new(local.Start + step.Origin, local.End + step.Origin);
        }
        catch (StudioProjectInvalidException)
        {
            return null;
        }
    }

    private static StudioHighlightRange? RepairOn(StudioTimelineMap map, StudioHighlightAnchor? start, StudioHighlightAnchor? end)
    {
        StudioTimelineMapClip? ClipOf(StudioHighlightAnchor? anchor) =>
            anchor is null ? null : map.Clips.FirstOrDefault(clip => clip.ClipId == anchor.ClipId);

        double? Nearest(StudioHighlightAnchor? anchor, bool isOut)
        {
            if (StudioStepHighlights.ResolveAnchor(map, anchor, isOut) is { } resolved)
            {
                return resolved;
            }

            return ClipOf(anchor) is { } clip && anchor!.SourceTime is { } time && double.IsFinite(time)
                ? Math.Min(clip.ProjectEnd, clip.ProjectStart + clip.TimeMap.SourceToOutput(time))
                : null;
        }

        var from = Nearest(start, isOut: false);
        var to = Nearest(end, isOut: true);
        if (from is null && to is null)
        {
            return null;
        }

        from ??= ClipOf(end)?.ProjectStart ?? 0;
        to ??= ClipOf(start)?.ProjectEnd ?? map.Duration;
        if (to <= from)
        {
            to = Math.Min(map.Duration, from.Value + Math.Min(DefaultSeconds, Math.Max(1, map.Duration - from.Value)));
        }

        return to > from ? new(from.Value, to.Value) : null;
    }

    /// <summary>The anchors a range of the finished video becomes (section 20, Marking).</summary>
    /// <exception cref="StudioProjectInvalidException">The range is empty, reversed or outside the video.</exception>
    public static (StudioHighlightAnchor In, StudioHighlightAnchor Out) Mark(StudioTimelineMap map, StudioHighlightRange range)
    {
        ArgumentNullException.ThrowIfNull(map);
        var end = range.End > map.Duration && range.End <= map.Duration + EndTolerance ? map.Duration : range.End;
        var start = range.Start < 0 && range.Start >= -EndTolerance ? 0 : range.Start;
        if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end > map.Duration || end <= start)
        {
            throw new StudioProjectInvalidException("Choose an In before the Out, inside the video.");
        }

        var marked = (StudioStepHighlights.AnchorAt(map, start, isOut: false), StudioStepHighlights.AnchorAt(map, end, isOut: true));
        var check = new StudioProjectHighlight("check", "check", marked.Item1, marked.Item2);
        if (Resolve(map, check) is null)
        {
            throw new StudioProjectInvalidException("Choose an In before the Out, inside the video.");
        }

        return marked;
    }

    /// <summary>
    /// The range a highlight is given when it is not given one: the scene under the playhead,
    /// capped at <see cref="DefaultSeconds"/> of finished video. All times are finished-video seconds.
    /// </summary>
    public static StudioHighlightRange DefaultRange(double sceneStart, double sceneEnd, double playhead)
    {
        var start = Math.Max(sceneStart, Math.Min(playhead, sceneEnd - DefaultSeconds));
        return new(start, Math.Min(sceneEnd, start + DefaultSeconds));
    }

    /// <summary>
    /// <see cref="DefaultRange(double, double, double)"/> on a timeline, at finished-video time
    /// <paramref name="time"/>: the scene of the clip playing there, in finished time. A scene
    /// shorter than a frame gives the whole clip, capped the same way.
    /// </summary>
    public static StudioHighlightRange DefaultRangeAt(StudioProject manifest, double time)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var map = StudioTimelineProjection.Map(manifest);
        time = Math.Clamp(time, 0, map.Duration);
        var index = 0;
        for (var i = 0; i < map.Clips.Count; i++)
        {
            if (map.Clips[i].ProjectStart <= time && time < map.Clips[i].ProjectEnd)
            {
                index = i;
            }
        }

        var clip = map.Clips[index];
        var scenes = manifest.Timeline!.Clips[index].Scenes ?? manifest.Scenes;
        var source = clip.TimeMap.OutputToSource(Math.Clamp(time - clip.ProjectStart, 0, clip.TimeMap.OutputDuration));
        var (sceneStart, sceneEnd) = (clip.ProjectStart, clip.ProjectEnd);
        foreach (var scene in scenes.Where(scene => double.IsFinite(scene.Start)).OrderBy(scene => scene.Start))
        {
            var at = clip.ProjectStart + clip.TimeMap.SourceToOutput(scene.Start);
            if (scene.Start <= source)
            {
                sceneStart = Math.Max(clip.ProjectStart, at);
            }
            else
            {
                sceneEnd = Math.Min(clip.ProjectEnd, at);
                break;
            }
        }

        var range = DefaultRange(sceneStart, sceneEnd, time);
        var frameRate = manifest.Sources.Screen.FrameRate;
        var frame = double.IsFinite(frameRate) && frameRate > 0 ? 1 / frameRate : 1d / 30;
        return range.Duration >= frame ? range : DefaultRange(clip.ProjectStart, clip.ProjectEnd, time);
    }

    /// <summary>A, B … Z, AA, AB …: a project highlight's tag by its place in the list.</summary>
    public static string Tag(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var tag = string.Empty;
        for (var value = index + 1; value > 0; value = (value - 1) / 26)
        {
            tag = (char)('A' + ((value - 1) % 26)) + tag;
        }

        return tag;
    }

    /// <summary>"Highlight" and the smallest number no highlight of the project is named with.</summary>
    public static string NextName(StudioProject manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var names = (manifest.Highlights ?? []).Select(highlight => highlight.Name)
            .Concat(manifest.Plan?.Segments.SelectMany(segment => segment.Highlights ?? []).Select(highlight => highlight.Name) ?? [])
            .ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        for (var number = 1; ; number++)
        {
            var name = $"Highlight {number.ToString(CultureInfo.CurrentCulture)}";
            if (!names.Contains(name))
            {
                return name;
            }
        }
    }

    /// <summary>
    /// Adds a project highlight, or changes the one named <paramref name="id"/>. An omitted name or
    /// range keeps what it was; a new highlight needs a range and is named by <see cref="NextName"/>.
    /// The project must already be version 4.
    /// </summary>
    public static StudioProject Set(
        StudioProject manifest, string? id, string? name, StudioHighlightRange? range, out string highlightId)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.SchemaVersion != 4)
        {
            throw new StudioProjectInvalidException("Project highlights require schema version 4.");
        }

        var map = StudioTimelineProjection.Map(manifest);
        var list = (manifest.Highlights ?? []).ToList();
        var index = id is null ? -1 : list.FindIndex(item => item.Id == id);
        if (id is not null && index < 0)
        {
            throw new StudioHighlightNotFoundException("That highlight is no longer in the project.");
        }

        var existing = index >= 0 ? list[index] : null;
        var finalName = CheckName(name ?? existing?.Name ?? NextName(manifest));
        StudioHighlightAnchor start, end;
        if (range is { } wanted)
        {
            (start, end) = Mark(map, wanted);
            if (existing is not null)
            {
                start = start with { ExtensionData = existing.In.ExtensionData };
                end = end with { ExtensionData = existing.Out.ExtensionData };
            }
        }
        else if (existing is not null)
        {
            (start, end) = (existing.In, existing.Out);
        }
        else
        {
            throw new StudioProjectInvalidException("Choose where the highlight starts and ends.");
        }

        if (existing is null)
        {
            var created = new StudioProjectHighlight(NewId(list.Select(item => item.Id)), finalName, start, end);
            highlightId = created.Id;
            return manifest with { Highlights = [.. list, created] };
        }

        highlightId = existing.Id;
        var updated = existing with { Name = finalName, In = start, Out = end };
        if (updated == existing)
        {
            return manifest;
        }

        list[index] = updated;
        return manifest with { Highlights = list.ToArray() };
    }

    /// <summary>
    /// Adds a highlight to a recorded step, or changes the one named <paramref name="id"/>. The
    /// range is in finished-video seconds and has to be inside the step.
    /// </summary>
    public static StudioProject SetStep(
        StudioProject manifest, string segmentId, string? id, string? name, StudioHighlightRange? range, out string highlightId)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var segment = manifest.Plan?.Segments.FirstOrDefault(item => item.Id == segmentId)
            ?? throw new StudioHighlightNotFoundException("That step is no longer in the plan.");
        var existing = id is null ? null : segment.Highlights?.FirstOrDefault(item => item.Id == id)
            ?? throw new StudioHighlightNotFoundException("That highlight is no longer in the step.");
        var finalName = CheckName(name ?? existing?.Name ?? NextName(manifest));
        if (range is not { } wanted)
        {
            if (existing is null)
            {
                throw new StudioProjectInvalidException("Choose where the highlight starts and ends.");
            }

            highlightId = existing.Id;
            return existing.Name == finalName ? manifest : ReplaceStepHighlight(manifest, segment, existing with { Name = finalName });
        }

        var step = StudioSegmentExport.Find(manifest, segmentId)
            ?? throw new StudioProjectInvalidException("Include and record the step before marking a highlight.");
        var local = new StudioHighlightRange(Inside(wanted.Start - step.Origin, step.Duration), Inside(wanted.End - step.Origin, step.Duration));
        var updated = StudioPlanEditing.SetHighlight(manifest, segmentId, id, finalName, local);
        highlightId = id ?? updated.Plan!.Segments.First(item => item.Id == segmentId).Highlights![^1].Id;
        return updated;
    }

    /// <summary>Removes a project highlight, or a step's with <paramref name="segmentId"/>.</summary>
    public static StudioProject Remove(StudioProject manifest, string id, string? segmentId)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (segmentId is null)
        {
            if (manifest.Highlights?.Any(item => item.Id == id) != true)
            {
                throw new StudioHighlightNotFoundException("That highlight is no longer in the project.");
            }

            return manifest with { Highlights = manifest.Highlights.Where(item => item.Id != id).ToArray() };
        }

        var segment = manifest.Plan?.Segments.FirstOrDefault(item => item.Id == segmentId);
        if (segment?.Highlights?.Any(item => item.Id == id) != true)
        {
            throw new StudioHighlightNotFoundException("That highlight is no longer in the step.");
        }

        return ReplaceSegment(manifest, segment, segment with { Highlights = segment.Highlights.Where(item => item.Id != id).ToArray() });
    }

    /// <summary>Adds a copy of a highlight after it, named "… copy". Returns the copy's ID.</summary>
    public static StudioProject Duplicate(StudioProject manifest, string id, string? segmentId, out string copyId)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (segmentId is null)
        {
            var list = (manifest.Highlights ?? []).ToList();
            var index = list.FindIndex(item => item.Id == id);
            if (index < 0)
            {
                throw new StudioHighlightNotFoundException("That highlight is no longer in the project.");
            }

            var copy = list[index] with { Id = NewId(list.Select(item => item.Id)), Name = CopyName(list[index].Name) };
            list.Insert(index + 1, copy);
            copyId = copy.Id;
            return manifest with { Highlights = list.ToArray() };
        }

        var segment = manifest.Plan?.Segments.FirstOrDefault(item => item.Id == segmentId);
        var own = segment?.Highlights?.ToList() ?? [];
        var at = own.FindIndex(item => item.Id == id);
        if (segment is null || at < 0)
        {
            throw new StudioHighlightNotFoundException("That highlight is no longer in the step.");
        }

        var stepCopy = own[at] with { Id = NewId(own.Select(item => item.Id)), Name = CopyName(own[at].Name) };
        own.Insert(at + 1, stepCopy);
        copyId = stepCopy.Id;
        return ReplaceSegment(manifest, segment, segment with { Highlights = own.ToArray() });
    }

    private static string CheckName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            throw new StudioProjectInvalidException("Enter a highlight name.");
        }

        return trimmed.Length > 200 ? trimmed[..200].TrimEnd() : trimmed;
    }

    private static string CopyName(string name) => CheckName($"{name} copy");

    private static double Inside(double time, double duration) =>
        time < 0 && time >= -EndTolerance ? 0 : time > duration && time <= duration + EndTolerance ? duration : time;

    private static string NewId(IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.Ordinal);
        string id;
        do
        {
            id = $"highlight-{Guid.NewGuid():N}"[..18];
        }
        while (used.Contains(id));
        return id;
    }

    private static StudioProject ReplaceStepHighlight(StudioProject manifest, StudioPlanSegment segment, StudioStepHighlight updated) =>
        ReplaceSegment(manifest, segment, segment with
        {
            Highlights = segment.Highlights!.Select(item => item.Id == updated.Id ? updated : item).ToArray(),
        });

    private static StudioProject ReplaceSegment(StudioProject manifest, StudioPlanSegment segment, StudioPlanSegment updated)
    {
        var plan = manifest.Plan!;
        return manifest with
        {
            Plan = plan with { Segments = plan.Segments.Select(item => ReferenceEquals(item, segment) ? updated : item).ToArray() },
        };
    }
}

/// <summary>Where a dragged time snaps to: the nearest of the targets within a distance.</summary>
public static class StudioTimelineSnap
{
    /// <summary>The nearest target within <paramref name="tolerance"/> of the time, or the time itself.</summary>
    public static double Snap(double time, IReadOnlyList<double> targets, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var best = time;
        var distance = tolerance;
        foreach (var target in targets)
        {
            var gap = Math.Abs(target - time);
            if (double.IsFinite(target) && gap <= distance)
            {
                best = target;
                distance = gap;
            }
        }

        return best;
    }

    /// <summary>
    /// How far to shift a range that is moved whole so one of its ends lands on a target: the
    /// smaller of the two ends' pulls, or 0 when neither end is near one.
    /// </summary>
    public static double SnapShift(double start, double end, IReadOnlyList<double> targets, double tolerance)
    {
        var toStart = Snap(start, targets, tolerance) - start;
        var toEnd = Snap(end, targets, tolerance) - end;
        if (toStart == 0) return toEnd;
        if (toEnd == 0) return toStart;
        return Math.Abs(toStart) <= Math.Abs(toEnd) ? toStart : toEnd;
    }
}
