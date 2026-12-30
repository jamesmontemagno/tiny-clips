using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.Core.Studio;
using Windows.System;

namespace TinyClips.App.Views.Studio;

// The Canvas button's flyout: the shape and the base resolution of the whole project in one
// place, as the Mac's Canvas menu has them. An aspect ratio or a resolution is chosen as it is
// clicked and the flyout stays open for the other; only a custom size is typed and applied.
public sealed partial class StudioWindow
{
    // The rows of the resolution list, in the order of the markup. The last two are not a size
    // of their own: Match source is no size at all, and Custom is the one that is typed.
    private static readonly StudioCanvasDimensions?[] CanvasSizes =
    [
        StudioCanvasDimensions.FullHD,
        new(1280, 720),
        new(3840, 2160),
        new(1080, 1920),
        new(1080, 1080),
        null,
    ];

    private const int CanvasMatchSourceRow = 5;
    private const int CanvasCustomRow = 6;

    // Custom was clicked and no other size has been chosen since, whatever the project's size is.
    private bool _canvasCustomChosen;

    // The two lists are marked from the project's own choices, which is not a choice made in them.
    private bool _showingCanvasChoices;

    private void OnCanvasOpening(object sender, object args)
    {
        _canvasCustomChosen = false;
        var size = ViewModel.BaseCanvasSize ?? StudioCanvasDimensions.FullHD;
        CustomCanvasWidth.Text = size.Width.ToString();
        CustomCanvasHeight.Text = size.Height.ToString();
        ShowCanvasChoices();
    }

    // A row is chosen by selecting it: a click, Space or Enter on it, or a screen reader's Select.
    private void OnCanvasAspectChosen(object sender, SelectionChangedEventArgs args)
    {
        if (_showingCanvasChoices)
        {
            return;
        }

        if (ViewModel.IsEditable && TagOf(args) is { } aspect)
        {
            ViewModel.CanvasAspectIndex = aspect;
        }

        ShowCanvasChoices();
    }

    private void OnCanvasSizeChosen(object sender, SelectionChangedEventArgs args)
    {
        if (_showingCanvasChoices)
        {
            return;
        }

        if (!ViewModel.IsEditable || TagOf(args) is not { } row)
        {
            ShowCanvasChoices();
            return;
        }

        if (row == CanvasCustomRow)
        {
            _canvasCustomChosen = true;
            ShowCanvasChoices();
            CustomCanvasFields.UpdateLayout();
            if (CustomCanvasWidth.Focus(FocusState.Keyboard))
            {
                CustomCanvasWidth.SelectAll();
            }

            return;
        }

        _canvasCustomChosen = false;
        ViewModel.SetCanvasSize(CanvasSizes[row]);
        ShowCanvasChoices();
    }

    private static int? TagOf(SelectionChangedEventArgs args) =>
        args.AddedItems.FirstOrDefault() is ListViewItem { Tag: string tag } && int.TryParse(tag, out var value) ? value : null;

    private void OnCanvasDimensionChanged(object sender, TextChangedEventArgs args) => UpdateCanvasApply();

    private void OnCanvasDimensionKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter && ApplyCanvasSize.IsEnabled)
        {
            args.Handled = true;
            ApplyCustomCanvasSize();
        }
    }

    private void OnApplyCanvasSize(object sender, RoutedEventArgs args) => ApplyCustomCanvasSize();

    private void ApplyCustomCanvasSize()
    {
        if (!ViewModel.IsEditable || !TryGetCustomCanvasSize(out var size))
        {
            return;
        }

        _canvasCustomChosen = false;
        ViewModel.SetCanvasSize(size);
        CanvasFlyout.Hide();
    }

    private bool TryGetCustomCanvasSize(out StudioCanvasDimensions size)
    {
        if (int.TryParse(CustomCanvasWidth.Text, out var width)
            && int.TryParse(CustomCanvasHeight.Text, out var height)
            && StudioCanvasDimensions.IsValidDimension(width)
            && StudioCanvasDimensions.IsValidDimension(height))
        {
            size = new(width, height);
            return true;
        }

        size = StudioCanvasDimensions.FullHD;
        return false;
    }

    private void UpdateCanvasApply()
    {
        if (ApplyCanvasSize is not null)
        {
            ApplyCanvasSize.IsEnabled = TryGetCustomCanvasSize(out _);
        }
    }

    // Which row of the resolution list is the project's size.
    private int GetCanvasSizeRow()
    {
        if (_canvasCustomChosen)
        {
            return CanvasCustomRow;
        }

        if (ViewModel.BaseCanvasSize is not { } size)
        {
            return CanvasMatchSourceRow;
        }

        var row = Array.FindIndex(CanvasSizes, preset => preset is { } known && known.Width == size.Width && known.Height == size.Height);
        return row < 0 ? CanvasCustomRow : row;
    }

    // Shows the project's choices on both lists: the one it has is selected and has the check.
    private void ShowCanvasChoices()
    {
        _showingCanvasChoices = true;
        try
        {
            MarkCanvasChoice(CanvasAspectList, ViewModel.CanvasAspectIndex);
            MarkCanvasChoice(CanvasSizeList, GetCanvasSizeRow());
        }
        finally
        {
            _showingCanvasChoices = false;
        }

        var row = GetCanvasSizeRow();

        // A size that no row names is the Custom row's, and the row says what it is.
        var label = AppText.Get("StudioCustomSize.Text");
        var name = AppText.Get("StudioCustomSizeName");
        if (!_canvasCustomChosen && row == CanvasCustomRow && ViewModel.BaseCanvasSize is { } size)
        {
            label = AppText.Format("StudioCustomDimensions", size.Width, size.Height);
            name = AppText.Format("StudioCustomDimensionsName", size.Width, size.Height);
        }

        CanvasCustomLabel.Text = label;
        AutomationProperties.SetName((ListViewItem)CanvasSizeList.Items[CanvasCustomRow], name);

        CustomCanvasFields.Visibility = row == CanvasCustomRow ? Visibility.Visible : Visibility.Collapsed;
        UpdateCanvasApply();
    }

    private static void MarkCanvasChoice(ListView list, int current)
    {
        list.SelectedIndex = current;
        for (var index = 0; index < list.Items.Count; index++)
        {
            if (list.Items[index] is ListViewItem { Content: Grid row })
            {
                row.Children[row.Children.Count - 1].Visibility = index == current ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }
}
