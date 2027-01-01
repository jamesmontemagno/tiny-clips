using System.Collections.Immutable;
using System.Numerics;
#if WINDOWS
using Windows.Foundation;
using Windows.UI;
#endif

namespace TinyClips.Core.Editing;

public enum EditTool
{
    Select,
    Background,
    Crop,
    Rectangle,
    Ellipse,
    Arrow,
    Line,
    Pen,
    Text,
    Counter,
    Emoji,
    Redact,
    Pointer,
    Callout,
    Magnify,
    Shape,
    Spotlight,
    Image,
}

public enum RedactionLevel
{
    Light,
    Medium,
    Heavy,
}

public enum RedactionStyle
{
    Blur,
    Pixelate,
    Solid,
}

public enum ExportBackgroundStyle
{
    Transparent,
    Solid,
    Gradient,
    Image,
}

public enum BackgroundImagePlacement
{
    Fill,
    Fit,
}

public enum ExportFramePreset
{
    Original,
    Square,
    LandscapeFourByThree,
    LandscapeSixteenByNine,
    PortraitThreeByFour,
    PortraitNineBySixteen,
}

public enum ExportHorizontalAlignment
{
    Left,
    Center,
    Right,
}

public enum ExportVerticalAlignment
{
    Top,
    Center,
    Bottom,
}

public enum TextBoxPreset
{
    Plain,
    Solid,
    Outline,
    Dark,
    Light,
    Custom,
}

public readonly record struct TextBoxStyle(
    TextBoxPreset Preset,
    Color BackgroundColor,
    Color BorderColor,
    double BorderWidth,
    double Padding,
    double CornerRadius)
{
    public const double MaximumBorderWidth = 12;
    public const double MaximumPadding = 48;
    public const double MaximumCornerRadius = 100;

    public TextStyleOverrides Overrides { get; init; }

    public static TextBoxStyle Plain => new(
        TextBoxPreset.Plain,
        Color.FromArgb(0, 0, 0, 0),
        Color.FromArgb(0, 0, 0, 0),
        0,
        0,
        0);

    public static Color Ink => Color.FromArgb(255, 32, 33, 36);

    public static (TextBoxStyle Style, Color TextColor) Resolve(TextBoxPreset preset, Color key, double fontSize)
    {
        key.A = 255;
        var white = Color.FromArgb(255, 255, 255, 255);
        var (padding, radius) = StarterMetrics(fontSize);
        return preset switch
        {
            TextBoxPreset.Plain => (Plain, key),
            TextBoxPreset.Solid => (new(preset, key, white, 0, padding, radius), ContrastTextColor(key, fontSize)),
            TextBoxPreset.Outline => (new(preset, white, key, 3, padding, radius), Ink),
            TextBoxPreset.Dark => (new(preset, Ink, white, 0, padding, radius), white),
            TextBoxPreset.Light => (new(preset, white, Color.FromArgb(255, 138, 143, 152), 1, padding, radius), Ink),
            _ => throw new ArgumentOutOfRangeException(nameof(preset)),
        };
    }

    private static (double Padding, double Radius) StarterMetrics(double fontSize) =>
        (Math.Clamp(Math.Round(.4 * fontSize, MidpointRounding.AwayFromZero), 8, MaximumPadding),
         Math.Clamp(Math.Round(.3 * fontSize, MidpointRounding.AwayFromZero), 6, MaximumCornerRadius));

    public TextBoxStyle AtFontSize(double size)
    {
        if (Overrides != TextStyleOverrides.None || Preset is not (TextBoxPreset.Solid or TextBoxPreset.Outline))
            return this;
        var (padding, radius) = StarterMetrics(size);
        return this with { Padding = padding, CornerRadius = radius };
    }

    public TextBoxStyle WithExplicitForeground() => this with
    {
        Preset = Preset == TextBoxPreset.Plain ? Preset : TextBoxPreset.Custom,
        Overrides = Overrides | TextStyleOverrides.Foreground,
    };

    public TextBoxStyle AsCustom(TextStyleOverrides fields = TextStyleOverrides.All) => this with
    {
        Preset = TextBoxPreset.Custom,
        Overrides = Overrides | fields,
        BorderWidth = Math.Clamp(BorderWidth, 0, MaximumBorderWidth),
        Padding = Math.Clamp(Padding, 0, MaximumPadding),
        CornerRadius = Math.Clamp(CornerRadius, 0, MaximumCornerRadius),
    };

    public TextBoxStyle Scale(double factor) => this with
    {
        Preset = Preset == TextBoxPreset.Plain ? TextBoxPreset.Plain : TextBoxPreset.Custom,
        BorderWidth = Math.Clamp(BorderWidth * factor, 0, MaximumBorderWidth),
        Padding = Math.Clamp(Padding * factor, 0, MaximumPadding),
        CornerRadius = Math.Clamp(CornerRadius * factor, 0, MaximumCornerRadius),
    };

    public Rect DecoratedBounds(Rect contentBounds)
    {
        var inset = Math.Max(0, Padding) + Math.Max(0, BorderWidth) / 2;
        return new Rect(
            contentBounds.X - inset,
            contentBounds.Y - inset,
            contentBounds.Width + inset * 2,
            contentBounds.Height + inset * 2);
    }

    public Rect ContentBounds(Rect decoratedBounds)
    {
        var inset = Math.Max(0, Padding) + Math.Max(0, BorderWidth) / 2;
        return new Rect(
            decoratedBounds.X + inset,
            decoratedBounds.Y + inset,
            Math.Max(0, decoratedBounds.Width - inset * 2),
            Math.Max(0, decoratedBounds.Height - inset * 2));
    }

    /// <summary>WCAG counts text from 24 px as large: it needs 3:1 against its fill, smaller text 4.5:1.</summary>
    public const double LargeTextSize = 24;

    /// <summary>White or ink for text of this size, in source-image pixels, on a Solid fill.</summary>
    public static Color ContrastTextColor(Color fill, double fontSize)
    {
        static double Luminance(Color color)
        {
            static double Linearize(byte channel)
            {
                var value = channel / 255.0;
                return value <= 0.04045
                    ? value / 12.92
                    : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
        }

        var luminance = Luminance(fill);
        var white = 1.05 / (luminance + 0.05);
        var ink = (luminance + 0.05) / (Luminance(Ink) + 0.05);
        // Large text keeps white while white holds 3:1. Smaller text takes ink as soon as ink
        // reaches 4.5:1. On the fills just below that (pure red, for one) neither color can
        // reach 4.5:1, and white stays: it is still above 3.5:1.
        return (fontSize >= LargeTextSize ? white < 3 : ink >= 4.5)
            ? Ink
            : Color.FromArgb(255, 255, 255, 255);
    }

    /// <summary>A Solid starter that has not been adjusted keeps readable text when its size changes.</summary>
    public Color TextColorAtFontSize(Color current, double size) =>
        Overrides == TextStyleOverrides.None && Preset == TextBoxPreset.Solid
            ? ContrastTextColor(BackgroundColor, size)
            : current;
}

public static class EditToolExtensions
{
    public static EditTool ToolbarTool(this EditTool tool) => tool == EditTool.Callout ? EditTool.Text : tool;

    public static bool SupportsRotation(this EditTool tool) =>
        tool is EditTool.Emoji or EditTool.Text or EditTool.Callout or EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Pen or EditTool.Pointer or EditTool.Image;

    public static bool StoresRotation(this EditTool tool) => tool.SupportsRotation() && tool != EditTool.Pen;

    /// <summary>
    /// Annotations that may extend past the screenshot edge and grow the exported canvas.
    /// Redactions stay clipped to the image.
    /// </summary>
    public static bool CanOverflowImage(this EditTool tool) =>
        tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Arrow or EditTool.Line or EditTool.Pen
            or EditTool.Text or EditTool.Counter or EditTool.Emoji or EditTool.Pointer or EditTool.Callout or EditTool.Magnify or EditTool.Image;

    /// <summary>The tool's name in Agent Control settings, shared with the Mac app.</summary>
    public static string SettingId(this EditTool tool) => tool switch
    {
        EditTool.Select => "move",
        EditTool.Counter => "number",
        _ => tool.ToString().ToLowerInvariant(),
    };

    // Image opens an input menu; it isn't a startup drawing tool.
    public static IReadOnlyList<string> SettingIds { get; } = [.. Enum.GetValues<EditTool>().Where(t => t != EditTool.Image).Select(SettingId)];

    public static bool TryParseSettingId(string? id, out EditTool tool)
    {
        foreach (var candidate in Enum.GetValues<EditTool>())
        {
            if (candidate != EditTool.Image && string.Equals(candidate.SettingId(), id, StringComparison.Ordinal))
            {
                tool = candidate;
                return true;
            }
        }

        tool = default;
        return false;
    }
}

/// <summary>Mutable owning-thread annotation state. Capture before crossing an async boundary.</summary>
public class ScreenshotAnnotation
{
    public EditTool Tool { get; set; }
    public Rect Bounds { get; set; }
    public Color Color { get; set; }
    public StrokeGradient? Gradient { get; set; }
    public AnnotationGradient? StrokeGradient { get; set; }
    public AnnotationGradient? FillGradient { get; set; }
    public Color FillColor { get; set; } = Color.FromArgb(0, 255, 255, 255);
    public double Thickness { get; set; }
    public string Text { get; set; } = string.Empty;
    public int Number { get; set; }
    public double SizeScale { get; set; } = 1.0;
    public RedactionLevel Redaction { get; set; } = RedactionLevel.Medium;
    public RedactionStyle RedactStyle { get; set; } = RedactionStyle.Blur;
    public ArrowShapeOptions Arrow { get; set; } = ArrowShapeOptions.Classic;
    public List<Vector2> Points { get; } = new();
    public Color TextColor { get; set; } = Color.FromArgb(255, 255, 255, 255);
    public double FontSize { get; set; } = 28;
    public string FontFamily { get; set; } = "Segoe UI";
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public bool Strikethrough { get; set; }
    public TextBoxStyle TextBoxStyle { get; set; } = TextBoxStyle.Plain;
    public double Rotation { get; set; }
    public StrokeCap StartCap { get; set; } = AnnotationStroke.DefaultCap;
    public StrokeCap EndCap { get; set; } = AnnotationStroke.DefaultCap;
    public StrokeJoin LineJoin { get; set; } = AnnotationStroke.DefaultJoin;
    public StrokeAlignment StrokeAlignment { get; set; } = StrokeAlignment.Center;

    /// <summary>Arrows and lines fill their body with <see cref="Color"/> at <see cref="Thickness"/>
    /// and can add an outline in this color; a width of 0 draws none.</summary>
    public Color OutlineColor { get; set; } = Color.FromArgb(255, 0, 0, 0);
    public double OutlineWidth { get; set; }
    public PointerAppearance Pointer { get; set; } = PointerAppearance.Default;
    public ScreenshotBackgroundPixels? ImagePixels { get; set; }
    public ScreenshotImageAppearance ImageAppearance { get; set; } = new();
    public MagnifyLens Lens { get; set; } = MagnifyLens.Default;
    public SpotlightStyle Spotlight { get; set; } = SpotlightStyle.Default;
    /// <summary>Width of the callout pointer base in source-image pixels.</summary>
    public double PointerWidth { get; set; } = 24;
    public bool HasExplicitCalloutPointerWidth { get; set; }
    public double CalloutMinimumHeight { get; set; }
    public CalloutShape CalloutShape { get; set; } = CalloutShape.Rectangle;
    public CalloutInkInsets CalloutInk { get; set; }
    public bool IsCalloutAutoWidth { get; set; }
    public bool UsesCalloutSoftWrap { get; set; }
    public CalloutShape? TextShape => Tool == EditTool.Callout ? CalloutShape : null;

    /// <summary>The outline the Shape tool draws; rectangles and ellipses keep their own tools.</summary>
    public ShapeKind Shape { get; set; } = ShapeKind.Star;
    public ShapeOptions ShapeOptions { get; set; } = ShapeOptions.Default;
    /// <summary>A rectangle's corner radius in source-image pixels, clamped to half its shorter side when drawn.</summary>
    public double CornerRadius { get; set; }

    /// <summary>The outline this annotation draws, for rectangles, ellipses and the Shape tool.</summary>
    public ShapeKind? ShapeOutlineKind => Tool switch
    {
        EditTool.Rectangle => ShapeKind.Rectangle,
        EditTool.Ellipse => ShapeKind.Ellipse,
        EditTool.Shape => Shape,
        _ => null,
    };

    public bool IsRotated => Tool.StoresRotation() && Math.Abs(Rotation) > 0.001;

    public AnnotationSnapshot CaptureSnapshot() => new(
        Tool, Bounds, Color, FillColor, Thickness, Text, Number, SizeScale,
        Redaction, RedactStyle, Arrow, Points.ToImmutableArray(), TextColor,
        FontSize, FontFamily, Bold, Italic, Underline, Strikethrough, TextBoxStyle, Rotation,
        StartCap, EndCap, LineJoin, StrokeAlignment, OutlineColor, OutlineWidth,
        Tool == EditTool.Pointer ? Pointer : null, PointerWidth, CalloutMinimumHeight, CalloutShape, CalloutInk,
        IsCalloutAutoWidth, UsesCalloutSoftWrap, HasExplicitCalloutPointerWidth)
    {
        Gradient = Gradient,
        StrokeGradient = StrokeGradient,
        FillGradient = FillGradient,
        Lens = Lens,
        Spotlight = Spotlight,
        Shape = Shape,
        ShapeOptions = ShapeOptions,
        CornerRadius = CornerRadius,
        ImagePixels = ImagePixels,
        ImageAppearance = ImageAppearance,
    };

    public void RestoreSnapshot(AnnotationSnapshot snapshot)
    {
        Tool = snapshot.Tool;
        Bounds = snapshot.Bounds;
        Color = snapshot.Color;
        FillColor = snapshot.FillColor;
        Thickness = snapshot.Thickness;
        Text = snapshot.Text;
        Number = snapshot.Number;
        SizeScale = snapshot.SizeScale;
        Redaction = snapshot.Redaction;
        RedactStyle = snapshot.RedactStyle;
        Arrow = snapshot.Arrow;
        Points.Clear();
        Points.AddRange(snapshot.Points);
        TextColor = snapshot.TextColor;
        FontSize = snapshot.FontSize;
        FontFamily = snapshot.FontFamily;
        Bold = snapshot.Bold;
        Italic = snapshot.Italic;
        Underline = snapshot.Underline;
        Strikethrough = snapshot.Strikethrough;
        TextBoxStyle = snapshot.TextBoxStyle;
        Rotation = snapshot.Rotation;
        StartCap = snapshot.StartCap;
        EndCap = snapshot.EndCap;
        LineJoin = snapshot.LineJoin;
        StrokeAlignment = snapshot.StrokeAlignment;
        OutlineColor = snapshot.OutlineColor;
        OutlineWidth = snapshot.OutlineWidth;
        Pointer = snapshot.Pointer ?? PointerAppearance.Default;
        Gradient = snapshot.Gradient;
        StrokeGradient = snapshot.StrokeGradient;
        FillGradient = snapshot.FillGradient;
        Lens = snapshot.Lens;
        Spotlight = snapshot.Spotlight;
        Shape = snapshot.Shape;
        ShapeOptions = snapshot.ShapeOptions;
        CornerRadius = snapshot.CornerRadius;
        ImagePixels = snapshot.ImagePixels;
        ImageAppearance = snapshot.ImageAppearance;
        PointerWidth = snapshot.PointerWidth;
        HasExplicitCalloutPointerWidth = snapshot.HasExplicitCalloutPointerWidth;
        CalloutMinimumHeight = snapshot.CalloutMinimumHeight;
        CalloutShape = snapshot.CalloutShape;
        CalloutInk = snapshot.CalloutInk;
        IsCalloutAutoWidth = snapshot.IsCalloutAutoWidth;
        UsesCalloutSoftWrap = snapshot.UsesCalloutSoftWrap;
    }
}

/// <summary>Immutable image-pixel annotation data; deliberately excludes live XAML previews.</summary>
public sealed record AnnotationSnapshot(
    EditTool Tool,
    Rect Bounds,
    Color Color,
    Color FillColor,
    double Thickness,
    string Text,
    int Number,
    double SizeScale,
    RedactionLevel Redaction,
    RedactionStyle RedactStyle,
    ArrowShapeOptions Arrow,
    ImmutableArray<Vector2> Points,
    Color TextColor,
    double FontSize,
    string FontFamily,
    bool Bold,
    bool Italic,
    bool Underline,
    bool Strikethrough,
    TextBoxStyle TextBoxStyle,
    double Rotation,
    StrokeCap StartCap = AnnotationStroke.DefaultCap,
    StrokeCap EndCap = AnnotationStroke.DefaultCap,
    StrokeJoin LineJoin = AnnotationStroke.DefaultJoin,
    StrokeAlignment StrokeAlignment = StrokeAlignment.Center,
    Color OutlineColor = default,
    double OutlineWidth = 0,
    PointerAppearance? Pointer = null,
    double PointerWidth = 24,
    double CalloutMinimumHeight = 0,
    CalloutShape CalloutShape = CalloutShape.Rectangle,
    CalloutInkInsets CalloutInk = default,
    bool IsCalloutAutoWidth = false,
    bool UsesCalloutSoftWrap = false,
    bool HasExplicitCalloutPointerWidth = false)
{
    public StrokeGradient? Gradient { get; init; }
    public AnnotationGradient? StrokeGradient { get; init; }
    public AnnotationGradient? FillGradient { get; init; }
    public MagnifyLens Lens { get; init; } = MagnifyLens.Default;
    public SpotlightStyle Spotlight { get; init; } = SpotlightStyle.Default;
    public ShapeKind Shape { get; init; } = ShapeKind.Star;
    public ShapeOptions ShapeOptions { get; init; } = ShapeOptions.Default;
    public double CornerRadius { get; init; }
    public ScreenshotBackgroundPixels? ImagePixels { get; init; }
    public ScreenshotImageAppearance ImageAppearance { get; init; } = new();
    public bool IsRotated => Tool.StoresRotation() && Math.Abs(Rotation) > 0.001;
}

public readonly record struct ExportFrameLayout(Size FrameSize, Rect ImageBounds)
{
    /// <summary>
    /// The frame size before any preset aspect growth: the image plus, on each side, the larger of
    /// the even padding and that side's annotation overflow.
    /// </summary>
    public static Size BaseSize(double imageWidth, double imageHeight, double padding, AnnotationOverflow overflow = default)
    {
        var safePadding = Math.Max(0, padding);
        var safeOverflow = overflow.Sanitized();
        return new Size(
            imageWidth + Math.Max(safePadding, safeOverflow.Left) + Math.Max(safePadding, safeOverflow.Right),
            imageHeight + Math.Max(safePadding, safeOverflow.Top) + Math.Max(safePadding, safeOverflow.Bottom));
    }

    public static ExportFrameLayout Create(
        double imageWidth,
        double imageHeight,
        double padding,
        ExportFramePreset preset,
        ExportHorizontalAlignment horizontalAlignment,
        ExportVerticalAlignment verticalAlignment,
        AnnotationOverflow overflow = default)
    {
        var safePadding = Math.Max(0, padding);
        var safeOverflow = overflow.Sanitized();
        // Overflow reuses padding that is already there: each side takes the larger of the two.
        var leading = Math.Max(safePadding, safeOverflow.Left);
        var trailing = Math.Max(safePadding, safeOverflow.Right);
        var top = Math.Max(safePadding, safeOverflow.Top);
        var bottom = Math.Max(safePadding, safeOverflow.Bottom);
        var baseWidth = imageWidth + leading + trailing;
        var baseHeight = imageHeight + top + bottom;
        var frameWidth = baseWidth;
        var frameHeight = baseHeight;
        var targetRatio = preset switch
        {
            ExportFramePreset.Square => 1.0,
            ExportFramePreset.LandscapeFourByThree => 4.0 / 3.0,
            ExportFramePreset.LandscapeSixteenByNine => 16.0 / 9.0,
            ExportFramePreset.PortraitThreeByFour => 3.0 / 4.0,
            ExportFramePreset.PortraitNineBySixteen => 9.0 / 16.0,
            _ => 0.0,
        };

        if (targetRatio > 0 && baseWidth > 0 && baseHeight > 0)
        {
            if (baseWidth / baseHeight < targetRatio)
            {
                frameWidth = Math.Ceiling(baseHeight * targetRatio);
            }
            else if (baseWidth / baseHeight > targetRatio)
            {
                frameHeight = Math.Ceiling(baseWidth / targetRatio);
            }
        }

        var horizontalFactor = horizontalAlignment switch
        {
            ExportHorizontalAlignment.Left => 0.0,
            ExportHorizontalAlignment.Right => 1.0,
            _ => 0.5,
        };
        var verticalFactor = verticalAlignment switch
        {
            ExportVerticalAlignment.Top => 0.0,
            ExportVerticalAlignment.Bottom => 1.0,
            _ => 0.5,
        };
        var extraHorizontalSpace = Math.Max(0, frameWidth - baseWidth);
        var extraVerticalSpace = Math.Max(0, frameHeight - baseHeight);
        return new ExportFrameLayout(
            new Size(frameWidth, frameHeight),
            new Rect(
                leading + extraHorizontalSpace * horizontalFactor,
                top + extraVerticalSpace * verticalFactor,
                imageWidth,
                imageHeight));
    }
}

/// <summary>Uses the editor's established frame truncation and midpoint-to-even scale rounding.</summary>
public readonly record struct ScreenshotExportSize(int RenderWidth, int RenderHeight, int Width, int Height)
{
    public static ScreenshotExportSize Create(Size frameSize, int scalePercent)
    {
        if (!double.IsFinite(frameSize.Width) || !double.IsFinite(frameSize.Height)
            || frameSize.Width < 1 || frameSize.Height < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(frameSize));
        }
        if (scalePercent is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(scalePercent));
        }

        var renderWidth = checked((int)(float)frameSize.Width);
        var renderHeight = checked((int)(float)frameSize.Height);
        return new ScreenshotExportSize(
            renderWidth,
            renderHeight,
            Math.Max(1, checked((int)Math.Round(renderWidth * scalePercent / 100d))),
            Math.Max(1, checked((int)Math.Round(renderHeight * scalePercent / 100d))));
    }
}

public sealed record ScreenshotRenderState(
    ImmutableArray<AnnotationSnapshot> Annotations,
    ExportFrameLayout Frame,
    ExportBackgroundStyle BackgroundStyle,
    Color BackgroundColor,
    Color BackgroundColor2,
    double GradientDirectionDegrees,
    double CornerRadius,
    double Shadow,
    bool IncludeBackground,
    ScreenshotExportSize OutputSize,
    BackgroundImagePlacement ImagePlacement = BackgroundImagePlacement.Fill,
    bool AllowsAnnotationOverflow = false);
