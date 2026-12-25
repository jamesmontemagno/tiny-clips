namespace TinyClips.Core.Studio;

/// <summary>Where a highlight is drawn on the selected clip's lane, in its source time.</summary>
/// <param name="ContinuesBefore">The highlight starts in an earlier clip.</param>
/// <param name="ContinuesAfter">The highlight ends in a later clip.</param>
public readonly record struct StudioHighlightBand(double Start, double End, bool ContinuesBefore, bool ContinuesAfter);

// Highlights (studio-project-format.md section 20): named ranges of the finished video, shown on a
// lane in the selected clip's source time and kept in the project as anchors on clips. Each change
// is one undo step. The first project highlight of a project below version 4 upgrades it in the
// same step; a single recording becomes a one-clip timeline first.
public sealed partial class StudioEditorModel
{
    private IReadOnlyList<StudioHighlightItem>? _highlightItems;
    private StudioProject? _highlightItemsOf;

    /// <summary>Every highlight, the project's first and then each step's, in finished-video time.</summary>
    public IReadOnlyList<StudioHighlightItem> Highlights
    {
        get
        {
            if (!ReferenceEquals(_highlightItemsOf, Manifest))
            {
                _highlightItems = IsPlanOnly ? [] : StudioProjectHighlights.List(Manifest);
                _highlightItemsOf = Manifest;
            }

            return _highlightItems!;
        }
    }

    /// <summary>Whether a highlight can be added: there is a video to mark.</summary>
    public bool CanAddHighlight => !IsPlanOnly
        && (IsTimeline || !Manifest.Sources.Screen.External);

    /// <summary>Whether adding a project highlight changes the project's format version.</summary>
    public bool HighlightUpgradesProject => Manifest.SchemaVersion < 4;

    public StudioHighlightItem? FindHighlight(string id, string? segmentId) =>
        Highlights.FirstOrDefault(item => item.Is(id, segmentId));

    /// <summary>The range Fix proposes for a highlight that needs review, in finished-video seconds, or null.</summary>
    public StudioHighlightRange? GetHighlightRepair(StudioHighlightItem item) =>
        StudioProjectHighlights.Repair(Manifest, item);

    /// <summary>
    /// The part of a highlight on the selected clip, in its source time. An end anchored on this
    /// clip is drawn where it is anchored; one in another clip is drawn at this clip's edge.
    /// Null when the highlight needs review or does not reach this clip.
    /// </summary>
    public StudioHighlightBand? GetHighlightBand(StudioHighlightItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Range is not { } range || TimelineMap is not { } map
            || map.Clips.FirstOrDefault(entry => string.Equals(entry.ClipId, SelectedClipId, StringComparison.Ordinal)) is not { } clip)
        {
            return null;
        }

        var from = Math.Max(range.Start, clip.ProjectStart);
        var to = Math.Min(range.End, clip.ProjectEnd);
        if (!(to > from))
        {
            return null;
        }

        double Source(double projectTime) =>
            clip.TimeMap.OutputToSource(Math.Clamp(projectTime - clip.ProjectStart, 0, clip.TimeMap.OutputDuration));
        var start = item.In is { ClipId: var inClip, SourceTime: { } inTime } && inClip == clip.ClipId ? inTime : Source(from);
        var end = item.Out is { ClipId: var outClip, SourceTime: { } outTime } && outClip == clip.ClipId ? outTime : Source(to);
        const double edge = 1e-6;
        return end > start ? new(start, end, range.Start < clip.ProjectStart - edge, range.End > clip.ProjectEnd + edge) : null;
    }

    /// <summary>The finished-video time of a source time of the selected clip.</summary>
    public double GetFinishedTime(double sourceTime) => GetProjectTime(sourceTime);

    /// <summary>
    /// The selected clip's source time at a finished-video time, or null when that time is not
    /// on the selected clip.
    /// </summary>
    public double? GetSelectedClipSourceTime(double finishedTime)
    {
        if (!double.IsFinite(finishedTime) || TimelineMap is not { } map
            || map.Clips.FirstOrDefault(entry => string.Equals(entry.ClipId, SelectedClipId, StringComparison.Ordinal)) is not { } clip
            || finishedTime < clip.ProjectStart || finishedTime > clip.ProjectEnd)
        {
            return null;
        }

        return clip.TimeMap.OutputToSource(Math.Clamp(finishedTime - clip.ProjectStart, 0, clip.TimeMap.OutputDuration));
    }

    /// <summary>
    /// The range a new highlight is given at the playhead (a source time of the selected clip):
    /// the scene there, capped at 30 seconds of finished video. A scene shorter than a frame gives
    /// the whole clip.
    /// </summary>
    public StudioHighlightRange GetDefaultHighlightRange(double sourcePlayhead)
    {
        var playhead = GetFinishedTime(ClampPlayhead(sourcePlayhead));
        var (start, end) = GetSceneRange(GetSceneIndexAt(sourcePlayhead)) ?? (TrimStart, TrimEnd);
        var range = StudioProjectHighlights.DefaultRange(GetFinishedTime(start), GetFinishedTime(end), playhead);
        if (range.Duration >= ProjectFrameDuration)
        {
            return range;
        }

        var (clipStart, clipEnd) = (GetFinishedTime(TrimStart), GetFinishedTime(TrimEnd));
        return StudioProjectHighlights.DefaultRange(clipStart, clipEnd, playhead);
    }

    /// <summary>
    /// The range that starts at the playhead and runs to the end of its scene, at most 30 seconds:
    /// where Set In starts a highlight when none is selected.
    /// </summary>
    public StudioHighlightRange GetHighlightFromPlayhead(double sourcePlayhead)
    {
        var playhead = GetFinishedTime(ClampPlayhead(sourcePlayhead));
        var (_, sceneEnd) = GetSceneRange(GetSceneIndexAt(sourcePlayhead)) ?? (TrimStart, TrimEnd);
        var end = Math.Min(GetFinishedTime(Math.Min(sceneEnd, TrimEnd)), playhead + StudioProjectHighlights.DefaultSeconds);
        if (end - playhead < ProjectFrameDuration)
        {
            end = Math.Min(ProjectDuration, playhead + StudioProjectHighlights.DefaultSeconds);
        }

        return end - playhead >= ProjectFrameDuration ? new(playhead, end) : new(Math.Max(0, end - ProjectFrameDuration), end);
    }

    /// <summary>
    /// The range that ends at the playhead and starts at the start of its scene, at most 30
    /// seconds before: where Set Out ends a new highlight when none is selected.
    /// </summary>
    public StudioHighlightRange GetHighlightToPlayhead(double sourcePlayhead)
    {
        var playhead = GetFinishedTime(ClampPlayhead(sourcePlayhead));
        var (sceneStart, _) = GetSceneRange(GetSceneIndexAt(sourcePlayhead)) ?? (TrimStart, TrimEnd);
        var start = Math.Max(GetFinishedTime(Math.Max(sceneStart, TrimStart)), playhead - StudioProjectHighlights.DefaultSeconds);
        if (playhead - start < ProjectFrameDuration)
        {
            start = Math.Max(0, playhead - StudioProjectHighlights.DefaultSeconds);
        }

        return playhead - start >= ProjectFrameDuration ? new(start, playhead) : new(start, Math.Min(ProjectDuration, start + ProjectFrameDuration));
    }

    /// <summary>
    /// Adds a highlight, or changes one: its name, its range in finished-video seconds, or both;
    /// what is null stays as it was. A project highlight added to a project below version 4
    /// upgrades it, and a single recording becomes a one-clip timeline first, in the same undo step.
    /// Returns the highlight's ID.
    /// </summary>
    /// <exception cref="StudioProjectInvalidException">The range or name is not possible.</exception>
    /// <exception cref="StudioHighlightNotFoundException">There is no such highlight.</exception>
    public string SaveHighlight(string? id, string? segmentId, string? name, StudioHighlightRange? range)
    {
        string highlightId;
        StudioProject updated;
        if (segmentId is not null)
        {
            updated = StudioProjectHighlights.SetStep(Manifest, segmentId, id, name, range, out highlightId);
        }
        else
        {
            updated = StudioProjectHighlights.Set(UpgradedForHighlights(), id, name, range, out highlightId);
        }

        _ = AdoptHighlights(updated);
        return highlightId;
    }

    /// <summary>Removes a highlight. False when it is not there.</summary>
    public bool RemoveHighlight(string id, string? segmentId)
    {
        try
        {
            return AdoptHighlights(StudioProjectHighlights.Remove(Manifest, id, segmentId));
        }
        catch (StudioHighlightNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Adds a copy of a highlight after it and returns the copy's ID, or null when it is not there.</summary>
    public string? DuplicateHighlight(string id, string? segmentId)
    {
        try
        {
            var updated = StudioProjectHighlights.Duplicate(Manifest, id, segmentId, out var copyId);
            return AdoptHighlights(updated) ? copyId : null;
        }
        catch (StudioHighlightNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// The project as a version 4 timeline, ready for a project highlight. A single recording that
    /// plays a file outside the project has to be copied in first, which only the session can do.
    /// </summary>
    internal StudioProject UpgradedForHighlights()
    {
        if (Manifest.SchemaVersion >= 4)
        {
            return Manifest;
        }

        if (Manifest.SchemaVersion == 1 && Manifest.Sources.Screen.External)
        {
            throw new StudioProjectInvalidException("Copy this recording into the project before adding a highlight.");
        }

        return StudioTimelineEditing.ToTimelineProject(Manifest) with { SchemaVersion = 4 };
    }

    private bool AdoptHighlights(StudioProject updated) =>
        !ReferenceEquals(updated, Manifest) && AdoptManifest(updated, SelectedClipId is { } clip
            && updated.Timeline?.Clips.Any(item => item.Id == clip) == true ? clip : null);
}
