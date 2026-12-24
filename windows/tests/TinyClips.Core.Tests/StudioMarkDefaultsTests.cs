using System.Text.Json.Nodes;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>Markers for what a new annotation starts with: <c>canvas.markDefaults</c> in the project and in a style.</summary>
public sealed class StudioMarkDefaultsTests
{
    private static readonly StudioMarkDefaults Marks = new()
    {
        Arrow = new StudioArrowMarkDefaults { Fill = "#111111" },
        Shape = new StudioShapeMarkDefaults { Fill = "#222222", ShapeFill = "#333333", ShapeFillOpacity = 0.7 },
        Callout = new StudioCalloutMarkDefaults { Fill = "#444444", TextColor = "#555555" },
        Text = new StudioTextMarkDefaults { Fill = "#666666", TextColor = "#777777", FillOpacity = 0.8 },
    };

    [Fact]
    public void ScreenshotGradientsSurvivePortableStylesAndNativeV4()
    {
        var look = ScreenshotStylePalette.Expand(JsonNode.Parse("""{"marks":{"style":"berry","fill":"#FFD500"}}""")!.AsObject());
        var strokes = look.Tools.Strokes;
        look = look with { Tools = look.Tools with { Strokes = strokes with
        {
            Arrow = strokes.Arrow with { Gradient = StrokeGradient.Lagoon },
            Line = strokes.Line with { Gradient = StrokeGradient.Sunrise },
        } } };
        var style = StudioStyleFromScreenshot.FromScreenshotLook(look).Style;
        var portable = StudioStyleFile.Read(StudioStyleFile.Write("Marks", null, style)).Style;
        var original = StudioProjectJson.ReadProject(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "native-recording-v4.json")));
        var project = original with { Canvas = original.Canvas with { MarkDefaults = portable.Canvas.MarkDefaults } };
        var saved = StudioProjectJson.WriteProject(project);
        Assert.Equal("berry", (string?)JsonNode.Parse(saved)!["canvas"]!["markDefaults"]!["shape"]!["style"]);
        var reopened = StudioProjectJson.ReadProject(saved);
        Assert.Equal(4, reopened.SchemaVersion);
        var marks = reopened.Canvas.MarkDefaults!;
        var heart = AddedWith(marks, StudioAnnotationKinds.Heart);
        Assert.Equal((StudioAnnotationStyle.Berry, "", "#FFD500"), (heart.Style, heart.Fill, heart.ShapeFill));
        Assert.Equal(StudioAnnotationStyle.Sunrise, AddedWith(marks, StudioAnnotationKinds.Line).Style);
        Assert.Equal(StudioAnnotationStyle.Lagoon, AddedWith(marks with { Line = null }, StudioAnnotationKinds.Line).Style);
        Assert.Equal("#ABCDEF", AddedWith(marks with { Line = marks.Line! with { Fill = "#ABCDEF" } }, StudioAnnotationKinds.Line).Fill);
    }

    [Fact]
    public void AProjectKeepsItsMarkDefaults_WritesColorsInCapitals_AndOmitsWhatIsNotSet()
    {
        var project = StudioProjectJson.ReadProject(ProjectJson(
            """{"arrow":{"fill":"#f97316"},"shape":{"fill":"#0b1f3a","shapeFill":"#ffd500","shapeFillOpacity":0.38},"callout":{"textColor":"#ffffff"},"text":{"fill":"#0B1F3A","fillOpacity":0.9}}"""));

        var marks = project.Canvas.MarkDefaults!;
        Assert.Equal("#F97316", marks.Arrow!.Fill);
        Assert.Equal(("#0B1F3A", "#FFD500", 0.38), (marks.Shape!.Fill, marks.Shape.ShapeFill, marks.Shape.ShapeFillOpacity));
        Assert.Equal((null, "#FFFFFF"), (marks.Callout!.Fill, marks.Callout.TextColor));
        Assert.Equal(("#0B1F3A", null, 0.9), (marks.Text!.Fill, marks.Text.TextColor, marks.Text.FillOpacity));

        var written = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["canvas"]!["markDefaults"]!.AsObject();
        Assert.Equal("#F97316", (string)written["arrow"]!["fill"]!);
        Assert.Equal("#FFD500", (string)written["shape"]!["shapeFill"]!);
        Assert.Equal(0.38, (double)written["shape"]!["shapeFillOpacity"]!);
        Assert.False(written["callout"]!.AsObject().ContainsKey("fill"));
        Assert.False(written["text"]!.AsObject().ContainsKey("textColor"));
    }

    [Fact]
    public void AColorThatIsNotSixHexDigits_ReadsAsUnset_AndOpacitiesAreClamped()
    {
        var project = StudioProjectJson.ReadProject(ProjectJson(
            """{"arrow":{"fill":"red"},"shape":{"fill":"#12345678","shapeFill":"#ABC","shapeFillOpacity":-3},"callout":{"fill":7},"text":{"fill":"#abcdef","textColor":"#12345678","fillOpacity":2}}"""));

        var marks = project.Canvas.MarkDefaults!;
        Assert.Null(marks.Arrow);
        Assert.Equal((null, null, 0d), (marks.Shape!.Fill, marks.Shape.ShapeFill, marks.Shape.ShapeFillOpacity));
        Assert.Null(marks.Callout);
        Assert.Equal(("#ABCDEF", null, 1d), (marks.Text!.Fill, marks.Text.TextColor, marks.Text.FillOpacity));
    }

    [Fact]
    public void MarkDefaultsThatSetNothing_AreNotWritten()
    {
        var project = StudioProjectJson.ReadProject(ProjectJson("""{"arrow":{"fill":"nope"},"text":{},"shape":null}"""));

        Assert.Null(project.Canvas.MarkDefaults);
        Assert.False(JsonNode.Parse(StudioProjectJson.WriteProject(project))!["canvas"]!.AsObject().ContainsKey("markDefaults"));
        Assert.False(JsonNode.Parse(StudioProjectJson.WriteProject(new StudioProject { Id = "p" }))!["canvas"]!.AsObject().ContainsKey("markDefaults"));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("7")]
    public void AProjectTreatsMalformedMarkDefaultsAndKnownPropertiesAsUnset(string malformed)
    {
        var root = StudioProjectJson.ReadProject(ProjectJson(malformed));
        Assert.Null(root.Canvas.MarkDefaults);

        var perKind = StudioProjectJson.ReadProject(ProjectJson(
            """{"arrow":""" + malformed + ""","shape":{"fill":[],"shapeFill":"#123456","shapeFillOpacity":{}},"callout":{"calloutShape":[]},"text":{"fillOpacity":[]}}"""));
        var marks = perKind.Canvas.MarkDefaults!;
        Assert.Null(marks.Arrow);
        Assert.Equal("#123456", marks.Shape!.ShapeFill);
        Assert.Null(marks.Shape.Fill);
        Assert.Null(marks.Shape.ShapeFillOpacity);
        Assert.Null(marks.Callout);
        Assert.Null(marks.Text);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("42")]
    public void AStyleFileTreatsMalformedMarkDefaultsAndKindObjectsAsUnset(string malformed)
    {
        var rootValue = """{"format":"tinyclips-studio-style","version":1,"name":"Lenient","canvas":{"markDefaults":""" + malformed + "}}";

        var whole = StudioStyleFile.Read(rootValue);
        Assert.Null(whole.Style.Canvas.MarkDefaults);

        var invalidKind = StudioStyleFile.Read(
            """{"format":"tinyclips-studio-style","version":1,"name":"Lenient","canvas":{"markDefaults":{"arrow":""" + malformed + "}}}");
        Assert.Null(invalidKind.Style.Canvas.MarkDefaults);
    }

    [Fact]
    public void AStyleFileTreatsWrongTypesInKnownMarkPropertiesAsUnset()
    {
        var style = StudioStyleFile.Read(
            """{"format":"tinyclips-studio-style","version":1,"name":"Lenient","canvas":{"markDefaults":{"arrow":{"fill":[]},"shape":{"shapeFillOpacity":{}},"callout":{"calloutShape":["oval"]}}}}""");

        Assert.Null(style.Style.Canvas.MarkDefaults);
    }

    [Fact]
    public void PropertiesThisVersionDoesNotKnow_SurviveASaveOfTheProject()
    {
        var project = StudioProjectJson.ReadProject(ProjectJson(
            """{"arrow":{"fill":"#FF0000","futureArrow":7},"futureMarks":{"a":1},"shape":{"fill":"#00FF00","futureShape":true}}"""));

        var written = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["canvas"]!["markDefaults"]!;
        Assert.Equal(7, (int)written["arrow"]!["futureArrow"]!);
        Assert.Equal(1, (int)written["futureMarks"]!["a"]!);
        Assert.True((bool)written["shape"]!["futureShape"]!);
    }

    [Fact]
    public void AStyleDropsThePropertiesThisVersionDoesNotKnow()
    {
        var project = StudioProjectJson.ReadProject(ProjectJson("""{"arrow":{"fill":"#FF0000","futureArrow":7},"futureMarks":{"a":1}}"""));

        var text = StudioStyleFile.Write("Marks", null, StudioStyle.FromProject(project));

        Assert.Contains("\"#FF0000\"", text);
        Assert.DoesNotContain("future", text);
    }

    [Theory]
    [InlineData(StudioAnnotationKinds.Rectangle)]
    [InlineData(StudioAnnotationKinds.Ellipse)]
    [InlineData(StudioAnnotationKinds.Star)]
    [InlineData(StudioAnnotationKinds.Triangle)]
    [InlineData(StudioAnnotationKinds.Diamond)]
    [InlineData(StudioAnnotationKinds.Polygon)]
    [InlineData(StudioAnnotationKinds.Heart)]
    public void AShapeTakesTheOutlineTheFillAndItsOpacity(string kind)
    {
        var annotation = AddedWith(Marks, kind);

        Assert.Equal(("#222222", "#333333", 0.7), (annotation.Fill, annotation.ShapeFill, annotation.ShapeFillOpacity));
    }

    [Theory]
    [InlineData(StudioAnnotationKinds.Checkmark)]
    [InlineData(StudioAnnotationKinds.XMark)]
    public void ACheckmarkAndACrossTakeOnlyTheShapeColor(string kind)
    {
        var annotation = AddedWith(Marks, kind);
        var plain = AddedWith(null, kind);

        Assert.Equal("#222222", annotation.Fill);
        Assert.Equal((plain.ShapeFill, plain.ShapeFillOpacity), (annotation.ShapeFill, annotation.ShapeFillOpacity));
    }

    [Fact]
    public void AnArrowACalloutAndATextTakeTheirOwnDefaults()
    {
        Assert.Equal("#111111", AddedWith(Marks, StudioAnnotationKinds.Arrow).Fill);

        var callout = AddedWith(Marks, StudioAnnotationKinds.Callout);
        Assert.Equal(("#444444", "#555555"), (callout.Fill, callout.TextColor));

        var text = AddedWith(Marks, StudioAnnotationKinds.Text);
        Assert.Equal(("#666666", "#777777", 0.8), (text.Fill, text.TextColor, text.FillOpacity));
    }

    [Theory]
    [InlineData(StudioAnnotationKinds.Redact)]
    [InlineData(StudioAnnotationKinds.Emoji)]
    [InlineData(StudioAnnotationKinds.Magnify)]
    public void ARedactionAnEmojiAndALensNeverTakeADefault(string kind)
    {
        var annotation = AddedWith(Marks, kind);
        var plain = AddedWith(null, kind);

        Assert.Equal(
            (plain.Fill, plain.TextColor, plain.ShapeFill, plain.FillOpacity, plain.ShapeFillOpacity),
            (annotation.Fill, annotation.TextColor, annotation.ShapeFill, annotation.FillOpacity, annotation.ShapeFillOpacity));
    }

    [Fact]
    public void ADefaultThatIsNotSet_LeavesTheToolsOwnLook()
    {
        var onlyArrow = new StudioMarkDefaults { Arrow = new StudioArrowMarkDefaults { Fill = "#111111" } };

        var callout = AddedWith(onlyArrow, StudioAnnotationKinds.Callout);
        var plain = AddedWith(null, StudioAnnotationKinds.Callout);

        Assert.Equal((plain.Fill, plain.TextColor), (callout.Fill, callout.TextColor));
        Assert.Equal(string.Empty, plain.Fill);
    }

    [Fact]
    public void ALineTakesItsOwnColorOrTheArrowsAndAPointerItsFillAndOpacity()
    {
        var onlyArrow = new StudioMarkDefaults { Arrow = new StudioArrowMarkDefaults { Fill = "#111111" } };
        Assert.Equal("#111111", AddedWith(onlyArrow, StudioAnnotationKinds.Line).Fill);

        var own = Marks with { Line = new StudioLineMarkDefaults { Fill = "#ABCDEF" }, Pointer = new StudioPointerMarkDefaults { Fill = "#FEDCBA", FillOpacity = 0.4 } };
        Assert.Equal("#ABCDEF", AddedWith(own, StudioAnnotationKinds.Line).Fill);
        Assert.Equal("#111111", AddedWith(own, StudioAnnotationKinds.Arrow).Fill);

        var pointer = AddedWith(own, StudioAnnotationKinds.Pointer);
        Assert.Equal(("#FEDCBA", 0.4), (pointer.Fill, pointer.FillOpacity));
        Assert.Equal(string.Empty, pointer.TextColor);

        var plain = AddedWith(null, StudioAnnotationKinds.Pointer);
        var unrelated = AddedWith(onlyArrow, StudioAnnotationKinds.Pointer);
        Assert.Equal((plain.Fill, plain.FillOpacity), (unrelated.Fill, unrelated.FillOpacity));
    }

    [Fact]
    public void ANewCalloutStartsInTheShapeOfTheDefault_AndNothingElseDoes()
    {
        var thought = Marks with { Callout = Marks.Callout! with { CalloutShape = StudioCalloutShape.Thought } };

        Assert.Equal(StudioCalloutShape.Thought, AddedWith(thought, StudioAnnotationKinds.Callout).CalloutShape);
        Assert.Equal(StudioCalloutShape.Rectangle, AddedWith(Marks, StudioAnnotationKinds.Callout).CalloutShape);
        Assert.Equal(StudioCalloutShape.Rectangle, AddedWith(thought, StudioAnnotationKinds.Text).CalloutShape);
        Assert.Equal(StudioCalloutShape.Rectangle, AddedWith(thought, StudioAnnotationKinds.Arrow).CalloutShape);
    }

    [Fact]
    public void LineAndPointerDefaultsAndACalloutShape_RoundTripThroughAProjectAndAStyleFile()
    {
        var project = StudioProjectJson.ReadProject(ProjectJson(
            """{"line":{"fill":"#22c55e"},"pointer":{"fill":"#ffd500","fillOpacity":0.85},"callout":{"fill":"#0b1f3a","calloutShape":"oval"}}"""));

        var marks = project.Canvas.MarkDefaults!;
        Assert.Equal("#22C55E", marks.Line!.Fill);
        Assert.Equal(("#FFD500", 0.85), (marks.Pointer!.Fill, marks.Pointer.FillOpacity));
        Assert.Equal(StudioCalloutShape.Oval, marks.Callout!.CalloutShape);

        var written = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["canvas"]!["markDefaults"]!;
        Assert.Equal("#22C55E", (string)written["line"]!["fill"]!);
        Assert.Equal(0.85, (double)written["pointer"]!["fillOpacity"]!);
        Assert.Equal("oval", (string)written["callout"]!["calloutShape"]!);

        var file = StudioStyleFile.Write("Marks", null, StudioStyle.FromProject(project));
        var back = StudioStyleFile.Read(file).Style.Canvas.MarkDefaults!;
        Assert.Equal(("#22C55E", "#FFD500", 0.85, StudioCalloutShape.Oval), (back.Line!.Fill, back.Pointer!.Fill, back.Pointer.FillOpacity, back.Callout!.CalloutShape));
    }

    [Fact]
    public void AnUnknownCalloutShapeAndAnInvalidLineOrPointerColor_ReadAsUnset()
    {
        var project = StudioProjectJson.ReadProject(ProjectJson(
            """{"line":{"fill":"green"},"pointer":{"fill":"#12345678","fillOpacity":"half"},"callout":{"fill":"#101010","calloutShape":"hexagon"}}"""));

        var marks = project.Canvas.MarkDefaults!;
        Assert.Null(marks.Line);
        Assert.Null(marks.Pointer);
        Assert.Equal(("#101010", null), (marks.Callout!.Fill, marks.Callout.CalloutShape));
        Assert.DoesNotContain("calloutShape", StudioProjectJson.WriteProject(project));
    }

    [Fact]
    public void DefaultsOnlyShapeNewAnnotations_NotOnesThatAreThereOrCopied()
    {
        var model = Model(null);
        model.AddAnnotation(StudioAnnotationKinds.Arrow, 10, null);
        var existing = model.Project.Overlays.Annotations[0];

        var result = model.ApplyStyle(
            new StudioStyle { Canvas = new StudioStyleCanvas { MarkDefaults = Marks } },
            [StudioStyleSection.Marks]);
        model.DuplicateAnnotation(0);
        model.AddAnnotation(StudioAnnotationKinds.Arrow, 20, null);

        Assert.True(result.Changed);
        var list = model.Project.Overlays.Annotations;
        Assert.Same(existing, list[0]);
        Assert.Equal(existing.Fill, list[1].Fill);
        Assert.Equal(string.Empty, list[0].Fill);
        Assert.Equal("#111111", list[2].Fill);
    }

    [Fact]
    public void FadesAreReadClamped_AndWrittenOnlyWhenAboveZero_InAProjectAndAStyleFile()
    {
        var project = StudioProjectJson.ReadProject(ProjectJson("""{"fadeIn":0.5,"fadeOut":5}"""));

        var marks = project.Canvas.MarkDefaults!;
        Assert.Equal((0.5, 3d), (marks.FadeIn, marks.FadeOut));
        var written = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["canvas"]!["markDefaults"]!;
        Assert.Equal((0.5, 3d), ((double)written["fadeIn"]!, (double)written["fadeOut"]!));

        var file = StudioStyleFile.Write("Fades", null, StudioStyle.FromProject(project));
        var back = StudioStyleFile.Read(file).Style.Canvas.MarkDefaults!;
        Assert.Equal((0.5, 3d), (back.FadeIn, back.FadeOut));

        var unset = StudioProjectJson.ReadProject(ProjectJson("""{"fadeIn":"slow","fadeOut":0,"arrow":{"fill":"#111111"}}"""));
        Assert.Equal((null, null), (unset.Canvas.MarkDefaults!.FadeIn, unset.Canvas.MarkDefaults.FadeOut));
        var unsetText = StudioProjectJson.WriteProject(unset);
        Assert.DoesNotContain("fadeIn", unsetText);
        Assert.DoesNotContain("fadeOut", unsetText);
        Assert.Null(StudioProjectJson.ReadProject(ProjectJson("""{"fadeIn":-1,"fadeOut":[]}""")).Canvas.MarkDefaults);
    }

    [Theory]
    [InlineData(StudioAnnotationKinds.Arrow)]
    [InlineData(StudioAnnotationKinds.Callout)]
    [InlineData(StudioAnnotationKinds.Rectangle)]
    [InlineData(StudioAnnotationKinds.Emoji)]
    [InlineData(StudioAnnotationKinds.Magnify)]
    public void EveryNewMarkButARedactionStartsWithTheFades(string kind)
    {
        var fades = new StudioMarkDefaults { FadeIn = 0.4, FadeOut = 1.5 };

        var annotation = AddedWith(fades, kind);
        var redaction = AddedWith(fades, StudioAnnotationKinds.Redact);
        var onlyIn = AddedWith(new StudioMarkDefaults { FadeIn = 0.4 }, kind);

        Assert.Equal((0.4, 1.5), (annotation.FadeIn, annotation.FadeOut));
        Assert.Equal((0d, 0d), (redaction.FadeIn, redaction.FadeOut));
        Assert.Equal((0.4, 0d), (onlyIn.FadeIn, onlyIn.FadeOut));
    }

    [Fact]
    public void FadesOnlyStartNewAnnotations_NotDuplicatesOrPastes()
    {
        var model = Model(null);
        model.AddAnnotation(StudioAnnotationKinds.Arrow, 10, null);

        model.ApplyStyle(
            new StudioStyle { Canvas = new StudioStyleCanvas { MarkDefaults = new StudioMarkDefaults { FadeIn = 1 } } },
            [StudioStyleSection.Marks]);
        model.DuplicateAnnotation(0);
        Assert.True(model.PasteAnnotation(model.CopyAnnotation(0), 30).Changed);
        model.AddAnnotation(StudioAnnotationKinds.Arrow, 20, null);

        var list = model.Project.Overlays.Annotations;
        Assert.Equal([0d, 0d, 0d, 1d], list.Select(annotation => annotation.FadeIn));
    }

    private static StudioAnnotation AddedWith(StudioMarkDefaults? marks, string kind)
    {
        var model = Model(marks);
        Assert.True(model.AddAnnotation(kind, 10, null).Changed);
        return Assert.Single(model.Project.Overlays.Annotations);
    }

    private static StudioEditorModel Model(StudioMarkDefaults? marks) =>
        new(new StudioProject
        {
            Id = "p",
            Sources = new StudioSources { Screen = new StudioScreenSource { Width = 1920, Height = 1080, Duration = 60 } },
            Canvas = new StudioCanvas { Padding = 0, MarkDefaults = marks },
            Scenes = [new StudioScene { Layout = StudioLayout.Screen }],
            Overlays = new StudioOverlays { Annotations = [] },
        });

    private static string ProjectJson(string markDefaults) =>
        """{"id":"p","sources":{"screen":{"width":1920,"height":1080,"duration":10}},"canvas":{"markDefaults":""" + markDefaults + "}}";
}
