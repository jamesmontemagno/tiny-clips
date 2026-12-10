using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Controls.Studio;

/// <summary>The transport and clip strip, scrollable narration and editing lanes, and pinned trim bar.</summary>
public sealed partial class StudioTimeline : UserControl
{
    public StudioTimeline(StudioViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        AddLane(SceneLaneHost, new StudioSceneLane(viewModel), StudioGlyphs.ShowScene);
        AddLane(ZoomLaneHost, new StudioZoomLane(viewModel), StudioGlyphs.AddZoom);
        AddLane(CutLaneHost, new StudioCutLane(viewModel), StudioGlyphs.AddCut);
        AddLane(SpeedLaneHost, new StudioSpeedLane(viewModel), StudioGlyphs.AddSpeed);
        AddLane(AnnotationLaneHost, new StudioAnnotationLane(viewModel), StudioInspectorPanels.GetGlyph(StudioInspectorPanel.Annotate));
        AddLane(SilenceLaneHost, new StudioSoundLane(viewModel), StudioGlyphs.AddSilence);
        PastEndNarration.Height = StudioTimelineLayout.RowHeight;
        AddTrackIcon(PastEndNarration, StudioGlyphs.AddNarration, "Narration");
        AddTrackIcon(TrimRow, "\uE78A", "Trim selected clip");
        ClipStrip = new StudioClipStripView(viewModel);
        ClipStripHost.Child = ClipStrip;
        StudioGlyphRow.Attach(TransportRow, allowIconOnly: true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public StudioViewModel ViewModel { get; }

    /// <summary>The clips of the project, which the window brings videos into.</summary>
    internal StudioClipStripView ClipStrip { get; }

    /// <summary>Puts keyboard focus on Play, where Space and the arrow keys are closest to hand.</summary>
    public bool FocusPlayButton() => PlayPauseButton.Focus(FocusState.Programmatic);

    /// <summary>Puts keyboard focus on the button that hides the timeline, for when the bar that showed it has gone.</summary>
    public bool FocusHideButton() => HideTimelineButton.Focus(FocusState.Programmatic);

    /// <summary>
    /// What a key did may have emptied the lane that had the keyboard focus: Delete on its last
    /// block, or Undo of the first one. The lane is then gone, and the focus goes to Play and not to
    /// whatever comes next in the window, so the keyboard stays with the timeline.
    /// </summary>
    internal void KeepFocusAfterKey(StudioLane? held)
    {
        if (held?.Parent is UIElement { Visibility: Visibility.Collapsed })
        {
            PlayPauseButton.Focus(FocusState.Keyboard);
        }
    }

    private int _narrationRows;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdateTrimBar();
        UpdateLanes();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) =>
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            UpdateTrimBar();
            UpdateLanes();
        }
        else if (e.PropertyName == nameof(StudioViewModel.PlayheadText))
        {
            // Raised with the playhead, after it: both are current by now.
            TrimBar.UpdatePlayhead(ViewModel.Playhead, ViewModel.PlayheadText);
        }
    }

    // The bar is given what the editor holds after every change, so a handle that was asked for
    // a place it did not get, as it can be once there are cuts, shows where it really is.
    private void UpdateTrimBar() =>
        TrimBar.Update(
            ViewModel.SourceDuration,
            ViewModel.TrimStart,
            ViewModel.TrimEnd,
            ViewModel.KeptSegments,
            ViewModel.Playhead,
            ViewModel.FrameDuration,
            ViewModel.TrimStep,
            ViewModel.TrimStartText,
            ViewModel.TrimEndText,
            ViewModel.PlayheadText);

    // Keep the label outside the track: drags, handles and playheads share the same origin and width.
    internal static void AddTrackIcon(Grid row, string glyph, string title)
    {
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(StudioTimelineLayout.IconColumnWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new FontIcon { Glyph = glyph, FontSize = 14 };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        ToolTipService.SetToolTip(icon, title);
        row.Children.Add(icon);
    }

    private static void AddLane(Grid row, StudioLane lane, string glyph)
    {
        row.Height = StudioTimelineLayout.RowHeight;
        AddTrackIcon(row, glyph, AutomationProperties.GetName(lane));
        Grid.SetColumn(lane, 1);
        row.Children.Add(lane);
    }

    private void UpdateLanes()
    {
        var count = ViewModel.NarrationRows.Count;
        while (_narrationRows > count) LanesStack.Children.RemoveAt(--_narrationRows);
        while (_narrationRows < count)
        {
            var row = new Grid();
            AddLane(row, new StudioSoundLane(ViewModel, _narrationRows), StudioGlyphs.AddNarration);
            LanesStack.Children.Insert(_narrationRows, row);
            _narrationRows++;
        }
        var pastEnd = count == 0 && ViewModel.Narrations.Length > 0;
        PastEndNarration.Visibility = pastEnd ? Visibility.Visible : Visibility.Collapsed;
        var project = ViewModel.ClipStrip.Count > 1 ? ViewModel.Manifest : ViewModel.Project;
        LaneViewport.Height = project is null ? 0 : StudioTimelineLayout.ViewportHeight(project, pastEnd ? 1 : count);
        LaneViewport.Visibility = LaneViewport.Height > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count > 0) _ = ViewModel.LoadNarrationPeaksAsync();
    }

    private void OnPastEndNarrationClick(object sender, RoutedEventArgs e) => ViewModel.SelectSound(ViewModel.Narrations[0].Id);

    private void OnClipMenuOpening(object sender, object e)
    {
        if (ClipStrip.Track.SelectedItem is { } clip)
        {
            ClipStrip.Track.FillClipMenu((MenuFlyout)sender, clip);
        }
    }

    // A paused playhead goes on to where the new scene has been entered, and no scene can be
    // split again that close to its end. Split is then switched off by what it did. The focus
    // goes to the next button that adds something, and where none of them works back to Play
    // rather than on to the two buttons that trim.
    private void OnSplitSceneClick(object sender, RoutedEventArgs e)
    {
        var focus = StudioFocus.StateOf(sender);
        ViewModel.SplitSceneAtPlayhead();
        if (!ViewModel.CanSplitSceneAtPlayhead)
        {
            StudioFocus.Move(focus, AddZoomButton, AddCutButton, AddSpeedButton, PlayPauseButton);
        }
    }

    private void OnTrimGestureStarted(object? sender, EventArgs e) => ViewModel.BeginGesture();

    private void OnTrimGestureCompleted(object? sender, EventArgs e) => ViewModel.EndGesture();

    private void OnTrimStartRequested(object? sender, double sourceTime) => ViewModel.SetTrimStart(sourceTime);

    private void OnTrimEndRequested(object? sender, double sourceTime) => ViewModel.SetTrimEnd(sourceTime);

    private void OnScrubRequested(object? sender, double sourceTime) => ViewModel.Scrub(sourceTime);
}
