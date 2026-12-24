using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;
using Windows.UI;

namespace TinyClips.Core.Editing;

/// <summary>Immutable RGB stops. Opacity belongs to the receiving stroke or fill, not the stops.</summary>
[JsonConverter(typeof(AnnotationGradientJsonConverter))]
public sealed record AnnotationGradient
{
    public string Start { get; }
    public string End { get; }
    public double? Angle { get; }

    public AnnotationGradient(string start, string end, double? angle = null)
    {
        Start = StudioMarkDefaults.NormalizeColor(start) ?? throw new ArgumentException("Expected #RRGGBB.", nameof(start));
        End = StudioMarkDefaults.NormalizeColor(end) ?? throw new ArgumentException("Expected #RRGGBB.", nameof(end));
        if (angle is not (null or >= 0 and <= 360)) throw new ArgumentOutOfRangeException(nameof(angle));
        Angle = angle;
    }

    public (Color Start, Color End) Stops()
    {
        ScreenshotStylePalette.TryParseColor(Start, true, out var start);
        ScreenshotStylePalette.TryParseColor(End, true, out var end);
        return (start, end);
    }

    /// <summary>Unrotated pixel coordinates. Auto follows the directed endpoints; an angle spans
    /// their bounding rectangle, widened about its center for horizontal, vertical or short strokes.</summary>
    public static (PointD Start, PointD End) Axis(PointD start, PointD end, double? angle, double strokeWidth = 0)
    {
        if (angle is not { } degrees) return (start, end);
        var width = Math.Max(Math.Abs(end.X - start.X), strokeWidth);
        var height = Math.Max(Math.Abs(end.Y - start.Y), strokeWidth);
        var left = (start.X + end.X - width) / 2;
        var top = (start.Y + end.Y - height) / 2;
        var axis = StudioRenderingMath.GradientEndpoints(width, height, degrees % 360);
        return (new(left + axis.StartX, top + axis.StartY), new(left + axis.EndX, top + axis.EndY));
    }

    public static (Vector2 Start, Vector2 End) VectorAxis(Vector2 start, Vector2 end, double? angle, double strokeWidth = 0)
    {
        var axis = Axis(new(start.X, start.Y), new(end.X, end.Y), angle, strokeWidth);
        return (new((float)axis.Start.X, (float)axis.Start.Y), new((float)axis.End.X, (float)axis.End.Y));
    }

    // On disk a damaged optional gradient must not make the project or style catalog unreadable.
    internal static AnnotationGradient? Read(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        string? Stop(string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? StudioMarkDefaults.NormalizeColor(value.GetString()) : null;
        if (Stop("start") is not { } start || Stop("end") is not { } end) return null;
        if (!element.TryGetProperty("angle", out var angle) || angle.ValueKind == JsonValueKind.Null) return new(start, end);
        return angle.ValueKind == JsonValueKind.Number && angle.TryGetDouble(out var degrees) && degrees is >= 0 and <= 360
            ? new(start, end, degrees) : null;
    }

    // Agent inputs are strict, even where the same object goes through a tolerant file reader later.
    internal static AnnotationGradient? ReadInput(JsonObject? fields, string name, string path, bool allowed,
        Func<string, Exception> invalid, bool canClear = false)
    {
        if (fields is null || !fields.TryGetPropertyValue(name, out var node)) return null;
        if (!allowed) throw invalid($"{path}.{name} is not used by this kind of mark.");
        if (node is null && canClear) return null;
        if (node is JsonObject obj && obj.All(p => p.Key is "start" or "end" or "angle")
            && Read(JsonSerializer.SerializeToElement(obj)) is { } gradient) return gradient;
        throw invalid($"{path}.{name} needs start and end colors like #RRGGBB and an optional angle from 0 to 360 degrees.");
    }
}

internal sealed class AnnotationGradientJsonConverter : JsonConverter<AnnotationGradient>
{
    public override AnnotationGradient? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        AnnotationGradient.Read(JsonElement.ParseValue(ref reader));

    public override void Write(Utf8JsonWriter writer, AnnotationGradient value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("start", value.Start);
        writer.WriteString("end", value.End);
        if (value.Angle is { } angle) writer.WriteNumber("angle", angle);
        writer.WriteEndObject();
    }
}
