using System.Globalization;

namespace TinyClips.Core.Studio;

/// <summary>The file an audio-only export writes. Its extension chooses it.</summary>
public enum StudioAudioExportFormat
{
    M4a,
    Mp3,
    Wav,
}

/// <summary>One bitrate the Export audio popup offers for a lossy format.</summary>
public sealed record StudioAudioExportQualityOption(StudioExportQuality Quality, string Id, string Label, int Bitrate, long EstimatedBytes)
{
    /// <summary>For example <c>160 kbps</c>.</summary>
    public string BitrateText => StudioAudioExportPresets.BitrateText(Bitrate);
}

/// <summary>
/// The formats and bitrates of an audio-only export: 48 kHz stereo AAC in M4A, MP3, or 16-bit
/// PCM in WAV. The quality presets are the video export's, so the choice reads the same in both.
/// </summary>
public static class StudioAudioExportPresets
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BitsPerSample = 16;
    public const int BlockAlign = Channels * BitsPerSample / 8;
    public const int WavHeaderBytes = 44;

    /// <summary>
    /// The most sound a WAV file holds: its RIFF size is 32 bits and counts the 36 bytes of the
    /// header after it, about 6 hours 12 minutes at 48 kHz stereo.
    /// </summary>
    public const long MaxWavDataBytes = (uint.MaxValue - 36L) / BlockAlign * BlockAlign;

    public const string NoSoundMessage = "This project has no sound to export. Unmute a clip or add narration first.";

    public const string WavTooLongMessage = "This project is too long for a WAV file, which holds at most 4 GB. Choose M4A or MP3.";

    public static IReadOnlyList<StudioAudioExportFormat> Formats { get; } =
        [StudioAudioExportFormat.M4a, StudioAudioExportFormat.Mp3, StudioAudioExportFormat.Wav];

    public static IReadOnlyList<string> FormatIds { get; } = [.. Formats.Select(Id)];

    private static readonly StudioExportQuality[] Qualities =
        [StudioExportQuality.Best, StudioExportQuality.High, StudioExportQuality.Standard, StudioExportQuality.Small];

    public static string Id(StudioAudioExportFormat format) => format switch
    {
        StudioAudioExportFormat.M4a => "m4a",
        StudioAudioExportFormat.Mp3 => "mp3",
        StudioAudioExportFormat.Wav => "wav",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    public static string Label(StudioAudioExportFormat format) => format switch
    {
        StudioAudioExportFormat.M4a => "M4A",
        StudioAudioExportFormat.Mp3 => "MP3",
        StudioAudioExportFormat.Wav => "WAV",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    public static string Extension(StudioAudioExportFormat format) => "." + Id(format);

    /// <summary>What a save dialog calls the file type.</summary>
    public static string FileTypeLabel(StudioAudioExportFormat format) => Label(format) + " audio";

    /// <summary>One line on what the format is good for.</summary>
    public static string Description(StudioAudioExportFormat format) => format switch
    {
        StudioAudioExportFormat.M4a => "Small and plays everywhere",
        StudioAudioExportFormat.Mp3 => "Works with almost any player",
        StudioAudioExportFormat.Wav => "Lossless, for editing; large",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    public static bool TryParseFormat(string? id, out StudioAudioExportFormat format)
    {
        foreach (var candidate in Formats)
        {
            if (string.Equals(id, Id(candidate), StringComparison.OrdinalIgnoreCase))
            {
                format = candidate;
                return true;
            }
        }

        format = StudioAudioExportFormat.M4a;
        return false;
    }

    /// <summary>The format a path's extension names: <c>.m4a</c>, <c>.mp3</c> or <c>.wav</c>, in any case.</summary>
    public static bool TryGetFormat(string? path, out StudioAudioExportFormat format)
    {
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
        {
            format = StudioAudioExportFormat.M4a;
            return false;
        }

        return TryParseFormat(extension[1..], out format);
    }

    /// <summary>Bits per second of the encoded sound; null for WAV, which is not encoded.</summary>
    public static int? Bitrate(StudioAudioExportFormat format, StudioExportQuality quality) => format switch
    {
        StudioAudioExportFormat.M4a => quality switch
        {
            StudioExportQuality.Small => 96_000,
            StudioExportQuality.Standard => 128_000,
            StudioExportQuality.High => 160_000,
            StudioExportQuality.Best => 192_000,
            _ => throw new ArgumentOutOfRangeException(nameof(quality), quality, null),
        },
        StudioAudioExportFormat.Mp3 => quality switch
        {
            StudioExportQuality.Small => 128_000,
            StudioExportQuality.Standard => 192_000,
            StudioExportQuality.High => 256_000,
            StudioExportQuality.Best => 320_000,
            _ => throw new ArgumentOutOfRangeException(nameof(quality), quality, null),
        },
        StudioAudioExportFormat.Wav => null,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    /// <summary>For example <c>160 kbps</c>.</summary>
    public static string BitrateText(int bitrate) =>
        string.Create(CultureInfo.InvariantCulture, $"{bitrate / 1000} kbps");

    /// <summary>The bytes of a WAV file with this many 48 kHz stereo samples, its header included.</summary>
    public static long WavBytes(long samples) => (Math.Max(0, samples) * BlockAlign) + WavHeaderBytes;

    /// <summary>Whether this many samples fit in one WAV file.</summary>
    public static bool WavFits(long samples) => Math.Max(0, samples) * BlockAlign <= MaxWavDataBytes;

    /// <summary>
    /// About how large the file comes to: the bitrate over the length for M4A and MP3, and the
    /// exact PCM size for WAV.
    /// </summary>
    public static long EstimateBytes(StudioAudioExportFormat format, StudioExportQuality quality, double durationSeconds)
    {
        var seconds = double.IsFinite(durationSeconds) ? Math.Max(0, durationSeconds) : 0;
        return Bitrate(format, quality) is { } bitrate
            ? (long)(bitrate * seconds / 8)
            : WavBytes((long)Math.Round(seconds * SampleRate, MidpointRounding.AwayFromZero));
    }

    /// <summary>What the quality list offers for a format: nothing for WAV.</summary>
    public static IReadOnlyList<StudioAudioExportQualityOption> GetQualityOptions(StudioAudioExportFormat format, double durationSeconds)
    {
        if (format == StudioAudioExportFormat.Wav)
        {
            return [];
        }

        return [.. Qualities.Select(quality => new StudioAudioExportQualityOption(
            quality,
            StudioExportPresets.Id(quality),
            StudioExportPresets.Label(quality),
            Bitrate(format, quality)!.Value,
            EstimateBytes(format, quality, durationSeconds)))];
    }

    /// <summary>
    /// Whether anything in the project can be heard: a clip or recording that is not muted, or
    /// narration that is not muted. It does not open the files, so a recording that has no sound
    /// track is found out only by the export.
    /// </summary>
    public static bool HasSound(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.SchemaVersion < 2)
        {
            return !project.Audio.Muted;
        }

        return project.Timeline is { } timeline
            && (timeline.Clips.Any(clip => !(clip.Audio ?? project.Audio).Muted)
                || (timeline.AudioClips ?? []).Any(clip => !clip.Muted));
    }

    /// <summary>What the Export audio popup offers for a project, starting from the saved choice.</summary>
    public static StudioAudioExportOptionsModel CreateOptions(StudioProject project, StudioAudioExportFormat format, StudioExportQuality quality)
    {
        ArgumentNullException.ThrowIfNull(project);
        return new StudioAudioExportOptionsModel(StudioTimelineProjection.Duration(project), format, quality);
    }
}

/// <summary>What the Export audio popup shows and holds while it is open, without the controls that show it.</summary>
public sealed class StudioAudioExportOptionsModel
{
    public StudioAudioExportOptionsModel(double durationSeconds, StudioAudioExportFormat format, StudioExportQuality quality)
    {
        DurationSeconds = double.IsFinite(durationSeconds) ? Math.Max(0, durationSeconds) : 0;
        Format = format;
        Quality = quality;
    }

    public double DurationSeconds { get; }

    public StudioAudioExportFormat Format { get; set; }

    /// <summary>The bitrate preset. WAV keeps it for the next lossy export without using it.</summary>
    public StudioExportQuality Quality { get; set; }

    public bool HasQuality => Format != StudioAudioExportFormat.Wav;

    public IReadOnlyList<StudioAudioExportQualityOption> Qualities =>
        StudioAudioExportPresets.GetQualityOptions(Format, DurationSeconds);

    public string DescriptionText => StudioAudioExportPresets.Description(Format);

    public long EstimatedBytes => StudioAudioExportPresets.EstimateBytes(Format, Quality, DurationSeconds);

    public string EstimateText => StudioExportPresets.GetEstimateText(EstimatedBytes);

    /// <summary>For example <c>Lossless · about 52 MB</c>.</summary>
    public string LosslessText
    {
        get
        {
            var estimate = EstimateText;
            return "Lossless · " + char.ToLowerInvariant(estimate[0]) + estimate[1..];
        }
    }

    /// <summary>False when the sound is too long for the chosen format: only WAV has a limit.</summary>
    public bool Fits => Format != StudioAudioExportFormat.Wav
        || StudioAudioExportPresets.WavFits((long)Math.Round(DurationSeconds * StudioAudioExportPresets.SampleRate, MidpointRounding.AwayFromZero));
}
