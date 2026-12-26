namespace TinyClips.Core.Capture;

/// <summary>A width:height ratio the region picker can lock a drag to while Shift is held.</summary>
public readonly record struct RegionAspectRatio(string Id, int Width, int Height);

/// <summary>One drag in monitor-local pixel edges. The pointer can move independently of a fitted corner.</summary>
public struct RegionDrag((int X, int Y) anchor, int frameWidth, int frameHeight)
{
    private (int X, int Y) _anchor = anchor;
    private (bool FromCenter, RegionAspectRatio? Ratio) _shape;
    public (int X, int Y) Pointer { get; private set; } = anchor;
    public (int X, int Y) Corner { get; private set; } = anchor;
    public (int X, int Y) ActiveEdge { get; private set; } = anchor;
    public PixelRect? Region { get; private set; }

    public PixelRect Update((int X, int Y) pointer, bool moving, bool fromCenter, RegionAspectRatio? ratio)
    {
        var dx = pointer.X - Pointer.X;
        var dy = pointer.Y - Pointer.Y;
        PixelRect region;
        if (moving && Region is { } current)
        {
            (region, _anchor, Corner) = RegionDragGeometry.MoveRegion(
                current, _anchor, Corner, dx, dy, fromCenter, frameWidth, frameHeight);
        }
        else
        {
            // Space-up, the resulting warp and mouse-up are not resizes. Fitting rounded
            // dimensions a second time can grow a non-square ratio by a pixel.
            if (Region is { } shown && pointer == Pointer && _shape == (fromCenter, ratio))
            {
                return shown;
            }

            Corner = (Corner.X + dx, Corner.Y + dy);
            region = RegionDragGeometry.Region(_anchor, Corner, fromCenter, ratio, frameWidth, frameHeight);
            _shape = (fromCenter, ratio);
        }

        Pointer = pointer;
        Region = region;
        ActiveEdge = RegionDragGeometry.NearestCorner(region, Corner);
        return region;
    }

    public void RebasePointer((int X, int Y) pointer) => Pointer = pointer;
}

/// <summary>
/// Pure geometry for a mouse-dragged region in display-local capture-pixel edges: an optional
/// locked aspect ratio, drawing out from the centre, and moving the whole region while dragging.
/// </summary>
public static class RegionDragGeometry
{
    public static readonly RegionAspectRatio Square = new("1:1", 1, 1);

    /// <summary>The ratios number keys 1 to 5 pick, in key order.</summary>
    public static IReadOnlyList<RegionAspectRatio> AspectRatios { get; } =
    [
        Square,
        new("16:9", 16, 9),
        new("9:16", 9, 16),
        new("4:3", 4, 3),
        new("3:2", 3, 2),
    ];

    /// <summary>The saved ratio, or a square when nothing or something unknown is saved.</summary>
    public static RegionAspectRatio AspectRatio(string? id)
    {
        foreach (var ratio in AspectRatios)
        {
            if (string.Equals(ratio.Id, id, StringComparison.Ordinal))
            {
                return ratio;
            }
        }

        return Square;
    }

    /// <summary>
    /// The region from <paramref name="anchor"/> to <paramref name="pointer"/>. With
    /// <paramref name="fromCenter"/> the anchor is the centre and the pointer one corner. A locked
    /// ratio grows to cover the pointer on its longer side and shrinks, keeping the ratio, where
    /// it would leave the frame.
    /// </summary>
    public static PixelRect Region(
        (int X, int Y) anchor, (int X, int Y) pointer,
        bool fromCenter, RegionAspectRatio? ratio, int frameWidth, int frameHeight)
    {
        if (frameWidth <= 0 || frameHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameWidth), "Frame dimensions must be positive.");
        }

        if (ratio is { } locked && (locked.Width <= 0 || locked.Height <= 0))
        {
            throw new ArgumentOutOfRangeException(nameof(ratio), "Aspect ratio sides must be positive.");
        }

        anchor = (Math.Clamp(anchor.X, 0, frameWidth), Math.Clamp(anchor.Y, 0, frameHeight));
        pointer = (Math.Clamp(pointer.X, 0, frameWidth), Math.Clamp(pointer.Y, 0, frameHeight));
        var signX = pointer.X < anchor.X ? -1 : 1;
        var signY = pointer.Y < anchor.Y ? -1 : 1;
        double width = Math.Abs(pointer.X - anchor.X);
        double height = Math.Abs(pointer.Y - anchor.Y);

        // Room from the anchor towards the pointer; from the centre, the room on both sides.
        double roomX = signX > 0 ? frameWidth - anchor.X : anchor.X;
        double roomY = signY > 0 ? frameHeight - anchor.Y : anchor.Y;
        if (fromCenter)
        {
            roomX = Math.Min(anchor.X, frameWidth - anchor.X);
            roomY = Math.Min(anchor.Y, frameHeight - anchor.Y);
        }

        if (ratio is { } aspect)
        {
            var target = (double)aspect.Width / aspect.Height;
            if (height == 0 || width / height >= target)
            {
                height = width / target;
            }
            else
            {
                width = height * target;
            }

            var fit = Math.Min(
                width > roomX ? roomX / width : 1,
                height > roomY ? roomY / height : 1);
            width *= fit;
            height *= fit;
        }
        else
        {
            width = Math.Min(width, roomX);
            height = Math.Min(height, roomY);
        }

        var extentX = (int)Math.Round(width);
        var extentY = (int)Math.Round(height);
        if (fromCenter)
        {
            return new PixelRect(anchor.X - extentX, anchor.Y - extentY, extentX * 2, extentY * 2);
        }

        return new PixelRect(
            signX > 0 ? anchor.X : anchor.X - extentX,
            signY > 0 ? anchor.Y : anchor.Y - extentY,
            extentX,
            extentY);
    }

    /// <summary>
    /// Moves the region as shown by the pointer's move while Space is held. The move stops where
    /// the region meets the frame, so the region keeps its size; the dragged corner then stays
    /// behind the pointer instead of following it. The anchor and corner are rebased onto the
    /// moved region, so a region the frame had shrunk keeps that size when resizing carries on.
    /// </summary>
    public static (PixelRect Region, (int X, int Y) Anchor, (int X, int Y) Corner) MoveRegion(
        PixelRect region, (int X, int Y) anchor, (int X, int Y) corner, int deltaX, int deltaY,
        bool fromCenter, int frameWidth, int frameHeight)
    {
        var moveX = Math.Clamp(deltaX, -region.X, Math.Max(-region.X, frameWidth - region.X - region.Width));
        var moveY = Math.Clamp(deltaY, -region.Y, Math.Max(-region.Y, frameHeight - region.Y - region.Height));
        var moved = region with { X = region.X + moveX, Y = region.Y + moveY };
        var (anchorX, cornerX) = Rebase(moved.X, moved.Width, corner.X < anchor.X, fromCenter);
        var (anchorY, cornerY) = Rebase(moved.Y, moved.Height, corner.Y < anchor.Y, fromCenter);
        return (moved, (anchorX, anchorY), (cornerX, cornerY));
    }

    private static (int Anchor, int Corner) Rebase(int start, int length, bool cornerBefore, bool fromCenter)
    {
        var end = start + length;
        var corner = cornerBefore ? start : end;
        var anchor = fromCenter ? start + (length / 2) : cornerBefore ? end : start;
        return (anchor, corner);
    }

    /// <summary>
    /// The region corner nearest the dragged corner on each axis. A locked ratio or the frame can
    /// stop the region short of the pointer; the magnifier then shows this corner instead.
    /// </summary>
    public static (int X, int Y) NearestCorner(PixelRect region, (int X, int Y) corner)
    {
        var right = region.X + region.Width;
        var bottom = region.Y + region.Height;
        return (
            Math.Abs(corner.X - right) <= Math.Abs(corner.X - region.X) ? right : region.X,
            Math.Abs(corner.Y - bottom) <= Math.Abs(corner.Y - region.Y) ? bottom : region.Y);
    }

    /// <summary>
    /// The capture pixel inside the region at its corner nearest <paramref name="edge"/>, for the
    /// magnifier while dragging. It changes only when the edge does, not with every sub-pixel move
    /// of the pointer.
    /// </summary>
    public static (int X, int Y) CornerPixel(PixelRect region, (int X, int Y) edge) =>
        (InsidePixel(edge.X, region.X, region.Width), InsidePixel(edge.Y, region.Y, region.Height));

    private static int InsidePixel(int edge, int start, int length) =>
        length <= 0 ? start : Math.Clamp(edge > start ? edge - 1 : edge, start, start + length - 1);

    /// <summary>
    /// The region corner diagonally opposite the pointer, and the capture pixel just inside the
    /// region there, for the second magnifier while the region is moved.
    /// </summary>
    public static ((int X, int Y) Edge, (int X, int Y) Pixel) OppositeCorner(PixelRect region, (int X, int Y) pointer)
    {
        var right = region.X + region.Width;
        var bottom = region.Y + region.Height;
        var useLeft = Math.Abs(pointer.X - region.X) >= Math.Abs(pointer.X - right);
        var useTop = Math.Abs(pointer.Y - region.Y) >= Math.Abs(pointer.Y - bottom);
        var edge = (useLeft ? region.X : right, useTop ? region.Y : bottom);
        var pixel = (
            useLeft || region.Width == 0 ? region.X : right - 1,
            useTop || region.Height == 0 ? region.Y : bottom - 1);
        return (edge, pixel);
    }
}
