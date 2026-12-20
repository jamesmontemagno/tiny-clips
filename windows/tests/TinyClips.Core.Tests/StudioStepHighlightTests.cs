using System.Text.Json;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

public sealed class StudioStepHighlightTests
{
    private static StudioProject Project()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan", "segment-export.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        return StudioProjectJson.ReadProject(doc.RootElement.GetProperty("project").GetRawText());
    }

    private static StudioPlanSegment Step(StudioProject project) =>
        Assert.Single(project.Plan!.Segments, segment => segment.Id == "step");

    [Fact]
    public void MarksAtACutBelongToOppositeClipsAndRoundTrip()
    {
        var project = Project();
        var lane = project.Timeline!;
        project = project with { Timeline = lane with
        {
            Clips = lane.Clips.Select(clip => clip.Id == "c3" ? clip with { TransitionIn = StudioClipTransition.Cut } : clip).ToArray(),
        } };
        project = StudioPlanEditing.SetHighlight(project, "step", null, "Before cut", new(1, 2));
        project = StudioPlanEditing.SetHighlight(project, "step", null, "After cut", new(2, 3));
        var json = StudioProjectJson.WriteProject(project);
        using var doc = JsonDocument.Parse(json);
        var saved = doc.RootElement.GetProperty("plan").GetProperty("segments")[1].GetProperty("highlights");
        Assert.Equal("c2", saved[0].GetProperty("out").GetProperty("clipId").GetString());
        Assert.Equal("c3", saved[1].GetProperty("in").GetProperty("clipId").GetString());
        Assert.Equal(4, saved[1].GetProperty("in").GetProperty("sourceTime").GetDouble());
        project = StudioProjectJson.ReadProject(json);
        Assert.Equal(new StudioHighlightRange(1, 2), StudioStepHighlights.Resolve(project, "step", Step(project).Highlights![0]));
        Assert.Equal(new StudioHighlightRange(2, 3), StudioStepHighlights.Resolve(project, "step", Step(project).Highlights![1]));
        foreach (var range in Step(project).Highlights!)
            project = StudioPlanEditing.SetHighlight(project, "step", range.Id, null, default);
        Assert.DoesNotContain("\"highlights\"", StudioProjectJson.WriteProject(project));
    }

    [Fact]
    public void EarlierEditAndReorderPreserveTheActionButEqualLengthRetakeNeedsReview()
    {
        var project = Project();
        var duration = StudioSegmentExport.Find(project, "step")!.Duration;
        var segments = project.Plan!.Segments.Select(segment => segment.Id == "step" ? segment with
        {
            Takes = segment.Takes.Select(take => take.Id == "take-step-1" ? take with
            {
                Clips = [take.Clips![0] with { SourceEnd = duration }],
            } : take).ToArray(),
        } : segment).ToArray();
        project = project with { Plan = project.Plan with { Segments = segments } };
        var range = new StudioHighlightRange(0.5, 2.5);
        project = StudioPlanEditing.SetHighlight(project, "step", null, "Picker", range);
        var highlight = Assert.Single(Step(project).Highlights!);
        var lane = project.Timeline!;
        project = project with { Timeline = lane with
        {
            Clips = lane.Clips.Select(clip => clip.Id == "c1" ? clip with { SourceEnd = 1 } : clip).ToArray(),
        } };
        project = StudioPlanEditing.MoveSegment(project, "intro", 2);
        Assert.Equal(range, StudioStepHighlights.Resolve(project, "step", highlight));

        project = StudioPlanEditing.SelectTake(project, "step", "take-step-1");
        Assert.Equal(duration, StudioSegmentExport.Find(project, "step")!.Duration);
        project = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project));
        Assert.Equal(highlight, Assert.Single(Step(project).Highlights!));
        Assert.Null(StudioStepHighlights.Resolve(project, "step", highlight));
        Assert.NotNull(StudioSegmentExport.Find(project, "step"));
        project = StudioPlanEditing.SelectTake(project, "step", highlight.TakeId);
        Assert.Equal(range, StudioStepHighlights.Resolve(project, "step", highlight));
    }

    [Fact]
    public void TrimmingABoundaryDoesNotSilentlyClampOrDropTheHighlight()
    {
        var project = StudioPlanEditing.SetHighlight(Project(), "step", null, "Picker", new(0.5, 2.5));
        var highlight = Assert.Single(Step(project).Highlights!);
        var lane = project.Timeline!;
        project = project with { Timeline = lane with
        {
            Clips = lane.Clips.Select(clip => clip.Id == "c2" ? clip with { SourceStart = 0.75 } : clip).ToArray(),
        } };
        Assert.Null(StudioStepHighlights.Resolve(project, "step", highlight));
        Assert.Equal(highlight, Assert.Single(Step(StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project))).Highlights!));
    }

    [Fact]
    public void StandaloneMovieSamplesOnlyTheReviewedIntervalAndStartsAudioInsideIt()
    {
        var step = StudioSegmentExport.Build(Project(), "step", []);
        var excerpt = new StudioHighlightRange(1.125, 2.45);
        var frames = StudioRenderingMath.BuildFramePlan(step.Project, 10, excerpt);
        Assert.Equal(13, frames.Count);
        Assert.Equal(0, frames[0].Index);
        Assert.Equal(1.175, frames[0].OutputTimeSeconds, 9);
        Assert.All(frames, frame => Assert.True(frame.OutputTimeSeconds >= excerpt.Start && frame.OutputTimeSeconds < excerpt.End));
        Assert.Equal((113L, 245L), StudioRenderingMath.ExcerptAudio(excerpt, 100, 350));
    }
}
