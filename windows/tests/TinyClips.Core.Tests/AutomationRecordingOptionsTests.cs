using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.Core.Tests;

public sealed class AutomationRecordingOptionsTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OmissionUsesSavedDevicesWithoutWritingPreferences(bool microphone, bool camera)
    {
        var (settings, store) = Create(microphone, camera);
        var writes = store.Writes;

        var options = AutomationRecordingOptions.Resolve(new JsonObject(), settings, true, true);

        Assert.Equal(microphone, options.RecordMicrophone);
        Assert.Equal(camera, options.WebcamEnabled);
        Assert.Equal(writes, store.Writes);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OffDoesNotNeedDevicePermissionOrChangePreferences(bool savedMicrophone, bool savedCamera)
    {
        var (settings, store) = Create(savedMicrophone, savedCamera);
        var writes = store.Writes;

        var options = AutomationRecordingOptions.Resolve(
            JsonNode.Parse("""{"microphone":false,"camera":false}""")!.AsObject(), settings, false, false);

        Assert.False(options.RecordMicrophone);
        Assert.False(options.WebcamEnabled);
        Assert.Equal(savedMicrophone, settings.RecordMicrophone);
        Assert.Equal(savedCamera, settings.WebcamEnabled);
        Assert.Equal(writes, store.Writes);
        var next = AutomationRecordingOptions.Resolve(new JsonObject(), settings, true, true);
        Assert.Equal(savedMicrophone, next.RecordMicrophone);
        Assert.Equal(savedCamera, next.WebcamEnabled);
    }

    [Theory]
    [InlineData("microphone")]
    [InlineData("camera")]
    public void OnNeedsBothUserOptInAndOsPermission(string device)
    {
        foreach (var optedIn in new[] { false, true })
        foreach (var allowed in new[] { false, true })
        {
            var (settings, store) = Create(device == "microphone" && optedIn, device == "camera" && optedIn);
            var parameters = new JsonObject { [device] = true };
            var writes = store.Writes;
            if (optedIn && allowed)
            {
                var options = AutomationRecordingOptions.Resolve(parameters, settings, allowed, allowed);
                Assert.True(device == "microphone" ? options.RecordMicrophone : options.WebcamEnabled);
            }
            else
            {
                var error = Assert.Throws<AutomationException>(() =>
                    AutomationRecordingOptions.Resolve(parameters, settings, allowed, allowed));
                Assert.Equal(AutomationErrorCodes.PermissionRequired, error.Code);
            }
            Assert.Equal(writes, store.Writes);
        }
    }

    [Theory]
    [InlineData("microphone")]
    [InlineData("camera")]
    public void OmissionDoesNotBypassOsPermission(string device)
    {
        var (settings, _) = Create(device == "microphone", device == "camera");
        var error = Assert.Throws<AutomationException>(() =>
            AutomationRecordingOptions.Resolve(new JsonObject(), settings, false, false));
        Assert.Equal(AutomationErrorCodes.PermissionRequired, error.Code);
    }

    [Theory]
    [InlineData("""{"microphone":false}""", false, true)]
    [InlineData("""{"camera":false}""", true, false)]
    public void OneOverridePreservesTheOtherDevice(string json, bool microphone, bool camera)
    {
        var (settings, _) = Create(true, true);
        var options = AutomationRecordingOptions.Resolve(JsonNode.Parse(json)!.AsObject(), settings, true, true);
        Assert.Equal(microphone, options.RecordMicrophone);
        Assert.Equal(camera, options.WebcamEnabled);
    }

    [Theory]
    [InlineData("""{"microphone":"false"}""")]
    [InlineData("""{"camera":1}""")]
    public void MalformedChoicesAreNotSilentlyEnabled(string json)
    {
        var (settings, _) = Create(true, true);
        var error = Assert.Throws<AutomationException>(() =>
            AutomationRecordingOptions.Resolve(JsonNode.Parse(json)!.AsObject(), settings, true, true));
        Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PermissionOrOptInRevocationIsRecheckedBeforeStartAndRestart(bool revokeOsPermission)
    {
        var (settings, _) = Create(true, true);
        var options = AutomationRecordingOptions.Resolve(new JsonObject(), settings, true, true);
        if (!revokeOsPermission)
        {
            settings.RecordMicrophone = false;
        }

        var error = Assert.Throws<AutomationException>(() =>
            AutomationRecordingOptions.EnsureAuthorized(options, settings, !revokeOsPermission, true));
        Assert.Equal(AutomationErrorCodes.PermissionRequired, error.Code);
    }

    [Fact]
    public void PreparedPipelineCannotReuseDifferentDeviceChoices()
    {
        var (settings, _) = Create(true, true);
        var prepared = VideoRecordingOptions.Default.ResolveDevices(settings);
        var screenOnly = AutomationRecordingOptions.Resolve(
            JsonNode.Parse("""{"microphone":false,"camera":false}""")!.AsObject(), settings, false, false);

        Assert.False(prepared.MatchesCaptureOptions(screenOnly));
        Assert.False(prepared.MatchesCaptureOptions(prepared with { RecordMicrophone = false }));
        Assert.False(prepared.MatchesCaptureOptions(prepared with { WebcamEnabled = false }));
        Assert.False(prepared.MatchesCaptureOptions(prepared with { RecordForStudio = true }));
        Assert.False(prepared.MatchesCaptureOptions(prepared with { RequireRequestedDevices = true }));
        Assert.False(prepared.MatchesCaptureOptions(prepared with { ValidateDeviceAccess = _ => { } }));
        Assert.False(prepared.MatchesCaptureOptions(prepared with { RecordSystemAudio = !prepared.RecordSystemAudio }));
        Assert.False(prepared.MatchesCaptureOptions(prepared with { MicrophoneDeviceId = "segment-mic" }));
        Assert.False(prepared.MatchesCaptureOptions(prepared with { WebcamDeviceId = "segment-camera" }));
        Assert.True(prepared.MatchesCaptureOptions(prepared with { TeleprompterScript = "Only the teleprompter reads this." }));
        Assert.True(screenOnly.ResolveDevices(settings).MatchesCaptureOptions(screenOnly.ResolveDevices(settings)));
    }

    [Fact]
    public void RecordingLocalDevicesWinOverSavedOnes()
    {
        var (settings, _) = Create(true, true);
        settings.RecordAudio = true;
        settings.SelectedMicrophoneId = "saved-mic";
        settings.SelectedWebcamId = "saved-camera";

        var resolved = new VideoRecordingOptions
        {
            RecordSystemAudio = false,
            MicrophoneDeviceId = "segment-mic",
            WebcamDeviceId = string.Empty,
        }.ResolveDevices(settings);

        Assert.False(resolved.RecordSystemAudio);
        Assert.Equal("segment-mic", resolved.MicrophoneDeviceId);
        Assert.Equal(string.Empty, resolved.WebcamDeviceId);
        Assert.Equal("saved-mic", VideoRecordingOptions.Default.ResolveDevices(settings).MicrophoneDeviceId);
    }

    [Fact]
    public void RestartOfManualRecordingResolvesSavedChoicesBeforeAuthorization()
    {
        var (settings, _) = Create(true, false);
        var restart = VideoRecordingOptions.Default.ResolveDevices(settings);

        var error = Assert.Throws<AutomationException>(() =>
            AutomationRecordingOptions.EnsureAuthorized(restart, settings, false, true));

        Assert.True(restart.RecordMicrophone);
        Assert.False(restart.WebcamEnabled);
        Assert.Equal(AutomationErrorCodes.PermissionRequired, error.Code);
    }

    [Fact]
    public void MicrophoneAuthorizationIsRecheckedBeforeOpeningAudioSource()
    {
        using var audio = new AudioCaptureService(false, true, null, false,
            validateMicrophoneAccess: () => throw new AutomationException(
                AutomationErrorCodes.PermissionRequired, "Microphone consent was revoked."));

        var error = Assert.Throws<AutomationException>(() => audio.TryStart());

        Assert.Equal(AutomationErrorCodes.PermissionRequired, error.Code);
        Assert.False(audio.IsMicrophoneCapturing);
    }

    [Fact]
    public void APlanSegmentsIntent_FillsWhatTheRequestLeavesOut_StillNeedingPermission()
    {
        var (settings, _) = Create(microphone: true, camera: false);
        var segment = new TinyClips.Core.Studio.StudioPlanRecording { Microphone = false, Camera = true };

        var explicitCamera = AutomationRecordingOptions.Resolve(
            JsonNode.Parse("""{"camera":false}""")!.AsObject(), settings, true, true, segment);
        var noIntent = AutomationRecordingOptions.Resolve(new JsonObject(), settings, true, true, new());

        Assert.False(explicitCamera.RecordMicrophone);
        Assert.False(explicitCamera.WebcamEnabled);
        Assert.True(noIntent.RecordMicrophone);
        Assert.False(noIntent.WebcamEnabled);
        var error = Assert.Throws<AutomationException>(() =>
            AutomationRecordingOptions.Resolve(new JsonObject(), settings, true, true, segment));
        Assert.Equal(AutomationErrorCodes.PermissionRequired, error.Code);
    }

    private static (CaptureSettings Settings, MemorySettings Store) Create(bool microphone, bool camera)
    {
        var store = new MemorySettings();
        var settings = new CaptureSettings(store) { RecordMicrophone = microphone, WebcamEnabled = camera };
        return (settings, store);
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = [];
        public int Writes { get; private set; }
        public AppTheme Theme { get; set; }
        public string SaveDirectory { get; set; } = string.Empty;
        public T Get<T>(string key, T defaultValue) => _values.TryGetValue(key, out var value) ? (T)value! : defaultValue;
        public void Set<T>(string key, T value)
        {
            Writes++;
            _values[key] = value;
        }
    }
}
