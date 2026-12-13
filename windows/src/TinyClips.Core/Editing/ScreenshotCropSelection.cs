using TinyClips.Core.Capture;

namespace TinyClips.Core.Editing;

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
