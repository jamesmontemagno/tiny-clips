using System.Reflection;
using TinyClips.Core.Services.SettingsSearch;

namespace TinyClips.App.Settings;

/// <summary>
/// Builds the Settings search index from the section markup embedded in this assembly (see the
/// <c>SettingsSearch.*</c> resources in <c>TinyClips.App.csproj</c>).
/// </summary>
internal static class SettingsSearchCatalog
{
    private const string ResourcePrefix = "SettingsSearch.";
    private const string ResourceSuffix = "SettingsSection.xaml";

    /// <summary>The Styles page builds its lists in code, so its two lists are listed here.</summary>
    internal const string StudioStylesKey = "SearchStudioStyles";

    private static readonly (string Key, string Title, string Description)[] StylesEntries =
    [
        ("SearchScreenshotStyles", AppText.Get("SearchScreenshotStyles"), AppText.Get("SearchScreenshotDetail")),
        (StudioStylesKey, AppText.Get(StudioStylesKey), AppText.Get("SearchStudioDetail")),
    ];

    /// <param name="sections">The visible sections, in navigation order: tag and title.</param>
    public static SettingsSearchIndex Build(IEnumerable<(string Key, string Title)> sections)
    {
        var assembly = typeof(SettingsSearchCatalog).Assembly;
        var entries = new List<SettingsSearchEntry>();
        foreach (var (key, title) in sections)
        {
            var markup = ReadMarkup(assembly, key);
            if (markup is null)
            {
                entries.Add(new SettingsSearchEntry(key, title, null, title, null, null) { IsSection = true });
                continue;
            }

            entries.AddRange(SettingsXamlIndexer.Index(markup, key, title, AppText.FindProperty));
            if (key == nameof(SettingsSectionKind.Styles))
            {
                entries.AddRange(StylesEntries.Select(style =>
                    new SettingsSearchEntry(key, title, null, style.Title, style.Description, null) { TargetName = style.Key }));
            }
        }

        return new SettingsSearchIndex(entries);
    }

    private static string? ReadMarkup(Assembly assembly, string key)
    {
        using var stream = assembly.GetManifestResourceStream($"{ResourcePrefix}{key}{ResourceSuffix}");
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>One row in the Settings search list: a result, or a message such as "No results".</summary>
public sealed class SettingsSearchSuggestion
{
    private SettingsSearchSuggestion(SettingsSearchEntry? entry, string title, string location)
    {
        Entry = entry;
        Title = title;
        Location = location;
    }

    public SettingsSearchEntry? Entry { get; }

    public string Title { get; }

    public string Location { get; }

    public static SettingsSearchSuggestion ForResult(SettingsSearchEntry entry) =>
        new(entry, entry.Title, entry.IsSection ? AppText.Get("SettingsTabLabel") : entry.Location);

    public static SettingsSearchSuggestion Message(string title, string detail) => new(null, title, detail);

    /// <summary>
    /// Builds the list for <paramref name="query"/>: the matches, or a "no results" message
    /// followed by the closest matches when nothing matched every word.
    /// </summary>
    public static List<SettingsSearchSuggestion> For(string query, IReadOnlyList<SettingsSearchResult> results)
    {
        var trimmed = query.Trim();
        if (results.Count == 0)
        {
            return new List<SettingsSearchSuggestion>
            {
                Message(AppText.Format("SearchNone", trimmed), AppText.Get("SearchTryAgain")),
            };
        }

        var list = new List<SettingsSearchSuggestion>(results.Count + 1);
        if (results[0].IsClosestMatch)
        {
            list.Add(Message(AppText.Format("SearchNone", trimmed), AppText.Get("SearchClosest")));
        }

        list.AddRange(results.Select(result => ForResult(result.Entry)));
        return list;
    }

    // Read by Narrator for each item in the list.
    public override string ToString() => $"{Title}, {Location}";
}
