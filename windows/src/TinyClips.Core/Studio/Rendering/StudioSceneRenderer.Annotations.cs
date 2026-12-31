using System.Numerics;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using Ink = TinyClips.Core.Editing;

namespace TinyClips.Core.Studio.Rendering;

/// <summary>Arrows, callouts, text boxes, rectangles, ellipses, redactions and emoji, over the camera and under the badge (section 6.10 of the project format).</summary>
public sealed partial class StudioSceneRenderer
{
    private const int MaxCachedTextLayouts = 32;

    /// <summary>How far a pointer or a shaft runs into the shape it joins, so that no seam shows between them.</summary>
    private const float JoinOverlap = 1;

    private readonly Dictionary<(string Text, float Font, float MaxWidth), IDWriteTextLayout> _textLayouts = new();
    private readonly Dictionary<float, IDWriteTextFormat> _textFormats = new();
    /// <summary>The most a redaction is blurred, in pixels of standard deviation, which keeps the effect fast.</summary>
    private const float MaxRedactBlur = 250;

    /// <summary>How dark an emoji's shadow is (section 6.10).</summary>
    private const float EmojiShadowOpacity = 0.45f;

    private readonly Dictionary<(string Text, float Font), IDWriteTextLayout> _emojiLayouts = new();

    // An emoji with a shadow, drawn by itself before the frame, for its shadow to be made from.
    // Drawing it into a command list in the middle of a frame fails in Direct2D once another color
    // glyph has been drawn in that frame.
    private readonly Dictionary<(string Text, float Font), (ID2D1Bitmap1 Picture, float Margin)> _emojiPictures = new();
    private IDWriteFactory? _annotationWriteFactory;
    private ID2D1StrokeStyle? _arrowStroke;
    private ID2D1StrokeStyle? _openShapeStroke;

    // A pointer with a shadow, drawn in black by itself before the frame, for its shadow to be made
    // from, at the side it is drawn at. Kept for as long as it is drawn, as an emoji's is.
    private readonly Dictionary<(StudioPointerStyle Style, float Side), (ID2D1Bitmap1 Picture, float Margin)> _pointerPictures = new();

    // What is under a redaction is copied here, and then blurred or pixelated back over it.
    private ID2D1Bitmap1? _redactPicture;
    private Crop? _redactCrop;
    private Border? _redactBorder;
    private GaussianBlur? _redactBlur;
    private AffineTransform2D? _redactShrink;
    private Crop? _redactCells;
    private AffineTransform2D? _redactGrow;

    private readonly List<StudioResolvedAnnotation> _annotations = [];

    // An image's or a video's shadow is drawn into its own bitmap before the frame, as the screen's
    // and the camera's are: drawing it during the frame would begin a second draw on the same
    // context. One slot per overlay with a shadow, in the order they are drawn, so a still frame reuses them.
    private readonly List<CachedShadow> _imageShadows = [];
    private readonly Dictionary<int, CachedShadow> _preparedImageShadows = [];

    private bool PrepareAnnotations(StudioProject project, in StudioResolvedFrame frame, double time, int width, int height, string? unfadedId)
    {
        _annotations.Clear();
        var hasLenses = false;
        var annotations = project.Overlays.Annotations;
        var spotlight = StudioAnnotationGeometry.ActiveSpotlightIndex(annotations, time);
        for (var index = 0; index < annotations.Length; index++)
        {
            var annotation = annotations[index];
            // Only the first spotlight on screen draws; a file with overlapping ones shows no more.
            if (annotation.Kind == StudioAnnotationKinds.Spotlight && index != spotlight) continue;
            var fades = !(unfadedId is { Length: > 0 } && annotation.Id == unfadedId);
            // A fade at the very start or end leaves it resolved at opacity 0, which draws nothing.
            if (StudioAnnotationGeometry.TryResolve(annotation, index, frame, time, width, height, out var resolved, fades)
                && resolved.Opacity > 0)
            {
                _annotations.Add(resolved);
                hasLenses |= resolved.Kind == StudioAnnotationKinds.Magnify;
            }
        }
        PrepareEmojiPictures();
        PreparePointerPictures();
        PrepareImageShadows();
        return hasLenses;
    }

    private void PrepareImageShadows()
    {
        _preparedImageShadows.Clear();
        var slot = 0;
        foreach (var resolved in _annotations)
        {
            if (!StudioAnnotationKinds.IsMedia(resolved.Kind) || !resolved.HasShadow)
            {
                continue;
            }

            if (slot == _imageShadows.Count)
            {
                _imageShadows.Add(new CachedShadow());
            }

            var rect = PixelAlign(resolved.Rect);
            if (EnsureShadow(_imageShadows[slot], rect.Width, rect.Height, resolved.Radius, ImageShape(resolved), ImageShadow(rect)) is { } shadow)
            {
                _preparedImageShadows[resolved.Index] = shadow;
            }

            slot++;
        }

        for (var extra = _imageShadows.Count - 1; extra >= slot; extra--)
        {
            _imageShadows[extra].Dispose();
            _imageShadows.RemoveAt(extra);
        }
    }

    private static StudioCameraShape ImageShape(in StudioResolvedAnnotation image) =>
        image.Radius > 0 ? StudioCameraShape.RoundedRectangle : StudioCameraShape.Rectangle;

    private static StudioResolvedShadow ImageShadow(StudioFrameRect rect) =>
        new(Math.Min(rect.Width, rect.Height) * 0.04, Math.Min(rect.Width, rect.Height) * 0.012, 0.5);

    private void DrawAnnotations(int width, int height, ID2D1Bitmap1 target, StudioProject project, string projectDirectory, StudioRenderQuality quality, ref bool began)
    {
        foreach (var resolved in _annotations)
        {
            if (resolved.Kind is StudioAnnotationKinds.Magnify or StudioAnnotationKinds.Spotlight) continue;
            if (resolved.Kind == StudioAnnotationKinds.Redact)
            {
                DrawRedaction(resolved, target, width, height, ref began);
                continue;
            }

            if (StudioAnnotationKinds.IsMedia(resolved.Kind))
            {
                ID2D1BitmapBrush1 brush;
                int pictureWidth, pictureHeight;
                var pictureRotation = 0;
                if (resolved.Kind == StudioAnnotationKinds.Video)
                {
                    // A video whose frame is not here (a missing or undecodable file) is left out, as a missing image is.
                    if (!_overlayVideos.TryGetValue(resolved.Index, out var video)) continue;
                    (brush, pictureWidth, pictureHeight, pictureRotation) =
                        (video.Brush, video.Frame.Width, video.Frame.Height, video.Frame.RotationDegrees);
                }
                else if (GetOverlayPicture(project, projectDirectory, resolved.MediaSourceId) is { Brush: { } imageBrush } picture)
                {
                    (brush, pictureWidth, pictureHeight) = (imageBrush, picture.Width, picture.Height);
                }
                else
                {
                    continue;
                }

                var rect = PixelAlign(resolved.Rect);
                _preparedImageShadows.TryGetValue(resolved.Index, out var shadow);
                var imageTransform = _context.Transform;
                var fades = false;
                try
                {
                    // Rotate first, so the fading layer's bounds turn with the image and do not clip it.
                    _context.Transform = Matrix3x2.CreateRotation((float)(resolved.Rotation * Math.PI / 180), ToVector(resolved.Anchor)) * imageTransform;
                    fades = BeginFade((float)resolved.Opacity, rect, shadow);
                    if (shadow is not null) DrawShadow(shadow, rect);
                    DrawLayer(
                        brush,
                        pictureWidth,
                        pictureHeight,
                        rect,
                        new StudioFrameRect(0, 0, 1, 1),
                        resolved.Radius,
                        ImageShape(resolved),
                        mirror: false,
                        quality: quality,
                        rotationDegrees: pictureRotation,
                        preserveTransform: true);
                }
                finally
                {
                    EndFade(fades);
                    _context.Transform = imageTransform;
                }

                continue;
            }

            var transform = _context.Transform;
            _context.Transform = Matrix3x2.CreateRotation((float)(resolved.Rotation * Math.PI / 180), ToVector(resolved.Anchor)) * transform;
            try
            {
                if (resolved.IsArea)
                {
                    DrawShape(resolved);
                }
                else if (resolved.IsArrow)
                {
                    DrawArrow(resolved);
                }
                else if (resolved.IsLine)
                {
                    DrawLine(resolved);
                }
                else if (resolved.IsPointer)
                {
                    DrawPointer(resolved);
                }
                else if (resolved.IsEmoji)
                {
                    DrawEmoji(resolved, width, height);
                }
                else
                {
                    DrawAnnotationBox(resolved, width, height);
                }
            }
            finally
            {
                _context.Transform = transform;
            }
        }
    }

    private void DrawArrow(in StudioResolvedAnnotation arrow)
    {
        var tip = ToVector(arrow.Anchor);
        var tail = ToVector(arrow.Tail);
        if (arrow.ArrowBend != 0 || arrow.HasEffect)
        {
            var options = Ink.ArrowShapeOptions.Classic with { Bend = arrow.ArrowBend };
            var outline = Ink.ArrowGeometry.Build(new(arrow.Tail.X, arrow.Tail.Y), new(arrow.Anchor.X, arrow.Anchor.Y),
                arrow.Stroke, options, Ink.StrokeCap.Round, Ink.StrokeJoin.Round, sizeScale: 0);
            if (outline.Points.Count == 0) return;
            using var geometry = CreatePolygonGeometry(outline.Points.Select(p => new StudioPoint(p.X, p.Y)).ToArray());
            var curveBounds = StudioAnnotationGeometry.ArrowBounds(arrow.Tail, arrow.Anchor, arrow.ArrowBend,
                arrow.Stroke * Ink.ArrowGeometry.HeadLengthPerWidth + arrow.Rim + 1);
            var fade = BeginFade((float)arrow.Opacity, curveBounds, null);
            try { DrawInk(arrow, geometry, tail, tip); }
            finally { EndFade(fade); }
            return;
        }
        var headBase = ToVector(arrow.HeadBase);
        var along = headBase - tip;
        var head = along.Length();
        if (!(head > 0))
        {
            return;
        }

        var direction = along / head;
        var across = new Vector2(-direction.Y, direction.X) * (float)arrow.HalfWidth;
        var stroke = (float)arrow.Stroke;
        var reach = stroke + (float)arrow.HalfWidth + 1;
        var bounds = new StudioFrameRect(
            Math.Min(tip.X, tail.X) - reach,
            Math.Min(tip.Y, tail.Y) - reach,
            Math.Abs(tip.X - tail.X) + (2 * reach),
            Math.Abs(tip.Y - tail.Y) + (2 * reach));

        _brush.Color = ParseColor(arrow.Fill, White);
        var fades = BeginFade((float)arrow.Opacity, bounds, null);
        try
        {
            _arrowStroke ??= _factory.CreateStrokeStyle(new StrokeStyleProperties
            {
                StartCap = CapStyle.Round,
                EndCap = CapStyle.Flat,
                DashCap = CapStyle.Flat,
                LineJoin = LineJoin.Round,
                MiterLimit = 10,
                DashStyle = DashStyle.Solid,
            });

            // Into the middle of the head, which hides the end of the line.
            if (arrow.HasShaft)
            {
                _context.DrawLine(tail, headBase - (direction * (head / 2)), _brush, stroke, _arrowStroke);
            }

            FillTriangle(tip, headBase + across, headBase - across);
        }
        finally
        {
            EndFade(fades);
        }
    }

    /// <summary>A straight stroke from the anchor to the tail with round ends and no head. It fades as one.</summary>
    private void DrawLine(in StudioResolvedAnnotation line)
    {
        var start = ToVector(line.Anchor);
        var end = ToVector(line.Tail);
        var stroke = (float)line.Stroke;
        var reach = (stroke / 2) + line.Rim + 1;
        var bounds = new StudioFrameRect(
            Math.Min(start.X, end.X) - reach,
            Math.Min(start.Y, end.Y) - reach,
            Math.Abs(start.X - end.X) + (2 * reach),
            Math.Abs(start.Y - end.Y) + (2 * reach));

        _brush.Color = ParseColor(line.Fill, White);
        var fades = BeginFade((float)(line.Opacity * line.FillOpacity), bounds, null);
        try
        {
            if (line.HasEffect)
            {
                using var geometry = _factory.CreatePathGeometry();
                using var sink = geometry.Open();
                sink.BeginFigure(start, FigureBegin.Hollow);
                sink.AddLine(end);
                sink.EndFigure(FigureEnd.Open);
                sink.Close();
                DrawInk(line, geometry, end, start, stroke);
            }
            else _context.DrawLine(start, end, _brush, stroke, GetRoundStroke());
        }
        finally
        {
            EndFade(fades);
        }
    }

    /// <summary>
    /// A mouse pointer: the outline the screenshot editor's pointer has, filled and then outlined
    /// with round corners, over its shadow. The shadow is the same cursor in black, blurred, and
    /// moved down and right on the screen whichever way the pointer is turned.
    /// </summary>
    private void DrawPointer(in StudioResolvedAnnotation pointer)
    {
        var outlineWidth = (float)pointer.Stroke;
        var points = StudioAnnotationGeometry.GetPointerOutline(pointer.Anchor, pointer.PointerStyle, pointer.PointerSide);
        var box = StudioAnnotationGeometry.GetPointerBounds(pointer.Anchor, pointer.PointerStyle, pointer.PointerSide);
        var reach = (outlineWidth / 2) + 1;
        if (pointer.HasShadow)
        {
            reach += (outlineWidth * 3) + (outlineWidth * 1.5f);
        }

        var bounds = new StudioFrameRect(box.X - reach, box.Y - reach, box.Width + (2 * reach), box.Height + (2 * reach));
        using var geometry = CreatePolygonGeometry(points);
        var fades = BeginFade((float)(pointer.Opacity * pointer.FillOpacity), bounds, null);
        Shadow? shadow = null;
        try
        {
            if (pointer.HasShadow && _pointerPictures.TryGetValue((pointer.PointerStyle, (float)pointer.PointerSide), out var cached))
            {
                var square = StudioAnnotationGeometry.GetPointerSquare(pointer.Anchor, pointer.PointerStyle, pointer.PointerSide);
                var turn = Matrix3x2.CreateRotation((float)(-pointer.Rotation * Math.PI / 180));
                var offset = Vector2.Transform(new Vector2(outlineWidth, outlineWidth), turn);
                shadow = new Shadow(_context) { Optimization = ShadowOptimization.Balanced, Color = new Vector4(0, 0, 0, (float)StudioAnnotationGeometry.PointerShadowOpacity) };
                shadow.SetInput(0, cached.Picture, true);
                shadow.BlurStandardDeviation = Math.Min(MaxRedactBlur, outlineWidth);
                _context.DrawImage(
                    shadow,
                    new Vector2((float)square.X - cached.Margin, (float)square.Y - cached.Margin) + offset,
                    InterpolationMode.Linear,
                    CompositeMode.SourceOver);
            }

            _brush.Color = ParseColor(pointer.Fill, White);
            _context.FillGeometry(geometry, _brush);
            if (outlineWidth > 0)
            {
                _brush.Color = ParseColor(pointer.TextColor, Black);
                _context.DrawGeometry(geometry, _brush, outlineWidth, GetRoundStroke());
            }
        }
        finally
        {
            EndFade(fades);
            shadow?.Dispose();
        }
    }

    private ID2D1PathGeometry CreatePolygonGeometry(IReadOnlyList<StudioPoint> points)
    {
        var geometry = _factory.CreatePathGeometry();
        using (var sink = geometry.Open())
        {
            sink.SetFillMode(FillMode.Winding);
            sink.BeginFigure(ToVector(points[0]), FigureBegin.Filled);
            for (var i = 1; i < points.Count; i++)
            {
                sink.AddLine(ToVector(points[i]));
            }

            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }

        return geometry;
    }

    /// <summary>
    /// Has the black picture of every pointer with a shadow in this frame ready, at the side it is
    /// drawn at. Outside BeginDraw, because each is drawn into a target of its own.
    /// </summary>
    private void PreparePointerPictures()
    {
        HashSet<(StudioPointerStyle Style, float Side)>? used = null;
        foreach (var pointer in _annotations)
        {
            if (!pointer.IsPointer || !pointer.HasShadow)
            {
                continue;
            }

            var key = (Style: pointer.PointerStyle, Side: (float)pointer.PointerSide);
            (used ??= []).Add(key);
            if (_pointerPictures.ContainsKey(key))
            {
                continue;
            }

            var outlineWidth = (float)pointer.Stroke;
            var margin = MathF.Ceiling(outlineWidth) + 2;
            var size = Math.Max(1, (int)MathF.Ceiling(key.Side + (2 * margin)));
            var picture = CreateLayerBitmap(size, size);
            try
            {
                var square = StudioAnnotationGeometry.GetPointerSquare(default, key.Style, key.Side);
                var points = StudioAnnotationGeometry.GetPointerOutline(new StudioPoint(margin - square.X, margin - square.Y), key.Style, key.Side);
                using var geometry = CreatePolygonGeometry(points);
                DrawInto(picture, () =>
                {
                    _context.Clear(new Color4(0, 0, 0, 0));
                    _brush.Color = Black;
                    _context.FillGeometry(geometry, _brush);
                    if (outlineWidth > 0)
                    {
                        _context.DrawGeometry(geometry, _brush, outlineWidth, GetRoundStroke());
                    }
                });
            }
            catch
            {
                picture.Dispose();
                throw;
            }

            _pointerPictures[key] = (picture, margin);
        }

        var keep = Math.Max(MaxCachedTextLayouts, used?.Count ?? 0);
        if (_pointerPictures.Count > keep)
        {
            foreach (var key in _pointerPictures.Keys.ToArray())
            {
                if (used?.Contains(key) == true)
                {
                    continue;
                }

                _pointerPictures[key].Picture.Dispose();
                _pointerPictures.Remove(key);
                if (_pointerPictures.Count <= keep)
                {
                    break;
                }
            }
        }
    }

    private void ForgetPointerPictures()
    {
        foreach (var (picture, _) in _pointerPictures.Values)
        {
            picture.Dispose();
        }

        _pointerPictures.Clear();
    }

    /// <summary>Round ends and corners, for a line and for the outline of a pointer or an open shape.</summary>
    private ID2D1StrokeStyle GetRoundStroke() => _openShapeStroke ??= _factory.CreateStrokeStyle(new StrokeStyleProperties
    {
        StartCap = CapStyle.Round,
        EndCap = CapStyle.Round,
        DashCap = CapStyle.Round,
        LineJoin = LineJoin.Round,
        MiterLimit = 10,
        DashStyle = DashStyle.Solid,
    });

    private void DrawInk(in StudioResolvedAnnotation annotation, ID2D1Geometry geometry, Vector2 start, Vector2 end, float stroke = 0)
    {
        if (annotation.OutlineColor is { } rim)
        {
            _brush.Color = ParseColor(rim, White);
            _context.DrawGeometry(geometry, _brush, stroke + 2 * (float)annotation.Rim, GetRoundStroke());
        }

        _brush.Color = ParseColor(annotation.Fill, White);
        using var gradient = MakeGradient(annotation.GradientEnd, annotation.GradientAngle, start, end,
            annotation.IsStroke ? annotation.Stroke : 0);
        ID2D1Brush ink = gradient is null ? _brush : gradient;
        if (stroke > 0) _context.DrawGeometry(geometry, ink, stroke, GetRoundStroke());
        else _context.FillGeometry(geometry, ink);
    }

    // The first stop (and alpha for both stops) is the solid brush, also the degenerate-axis fallback.
    private ID2D1LinearGradientBrush? MakeGradient(string? last, double? angle, Vector2 start, Vector2 end, double strokeWidth = 0)
    {
        if (last is null) return null;
        (start, end) = Ink.AnnotationGradient.VectorAxis(start, end, angle, strokeWidth);
        if (start == end) return null;
        var first = _brush.Color;
        var second = ParseColor(last, White);
        using var stops = _context.CreateGradientStopCollection(new[]
        {
            new GradientStop(0, first), new GradientStop(1, new Color4(second.R, second.G, second.B, first.A)),
        });
        return _context.CreateLinearGradientBrush(new LinearGradientBrushProperties(start, end), stops);
    }

    private ID2D1LinearGradientBrush? PrepareShapeFill(in StudioResolvedAnnotation shape)
    {
        var color = ParseColor(shape.ShapeFill, White);
        _brush.Color = new Color4(color.R, color.G, color.B, (float)shape.ShapeFillOpacity);
        var rect = shape.Rect;
        return MakeGradient(shape.FillGradient?.End, shape.FillGradient?.Angle,
            new((float)rect.X, (float)rect.Y), new((float)(rect.X + rect.Width), (float)(rect.Y + rect.Height)));
    }

    private void DrawInk(in StudioResolvedAnnotation annotation, ID2D1Geometry geometry, StudioFrameRect bounds, float stroke = 0) =>
        DrawInk(annotation, geometry, new Vector2((float)bounds.X, (float)bounds.Y),
            new Vector2((float)(bounds.X + bounds.Width), (float)(bounds.Y + bounds.Height)), stroke);

    private void DrawAnnotationBox(in StudioResolvedAnnotation annotation, int width, int height)
    {
        var layout = GetTextLayout(annotation.Text, (float)annotation.Font, (float)annotation.MaxTextWidth);
        var metrics = layout.Metrics;
        var placed = StudioAnnotationGeometry.LayoutBox(annotation, metrics.Width, metrics.Height, width, height);
        var box = placed.Box;
        if (placed.Shape != StudioCalloutShape.Rectangle || annotation.HasEffect)
        {
            DrawCalloutBubble(annotation, placed, layout, metrics);
            return;
        }

        var left = box.X;
        var top = box.Y;
        var right = box.X + box.Width;
        var bottom = box.Y + box.Height;
        if (placed.HasPointer)
        {
            left = Math.Min(left, annotation.Anchor.X);
            top = Math.Min(top, annotation.Anchor.Y);
            right = Math.Max(right, annotation.Anchor.X);
            bottom = Math.Max(bottom, annotation.Anchor.Y);
        }

        var fill = ParseColor(annotation.Fill, White);
        var fades = BeginFade((float)annotation.Opacity, new StudioFrameRect(left, top, right - left, bottom - top), null);
        try
        {
            _brush.Color = fill;
            if (placed.HasPointer)
            {
                var a = ToVector(placed.PointerA);
                var b = ToVector(placed.PointerB);
                var tip = ToVector(annotation.Anchor);
                var midpoint = (a + b) / 2;
                var inward = midpoint - tip;
                var length = inward.Length();
                var overlap = length > 0 ? inward / length * JoinOverlap : Vector2.Zero;
                FillTriangle(tip, a + overlap, b + overlap);
            }

            var radius = (float)annotation.Radius;
            if (annotation.FillOpacity > 0)
            {
                _brush.Color = annotation.FillOpacity < 1 ? new Color4(fill.R, fill.G, fill.B, fill.A * (float)annotation.FillOpacity) : fill;
                _context.FillRoundedRectangle(
                    new RoundedRectangle(new RawRectF((float)box.X, (float)box.Y, (float)(box.X + box.Width), (float)(box.Y + box.Height)), radius, radius),
                    _brush);
            }

            // The layout is as wide as the most text can be and centers its lines in that, so
            // its middle goes on the middle of the box.
            _brush.Color = ParseColor(annotation.TextColor, Black);
            var origin = new Vector2(
                (float)(box.X + (box.Width / 2) - (annotation.MaxTextWidth / 2)),
                (float)placed.TextRect.Y - metrics.Top);
            _context.DrawTextLayout(origin, layout, _brush, DrawTextOptions.EnableColorFont);
        }
        finally
        {
            EndFade(fades);
        }
    }

    /// <summary>
    /// An oval or a thought bubble: its outline, with the tail of the oval or the dots of the thought,
    /// filled as one shape, and the text centered in it.
    /// </summary>
    private void DrawCalloutBubble(in StudioResolvedAnnotation annotation, in StudioAnnotationBox placed, IDWriteTextLayout layout, TextMetrics metrics)
    {
        var box = placed.Box;
        var left = box.X;
        var top = box.Y;
        var right = box.X + box.Width;
        var bottom = box.Y + box.Height;
        if (placed.HasPointer)
        {
            left = Math.Min(left, annotation.Anchor.X);
            top = Math.Min(top, annotation.Anchor.Y);
            right = Math.Max(right, annotation.Anchor.X);
            bottom = Math.Max(bottom, annotation.Anchor.Y);
        }

        var fill = ParseColor(annotation.Fill, White);
        var margin = annotation.Rim + 1;
        var bounds = new StudioFrameRect(left - margin, top - margin, right - left + 2 * margin, bottom - top + 2 * margin);
        var fades = BeginFade((float)annotation.Opacity, bounds, null);
        try
        {
            if (annotation.HasEffect && annotation.FillOpacity > 0)
            {
                using ID2D1Geometry geometry = annotation.Kind == StudioAnnotationKinds.Text
                    ? _factory.CreateRoundedRectangleGeometry(new RoundedRectangle(new RawRectF((float)left, (float)top, (float)right, (float)bottom),
                        (float)annotation.Radius, (float)annotation.Radius))
                    : CreateCalloutGeometry(StudioAnnotationGeometry.GetCalloutContours(annotation, placed));
                var backgroundFade = BeginFade((float)annotation.FillOpacity, bounds, null);
                try { DrawInk(annotation, geometry, box); }
                finally { EndFade(backgroundFade); }
            }
            else if (annotation.FillOpacity > 0)
            {
                using var geometry = CreateCalloutGeometry(StudioAnnotationGeometry.GetCalloutContours(annotation, placed));
                _brush.Color = annotation.FillOpacity < 1 ? new Color4(fill.R, fill.G, fill.B, fill.A * (float)annotation.FillOpacity) : fill;
                _context.FillGeometry(geometry, _brush);
            }

            _brush.Color = ParseColor(annotation.TextColor, Black);
            var origin = new Vector2(
                (float)(box.X + (box.Width / 2) - (annotation.MaxTextWidth / 2)),
                (float)placed.TextRect.Y - metrics.Top);
            _context.DrawTextLayout(origin, layout, _brush, DrawTextOptions.EnableColorFont);
        }
        finally
        {
            EndFade(fades);
        }
    }

    private ID2D1PathGeometry CreateCalloutGeometry(IReadOnlyList<TinyClips.Core.Editing.CalloutPath> contours)
    {
        var geometry = _factory.CreatePathGeometry();
        using var sink = geometry.Open();
        sink.SetFillMode(FillMode.Winding);
        foreach (var contour in contours)
        {
            sink.BeginFigure(ToVector(contour.Start), FigureBegin.Filled);
            foreach (var segment in contour.Segments)
            {
                if (segment.Arc is { } arc)
                {
                    sink.AddArc(new ArcSegment(ToVector(segment.End), new Size((float)arc.RadiusX, (float)arc.RadiusY), 0, SweepDirection.Clockwise, ArcSize.Small));
                }
                else if (segment.Control is { } control)
                {
                    sink.AddQuadraticBezier(new QuadraticBezierSegment { Point1 = ToVector(control), Point2 = ToVector(segment.End) });
                }
                else
                {
                    sink.AddLine(ToVector(segment.End));
                }
            }

            sink.EndFigure(FigureEnd.Closed);
        }

        sink.Close();
        return geometry;
    }

    /// <summary>
    /// An emoji in color, with its cached bitmap blurred into a shadow underneath.
    /// </summary>
    private void DrawEmoji(in StudioResolvedAnnotation emoji, int width, int height)
    {
        var layout = GetEmojiLayout(emoji.Text, (float)emoji.Font);
        var metrics = layout.Metrics;
        var rect = StudioAnnotationGeometry.LayoutEmoji(emoji, metrics.Width, metrics.Height, width, height);
        var origin = new Vector2((float)rect.X - metrics.Left, (float)rect.Y - metrics.Top);
        var (shadowOffset, shadowBlur) = StudioAnnotationGeometry.GetEmojiShadow(emoji.Font);
        var hasShadow = emoji.HasShadow;
        var reach = hasShadow ? (shadowBlur * 3) + shadowOffset : 0;
        var bounds = new StudioFrameRect(rect.X - reach, rect.Y - reach, rect.Width + (2 * reach), rect.Height + (2 * reach));

        var fades = BeginFade((float)emoji.Opacity, bounds, null);
        Shadow? shadow = null;
        try
        {
            if (hasShadow)
            {
                var (picture, margin) = _emojiPictures[(emoji.Text, (float)emoji.Font)];

                // One effect per emoji: Direct2D draws later than it is asked to, and an effect shared
                // by two emoji in a frame would have its input swapped before the first was drawn.
                shadow = new Shadow(_context) { Optimization = ShadowOptimization.Balanced, Color = new Vector4(0, 0, 0, EmojiShadowOpacity) };
                shadow.SetInput(0, picture, true);
                shadow.BlurStandardDeviation = Math.Min(MaxRedactBlur, (float)shadowBlur);
                _context.DrawImage(shadow, new Vector2((float)rect.X - margin, (float)(rect.Y + shadowOffset) - margin), InterpolationMode.Linear, CompositeMode.SourceOver);
            }

            _brush.Color = Black;
            _context.DrawTextLayout(origin, layout, _brush, DrawTextOptions.EnableColorFont);
        }
        finally
        {
            EndFade(fades);
            shadow?.Dispose();
        }
    }

    /// <summary>
    /// Has the picture of every emoji with a shadow in this frame ready. Outside BeginDraw, because
    /// each is drawn into a target of its own.
    /// </summary>
    private void PrepareEmojiPictures()
    {
        HashSet<(string Text, float Font)>? used = null;
        foreach (var emoji in _annotations)
        {
            if (!emoji.IsEmoji || !emoji.HasShadow)
            {
                continue;
            }

            var key = (emoji.Text, (float)emoji.Font);
            (used ??= []).Add(key);
            if (_emojiPictures.ContainsKey(key))
            {
                continue;
            }

            var layout = GetEmojiLayout(emoji.Text, key.Item2);
            var metrics = layout.Metrics;

            // A glyph's ink may reach a little past its layout box.
            var margin = MathF.Ceiling(key.Item2 * 0.1f) + 1;
            var picture = CreateLayerBitmap(
                Math.Max(1, (int)MathF.Ceiling(metrics.Width + (2 * margin))),
                Math.Max(1, (int)MathF.Ceiling(metrics.Height + (2 * margin))));
            try
            {
                DrawInto(picture, () =>
                {
                    _context.Clear(new Color4(0, 0, 0, 0));
                    _brush.Color = Black;
                    _context.DrawTextLayout(new Vector2(margin - metrics.Left, margin - metrics.Top), layout, _brush, DrawTextOptions.EnableColorFont);
                });
            }
            catch
            {
                picture.Dispose();
                throw;
            }

            _emojiPictures[key] = (picture, margin);
        }

        var keep = Math.Max(MaxCachedTextLayouts, used?.Count ?? 0);
        if (_emojiPictures.Count > keep)
        {
            foreach (var key in _emojiPictures.Keys.ToArray())
            {
                if (used?.Contains(key) == true)
                {
                    continue;
                }

                _emojiPictures[key].Picture.Dispose();
                _emojiPictures.Remove(key);
                if (_emojiPictures.Count <= keep)
                {
                    break;
                }
            }
        }
    }

    private void ForgetEmojiPictures()
    {
        foreach (var (picture, _) in _emojiPictures.Values)
        {
            picture.Dispose();
        }

        _emojiPictures.Clear();
    }

    /// <summary>A shape: its inside, if it has one, and then its outline over it, centered on its edge.</summary>
    private void DrawShape(in StudioResolvedAnnotation shape)
    {
        if (shape.Kind is not (StudioAnnotationKinds.Rectangle or StudioAnnotationKinds.Ellipse))
        {
            DrawOutlinedShape(shape);
            return;
        }

        var rect = shape.Rect;
        var stroke = (float)shape.Stroke;
        var reach = (stroke / 2) + shape.Rim + 1;
        var bounds = new StudioFrameRect(rect.X - reach, rect.Y - reach, rect.Width + (2 * reach), rect.Height + (2 * reach));
        var edges = new RawRectF((float)rect.X, (float)rect.Y, (float)(rect.X + rect.Width), (float)(rect.Y + rect.Height));
        var isEllipse = shape.Kind == StudioAnnotationKinds.Ellipse;
        var radius = (float)shape.Radius;
        var ellipse = new Ellipse(
            new Vector2((float)(rect.X + (rect.Width / 2)), (float)(rect.Y + (rect.Height / 2))),
            (float)(rect.Width / 2),
            (float)(rect.Height / 2));
        var rounded = new RoundedRectangle(edges, radius, radius);

        var fades = BeginFade((float)shape.Opacity, bounds, null);
        try
        {
            if (shape.ShapeFill.Length > 0 && shape.ShapeFillOpacity > 0)
            {
                using var gradient = PrepareShapeFill(shape);
                ID2D1Brush fill = gradient is null ? _brush : gradient;
                if (isEllipse)
                {
                    _context.FillEllipse(ellipse, fill);
                }
                else
                {
                    _context.FillRoundedRectangle(rounded, fill);
                }
            }

            if (stroke > 0 && shape.HasEffect)
            {
                using ID2D1Geometry geometry = isEllipse ? _factory.CreateEllipseGeometry(ellipse) : _factory.CreateRoundedRectangleGeometry(rounded);
                DrawInk(shape, geometry, rect, stroke);
            }
            else if (stroke > 0)
            {
                _brush.Color = ParseColor(shape.Fill, White);
                if (isEllipse)
                {
                    _context.DrawEllipse(ellipse, _brush, stroke);
                }
                else
                {
                    _context.DrawRoundedRectangle(rounded, _brush, stroke);
                }
            }
        }
        finally
        {
            EndFade(fades);
        }
    }

    /// <summary>
    /// A star, a triangle, a diamond, a polygon or a heart, with its outline centered on its edge, or a
    /// checkmark or an X mark, which are open strokes with round ends and corners and are never filled.
    /// </summary>
    private void DrawOutlinedShape(in StudioResolvedAnnotation shape)
    {
        if (StudioAnnotationKinds.ToShapeKind(shape.Kind) is not { } kind)
        {
            return;
        }

        var rect = shape.Rect;
        var outline = TinyClips.Core.Editing.ShapeGeometry.Outline(
            kind, new TinyClips.Core.Editing.RectD(rect.X, rect.Y, rect.Width, rect.Height), shape.ShapeOptions);
        var stroke = (float)shape.Stroke;
        // Sharp star tips can reach past the stroke's half width, up to its miter limit.
        var reach = (outline.IsClosed ? stroke * 5 : stroke / 2) + shape.Rim + 1;
        var bounds = new StudioFrameRect(rect.X - reach, rect.Y - reach, rect.Width + (2 * reach), rect.Height + (2 * reach));
        using var geometry = _factory.CreatePathGeometry();
        using (var sink = geometry.Open())
        {
            var begin = outline.IsClosed ? FigureBegin.Filled : FigureBegin.Hollow;
            var end = outline.IsClosed ? FigureEnd.Closed : FigureEnd.Open;
            if (outline.Curves.Count > 0)
            {
                sink.BeginFigure(ToVector(outline.Start), begin);
                foreach (var curve in outline.Curves)
                {
                    sink.AddBezier(new BezierSegment(ToVector(curve.Control1), ToVector(curve.Control2), ToVector(curve.End)));
                }

                sink.EndFigure(end);
            }

            foreach (var path in outline.Subpaths)
            {
                if (path.Count < 2) continue;
                sink.BeginFigure(ToVector(path[0]), begin);
                for (var i = 1; i < path.Count; i++)
                {
                    sink.AddLine(ToVector(path[i]));
                }

                sink.EndFigure(end);
            }

            sink.Close();
        }

        var fades = BeginFade((float)shape.Opacity, bounds, null);
        try
        {
            if (outline.IsClosed && shape.ShapeFill.Length > 0 && shape.ShapeFillOpacity > 0)
            {
                using var gradient = PrepareShapeFill(shape);
                ID2D1Brush fill = gradient is null ? _brush : gradient;
                _context.FillGeometry(geometry, fill);
            }

            if (stroke > 0 && shape.HasEffect)
            {
                DrawInk(shape, geometry, rect, stroke);
            }
            else if (stroke > 0)
            {
                _brush.Color = ParseColor(shape.Fill, White);
                if (outline.IsClosed)
                {
                    _context.DrawGeometry(geometry, _brush, stroke);
                }
                else
                {
                    _openShapeStroke ??= _factory.CreateStrokeStyle(new StrokeStyleProperties
                    {
                        StartCap = CapStyle.Round,
                        EndCap = CapStyle.Round,
                        DashCap = CapStyle.Round,
                        LineJoin = LineJoin.Round,
                        MiterLimit = 10,
                        DashStyle = DashStyle.Solid,
                    });
                    _context.DrawGeometry(geometry, _brush, stroke, _openShapeStroke);
                }
            }
        }
        finally
        {
            EndFade(fades);
        }
    }

    private static Vector2 ToVector(TinyClips.Core.Editing.PointD point) => new((float)point.X, (float)point.Y);

    /// <summary>
    /// A redaction. A solid one fills its area. A blurred or pixelated one copies what has been
    /// drawn under it so far out of the target, and draws it back over its area through effects
    /// that read nothing outside the area: its edges are repeated outward before it is blurred or
    /// made into cells.
    /// </summary>
    private void DrawRedaction(in StudioResolvedAnnotation redaction, ID2D1Bitmap1 target, int width, int height,
        ref bool began, bool opaqueFill = false)
    {
        var rect = redaction.Rect;
        var anchor = redaction.Anchor;
        var rotation = redaction.Rotation;
        var corners = new[]
        {
            StudioAnnotationGeometry.Rotate(new(rect.X, rect.Y), anchor, rotation),
            StudioAnnotationGeometry.Rotate(new(rect.X + rect.Width, rect.Y), anchor, rotation),
            StudioAnnotationGeometry.Rotate(new(rect.X + rect.Width, rect.Y + rect.Height), anchor, rotation),
            StudioAnnotationGeometry.Rotate(new(rect.X, rect.Y + rect.Height), anchor, rotation),
        };
        using var mask = _factory.CreatePathGeometry();
        using (var sink = mask.Open())
        {
            sink.BeginFigure(ToVector(corners[0]), FigureBegin.Filled);
            for (var i = 1; i < corners.Length; i++)
            {
                sink.AddLine(ToVector(corners[i]));
            }

            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }

        var minX = corners.Min(p => p.X);
        var minY = corners.Min(p => p.Y);
        rect = new(minX, minY, corners.Max(p => p.X) - minX, corners.Max(p => p.Y) - minY);
        var clip = new RawRectF((float)rect.X, (float)rect.Y, (float)(rect.X + rect.Width), (float)(rect.Y + rect.Height));
        if (redaction.RedactStyle == StudioRedactStyle.Solid || !(redaction.RedactAmount > 0))
        {
            var fill = ParseColor(redaction.Fill, Black);
            _brush.Color = opaqueFill ? OverBlack(fill) : fill;
            var solid = BeginFade((float)redaction.Opacity, rect, null);
            try
            {
                _context.FillGeometry(mask, _brush);
            }
            finally
            {
                EndFade(solid);
            }

            return;
        }

        var left = Math.Max(0, (int)Math.Floor(rect.X));
        var top = Math.Max(0, (int)Math.Floor(rect.Y));
        var right = Math.Min(width, (int)Math.Ceiling(rect.X + rect.Width));
        var bottom = Math.Min(height, (int)Math.Ceiling(rect.Y + rect.Height));
        if (right <= left || bottom <= top)
        {
            return;
        }

        var areaWidth = right - left;
        var areaHeight = bottom - top;

        // Finish and unbind the target before reading it. Copying from the active target can
        // sample the previous frame, including annotations that should be above this redaction.
        began = false;
        _context.EndDraw().CheckError();
        _context.Target = null;
        CopyUnderRedaction(target, left, top, areaWidth, areaHeight);
        _context.Target = target;
        _context.BeginDraw();
        began = true;

        _redactCrop ??= new Crop(_context);
        _redactCrop.SetInput(0, _redactPicture!, true);
        _redactCrop.Rectangle = new Vector4(0, 0, areaWidth, areaHeight);
        _redactBorder ??= new Border(_context) { EdgeModeX = BorderEdgeMode.Clamp, EdgeModeY = BorderEdgeMode.Clamp };
        _redactBorder.SetInput(0, _redactCrop.Output, true);

        ID2D1Image output;
        if (redaction.RedactStyle == StudioRedactStyle.Pixelate)
        {
            var cell = (float)Math.Max(1, redaction.RedactAmount);
            _redactShrink ??= new AffineTransform2D(_context) { InterPolationMode = AffineTransform2DInterpolationMode.HighQualityCubic, BorderMode = BorderMode.Hard };
            _redactShrink.SetInput(0, _redactBorder.Output, true);
            _redactShrink.TransformMatrix = Matrix3x2.CreateScale(1 / cell);
            _redactCells ??= new Crop(_context);
            _redactCells.SetInput(0, _redactShrink.Output, true);
            _redactCells.Rectangle = new Vector4(0, 0, MathF.Ceiling(areaWidth / cell), MathF.Ceiling(areaHeight / cell));
            _redactGrow ??= new AffineTransform2D(_context) { InterPolationMode = AffineTransform2DInterpolationMode.NearestNeighbor, BorderMode = BorderMode.Hard };
            _redactGrow.SetInput(0, _redactCells.Output, true);
            _redactGrow.TransformMatrix = Matrix3x2.CreateScale(cell);
            output = _redactGrow.Output;
        }
        else
        {
            _redactBlur ??= new GaussianBlur(_context) { BorderMode = BorderMode.Hard, Optimization = GaussianBlurOptimization.Balanced };
            _redactBlur.SetInput(0, _redactBorder.Output, true);
            _redactBlur.StandardDeviation = Math.Min(MaxRedactBlur, (float)redaction.RedactAmount);
            output = _redactBlur.Output;
        }

        var fades = BeginFade((float)redaction.Opacity, rect, null);
        try
        {
            _context.PushLayer(new LayerParameters1
            {
                ContentBounds = clip,
                GeometricMask = mask,
                MaskAntialiasMode = AntialiasMode.PerPrimitive,
                MaskTransform = Matrix3x2.Identity,
                Opacity = 1,
                LayerOptions = LayerOptions1.None,
            }, null!);
            try
            {
                _context.DrawImage(output, new Vector2(left, top), new RawRectF(0, 0, areaWidth, areaHeight), InterpolationMode.NearestNeighbor, CompositeMode.SourceOver);
            }
            finally
            {
                _context.PopLayer();
            }
        }
        finally
        {
            EndFade(fades);
            output.Dispose();

            // The effects would otherwise hold on to the picture while they wait for the next redaction.
            _redactCrop.SetInput(0, null!, true);
        }
    }

    /// <summary>Copies a part of the target, with everything drawn into it so far, to the top left of <see cref="_redactPicture"/>.</summary>
    private void CopyUnderRedaction(ID2D1Bitmap1 target, int left, int top, int areaWidth, int areaHeight)
    {
        if (_redactPicture is null || _redactPicture.PixelSize.Width < areaWidth || _redactPicture.PixelSize.Height < areaHeight)
        {
            // Grown in steps, so that a redaction being resized does not make a picture for every size.
            var pictureWidth = Math.Max(areaWidth, ((areaWidth + 255) / 256) * 256);
            var pictureHeight = Math.Max(areaHeight, ((areaHeight + 255) / 256) * 256);
            if (_redactPicture is { } old)
            {
                pictureWidth = Math.Max(pictureWidth, old.PixelSize.Width);
                pictureHeight = Math.Max(pictureHeight, old.PixelSize.Height);
                _redactCrop?.SetInput(0, null!, true);
                old.Dispose();
                _redactPicture = null;
            }

            _redactPicture = _context.CreateBitmap(
                new SizeI(pictureWidth, pictureHeight),
                nint.Zero,
                0,
                new BitmapProperties1(new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.None));
        }

        _redactPicture.CopyFromBitmap(new System.Drawing.Point(0, 0), target, new System.Drawing.Rectangle(left, top, areaWidth, areaHeight)).CheckError();
    }

    private void FillTriangle(Vector2 a, Vector2 b, Vector2 c)
    {
        using var geometry = _factory.CreatePathGeometry();
        using (var sink = geometry.Open())
        {
            sink.BeginFigure(a, FigureBegin.Filled);
            sink.AddLine(b);
            sink.AddLine(c);
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }

        _context.FillGeometry(geometry, _brush);
    }

    /// <summary>
    /// Shaping text is far slower than drawing it, and an annotation's text stays the same for as
    /// long as it shows. Layouts belong to no device, so a lost device leaves them good.
    /// </summary>
    private IDWriteTextLayout GetTextLayout(string text, float font, float maxWidth)
    {
        var key = (text, font, maxWidth);
        if (_textLayouts.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (_textLayouts.Count >= MaxCachedTextLayouts)
        {
            ForgetTextLayouts();
        }

        _annotationWriteFactory ??= DWrite.DWriteCreateFactory<IDWriteFactory>();
        if (!_textFormats.TryGetValue(font, out var format))
        {
            format = _annotationWriteFactory.CreateTextFormat("Segoe UI", FontWeight.SemiBold, FontStyle.Normal, FontStretch.Normal, font);
            format.WordWrapping = WordWrapping.Wrap;
            format.TextAlignment = TextAlignment.Center;
            format.ParagraphAlignment = ParagraphAlignment.Near;
            _textFormats[font] = format;
        }

        var layout = _annotationWriteFactory.CreateTextLayout(text, format, maxWidth, float.MaxValue);
        _textLayouts[key] = layout;
        return layout;
    }

    /// <summary>An emoji's text, unwrapped, with each line centered on the widest.</summary>
    private IDWriteTextLayout GetEmojiLayout(string text, float font)
    {
        var key = (text, font);
        if (_emojiLayouts.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (_emojiLayouts.Count >= MaxCachedTextLayouts)
        {
            ForgetTextLayouts();
        }

        _annotationWriteFactory ??= DWrite.DWriteCreateFactory<IDWriteFactory>();
        var layout = StudioAnnotationTextMeasure.CreateEmojiLayout(_annotationWriteFactory, text, font);
        _emojiLayouts[key] = layout;
        return layout;
    }

    private void ForgetTextLayouts()
    {
        foreach (var layout in _emojiLayouts.Values)
        {
            layout.Dispose();
        }

        _emojiLayouts.Clear();
        foreach (var layout in _textLayouts.Values)
        {
            layout.Dispose();
        }

        _textLayouts.Clear();
        foreach (var format in _textFormats.Values)
        {
            format.Dispose();
        }

        _textFormats.Clear();
    }

    private void DisposeAnnotations()
    {
        ForgetTextLayouts();
        ForgetEmojiPictures();
        ForgetPointerPictures();
        _openShapeStroke?.Dispose();
        DisposeRedaction();
        DisposeLenses();
        _annotationWriteFactory?.Dispose();
    }

    /// <summary>The picture and the effects of redactions belong to the device, and go with it.</summary>
    private void DisposeRedaction()
    {
        _redactGrow?.Dispose();
        _redactGrow = null;
        _redactCells?.Dispose();
        _redactCells = null;
        _redactShrink?.Dispose();
        _redactShrink = null;
        _redactBlur?.Dispose();
        _redactBlur = null;
        _redactBorder?.Dispose();
        _redactBorder = null;
        _redactCrop?.Dispose();
        _redactCrop = null;
        _redactPicture?.Dispose();
        _redactPicture = null;
    }

    private static Vector2 ToVector(StudioPoint point) => new((float)point.X, (float)point.Y);
}
