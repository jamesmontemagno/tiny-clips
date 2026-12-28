using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Automation.Peers;
using TinyClips.App.RecordingSetup;
using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.App;

public partial class App
{
    // True from when a camera-only take starts recording until its file is final. It counts as a
    // recording for hotkeys, the tray and the capture tiles, like a video or GIF recording does.
    private static volatile bool s_cameraTakeActive;

    private CameraTakeRun? _cameraTake;

    /// <summary>One camera-only take, from when its recording window opens until its file is final.</summary>
    private sealed class CameraTakeRun
    {
        public CameraTakeRun(CameraTakeRecorder recorder, CancellationToken cancellationToken)
        {
            Recorder = recorder;
            Preparing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        public CameraTakeRecorder Recorder { get; }

        /// <summary>Canceled when the take ends before it records, while the camera opens or the countdown runs.</summary>
        public CancellationTokenSource Preparing { get; }

        /// <summary>The path of the finished take, or null when it was discarded or nothing was recorded.</summary>
        public TaskCompletionSource<string?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when the take has been cleaned up and the app is idle again.</summary>
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Finishing;
        public bool RestartRequested;

        /// <summary>True once the countdown is over and the recorder writes the take.</summary>
        public bool Live;
    }

    /// <summary>
    /// Records a camera-only take for a plan segment: confirms the camera and microphone in the
    /// recording setup panel, then opens the recording window, counts down over its camera preview
    /// and records them into one video. Returns the path of that video, which the caller owns, or
    /// null when the person cancelled or discarded the take. Throws
    /// <see cref="InvalidOperationException"/> with a sentence for the user when it cannot be made.
    /// </summary>
    private async Task<string?> RecordStudioCameraTakeAsync(
        StudioSegmentRecordingRequest request,
        CancellationToken cancellationToken)
    {
        if (!CanStartEditorCapture())
        {
            throw new InvalidOperationException("Finish the current capture before recording another segment.");
        }

        // The same marker a capture that is being set up uses, so nothing else starts meanwhile.
        using var flow = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _captureFlowCts = flow;
        CancelUpdateChecks();

        try
        {
            _ = Task.Run(StudioCameraTakeFiles.CleanStale);

            var settings = Services.GetRequiredService<ICaptureSettings>();
            var transcript = RecordingTeleprompter.Resolve(request.Script, settings.TeleprompterEnabled, settings.TeleprompterTranscript);
            var segment = await ResolveStudioSegmentAsync(request);
            flow.Token.ThrowIfCancellationRequested();

            var monitorService = Services.GetRequiredService<IMonitorService>();
            var monitor = monitorService.GetMonitorUnderCursor() ?? monitorService.GetPrimaryMonitor();

            // Confirming is not skipped when the plan names the devices: this records the person.
            if (transcript is not null)
            {
                ShowTeleprompter(transcript, monitor, settings, startPaused: true);
            }

            var setup = await RecordingSetupWindow.RunCameraTakeAsync(
                settings,
                Services.GetRequiredService<IAudioDeviceService>(),
                Services.GetRequiredService<IWebcamDeviceEnumerator>(),
                Services.GetRequiredService<IMediaDevicePermissionService>(),
                monitor,
                segment.Setup,
                hasScript: transcript is not null,
                cancellationToken: flow.Token,
                getTeleprompterWindow: () => _teleprompter?.AppWindow);
            flow.Token.ThrowIfCancellationRequested();
            if (setup is null || !setup.WebcamEnabled)
            {
                return null;
            }

            while (true)
            {
                flow.Token.ThrowIfCancellationRequested();
                var result = await RecordStudioCameraTakeAttemptAsync(
                    request, setup, monitor, settings, transcript, flow.Token);
                if (!result.Restart) return result.Path;
            }
        }
        finally
        {
            HideTeleprompter();
            if (ReferenceEquals(_captureFlowCts, flow))
            {
                _captureFlowCts = null;
            }
        }
    }

    private async Task<(string? Path, bool Restart)> RecordStudioCameraTakeAttemptAsync(
        StudioSegmentRecordingRequest request,
        RecordingSetupResult setup,
        MonitorInfo? monitor,
        ICaptureSettings settings,
        string? transcript,
        CancellationToken cancellationToken)
    {
        CameraTakeRun? run = null;
        string? path = null;
        var registered = false;
        try
        {
            path = StudioCameraTakeFiles.NewPath();
            var recorder = new CameraTakeRecorder(
                path,
                new CameraTakeOptions
                {
                    CameraId = string.IsNullOrWhiteSpace(setup.SelectedWebcamId) ? null : setup.SelectedWebcamId,
                    RecordMicrophone = setup.RecordMicrophone,
                    MicrophoneId = string.IsNullOrWhiteSpace(setup.SelectedMicrophoneId) ? null : setup.SelectedMicrophoneId,
                    LimitMicrophone = settings.MicrophoneLimiterEnabled,
                    AudioOffset = TimeSpan.FromMilliseconds(settings.AudioOffsetMilliseconds),
                });
            run = new CameraTakeRun(recorder, cancellationToken);
            recorder.CaptureFailed += (_, message) => _dispatcher?.TryEnqueue(() =>
            {
                // A camera that fails while opening is reported by PrepareAsync instead.
                if (!ReferenceEquals(_cameraTake, run) || !recorder.IsPrepared || Volatile.Read(ref run.Finishing) != 0) return;
                ShowMessageNotification(message);
                _ = FinishCameraTakeAsync(discard: false);
            });

            // The recording window and the teleprompter come up straight away, while the camera
            // opens; the take only records once the countdown over the preview is over.
            _cameraTake = run;
            s_cameraTakeActive = true;
            registered = true;
            UpdateRecordingState();
            var window = ShowCameraTakeIndicator(run, request, monitor, settings, transcript);

            // From here the take is the person's to end; a host that gives up on it discards it.
            using var cancellation = cancellationToken.Register(() =>
                _dispatcher?.TryEnqueue(() =>
                {
                    if (ReferenceEquals(_cameraTake, run)) _ = FinishCameraTakeAsync(discard: true);
                }));

            try
            {
                await recorder.PrepareAsync(run.Preparing.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Stopped or discarded before the camera was ready.
                run.Completion.TrySetResult(null);
                return (await run.Completion.Task, run.RestartRequested);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or InvalidOperationException))
            {
                Debug.WriteLine($"Camera take failed to start: {ex}");
                throw new InvalidOperationException(
                    "The camera couldn't be started. Make sure no other app is using it, then try again.", ex);
            }

            if (Volatile.Read(ref run.Finishing) == 0)
            {
                window.ConfigureAudioControls(false, false, recorder.CanMuteMicrophone, false);
                var (countdownEnabled, countdownSeconds) = GetCountdown(settings, CaptureType.Video);
                var counted = await window.RunCameraCountdownAsync(countdownEnabled ? countdownSeconds : 0);
                if (counted && Volatile.Read(ref run.Finishing) == 0 && !run.Preparing.IsCancellationRequested)
                {
                    StartCameraTakeRecording(run, window);
                }
            }

            if (!run.Live)
            {
                // Never awaited here: finishing waits for this attempt to clean up.
                _ = FinishCameraTakeAsync(discard: true);
            }

            var completedPath = await run.Completion.Task;
            return (completedPath, run.RestartRequested);
        }
        finally
        {
            if (registered)
            {
                _cameraTake = null;
                s_cameraTakeActive = false;
                HideRecordingIndicator();
                UpdateRecordingState();
                if (!IsAnyRecordingActive())
                {
                    ReleaseDisplaySleepAssertion();
                }
            }

            if (run is not null)
            {
                await run.Recorder.DisposeAsync();
                run.Preparing.Dispose();
            }

            // A take that was not handed on, because it was discarded, failed or never started, leaves nothing.
            if (path is not null && (run is null || !run.Completion.Task.IsCompletedSuccessfully || run.Completion.Task.Result is null))
            {
                StudioCameraTakeFiles.Delete(path);
            }

            run?.Finished.TrySetResult();
        }
    }

    private void StartCameraTakeRecording(CameraTakeRun run, RecordingIndicatorWindow window)
    {
        run.Recorder.Start();
        run.Live = true;
        window.SetWaitingToRecord(false);
        AcquireDisplaySleepAssertionIfEnabled();
        _teleprompter?.ResumeScrolling();
        _recordingStartedUtc = DateTime.UtcNow;
        _recordingElapsedBeforePause = TimeSpan.Zero;
        StartRecordingTimer();
        Announce(
            AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent,
            "Camera recording started.",
            "CameraTakeRecordingStarted");
    }

    private RecordingIndicatorWindow ShowCameraTakeIndicator(
        CameraTakeRun run,
        StudioSegmentRecordingRequest request,
        MonitorInfo? monitor,
        ICaptureSettings settings,
        string? transcript)
    {
        HideRecordingIndicator(preserveTeleprompter: transcript is not null);

        var hotKeys = Services.GetRequiredService<IHotKeyService>();
        var cameraMonitor = new CameraTakeMonitor();
        var window = new RecordingIndicatorWindow(hotKeys.StopRecordingDisplayString, cameraMonitor);
        cameraMonitor.ShowPreview(run.Recorder.PreviewFrames);
        window.StopRequested = () => _ = StopActiveRecordingAsync();
        window.PauseRequested = () => _ = PauseActiveRecordingAsync();
        window.ResumeRequested = () => _ = ResumeActiveRecordingAsync();
        window.DiscardRequested = () => _ = DiscardActiveRecordingAsync();
        window.RestartRequested = () => _ = RestartCameraTakeAsync(run);
        window.MicrophoneMuteChanged = muted => run.Recorder.SetMicrophoneMuted(muted);
        window.RememberedPosition = _draggedCameraTakeControls;
        window.PositionDragged = position => _draggedCameraTakeControls = position;
        // A display change can put the monitor back over the script; make room again.
        window.DisplayPlacementChanged = () =>
        {
            if (_teleprompter is { } prompt && ReferenceEquals(_recordingIndicator, window))
            {
                window.MoveClearOfTeleprompter(prompt.AppWindow);
            }
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_recordingIndicator, window))
            {
                StopRecordingTimer();
                _recordingIndicator = null;
                // Closing the camera monitor must not leave the camera recording out of sight.
                _ = FinishCameraTakeAsync(discard: false);
            }
        };

        _recordingIndicator = window;
        window.UpdateElapsed(TimeSpan.Zero);
        window.SetStopEnabled(true);
        window.SetWaitingToRecord(true);
        window.SetSegmentCue(request.Cue);
        window.SetRestartVisible(true);
        window.ConfigureAudioControls(false, false, false, false);
        window.ShowNear(monitor, null);

        // The script stays still until recording starts, and the window makes room for it
        // without covering the camera preview when possible.
        if (transcript is not null)
        {
            if (_teleprompter is null)
            {
                ShowTeleprompter(transcript, monitor, settings, startPaused: true);
            }
            if (_teleprompter is { } teleprompter)
            {
                window.MoveClearOfTeleprompter(teleprompter.AppWindow);
            }
        }

        return window;
    }

    private async Task RestartCameraTakeAsync(CameraTakeRun run)
    {
        if (!ReferenceEquals(_cameraTake, run) || Volatile.Read(ref run.Finishing) != 0) return;
        run.RestartRequested = true;
        await FinishCameraTakeAsync(discard: true);
    }

    /// <summary>
    /// Ends the camera take that is recording, keeping it or throwing it away, and returns when the
    /// app is idle again. Does nothing when no camera take is recording or it is already ending.
    /// </summary>
    private async Task FinishCameraTakeAsync(bool discard)
    {
        if (_cameraTake is not { } run)
        {
            return;
        }

        if (Interlocked.Exchange(ref run.Finishing, 1) != 0)
        {
            await WaitForCameraTakeAsync(run);
            return;
        }

        StopRecordingTimer();
        _recordingIndicator?.SetStopEnabled(false);
        HideTeleprompter();

        if (!run.Live)
        {
            // Nothing is recorded before the countdown ends, so there is no take to keep.
            run.Preparing.Cancel();
            run.Completion.TrySetResult(null);
            await WaitForCameraTakeAsync(run);
            return;
        }

        var path = await run.Recorder.StopAsync(discard);
        if (!discard)
        {
            Announce(
                AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.MostRecent,
                "Camera recording stopped.",
                "CameraTakeRecordingStopped");
            if (path is null)
            {
                ShowMessageNotification("The camera didn't record anything, so there is no take to add.");
            }
        }

        run.Completion.TrySetResult(discard ? null : path);
        await WaitForCameraTakeAsync(run);
    }

    // The flow that owns the take clears it on its own turn; a caller waits for that, but not for long.
    private static async Task WaitForCameraTakeAsync(CameraTakeRun run) =>
        await Task.WhenAny(run.Finished.Task, Task.Delay(TimeSpan.FromSeconds(10)));

    private async Task PauseCameraTakeAsync()
    {
        if (_cameraTake is not { } run || !run.Live || run.Recorder.IsPaused || Volatile.Read(ref run.Finishing) != 0)
        {
            return;
        }

        run.Recorder.Pause();
        _recordingElapsedBeforePause += DateTime.UtcNow - _recordingStartedUtc;
        StopRecordingTimer();
        _recordingIndicator?.UpdateElapsed(_recordingElapsedBeforePause);
        _recordingIndicator?.SetPaused(true);
        _teleprompter?.PauseScrolling();
        await Task.CompletedTask;
    }

    private async Task ResumeCameraTakeAsync()
    {
        if (_cameraTake is not { } run || !run.Live || !run.Recorder.IsPaused || Volatile.Read(ref run.Finishing) != 0)
        {
            return;
        }

        run.Recorder.Resume();
        _recordingStartedUtc = DateTime.UtcNow;
        _recordingIndicator?.SetPaused(false);
        _teleprompter?.ResumeScrolling();
        StartRecordingTimer();
        await Task.CompletedTask;
    }
}
