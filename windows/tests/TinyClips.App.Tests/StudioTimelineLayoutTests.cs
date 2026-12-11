using TinyClips.App.Controls.Studio;
using TinyClips.Core.Studio;

namespace TinyClips.App.Tests;

public sealed class StudioTimelineLayoutTests : StudioViewModelTestBase
{
    [Fact]
    public void ViewportReservesTheTallestClipUpToThreeRowsIncludingNarration()
    {
        var id = CreateProject();
        var single = Projects.Load(id);
        var timeline = StudioTimelineEditing.ToTimelineProject(single);
        var lane = timeline.Timeline!;
        var first = lane.Clips[0] with
        {
            Id = "sparse",
            Name = "Sparse",
            SourceStart = 0,
            SourceEnd = 5,
            Zooms = [],
        };
        var second = first with
        {
            Id = "zoomed",
            Name = "Zoomed",
            SourceStart = 5,
            SourceEnd = 10,
            Zooms = [new StudioZoom { Start = 6, End = 7 }],
        };
        var project = timeline with { Timeline = lane with { Clips = [first, second] } };
        Projects.Save(project);

        var row = StudioTimelineLayout.RowHeight;
        Assert.Equal(0, StudioTimelineLayout.ViewportHeight(single, narrationRows: 0));
        Assert.Equal(row, StudioTimelineLayout.ViewportHeight(project, narrationRows: 0));
        Assert.Equal(2 * row, StudioTimelineLayout.ViewportHeight(project, narrationRows: 1));
        Assert.Equal(3 * row, StudioTimelineLayout.ViewportHeight(project, narrationRows: 3));
        Assert.Equal(3 * row, StudioTimelineLayout.ViewportHeight(single, narrationRows: 4));
    }
}
