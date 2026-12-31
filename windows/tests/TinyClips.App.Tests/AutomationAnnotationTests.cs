using System.Collections.Immutable;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using SkiaSharp;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Automation;
using TinyClips.Core.Editing;

namespace TinyClips.App.Tests;

public sealed class AutomationAnnotationTests
{
    [Fact]
    public async Task HeadlessImageEditRendersBothPlacementsAtSourceSizeWithoutModifyingInputs()
    {
        var root = Directory.CreateTempSubdirectory("automation-annotation-");
        try
        {
            var folder = root.FullName;
            var source = Path.Combine(folder, "source.png");
            var overlay = Path.Combine(folder, "logo.png");
            var sourceBytes = WriteImage(source, 100, 80, SKColors.White);
            var overlayBytes = WriteImage(overlay, 4, 2, SKColors.Red);
            var items = JsonNode.Parse("""
                [{"type":"image","bounds":{"x":10,"y":10,"width":40,"height":20},"rotationDegrees":90},
                 {"type":"image","opacity":0.5,"bounds":{"x":75,"y":45,"width":10,"height":10}}]
                """)!.AsArray();
            items[0]!["imagePath"] = overlay;
            items[1]!["imagePath"] = overlay;
            var token = TestContext.Current.CancellationToken;
            var pixels = ScreenshotBackgroundDecoder.Decode(source, token);
            var marks = AutomationAnnotationParser.ParseWithImages(items, pixels.Width, pixels.Height, [folder], [], 4096, token);
            using var rendered = await EditorController.RenderAnnotationsAsync(pixels.BgraPixels, pixels.Width, pixels.Height,
                marks.Select(mark => mark.CaptureSnapshot()).ToImmutableArray(), token);
            Assert.Equal(sourceBytes, File.ReadAllBytes(source));
            Assert.Equal(overlayBytes, File.ReadAllBytes(overlay));
            Assert.Equal((100, 80), (rendered.PixelWidth, rendered.PixelHeight));
            rendered.CopyToBuffer(pixels.BgraPixels.AsBuffer());
            byte[] Pixel(int x, int y) => pixels.BgraPixels.AsSpan((y * pixels.Width + x) * 4, 4).ToArray();
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(30, 32));
            Assert.Equal(new byte[] { 255, 255, 255, 255 }, Pixel(12, 20));
            var faded = Pixel(80, 50);
            Assert.InRange((int)faded[0], 127, 128);
            Assert.Equal(new byte[] { faded[0], faded[0], 255, 255 }, faded);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static byte[] WriteImage(string path, int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = data.ToArray();
        File.WriteAllBytes(path, bytes);
        return bytes;
    }
}
