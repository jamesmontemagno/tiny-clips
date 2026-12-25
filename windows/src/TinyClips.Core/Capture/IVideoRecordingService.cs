using TinyClips.Core.Models;

namespace TinyClips.Core.Capture;

public enum RecordingMomentMarkStatus
{
    Marked,
    NotRecording,
    Paused,
    AwaitingFrame,
    Busy,
}

public readonly record struct RecordingMomentMarkResult(RecordingMomentMarkStatus Status, TimeSpan? Time);

public sealed record VideoRecordingFailure(bool WriteFailed, string? UnfinishedPath, bool IsTemporary, string? TemporaryCameraPath)
{
    public string? FallbackScreenPath { get; init; }
    public string? SavedCameraPath { get; init; }

    public string Reason => FallbackScreenPath is not null
        ? "The Studio project could not be saved."
        : WriteFailed
            ? "Recording stopped because the video file could not be written."
            : "The video recording could not be finished.";

    public string Details => SavedCameraPath is not null
        ? $"Camera video saved at: {SavedCameraPath}\n{ScreenDetails}"
        : TemporaryCameraPath is not null
            ? $"Camera file kept temporarily. Copy it now from: {TemporaryCameraPath}\n{ScreenDetails}"
            : ScreenDetails;

    public string AutomationMessage => SavedCameraPath is not null
        ? $"{Reason} The camera video was saved in the video save folder."
        : TemporaryCameraPath is not null
            ? $"{Reason} The camera file was kept in temporary storage."
            : Reason;

    private string ScreenDetails => FallbackScreenPath is not null
        ? IsTemporary
            ? "The screen recording is listed under Recent captures and is kept temporarily."
            : "The screen recording was kept as a regular video."
        : UnfinishedPath is null
            ? "No screen recording could be saved."
            : IsTemporary
                ? $"Unfinished file kept temporarily. Copy it now from: {UnfinishedPath}"
                : $"Unfinished file kept at: {UnfinishedPath}";
}

/// <summary>
/// Records the primary monitor to an H.264 MP4 file using a continuous WGC capture
/// pipeline fed into a Media Foundation transcoder. Video-only for now (audio is a
/// later phase). Start/Stop are single-recording; <see cref="IsRecording"/> guards reentry.
/// </summary>
public interface IVideoRecordingService
{
    bool IsRecording { get; }

    /// <summary>
    /// The id of the Studio project the current recording is being written into, or null when no
    /// Studio recording is in progress. Project cleanup must leave that folder alone.
    /// </summary>
    string? ActiveStudioProjectId { get; }

    bool IsPaused { get; }

    /// <summary>
    /// Where the recording is now, on the clock of the saved video: time since the recording
    /// started, without pauses. Null when not recording, while paused, or before the first frame
    /// was produced, so a mark made then has nothing to point at.
    /// </summary>
    TimeSpan? PlayableRecordingTime { get; }

    /// <summary>Returns an explicit outcome so a contended recording gate is not reported as an unstarted recording.</summary>
    RecordingMomentMarkResult MarkRecordingMoment();

    /// <summary>
    /// Leaves presses on this window out of the click rings of the current recording, for
    /// recording controls that are not in the picture. Zero clears it; a new recording starts clear.
    /// </summary>
    void IgnoreClicksOnWindow(nint hwnd);

    bool CanMuteSystemAudio { get; }

    bool CanMuteMicrophone { get; }

    bool IsMicrophoneCapturing { get; }

    bool IsSystemAudioMuted { get; }

    bool IsMicrophoneMuted { get; }

    /// <summary>
    /// Raised when a recording finishes (manual stop or time-limit), with the saved file path. Studio
    /// recordings raise this with null after cleanup, then raise <see cref="StudioRecordingCompleted"/>.
    /// </summary>
    event EventHandler<string?>? RecordingCompleted;

    /// <summary>Raised instead of completion after teardown. A failed Studio project may still have a usable screen video.</summary>
    event EventHandler<VideoRecordingFailure>? RecordingFailed;

    /// <summary>Raised after a Studio recording has been finalized, carrying the completed project id.</summary>
    event EventHandler<string>? StudioRecordingCompleted;

    /// <summary>
    /// Raised when the webcam overlay could not be started or was lost mid-recording, with a
    /// user-facing reason. Screen recording continues without the webcam; this lets the app
    /// surface why the webcam is missing instead of failing silently.
    /// </summary>
    event EventHandler<string>? WebcamCaptureFailed;

    /// <summary>
    /// Per-stage performance report of the most recently completed recording (null before the
    /// first recording finishes). Used by the benchmark harness and the diagnostics log.
    /// </summary>
    RecordingPerformanceReport? LastPerformanceReport { get; }

    /// <summary>
    /// Begins recording. When <paramref name="target"/> is null the primary monitor is
    /// recorded; pass a monitor or window target (and optional monitor-relative region)
    /// to record a specific screen, window, or region. Throws if already recording.
    /// </summary>
    Task StartAsync(CaptureTarget? target = null, PixelRect? region = null, double? timeLimitMinutesOverride = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Begins recording with per-recording options. When <paramref name="options"/> has
    /// <see cref="VideoRecordingOptions.RecordForStudio"/> set, the screen is recorded cleanly into
    /// a Studio project, StopAsync returns null, and completion is reported through
    /// <see cref="StudioRecordingCompleted"/>.
    /// </summary>
    Task StartAsync(CaptureTarget? target, PixelRect? region, double? timeLimitMinutesOverride, VideoRecordingOptions options, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pre-warms the recording pipeline (capture session, webcam, audio devices, encoder) for the
    /// given target without starting the recorded timeline. A following <see cref="StartAsync"/>
    /// with the same target/region begins emitting immediately instead of paying for setup. Call
    /// during the countdown or setup panel. Discard with <see cref="DiscardPreparedAsync"/> if
    /// the recording is cancelled before it starts.
    /// </summary>
    Task PrepareAsync(CaptureTarget? target = null, PixelRect? region = null, CancellationToken cancellationToken = default);

    /// <summary>Pre-warms the recording pipeline with per-recording options.</summary>
    Task PrepareAsync(CaptureTarget? target, PixelRect? region, VideoRecordingOptions options, CancellationToken cancellationToken = default);

    /// <summary>Tears down a pipeline prepared by <see cref="PrepareAsync"/> that will not be started.</summary>
    Task DiscardPreparedAsync();

    /// <summary>
    /// Stops recording, finalizes the MP4 and returns the saved path (or null if nothing recorded, or
    /// when the recording was captured as a Studio project).
    /// </summary>
    Task<string?> StopAsync();

    Task PauseAsync();

    Task ResumeAsync();

    /// <summary>Records a webcam corner change at the current pause-adjusted recording time.</summary>
    void SetWebcamCorner(WebcamCornerPosition corner);

    void SetSystemAudioMuted(bool muted);

    void SetMicrophoneMuted(bool muted);

    Task CancelAsync();
}
