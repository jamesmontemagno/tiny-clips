using TinyClips.Core.Capture;

namespace TinyClips.App.Tests;

public sealed class RegionSnapSelectionTests
{
    private static readonly RegionSnapElement Window = new(new PixelRect(0, 0, 800, 600), RegionSnapRole.Window);
    private static readonly RegionSnapElement Pane = new(new PixelRect(50, 50, 400, 400), RegionSnapRole.Pane);
    private static readonly RegionSnapElement Child = new(new PixelRect(100, 100, 100, 100), RegionSnapRole.Group);
    private static readonly RegionSnapElement Sibling = new(new PixelRect(250, 100, 100, 100), RegionSnapRole.Group);
    private static readonly RegionSnapElement Chrome = new(new PixelRect(0, 0, 800, 40), RegionSnapRole.Tab);

    [Fact]
    public void AutomaticSelectionFollowsEachNewDefault()
    {
        var selection = new RegionSnapSelection();

        selection.Update(Target(Chrome, Window));
        Assert.Equal(Window, selection.Selected);
        selection.Update(Target(Pane, Window));
        Assert.Equal(Pane, selection.Selected);
        selection.Update(Target(Child, Pane, Window));
        Assert.Equal(Child, selection.Selected);
    }

    [Fact]
    public void ExplicitLevelStaysWithinItsBoundsButIsForgottenAfterLeaving()
    {
        var selection = new RegionSnapSelection();
        selection.Update(Target(Child, Pane, Window));
        selection.Step(1);

        selection.Move(275, 125);
        selection.Update(Target(Sibling, Pane, Window));
        Assert.Equal(Pane, selection.Selected);

        // Even a quick exit and return before the next probe result clears the override.
        selection.Move(650, 500);
        selection.Move(125, 125);
        selection.Update(Target(Child, Pane, Window));
        Assert.Equal(Child, selection.Selected);
    }

    [Fact]
    public void MissingExplicitLevelDoesNotReappearWhenTheHierarchyChangesBack()
    {
        var selection = new RegionSnapSelection();
        selection.Update(Target(Child, Pane, Window));
        selection.Step(1);

        selection.Update(Target(Child, Window));
        Assert.Equal(Child, selection.Selected);
        selection.Update(Target(Child, Pane, Window));
        Assert.Equal(Child, selection.Selected);
    }

    [Fact]
    public void StepsClampedAtEitherBoundaryDoNotMakeTheDefaultSticky()
    {
        var selection = new RegionSnapSelection();
        selection.Update(Target(Pane, Window));
        selection.Step(-1);
        selection.Update(Target(Child, Pane, Window));
        Assert.Equal(Child, selection.Selected);

        selection.Update(Target(Chrome, Window));
        selection.Step(1);
        selection.Update(Target(Pane, Window));
        Assert.Equal(Pane, selection.Selected);
    }

    [Fact]
    public void ClearingTheTargetForgetsTheExplicitLevel()
    {
        var selection = new RegionSnapSelection();
        selection.Update(Target(Child, Pane, Window));
        selection.Step(1);
        selection.Update(null);

        Assert.Null(selection.Selected);
        selection.Update(Target(Child, Pane, Window));
        Assert.Equal(Child, selection.Selected);
    }

    private static RegionSnapTarget Target(params RegionSnapElement[] levels) =>
        new(levels, RegionSnapGeometry.DefaultLevel(levels));
}
