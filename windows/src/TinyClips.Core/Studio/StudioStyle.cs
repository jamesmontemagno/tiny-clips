namespace TinyClips.Core.Studio;

/// <summary>
/// How a Studio video looks, never what it contains (docs/studio-style-format.md): the canvas, the
/// screen card, the camera, the click rings, the pointer and the captions. It holds no crop, canvas
/// size, image background, or on/off switch. Every part has the built-in Studio defaults until it is set.
/// </summary>
/// <remarks>
/// Compare styles with <see cref="ContentEquals"/>. Record equality compares mark defaults by
/// reference, because those records keep the unknown properties of a project.
/// </remarks>
public sealed record StudioStyle
{
    public StudioStyleCanvas Canvas { get; init; } = new();
    public StudioStyleScreen Screen { get; init; } = new();
    public StudioStyleCamera Camera { get; init; } = new();
    public StudioStyleClicks Clicks { get; init; } = new();
    public StudioStylePointer Pointer { get; init; } = new();
    public StudioStyleCaptions Captions { get; init; } = new();

    /// <summary>
    /// What <paramref name="project"/> looks like now. An image background becomes a solid or gradient
    /// of its colors, because the image is a file of that project. Pass <paramref name="captions"/>
    /// when the captions are drawn from somewhere other than <c>overlays.captions</c>, such as a
    /// finished caption track.
    /// </summary>
    public static StudioStyle FromProject(StudioProject project, StudioCaptionOverlay? captions = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var defaults = StudioStyleDefaults.Canvas.Background;
        var canvas = project.Canvas ?? new StudioCanvas();
        var background = canvas.Background ?? new StudioBackground();
        var screen = project.Screen ?? new StudioScreenStyle();
        var camera = project.Camera ?? new StudioCameraStyle();
        var clicks = project.Overlays?.Clicks ?? new StudioClickOverlay();
        var cursor = project.Overlays?.Cursor ?? new StudioCursorOverlay();
        captions ??= project.Overlays?.Captions ?? new StudioCaptionOverlay();
        return new StudioStyle
        {
            Canvas = new StudioStyleCanvas
            {
                Aspect = canvas.Aspect,
                Padding = canvas.Padding,
                Background = new StudioStyleBackground
                {
                    Style = background.Style == StudioBackgroundStyle.Image
                        ? background.Secondary is null ? StudioBackgroundStyle.Solid : StudioBackgroundStyle.Gradient
                        : background.Style,
                    Primary = StudioStyleColor.Normalize(background.Primary) ?? defaults.Primary,
                    Secondary = background.Secondary is null ? null : StudioStyleColor.Normalize(background.Secondary) ?? defaults.Secondary,
                    GradientDirectionDegrees = background.GradientDirectionDegrees,
                },
                MarkDefaults = StudioMarkDefaults.WithoutExtensionData(canvas.MarkDefaults),
            },
            Screen = new StudioStyleScreen { CornerRadius = screen.CornerRadius, Shadow = screen.Shadow },
            Camera = new StudioStyleCamera
            {
                Shape = camera.Shape,
                CornerRadius = camera.CornerRadius,
                Mirror = camera.Mirror,
                BorderWidth = camera.BorderWidth,
                BorderColor = StudioStyleColor.Normalize(camera.BorderColor) ?? StudioStyleDefaults.Camera.BorderColor,
                Shadow = camera.Shadow,
                Cutout = camera.Cutout,
            },
            Clicks = new StudioStyleClicks
            {
                Color = StudioStyleColor.Normalize(clicks.Color) ?? StudioStyleDefaults.Clicks.Color,
                Size = clicks.Size,
                StrokeWidth = clicks.StrokeWidth,
                Opacity = clicks.Opacity,
                Duration = clicks.Duration,
                Style = clicks.Style,
            },
            Pointer = new StudioStylePointer
            {
                Size = cursor.Size,
                Smoothing = cursor.Smoothing,
                HideWhenIdle = cursor.HideWhenIdle,
                IdleDelay = cursor.IdleDelay,
                ClickBounce = cursor.ClickBounce,
                ClickBounceStyle = cursor.ClickBounceStyle,
                ClickBounceAmount = cursor.ResolvedClickBounceAmount,
            },
            Captions = new StudioStyleCaptions
            {
                Size = captions.Size,
                Position = captions.Position,
                Appearance = captions.Appearance,
            },
        };
    }

    /// <summary>True when both styles would be written as the same file content.</summary>
    public bool ContentEquals(StudioStyle? other) =>
        other is not null && (ReferenceEquals(this, other) || string.Equals(StudioStyleFile.WriteBody(this), StudioStyleFile.WriteBody(other), StringComparison.Ordinal));
}

public sealed record StudioStyleCanvas
{
    public StudioCanvasAspect Aspect { get; init; } = StudioStyleDefaults.Canvas.Aspect;
    public double Padding { get; init; } = StudioStyleDefaults.Canvas.Padding;
    public StudioStyleBackground Background { get; init; } = new();

    /// <summary>The colors the Annotate tools give a new annotation, or null for the tools' own.</summary>
    public StudioMarkDefaults? MarkDefaults { get; init; }
}

/// <summary>A background of colors. <see cref="Style"/> is never <see cref="StudioBackgroundStyle.Image"/>.</summary>
public sealed record StudioStyleBackground
{
    public StudioBackgroundStyle Style { get; init; } = StudioStyleDefaults.Canvas.Background.Style;
    public string Primary { get; init; } = StudioStyleDefaults.Canvas.Background.Primary;
    public string? Secondary { get; init; } = StudioStyleDefaults.Canvas.Background.Secondary;
    public double GradientDirectionDegrees { get; init; } = StudioStyleDefaults.Canvas.Background.GradientDirectionDegrees;
}

public sealed record StudioStyleScreen
{
    public double CornerRadius { get; init; } = StudioStyleDefaults.Screen.CornerRadius;
    public double Shadow { get; init; } = StudioStyleDefaults.Screen.Shadow;
}

public sealed record StudioStyleCamera
{
    public StudioCameraShape Shape { get; init; } = StudioStyleDefaults.Camera.Shape;
    public double CornerRadius { get; init; } = StudioStyleDefaults.Camera.CornerRadius;
    public bool Mirror { get; init; } = StudioStyleDefaults.Camera.Mirror;
    public double BorderWidth { get; init; } = StudioStyleDefaults.Camera.BorderWidth;
    public string BorderColor { get; init; } = StudioStyleDefaults.Camera.BorderColor;
    public double Shadow { get; init; } = StudioStyleDefaults.Camera.Shadow;
    public StudioCameraCutout Cutout { get; init; } = StudioStyleDefaults.Camera.Cutout;
}

public sealed record StudioStyleClicks
{
    public string Color { get; init; } = StudioStyleDefaults.Clicks.Color;
    public double Size { get; init; } = StudioStyleDefaults.Clicks.Size;
    public double StrokeWidth { get; init; } = StudioStyleDefaults.Clicks.StrokeWidth;
    public double Opacity { get; init; } = StudioStyleDefaults.Clicks.Opacity;
    public double Duration { get; init; } = StudioStyleDefaults.Clicks.Duration;
    public StudioClickStyle Style { get; init; } = StudioStyleDefaults.Clicks.Style;
}

/// <summary>How the pointer Studio draws looks and moves: <c>overlays.cursor</c> without its on/off switch.</summary>
public sealed record StudioStylePointer
{
    public double Size { get; init; } = StudioStyleDefaults.Cursor.Size;
    public double Smoothing { get; init; } = StudioStyleDefaults.Cursor.Smoothing;
    public bool HideWhenIdle { get; init; } = StudioStyleDefaults.Cursor.HideWhenIdle;
    public double IdleDelay { get; init; } = StudioStyleDefaults.Cursor.IdleDelay;
    public bool ClickBounce { get; init; } = StudioStyleDefaults.Cursor.ClickBounce;
    public StudioClickBounceStyle ClickBounceStyle { get; init; } = StudioStyleDefaults.Cursor.ClickBounceStyle;
    public double ClickBounceAmount { get; init; } = StudioCursorOverlay.DefaultClickBounceAmount;
}

public sealed record StudioStyleCaptions
{
    public StudioCaptionSize Size { get; init; } = StudioStyleDefaults.Captions.Size;
    public StudioCaptionPosition Position { get; init; } = StudioStyleDefaults.Captions.Position;
    public StudioCaptionAppearance Appearance { get; init; } = StudioStyleDefaults.Captions.Appearance;
}

internal static class StudioStyleDefaults
{
    public static readonly StudioCanvas Canvas = new();
    public static readonly StudioScreenStyle Screen = new();
    public static readonly StudioCameraStyle Camera = new();
    public static readonly StudioClickOverlay Clicks = new();
    public static readonly StudioCursorOverlay Cursor = new();
    public static readonly StudioCaptionOverlay Captions = new();
}

internal static class StudioStyleColor
{
    /// <summary>Uppercase <c>#RRGGBB</c> for <c>#RRGGBB</c> or <c>#RRGGBBAA</c> in either case (the alpha is dropped), or null for anything else.</summary>
    public static string? Normalize(string? value)
    {
        if (value is not { Length: 7 or 9 } || value[0] != '#')
        {
            return null;
        }

        for (var i = 1; i < value.Length; i++)
        {
            if (!char.IsAsciiHexDigit(value[i]))
            {
                return null;
            }
        }

        return value[..7].ToUpperInvariant();
    }
}

/// <summary>The parts of a style that can be copied into a project on their own.</summary>
public enum StudioStyleSection
{
    Background,
    Frame,
    Screen,
    Camera,
    Marks,
    Clicks,
    Pointer,
    Captions,
}

public static class StudioStyleSections
{
    /// <summary>Every section, in the order results list them.</summary>
    public static IReadOnlyList<StudioStyleSection> All { get; } = Enum.GetValues<StudioStyleSection>();

    /// <summary>What applying a style copies when nothing is chosen: every section but <see cref="StudioStyleSection.Frame"/>.</summary>
    public static IReadOnlyList<StudioStyleSection> Default { get; } =
        Enum.GetValues<StudioStyleSection>().Where(section => section != StudioStyleSection.Frame).ToArray();

    /// <summary>The section as it is named in a request and a result, for example <c>marks</c>.</summary>
    public static string Name(StudioStyleSection section) => section switch
    {
        StudioStyleSection.Background => "background",
        StudioStyleSection.Frame => "frame",
        StudioStyleSection.Screen => "screen",
        StudioStyleSection.Camera => "camera",
        StudioStyleSection.Marks => "marks",
        StudioStyleSection.Clicks => "clicks",
        StudioStyleSection.Pointer => "pointer",
        StudioStyleSection.Captions => "captions",
        _ => throw new ArgumentOutOfRangeException(nameof(section)),
    };

    public static bool TryParse(string? name, out StudioStyleSection section)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(name, Name(candidate), StringComparison.Ordinal))
            {
                section = candidate;
                return true;
            }
        }

        section = default;
        return false;
    }

    /// <summary>
    /// Whether the section is written to the project's canvas. The canvas is shared by every clip of
    /// a multi-clip project, while the other sections are the selected clip's own.
    /// </summary>
    public static bool IsProjectWide(StudioStyleSection section) =>
        section is StudioStyleSection.Background or StudioStyleSection.Frame or StudioStyleSection.Marks;
}

/// <summary>A section that was not applied, and why. <see cref="Reason"/> is one of <see cref="StudioStyleSkipReasons"/>.</summary>
public sealed record StudioStyleSkip(StudioStyleSection Section, string Reason);

public static class StudioStyleSkipReasons
{
    /// <summary>The background is an image. Applying a style never replaces one.</summary>
    public const string Image = "image";

    /// <summary>A multi-clip project takes only the sections that are written to its shared canvas.</summary>
    public const string MultiClip = "multiClip";
}

/// <summary>What applying a style did. <see cref="Applied"/> and <see cref="Skipped"/> are in <see cref="StudioStyleSections.All"/> order.</summary>
/// <param name="Changed">Whether the project looks different now.</param>
public sealed record StudioStyleApplyResult(IReadOnlyList<StudioStyleSection> Applied, IReadOnlyList<StudioStyleSkip> Skipped, bool Changed);

/// <summary>A project with a style copied into it.</summary>
public sealed record StudioStyleApplication(StudioProject Project, IReadOnlyList<StudioStyleSection> Applied, IReadOnlyList<StudioStyleSkip> Skipped);

/// <summary>
/// Copies a style into a project. It writes values and keeps no reference to the style, and it never
/// touches crops, the canvas size, an image file, a switch, a cue, an annotation, a scene, a zoom,
/// an edit or the audio.
/// </summary>
public static class StudioStyleApplier
{
    /// <param name="sections">What to copy, or null for <see cref="StudioStyleSections.Default"/>.</param>
    public static StudioStyleApplication Apply(StudioProject project, StudioStyle style, IEnumerable<StudioStyleSection>? sections = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(style);
        style = StudioStyleDraft.Normalize(style);
        var requested = (sections ?? StudioStyleSections.Default).ToHashSet();
        var canvas = project.Canvas ?? new StudioCanvas();
        var screen = project.Screen ?? new StudioScreenStyle();
        var camera = project.Camera ?? new StudioCameraStyle();
        var overlays = project.Overlays ?? new StudioOverlays();
        var applied = new List<StudioStyleSection>();
        var skipped = new List<StudioStyleSkip>();

        foreach (var section in StudioStyleSections.All.Where(requested.Contains))
        {
            switch (section)
            {
                case StudioStyleSection.Background:
                    if (canvas.Background.Style == StudioBackgroundStyle.Image)
                    {
                        skipped.Add(new StudioStyleSkip(section, StudioStyleSkipReasons.Image));
                        continue;
                    }

                    canvas = canvas with
                    {
                        Background = canvas.Background with
                        {
                            Style = style.Canvas.Background.Style,
                            Preset = null,
                            Primary = style.Canvas.Background.Primary,
                            Secondary = style.Canvas.Background.Secondary,
                            GradientDirectionDegrees = style.Canvas.Background.GradientDirectionDegrees,
                        },
                    };
                    break;
                case StudioStyleSection.Frame:
                    canvas = canvas with { Aspect = style.Canvas.Aspect, Padding = style.Canvas.Padding };
                    break;
                case StudioStyleSection.Screen:
                    screen = screen with { CornerRadius = style.Screen.CornerRadius, Shadow = style.Screen.Shadow };
                    break;
                case StudioStyleSection.Camera:
                    camera = camera with
                    {
                        Shape = style.Camera.Shape,
                        CornerRadius = style.Camera.CornerRadius,
                        Mirror = style.Camera.Mirror,
                        BorderWidth = style.Camera.BorderWidth,
                        BorderColor = style.Camera.BorderColor,
                        Shadow = style.Camera.Shadow,
                        Cutout = style.Camera.Cutout,
                    };
                    break;
                case StudioStyleSection.Marks:
                    canvas = canvas with { MarkDefaults = StudioMarkDefaults.WithoutExtensionData(style.Canvas.MarkDefaults) };
                    break;
                case StudioStyleSection.Clicks:
                    overlays = overlays with
                    {
                        Clicks = overlays.Clicks with
                        {
                            Color = style.Clicks.Color,
                            Size = style.Clicks.Size,
                            StrokeWidth = style.Clicks.StrokeWidth,
                            Opacity = style.Clicks.Opacity,
                            Duration = style.Clicks.Duration,
                            Style = style.Clicks.Style,
                        },
                    };
                    break;
                case StudioStyleSection.Pointer:
                    overlays = overlays with { Cursor = WithPointerLook(overlays.Cursor, style.Pointer) };
                    break;
                case StudioStyleSection.Captions:
                    overlays = overlays with { Captions = WithCaptionLook(overlays.Captions, style.Captions) };
                    break;
            }

            applied.Add(section);
        }

        return new StudioStyleApplication(
            project with { Canvas = canvas, Screen = screen, Camera = camera, Overlays = overlays },
            applied,
            skipped);
    }

    /// <summary>The overlay drawn with the style's captions look. Whether captions are drawn stays as it is.</summary>
    internal static StudioCaptionOverlay WithCaptionLook(StudioCaptionOverlay overlay, StudioStyleCaptions captions) =>
        overlay with { Size = captions.Size, Position = captions.Position, Appearance = captions.Appearance };

    /// <summary>The pointer drawn with the style's pointer look. Whether the pointer is drawn stays as it is.</summary>
    internal static StudioCursorOverlay WithPointerLook(StudioCursorOverlay overlay, StudioStylePointer pointer) =>
        overlay with
        {
            Size = pointer.Size,
            Smoothing = pointer.Smoothing,
            HideWhenIdle = pointer.HideWhenIdle,
            IdleDelay = pointer.IdleDelay,
            ClickBounce = pointer.ClickBounce,
            ClickBounceStyle = pointer.ClickBounceStyle,
            ClickBounceAmount = pointer.ClickBounceAmount,
        };
}

/// <summary>The enumeration reading and writing a style file shares with project.json.</summary>
internal static class StudioStyleEnums
{
    public static readonly StudioCanvasAspectJsonConverter Aspect = new();
    public static readonly StudioBackgroundStyleJsonConverter Background = new();
    public static readonly StudioCameraShapeJsonConverter CameraShape = new();
    public static readonly StudioCameraCutoutJsonConverter CameraCutout = new();
    public static readonly StudioCaptionSizeJsonConverter CaptionSize = new();
    public static readonly StudioCaptionPositionJsonConverter CaptionPosition = new();
    public static readonly StudioCaptionAppearanceJsonConverter CaptionAppearance = new();
    public static readonly StudioClickStyleJsonConverter ClickStyle = new();
    public static readonly StudioClickBounceStyleJsonConverter ClickBounceStyle = new();
}
