using TinyClips.Core.Models;

namespace TinyClips.Core.Capture;

/// <summary>
/// The app-level phase of one video or GIF take. It changes only through
/// <see cref="RecordingLifecycle"/>, which rejects moves the take cannot make.
/// </summary>
public enum RecordingPhase
{
    /// <summary>No take.</summary>
    Idle,

    /// <summary>A take was asked for and its recorder is starting. Agents see idle and busy.</summary>
    Starting,

    /// <summary>The countdown before the recorder starts.</summary>
    Countdown,

    /// <summary>The recorder is running.</summary>
    Recording,

    /// <summary>The recorder is running and paused.</summary>
    Paused,

    /// <summary>The take stopped and is being finalized and saved. Agents see processing.</summary>
    Finalizing,
}

/// <summary>What moves a take from one <see cref="RecordingPhase"/> to the next.</summary>
public enum RecordingTrigger
{
    /// <summary>A take was asked for: Idle to Starting.</summary>
    Prepare,

    /// <summary>The countdown began: Starting to Countdown.</summary>
    BeginCountdown,

    /// <summary>The recorder is running: Starting or Countdown to Recording.</summary>
    Start,

    /// <summary>Recording to Paused.</summary>
    Pause,

    /// <summary>Paused to Recording.</summary>
    Resume,

    /// <summary>Stop, a limit, or the recorder stopping by itself: Recording or Paused to Finalizing.</summary>
    Stop,

    /// <summary>The take was thrown away to record it again: Recording or Paused to Starting.</summary>
    Restart,

    /// <summary>The take was saved or handed off: Finalizing to Idle.</summary>
    Finish,

    /// <summary>Discard, cancel, or failure from any phase: back to Idle. Idle stays Idle.</summary>
    Abandon,

    /// <summary>A failed stop or discard left the recorder running.</summary>
    StopFailed,
}

/// <summary>
/// The one owner of the app's recording phase. Use it from the UI thread only. A move the take
/// cannot make leaves the phase unchanged and raises <see cref="Rejected"/>, so callers can
/// guard on its result instead of combining recorder flags.
/// </summary>
public sealed class RecordingLifecycle
{
    public RecordingPhase Phase { get; private set; }

    /// <summary>Video or GIF while a take exists; null while idle.</summary>
    public CaptureType? Kind { get; private set; }

    /// <summary>True while a recorder is running, paused or not.</summary>
    public bool IsRecorderRunning => Phase is RecordingPhase.Recording or RecordingPhase.Paused;

    /// <summary>Raised after the phase changes, with the previous and new phase.</summary>
    public event Action<RecordingPhase, RecordingPhase>? Changed;

    /// <summary>Raised when a trigger is not allowed in the current phase.</summary>
    public event Action<RecordingPhase, RecordingTrigger>? Rejected;

    /// <summary>The phase a trigger leads to, or null if the take cannot make that move.</summary>
    public static RecordingPhase? Next(RecordingPhase phase, RecordingTrigger trigger) => (phase, trigger) switch
    {
        (RecordingPhase.Idle, RecordingTrigger.Prepare) => RecordingPhase.Starting,
        (RecordingPhase.Starting, RecordingTrigger.BeginCountdown) => RecordingPhase.Countdown,
        (RecordingPhase.Starting or RecordingPhase.Countdown, RecordingTrigger.Start) => RecordingPhase.Recording,
        (RecordingPhase.Recording, RecordingTrigger.Pause) => RecordingPhase.Paused,
        (RecordingPhase.Paused, RecordingTrigger.Resume) => RecordingPhase.Recording,
        (RecordingPhase.Recording or RecordingPhase.Paused, RecordingTrigger.Stop) => RecordingPhase.Finalizing,
        (RecordingPhase.Recording or RecordingPhase.Paused, RecordingTrigger.Restart) => RecordingPhase.Starting,
        (RecordingPhase.Finalizing, RecordingTrigger.Finish) => RecordingPhase.Idle,
        (RecordingPhase.Finalizing, RecordingTrigger.StopFailed) => RecordingPhase.Recording,
        (_, RecordingTrigger.Abandon) => RecordingPhase.Idle,
        _ => null,
    };

    /// <summary>The <c>recording.status</c> state an agent sees for a phase.</summary>
    public static string ContractState(RecordingPhase phase) => phase switch
    {
        RecordingPhase.Countdown => "countdown",
        RecordingPhase.Recording => "recording",
        RecordingPhase.Paused => "paused",
        RecordingPhase.Finalizing => "processing",
        _ => "idle",
    };

    public bool CanApply(RecordingTrigger trigger) => Next(Phase, trigger) is not null;

    /// <summary>Starts a take of <paramref name="kind"/>. Only video and GIF takes have a lifecycle.</summary>
    public bool Begin(CaptureType kind)
    {
        if (kind is not (CaptureType.Video or CaptureType.Gif))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only video and GIF takes have a recording lifecycle.");
        }

        if (!CanApply(RecordingTrigger.Prepare))
        {
            Rejected?.Invoke(Phase, RecordingTrigger.Prepare);
            return false;
        }

        Kind = kind;
        return Apply(RecordingTrigger.Prepare);
    }

    /// <summary>Applies <paramref name="trigger"/>, or leaves the phase unchanged and returns false.</summary>
    public bool Apply(RecordingTrigger trigger)
    {
        if (Next(Phase, trigger) is not { } next)
        {
            Rejected?.Invoke(Phase, trigger);
            return false;
        }

        var previous = Phase;
        Phase = next;
        if (next == RecordingPhase.Idle)
        {
            Kind = null;
        }

        if (previous != next)
        {
            Changed?.Invoke(previous, next);
        }

        return true;
    }

    /// <summary>
    /// Ends a take whose recorder has finished, whether Stop was asked for or the recorder
    /// stopped by itself: a running take is stopped first, then finished.
    /// </summary>
    public bool Complete()
    {
        if (IsRecorderRunning)
        {
            Apply(RecordingTrigger.Stop);
        }

        return Apply(RecordingTrigger.Finish);
    }

    /// <summary>Reconcile Stop or Discard without briefly yielding ownership of a live recorder.</summary>
    public void SettleStop(bool running, bool paused)
    {
        if (Apply(running ? RecordingTrigger.StopFailed : RecordingTrigger.Finish) && running && paused)
        {
            Apply(RecordingTrigger.Pause);
        }
    }
}
