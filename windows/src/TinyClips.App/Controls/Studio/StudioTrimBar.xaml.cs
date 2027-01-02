using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TinyClips.Core.Studio;
using Windows.Foundation;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// The whole recording as a bar, in source time. The two handles are where the video starts and
/// ends, the tinted parts between them are what gets exported, with a gap for every cut and for
/// nothing else, and the line is the playhead. Pressing or dragging on the bar moves the playhead.
/// </summary>
/// <remarks>
/// <para>
/// The bar keeps no state of its own. It asks for changes through its events, and whoever owns it
/// calls <see cref="Update"/> with what the editor ended up with.
/// </para>
/// <para>
/// The existing <c>TrimBar</c> of the video trimmer is not used here: it is one element to screen
/// readers, has no adjustable handles with a value in seconds, and does not say when a drag starts
/// and ends, which is what makes a drag one undo step.
/// </para>
/// </remarks>
public sealed partial class StudioTrimBar : UserControl
{
    // The handles sit outside the kept range, so the range itself spans the bar minus both. The
    // lanes above the bar leave the same room at their ends.
    private const double HandleWidth = StudioTimelineMetrics.EdgeInset;
    private const double TrimLargeStepCount = 10;
    private const double DisabledOpacity = 0.4;

    private readonly List<Border> _keptParts = [];
    private readonly List<(double Start, double End)> _keptRuns = [];
    private IReadOnlyList<StudioTimeSegment> _keptSegments = [];
    private StudioTimeWindow _window;
    private double _trimStart;
    private double _trimEnd;
    private double _playhead;
    private double? _guide;
    private StudioTrimThumb? _dragThumb;
    private uint _dragPointerId;
    private double _dragStartX;
    private double _dragStartTime;
    private bool _isScrubbing;
    private uint _scrubPointerId;
    private double _scrubX;
    private double _scrubStartX;
    private double _grabOffset;
    private readonly DispatcherTimer _edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private StudioSourceAudioPeaks? _audioPeaks;
    private StudioProject? _audioProject;
    private IReadOnlyList<double> _moments = [];

    internal void SetMoments(IReadOnlyList<double> moments)
    {
        if (_moments.SequenceEqual(moments)) return;
        _moments = moments;
        DrawMoments();
    }

    private void DrawMoments()
    {
        MomentMarks.Data = null;
        if (_moments.Count == 0 || _window.Span <= 0 || Root.ActualHeight <= 0) return;
        var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        foreach (var time in _moments)
        {
            var fraction = Fraction(time);
            if (fraction is < 0 or > 1) continue;
            var x = HandleWidth + fraction * UsableWidth;
            var flag = new PathFigure { StartPoint = new Point(x - 5, 0), IsClosed = true };
            flag.Segments.Add(new LineSegment { Point = new Point(x + 5, 0) });
            flag.Segments.Add(new LineSegment { Point = new Point(x + 1, 6) });
            flag.Segments.Add(new LineSegment { Point = new Point(x + 1, Root.ActualHeight) });
            flag.Segments.Add(new LineSegment { Point = new Point(x - 1, Root.ActualHeight) });
            flag.Segments.Add(new LineSegment { Point = new Point(x - 1, 6) });
            geometry.Figures.Add(flag);
        }
        MomentMarks.Data = geometry;
    }

    internal void SetWaveform(StudioSourceAudioPeaks? peaks, StudioProject? project)
    {
        if (ReferenceEquals(peaks, _audioPeaks) && ReferenceEquals(project, _audioProject)) return;
        _audioPeaks = peaks;
        _audioProject = project;
        DrawWaveform();
    }

    private void DrawWaveform()
    {
        Waveform.Data = null;
        if (_audioPeaks is null || _audioProject is null || Root.ActualHeight <= 0 || _window.Span <= 0) return;
        var count = Math.Max(1, (int)(UsableWidth / 2));
        var levels = _audioPeaks.Levels(_audioProject, _window.Start, _window.Start + _window.Span, count);
        var geometry = new GeometryGroup();
        for (var i = 0; i < count; i++)
        {
            if (levels[i] <= 0) continue;
            var x = HandleWidth + (i + 0.5) * UsableWidth / count;
            var half = Math.Max(0.5, Root.ActualHeight * 0.4 * Math.Sqrt(levels[i]));
            geometry.Children.Add(new LineGeometry
            {
                StartPoint = new Point(x, Root.ActualHeight / 2 - half),
                EndPoint = new Point(x, Root.ActualHeight / 2 + half),
            });
        }
        Waveform.Data = geometry;
    }

    internal bool IsTracking => _isScrubbing || _dragThumb is not null;
    internal event Action<double>? ScrubScrollRequested;
    internal event Action<double>? RevealRequested;

    internal void SetWindow(StudioTimeWindow window)
    {
        if (_window == window) return;
        _window = window;
        PlaceParts();
    }

    public StudioTrimBar()
    {
        InitializeComponent();
        IsEnabledChanged += OnIsEnabledChanged;
        _edgeScroll.Tick += OnEdgeScroll;
        Unloaded += (_, _) => EndScrub();
        foreach (var thumb in new[] { StartThumb, EndThumb, PlayheadThumb })
        {
            thumb.GotFocus += (_, _) =>
            {
                if (thumb.FocusState == FocusState.Keyboard) RevealRequested?.Invoke(thumb.Value);
            };
        }
    }

    /// <summary>Raised when the pointer takes hold of a handle. Everything until it lets go is one change.</summary>
    public event EventHandler? GestureStarted;

    /// <summary>Raised when the pointer lets go of a handle.</summary>
    public event EventHandler? GestureCompleted;

    /// <summary>Raised with the source time, in seconds, the start handle was moved to.</summary>
    public event EventHandler<double>? TrimStartRequested;

    /// <summary>Raised with the source time, in seconds, the end handle was moved to.</summary>
    public event EventHandler<double>? TrimEndRequested;

    /// <summary>Raised with the source time, in seconds, the playhead was moved to.</summary>
    public event EventHandler<double>? ScrubRequested;

    /// <summary>
    /// How many tinted parts the bar draws. For the check tool: stretches that touch are one
    /// part, and the parts are not among what a screen reader is given.
    /// </summary>
    internal int KeptPartCount => _keptParts.Count;

    private double UsableWidth => Math.Max(1, Root.ActualWidth - HandleWidth * 2);

    /// <summary>Shows the trim and the playhead of a recording. Times are in seconds of source time.</summary>
    /// <param name="duration">The length of the recording.</param>
    /// <param name="trimStart">Where the video starts.</param>
    /// <param name="trimEnd">Where the video ends.</param>
    /// <param name="keptSegments">
    /// The stretches between the two that the video keeps, in time order: all of it, or what the
    /// cuts leave. Two that touch leave nothing out between them, as where the video goes on at
    /// another speed, and are drawn as one.
    /// </param>
    /// <param name="playhead">Where the playhead is.</param>
    /// <param name="frameDuration">The length of one frame, which is one step of the playhead.</param>
    /// <param name="trimStep">One keyboard or screen reader step of a handle.</param>
    /// <param name="trimStartText">The start as text, such as "0.0 seconds".</param>
    /// <param name="trimEndText">The end as text.</param>
    /// <param name="playheadText">The playhead as text, such as "0:02.5 of 0:10.0".</param>
    public void Update(
        double duration,
        double trimStart,
        double trimEnd,
        IReadOnlyList<StudioTimeSegment> keptSegments,
        double playhead,
        double frameDuration,
        double trimStep,
        string trimStartText,
        string trimEndText,
        string playheadText)
    {
        var length = double.IsFinite(duration) ? Math.Max(duration, 0) : 0;
        var durationChanged = length != _window.Duration;
        if (durationChanged) _window = new(0, length, length);
        _trimStart = trimStart;
        _trimEnd = trimEnd;
        _keptSegments = keptSegments;
        _playhead = playhead;

        var trimLargeStep = Math.Min(trimStep * TrimLargeStepCount, length);
        StartThumb.Update(0, length, trimStart, trimStep, trimLargeStep, trimStartText);
        EndThumb.Update(0, length, trimEnd, trimStep, trimLargeStep, trimEndText);
        PlayheadThumb.Update(0, length, playhead, frameDuration, Math.Max(frameDuration, Math.Min(1, length)), playheadText);
        PlaceParts(redrawWaveform: durationChanged);
    }

    /// <summary>Moves only the playhead, which changes many times a second while playing.</summary>
    public void UpdatePlayhead(double playhead, string playheadText)
    {
        _playhead = playhead;
        PlayheadThumb.Update(
            PlayheadThumb.Minimum,
            PlayheadThumb.Maximum,
            playhead,
            PlayheadThumb.SmallChange,
            PlayheadThumb.LargeChange,
            playheadText);
        PlacePlayhead();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new StudioTrimBarAutomationPeer(this);

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Parts.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = new(0, 0, e.NewSize.Width, e.NewSize.Height) };
        PlaceParts();
    }

    // The handles keep their accent color, so while the editor is disabled they are dimmed instead.
    private void OnIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Parts.Opacity = IsEnabled ? 1 : DisabledOpacity;
        if (!IsEnabled) EndScrub();
    }

    private void PlaceParts(bool redrawWaveform = true)
    {
        if (redrawWaveform)
        {
            DrawWaveform();
            DrawMoments();
        }
        var height = Root.ActualHeight;
        var usable = UsableWidth;
        var startX = Fraction(_trimStart) * usable;
        var endX = Fraction(_trimEnd) * usable;

        StartThumb.Height = height;
        Canvas.SetLeft(StartThumb, startX);

        PlaceKeptParts(height, usable);

        EndThumb.Height = height;
        Canvas.SetLeft(EndThumb, endX + HandleWidth);

        PlayheadThumb.Height = height;
        PlacePlayhead();
        PlaceGuide();
    }

    /// <summary>Draws the guide of a drag on any row of the timeline at a source time, or hides it with null.</summary>
    internal void ShowGuide(double? sourceTime)
    {
        if (_guide == sourceTime) return;
        _guide = sourceTime;
        PlaceGuide();
    }

    /// <summary>Where the middle of the drag guide is along the bar, or null while it is hidden. For the check tool.</summary>
    internal double? GuideLineX => GuideLine.Visibility == Visibility.Visible ? Canvas.GetLeft(GuideLine) + (GuideLine.Width / 2) : null;

    private void PlaceGuide()
    {
        if (_guide is not { } time || _window.Span <= 0 || !(Root.ActualWidth > 0))
        {
            GuideLine.Visibility = Visibility.Collapsed;
            return;
        }

        GuideLine.Height = Root.ActualHeight;
        Canvas.SetLeft(GuideLine, HandleWidth + Fraction(time) * UsableWidth - GuideLine.Width / 2);
        GuideLine.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// One tinted part for every stretch the video keeps without a break. What is cut out between
    /// two of them stays the bar's own color.
    /// </summary>
    private void PlaceKeptParts(double height, double usable)
    {
        // Stretches that touch are one part. Each part has round corners, so two parts drawn
        // side by side would show a notch where nothing is left out: only a cut leaves a gap.
        _keptRuns.Clear();
        foreach (var segment in _keptSegments)
        {
            if (_keptRuns.Count > 0 && segment.Start <= _keptRuns[^1].End)
            {
                _keptRuns[^1] = (_keptRuns[^1].Start, Math.Max(_keptRuns[^1].End, segment.End));
            }
            else
            {
                _keptRuns.Add((segment.Start, segment.End));
            }
        }

        while (_keptParts.Count > _keptRuns.Count)
        {
            KeptRanges.Children.RemoveAt(_keptParts.Count - 1);
            _keptParts.RemoveAt(_keptParts.Count - 1);
        }

        while (_keptParts.Count < _keptRuns.Count)
        {
            var part = new Border { Style = (Style)Resources["StudioKeptRangeStyle"] };
            _keptParts.Add(part);
            KeptRanges.Children.Add(part);
        }

        for (var index = 0; index < _keptParts.Count; index++)
        {
            var left = StudioTimelineMetrics.BlockEdge(Fraction(_keptRuns[index].Start) * usable, usable);
            var right = StudioTimelineMetrics.BlockEdge(Fraction(_keptRuns[index].End) * usable, usable);
            _keptParts[index].Height = height;
            _keptParts[index].Width = Math.Max(0, right - left);
            Canvas.SetLeft(_keptParts[index], left + HandleWidth);
        }
    }

    private void PlacePlayhead() =>
        Canvas.SetLeft(PlayheadThumb, HandleWidth + Fraction(_playhead) * UsableWidth - PlayheadThumb.Width / 2);

    private double Fraction(double time) => _window.Fraction(time);

    // Scrubbing on the track

    private void OnTrackPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        if (IsTracking || !IsPrimaryPress(e, point) || !Root.CapturePointer(e.Pointer))
        {
            return;
        }

        _scrubPointerId = e.Pointer.PointerId;
        BeginScrub(point.Position.X);
        e.Handled = true;
    }

    private void OnTrackPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isScrubbing && e.Pointer.PointerId == _scrubPointerId)
        {
            DragScrub(e.GetCurrentPoint(Root).Position.X);
            e.Handled = true;
        }
    }

    private void OnTrackPointerEnded(object sender, PointerRoutedEventArgs e)
    {
        if (_isScrubbing && e.Pointer.PointerId == _scrubPointerId) EndScrub();
    }

    internal void BeginScrub(double x)
    {
        _isScrubbing = true;
        _scrubStartX = x;
        var offset = x - (Canvas.GetLeft(PlayheadThumb) + PlayheadThumb.Width / 2);
        _grabOffset = Math.Abs(offset) <= PlayheadThumb.Width / 2 ? offset : 0;
        ScrubTo(x - _grabOffset);
    }

    internal void DragScrub(double x)
    {
        if (!_isScrubbing) return;
        _scrubX = x - _grabOffset;
        ScrubTo(_scrubX);
        if (Math.Abs(x - _scrubStartX) >= 2 && _window.ScrubStep(_scrubX - HandleWidth, UsableWidth) != 0)
        {
            if (!_edgeScroll.IsEnabled) _edgeScroll.Start();
        }
        else _edgeScroll.Stop();
    }

    internal void EndScrub()
    {
        if (!_isScrubbing) return;
        _isScrubbing = false;
        _edgeScroll.Stop();
        Root.ReleasePointerCaptures();
    }

    private void OnEdgeScroll(object? sender, object e)
    {
        var step = _window.ScrubStep(_scrubX - HandleWidth, UsableWidth);
        if (!_isScrubbing || step == 0 || !IsLoaded)
        {
            _edgeScroll.Stop();
            return;
        }
        ScrubScrollRequested?.Invoke(step);
        ScrubTo(_scrubX);
    }

    private void ScrubTo(double x)
    {
        ScrubRequested?.Invoke(this, StudioTimelineMetrics.GetTime(x, _window, Root.ActualWidth));
    }

    // Dragging a handle

    private void OnThumbPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var thumb = (StudioTrimThumb)sender;
        var point = e.GetCurrentPoint(Root);
        if (IsTracking || !IsPrimaryPress(e, point) || !thumb.CapturePointer(e.Pointer))
        {
            return;
        }

        _dragThumb = thumb;
        _dragPointerId = e.Pointer.PointerId;
        _dragStartX = point.Position.X;
        _dragStartTime = thumb.Value;
        thumb.Focus(FocusState.Pointer);
        GestureStarted?.Invoke(this, EventArgs.Empty);

        // Asking for the time the handle already has changes nothing, and shows its frame.
        RequestTrim(thumb, _dragStartTime);
        e.Handled = true;
    }

    private void OnThumbPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, _dragThumb) || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }

        // Measured in the bar's space, which stays still while the handle moves.
        var deltaX = e.GetCurrentPoint(Root).Position.X - _dragStartX;
        RequestTrim(_dragThumb, _dragStartTime + deltaX / UsableWidth * _window.Span);
        e.Handled = true;
    }

    private void OnThumbPointerEnded(object sender, PointerRoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, _dragThumb) || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }

        var thumb = _dragThumb;
        _dragThumb = null;
        thumb.ReleasePointerCaptures();
        GestureCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void RequestTrim(StudioTrimThumb thumb, double time)
    {
        if (ReferenceEquals(thumb, StartThumb))
        {
            TrimStartRequested?.Invoke(this, time);
        }
        else
        {
            TrimEndRequested?.Invoke(this, time);
        }
    }

    // The keyboard and screen readers

    private void OnStartValueRequested(object? sender, double time) => TrimStartRequested?.Invoke(this, time);

    private void OnEndValueRequested(object? sender, double time) => TrimEndRequested?.Invoke(this, time);

    private void OnPlayheadValueRequested(object? sender, double time) => ScrubRequested?.Invoke(this, time);

    private static bool IsPrimaryPress(PointerRoutedEventArgs e, PointerPoint point) =>
        e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || point.Properties.IsLeftButtonPressed;
}

/// <summary>Groups the two handles and the playhead under one name for screen readers.</summary>
public sealed partial class StudioTrimBarAutomationPeer(StudioTrimBar owner) : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

    protected override string GetClassNameCore() => nameof(StudioTrimBar);

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;
}
