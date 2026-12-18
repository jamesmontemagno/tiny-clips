using System.Text.Json;

namespace TinyClips.Core.Studio.Editing;

// A correction, a look change or a switch of output must not be overwritten by a result in flight.
// A whole-manifest edit can also supply a new copy of an *unchanged* finished track. Compare its
// contents at job boundaries, not its object identity or a revision of the whole project.
internal sealed record CaptionTarget(
    StudioProject Project, string? ClipId, string? Mix, StudioMediaFileIdentity? ExternalRecording)
{
    internal const string ChangedMessage =
        "The audio or the captions changed. Your edits are safe. Generate or import captions again.";

    private readonly string? _finishedRevision = FinishedRevision(Project);

    private static string? FinishedRevision(StudioProject project) =>
        project.Timeline?.FinishedCaptions is { } track
            ? JsonSerializer.Serialize(track, StudioJsonContext.Default.StudioFinishedCaptions)
            : null;

    internal bool IsFinished => Mix is not null;

    internal static CaptionTarget Capture(StudioEditorModel model, StudioCaptionInput input, StudioProjectPaths paths)
    {
        if (input == StudioCaptionInput.SelectedRecording)
        {
            return new(model.Project, model.SelectedClipId, null, null);
        }

        var project = model.Manifest;
        var external = project is { SchemaVersion: 1, Sources.Screen.External: true }
            ? StudioMediaFileIdentity.Capture(paths.ScreenPath)
            : null;
        return new(project, null, StudioFinishedCaptionTrack.Fingerprint(project), external);
    }

    internal bool IsCurrent(StudioEditorModel model, StudioProjectPaths paths)
    {
        if (model.IsPlanOnly) return false;
        if (!IsFinished)
        {
            return !model.UsesFinishedCaptions && ClipId == model.SelectedClipId
                && ReferenceEquals(Project.Sources.Screen, model.Project.Sources.Screen)
                && ReferenceEquals(Project.Captions, model.Project.Captions);
        }

        var current = model.Manifest;
        return Project.SchemaVersion == current.SchemaVersion
            && _finishedRevision == FinishedRevision(current)
            && Mix == StudioFinishedCaptionTrack.Fingerprint(current)
            && (ExternalRecording is null || ExternalRecording == StudioMediaFileIdentity.Capture(paths.ScreenPath));
    }

    internal StudioCaptionFileContents Read(string text, StudioCaptionTiming timing) => IsFinished
        // Edited video ordinarily means "map back to this recording". Here that map must be the
        // identity over the *entire* cut, including dissolves and narration over silent pictures.
        ? StudioCaptionFiles.Read(text, StudioCaptionTiming.EditedVideo, new StudioTimeMap(StudioTimelineProjection.Duration(Project)))
        : StudioCaptionFiles.Read(text, timing, StudioTimeMap.FromProject(Project));
}

/// <summary>A proposal on the project clock. It is never part of autosave, undo or an export.</summary>
public sealed class StudioFinishedCaptionDraft
{
    internal StudioFinishedCaptionDraft(CaptionTarget target, string? language, StudioCaptionCue[] cues, double playhead)
    {
        Target = target;
        Language = language;
        Cues = StudioCaptionQuality.InOrder(cues);
        Index = StudioCaptionEditing.GetPositionAt(Cues, playhead) ?? 0;
    }

    internal CaptionTarget Target { get; }
    internal StudioCaptionCue[] Cues { get; }
    public string? Language { get; }
    public int Count => Cues.Length;
    public int Index { get; internal set; }
    public StudioCaptionCue SelectedCue => Cues[Index];
    public bool ReplacesFinishedCaptions => Target.Project.Timeline?.FinishedCaptions is not null;
    public bool RequiresUpgrade => Target.Project.SchemaVersion < 4;
    public bool RequiresConversion => Target.Project.SchemaVersion == 1;
    public bool RequiresCopy => Target.ExternalRecording is not null;
}

public sealed partial class StudioEditorSession
{
    private (double Start, double End)? _captionReplay;
    private Task _captionApplication = Task.CompletedTask;

    public StudioFinishedCaptionDraft? FinishedCaptionDraft { get; private set; }

    public void SetFinishedCaptionsActive(bool active)
    {
        if (!IsEditable || Model is not { Manifest.Timeline.FinishedCaptions: not null } model
            || model.UsesFinishedCaptions == active) return;

        _selectedCaptionIndex = null;
        _selectedCaptionList = null;
        Edit(editing => editing.SetFinishedCaptionsActive(active));
    }

    public void MarkFinishedCaptionsReviewed() => Edit(static model => model.MarkFinishedCaptionsReviewed());

    private void OpenCaptionReview(CaptionTarget target, string? language, StudioCaptionCue[] cues)
    {
        FinishedCaptionDraft = new(target, language, cues, ProjectPlayhead);
        SeekCaptionPassage(FinishedCaptionDraft.SelectedCue.Start);
    }

    public void KeepCurrentCaptions()
    {
        if (FinishedCaptionDraft is null || !IsEditable) return;
        if (_captionReplay is not null) Pause();
        FinishedCaptionDraft = null;
        RaiseChanged(StudioEditorChanges.Captions);
    }

    public void SetDraftCaptionText(string text)
    {
        if (!IsEditable || FinishedCaptionDraft is not { } draft) return;
        var cleaned = StudioCaptionResolver.CleanText(text);
        if (cleaned == StudioCaptionResolver.CleanText(draft.SelectedCue.Text)) return;
        draft.Cues[draft.Index] = draft.SelectedCue with { Text = cleaned, Words = [] };
        RaiseChanged(StudioEditorChanges.Captions);
    }

    public void SelectDraftCaption(int index)
    {
        if (!IsEditable || FinishedCaptionDraft is not { } draft || index < 0 || index >= draft.Count) return;
        draft.Index = index;
        SeekCaptionPassage(draft.SelectedCue.Start);
        RaiseChanged(StudioEditorChanges.Captions);
    }

    /// <summary>Replay just this proposal, returning to its first picture for another listen.</summary>
    public void ReplayDraftCaption()
    {
        if (!IsEditable || _preview is null || FinishedCaptionDraft is not { } draft) return;
        var cue = draft.SelectedCue;
        if (cue.Start >= ProjectDuration) return;
        SeekCaptionPassage(cue.Start);
        TogglePlayback();
        if (IsPlaying) _captionReplay = (cue.Start, Math.Min(cue.End, ProjectDuration));
    }

    private void SeekCaptionPassage(double projectTime)
    {
        if (IsTimeline) ScrubProject(projectTime);
        else if (Model is { } model) Scrub(model.TimeMap.OutputToSource(projectTime));
    }

    /// <summary>
    /// Compare at the proposed cue's time, not at the selected clip's source position. Include
    /// corrections from an old finished track even when it is stale or switched off. This is
    /// deliberately not the subtitle export path.
    /// </summary>
    public string GetCurrentTextForDraft()
    {
        if (FinishedCaptionDraft is not { } draft || Model is not { IsPlanOnly: false } model) return string.Empty;
        var time = draft.SelectedCue.Start;
        if (model.Manifest.Timeline?.FinishedCaptions is { } finished)
        {
            var ordered = StudioCaptionQuality.InOrder(finished.Cues);
            return StudioCaptionEditing.GetPositionAt(ordered, time) is { } index ? ordered[index].Text : string.Empty;
        }

        static string At(StudioProject local, double outputTime)
        {
            var captions = StudioCaptionResolver.Resolve(local);
            var index = StudioCaptionResolver.IndexAt(captions, outputTime);
            return index >= 0 ? captions[index].Text : string.Empty;
        }

        if (model.TimelineMap is not { } map) return At(model.Project, time);
        return string.Join('\n', map.Clips
            .Where(clip => clip.ProjectStart <= time && time < clip.ProjectEnd)
            .Select(clip => At(StudioTimelineProjection.ProjectForClip(model.Manifest, clip.ClipId), time - clip.ProjectStart))
            .Where(static text => text.Length > 0));
    }

    /// <summary>
    /// Publish exactly the draft the user approved. Conversion and any copy happen only here;
    /// the timeline lease guards the disk revision and adopts the whole result as one undo step.
    /// </summary>
    public Task<StudioTimelineChangeOutcome> ApplyFinishedCaptionsAsync(
        StudioFinishedCaptionDraft draft,
        bool confirmUpgrade = false,
        bool confirmCopy = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!IsReadyForTimelineChange || !ReferenceEquals(draft, FinishedCaptionDraft)
            || (draft.RequiresUpgrade && !confirmUpgrade) || (draft.RequiresCopy && !confirmCopy))
        {
            return Task.FromResult(StudioTimelineChangeOutcome.Refused(StudioTimelineChangeFailure.NotReady,
                "Review and confirm this proposal before applying it."));
        }

        var task = ApplyCaptionDraftCoreAsync(draft, cancellationToken);
        _captionApplication = task;
        return task;
    }

    private async Task<StudioTimelineChangeOutcome> ApplyCaptionDraftCoreAsync(
        StudioFinishedCaptionDraft draft, CancellationToken cancellationToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var token = cancellation.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            CaptionTextCommitRequested?.Invoke();
            if (Model is not { } model || _paths is not { } paths || !ReferenceEquals(draft, FinishedCaptionDraft)
                || !draft.Target.IsCurrent(model, paths))
            {
                return StudioTimelineChangeOutcome.Refused(StudioTimelineChangeFailure.StaleLease, CaptionTarget.ChangedMessage);
            }

            var start = BeginTimelineChange();
            using var lease = start.Lease;
            if (lease is null) return StudioTimelineChangeOutcome.Refused(start.Failure, start.Message);
            var basis = lease.BaseProject;
            if (basis.SchemaVersion != draft.Target.Project.SchemaVersion
                || (draft.RequiresConversion && (basis.Sources.Screen.External != draft.RequiresCopy
                    || basis.Sources.Screen.File != draft.Target.Project.Sources.Screen.File)))
            {
                return StudioTimelineChangeOutcome.Refused(StudioTimelineChangeFailure.StaleDisk, ChangedOutsideMessage);
            }

            using var staged = draft.RequiresConversion
                ? await (_timelineStore ?? throw new InvalidOperationException("This project cannot be converted."))
                    .StageTimelineAsync(basis, [], token)
                : null;
            token.ThrowIfCancellationRequested();
            if (_isClosed || !ReferenceEquals(draft, FinishedCaptionDraft) || !draft.Target.IsCurrent(model, paths))
            {
                return StudioTimelineChangeOutcome.Refused(StudioTimelineChangeFailure.StaleLease, CaptionTarget.ChangedMessage);
            }

            // Apply verifies the fingerprint again over the actual staged media, after probing.
            var proposal = StudioFinishedCaptionTrack.Apply(
                staged?.BaseProject ?? basis, draft.Language, draft.Cues, draft.Target.Mix!);
            var outcome = CommitTimelineChange(lease, proposal, project =>
            {
                token.ThrowIfCancellationRequested();
                return staged is not null
                    ? staged.Commit(project, token)
                    : _store.Save(project, StudioEditableState.From(basis));
            });
            if (outcome.Manifest is not null)
            {
                FinishedCaptionDraft = null;
                RaiseChanged(StudioEditorChanges.Captions);
            }
            return outcome;
        }
        catch (OperationCanceledException)
        {
            return StudioTimelineChangeOutcome.Refused(StudioTimelineChangeFailure.Canceled, "Applying captions was cancelled.");
        }
        catch (StudioProjectStaleException)
        {
            return StudioTimelineChangeOutcome.Refused(StudioTimelineChangeFailure.StaleDisk, ChangedOutsideMessage);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return StudioTimelineChangeOutcome.Refused(StudioTimelineChangeFailure.MediaFailed,
                $"Studio could not apply these captions: {ex.Message}");
        }
    }
}
