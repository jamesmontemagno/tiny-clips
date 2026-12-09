using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// The bottom of the Studio window: play and pause, the two frame steps, the time, the buttons
/// that split the scene, add a zoom, start a cut and change the speed, and the two that trim at
/// the playhead; and under them the scene lane, the zoom lane, the cut lane, the speed lane, the
/// annotation lane and the trim bar.
/// </summary>
public sealed partial class StudioTimeline : UserControl
{
    public StudioTimeline(StudioViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        SceneLaneHost.Child = new StudioSceneLane(viewModel);
        ZoomLaneHost.Child = new StudioZoomLane(viewModel);
        CutLaneHost.Child = new StudioCutLane(viewModel);
        SpeedLaneHost.Child = new StudioSpeedLane(viewModel);
        AnnotationLaneHost.Child = new StudioAnnotationLane(viewModel);
        SilenceLaneHost.Child = new StudioSoundLane(viewModel);
        ClipStrip = new StudioClipStripView(viewModel);
        ClipStripHost.Child = ClipStrip;
        StudioGlyphRow.Attach(TransportRow);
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

    private XamlRoot? _root;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        _root = XamlRoot;
        _root.Changed += OnRootChanged;
        UpdateTrimBar();
        UpdateMinimumDetailHeight();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        if (_root is not null) _root.Changed -= OnRootChanged;
        _root = null;
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitAudioTimeline();

    private void FitAudioTimeline()
    {
        // Keep the transport, inspector and picture usable even with every detail lane and two waveforms.
        LaneViewport.MaxHeight = _root is not null && ViewModel.HasAudioTimeline
            ? Math.Max(180, _root.Size.Height - 400) : double.PositiveInfinity;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            UpdateTrimBar();
            UpdateMinimumDetailHeight();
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

    private void UpdateMinimumDetailHeight()
    {
        FitAudioTimeline();
        DetailLanesStack.MinHeight = ViewModel.Manifest is { } project
            ? StudioTimelineLayout.MinimumDetailHeight(
                project,
                LaneHeight,
                TrimBar.Height,
                DetailLanesStack.Spacing)
            : 0;
    }

    private double LaneHeight(StudioTimelineLane lane) => lane switch
    {
        StudioTimelineLane.Scene => ChildHeight(SceneLaneHost),
        StudioTimelineLane.Zoom => ChildHeight(ZoomLaneHost),
        StudioTimelineLane.Cut => ChildHeight(CutLaneHost),
        StudioTimelineLane.Speed => ChildHeight(SpeedLaneHost),
        StudioTimelineLane.Annotate => ChildHeight(AnnotationLaneHost),
        StudioTimelineLane.Silence => ChildHeight(SilenceLaneHost),
        _ => 0,
    };

    private static double ChildHeight(Border host) =>
        host.Child is FrameworkElement element ? element.Height : 0;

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
