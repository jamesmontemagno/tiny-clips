using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>Muted video annotations (section 6.10 of the project format). The same on the Mac.</summary>
public sealed class StudioVideoOverlayTests
{
    private static readonly StudioOverlaySource Intro = new()
    {
        Id = "video-source",
        Kind = StudioOverlaySourceKind.Video,
        File = "annotation-video.mp4",
        Width = 400,
        Height = 200,
        Duration = 5,
    };

    private static StudioProject Recording(StudioEdits? edits = null) => new()
    {
        Id = "p",
        Sources = new StudioSources { Screen = new StudioScreenSource { Width = 1920, Height = 1080, Duration = 60 } },
        Canvas = new StudioCanvas { Padding = 0 },
        Scenes = [new StudioScene { Layout = StudioLayout.Screen }],
        Edits = edits ?? new StudioEdits(),
    };

    private static StudioEditorModel Timeline(StudioEdits? edits = null) =>
        new(StudioTimelineEditing.ToTimelineProject(Recording(edits)) with { SchemaVersion = 3 });

    private static StudioAnnotation[] List(StudioEditorModel model) => model.Project.Overlays.Annotations;

    private static JsonNode WithVideo(Action<JsonObject, JsonObject>? change = null)
    {
        var model = Timeline();
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: Intro).Changed);
        var root = JsonNode.Parse(StudioProjectJson.WriteProject(model.Manifest))!;
        change?.Invoke(root["overlaySources"]![0]!.AsObject(), Annotation(root));
        return root;
    }

    private static JsonObject Annotation(JsonNode root) =>
        root["timeline"]!["clips"]![0]!["overlays"]!["annotations"]![0]!.AsObject();

    [Fact]
    public void TheClock_MatchesTheSharedFixture()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "overlays", "video-clock.json")));
        var cases = document.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Assert.NotEmpty(cases);
        foreach (var testCase in cases)
        {
            var name = testCase.GetProperty("name").GetString();
            var edits = JsonSerializer.Deserialize<StudioEdits>(
                testCase.GetProperty("edits").GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new StudioEdits();
            var map = new StudioTimeMap(testCase.GetProperty("sourceDuration").GetDouble(), edits);
            var timing = testCase.GetProperty("annotation");
            var annotation = new StudioAnnotation
            {
                Kind = StudioAnnotationKinds.Video,
                Start = timing.GetProperty("start").GetDouble(),
                End = timing.GetProperty("end").GetDouble(),
                MediaStart = timing.GetProperty("mediaStart").GetDouble(),
                MediaLoop = timing.GetProperty("mediaLoop").GetBoolean(),
            };
            var duration = testCase.GetProperty("duration").GetDouble();
            foreach (var sample in testCase.GetProperty("samples").EnumerateArray())
            {
                var time = sample.GetProperty("time").GetDouble();
                var expected = sample.GetProperty("media");
                var actual = StudioVideoOverlayClock.MediaTime(time, annotation, duration, map);
                if (expected.ValueKind == JsonValueKind.Null)
                {
                    Assert.True(actual is null, $"{name} at {time}: expected nothing, drew {actual}");
                }
                else
                {
                    Assert.True(actual is { } media && Math.Abs(media - expected.GetDouble()) <= 1e-9,
                        $"{name} at {time}: expected {expected.GetDouble()}, drew {actual?.ToString() ?? "nothing"}");
                }
            }
        }
    }

    [Fact]
    public void SharedProjectRulesFixtureValidatesOverlaySources()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "validation", "project-rules.json")));
        var projectJson = fixture.RootElement.GetProperty("project").GetRawText();
        var project = StudioProjectJson.ReadProject(projectJson);
        Assert.Equal(2, project.OverlaySources?.Length);

        foreach (var invalidCase in fixture.RootElement.GetProperty("invalidOverlaySources").EnumerateArray())
        {
            var root = JsonNode.Parse(projectJson)!.AsObject();
            root["overlaySources"] = JsonNode.Parse(invalidCase.GetProperty("sources").GetRawText());
            Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject(root.ToJsonString()));
        }
    }

    [Fact]
    public void AVideo_IsWrittenWithItsKind_LeavesItsDefaultsUnwritten_AndKeepsWhatItDoesNotKnow()
    {
        var root = WithVideo((source, annotation) =>
        {
            Assert.Equal("video", (string?)source["kind"]);
            Assert.Equal(5, (double)source["duration"]!);
            Assert.False(source.ContainsKey("hasAudio"));
            Assert.Equal("video", (string?)annotation["kind"]);
            Assert.False(annotation.ContainsKey("mediaStart"));
            Assert.False(annotation.ContainsKey("mediaLoop"));

            source["hasAudio"] = true;
            annotation["mediaStart"] = 1.5;
            annotation["mediaLoop"] = true;
            annotation["mediaMuted"] = false;
            annotation["mediaVolume"] = 0.5;
        });

        var project = StudioProjectJson.ReadProject(root.ToJsonString());
        var registered = Assert.Single(project.OverlaySources ?? []);
        Assert.Equal((StudioOverlaySourceKind.Video, 5.0, true), (registered.Kind, registered.Duration, registered.HasAudio));
        var video = Assert.Single(project.Timeline!.Clips[0].Overlays!.Annotations);
        Assert.Equal((1.5, true), (video.MediaStart!.Value, video.MediaLoop));

        var rewritten = JsonNode.Parse(StudioProjectJson.WriteProject(project))!;
        Assert.True((bool)rewritten["overlaySources"]![0]!["hasAudio"]!);
        var annotation = Annotation(rewritten);
        Assert.Equal(1.5, (double)annotation["mediaStart"]!);
        Assert.True((bool)annotation["mediaLoop"]!);
        Assert.False((bool)annotation["mediaMuted"]!);
        Assert.Equal(0.5, (double)annotation["mediaVolume"]!);

        // Only JSON true loops.
        annotation["mediaLoop"] = "yes";
        Assert.False(Assert.Single(StudioProjectJson.ReadProject(rewritten.ToJsonString()).Timeline!.Clips[0].Overlays!.Annotations).MediaLoop);
    }

    [Theory]
    [InlineData("an image annotation naming a video")]
    [InlineData("a source of an unknown kind")]
    [InlineData("a video without a duration")]
    [InlineData("a video of no length")]
    [InlineData("a start at the end of the video")]
    [InlineData("a negative start")]
    [InlineData("version 3")]
    public void AProjectIsRefused_WhenItsVideoCannotBePlayed(string refusal)
    {
        var root = WithVideo((source, annotation) =>
        {
            switch (refusal)
            {
                case "an image annotation naming a video": annotation["kind"] = "image"; break;
                case "a source of an unknown kind": source["kind"] = "audio"; break;
                case "a video without a duration": source.Remove("duration"); break;
                case "a video of no length": source["duration"] = 0; break;
                case "a start at the end of the video": annotation["mediaStart"] = 5; break;
                case "a negative start": annotation["mediaStart"] = -1; break;
            }
        });
        if (refusal == "version 3")
        {
            root["schemaVersion"] = 3;
        }

        var refused = Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject(root.ToJsonString()));
        if (refusal == "version 3")
        {
            Assert.Contains("version 4", refused.Message);
        }
    }

    [Fact]
    public void Adding_RegistersTheVideo_UpgradesToV4_AndPlaysItOnceOnTheClipsClock()
    {
        var model = Timeline();
        Assert.False(model.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: Intro with { Kind = StudioOverlaySourceKind.Image }).Changed);
        Assert.False(model.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: Intro with { Duration = 0 }).Changed);
        Assert.False(model.AddAnnotation(StudioAnnotationKinds.Image, 1, null, mediaSource: Intro).Changed);

        Assert.Equal(new StudioAnnotationEditResult(true, 0), model.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: Intro));
        Assert.Equal([Intro], model.Manifest.OverlaySources ?? []);
        Assert.Equal(StudioOverlaySource.MinimumSchemaVersion, model.Manifest.SchemaVersion);
        var video = Assert.Single(List(model));
        Assert.Equal((Intro.Id, 1.0, 6.0), (video.MediaSourceId, video.Start, video.End));
        Assert.Null(video.MediaStart);
        Assert.False(video.MediaLoop);
        Assert.Equal(0.25, video.Width, 9);
        Assert.Equal(1920.0 / 1080.0 * 200.0 / 400.0, video.Height / video.Width, 9);
        Assert.Same(model.Manifest.OverlaySources![0], model.GetVideoSource(0));

        // Near the end of the clip it stops where the clip does.
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Video, 58, null, mediaSource: Intro).Changed);
        Assert.Equal((58.0, 60.0), (List(model)[1].Start, List(model)[1].End));
        Assert.Single(model.Manifest.OverlaySources!);

        model.Undo();
        model.Undo();
        Assert.Empty(List(model));
        Assert.Equal(3, model.Manifest.SchemaVersion);
        Assert.Null(model.Manifest.OverlaySources);
    }

    [Fact]
    public void Adding_OnAFasterClip_LastsAsMuchOfItAsTheVideoPlays()
    {
        var model = Timeline(new StudioEdits { Speed = [new StudioSpeedRange { Start = 0, End = 60, Rate = 2 }] });

        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: Intro).Changed);

        // Five seconds of video play while ten seconds of the recording go by at double speed.
        Assert.Equal((1.0, 11.0), (List(model)[0].Start, List(model)[0].End));
    }

    [Fact]
    public void Adding_PartWayIntoTheVideo_LastsWhileTheRestOfItPlays()
    {
        var model = Timeline(new StudioEdits { Speed = [new StudioSpeedRange { Start = 2, End = 4, Rate = 2 }] });
        var shorter = Intro with { Duration = 4 };

        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: shorter, mediaStart: 2.5).Changed);

        // 1.5 seconds are left: one at normal speed to 2, then half a second at double speed to 3.
        Assert.Equal(2.5, List(model)[0].MediaStart!.Value, 9);
        Assert.Equal(1, List(model)[0].Start, 9);
        Assert.Equal(3, List(model)[0].End, 9);
    }

    [Fact]
    public void TheStartAndTheEnd_AreKeptInsideTheVideo_AndUndone()
    {
        var model = Timeline();
        model.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: Intro);
        model.AddAnnotation(StudioAnnotationKinds.Arrow, 1, null);

        Assert.False(model.SetAnnotationMediaStart(0, double.NaN).Changed);
        Assert.False(model.SetAnnotationMediaStart(1, 2).Changed);
        Assert.False(model.SetAnnotationMediaLoop(1, true).Changed);
        Assert.True(model.SetAnnotationMediaStart(0, 2).Changed);
        Assert.Equal(2, List(model)[0].MediaStart!.Value, 9);
        Assert.True(model.SetAnnotationMediaStart(0, 99).Changed);
        Assert.Equal(5 - StudioEditorModel.MinimumAnnotationDuration, List(model)[0].MediaStart!.Value, 9);
        Assert.True(model.SetAnnotationMediaStart(0, -3).Changed);
        Assert.Null(List(model)[0].MediaStart);
        Assert.True(model.SetAnnotationMediaLoop(0, true).Changed);
        Assert.True(List(model)[0].MediaLoop);

        model.Undo();
        Assert.False(List(model)[0].MediaLoop);
        model.Undo();
        Assert.Equal(5 - StudioEditorModel.MinimumAnnotationDuration, List(model)[0].MediaStart!.Value, 9);
        model.Undo();
        model.Undo();
        Assert.Null(List(model)[0].MediaStart);
    }
}
