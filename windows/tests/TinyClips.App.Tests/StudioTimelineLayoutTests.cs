using System.Xml.Linq;
using TinyClips.App.Controls.Studio;
using TinyClips.Core.Studio;

namespace TinyClips.App.Tests;

public sealed class StudioTimelineLayoutTests : StudioViewModelTestBase
{
    [Fact]
    public void SelectedNarrationLabelUsesOpaqueHighContrastThemeResource()
    {
        using var stream = typeof(StudioTimelineLayoutTests).Assembly.GetManifestResourceStream("StudioMarkup.StudioSoundBlock.xaml");
        Assert.NotNull(stream);
        var document = XDocument.Load(stream);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var dictionaries = document.Descendants().Where(e => e.Name.LocalName == "ResourceDictionary").ToArray();
        string Opacity(string theme) => Assert.Single(
            Assert.Single(dictionaries, d => (string?)d.Attribute(xaml + "Key") == theme).Elements(),
            e => (string?)e.Attribute(xaml + "Key") == "StudioSelectedNarrationLabelOpacity").Value;
        Assert.Equal("0.18", Opacity("Default"));
        Assert.Equal("1", Opacity("HighContrast"));
        var state = Assert.Single(document.Descendants(), e => (string?)e.Attribute(xaml + "Name") == "NarrationLabelSelected");
        var setter = Assert.Single(state.Descendants(), e => (string?)e.Attribute("Target") == "LabelPlate.Opacity");
        Assert.Equal("{ThemeResource StudioSelectedNarrationLabelOpacity}", (string?)setter.Attribute("Value"));
    }

    [Fact]
    public void ZoomKeepsPointerTimeAndResolvesShortAnnotationsNearTheEnd()
    {
        var view = new StudioTimelineViewport();
        view.Update(new("clip", 3600, 7200, 3599, 6000, false));
        view.Zoom(1, 0.75);
        Assert.Equal(2700, view.Source.Time(0.75));
        Assert.Equal(5400, view.Narration.Time(0.75));
        view.Zoom(0);
        view.Zoom(view.Maximum);
        Assert.Equal(2, view.Source.Span);
        Assert.Equal(2, view.Narration.Span, 9);
        var x = view.Source.Fraction(3598.5);
        Assert.Equal(200, (view.Source.Fraction(3599) - x) * 800, 8);
        Assert.Equal(3598.6, view.Source.Time(x + 40.0 / 800), 8);
        view.Zoom(0);
        Assert.Equal(new StudioTimeWindow(0, 3600, 3600), view.Source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectingAtRightEdgeRevealsBothHandlesOnlyOnTheSelectedClock(bool projectTime)
    {
        var view = new StudioTimelineViewport();
        view.Update(new("clip", 8, 16, 0, 0, false));
        view.Zoom(view.Maximum);

        Assert.True(view.RevealSelection(2, 3, projectTime));
        var selected = projectTime ? view.Narration : view.Source;
        Assert.True(selected.Start < 2 && selected.Start + selected.Span > 3);
        Assert.Equal(0, (projectTime ? view.Source : view.Narration).Start);
        Assert.False(view.RevealSelection(2, 3, projectTime));
    }

    [Fact]
    public void PanStopsEachClockIndependentlyAndFollowWaitsForPlayOrSeek()
    {
        var view = new StudioTimelineViewport();
        var state = new StudioTimelinePositionState("a", 4, 40, 0, 0, true);
        view.Update(state);
        view.Zoom(2);
        view.Pan(2);
        Assert.Equal(2, view.Source.Start);
        Assert.Equal(20, view.Narration.Start);
        view.Update(state with { Playhead = 1, ProjectPlayhead = 1 });
        Assert.Equal(20, view.Narration.Start);
        view.Pan(-0.5);
        Assert.Equal(1, view.Source.Start);
        Assert.Equal(15, view.Narration.Start);
        view.Update(state with { Playing = false });
        Assert.Equal(0, view.Narration.Start);
        view.Pan(2);
        view.Update(state);
        Assert.Equal(0, view.Source.Start);
        view.Update(state with { Playhead = 2.1 });
        Assert.True(view.Source.Start > 1);
        view.Update(state with { Clip = "b", Duration = 1 });
        Assert.Equal(new StudioTimeWindow(0, 1, 1), view.Source);
        Assert.Equal(10, view.Narration.Span);
        view.Update(new("short", 1, 0, 0, 0, false));
        Assert.Equal(0, view.Maximum);
        view.Update(state);
        Assert.Equal(2, view.Level);
        Assert.Equal(10, view.Narration.Span);
    }

    [Fact]
    public void ScrubbingAtAnEdgeAdvancesTimeUntilTheEndAndReversesWithoutOvershoot()
    {
        var window = new StudioTimeWindow(0, 2, 5);
        Assert.Equal(0, window.ScrubStep(-10, 800));
        Assert.Equal(0, window.ScrubStep(400, 800));
        Assert.True(window.ScrubStep(790, 800) < window.ScrubStep(800, 800));
        for (var i = 0; i < 100; i++) window = window.Scroll(window.ScrubStep(820, 800));
        Assert.Equal(5, window.Time(1));
        Assert.Equal(0, window.ScrubStep(820, 800));
        var earlier = window.Scroll(window.ScrubStep(0, 800));
        Assert.True(earlier.Time(0) < window.Time(0));
        Assert.Equal(0, new StudioTimeWindow(0, 5, 5).ScrubStep(800, 800));
    }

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
