using System.Text.Json;
using System.Text.Json.Serialization;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio;

[JsonConverter(typeof(StudioCanvasAspectJsonConverter))]
public enum StudioCanvasAspect
{
    Auto,
    Square,
    Landscape4X3,
    Landscape16X9,
    Portrait3X4,
    Portrait9X16,
}

[JsonConverter(typeof(StudioBackgroundStyleJsonConverter))]
public enum StudioBackgroundStyle
{
    None,
    Solid,
    Gradient,
    Image,
}

[JsonConverter(typeof(StudioCameraShapeJsonConverter))]
public enum StudioCameraShape
{
    Circle,
    RoundedRectangle,
    Squircle,
    Rectangle,
}

[JsonConverter(typeof(StudioCameraCutoutJsonConverter))]
public enum StudioCameraCutout
{
    None,
    Blur,
    Remove,
}

[JsonConverter(typeof(StudioLayoutJsonConverter))]
public enum StudioLayout
{
    Screen,
    Bubble,
    SideBySide,
    Camera,
}

[JsonConverter(typeof(StudioAnchorJsonConverter))]
public enum StudioAnchor
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

[JsonConverter(typeof(StudioCameraSideJsonConverter))]
public enum StudioCameraSide
{
    Leading,
    Trailing,
}

[JsonConverter(typeof(StudioTransitionKindJsonConverter))]
public enum StudioTransitionKind
{
    Cut,
    Morph,
}

[JsonConverter(typeof(StudioZoomFocusModeJsonConverter))]
public enum StudioZoomFocusMode
{
    Point,
    Cursor,
}

[JsonConverter(typeof(StudioZoomOriginJsonConverter))]
public enum StudioZoomOrigin
{
    Manual,
    Auto,
}

[JsonConverter(typeof(StudioMouseButtonJsonConverter))]
public enum StudioMouseButton
{
    Left,
    Right,
    Middle,
    Other,
}

[JsonConverter(typeof(StudioCaptionSizeJsonConverter))]
public enum StudioCaptionSize
{
    Small,
    Medium,
    Large,
}

[JsonConverter(typeof(StudioCaptionPositionJsonConverter))]
public enum StudioCaptionPosition
{
    Bottom,
    Top,
}

[JsonConverter(typeof(StudioCaptionAppearanceJsonConverter))]
public enum StudioCaptionAppearance
{
    ClassicOutline,
    ContrastPanel,
    BoldImpact,
    CleanShadow,
}

[JsonConverter(typeof(StudioCaptureKindJsonConverter))]
public enum StudioCaptureKind
{
    Display,
    Region,
    Window,
}

[JsonConverter(typeof(StudioAnnotationAttachJsonConverter))]
public enum StudioAnnotationAttach
{
    Screen,
    Frame,
}

[JsonConverter(typeof(StudioAnnotationStyleJsonConverter))]
public enum StudioAnnotationStyle
{
    Red,
    Blue,
    Yellow,
    White,
    Dark,
    Lagoon,
    Berry,
    Sunrise,
    Sticker,
    Neon,
}

[JsonConverter(typeof(StudioAnnotationSizeJsonConverter))]
public enum StudioAnnotationSize
{
    Small,
    Medium,
    Large,
}

[JsonConverter(typeof(StudioRedactStyleJsonConverter))]
public enum StudioRedactStyle
{
    Blur,
    Pixelate,
    Solid,
}

[JsonConverter(typeof(StudioRedactLevelJsonConverter))]
public enum StudioRedactLevel
{
    Light,
    Medium,
    Heavy,
}

[JsonConverter(typeof(StudioPointerStyleJsonConverter))]
public enum StudioPointerStyle
{
    Arrow,
    Hand,
    Text,
}

/// <summary>The outline of a callout, as in the screenshot editor. Rectangle, the first, is the default and is not written.</summary>
[JsonConverter(typeof(StudioCalloutShapeJsonConverter))]
public enum StudioCalloutShape
{
    Rectangle,
    Oval,
    Thought,
}

/// <summary>The opening of a spotlight. Rectangle, the first, is the default and is not written.</summary>
[JsonConverter(typeof(StudioSpotlightShapeJsonConverter))]
public enum StudioSpotlightShape
{
    Rectangle,
    Ellipse,
}

public sealed record StudioProject
{
    public const int CurrentSchemaVersion = 1;
    public const int SupportedSchemaVersion = 4;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UnixEpoch;
    public DateTimeOffset ModifiedAt { get; init; } = DateTimeOffset.UnixEpoch;
    public DateTimeOffset LastOpenedAt { get; init; } = DateTimeOffset.UnixEpoch;
    public StudioAppInfo App { get; init; } = new();
    public bool KeepSources { get; init; }
    public StudioSources Sources { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioMediaSource[]? MediaSources { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioOverlaySource[]? OverlaySources { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioTimeline? Timeline { get; init; }
    /// <summary>The segments planned for this timeline project. Null for an unplanned project.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioPlan? Plan { get; init; }
    public StudioCanvas Canvas { get; init; } = new();
    public StudioScreenStyle Screen { get; init; } = new();
    public StudioCameraStyle Camera { get; init; } = new();
    public StudioScene[] Scenes { get; init; } = [new()];
    public StudioZoom[] Zooms { get; init; } = [];
    public StudioEdits Edits { get; init; } = new();
    public StudioAudio Audio { get; init; } = new();
    public StudioOverlays Overlays { get; init; } = new();
    public StudioCaptions Captions { get; init; } = new();

    /// <summary>Named ranges of the finished video (section 20). Version 4 only; null when there are none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioProjectHighlight[]? Highlights
    {
        get => _highlights;
        init => _highlights = value is { Length: > 0 } ? value : null;
    }

    private readonly StudioProjectHighlight[]? _highlights;

    public StudioExport[] Exports { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

[JsonConverter(typeof(StudioMediaSourceKindJsonConverter))]
public enum StudioMediaSourceKind
{
    NativeRecording,
    FlatVideo,
}

[JsonConverter(typeof(StudioClipTransitionJsonConverter))]
public enum StudioClipTransition
{
    Cut,
    FadeThroughBlack,
    FadeThroughWhite,
    CrossDissolve,
}

public sealed record StudioMediaSource
{
    public string Id { get; init; } = string.Empty;
    public StudioMediaSourceKind Kind { get; init; }
    public StudioSources Sources { get; init; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>What an overlay source file holds. A reader refuses a project that names any other kind.</summary>
[JsonConverter(typeof(StudioOverlaySourceKindJsonConverter))]
public enum StudioOverlaySourceKind
{
    Image,
    Video,
}

public sealed record StudioOverlaySource
{
    /// <summary>The first project version that may hold image or video overlays (section 6.10 of the project format).</summary>
    public const int MinimumSchemaVersion = 4;

    public string Id { get; init; } = string.Empty;

    /// <summary>An image is the default and is not written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public StudioOverlaySourceKind Kind { get; init; }

    public string File { get; init; } = string.Empty;
    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>For a video: its length in seconds, finite and positive.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Duration { get; init; }

    /// <summary>For a video: whether the file has a sound track. Overlays are muted; it is written only when true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(StudioTrueOnlyBoolJsonConverter))]
    public bool HasAudio { get; init; }

    /// <summary>The <see cref="Duration"/> of a video that can be played, or null.</summary>
    [JsonIgnore]
    public double? PlayableDuration => Kind == StudioOverlaySourceKind.Video && double.IsFinite(Duration) && Duration > 0 ? Duration : null;

    /// <summary>Whether two entries name the same media: the same kind, file, size, length and sound.</summary>
    public bool IsSameMedia(StudioOverlaySource other) =>
        other is not null && Kind == other.Kind && File == other.File && Width == other.Width && Height == other.Height
        && Duration.Equals(other.Duration) && HasAudio == other.HasAudio;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioNarrationSource
{
    public string Id { get; init; } = string.Empty;
    public string File { get; init; } = string.Empty;
    public double Duration { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioAudioClip
{
    public string Id { get; init; } = string.Empty;
    public string SourceId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public double ProjectStart { get; init; }
    public double SourceStart { get; init; }
    public double SourceEnd { get; init; }
    public double Volume { get; init; } = 1;
    public bool Muted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioVoiceCleanup? Cleanup { get; init; }
    /// <summary>Present only on background music (section 18.2). Older readers play it as narration.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioMusicSettings? Music { get; init; }
    [JsonIgnore]
    public double ProjectEnd => ProjectStart + (SourceEnd - SourceStart);

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>Fades of a music clip, in seconds of the edited video. Zero is no fade.</summary>
public sealed record StudioMusicSettings
{
    public double FadeIn { get; init; }
    public double FadeOut { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    internal void Validate()
    {
        if (!double.IsFinite(FadeIn) || !double.IsFinite(FadeOut) || FadeIn < 0 || FadeOut < 0)
            throw new StudioProjectInvalidException("Music fades must be zero or more seconds.");
    }
}

public sealed record StudioTimeline
{
    public StudioTimelineClip[] Clips { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioNarrationSource[]? AudioSources { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioAudioClip[]? AudioClips { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioFinishedCaptions? FinishedCaptions { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioTimelineClip
{
    public string Id { get; init; } = string.Empty;
    public string SourceId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    /// <summary>The plan segment this clip belongs to, in a planned project.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SegmentId { get; init; }
    /// <summary>The take of <see cref="SegmentId"/> this clip came from, in a planned project.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TakeId { get; init; }
    public double SourceStart { get; init; }
    public double SourceEnd { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public StudioClipTransition TransitionIn { get; init; }
    public StudioEdits Edits { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioScreenStyle? Screen { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioCameraStyle? Camera { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioScene[]? Scenes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioZoom[]? Zooms { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioAudio? Audio { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioOverlays? Overlays { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioCaptions? Captions { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioAppInfo
{
    public string Platform { get; init; } = "windows";
    public string Version { get; init; } = string.Empty;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioSources
{
    public StudioScreenSource Screen { get; init; } = new();
    public StudioCameraSource? Camera { get; init; }
    public string? Events { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioScreenSource
{
    public string File { get; init; } = "screen.mp4";
    public int Width { get; init; }
    public int Height { get; init; }
    public double FrameRate { get; init; } = 30;
    public double Duration { get; init; }
    public bool External { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RotationDegrees { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double?[]? Moments
    {
        get;
        init => field = value?.Where(static time => time.HasValue).ToArray();
    }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCameraSource
{
    public string File { get; init; } = "camera.mp4";
    public int Width { get; init; }
    public int Height { get; init; }
    public double Duration { get; init; }
    public double StartOffset { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCanvas
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioCanvasDimensions? Size { get; init; }
    public StudioCanvasAspect Aspect { get; init; } = StudioCanvasAspect.Auto;
    public double Padding { get; init; } = 0.06;
    public StudioBackground Background { get; init; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioMarkDefaults? MarkDefaults { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCanvasDimensions(int Width, int Height)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "WFO2000", Justification = "Each project needs its own instance because ExtensionData is mutable.")]
    public static StudioCanvasDimensions FullHD => new(1920, 1080);

    public static bool IsValidDimension(int value) => value is >= 2 and <= 8192 && value % 2 == 0;

    internal void Validate()
    {
        if (!IsValidDimension(Width) || !IsValidDimension(Height))
            throw new StudioProjectInvalidException("Canvas width and height must each be even numbers from 2 to 8192 pixels.");
    }
}

public sealed record StudioBackground
{
    public StudioBackgroundStyle Style { get; init; } = StudioBackgroundStyle.Gradient;
    public string? Preset { get; init; } = "ocean";
    public string Primary { get; init; } = "#2687E8";
    public string? Secondary { get; init; } = "#2EE0BF";
    public double GradientDirectionDegrees { get; init; } = 45;
    public string? Image { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioScreenStyle
{
    public double CornerRadius { get; init; } = 0.02;
    public double Shadow { get; init; } = 0.5;
    public StudioRect? Crop { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCameraStyle
{
    public StudioCameraShape Shape { get; init; } = StudioCameraShape.Circle;
    public double CornerRadius { get; init; } = 0.12;
    public bool Mirror { get; init; } = true;
    public double BorderWidth { get; init; }
    public string BorderColor { get; init; } = "#FFFFFF";
    public double Shadow { get; init; } = 0.35;
    public StudioRect? Crop { get; init; }
    public StudioCameraCutout Cutout { get; init; } = StudioCameraCutout.None;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioScene
{
    public double Start { get; init; }
    public StudioLayout Layout { get; init; } = StudioLayout.Bubble;
    public StudioBubble Bubble { get; init; } = new();
    public StudioSplit Split { get; init; } = new();
    public StudioTransition Transition { get; init; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioBubble
{
    public StudioAnchor Anchor { get; init; } = StudioAnchor.BottomRight;
    public double Size { get; init; } = 0.24;
    public double OffsetX { get; init; }
    public double OffsetY { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioSplit
{
    public StudioCameraSide CameraSide { get; init; } = StudioCameraSide.Trailing;
    public double CameraFraction { get; init; } = 0.3;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioTransition
{
    public StudioTransitionKind Kind { get; init; } = StudioTransitionKind.Cut;
    public double Duration { get; init; } = 0.35;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioZoom
{
    public double Start { get; init; }
    public double End { get; init; }
    public double Scale { get; init; } = 2;
    public StudioZoomFocus Focus { get; init; } = new();
    public double EaseIn { get; init; } = 0.5;
    public double EaseOut { get; init; } = 0.5;
    public StudioZoomOrigin Origin { get; init; } = StudioZoomOrigin.Manual;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioZoomFocus
{
    public StudioZoomFocusMode Mode { get; init; } = StudioZoomFocusMode.Point;
    public double X { get; init; } = 0.5;
    public double Y { get; init; } = 0.5;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioEdits
{
    public double TrimStart { get; init; }
    public double? TrimEnd { get; init; }
    public StudioTimeRange[] Cuts { get; init; } = [];
    public StudioSpeedRange[] Speed { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioTimeRange
{
    public double Start { get; init; }
    public double End { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioSpeedRange
{
    public double Start { get; init; }
    public double End { get; init; }
    public double Rate { get; init; } = 1;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioAudio
{
    public bool Muted { get; init; }

    /// <summary>
    /// How loud the video's sound is, as it is stored. <see cref="StudioSound.Volume(StudioAudio)"/>
    /// is the value in use, between 0 and 1.
    /// </summary>
    public double Volume { get; init; } = 1;

    public double SystemVolume { get; init; } = 1;
    public double MicrophoneVolume { get; init; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioTimeRange[]? Silences { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioAudioCleanup? Cleanup { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioVoiceCleanup
{
    public bool ReduceNoise { get; init; }
    public double NoiseStrength { get; init; } = 0.5;
    public bool LevelVoice { get; init; }
    public double LevelStrength { get; init; } = 0.5;

    [JsonIgnore]
    public bool IsActive => ReduceNoise || LevelVoice;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    internal void Validate()
    {
        if (NoiseStrength is not (>= 0 and <= 1) || LevelStrength is not (>= 0 and <= 1))
            throw new StudioProjectInvalidException("Voice cleanup strengths must be between 0 and 1.");
    }
}

public sealed record StudioAudioCleanup
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioVoiceCleanup? Microphone { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioVoiceCleanup? System { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    internal void Validate()
    {
        Microphone?.Validate();
        System?.Validate();
    }
}

public sealed record StudioOverlays
{
    public StudioClickOverlay Clicks { get; init; } = new();

    /// <summary>How Studio draws the pointer of a recording made without it (section 6.11).</summary>
    public StudioCursorOverlay Cursor { get; init; } = new();

    public bool Branding { get; init; }

    /// <summary>What is drawn over the picture, bottom first within each group (section 6.10).</summary>
    public StudioAnnotation[] Annotations { get; init; } = [];

    public StudioCaptionOverlay Captions { get; init; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>How captions are drawn into the video (section 15.4 of the project format).</summary>
public sealed record StudioCaptionOverlay
{
    public bool Enabled { get; init; }
    public StudioCaptionSize Size { get; init; } = StudioCaptionSize.Medium;
    public StudioCaptionPosition Position { get; init; } = StudioCaptionPosition.Bottom;
    public StudioCaptionAppearance Appearance { get; init; } = StudioCaptionAppearance.ClassicOutline;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>The words of a project, in source time (section 15 of the project format).</summary>
public sealed record StudioCaptions
{
    /// <summary>The language of the cues as a BCP 47 tag, or null when that is not known.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; init; }

    public StudioCaptionCue[] Cues { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>One reviewed transcript in edited project seconds, independent of the source transcripts.</summary>
public sealed record StudioFinishedCaptions
{
    public bool Active { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; init; }
    public StudioCaptionCue[] Cues { get; init; } = [];
    public StudioCaptionOverlay Overlay { get; init; } = new();
    public string ReviewedMix { get; init; } = string.Empty;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCaptionCue
{
    public string Id { get; init; } = string.Empty;
    public double Start { get; init; }
    public double End { get; init; }
    public string Text { get; init; } = string.Empty;

    /// <summary>
    /// When each word of <see cref="Text"/> is said. Whoever changes the text empties this, because
    /// the words no longer match it.
    /// </summary>
    public StudioCaptionWord[] Words { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCaptionWord
{
    public double Start { get; init; }
    public double End { get; init; }
    public string Text { get; init; } = string.Empty;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>Timed markup or a magnifying lens over a clip's picture.</summary>
public sealed record StudioAnnotation
{
    public string Id { get; init; } = string.Empty;

    /// <summary>
    /// One of <see cref="StudioAnnotationKinds"/>. It is text and not an enumeration so that a
    /// kind from a later version stays what it is through a save, and is not drawn as another.
    /// </summary>
    public string Kind { get; init; } = StudioAnnotationKinds.Arrow;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MediaSourceId { get; init; }

    /// <summary>
    /// For an image or a video: how opaque it is, 0 to 1. Null is fully opaque and is not written, so other
    /// annotations and older readers are unchanged.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MediaOpacity { get; init; }

    /// <summary><see cref="MediaOpacity"/> as it is drawn: clamped, and 1 for every kind but image and video.</summary>
    [JsonIgnore]
    public double ResolvedMediaOpacity =>
        StudioAnnotationKinds.IsMedia(Kind) && MediaOpacity is { } opacity && double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 1;

    /// <summary>
    /// For a video: the second of the file it starts playing at. Null is 0 and is not written.
    /// A project with one that is negative, or not before the end of its file, is refused.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MediaStart { get; init; }

    /// <summary>
    /// For a video: whether it plays again from <see cref="MediaStart"/> when it ends, instead of
    /// holding its last frame. Anything but JSON <c>true</c> reads as false, which is not written.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(StudioTrueOnlyBoolJsonConverter))]
    public bool MediaLoop { get; init; }

    /// <summary><see cref="MediaStart"/> as it is played: 0 when there is none.</summary>
    [JsonIgnore]
    public double ResolvedMediaStart => MediaStart is { } seconds && double.IsFinite(seconds) ? Math.Max(0, seconds) : 0;

    public StudioAnnotationAttach Attach { get; init; } = StudioAnnotationAttach.Screen;
    public double Start { get; init; }
    public double End { get; init; }

    /// <summary>
    /// Source seconds over which the annotation fades in after <see cref="Start"/> (section 6.10).
    /// 0 is no fade and is not written; a negative number or anything but a number reads as 0.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(StudioFadeSecondsJsonConverter))]
    public double FadeIn { get; init; }

    /// <summary>Source seconds over which the annotation fades out before <see cref="End"/>. As <see cref="FadeIn"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(StudioFadeSecondsJsonConverter))]
    public double FadeOut { get; init; }

    public double X { get; init; } = 0.5;
    public double Y { get; init; } = 0.5;
    public double OffsetX { get; init; } = -0.12;
    public double OffsetY { get; init; } = 0.12;
    public string Text { get; init; } = string.Empty;
    public StudioAnnotationStyle Style { get; init; } = StudioAnnotationStyle.Red;
    public StudioAnnotationSize Size { get; init; } = StudioAnnotationSize.Medium;

    /// <summary><c>#RRGGBB</c> in place of the style's fill. Anything else leaves the style's.</summary>
    public string Fill { get; init; } = string.Empty;

    /// <summary><c>#RRGGBB</c> in place of the style's text color. Anything else leaves the style's.</summary>
    public string TextColor { get; init; } = string.Empty;

    /// <summary>
    /// For a text box: how opaque its fill is, 0 to 1, while the text stays opaque. For a pointer
    /// or a line: how opaque the whole mark is. Null leaves it fully opaque and is not written, so
    /// older projects and readers are unchanged.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FillOpacity { get; init; }

    /// <summary><see cref="FillOpacity"/> as it is drawn: clamped, and 1 for every kind but text, a pointer and a line.</summary>
    [JsonIgnore]
    public double ResolvedFillOpacity =>
        Kind is StudioAnnotationKinds.Text or StudioAnnotationKinds.Pointer or StudioAnnotationKinds.Line
            && FillOpacity is { } opacity && double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 1;

    /// <summary>What <see cref="Size"/> is multiplied by.</summary>
    public double Scale { get; init; } = 1;
    public double Rotation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double ArrowBend { get; init; }

    [JsonIgnore]
    public double ResolvedArrowBend => Kind == StudioAnnotationKinds.Arrow ? Math.Clamp(ArrowBend, -1, 1) : 0;

    /// <summary>For an area (rectangle, ellipse, redact): its width as a share of the picture, centered on <see cref="X"/>.</summary>
    public double Width { get; init; } = 0.2;

    /// <summary>For an area (rectangle, ellipse, redact): its height as a share of the picture, centered on <see cref="Y"/>.</summary>
    public double Height { get; init; } = 0.15;

    // Omit lens fields from old projects and annotation clipboard payloads.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Zoom { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Diameter { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? GlassOptics { get; init; }

    [JsonIgnore]
    public MagnifyLens Lens => new(Math.Clamp(Zoom ?? MagnifyLens.Default.Zoom, MagnifyLens.MinimumZoom, MagnifyLens.MaximumZoom),
        GlassOptics ?? MagnifyLens.Default.GlassOptics);

    [JsonIgnore]
    public double LensDiameter => Math.Clamp(Diameter ?? MagnifyLens.DefaultSizePercent / 100, MinimumLensDiameter, 1);

    public const double MinimumLensDiameter = 0.05;

    /// <summary>For a rectangle: the rounding of its corners as a share of the canvas's short side.</summary>
    public double CornerRadius { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnnotationGradient? StrokeGradient { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnnotationGradient? FillGradient { get; init; }

    /// <summary>For a closed shape: <c>#RRGGBB</c> to fill the inside with. Anything else leaves it empty.</summary>
    public string ShapeFill { get; init; } = string.Empty;

    /// <summary>How opaque <see cref="ShapeFill"/> is.</summary>
    public double ShapeFillOpacity { get; init; } = 0.35;

    /// <summary>For a star: how many points it has. Null leaves the default and is not written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? StarPoints { get; init; }

    /// <summary>For a star: the radius of its inner corners as a share of its outer radius.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? StarInnerRatio { get; init; }

    /// <summary>For a polygon: how many sides it has.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PolygonSides { get; init; }

    [JsonIgnore]
    public ShapeOptions ShapeOptions => ShapeOptions.Resolve(StarPoints, StarInnerRatio, PolygonSides);

    /// <summary>For a redaction: how what is under it is hidden.</summary>
    public StudioRedactStyle RedactStyle { get; init; } = StudioRedactStyle.Blur;

    /// <summary>For a redaction: how strongly a blur or a pixelation hides.</summary>
    public StudioRedactLevel RedactLevel { get; init; } = StudioRedactLevel.Medium;

    /// <summary>For an emoji or a pointer: whether a soft drop shadow is drawn under it. Anything but JSON <c>true</c> reads as false.</summary>
    [JsonConverter(typeof(StudioTrueOnlyBoolJsonConverter))]
    public bool Shadow { get; init; }

    /// <summary>
    /// For a pointer: which mouse cursor is drawn. Arrow is the default and is not written. Anything
    /// else reads as the arrow.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public StudioPointerStyle PointerStyle { get; init; }

    /// <summary>
    /// For a callout: the outline of its bubble. Rectangle is the default and is not written, and it
    /// is the only value any other kind has. Anything but a known name reads as the rectangle.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public StudioCalloutShape CalloutShape { get; init; }

    public const string DefaultSpotlightColor = "#000000";
    public const double DefaultSpotlightOpacity = 0.6;

    /// <summary>
    /// For a spotlight: the shape of its opening. Rectangle is the default and is not written.
    /// Anything but a known name reads as the rectangle.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public StudioSpotlightShape SpotlightShape { get; init; }

    /// <summary>For a spotlight: <c>#RRGGBB</c> to tint with. Null, or anything else, is black.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(StudioLenientStringJsonConverter))]
    public string? SpotlightColor { get; init; }

    /// <summary>For a spotlight: how opaque the tint is, 0 to 1. Null, or anything but a finite number, is 0.6.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(StudioLenientNullableDoubleJsonConverter))]
    public double? SpotlightOpacity { get; init; }

    /// <summary>For a spotlight: whether the background is tinted too. Anything but JSON <c>false</c> reads as true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(StudioLenientNullableBoolJsonConverter))]
    public bool? SpotlightIncludeBackground { get; init; }

    [JsonIgnore]
    public StudioSpotlightShape ResolvedSpotlightShape => Enum.IsDefined(SpotlightShape) ? SpotlightShape : StudioSpotlightShape.Rectangle;

    [JsonIgnore]
    public string ResolvedSpotlightColor => StudioAnnotationGeometry.GetCustomColor(SpotlightColor) ?? DefaultSpotlightColor;

    [JsonIgnore]
    public double ResolvedSpotlightOpacity => SpotlightOpacity is { } value && double.IsFinite(value) ? Math.Clamp(value, 0, 1) : DefaultSpotlightOpacity;

    [JsonIgnore]
    public bool ResolvedSpotlightIncludeBackground => SpotlightIncludeBackground != false;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>How a click is marked in the video (section 6.7). Ring, the first, is the default and is not written.</summary>
[JsonConverter(typeof(StudioClickStyleJsonConverter))]
public enum StudioClickStyle
{
    Ring,
    Ripple,
    Pulse,
    Target,
    Burst,
    Confetti,
}

/// <summary>How the recorded pointer reacts to a click (section 6.11). Pop, the first, is the default and is not written.</summary>
[JsonConverter(typeof(StudioClickBounceStyleJsonConverter))]
public enum StudioClickBounceStyle
{
    Pop,
    Press,
    Spring,
}

public sealed record StudioClickOverlay
{
    public bool Enabled { get; init; } = true;
    public string Color { get; init; } = "#0A84FF";
    public double Size { get; init; } = 40;
    public double StrokeWidth { get; init; } = 3;
    public double Opacity { get; init; } = 0.85;
    public double Duration { get; init; } = 0.45;

    /// <summary>The look of the mark. Anything but a known name reads as the ring.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public StudioClickStyle Style { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>
/// The pointer Studio draws over a recording whose video was made without it (section 6.11).
/// For any other recording these settings do nothing. Values are stored as given and clamped
/// when used.
/// </summary>
public sealed record StudioCursorOverlay
{
    public bool Enabled { get; init; } = true;

    /// <summary>How much larger than recorded the pointer is drawn, 0.25 to 10 when used.</summary>
    public double Size { get; init; } = 1;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClickBounce { get; init; }

    /// <summary>How the pointer bounces on a click. Anything but a known name reads as pop.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public StudioClickBounceStyle ClickBounceStyle { get; init; }

    private readonly double? _clickBounceAmount;

    /// <summary>
    /// How far a click bounces the pointer, as a share of its size. Null is the default of
    /// <see cref="DefaultClickBounceAmount"/>, and the default is not written: setting it to the
    /// default makes it null. Clamped to <see cref="MinimumClickBounceAmount"/> to
    /// <see cref="MaximumClickBounceAmount"/> when used, see <see cref="ResolvedClickBounceAmount"/>.
    /// </summary>
    [JsonConverter(typeof(StudioLenientNullableDoubleJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ClickBounceAmount
    {
        get => _clickBounceAmount;
        init => _clickBounceAmount = value == DefaultClickBounceAmount ? null : value;
    }

    public const double DefaultClickBounceAmount = 0.35;
    public const double MinimumClickBounceAmount = 0.1;
    public const double MaximumClickBounceAmount = 0.8;

    /// <summary>The amount a click bounces the pointer by, within its limits.</summary>
    [JsonIgnore]
    public double ResolvedClickBounceAmount =>
        _clickBounceAmount is { } amount && double.IsFinite(amount)
            ? Math.Clamp(amount, MinimumClickBounceAmount, MaximumClickBounceAmount)
            : DefaultClickBounceAmount;

    /// <summary>How much the movement is smoothed, 0 (as recorded) to 1 when used.</summary>
    public double Smoothing { get; init; } = 0.5;

    public bool HideWhenIdle { get; init; }

    /// <summary>Seconds a pointer rests before it fades, 0.5 to 10 when used.</summary>
    public double IdleDelay { get; init; } = 2;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioExport
{
    public string Path { get; init; } = string.Empty;
    public DateTimeOffset ExportedAt { get; init; } = DateTimeOffset.UnixEpoch;

    /// <summary>
    /// How large the video was when it was exported, in bytes, or null when that is not known.
    /// It tells the video apart from another file that has taken its name since.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Bytes { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioRect
{
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    public StudioRect()
    {
    }

    public StudioRect(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }
}

public sealed record StudioEvents
{
    public int SchemaVersion { get; init; } = StudioProject.CurrentSchemaVersion;
    public StudioCaptureInfo Capture { get; init; } = new();
    public StudioClickEvent[] Clicks { get; init; } = [];
    public StudioCursorSample[] Cursor { get; init; } = [];

    /// <summary>The pointer images the samples name (section 4). Only a recording made without the pointer has them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioCursorShape[]? CursorShapes { get; init; }

    public StudioCameraCornerEvent[] CameraCorners { get; init; } = [];
    public JsonElement[] Markers { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCaptureInfo
{
    public int Width { get; init; }
    public int Height { get; init; }
    public double Scale { get; init; } = 1;
    public StudioCaptureKind Kind { get; init; } = StudioCaptureKind.Display;

    /// <summary>
    /// False when the screen video was recorded without the pointer, so Studio draws it. Null,
    /// which is not written, and true both mean the pointer is in the video. Anything in the file
    /// but a JSON boolean reads as null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(StudioLenientNullableBoolJsonConverter))]
    public bool? CursorInVideo { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioClickEvent
{
    public double T { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public StudioMouseButton Button { get; init; } = StudioMouseButton.Left;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCursorSample
{
    public double T { get; init; }
    public double X { get; init; }
    public double Y { get; init; }

    /// <summary>The id of the pointer image in <see cref="StudioEvents.CursorShapes"/> from this sample on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(StudioLenientStringJsonConverter))]
    public string? Shape { get; init; }

    /// <summary>True while the system hid the pointer. Null is not written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(StudioLenientNullableBoolJsonConverter))]
    public bool? Hidden { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>
/// One pointer image a recording saw (section 4). Sizes are in points of the captured screen,
/// as large as the system drew the pointer, so a pointer the user enlarged in Accessibility
/// settings is stored enlarged.
/// </summary>
public sealed record StudioCursorShape
{
    public string Id { get; init; } = string.Empty;

    /// <summary>A base64 PNG with straight alpha.</summary>
    public string Image { get; init; } = string.Empty;

    public double Width { get; init; }
    public double Height { get; init; }
    public double HotX { get; init; }
    public double HotY { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCameraCornerEvent
{
    public double T { get; init; }
    public StudioAnchor Corner { get; init; } = StudioAnchor.BottomRight;

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>
/// A layout chosen while recording, at a time on the recording timeline. In events.json these
/// are the entries of <c>markers</c>.
/// </summary>
public sealed record StudioLayoutMarker(double T, StudioLayout Layout);
