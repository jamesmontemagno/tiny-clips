using System.Globalization;
using System.Xml.Linq;

namespace TinyClips.App;

/// Headless tests link app sources but have no package identity or resource index.
internal static partial class AppText
{
    private const string Language = "en-US";
    private static readonly Dictionary<string, string> English = Load();

    private static Dictionary<string, string> Load()
    {
        using var stream = typeof(AppText).Assembly.GetManifestResourceStream("English.resw")
            ?? throw new InvalidOperationException("Missing embedded English resources.");
        return XDocument.Load(stream).Root!.Elements("data").ToDictionary(
            data => data.Attribute("name")!.Value
                .Replace("[using:Microsoft.UI.Xaml.Automation]", "", StringComparison.Ordinal)
                .Replace("[using:Microsoft.UI.Xaml.Controls]", "", StringComparison.Ordinal),
            data => data.Element("value")!.Value);
    }

    public static string Get(string key) => English[key];
    public static string? FindProperty(string uid, string property) => English.GetValueOrDefault($"{uid}.{property}");
    public static string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
}
