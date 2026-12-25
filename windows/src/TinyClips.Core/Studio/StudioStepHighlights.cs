using System.Text.Json;
using System.Text.Json.Serialization;

namespace TinyClips.Core.Studio;

public sealed record StudioHighlightAnchor(string ClipId, double? SourceTime)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; init; } = [];
}

public sealed record StudioStepHighlight(
    string Id, string Name, string TakeId,
    [property: JsonPropertyName("in")] StudioHighlightAnchor? In,
    [property: JsonPropertyName("out")] StudioHighlightAnchor? Out)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; init; } = [];
}

public readonly record struct StudioHighlightRange(double Start, double End)
{
    public double Duration => End - Start;
}

/// <summary>
/// A named range of the finished video (studio-project-format.md section 20). Version 4 only.
/// Its ends are anchored to the clips that play there, so an edit elsewhere does not move it.
/// </summary>
public sealed record StudioProjectHighlight(
    string Id, string Name,
    [property: JsonPropertyName("in")] StudioHighlightAnchor In,
    [property: JsonPropertyName("out")] StudioHighlightAnchor Out)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; init; } = [];
}

public static class StudioStepHighlights
{
    public static StudioHighlightRange? Resolve(StudioProject project, string segmentId, StudioStepHighlight highlight)
    {
        var segment = project.Plan?.Segments.FirstOrDefault(item => item.Id == segmentId);
        if (segment?.ActiveTakeId != highlight.TakeId || StudioSegmentExport.Find(project, segmentId) is not { } step)
            return null;
        return Resolve(step, segment, highlight);
    }

    /// <summary>A step highlight on its step, in the step's own time, or null when it needs review.</summary>
    internal static StudioHighlightRange? Resolve(StudioSegmentStep step, StudioPlanSegment segment, StudioStepHighlight highlight)
    {
        if (segment.ActiveTakeId != highlight.TakeId) return null;
        var map = StudioTimelineProjection.Map(step.Project);
        var start = ResolveAnchor(map, highlight.In, isOut: false);
        var end = ResolveAnchor(map, highlight.Out, isOut: true);
        return start is { } from && end is { } to && to > from ? new(from, to) : null;
    }

    public static StudioStepHighlight Mark(
        StudioProject project, string segmentId, string? id, string name, StudioHighlightRange range)
    {
        var segment = project.Plan?.Segments.FirstOrDefault(item => item.Id == segmentId);
        if (segment?.ActiveTakeId is not { } takeId || StudioSegmentExport.Find(project, segmentId) is not { } step)
            throw new StudioProjectInvalidException("Include and record the step before marking a highlight.");
        if (string.IsNullOrWhiteSpace(name))
            throw new StudioProjectInvalidException("Enter a highlight name.");
        if (!double.IsFinite(range.Start) || !double.IsFinite(range.End) || range.Start < 0 ||
            range.End > step.Duration || range.Duration <= 0)
            throw new StudioProjectInvalidException("Mark In before Out, within the step.");

        var map = StudioTimelineProjection.Map(step.Project);
        var start = AnchorAt(map, range.Start, isOut: false);
        var end = AnchorAt(map, range.End, isOut: true);
        var result = new StudioStepHighlight(id ?? Guid.NewGuid().ToString("N"), name.Trim(), takeId, start, end);
        if (Resolve(project, segmentId, result) is null)
            throw new StudioProjectInvalidException("Mark In before Out, within the step.");
        return result;
    }

    internal static StudioHighlightAnchor AnchorAt(StudioTimelineMap map, double time, bool isOut)
    {
        var clip = isOut
            ? map.Clips.Last(item => item.ProjectStart < time)
            : map.Clips.Last(item => item.ProjectStart <= time);
        var pieces = clip.TimeMap.Pieces;
        var start = clip.ProjectStart;
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            var end = start + piece.OutputDuration;
            if (i == pieces.Count - 1 || (isOut ? time <= end : time < end))
                return new(clip.ClipId, Math.Clamp(piece.Start + (time - start) * piece.Rate, piece.Start, piece.End));
            start = end;
        }
        throw new StudioProjectInvalidException("This boundary is outside the recorded step.");
    }

    internal static double? ResolveAnchor(StudioTimelineMap map, StudioHighlightAnchor? anchor, bool isOut)
    {
        if (anchor?.SourceTime is not { } t || !double.IsFinite(t)) return null;
        var clip = map.Clips.FirstOrDefault(item => item.ClipId == anchor.ClipId);
        if (clip is null) return null;
        var start = clip.ProjectStart;
        foreach (var piece in clip.TimeMap.Pieces)
        {
            if (isOut ? t > piece.Start && t <= piece.End : t >= piece.Start && t < piece.End)
                return Math.Min(clip.ProjectEnd, start + (t - piece.Start) / piece.Rate);
            start += piece.OutputDuration;
        }
        return null;
    }
}
