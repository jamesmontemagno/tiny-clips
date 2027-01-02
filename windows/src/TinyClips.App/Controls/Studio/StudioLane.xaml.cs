using System.ComponentModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using Windows.System;

namespace TinyClips.App.Controls.Studio;

/// <summary>A drag is measured from the block and pointer positions at the initial press.</summary>
internal sealed class StudioLanePress(int? index, StudioLaneBlockPart part, double start, double end, double x)
{
    public int? Index { get; set; } = index;
    public StudioLaneBlockPart Part { get; } = part;
    public double Start { get; } = start;
    public double End { get; } = end;
    public double X { get; } = x;
    public bool HasMoved { get; set; }
    public (double Start, double End)? Draft { get; set; }

    /// <summary>The pointer's time that gave <see cref="Draft"/>: the release commits it, so the edit is the draft exactly.</summary>
    public double DraftTime { get; set; }

    public object? OriginalItems { get; init; }

    public static StudioLanePress OnTheLane(double x) => new(null, StudioLaneBlockPart.Body, 0, 0, x);
}

/// <summary>
/// One lane of the Studio timeline: blocks along the recording, in source time, lined up with the
/// trim bar under the lanes, and a line where the playhead is. <see cref="StudioSceneLane"/>,
/// <see cref="StudioZoomLane"/>, <see cref="StudioCutLane"/> and <see cref="StudioSpeedLane"/>
/// say what the blocks stand for and what a press, a drag and the keys do to them. What the four
/// have in common is here.
/// </summary>
/// <remarks>
/// <para>
/// A lane is one stop for the Tab key. With the focus on it, Left and Right go to the block before
/// and after the marked one, and Home and End to the first and the last. Delete is left to the
/// window. To screen readers the lane is a list and each block an item of it, and the marked
/// block is the selected item: the selected zoom, cut or speed change, or the scene the playhead
/// is in.
/// </para>
/// <para>
/// What a pointer does is in <see cref="PressAt"/>, <see cref="DragTo"/> and
/// <see cref="EndPress"/>, which take a place along the lane. The pointer handlers only capture
/// the pointer and call them.
/// </para>
/// </remarks>
public abstract partial class StudioLane : UserControl
{
    // A block stops this short of the top and the bottom of the lane.
    private const double BlockInset = 2;

    // A press that moves less than this is a press, and changes nothing but the playhead.
    private const double DragThreshold = 3;
    private const double DisabledOpacity = 0.4;

    private readonly List<StudioLaneBlock> _blocks = [];
    private XamlRoot? _xamlRoot;
    private double _rasterizationScale;
    private object? _items;
    private double _duration;
    private StudioTimeWindow _window;
    private StudioLanePress? _press;
    private uint _pointerId;
    private bool _isPointerDown;
    private StudioDragGuide? _guide;

    internal bool IsTracking => _press is not null || _isPointerDown;
    internal event Action<bool, double, double>? RevealRequested;

    /// <summary>
    /// Raised while a block or its edge is dragged, with whether the time is project time and the
    /// time the guide is at, and with null for the time once the drag ends. The timeline draws the
    /// guide through every row, this one included, with <see cref="ShowGuide"/>.
    /// </summary>
    internal event Action<bool, double?>? GuideRequested;

    internal void SetWindow(StudioTimelineViewport viewport)
    {
        var window = UsesProjectTime ? viewport.Narration : viewport.Source;
        if (_window == window) return;
        _window = window;
        if (ReferenceEquals(_items, Items)) PlaceBlocks();
        PlacePlayhead();
        PlaceGuide();
    }

    /// <summary>Draws the guide of a drag on this or another row at its time on the lane's clock, or hides it.</summary>
    internal void ShowGuide(StudioDragGuide? guide)
    {
        if (_guide == guide) return;
        _guide = guide;
        PlaceGuide();
    }

    /// <summary>
    /// Where the middle of the drag guide is along the lane, or null while it is hidden. For the
    /// check tool: every row draws it at the dragged edge.
    /// </summary>
    internal double? GuideLineX => GuideLine.Visibility == Visibility.Visible ? Canvas.GetLeft(GuideLine) + (GuideLine.Width / 2) : null;

    private protected void ShowDragGuide(double time) => GuideRequested?.Invoke(UsesProjectTime, time);

    /// <param name="automationId">The lane's automation id.</param>
    /// <param name="name">What the list is called to a screen reader.</param>
    protected StudioLane(StudioViewModel viewModel, string automationId, string name, double height)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Height = height;
        AutomationProperties.SetAutomationId(this, automationId);
        AutomationProperties.SetName(this, name);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsEnabledChanged += OnIsEnabledChanged;
    }

    /// <summary>Whether a block is marked.</summary>
    internal bool HasSelection => SelectedIndex is not null;

    /// <summary>The marked block, or null.</summary>
    internal StudioLaneBlock? SelectedBlock =>
        SelectedIndex is { } index && index >= 0 && index < _blocks.Count ? _blocks[index] : null;

    /// <summary>The blocks that stand for the items, in the items' order.</summary>
    private protected IReadOnlyList<StudioLaneBlock> BlocksShown => _blocks.GetRange(0, Math.Min(_blocks.Count, ItemCount));

    /// <summary>Whether one block is always marked, as the scene the playhead is in is.</summary>
    internal virtual bool IsSelectionRequired => false;

    /// <summary>
    /// How often the blocks have been laid out. For the check tool: a playhead that moves must
    /// not lay them out again.
    /// </summary>
    internal int BlockPlacements { get; private set; }

    /// <summary>
    /// Where the middle of the playhead line is along the lane. For the check tool: the line has
    /// to follow the playhead, and it is not among what a screen reader is given.
    /// </summary>
    internal double PlayheadLineX => Canvas.GetLeft(PlayheadLine) + (PlayheadLine.Width / 2);

    protected StudioViewModel ViewModel { get; }

    /// <summary>The length of the recording the blocks were last laid out for.</summary>
    protected double Duration => _duration;

    private protected virtual bool UsesProjectTime => false;

    /// <summary>Where a lane that makes something by a drag across it draws what it would make.</summary>
    private protected Canvas DraftCanvas => DraftLayer;

    /// <summary>The width of the lane that times are laid along.</summary>
    private protected double LaneWidth => Root.ActualWidth;

    /// <summary>How many seconds of the lane's clock a number of pixels along it is.</summary>
    private protected double SecondsPerPixel(double pixels) =>
        pixels / Math.Max(1, StudioTimelineMetrics.GetUsableWidth(Root.ActualWidth)) * _window.Span;

    private protected void Scrub(double time)
    {
        if (UsesProjectTime) ViewModel.ScrubProject(time);
        else ViewModel.Scrub(time);
    }

    /// <summary>
    /// The time a drag asks for, which a lane that snaps moves onto what is near. The draft, and
    /// the edit on release, are both made from what this returns.
    /// </summary>
    private protected virtual double AdjustDragTime(StudioLanePress press, int index, double time) => time;

    /// <summary>Called each time a drag shows a new draft, for a lane that follows it with the preview.</summary>
    private protected virtual void OnDraftShown(StudioLanePress press, (double Start, double End) draft)
    {
    }

    /// <summary>
    /// A press on the empty lane moved to a place along it. True when the lane draws something
    /// for that itself; false leaves it moving the playhead, as on every other lane.
    /// </summary>
    private protected virtual bool DragAcrossLane(StudioLanePress press, double x) => false;

    /// <summary>A drag across the empty lane that <see cref="DragAcrossLane"/> took ended, after the gesture.</summary>
    private protected virtual void EndDragAcrossLane(StudioLanePress press, bool cancel)
    {
    }

    // What the lane's blocks stand for

    /// <summary>
    /// The view model's list of what the blocks stand for. It is the same object for as long as
    /// none of them changes, so the lane can tell by reference that there is nothing to lay out.
    /// </summary>
    protected abstract object Items { get; }

    protected abstract int ItemCount { get; }

    /// <summary>The marked item's place in the list: the selected zoom, cut or speed change, or the scene the playhead is in.</summary>
    protected abstract int? SelectedIndex { get; }

    /// <summary>The view model's property that says another item is the marked one.</summary>
    protected abstract string SelectedIndexPropertyName { get; }

    /// <summary>When an item starts and ends, in source time.</summary>
    protected abstract (double Start, double End) GetRange(int index);

    protected abstract StudioLaneBlock CreateBlock();

    /// <summary>Shows an item in one of the lane's own blocks, which is drawn at a width.</summary>
    protected abstract void ShowItem(StudioLaneBlock block, int index, double width, bool isSelected);

    /// <summary>
    /// What a press at a place along the lane takes hold of. It also selects what a press there
    /// selects. The playhead is moved by the lane.
    /// </summary>
    private protected abstract StudioLanePress TakeHold(double x);

    /// <summary>
    /// Moves the block or its edge to a time and returns its new index. Called once, when a drag
    /// is let go, with the time that gave the last draft.
    /// </summary>
    private protected abstract int? Drag(StudioLanePress press, double time);

    /// <summary>
    /// Where an item would start and end with one part of it dragged to a time, without editing
    /// the project: the lane draws this while the pointer is down and commits it once, on
    /// release, as annotations always have. Null where the item cannot go, which keeps the last
    /// place it could. It follows the same rule as <see cref="Drag"/>, so the edit is what was drawn.
    /// </summary>
    private protected abstract (double Start, double End)? PreviewTiming(int index, StudioLaneBlockPart part, double time);

    /// <summary>
    /// Draws where a dragged item would be. A lane where the drag moves a neighbor too, as the
    /// line between two scenes does, draws that neighbor here as well.
    /// </summary>
    private protected virtual void DrawDraft(int index, (double Start, double End) draft) => DrawBlockAt(index, draft);

    /// <summary>
    /// Shows an item in its block while it is dragged, as it would be at the draft's times. Lanes
    /// whose blocks show the times, such as a cut's length, draw them for the draft here.
    /// </summary>
    private protected virtual void ShowDraftItem(StudioLaneBlock block, int index, double width, (double Start, double End) draft, bool isSelected) =>
        ShowItem(block, index, width, isSelected);

    /// <summary>
    /// Whether the item a press took hold of is still the one it would commit to. The marked
    /// item, for a lane that marks what was pressed.
    /// </summary>
    private protected virtual bool StillHolds(StudioLanePress press) => press.Index == SelectedIndex;

    /// <summary>
    /// Called once the blocks have been laid out or another one has been marked: a lane whose
    /// blocks may overlap shows here how they share the room.
    /// </summary>
    private protected virtual void ShowOverlaps(IReadOnlyList<StudioLaneBlock> blocks, int? selectedIndex)
    {
    }

    /// <summary>A pointer pressed a block at a place along the lane and let go without dragging it.</summary>
    private protected virtual void OnClicked(double x)
    {
    }

    /// <summary>Goes to the item before the marked one, as the Left key does.</summary>
    protected abstract bool ShowPrevious();

    /// <summary>Goes to the item after the marked one, as the Right key does.</summary>
    protected abstract bool ShowNext();

    // What a screen reader does

    /// <summary>Selects an item, or none where the lane can do without.</summary>
    internal abstract void Select(int? index);

    /// <summary>Selects an item and moves the playhead to where it shows, as the arrow keys do.</summary>
    internal abstract bool SelectAndShow(int index);

    // What a pointer does

    /// <summary>
    /// A pointer went down at a place along the lane. The playhead goes to the time that was
    /// pressed, whatever else the press takes hold of.
    /// </summary>
    internal void PressAt(double x)
    {
        if (_press is not null || !ViewModel.IsEditable)
        {
            return;
        }

        _press = TakeHold(x);
        Scrub(GetTime(x));
    }

    /// <summary>
    /// The pointer that went down moved to a place along the lane. A press that took hold of
    /// nothing moves the playhead. Otherwise, once it has moved far enough to be a drag, the lane
    /// draws where what it took hold of would go, and leaves the project alone until
    /// <see cref="EndPress"/>, which commits it as one undo step.
    /// </summary>
    internal void DragTo(double x)
    {
        if (_press is not { } press)
        {
            return;
        }

        if (press.Index is not { } index)
        {
            if (!DragAcrossLane(press, x)) Scrub(GetTime(x));
            return;
        }
        if (index >= ItemCount || !ReferenceEquals(press.OriginalItems, Items))
        {
            EndPress(cancel: true);
            return;
        }

        if (!press.HasMoved)
        {
            if (Math.Abs(x - press.X) < DragThreshold) return;
            press.HasMoved = true;
            ViewModel.BeginGesture();
        }

        var seconds = (x - press.X) / StudioTimelineMetrics.GetUsableWidth(Root.ActualWidth) * _window.Span;
        var time = AdjustDragTime(press, index, (press.Part == StudioLaneBlockPart.End ? press.End : press.Start) + seconds);
        if (PreviewTiming(index, press.Part, time) is not { } draft) return;
        press.DraftTime = time;
        if (press.Draft == draft) return;
        press.Draft = draft;
        ShowDraft(index, press.Part, draft);
        OnDraftShown(press, draft);
    }

    private void ShowDraft(int index, StudioLaneBlockPart part, (double Start, double End) draft)
    {
        DrawDraft(index, draft);
        var block = _blocks[index];
        var left = Canvas.GetLeft(block);
        var handle = part == StudioLaneBlockPart.End ? left + block.Width : left;
        var after = handle < Root.ActualWidth / 2;
        DragTiming.HorizontalAlignment = after ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        DragTiming.Translation = new((float)(after ? handle + 12 : handle - Root.ActualWidth - 12), 0, 0);
        DragTimingLabel.Text = $"{draft.Start:0.0} \u2013 {draft.End:0.0} s";
        DragTiming.Visibility = Visibility.Visible;
        ShowDragGuide(StudioDragGuide.EdgeOf(part, draft.Start, draft.End));
    }

    /// <summary>Draws one block for a range other than its item's, until the blocks are laid out again.</summary>
    private protected void DrawBlockAt(int index, (double Start, double End) range)
    {
        var block = _blocks[index];
        var (left, width) = BlockBounds(range.Start, range.End);
        Canvas.SetLeft(block, left);
        if (block.Width != width || UsesProjectTime)
        {
            block.Width = width;
            ShowDraftItem(block, index, width, range, index == SelectedIndex);
        }
    }

    /// <summary>Commit a deferred edit only on release, never after losing the pointer or the item.</summary>
    internal void EndPress(bool cancel = false)
    {
        if (_press is not { } press) return;
        _press = null;
        if (!press.HasMoved) return;
        GuideRequested?.Invoke(UsesProjectTime, null);
        if (press.Index is null)
        {
            ViewModel.EndGesture();
            EndDragAcrossLane(press, cancel);
            return;
        }

        if (press.Draft is { } draft)
        {
            DragTiming.Visibility = Visibility.Collapsed;
            if (!cancel && StillHolds(press) && ReferenceEquals(press.OriginalItems, Items)
                && draft != (press.Start, press.End))
            {
                Drag(press, press.DraftTime);
            }
            PlaceBlocks();
        }
        ViewModel.EndGesture();
    }

    // What the keyboard does

    /// <summary>
    /// What a key does while the lane has the keyboard focus. False for a key that is not the
    /// lane's, which is then left for the window.
    /// </summary>
    internal bool HandleKey(VirtualKey key)
    {
        // In a right-to-left layout the lane runs the other way, and so do the two arrow keys.
        var isRightToLeft = FlowDirection == FlowDirection.RightToLeft;
        switch (key)
        {
            case VirtualKey.Left:
                _ = isRightToLeft ? ShowNext() : ShowPrevious();
                return true;
            case VirtualKey.Right:
                _ = isRightToLeft ? ShowPrevious() : ShowNext();
                return true;
            case VirtualKey.Home:
                SelectAndShow(0);
                return true;
            case VirtualKey.End:
                SelectAndShow(ItemCount - 1);
                return true;
            default:
                return false;
        }
    }

    /// <summary>The block drawn at a place along the lane. Where two overlap, the later one, which is drawn on top.</summary>
    protected StudioLaneBlock? FindBlockAt(double x)
    {
        for (var index = _blocks.Count - 1; index >= 0; index--)
        {
            var block = _blocks[index];
            var left = Canvas.GetLeft(block);
            if (x >= left && x < left + block.Width)
            {
                return block;
            }
        }

        return null;
    }

    /// <summary>Where a source time is along the lane.</summary>
    protected double GetX(double sourceTime) => StudioTimelineMetrics.GetX(sourceTime, _window, Root.ActualWidth);

    /// <summary>The source time at a place along the lane.</summary>
    protected double GetTime(double x) => StudioTimelineMetrics.GetTime(x, _window, Root.ActualWidth);

    private (double Left, double Width) BlockBounds(double start, double end)
    {
        var width = Root.ActualWidth;
        return PlaceBlock(StudioTimelineMetrics.BlockEdge(GetX(start), width), StudioTimelineMetrics.BlockEdge(GetX(end), width));
    }

    /// <summary>
    /// Where a block is drawn for an item that starts and ends at two places along the lane. A
    /// block that has to be wider than its item stays centered on it.
    /// </summary>
    protected virtual (double Left, double Width) PlaceBlock(double startX, double endX)
    {
        var drawn = Math.Max(MinimumBlockWidth, endX - startX);
        return ((startX + endX - drawn) / 2, drawn);
    }

    /// <summary>A short item in a long recording still has to be wide enough to see and to press.</summary>
    protected virtual double MinimumBlockWidth => 10;

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && !e.KeyStatus.IsMenuKeyDown && HandleKey(e.Key))
        {
            e.Handled = true;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new StudioLaneAutomationPeer(this);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ListenToXamlRoot(XamlRoot);

        // Whatever changed while the lane was not listening.
        _items = null;
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ListenToXamlRoot(null);
        ReleasePointer();
    }

    private void ListenToXamlRoot(XamlRoot? root)
    {
        if (_xamlRoot is not null) _xamlRoot.Changed -= OnXamlRootChanged;
        _xamlRoot = root;
        if (root is null) return;
        _rasterizationScale = root.RasterizationScale;
        root.Changed += OnXamlRootChanged;
    }

    // A screen with another scale has other whole pixels for the blocks to stand on.
    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (sender.RasterizationScale == _rasterizationScale) return;
        _rasterizationScale = sender.RasterizationScale;
        if (_press?.Draft is null) PlaceBlocks();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            Refresh();
        }
        else if (UsesProjectTime && e.PropertyName == nameof(StudioViewModel.NarrationPeaks))
        {
            // A draft keeps its place until it is let go, which lays the blocks out again.
            if (_press?.Draft is null) PlaceBlocks();
        }
        else if (this is StudioSoundLane && e.PropertyName == nameof(StudioViewModel.HasSelectedSound) && HasSelection)
        {
            RevealNewSelection(reselected: true);
        }
        else if (e.PropertyName == SelectedIndexPropertyName)
        {
            ShowSelection();
            RevealNewSelection();
        }
        else if (e.PropertyName == nameof(StudioViewModel.PlayheadText))
        {
            // Raised with the playhead, after it. Only the line moves: the blocks stay as they are.
            PlacePlayhead();
        }
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Root.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = new(0, 0, e.NewSize.Width, e.NewSize.Height) };
        PlaceBlocks();
        PlacePlayhead();
        PlaceGuide();
    }

    // The blocks keep their own colors, so while the editor is disabled they are dimmed instead.
    private void OnIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        Blocks.Opacity = IsEnabled ? 1 : DisabledOpacity;

    /// <summary>
    /// Shows the project as it is now. The blocks are laid out again only when an item or the
    /// length of the recording has changed: the list of items is the same object until one does.
    /// </summary>
    private void Refresh()
    {
        var items = Items;
        var duration = UsesProjectTime ? ViewModel.ProjectDuration : ViewModel.SourceDuration;
        if (!ReferenceEquals(items, _items) || duration != _duration)
        {
            _items = items;
            _duration = duration;
            var count = ItemCount;
            while (_blocks.Count > count)
            {
                Blocks.Children.RemoveAt(_blocks.Count - 1);
                _blocks.RemoveAt(_blocks.Count - 1);
            }

            while (_blocks.Count < count)
            {
                var block = CreateBlock();
                _blocks.Add(block);
                Blocks.Children.Add(block);
            }

            PlaceBlocks();
        }
        else
        {
            ShowSelection();
        }

        PlacePlayhead();
        RevealNewSelection();
    }

    private int? _lastSelected;

    private void RevealNewSelection(bool reselected = false)
    {
        if (IsSelectionRequired || (!reselected && _lastSelected == SelectedIndex)) return;
        _lastSelected = SelectedIndex;
        if (!_lastSelected.HasValue) return;
        // A newly added lane can still be collapsed until its visibility binding and layout run.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!IsLoaded || SelectedIndex is not { } index || index < 0 || index >= ItemCount) return;
            var (start, end) = GetRange(index);
            RevealRequested?.Invoke(UsesProjectTime, start, end);
            (Parent as FrameworkElement ?? this).StartBringIntoView();
        });
    }

    private void PlaceBlocks()
    {
        var width = Root.ActualWidth;
        if (_items is null || !(width > 0))
        {
            return;
        }

        BlockPlacements++;

        // A canvas does not round where it puts a block, so the inset is put on a whole pixel of
        // the screen here: at 125% the 2 would be 2.5 pixels, and every outline along the top and
        // the bottom of a block would be spread over two rows of pixels instead of drawn in one.
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var inset = scale > 0 ? Math.Round(BlockInset * scale, MidpointRounding.AwayFromZero) / scale : BlockInset;
        var height = Math.Max(0, Root.ActualHeight - (inset * 2));
        var selected = SelectedIndex;
        var count = Math.Min(_blocks.Count, ItemCount);
        for (var index = 0; index < count; index++)
        {
            var (start, end) = GetRange(index);
            var (left, drawn) = BlockBounds(start, end);
            var block = _blocks[index];
            block.Width = drawn;
            block.Height = height;
            Canvas.SetLeft(block, left);
            Canvas.SetTop(block, inset);
            ShowItem(block, index, drawn, index == selected);
        }

        ShowOverlaps(_blocks.GetRange(0, count), selected);
    }

    private void ShowSelection()
    {
        var selected = SelectedIndex;
        for (var index = 0; index < _blocks.Count; index++)
        {
            _blocks[index].SetSelected(index == selected);
        }

        if (_items is not null && Root.ActualWidth > 0)
        {
            ShowOverlaps(BlocksShown, selected);
        }
    }

    private void PlacePlayhead()
    {
        PlayheadLine.Height = Root.ActualHeight;
        var time = UsesProjectTime ? ViewModel.ProjectPlayhead : ViewModel.Playhead;
        Canvas.SetLeft(PlayheadLine, GetX(time) - (PlayheadLine.Width / 2));
    }

    private void PlaceGuide()
    {
        if (_guide?.TimeOn(UsesProjectTime) is not { } time || !(Root.ActualWidth > 0) || _window.Span <= 0)
        {
            GuideLine.Visibility = Visibility.Collapsed;
            return;
        }

        GuideLine.Height = Root.ActualHeight;
        Canvas.SetLeft(GuideLine, GetX(time) - (GuideLine.Width / 2));
        GuideLine.Visibility = Visibility.Visible;
    }

    // The pointer

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        if (_isPointerDown || !IsPrimaryPress(e, point) || !Root.CapturePointer(e.Pointer))
        {
            return;
        }

        _isPointerDown = true;
        _pointerId = e.Pointer.PointerId;

        // The arrow keys and Delete then act on what was pressed.
        Focus(FocusState.Pointer);
        PressAt(point.Position.X);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isPointerDown && e.Pointer.PointerId == _pointerId)
        {
            DragTo(e.GetCurrentPoint(Root).Position.X);
            e.Handled = true;
        }
    }

    // Letting go ends the press, and a press on a block that did not move it is a click.
    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPointerDown || e.Pointer.PointerId != _pointerId)
        {
            return;
        }

        var press = _press;
        var x = e.GetCurrentPoint(Root).Position.X;
        if (press is { HasMoved: true }) DragTo(x);
        ReleasePointer(cancel: false);
        if (press is { Index: not null, HasMoved: false })
        {
            OnClicked(x);
        }
    }

    // Losing the pointer and a cancelled press end here.
    private void OnPointerEnded(object sender, PointerRoutedEventArgs e)
    {
        if (_isPointerDown && e.Pointer.PointerId == _pointerId)
        {
            ReleasePointer();
        }
    }

    private void ReleasePointer(bool cancel = true)
    {
        if (_isPointerDown)
        {
            _isPointerDown = false;
            Root.ReleasePointerCaptures();
        }

        EndPress(cancel);
    }

    private static bool IsPrimaryPress(PointerRoutedEventArgs e, PointerPoint point) =>
        e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || point.Properties.IsLeftButtonPressed;
}

/// <summary>
/// Makes a lane a list to screen readers, with one item for each block and at most one of them
/// selected.
/// </summary>
public sealed partial class StudioLaneAutomationPeer(StudioLane owner)
    : FrameworkElementAutomationPeer(owner), ISelectionProvider
{
    private StudioLane Lane => (StudioLane)Owner;

    public bool CanSelectMultiple => false;

    public bool IsSelectionRequired => Lane.IsSelectionRequired;

    public IRawElementProviderSimple[] GetSelection() =>
        Lane.SelectedBlock is { } block ? [ProviderFromPeer(CreatePeerForElement(block))] : [];

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;

    // The lane's own class: StudioSceneLane, StudioZoomLane, StudioCutLane or StudioSpeedLane.
    protected override string GetClassNameCore() => Owner.GetType().Name;

    protected override object GetPatternCore(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Selection ? this : base.GetPatternCore(patternInterface);

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;
}
