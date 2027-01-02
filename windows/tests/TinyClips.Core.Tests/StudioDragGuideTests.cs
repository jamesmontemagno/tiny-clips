using System.Text.Json;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioDragGuideTests
{
    private static StudioEditorModel TwoClips()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "project-highlights.json");
        using var fixture = JsonDocument.Parse(File.ReadAllText(file));
        return new StudioEditorModel(StudioProjectJson.ReadProject(fixture.RootElement.GetProperty("project").GetRawText()));
    }

    private static StudioEditorModel Recording() => new(new StudioProject
    {
        Id = "p",
        Sources = new() { Screen = new() { File = "screen.mp4", Width = 1920, Height = 1080, FrameRate = 30, Duration = 40 } },
        Scenes = [new() { Start = 0, Layout = StudioLayout.Screen }],
        Edits = new() { TrimStart = 2, TrimEnd = 20, Cuts = [new() { Start = 5, End = 6 }] },
    });

    [Fact]
    public void ALaneDragIsShownOnTheNarrationRowsAtTheSelectedClipsProjectTime()
    {
        var model = TwoClips();

        Assert.Equal(new StudioDragGuide(3, 2), StudioDragGuide.AtSourceTime(model, 3));
        Assert.True(model.SelectClip("b"));
        Assert.Equal(new StudioDragGuide(9, 7.5), StudioDragGuide.AtSourceTime(model, 9));
        Assert.Equal(default, StudioDragGuide.AtSourceTime(model, double.NaN));
    }

    [Fact]
    public void ANarrationDragIsShownOnTheLanesOnlyWhileItIsOnTheSelectedClip()
    {
        var model = TwoClips();

        Assert.Equal(new StudioDragGuide(3, 2), StudioDragGuide.AtProjectTime(model, 2));
        Assert.Equal(new StudioDragGuide(null, 7.5), StudioDragGuide.AtProjectTime(model, 7.5));
        Assert.True(model.SelectClip("b"));
        Assert.Equal(new StudioDragGuide(9, 7.5), StudioDragGuide.AtProjectTime(model, 7.5));
        Assert.Equal(new StudioDragGuide(null, 4), StudioDragGuide.AtProjectTime(model, 4));
        Assert.Equal(default, StudioDragGuide.AtProjectTime(model, double.PositiveInfinity));
    }

    [Fact]
    public void ASingleRecordingsProjectTimeIsItsOutputTime()
    {
        var model = Recording();

        // Trimmed to start at 2, with 5 to 6 cut: source 7 plays at 4.
        Assert.Equal(new StudioDragGuide(7, 4), StudioDragGuide.AtSourceTime(model, 7));
        Assert.Equal(new StudioDragGuide(7, 4), StudioDragGuide.AtProjectTime(model, 4));
        Assert.Equal(new StudioDragGuide(null, -1), StudioDragGuide.AtProjectTime(model, -1));
        Assert.Equal(new StudioDragGuide(null, 30), StudioDragGuide.AtProjectTime(model, 30));
        Assert.Equal(new StudioDragGuide(null, 4), StudioDragGuide.AtProjectTime(null, 4));
    }

    [Fact]
    public void ABlockIsGuidedByTheEdgeHeldOrByItsStartWhenMoved()
    {
        Assert.Equal(1, StudioDragGuide.EdgeOf(StudioLaneBlockPart.Start, 1, 3));
        Assert.Equal(3, StudioDragGuide.EdgeOf(StudioLaneBlockPart.End, 1, 3));
        Assert.Equal(1, StudioDragGuide.EdgeOf(StudioLaneBlockPart.Body, 1, 3));
        Assert.Equal(3, new StudioDragGuide(3, 7).TimeOn(projectTime: false));
        Assert.Equal(7, new StudioDragGuide(3, 7).TimeOn(projectTime: true));
    }
}
