using System.Text.Json.Nodes;
using TinyClips.Core.Editing;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotImageTests
{
    [Fact]
    public async Task ClipboardReadsOnlyImageDataAndKeepsTransparency()
    {
        var token = TestContext.Current.CancellationToken;
        var text = new DataPackage();
        text.SetText("not an image");
        Assert.Null(await ScreenshotReplacementInput.ReadClipboardAsync(text.GetView(), 100, token));
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        byte[] pixels = [0, 0, 0, 0, 0, 0, 255, 255];
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, 2, 1, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        var clipboard = new DataPackage();
        clipboard.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        var content = clipboard.GetView();
        var inserted = await ScreenshotReplacementInput.ReadClipboardAsync(content, 100, token);
        Assert.NotNull(inserted);
        Assert.Equal(pixels, inserted.BgraPixels);
        await Assert.ThrowsAsync<InvalidDataException>(() => ScreenshotReplacementInput.ReadClipboardAsync(content, 1, token));
    }

    [Fact]
    public void PlacementUsesCropCenterAndNeverUpscales()
    {
        var frame = new Rect(80, 30, 1200, 800);
        Assert.Equal(new Rect(380, 261.25, 600, 337.5), ScreenshotImageGeometry.Place(1600, 900, frame));
        Assert.Equal(new Rect(580, 230, 200, 400), ScreenshotImageGeometry.Place(800, 1600, frame));
        Assert.Equal(new Rect(648, 398, 64, 64), ScreenshotImageGeometry.Place(64, 64, frame));
    }

    [Theory]
    [InlineData(true, true, 0)]
    [InlineData(true, false, 35)]
    [InlineData(false, true, -95)]
    [InlineData(false, false, 90)]
    public void ShiftRestoresSourceRatioWithoutMovingTheOppositeCorner(bool left, bool top, double rotation)
    {
        var stretched = new RectD(10, 20, 100, 100);
        var opposite = (left ? 1 : 0) + (top ? 2 : 0);
        var anchor = RotatableAnnotationGeometry.Corners(stretched, rotation)[opposite];
        var pointer = RotatableAnnotationGeometry.Rotate(
            new(anchor.X + (left ? -200 : 200), anchor.Y + (top ? -150 : 150)), anchor, rotation);
        var free = ScreenshotImageGeometry.Resize(stretched, rotation, left, top, pointer, 400, 200, false);
        Assert.Equal(200, free.Width, 4);
        Assert.Equal(150, free.Height, 4);
        var locked = ScreenshotImageGeometry.Resize(stretched, rotation, left, top, pointer, 400, 200, true);
        Assert.Equal(2, locked.Width / locked.Height, 5);
        var after = RotatableAnnotationGeometry.Corners(new(locked.X, locked.Y, locked.Width, locked.Height), rotation);
        Assert.Equal(anchor.X, after[opposite].X, 4);
        Assert.Equal(anchor.Y, after[opposite].Y, 4);
    }

    [Fact]
    public void ImageDefaultsMergeAcrossEditorsAndInvalidShadowsAreRejected()
    {
        var original = ScreenshotLookTools.Default;
        var saved = original with { Image = new() { CornerRadius = 10, DropShadow = new(true, 12) } };
        var changed = original with { Image = new() { Opacity = .45, DropShadow = new(OffsetY: -6) } };
        var merged = saved.RememberChanges(original, changed);
        Assert.Equal(new ScreenshotImageShadow(true, 12, OffsetY: -6), merged.Image.DropShadow);
        Assert.Equal(10, merged.Image.CornerRadius);
        Assert.Equal(.45, merged.Image.Opacity);
        var invalid = JsonNode.Parse(ScreenshotLookCatalog.EncodeToolDefaults(merged))!;
        invalid["Image"]!["Opacity"] = -1;
        Assert.Throws<InvalidDataException>(() => ScreenshotLookCatalog.DecodeToolDefaults(invalid.ToJsonString()));
        invalid["Image"]!.AsObject().Remove("Opacity");
        Assert.Equal(1, ScreenshotLookCatalog.DecodeToolDefaults(invalid.ToJsonString()).Image.Opacity);
        invalid["Image"]!["DropShadow"]!["Opacity"] = 2;
        Assert.Throws<InvalidDataException>(() => ScreenshotLookCatalog.DecodeToolDefaults(invalid.ToJsonString()));
    }

    [Fact]
    public void ImageRepositioningRequiresReviewOnlyInAReplacementDraft()
    {
        var image = new ScreenshotAnnotation
        {
            Tool = EditTool.Image, Bounds = new Rect(20, 30, 40, 10), Rotation = 90,
            ImagePixels = new([0, 0, 0, 255], 1, 1),
            ImageAppearance = new() { CornerRadius = 3, DropShadow = new(true, OffsetY: -70) },
        };
        var mask = new ScreenshotAnnotation { Tool = EditTool.Redact, Bounds = new(35, 30, 10, 10), RedactStyle = RedactionStyle.Solid };
        ScreenshotAnnotation[] marks = [mask, image];
        Assert.Same(mask, ScreenshotAnnotationHitTest.FindBody(EditTool.Select, marks, null, new(40, 35)));
        Assert.Same(image, ScreenshotAnnotationHitTest.FindBody(EditTool.Image, marks, null, new(40, 19)));
        var snapshot = image.CaptureSnapshot();
        var review = new ScreenshotPrivacyReview();
        review.Observe(null, [snapshot]);
        Assert.False(review.IsRequired);
        var mapped = ScreenshotReplacement.Map(100, 100, null, [snapshot], 200, 200, ReplacementPlacement.FitAndCenter).Marks.Single();
        Assert.Same(snapshot.ImagePixels, mapped.ImagePixels);
        Assert.Equal(6, mapped.ImageAppearance.CornerRadius);
        Assert.Equal(-100, mapped.ImageAppearance.DropShadow.OffsetY);
        review.SourceChanged();
        review.Confirm(null, [mapped]);
        review.Observe(null, [mapped with { Rotation = 0 }]);
        Assert.True(review.IsRequired);
        review.Confirm(null, [mapped]);
        review.Observe(null, [mapped with { ImageAppearance = mapped.ImageAppearance with { Opacity = .5 } }]);
        Assert.True(review.IsRequired);
    }

    [Fact]
    public void ImageStyleRoundTripsWithoutContentAndRestylesOnlyAppearance()
    {
        var look = ScreenshotLookTools.Default with
        {
            Image = new() { Opacity = .7, CornerRadius = 16, DropShadow = new(true, 8, .4, -10, 3) },
        };
        var json = ScreenshotLookCatalog.EncodeToolDefaults(look);
        Assert.Equal(look, ScreenshotLookCatalog.DecodeToolDefaults(json));
        var old = JsonNode.Parse(json)!.AsObject();
        old.Remove("Image");
        Assert.Equal(ScreenshotLookTools.Default, ScreenshotLookCatalog.DecodeToolDefaults(old.ToJsonString()));
        var mark = new ScreenshotAnnotation
        {
            Tool = EditTool.Image, ImagePixels = new([0, 0, 255, 255], 1, 1),
            Bounds = new(10, 20, 40, 60), Rotation = 90,
        };
        var before = mark.CaptureSnapshot();
        Assert.True(look.Restyle(mark, false));
        Assert.NotEqual(look.Image, mark.ImageAppearance);
        Assert.True(look.Restyle(mark, true));
        Assert.False(look.Restyle(mark, true));
        Assert.Equal(look.Image, mark.ImageAppearance);
        var extent = ScreenshotCropFrame.VisualBounds(mark.CaptureSnapshot());
        Assert.Equal(-22, extent.Left, 5);
        Assert.Equal(21, extent.Top, 5);
        Assert.Equal(62, extent.Right, 5);
        Assert.Equal(85, extent.Bottom, 5);
        Assert.Equal(before.Bounds, mark.Bounds);
        Assert.Equal(before.Rotation, mark.Rotation);
        Assert.Same(before.ImagePixels, mark.ImagePixels);
        mark.RestoreSnapshot(before);
        Assert.Equal(ScreenshotLookTools.Default.Image, mark.ImageAppearance);
    }
}
