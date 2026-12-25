using SkiaSharp;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioBackgroundImageTests : StudioEditorSessionTestBase, IDisposable
{
    private readonly string _incoming = Path.Combine(Path.GetTempPath(), "TinyClipsStudioBackground-" + Guid.NewGuid().ToString("N"));

    public StudioBackgroundImageTests() => Directory.CreateDirectory(_incoming);

    [Fact]
    public void Import_CopiesUnderAContentNameAndReusesAnEqualCopy()
    {
        var project = Path.Combine(_incoming, "project");
        Directory.CreateDirectory(project);
        var first = Write("Beach photo.jpeg", Encode(SKEncodedImageFormat.Jpeg, SKColors.Red));
        var same = Write("copy.jpg", File.ReadAllBytes(first));
        var other = Write("other.webp", Encode(SKEncodedImageFormat.Webp, SKColors.Blue));

        var name = StudioBackgroundImageImporter.Import(first, project, TestContext.Current.CancellationToken);
        Assert.Matches("^background-[0-9a-f]{16}\\.jpg$", name);
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(Path.Combine(project, name)));
        Assert.Equal(name, StudioBackgroundImageImporter.Import(same, project, TestContext.Current.CancellationToken));

        var otherName = StudioBackgroundImageImporter.Import(other, project, TestContext.Current.CancellationToken);
        Assert.EndsWith(".webp", otherName);
        Assert.NotEqual(name, otherName);
        Assert.Equal(2, Directory.GetFiles(project).Length);
    }

    [Fact]
    public void AnnotationImageImport_CopiesValidatedPixelsAndReusesTheContentFile()
    {
        var project = Path.Combine(_incoming, "project");
        Directory.CreateDirectory(project);
        var chosen = Write("Overlay.png", Encode(SKEncodedImageFormat.Png, SKColors.Transparent));

        var imported = StudioAnnotationImageImporter.Import(chosen, project);
        var importedAgain = StudioAnnotationImageImporter.Import(chosen, project);

        Assert.Equal((4, 3), (imported.Width, imported.Height));
        Assert.Equal(imported.File, importedAgain.File);
        Assert.NotEqual(imported.Id, importedAgain.Id);
        Assert.Equal(File.ReadAllBytes(chosen), File.ReadAllBytes(Path.Combine(project, imported.File)));
        Assert.Single(Directory.GetFiles(project));
    }

    [Fact]
    public void AnnotationImageImport_PersistsOriginalDimensionsWhenDecodeIsScaled()
    {
        var project = Path.Combine(_incoming, "project");
        Directory.CreateDirectory(project);
        using var bitmap = new SKBitmap(5000, 2);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        var chosen = Write("large.png", encoded.ToArray());

        var imported = StudioAnnotationImageImporter.Import(chosen, project);

        Assert.Equal((5000, 2), (imported.Width, imported.Height));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void AnnotationImageImport_PersistsUprightDimensionsForExifRotations(int orientation)
    {
        var project = Path.Combine(_incoming, "project");
        Directory.CreateDirectory(project);
        var jpeg = Encode(SKEncodedImageFormat.Jpeg, SKColors.CornflowerBlue);
        byte[] exif = [0x49, 0x49, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0,
            (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
        byte[] oriented = [0xff, 0xd8, 0xff, 0xe1, 0, (byte)(exif.Length + 8),
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, .. exif, .. jpeg.AsSpan(2)];
        var chosen = Write("oriented.jpg", oriented);

        var imported = StudioAnnotationImageImporter.Import(chosen, project);

        Assert.Equal((3, 4), (imported.Width, imported.Height));
    }

    [Fact]
    public void AnnotationImageImport_RejectsDamagedInputWithoutCreatingAnAsset()
    {
        var project = Path.Combine(_incoming, "project");
        Directory.CreateDirectory(project);
        var damaged = Write("damaged.png", [1, 2, 3]);

        Assert.Throws<InvalidDataException>(() => StudioAnnotationImageImporter.Import(damaged, project));
        Assert.Empty(Directory.GetFiles(project));
    }

    [Fact]
    public void Import_RejectsWhatStudioCannotDrawAndLeavesNothingBehind()
    {
        var project = Path.Combine(_incoming, "project");
        Directory.CreateDirectory(project);
        var damaged = Write("damaged.png", [1, 2, 3]);
        var bmp = Write("bitmap.png", [0x42, 0x4D, 0, 0, 0, 0, 0, 0, 0, 0]);

        Assert.Throws<InvalidDataException>(() => StudioBackgroundImageImporter.Import(damaged, project, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => StudioBackgroundImageImporter.Import(bmp, project, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(project));
    }

    [Fact]
    public void Import_RejectsAnImageWhosePixelsAreCutShort()
    {
        var project = Path.Combine(_incoming, "project");
        Directory.CreateDirectory(project);
        var whole = EncodeNoise(SKEncodedImageFormat.Jpeg, 256, 256);
        var truncated = Write("truncated.jpg", whole[..(whole.Length / 2)]);

        Assert.Throws<InvalidDataException>(() => StudioBackgroundImageImporter.Import(truncated, project, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(project, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Session_HoldsTheEditorWhileTheImageIsCopied()
    {
        var session = await OpenAsync(CreateProject());
        var source = Write("wallpaper.png", Encode(SKEncodedImageFormat.Png, SKColors.Green));

        var import = session.ImportBackgroundImageAsync(source, TestContext.Current.CancellationToken);
        Assert.False(session.IsEditable);
        Assert.False(session.CanExport);

        Assert.True(await import);
        Pump();
        Assert.True(session.IsEditable);
        Assert.Equal(StudioBackgroundStyle.Image, session.Model!.Project.Canvas.Background.Style);
    }

    [Fact]
    public async Task Session_AStyleKeepsTheColorsButNotTheImage()
    {
        var session = await OpenAsync(CreateProject());
        session.SetBackgroundPreset(StudioBackgroundStyle.Gradient, "candy", "#ff6bad", "#8cc7ff");
        await session.ImportBackgroundImageAsync(Write("wallpaper.png", Encode(SKEncodedImageFormat.Png, SKColors.Green)),
            TestContext.Current.CancellationToken);
        Pump();

        var look = session.CurrentStyle!.Canvas.Background;

        Assert.Equal(StudioBackgroundStyle.Gradient, look.Style);
        Assert.Equal("#FF6BAD", look.Primary);
    }

    [Fact]
    public async Task Session_ImportsAnImageAsOneUndoableEdit()
    {
        var session = await OpenAsync(CreateProject());
        session.SetBackgroundPreset(StudioBackgroundStyle.Gradient, "candy", "#ff6bad", "#8cc7ff");
        var source = Write("wallpaper.png", Encode(SKEncodedImageFormat.Png, SKColors.Green));

        await session.ImportBackgroundImageAsync(source, TestContext.Current.CancellationToken);
        Pump();

        var background = session.Model!.Project.Canvas.Background;
        Assert.Equal(StudioBackgroundStyle.Image, background.Style);
        Assert.NotNull(session.BackgroundImagePath);
        Assert.True(File.Exists(session.BackgroundImagePath));
        Assert.Equal("#ff6bad", background.Primary, ignoreCase: true);

        session.Undo();
        Assert.Equal(StudioBackgroundStyle.Gradient, session.Model!.Project.Canvas.Background.Style);
        Assert.Null(session.BackgroundImagePath);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Session_IgnoresAnImageNameOutsideTheProject()
    {
        var session = await OpenAsync(CreateProject());
        var before = session.Model!.Project.Canvas.Background;

        session.SetBackgroundImage(@"..\secret.png");

        Assert.Equal(before, session.Model!.Project.Canvas.Background);
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_incoming, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Encode(SKEncodedImageFormat format, SKColor color)
    {
        using var bitmap = new SKBitmap(4, 3);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(format, 90);
        return encoded.ToArray();
    }

    private static byte[] EncodeNoise(SKEncodedImageFormat format, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        var random = new Random(7);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(format, 90);
        return encoded.ToArray();
    }

    public new void Dispose()
    {
        base.Dispose();
        if (Directory.Exists(_incoming))
        {
            Directory.Delete(_incoming, true);
        }
    }
}
