using System.Text.Json;
using System.Text.Json.Serialization;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio;

/// <summary>
/// The colors the Annotate tools give a new annotation (<c>canvas.markDefaults</c> in project.json).
/// Only a value that is set replaces the tool's own look, and only when the annotation is added.
/// </summary>
public sealed record StudioMarkDefaults
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioArrowMarkDefaults? Arrow { get; init; }

    /// <summary>A line's color. Without it a line takes <see cref="Arrow"/>'s, as it did before lines had their own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioLineMarkDefaults? Line { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioShapeMarkDefaults? Shape { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioCalloutMarkDefaults? Callout { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioTextMarkDefaults? Text { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioPointerMarkDefaults? Pointer { get; init; }

    /// <summary>The seconds every new annotation but a redaction fades in over: 0 to 3, or null for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FadeIn { get; init; }

    /// <summary>The seconds every new annotation but a redaction fades out over: 0 to 3, or null for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FadeOut { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    /// <summary>
    /// The defaults to keep, or null when nothing is set. Colors become uppercase <c>#RRGGBB</c>, anything else is unset,
    /// opacities are clamped to 0 through 1, and fades to 0 through 3 with 0 unset.
    /// </summary>
    public static StudioMarkDefaults? Normalize(StudioMarkDefaults? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value with
        {
            Arrow = Normalize(value.Arrow),
            Line = Normalize(value.Line),
            Shape = Normalize(value.Shape),
            Callout = Normalize(value.Callout),
            Text = Normalize(value.Text),
            Pointer = Normalize(value.Pointer),
            FadeIn = NormalizeFade(value.FadeIn),
            FadeOut = NormalizeFade(value.FadeOut),
        };
        return normalized.Arrow is null && normalized.Line is null && normalized.Shape is null && normalized.Callout is null
            && normalized.Text is null && normalized.Pointer is null
            && normalized.FadeIn is null && normalized.FadeOut is null
            && normalized.ExtensionData.Count == 0
            ? null
            : normalized;
    }

    /// <summary>The same defaults without properties this version does not know, or null when nothing is left.</summary>
    public static StudioMarkDefaults? WithoutExtensionData(StudioMarkDefaults? value)
    {
        if (Normalize(value) is not { } normalized)
        {
            return null;
        }

        return Normalize(new StudioMarkDefaults
        {
            Arrow = normalized.Arrow is null ? null : normalized.Arrow with { ExtensionData = [] },
            Line = normalized.Line is null ? null : normalized.Line with { ExtensionData = [] },
            Shape = normalized.Shape is null ? null : normalized.Shape with { ExtensionData = [] },
            Callout = normalized.Callout is null ? null : normalized.Callout with { ExtensionData = [] },
            Text = normalized.Text is null ? null : normalized.Text with { ExtensionData = [] },
            Pointer = normalized.Pointer is null ? null : normalized.Pointer with { ExtensionData = [] },
            FadeIn = normalized.FadeIn,
            FadeOut = normalized.FadeOut,
        });
    }

    /// <summary>
    /// The colors and fades a new <paramref name="annotation"/> starts with. Redactions, emoji and lenses have no colors,
    /// a checkmark or cross only takes the shape color, and every kind but a redaction takes the fades.
    /// </summary>
    public StudioAnnotation ApplyTo(StudioAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var colored = ApplyColorsTo(annotation);
        double? fadeIn = NormalizeFade(FadeIn), fadeOut = NormalizeFade(FadeOut);
        return colored.Kind == StudioAnnotationKinds.Redact || (fadeIn is null && fadeOut is null)
            ? colored
            : colored with { FadeIn = fadeIn ?? colored.FadeIn, FadeOut = fadeOut ?? colored.FadeOut };
    }

    /// <summary>A fade as it is kept: clamped 0 to 3, and null for 0, a negative number or one that is not finite.</summary>
    public static double? NormalizeFade(double? value) =>
        value is { } number && double.IsFinite(number) && number > 0 ? Math.Min(number, StudioAnnotationFade.MaximumSeconds) : null;

    private StudioAnnotation ApplyColorsTo(StudioAnnotation annotation)
    {
        switch (annotation.Kind)
        {
            case StudioAnnotationKinds.Line when Line is { HasInk: true }:
                return ApplyInk(annotation, Line.Fill, Line.Style, Line.StrokeGradient);
            case StudioAnnotationKinds.Arrow or StudioAnnotationKinds.Line when Arrow is { } arrow:
                return ApplyInk(annotation, arrow.Fill, arrow.Style, arrow.StrokeGradient);
            case StudioAnnotationKinds.Pointer when Pointer is { } pointer:
                return annotation with { Fill = pointer.Fill ?? annotation.Fill, FillOpacity = pointer.FillOpacity ?? annotation.FillOpacity };
            case StudioAnnotationKinds.Callout when Callout is { } callout:
                return annotation with
                {
                    Fill = callout.Fill ?? annotation.Fill,
                    TextColor = callout.TextColor ?? annotation.TextColor,
                    CalloutShape = callout.CalloutShape ?? annotation.CalloutShape,
                };
            case StudioAnnotationKinds.Text when Text is { } text:
                return annotation with
                {
                    Fill = text.Fill ?? annotation.Fill,
                    TextColor = text.TextColor ?? annotation.TextColor,
                    FillOpacity = text.FillOpacity ?? annotation.FillOpacity,
                };
            case StudioAnnotationKinds.Checkmark or StudioAnnotationKinds.XMark when Shape is { } stroke:
                return ApplyInk(annotation, stroke.Fill, stroke.Style, stroke.StrokeGradient);
            default:
                return StudioAnnotationKinds.IsFillable(annotation.Kind) && Shape is { } shape
                    ? ApplyInk(annotation, shape.Fill, shape.Style, shape.StrokeGradient) with
                    {
                        ShapeFill = shape.ShapeFill ?? annotation.ShapeFill,
                        FillGradient = shape.FillGradient ?? (shape.ShapeFill is null ? annotation.FillGradient : null),
                        ShapeFillOpacity = shape.ShapeFillOpacity ?? annotation.ShapeFillOpacity,
                    }
                    : annotation;
        }
    }

    private static StudioAnnotation ApplyInk(StudioAnnotation annotation, string? fill, StrokeGradient? style, AnnotationGradient? custom) =>
        custom is not null ? annotation with { StrokeGradient = custom, Fill = fill ?? "", Style = style?.StudioStyle() ?? annotation.Style }
        : fill is not null ? annotation with { Fill = fill, StrokeGradient = null }
        : style is { } gradient ? annotation with { Fill = "", StrokeGradient = null, Style = gradient.StudioStyle() }
        : annotation;

    /// <summary>Uppercase <c>#RRGGBB</c> for a six-digit color in either case, or null for anything else, including a color with an alpha channel.</summary>
    public static string? NormalizeColor(string? value)
    {
        if (value is not { Length: 7 } || value[0] != '#')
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

        return value.ToUpperInvariant();
    }

    public static double? NormalizeOpacity(double? value) =>
        value is { } number && double.IsFinite(number) ? Math.Clamp(number, 0, 1) : null;

    private static StudioArrowMarkDefaults? Normalize(StudioArrowMarkDefaults? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value with { Fill = NormalizeColor(value.Fill) };
        return normalized.Fill is null && normalized.ExtensionData.Count == 0 && normalized.Style is null && normalized.StrokeGradient is null ? null : normalized;
    }

    private static StudioLineMarkDefaults? Normalize(StudioLineMarkDefaults? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value with { Fill = NormalizeColor(value.Fill) };
        return normalized.Fill is null && normalized.ExtensionData.Count == 0 && normalized.Style is null && normalized.StrokeGradient is null ? null : normalized;
    }

    private static StudioPointerMarkDefaults? Normalize(StudioPointerMarkDefaults? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value with { Fill = NormalizeColor(value.Fill), FillOpacity = NormalizeOpacity(value.FillOpacity) };
        return normalized.Fill is null && normalized.FillOpacity is null && normalized.ExtensionData.Count == 0 ? null : normalized;
    }

    private static StudioShapeMarkDefaults? Normalize(StudioShapeMarkDefaults? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value with
        {
            Fill = NormalizeColor(value.Fill),
            ShapeFill = NormalizeColor(value.ShapeFill),
            ShapeFillOpacity = NormalizeOpacity(value.ShapeFillOpacity),
        };
        return normalized.Fill is null && normalized.Style is null && normalized.ShapeFill is null && normalized.ShapeFillOpacity is null
            && normalized.StrokeGradient is null && normalized.FillGradient is null
            && normalized.ExtensionData.Count == 0
            ? null
            : normalized;
    }

    private static StudioCalloutMarkDefaults? Normalize(StudioCalloutMarkDefaults? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value with
        {
            Fill = NormalizeColor(value.Fill),
            TextColor = NormalizeColor(value.TextColor),
            CalloutShape = value.CalloutShape is { } shape && Enum.IsDefined(shape) ? shape : null,
        };
        return normalized.Fill is null && normalized.TextColor is null && normalized.CalloutShape is null && normalized.ExtensionData.Count == 0 ? null : normalized;
    }

    private static StudioTextMarkDefaults? Normalize(StudioTextMarkDefaults? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value with
        {
            Fill = NormalizeColor(value.Fill),
            TextColor = NormalizeColor(value.TextColor),
            FillOpacity = NormalizeOpacity(value.FillOpacity),
        };
        return normalized.Fill is null && normalized.TextColor is null && normalized.FillOpacity is null
            && normalized.ExtensionData.Count == 0
            ? null
            : normalized;
    }
}

public sealed record StudioArrowMarkDefaults
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnnotationGradient? StrokeGradient { get; init; }

    [JsonConverter(typeof(StudioMarkGradientJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StrokeGradient? Style { get; init; }

    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fill { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioLineMarkDefaults
{
    [JsonIgnore]
    public bool HasInk => StrokeGradient is not null || Fill is not null || Style is not null;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnnotationGradient? StrokeGradient { get; init; }

    [JsonConverter(typeof(StudioMarkGradientJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StrokeGradient? Style { get; init; }

    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fill { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioPointerMarkDefaults
{
    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fill { get; init; }

    [JsonConverter(typeof(StudioMarkOpacityJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FillOpacity { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioShapeMarkDefaults
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnnotationGradient? FillGradient { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnnotationGradient? StrokeGradient { get; init; }

    [JsonConverter(typeof(StudioMarkGradientJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StrokeGradient? Style { get; init; }

    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fill { get; init; }

    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShapeFill { get; init; }

    [JsonConverter(typeof(StudioMarkOpacityJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ShapeFillOpacity { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioCalloutMarkDefaults
{
    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fill { get; init; }

    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextColor { get; init; }

    /// <summary>The shape a new callout starts with. Unset keeps the rectangle.</summary>
    [JsonConverter(typeof(StudioMarkCalloutShapeJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioCalloutShape? CalloutShape { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioTextMarkDefaults
{
    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fill { get; init; }

    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextColor { get; init; }

    [JsonConverter(typeof(StudioMarkOpacityJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FillOpacity { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

/// <summary>A mark color is <c>#RRGGBB</c>. Anything else, a non-string included, reads as unset.</summary>
internal sealed class StudioMarkColorJsonConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return null;
        }

        return StudioMarkDefaults.NormalizeColor(reader.GetString());
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (StudioMarkDefaults.NormalizeColor(value) is { } color)
        {
            writer.WriteStringValue(color);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

internal sealed class StudioMarkGradientJsonConverter : JsonConverter<StrokeGradient?>
{
    public override StrokeGradient? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return StrokeGradients.Parse(reader.GetString());
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, StrokeGradient? value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value?.Name());
}

/// <summary>A callout shape default is "rectangle", "oval" or "thought". Anything else, a non-string included, reads as unset.</summary>
internal sealed class StudioMarkCalloutShapeJsonConverter : JsonConverter<StudioCalloutShape?>
{
    public override StudioCalloutShape? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return null;
        }

        return reader.GetString() switch
        {
            "rectangle" => StudioCalloutShape.Rectangle,
            "oval" => StudioCalloutShape.Oval,
            "thought" => StudioCalloutShape.Thought,
            _ => null,
        };
    }

    public override void Write(Utf8JsonWriter writer, StudioCalloutShape? value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case StudioCalloutShape.Rectangle:
                writer.WriteStringValue("rectangle");
                break;
            case StudioCalloutShape.Oval:
                writer.WriteStringValue("oval");
                break;
            case StudioCalloutShape.Thought:
                writer.WriteStringValue("thought");
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }
}

/// <summary>A mark opacity is a number clamped to 0 through 1. Anything else reads as unset.</summary>
internal sealed class StudioMarkOpacityJsonConverter : JsonConverter<double?>
{
    public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number)
        {
            reader.Skip();
            return null;
        }

        return reader.TryGetDouble(out var value) ? StudioMarkDefaults.NormalizeOpacity(value) : null;
    }

    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (StudioMarkDefaults.NormalizeOpacity(value) is { } opacity)
        {
            writer.WriteNumberValue(opacity);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
