using System.Globalization;
using System.Text;

namespace TinyClips.Core.Services.SettingsSearch;

/// <summary>
/// Finds settings by keyword. Every word of the query must match a setting's title, heading,
/// section, or description (or a common synonym such as "trash" for "delete"). Titles rank above
/// headings, and headings above descriptions. When nothing matches every word, the closest
/// matches are returned instead, allowing for a typo, and flagged as such.
/// </summary>
public sealed class SettingsSearchIndex
{
    public const int DefaultMaxResults = 12;

    // Words people search for that the settings themselves may phrase differently. An entry may be
    // a phrase; a phrase typed in the query is matched as one unit.
    private static readonly string[][] SynonymGroups =
    [
        ["delete", "remove", "trash", "recycle", "bin", "discard"],
        ["confirm", "ask", "prompt", "warn", "warning", "confirmation"],
        ["hotkey", "hotkeys", "shortcut", "shortcuts", "keyboard", "keybinding"],
        ["mic", "microphone"],
        ["audio", "sound", "voice"],
        ["webcam", "camera", "facecam"],
        ["fps", "framerate", "frame rate"],
        ["folder", "directory", "location", "path"],
        ["startup", "login", "boot", "launch"],
        ["theme", "appearance", "dark mode", "light mode", "night mode"],
        ["cursor", "pointer", "mouse"],
        ["clipboard", "copy", "paste"],
        ["notification", "notifications", "toast", "alert"],
        ["countdown", "timer", "delay"],
        ["quality", "bitrate", "compression"],
        ["ocr", "recognize", "recognition"],
        ["agent", "agents", "mcp", "automation", "cli"],
        ["update", "updates", "upgrade"],
        ["watermark", "branding"],
        ["analytics", "stats", "statistics"],
        ["library", "clips", "manager"],
        ["screenshot", "screenshots", "capture"],
        ["video", "recording", "record"],
    ];

    private static readonly Dictionary<string, string[]> Synonyms = BuildSynonyms();

    private static readonly string[][] Phrases = SynonymGroups
        .SelectMany(group => group)
        .Where(word => word.Contains(' ', StringComparison.Ordinal))
        .Distinct(StringComparer.Ordinal)
        .Select(phrase => phrase.Split(' '))
        .ToArray();

    private readonly IReadOnlyList<IndexedEntry> _entries;

    public SettingsSearchIndex(IEnumerable<SettingsSearchEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries = entries.Select(entry => new IndexedEntry(entry)).ToList();
    }

    public IReadOnlyList<SettingsSearchEntry> Entries => _entries.Select(entry => entry.Entry).ToList();

    public IReadOnlyList<SettingsSearchResult> Search(string? query, int maxResults = DefaultMaxResults)
    {
        var tokens = MergePhrases(Tokenize(query));
        if (tokens.Count == 0 || maxResults <= 0)
        {
            return [];
        }

        var phrase = string.Join(' ', tokens);
        var exact = new List<SettingsSearchResult>();
        foreach (var entry in _entries)
        {
            var total = 0;
            var matchedAll = true;
            foreach (var token in tokens)
            {
                var score = ScoreToken(entry, token);
                if (score == 0)
                {
                    matchedAll = false;
                    break;
                }

                total += score;
            }

            if (!matchedAll)
            {
                continue;
            }

            if (entry.Title.StartsWith(phrase, StringComparison.Ordinal))
            {
                total += 200;
            }
            else if (entry.Title.Contains(phrase, StringComparison.Ordinal))
            {
                total += 80;
            }

            exact.Add(new SettingsSearchResult(entry.Entry, total, IsClosestMatch: false));
        }

        if (exact.Count > 0)
        {
            return Rank(exact, maxResults);
        }

        var closest = new List<SettingsSearchResult>();
        foreach (var entry in _entries)
        {
            var total = 0;
            foreach (var token in tokens)
            {
                var score = ScoreToken(entry, token);
                if (score == 0)
                {
                    score = FuzzyScore(entry, token);
                }

                total += score;
            }

            if (total > 0)
            {
                closest.Add(new SettingsSearchResult(entry.Entry, total, IsClosestMatch: true));
            }
        }

        return Rank(closest, Math.Min(maxResults, 5));
    }

    /// <summary>Lowercases, strips accents and punctuation, and splits into words.</summary>
    public static IReadOnlyList<string> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : ' ');
        }

        return builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static IReadOnlyList<SettingsSearchResult> Rank(List<SettingsSearchResult> results, int maxResults) =>
        results
            .OrderByDescending(result => result.Score)
            .ThenBy(result => result.Entry.IsSection ? 0 : 1)
            .ThenBy(result => result.Entry.Title.Length)
            .ThenBy(result => result.Entry.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(maxResults)
            .ToList();

    private static int ScoreToken(IndexedEntry entry, string token)
    {
        var best = ScoreWord(entry, token);
        if (Synonyms.TryGetValue(token, out var alternatives))
        {
            foreach (var alternative in alternatives)
            {
                // A synonym counts, but a little less than the word that was typed.
                best = Math.Max(best, ScoreWord(entry, alternative) * 3 / 4);
            }
        }

        return best;
    }

    private static int ScoreWord(IndexedEntry entry, string token)
    {
        if (token.Contains(' ', StringComparison.Ordinal))
        {
            return entry.Title.Contains(token, StringComparison.Ordinal) ? 100
                : entry.GroupText.Contains(token, StringComparison.Ordinal) ? 40
                : entry.SectionText.Contains(token, StringComparison.Ordinal) ? 30
                : entry.DescriptionText.Contains(token, StringComparison.Ordinal) ? 25
                : 0;
        }

        return Math.Max(
            Math.Max(FieldScore(entry.TitleWords, token, prefix: 100, contains: 50, strict: false),
                     FieldScore(entry.GroupWords, token, prefix: 40, contains: 20, strict: true)),
            Math.Max(FieldScore(entry.SectionWords, token, prefix: 30, contains: 15, strict: true),
                     FieldScore(entry.DescriptionWords, token, prefix: 25, contains: 10, strict: true)));
    }

    /// <param name="strict">
    /// Outside the title, a short word must match a whole word, so "mic" does not find every
    /// description that mentions Microsoft.
    /// </param>
    private static int FieldScore(string[] words, string token, int prefix, int contains, bool strict)
    {
        var unspaced = token.Any(c => c is >= '\u3040' and <= '\u30ff'
            or >= '\u3400' and <= '\u9fff' or >= '\uac00' and <= '\ud7a3');
        var shortToken = strict && token.Length < 4 && !unspaced;
        var best = 0;
        foreach (var word in words)
        {
            if (shortToken ? word == token : word.StartsWith(token, StringComparison.Ordinal))
            {
                return prefix;
            }

            if (!shortToken && (token.Length >= 3 || (token.Length == 2 && unspaced)) &&
                word.Contains(token, StringComparison.Ordinal))
            {
                best = contains;
            }
        }

        return best;
    }

    /// <summary>Joins consecutive words that form a known phrase, such as "frame rate".</summary>
    private static List<string> MergePhrases(IReadOnlyList<string> tokens)
    {
        var merged = new List<string>(tokens.Count);
        for (var index = 0; index < tokens.Count; index++)
        {
            var phrase = Phrases.FirstOrDefault(words =>
                index + words.Length <= tokens.Count &&
                words.Select((word, offset) => tokens[index + offset] == word).All(match => match));
            if (phrase is null)
            {
                merged.Add(tokens[index]);
                continue;
            }

            merged.Add(string.Join(' ', phrase));
            index += phrase.Length - 1;
        }

        return merged;
    }

    private static int FuzzyScore(IndexedEntry entry, string token)
    {
        if (token.Length < 4 || token.Contains(' ', StringComparison.Ordinal))
        {
            return 0;
        }

        var allowed = token.Length >= 7 ? 2 : 1;
        if (entry.TitleWords.Any(word => IsNear(word, token, allowed)))
        {
            return 30;
        }

        return entry.GroupWords.Concat(entry.DescriptionWords).Any(word => IsNear(word, token, allowed)) ? 10 : 0;
    }

    private static bool IsNear(string word, string token, int allowed)
    {
        // Compare against the start of longer words too, so "recyle" finds "recycle".
        var candidate = word.Length > token.Length + allowed ? word[..(token.Length + allowed)] : word;
        return Math.Abs(candidate.Length - token.Length) <= allowed && EditDistance(candidate, token) <= allowed;
    }

    private static int EditDistance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static Dictionary<string, string[]> BuildSynonyms()
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var group in SynonymGroups)
        {
            foreach (var word in group)
            {
                if (!map.TryGetValue(word, out var set))
                {
                    map[word] = set = new HashSet<string>(StringComparer.Ordinal);
                }

                set.UnionWith(group.Where(other => other != word));
            }
        }

        return map.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
    }

    private sealed class IndexedEntry
    {
        public IndexedEntry(SettingsSearchEntry entry)
        {
            Entry = entry;
            TitleWords = [.. Tokenize(entry.Title)];
            Title = string.Join(' ', TitleWords);
            GroupWords = [.. Tokenize($"{entry.Group} {entry.ParentTitle}")];
            GroupText = string.Join(' ', GroupWords);
            SectionWords = [.. Tokenize(entry.SectionTitle)];
            SectionText = string.Join(' ', SectionWords);
            DescriptionWords = [.. Tokenize(entry.Description)];
            DescriptionText = string.Join(' ', DescriptionWords);
        }

        public SettingsSearchEntry Entry { get; }
        public string Title { get; }
        public string[] TitleWords { get; }
        public string[] GroupWords { get; }
        public string GroupText { get; }
        public string[] SectionWords { get; }
        public string SectionText { get; }
        public string[] DescriptionWords { get; }
        public string DescriptionText { get; }
    }
}
