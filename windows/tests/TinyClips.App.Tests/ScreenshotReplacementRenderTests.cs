using System.Collections.Immutable;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Xml.Linq;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Editing;
using Windows.Foundation;

namespace TinyClips.App.Tests;

public sealed class ScreenshotReplacementRenderTests
{
    [Theory]
    [InlineData("line")]
    [InlineData("arrow")]
    public async Task GradientFollowsReversedEndpointsAndLeavesShapeFillAlone(string kind)
    {
        const int width = 400, height = 200;
        var input = System.Text.Json.Nodes.JsonNode.Parse($$$"""
            [{"type":"{{{kind}}}","style":"lagoon","color":"#80FF0000","lineWidth":10,
              "bounds":{"x":170,"y":80,"width":200,"height":0},"points":[{"x":370,"y":80},{"x":170,"y":80}]},
             {"type":"rectangle","style":"berry","lineWidth":8,"fillColor":"#FFD500",
              "bounds":{"x":20,"y":40,"width":100,"height":100}}]
            """);
        var marks = TinyClips.Core.Automation.AutomationAnnotationParser.Parse(input, width, height);
        marks[1].Rotation = 90;
        var source = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        using var rendered = await EditorController.RenderAnnotationsAsync(source, width, height,
            marks.Select(mark => mark.CaptureSnapshot()).ToImmutableArray(), TestContext.Current.CancellationToken);
        rendered.CopyToBuffer(source.AsBuffer());
        byte[] Pixel(int x, int y) => source.AsSpan((y * width + x) * 4, 4).ToArray();
        Assert.True(Pixel(360, 80)[0] > Pixel(190, 80)[0] + 30);
        Assert.InRange((int)Pixel(190, 80)[2], 120, 150);
        Assert.True(Pixel(20, 130)[2] > Pixel(120, 50)[2] + 60);
        Assert.Equal(new byte[] { 0, 213, 255, 255 }, Pixel(70, 90));
    }

    [Fact]
    public async Task MovedFieldMustBeCoveredAtItsNewPositionBeforeTheLensSamplesIt()
    {
        var mask = new ScreenshotAnnotation { Tool = EditTool.Redact, RedactStyle = RedactionStyle.Solid, Bounds = new Rect(10, 37, 5, 6) };
        var lens = new ScreenshotAnnotation { Tool = EditTool.Magnify, Bounds = new Rect(25, 15, 50, 50), Lens = new(2, false) };
        const int width = 200, height = 160;
        var source = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        // The red field moved from x=10 to x=110, not x=20 as uniform scaling predicts.
        for (var y = 74; y < 86; y++)
        for (var x = 110; x < 120; x++)
        {
            source[Offset(x, y)] = 0;
            source[Offset(x, y) + 1] = 0;
        }
        var proposed = ScreenshotReplacement.Map(100, 80, null, [lens.CaptureSnapshot(), mask.CaptureSnapshot()],
            width, height, ReplacementPlacement.FitAndCenter);
        var preview = await RenderAsync(proposed.Marks);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(preview, 126));
        var repaired = proposed.Marks.SetItem(1, proposed.Marks[1] with { Bounds = new Rect(110, 74, 10, 12) });
        var tiny = proposed.Marks[1] with { Bounds = new Rect(-0.2, 79.8, 0.8, 0.6) };
        var flat = await RenderAsync(repaired.Add(tiny));
        var black = new byte[] { 0, 0, 0, 255 };
        Assert.Equal(black, Pixel(flat, 0));   // subpixel, partly outside
        Assert.Equal(black, Pixel(flat, 113)); // repaired mask
        Assert.Equal(black, Pixel(flat, 126)); // outside the mask, inside the lens
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(source, 113));

        static int Offset(int x, int y) => (y * width + x) * 4;
        static byte[] Pixel(byte[] pixels, int x) => pixels.AsSpan(Offset(x, 80), 4).ToArray();
        async Task<byte[]> RenderAsync(ImmutableArray<AnnotationSnapshot> marks)
        {
            using var rendered = await EditorController.RenderAnnotationsAsync(source, width, height, marks, TestContext.Current.CancellationToken);
            var output = new byte[source.Length];
            rendered.CopyToBuffer(output.AsBuffer());
            return output;
        }
    }

    [Fact]
    public void PreviewReviewAndRecoveryHaveDistinctAccessibleControls()
    {
        var markup = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "ScreenshotEditorWindow.xaml"));
        XElement Control(string id) => markup.Descendants().Single(e => (string?)e.Attribute("AutomationProperties.AutomationId") == id);
        foreach (var id in new[] { "EditorReplaceImageButton", "EditorReplaceFromFile", "EditorCaptureReplacement", "EditorReviewActualSize",
            "EditorReviewFind", "EditorCancelProposal", "EditorApplyProposal", "EditorOutsideMarks", "EditorPrivacyReview" })
            Assert.NotNull(Control(id));
        foreach (var id in new[] { "EditorPrivacyStatus", "EditorProposalDescription" })
            Assert.Equal("Polite", (string?)Control(id).Attribute("AutomationProperties.LiveSetting"));
        Assert.Equal(new[] { "Scale to fit and center", "Keep pixel sizes and positions" },
            Control("EditorProposalPlacement").Elements().Select(e => e.Value));
    }
}
