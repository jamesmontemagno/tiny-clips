using System.Text.Json;
using System.Text.Json.Nodes;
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
        AssertHighlightValueEquals(highlight, Assert.Single(Step(project).Highlights!));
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
        AssertHighlightValueEquals(
            highlight,
            Assert.Single(Step(StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project))).Highlights!));
    }

    [Fact]
    public void SharedHighlightsFixturePreservesUnknownHighlightAndAnchorProperties()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan", "highlights.json");
        using var source = JsonDocument.Parse(File.ReadAllText(file));
        var projectElement = source.RootElement.GetProperty("project");
        var project = StudioProjectJson.ReadProject(projectElement.GetRawText());
        using var roundTrip = JsonDocument.Parse(StudioProjectJson.WriteProject(project));
        var writtenProject = roundTrip.RootElement;
        var extensionCount = 0;

        var sourceSegments = projectElement.GetProperty("plan").GetProperty("segments").EnumerateArray().ToArray();
        var writtenSegments = writtenProject.GetProperty("plan").GetProperty("segments").EnumerateArray().ToArray();
        foreach (var segment in sourceSegments)
        {
            if (!segment.TryGetProperty("highlights", out var highlights)) continue;
            var writtenSegment = writtenSegments.Single(item => item.GetProperty("id").GetString() == segment.GetProperty("id").GetString());
            var writtenHighlights = writtenSegment.GetProperty("highlights").EnumerateArray().ToArray();
            foreach (var highlight in highlights.EnumerateArray())
            {
                var writtenHighlight = writtenHighlights.Single(item => item.GetProperty("id").GetString() == highlight.GetProperty("id").GetString());
                AssertExtensionsPreserved(highlight, writtenHighlight, ["id", "name", "takeId", "in", "out"], ref extensionCount);
                foreach (var anchorName in new[] { "in", "out" })
                {
                    if (highlight.TryGetProperty(anchorName, out var anchor) && anchor.ValueKind == JsonValueKind.Object)
                    {
                        Assert.True(writtenHighlight.TryGetProperty(anchorName, out var writtenAnchor));
                        AssertExtensionsPreserved(anchor, writtenAnchor, ["clipId", "sourceTime"], ref extensionCount);
                    }
                }
            }
        }

        Assert.True(extensionCount > 0, "The shared fixture must exercise unknown highlight or anchor properties.");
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

    private static void AssertExtensionsPreserved(
        JsonElement source, JsonElement written, string[] knownProperties, ref int extensionCount)
    {
        foreach (var property in source.EnumerateObject().Where(property => !knownProperties.Contains(property.Name, StringComparer.Ordinal)))
        {
            extensionCount++;
            Assert.True(written.TryGetProperty(property.Name, out var writtenValue), $"Missing extension property {property.Name}.");
            Assert.True(
                JsonNode.DeepEquals(JsonNode.Parse(property.Value.GetRawText()), JsonNode.Parse(writtenValue.GetRawText())),
                $"Extension property {property.Name} changed.");
        }
    }

    private static void AssertHighlightValueEquals(StudioStepHighlight expected, StudioStepHighlight actual)
    {
        Assert.Equal((expected.Id, expected.Name, expected.TakeId), (actual.Id, actual.Name, actual.TakeId));
        Assert.Equal((expected.In?.ClipId, expected.In?.SourceTime), (actual.In?.ClipId, actual.In?.SourceTime));
        Assert.Equal((expected.Out?.ClipId, expected.Out?.SourceTime), (actual.Out?.ClipId, actual.Out?.SourceTime));
    }
}
