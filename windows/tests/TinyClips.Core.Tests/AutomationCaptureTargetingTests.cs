using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class AutomationCaptureTargetingTests
{
    private static JsonObject Params(string json) => JsonNode.Parse(json)!.AsObject();

    private static void AssertInvalid(Action action)
    {
        var ex = Assert.Throws<AutomationException>(action);
        Assert.Equal(AutomationErrorCodes.InvalidParams, ex.Code);
    }

    // -- Registry ----------------------------------------------------------------------------

    [Fact]
    public void Registry_IdsAreStableOpaqueAndTyped()
    {
        var registry = new AutomationCaptureTargetRegistry();
        var display = registry.GetDisplayId(0x1234);
        var window = registry.GetWindowId(0x1234);

        Assert.StartsWith(AutomationCaptureTargetRegistry.DisplayPrefix, display);
        Assert.StartsWith(AutomationCaptureTargetRegistry.WindowPrefix, window);
        Assert.DoesNotContain("1234", display, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(display, registry.GetDisplayId(0x1234));
        Assert.NotEqual(display, registry.GetDisplayId(0x5678));

        Assert.True(registry.TryResolveDisplay(display, out var handle));
        Assert.Equal((nint)0x1234, handle);
        Assert.True(registry.TryResolveWindow(window, out handle));
        Assert.Equal((nint)0x1234, handle);
    }

    [Fact]
    public void Registry_RejectsUnknownAndCrossKindIds()
    {
        var registry = new AutomationCaptureTargetRegistry();
        var display = registry.GetDisplayId(7);
        var window = registry.GetWindowId(8);

        Assert.False(registry.TryResolveWindow(display, out _));
        Assert.False(registry.TryResolveDisplay(window, out _));
        Assert.False(registry.TryResolveDisplay("display-000000000000", out _));
        Assert.False(registry.TryResolveDisplay("", out _));
        Assert.False(new AutomationCaptureTargetRegistry().TryResolveDisplay(display, out _));
    }

    // -- Contract ----------------------------------------------------------------------------

    [Fact]
    public void Contract_DefinesTargetingCommandsWithNestedSchemas()
    {
        var contract = AutomationContract.Default;
        Assert.True(contract.TryGetCommand("capture.targets", out var targets));
        Assert.Equal("capture", targets.Scope);
        Assert.True(contract.TryGetCommand("editor.annotate", out var annotate));
        Assert.Equal("edit", annotate.Scope);
        Assert.True(annotate.Parameters["path"].Required);
        Assert.Equal("array", annotate.Parameters["annotations"].Type);
        Assert.True(contract.TryGetCommand("capture.screenshot", out var screenshot));
        Assert.Equal("object", screenshot.Parameters["region"].Type);
        Assert.False(screenshot.Parameters["region"].Required);

        Assert.True(AutomationHost.TryValidateParams(screenshot, Params("""{"mode":"region","displayId":"d","region":{"x":0,"y":0,"width":1,"height":1}}"""), out _, out _));
        Assert.False(AutomationHost.TryValidateParams(screenshot, Params("""{"region":[0,0,1,1]}"""), out _, out _));
        Assert.False(AutomationHost.TryValidateParams(annotate, Params("""{"path":"a.png","annotations":{}}"""), out _, out _));
    }

    // -- Capture request ---------------------------------------------------------------------

    [Fact]
    public void Request_ParsesEachMode()
    {
        var screen = AutomationCaptureRequest.Parse(Params("""{"mode":"screen"}"""));
        Assert.Equal(AutomationCaptureMode.Screen, screen.Mode);
        Assert.Null(screen.DisplayId);

        Assert.Equal(AutomationCaptureMode.Screen, AutomationCaptureRequest.Parse(new JsonObject()).Mode);

        var region = AutomationCaptureRequest.Parse(Params(
            """{"mode":"region","displayId":"display-a","region":{"x":0,"y":10,"width":20,"height":30}}"""));
        Assert.Equal(AutomationCaptureMode.Region, region.Mode);
        Assert.Equal("display-a", region.DisplayId);
        Assert.Equal(new PixelRect(0, 10, 20, 30), region.Region);

        var window = AutomationCaptureRequest.Parse(Params("""{"mode":"window","windowId":"window-a"}"""));
        Assert.Equal("window-a", window.WindowId);
        var windowArea = AutomationCaptureRequest.Parse(Params("""{"mode":"windowArea","windowId":"window-b"}"""));
        Assert.Equal(AutomationCaptureMode.WindowArea, windowArea.Mode);
        Assert.Equal("window-b", windowArea.WindowId);
    }

    [Theory]
    [InlineData("""{"mode":"window"}""")]
    [InlineData("""{"mode":"window","windowId":"w","region":{"x":0,"y":0,"width":1,"height":1}}""")]
    [InlineData("""{"mode":"window","windowId":"w","displayId":"d"}""")]
    [InlineData("""{"mode":"windowArea","windowId":"w","region":{"x":0,"y":0,"width":1,"height":1}}""")]
    [InlineData("""{"mode":"windowArea","windowId":"w","displayId":"d"}""")]
    [InlineData("""{"mode":"windowArea"}""")]
    [InlineData("""{"mode":"region","region":{"x":0,"y":0,"width":1,"height":1}}""")]
    [InlineData("""{"mode":"region","displayId":"d"}""")]
    [InlineData("""{"mode":"region","displayId":"d","windowId":"w","region":{"x":0,"y":0,"width":1,"height":1}}""")]
    [InlineData("""{"mode":"region","displayId":"d","region":{"x":-1,"y":0,"width":1,"height":1}}""")]
    [InlineData("""{"mode":"region","displayId":"d","region":{"x":0,"y":0,"width":0,"height":1}}""")]
    [InlineData("""{"mode":"region","displayId":"d","region":{"x":0.5,"y":0,"width":1,"height":1}}""")]
    [InlineData("""{"mode":"region","displayId":"d","region":{"x":0,"y":0,"width":1}}""")]
    [InlineData("""{"mode":"region","displayId":"d","region":{"x":0,"y":0,"width":1,"height":1,"z":1}}""")]
    [InlineData("""{"mode":"region","displayId":"d","region":[0,0,1,1]}""")]
    [InlineData("""{"mode":"region","displayId":"d","region":{"x":"0","y":0,"width":1,"height":1}}""")]
    [InlineData("""{"mode":"screen","windowId":"w"}""")]
    [InlineData("""{"mode":"screen","region":{"x":0,"y":0,"width":1,"height":1}}""")]
    [InlineData("""{"mode":"scrolling"}""")]
    [InlineData("""{"mode":"screen","displayId":""}""")]
    public void Request_RejectsMissingOrMalformedTargets(string json) =>
        AssertInvalid(() => AutomationCaptureRequest.Parse(Params(json)));

    [Fact]
    public void Region_MustFitDisplay()
    {
        AutomationCaptureRequest.EnsureRegionFits(new PixelRect(0, 0, 1920, 1080), 1920, 1080);
        AutomationCaptureRequest.EnsureRegionFits(new PixelRect(1919, 1079, 1, 1), 1920, 1080);
        AssertInvalid(() => AutomationCaptureRequest.EnsureRegionFits(new PixelRect(1, 0, 1920, 1080), 1920, 1080));
        AssertInvalid(() => AutomationCaptureRequest.EnsureRegionFits(new PixelRect(0, 1000, 10, 81), 1920, 1080));
        AssertInvalid(() => AutomationCaptureRequest.EnsureRegionFits(new PixelRect(int.MaxValue, 0, 1, 1), 1920, 1080));
    }

    // -- Annotations -------------------------------------------------------------------------

    private static IReadOnlyList<ScreenshotAnnotation> Parse(string json, int width = 200, int height = 100) =>
        AutomationAnnotationParser.Parse(JsonNode.Parse(json), width, height);

    [Fact]
    public void ImageOverlaysShareOnlyAuthorizedPixelsAndRetainIndependentAppearance()
    {
        var folder = Directory.CreateTempSubdirectory("automation-images-");
        try
        {
            using var bitmap = new SkiaSharp.SKBitmap(3, 2);
            bitmap.Erase(SkiaSharp.SKColors.Red);
            using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            var bytes = data.ToArray();
            var path = Path.Combine(folder.FullName, "logo.png");
            File.WriteAllBytes(path, bytes);
            var items = JsonNode.Parse("""
                [{"type":"image","bounds":{"x":5,"y":6,"width":20,"height":10},"rotationDegrees":-90,
                  "opacity":0.6,"cornerRadius":5,"dropShadow":{"enabled":true,"offsetX":-8}},
                 {"type":"image","bounds":{"x":0,"y":0,"width":15,"height":35}}]
                """)!.AsArray();
            foreach (var item in items) item!["imagePath"] = path;
            IReadOnlyList<ScreenshotAnnotation> Read(string[] folders, string[] recent) =>
                AutomationAnnotationParser.ParseWithImages(items, 200, 100, folders, recent, 4096, TestContext.Current.CancellationToken);

            Assert.Equal(AutomationErrorCodes.NotFound, Assert.Throws<AutomationException>(() => Read([], [])).Code);
            var marks = Read([folder.FullName], []);
            Assert.Equal(EditTool.Image, marks[0].Tool);
            Assert.Equal(-90, marks[0].Rotation);
            Assert.Equal(5, marks[0].ImageAppearance.CornerRadius);
            Assert.Equal(.6, marks[0].ImageAppearance.Opacity);
            Assert.Equal(new ScreenshotImageShadow(Enabled: true, OffsetX: -8), marks[0].ImageAppearance.DropShadow);
            Assert.Equal(new ScreenshotImageAppearance(), marks[1].ImageAppearance);
            var pixels = Assert.IsType<ScreenshotBackgroundPixels>(marks[0].CaptureSnapshot().ImagePixels);
            Assert.Equal((3, 2), (pixels.Width, pixels.Height));
            Assert.Same(pixels, marks[1].ImagePixels);
            Assert.NotNull(Read([], [path])[0].ImagePixels);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            File.WriteAllBytes(path, bytes[..^12]);
            AssertInvalid(() => Read([folder.FullName], []));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"imagePath":" "}""")]
    [InlineData("""{"rotationDegrees":181}""")]
    [InlineData("""{"cornerRadius":101}""")]
    [InlineData("""{"type":"pointer"}""")]
    [InlineData("""{"shadow":true}""")]
    [InlineData("""{"opacity":1.1}""")]
    [InlineData("""{"dropShadow":{"enabled":1}}""")]
    [InlineData("""{"dropShadow":{"offsetY":-101}}""")]
    [InlineData("""{"dropShadow":{"opacity":null}}""")]
    [InlineData("""{"dropShadow":{"color":"#FF0000"}}""")]
    [InlineData("""{"bounds":{"x":1,"y":1,"width":0,"height":2}}""")]
    [InlineData("""{"bounds":{"x":1,"y":1,"width":200,"height":2}}""")]
    public void ImageOverlaysRejectInvalidGeometryAndMismatchedFields(string changes)
    {
        var item = Params("""{"type":"image","bounds":{"x":1,"y":1,"width":10,"height":10}}""");
        var items = new JsonArray(item);
        AssertInvalid(() => AutomationAnnotationParser.ValidateStructure(items));
        item["imagePath"] = "logo.png";
        foreach (var (key, value) in Params(changes)) item[key] = value?.DeepClone();
        AssertInvalid(() => AutomationAnnotationParser.Parse(items, 200, 100));
    }

    [Fact]
    public void Annotations_MapEveryToolType()
    {
        var parsed = Parse("""
            [
              {"type":"rectangle","bounds":{"x":1,"y":2,"width":30,"height":20},"color":"#00FF00","fillColor":"#80000000","lineWidth":3},
              {"type":"ellipse","bounds":{"x":0,"y":0,"width":10,"height":10}},
              {"type":"arrow","bounds":{"x":10,"y":10,"width":40,"height":20}},
              {"type":"line","bounds":{"x":0,"y":0,"width":0,"height":0},"points":[{"x":5,"y":5},{"x":50,"y":60}]},
              {"type":"pen","bounds":{"x":0,"y":0,"width":20,"height":20},"points":[{"x":0,"y":0},{"x":10,"y":10},{"x":20,"y":5}]},
              {"type":"text","bounds":{"x":5,"y":5,"width":0,"height":0},"text":"Hello","textColor":"#FFFFFF","fillColor":"#FF000000","fontSize":40},
              {"type":"number","bounds":{"x":0,"y":0,"width":40,"height":20}},
              {"type":"number","bounds":{"x":50,"y":0,"width":20,"height":20},"text":"7"},
              {"type":"number","bounds":{"x":80,"y":0,"width":20,"height":20}},
              {"type":"emoji","bounds":{"x":100,"y":10,"width":32,"height":32},"emoji":"🎉"},
              {"type":"redact","bounds":{"x":0,"y":50,"width":100,"height":20},"redactionLevel":"heavy","redactionStyle":"pixelate"}
            ]
            """);

        Assert.Equal(11, parsed.Count);
        Assert.Equal(
            new[] { EditTool.Rectangle, EditTool.Ellipse, EditTool.Arrow, EditTool.Line, EditTool.Pen, EditTool.Text,
                EditTool.Counter, EditTool.Counter, EditTool.Counter, EditTool.Emoji, EditTool.Redact },
            parsed.Select(a => a.Tool));

        var rectangle = parsed[0];
        Assert.Equal(Windows.UI.Color.FromArgb(255, 0, 255, 0), rectangle.Color);
        Assert.Equal(Windows.UI.Color.FromArgb(0x80, 0, 0, 0), rectangle.FillColor);
        Assert.Equal(3, rectangle.Thickness);
        Assert.Equal(AutomationAnnotationParser.DefaultColor, parsed[1].Color);
        Assert.Equal(AutomationAnnotationParser.DefaultLineWidth, parsed[1].Thickness);

        Assert.Equal(new[] { new System.Numerics.Vector2(10, 10), new System.Numerics.Vector2(50, 30) }, parsed[2].Points);
        Assert.Equal(new[] { new System.Numerics.Vector2(5, 5), new System.Numerics.Vector2(50, 60) }, parsed[3].Points);
        Assert.Equal(3, parsed[4].Points.Count);

        var text = parsed[5];
        Assert.Equal("Hello", text.Text);
        Assert.Equal(40, text.FontSize);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 255, 255, 255), text.Color);
        Assert.Equal(TextBoxPreset.Custom, text.TextBoxStyle.Preset);

        Assert.Equal(1, parsed[6].Number);
        Assert.Equal(new Windows.Foundation.Rect(10, 0, 20, 20), parsed[6].Bounds);
        Assert.Equal(7, parsed[7].Number);
        Assert.Equal(8, parsed[8].Number);
        Assert.Equal("🎉", parsed[9].Text);
        Assert.Equal(RedactionLevel.Heavy, parsed[10].Redaction);
        Assert.Equal(RedactionStyle.Pixelate, parsed[10].RedactStyle);
    }

    [Fact]
    public void Annotations_MapShapeTypesAndClampTheirOptions()
    {
        var parsed = Parse("""
            [
              {"type":"star","bounds":{"x":0,"y":0,"width":40,"height":40},"starPoints":20,"starInnerRatio":0.05,"fillColor":"#FF00FF00"},
              {"type":"polygon","bounds":{"x":0,"y":0,"width":40,"height":40},"polygonSides":8.4},
              {"type":"triangle","bounds":{"x":0,"y":0,"width":40,"height":40}},
              {"type":"diamond","bounds":{"x":0,"y":0,"width":40,"height":40}},
              {"type":"heart","bounds":{"x":0,"y":0,"width":40,"height":40}},
              {"type":"checkmark","bounds":{"x":0,"y":0,"width":40,"height":40},"fillColor":"#FF00FF00"},
              {"type":"xmark","bounds":{"x":0,"y":0,"width":40,"height":40}},
              {"type":"rectangle","bounds":{"x":0,"y":0,"width":40,"height":20},"cornerRadius":500},
              {"type":"star","bounds":{"x":0,"y":0,"width":40,"height":40},"starPoints":4.5}
            ]
            """);

        Assert.All(parsed.Take(7), a => Assert.Equal(EditTool.Shape, a.Tool));
        Assert.Equal(
            new[] { ShapeKind.Star, ShapeKind.Polygon, ShapeKind.Triangle, ShapeKind.Diamond, ShapeKind.Heart, ShapeKind.Checkmark, ShapeKind.XMark },
            parsed.Take(7).Select(a => a.Shape));
        Assert.Equal(12, parsed[0].ShapeOptions.StarPoints);
        Assert.Equal(0.2, parsed[0].ShapeOptions.StarInnerRatio);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 0, 255, 0), parsed[0].FillColor);
        Assert.Equal(8, parsed[1].ShapeOptions.PolygonSides);
        Assert.Equal(0, parsed[5].FillColor.A);
        Assert.Equal(10, parsed[7].CornerRadius);
        Assert.Equal(5, parsed[8].ShapeOptions.StarPoints);
    }

    [Theory]
    [InlineData("""[{"type":"polygon","bounds":{"x":0,"y":0,"width":40,"height":40},"starPoints":5}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":40,"height":40},"starInnerRatio":0.5}]""")]
    [InlineData("""[{"type":"star","bounds":{"x":0,"y":0,"width":40,"height":40},"polygonSides":6}]""")]
    [InlineData("""[{"type":"ellipse","bounds":{"x":0,"y":0,"width":40,"height":40},"cornerRadius":4}]""")]
    [InlineData("""[{"type":"heart","bounds":{"x":0,"y":0,"width":40,"height":40},"cornerRadius":4}]""")]
    [InlineData("""[{"type":"star","bounds":{"x":0,"y":0,"width":40,"height":40},"starPoints":"5"}]""")]
    [InlineData("""[{"type":"triangle","bounds":{"x":0,"y":0,"width":0,"height":40}}]""")]
    [InlineData("""[{"type":"hexagon","bounds":{"x":0,"y":0,"width":40,"height":40}}]""")]
    public void Annotations_RejectMisplacedShapeOptions(string json) =>
        AssertInvalid(() => Parse(json));

    [Fact]
    public void Annotations_MapMagnifyInSourcePixels()
    {
        var parsed = Parse("""
            [
              {"type":"magnify","bounds":{"x":10,"y":20,"width":40,"height":40}},
              {"type":"magnify","bounds":{"x":50,"y":20,"width":40,"height":40},"zoom":3.5,"glassOptics":false}
            ]
            """);
        Assert.Equal(EditTool.Magnify, parsed[0].Tool);
        Assert.Equal(new Windows.Foundation.Rect(10, 20, 40, 40), parsed[0].Bounds);
        Assert.Equal(MagnifyLens.Default, parsed[0].Lens);
        Assert.Equal(new MagnifyLens(3.5, false), parsed[1].CaptureSnapshot().Lens);
    }

    [Fact]
    public void Annotations_MapSpotlightWithDefaultsAndOverrides()
    {
        var plain = Assert.Single(Parse("""[{"type":"spotlight","bounds":{"x":10,"y":20,"width":40,"height":30}}]"""));
        Assert.Equal(EditTool.Spotlight, plain.Tool);
        Assert.Equal(new Windows.Foundation.Rect(10, 20, 40, 30), plain.Bounds);
        Assert.Equal(SpotlightStyle.Default, plain.Spotlight);

        var styled = Assert.Single(Parse("""
            [{"type":"spotlight","bounds":{"x":10,"y":20,"width":40,"height":30},"spotlightShape":"ellipse",
              "spotlightColor":"#1a2B3c","spotlightOpacity":0.25,"spotlightIncludeBackground":false}]
            """));
        Assert.Equal(
            new SpotlightStyle(SpotlightShape.Ellipse, Windows.UI.Color.FromArgb(255, 0x1A, 0x2B, 0x3C), 0.25, false),
            styled.Spotlight);
    }

    [Theory]
    [InlineData("""[{"type":"spotlight","bounds":{"x":0,"y":0,"width":10,"height":10}},{"type":"spotlight","bounds":{"x":20,"y":0,"width":10,"height":10}}]""")]
    [InlineData("""[{"type":"spotlight","bounds":{"x":0,"y":0,"width":0,"height":10}}]""")]
    [InlineData("""[{"type":"spotlight","bounds":{"x":0,"y":0,"width":10,"height":10},"spotlightShape":"star"}]""")]
    [InlineData("""[{"type":"spotlight","bounds":{"x":0,"y":0,"width":10,"height":10},"spotlightColor":"black"}]""")]
    [InlineData("""[{"type":"spotlight","bounds":{"x":0,"y":0,"width":10,"height":10},"spotlightColor":"#00000080"}]""")]
    [InlineData("""[{"type":"spotlight","bounds":{"x":0,"y":0,"width":10,"height":10},"spotlightOpacity":1.5}]""")]
    [InlineData("""[{"type":"spotlight","bounds":{"x":0,"y":0,"width":10,"height":10},"spotlightOpacity":null}]""")]
    [InlineData("""[{"type":"spotlight","bounds":{"x":0,"y":0,"width":10,"height":10},"spotlightIncludeBackground":"yes"}]""")]
    [InlineData("""[{"type":"spotlight","bounds":{"x":0,"y":0,"width":10,"height":10},"color":"#FFFFFF"}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":10,"height":10},"spotlightOpacity":0.5}]""")]
    public void Annotations_RejectInvalidSpotlight(string json) =>
        AssertInvalid(() => AutomationAnnotationParser.ValidateStructure(JsonNode.Parse(json)));

    [Fact]
    public void Annotations_MapPointerWithDefaultsAndOverrides()
    {
        var parsed = Parse("""
            [
              {"type":"pointer","bounds":{"x":10,"y":10,"width":24,"height":36}},
              {"type":"pointer","bounds":{"x":50,"y":10,"width":30,"height":30},"pointerStyle":"hand","fillColor":"#FF00FF00","color":"#FFFF0000","lineWidth":4,"opacity":0.5,"shadow":false}
            ]
            """);

        Assert.All(parsed, a => Assert.Equal(EditTool.Pointer, a.Tool));
        Assert.Equal(PointerAppearance.Default, parsed[0].Pointer);
        var custom = parsed[1].Pointer;
        Assert.Equal(PointerStyle.Hand, custom.Style);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 0, 255, 0), custom.Fill);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 255, 0, 0), custom.Stroke);
        Assert.Equal(4, custom.StrokeWidth);
        Assert.Equal(0.5, custom.Opacity);
        Assert.False(custom.Shadow.Enabled);
    }

    [Fact]
    public void Annotations_MapCalloutDefaultsAndSourcePixelOverrides()
    {
        var parsed = Parse("""
            [
              {"type":"callout","bounds":{"x":10,"y":10,"width":100,"height":20},"points":[{"x":30,"y":80}],"text":"Hello\nworld"},
              {"type":"callout","bounds":{"x":10,"y":10,"width":150,"height":40},"points":[{"x":5,"y":80}],"text":"Text","fillColor":"#80010203","textColor":"#FF040506","color":"#FF070809","lineWidth":4,"fontSize":36,"pointerWidth":40,"cornerRadius":12,"padding":10}
            ]
            """);
        var first = parsed[0];
        Assert.Equal(EditTool.Callout, first.Tool);
        Assert.Equal(CalloutShape.Rectangle, first.CalloutShape);
        Assert.Equal("Hello\nworld", first.Text);
        Assert.Equal(28, first.FontSize);
        Assert.Equal(24, first.PointerWidth);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 229, 52, 46), first.TextBoxStyle.BackgroundColor);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 255, 255, 255), first.Color);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 255, 255, 255), first.TextBoxStyle.BorderColor);
        Assert.Equal(0, first.TextBoxStyle.BorderWidth);
        Assert.Equal(8, first.TextBoxStyle.Padding);
        Assert.Equal(6, first.TextBoxStyle.CornerRadius);
        Assert.Equal(20, first.CalloutMinimumHeight);
        var second = parsed[1];
        Assert.Equal(Windows.UI.Color.FromArgb(128, 1, 2, 3), second.TextBoxStyle.BackgroundColor);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 4, 5, 6), second.Color);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 7, 8, 9), second.TextBoxStyle.BorderColor);
        Assert.Equal(4, second.TextBoxStyle.BorderWidth);
        Assert.Equal(36, second.FontSize);
        Assert.Equal(40, second.PointerWidth);
        Assert.Equal(12, second.TextBoxStyle.CornerRadius);
        Assert.Equal(10, second.TextBoxStyle.Padding);
        var snapshot = second.CaptureSnapshot();
        second.PointerWidth = 1;
        Assert.Equal(40, snapshot.PointerWidth);
        Assert.Single(snapshot.Points);
    }

    [Fact]
    public void PlainTextAgentOverridesAreStillExplicitWhenChoosingACallout()
    {
        var plain = Assert.Single(Parse("""
            [{"type":"text","text":"Here","bounds":{"x":10,"y":10,"width":100,"height":40},
              "textColor":"#FF0000","fillColor":"#00010203"}]
            """));
        var (style, textColor) = CalloutAppearance.ForShape(CalloutShape.Thought,
            plain.TextBoxStyle, plain.Color, AutomationAnnotationParser.DefaultColor, plain.FontSize);
        Assert.Equal(plain.Color, textColor);
        Assert.Equal(Windows.UI.Color.FromArgb(0, 1, 2, 3), style.BackgroundColor);
        Assert.Equal(3, style.BorderWidth);
    }

    [Theory]
    [InlineData("rectangle", CalloutShape.Rectangle, "#E5342E", "#FFFFFF", "#FFFFFF", 0, 6)]
    [InlineData("oval", CalloutShape.Oval, "#E5342E", "#FFFFFF", "#FFFFFF", 0, 6)]
    [InlineData("thought", CalloutShape.Thought, "#FFFFFF", "#202124", "#E5342E", 3, 6)]
    public void CalloutShapesUseFixedExportColors(string wire, CalloutShape shape, string fill, string text,
        string stroke, double width, double radius)
    {
        var parsed = Assert.Single(Parse($$"""
            [{"type":"callout","calloutShape":"{{wire}}","text":"Here","bounds":{"x":10,"y":10,"width":100,"height":40},"points":[{"x":145,"y":70}]}]
            """));
        var snapshot = parsed.CaptureSnapshot();
        Assert.Equal(shape, snapshot.CalloutShape);
        Assert.False(snapshot.IsCalloutAutoWidth);
        Assert.Equal(40, snapshot.CalloutMinimumHeight);
        Assert.Equal(100, snapshot.Bounds.Width);
        Assert.True(AutomationAnnotationParser.TryParseColor(fill, out var fillColor));
        Assert.True(AutomationAnnotationParser.TryParseColor(text, out var textColor));
        Assert.True(AutomationAnnotationParser.TryParseColor(stroke, out var strokeColor));
        Assert.Equal((fillColor, textColor, strokeColor), (snapshot.TextBoxStyle.BackgroundColor, snapshot.Color, snapshot.TextBoxStyle.BorderColor));
        Assert.Equal((width, radius, 8d, 24d), (snapshot.TextBoxStyle.BorderWidth, snapshot.TextBoxStyle.CornerRadius,
            snapshot.TextBoxStyle.Padding, snapshot.PointerWidth));
    }

    [Theory]
    [InlineData("callout", "null")]
    [InlineData("callout", "false")]
    [InlineData("callout", "1")]
    [InlineData("callout", "[]")]
    [InlineData("callout", "{}")]
    [InlineData("callout", "\"circle\"")]
    [InlineData("callout", "\"None\"")]
    [InlineData("callout", "\"Oval\"")]
    [InlineData("text", "\"rectangle\"")]
    [InlineData("text", "null")]
    [InlineData("rectangle", "\"thought\"")]
    [InlineData("pointer", "\"oval\"")]
    public void ShapeIsStrictlyTypedAndOnlyValidOnCallouts(string type, string shapeJson)
    {
        var annotations = JsonNode.Parse($$"""
            [{"type":"{{type}}","text":"Here","bounds":{"x":10,"y":10,"width":100,"height":30},"points":[{"x":100,"y":70}],"calloutShape":{{shapeJson}}}]
            """);
        AssertInvalid(() => AutomationAnnotationParser.ValidateStructure(annotations));
        AssertInvalid(() => AutomationAnnotationParser.Parse(annotations, 200, 100));
    }

    [Fact]
    public void ShapeSafeWidthIsValidatedAndExplicitOverridesWinIncludingZeroAndTransparency()
    {
        var annotations = JsonNode.Parse("""
            [{"type":"callout","calloutShape":"thought","text":"A","bounds":{"x":10,"y":10,"width":26,"height":40},"points":[{"x":10,"y":80}]}]
            """)!;
        // 26 - 19 leaves room in a rectangle, but .56 * 26 - 19 leaves none in a thought bubble.
        AssertInvalid(() => AutomationAnnotationParser.ValidateStructure(annotations));
        var item = annotations[0]!.AsObject();
        item["padding"] = 0;
        item["lineWidth"] = 0;
        item["fillColor"] = "#00010203";
        item["textColor"] = "#445566";
        item["color"] = "#AABBCC";
        item["pointerWidth"] = 0;
        var ann = Assert.Single(Parse(annotations.ToJsonString(), 200, 100));
        Assert.Equal(0, ann.TextBoxStyle.BackgroundColor.A);
        Assert.Equal(0, ann.TextBoxStyle.Padding);
        Assert.Equal(0, ann.TextBoxStyle.BorderWidth);
        Assert.Equal(0, ann.PointerWidth);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 0x44, 0x55, 0x66), ann.Color);
        Assert.Equal(Windows.UI.Color.FromArgb(255, 0xaa, 0xbb, 0xcc), ann.TextBoxStyle.BorderColor);
    }

    [Fact]
    public void Annotations_PreserveCalloutAgentStyleLimits()
    {
        var callout = Assert.Single(Parse("""
            [{"type":"callout","bounds":{"x":200,"y":200,"width":1500,"height":1200},"points":[{"x":2000,"y":1500}],"text":"a",
              "fontSize":1000,"lineWidth":200,"pointerWidth":500,"cornerRadius":500,"padding":500}]
            """, 2500, 2500));
        Assert.Equal(1000, callout.FontSize);
        Assert.Equal(200, callout.TextBoxStyle.BorderWidth);
        Assert.Equal(500, callout.PointerWidth);
        Assert.Equal(500, callout.TextBoxStyle.CornerRadius);
        Assert.Equal(500, callout.TextBoxStyle.Padding);
    }

    [Theory]
    [InlineData("""{"annotations":[]}""")]
    [InlineData("""[]""")]
    [InlineData("""[1]""")]
    [InlineData("""[{"bounds":{"x":0,"y":0,"width":1,"height":1}}]""")]
    [InlineData("""[{"type":"hexagram","bounds":{"x":0,"y":0,"width":1,"height":1}}]""")]
    [InlineData("""[{"type":"rectangle"}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":1}}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":1,"height":1,"depth":1}}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":-1,"height":1}}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":0,"height":1}}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":"0","y":0,"width":1,"height":1}}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":1,"height":1},"rotation":45}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":1,"height":1},"color":"red"}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":1,"height":1},"color":"#12345"}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":1,"height":1},"fillColor":"#GGGGGG"}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":1,"height":1},"lineWidth":-1}]""")]
    [InlineData("""[{"type":"text","bounds":{"x":0,"y":0,"width":1,"height":1},"text":"a","fontSize":0}]""")]
    [InlineData("""[{"type":"text","bounds":{"x":0,"y":0,"width":1,"height":1}}]""")]
    [InlineData("""[{"type":"text","bounds":{"x":0,"y":0,"width":1,"height":1},"text":"   "}]""")]
    [InlineData("""[{"type":"emoji","bounds":{"x":0,"y":0,"width":10,"height":10}}]""")]
    [InlineData("""[{"type":"number","bounds":{"x":0,"y":0,"width":10,"height":10},"text":"one"}]""")]
    [InlineData("""[{"type":"number","bounds":{"x":0,"y":0,"width":10,"height":10},"text":"-1"}]""")]
    [InlineData("""[{"type":"pen","bounds":{"x":0,"y":0,"width":1,"height":1},"points":[{"x":0,"y":0}]}]""")]
    [InlineData("""[{"type":"pen","bounds":{"x":0,"y":0,"width":1,"height":1}}]""")]
    [InlineData("""[{"type":"line","bounds":{"x":5,"y":5,"width":0,"height":0}}]""")]
    [InlineData("""[{"type":"arrow","bounds":{"x":0,"y":0,"width":1,"height":1},"points":[{"x":1,"y":1}]}]""")]
    [InlineData("""[{"type":"line","bounds":{"x":0,"y":0,"width":1,"height":1},"points":[{"x":1}, {"x":2,"y":2}]}]""")]
    [InlineData("""[{"type":"line","bounds":{"x":0,"y":0,"width":1,"height":1},"points":[{"x":1,"y":1,"z":0},{"x":2,"y":2}]}]""")]
    [InlineData("""[{"type":"redact","bounds":{"x":0,"y":0,"width":1,"height":1},"redactionLevel":"extreme"}]""")]
    [InlineData("""[{"type":"redact","bounds":{"x":0,"y":0,"width":1,"height":1},"redactionStyle":"smudge"}]""")]
    [InlineData("""[{"type":"pointer","bounds":{"x":0,"y":0,"width":0,"height":10}}]""")]
    [InlineData("""[{"type":"magnify","bounds":{"x":0,"y":0,"width":10,"height":11}}]""")]
    [InlineData("""[{"type":"magnify","bounds":{"x":0,"y":0,"width":10,"height":10},"zoom":5.1}]""")]
    [InlineData("""[{"type":"magnify","bounds":{"x":0,"y":0,"width":10,"height":10},"zoom":null}]""")]
    [InlineData("""[{"type":"magnify","bounds":{"x":0,"y":0,"width":10,"height":10},"glassOptics":1}]""")]
    [InlineData("""[{"type":"magnify","bounds":{"x":0,"y":0,"width":10,"height":10},"color":"#FFFFFF"}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":10,"height":10},"zoom":2}]""")]
    [InlineData("""[{"type":"pointer","bounds":{"x":0,"y":0,"width":10,"height":10},"pointerStyle":"crosshair"}]""")]
    [InlineData("""[{"type":"pointer","bounds":{"x":0,"y":0,"width":10,"height":10},"opacity":1.5}]""")]
    [InlineData("""[{"type":"pointer","bounds":{"x":0,"y":0,"width":10,"height":10},"shadow":"yes"}]""")]
    [InlineData("""[{"type":"pointer","bounds":{"x":0,"y":0,"width":10,"height":10},"text":"a"}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":10,"height":10},"pointerStyle":"hand"}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":10,"height":10},"shadow":true}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"points":[{"x":1,"y":1}]}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"text":" ","points":[{"x":1,"y":1}]}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"text":"a"}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"text":"a","points":[{"x":1,"y":1},{"x":2,"y":2}]}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"text":"a","points":[{"x":1,"y":1}],"pointerWidth":501}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"text":"a","points":[{"x":1,"y":1}],"padding":-1}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"text":"a","points":[{"x":1,"y":1}],"cornerRadius":501}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"text":"a","points":[{"x":1,"y":1}],"fontSize":1001}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"text":"a","points":[{"x":1,"y":1}],"lineWidth":201}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":10,"height":10},"text":"a","points":[{"x":1,"y":1}]}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":50,"height":10},"padding":1}]""")]
    [InlineData("""[{"type":"text","bounds":{"x":0,"y":0,"width":50,"height":10},"text":"a","cornerRadius":1}]""")]
    [InlineData("""[{"type":"pointer","bounds":{"x":0,"y":0,"width":50,"height":10},"pointerWidth":1}]""")]
    public void Annotations_RejectMalformedInput(string json) =>
        AssertInvalid(() => AutomationAnnotationParser.ValidateStructure(JsonNode.Parse(json)));

    [Theory]
    [InlineData("""[{"type":"magnify","bounds":{"x":195,"y":0,"width":10,"height":10}}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":-1,"y":0,"width":10,"height":10}}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":0,"y":0,"width":201,"height":10}}]""")]
    [InlineData("""[{"type":"rectangle","bounds":{"x":150,"y":95,"width":10,"height":10}}]""")]
    [InlineData("""[{"type":"pen","bounds":{"x":0,"y":0,"width":10,"height":10},"points":[{"x":0,"y":0},{"x":250,"y":5}]}]""")]
    [InlineData("""[{"type":"arrow","bounds":{"x":0,"y":0,"width":0,"height":0},"points":[{"x":0,"y":-1},{"x":5,"y":5}]}]""")]
    [InlineData("""[{"type":"callout","bounds":{"x":0,"y":0,"width":50,"height":10},"text":"a","points":[{"x":201,"y":1}]}]""")]
    public void Annotations_RejectOutOfBoundsAgainstImage(string json)
    {
        AutomationAnnotationParser.ValidateStructure(JsonNode.Parse(json));
        AssertInvalid(() => Parse(json));
    }

    [Fact]
    public void Annotations_RejectTooMany()
    {
        var array = new JsonArray();
        for (var i = 0; i <= AutomationAnnotationParser.MaximumAnnotations; i++)
        {
            array.Add(JsonNode.Parse("""{"type":"rectangle","bounds":{"x":0,"y":0,"width":1,"height":1}}"""));
        }

        AssertInvalid(() => AutomationAnnotationParser.ValidateStructure(array));
    }

    [Fact]
    public void Annotations_AllowFullImageBounds()
    {
        var parsed = Parse("""[{"type":"redact","bounds":{"x":0,"y":0,"width":200,"height":100}}]""");
        Assert.Single(parsed);
    }

    [Theory]
    [InlineData("#FF8000", 255, 255, 128, 0)]
    [InlineData("#80FF8000", 128, 255, 128, 0)]
    [InlineData("#00000000", 0, 0, 0, 0)]
    public void Colors_Parse(string value, byte a, byte r, byte g, byte b)
    {
        Assert.True(AutomationAnnotationParser.TryParseColor(value, out var color));
        Assert.Equal(Windows.UI.Color.FromArgb(a, r, g, b), color);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("FF8000")]
    [InlineData("#FF80")]
    [InlineData("#FF8000F")]
    [InlineData("#+F8000")]
    public void Colors_RejectInvalid(string? value) =>
        Assert.False(AutomationAnnotationParser.TryParseColor(value, out _));
}
