namespace TinyClips.Core.Studio;

// Edits to the plan: the segments to record, their order, which are left out and which take of each
// plays. Each is one undo step. Recording, importing and deleting a take's media go through the
// editor session, which owns the project's files; it adopts their results with AdoptManifest.
public sealed partial class StudioEditorModel
{
    /// <summary>The project's plan, or null when it has none.</summary>
    public StudioPlan? Plan => Manifest.Plan;

    /// <summary>A segment of the plan, or null when there is no plan or no such segment.</summary>
    public StudioPlanSegment? GetSegment(string segmentId) =>
        Manifest.Plan?.Segments.FirstOrDefault(segment => string.Equals(segment.Id, segmentId, StringComparison.Ordinal));

    /// <summary>
    /// The segment the selected clip belongs to, so the plan follows the timeline's selection. Null when
    /// nothing is selected or the project has no plan.
    /// </summary>
    public string? SelectedSegmentId => IsPlanned ? SelectedClip?.SegmentId : null;

    /// <summary>
    /// Turns the project into a plan. A single recording becomes a timeline first, and each run of clips
    /// from one recording becomes a recorded segment, so the plan starts out describing what is there.
    /// </summary>
    /// <exception cref="StudioProjectInvalidException">The project already has a plan.</exception>
    public bool CreatePlan() =>
        EditPlan(StudioPlanEditing.CreatePlan(StudioTimelineEditing.ToTimelineProject(Manifest)), SelectedClipId);

    /// <summary>Adds segments still to record, at a plan position or at the end, and returns their IDs.</summary>
    /// <exception cref="StudioProjectInvalidException">There is no plan, or the plan would be over its limit.</exception>
    public IReadOnlyList<string> AddSegments(IReadOnlyList<StudioSegmentDetails> details, int? index = null)
    {
        var updated = StudioPlanEditing.AddSegments(Manifest, details, index, out var ids);
        EditPlan(updated, SelectedClipId);
        return ids;
    }

    /// <summary>Adds a template's segments at a plan position, or at the end, and returns their IDs.</summary>
    /// <exception cref="StudioProjectInvalidException">There is no plan, or the plan would be over its limit.</exception>
    public IReadOnlyList<string> ApplyTemplate(StudioPlanTemplate template, int? index = null)
    {
        var updated = StudioPlanEditing.ApplyTemplate(Manifest, template, index, out var ids);
        EditPlan(updated, SelectedClipId);
        return ids;
    }

    /// <summary>Changes a segment's title, notes, script and recording setup.</summary>
    public bool UpdateSegment(string segmentId, StudioSegmentDetails details) =>
        EditPlan(StudioPlanEditing.UpdateSegment(Manifest, segmentId, details), SelectedClipId);

    public bool SetHighlight(string segmentId, string? id, string? name, StudioHighlightRange range) =>
        EditPlan(StudioPlanEditing.SetHighlight(Manifest, segmentId, id, name, range), SelectedClipId);

    /// <summary>Moves a segment, and its clips with it, to <paramref name="index"/> in the plan.</summary>
    public bool MoveSegment(string segmentId, int index)
    {
        var updated = StudioPlanEditing.MoveSegment(Manifest, segmentId, index);
        return EditPlan(updated, StudioPlanEditing.FirstRunClipId(updated, segmentId) ?? SelectedClipId);
    }

    /// <summary>Removes a segment and its clips. Its recordings stay in the project, so this can be undone.</summary>
    public bool RemoveSegment(string segmentId) =>
        EditPlan(StudioPlanEditing.RemoveSegment(Manifest, segmentId), SelectedClipId);

    /// <summary>Skips, excludes or includes again a segment, taking its clips off or putting them back.</summary>
    public bool SetSegmentInclusion(string segmentId, StudioSegmentInclusion inclusion)
    {
        var updated = StudioPlanEditing.SetSegmentInclusion(Manifest, segmentId, inclusion);
        return EditPlan(updated, StudioPlanEditing.FirstRunClipId(updated, segmentId) ?? SelectedClipId);
    }

    /// <summary>Makes a take the one that plays for its segment.</summary>
    /// <exception cref="StudioProjectInvalidException">The take's recordings are no longer in the project.</exception>
    public bool SelectTake(string segmentId, string takeId)
    {
        var updated = StudioPlanEditing.SelectTake(Manifest, segmentId, takeId);
        return EditPlan(updated, StudioPlanEditing.FirstRunClipId(updated, segmentId) ?? SelectedClipId);
    }

    /// <summary>Selects the first clip of a segment's run, so the preview and inspectors go to it.</summary>
    public bool SelectSegment(string segmentId) =>
        StudioPlanEditing.FirstRunClipId(Manifest, segmentId) is { } clipId && SelectClip(clipId);

    private bool EditPlan(StudioProject updated, string? selectClipId)
    {
        if (ReferenceEquals(updated, Manifest))
        {
            return false;
        }

        var keep = selectClipId is not null && updated.Timeline?.Clips.Any(clip => clip.Id == selectClipId) == true
            ? selectClipId
            : null;
        return AdoptManifest(updated, keep);
    }
}
