using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;
using TinyClips.Core.Editing;

namespace TinyClips.App.ScreenshotEditor;

internal enum AnnotationResizeHandle
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    LensRim,
}

/// <summary>
/// One annotation in image-pixel coordinates. Mutable in place so the editor canvas can retain a
/// live visual per instance and update it during drags instead of rebuilding the overlay.
/// </summary>
internal sealed class Annotation : ScreenshotAnnotation
{
    // Inspector-only memory for toggling this shape's fill off and back on.
    public Color? LastVisibleFill { get; set; }

    // Cached blurred preview for redaction annotations (invalidated on move / level change).
    public SoftwareBitmapSource? RedactPreview { get; set; }
    public Rect RedactPreviewBounds { get; set; }
    public RedactionLevel RedactPreviewLevel { get; set; }
    public RedactionStyle RedactPreviewStyle { get; set; }
}

internal sealed record BackgroundPreset(string Id, string Label, ExportBackgroundStyle Style, Color Primary, Color? Secondary);

internal readonly record struct AnnotationText(string Text, string FontFamily, double FontSize, Color Color,
    bool Bold, bool Italic, bool Underline, bool Strikethrough, TextBoxStyle Style, CalloutShape? Shape,
    double PointerWidth, bool HasExplicitPointerWidth)
{
    public void ApplyTo(ScreenshotAnnotation annotation)
    {
        annotation.Text = Text;
        annotation.FontFamily = FontFamily;
        annotation.FontSize = FontSize;
        annotation.Color = Color;
        annotation.Bold = Bold;
        annotation.Italic = Italic;
        annotation.Underline = Underline;
        annotation.Strikethrough = Strikethrough;
        annotation.TextBoxStyle = Style;
        annotation.PointerWidth = PointerWidth;
        annotation.HasExplicitCalloutPointerWidth = HasExplicitPointerWidth;
    }
}

/// <summary>Font choices shared by the text-entry dialog and the inspector's font combo.</summary>
internal static class EditorFonts
{
    public static readonly string[] Choices =
    {
        "Segoe UI",
        "Segoe UI Semibold",
        "Arial",
        "Calibri",
        "Cambria",
        "Comic Sans MS",
        "Consolas",
        "Courier New",
        "Georgia",
        "Impact",
        "Times New Roman",
        "Trebuchet MS",
        "Verdana",
    };
}
