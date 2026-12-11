using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// Add clip and the scrollable clip track, with a project playhead below for multi-clip or narrated videos.
/// The window owns the pickers and the recorder.
/// </summary>
public sealed partial class StudioClipStripView : UserControl
{
    private readonly StudioViewModel _viewModel;
    private readonly StudioClipTrack _track;
    private readonly DropDownButton _addButton;
    private readonly ProgressBar _progress;
    private readonly Slider _playhead;
    private readonly Grid _playheadRow = new() { Visibility = Visibility.Collapsed };
    private MenuFlyoutItem? _recordItem;
    private MenuFlyoutItem? _recordAtPlayheadItem;
    private bool _isUpdatingPlayhead;

    internal StudioClipStripView(StudioViewModel viewModel, FrameworkElement navigation)
    {
        _viewModel = viewModel;
        _track = new StudioClipTrack(viewModel);
        _track.AddRequested += (_, request) => AddRequested?.Invoke(this, request);
        IsTabStop = false;

        _addButton = new DropDownButton
        {
            Content = "Add clip",
            Flyout = BuildAddMenu(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        };
        AutomationProperties.SetName(_addButton, "Add clip");
        AutomationProperties.SetAutomationId(_addButton, "StudioAddClipButton");
        AutomationProperties.SetHelpText(_addButton, "Add a video to the end of the timeline, or at the playhead.");
        ToolTipService.SetToolTip(_addButton, "Add a video, or record another segment");

        _progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_progress, "Adding clips");
        AutomationProperties.SetAutomationId(_progress, "StudioClipAddProgress");

        _playhead = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            StepFrequency = 0.01,
            SmallChange = 0.1,
            LargeChange = 1,
            ThumbToolTipValueConverter = SecondsConverter.Instance,
        };
        AutomationProperties.SetName(_playhead, "Project playhead");
        AutomationProperties.SetAutomationId(_playhead, "StudioProjectPlayheadSlider");
        AutomationProperties.SetHelpText(_playhead, "Move the playhead along the whole timeline, across clips.");
        _playhead.ValueChanged += OnPlayheadChanged;
        StudioTimeline.AddTrackIcon(_playheadRow, "\uE916", AutomationProperties.GetName(_playhead));
        Grid.SetColumn(_playhead, 1);
        _playheadRow.Children.Add(_playhead);

        var strip = new Grid { ColumnSpacing = 8 };
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_track, 1);
        Grid.SetColumn(navigation, 2);
        strip.Children.Add(_addButton);
        strip.Children.Add(_track);
        strip.Children.Add(navigation);
        Content = new StackPanel
        {
            Spacing = 6,
            Children = { strip, _progress, _playheadRow },
        };

        Loaded += (_, _) =>
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            Refresh();
        };
        Unloaded += (_, _) => _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    /// <summary>The window is asked to bring videos into the timeline: from a picker, the Library, a take or a drop.</summary>
    internal event EventHandler<StudioClipAddRequest>? AddRequested;

    /// <summary>Whether the window can record another segment now. It is asked each time the menu opens.</summary>
    internal Func<bool>? CanRecordSegment { get; set; }

    internal StudioClipTrack Track => _track;

    /// <summary>Puts the keyboard's focus on the selected clip.</summary>
    internal bool FocusSelectedClip() => _track.FocusSelected();

    private MenuFlyout BuildAddMenu()
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) => UpdateAddMenu();
        AddItems(menu.Items, atPlayhead: false);
        menu.Items.Add(new MenuFlyoutSeparator());
        var insert = new MenuFlyoutSubItem { Text = "Insert at playhead" };
        AutomationProperties.SetAutomationId(insert, "StudioClipInsertMenuItem");
        AddItems(insert.Items, atPlayhead: true);
        menu.Items.Add(insert);
        return menu;
    }

    private void AddItems(IList<MenuFlyoutItemBase> items, bool atPlayhead)
    {
        var prefix = atPlayhead ? "StudioClipInsert" : "StudioClipAdd";
        items.Add(CreateItem("Video file\u2026", prefix + "File", StudioClipAddSource.Files, atPlayhead));
        items.Add(CreateItem("From Clips Library\u2026", prefix + "Library", StudioClipAddSource.Library, atPlayhead));
        var record = CreateItem("Record another segment\u2026", prefix + "Record", StudioClipAddSource.Recording, atPlayhead);
        if (atPlayhead)
        {
            _recordAtPlayheadItem = record;
        }
        else
        {
            _recordItem = record;
        }

        items.Add(record);
    }

    private MenuFlyoutItem CreateItem(string text, string automationId, StudioClipAddSource source, bool atPlayhead)
    {
        var item = new MenuFlyoutItem { Text = text };
        AutomationProperties.SetAutomationId(item, automationId);
        item.Click += (_, _) =>
        {
            // The playhead is read when the item is chosen, not when the menu opened.
            var placement = atPlayhead
                ? StudioClipPlacement.AtProjectTime(_viewModel.ProjectPlayhead)
                : StudioClipPlacement.End;
            AddRequested?.Invoke(this, new StudioClipAddRequest(source, placement));
        };
        return item;
    }

    private void UpdateAddMenu()
    {
        var canRecord = CanRecordSegment?.Invoke() ?? false;
        if (_recordItem is not null)
        {
            _recordItem.IsEnabled = canRecord;
        }

        if (_recordAtPlayheadItem is not null)
        {
            _recordAtPlayheadItem.IsEnabled = canRecord;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case null or "":
            case nameof(StudioViewModel.ClipStrip):
            case nameof(StudioViewModel.SelectedClip):
            case nameof(StudioViewModel.IsAddingClips):
                Refresh();
                break;
            case nameof(StudioViewModel.ProjectPlayhead):
            case nameof(StudioViewModel.PlayheadText):
                UpdatePlayhead();
                break;
        }
    }

    private void Refresh()
    {
        _track.Update();
        _addButton.IsEnabled = _viewModel.CanAddClips && !_viewModel.IsAddingClips;
        _progress.Visibility = _viewModel.IsAddingClips ? Visibility.Visible : Visibility.Collapsed;
        _playheadRow.Visibility = _viewModel.ClipStrip.Count > 1 || _viewModel.Narrations.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        UpdatePlayhead();
    }

    private void UpdatePlayhead()
    {
        if (_playheadRow.Visibility != Visibility.Visible)
        {
            return;
        }

        _isUpdatingPlayhead = true;
        try
        {
            _playhead.Maximum = Math.Max(_viewModel.ProjectDuration, _playhead.StepFrequency);
            _playhead.Value = Math.Clamp(_viewModel.ProjectPlayhead, 0, _playhead.Maximum);
        }
        finally
        {
            _isUpdatingPlayhead = false;
        }
    }

    private void OnPlayheadChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isUpdatingPlayhead)
        {
            _viewModel.ScrubProject(e.NewValue);
        }
    }

    private sealed class SecondsConverter : Microsoft.UI.Xaml.Data.IValueConverter
    {
        public static readonly SecondsConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, string language) =>
            StudioEditorModel.FormatTime(System.Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture));

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            throw new NotSupportedException();
    }
}
