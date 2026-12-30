using TinyClips.Core.Editing;
using TinyClips.Core.Services;

namespace TinyClips.App.Tests;

public sealed class WindowsReviewFindingTests
{
    [Fact]
    public void ScreenshotEditorRejectsTemporaryFolderBeforeRenderingForEverySave()
    {
        var source = Read("ScreenshotEditorWindow.xaml.cs");
        var start = source.IndexOf("private async Task<bool> SaveToPathAsync", StringComparison.Ordinal);
        Assert.True(start >= 0);
        if (start < 0)
            return;
        var snapshot = source.IndexOf("using var snapshot", start, StringComparison.Ordinal);

        Assert.True(snapshot > start);
        var save = source[start..snapshot];
        Assert.Contains("VideoEditorInput.RequirePermanentOutput(path)", save);
        Assert.DoesNotContain("if (IsVideoFrame)", save);
        Assert.Contains("ShowOutputWarning(ex.Message)", save);
        Assert.Contains("return false;", save);

        var temporaryOutput = Path.Combine(TinyClipsTemporaryFiles.DirectoryPath, "guard-regression.png");
        Assert.Throws<IOException>(() => VideoEditorInput.RequirePermanentOutput(temporaryOutput));
    }

    [Fact]
    public void PrecisionResultReportsExpectedClipboardAndLauncherFailuresWithoutCatchingOutOfMemory()
    {
        var source = Read("PrecisionResultWindow.cs");
        Assert.Equal(2, Count(source, "or IOException or UnauthorizedAccessException"));
        Assert.Contains("SetStatus(AppText.Get(\"OverlayUICopyFailed\"))", source);
        Assert.Equal("Could not copy. Try again.", AppText.Get("OverlayUICopyFailed"));
        Assert.Contains("SetStatus(AppText.Get(\"OverlayUIOpenFailed\"))", source);
        Assert.Equal("Could not open the link.", AppText.Get("OverlayUIOpenFailed"));
        Assert.DoesNotContain("OutOfMemoryException", source);
    }

    private static string Read(string name)
    {
        using var stream = typeof(WindowsReviewFindingTests).Assembly
            .GetManifestResourceStream("ReviewMarkup." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var index = 0; (index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0; index += value.Length)
            count++;
        return count;
    }
}
