using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class VideoEditorInputTests
{
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "StudioMediaFixtures", "held-frames.mp4");

    [Fact]
    public void ScheduleUsesExclusiveSourceTimeAndKeepsTheLastPartialHold()
    {
        var selection = VideoEditorInput.Schedule(2.350, 3.383, 3.7, 10);
        Assert.Equal(TimeSpan.FromMilliseconds(2350), selection.SourceTimes[0]);
        Assert.Equal(Enumerable.Range(0, 11).Select(i => TimeSpan.FromMilliseconds(i * 100)), selection.Starts);
        Assert.Equal(TimeSpan.FromMilliseconds(33), selection.Duration - selection.Starts[^1]);
        Assert.Single(VideoEditorInput.Schedule(2.350, 2.450, 3.7, 10).Starts);
        Assert.Equal(TimeSpan.FromTicks(123), VideoEditorInput.Schedule(0, 0.0000123, 3.7, 10).Duration);

        var maximum = VideoEditorInput.Schedule(1.25, 31.25, 45, 30);
        Assert.Equal(900, maximum.Starts.Length);
        Assert.Equal(TimeSpan.FromSeconds(29), maximum.Starts[870]);
        Assert.True(maximum.Starts[^1] < maximum.Duration);
        Assert.Equal(maximum.Starts, VideoEditorInput.Schedule(1.25, 31.25, 45, 50).Starts);
        Assert.Contains("30 seconds or less", Assert.Throws<ArgumentException>(
            () => VideoEditorInput.Schedule(1.25, 31.2500001, 45, 10)).Message);
        Assert.NotNull(VideoEditorInput.SelectionProblem(0, double.NaN, 2));
        Assert.NotNull(VideoEditorInput.SelectionProblem(1, 1, 2));
        Assert.NotNull(VideoEditorInput.SelectionProblem(1, 3, 2));
    }

    [Fact]
    public void ScheduleDoesNotAddASampleWhenOutFallsOnAFractionalTickBoundary()
    {
        const double start = 2.35;
        var end = start + 2.0 / 30;
        var selection = VideoEditorInput.Schedule(start, end, 3.7, 30);
        Assert.Equal(2, selection.Starts.Length);
        Assert.Equal(TimeSpan.FromTicks(333_334), selection.Duration - selection.Starts[^1]);
        Assert.Equal(3, VideoEditorInput.Schedule(start, end + 0.0000001, 3.7, 30).Starts.Length);
        Assert.Equal(2, VideoEditorInput.Schedule(0.7, 23.0 / 30, 1, 30).Starts.Length);
    }

    [Fact]
    public async Task SelectionReplaysHeldUprightPicturesAcrossGapsAndBackwardReads()
    {
        var token = TestContext.Current.CancellationToken;
        var identity = StudioMediaFileIdentity.Capture(Fixture);
        await using var source = await VideoEditorInput.PrepareGifAsync(identity, 2.350, 3.383, 3.7, 10, 16, token);
        Assert.Equal((16, 32, 11), (source.Width, source.Height, source.Count));
        using var cursor = source.OpenReader();
        // Red at 0, green at 0.240, blue at 2.400 and yellow exactly at Out.
        var first = await cursor.ReadAsync(0, token);
        AssertColor(first, red: false, green: true, blue: false);
        AssertColor(await cursor.ReadAsync(1, token), red: false, green: false, blue: true);
        AssertColor(await cursor.ReadAsync(10, token), red: false, green: false, blue: true);
        using var replay = source.OpenReader();
        Assert.Equal(first.BgraPixels, (await replay.ReadAsync(0, token)).BgraPixels);
        Assert.Equal(first.BgraPixels, (await cursor.ReadAsync(0, token)).BgraPixels);
        var edit = new GifEdit(source, 0, source.Count - 1, 1, null);
        var fit = await GifFitter.MeasureAsync(edit, new(1_000_000, GifFitPriority.SharpText), token);
        var gif = Assert.IsType<GifExport>(fit.Winner);
        Assert.Equal([10L, 93L], gif.Samples.Select(sample => sample.Duration));
        using var fitted = gif.OpenReader();
        AssertColor(await fitted.ReadAsync(0, token), red: false, green: true, blue: false);
        AssertColor(await fitted.ReadAsync(1, token), red: false, green: false, blue: true);
        await using var single = await VideoEditorInput.PrepareGifAsync(identity, 0, 0.02, 3.7, 10, 640, token);
        Assert.Equal((32, 64, 1), (single.Width, single.Height, single.Count));

        await using var beforeBlue = await VideoEditorInput.PrepareGifAsync(identity, 2.39999996, 2.5, 3.7, 10, 640, token);
        using var boundary = beforeBlue.OpenReader();
        AssertColor(await boundary.ReadAsync(0, token), red: false, green: true, blue: false);
    }

    [Fact]
    public void ExplicitOutputCannotTargetThePrivateDraftDirectory()
    {
        var root = TinyClipsTemporaryFiles.DirectoryPath;
        Assert.Throws<IOException>(() => VideoEditorInput.RequirePermanentOutput(Path.Combine(root, "Selection.gif")));
        Assert.Throws<IOException>(() => VideoEditorInput.RequirePermanentOutput(
            Path.Combine(root, ScreenshotTemporaryFileStore.FolderName, "Frame.png")));
        VideoEditorInput.RequirePermanentOutput(Path.Combine(root + "Copy", "Frame.png"));
    }

    [Fact]
    public async Task FrameAtEndpointIsLastPictureAndPrivatePngIsLeasedAtNativeResolution()
    {
        var token = TestContext.Current.CancellationToken;
        var identity = StudioMediaFileIdentity.Capture(Fixture);
        var final = await VideoEditorInput.ReadFrameAsync(identity, TimeSpan.FromMilliseconds(3700), token);
        AssertColor(final, red: true, green: true, blue: false);
        var held = await VideoEditorInput.ReadFrameAsync(identity, TimeSpan.FromMilliseconds(2399), token);
        AssertColor(held, red: false, green: true, blue: false);
        var store = new ScreenshotTemporaryFileStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        using var lease = await VideoEditorInput.PrepareAnnotationAsync(identity, TimeSpan.Zero, store, token);
        using var editor = lease.Retain();
        lease.Dispose();
        Assert.Equal((32, 64), ScreenshotBackgroundDecoder.ReadDimensions(editor.Path, token));
        Assert.Equal(".png", Path.GetExtension(editor.Path));
        Assert.Equal(0, store.Purge(TimeSpan.Zero, DateTimeOffset.UtcNow).RemovedFileCount);
        editor.Dispose();
        Assert.False(File.Exists(editor.Path));
        Directory.Delete(store.DirectoryPath);
    }

    [Fact]
    public async Task CancelAndDiscardReleaseTheMovieAndReplacementRequiresReopening()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
        File.Copy(Fixture, path);
        try
        {
            var identity = StudioMediaFileIdentity.Capture(path);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                VideoEditorInput.PrepareGifAsync(identity, 0, 2, 3.7, 10, 640, cancel.Token));
            await using (var retry = await VideoEditorInput.PrepareGifAsync(identity, 0, 2, 3.7, 10, 640, token))
            {
                Assert.Throws<IOException>(() => File.Delete(path));
            }
            File.Delete(path);
            File.Copy(Fixture, path);
            await Assert.ThrowsAsync<IOException>(() => VideoEditorInput.ReadFrameAsync(identity, TimeSpan.Zero, token));
        }
        finally { File.Delete(path); }
    }

    private static void AssertColor(CapturedFrame frame, bool red, bool green, bool blue)
    {
        var pixels = frame.BgraPixels;
        Assert.Equal(frame.Width * frame.Height * 4, pixels.Length);
        var i = (frame.Height / 2 * frame.Width + frame.Width / 2) * 4;
        Assert.Equal((red, green, blue, 255), (pixels[i + 2] > 128, pixels[i + 1] > 128, pixels[i] > 128, (int)pixels[i + 3]));
    }
}
