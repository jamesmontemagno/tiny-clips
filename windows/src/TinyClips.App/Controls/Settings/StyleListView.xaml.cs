using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace TinyClips.App.Settings.Sections;

/// <summary>
/// The one design of a Styles list, for screenshot styles and Studio styles alike: a heading with the
/// New, Import and "from screenshot" buttons, a status bar, an inline panel for an editor, a name or a
/// delete confirmation, and the card of <see cref="StyleListRow"/>s. A panel supplies the rows and what
/// each action does.
/// </summary>
public sealed partial class StyleListView : UserControl
{
    private readonly StyleRowsPanel _rows = new();
    private string _prefix = string.Empty;
    private bool _unavailable;
    private bool _restoreOnRefresh;
    private Func<Control?> _return = () => null;
    private Func<string, string?>? _promptCommit;
    private Action? _confirm;

    public StyleListView()
    {
        InitializeComponent();
        RowsHost.Child = _rows;
        foreach (var button in new[] { ImportButton, FromScreenshotButton, NewButton })
        {
            // This runs before the panel's own click handler, so the panel can open its inline panel at once.
            button.Click += (_, _) => Remember(() => button, restoreOnRefresh: false);
        }
    }

    internal Button NewStyleButton => NewButton;

    internal Button ImportStyleButton => ImportButton;

    internal Button FromScreenshotStyleButton => FromScreenshotButton;

    internal InfoBar Status => StatusBar;

    internal bool IsHostOpen => HostCard.Visibility == Visibility.Visible;

    internal UIElement? HostContent => ExternalHost.Child;

    /// <param name="idPrefix">"Screenshot" or "Studio": the start of every automation id in this list.</param>
    internal void Configure(string idPrefix, string heading, string description, string listName, string emptyText)
    {
        _prefix = idPrefix;
        HeadingText.Text = heading;
        DescriptionText.Text = description;
        EmptyState.Text = emptyText;
        AutomationProperties.SetAutomationId(_rows, $"{idPrefix}StyleList");
        AutomationProperties.SetName(_rows, listName);
        AutomationProperties.SetAutomationId(PromptName, $"{idPrefix}StyleNamePrompt");
        AutomationProperties.SetAutomationId(PromptCancel, $"Cancel{idPrefix}StyleNamePrompt");
        AutomationProperties.SetAutomationId(ConfirmDeleteButton, $"ConfirmDelete{idPrefix}Style");
        AutomationProperties.SetAutomationId(ConfirmCancelButton, $"CancelDelete{idPrefix}Style");
    }

    internal void SetRows(IReadOnlyList<StyleRowModel> models)
    {
        _rows.Children.Clear();
        for (var i = 0; i < models.Count; i++)
        {
            var row = new StyleListRow(_prefix, models[i]) { ShowDivider = i < models.Count - 1 };
            row.ActionInvoked += (changed, part) => Remember(changed, part, restoreOnRefresh: true);
            _rows.Children.Add(row);
        }

        EmptyState.Visibility = models.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _rows.Visibility = models.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_restoreOnRefresh && !IsHostOpen)
        {
            _restoreOnRefresh = false;
            RestoreFocus();
        }
    }

    /// <summary>Greys out the whole list, for when the saved styles cannot be read or written.</summary>
    internal void SetUnavailable(bool unavailable)
    {
        _unavailable = unavailable;
        UpdateEnabled();
    }

    internal bool FocusRow(string? key, StyleFocusPart part)
    {
        var row = _rows.Rows.FirstOrDefault(r => r.Key == key);
        if (row is null || !row.IsEnabled)
        {
            return false;
        }

        var target = row.Part(part);
        target.Focus(FocusState.Keyboard);
        target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
        return true;
    }

    internal void Report(InfoBarSeverity severity, string title, string message)
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
        AutomationProperties.SetName(StatusBar, string.IsNullOrEmpty(message) ? title : AppText.Format("SavedStyleRow", title, message));
        (FrameworkElementAutomationPeer.FromElement(StatusBar) ?? FrameworkElementAutomationPeer.CreatePeerForElement(StatusBar))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>Shows an editor or any other content in the inline panel. The list and header buttons wait until it closes.</summary>
    internal void ShowHost(UIElement content)
    {
        ResetHost();
        ExternalHost.Child = content;
        OpenHost();
    }

    internal void CloseHost(bool restoreFocus = true)
    {
        ResetHost();
        HostCard.Visibility = Visibility.Collapsed;
        UpdateEnabled();
        if (restoreFocus)
        {
            RestoreFocus();
        }
    }

    /// <summary>A one-line name prompt. <paramref name="commit"/> returns a problem to show, or null once it has finished.</summary>
    internal void ShowNamePrompt(string title, string accept, string initial, int maxLength, Func<string, string?> commit)
    {
        ResetHost();
        _promptCommit = commit;
        PromptName.Header = title;
        PromptName.MaxLength = maxLength;
        PromptName.Text = initial;
        AutomationProperties.SetName(PromptName, title);
        PromptAccept.Content = accept;
        PromptError.Visibility = Visibility.Collapsed;
        PromptPanel.Visibility = Visibility.Visible;
        OpenHost();
        PromptName.Focus(FocusState.Programmatic);
        PromptName.SelectAll();
    }

    internal void ShowConfirmDelete(string question, string detail, Action confirm)
    {
        ResetHost();
        _confirm = confirm;
        ConfirmQuestion.Text = question;
        ConfirmDetail.Text = detail;
        ConfirmPanel.Visibility = Visibility.Visible;
        OpenHost();
        ConfirmCancelButton.Focus(FocusState.Programmatic);
    }

    private void OpenHost()
    {
        HostCard.Visibility = Visibility.Visible;
        UpdateEnabled();
        DispatcherQueue.TryEnqueue(() => HostCard.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false }));
    }

    private void ResetHost()
    {
        ExternalHost.Child = null;
        PromptPanel.Visibility = Visibility.Collapsed;
        ConfirmPanel.Visibility = Visibility.Collapsed;
        _promptCommit = null;
        _confirm = null;
    }

    private void UpdateEnabled()
    {
        var enabled = !IsHostOpen && !_unavailable;
        ListContent.IsEnabled = enabled;
        ImportButton.IsEnabled = FromScreenshotButton.IsEnabled = NewButton.IsEnabled = enabled;
    }

    private void Remember(StyleListRow row, StyleFocusPart part, bool restoreOnRefresh)
    {
        var key = row.Key;
        var index = _rows.Children.IndexOf(row);
        Remember(() =>
        {
            var rows = _rows.Rows.ToList();
            var match = rows.FirstOrDefault(r => r.Key == key) ?? (rows.Count == 0 ? null : rows[Math.Min(index, rows.Count - 1)]);
            return match?.Part(part);
        }, restoreOnRefresh);
    }

    private void Remember(Func<Control?> target, bool restoreOnRefresh)
    {
        _return = target;
        _restoreOnRefresh = restoreOnRefresh;
        if (restoreOnRefresh)
        {
            // A change that rebuilds the rows arrives in this same tick. If nothing does, stop waiting for one.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _restoreOnRefresh = false);
        }
    }

    // Rows are rebuilt on every change, so focus goes back by key, or to the neighbouring row after a delete.
    private void RestoreFocus() =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (XamlRoot is null)
            {
                return;
            }

            var target = _return();
            if (target is null || !target.IsEnabled || target.XamlRoot is null)
            {
                target = NewButton;
            }

            if (target.IsEnabled)
            {
                target.Focus(FocusState.Programmatic);
            }
        });

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 760;
        ActionsPanel.Orientation = e.NewSize.Width < 560 ? Orientation.Vertical : Orientation.Horizontal;
        Grid.SetColumn(ActionsPanel, narrow ? 0 : 1);
        Grid.SetRow(ActionsPanel, narrow ? 1 : 0);
        Grid.SetColumnSpan(ActionsPanel, narrow ? 2 : 1);
        ActionsPanel.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void OnHostCancel(object sender, RoutedEventArgs e) => CloseHost();

    private void OnConfirmDelete(object sender, RoutedEventArgs e)
    {
        var confirm = _confirm;
        CloseHost();
        confirm?.Invoke();
    }

    private void OnConfirmKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CloseHost();
        }
    }

    private void OnPromptAccept(object sender, RoutedEventArgs e) => CommitPrompt();

    private void OnPromptKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            CommitPrompt();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CloseHost();
        }
    }

    private void CommitPrompt()
    {
        if (_promptCommit is not { } commit)
        {
            return;
        }

        var problem = commit(PromptName.Text.Trim());
        if (problem is null)
        {
            return;
        }

        PromptError.Text = problem;
        PromptError.Visibility = Visibility.Visible;
        (FrameworkElementAutomationPeer.FromElement(PromptError) ?? FrameworkElementAutomationPeer.CreatePeerForElement(PromptError))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        PromptName.Focus(FocusState.Programmatic);
    }
}
