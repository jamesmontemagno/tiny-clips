using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Automation;

/// <summary>Parameter rules and the result of <c>studio.export.audio</c>.</summary>
public static class AutomationStudioAudioExport
{
    public const string InvalidOutputMessage =
        "outputPath must be a new .m4a, .mp3 or .wav file directly inside the configured video folder.";

    public const string ExistsMessage = "The export destination already exists; choose a new filename.";

    /// <summary>
    /// Returns the full destination path and the format its extension names: a new .m4a, .mp3 or
    /// .wav file directly inside <paramref name="videoFolder"/>.
    /// </summary>
    /// <exception cref="AutomationException"><c>invalid_params</c> for any other path, or one that exists.</exception>
    public static (string Path, StudioAudioExportFormat Format) Destination(string? outputPath, string videoFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoFolder);
        if (string.IsNullOrWhiteSpace(outputPath) || !Path.IsPathFullyQualified(outputPath)
            || outputPath.StartsWith(@"\\?\", StringComparison.Ordinal) || outputPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw Invalid();
        }

        string full;
        try
        {
            full = Path.GetFullPath(outputPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw Invalid();
        }

        var directory = Path.GetDirectoryName(full);
        if (!StudioAudioExportPresets.TryGetFormat(full, out var format)
            || Path.GetFileNameWithoutExtension(full).Length == 0
            || directory is null
            || !string.Equals(directory, Path.TrimEndingDirectorySeparator(Path.GetFullPath(videoFolder)), StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid();
        }

        if (File.Exists(full) || Directory.Exists(full))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, ExistsMessage);
        }

        return (full, format);
    }

    /// <summary>The <c>quality</c> parameter, or <paramref name="remembered"/> when it is omitted or null.</summary>
    /// <exception cref="AutomationException"><c>invalid_params</c> for anything but a known preset id.</exception>
    public static StudioExportQuality Quality(JsonObject parameters, StudioExportQuality remembered)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (parameters["quality"] is not { } value)
        {
            return remembered;
        }

        if (value.GetValueKind() != JsonValueKind.String
            || !StudioExportPresets.TryParseQuality(value.GetValue<string>(), out var quality))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams,
                $"quality must be one of: {string.Join(", ", StudioExportPresets.QualityIds)}.");
        }

        return quality;
    }

    /// <summary>
    /// Throws <c>invalid_params</c> when the project has nothing recorded yet or no sound, or when
    /// it is too long for a WAV file.
    /// </summary>
    public static void RequireExportable(StudioProject project, StudioAudioExportFormat format)
    {
        try
        {
            StudioAudioExporter.RequireExportable(project, format);
        }
        catch (StudioProjectInvalidException ex)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
        }
    }

    public static JsonObject Result(string projectId, StudioAudioExportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new JsonObject
        {
            ["projectId"] = projectId,
            ["path"] = result.Path,
            ["format"] = StudioAudioExportPresets.Id(result.Format),
            ["quality"] = result.Quality is { } quality ? StudioExportPresets.Id(quality) : null,
            ["bitrate"] = result.Bitrate,
            ["durationSeconds"] = result.DurationSeconds,
            ["sampleRate"] = result.SampleRate,
            ["channels"] = result.Channels,
        };
    }

    private static AutomationException Invalid() => new(AutomationErrorCodes.InvalidParams, InvalidOutputMessage);
}
