using System.Text.Json;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotFixtureTests
{
    private const double Tolerance = 1e-6;

    [Fact]
    public void SharedThoughtCloudFixturesMatchEveryCircularArc()
    {
        var cases = Cases("callout", "cloud.json").ToArray();
        Assert.Equal(6, cases.Length);
        foreach (var (label, testCase) in cases)
        {
            var body = ReadRect(testCase.GetProperty("body"));
            var expected = testCase.GetProperty("arcs").EnumerateArray().ToArray();
            var paths = CalloutGeometry.Contours(body, body.Center, 6, 24, CalloutShape.Thought);
            if (expected.Length == 0) { Assert.Empty(paths); continue; }
            var cloud = Assert.Single(paths);
            Assert.Equal(expected.Length, cloud.Segments.Count);
            AssertPoint(expected[^1].GetProperty("end"), cloud.Start, label);
            foreach (var (item, segment) in expected.Zip(cloud.Segments))
            {
                var arc = Assert.IsType<CalloutArc>(segment.Arc);
                AssertPoint(item.GetProperty("center"), arc.Center, label);
                AssertPoint(item.GetProperty("end"), segment.End, label);
                AssertPoint(item.GetProperty("end"), arc.At(1), label);
                Assert.Equal(arc.RadiusX, arc.RadiusY);
                Assert.InRange(Math.Abs(arc.RadiusX - item.GetProperty("radius").GetDouble()), 0, Tolerance);
                Assert.InRange(Math.Abs(arc.Start - item.GetProperty("start").GetDouble()), 0, Tolerance);
                Assert.InRange(Math.Abs(arc.Sweep - item.GetProperty("sweep").GetDouble()), 0, Tolerance);
            }
        }
    }

    [Fact]
    public void SharedCalloutAttachmentFixturesMatchWindowsImplementation()
    {
        var cases = Cases("callout", "attachment.json").ToArray();
        Assert.NotEmpty(cases);
        foreach (var (label, testCase) in cases)
        {
            var actual = CalloutGeometry.Attachment(
                ReadRect(testCase.GetProperty("body")),
                ReadPoint(testCase.GetProperty("tip")),
                testCase.GetProperty("cornerRadius").GetDouble(),
                testCase.GetProperty("pointerWidth").GetDouble());
            var expected = testCase.GetProperty("expected");
            if (expected.ValueKind == JsonValueKind.Null)
            {
                Assert.Null(actual);
                continue;
            }

            Assert.True(actual.HasValue, label);
            Assert.Equal(expected.GetProperty("edge").GetString(), actual.Value.Edge.ToString().ToLowerInvariant());
            AssertPoint(expected.GetProperty("first"), actual.Value.First, $"{label} first");
            AssertPoint(expected.GetProperty("second"), actual.Value.Second, $"{label} second");
        }
    }

    [Fact]
    public void CalloutAttachmentRejectsNonFiniteGeometry()
    {
        Assert.Null(CalloutGeometry.Attachment(new RectD(0, 0, 100, 100), new PointD(double.NaN, 0), 5, 10));
        Assert.Null(CalloutGeometry.Attachment(new RectD(0, 0, 100, 100), new PointD(0, -10), double.PositiveInfinity, 10));
    }

    [Fact]
    public void MagnifyUsesTheSameSamplingAcrossPlatforms()
    {
        var cases = Cases("magnify", "lens.json").ToArray();
        Assert.NotEmpty(cases);
        foreach (var (_, item) in cases)
        {
            var lens = new MagnifyLens(item.GetProperty("zoom").GetDouble(), item.GetProperty("glassOptics").GetBoolean());
            var (scale, fringe) = lens.Sampling(item.GetProperty("radius").GetSingle());
            Assert.Equal(item.GetProperty("scale").GetDouble(), scale, Tolerance);
            Assert.Equal(item.GetProperty("fringe").GetDouble(), fringe, Tolerance);
        }
    }

    [Fact]
    public void SpotlightMatchesTheSharedBlendAndCoverageFixtures()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "ScreenshotFixtures", "spotlight", "spotlight.json");
        using var document = JsonDocument.Parse(File.ReadAllText(file));
        foreach (var item in document.RootElement.GetProperty("blend").EnumerateArray())
        {
            Assert.True(SpotlightStyle.TryParseColor(item.GetProperty("source").GetString(), out var source));
            Assert.True(SpotlightStyle.TryParseColor(item.GetProperty("tint").GetString(), out var tint));
            var actual = SpotlightGeometry.Blend(source, tint, item.GetProperty("opacity").GetDouble());
            Assert.Equal(item.GetProperty("expected").GetString(), SpotlightStyle.FormatColor(actual));
        }

        var cases = Cases("spotlight", "spotlight.json").ToArray();
        Assert.NotEmpty(cases);
        foreach (var (label, item) in cases)
        {
            var canvas = item.GetProperty("canvas");
            var size = new Windows.Foundation.Size(canvas.GetProperty("width").GetDouble(), canvas.GetProperty("height").GetDouble());
            var image = ReadRect(item.GetProperty("image"));
            var imageRect = new Windows.Foundation.Rect(image.X, image.Y, image.Width, image.Height);
            var opening = ReadRect(item.GetProperty("opening"));
            var openingImagePixels = new Windows.Foundation.Rect(
                opening.X * image.Width, opening.Y * image.Height, opening.Width * image.Width, opening.Height * image.Height);
            var openingPixels = SpotlightGeometry.OpeningInOutput(openingImagePixels, imageRect, 1);
            AssertRect(item.GetProperty("openingPixels"),
                new RectD(openingPixels.X, openingPixels.Y, openingPixels.Width, openingPixels.Height), label);
            Assert.True(SpotlightStyle.TryParseShape(item.GetProperty("shape").GetString(), out var shape));
            var includeBackground = item.GetProperty("includeBackground").GetBoolean();
            foreach (var sample in item.GetProperty("samples").EnumerateArray())
            {
                var point = new Windows.Foundation.Point(sample.GetProperty("x").GetDouble(), sample.GetProperty("y").GetDouble());
                Assert.True(
                    sample.GetProperty("dimmed").GetBoolean() == SpotlightGeometry.IsDimmed(
                        point, size, imageRect, openingPixels, shape, includeBackground),
                    $"{label} sample {point.X},{point.Y}");
            }
        }
    }

    [Fact]
    public void SpotlightDrawsBelowEveryOtherAnnotation()
    {
        EditTool[] tools = [EditTool.Arrow, EditTool.Magnify, EditTool.Spotlight, EditTool.Redact];
        Assert.Equal(
            [EditTool.Spotlight, EditTool.Arrow, EditTool.Magnify, EditTool.Redact],
            SpotlightGeometry.InDrawOrder(tools, tool => tool).ToArray());
    }

    [Fact]
    public void SpotlightTintsNothingWhenItsOpeningIsEmptyOrCroppedAway()
    {
        Assert.True(SpotlightGeometry.IsVisible(new Windows.Foundation.Rect(-20, -20, 40, 40), 100, 80));
        Assert.False(SpotlightGeometry.IsVisible(new Windows.Foundation.Rect(-60, 10, 40, 40), 100, 80));
        Assert.False(SpotlightGeometry.IsVisible(new Windows.Foundation.Rect(100, 10, 40, 40), 100, 80));
        Assert.False(SpotlightGeometry.IsVisible(new Windows.Foundation.Rect(10, 10, 0, 40), 100, 80));
    }

    [Fact]
    public void SpotlightTintWithoutTheBackgroundKeepsTheScreenshotsAlpha()
    {
        var tint = Windows.UI.Color.FromArgb(255, 200, 100, 50);
        Assert.Null(SpotlightGeometry.AlphaMaskedTint([1, 2, 3, 255, 4, 5, 6, 255], tint));

        // BGRA: an opaque pixel, a transparent one and a half-transparent one.
        var layer = SpotlightGeometry.AlphaMaskedTint([1, 2, 3, 255, 0, 0, 0, 0, 10, 10, 10, 128], tint);
        Assert.Equal(new byte[] { 50, 100, 200, 255, 0, 0, 0, 0, 25, 50, 100, 128 }, layer);
    }

    [Fact]
    public void SharedPointerFixturesMatchWindowsImplementation()
    {
        var cases = Cases("pointer", "pointer.json").ToArray();
        Assert.Equal(Enum.GetValues<PointerStyle>().Length, cases.Length);
        foreach (var (label, testCase) in cases)
        {
            var style = Enum.Parse<PointerStyle>(testCase.GetProperty("style").GetString()!, ignoreCase: true);
            AssertPoint(testCase.GetProperty("hotspot"), PointerGeometry.Hotspot(style), $"{label} hotspot");
            var expected = testCase.GetProperty("outline").EnumerateArray().ToArray();
            var actual = PointerGeometry.Outline(style);
            Assert.Equal(expected.Length, actual.Count);
            for (var i = 0; i < expected.Length; i++)
            {
                AssertPoint(expected[i], actual[i], $"{label} point {i}");
            }
            var anchor = PointerGeometry.Hotspot(style);
            var placed = PointerGeometry.Place(new PointD(0, 0), style, 40);
            Assert.Equal(0, placed.X + anchor.X * placed.Width, 6);
            Assert.Equal(0, placed.Y + anchor.Y * placed.Height, 6);
        }
        Assert.Equal(new RectD(30, 20, 40, 40), PointerGeometry.Fit(new RectD(10, 20, 80, 40)));
    }

    [Theory]
    [InlineData(PointerStyle.Arrow, 90, 10.8, 48.4)]
    [InlineData(PointerStyle.Hand, 0, 22.8, 49.2)]
    [InlineData(PointerStyle.Text, -45, 20, 40)]
    public void ResizingPointerKeepsItsVisibleHotspot(PointerStyle style, double rotation, double x, double y)
    {
        var resized = PointerGeometry.ResizeAtHotspot(new RectD(30, 50, 40, 40), style, rotation, 60);
        Assert.Equal(x, resized.X, 6);
        Assert.Equal(y, resized.Y, 6);
        Assert.Equal(60, resized.Width);
        Assert.Equal(60, resized.Height);
    }

    [Fact]
    public void SharedArrowFixturesMatchWindowsImplementation()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "ScreenshotFixtures", "arrow");
        var files = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.json").Where(f => Path.GetFileName(f) != "handle.json").Order().ToArray()
            : [];
        Assert.True(files.Length > 0, $"No screenshot arrow fixtures were copied to {directory}.");

        foreach (var file in files)
        {
            foreach (var (label, testCase) in Cases("arrow", Path.GetFileName(file)))
            {
                var actual = ArrowGeometry.Build(
                    ReadPoint(testCase.GetProperty("start")),
                    ReadPoint(testCase.GetProperty("end")),
                    testCase.GetProperty("width").GetDouble(),
                    new ArrowShapeOptions(
                        testCase.GetProperty("bend").GetDouble(),
                        testCase.GetProperty("startWidthScale").GetDouble(),
                        testCase.GetProperty("endWidthScale").GetDouble(),
                        testCase.GetProperty("headScale").GetDouble()),
                    ParseCap(testCase.GetProperty("startCap").GetString()),
                    ParseJoin(testCase.GetProperty("join").GetString()),
                    testCase.GetProperty("scale").GetDouble());
                var expected = testCase.GetProperty("expected");

                AssertPoint(expected.GetProperty("control"), actual.Control, $"{label} control");
                AssertPoint(expected.GetProperty("handle"), actual.Handle, $"{label} handle");
                var points = expected.GetProperty("points").EnumerateArray().ToArray();
                Assert.True(points.Length == actual.Points.Count, $"{label}: expected {points.Length} points but was {actual.Points.Count}.");
                for (var i = 0; i < points.Length; i++)
                {
                    AssertPoint(points[i], actual.Points[i], $"{label} point {i}");
                }
            }

            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (document.RootElement.TryGetProperty("preset", out var preset))
            {
                var options = new ArrowShapeOptions(
                    preset.GetProperty("bend").GetDouble(),
                    preset.GetProperty("startWidthScale").GetDouble(),
                    preset.GetProperty("endWidthScale").GetDouble(),
                    preset.GetProperty("headScale").GetDouble());
                Assert.Equal(Path.GetFileNameWithoutExtension(file), options.Preset.ToString().ToLowerInvariant());
            }
        }
    }

    [Fact]
    public void SharedArrowHandleFixturesMatchWindowsImplementation()
    {
        foreach (var (label, testCase) in Cases("arrow", "handle.json"))
        {
            var actual = ArrowGeometry.Bend(
                ReadPoint(testCase.GetProperty("start")),
                ReadPoint(testCase.GetProperty("end")),
                ReadPoint(testCase.GetProperty("handle")));
            Assert.True(Math.Abs(testCase.GetProperty("expected").GetDouble() - actual) <= Tolerance, $"{label}: bend was {actual}.");
        }
    }

    [Fact]
    public void SharedLineFixturesMatchWindowsImplementation()
    {
        foreach (var (label, testCase) in Cases("line", "line.json"))
        {
            var actual = LineGeometry.Outline(
                ReadPoint(testCase.GetProperty("start")),
                ReadPoint(testCase.GetProperty("end")),
                testCase.GetProperty("width").GetDouble(),
                ParseCap(testCase.GetProperty("startCap").GetString()),
                ParseCap(testCase.GetProperty("endCap").GetString()),
                testCase.GetProperty("scale").GetDouble());
            var points = testCase.GetProperty("expected").EnumerateArray().ToArray();
            Assert.True(points.Length == actual.Count, $"{label}: expected {points.Length} points but was {actual.Count}.");
            for (var i = 0; i < points.Length; i++)
            {
                AssertPoint(points[i], actual[i], $"{label} point {i}");
            }
        }
    }

    [Fact]
    public void SharedPenFixturesMatchWindowsImplementation()
    {
        foreach (var (label, testCase) in Cases("pen", "pen.json"))
        {
            var actual = PenGeometry.Outline(
                testCase.GetProperty("points").EnumerateArray().Select(ReadPoint).ToArray(),
                testCase.GetProperty("width").GetDouble());
            var points = testCase.GetProperty("expected").EnumerateArray().ToArray();
            Assert.True(points.Length == actual.Count, $"{label}: expected {points.Length} points but was {actual.Count}.");
            for (var i = 0; i < points.Length; i++)
            {
                AssertPoint(points[i], actual[i], $"{label} point {i}");
            }
        }
    }

    private static StrokeCap ParseCap(string? value) => value switch
    {
        "butt" => StrokeCap.Butt,
        "round" => StrokeCap.Round,
        "square" => StrokeCap.Square,
        _ => throw new InvalidOperationException($"Unknown cap {value}."),
    };

    [Fact]
    public void SharedRectangleAlignmentFixturesMatchWindowsImplementation()
    {
        foreach (var (label, testCase) in Cases("alignment", "rectangle.json"))
        {
            var actual = StrokeAlignmentGeometry.RectangleRing(
                ReadRect(testCase.GetProperty("bounds")),
                testCase.GetProperty("width").GetDouble(),
                ParseAlignment(testCase.GetProperty("alignment").GetString()),
                ParseJoin(testCase.GetProperty("join").GetString()));
            var expected = testCase.GetProperty("expected");

            AssertRect(expected.GetProperty("outer"), actual.Outer, $"{label} outer");
            Assert.True(ParseJoin(expected.GetProperty("outerJoin").GetString()) == actual.OuterJoin, $"{label} outerJoin");
            Assert.True(Math.Abs(expected.GetProperty("cornerSize").GetDouble() - actual.CornerSize) <= Tolerance, $"{label} cornerSize");
            AssertRect(expected.GetProperty("inner"), actual.Inner, $"{label} inner");
        }
    }

    [Fact]
    public void SharedEllipseAlignmentFixturesMatchWindowsImplementation()
    {
        foreach (var (label, testCase) in Cases("alignment", "ellipse.json"))
        {
            var actual = StrokeAlignmentGeometry.EllipseCenterline(
                ReadRect(testCase.GetProperty("bounds")),
                testCase.GetProperty("width").GetDouble(),
                ParseAlignment(testCase.GetProperty("alignment").GetString()));
            AssertRect(testCase.GetProperty("expected"), actual, label);
        }
    }

    [Fact]
    public void SharedShapeFixturesMatchWindowsImplementation()
    {
        var cases = Cases("shapes", "shapes.json").ToArray();
        Assert.NotEmpty(cases);
        foreach (var (label, testCase) in cases)
        {
            Assert.True(ShapeGeometry.TryParseSettingId(testCase.GetProperty("kind").GetString(), out var kind), label);
            var bounds = ReadRect(testCase.GetProperty("bounds"));
            var expected = testCase.GetProperty("expected");
            double? Optional(string name) =>
                testCase.TryGetProperty(name, out var value) ? value.GetDouble() : null;
            var options = ShapeOptions.Resolve(Optional("starPoints"), Optional("starInnerRatio"), Optional("polygonSides"));

            Assert.Equal(expected.GetProperty("closed").GetBoolean(), kind.IsClosed());
            Assert.Equal(expected.GetProperty("fillable").GetBoolean(), kind.IsFillable());
            if (expected.TryGetProperty("starPoints", out var points))
            {
                Assert.Equal(points.GetInt32(), options.StarPoints);
                Assert.InRange(Math.Abs(expected.GetProperty("starInnerRatio").GetDouble() - options.StarInnerRatio), 0, Tolerance);
            }
            if (expected.TryGetProperty("polygonSides", out var sides))
            {
                Assert.Equal(sides.GetInt32(), options.PolygonSides);
            }
            if (expected.TryGetProperty("rect", out var rect))
            {
                AssertRect(rect, bounds, label);
                if (expected.TryGetProperty("cornerRadius", out var radius))
                {
                    var actual = ShapeGeometry.ClampCornerRadius(Optional("cornerRadius") ?? 0, bounds.Width, bounds.Height);
                    Assert.InRange(Math.Abs(radius.GetDouble() - actual), 0, Tolerance);
                }
                continue;
            }

            var outline = ShapeGeometry.Outline(kind, bounds, options);
            Assert.Equal(expected.GetProperty("closed").GetBoolean(), outline.IsClosed);
            if (expected.TryGetProperty("subpaths", out var subpaths))
            {
                var expectedPaths = subpaths.EnumerateArray().ToArray();
                Assert.Equal(expectedPaths.Length, outline.Subpaths.Count);
                for (var i = 0; i < expectedPaths.Length; i++)
                {
                    var expectedPoints = expectedPaths[i].EnumerateArray().ToArray();
                    Assert.Equal(expectedPoints.Length, outline.Subpaths[i].Count);
                    for (var j = 0; j < expectedPoints.Length; j++)
                    {
                        AssertPoint(expectedPoints[j], outline.Subpaths[i][j], $"{label} subpath {i} point {j}");
                    }
                }
            }
            else
            {
                AssertPoint(expected.GetProperty("start"), outline.Start, label);
                var curves = expected.GetProperty("curves").EnumerateArray().ToArray();
                Assert.Equal(curves.Length, outline.Curves.Count);
                for (var i = 0; i < curves.Length; i++)
                {
                    AssertPoint(curves[i].GetProperty("control1"), outline.Curves[i].Control1, $"{label} curve {i}");
                    AssertPoint(curves[i].GetProperty("control2"), outline.Curves[i].Control2, $"{label} curve {i}");
                    AssertPoint(curves[i].GetProperty("end"), outline.Curves[i].End, $"{label} curve {i}");
                }
            }
        }
    }

    private static IEnumerable<(string Label, JsonElement Case)> Cases(string folder, string fileName)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "ScreenshotFixtures", folder, fileName);
        Assert.True(File.Exists(file), $"Missing screenshot fixture {file}.");
        using var document = JsonDocument.Parse(File.ReadAllText(file));
        var index = 0;
        foreach (var testCase in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            yield return ($"{fileName} case {index++}", testCase.Clone());
        }
    }

    private static StrokeAlignment ParseAlignment(string? value) => value switch
    {
        "center" => StrokeAlignment.Center,
        "inside" => StrokeAlignment.Inside,
        "outside" => StrokeAlignment.Outside,
        _ => throw new InvalidOperationException($"Unknown alignment {value}."),
    };

    private static StrokeJoin ParseJoin(string? value) => value switch
    {
        "miter" => StrokeJoin.Miter,
        "round" => StrokeJoin.Round,
        "bevel" => StrokeJoin.Bevel,
        _ => throw new InvalidOperationException($"Unknown join {value}."),
    };

    private static RectD ReadRect(JsonElement element) => new(
        element.GetProperty("x").GetDouble(),
        element.GetProperty("y").GetDouble(),
        element.GetProperty("width").GetDouble(),
        element.GetProperty("height").GetDouble());

    private static void AssertRect(JsonElement expected, RectD actual, string label)
    {
        var rect = ReadRect(expected);
        Assert.True(
            Math.Abs(rect.X - actual.X) <= Tolerance
                && Math.Abs(rect.Y - actual.Y) <= Tolerance
                && Math.Abs(rect.Width - actual.Width) <= Tolerance
                && Math.Abs(rect.Height - actual.Height) <= Tolerance,
            $"{label}: expected {rect} but was {actual}.");
    }

    private static PointD ReadPoint(JsonElement element) =>
        new(element.GetProperty("x").GetDouble(), element.GetProperty("y").GetDouble());

    private static void AssertPoint(JsonElement expected, PointD actual, string label)
    {
        var point = ReadPoint(expected);
        Assert.True(
            Math.Abs(point.X - actual.X) <= Tolerance && Math.Abs(point.Y - actual.Y) <= Tolerance,
            $"{label}: expected ({point.X}, {point.Y}) but was ({actual.X}, {actual.Y}).");
    }
}
