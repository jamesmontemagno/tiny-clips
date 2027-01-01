#if WINDOWS
using Windows.UI;
#endif

namespace TinyClips.Core.Editing;

public sealed record ScreenshotLook(Guid Id, string Name, ScreenshotLookStyle Style);

public sealed record ScreenshotLookStyle(ScreenshotLookCanvas Canvas, ScreenshotLookTools Tools)
{
    internal bool IsValid => Canvas is { IsValid: true } && Tools is { IsValid: true };
}

public enum LookBackdrop { None, Solid, Gradient, Keep }

public sealed record ScreenshotLookCanvas(
    LookBackdrop Backdrop, Color? Primary, Color? Secondary, double? Direction,
    double Padding, double Corners, double Shadow, LookFrame Frame)
{
    // Keep is a paint instruction, never an image reference. The other decorations still apply.
    public ScreenshotLookCanvas Over(ScreenshotLookCanvas current) =>
        Backdrop == LookBackdrop.Keep || current.Backdrop == LookBackdrop.Keep
            ? current with { Padding = Padding, Corners = Corners, Shadow = Shadow, Frame = Frame }
            : this;

    internal bool IsValid =>
        Padding is >= 0 and <= 160 && Corners is >= 0 and <= 60 && Shadow is >= 0 and <= 40
        && Frame is { IsValid: true }
        && Backdrop switch
        {
            LookBackdrop.None or LookBackdrop.Keep => Primary is null && Secondary is null && Direction is null,
            LookBackdrop.Solid => Primary.HasValue && Secondary is null && Direction is null,
            LookBackdrop.Gradient => Primary.HasValue && Secondary.HasValue && Direction is >= 0 and <= 360,
            _ => false,
        };
}

/// <summary>Null text swatches follow the ink and the receiving label's automatic contrast.</summary>
public sealed record ScreenshotLookMarks(
    Color Ink, double Width, Color Fill, Color Outline, double OutlineWidth, Color Numeral,
    Color? Foreground, Color? BoxFill, Color? BoxBorder)
{
    public StrokeGradient? Gradient { get; init; }
    public AnnotationGradient? StrokeGradient { get; init; }
    public AnnotationGradient? FillGradient { get; init; }

    public (TextBoxStyle Style, Color Color) TextPaint(TextBoxStyle box, CalloutShape? shape, double fontSize)
    {
        var hasFill = box.BackgroundColor.A > 0;
        var hasBorder = box.BorderWidth > 0 && box.BorderColor.A > 0;
        var starter = CalloutAppearance.Starter(shape, Ink, fontSize);
        var fill = box.BackgroundColor;
        var border = box.BorderColor;
        if (hasFill)
            fill = BoxFill ?? (shape.HasValue && !box.Overrides.HasFlag(TextStyleOverrides.Background)
                ? starter.Style.BackgroundColor : fill);
        if (hasBorder)
            border = BoxBorder ?? (shape.HasValue && !box.Overrides.HasFlag(TextStyleOverrides.Border)
                ? starter.Style.BorderColor : border);

        var foreground = Foreground ?? (fill.A > 0 ? TextBoxStyle.ContrastTextColor(fill, fontSize) : Ink);
        var fields = box.Overrides & ~TextStyleOverrides.Foreground;
        if (Foreground.HasValue) fields |= TextStyleOverrides.Foreground;
        if (hasFill && BoxFill.HasValue) fields |= TextStyleOverrides.Background;
        if (hasBorder && BoxBorder.HasValue) fields |= TextStyleOverrides.Border;
        return (box with
        {
            BackgroundColor = fill,
            BorderColor = border,
            Overrides = fields,
            Preset = (hasFill || hasBorder) && (fill != starter.Style.BackgroundColor
                || border != starter.Style.BorderColor || foreground != starter.TextColor)
                ? TextBoxPreset.Custom : box.Preset,
        }, foreground);
    }

    /// <summary>Counting and applying use the same paint-only comparison. Never remeasure text or paths.</summary>
    public bool Restyle(ScreenshotAnnotation mark, bool apply)
    {
        switch (mark.Tool)
        {
            case EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Arrow or EditTool.Line or EditTool.Pen:
                var fillable = mark.Tool.UsesFill(mark.Shape);
                var outlined = mark.Tool.UsesOutline();
                var gradient = mark.Tool.UsesGradient() ? Gradient : null;
                var strokeGradient = mark.Tool.UsesGradient() ? StrokeGradient : null;
                var fillGradient = fillable ? FillGradient : null;
                if (mark.StrokeGradient == strokeGradient && mark.FillGradient == fillGradient
                    && mark.Gradient == gradient && mark.Color == Ink && mark.Thickness == Width
                    && (!fillable || mark.FillColor == Fill || (mark.FillColor.A == 0 && Fill.A == 0))
                    && (!outlined || (mark.OutlineWidth == OutlineWidth && (OutlineWidth == 0 || mark.OutlineColor == Outline))))
                    return false;
                if (apply)
                {
                    mark.Color = Ink;
                    mark.Gradient = gradient;
                    mark.StrokeGradient = strokeGradient;
                    mark.FillGradient = fillGradient;
                    mark.Thickness = Width;
                    if (fillable) mark.FillColor = Fill;
                    if (outlined)
                    {
                        mark.OutlineColor = Outline;
                        mark.OutlineWidth = OutlineWidth;
                    }
                }
                return true;
            case EditTool.Counter:
                if (mark.Color == Ink && mark.TextColor == Numeral) return false;
                if (apply)
                {
                    mark.Color = Ink;
                    mark.TextColor = Numeral;
                }
                return true;
            case EditTool.Text or EditTool.Callout:
                var (box, color) = TextPaint(mark.TextBoxStyle, mark.TextShape, mark.FontSize);
                if (mark.Color == color && mark.TextBoxStyle.BackgroundColor == box.BackgroundColor
                    && mark.TextBoxStyle.BorderColor == box.BorderColor) return false;
                if (apply)
                {
                    mark.Color = color;
                    mark.TextBoxStyle = box;
                }
                return true;
            default:
                return false;
        }
    }
}
