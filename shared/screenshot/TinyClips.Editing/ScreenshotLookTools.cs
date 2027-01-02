using System.Text.Json.Serialization;
#if WINDOWS
using Windows.UI;
#endif

namespace TinyClips.Core.Editing;

/// <summary>Next-mark defaults only. Records (including the fixed sets of variants) compare by
/// value, so reloading, stale draft detection and undo don't depend on collection identity.</summary>
public sealed record LookStroke(Color Ink, double Width, Color? Fill, bool HasFill,
    StrokeAlignment Position, StrokeJoin Join, StrokeCap Start, StrokeCap End, Color Outline, double OutlineWidth)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StrokeGradient? Gradient { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnnotationGradient? StrokeGradient { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnnotationGradient? FillGradient { get; init; }

#if WINDOWS
    public const int MaximumWidth = 40;
#else
    public const int MaximumWidth = 256;
#endif

    internal bool IsValid(bool fillable) => Width is >= 1 and <= MaximumWidth && OutlineWidth is >= 0 and <= 20
        && (Gradient is not { } gradient || Enum.IsDefined(gradient))
        && Enum.IsDefined(Position) && Enum.IsDefined(Join) && Enum.IsDefined(Start) && Enum.IsDefined(End)
        && (fillable ? Fill.HasValue && (!HasFill || Fill.Value.A != 0) : Fill is null && !HasFill);

    public Color VisibleFill => HasFill ? Fill.GetValueOrDefault() : default;
}

public sealed record LookStrokes(LookStroke Rectangle, LookStroke Ellipse, LookStroke Star, LookStroke Triangle,
    LookStroke Diamond, LookStroke Polygon, LookStroke Heart, LookStroke Checkmark, LookStroke XMark,
    LookStroke Arrow, LookStroke Line, LookStroke Pen)
{
    public LookStroke For(EditTool tool, ShapeKind kind) => tool switch
    {
        EditTool.Arrow => Arrow,
        EditTool.Line => Line,
        EditTool.Pen => Pen,
        EditTool.Ellipse => Ellipse,
        EditTool.Shape => kind switch
        {
            ShapeKind.Ellipse => Ellipse, ShapeKind.Star => Star, ShapeKind.Triangle => Triangle,
            ShapeKind.Diamond => Diamond, ShapeKind.Polygon => Polygon, ShapeKind.Heart => Heart,
            ShapeKind.Checkmark => Checkmark, ShapeKind.XMark => XMark, _ => Rectangle,
        },
        _ => Rectangle,
    };

    public LookStrokes With(EditTool tool, ShapeKind kind, LookStroke stroke) => tool switch
    {
        EditTool.Arrow => this with { Arrow = stroke },
        EditTool.Line => this with { Line = stroke },
        EditTool.Pen => this with { Pen = stroke },
        EditTool.Ellipse => this with { Ellipse = stroke },
        EditTool.Shape => kind switch
        {
            ShapeKind.Ellipse => this with { Ellipse = stroke }, ShapeKind.Star => this with { Star = stroke },
            ShapeKind.Triangle => this with { Triangle = stroke }, ShapeKind.Diamond => this with { Diamond = stroke },
            ShapeKind.Polygon => this with { Polygon = stroke }, ShapeKind.Heart => this with { Heart = stroke },
            ShapeKind.Checkmark => this with { Checkmark = stroke }, ShapeKind.XMark => this with { XMark = stroke },
            _ => this with { Rectangle = stroke },
        },
        _ => this with { Rectangle = stroke },
    };

    internal bool IsValid => Enum.GetValues<ShapeKind>().All(k => For(EditTool.Shape, k)?.IsValid(k.IsFillable()) == true)
        && Arrow?.IsValid(false) == true && Line?.IsValid(false) == true && Pen?.IsValid(false) == true && Pen.Gradient is null;
}

public sealed record LookText(Color Accent, Color? Foreground, TextBoxStyle Box, string Font, double Size,
    bool Bold, bool Italic, bool Underline, bool Strikethrough, double? PointerWidth)
{
    public Color Color => Foreground ?? (Box.BackgroundColor.A > 0 ? TextBoxStyle.ContrastTextColor(Box.BackgroundColor, Size) : Accent);

    internal bool IsValid => !string.IsNullOrWhiteSpace(Font) && Font.Length <= 128 && !Font.Any(char.IsControl)
        && Font.IndexOfAny(['/', '\\', ':', '#']) < 0 && Size is >= 8 and <= 400
        && Enum.IsDefined(Box.Preset) && (Box.Overrides & ~TextStyleOverrides.All) == 0
        && Box.Overrides.HasFlag(TextStyleOverrides.Foreground) == Foreground.HasValue
        && Box.Padding is >= 0 and <= TextBoxStyle.MaximumPadding
        && Box.CornerRadius is >= 0 and <= TextBoxStyle.MaximumCornerRadius
        && Box.BorderWidth is >= 0 and <= TextBoxStyle.MaximumBorderWidth
        && PointerWidth is null or >= 0 and <= 120;
}

public sealed record LookLabels(LookText Plain, LookText Rectangle, LookText Oval, LookText Thought)
{
    public LookText For(CalloutShape? shape) => shape switch
    {
        CalloutShape.Rectangle => Rectangle, CalloutShape.Oval => Oval, CalloutShape.Thought => Thought, _ => Plain,
    };

    public LookLabels With(CalloutShape? shape, LookText text) => shape switch
    {
        CalloutShape.Rectangle => this with { Rectangle = text }, CalloutShape.Oval => this with { Oval = text },
        CalloutShape.Thought => this with { Thought = text }, _ => this with { Plain = text },
    };
}

public sealed record LookCounter(Color Ink, Color Numeral, double Scale);
public sealed record LookFrame(ExportFramePreset Preset, ExportHorizontalAlignment Horizontal,
    ExportVerticalAlignment Vertical, bool Expand, BackgroundImagePlacement Placement)
{
    public static LookFrame Default { get; } = new(ExportFramePreset.Original, ExportHorizontalAlignment.Center,
        ExportVerticalAlignment.Center, true, BackgroundImagePlacement.Fill);
    internal bool IsValid => Enum.IsDefined(Preset) && Enum.IsDefined(Horizontal) && Enum.IsDefined(Vertical) && Enum.IsDefined(Placement);
}

public sealed record ScreenshotLookTools(LookStrokes Strokes, ShapeOptions Shapes, double Radius,
    ArrowShapeOptions Arrow, LookLabels Labels, LookCounter Counter, PointerAppearance Pointer, double PointerSize,
    MagnifyLens Lens, double LensSize, string Emoji, RedactionStyle Redaction, RedactionLevel Strength)
{
    public static ScreenshotLookTools Default { get; } = CreateDefault();
    public ScreenshotImageAppearance Image { get; init; } = new();

    private static ScreenshotLookTools CreateDefault()
    {
        var red = Color.FromArgb(255, 255, 0, 0);
        var stroke = new LookStroke(red, 6, null, false, StrokeAlignment.Center, AnnotationStroke.DefaultJoin,
            AnnotationStroke.DefaultCap, AnnotationStroke.DefaultCap, Color.FromArgb(255, 0, 0, 0), 0);
        var closed = stroke with { Fill = Color.FromArgb(96, 255, 213, 0) };
        var outlined = stroke with { Position = StrokeAlignment.Outside };
        LookText Label(CalloutShape? shape) => new(red, null, CalloutAppearance.Starter(shape, red, 28).Style,
            "Segoe UI", 28, false, false, false, false, null);
        return new(new(closed, closed, closed, closed, closed, closed, closed, stroke, stroke, outlined, outlined, stroke),
            ShapeOptions.Default, 0, ArrowShapeOptions.Classic,
            new(Label(null), Label(CalloutShape.Rectangle), Label(CalloutShape.Oval), Label(CalloutShape.Thought)),
            new(red, Color.FromArgb(255, 255, 255, 255), 1), PointerAppearance.Default, PointerGeometry.DefaultSidePixels,
            MagnifyLens.Default, MagnifyLens.DefaultSizePercent, EmojiAnnotationMath.DefaultEmoji, RedactionStyle.Blur, RedactionLevel.Medium);
    }

    internal bool IsValid => Strokes is { IsValid: true } && Radius is >= 0 and <= ShapeGeometry.MaximumCornerRadius
        && Shapes.StarPoints is >= ShapeOptions.MinimumStarPoints and <= ShapeOptions.MaximumStarPoints
        && Shapes.StarInnerRatio is >= ShapeOptions.MinimumStarInnerRatio and <= ShapeOptions.MaximumStarInnerRatio
        && Shapes.PolygonSides is >= ShapeOptions.MinimumPolygonSides and <= ShapeOptions.MaximumPolygonSides
        && Arrow.Bend is >= ArrowShapeOptions.MinimumBend and <= ArrowShapeOptions.MaximumBend
        && Arrow.StartWidthScale is >= ArrowShapeOptions.MinimumWidthScale and <= ArrowShapeOptions.MaximumWidthScale
        && Arrow.EndWidthScale is >= ArrowShapeOptions.MinimumWidthScale and <= ArrowShapeOptions.MaximumWidthScale
        && Arrow.HeadScale is >= ArrowShapeOptions.MinimumHeadScale and <= ArrowShapeOptions.MaximumHeadScale
        && Labels is { Plain.IsValid: true, Rectangle.IsValid: true, Oval.IsValid: true, Thought.IsValid: true }
        && Counter is { Scale: >= 0.5 and <= 4 } && PointerSize is >= EmojiAnnotationMath.MinimumSidePixels and <= 1000
        && Enum.IsDefined(Pointer.Style) && Pointer.StrokeWidth is >= 0 and <= 20 && Pointer.Opacity is >= 0 and <= 1
        && Pointer.Shadow with { Enabled = true } == PointerShadow.Default
        && Lens.Zoom is >= MagnifyLens.MinimumZoom and <= MagnifyLens.MaximumZoom && LensSize is >= 5 and <= 100
        && Emoji is { Length: > 0 and <= 64 } && EmojiAnnotationMath.ExtractEmoji(Emoji) == Emoji
        && Image is { IsValid: true } && Enum.IsDefined(Redaction) && Enum.IsDefined(Strength);

    // An editor can be older than the remembered defaults. Only copy the settings it edited.
    internal ScreenshotLookTools RememberChanges(ScreenshotLookTools before, ScreenshotLookTools after)
    {
        static T Changed<T>(T saved, T old, T next) => EqualityComparer<T>.Default.Equals(old, next) ? saved : next;

        var strokes = Strokes;
        foreach (var tool in new[] { EditTool.Shape, EditTool.Arrow, EditTool.Line, EditTool.Pen })
        foreach (var kind in tool == EditTool.Shape ? Enum.GetValues<ShapeKind>() : [ShapeKind.Rectangle])
        {
            var old = before.Strokes.For(tool, kind);
            var next = after.Strokes.For(tool, kind);
            if (old == next) continue;
            var saved = strokes.For(tool, kind);
            strokes = strokes.With(tool, kind, saved with
            {
                Ink = Changed(saved.Ink, old.Ink, next.Ink),
                Gradient = Changed(saved.Gradient, old.Gradient, next.Gradient),
                StrokeGradient = Changed(saved.StrokeGradient, old.StrokeGradient, next.StrokeGradient),
                FillGradient = Changed(saved.FillGradient, old.FillGradient, next.FillGradient),
                Width = Changed(saved.Width, old.Width, next.Width),
                Fill = Changed(saved.Fill, old.Fill, next.Fill),
                HasFill = Changed(saved.HasFill, old.HasFill, next.HasFill),
                Position = Changed(saved.Position, old.Position, next.Position),
                Join = Changed(saved.Join, old.Join, next.Join),
                Start = Changed(saved.Start, old.Start, next.Start),
                End = Changed(saved.End, old.End, next.End),
                Outline = Changed(saved.Outline, old.Outline, next.Outline),
                OutlineWidth = Changed(saved.OutlineWidth, old.OutlineWidth, next.OutlineWidth),
            });
        }

        var shadow = Image.DropShadow;
        var previousShadow = before.Image.DropShadow;
        var newShadow = after.Image.DropShadow;
        return this with
        {
            Strokes = strokes,
            Shapes = new ShapeOptions(
                Changed(Shapes.StarPoints, before.Shapes.StarPoints, after.Shapes.StarPoints),
                Changed(Shapes.StarInnerRatio, before.Shapes.StarInnerRatio, after.Shapes.StarInnerRatio),
                Changed(Shapes.PolygonSides, before.Shapes.PolygonSides, after.Shapes.PolygonSides)),
            Radius = Changed(Radius, before.Radius, after.Radius),
            Arrow = Changed(Arrow, before.Arrow, after.Arrow),
            Labels = new(
                Changed(Labels.Plain, before.Labels.Plain, after.Labels.Plain),
                Changed(Labels.Rectangle, before.Labels.Rectangle, after.Labels.Rectangle),
                Changed(Labels.Oval, before.Labels.Oval, after.Labels.Oval),
                Changed(Labels.Thought, before.Labels.Thought, after.Labels.Thought)),
            Counter = new(
                Changed(Counter.Ink, before.Counter.Ink, after.Counter.Ink),
                Changed(Counter.Numeral, before.Counter.Numeral, after.Counter.Numeral),
                Changed(Counter.Scale, before.Counter.Scale, after.Counter.Scale)),
            Pointer = Changed(Pointer, before.Pointer, after.Pointer),
            PointerSize = Changed(PointerSize, before.PointerSize, after.PointerSize),
            Image = Image with
            {
                Opacity = Changed(Image.Opacity, before.Image.Opacity, after.Image.Opacity),
                CornerRadius = Changed(Image.CornerRadius, before.Image.CornerRadius, after.Image.CornerRadius),
                DropShadow = new(
                    Changed(shadow.Enabled, previousShadow.Enabled, newShadow.Enabled),
                    Changed(shadow.Blur, previousShadow.Blur, newShadow.Blur),
                    Changed(shadow.Opacity, previousShadow.Opacity, newShadow.Opacity),
                    Changed(shadow.OffsetX, previousShadow.OffsetX, newShadow.OffsetX),
                    Changed(shadow.OffsetY, previousShadow.OffsetY, newShadow.OffsetY)),
            },
            Lens = Changed(Lens, before.Lens, after.Lens),
            LensSize = Changed(LensSize, before.LensSize, after.LensSize),
            Emoji = Changed(Emoji, before.Emoji, after.Emoji),
            Redaction = Changed(Redaction, before.Redaction, after.Redaction),
            Strength = Changed(Strength, before.Strength, after.Strength),
        };
    }

    /// <summary>Set shared paint on a complete set of tool defaults without changing geometry or typography.</summary>
    public ScreenshotLookTools WithPaint(ScreenshotLookMarks paint)
    {
        LookStroke Paint(LookStroke stroke, bool outlined = false) => stroke with
        {
            Ink = paint.Ink, Width = paint.Width, Gradient = paint.Gradient,
            StrokeGradient = paint.StrokeGradient,
            FillGradient = stroke.Fill.HasValue ? paint.FillGradient : null,
            HasFill = stroke.Fill.HasValue && paint.Fill.A > 0,
            Fill = stroke.Fill.HasValue && paint.Fill.A > 0 ? paint.Fill : stroke.Fill,
            Outline = outlined ? paint.Outline : stroke.Outline,
            OutlineWidth = outlined ? paint.OutlineWidth : stroke.OutlineWidth,
        };
        LookText Label(CalloutShape? shape)
        {
            var text = Labels.For(shape);
            return text with { Accent = paint.Ink, Foreground = paint.Foreground, Box = paint.TextPaint(text.Box, shape, text.Size).Style };
        }
        var strokes = Strokes with
        {
            Arrow = Paint(Strokes.Arrow, true), Line = Paint(Strokes.Line, true),
            Pen = Paint(Strokes.Pen) with { Gradient = null, StrokeGradient = null },
        };
        foreach (var kind in Enum.GetValues<ShapeKind>())
            strokes = strokes.With(EditTool.Shape, kind, Paint(strokes.For(EditTool.Shape, kind)));
        return this with
        {
            Strokes = strokes, Counter = Counter with { Ink = paint.Ink, Numeral = paint.Numeral },
            Labels = new(Label(null), Label(CalloutShape.Rectangle), Label(CalloutShape.Oval), Label(CalloutShape.Thought)),
        };
    }

    /// <summary>Use the receiving mark's kind, not the current tool or selection. Never copy
    /// a recipe's text metrics, arrow options, badge scale or privacy settings onto existing marks.</summary>
    public bool Restyle(ScreenshotAnnotation mark, bool apply)
    {
        if (mark.Tool == EditTool.Image)
        {
            if (mark.ImageAppearance == Image) return false;
            if (apply) mark.ImageAppearance = Image;
            return true;
        }
        if (mark.Tool is EditTool.Redact or EditTool.Magnify or EditTool.Spotlight or EditTool.Emoji or EditTool.Pointer) return false;
        var stroke = Strokes.For(mark.Tool, mark.Shape);
        var text = Labels.For(mark.TextShape);
        var ink = mark.Tool switch
        {
            EditTool.Counter => Counter.Ink, EditTool.Text or EditTool.Callout => text.Accent, _ => stroke.Ink,
        };
        var box = text.Box;
        var paint = new ScreenshotLookMarks(ink, stroke.Width, stroke.VisibleFill, stroke.Outline, stroke.OutlineWidth,
            Counter.Numeral, text.Foreground,
            box.BackgroundColor.A > 0 || box.Overrides.HasFlag(TextStyleOverrides.Background) ? box.BackgroundColor : null,
            box.BorderWidth > 0 || box.Overrides.HasFlag(TextStyleOverrides.Border) ? box.BorderColor : null)
        {
            Gradient = stroke.Gradient, StrokeGradient = stroke.StrokeGradient, FillGradient = stroke.FillGradient,
        };
        return paint.Restyle(mark, apply);
    }
}
