using TinyClips.Core.Studio;

namespace TinyClips.App.ViewModels.Studio;

// The Styles flyout in the Background inspector: it reads the saved styles, previews what a style would
// change without touching the project, and applies it in one undo step.
public sealed partial class StudioViewModel
{
    /// <summary>Where saved Studio styles are kept. Null when this app has none, which hides the flyout's content.</summary>
    internal StudioStyleCatalog? StyleCatalog { get; set; }

    public bool CanUseStyles => StyleCatalog is not null && IsEditable && _session.CurrentStyle is not null;

    internal IReadOnlyList<StudioSavedStyle> SavedStyles => StyleCatalog?.Styles ?? [];

    internal Guid? DefaultStyleId => StyleCatalog?.DefaultStyle?.Id;

    internal bool IsMultiClipProject => StudioStyleChanges.IsMultiClip(_session.Model?.Manifest);

    /// <summary>What applying <paramref name="chosen"/> would change. The project is not touched.</summary>
    internal IReadOnlyList<StudioStyleChange> PreviewStyle(StudioSavedStyle chosen) =>
        _session.CurrentStyle is { } current
            ? StudioStyleChanges.Compare(current, chosen.Style, Background.Style == StudioBackgroundStyle.Image)
            : [];

    /// <summary>Applies the chosen sections as one undo step and says what happened.</summary>
    internal string ApplyStyle(StudioSavedStyle chosen, IEnumerable<StudioStyleSection> sections)
    {
        var result = _session.ApplyStyle(chosen.Style, sections);
        if (result is null)
        {
            return "The style couldn't be applied.";
        }

        var text = StudioStyleChanges.DescribeResult(result);
        Announce(text, "StudioStyleApplied", StudioAnnouncementKind.Completed);
        return text;
    }

    /// <summary>Saves the look of this project as a new style.</summary>
    /// <exception cref="StudioStyleCatalogException">The name is taken, or the catalog can't be written.</exception>
    internal StudioSavedStyle? SaveCurrentAsStyle(string name)
    {
        if (StyleCatalog is null || _session.CurrentStyle is not { } current)
        {
            return null;
        }

        return StyleCatalog.Create(name, StudioStyleDraft.Normalize(current));
    }
}
