using System.Collections.Immutable;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Xml.Linq;
using Microsoft.Graphics.Canvas;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Editing;
using Windows.Foundation;

namespace TinyClips.App.Tests;

public sealed class ScreenshotReplacementRenderTests
{
    [Fact]
    public void ImageUploadsAreSharedOnlyWithinOneRenderAndBySourceIdentity()
    {
        var pixels = new ScreenshotBackgroundPixels([0, 0, 255, 255], 1, 1);
        var mark = new ScreenshotAnnotation { Tool = EditTool.Image, ImagePixels = pixels }.CaptureSnapshot();
        var device = CanvasDevice.GetSharedDevice();
        using var otherRender = new EditorController.ImageBitmapCache(device);
        CanvasBitmap shared;
        using (var render = new EditorController.ImageBitmapCache(device))
        {
            shared = render.Get(mark);
            Assert.Same(shared, render.Get(mark with { Rotation = 90, Bounds = new Rect(5, 6, 10, 20) }));
            Assert.NotSame(shared, render.Get(mark with { ImagePixels = pixels with { } }));
            Assert.NotSame(shared, otherRender.Get(mark));
        }
        Assert.Throws<ObjectDisposedException>(() => shared.GetPixelBytes());
        Assert.Equal(pixels.BgraPixels, otherRender.Get(mark).GetPixelBytes());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(24, 2)]
    public void ImagePreviewCanToggleBlurredShadowAtDisplayScale(int radius, int scale)
    {
        var mark = new ScreenshotAnnotation
        {
            Tool = EditTool.Image, Bounds = new(8, 8, 960, 540),
            ImagePixels = new(Enumerable.Repeat((byte)255, 1920 * 1080 * 4).ToArray(), 1920, 1080),
        };
        using var preview = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), 976 * scale, 556 * scale, 96);
        using var bitmap = EditorController.ImageBitmap(preview, mark.CaptureSnapshot());
        foreach (var (enabled, opacity) in new[] { (false, 1d), (true, 1d), (true, .5), (true, 0d), (false, .5) })
        {
            mark.ImageAppearance = new() { Opacity = opacity, CornerRadius = radius, DropShadow = new(Enabled: enabled) };
            using (var ds = preview.CreateDrawingSession())
            {
                ds.Clear(Microsoft.UI.Colors.Transparent);
                ds.Transform = System.Numerics.Matrix3x2.CreateScale(scale);
                EditorController.DrawImageAnnotation(ds, mark.CaptureSnapshot(), bitmap);
            }
            var shadow = preview.GetPixelColors(969 * scale, 270 * scale, 1, 1)[0];
            var center = preview.GetPixelColors(480 * scale, 270 * scale, 1, 1)[0];
            Assert.Equal(enabled && opacity > 0, shadow.A > 20);
            Assert.InRange(Math.Abs(center.A - opacity * 255), 0, 1);
        }
    }

    [Fact]
    public async Task ImageUsesRotationRoundedAlphaAndCanvasShadowBelowSolidMasks()
    {
        const int width = 160, height = 120;
        var pixels = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        var image = new ScreenshotAnnotation
        {
            Tool = EditTool.Image, Bounds = new Rect(20, 40, 80, 40), Rotation = 90,
            ImageAppearance = new() { CornerRadius = 15, DropShadow = new(true, 0, .5, 50, 0) },
            ImagePixels = new(Enumerable.Range(0, 80 * 40)
                .SelectMany(i => i % 80 < 40 ? new byte[] { 0, 0, 255, 255 } : new byte[4]).ToArray(), 80, 40),
        };
        var mask = new ScreenshotAnnotation { Tool = EditTool.Redact, RedactStyle = RedactionStyle.Solid, Bounds = new(58, 38, 4, 4) };
        using var rendered = await EditorController.RenderAnnotationsAsync(pixels, width, height,
            [mask.CaptureSnapshot(), image.CaptureSnapshot()], TestContext.Current.CancellationToken);
        rendered.CopyToBuffer(pixels.AsBuffer());
        byte[] Pixel(int x, int y) => pixels.AsSpan((y * width + x) * 4, 4).ToArray();
        var white = new byte[] { 255, 255, 255, 255 };
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(50, 40));
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, Pixel(60, 40));
        Assert.Equal(white, Pixel(41, 21));
        Assert.Equal(white, Pixel(60, 80));
        Assert.InRange((int)Pixel(110, 40)[0], 125, 130);
        Assert.Equal(white, Pixel(110, 80));
    }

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

    [Theory]
    [InlineData("rectangle", "arrow")]
    [InlineData("ellipse", "line")]
    [InlineData("diamond", "line")]
    public async Task CustomStrokeAndTranslucentFillRotateTogetherAndLevelStrokesUseTheirFullThickness(string shape, string stroke)
    {
        const int width = 400, height = 200;
        var input = System.Text.Json.Nodes.JsonNode.Parse($$$"""
            [{"type":"{{{shape}}}","style":"lagoon","lineWidth":10,"fillColor":"#80112233",
              "bounds":{"x":20,"y":60,"width":120,"height":80},
              "strokeGradient":{"start":"#FF0000","end":"#0000FF","angle":0},
              "fillGradient":{"start":"#00FF00","end":"#000000","angle":90}},
             {"type":"{{{stroke}}}","color":"#80FF0000","lineWidth":20,
              "bounds":{"x":170,"y":90,"width":200,"height":0},"points":[{"x":370,"y":90},{"x":170,"y":90}],
              "strokeGradient":{"start":"#FF0000","end":"#0000FF","angle":90}}]
            """);
        var marks = TinyClips.Core.Automation.AutomationAnnotationParser.Parse(input, width, height);
        marks[0].Rotation = 90;
        var pixels = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        using var rendered = await EditorController.RenderAnnotationsAsync(pixels, width, height,
            marks.Select(mark => mark.CaptureSnapshot()).ToImmutableArray(), TestContext.Current.CancellationToken);
        rendered.CopyToBuffer(pixels.AsBuffer());
        (int B, int G, int R) Pixel(int x, int y)
        {
            var offset = (y * width + x) * 4;
            return (pixels[offset], pixels[offset + 1], pixels[offset + 2]);
        }
        Assert.True(Pixel(80, 40).R > 230 && Pixel(80, 160).B > 230);
        Assert.True(Pixel(105, 100).G > Pixel(55, 100).G + 45);
        Assert.InRange(Pixel(105, 100).R, 125, 130);
        Assert.InRange(Pixel(310, 90).G, 125, 130);
        Assert.True(Pixel(310, 83).R > Pixel(310, 96).R + 45);
        Assert.True(Pixel(310, 96).B > Pixel(310, 83).B + 45);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovedFieldMustBeCoveredAtItsNewPositionBeforeTheLensSamplesIt(bool overlappingBlur)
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
        var marks = repaired.Add(tiny);
        if (overlappingBlur) marks = marks.Add(repaired[1] with { RedactStyle = RedactionStyle.Blur, Bounds = new Rect(110, 74, 6, 12) });
        var flat = await RenderAsync(marks);
        var black = new byte[] { 0, 0, 0, 255 };
        Assert.Equal(black, Pixel(flat, 0));   // subpixel, partly outside
        Assert.Equal(black, Pixel(flat, 113)); // solid cover above the blur
        Assert.Equal(black, Pixel(flat, 117)); // repaired mask, outside the blur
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
    public async Task LensMagnifiesABlurRedactionAsDrawnInsteadOfBlackOrTheOriginal()
    {
        const int width = 200, height = 160;
        var source = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        // A sharp red stripe inside the redaction. The lens maps source x=112 to output x=124, outside the mask.
        for (var y = 0; y < height; y++)
        for (var x = 112; x < 114; x++)
        {
            source[(y * width + x) * 4] = 0;
            source[(y * width + x) * 4 + 1] = 0;
        }
        var lens = new ScreenshotAnnotation { Tool = EditTool.Magnify, Bounds = new Rect(50, 50, 100, 100), Lens = new(2, false) };
        var mask = new ScreenshotAnnotation { Tool = EditTool.Redact, RedactStyle = RedactionStyle.Blur, Redaction = RedactionLevel.Heavy, Bounds = new Rect(80, 0, 40, 160) };
        using var rendered = await EditorController.RenderAnnotationsAsync(source, width, height,
            [lens.CaptureSnapshot(), mask.CaptureSnapshot()], TestContext.Current.CancellationToken);
        var output = new byte[source.Length];
        rendered.CopyToBuffer(output.AsBuffer());
        byte[] Pixel(int x) => output.AsSpan((100 * width + x) * 4, 4).ToArray();

        // Blurred white, not an opaque black mask.
        Assert.All(Pixel(135)[..3], channel => Assert.True(channel > 150, $"lens shows {channel}, expected blurred white"));
        // The stripe is blurred into its surroundings, never magnified sharp.
        Assert.True(Pixel(125)[1] > 100, $"lens shows the original red stripe ({Pixel(125)[1]})");
    }

    [Fact]
    public async Task LensDoesNotCompositeATranslucentBlurOverTheSharpOriginal()
    {
        const int width = 200, height = 160;
        var source = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            source[(y * width + 118) * 4 + 2] = 255;
            source[(y * width + 118) * 4 + 3] = 255;
        }
        var lens = new ScreenshotAnnotation { Tool = EditTool.Magnify, Bounds = new Rect(50, 50, 100, 100), Lens = new(2, false) };
        var blur = new ScreenshotAnnotation { Tool = EditTool.Redact, RedactStyle = RedactionStyle.Blur, Redaction = RedactionLevel.Heavy, Bounds = new Rect(80, 0, 40, 160) };
        using var rendered = await EditorController.RenderAnnotationsAsync(source, width, height,
            [lens.CaptureSnapshot(), blur.CaptureSnapshot()], TestContext.Current.CancellationToken);
        var output = new byte[source.Length];
        rendered.CopyToBuffer(output.AsBuffer());
        var offset = (100 * width + 136) * 4;
        Assert.Equal(255, output[offset + 3]);
        Assert.InRange(output[offset + 2], 1, 80);
    }

    [Fact]
    public async Task SolidOutsideLensSampleStillProtectsTheInputToAnOverlappingBlur()
    {
        const int width = 200, height = 160;
        var source = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        var lens = new ScreenshotAnnotation { Tool = EditTool.Magnify, Bounds = new Rect(50, 50, 100, 100), Lens = new(2, false) };
        var blur = new ScreenshotAnnotation { Tool = EditTool.Redact, RedactStyle = RedactionStyle.Blur, Redaction = RedactionLevel.Heavy, Bounds = new Rect(100, 0, 35, 160) };
        var solid = new ScreenshotAnnotation { Tool = EditTool.Redact, RedactStyle = RedactionStyle.Solid, Bounds = new Rect(130, 0, 5, 160) };
        Assert.True(lens.Lens.SampleRegion(lens.Bounds, width, height).Right <= solid.Bounds.Left);
        var baseline = await RenderAsync();
        for (var y = 0; y < height; y++)
        for (var x = 130; x < 135; x++)
            source[(y * width + x) * 4 + 1] = 0;
        Assert.Equal(baseline, await RenderAsync());

        async Task<byte[]> RenderAsync()
        {
            using var rendered = await EditorController.RenderAnnotationsAsync(source, width, height,
                [lens.CaptureSnapshot(), solid.CaptureSnapshot(), blur.CaptureSnapshot()], TestContext.Current.CancellationToken);
            var output = new byte[source.Length];
            rendered.CopyToBuffer(output.AsBuffer());
            return output.AsSpan((100 * width + 136) * 4, 10 * 4).ToArray();
        }
    }

    [Fact]
    public void MovingLensAcceptsIntermediateFramesButSettledLensRequiresTheExactRequest()
    {
        var lens = new MagnifyLens(2, false);
        var before = new Rect(10, 10, 100, 100);
        var after = new Rect(40, 10, 100, 100);
        var mask = new EditorController.LensRedaction(new Rect(100, 50, 5, 5), RedactionLevel.Medium, RedactionStyle.Blur);
        var rendered = new EditorController.LensPreview(before, lens, 116,
            [mask], CancellationToken.None, IsInteractive: true) { SampleRegion = lens.SampleRegion(before, 200, 200) };
        var moving = rendered with { Bounds = after, SampleRegion = lens.SampleRegion(after, 200, 200) };
        var settled = moving with { IsInteractive = false };

        Assert.Empty(rendered.SampledRedactions);
        Assert.Equal(mask, Assert.Single(moving.SampledRedactions));
        Assert.True(moving.CanUseCompletedFrame(rendered));
        Assert.False(settled.CanUseCompletedFrame(moving));
        Assert.True(settled.CanUseCompletedFrame(settled));
    }

    [Fact]
    public void MovingLensRejectsFramesFromOlderRedactionsOrDocuments()
    {
        using var document = new CancellationTokenSource();
        var mask = new EditorController.LensRedaction(new Rect(20, 20, 5, 5), RedactionLevel.Medium, RedactionStyle.Blur);
        var rendered = new EditorController.LensPreview(new Rect(10, 10, 100, 100), MagnifyLens.Default, 116,
            [mask], document.Token, IsInteractive: true);
        var moving = rendered with { Bounds = new Rect(12, 10, 100, 100) };

        Assert.False((moving with { Redactions = [mask with { Style = RedactionStyle.Solid }] }).CanUseCompletedFrame(rendered));
        Assert.False((moving with { Document = CancellationToken.None }).CanUseCompletedFrame(rendered));
        document.Cancel();
        Assert.False(moving.CanUseCompletedFrame(rendered));
    }

    [Fact]
    public void RedactionDragPausesOnlyAfterChangingTheLensSampleAndStaysPausedUntilRelease()
    {
        var lens = new MagnifyLens(2, true);
        var bounds = new Rect(50, 50, 100, 100);
        var region = lens.SampleRegion(bounds, 200, 200);
        var clear = new EditorController.LensPreview(bounds, lens, 116, [], CancellationToken.None, IsInteractive: false);
        var mask = new EditorController.LensRedaction(new Rect(62, 90, 12, 20), RedactionLevel.Medium, RedactionStyle.Blur);
        var touching = mask with { Bounds = new Rect(62.5, 90, 12, 20) };

        Assert.False(mask.IntersectsSample(region));
        Assert.False(clear.ShouldPauseForRedactionDrag(clear, alreadyPaused: false));
        Assert.True(touching.IntersectsSample(region));
        var covered = clear with { Redactions = [touching] };
        Assert.True(covered.ShouldPauseForRedactionDrag(clear, alreadyPaused: false));
        Assert.True(clear.ShouldPauseForRedactionDrag(previous: null, alreadyPaused: true));
        Assert.False(clear.CanUseCompletedFrame(covered));
        Assert.True(clear.CanUseCompletedFrame(clear));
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
            Control("EditorProposalPlacement").Elements().Select(e => e.LocalizedAttr("Content")));
    }
}
