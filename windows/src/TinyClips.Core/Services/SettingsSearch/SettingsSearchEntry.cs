namespace TinyClips.Core.Services.SettingsSearch;

/// <summary>
/// One searchable place in Settings: a whole section, or one setting inside it.
/// </summary>
/// <param name="SectionKey">The section's navigation tag, for example <c>ClipsLibrary</c>.</param>
/// <param name="SectionTitle">The section name shown in the navigation pane.</param>
/// <param name="Group">The heading the setting sits under, if any.</param>
/// <param name="Title">The setting's own title, or the section title for a section entry.</param>
/// <param name="Description">Secondary text shown under the title, if any.</param>
/// <param name="ParentTitle">The expander the setting sits in, when it is one of its items.</param>
public sealed record SettingsSearchEntry(
    string SectionKey,
    string SectionTitle,
    string? Group,
    string Title,
    string? Description,
    string? ParentTitle)
{
    /// <summary>True for the entry that stands for a whole section rather than one setting.</summary>
    public bool IsSection { get; init; }
    public string? TargetName { get; init; }
    public string? ParentName { get; init; }

    /// <summary>Where the setting lives, for example "Clips Library › Behavior".</summary>
    public string Location
    {
        get
        {
            if (IsSection)
            {
                return "Settings page";
            }

            var parts = new List<string>(3) { SectionTitle };
            if (!string.IsNullOrEmpty(Group))
            {
                parts.Add(Group);
            }

            if (!string.IsNullOrEmpty(ParentTitle))
            {
                parts.Add(ParentTitle);
            }

            return string.Join(" › ", parts);
        }
    }
}

/// <summary>A search hit. <see cref="IsClosestMatch"/> is set when nothing matched every word.</summary>
public sealed record SettingsSearchResult(SettingsSearchEntry Entry, int Score, bool IsClosestMatch);
