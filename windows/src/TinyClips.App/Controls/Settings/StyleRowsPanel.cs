using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace TinyClips.App.Settings.Sections;

/// <summary>
/// The rows of a Styles list. Up and Down move between rows, keeping the same part (the row, Edit or
/// More) focused; Home and End jump to the first and last row.
/// </summary>
public sealed partial class StyleRowsPanel : StackPanel
{
    public StyleRowsPanel() => KeyDown += OnRowsKeyDown;

    internal IEnumerable<StyleListRow> Rows => Children.OfType<StyleListRow>();

    protected override AutomationPeer OnCreateAutomationPeer() => new StyleRowsPanelAutomationPeer(this);

    private void OnRowsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End))
        {
            return;
        }

        var rows = Rows.ToList();
        var current = StyleListRow.Containing(e.OriginalSource as DependencyObject);
        var index = current is null ? -1 : rows.IndexOf(current);
        if (index < 0)
        {
            return;
        }

        var target = e.Key switch
        {
            VirtualKey.Up => index - 1,
            VirtualKey.Down => index + 1,
            VirtualKey.Home => 0,
            _ => rows.Count - 1,
        };
        if (target < 0 || target >= rows.Count || target == index)
        {
            return;
        }

        e.Handled = rows[target].Part(current!.PartOf(e.OriginalSource as DependencyObject)).Focus(FocusState.Keyboard);
    }
}

/// <summary>The rows of a Styles list are a list for a screen reader.</summary>
public sealed partial class StyleRowsPanelAutomationPeer(StyleRowsPanel owner) : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;

    protected override string GetClassNameCore() => nameof(StyleRowsPanel);

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;
}
