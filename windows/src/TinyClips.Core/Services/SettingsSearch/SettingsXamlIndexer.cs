using System.Xml.Linq;

namespace TinyClips.Core.Services.SettingsSearch;

/// <summary>
/// Reads the searchable settings straight out of a Settings section's XAML, so the search index
/// can never fall behind the page: every <c>SettingsCard</c> and <c>SettingsExpander</c> with a
/// literal or localized <c>Header</c> becomes an entry, filed under the nearest group heading above it.
/// Bound headers and anything inside a <c>DataTemplate</c> are per-item content, not settings,
/// and are skipped.
/// </summary>
public static class SettingsXamlIndexer
{
    private const string GroupHeadingStyle = "BodyStrongTextBlockStyle";
    private const string PageDescriptionStyle = "CaptionTextBlockStyle";

    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static IReadOnlyList<SettingsSearchEntry> Index(string xaml, string sectionKey, string sectionTitle,
        Func<string, string, string?>? resolve = null)
    {
        string? Text(XElement element, string property) =>
            (string?)element.Attribute(Xaml + "Uid") is { } uid && resolve is not null
                ? resolve(uid, property) ?? Literal((string?)element.Attribute(property))
                : Literal((string?)element.Attribute(property));

        ArgumentNullException.ThrowIfNull(xaml);
        var root = XDocument.Parse(xaml).Root;
        if (root is null)
        {
            return [];
        }

        var entries = new List<SettingsSearchEntry>();
        var seen = new HashSet<(string? Group, string? Parent, string Title)>();
        string? group = null;
        string? pageDescription = null;

        foreach (var element in root.Descendants())
        {
            if (IsInsideTemplate(element))
            {
                continue;
            }

            var name = element.Name.LocalName;
            if (name == "TextBlock" && !IsInsideSetting(element))
            {
                var style = (string?)element.Attribute("Style");
                var text = Text(element, "Text");
                if (text is null || style is null)
                {
                    continue;
                }

                if (style.Contains(GroupHeadingStyle, StringComparison.Ordinal))
                {
                    group = text;
                }
                else if (pageDescription is null && group is null && style.Contains(PageDescriptionStyle, StringComparison.Ordinal))
                {
                    pageDescription = text;
                }

                continue;
            }

            if (name is not ("SettingsCard" or "SettingsExpander"))
            {
                continue;
            }

            var title = Text(element, "Header");
            if (title is null)
            {
                continue;
            }

            var parent = element.Ancestors().FirstOrDefault(item => item.Name.LocalName == "SettingsExpander");
            var parentTitle = parent is null ? null : Text(parent, "Header");
            var parentName = (string?)parent?.Attribute(Xaml + "Name");
            var targetName = (string?)element.Attribute(Xaml + "Name");
            if (seen.Add((group, parentName ?? parentTitle, targetName ?? title)))
            {
                entries.Add(new SettingsSearchEntry(
                    sectionKey,
                    sectionTitle,
                    group,
                    title,
                    Text(element, "Description"),
                    parentTitle)
                {
                    TargetName = targetName,
                    ParentName = parentName,
                });
            }
        }

        entries.Insert(0, new SettingsSearchEntry(sectionKey, sectionTitle, null, sectionTitle, pageDescription, null)
        {
            IsSection = true,
        });
        return entries;
    }

    private static string? Literal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        // "{x:Bind …}" and "{Binding …}" change at runtime; "{}{…}" escapes a literal brace.
        if (trimmed.StartsWith("{}", StringComparison.Ordinal))
        {
            return trimmed[2..];
        }

        return trimmed.StartsWith('{') ? null : trimmed;
    }

    private static bool IsInsideTemplate(XElement element) =>
        element.Ancestors().Any(ancestor => ancestor.Name.LocalName.EndsWith("Template", StringComparison.Ordinal));

    private static bool IsInsideSetting(XElement element) =>
        element.Ancestors().Any(ancestor => ancestor.Name.LocalName is "SettingsCard" or "SettingsExpander");

}
