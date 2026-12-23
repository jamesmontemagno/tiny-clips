using System.Runtime.InteropServices;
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

        var largest = StudioProjectJson.ReadProject(ProjectWithCursor("""{ "size": 10 }"""));
        Assert.Equal(10, largest.Overlays.Cursor.Size);
        Assert.Equal(10, JsonDocument.Parse(StudioProjectJson.WriteProject(largest)).RootElement.GetProperty("overlays").GetProperty("cursor").GetProperty("size").GetDouble());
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

    // The pointer's rectangle on a canvas canvasWidth wide, for a recording of captureWidth x
    // captureHeight pixels on a display scaled by displayScale, with a pointer image that is
    // shapeSide points square and has its hotspot at (hotX, hotY). With a click time, the
    // pointer bounces from it.
    private static (StudioFrameRect Rect, StudioPointerState State, StudioFrameRect Screen) DrawnPointer(
        int captureWidth,
        int captureHeight,
        double displayScale,
        double size,
        double shapeSide,
        double hotX = 0,
        double hotY = 0,
        double canvasWidth = 1920,
        double time = 0,
        double? clickAt = null)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "cursor", "size-1000-percent.json");
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
        var projectNode = root["project"]!;
        var eventsNode = root["events"]!;
        projectNode["sources"]!["screen"]!["width"] = captureWidth;
        projectNode["sources"]!["screen"]!["height"] = captureHeight;
        projectNode["overlays"]!["cursor"]!["size"] = size;
        projectNode["overlays"]!["cursor"]!["clickBounce"] = clickAt is not null;
        eventsNode["capture"]!["width"] = captureWidth;
        eventsNode["capture"]!["height"] = captureHeight;
        eventsNode["capture"]!["scale"] = displayScale;
        var shape = eventsNode["cursorShapes"]![0]!;
        shape["width"] = shapeSide;
        shape["height"] = shapeSide;
        shape["hotX"] = hotX;
        shape["hotY"] = hotY;
        if (clickAt is { } click)
        {
            eventsNode["clicks"] = System.Text.Json.Nodes.JsonNode.Parse($"[{{\"t\":{click.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"x\":0.5,\"y\":0.5}}]");
        }

        var project = StudioProjectJson.ReadProject(projectNode.ToJsonString());
        var events = StudioProjectJson.ReadEvents(eventsNode.ToJsonString());
        var frame = StudioLayoutResolver.Resolve(project, events, time, canvasWidth, canvasWidth * captureHeight / captureWidth);
        Assert.True(StudioRenderingMath.TryComputePointerRect(project, events, time, frame.Screen, out var state, out _, out var rect));
        return (rect, state, frame.Screen!.Value.Rect);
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

    // ---- What size the system drew the pointer

    [Theory]
    [InlineData(32, 1, 32)]
    [InlineData(64, 1, 64)]
    [InlineData(64, 2, 128)]
    [InlineData(64, 1.25, 80)]
    [InlineData(48, 1.5, 72)]
    [InlineData(8, 1, 32)]
    [InlineData(1000, 1, 256)]
    [InlineData(64, 0, 64)]
    [InlineData(256, 8, StudioCursorImage.MaximumSide)]
    public void SystemCursorSide_IsThePointerSizeTimesTheDisplayScale(int cursorBaseSize, double scale, int expected) =>
        Assert.Equal(expected, StudioPointerSampler.SystemCursorSide(cursorBaseSize, scale));

    [Fact]
    public void ReadShape_OfAStockPointer_StoresTheSizeWindowsDrawsIt()
    {
        var arrow = LoadCursorW(0, 32512);
        if (arrow == 0)
        {
            return;
        }

        // Accessibility pointer size 3 (CursorBaseSize 64) on a 200% display: 128 pixels, or 64 points.
        var shape = StudioPointerSampler.ReadShape(arrow, isSystemCursor: true, cursorBaseSize: 64, scale: 2);

        Assert.NotNull(shape);
        Assert.Equal(64, Math.Max(shape.Width, shape.Height), 6);
        Assert.InRange(shape.HotX, 0, shape.Width);
        Assert.InRange(shape.HotY, 0, shape.Height);
        Assert.True(StudioCursorImage.TryDecodePng(shape.Image, out var pixels, out var width, out var height));
        Assert.True(width >= 128 && height >= 128, "The image is read at least as large as the pointer is drawn.");
        Assert.Contains(pixels.Chunk(4), pixel => pixel[3] > 0);

        // The default pointer size at 100% is the 32 points it always was.
        var normal = StudioPointerSampler.ReadShape(arrow, isSystemCursor: true, cursorBaseSize: 32, scale: 1);
        Assert.NotNull(normal);
        Assert.Equal(32, Math.Max(normal.Width, normal.Height), 6);
    }

    [Fact]
    public void ReadShape_OfAStockPointer_ReadsTheSchemeFilesOwnArt()
    {
        var arrow = LoadCursorW(0, 32512);
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Cursors", "aero_arrow.cur");
        if (arrow == 0 || !File.Exists(file))
        {
            return;
        }

        var shape = StudioPointerSampler.ReadShape(arrow, isSystemCursor: true, cursorBaseSize: 64, scale: 2, schemeFile: file);

        Assert.NotNull(shape);
        Assert.Equal(64, Math.Max(shape.Width, shape.Height), 6);
        Assert.True(StudioCursorImage.TryDecodePng(shape.Image, out var pixels, out var width, out _));
        Assert.Equal(256, width);

        // The file's art keeps a hard outline: about one visible pixel in eight is part clear.
        // Stretching the handle's 32-pixel colour and mask apart leaves over a third of them soft.
        var visible = pixels.Chunk(4).Count(pixel => pixel[3] > 25);
        var soft = pixels.Chunk(4).Count(pixel => pixel[3] is > 25 and < 230);
        Assert.True(soft < visible * 0.2, $"{soft} of {visible} visible pixels are soft.");
    }

    [Fact]
    public void ReadShape_WhenTheSchemeFileCannotBeRead_StillStoresThePointer()
    {
        var arrow = LoadCursorW(0, 32512);
        if (arrow == 0)
        {
            return;
        }

        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.cur");
        var shape = StudioPointerSampler.ReadShape(arrow, isSystemCursor: true, cursorBaseSize: 64, scale: 2, schemeFile: missing);

        Assert.NotNull(shape);
        Assert.Equal(64, Math.Max(shape.Width, shape.Height), 6);
    }

    [Fact]
    public void ReadShape_OfAnAppsOwnCursor_KeepsItsOwnSize()
    {
        var arrow = LoadCursorW(0, 32512);
        if (arrow == 0)
        {
            return;
        }

        Assert.True(StudioPointerSampler.TryCaptureShape(arrow, 0, out _, out var nativeWidth, out var nativeHeight, out var nativeHotX, out var nativeHotY));
        var shape = StudioPointerSampler.ReadShape(arrow, isSystemCursor: false, cursorBaseSize: 64, scale: 2);

        Assert.NotNull(shape);
        Assert.Equal((nativeWidth / 2d, nativeHeight / 2d, nativeHotX / 2d, nativeHotY / 2d), (shape.Width, shape.Height, shape.HotX, shape.HotY));
    }

    [DllImport("user32.dll")]
    private static extern nint LoadCursorW(nint instance, nint name);

    // ---- How large Studio draws it

    [Theory]
    [InlineData(1920, 1080, 1.0, 32)]
    [InlineData(1920, 1080, 1.0, 64)]
    [InlineData(2560, 1440, 1.0, 32)]
    [InlineData(2560, 1440, 1.0, 64)]
    [InlineData(3840, 2160, 1.0, 32)]
    [InlineData(3840, 2160, 1.0, 64)]
    [InlineData(3840, 2160, 1.5, 32)]
    [InlineData(3840, 2160, 1.5, 64)]
    [InlineData(3840, 2160, 2.0, 64)]
    public void APointerAtOneHundredPercent_IsAsLargeOnTheScreenAsTheRealOne(int width, int height, double displayScale, double pointerPoints)
    {
        var (rect, _, screen) = DrawnPointer(width, height, displayScale, size: 1, shapeSide: pointerPoints);

        // The real pointer was pointerPoints tall on a screen height / displayScale points tall.
        Compare($"{width}x{height} at {displayScale}", "pointer height as a fraction of the screen", pointerPoints / (height / displayScale), rect.Height / screen.Height);
    }

    [Fact]
    public void APointerAtOneThousandPercent_KeepsItsHotspotOnThePoint_AndMayLeaveTheCanvas()
    {
        var (rect, state, screen) = DrawnPointer(1920, 1080, 1, size: 10, shapeSide: 20, hotX: 5, hotY: 3, time: 1);

        Compare("1000%", "width", 200, rect.Width);
        Compare("1000%", "height", 200, rect.Height);
        Compare("1000%", "hotspot x", screen.X + (state.X * screen.Width), rect.X + (5 * 10));
        Compare("1000%", "hotspot y", screen.Y + (state.Y * screen.Height), rect.Y + (3 * 10));
        Assert.True(rect.X + rect.Width > screen.X + screen.Width, "At the edge of the screen the pointer reaches past it.");
    }

    [Fact]
    public void ABounceAtOneThousandPercent_GrowsAroundTheHotspot()
    {
        // The click is at 0 and the bounce is at its largest, 35% more, a tenth of a second after it.
        var (rect, state, screen) = DrawnPointer(1920, 1080, 1, size: 10, shapeSide: 20, hotX: 5, hotY: 3, time: 0.1, clickAt: 0);

        Compare("bounce", "width", 20 * 10 * 1.35, rect.Width);
        Compare("bounce", "hotspot x", screen.X + (state.X * screen.Width), rect.X + (5 * 10 * 1.35));
        Compare("bounce", "hotspot y", screen.Y + (state.Y * screen.Height), rect.Y + (3 * 10 * 1.35));
    }

    [Fact]
    public void ASizeOutsideTheRange_IsDrawnAtTheNearestEnd()
    {
        Compare("size 40", "width", 20 * StudioPointer.LargestSize, DrawnPointer(1920, 1080, 1, size: 40, shapeSide: 20).Rect.Width);
        Compare("size 0.1", "width", 20 * StudioPointer.SmallestSize, DrawnPointer(1920, 1080, 1, size: 0.1, shapeSide: 20).Rect.Width);
    }

    // ---- The click bounce: styles and amount

    [Fact]
    public void ClickBounceStyleAndAmount_AreNotWrittenWhenDefault_AndRoundTripWhenSet()
    {
        var defaults = StudioProjectJson.ReadProject(ProjectWithCursor("""{ "clickBounce": true, "clickBounceStyle": "pop", "clickBounceAmount": 0.35 }"""));
        Assert.Equal(StudioClickBounceStyle.Pop, defaults.Overlays.Cursor.ClickBounceStyle);
        Assert.Null(defaults.Overlays.Cursor.ClickBounceAmount);
        var written = WrittenCursor(defaults);
        Assert.True(written.GetProperty("clickBounce").GetBoolean());
        Assert.False(written.TryGetProperty("clickBounceStyle", out _));
        Assert.False(written.TryGetProperty("clickBounceAmount", out _));

        var custom = StudioProjectJson.ReadProject(ProjectWithCursor("""{ "clickBounce": true, "clickBounceStyle": "spring", "clickBounceAmount": 0.5, "future": 1 }"""));
        Assert.Equal(StudioClickBounceStyle.Spring, custom.Overlays.Cursor.ClickBounceStyle);
        Assert.Equal(0.5, custom.Overlays.Cursor.ResolvedClickBounceAmount);
        written = WrittenCursor(custom);
        Assert.Equal("spring", written.GetProperty("clickBounceStyle").GetString());
        Assert.Equal(0.5, written.GetProperty("clickBounceAmount").GetDouble());
        Assert.Equal(1, written.GetProperty("future").GetInt32());

        var press = StudioProjectJson.ReadProject(ProjectWithCursor("""{ "clickBounceStyle": "press" }"""));
        Assert.Equal("press", WrittenCursor(press).GetProperty("clickBounceStyle").GetString());
    }

    [Theory]
    [InlineData("""{ "clickBounceStyle": "swirl", "clickBounceAmount": "big" }""")]
    [InlineData("""{ "clickBounceStyle": 3, "clickBounceAmount": null }""")]
    [InlineData("""{ "clickBounceStyle": null, "clickBounceAmount": true }""")]
    [InlineData("""{ "clickBounceStyle": "", "clickBounceAmount": [] }""")]
    public void ClickBounceStyleAndAmount_ReadAsTheDefaultWhenUnknownOrNotTheRightType(string cursorJson)
    {
        var cursor = StudioProjectJson.ReadProject(ProjectWithCursor(cursorJson)).Overlays.Cursor;

        Assert.Equal(StudioClickBounceStyle.Pop, cursor.ClickBounceStyle);
        Assert.Null(cursor.ClickBounceAmount);
        Assert.Equal(StudioCursorOverlay.DefaultClickBounceAmount, cursor.ResolvedClickBounceAmount);
        var written = WrittenCursor(StudioProjectJson.ReadProject(ProjectWithCursor(cursorJson)));
        Assert.False(written.TryGetProperty("clickBounceStyle", out _));
        Assert.False(written.TryGetProperty("clickBounceAmount", out _));
    }

    [Theory]
    [InlineData(0.05, 0.1)]
    [InlineData(0.1, 0.1)]
    [InlineData(0.8, 0.8)]
    [InlineData(5, 0.8)]
    [InlineData(-2, 0.1)]
    public void ClickBounceAmount_IsKeptAsStored_AndLimitedWhenUsed(double stored, double used)
    {
        var cursor = StudioProjectJson.ReadProject(ProjectWithCursor($$"""{ "clickBounceAmount": {{stored.ToString(System.Globalization.CultureInfo.InvariantCulture)}} }""")).Overlays.Cursor;

        Assert.Equal(stored, cursor.ClickBounceAmount);
        Assert.Equal(used, cursor.ResolvedClickBounceAmount);
    }

    [Theory]
    [InlineData(StudioClickBounceStyle.Pop, null, 0.1, 1.35)]
    [InlineData(StudioClickBounceStyle.Pop, 0.8, 0.1, 1.8)]
    [InlineData(StudioClickBounceStyle.Pop, 0.8, 0.2, 1.4)]
    [InlineData(StudioClickBounceStyle.Pop, 0.05, 0.1, 1.1)]
    [InlineData(StudioClickBounceStyle.Pop, 5.0, 0.1, 1.8)]
    [InlineData(StudioClickBounceStyle.Press, null, 0.1, 0.65)]
    [InlineData(StudioClickBounceStyle.Press, 0.8, 0.1, 0.2)]
    [InlineData(StudioClickBounceStyle.Press, 0.05, 0.1, 0.9)]
    [InlineData(StudioClickBounceStyle.Spring, null, 0.08, 1.35)]
    [InlineData(StudioClickBounceStyle.Spring, null, 0.28, 0.913691)]
    [InlineData(StudioClickBounceStyle.Spring, 0.8, 0.08, 1.8)]
    public void ClickBounce_FollowsItsStyleAndAmount(StudioClickBounceStyle style, double? amount, double afterClick, double expected) =>
        Compare($"{style} {amount}", $"bounce {afterClick} s after a click", expected, BounceAt(style, amount, 5 + afterClick, 5));

    [Fact]
    public void ClickBounce_IsOneBeforeAfterAndWhenSwitchedOff()
    {
        foreach (var style in Enum.GetValues<StudioClickBounceStyle>())
        {
            Assert.Equal(1, BounceAt(style, null, 4.99, 5));
            Assert.Equal(1, BounceAt(style, null, 5, 5), 12);
            Assert.Equal(1, BounceAt(style, null, style == StudioClickBounceStyle.Spring ? 5.61 : 5.31, 5));
            Assert.Equal(1, BounceAt(style, null, 9, 5));
            Assert.Equal(1, BounceOf(false, style, null, 5.1, [5]));
        }
    }

    [Fact]
    public void ClickBounce_PressOnlyShrinks_AndSpringOvershootsThenDipsBelowOneAndSettles()
    {
        double least = double.MaxValue, most = double.MinValue;
        for (var d = 0.0; d < 0.3; d += 0.005)
        {
            Assert.InRange(BounceAt(StudioClickBounceStyle.Press, null, 5 + d, 5), 0.65 - 1e-9, 1 + 1e-9);
        }

        for (var d = 0.0; d < 0.6; d += 0.005)
        {
            var bounce = BounceAt(StudioClickBounceStyle.Spring, null, 5 + d, 5);
            least = Math.Min(least, bounce);
            most = Math.Max(most, bounce);
        }

        Assert.True(most > 1.34 && most <= 1.35 + 1e-9, $"The spring peaks at {most}.");
        Assert.True(least < 0.95 && least > 0.85, $"The spring dips to {least}.");
        Assert.InRange(BounceAt(StudioClickBounceStyle.Spring, null, 5.59, 5), 0.98, 1.02);
    }

    [Fact]
    public void ClickBounce_OfOverlappingClicksUsesTheStrongestOne_AndSpringTheLargestSwing()
    {
        // The pop of the second click (0.1 s after it) is at its largest and the first one's (0.2 s after it) is half of that.
        Compare("pop", "overlap", 1.35, BounceAt(StudioClickBounceStyle.Pop, null, 5.1, 4.9, 5));
        // The spring of the first click has all but died away at 0.38 s, so the second one rules.
        Compare("spring", "overlap", BounceAt(StudioClickBounceStyle.Spring, null, 5.08, 5), BounceAt(StudioClickBounceStyle.Spring, null, 5.08, 4.7, 5));
        // A dip is a larger swing than the start of a click that has only just happened.
        Compare("spring", "dip", BounceAt(StudioClickBounceStyle.Spring, null, 5.28, 5), BounceAt(StudioClickBounceStyle.Spring, null, 5.28, 5, 5.27));
    }

    private static System.Text.Json.JsonElement WrittenCursor(StudioProject project) =>
        System.Text.Json.JsonDocument.Parse(StudioProjectJson.WriteProject(project)).RootElement.GetProperty("overlays").GetProperty("cursor");

    private static double BounceAt(StudioClickBounceStyle style, double? amount, double time, params double[] clicks) =>
        BounceOf(true, style, amount, time, clicks);

    private static double BounceOf(bool clickBounce, StudioClickBounceStyle style, double? amount, double time, double[] clicks)
    {
        var project = new StudioProject
        {
            Overlays = new StudioOverlays
            {
                Cursor = new StudioCursorOverlay { ClickBounce = clickBounce, ClickBounceStyle = style, ClickBounceAmount = amount, Smoothing = 0 },
            },
        };
        var events = new StudioEvents
        {
            Capture = new StudioCaptureInfo { Width = 100, Height = 100, CursorInVideo = false },
            Cursor = [new StudioCursorSample { T = 0, X = 0.5, Y = 0.5, Shape = "1" }],
            Clicks = clicks.Select(t => new StudioClickEvent { T = t, X = 0.5, Y = 0.5 }).ToArray(),
            CursorShapes = [new StudioCursorShape { Id = "1", Width = 10, Height = 10 }],
        };
        Assert.True(StudioPointer.TryGetState(project, events, time, out var state));
        return state.BounceScale;
    }

    // ---- The size slider

    [Fact]
    public void PointerSizeScale_RunsFromAQuarterToTenTimes_With100PercentOnAStopOfItsOwn()
    {
        Assert.Equal(0.25, StudioPointerSizeScale.FromPosition(0));
        Assert.Equal(1, StudioPointerSizeScale.FromPosition(StudioPointerSizeScale.DefaultPosition));
        Assert.Equal(2, StudioPointerSizeScale.FromPosition(35));
        Assert.Equal(2.25, StudioPointerSizeScale.FromPosition(36));
        Assert.Equal(10, StudioPointerSizeScale.FromPosition(StudioPointerSizeScale.LastPosition));
        Assert.Equal(StudioPointer.SmallestSize, StudioPointerSizeScale.FromPosition(-5));
        Assert.Equal(StudioPointer.LargestSize, StudioPointerSizeScale.FromPosition(1000));
        Assert.Equal(1, StudioPointerSizeScale.FromPosition(double.NaN));
    }

    [Fact]
    public void PointerSizeScale_EveryStopRoundTrips_AndStaysInsideWhatAProjectStores()
    {
        var previous = 0d;
        for (var position = 0; position <= StudioPointerSizeScale.LastPosition; position++)
        {
            var size = StudioPointerSizeScale.FromPosition(position);
            Assert.Equal(position, StudioPointerSizeScale.ToPosition(size));
            Assert.InRange(size, StudioPointer.SmallestSize, StudioPointer.LargestSize);
            Assert.True(size > previous, $"Position {position} is not larger than the one before.");
            previous = size;
        }
    }

    [Theory]
    [InlineData(0.1, 0)]
    [InlineData(0.99, 15)]
    [InlineData(1.02, 15)]
    [InlineData(2.1, 35)]
    [InlineData(2.9, 39)]
    [InlineData(3, 39)]
    [InlineData(40, StudioPointerSizeScale.LastPosition)]
    [InlineData(double.NaN, StudioPointerSizeScale.DefaultPosition)]
    public void PointerSizeScale_ShowsASizeBetweenStopsAtTheNearestOne(double size, int position) =>
        Assert.Equal(position, StudioPointerSizeScale.ToPosition(size));

    [Theory]
    [InlineData(1, "100%")]
    [InlineData(10, "1000%")]
    [InlineData(0.25, "25%")]
    [InlineData(1.375, "137.5%")]
    [InlineData(40, "1000%")]
    [InlineData(0.1, "25%")]
    public void PointerSizeScale_NamesTheSizeExactly(double size, string text) =>
        Assert.Equal(text, StudioPointerSizeScale.Format(size, System.Globalization.CultureInfo.InvariantCulture));
}
