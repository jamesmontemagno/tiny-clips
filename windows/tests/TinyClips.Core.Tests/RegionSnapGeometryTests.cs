using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class RegionSnapGeometryTests
{
    private static readonly PixelRect Window = new(100, 100, 1600, 1000);

    private static RegionSnapElement Element(int x, int y, int width, int height, RegionSnapRole role) =>
        new(new PixelRect(x, y, width, height), role);

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    public void ActiveAfterKeyDown_TogglesOnlyOnFreshPress(bool active, bool isRepeat, bool expected) =>
        Assert.Equal(expected, RegionSnapGeometry.ActiveAfterKeyDown(active, isRepeat));

    [Fact]
    public void Resolve_DefaultsToInnermostSizeableContainerAndEndsWithWindow()
    {
        var chain = new[]
        {
            Element(400, 300, 80, 30, RegionSnapRole.Other),       // a link: too small for default
            Element(300, 200, 1400, 900, RegionSnapRole.Document), // browser content
            Element(100, 180, 1600, 920, RegionSnapRole.Pane),
        };

        var target = RegionSnapGeometry.Resolve(chain, Window, 420, 305, nonClient: false)!;

        Assert.Equal(
            [RegionSnapRole.Other, RegionSnapRole.Document, RegionSnapRole.Pane, RegionSnapRole.Window],
            target.Levels.Select(level => level.Role));
        Assert.Equal(1, target.DefaultLevel);
        Assert.Equal(Window, target.Levels[target.WindowLevel].Bounds);
    }

    [Fact]
    public void Resolve_NonClientOffersOnlyTheWindow()
    {
        var target = RegionSnapGeometry.Resolve(
            [Element(300, 200, 400, 400, RegionSnapRole.Pane)], Window, 300, 110, nonClient: true)!;

        Assert.Single(target.Levels);
        Assert.Equal(0, target.DefaultLevel);
        Assert.Equal(RegionSnapRole.Window, target.Levels[0].Role);
    }

    [Fact]
    public void Resolve_PointOutsideWindowReturnsNull() =>
        Assert.Null(RegionSnapGeometry.Resolve([], Window, 50, 50, nonClient: false));

    [Fact]
    public void Resolve_ClipsToWindowAndDropsTinyMissingAndWindowSizedLevels()
    {
        var chain = new[]
        {
            Element(500, 500, 10, 10, RegionSnapRole.Pane),          // too small
            Element(1500, 900, 200, 200, RegionSnapRole.Pane),       // does not contain the point
            Element(0, 600, 400, 600, RegionSnapRole.List),          // overflows the window
            Element(98, 98, 1604, 1004, RegionSnapRole.Pane),        // the window itself, with borders
        };

        var target = RegionSnapGeometry.Resolve(chain, Window, 200, 700, nonClient: false)!;

        Assert.Equal(2, target.Levels.Count);
        Assert.Equal(new PixelRect(100, 600, 300, 500), target.Levels[0].Bounds);
        Assert.Equal(RegionSnapRole.List, target.Levels[0].Role);
        Assert.Equal(0, target.DefaultLevel);
    }

    [Fact]
    public void Resolve_MergesNearDuplicatesKeepingContainerRole()
    {
        var chain = new[]
        {
            Element(300, 200, 800, 600, RegionSnapRole.Other),
            Element(299, 201, 802, 598, RegionSnapRole.Document),
        };

        var target = RegionSnapGeometry.Resolve(chain, Window, 400, 400, nonClient: false)!;

        Assert.Equal(2, target.Levels.Count);
        Assert.Equal(new PixelRect(300, 200, 800, 600), target.Levels[0].Bounds);
        Assert.Equal(RegionSnapRole.Document, target.Levels[0].Role);
    }

    [Theory]
    [InlineData(RegionSnapRole.Tab)]
    [InlineData(RegionSnapRole.TitleBar)]
    [InlineData(RegionSnapRole.MenuBar)]
    public void DefaultLevel_WindowChromeSelectsWholeWindow(RegionSnapRole chrome)
    {
        var chain = new[]
        {
            Element(200, 100, 240, 40, chrome),
            Element(100, 100, 1600, 80, RegionSnapRole.Pane),
        };

        var target = RegionSnapGeometry.Resolve(chain, Window, 210, 110, nonClient: false)!;

        Assert.Equal(target.WindowLevel, target.DefaultLevel);
    }

    [Fact]
    public void DefaultLevel_NoContainerFallsBackToWindow()
    {
        var target = RegionSnapGeometry.Resolve(
            [Element(300, 300, 300, 300, RegionSnapRole.Other)], Window, 310, 310, nonClient: false)!;

        Assert.Equal(target.WindowLevel, target.DefaultLevel);
    }

    [Fact]
    public void Retain_KeepsPreviousLevelWhenStillPresentOtherwiseDefault()
    {
        var chain = new[]
        {
            Element(300, 200, 400, 400, RegionSnapRole.Group),
            Element(200, 150, 1000, 800, RegionSnapRole.Pane),
        };
        var target = RegionSnapGeometry.Resolve(chain, Window, 350, 250, nonClient: false)!;

        Assert.Equal(1, RegionSnapGeometry.Retain(target, new PixelRect(200, 150, 1000, 800)));
        Assert.Equal(target.DefaultLevel, RegionSnapGeometry.Retain(target, new PixelRect(1, 2, 3, 4)));
        Assert.Equal(target.DefaultLevel, RegionSnapGeometry.Retain(target, null));
    }

    [Theory]
    [InlineData(0, 1, 3, 1)]
    [InlineData(2, 1, 3, 2)]
    [InlineData(0, -1, 3, 0)]
    [InlineData(1, -1, 3, 0)]
    [InlineData(0, 1, 0, -1)]
    public void Step_ClampsToHierarchy(int level, int delta, int count, int expected) =>
        Assert.Equal(expected, RegionSnapGeometry.Step(level, delta, count));
}
