using System.Xml.Linq;

namespace TinyClips.Core.Services.SettingsSearch;

/// <summary>
/// Reads the searchable settings straight out of a Settings section's XAML, so the search index
/// can never fall behind the page: every <c>SettingsCard</c> and <c>SettingsExpander</c> with a
/// literal <c>Header</c> becomes an entry, filed under the nearest group heading above it.
/// Bound headers and anything inside a <c>DataTemplate</c> are per-item content, not settings,
/// and are skipped.
/// </summary>
public static class SettingsXamlIndexer
{
    private const string GroupHeadingStyle = "BodyStrongTextBlockStyle";
    private const string PageDescriptionStyle = "CaptionTextBlockStyle";

    public static IReadOnlyList<SettingsSearchEntry> Index(string xaml, string sectionKey, string sectionTitle)
    {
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
                var text = Literal((string?)element.Attribute("Text"));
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

            var title = Literal((string?)element.Attribute("Header"));
            if (title is null)
            {
                continue;
            }

            var parent = ParentExpanderTitle(element);
            if (seen.Add((group, parent, title)))
            {
                entries.Add(new SettingsSearchEntry(
                    sectionKey,
                    sectionTitle,
                    group,
                    title,
                    Literal((string?)element.Attribute("Description")),
                    parent));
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

    private static string? ParentExpanderTitle(XElement element)
    {
        foreach (var ancestor in element.Ancestors())
        {
            if (ancestor.Name.LocalName == "SettingsExpander")
            {
                return Literal((string?)ancestor.Attribute("Header"));
            }
        }

        return null;
    }
}
