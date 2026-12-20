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
    internal StudioEditableState EditableState => _editableState ??= StudioEditableState.From(Project);
    private StudioEditableState? _editableState;
    public bool CanUseDestination(string folder)
    {
        var relative = Path.GetRelativePath(_paths.ProjectDirectory, folder);
        return Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public Task<byte[]> RenderStillAsync(double time, CancellationToken token)
    {
        if (StudioFinishedCaptionTrack.WouldDrawStale(Project))
            throw new StudioProjectInvalidException(StudioFinishedCaptionTrack.ReviewMessage);
        return _media.RenderPngAsync(Project, _events, _paths, time, token);
    }

    public Task<string> WriteVideoAsync(string path, VideoCodec codec, StudioExportChoice choice,
        bool omitCaptions, CancellationToken token)
    {
        if (Project.Timeline?.FinishedCaptions is { Active: true } && StudioFinishedCaptionTrack.IsStale(Project) && !omitCaptions)
            throw new StudioProjectInvalidException(StudioFinishedCaptionTrack.ReviewMessage);
        var movie = omitCaptions ? StudioFinishedCaptionTrack.OmitForMovie(Project) : Project;
        return ScreenshotExportFile.WriteNewAsync(path,
            (stage, cancel) => _exporter.ExportAsync(movie, _events, _paths, stage, codec, choice, null, cancel), token);
    }

    public Task<string> WriteGifAsync(StudioProject reviewedStep, StudioHighlightRange range, GifFitLimit limit,
        string path, CancellationToken token) =>
        StudioDemoKitMedia.WriteGifAsync(reviewedStep, _paths, range, limit, path, token);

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
        CanExport && Model is { } model
        && (ReferenceEquals(model.Manifest, snapshot.Project)
            || snapshot.EditableState.ContentEquals(model.EditableState));
}
