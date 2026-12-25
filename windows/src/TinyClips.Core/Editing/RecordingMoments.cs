namespace TinyClips.Core.Editing;

/// <summary>
/// Moments guide the trimmer or Studio playhead. Only Studio projects persist them, never exports.
/// </summary>
public static class RecordingMoments
{
    /// <summary>Marks closer together than this count once.</summary>
    public const double Tolerance = 0.01;

    /// <summary>
    /// Sorted, distinct moments that each land on a frame the trimmer can show. A recording can
    /// end before its last mark when the final frames never reached the file, so a later mark
    /// moves back onto the last frame instead of past the end.
    /// </summary>
    public static IReadOnlyList<double> Playable(IEnumerable<double> marks, double duration, double frameDuration)
    {
        if (!double.IsFinite(duration) || duration <= 0)
        {
            return [];
        }

        var frame = double.IsFinite(frameDuration) && frameDuration > 0 ? frameDuration : VideoTrimRange.FallbackFrameDuration;
        var latest = Math.Max(0, duration - frame);
        var moments = new List<double>();
        foreach (var mark in marks.Where(m => double.IsFinite(m) && m >= 0).Order())
        {
            var moment = Math.Min(mark, latest);
            // The same comparison as Next and Previous, so every kept moment can be reached.
            if (moments.Count > 0 && moment <= moments[^1] + Tolerance)
            {
                continue;
            }

            moments.Add(moment);
        }

        return moments;
    }

    /// <summary>The first moment after <paramref name="position"/>, or null when there is none.</summary>
    public static int? Next(IReadOnlyList<double> moments, double position)
    {
        for (var i = 0; i < moments.Count; i++)
        {
            if (moments[i] > position + Tolerance)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>The last moment before <paramref name="position"/>, or null when there is none.</summary>
    public static int? Previous(IReadOnlyList<double> moments, double position)
    {
        for (var i = moments.Count - 1; i >= 0; i--)
        {
            if (moments[i] < position - Tolerance)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// The recording time a mark can point at: null while not recording, while paused, or until a
    /// frame has reached the encoder, since the clock starts before the file has anything to show.
    /// </summary>
    public static TimeSpan? PlayableTime(bool recording, bool paused, bool frameWritten, TimeSpan elapsed) =>
        recording && !paused && frameWritten && elapsed >= TimeSpan.Zero ? elapsed : null;

    public static string Announcement(int index, int count, double seconds) =>
        $"Moment {index + 1} of {count}, {VideoTrimRange.FormatTime(seconds)}.";

    /// <summary>What Clear all marks says it did, for a screen reader: "Cleared 3 marks." or "Cleared 1 mark."</summary>
    public static string ClearedAnnouncement(int count) =>
        count == 1 ? "Cleared 1 mark." : $"Cleared {count} marks.";
}
