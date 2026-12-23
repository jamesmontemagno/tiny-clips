using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Capture;

public sealed record VideoRecordingOptions
{
    public static VideoRecordingOptions Default { get; } = new();

    public bool RecordForStudio { get; init; }

    public bool RecordStudioShortcuts { get; init; }

    public Action? ReportShortcutCaptureUnavailable { get; init; }

    /// <summary>Fail a planned take if any enabled capture device cannot start.</summary>
    public bool RequireRequestedDevices { get; init; }

    /// <summary>Recording-local device choices; null uses the saved preference.</summary>
    public bool? RecordMicrophone { get; init; }

    public bool? WebcamEnabled { get; init; }

    public bool? RecordSystemAudio { get; init; }

    /// <summary>Recording-local microphone; null uses the saved one, empty the system default.</summary>
    public string? MicrophoneDeviceId { get; init; }

    /// <summary>Recording-local camera; null uses the saved one, empty the system default.</summary>
    public string? WebcamDeviceId { get; init; }

    /// <summary>
    /// What the teleprompter shows during this recording instead of the saved transcript, such as a
    /// Studio segment's script. Null shows the saved one. The recorder does not use it.
    /// </summary>
    public string? TeleprompterScript { get; init; }

    /// <summary>Revalidates consent for agent-initiated capture at device-start boundaries.</summary>
    public Action<VideoRecordingOptions>? ValidateDeviceAccess { get; init; }

    public string? AppVersion { get; init; }

    /// <summary>
    /// The style a Studio project created from this recording starts with, all eight sections of it;
    /// null uses the built-in look.
    /// </summary>
    public StudioStyle? Style { get; init; }

    public VideoRecordingOptions ResolveDevices(ICaptureSettings settings) => this with
    {
        RecordMicrophone = RecordMicrophone ?? settings.RecordMicrophone,
        WebcamEnabled = WebcamEnabled ?? settings.WebcamEnabled,
        RecordSystemAudio = RecordSystemAudio ?? settings.RecordAudio,
        MicrophoneDeviceId = MicrophoneDeviceId ?? settings.SelectedMicrophoneId,
        WebcamDeviceId = WebcamDeviceId ?? settings.SelectedWebcamId,
    };

    public bool MatchesCaptureOptions(VideoRecordingOptions other) =>
        RecordForStudio == other.RecordForStudio &&
        RecordStudioShortcuts == other.RecordStudioShortcuts &&
        RequireRequestedDevices == other.RequireRequestedDevices &&
        RecordMicrophone == other.RecordMicrophone &&
        WebcamEnabled == other.WebcamEnabled &&
        RecordSystemAudio == other.RecordSystemAudio &&
        string.Equals(MicrophoneDeviceId, other.MicrophoneDeviceId, StringComparison.Ordinal) &&
        string.Equals(WebcamDeviceId, other.WebcamDeviceId, StringComparison.Ordinal) &&
        (ValidateDeviceAccess is null) == (other.ValidateDeviceAccess is null);
}
