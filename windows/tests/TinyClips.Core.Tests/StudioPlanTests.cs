using System.Text.Json;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioPlanTests
{
    private static readonly string PlanFixtures = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan");

    public static TheoryData<string> ReconcileCases() => FixtureNames("reconcile");

    public static TheoryData<string> InvalidProjects() => FixtureNames("invalid");

    [Fact]
    public void ChapterReviewUsesThePlaybackLaneNotThePlanOrTakeStash()
    {
        var stash = StudioProjectJson.ReadProject(File.ReadAllText(Path.Combine(PlanFixtures, "planned-with-stash.json")));
        var review = Chapters(stash);
        Assert.Equal("00:00 Intro", StudioPlanChapters.Preview(review.Rows.Select(row => (row, row.SuggestedTitle, true))).Text);
        Assert.Equal("intro-2-clip", Assert.Single(review.Rows).ClipId);
        var empty = StudioProjectJson.ReadProject(File.ReadAllText(Path.Combine(PlanFixtures, "plan-only.json")));
        Assert.Empty(Chapters(empty).Rows);

        using var split = JsonDocument.Parse(File.ReadAllText(Path.Combine(PlanFixtures, "reconcile", "reorder-and-split.json")));
        var reordered = StudioProjectJson.ReadProject(split.RootElement.GetProperty("project").GetRawText());
        var rows = Chapters(reordered).Rows;
        Assert.Equal(new[] { ("Demo", 0d, 4d), ("Intro", 4d, 16d), ("Demo", 16d, 21d) },
            rows.Select(row => (row.SuggestedTitle, row.Start, row.End)));
        Assert.NotEqual(rows[0].SegmentId, rows[2].SegmentId);
        Assert.Null(StudioPlanChapters.Build(reordered, new(stash.Timeline!, stash.MediaSources!)));
    }

    [Fact]
    public void ChapterReviewUsesEditedJoinBoundariesAndProtectsPublicLabels()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "narration.json");
        var source = StudioProjectJson.ReadProject(File.ReadAllText(file));
        var lane = source.Timeline!;
        var next = lane.Clips[1] with { SourceId = "second-screen", Name = "Private.mov" };
        var project = StudioPlanEditing.CreatePlan(source with
        {
            Timeline = lane with { Clips = [lane.Clips[0] with { Name = "Intro" }, next] },
            MediaSources = [source.MediaSources![0], source.MediaSources[0] with { Id = next.SourceId }],
        });
        var review = Chapters(project);
        Assert.Equal(new[] { (0d, 2.5), (2.5, 4d) }, review.Rows.Select(row => (row.Start, row.End)));
        var first = review.Rows[0];
        var second = review.Rows[1];
        Assert.Empty(second.SuggestedTitle);
        Assert.Empty(StudioPlanChapters.Preview([(first, "Intro", true), (second, @"C:\private\Demo", true)]).Text);
        Assert.Equal("00:00 Intro\n00:02.500 Connect the device",
            StudioPlanChapters.Preview([(first, "Intro", true), (second, "Connect\nthe device", true)]).Text);
        Assert.Equal("00:02.500 Connect", StudioPlanChapters.Preview([(first, "", false), (second, "Connect", true)]).Text);
        Assert.Empty(StudioPlanChapters.Preview([(first, "Intro", true), (second with { Start = 0.0004 }, "Demo", true)]).Text);
        Assert.Equal("01:00:00", StudioPlanChapters.FormatTime(3599.9996));

        var faded = project with { Timeline = project.Timeline! with
        {
            Clips = [project.Timeline.Clips[0], project.Timeline.Clips[1] with { TransitionIn = StudioClipTransition.FadeThroughBlack }],
        } };
        Assert.Equal(3d, Chapters(faded).Rows[1].Start);
    }

    private static StudioPlanChapters Chapters(StudioProject project) =>
        Assert.IsType<StudioPlanChapters>(StudioPlanChapters.Build(project,
            project.Timeline is { Clips.Length: > 0 } lane ? new(lane, project.MediaSources!) : null));

    [Fact]
    public void ChapterTitlesAcceptDecimalsAndVersionsWithoutCopyingFileLikeLabels()
    {
        using var cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(PlanFixtures, "chapter-titles.json")));
        var chapter = new StudioPlanChapter("segment", "take", "clip", 0, 1, "");
        foreach (var value in cases.RootElement.GetProperty("accepted").EnumerateArray())
        {
            var title = value.GetString()!;
            var preview = StudioPlanChapters.Preview([(chapter, title, true)]);
            Assert.Equal($"00:00 {title}", preview.Text);
            Assert.Null(preview.Message);
        }
        foreach (var value in cases.RootElement.GetProperty("blocked").EnumerateArray())
        {
            var title = value.GetString()!;
            Assert.Empty((chapter with { WorkingTitle = title }).SuggestedTitle);
            Assert.Equal(("", "Replace blank or file-like titles, or leave them out."),
                StudioPlanChapters.Preview([(chapter, title, true)]));
        }
    }

    [Theory]
    [MemberData(nameof(ReconcileCases))]
    public void SharedReconcileCasesMatch(string name)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(PlanFixtures, "reconcile", name)));
        var project = StudioProjectJson.ReadProject(document.RootElement.GetProperty("project").GetRawText());
        var expected = document.RootElement.GetProperty("expected");

        AssertMatches(expected, project);
        AssertMatches(expected, StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project)));
        Assert.Equal(StudioProjectJson.WriteProject(project), StudioProjectJson.WriteProject(StudioPlanReconciler.Reconcile(project)));
    }

    [Theory]
    [MemberData(nameof(InvalidProjects))]
    public void SharedInvalidProjectsAreRejected(string name)
    {
        var json = File.ReadAllText(Path.Combine(PlanFixtures, "invalid", name));

        Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject(json));
    }

    [Fact]
    public void ConsistentPlannedProjectReadsUnchanged()
    {
        var json = File.ReadAllText(Path.Combine(PlanFixtures, "planned-with-stash.json"));
        using var document = JsonDocument.Parse(json);

        var project = StudioProjectJson.ReadProject(json);

        AssertMatches(ExpectedFrom(document.RootElement), project);
        var intro = project.Plan!.Segments[0];
        Assert.Equal("Keep it under 20 seconds.", intro.Notes);
        Assert.Equal(StudioCaptureMode.Screen, intro.Capture!.Mode);
        Assert.Equal("Built-in Display", intro.Capture.Display!.Name);
        Assert.Equal(true, intro.Recording!.Camera);
        Assert.Equal(StudioLayout.Bubble, intro.Layout);
        Assert.Equal(0.5, intro.Takes[0].Clips![0].Edits.TrimStart);
        var wrap = project.Plan.Segments[2];
        Assert.Equal(0.5, wrap.Capture!.Region!.Width);
        Assert.Equal("USB Microphone", wrap.Recording!.MicrophoneDevice);
        Assert.Equal(false, wrap.Recording.SystemAudio);

        var restored = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project));
        Assert.Equal(StudioProjectJson.WriteProject(project), StudioProjectJson.WriteProject(restored));
    }

    [Fact]
    public void PlanOnlyProjectHasNoMediaAndWritesEmptyLists()
    {
        var project = StudioProjectJson.ReadProject(File.ReadAllText(Path.Combine(PlanFixtures, "plan-only.json")));

        Assert.Empty(project.MediaSources!);
        Assert.Empty(project.Timeline!.Clips);
        Assert.Equal(["context", "steps", "expected"], project.Plan!.Segments.Select(segment => segment.Id));
        Assert.All(project.Plan.Segments, segment => Assert.Equal(StudioSegmentStatus.NotRecorded, segment.Status));

        using var written = JsonDocument.Parse(StudioProjectJson.WriteProject(project));
        Assert.Equal(0, written.RootElement.GetProperty("mediaSources").GetArrayLength());
        Assert.Equal(0, written.RootElement.GetProperty("timeline").GetProperty("clips").GetArrayLength());
    }

    [Fact]
    public void PlanWithoutMediaOrTimelineReadsAsEmpty()
    {
        var project = StudioProjectJson.ReadProject("""
            { "schemaVersion": 2, "id": "p", "plan": { "segments": [{ "id": "a", "title": "A" }] } }
            """);

        Assert.Empty(project.MediaSources!);
        Assert.Empty(project.Timeline!.Clips);
        Assert.Equal("A", Assert.Single(project.Plan!.Segments).Title);
        Assert.Empty(project.Plan.Segments[0].Takes);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "id": "p", "sources": { "screen": { "file": "a.mp4", "width": 2, "height": 2, "duration": 1 } }, "plan": { "segments": [] } }""")]
    [InlineData("""{ "schemaVersion": 2, "id": "p", "plan": [] }""")]
    [InlineData("""{ "schemaVersion": 2, "id": "p", "plan": { "segments": [{ "id": "  ", "title": "A" }] } }""")]
    [InlineData("""{ "schemaVersion": 2, "id": "p", "plan": { "segments": {} } }""")]
    [InlineData("""{ "schemaVersion": 2, "id": "p", "mediaSources": {}, "plan": { "segments": [] } }""")]
    public void MalformedPlansAreRejected(string json)
    {
        Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject(json));
    }

    [Fact]
    public void StashClipWithMediaSourceIdIsRejected()
    {
        Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject("""
            {
              "schemaVersion": 2, "id": "p",
              "mediaSources": [{ "id": "a-source", "kind": "flatVideo", "sources": { "screen": { "file": "a.mp4", "width": 2, "height": 2, "duration": 4 } } }],
              "timeline": { "clips": [] },
              "plan": { "segments": [{ "id": "s", "title": "S", "status": "skipped", "activeTakeId": "t",
                "takes": [{ "id": "t", "name": "Take 1", "origin": "imported", "sourceIds": ["a-source"],
                  "clips": [{ "id": "a-source", "sourceId": "a-source", "sourceStart": 0, "sourceEnd": 4 }] }] }] }
            }
            """));
    }

    [Fact]
    public void RunTaggedWithATakeIdGetsItsOwnSegment()
    {
        var project = StudioProjectJson.ReadProject("""
            {
              "schemaVersion": 2, "id": "p", "modifiedAt": "2026-11-22T08:00:00Z",
              "sources": { "screen": { "file": "a.mp4", "width": 2, "height": 2, "duration": 4 } },
              "mediaSources": [{ "id": "a-source", "kind": "flatVideo", "sources": { "screen": { "file": "a.mp4", "width": 2, "height": 2, "duration": 4 } } }],
              "timeline": { "clips": [
                { "id": "a-clip", "sourceId": "a-source", "name": "A", "segmentId": "t1", "sourceStart": 0, "sourceEnd": 2 },
                { "id": "b-clip", "sourceId": "a-source", "name": "B", "segmentId": "t1", "sourceStart": 2, "sourceEnd": 4 }
              ] },
              "plan": { "segments": [{ "id": "s1", "title": "One", "status": "notRecorded",
                "takes": [{ "id": "t1", "name": "Take 1", "origin": "recorded", "sourceIds": ["a-source"] }] }] }
            }
            """);

        Assert.Equal(["s1", "segment-a-clip"], project.Plan!.Segments.Select(segment => segment.Id));
        var created = project.Plan.Segments[1];
        Assert.Equal(StudioSegmentStatus.Recorded, created.Status);
        Assert.Equal("take-a-clip", created.ActiveTakeId);
        Assert.All(project.Timeline!.Clips, clip =>
        {
            Assert.Equal("segment-a-clip", clip.SegmentId);
            Assert.Equal("take-a-clip", clip.TakeId);
        });
        Assert.Equal(DateTimeOffset.Parse("2026-11-22T08:00:00Z"), created.Takes[0].CreatedAt);
    }

    [Fact]
    public void RemovingEveryClipLeavesAnEmptyPlannedTimeline()
    {
        var json = File.ReadAllText(Path.Combine(PlanFixtures, "planned-with-stash.json"));
        var project = StudioProjectJson.ReadProject(json);

        var emptied = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project with { Timeline = project.Timeline! with { Clips = [] } }));

        Assert.Empty(emptied.Timeline!.Clips);
        var intro = emptied.Plan!.Segments[0];
        Assert.Equal(StudioSegmentStatus.NotRecorded, intro.Status);
        Assert.Null(intro.ActiveTakeId);
        Assert.Equal(2, intro.Takes.Length);
        Assert.Equal(3, emptied.MediaSources!.Length);
    }

    [Theory]
    [InlineData(new string[0], 1L)]
    [InlineData(new[] { "Take 1", "Take 3", "Intro" }, 4L)]
    [InlineData(new[] { "Take 02", "take 9", "Take 9 again" }, 3L)]
    public void NextTakeNumberFollowsTheHighestNumberedTake(string[] names, long expected)
    {
        var takes = names.Select((name, i) => new StudioPlanTake { Id = $"t{i}", Name = name });

        Assert.Equal(expected, StudioPlanReconciler.NextTakeNumber(takes));
    }

    private static void AssertMatches(JsonElement expected, StudioProject project)
    {
        var segments = project.Plan!.Segments;
        var expectedSegments = expected.GetProperty("segments").EnumerateArray().ToArray();
        Assert.Equal(expectedSegments.Select(segment => segment.GetProperty("id").GetString()), segments.Select(segment => segment.Id));
        for (var i = 0; i < segments.Length; i++)
        {
            var want = expectedSegments[i];
            var actual = segments[i];
            if (want.TryGetProperty("title", out var title))
            {
                Assert.Equal(title.GetString(), actual.Title);
            }

            Assert.Equal(StudioSegmentStatusJsonConverter.Parse(want.GetProperty("status").GetString())!.Value, actual.Status);
            Assert.Equal(NullableString(want, "activeTakeId"), actual.ActiveTakeId);
            var expectedTakes = want.GetProperty("takes").EnumerateArray().ToArray();
            Assert.Equal(expectedTakes.Select(take => take.GetProperty("id").GetString()), actual.Takes.Select(take => take.Id));
            for (var j = 0; j < expectedTakes.Length; j++)
            {
                var wantTake = expectedTakes[j];
                var take = actual.Takes[j];
                if (wantTake.TryGetProperty("name", out var name))
                {
                    Assert.Equal(name.GetString(), take.Name);
                }

                if (wantTake.TryGetProperty("origin", out var origin))
                {
                    Assert.Equal(origin.GetString(), take.Origin == StudioTakeOrigin.Recorded ? "recorded" : "imported");
                }

                if (wantTake.TryGetProperty("sourceIds", out var sourceIds))
                {
                    Assert.Equal(sourceIds.EnumerateArray().Select(id => id.GetString()), take.SourceIds);
                }

                var stash = wantTake.GetProperty("stashedClipIds");
                if (stash.ValueKind == JsonValueKind.Null)
                {
                    Assert.Null(take.Clips);
                }
                else
                {
                    Assert.Equal(stash.EnumerateArray().Select(id => id.GetString()), take.Clips!.Select(clip => clip.Id));
                    Assert.All(take.Clips!, clip =>
                    {
                        Assert.Equal(actual.Id, clip.SegmentId);
                        Assert.Equal(take.Id, clip.TakeId);
                    });
                }
            }
        }

        var expectedClips = expected.GetProperty("clips").EnumerateArray().ToArray();
        var clips = project.Timeline!.Clips;
        Assert.Equal(expectedClips.Select(clip => clip.GetProperty("id").GetString()), clips.Select(clip => clip.Id));
        for (var i = 0; i < clips.Length; i++)
        {
            Assert.Equal(expectedClips[i].GetProperty("segmentId").GetString(), clips[i].SegmentId);
            Assert.Equal(expectedClips[i].GetProperty("takeId").GetString(), clips[i].TakeId);
        }
    }

    // The fixture is already consistent, so its own plan and clip tags are the expected result.
    private static JsonElement ExpectedFrom(JsonElement project)
    {
        var expected = new
        {
            segments = project.GetProperty("plan").GetProperty("segments").EnumerateArray().Select(segment => new
            {
                id = segment.GetProperty("id").GetString(),
                title = segment.GetProperty("title").GetString(),
                status = segment.TryGetProperty("status", out var status) ? status.GetString() : "notRecorded",
                activeTakeId = NullableString(segment, "activeTakeId"),
                takes = segment.GetProperty("takes").EnumerateArray().Select(take => new
                {
                    id = take.GetProperty("id").GetString(),
                    name = take.GetProperty("name").GetString(),
                    origin = take.GetProperty("origin").GetString(),
                    sourceIds = take.GetProperty("sourceIds").EnumerateArray().Select(id => id.GetString()).ToArray(),
                    stashedClipIds = take.TryGetProperty("clips", out var stash)
                        ? stash.EnumerateArray().Select(clip => clip.GetProperty("id").GetString()).ToArray()
                        : null,
                }).ToArray(),
            }).ToArray(),
            clips = project.GetProperty("timeline").GetProperty("clips").EnumerateArray().Select(clip => new
            {
                id = clip.GetProperty("id").GetString(),
                segmentId = clip.GetProperty("segmentId").GetString(),
                takeId = clip.GetProperty("takeId").GetString(),
            }).ToArray(),
        };

        return JsonSerializer.SerializeToElement(expected);
    }

    private static string? NullableString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static TheoryData<string> FixtureNames(string folder)
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(PlanFixtures, folder), "*.json").Order())
        {
            data.Add(Path.GetFileName(file));
        }

        return data;
    }
}
