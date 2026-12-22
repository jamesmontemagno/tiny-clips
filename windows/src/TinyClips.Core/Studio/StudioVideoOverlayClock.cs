namespace TinyClips.Core.Studio;

/// <summary>
/// Which second of a video annotation's file is drawn at a source time of its clip (section 6.10
/// of the project format). The video plays on the clip's edited clock: a cut skips what it hides,
/// a speed change plays it faster or slower, and a trim before its start counts as played. The
/// same on the Mac, checked by <c>shared/studio/fixtures/overlays/video-clock.json</c>.
/// </summary>
public static class StudioVideoOverlayClock
{
    /// <summary>A loop shorter than this, in seconds, holds its last frame instead.</summary>
    public const double ShortestLoop = 0.1;

    /// <summary>
    /// How long the video has played at <paramref name="time"/>, in seconds of output, or null
    /// outside <c>[start, end)</c>, where it is not shown.
    /// </summary>
    public static double? Elapsed(double time, double start, double end, StudioTimeMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (!(start <= time && time < end))
        {
            return null;
        }

        var trimStart = map.TrimStart;
        return Math.Max(0, trimStart - start) + (map.SourceToOutput(time) - map.SourceToOutput(Math.Max(start, trimStart)));
    }

    /// <summary>
    /// The second of the file shown after <paramref name="elapsed"/> seconds: from
    /// <paramref name="mediaStart"/>, again from there when it loops, and otherwise held on the
    /// last frame once the file ends.
    /// </summary>
    public static double MediaTime(double elapsed, double mediaStart, bool loops, double duration)
    {
        var begin = Math.Clamp(double.IsFinite(mediaStart) ? mediaStart : 0, 0, Math.Max(0, duration));
        var played = Math.Max(0, elapsed);
        var loop = duration - begin;
        return loops && loop >= ShortestLoop
            ? begin + (played % loop)
            : Math.Min(begin + played, duration);
    }

    /// <summary>
    /// The second of <paramref name="annotation"/>'s file shown at <paramref name="time"/>, a source
    /// time of the clip whose edits made <paramref name="map"/>, or null when it is not shown.
    /// </summary>
    public static double? MediaTime(double time, StudioAnnotation annotation, double duration, StudioTimeMap map)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        return Elapsed(time, annotation.Start, annotation.End, map) is { } elapsed
            ? MediaTime(elapsed, annotation.ResolvedMediaStart, annotation.MediaLoop, duration)
            : null;
    }
}
