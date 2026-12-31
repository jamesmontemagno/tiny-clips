using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio;

/// <summary>A point in canvas pixels, with its origin at the top left.</summary>
public readonly record struct StudioPoint(double X, double Y);

/// <summary>The kinds of annotation this version draws. Any other is kept in the project and not drawn.</summary>
public static class StudioAnnotationKinds
{
    public const string Arrow = "arrow";
    public const string Callout = "callout";
    public const string Text = "text";
    public const string Rectangle = "rectangle";
    public const string Ellipse = "ellipse";
    public const string Redact = "redact";
    public const string Emoji = "emoji";
    public const string Magnify = "magnify";
    public const string Image = "image";
    public const string Video = "video";
    public const string Star = "star";
    public const string Triangle = "triangle";
    public const string Diamond = "diamond";
    public const string Polygon = "polygon";
    public const string Heart = "heart";
    public const string Checkmark = "checkmark";
    public const string XMark = "xmark";
    public const string Pointer = "pointer";
    public const string Line = "line";

    /// <summary>Tints everything outside an opening, a rectangle or an ellipse. An area, but not a shape.</summary>
    public const string Spotlight = "spotlight";

    /// <summary>Every outlined shape, in the order the add menu lists them.</summary>
    public static readonly IReadOnlyList<string> Shapes = [Rectangle, Ellipse, Star, Triangle, Diamond, Polygon, Heart, Checkmark, XMark];

    public static bool IsKnown(string? kind) => kind is Arrow or Line or Callout or Text or Pointer or Redact or Emoji or Magnify or Image or Video or Spotlight || IsShape(kind);

    /// <summary>Whether a kind runs from a point to a second point set by an offset: an arrow, a line, and a callout's box.</summary>
    public static bool HasOffset(string? kind) => kind is Arrow or Line or Callout;

    /// <summary>Whether a kind is a stroke between two points: an arrow or a line.</summary>
    public static bool IsStroke(string? kind) => kind is Arrow or Line;

    public static bool CanUseStrokeGradient(string? kind) => IsStroke(kind) || IsShape(kind);

    /// <summary>Whether a kind is an outlined shape stretched to its area: a rectangle, an ellipse, a star and the rest.</summary>
    public static bool IsShape(string? kind) => kind is Rectangle or Ellipse or Star or Triangle or Diamond or Polygon or Heart or Checkmark or XMark;

    /// <summary>Whether a shape can be filled. A checkmark and an X mark are open strokes and never are.</summary>
    public static bool IsFillable(string? kind) => IsShape(kind) && kind is not (Checkmark or XMark);

    /// <summary>Whether a kind covers an area (a shape or a redaction) instead of pointing at a place.</summary>
    public static bool IsArea(string? kind) => IsShape(kind) || kind is Redact or Spotlight || IsMedia(kind);

    /// <summary>Whether a kind draws a file the project registers: an image or a video, aspect-locked and placed like one another.</summary>
    public static bool IsMedia(string? kind) => kind is Image or Video;

    public static TinyClips.Core.Editing.ShapeKind? ToShapeKind(string? kind) =>
        IsShape(kind) && TinyClips.Core.Editing.ShapeGeometry.TryParseSettingId(kind, out var shape) ? shape : null;
}

/// <summary>
/// One annotation at one moment, in canvas pixels, before any text is measured (section 6.10 of
/// the project format). The arrow's values are 0 for a box, and the box's are 0 for an arrow.
/// </summary>
/// <param name="Index">Its place in the clip's annotation list.</param>
/// <param name="Anchor">What an arrow or a callout points at, or the center of a text box.</param>
/// <param name="BoxCenter">Where the box of a callout or a text is centered before it is pushed inside the canvas.</param>
public readonly record struct StudioResolvedAnnotation(
    int Index,
    string Kind,
    double Opacity,
    string Fill,
    string TextColor,
    StudioPoint Anchor,
    double Stroke,
    StudioPoint Tail,
    StudioPoint HeadBase,
    double HalfWidth,
    bool HasShaft,
    StudioPoint BoxCenter,
    double Font,
    double MaxTextWidth,
    double Radius,
    string Text)
{
    public bool IsArrow => Kind == StudioAnnotationKinds.Arrow;
    public double ArrowBend { get; init; }
    public string? GradientEnd { get; init; }
    public double? GradientAngle { get; init; }
    public AnnotationGradient? FillGradient { get; init; }
    public string? OutlineColor { get; init; }
    public bool HasEffect => GradientEnd is not null || OutlineColor is not null;
    public double Rim => OutlineColor is null ? 0 : Math.Max(Stroke * 0.35, Font * 0.11);

    /// <summary>Whether it is a straight stroke with no head.</summary>
    public bool IsLine => Kind == StudioAnnotationKinds.Line;

    /// <summary>Whether it runs from <see cref="Anchor"/> to <see cref="Tail"/>: an arrow or a line.</summary>
    public bool IsStroke => IsArrow || IsLine;

    /// <summary>Whether it is a mouse cursor, which is drawn with no box around it.</summary>
    public bool IsPointer => Kind == StudioAnnotationKinds.Pointer;

    /// <summary>Which cursor a pointer is. Meaningless for any other kind.</summary>
    public StudioPointerStyle PointerStyle { get; init; }

    /// <summary>The side of the unit square a pointer is drawn in, in canvas pixels. 0 for any other kind.</summary>
    public double PointerSide { get; init; }

    /// <summary>Whether it covers <see cref="Rect"/> (a rectangle, an ellipse or a redaction).</summary>
    public bool IsArea => StudioAnnotationKinds.IsArea(Kind);

    /// <summary>Bounds of a shape, a redaction or the circular lens.</summary>
    public StudioFrameRect Rect { get; init; }

    public TinyClips.Core.Editing.MagnifyLens Lens { get; init; }

    /// <summary>The inside of a rectangle or an ellipse in <c>#RRGGBB</c>, or empty when it has none.</summary>
    public string ShapeFill { get; init; } = string.Empty;

    public double ShapeFillOpacity { get; init; }

    /// <summary>How opaque a text box's fill is, 0 to 1, or the whole of a pointer or a line. Always 1 for other kinds.</summary>
    public double FillOpacity { get; init; } = 1;

    /// <summary>A star's points and pointiness and a polygon's sides, clamped.</summary>
    public TinyClips.Core.Editing.ShapeOptions ShapeOptions { get; init; } = TinyClips.Core.Editing.ShapeOptions.Default;

    public StudioRedactStyle RedactStyle { get; init; }

    /// <summary>The blur's standard deviation, or the side of a pixelation's cells, in canvas pixels. 0 for a solid redaction.</summary>
    public double RedactAmount { get; init; }

    /// <summary>Whether it is an emoji, which is drawn in color with no box around it.</summary>
    public bool IsEmoji => Kind == StudioAnnotationKinds.Emoji;

    /// <summary>Whether an emoji or a pointer has a drop shadow under it.</summary>
    public bool HasShadow { get; init; }
    public double Rotation { get; init; }
    public string? MediaSourceId { get; init; }

    /// <summary>The outline of a callout's bubble. Always the rectangle for any other kind.</summary>
    public StudioCalloutShape CalloutShape { get; init; }

    /// <summary>Whether it tints everything outside its <see cref="Rect"/>.</summary>
    public bool IsSpotlight => Kind == StudioAnnotationKinds.Spotlight;

    /// <summary>The opening of a spotlight. Meaningless for any other kind.</summary>
    public StudioSpotlightShape SpotlightShape { get; init; }

    /// <summary>A spotlight's tint in capital <c>#RRGGBB</c>. Empty for any other kind.</summary>
    public string SpotlightColor { get; init; } = string.Empty;

    /// <summary>How opaque a spotlight's tint is, 0 to 1, before <see cref="Opacity"/>.</summary>
    public double SpotlightOpacity { get; init; }

    /// <summary>Whether a spotlight tints the background, or only the screen and the camera.</summary>
    public bool SpotlightIncludeBackground { get; init; }
}

/// <summary>What a pointer can take hold of on an annotation in the preview.</summary>
public enum StudioAnnotationPart
{
    /// <summary>What an arrow or a callout points at.</summary>
    Tip,

    /// <summary>The far end of an arrow.</summary>
    Tail,

    /// <summary>A whole arrow, by its shaft.</summary>
    Body,

    /// <summary>The box of a callout or a text, or the whole of an area.</summary>
    Box,

    /// <summary>A corner of an area.</summary>
    TopLeft,

    /// <summary>A corner of an area.</summary>
    TopRight,

    /// <summary>A corner of an area.</summary>
    BottomLeft,

    /// <summary>A corner of an area.</summary>
    BottomRight,
    Rotate,
    LensRim,
    Bend,
}

/// <summary>Where a drag leaves an annotation, in the numbers of the project, and whether it has settled on a center line of the canvas.</summary>
public readonly record struct StudioAnnotationMove(
    double X,
    double Y,
    double OffsetX,
    double OffsetY,
    bool IsOnVerticalCenter,
    bool IsOnHorizontalCenter)
{
    /// <summary>The width an area has after the drag. Null for any other kind.</summary>
    public double? Width { get; init; }

    /// <summary>The height an area has after the drag. Null for any other kind.</summary>
    public double? Height { get; init; }
    public double? Scale { get; init; }
    public double? Rotation { get; init; }
    public double? ArrowBend { get; init; }
    public double? Diameter { get; init; }
}

/// <summary>One annotation on the picture, in canvas pixels, for a pointer to take hold of.</summary>
/// <param name="Tip">What an arrow or a callout points at, or the center of a text box.</param>
/// <param name="Tail">The far end of an arrow, which has no <paramref name="Box"/>.</param>
/// <param name="Box">The box of a callout or a text, which has no <paramref name="Tail"/>.</param>
public readonly record struct StudioAnnotationHandle(
    int Index,
    string Kind,
    StudioPoint Tip,
    StudioPoint? Tail,
    double Stroke,
    StudioFrameRect? Box,
    double Radius)
{
    public double Rotation { get; init; }
    public double ArrowBend { get; init; }

    /// <summary>The outline of a callout's box, which an oval or a thought bubble fills as an ellipse or a cloud does.</summary>
    public StudioCalloutShape CalloutShape { get; init; }
}

/// <summary>Where a box goes once its text has been measured. The pointer is the two points of its base, when it has one.</summary>
/// <remarks>
/// An oval or a thought bubble has no base points: its <see cref="Box"/> is the bubble's body, and
/// <see cref="StudioAnnotationGeometry.GetCalloutContours"/> has what is drawn.
/// </remarks>
public readonly record struct StudioAnnotationBox(
    StudioFrameRect Box,
    StudioFrameRect TextRect,
    bool HasPointer,
    StudioPoint PointerA,
    StudioPoint PointerB)
{
    public StudioCalloutShape Shape { get; init; }
}

/// <summary>
/// The rules of section 6.10 of the project format, which the fixtures in
/// <c>shared/studio/fixtures/annotations</c> hold both platforms to. The same on the Mac
/// (<c>StudioAnnotations.swift</c>).
/// </summary>
public static class StudioAnnotationGeometry
{
    private const double HeadLengthInStrokes = 3.2;
    private const double HeadHalfWidthInLengths = 0.62;
    private const double PadXInFonts = 0.7;
    private const double PadYInFonts = 0.45;
    private const double RadiusInFonts = 0.4;
    private const double PointerHalfBaseInFonts = 0.45;
    private const double MaxBoxWidthInCanvases = 0.7;
    private const double SnapShareOfShortSide = 0.008;
    private const double ShortestArrowInShortSides = 0.02;
    private const double SmallestAreaInShortSides = 0.02;

    public const double MinimumScale = 0.5;
    public const double MaximumScale = 3;

    public static double NormalizeRotation(double degrees) =>
        double.IsFinite(degrees) ? TinyClips.Core.Editing.RotatableAnnotationGeometry.NormalizeDegrees(degrees) : 0;

    public static StudioPoint Rotate(StudioPoint point, StudioPoint center, double degrees)
    {
        var result = TinyClips.Core.Editing.RotatableAnnotationGeometry.Rotate(
            new(point.X, point.Y), new(center.X, center.Y), NormalizeRotation(degrees));
        return new(result.X, result.Y);
    }

    /// <summary>
    /// Bottom first, retaining project indices. Spotlights draw first, then lenses, which can
    /// stack but never cover other markup, then everything else.
    /// </summary>
    public static IEnumerable<int> DrawOrder(IReadOnlyList<StudioAnnotation> annotations)
    {
        for (var i = 0; i < annotations.Count; i++)
            if (annotations[i].Kind == StudioAnnotationKinds.Spotlight) yield return i;
        for (var i = 0; i < annotations.Count; i++)
            if (annotations[i].Kind == StudioAnnotationKinds.Magnify) yield return i;
        for (var i = 0; i < annotations.Count; i++)
            if (annotations[i].Kind is not (StudioAnnotationKinds.Magnify or StudioAnnotationKinds.Spotlight)) yield return i;
    }

    /// <summary>
    /// The draw order at <paramref name="time"/>: only the first spotlight on screen then, in
    /// array order, takes part. Every other annotation is listed whether or not it is on screen.
    /// </summary>
    public static IEnumerable<int> DrawOrder(IReadOnlyList<StudioAnnotation> annotations, double time)
    {
        if (ActiveSpotlightIndex(annotations, time) is { } spotlight) yield return spotlight;
        foreach (var i in DrawOrder(annotations))
            if (annotations[i].Kind != StudioAnnotationKinds.Spotlight) yield return i;
    }

    /// <summary>The first spotlight in array order whose time range holds <paramref name="time"/>, start included and end excluded.</summary>
    public static int? ActiveSpotlightIndex(IReadOnlyList<StudioAnnotation> annotations, double time)
    {
        for (var i = 0; i < annotations.Count; i++)
        {
            var annotation = annotations[i];
            if (annotation.Kind == StudioAnnotationKinds.Spotlight && annotation.Start <= time && time < annotation.End)
                return i;
        }
        return null;
    }

    /// <summary>Whether two spotlights share any time: half-open ranges, so one ending where the next starts is fine.</summary>
    public static bool SpotlightsOverlap(StudioAnnotation a, StudioAnnotation b) =>
        a.Kind == StudioAnnotationKinds.Spotlight && b.Kind == StudioAnnotationKinds.Spotlight
        && a.Start < b.End && b.Start < a.End;

    /// <summary>Whether <paramref name="candidate"/> is a spotlight that shares time with another spotlight in the list.</summary>
    public static bool OverlapsSpotlight(IReadOnlyList<StudioAnnotation> annotations, StudioAnnotation candidate, int? exceptIndex = null)
    {
        if (candidate.Kind != StudioAnnotationKinds.Spotlight) return false;
        for (var i = 0; i < annotations.Count; i++)
            if (i != exceptIndex && SpotlightsOverlap(annotations[i], candidate)) return true;
        return false;
    }

    /// <summary>Whether any two spotlights in the list share time.</summary>
    public static bool HasSpotlightOverlap(IReadOnlyList<StudioAnnotation> annotations)
    {
        for (var i = 0; i < annotations.Count; i++)
            if (OverlapsSpotlight(annotations, annotations[i], i)) return true;
        return false;
    }

    public static int? LayerNeighbor(IReadOnlyList<StudioAnnotation> annotations, int index, int direction)
    {
        if (direction == 0 || index < 0 || index >= annotations.Count) return null;
        var group = LayerGroup(annotations[index].Kind);
        var step = Math.Sign(direction);
        for (var i = index + step; i >= 0 && i < annotations.Count; i += step)
            if (LayerGroup(annotations[i].Kind) == group) return i;
        return null;
    }

    private static int LayerGroup(string? kind) => kind switch
    {
        StudioAnnotationKinds.Spotlight => 0,
        StudioAnnotationKinds.Magnify => 1,
        _ => 2,
    };

    public static StudioFrameRect SelectionBounds(in StudioAnnotationHandle handle)
    {
        if (handle.Box is { } box)
        {
            return box;
        }

        var tail = handle.Tail ?? handle.Tip;
        var reach = Math.Max(handle.Stroke * 3, 8);
        if (handle.ArrowBend != 0) return ArrowBounds(tail, handle.Tip, handle.ArrowBend, reach);
        return new(Math.Min(handle.Tip.X, tail.X) - reach, Math.Min(handle.Tip.Y, tail.Y) - reach,
            Math.Abs(handle.Tip.X - tail.X) + 2 * reach, Math.Abs(handle.Tip.Y - tail.Y) + 2 * reach);
    }

    public static StudioFrameRect ArrowBounds(StudioPoint tail, StudioPoint tip, double bend, double reach)
    {
        var control = ArrowGeometry.Control(ToPoint(tail), ToPoint(tip), bend);
        var (left, right) = Extent(tail.X, control.X, tip.X);
        var (top, bottom) = Extent(tail.Y, control.Y, tip.Y);
        return new(left - reach, top - reach, right - left + 2 * reach, bottom - top + 2 * reach);

        // Each axis of a quadratic has at most one interior extremum.
        static (double Min, double Max) Extent(double start, double control, double end)
        {
            var t = (start - control) / (start - 2 * control + end);
            var extreme = t > 0 && t < 1 ? start + t * (control - start) : start;
            return (Math.Min(extreme, Math.Min(start, end)), Math.Max(extreme, Math.Max(start, end)));
        }
    }

    public static StudioAnnotationMove? Transform(
        StudioAnnotation start, StudioAnnotationPart part, StudioPoint anchor, StudioPoint pressed, StudioPoint current)
    {
        var x = pressed.X - anchor.X;
        var y = pressed.Y - anchor.Y;
        var dx = current.X - anchor.X;
        var dy = current.Y - anchor.Y;
        var distanceSquared = x * x + y * y;
        if (!double.IsFinite(distanceSquared) || distanceSquared < 1 || !double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return null;
        }

        var move = new StudioAnnotationMove(start.X, start.Y, start.OffsetX, start.OffsetY, false, false);
        if (start.Kind == StudioAnnotationKinds.Spotlight) return null;
        if (start.Kind == StudioAnnotationKinds.Magnify)
        {
            if (part != StudioAnnotationPart.LensRim) return null;
            var diameter = start.LensDiameter * Math.Sqrt((dx * dx + dy * dy) / distanceSquared);
            return move with { Diameter = Math.Clamp(diameter, StudioAnnotation.MinimumLensDiameter, 1) };
        }
        if (part == StudioAnnotationPart.Rotate)
        {
            return move with { Rotation = NormalizeRotation(start.Rotation + (Math.Atan2(dy, dx) - Math.Atan2(y, x)) * 180 / Math.PI) };
        }

        var scale = Math.Clamp(start.Scale * Math.Max(0.01, (x * dx + y * dy) / distanceSquared), MinimumScale, MaximumScale);
        var factor = scale / Math.Clamp(start.Scale, MinimumScale, MaximumScale);
        var hasOffset = StudioAnnotationKinds.HasOffset(start.Kind);
        return move with
        {
            Scale = scale,
            OffsetX = hasOffset ? Math.Clamp(start.OffsetX * factor, -1, 1) : start.OffsetX,
            OffsetY = hasOffset ? Math.Clamp(start.OffsetY * factor, -1, 1) : start.OffsetY,
        };
    }

    /// <summary>
    /// What <paramref name="annotation"/> draws at <paramref name="time"/>. False when it draws nothing then.
    /// With <paramref name="fades"/> its opacity is multiplied by <see cref="StudioAnnotationFade.Factor"/>;
    /// a fade never decides whether it resolves.
    /// </summary>
    public static bool TryResolve(
        StudioAnnotation annotation,
        int index,
        in StudioResolvedFrame frame,
        double time,
        double canvasWidth,
        double canvasHeight,
        out StudioResolvedAnnotation resolved,
        bool fades = true)
    {
        if (!TryResolveUnrotated(annotation, index, frame, time, canvasWidth, canvasHeight, out resolved))
        {
            return false;
        }

        if (annotation.Kind is not (StudioAnnotationKinds.Magnify or StudioAnnotationKinds.Spotlight))
            resolved = resolved with { Rotation = NormalizeRotation(annotation.Rotation) };
        if (annotation.StrokeGradient is { } custom && StudioAnnotationKinds.CanUseStrokeGradient(annotation.Kind))
        {
            resolved = resolved with { GradientEnd = custom.End, GradientAngle = custom.Angle };
        }
        else if (GetCustomColor(annotation.Fill) is null && (resolved.IsStroke || StudioAnnotationKinds.IsShape(annotation.Kind)
            || annotation.Kind is StudioAnnotationKinds.Text or StudioAnnotationKinds.Callout))
        {
            var (gradient, outline) = GetStyleEffect(annotation.Style);
            resolved = resolved with { GradientEnd = gradient, OutlineColor = outline };
        }
        if (fades && StudioAnnotationFade.Factor(annotation, time) is var factor && factor < 1)
            resolved = resolved with { Opacity = resolved.Opacity * factor };
        return true;
    }

    private static bool TryResolveUnrotated(
        StudioAnnotation annotation, int index, in StudioResolvedFrame frame, double time,
        double canvasWidth, double canvasHeight, out StudioResolvedAnnotation resolved)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        resolved = default;
        var kind = annotation.Kind;
        if (StudioAnnotationKinds.IsArea(kind))
        {
            return TryResolveArea(annotation, index, frame, time, canvasWidth, canvasHeight, out resolved);
        }

        var isArrow = kind == StudioAnnotationKinds.Arrow;
        var isLine = kind == StudioAnnotationKinds.Line;
        var isLens = kind == StudioAnnotationKinds.Magnify;
        var isPointer = kind == StudioAnnotationKinds.Pointer;
        var isStroke = isArrow || isLine;
        var hasText = !isStroke && !isLens && !isPointer;
        if (!isStroke && !isLens && !isPointer && kind is not (StudioAnnotationKinds.Callout or StudioAnnotationKinds.Text or StudioAnnotationKinds.Emoji))
        {
            return false;
        }

        if (!(annotation.Start <= time && time < annotation.End)
            || (hasText && IsBlank(annotation.Text))
            || !TryAnchor(annotation, frame, canvasWidth, canvasHeight, out var anchor, out var opacity)
            || !(opacity > 0))
        {
            return false;
        }

        var shortSide = Math.Min(canvasWidth, canvasHeight);
        var (fill, textColor) = GetEffectiveColors(annotation);
        var (fontShare, strokeShare) = Sizes(annotation.Size);
        var scale = Math.Clamp(annotation.Scale, MinimumScale, MaximumScale);
        var font = shortSide * fontShare * scale;
        if (isLens)
        {
            var side = shortSide * annotation.LensDiameter;
            resolved = new StudioResolvedAnnotation(index, kind, opacity, fill, textColor, anchor,
                0, default, default, 0, false, anchor, 0, 0, side / 2, string.Empty)
            {
                Rect = new(anchor.X - side / 2, anchor.Y - side / 2, side, side),
                Lens = annotation.Lens,
            };
            return true;
        }
        if (isPointer)
        {
            // The pointer sits on its own side: a share of the short side, times the scale.
            var side = shortSide * PointerSizes(annotation.Size) * scale;
            resolved = new StudioResolvedAnnotation(
                index, kind, opacity, fill, textColor, anchor, side * PointerOutlineInSides, default, default, 0, false, anchor, 0, 0, 0, string.Empty)
            {
                PointerStyle = annotation.PointerStyle,
                PointerSide = side,
                HasShadow = annotation.Shadow,
                FillOpacity = annotation.ResolvedFillOpacity,
            };
            return true;
        }
        if (kind == StudioAnnotationKinds.Emoji)
        {
            // An emoji does not wrap, so it has no widest line.
            var emojiFont = shortSide * EmojiSize(annotation.Size) * scale;
            resolved = new StudioResolvedAnnotation(
                index, kind, opacity, fill, textColor, anchor, 0, default, default, 0, false, anchor, emojiFont, double.PositiveInfinity, 0, annotation.Text)
            {
                HasShadow = annotation.Shadow,
            };
            return true;
        }
        var offset = new StudioPoint(
            Math.Clamp(annotation.OffsetX, -1, 1) * shortSide,
            Math.Clamp(annotation.OffsetY, -1, 1) * shortSide);

        if (isStroke)
        {
            var tail = new StudioPoint(anchor.X + offset.X, anchor.Y + offset.Y);
            var length = Math.Sqrt((offset.X * offset.X) + (offset.Y * offset.Y));
            if (!(length > 0))
            {
                return false;
            }

            var stroke = shortSide * strokeShare * scale;
            if (isLine)
            {
                // A line is a shaft all the way, with no head: its head base is where it starts.
                resolved = new StudioResolvedAnnotation(
                    index, kind, opacity, fill, textColor, anchor, stroke, tail, anchor, 0, true, default, 0, 0, 0, string.Empty)
                {
                    FillOpacity = annotation.ResolvedFillOpacity,
                };
                return true;
            }

            var head = Math.Min(stroke * HeadLengthInStrokes, length);
            var headBase = new StudioPoint(anchor.X + (offset.X / length * head), anchor.Y + (offset.Y / length * head));
            resolved = new StudioResolvedAnnotation(
                index, kind, opacity, fill, textColor, anchor, stroke, tail, headBase, head * HeadHalfWidthInLengths, head < length, default, 0, 0, 0, string.Empty)
            {
                ArrowBend = annotation.ResolvedArrowBend,
            };
            return true;
        }

        var center = kind == StudioAnnotationKinds.Callout ? new StudioPoint(anchor.X + offset.X, anchor.Y + offset.Y) : anchor;
        var shape = kind == StudioAnnotationKinds.Callout && Enum.IsDefined(annotation.CalloutShape) ? annotation.CalloutShape : StudioCalloutShape.Rectangle;

        // The text of an oval or a thought bubble gets a smaller share of the bubble, which is no wider than a box.
        var maxTextWidth = Math.Max(font, (canvasWidth * MaxBoxWidthInCanvases * GetTextFactor(shape)) - (2 * font * PadXInFonts));
        resolved = new StudioResolvedAnnotation(
            index, kind, opacity, fill, textColor, anchor, 0, default, default, 0, false, center, font, maxTextWidth, font * RadiusInFonts, annotation.Text)
        {
            FillOpacity = annotation.ResolvedFillOpacity,
            CalloutShape = shape,
        };
        return true;
    }

    private static bool TryResolveArea(
        StudioAnnotation annotation,
        int index,
        in StudioResolvedFrame frame,
        double time,
        double canvasWidth,
        double canvasHeight,
        out StudioResolvedAnnotation resolved)
    {
        resolved = default;
        if (!(annotation.Start <= time && time < annotation.End)
            || !TryGetAreaRect(annotation, frame, canvasWidth, canvasHeight, out var rect, out var opacity)
            || !(opacity > 0))
        {
            return false;
        }

        var shortSide = Math.Min(canvasWidth, canvasHeight);
        var (fill, textColor) = GetEffectiveColors(annotation);
        var center = new StudioPoint(rect.X + (rect.Width / 2), rect.Y + (rect.Height / 2));
        if (annotation.Kind == StudioAnnotationKinds.Redact)
        {
            var style = annotation.RedactStyle;
            var amount = style switch
            {
                StudioRedactStyle.Blur => shortSide * annotation.RedactLevel switch
                {
                    StudioRedactLevel.Light => 0.006,
                    StudioRedactLevel.Heavy => 0.022,
                    _ => 0.012,
                },
                StudioRedactStyle.Pixelate => shortSide * annotation.RedactLevel switch
                {
                    StudioRedactLevel.Light => 0.008,
                    StudioRedactLevel.Heavy => 0.028,
                    _ => 0.016,
                },
                _ => 0,
            };
            resolved = new StudioResolvedAnnotation(
                index, annotation.Kind, opacity, fill, textColor, center, 0, default, default, 0, false, default, 0, 0, 0, string.Empty)
            {
                Rect = rect,
                RedactStyle = style,
                RedactAmount = amount,
            };
            return true;
        }

        if (annotation.Kind == StudioAnnotationKinds.Spotlight)
        {
            resolved = new StudioResolvedAnnotation(
                index, annotation.Kind, opacity, fill, textColor, center, 0, default, default, 0, false, default, 0, 0, 0, string.Empty)
            {
                Rect = rect,
                SpotlightShape = annotation.ResolvedSpotlightShape,
                SpotlightColor = annotation.ResolvedSpotlightColor,
                SpotlightOpacity = annotation.ResolvedSpotlightOpacity,
                SpotlightIncludeBackground = annotation.ResolvedSpotlightIncludeBackground,
            };
            return true;
        }

        var (_, strokeShare) = Sizes(annotation.Size);
        var stroke = shortSide * strokeShare * Math.Clamp(annotation.Scale, MinimumScale, MaximumScale);
        var radius = annotation.Kind == StudioAnnotationKinds.Rectangle
            ? Math.Min(Math.Min(Math.Clamp(annotation.CornerRadius, 0, 0.5) * shortSide, rect.Width / 2), rect.Height / 2)
            : 0;
        resolved = new StudioResolvedAnnotation(
            index, annotation.Kind, opacity, fill, textColor, center, stroke, default, default, 0, false, default, 0, 0, radius, string.Empty)
        {
            Rect = rect,
            MediaSourceId = StudioAnnotationKinds.IsMedia(annotation.Kind) ? annotation.MediaSourceId : null,
            Opacity = opacity * annotation.ResolvedMediaOpacity,
            Radius = StudioAnnotationKinds.IsMedia(annotation.Kind)
                ? Math.Min(Math.Min(Math.Clamp(annotation.CornerRadius, 0, 0.5) * shortSide, rect.Width / 2), rect.Height / 2)
                : radius,
            HasShadow = StudioAnnotationKinds.IsMedia(annotation.Kind) && annotation.Shadow,
            FillGradient = StudioAnnotationKinds.IsFillable(annotation.Kind) ? annotation.FillGradient : null,
            ShapeFill = StudioAnnotationKinds.IsFillable(annotation.Kind)
                ? annotation.FillGradient?.Start ?? GetCustomColor(annotation.ShapeFill) ?? string.Empty : string.Empty,
            ShapeFillOpacity = Math.Clamp(annotation.ShapeFillOpacity, 0, 1),
            ShapeOptions = annotation.ShapeOptions,
        };
        return true;
    }

    /// <summary>
    /// The area a rectangle, an ellipse or a redaction covers in canvas pixels, and how opaque it
    /// is. False when it has no size, or when it is fixed to the screen and none of it is in view.
    /// </summary>
    public static bool TryGetAreaRect(StudioAnnotation annotation, in StudioResolvedFrame frame, double canvasWidth, double canvasHeight, out StudioFrameRect rect, out double opacity)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        rect = default;
        opacity = 0;
        var x = Math.Clamp(annotation.X, 0, 1);
        var y = Math.Clamp(annotation.Y, 0, 1);
        var width = Math.Clamp(annotation.Width, 0, 1);
        var height = Math.Clamp(annotation.Height, 0, 1);
        if (!(width > 0) || !(height > 0))
        {
            return false;
        }

        var loX = x - (width / 2);
        var loY = y - (height / 2);
        if (annotation.Attach == StudioAnnotationAttach.Frame)
        {
            rect = new StudioFrameRect(loX * canvasWidth, loY * canvasHeight, width * canvasWidth, height * canvasHeight);
            opacity = 1;
            return true;
        }

        if (frame.Screen is not { } screen)
        {
            return false;
        }

        var source = screen.Source;
        // A spotlight's opening is never turned.
        var rotation = annotation.Kind == StudioAnnotationKinds.Spotlight ? 0 : NormalizeRotation(annotation.Rotation);
        if (!(source.Width > 0) || !(source.Height > 0)
            || (rotation == 0 && (!(loX < source.X + source.Width && loX + width > source.X)
                || !(loY < source.Y + source.Height && loY + height > source.Y))))
        {
            return false;
        }

        rect = new StudioFrameRect(
            screen.Rect.X + ((loX - source.X) / source.Width * screen.Rect.Width),
            screen.Rect.Y + ((loY - source.Y) / source.Height * screen.Rect.Height),
            width / source.Width * screen.Rect.Width,
            height / source.Height * screen.Rect.Height);
        if (rotation != 0)
        {
            var corners = TinyClips.Core.Editing.RotatableAnnotationGeometry.Corners(new(rect.X, rect.Y, rect.Width, rect.Height), rotation);
            var screenRect = screen.Rect;
            if (corners.Max(p => p.X) <= screenRect.X || corners.Min(p => p.X) >= screenRect.X + screenRect.Width
                || corners.Max(p => p.Y) <= screenRect.Y || corners.Min(p => p.Y) >= screenRect.Y + screenRect.Height)
            {
                return false;
            }
        }
        opacity = screen.Opacity;
        return true;
    }

    /// <summary>
    /// The numbers a rectangle, an ellipse or a redaction has once it is dragged by some canvas
    /// pixels from where it was at the start of the drag: moved by <see cref="StudioAnnotationPart.Box"/>,
    /// or resized by a corner while the opposite corner stays where it is. What is dragged settles
    /// on the middle of the canvas when it comes close, and the area never grows too small to take
    /// hold of again. Null when it isn't in the picture.
    /// </summary>
    /// <param name="keepsSidesEqual">
    /// Shift on a corner of a shape: its sides stay equal in the picture, a square, a circle or a
    /// regular star, as Shift draws a shape in the screenshot editor. The corner goes as far as the
    /// pointer does along either side, never past the corner that stays, and no further than the
    /// project's numbers can hold. It does not settle on a center line, which would make the sides
    /// unequal again. A redaction, and a move of the whole shape, are not changed by it.
    /// </param>
    public static StudioAnnotationMove? GetAreaMoved(
        StudioAnnotation annotation,
        StudioAnnotationPart part,
        double byX,
        double byY,
        in StudioResolvedFrame frame,
        double canvasWidth,
        double canvasHeight,
        bool keepsSidesEqual = false,
        double? imagePixelAspectRatio = null)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (annotation.Kind == StudioAnnotationKinds.Spotlight && annotation.Rotation != 0)
            annotation = annotation with { Rotation = 0 };
        if (!double.IsFinite(byX) || !double.IsFinite(byY) || !(canvasWidth > 0) || !(canvasHeight > 0)
            || !TryGetAreaRect(annotation, frame, canvasWidth, canvasHeight, out var rect, out _))
        {
            return null;
        }

        var shortSide = Math.Min(canvasWidth, canvasHeight);
        var reach = shortSide * SnapShareOfShortSide;
        var isCorner = part is StudioAnnotationPart.TopLeft or StudioAnnotationPart.TopRight or StudioAnnotationPart.BottomLeft or StudioAnnotationPart.BottomRight;
        var isEven = isCorner && keepsSidesEqual
            && (StudioAnnotationKinds.IsShape(annotation.Kind) || annotation.Kind == StudioAnnotationKinds.Spotlight);
        if (isEven || (NormalizeRotation(annotation.Rotation) != 0 && isCorner))
        {
            reach = 0;
        }

        var smallest = shortSide * SmallestAreaInShortSides;
        var midX = canvasWidth / 2;
        var midY = canvasHeight / 2;
        double left = rect.X, top = rect.Y, right = rect.X + rect.Width, bottom = rect.Y + rect.Height;
        bool isOnVerticalCenter, isOnHorizontalCenter;
        if (part is StudioAnnotationPart.TopLeft or StudioAnnotationPart.TopRight or StudioAnnotationPart.BottomLeft or StudioAnnotationPart.BottomRight)
        {
            var delta = Rotate(new(byX, byY), default, -annotation.Rotation);
            byX = delta.X;
            byY = delta.Y;
            var isLeft = part is StudioAnnotationPart.TopLeft or StudioAnnotationPart.BottomLeft;
            var isTop = part is StudioAnnotationPart.TopLeft or StudioAnnotationPart.TopRight;
            var x = (isLeft ? left : right) + byX;
            var y = (isTop ? top : bottom) + byY;
            isOnVerticalCenter = Math.Abs(x - midX) <= reach;
            isOnHorizontalCenter = Math.Abs(y - midY) <= reach;
            x = isOnVerticalCenter ? midX : x;
            y = isOnHorizontalCenter ? midY : y;
            if (isEven)
            {
                var stayX = isLeft ? right : left;
                var stayY = isTop ? bottom : top;
                var signX = isLeft ? -1 : 1;
                var signY = isTop ? -1 : 1;
                var pixels = AreaReferenceSize(annotation.Attach, frame, canvasWidth, canvasHeight);
                var side = Math.Min(
                    Math.Min(pixels.Width, pixels.Height),
                    Math.Max(smallest, Math.Max(signX * (x - stayX), signY * (y - stayY))));
                x = stayX + (signX * side);
                y = stayY + (signY * side);
                isOnVerticalCenter = false;
                isOnHorizontalCenter = false;
            }

            if (isLeft)
            {
                left = Math.Min(x, right - smallest);
            }
            else
            {
                right = Math.Max(x, left + smallest);
            }

            if (isTop)
            {
                top = Math.Min(y, bottom - smallest);
            }
            else
            {
                bottom = Math.Max(y, top + smallest);
            }
        }
        else
        {
            var centerX = left + (rect.Width / 2) + byX;
            var centerY = top + (rect.Height / 2) + byY;
            isOnVerticalCenter = Math.Abs(centerX - midX) <= reach;
            isOnHorizontalCenter = Math.Abs(centerY - midY) <= reach;
            centerX = isOnVerticalCenter ? midX : centerX;
            centerY = isOnHorizontalCenter ? midY : centerY;
            left = centerX - (rect.Width / 2);
            right = centerX + (rect.Width / 2);
            top = centerY - (rect.Height / 2);
            bottom = centerY + (rect.Height / 2);
        }

        if (StudioAnnotationKinds.IsMedia(annotation.Kind) && isCorner
            && imagePixelAspectRatio is { } aspect && double.IsFinite(aspect) && aspect > 0)
        {
            var isLeft = part is StudioAnnotationPart.TopLeft or StudioAnnotationPart.BottomLeft;
            var isTop = part is StudioAnnotationPart.TopLeft or StudioAnnotationPart.TopRight;
            var stayX = isLeft ? right : left;
            var stayY = isTop ? bottom : top;
            var imageWidth = right - left;
            var imageHeight = bottom - top;
            if (Math.Abs(imageWidth - rect.Width) >= Math.Abs(imageHeight - rect.Height) * aspect)
            {
                imageHeight = imageWidth / aspect;
            }
            else
            {
                imageWidth = imageHeight * aspect;
            }
            imageWidth = Math.Max(smallest, imageWidth);
            imageHeight = Math.Max(smallest, imageHeight);
            if (isLeft) left = stayX - imageWidth;
            else right = stayX + imageWidth;
            if (isTop) top = stayY - imageHeight;
            else bottom = stayY + imageHeight;
        }

        if (part is StudioAnnotationPart.TopLeft or StudioAnnotationPart.TopRight or StudioAnnotationPart.BottomLeft or StudioAnnotationPart.BottomRight)
        {
            var center = new StudioPoint(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            var movedCenter = Rotate(new((left + right) / 2, (top + bottom) / 2), center, annotation.Rotation);
            var shiftX = movedCenter.X - (left + right) / 2;
            var shiftY = movedCenter.Y - (top + bottom) / 2;
            left += shiftX;
            right += shiftX;
            top += shiftY;
            bottom += shiftY;
            if (NormalizeRotation(annotation.Rotation) != 0)
            {
                isOnVerticalCenter = false;
                isOnHorizontalCenter = false;
            }
        }

        // From canvas pixels back to the numbers of the canvas, or of the recording where the frame shows it.
        double originX = 0, originY = 0, spanX = 1, spanY = 1, pixelsX = canvasWidth, pixelsY = canvasHeight, offsetX = 0, offsetY = 0;
        if (annotation.Attach == StudioAnnotationAttach.Screen)
        {
            if (frame.Screen is not { } screen || !(screen.Rect.Width > 0) || !(screen.Rect.Height > 0))
            {
                return null;
            }

            originX = screen.Source.X;
            originY = screen.Source.Y;
            spanX = screen.Source.Width;
            spanY = screen.Source.Height;
            pixelsX = screen.Rect.Width;
            pixelsY = screen.Rect.Height;
            offsetX = screen.Rect.X;
            offsetY = screen.Rect.Y;
        }

        var width = Math.Clamp((right - left) / pixelsX * spanX, 0, 1);
        var height = Math.Clamp((bottom - top) / pixelsY * spanY, 0, 1);
        var cx = originX + (((left + right) / 2) - offsetX) / pixelsX * spanX;
        var cy = originY + (((top + bottom) / 2) - offsetY) / pixelsY * spanY;

        // A screen area keeps its middle in view, so that it is not lost from the picture by a drag.
        if (annotation.Attach == StudioAnnotationAttach.Screen)
        {
            cx = Math.Clamp(cx, originX, originX + spanX);
            cy = Math.Clamp(cy, originY, originY + spanY);
        }

        return new StudioAnnotationMove(
            Math.Clamp(cx, 0, 1), Math.Clamp(cy, 0, 1), annotation.OffsetX, annotation.OffsetY, isOnVerticalCenter, isOnHorizontalCenter)
        {
            Width = width,
            Height = height,
        };
    }

    /// <summary>Canvas pixels per unit of stored width and height, including the screen crop and zoom.</summary>
    internal static StudioSize AreaReferenceSize(StudioAnnotationAttach attach, in StudioResolvedFrame frame, double canvasWidth, double canvasHeight) =>
        attach == StudioAnnotationAttach.Screen && frame.Screen is { } screen && screen.Source.Width > 0 && screen.Source.Height > 0
            && screen.Rect.Width > 0 && screen.Rect.Height > 0
            ? new(screen.Rect.Width / screen.Source.Width, screen.Rect.Height / screen.Source.Height)
            : new(canvasWidth, canvasHeight);

    /// <summary>The box of a callout or a text whose text measures <paramref name="textWidth"/> by <paramref name="textHeight"/>.</summary>
    public static StudioAnnotationBox LayoutBox(in StudioResolvedAnnotation resolved, double textWidth, double textHeight, double canvasWidth, double canvasHeight)
    {
        var padX = resolved.Font * PadXInFonts;
        var padY = resolved.Font * PadYInFonts;
        var shape = resolved.Kind == StudioAnnotationKinds.Callout ? resolved.CalloutShape : StudioCalloutShape.Rectangle;

        // An oval or a thought bubble is the box that holds its text in the middle, as in the screenshot editor.
        var factor = GetTextFactor(shape);
        var width = (textWidth + (2 * padX)) / factor;
        var height = (textHeight + (2 * padY)) / factor;

        // The lower bound last: a box larger than the canvas keeps its top and left in view.
        var x = Math.Max(0, Math.Min(resolved.BoxCenter.X - (width / 2), canvasWidth - width));
        var y = Math.Max(0, Math.Min(resolved.BoxCenter.Y - (height / 2), canvasHeight - height));
        var box = new StudioFrameRect(x, y, width, height);
        if (shape != StudioCalloutShape.Rectangle)
        {
            var inside = new StudioFrameRect(x + ((width - textWidth) / 2), y + ((height - textHeight) / 2), textWidth, textHeight);
            var hasTail = TinyClips.Core.Editing.CalloutGeometry.HasPointer(
                ToRect(box), ToPoint(resolved.Anchor), resolved.Radius, GetCalloutPointerWidth(resolved.Font), ToEditingShape(shape));
            return new StudioAnnotationBox(box, inside, hasTail, default, default) { Shape = shape };
        }

        var textRect = new StudioFrameRect(x + padX, y + padY, textWidth, textHeight);
        if (resolved.Kind != StudioAnnotationKinds.Callout || Contains(box, resolved.Anchor))
        {
            return new StudioAnnotationBox(box, textRect, false, default, default);
        }

        var anchor = resolved.Anchor;
        var dx = Math.Max(Math.Max(x - anchor.X, anchor.X - (x + width)), 0);
        var dy = Math.Max(Math.Max(y - anchor.Y, anchor.Y - (y + height)), 0);
        var radius = resolved.Radius;
        var mostHalf = resolved.Font * PointerHalfBaseInFonts;
        if (dy >= dx)
        {
            var edge = anchor.Y < y ? y : y + height;
            var half = Math.Min(mostHalf, Math.Max(0, (width / 2) - radius));
            var along = Math.Max(x + radius + half, Math.Min(anchor.X, x + width - radius - half));
            return new StudioAnnotationBox(box, textRect, true, new StudioPoint(along - half, edge), new StudioPoint(along + half, edge));
        }
        else
        {
            var edge = anchor.X < x ? x : x + width;
            var half = Math.Min(mostHalf, Math.Max(0, (height / 2) - radius));
            var along = Math.Max(y + radius + half, Math.Min(anchor.Y, y + height - radius - half));
            return new StudioAnnotationBox(box, textRect, true, new StudioPoint(edge, along - half), new StudioPoint(edge, along + half));
        }
    }

    /// <summary>How much of an oval or a thought bubble's width its text takes at most (<c>CalloutGeometry.TextFactor</c>), and all of a rectangle's.</summary>
    public static double GetTextFactor(StudioCalloutShape shape) => TinyClips.Core.Editing.CalloutGeometry.TextFactor(ToEditingShape(shape));

    /// <summary>How wide the tail of an oval is where it leaves the bubble, and how wide the biggest of a thought bubble's dots is at most.</summary>
    public static double GetCalloutPointerWidth(double font) => 2 * font * PointerHalfBaseInFonts;

    /// <summary>
    /// Preset effects need a continuous outline around the box and tail. Only a solid rectangle
    /// uses the original separate triangle; other callouts use the screenshot editor's contours.
    /// </summary>
    public static IReadOnlyList<TinyClips.Core.Editing.CalloutPath> GetCalloutContours(in StudioResolvedAnnotation resolved, in StudioAnnotationBox placed) =>
        placed.Shape == StudioCalloutShape.Rectangle && !resolved.HasEffect
            ? []
            : TinyClips.Core.Editing.CalloutGeometry.Contours(
                ToRect(placed.Box), ToPoint(resolved.Anchor), resolved.Radius, GetCalloutPointerWidth(resolved.Font), ToEditingShape(placed.Shape));

    private static TinyClips.Core.Editing.CalloutShape ToEditingShape(StudioCalloutShape shape) => shape switch
    {
        StudioCalloutShape.Oval => TinyClips.Core.Editing.CalloutShape.Oval,
        StudioCalloutShape.Thought => TinyClips.Core.Editing.CalloutShape.Thought,
        _ => TinyClips.Core.Editing.CalloutShape.Rectangle,
    };

    private static TinyClips.Core.Editing.RectD ToRect(in StudioFrameRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    private static TinyClips.Core.Editing.PointD ToPoint(StudioPoint point) => new(point.X, point.Y);

    /// <summary>Where an emoji whose text measures <paramref name="textWidth"/> by <paramref name="textHeight"/> goes: centered on its anchor and pushed inside the canvas.</summary>
    public static StudioFrameRect LayoutEmoji(in StudioResolvedAnnotation resolved, double textWidth, double textHeight, double canvasWidth, double canvasHeight) =>
        new(
            Math.Max(0, Math.Min(resolved.Anchor.X - (textWidth / 2), canvasWidth - textWidth)),
            Math.Max(0, Math.Min(resolved.Anchor.Y - (textHeight / 2), canvasHeight - textHeight)),
            textWidth,
            textHeight);

    /// <summary>How far down an emoji's shadow is moved, and its blur's standard deviation, in canvas pixels.</summary>
    public static (double OffsetY, double Blur) GetEmojiShadow(double font) => (font * 0.04, font * 0.06);

    /// <summary>
    /// The numbers of the middle of what is in view: of the part of the recording a frame shows,
    /// or of the canvas. A frame with no screen has the middle of the recording.
    /// </summary>
    public static StudioPoint GetCenterInView(StudioAnnotationAttach attach, in StudioResolvedFrame frame) =>
        attach == StudioAnnotationAttach.Screen && frame.Screen is { } screen
            ? new StudioPoint(screen.Source.X + (screen.Source.Width / 2), screen.Source.Y + (screen.Source.Height / 2))
            : new StudioPoint(0.5, 0.5);

    /// <summary>
    /// The numbers that keep an annotation where it is in the picture once it is fixed to
    /// <paramref name="attach"/>. Its own numbers where it is not in the picture to begin with, or
    /// the frame has no screen to fix it to. A point beside the screen goes to the screen's edge.
    /// </summary>
    public static StudioPoint GetPointWhenAttached(StudioAnnotation annotation, StudioAnnotationAttach attach, in StudioResolvedFrame frame, double canvasWidth, double canvasHeight)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var own = new StudioPoint(annotation.X, annotation.Y);
        if (attach == annotation.Attach || !TryAnchor(annotation, frame, canvasWidth, canvasHeight, out var anchor, out _))
        {
            return own;
        }

        if (attach == StudioAnnotationAttach.Frame)
        {
            return new StudioPoint(anchor.X / canvasWidth, anchor.Y / canvasHeight);
        }

        if (frame.Screen is not { } screen || !(screen.Rect.Width > 0) || !(screen.Rect.Height > 0))
        {
            return own;
        }

        var acrossX = Math.Clamp((anchor.X - screen.Rect.X) / screen.Rect.Width, 0, 1);
        var acrossY = Math.Clamp((anchor.Y - screen.Rect.Y) / screen.Rect.Height, 0, 1);
        return new StudioPoint(screen.Source.X + (acrossX * screen.Source.Width), screen.Source.Y + (acrossY * screen.Source.Height));
    }

    /// <summary>
    /// The middle and size that keep a rectangle, an ellipse or a redaction where it is in the
    /// picture once it is fixed to <paramref name="attach"/>. Its own numbers where it is not in the
    /// picture to begin with, or the frame has no screen to fix it to.
    /// </summary>
    public static (double X, double Y, double Width, double Height) GetAreaWhenAttached(StudioAnnotation annotation, StudioAnnotationAttach attach, in StudioResolvedFrame frame, double canvasWidth, double canvasHeight)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var own = (annotation.X, annotation.Y, annotation.Width, annotation.Height);
        if (attach == annotation.Attach || !(canvasWidth > 0) || !(canvasHeight > 0)
            || !TryGetAreaRect(annotation, frame, canvasWidth, canvasHeight, out var rect, out _))
        {
            return own;
        }

        var centerX = rect.X + (rect.Width / 2);
        var centerY = rect.Y + (rect.Height / 2);
        if (attach == StudioAnnotationAttach.Frame)
        {
            return (Math.Clamp(centerX / canvasWidth, 0, 1), Math.Clamp(centerY / canvasHeight, 0, 1),
                Math.Clamp(rect.Width / canvasWidth, 0, 1), Math.Clamp(rect.Height / canvasHeight, 0, 1));
        }

        if (frame.Screen is not { } screen || !(screen.Rect.Width > 0) || !(screen.Rect.Height > 0))
        {
            return own;
        }

        var acrossX = Math.Clamp((centerX - screen.Rect.X) / screen.Rect.Width, 0, 1);
        var acrossY = Math.Clamp((centerY - screen.Rect.Y) / screen.Rect.Height, 0, 1);
        return (screen.Source.X + (acrossX * screen.Source.Width), screen.Source.Y + (acrossY * screen.Source.Height),
            Math.Clamp(rect.Width / screen.Rect.Width * screen.Source.Width, 0, 1),
            Math.Clamp(rect.Height / screen.Rect.Height * screen.Source.Height, 0, 1));
    }

    /// <summary>
    /// A text box made a callout, or a callout made a text box, in the same place in the picture:
    /// the middle of the box stays where it was and so does its turn. A text box is held by its
    /// middle and a callout by the point of its tail, which is its offset away, so the anchor moves
    /// by that. Only the kind changes where the annotation is not in the picture, or is neither.
    /// A callout has <paramref name="shape"/>, or keeps the one it has when that is null, and anything else has none.
    /// A callout that only changes its shape stays where it is.
    /// </summary>
    public static StudioAnnotation GetKindChanged(StudioAnnotation annotation, string kind, in StudioResolvedFrame frame, double canvasWidth, double canvasHeight, StudioCalloutShape? shape = null)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        ArgumentNullException.ThrowIfNull(kind);
        var isChange = kind != annotation.Kind
            && kind is StudioAnnotationKinds.Text or StudioAnnotationKinds.Callout
            && annotation.Kind is StudioAnnotationKinds.Text or StudioAnnotationKinds.Callout;
        var changed = annotation with
        {
            Kind = kind,
            CalloutShape = kind != StudioAnnotationKinds.Callout ? StudioCalloutShape.Rectangle
                : shape is { } chosen && Enum.IsDefined(chosen) ? chosen : annotation.CalloutShape,
        };
        if (!isChange || !(canvasWidth > 0) || !(canvasHeight > 0)
            || !TryAnchor(annotation, frame, canvasWidth, canvasHeight, out var anchor, out _))
        {
            return changed;
        }

        var shortSide = Math.Min(canvasWidth, canvasHeight);
        var offset = new StudioPoint(Math.Clamp(annotation.OffsetX, -1, 1) * shortSide, Math.Clamp(annotation.OffsetY, -1, 1) * shortSide);
        var rotation = NormalizeRotation(annotation.Rotation);
        StudioPoint newAnchor;
        if (annotation.Kind == StudioAnnotationKinds.Callout)
        {
            newAnchor = Rotate(new StudioPoint(anchor.X + offset.X, anchor.Y + offset.Y), anchor, rotation);
        }
        else
        {
            var turned = Rotate(new StudioPoint(anchor.X + offset.X, anchor.Y + offset.Y), anchor, rotation);
            newAnchor = new StudioPoint(anchor.X - (turned.X - anchor.X), anchor.Y - (turned.Y - anchor.Y));
        }

        return TryGetPointAt(newAnchor, annotation.Attach, frame, canvasWidth, canvasHeight) is { } moved
            ? changed with { X = moved.X, Y = moved.Y }
            : changed;
    }

    /// <summary>
    /// The numbers an annotation has once a part of it is dragged by some canvas pixels from where
    /// it was at the start of the drag, with where its box was drawn then, if it has one. What is not dragged stays where it is in the picture: the
    /// tail of an arrow whose tip moves, the box of a callout whose point moves. Whatever is dragged
    /// settles on the middle of the canvas when it comes close. Null when it isn't in the picture,
    /// or when it would make an arrow too short to see or to take hold of again.
    /// </summary>
    public static StudioAnnotationMove? GetMoved(
        StudioAnnotation annotation,
        StudioAnnotationPart part,
        double byX,
        double byY,
        in StudioResolvedFrame frame,
        double canvasWidth,
        double canvasHeight,
        StudioPoint? drawnBoxCenter = null)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (!double.IsFinite(byX) || !double.IsFinite(byY) || !(canvasWidth > 0) || !(canvasHeight > 0)
            || !TryAnchor(annotation, frame, canvasWidth, canvasHeight, out var anchor, out _))
        {
            return null;
        }

        var shortSide = Math.Min(canvasWidth, canvasHeight);
        var offsetX = Math.Clamp(annotation.OffsetX, -1, 1);
        var offsetY = Math.Clamp(annotation.OffsetY, -1, 1);
        var far = new StudioPoint(anchor.X + (offsetX * shortSide), anchor.Y + (offsetY * shortSide));
        var isFarEnd = part == StudioAnnotationPart.Tail || (part == StudioAnnotationPart.Box && annotation.Kind == StudioAnnotationKinds.Callout);
        var rotation = NormalizeRotation(annotation.Rotation);
        if (part == StudioAnnotationPart.Bend)
        {
            if (annotation.Kind != StudioAnnotationKinds.Arrow) return null;
            var tail = ToPoint(Rotate(far, anchor, rotation));
            var handle = ArrowGeometry.Handle(tail, ToPoint(anchor), annotation.ResolvedArrowBend);
            var bend = ArrowGeometry.Bend(tail, ToPoint(anchor), new(handle.X + byX, handle.Y + byY));
            return new StudioAnnotationMove(annotation.X, annotation.Y, annotation.OffsetX, annotation.OffsetY, false, false)
            {
                ArrowBend = Math.Abs(bend) < 0.01 ? 0 : bend,
            };
        }

        // A box pushed inside the canvas is not where its numbers say, and it is what was taken hold of.
        // A pointer is held by its hotspot, which is its anchor wherever the box around its outline is.
        var from = part == StudioAnnotationPart.Box && drawnBoxCenter is { } center && annotation.Kind != StudioAnnotationKinds.Pointer
            ? center
            : isFarEnd ? far : anchor;

        // Everything is drawn turned about the anchor, so the pointer moves what it holds where it
        // is in the picture. The offsets are kept unturned, and are worked out again from there.
        var shown = Rotate(from, anchor, rotation);
        var x = shown.X + byX;
        var y = shown.Y + byY;
        var reach = shortSide * SnapShareOfShortSide;
        var isOnVerticalCenter = Math.Abs(x - (canvasWidth / 2)) <= reach;
        var isOnHorizontalCenter = Math.Abs(y - (canvasHeight / 2)) <= reach;
        var target = new StudioPoint(isOnVerticalCenter ? canvasWidth / 2 : x, isOnHorizontalCenter ? canvasHeight / 2 : y);

        var move = new StudioAnnotationMove(
            Math.Clamp(annotation.X, 0, 1), Math.Clamp(annotation.Y, 0, 1), offsetX, offsetY, isOnVerticalCenter, isOnHorizontalCenter);
        if (isFarEnd)
        {
            var unturned = Rotate(target, anchor, -rotation);
            move = move with
            {
                OffsetX = Math.Clamp((unturned.X - anchor.X) / shortSide, -1, 1),
                OffsetY = Math.Clamp((unturned.Y - anchor.Y) / shortSide, -1, 1),
            };
        }
        else
        {
            if (TryGetPointAt(target, annotation.Attach, frame, canvasWidth, canvasHeight) is not { } moved)
            {
                return null;
            }

            move = move with { X = moved.X, Y = moved.Y };
            if (part == StudioAnnotationPart.Tip)
            {
                if (!TryAnchor(annotation with { X = moved.X, Y = moved.Y }, frame, canvasWidth, canvasHeight, out var newAnchor, out _))
                {
                    return null;
                }

                // The far end stays where it is in the picture, turned about the new anchor.
                var farThere = Rotate(Rotate(far, anchor, rotation), newAnchor, -rotation);
                move = move with
                {
                    OffsetX = Math.Clamp((farThere.X - newAnchor.X) / shortSide, -1, 1),
                    OffsetY = Math.Clamp((farThere.Y - newAnchor.Y) / shortSide, -1, 1),
                };
            }
        }

        var isTooShort = StudioAnnotationKinds.IsStroke(annotation.Kind) && part != StudioAnnotationPart.Body
            && Math.Sqrt((move.OffsetX * move.OffsetX) + (move.OffsetY * move.OffsetY)) < ShortestArrowInShortSides;
        return isTooShort ? null : move;
    }

    /// <summary>The numbers of a point on the canvas: in the canvas, or in the recording where the frame shows it. A point beside the screen goes to the screen's edge.</summary>
    private static StudioPoint? TryGetPointAt(StudioPoint point, StudioAnnotationAttach attach, in StudioResolvedFrame frame, double canvasWidth, double canvasHeight)
    {
        if (attach == StudioAnnotationAttach.Frame)
        {
            return new StudioPoint(Math.Clamp(point.X / canvasWidth, 0, 1), Math.Clamp(point.Y / canvasHeight, 0, 1));
        }

        if (frame.Screen is not { } screen || !(screen.Rect.Width > 0) || !(screen.Rect.Height > 0))
        {
            return null;
        }

        var acrossX = Math.Clamp((point.X - screen.Rect.X) / screen.Rect.Width, 0, 1);
        var acrossY = Math.Clamp((point.Y - screen.Rect.Y) / screen.Rect.Height, 0, 1);
        return new StudioPoint(screen.Source.X + (acrossX * screen.Source.Width), screen.Source.Y + (acrossY * screen.Source.Height));
    }

    /// <summary>
    /// True when any annotation comes or goes after <paramref name="from"/>, up to and including
    /// <paramref name="to"/>, so that a picture drawn for one of those times is not right for the other.
    /// </summary>
    public static bool ChangesBetween(IReadOnlyList<StudioAnnotation>? annotations, double from, double to)
    {
        if (annotations is null)
        {
            return false;
        }

        foreach (var annotation in annotations)
        {
            if ((annotation.Start > from && annotation.Start <= to) || (annotation.End > from && annotation.End <= to))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="text"/> has nothing to show, by the list in section 6.10. Not
    /// <see cref="string.IsNullOrWhiteSpace"/>: that keeps U+200B, which the Mac's list leaves out,
    /// and the same project has to draw the same boxes on both.
    /// </summary>
    public static bool IsBlank(string? text)
    {
        foreach (var character in text.AsSpan())
        {
            if (character is not ((>= '\u0009' and <= '\u000D') or ' ' or '\u0085' or '\u00A0' or '\u1680'
                or (>= '\u2000' and <= '\u200B') or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryAnchor(StudioAnnotation annotation, in StudioResolvedFrame frame, double canvasWidth, double canvasHeight, out StudioPoint anchor, out double opacity)
    {
        var x = Math.Clamp(annotation.X, 0, 1);
        var y = Math.Clamp(annotation.Y, 0, 1);
        if (annotation.Attach == StudioAnnotationAttach.Frame)
        {
            anchor = new StudioPoint(x * canvasWidth, y * canvasHeight);
            opacity = 1;
            return true;
        }

        anchor = default;
        opacity = 0;
        if (frame.Screen is not { } screen)
        {
            return false;
        }

        var source = screen.Source;
        if (!(source.Width > 0) || !(source.Height > 0)
            || x < source.X || x > source.X + source.Width
            || y < source.Y || y > source.Y + source.Height)
        {
            return false;
        }

        anchor = new StudioPoint(
            screen.Rect.X + ((x - source.X) / source.Width * screen.Rect.Width),
            screen.Rect.Y + ((y - source.Y) / source.Height * screen.Rect.Height));
        opacity = screen.Opacity;
        return true;
    }

    private static bool Contains(in StudioFrameRect box, StudioPoint point) =>
        point.X >= box.X && point.X <= box.X + box.Width && point.Y >= box.Y && point.Y <= box.Y + box.Height;

    /// <summary>The colors an annotation is drawn in: its own where it has them, and otherwise its style's. A pointer has no style: white with a black outline.</summary>
    public static (string Fill, string Text) GetEffectiveColors(StudioAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (annotation.Kind == StudioAnnotationKinds.Pointer)
        {
            return (GetCustomColor(annotation.Fill) ?? PointerFill, GetCustomColor(annotation.TextColor) ?? PointerOutline);
        }

        var style = GetStyleColors(annotation.Style);
        var gradient = StudioAnnotationKinds.CanUseStrokeGradient(annotation.Kind) ? annotation.StrokeGradient : null;
        return (gradient?.Start ?? GetCustomColor(annotation.Fill) ?? style.Fill, GetCustomColor(annotation.TextColor) ?? style.Text);
    }

    /// <summary>The fill of a pointer that has none of its own.</summary>
    public const string PointerFill = "#FFFFFF";

    /// <summary>The outline of a pointer that has none of its own.</summary>
    public const string PointerOutline = "#000000";

    /// <summary>A pointer's outline width, as a share of its side.</summary>
    public const double PointerOutlineInSides = 0.04;

    /// <summary>A pointer's shadow: black at this opacity, blurred and offset down and right by <see cref="PointerOutlineInSides"/> of the side, whichever way it is turned.</summary>
    public const double PointerShadowOpacity = 0.35;

    /// <summary>A pointer's side at a scale of 1, in canvas short sides.</summary>
    public static double PointerSizes(StudioAnnotationSize size) => size switch
    {
        StudioAnnotationSize.Small => 0.035,
        StudioAnnotationSize.Large => 0.075,
        _ => 0.05,
    };

    private static TinyClips.Core.Editing.PointerStyle ToEditorStyle(StudioPointerStyle style) => style switch
    {
        StudioPointerStyle.Hand => TinyClips.Core.Editing.PointerStyle.Hand,
        StudioPointerStyle.Text => TinyClips.Core.Editing.PointerStyle.Text,
        _ => TinyClips.Core.Editing.PointerStyle.Arrow,
    };

    /// <summary>
    /// The corners of a pointer on the canvas, unturned: the shared outline of the screenshot
    /// editor's pointer, moved so its hotspot is at <paramref name="anchor"/>, and
    /// <paramref name="side"/> pixels to the unit square.
    /// </summary>
    public static StudioPoint[] GetPointerOutline(StudioPoint anchor, StudioPointerStyle style, double side)
    {
        var editorStyle = ToEditorStyle(style);
        var hotspot = TinyClips.Core.Editing.PointerGeometry.Hotspot(editorStyle);
        var outline = TinyClips.Core.Editing.PointerGeometry.Outline(editorStyle);
        var points = new StudioPoint[outline.Count];
        for (var i = 0; i < points.Length; i++)
        {
            points[i] = new StudioPoint(anchor.X + ((outline[i].X - hotspot.X) * side), anchor.Y + ((outline[i].Y - hotspot.Y) * side));
        }

        return points;
    }

    /// <summary>The unit square a pointer is drawn in, unturned: <paramref name="side"/> pixels wide, placed so its hotspot is at <paramref name="anchor"/>.</summary>
    public static StudioFrameRect GetPointerSquare(StudioPoint anchor, StudioPointerStyle style, double side)
    {
        var hotspot = TinyClips.Core.Editing.PointerGeometry.Hotspot(ToEditorStyle(style));
        return new StudioFrameRect(anchor.X - (hotspot.X * side), anchor.Y - (hotspot.Y * side), side, side);
    }

    /// <summary>The box that holds a pointer's outline, unturned, which is what the preview takes hold of.</summary>
    public static StudioFrameRect GetPointerBounds(StudioPoint anchor, StudioPointerStyle style, double side)
    {
        var editorStyle = ToEditorStyle(style);
        var hotspot = TinyClips.Core.Editing.PointerGeometry.Hotspot(editorStyle);
        var bounds = TinyClips.Core.Editing.PointerGeometry.OutlineBounds(editorStyle);
        return new StudioFrameRect(
            anchor.X + ((bounds.X - hotspot.X) * side), anchor.Y + ((bounds.Y - hotspot.Y) * side), bounds.Width * side, bounds.Height * side);
    }

    /// <summary>A text in capitals when it is <c>#RRGGBB</c>. Null for anything else, which leaves the style's color.</summary>
    public static string? GetCustomColor(string? text) =>
        text is { Length: 7 } && text[0] == '#' && text.AsSpan(1).IndexOfAnyExcept(HexDigits) < 0 ? text.ToUpperInvariant() : null;

    private static readonly System.Buffers.SearchValues<char> HexDigits =
        System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>The colors a style gives, which the pickers show until they are changed.</summary>
    public static (string Fill, string Text) GetStyleColors(StudioAnnotationStyle style) => style switch
    {
        StudioAnnotationStyle.Blue => ("#0A84FF", "#FFFFFF"),
        StudioAnnotationStyle.Yellow => ("#FFD60A", "#1C1C1E"),
        StudioAnnotationStyle.White => ("#FFFFFF", "#1C1C1E"),
        StudioAnnotationStyle.Dark => ("#1C1C1E", "#FFFFFF"),
        StudioAnnotationStyle.Lagoon => ("#3547D4", "#FFFFFF"),
        StudioAnnotationStyle.Berry => ("#6027B9", "#FFFFFF"),
        StudioAnnotationStyle.Sunrise => ("#FF896E", "#192441"),
        StudioAnnotationStyle.Sticker => ("#5842B7", "#FFFFFF"),
        StudioAnnotationStyle.Neon => ("#BCF643", "#192441"),
        _ => ("#FF453A", "#FFFFFF"),
    };

    public static (string? GradientEnd, string? Outline) GetStyleEffect(StudioAnnotationStyle style) => style switch
    {
        StudioAnnotationStyle.Lagoon => ("#007968", null),
        StudioAnnotationStyle.Berry => ("#C51D63", null),
        StudioAnnotationStyle.Sunrise => ("#FFDF54", null),
        StudioAnnotationStyle.Sticker => (null, "#FFFFFF"),
        StudioAnnotationStyle.Neon => (null, "#192441"),
        _ => (null, null),
    };

    /// <summary>An emoji's font at a scale of 1, in canvas short sides.</summary>
    private static double EmojiSize(StudioAnnotationSize size) => size switch
    {
        StudioAnnotationSize.Small => 0.06,
        StudioAnnotationSize.Large => 0.13,
        _ => 0.09,
    };

    private static (double Font, double Stroke) Sizes(StudioAnnotationSize size) => size switch
    {
        StudioAnnotationSize.Small => (0.028, 0.006),
        StudioAnnotationSize.Large => (0.05, 0.013),
        _ => (0.036, 0.009),
    };
}
