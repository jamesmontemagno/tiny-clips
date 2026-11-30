using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TinyClips.Core.Studio;

/// <summary>A reusable list of plan segments without media (docs/studio-plan-template-format.md).</summary>
public sealed record StudioPlanTemplate
{
    public const string FormatName = "tinyclips-plan-template";
    public const int CurrentVersion = 1;
    public const string FileExtension = ".tinyclips-plan.json";
    public const int MaxFileBytes = 1024 * 1024;
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 500;
    public const int MaxSegments = 50;
    public const int MaxTitleLength = 120;
    public const int MaxNotesLength = 4000;
    public const int MaxScriptLength = 20000;
    public const int MaxDeviceLength = 200;
    public const string UntitledSegment = "Untitled segment";

    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public IReadOnlyList<StudioPlanTemplateSegment> Segments { get; init; } = [];

    /// <summary>Keeps only what a template holds. An empty title becomes "Untitled segment"; long titles are shortened.</summary>
    public static StudioPlanTemplate FromPlan(string name, string? description, StudioPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new StudioPlanTemplate
        {
            Name = name.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            Segments = plan.Segments.Select(segment => new StudioPlanTemplateSegment
            {
                Title = Shorten(string.IsNullOrWhiteSpace(segment.Title) ? UntitledSegment : segment.Title.Trim(), MaxTitleLength),
                Notes = string.IsNullOrEmpty(segment.Notes) ? null : segment.Notes,
                Script = string.IsNullOrEmpty(segment.Script) ? null : segment.Script,
                Capture = segment.Capture,
                Recording = segment.Recording is { IsEmpty: false } recording ? recording : null,
                Layout = segment.Layout,
            }).ToArray(),
        };
    }

    /// <summary>New, not-recorded plan segments for this template, each with a fresh ID.</summary>
    public StudioPlanSegment[] CreateSegments(Func<string>? newId = null)
    {
        newId ??= static () => Guid.NewGuid().ToString("D");
        return Segments.Select(segment => new StudioPlanSegment
        {
            Id = newId(),
            Title = segment.Title,
            Notes = segment.Notes,
            Script = segment.Script,
            Status = StudioSegmentStatus.NotRecorded,
            Capture = segment.Capture,
            Recording = segment.Recording,
            Layout = segment.Layout,
        }).ToArray();
    }

    internal static int Length(string value) => new StringInfo(value).LengthInTextElements;

    internal static string Shorten(string value, int maximum)
    {
        var info = new StringInfo(value);
        return info.LengthInTextElements <= maximum ? value : info.SubstringByTextElements(0, maximum).TrimEnd();
    }
}

public sealed record StudioPlanTemplateSegment
{
    public string Title { get; init; } = string.Empty;
    public string? Notes { get; init; }
    public string? Script { get; init; }
    public StudioPlanCapture? Capture { get; init; }
    public StudioPlanRecording? Recording { get; init; }
    public StudioLayout? Layout { get; init; }
}

/// <summary>A template that was read, and the field paths of values that were replaced because they were not understood.</summary>
public sealed record StudioPlanTemplateReadResult(StudioPlanTemplate Template, IReadOnlyList<string> Warnings)
{
    /// <summary>What to tell the user about <see cref="Warnings"/>, or null when every value was understood.</summary>
    public string? WarningMessage => DescribeWarnings(Template.Name, Warnings.Count);

    /// <summary>What to tell the user when <paramref name="count"/> values of a template weren't recognized, or null for none.</summary>
    public static string? DescribeWarnings(string templateName, int count) => count switch
    {
        <= 0 => null,
        1 => $"One setting in “{templateName}” wasn't recognized, so its segment uses the default instead.",
        _ => $"{count} settings in “{templateName}” weren't recognized, so their segments use the defaults instead.",
    };
}

/// <summary>A template file that cannot be used. <see cref="Field"/> names the value at fault, or is empty for the whole file.</summary>
public sealed class StudioPlanTemplateInvalidException(string field, string message, bool isNewerVersion = false) : Exception(message)
{
    public string Field { get; } = field;

    /// <summary>The file was made by a newer version of Tiny Clips.</summary>
    public bool IsNewerVersion { get; } = isNewerVersion;
}

public static class StudioPlanTemplateJson
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static StudioPlanTemplateReadResult Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (Encoding.UTF8.GetByteCount(json) > StudioPlanTemplate.MaxFileBytes)
        {
            throw new StudioPlanTemplateInvalidException(string.Empty, "The template is larger than 1 MB.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new StudioPlanTemplateInvalidException(string.Empty, "The template is not valid JSON: " + ex.Message);
        }

        using (document)
        {
            return Read(document.RootElement);
        }
    }

    public static string Write(StudioPlanTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("format", StudioPlanTemplate.FormatName);
            writer.WriteNumber("version", StudioPlanTemplate.CurrentVersion);
            writer.WriteString("name", template.Name.Trim());
            WriteOptional(writer, "description", template.Description);
            writer.WriteStartArray("segments");
            foreach (var segment in template.Segments)
            {
                writer.WriteStartObject();
                writer.WriteString("title", segment.Title.Trim());
                WriteOptional(writer, "notes", segment.Notes);
                WriteOptional(writer, "script", segment.Script);
                if (segment.Capture is { } capture)
                {
                    WriteCapture(writer, capture);
                }

                if (segment.Recording is { IsEmpty: false } recording)
                {
                    writer.WriteStartObject("recording");
                    WriteOptional(writer, "microphone", recording.Microphone);
                    WriteOptional(writer, "microphoneDevice", recording.MicrophoneDevice);
                    WriteOptional(writer, "systemAudio", recording.SystemAudio);
                    WriteOptional(writer, "camera", recording.Camera);
                    WriteOptional(writer, "cameraDevice", recording.CameraDevice);
                    writer.WriteEndObject();
                }

                if (segment.Layout is { } layout)
                {
                    writer.WriteString("layout", StudioOptionalLayoutJsonConverter.Format(layout));
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var json = Encoding.UTF8.GetString(buffer.ToArray()) + "\n";

        // A template that does not read back would be rejected by every reader, so it is never written.
        _ = Read(json);
        return json;
    }

    private static StudioPlanTemplateReadResult Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(string.Empty, "The template must be a JSON object.");
        }

        if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != StudioPlanTemplate.FormatName)
        {
            throw Invalid("format", "This file is not a Tiny Clips plan template.");
        }

        if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt64(out var versionNumber) || versionNumber < 1)
        {
            throw Invalid("version", "The template version is missing or invalid.");
        }

        if (versionNumber > StudioPlanTemplate.CurrentVersion)
        {
            throw new StudioPlanTemplateInvalidException("version", "This template was made by a newer version of Tiny Clips.", isNewerVersion: true);
        }

        var name = RequiredText(root, "name", "name", StudioPlanTemplate.MaxNameLength);
        var description = OptionalText(root, "description", "description", StudioPlanTemplate.MaxDescriptionLength);
        if (!root.TryGetProperty("segments", out var segmentsElement) || segmentsElement.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("segments", "The template has no segments.");
        }

        var count = segmentsElement.GetArrayLength();
        if (count is < 1 or > StudioPlanTemplate.MaxSegments)
        {
            throw Invalid("segments", count < 1
                ? "The template has no segments."
                : $"The template has {count} segments; at most {StudioPlanTemplate.MaxSegments} are allowed.");
        }

        var warnings = new List<string>();
        var segments = new List<StudioPlanTemplateSegment>(count);
        var index = 0;
        foreach (var element in segmentsElement.EnumerateArray())
        {
            segments.Add(ReadSegment(element, $"segments[{index}]", warnings));
            index++;
        }

        return new StudioPlanTemplateReadResult(new StudioPlanTemplate { Name = name, Description = description, Segments = segments }, warnings);
    }

    private static StudioPlanTemplateSegment ReadSegment(JsonElement element, string path, List<string> warnings)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(path, "Each segment must be an object.");
        }

        StudioLayout? layout = null;
        if (Present(element, "layout", out var layoutElement))
        {
            layout = layoutElement.ValueKind == JsonValueKind.String ? StudioOptionalLayoutJsonConverter.Parse(layoutElement.GetString()) : null;
            if (layout is null)
            {
                warnings.Add(path + ".layout");
            }
        }

        return new StudioPlanTemplateSegment
        {
            Title = RequiredText(element, "title", path + ".title", StudioPlanTemplate.MaxTitleLength),
            Notes = OptionalText(element, "notes", path + ".notes", StudioPlanTemplate.MaxNotesLength),
            Script = OptionalText(element, "script", path + ".script", StudioPlanTemplate.MaxScriptLength),
            Capture = Present(element, "capture", out var capture) ? ReadCapture(capture, path + ".capture", warnings) : null,
            Recording = Present(element, "recording", out var recording) ? ReadRecording(recording, path + ".recording") : null,
            Layout = layout,
        };
    }

    private static StudioPlanCapture ReadCapture(JsonElement element, string path, List<string> warnings)
    {
        RequireObject(element, path);
        var mode = StudioCaptureMode.Ask;
        if (Present(element, "mode", out var modeElement))
        {
            if (modeElement.ValueKind == JsonValueKind.String && StudioCaptureModeJsonConverter.Parse(modeElement.GetString()!) is { } parsed)
            {
                mode = parsed;
            }
            else
            {
                warnings.Add(path + ".mode");
            }
        }

        StudioPlanDisplay? display = null;
        if (Present(element, "display", out var displayElement))
        {
            RequireObject(displayElement, path + ".display");
            int? displayIndex = null;
            if (Present(displayElement, "index", out var indexElement))
            {
                if (indexElement.ValueKind != JsonValueKind.Number || !indexElement.TryGetInt32(out var value) || value < 0)
                {
                    throw Invalid(path + ".display.index", "A display index must be a whole number of at least 0.");
                }

                displayIndex = value;
            }

            display = new StudioPlanDisplay
            {
                Name = OptionalText(displayElement, "name", path + ".display.name", StudioPlanTemplate.MaxDeviceLength),
                Index = displayIndex,
            };
        }

        StudioPlanWindow? window = null;
        if (Present(element, "window", out var windowElement))
        {
            RequireObject(windowElement, path + ".window");
            window = new StudioPlanWindow
            {
                AppName = OptionalText(windowElement, "appName", path + ".window.appName", StudioPlanTemplate.MaxDeviceLength),
                TitleContains = OptionalText(windowElement, "titleContains", path + ".window.titleContains", StudioPlanTemplate.MaxDeviceLength),
            };
        }

        StudioPlanRegion? region = null;
        if (Present(element, "region", out var regionElement))
        {
            region = ReadRegion(regionElement);
            if (region is null)
            {
                warnings.Add(path + ".region");
            }
        }

        return new StudioPlanCapture { Mode = mode, Display = display, Window = window, Region = region };
    }

    private static StudioPlanRegion? ReadRegion(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        double Number(string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : double.NaN;

        var region = new StudioPlanRegion { X = Number("x"), Y = Number("y"), Width = Number("width"), Height = Number("height") };
        return region.IsValid ? region : null;
    }

    private static StudioPlanRecording ReadRecording(JsonElement element, string path)
    {
        RequireObject(element, path);
        return new StudioPlanRecording
        {
            Microphone = OptionalBool(element, "microphone", path + ".microphone"),
            MicrophoneDevice = OptionalText(element, "microphoneDevice", path + ".microphoneDevice", StudioPlanTemplate.MaxDeviceLength),
            SystemAudio = OptionalBool(element, "systemAudio", path + ".systemAudio"),
            Camera = OptionalBool(element, "camera", path + ".camera"),
            CameraDevice = OptionalText(element, "cameraDevice", path + ".cameraDevice", StudioPlanTemplate.MaxDeviceLength),
        };
    }

    private static void WriteCapture(Utf8JsonWriter writer, StudioPlanCapture capture)
    {
        writer.WriteStartObject("capture");
        writer.WriteString("mode", StudioCaptureModeJsonConverter.Format(capture.Mode));
        if (capture.Display is { } display && (!string.IsNullOrEmpty(display.Name) || display.Index is not null))
        {
            writer.WriteStartObject("display");
            WriteOptional(writer, "name", display.Name);
            if (display.Index is { } index)
            {
                writer.WriteNumber("index", index);
            }

            writer.WriteEndObject();
        }

        if (capture.Window is { } window && (!string.IsNullOrEmpty(window.AppName) || !string.IsNullOrEmpty(window.TitleContains)))
        {
            writer.WriteStartObject("window");
            WriteOptional(writer, "appName", window.AppName);
            WriteOptional(writer, "titleContains", window.TitleContains);
            writer.WriteEndObject();
        }

        if (capture.Region is { IsValid: true } region)
        {
            writer.WriteStartObject("region");
            writer.WriteNumber("x", region.X);
            writer.WriteNumber("y", region.Y);
            writer.WriteNumber("width", region.Width);
            writer.WriteNumber("height", region.Height);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, bool? value)
    {
        if (value is { } flag)
        {
            writer.WriteBoolean(name, flag);
        }
    }

    // A property that is there and not null; null reads as absent.
    private static bool Present(JsonElement element, string name, out JsonElement value) =>
        element.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;

    private static void RequireObject(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(path, $"{path} must be an object.");
        }
    }

    private static string RequiredText(JsonElement element, string name, string path, int maximum)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw Invalid(path, $"{path} is required.");
        }

        var text = value.GetString()!.Trim();
        if (StudioPlanTemplate.Length(text) > maximum)
        {
            throw Invalid(path, $"{path} is longer than {maximum} characters.");
        }

        return text;
    }

    private static string? OptionalText(JsonElement element, string name, string path, int maximum)
    {
        if (!Present(element, name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw Invalid(path, $"{path} must be text.");
        }

        var text = value.GetString()!;
        if (StudioPlanTemplate.Length(text) > maximum)
        {
            throw Invalid(path, $"{path} is longer than {maximum} characters.");
        }

        return text.Length == 0 ? null : text;
    }

    private static bool? OptionalBool(JsonElement element, string name, string path)
    {
        if (!Present(element, name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid(path, $"{path} must be true or false."),
        };
    }

    private static StudioPlanTemplateInvalidException Invalid(string field, string message) => new(field, message);
}
