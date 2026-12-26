using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class RegionDragGeometryTests
{
    private static readonly RegionAspectRatio Wide = RegionDragGeometry.AspectRatio("16:9");

    [Fact]
    public void FreeDragSpansAnchorToPointerInAnyDirection()
    {
        Assert.Equal(new PixelRect(10, 20, 30, 40), RegionDragGeometry.Region((10, 20), (40, 60), false, null, 100, 100));
        Assert.Equal(new PixelRect(10, 20, 30, 40), RegionDragGeometry.Region((40, 60), (10, 20), false, null, 100, 100));
    }

    [Fact]
    public void FromCenterMirrorsThePointerAroundTheAnchor()
    {
        Assert.Equal(new PixelRect(40, 45, 20, 10), RegionDragGeometry.Region((50, 50), (60, 55), true, null, 100, 100));
        Assert.Equal(new PixelRect(40, 45, 20, 10), RegionDragGeometry.Region((50, 50), (40, 45), true, null, 100, 100));
    }

    [Fact]
    public void FromCenterStopsWhereEitherSideWouldLeaveTheFrame()
    {
        // 10 px of room to the left limits the width on both sides.
        Assert.Equal(new PixelRect(0, 30, 20, 40), RegionDragGeometry.Region((10, 50), (40, 70), true, null, 100, 100));
    }

    [Fact]
    public void LockedRatioCoversThePointerOnItsLongerSide()
    {
        Assert.Equal(new PixelRect(0, 0, 30, 30), RegionDragGeometry.Region((0, 0), (30, 10), false, RegionDragGeometry.Square, 100, 100));
        Assert.Equal(new PixelRect(0, 0, 160, 90), RegionDragGeometry.Region((0, 0), (160, 20), false, Wide, 400, 400));
        Assert.Equal(new PixelRect(0, 0, 160, 90), RegionDragGeometry.Region((0, 0), (10, 90), false, Wide, 400, 400));
    }

    [Fact]
    public void LockedRatioKeepsItsSignTowardsThePointer()
    {
        Assert.Equal(new PixelRect(70, 70, 30, 30), RegionDragGeometry.Region((100, 100), (90, 70), false, RegionDragGeometry.Square, 200, 200));
    }

    [Fact]
    public void LockedRatioShrinksInsteadOfLeavingTheFrame()
    {
        // A square from (80, 10) towards (100, 60) has only 20 px to the right.
        Assert.Equal(new PixelRect(80, 10, 20, 20), RegionDragGeometry.Region((80, 10), (100, 60), false, RegionDragGeometry.Square, 100, 100));
        // From the centre, the nearest frame side limits both halves.
        Assert.Equal(new PixelRect(0, 40, 20, 20), RegionDragGeometry.Region((10, 50), (40, 90), true, RegionDragGeometry.Square, 100, 100));
    }

    [Fact]
    public void MoveRegionMovesAnchorAndCornerTogether()
    {
        var moved = RegionDragGeometry.MoveRegion(new PixelRect(10, 20, 30, 40), (10, 20), (40, 60), 5, -2, false, 100, 100);
        Assert.Equal(new PixelRect(15, 18, 30, 40), moved.Region);
        Assert.Equal((15, 18), moved.Anchor);
        Assert.Equal((45, 58), moved.Corner);
    }

    [Fact]
    public void MoveRegionKeepsItsSizeAtTheFrameOnEitherSide()
    {
        // Towards the anchor's side: the anchor reaches the frame first, and the corner must stop too.
        var towardsAnchor = RegionDragGeometry.MoveRegion(new PixelRect(10, 20, 30, 40), (10, 20), (40, 60), -50, -50, false, 100, 100);
        Assert.Equal((0, 0), towardsAnchor.Anchor);
        Assert.Equal((30, 40), towardsAnchor.Corner);
        Assert.Equal(new PixelRect(0, 0, 30, 40), RegionDragGeometry.Region(towardsAnchor.Anchor, towardsAnchor.Corner, false, null, 100, 100));
        // Towards the corner's side.
        var towardsCorner = RegionDragGeometry.MoveRegion(new PixelRect(10, 20, 30, 40), (10, 20), (40, 60), 80, 80, false, 100, 100);
        Assert.Equal(new PixelRect(70, 60, 30, 40), RegionDragGeometry.Region(towardsCorner.Anchor, towardsCorner.Corner, false, null, 100, 100));
    }

    [Fact]
    public void MoveRegionUsesTheShapedRegionForTheFrame()
    {
        // From the centre the region reaches past the corner on the far side of the anchor.
        var shaped = RegionDragGeometry.Region((30, 50), (50, 60), true, null, 100, 100);
        Assert.Equal(new PixelRect(10, 40, 40, 20), shaped);
        var moved = RegionDragGeometry.MoveRegion(shaped, (30, 50), (50, 60), -30, 0, true, 100, 100);
        Assert.Equal(new PixelRect(0, 40, 40, 20), RegionDragGeometry.Region(moved.Anchor, moved.Corner, true, null, 100, 100));
    }

    [Fact]
    public void MoveRegionKeepsTheSizeTheFrameClippedFromTheCenter()
    {
        // Alt from (10, 50) towards (40, 70) is clipped to 20 x 40 by the left frame side.
        var shaped = RegionDragGeometry.Region((10, 50), (40, 70), true, null, 100, 100);
        Assert.Equal(new PixelRect(0, 30, 20, 40), shaped);
        var moved = RegionDragGeometry.MoveRegion(shaped, (10, 50), (40, 70), 1, 0, true, 100, 100);
        Assert.Equal(new PixelRect(1, 30, 20, 40), moved.Region);
        Assert.Equal((11, 50), moved.Anchor);
        Assert.Equal((21, 70), moved.Corner);
        // Resizing after Space is released carries on from the moved region.
        Assert.Equal(moved.Region, RegionDragGeometry.Region(moved.Anchor, moved.Corner, true, null, 100, 100));
    }

    [Fact]
    public void MoveRegionKeepsTheSizeTheFrameClippedWithALockedRatio()
    {
        // A square from (80, 10) towards (98, 60) is clipped to 20 x 20 by the right frame side.
        var shaped = RegionDragGeometry.Region((80, 10), (98, 60), false, RegionDragGeometry.Square, 100, 100);
        Assert.Equal(new PixelRect(80, 10, 20, 20), shaped);
        var moved = RegionDragGeometry.MoveRegion(shaped, (80, 10), (98, 60), -1, 0, false, 100, 100);
        Assert.Equal(new PixelRect(79, 10, 20, 20), moved.Region);
        Assert.Equal((79, 10), moved.Anchor);
        Assert.Equal((99, 30), moved.Corner);
        Assert.Equal(moved.Region, RegionDragGeometry.Region(moved.Anchor, moved.Corner, false, RegionDragGeometry.Square, 100, 100));
    }

    [Theory]
    [InlineData("16:9", 99, 56, false)]
    [InlineData("16:9", 99, 56, true)]
    [InlineData("4:3", 98, 74, false)]
    [InlineData("3:2", 103, 69, false)]
    public void MovingRoundedRatiosKeepsTheShownSizeThroughSpaceUpAndWarp(
        string id, int width, int height, bool centered)
    {
        var ratio = RegionDragGeometry.AspectRatio(id);
        // In the centered case the left edge of the frame limits the drag.
        var drag = new RegionDrag((centered ? width : 100, 100), 400, 400);
        var pointer = (X: centered ? 300 : 100 + width, Y: 120);
        var before = drag.Update(pointer, false, centered, ratio);
        Assert.Equal(centered ? new PixelRect(0, 100 - height, width * 2, height * 2)
            : new PixelRect(100, 100, width, height), before);
        var moved = drag.Update((pointer.X + 5, pointer.Y + 3), true, centered, ratio);
        Assert.Equal(before with { X = before.X + 5, Y = before.Y + 3 }, moved);
        Assert.Equal(moved, drag.Update(drag.Pointer, false, centered, ratio));
        drag.RebasePointer(drag.Corner);
        Assert.Equal(moved, drag.Update(drag.Pointer, false, centered, ratio));
        Assert.Equal(moved, drag.Region);
        Assert.NotEqual(moved, drag.Update((drag.Pointer.X + 2, drag.Pointer.Y), false, centered, ratio));
    }

    [Fact]
    public void ActiveEdgeTracksTheFittedCornerAndChangesWithTheShapeWithoutMoving()
    {
        var drag = new RegionDrag((80, 10), 100, 100);
        var square = drag.Update((98, 60), false, false, RegionDragGeometry.Square);
        Assert.Equal((100, 30), drag.ActiveEdge);
        Assert.Equal((99, 29), RegionDragGeometry.CornerPixel(square, drag.ActiveEdge));
        drag.Update((98, 60), false, false, null);
        Assert.Equal((98, 60), drag.ActiveEdge);
    }

    [Fact]
    public void MoveRegionRebasesOntoTheDraggedSide()
    {
        // Dragged up and left of the anchor: the corner stays on the top-left.
        var moved = RegionDragGeometry.MoveRegion(new PixelRect(10, 20, 30, 40), (40, 60), (10, 20), 2, 3, false, 100, 100);
        Assert.Equal((42, 63), moved.Anchor);
        Assert.Equal((12, 23), moved.Corner);
    }

    [Fact]
    public void NearestCornerIsTheRegionEdgeNearestTheDraggedCornerOnEachAxis()
    {
        // A square from (80, 10) towards (98, 60) ends at y = 30, short of the pointer.
        Assert.Equal((100, 30), RegionDragGeometry.NearestCorner(new PixelRect(80, 10, 20, 20), (98, 60)));
        Assert.Equal((10, 20), RegionDragGeometry.NearestCorner(new PixelRect(10, 20, 30, 40), (5, 25)));
        Assert.Equal((40, 20), RegionDragGeometry.NearestCorner(new PixelRect(10, 20, 30, 40), (40, 20)));
    }

    [Fact]
    public void OppositeCornerIsDiagonalFromThePointerWithThePixelInside()
    {
        var region = new PixelRect(10, 20, 30, 40);
        Assert.Equal(((10, 20), (10, 20)), RegionDragGeometry.OppositeCorner(region, (40, 60)));
        Assert.Equal(((40, 60), (39, 59)), RegionDragGeometry.OppositeCorner(region, (10, 20)));
        Assert.Equal(((40, 20), (39, 20)), RegionDragGeometry.OppositeCorner(region, (10, 60)));
    }

    [Theory]
    [InlineData("16:9", 16, 9)]
    [InlineData("9:16", 9, 16)]
    [InlineData(null, 1, 1)]
    [InlineData("21:9", 1, 1)]
    public void SavedRatioFallsBackToSquare(string? id, int width, int height)
    {
        var ratio = RegionDragGeometry.AspectRatio(id);
        Assert.Equal((width, height), (ratio.Width, ratio.Height));
    }

    [Fact]
    public void CornerPixelIsInsideTheRegionAtTheEdge()
    {
        var region = new PixelRect(10, 20, 30, 40);
        Assert.Equal((39, 59), RegionDragGeometry.CornerPixel(region, (40, 60)));
        Assert.Equal((10, 20), RegionDragGeometry.CornerPixel(region, (10, 20)));
        Assert.Equal((39, 20), RegionDragGeometry.CornerPixel(region, (40, 20)));
        // A pointer beyond the region (a locked ratio or the frame stopped it) stays inside.
        Assert.Equal((39, 20), RegionDragGeometry.CornerPixel(region, (90, 5)));
        Assert.Equal((10, 20), RegionDragGeometry.CornerPixel(new PixelRect(10, 20, 0, 0), (10, 20)));
    }
}
