using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TinyClips.Core.Studio;

public sealed class StudioProjectInvalidException : Exception
{
    public StudioProjectInvalidException(string message)
        : base(message)
    {
    }

    public StudioProjectInvalidException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// The property that has to hold a plain file name and does not, such as
    /// <c>sources.screen.file</c>. Null where the project is invalid for another reason.
    /// </summary>
    public string? FileNameProperty { get; init; }
}

public sealed class StudioUnsupportedSchemaVersionException : Exception
{
    public StudioUnsupportedSchemaVersionException(int schemaVersion, int supportedVersion = StudioProject.SupportedSchemaVersion)
        : base($"Studio schema version {schemaVersion} is newer than supported version {supportedVersion}.")
    {
        SchemaVersion = schemaVersion;
    }

    public int SchemaVersion { get; }
}

public static class StudioProjectJson
{
    public static StudioProject ReadProject(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var defaults = ValidateProjectJson(json);

        try
        {
            var project = JsonSerializer.Deserialize(json, StudioJsonContext.Default.StudioProject)
                ?? throw new StudioProjectInvalidException("Project JSON did not contain a project.");
            project = project with
            {
                SchemaVersion = defaults.HasSchemaVersion ? project.SchemaVersion : StudioProject.CurrentSchemaVersion,
                CreatedAt = defaults.HasCreatedAt ? project.CreatedAt : DateTimeOffset.UnixEpoch,
                ModifiedAt = defaults.HasModifiedAt ? project.ModifiedAt : DateTimeOffset.UnixEpoch,
                LastOpenedAt = defaults.HasLastOpenedAt ? project.LastOpenedAt : DateTimeOffset.UnixEpoch,
            };
            project = ApplyDefaults(project, json);
            ValidateOverlaySources(project);
            StudioTimelineSound.Validate(project);
            StudioFinishedCaptionTrack.Validate(project);
            if (project.SchemaVersion >= 2 && project.Timeline is { Clips.Length: > 0 } timeline)
            {
                _ = new StudioTimelineMap(timeline, project.MediaSources!);
            }

            if (project.Plan is not null)
            {
                project = StudioPlanReconciler.Reconcile(project);
            }

            return project;
        }
        catch (JsonException ex)
        {
            throw new StudioProjectInvalidException("Project JSON is invalid.", ex);
        }
    }

    public static string WriteProject(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.SchemaVersion == 4 && project.Timeline is null)
            throw new StudioProjectInvalidException("Studio project version 4 requires a timeline.");
        if (project.Highlights is not null && project.SchemaVersion != 4)
            throw new StudioProjectInvalidException("Project highlights require schema version 4.");
        // A single recording is not read back below, so check its image overlays here.
        ValidateOverlaySources(project);
        if (project.Plan is not null)
        {
            project = StudioPlanReconciler.Reconcile(project);
        }

        if (project.Canvas is { MarkDefaults: not null } canvas)
        {
            project = project with { Canvas = canvas with { MarkDefaults = StudioMarkDefaults.Normalize(canvas.MarkDefaults) } };
        }

        project = NormalizeCalloutShapes(project);

        var json = JsonSerializer.Serialize(project, StudioJsonContext.Default.StudioProject);
        if (project.SchemaVersion >= 2 || project.Timeline?.FinishedCaptions is not null)
        {
            _ = ReadProject(json);
        }
        return json;
    }

    private static StudioProject NormalizeCalloutShapes(StudioProject project)
    {
        static StudioOverlays NormalizeOverlays(StudioOverlays overlays) =>
            overlays with { Annotations = NormalizeCalloutShapes(overlays.Annotations) };

        static StudioTimelineClip NormalizeClip(StudioTimelineClip clip) =>
            clip.Overlays is { } overlays ? clip with { Overlays = NormalizeOverlays(overlays) } : clip;

        var timeline = project.Timeline is { } lane
            ? lane with { Clips = lane.Clips.Select(NormalizeClip).ToArray() }
            : null;
        var plan = project.Plan is { } planValue
            ? planValue with
            {
                Segments = planValue.Segments.Select(segment => segment with
                {
                    Takes = segment.Takes.Select(take => take.Clips is { } clips
                        ? take with { Clips = clips.Select(NormalizeClip).ToArray() }
                        : take).ToArray(),
                }).ToArray(),
            }
            : null;

        return project with
        {
            Overlays = NormalizeOverlays(project.Overlays),
            Timeline = timeline,
            Plan = plan,
        };
    }

    private static StudioAnnotation[] NormalizeCalloutShapes(StudioAnnotation[] annotations) =>
        annotations.Select(annotation =>
        {
            var shape = Enum.IsDefined(annotation.CalloutShape) ? annotation.CalloutShape : StudioCalloutShape.Rectangle;
            annotation = annotation.Kind == StudioAnnotationKinds.Callout || shape == StudioCalloutShape.Rectangle
                ? annotation with { CalloutShape = shape }
                : annotation with { CalloutShape = StudioCalloutShape.Rectangle };
            return NormalizeSpotlight(annotation);
        }).ToArray();

    /// <summary>A spotlight's settings as they resolve, each left out at its default; any other kind has none.</summary>
    internal static StudioAnnotation NormalizeSpotlight(StudioAnnotation annotation)
    {
        if (annotation.Kind != StudioAnnotationKinds.Spotlight)
        {
            return annotation with
            {
                SpotlightShape = StudioSpotlightShape.Rectangle,
                SpotlightColor = null,
                SpotlightOpacity = null,
                SpotlightIncludeBackground = null,
            };
        }

        var color = annotation.ResolvedSpotlightColor;
        var opacity = annotation.ResolvedSpotlightOpacity;
        return annotation with
        {
            SpotlightShape = annotation.ResolvedSpotlightShape,
            SpotlightColor = color == StudioAnnotation.DefaultSpotlightColor ? null : color,
            SpotlightOpacity = opacity == StudioAnnotation.DefaultSpotlightOpacity ? null : opacity,
            SpotlightIncludeBackground = annotation.ResolvedSpotlightIncludeBackground ? null : false,
        };
    }

    private static void ValidateOverlaySources(StudioProject project)
    {
        var sources = project.OverlaySources ?? [];
        var registry = new Dictionary<string, StudioOverlaySource>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (string.IsNullOrWhiteSpace(source.Id) || registry.ContainsKey(source.Id)
                || !IsPlainFileName(source.File) || source.Width < 1 || source.Height < 1)
            {
                throw new StudioProjectInvalidException("Overlay sources require unique IDs, plain file names, and positive dimensions.");
            }

            if (!Enum.IsDefined(source.Kind) || (source.Kind == StudioOverlaySourceKind.Video && source.PlayableDuration is null))
            {
                throw new StudioProjectInvalidException("An overlay source must be an image, or a video with a positive duration.");
            }

            registry.Add(source.Id, source);
        }

        // A stashed take keeps its clips' annotations while it is off the timeline (section 17).
        var clips = (project.Timeline?.Clips ?? [])
            .Concat((project.Plan?.Segments ?? []).SelectMany(segment => segment.Takes).SelectMany(take => take.Clips ?? []));
        var media = project.Overlays.Annotations
            .Concat(clips.SelectMany(clip => clip.Overlays?.Annotations ?? []))
            .Where(annotation => StudioAnnotationKinds.IsMedia(annotation.Kind))
            .ToArray();
        if ((sources.Length > 0 || media.Length > 0) && project.SchemaVersion < StudioOverlaySource.MinimumSchemaVersion)
        {
            throw new StudioProjectInvalidException("Image and video overlays require Studio project version 4.");
        }

        foreach (var annotation in media)
        {
            var expected = annotation.Kind == StudioAnnotationKinds.Video ? StudioOverlaySourceKind.Video : StudioOverlaySourceKind.Image;
            if (annotation.MediaSourceId is null || !registry.TryGetValue(annotation.MediaSourceId, out var source) || source.Kind != expected)
            {
                throw new StudioProjectInvalidException(expected == StudioOverlaySourceKind.Video
                    ? "Video annotations must reference a registered video overlay source."
                    : "Image annotations must reference a registered image overlay source.");
            }

            if (expected == StudioOverlaySourceKind.Video
                && annotation.MediaStart is { } mediaStart && !(double.IsFinite(mediaStart) && mediaStart >= 0 && mediaStart < source.Duration))
            {
                throw new StudioProjectInvalidException("A video annotation must start playing before the end of its video.");
            }
        }
    }

    public static StudioEvents ReadEvents(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        ValidateSchemaVersion(json, allowMissingSchemaVersion: true, StudioProject.CurrentSchemaVersion);

        try
        {
            var events = JsonSerializer.Deserialize(json, StudioJsonContext.Default.StudioEvents) ?? new StudioEvents();
            return ApplyEventDefaults(events, json);
        }
        catch (JsonException ex)
        {
            throw new StudioProjectInvalidException("Events JSON is invalid.", ex);
        }
    }

    public static string WriteEvents(StudioEvents events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return JsonSerializer.Serialize(events, StudioJsonContext.Default.StudioEvents);
    }

    private static ProjectJsonDefaults ValidateProjectJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new StudioProjectInvalidException("Project JSON root must be an object.");
        }

        var hasSchemaVersion = HasNonNull(root, "schemaVersion");
        ValidateSchemaVersion(root, allowMissingSchemaVersion: true, StudioProject.SupportedSchemaVersion);
        RequireString(root, "id", "id");
        var schemaVersion = hasSchemaVersion && root.GetProperty("schemaVersion").ValueKind == JsonValueKind.Number
            ? root.GetProperty("schemaVersion").GetInt32()
            : StudioProject.CurrentSchemaVersion;
        if (schemaVersion == 4 && !HasNonNull(root, "timeline"))
            throw new StudioProjectInvalidException("Studio project version 4 requires a timeline.");
        if (HasNonNull(root, "timeline", "finishedCaptions"))
        {
            var track = root.GetProperty("timeline").GetProperty("finishedCaptions");
            if (track.ValueKind != JsonValueKind.Object || !track.TryGetProperty("active", out var active)
                || active.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new StudioProjectInvalidException("Finished captions require an explicit active flag.");
        }
        var hasPlan = HasNonNull(root, "plan");
        if (hasPlan)
        {
            if (root.GetProperty("plan").ValueKind != JsonValueKind.Object)
            {
                throw new StudioProjectInvalidException("Property plan must be an object.");
            }

            if (schemaVersion < 2)
            {
                throw new StudioProjectInvalidException("A plan requires schema version 2.");
            }
        }

        // A planned project with no clips has no source track yet (section 17.3).
        if (!hasPlan || HasTimelineClip(root))
        {
            ValidateRootSources(root);
        }

        ValidateProjectHighlights(root, schemaVersion);

        if (schemaVersion >= 2)
        {
            ValidateV2Timeline(root, hasPlan);
        }

        return new ProjectJsonDefaults(
            hasSchemaVersion,
            HasNonNull(root, "createdAt"),
            HasNonNull(root, "modifiedAt"),
            HasNonNull(root, "lastOpenedAt"));
    }

    private static bool HasTimelineClip(JsonElement root) =>
        root.TryGetProperty("timeline", out var timeline)
        && timeline.ValueKind == JsonValueKind.Object
        && timeline.TryGetProperty("clips", out var clips)
        && clips.ValueKind == JsonValueKind.Array
        && clips.EnumerateArray().Any(static clip => clip.ValueKind != JsonValueKind.Null);

    // Section 20: named ranges of the finished video, which only a version 4 project may have.
    private static void ValidateProjectHighlights(JsonElement root, int schemaVersion)
    {
        var highlights = OptionalArray(root, "highlights", "highlights");
        if (highlights.Length == 0)
        {
            return;
        }

        if (schemaVersion != 4)
        {
            throw new StudioProjectInvalidException("Project highlights require schema version 4.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var highlight in highlights)
        {
            RequireString(highlight, "id", "highlights[].id");
            RequireString(highlight, "name", "highlights[].name");
            ValidateHighlightAnchors(highlight, "highlights[]");
            if (!ids.Add(highlight.GetProperty("id").GetString()!))
                throw new StudioProjectInvalidException("Highlight IDs must be unique in the project.");
        }
    }

    private static void ValidateHighlightAnchors(JsonElement highlight, string path)
    {
        foreach (var boundary in new[] { "in", "out" })
        {
            var anchorPath = $"{path}.{boundary}";
            if (!highlight.TryGetProperty(boundary, out var anchor) || anchor.ValueKind != JsonValueKind.Object)
                throw new StudioProjectInvalidException($"Property {anchorPath} must be an object.");
            RequireString(anchor, "clipId", $"{anchorPath}.clipId");
            RequireNonNegativeFiniteNumber(anchor, "sourceTime", $"{anchorPath}.sourceTime");
        }
    }

    private static void ValidateRootSources(JsonElement root)
    {
        RequireObject(root, "sources", "sources");
        var sources = root.GetProperty("sources");
        RequireObject(sources, "screen", "sources.screen");
        var screen = sources.GetProperty("screen");
        RequirePositiveInt(screen, "width", "sources.screen.width");
        RequirePositiveInt(screen, "height", "sources.screen.height");
        RequireNonNegativeFiniteNumber(screen, "duration", "sources.screen.duration");

        if (sources.TryGetProperty("camera", out var camera) && camera.ValueKind != JsonValueKind.Null)
        {
            if (camera.ValueKind != JsonValueKind.Object)
            {
                throw new StudioProjectInvalidException("Required property sources.camera must be an object or null.");
            }

            RequirePositiveInt(camera, "width", "sources.camera.width");
            RequirePositiveInt(camera, "height", "sources.camera.height");
            RequireNonNegativeFiniteNumber(camera, "duration", "sources.camera.duration");
        }
    }

    private static void ValidateV2Timeline(JsonElement root, bool planned)
    {
        const string NonEmptySources = "Schema version 2 requires a non-empty mediaSources array.";
        var hasMediaSources = root.TryGetProperty("mediaSources", out var mediaSources) && mediaSources.ValueKind != JsonValueKind.Null;
        if (hasMediaSources ? mediaSources.ValueKind != JsonValueKind.Array : !planned)
        {
            throw new StudioProjectInvalidException(planned ? "Property mediaSources must be an array." : NonEmptySources);
        }

        if (!planned && mediaSources.GetArrayLength() == 0)
        {
            throw new StudioProjectInvalidException(NonEmptySources);
        }

        var sourceDurations = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var source in hasMediaSources ? mediaSources.EnumerateArray().ToArray() : [])
        {
            if (source.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            RequireString(source, "id", "mediaSources[].id");
            var id = source.GetProperty("id").GetString()!;
            if (!sourceDurations.TryAdd(id, 0))
            {
                throw new StudioProjectInvalidException("Schema version 2 media source IDs must be unique.");
            }

            if (!source.TryGetProperty("kind", out var kind)
                || kind.ValueKind != JsonValueKind.String
                || kind.GetString() is not ("nativeRecording" or "flatVideo"))
            {
                throw new StudioProjectInvalidException("Schema version 2 mediaSources[].kind must be nativeRecording or flatVideo.");
            }

            RequireObject(source, "sources", "mediaSources[].sources");
            var sourceFiles = source.GetProperty("sources");
            RequireObject(sourceFiles, "screen", "mediaSources[].sources.screen");
            var screen = sourceFiles.GetProperty("screen");
            RequirePositiveInt(screen, "width", "mediaSources[].sources.screen.width");
            RequirePositiveInt(screen, "height", "mediaSources[].sources.screen.height");
            RequireNonNegativeFiniteNumber(screen, "duration", "mediaSources[].sources.screen.duration");
            var screenFile = screen.TryGetProperty("file", out var fileProperty) && fileProperty.ValueKind == JsonValueKind.String
                ? fileProperty.GetString() ?? "screen.mp4"
                : "screen.mp4";
            var external = screen.TryGetProperty("external", out var externalProperty)
                && externalProperty.ValueKind == JsonValueKind.True;
            ValidateSourceFileName(screenFile, "mediaSources[].sources.screen.file", allowExternal: external);
            if (screen.TryGetProperty("rotationDegrees", out var rotation)
                && (rotation.ValueKind != JsonValueKind.Number || !rotation.TryGetDouble(out var degrees) || !double.IsFinite(degrees)))
            {
                throw new StudioProjectInvalidException("mediaSources[].sources.screen.rotationDegrees must be a finite number.");
            }

            if (sourceFiles.TryGetProperty("camera", out var camera) && camera.ValueKind != JsonValueKind.Null)
            {
                RequirePositiveInt(camera, "width", "mediaSources[].sources.camera.width");
                RequirePositiveInt(camera, "height", "mediaSources[].sources.camera.height");
                RequireNonNegativeFiniteNumber(camera, "duration", "mediaSources[].sources.camera.duration");
                var cameraFile = camera.TryGetProperty("file", out var cameraFileProperty)
                    && cameraFileProperty.ValueKind == JsonValueKind.String
                    ? cameraFileProperty.GetString() ?? "camera.mp4"
                    : "camera.mp4";
                ValidateSourceFileName(cameraFile, "mediaSources[].sources.camera.file", allowExternal: false);
            }

            if (sourceFiles.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.String)
            {
                ValidateSourceFileName(events.GetString() ?? string.Empty, "mediaSources[].sources.events", allowExternal: false);
            }

            if (kind.GetString() == "flatVideo"
                && ((sourceFiles.TryGetProperty("camera", out var flatCamera) && flatCamera.ValueKind != JsonValueKind.Null)
                    || (sourceFiles.TryGetProperty("events", out var flatEvents) && flatEvents.ValueKind != JsonValueKind.Null)))
            {
                throw new StudioProjectInvalidException("A flat video media source cannot claim native camera or event data.");
            }

            sourceDurations[id] = screen.GetProperty("duration").GetDouble();
        }
        if (sourceDurations.Count == 0 && !planned)
        {
            throw new StudioProjectInvalidException("Schema version 2 requires at least one non-null media source.");
        }

        const string NonEmptyClips = "Schema version 2 requires a non-empty timeline.clips array.";
        var clipElements = Array.Empty<JsonElement>();
        if (root.TryGetProperty("timeline", out var timeline) && timeline.ValueKind != JsonValueKind.Null)
        {
            if (timeline.ValueKind != JsonValueKind.Object)
            {
                throw new StudioProjectInvalidException(planned ? "Property timeline must be an object." : NonEmptyClips);
            }

            if (timeline.TryGetProperty("clips", out var clips) && clips.ValueKind != JsonValueKind.Null)
            {
                if (clips.ValueKind != JsonValueKind.Array)
                {
                    throw new StudioProjectInvalidException(planned ? "Property timeline.clips must be an array." : NonEmptyClips);
                }

                clipElements = clips.EnumerateArray().ToArray();
            }
        }

        if (!planned && clipElements.Length == 0)
        {
            throw new StudioProjectInvalidException(NonEmptyClips);
        }

        var clipIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clip in clipElements)
        {
            if (clip.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            RequireString(clip, "id", "timeline.clips[].id");
            RequireString(clip, "sourceId", "timeline.clips[].sourceId");
            var clipId = clip.GetProperty("id").GetString()!;
            var sourceId = clip.GetProperty("sourceId").GetString()!;
            if (!clipIds.Add(clipId))
            {
                throw new StudioProjectInvalidException("Schema version 2 timeline clip IDs must be unique.");
            }

            if (sourceDurations.ContainsKey(clipId))
            {
                throw new StudioProjectInvalidException("Schema version 2 source and clip IDs must be unique across the project.");
            }

            if (!sourceDurations.TryGetValue(sourceId, out var duration))
            {
                throw new StudioProjectInvalidException($"Timeline clip references unknown media source '{sourceId}'.");
            }

            RequireNonNegativeFiniteNumber(clip, "sourceStart", "timeline.clips[].sourceStart");
            RequireNonNegativeFiniteNumber(clip, "sourceEnd", "timeline.clips[].sourceEnd");
            var start = clip.GetProperty("sourceStart").GetDouble();
            var end = clip.GetProperty("sourceEnd").GetDouble();
            if (end <= start || end > duration)
            {
                throw new StudioProjectInvalidException("Timeline clip source range must be non-empty and within its media source.");
            }
        }
        if (clipIds.Count == 0 && !planned)
        {
            throw new StudioProjectInvalidException("Schema version 2 requires at least one non-null timeline clip.");
        }

        if (planned)
        {
            ValidatePlan(root.GetProperty("plan"), sourceDurations, clipIds);
        }
    }

    /// <summary>
    /// The plan errors that reconciliation cannot repair (section 17.2). Everything else, such as a stashed
    /// clip of an unknown source, is repaired when the project is reconciled.
    /// </summary>
    private static void ValidatePlan(JsonElement plan, IReadOnlyDictionary<string, double> sourceIds, IReadOnlySet<string> timelineClipIds)
    {
        if (!plan.TryGetProperty("segments", out var segments) || segments.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        if (segments.ValueKind != JsonValueKind.Array)
        {
            throw new StudioProjectInvalidException("Property plan.segments must be an array.");
        }

        var planIds = new HashSet<string>(StringComparer.Ordinal);
        var stashClipIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var segment in segments.EnumerateArray())
        {
            if (segment.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (segment.ValueKind != JsonValueKind.Object)
            {
                throw new StudioProjectInvalidException("Each plan.segments[] item must be an object.");
            }

            RequireString(segment, "id", "plan.segments[].id");
            if (!planIds.Add(segment.GetProperty("id").GetString()!))
            {
                throw new StudioProjectInvalidException("Plan segment and take IDs must be unique across the project.");
            }

            var highlightIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var highlight in OptionalArray(segment, "highlights", "plan.segments[].highlights"))
            {
                RequireString(highlight, "id", "plan.segments[].highlights[].id");
                RequireString(highlight, "name", "plan.segments[].highlights[].name");
                RequireString(highlight, "takeId", "plan.segments[].highlights[].takeId");
                ValidateHighlightAnchors(highlight, "plan.segments[].highlights[]");
                if (!highlightIds.Add(highlight.GetProperty("id").GetString()!))
                    throw new StudioProjectInvalidException("Highlight IDs must be unique within their step.");
            }

            foreach (var take in OptionalArray(segment, "takes", "plan.segments[].takes"))
            {
                RequireString(take, "id", "plan.segments[].takes[].id");
                if (!planIds.Add(take.GetProperty("id").GetString()!))
                {
                    throw new StudioProjectInvalidException("Plan segment and take IDs must be unique across the project.");
                }

                foreach (var clip in OptionalArray(take, "clips", "plan.segments[].takes[].clips"))
                {
                    RequireString(clip, "id", "plan.segments[].takes[].clips[].id");
                    var clipId = clip.GetProperty("id").GetString()!;
                    if (timelineClipIds.Contains(clipId) || sourceIds.ContainsKey(clipId) || !stashClipIds.Add(clipId))
                    {
                        throw new StudioProjectInvalidException("Stashed clip IDs must be unique across the project.");
                    }
                }
            }
        }
    }

    /// <summary>The non-null objects of an optional array property. Missing or null reads as empty.</summary>
    private static JsonElement[] OptionalArray(JsonElement element, string propertyName, string path)
    {
        if (!element.TryGetProperty(propertyName, out var array) || array.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            throw new StudioProjectInvalidException($"Property {path} must be an array.");
        }

        var items = NonNullArrayElements(array);
        if (items.Any(static item => item.ValueKind != JsonValueKind.Object))
        {
            throw new StudioProjectInvalidException($"Each {path}[] item must be an object.");
        }

        return items;
    }

    private static void ValidateSchemaVersion(string json, bool allowMissingSchemaVersion, int supportedVersion)
    {
        using var document = JsonDocument.Parse(json);
        ValidateSchemaVersion(document.RootElement, allowMissingSchemaVersion, supportedVersion);
    }

    private static void ValidateSchemaVersion(JsonElement root, bool allowMissingSchemaVersion, int supportedVersion)
    {
        if (!root.TryGetProperty("schemaVersion", out var schemaVersion))
        {
            if (allowMissingSchemaVersion)
            {
                return;
            }

            throw new StudioProjectInvalidException("Required property schemaVersion is missing.");
        }

        if (schemaVersion.ValueKind == JsonValueKind.Null && allowMissingSchemaVersion)
        {
            return;
        }

        if (schemaVersion.ValueKind != JsonValueKind.Number || !schemaVersion.TryGetInt32(out var value))
        {
            throw new StudioProjectInvalidException("Property schemaVersion must be an integer.");
        }

        if (value > supportedVersion)
        {
            throw new StudioUnsupportedSchemaVersionException(value, supportedVersion);
        }
    }

    private static void RequireObject(JsonElement element, string propertyName, string path)
    {
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.Object)
        {
            throw new StudioProjectInvalidException($"Required property {path} is missing.");
        }
    }

    private static void RequireString(JsonElement element, string propertyName, string path)
    {
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            throw new StudioProjectInvalidException($"Required property {path} is missing.");
        }
    }

    private static void RequirePositiveInt(JsonElement element, string propertyName, string path)
    {
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.Number
            || !property.TryGetInt32(out var value)
            || value < 1)
        {
            throw new StudioProjectInvalidException($"Required property {path} must be an integer of at least 1.");
        }
    }

    private static void RequireNonNegativeFiniteNumber(JsonElement element, string propertyName, string path)
    {
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.Number
            || !property.TryGetDouble(out var value)
            || !double.IsFinite(value)
            || value < 0)
        {
            throw new StudioProjectInvalidException($"Required property {path} must be a non-negative finite number.");
        }
    }

    private readonly record struct ProjectJsonDefaults(bool HasSchemaVersion, bool HasCreatedAt, bool HasModifiedAt, bool HasLastOpenedAt);

    private static StudioProject ApplyDefaults(StudioProject project, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var defaultProject = new StudioProject();
        var sources = project.Sources ?? new StudioSources();
        var defaultSources = new StudioSources();
        var screenSource = sources.Screen ?? new StudioScreenSource();
        var screenStyle = project.Screen ?? new StudioScreenStyle();
        var cameraStyle = project.Camera ?? new StudioCameraStyle();
        var canvas = project.Canvas ?? new StudioCanvas();
        canvas.Size?.Validate();
        var background = canvas.Background ?? new StudioBackground();
        var app = project.App ?? new StudioAppInfo();

        screenSource = screenSource with
        {
            File = HasNonNull(root, "sources", "screen", "file") ? screenSource.File : defaultSources.Screen.File,
            FrameRate = HasNonNull(root, "sources", "screen", "frameRate") ? screenSource.FrameRate : defaultSources.Screen.FrameRate,
            External = HasNonNull(root, "sources", "screen", "external") && screenSource.External,
        };
        ValidateSourceFileName(screenSource.File, "sources.screen.file", allowExternal: screenSource.External);

        var cameraSource = NormalizeCameraSource(sources.Camera, root);
        var eventsFile = Has(root, "sources", "events") ? sources.Events : defaultSources.Events;
        if (eventsFile is not null)
        {
            ValidateSourceFileName(eventsFile, "sources.events", allowExternal: false);
        }

        canvas = canvas with
        {
            Aspect = HasNonNull(root, "canvas", "aspect") ? canvas.Aspect : defaultProject.Canvas.Aspect,
            Padding = HasNonNull(root, "canvas", "padding") ? canvas.Padding : defaultProject.Canvas.Padding,
            MarkDefaults = StudioMarkDefaults.Normalize(canvas.MarkDefaults),
            Background = background with
            {
                Style = HasNonNull(root, "canvas", "background", "style") ? background.Style : defaultProject.Canvas.Background.Style,
                Preset = Has(root, "canvas", "background", "preset") ? background.Preset : defaultProject.Canvas.Background.Preset,
                Primary = HasNonNull(root, "canvas", "background", "primary") ? background.Primary : defaultProject.Canvas.Background.Primary,
                Secondary = Has(root, "canvas", "background", "secondary") ? background.Secondary : defaultProject.Canvas.Background.Secondary,
                GradientDirectionDegrees = HasNonNull(root, "canvas", "background", "gradientDirectionDegrees")
                    ? background.GradientDirectionDegrees
                    : defaultProject.Canvas.Background.GradientDirectionDegrees,
                Image = Has(root, "canvas", "background", "image") ? PlainFileNameOrNull(background.Image) : defaultProject.Canvas.Background.Image,
            },
        };

        screenStyle = screenStyle with
        {
            CornerRadius = HasNonNull(root, "screen", "cornerRadius") ? screenStyle.CornerRadius : defaultProject.Screen.CornerRadius,
            Shadow = HasNonNull(root, "screen", "shadow") ? screenStyle.Shadow : defaultProject.Screen.Shadow,
        };

        cameraStyle = cameraStyle with
        {
            Shape = HasNonNull(root, "camera", "shape") ? cameraStyle.Shape : defaultProject.Camera.Shape,
            CornerRadius = HasNonNull(root, "camera", "cornerRadius") ? cameraStyle.CornerRadius : defaultProject.Camera.CornerRadius,
            Mirror = HasNonNull(root, "camera", "mirror") ? cameraStyle.Mirror : defaultProject.Camera.Mirror,
            BorderColor = HasNonNull(root, "camera", "borderColor") ? cameraStyle.BorderColor : defaultProject.Camera.BorderColor,
            Shadow = HasNonNull(root, "camera", "shadow") ? cameraStyle.Shadow : defaultProject.Camera.Shadow,
            Cutout = HasNonNull(root, "camera", "cutout") ? cameraStyle.Cutout : defaultProject.Camera.Cutout,
        };

        var overlays = project.Overlays ?? new StudioOverlays();
        var clicks = overlays.Clicks ?? new StudioClickOverlay();
        var cursorOverlay = overlays.Cursor ?? new StudioCursorOverlay();
        var captionOverlay = overlays.Captions ?? new StudioCaptionOverlay();
        overlays = overlays with
        {
            Clicks = clicks with
            {
                Enabled = HasNonNull(root, "overlays", "clicks", "enabled") ? clicks.Enabled : defaultProject.Overlays.Clicks.Enabled,
                Color = HasNonNull(root, "overlays", "clicks", "color") ? clicks.Color : defaultProject.Overlays.Clicks.Color,
                Size = HasNonNull(root, "overlays", "clicks", "size") ? clicks.Size : defaultProject.Overlays.Clicks.Size,
                StrokeWidth = HasNonNull(root, "overlays", "clicks", "strokeWidth") ? clicks.StrokeWidth : defaultProject.Overlays.Clicks.StrokeWidth,
                Opacity = HasNonNull(root, "overlays", "clicks", "opacity") ? clicks.Opacity : defaultProject.Overlays.Clicks.Opacity,
                Duration = HasNonNull(root, "overlays", "clicks", "duration") ? clicks.Duration : defaultProject.Overlays.Clicks.Duration,
                Style = HasNonNull(root, "overlays", "clicks", "style") ? clicks.Style : defaultProject.Overlays.Clicks.Style,
            },
            Cursor = cursorOverlay with
            {
                Enabled = HasNonNull(root, "overlays", "cursor", "enabled") ? cursorOverlay.Enabled : defaultProject.Overlays.Cursor.Enabled,
                Size = HasNonNull(root, "overlays", "cursor", "size") ? cursorOverlay.Size : defaultProject.Overlays.Cursor.Size,
                ClickBounce = HasNonNull(root, "overlays", "cursor", "clickBounce") && cursorOverlay.ClickBounce,
                ClickBounceStyle = HasNonNull(root, "overlays", "cursor", "clickBounceStyle") ? cursorOverlay.ClickBounceStyle : defaultProject.Overlays.Cursor.ClickBounceStyle,
                ClickBounceAmount = HasNonNull(root, "overlays", "cursor", "clickBounceAmount") ? cursorOverlay.ClickBounceAmount : defaultProject.Overlays.Cursor.ClickBounceAmount,
                Smoothing = HasNonNull(root, "overlays", "cursor", "smoothing") ? cursorOverlay.Smoothing : defaultProject.Overlays.Cursor.Smoothing,
                HideWhenIdle = HasNonNull(root, "overlays", "cursor", "hideWhenIdle") ? cursorOverlay.HideWhenIdle : defaultProject.Overlays.Cursor.HideWhenIdle,
                IdleDelay = HasNonNull(root, "overlays", "cursor", "idleDelay") ? cursorOverlay.IdleDelay : defaultProject.Overlays.Cursor.IdleDelay,
            },
            Annotations = NormalizeAnnotations(overlays.Annotations, root),
            Captions = captionOverlay with
            {
                Enabled = HasNonNull(root, "overlays", "captions", "enabled") ? captionOverlay.Enabled : defaultProject.Overlays.Captions.Enabled,
                Size = HasNonNull(root, "overlays", "captions", "size") ? captionOverlay.Size : defaultProject.Overlays.Captions.Size,
                Position = HasNonNull(root, "overlays", "captions", "position") ? captionOverlay.Position : defaultProject.Overlays.Captions.Position,
                Appearance = HasNonNull(root, "overlays", "captions", "appearance") ? captionOverlay.Appearance : defaultProject.Overlays.Captions.Appearance,
            },
        };

        var plan = NormalizePlan(project.Plan, root);
        return project with
        {
            Name = HasNonNull(root, "name") ? project.Name : defaultProject.Name,
            App = app with
            {
                Platform = HasNonNull(root, "app", "platform") ? app.Platform : defaultProject.App.Platform,
                Version = HasNonNull(root, "app", "version") ? app.Version : defaultProject.App.Version,
            },
            Sources = sources with { Screen = screenSource, Camera = cameraSource, Events = eventsFile },
            MediaSources = HasNonNull(root, "mediaSources") ? NonNullItems(project.MediaSources) : plan is null ? null : [],
            Timeline = NormalizeTimeline(project.Timeline, root) ?? (plan is null ? null : new StudioTimeline()),
            Plan = plan,
            Canvas = canvas,
            Screen = screenStyle,
            Camera = cameraStyle,
            Scenes = NormalizeSceneDefaults(project.Scenes, root),
            Zooms = NormalizeZooms(project.Zooms, root),
            Edits = NormalizeEdits(project.Edits, root),
            Audio = NormalizeAudio(project.Audio, root),
            Overlays = overlays,
            Captions = NormalizeCaptions(project.Captions),
            Highlights = NonNullItems(project.Highlights),
            Exports = NormalizeExports(project.Exports, root),
        };
    }

    private static StudioTimeline? NormalizeTimeline(StudioTimeline? timeline, JsonElement root)
    {
        if (timeline is null)
        {
            return null;
        }

        var element = root.GetProperty("timeline");
        StudioAudioClip[]? audioClips = null;
        if (timeline.AudioClips is not null)
        {
            var items = NonNullArrayElements(element.GetProperty("audioClips"));
            audioClips = NonNullItems(timeline.AudioClips).Select((clip, index) => clip with
            {
                Name = clip.Name ?? string.Empty,
                Volume = HasNonNull(items[index], "volume") ? clip.Volume : 1,
            }).ToArray();
        }
        return timeline with
        {
            Clips = element.TryGetProperty("clips", out var clips) ? NormalizeClips(timeline.Clips, clips) : [],
            AudioSources = timeline.AudioSources is null ? null : NonNullItems(timeline.AudioSources),
            AudioClips = audioClips,
            FinishedCaptions = timeline.FinishedCaptions is { } track ? track with
            {
                Cues = NormalizeCaptions(new StudioCaptions { Cues = track.Cues }).Cues,
                Overlay = track.Overlay ?? new StudioCaptionOverlay(),
            } : null,
        };
    }

    private static StudioTimelineClip[] NormalizeClips(StudioTimelineClip[]? values, JsonElement clipsElement)
    {
        var clips = NonNullItems(values);
        if (clipsElement.ValueKind != JsonValueKind.Array)
        {
            return clips;
        }

        var elements = NonNullArrayElements(clipsElement);
        return clips.Select((clip, index) =>
            {
                var element = elements[index];
                // Clip payloads use v1 shapes, including defaults inside present optional fields.
                // Keep absent fields null so the projection can inherit project-level defaults.
                var local = ApplyDefaults(new StudioProject
                {
                    Screen = clip.Screen ?? new(),
                    Camera = clip.Camera ?? new(),
                    Scenes = clip.Scenes ?? [],
                    Zooms = clip.Zooms ?? [],
                    Edits = clip.Edits,
                    Audio = clip.Audio ?? new(),
                    Overlays = clip.Overlays ?? new(),
                    Captions = clip.Captions ?? new(),
                }, element.GetRawText());
                return clip with
                {
                    SegmentId = string.IsNullOrEmpty(clip.SegmentId) ? null : clip.SegmentId,
                    TakeId = string.IsNullOrEmpty(clip.TakeId) ? null : clip.TakeId,
                    Edits = local.Edits,
                    Screen = HasNonNull(element, "screen") ? local.Screen : null,
                    Camera = HasNonNull(element, "camera") ? local.Camera : null,
                    Scenes = HasNonNull(element, "scenes") ? local.Scenes : null,
                    Zooms = HasNonNull(element, "zooms") ? local.Zooms : null,
                    Audio = HasNonNull(element, "audio") ? local.Audio : null,
                    Overlays = HasNonNull(element, "overlays") ? local.Overlays : null,
                    Captions = HasNonNull(element, "captions") ? local.Captions : null,
                };
            }).ToArray();
    }

    private static StudioPlan? NormalizePlan(StudioPlan? plan, JsonElement root)
    {
        if (plan is null)
        {
            return null;
        }

        var segmentElements = root.TryGetProperty("plan", out var planElement) && planElement.ValueKind == JsonValueKind.Object
            && planElement.TryGetProperty("segments", out var segmentsElement)
                ? NonNullArrayElements(segmentsElement)
                : [];
        return plan with
        {
            Segments = NonNullItems(plan.Segments).Select((segment, segmentIndex) =>
            {
                var takeElements = segmentIndex < segmentElements.Length
                    && segmentElements[segmentIndex].ValueKind == JsonValueKind.Object
                    && segmentElements[segmentIndex].TryGetProperty("takes", out var takesElement)
                        ? NonNullArrayElements(takesElement)
                        : [];
                return segment with
                {
                    Title = segment.Title ?? string.Empty,
                    Highlights = NonNullItems(segment.Highlights).ToArray(),
                    Capture = segment.Capture is { Region: { IsValid: false } } capture ? capture with { Region = null } : segment.Capture,
                    Takes = NonNullItems(segment.Takes).Select((take, takeIndex) => take with
                    {
                        Name = take.Name ?? string.Empty,
                        SourceIds = take.SourceIds?.Where(static id => !string.IsNullOrEmpty(id)).ToArray() ?? [],
                        Clips = take.Clips is null
                            ? null
                            : NormalizeClips(
                                take.Clips,
                                takeIndex < takeElements.Length && takeElements[takeIndex].TryGetProperty("clips", out var clipsElement)
                                    ? clipsElement
                                    : default),
                    }).ToArray(),
                    ActiveTakeId = string.IsNullOrEmpty(segment.ActiveTakeId) ? null : segment.ActiveTakeId,
                };
            }).ToArray(),
        };
    }

    private static StudioCameraSource? NormalizeCameraSource(StudioCameraSource? cameraSource, JsonElement root)
    {
        if (!Has(root, "sources", "camera"))
        {
            return null;
        }

        if (!HasNonNull(root, "sources", "camera"))
        {
            return null;
        }

        cameraSource ??= new StudioCameraSource();
        cameraSource = cameraSource with
        {
            File = HasNonNull(root, "sources", "camera", "file") ? cameraSource.File : new StudioCameraSource().File,
        };
        ValidateSourceFileName(cameraSource.File, "sources.camera.file", allowExternal: false);
        return cameraSource;
    }

    private static StudioScene[] NormalizeSceneDefaults(StudioScene[]? scenes, JsonElement root)
    {
        if (scenes is null || scenes.Length == 0 || !root.TryGetProperty("scenes", out var scenesElement) || scenesElement.ValueKind != JsonValueKind.Array)
        {
            return [new StudioScene()];
        }

        var elements = NonNullArrayElements(scenesElement);
        var values = NonNullItems(scenes);
        var result = new StudioScene[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var scene = values[i];
            var element = i < elements.Length ? elements[i] : default;
            var bubble = scene.Bubble ?? new StudioBubble();
            var split = scene.Split ?? new StudioSplit();
            var transition = scene.Transition ?? new StudioTransition();
            result[i] = scene with
            {
                Start = HasNonNull(element, "start") ? scene.Start : 0,
                Layout = HasNonNull(element, "layout") ? scene.Layout : StudioLayout.Bubble,
                Bubble = bubble with
                {
                    Anchor = HasNonNull(element, "bubble", "anchor") ? bubble.Anchor : StudioAnchor.BottomRight,
                    Size = HasNonNull(element, "bubble", "size") ? bubble.Size : 0.24,
                    OffsetX = HasNonNull(element, "bubble", "offsetX") ? bubble.OffsetX : 0,
                    OffsetY = HasNonNull(element, "bubble", "offsetY") ? bubble.OffsetY : 0,
                },
                Split = split with
                {
                    CameraSide = HasNonNull(element, "split", "cameraSide") ? split.CameraSide : StudioCameraSide.Trailing,
                    CameraFraction = HasNonNull(element, "split", "cameraFraction") ? split.CameraFraction : 0.3,
                },
                Transition = transition with
                {
                    Kind = HasNonNull(element, "transition", "kind") ? transition.Kind : StudioTransitionKind.Cut,
                    Duration = HasNonNull(element, "transition", "duration") ? transition.Duration : 0.35,
                },
            };
        }

        return result;
    }

    private static StudioEdits NormalizeEdits(StudioEdits? edits, JsonElement root)
    {
        edits ??= new StudioEdits();
        return edits with
        {
            TrimStart = HasNonNull(root, "edits", "trimStart") ? edits.TrimStart : 0,
            TrimEnd = Has(root, "edits", "trimEnd") ? edits.TrimEnd : null,
            Cuts = HasNonNull(root, "edits", "cuts") ? NonNullItems(edits.Cuts) : [],
            Speed = NormalizeSpeedRanges(edits.Speed, root),
        };
    }

    private static StudioSpeedRange[] NormalizeSpeedRanges(StudioSpeedRange[]? speed, JsonElement root)
    {
        if (speed is null || speed.Length == 0 || !HasNonNull(root, "edits", "speed"))
        {
            return [];
        }

        var elements = NonNullArrayElements(root.GetProperty("edits").GetProperty("speed"));
        var values = NonNullItems(speed);
        for (var i = 0; i < values.Length; i++)
        {
            var element = i < elements.Length ? elements[i] : default;
            if (!HasNonNull(element, "rate"))
            {
                values[i] = values[i] with { Rate = 1 };
            }
        }

        return values;
    }

    private static StudioZoom[] NormalizeZooms(StudioZoom[]? zooms, JsonElement root)
    {
        if (zooms is null || zooms.Length == 0 || !root.TryGetProperty("zooms", out var zoomsElement) || zoomsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var elements = NonNullArrayElements(zoomsElement);
        var values = NonNullItems(zooms);
        var result = new StudioZoom[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var zoom = values[i];
            var element = i < elements.Length ? elements[i] : default;
            var focus = zoom.Focus ?? new StudioZoomFocus();
            result[i] = zoom with
            {
                Start = HasNonNull(element, "start") ? zoom.Start : 0,
                End = HasNonNull(element, "end") ? zoom.End : 0,
                Scale = HasNonNull(element, "scale") ? zoom.Scale : 2,
                Focus = focus with
                {
                    Mode = HasNonNull(element, "focus", "mode") ? focus.Mode : StudioZoomFocusMode.Point,
                    X = HasNonNull(element, "focus", "x") ? focus.X : 0.5,
                    Y = HasNonNull(element, "focus", "y") ? focus.Y : 0.5,
                },
                EaseIn = HasNonNull(element, "easeIn") ? zoom.EaseIn : 0.5,
                EaseOut = HasNonNull(element, "easeOut") ? zoom.EaseOut : 0.5,
                Origin = HasNonNull(element, "origin") ? zoom.Origin : StudioZoomOrigin.Manual,
            };
        }

        return result;
    }

    private static StudioAnnotation[] NormalizeAnnotations(StudioAnnotation[]? annotations, JsonElement root)
    {
        if (annotations is null || annotations.Length == 0
            || !root.TryGetProperty("overlays", out var overlaysElement) || overlaysElement.ValueKind != JsonValueKind.Object
            || !overlaysElement.TryGetProperty("annotations", out var annotationsElement) || annotationsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var elements = NonNullArrayElements(annotationsElement);
        var values = NonNullItems(annotations);
        var defaults = new StudioAnnotation();
        var result = new StudioAnnotation[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var annotation = values[i];
            var element = i < elements.Length ? elements[i] : default;
            result[i] = annotation with
            {
                Id = HasNonNull(element, "id") ? annotation.Id : defaults.Id,
                Kind = HasNonNull(element, "kind") ? annotation.Kind : defaults.Kind,
                Attach = HasNonNull(element, "attach") ? annotation.Attach : defaults.Attach,
                Start = HasNonNull(element, "start") ? annotation.Start : defaults.Start,
                End = HasNonNull(element, "end") ? annotation.End : defaults.End,
                X = HasNonNull(element, "x") ? annotation.X : defaults.X,
                Y = HasNonNull(element, "y") ? annotation.Y : defaults.Y,
                OffsetX = HasNonNull(element, "offsetX") ? annotation.OffsetX : defaults.OffsetX,
                OffsetY = HasNonNull(element, "offsetY") ? annotation.OffsetY : defaults.OffsetY,
                Text = HasNonNull(element, "text") ? annotation.Text : defaults.Text,
                Style = HasNonNull(element, "style") ? annotation.Style : defaults.Style,
                Size = HasNonNull(element, "size") ? annotation.Size : defaults.Size,
                Fill = HasNonNull(element, "fill") ? annotation.Fill : defaults.Fill,
                StrokeGradient = StudioAnnotationKinds.CanUseStrokeGradient(annotation.Kind) ? annotation.StrokeGradient : null,
                FillGradient = StudioAnnotationKinds.IsFillable(annotation.Kind) ? annotation.FillGradient : null,
                TextColor = HasNonNull(element, "textColor") ? annotation.TextColor : defaults.TextColor,
                Scale = HasNonNull(element, "scale") ? annotation.Scale : defaults.Scale,
                Rotation = HasNonNull(element, "rotation") ? annotation.Rotation : 0,
                Width = HasNonNull(element, "width") ? annotation.Width : defaults.Width,
                Height = HasNonNull(element, "height") ? annotation.Height : defaults.Height,
                CornerRadius = HasNonNull(element, "cornerRadius") ? annotation.CornerRadius : defaults.CornerRadius,
                ShapeFill = HasNonNull(element, "shapeFill") ? annotation.ShapeFill : defaults.ShapeFill,
                ShapeFillOpacity = HasNonNull(element, "shapeFillOpacity") ? annotation.ShapeFillOpacity : defaults.ShapeFillOpacity,
                RedactStyle = HasNonNull(element, "redactStyle") ? annotation.RedactStyle : defaults.RedactStyle,
                RedactLevel = HasNonNull(element, "redactLevel") ? annotation.RedactLevel : defaults.RedactLevel,
                PointerStyle = HasNonNull(element, "pointerStyle") ? annotation.PointerStyle : defaults.PointerStyle,
                CalloutShape = annotation.Kind == StudioAnnotationKinds.Callout && HasNonNull(element, "calloutShape") ? annotation.CalloutShape : defaults.CalloutShape,
                SpotlightShape = HasNonNull(element, "spotlightShape") ? annotation.SpotlightShape : defaults.SpotlightShape,
                Shadow = HasNonNull(element, "shadow") && annotation.Shadow,
            };
        }

        return result;
    }

    private static StudioAudio NormalizeAudio(StudioAudio? audio, JsonElement root)
    {
        audio ??= new StudioAudio();
        return audio with
        {
            Muted = HasNonNull(root, "audio", "muted") && audio.Muted,
            Volume = HasNonNull(root, "audio", "volume") ? audio.Volume : 1,
            SystemVolume = HasNonNull(root, "audio", "systemVolume") ? audio.SystemVolume : 1,
            MicrophoneVolume = HasNonNull(root, "audio", "microphoneVolume") ? audio.MicrophoneVolume : 1,
            Silences = audio.Silences is null ? null : NonNullItems(audio.Silences),
        };
    }

    private static StudioCaptions NormalizeCaptions(StudioCaptions? captions)
    {
        captions ??= new StudioCaptions();
        var cues = NonNullItems(captions.Cues);
        for (var i = 0; i < cues.Length; i++)
        {
            var words = NonNullItems(cues[i].Words);
            for (var j = 0; j < words.Length; j++)
            {
                words[j] = words[j] with { Text = words[j].Text ?? string.Empty };
            }

            cues[i] = cues[i] with
            {
                Id = cues[i].Id ?? string.Empty,
                Text = cues[i].Text ?? string.Empty,
                Words = words,
            };
        }

        return captions with { Cues = cues };
    }

    private static StudioExport[] NormalizeExports(StudioExport[]? exports, JsonElement root)
    {
        if (exports is null || exports.Length == 0 || !root.TryGetProperty("exports", out var exportsElement) || exportsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var elements = NonNullArrayElements(exportsElement);
        var values = NonNullItems(exports);
        var result = new StudioExport[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var export = values[i];
            var element = i < elements.Length ? elements[i] : default;
            result[i] = export with
            {
                Path = HasNonNull(element, "path") ? export.Path : string.Empty,
                ExportedAt = HasNonNull(element, "exportedAt") ? export.ExportedAt : DateTimeOffset.UnixEpoch,
            };
        }

        return result;
    }

    private static StudioEvents ApplyEventDefaults(StudioEvents events, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var capture = events.Capture ?? new StudioCaptureInfo();

        return events with
        {
            SchemaVersion = HasNonNull(root, "schemaVersion") ? events.SchemaVersion : StudioProject.CurrentSchemaVersion,
            Capture = capture with
            {
                Width = HasNonNull(root, "capture", "width") ? capture.Width : 0,
                Height = HasNonNull(root, "capture", "height") ? capture.Height : 0,
                Scale = HasNonNull(root, "capture", "scale") ? capture.Scale : 1,
                Kind = HasNonNull(root, "capture", "kind") ? capture.Kind : StudioCaptureKind.Display,
            },
            Clicks = NormalizeClickEvents(events.Clicks, root),
            Cursor = NormalizeCursorSamples(events.Cursor, root),
            CursorShapes = events.CursorShapes is { } shapes
                ? NonNullItems(shapes).Select(static shape => shape with { Id = shape.Id ?? string.Empty, Image = shape.Image ?? string.Empty }).ToArray()
                : null,
            CameraCorners = NormalizeCameraCornerEvents(events.CameraCorners, root),
            Markers = HasNonNull(root, "markers") ? events.Markers.Where(marker => marker.ValueKind != JsonValueKind.Null).ToArray() : [],
        };
    }

    private static StudioClickEvent[] NormalizeClickEvents(StudioClickEvent[]? clicks, JsonElement root)
    {
        if (clicks is null || clicks.Length == 0 || !root.TryGetProperty("clicks", out var clicksElement) || clicksElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var elements = NonNullArrayElements(clicksElement);
        var values = NonNullItems(clicks);
        var result = new StudioClickEvent[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var click = values[i];
            var element = i < elements.Length ? elements[i] : default;
            result[i] = click with
            {
                T = HasNonNull(element, "t") ? click.T : 0,
                X = HasNonNull(element, "x") ? click.X : 0,
                Y = HasNonNull(element, "y") ? click.Y : 0,
                Button = HasNonNull(element, "button") ? click.Button : StudioMouseButton.Left,
            };
        }

        return result;
    }

    private static StudioCursorSample[] NormalizeCursorSamples(StudioCursorSample[]? cursor, JsonElement root)
    {
        if (cursor is null || cursor.Length == 0 || !root.TryGetProperty("cursor", out var cursorElement) || cursorElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var elements = NonNullArrayElements(cursorElement);
        var values = NonNullItems(cursor);
        var result = new StudioCursorSample[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var sample = values[i];
            var element = i < elements.Length ? elements[i] : default;
            result[i] = sample with
            {
                T = HasNonNull(element, "t") ? sample.T : 0,
                X = HasNonNull(element, "x") ? sample.X : 0,
                Y = HasNonNull(element, "y") ? sample.Y : 0,
            };
        }

        return result;
    }

    private static StudioCameraCornerEvent[] NormalizeCameraCornerEvents(StudioCameraCornerEvent[]? cameraCorners, JsonElement root)
    {
        if (cameraCorners is null || cameraCorners.Length == 0 || !root.TryGetProperty("cameraCorners", out var cameraCornersElement) || cameraCornersElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var elements = NonNullArrayElements(cameraCornersElement);
        var values = NonNullItems(cameraCorners);
        var result = new StudioCameraCornerEvent[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var corner = values[i];
            var element = i < elements.Length ? elements[i] : default;
            result[i] = corner with
            {
                T = HasNonNull(element, "t") ? corner.T : 0,
                Corner = HasNonNull(element, "corner") ? corner.Corner : StudioAnchor.BottomRight,
            };
        }

        return result;
    }

    private static T[] NonNullItems<T>(T[]? items)
        where T : class =>
        items?.Where(static item => item is not null).ToArray() ?? [];

    private static JsonElement[] NonNullArrayElements(JsonElement array) =>
        array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(static element => element.ValueKind != JsonValueKind.Null).ToArray()
            : [];

    private static void ValidateSourceFileName(string fileName, string path, bool allowExternal)
    {
        if (allowExternal)
        {
            return;
        }

        if (!IsPlainFileName(fileName))
        {
            throw new StudioProjectInvalidException($"Property {path} must be a file name.") { FileNameProperty = path };
        }
    }

    private static string? PlainFileNameOrNull(string? fileName) =>
        fileName is not null && IsPlainFileName(fileName) ? fileName : null;

    internal static bool IsPlainFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName)
        && fileName is not ("." or "..")
        && !Path.IsPathRooted(fileName)
        && fileName.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) < 0;

    private static bool Has(JsonElement element, params ReadOnlySpan<string> path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var segment in path)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!element.TryGetProperty(segment, out element))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasNonNull(JsonElement element, params ReadOnlySpan<string> path)
    {
        if (!Has(element, path))
        {
            return false;
        }

        foreach (var segment in path)
        {
            element = element.GetProperty(segment);
        }

        return element.ValueKind != JsonValueKind.Null;
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    Converters =
    [
        typeof(StudioTimestampJsonConverter),
        typeof(StudioMarkDefaultsJsonConverter),
        typeof(StudioNullAsDefaultInt32JsonConverter),
        typeof(StudioNullAsDefaultDoubleJsonConverter),
        typeof(StudioNullAsDefaultBoolJsonConverter),
    ])]
[JsonSerializable(typeof(StudioProject))]
[JsonSerializable(typeof(StudioEvents))]
internal sealed partial class StudioJsonContext : JsonSerializerContext;

internal sealed class StudioMarkDefaultsJsonConverter : JsonConverter<StudioMarkDefaults?>
{
    public override StudioMarkDefaults? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return null;
        }

        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var result = new StudioMarkDefaults();
        foreach (var property in root.EnumerateObject())
        {
            switch (property.Name)
            {
                case "arrow":
                    result = result with { Arrow = ReadPart<StudioArrowMarkDefaults>(property.Value, options) };
                    break;
                case "line":
                    result = result with { Line = ReadPart<StudioLineMarkDefaults>(property.Value, options) };
                    break;
                case "shape":
                    result = result with { Shape = ReadPart<StudioShapeMarkDefaults>(property.Value, options) };
                    break;
                case "callout":
                    result = result with { Callout = ReadPart<StudioCalloutMarkDefaults>(property.Value, options) };
                    break;
                case "text":
                    result = result with { Text = ReadPart<StudioTextMarkDefaults>(property.Value, options) };
                    break;
                case "pointer":
                    result = result with { Pointer = ReadPart<StudioPointerMarkDefaults>(property.Value, options) };
                    break;
                case "fadeIn":
                    result = result with { FadeIn = ReadFade(property.Value) };
                    break;
                case "fadeOut":
                    result = result with { FadeOut = ReadFade(property.Value) };
                    break;
                default:
                    result.ExtensionData[property.Name] = property.Value.Clone();
                    break;
            }
        }

        return StudioMarkDefaults.Normalize(result);
    }

    public override void Write(Utf8JsonWriter writer, StudioMarkDefaults? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        WritePart(writer, "arrow", value.Arrow, options);
        WritePart(writer, "line", value.Line, options);
        WritePart(writer, "shape", value.Shape, options);
        WritePart(writer, "callout", value.Callout, options);
        WritePart(writer, "text", value.Text, options);
        WritePart(writer, "pointer", value.Pointer, options);
        if (StudioMarkDefaults.NormalizeFade(value.FadeIn) is { } fadeIn) writer.WriteNumber("fadeIn", fadeIn);
        if (StudioMarkDefaults.NormalizeFade(value.FadeOut) is { } fadeOut) writer.WriteNumber("fadeOut", fadeOut);
        foreach (var (name, extension) in value.ExtensionData)
        {
            writer.WritePropertyName(name);
            extension.WriteTo(writer);
        }
        writer.WriteEndObject();
    }

    // A fade of the wrong type reads as unset, as every other known property of the wrong type does.
    private static double? ReadFade(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var seconds) ? StudioMarkDefaults.NormalizeFade(seconds) : null;

    private static T? ReadPart<T>(JsonElement value, JsonSerializerOptions options)
        where T : class =>
        value.ValueKind == JsonValueKind.Object ? value.Deserialize<T>(options) : null;

    private static void WritePart<T>(Utf8JsonWriter writer, string name, T? value, JsonSerializerOptions options)
        where T : class
    {
        if (value is null)
        {
            return;
        }

        writer.WritePropertyName(name);
        JsonSerializer.Serialize(writer, value, options);
    }
}

internal sealed class StudioNullAsDefaultInt32JsonConverter : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Null ? 0 : reader.GetInt32();

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}

internal sealed class StudioNullAsDefaultDoubleJsonConverter : JsonConverter<double>
{
    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Null ? 0 : reader.GetDouble();

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}

internal sealed class StudioNullAsDefaultBoolJsonConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Null ? false : reader.GetBoolean();

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
        writer.WriteBooleanValue(value);
}

/// <summary>A JSON boolean as it is; anything else, a string or a number included, reads as null.</summary>
internal sealed class StudioLenientNullableBoolJsonConverter : JsonConverter<bool?>
{
    public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        bool? value = reader.TokenType switch
        {
            JsonTokenType.True => true,
            JsonTokenType.False => false,
            _ => null,
        };
        reader.Skip();
        return value;
    }

    public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)
    {
        if (value is { } flag)
        {
            writer.WriteBooleanValue(flag);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

/// <summary>A JSON string as it is; anything else reads as null.</summary>
internal sealed class StudioLenientStringJsonConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        reader.Skip();
        return value;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }
}

/// <summary>A flag that is on only for JSON <c>true</c>. Anything else, a string or a number included, reads as false.</summary>
internal sealed class StudioTrueOnlyBoolJsonConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var isTrue = reader.TokenType == JsonTokenType.True;
        reader.Skip();
        return isTrue;
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
        writer.WriteBooleanValue(value);
}

/// <summary>An annotation's fadeIn or fadeOut: a positive finite number, or else 0, which is no fade.</summary>
internal sealed class StudioFadeSecondsJsonConverter : JsonConverter<double>
{
    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var seconds = reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var value) ? value : 0;
        reader.Skip();
        return double.IsFinite(seconds) && seconds > 0 ? seconds : 0;
    }

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(double.IsFinite(value) && value > 0 ? value : 0);
}

internal sealed class StudioTimestampJsonConverter : JsonConverter<DateTimeOffset>
{
    private const string WholeSecondsUtcFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return DateTimeOffset.UnixEpoch;
        }

        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Timestamp must be an ISO 8601 string.");
        }

        var value = reader.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            return DateTimeOffset.UnixEpoch;
        }

        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var timestamp))
        {
            throw new JsonException($"Timestamp '{value}' is invalid.");
        }

        return timestamp.ToUniversalTime();
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToUniversalTime().ToString(WholeSecondsUtcFormat, CultureInfo.InvariantCulture));
    }
}

internal abstract class StudioEnumJsonConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    protected abstract TEnum DefaultValue { get; }
    protected abstract TEnum? ReadValue(string value);
    protected abstract string Write(TEnum value);

    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                reader.Skip();
            }

            return DefaultValue;
        }

        var value = reader.GetString();
        return value is not null ? ReadValue(value) ?? DefaultValue : DefaultValue;
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Write(value));
}

internal sealed class StudioCanvasAspectJsonConverter : StudioEnumJsonConverter<StudioCanvasAspect>
{
    protected override StudioCanvasAspect DefaultValue => StudioCanvasAspect.Auto;
    protected override StudioCanvasAspect? ReadValue(string value) => value switch
    {
        "auto" => StudioCanvasAspect.Auto,
        "square" => StudioCanvasAspect.Square,
        "landscape4x3" => StudioCanvasAspect.Landscape4X3,
        "landscape16x9" => StudioCanvasAspect.Landscape16X9,
        "portrait3x4" => StudioCanvasAspect.Portrait3X4,
        "portrait9x16" => StudioCanvasAspect.Portrait9X16,
        _ => null,
    };
    protected override string Write(StudioCanvasAspect value) => value switch
    {
        StudioCanvasAspect.Square => "square",
        StudioCanvasAspect.Landscape4X3 => "landscape4x3",
        StudioCanvasAspect.Landscape16X9 => "landscape16x9",
        StudioCanvasAspect.Portrait3X4 => "portrait3x4",
        StudioCanvasAspect.Portrait9X16 => "portrait9x16",
        _ => "auto",
    };
}

internal sealed class StudioBackgroundStyleJsonConverter : StudioEnumJsonConverter<StudioBackgroundStyle>
{
    protected override StudioBackgroundStyle DefaultValue => StudioBackgroundStyle.Gradient;
    protected override StudioBackgroundStyle? ReadValue(string value) => value switch
    {
        "none" => StudioBackgroundStyle.None,
        "solid" => StudioBackgroundStyle.Solid,
        "gradient" => StudioBackgroundStyle.Gradient,
        "image" => StudioBackgroundStyle.Image,
        _ => null,
    };
    protected override string Write(StudioBackgroundStyle value) => value switch
    {
        StudioBackgroundStyle.None => "none",
        StudioBackgroundStyle.Solid => "solid",
        StudioBackgroundStyle.Image => "image",
        _ => "gradient",
    };
}

internal sealed class StudioCameraShapeJsonConverter : StudioEnumJsonConverter<StudioCameraShape>
{
    protected override StudioCameraShape DefaultValue => StudioCameraShape.Circle;
    protected override StudioCameraShape? ReadValue(string value) => value switch
    {
        "circle" => StudioCameraShape.Circle,
        "roundedRectangle" => StudioCameraShape.RoundedRectangle,
        "squircle" => StudioCameraShape.Squircle,
        "rectangle" => StudioCameraShape.Rectangle,
        _ => null,
    };
    protected override string Write(StudioCameraShape value) => value switch
    {
        StudioCameraShape.RoundedRectangle => "roundedRectangle",
        StudioCameraShape.Squircle => "squircle",
        StudioCameraShape.Rectangle => "rectangle",
        _ => "circle",
    };
}

internal sealed class StudioCameraCutoutJsonConverter : StudioEnumJsonConverter<StudioCameraCutout>
{
    protected override StudioCameraCutout DefaultValue => StudioCameraCutout.None;
    protected override StudioCameraCutout? ReadValue(string value) => value switch
    {
        "none" => StudioCameraCutout.None,
        "blur" => StudioCameraCutout.Blur,
        "remove" => StudioCameraCutout.Remove,
        _ => null,
    };
    protected override string Write(StudioCameraCutout value) => value switch
    {
        StudioCameraCutout.Blur => "blur",
        StudioCameraCutout.Remove => "remove",
        _ => "none",
    };
}

internal sealed class StudioLayoutJsonConverter : StudioEnumJsonConverter<StudioLayout>
{
    protected override StudioLayout DefaultValue => StudioLayout.Bubble;
    protected override StudioLayout? ReadValue(string value) => value switch
    {
        "screen" => StudioLayout.Screen,
        "bubble" => StudioLayout.Bubble,
        "sideBySide" => StudioLayout.SideBySide,
        "camera" => StudioLayout.Camera,
        _ => null,
    };
    protected override string Write(StudioLayout value) => value switch
    {
        StudioLayout.Screen => "screen",
        StudioLayout.SideBySide => "sideBySide",
        StudioLayout.Camera => "camera",
        _ => "bubble",
    };
}

internal sealed class StudioAnchorJsonConverter : StudioEnumJsonConverter<StudioAnchor>
{
    protected override StudioAnchor DefaultValue => StudioAnchor.BottomRight;
    protected override StudioAnchor? ReadValue(string value) => value switch
    {
        "topLeft" => StudioAnchor.TopLeft,
        "topRight" => StudioAnchor.TopRight,
        "bottomLeft" => StudioAnchor.BottomLeft,
        "bottomRight" => StudioAnchor.BottomRight,
        _ => null,
    };
    protected override string Write(StudioAnchor value) => value switch
    {
        StudioAnchor.TopLeft => "topLeft",
        StudioAnchor.TopRight => "topRight",
        StudioAnchor.BottomLeft => "bottomLeft",
        _ => "bottomRight",
    };
}

internal sealed class StudioCameraSideJsonConverter : StudioEnumJsonConverter<StudioCameraSide>
{
    protected override StudioCameraSide DefaultValue => StudioCameraSide.Trailing;
    protected override StudioCameraSide? ReadValue(string value) => value switch
    {
        "leading" => StudioCameraSide.Leading,
        "trailing" => StudioCameraSide.Trailing,
        _ => null,
    };
    protected override string Write(StudioCameraSide value) => value == StudioCameraSide.Leading ? "leading" : "trailing";
}

internal sealed class StudioTransitionKindJsonConverter : StudioEnumJsonConverter<StudioTransitionKind>
{
    protected override StudioTransitionKind DefaultValue => StudioTransitionKind.Cut;
    protected override StudioTransitionKind? ReadValue(string value) => value switch
    {
        "cut" => StudioTransitionKind.Cut,
        "morph" => StudioTransitionKind.Morph,
        _ => null,
    };
    protected override string Write(StudioTransitionKind value) => value == StudioTransitionKind.Morph ? "morph" : "cut";
}

internal sealed class StudioZoomFocusModeJsonConverter : StudioEnumJsonConverter<StudioZoomFocusMode>
{
    protected override StudioZoomFocusMode DefaultValue => StudioZoomFocusMode.Point;
    protected override StudioZoomFocusMode? ReadValue(string value) => value switch
    {
        "point" => StudioZoomFocusMode.Point,
        "cursor" => StudioZoomFocusMode.Cursor,
        _ => null,
    };
    protected override string Write(StudioZoomFocusMode value) => value == StudioZoomFocusMode.Cursor ? "cursor" : "point";
}

internal sealed class StudioZoomOriginJsonConverter : StudioEnumJsonConverter<StudioZoomOrigin>
{
    protected override StudioZoomOrigin DefaultValue => StudioZoomOrigin.Manual;
    protected override StudioZoomOrigin? ReadValue(string value) => value switch
    {
        "manual" => StudioZoomOrigin.Manual,
        "auto" => StudioZoomOrigin.Auto,
        _ => null,
    };
    protected override string Write(StudioZoomOrigin value) => value == StudioZoomOrigin.Auto ? "auto" : "manual";
}

internal sealed class StudioMouseButtonJsonConverter : StudioEnumJsonConverter<StudioMouseButton>
{
    protected override StudioMouseButton DefaultValue => StudioMouseButton.Left;
    protected override StudioMouseButton? ReadValue(string value) => value switch
    {
        "left" => StudioMouseButton.Left,
        "right" => StudioMouseButton.Right,
        "middle" => StudioMouseButton.Middle,
        "other" => StudioMouseButton.Other,
        _ => null,
    };
    protected override string Write(StudioMouseButton value) => value switch
    {
        StudioMouseButton.Right => "right",
        StudioMouseButton.Middle => "middle",
        StudioMouseButton.Other => "other",
        _ => "left",
    };
}

internal sealed class StudioCaptionSizeJsonConverter : StudioEnumJsonConverter<StudioCaptionSize>
{
    protected override StudioCaptionSize DefaultValue => StudioCaptionSize.Medium;
    protected override StudioCaptionSize? ReadValue(string value) => value switch
    {
        "small" => StudioCaptionSize.Small,
        "medium" => StudioCaptionSize.Medium,
        "large" => StudioCaptionSize.Large,
        _ => null,
    };
    protected override string Write(StudioCaptionSize value) => value switch
    {
        StudioCaptionSize.Small => "small",
        StudioCaptionSize.Large => "large",
        _ => "medium",
    };
}

internal sealed class StudioCaptionPositionJsonConverter : StudioEnumJsonConverter<StudioCaptionPosition>
{
    protected override StudioCaptionPosition DefaultValue => StudioCaptionPosition.Bottom;
    protected override StudioCaptionPosition? ReadValue(string value) => value switch
    {
        "bottom" => StudioCaptionPosition.Bottom,
        "top" => StudioCaptionPosition.Top,
        _ => null,
    };
    protected override string Write(StudioCaptionPosition value) => value == StudioCaptionPosition.Top ? "top" : "bottom";
}

internal sealed class StudioCaptionAppearanceJsonConverter : StudioEnumJsonConverter<StudioCaptionAppearance>
{
    protected override StudioCaptionAppearance DefaultValue => StudioCaptionAppearance.ClassicOutline;
    protected override StudioCaptionAppearance? ReadValue(string value) => value switch
    {
        "classicOutline" => StudioCaptionAppearance.ClassicOutline,
        "contrastPanel" => StudioCaptionAppearance.ContrastPanel,
        "boldImpact" => StudioCaptionAppearance.BoldImpact,
        "cleanShadow" => StudioCaptionAppearance.CleanShadow,
        _ => null,
    };
    protected override string Write(StudioCaptionAppearance value) => value switch
    {
        StudioCaptionAppearance.ContrastPanel => "contrastPanel",
        StudioCaptionAppearance.BoldImpact => "boldImpact",
        StudioCaptionAppearance.CleanShadow => "cleanShadow",
        _ => "classicOutline",
    };
}

internal sealed class StudioCaptureKindJsonConverter : StudioEnumJsonConverter<StudioCaptureKind>
{
    protected override StudioCaptureKind DefaultValue => StudioCaptureKind.Display;
    protected override StudioCaptureKind? ReadValue(string value) => value switch
    {
        "display" => StudioCaptureKind.Display,
        "region" => StudioCaptureKind.Region,
        "window" => StudioCaptureKind.Window,
        _ => null,
    };
    protected override string Write(StudioCaptureKind value) => value switch
    {
        StudioCaptureKind.Region => "region",
        StudioCaptureKind.Window => "window",
        _ => "display",
    };
}

internal sealed class StudioMediaSourceKindJsonConverter : StudioEnumJsonConverter<StudioMediaSourceKind>
{
    protected override StudioMediaSourceKind DefaultValue => StudioMediaSourceKind.FlatVideo;
    protected override StudioMediaSourceKind? ReadValue(string value) => value switch
    {
        "nativeRecording" => StudioMediaSourceKind.NativeRecording,
        "flatVideo" => StudioMediaSourceKind.FlatVideo,
        _ => null,
    };
    protected override string Write(StudioMediaSourceKind value) =>
        value == StudioMediaSourceKind.NativeRecording ? "nativeRecording" : "flatVideo";
}

/// <summary>
/// An overlay source's kind. A missing or null kind is an image; any kind this version does not
/// know refuses the project, since its file could not be drawn as either (section 6.10).
/// </summary>
internal sealed class StudioOverlaySourceKindJsonConverter : JsonConverter<StudioOverlaySourceKind>
{
    public override bool HandleNull => true;

    public override StudioOverlaySourceKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Null => StudioOverlaySourceKind.Image,
            JsonTokenType.String => reader.GetString() switch
            {
                "image" => StudioOverlaySourceKind.Image,
                "video" => StudioOverlaySourceKind.Video,
                _ => throw new JsonException("An overlay source has a kind this version does not know."),
            },
            _ => throw new JsonException("An overlay source kind must be a string."),
        };

    public override void Write(Utf8JsonWriter writer, StudioOverlaySourceKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            StudioOverlaySourceKind.Image => "image",
            StudioOverlaySourceKind.Video => "video",
            _ => throw new JsonException("An overlay source has a kind this version does not know."),
        });
}

internal sealed class StudioClipTransitionJsonConverter : StudioEnumJsonConverter<StudioClipTransition>
{
    protected override StudioClipTransition DefaultValue => StudioClipTransition.Cut;
    protected override StudioClipTransition? ReadValue(string value) => value switch
    {
        "cut" => StudioClipTransition.Cut,
        "fadeThroughBlack" => StudioClipTransition.FadeThroughBlack,
        "fadeThroughWhite" => StudioClipTransition.FadeThroughWhite,
        "crossDissolve" => StudioClipTransition.CrossDissolve,
        _ => null,
    };
    protected override string Write(StudioClipTransition value) => value switch
    {
        StudioClipTransition.FadeThroughBlack => "fadeThroughBlack",
        StudioClipTransition.FadeThroughWhite => "fadeThroughWhite",
        StudioClipTransition.CrossDissolve => "crossDissolve",
        _ => "cut",
    };
}

internal sealed class StudioAnnotationAttachJsonConverter : StudioEnumJsonConverter<StudioAnnotationAttach>
{
    protected override StudioAnnotationAttach DefaultValue => StudioAnnotationAttach.Screen;
    protected override StudioAnnotationAttach? ReadValue(string value) => value switch
    {
        "screen" => StudioAnnotationAttach.Screen,
        "frame" => StudioAnnotationAttach.Frame,
        _ => null,
    };
    protected override string Write(StudioAnnotationAttach value) => value == StudioAnnotationAttach.Frame ? "frame" : "screen";
}

internal sealed class StudioAnnotationStyleJsonConverter : StudioEnumJsonConverter<StudioAnnotationStyle>
{
    protected override StudioAnnotationStyle DefaultValue => StudioAnnotationStyle.Red;
    protected override StudioAnnotationStyle? ReadValue(string value) => value switch
    {
        "red" => StudioAnnotationStyle.Red,
        "blue" => StudioAnnotationStyle.Blue,
        "yellow" => StudioAnnotationStyle.Yellow,
        "white" => StudioAnnotationStyle.White,
        "dark" => StudioAnnotationStyle.Dark,
        "lagoon" => StudioAnnotationStyle.Lagoon,
        "berry" => StudioAnnotationStyle.Berry,
        "sunrise" => StudioAnnotationStyle.Sunrise,
        "sticker" => StudioAnnotationStyle.Sticker,
        "neon" => StudioAnnotationStyle.Neon,
        _ => null,
    };
    protected override string Write(StudioAnnotationStyle value) => value switch
    {
        StudioAnnotationStyle.Blue => "blue",
        StudioAnnotationStyle.Yellow => "yellow",
        StudioAnnotationStyle.White => "white",
        StudioAnnotationStyle.Dark => "dark",
        StudioAnnotationStyle.Lagoon => "lagoon",
        StudioAnnotationStyle.Berry => "berry",
        StudioAnnotationStyle.Sunrise => "sunrise",
        StudioAnnotationStyle.Sticker => "sticker",
        StudioAnnotationStyle.Neon => "neon",
        _ => "red",
    };
}

internal sealed class StudioAnnotationSizeJsonConverter : StudioEnumJsonConverter<StudioAnnotationSize>
{
    protected override StudioAnnotationSize DefaultValue => StudioAnnotationSize.Medium;
    protected override StudioAnnotationSize? ReadValue(string value) => value switch
    {
        "small" => StudioAnnotationSize.Small,
        "medium" => StudioAnnotationSize.Medium,
        "large" => StudioAnnotationSize.Large,
        _ => null,
    };
    protected override string Write(StudioAnnotationSize value) => value switch
    {
        StudioAnnotationSize.Small => "small",
        StudioAnnotationSize.Large => "large",
        _ => "medium",
    };
}

internal sealed class StudioPointerStyleJsonConverter : StudioEnumJsonConverter<StudioPointerStyle>
{
    protected override StudioPointerStyle DefaultValue => StudioPointerStyle.Arrow;
    protected override StudioPointerStyle? ReadValue(string value) => value switch
    {
        "arrow" => StudioPointerStyle.Arrow,
        "hand" => StudioPointerStyle.Hand,
        "text" => StudioPointerStyle.Text,
        _ => null,
    };
    protected override string Write(StudioPointerStyle value) => value switch
    {
        StudioPointerStyle.Hand => "hand",
        StudioPointerStyle.Text => "text",
        _ => "arrow",
    };
}

internal sealed class StudioCalloutShapeJsonConverter : StudioEnumJsonConverter<StudioCalloutShape>
{
    protected override StudioCalloutShape DefaultValue => StudioCalloutShape.Rectangle;
    protected override StudioCalloutShape? ReadValue(string value) => value switch
    {
        "rectangle" => StudioCalloutShape.Rectangle,
        "oval" => StudioCalloutShape.Oval,
        "thought" => StudioCalloutShape.Thought,
        _ => null,
    };
    protected override string Write(StudioCalloutShape value) => value switch
    {
        StudioCalloutShape.Oval => "oval",
        StudioCalloutShape.Thought => "thought",
        _ => "rectangle",
    };
}

internal sealed class StudioSpotlightShapeJsonConverter : StudioEnumJsonConverter<StudioSpotlightShape>
{
    protected override StudioSpotlightShape DefaultValue => StudioSpotlightShape.Rectangle;
    protected override StudioSpotlightShape? ReadValue(string value) => value switch
    {
        "rectangle" => StudioSpotlightShape.Rectangle,
        "ellipse" => StudioSpotlightShape.Ellipse,
        _ => null,
    };
    protected override string Write(StudioSpotlightShape value) => value switch
    {
        StudioSpotlightShape.Ellipse => "ellipse",
        _ => "rectangle",
    };
}

internal sealed class StudioClickStyleJsonConverter : StudioEnumJsonConverter<StudioClickStyle>
{
    protected override StudioClickStyle DefaultValue => StudioClickStyle.Ring;
    protected override StudioClickStyle? ReadValue(string value) => value switch
    {
        "ring" => StudioClickStyle.Ring,
        "ripple" => StudioClickStyle.Ripple,
        "pulse" => StudioClickStyle.Pulse,
        "target" => StudioClickStyle.Target,
        "burst" => StudioClickStyle.Burst,
        "confetti" => StudioClickStyle.Confetti,
        _ => null,
    };
    protected override string Write(StudioClickStyle value) => value switch
    {
        StudioClickStyle.Ripple => "ripple",
        StudioClickStyle.Pulse => "pulse",
        StudioClickStyle.Target => "target",
        StudioClickStyle.Burst => "burst",
        StudioClickStyle.Confetti => "confetti",
        _ => "ring",
    };
}

internal sealed class StudioClickBounceStyleJsonConverter : StudioEnumJsonConverter<StudioClickBounceStyle>
{
    protected override StudioClickBounceStyle DefaultValue => StudioClickBounceStyle.Pop;
    protected override StudioClickBounceStyle? ReadValue(string value) => value switch
    {
        "pop" => StudioClickBounceStyle.Pop,
        "press" => StudioClickBounceStyle.Press,
        "spring" => StudioClickBounceStyle.Spring,
        _ => null,
    };
    protected override string Write(StudioClickBounceStyle value) => value switch
    {
        StudioClickBounceStyle.Press => "press",
        StudioClickBounceStyle.Spring => "spring",
        _ => "pop",
    };
}

/// <summary>A JSON number as it is; anything else, a string included, reads as null.</summary>
internal sealed class StudioLenientNullableDoubleJsonConverter : JsonConverter<double?>
{
    public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        double? value = reader.TokenType == JsonTokenType.Number ? reader.GetDouble() : null;
        reader.Skip();
        return value;
    }

    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (value is { } number)
        {
            writer.WriteNumberValue(number);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

internal sealed class StudioRedactStyleJsonConverter : StudioEnumJsonConverter<StudioRedactStyle>
{
    protected override StudioRedactStyle DefaultValue => StudioRedactStyle.Blur;
    protected override StudioRedactStyle? ReadValue(string value) => value switch
    {
        "blur" => StudioRedactStyle.Blur,
        "pixelate" => StudioRedactStyle.Pixelate,
        "solid" => StudioRedactStyle.Solid,
        _ => null,
    };
    protected override string Write(StudioRedactStyle value) => value switch
    {
        StudioRedactStyle.Pixelate => "pixelate",
        StudioRedactStyle.Solid => "solid",
        _ => "blur",
    };
}

internal sealed class StudioRedactLevelJsonConverter : StudioEnumJsonConverter<StudioRedactLevel>
{
    protected override StudioRedactLevel DefaultValue => StudioRedactLevel.Medium;
    protected override StudioRedactLevel? ReadValue(string value) => value switch
    {
        "light" => StudioRedactLevel.Light,
        "medium" => StudioRedactLevel.Medium,
        "heavy" => StudioRedactLevel.Heavy,
        _ => null,
    };
    protected override string Write(StudioRedactLevel value) => value switch
    {
        StudioRedactLevel.Light => "light",
        StudioRedactLevel.Heavy => "heavy",
        _ => "medium",
    };
}
