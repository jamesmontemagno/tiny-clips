global using Color = TinyClips.Core.Editing.InkColor;
global using Point = TinyClips.Core.Editing.PointD;
global using Rect = TinyClips.Core.Editing.RectD;
global using Size = TinyClips.Core.Editing.SizeD;

namespace TinyClips.Core.Editing;

public readonly record struct SizeD(double Width, double Height);

public record struct InkColor(byte A, byte R, byte G, byte B)
{
    public static InkColor FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
    public static InkColor Black => new(255, 0, 0, 0);
    public static InkColor White => new(255, 255, 255, 255);
}

public sealed record AnnotationGradient(InkColor Start, InkColor End, double? Angle = null)
{
    public static AnnotationGradient For(StrokeGradient preset) => preset switch
    {
        StrokeGradient.Lagoon => new(new(255, 53, 71, 212), new(255, 0, 121, 104)),
        StrokeGradient.Berry => new(new(255, 96, 39, 185), new(255, 197, 29, 99)),
        StrokeGradient.Sunrise => new(new(255, 255, 137, 110), new(255, 255, 223, 84)),
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };
}
