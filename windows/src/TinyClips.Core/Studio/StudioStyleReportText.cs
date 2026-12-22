namespace TinyClips.Core.Studio;

/// <summary>A report of "Start from screenshot style" in plain language, for the Settings page.</summary>
public sealed record StudioStyleReportLine(string Bucket, string Text);

public static class StudioStyleReportText
{
    public const string BroughtOverExactly = "Brought over exactly";
    public const string BroughtOverApproximately = "Brought over approximately";
    public const string Skipped = "Skipped";
    public const string NotBroughtOver = "Not brought over";

    public static IReadOnlyList<StudioStyleReportLine> Describe(StudioStyleFromScreenshotReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return
        [
            .. report.Exact.Select(key => new StudioStyleReportLine(BroughtOverExactly, Text(key))),
            .. report.Approximate.Select(key => new StudioStyleReportLine(BroughtOverApproximately, Text(key))),
            .. report.Skipped.Select(key => new StudioStyleReportLine(Skipped, Text(key))),
            .. report.NotBroughtOver.Select(key => new StudioStyleReportLine(NotBroughtOver, Text(key))),
        ];
    }

    /// <summary>The report as lines of "Bucket: text", one per entry.</summary>
    public static string ToPlainText(StudioStyleFromScreenshotReport report) =>
        string.Join('\n', Describe(report).Select(line => $"{line.Bucket}: {line.Text}"));

    public static string Text(string key) => key switch
    {
        "background" => "Background colors",
        "aspect" => "Frame shape",
        "arrow" => "Arrow color",
        "line" => "Line color",
        "pointer" => "Pointer color and opacity",
        "shape" => "Shape outline and fill",
        "callout" => "Callout box and text colors",
        "text" => "Text box and text colors",
        "padding" => "Padding around the screen, scaled to a video frame",
        "corners" => "Screen corner roundness, scaled to a video frame",
        "shadow" => "Screen shadow, scaled to a video frame",
        "backgroundKeep" => "Background: the screenshot style keeps the picture, so the built-in background stays",
        "backgroundTranslucent" => "Background: a see-through background is not used in video, so the built-in background stays",
        "backgroundNone" => "Background: the screenshot style has none, so the built-in background stays",
        "calloutNoBox" => "Callout colors: the screenshot style's callout has no box",
        "textNoBox" => "Text box colors: the screenshot style's text has no box",
        "strokeWidths" => "Line widths",
        "outlines" => "Outlines of text",
        "fonts" => "Fonts",
        "counters" => "Number counters",
        "pointers" => "Pointer shapes, outlines and shadows",
        "pens" => "Pens and highlighters",
        "lens" => "Magnify lenses",
        "emoji" => "Emoji",
        "redaction" => "Redaction looks",
        _ => key,
    };
}
