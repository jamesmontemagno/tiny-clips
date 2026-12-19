using TinyClips.Core.Editing;
using TinyClips.Core.Services;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotReplacementFileTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("replacement-");
    private readonly ScreenshotReplacementFiles _files = new();
    private string Name(string file) => Path.Combine(_directory.FullName, file);
    private Task<string> WriteAsync(string file, bool create, string contents, Action? duringEncode = null) =>
        _files.WriteAsync(Name(file), create, (stage, token) =>
        {
            duringEncode?.Invoke();
            return File.WriteAllTextAsync(stage, contents, token);
        }, () => true, TestContext.Current.CancellationToken);

    [Fact]
    public async Task ReadOnlyReplacementDecodesPhysicalPixelsAndRejectsATruncatedPng()
    {
        using var original = new SkiaSharp.SKBitmap(120, 80);
        using var encoded = original.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var bytes = encoded.ToArray();
        var path = Name("source.png");
        var token = TestContext.Current.CancellationToken;
        File.WriteAllBytes(path, bytes);
        using var image = await ScreenshotReplacementInput.ReadAsync(path, 4096, token);
        Assert.Equal((120, 80), (image.PixelWidth, image.PixelHeight));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        File.WriteAllBytes(path, bytes[..^12]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ScreenshotReplacementInput.ReadAsync(path, 4096, token));
    }

    [Fact]
    public async Task OnlyTheLastSuccessfulCopyCanBeUpdatedAndInputProtectionSurvivesUndo()
    {
        File.WriteAllText(Name("initial.png"), "original");
        File.WriteAllText(Name("replacement.png"), "replacement");
        _files.StartSource();
        _files.Protect(Name("replacement.png"));
        _files.Protect(Name("initial.png")); // original capture finished after Apply
        await Assert.ThrowsAsync<IOException>(() => WriteAsync("./INITIAL.png", true, "wrong"));
        await Assert.ThrowsAsync<IOException>(() => WriteAsync("replacement.png", false, "wrong"));
        await Assert.ThrowsAsync<IOException>(() => WriteAsync(Path.Combine(TinyClipsTemporaryFiles.DirectoryPath, "copy.png"), true, "wrong"));
        Assert.Null(_files.CopyPath);
        await WriteAsync("copy.png", true, "first");
        await WriteAsync("copy.png", false, "second");
        await Assert.ThrowsAsync<IOException>(() => WriteAsync("copy.png", true, "wrong"));
        await WriteAsync("another.png", true, "third");
        await Assert.ThrowsAsync<IOException>(() => WriteAsync("copy.png", false, "wrong"));
        Assert.Equal(Name("another.png"), _files.CopyPath);
        _files.StartSource(); // undo the replacement, not the protections
        Assert.Null(_files.CopyPath);
        await Assert.ThrowsAsync<IOException>(() => WriteAsync("another.png", false, "wrong"));
        await Assert.ThrowsAsync<IOException>(() => WriteAsync("initial.png", false, "wrong"));
        Assert.Equal("original", File.ReadAllText(Name("initial.png")));
        Assert.Equal("replacement", File.ReadAllText(Name("replacement.png")));
        Assert.Equal("second", File.ReadAllText(Name("copy.png")));
        Assert.Equal("third", File.ReadAllText(Name("another.png")));
    }

    [Fact]
    public async Task StaleFailedAndRacingWritesCannotClobberOrAdvanceTheDestination()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WriteAsync("old.png", true, "late", _files.StartSource));
        Assert.Empty(_directory.GetFiles());
        await Assert.ThrowsAsync<IOException>(() => WriteAsync("race.png", true, "late",
            () => File.WriteAllText(Name("race.png"), "other writer")));
        Assert.Equal("other writer", File.ReadAllText(Name("race.png")));
        Assert.Null(_files.CopyPath);
        await WriteAsync("copy.png", true, "good");
        await Assert.ThrowsAsync<InvalidDataException>(() => WriteAsync("failed.png", true, "bad", () => throw new InvalidDataException()));
        using var canceled = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _files.WriteAsync(Name("copy.png"), false,
            (stage, _) => { File.WriteAllText(stage, "canceled"); canceled.Cancel(); return Task.CompletedTask; },
            () => true, canceled.Token));
        Assert.Equal(Name("copy.png"), _files.CopyPath);
        Assert.Equal("good", File.ReadAllText(Name("copy.png")));
        File.WriteAllText(Name("copy.png"), "externally changed");
        await Assert.ThrowsAsync<IOException>(() => WriteAsync("copy.png", false, "late"));
        Assert.Equal("externally changed", File.ReadAllText(Name("copy.png")));
        Assert.Equal(2, _directory.GetFiles().Length);
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
