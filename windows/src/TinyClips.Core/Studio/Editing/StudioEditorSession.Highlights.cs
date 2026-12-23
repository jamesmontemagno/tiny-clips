using TinyClips.Core.Models;

namespace TinyClips.Core.Studio.Editing;

// Highlights (studio-project-format.md section 20): named ranges of the finished video. Adding,
// changing and removing one is one undo step each. A lane drag draws its own draft and calls a
// setter once, on release. Playing one plays the main transport from its In to its Out, once or
// on a loop, and any other pause or seek ends that.
public sealed partial class StudioEditorSession
{
    private (double Start, double End, bool Loop)? _rangePlayback;

    /// <summary>Every highlight, the project's and then each step's, in finished-video time.</summary>
    public IReadOnlyList<StudioHighlightItem> Highlights => Model?.Highlights ?? [];

    /// <summary>
    /// Whether a highlight can be added just now. A single recording of a file outside the
    /// project can, once it can be copied in as a one-clip timeline.
    /// </summary>
    public bool CanAddHighlight => IsEditable && Model is { IsPlanOnly: false } model
        && (model.CanAddHighlight || (IsReadyForTimelineChange && _timelineStore is not null));

    /// <summary>Whether adding a project highlight changes the project's format version, which the editor says first.</summary>
    public bool HighlightUpgradesProject => Model?.HighlightUpgradesProject == true;

    /// <summary>What adding the first project highlight does to the project besides the version, which the editor says first.</summary>
    public StudioHighlightUpgrade HighlightUpgrade => new(
        ConvertsRecording: Model is { IsTimeline: false },
        CopiesRecording: Model is { IsPlanOnly: false, CanAddHighlight: false });

    /// <summary>The range the transport is playing, until it reaches the end or is paused.</summary>
    public StudioHighlightRange? PlayingRange => _rangePlayback is { } play ? new(play.Start, play.End) : null;

    /// <summary>Whether <see cref="PlayingRange"/> starts again from its In each time it ends.</summary>
    public bool IsLoopingRange => _rangePlayback?.Loop == true;

    /// <summary>
    /// Adds a highlight, or changes one; what is null stays. Returns its ID, or null when nothing
    /// could be done, which is said as an error.
    /// </summary>
    public string? SaveHighlight(string? id, string? segmentId, string? name, StudioHighlightRange? range)
    {
        if (!IsEditable || Model is null)
        {
            return null;
        }

        try
        {
            return Edit(model => (string?)model.SaveHighlight(id, segmentId, name, range), null);
        }
        catch (Exception ex) when (ex is StudioProjectInvalidException or StudioHighlightNotFoundException)
        {
            ReportError(StudioEditorErrorKind.Highlight, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Adds a project highlight. A single recording of a file outside the project is first copied
    /// in and made a one-clip timeline, in the same undo step. Returns the new highlight's ID.
    /// </summary>
    public async Task<string?> AddHighlightAsync(string? name, StudioHighlightRange range, CancellationToken cancellationToken = default)
    {
        if (!CanAddHighlight || Model is not { } model)
        {
            return null;
        }

        if (model.CanAddHighlight)
        {
            return SaveHighlight(null, null, name, range);
        }

        var start = BeginTimelineChange();
        if (start.Lease is not { } lease)
        {
            _ = Report(StudioTimelineChangeOutcome.Refused(start.Failure, start.Message));
            return null;
        }

        StudioPreparedTimelineEdit? prepared = null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            prepared = await _timelineStore!.StageTimelineAsync(lease.BaseProject, [], cancellation.Token);
            var proposal = StudioProjectHighlights.Set(prepared.BaseProject with { SchemaVersion = 4 }, null, name, range, out var id);
            var edit = prepared;
            var outcome = CommitTimelineChange(lease, proposal, project => edit.Commit(project, cancellation.Token));
            if (!outcome.Succeeded)
            {
                _ = Report(outcome);
                return null;
            }

            return id;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (StudioProjectStaleException)
        {
            _ = Report(StudioTimelineChangeOutcome.Refused(StudioTimelineChangeFailure.StaleDisk, ChangedOutsideMessage));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or NotSupportedException or StudioProjectInvalidException or ArgumentException or InvalidOperationException)
        {
            ReportError(StudioEditorErrorKind.Highlight, $"Studio could not add this highlight: {ex.Message}");
            return null;
        }
        finally
        {
            prepared?.Dispose();
            lease.Dispose();
        }
    }

    /// <summary>Removes a highlight. False when it was not there.</summary>
    public bool RemoveHighlight(string id, string? segmentId)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        return Edit(model => model.RemoveHighlight(id, segmentId), false);
    }

    /// <summary>Adds a copy of a highlight after it. The copy's ID, or null.</summary>
    public string? DuplicateHighlight(string id, string? segmentId)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        return Edit(model => model.DuplicateHighlight(id, segmentId), null);
    }

    /// <summary>
    /// Renders a highlight's range of the finished video to a new movie, as the whole export
    /// would draw it there. The project is not saved, and the movie is not recorded as its export.
    /// </summary>
    public Task<StudioExportOutcome> ExportHighlightAsync(
        string id, string? segmentId, Func<string> createOutputPath, VideoCodec codec,
        StudioExportTarget? selectedTarget, StudioExportChoice? choice)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(createOutputPath);
        if (!CanExport || Model is not { } model || _paths is not { } paths)
        {
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        Pause();
        if (model.FindHighlight(id, segmentId) is not { Range: { } range })
        {
            ReportError(StudioEditorErrorKind.Export, "This highlight needs review. Fix its In and Out first.");
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        if (model.UsesFinishedCaptions && StudioFinishedCaptionTrack.IsStale(model.Manifest))
        {
            ReportError(StudioEditorErrorKind.Export, StudioFinishedCaptionTrack.ReviewMessage);
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        var task = ExportCoreAsync(model, paths, model.Manifest, null, createOutputPath, codec, selectedTarget,
            choice ?? StudioExportChoice.Default, range);
        _exportTask = task;
        return task;
    }

    /// <summary>
    /// Plays a range of the finished video with the main transport, from its start, and stops at
    /// its end, or starts it again there when <paramref name="loop"/> is set. Pausing ends it.
    /// </summary>
    public bool PlayRange(StudioHighlightRange range, bool loop)
    {
        if (!IsEditable || _preview is null || Model is not { IsTimeline: true } model
            || !(range.Duration > 0) || range.Start >= model.ProjectDuration)
        {
            return false;
        }

        ScrubProject(range.Start);
        TogglePlayback();
        if (!IsPlaying)
        {
            return false;
        }

        _rangePlayback = (range.Start, Math.Min(range.End, model.ProjectDuration), loop);
        RaiseChanged(StudioEditorChanges.Playback);
        return true;
    }

    // Called with each position a playing timeline reports. True when the range has taken it.
    private bool HandleRangePlayback(StudioEditorModel model, double position)
    {
        if (_rangePlayback is not { } play || position < play.End - 1e-6)
        {
            return false;
        }

        if (play.Loop)
        {
            SeekProject(play.Start, null);
            return true;
        }

        PausePreview();
        SeekProject(Math.Max(play.Start, play.End - (model.ProjectFrameDuration / 2)), null);
        return true;
    }
}

/// <summary>
/// What the first project highlight does to an older project: it becomes version 4, and a single
/// recording first becomes a one-clip timeline, with its video copied in when it is outside the project.
/// </summary>
public readonly record struct StudioHighlightUpgrade(bool ConvertsRecording, bool CopiesRecording);
