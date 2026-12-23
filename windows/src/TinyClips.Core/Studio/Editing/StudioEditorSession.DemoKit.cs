using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Studio.Editing;

public sealed class StudioKitSnapshot
{
    private readonly StudioProjectPaths _paths;
    private readonly StudioEvents _events;
    private readonly IStudioExportService _exporter;
    private readonly StudioExporter _media = new();

    internal StudioKitSnapshot(StudioProject project, StudioProjectPaths paths, StudioEvents events,
        IStudioExportService exporter, double duration)
    {
        Project = project;
        _paths = paths;
        _events = events;
        _exporter = exporter;
        Duration = duration;
    }

    public StudioProject Project { get; }
    public double Duration { get; }
    internal StudioProjectPaths Paths => _paths;
    internal StudioEditableState EditableState => _editableState ??= StudioEditableState.From(Project);
    private StudioEditableState? _editableState;
    public string ResolveDestination(string folder, string? savedProjectFile)
    {
        var resolved = StudioExportTarget.ResolvePath(folder);
        if (!Directory.Exists(resolved))
            throw new IOException("The Demo Kit folder no longer exists.");
        if (IsInside(_paths.ProjectDirectory) ||
            (savedProjectFile is not null && Path.GetDirectoryName(savedProjectFile) is { } saved && IsInside(saved)))
            throw new IOException("Choose a Demo Kit folder outside the working and saved project folders.");
        return resolved;

        bool IsInside(string projectFolder)
        {
            var root = StudioExportTarget.ResolvePath(projectFolder);
            return string.Equals(resolved, root, StringComparison.OrdinalIgnoreCase) ||
                resolved.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
    }

    public Task<byte[]> RenderStillAsync(double time, CancellationToken token)
    {
        if (StudioFinishedCaptionTrack.WouldDrawStale(Project))
            throw new StudioProjectInvalidException(StudioFinishedCaptionTrack.ReviewMessage);
        return _media.RenderPngAsync(Project, _events, _paths, time, token);
    }

    public Task<string> WriteVideoAsync(string path, VideoCodec codec, StudioExportChoice choice,
        bool omitCaptions, CancellationToken token, Action validateCommit)
    {
        if (StudioFinishedCaptionTrack.WouldDrawStale(Project) && !omitCaptions)
            throw new StudioProjectInvalidException(StudioFinishedCaptionTrack.ReviewMessage);
        var movie = omitCaptions ? StudioFinishedCaptionTrack.OmitForMovie(Project) : Project;
        return ScreenshotExportFile.WriteNewAsync(path,
            (stage, cancel) => _exporter.ExportAsync(movie, _events, _paths, stage, codec, choice, null, cancel), token, validateCommit);
    }

    public async Task<string> WriteGifAsync(StudioProject reviewedStep, StudioHighlightRange range, GifFitLimit limit,
        string path, CancellationToken token, Action validateCommit)
    {
        var gif = await StudioDemoKitMedia.FitGifAsync(reviewedStep, _paths, range, limit, token);
        return await gif.SaveNewAsync(path, token, validateCommit);
    }

    /// <summary>The project's own highlights, in finished-video time, for a GIF loop of one of them.</summary>
    public IReadOnlyList<StudioHighlightItem> ProjectHighlights =>
        [.. StudioProjectHighlights.List(Project).Where(item => item.SegmentId is null)];

    /// <summary>
    /// What a project highlight's GIF loop draws: the finished video, without its captions while
    /// they would be drawn stale. A GIF has no sound, so there is no mix to review first.
    /// </summary>
    public StudioProject HighlightLoopProject =>
        StudioFinishedCaptionTrack.WouldDrawStale(Project) ? StudioFinishedCaptionTrack.OmitForMovie(Project) : Project;

    public string Subtitles(StudioCaptionFormat format)
    {
        if (Project.Timeline?.FinishedCaptions is not { Active: true })
            throw new StudioProjectInvalidException("Create and review captions for the finished video on the Captions tab.");
        if (StudioFinishedCaptionTrack.IsStale(Project))
            throw new StudioProjectInvalidException(StudioFinishedCaptionTrack.ReviewMessage);
        var cues = StudioCaptionResolver.Resolve(Project);
        if (cues.Length == 0)
            throw new StudioProjectInvalidException("There are no reviewed subtitles to save.");
        return StudioCaptionFiles.Write(format, cues);
    }

    public StudioPlanChapters? Chapters() => Project.Plan is null ? null :
        StudioPlanChapters.Build(Project, StudioTimelineProjection.Map(Project));
}

public sealed partial class StudioEditorSession
{
    public StudioKitSnapshot? CaptureDemoKit() =>
        CanExport && Model is { } model && _paths is { } paths
            ? new(model.Manifest, paths, _events, _exporter, model.ProjectDuration)
            : null;

    public bool IsCurrentDemoKit(StudioKitSnapshot snapshot) =>
        CanExport && Model is { } model && _paths == snapshot.Paths
        && model.Manifest.Id == snapshot.Project.Id
        && (ReferenceEquals(model.Manifest, snapshot.Project)
            || snapshot.EditableState.ContentEquals(model.EditableState));
}
