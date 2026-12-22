using System.Text.Json;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioProjectJsonNormalizationTests
{
    [Fact]
    public void NonStringCalloutShapesSkipTheirJsonValueAndUseTheDefault()
    {
        const string json = """
            {
              "id": "p",
              "sources": { "screen": { "width": 1920, "height": 1080, "duration": 10 } },
              "overlays": { "annotations": [
                { "id": "object", "kind": "callout", "start": 0, "end": 1, "calloutShape": { "future": true } },
                { "id": "array", "kind": "callout", "start": 0, "end": 1, "calloutShape": ["oval"] }
              ] }
            }
            """;

        var project = StudioProjectJson.ReadProject(json);

        Assert.All(project.Overlays.Annotations, annotation =>
            Assert.Equal(StudioCalloutShape.Rectangle, annotation.CalloutShape));
        using var written = JsonDocument.Parse(StudioProjectJson.WriteProject(project));
        Assert.All(written.RootElement.GetProperty("overlays").GetProperty("annotations").EnumerateArray(),
            annotation => Assert.False(annotation.TryGetProperty("calloutShape", out _)));
    }

    [Fact]
    public void WritingNormalizesCalloutShapeAcrossRootTimelineAndStashedAnnotations()
    {
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan", "segment-export.json");
        using var fixture = JsonDocument.Parse(File.ReadAllText(fixturePath));
        var project = StudioProjectJson.ReadProject(fixture.RootElement.GetProperty("project").GetRawText());
        var invalidShape = new StudioAnnotation
        {
            Id = "not-a-callout",
            Kind = StudioAnnotationKinds.Arrow,
            Start = 0,
            End = 1,
            CalloutShape = StudioCalloutShape.Oval,
        };

        var timeline = project.Timeline!;
        project = project with
        {
            Overlays = project.Overlays with { Annotations = [invalidShape] },
            Timeline = timeline with
            {
                Clips = timeline.Clips.Select(clip => clip.Id == "c1"
                    ? clip with { Overlays = new StudioOverlays { Annotations = [invalidShape] } }
                    : clip).ToArray(),
            },
            Plan = project.Plan! with
            {
                Segments = project.Plan.Segments.Select(segment => segment.Id == "step"
                    ? segment with
                    {
                        Takes = segment.Takes.Select(take => take.Id == "take-step-1"
                            ? take with
                            {
                                Clips = take.Clips!.Select(clip => clip.Id == "old-clip"
                                    ? clip with { Overlays = new StudioOverlays { Annotations = [invalidShape] } }
                                    : clip).ToArray(),
                            }
                            : take).ToArray(),
                    }
                    : segment).ToArray(),
            },
        };

        using var written = JsonDocument.Parse(StudioProjectJson.WriteProject(project));
        var rootAnnotations = written.RootElement.GetProperty("overlays").GetProperty("annotations");
        var timelineAnnotations = written.RootElement.GetProperty("timeline").GetProperty("clips")
            .EnumerateArray().Single(clip => clip.GetProperty("id").GetString() == "c1")
            .GetProperty("overlays").GetProperty("annotations");
        var stashAnnotations = written.RootElement.GetProperty("plan").GetProperty("segments")
            .EnumerateArray().Single(segment => segment.GetProperty("id").GetString() == "step")
            .GetProperty("takes").EnumerateArray().Single(take => take.GetProperty("id").GetString() == "take-step-1")
            .GetProperty("clips").EnumerateArray().Single(clip => clip.GetProperty("id").GetString() == "old-clip")
            .GetProperty("overlays").GetProperty("annotations");

        Assert.All(new[] { rootAnnotations, timelineAnnotations, stashAnnotations }.SelectMany(items => items.EnumerateArray()),
            annotation => Assert.False(annotation.TryGetProperty("calloutShape", out _)));
    }
}
