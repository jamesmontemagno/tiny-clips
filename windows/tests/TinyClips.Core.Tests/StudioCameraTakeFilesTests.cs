using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioCameraTakeFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tinyclips-camera-takes-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void EachTakeGetsItsOwnFolder_WithAReadableFileName()
    {
        var first = StudioCameraTakeFiles.NewPath(_root);
        var second = StudioCameraTakeFiles.NewPath(_root);

        Assert.NotEqual(first, second);
        Assert.Equal("Camera take.mp4", Path.GetFileName(first));
        Assert.True(Directory.Exists(Path.GetDirectoryName(first)));
        Assert.True(StudioCameraTakeFiles.IsTakeFile(first, _root));
        Assert.True(StudioCameraTakeFiles.IsTakeFile(second, _root));
    }

    [Fact]
    public void OnlyAFileTheFolderHandedOutIsATakeFile()
    {
        var path = StudioCameraTakeFiles.NewPath(_root);
        var elsewhere = Path.Combine(Path.GetTempPath(), "Camera take.mp4");
        var wrongName = Path.Combine(Path.GetDirectoryName(path)!, "other.mp4");
        var tooDeep = Path.Combine(Path.GetDirectoryName(path)!, "nested", "Camera take.mp4");

        Assert.False(StudioCameraTakeFiles.IsTakeFile(null, _root));
        Assert.False(StudioCameraTakeFiles.IsTakeFile("  ", _root));
        Assert.False(StudioCameraTakeFiles.IsTakeFile(elsewhere, _root));
        Assert.False(StudioCameraTakeFiles.IsTakeFile(wrongName, _root));
        Assert.False(StudioCameraTakeFiles.IsTakeFile(tooDeep, _root));
        Assert.False(StudioCameraTakeFiles.IsTakeFile(Path.Combine(_root, "Camera take.mp4"), _root));
    }

    [Fact]
    public void Delete_RemovesTheTakesFolder_AndNothingElse()
    {
        var kept = StudioCameraTakeFiles.NewPath(_root);
        var gone = StudioCameraTakeFiles.NewPath(_root);
        File.WriteAllText(kept, "keep");
        File.WriteAllText(gone, "go");
        var stranger = Path.Combine(_root, "stranger.mp4");
        File.WriteAllText(stranger, "not a take");

        Assert.True(StudioCameraTakeFiles.Delete(gone, _root));
        Assert.False(StudioCameraTakeFiles.Delete(stranger, _root));
        Assert.False(StudioCameraTakeFiles.Delete(null, _root));

        Assert.False(File.Exists(gone));
        Assert.False(Directory.Exists(Path.GetDirectoryName(gone)));
        Assert.True(File.Exists(kept));
        Assert.True(File.Exists(stranger));
    }

    [Fact]
    public void CleanStale_RemovesOnlyTakesNobodyHasTouchedForAWhile()
    {
        var old = StudioCameraTakeFiles.NewPath(_root);
        var fresh = StudioCameraTakeFiles.NewPath(_root);
        File.WriteAllText(old, "old");
        File.WriteAllText(fresh, "fresh");
        var oldTime = DateTime.UtcNow.AddDays(-10);
        File.SetLastWriteTimeUtc(old, oldTime);
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(old)!, oldTime);

        var removed = StudioCameraTakeFiles.CleanStale(_root, TimeSpan.FromDays(7), DateTime.UtcNow);

        Assert.Equal(1, removed);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void CleanStale_WithNoFolderDoesNothing() =>
        Assert.Equal(0, StudioCameraTakeFiles.CleanStale(Path.Combine(_root, "missing"), TimeSpan.Zero, DateTime.UtcNow));
}
