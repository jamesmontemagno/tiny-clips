using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Windows.UI;

namespace TinyClips.Core.Editing;

/// <summary>A palette that is not valid. The message names the property.</summary>
public sealed class ScreenshotStylePaletteException(string message) : Exception(message);

/// <summary>
/// The palette an agent authors a screenshot style with (shared/automation/commands.json,
/// <c>screenshot.style.save</c>): the canvas and the paint of every mark, not the per-tool recipe.
/// <see cref="Expand"/> lays a palette over the built-in tool defaults the way New style in Settings
/// does, and <see cref="Project"/> reads the closest palette back from a saved style.
/// </summary>
public static class ScreenshotStylePalette
{
    private static readonly string[] CanvasKeys = ["backdrop", "primary", "secondary", "direction", "padding", "corners", "shadow", "frame"];
    private static readonly string[] MarksKeys = ["ink", "style", "strokeGradient", "fillGradient", "width", "fill", "outline", "outlineWidth", "numeral", "text", "image"];
    private static readonly string[] TextKeys = ["foreground", "boxFill", "boxBorder"];

    private static readonly (string Name, ExportFramePreset Preset)[] Frames =
    [
        ("original", ExportFramePreset.Original),
        ("square", ExportFramePreset.Square),
        ("landscape4x3", ExportFramePreset.LandscapeFourByThree),
        ("landscape16x9", ExportFramePreset.LandscapeSixteenByNine),
        ("portrait3x4", ExportFramePreset.PortraitThreeByFour),
        ("portrait9x16", ExportFramePreset.PortraitNineBySixteen),
    ];

    // The values of New style in Settings, which an omitted palette property keeps. A direction of 45
    // is the contract's default for a gradient.
    private static readonly Color DefaultPrimary = Color.FromArgb(255, 168, 219, 255);
    private static readonly Color DefaultSecondary = Color.FromArgb(255, 155, 131, 237);
    private static readonly Color DefaultInk = Color.FromArgb(255, 31, 81, 198);
    private static readonly Color DefaultFill = Color.FromArgb(32, 31, 81, 198);
    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);

    /// <summary>The style a palette with no properties makes.</summary>
    public static ScreenshotLookStyle Starter { get; } = Expand(new JsonObject());

    /// <exception cref="ScreenshotStylePaletteException">The palette has an unknown property or an invalid value.</exception>
    public static ScreenshotLookStyle Expand(JsonObject palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        RejectUnknown(palette, ["canvas", "marks"], "style");
        var canvas = ReadObject(palette, "canvas");
        var marks = ReadObject(palette, "marks");
        if (marks is not null)
        {
            RejectUnknown(marks, MarksKeys, "marks");
        }

        var text = marks is null ? null : ReadObject(marks, "text", "marks.text");
        if (text is not null)
        {
            RejectUnknown(text, TextKeys, "marks.text");
        }

        var image = marks is null ? null : ReadObject(marks, "image", "marks.image");
        if (image is not null)
        {
            RejectUnknown(image, ["opacity", "cornerRadius", "dropShadow"], "marks.image");
        }

        StrokeGradient? gradient = null;
        if (marks?.ContainsKey("style") == true)
        {
            var name = marks["style"] is JsonValue value && value.TryGetValue(out string? id) ? id : null;
            gradient = StrokeGradients.Parse(name)
                ?? throw new ScreenshotStylePaletteException("marks.style must be lagoon, berry or sunrise.");
        }

        AnnotationGradient? ReadGradient(string key) => AnnotationGradient.ReadInput(marks, key, "marks", true,
            message => new ScreenshotStylePaletteException(message));
        var strokeGradient = ReadGradient("strokeGradient");
        var fillGradient = ReadGradient("fillGradient");
        var fill = ReadNullableColor(marks, "fill", "marks.fill", fillGradient is null ? DefaultFill : null)
            ?? fillGradient?.Stops().Start ?? default;
        var look = new ScreenshotLookStyle(
            ExpandCanvas(canvas),
            ScreenshotLookTools.Default.WithPaint(new ScreenshotLookMarks(
                ReadColor(marks, "ink", "marks.ink", DefaultInk),
                ReadNumber(marks, "width", "marks.width", 7, 1, 40),
                fill,
                ReadColor(marks, "outline", "marks.outline", White),
                ReadNumber(marks, "outlineWidth", "marks.outlineWidth", 2, 0, 20),
                ReadColor(marks, "numeral", "marks.numeral", White),
                ReadNullableColor(text, "foreground", "marks.text.foreground", null),
                ReadNullableColor(text, "boxFill", "marks.text.boxFill", null),
                ReadNullableColor(text, "boxBorder", "marks.text.boxBorder", null))
            {
                Gradient = gradient, StrokeGradient = strokeGradient, FillGradient = fillGradient,
            }) with { Image = ReadImageAppearance(image, "marks.image") });
        if (!look.IsValid)
        {
            throw new ScreenshotStylePaletteException("The style has values outside the allowed ranges.");
        }

        return look;
    }

    /// <summary>The closest palette to a saved style. For a style tuned per tool this is not the whole recipe.</summary>
    public static JsonObject Project(ScreenshotLookStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        var canvas = style.Canvas;
        var canvasNode = new JsonObject { ["backdrop"] = canvas.Backdrop.ToString().ToLowerInvariant() };
        if (canvas.Backdrop is LookBackdrop.Solid or LookBackdrop.Gradient)
        {
            canvasNode["primary"] = Hex(canvas.Primary!.Value, withAlpha: false);
        }

        if (canvas.Backdrop == LookBackdrop.Gradient)
        {
            canvasNode["secondary"] = Hex(canvas.Secondary!.Value, withAlpha: false);
            canvasNode["direction"] = canvas.Direction;
        }

        canvasNode["padding"] = canvas.Padding;
        canvasNode["corners"] = canvas.Corners;
        canvasNode["shadow"] = canvas.Shadow;
        canvasNode["frame"] = Frames.First(frame => frame.Preset == canvas.Frame.Preset).Name;

        var tools = style.Tools;
        var arrow = tools.Strokes.Arrow;
        var fill = tools.Strokes.Rectangle.VisibleFill;
        // A box swatch is the palette's own when it was set on the callout: otherwise the box keeps its look.
        var box = tools.Labels.Rectangle.Box;
        var shadow = tools.Image.DropShadow;
        var marks = new JsonObject
        {
            ["ink"] = Hex(arrow.Ink),
            ["width"] = arrow.Width,
            ["fill"] = fill.A > 0 ? Hex(fill) : null,
            ["outline"] = Hex(arrow.Outline),
            ["outlineWidth"] = arrow.OutlineWidth,
            ["numeral"] = Hex(tools.Counter.Numeral),
            ["image"] = new JsonObject
            {
                ["opacity"] = tools.Image.Opacity,
                ["cornerRadius"] = tools.Image.CornerRadius,
                ["dropShadow"] = new JsonObject
                {
                    ["enabled"] = shadow.Enabled, ["blur"] = shadow.Blur, ["opacity"] = shadow.Opacity,
                    ["offsetX"] = shadow.OffsetX, ["offsetY"] = shadow.OffsetY,
                },
            },
            ["text"] = new JsonObject
            {
                ["foreground"] = tools.Labels.Plain.Foreground is { } foreground ? Hex(foreground) : null,
                ["boxFill"] = box.Overrides.HasFlag(TextStyleOverrides.Background) ? Hex(box.BackgroundColor) : null,
                ["boxBorder"] = box.Overrides.HasFlag(TextStyleOverrides.Border) ? Hex(box.BorderColor) : null,
            },
        };
        var rectangle = tools.Strokes.Rectangle;
        if (rectangle.Gradient is { } gradient) marks["style"] = gradient.Name();
        if (rectangle.StrokeGradient is { } strokeGradient) marks["strokeGradient"] = JsonSerializer.SerializeToNode(strokeGradient);
        if (rectangle.FillGradient is { } fillGradient)
        {
            marks["fillGradient"] = JsonSerializer.SerializeToNode(fillGradient);
            marks["fill"] = Hex(fill); // A transparent gradient is not an omitted (opaque) fill.
        }
        return new JsonObject { ["canvas"] = canvasNode, ["marks"] = marks };
    }

    /// <summary>Whether the style has per-tool settings a palette cannot express: expanding its own palette would change it.</summary>
    public static bool IsCustomized(ScreenshotLookStyle style) => Expand(Project(style)) != style;

    internal static ScreenshotImageAppearance ReadImageAppearance(JsonObject? image, string path)
    {
        var appearance = new ScreenshotImageAppearance();
        if (image is null) return appearance;
        appearance = appearance with
        {
            Opacity = ReadNumber(image, "opacity", $"{path}.opacity", appearance.Opacity, 0, 1),
            CornerRadius = ReadNumber(image, "cornerRadius", $"{path}.cornerRadius", appearance.CornerRadius, 0, 100),
        };
        var key = $"{path}.dropShadow";
        var shadow = ReadObject(image, "dropShadow", key);
        if (shadow is null) return appearance;

        RejectUnknown(shadow, ["enabled", "blur", "opacity", "offsetX", "offsetY"], key);
        var defaults = appearance.DropShadow;
        var enabled = defaults.Enabled;
        if (shadow.ContainsKey("enabled") && (shadow["enabled"] is not JsonValue flag || !flag.TryGetValue(out enabled)))
            throw Invalid($"{key}.enabled", "must be true or false");
        return appearance with
        {
            DropShadow = new ScreenshotImageShadow(enabled,
                ReadNumber(shadow, "blur", $"{key}.blur", defaults.Blur, 0, 100),
                ReadNumber(shadow, "opacity", $"{key}.opacity", defaults.Opacity, 0, 1),
                ReadNumber(shadow, "offsetX", $"{key}.offsetX", defaults.OffsetX, -100, 100),
                ReadNumber(shadow, "offsetY", $"{key}.offsetY", defaults.OffsetY, -100, 100)),
        };
    }

    private static ScreenshotLookCanvas ExpandCanvas(JsonObject? canvas)
    {
        if (canvas is not null)
        {
            RejectUnknown(canvas, CanvasKeys, "canvas");
        }

        var backdrop = LookBackdrop.Gradient;
        if (Has(canvas, "backdrop"))
        {
            backdrop = canvas!["backdrop"] is JsonValue { } value && value.TryGetValue(out string? name)
                ? name switch
                {
                    "none" => LookBackdrop.None,
                    "solid" => LookBackdrop.Solid,
                    "gradient" => LookBackdrop.Gradient,
                    "keep" => LookBackdrop.Keep,
                    _ => throw Invalid("canvas.backdrop", "must be none, solid, gradient or keep"),
                }
                : throw Invalid("canvas.backdrop", "must be none, solid, gradient or keep");
        }

        // An explicit solid or gradient needs its colors. With no backdrop the gradient takes the built-in colors.
        var explicitBackdrop = Has(canvas, "backdrop");
        Color? primary = null, secondary = null;
        double? direction = null;
        if (backdrop is LookBackdrop.Solid or LookBackdrop.Gradient)
        {
            primary = ReadColor(canvas, "primary", "canvas.primary", explicitBackdrop ? null : DefaultPrimary, opaque: true);
        }

        if (backdrop == LookBackdrop.Gradient)
        {
            secondary = ReadColor(canvas, "secondary", "canvas.secondary", explicitBackdrop ? null : DefaultSecondary, opaque: true);
            direction = ReadNumber(canvas, "direction", "canvas.direction", 45, 0, 360);
        }

        var preset = ExportFramePreset.Original;
        if (Has(canvas, "frame"))
        {
            var name = canvas!["frame"] is JsonValue frameValue && frameValue.TryGetValue(out string? frameName) ? frameName : null;
            var match = Frames.Where(frame => frame.Name == name).ToArray();
            if (match.Length == 0)
            {
                throw Invalid("canvas.frame", "must be original, square, landscape4x3, landscape16x9, portrait3x4 or portrait9x16");
            }

            preset = match[0].Preset;
        }

        return new ScreenshotLookCanvas(
            backdrop, primary, secondary, direction,
            ReadNumber(canvas, "padding", "canvas.padding", 52, 0, 160),
            ReadNumber(canvas, "corners", "canvas.corners", 22, 0, 60),
            ReadNumber(canvas, "shadow", "canvas.shadow", 14, 0, 40),
            LookFrame.Default with { Preset = preset });
    }

    private static bool Has(JsonObject? node, string key) => node is not null && node.ContainsKey(key);

    private static JsonObject? ReadObject(JsonObject node, string key, string? path = null) =>
        !node.ContainsKey(key) ? null
            : node[key] as JsonObject ?? throw Invalid(path ?? key, "must be an object");

    private static void RejectUnknown(JsonObject node, string[] allowed, string path)
    {
        foreach (var key in node.Select(item => item.Key))
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw Invalid(path, $"has no property {key}");
            }
        }
    }

    private static double ReadNumber(JsonObject? node, string key, string path, double fallback, double minimum, double maximum)
    {
        if (!Has(node, key))
        {
            return fallback;
        }

        if (node![key] is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)
            && number >= minimum && number <= maximum)
        {
            return number;
        }

        throw Invalid(path, $"must be a number from {minimum.ToString(CultureInfo.InvariantCulture)} to {maximum.ToString(CultureInfo.InvariantCulture)}");
    }

    private static Color ReadColor(JsonObject? node, string key, string path, Color? fallback, bool opaque = false)
    {
        if (!Has(node, key))
        {
            return fallback ?? throw Invalid(path, "is required");
        }

        return node![key] is JsonValue value && value.TryGetValue(out string? text) && TryParseColor(text, opaque, out var color)
            ? color
            : throw Invalid(path, opaque ? "must be #RRGGBB" : "must be #RRGGBB or #RRGGBBAA");
    }

    // Null stands for none.
    private static Color? ReadNullableColor(JsonObject? node, string key, string path, Color? fallback)
    {
        if (!Has(node, key))
        {
            return fallback;
        }

        return node![key] is null ? null : ReadColor(node, key, path, null);
    }

    internal static bool TryParseColor(string? text, bool opaque, out Color color)
    {
        color = default;
        if (text is not { Length: 7 or 9 } || text[0] != '#' || (opaque && text.Length != 7)
            || !uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            || text.Skip(1).Any(c => !Uri.IsHexDigit(c)))
        {
            return false;
        }

        color = text.Length == 7
            ? Windows.UI.Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value)
            : Windows.UI.Color.FromArgb((byte)value, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8));
        return true;
    }

    private static string Hex(Color color, bool withAlpha = true) => color.A == 255 || !withAlpha
        ? string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}")
        : string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}{color.A:X2}");

    private static ScreenshotStylePaletteException Invalid(string path, string problem) => new($"{path} {problem}.");
}
