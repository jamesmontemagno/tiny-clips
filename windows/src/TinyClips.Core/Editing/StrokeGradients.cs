using TinyClips.Core.Studio;
using Windows.UI;

namespace TinyClips.Core.Editing;

public static class StrokeGradients
{
    public static StrokeGradient? Parse(string? name) => name switch
    {
        "lagoon" => StrokeGradient.Lagoon,
        "berry" => StrokeGradient.Berry,
        "sunrise" => StrokeGradient.Sunrise,
        _ => null,
    };

    public static string Name(this StrokeGradient gradient) => gradient.ToString().ToLowerInvariant();

    public static StudioAnnotationStyle StudioStyle(this StrokeGradient gradient) => gradient switch
    {
        StrokeGradient.Lagoon => StudioAnnotationStyle.Lagoon,
        StrokeGradient.Berry => StudioAnnotationStyle.Berry,
        StrokeGradient.Sunrise => StudioAnnotationStyle.Sunrise,
        _ => throw new ArgumentOutOfRangeException(nameof(gradient)),
    };

    public static StrokeGradient? Preset(this StudioAnnotationStyle style) => style switch
    {
        StudioAnnotationStyle.Lagoon => StrokeGradient.Lagoon,
        StudioAnnotationStyle.Berry => StrokeGradient.Berry,
        StudioAnnotationStyle.Sunrise => StrokeGradient.Sunrise,
        _ => null,
    };

    // Cache the immutable definitions: preview repositions these brushes on every drag sample.
    private static readonly Dictionary<StrokeGradient, AnnotationGradient> Presets = Enum.GetValues<StrokeGradient>()
        .ToDictionary(g => g, g => new AnnotationGradient(StudioAnnotationGeometry.GetStyleColors(g.StudioStyle()).Fill,
            StudioAnnotationGeometry.GetStyleEffect(g.StudioStyle()).GradientEnd!));

    public static AnnotationGradient Expand(this StrokeGradient gradient) => Presets[gradient];

    public static (Color Start, Color End) Stops(this StrokeGradient gradient) => gradient.Expand().Stops();
}
