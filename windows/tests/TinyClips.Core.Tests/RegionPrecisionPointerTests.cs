using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class RegionPrecisionPointerTests
{
    [Fact]
    public void FirstMoveStartsAtTheCursorWithoutWarping()
    {
        var pointer = new RegionPrecisionPointer();

        Assert.Null(pointer.Next(100, 200));
        Assert.True(pointer.IsActive);
    }

    [Fact]
    public void MovesAreScaledAndTheWarpEventIsNotScaledAgain()
    {
        var pointer = new RegionPrecisionPointer(0.25);
        pointer.Next(100, 100);

        Assert.Equal((102, 99), pointer.Next(108, 96));
        // The warp produces a move event at the warped position: nothing more to do.
        Assert.Null(pointer.Next(102, 99));
    }

    [Fact]
    public void SmallMovesAccumulateUntilTheyReachAWholePixel()
    {
        var pointer = new RegionPrecisionPointer(0.25);
        pointer.Next(10, 10);

        // One-pixel moves are pulled back to the start until they add up to a whole pixel.
        Assert.Equal((10, 10), pointer.Next(11, 10));
        Assert.Equal((10, 10), pointer.Next(11, 10));
        Assert.Null(pointer.Next(11, 10));
        Assert.Equal((11, 10), pointer.Next(12, 10));
    }

    [Fact]
    public void TremorNearAPixelBoundaryDoesNotFlipBack()
    {
        var pointer = new RegionPrecisionPointer(0.25);
        pointer.Next(10, 10);
        pointer.Next(11, 10);
        pointer.Next(11, 10);
        Assert.Null(pointer.Next(11, 10)); // 10.75: now on pixel 11

        // A one-pixel shake back (10.5) stays on 11; a second one (10.25) returns to 10.
        Assert.Equal((11, 10), pointer.Next(10, 10));
        Assert.Null(pointer.Next(10, 10));
    }

    [Fact]
    public void ResetAndRebaseStartFromTheCursorAgain()
    {
        var pointer = new RegionPrecisionPointer(0.5);
        pointer.Next(0, 0);
        pointer.Next(10, 0);

        pointer.Rebase(50, 50);
        Assert.Equal((52, 50), pointer.Next(54, 50));

        pointer.Reset();
        Assert.False(pointer.IsActive);
        Assert.Null(pointer.Next(300, 300));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.5)]
    [InlineData(double.NaN)]
    public void RejectsFactorsOutsideZeroToOne(double factor) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegionPrecisionPointer(factor));
}
