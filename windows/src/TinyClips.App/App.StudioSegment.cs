using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.App;

public partial class App
{
    // The cue of the plan segment that is being recorded, which the recording indicator shows, or null.
    private string? _activeSegmentCue;

    /// <summary>
    /// A plan segment matched to the displays, windows and devices there are now. The displays and
    /// windows are the ones the resolution's indexes refer to.
    /// </summary>
    private sealed record StudioSegmentCapture(
        StudioSegmentRecordingRequest Request,
        StudioSegmentResolution Resolution,
        IReadOnlyList<MonitorInfo> Monitors,
        IReadOnlyList<WindowPickerCandidate> Windows)
    {
        /// <summary>The kind of capture the segment asks for, or null to show the capture picker.</summary>
        public CapturePickerMode? PickerMode => Resolution.Mode switch
        {
            StudioCaptureMode.Screen => CapturePickerMode.Screen,
            StudioCaptureMode.Window => CapturePickerMode.Window,
            StudioCaptureMode.Region => CapturePickerMode.Region,
            _ => null,
        };

        public RecordingSetupSegment Setup => new(
            Request.Cue,
            Resolution.RecordSystemAudio,
            Resolution.RecordMicrophone,
            Resolution.MicrophoneDeviceId,
            Resolution.WebcamEnabled,
            Resolution.WebcamDeviceId,
            Resolution.DeviceNotices);
    }

    private async Task<StudioSegmentCapture> ResolveStudioSegmentAsync(StudioSegmentRecordingRequest request)
    {
        var segment = request.Segment;
        var monitors = Services.GetRequiredService<IMonitorService>().GetMonitors();
        var names = DisplayNames.Query();
        var displays = monitors
            .Select((monitor, index) => new StudioDisplayCandidate(
                DisplayNames.CandidateNames(index, names.GetValueOrDefault(monitor.DeviceName)),
                monitor.Width,
                monitor.Height))
            .ToArray();

        IReadOnlyList<WindowPickerCandidate> windows = segment.Capture?.Mode == StudioCaptureMode.Window
            ? WindowEnumerator.GetWindows().Where(window => window.IsSelectable).ToArray()
            : [];

        var microphones = string.IsNullOrWhiteSpace(segment.Recording?.MicrophoneDevice)
            ? []
            : await ListDevicesAsync(
                "microphones",
                async () => (await Task.Run(() => Services.GetRequiredService<IAudioDeviceService>().GetMicrophones()))
                    .Select(device => new StudioDeviceCandidate(device.Id, device.Name)));
        var cameras = string.IsNullOrWhiteSpace(segment.Recording?.CameraDevice)
            ? []
            : await ListDevicesAsync(
                "cameras",
                async () => (await Services.GetRequiredService<IWebcamDeviceEnumerator>().GetWebcamDevicesAsync())
                    .Select(device => new StudioDeviceCandidate(device.Id, device.Name)));

        var environment = new StudioSegmentEnvironment(
            displays,
            windows.Select(window => new StudioWindowCandidate(window.Title, window.AppName)).ToArray(),
            microphones,
            cameras);
        var resolution = StudioSegmentIntentResolver.Resolve(segment, environment);
        CaptureFlowTrace.Mark(
            $"segment: {request.Number}/{request.Count} {resolution.Mode} resolved={resolution.IsTargetResolved} unavailable={resolution.TargetUnavailable} notices={resolution.Notices.Count}");
        return new StudioSegmentCapture(request, resolution, monitors, windows);
    }

    private static async Task<IReadOnlyList<StudioDeviceCandidate>> ListDevicesAsync(
        string kind,
        Func<Task<IEnumerable<StudioDeviceCandidate>>> list)
    {
        try
        {
            return (await list()).ToArray();
        }
        catch (Exception ex)
        {
            // Not knowing the devices leaves the choice to the user, as a hint that matches none does.
            Debug.WriteLine($"Listing {kind} for a Studio segment failed: {ex}");
            return [];
        }
    }

    /// <summary>
    /// The display, window or region a segment asked for, or what the user chose instead when it
    /// is not here or was not said. Null when the user cancelled.
    /// </summary>
    private async Task<TargetSelection?> ResolveStudioSegmentTargetAsync(
        StudioSegmentCapture segment,
        CancellationToken cancellationToken)
    {
        var resolution = segment.Resolution;
        var monitors = segment.Monitors;
        if (resolution.TargetNotice is { } notice)
        {
            ShowMessageNotification(notice);
        }

        switch (resolution.Mode)
        {
            case StudioCaptureMode.Screen:
            {
                if (resolution.DisplayIndex is { } index)
                {
                    var monitor = monitors[index];
                    return new TargetSelection(CaptureTarget.Monitor(monitor.HMonitor), null, monitor);
                }

                // A display that was named and is not here is chosen by the user, never by the
                // multi-display setting, which could pick the wrong one without saying so.
                if (!resolution.TargetUnavailable)
                {
                    return await ResolveTargetAsync(CapturePickerMode.Screen, cancellationToken);
                }

                return await ChooseDisplayAsync(monitors) is { } chosen
                    ? new TargetSelection(CaptureTarget.Monitor(chosen.HMonitor), null, chosen)
                    : null;
            }

            case StudioCaptureMode.Window:
            {
                if (resolution.WindowIndex is { } index)
                {
                    return new TargetSelection(CaptureTarget.Window(segment.Windows[index].Hwnd), null, null);
                }

                return await ResolveTargetAsync(CapturePickerMode.Window, cancellationToken);
            }

            case StudioCaptureMode.Region:
                return await ResolveStudioSegmentRegionAsync(segment, cancellationToken);

            default:
                return null;
        }
    }

    private async Task<TargetSelection?> ResolveStudioSegmentRegionAsync(
        StudioSegmentCapture segment,
        CancellationToken cancellationToken)
    {
        var resolution = segment.Resolution;
        var monitors = segment.Monitors;
        MonitorInfo? display = resolution.DisplayIndex is { } index ? monitors[index] : null;
        if (display is not null && resolution.Region is { } known)
        {
            return new TargetSelection(CaptureTarget.Monitor(display.HMonitor), known, display);
        }

        if (segment.Request.Segment.Capture?.Region is { IsValid: true } planned)
        {
            display ??= await ChooseDisplayAsync(monitors);
            if (display is null)
            {
                return null;
            }

            if (StudioSegmentIntentResolver.ToPixels(planned, display.Width, display.Height) is { } pixels)
            {
                return new TargetSelection(CaptureTarget.Monitor(display.HMonitor), pixels, display);
            }
        }

        IReadOnlyList<MonitorInfo>? overlayMonitors = display is not null
            ? new[] { display }
            : resolution.TargetUnavailable ? monitors : null;
        if (overlayMonitors is null)
        {
            return await ResolveTargetAsync(CapturePickerMode.Region, cancellationToken);
        }

        if (overlayMonitors.Count == 0)
        {
            return null;
        }

        CaptureFlowTrace.Mark("segment region: starting overlay");
        var drawn = await RegionSelectController.RunAsync(overlayMonitors, cancellationToken);
        if (drawn is not { } selection)
        {
            return null;
        }

        var selectedMonitor = overlayMonitors.FirstOrDefault(monitor => monitor.HMonitor == selection.HMonitor)
            ?? Services.GetRequiredService<IMonitorService>().GetPrimaryMonitor();
        return new TargetSelection(CaptureTarget.Monitor(selection.HMonitor), selection.Region, selectedMonitor, selection.Backdrop);
    }

    private static async Task<MonitorInfo?> ChooseDisplayAsync(IReadOnlyList<MonitorInfo> monitors) =>
        monitors.Count switch
        {
            0 => null,
            1 => monitors[0],
            _ => await ScreenPickerWindow.RunAsync(monitors),
        };

    /// <summary>
    /// The recording options with what a plan segment asked for, as confirmed in recording setup:
    /// for this recording only, so nothing here is saved as the next recording's defaults.
    /// </summary>
    private static VideoRecordingOptions WithStudioSegment(
        VideoRecordingOptions options,
        StudioSegmentRecordingRequest request,
        RecordingSetupResult setup)
    {
        var recording = request.Segment.Recording;
        return options with
        {
            RecordSystemAudio = recording?.SystemAudio is null ? options.RecordSystemAudio : setup.RecordSystemAudio,
            RecordMicrophone = recording?.Microphone is null ? options.RecordMicrophone : setup.RecordMicrophone,
            MicrophoneDeviceId = string.IsNullOrWhiteSpace(recording?.MicrophoneDevice)
                ? options.MicrophoneDeviceId
                : setup.SelectedMicrophoneId,
            WebcamEnabled = recording?.Camera is null ? options.WebcamEnabled : setup.WebcamEnabled,
            WebcamDeviceId = string.IsNullOrWhiteSpace(recording?.CameraDevice)
                ? options.WebcamDeviceId
                : setup.SelectedWebcamId,
            TeleprompterScript = request.Script,
        };
    }
}
