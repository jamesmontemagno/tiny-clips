namespace TinyClips.Core.Capture;

/// <summary>
/// Records the primary monitor to an animated GIF. Frames are accumulated during
/// recording and encoded (with frame delays, infinite loop and max-width scaling)
/// when recording stops.
/// </summary>
public interface IGifRecordingService
{
    bool IsRecording { get; }

    bool IsPaused { get; }

    /// <summary>Raised when a recording finishes (manual stop or time-limit), with the saved file path.</summary>
    event EventHandler<string?>? RecordingCompleted;

    /// <summary>Raised after capture stops and before GIF encoding begins.</summary>
    event EventHandler? RecordingStopped;

    /// <summary>
    /// Raised once, off the capture thread, when a take reaches its chosen duration or its
    /// capacity. The take has stopped accepting frames; finish it with <see cref="StopAsync"/>.
    /// </summary>
    event EventHandler<GifLimitReachedEventArgs>? LimitReached;

    /// <summary>Identifies the latest take, so a late limit signal can't act on a newer one.</summary>
    int CurrentTakeId { get; }

    /// <summary>The running take's duration, limit and frame allowance, or null when idle.</summary>
    GifTakePlan? ActivePlan { get; }

    /// <summary>Active (unpaused) time of the current take, frozen once it ends.</summary>
    TimeSpan Elapsed { get; }

    /// <summary>Why the last take ended by itself, or null when Stop ended it.</summary>
    GifLimitReason? EndReason { get; }

    /// <summary>
    /// Measures how long a GIF of the target can run at the current frame rate. Throws when the
    /// target can't be measured.
    /// </summary>
    GifCapacity MeasureCapacity(CaptureTarget? target = null, PixelRect? region = null);

    /// <summary>
    /// Begins recording. When <paramref name="target"/> is null the primary monitor is
    /// recorded; pass a monitor or window target (and optional monitor-relative region)
    /// to record a specific screen, window, or region. The take ends by itself at
    /// <paramref name="duration"/>, or for Manual at its capacity. Throws if already recording,
    /// or <see cref="GifCapacityException"/> if the duration doesn't fit the actual target.
    /// </summary>
    Task StartAsync(
        CaptureTarget? target = null,
        PixelRect? region = null,
        GifTakeDuration duration = GifTakeDuration.Manual,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Pre-warms the capture session for the given target without starting the recording, so a
    /// following <see cref="StartAsync"/> with the same target/region begins immediately.
    /// </summary>
    Task PrepareAsync(CaptureTarget? target = null, PixelRect? region = null, CancellationToken cancellationToken = default);

    /// <summary>Tears down a pipeline prepared by <see cref="PrepareAsync"/> that will not be started.</summary>
    Task DiscardPreparedAsync();

    /// <summary>
    /// Stops recording, encodes the GIF and returns the saved path, or null when discarded.
    /// Throws <see cref="GifRecordingException"/> when no frames were captured. A stop that
    /// overlaps one in progress waits for that one and returns its result.
    /// </summary>
    Task<string?> StopAsync();

    /// <summary>
    /// Fixes where the take ends as Stop is pressed, before any UI or finishing work runs.
    /// <see cref="StopAsync"/> keeps an earlier boundary; a limit already reached keeps its own.
    /// </summary>
    void FreezeStopBoundary();

    Task PauseAsync();

    Task ResumeAsync();

    Task CancelAsync();
}
