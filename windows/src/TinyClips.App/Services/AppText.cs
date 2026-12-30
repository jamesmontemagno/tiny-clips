using Microsoft.Windows.ApplicationModel.Resources;
using System.Diagnostics;
using System.Globalization;

namespace TinyClips.App;

internal static partial class AppText
{
    private static readonly ResourceLoader Loader = new();
    private static readonly ResourceManager Manager = new();
    private static readonly ResourceMap Strings = Manager.MainResourceMap.GetSubtree("Resources");

    // Use the language MRT actually matched, including System and regional fallback.
    private static readonly string Language = Strings.GetValue("GeneralSystem").QualifierValues["Language"];

    public static string Get(string key)
    {
        var path = key.Replace('.', '/');
        var value = Loader.GetString(path);
        if (!string.IsNullOrWhiteSpace(value)) return value;

        Trace.TraceWarning($"Missing interface resource: {key} ({Language}). Trying English.");
        var english = Manager.CreateResourceContext();
        english.QualifierValues["Language"] = "en-US";
        var fallback = Strings.TryGetValue(path, english)?.ValueAsString;
        return !string.IsNullOrWhiteSpace(fallback) ? fallback
            : throw new InvalidOperationException($"Missing English interface resource: {key}");
    }

    public static string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    // The source XAML used for search contains x:Uid, not the localized
    // properties. Descriptions are optional, and can also be UI elements.
    public static string? FindProperty(string uid, string property) =>
        Strings.TryGetValue($"{uid}/{property}")?.ValueAsString;
}
