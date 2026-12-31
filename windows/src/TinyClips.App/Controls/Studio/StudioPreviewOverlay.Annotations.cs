using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TinyClips.Core.Studio;
using Windows.Foundation;
using Windows.System;
using ArrowGeometry = TinyClips.Core.Editing.ArrowGeometry;

namespace TinyClips.App.Controls.Studio;

// Pressing an annotation on the preview selects it and dragging moves it, and the selected one shows
// its handles: an arrow's tip and tail, a callout's tip, and an area's four corners, which resize it. Only for the pointer, like the camera's handle: the sliders under Advanced in the
// Annotate panel do the same from the keyboard. The same on the Mac (StudioAnnotationPreviewLayer).
public sealed partial class StudioPreviewOverlay
{
    private const double AnnotationHandleSize = 12;
    private const double AnnotationHandleTarget = 22;
    private const double ShortestArrowHitWidth = 14;
    private const double AnnotationDragStart = 2;

    private readonly SolidColorBrush _hitBrush = new(Colors.Transparent);
    private readonly SolidColorBrush _handleBrush = new(Colors.White);
    private int _visualIndex;
    private AnnotationGrip? _pressedAnnotation;
    private StudioAnnotation? _annotationAtPress;
    private Point _annotationPressPoint;
    private uint _annotationPointerId;
    private bool _isDraggingAnnotation;
    private Point? _pendingAnnotationPosition;

    // Whether Shift was down at the pending position: a shape's corner then keeps its sides equal.
    private bool _pendingAnnotationKeepsSidesEqual;

    /// <summary>The grip geometry at pointer-down, independent of subsequent updates to the element.</summary>
    private sealed record AnnotationGrip(int Index, StudioAnnotationPart Part, StudioPoint? DrawnBoxCenter = null,
        StudioPoint? Anchor = null, StudioPoint? HandlePoint = null);

    private void UpdateAnnotations()
    {
        var layer = AnnotationLayer.Children;
        var pixelsPerDip = CanvasPixelsPerDip;
        IReadOnlyList<StudioAnnotationHandle> handles = pixelsPerDip > 0 ? _viewModel.AnnotationHandles : [];
        if (handles.Count == 0 && layer.Count == 0)
        {
            return;
        }

        _visualIndex = 0;
        foreach (var handle in handles)
        {
            UpdateHitArea(handle, pixelsPerDip);
        }

        foreach (var handle in handles)
        {
            if (handle.Index == _viewModel.SelectedAnnotationIndex)
            {
                UpdateSelection(handle, pixelsPerDip);
            }
        }
        while (layer.Count > _visualIndex)
        {
            layer.RemoveAt(layer.Count - 1);
        }
    }

    // Keep the hit targets, tooltips and selection outline in the tree while the pointer moves.
    private T NextVisual<T>(Func<T> create, bool isGrip) where T : FrameworkElement
    {
        var index = _visualIndex++;
        var layer = AnnotationLayer.Children;
        if (index < layer.Count)
        {
            if (layer[index] is T existing && (existing.Tag is AnnotationGrip) == isGrip)
            {
                return existing;
            }
            layer.RemoveAt(index);
        }
        var element = create();
        layer.Insert(index, element);
        if (isGrip)
        {
            AutomationProperties.SetAccessibilityView(element, AccessibilityView.Raw);
            element.PointerEntered += OnAnnotationPointerEntered;
            element.PointerExited += OnAnnotationPointerExited;
        }
        return element;
    }

    private void UpdateHitArea(StudioAnnotationHandle handle, double pixelsPerDip)
    {
        if (handle.Tail is { } tail)
        {
            tail = StudioAnnotationGeometry.Rotate(tail, handle.Tip, handle.Rotation);
            if (handle.ArrowBend != 0)
            {
                var curve = NextVisual(() => new Microsoft.UI.Xaml.Shapes.Path
                {
                    Stroke = _hitBrush, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                    Data = new PathGeometry { Figures = { new PathFigure { IsFilled = false, Segments = { new QuadraticBezierSegment() } } } },
                }, isGrip: true);
                var control = ArrowGeometry.Control(new(tail.X, tail.Y), new(handle.Tip.X, handle.Tip.Y), handle.ArrowBend);
                var figure = ((PathGeometry)curve.Data).Figures[0];
                var segment = (QuadraticBezierSegment)figure.Segments[0];
                figure.StartPoint = new(tail.X / pixelsPerDip, tail.Y / pixelsPerDip);
                segment.Point1 = new(control.X / pixelsPerDip, control.Y / pixelsPerDip);
                segment.Point2 = new(handle.Tip.X / pixelsPerDip, handle.Tip.Y / pixelsPerDip);
                curve.StrokeThickness = Math.Max(ShortestArrowHitWidth, handle.Stroke * 3 / pixelsPerDip);
                curve.Tag = new AnnotationGrip(handle.Index, StudioAnnotationPart.Body);
                return;
            }
            var line = NextVisual(() => new Line
            {
                Stroke = _hitBrush,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            }, isGrip: true);
            line.X1 = tail.X / pixelsPerDip;
            line.Y1 = tail.Y / pixelsPerDip;
            line.X2 = handle.Tip.X / pixelsPerDip;
            line.Y2 = handle.Tip.Y / pixelsPerDip;
            line.StrokeThickness = Math.Max(ShortestArrowHitWidth, handle.Stroke * 3 / pixelsPerDip);
            line.Tag = new AnnotationGrip(handle.Index, StudioAnnotationPart.Body);
            return;
        }

        var box = handle.Box.GetValueOrDefault();
        Shape area = handle.Kind == StudioAnnotationKinds.Magnify || handle is { Kind: StudioAnnotationKinds.Callout, CalloutShape: StudioCalloutShape.Oval }
            ? NextVisual(() => new Ellipse { Fill = _hitBrush, RenderTransform = new RotateTransform() }, isGrip: true)
            : NextVisual(() => new Rectangle { Fill = _hitBrush, RenderTransform = new RotateTransform() }, isGrip: true);
        area.Width = box.Width / pixelsPerDip;
        area.Height = box.Height / pixelsPerDip;
        Canvas.SetLeft(area, box.X / pixelsPerDip);
        Canvas.SetTop(area, box.Y / pixelsPerDip);
        var rotation = (RotateTransform)area.RenderTransform;
        rotation.Angle = handle.Rotation;
        rotation.CenterX = (handle.Tip.X - box.X) / pixelsPerDip;
        rotation.CenterY = (handle.Tip.Y - box.Y) / pixelsPerDip;
        var center = new StudioPoint(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        area.Tag = new AnnotationGrip(handle.Index, StudioAnnotationPart.Box, center);
    }

    private void UpdateSelection(StudioAnnotationHandle handle, double pixelsPerDip)
    {
        var box = StudioAnnotationGeometry.SelectionBounds(handle);
        if (handle.Kind == StudioAnnotationKinds.Magnify)
        {
            var ring = NextVisual(() => new Ellipse { StrokeThickness = 1.5, IsHitTestVisible = false }, isGrip: false);
            ring.Stroke = AnnotationGuideVertical.Fill;
            ring.Width = ring.Height = box.Width / pixelsPerDip;
            Canvas.SetLeft(ring, box.X / pixelsPerDip);
            Canvas.SetTop(ring, box.Y / pixelsPerDip);
            var rim = new StudioPoint(box.X + box.Width <= _viewModel.CanvasWidth ? box.X + box.Width : box.X, handle.Tip.Y);
            UpdateGrip(rim, new AnnotationGrip(handle.Index, StudioAnnotationPart.LensRim,
                Anchor: handle.Tip, HandlePoint: rim), pixelsPerDip);
            return;
        }
        var corners = new[]
        {
            new StudioPoint(box.X, box.Y), new StudioPoint(box.X + box.Width, box.Y),
            new StudioPoint(box.X + box.Width, box.Y + box.Height), new StudioPoint(box.X, box.Y + box.Height),
        };
        var parts = new[] { StudioAnnotationPart.TopLeft, StudioAnnotationPart.TopRight, StudioAnnotationPart.BottomRight, StudioAnnotationPart.BottomLeft };
        var outline = NextVisual(() => new Polygon { StrokeThickness = 1.5, IsHitTestVisible = false }, isGrip: false);
        outline.Stroke = AnnotationGuideVertical.Fill;
        for (var i = 0; i < corners.Length; i++)
        {
            var point = StudioAnnotationGeometry.Rotate(corners[i], handle.Tip, handle.Rotation);
            var dip = new Point(point.X / pixelsPerDip, point.Y / pixelsPerDip);
            if (i < outline.Points.Count) outline.Points[i] = dip;
            else outline.Points.Add(dip);
            UpdateGrip(point, new AnnotationGrip(handle.Index, parts[i],
                Anchor: handle.Tip, HandlePoint: point), pixelsPerDip, StudioAnnotationKinds.IsShape(handle.Kind));
        }

        // A spotlight's opening is never turned, so it has no rotate grip.
        if (handle.Kind != StudioAnnotationKinds.Spotlight)
        {
            var top = StudioAnnotationGeometry.Rotate(new(box.X + box.Width / 2, box.Y), handle.Tip, handle.Rotation);
            var rotate = StudioAnnotationGeometry.Rotate(new(box.X + box.Width / 2, box.Y - 28 * pixelsPerDip), handle.Tip, handle.Rotation);
            var stem = NextVisual(() => new Line { StrokeThickness = 1.5, IsHitTestVisible = false }, isGrip: false);
            stem.X1 = top.X / pixelsPerDip;
            stem.Y1 = top.Y / pixelsPerDip;
            stem.X2 = rotate.X / pixelsPerDip;
            stem.Y2 = rotate.Y / pixelsPerDip;
            stem.Stroke = AnnotationGuideVertical.Fill;
            UpdateGrip(rotate, new AnnotationGrip(handle.Index, StudioAnnotationPart.Rotate,
                Anchor: handle.Tip, HandlePoint: rotate), pixelsPerDip);
        }

        if (handle.Kind is StudioAnnotationKinds.Arrow or StudioAnnotationKinds.Line or StudioAnnotationKinds.Callout)
        {
            UpdateGrip(handle.Tip, new AnnotationGrip(handle.Index, StudioAnnotationPart.Tip), pixelsPerDip);
        }

        if (handle.Tail is { } tail)
        {
            tail = StudioAnnotationGeometry.Rotate(tail, handle.Tip, handle.Rotation);
            UpdateGrip(tail, new AnnotationGrip(handle.Index, StudioAnnotationPart.Tail), pixelsPerDip);
            if (handle.Kind == StudioAnnotationKinds.Arrow &&
                double.Hypot(handle.Tip.X - tail.X, handle.Tip.Y - tail.Y) >= 2 * AnnotationHandleSize * pixelsPerDip)
            {
                var midpoint = ArrowGeometry.Handle(new(tail.X, tail.Y), new(handle.Tip.X, handle.Tip.Y), handle.ArrowBend);
                UpdateGrip(new(midpoint.X, midpoint.Y), new AnnotationGrip(handle.Index, StudioAnnotationPart.Bend), pixelsPerDip);
            }
        }
    }

    private void UpdateGrip(StudioPoint point, AnnotationGrip grip, double pixelsPerDip, bool isShape = false)
    {
        var target = NextVisual(() =>
        {
            var grid = new Grid { Width = AnnotationHandleTarget, Height = AnnotationHandleTarget, Background = _hitBrush };
            grid.Children.Add(new Ellipse
            {
                Width = AnnotationHandleSize, Height = AnnotationHandleSize,
                StrokeThickness = 2, IsHitTestVisible = false,
            });
            return grid;
        }, isGrip: true);
        var dot = (Ellipse)target.Children[0];
        dot.Stroke = grip.Part == StudioAnnotationPart.Bend ? _handleBrush : AnnotationGuideVertical.Fill;
        dot.Fill = grip.Part == StudioAnnotationPart.Bend ? AnnotationGuideVertical.Fill : _handleBrush;
        Canvas.SetLeft(target, (point.X / pixelsPerDip) - (AnnotationHandleTarget / 2));
        Canvas.SetTop(target, (point.Y / pixelsPerDip) - (AnnotationHandleTarget / 2));
        if (target.Tag is not AnnotationGrip previous || previous.Part != grip.Part)
        {
            AutomationProperties.SetAutomationId(target, $"StudioAnnotation{grip.Part}Handle");
        }

        var isCorner = grip.Part is StudioAnnotationPart.TopLeft or StudioAnnotationPart.TopRight or StudioAnnotationPart.BottomLeft or StudioAnnotationPart.BottomRight;
        var tip = grip.Part == StudioAnnotationPart.Rotate ? AppText.Get("LaneUIRotate")
            : grip.Part == StudioAnnotationPart.Bend ? AppText.Get("LaneUICurve")
            : isCorner && isShape ? AppText.Get("LaneUIResizeShape")
            : isCorner || grip.Part == StudioAnnotationPart.LensRim ? AppText.Get("LaneUIResize")
            : AppText.Get("LaneUIMove");
        if (!Equals(ToolTipService.GetToolTip(target), tip))
        {
            ToolTipService.SetToolTip(target, tip);
        }
        target.Tag = grip;
    }

    private void OnAnnotationPointerEntered(object sender, PointerRoutedEventArgs e) =>
        ProtectedCursor = InputSystemCursor.Create((sender as FrameworkElement)?.Tag is AnnotationGrip grip ? grip.Part switch
        {
            StudioAnnotationPart.TopLeft or StudioAnnotationPart.BottomRight => InputSystemCursorShape.SizeNorthwestSoutheast,
            StudioAnnotationPart.TopRight or StudioAnnotationPart.BottomLeft => InputSystemCursorShape.SizeNortheastSouthwest,
            StudioAnnotationPart.Rotate => InputSystemCursorShape.Cross,
            StudioAnnotationPart.LensRim => InputSystemCursorShape.SizeWestEast,
            _ => InputSystemCursorShape.SizeAll,
        } : InputSystemCursorShape.SizeAll);

    private void OnAnnotationPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedAnnotation is null)
        {
            ProtectedCursor = null;
        }
    }

    private void OnAnnotationLayerPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (_pressedAnnotation is not null || !_viewModel.IsEditable || e.OriginalSource is not FrameworkElement { Tag: AnnotationGrip grip }
            || (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
            || !AnnotationLayer.CapturePointer(e.Pointer))
        {
            return;
        }

        _pressedAnnotation = grip;
        _annotationPointerId = e.Pointer.PointerId;
        _annotationPressPoint = point.Position;
        _viewModel.SetPreviewPressed(true);
        _annotationAtPress = _viewModel.BeginAnnotationDrag(grip.Index);
        e.Handled = true;
    }

    private void OnAnnotationLayerPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedAnnotation is null || _annotationAtPress is null || e.Pointer.PointerId != _annotationPointerId)
        {
            return;
        }

        var position = e.GetCurrentPoint(this).Position;
        var deltaX = position.X - _annotationPressPoint.X;
        var deltaY = position.Y - _annotationPressPoint.Y;
        if (!_isDraggingAnnotation)
        {
            // A press that does not move only selects, and makes no undo step.
            if ((deltaX * deltaX) + (deltaY * deltaY) < AnnotationDragStart * AnnotationDragStart)
            {
                return;
            }

            _isDraggingAnnotation = true;
            _viewModel.BeginGesture();
        }

        if (_pendingAnnotationPosition is null)
        {
            CompositionTarget.Rendering += OnAnnotationRendering;
        }
        _pendingAnnotationPosition = position;
        _pendingAnnotationKeepsSidesEqual = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        e.Handled = true;
    }

    private void OnAnnotationRendering(object? sender, object args) => FlushAnnotationPosition();

    private void FlushAnnotationPosition()
    {
        if (_pendingAnnotationPosition is not { } position)
        {
            return;
        }
        CompositionTarget.Rendering -= OnAnnotationRendering;
        _pendingAnnotationPosition = null;
        if (_pressedAnnotation is not { } grip || _annotationAtPress is not { } start)
        {
            return;
        }
        var deltaX = position.X - _annotationPressPoint.X;
        var deltaY = position.Y - _annotationPressPoint.Y;
        var pixelsPerDip = CanvasPixelsPerDip;
        if (grip.Anchor is { } anchor && grip.HandlePoint is { } pressed &&
            (grip.Part == StudioAnnotationPart.Rotate || !StudioAnnotationKinds.IsArea(start.Kind)))
        {
            _viewModel.TransformAnnotation(grip.Index, start, grip.Part, anchor, pressed,
                new(pressed.X + deltaX * pixelsPerDip, pressed.Y + deltaY * pixelsPerDip));
            ShowAnnotationGuides(false, false);
            return;
        }

        // The geometry turns the pointer's move into the annotation's own frame where it needs to.
        if (_viewModel.DragAnnotation(grip.Index, start, grip.Part, deltaX * pixelsPerDip, deltaY * pixelsPerDip, grip.DrawnBoxCenter, _pendingAnnotationKeepsSidesEqual) is { } move)
        {
            ShowAnnotationGuides(move.IsOnVerticalCenter, move.IsOnHorizontalCenter);
        }
    }

    private void OnAnnotationLayerPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingAnnotation && e.Pointer.PointerId == _annotationPointerId)
        {
            // A release can arrive between two display frames. Commit its position, not the
            // last position the preview had time to show.
            _pendingAnnotationPosition = e.GetCurrentPoint(this).Position;
            _pendingAnnotationKeepsSidesEqual = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        }
        OnAnnotationLayerPointerEnded(sender, e);
    }

    private void OnAnnotationLayerPointerEnded(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedAnnotation is not null && e.Pointer.PointerId == _annotationPointerId)
        {
            EndAnnotationPress();
        }
    }

    private void EndAnnotationPress()
    {
        if (_pressedAnnotation is null)
        {
            return;
        }

        FlushAnnotationPosition();
        _pressedAnnotation = null;
        _annotationAtPress = null;
        AnnotationLayer.ReleasePointerCaptures();
        ShowAnnotationGuides(false, false);
        ProtectedCursor = null;
        if (_isDraggingAnnotation)
        {
            _isDraggingAnnotation = false;
            _viewModel.EndGesture();
        }
        _viewModel.SetPreviewPressed(false);
    }

    /// <summary>The center lines of the canvas, while what is dragged has settled on one.</summary>
    private void ShowAnnotationGuides(bool vertical, bool horizontal)
    {
        AnnotationGuideVertical.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;
        AnnotationGuideHorizontal.Visibility = horizontal ? Visibility.Visible : Visibility.Collapsed;
        AnnotationGuideVertical.Height = ActualHeight;
        AnnotationGuideHorizontal.Width = ActualWidth;
        Canvas.SetLeft(AnnotationGuideVertical, ActualWidth / 2);
        Canvas.SetTop(AnnotationGuideHorizontal, ActualHeight / 2);
    }
}
