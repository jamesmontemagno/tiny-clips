using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.Controls.Studio;
using TinyClips.Core.Editing;
using Windows.System;
using Windows.UI;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>One keyboard selection group per decision, shared by the inspector and dialog.</summary>
public sealed partial class TextAppearancePicker : UserControl
{
    private bool _isSyncing = true;
    private bool _isPinned;
    private TextBoxPreset _matching;
    private (Color Accent, bool IsLarge)? _previewPaint;
    internal event Action<CalloutShape?>? ShapePicked;
    internal event Action<TextBoxPreset>? StylePicked;

    public TextAppearancePicker()
    {
        InitializeComponent();
        var template = (DataTemplate)Resources["ChipPreview"];
        foreach (SegmentedItem chip in StyleGroup.Items) chip.Content = template.LoadContent();
        // Segmented remembers its first pre-template index, including in recycled dialogs.
        // Reassert the actual selection (including no chip for a custom style) after loading.
        StyleGroup.Loaded += (_, _) => { _isSyncing = true; SelectMatchingChip(); _isSyncing = false; };
    }

    internal void Configure(string prefix, bool showNames)
    {
        foreach (var (group, id) in new[] { (ShapeGroup, "CalloutShape"), (StyleGroup, "StyleChoice") })
        {
            AutomationProperties.SetAutomationId(group, prefix + id);
            foreach (SegmentedItem item in group.Items)
                AutomationProperties.SetAutomationId(item, prefix + id + item.Tag);
        }
        foreach (SegmentedItem item in ShapeGroup.Items)
            ((StackPanel)item.Content).Children[1].Visibility = showNames ? Visibility.Visible : Visibility.Collapsed;
    }

    internal TextBoxPreset Show(CalloutShape? shape, TextBoxStyle style, Color ink, Color key, double fontSize)
    {
        _isSyncing = true;
        ShapeGroup.SelectedIndex = shape.HasValue ? (int)shape + 1 : 0;
        _matching = CalloutAppearance.MatchingChip(shape, style, ink, key, fontSize);
        _isPinned = false;
        var paint = (key, fontSize >= TextBoxStyle.LargeTextSize);
        for (var i = 0; i < StyleGroup.Items.Count; i++)
        {
            var chip = (SegmentedItem)StyleGroup.Items[i];
            var preset = (TextBoxPreset)i;
            chip.Visibility = preset == TextBoxPreset.Plain && shape.HasValue ? Visibility.Collapsed : Visibility.Visible;
            var appearance = TextBoxStyle.Resolve(preset, key, fontSize);
            if (_matching == preset && style.Overrides == TextStyleOverrides.All)
                _isPinned = style.Padding == appearance.Style.Padding && style.CornerRadius == appearance.Style.CornerRadius;
            var preview = (Grid)chip.Content;
            // These brushes only depend on the accent and contrast size threshold.
            if (_previewPaint != paint)
            {
                var box = (Border)preview.FindName("SampleBox");
                box.Background = new SolidColorBrush(appearance.Style.BackgroundColor);
                box.BorderBrush = new SolidColorBrush(appearance.Style.BorderColor);
                box.BorderThickness = new Thickness(appearance.Style.BorderWidth);
                ((TextBlock)box.Child).Foreground = new SolidColorBrush(appearance.TextColor);
            }
            ((Border)preview.FindName("SelectedMark")).Visibility = _matching == preset ? Visibility.Visible : Visibility.Collapsed;
        }
        _previewPaint = paint;
        SelectMatchingChip();
        CustomLabel.Visibility = _matching == TextBoxPreset.Custom ? Visibility.Visible : Visibility.Collapsed;
        _isSyncing = false;
        return _matching;
    }

    private void SelectMatchingChip() => StyleGroup.SelectedIndex = _matching == TextBoxPreset.Custom ? -1 : (int)_matching;

    private void OnShapeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_isSyncing && !ShapeGroup.IsApplyingTemplate && ShapeGroup.SelectedIndex >= 0)
            ShapePicked?.Invoke(ShapeGroup.SelectedIndex == 0 ? null : (CalloutShape)(ShapeGroup.SelectedIndex - 1));
    }

    private void OnStyleChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_isSyncing && !StyleGroup.IsApplyingTemplate && StyleGroup.SelectedIndex >= 0)
            StylePicked?.Invoke((TextBoxPreset)StyleGroup.SelectedIndex);
    }

    private void OnStyleClick(object sender, ItemClickEventArgs args)
    {
        // A click can pin the active starter or reapply a chip at the current font size.
        if (!_isSyncing && !_isPinned && StyleGroup.SelectedItem is SegmentedItem selected
            && (ReferenceEquals(args.ClickedItem, selected) || ReferenceEquals(args.ClickedItem, selected.Content)))
            StylePicked?.Invoke((TextBoxPreset)StyleGroup.SelectedIndex);
    }

    private void OnGroupKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var group = (StudioSegmented)sender;
        var choices = group.Items.Cast<SegmentedItem>().Where(i => i.Visibility == Visibility.Visible).ToArray();
        var index = Array.IndexOf(choices, group.SelectedItem as SegmentedItem);
        if (e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Home or VirtualKey.End)
        {
            index = e.Key switch
            {
                VirtualKey.Home => 0, VirtualKey.End => choices.Length - 1,
                VirtualKey.Left => index <= 0 ? choices.Length - 1 : index - 1,
                _ => (index + 1) % choices.Length,
            };
            group.SelectedItem = choices[index];
            choices[index].Focus(FocusState.Keyboard);
            e.Handled = true;
        }
        else if (group == StyleGroup && index >= 0 && e.Key is VirtualKey.Space or VirtualKey.Enter)
        {
            StylePicked?.Invoke((TextBoxPreset)group.SelectedIndex);
            e.Handled = true;
        }
    }
}
