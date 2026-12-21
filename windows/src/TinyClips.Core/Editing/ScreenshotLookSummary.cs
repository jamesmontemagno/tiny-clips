using System.Globalization;

namespace TinyClips.Core.Editing;

/// <summary>The quiet line under a saved screenshot style's name: what its canvas changes.</summary>
public static class ScreenshotLookSummary
{
    public static string Describe(ScreenshotLookStyle style)
    {
        var canvas = style.Canvas;
        var parts = new List<string>
        {
            canvas.Backdrop switch
            {
                LookBackdrop.Solid => "Solid backdrop",
                LookBackdrop.Gradient => "Gradient backdrop",
                LookBackdrop.Keep => "Keeps your background",
                _ => "No backdrop",
            },
        };
        var frame = canvas.Frame.Preset switch
        {
            ExportFramePreset.Square => "1:1",
            ExportFramePreset.LandscapeFourByThree => "4:3",
            ExportFramePreset.LandscapeSixteenByNine => "16:9",
            ExportFramePreset.PortraitThreeByFour => "3:4",
            ExportFramePreset.PortraitNineBySixteen => "9:16",
            _ => null,
        };
        if (frame is not null) parts.Add(frame);
        if (Pixels(canvas.Padding) is { } padding) parts.Add($"{padding} px padding");
        if (Pixels(canvas.Corners) is { } corners) parts.Add($"{corners} px corners");
        if (canvas.Shadow > 0) parts.Add("Shadow");
        return string.Join(" · ", parts);
    }

    private static string? Pixels(double value) =>
        Math.Round(value) is var rounded and > 0 ? rounded.ToString("0", CultureInfo.InvariantCulture) : null;
}
