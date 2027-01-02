using System.Collections.Immutable;
using System.Numerics;
using TinyClips.Core.Capture;
#if WINDOWS
using Windows.Foundation;
#endif

namespace TinyClips.Core.Editing;

/// <summary>
/// The applied crop of an editable screenshot: an integral, top-left rectangle in original image
/// pixels, right and bottom exclusive. <c>null</c> means the full source. Annotations keep their
/// geometry; moving between frames only translates them by whole pixels.
/// </summary>
public static class ScreenshotCropFrame
{
    /// <summary>Clamps a crop to the source and returns <c>null</c> for the full image or an empty rectangle.</summary>
    public static PixelRect? Normalize(PixelRect? crop, int sourceWidth, int sourceHeight)
    {
        if (crop is not { } rect || sourceWidth <= 0 || sourceHeight <= 0) return null;
        var left = Math.Clamp(rect.X, 0, sourceWidth);
        var top = Math.Clamp(rect.Y, 0, sourceHeight);
        var right = Math.Clamp((long)rect.X + rect.Width, left, sourceWidth);
        var bottom = Math.Clamp((long)rect.Y + rect.Height, top, sourceHeight);
        if (right <= left || bottom <= top) return null;
        var normalized = new PixelRect(left, top, (int)right - left, (int)bottom - top);
        return normalized == new PixelRect(0, 0, sourceWidth, sourceHeight) ? null : normalized;
    }

    /// <summary>The source region a crop shows; the full image when there is no crop.</summary>
    public static PixelRect Resolve(PixelRect? crop, int sourceWidth, int sourceHeight) =>
        crop ?? new PixelRect(0, 0, sourceWidth, sourceHeight);

    /// <summary>
    /// The offset that moves coordinates relative to <paramref name="from"/> into coordinates
    /// relative to <paramref name="to"/>. Both are regions of the same source.
    /// </summary>
    public static (int Dx, int Dy) Offset(PixelRect from, PixelRect to) => (from.X - to.X, from.Y - to.Y);

    public static AnnotationSnapshot Translate(AnnotationSnapshot snapshot, int dx, int dy)
    {
        if (dx == 0 && dy == 0) return snapshot;
        var offset = new Vector2(dx, dy);
        return snapshot with
        {
            Bounds = Translate(snapshot.Bounds, dx, dy),
            Points = snapshot.Points.IsDefault ? snapshot.Points : snapshot.Points.Select(p => p + offset).ToImmutableArray(),
        };
    }

    public static void Translate(ScreenshotAnnotation annotation, int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        annotation.Bounds = Translate(annotation.Bounds, dx, dy);
        var offset = new Vector2(dx, dy);
        for (var i = 0; i < annotation.Points.Count; i++) annotation.Points[i] += offset;
    }

    public static Rect Translate(Rect rect, int dx, int dy) => new(rect.X + dx, rect.Y + dy, rect.Width, rect.Height);

    public static (int Dx, int Dy) DuplicateOffset(AnnotationSnapshot snapshot, Rect limits)
    {
        var bounds = VisualBounds(snapshot);
        return (OffsetOnAxis(bounds.Left, bounds.Right, limits.Left, limits.Right),
            OffsetOnAxis(bounds.Top, bounds.Bottom, limits.Top, limits.Bottom));

        static int OffsetOnAxis(double start, double end, double lower, double upper)
        {
            var forward = Math.Max(0, Math.Min(16, Math.Floor(upper - end)));
            var backward = Math.Max(0, Math.Min(16, Math.Floor(start - lower)));
            return (int)(forward >= backward ? forward : -backward);
        }
    }

    /// <summary>
    /// Whether any part of an annotation draws inside a <paramref name="width"/> ×
    /// <paramref name="height"/> frame. Uses visual extents (tails, strokes, rotation); redactions
    /// use their own rectangle because they never overflow the image.
    /// </summary>
    public static bool IsVisible(AnnotationSnapshot snapshot, double width, double height) =>
        IsVisible(VisualBounds(snapshot), new(0, 0, width, height));

    public static bool IsVisible(RectD bounds, RectD frame) =>
        bounds.Right > frame.Left && bounds.Bottom > frame.Top && bounds.Left < frame.Right && bounds.Top < frame.Bottom;

    public static RectD VisualBounds(AnnotationSnapshot snapshot)
    {
        if (AnnotationOverflowMath.VisualBounds(snapshot) is { } visual) return visual;
        var b = ScreenshotAnnotationHitTest.NormalizeBounds(snapshot.Bounds);
        return new RectD(b.X, b.Y, b.Width, b.Height);
    }

    /// <summary>
    /// Whether an export should draw an annotation. Marks clipped to the image are skipped when no
    /// part of them reaches it, so a mark hidden by a crop never samples or paints anything.
    /// </summary>
    public static bool ShouldRender(AnnotationSnapshot snapshot, double width, double height, bool clipsToImage) =>
        !clipsToImage || IsVisible(snapshot, width, height);
}

/// <summary>The same crop in unzoomed canvas DIPs and source-image pixels.</summary>
public readonly record struct ScreenshotCropSelection(RectD CanvasBounds, PixelRect Pixels)
{
    public static ScreenshotCropSelection? FromDrag(
        PointD start, PointD end, RectD image, int pixelWidth, int pixelHeight)
    {
        // Intersect the drag rectangle with the screenshot, not its padded export frame.
        var left = Math.Max(image.Left, Math.Min(start.X, end.X));
        var top = Math.Max(image.Top, Math.Min(start.Y, end.Y));
        var right = Math.Min(image.Right, Math.Max(start.X, end.X));
        var bottom = Math.Min(image.Bottom, Math.Max(start.Y, end.Y));
        if (!(right > left && bottom > top) || pixelWidth <= 0 || pixelHeight <= 0)
            return null;

        // Round edges independently: rounding the origin and width can overshoot the last pixel.
        var x = (int)Math.Round((left - image.Left) / image.Width * pixelWidth);
        var y = (int)Math.Round((top - image.Top) / image.Height * pixelHeight);
        var endX = (int)Math.Round((right - image.Left) / image.Width * pixelWidth);
        var endY = (int)Math.Round((bottom - image.Top) / image.Height * pixelHeight);
        if (endX <= x || endY <= y) return null;

        return new ScreenshotCropSelection(
            new RectD(left, top, right - left, bottom - top),
            new PixelRect(x, y, endX - x, endY - y));
    }
}

public enum CropDragMode
{
    Draw, Move, Left, Top, Right, Bottom, TopLeft, TopRight, BottomLeft, BottomRight,
}

/// <summary>Pointer coordinates are unzoomed canvas DIPs. Only the grip size and hit radius
/// compensate for viewport zoom. A null selection shows the image frame without staging an edit.</summary>
public readonly record struct ScreenshotCropLayout(RectD Image, int PixelWidth, int PixelHeight, double Zoom)
{
    private PixelRect FullImage => new(0, 0, PixelWidth, PixelHeight);

    public RectD Bounds(PixelRect? selection) => selection is { } crop
        ? new RectD(Image.Left + Image.Width * crop.X / PixelWidth, Image.Top + Image.Height * crop.Y / PixelHeight,
            Image.Width * crop.Width / PixelWidth, Image.Height * crop.Height / PixelHeight)
        : Image;

    public CropDragMode HitTest(PointD point, PixelRect? selection)
    {
        var rect = Bounds(selection);
        // Keep the center of a tiny image free for drawing. Once selected, even a single
        // pixel can be expanded by grabbing the nearer of the two overlapping handles.
        var radius = 8 / Zoom;
        var xRadius = selection.HasValue ? radius : Math.Min(radius, rect.Width / 4);
        var yRadius = selection.HasValue ? radius : Math.Min(radius, rect.Height / 4);
        var left = point.X <= rect.Center.X && Math.Abs(point.X - rect.Left) <= xRadius;
        var right = point.X > rect.Center.X && Math.Abs(point.X - rect.Right) <= xRadius;
        var top = point.Y <= rect.Center.Y && Math.Abs(point.Y - rect.Top) <= yRadius;
        var bottom = point.Y > rect.Center.Y && Math.Abs(point.Y - rect.Bottom) <= yRadius;
        if (top && left) return CropDragMode.TopLeft;
        if (top && right) return CropDragMode.TopRight;
        if (bottom && left) return CropDragMode.BottomLeft;
        if (bottom && right) return CropDragMode.BottomRight;

        var insideX = point.X >= rect.Left && point.X <= rect.Right;
        var insideY = point.Y >= rect.Top && point.Y <= rect.Bottom;
        // Before the first trim, keep the margin between grips free for drawing.
        if (insideY && (selection.HasValue || insideX || Math.Abs(point.Y - rect.Center.Y) <= yRadius))
        {
            if (left) return CropDragMode.Left;
            if (right) return CropDragMode.Right;
        }
        if (insideX && (selection.HasValue || insideY || Math.Abs(point.X - rect.Center.X) <= xRadius))
        {
            if (top) return CropDragMode.Top;
            if (bottom) return CropDragMode.Bottom;
        }
        return insideX && insideY && selection.HasValue ? CropDragMode.Move : CropDragMode.Draw;
    }

    public PixelRect? Drag(CropDragMode mode, PixelRect? original, PointD start, PointD end)
    {
        if (mode == CropDragMode.Draw)
        {
            var drawn = ScreenshotCropSelection.FromDrag(start, end, Image, PixelWidth, PixelHeight);
            return drawn is { } crop && crop.CanvasBounds.Width > 4 && crop.CanvasBounds.Height > 4
                && crop.Pixels != FullImage ? crop.Pixels : null;
        }

        // Use the displacement from the press, not the absolute pointer position, so grabbing
        // the outside half of a handle doesn't jump and repeated previews don't accumulate drift.
        var dx = (int)Math.Round((end.X - start.X) * PixelWidth / Image.Width);
        var dy = (int)Math.Round((end.Y - start.Y) * PixelHeight / Image.Height);
        return Adjust(mode, original, dx, dy);
    }

    public PixelRect? Adjust(CropDragMode mode, PixelRect? original, int dx, int dy)
    {
        var rect = original ?? FullImage;
        var left = rect.X;
        var top = rect.Y;
        var right = left + rect.Width;
        var bottom = top + rect.Height;
        if (mode == CropDragMode.Move)
        {
            left = Math.Clamp(left + dx, 0, PixelWidth - rect.Width);
            top = Math.Clamp(top + dy, 0, PixelHeight - rect.Height);
            right = left + rect.Width;
            bottom = top + rect.Height;
        }
        else
        {
            if (mode is CropDragMode.Left or CropDragMode.TopLeft or CropDragMode.BottomLeft)
                left = Math.Clamp(left + dx, 0, right - 1);
            if (mode is CropDragMode.Right or CropDragMode.TopRight or CropDragMode.BottomRight)
                right = Math.Clamp(right + dx, left + 1, PixelWidth);
            if (mode is CropDragMode.Top or CropDragMode.TopLeft or CropDragMode.TopRight)
                top = Math.Clamp(top + dy, 0, bottom - 1);
            if (mode is CropDragMode.Bottom or CropDragMode.BottomLeft or CropDragMode.BottomRight)
                bottom = Math.Clamp(bottom + dy, top + 1, PixelHeight);
        }

        var result = new PixelRect(left, top, right - left, bottom - top);
        return result == FullImage ? null : result;
    }
}
