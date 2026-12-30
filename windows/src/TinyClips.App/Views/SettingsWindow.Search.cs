using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.Settings;
using TinyClips.Core.Services.SettingsSearch;

namespace TinyClips.App;

/// <summary>
/// Settings search: the box at the top of the navigation pane finds a setting by keyword in any
/// section, and choosing a result opens its section, expands its group when it is nested, scrolls
/// it into view, and moves keyboard focus to it.
/// </summary>
public sealed partial class SettingsWindow
{
    private SettingsSearchIndex? _searchIndex;

    private SettingsSearchIndex SearchIndex => _searchIndex ??= SettingsSearchCatalog.Build(VisibleSections());

    private IEnumerable<(string Key, string Title)> VisibleSections() =>
        SettingsNavigation.MenuItems.Concat(SettingsNavigation.FooterMenuItems)
            .OfType<NavigationViewItem>()
            .Where(item => item.Visibility == Visibility.Visible)
            .Select(item => (Key: item.Tag as string, Title: item.Content as string))
            .Where(section => section.Key is not null && section.Title is not null)
            .Select(section => (section.Key!, section.Title!));

    private void OnFocusSettingsSearchInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        // In the narrow layouts the box lives in the closed pane.
        if (SettingsNavigation.DisplayMode != NavigationViewDisplayMode.Expanded)
        {
            SettingsNavigation.IsPaneOpen = true;
        }

        SettingsSearchBox.Focus(FocusState.Keyboard);
    }

    private void OnSettingsSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        var query = sender.Text;
        sender.ItemsSource = string.IsNullOrWhiteSpace(query)
            ? null
            : SettingsSearchSuggestion.For(query, SearchIndex.Search(query));
    }

    private void OnSettingsSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var entry = (args.ChosenSuggestion as SettingsSearchSuggestion)?.Entry;
        if (entry is null && args.ChosenSuggestion is null && !string.IsNullOrWhiteSpace(args.QueryText))
        {
            // Enter without picking a row goes to the best match.
            entry = SearchIndex.Search(args.QueryText, maxResults: 1).FirstOrDefault()?.Entry;
        }

        if (entry is not null)
        {
            RevealSearchResult(entry);
        }
    }

    private void RevealSearchResult(SettingsSearchEntry entry)
    {
        if (!Enum.TryParse<SettingsSectionKind>(entry.SectionKey, out var kind))
        {
            return;
        }

        if (kind == SettingsSectionKind.Styles && !entry.IsSection)
        {
            NavigateTo(kind, focusStyles: true, studioStyles: entry.TargetName == SettingsSearchCatalog.StudioStylesKey);
            return;
        }

        NavigateTo(kind);
        var section = GetOrCreateSection(kind);
        if (section.IsLoaded && ReferenceEquals(SectionHost.Content, section))
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => RevealInSection(section, entry));
            return;
        }

        void OnLoaded(object sender, RoutedEventArgs args)
        {
            section.Loaded -= OnLoaded;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => RevealInSection(section, entry));
        }

        section.Loaded += OnLoaded;
    }

    private void RevealInSection(UserControl section, SettingsSearchEntry entry)
    {
        if (_closed || !ReferenceEquals(SectionHost.Content, section))
        {
            return;
        }

        if (entry.IsSection)
        {
            SectionScrollViewer.ChangeView(null, 0, null);
            return;
        }

        if (entry.ParentTitle is { } parentTitle && FindSetting(section, entry.ParentName, parentTitle) is SettingsExpander parent)
        {
            if (!parent.IsExpanded)
            {
                parent.IsExpanded = true;
                // The items are realized on the next layout pass.
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                    BringSettingIntoView(FindSetting(parent, entry.TargetName, entry.Title) ?? parent));
                return;
            }

            BringSettingIntoView(FindSetting(parent, entry.TargetName, entry.Title) ?? parent);
            return;
        }

        if (FindSetting(section, entry.TargetName, entry.Title) is { } target)
        {
            BringSettingIntoView(target);
        }
    }

    private static void BringSettingIntoView(FrameworkElement target)
    {
        target.StartBringIntoView(new BringIntoViewOptions
        {
            AnimationDesired = true,
            VerticalAlignmentRatio = 0.3,
        });

        // Focus the setting's own control (a switch, list, or the expander's header) so it can be
        // changed from the keyboard right away, and so its focus visual shows where it is.
        if (FocusManager.FindFirstFocusableElement(target) is Control control)
        {
            control.Focus(FocusState.Keyboard);
        }
        else if (target is Control self && self.IsTabStop)
        {
            self.Focus(FocusState.Keyboard);
        }
    }

    private static FrameworkElement? FindSetting(DependencyObject root, string? name, string title)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is SettingsCard card && (name is null ? Equals(card.Header, title) : card.Name == name))
            {
                return card;
            }

            if (child is SettingsExpander expander && (name is null ? Equals(expander.Header, title) : expander.Name == name))
            {
                return expander;
            }

            if (FindSetting(child, name, title) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
