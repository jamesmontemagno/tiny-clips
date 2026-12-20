using System.Text.Json.Nodes;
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
