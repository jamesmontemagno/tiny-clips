using System.Globalization;

namespace TinyClips.Cli;

/// <summary>Everything the CLI reads from the outside world, so tests can replace it.</summary>
internal sealed class CliEnvironment
{
    public Func<string, string?> GetVariable { get; init; } = Environment.GetEnvironmentVariable;
    public TextWriter Out { get; init; } = Console.Out;
    public TextWriter Error { get; init; } = Console.Error;
    public bool IsWindows { get; init; } = OperatingSystem.IsWindows();
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan PairTimeout { get; init; } = TimeSpan.FromSeconds(130);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(150);
    public TimeSpan MediaRequestTimeout { get; init; } = TimeSpan.FromHours(2);

    // A first clip edit can also copy the legacy project's external original, and an overlay
    // video can be up to 2 GB. So can the first highlight of a single recording.
    public static bool IsMediaCommand(string command) =>
        command is "studio.export" or "studio.export.audio" or "studio.export.frame" or "studio.project.saveCopy" or "editor.trim" or "studio.captions.generate"
            or "studio.timeline.import" or "studio.timeline.insert" or "studio.timeline.split" or "studio.timeline.trim"
            or "studio.timeline.audio" or "studio.plan.create" or "studio.plan.segment.import"
            or "studio.annotation.media.add" or "studio.highlight.set" or "studio.highlight.export";

    public TimeSpan RequestTimeoutFor(string command)
    {
        if (GetVariable("TINYCLIPS_REQUEST_TIMEOUT_SECONDS") is { Length: > 0 } value)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                || !double.IsFinite(seconds)
                || (seconds != 0 && (seconds < 0.001 || seconds > 4_294_967)))
            {
                throw new AutomationException("invalid_config",
                    "TINYCLIPS_REQUEST_TIMEOUT_SECONDS must be 0 (unlimited) or a number between 0.001 and 4294967 seconds.");
            }

            return seconds == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(seconds);
        }

        return IsMediaCommand(command) ? MediaRequestTimeout : RequestTimeout;
    }

    public string Home =>
        GetVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public IReadOnlyList<string> EndpointCandidates()
    {
        if (GetVariable("TINYCLIPS_AUTOMATION_ENDPOINT") is { Length: > 0 } custom) return [custom];
        if (IsWindows) return [$@"\\.\pipe\TinyClips.Automation.{GetVariable("USERNAME") ?? Environment.UserName}"];
        return
        [
            Path.Combine(Home, "Library", "Application Support", "TinyClips", "automation.sock"),
            Path.Combine(Home, "Library", "Containers", "com.refractored.tinyclips", "Data", "tinyclips-automation.sock"),
        ];
    }

    public string ConfigPath()
    {
        if (GetVariable("TINYCLIPS_AGENT_CONFIG") is { Length: > 0 } custom) return custom;
        if (IsWindows)
        {
            var appData = GetVariable("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "TinyClips", "agent.json");
        }
        var configHome = GetVariable("XDG_CONFIG_HOME") ?? Path.Combine(Home, ".config");
        return Path.Combine(configHome, "tinyclips", "agent.json");
    }
}
