namespace TinyClips.Core.Studio.Rendering;

public enum StudioClickPrimitiveKind
{
    Ring,
    Disc,
    Line,
    Chip,
}

/// <summary>
/// One thing a click effect draws, in canvas pixels, in the click's color. A ring is stroked, a
/// disc is filled, a line is stroked with round caps, and a chip is a filled rectangle turned
/// clockwise on the screen around its center and tinted by turning the click color's hue.
/// Which fields a kind uses is in the factory for it.
/// </summary>
public readonly record struct StudioClickPrimitive(
    StudioClickPrimitiveKind Kind,
    double X,
    double Y,
    double X2,
    double Y2,
    double Radius,
    double StrokeWidth,
    double Width,
    double Height,
    double Rotation,
    double HueDegrees,
    double Alpha)
{
    /// <summary>A circle of <paramref name="radius"/> around the center, stroked.</summary>
    public static StudioClickPrimitive CreateRing(double x, double y, double radius, double strokeWidth, double alpha) =>
        new(StudioClickPrimitiveKind.Ring, x, y, 0, 0, radius, strokeWidth, 0, 0, 0, 0, alpha);

    /// <summary>A filled circle.</summary>
    public static StudioClickPrimitive CreateDisc(double x, double y, double radius, double alpha) =>
        new(StudioClickPrimitiveKind.Disc, x, y, 0, 0, radius, 0, 0, 0, 0, 0, alpha);

    public static StudioClickPrimitive CreateLine(double x1, double y1, double x2, double y2, double strokeWidth, double alpha) =>
        new(StudioClickPrimitiveKind.Line, x1, y1, x2, y2, 0, strokeWidth, 0, 0, 0, 0, alpha);

    /// <summary>A filled rectangle centered at the point, turned clockwise by <paramref name="rotation"/> radians (y points down).</summary>
    public static StudioClickPrimitive CreateChip(double x, double y, double width, double height, double rotation, double alpha, double hueDegrees) =>
        new(StudioClickPrimitiveKind.Chip, x, y, 0, 0, 0, 0, width, height, rotation, hueDegrees, alpha);

    /// <summary>The box this primitive can touch, with a pixel to spare for the antialiased edge.</summary>
    public void GetReach(out double left, out double top, out double right, out double bottom)
    {
        double reachX, reachY;
        switch (Kind)
        {
            case StudioClickPrimitiveKind.Ring:
                reachX = reachY = Radius + (StrokeWidth / 2) + 1;
                left = X - reachX;
                top = Y - reachY;
                right = X + reachX;
                bottom = Y + reachY;
                return;
            case StudioClickPrimitiveKind.Disc:
                reachX = reachY = Radius + 1;
                left = X - reachX;
                top = Y - reachY;
                right = X + reachX;
                bottom = Y + reachY;
                return;
            case StudioClickPrimitiveKind.Line:
                var half = (StrokeWidth / 2) + 1;
                left = Math.Min(X, X2) - half;
                top = Math.Min(Y, Y2) - half;
                right = Math.Max(X, X2) + half;
                bottom = Math.Max(Y, Y2) + half;
                return;
            default:
                // A turned rectangle never reaches further than half its diagonal.
                reachX = reachY = (Math.Sqrt((Width * Width) + (Height * Height)) / 2) + 1;
                left = X - reachX;
                top = Y - reachY;
                right = X + reachX;
                bottom = Y + reachY;
                return;
        }
    }
}

/// <summary>
/// What each style of click draws (section 6.7 of the project format). One function of the
/// click's size and age gives the primitives, so the video, the style sample and the style
/// picker's thumbnails cannot disagree.
/// </summary>
public static class StudioClickEffects
{
    public const int ConfettiPieces = 14;

    private const double MinimumAlpha = 1e-12;

    /// <summary>How far through a click each style's thumbnail and sample is drawn: where the style is easiest to tell from the others.</summary>
    public static double GetPreviewProgress(StudioClickStyle style) => style switch
    {
        StudioClickStyle.Ripple => 0.5,
        StudioClickStyle.Pulse => 0.3,
        StudioClickStyle.Target => 0.35,
        StudioClickStyle.Burst => 0.4,
        StudioClickStyle.Confetti => 0.45,
        _ => 0.3,
    };

    /// <summary>Whether the style strokes lines or rings, so that the stroke width matters. A pulse is a disc and confetti is chips.</summary>
    public static bool UsesStrokeWidth(StudioClickStyle style) => style is not (StudioClickStyle.Pulse or StudioClickStyle.Confetti);

    /// <summary>
    /// Adds what a click of <paramref name="style"/> draws <paramref name="progress"/> (0 to 1) of
    /// the way through its duration, centered at the point, to <paramref name="primitives"/>.
    /// </summary>
    /// <param name="diameter">The click's size in canvas pixels.</param>
    /// <param name="strokeWidth">The click's stroke width in canvas pixels.</param>
    /// <param name="opacity">The click's opacity, 0 to 1.</param>
    /// <param name="clickTimeSeconds">When the click happened, which confetti takes its pieces from.</param>
    public static void Append(
        List<StudioClickPrimitive> primitives,
        StudioClickStyle style,
        double centerX,
        double centerY,
        double diameter,
        double strokeWidth,
        double opacity,
        double progress,
        double clickTimeSeconds)
    {
        ArgumentNullException.ThrowIfNull(primitives);
        var d = Math.Max(0, diameter);
        var s = Math.Max(0, strokeWidth);
        var a = Math.Clamp(opacity, 0, 1);
        var p = Math.Clamp(progress, 0, 1);
        switch (style)
        {
            case StudioClickStyle.Ripple:
                for (var i = 0; i < 3; i++)
                {
                    var q = (p - (0.2 * i)) / 0.6;
                    if (q >= 0 && q <= 1)
                    {
                        Add(primitives, StudioClickPrimitive.CreateRing(
                            centerX,
                            centerY,
                            d * (0.15 + (0.7 * EaseOut(q))),
                            s * (1 - (0.5 * q)),
                            (1 - q) * a * (1 - (0.25 * i))));
                    }
                }

                break;
            case StudioClickStyle.Pulse:
                Add(primitives, StudioClickPrimitive.CreateDisc(
                    centerX,
                    centerY,
                    d * 0.5 * (0.4 + (0.8 * EaseOut(p))),
                    (1 - p) * a * 0.55));
                break;
            case StudioClickStyle.Target:
                var radius = d * 0.5 * (1.5 - (0.9 * EaseOut(p)));
                var targetAlpha = (1 - (p * p)) * a;
                Add(primitives, StudioClickPrimitive.CreateRing(centerX, centerY, radius, s, targetAlpha));
                for (var i = 0; i < 4; i++)
                {
                    var angle = i * Math.PI / 2;
                    AddSpoke(primitives, centerX, centerY, angle, radius + s, radius + s + (d * 0.16), s, targetAlpha);
                }

                Add(primitives, StudioClickPrimitive.CreateDisc(
                    centerX,
                    centerY,
                    Math.Max(s * 1.25, d * 0.05),
                    a * Math.Min(1, 4 * p) * (1 - p)));
                break;
            case StudioClickStyle.Burst:
                var rayStart = d * 0.5 * (0.3 + (0.9 * EaseOut(p)));
                var rayEnd = rayStart + (d * 0.28 * (1 - p));
                for (var i = 0; i < 8; i++)
                {
                    AddSpoke(primitives, centerX, centerY, i * Math.PI / 4, rayStart, rayEnd, s, (1 - p) * a);
                }

                break;
            case StudioClickStyle.Confetti:
                AppendConfetti(primitives, centerX, centerY, d, a, p, clickTimeSeconds);
                break;
            default:
                Add(primitives, StudioClickPrimitive.CreateRing(
                    centerX,
                    centerY,
                    (d / 2) + (d * 0.58 * p),
                    s,
                    (1 - p) * a));
                break;
        }
    }

    private static void AppendConfetti(List<StudioClickPrimitive> primitives, double centerX, double centerY, double d, double a, double p, double clickTimeSeconds)
    {
        var seed = ConfettiSeed(clickTimeSeconds);
        var e = EaseOut(p);
        var alpha = (1 - (p * p)) * a;
        for (var j = 0; j < ConfettiPieces; j++)
        {
            var angle = 2 * Math.PI * (j + Random(seed, j, 0)) / ConfettiPieces;
            var distance = d * (0.5 + (0.9 * Random(seed, j, 1)));
            var side = d * 0.14 * (0.7 + (0.9 * Random(seed, j, 2)));
            var rotation = 2 * Math.PI * Random(seed, j, 3);
            var spin = ((Random(seed, j, 4) * 2) - 1) * 10;
            Add(primitives, StudioClickPrimitive.CreateChip(
                centerX + (Math.Cos(angle) * distance * e),
                centerY + (Math.Sin(angle) * distance * e) + (d * 0.8 * p * p),
                side,
                side * 0.5,
                rotation + (spin * p),
                alpha,
                (j % 6) * 60));
        }
    }

    private static void AddSpoke(List<StudioClickPrimitive> primitives, double centerX, double centerY, double angle, double from, double to, double strokeWidth, double alpha)
    {
        var dx = Math.Cos(angle);
        var dy = Math.Sin(angle);
        Add(primitives, StudioClickPrimitive.CreateLine(
            centerX + (dx * from),
            centerY + (dy * from),
            centerX + (dx * to),
            centerY + (dy * to),
            strokeWidth,
            alpha));
    }

    /// <summary>Adds the primitive unless it draws nothing: too faint, not a number, or a stroke without width.</summary>
    private static void Add(List<StudioClickPrimitive> primitives, StudioClickPrimitive primitive)
    {
        var isStroke = primitive.Kind is StudioClickPrimitiveKind.Ring or StudioClickPrimitiveKind.Line;
        var isFinite = double.IsFinite(primitive.X) && double.IsFinite(primitive.Y) && double.IsFinite(primitive.X2) && double.IsFinite(primitive.Y2)
            && double.IsFinite(primitive.Radius) && double.IsFinite(primitive.StrokeWidth) && double.IsFinite(primitive.Width)
            && double.IsFinite(primitive.Height) && double.IsFinite(primitive.Rotation) && double.IsFinite(primitive.HueDegrees);
        if (isFinite && primitive.Alpha > MinimumAlpha && (!isStroke || primitive.StrokeWidth > 0))
        {
            primitives.Add(primitive);
        }
    }

    // Multiplied out rather than a power, so that every platform gets the same bits.
    private static double EaseOut(double x)
    {
        var rest = 1 - x;
        return 1 - (rest * rest * rest);
    }

    /// <summary>The seed of a click's confetti: its time in whole milliseconds, rounded half away from zero, from 0 up.</summary>
    public static uint ConfettiSeed(double clickTimeSeconds)
    {
        var milliseconds = Math.Round(clickTimeSeconds * 1000, MidpointRounding.AwayFromZero);
        return !(milliseconds > 0) ? 0 : milliseconds >= uint.MaxValue ? uint.MaxValue : (uint)milliseconds;
    }

    /// <summary>The lowbias32 integer hash.</summary>
    public static uint Hash(uint value)
    {
        unchecked
        {
            value ^= value >> 16;
            value *= 0x7feb352d;
            value ^= value >> 15;
            value *= 0x846ca68b;
            value ^= value >> 16;
            return value;
        }
    }

    /// <summary>The <paramref name="slot"/>th number, in [0, 1), for confetti piece <paramref name="piece"/> of a click with <paramref name="seed"/>.</summary>
    public static double Random(uint seed, int piece, int slot)
    {
        unchecked
        {
            var mix = (uint)((piece * 8) + slot + 1) * 0x9E3779B9;
            return Hash(seed ^ mix) / 4294967296.0;
        }
    }

    /// <summary>
    /// <paramref name="red"/>, <paramref name="green"/> and <paramref name="blue"/> (0 to 1) with
    /// their hue turned by <paramref name="degrees"/> and their saturation and value kept. A grey
    /// has no hue and stays as it is.
    /// </summary>
    public static (double Red, double Green, double Blue) RotateHue(double red, double green, double blue, double degrees)
    {
        var max = Math.Max(red, Math.Max(green, blue));
        var delta = max - Math.Min(red, Math.Min(green, blue));
        if (!(delta > 1e-9) || !double.IsFinite(degrees))
        {
            return (red, green, blue);
        }

        double hue;
        if (max == red)
        {
            hue = ((green - blue) / delta) % 6;
        }
        else if (max == green)
        {
            hue = ((blue - red) / delta) + 2;
        }
        else
        {
            hue = ((red - green) / delta) + 4;
        }

        hue = ((hue * 60) + degrees) % 360;
        if (hue < 0)
        {
            hue += 360;
        }

        var chroma = delta;
        var sector = hue / 60;
        var second = chroma * (1 - Math.Abs((sector % 2) - 1));
        var floor = max - chroma;
        var (r, g, b) = (int)sector switch
        {
            0 => (chroma, second, 0.0),
            1 => (second, chroma, 0.0),
            2 => (0.0, chroma, second),
            3 => (0.0, second, chroma),
            4 => (second, 0.0, chroma),
            _ => (chroma, 0.0, second),
        };
        return (r + floor, g + floor, b + floor);
    }

    /// <summary>The same turn of hue on a color of 0 to 255 bytes, each rounded half away from zero.</summary>
    public static (byte Red, byte Green, byte Blue) RotateHue(byte red, byte green, byte blue, double degrees)
    {
        var (r, g, b) = RotateHue(red / 255.0, green / 255.0, blue / 255.0, degrees);
        return (ToByte(r), ToByte(g), ToByte(b));

        static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value * 255, MidpointRounding.AwayFromZero), 0, 255);
    }
}
