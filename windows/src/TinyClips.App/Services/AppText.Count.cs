namespace TinyClips.App;

internal static partial class AppText
{
    public static string Count(string key, double number) =>
        Format(key + CountForm(Language, number), number);

    // CLDR cardinal rules for the supported locales. The recording limit can be fractional.
    internal static string CountForm(string language, double number)
    {
        var primary = language.Split('-')[0].ToLowerInvariant();
        var n = Math.Abs(number);
        if (primary is "ja" or "ko" or "zh") return "Other";
        if (primary is "fr" or "pt" && n < 2 || n == 1) return "One";
        if (primary is "fr" or "pt" or "es" or "it" && n > 0 && n % 1_000_000 == 0) return "Many";
        return "Other";
    }
}
