namespace TinyClips.Core.Studio.Editing;

/// <summary>The part of the finished video that Studio's Make GIF turns into a GIF, in seconds of the video.</summary>
public readonly record struct StudioGifRange(double Start, double End)
{
    /// <summary>A GIF from a selection is as long as one from the video editor can be.</summary>
    public const double MaxSeconds = 30;
    public const double DefaultSeconds = 5;

    // A default range shorter than this, at the end of the video, starts earlier instead.
    private const double ShortestDefault = 1;
    // Values come from boxes showing tenths of a second.
    private const double Tolerance = 1e-6;

    public double Length => End - Start;

    /// <summary>Five seconds from the playhead, or the last five seconds when the playhead is at the end.</summary>
    public static StudioGifRange Default(double playhead, double duration)
    {
        if (!double.IsFinite(duration) || duration <= 0) return new(0, 0);
        var start = Math.Clamp(double.IsFinite(playhead) ? playhead : 0, 0, duration);
        var end = Math.Min(start + DefaultSeconds, duration);
        if (end - start < ShortestDefault)
        {
            end = duration;
            start = Math.Max(0, duration - DefaultSeconds);
        }
        return new(start, end);
    }

    /// <summary>Why <paramref name="start"/> to <paramref name="end"/> can't be made into a GIF, or null.</summary>
    public static string? Problem(double start, double end, double duration)
    {
        if (!double.IsFinite(duration) || duration <= 0) return "There is no video to make a GIF from.";
        if (!double.IsFinite(start) || !double.IsFinite(end) || start < -Tolerance || end > duration + Tolerance)
            return "Choose times within the video.";
        if (end <= start + Tolerance) return "Set the end after the start.";
        return end - start > MaxSeconds + Tolerance ? "Choose 30 seconds or less." : null;
    }
}
