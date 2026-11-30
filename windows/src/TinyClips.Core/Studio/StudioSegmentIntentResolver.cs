using TinyClips.Core.Capture;

namespace TinyClips.Core.Studio;

/// <summary>A segment of a plan that is to be recorded, and where it stands among the plan's segments.</summary>
public sealed record StudioSegmentRecordingRequest(StudioPlanSegment Segment, int Number, int Count)
{
    /// <summary>What the setup panel and the recording indicator show, such as "Segment 2 of 5 — Demo".</summary>
    public string Cue
    {
        get
        {
            var title = string.IsNullOrWhiteSpace(Segment.Title) ? "Untitled segment" : Segment.Title.Trim();
            return $"Segment {Number} of {Count} — {title}";
        }
    }

    /// <summary>The script the teleprompter shows instead of the saved transcript, or null.</summary>
    public string? Script => string.IsNullOrWhiteSpace(Segment.Script) ? null : Segment.Script;
}

public enum StudioHintMatchKind
{
    Unspecified,
    Matched,
    None,
    Ambiguous,
}

/// <summary>What a name hint matched: the index of the one candidate, or how many there were.</summary>
public readonly record struct StudioHintMatch(StudioHintMatchKind Kind, int Index, int Count)
{
    public static StudioHintMatch Unspecified { get; } = new(StudioHintMatchKind.Unspecified, -1, 0);
}

/// <summary>A connected display, by every name it can be called, in the order the app lists displays.</summary>
public sealed record StudioDisplayCandidate(IReadOnlyList<string> Names, int Width, int Height);

/// <summary>A window that can be recorded.</summary>
public sealed record StudioWindowCandidate(string Title, string AppName);

/// <summary>A microphone or camera. An empty ID is the system default, which no hint names.</summary>
public sealed record StudioDeviceCandidate(string Id, string Name);

/// <summary>What can be recorded and with what, right now, for a segment.</summary>
public sealed record StudioSegmentEnvironment(
    IReadOnlyList<StudioDisplayCandidate> Displays,
    IReadOnlyList<StudioWindowCandidate> Windows,
    IReadOnlyList<StudioDeviceCandidate> Microphones,
    IReadOnlyList<StudioDeviceCandidate> Cameras);

/// <summary>
/// A segment's capture and recording intent matched to this computer. A target that is not set
/// leaves the choice to the user; one that was asked for and cannot be matched to exactly one
/// display or window is said in <see cref="Notices"/>, and the user is asked to choose.
/// </summary>
public sealed record StudioSegmentResolution
{
    public StudioCaptureMode Mode { get; init; }

    /// <summary>The display to record, or the one a region is on.</summary>
    public int? DisplayIndex { get; init; }

    public int? WindowIndex { get; init; }

    /// <summary>The region in pixels of the display at <see cref="DisplayIndex"/>, from its top left.</summary>
    public PixelRect? Region { get; init; }

    /// <summary>True when the intent named a target that is not here: the user chooses, not the app.</summary>
    public bool TargetUnavailable { get; init; }

    public bool? RecordMicrophone { get; init; }
    public bool? RecordSystemAudio { get; init; }
    public bool? WebcamEnabled { get; init; }

    /// <summary>The matched microphone, or null to keep the saved one.</summary>
    public string? MicrophoneDeviceId { get; init; }

    /// <summary>The matched camera, or null to keep the saved one.</summary>
    public string? WebcamDeviceId { get; init; }

    /// <summary>Sentences for the user: what the segment asks for that is not here.</summary>
    public IReadOnlyList<string> Notices { get; init; } = [];

    /// <summary>The display or window the segment named that is not here, said before the user picks one.</summary>
    public string? TargetNotice { get; init; }

    /// <summary>The microphone or camera the segment named that is not here, said where devices are chosen.</summary>
    public IReadOnlyList<string> DeviceNotices { get; init; } = [];

    /// <summary>Whether the target is known without asking.</summary>
    public bool IsTargetResolved => Mode switch
    {
        StudioCaptureMode.Screen => DisplayIndex is not null,
        StudioCaptureMode.Window => WindowIndex is not null,
        StudioCaptureMode.Region => DisplayIndex is not null && Region is not null,
        _ => false,
    };
}

/// <summary>
/// Matches the intent of a segment (studio-project-format.md section 17) to the displays, windows
/// and devices there are: names case-insensitively and exactly first, then by a unique substring;
/// a display by its zero-based index when its name does not match one. Never substitutes.
/// </summary>
public static class StudioSegmentIntentResolver
{
    public static StudioSegmentResolution Resolve(StudioPlanSegment segment, StudioSegmentEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentNullException.ThrowIfNull(environment);

        var notices = new List<string>();
        var resolution = ResolveCapture(segment.Capture, environment, notices);
        var targetNotice = notices.Count > 0 ? notices[0] : null;

        if (segment.Recording is { } recording)
        {
            resolution = resolution with
            {
                RecordMicrophone = recording.Microphone,
                RecordSystemAudio = recording.SystemAudio,
                WebcamEnabled = recording.Camera,
                MicrophoneDeviceId = MatchDevice(recording.MicrophoneDevice, environment.Microphones, "microphone", notices),
                WebcamDeviceId = MatchDevice(recording.CameraDevice, environment.Cameras, "camera", notices),
            };
        }

        return resolution with
        {
            Notices = notices,
            TargetNotice = targetNotice,
            DeviceNotices = notices.Skip(targetNotice is null ? 0 : 1).ToArray(),
        };
    }

    /// <summary>
    /// The one candidate a hint names: exactly (ignoring case) by any of its names, or when there
    /// is none, by the one whose name contains the hint. More than one exact match is ambiguous.
    /// </summary>
    public static StudioHintMatch MatchHint<T>(string? hint, IReadOnlyList<T> candidates, Func<T, IEnumerable<string>> names)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(names);
        if (string.IsNullOrWhiteSpace(hint))
        {
            return StudioHintMatch.Unspecified;
        }

        var wanted = hint.Trim();
        var exact = Matching(candidates, names, name => string.Equals(name.Trim(), wanted, StringComparison.OrdinalIgnoreCase));
        if (exact.Count > 0)
        {
            return Single(exact);
        }

        return Single(Matching(candidates, names, name => name.Contains(wanted, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// A normalized region in the pixels of a display, rounded and kept on it. Null when what is
    /// left of it has no width or height.
    /// </summary>
    public static PixelRect? ToPixels(StudioPlanRegion region, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (width <= 0 || height <= 0 || !region.IsValid)
        {
            return null;
        }

        var x = Math.Clamp((int)Math.Round(region.X * width), 0, width - 1);
        var y = Math.Clamp((int)Math.Round(region.Y * height), 0, height - 1);
        var right = Math.Clamp((int)Math.Round((region.X + region.Width) * width), 0, width);
        var bottom = Math.Clamp((int)Math.Round((region.Y + region.Height) * height), 0, height);
        return right > x && bottom > y ? new PixelRect(x, y, right - x, bottom - y) : null;
    }

    private static StudioSegmentResolution ResolveCapture(
        StudioPlanCapture? capture,
        StudioSegmentEnvironment environment,
        List<string> notices)
    {
        var mode = capture?.Mode ?? StudioCaptureMode.Ask;
        switch (mode)
        {
            case StudioCaptureMode.Screen:
            {
                var display = ResolveDisplay(capture!.Display, environment.Displays, "Choose a display.", notices);
                return new StudioSegmentResolution
                {
                    Mode = mode,
                    DisplayIndex = display,
                    TargetUnavailable = display is null && notices.Count > 0,
                };
            }

            case StudioCaptureMode.Window:
            {
                var window = ResolveWindow(capture!.Window, environment.Windows, notices);
                return new StudioSegmentResolution
                {
                    Mode = mode,
                    WindowIndex = window,
                    TargetUnavailable = window is null && notices.Count > 0,
                };
            }

            case StudioCaptureMode.Region:
            {
                var display = ResolveDisplay(capture!.Display, environment.Displays, "Choose the display to record the region on.", notices);
                PixelRect? region = null;
                if (display is { } index && capture.Region is { } normalized)
                {
                    var chosen = environment.Displays[index];
                    region = ToPixels(normalized, chosen.Width, chosen.Height);
                }

                return new StudioSegmentResolution
                {
                    Mode = mode,
                    DisplayIndex = display,
                    Region = region,
                    TargetUnavailable = display is null && notices.Count > 0,
                };
            }

            // A display, window or region the plan names is ignored: the camera is the only source.
            case StudioCaptureMode.Camera:
                return new StudioSegmentResolution { Mode = StudioCaptureMode.Camera };

            default:
                return new StudioSegmentResolution { Mode = StudioCaptureMode.Ask };
        }
    }

    private static int? ResolveDisplay(
        StudioPlanDisplay? display,
        IReadOnlyList<StudioDisplayCandidate> displays,
        string ask,
        List<string> notices)
    {
        var name = display?.Name;
        var index = display?.Index;
        if (string.IsNullOrWhiteSpace(name) && index is null)
        {
            // Nothing was named: with one display there is nothing to choose.
            return displays.Count == 1 ? 0 : null;
        }

        var match = MatchHint(name, displays, candidate => candidate.Names);
        if (match.Kind == StudioHintMatchKind.Matched)
        {
            return match.Index;
        }

        if (index is { } wanted && wanted >= 0 && wanted < displays.Count)
        {
            return wanted;
        }

        var missing = match.Kind switch
        {
            StudioHintMatchKind.Ambiguous => $"{match.Count} displays match “{name!.Trim()}”.",
            StudioHintMatchKind.None => $"The display “{name!.Trim()}” isn't connected.",
            _ => $"Display {index!.Value + 1} isn't connected.",
        };
        notices.Add($"{missing} {ask}");
        return null;
    }

    private static int? ResolveWindow(
        StudioPlanWindow? window,
        IReadOnlyList<StudioWindowCandidate> windows,
        List<string> notices)
    {
        var appName = window?.AppName?.Trim();
        var title = window?.TitleContains?.Trim();
        if (string.IsNullOrEmpty(appName) && string.IsNullOrEmpty(title))
        {
            return null;
        }

        IReadOnlyList<int> candidates = Enumerable.Range(0, windows.Count).ToArray();
        if (!string.IsNullOrEmpty(appName))
        {
            var exact = candidates
                .Where(i => string.Equals(windows[i].AppName.Trim(), appName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            candidates = exact.Length > 0
                ? exact
                : candidates.Where(i => windows[i].AppName.Contains(appName, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        if (!string.IsNullOrEmpty(title))
        {
            candidates = candidates.Where(i => windows[i].Title.Contains(title, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        var described = DescribeWindow(appName, title);
        notices.Add(candidates.Count == 0
            ? $"No open window matches {described}. Choose a window."
            : $"{candidates.Count} windows match {described}. Choose a window.");
        return null;
    }

    private static string DescribeWindow(string? appName, string? title) =>
        (string.IsNullOrEmpty(appName), string.IsNullOrEmpty(title)) switch
        {
            (false, false) => $"“{appName}” with “{title}” in its title",
            (false, true) => $"“{appName}”",
            _ => $"“{title}” in its title",
        };

    private static string? MatchDevice(
        string? hint,
        IReadOnlyList<StudioDeviceCandidate> devices,
        string kind,
        List<string> notices)
    {
        var named = devices.Where(device => !string.IsNullOrEmpty(device.Id)).ToArray();
        var match = MatchHint(hint, named, device => [device.Name]);
        switch (match.Kind)
        {
            case StudioHintMatchKind.Matched:
                return named[match.Index].Id;
            case StudioHintMatchKind.None:
                notices.Add($"No {kind} matches “{hint!.Trim()}”. Choose one before recording.");
                return null;
            case StudioHintMatchKind.Ambiguous:
                notices.Add($"{match.Count} {kind}s match “{hint!.Trim()}”. Choose one before recording.");
                return null;
            default:
                return null;
        }
    }

    private static List<int> Matching<T>(IReadOnlyList<T> candidates, Func<T, IEnumerable<string>> names, Func<string, bool> matches)
    {
        var found = new List<int>();
        for (var i = 0; i < candidates.Count; i++)
        {
            if (names(candidates[i]).Any(name => !string.IsNullOrWhiteSpace(name) && matches(name)))
            {
                found.Add(i);
            }
        }

        return found;
    }

    private static StudioHintMatch Single(List<int> found) => found.Count switch
    {
        0 => new StudioHintMatch(StudioHintMatchKind.None, -1, 0),
        1 => new StudioHintMatch(StudioHintMatchKind.Matched, found[0], 1),
        _ => new StudioHintMatch(StudioHintMatchKind.Ambiguous, -1, found.Count),
    };
}
