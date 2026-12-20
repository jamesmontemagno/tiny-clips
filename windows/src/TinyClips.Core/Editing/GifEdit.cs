using System.Globalization;
using TinyClips.Core.Capture;

namespace TinyClips.Core.Editing;

public enum GifFitPriority { SharpText, SmoothMotion }

public readonly record struct GifFitLimit(long Bytes, GifFitPriority Priority)
{
    public static long Parse(string value, bool megabytes, CultureInfo culture)
    {
        const string message = "Enter a positive size in whole bytes using KB or MB.";
        var text = value.Trim();
        var parts = text.Split(culture.NumberFormat.NumberDecimalSeparator, StringSplitOptions.None);
        if (parts.Length > 2 || parts.Length == 2 && parts[1].TrimEnd('0').Length > (megabytes ? 6 : 3) ||
            !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, culture, out var amount) ||
            amount <= 0 || amount > long.MaxValue / (megabytes ? 1_000_000m : 1_000m))
            throw new FormatException(message);

        var bytes = amount * (megabytes ? 1_000_000 : 1_000);
        if (bytes < 1 || decimal.Truncate(bytes) != bytes)
            throw new FormatException(message);
        return (long)bytes;
    }
}

/// <summary>Start and duration on the edited clock, in GIF centiseconds.</summary>
public readonly record struct GifSample(int SourceIndex, long Start, long Duration);

public sealed record GifEdit(GifEditorSource Source, int First, int Last, double Speed, PixelRect? Crop)
{
    public int FinalHoldCentiseconds { get; init; }
    public PixelRect Bounds => Crop ?? new PixelRect(0, 0, Source.Width, Source.Height);
    public bool IsOriginal => First == 0 && Last == Source.Count - 1 && Speed == 1 && Crop is null && FinalHoldCentiseconds == 0;

    public GifSample[] Schedule()
    {
        var rect = Bounds;
        if (First < 0 || Last < First || Last >= Source.Count || !double.IsFinite(Speed) || Speed <= 0 ||
            FinalHoldCentiseconds < 0 ||
            rect.X < 0 || rect.Y < 0 || rect.Width <= 0 || rect.Height <= 0 ||
            rect.X > Source.Width - rect.Width || rect.Y > Source.Height - rect.Height)
            throw new ArgumentException("Check the GIF selection, speed, crop and final frame hold.");

        var result = new GifSample[Last - First + 1];
        decimal end = 0;
        long start = 0;
        for (var i = First; i <= Last; i++)
        {
            var next = i + 1 == Source.Count ? Source.Duration : Source.Starts[i + 1];
            var ticks = (next - Source.Starts[i]).Ticks;
            end += Math.Max(2m, ticks / (100_000m * (decimal)Speed));
            var boundary = (long)decimal.Round(end, 0, MidpointRounding.AwayFromZero);
            var hold = i == Last ? FinalHoldCentiseconds : 0;
            result[i - First] = new GifSample(i, start, boundary - start + hold);
            start = boundary;
        }
        return result;
    }

    public static int AtTime(IReadOnlyList<GifSample> samples, long time)
    {
        var low = 0;
        var high = samples.Count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (samples[mid].Start <= time) low = mid;
            else high = mid - 1;
        }
        return low;
    }

    internal IEnumerable<GifCandidate> Candidates(IReadOnlyList<GifSample> merged, GifFitPriority priority)
    {
        var sizes = new[] { 100, 80, 60 }.Select(percent =>
            (Width: Math.Max(1, Bounds.Width * percent / 100),
             Height: Math.Max(1, Bounds.Height * percent / 100))).Distinct().ToArray();
        var schedules = new List<GifSample[]>();
        foreach (var rate in new[] { 0, 12, 8 })
        {
            var samples = SplitLongHolds(Thin(merged, rate));
            if (!schedules.Any(s => s.SequenceEqual(samples))) schedules.Add(samples);
        }

        if (priority == GifFitPriority.SharpText)
        {
            foreach (var size in sizes)
                foreach (var schedule in schedules)
                    yield return new GifCandidate(size.Width, size.Height, schedule);
        }
        else
        {
            foreach (var schedule in schedules)
                foreach (var size in sizes)
                    yield return new GifCandidate(size.Width, size.Height, schedule);
        }
    }

    private static IEnumerable<GifSample> Thin(IReadOnlyList<GifSample> samples, int rate)
    {
        var previous = samples[0];
        for (var i = 1; i < samples.Count; i++)
        {
            var sample = samples[i];
            // Never skip the last state or the start of a pause. No synthesized motion samples.
            if (rate != 0 && i < samples.Count - 1 && sample.Duration * rate < 100 &&
                previous.Start * rate / 100 == sample.Start * rate / 100)
                continue;

            yield return previous with { Duration = sample.Start - previous.Start };
            previous = sample;
        }
        yield return previous;
    }

    internal static GifSample[] SplitLongHolds(IEnumerable<GifSample> samples)
    {
        var result = new List<GifSample>();
        foreach (var sample in samples)
        {
            var remaining = sample.Duration;
            while (remaining > 0)
            {
                var length = remaining == ushort.MaxValue + 1L ? ushort.MaxValue - 1 : Math.Min(remaining, ushort.MaxValue);
                result.Add(new GifSample(sample.SourceIndex, sample.Start + sample.Duration - remaining, length));
                remaining -= length;
            }
        }
        return result.ToArray();
    }
}

internal sealed record GifCandidate(int Width, int Height, GifSample[] Samples);
