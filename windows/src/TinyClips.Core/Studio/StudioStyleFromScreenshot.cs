using System.Globalization;
using TinyClips.Core.Editing;
using Windows.UI;

namespace TinyClips.Core.Studio;

/// <summary>A screenshot color: alpha, then red, green and blue.</summary>
public readonly record struct StudioArgb(byte A, byte R, byte G, byte B)
{
    /// <summary>Reads <c>AARRGGBB</c>, with or without a leading <c>#</c>.</summary>
    public static bool TryParse(string? hex, out StudioArgb color)
    {
        color = default;
        var text = hex?.TrimStart('#');
        if (text is not { Length: 8 } || !uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        color = new StudioArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return true;
    }

    public static StudioArgb From(Color color) => new(color.A, color.R, color.G, color.B);

    /// <summary>Uppercase <c>#RRGGBB</c>, without the alpha.</summary>
    public string ToRgbHex() => string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}");
}

public enum StudioScreenshotBackdrop { None, Solid, Gradient, Keep }

public enum StudioScreenshotFrame { Original, Square, Landscape4X3, Landscape16X9, Portrait3X4, Portrait9X16 }

/// <summary>A rectangle stroke: its ink, and its fill, which has an alpha of 0 when there is none.</summary>
public sealed record StudioScreenshotShapeSwatch(StudioArgb Ink, StudioArgb Fill, StrokeGradient? Gradient = null)
{
    public AnnotationGradient? StrokeGradient { get; init; }
    public AnnotationGradient? FillGradient { get; init; }
}

/// <summary>A label: the fill of its box, which has an alpha of 0 when there is none, and the color of its text.</summary>
public sealed record StudioScreenshotLabelSwatch(StudioArgb BoxFill, StudioArgb Text);

/// <summary>A pointer: the color it is filled with, and how opaque the whole cursor is, 0 through 1.</summary>
public sealed record StudioScreenshotPointerSwatch(StudioArgb Fill, double Opacity);

/// <summary>
/// What Start from screenshot style reads from a screenshot style (docs/studio-style-format.md). Pixels
/// are those of the screenshot style: padding up to 160, corners up to 60, shadow up to 40.
/// </summary>
public sealed record StudioScreenshotSwatches
{
    public StudioScreenshotBackdrop Backdrop { get; init; }
    public StudioArgb? Primary { get; init; }
    public StudioArgb? Secondary { get; init; }
    public double? Direction { get; init; }
    public double Padding { get; init; }
    public double Corners { get; init; }
    public double Shadow { get; init; }
    public StudioScreenshotFrame Frame { get; init; }
    public StudioArgb ArrowInk { get; init; }
    public StrokeGradient? ArrowGradient { get; init; }
    public AnnotationGradient? ArrowStrokeGradient { get; init; }
    public StudioArgb LineInk { get; init; }
    public StrokeGradient? LineGradient { get; init; }
    public AnnotationGradient? LineStrokeGradient { get; init; }
    public required StudioScreenshotShapeSwatch Shape { get; init; }
    public required StudioScreenshotLabelSwatch Callout { get; init; }
    public required StudioScreenshotLabelSwatch Text { get; init; }
    public required StudioScreenshotPointerSwatch Pointer { get; init; }
}

/// <summary>
/// How well a screenshot style came across: the keys of <see cref="Exact"/>, <see cref="Approximate"/>
/// and <see cref="Skipped"/> in the order of the format document, and what is never brought over.
/// </summary>
public sealed record StudioStyleFromScreenshotReport(
    IReadOnlyList<string> Exact,
    IReadOnlyList<string> Approximate,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<string> NotBroughtOver);

/// <param name="Style">The draft: the built-in Studio style with every value that maps overwritten.</param>
public sealed record StudioStyleFromScreenshotResult(StudioStyle Style, StudioStyleFromScreenshotReport Report);

/// <summary>Makes a Studio style draft from a screenshot style. Nothing is linked afterwards.</summary>
public static class StudioStyleFromScreenshot
{
    /// <summary>The screenshot style's pixel values are meant for a canvas with this short side.</summary>
    public const double ReferenceShortSide = 1080;

    /// <summary>The largest shadow a screenshot style has, in pixels.</summary>
    public const double ReferenceShadow = 40;

    private static readonly string[] NotBroughtOverKeys =
        ["strokeWidths", "outlines", "fonts", "counters", "pointers", "pens", "lens", "emoji", "redaction"];

    public static StudioStyleFromScreenshotResult FromScreenshotLook(ScreenshotLookStyle look) => Map(ReadSwatches(look));

    /// <summary>The platform adapter: what the mapping reads from a screenshot style.</summary>
    public static StudioScreenshotSwatches ReadSwatches(ScreenshotLookStyle look)
    {
        ArgumentNullException.ThrowIfNull(look);
        var canvas = look.Canvas;
        var rectangle = look.Tools.Strokes.Rectangle;
        var callout = look.Tools.Labels.Rectangle;
        var plain = look.Tools.Labels.Plain;
        return new StudioScreenshotSwatches
        {
            Backdrop = canvas.Backdrop switch
            {
                LookBackdrop.Solid => StudioScreenshotBackdrop.Solid,
                LookBackdrop.Gradient => StudioScreenshotBackdrop.Gradient,
                LookBackdrop.Keep => StudioScreenshotBackdrop.Keep,
                _ => StudioScreenshotBackdrop.None,
            },
            Primary = canvas.Primary is { } primary ? StudioArgb.From(primary) : null,
            Secondary = canvas.Secondary is { } secondary ? StudioArgb.From(secondary) : null,
            Direction = canvas.Direction,
            Padding = canvas.Padding,
            Corners = canvas.Corners,
            Shadow = canvas.Shadow,
            Frame = canvas.Frame.Preset switch
            {
                ExportFramePreset.Square => StudioScreenshotFrame.Square,
                ExportFramePreset.LandscapeFourByThree => StudioScreenshotFrame.Landscape4X3,
                ExportFramePreset.LandscapeSixteenByNine => StudioScreenshotFrame.Landscape16X9,
                ExportFramePreset.PortraitThreeByFour => StudioScreenshotFrame.Portrait3X4,
                ExportFramePreset.PortraitNineBySixteen => StudioScreenshotFrame.Portrait9X16,
                _ => StudioScreenshotFrame.Original,
            },
            ArrowInk = StudioArgb.From(look.Tools.Strokes.Arrow.Ink),
            ArrowGradient = look.Tools.Strokes.Arrow.Gradient,
            ArrowStrokeGradient = look.Tools.Strokes.Arrow.StrokeGradient,
            LineInk = StudioArgb.From(look.Tools.Strokes.Line.Ink),
            LineGradient = look.Tools.Strokes.Line.Gradient,
            LineStrokeGradient = look.Tools.Strokes.Line.StrokeGradient,
            Pointer = new StudioScreenshotPointerSwatch(StudioArgb.From(look.Tools.Pointer.Fill), look.Tools.Pointer.Opacity),
            Shape = new StudioScreenshotShapeSwatch(StudioArgb.From(rectangle.Ink), StudioArgb.From(rectangle.VisibleFill), rectangle.Gradient)
            {
                StrokeGradient = rectangle.StrokeGradient, FillGradient = rectangle.FillGradient,
            },
            Callout = new StudioScreenshotLabelSwatch(StudioArgb.From(callout.Box.BackgroundColor), StudioArgb.From(callout.Color)),
            Text = new StudioScreenshotLabelSwatch(StudioArgb.From(plain.Box.BackgroundColor), StudioArgb.From(plain.Color)),
        };
    }

    public static StudioStyleFromScreenshotResult Map(StudioScreenshotSwatches swatches)
    {
        ArgumentNullException.ThrowIfNull(swatches);
        var exact = new List<string>();
        var approximate = new List<string>();
        var skipped = new List<string>();
        var skippedBackground = default(string);

        var background = new StudioStyleBackground();
        switch (swatches.Backdrop)
        {
            case StudioScreenshotBackdrop.Solid when swatches.Primary is { A: 255 } solid:
                background = background with { Style = StudioBackgroundStyle.Solid, Primary = solid.ToRgbHex(), Secondary = null };
                exact.Add("background");
                break;
            case StudioScreenshotBackdrop.Gradient when swatches.Primary is { A: 255 } from && swatches.Secondary is { A: 255 } to:
                background = background with
                {
                    Style = StudioBackgroundStyle.Gradient,
                    Primary = from.ToRgbHex(),
                    Secondary = to.ToRgbHex(),
                    GradientDirectionDegrees = swatches.Direction ?? background.GradientDirectionDegrees,
                };
                exact.Add("background");
                break;
            case StudioScreenshotBackdrop.Keep:
                skippedBackground = "backgroundKeep";
                break;
            case StudioScreenshotBackdrop.Solid or StudioScreenshotBackdrop.Gradient when swatches.Primary is not null:
                skippedBackground = "backgroundTranslucent";
                break;
            default:
                skippedBackground = "backgroundNone";
                break;
        }

        exact.Add("aspect");
        var marks = new StudioMarkDefaults
        {
            Arrow = new StudioArrowMarkDefaults
            {
                Style = swatches.ArrowGradient, StrokeGradient = swatches.ArrowStrokeGradient,
                Fill = swatches.ArrowGradient is null && swatches.ArrowStrokeGradient is null ? swatches.ArrowInk.ToRgbHex() : null,
            },
            Line = new StudioLineMarkDefaults
            {
                Style = swatches.LineGradient, StrokeGradient = swatches.LineStrokeGradient,
                Fill = swatches.LineGradient is null && swatches.LineStrokeGradient is null ? swatches.LineInk.ToRgbHex() : null,
            },
            Pointer = new StudioPointerMarkDefaults
            {
                Fill = swatches.Pointer.Fill.ToRgbHex(),
                FillOpacity = Math.Round(Math.Clamp(swatches.Pointer.Opacity, 0, 1), 2, MidpointRounding.AwayFromZero),
            },
        };
        exact.AddRange(["arrow", "line", "pointer"]);

        var shape = new StudioShapeMarkDefaults
        {
            Style = swatches.Shape.Gradient, StrokeGradient = swatches.Shape.StrokeGradient,
            Fill = swatches.Shape.Gradient is null && swatches.Shape.StrokeGradient is null ? swatches.Shape.Ink.ToRgbHex() : null,
        };
        if (swatches.Shape.FillGradient is { } fillGradient)
        {
            shape = shape with { FillGradient = fillGradient, ShapeFillOpacity = Opacity(swatches.Shape.Fill.A) };
        }
        else if (swatches.Shape.Fill.A > 0)
        {
            shape = shape with { ShapeFill = swatches.Shape.Fill.ToRgbHex(), ShapeFillOpacity = Opacity(swatches.Shape.Fill.A) };
        }

        marks = marks with { Shape = shape };
        exact.Add("shape");

        string? skippedCallout = null;
        if (swatches.Callout.BoxFill.A > 0)
        {
            marks = marks with
            {
                Callout = new StudioCalloutMarkDefaults { Fill = swatches.Callout.BoxFill.ToRgbHex(), TextColor = swatches.Callout.Text.ToRgbHex() },
            };
            exact.Add("callout");
        }
        else
        {
            skippedCallout = "calloutNoBox";
        }

        string? skippedText = null;
        if (swatches.Text.BoxFill.A > 0)
        {
            marks = marks with
            {
                Text = new StudioTextMarkDefaults
                {
                    Fill = swatches.Text.BoxFill.ToRgbHex(),
                    TextColor = swatches.Text.Text.ToRgbHex(),
                    FillOpacity = Opacity(swatches.Text.BoxFill.A),
                },
            };
            exact.Add("text");
        }
        else
        {
            skippedText = "textNoBox";
        }

        approximate.AddRange(["padding", "corners", "shadow"]);
        skipped.AddRange(new[] { skippedBackground, skippedCallout, skippedText }.OfType<string>());

        var style = new StudioStyle
        {
            Canvas = new StudioStyleCanvas
            {
                Aspect = swatches.Frame switch
                {
                    StudioScreenshotFrame.Square => StudioCanvasAspect.Square,
                    StudioScreenshotFrame.Landscape4X3 => StudioCanvasAspect.Landscape4X3,
                    StudioScreenshotFrame.Landscape16X9 => StudioCanvasAspect.Landscape16X9,
                    StudioScreenshotFrame.Portrait3X4 => StudioCanvasAspect.Portrait3X4,
                    StudioScreenshotFrame.Portrait9X16 => StudioCanvasAspect.Portrait9X16,
                    _ => StudioCanvasAspect.Auto,
                },
                Padding = Fraction(swatches.Padding, ReferenceShortSide, 4, 0.4),
                Background = background,
                MarkDefaults = StudioMarkDefaults.Normalize(marks),
            },
            Screen = new StudioStyleScreen
            {
                CornerRadius = Fraction(swatches.Corners, ReferenceShortSide, 4, 0.2),
                Shadow = Fraction(swatches.Shadow, ReferenceShadow, 2, 1),
            },
        };

        return new StudioStyleFromScreenshotResult(style, new StudioStyleFromScreenshotReport(exact, approximate, skipped, NotBroughtOverKeys));
    }

    private static double Fraction(double pixels, double reference, int digits, double max) =>
        Math.Clamp(Math.Round(pixels / reference, digits, MidpointRounding.AwayFromZero), 0, max);

    private static double Opacity(byte alpha) => Math.Round(alpha / 255.0, 2, MidpointRounding.AwayFromZero);
}
