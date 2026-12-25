using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class AnnotationGradientTests
{
    private static JsonObject Json(string value) => JsonNode.Parse(value)!.AsObject();
    private const string Stroke = """{"start":"#fF0000","end":"#0000FF","angle":123.5}""";
    private const string Fill = """{"start":"#00FF00","end":"#ABCDEF","angle":null}""";
    private static readonly AnnotationGradient Ink = new("#FF0000", "#0000FF", 123.5);
    private static readonly AnnotationGradient Inside = new("#00FF00", "#ABCDEF");

    [Fact]
    public void AutoFollowsEndpointsButDegreesSpanTheUnrotatedPixelBounds()
    {
        PointD tail = new(210, 20), tip = new(10, 20);
        Assert.Equal((tail, tip), AnnotationGradient.Axis(tail, tip, null, 12));
        Assert.Equal((tip, tail), AnnotationGradient.Axis(tail, tip, 360, 12));
        var across = AnnotationGradient.Axis(tail, tip, 90, 12);
        Assert.Equal(14, across.Start.Y, 9);
        Assert.Equal(26, across.End.Y, 9);
        // Both dimensions, not just a zero dimension, are at least the stroke width.
        var shortStroke = AnnotationGradient.Axis(new(10, 21), new(12, 25), 0, 10);
        Assert.Equal((new PointD(6, 23), new PointD(16, 23)), shortStroke);
        var diagonal = AnnotationGradient.Axis(new(10, 20), new(210, 60), 45);
        Assert.Equal(50, diagonal.Start.X, 9);
        Assert.Equal(-20, diagonal.Start.Y, 9);
        Assert.Equal(170, diagonal.End.X, 9);
        Assert.Equal(100, diagonal.End.Y, 9);
    }

    [Theory]
    [InlineData(null, 255)]
    [InlineData("#11223380", 128)]
    [InlineData("#11223300", 0)]
    public void ScreenshotStyleRoundTripsAndRestylesOnlyEligiblePaint(string? fill, int alpha)
    {
        var marks = Json($$"""{"ink":"#11111180","style":"berry","strokeGradient":{{Stroke}},"fillGradient":{{Fill}}}""");
        if (fill is not null) marks["fill"] = fill;
        var look = ScreenshotStylePalette.Expand(new JsonObject { ["marks"] = marks });
        Assert.False(ScreenshotStylePalette.IsCustomized(look));
        Assert.Equal(look.Tools, ScreenshotLookCatalog.DecodeToolDefaults(ScreenshotLookCatalog.EncodeToolDefaults(look.Tools)));
        Assert.Equal(Ink, look.Tools.Strokes.Arrow.StrokeGradient);
        Assert.Equal(Ink, look.Tools.Strokes.Line.StrokeGradient);
        Assert.Null(look.Tools.Strokes.Pen.StrokeGradient);
        Assert.Null(look.Tools.Strokes.Checkmark.FillGradient);
        var mark = new ScreenshotAnnotation { Tool = EditTool.Shape, Shape = ShapeKind.Heart };
        Assert.True(look.Tools.Restyle(mark, true));
        Assert.False(look.Tools.Restyle(mark, false));
        Assert.Equal((Ink, Inside), (mark.StrokeGradient, mark.FillGradient));
        Assert.Equal((128, alpha), ((int)mark.Color.A, (int)mark.FillColor.A));
        var snapshot = mark.CaptureSnapshot();
        Assert.True(ScreenshotLookTools.Default.Restyle(mark, true));
        Assert.Null(mark.StrokeGradient);
        Assert.Null(mark.FillGradient);
        mark.RestoreSnapshot(snapshot);
        Assert.Equal((Ink, Inside), (mark.StrokeGradient, mark.FillGradient));
    }

    [Fact]
    public void ScreenshotAgentUsesInkAlphaAndDefaultsGradientFillToOpaque()
    {
        var item = Json($$"""{"type":"star","bounds":{"x":0,"y":0,"width":20,"height":20},"color":"#80123456","style":"lagoon","strokeGradient":{{Stroke}},"fillGradient":{{Fill}}}""");
        var items = new JsonArray(item);
        var mark = Assert.Single(AutomationAnnotationParser.Parse(items, 20, 20));
        Assert.Equal((Ink, Inside), (mark.StrokeGradient, mark.FillGradient));
        Assert.Equal(128, mark.Color.A);
        Assert.Equal(255, mark.FillColor.A);
        item["fillColor"] = "#40123456";
        Assert.Equal(64, Assert.Single(AutomationAnnotationParser.Parse(items, 20, 20)).FillColor.A);
    }

    [Fact]
    public void TransferPortableStylesProjectAndClipboardKeepIndependentPaint()
    {
        var look = ScreenshotStylePalette.Expand(Json($$$"""{"marks":{"style":"berry","fill":"#12345680","strokeGradient":{{{Stroke}}},"fillGradient":{{{Fill}}}}}"""));
        var style = StudioStyleFromScreenshot.FromScreenshotLook(look).Style;
        var sample = StudioStyleSampleLayout.Compute(style, (mark, w, h) => StudioAnnotationGeometry.LayoutBox(mark, 100, 30, w, h));
        Assert.Equal(Ink.Angle, sample.Arrow!.Resolved.GradientAngle);
        Assert.Equal(Ink.End, sample.Line!.Resolved.GradientEnd);
        Assert.Equal(Inside, sample.Shape!.Resolved.FillGradient);
        var marks = StudioStyleFile.Read(StudioStyleFile.Write("Marks", null, style)).Style.Canvas.MarkDefaults!;
        Assert.Equal(Inside, marks.Shape!.FillGradient);
        Assert.Equal(Ink, marks.Line!.StrokeGradient);
        var line = new StudioAnnotation { Kind = "line" };
        Assert.Equal(Ink, (marks with { Line = null }).ApplyTo(line).StrokeGradient);
        Assert.Null((marks with { Line = new() { Fill = "#ABCDEF" } }).ApplyTo(line).StrokeGradient);
        Assert.Equal(Inside, (marks with { Line = new() { StrokeGradient = Inside } }).ApplyTo(line).StrokeGradient);
        Assert.Null(marks.ApplyTo(new() { Kind = "checkmark" }).FillGradient);
        var heart = marks.ApplyTo(new StudioAnnotation { Kind = "heart", Attach = StudioAnnotationAttach.Frame, End = 3 }) with
        {
            Fill = "#FFFF00", ShapeFill = "#001122", Style = StudioAnnotationStyle.Neon,
        };
        var project = new StudioProject
        {
            Id = "p", Sources = new() { Screen = new() { Width = 1000, Height = 500, Duration = 3 } },
            Canvas = new() { MarkDefaults = marks }, Overlays = new() { Annotations = [heart] },
        };
        var read = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project));
        Assert.Equal(Ink, read.Canvas.MarkDefaults!.Shape!.StrokeGradient);
        var copy = StudioAnnotationClipboard.Decode(StudioAnnotationClipboard.Encode(new(read.Overlays.Annotations[0], 3))).Annotation;
        Assert.True(StudioAnnotationGeometry.TryResolve(copy, 0, default, 1, 1000, 500, out var resolved));
        Assert.Equal((Ink.Start, Ink.End, Ink.Angle), (resolved.Fill, resolved.GradientEnd, resolved.GradientAngle));
        Assert.Null(resolved.OutlineColor);
        Assert.Equal((Inside, Inside.Start, 0.5), (resolved.FillGradient, resolved.ShapeFill, resolved.ShapeFillOpacity));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"start":"#AABBCCDD","end":"#123456"}""")]
    [InlineData("""{"start":"#ABCDEF","end":"000000"}""")]
    [InlineData("""{"start":"#ABCDEF","end":"#12345G"}""")]
    [InlineData("""{"start":"#ABCDEF","end":"#123456","angle":"90"}""")]
    [InlineData("""{"start":"#ABCDEF","end":"#123456","angle":true}""")]
    [InlineData("""{"start":"#ABCDEF","end":"#123456","angle":-0.1}""")]
    [InlineData("""{"start":"#ABCDEF","end":"#123456","angle":360.1}""")]
    [InlineData("""{"start":"#ABCDEF","end":"#123456","angle":1e999}""")]
    public void MalformedPaintIsRejectedByAgentsButNotFatalOnDisk(string bad)
    {
        var fields = new JsonObject { ["strokeGradient"] = JsonNode.Parse(bad), ["fillGradient"] = Json(Fill), ["style"] = "lagoon" };
        var item = fields.DeepClone().AsObject();
        item["type"] = "rectangle";
        item["bounds"] = Json("""{"x":0,"y":0,"width":20,"height":20}""");
        Invalid(() => AutomationAnnotationParser.ValidateStructure(new JsonArray(item)));
        Assert.Throws<ScreenshotStylePaletteException>(() => ScreenshotStylePalette.Expand(new JsonObject { ["marks"] = fields.DeepClone() }));
        var patch = new JsonObject { ["canvas"] = new JsonObject { ["markDefaults"] = new JsonObject { ["shape"] = fields.DeepClone() } } };
        Invalid(() => AutomationStudioStyles.ValidateMarkDefaults(patch));
        Invalid(() => AutomationStudioStyles.StyleFromParts("Test", patch));
        fields["kind"] = "rectangle";
        patch["overlays"] = new JsonObject { ["annotations"] = new JsonArray(fields) };
        Invalid(() => AutomationStudioTimeline.ValidateAnnotationLenses(patch));
        patch["id"] = "p";
        patch["sources"] = Json("""{"screen":{"width":1000,"height":500,"duration":3}}""");
        var project = StudioProjectJson.ReadProject(patch.ToJsonString());
        Assert.Null(project.Canvas.MarkDefaults!.Shape!.StrokeGradient);
        var mark = Assert.Single(project.Overlays.Annotations);
        Assert.Null(mark.StrokeGradient);
        Assert.Equal(StudioAnnotationStyle.Lagoon, mark.Style);
        Assert.Equal(Inside, mark.FillGradient);
        Assert.Equal(0.35, mark.ShapeFillOpacity);
    }

    [Theory]
    [InlineData("text", "strokeGradient")]
    [InlineData("pointer", "strokeGradient")]
    [InlineData("line", "fillGradient")]
    [InlineData("arrow", "fillGradient")]
    [InlineData("checkmark", "fillGradient")]
    [InlineData("xmark", "fillGradient")]
    public void WrongKindsAreInvalidEvenWhenTheStopsAreValid(string kind, string key)
    {
        var item = new JsonObject { ["type"] = kind, [key] = Json(Fill), ["bounds"] = Json("""{"x":0,"y":0,"width":20,"height":20}""") };
        Invalid(() => AutomationAnnotationParser.ValidateStructure(new JsonArray(item)));
        var annotation = new JsonObject { ["kind"] = kind, [key] = Json(Fill) };
        Invalid(() => AutomationStudioTimeline.ValidateAnnotationLenses(new JsonObject { ["overlays"] = new JsonObject { ["annotations"] = new JsonArray(annotation) } }));
        var patch = new JsonObject { ["canvas"] = new JsonObject { ["markDefaults"] = new JsonObject { [kind] = new JsonObject { [key] = Json(Fill) } } } };
        Invalid(() => AutomationStudioStyles.ValidateMarkDefaults(patch));
        Invalid(() => AutomationStudioStyles.StyleFromParts("Test", patch));
    }

    private static void Invalid(Action action) => Assert.Equal("invalid_params", Assert.Throws<AutomationException>(action).Code);
}
