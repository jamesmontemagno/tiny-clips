using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using Windows.System;
using Windows.UI.Core;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// The Highlights lane, pinned above the trim bar in the selected clip's source time. Pressing a
/// band selects its highlight, dragging it moves the highlight, and dragging one of its ends
/// moves its In or its Out; dragging across the empty lane marks a new one. A drag draws its own
/// draft, snaps to what is near unless Alt is held, follows its moving edge with the preview at
/// most once a frame, and commits once, on release. With the focus on the lane, Left and Right
/// select the highlight before and after, Home and End the first and the last, Enter goes to its
/// In, F2 renames it and Delete removes it.
/// </summary>
public sealed partial class StudioHighlightLane : StudioLane
{
    // A dragged edge snaps to a target this close to it.
    private const double SnapPixels = 6;
    private const double CreateThreshold = 3;

    private readonly Rectangle _createDraft;
    private IReadOnlyList<double>? _snapTargets;
    private StudioLanePress? _snapTargetsOf;
    private double? _pendingScrub;

    public StudioHighlightLane(StudioViewModel viewModel)
        : base(viewModel, "StudioHighlightLane", "Highlights", height: 24)
    {
        _createDraft = new Rectangle
        {
            RadiusX = 4,
            RadiusY = 4,
            StrokeThickness = 1,
            StrokeDashArray = [3, 2],
            Visibility = Visibility.Collapsed,
        };
        _createDraft.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorSecondaryBrush"];
        _createDraft.Stroke = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        _createDraft.Opacity = 0.45;
        DraftCanvas.Children.Add(_createDraft);
        ContextRequested += OnContextRequested;
    }

    /// <summary>F2 on the lane: the window puts the focus on the highlight's name.</summary>
    internal event EventHandler? RenameRequested;

    protected override object Items => ViewModel.LaneHighlights;

    protected override int ItemCount => ViewModel.LaneHighlights.Count;

    protected override int? SelectedIndex => ViewModel.SelectedLaneHighlightIndex;

    protected override string SelectedIndexPropertyName => nameof(StudioViewModel.SelectedLaneHighlightIndex);

    internal override void Select(int? index) => ViewModel.SelectLaneHighlight(index);

    internal override bool SelectAndShow(int index) => ViewModel.SelectAndShowLaneHighlight(index);

    protected override (double Start, double End) GetRange(int index)
    {
        var band = ViewModel.LaneHighlights[index].Band;
        return (band.Start, band.End);
    }

    protected override StudioLaneBlock CreateBlock() => new StudioHighlightBlock(this);

    protected override void ShowItem(StudioLaneBlock block, int index, double width, bool isSelected) =>
        ((StudioHighlightBlock)block).Update(index, ViewModel.LaneHighlights[index], width, isSelected);

    private protected override StudioLanePress TakeHold(double x)
    {
        // The playhead is a target where it was before the press moved it.
        StudioLanePress press;
        if (FindBlockToPress(x) is { } block && block.Index >= 0 && block.Index < ItemCount)
        {
            var (start, end) = GetRange(block.Index);

            // Read before the press selects the band: a narrow one has handles only once it is selected.
            var part = StudioEditorModel.GetLaneBlockPart(x - Canvas.GetLeft(block), block.Width, block.IsSelected);
            Select(block.Index);
            press = new StudioLanePress(block.Index, part, start, end, x) { OriginalItems = Items };
        }
        else
        {
            ViewModel.SelectHighlight(null);
            press = StudioLanePress.OnTheLane(x);
        }

        _snapTargetsOf = press;
        _snapTargets = ViewModel.HighlightSnapTargets(press.Index);
        return press;
    }

    private protected override int? Drag(StudioLanePress press, double time) =>
        press.Index is { } index && ViewModel.DragLaneHighlight(index, press.Part, time) ? ViewModel.SelectedLaneHighlightIndex : null;

    private protected override (double Start, double End)? PreviewTiming(int index, StudioLaneBlockPart part, double time) =>
        ViewModel.HighlightTiming(index, part, time);

    protected override bool ShowPrevious() => ViewModel.SelectPreviousLaneHighlight();

    protected override bool ShowNext() => ViewModel.SelectNextLaneHighlight();

    // Snapping and the preview

    private protected override double AdjustDragTime(StudioLanePress press, int index, double time)
    {
        if (IsAltDown()) return time;
        var targets = SnapTargets(press, index);
        var tolerance = SecondsPerPixel(SnapPixels);
        if (press.Part != StudioLaneBlockPart.Body) return StudioTimelineSnap.Snap(time, targets, tolerance);
        var length = press.End - press.Start;
        return time + StudioTimelineSnap.SnapShift(time, time + length, targets, tolerance);
    }

    private protected override void OnDraftShown(StudioLanePress press, (double Start, double End) draft) =>
        ScrubSoon(press.Part == StudioLaneBlockPart.End ? draft.End : draft.Start);

    private IReadOnlyList<double> SnapTargets(StudioLanePress press, int? index)
    {
        if (!ReferenceEquals(_snapTargetsOf, press) || _snapTargets is null)
        {
            _snapTargetsOf = press;
            _snapTargets = ViewModel.HighlightSnapTargets(index);
        }

        return _snapTargets;
    }

    // The preview goes to where the edge is, once for each pass of the dispatcher however many
    // pointer moves came in between, as the trim bar's chase does.
    private void ScrubSoon(double time)
    {
        var queued = _pendingScrub is not null;
        _pendingScrub = time;
        if (queued) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_pendingScrub is not { } pending) return;
            _pendingScrub = null;
            if (IsLoaded && IsTracking) Scrub(pending);
        });
    }

    // Marking a new highlight by dragging across the empty lane

    private protected override bool DragAcrossLane(StudioLanePress press, double x)
    {
        if (!ViewModel.CanAddHighlight) return false;
        if (!press.HasMoved)
        {
            if (Math.Abs(x - press.X) < CreateThreshold) return true;
            press.HasMoved = true;
            ViewModel.BeginGesture();
        }

        var (low, high) = (ViewModel.TrimStart, ViewModel.TrimEnd);
        var anchor = Math.Clamp(GetTime(press.X), low, high);
        var moving = Math.Clamp(GetTime(x), low, high);
        if (!IsAltDown()) moving = StudioTimelineSnap.Snap(moving, SnapTargets(press, null), SecondsPerPixel(SnapPixels));
        press.Draft = (Math.Min(anchor, moving), Math.Max(anchor, moving));
        var (start, end) = press.Draft.Value;
        var left = GetX(start);
        Canvas.SetLeft(_createDraft, left);
        Canvas.SetTop(_createDraft, 2);
        _createDraft.Width = Math.Max(1, GetX(end) - left);
        _createDraft.Height = Math.Max(0, ActualHeight - 4);
        _createDraft.Visibility = Visibility.Visible;
        ScrubSoon(moving);
        ShowDragGuide(moving);
        return true;
    }

    private protected override void EndDragAcrossLane(StudioLanePress press, bool cancel)
    {
        _createDraft.Visibility = Visibility.Collapsed;
        _snapTargetsOf = null;
        if (cancel || press.Draft is not { } draft || draft.End - draft.Start < ViewModel.FrameDuration) return;
        _ = ViewModel.AddHighlightFromLaneAsync(draft.Start, draft.End);
    }

    // Keys and the context menu

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyStatus.IsMenuKeyDown || !ViewModel.HasSelectedHighlight) return;
        switch (e.Key)
        {
            case VirtualKey.Enter:
                ViewModel.JumpToSelectedHighlight();
                e.Handled = true;
                break;
            case VirtualKey.F2:
                RenameRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
        }
    }

    // A right click selects the band under it first, so the menu is about that highlight.
    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (args.TryGetPosition(this, out var point) && FindBlockToPress(point.X) is { } block && block.Index >= 0)
        {
            Select(block.Index);
        }
    }

    private StudioLaneBlock? FindBlockToPress(double x)
    {
        if (SelectedBlock is { } selected)
        {
            var left = Canvas.GetLeft(selected);
            var outset = StudioEditorModel.GetLaneHandleOutset(selected.Width, isSelected: true);
            if (x >= left - outset && x < left + selected.Width + outset) return selected;
        }

        return FindBlockAt(x);
    }

    private static bool IsAltDown() =>
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);
}
