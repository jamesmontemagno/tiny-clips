using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioProjectHighlightTests
{
    private static JsonDocument Fixture() => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "project-highlights.json")));

    private static StudioProject Project()
    {
        using var fixture = Fixture();
        return StudioProjectJson.ReadProject(fixture.RootElement.GetProperty("project").GetRawText());
    }

    private static StudioProject StepProject()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan", "segment-export.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        return StudioProjectJson.ReadProject(doc.RootElement.GetProperty("project").GetRawText());
    }

    [Fact]
    public void FixtureKeepsUnknownPropertiesAndOmitsAnEmptyList()
    {
        using var fixture = Fixture();
        var written = JsonNode.Parse(StudioProjectJson.WriteProject(Project()))!;
        foreach (var expected in fixture.RootElement.GetProperty("unknownPropertiesToPreserve").EnumerateObject())
        {
            var node = expected.Name.Split('.').Skip(1).Aggregate<string, JsonNode?>(written, (current, part) =>
            {
                var bracket = part.IndexOf('[');
                return bracket < 0 ? current?[part] : current?[part[..bracket]]?[int.Parse(part[(bracket + 1)..^1])];
            });
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.Value.GetRawText()), node), expected.Name);
        }

        var cleared = Project() with { Highlights = [] };
        Assert.Null(cleared.Highlights);
        Assert.DoesNotContain("\"highlights\"", StudioProjectJson.WriteProject(cleared));
    }

    [Fact]
    public void FixtureInvalidCasesAreRejected()
    {
        using var fixture = Fixture();
        foreach (var invalid in fixture.RootElement.GetProperty("invalidCases").EnumerateArray())
        {
            var project = JsonNode.Parse(fixture.RootElement.GetProperty("project").GetRawText())!.AsObject();
            project["highlights"] = JsonNode.Parse(invalid.GetProperty("highlights").GetRawText());
            if (invalid.TryGetProperty("schemaVersion", out var version))
            {
                project["schemaVersion"] = version.GetInt32();
            }

            Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject(project.ToJsonString()));
        }

        Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.WriteProject(Project() with { SchemaVersion = 3 }));
    }

    [Fact]
    public void FixtureRangesResolveAcrossACutASpeedChangeAndTwoClips()
    {
        using var fixture = Fixture();
        var items = StudioProjectHighlights.List(Project());
        Assert.Equal(["A", "B", "C", "D", "E"], items.Select(item => item.Tag));
        foreach (var expected in fixture.RootElement.GetProperty("expectedRanges").EnumerateArray())
        {
            var item = Assert.Single(items, item => item.Id == expected.GetProperty("id").GetString());
            if (expected.TryGetProperty("needsReview", out _))
            {
                Assert.True(item.NeedsReview, item.Id);
                continue;
            }

            var range = Assert.NotNull(item.Range);
            Assert.Equal(expected.GetProperty("start").GetDouble(), range.Start, 9);
            Assert.Equal(expected.GetProperty("end").GetDouble(), range.End, 9);
        }
    }

    [Fact]
    public void FixtureMarksAtACutAndAJoinBelongToTheSidesTheyStartAndEnd()
    {
        using var fixture = Fixture();
        var map = StudioTimelineProjection.Map(Project());
        foreach (var mark in fixture.RootElement.GetProperty("markCases").EnumerateArray())
        {
            var time = mark.GetProperty("time").GetDouble();
            foreach (var (name, isOut) in new[] { ("in", false), ("out", true) })
            {
                var anchor = StudioStepHighlights.AnchorAt(map, time, isOut);
                var expected = mark.GetProperty(name);
                Assert.Equal(expected.GetProperty("clipId").GetString(), anchor.ClipId);
                Assert.Equal(expected.GetProperty("sourceTime").GetDouble(), anchor.SourceTime!.Value, 9);
            }
        }
    }

    [Fact]
    public void FixtureDefaultRangesUseTheSceneCappedAtThirtySeconds()
    {
        using var fixture = Fixture();
        foreach (var item in fixture.RootElement.GetProperty("defaultRangeCases").EnumerateArray())
        {
            var range = StudioProjectHighlights.DefaultRange(
                item.GetProperty("sceneStart").GetDouble(), item.GetProperty("sceneEnd").GetDouble(), item.GetProperty("playhead").GetDouble());
            Assert.Equal((item.GetProperty("start").GetDouble(), item.GetProperty("end").GetDouble()), (range.Start, range.End));
        }
    }

    [Fact]
    public void FirstHighlightUpgradesAVersion3ProjectInOneUndoStep()
    {
        var model = new StudioEditorModel(Project() with { SchemaVersion = 3, Highlights = null });
        Assert.True(model.HighlightUpgradesProject);

        var id = model.SaveHighlight(null, null, null, new StudioHighlightRange(1, 3));

        Assert.Equal(4, model.Manifest.SchemaVersion);
        var highlight = Assert.Single(model.Manifest.Highlights!);
        Assert.Equal((id, "Highlight 1"), (highlight.Id, highlight.Name));
        Assert.Equal(("a", 1d, "a", 4d), (highlight.In.ClipId, highlight.In.SourceTime!.Value, highlight.Out.ClipId, highlight.Out.SourceTime!.Value));
        _ = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(model.Manifest));

        model.Undo();
        Assert.Equal(3, model.Manifest.SchemaVersion);
        Assert.Null(model.Manifest.Highlights);
    }

    [Fact]
    public void ASingleRecordingBecomesAOneClipVersion4TimelineWithItsFirstHighlight()
    {
        var model = new StudioEditorModel(new StudioProject
        {
            Id = "3f0013cf-ba10-4453-af91-792b7882dae6",
            Sources = new() { Screen = new() { File = "screen.mp4", Width = 1920, Height = 1080, FrameRate = 30, Duration = 40 } },
            Scenes = [new() { Start = 0, Layout = StudioLayout.Screen }],
            Edits = new() { TrimStart = 2, Cuts = [new() { Start = 5, End = 6 }] },
        });

        var range = model.GetDefaultHighlightRange(4);
        Assert.Equal((2d, 32d), (range.Start, range.End));
        _ = model.SaveHighlight(null, null, "Demo", range);

        Assert.Equal(4, model.Manifest.SchemaVersion);
        Assert.True(model.IsTimeline);
        var item = Assert.Single(model.Highlights);
        Assert.Equal(range, item.Range);
        var band = Assert.NotNull(model.GetHighlightBand(item));
        Assert.Equal((4d, 35d, false, false), (band.Start, band.End, band.ContinuesBefore, band.ContinuesAfter));

        model.Undo();
        Assert.Equal(1, model.Manifest.SchemaVersion);
        Assert.Empty(model.Highlights);
    }

    [Fact]
    public void ABandOnEachClipShowsWhereTheHighlightContinues()
    {
        var model = new StudioEditorModel(Project());
        var crossing = Assert.Single(model.Highlights, item => item.Id == "two-clips");

        Assert.Equal(new StudioHighlightBand(5, 6, false, true), model.GetHighlightBand(crossing));
        Assert.True(model.SelectClip("b"));
        Assert.Equal(new StudioHighlightBand(6, 9, true, false), model.GetHighlightBand(crossing));
        Assert.Null(model.GetHighlightBand(Assert.Single(model.Highlights, item => item.Id == "missing-clip")));
    }

    [Fact]
    public void AFinishedTimeIsOnlyASnapTimeOnTheClipThatPlaysIt()
    {
        var model = new StudioEditorModel(Project());

        Assert.Equal(1, model.GetSelectedClipSourceTime(1));
        Assert.Equal(3, model.GetSelectedClipSourceTime(2));
        Assert.Null(model.GetSelectedClipSourceTime(7.5));
        Assert.Null(model.GetSelectedClipSourceTime(double.NaN));
        Assert.True(model.SelectClip("b"));
        Assert.Equal(9, model.GetSelectedClipSourceTime(7.5));
        Assert.Null(model.GetSelectedClipSourceTime(4));
    }

    [Fact]
    public void RenameKeepsAnAnchorThatNeedsReviewAndMovingKeepsItsUnknownProperties()
    {
        var model = new StudioEditorModel(Project());
        _ = model.SaveHighlight("cut-away", null, "Renamed", null);
        var renamed = Assert.Single(model.Manifest.Highlights!, item => item.Id == "cut-away");
        Assert.Equal(("Renamed", 2.5d), (renamed.Name, renamed.In.SourceTime!.Value));

        _ = model.SaveHighlight("across-cut", null, null, new StudioHighlightRange(0.5, 4.5));
        var moved = Assert.Single(model.Manifest.Highlights!, item => item.Id == "across-cut");
        Assert.Equal(("a", 0.5d, "a", 5.5d), (moved.In.ClipId, moved.In.SourceTime!.Value, moved.Out.ClipId, moved.Out.SourceTime!.Value));
        Assert.True(moved.In.ExtensionData.ContainsKey("futureAnchorField"));
        Assert.True(moved.ExtensionData.ContainsKey("futureHighlightField"));

        Assert.Throws<StudioHighlightNotFoundException>(() => model.SaveHighlight("gone", null, "Name", null));
        Assert.Throws<StudioProjectInvalidException>(() => model.SaveHighlight(null, null, null, new StudioHighlightRange(3, 3)));
    }

    [Fact]
    public void DuplicateAndRemoveAreOneUndoStepEach()
    {
        var model = new StudioEditorModel(Project());
        var copy = model.DuplicateHighlight("across-cut", null);
        Assert.NotNull(copy);
        Assert.Equal(["across-cut", copy, "two-clips"], model.Manifest.Highlights!.Take(3).Select(item => item.Id));
        Assert.Equal("Across the cut copy", model.Manifest.Highlights![1].Name);

        Assert.True(model.RemoveHighlight("across-cut", null));
        Assert.False(model.RemoveHighlight("across-cut", null));
        model.Undo();
        model.Undo();
        Assert.Equal(5, model.Manifest.Highlights!.Length);
    }

    [Fact]
    public void AStepHighlightIsListedInFinishedVideoTimeWithItsStepNumber()
    {
        var project = StudioPlanEditing.SetHighlight(StepProject(), "step", null, "Picker", new(0.5, 2.5));
        var step = StudioSegmentExport.Find(project, "step")!;
        var position = Array.FindIndex(project.Plan!.Segments, segment => segment.Id == "step") + 1;

        var item = Assert.Single(StudioProjectHighlights.List(project));
        Assert.Equal(("step", position.ToString(System.Globalization.CultureInfo.InvariantCulture)), (item.SegmentId, item.Tag));
        Assert.Equal(new StudioHighlightRange(0.5 + step.Origin, 2.5 + step.Origin), item.Range);

        var model = new StudioEditorModel(project);
        _ = model.SaveHighlight(item.Id, "step", null, new StudioHighlightRange(1 + step.Origin, 2 + step.Origin));
        Assert.Equal(new StudioHighlightRange(1, 2),
            StudioStepHighlights.Resolve(model.Manifest, "step", Assert.Single(model.Manifest.Plan!.Segments.First(s => s.Id == "step").Highlights!)));
        Assert.Equal(4, model.Manifest.SchemaVersion);
        Assert.Null(model.Manifest.Highlights);
        Assert.Throws<StudioProjectInvalidException>(() =>
            model.SaveHighlight(item.Id, "step", null, new StudioHighlightRange(step.Origin + step.Duration - 0.5, step.Origin + step.Duration + 1)));
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(27, "AB")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void TagsRunLikeSpreadsheetColumns(int index, string tag) =>
        Assert.Equal(tag, StudioProjectHighlights.Tag(index));

    [Theory]
    [InlineData(10.02, 10)]
    [InlineData(10.04, 10.05)]
    [InlineData(10.2, 10.2)]
    [InlineData(4.96, 5)]
    public void SnappingTakesTheNearestTargetWithinTheDistance(double time, double expected) =>
        Assert.Equal(expected, StudioTimelineSnap.Snap(time, [5, 10, 10.05], 0.1), 9);

    [Fact]
    public void AMovedRangeSnapsByTheEndThatIsCloser()
    {
        Assert.Equal(0.05, StudioTimelineSnap.SnapShift(4.95, 8.2, [5, 8], 0.1), 9);
        Assert.Equal(-0.02, StudioTimelineSnap.SnapShift(3, 8.02, [5, 8], 0.1), 9);
        Assert.Equal(0, StudioTimelineSnap.SnapShift(3, 7, [5, 8], 0.1));
    }
}
