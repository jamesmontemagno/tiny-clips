using TinyClips.Core.Models;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Preview;

namespace TinyClips.App.ViewModels.Studio;

/// <summary>
/// Export Step: one planned step rendered to its own movie (studio-project-format.md section 17.7).
/// The project, its timeline, its exports and its poster are left as they are.
/// </summary>
public sealed partial class StudioViewModel
{
    /// <summary>Whether the segment is an included, recorded step that can be exported on its own just now.</summary>
    public bool CanExportSegment(string segmentId) => _exportFlow.IsIdle && IsExportableSegment(segmentId);

    // Whether the step can be exported, whatever export the window is in.
    private bool IsExportableSegment(string segmentId) =>
        IsReady && _session.CanExport && _session.Model?.Manifest is { } manifest
        && StudioSegmentExport.CanExport(manifest, segmentId);

    public StudioHighlightRange? HighlightRange(string segmentId, StudioStepHighlight highlight) =>
        _session.Model?.Manifest is { } manifest ? StudioStepHighlights.Resolve(manifest, segmentId, highlight) : null;

    public bool RemoveHighlight(string segmentId, string id) => _session.SetHighlight(segmentId, id, null, default);

    public bool IsCurrentHighlight(string segmentId, StudioStepHighlight highlight, StudioHighlightRange? reviewedRange) =>
        reviewedRange is not null && _session.GetSegment(segmentId)?.Highlights?.FirstOrDefault(item => item.Id == highlight.Id) == highlight
        && HighlightRange(segmentId, highlight) == reviewedRange;

    public bool IsCurrentStep(StudioSegmentStep reviewed, IEnumerable<string> narrationIds) =>
        _exportFlow.IsIdle && IsUnchangedStep(reviewed, narrationIds);

    private bool IsUnchangedStep(StudioSegmentStep reviewed, IEnumerable<string> narrationIds) =>
        IsExportableSegment(reviewed.SegmentId)
        && SegmentStep(reviewed.SegmentId, narrationIds) is { } current
        && StudioProjectJson.WriteProject(current.Project) == StudioProjectJson.WriteProject(reviewed.Project);

    public StudioKitSnapshot? CaptureDemoKit() => _session.CaptureDemoKit();
    public bool IsCurrentDemoKit(StudioKitSnapshot snapshot) => _session.IsCurrentDemoKit(snapshot);
    public double DemoKitPlayhead => _session.ProjectPlayhead;

    /// <summary>The step as the current edit has it, with the chosen narration. Null when it can no longer be exported.</summary>
    public StudioSegmentStep? SegmentStep(string segmentId, IEnumerable<string> narrationIds)
    {
        if (_session.Model?.Manifest is not { } manifest) return null;
        try
        {
            return StudioSegmentExport.Build(manifest, segmentId, narrationIds);
        }
        catch (StudioProjectInvalidException)
        {
            return null;
        }
    }

    /// <summary>Pauses the editor and prepares to show the step.</summary>
    public void BeginSegmentExport()
    {
        CommitTypedPlanText();
        CommitCaptionText();
        Pause();
    }

    /// <summary>
    /// A preview of its own for the step. The caller disposes it. Finished captions are drawn
    /// against the step's own mix so the user sees what they are asked to review; that preview-only
    /// copy never approves them for export.
    /// </summary>
    public Task<IStudioPreview?> OpenStepPreviewAsync(StudioSegmentStep step, CancellationToken cancellationToken)
    {
        var shown = StepNeedsCaptionReview(step)
            ? StudioSegmentExport.MarkReviewed(step.Project, StepMix(step))
            : step.Project;
        return _session.OpenStepPreviewAsync(shown, cancellationToken);
    }

    public StudioExportOptionsModel SegmentExportOptions(StudioSegmentStep step) =>
        StudioExportPresets.CreateOptions(step.Project, _settings.VideoCodec,
            new StudioExportChoice(_settings.StudioExportResolution, _settings.StudioExportQuality));

    /// <summary>The fingerprint of the step's mix, which the user marks reviewed after listening to it.</summary>
    public static string StepMix(StudioSegmentStep step) => StudioFinishedCaptionTrack.Fingerprint(step.Project);

    /// <summary>Whether drawing the step's finished captions needs a review of its own mix first.</summary>
    public static bool StepNeedsCaptionReview(StudioSegmentStep step) => StudioFinishedCaptionTrack.WouldDrawStale(step.Project);

    /// <summary>
    /// Asks for the file and renders the step the user previewed, <paramref name="reviewed"/>.
    /// <paramref name="reviewedMix"/> is the step mix the user marked reviewed;
    /// <paramref name="omitCaptions"/> is an explicit "Export without captions".
    /// </summary>
    public async Task<StudioExportOutcome> ExportSegmentAsync(
        StudioSegmentStep reviewed,
        IReadOnlyCollection<string> narrationIds,
        StudioExportOptionsModel options,
        string? reviewedMix,
        bool omitCaptions,
        StudioStepHighlight? highlight = null,
        StudioHighlightRange? range = null)
    {
        CommitCaptionText();
        if (!_exportFlow.IsIdle) return StudioExportOutcome.NotStarted;
        var segmentId = reviewed.SegmentId;
        var step = reviewed;
        if (!IsUnchanged(step))
        {
            ShowExportError("The step changed. Open Export step again to review it.");
            return StudioExportOutcome.NotStarted;
        }
        try
        {
            StudioEditorSession.SegmentMovie(step.Project, omitCaptions ? null : reviewedMix, omitCaptions);
        }
        catch (StudioProjectInvalidException ex)
        {
            ShowExportError(ex.Message);
            return StudioExportOutcome.NotStarted;
        }

        StudioExportTarget target;
        _exportFlow.TryBeginChoosing(StudioExportKind.Step);
        try
        {
            try
            {
                Pause();
                var saved = SavedProjectFile;
                var folder = saved is not null ? Path.GetDirectoryName(saved)! : _storage.OutputDirectory(CaptureType.Video);
                if (saved is not null && !Directory.Exists(folder))
                {
                    ShowExportError("The project folder is unavailable. Choose another folder for this export.");
                    folder = _storage.OutputDirectory(CaptureType.Video);
                }

                if (ChooseExportFile is null)
                {
                    throw new InvalidOperationException("The Studio export file picker is not available.");
                }

                var name = StudioPlanChapters.PublicTitle(highlight?.Name ?? step.Title) ?? ClipName;
                var path = await ChooseExportFile(folder, StudioProjectFolder.FolderName(name) + ".mp4");
                if (path is null) return StudioExportOutcome.Cancelled;
                target = StudioExportTarget.Capture(path);
                // A step must not replace an existing movie, such as the project's own export.
                if (target.Length.HasValue)
                {
                    ShowExportError("Choose a new filename: a step export can't replace an existing file.");
                    return StudioExportOutcome.NotStarted;
                }
            }
            catch (Exception ex)
            {
                ShowExportError($"The export destination could not be chosen: {ex.Message}");
                return StudioExportOutcome.Failed;
            }

            // The edit can change while the picker is up. Export what the user reviewed or nothing.
            CommitCaptionText();
            if (!IsUnchanged(step))
            {
                ShowExportError("The step changed. Open Export step again to review it.");
                return StudioExportOutcome.NotStarted;
            }

            var remembered = options.ChoiceToRemember;
            _settings.StudioExportResolution = remembered.Resolution;
            _settings.StudioExportQuality = remembered.Quality;
            _exportFlow.TryBeginRendering();
            var wasExporting = _session.IsExporting;
            var export = _session.ExportSegmentAsync(segmentId, narrationIds, reviewedMix, omitCaptions,
                () => target.Path, _settings.VideoCodec, target, options.Choice, highlight);
            if (!wasExporting && _session.IsExporting)
            {
                Announce(highlight is null ? "Exporting step." : "Exporting highlight.", "StudioExportStarted", StudioAnnouncementKind.Information);
            }

            var outcome = await export;
            if (outcome == StudioExportOutcome.Cancelled && !_session.IsClosed)
            {
                Announce("Export cancelled.", "StudioExportCancelled", StudioAnnouncementKind.Stopped);
            }

            return outcome;
        }
        finally
        {
            _exportFlow.Finish();
        }

        bool IsUnchanged(StudioSegmentStep shown) =>
            IsUnchangedStep(shown, narrationIds) && (highlight is null || IsCurrentHighlight(segmentId, highlight, range));
    }
}
