using System.Security.Cryptography;
using SkiaSharp;
using TinyClips.Core.Automation;

namespace TinyClips.Core.Tests;

public sealed class AutomationLibraryPreviewTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("tinyclips-preview-").FullName;

    [Theory]
    [InlineData(32, 16, 1600)]
    [InlineData(2048, 1024, 256)]
    public async Task PreviewIsBoundedPreservesPixelsAndNeverChangesSource(int width, int height, int maximum)
    {
        var path = Path.Combine(_root, "redacted.png");
        using var image = new SKBitmap(width, height);
        image.Erase(SKColors.Black);
        using (var png = image.Encode(SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(path, png.ToArray());
        var original = SHA256.HashData(File.ReadAllBytes(path));
        var result = await AutomationLibraryPreview.CreateAsync(path, maximum, [_root], [], TestContext.Current.CancellationToken);
        var bytes = Convert.FromBase64String((string)result["data"]!);
        using var decoded = SKBitmap.Decode(bytes);
        Assert.Equal(Math.Min(width, maximum), decoded.Width);
        Assert.Equal((int)result["width"]!, decoded.Width);
        Assert.Equal((int)result["height"]!, decoded.Height);
        Assert.Equal(SKColors.Black, decoded.GetPixel(decoded.Width / 2, decoded.Height / 2));
        Assert.Equal((double)decoded.Width / width, (double)result["scaleX"]!);
        Assert.InRange(bytes.Length, 1, AutomationLibraryPreview.MaximumBytes);
        Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(path)));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public async Task PreviewAppliesExifOrientationAndPreservesAlpha()
    {
        var path = Path.Combine(_root, "oriented.jpg");
        using var image = new SKBitmap(32, 16);
        image.Erase(SKColors.Black);
        using (var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 90))
        {
            var bytes = jpeg.ToArray();
            byte[] exif = [0xff, 0xe1, 0, 34, 69, 120, 105, 102, 0, 0, 73, 73, 42, 0, 8, 0, 0, 0,
                1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
            File.WriteAllBytes(path, [.. bytes[..2], .. exif, .. bytes[2..]]);
        }
        var oriented = await AutomationLibraryPreview.CreateAsync(path, 256, [_root], [], TestContext.Current.CancellationToken);
        Assert.Equal(16u, (uint)oriented["sourceWidth"]!);
        Assert.Equal(32u, (uint)oriented["sourceHeight"]!);
        using var decoded = SKBitmap.Decode(Convert.FromBase64String((string)oriented["data"]!));
        Assert.Equal((16, 32), (decoded.Width, decoded.Height));
        var alphaPath = Path.Combine(_root, "alpha.png");
        image.Erase(new SKColor(200, 20, 40, 128));
        using (var png = image.Encode(SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(alphaPath, png.ToArray());
        var alpha = await AutomationLibraryPreview.CreateAsync(alphaPath, 256, [_root], [], TestContext.Current.CancellationToken);
        using var transparent = SKBitmap.Decode(Convert.FromBase64String((string)alpha["data"]!));
        Assert.Equal(128, transparent.GetPixel(0, 0).Alpha);
        Assert.InRange(transparent.GetPixel(0, 0).Red, 199, 201);
    }

    [Fact]
    public async Task NoisyImageIsFurtherDownscaledToMeetByteLimit()
    {
        var path = Path.Combine(_root, "noise.png");
        using var image = new SKBitmap(2048, 2048);
        var random = new Random(7);
        var pixels = new SKColor[2048 * 2048];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
        image.Pixels = pixels;
        using (var png = image.Encode(SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(path, png.ToArray());
        var result = await AutomationLibraryPreview.CreateAsync(path, 2048, [_root], [], TestContext.Current.CancellationToken);
        Assert.True((int)result["width"]! < 2048);
        Assert.True((bool)result["downscaled"]!);
        Assert.InRange(Convert.FromBase64String((string)result["data"]!).Length, 1, AutomationLibraryPreview.MaximumBytes);
    }

    [Fact]
    public async Task InvalidInputAndOutsidePathsNeverProducePixels()
    {
        var path = Path.Combine(_root, "invalid.png");
        File.WriteAllText(path, "not an image");
        Assert.Equal("not_found", (await Assert.ThrowsAsync<AutomationException>(() =>
            AutomationLibraryPreview.CreateAsync(path, 1600, [], [], TestContext.Current.CancellationToken))).Code);
        Assert.Equal("invalid_params", (await Assert.ThrowsAsync<AutomationException>(() =>
            AutomationLibraryPreview.CreateAsync(path, 2049, [_root], [], TestContext.Current.CancellationToken))).Code);
        await Assert.ThrowsAsync<AutomationException>(() =>
            AutomationLibraryPreview.CreateAsync(path, 1600, [_root], [], TestContext.Current.CancellationToken));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AutomationLibraryPreview.CreateAsync(path, 1600, [_root], [], cancelled.Token));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
