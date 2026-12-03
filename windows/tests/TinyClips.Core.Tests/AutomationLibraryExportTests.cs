using TinyClips.Core.Automation;

namespace TinyClips.Core.Tests;

public sealed class AutomationLibraryExportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "TinyClipsExportTests", Guid.NewGuid().ToString("N"));
    private readonly string _videos;
    private readonly string _other;
    private readonly string _source;

    public AutomationLibraryExportTests()
    {
        _videos = Directory.CreateDirectory(Path.Combine(_root, "Videos")).FullName;
        _other = Directory.CreateDirectory(Path.Combine(_root, "Other")).FullName;
        _source = Path.Combine(_videos, "clip.mp4");
        File.WriteAllText(_source, "x");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void DestinationPath_AcceptsNewFileInACaptureFolder()
    {
        var destination = Path.Combine(_videos, "copy.MP4");
        Assert.Equal(destination, AutomationLibraryExport.DestinationPath(destination, _source, [_videos + Path.DirectorySeparatorChar]));
    }

    [Theory]
    [InlineData("Other", "copy.mp4")]
    [InlineData("Videos", "copy.gif")]
    [InlineData(null, "copy.mp4")]
    public void DestinationPath_RejectsOtherFoldersExtensionsAndRelativePaths(string? folder, string name)
    {
        var path = folder is null ? name : Path.Combine(_root, folder, name);
        var error = Assert.Throws<AutomationException>(() => AutomationLibraryExport.DestinationPath(path, _source, [_videos]));
        Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
    }

    [Fact]
    public void DestinationPath_RejectsExistingFilesAsConflicts()
    {
        var existing = Path.Combine(_videos, "existing.mp4");
        File.WriteAllText(existing, "y");
        foreach (var path in new[] { existing, _source })
        {
            var error = Assert.Throws<AutomationException>(() => AutomationLibraryExport.DestinationPath(path, _source, [_videos, _other]));
            Assert.Equal(AutomationErrorCodes.Conflict, error.Code);
        }
    }
}
