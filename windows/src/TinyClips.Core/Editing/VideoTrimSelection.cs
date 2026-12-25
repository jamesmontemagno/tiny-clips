using System.Globalization;

namespace TinyClips.Core.Editing;

/// <summary>What the video trimmer's primary button does for the current edits.</summary>
public enum VideoTrimAction
{
    /// <summary>The saved recording is unchanged, so closing keeps it as it is.</summary>
    Done,

    /// <summary>Renders the edits into a new, uniquely named MP4 beside the kept original.</summary>
    SaveCopy,
}

/// <summary>What the saved MP4 contains for sound.</summary>
public enum VideoTrimAudio
{
    Included,
    Removed,
    NoAudio,
}

/// <summary>Why a requested In or Out mark did not land where it was asked to.</summary>
public enum VideoTrimLimit
{
    None,
    SourceStart,
    SourceEnd,
    MinimumLength,
}

/// <summary>A mark after clamping, with the limit that stopped it, if any.</summary>
public readonly record struct VideoTrimMark(double Seconds, VideoTrimLimit Limit);

/// <summary>
/// Source-time rules for the video trimmer: one In and one Out on the recording's own clock.
/// In and Out are never swapped; only the edge being moved is clamped.
/// </summary>
public static class VideoTrimRange
{
    /// <summary>Anything closer to an end than this is the end itself.</summary>
    public const double Tolerance = 0.001;

    /// <summary>The shortest selection, unless the whole recording is shorter.</summary>
    public const double PreferredMinimumLength = 0.1;

    /// <summary>Used when the recording does not report its frame rate.</summary>
    public const double FallbackFrameDuration = 1.0 / 30.0;

    public static double MinimumLength(double duration) =>
        Math.Min(PreferredMinimumLength, Math.Max(0, duration));

    /// <summary>Moves In to <paramref name="requested"/>, keeping it at least the minimum before Out.</summary>
    public static VideoTrimMark ClampStart(double requested, double end, double duration)
    {
        var latest = Math.Max(0, end - MinimumLength(duration));
        if (!double.IsFinite(requested) || requested < 0)
        {
            return new(0, VideoTrimLimit.SourceStart);
        }

        return requested > latest + Tolerance * 0.01
            ? new(latest, VideoTrimLimit.MinimumLength)
            : new(Math.Min(requested, latest), VideoTrimLimit.None);
    }

    /// <summary>Moves Out to <paramref name="requested"/>, keeping it at least the minimum after In.</summary>
    public static VideoTrimMark ClampEnd(double requested, double start, double duration)
    {
        var total = Math.Max(0, duration);
        var earliest = Math.Min(total, start + MinimumLength(duration));
        if (!double.IsFinite(requested) || requested > total)
        {
            return new(total, VideoTrimLimit.SourceEnd);
        }

        return requested < earliest - Tolerance * 0.01
            ? new(earliest, VideoTrimLimit.MinimumLength)
            : new(Math.Max(requested, earliest), VideoTrimLimit.None);
    }

    /// <summary>
    /// Where Play starts: the playhead when it is inside the selection, otherwise In. Out is
    /// exclusive, so a playhead parked on Out starts again from In.
    /// </summary>
    public static double PlaybackStart(double position, double start, double end) =>
        position < start - Tolerance || position >= end - Tolerance ? start : position;

    /// <summary>One frame of the source, from its frame rate, or the fallback when unknown.</summary>
    public static double FrameDuration(uint numerator, uint denominator)
    {
        if (numerator == 0 || denominator == 0)
        {
            return FallbackFrameDuration;
        }

        var frame = denominator / (double)numerator;
        return double.IsFinite(frame) && frame > 0 && frame <= 1 ? frame : FallbackFrameDuration;
    }

    /// <summary>The start of the next or previous frame from <paramref name="position"/>.</summary>
    public static double StepFrame(double position, double frameDuration, int direction, double duration)
    {
        if (frameDuration <= 0 || duration <= 0 || direction == 0)
        {
            return Math.Clamp(position, 0, Math.Max(0, duration));
        }

        var index = position / frameDuration;
        var target = direction > 0
            ? (Math.Floor(index + 1e-6) + direction) * frameDuration
            : (Math.Ceiling(index - 1e-6) + direction) * frameDuration;
        return Math.Clamp(target, 0, duration);
    }

    /// <summary>A source time for the trimmer, such as "01:04.250", with milliseconds.</summary>
    public static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, double.IsFinite(seconds) ? seconds : 0));
        return time.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}.{time.Milliseconds:D3}")
            : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes:D2}:{time.Seconds:D2}.{time.Milliseconds:D3}");
    }

    /// <summary>A length, such as "8 s", "2.5 s" or "1 min 4.2 s".</summary>
    public static string FormatLength(double seconds)
    {
        seconds = Math.Max(0, double.IsFinite(seconds) ? seconds : 0);
        var tenths = Math.Round(seconds, 1, MidpointRounding.AwayFromZero);
        if (tenths < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tenths:0.#} s");
        }

        var minutes = (int)(tenths / 60);
        var rest = tenths - minutes * 60;
        return rest < 0.05
            ? string.Create(CultureInfo.InvariantCulture, $"{minutes} min")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes} min {rest:0.#} s");
    }
}

/// <summary>
/// Everything the Windows video trimmer promises about the MP4 it would save, derived from one
/// selection. Labels, enablement and the export all read the same snapshot, so what the footer
/// says is what gets written. Preview speed is not part of it: on Windows it only changes
/// playback, and the saved video always plays at 1x.
/// </summary>
public sealed record VideoTrimSnapshot
{
    private VideoTrimSnapshot(double duration, double start, double end, bool removeAudio, bool hasAudioTrack)
    {
        Duration = Math.Max(0, duration);
        Start = Math.Clamp(start, 0, Duration);
        End = Math.Clamp(end, Start, Duration);
        HasAudioTrack = hasAudioTrack;
        RemoveAudio = removeAudio && hasAudioTrack;
    }

    public double Duration { get; }

    public double Start { get; }

    public double End { get; }

    public bool HasAudioTrack { get; }

    /// <summary>Whether the saved MP4 drops the recorded sound. Always false without an audio track.</summary>
    public bool RemoveAudio { get; }

    public static VideoTrimSnapshot Create(double duration, double start, double end, bool removeAudio, bool hasAudioTrack) =>
        new(duration, start, end, removeAudio, hasAudioTrack);

    public bool IsRangeEdited =>
        Start > VideoTrimRange.Tolerance || End < Duration - VideoTrimRange.Tolerance;

    public bool IsEdited => IsRangeEdited || RemoveAudio;

    public VideoTrimAction Action => IsEdited ? VideoTrimAction.SaveCopy : VideoTrimAction.Done;

    public double SelectionLength => End - Start;

    /// <summary>The saved video's length. Windows never retimes, so this is the selection.</summary>
    public double OutputDuration => SelectionLength;

    public VideoTrimAudio Audio =>
        !HasAudioTrack ? VideoTrimAudio.NoAudio : RemoveAudio ? VideoTrimAudio.Removed : VideoTrimAudio.Included;

    public string PrimaryLabel => Action == VideoTrimAction.Done ? "Done" : "Save a copy";

    public string PrimaryHelp => Action == VideoTrimAction.Done
        ? "Close the trimmer. The recording is already saved."
        : "Save the edits as a new MP4. The original recording is kept unchanged.";

    public string AudioText => Audio switch
    {
        VideoTrimAudio.Included => "Audio included",
        VideoTrimAudio.Removed => "Audio removed",
        _ => "No audio",
    };

    /// <summary>The footer's first line, describing the file rather than the timeline.</summary>
    public string ResultSummary => Action == VideoTrimAction.Done
        ? $"MP4 · {VideoTrimRange.FormatLength(Duration)} · Already saved"
        : $"MP4 · {VideoTrimRange.FormatLength(OutputDuration)} · 1x · {AudioText}";

    /// <summary>The footer's second line: what happens to the original and where a new file goes.</summary>
    public string OriginalPolicy(string destinationFolder) => Action == VideoTrimAction.Done
        ? "No duplicate or re-encode."
        : $"Original kept. New file in {destinationFolder}.";

    /// <summary>The suffix for the new file's name.</summary>
    public string FileNameSuffix => (IsRangeEdited, RemoveAudio) switch
    {
        (true, true) => " (trimmed, no audio)",
        (true, false) => " (trimmed)",
        _ => " (no audio)",
    };
}
