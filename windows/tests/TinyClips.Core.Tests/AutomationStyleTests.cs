using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>studio.style.* and screenshot.style.* without a window: palette, request rules, catalogs and apply.</summary>
public sealed class AutomationStyleTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TinyClipsTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();

    private static string Code(Action action) => Assert.Throws<AutomationException>(action).Code;

    [Fact]
    public void GradientPalettePaintsOnlySupportedMarksAndRejectsUnknownPresets()
    {
        var look = ScreenshotStylePalette.Expand(Json("""{"marks":{"style":"berry"}}"""));
        Assert.False(ScreenshotStylePalette.IsCustomized(look));
        Assert.Equal(StrokeGradient.Berry, look.Tools.Strokes.Heart.Gradient);
        Assert.Null(look.Tools.Strokes.Pen.Gradient);
        var mark = new ScreenshotAnnotation { Tool = EditTool.Arrow };
        Assert.True(look.Tools.Restyle(mark, true));
        Assert.False(look.Tools.Restyle(mark, false));
        Assert.Equal(StrokeGradient.Berry, mark.CaptureSnapshot().Gradient);
        Assert.Throws<ScreenshotStylePaletteException>(() => ScreenshotStylePalette.Expand(Json("""{"marks":{"style":"red"}}""")));
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.ValidateMarkDefaults(Json("""{"canvas":{"markDefaults":{"line":{"style":"bad"}}}}"""))));
        foreach (var (type, style) in new[] { ("redact", "lagoon"), ("heart", "other") })
        {
            var input = new JsonArray(new JsonObject { ["type"] = type, ["bounds"] = Json("""{"x":0,"y":0,"width":20,"height":20}"""), ["style"] = style });
            Assert.Equal("invalid_params", Code(() => AutomationAnnotationParser.ValidateStructure(input)));
        }
    }

    // -- Palette ----------------------------------------------------------------------------

    [Fact]
    public void Palette_EmptyObjectMakesTheStarterGradientAndRoundTrips()
    {
        var style = ScreenshotStylePalette.Expand(new JsonObject());
        Assert.Equal(LookBackdrop.Gradient, style.Canvas.Backdrop);
        Assert.Equal(45, style.Canvas.Direction);
        Assert.Equal((52d, 22d, 14d), (style.Canvas.Padding, style.Canvas.Corners, style.Canvas.Shadow));
        Assert.False(ScreenshotStylePalette.IsCustomized(style));
        Assert.Equal(style, ScreenshotStylePalette.Expand(ScreenshotStylePalette.Project(style)));
    }

    [Fact]
    public void Palette_PaintsEveryMarkWhileKeepingToolGeometry()
    {
        var style = ScreenshotStylePalette.Expand(Json("""
            { "canvas": { "backdrop": "solid", "primary": "#102030", "padding": 10, "frame": "square" },
              "marks": { "ink": "#FF0000", "width": 9, "fill": null, "outline": "#00FF00", "outlineWidth": 0, "numeral": "#0000FF",
                         "text": { "foreground": "#111111", "boxFill": "#222222", "boxBorder": null } } }
            """));
        Assert.Equal(LookBackdrop.Solid, style.Canvas.Backdrop);
        Assert.Null(style.Canvas.Secondary);
        Assert.Equal(ExportFramePreset.Square, style.Canvas.Frame.Preset);
        var projected = ScreenshotStylePalette.Project(style);
        Assert.Equal("#FF0000", (string)projected["marks"]!["ink"]!);
        Assert.Equal(9, (double)projected["marks"]!["width"]!);
        Assert.Null(projected["marks"]!["fill"]);
        Assert.Equal("#222222", (string)projected["marks"]!["text"]!["boxFill"]!);
        Assert.Null(projected["marks"]!["text"]!["boxBorder"]);
        Assert.Equal("#102030", (string)projected["canvas"]!["primary"]!);
        Assert.Null(projected["canvas"]!["secondary"]);
        Assert.False(ScreenshotStylePalette.IsCustomized(style));
    }

    [Fact]
    public void Palette_AStyleTunedPerToolIsCustomized()
    {
        var tuned = ScreenshotStylePalette.Starter with
        {
            Tools = ScreenshotStylePalette.Starter.Tools with { Radius = ScreenshotStylePalette.Starter.Tools.Radius + 5 },
        };
        Assert.True(ScreenshotStylePalette.IsCustomized(tuned));
    }

    [Theory]
    [InlineData("""{ "canvas": { "padding": 161 } }""")]
    [InlineData("""{ "canvas": { "direction": 361 } }""")]
    [InlineData("""{ "canvas": { "primary": "#12345" } }""")]
    [InlineData("""{ "canvas": { "primary": "#11223344" } }""")]
    [InlineData("""{ "canvas": { "backdrop": "solid" }, "extra": 1 }""")]
    [InlineData("""{ "canvas": { "backdrop": "solid" } }""")]
    [InlineData("""{ "canvas": { "frame": "wide" } }""")]
    [InlineData("""{ "marks": { "width": 0 } }""")]
    [InlineData("""{ "marks": { "outlineWidth": 21 } }""")]
    [InlineData("""{ "marks": { "ink": "red" } }""")]
    [InlineData("""{ "marks": { "colour": "#112233" } }""")]
    [InlineData("""{ "marks": { "text": { "bold": true } } }""")]
    [InlineData("""{ "marks": { "image": { "imagePath": "logo.png" } } }""")]
    [InlineData("""{ "marks": { "image": { "rotationDegrees": 90 } } }""")]
    [InlineData("""{ "marks": { "image": { "bounds": {} } } }""")]
    [InlineData("""{ "marks": { "image": { "dropShadow": { "opacity": 2 } } } }""")]
    [InlineData("""{ "marks": { "image": { "opacity": -0.1 } } }""")]
    [InlineData("""{ "marks": "none" }""")]
    public void Palette_RejectsInvalidInput(string text)
    {
        Assert.Throws<ScreenshotStylePaletteException>(() => ScreenshotStylePalette.Expand(Json(text)));
    }

    // -- Studio style requests --------------------------------------------------------------

    [Fact]
    public void Save_NeedsExactlyOneSource_AndAValidName()
    {
        Assert.Equal("style", AutomationStudioStyles.SaveSource(Json("""{ "style": {} }""")));
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.SaveSource(Json("{}"))));
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.SaveSource(Json("""{ "style": {}, "projectId": "p" }"""))));
        Assert.Equal("Docs", AutomationStudioStyles.RequiredName(Json("""{ "name": " Docs " }""")));
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.RequiredName(Json("""{ "name": "a\nb" }"""))));
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.RequiredName(Json("{}"))));
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.StyleFromParts("n", Json("""{ "frame": {} }"""))));
    }

    [Fact]
    public void Sections_DefaultToEverythingButFrame_AndRejectUnknownOnes()
    {
        Assert.DoesNotContain(StudioStyleSection.Frame, AutomationStudioStyles.ParseSections(null));
        Assert.Equal([StudioStyleSection.Background, StudioStyleSection.Marks],
            AutomationStudioStyles.ParseSections(JsonNode.Parse("""["marks","background","marks"]""")));
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.ParseSections(JsonNode.Parse("[]"))));
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.ParseSections(JsonNode.Parse("""["border"]"""))));
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.ParseSections(JsonNode.Parse("\"marks\""))));
    }

    [Fact]
    public void StudioCatalog_SaveConflictsWithoutReplace_AndReplaceKeepsTheId()
    {
        var catalog = NewStudioCatalog();
        var style = AutomationStudioStyles.StyleFromParts("Docs", Json("""{ "screen": { "cornerRadius": 0.05 } }"""));
        var (first, replaced) = AutomationStudioStyles.Save(catalog, "Docs", null, style, replace: false);
        Assert.False(replaced);
        Assert.Equal("conflict", Code(() => AutomationStudioStyles.Save(catalog, "docs", null, style, replace: false)));
        var (second, again) = AutomationStudioStyles.Save(catalog, "docs", "More", style, replace: true);
        Assert.True(again);
        Assert.Equal(first.Id, second.Id);
        Assert.Single(catalog.Styles);
        Assert.Equal("not_found", Code(() => AutomationStudioStyles.Get(catalog, Guid.NewGuid().ToString())));

        var file = AutomationStudioStyles.Get(catalog, first.IdText);
        Assert.Equal("tinyclips-studio-style", (string)file["format"]!);
        Assert.Equal(first.IdText, (string)file["styleId"]!);
        Assert.False((bool)file["isDefault"]!);
        Assert.Single(AutomationStudioStyles.List(catalog)["styles"]!.AsArray());
    }

    [Fact]
    public void StudioCatalog_DeleteClearsTheDefaultAndKeepsOtherStyles()
    {
        var settings = new CaptureSettings(new TestSettingsService());
        var catalog = new StudioStyleCatalog(Path.Combine(_directory, "StudioStyles.json"), settings);
        var kept = catalog.Create("Keep", new StudioStyle());
        var doomed = catalog.Create("Doomed", new StudioStyle());
        catalog.SetDefault(doomed.Id);
        Assert.True((bool)AutomationStudioStyles.List(catalog)["styles"]![1]!["isDefault"]!);

        Assert.Equal(doomed.IdText, (string)AutomationStudioStyles.DeleteResult(doomed.IdText)["styleId"]!);
        AutomationStudioStyles.Delete(catalog, doomed.IdText);
        Assert.Null(settings.StudioDefaultStyleId);
        Assert.Equal([kept.IdText], catalog.Styles.Select(style => style.IdText));
        Assert.Equal("not_found", Code(() => AutomationStudioStyles.Delete(catalog, doomed.IdText)));
    }

    // -- Apply ------------------------------------------------------------------------------

    private static StudioStyle Red() => AutomationStudioStyles.StyleFromParts("Red", Json("""
        { "canvas": { "background": { "style": "solid", "primary": "#AA0000", "secondary": null },
                      "markDefaults": { "arrow": { "fill": "#FF0000" } } },
          "screen": { "cornerRadius": 0.07 } }
        """));

    private static StudioProject V1Project(string background = """{ "style": "solid", "primary": "#102030", "secondary": null }""") =>
        StudioProjectJson.ReadProject($$"""
            { "id": "p", "canvas": { "background": {{background}} },
              "sources": { "screen": { "width": 640, "height": 480, "duration": 8 } } }
            """);

    [Fact]
    public void Apply_ToASingleProjectTakesDefaultSections_AndAFrameOnlyOnRequest()
    {
        var project = V1Project();
        var outcome = AutomationStudioStyles.Apply(project, Red(), AutomationStudioStyles.ParseSections(null));
        Assert.Equal("#AA0000", outcome.Project.Canvas.Background.Primary);
        Assert.Equal(0.07, outcome.Project.Screen.CornerRadius);
        Assert.Equal("#FF0000", outcome.Project.Canvas.MarkDefaults!.Arrow!.Fill);
        Assert.DoesNotContain(StudioStyleSection.Frame, outcome.Applied);
        Assert.Contains(StudioStyleSection.Marks, outcome.Applied);
        Assert.Empty(outcome.Skipped);
    }

    [Fact]
    public void Apply_ReportsAnImageBackgroundAsSkipped_AndKeepsIt()
    {
        var project = V1Project("""{ "style": "image", "image": "background.png", "primary": "#336699", "secondary": null }""");
        var outcome = AutomationStudioStyles.Apply(project, Red(), [StudioStyleSection.Background, StudioStyleSection.Screen]);
        Assert.Equal(StudioBackgroundStyle.Image, outcome.Project.Canvas.Background.Style);
        Assert.Equal([new StudioStyleSkip(StudioStyleSection.Background, StudioStyleSkipReasons.Image)], outcome.Skipped);
        Assert.Equal([StudioStyleSection.Screen], outcome.Applied);
    }

    [Fact]
    public void Apply_ThatChangesNothingReturnsTheSameProject()
    {
        var project = V1Project();
        var once = AutomationStudioStyles.Apply(project, Red(), [StudioStyleSection.Screen]);
        var twice = AutomationStudioStyles.Apply(once.Project, Red(), [StudioStyleSection.Screen]);
        Assert.Same(once.Project, twice.Project);
        Assert.Equal([StudioStyleSection.Screen], twice.Applied);
    }

    [Fact]
    public void Apply_ToAMultiClipProjectTakesOnlyTheCanvasSections()
    {
        var project = StudioProjectJson.ReadProject(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "two-clips-native-flat.json")));
        var outcome = AutomationStudioStyles.Apply(project, Red(), AutomationStudioStyles.ParseSections(null));
        Assert.Equal([StudioStyleSection.Background, StudioStyleSection.Marks], outcome.Applied);
        Assert.Equal(
            [StudioStyleSection.Screen, StudioStyleSection.Camera, StudioStyleSection.Clicks, StudioStyleSection.Pointer, StudioStyleSection.Captions],
            outcome.Skipped.Select(skip => skip.Section));
        Assert.All(outcome.Skipped, skip => Assert.Equal(StudioStyleSkipReasons.MultiClip, skip.Reason));
        Assert.Equal("#AA0000", outcome.Project.Canvas.Background.Primary);

        var result = AutomationStudioStyles.ApplyResult(outcome.Project, outcome);
        Assert.Equal("multiClip", (string)result["skipped"]![0]!["reason"]!);
        Assert.Equal(["background", "marks"], result["applied"]!.AsArray().Select(item => (string)item!));
        Assert.NotNull(result["revision"]);
        Assert.NotNull(result["modifiedAt"]);
    }

    [Fact]
    public void CaptureStyle_ReadsTheLookOfAProject()
    {
        var applied = AutomationStudioStyles.Apply(V1Project(), Red(), [StudioStyleSection.Background, StudioStyleSection.Screen]);
        var style = AutomationStudioStyles.CaptureStyle(applied.Project);
        Assert.Equal("#AA0000", style.Canvas.Background.Primary);
        Assert.Equal(0.07, style.Screen.CornerRadius);
    }

    [Fact]
    public void Style_ValuesOutsideTheirRangesAreClamped_FromRequestsAndFromProjects()
    {
        var style = AutomationStudioStyles.StyleFromParts("Wild", Json("""
            { "canvas": { "padding": 3, "background": { "gradientDirectionDegrees": -5 } },
              "camera": { "borderWidth": 1 }, "clicks": { "size": 1, "duration": 7 } }
            """));
        Assert.Equal((0.4, 0d, 0.02), (style.Canvas.Padding, style.Canvas.Background.GradientDirectionDegrees, style.Camera.BorderWidth));
        Assert.Equal((10d, 2d), (style.Clicks.Size, style.Clicks.Duration));

        var project = StudioProjectJson.ReadProject("""
            { "id": "p", "overlays": { "clicks": { "size": 1, "duration": 9 } },
              "sources": { "screen": { "width": 640, "height": 480, "duration": 8 } } }
            """);
        var captured = AutomationStudioStyles.CaptureStyle(project);
        Assert.Equal((10d, 2d), (captured.Clicks.Size, captured.Clicks.Duration));
    }

    [Fact]
    public void Pointer_IsAStylePart_ReadLikeAFileAndCapturedWithoutWhetherItIsShown()
    {
        var style = AutomationStudioStyles.StyleFromParts("Pointer", Json("""
            { "pointer": { "size": 40, "smoothing": 0.25, "hideWhenIdle": true, "clickBounce": true, "clickBounceStyle": "wobble", "clickBounceAmount": 0.6 } }
            """));
        Assert.Equal(
            new StudioStylePointer { Size = 10, Smoothing = 0.25, HideWhenIdle = true, ClickBounce = true, ClickBounceStyle = StudioClickBounceStyle.Pop, ClickBounceAmount = 0.6 },
            style.Pointer);
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.StyleFromParts("n", Json("""{ "pointer": { "clickBounce": "yes" } }"""))));

        var project = StudioProjectJson.ReadProject("""
            { "id": "p", "overlays": { "cursor": { "enabled": false, "size": 2, "idleDelay": 4, "clickBounce": true, "clickBounceStyle": "press" } },
              "sources": { "screen": { "width": 640, "height": 480, "duration": 8 } } }
            """);
        var captured = AutomationStudioStyles.CaptureStyle(project);
        Assert.Equal((2d, 4d, true, StudioClickBounceStyle.Press), (captured.Pointer.Size, captured.Pointer.IdleDelay, captured.Pointer.ClickBounce, captured.Pointer.ClickBounceStyle));

        var outcome = AutomationStudioStyles.Apply(project, style, [StudioStyleSection.Pointer]);
        Assert.Equal([StudioStyleSection.Pointer], outcome.Applied);
        Assert.False(outcome.Project.Overlays.Cursor.Enabled);
        Assert.Equal((10d, StudioClickBounceStyle.Pop, 2d), (outcome.Project.Overlays.Cursor.Size, outcome.Project.Overlays.Cursor.ClickBounceStyle, outcome.Project.Overlays.Cursor.IdleDelay));
        Assert.Equal([StudioStyleSection.Pointer], AutomationStudioStyles.ParseSections(JsonNode.Parse("""["pointer"]""")));
    }

    // -- canvas.markDefaults ----------------------------------------------------------------

    [Theory]
    [InlineData("""{ "canvas": { "markDefaults": { "arrow": { "fill": "red" } } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "text": { "fillOpacity": 1.5 } } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "shape": { "shapeFill": "#12345678" } } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "callout": "#FF0000" } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "line": { "fill": "red" } } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "pointer": { "fill": "#12345678" } } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "pointer": { "fillOpacity": 1.5 } } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "callout": { "calloutShape": "hexagon" } } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "callout": { "calloutShape": 2 } } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": [] } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "fadeIn": 3.5 } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "fadeOut": -0.5 } } }""")]
    [InlineData("""{ "canvas": { "markDefaults": { "fadeIn": "slow" } } }""")]
    public void MarkDefaults_RejectInvalidValues(string patch)
    {
        Assert.Equal("invalid_params", Code(() => AutomationStudioStyles.ValidateMarkDefaults(Json(patch))));
    }

    [Fact]
    public void MarkDefaults_AcceptFadesFromZeroToThreeOrNull_AndAStyleKeepsThem()
    {
        AutomationStudioStyles.ValidateMarkDefaults(Json("""{ "canvas": { "markDefaults": { "fadeIn": 0, "fadeOut": 3 } } }"""));
        AutomationStudioStyles.ValidateMarkDefaults(Json("""{ "canvas": { "markDefaults": { "fadeIn": null, "fadeOut": 0.5 } } }"""));

        var style = AutomationStudioStyles.StyleFromParts("Fades", Json("""{ "canvas": { "markDefaults": { "fadeIn": 0.5, "fadeOut": 0 } } }"""));
        Assert.Equal((0.5, null), (style.Canvas.MarkDefaults!.FadeIn, style.Canvas.MarkDefaults.FadeOut));
    }

    [Fact]
    public void MarkDefaults_AcceptALineAPointerAndEveryCalloutShape()
    {
        foreach (var shape in new[] { "rectangle", "oval", "thought", null })
        {
            AutomationStudioStyles.ValidateMarkDefaults(Json($$"""
                { "canvas": { "markDefaults": { "line": { "fill": "#112233" }, "pointer": { "fill": "#ffffff", "fillOpacity": 0.5 }, "callout": { "calloutShape": {{(shape is null ? "null" : "\"" + shape + "\"")}} } } } }
                """));
        }
    }

    [Fact]
    public void MarkDefaults_AcceptNullsAndUnknownKeys_AndAnEmptyKindClearsIt()
    {
        AutomationStudioStyles.ValidateMarkDefaults(Json("""
            { "canvas": { "markDefaults": { "arrow": { "fill": null, "future": 1 }, "future": {}, "text": { "fillOpacity": 0.5 } } } }
            """));

        var target = Json("""{ "canvas": { "markDefaults": { "arrow": { "fill": "#FF0000" }, "text": { "fill": "#00FF00" } } } }""");
        AutomationStudioStyles.ClearEmptyMarkDefaults(Json("""{ "canvas": { "markDefaults": { "arrow": {} } } }"""), target);
        Assert.Null(target["canvas"]!["markDefaults"]!["arrow"]);
        Assert.NotNull(target["canvas"]!["markDefaults"]!["text"]);
    }

    // -- Screenshot styles ------------------------------------------------------------------

    [Fact]
    public void ScreenshotCatalog_SavesPalettes_ConflictsWithoutReplace_AndRejectsBadInput()
    {
        var catalog = new ScreenshotLookCatalog(Path.Combine(_directory, "ScreenshotLooks.json"));
        var saved = AutomationScreenshotStyles.Save(catalog, Json("""
            { "name": "Docs", "style": { "canvas": { "backdrop": "solid", "primary": "#102030" }, "marks": { "ink": "#FF0000" } } }
            """));
        Assert.False((bool)saved["replaced"]!);
        var id = (string)saved["styleId"]!;

        var request = Json("""
            { "name": "docs", "style": { "marks": { "width": 12,
                "image": { "opacity": 0.5, "cornerRadius": 7, "dropShadow": { "enabled": false, "offsetX": -10, "opacity": 0.75 } } } } }
            """);
        Assert.Equal("conflict", Code(() => AutomationScreenshotStyles.Save(catalog, request)));
        request["replace"] = true;
        var replaced = AutomationScreenshotStyles.Save(catalog, request);
        Assert.True((bool)replaced["replaced"]!);
        Assert.Equal(id, (string)replaced["styleId"]!);

        var read = AutomationScreenshotStyles.Get(catalog, id);
        Assert.Equal("docs", (string)read["name"]!);
        Assert.False((bool)read["customized"]!);
        Assert.Equal(12, (double)read["style"]!["marks"]!["width"]!);
        var image = read["style"]!["marks"]!["image"]!;
        Assert.Equal(7, (double)image["cornerRadius"]!);
        Assert.Equal(.5, (double)image["opacity"]!);
        Assert.False((bool)image["dropShadow"]!["enabled"]!);
        Assert.Equal(-10, (double)image["dropShadow"]!["offsetX"]!);
        Assert.Equal(0.75, (double)image["dropShadow"]!["opacity"]!);
        Assert.Equal(4, (double)image["dropShadow"]!["blur"]!);
        Assert.Equal(catalog.Looks.Single().Style, ScreenshotStylePalette.Expand(read["style"]!.AsObject()));
        Assert.Single(AutomationScreenshotStyles.List(catalog)["styles"]!.AsArray());

        Assert.Equal("invalid_params", Code(() => AutomationScreenshotStyles.Save(catalog, Json("""{ "name": "Custom", "style": {} }"""))));
        Assert.Equal("invalid_params", Code(() => AutomationScreenshotStyles.Save(catalog, Json("""{ "name": "x", "style": { "canvas": { "padding": 999 } } }"""))));
        Assert.Equal("invalid_params", Code(() => AutomationScreenshotStyles.Save(catalog, Json("""{ "name": "x" }"""))));

        Assert.True((bool)AutomationScreenshotStyles.Delete(catalog, id)["deleted"]!);
        Assert.Equal("not_found", Code(() => AutomationScreenshotStyles.Delete(catalog, id)));
    }

    [Fact]
    public void ScreenshotSave_OverACustomizedStyleExplainsWhatReplaceDiscards()
    {
        var catalog = new ScreenshotLookCatalog(Path.Combine(_directory, "ScreenshotLooks.json"));
        var tuned = ScreenshotStylePalette.Starter with
        {
            Tools = ScreenshotStylePalette.Starter.Tools with { Radius = ScreenshotStylePalette.Starter.Tools.Radius + 5 },
        };
        catalog.Create("Tuned", tuned);
        var error = Assert.Throws<AutomationException>(() => AutomationScreenshotStyles.Save(catalog, Json("""{ "name": "Tuned", "style": {} }""")));
        Assert.Equal("conflict", error.Code);
        Assert.Contains("per-tool", error.Message);
        Assert.True((bool)AutomationScreenshotStyles.List(catalog)["styles"]![0]!["customized"]!);
    }

    private StudioStyleCatalog NewStudioCatalog() => new(Path.Combine(_directory, "StudioStyles.json"));

    private sealed class TestSettingsService : ISettingsService
    {
        private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);

        public AppTheme Theme { get; set; }

        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typedValue ? typedValue : defaultValue;

        public void Set<T>(string key, T value) => _values[key] = value is null ? string.Empty : value;
    }
}
