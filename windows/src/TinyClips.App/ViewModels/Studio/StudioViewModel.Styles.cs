using System.Collections.Immutable;
using TinyClips.Core.Studio;

namespace TinyClips.App.ViewModels.Studio;

// The Styles button in the header reads the saved styles, previews what a style would
// change without touching the project, and applies it in one undo step.
public sealed partial class StudioViewModel
{
    private Guid? _activeStyleId;
    private StudioProject? _styleStatusProject;
    private ImmutableArray<StudioSavedStyle> _styleStatusStyles;
    private Guid? _styleStatusChosen;
    private StudioStyleStatus? _styleStatus;

    /// <summary>Where saved Studio styles are kept. Null when the catalog is unavailable.</summary>
    internal StudioStyleCatalog? StyleCatalog { get; set; }

    public bool CanUseStyles => StyleCatalog is not null && IsEditable && Project is not null;

    internal IReadOnlyList<StudioSavedStyle> SavedStyles => StyleCatalog?.Styles ?? [];

    internal Guid? DefaultStyleId => StyleCatalog?.DefaultStyle?.Id;

    internal bool IsMultiClipProject => StudioStyleChanges.IsMultiClip(_session.Model?.Manifest);

    internal bool HasImageBackground => Background.Style == StudioBackgroundStyle.Image;

    /// <summary>The saved style the look stands for, worked out again only when the project, the styles or the choice change.</summary>
    internal StudioStyleStatus StyleStatus
    {
        get
        {
            var project = Project;
            var styles = StyleCatalog?.Styles ?? ImmutableArray<StudioSavedStyle>.Empty;
            if (_styleStatus is { } cached
                && ReferenceEquals(project, _styleStatusProject)
                && styles.Equals(_styleStatusStyles)
                && _styleStatusChosen == _activeStyleId)
            {
                return cached;
            }

            var status = project is not null && _session.CurrentStyle is { } current
                ? StudioStyleChanges.Status(current, styles, _activeStyleId, HasImageBackground)
                : new StudioStyleStatus(null, false);
            _styleStatusProject = project;
            _styleStatusStyles = styles;
            _styleStatusChosen = _activeStyleId;
            _styleStatus = status;
            return status;
        }
    }

    /// <summary>The Styles button's second word: the style the look stands for, or Custom.</summary>
    public string StylesButtonName => StyleStatus.Style?.Name ?? "Custom";

    /// <summary>Whether the look has moved away from the style named on the Styles button.</summary>
    public bool StylesModified => StyleStatus.IsModified;

    public string StylesAutomationName =>
        CanUseStyles ? $"Styles, {StylesButtonName}{(StylesModified ? ", modified" : string.Empty)}" : "Styles";

    public string StylesToolTip => CanUseStyles
        ? "Apply a saved style to this project, or save its look as a style"
        : StyleCatalog is null
            ? "Saved styles aren't available."
            : "Styles aren't available while the project is opening, saving or exporting.";

    /// <summary>Refreshes the Styles button after the saved styles changed.</summary>
    internal void RaiseStylesChanged()
    {
        OnPropertyChanged(nameof(CanUseStyles));
        OnPropertyChanged(nameof(StylesButtonName));
        OnPropertyChanged(nameof(StylesModified));
        OnPropertyChanged(nameof(StylesAutomationName));
        OnPropertyChanged(nameof(StylesToolTip));
    }

    /// <summary>What applying <paramref name="chosen"/> would change. The project is not touched.</summary>
    internal IReadOnlyList<StudioStyleChange> PreviewStyle(StudioSavedStyle chosen) =>
        _session.CurrentStyle is { } current
            ? StudioStyleChanges.Compare(current, chosen.Style, HasImageBackground)
            : [];

    /// <summary>Applies the chosen sections as one undo step and says what happened.</summary>
    internal string ApplyStyle(StudioSavedStyle chosen, IEnumerable<StudioStyleSection> sections)
    {
        var previous = _activeStyleId;
        _activeStyleId = chosen.Id;
        var result = _session.ApplyStyle(chosen.Style, sections);
        if (result is null)
        {
            _activeStyleId = previous;
            return "The style couldn't be applied.";
        }

        // An edit refreshes the window on its own. A style the look already matched changes nothing,
        // and the choice still moves the button.
        RaiseStylesChanged();
        var text = result.Changed ? StudioStyleChanges.DescribeResult(result) : $"“{chosen.Name}” already matches this project.";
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

        var saved = StyleCatalog.Create(name, StudioStyleDraft.Normalize(current));
        _activeStyleId = saved.Id;
        RaiseStylesChanged();
        return saved;
    }
}
