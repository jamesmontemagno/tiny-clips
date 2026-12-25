using System.Runtime.CompilerServices;

namespace TinyClips.Core.Studio;

/// <summary>The pointer Studio draws at one instant, in source pixels of the screen recording (section 6.11).</summary>
public readonly record struct StudioPointerState(double X, double Y, string Shape, double Opacity)
{
    public double BounceScale { get; init; } = 1;
}

/// <summary>
/// Where and how Studio draws the pointer of a recording made without it, following section 6.11
/// of the format. The samples and clicks of an events file are sorted once and kept with it, so a
/// frame costs a few binary searches and the samples within the smoothing window.
/// </summary>
public static class StudioPointer
{
    /// <summary>The half-width, in seconds, of the smoothing window at full smoothing.</summary>
    public const double MostSmoothing = 0.3;

    /// <summary>Seconds over which an idle pointer fades.</summary>
    public const double Fade = 0.25;

    /// <summary>The size multiplier range of the pointer: 25% to 1000%.</summary>
    public const double SmallestSize = 0.25;
    public const double LargestSize = 10;
    public const double LeastIdleDelay = 0.5;
    public const double MostIdleDelay = 10;

    private static readonly ConditionalWeakTable<StudioEvents, Track> Tracks = new();

    /// <summary>True when the screen video of <paramref name="events"/> was recorded without the pointer, so Studio draws it.</summary>
    public static bool IsDrawnByStudio(StudioEvents? events) => events?.Capture.CursorInVideo == false;

    /// <summary>
    /// True when the pointer could be drawn at all: the recording left it out, the project shows
    /// it, and there are samples.
    /// </summary>
    public static bool IsActive(StudioProject project, StudioEvents? events)
    {
        ArgumentNullException.ThrowIfNull(project);
        return IsDrawnByStudio(events) && project.Overlays.Cursor.Enabled && events!.Cursor.Length > 0;
    }

    /// <summary>The pointer at source time <paramref name="time"/>, or false when none is drawn.</summary>
    public static bool TryGetState(StudioProject project, StudioEvents? events, double time, out StudioPointerState state)
    {
        ArgumentNullException.ThrowIfNull(project);
        state = default;
        if (!IsDrawnByStudio(events))
        {
            return false;
        }

        var overlay = project.Overlays.Cursor;
        if (!overlay.Enabled)
        {
            return false;
        }

        var track = Tracks.GetValue(events!, static e => new Track(e));
        if (track.Count == 0)
        {
            return false;
        }

        var current = track.StepIndex(time);
        var shape = track.Shapes[current];
        if (track.Hidden[current] || shape is null || !track.ShapeIds.Contains(shape))
        {
            return false;
        }

        var h = MostSmoothing * Math.Clamp(overlay.Smoothing, 0, 1);
        var (x, y) = track.Pinned(time, h);
        var opacity = track.IdleOpacity(time, h, overlay);
        if (!(opacity > 0))
        {
            return false;
        }

        state = new StudioPointerState(x, y, shape, opacity)
        {
            BounceScale = overlay.ClickBounce ? track.Bounce(time, overlay.ClickBounceStyle, overlay.ResolvedClickBounceAmount) : 1,
        };
        return true;
    }

    /// <summary>The image a sample's shape id names, or null.</summary>
    public static StudioCursorShape? FindShape(StudioEvents events, string id)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.CursorShapes is not { } shapes)
        {
            return null;
        }

        foreach (var shape in shapes)
        {
            if (shape is not null && string.Equals(shape.Id, id, StringComparison.Ordinal))
            {
                return shape;
            }
        }

        return null;
    }

    internal static double TriangleCdf(double u)
    {
        if (u <= -1)
        {
            return 0;
        }

        if (u <= 0)
        {
            return (u + 1) * (u + 1) / 2;
        }

        if (u < 1)
        {
            return 1 - ((1 - u) * (1 - u) / 2);
        }

        return 1;
    }

    private static double Ease(double value) => value * value * (3 - (2 * value));

    private sealed class Track
    {
        private readonly double[] _times;
        private readonly double[] _xs;
        private readonly double[] _ys;
        private readonly double[] _clickTimes;
        private readonly double[] _clickXs;
        private readonly double[] _clickYs;

        // Every sample and click time, sorted: the moments the pointer was active.
        private readonly double[] _activity;

        public Track(StudioEvents events)
        {
            var samples = events.Cursor.Where(sample => sample is not null).OrderBy(sample => sample.T).ToArray();
            Count = samples.Length;
            _times = samples.Select(sample => sample.T).ToArray();
            _xs = samples.Select(sample => sample.X).ToArray();
            _ys = samples.Select(sample => sample.Y).ToArray();
            Shapes = samples.Select(sample => sample.Shape).ToArray();
            Hidden = samples.Select(sample => sample.Hidden == true).ToArray();

            var clicks = events.Clicks.Where(click => click is not null).OrderBy(click => click.T).ToArray();
            _clickTimes = clicks.Select(click => click.T).ToArray();
            _clickXs = clicks.Select(click => click.X).ToArray();
            _clickYs = clicks.Select(click => click.Y).ToArray();

            _activity = [.. _times, .. _clickTimes];
            Array.Sort(_activity);

            ShapeIds = new HashSet<string>(
                (events.CursorShapes ?? []).Where(shape => shape is not null).Select(shape => shape.Id),
                StringComparer.Ordinal);
        }

        public int Count { get; }

        public string?[] Shapes { get; }

        public bool[] Hidden { get; }

        public HashSet<string> ShapeIds { get; }

        /// <summary>The last sample at or before <paramref name="time"/>, or the first sample.</summary>
        public int StepIndex(double time) => Math.Max(0, LastAtOrBefore(_times, time));

        public (double X, double Y) Pinned(double time, double h)
        {
            var (x, y) = Smoothed(time, h);
            if (h <= 0)
            {
                return (x, y);
            }

            // Only a click closer than h can pull the pointer.
            var first = FirstAfter(_clickTimes, time - h);
            for (var index = Math.Max(0, first - 1); index < _clickTimes.Length; index++)
            {
                var tc = _clickTimes[index];
                if (tc - time > h)
                {
                    break;
                }

                var r = h;
                if (index > 0)
                {
                    r = Math.Min(r, (tc - _clickTimes[index - 1]) / 2);
                }

                if (index + 1 < _clickTimes.Length)
                {
                    r = Math.Min(r, (_clickTimes[index + 1] - tc) / 2);
                }

                if (r <= 0)
                {
                    continue;
                }

                var d = Math.Abs(time - tc);
                if (!(d < r))
                {
                    continue;
                }

                var (sx, sy) = Smoothed(tc, h);
                var w = Ease(1 - (d / r));
                x += w * (_clickXs[index] - sx);
                y += w * (_clickYs[index] - sy);
            }

            return (x, y);
        }

        // Take the strongest overlapping pulse. A double click must not compound the scale.
        public double Bounce(double time, StudioClickBounceStyle style, double amount)
        {
            if (style == StudioClickBounceStyle.Spring)
            {
                return 1 + (amount * Spring(time));
            }

            var pulse = 0.0;
            for (var i = FirstAfter(_clickTimes, time - 0.3); i < _clickTimes.Length && _clickTimes[i] <= time; i++)
            {
                var elapsed = time - _clickTimes[i];
                pulse = Math.Max(pulse, elapsed < 0.1 ? elapsed / 0.1 : (0.3 - elapsed) / 0.2);
            }

            var eased = Ease(pulse);
            return style == StudioClickBounceStyle.Press ? 1 - (amount * eased) : 1 + (amount * eased);
        }

        // A damped swing that overshoots, dips a little under rest, and settles. The click that moves the pointer most counts.
        private double Spring(double time)
        {
            var strongest = 0.0;
            for (var i = FirstAfter(_clickTimes, time - 0.6); i < _clickTimes.Length && _clickTimes[i] <= time; i++)
            {
                var elapsed = time - _clickTimes[i];
                var swing = elapsed < 0.08
                    ? Ease(elapsed / 0.08)
                    : Math.Exp(-7 * (elapsed - 0.08)) * Math.Cos(2 * Math.PI * 2.5 * (elapsed - 0.08));
                if (Math.Abs(swing) > Math.Abs(strongest))
                {
                    strongest = swing;
                }
            }

            return strongest;
        }

        public double IdleOpacity(double time, double h, StudioCursorOverlay overlay)
        {
            if (!overlay.HideWhenIdle)
            {
                return 1;
            }

            var idle = Math.Clamp(overlay.IdleDelay, LeastIdleDelay, MostIdleDelay);
            var distance = double.PositiveInfinity;

            // The first activity whose window opens after the time, and the one before it, are
            // the nearest windows on either side.
            var next = FirstWhere(_activity, a => a - h > time);
            if (next < _activity.Length)
            {
                distance = Math.Min(distance, Gap(_activity[next], time, h, idle));
            }

            if (next > 0)
            {
                distance = Math.Min(distance, Gap(_activity[next - 1], time, h, idle));
            }

            return 1 - Math.Clamp(distance / Fade, 0, 1);
        }

        private static double Gap(double a, double time, double h, double idle)
        {
            var lo = a - h;
            var hi = a + h + idle;
            if (time < lo)
            {
                return lo - time;
            }

            return time > hi ? time - hi : 0;
        }

        private (double X, double Y) Smoothed(double time, double h)
        {
            if (h <= 0)
            {
                var step = StepIndex(time);
                return (_xs[step], _ys[step]);
            }

            // A sample whose interval ends at or before time - h, or starts at or after time + h,
            // weighs nothing; the rest lie between the sample holding time - h and the last one
            // starting before time + h.
            var from = Math.Max(0, LastAtOrBefore(_times, time - h));
            var to = Math.Max(from, FirstWhere(_times, t => t >= time + h) - 1);
            to = Math.Min(to, Count - 1);
            double x = 0;
            double y = 0;
            for (var index = from; index <= to; index++)
            {
                var lo = index == 0 ? 0 : TriangleCdf((_times[index] - time) / h);
                var hi = index == Count - 1 ? 1 : TriangleCdf((_times[index + 1] - time) / h);
                var weight = hi - lo;
                x += _xs[index] * weight;
                y += _ys[index] * weight;
            }

            return (x, y);
        }

        private static int LastAtOrBefore(double[] values, double time) => FirstAfter(values, time) - 1;

        private static int FirstAfter(double[] values, double time) => FirstWhere(values, value => value > time);

        // The first index whose value meets a predicate that is false and then true along the array.
        private static int FirstWhere(double[] values, Func<double, bool> predicate)
        {
            var lo = 0;
            var hi = values.Length;
            while (lo < hi)
            {
                var mid = lo + ((hi - lo) / 2);
                if (predicate(values[mid]))
                {
                    hi = mid;
                }
                else
                {
                    lo = mid + 1;
                }
            }

            return lo;
        }
    }
}
