using System.Globalization;
using System.Text.RegularExpressions;

namespace TinyClips.Core.Studio;

public sealed record StudioPlanChapter(string SegmentId, string TakeId, string ClipId, double Start, double End, string WorkingTitle)
{
    public string TimeText => StudioPlanChapters.FormatTime(Start);
    public string SuggestedTitle => StudioPlanChapters.PublicTitle(WorkingTitle) ?? "";
}

public sealed partial class StudioPlanChapters
{
    private readonly StudioTimelineMap? _map;

    private StudioPlanChapters(StudioTimelineMap? map, IReadOnlyList<StudioPlanChapter> rows)
    {
        _map = map;
        Rows = rows;
    }

    public IReadOnlyList<StudioPlanChapter> Rows { get; }

    // Null means the lane and its time map disagree, not an empty plan.
    public static StudioPlanChapters? Build(StudioProject manifest, StudioTimelineMap? map)
    {
        var lane = manifest.Timeline?.Clips ?? [];
        if (lane.Length == 0) return map is null ? new(null, []) : null;
        if (manifest.Plan is not { } plan || map is null || lane.Length != map.Clips.Count) return null;

        var segments = new Dictionary<string, StudioPlanSegment>(StringComparer.Ordinal);
        foreach (var segment in plan.Segments)
        {
            if (!segments.TryAdd(segment.Id, segment)) return null;
        }

        var rows = new List<StudioPlanChapter>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? activeRun = null;
        for (var i = 0; i < lane.Length; i++)
        {
            var clip = lane[i];
            var time = map.Clips[i];
            if (clip.Id != time.ClipId || clip.SourceId != time.SourceId || time.ProjectStart >= 9e12) return null;
            if (clip.SegmentId is not { } id || !segments.TryGetValue(id, out var segment)
                || segment.Status != StudioSegmentStatus.Recorded || segment.ActiveTakeId is not { } take
                || take != clip.TakeId)
            {
                activeRun = null;
                continue;
            }

            if (id == activeRun) continue;
            if (!seen.Add(id) || segment.ActiveTake is null) return null;
            activeRun = id;
            if (rows.Count != 0) rows[^1] = rows[^1] with { End = time.ProjectStart };
            rows.Add(new(id, take, clip.Id, time.ProjectStart, map.Duration, segment.Title));
        }
        return new(map, rows);
    }

    public bool Matches(StudioPlanChapters other)
    {
        if (!Rows.SequenceEqual(other.Rows)) return false;
        if (ReferenceEquals(_map, other._map)) return true;
        if (_map is not { } before || other._map is not { } after || before.Clips.Count != after.Clips.Count) return false;
        return before.Clips.Zip(after.Clips).All(pair =>
            pair.First.ClipId == pair.Second.ClipId && pair.First.SourceId == pair.Second.SourceId
            && pair.First.ProjectStart == pair.Second.ProjectStart && pair.First.ProjectEnd == pair.Second.ProjectEnd
            && pair.First.Entry == pair.Second.Entry && pair.First.TimeMap.Pieces.SequenceEqual(pair.Second.TimeMap.Pieces));
    }

    public static (string Text, string? Message) Preview(IEnumerable<(StudioPlanChapter Chapter, string Title, bool Included)> rows)
    {
        var lines = new List<string>();
        var times = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (chapter, input, included) in rows)
        {
            if (!included) continue;
            if (PublicTitle(input) is not { } title)
                return ("", "Replace blank or file-like titles, or leave them out.");
            var time = chapter.TimeText;
            if (!times.Add(time))
                return ("", "Some times display the same. Combine the titles and leave out one of those labels.");
            lines.Add($"{time} {title}");
        }
        return lines.Count == 0 ? ("", "Include at least one label to copy.") : (string.Join('\n', lines), null);
    }

    internal static string? PublicTitle(string value)
    {
        var title = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return title.Length == 0 || title.Any(char.IsControl) || FileLikeTitle().IsMatch(title) ? null : title;
    }

    // A numeric suffix after a digit is usually a decimal or version, not a file extension.
    [GeneratedRegex(@"[/\\]|^[A-Za-z]:\S|(?:^|[^ .])\.(?:\p{L}[\p{L}\p{N}]{0,15}|7z|3g[2p])$|[^ .\p{N}]\.[0-9]{1,16}$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex FileLikeTitle();

    internal static string FormatTime(double seconds)
    {
        var ms = (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
        var hours = ms / 3_600_000;
        var time = FormattableString.Invariant($"{ms / 60_000 % 60:00}:{ms / 1000 % 60:00}");
        if (hours > 0) time = hours.ToString("00", CultureInfo.InvariantCulture) + ":" + time;
        return ms % 1000 == 0 ? time : time + FormattableString.Invariant($".{ms % 1000:000}");
    }
}
