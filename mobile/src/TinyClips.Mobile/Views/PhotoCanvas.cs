using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;
using System.Numerics;
using static TinyClips.Core.Editing.RotatableAnnotationGeometry;

namespace TinyClips.Mobile;

internal sealed class PhotoCanvas : SKCanvasView
{
    private enum Grip { None, Draw, Move, TopLeft, TopRight, BottomLeft, BottomRight, Rotate, Start, End, Bend, Tip }
    private sealed record Drag(PointD Start, Grip Grip, Layer Layer)
    {
        public List<Vector2> Trail { get; } = [PhotoTools.Vector(Start)];
        public PointD End { get; set; } = Start;
        public int Dx => (int)Math.Round(End.X - Start.X);
        public int Dy => (int)Math.Round(End.Y - Start.Y);
    }

    private readonly PhotoRenderer renderer = new();
    private readonly Dictionary<long, SKPoint> pointers = [];
    private PhotoScene scene;
    private ExportFrameLayout layout;
    private double zoom = 1, density = 1;
    private double AvailableWidth => Math.Max(48, Width - Insets.HorizontalThickness);
    private double AvailableHeight => Math.Max(48, Height - Insets.VerticalThickness);
    private double FitScale => Math.Min(AvailableWidth / layout.FrameSize.Width, AvailableHeight / layout.FrameSize.Height);
    private SKPoint pan, center, origin;
    private double ViewScale => FitScale * zoom;
    private bool panning;
    private Drag? drag;
    private (CropDragMode Mode, PointD Start, PixelRect? Before)? cropDrag;
    private bool invalidated;
    private readonly SKColor accent = new(7, 92, 199);

    private RectD? focus;
    public Thickness Insets
    {
        get;
        set { field = value; UpdateViewport(); }
    }
    public PixelRect? ProposedCrop { get; set; }
    public RectD? Highlight { get; set; }
    public bool ReadOnly { get; set; }
    public bool Snap { get; set; }
    public bool LockAspect { get; set; } = true;
    public bool LockShape { get; set; } = true;
    public bool Adjusting => MovePreview != null;
    public event Action<int, int>? MovePreview;
    public bool Cropping => Tool == EditTool.Crop;
    public EditTool Tool { get; private set; }
    public AnnotationSnapshot? Template { get; set; }
    public Layer? Selected { get; private set; }
    public bool IsFit => Math.Abs(zoom - 1) < .001 && Math.Abs(pan.X) + Math.Abs(pan.Y) < 1;
    public double PixelScale => ViewScale * density;

    public event Action<Layer>? Edited;
    public event Action<Layer?>? Picked;
    public event Action? Zoomed;
    public event Action? CropResized;
    public event Action<Exception>? Failed;

    public PhotoCanvas(PhotoScene scene)
    {
        this.scene = scene;
        layout = scene.Layout();
        EnableTouchEvents = true;
        Touch += OnTouch;
        PaintSurface += Draw;
        HandlerChanging += (_, e) => { if (e.OldHandler != null) renderer.Dispose(); };
        SizeChanged += (_, _) => { invalidated = false; UpdateViewport(); };
        SemanticProperties.SetDescription(this, L("Canvas"));
        AutomationId = "Canvas";
    }

    public void Show(PhotoScene next, EditTool tool, Guid? selected = null)
    {
        var reset = next.Crop != scene.Crop || next.Source != scene.Source || Cropping != (tool == EditTool.Crop);
        var layer = next.Layers.FirstOrDefault(l => l.Id == selected);
        // A queued style preview can arrive just after the first touch. Keep that move in progress.
        if (!reset && Adjusting && drag is { Grip: Grip.Move } move && layer != null && layer.Id == move.Layer.Id)
            drag = move with { Layer = layer };
        else CancelGesture();
        if (tool == EditTool.Crop && !Cropping) ProposedCrop = next.Crop;
        Tool = tool;
        scene = Cropping ? PhotoScene.Open(next.Source) with { Layers = [.. next.Layers.Where(l => l.Mark.Tool == EditTool.Redact)] } : next;
        Selected = Cropping ? null : layer;
        layout = scene.Layout();
        if (reset) Fit();
        Refresh();
    }

    private SKPoint CenteredPan(PointD point) => new(
        (float)((scene.Visible.X - point.X + layout.FrameSize.Width / 2 - layout.ImageBounds.X) * ViewScale),
        (float)((scene.Visible.Y - point.Y + layout.FrameSize.Height / 2 - layout.ImageBounds.Y) * ViewScale));

    public void RevealSelection()
    {
        if (IsFit || Selected == null) return;
        var bounds = ScreenshotCropFrame.VisualBounds(Selected.Mark);
        var target = CenteredPan(bounds.Center);
        if (Math.Abs(pan.X - target.X) >= (AvailableWidth + bounds.Width * ViewScale) / 2) pan.X = target.X;
        if (Math.Abs(pan.Y - target.Y) >= (AvailableHeight + bounds.Height * ViewScale) / 2) pan.Y = target.Y;
        UpdateViewport();
    }

    public void Refresh()
    {
        if (invalidated) return;
        invalidated = true;
        InvalidateSurface();
    }

#if BROWSER
    internal byte[] DraftPreview(PhotoScene committed) => renderer.RenderThumbnail(committed);
#endif
    public void Release() => renderer.Dispose();
    public void Fit() { focus = null; zoom = 1; pan = default; Refresh(); }
    public void ActualSize() { focus = null; zoom = 1 / (FitScale * density); pan = default; Refresh(); }
    public void Focus(RectD area) { focus = area; UpdateViewport(); }

    public Action FitForPreview()
    {
        var before = (zoom, pan, focus);
        Fit();
        return () => { (zoom, pan, focus) = before; UpdateViewport(); };
    }

    private void UpdateViewport()
    {
        // Keep the target in source coordinates when rotation or the keyboard changes the viewport.
        if (focus is { } area && Width > 0 && Height > 0)
        {
            var scale = Math.Min(AvailableWidth * .74 / Math.Max(1, area.Width), AvailableHeight * .66 / Math.Max(1, area.Height));
            zoom = Math.Clamp(scale / FitScale, 1, 8);
            pan = CenteredPan(area.Center);
        }
        Zoomed?.Invoke();
        Refresh();
    }

    private PointD ToImage(SKPoint p) => new((p.X - origin.X) / ViewScale, (p.Y - origin.Y) / ViewScale);
    private SKPoint ToView(PointD p) => new(origin.X + (float)(p.X * ViewScale), origin.Y + (float)(p.Y * ViewScale));
    private SKRect ToView(RectD b) => SKRect.Create(ToView(new PointD(b.Left, b.Top)),
        new SKSize((float)(b.Width * ViewScale), (float)(b.Height * ViewScale)));
    private ScreenshotCropLayout CropLayout => new(scene.Image, scene.Source.Width, scene.Source.Height, ViewScale * .4);

    private void Draw(object? sender, SKPaintSurfaceEventArgs e)
    {
        invalidated = false;
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        if (Width <= 0 || Height <= 0) return;
        density = e.Info.Width / Width;
        canvas.Scale((float)density);
        center = new((float)(Insets.Left + AvailableWidth / 2), (float)(Insets.Top + AvailableHeight / 2));
        var hw = (float)(layout.FrameSize.Width * ViewScale / 2);
        var hh = (float)(layout.FrameSize.Height * ViewScale / 2);
        pan.X = Math.Clamp(pan.X, -hw, hw);
        pan.Y = Math.Clamp(pan.Y, -hh, hh);
        var frame = SKRect.Create(center.X + pan.X - hw, center.Y + pan.Y - hh, 2 * hw, 2 * hh);
        origin = frame.Location + new SKPoint((float)((layout.ImageBounds.X - scene.Visible.X) * ViewScale),
            (float)((layout.ImageBounds.Y - scene.Visible.Y) * ViewScale));
        try
        {
            var active = drag is null ? Selected : Preview(drag);
            var showing = drag is null || active is null ? scene : scene.Put(active);
            using (new SKAutoCanvasRestore(canvas))
            {
                canvas.Translate(frame.Location);
                canvas.Scale((float)ViewScale);
                renderer.Draw(canvas, showing, layout, PixelScale, interactive: drag is not null || panning);
            }
            if (Cropping) DrawCrop(canvas);
            else if (Highlight is { } highlight) Outline(canvas, [.. Corners(highlight, 0)], true);
            else if (Adjusting && active is not null && drag == null) DrawMoveHandle(canvas, active.Mark);
            else if (!ReadOnly && active is not null && !(active.Mark.Tool == EditTool.Pen && drag?.Grip == Grip.Draw))
                DrawSelection(canvas, active.Mark);
        }
        catch (Exception ex) when (IsUserError(ex))
        {
            canvas.Clear(SKColors.Transparent);
            Dispatcher.Dispatch(() => Failed?.Invoke(ex));
        }
    }

    private IEnumerable<(Grip Grip, PointD Point)> Handles(AnnotationSnapshot mark)
    {
        if (mark.Tool is EditTool.Line or EditTool.Arrow)
        {
            var start = PhotoTools.Point(mark.Points[0]);
            var end = PhotoTools.Point(mark.Points[^1]);
            yield return (Grip.Start, start);
            yield return (Grip.End, end);
            if (mark.Tool == EditTool.Arrow) yield return (Grip.Bend, ArrowGeometry.Handle(start, end, mark.Arrow.Bend));
            yield break;
        }
        var bounds = mark.Bounds;
        var corners = Corners(bounds, mark.Rotation);
        if (mark.Tool == EditTool.Callout) yield return (Grip.Tip, Rotate(PhotoTools.Point(mark.Points[0]), bounds.Center, mark.Rotation));
        for (var i = 0; i < 4; i++) yield return (Grip.TopLeft + i, corners[i]);
        if (mark.Tool.SupportsRotation()) yield return (Grip.Rotate, RotationHandle(bounds, mark.Rotation, 32 / ViewScale));
    }

    private void Outline(SKCanvas canvas, PointD[] corners, bool strong = false)
    {
        using var path = new SKPathBuilder();
        path.AddPoly([ToView(corners[0]), ToView(corners[1]), ToView(corners[3]), ToView(corners[2])], true);
        using var rect = path.Detach();
        using var pen = new SKPaint { IsAntialias = true, Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = strong ? 5 : 3 };
        canvas.DrawPath(rect, pen);
        pen.Color = accent;
        pen.StrokeWidth = strong ? 3 : 1.2f;
        canvas.DrawPath(rect, pen);
    }

    private const float MoveRadius = 24;

    private SKPoint MoveHandle(AnnotationSnapshot mark)
    {
        var b = ToView(ScreenshotCropFrame.VisualBounds(mark));
        var right = Math.Max(MoveRadius, (float)Width - MoveRadius);
        var bottom = Math.Max(MoveRadius, (float)Height - MoveRadius);
        var (x, y) = b.Bottom + MoveRadius <= bottom ? (b.MidX, b.Bottom + MoveRadius)
            : b.Top >= 2 * MoveRadius ? (b.MidX, b.Top - MoveRadius)
            : (b.Right + MoveRadius <= right ? b.Right + MoveRadius : b.Left - MoveRadius, b.MidY);
        return new(Math.Clamp(x, MoveRadius, right), Math.Clamp(y, MoveRadius, bottom));
    }

    private void DrawMoveHandle(SKCanvas canvas, AnnotationSnapshot mark)
    {
        using var restore = new SKAutoCanvasRestore(canvas);
        canvas.Translate(MoveHandle(mark));
        using var pen = new SKPaint { IsAntialias = true, Color = SKColors.White, StrokeWidth = 2, StrokeCap = SKStrokeCap.Round };
        canvas.DrawCircle(0, 0, 16, pen);
        pen.Color = accent;
        canvas.DrawCircle(0, 0, 14, pen);
        pen.Color = SKColors.White;
        for (int i = 0; i < 4; i++)
        {
            canvas.DrawLine(0, 0, 9, 0, pen);
            canvas.DrawLine(6, -3, 9, 0, pen);
            canvas.DrawLine(6, 3, 9, 0, pen);
            canvas.RotateDegrees(90);
        }
    }

    private void DrawSelection(SKCanvas canvas, AnnotationSnapshot mark)
    {
        if (mark.Tool is not (EditTool.Arrow or EditTool.Line)) Outline(canvas, Corners(mark.Bounds, mark.Rotation));
        using var pen = new SKPaint { IsAntialias = true, StrokeWidth = 2 };
        foreach (var (grip, point) in Handles(mark))
        {
            var p = ToView(point);
            if (grip == Grip.Rotate)
            {
                pen.Color = accent;
                canvas.DrawLine(ToView(RotationHandle(mark.Bounds, mark.Rotation, 0)), p, pen);
            }
            var special = grip is Grip.Rotate or Grip.Bend or Grip.Tip;
            pen.Color = special ? SKColors.White : accent;
            canvas.DrawCircle(p, 7, pen);
            pen.Color = special ? accent : SKColors.White;
            canvas.DrawCircle(p, 5, pen);
        }
    }

    private void DrawCrop(SKCanvas canvas)
    {
        var b = CropLayout.Bounds(ProposedCrop);
        var rect = ToView(b);
        using var pen = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 150) };
        using (new SKAutoCanvasRestore(canvas))
        {
            canvas.ClipRect(rect, SKClipOperation.Difference);
            canvas.DrawRect(ToView(scene.Image), pen);
        }
        pen.Color = new SKColor(255, 255, 255, 165);
        pen.StrokeWidth = 1;
        for (int i = 1; i < 3; i++)
        {
            var x = rect.Left + i * rect.Width / 3;
            var y = rect.Top + i * rect.Height / 3;
            canvas.DrawLine(x, rect.Top, x, rect.Bottom, pen);
            canvas.DrawLine(rect.Left, y, rect.Right, y, pen);
        }
        Outline(canvas, Corners(b, 0));
        pen.StrokeCap = SKStrokeCap.Round;
        foreach (var corner in Corners(b, 0))
        {
            var p = ToView(corner);
            var x = ToView(b.Center).X > p.X ? 1 : -1;
            var y = ToView(b.Center).Y > p.Y ? 1 : -1;
            foreach (var (color, width) in new[] { (accent, 6), (SKColors.White, 3) })
            {
                pen.Color = color;
                pen.StrokeWidth = width;
                canvas.DrawLine(p.X, p.Y, p.X + x * Math.Min(22, rect.Width / 3), p.Y, pen);
                canvas.DrawLine(p.X, p.Y, p.X, p.Y + y * Math.Min(22, rect.Height / 3), pen);
            }
        }
    }

    public void CancelGesture()
    {
        if (cropDrag is { } crop) ProposedCrop = crop.Before;
        cropDrag = null;
        drag = null;
        pointers.Clear();
        panning = false;
        Refresh();
    }

    private void OnTouch(object? sender, SKTouchEventArgs e)
    {
        e.Handled = true;
        if (e.ActionType is SKTouchAction.Pressed or SKTouchAction.WheelChanged) focus = null;
        var p = new SKPoint((float)(e.Location.X / density), (float)(e.Location.Y / density));
        switch (e.ActionType)
        {
            case SKTouchAction.Pressed:
#if ANDROID
                if (Adjusting && Handler?.PlatformView is Android.Views.View view)
                    view.Parent?.RequestDisallowInterceptTouchEvent(true);
#endif
                pointers[e.Id] = p;
                if (pointers.Count > 1)
                {
                    drag = null;
                    if (cropDrag is { } c) ProposedCrop = c.Before;
                    cropDrag = null;
                    panning = true;
                }
                else Begin(p);
                break;
            case SKTouchAction.Moved when pointers.TryGetValue(e.Id, out var last):
                pointers[e.Id] = p;
                if (panning && pointers.Count >= 2)
                {
                    var other = pointers.First(x => x.Key != e.Id).Value;
                    var ratio = Math.Max(16, SKPoint.Distance(p, other)) / Math.Max(16, SKPoint.Distance(last, other));
                    Zoom(Multiply(last + other, .5), Multiply(p + other, .5), ratio);
                }
                else if (panning) pan += p - last;
                else Update(p);
                break;
            case SKTouchAction.Released when pointers.Remove(e.Id):
                if (!panning) Finish(p);
                else if (pointers.Count == 0) { panning = false; Zoomed?.Invoke(); }
                break;
            case SKTouchAction.Cancelled: CancelGesture(); break;
            case SKTouchAction.WheelChanged:
                Zoom(p, p, e.WheelDelta > 0 ? 1.25 : .8);
                Zoomed?.Invoke();
                break;
            default: return;
        }
        Refresh();
    }

    private static SKPoint Multiply(SKPoint point, double factor) => new((float)(point.X * factor), (float)(point.Y * factor));

    private void Zoom(SKPoint from, SKPoint to, double ratio)
    {
        var next = Math.Clamp(zoom * ratio, .45, Math.Max(16, 8 / (FitScale * density)));
        pan = to - center - Multiply(from - center - pan, next / zoom);
        zoom = next;
    }

    private void Begin(SKPoint p)
    {
        var point = ToImage(p);
        if (ReadOnly)
        {
            if (Adjusting && Selected is { } layer)
            {
                var body = PhotoTools.Mutable(layer.Mark);
                if (SKPoint.Distance(p, MoveHandle(layer.Mark)) <= MoveRadius ||
                    ScreenshotAnnotationHitTest.FindBody(EditTool.Select, [body], body, point) != null)
                {
                    drag = new(point, Grip.Move, layer);
                    return;
                }
            }
            panning = !Adjusting || !IsFit;
            return;
        }
        if (Cropping)
        {
            cropDrag = (CropLayout.HitTest(point, ProposedCrop), point, ProposedCrop);
            return;
        }
        if (Selected is { } selected)
        {
            var handle = Handles(selected.Mark).MinBy(h => Distance(h.Point, point));
            var distance = Distance(handle.Point, point);
            if (distance * ViewScale < 21 && (distance < Distance(point, selected.Mark.Bounds.Center)
                || distance * ViewScale < 8 && selected.Mark.Tool != EditTool.Shape))
            {
                drag = new(point, handle.Grip, selected);
                return;
            }
        }
        var candidates = scene.Layers.Where(l => scene.Expands || ScreenshotCropFrame.IsVisible(
            ScreenshotCropFrame.Translate(l.Mark, -scene.Visible.X, -scene.Visible.Y), scene.Visible.Width, scene.Visible.Height)).ToArray();
        var mutable = candidates.Select(l => PhotoTools.Mutable(l.Mark)).ToArray();
        var index = Array.IndexOf(candidates, Selected);
        var hit = ScreenshotAnnotationHitTest.FindBody(Tool, mutable, index < 0 ? null : mutable[index], point);
        if (hit is not null)
        {
            drag = new(point, Grip.Move, candidates[Array.IndexOf(mutable, hit)]);
            return;
        }
        if (Template is not null && scene.Image.Contains(point)) drag = new(point, Grip.Draw, Layer.Create(Template));
        else if (!IsFit && Selected is null) panning = true;
    }

    private void Update(SKPoint p)
    {
        var point = ToImage(p);
        if (cropDrag is { } crop && Distance(point, crop.Start) * ViewScale >= 1)
            ProposedCrop = CropLayout.Drag(crop.Mode, crop.Before, crop.Start, point);
        if (drag is not { } d) return;
        d.End = point;
        if (d.Grip == Grip.Draw && Tool == EditTool.Pen && Distance(point, PhotoTools.Point(d.Trail[^1])) * ViewScale >= .75)
            d.Trail.Add(PhotoTools.Vector(point));
    }

    private Layer Preview(Drag d)
    {
        var layer = d.Layer;
        var mark = layer.Mark;
        var b = mark.Bounds;
        var end = d.End;
        if (d.Grip == Grip.Draw)
        {
            if (Distance(d.Start, end) * ViewScale < 3) end = d.Start;
            return layer with { Mark = PhotoTools.Place(scene, mark, d.Start, end, d.Trail, Snap, LockShape) };
        }
        if (d.Start == end) return layer;
        var dx = d.Dx;
        var dy = d.Dy;
        PointD First() => PhotoTools.Point(mark.Points[0]);
        PointD Last() => PhotoTools.Point(mark.Points[^1]);
        switch (d.Grip)
        {
            case Grip.Move: mark = ScreenshotCropFrame.Translate(mark, dx, dy); break;
            case Grip.Rotate:
                var angle = mark.Rotation + AngleDegrees(b.Center, end) - AngleDegrees(b.Center, d.Start);
                mark = PhotoTools.Rotate(mark, RotatableAnnotationGeometry.Snap(angle, 15, Snap)); break;
            case Grip.Start:
                var reverse = PhotoTools.Segment(mark, Last(), end, Snap);
                mark = reverse with { Points = [reverse.Points[^1], reverse.Points[0]] }; break;
            case Grip.End: mark = PhotoTools.Segment(mark, First(), end, Snap); break;
            case Grip.Bend: mark = mark with { Arrow = mark.Arrow with { Bend = ArrowGeometry.Bend(First(), Last(), end) } }; break;
            case Grip.Tip: mark = mark with { Points = [PhotoTools.Vector(Rotate(end, b.Center, -mark.Rotation))] }; break;
            default:
                var locked = mark.Tool switch
                {
                    EditTool.Shape => LockShape,
                    EditTool.Image => LockAspect,
                    EditTool.Emoji or EditTool.Magnify or EditTool.Pointer or EditTool.Counter or EditTool.Text => true,
                    _ => Snap,
                };
                var anchor = Corners(b, mark.Rotation)[d.Grip - Grip.TopLeft];
                var rect = ScreenshotImageGeometry.Resize(b, mark.Rotation, d.Grip is Grip.TopLeft or Grip.BottomLeft,
                    d.Grip is Grip.TopLeft or Grip.TopRight, new(anchor.X + dx, anchor.Y + dy),
                    layer.Image?.Width ?? Math.Max(1, b.Width), layer.Image?.Height ?? Math.Max(1, b.Height), locked);
                if (mark.Tool == EditTool.Redact) rect = PhotoTools.Clip(rect, scene.Image);
                try { mark = PhotoTools.Resize(mark, rect); }
                catch (TextFitException) { return layer; } // Stop the grip at the minimum text width.
                break;
        }
        return layer with { Mark = mark };
    }

    private void Finish(SKPoint p)
    {
        Update(p);
        if (cropDrag is not null) { cropDrag = null; CropResized?.Invoke(); return; }
        if (drag is not { } d)
        {
            if (!ReadOnly) Picked?.Invoke(null);
            return;
        }
        drag = null;
        try
        {
            if (ReadOnly)
            {
                if (d.Dx != 0 || d.Dy != 0) MovePreview?.Invoke(d.Dx, d.Dy);
                return;
            }
            var layer = Preview(d);
            if (layer == d.Layer && d.Grip != Grip.Draw) Picked?.Invoke(layer);
            else Edited?.Invoke(layer);
        }
        catch (Exception ex) when (IsUserError(ex)) { Failed?.Invoke(ex); }
    }
}
