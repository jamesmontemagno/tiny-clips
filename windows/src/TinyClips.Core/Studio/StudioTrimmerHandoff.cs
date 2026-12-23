using System.Text.Json;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio;

/// <summary>The paused trimmer's source clock. Preview speed and playhead never go into a project.</summary>
public sealed record StudioTrimmerHandoff(
    string VideoPath, StudioMediaFileIdentity Source, VideoTrimSnapshot Selection,
    double Playhead, double FrameDuration, double PreviewSpeed)
{
    /// <summary>
    /// The moments marked while recording, in the time of <see cref="VideoPath"/>. The draft keeps
    /// them as its recording's marks; the trimmer's selection hides but never drops them.
    /// </summary>
    public IReadOnlyList<double> Moments { get; init; } = [];

    public double InitialSourceTime => Playhead >= Selection.End
        ? Math.Max(Selection.Start, VideoTrimRange.StepFrame(Selection.End, FrameDuration, -1, Selection.Duration))
        : Math.Max(Selection.Start, Playhead);

    internal StudioEdits Validate(StudioRecordingSourceInfo video)
    {
        var edits = new StudioEdits { TrimStart = Selection.Start, TrimEnd = Selection.End };
        if (video.Width <= 0 || video.Height <= 0 || video.RotationDegrees is not (0 or 90 or 180 or 270)
            || !double.IsFinite(video.Duration) || video.Duration <= 0
            || !double.IsFinite(video.FrameRate) || video.FrameRate <= 0
            || !double.IsFinite(Selection.Duration) || Selection.Duration <= 0
            || Math.Abs(video.Duration - Selection.Duration) > VideoTrimRange.Tolerance
            || !double.IsFinite(Playhead) || !double.IsFinite(FrameDuration) || FrameDuration <= 0
            || !double.IsFinite(PreviewSpeed) || PreviewSpeed <= 0
            || !double.IsFinite(Selection.Start) || !double.IsFinite(Selection.End)
            || Selection.Start < 0 || Selection.Start >= Selection.End || Selection.End > Selection.Duration
            || new StudioTimeMap(Selection.Duration, edits).OutputDuration < Math.Min(StudioEditorModel.MinimumDuration, Selection.Duration) - 1e-9)
        {
            throw new StudioProjectInvalidException("Studio can't play this selection. Check the original video and the In and Out marks.");
        }
        return edits;
    }
}

/// <summary>Kept only by the originating trimmer until its editor has opened successfully.</summary>
public sealed record StudioTrimmerDraft(StudioProject Project, StudioMediaFileIdentity Media)
{
    public bool HasSelection(StudioTrimmerHandoff handoff) =>
        Project.Edits.TrimStart == handoff.Selection.Start && Project.Edits.TrimEnd == handoff.Selection.End
        && Project.Audio.Muted == handoff.Selection.RemoveAudio;

    internal bool Matches(StudioProject current) =>
        Project.Id == current.Id && Project.Sources.Screen.File == current.Sources.Screen.File
        && Project.Sources.Screen.External == current.Sources.Screen.External
        && StudioEditableState.From(Project).ContentEquals(StudioEditableState.From(current));
}

public sealed partial class StudioProjectStore
{
    /// <summary>Resolve on disk, not from a possibly stale Library or export index.</summary>
    public StudioProject? FindTrimmerMatch(StudioTrimmerHandoff handoff)
    {
        lock (_sync)
        {
            using var source = OpenExpectedMedia(handoff.VideoPath, handoff.Source);
            return TrimmerMatchUnlocked(handoff);
        }
    }

    private StudioProject? TrimmerMatchUnlocked(StudioTrimmerHandoff handoff)
    {
        bool Matches(string path) => PathEquals(path, handoff.VideoPath) || PathEquals(path, handoff.Source.Path)
            || (File.Exists(path) && PathEquals(StudioExportTarget.ResolvePath(path), handoff.Source.Path));
        StudioProject? flat = null;
        foreach (var folder in EnumerateProjectFolders())
        {
            if (TryLoadProject(folder) is not { } project) continue;
            if (project.Exports.Any(export => !string.IsNullOrWhiteSpace(export.Path) && Matches(export.Path)))
                return project;
            if (flat is null && StudioTimelineEditing.IsFlatRecording(project) && Matches(GetPaths(project).ScreenPath))
                flat = project;
        }
        return flat;
    }

    /// <summary>
    /// A match authorizes a separate copy, never an edit to the match. Null means the match
    /// changed while the user was choosing or the file was copying; ask again.
    /// </summary>
    public StudioTrimmerDraft? TryCreateTrimmerDraft(
        StudioTrimmerHandoff handoff, string appVersion,
        string? expectedMatchId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var input = OpenExpectedMedia(handoff.VideoPath, handoff.Source);
        var video = ProbeTimelineVideo(handoff.Source.Path);
        var edits = handoff.Validate(video);
        // The probe measures coded pixels. Like StudioVideoProbe, v1 layout needs the upright size.
        if (video.RotationDegrees is 90 or 270)
            video = video with { Width = video.Height, Height = video.Width };
        var paths = BeginRecording();
        using var use = AcquireProjectUse(paths.ProjectId);
        var committed = false;
        try
        {
            // A folder without project.json is not a draft. Copy outside the store lock.
            var copy = expectedMatchId is null ? null :
                StageMediaFile(handoff.VideoPath, paths.ProjectDirectory, cancellationToken, handoff.Source);
            var media = handoff.Source;
            using var staged = copy is null ? null : StudioMediaFileIdentity.Open(copy, out media);
            lock (_sync)
            {
                using var source = OpenExpectedMedia(handoff.VideoPath, handoff.Source);
                var match = TrimmerMatchUnlocked(handoff);
                if (match?.Id != expectedMatchId) return null;
                cancellationToken.ThrowIfCancellationRequested();
                var project = BuildFlatProject(paths.ProjectId, NormalizePath(handoff.VideoPath),
                    video with { Duration = handoff.Selection.Duration }, appVersion);
                project.Sources.ExtensionData["mediaKind"] = JsonSerializer.SerializeToElement("flatVideo");
                var moments = RecordingMoments.Playable(
                    handoff.Moments, project.Sources.Screen.Duration, 1 / project.Sources.Screen.FrameRate);
                var screen = project.Sources.Screen with
                {
                    RotationDegrees = video.RotationDegrees,
                    Moments = moments.Count == 0 ? null : [.. moments],
                };
                if (copy is not null)
                {
                    screen = screen with { External = false, File = Path.GetFileName(copy) };
                    project = project with { Name = $"{project.Name} (Studio copy {paths.ProjectId[..8]})" };
                }
                project = project with
                {
                    Sources = project.Sources with { Screen = screen },
                    Edits = edits,
                    Audio = new StudioAudio { Muted = handoff.Selection.RemoveAudio },
                };
                SaveProjectFile(paths.ProjectDirectory, project);
                committed = true;
                return new(project, media);
            }
        }
        finally
        {
            if (!committed) DeleteFolderQuietly(paths.ProjectDirectory);
        }
    }

    public IDisposable HoldTrimmerMedia(StudioTrimmerDraft draft) =>
        OpenExpectedMedia(GetPaths(draft.Project).ScreenPath, draft.Media);
}
