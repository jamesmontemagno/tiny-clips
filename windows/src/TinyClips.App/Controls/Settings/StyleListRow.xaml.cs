using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace TinyClips.App.Settings.Sections;

internal enum StyleRowCommandKind { Default, Rename, Duplicate, Export, Delete }

internal enum StyleFocusPart { Row, Edit, More }

/// <summary>An entry in a row's More menu. A kind a style list cannot do is simply not offered.</summary>
internal sealed record StyleRowCommand(StyleRowCommandKind Kind, string Label, Action Invoke);

/// <param name="Key">Identifies the style in automation ids and when focus returns to the list.</param>
/// <param name="Detail">The quiet line under the name.</param>
/// <param name="CreatePreview">Builds the small preview shown at the start of the row. It is not read aloud.</param>
internal sealed record StyleRowModel(
    string Key, string Name, string Detail, bool IsDefault,
    Func<UIElement> CreatePreview, Action Edit, StyleRowCommand[] Commands);

/// <summary>
/// One saved style in a Styles list: preview, name, a quiet detail line, a Default badge, Edit and a
/// More menu. Screenshot and Studio styles share it, so both lists look and behave the same. The row
/// is a list item: Enter edits, Delete deletes, F2 renames, and the same menu opens from the context menu key.
/// </summary>
public sealed partial class StyleListRow : UserControl
{
    private readonly string _idPrefix;
    private readonly StyleRowModel _model;

    internal StyleListRow(string idPrefix, StyleRowModel model)
    {
        _idPrefix = idPrefix;
        _model = model;
        InitializeComponent();

        NameText.Text = model.Name;
        DetailText.Text = model.Detail;
        DefaultBadge.Visibility = model.IsDefault ? Visibility.Visible : Visibility.Collapsed;
        PreviewFrame.Child = model.CreatePreview();
        AutomationProperties.SetAccessibilityView(PreviewFrame.Child, AccessibilityView.Raw);

        AutomationProperties.SetAutomationId(this, $"{idPrefix}Style{model.Key}");
        AutomationProperties.SetName(this, model.IsDefault
            ? $"{model.Name}. {model.Detail}. Default style"
            : $"{model.Name}. {model.Detail}");

        AutomationProperties.SetAutomationId(EditButton, $"{idPrefix}StyleEdit{model.Key}");
        AutomationProperties.SetName(EditButton, $"Edit {model.Name}");
        ToolTipService.SetToolTip(EditButton, "Edit style");

        AutomationProperties.SetAutomationId(MoreButton, $"{idPrefix}StyleMore{model.Key}");
        AutomationProperties.SetName(MoreButton, $"More actions for {model.Name}");
        ToolTipService.SetToolTip(MoreButton, "More actions");
        MoreButton.Flyout = BuildMenu(StyleFocusPart.More);
        ContextFlyout = BuildMenu(StyleFocusPart.Row);
    }

    internal string Key => _model.Key;

    /// <summary>Raised just before a row action runs, so the list can bring focus back here afterwards.</summary>
    internal event Action<StyleListRow, StyleFocusPart>? ActionInvoked;

    internal bool ShowDivider
    {
        set => Divider.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    internal Control Part(StyleFocusPart part) => part switch
    {
        StyleFocusPart.Edit => EditButton,
        StyleFocusPart.More => MoreButton,
        _ => this,
    };

    internal StyleFocusPart PartOf(DependencyObject? source)
    {
        for (var node = source; node is not null && !ReferenceEquals(node, this); node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, EditButton)) return StyleFocusPart.Edit;
            if (ReferenceEquals(node, MoreButton)) return StyleFocusPart.More;
        }

        return StyleFocusPart.Row;
    }

    internal static StyleListRow? Containing(DependencyObject? source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is StyleListRow row) return row;
        }

        return null;
    }

    internal IList<AutomationPeer> ActionPeers() =>
        [FrameworkElementAutomationPeer.CreatePeerForElement(EditButton), FrameworkElementAutomationPeer.CreatePeerForElement(MoreButton)];

    protected override AutomationPeer OnCreateAutomationPeer() => new StyleListRowAutomationPeer(this);

    private MenuFlyout BuildMenu(StyleFocusPart part)
    {
        var menu = new MenuFlyout();
        foreach (var command in _model.Commands)
        {
            if (command.Kind == StyleRowCommandKind.Delete && menu.Items.Count > 0)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
            }

            var item = new MenuFlyoutItem
            {
                Text = command.Label,
                Icon = new FontIcon { Glyph = GlyphFor(command.Kind) },
            };
            AutomationProperties.SetName(item, command.Label.TrimEnd('…'));
            AutomationProperties.SetAutomationId(item, $"{_idPrefix}Style{command.Kind}{_model.Key}");
            item.Click += (_, _) =>
            {
                ActionInvoked?.Invoke(this, part);
                command.Invoke();
            };
            menu.Items.Add(item);
        }

        return menu;
    }

    private static string GlyphFor(StyleRowCommandKind kind) => kind switch
    {
        StyleRowCommandKind.Default => "\uE734",
        StyleRowCommandKind.Rename => "\uE8AC",
        StyleRowCommandKind.Duplicate => "\uE8C8",
        StyleRowCommandKind.Export => "\uE74E",
        _ => "\uE74D",
    };

    private void Edit(StyleFocusPart part)
    {
        ActionInvoked?.Invoke(this, part);
        _model.Edit();
    }

    private bool Run(StyleRowCommandKind kind)
    {
        var command = _model.Commands.FirstOrDefault(c => c.Kind == kind);
        if (command is null)
        {
            return false;
        }

        ActionInvoked?.Invoke(this, StyleFocusPart.Row);
        command.Invoke();
        return true;
    }

    private void OnEditClick(object sender, RoutedEventArgs e) => Edit(StyleFocusPart.Edit);

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // The buttons keep their own Enter, Space and Delete.
        if (!ReferenceEquals(e.OriginalSource, this))
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Enter or VirtualKey.Space:
                Edit(StyleFocusPart.Row);
                e.Handled = true;
                break;
            case VirtualKey.Delete:
                e.Handled = Run(StyleRowCommandKind.Delete);
                break;
            case VirtualKey.F2:
                e.Handled = Run(StyleRowCommandKind.Rename);
                break;
        }
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.Handled || PartOf(e.OriginalSource as DependencyObject) != StyleFocusPart.Row)
        {
            return;
        }

        Focus(FocusState.Pointer);
        Edit(StyleFocusPart.Row);
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e) =>
        VisualStateManager.GoToState(this, "PointerOver", true);

    private void OnPointerLeft(object sender, PointerRoutedEventArgs e) =>
        VisualStateManager.GoToState(this, "Normal", true);
}

/// <summary>A style row is one list item. Its Edit and More buttons are its only children; the text and preview are part of its name.</summary>
public sealed partial class StyleListRowAutomationPeer(StyleListRow owner) : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

    protected override string GetClassNameCore() => nameof(StyleListRow);

    protected override IList<AutomationPeer> GetChildrenCore() => owner.ActionPeers();

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;
}
