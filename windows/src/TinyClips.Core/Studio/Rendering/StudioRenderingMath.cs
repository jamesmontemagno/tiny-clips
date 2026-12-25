using System.Globalization;

namespace TinyClips.Core.Studio.Rendering;

/// <summary>One output video frame and the source instant it samples.</summary>
public readonly record struct StudioExportFrame(int Index, double OutputTimeSeconds, double SourceTimeSeconds);

/// <summary>A run of screen-track audio samples copied into an export. The end is exclusive.</summary>
public readonly record struct StudioAudioSampleRange(long SourceStartSample, long SourceEndSample, long OutputStartSample)
{
    public long SampleCount => SourceEndSample - SourceStartSample;
}

/// <summary>
/// The sound of an export: the runs of the screen track it keeps, each with its place in the
/// output, and how many samples the finished track has. Between two runs that do not follow each
/// other in the output, and after the last one up to <paramref name="TotalSamples"/>, the track is
/// silent: that is where the video plays at another speed.
/// </summary>
public sealed record StudioAudioPlan(IReadOnlyList<StudioAudioSampleRange> Ranges, long TotalSamples);

/// <summary>Resolved click-ring geometry in canvas pixels.</summary>
public readonly record struct StudioClickRing(double CenterX, double CenterY, double Radius, double StrokeWidth, double Alpha);

/// <summary>An exact frame rate, as Media Foundation and MP4 store it.</summary>
public readonly record struct StudioFrameRate(int Numerator, int Denominator)
{
    public double FramesPerSecond => Numerator / (double)Denominator;

    /// <summary>The start of frame <paramref name="frameIndex"/> in 100 ns units, rounded to the nearest unit.</summary>
    public long FrameTimeTicks(long frameIndex) =>
        (long)((((Int128)frameIndex * StudioRenderingMath.MediaFoundationTicksPerSecond * Denominator) + (Numerator / 2)) / Numerator);
}

/// <summary>Small deterministic helpers shared by the Studio renderer, exporter, tests and check tool.</summary>
public static class StudioRenderingMath
{
    public const int MediaFoundationTicksPerSecond = 10_000_000;

    /// <summary>Samples in one AAC frame. An AAC track always ends on a multiple of this.</summary>
    public const int AacFrameSamples = 1024;

    /// <summary>
    /// The exact rate an export uses for a source frame rate: whole rates stay whole, NTSC rates
    /// (29.97, 59.94, 23.976) become n/1001, anything else is kept to a thousandth. A missing or
    /// impossible rate is treated as 30, and rates are limited to 1–240.
    /// </summary>
    public static StudioFrameRate FrameRate(double framesPerSecond)
    {
        var fps = double.IsFinite(framesPerSecond) && framesPerSecond > 0 ? Math.Clamp(framesPerSecond, 1, 240) : 30;
        var whole = Math.Round(fps, MidpointRounding.AwayFromZero);
        if (Math.Abs(fps - whole) < 0.005)
        {
            return new StudioFrameRate((int)whole, 1);
        }

        var ntsc = Math.Round(fps * 1.001, MidpointRounding.AwayFromZero);
        if (Math.Abs((fps * 1.001) - ntsc) < 0.005)
        {
            return new StudioFrameRate((int)ntsc * 1000, 1001);
        }

        var thousandths = (int)Math.Round(fps * 1000, MidpointRounding.AwayFromZero);
        var divisor = GreatestCommonDivisor(thousandths, 1000);
        return new StudioFrameRate(thousandths / divisor, 1000 / divisor);
    }

    /// <summary>
    /// The frames of an export at <paramref name="frameRate"/>. Frame <c>i</c> shows the source at
    /// the middle of its own duration, <c>(i + 0.5) / frameRate</c> of output time, which is the
    /// instant a paused preview shows for that frame. A last partial frame is dropped, so no frame
    /// ever shows a moment outside the kept range.
    /// </summary>
    public static IReadOnlyList<StudioExportFrame> BuildFramePlan(StudioProject project, double frameRate,
        StudioHighlightRange? excerpt = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!double.IsFinite(frameRate) || frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate), "Frame rate must be positive.");
        }

        var map = StudioTimeMap.FromProject(project);
        var timeline = project.SchemaVersion >= 2 ? StudioTimelineProjection.Map(project) : null;
        var duration = timeline?.Duration ?? map.OutputDuration;
        if (excerpt is { } range && (timeline is null || !(range.Start >= 0 && range.End <= duration && range.End > range.Start)))
            throw new StudioProjectInvalidException("The highlight is outside the edited step. Review its bounds.");
        var frameCount = CheckedFrameCount(excerpt?.Duration ?? duration, frameRate);
        var frames = new StudioExportFrame[frameCount];
        for (var index = 0; index < frameCount; index++)
        {
            var outputTime = (excerpt?.Start ?? 0) + (index + 0.5) / frameRate;
            frames[index] = new StudioExportFrame(index, outputTime,
                timeline?.SourcePositionAt(outputTime)?.SourceTime ?? map.OutputToSource(outputTime));
        }

        return frames;
    }

    // Keep only PCM samples in [In, Out); the audio pump writes the result from sample zero.
    internal static (long Start, long End) ExcerptAudio(StudioHighlightRange range, int rate, long totalSamples) =>
        (Math.Min(totalSamples, (long)Math.Ceiling(range.Start * rate - 1e-9)),
         Math.Min(totalSamples, (long)Math.Ceiling(range.End * rate - 1e-9)));

    public static int CheckedFrameCount(double outputDurationSeconds, double frameRate)
    {
        if (!double.IsFinite(outputDurationSeconds) || outputDurationSeconds <= 0)
        {
            throw new InvalidOperationException("Nothing is left to export after trimming.");
        }

        var exact = outputDurationSeconds * frameRate;
        if (exact >= int.MaxValue)
        {
            throw new InvalidOperationException("The video is too long to export.");
        }

        // The small allowance keeps a duration that is a whole number of frames, such as 2.7 s at
        // 30 fps, from losing its last frame to floating-point error.
        var count = (int)Math.Floor(exact + 1e-9);
        if (count < 1)
        {
            throw new InvalidOperationException("What is left after trimming is shorter than one output frame.");
        }

        return count;
    }

    /// <summary>The camera's own time for a source time. It may be negative or past the camera's end.</summary>
    public static double CameraSourceTime(StudioProject project, double sourceTimeSeconds)
    {
        ArgumentNullException.ThrowIfNull(project);
        return sourceTimeSeconds - (project.Sources.Camera?.StartOffset ?? 0);
    }

    public static bool CameraVisible(StudioProject project, double sourceTimeSeconds)
    {
        ArgumentNullException.ThrowIfNull(project);
        var camera = project.Sources.Camera;
        if (camera is null)
        {
            return false;
        }

        var time = sourceTimeSeconds - camera.StartOffset;
        return time >= 0 && time <= camera.Duration;
    }

    /// <summary>
    /// The audio an export keeps, as sample ranges of the screen track: one range for each piece
    /// of the time map that plays at the recording's own speed, each starting and ending on the
    /// sample nearest the piece's edge. A piece at another speed has no sound (section 7 of the
    /// project format): the output moves on by the time it takes, and the track is silent there.
    /// A muted project has no ranges and no samples.
    /// </summary>
    public static StudioAudioPlan BuildAudioPlan(StudioProject project, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        if (project.Audio.Muted)
        {
            return new StudioAudioPlan([], 0);
        }

        var map = StudioTimeMap.FromProject(project);
        var ranges = new List<StudioAudioSampleRange>(map.Pieces.Count);
        var silences = (project.Audio.Silences ?? []).OrderBy(range => range.Start).ToArray();
        long outputCursor = 0;
        foreach (var piece in map.Pieces)
        {
            if (piece.Rate != 1)
            {
                outputCursor += SecondsToSamples(piece.OutputDuration, sampleRate);
                continue;
            }

            var start = SecondsToSamples(piece.Start, sampleRate);
            var end = SecondsToSamples(piece.End, sampleRate);
            var cursor = start;
            foreach (var silence in silences)
            {
                var from = SecondsToSamples(silence.Start, sampleRate);
                if (from >= end) break;
                if (from > cursor) ranges.Add(new(cursor, from, outputCursor + cursor - start));
                cursor = Math.Max(cursor, SecondsToSamples(silence.End, sampleRate));
            }
            if (cursor < end) ranges.Add(new(cursor, end, outputCursor + cursor - start));
            // Only remove sound; the next piece stays at the same output position.
            outputCursor += end - start;
        }

        return new StudioAudioPlan(ranges, outputCursor);
    }

    /// <summary>The ranges of <see cref="BuildAudioPlan"/>.</summary>
    public static IReadOnlyList<StudioAudioSampleRange> BuildAudioRanges(StudioProject project, int sampleRate) =>
        BuildAudioPlan(project, sampleRate).Ranges;

    /// <summary>
    /// How many audio samples to write next to <paramref name="frameCount"/> video frames. An AAC
    /// track is padded to a whole number of 1024-sample frames, so the count is chosen to put that
    /// padded end as close to the end of the video as it can be: at most half an AAC frame (512
    /// samples, 10.7 ms at 48 kHz) before or after it. Never more than <paramref name="keptSamples"/>.
    /// </summary>
    public static long AudioSampleCount(long keptSamples, long frameCount, StudioFrameRate frameRate, int sampleRate)
    {
        if (keptSamples <= 0 || frameCount <= 0 || sampleRate <= 0)
        {
            return 0;
        }

        var videoEnd = (long)((((Int128)frameCount * frameRate.Denominator * sampleRate) + (frameRate.Numerator / 2)) / frameRate.Numerator);
        var wholeFrames = videoEnd - (videoEnd % AacFrameSamples);
        var target = wholeFrames > 0 && (videoEnd - wholeFrames) * 2 <= AacFrameSamples ? wholeFrames : videoEnd;
        return Math.Min(keptSamples, target);
    }

    /// <summary>Cuts <paramref name="ranges"/> off after <paramref name="sampleCount"/> output samples.</summary>
    public static IReadOnlyList<StudioAudioSampleRange> LimitAudioRanges(IReadOnlyList<StudioAudioSampleRange> ranges, long sampleCount)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        var limited = new List<StudioAudioSampleRange>(ranges.Count);
        foreach (var range in ranges)
        {
            var room = sampleCount - range.OutputStartSample;
            if (room <= 0)
            {
                break;
            }

            limited.Add(range.SampleCount <= room ? range : range with { SourceEndSample = range.SourceStartSample + room });
        }

        return limited;
    }

    public static long SecondsToSamples(double seconds, int sampleRate) =>
        (long)Math.Round(seconds * sampleRate, MidpointRounding.AwayFromZero);

    public static long SecondsToMfTicks(double seconds) =>
        (long)Math.Round(seconds * MediaFoundationTicksPerSecond, MidpointRounding.AwayFromZero);

    public static (double StartX, double StartY, double EndX, double EndY) GradientEndpoints(double width, double height, double degrees = 45)
    {
        var normalizedDegrees = double.IsFinite(degrees) ? Math.Clamp(degrees, 0, 360) : 45;
        var radians = normalizedDegrees * Math.PI / 180;
        var directionX = Math.Cos(radians);
        var directionY = Math.Sin(radians);
        var halfLength = (Math.Abs(directionX) * width + Math.Abs(directionY) * height) / 2;
        var offsetX = directionX * halfLength;
        var offsetY = directionY * halfLength;
        return (
            width / 2 - offsetX,
            height / 2 - offsetY,
            width / 2 + offsetX,
            height / 2 + offsetY);
    }

    /// <summary>
    /// The name an export or poster is written under until it is complete: next to the final file,
    /// so the move into place stays on one volume, and with an extension the Clips Library does
    /// not scan.
    /// </summary>
    public static string TemporaryOutputPath(string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        var directory = Path.GetDirectoryName(outputPath);
        var name = string.Create(CultureInfo.InvariantCulture, $".{Path.GetFileNameWithoutExtension(outputPath)}.{Guid.NewGuid():N}{TemporaryExtension}");
        return Path.Combine(string.IsNullOrEmpty(directory) ? "." : directory, name);
    }

    public const string TemporaryExtension = ".tcexport";

    /// <summary>
    /// The name a finished video waits under until it is given its own: in the folder of
    /// <paramref name="outputPath"/>, so that giving it its name is a rename, and a name
    /// <see cref="DeleteStaleTemporaryFiles"/> removes should the app be gone before that. It
    /// does not have the output's name in it. The exporter writes under a temporary name of its
    /// own made from this one, and a path may only be so long.
    /// </summary>
    public static string StagedOutputPath(string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        var name = string.Create(CultureInfo.InvariantCulture, $".studio-export.{Guid.NewGuid():N}{TemporaryExtension}");
        return Path.Combine(string.IsNullOrEmpty(directory) ? "." : directory, name);
    }

    /// <summary>
    /// Deletes what an export that was killed left behind in <paramref name="folder"/>: files
    /// named exactly as <see cref="TemporaryOutputPath"/> names them that were last written to,
    /// and created, at least <paramref name="olderThan"/> ago. Nothing else is touched, folders
    /// inside it are not looked into, and a file that anything has open, as an export that is
    /// still running has its own, is left whatever its age. Never throws.
    /// </summary>
    /// <returns>How many files were deleted.</returns>
    public static int DeleteStaleTemporaryFiles(string folder, TimeSpan olderThan)
    {
        var deleted = 0;
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                return 0;
            }

            var newest = DateTime.UtcNow - (olderThan > TimeSpan.Zero ? olderThan : TimeSpan.Zero);
            foreach (var path in Directory.EnumerateFiles(folder, "*" + TemporaryExtension, SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var file = new FileInfo(path);
                    if (IsTemporaryName(file.Name) && file.LastWriteTimeUtc <= newest && file.CreationTimeUtc <= newest)
                    {
                        // Media Foundation lets the file it is writing be deleted under it, so
                        // a plain delete would take a running export's file. Opening it for
                        // nobody else fails while anyone has it open, and deletes it otherwise.
                        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose))
                        {
                        }

                        deleted++;
                    }
                }
                catch (Exception)
                {
                    // In use, protected, or gone in the meantime: not this call's to remove.
                }
            }
        }
        catch (Exception)
        {
            // The folder cannot be listed. There is nothing to clean up that can be reached.
        }

        return deleted;
    }

    /// <summary>
    /// Whether a file name is one <see cref="TemporaryOutputPath"/> makes: a dot, the output's
    /// name, a dot, 32 lower-case hexadecimal digits, and <see cref="TemporaryExtension"/>.
    /// </summary>
    internal static bool IsTemporaryName(string fileName)
    {
        const int idLength = 32;
        var idStart = fileName.Length - TemporaryExtension.Length - idLength;
        if (idStart < 2 || fileName[0] != '.' || fileName[idStart - 1] != '.' || !fileName.EndsWith(TemporaryExtension, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var digit in fileName.AsSpan(idStart, idLength))
        {
            if (digit is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The ring of the ring style that a click draws at <paramref name="sourceTimeSeconds"/>,
    /// following section 6.7 of the format, whatever style the clicks have.
    /// </summary>
    public static bool TryComputeClickRing(
        StudioClickEvent click,
        double sourceTimeSeconds,
        StudioEvents events,
        StudioProject project,
        StudioResolvedScreen screen,
        out StudioClickRing ring)
    {
        ring = default;
        if (!TryResolveClick(click, sourceTimeSeconds, events, project, screen, out var resolved))
        {
            return false;
        }

        var overlay = project.Overlays.Clicks;
        var diameter = Math.Max(0, overlay.Size) * resolved.Scale;
        var radius = (diameter / 2) + (diameter * 0.58 * resolved.Progress);
        var stroke = Math.Max(0, overlay.StrokeWidth) * resolved.Scale;
        var alpha = (1 - resolved.Progress) * Math.Clamp(overlay.Opacity, 0, 1);

        ring = new StudioClickRing(resolved.CenterX, resolved.CenterY, radius, stroke, alpha);
        return alpha > 1e-12 && stroke > 0 && double.IsFinite(radius) && double.IsFinite(resolved.CenterX) && double.IsFinite(resolved.CenterY);
    }

    /// <summary>
    /// Adds what a click draws at <paramref name="sourceTimeSeconds"/>, in the style of the
    /// project's clicks, to <paramref name="primitives"/>, following section 6.7 of the format.
    /// Returns whether the click drew anything.
    /// </summary>
    public static bool TryComputeClickEffect(
        StudioClickEvent click,
        double sourceTimeSeconds,
        StudioEvents events,
        StudioProject project,
        StudioResolvedScreen screen,
        List<StudioClickPrimitive> primitives)
    {
        ArgumentNullException.ThrowIfNull(primitives);
        if (!TryResolveClick(click, sourceTimeSeconds, events, project, screen, out var resolved))
        {
            return false;
        }

        var overlay = project.Overlays.Clicks;
        var before = primitives.Count;
        StudioClickEffects.Append(
            primitives,
            overlay.Style,
            resolved.CenterX,
            resolved.CenterY,
            Math.Max(0, overlay.Size) * resolved.Scale,
            Math.Max(0, overlay.StrokeWidth) * resolved.Scale,
            overlay.Opacity,
            resolved.Progress,
            click.T);
        return primitives.Count > before;
    }

    /// <summary>Where a click draws, how large a point of its size is, and how far through its duration it is, as every style needs them.</summary>
    private readonly record struct ResolvedClick(double CenterX, double CenterY, double Scale, double Progress);

    private static bool TryResolveClick(
        StudioClickEvent click,
        double sourceTimeSeconds,
        StudioEvents events,
        StudioProject project,
        StudioResolvedScreen screen,
        out ResolvedClick resolved)
    {
        ArgumentNullException.ThrowIfNull(click);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(project);
        resolved = default;
        var overlay = project.Overlays.Clicks;
        if (!overlay.Enabled || !(overlay.Duration > 0) || !(overlay.Opacity > 0))
        {
            return false;
        }

        var elapsed = sourceTimeSeconds - click.T;
        if (!(elapsed >= 0) || elapsed > overlay.Duration)
        {
            return false;
        }

        var source = screen.Source;
        if (!(source.Width > 0) || !(source.Height > 0) || project.Sources.Screen.Width <= 0)
        {
            return false;
        }

        if (click.X < source.X || click.Y < source.Y || click.X > source.X + source.Width || click.Y > source.Y + source.Height)
        {
            return false;
        }

        var captureScale = events.Capture.Scale > 0 ? events.Capture.Scale : 1;
        var captureRatio = events.Capture.Width > 0 ? project.Sources.Screen.Width / (double)events.Capture.Width : 1;
        var k = captureScale * captureRatio * (screen.Rect.Width / (source.Width * project.Sources.Screen.Width));
        var centerX = screen.Rect.X + (((click.X - source.X) / source.Width) * screen.Rect.Width);
        var centerY = screen.Rect.Y + (((click.Y - source.Y) / source.Height) * screen.Rect.Height);
        resolved = new ResolvedClick(centerX, centerY, k, elapsed / overlay.Duration);
        return true;
    }

    /// <summary>
    /// The pointer Studio draws at <paramref name="sourceTimeSeconds"/> and the canvas rectangle
    /// its image fills, following section 6.11 of the format. The state's opacity is that of an
    /// idle pointer fading; the screen layer's opacity applies on top of it.
    /// </summary>
    public static bool TryComputePointerRect(
        StudioProject project,
        StudioEvents? events,
        double sourceTimeSeconds,
        StudioResolvedScreen? screen,
        out StudioPointerState state,
        out StudioCursorShape? shape,
        out StudioFrameRect rect)
    {
        ArgumentNullException.ThrowIfNull(project);
        rect = default;
        shape = null;
        if (!StudioPointer.TryGetState(project, events, sourceTimeSeconds, out state))
        {
            return false;
        }

        if (screen is not { } shown || !(shown.Opacity > 0))
        {
            return false;
        }

        shape = StudioPointer.FindShape(events!, state.Shape);
        var source = shown.Source;
        if (shape is null || !(source.Width > 0) || !(source.Height > 0) || project.Sources.Screen.Width <= 0)
        {
            return false;
        }

        var capture = events!.Capture;
        var captureScale = capture.Scale > 0 ? capture.Scale : 1;
        var captureRatio = capture.Width > 0 ? project.Sources.Screen.Width / (double)capture.Width : 1;
        var k = captureScale * captureRatio * (shown.Rect.Width / (source.Width * project.Sources.Screen.Width));
        // The shape is in points, as the real pointer was, so 100% is as large on the screen as
        // the pointer was while recording.
        var s = k * Math.Clamp(project.Overlays.Cursor.Size, StudioPointer.SmallestSize, StudioPointer.LargestSize) * state.BounceScale;
        var centerX = shown.Rect.X + (((state.X - source.X) / source.Width) * shown.Rect.Width);
        var centerY = shown.Rect.Y + (((state.Y - source.Y) / source.Height) * shown.Rect.Height);
        rect = new StudioFrameRect(centerX - (shape.HotX * s), centerY - (shape.HotY * s), shape.Width * s, shape.Height * s);
        return double.IsFinite(rect.X) && double.IsFinite(rect.Y) && double.IsFinite(rect.Width) && double.IsFinite(rect.Height);
    }

    private static int GreatestCommonDivisor(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return Math.Max(1, Math.Abs(a));
    }
}
