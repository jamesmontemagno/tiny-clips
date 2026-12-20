using System.Text.Json;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.Core.Tests;

public sealed class StudioDemoKitTests
{
    [Fact]
    public async Task EditWhileEncodingPreventsPublication()
    {
        var folder = Directory.CreateTempSubdirectory("kit-stale-");
        var path = Path.Combine(folder.FullName, "Demo.mp4");
        var token = TestContext.Current.CancellationToken;
        var editChanged = false;
        try
        {
            await Assert.ThrowsAsync<StudioProjectInvalidException>(() => ScreenshotExportFile.WriteNewAsync(
                path, async (stage, cancel) =>
                {
                    await File.WriteAllTextAsync(stage, "old picture", cancel);
                    editChanged = true;
                }, token, () =>
                {
                    if (editChanged) throw new StudioProjectInvalidException("Needs review");
                }));
            Assert.Empty(folder.EnumerateFileSystemInfos());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void SubtitlesUseOnlyTheReviewedFinishedTrackAndRejectAChangedMix()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan", "segment-export.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var project = StudioProjectJson.ReadProject(doc.RootElement.GetProperty("project").GetRawText());
        var timeline = project.Timeline!;
        var track = timeline.FinishedCaptions!;
        var paths = new StudioProjectPaths(project.Id, "", "", "", null, "", "");
        StudioKitSnapshot Snapshot(StudioProject edit) => new(edit, paths, new(), new FakeExporter([]), 10);

        var unreviewed = project with { Timeline = timeline with { FinishedCaptions = null } };
        Assert.Throws<StudioProjectInvalidException>(() => Snapshot(unreviewed).Subtitles(StudioCaptionFormat.Srt));
        var reviewed = project with
        {
            Timeline = timeline with
            {
                FinishedCaptions = track with { Active = true, ReviewedMix = StudioFinishedCaptionTrack.Fingerprint(project) },
            },
        };
        Assert.StartsWith("WEBVTT", Snapshot(reviewed).Subtitles(StudioCaptionFormat.Vtt));
        var retaken = StudioPlanEditing.SelectTake(reviewed, "step", "take-step-1");
        Assert.Throws<StudioProjectInvalidException>(() => Snapshot(retaken).Subtitles(StudioCaptionFormat.Srt));
    }

    [Fact]
    public async Task RetryRunsOnlyFailedItemsAndKeepsExistingFiles()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "kit-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var token = TestContext.Current.CancellationToken;
        try
        {
            var video = Path.Combine(folder, "Demo.mp4");
            var gif = Path.Combine(folder, "Demo.gif");
            await File.WriteAllTextAsync(video, "existing", token);
            var videoWrites = 0;
            var gifWrites = 0;
            var batch = new StudioDemoKitBatch([
                new("Video", video, (path, cancel) => { videoWrites++; return Publish(path, "movie", cancel); }),
                new("GIF", gif, (path, cancel) => ++gifWrites == 1
                    ? Task.FromException<string>(new IOException("Did not fit."))
                    : Publish(path, "loop", cancel)),
            ]);
            await batch.RunAsync(retryFailed: false, () => { }, token);
            Assert.Equal(StudioKitItemState.Saved, batch.Items[0].State);
            Assert.Equal(StudioKitItemState.Failed, batch.Items[1].State);
            Assert.False(File.Exists(gif));
            await batch.RunAsync(retryFailed: true, () => { }, token);
            Assert.False(batch.HasFailed);
            Assert.Equal(1, videoWrites);
            Assert.Equal(2, gifWrites);
            Assert.Equal("existing", await File.ReadAllTextAsync(video, token));
            Assert.Equal("movie", await File.ReadAllTextAsync(batch.Items[0].Result!, token));
            Assert.Equal("loop", await File.ReadAllTextAsync(gif, token));
        }
        finally { Directory.Delete(folder, recursive: true); }

        static Task<string> Publish(string path, string content, CancellationToken token) =>
            ScreenshotExportFile.WriteNewAsync(path, (stage, cancel) => File.WriteAllTextAsync(stage, content, cancel), token);
    }
}
