using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using Windows.System;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// The transport and clip strip, the selected highlight's bar, scrollable narration and editing
/// lanes, and the pinned Highlights lane and trim bar.
/// </summary>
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
        AddTrackIcon(PastEndNarration, StudioGlyphs.AddNarration, AppText.Get("LaneUINarrationMusic"));
        AddTrackIcon(TrimRow, "\uE78A", AppText.Get("LaneUITrimClip"));
        InitializeHighlights();
        ClipStrip = new StudioClipStripView(viewModel, CreateNavigation());
        LanesStack.PointerWheelChanged += OnTrackWheel;
        TrimBar.PointerWheelChanged += OnTrackWheel;
        TrimBar.ScrubScrollRequested += pages =>
        {
            _viewport.Pan(pages);
            ApplyViewport();
        };
        TrimBar.RevealRequested += time =>
        {
            _viewport.RevealSource(time);
            ApplyViewport();
        };
        ClipStripHost.Child = ClipStrip;
        StudioGlyphRow.Attach(TransportRow, allowIconOnly: true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public StudioViewModel ViewModel { get; }

    public static string PlaybackName(bool playing) => playing ? AppText.Get("TrimPause") : AppText.Get("LaneUIPlayVideo");

    public static string FrameHelp(bool planOnly) =>
        planOnly ? AppText.Get("LaneUIFrameNeedsVideo") : AppText.Get("LaneUIFrameActions");

    public static string TimeName(string time) => AppText.Format("LaneUITimeName", time);

    public static string ToggleName(bool expanded) =>
        expanded ? AppText.Get("LaneUIHideTimeline") : AppText.Get("LaneUIShowTimeline");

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
        else if (held is StudioHighlightLane { IsTabStop: false })
        {
            // The Highlights lane stays, but with nothing on it, it is no stop; its button to start one is.
            FocusHighlightLane();
        }
    }

    private readonly StudioTimelineViewport _viewport = new();
    private readonly Button _earlier = new(), _later = new(), _zoomOut = new(), _zoomIn = new(), _fit = new();
    private readonly StudioSlider _scale = new()
    {
        Width = 116, StepFrequency = 0.01, SmallChange = 0.25, LargeChange = 1,
        IsThumbToolTipEnabled = false,
    };
    private bool _updatingScale;
    private int _narrationRows;
    private int _musicRowStart;

    private StackPanel CreateNavigation()
    {
        var navigation = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var pan = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
        var zoom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
        var title = new TextBlock
        {
            Text = AppText.Get("LaneUITimelineZoom"),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAccessibilityView(title, AccessibilityView.Raw);
        AutomationProperties.SetHelpText(_scale, AppText.Get("LaneUIZoomHint"));
        pan.Children.Add(title);
        navigation.Children.Add(pan);
        navigation.Children.Add(zoom);
        AutomationProperties.SetAutomationId(navigation, "StudioTimelineNavigation");
        static void Add(StackPanel row, Button button, string id, string name, string glyph, string tip, Action click)
        {
            button.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
            button.Content = new FontIcon { Glyph = glyph, FontSize = 12 };
            button.Padding = new Thickness(0);
            button.Width = 28;
            button.Height = 24;
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, tip);
            button.Click += (_, _) => click();
            row.Children.Add(button);
        }
        Add(pan, _earlier, "StudioTimelineEarlierButton", AppText.Get("LaneUIEarlier"), "\uE76B", AppText.Get("LaneUIEarlierHelp"), () => Pan(-0.75));
        Add(pan, _later, "StudioTimelineLaterButton", AppText.Get("LaneUILater"), "\uE76C", AppText.Get("LaneUILaterHelp"), () => Pan(0.75));
        Add(pan, _fit, "StudioTimelineFitButton", AppText.Get("LaneUIFit"), "\uE740", AppText.Get("LaneUIFitHelp"), () => Zoom(0));
        Add(zoom, _zoomOut, "StudioTimelineZoomOutButton", AppText.Get("LaneUIZoomOut"), "\uE738", AppText.Get("LaneUIZoomOutHelp"), () => Zoom(_viewport.Level - 1));
        AutomationProperties.SetAutomationId(_scale, "StudioTimelineZoom");
        AutomationProperties.SetName(_scale, AppText.Get("LaneUITimelineZoom"));
        _scale.ValueChanged += (_, args) => { if (!_updatingScale) Zoom(args.NewValue); };
        // Preserve the native 32-DIP slider template and its thumb inside the compact row.
        zoom.Children.Add(new Viewbox { Width = 88, Height = 24, Child = _scale });
        Add(zoom, _zoomIn, "StudioTimelineZoomInButton", AppText.Get("LaneUIZoomIn"), "\uE710", AppText.Get("LaneUIZoomInHelp"), () => Zoom(_viewport.Level + 1));
        return navigation;
    }

    private bool CanNavigate => ViewModel.IsTimelineExpanded && ViewModel.IsEditable && !ViewModel.IsPlanOnly && !ViewModel.IsInGesture
        && !TrimBar.IsTracking && !Lanes().Any(lane => lane.IsTracking);

    internal bool RunZoomAction(StudioShortcutAction action)
    {
        if (!CanNavigate) return false;
        Zoom(action switch
        {
            StudioShortcutAction.ZoomTimelineIn => _viewport.Level + 1,
            StudioShortcutAction.ZoomTimelineOut => _viewport.Level - 1,
            _ => 0,
        });
        return true;
    }

    private void Zoom(double level, double? anchor = null)
    {
        if (!CanNavigate) return;
        _viewport.Zoom(level, anchor);
        ApplyViewport();
    }

    private void Pan(double pages)
    {
        if (!CanNavigate) return;
        _viewport.Pan(pages);
        ApplyViewport();
    }

    private void OnTrackWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(TrimBar);

        // The pinned rows do not scroll up and down, so a plain wheel over them scrolls in time.
        e.Handled = HandleWheel(point.Position.X, point.Properties.MouseWheelDelta, point.Properties.IsHorizontalMouseWheel,
            ReferenceEquals(sender, TrimBar) || ReferenceEquals(sender, HighlightLane), e.KeyModifiers);
    }

    internal bool HandleWheel(double x, int wheelDelta, bool horizontal, bool overTrim, VirtualKeyModifiers modifiers)
    {
        if (x < 0 || !CanNavigate) return false;
        var width = StudioTimelineMetrics.GetUsableWidth(TrimBar.ActualWidth);
        var delta = wheelDelta / 120.0;
        if (modifiers.HasFlag(VirtualKeyModifiers.Control))
            Zoom(_viewport.Level + delta * 0.5, (x - StudioTimelineMetrics.EdgeInset) / width);
        else if (_viewport.Level > 0 && (overTrim || horizontal || modifiers.HasFlag(VirtualKeyModifiers.Shift)))
            Pan((horizontal ? delta : -delta) * 64 / width);
        else return false;
        return true;
    }

    private void OnPinch(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        if (e.Delta.Scale <= 0 || e.Delta.Scale == 1 || !CanNavigate) return;
        var x = DetailTracks.TransformToVisual(TrimBar).TransformPoint(e.Position).X;
        Zoom(_viewport.Level + Math.Log2(e.Delta.Scale),
            (x - StudioTimelineMetrics.EdgeInset) / StudioTimelineMetrics.GetUsableWidth(TrimBar.ActualWidth));
        e.Handled = true;
    }

    private IEnumerable<StudioLane> Lanes() =>
        LanesStack.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<StudioLane>()).Append(HighlightLane);

    private void UpdateViewport(bool refresh)
    {
        var source = _viewport.Source;
        var narration = _viewport.Narration;
        _viewport.Update(new(ViewModel.SelectedClipId, ViewModel.SourceDuration,
            _narrationRows > 0 ? ViewModel.ProjectDuration : 0, ViewModel.Playhead, ViewModel.ProjectPlayhead, ViewModel.IsPlaying),
            ViewModel.IsInGesture);
        if (refresh || _viewport.Source != source || _viewport.Narration != narration) ApplyViewport();
    }

    private void ApplyViewport()
    {
        TrimBar.SetWindow(_viewport.Source);
        foreach (var lane in Lanes()) lane.SetWindow(_viewport);
        _updatingScale = true;
        _scale.Maximum = _viewport.Maximum;
        _scale.Value = _viewport.Level;
        _updatingScale = false;
        _scale.IsEnabled = _viewport.Maximum > 0;
        _zoomOut.IsEnabled = _fit.IsEnabled = _viewport.Level > 0;
        _zoomIn.IsEnabled = _viewport.Level < _viewport.Maximum;
        _earlier.IsEnabled = _viewport.Source.CanScrollBack || _viewport.Narration.CanScrollBack;
        _later.IsEnabled = _viewport.Source.CanScrollForward || _viewport.Narration.CanScrollForward;
        var source = StudioEditorModel.FormatTime(_viewport.Source.Span);
        var visible = _viewport.Narration.Span > 0 && _viewport.Narration.Span != _viewport.Source.Span
            ? AppText.Format("LaneUIVisibleNarration", source, StudioEditorModel.FormatTime(_viewport.Narration.Span))
            : AppText.Format("LaneUIVisible", source);
        _scale.ValueText = visible;
        ToolTipService.SetToolTip(_scale, AppText.Format("LaneUIZoomValue", visible));
    }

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
        if (e.PropertyName == nameof(StudioViewModel.OriginalAudioPeaks))
        {
            TrimBar.SetWaveform(ViewModel.OriginalAudioPeaks, ViewModel.Project);
            return;
        }
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(StudioViewModel.SelectedClipId))
        {
            UpdateTrimBar();
            UpdateLanes();
        }
        else if (e.PropertyName == nameof(StudioViewModel.TrimDraft))
        {
            UpdateTrimBar();
        }
        else if (e.PropertyName == nameof(StudioViewModel.PlayheadText))
        {
            // Raised with the playhead, after it: both are current by now.
            UpdateViewport(refresh: false);
            TrimBar.UpdatePlayhead(ViewModel.Playhead, ViewModel.PlayheadText);
        }
    }

    private void OnMomentsClick(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        foreach (var (index, moment) in ViewModel.MarkedMoments.Index())
        {
            var item = new MenuFlyoutItem { Text = AppText.Format("LaneUIMoment", index + 1, VideoTrimRange.FormatTime(moment.ProjectTime)) };
            item.Click += (_, _) => ViewModel.JumpToMoment(index, moment);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) return;

        menu.Items.Add(new MenuFlyoutSeparator());
        var clear = new MenuFlyoutItem
        {
            Text = AppText.Get("LaneUIClearMarks"),
            Icon = new FontIcon { Glyph = StudioGlyphs.Delete },
        };
        AutomationProperties.SetAutomationId(clear, "StudioClearMarksMenuItem");
        clear.Click += (_, _) =>
        {
            // The button goes away with the last mark, so the focus it had is given to the play button.
            if (ViewModel.ClearMarkedMoments() > 0) PlayPauseButton.Focus(FocusState.Programmatic);
        };
        menu.Items.Add(clear);
        menu.ShowAt(MomentsButton);
    }

    // The bar is given what the editor holds after every change, so a handle that was asked for
    // a place it did not get, as it can be once there are cuts, shows where it really is.
    private void UpdateTrimBar()
    {
        var draft = ViewModel.TrimDraft;
        ShowTrimGuide(draft);
        if (draft is null)
        {
            ViewModel.LoadOriginalAudioPeaks();
            TrimBar.SetWaveform(ViewModel.OriginalAudioPeaks, ViewModel.Project);
            var moments = ViewModel.MarkedMoments;
            MomentsButton.Visibility = moments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            MomentsButton.IsEnabled = ViewModel.IsEditable;
            MomentCount.Text = moments.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
            AutomationProperties.SetItemStatus(MomentsButton, AppText.Count("LaneUIMarks", moments.Count));
            var selected = ViewModel.SelectedClipId ?? StudioTimelineMap.SingleRecordingClipId;
            TrimBar.SetMoments(moments.Where(moment => moment.ClipId == selected).Select(moment => moment.SourceTime).ToArray());
        }
        TrimBar.Update(
            ViewModel.SourceDuration,
            ViewModel.TrimStart,
            ViewModel.TrimEnd,
            ViewModel.KeptSegments,
            draft?.Edge ?? ViewModel.Playhead,
            ViewModel.FrameDuration,
            ViewModel.TrimStep,
            AppText.Format("LaneUISeconds", ViewModel.TrimStart),
            AppText.Format("LaneUISeconds", ViewModel.TrimEnd),
            draft is null ? ViewModel.PlayheadText
                : AppText.Format("LaneUITimeOf", StudioEditorModel.FormatTime(draft.Map.SourceToOutput(draft.Edge)), StudioEditorModel.FormatTime(draft.Map.OutputDuration)));
    }

    // The guide of a drag on any row is drawn through all of them, each at its own clock's time,
    // and on the trim bar, by placing one line in each. Nothing is bound, so a drag still
    // refreshes nothing else.
    private StudioDragGuide? _dragGuide;
    private bool _isTrimGuideShown;

    /// <param name="projectTime">Whether the time is project time, as a narration row's is, rather than source time.</param>
    /// <param name="time">Where the dragged edge is, or null when the drag has ended.</param>
    private void ShowDragGuide(bool projectTime, double? time)
    {
        StudioDragGuide? guide = time is { } at ? ViewModel.GetDragGuide(at, projectTime) : null;
        if (guide == _dragGuide) return;
        _dragGuide = guide;
        foreach (var lane in Lanes()) lane.ShowGuide(guide);
        TrimBar.ShowGuide(guide?.SourceTime);
    }

    private void ShowTrimGuide(StudioTrimDraft? draft)
    {
        if (draft is not null)
        {
            _isTrimGuideShown = true;
            ShowDragGuide(projectTime: false, draft.Edge);
        }
        else if (_isTrimGuideShown)
        {
            _isTrimGuideShown = false;
            ShowDragGuide(projectTime: false, null);
        }
    }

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

    private void AddLane(Grid row, StudioLane lane, string glyph)
    {
        lane.RevealRequested += (projectTime, start, end) =>
        {
            if (CanNavigate && _viewport.RevealSelection(start, end, projectTime)) ApplyViewport();
        };
        lane.GuideRequested += ShowDragGuide;
        lane.ShowGuide(_dragGuide);
        row.Height = StudioTimelineLayout.RowHeight;
        AddTrackIcon(row, glyph, AutomationProperties.GetName(lane));
        Grid.SetColumn(lane, 1);
        row.Children.Add(lane);
    }

    private void UpdateLanes()
    {
        var count = ViewModel.NarrationRows.Count;
        var music = ViewModel.MusicRowStart;
        // A row's name and icon say narration or music. Rebuild them when that boundary moves.
        if (music != _musicRowStart)
        {
            while (_narrationRows > 0) LanesStack.Children.RemoveAt(--_narrationRows);
            _musicRowStart = music;
        }
        while (_narrationRows > count) LanesStack.Children.RemoveAt(--_narrationRows);
        while (_narrationRows < count)
        {
            var row = new Grid();
            var isMusic = _narrationRows >= music;
            AddLane(row, new StudioSoundLane(ViewModel, _narrationRows, isMusic ? _narrationRows - music : null),
                isMusic ? StudioGlyphs.AddMusic : StudioGlyphs.AddNarration);
            LanesStack.Children.Insert(_narrationRows, row);
            _narrationRows++;
        }
        var pastEnd = count == 0 && ViewModel.AudioClips.Length > 0;
        PastEndNarration.Visibility = pastEnd ? Visibility.Visible : Visibility.Collapsed;
        var project = ViewModel.ClipStrip.Count > 1 ? ViewModel.Manifest : ViewModel.Project;
        LaneViewport.Height = project is null ? 0 : StudioTimelineLayout.ViewportHeight(project, pastEnd ? 1 : count);
        LaneViewport.Visibility = LaneViewport.Height > 0 ? Visibility.Visible : Visibility.Collapsed;
        HighlightLane.IsTabStop = ViewModel.LaneHighlights.Count > 0;
        UpdateViewport(refresh: true);
        if (count > 0) _ = ViewModel.LoadNarrationPeaksAsync();
    }

    private void OnPastEndNarrationClick(object sender, RoutedEventArgs e) => ViewModel.SelectSound(ViewModel.AudioClips[0].Id);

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

    /// <summary>Raised when a Frame menu item is chosen. The window hands the frame on.</summary>
    internal event EventHandler<StudioFrameAction>? FrameActionRequested;

    /// <summary>Puts keyboard focus back on the Frame menu, where a frame action came from.</summary>
    internal bool FocusFrameMenu() => FrameMenuButton.Focus(FocusState.Programmatic);

    private void OnAnnotateFrameClick(object sender, RoutedEventArgs e) => FrameActionRequested?.Invoke(this, StudioFrameAction.Annotate);

    private void OnCopyFrameClick(object sender, RoutedEventArgs e) => FrameActionRequested?.Invoke(this, StudioFrameAction.Copy);

    private void OnSaveFrameClick(object sender, RoutedEventArgs e) => FrameActionRequested?.Invoke(this, StudioFrameAction.Save);
}

/// <summary>What the Frame menu does with the finished frame at the playhead.</summary>
internal enum StudioFrameAction
{
    Annotate,
    Copy,
    Save,
}
