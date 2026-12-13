using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class RegionSelectionGeometryTests
{
    [Fact]
    public void KeyboardMovement_UsesExactOneAndTenPixelStepsAndClampsAtOuterEdges()
    {
        var selection = new RegionSelectionInteraction(100, 50, 5, 5);
        selection.MoveByKeyboard(1, 0, shift: false);
        selection.MoveByKeyboard(0, 1, shift: true);

        Assert.Equal((6, 15), selection.Aim);
        selection.MoveByKeyboard(1, 1, shift: true);
        Assert.Equal((16, 25), selection.Aim);

        selection.BeginMouseSelection(99, 49);
        selection.MoveByKeyboard(1, 1, shift: false);
        Assert.Equal((100, 50), selection.Aim);
        selection.MoveByKeyboard(1, 1, shift: false);
        Assert.Equal((100, 50), selection.Aim);
    }

    [Fact]
    public void KeyboardSelection_AnchorsReviewsAndConfirmsOneByOnePixels()
    {
        var selection = new RegionSelectionInteraction(100, 50, 20, 20);
        selection.HandleSpace();
        selection.MoveByKeyboard(1, 1, shift: false);

        Assert.Equal(new PixelRect(20, 20, 1, 1), selection.Region);
        Assert.True(selection.HandleSpace());
        Assert.Equal(RegionSelectionState.Ready, selection.State);
        Assert.Equal(new PixelRect(20, 20, 1, 1), selection.Region);
        Assert.True(selection.Confirm());
        Assert.False(selection.Confirm());
        Assert.Equal(RegionSelectionState.Complete, selection.State);
    }

    [Theory]
    [InlineData(false, RegionSelectionState.Complete)]
    [InlineData(true, RegionSelectionState.Ready)]
    public void KeyboardSelection_SpaceFinishesAccordingToConfirmationPreference(
        bool requireConfirmation,
        RegionSelectionState expectedState)
    {
        var selection = new RegionSelectionInteraction(100, 50, 20, 20);
        Assert.True(selection.HandleSpace());
        selection.MoveByKeyboard(1, 1, shift: false);

        Assert.True(selection.HandleSpace(requireConfirmation: requireConfirmation));
        Assert.Equal(expectedState, selection.State);
        Assert.Equal(new PixelRect(20, 20, 1, 1), selection.Region);
    }

    [Theory]
    [InlineData(false, RegionSelectionState.Complete)]
    [InlineData(true, RegionSelectionState.Ready)]
    public void KeyboardSelection_ClickFinishesAtKeyboardAdjustedAim(
        bool requireConfirmation,
        RegionSelectionState expectedState)
    {
        var selection = new RegionSelectionInteraction(100, 50, 20, 20);
        selection.HandleSpace();
        selection.MoveByKeyboard(1, 0, shift: true);
        selection.MoveByKeyboard(0, 1, shift: false);

        Assert.True(selection.FinishKeyboardSelection(requireConfirmation));
        Assert.Equal(expectedState, selection.State);
        Assert.Equal(new PixelRect(20, 20, 10, 1), selection.Region);
    }

    [Fact]
    public void KeyboardSelection_ZeroAreaStaysAnchoredAndRepeatedSpaceCannotAdvance()
    {
        var selection = new RegionSelectionInteraction(20, 20, 10, 10);
        Assert.True(selection.HandleSpace());
        Assert.False(selection.HandleSpace(isRepeat: true));
        Assert.False(selection.HandleSpace());
        Assert.Equal(RegionSelectionState.Anchored, selection.State);
        Assert.Equal(new PixelRect(10, 10, 0, 0), selection.Region);
        Assert.False(selection.Confirm());

        selection.MoveByKeyboard(0, 1, shift: false);
        Assert.False(selection.HandleSpace());
        selection.MoveByKeyboard(1, 0, shift: false);
        Assert.True(selection.HandleSpace());
        Assert.Equal(RegionSelectionState.Ready, selection.State);
        Assert.Equal(new PixelRect(10, 10, 1, 1), selection.Region);
    }

    [Theory]
    [InlineData(0, 0, 100, 50, 0, 0, 100, 50)]
    [InlineData(100, 50, 0, 0, 0, 0, 100, 50)]
    [InlineData(99, 49, 100, 50, 99, 49, 1, 1)]
    public void KeyboardSelection_NormalizesBothCornerOrdersAndIncludesOuterEdges(
        int startX, int startY, int endX, int endY,
        int expectedX, int expectedY, int expectedWidth, int expectedHeight)
    {
        var selection = new RegionSelectionInteraction(100, 50, startX, startY);
        selection.HandleSpace();
        while (selection.Aim != (endX, endY))
        {
            selection.MoveByKeyboard(
                Math.Sign(endX - selection.Aim.X),
                Math.Sign(endY - selection.Aim.Y),
                shift: false);
        }
        selection.HandleSpace();

        Assert.Equal(
            new PixelRect(expectedX, expectedY, expectedWidth, expectedHeight),
            selection.Region);
    }

    [Fact]
    public void KeyboardSelection_MovesFromPenultimateEdgeToOuterEdgeWithoutRoundTripDrift()
    {
        var selection = new RegionSelectionInteraction(8, 6, 6, 4);
        selection.HandleSpace();
        selection.MoveByKeyboard(1, 1, shift: false);
        Assert.Equal((7, 5), selection.Aim);
        selection.MoveByKeyboard(1, 1, shift: false);
        Assert.Equal((8, 6), selection.Aim);
        selection.HandleSpace();

        Assert.Equal(new PixelRect(6, 4, 2, 2), selection.Region);
    }

    [Theory]
    [InlineData(61, 31, 100, 50, 61, 31)]
    [InlineData(100, 31, 100, 50, 99, 31)]
    [InlineData(61, 50, 100, 50, 61, 49)]
    [InlineData(100, 50, 100, 50, 99, 49)]
    [InlineData(1, 1, 1, 1, 0, 0)]
    public void MagnifierPixel_UsesStoredEdgeAndClampsEachOuterAxis(
        int x, int y, int width, int height, int expectedX, int expectedY)
    {
        Assert.Equal((expectedX, expectedY), RegionSelectionGeometry.PixelAtEdge(x, y, width, height));
    }

    [Fact]
    public void MagnifierPixel_DoesNotRoundTripKeyboardEdgeThrough175PercentDips()
    {
        const double scale = 1.75;
        var selection = new RegionSelectionInteraction(100, 50, 60, 30);
        selection.MoveByKeyboard(1, 1, shift: false);
        var edge = selection.Aim;
        Assert.Equal((61, 31), edge);
        Assert.Equal((61, 31), RegionSelectionGeometry.PixelAtEdge(edge.X, edge.Y, 100, 50));
        Assert.Equal((60, 31), RegionSelectionGeometry.PixelAt(edge.X / scale, edge.Y / scale, scale, 100, 50));
    }

    [Theory]
    [InlineData(RegionSelectionState.Aiming)]
    [InlineData(RegionSelectionState.Anchored)]
    [InlineData(RegionSelectionState.Ready)]
    public void EscapeCancelsEveryNonterminalState(RegionSelectionState state)
    {
        var selection = new RegionSelectionInteraction(20, 20, 10, 10);
        if (state is RegionSelectionState.Anchored or RegionSelectionState.Ready)
        {
            selection.HandleSpace();
        }
        if (state == RegionSelectionState.Ready)
        {
            selection.MoveByKeyboard(1, 1, shift: false);
            selection.HandleSpace();
        }

        Assert.True(selection.Cancel());
        Assert.Equal(RegionSelectionState.Cancelled, selection.State);
        Assert.False(selection.Cancel());
    }

    [Fact]
    public void MouseMovementUpdatesAimUntilReadyAndDeliberatePressReplacesReview()
    {
        var selection = new RegionSelectionInteraction(40, 30, 2, 3);
        selection.HandleSpace();
        selection.MoveByMouse(8, 9);
        Assert.Equal(new PixelRect(2, 3, 6, 6), selection.Region);

        Assert.True(selection.ReviewMouseRegion(new PixelRect(5, 6, 4, 3)));
        selection.MoveByMouse(20, 20);
        Assert.Equal(new PixelRect(5, 6, 4, 3), selection.Region);
        selection.BeginMouseSelection(20, 20);
        Assert.Equal(RegionSelectionState.Aiming, selection.State);
        Assert.Null(selection.Region);
    }

    [Fact]
    public void Magnifier_TogglesOnFreshKeyPressesButNotRepeats()
    {
        var active = RegionMagnifierInteraction.ActiveAfterKeyDown(false, isRepeat: false);
        Assert.True(active);
        active = RegionMagnifierInteraction.ActiveAfterKeyDown(active, isRepeat: true);
        Assert.True(active);
        active = RegionMagnifierInteraction.ActiveAfterKeyDown(active, isRepeat: false);
        Assert.False(active);
        Assert.False(RegionMagnifierInteraction.ActiveAfterKeyDown(active, isRepeat: true));
    }

    [Theory]
    [InlineData(0.4, 10.8, 1.25, 0, 14)]
    [InlineData(10.8, 0.4, 1.25, 0, 14)]
    [InlineData(12.4, 51.2, 1.0, 12, 51)]
    [InlineData(12.4, 51.2, 1.5, 19, 77)]
    [InlineData(51.2, 12.4, 2.0, 25, 102)]
    public void Selection_RoundsBothEdgesIndependently(
        double start, double end, double scale, int expectedLeft, int expectedRight)
    {
        var region = RegionSelectionGeometry.Selection(start, start, end, end, scale, 1920, 1080);

        Assert.Equal(expectedLeft, region.X);
        Assert.Equal(expectedLeft, region.Y);
        Assert.Equal(expectedRight, region.X + region.Width);
        Assert.Equal(expectedRight, region.Y + region.Height);
    }

    [Fact]
    public void Selection_CanReachTheOuterFrameEdgesWithoutIncludingEveryCornerPixel()
    {
        var region = RegionSelectionGeometry.Selection(2, 3, 99, 49, 1, 100, 50);

        Assert.Equal(new PixelRect(2, 3, 98, 47), region);
        Assert.Equal((99, 49), RegionSelectionGeometry.PixelAt(99, 49, 1, 100, 50));
        Assert.Equal((100, 50), RegionSelectionGeometry.Boundary(99, 49, 1, 100, 50));
        Assert.Equal((12, 13), RegionSelectionGeometry.Boundary(12, 13, 1, 100, 50));
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(50, 25, 42, 17)]
    [InlineData(100, 50, 84, 34)]
    public void SampleBounds_KeepTheIndicatedBoundaryInTheSourceFrame(
        int boundaryX, int boundaryY, int expectedX, int expectedY)
    {
        var sample = RegionSelectionGeometry.SampleBounds(boundaryX, boundaryY, 100, 50, 16);

        Assert.Equal(new PixelRect(expectedX, expectedY, 16, 16), sample);
        Assert.InRange(boundaryX - sample.X, 0, sample.Width);
        Assert.InRange(boundaryY - sample.Y, 0, sample.Height);
    }

    [Fact]
    public void SampleBounds_ClampsTheSampleToSmallFrames()
    {
        Assert.Equal(new PixelRect(0, 0, 8, 6), RegionSelectionGeometry.SampleBounds(8, 6, 8, 6, 16));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(998, 2)]
    [InlineData(2, 798)]
    [InlineData(998, 798)]
    public void MagnifierPlacement_StaysOnScreenAndClearOfThePointer(double x, double y)
    {
        var position = RegionSelectionGeometry.PlaceMagnifier(x, y, 1000, 800, 160, 160, 20);

        Assert.InRange(position.X, 0, 840);
        Assert.InRange(position.Y, 0, 640);
        Assert.True(x < position.X || x > position.X + 160 || y < position.Y || y > position.Y + 160);
    }

    [Fact]
    public void SampleBounds_IdentifiesPixelsOnBothSidesOfTheCropEdge()
    {
        const int width = 32;
        const int height = 32;
        var bytes = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = ((y * width) + x) * 4;
                bytes[index] = (byte)x;
                bytes[index + 1] = (byte)y;
                bytes[index + 3] = 255;
            }
        }

        var frame = new CapturedFrame(bytes, width, height);
        var selection = RegionSelectionGeometry.Selection(4, 6, 20, 22, 1, width, height);
        var sampleBounds = RegionSelectionGeometry.SampleBounds(20, 22, width, height, 16);
        var sample = frame.Crop(sampleBounds);
        var inside = (((21 - sampleBounds.Y) * sample.Width) + 19 - sampleBounds.X) * 4;
        var outside = (((22 - sampleBounds.Y) * sample.Width) + 20 - sampleBounds.X) * 4;

        Assert.Equal(20, selection.X + selection.Width);
        Assert.Equal(22, selection.Y + selection.Height);
        Assert.Equal(19, sample.BgraPixels[inside]);
        Assert.Equal(21, sample.BgraPixels[inside + 1]);
        Assert.Equal(20, sample.BgraPixels[outside]);
        Assert.Equal(22, sample.BgraPixels[outside + 1]);
    }
}
