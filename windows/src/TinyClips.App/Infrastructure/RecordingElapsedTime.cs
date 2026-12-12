namespace TinyClips.App.Infrastructure;

internal static class RecordingElapsedTime
{
    public static string Format(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        var totalMinutes = elapsed.Ticks / TimeSpan.TicksPerMinute;
        return $"{totalMinutes:00}:{elapsed.Seconds:00}";
    }
}
