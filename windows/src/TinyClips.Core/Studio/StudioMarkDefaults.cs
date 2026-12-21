using System.Text.Json;
using System.Text.Json.Serialization;

namespace TinyClips.Core.Studio;

/// <summary>
/// The colors the Annotate tools give a new annotation (<c>canvas.markDefaults</c> in project.json).
/// Only a value that is set replaces the tool's own look, and only when the annotation is added.
/// </summary>
public sealed record StudioMarkDefaults
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioArrowMarkDefaults? Arrow { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioShapeMarkDefaults? Shape { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioCalloutMarkDefaults? Callout { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StudioTextMarkDefaults? Text { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];

    /// <summary>The defaults to keep, or null when nothing is set. Colors become uppercase <c>#RRGGBB</c>, anything else is unset, and opacities are clamped to 0 through 1.</summary>
    public static StudioMarkDefaults? Normalize(StudioMarkDefaults? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value with
        {
            Arrow = Normalize(value.Arrow),
            Shape = Normalize(value.Shape),
            Callout = Normalize(value.Callout),
            Text = Normalize(value.Text),
        };
        return normalized.Arrow is null && normalized.Shape is null && normalized.Callout is null && normalized.Text is null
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
            Shape = normalized.Shape is null ? null : normalized.Shape with { ExtensionData = [] },
            Callout = normalized.Callout is null ? null : normalized.Callout with { ExtensionData = [] },
            Text = normalized.Text is null ? null : normalized.Text with { ExtensionData = [] },
        });
    }

    /// <summary>The colors a new <paramref name="annotation"/> starts with. Redactions, emoji and lenses have none, and a checkmark or cross only takes the shape color.</summary>
    public StudioAnnotation ApplyTo(StudioAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        switch (annotation.Kind)
        {
            case StudioAnnotationKinds.Arrow or StudioAnnotationKinds.Line when Arrow is { } arrow:
                return annotation with { Fill = arrow.Fill ?? annotation.Fill };
            case StudioAnnotationKinds.Callout when Callout is { } callout:
                return annotation with { Fill = callout.Fill ?? annotation.Fill, TextColor = callout.TextColor ?? annotation.TextColor };
            case StudioAnnotationKinds.Text when Text is { } text:
                return annotation with
                {
                    Fill = text.Fill ?? annotation.Fill,
                    TextColor = text.TextColor ?? annotation.TextColor,
                    FillOpacity = text.FillOpacity ?? annotation.FillOpacity,
                };
            case StudioAnnotationKinds.Checkmark or StudioAnnotationKinds.XMark when Shape is { } stroke:
                return annotation with { Fill = stroke.Fill ?? annotation.Fill };
            default:
                return StudioAnnotationKinds.IsFillable(annotation.Kind) && Shape is { } shape
                    ? annotation with
                    {
                        Fill = shape.Fill ?? annotation.Fill,
                        ShapeFill = shape.ShapeFill ?? annotation.ShapeFill,
                        ShapeFillOpacity = shape.ShapeFillOpacity ?? annotation.ShapeFillOpacity,
                    }
                    : annotation;
        }
    }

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
        return normalized.Fill is null && normalized.ExtensionData.Count == 0 ? null : normalized;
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
        return normalized.Fill is null && normalized.ShapeFill is null && normalized.ShapeFillOpacity is null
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

        var normalized = value with { Fill = NormalizeColor(value.Fill), TextColor = NormalizeColor(value.TextColor) };
        return normalized.Fill is null && normalized.TextColor is null && normalized.ExtensionData.Count == 0 ? null : normalized;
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
    [JsonConverter(typeof(StudioMarkColorJsonConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fill { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
}

public sealed record StudioShapeMarkDefaults
{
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
