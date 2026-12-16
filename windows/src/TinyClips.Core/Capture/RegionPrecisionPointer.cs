namespace TinyClips.Core.Capture;

/// <summary>
/// Slows the real mouse pointer while a precision modifier is held in the region picker. Each
/// physical move is scaled down and accumulated with sub-pixel precision, and the caller warps
/// the cursor to <see cref="Next"/>'s result. The warp's own move event reports no movement, so
/// it is not scaled a second time.
/// </summary>
public sealed class RegionPrecisionPointer
{
    public const double DefaultFactor = 0.125;

    /// <summary>
    /// How far past the halfway point the slowed position must go before the cursor changes
    /// pixel, so hand tremor near a pixel boundary does not flip it back and forth.
    /// </summary>
    private const double Hysteresis = 0.25;

    private readonly double _factor;
    private (double X, double Y)? _position;
    private (int X, int Y) _lastWarp;

    public RegionPrecisionPointer(double factor = DefaultFactor)
    {
        if (!double.IsFinite(factor) || factor <= 0 || factor > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(factor), "The factor must be in (0, 1].");
        }

        _factor = factor;
    }

    public bool IsActive => _position is not null;

    /// <summary>
    /// Takes the cursor's current screen position and returns where the cursor should be, or
    /// null when it is already there. The first call after <see cref="Reset"/> starts at the cursor.
    /// </summary>
    public (int X, int Y)? Next(int cursorX, int cursorY)
    {
        if (_position is not { } position)
        {
            _position = (cursorX, cursorY);
            _lastWarp = (cursorX, cursorY);
            return null;
        }

        var deltaX = cursorX - _lastWarp.X;
        var deltaY = cursorY - _lastWarp.Y;
        position = (position.X + (deltaX * _factor), position.Y + (deltaY * _factor));
        _position = position;
        var target = (Settle(position.X, _lastWarp.X), Settle(position.Y, _lastWarp.Y));
        _lastWarp = target;
        return target == (cursorX, cursorY) ? null : target;
    }

    /// <summary>Re-bases after the cursor was moved deliberately, for example by an arrow nudge.</summary>
    public void Rebase(int cursorX, int cursorY)
    {
        if (_position is not null)
        {
            _position = (cursorX, cursorY);
            _lastWarp = (cursorX, cursorY);
        }
    }

    public void Reset() => _position = null;

    private static int Settle(double position, int current) =>
        Math.Abs(position - current) >= 0.5 + Hysteresis
            ? (int)Math.Round(position, MidpointRounding.AwayFromZero)
            : current;
}
