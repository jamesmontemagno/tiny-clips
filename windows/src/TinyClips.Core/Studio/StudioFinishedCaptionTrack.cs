using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TinyClips.Core.Studio;

/// <summary>The reviewed output track. Neither a draft nor an export choice belongs in the manifest.</summary>
public static class StudioFinishedCaptionTrack
{
    public const string ReviewMessage = "Audio changed — review captions or export without captions in Studio.";

    internal static void Validate(StudioProject project)
    {
        var track = project.Timeline?.FinishedCaptions;
        if ((project.SchemaVersion == 4) != (track is not null))
            throw new StudioProjectInvalidException("Finished captions require Studio project version 4 and a timeline.");
        if (track is null) return;

        var mix = track.ReviewedMix;
        if (mix is not { Length: 69 } || !mix.StartsWith("mix1:", StringComparison.Ordinal)
            || mix.AsSpan(5).ContainsAnyExcept("0123456789abcdef"))
            throw new StudioProjectInvalidException("Invalid finished caption mix fingerprint.");

        // A shorter cut must not drop corrections beyond its new end. Clip at output, not on load.
        foreach (var cue in track.Cues)
        {
            if (!double.IsFinite(cue.Start) || !double.IsFinite(cue.End) || cue.Start < 0 || cue.End <= cue.Start
                || cue.Words.Any(word => !double.IsFinite(word.Start) || !double.IsFinite(word.End)
                    || word.Start < 0 || word.End < word.Start))
                throw new StudioProjectInvalidException("Invalid finished caption or word timing.");
        }
    }

    /// <summary>Use the same one-clip identity for a v1 review as for its later authorized, owned copy.</summary>
    public static string Fingerprint(StudioProject manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var project = StudioTimelineEditing.ToTimelineProject(manifest);
        var map = StudioTimelineProjection.Map(project);
        var timeline = project.Timeline!;
        var sources = project.MediaSources!.ToDictionary(source => source.Id, StringComparer.Ordinal);
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        // Section 19: counted UTF-8 and little-endian binary64, not locale- or serializer-dependent JSON.
        void Id(string id)
        {
            var text = Encoding.UTF8.GetBytes(id);
            writer.Write(text.Length);
            writer.Write(text);
        }
        void Number(double value) => writer.Write(value == 0 ? 0d : value);

        Number(map.Duration);
        writer.Write(map.Clips.Count);
        for (var index = 0; index < map.Clips.Count; index++)
        {
            var span = map.Clips[index];
            var clip = timeline.Clips[index];
            var screen = sources[clip.SourceId].Sources.Screen;
            var audio = clip.Audio ?? project.Audio;
            Id(clip.SourceId);
            Id(clip.TakeId ?? string.Empty);
            // Project spans encode the overlap of a dissolve. A fade through a color has no audio effect.
            Number(span.ProjectStart);
            Number(span.ProjectEnd);
            writer.Write(audio.Muted);
            var tracks = screen.ExtensionData.TryGetValue("audioTracks", out var labels) && labels.ValueKind == JsonValueKind.Array
                ? Math.Max(1, labels.GetArrayLength()) : 1;
            writer.Write(tracks);
            foreach (var gain in StudioSound.TrackGains(screen, audio, tracks))
                Number(audio.Muted ? 0 : StudioSound.Volume(audio) * gain);

            writer.Write(span.TimeMap.Pieces.Count);
            foreach (var piece in span.TimeMap.Pieces)
            {
                Number(piece.Start);
                Number(piece.End);
                Number(piece.Rate);
                var audible = piece.Rate == 1 && !audio.Muted
                    ? Audible(piece.Start, piece.End, audio.Silences ?? []) : [];
                writer.Write(audible.Count);
                foreach (var part in audible)
                {
                    Number(part.Start);
                    Number(part.End);
                }
            }
        }

        var voices = (timeline.AudioClips ?? []).Where(clip => clip.ProjectStart < map.Duration).ToArray();
        writer.Write(voices.Length);
        foreach (var voice in voices)
        {
            Id(voice.SourceId);
            Number(voice.ProjectStart);
            Number(voice.SourceStart);
            Number(Math.Min(voice.SourceEnd, voice.SourceStart + (map.Duration - voice.ProjectStart)));
            writer.Write(voice.Muted);
            Number(voice.Muted ? 0 : voice.Volume);
        }
        return "mix1:" + Convert.ToHexStringLower(SHA256.HashData(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length))));
    }

    private static List<(double Start, double End)> Audible(double start, double end, StudioTimeRange[] silences)
    {
        var result = new List<(double, double)>();
        foreach (var silence in silences.OrderBy(range => range.Start))
        {
            if (silence.Start >= end) break;
            if (silence.Start > start) result.Add((start, silence.Start));
            start = Math.Max(start, silence.End);
        }
        if (start < end) result.Add((start, end));
        return result;
    }

    public static bool IsStale(StudioProject project) =>
        project.Timeline?.FinishedCaptions is { } track
        && (project.Timeline.Clips.Length == 0 || track.ReviewedMix != Fingerprint(project));

    public static bool WouldDrawStale(StudioProject project) =>
        project.Timeline?.FinishedCaptions is { Active: true, Overlay.Enabled: true } && IsStale(project);

    public static StudioProject OmitForMovie(StudioProject project) =>
        project.Timeline?.FinishedCaptions is { Active: true } track
            ? project with { Timeline = project.Timeline with { FinishedCaptions = track with { Overlay = track.Overlay with { Enabled = false } } } }
            : project;

    public static StudioProject Apply(StudioProject stagedTimeline, string? language, StudioCaptionCue[] cues, string reviewedMix)
    {
        ArgumentNullException.ThrowIfNull(stagedTimeline);
        ArgumentNullException.ThrowIfNull(cues);
        if (stagedTimeline.SchemaVersion < 2 || stagedTimeline.Timeline is not { Clips.Length: > 0 } timeline
            || stagedTimeline.MediaSources?.Any(source => source.Sources.Screen.External) != false
            || reviewedMix != Fingerprint(stagedTimeline))
            throw new StudioProjectInvalidException("The video or its audio changed. Review the finished video again.");

        var track = (timeline.FinishedCaptions ?? new StudioFinishedCaptions()) with
        {
            Active = true, Language = language, Cues = StudioCaptionQuality.InOrder(cues), ReviewedMix = reviewedMix,
        };
        var result = stagedTimeline with { SchemaVersion = 4, Timeline = timeline with { FinishedCaptions = track } };
        Validate(result);
        if (StudioCaptionResolver.Resolve(result).Length == 0)
            throw new StudioProjectInvalidException("There are no usable captions within the finished video.");
        return result;
    }
}
