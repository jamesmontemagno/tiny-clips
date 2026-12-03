using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class RegionSelectionGeometryTests
{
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
