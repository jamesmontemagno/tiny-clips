using System.Text.Json.Nodes;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using Windows.UI;

namespace TinyClips.Core.Tests;

/// <summary>
/// The shared Studio style fixtures (shared/studio/fixtures/styles), which the Mac tests load too:
/// the portable file, applying a style, and Start from screenshot style.
/// </summary>
public sealed class StudioStyleFixtureTests
{
    public static TheoryData<string> StyleFileCases => CaseNames("style-file");

    public static TheoryData<string> ApplyCases => CaseNames("apply");

    public static TheoryData<string> FromScreenshotCases => CaseNames("from-screenshot");

    [Theory]
    [MemberData(nameof(StyleFileCases))]
    public void StyleFile_MatchesTheSharedFixture(string name)
    {
        var testCase = Case("style-file", name);
        var file = testCase["file"]!.AsObject();
        foreach (var (repeat, target) in new[] { ("nameRepeat", "name"), ("descriptionRepeat", "description") })
        {
            if (file[repeat] is JsonObject repeated)
            {
                file.Remove(repeat);
                file[target] = string.Concat(Enumerable.Repeat((string)repeated["text"]!, (int)repeated["count"]!));
            }
        }

        var expected = testCase["expected"]!.AsObject();
        if (!(bool)expected["valid"]!)
        {
            var error = Assert.Throws<StudioStyleInvalidException>(() => StudioStyleFile.Read(file.ToJsonString()));
            var needle = (string)expected["error"]!;
            Assert.True(
                error.Message.Contains(needle, StringComparison.OrdinalIgnoreCase),
                $"\"{error.Message}\" does not mention \"{needle}\".");
            return;
        }

        var content = StudioStyleFile.Read(file.ToJsonString());
        var text = StudioStyleFile.Write(content.Name, content.Description, content.Style);
        var written = JsonNode.Parse(text)!;
        foreach (var (path, value) in expected["written"]!.AsObject())
        {
            Assert.True(TryFind(written, path, out var actual), $"{name}: {path} is missing from the written file.");
            AssertSame(value, actual, $"{name}: {path}", exactKeys: false);
        }

        foreach (var path in expected["absent"] is JsonArray absent ? absent : new JsonArray())
        {
            Assert.False(TryFind(written, (string)path!, out _), $"{name}: {path} must not be written.");
        }

        Assert.EndsWith("}\n", text);
        Assert.DoesNotContain("\r", text);
        var again = StudioStyleFile.Read(text);
        Assert.Equal(content.Name, again.Name);
        Assert.Equal(content.Description, again.Description);
        Assert.True(content.Style.ContentEquals(again.Style), name);
    }

    [Theory]
    [MemberData(nameof(ApplyCases))]
    public void Apply_MatchesTheSharedFixture(string name)
    {
        var fixture = Load("apply");
        var testCase = Case("apply", name);
        var projectJson = fixture["project"]!.DeepClone().AsObject();
        if (testCase["projectPatch"] is JsonObject patch)
        {
            Merge(projectJson, patch);
        }

        projectJson["id"] = "fixture";
        projectJson["sources"] = JsonNode.Parse("""{"screen":{"width":1920,"height":1080,"duration":10}}""");
        var project = StudioProjectJson.ReadProject(projectJson.ToJsonString());

        var styleJson = (testCase["style"] ?? fixture["style"])!.DeepClone().AsObject();
        styleJson["format"] = StudioStyleFile.FormatName;
        styleJson["version"] = StudioStyleFile.CurrentVersion;
        styleJson["name"] = "Fixture";
        var style = StudioStyleFile.Read(styleJson.ToJsonString()).Style;

        IEnumerable<StudioStyleSection>? sections = testCase["sections"] is JsonArray requested
            ? requested.Select(section => ParseSection((string)section!)).ToArray()
            : null;
        var application = StudioStyleApplier.Apply(project, style, sections);

        var expected = testCase["expected"]!.AsObject();
        Assert.Equal(
            expected["applied"]!.AsArray().Select(section => (string)section!),
            application.Applied.Select(StudioStyleSections.Name));
        Assert.Equal(
            expected["skipped"]!.AsArray().Select(skip => ((string)skip!["section"]!, (string)skip["reason"]!)),
            application.Skipped.Select(skip => (StudioStyleSections.Name(skip.Section), skip.Reason)));

        var result = JsonNode.Parse(StudioProjectJson.WriteProject(application.Project))!;
        foreach (var (path, value) in expected["values"]!.AsObject())
        {
            Assert.True(TryFind(result, path, out var actual), $"{name}: {path} is missing from the project.");
            AssertSame(value, actual, $"{name}: {path}", exactKeys: false);
        }

        foreach (var path in expected["absent"]!.AsArray())
        {
            var found = TryFind(result, (string)path!, out var actual);
            Assert.True(!found || actual is null, $"{name}: {path} must not be in the project.");
        }
    }

    [Theory]
    [MemberData(nameof(FromScreenshotCases))]
    public void FromScreenshot_MatchesTheSharedFixture(string name)
    {
        var testCase = Case("from-screenshot", name);
        var expected = testCase["expected"]!.AsObject();
        var result = StudioStyleFromScreenshot.Map(Swatches(testCase["input"]!.AsObject()));

        var drafted = JsonNode.Parse(StudioStyleFile.Write("Draft", null, result.Style))!.AsObject();
        var builtIn = JsonNode.Parse(StudioStyleFile.Write("Draft", null, new StudioStyle()))!.AsObject();
        var want = Merge(builtIn, expected["set"]!.AsObject());
        foreach (var part in new[] { "canvas", "screen", "camera", "clicks", "captions" })
        {
            AssertSame(want[part], drafted[part], $"{name}: {part}", exactKeys: true);
        }

        Assert.Equal(Keys(expected["exact"]), result.Report.Exact);
        Assert.Equal(Keys(expected["approximate"]), result.Report.Approximate);
        Assert.Equal(Keys(expected["skipped"]), result.Report.Skipped);
        Assert.NotEmpty(result.Report.NotBroughtOver);
    }

    [Fact]
    public void FromScreenshot_ReadsTheSwatchesOfARealScreenshotStyle()
    {
        var look = new ScreenshotLookStyle(
            new ScreenshotLookCanvas(
                LookBackdrop.Gradient,
                Color.FromArgb(255, 0x0B, 0x1F, 0x3A),
                Color.FromArgb(255, 0x1D, 0x4E, 0xD8),
                45,
                48,
                12,
                16,
                new LookFrame(ExportFramePreset.PortraitThreeByFour, ExportHorizontalAlignment.Left, ExportVerticalAlignment.Bottom, false, BackgroundImagePlacement.Fit)),
            ScreenshotLookTools.Default);

        var swatches = StudioStyleFromScreenshot.ReadSwatches(look);
        var result = StudioStyleFromScreenshot.FromScreenshotLook(look);

        Assert.Equal(StudioScreenshotBackdrop.Gradient, swatches.Backdrop);
        Assert.Equal(StudioScreenshotFrame.Portrait3X4, swatches.Frame);
        Assert.Equal(StudioArgb.From(look.Tools.Strokes.Arrow.Ink), swatches.ArrowInk);
        Assert.Equal(StudioCanvasAspect.Portrait3X4, result.Style.Canvas.Aspect);
        Assert.Equal(0.0444, result.Style.Canvas.Padding);
        Assert.Equal(0.0111, result.Style.Screen.CornerRadius);
        Assert.Equal(0.4, result.Style.Screen.Shadow);
        Assert.Equal("#0B1F3A", result.Style.Canvas.Background.Primary);
        Assert.Equal("#1D4ED8", result.Style.Canvas.Background.Secondary);
        Assert.Equal(StudioArgb.From(look.Tools.Strokes.Arrow.Ink).ToRgbHex(), result.Style.Canvas.MarkDefaults!.Arrow!.Fill);
        Assert.Equal(StudioArgb.From(look.Tools.Strokes.Line.Ink).ToRgbHex(), result.Style.Canvas.MarkDefaults!.Line!.Fill);
        Assert.Equal(StudioArgb.From(look.Tools.Pointer.Fill).ToRgbHex(), result.Style.Canvas.MarkDefaults!.Pointer!.Fill);
        Assert.Equal(look.Tools.Pointer.Opacity, result.Style.Canvas.MarkDefaults!.Pointer!.FillOpacity);
        Assert.Contains("arrow", result.Report.Exact);
        Assert.Contains("line", result.Report.Exact);
        Assert.Contains("pointer", result.Report.Exact);
        Assert.DoesNotContain("lines", result.Report.NotBroughtOver);
        Assert.Contains("padding", result.Report.Approximate);
    }

    private static StudioScreenshotSwatches Swatches(JsonObject input) => new()
    {
        Backdrop = Enum.Parse<StudioScreenshotBackdrop>((string)input["backdrop"]!, ignoreCase: true),
        Primary = Argb(input["primary"]),
        Secondary = Argb(input["secondary"]),
        Direction = input["direction"] is { } direction ? (double)direction : null,
        Padding = (double)input["padding"]!,
        Corners = (double)input["corners"]!,
        Shadow = (double)input["shadow"]!,
        Frame = (string)input["frame"]! switch
        {
            "original" => StudioScreenshotFrame.Original,
            "square" => StudioScreenshotFrame.Square,
            "landscape4x3" => StudioScreenshotFrame.Landscape4X3,
            "landscape16x9" => StudioScreenshotFrame.Landscape16X9,
            "portrait3x4" => StudioScreenshotFrame.Portrait3X4,
            "portrait9x16" => StudioScreenshotFrame.Portrait9X16,
            var other => throw new InvalidOperationException(other),
        },
        ArrowInk = Argb(input["arrow"])!.Value,
        LineInk = Argb(input["line"])!.Value,
        Pointer = new StudioScreenshotPointerSwatch(Argb(input["pointer"]!["fill"])!.Value, (double)input["pointer"]!["opacity"]!),
        Shape = new StudioScreenshotShapeSwatch(Argb(input["shape"]!["ink"])!.Value, Argb(input["shape"]!["fill"])!.Value),
        Callout = new StudioScreenshotLabelSwatch(Argb(input["callout"]!["boxFill"])!.Value, Argb(input["callout"]!["text"])!.Value),
        Text = new StudioScreenshotLabelSwatch(Argb(input["text"]!["boxFill"])!.Value, Argb(input["text"]!["text"])!.Value),
    };

    private static StudioArgb? Argb(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        Assert.True(StudioArgb.TryParse((string)node!, out var color), node.ToJsonString());
        return color;
    }

    private static StudioStyleSection ParseSection(string name)
    {
        Assert.True(StudioStyleSections.TryParse(name, out var section), name);
        return section;
    }

    private static string[] Keys(JsonNode? node) => node!.AsArray().Select(key => (string)key!).ToArray();

    private static JsonObject Load(string fixture)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "styles", fixture + ".json");
        return JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    }

    private static JsonObject Case(string fixture, string name) =>
        Load(fixture)["cases"]!.AsArray().Select(node => node!.AsObject()).Single(node => (string)node["name"]! == name);

    private static TheoryData<string> CaseNames(string fixture)
    {
        var data = new TheoryData<string>();
        foreach (var node in Load(fixture)["cases"]!.AsArray())
        {
            data.Add((string)node!["name"]!);
        }

        return data;
    }

    private static bool TryFind(JsonNode? root, string path, out JsonNode? value)
    {
        value = root;
        foreach (var part in path.Split('.'))
        {
            if (value is not JsonObject obj || !obj.TryGetPropertyValue(part, out value))
            {
                value = null;
                return false;
            }
        }

        return true;
    }

    private static JsonObject Merge(JsonObject target, JsonObject patch)
    {
        foreach (var (key, value) in patch)
        {
            if (value is JsonObject patchObject && target[key] is JsonObject targetObject)
            {
                Merge(targetObject, patchObject);
            }
            else
            {
                target[key] = value?.DeepClone();
            }
        }

        return target;
    }

    private static void AssertSame(JsonNode? expected, JsonNode? actual, string path, bool exactKeys)
    {
        switch (expected)
        {
            case null:
                Assert.True(actual is null, $"{path}: expected null but was {actual?.ToJsonString()}.");
                break;
            case JsonObject expectedObject:
                Assert.True(actual is JsonObject, $"{path}: expected an object but was {actual?.ToJsonString() ?? "null"}.");
                var actualObject = actual!.AsObject();
                if (exactKeys)
                {
                    Assert.Equal(expectedObject.Select(pair => pair.Key).Order(), actualObject.Select(pair => pair.Key).Order());
                }

                foreach (var (key, value) in expectedObject)
                {
                    Assert.True(actualObject.TryGetPropertyValue(key, out var child), $"{path}.{key} is missing.");
                    AssertSame(value, child, $"{path}.{key}", exactKeys);
                }

                break;
            case JsonArray expectedArray:
                Assert.True(actual is JsonArray, $"{path}: expected an array.");
                var actualArray = actual!.AsArray();
                Assert.True(expectedArray.Count == actualArray.Count, $"{path}: expected {expectedArray.Count} items but was {actualArray.Count}.");
                for (var i = 0; i < expectedArray.Count; i++)
                {
                    AssertSame(expectedArray[i], actualArray[i], $"{path}[{i}]", exactKeys);
                }

                break;
            default:
                Assert.True(actual is JsonValue, $"{path}: expected {expected.ToJsonString()} but was {actual?.ToJsonString() ?? "null"}.");
                if (expected.GetValueKind() == System.Text.Json.JsonValueKind.Number)
                {
                    Assert.True(
                        actual!.GetValueKind() == System.Text.Json.JsonValueKind.Number && Math.Abs((double)expected - (double)actual) < 1e-9,
                        $"{path}: expected {expected.ToJsonString()} but was {actual.ToJsonString()}.");
                }
                else
                {
                    Assert.True(
                        expected.ToJsonString() == actual!.ToJsonString(),
                        $"{path}: expected {expected.ToJsonString()} but was {actual.ToJsonString()}.");
                }

                break;
        }
    }
}
