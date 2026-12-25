using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Automation;

/// <summary>
/// The studio.highlight.* agent commands' rules and JSON (studio-project-format.md section 20).
/// Every change goes through <see cref="StudioProjectHighlights"/>, as the editor's do.
/// </summary>
public static class AutomationStudioHighlights
{
    public const string ListCommand = "studio.highlight.list";
    public const string SetCommand = "studio.highlight.set";
    public const string DeleteCommand = "studio.highlight.delete";
    public const string ExportCommand = "studio.highlight.export";
    public const string InvalidOutputMessage = "outputPath must be an MP4 or GIF directly inside the configured video folder.";
    public const string NeedsReviewMessage = "This highlight needs review. Set its start and end first.";
    public const long DefaultGifBytes = 10_000_000;

    private const string PlanOnlyMessage = "This plan has nothing recorded yet. Record a segment of the plan before adding a highlight.";
    private const double Tolerance = 1e-6;

    /// <summary>The highlights as studio.highlight.list reports them. Reading never upgrades the project.</summary>
    public static JsonObject Describe(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var planOnly = AutomationStudioPlan.IsPlanOnly(project);
        var items = new JsonArray();
        foreach (var item in planOnly ? Array.Empty<StudioHighlightItem>() : StudioProjectHighlights.List(project))
        {
            items.Add(new JsonObject
            {
                ["id"] = item.Id,
                ["name"] = item.Name,
                ["tag"] = item.Tag,
                ["segmentId"] = item.SegmentId,
                ["takeId"] = item.TakeId,
                ["start"] = item.Range?.Start,
                ["end"] = item.Range?.End,
                ["duration"] = item.Range?.Duration,
                ["needsReview"] = item.NeedsReview,
            });
        }

        return new JsonObject
        {
            ["schemaVersion"] = project.SchemaVersion,
            ["duration"] = planOnly ? 0 : StudioTimelineProjection.Duration(project),
            ["highlights"] = items,
            ["modifiedAt"] = AutomationStudioTimeline.ModifiedAt(project),
            ["revision"] = AutomationStudioTimeline.Revision(project),
        };
    }

    /// <summary>
    /// The project with the highlight studio.highlight.set asks for. A single recording is
    /// read as a one-clip timeline, and a project highlight makes the project version 4; the
    /// caller saves a single recording through the timeline staging that copies its video in.
    /// </summary>
    /// <exception cref="AutomationException">The parameters are not possible, or name a highlight or step that is not there.</exception>
    /// <exception cref="StudioProjectInvalidException">The range cannot be marked.</exception>
    public static StudioProject Set(StudioProject project, JsonObject parameters, out string highlightId, out string? segmentId)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(parameters);
        var id = OptionalString(parameters, "id");
        var step = OptionalString(parameters, "segmentId");
        segmentId = step;
        var name = OptionalString(parameters, "name");
        var start = OptionalSeconds(parameters, "start");
        var end = OptionalSeconds(parameters, "end");
        if (AutomationStudioPlan.IsPlanOnly(project))
        {
            throw Invalid(PlanOnlyMessage);
        }

        var manifest = StudioTimelineEditing.ToTimelineProject(project);
        var existing = id is null ? null : StudioProjectHighlights.List(manifest).FirstOrDefault(item => item.Is(id, step))
            ?? throw NotFound(id, step);
        try
        {
            if (step is not null)
            {
                if (manifest.Plan?.Segments.Any(segment => segment.Id == step) != true)
                {
                    throw new AutomationException(AutomationErrorCodes.NotFound, $"No plan step with ID {step}.");
                }

                var found = StudioSegmentExport.Find(manifest, step)
                    ?? throw Invalid("Only an included, recorded step can have highlights.");
                var (stepStart, stepEnd) = (found.Origin, found.Origin + found.Duration);
                var stepRange = Range(start, end, existing, () =>
                {
                    var range = StudioProjectHighlights.DefaultRangeAt(manifest, stepStart);
                    return new(Math.Max(range.Start, stepStart), Math.Min(range.End, stepEnd));
                });
                if (stepRange is { } inside && (inside.Start < stepStart - Tolerance || inside.End > stepEnd + Tolerance))
                {
                    throw Invalid(string.Create(CultureInfo.InvariantCulture,
                        $"start and end must be inside the step, from {stepStart:0.###} to {stepEnd:0.###} seconds."));
                }

                return StudioProjectHighlights.SetStep(manifest, step, id, name, stepRange, out highlightId);
            }

            var duration = StudioTimelineProjection.Map(manifest).Duration;
            var projectRange = Range(start, end, existing, () => StudioProjectHighlights.DefaultRangeAt(manifest, 0));
            if (projectRange is { } wanted && wanted.End > duration + Tolerance)
            {
                throw Invalid(string.Create(CultureInfo.InvariantCulture,
                    $"end must be at most the video's length ({duration:0.###} s)."));
            }

            var upgraded = manifest.SchemaVersion < 4 ? manifest with { SchemaVersion = 4 } : manifest;
            var clamped = projectRange is { } asked ? new StudioHighlightRange(asked.Start, Math.Min(asked.End, duration)) : (StudioHighlightRange?)null;
            return StudioProjectHighlights.Set(upgraded, id, name, clamped, out highlightId);
        }
        catch (StudioHighlightNotFoundException)
        {
            throw NotFound(id ?? string.Empty, step);
        }
    }

    /// <summary>What studio.highlight.set returns, read back from the saved project.</summary>
    public static JsonObject SetResult(StudioProject saved, string highlightId, string? segmentId)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var item = StudioProjectHighlights.List(saved).FirstOrDefault(entry => entry.Is(highlightId, segmentId));
        return new JsonObject
        {
            ["projectId"] = saved.Id,
            ["id"] = highlightId,
            ["segmentId"] = segmentId,
            ["name"] = item?.Name,
            ["start"] = item?.Range?.Start,
            ["end"] = item?.Range?.End,
            ["schemaVersion"] = saved.SchemaVersion,
            ["modifiedAt"] = AutomationStudioTimeline.ModifiedAt(saved),
            ["revision"] = AutomationStudioTimeline.Revision(saved),
        };
    }

    /// <summary>The project without the highlight studio.highlight.delete names.</summary>
    /// <exception cref="AutomationException"><c>not_found</c> when it is not there.</exception>
    public static StudioProject Delete(StudioProject project, JsonObject parameters, out string highlightId, out string? segmentId)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(parameters);
        highlightId = OptionalString(parameters, "id") ?? throw Invalid("id is required.");
        segmentId = OptionalString(parameters, "segmentId");
        try
        {
            return StudioProjectHighlights.Remove(project, highlightId, segmentId);
        }
        catch (StudioHighlightNotFoundException)
        {
            throw NotFound(highlightId, segmentId);
        }
    }

    public static JsonObject DeleteResult(StudioProject saved, string highlightId, string? segmentId)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return new JsonObject
        {
            ["projectId"] = saved.Id,
            ["id"] = highlightId,
            ["segmentId"] = segmentId,
            ["modifiedAt"] = AutomationStudioTimeline.ModifiedAt(saved),
            ["revision"] = AutomationStudioTimeline.Revision(saved),
        };
    }

    /// <summary>
    /// The full path of a new .mp4 or .gif directly inside <paramref name="videoFolder"/>, and
    /// whether it is a GIF. The options of the other format are refused.
    /// </summary>
    public static (string Path, bool IsGif) Destination(JsonObject parameters, string? outputPath, string videoFolder)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var path = AutomationStudioFrameExport.Destination(outputPath, videoFolder, [".mp4", ".gif"], InvalidOutputMessage);
        var isGif = string.Equals(System.IO.Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);
        if (isGif && (Given(parameters, "resolution") || Given(parameters, "quality")))
        {
            throw Invalid("resolution and quality are only for an MP4.");
        }

        if (!isGif && (Given(parameters, "maxBytes") || Given(parameters, "priority")))
        {
            throw Invalid("maxBytes and priority are only for a GIF.");
        }

        return (path, isGif);
    }

    /// <summary>The GIF size limit: maxBytes (10,000,000 when left out) and priority (sharpText when left out).</summary>
    public static GifFitLimit GifLimit(JsonObject parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var bytes = DefaultGifBytes;
        if (parameters["maxBytes"] is { } raw)
        {
            var value = raw is JsonValue number && number.GetValueKind() == JsonValueKind.Number ? number.Deserialize<double>() : double.NaN;
            if (!(value >= 100_000 && value <= 100_000_000 && value == Math.Floor(value)))
            {
                throw Invalid("maxBytes must be a whole number from 100000 to 100000000.");
            }

            bytes = (long)value;
        }

        var priority = GifFitPriority.SharpText;
        if (parameters["priority"] is { } chosen)
        {
            priority = chosen is JsonValue text && text.GetValueKind() == JsonValueKind.String ? text.GetValue<string>() switch
            {
                "sharpText" => GifFitPriority.SharpText,
                "smoothMotion" => GifFitPriority.SmoothMotion,
                _ => throw Invalid("priority must be sharpText or smoothMotion."),
            } : throw Invalid("priority must be sharpText or smoothMotion.");
        }

        return new GifFitLimit(bytes, priority);
    }

    /// <summary>The range of finished video to render for a highlight.</summary>
    /// <exception cref="AutomationException">
    /// <c>not_found</c> for an unknown highlight; <c>conflict</c> when it or the finished captions
    /// need review; <c>invalid_params</c> for a GIF longer than 30 seconds.
    /// </exception>
    public static StudioHighlightRange ExportRange(StudioProject project, string highlightId, string? segmentId, bool isGif)
    {
        ArgumentNullException.ThrowIfNull(project);
        var item = StudioProjectHighlights.List(project).FirstOrDefault(entry => entry.Is(highlightId, segmentId))
            ?? throw NotFound(highlightId, segmentId);
        if (item.Range is not { } range)
        {
            throw new AutomationException(AutomationErrorCodes.Conflict, NeedsReviewMessage);
        }

        if (StudioFinishedCaptionTrack.WouldDrawStale(project))
        {
            throw new AutomationException(AutomationErrorCodes.Conflict, StudioFinishedCaptionTrack.ReviewMessage);
        }

        if (isGif && range.Duration > StudioProjectHighlights.MaxGifSeconds + Tolerance)
        {
            throw Invalid("A GIF can be up to 30 seconds long. Export this highlight as an MP4, or shorten it.");
        }

        return range;
    }

    /// <summary>
    /// A silent looping GIF of the range at 15 frames per second and at most 640 pixels on its
    /// long side, fitted under the limit as Demo Kit fits its loops.
    /// </summary>
    /// <exception cref="StudioProjectInvalidException">It cannot fit under the limit, or the range is not possible.</exception>
    public static Task<GifExport> RenderGifAsync(StudioProject project, StudioProjectPaths paths, StudioHighlightRange range,
        GifFitLimit limit, CancellationToken cancellationToken) =>
        StudioDemoKitMedia.FitGifAsync(project, paths, range, limit, cancellationToken);

    public static JsonObject ExportResult(string projectId, string path, bool isGif, StudioHighlightRange range,
        int width, int height, long bytes) => new()
    {
        ["projectId"] = projectId,
        ["path"] = path,
        ["format"] = isGif ? "gif" : "mp4",
        ["start"] = range.Start,
        ["end"] = range.End,
        ["durationSeconds"] = range.Duration,
        ["width"] = width,
        ["height"] = height,
        ["bytes"] = bytes,
    };

    // What start and end ask for. Neither, for a new highlight, is the default; neither, for an
    // existing one, keeps its range. One of them keeps the other end, unless it needs review.
    private static StudioHighlightRange? Range(double? start, double? end, StudioHighlightItem? existing,
        Func<StudioHighlightRange> fallback)
    {
        if (start is null && end is null)
        {
            return existing is null ? fallback() : null;
        }

        double from, to;
        if (existing is not null)
        {
            if ((start ?? existing.Range?.Start) is not { } kept || (end ?? existing.Range?.End) is not { } keptEnd)
            {
                throw Invalid("This highlight needs review. Give both start and end.");
            }

            (from, to) = (kept, keptEnd);
        }
        else if (start is { } givenStart && end is { } givenEnd)
        {
            (from, to) = (givenStart, givenEnd);
        }
        else
        {
            throw Invalid("Give both start and end, or neither.");
        }

        return to > from ? new(from, to) : throw Invalid("end must be after start.");
    }

    private static bool Given(JsonObject parameters, string key) => parameters[key] is not null;

    private static string? OptionalString(JsonObject parameters, string key)
    {
        if (parameters[key] is not { } node)
        {
            return null;
        }

        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String || value.GetValue<string>() is not { } text)
        {
            throw Invalid($"{key} must be a string.");
        }

        return string.IsNullOrWhiteSpace(text) ? throw Invalid($"{key} must not be blank.") : text;
    }

    private static double? OptionalSeconds(JsonObject parameters, string key)
    {
        if (parameters[key] is not { } node)
        {
            return null;
        }

        var seconds = node is JsonValue value && value.GetValueKind() == JsonValueKind.Number ? value.Deserialize<double>() : double.NaN;
        return double.IsFinite(seconds) && seconds >= 0 ? seconds : throw Invalid($"{key} must be a number of seconds, 0 or more.");
    }

    private static AutomationException NotFound(string id, string? segmentId) => new(AutomationErrorCodes.NotFound,
        segmentId is null ? $"No highlight with ID {id}." : $"No highlight with ID {id} in that step.");

    private static AutomationException Invalid(string message) => new(AutomationErrorCodes.InvalidParams, message);
}
