namespace TinyClips.Core.Studio.Editing;

// The plan: the segments a video is made of, in order, with what to say in each and which take of
// it plays. Edits to the plan are edits to the project, one undo step each, and a mistake in one
// (a segment that is gone, a plan that would be too long) is said as an error and changes nothing.
// Recording a take and deleting one change the project's recordings, so they go through the lease
// of the timeline (LandTakeAsync and DeleteTake).
public sealed partial class StudioEditorSession
{
    private string? _focusedSegmentId;
    private string? _focusedWithClipId;

    /// <summary>Whether the project has a plan.</summary>
    public bool IsPlanned => Model is { IsPlanned: true };

    /// <summary>Whether the project is a plan with nothing recorded yet, so there is nothing to play.</summary>
    public bool IsPlanOnly => Model is { IsPlanOnly: true };

    /// <summary>The project's plan, or null when it has none.</summary>
    public StudioPlan? Plan => Model?.Plan;

    /// <summary>Whether the project can be turned into a plan.</summary>
    public bool CanCreatePlan => IsEditable && Model is { IsPlanned: false } model
        && (model.Manifest.SchemaVersion != 1 || !model.Manifest.Sources.Screen.External
            || (IsReadyForTimelineChange && _timelineStore is not null));

    /// <summary>Whether the plan can be changed just now.</summary>
    public bool CanEditPlan => IsEditable && Model is { IsPlanned: true };

    /// <summary>
    /// The segment the plan shows as chosen: the one chosen last, while the timeline's selection is
    /// what it was then, and otherwise the segment of the selected clip.
    /// </summary>
    public string? SelectedSegmentId
    {
        get
        {
            if (Model is not { Plan: { } plan } model)
            {
                return null;
            }

            if (_focusedSegmentId is { } focused
                && string.Equals(_focusedWithClipId, model.SelectedClipId, StringComparison.Ordinal)
                && plan.Segments.Any(segment => string.Equals(segment.Id, focused, StringComparison.Ordinal)))
            {
                return focused;
            }

            return model.SelectedSegmentId;
        }
    }

    /// <summary>A segment of the plan, or null.</summary>
    public StudioPlanSegment? GetSegment(string segmentId) => Model?.GetSegment(segmentId);

    /// <summary>
    /// Chooses a segment. When it has clips the first of them is selected, as choosing it on the
    /// timeline would; a segment with nothing recorded is chosen without moving the playhead.
    /// </summary>
    public bool SelectSegment(string segmentId)
    {
        ArgumentException.ThrowIfNullOrEmpty(segmentId);
        if (!IsEditable || Model is not { } model || model.GetSegment(segmentId) is null)
        {
            return false;
        }

        if (StudioPlanEditing.FirstRunClipId(model.Manifest, segmentId) is { } clipId
            && !string.Equals(model.SelectedClipId, clipId, StringComparison.Ordinal))
        {
            _ = SelectClip(clipId);
        }

        var before = SelectedSegmentId;
        _focusedSegmentId = segmentId;
        _focusedWithClipId = model.SelectedClipId;
        if (!string.Equals(before, segmentId, StringComparison.Ordinal))
        {
            RaiseChanged(StudioEditorChanges.Selection);
        }

        return true;
    }

    /// <summary>Turns the project into a plan, with a recorded segment for each run of clips from one recording.</summary>
    public async Task<bool> CreatePlanAsync(CancellationToken cancellationToken = default)
    {
        if (!CanCreatePlan || Model is not { } model)
        {
            return false;
        }

        if (model.Manifest.SchemaVersion != 1 || !model.Manifest.Sources.Screen.External)
        {
            return EditPlan(current => current.CreatePlan(), false);
        }

        var start = BeginTimelineChange();
        if (start.Lease is not { } lease)
        {
            _ = Report(StudioTimelineChangeOutcome.Refused(start.Failure, start.Message));
            return false;
        }

        StudioPreparedTimelineEdit? prepared = null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            prepared = await _timelineStore!.StageTimelineAsync(lease.BaseProject, [], cancellation.Token);
            var proposal = StudioPlanEditing.CreatePlan(prepared.BaseProject);
            var edit = prepared;
            var outcome = CommitTimelineChange(lease, proposal, project => edit.Commit(project, cancellation.Token));
            if (!outcome.Succeeded)
            {
                _ = Report(outcome);
            }

            return outcome.Succeeded;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (StudioProjectStaleException)
        {
            _ = Report(StudioTimelineChangeOutcome.Refused(StudioTimelineChangeFailure.StaleDisk, ChangedOutsideMessage));
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or NotSupportedException or StudioProjectInvalidException or ArgumentException or InvalidOperationException)
        {
            _ = Report(StudioTimelineChangeOutcome.Refused(
                StudioTimelineChangeFailure.MediaFailed, $"Studio could not create this plan: {ex.Message}"));
            return false;
        }
        finally
        {
            prepared?.Dispose();
            lease.Dispose();
        }
    }

    /// <summary>Adds segments still to record, at a plan position or at the end. The IDs of those added, or none.</summary>
    public IReadOnlyList<string> AddSegments(IReadOnlyList<StudioSegmentDetails> details, int? index = null)
    {
        ArgumentNullException.ThrowIfNull(details);
        return EditPlan(model => model.AddSegments(details, index), []);
    }

    /// <summary>Adds a template's segments at a plan position or at the end. The IDs of those added, or none.</summary>
    public IReadOnlyList<string> ApplyTemplate(StudioPlanTemplate template, int? index = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        return EditPlan(model => model.ApplyTemplate(template, index), []);
    }

    /// <summary>Changes a segment's title, notes, script and recording setup.</summary>
    public bool UpdateSegment(string segmentId, StudioSegmentDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        return EditPlan(model => model.UpdateSegment(segmentId, details), false);
    }

    public bool SetHighlight(string segmentId, string? id, string? name, StudioHighlightRange range) =>
        EditPlan(model => model.SetHighlight(segmentId, id, name, range), false);

    /// <summary>Moves a segment, and its clips with it, to a position in the plan.</summary>
    public bool MoveSegment(string segmentId, int index) =>
        EditPlan(model => model.MoveSegment(segmentId, index), false);

    /// <summary>Removes a segment and its clips. Its recordings stay in the project, so this can be undone.</summary>
    public bool RemoveSegment(string segmentId) =>
        EditPlan(model => model.RemoveSegment(segmentId), false);

    /// <summary>Skips, excludes or includes again a segment.</summary>
    public bool SetSegmentInclusion(string segmentId, StudioSegmentInclusion inclusion) =>
        EditPlan(model => model.SetSegmentInclusion(segmentId, inclusion), false);

    /// <summary>Makes a take the one that plays for its segment.</summary>
    public bool SelectTake(string segmentId, string takeId) =>
        EditPlan(model => model.SelectTake(segmentId, takeId), false);

    private TResult EditPlan<TResult>(Func<StudioEditorModel, TResult> change, TResult refused)
    {
        try
        {
            return Edit(change, refused);
        }
        catch (StudioProjectInvalidException ex)
        {
            ReportError(StudioEditorErrorKind.Plan, ex.Message);
            return refused;
        }
    }
}
