using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.Core.Automation;

/// <summary>
/// Converts <c>editor.annotate</c> annotation objects into editor annotations in source-image
/// pixels. Every malformed or out-of-bounds input is rejected with <c>invalid_params</c>; only shape
/// options (star points and pointiness, polygon sides, rectangle corner radius) clamp to their shared ranges.
/// </summary>
public static class AutomationAnnotationParser
{
    public const int MaximumAnnotations = 500;
    public const int MaximumTextLength = 2000;
    public const int MaximumPoints = 10_000;
    public const double MaximumLineWidth = 200;
    public const double MaximumFontSize = 1000;

    public const double DefaultLineWidth = 6;
    public const double DefaultFontSize = 28;
    public static readonly Color DefaultColor = Color.FromArgb(255, 255, 0, 0);
    public static readonly Color DefaultNumberTextColor = Color.FromArgb(255, 255, 255, 255);

    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
    {
        "type", "bounds", "points", "text", "color", "textColor", "fillColor", "lineWidth",
        "fontSize", "redactionLevel", "redactionStyle", "emoji", "pointerStyle", "opacity", "shadow",
        "pointerWidth", "cornerRadius", "padding", "calloutShape", "zoom", "glassOptics",
        "starPoints", "starInnerRatio", "polygonSides", "style", "strokeGradient", "fillGradient",
        "spotlightShape", "spotlightColor", "spotlightOpacity", "spotlightIncludeBackground",
    };

    private static readonly string[] SpotlightKeys =
        ["spotlightShape", "spotlightColor", "spotlightOpacity", "spotlightIncludeBackground"];

    private static readonly string[] RectKeys = ["x", "y", "width", "height"];
    private static readonly string[] PointKeys = ["x", "y"];
    private static readonly string[] ImageKeys = ["type", "bounds", "imagePath", "rotationDegrees", "opacity", "cornerRadius", "dropShadow"];

    /// <summary>Checks shape only (types, enums, colors, counts) before the image is decoded.</summary>
    public static void ValidateStructure(JsonNode? annotations) => ParseCore(annotations, null);

    /// <summary>Parses and validates annotations against the source image size.</summary>
    public static IReadOnlyList<ScreenshotAnnotation> Parse(JsonNode? annotations, int imageWidth, int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(imageWidth), "Image size must be positive.");
        }

        return ParseCore(annotations, (imageWidth, imageHeight));
    }

    /// <summary>Resolve image paths only after all marks fit. Each distinct overlay is decoded once per request.</summary>
    public static IReadOnlyList<ScreenshotAnnotation> ParseWithImages(JsonArray items, int imageWidth, int imageHeight,
        IEnumerable<string> folders, IEnumerable<string> recentPaths, int deviceLimit, CancellationToken token)
    {
        var annotations = Parse(items, imageWidth, imageHeight);
        var cache = new Dictionary<string, ScreenshotBackgroundPixels>(StringComparer.OrdinalIgnoreCase);
        var remaining = ScreenshotBackgroundDecoder.MaximumPixels;
        for (var i = 0; i < annotations.Count; ++i)
        {
            if (annotations[i].Tool != EditTool.Image) continue;
            token.ThrowIfCancellationRequested();
            var path = items[i]!["imagePath"]!.GetValue<string>();
            try
            {
                var resolved = AutomationStudioAnnotationMedia.ResolvePath(path, StudioOverlaySourceKind.Image, folders, recentPaths);
                if (!cache.TryGetValue(resolved, out var pixels))
                {
                    // Hold a read-only handle through the size check and decode so the file cannot be replaced.
                    using var file = File.OpenRead(resolved);
                    if (file.Length is <= 0 or > StudioAnnotationImageImporter.MaximumFileBytes)
                        throw Invalid($"annotations[{i}].imagePath must be a nonempty image up to 128 MiB.");
                    ScreenshotBackgroundDecoder.RejectAnimatedPng(file, token, requireEnd: true);
                    var (width, height) = ScreenshotBackgroundDecoder.ReadDimensions(resolved, token);
                    remaining -= (long)width * height;
                    if (remaining < 0) throw Invalid("Image annotations can use up to 32 megapixels in total.");
                    pixels = ScreenshotBackgroundDecoder.Decode(resolved, token, deviceLimit);
                    cache.Add(resolved, pixels);
                }
                annotations[i].ImagePixels = pixels;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw Invalid($"annotations[{i}].imagePath must be a readable still PNG, JPEG or WebP supported by this device.");
            }
        }
        return annotations;
    }

    public static bool TryParseColor(string? value, out Color color)
    {
        color = default;
        if (value is null || value.Length is not (7 or 9) || value[0] != '#')
        {
            return false;
        }

        if (!uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var raw))
        {
            return false;
        }

        if (value.Length == 7)
        {
            color = Color.FromArgb(255, (byte)(raw >> 16), (byte)(raw >> 8), (byte)raw);
        }
        else
        {
            color = Color.FromArgb((byte)(raw >> 24), (byte)(raw >> 16), (byte)(raw >> 8), (byte)raw);
        }

        return true;
    }

    private static IReadOnlyList<ScreenshotAnnotation> ParseCore(JsonNode? node, (int Width, int Height)? image)
    {
        if (node is not JsonArray array)
        {
            throw Invalid("annotations must be an array.");
        }

        if (array.Count == 0)
        {
            throw Invalid("annotations must contain at least one annotation.");
        }

        if (array.Count > MaximumAnnotations)
        {
            throw Invalid($"annotations can contain at most {MaximumAnnotations} items.");
        }

        var result = new List<ScreenshotAnnotation>(array.Count);
        var nextNumber = 1;
        for (var i = 0; i < array.Count; i++)
        {
            result.Add(ParseOne(array[i], $"annotations[{i}]", image, ref nextNumber));
        }

        if (result.Count(a => a.Tool == EditTool.Spotlight) > 1)
        {
            throw Invalid("annotations can contain at most one spotlight.");
        }

        return result;
    }

    private static ScreenshotAnnotation ParseOne(JsonNode? node, string path, (int Width, int Height)? image, ref int nextNumber)
    {
        if (node is not JsonObject obj)
        {
            throw Invalid($"{path} must be an object.");
        }

        var typeName = RequiredString(obj, "type", path);
        if (typeName == "image")
        {
            foreach (var (key, value) in obj)
            {
                if (!ImageKeys.Contains(key, StringComparer.Ordinal)) throw Invalid($"{path}.{key} is not used by image.");
                if (value is null) throw Invalid($"{path}.{key} cannot be null.");
            }
            if (string.IsNullOrWhiteSpace(RequiredString(obj, "imagePath", path)))
                throw Invalid($"{path}.imagePath is required.");
            var placement = ParseBounds(obj["bounds"], $"{path}.bounds");
            if (placement.Width <= 0 || placement.Height <= 0)
                throw Invalid($"{path}.bounds must have positive width and height.");
            if (image is { } canvas) EnsureInside(placement, canvas, $"{path}.bounds");
            try
            {
                return new ScreenshotAnnotation
                {
                    Tool = EditTool.Image,
                    Bounds = placement,
                    Thickness = 0,
                    Rotation = OptionalNumber(obj, "rotationDegrees", path, -180, 180) ?? 0,
                    ImageAppearance = ScreenshotStylePalette.ReadImageAppearance(obj, path),
                };
            }
            catch (ScreenshotStylePaletteException ex)
            {
                throw Invalid(ex.Message);
            }
        }

        foreach (var (key, _) in obj)
        {
            if (!AllowedKeys.Contains(key))
            {
                throw Invalid($"{path} has an unknown property {key}.");
            }
        }

        var tool = typeName switch
        {
            "rectangle" => EditTool.Rectangle,
            "ellipse" => EditTool.Ellipse,
            "arrow" => EditTool.Arrow,
            "line" => EditTool.Line,
            "pen" => EditTool.Pen,
            "text" => EditTool.Text,
            "callout" => EditTool.Callout,
            "number" => EditTool.Counter,
            "emoji" => EditTool.Emoji,
            "redact" => EditTool.Redact,
            "pointer" => EditTool.Pointer,
            "magnify" => EditTool.Magnify,
            "spotlight" => EditTool.Spotlight,
            "star" or "triangle" or "diamond" or "polygon" or "heart" or "checkmark" or "xmark" => EditTool.Shape,
            _ => throw Invalid($"{path}.type must be one of rectangle, ellipse, star, triangle, diamond, polygon, heart, checkmark, xmark, arrow, line, pen, text, callout, number, emoji, image, redact, pointer, magnify, spotlight."),
        };
        ShapeGeometry.TryParseSettingId(typeName, out var shapeKind);
        var isStar = tool == EditTool.Shape && shapeKind == ShapeKind.Star;
        var isPolygon = tool == EditTool.Shape && shapeKind == ShapeKind.Polygon;
        if (!isStar && (obj.ContainsKey("starPoints") || obj.ContainsKey("starInnerRatio")))
            throw Invalid($"{path}.starPoints and starInnerRatio are only used by star.");
        if (!isPolygon && obj.ContainsKey("polygonSides"))
            throw Invalid($"{path}.polygonSides is only used by polygon.");
        var shapeOptions = ShapeOptions.Resolve(
            OptionalNumber(obj, "starPoints", path, double.NegativeInfinity, double.PositiveInfinity),
            OptionalNumber(obj, "starInnerRatio", path, double.NegativeInfinity, double.PositiveInfinity),
            OptionalNumber(obj, "polygonSides", path, double.NegativeInfinity, double.PositiveInfinity));
        if (tool != EditTool.Magnify && (obj.ContainsKey("zoom") || obj.ContainsKey("glassOptics")))
            throw Invalid($"{path}.zoom and glassOptics are only used by magnify.");
        if (tool != EditTool.Spotlight && SpotlightKeys.Any(obj.ContainsKey))
            throw Invalid($"{path}.spotlightShape, spotlightColor, spotlightOpacity, and spotlightIncludeBackground are only used by spotlight.");

        var bounds = ParseBounds(obj["bounds"], $"{path}.bounds");
        var points = ParsePoints(obj["points"], $"{path}.points");
        var color = OptionalColor(obj, "color", path) ?? DefaultColor;
        var textColor = OptionalColor(obj, "textColor", path);
        var strokeGradient = AnnotationGradient.ReadInput(obj, "strokeGradient", path, tool.UsesGradient(), Invalid);
        var fillGradient = AnnotationGradient.ReadInput(obj, "fillGradient", path, tool.UsesFill(shapeKind), Invalid);
        var fillColor = OptionalColor(obj, "fillColor", path) ?? fillGradient?.Stops().Start;
        var lineWidth = OptionalNumber(obj, "lineWidth", path, 0, MaximumLineWidth) ?? DefaultLineWidth;
        var fontSize = OptionalNumber(obj, "fontSize", path, 1, MaximumFontSize);
        var pointerWidth = OptionalNumber(obj, "pointerWidth", path, 0, 500);
        var cornerRadius = OptionalNumber(obj, "cornerRadius", path, 0, 500);
        var padding = OptionalNumber(obj, "padding", path, 0, 500);
        var calloutShape = CalloutShape.Rectangle;
        if (obj.ContainsKey("calloutShape"))
        {
            if (tool != EditTool.Callout) throw Invalid($"{path}.calloutShape is only used by callout.");
            calloutShape = RequiredString(obj, "calloutShape", path) switch
            {
                "rectangle" => CalloutShape.Rectangle,
                "oval" => CalloutShape.Oval,
                "thought" => CalloutShape.Thought,
                _ => throw Invalid($"{path}.calloutShape must be rectangle, oval, or thought."),
            };
        }
        if (tool is not (EditTool.Callout or EditTool.Rectangle) && obj["cornerRadius"] is not null)
        {
            throw Invalid($"{path}.cornerRadius is only used by rectangle and callout.");
        }
        if (tool != EditTool.Callout && (obj["pointerWidth"] is not null || obj["padding"] is not null))
        {
            throw Invalid($"{path}.pointerWidth and padding are only used by callout.");
        }
        var text = OptionalString(obj, "text", path);
        var emoji = OptionalString(obj, "emoji", path);
        var level = OptionalString(obj, "redactionLevel", path) switch
        {
            null or "medium" => RedactionLevel.Medium,
            "light" => RedactionLevel.Light,
            "heavy" => RedactionLevel.Heavy,
            _ => throw Invalid($"{path}.redactionLevel must be light, medium, or heavy."),
        };
        var style = OptionalString(obj, "redactionStyle", path) switch
        {
            null or "blur" => RedactionStyle.Blur,
            "pixelate" => RedactionStyle.Pixelate,
            "solid" => RedactionStyle.Solid,
            _ => throw Invalid($"{path}.redactionStyle must be blur, pixelate, or solid."),
        };

        var pointerStyle = OptionalString(obj, "pointerStyle", path) switch
        {
            null or "arrow" => PointerStyle.Arrow,
            "hand" => PointerStyle.Hand,
            "text" => PointerStyle.Text,
            _ => throw Invalid($"{path}.pointerStyle must be arrow, hand, or text."),
        };
        var opacity = OptionalNumber(obj, "opacity", path, 0, 1);
        var shadow = OptionalBool(obj, "shadow", path);
        if (tool != EditTool.Pointer && (obj["pointerStyle"] is not null || opacity is not null || shadow is not null))
        {
            throw Invalid($"{path}.pointerStyle and shadow are only used by pointer. Opacity is only used by pointer and image.");
        }

        if (tool == EditTool.Pointer)
        {
            foreach (var key in new[] { "points", "text", "textColor", "fontSize", "emoji", "redactionLevel", "redactionStyle" })
            {
                if (obj[key] is not null)
                {
                    throw Invalid($"{path}.{key} is not used by pointer.");
                }
            }
        }

        if (text is { Length: > MaximumTextLength })
        {
            throw Invalid($"{path}.text can be at most {MaximumTextLength} characters.");
        }

        var annotation = new ScreenshotAnnotation
        {
            Tool = tool,
            Bounds = bounds,
            Color = color,
            Thickness = lineWidth,
            StrokeGradient = strokeGradient,
            FillGradient = fillGradient,
        };
        if (obj.ContainsKey("style"))
        {
            if (!tool.UsesGradient()) throw Invalid($"{path}.style is only used by shapes, arrows and lines.");
            annotation.Gradient = StrokeGradients.Parse(RequiredString(obj, "style", path))
                ?? throw Invalid($"{path}.style must be lagoon, berry or sunrise.");
        }

        switch (tool)
        {
            case EditTool.Rectangle:
            case EditTool.Ellipse:
                RequireArea(bounds, path);
                if (fillColor is { } fill)
                {
                    annotation.FillColor = fill;
                }
                if (tool == EditTool.Rectangle)
                {
                    annotation.CornerRadius = ShapeGeometry.ClampCornerRadius(cornerRadius ?? 0, bounds.Width, bounds.Height);
                }

                break;

            case EditTool.Shape:
                RequireArea(bounds, path);
                annotation.Shape = shapeKind;
                annotation.ShapeOptions = shapeOptions;
                if (fillColor is { } shapeFill && shapeKind.IsFillable())
                {
                    annotation.FillColor = shapeFill;
                }

                break;

            case EditTool.Magnify:
                RequireArea(bounds, path);
                if (bounds.Width != bounds.Height) throw Invalid($"{path}.bounds must be square for magnify.");
                foreach (var (key, value) in obj)
                {
                    if (key is not ("type" or "bounds" or "zoom" or "glassOptics"))
                        throw Invalid($"{path}.{key} is not used by magnify.");
                    if (value is null) throw Invalid($"{path}.{key} cannot be null.");
                }
                annotation.Lens = new MagnifyLens(
                    OptionalNumber(obj, "zoom", path, MagnifyLens.MinimumZoom, MagnifyLens.MaximumZoom) ?? MagnifyLens.Default.Zoom,
                    OptionalBool(obj, "glassOptics", path) ?? MagnifyLens.Default.GlassOptics);
                annotation.Thickness = 0;
                break;

            case EditTool.Redact:
                RequireArea(bounds, path);
                annotation.Redaction = level;
                annotation.RedactStyle = style;
                break;

            case EditTool.Spotlight:
                RequireArea(bounds, path);
                foreach (var (key, value) in obj)
                {
                    if (key is not "type" and not "bounds" && !SpotlightKeys.Contains(key, StringComparer.Ordinal))
                        throw Invalid($"{path}.{key} is not used by spotlight.");
                    if (value is null) throw Invalid($"{path}.{key} cannot be null.");
                }
                var spotlightShape = SpotlightShape.Rectangle;
                if (OptionalString(obj, "spotlightShape", path) is { } shapeName
                    && !SpotlightStyle.TryParseShape(shapeName, out spotlightShape))
                {
                    throw Invalid($"{path}.spotlightShape must be rectangle or ellipse.");
                }
                var spotlightColor = SpotlightStyle.DefaultColor;
                if (OptionalString(obj, "spotlightColor", path) is { } colorName
                    && !SpotlightStyle.TryParseColor(colorName, out spotlightColor))
                {
                    throw Invalid($"{path}.spotlightColor must be #RRGGBB.");
                }
                annotation.Spotlight = new SpotlightStyle(
                    spotlightShape,
                    spotlightColor,
                    OptionalNumber(obj, "spotlightOpacity", path, 0, 1) ?? SpotlightStyle.DefaultOpacity,
                    OptionalBool(obj, "spotlightIncludeBackground", path) ?? true);
                annotation.Color = spotlightColor;
                annotation.Thickness = 0;
                break;

            case EditTool.Line:
            case EditTool.Arrow:
                if (points.Count is > 0 and < 2)
                {
                    throw Invalid($"{path}.points needs a start and end point.");
                }

                var (start, end) = points.Count >= 2
                    ? (points[0], points[^1])
                    : (new Vector2((float)bounds.X, (float)bounds.Y),
                        new Vector2((float)(bounds.X + bounds.Width), (float)(bounds.Y + bounds.Height)));
                if (start == end)
                {
                    throw Invalid($"{path} needs distinct start and end points (use points, or bounds with a non-zero size).");
                }

                annotation.Points.Add(start);
                annotation.Points.Add(end);
                break;

            case EditTool.Pen:
                if (points.Count < 2)
                {
                    throw Invalid($"{path}.points needs at least two points for a pen stroke.");
                }

                annotation.Points.AddRange(points);
                break;

            case EditTool.Text:
                if (string.IsNullOrWhiteSpace(text))
                {
                    throw Invalid($"{path}.text is required for text annotations.");
                }

                annotation.Text = text;
                annotation.Color = textColor ?? color;
                annotation.FontSize = fontSize ?? DefaultFontSize;
                if (fillColor is { A: > 0 } background)
                {
                    annotation.TextBoxStyle = new TextBoxStyle(TextBoxPreset.Custom, background, Color.FromArgb(0, 0, 0, 0), 0, 8, 4);
                }
                // A supplied value remains explicit on conversion, even if it matches the
                // plain-text default (red ink or a transparent background).
                annotation.TextBoxStyle = annotation.TextBoxStyle with
                {
                    BackgroundColor = fillColor ?? annotation.TextBoxStyle.BackgroundColor,
                    Overrides = (textColor.HasValue || obj["color"] is not null ? TextStyleOverrides.Foreground : 0)
                        | (fillColor.HasValue ? TextStyleOverrides.Background : 0),
                };

                break;

            case EditTool.Callout:
                RequireArea(bounds, path);
                if (string.IsNullOrWhiteSpace(text))
                {
                    throw Invalid($"{path}.text is required for callout annotations.");
                }
                if (points.Count != 1)
                {
                    throw Invalid($"{path}.points must contain exactly one pointer tip.");
                }
                foreach (var key in new[] { "emoji", "redactionLevel", "redactionStyle" })
                {
                    if (obj[key] is not null)
                    {
                        throw Invalid($"{path}.{key} is not used by callout.");
                    }
                }
                annotation.Text = text;
                annotation.CalloutShape = calloutShape;
                annotation.FontSize = fontSize ?? DefaultFontSize;
                var starter = CalloutAppearance.Starter(calloutShape, CalloutAppearance.AgentKey, annotation.FontSize);
                annotation.Color = textColor ?? starter.TextColor;
                annotation.PointerWidth = pointerWidth ?? 24;
                annotation.HasExplicitCalloutPointerWidth = pointerWidth.HasValue;
                annotation.CalloutMinimumHeight = bounds.Height;
                var overrides = (textColor.HasValue ? TextStyleOverrides.Foreground : 0)
                    | (fillColor.HasValue ? TextStyleOverrides.Background : 0)
                    | (obj["color"] is not null ? TextStyleOverrides.Border : 0)
                    | (obj["lineWidth"] is not null ? TextStyleOverrides.BorderWidth : 0)
                    | (padding.HasValue ? TextStyleOverrides.Padding : 0)
                    | (cornerRadius.HasValue ? TextStyleOverrides.Radius : 0);
                annotation.TextBoxStyle = starter.Style with
                {
                    Preset = overrides == 0 ? starter.Style.Preset : TextBoxPreset.Custom,
                    BackgroundColor = fillColor ?? starter.Style.BackgroundColor,
                    BorderColor = obj["color"] is null ? starter.Style.BorderColor : color,
                    BorderWidth = obj["lineWidth"] is null ? starter.Style.BorderWidth : lineWidth,
                    // Wire defaults are fixed source pixels, independent of editor starter metrics.
                    Padding = padding ?? 8,
                    CornerRadius = cornerRadius ?? 6,
                    Overrides = overrides,
                };
                annotation.Points.Add(points[0]);
                if (bounds.Width <= CalloutGeometry.BodyExtent(0, calloutShape, annotation.TextBoxStyle))
                {
                    throw Invalid($"{path}.bounds is too narrow for the callout padding and outline.");
                }
                break;

            case EditTool.Counter:
                RequireArea(bounds, path);
                if (text is null)
                {
                    annotation.Number = nextNumber;
                }
                else if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= 9999)
                {
                    annotation.Number = number;
                }
                else
                {
                    throw Invalid($"{path}.text must be a whole number from 0 to 9999 for number annotations.");
                }

                // Callouts are circles; center the largest one that fits the requested bounds.
                var side = Math.Min(bounds.Width, bounds.Height);
                annotation.Bounds = new Rect(
                    bounds.X + (bounds.Width - side) / 2,
                    bounds.Y + (bounds.Height - side) / 2,
                    side,
                    side);
                nextNumber = annotation.Number + 1;
                annotation.TextColor = textColor ?? DefaultNumberTextColor;
                break;

            case EditTool.Emoji:
                RequireArea(bounds, path);
                var glyph = emoji ?? text;
                if (string.IsNullOrWhiteSpace(glyph) || glyph.Length > 32)
                {
                    throw Invalid($"{path}.emoji is required for emoji annotations.");
                }

                annotation.Text = glyph;
                break;

            case EditTool.Pointer:
                RequireArea(bounds, path);
                var defaults = PointerAppearance.Default;
                var stroke = obj["color"] is null ? defaults.Stroke : color;
                annotation.Pointer = defaults with
                {
                    Style = pointerStyle,
                    Fill = fillColor ?? defaults.Fill,
                    Stroke = stroke,
                    StrokeWidth = obj["lineWidth"] is null ? defaults.StrokeWidth : lineWidth,
                    Opacity = opacity ?? defaults.Opacity,
                    Shadow = defaults.Shadow with { Enabled = shadow ?? true },
                };
                annotation.Color = stroke;
                annotation.Thickness = 0;
                break;
        }

        if (image is { } size)
        {
            EnsureInside(bounds, size, $"{path}.bounds");
            for (var p = 0; p < points.Count; p++)
            {
                var point = points[p];
                if (point.X < 0 || point.Y < 0 || point.X > size.Width || point.Y > size.Height)
                {
                    throw Invalid($"{path}.points[{p}] is outside the {size.Width} × {size.Height} image.");
                }
            }
        }

        return annotation;
    }

    private static void RequireArea(Rect bounds, string path)
    {
        if (bounds.Width < 1 || bounds.Height < 1)
        {
            throw Invalid($"{path}.bounds width and height must be at least 1.");
        }
    }

    private static void EnsureInside(Rect bounds, (int Width, int Height) image, string path)
    {
        if (bounds.X < 0 || bounds.Y < 0 || bounds.X + bounds.Width > image.Width || bounds.Y + bounds.Height > image.Height)
        {
            throw Invalid($"{path} is outside the {image.Width} × {image.Height} image.");
        }
    }

    private static Rect ParseBounds(JsonNode? node, string path)
    {
        if (node is not JsonObject obj)
        {
            throw Invalid($"{path} is required and must be an object with x, y, width, and height.");
        }

        foreach (var (key, _) in obj)
        {
            if (!RectKeys.Contains(key, StringComparer.Ordinal))
            {
                throw Invalid($"{path} has an unknown property {key}.");
            }
        }

        var x = RequiredNumber(obj, "x", path);
        var y = RequiredNumber(obj, "y", path);
        var width = RequiredNumber(obj, "width", path);
        var height = RequiredNumber(obj, "height", path);
        if (width < 0 || height < 0)
        {
            throw Invalid($"{path} width and height must not be negative.");
        }

        return new Rect(x, y, width, height);
    }

    private static List<Vector2> ParsePoints(JsonNode? node, string path)
    {
        var points = new List<Vector2>();
        if (node is null)
        {
            return points;
        }

        if (node is not JsonArray array)
        {
            throw Invalid($"{path} must be an array of {{x, y}} points.");
        }

        if (array.Count > MaximumPoints)
        {
            throw Invalid($"{path} can contain at most {MaximumPoints} points.");
        }

        for (var i = 0; i < array.Count; i++)
        {
            var itemPath = $"{path}[{i}]";
            if (array[i] is not JsonObject point)
            {
                throw Invalid($"{itemPath} must be an object with x and y.");
            }

            foreach (var (key, _) in point)
            {
                if (!PointKeys.Contains(key, StringComparer.Ordinal))
                {
                    throw Invalid($"{itemPath} has an unknown property {key}.");
                }
            }

            var x = RequiredNumber(point, "x", itemPath);
            var y = RequiredNumber(point, "y", itemPath);
            if (Math.Abs(x) > float.MaxValue || Math.Abs(y) > float.MaxValue)
            {
                throw Invalid($"{itemPath} coordinates are too large.");
            }
            points.Add(new Vector2((float)x, (float)y));
        }

        return points;
    }

    private static double RequiredNumber(JsonObject obj, string name, string path)
    {
        if (obj[name] is not JsonValue value || value.GetValueKind() != JsonValueKind.Number
            || !value.TryGetValue<double>(out var d) || !double.IsFinite(d))
        {
            throw Invalid($"{path}.{name} must be a finite number.");
        }

        return d;
    }

    private static double? OptionalNumber(JsonObject obj, string name, string path, double minimum, double maximum)
    {
        if (obj[name] is null)
        {
            return null;
        }

        var d = RequiredNumber(obj, name, path);
        if (d < minimum || d > maximum)
        {
            throw Invalid($"{path}.{name} must be between {minimum.ToString(CultureInfo.InvariantCulture)} and {maximum.ToString(CultureInfo.InvariantCulture)}.");
        }

        return d;
    }

    private static Color? OptionalColor(JsonObject obj, string name, string path)
    {
        var raw = OptionalString(obj, name, path);
        if (raw is null)
        {
            return null;
        }

        return TryParseColor(raw, out var color)
            ? color
            : throw Invalid($"{path}.{name} must be #RRGGBB or #AARRGGBB.");
    }

    private static string RequiredString(JsonObject obj, string name, string path) =>
        OptionalString(obj, name, path) ?? throw Invalid($"{path}.{name} is required.");

    private static string? OptionalString(JsonObject obj, string name, string path)
    {
        var node = obj[name];
        if (node is null)
        {
            return null;
        }

        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid($"{path}.{name} must be a string.");
        }

        return value.GetValue<string>();
    }

    private static bool? OptionalBool(JsonObject obj, string name, string path)
    {
        var node = obj[name];
        if (node is null)
        {
            return null;
        }

        if (node is not JsonValue value || value.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw Invalid($"{path}.{name} must be true or false.");
        }

        return value.GetValue<bool>();
    }

    private static AutomationException Invalid(string message) => new(AutomationErrorCodes.InvalidParams, message);
}
