using System.Xml.Linq;
using TinyClips.App.ViewModels;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;

namespace TinyClips.App.Tests;

public sealed class GifEditorSessionTests
{
    private static readonly GifFitLimit Limit = new(1_000_000, GifFitPriority.SharpText);

    private sealed class Video : IAsyncDisposable
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Released { get; private set; }
        public int Reads { get; private set; }

        public GifEditorSource Open() => GifEditorSource.FromVideo(8, 4,
            [TimeSpan.Zero, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(600)],
            TimeSpan.FromMilliseconds(800), "Example.gif", ReadAsync, this);

        private async ValueTask<CapturedFrame> ReadAsync(int index, CancellationToken token)
        {
            Reads++;
            Started.TrySetResult();
            await Resume.Task; // Simulate a native operation that cannot be interrupted.
            var pixels = new byte[8 * 4 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = (byte)(index == 2 ? 255 : 0);
                pixels[i + 3] = 255;
            }
            return new CapturedFrame(pixels, 8, 4);
        }

        public ValueTask DisposeAsync()
        {
            Released = true;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public void FileSizeShowsReadableDecimalUnitsAndKeepsStrictLimitDifferencesVisible()
    {
        const long cap = 1_000_000;
        Assert.Equal("File size: 512 bytes", GifEditorSession.FileSizeStatus(512, cap));
        Assert.Equal("File size: 214 KB", GifEditorSession.FileSizeStatus(214_023, cap));
        Assert.Contains($"{214_023:N0} bytes", GifEditorSession.FileSizeStatus(214_023, cap, includeBytes: true));
        Assert.Equal($"File size: {1.25m} MB", GifEditorSession.FileSizeStatus(1_249_678, 2 * cap));
        Assert.Equal($"File size: {999.999m} KB", GifEditorSession.FileSizeStatus(cap - 1, cap));
        Assert.Equal("Smallest tried: 1 MB. At the limit; needs 1 byte less.", GifEditorSession.FileSizeStatus(cap, cap));
        Assert.Equal($"Smallest tried: {1.000001m} MB. 1 byte over limit.", GifEditorSession.FileSizeStatus(cap + 1, cap));
    }

    [Fact]
    public async Task LatestCropOwnsTheOnlySaveableResultAndSwitchingViewsKeepsTheInstant()
    {
        var token = TestContext.Current.CancellationToken;
        var video = new Video();
        await using var session = new GifEditorSession(video.Open());
        await session.UpdateAsync(session.Edit, null);
        Assert.True(session.CanSave);
        Assert.Equal(0, video.Reads);
        var stale = session.UpdateAsync(session.Edit, Limit);
        await video.Started.Task.WaitAsync(token);
        var fresh = session.UpdateAsync(session.Edit with { Crop = new PixelRect(2, 1, 4, 2) }, Limit);
        Assert.False(session.CanSave);
        video.Resume.SetResult();
        await Task.WhenAll(stale, fresh);
        var fitted = Assert.IsType<GifExport>(session.Result?.Winner);
        Assert.Equal(4, fitted.Width);
        Assert.Equal(2, fitted.Height);
        Assert.Equal([60L, 20L], fitted.Samples.Select(sample => sample.Duration));
        Assert.True(session.ShowingFit);
        Assert.False(session.CanSave);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync("unseen.gif", token));
        Assert.Equal(0, (await session.ReadAsync(59, false, token)).BgraPixels[0]);
        session.PreviewDisplayed(fitted);
        Assert.True(session.CanSave);
        Assert.Equal(255, (await session.ReadAsync(60, false, token)).BgraPixels[0]);
        var summary = session.OutputSummary;
        Assert.Contains("4 × 2 · 2 frames", summary);
        session.SelectPreview(false);
        Assert.Equal("3 of 3 source frames selected", session.SelectionSummary);
        Assert.Equal(summary, session.OutputSummary);
        Assert.True(session.CanSave);
        Assert.Equal(255, (await session.ReadAsync(60, false, token)).BgraPixels[0]);
        Assert.Equal(8, (await session.ReadAsync(60, true, token)).Width);
        Assert.Same(fitted, session.Result?.Winner);
        await session.UpdateAsync(session.Edit, Limit with { Bytes = 0 });
        session.PreviewDisplayed(fitted);
        Assert.False(session.CanSave);
        Assert.Null(session.Result);
        Assert.DoesNotContain("2 frames", session.OutputSummary);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync("invalid.gif", token));
    }

    [Fact]
    public async Task EditingFinalHoldClearsTheOldFitAndKeepsTheAddedTimeOutOfThePreviewHead()
    {
        var token = TestContext.Current.CancellationToken;
        var video = new Video();
        video.Resume.SetResult();
        await using var session = new GifEditorSession(video.Open());
        var faster = session.Edit with { Speed = 2 };
        await session.UpdateAsync(faster, Limit);
        var stale = Assert.IsType<GifExport>(session.Result?.Winner);
        session.PreviewDisplayed(stale);
        Assert.True(session.CanSave);

        var measurement = session.UpdateAsync(faster with { FinalHoldCentiseconds = 100 }, Limit);
        Assert.Null(session.Result);
        Assert.False(session.CanSave);
        Assert.Equal(140, session.Duration);
        Assert.Equal(0, session.JoinTailStart);
        Assert.Equal(40, session.JoinHeadEnd);
        await measurement;
        var fitted = Assert.IsType<GifExport>(session.Result?.Winner);
        Assert.Equal([30L, 110L], fitted.Samples.Select(sample => sample.Duration));
        session.PreviewDisplayed(stale);
        Assert.False(session.CanSave);
        Assert.Equal(255, (await session.ReadAsync(139, false, token)).BgraPixels[0]);
        session.PreviewDisplayed(fitted);
        Assert.True(session.CanSave);
    }

    [Fact]
    public async Task CanceledJobCannotPublishAndCloseWaitsForTheLastReader()
    {
        var video = new Video();
        await using var session = new GifEditorSession(video.Open());
        var measure = session.UpdateAsync(session.Edit, Limit);
        await video.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        session.Cancel();
        Assert.False(session.IsMeasuring);
        Assert.False(session.CanSave);
        var dispose = session.DisposeAsync().AsTask();
        Assert.False(video.Released);
        video.Resume.SetResult();
        await Task.WhenAll(dispose, measure);
        Assert.True(video.Released);
        Assert.Null(session.Result);
    }

    [Fact]
    public async Task SaveFailureKeepsTheWinnerForRetryWithoutRereadingVideo()
    {
        var token = TestContext.Current.CancellationToken;
        var video = new Video();
        video.Resume.SetResult();
        await using var session = new GifEditorSession(video.Open());
        await session.UpdateAsync(session.Edit, Limit);
        var winner = Assert.IsType<GifExport>(session.Result?.Winner);
        await session.ReadAsync(0, false, token);
        session.PreviewDisplayed(winner);
        var reads = video.Reads;
        var folder = Directory.CreateTempSubdirectory("GifRetry-");
        try
        {
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
                session.SaveAsync(Path.Combine(folder.FullName, "missing", "copy.gif"), token));
            Assert.Same(winner, session.Result?.Winner);
            Assert.True(session.CanSave);
            var path = await session.SaveAsync(Path.Combine(folder.FullName, "copy.gif"), token);
            Assert.Equal(winner.ByteCount, new FileInfo(path).Length);
            Assert.Equal(reads, video.Reads);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void SaveShortcutIsScopedToTheSinglePrimaryButtonAndStatusIsSpoken()
    {
        using var stream = typeof(GifEditorSessionTests).Assembly.GetManifestResourceStream("GifEditor.Window.xaml");
        var markup = XDocument.Load(Assert.IsAssignableFrom<Stream>(stream));
        var save = Assert.Single(markup.Descendants(), element =>
            element.Name.LocalName == "KeyboardAccelerator" && element.Attribute("Key")?.Value == "S");
        Assert.Equal("Control", save.Attribute("Modifiers")?.Value);
        Assert.Equal("GifSaveTrimmedButton", save.Parent?.Parent?.Attribute("AutomationProperties.AutomationId")?.Value);
        Assert.Contains(markup.Descendants(), element =>
            element.Attribute("AutomationProperties.LiveSetting")?.Value == "Polite" &&
            element.Attributes().Any(a => a.Value == "StatusText"));
    }
}
