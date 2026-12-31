using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Automation;

public static class AutomationStudioTimeline
{
    public const string VoiceCleanupFeature = "studio.voiceCleanup.v1";

    public static string Revision(StudioProject project) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(StudioProjectJson.WriteProject(project))));

    public static JsonObject Describe(StudioProject project, StudioProjectPaths paths)
    {
        var lane = StudioTimelineEditing.ToTimelineProject(project);
        var sources = lane.MediaSources ?? [];
        var timeline = lane.Timeline ?? new StudioTimeline();
        // A plan with nothing recorded yet has an empty timeline, which no map describes.
        var map = timeline.Clips.Length == 0 ? null : new StudioTimelineMap(timeline, sources);
        var clips = new JsonArray();
        foreach (var (clip, range) in timeline.Clips.Zip(map?.Clips ?? []))
        {
            var item = new JsonObject
            {
                ["clipId"] = clip.Id, ["sourceId"] = clip.SourceId, ["name"] = clip.Name,
                ["sourceStart"] = clip.SourceStart, ["sourceEnd"] = clip.SourceEnd,
                ["projectStart"] = range.ProjectStart, ["projectEnd"] = range.ProjectEnd,
                ["transitionIn"] = TransitionName(clip.TransitionIn),
            };
            if (clip.SegmentId is { } segmentId)
            {
                item["segmentId"] = segmentId;
            }
            if (clip.TakeId is { } takeId)
            {
                item["takeId"] = takeId;
            }
            if (range.Entry is { } join)
            {
                item["transitionStart"] = join.Start;
                item["transitionEnd"] = join.End;
            }
            var audio = clip.Audio ?? project.Audio;
            var sound = new JsonObject
            {
                ["muted"] = audio.Muted, ["volume"] = StudioSound.Volume(audio),
                ["silences"] = new JsonArray((audio.Silences ?? []).Select(s => new JsonObject { ["start"] = s.Start, ["end"] = s.End }).ToArray()),
            };
            if (audio.Cleanup?.Microphone is { } microphone) sound["voiceCleanup"] = CleanupJson(microphone);
            if (audio.Cleanup?.System is { } computer) sound["systemCleanup"] = CleanupJson(computer);
            item["audio"] = sound;
            clips.Add(item);
        }

        var media = new JsonArray();
        foreach (var source in sources)
        {
            var screen = source.Sources.Screen;
            var native = source.Kind == StudioMediaSourceKind.NativeRecording;
            var item = new JsonObject
            {
                ["sourceId"] = source.Id, ["kind"] = native ? "nativeRecording" : "flatVideo",
                ["width"] = screen.Width, ["height"] = screen.Height, ["duration"] = screen.Duration,
                ["hasCamera"] = native && source.Sources.Camera is not null,
                ["hasEvents"] = native && (project.SchemaVersion == 1
                    ? File.Exists(paths.EventsPath) : source.Sources.Events is not null),
            };
            if (screen.ExtensionData.TryGetValue("audioTracks", out var tracks) && tracks.ValueKind == JsonValueKind.Array)
            {
                item["audioTracks"] = JsonNode.Parse(tracks.GetRawText());
            }
            if (StudioTakeLinkage.TakeProjectId(source) is { } take)
            {
                item["takeProjectId"] = take;
            }
            media.Add(item);
        }
        // Music is added and edited only in Studio (section 18.2).
        var audioClips = new JsonArray((timeline.AudioClips ?? []).Where(clip => clip.Music is null).Select(clip =>
        {
            var sound = new JsonObject
            {
                ["clipId"] = clip.Id, ["sourceId"] = clip.SourceId, ["name"] = clip.Name,
                ["projectStart"] = clip.ProjectStart, ["projectEnd"] = clip.ProjectEnd,
                ["sourceStart"] = clip.SourceStart, ["sourceEnd"] = clip.SourceEnd,
                ["muted"] = clip.Muted, ["volume"] = clip.Volume,
            };
            if (clip.Cleanup is { } cleanup) sound["voiceCleanup"] = CleanupJson(cleanup);
            return sound;
        }).ToArray());
        var audioSources = new JsonArray((timeline.AudioSources ?? []).Select(source => new JsonObject
        {
            ["sourceId"] = source.Id, ["duration"] = source.Duration,
        }).ToArray());
        return new JsonObject
        {
            ["projectId"] = project.Id, ["modifiedAt"] = ModifiedAt(project), ["revision"] = Revision(project),
            ["clips"] = clips, ["sources"] = media, ["duration"] = map?.Duration ?? 0,
            ["audioClips"] = audioClips, ["audioSources"] = audioSources,
        };
    }

    public static void ValidatePointerEffects(JsonObject patch)
    {
        if (patch["overlays"] is not JsonObject overlays) return;

        void Validate(string name, string[] switches, params (string Key, double Min, double Max)[] ranges)
        {
            if (!overlays.ContainsKey(name)) return;
            if (overlays[name] is not JsonObject settings) throw Invalid($"overlays.{name} must be an object.");
            foreach (var key in switches)
                if (settings.ContainsKey(key) && settings[key]?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                    throw Invalid($"overlays.{name}.{key} must be true or false.");
            foreach (var (key, min, max) in ranges)
            {
                if (!settings.ContainsKey(key)) continue;
                var value = Number(settings, key);
                if (value < min || value > max) throw Invalid($"overlays.{name}.{key} must be between {min} and {max}.");
            }
        }

        Validate("cursor", ["enabled", "clickBounce", "hideWhenIdle"],
            ("size", StudioPointer.SmallestSize, StudioPointer.LargestSize), ("smoothing", 0, 1),
            ("idleDelay", StudioPointer.LeastIdleDelay, StudioPointer.MostIdleDelay),
            ("clickBounceAmount", StudioCursorOverlay.MinimumClickBounceAmount, StudioCursorOverlay.MaximumClickBounceAmount));
        Validate("clicks", ["enabled"], ("size", StudioStyleDraft.ClickSizeMinimum, StudioStyleDraft.ClickSizeMaximum),
            ("strokeWidth", StudioStyleDraft.ClickStrokeMinimum, StudioStyleDraft.ClickStrokeMaximum),
            ("opacity", StudioStyleDraft.ClickOpacityMinimum, 1),
            ("duration", StudioStyleDraft.ClickDurationMinimum, StudioStyleDraft.ClickDurationMaximum));
        ValidateChoice(overlays, "cursor", "clickBounceStyle", ["pop", "press", "spring"]);
        ValidateChoice(overlays, "clicks", "style", ["ring", "ripple", "pulse", "target", "burst", "confetti"]);
        if (overlays["clicks"] is JsonObject clicks && clicks.ContainsKey("color")
            && !(clicks["color"] is JsonValue color && color.TryGetValue(out string? text)
                && text is { Length: 7 } && StudioMarkDefaults.NormalizeColor(text) is not null))
            throw Invalid("overlays.clicks.color must be a #RRGGBB color.");
    }

    private static void ValidateChoice(JsonObject overlays, string name, string key, string[] choices)
    {
        if (overlays[name] is not JsonObject settings || !settings.ContainsKey(key)) return;
        if (settings[key] is not JsonValue value || !value.TryGetValue<string>(out var text) || Array.IndexOf(choices, text) < 0)
            throw Invalid($"overlays.{name}.{key} must be {string.Join(", ", choices[..^1])} or {choices[^1]}.");
    }

    public static void ValidateAnnotationLenses(JsonObject patch)
    {
        if (patch["overlays"] is not JsonObject overlays || overlays["annotations"] is not JsonArray items) return;
        var spotlights = new List<(double Start, double End)>();
        foreach (var item in items.OfType<JsonObject>())
        {
            var kind = item["kind"] is JsonValue value && value.TryGetValue<string>(out var name) ? name : StudioAnnotationKinds.Arrow;
            Editing.AnnotationGradient.ReadInput(item, "strokeGradient", "annotation", StudioAnnotationKinds.CanUseStrokeGradient(kind), Invalid, canClear: true);
            Editing.AnnotationGradient.ReadInput(item, "fillGradient", "annotation", StudioAnnotationKinds.IsFillable(kind), Invalid, canClear: true);
            if (!StudioAnnotationKinds.IsKnown(kind)) continue;
            ValidateShapeOptions(item, kind);
            if (kind == StudioAnnotationKinds.Spotlight)
            {
                ValidateSpotlight(item);
            }
            else if (item.ContainsKey("spotlightShape") || item.ContainsKey("spotlightColor")
                || item.ContainsKey("spotlightOpacity") || item.ContainsKey("spotlightIncludeBackground"))
            {
                throw Invalid("Spotlight fields are only used by spotlight.");
            }
            if (kind == StudioAnnotationKinds.Spotlight)
            {
                var defaults = new StudioAnnotation();
                var start = item.ContainsKey("start") ? Number(item, "start") : defaults.Start;
                var end = item.ContainsKey("end") ? Number(item, "end") : defaults.End;
                if (spotlights.Any(other => start < other.End && other.Start < end))
                    throw Invalid("Spotlights can't overlap in time. Move or shorten the other spotlight first.");
                spotlights.Add((start, end));
            }
            if (!item.ContainsKey("zoom") && !item.ContainsKey("diameter") && !item.ContainsKey("glassOptics")) continue;
            if (kind != StudioAnnotationKinds.Magnify) throw Invalid("zoom, diameter and glassOptics are only used by magnify.");
            if (item.ContainsKey("zoom") && Number(item, "zoom") is < Editing.MagnifyLens.MinimumZoom or > Editing.MagnifyLens.MaximumZoom)
                throw Invalid("Lens zoom must be between 1 and 5.");
            if (item.ContainsKey("diameter") && Number(item, "diameter") is < StudioAnnotation.MinimumLensDiameter or > 1)
                throw Invalid("Lens diameter must be between 0.05 and 1.");
            if (item.ContainsKey("glassOptics") && item["glassOptics"]?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                throw Invalid("glassOptics must be true or false.");
        }
    }

    // Checked on every kind, so that a bad value is never kept, but only a spotlight uses them.
    private static void ValidateSpotlight(JsonObject item)
    {
        if (item.ContainsKey("spotlightShape")
            && (item["spotlightShape"] is not JsonValue shape || !shape.TryGetValue<string>(out var shapeName) || shapeName is not ("rectangle" or "ellipse")))
            throw Invalid("spotlightShape must be rectangle or ellipse.");
        if (item.ContainsKey("spotlightColor")
            && (item["spotlightColor"] is not JsonValue color || !color.TryGetValue<string>(out var colorText)
                || StudioAnnotationGeometry.GetCustomColor(colorText) is null))
            throw Invalid("spotlightColor must be a #RRGGBB color.");
        if (item.ContainsKey("spotlightOpacity") && Number(item, "spotlightOpacity") is < 0 or > 1)
            throw Invalid("spotlightOpacity must be a number from 0 to 1.");
        if (item.ContainsKey("spotlightIncludeBackground") && item["spotlightIncludeBackground"]?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            throw Invalid("spotlightIncludeBackground must be true or false.");
    }

    private static void ValidateShapeOptions(JsonObject item, string kind)
    {
        if ((item.ContainsKey("starPoints") || item.ContainsKey("starInnerRatio")) && kind != StudioAnnotationKinds.Star)
            throw Invalid("starPoints and starInnerRatio are only used by star.");
        if (item.ContainsKey("polygonSides") && kind != StudioAnnotationKinds.Polygon)
            throw Invalid("polygonSides is only used by polygon.");
        if (item.ContainsKey("fillOpacity") && kind is not (StudioAnnotationKinds.Text or StudioAnnotationKinds.Pointer or StudioAnnotationKinds.Line))
            throw Invalid("fillOpacity is only used by text, pointer and line.");
        if (item.ContainsKey("arrowBend") && Number(item, "arrowBend") is < -1 or > 1)
            throw Invalid("arrowBend must be a number from -1 to 1.");
        if (item.ContainsKey("pointerStyle"))
        {
            if (kind != StudioAnnotationKinds.Pointer) throw Invalid("pointerStyle is only used by pointer.");
            if (item["pointerStyle"] is not JsonValue style || !style.TryGetValue<string>(out var styleName) || styleName is not ("arrow" or "hand" or "text"))
                throw Invalid("pointerStyle must be arrow, hand or text.");
        }
        if (item.ContainsKey("calloutShape"))
        {
            // Ignored on other kinds, so that changing a callout's kind in a patch needs no cleanup.
            if (item["calloutShape"] is not JsonValue shape || !shape.TryGetValue<string>(out var shapeName) || shapeName is not ("rectangle" or "oval" or "thought"))
                throw Invalid("calloutShape must be rectangle, oval or thought.");
        }
        foreach (var field in new[] { "starPoints", "starInnerRatio", "polygonSides", "fillOpacity" })
            if (item.ContainsKey(field)) _ = Number(item, field);
        // Every kind takes a fade; a redaction keeps it and never draws it.
        foreach (var field in new[] { "fadeIn", "fadeOut" })
            if (item.ContainsKey(field) && Number(item, field) is < 0 or > StudioAnnotationFade.MaximumSeconds)
                throw Invalid($"{field} must be a number from 0 to 3.");
    }

    public static void CheckRevision(StudioProject project, JsonObject parameters)
    {
        if (parameters["expectedModifiedAt"]?.GetValue<string>() != ModifiedAt(project)
            || parameters["expectedRevision"]?.GetValue<string>() != Revision(project))
        {
            throw new AutomationException(AutomationErrorCodes.Conflict,
                "The Studio project changed. Read the timeline again before editing.");
        }
    }

    public static string ModifiedAt(StudioProject project) =>
        project.ModifiedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    public static double? InsertionTime(StudioProject project, JsonObject parameters)
    {
        if (!parameters.ContainsKey("projectTime")) return null;
        var lane = StudioTimelineEditing.ToTimelineProject(project);
        var time = Number(parameters, "projectTime");
        var duration = lane.Timeline is { Clips.Length: > 0 } timeline
            ? new StudioTimelineMap(timeline, lane.MediaSources ?? []).Duration
            : 0;
        if (time < 0 || time > duration)
        {
            throw Invalid("projectTime must be inside the edited project.");
        }
        return time;
    }

    public static StudioProject Edit(string command, StudioProject project, JsonObject parameters)
    {
        var baseProject = StudioTimelineEditing.ToTimelineProject(project);
        var lane = baseProject.Timeline!;
        var planned = IsPlanned(project);
        var id = parameters["clipId"]?.GetValue<string>();
        var index = Array.FindIndex(lane.Clips, c => c.Id == id);
        if (command == "studio.timeline.audio" && id is not null
            && (index >= 0 || (lane.AudioClips ?? []).Any(c => c.Id == id && c.Music is null)))
            return EditAudio(baseProject, id, parameters);
        if (index < 0) throw new AutomationException(AutomationErrorCodes.NotFound, "No clip with that ID in this timeline.");
        var clip = lane.Clips[index];
        // In a plan a clip stays inside its segment's run of clips; segments move with studio.plan.edit.
        var run = planned && clip.SegmentId is { } segmentId ? StudioPlanEditing.RunRange(lane, segmentId) : null;
        StudioTimeline? edited;
        switch (command)
        {
            case "studio.timeline.insert":
                var copy = clip with { Id = Guid.NewGuid().ToString("D"), TransitionIn = StudioClipTransition.Cut };
                var time = InsertionTime(project, parameters);
                if (run is { } insertRun)
                {
                    if (time is { } at)
                    {
                        var map = new StudioTimelineMap(lane, baseProject.MediaSources!);
                        if (at < map.Clips[insertRun.Start].ProjectStart || at > map.Clips[insertRun.End].ProjectEnd)
                            throw Invalid("In a planned project, choose a projectTime inside the clip's segment.");
                        edited = StudioTimelineEditing.InsertAtProjectTime(lane, copy, at, baseProject.MediaSources!);
                    }
                    else
                    {
                        edited = StudioTimelineEditing.Insert(lane, copy, insertRun.End + 1);
                    }
                    if (RunCount(edited) != RunCount(lane))
                        throw Invalid("In a planned project, the copy must stay inside its segment.");
                }
                else
                {
                    edited = Insert(lane, copy, baseProject.MediaSources!, time);
                }
                break;
            case "studio.timeline.move":
                var position = Number(parameters, "index");
                if (position < 0 || position >= lane.Clips.Length || position != Math.Truncate(position))
                    throw Invalid("index must be the clip's zero-based final position.");
                if (run is { } moveRun && (position < moveRun.Start || position > moveRun.End))
                    throw Invalid("In a planned project, a clip moves only among its segment's clips. Use studio.plan.edit to move the segment.");
                if (index == (int)position) return project;
                edited = StudioTimelineEditing.Move(lane, clip.Id, (int)position);
                break;
            case "studio.timeline.trim":
                var start = Number(parameters, "sourceStart");
                var end = Number(parameters, "sourceEnd");
                if (start == clip.SourceStart && end == clip.SourceEnd) return project;
                edited = StudioTimelineEditing.Trim(lane, clip.Id, start, end);
                break;
            case "studio.timeline.split":
                edited = StudioTimelineEditing.Split(lane, clip.Id, Number(parameters, "sourceTime"));
                break;
            case "studio.timeline.transition":
                var transition = parameters["kind"]?.GetValue<string>() switch
                {
                    "cut" => StudioClipTransition.Cut,
                    "fadeThroughBlack" => StudioClipTransition.FadeThroughBlack,
                    "fadeThroughWhite" => StudioClipTransition.FadeThroughWhite,
                    "crossDissolve" => StudioClipTransition.CrossDissolve,
                    _ => throw Invalid("Choose a supported join effect."),
                };
                if (index == 0) throw Invalid("The first clip has no incoming transition.");
                if (clip.TransitionIn == transition) return project;
                edited = StudioTimelineEditing.SetTransition(lane, clip.Id, transition);
                break;
            case "studio.timeline.remove":
                // A planned segment left without clips is to record again and keeps its takes.
                edited = planned
                    ? lane with { Clips = lane.Clips.Where(item => item.Id != clip.Id).ToArray() }
                    : StudioTimelineEditing.Remove(lane, clip.Id);
                break;
            default: throw new AutomationException(AutomationErrorCodes.NotSupported, $"No timeline edit named {command}.");
        }
        if (edited is null) throw Invalid("The edit must leave playable clips inside their source ranges.");
        if (edited.Clips.Length > 0) _ = new StudioTimelineMap(edited, baseProject.MediaSources!);
        var result = baseProject with { Timeline = edited };
        return planned ? StudioPlanReconciler.Reconcile(result) : result;
    }

    /// <summary>Whether a project has a plan of segments, which keeps each segment's clips together.</summary>
    public static bool IsPlanned(StudioProject project) => project.SchemaVersion >= 2 && project.Plan is not null;

    // The number of runs of consecutive clips that share a segment.
    private static int RunCount(StudioTimeline timeline) =>
        timeline.Clips.Where((clip, i) => i == 0 || clip.SegmentId != timeline.Clips[i - 1].SegmentId).Count();

    public static StudioTimeline Insert(StudioTimeline lane, StudioTimelineClip clip, StudioMediaSource[] sources, double? time) =>
        time is { } at && lane.Clips.Length > 0 ? StudioTimelineEditing.InsertAtProjectTime(lane, clip, at, sources) : StudioTimelineEditing.Append(lane, clip);

    public static string ResolveImportPath(string path, IEnumerable<string> folders, IEnumerable<string> recentPaths) =>
        ResolveCaptureFile(path, [".mp4", ".mov"], "Choose an absolute MP4 or MOV path from a capture folder or the Library.",
            "video", folders, recentPaths);

    /// <summary>
    /// The resolved path of a regular file with one of <paramref name="extensions"/> directly in one
    /// of <paramref name="folders"/>, or exactly one of <paramref name="recentPaths"/>. Links, other
    /// folders and anything that resolves outside the folder are not found.
    /// </summary>
    internal static string ResolveCaptureFile(string path, IReadOnlyCollection<string> extensions, string invalidMessage,
        string noun, IEnumerable<string> folders, IEnumerable<string> recentPaths)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal)
            || !StudioProjectFolder.IsFileNameInFolder(Path.GetFileName(path))
            || !extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            throw Invalid(invalidMessage);

        var full = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(full)!;
        var allowedFolder = folders.Where(folder => !string.IsNullOrWhiteSpace(folder))
            .FirstOrDefault(folder => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), parent, StringComparison.OrdinalIgnoreCase)
                || string.Equals(StudioExportTarget.ResolvePath(folder), parent, StringComparison.OrdinalIgnoreCase));
        if (allowedFolder is null && !recentPaths.Any(recent =>
                string.Equals(Path.GetFullPath(recent), full, StringComparison.OrdinalIgnoreCase)))
            throw NotFound(noun);
        if (!File.Exists(full) || (File.GetAttributes(full) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw NotFound(noun);
        var actual = StudioExportTarget.ResolvePath(full);
        if (allowedFolder is not null && !string.Equals(
            StudioExportTarget.ResolvePath(allowedFolder), Path.GetDirectoryName(actual), StringComparison.OrdinalIgnoreCase))
            throw NotFound(noun);
        return actual;
    }

    private static StudioProject EditAudio(StudioProject project, string id, JsonObject parameters)
    {
        if (!AutomationContract.Default.TryGetCommand("studio.timeline.audio", out var command)
            || parameters.Any(parameter => !command.Parameters.ContainsKey(parameter.Key)))
            throw Invalid("Unknown audio edit parameter.");
        double? Optional(string key) => parameters.ContainsKey(key) ? Number(parameters, key) : null;
        bool? Flag(string key) => !parameters.ContainsKey(key) ? null : parameters[key]?.GetValueKind() switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false, _ => throw Invalid($"{key} must be true or false."),
        };
        StudioTimeRange[]? silences = null;
        if (parameters.ContainsKey("silences"))
        {
            if (parameters["silences"] is not JsonArray ranges) throw Invalid("silences must be an array.");
            silences = ranges.Select(range => range is JsonObject { Count: 2 } item
                ? new StudioTimeRange { Start = Number(item, "start"), End = Number(item, "end") }
                : throw Invalid("Supply start and end for each silence.")).ToArray();
        }
        try
        {
            var narration = project.Timeline?.AudioClips?.FirstOrDefault(clip => clip.Id == id);
            var original = project.Timeline?.Clips.FirstOrDefault(clip => clip.Id == id)?.Audio ?? project.Audio;
            return StudioTimelineSound.EditWithCleanup(project, id, Flag("muted"), Optional("volume"), silences,
                Optional("projectStart"), Optional("sourceStart"), Optional("sourceEnd"), Flag("remove") ?? false,
                CleanupPatch(parameters, "voiceCleanup", narration is null ? original.Cleanup?.Microphone : narration.Cleanup),
                CleanupPatch(parameters, "systemCleanup", original.Cleanup?.System));
        }
            catch (StudioProjectInvalidException ex) { throw Invalid(ex.Message); }
        }

        private static JsonObject CleanupJson(StudioVoiceCleanup cleanup) => new()
        {
            ["reduceNoise"] = cleanup.ReduceNoise, ["noiseStrength"] = cleanup.NoiseStrength,
            ["levelVoice"] = cleanup.LevelVoice, ["levelStrength"] = cleanup.LevelStrength,
        };

        private static StudioVoiceCleanup? CleanupPatch(JsonObject parameters, string key, StudioVoiceCleanup? current)
        {
            if (!parameters.ContainsKey(key)) return null;
            if (parameters[key] is not JsonObject { Count: > 0 } patch
                || patch.Any(field => field.Key is not ("reduceNoise" or "noiseStrength" or "levelVoice" or "levelStrength")))
                throw Invalid($"{key} accepts reduceNoise, noiseStrength, levelVoice and levelStrength.");
            bool Flag(string flag, bool fallback) => !patch.ContainsKey(flag) ? fallback : patch[flag]?.GetValueKind() switch
            {
                JsonValueKind.True => true, JsonValueKind.False => false,
                _ => throw Invalid($"{key}.{flag} must be true or false."),
            };
            current ??= new();
            return current with
            {
                ReduceNoise = Flag("reduceNoise", current.ReduceNoise),
                NoiseStrength = patch.ContainsKey("noiseStrength") ? Number(patch, "noiseStrength") : current.NoiseStrength,
                LevelVoice = Flag("levelVoice", current.LevelVoice),
                LevelStrength = patch.ContainsKey("levelStrength") ? Number(patch, "levelStrength") : current.LevelStrength,
            };
        }
    private static string TransitionName(StudioClipTransition transition) => transition switch
    {
        StudioClipTransition.FadeThroughBlack => "fadeThroughBlack",
        StudioClipTransition.FadeThroughWhite => "fadeThroughWhite",
        StudioClipTransition.CrossDissolve => "crossDissolve",
        _ => "cut",
    };

    private static double Number(JsonObject parameters, string key)
    {
        if (parameters[key] is JsonValue value && value.GetValueKind() == JsonValueKind.Number)
        {
            var number = value.Deserialize<double>();
            if (double.IsFinite(number)) return number;
        }
        throw Invalid($"{key} must be a finite number.");
    }

    private static AutomationException NotFound(string noun) => new(AutomationErrorCodes.NotFound,
        $"Choose a regular {noun} directly in a configured capture folder or the Clips Library.");
    private static AutomationException Invalid(string message) => new(AutomationErrorCodes.InvalidParams, message);
}
