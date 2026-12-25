namespace TinyClips.Core.Studio;

/// <summary>
/// An annotation the paused editor draws without its fades: <paramref name="AnnotationId"/> in clip
/// <paramref name="ClipId"/>, or in every clip when that is null.
/// </summary>
public readonly record struct StudioUnfadedAnnotation(string? ClipId, string AnnotationId);

/// <summary>An annotation's fade in and fade out (section 6.10, <b>Fades</b>).</summary>
public static class StudioAnnotationFade
{
    /// <summary>The longest fade, in seconds.</summary>
    public const double MaximumSeconds = 3;

    /// <summary>The shortest length the editor's sliders give a fade that is on.</summary>
    public const double MinimumEditorSeconds = 0.1;

    /// <summary>The length a fade switched on in the editor starts with when the canvas has none.</summary>
    public const double DefaultSeconds = 0.5;

    /// <summary>A fade length as it is used: 0 when it is not a finite number, else clamped 0 to 3.</summary>
    public static double Clamp(double seconds) =>
        double.IsFinite(seconds) ? Math.Clamp(seconds, 0, MaximumSeconds) : 0;

    /// <summary>Whether <paramref name="annotation"/> has a fade it draws: one above 0 on any kind but a redaction.</summary>
    public static bool HasFade(StudioAnnotation annotation) =>
        annotation.Kind != StudioAnnotationKinds.Redact && (Clamp(annotation.FadeIn) > 0 || Clamp(annotation.FadeOut) > 0);

    /// <summary>
    /// What the opacity of <paramref name="annotation"/> is multiplied by at source <paramref name="time"/>:
    /// 1 outside its fades and for a redaction, and eased toward 0 at its start and end.
    /// </summary>
    public static double Factor(StudioAnnotation annotation, double time)
    {
        var (fadeIn, fadeOut) = Lengths(annotation);
        if (fadeIn <= 0 && fadeOut <= 0)
        {
            return 1;
        }

        double start = annotation.Start, end = annotation.End;
        var factor = 1.0;
        if (fadeIn > 0 && time < start + fadeIn)
        {
            factor = Math.Min(factor, Ease((time - start) / fadeIn));
        }

        if (fadeOut > 0 && time > end - fadeOut)
        {
            factor = Math.Min(factor, Ease((end - time) / fadeOut));
        }

        return factor;
    }

    /// <summary>
    /// The fade in and fade out of <paramref name="annotation"/> in seconds as they are drawn: clamped,
    /// shrunk together to fit when they add up to more than it lasts, and 0 for a redaction.
    /// </summary>
    public static (double In, double Out) Lengths(StudioAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (annotation.Kind == StudioAnnotationKinds.Redact)
        {
            return (0, 0);
        }

        double fadeIn = Clamp(annotation.FadeIn), fadeOut = Clamp(annotation.FadeOut);
        var duration = annotation.End - annotation.Start;
        if (fadeIn + fadeOut > duration)
        {
            var shrink = duration > 0 ? duration / (fadeIn + fadeOut) : 0;
            fadeIn *= shrink;
            fadeOut *= shrink;
        }

        return (fadeIn, fadeOut);
    }

    /// <summary>A fade length as the editor shows it, such as <c>0.5 s</c>.</summary>
    public static string Text(double seconds) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Clamp(seconds):0.0#} s");

    private static double Ease(double u)
    {
        u = Math.Clamp(u, 0, 1);
        return u * u * (3 - 2 * u);
    }
}
