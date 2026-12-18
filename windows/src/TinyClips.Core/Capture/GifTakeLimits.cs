using System.Globalization;

namespace TinyClips.Core.Capture;

/// <summary>How long a GIF take may run. Manual runs until Stop or the capacity limit.</summary>
public enum GifTakeDuration
{
    Manual,
    FiveSeconds,
    TenSeconds,
}

/// <summary>Why a GIF take ended without Stop being pressed.</summary>
public enum GifLimitReason
{
    /// <summary>The chosen 5 s or 10 s preset elapsed.</summary>
    Duration,

    /// <summary>Manual reached its frame or memory capacity.</summary>
    Capacity,
}

public sealed class GifLimitReachedEventArgs(GifLimitReason reason, GifTakeDuration duration, int takeId) : EventArgs
{
    public GifLimitReason Reason { get; } = reason;

    public GifTakeDuration Duration { get; } = duration;

    /// <summary>The take that ended; compare with the service's current take before acting.</summary>
    public int TakeId { get; } = takeId;
}

/// <summary>The chosen duration no longer fits, or not even one frame fits.</summary>
public sealed class GifCapacityException(string message) : Exception(message);

/// <summary>A GIF stop that captured nothing to save.</summary>
public sealed class GifRecordingException(string message) : Exception(message);

public static class GifTakeDurations
{
    public static double? Seconds(this GifTakeDuration duration) => duration switch
    {
        GifTakeDuration.FiveSeconds => 5,
        GifTakeDuration.TenSeconds => 10,
        _ => null,
    };
}

/// <summary>
/// How many native frames a GIF take may retain: at most 900, and at most one sixteenth of
/// physical memory capped at 1 GiB. This bounds retained frame data, not peak memory.
/// </summary>
public sealed record GifCapacity(int Slots, double FramesPerSecond, long BytesPerFrame, long ByteBudget)
{
    public const int MaxFrames = 900;
    public const long MaxByteBudget = 1L << 30;

    /// <summary>The Manual deadline: every slot at the capture cadence.</summary>
    public double ManualLimitSeconds => Slots / FramesPerSecond;

    public static long ByteBudgetFor(ulong physicalMemoryBytes) =>
        (long)Math.Min(physicalMemoryBytes / 16, (ulong)MaxByteBudget);

    /// <summary>Native packed BGRA bytes per frame; a frame with no size has no capacity.</summary>
    public static GifCapacity Calculate(int pixelWidth, int pixelHeight, double framesPerSecond, ulong physicalMemoryBytes) =>
        Calculate(
            pixelWidth > 0 && pixelHeight > 0 ? (long)pixelWidth * pixelHeight * 4 : 0,
            framesPerSecond,
            physicalMemoryBytes);

    public static GifCapacity Calculate(long bytesPerFrame, double framesPerSecond, ulong physicalMemoryBytes)
    {
        if (!double.IsFinite(framesPerSecond) || framesPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
        }

        var budget = ByteBudgetFor(physicalMemoryBytes);
        var slots = bytesPerFrame > 0 ? (int)Math.Min(MaxFrames, budget / bytesPerFrame) : 0;
        return new GifCapacity(slots, framesPerSecond, Math.Max(0, bytesPerFrame), budget);
    }

    /// <summary>Whole cadence slots a duration needs, rounded up.</summary>
    public int SlotsFor(double seconds) => (int)Math.Ceiling(seconds * FramesPerSecond - 1e-9);

    public bool CanRecord => Slots > 0;

    public bool Fits(GifTakeDuration duration) =>
        CanRecord && (duration.Seconds() is not { } seconds || SlotsFor(seconds) <= Slots);

    /// <summary>The take's end and frame cap, or null when it does not fit.</summary>
    public GifTakePlan? PlanFor(GifTakeDuration duration)
    {
        if (!Fits(duration))
        {
            return null;
        }

        return duration.Seconds() is { } seconds
            ? new GifTakePlan(duration, seconds, SlotsFor(seconds), FramesPerSecond, ByteBudget)
            : new GifTakePlan(duration, ManualLimitSeconds, Slots, FramesPerSecond, ByteBudget);
    }

    /// <summary>"Manual · up to 12.9 s".</summary>
    public string ManualLabel => CanRecord
        ? $"Manual · up to {GifTakeText.Seconds(ManualLimitSeconds)}"
        : "Manual";

    /// <summary>Why a duration can't be chosen, or null when it can.</summary>
    public string? UnavailableReason(GifTakeDuration duration)
    {
        if (!CanRecord)
        {
            return "This area is too large for even one GIF frame. Select a smaller region or window.";
        }

        if (Fits(duration) || duration.Seconds() is not { } seconds)
        {
            return null;
        }

        return $"Up to {GifTakeText.Seconds(ManualLimitSeconds)} at {GifTakeText.Fps(FramesPerSecond)}. " +
            $"For {GifTakeText.Seconds(seconds)}, select a smaller region or lower the GIF frame rate.";
    }
}

/// <summary>A take's snapshot: where it ends, how many frames it keeps and its byte allowance.</summary>
public sealed record GifTakePlan(
    GifTakeDuration Duration,
    double LimitSeconds,
    int MaxFrames,
    double FramesPerSecond,
    long ByteBudget)
{
    public bool IsPreset => Duration != GifTakeDuration.Manual;

    public TimeSpan Limit => TimeSpan.FromSeconds(LimitSeconds);
}

public static class GifTakeText
{
    /// <summary>Tenths, rounded down so capacity is never overstated: 12.9 s, 90 s.</summary>
    public static string Seconds(double seconds)
    {
        var tenths = Math.Floor(Math.Max(0, seconds) * 10 + 1e-6) / 10;
        return tenths.ToString("0.#", CultureInfo.CurrentCulture) + " s";
    }

    public static string Fps(double fps) => fps.ToString("0.#", CultureInfo.CurrentCulture) + " fps";

    /// <summary>
    /// Time left, rounded up so it never reads 0 while recording. Whole seconds, or tenths when
    /// the whole limit is under a second.
    /// </summary>
    public static string Remaining(TimeSpan remaining, TimeSpan limit)
    {
        var seconds = Math.Max(0, remaining.TotalSeconds);
        if (limit.TotalSeconds < 1)
        {
            var tenths = Math.Ceiling(seconds * 10 - 1e-6) / 10;
            return tenths.ToString("0.0", CultureInfo.CurrentCulture) + " s";
        }

        return Math.Ceiling(seconds - 1e-6).ToString("0", CultureInfo.CurrentCulture) + " s";
    }

    public static string RemainingLabel(TimeSpan remaining, GifTakePlan plan) =>
        plan.IsPreset
            ? $"{Remaining(remaining, plan.Limit)} left"
            : $"{Remaining(remaining, plan.Limit)} to limit";

    public static string FinishingTitle(GifLimitReason? reason, GifTakeDuration duration) => reason switch
    {
        GifLimitReason.Duration when duration.Seconds() is { } seconds => $"{Seconds(seconds)} complete",
        GifLimitReason.Capacity => "GIF limit reached",
        _ => "Processing…",
    };

    /// <summary>"5 seconds", for screen readers that would otherwise read "5 s".</summary>
    public static string SpokenSeconds(double seconds)
    {
        var tenths = Math.Floor(Math.Max(0, seconds) * 10 + 1e-6) / 10;
        return tenths.ToString("0.#", CultureInfo.CurrentCulture) + (tenths == 1 ? " second" : " seconds");
    }

    public static string FinishingAnnouncement(GifLimitReason reason, GifTakeDuration duration) =>
        reason == GifLimitReason.Duration && duration.Seconds() is { } seconds
            ? $"{SpokenSeconds(seconds)} complete. Finishing GIF."
            : "GIF limit reached. Finishing GIF.";
}

/// <summary>
/// Admits at most one native frame per cadence slot, strictly before the take's end, within its
/// frame and byte allowance. Frames are stamped on the cadence when they arrive near it, and with
/// their own active time when late, so missed frames never stretch playback.
/// </summary>
public sealed class GifFrameGate(GifTakePlan plan)
{
    private readonly double _interval = 1 / plan.FramesPerSecond;
    private long _bytesUsed;

    public int Count { get; private set; }

    public bool IsClosed { get; private set; }

    public GifFrameDecision Offer(TimeSpan activeTime, long frameBytes)
    {
        if (IsClosed)
        {
            return GifFrameDecision.Reject;
        }

        var t = activeTime.TotalSeconds;
        if (t >= plan.LimitSeconds)
        {
            // A late deadline: finish at the planned end, never past it.
            IsClosed = true;
            return GifFrameDecision.LimitReached(plan.IsPreset ? GifLimitReason.Duration : GifLimitReason.Capacity, plan.Limit);
        }

        var due = Count * _interval;
        if (Count > 0 && (t < due - _interval / 2 || t - LastStamp.TotalSeconds < _interval / 2))
        {
            return GifFrameDecision.Reject;
        }

        if (frameBytes > plan.ByteBudget - _bytesUsed)
        {
            // Hold the last kept frame up to now and stop here.
            IsClosed = true;
            return GifFrameDecision.LimitReached(GifLimitReason.Capacity, activeTime);
        }

        var stamp = Count == 0 ? 0 : t < due + _interval / 2 ? Math.Max(due, LastStamp.TotalSeconds) : t;
        LastStamp = TimeSpan.FromSeconds(stamp);
        _bytesUsed += frameBytes;
        Count++;
        if (Count >= plan.MaxFrames)
        {
            // The last slot is in; the take still ends at its planned time.
            IsClosed = true;
        }

        return GifFrameDecision.Accept(LastStamp);
    }

    public TimeSpan LastStamp { get; private set; }
}

public readonly record struct GifFrameDecision(GifFrameDecisionKind Kind, TimeSpan Time, GifLimitReason Reason)
{
    public static GifFrameDecision Reject => new(GifFrameDecisionKind.Reject, TimeSpan.Zero, default);

    public static GifFrameDecision Accept(TimeSpan stamp) => new(GifFrameDecisionKind.Accept, stamp, default);

    public static GifFrameDecision LimitReached(GifLimitReason reason, TimeSpan boundary) =>
        new(GifFrameDecisionKind.LimitReached, boundary, reason);
}

public enum GifFrameDecisionKind
{
    Reject,
    Accept,
    LimitReached,
}

/// <summary>
/// Turns active frame start times and the frozen stop boundary into GIF delays. Cumulative
/// boundaries are rounded to centiseconds and then differenced, so many short frames add up to
/// the real duration. Frames shorter than the minimum delay are folded into the one before.
/// </summary>
public static class GifFrameTiming
{
    public readonly record struct Frame(int SourceIndex, int DelayCentiseconds);

    public static IReadOnlyList<Frame> Delays(IReadOnlyList<TimeSpan> starts, TimeSpan boundary, int minimumCentiseconds)
    {
        if (starts.Count == 0)
        {
            return [];
        }

        static int Centiseconds(TimeSpan time) => (int)Math.Round(time.TotalMilliseconds / 10, MidpointRounding.AwayFromZero);

        var end = Centiseconds(boundary);
        var kept = new List<(int Index, int Start)> { (0, 0) };
        for (var i = 1; i < starts.Count; i++)
        {
            var start = Centiseconds(starts[i]);
            if (start >= end)
            {
                break;
            }

            if (start - kept[^1].Start >= minimumCentiseconds)
            {
                kept.Add((i, start));
            }
        }

        if (kept.Count > 1 && end - kept[^1].Start < minimumCentiseconds)
        {
            kept.RemoveAt(kept.Count - 1);
        }

        var frames = new List<Frame>(kept.Count);
        for (var i = 0; i < kept.Count; i++)
        {
            var next = i + 1 < kept.Count ? kept[i + 1].Start : end;
            frames.Add(new Frame(kept[i].Index, Math.Max(minimumCentiseconds, next - kept[i].Start)));
        }

        return frames;
    }
}
