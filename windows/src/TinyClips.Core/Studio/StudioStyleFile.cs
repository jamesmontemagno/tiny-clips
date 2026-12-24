using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio;

/// <summary>A style file that was read: the name and description it carries, and the style.</summary>
public sealed record StudioStyleFileContent(string Name, string? Description, StudioStyle Style);

/// <summary>A style file that cannot be used. <see cref="Field"/> names the value at fault, or is empty for the whole file.</summary>
public sealed class StudioStyleInvalidException(string field, string message, bool isNewerVersion = false) : Exception(message)
{
    public string Field { get; } = field;

    /// <summary>The file was made by a newer version of Tiny Clips.</summary>
    public bool IsNewerVersion { get; } = isNewerVersion;
}

/// <summary>
/// Reads and writes the portable Studio style file, <c>&lt;name&gt;.tinyclips-style.json</c>
/// (docs/studio-style-format.md).
/// </summary>
public static class StudioStyleFile
{
    public const string FormatName = "tinyclips-studio-style";
    public const int CurrentVersion = 1;
    public const string FileExtension = ".tinyclips-style.json";
    public const int MaxFileBytes = 1024 * 1024;
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 500;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions ConverterOptions = new();

    /// <summary>A file name for exporting a style, such as <c>Product docs.tinyclips-style.json</c>.</summary>
    public static string SuggestedFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var stem = string.Concat((name ?? string.Empty).Select(c => char.IsControl(c) || invalid.Contains(c) ? ' ' : c));
        stem = string.Join(' ', stem.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
        if (stem.Length > 80)
        {
            stem = stem[..80].TrimEnd();
        }

        return (stem.Length == 0 ? "Studio style" : stem) + FileExtension;
    }

    /// <summary>The problem with a trimmed style name, or null when it is usable: 1 to 100 characters on one line.</summary>
    public static string? NameProblem(string name)
    {
        if (name.Length == 0)
        {
            return "The name is required.";
        }

        if (name.Any(char.IsControl))
        {
            return "The name must be on one line.";
        }

        return Length(name) > MaxNameLength ? $"The name is longer than {MaxNameLength} characters." : null;
    }

    /// <exception cref="StudioStyleInvalidException">The text is not a usable style file.</exception>
    public static StudioStyleFileContent Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        json = json.TrimStart('\uFEFF');
        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
        {
            throw Invalid(string.Empty, "The style file is larger than 1 MB.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw Invalid(string.Empty, "The style file is not valid JSON: " + ex.Message);
        }

        using (document)
        {
            return Read(document.RootElement);
        }
    }

    /// <summary>The file text for a style. Anything a reader would not accept is an error, so the text always reads back.</summary>
    /// <exception cref="StudioStyleInvalidException">The name or description cannot be written.</exception>
    public static string Write(string name, string? description, StudioStyle style)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(style);
        name = name.Trim();
        if (NameProblem(name) is { } problem)
        {
            throw Invalid("name", problem);
        }

        description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (description is not null && Length(description) > MaxDescriptionLength)
        {
            throw Invalid("description", $"The description is longer than {MaxDescriptionLength} characters.");
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("format", FormatName);
            writer.WriteNumber("version", CurrentVersion);
            writer.WriteString("name", name);
            if (description is not null)
            {
                writer.WriteString("description", description);
            }

            WriteParts(writer, style);
            writer.WriteEndObject();
        }

        var json = Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
        _ = Read(json);
        return json;
    }

    /// <summary>The six parts of a style, as the catalog keeps them and as a style file holds them.</summary>
    internal static string WriteBody(StudioStyle style)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            WriteParts(writer, style);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Reads the parts of a style from <paramref name="root"/> with the rules of a style file, every value inside its range.</summary>
    internal static StudioStyle ReadParts(JsonElement root) => StudioStyleDraft.Normalize(new StudioStyle
    {
        Canvas = ReadCanvas(root),
        Screen = ReadScreen(root),
        Camera = ReadCamera(root),
        Clicks = ReadClicks(root),
        Pointer = ReadPointer(root),
        Captions = ReadCaptions(root),
    });

    /// <summary>Writes the six parts of <paramref name="style"/>, brought inside the ranges of a style file.</summary>
    internal static void WriteParts(Utf8JsonWriter writer, StudioStyle style)
    {
        style = StudioStyleDraft.Normalize(style);
        var canvas = style.Canvas;
        var background = canvas.Background;
        writer.WriteStartObject("canvas");
        WriteEnum(writer, "aspect", StudioStyleEnums.Aspect, canvas.Aspect);
        writer.WriteNumber("padding", canvas.Padding);
        writer.WriteStartObject("background");
        WriteEnum(writer, "style", StudioStyleEnums.Background, background.Style);
        writer.WriteString("primary", background.Primary);
        if (background.Secondary is null)
        {
            writer.WriteNull("secondary");
        }
        else
        {
            writer.WriteString("secondary", background.Secondary);
        }

        writer.WriteNumber("gradientDirectionDegrees", background.GradientDirectionDegrees);
        writer.WriteEndObject();
        if (canvas.MarkDefaults is { } marks)
        {
            WriteMarkDefaults(writer, marks);
        }

        writer.WriteEndObject();

        var screen = style.Screen;
        writer.WriteStartObject("screen");
        writer.WriteNumber("cornerRadius", screen.CornerRadius);
        writer.WriteNumber("shadow", screen.Shadow);
        writer.WriteEndObject();

        var camera = style.Camera;
        writer.WriteStartObject("camera");
        WriteEnum(writer, "shape", StudioStyleEnums.CameraShape, camera.Shape);
        writer.WriteNumber("cornerRadius", camera.CornerRadius);
        writer.WriteBoolean("mirror", camera.Mirror);
        writer.WriteNumber("borderWidth", camera.BorderWidth);
        writer.WriteString("borderColor", camera.BorderColor);
        writer.WriteNumber("shadow", camera.Shadow);
        WriteEnum(writer, "cutout", StudioStyleEnums.CameraCutout, camera.Cutout);
        writer.WriteEndObject();

        var clicks = style.Clicks;
        writer.WriteStartObject("clicks");
        writer.WriteString("color", clicks.Color);
        writer.WriteNumber("size", clicks.Size);
        writer.WriteNumber("strokeWidth", clicks.StrokeWidth);
        writer.WriteNumber("opacity", clicks.Opacity);
        writer.WriteNumber("duration", clicks.Duration);
        if (clicks.Style != StudioClickStyle.Ring)
        {
            WriteEnum(writer, "style", StudioStyleEnums.ClickStyle, clicks.Style);
        }

        writer.WriteEndObject();

        // Unlike clicks.style, every pointer value is written, the defaults too.
        var pointer = style.Pointer;
        writer.WriteStartObject("pointer");
        writer.WriteNumber("size", pointer.Size);
        writer.WriteNumber("smoothing", pointer.Smoothing);
        writer.WriteBoolean("hideWhenIdle", pointer.HideWhenIdle);
        writer.WriteNumber("idleDelay", pointer.IdleDelay);
        writer.WriteBoolean("clickBounce", pointer.ClickBounce);
        WriteEnum(writer, "clickBounceStyle", StudioStyleEnums.ClickBounceStyle, pointer.ClickBounceStyle);
        writer.WriteNumber("clickBounceAmount", pointer.ClickBounceAmount);
        writer.WriteEndObject();

        var captions = style.Captions;
        writer.WriteStartObject("captions");
        WriteEnum(writer, "size", StudioStyleEnums.CaptionSize, captions.Size);
        WriteEnum(writer, "position", StudioStyleEnums.CaptionPosition, captions.Position);
        WriteEnum(writer, "appearance", StudioStyleEnums.CaptionAppearance, captions.Appearance);
        writer.WriteEndObject();
    }

    private static StudioStyleFileContent Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(string.Empty, "The style file must be a JSON object.");
        }

        if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != FormatName)
        {
            throw Invalid("format", $"This file is not a Tiny Clips Studio style: its format is missing or is not {FormatName}.");
        }

        if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt64(out var versionNumber) || versionNumber < 1)
        {
            throw Invalid("version", "The style version is missing or invalid.");
        }

        if (versionNumber > CurrentVersion)
        {
            throw new StudioStyleInvalidException("version", "This style was made by a newer version of Tiny Clips.", isNewerVersion: true);
        }

        if (!root.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
        {
            throw Invalid("name", "The name is required.");
        }

        var name = nameElement.GetString()!.Trim();
        if (NameProblem(name) is { } problem)
        {
            throw Invalid("name", problem);
        }

        string? description = null;
        if (Present(root, "description", out var descriptionElement))
        {
            if (descriptionElement.ValueKind != JsonValueKind.String)
            {
                throw Invalid("description", "The description must be text.");
            }

            description = descriptionElement.GetString()!.Trim();
            if (Length(description) > MaxDescriptionLength)
            {
                throw Invalid("description", $"The description is longer than {MaxDescriptionLength} characters.");
            }

            if (description.Length == 0)
            {
                description = null;
            }
        }

        return new StudioStyleFileContent(name, description, ReadParts(root));
    }

    private static StudioStyleCanvas ReadCanvas(JsonElement root)
    {
        var defaults = StudioStyleDefaults.Canvas;
        var canvas = Part(root, "canvas");
        var background = canvas is { } c ? Part(c, "background", "canvas.background") : null;
        var backgroundDefaults = defaults.Background;
        var backgroundStyle = background is { } b
            ? ReadEnum(b, "style", "canvas.background.style", StudioStyleEnums.Background, backgroundDefaults.Style)
            : backgroundDefaults.Style;
        var primary = background is { } p
            ? ReadColor(p, "primary", "canvas.background.primary", backgroundDefaults.Primary)
            : backgroundDefaults.Primary;
        var secondary = backgroundDefaults.Secondary;
        if (background is { } s && s.TryGetProperty("secondary", out var secondaryElement))
        {
            secondary = secondaryElement.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => StudioStyleColor.Normalize(secondaryElement.GetString()) ?? backgroundDefaults.Secondary,
                _ => throw Invalid("canvas.background.secondary", "canvas.background.secondary must be a color or null."),
            };
        }

        // The image is a file of one project, so a style keeps the colors under it.
        if (backgroundStyle == StudioBackgroundStyle.Image)
        {
            backgroundStyle = secondary is null ? StudioBackgroundStyle.Solid : StudioBackgroundStyle.Gradient;
        }

        return new StudioStyleCanvas
        {
            Aspect = canvas is { } a ? ReadEnum(a, "aspect", "canvas.aspect", StudioStyleEnums.Aspect, defaults.Aspect) : defaults.Aspect,
            Padding = canvas is { } pad ? ReadNumber(pad, "padding", "canvas.padding", defaults.Padding) : defaults.Padding,
            Background = new StudioStyleBackground
            {
                Style = backgroundStyle,
                Primary = primary,
                Secondary = secondary,
                GradientDirectionDegrees = background is { } d
                    ? ReadNumber(d, "gradientDirectionDegrees", "canvas.background.gradientDirectionDegrees", backgroundDefaults.GradientDirectionDegrees)
                    : backgroundDefaults.GradientDirectionDegrees,
            },
            MarkDefaults = canvas is { } m ? ReadMarkDefaults(m) : null,
        };
    }

    private static StudioStyleScreen ReadScreen(JsonElement root)
    {
        var defaults = StudioStyleDefaults.Screen;
        return Part(root, "screen") is not { } screen
            ? new StudioStyleScreen()
            : new StudioStyleScreen
            {
                CornerRadius = ReadNumber(screen, "cornerRadius", "screen.cornerRadius", defaults.CornerRadius),
                Shadow = ReadNumber(screen, "shadow", "screen.shadow", defaults.Shadow),
            };
    }

    private static StudioStyleCamera ReadCamera(JsonElement root)
    {
        var defaults = StudioStyleDefaults.Camera;
        return Part(root, "camera") is not { } camera
            ? new StudioStyleCamera()
            : new StudioStyleCamera
            {
                Shape = ReadEnum(camera, "shape", "camera.shape", StudioStyleEnums.CameraShape, defaults.Shape),
                CornerRadius = ReadNumber(camera, "cornerRadius", "camera.cornerRadius", defaults.CornerRadius),
                Mirror = ReadBool(camera, "mirror", "camera.mirror", defaults.Mirror),
                BorderWidth = ReadNumber(camera, "borderWidth", "camera.borderWidth", defaults.BorderWidth),
                BorderColor = ReadColor(camera, "borderColor", "camera.borderColor", defaults.BorderColor),
                Shadow = ReadNumber(camera, "shadow", "camera.shadow", defaults.Shadow),
                Cutout = ReadEnum(camera, "cutout", "camera.cutout", StudioStyleEnums.CameraCutout, defaults.Cutout),
            };
    }

    private static StudioStyleClicks ReadClicks(JsonElement root)
    {
        var defaults = StudioStyleDefaults.Clicks;
        return Part(root, "clicks") is not { } clicks
            ? new StudioStyleClicks()
            : new StudioStyleClicks
            {
                Color = ReadColor(clicks, "color", "clicks.color", defaults.Color),
                Size = ReadNumber(clicks, "size", "clicks.size", defaults.Size),
                StrokeWidth = ReadNumber(clicks, "strokeWidth", "clicks.strokeWidth", defaults.StrokeWidth),
                Opacity = ReadNumber(clicks, "opacity", "clicks.opacity", defaults.Opacity),
                Duration = ReadNumber(clicks, "duration", "clicks.duration", defaults.Duration),
                Style = ReadEnum(clicks, "style", "clicks.style", StudioStyleEnums.ClickStyle, defaults.Style),
            };
    }

    private static StudioStylePointer ReadPointer(JsonElement root)
    {
        var defaults = new StudioStylePointer();
        return Part(root, "pointer") is not { } pointer
            ? defaults
            : new StudioStylePointer
            {
                Size = ReadNumber(pointer, "size", "pointer.size", defaults.Size),
                Smoothing = ReadNumber(pointer, "smoothing", "pointer.smoothing", defaults.Smoothing),
                HideWhenIdle = ReadBool(pointer, "hideWhenIdle", "pointer.hideWhenIdle", defaults.HideWhenIdle),
                IdleDelay = ReadNumber(pointer, "idleDelay", "pointer.idleDelay", defaults.IdleDelay),
                ClickBounce = ReadBool(pointer, "clickBounce", "pointer.clickBounce", defaults.ClickBounce),
                ClickBounceStyle = ReadEnum(pointer, "clickBounceStyle", "pointer.clickBounceStyle", StudioStyleEnums.ClickBounceStyle, defaults.ClickBounceStyle),
                ClickBounceAmount = ReadNumber(pointer, "clickBounceAmount", "pointer.clickBounceAmount", defaults.ClickBounceAmount),
            };
    }

    private static StudioStyleCaptions ReadCaptions(JsonElement root)
    {
        var defaults = StudioStyleDefaults.Captions;
        return Part(root, "captions") is not { } captions
            ? new StudioStyleCaptions()
            : new StudioStyleCaptions
            {
                Size = ReadEnum(captions, "size", "captions.size", StudioStyleEnums.CaptionSize, defaults.Size),
                Position = ReadEnum(captions, "position", "captions.position", StudioStyleEnums.CaptionPosition, defaults.Position),
                Appearance = ReadEnum(captions, "appearance", "captions.appearance", StudioStyleEnums.CaptionAppearance, defaults.Appearance),
            };
    }

    private static StudioMarkDefaults? ReadMarkDefaults(JsonElement canvas)
    {
        if (MarkPart(canvas, "markDefaults") is not { } marks)
        {
            return null;
        }

        var arrow = MarkPart(marks, "arrow");
        var line = MarkPart(marks, "line");
        var shape = MarkPart(marks, "shape");
        var callout = MarkPart(marks, "callout");
        var text = MarkPart(marks, "text");
        var pointer = MarkPart(marks, "pointer");
        return StudioMarkDefaults.Normalize(new StudioMarkDefaults
        {
            Arrow = arrow is { } a ? new StudioArrowMarkDefaults { Fill = MarkColor(a, "fill"), Style = MarkGradient(a), StrokeGradient = MarkPaint(a, "strokeGradient") } : null,
            Line = line is { } l ? new StudioLineMarkDefaults { Fill = MarkColor(l, "fill"), Style = MarkGradient(l), StrokeGradient = MarkPaint(l, "strokeGradient") } : null,
            Shape = shape is { } s
                ? new StudioShapeMarkDefaults
                {
                    Fill = MarkColor(s, "fill"), Style = MarkGradient(s), StrokeGradient = MarkPaint(s, "strokeGradient"),
                    ShapeFill = MarkColor(s, "shapeFill"),
                    FillGradient = MarkPaint(s, "fillGradient"),
                    ShapeFillOpacity = MarkOpacity(s, "shapeFillOpacity"),
                }
                : null,
            Callout = callout is { } c
                ? new StudioCalloutMarkDefaults { Fill = MarkColor(c, "fill"), TextColor = MarkColor(c, "textColor"), CalloutShape = MarkCalloutShape(c) }
                : null,
            Text = text is { } t
                ? new StudioTextMarkDefaults
                {
                    Fill = MarkColor(t, "fill"),
                    TextColor = MarkColor(t, "textColor"),
                    FillOpacity = MarkOpacity(t, "fillOpacity"),
                }
                : null,
            Pointer = pointer is { } p
                ? new StudioPointerMarkDefaults { Fill = MarkColor(p, "fill"), FillOpacity = MarkOpacity(p, "fillOpacity") }
                : null,
            FadeIn = MarkFade(marks, "fadeIn"),
            FadeOut = MarkFade(marks, "fadeOut"),
        });
    }

    private static JsonElement? MarkPart(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Object
                ? value
                : null;

    private static AnnotationGradient? MarkPaint(JsonElement mark, string name) =>
        mark.TryGetProperty(name, out var value) ? AnnotationGradient.Read(value) : null;

    private static void WritePaint(Utf8JsonWriter writer, string name, AnnotationGradient? gradient)
    {
        if (gradient is null) return;
        writer.WritePropertyName(name);
        JsonSerializer.Serialize(writer, gradient);
    }

    private static void WriteMarkDefaults(Utf8JsonWriter writer, StudioMarkDefaults marks)
    {
        writer.WriteStartObject("markDefaults");
        if (marks.Arrow is { } arrow)
        {
            writer.WriteStartObject("arrow");
            WriteOptionalString(writer, "fill", arrow.Fill);
            WriteOptionalString(writer, "style", arrow.Style?.Name());
            WritePaint(writer, "strokeGradient", arrow.StrokeGradient);
            writer.WriteEndObject();
        }

        if (marks.Line is { } line)
        {
            writer.WriteStartObject("line");
            WriteOptionalString(writer, "fill", line.Fill);
            WriteOptionalString(writer, "style", line.Style?.Name());
            WritePaint(writer, "strokeGradient", line.StrokeGradient);
            writer.WriteEndObject();
        }

        if (marks.Shape is { } shape)
        {
            writer.WriteStartObject("shape");
            WriteOptionalString(writer, "fill", shape.Fill);
            WriteOptionalString(writer, "style", shape.Style?.Name());
            WritePaint(writer, "strokeGradient", shape.StrokeGradient);
            WriteOptionalString(writer, "shapeFill", shape.ShapeFill);
            WritePaint(writer, "fillGradient", shape.FillGradient);
            WriteOptionalNumber(writer, "shapeFillOpacity", shape.ShapeFillOpacity);
            writer.WriteEndObject();
        }

        if (marks.Callout is { } callout)
        {
            writer.WriteStartObject("callout");
            WriteOptionalString(writer, "fill", callout.Fill);
            WriteOptionalString(writer, "textColor", callout.TextColor);
            WriteOptionalString(writer, "calloutShape", callout.CalloutShape switch
            {
                StudioCalloutShape.Rectangle => "rectangle",
                StudioCalloutShape.Oval => "oval",
                StudioCalloutShape.Thought => "thought",
                _ => null,
            });
            writer.WriteEndObject();
        }

        if (marks.Text is { } text)
        {
            writer.WriteStartObject("text");
            WriteOptionalString(writer, "fill", text.Fill);
            WriteOptionalString(writer, "textColor", text.TextColor);
            WriteOptionalNumber(writer, "fillOpacity", text.FillOpacity);
            writer.WriteEndObject();
        }

        if (marks.Pointer is { } pointer)
        {
            writer.WriteStartObject("pointer");
            WriteOptionalString(writer, "fill", pointer.Fill);
            WriteOptionalNumber(writer, "fillOpacity", pointer.FillOpacity);
            writer.WriteEndObject();
        }

        WriteOptionalNumber(writer, "fadeIn", StudioMarkDefaults.NormalizeFade(marks.FadeIn));
        WriteOptionalNumber(writer, "fadeOut", StudioMarkDefaults.NormalizeFade(marks.FadeOut));
        writer.WriteEndObject();
    }

    private static StudioCalloutShape? MarkCalloutShape(JsonElement element) =>
        Present(element, "calloutShape", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() switch
            {
                "rectangle" => StudioCalloutShape.Rectangle,
                "oval" => StudioCalloutShape.Oval,
                "thought" => StudioCalloutShape.Thought,
                _ => null,
            }
            : null;

    private static StrokeGradient? MarkGradient(JsonElement element) =>
        Present(element, "style", out var value) && value.ValueKind == JsonValueKind.String
            ? StrokeGradients.Parse(value.GetString())
            : null;

    private static string? MarkColor(JsonElement element, string name) =>
        Present(element, name, out var value) && value.ValueKind == JsonValueKind.String
            ? StudioMarkDefaults.NormalizeColor(value.GetString())
            : null;

    private static double? MarkOpacity(JsonElement element, string name) =>
        Present(element, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? StudioMarkDefaults.NormalizeOpacity(number)
            : null;

    private static double? MarkFade(JsonElement element, string name) =>
        Present(element, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? StudioMarkDefaults.NormalizeFade(number)
            : null;

    private static JsonElement? Part(JsonElement parent, string name, string? path = null)
    {
        if (!Present(parent, name, out var value))
        {
            return null;
        }

        path ??= name;
        return value.ValueKind == JsonValueKind.Object ? value : throw Invalid(path, $"{path} must be an object.");
    }

    private static double ReadNumber(JsonElement parent, string name, string path, double fallback)
    {
        if (!Present(parent, name, out var value))
        {
            return fallback;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)
            ? number
            : throw Invalid(path, $"{path} must be a number.");
    }

    private static bool ReadBool(JsonElement parent, string name, string path, bool fallback)
    {
        if (!Present(parent, name, out var value))
        {
            return fallback;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid(path, $"{path} must be true or false."),
        };
    }

    private static string ReadColor(JsonElement parent, string name, string path, string fallback)
    {
        if (!Present(parent, name, out var value))
        {
            return fallback;
        }

        return value.ValueKind == JsonValueKind.String
            ? StudioStyleColor.Normalize(value.GetString()) ?? fallback
            : throw Invalid(path, $"{path} must be a color.");
    }

    private static TEnum ReadEnum<TEnum>(JsonElement parent, string name, string path, StudioEnumJsonConverter<TEnum> converter, TEnum fallback)
        where TEnum : struct, Enum
    {
        if (!Present(parent, name, out var value))
        {
            return fallback;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw Invalid(path, $"{path} must be text.");
        }

        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(value.GetRawText()));
        reader.Read();
        return converter.Read(ref reader, typeof(TEnum), ConverterOptions);
    }

    private static void WriteEnum<TEnum>(Utf8JsonWriter writer, string name, StudioEnumJsonConverter<TEnum> converter, TEnum value)
        where TEnum : struct, Enum
    {
        writer.WritePropertyName(name);
        converter.Write(writer, value, ConverterOptions);
    }

    private static void WriteOptionalString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteOptionalNumber(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
    }

    private static bool Present(JsonElement element, string name, out JsonElement value) =>
        element.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;

    private static int Length(string value) => new StringInfo(value).LengthInTextElements;

    private static StudioStyleInvalidException Invalid(string field, string message) => new(field, message);
}
