using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class CalloutCreationPlacementTests
{
    [Theory]
    [InlineData(0, CalloutEdge.Right)]
    [InlineData(500, CalloutEdge.Left)]
    public void FullHeightBodyUsesAvailableSideWithoutClippingOutline(double x, CalloutEdge edge)
    {
        Assert.True(CalloutCreationPlacement.TryCreate(500, 70, new PointD(x, 0), 8, 8, 6, 24,
            _ => 62, out var placement));

        Assert.Equal(4, placement.Body.Top);
        Assert.Equal(66, placement.Body.Bottom);
        Assert.True(placement.HasVisiblePointer);
        Assert.Equal(edge, CalloutGeometry.Attachment(placement.Body, placement.Tip, 6, 24)!.Value.Edge);
        AssertFits(placement, 500, 70, 8, 6, 24);
    }

    [Fact]
    public void FullImageBodyReflowsNarrowerWhenThatMakesRoomForPointer()
    {
        var measured = new List<double>();
        double? Measure(double width)
        {
            measured.Add(width);
            return width >= 220 ? 56 : 100;
        }

        Assert.True(CalloutCreationPlacement.TryCreate(240, 60, new PointD(0, 0), 4, 8, 6, 24,
            Measure, out var placement));

        Assert.Equal(236, measured[0]);
        Assert.Contains(measured, width => width < 220);
        Assert.True(placement.Body.Width is >= 220 and < 236);
        Assert.True(placement.HasVisiblePointer);
        AssertFits(placement, 240, 60, 4, 6, 24);
    }

    [Fact]
    public void TextThatOverflowsDefaultWidthCanFitInAWiderBody()
    {
        Assert.True(CalloutCreationPlacement.TryCreate(500, 60, new PointD(500, 60), 4, 8, 6, 24,
            width => width < 300 ? 100 : 56, out var placement));

        Assert.InRange(placement.Body.Width, 300, 301);
        Assert.True(placement.HasVisiblePointer);
        AssertFits(placement, 500, 60, 4, 6, 24);
    }

    [Fact]
    public void FullImageBodyRemainsValidWhenNoNarrowerReflowFits()
    {
        Assert.True(CalloutCreationPlacement.TryCreate(240, 60, new PointD(1000, -1000), 4, 8, 6, 24,
            width => width == 236 ? 56 : 100, out var placement));

        Assert.False(placement.HasVisiblePointer);
        Assert.Equal(236, placement.Body.Width);
        Assert.Null(CalloutGeometry.Attachment(placement.Body, placement.Tip, 6, 24));
        AssertFits(placement, 240, 60, 4, 6, 24);
    }

    [Fact]
    public void RoundedFullImageBodyCanReflowToExposeAnAttachableSide()
    {
        Assert.True(CalloutCreationPlacement.TryCreate(100, 100, new PointD(0, 0), 0, 0, 50, 24,
            _ => 100, out var placement));

        Assert.True(placement.HasVisiblePointer);
        Assert.NotNull(CalloutGeometry.Attachment(placement.Body, placement.Tip, 50, 24));
        AssertFits(placement, 100, 100, 0, 50, 24);
    }

    [Fact]
    public void WiderReflowCanExposeAPointerWhenRoundedSidesCannotAttach()
    {
        Assert.True(CalloutCreationPlacement.TryCreate(500, 60, new PointD(0, 0), 0, 0, 30, 24,
            width => width < 240 ? 100 : width < 280 ? 60 : 40, out var placement));

        Assert.True(placement.HasVisiblePointer);
        Assert.True(placement.Body.Width >= 280);
        AssertFits(placement, 500, 60, 0, 30, 24);
    }

    [Fact]
    public void ShortAvailableGapStillProducesAVisiblePointer()
    {
        Assert.True(CalloutCreationPlacement.TryCreate(241, 70, new PointD(0, 0), 0.5, 8, 6, 24,
            _ => 69.5, out var placement));

        Assert.True(placement.HasVisiblePointer);
        AssertFits(placement, 241, 70, 0.5, 6, 24);
    }

    [Fact]
    public void FractionalOutlineWithFullSizeBodyDoesNotInvertClampBounds()
    {
        Assert.True(CalloutCreationPlacement.TryCreate(240, 60, new PointD(240, 60), 0.2, 8, 6, 24,
            _ => 59.8, out var placement));

        Assert.True(placement.HasVisiblePointer);
        AssertFits(placement, 240, 60, 0.2, 6, 24);
    }

    [Fact]
    public void DisabledPointerDoesNotShrinkBody()
    {
        var calls = 0;
        Assert.True(CalloutCreationPlacement.TryCreate(240, 60, new PointD(10, 10), 4, 8, 6, 0,
            _ => { calls++; return 56; }, out var placement));

        Assert.Equal(1, calls);
        Assert.False(placement.HasVisiblePointer);
        Assert.Equal(236, placement.Body.Width);
        AssertFits(placement, 240, 60, 4, 6, 0);
    }

    [Fact]
    public void MeasurementIsIndependentOfAnyTemporaryPointerAndOverflowFails()
    {
        var widths = new List<double>();
        double? Measure(double width)
        {
            widths.Add(width);
            return 101;
        }

        Assert.False(CalloutCreationPlacement.TryCreate(300, 100, new PointD(300, 100), 0, 0, 6, 24,
            Measure, out _));
        Assert.Equal([240, 300], widths);
    }

    private static void AssertFits(CalloutCreationPlacement placement, double width, double height,
        double outline, double radius, double pointerWidth)
    {
        var visual = CalloutGeometry.VisualBounds(placement.Body, placement.Tip, radius, pointerWidth, 0, outline);
        const double tolerance = 0.0000001;
        Assert.InRange(visual.Left, -tolerance, width + tolerance);
        Assert.InRange(visual.Top, -tolerance, height + tolerance);
        Assert.InRange(visual.Right, -tolerance, width + tolerance);
        Assert.InRange(visual.Bottom, -tolerance, height + tolerance);
    }
}
