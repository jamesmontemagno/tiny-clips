using System.Text.Json;
using System.Text.Json.Serialization;

namespace TinyClips.Core.Studio;

/// <summary>The segments written before a Studio video is recorded (studio-project-format.md section 17).</summary>
public sealed record StudioPlan
{
    public StudioPlanSegment[] Segments { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    /// <summary>The first segment still to record, in plan order, or null when each one is recorded, skipped or excluded.</summary>
    [JsonIgnore]
    public StudioPlanSegment? NextOpenSegment =>
        Segments.FirstOrDefault(static segment => segment.Status == StudioSegmentStatus.NotRecorded);

    /// <summary>How many segments are still to record: not recorded, and neither skipped nor excluded.</summary>
    [JsonIgnore]
    public int OpenSegmentCount =>
        Segments.Count(static segment => segment.Status == StudioSegmentStatus.NotRecorded);
}

[JsonConverter(typeof(StudioSegmentStatusJsonConverter))]
public enum StudioSegmentStatus
{
    NotRecorded,
    Recorded,
    Skipped,
    Excluded,
}

[JsonConverter(typeof(StudioCaptureModeJsonConverter))]
public enum StudioCaptureMode
{
    Ask,
    Screen,
    Window,
    Region,

    /// <summary>The camera and microphone only: no display, window or region.</summary>
    Camera,
}

[JsonConverter(typeof(StudioTakeOriginJsonConverter))]
public enum StudioTakeOrigin
{
    Imported,
    Recorded,
}

public sealed record StudioPlanSegment
{
    private readonly StudioStepHighlight[]? _highlights;

    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Notes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Script { get; init; }
    public StudioSegmentStatus Status { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioPlanCapture? Capture { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioPlanRecording? Recording { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(StudioOptionalLayoutJsonConverter))]
    public StudioLayout? Layout { get; init; }
    public StudioPlanTake[] Takes { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActiveTakeId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioStepHighlight[]? Highlights
    {
        get => _highlights;
        init => _highlights = value is { Length: > 0 } ? value : null;
    }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    [JsonIgnore]
    public StudioPlanTake? ActiveTake =>
        ActiveTakeId is null ? null : Takes.FirstOrDefault(take => take.Id == ActiveTakeId);
}

/// <summary>What a segment records. Only intent: never a handle or ID that lives for one app session.</summary>
public sealed record StudioPlanCapture
{
    public StudioCaptureMode Mode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioPlanDisplay? Display { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioPlanWindow? Window { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioPlanRegion? Region { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioPlanDisplay
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Index { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioPlanWindow
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AppName { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TitleContains { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>A region normalized to its display: 0…1, with a width and height above 0.</summary>
public sealed record StudioPlanRegion
{
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    [JsonIgnore]
    public bool IsValid =>
        double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Width) && double.IsFinite(Height)
        && X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= 1 + 1e-9 && Y + Height <= 1 + 1e-9;
}

/// <summary>Session-only device overrides. Null keeps the current setting; nothing here is written to settings.</summary>
public sealed record StudioPlanRecording
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Microphone { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MicrophoneDevice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SystemAudio { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Camera { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CameraDevice { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    [JsonIgnore]
    public bool IsEmpty =>
        Microphone is null && MicrophoneDevice is null && SystemAudio is null && Camera is null && CameraDevice is null;
}

public sealed record StudioPlanTake
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UnixEpoch;
    public StudioTakeOrigin Origin { get; init; }
    public string[] SourceIds { get; init; } = [];
    /// <summary>The take's own clips while it is not on the timeline. Null while it is, or when it has none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioTimelineClip[]? Clips { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

internal sealed class StudioSegmentStatusJsonConverter : StudioEnumJsonConverter<StudioSegmentStatus>
{
    protected override StudioSegmentStatus DefaultValue => StudioSegmentStatus.NotRecorded;
    protected override StudioSegmentStatus? ReadValue(string value) => Parse(value);
    protected override string Write(StudioSegmentStatus value) => Format(value);

    internal static StudioSegmentStatus? Parse(string? value) => value switch
    {
        "notRecorded" => StudioSegmentStatus.NotRecorded,
        "recorded" => StudioSegmentStatus.Recorded,
        "skipped" => StudioSegmentStatus.Skipped,
        "excluded" => StudioSegmentStatus.Excluded,
        _ => null,
    };

    internal static string Format(StudioSegmentStatus value) => value switch
    {
        StudioSegmentStatus.Recorded => "recorded",
        StudioSegmentStatus.Skipped => "skipped",
        StudioSegmentStatus.Excluded => "excluded",
        _ => "notRecorded",
    };
}

internal sealed class StudioCaptureModeJsonConverter : StudioEnumJsonConverter<StudioCaptureMode>
{
    protected override StudioCaptureMode DefaultValue => StudioCaptureMode.Ask;
    protected override StudioCaptureMode? ReadValue(string value) => Parse(value);
    protected override string Write(StudioCaptureMode value) => Format(value);

    internal static StudioCaptureMode? Parse(string value) => value switch
    {
        "ask" => StudioCaptureMode.Ask,
        "screen" => StudioCaptureMode.Screen,
        "window" => StudioCaptureMode.Window,
        "region" => StudioCaptureMode.Region,
        "camera" => StudioCaptureMode.Camera,
        _ => null,
    };

    internal static string Format(StudioCaptureMode value) => value switch
    {
        StudioCaptureMode.Screen => "screen",
        StudioCaptureMode.Window => "window",
        StudioCaptureMode.Region => "region",
        StudioCaptureMode.Camera => "camera",
        _ => "ask",
    };
}

internal sealed class StudioTakeOriginJsonConverter : StudioEnumJsonConverter<StudioTakeOrigin>
{
    protected override StudioTakeOrigin DefaultValue => StudioTakeOrigin.Imported;
    protected override StudioTakeOrigin? ReadValue(string value) => value switch
    {
        "imported" => StudioTakeOrigin.Imported,
        "recorded" => StudioTakeOrigin.Recorded,
        _ => null,
    };
    protected override string Write(StudioTakeOrigin value) =>
        value == StudioTakeOrigin.Recorded ? "recorded" : "imported";
}

/// <summary>A layout that may be absent: missing, null and unknown values all read as null.</summary>
internal sealed class StudioOptionalLayoutJsonConverter : JsonConverter<StudioLayout?>
{
    public override bool HandleNull => true;

    public override StudioLayout? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return null;
        }

        return Parse(reader.GetString());
    }

    public override void Write(Utf8JsonWriter writer, StudioLayout? value, JsonSerializerOptions options)
    {
        if (value is { } layout)
        {
            writer.WriteStringValue(Format(layout));
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    internal static StudioLayout? Parse(string? value) => value switch
    {
        "screen" => StudioLayout.Screen,
        "bubble" => StudioLayout.Bubble,
        "sideBySide" => StudioLayout.SideBySide,
        "camera" => StudioLayout.Camera,
        _ => null,
    };

    internal static string Format(StudioLayout value) => value switch
    {
        StudioLayout.Screen => "screen",
        StudioLayout.SideBySide => "sideBySide",
        StudioLayout.Camera => "camera",
        _ => "bubble",
    };
}
