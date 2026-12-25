using System.Globalization;

namespace TinyClips.Core.Capture;

/// <summary>One value of a measurement, listed with its own copy button.</summary>
/// <param name="Label">What the row is called: "Width".</param>
/// <param name="Hint">The order of a row of numbers, shown quietly beside the label: "x, y".</param>
/// <param name="Value">What is shown, without its unit: "1280".</param>
/// <param name="Unit">A unit or note shown quietly after the value: "px".</param>
/// <param name="CopyText">What the row's copy button puts on the clipboard: "1280".</param>
/// <param name="SpokenLabel">The label as a screen reader says it: "width".</param>
/// <param name="SpokenValue">The value as a screen reader says it: "1280 pixels".</param>
/// <param name="Tip">What the copy button's tooltip says: "Copy width".</param>
/// <param name="Line">The row as one line of the block that copies everything.</param>
public sealed record MeasurementRow(
    string Label,
    string? Hint,
    string Value,
    string? Unit,
    string CopyText,
    string SpokenLabel,
    string SpokenValue,
    string Tip,
    string Line)
{
    public string AccessibleName => $"Copy {SpokenLabel}, {SpokenValue}";
}

/// <summary>
/// What a measured area comes to, written out for the result window: the size, its aspect ratio,
/// and every value a designer or developer might want to paste. The measured area is in capture
/// pixels on its display; the display's scale turns it into device-independent pixels (DIP).
/// </summary>
public sealed class PrecisionMeasurement
{
    // The largest term a reduced ratio can have and still read as a ratio: 16:9 and 64:27 do,
    // 683:384 (a 1366 × 768 area) does not.
    private const int MaxRatioTerm = 64;

    // A display scale this close to 100% is 100%.
    private const double ScaleTolerance = 0.005;

    private PrecisionMeasurement(PixelRect region, double scale)
    {
        Region = region;
        Scale = double.IsFinite(scale) && scale > 0 ? scale : 1;
        IsScaled = Math.Abs(Scale - 1) >= ScaleTolerance;

        var width = region.Width;
        var height = region.Height;
        var left = region.X;
        var top = region.Y;
        var right = left + width;
        var bottom = top + height;
        var area = (long)width * height;
        var diagonal = Math.Sqrt((double)width * width + (double)height * height);

        Size = Text($"{width} × {height}");
        (AspectRatio, var decimalRatio, var isExact) = DescribeAspect(width, height);
        AspectDecimal = decimalRatio;

        var percent = Number(Math.Round(Scale * 100, MidpointRounding.AwayFromZero));
        var logicalWidth = Number(width / Scale);
        var logicalHeight = Number(height / Scale);
        var logicalSize = Text($"{logicalWidth} × {logicalHeight}");
        if (IsScaled)
        {
            ScaleCaption = $"{logicalSize} DIP at {percent}% scale";
        }

        var dimensions = new List<MeasurementRow>
        {
            new("Width", null, Text($"{width}"), "px", Text($"{width}"),
                "width", Text($"{width} pixels"), "Copy width", Text($"Width: {width} px")),
            new("Height", null, Text($"{height}"), "px", Text($"{height}"),
                "height", Text($"{height} pixels"), "Copy height", Text($"Height: {height} px")),
            new("Size", null, Size, "px", Size,
                "size", Text($"{width} by {height} pixels"), "Copy size", $"Size: {Size} px"),
        };
        if (IsScaled)
        {
            dimensions.Add(new("Size in DIP", null, logicalSize, $"DIP at {percent}%", logicalSize,
                "size in device-independent pixels",
                Text($"{logicalWidth} by {logicalHeight} at {percent} percent scale"),
                "Copy size in device-independent pixels", $"Size in DIP at {percent}%: {logicalSize}"));
        }

        var spokenRatio = AspectRatio.Replace(":", " to ", StringComparison.Ordinal);
        var spokenAspect = decimalRatio is null ? spokenRatio : $"{spokenRatio}, decimal {decimalRatio}";
        var lineAspect = decimalRatio is null ? AspectRatio : $"{AspectRatio} ({decimalRatio})";
        var measures = new List<MeasurementRow>
        {
            new("Aspect ratio", null, AspectRatio, isExact ? decimalRatio : "approx.", AspectRatio,
                "aspect ratio", spokenAspect, "Copy aspect ratio", $"Aspect ratio: {lineAspect}"),
            new("Area", null, area.ToString("N0", CultureInfo.InvariantCulture), "px²", Text($"{area}"),
                "area", Text($"{area} square pixels"), "Copy area", Text($"Area: {area} px²")),
            new("Diagonal", null, Number(diagonal), "px", Number(diagonal),
                "diagonal", Text($"{Number(diagonal)} pixels"), "Copy diagonal", Text($"Diagonal: {Number(diagonal)} px")),
        };

        var position = Text($"{left}, {top}");
        var regionText = Text($"{left}, {top}, {width}, {height}");
        var edges = Text($"{left}, {top}, {right}, {bottom}");
        var placement = new List<MeasurementRow>
        {
            new("Position", "x, y", position, "px", position,
                "position", Text($"x {left}, y {top} pixels"),
                "Copy the top-left corner as x, y", $"Position (x, y): {position} px"),
            new("Region", "x, y, w, h", regionText, "px", regionText,
                "region", Text($"x {left}, y {top}, width {width}, height {height} pixels"),
                "Copy x, y, width and height", $"Region (x, y, width, height): {regionText} px"),
            new("Edges", "l, t, r, b", edges, "px", edges,
                "edges", Text($"left {left}, top {top}, right {right}, bottom {bottom} pixels"),
                "Copy the left, top, right and bottom edges", $"Edges (left, top, right, bottom): {edges} px"),
        };

        Groups = [dimensions, measures, placement];
    }

    /// <summary>The measured area and the scale of the display it is on.</summary>
    public static PrecisionMeasurement Create(PixelRect region, double scale) => new(region, scale);

    /// <summary>The measured area, in pixels from the top-left corner of its display.</summary>
    public PixelRect Region { get; }

    /// <summary>The display's scale: 1.25 at 125%.</summary>
    public double Scale { get; }

    /// <summary>Whether the display is scaled, so that DIP differ from pixels.</summary>
    public bool IsScaled { get; }

    /// <summary>The size as the headline shows it, and as the size button copies it: "1280 × 720".</summary>
    public string Size { get; }

    /// <summary>The reduced aspect ratio, "16:9", or a decimal one such as "1.78:1" where the reduced one is no ratio.</summary>
    public string AspectRatio { get; }

    /// <summary>Width over height as a decimal: "1.78". Nothing for a square, or where the ratio is already decimal.</summary>
    public string? AspectDecimal { get; }

    /// <summary>The line under the headline: "16:9 aspect ratio".</summary>
    public string AspectCaption => $"{AspectRatio} aspect ratio";

    /// <summary>The size in DIP, where the display is scaled: "1024 × 576 DIP at 125% scale".</summary>
    public string? ScaleCaption { get; }

    /// <summary>The rows in the groups they are listed in, with a divider between groups.</summary>
    public IReadOnlyList<IReadOnlyList<MeasurementRow>> Groups { get; }

    public IEnumerable<MeasurementRow> Rows => Groups.SelectMany(group => group);

    /// <summary>Every value as one line each, for the button that copies everything.</summary>
    public string CopyAll() => string.Join(Environment.NewLine, Rows.Select(row => row.Line));

    private static (string Ratio, string? Decimal, bool IsExact) DescribeAspect(int width, int height)
    {
        var w = Math.Max(1, width);
        var h = Math.Max(1, height);
        var divisor = GreatestCommonDivisor(w, h);
        var reducedWidth = w / divisor;
        var reducedHeight = h / divisor;
        if (Math.Max(reducedWidth, reducedHeight) <= MaxRatioTerm)
        {
            return (Text($"{reducedWidth}:{reducedHeight}"),
                reducedWidth == reducedHeight ? null : Number((double)w / h), true);
        }

        return (w >= h ? Text($"{Number((double)w / h)}:1") : Text($"1:{Number((double)h / w)}"), null, false);
    }

    private static int GreatestCommonDivisor(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
