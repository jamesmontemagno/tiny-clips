using System.Text.Json.Nodes;
using TinyClips.Core.Capture;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Automation;

public static class AutomationRecordingOptions
{
    /// <param name="segment">A plan segment's recording intent, which supplies the defaults the parameters leave out.</param>
    public static VideoRecordingOptions Resolve(
        JsonObject parameters,
        ICaptureSettings settings,
        bool hasMicrophoneAccess,
        bool hasCameraAccess,
        StudioPlanRecording? segment = null)
    {
        var options = new VideoRecordingOptions
        {
            RecordMicrophone = OptionalBoolean(parameters, "microphone") ?? segment?.Microphone ?? settings.RecordMicrophone,
            WebcamEnabled = OptionalBoolean(parameters, "camera") ?? segment?.Camera ?? settings.WebcamEnabled,
        };
        EnsureAuthorized(options, settings, hasMicrophoneAccess, hasCameraAccess);
        return options;
    }

    public static void EnsureAuthorized(
        VideoRecordingOptions options,
        ICaptureSettings settings,
        bool hasMicrophoneAccess,
        bool hasCameraAccess)
    {
        if (options.RecordMicrophone == true && (!settings.RecordMicrophone || !hasMicrophoneAccess))
        {
            throw new AutomationException(AutomationErrorCodes.PermissionRequired,
                "The user must enable microphone recording in Tiny Clips and grant microphone access in Windows Settings before an agent can use it.");
        }

        if (options.WebcamEnabled == true && (!settings.WebcamEnabled || !hasCameraAccess))
        {
            throw new AutomationException(AutomationErrorCodes.PermissionRequired,
                "The user must enable the camera in Tiny Clips and grant camera access in Windows Settings before an agent can use it.");
        }
    }

    private static bool? OptionalBoolean(JsonObject parameters, string name)
    {
        if (parameters[name] is null)
        {
            return null;
        }

        if (parameters[name] is JsonValue value && value.TryGetValue<bool>(out var enabled))
        {
            return enabled;
        }

        throw new AutomationException(AutomationErrorCodes.InvalidParams, $"{name} must be true or false.");
    }
}
