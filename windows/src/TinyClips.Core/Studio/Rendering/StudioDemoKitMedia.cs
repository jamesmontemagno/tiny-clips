using TinyClips.Core.Capture;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio.Rendering;

internal static class StudioDemoKitMedia
{
    public const int MaxGifSeconds = 30;

    public static async Task<string> WriteGifAsync(StudioProject project, StudioProjectPaths paths, StudioHighlightRange range,
        GifFitLimit limit, string destination, CancellationToken token)
    {
        var map = StudioTimelineProjection.Map(project);
        if (!(range.Start >= 0 && range.End <= map.Duration && range.Duration > 0 && range.Duration <= MaxGifSeconds))
            throw new StudioProjectInvalidException($"Choose a loop up to {MaxGifSeconds} seconds.");
        if (StudioFinishedCaptionTrack.WouldDrawStale(project))
            throw new StudioProjectInvalidException(StudioFinishedCaptionTrack.ReviewMessage);

        var duration = TimeSpan.FromTicks(Math.Max(1, (long)Math.Round(range.Duration * TimeSpan.TicksPerSecond)));
        var interval = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 15);
        var count = (int)((duration.Ticks - 1) / interval.Ticks + 1);
        var starts = Enumerable.Range(0, count).Select(i => interval * i).ToArray();
        // Keep replayable source frames within 128 MiB even for a square canvas at the duration limit.
        var sizeLimit = Math.Min(640, Math.Floor(Math.Sqrt(128 * 1024 * 1024 / (4d * count))));
        var size = StudioCanvasMath.ExportSize(StudioCanvasMath.NaturalSize(project), sizeLimit);
        var width = (int)size.Width;
        var height = (int)size.Height;
        var frames = await StudioWorker.Run("Tiny Clips Studio loop", () =>
        {
            StudioSourceFiles.RequireTimeline(project, paths);
            using var startup = StudioMediaFoundation.Startup();
            using var graphics = StudioGraphicsDevice.Create();
            using var target = graphics.CreateRenderTexture(width, height);
            lock (graphics.Gate)
            {
                using var renderer = new StudioTimelineRenderer(project, paths, graphics);
                return starts.Select(start =>
                {
                    token.ThrowIfCancellationRequested();
                    var half = Math.Min(interval.TotalSeconds, range.Duration - start.TotalSeconds) / 2;
                    var time = Math.Min(Math.BitDecrement(range.End), range.Start + start.TotalSeconds + half);
                    renderer.Render(time, target, width, height, StudioRenderQuality.Export, token);
                    return new CapturedFrame(graphics.ReadTexture(target), width, height);
                }).ToArray();
            }
        }, token).ConfigureAwait(false);

        var result = await StudioWorker.Run("Tiny Clips Studio GIF fit", () => Fit().GetAwaiter().GetResult(), token)
            .ConfigureAwait(false);
        if (result.Winner is not { } gif)
            throw new StudioProjectInvalidException($"The loop could not fit under {limit.Bytes:N0} bytes. Increase the limit or review a shorter highlight.");
        return await gif.SaveNewAsync(destination, token).ConfigureAwait(false);

        async Task<GifFitResult> Fit()
        {
            await using var source = GifEditorSource.FromVideo(width, height, starts, duration, "loop.gif",
                (index, _) => ValueTask.FromResult(frames[index]), new FrameLifetime());
            return await GifFitter.MeasureAsync(new GifEdit(source, 0, source.Count - 1, 1, null), limit, token).ConfigureAwait(false);
        }
    }

    private sealed class FrameLifetime : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
