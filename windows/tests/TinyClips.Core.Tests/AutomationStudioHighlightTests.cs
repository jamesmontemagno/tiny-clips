using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class AutomationStudioHighlightTests
{
    private static StudioProject Project()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "project-highlights.json")));
        return StudioProjectJson.ReadProject(fixture.RootElement.GetProperty("project").GetRawText());
    }

    private static string Code(Action action) => Assert.Throws<AutomationException>(action).Code;

    private static JsonObject Params(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void ListReportsFinishedRangesAndNullsForHighlightsThatNeedReview()
    {
        var listed = AutomationStudioHighlights.Describe(Project());

        Assert.Equal((4, 8d), ((int)listed["schemaVersion"]!, (double)listed["duration"]!));
        var items = listed["highlights"]!.AsArray();
        Assert.Equal(["A", "B", "C", "D", "E"], items.Select(item => (string)item!["tag"]!));
        Assert.Equal((1d, 3d, 2d, false), ((double)items[0]!["start"]!, (double)items[0]!["end"]!,
            (double)items[0]!["duration"]!, (bool)items[0]!["needsReview"]!));
        var review = items[2]!.AsObject();
        Assert.True((bool)review["needsReview"]!);
        Assert.All(new[] { "start", "end", "duration", "segmentId", "takeId" }, key =>
        {
            Assert.True(review.ContainsKey(key), key);
            Assert.Null(review[key]);
        });
    }

    [Fact]
    public void SetAddsTheFirstSceneUpgradesTheProjectAndChangesOnlyWhatIsGiven()
    {
        var project = Project() with { SchemaVersion = 3, Highlights = null };
        var added = AutomationStudioHighlights.Set(project, new JsonObject(), out var id, out var segmentId);

        Assert.Null(segmentId);
        Assert.Equal(4, added.SchemaVersion);
        var item = Assert.Single(StudioProjectHighlights.List(added));
        var range = Assert.NotNull(item.Range);
        Assert.Equal((id, "Highlight 1", 0d, 5d), (item.Id, item.Name, range.Start, range.End));

        var changed = AutomationStudioHighlights.Set(Project(), Params("""{"id":"across-cut","start":0.5,"name":"Opening"}"""), out id, out _);
        var opening = Assert.Single(StudioProjectHighlights.List(changed), entry => entry.Id == "across-cut");
        Assert.Equal(("across-cut", "Opening", 0.5, 3d), (id, opening.Name, opening.Range!.Value.Start, opening.Range.Value.End));

        var renamed = Project();
        Assert.Same(renamed, AutomationStudioHighlights.Set(renamed, Params("""{"id":"across-cut","name":"Across the cut"}"""), out _, out _));
    }

    [Theory]
    [InlineData("""{"start":1}""", "invalid_params")]
    [InlineData("""{"start":3,"end":2}""", "invalid_params")]
    [InlineData("""{"start":1,"end":9}""", "invalid_params")]
    [InlineData("""{"start":"1","end":2}""", "invalid_params")]
    [InlineData("""{"name":" "}""", "invalid_params")]
    [InlineData("""{"id":"missing-clip","start":1}""", "invalid_params")]
    [InlineData("""{"id":"nope"}""", "not_found")]
    [InlineData("""{"segmentId":"nope","start":1,"end":2}""", "not_found")]
    public void SetRefusesWhatItCannotDo(string parameters, string code)
    {
        var project = Project();
        Assert.Equal(code, Code(() => AutomationStudioHighlights.Set(project, Params(parameters), out _, out _)));
    }

    [Fact]
    public void DeleteRemovesOneHighlightAndRefusesAnUnknownOne()
    {
        var removed = AutomationStudioHighlights.Delete(Project(), Params("""{"id":"two-clips"}"""), out var id, out var segmentId);

        Assert.Equal(("two-clips", (string?)null), (id, segmentId));
        Assert.DoesNotContain(StudioProjectHighlights.List(removed), item => item.Id == "two-clips");
        Assert.Equal(4, StudioProjectHighlights.List(removed).Count);
        Assert.Equal("not_found", Code(() => AutomationStudioHighlights.Delete(Project(), Params("""{"id":"nope"}"""), out _, out _)));
        Assert.Equal("invalid_params", Code(() => AutomationStudioHighlights.Delete(Project(), new JsonObject(), out _, out _)));
    }

    [Fact]
    public void DefaultRangeIsTheSceneOfTheClipAtThatTime()
    {
        var project = Project();
        var clips = project.Timeline!.Clips;
        project = project with
        {
            Timeline = project.Timeline with { Clips = [clips[0] with { Scenes = [new() { Start = 0 }, new() { Start = 4 }] }, clips[1]] },
        };

        // Source 4 of clip a is finished time 3, after its cut.
        Assert.Equal((0d, 3d), Pair(StudioProjectHighlights.DefaultRangeAt(project, 0)));
        Assert.Equal((3d, 5d), Pair(StudioProjectHighlights.DefaultRangeAt(project, 4)));
        Assert.Equal((5d, 8d), Pair(StudioProjectHighlights.DefaultRangeAt(project, 6)));

        static (double, double) Pair(StudioHighlightRange range) => (Math.Round(range.Start, 9), Math.Round(range.End, 9));
    }

    [Fact]
    public void ExportChoosesTheFormatByExtensionAndRefusesTheOtherFormatsOptions()
    {
        var folder = Directory.CreateTempSubdirectory("tinyclips-highlight-export-").FullName;
        try
        {
            Assert.Equal((Path.Combine(folder, "loop.gif"), true),
                AutomationStudioHighlights.Destination(new JsonObject(), Path.Combine(folder, "loop.gif"), folder));
            Assert.Equal((Path.Combine(folder, "clip.mp4"), false),
                AutomationStudioHighlights.Destination(Params("""{"quality":"best"}"""), Path.Combine(folder, "clip.mp4"), folder));
            Assert.Equal("invalid_params", Code(() => AutomationStudioHighlights.Destination(new JsonObject(), Path.Combine(folder, "a.png"), folder)));
            Assert.Equal("invalid_params", Code(() =>
                AutomationStudioHighlights.Destination(Params("""{"resolution":"720p"}"""), Path.Combine(folder, "a.gif"), folder)));
            Assert.Equal("invalid_params", Code(() =>
                AutomationStudioHighlights.Destination(Params("""{"maxBytes":200000}"""), Path.Combine(folder, "a.mp4"), folder)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        Assert.Equal(new GifFitLimit(10_000_000, GifFitPriority.SharpText), AutomationStudioHighlights.GifLimit(new JsonObject()));
        Assert.Equal(new GifFitLimit(200_000, GifFitPriority.SmoothMotion),
            AutomationStudioHighlights.GifLimit(Params("""{"maxBytes":200000,"priority":"smoothMotion"}""")));
        foreach (var bad in new[] { """{"maxBytes":99999}""", """{"maxBytes":100000.5}""", """{"priority":"tiny"}""" })
        {
            Assert.Equal("invalid_params", Code(() => AutomationStudioHighlights.GifLimit(Params(bad))));
        }

        Assert.Equal((4d, 7.5), Pair(AutomationStudioHighlights.ExportRange(Project(), "two-clips", null, isGif: true)));
        Assert.Equal("conflict", Code(() => AutomationStudioHighlights.ExportRange(Project(), "missing-clip", null, isGif: false)));
        Assert.Equal("not_found", Code(() => AutomationStudioHighlights.ExportRange(Project(), "nope", null, isGif: false)));

        static (double, double) Pair(StudioHighlightRange range) => (range.Start, range.End);
    }
}
