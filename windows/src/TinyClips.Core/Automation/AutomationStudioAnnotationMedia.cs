using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Automation;

/// <summary>A studio.annotation.media.add request, checked against its clip before any file is copied.</summary>
public sealed record AutomationAnnotationMediaRequest(
    string ClipId,
    StudioOverlaySourceKind Kind,
    string Path,
    double Start,
    double? End,
    StudioAnnotationAttach Attach,
    double X,
    double Y,
    double Width,
    double? Opacity,
    double? MediaStart,
    bool? MediaLoop)
{
    /// <summary>"image" or "video", as the annotation kind and in messages.</summary>
    public string Noun => Kind == StudioOverlaySourceKind.Video ? StudioAnnotationKinds.Video : StudioAnnotationKinds.Image;
}

/// <summary>
/// studio.annotation.media.add: a muted image or video annotation on one timeline clip, added as
/// the Studio editor's Image and Video tools add one. Only files in the capture folders or the
/// Library are eligible, as for studio.timeline.import.
/// </summary>
public static class AutomationStudioAnnotationMedia
{
    public const string Command = "studio.annotation.media.add";
    public const double DefaultWidth = StudioEditorModel.NewMediaWidth;
    private const double Tolerance = 1e-9;

    public static AutomationAnnotationMediaRequest Parse(StudioProject project, JsonObject parameters)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(parameters);
        if (!AutomationContract.Default.TryGetCommand(Command, out var command))
            throw new AutomationException(AutomationErrorCodes.NotSupported, $"{Command} is not available.");
        foreach (var (key, value) in parameters)
        {
            if (!command.Parameters.ContainsKey(key) || value is null) throw Invalid($"Unknown parameter {key}.");
        }

        var clipId = Text(parameters, "clipId") ?? throw Invalid("clipId is required.");
        var clip = StudioTimelineEditing.ToTimelineProject(project).Timeline?.Clips.FirstOrDefault(item => item.Id == clipId)
            ?? throw ClipNotFound(clipId);
        var kind = Text(parameters, "kind") switch
        {
            "image" => StudioOverlaySourceKind.Image,
            "video" => StudioOverlaySourceKind.Video,
            _ => throw Invalid("kind must be image or video."),
        };
        var path = Text(parameters, "path") is { Length: > 0 } supplied ? supplied : throw Invalid("path is required.");
        var attach = parameters.ContainsKey("attach") ? Text(parameters, "attach") switch
        {
            "frame" => StudioAnnotationAttach.Frame,
            "screen" => StudioAnnotationAttach.Screen,
            _ => throw Invalid("attach must be frame or screen."),
        } : StudioAnnotationAttach.Frame;
        var x = Range(parameters, "x", 0, 1) ?? 0.5;
        var y = Range(parameters, "y", 0, 1) ?? 0.5;
        var width = Range(parameters, "width", 0.01, 1) ?? DefaultWidth;
        var opacity = Range(parameters, "opacity", 0, 1);
        var mediaStart = Seconds(parameters, "mediaStart");
        bool? mediaLoop = !parameters.ContainsKey("mediaLoop") ? null : parameters["mediaLoop"]!.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid("mediaLoop must be true or false."),
        };
        if (kind == StudioOverlaySourceKind.Image && (mediaStart is not null || mediaLoop is not null))
            throw Invalid("mediaStart and mediaLoop are only for a video.");

        var start = Seconds(parameters, "start") ?? clip.SourceStart;
        var latestStart = clip.SourceEnd - StudioEditorModel.MinimumAnnotationDuration;
        if (start < clip.SourceStart - Tolerance || start > latestStart + Tolerance)
            throw Invalid("start must be from the clip's sourceStart to 0.1 seconds before its sourceEnd.");
        start = Math.Clamp(start, clip.SourceStart, Math.Max(clip.SourceStart, latestStart));
        var end = Seconds(parameters, "end");
        if (end is { } last && (last < start + StudioEditorModel.MinimumAnnotationDuration - Tolerance || last > clip.SourceEnd + Tolerance))
            throw Invalid("end must be at least 0.1 seconds after start and no later than the clip's sourceEnd.");

        return new(clipId, kind, path, start, end, attach, x, y, width, opacity, mediaStart, mediaLoop);
    }

    /// <summary>
    /// The resolved path of a regular image or video file directly in one of <paramref name="folders"/>,
    /// or exactly one of <paramref name="recentPaths"/>, with an extension of its kind.
    /// </summary>
    public static string ResolvePath(string path, StudioOverlaySourceKind kind, IEnumerable<string> folders, IEnumerable<string> recentPaths)
    {
        ArgumentNullException.ThrowIfNull(path);
        return kind == StudioOverlaySourceKind.Video
            ? AutomationStudioTimeline.ResolveCaptureFile(path, StudioAnnotationVideoImporter.Extensions,
                "path must be an absolute MP4, M4V or MOV path in a capture folder or the Library.", "video", folders, recentPaths)
            : AutomationStudioTimeline.ResolveCaptureFile(path, StudioAnnotationImageImporter.Extensions,
                "path must be an absolute PNG, JPEG or WebP path in a capture folder or the Library.", "image", folders, recentPaths);
    }

    /// <summary>
    /// Adds the staged <paramref name="source"/> to <paramref name="basis"/> as the Studio editor
    /// would, then places, sizes and times it as <paramref name="request"/> asks. The result is the
    /// whole edit, one undo step, and the annotation as it was added.
    /// </summary>
    public static (StudioProject Project, StudioAnnotation Annotation) Build(
        StudioProject basis, AutomationAnnotationMediaRequest request, StudioOverlaySource source)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(source);
        if (source.Kind != request.Kind) throw Invalid($"The file is not a {request.Noun}.");
        if (request.MediaStart is { } from && source.PlayableDuration is { } duration
            && from > Math.Max(0, duration - StudioEditorModel.MinimumAnnotationDuration) + Tolerance)
            throw Invalid("mediaStart must be before the last 0.1 seconds of the video.");

        var model = new StudioEditorModel(basis);
        model.SelectClip(request.ClipId);
        if (model.SelectedClipId != request.ClipId) throw ClipNotFound(request.ClipId);
        if (model.AddAnnotation(request.Noun, request.Start, null, mediaSource: source, mediaStart: request.MediaStart ?? 0).Index
            is not { } index)
            throw Invalid($"Studio could not add the {request.Noun} to this clip.");
        if (model.Project.Overlays.Annotations[index].Attach != request.Attach)
            model.SetAnnotationAttach(index, request.Attach, request.Start, null);
        model.SetAnnotationPoint(index, request.X, request.Y);
        model.SetAnnotationMediaWidth(index, request.Width);
        if (request.End is { } end) model.SetAnnotationEnd(index, end);
        if (request.Opacity is { } opacity) model.SetAnnotationMediaOpacity(index, opacity);
        if (request.MediaLoop is { } loops) model.SetAnnotationMediaLoop(index, loops);
        return (model.Manifest, model.Project.Overlays.Annotations[index]);
    }

    /// <summary>What was added and the project's new tokens; never a path or the media.</summary>
    public static JsonObject Result(StudioProject saved, AutomationAnnotationMediaRequest request, StudioAnnotation added)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(added);
        var annotation = saved.Timeline?.Clips.FirstOrDefault(clip => clip.Id == request.ClipId)?.Overlays?.Annotations
            .FirstOrDefault(item => item.Id == added.Id) ?? added;
        return new JsonObject
        {
            ["projectId"] = saved.Id,
            ["clipId"] = request.ClipId,
            ["annotationId"] = annotation.Id,
            ["sourceId"] = annotation.MediaSourceId,
            ["kind"] = annotation.Kind,
            ["start"] = annotation.Start,
            ["end"] = annotation.End,
            ["modifiedAt"] = AutomationStudioTimeline.ModifiedAt(saved),
            ["revision"] = AutomationStudioTimeline.Revision(saved),
        };
    }

    private static string? Text(JsonObject parameters, string key) =>
        parameters[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text
        : parameters.ContainsKey(key) ? throw Invalid($"{key} must be a string.") : null;

    private static double? Range(JsonObject parameters, string key, double minimum, double maximum)
    {
        if (!parameters.ContainsKey(key)) return null;
        if (Number(parameters, key) is { } number && number >= minimum - Tolerance && number <= maximum + Tolerance)
            return Math.Clamp(number, minimum, maximum);
        throw Invalid($"{key} must be a number from {minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)} to {maximum.ToString(System.Globalization.CultureInfo.InvariantCulture)}.");
    }

    private static double? Seconds(JsonObject parameters, string key)
    {
        if (!parameters.ContainsKey(key)) return null;
        if (Number(parameters, key) is { } number && number >= -Tolerance) return Math.Max(0, number);
        throw Invalid($"{key} must be a number of seconds, 0 or more.");
    }

    private static double? Number(JsonObject parameters, string key) =>
        parameters[key] is JsonValue value && value.GetValueKind() == JsonValueKind.Number
            && value.Deserialize<double>() is var number && double.IsFinite(number) ? number : null;

    private static AutomationException ClipNotFound(string clipId) =>
        new(AutomationErrorCodes.NotFound, $"No timeline clip with ID {clipId}.");

    private static AutomationException Invalid(string message) => new(AutomationErrorCodes.InvalidParams, message);
}
