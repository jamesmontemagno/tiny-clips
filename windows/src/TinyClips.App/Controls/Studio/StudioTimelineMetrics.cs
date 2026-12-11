namespace TinyClips.App.Controls.Studio;

/// <summary>
/// How the Studio timeline lays time out along a bar. The trim bar and the zoom lane above it both
/// use it, so a zoom's edges sit over the same times as the trim handles and the playhead.
/// </summary>
internal static class StudioTimelineMetrics
{
    /// <summary>
    /// The room at each end of a bar that is not part of the recording. It is the width of a trim
    /// handle, which sits there when nothing is trimmed.
    /// </summary>
    public const double EdgeInset = 12;

    // A recording without a length still needs something to divide by.
    private const double ShortestDuration = 0.0001;

    /// <summary>The width between the two insets, which is the whole recording.</summary>
    public static double GetUsableWidth(double barWidth) => Math.Max(1, barWidth - (EdgeInset * 2));

    public static double GetX(double sourceTime, double duration, double barWidth) =>
        GetX(Math.Clamp(sourceTime, 0, Math.Max(0, duration)), new StudioTimeWindow(0, Math.Max(duration, ShortestDuration), duration), barWidth);

    // Keep offscreen times outside the track: clamping would create phantom handles at the edges.
    public static double GetX(double time, StudioTimeWindow window, double barWidth) =>
        EdgeInset + window.Fraction(time) * GetUsableWidth(barWidth);

    public static double GetTime(double x, StudioTimeWindow window, double barWidth) =>
        window.Time((x - EdgeInset) / GetUsableWidth(barWidth));

    // Keep the ends of long blocks beyond the clip, without creating hour-wide controls or paths.
    public static double BlockEdge(double x, double width) => Math.Clamp(x, -48, width + 48);
}
