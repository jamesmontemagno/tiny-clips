using Microsoft.UI.Xaml;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// One highlight on the Studio Highlights lane: a band in its color with its letter, or its
/// step's number, and its name, and a mark at an end where it goes on into another clip.
/// </summary>
public sealed partial class StudioHighlightBlock : StudioRangeBlock
{
    // Below these widths the name, and then the letter, would not fit inside the band.
    private const double TagMinimumWidth = 26;
    private const double NameMinimumWidth = 64;

    private int _colorIndex = -1;

    internal StudioHighlightBlock(StudioLane lane)
        : base(lane, "StudioHighlight_", "highlight", "where")
    {
        InitializeComponent();
        Loaded += (_, _) => ShowColor(force: true);
    }

    /// <summary>Shows a highlight in a band of the given width.</summary>
    internal void Update(int index, StudioHighlightLaneItem highlight, double width, bool isSelected)
    {
        var item = highlight.Item;
        TagText.Text = item.Tag;
        NameText.Text = item.Name;
        TagPlate.Visibility = width >= TagMinimumWidth ? Visibility.Visible : Visibility.Collapsed;
        NameText.Visibility = width >= NameMinimumWidth ? Visibility.Visible : Visibility.Collapsed;
        ContinuesBeforeMark.Visibility = highlight.Band.ContinuesBefore ? Visibility.Visible : Visibility.Collapsed;
        ContinuesAfterMark.Visibility = highlight.Band.ContinuesAfter ? Visibility.Visible : Visibility.Collapsed;
        _colorIndex = item.ColorIndex;
        ShowColor(force: false);
        ShowHandles(BlockHandles, width);
        Show(index, StudioViewModel.DescribeHighlight(item), isSelected);
    }

    private int _shownColor = -1;

    private void ShowColor(bool force)
    {
        if (_colorIndex < 0 || (!force && _shownColor == _colorIndex)) return;
        _shownColor = _colorIndex;
        VisualStateManager.GoToState(this, $"Color{_colorIndex % StudioProjectHighlights.ColorCount}", false);
    }
}
