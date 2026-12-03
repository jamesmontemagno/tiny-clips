using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using TinyClips.Core.Editing;
using Windows.Foundation;
using Windows.UI.Text;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>Source-pixel DirectWrite metrics shared by the dialog, interactive layout and export.</summary>
internal static class CalloutTextMetrics
{
    public static CanvasTextFormat Format(string family, double size, bool bold, bool italic) => new()
    {
        FontSize = (float)size, FontFamily = family,
        FontWeight = bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
        FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
        HorizontalAlignment = CanvasHorizontalAlignment.Center,
        WordWrapping = CanvasWordWrapping.Wrap,
    };

    private static CanvasTextLayout Layout(ScreenshotAnnotation a, double width, bool wrap)
    {
        using var format = Format(a.FontFamily, a.FontSize, a.Bold, a.Italic);
        if (!wrap) format.WordWrapping = CanvasWordWrapping.NoWrap;
        var layout = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), a.Text, format, (float)width, 0);
        if (a.Underline) layout.SetUnderline(0, a.Text.Length, true);
        if (a.Strikethrough) layout.SetStrikethrough(0, a.Text.Length, true);
        return layout;
    }

    public static double NaturalWidth(ScreenshotAnnotation a)
    {
        using var layout = Layout(a, 0, wrap: false);
        return WidestLine(layout);
    }

    private static double WidestLine(CanvasTextLayout layout)
    {
        var center = layout.RequestedSize.Width / 2d;
        var ink = layout.DrawBounds;
        // A zero-width NoWrap layout straddles x=0; each wrapped line straddles the
        // requested midpoint. Include both advance and actual ink around that same axis.
        return Math.Max(layout.LayoutBounds.Width, 2 * Math.Max(center - ink.Left, ink.Right - center));
    }

    public static CalloutMeasurement? Measure(ScreenshotAnnotation a, double bodyWidth)
    {
        var width = CalloutGeometry.TextArea(new(0, 0, bodyWidth, 0), a.CalloutShape, a.TextBoxStyle).Width;
        if (width <= 0) return null;
        using var layout = Layout(a, width, wrap: true);
        var insets = new CalloutInkInsets();
        for (var pass = 0; pass < 4; pass++)
        {
            var ink = layout.DrawBounds;
            var overhang = Math.Max(-ink.Left, ink.Right - layout.RequestedSize.Width);
            if (overhang <= insets.Left + .01)
            {
                insets = insets with { Top = Math.Max(0, -ink.Top) };
                var contentHeight = Math.Max(layout.LayoutBounds.Height, ink.Bottom) + insets.Top;
                var h = Math.Ceiling(CalloutGeometry.BodyExtent(contentHeight, a.CalloutShape, a.TextBoxStyle));
                var explicitLines = 1 + a.Text.ReplaceLineEndings("\n").Count(c => c == '\n');
                return new(Math.Max(a.CalloutMinimumHeight, h), insets, layout.LineCount > explicitLines,
                    WidestLine(layout), layout.LineCount);
            }
            // Reserve room for overhanging glyphs without losing ink outside the safe area.
            insets = new(overhang, overhang, 0);
            var wrapWidth = width - insets.Left - insets.Right;
            if (wrapWidth <= 0) break;
            layout.RequestedSize = new Size((float)wrapWidth, 0);
        }
        return null;
    }
}
