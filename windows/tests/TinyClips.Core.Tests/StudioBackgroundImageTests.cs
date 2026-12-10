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

    public new void Dispose()
    {
        base.Dispose();
        if (Directory.Exists(_incoming))
        {
            Directory.Delete(_incoming, true);
        }
    }
}
