using System.Text.Json;
using TinyClips.Core.Capture;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

/// <summary>Section 6.11 of the project format: the pointer Studio draws, its settings, and the events behind it.</summary>
public sealed class StudioPointerTests
{
    private const double Tolerance = 1e-6;

    [Fact]
    public void SharedPointerFixturesMatchWindowsImplementation()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "cursor");
        var files = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.json").Order().ToArray() : [];
        Assert.True(files.Length > 0, $"No Studio pointer fixtures were copied to {folder}.");

        foreach (var file in files)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            var project = StudioProjectJson.ReadProject(root.GetProperty("project").GetRawText());
            var events = StudioProjectJson.ReadEvents(root.GetProperty("events").GetRawText());
            var cases = root.GetProperty("cases").EnumerateArray().ToArray();
            for (var i = 0; i < cases.Length; i++)
            {
                var time = cases[i].GetProperty("time").GetDouble();
                var canvas = cases[i].GetProperty("canvas");
                var frame = StudioLayoutResolver.Resolve(project, events, time, canvas.GetProperty("width").GetDouble(), canvas.GetProperty("height").GetDouble());
                var drawn = StudioRenderingMath.TryComputePointerRect(project, events, time, frame.Screen, out var state, out _, out var rect);
                var expected = cases[i].GetProperty("expected");
                var name = $"{Path.GetFileName(file)} case {i} (t = {time})";
                if (expected.ValueKind == JsonValueKind.Null)
                {
                    Assert.False(drawn, $"{name}: a pointer was drawn where none is expected.");
                    continue;
                }

                Assert.True(drawn, $"{name}: no pointer was drawn.");
                Compare(name, "x", expected.GetProperty("x").GetDouble(), state.X);
                Compare(name, "y", expected.GetProperty("y").GetDouble(), state.Y);
                Assert.Equal(expected.GetProperty("shape").GetString(), state.Shape);
                Compare(name, "opacity", expected.GetProperty("opacity").GetDouble(), state.Opacity);
                var expectedRect = expected.GetProperty("rect");
                Compare(name, "rect.x", expectedRect.GetProperty("x").GetDouble(), rect.X);
                Compare(name, "rect.y", expectedRect.GetProperty("y").GetDouble(), rect.Y);
                Compare(name, "rect.width", expectedRect.GetProperty("width").GetDouble(), rect.Width);
                Compare(name, "rect.height", expectedRect.GetProperty("height").GetDouble(), rect.Height);
            }
        }
    }

    [Fact]
    public void Project_WithoutCursorOverlay_ReadsDefaults_AndKeepsUnknownKeys()
    {
        var project = StudioProjectJson.ReadProject(ProjectWithCursor("null"));
        Assert.True(project.Overlays.Cursor.Enabled);
        Assert.Equal(1, project.Overlays.Cursor.Size);
        Assert.Equal(0.5, project.Overlays.Cursor.Smoothing);
        Assert.False(project.Overlays.Cursor.HideWhenIdle);
        Assert.Equal(2, project.Overlays.Cursor.IdleDelay);

        var partial = StudioProjectJson.ReadProject(ProjectWithCursor("""{ "size": 2.5, "smoothing": null, "future": { "a": 1 } }"""));
        Assert.Equal(2.5, partial.Overlays.Cursor.Size);
        Assert.Equal(0.5, partial.Overlays.Cursor.Smoothing);
        Assert.True(partial.Overlays.Cursor.Enabled);

        var written = JsonDocument.Parse(StudioProjectJson.WriteProject(partial)).RootElement.GetProperty("overlays").GetProperty("cursor");
        Assert.Equal(2.5, written.GetProperty("size").GetDouble());
        Assert.Equal(1, written.GetProperty("future").GetProperty("a").GetInt32());
    }

    [Fact]
    public void Events_RoundTripShapesAndSampleFields_AndKeepUnknownKeys()
    {
        var events = StudioProjectJson.ReadEvents("""
            {
              "schemaVersion": 1,
              "capture": { "width": 100, "height": 50, "scale": 2, "kind": "display", "cursorInVideo": false, "extra": 7 },
              "cursor": [
                { "t": 0, "x": 0.5, "y": 0.5, "shape": "1", "pressure": 3 },
                { "t": 1, "x": 0.5, "y": 0.5, "shape": "1", "hidden": true },
                { "t": 2, "x": 0.6, "y": 0.5, "shape": 4, "hidden": "yes" }
              ],
              "cursorShapes": [ { "id": "1", "image": "AAAA", "width": 16, "height": 24, "hotX": 1, "hotY": 2, "frames": 1 }, null ]
            }
            """);

        Assert.False(events.Capture.CursorInVideo);
        Assert.Equal("1", events.Cursor[0].Shape);
        Assert.Null(events.Cursor[0].Hidden);
        Assert.True(events.Cursor[1].Hidden);
        Assert.Null(events.Cursor[2].Shape);
        Assert.Null(events.Cursor[2].Hidden);
        var shape = Assert.Single(events.CursorShapes!);
        Assert.Equal(("1", 16.0, 24.0, 1.0, 2.0), (shape.Id, shape.Width, shape.Height, shape.HotX, shape.HotY));

        var root = JsonDocument.Parse(StudioProjectJson.WriteEvents(events)).RootElement;
        Assert.False(root.GetProperty("capture").GetProperty("cursorInVideo").GetBoolean());
        Assert.Equal(7, root.GetProperty("capture").GetProperty("extra").GetInt32());
        var samples = root.GetProperty("cursor").EnumerateArray().ToArray();
        Assert.Equal(3, samples[0].GetProperty("pressure").GetInt32());
        Assert.False(samples[0].TryGetProperty("hidden", out _));
        Assert.True(samples[1].GetProperty("hidden").GetBoolean());
        Assert.False(samples[2].TryGetProperty("shape", out _));
        Assert.Equal(1, root.GetProperty("cursorShapes")[0].GetProperty("frames").GetInt32());
    }

    [Fact]
    public void OldEvents_RoundTripWithoutThePointerFields()
    {
        var events = StudioProjectJson.ReadEvents("""
            { "schemaVersion": 1, "capture": { "width": 100, "height": 50 }, "cursor": [ { "t": 0, "x": 0.5, "y": 0.5 } ] }
            """);
        Assert.Null(events.Capture.CursorInVideo);
        Assert.Null(events.CursorShapes);
        Assert.False(StudioPointer.IsDrawnByStudio(events));

        var root = JsonDocument.Parse(StudioProjectJson.WriteEvents(events)).RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.False(root.GetProperty("capture").TryGetProperty("cursorInVideo", out _));
        Assert.False(root.TryGetProperty("cursorShapes", out _));
        var sample = Assert.Single(root.GetProperty("cursor").EnumerateArray());
        Assert.False(sample.TryGetProperty("shape", out _));
        Assert.False(sample.TryGetProperty("hidden", out _));
    }

    [Fact]
    public void BuildCursorSamples_KeepsAChangeOfShapeOrVisibilityAtTheSamePlace()
    {
        var samples = new[]
        {
            new StudioPointSample(TimeSpan.Zero, 10, 10) { Shape = "1" },
            new StudioPointSample(TimeSpan.FromMilliseconds(100), 10, 10) { Shape = "1" },
            new StudioPointSample(TimeSpan.FromMilliseconds(200), 10, 10) { Shape = "2" },
            new StudioPointSample(TimeSpan.FromMilliseconds(300), 10, 10) { Shape = "2", Hidden = true },
            new StudioPointSample(TimeSpan.FromMilliseconds(400), 10, 10) { Shape = "2", Hidden = true },
            new StudioPointSample(TimeSpan.FromMilliseconds(500), 10, 10) { Shape = "2" },
        };

        var cursor = StudioRecordingBuilder.BuildCursorSamples(samples, 0, 0, 100, 100);

        Assert.Equal([0, 0.2, 0.3, 0.5], cursor.Select(sample => Math.Round(sample.T, 6)));
        Assert.Equal(["1", "2", "2", "2"], cursor.Select(sample => sample.Shape));
        Assert.Equal([null, null, true, null], cursor.Select(sample => sample.Hidden));
    }

    [Fact]
    public void ComposeStraightAlpha_RecoversAlphaAndColour_AndMakesInvertingPixelsBlack()
    {
        // Opaque red; clear; half-transparent white; a pixel that inverts the screen.
        byte[] onBlack = [0, 0, 255, 255, 0, 0, 0, 255, 128, 128, 128, 255, 255, 255, 255, 255];
        byte[] onWhite = [0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0, 0, 0, 255];

        var pixels = StudioCursorImage.ComposeStraightAlpha(onBlack, onWhite);

        Assert.Equal([0, 0, 255, 255], pixels[0..4]);
        Assert.Equal([0, 0, 0, 0], pixels[4..8]);
        Assert.Equal(128, pixels[11]);
        Assert.Equal([255, 255, 255], pixels[8..11]);
        Assert.Equal([0, 0, 0, 255], pixels[12..16]);
    }

    [Fact]
    public void ComposeStraightAlpha_RefusesDrawingsOfDifferentSizes() =>
        Assert.Throws<ArgumentException>(() => StudioCursorImage.ComposeStraightAlpha(new byte[8], new byte[4]));

    [Fact]
    public void PointerState_IsTheSameWhateverOrderTheSamplesComeIn()
    {
        var project = new StudioProject();
        StudioCursorSample[] samples =
        [
            new() { T = 0, X = 0.1, Y = 0.1, Shape = "1" },
            new() { T = 0.5, X = 0.3, Y = 0.2, Shape = "1" },
            new() { T = 0.6, X = 0.35, Y = 0.25, Shape = "1" },
            new() { T = 1, X = 0.6, Y = 0.4, Shape = "1" },
        ];
        StudioCursorShape[] shapes = [new() { Id = "1", Width = 10, Height = 10 }];
        var capture = new StudioCaptureInfo { Width = 100, Height = 100, CursorInVideo = false };
        var sorted = new StudioEvents { Capture = capture, Cursor = samples, CursorShapes = shapes };
        var shuffled = new StudioEvents { Capture = capture, Cursor = [samples[2], samples[0], samples[3], samples[1]], CursorShapes = shapes };

        foreach (var time in new[] { -1, 0.2, 0.55, 0.75, 2 })
        {
            Assert.True(StudioPointer.TryGetState(project, sorted, time, out var a));
            Assert.True(StudioPointer.TryGetState(project, shuffled, time, out var b));
            Assert.Equal(a, b);
        }
    }

    private static string ProjectWithCursor(string cursorJson)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "cursor", "default-smoothing.json");
        var project = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!["project"]!;
        project["overlays"]!["cursor"] = System.Text.Json.Nodes.JsonNode.Parse(cursorJson);
        return project.ToJsonString();
    }

    private static void Compare(string name, string field, double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= Tolerance, $"{name}: {field} is {actual}, expected {expected}.");

    private static StudioPointerSampler Sampler(List<StudioPointSample> kept, Func<int, int, bool>? inside = null, Action? onCapture = null) =>
        new(
            RecordingTimeline.FromOrigin(TimeSpan.Zero),
            () => false,
            (time, x, y) => inside is null || inside(x, y) ? new StudioPointSample(time, x, y) : null,
            kept.Add,
            recordShapes: true,
            scale: 1,
            cursor =>
            {
                onCapture?.Invoke();
                return new StudioCursorShape { Image = "png", Width = 2, Height = 2 };
            });

    [Fact]
    public void Sampler_KeepsTheFirstSampleAndThoseAfterIt()
    {
        var kept = new List<StudioPointSample>();
        var sampler = Sampler(kept);

        sampler.Observe(TimeSpan.Zero, 10, 10, showing: true, cursor: 1);
        sampler.Observe(TimeSpan.FromMilliseconds(5), 20, 20, showing: true, cursor: 1);
        sampler.Observe(TimeSpan.FromMilliseconds(40), 30, 30, showing: true, cursor: 1);

        Assert.Equal([10, 30], kept.Select(sample => sample.X));
        Assert.All(kept, sample => Assert.Equal("1", sample.Shape));
    }

    [Fact]
    public void Sampler_StartingOffTheWindow_HidesThePointerUntilItEnters_AtThePlaceItEnters()
    {
        var kept = new List<StudioPointSample>();
        var sampler = Sampler(kept, inside: (x, _) => x >= 0);

        sampler.Observe(TimeSpan.FromMilliseconds(10), -50, 5, showing: true, cursor: 1);
        sampler.Observe(TimeSpan.FromMilliseconds(500), -40, 5, showing: true, cursor: 1);
        sampler.Observe(TimeSpan.FromSeconds(1), 12, 34, showing: true, cursor: 1);

        Assert.Collection(
            kept,
            hidden =>
            {
                Assert.Equal(TimeSpan.FromMilliseconds(10), hidden.Time);
                Assert.Equal((12, 34), (hidden.X, hidden.Y));
                Assert.True(hidden.Hidden);
            },
            shown =>
            {
                Assert.Equal(TimeSpan.FromSeconds(1), shown.Time);
                Assert.Null(shown.Hidden);
            });
    }

    [Fact]
    public void Sampler_StopsRecordingNewImagesAtTheCap_AndReusesTheLastOne()
    {
        var kept = new List<StudioPointSample>();
        var captures = 0;
        var sampler = Sampler(kept, onCapture: () => captures++);

        for (var i = 0; i < StudioPointerSampler.MaximumShapes + 5; i++)
        {
            sampler.Observe(TimeSpan.FromSeconds(i), i, 0, showing: true, cursor: i + 1);
        }

        Assert.Equal(StudioPointerSampler.MaximumShapes, captures);
        Assert.Equal(StudioPointerSampler.MaximumShapes, sampler.Shapes.Length);
        Assert.Equal(sampler.Shapes[^1].Id, kept[^1].Shape);
    }

    [Fact]
    public void TryDecodePng_RefusesAnImageLargerThanAPointerCanBe()
    {
        var wide = StudioCursorImage.EncodePng(new byte[(StudioCursorImage.MaximumSide + 1) * 4], StudioCursorImage.MaximumSide + 1, 1);
        var largest = StudioCursorImage.EncodePng(new byte[StudioCursorImage.MaximumSide * 4], StudioCursorImage.MaximumSide, 1);

        Assert.False(StudioCursorImage.TryDecodePng(wide, out _, out _, out _));
        Assert.True(StudioCursorImage.TryDecodePng(largest, out _, out var width, out _));
        Assert.Equal(StudioCursorImage.MaximumSide, width);
    }
}
