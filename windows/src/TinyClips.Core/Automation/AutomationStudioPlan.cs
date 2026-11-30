using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Automation;

/// <summary>The studio.plan.* agent commands' JSON and validation, shared by every caller of the plan.</summary>
public static class AutomationStudioPlan
{
    public const string NoPlanMessage = "This project doesn't have a plan.";

    private static readonly HashSet<string> OpFields = new(StringComparer.Ordinal)
    {
        "op", "segmentId", "index", "title", "notes", "script", "layout", "capture", "recording", "clear", "inclusion", "templateId",
    };

    private static readonly Dictionary<string, string[]> FieldsByOp = new(StringComparer.Ordinal)
    {
        ["add"] = ["index", "title", "notes", "script", "layout", "capture", "recording"],
        ["update"] = ["segmentId", "title", "notes", "script", "layout", "capture", "recording", "clear"],
        ["move"] = ["segmentId", "index"],
        ["remove"] = ["segmentId"],
        ["setInclusion"] = ["segmentId", "inclusion"],
        ["applyTemplate"] = ["templateId", "index"],
    };

    /// <summary>A planned project with nothing on its timeline yet, which has nothing to export.</summary>
    public static bool IsPlanOnly(StudioProject project) => StudioEditorModel.IsPlanOnlyProject(project);

    /// <summary>The plan as studio.plan.get reports it. A project without a plan reports planned false.</summary>
    public static JsonObject Describe(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var plan = AutomationStudioTimeline.IsPlanned(project) ? project.Plan : null;
        var segments = new JsonArray();
        foreach (var segment in plan?.Segments ?? [])
        {
            segments.Add(Segment(project, segment));
        }

        var result = Header(project);
        result["planned"] = plan is not null;
        result["planOnly"] = StudioEditorModel.IsPlanOnlyProject(project);
        result["nextSegmentId"] = plan?.NextOpenSegment?.Id;
        result["openSegmentCount"] = plan?.OpenSegmentCount ?? 0;
        result["segments"] = segments;
        return result;
    }

    /// <summary>The first segment still to record, as studio.plan.next reports it.</summary>
    public static JsonObject DescribeNext(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var plan = AutomationStudioTimeline.IsPlanned(project) ? project.Plan : null;
        var result = Header(project);
        result["segment"] = plan?.NextOpenSegment is { } next ? Segment(project, next) : null;
        result["openSegmentCount"] = plan?.OpenSegmentCount ?? 0;
        return result;
    }

    public static JsonObject Segment(StudioProject project, StudioPlanSegment segment)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(segment);
        var item = new JsonObject
        {
            ["segmentId"] = segment.Id,
            ["title"] = segment.Title,
            ["status"] = StudioSegmentStatusJsonConverter.Format(segment.Status),
        };
        if (segment.Notes is { } notes)
        {
            item["notes"] = notes;
        }
        if (segment.Script is { } script)
        {
            item["script"] = script;
        }
        if (segment.Capture is { } capture)
        {
            item["capture"] = Capture(capture);
        }
        if (segment.Recording is { IsEmpty: false } recording)
        {
            item["recording"] = Recording(recording);
        }
        if (segment.Layout is { } layout)
        {
            item["layout"] = StudioOptionalLayoutJsonConverter.Format(layout);
        }
        if (segment.ActiveTakeId is { } activeTakeId)
        {
            item["activeTakeId"] = activeTakeId;
        }

        var takes = new JsonArray();
        foreach (var take in segment.Takes)
        {
            var sourceIds = new JsonArray();
            foreach (var sourceId in take.SourceIds)
            {
                sourceIds.Add(sourceId);
            }
            takes.Add(new JsonObject
            {
                ["takeId"] = take.Id,
                ["name"] = take.Name,
                ["createdAt"] = Timestamp(take.CreatedAt),
                ["origin"] = take.Origin == StudioTakeOrigin.Recorded ? "recorded" : "imported",
                ["sourceIds"] = sourceIds,
                ["stashed"] = !(segment.Status == StudioSegmentStatus.Recorded && take.Id == segment.ActiveTakeId),
            });
        }
        item["takes"] = takes;

        var clipIds = new JsonArray();
        foreach (var clip in project.Timeline?.Clips ?? [])
        {
            if (clip.SegmentId == segment.Id)
            {
                clipIds.Add(clip.Id);
            }
        }
        item["clipIds"] = clipIds;
        return item;
    }

    /// <exception cref="AutomationException">invalid_params when the project has no plan.</exception>
    public static StudioPlan RequirePlanned(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!AutomationStudioTimeline.IsPlanned(project))
        {
            throw Invalid(NoPlanMessage);
        }
        return project.Plan!;
    }

    /// <exception cref="AutomationException">invalid_params without a plan; not_found for an unknown segment.</exception>
    public static StudioPlanSegment RequireSegment(StudioProject project, string? segmentId)
    {
        var plan = RequirePlanned(project);
        return plan.Segments.FirstOrDefault(segment => segment.Id == segmentId)
            ?? throw new AutomationException(AutomationErrorCodes.NotFound, "No segment with that ID in this plan.");
    }

    /// <exception cref="AutomationException">not_found for a take the segment doesn't have.</exception>
    public static StudioPlanTake RequireTake(StudioPlanSegment segment, string? takeId)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return segment.Takes.FirstOrDefault(take => take.Id == takeId)
            ?? throw new AutomationException(AutomationErrorCodes.NotFound, "No take with that ID in this segment.");
    }

    /// <summary>
    /// Applies studio.plan.edit operations in order to an in-memory project and returns the reconciled result.
    /// Nothing is saved, so a failing operation leaves the project as it was.
    /// </summary>
    public static StudioProject ApplyOps(
        StudioProject project, JsonNode? ops, Func<string, StudioPlanTemplate> template, out string[] addedSegmentIds)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(template);
        RequirePlanned(project);
        if (ops is not JsonArray list || list.Count == 0)
        {
            throw Invalid("ops must be an array with at least one operation.");
        }

        var added = new List<string>();
        var current = project;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] is not JsonObject op)
            {
                throw Invalid(Op(i, "must be an object."));
            }
            current = Apply(current, op, i, template, added);
        }
        addedSegmentIds = [.. added];
        return current;
    }

    /// <summary>A template of a project's plan, checked the way the editor's Save as template is.</summary>
    public static StudioPlanTemplate TemplateFromPlan(StudioProject project, string? name, string? description)
    {
        var plan = RequirePlanned(project);
        if (plan.Segments.Length == 0)
        {
            throw Invalid("Add a segment to the plan before saving it as a template.");
        }

        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0 || StudioPlanTemplateStore.FileStem(trimmed).Length == 0)
        {
            throw Invalid("Give the template a name with at least one letter or number.");
        }
        if (StudioPlanTemplate.Length(trimmed) > StudioPlanTemplate.MaxNameLength)
        {
            throw Invalid(string.Create(CultureInfo.InvariantCulture,
                $"A template name can be at most {StudioPlanTemplate.MaxNameLength} characters."));
        }
        if (description is { } text && StudioPlanTemplate.Length(text.Trim()) > StudioPlanTemplate.MaxDescriptionLength)
        {
            throw Invalid(string.Create(CultureInfo.InvariantCulture,
                $"A template description can be at most {StudioPlanTemplate.MaxDescriptionLength} characters."));
        }
        return StudioPlanTemplate.FromPlan(trimmed, description, plan);
    }

    public static JsonObject TemplateList(IEnumerable<StudioPlanTemplateInfo> templates)
    {
        ArgumentNullException.ThrowIfNull(templates);
        var items = new JsonArray();
        foreach (var info in templates)
        {
            var item = new JsonObject
            {
                ["templateId"] = info.Id,
                ["name"] = info.Name,
            };
            if (info.Description is { } description)
            {
                item["description"] = description;
            }
            item["segmentCount"] = info.SegmentCount;
            item["builtIn"] = info.IsBuiltIn;
            if (info.Error is { } error)
            {
                item["error"] = error;
            }
            items.Add(item);
        }
        return new JsonObject { ["templates"] = items };
    }

    public static JsonObject TemplateContent(string templateId, StudioPlanTemplateReadResult read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return new JsonObject
        {
            ["templateId"] = templateId,
            ["builtIn"] = StudioPlanTemplateStore.IsBuiltIn(templateId),
            ["template"] = JsonNode.Parse(StudioPlanTemplateJson.Write(read.Template)),
            ["warnings"] = Strings(read.Warnings),
        };
    }

    public static JsonArray Strings(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }
        return array;
    }

    /// <summary>A template export destination: a new .tinyclips-plan.json file directly inside the video folder.</summary>
    public static string TemplateExportPath(string? outputPath, string videoFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoFolder);
        if (string.IsNullOrWhiteSpace(outputPath) || !Path.IsPathFullyQualified(outputPath)
            || outputPath.StartsWith(@"\\?\", StringComparison.Ordinal) || outputPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw ExportPathInvalid();
        }

        var full = Path.GetFullPath(outputPath);
        var name = Path.GetFileName(full);
        if (!name.EndsWith(StudioPlanTemplate.FileExtension, StringComparison.OrdinalIgnoreCase)
            || name.Length == StudioPlanTemplate.FileExtension.Length
            || !StudioProjectFolder.IsFileNameInFolder(name)
            || !string.Equals(Path.GetDirectoryName(full), Path.TrimEndingDirectorySeparator(Path.GetFullPath(videoFolder)),
                StringComparison.OrdinalIgnoreCase))
        {
            throw ExportPathInvalid();
        }
        if (File.Exists(full) || Directory.Exists(full))
        {
            throw new AutomationException(AutomationErrorCodes.Conflict,
                "The export destination already exists; choose a new filename.");
        }
        return full;
    }

    private static StudioProject Apply(
        StudioProject project, JsonObject op, int i, Func<string, StudioPlanTemplate> template, List<string> added)
    {
        foreach (var (key, value) in op)
        {
            if (!OpFields.Contains(key) || value is null)
            {
                throw Invalid(Op(i, $"has an unknown or null field: {key}."));
            }
        }

        var name = String(op, "op", i) ?? throw Invalid(Op(i, "needs an op."));
        if (!FieldsByOp.TryGetValue(name, out var fields))
        {
            throw Invalid(Op(i, "must be add, update, move, remove, setInclusion, or applyTemplate."));
        }
        foreach (var key in op.Select(static pair => pair.Key))
        {
            if (key != "op" && !fields.Contains(key))
            {
                throw Invalid(Op(i, $"{key} doesn't apply to {name}."));
            }
        }

        try
        {
            switch (name)
            {
                case "add":
                {
                    var details = Details(op, i, new StudioSegmentDetails());
                    var result = StudioPlanEditing.AddSegment(project, details, Index(op, i, required: false), out var id);
                    added.Add(id);
                    return result;
                }
                case "update":
                {
                    var segment = RequireSegment(project, String(op, "segmentId", i) ?? throw Invalid(Op(i, "needs a segmentId.")));
                    var details = Details(op, i, StudioSegmentDetails.From(segment));
                    return StudioPlanEditing.UpdateSegment(project, segment.Id, Clear(op, i, details));
                }
                case "move":
                {
                    var segment = RequireSegment(project, String(op, "segmentId", i) ?? throw Invalid(Op(i, "needs a segmentId.")));
                    return StudioPlanEditing.MoveSegment(project, segment.Id, Index(op, i, required: true)!.Value);
                }
                case "remove":
                {
                    var segment = RequireSegment(project, String(op, "segmentId", i) ?? throw Invalid(Op(i, "needs a segmentId.")));
                    return StudioPlanEditing.RemoveSegment(project, segment.Id);
                }
                case "setInclusion":
                {
                    var segment = RequireSegment(project, String(op, "segmentId", i) ?? throw Invalid(Op(i, "needs a segmentId.")));
                    var inclusion = String(op, "inclusion", i) switch
                    {
                        "include" => StudioSegmentInclusion.Include,
                        "skip" => StudioSegmentInclusion.Skip,
                        "exclude" => StudioSegmentInclusion.Exclude,
                        null => throw Invalid(Op(i, "needs an inclusion.")),
                        _ => throw Invalid(Op(i, "inclusion must be include, skip, or exclude.")),
                    };
                    return StudioPlanEditing.SetSegmentInclusion(project, segment.Id, inclusion);
                }
                default:
                {
                    var templateId = String(op, "templateId", i) ?? throw Invalid(Op(i, "needs a templateId."));
                    var index = Index(op, i, required: false);
                    StudioPlanTemplate chosen;
                    try
                    {
                        chosen = template(templateId);
                    }
                    catch (StudioPlanTemplateNotFoundException)
                    {
                        throw new AutomationException(AutomationErrorCodes.NotFound, "No plan template with that ID.");
                    }
                    catch (StudioPlanTemplateInvalidException ex)
                    {
                        throw Invalid(ex.Message);
                    }
                    var result = StudioPlanEditing.ApplyTemplate(project, chosen, index, out var ids);
                    added.AddRange(ids);
                    return result;
                }
            }
        }
        catch (StudioProjectInvalidException ex)
        {
            throw Invalid(Op(i, ex.Message));
        }
    }

    private static StudioSegmentDetails Details(JsonObject op, int i, StudioSegmentDetails details)
    {
        if (op.ContainsKey("title"))
        {
            details = details with { Title = String(op, "title", i)! };
        }
        if (op.ContainsKey("notes"))
        {
            details = details with { Notes = String(op, "notes", i) };
        }
        if (op.ContainsKey("script"))
        {
            details = details with { Script = String(op, "script", i) };
        }
        if (op.ContainsKey("layout"))
        {
            details = details with
            {
                Layout = StudioOptionalLayoutJsonConverter.Parse(String(op, "layout", i))
                    ?? throw Invalid(Op(i, "layout must be screen, bubble, sideBySide, or camera.")),
            };
        }
        if (op["capture"] is { } capture)
        {
            details = details with { Capture = ReadCapture(capture, i) };
        }
        if (op["recording"] is { } recording)
        {
            details = details with { Recording = ReadRecording(recording, i) };
        }
        return details;
    }

    private static StudioSegmentDetails Clear(JsonObject op, int i, StudioSegmentDetails details)
    {
        if (op["clear"] is not { } clear)
        {
            return details;
        }
        if (clear is not JsonArray fields)
        {
            throw Invalid(Op(i, "clear must be an array of field names."));
        }

        foreach (var field in fields)
        {
            var name = field is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
            if (name is not null && op.ContainsKey(name))
            {
                throw Invalid(Op(i, $"can't both set and clear {name}."));
            }
            details = name switch
            {
                "notes" => details with { Notes = null },
                "script" => details with { Script = null },
                "capture" => details with { Capture = null },
                "recording" => details with { Recording = null },
                "layout" => details with { Layout = null },
                _ => throw Invalid(Op(i, "clear can name notes, script, capture, recording, or layout.")),
            };
        }
        return details;
    }

    private static StudioPlanCapture ReadCapture(JsonNode node, int i)
    {
        var capture = Object(node, "capture", i, ["mode", "display", "window", "region"]);
        var mode = String(capture, "mode", i) is { } text
            ? StudioCaptureModeJsonConverter.Parse(text) ?? throw Invalid(Op(i, "capture.mode must be ask, screen, window, region, or camera."))
            : throw Invalid(Op(i, "capture needs a mode."));

        StudioPlanDisplay? display = null;
        if (capture["display"] is { } displayNode)
        {
            var fields = Object(displayNode, "capture.display", i, ["name", "index"]);
            display = new StudioPlanDisplay
            {
                Name = String(fields, "name", i),
                Index = fields.ContainsKey("index") ? Integer(fields, "index", i, "capture.display.index") : null,
            };
        }

        StudioPlanWindow? window = null;
        if (capture["window"] is { } windowNode)
        {
            var fields = Object(windowNode, "capture.window", i, ["appName", "titleContains"]);
            window = new StudioPlanWindow
            {
                AppName = String(fields, "appName", i),
                TitleContains = String(fields, "titleContains", i),
            };
        }

        StudioPlanRegion? region = null;
        if (capture["region"] is { } regionNode)
        {
            var fields = Object(regionNode, "capture.region", i, ["x", "y", "width", "height"]);
            region = new StudioPlanRegion
            {
                X = Fraction(fields, "x", i),
                Y = Fraction(fields, "y", i),
                Width = Fraction(fields, "width", i),
                Height = Fraction(fields, "height", i),
            };
        }

        return new StudioPlanCapture { Mode = mode, Display = display, Window = window, Region = region };
    }

    private static StudioPlanRecording ReadRecording(JsonNode node, int i)
    {
        var fields = Object(node, "recording", i, ["microphone", "microphoneDevice", "systemAudio", "camera", "cameraDevice"]);
        return new StudioPlanRecording
        {
            Microphone = Boolean(fields, "microphone", i),
            MicrophoneDevice = String(fields, "microphoneDevice", i),
            SystemAudio = Boolean(fields, "systemAudio", i),
            Camera = Boolean(fields, "camera", i),
            CameraDevice = String(fields, "cameraDevice", i),
        };
    }

    private static JsonObject Object(JsonNode node, string label, int i, string[] allowed)
    {
        if (node is not JsonObject fields)
        {
            throw Invalid(Op(i, $"{label} must be an object."));
        }
        foreach (var (key, value) in fields)
        {
            if (!allowed.Contains(key) || value is null)
            {
                throw Invalid(Op(i, $"{label} has an unknown or null field: {key}."));
            }
        }
        return fields;
    }

    private static string? String(JsonObject fields, string key, int i)
    {
        if (fields[key] is not { } node)
        {
            return null;
        }
        return node is JsonValue value && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : throw Invalid(Op(i, $"{key} must be a string."));
    }

    private static bool? Boolean(JsonObject fields, string key, int i)
    {
        if (fields[key] is not { } node)
        {
            return null;
        }
        return node is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? value.GetValue<bool>()
            : throw Invalid(Op(i, $"{key} must be true or false."));
    }

    private static int? Index(JsonObject op, int i, bool required)
    {
        if (!op.ContainsKey("index"))
        {
            return required ? throw Invalid(Op(i, "needs an index.")) : null;
        }
        return Integer(op, "index", i, "index");
    }

    private static int Integer(JsonObject fields, string key, int i, string label)
    {
        if (fields[key] is JsonValue value && value.GetValueKind() == JsonValueKind.Number)
        {
            var number = value.Deserialize<double>();
            if (double.IsFinite(number) && number >= 0 && number <= int.MaxValue && number == Math.Truncate(number))
            {
                return (int)number;
            }
        }
        throw Invalid(Op(i, $"{label} must be a whole number of 0 or more."));
    }

    private static double Fraction(JsonObject fields, string key, int i)
    {
        if (fields[key] is JsonValue value && value.GetValueKind() == JsonValueKind.Number)
        {
            var number = value.Deserialize<double>();
            if (double.IsFinite(number) && number >= 0 && number <= 1)
            {
                return number;
            }
        }
        throw Invalid(Op(i, $"capture.region.{key} must be a number from 0 to 1."));
    }

    private static JsonObject Header(StudioProject project) => new()
    {
        ["projectId"] = project.Id,
        ["modifiedAt"] = AutomationStudioTimeline.ModifiedAt(project),
        ["revision"] = AutomationStudioTimeline.Revision(project),
    };

    private static JsonObject Capture(StudioPlanCapture capture)
    {
        var item = new JsonObject { ["mode"] = StudioCaptureModeJsonConverter.Format(capture.Mode) };
        if (capture.Display is { } display)
        {
            var target = new JsonObject();
            if (display.Name is { } name)
            {
                target["name"] = name;
            }
            if (display.Index is { } index)
            {
                target["index"] = index;
            }
            item["display"] = target;
        }
        if (capture.Window is { } window)
        {
            var target = new JsonObject();
            if (window.AppName is { } appName)
            {
                target["appName"] = appName;
            }
            if (window.TitleContains is { } title)
            {
                target["titleContains"] = title;
            }
            item["window"] = target;
        }
        if (capture.Region is { } region)
        {
            item["region"] = new JsonObject
            {
                ["x"] = region.X, ["y"] = region.Y, ["width"] = region.Width, ["height"] = region.Height,
            };
        }
        return item;
    }

    private static JsonObject Recording(StudioPlanRecording recording)
    {
        var item = new JsonObject();
        if (recording.Microphone is { } microphone)
        {
            item["microphone"] = microphone;
        }
        if (recording.MicrophoneDevice is { } microphoneDevice)
        {
            item["microphoneDevice"] = microphoneDevice;
        }
        if (recording.SystemAudio is { } systemAudio)
        {
            item["systemAudio"] = systemAudio;
        }
        if (recording.Camera is { } camera)
        {
            item["camera"] = camera;
        }
        if (recording.CameraDevice is { } cameraDevice)
        {
            item["cameraDevice"] = cameraDevice;
        }
        return item;
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Op(int i, string message) => string.Create(CultureInfo.InvariantCulture, $"ops[{i}] {message}");

    private static AutomationException ExportPathInvalid() => Invalid(
        $"outputPath must be a {StudioPlanTemplate.FileExtension} file directly inside the configured video folder.");

    private static AutomationException Invalid(string message) => new(AutomationErrorCodes.InvalidParams, message);
}
