using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TinyClips.Core.Automation;

/// <summary>Parameter rules and the result of <c>studio.export.frame</c>.</summary>
public static class AutomationStudioFrameExport
{
    public const string InvalidOutputMessage = "outputPath must be a PNG directly inside the configured video folder.";

    /// <summary>The full path of a new .png file directly inside <paramref name="videoFolder"/>.</summary>
    /// <exception cref="AutomationException"><c>invalid_params</c> for any other path, or one that exists.</exception>
    public static string Destination(string? outputPath, string videoFolder) =>
        Destination(outputPath, videoFolder, [".png"], InvalidOutputMessage);

    /// <summary>The full path of a new file with one of <paramref name="extensions"/> directly inside <paramref name="videoFolder"/>.</summary>
    internal static string Destination(string? outputPath, string videoFolder, string[] extensions, string invalidMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoFolder);
        if (string.IsNullOrWhiteSpace(outputPath) || !Path.IsPathFullyQualified(outputPath)
            || outputPath.StartsWith(@"\\?\", StringComparison.Ordinal) || outputPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw Invalid(invalidMessage);
        }

        string full;
        try
        {
            full = Path.GetFullPath(outputPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw Invalid(invalidMessage);
        }

        if (!extensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase)
            || Path.GetFileNameWithoutExtension(full).Length == 0
            || !string.Equals(Path.GetDirectoryName(full), Path.TrimEndingDirectorySeparator(Path.GetFullPath(videoFolder)),
                StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid(invalidMessage);
        }

        if (File.Exists(full) || Directory.Exists(full))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, AutomationStudioAudioExport.ExistsMessage);
        }

        return full;
    }

    /// <summary>The required <c>time</c>: seconds into the finished video, from 0 up to <paramref name="duration"/>.</summary>
    /// <exception cref="AutomationException"><c>invalid_params</c> when it is missing, not a number, or outside the video.</exception>
    public static double Time(JsonObject parameters, double duration)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        // Deserialize reads any JSON number, also one an in-process caller built from an int.
        var time = parameters["time"] is JsonValue value && value.GetValueKind() == JsonValueKind.Number
            ? value.Deserialize<double>()
            : double.NaN;
        if (!double.IsFinite(time) || time < 0 || time > duration)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams,
                $"time must be from 0 up to the video's length ({duration.ToString("0.###", CultureInfo.InvariantCulture)} s).");
        }

        return time;
    }

    public static JsonObject Result(string projectId, string path, double time, int width, int height) => new()
    {
        ["projectId"] = projectId,
        ["path"] = path,
        ["time"] = time,
        ["width"] = width,
        ["height"] = height,
    };

    private static AutomationException Invalid(string message) => new(AutomationErrorCodes.InvalidParams, message);
}
