using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio.Editing;
using Vortice.Direct3D11;

namespace TinyClips.Core.Studio.Rendering;

/// <summary>
/// Studio's Make GIF: a GIF editor input of the finished video over a range, silent and at 1x.
/// Each frame is drawn as an export draws it, when the editor asks for it, so the editor works
/// on a snapshot of the project and later edits in Studio don't change it.
/// </summary>
public static class StudioGifInput
{
    public const string DefaultName = "Studio selection.gif";

    /// <summary>"Name GIF.gif" for a project with a usable name, else <see cref="DefaultName"/>.</summary>
    public static string SuggestedName(string? projectName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string((projectName ?? "").Where(c => !invalid.Contains(c)).ToArray()).Trim().TrimEnd('.');
        return name.Length == 0 ? DefaultName : $"{name} GIF.gif";
    }

    public static Task<GifEditorSource> PrepareAsync(StudioKitSnapshot snapshot, StudioGifRange range,
        double framesPerSecond, int maxWidth, string suggestedName, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWidth);
        var project = snapshot.Project;
        var duration = snapshot.Duration;
        if (StudioGifRange.Problem(range.Start, range.End, duration) is { } problem)
            throw new StudioProjectInvalidException(problem);
        if (StudioFinishedCaptionTrack.WouldDrawStale(project))
            throw new StudioProjectInvalidException(StudioFinishedCaptionTrack.ReviewMessage);

        // The boxes show tenths, so a range can be a hair past the video or the limit.
        var start = Math.Clamp(range.Start, 0, duration);
        var end = Math.Min(Math.Min(range.End, duration), start + StudioGifRange.MaxSeconds);
        var schedule = VideoEditorInput.Schedule(start, end, duration, framesPerSecond);
        var natural = StudioCanvasMath.NaturalSize(project);
        var scale = Math.Min(1, maxWidth / natural.Width);
        var width = (int)Math.Max(2, 2 * Math.Floor(natural.Width * scale / 2));
        var height = (int)Math.Max(2, 2 * Math.Floor(natural.Height * scale / 2));
        var paths = snapshot.Paths;
        return Task.Run(() =>
        {
            var reader = new Reader(project, paths, width, height, token);
            try
            {
                // Draw the first frame before handing off: a missing recording is a Studio error.
                reader.Read(schedule.SourceTimes[0].TotalSeconds, token);
                return GifEditorSource.FromVideo(width, height, schedule.Starts, schedule.Duration, suggestedName,
                    (index, cancellation) => new ValueTask<CapturedFrame>(Task.Run(
                        () => reader.Read(schedule.SourceTimes[index].TotalSeconds, cancellation), cancellation)),
                    reader, GifSelectionOrigin.Studio);
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }, token);
    }

    // GifEditorSource serializes reads and drains the last one before releasing the renderer.
    private sealed class Reader : IDisposable, IAsyncDisposable
    {
        private readonly StudioMediaFoundation.Scope? _foundation;
        private readonly StudioGraphicsDevice? _graphics;
        private readonly ID3D11Texture2D? _target;
        private readonly StudioTimelineRenderer? _renderer;
        private readonly int _width;
        private readonly int _height;

        public Reader(StudioProject project, StudioProjectPaths paths, int width, int height, CancellationToken token)
        {
            _width = width;
            _height = height;
            try
            {
                if (project.SchemaVersion >= 2)
                    StudioSourceFiles.RequireTimeline(project, paths);
                else
                    StudioSourceFiles.Require(StudioSourceFiles.Screen(project, paths), "screen recording");
                token.ThrowIfCancellationRequested();
                _foundation = StudioMediaFoundation.Startup();
                _graphics = StudioGraphicsDevice.Create();
                _target = _graphics.CreateRenderTexture(width, height);
                lock (_graphics.Gate)
                    _renderer = new StudioTimelineRenderer(project, paths, _graphics);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public CapturedFrame Read(double time, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] pixels;
            lock (_graphics!.Gate)
            {
                _renderer!.Render(time, _target!, _width, _height, StudioRenderQuality.Export, token);
                pixels = _graphics.ReadTexture(_target!);
            }
            token.ThrowIfCancellationRequested();
            return new CapturedFrame(pixels, _width, _height);
        }

        public ValueTask DisposeAsync() => new(Task.Run(Dispose));

        public void Dispose()
        {
            if (_graphics is not null)
            {
                lock (_graphics.Gate)
                    _renderer?.Dispose();
            }
            _target?.Dispose();
            _graphics?.Dispose();
            _foundation?.Dispose();
        }
    }
}
