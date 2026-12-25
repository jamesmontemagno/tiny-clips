using System.Globalization;

namespace TinyClips.Core.Studio;

/// <summary>
/// The stops of the pointer size slider: 25% to 200% in steps of 5%, then up to 1000% in steps of
/// 25%. Fine control where the pointer is usually set and a short way to the huge sizes, with 100%
/// one stop of its own. The size a project stores is any number in range; the slider shows the
/// nearest stop.
/// </summary>
public static class StudioPointerSizeScale
{
    private const int FirstPercent = 25;
    private const int FineStepPercent = 5;
    private const int FineLastPercent = 200;
    private const int CoarseStepPercent = 25;
    private const int LastPercent = 1000;

    private const int FineLastPosition = (FineLastPercent - FirstPercent) / FineStepPercent;

    /// <summary>The position of the last stop. The first is 0.</summary>
    public const int LastPosition = FineLastPosition + ((LastPercent - FineLastPercent) / CoarseStepPercent);

    /// <summary>The position of 100%.</summary>
    public const int DefaultPosition = (100 - FirstPercent) / FineStepPercent;

    /// <summary>The size at a stop, as a multiplier. Positions out of range give the first or last.</summary>
    public static double FromPosition(double position)
    {
        var stop = (int)Math.Round(Math.Clamp(double.IsFinite(position) ? position : DefaultPosition, 0, LastPosition), MidpointRounding.AwayFromZero);
        var percent = stop <= FineLastPosition
            ? FirstPercent + (stop * FineStepPercent)
            : FineLastPercent + ((stop - FineLastPosition) * CoarseStepPercent);
        return percent / 100.0;
    }

    /// <summary>The stop nearest a size. A size out of range gives the first or last stop.</summary>
    public static int ToPosition(double size)
    {
        var percent = Math.Clamp(double.IsFinite(size) ? size * 100 : 100, FirstPercent, LastPercent);
        return percent <= FineLastPercent
            ? (int)Math.Round((percent - FirstPercent) / FineStepPercent, MidpointRounding.AwayFromZero)
            : FineLastPosition + (int)Math.Round((percent - FineLastPercent) / CoarseStepPercent, MidpointRounding.AwayFromZero);
    }

    /// <summary>For example "100%", or "137.5%" for a size no stop has. A size out of range is shown clamped, as it is drawn.</summary>
    public static string Format(double size, IFormatProvider? provider = null)
    {
        var clamped = Math.Clamp(double.IsFinite(size) ? size : 1, StudioPointer.SmallestSize, StudioPointer.LargestSize);
        return Math.Round(clamped * 100, 1).ToString("0.#", provider ?? CultureInfo.CurrentCulture) + "%";
    }
}
