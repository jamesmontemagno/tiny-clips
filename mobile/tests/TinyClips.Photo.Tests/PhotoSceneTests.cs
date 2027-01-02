using SkiaSharp;
using TinyClips.Core.Capture;

namespace TinyClips.Photo.Tests;

public class PhotoSceneTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static PhotoAsset Source(SKColor secret, int width = 320, int height = 200)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(SKColors.CornflowerBlue);
        using var paint = new SKPaint { Color = secret };
        surface.Canvas.DrawRect(SKRect.Create(102, 90, 18, 20), paint);
        surface.Canvas.DrawRect(SKRect.Create(0, 0, 15, height), paint);
        using var snapshot = surface.Snapshot();
        using var data = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        return PhotoAsset.Decode(data.ToArray());
    }

    internal static PhotoScene Protected(SKColor secret)
    {
        var scene = PhotoScene.Open(Source(secret)) with { Crop = new(15, 20, 230, 165) };
        var solid = PhotoTools.Template(scene, EditTool.Redact) with { Bounds = new(102.4, 90.2, 17.4, 19.6) };
        var lens = PhotoTools.Template(scene, EditTool.Magnify) with { Bounds = new(56, 45, 132, 132) };
        var edge = lens with { Bounds = new(-5, 30, 52, 52), Lens = new(1, false) };
        var blur = solid with { RedactStyle = RedactionStyle.Blur, Bounds = new(92, 84, 46, 29) };
        return scene.Put(Layer.Create(lens)).Put(Layer.Create(edge)).Put(Layer.Create(blur)).Put(Layer.Create(solid));
    }

    [Fact]
    public void HiddenPixelsNeverAffectLensesBlurThumbnailRecognitionOrScaledExport()
    {
        var a = Protected(SKColors.White);
        var b = Protected(SKColors.Black);
        Assert.Equal(PhotoRenderer.RecognitionInput(a), PhotoRenderer.RecognitionInput(b));
        Assert.Equal(PhotoRenderer.Thumbnail(a, 96, Token), PhotoRenderer.Thumbnail(b, 96, Token));
        var options = new PhotoOutput(Percent: 81);
        using var first = SKBitmap.Decode(PhotoRenderer.Encode(a, options, Token));
        using var second = SKBitmap.Decode(PhotoRenderer.Encode(b, options, Token));
        Assert.Equal(186, first.Width);
        Assert.Equal(134, first.Height);
        Assert.Equal(first.Bytes, second.Bytes);
        Assert.Equal(SKColors.Black, first.GetPixel(77, 66));
    }

    [Fact]
    public void NewlyAppliedMasksInvalidateCachedLensAndCoverInsertedPixels()
    {
        var scene = Protected(SKColors.White);
        using var renderer = new PhotoRenderer();
        using var canvas = SKSurface.Create(new SKImageInfo(230, 165));
        renderer.Draw(canvas.Canvas, scene with { Layers = scene.Layers.RemoveAt(3) }, scene.Layout(), 1, token: Token);
        var overlay = PhotoTools.Template(scene, EditTool.Image) with { Bounds = new(100, 91, 30, 19) };
        scene = scene.Put(Layer.Create(overlay, Source(SKColors.Yellow)));
        renderer.Draw(canvas.Canvas, scene, scene.Layout(), 1, token: Token);
        using var result = canvas.Snapshot();
        using var bitmap = SKBitmap.FromImage(result);
        Assert.Equal(SKColors.Black, bitmap.GetPixel(99, 84));
        using var clean = SKBitmap.Decode(PhotoRenderer.Encode(scene, new(), Token));
        Assert.Equal(clean.Pixels, bitmap.Pixels);
    }

    [Fact]
    public void AddingASolidMaskInvalidatesLensesInSameSizeDraftThumbnails()
    {
        var masked = Protected(SKColors.White);
        var unmasked = masked with { Layers = masked.Layers.RemoveAt(3) };
        using var renderer = new PhotoRenderer();
        renderer.RenderThumbnail(unmasked, 96, Token);
        Assert.Equal(PhotoRenderer.Thumbnail(masked, 96, Token), renderer.RenderThumbnail(masked, 96, Token));
    }

    [Fact]
    public void ReplacementInSourceSpaceAndUndoNeverRestoreApproval()
    {
        var session = new PhotoSession(Protected(SKColors.White));
        var original = session.Scene;
        var next = Source(SKColors.Red, 680, 400);
        var proposal = original.Propose(next, ReplacementPlacement.FitAndCenter);
        session.Commit(original.Replace(next, proposal));
        Assert.Equal(new PixelRect(50, 40, 460, 330), session.Scene.Crop);
        Assert.Equal(224.8, session.Scene.Layers[^1].Mark.Bounds.X, 6);
        Assert.Throws<InvalidOperationException>(() => session.ForOutput(session.Revision));
        session.Approve(session.Revision);
        session.Commit(session.Scene with { Crop = null });
        session.Undo();
        Assert.True(session.NeedsReview);
        session.Undo();
        Assert.Same(original, session.Scene);
        session.Redo();
        Assert.True(session.NeedsReview);
    }

    [Fact]
    public void ReviewedMatchesMapBackThroughTheCropAndCommitTogetherWithoutRecognizedText()
    {
        var session = new PhotoSession(Protected(SKColors.Black));
        var scan = new PhotoRecognition(115, 165, [[new("secret", new(20, 40, 20, 10)), new("secret", new(60, 40, 20, 10))]]);
        var approved = scan.Find(session.Scene.Visible, "secret");
        Assert.Equal(2, approved.Length);
        Assert.Equal(new Rect(51, 58, 48, 14), approved[0].Bounds);
        var before = session.Scene;
        session.Commit(PhotoRecognition.Redact(session, 0, approved));
        Assert.All(session.Scene.Layers.Skip(before.Layers.Length), l =>
        {
            Assert.Equal(RedactionStyle.Solid, l.Mark.RedactStyle);
            Assert.Empty(l.Mark.Text);
        });
        session.Undo();
        Assert.Same(before, session.Scene);
        Assert.Throws<InvalidDataException>(() => PhotoRecognition.Redact(session, 0, approved));
    }

    [Fact]
    public void MobileOcrMaskCoversTheFirstAndLastGlyphWhenRecognitionUnderestimatesTheWidth()
    {
        // ML Kit measured x=171..434 on the emulator; the actual ink spanned x=165..438.
        var scan = new PhotoRecognition(800, 640, [[new("test@example.net", new(171, 156, 263, 39))]]);
        var mask = Assert.Single(scan.Find(new(0, 0, 800, 640))).Bounds;
        Assert.True(mask.Left <= 165 && mask.Right >= 439);
        Assert.True(mask.Top <= 162 && mask.Bottom >= 194);
    }

    [Theory]
    [InlineData(EditTool.Pen, 0)]
    [InlineData(EditTool.Pen, 45)]
    [InlineData(EditTool.Arrow, 0)]
    public void DrawingBesideAWideStrokeDoesNotGrabIt(EditTool tool, double degrees)
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 1000, 1000));
        var template = PhotoTools.Template(scene, tool) with { Thickness = 256 };
        var mark = PhotoTools.Place(scene, template, new(100, 500), new(900, 500));
        var layer = Layer.Create(PhotoTools.Rotate(mark, degrees));
        scene = scene.Put(layer);
        PointD At(double y) => RotatableAnnotationGeometry.Rotate(new(300, y), mark.Bounds.Center, degrees);
        Assert.Same(layer, scene.FindBody(tool, layer, At(500)));
        Assert.Null(scene.FindBody(tool, layer, At(700)));
        Assert.Same(layer, scene.FindBody(EditTool.Select, null, At(700)));
    }

    [Fact]
    public void PenDotMovesOnlyNearTheDrawnCircle()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 512, 512));
        var pen = PhotoTools.Template(scene, EditTool.Pen) with { Thickness = 256 };
        var dot = Layer.Create(PhotoTools.Place(scene, pen, new(256, 256), new(256, 256)));
        scene = scene.Put(dot);
        Assert.Same(dot, scene.FindBody(EditTool.Pen, dot, new(386, 256)));
        Assert.Null(scene.FindBody(EditTool.Pen, dot, new(361, 361)));
    }

    [Fact]
    public void RotatedShapeMovesFromItsInteriorButOnlyGrabsOutsideInkIfPresent()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 768, 768));
        var shape = PhotoTools.Template(scene, EditTool.Shape) with
            { Bounds = new(256, 256, 256, 256), Rotation = 45, Thickness = 256, StrokeAlignment = StrokeAlignment.Center };
        var layer = Layer.Create(shape);
        scene = scene.Put(layer);
        var point = RotatableAnnotationGeometry.Rotate(new(56, 384), shape.Bounds.Center, 45);
        Assert.Same(layer, scene.FindBody(EditTool.Shape, layer, shape.Bounds.Center));
        Assert.Null(scene.FindBody(EditTool.Shape, layer, point));
        layer = layer with { Mark = shape with { StrokeAlignment = StrokeAlignment.Outside } };
        Assert.Same(layer, scene.Put(layer).FindBody(EditTool.Shape, layer, point));
    }

    [Fact]
    public void SelectHitsARotatedMiterAboveAnotherLayerWhenOnlyTheTipIsVisible()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 1200, 1000)) with { Crop = new(980, 350, 200, 400) };
        var below = Layer.Create(PhotoTools.Template(scene, EditTool.Shape) with { Bounds = scene.Image, FillColor = Color.White });
        var triangle = Layer.Create(PhotoTools.Template(scene, EditTool.Shape, ShapeKind.Triangle) with
        {
            Bounds = new(400, 350, 200, 400), Rotation = 90, Color = Color.Black,
            Thickness = 256, LineJoin = StrokeJoin.Miter, StrokeAlignment = StrokeAlignment.Center,
        });
        scene = scene.Put(below).Put(triangle);
        using var png = SKBitmap.Decode(PhotoRenderer.Encode(scene, new(), Token));
        Assert.Equal(SKColors.Black, png.GetPixel(100, 200));
        Assert.Equal(SKColors.White, png.GetPixel(100, 300));
        Assert.Same(triangle, scene.FindBody(EditTool.Shape, triangle, new(1080, 550)));
        Assert.Same(triangle, scene.FindBody(EditTool.Select, null, new(1080, 550)));
        Assert.Same(below, scene.FindBody(EditTool.Select, null, new(1080, 650)));
    }

    [Fact]
    public void DrawingInTheGapOfAnOpenCheckmarkDoesNotGrabIt()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 800, 800));
        var shape = PhotoTools.Template(scene, EditTool.Shape, ShapeKind.Checkmark) with { Bounds = scene.Image, Thickness = 256 };
        var layer = Layer.Create(shape);
        scene = scene.Put(layer);
        Assert.Same(layer, scene.FindBody(EditTool.Shape, layer, new(288, 720)));
        Assert.Null(scene.FindBody(EditTool.Shape, layer, new(288, 400)));
    }

    [Fact]
    public void TinyImageFitsFullStrokeUnlessClippingIsRequested()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 64, 64));
        var line = PhotoTools.Template(scene, EditTool.Line) with { Color = Color.Black, Thickness = 256 };
        scene = scene.Put(Layer.Create(PhotoTools.Segment(line, new(8, 32), new(56, 32), false)));
        using var output = SKBitmap.Decode(PhotoRenderer.Encode(scene, new(), Token));
        Assert.Equal(256, Enumerable.Range(0, output.Height).Count(y => output.GetPixel(output.Width / 2, y) == SKColors.Black));
        // This pixel is just inside the round cap, but outside an eight-segment approximation.
        var image = scene.Layout().ImageBounds;
        Assert.Equal(SKColors.Black, output.GetPixel((int)image.Left + 8 - 125, (int)image.Top + 32 + 24));
        using var preview = SKBitmap.Decode(PhotoRenderer.Thumbnail(scene, token: Token));
        Assert.Equal(output.Bytes, preview.Bytes);

        var canvas = scene.Style.Canvas with { Frame = scene.Style.Canvas.Frame with { Expand = false } };
        Assert.Equal(new SizeD(64, 64), (scene with { Style = scene.Style with { Canvas = canvas } }).Layout().FrameSize);
        Assert.Equal(new SizeD(56, 56), (scene with { Crop = new(4, 4, 56, 56) }).Layout().FrameSize);
    }

    [Fact]
    public void FitAndCenterKeepsAllTheInkWhenReplacementScalesAStrokePastThePickerLimit()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 6, 6));
        var line = PhotoTools.Template(scene, EditTool.Line) with
            { Color = Color.Black, Thickness = 256, StartCap = StrokeCap.Butt, EndCap = StrokeCap.Butt };
        scene = scene.Put(Layer.Create(PhotoTools.Segment(line, new(1, 3), new(5, 3), false)));
        var larger = Source(SKColors.White, 150, 150);
        var fitted = scene.Replace(larger, scene.Propose(larger, ReplacementPlacement.FitAndCenter));
        using var png = SKBitmap.Decode(PhotoRenderer.Encode(fitted, new(), Token));
        Assert.Equal(6400, Enumerable.Range(0, png.Height).Count(y => png.GetPixel(75, y) == SKColors.Black));
        Assert.Equal((150, 6416), (png.Width, png.Height));
        Assert.Equal(0, png.GetPixel(75, 0).Alpha);
        Assert.Equal(0, png.GetPixel(75, png.Height - 1).Alpha);
    }

    [Fact]
    public void RotatingACircleDoesNotExpandTheFrameToItsRotatedBox()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 512, 512));
        var circle = PhotoTools.Template(scene, EditTool.Shape, ShapeKind.Ellipse) with
            { Color = Color.Black, Bounds = scene.Image, Thickness = 256, StrokeAlignment = StrokeAlignment.Center };
        var layer = Layer.Create(circle);
        var flat = scene.Put(layer).Layout().FrameSize;
        var rotated = scene.Put(layer with { Mark = circle with { Rotation = 45 } });
        using var png = SKBitmap.Decode(PhotoRenderer.Encode(rotated, new(), Token));
        Assert.InRange(png.Width, flat.Width - 2, flat.Width + 2);
        Assert.InRange(png.Height, flat.Height - 2, flat.Height + 2);
        Assert.Equal(0, png.GetPixel(png.Width / 2, 0).Alpha);
        Assert.Equal(SKColors.Black, png.GetPixel(png.Width / 2, 12));
    }

    [Theory]
    [InlineData(EditTool.Shape)]
    [InlineData(EditTool.Arrow)]
    public void RotationAndBendCannotCountAsStrokeWidthOnANarrowImage(EditTool tool)
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 12_000, 64));
        var mark = PhotoTools.Template(scene, tool) with { Thickness = 2, StrokeAlignment = StrokeAlignment.Center };
        mark = tool == EditTool.Arrow
            ? PhotoTools.Segment(mark with { Arrow = mark.Arrow with { Bend = 0.5 } }, new(1000, 32), new(11_000, 32), false)
            : mark with { Bounds = new(1000, 22, 10_000, 20), Rotation = 90 };
        using var png = SKBitmap.Decode(PhotoRenderer.Encode(scene.Put(Layer.Create(mark)), new(), Token));
        Assert.Equal(12_000, png.Width);
        Assert.InRange(png.Height, 128, 194);
    }

    private static Layer PressurePen(PhotoScene scene)
    {
        var pen = PhotoTools.Template(scene, EditTool.Pen) with { Color = Color.Black, Thickness = 256 };
        var samples = Enumerable.Range(0, 301).Select(i => PhotoTools.Vector(new(300 + i * 10, 32))).ToArray();
        return Layer.Create(PhotoTools.Place(scene, pen, new(300, 32), new(3300, 32), samples));
    }

    [Fact]
    public void ExpandedFrameIncludesPressureBeyondTheNominalPenWidth()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 3600, 64));
        scene = scene.Put(PressurePen(scene));
        using var output = SKBitmap.Decode(PhotoRenderer.Encode(scene, new(), Token));
        Assert.Equal(SKColors.Black, output.GetPixel(1800, output.Height / 2 + 130));
        Assert.Equal(0, output.GetPixel(1800, 0).Alpha);
        Assert.Equal(0, output.GetPixel(1800, output.Height - 1).Alpha);
    }

    [Fact]
    public void CroppedPressureInkCanBeSelectedUntilTheStrokeIsTooThinToReachTheCrop()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 3600, 300));
        var layer = PressurePen(scene);
        scene = scene.Put(layer) with { Crop = new(1600, 161, 400, 100) };
        using var png = SKBitmap.Decode(PhotoRenderer.Encode(scene, new(), Token));
        Assert.Equal(SKColors.Black, png.GetPixel(200, 1));
        var point = new PointD(1800, 162);
        Assert.Same(layer, scene.FindBody(EditTool.Select, null, point));
        Assert.Same(layer, scene.FindBody(EditTool.Pen, layer, point));
        var thin = layer with { Mark = layer.Mark with { Thickness = 160 } };
        Assert.Null(scene.Put(thin).FindBody(EditTool.Select, null, point));
    }

    [Fact]
    public void ExpandedWideStrokesStillRespectOutputLimits()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 16_380, 32));
        var pen = PhotoTools.Template(scene, EditTool.Pen) with { Thickness = 256 };
        scene = scene.Put(Layer.Create(PhotoTools.Place(scene, pen, new(0, 16), new(0, 16))));
        Assert.Throws<PhotoLimitException>(() => PhotoRenderer.Encode(scene, new(), Token));
        var canvas = scene.Style.Canvas with { Frame = scene.Style.Canvas.Frame with { Preset = ExportFramePreset.Square } };
        scene = scene with { Style = scene.Style with { Canvas = canvas } };
        Assert.Throws<PhotoLimitException>(() => PhotoRenderer.Encode(scene, new(Percent: 50), Token));
    }

    [Fact]
    public void ShapesStartEvenSidedAndCanStretchWithoutChangingOtherTools()
    {
        var scene = PhotoScene.Open(Source(SKColors.White));
        var shape = PhotoTools.Template(scene, EditTool.Shape, ShapeKind.Ellipse);
        var center = scene.Image.Center;
        var tap = PhotoTools.Place(scene, shape, center, center);
        Assert.Equal(tap.Bounds.Width, tap.Bounds.Height);
        Assert.Equal(center, ScreenshotCropFrame.VisualBounds(tap).Center);
        var end = new PointD(100, 80);
        Assert.Equal(new Rect(100, 40, 60, 60), PhotoTools.Place(scene, shape, center, end).Bounds);
        var free = new Rect(100, 80, 60, 20);
        Assert.Equal(free, PhotoTools.Place(scene, shape, center, end, snap: true, lockShape: false).Bounds);
        Assert.Equal(free, PhotoTools.Place(scene, PhotoTools.Template(scene, EditTool.Redact), center, end).Bounds);
    }

    [Fact]
    public void RelockingAStretchedShapeKeepsItsExactRatioAndOppositeCorner()
    {
        var bounds = new RectD(40, 60, 33.6, 21.2);
        var resized = ScreenshotImageGeometry.Resize(bounds, 20, false, false, new(113, 122), bounds.Width, bounds.Height, true);
        Assert.True(resized.Width > bounds.Width);
        Assert.Equal(bounds.Width / bounds.Height, resized.Width / resized.Height, 10);
        var before = RotatableAnnotationGeometry.Corners(bounds, 20)[0];
        var after = RotatableAnnotationGeometry.Corners(resized, 20)[0];
        Assert.Equal(before.X, after.X, 10);
        Assert.Equal(before.Y, after.Y, 10);
    }

    [Fact]
    public void DuplicatingAStepAdvancesTheNumberWithoutJumpingAboveOtherLayers()
    {
        var scene = PhotoScene.Open(Source(SKColors.White));
        var first = Layer.Create(PhotoTools.Place(scene, PhotoTools.Template(scene, EditTool.Counter), new(100, 60), new(100, 60)));
        var other = Layer.Create(first.Mark with { Number = 5 });
        var result = scene.Put(first).Put(other).Duplicate(first, out var selected);
        Assert.Equal(selected, result.Layers[1].Id);
        Assert.NotEqual(first.Id, selected);
        Assert.Equal([1, 6, 5], result.Layers.Select(l => l.Mark.Number).ToArray());
        Assert.Equal(7, PhotoTools.Template(result, EditTool.Counter).Number);
    }

    [Fact]
    public void ConvertingAndResizingTextKeepsTheNewTipAndBodyInsideTheCrop()
    {
        var scene = PhotoScene.Open(Source(SKColors.White, 680, 400)) with { Crop = new(180, 120, 300, 250) };
        var label = PhotoText.Place(PhotoTools.Template(scene, EditTool.Text) with { Text = "Here" }, new(192, 132), scene.Visible);
        var bubble = PhotoText.Edit(label, label with { Tool = EditTool.Callout,
            TextBoxStyle = PhotoTools.Template(scene, EditTool.Callout).TextBoxStyle }, scene);
        Assert.True(bubble.Bounds.Left >= 180 && bubble.Bounds.Top >= 120);
        var tip = Assert.Single(bubble.Points);
        var resized = PhotoTools.Resize(bubble, bubble.Bounds with { Width = 140 });
        var final = PhotoText.Edit(bubble, resized, scene);
        Assert.Equal(140, final.Bounds.Width);
        Assert.Equal(tip, Assert.Single(final.Points));
        Assert.True(final.Bounds.Left >= 180 && final.Bounds.Right <= 480);
    }

    [Fact]
    public void GradientsSpanTheFrameAndOffsetShapeInPixels()
    {
        var scene = PhotoScene.Open(Source(SKColors.White));
        var canvas = scene.Style.Canvas with { Backdrop = LookBackdrop.Gradient, Primary = Color.Black,
            Secondary = Color.White, Direction = 0, Padding = 20 };
        var shape = PhotoTools.Template(scene, EditTool.Shape) with { Bounds = new(80, 40, 120, 80),
            FillGradient = new(Color.Black, Color.White, 90) };
        scene = scene.Put(Layer.Create(shape)) with { Style = scene.Style with { Canvas = canvas } };
        using var bitmap = SKBitmap.Decode(PhotoRenderer.Encode(scene, new(), Token));
        Assert.InRange((int)bitmap.GetPixel(90, 8).Red, 62, 66);
        Assert.InRange((int)bitmap.GetPixel(270, 8).Red, 190, 194);
        Assert.InRange((int)bitmap.GetPixel(160, 80).Red, 62, 66);
        Assert.InRange((int)bitmap.GetPixel(160, 120).Red, 190, 194);
    }

    [Fact]
    public void BrowsingBackgroundsKeepsTheLastPaintAndApplyingIsOneUndoStep()
    {
        var session = new PhotoSession(Protected(SKColors.White));
        var original = session.Scene;
        var edit = new PhotoBackgroundEdit(original);
        edit.Select(LookBackdrop.Keep);
        Assert.Equal(original, edit.Preview);
        edit.Use(ScreenshotPalette.Gradients.First(p => p.Id == "ocean"));
        edit.Canvas = edit.Canvas with { Direction = 90, Padding = 25 };
        var gradient = edit.Preview;
        edit.Select(LookBackdrop.Keep);
        Assert.Equal(gradient, edit.Preview);
        var image = Source(SKColors.Yellow);
        edit.Use(image);
        edit.Select(LookBackdrop.Gradient);
        Assert.Equal(gradient, edit.Preview);
        edit.Use(ScreenshotPalette.Gradients.First(p => p.Id == "sunset"));
        Assert.Equal(90, edit.Canvas.Direction);
        Assert.Equal(25, edit.Canvas.Padding);
        edit.Select(LookBackdrop.Keep);
        Assert.Same(image, edit.Preview.Backdrop);
        edit.Use(ScreenshotPalette.Solids.First(p => p.Id == "mint"));
        session.Commit(edit.Preview);
        using var bitmap = SKBitmap.Decode(PhotoRenderer.Encode(session.Scene, new(), Token));
        Assert.Equal(new SKColor(105, 219, 158), bitmap.GetPixel(4, 4));
        session.Undo();
        Assert.Same(original, session.Scene);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public void SpotlightCanTintTheFrameOrOnlyTheOpaquePartsOfThePhoto()
    {
        using var pixels = new SKBitmap(80, 40);
        pixels.Erase(SKColors.Transparent);
        pixels.SetPixel(65, 18, SKColors.White);
        using var data = pixels.Encode(SKEncodedImageFormat.Png, 100);
        var scene = PhotoScene.Open(PhotoAsset.Decode(data.ToArray()));
        var canvas = scene.Style.Canvas with { Backdrop = LookBackdrop.Solid, Primary = Color.White, Padding = 10 };
        scene = scene with { Style = scene.Style with { Canvas = canvas } };
        var light = PhotoTools.Template(scene, EditTool.Spotlight) with { Bounds = new(20, 10, 30, 20),
            Spotlight = SpotlightStyle.Default with { IncludeBackground = false, Opacity = 0.5 } };
        using var local = SKBitmap.Decode(PhotoRenderer.Encode(scene.Put(Layer.Create(light)), new(), Token));
        Assert.Equal(SKColors.White, local.GetPixel(70, 28));
        Assert.InRange((int)local.GetPixel(75, 28).Red, 126, 128);

        canvas = canvas with { Backdrop = LookBackdrop.None, Primary = null };
        scene = scene with { Style = scene.Style with { Canvas = canvas } };
        light = light with { Spotlight = light.Spotlight with { IncludeBackground = true } };
        using var full = SKBitmap.Decode(PhotoRenderer.Encode(scene.Put(Layer.Create(light)), new(), Token));
        Assert.Equal(128, full.GetPixel(5, 5).Alpha);
        Assert.Equal(0, full.GetPixel(40, 30).Alpha);
    }

    [Fact]
    public void CropDoesNotRescaleOrDiscardPathsAndLabels()
    {
        var scene = PhotoScene.Open(Source(SKColors.White));
        var arrow = PhotoTools.Template(scene, EditTool.Arrow) with { Arrow = ArrowShapeOptions.Tapered with { Bend = .3 } };
        scene = scene.Put(Layer.Create(PhotoTools.Place(scene, arrow, new(100, 60), new(155, 120))));
        var label = PhotoTools.Template(scene, EditTool.Callout, label: CalloutShape.Thought) with { Text = "Read this" };
        scene = scene.Put(Layer.Create(PhotoText.Place(label, new(170, 70), scene.Visible)));
        var crop = scene with { Crop = new(12, 15, 288, 170) };
        using var before = SKBitmap.Decode(PhotoRenderer.Encode(scene, new(), Token));
        using var after = SKBitmap.Decode(PhotoRenderer.Encode(crop, new(), Token));
        Assert.Equal(288, after.Width);
        Assert.Equal(170, after.Height);
        Assert.Contains(after.Pixels, p => p.Red > 160 && p.Green < 90);
        Assert.Equal(before.GetPixel(170, 70), after.GetPixel(158, 55));
        Assert.Equal(PhotoRenderer.Encode(scene, new(), Token), PhotoRenderer.Encode(crop with { Crop = null }, new(), Token));
    }
}
