using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.UI;
using TinyClips.Core.Editing;
using TinyClips.Core.Services;
using LineGeometry = TinyClips.Core.Editing.LineGeometry;
using PixelRect = TinyClips.Core.Capture.PixelRect;
using ShapesPath = Microsoft.UI.Xaml.Shapes.Path;
using VirtualKey = Windows.System.VirtualKey;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>
/// The editor's drawing surface: hosts the live preview image, the crop-selection rectangle, and
/// every annotation visual. This is the performance-critical control — annotation visuals are
/// retained across pointer-move events (created once, then mutated in place) instead of being torn
/// down and rebuilt on every move, which is what <c>ScreenshotEditorWindow</c> used to do.
/// </summary>
public sealed partial class EditorCanvas : UserControl
{
    private const float MinZoomFactor = 0.25f;
    private const float MaxZoomFactor = 4.0f;
    private static readonly float[] ZoomPresets = [0.25f, 0.5f, 0.75f, 1.0f, 1.25f, 1.5f, 2.0f, 3.0f, 4.0f];
    private static readonly InputSystemCursor MoveCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);
    private static readonly InputSystemCursor ArrowCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
    private static readonly InputSystemCursor DrawCursor = InputSystemCursor.Create(InputSystemCursorShape.Cross);
    private static readonly InputSystemCursor HorizontalCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    private static readonly InputSystemCursor VerticalCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
    private static readonly InputSystemCursor DiagonalCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthwestSoutheast);
    private static readonly InputSystemCursor ReverseDiagonalCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNortheastSouthwest);
    private static readonly ScrollingZoomOptions ZoomOptions =
        new(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore);
    private static readonly ScrollingScrollOptions ScrollOptions =
        new(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore);

    /// <summary>A retained visual for one annotation. The element type is fixed for the
    /// annotation's lifetime except for text/callout conversion and Redact previews.
    /// Brushes are allocated once and mutated in place to avoid hot-path allocation.</summary>
    private sealed class AnnotationVisual
    {
        public EditTool Tool;
        public UIElement Primary = null!;
        public UIElement? Secondary;
        public SolidColorBrush? StrokeBrush;
        private (AnnotationGradient? Paint, LinearGradientBrush? Brush) _stroke;
        private (AnnotationGradient? Paint, LinearGradientBrush? Brush) _fill;

        public Brush Ink(Annotation ann, Point start, Point end, double strokeWidth = 0) =>
            Paint(ref _stroke, ann.StrokeGradient ?? ann.Gradient?.Expand(),
                ann.Tool.UsesOutline() ? FillBrush! : StrokeBrush!, start, end, strokeWidth);

        public Brush Inside(Annotation ann, Point start, Point end) =>
            Paint(ref _fill, ann.FillGradient, FillBrush!, start, end, 0);

        private static Brush Paint(ref (AnnotationGradient? Paint, LinearGradientBrush? Brush) cached,
            AnnotationGradient? gradient, SolidColorBrush solid, Point start, Point end, double strokeWidth)
        {
            if (gradient is null) return solid;
            if (cached.Paint != gradient) cached = (gradient, SwatchColorPicker.GradientBrush(gradient));
            var brush = cached.Brush!;
            SwatchColorPicker.PositionGradient(brush, gradient, new(start.X, start.Y), new(end.X, end.Y), strokeWidth);
            brush.Opacity = solid.Color.A / 255.0;
            return brush;
        }

        public SolidColorBrush? FillBrush;
        public SolidColorBrush? TextBrush;
        public EditorController.LensPreview? LensRequest;
        public CanvasBitmap? ImageBitmap;
        public (Size Size, double Rotation, ScreenshotImageAppearance Appearance, int Width, int Height)? ImageRender;
        public bool RenderingLens;
        public bool LensPausedForRedactionDrag;
        // Arrows and lines hold their body and outline in one container, so the outline can
        // move behind the body for an outside stroke.
        public Canvas? Group;
    }

    private EditorController _controller = null!;
    private ICaptureSettings? _settings;
    private XamlRoot? _observedXamlRoot;
    private readonly Dictionary<Annotation, AnnotationVisual> _visuals = new();

    private bool _dragging;
    private Point _dragStart;
    private PixelRect? _cropBounds;
    private PixelRect? _cropDragOriginal;
    private CropDragMode _cropMode;
    private Annotation? _movingAnnotation;
    private Point _moveOffset;
    private Annotation? _resizingAnnotation;
    private AnnotationResizeHandle? _resizeHandle;
    private Rect _resizeOriginalBounds;
    private List<Vector2> _resizeOriginalPoints = new();
    private double _resizeOriginalFontSize;
    private double _resizeOriginalSizeScale;
    private TextBoxStyle _resizeOriginalTextBoxStyle;
    private Annotation? _endpointAnnotation;
    private bool _movingStartEndpoint;
    private Annotation? _bendAnnotation;
    private Annotation? _rotatingAnnotation;
    private bool _spacePressed;
    private bool _panning;
    private bool _nativeSizeSelected;
    private float _zoomFactor = 1.0f;
    private Point _panStart;
    private double _panStartHorizontalOffset;
    private double _panStartVerticalOffset;

    // Tracks whichever pointer currently has capture (crop drag, annotation move, or annotation
    // draw) so an interrupted interaction — e.g. a tool-change keyboard shortcut firing mid-drag —
    // can release capture even though no PointerReleased event will ever arrive for it.
    private Pointer? _capturedPointer;

    public EditorCanvas()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Raised when the crop-selection rectangle becomes big enough (or too small) to
    /// apply — the inspector uses this to enable/disable its "Apply crop" command.</summary>
    public event EventHandler<bool>? CropSelectionAvailabilityChanged;
    internal event EventHandler? ApplyCropRequested;

    public void ZoomIn()
    {
        foreach (var preset in ZoomPresets)
        {
            if (preset > _zoomFactor + 0.001f)
            {
                SetZoom(preset);
                return;
            }
        }
    }

    public void ZoomOut()
    {
        for (var i = ZoomPresets.Length - 1; i >= 0; i--)
        {
            if (ZoomPresets[i] < _zoomFactor - 0.001f)
            {
                SetZoom(ZoomPresets[i]);
                return;
            }
        }
    }

    public void Fit() => SetZoom(1.0f);

    internal void FocusCanvas() => OverlayCanvas.Focus(FocusState.Programmatic);

    public void SetSpacePressed(bool pressed)
    {
        _spacePressed = pressed;
        ProtectedCursor = pressed ? MoveCursor : ArrowCursor;
        if (pressed)
        {
            OverlayCanvas.Focus(FocusState.Programmatic);
        }
        if (!pressed && _panning)
        {
            FinishPointerInteraction();
        }
    }

    /// <summary>Wires this control to the shared editor state. Called once by the window right
    /// after construction (mirrors the constructor-injected shared view model used by the Settings
    /// sections, but this control is declared in XAML so it can't take a constructor argument).</summary>
    internal void Attach(EditorController controller, ICaptureSettings settings)
    {
        _controller = controller;
        _settings = settings;
        _nativeSizeSelected = settings.ScreenshotEditorNativeSize;
        NativeSizeToggleButton.IsChecked = _nativeSizeSelected;
        _controller.SetExpandCanvasForAnnotations(settings.ScreenshotEditorExpandCanvasForAnnotations);
        _controller.ExpansionPreferenceChanged += (_, expand) => settings.ScreenshotEditorExpandCanvasForAnnotations = expand;
        _controller.ImageChanged += OnControllerImageChanged;
        _controller.AnnotationsStructureChanged += (_, _) =>
        {
            FullRebuild();
            UpdateHint();
        };
        _controller.AnnotationVisualInvalidated += OnControllerAnnotationVisualInvalidated;
        _controller.SelectionChanged += (_, ann) =>
        {
            PositionMarquee(ann);
            UpdateCanvasAccessibleName(ann);
            if (ann?.Tool is EditTool.Magnify or EditTool.Image) OverlayCanvas.Focus(FocusState.Programmatic);
            UpdateHint();
        };
        _controller.ToolChanged += OnControllerToolChanged;
        _controller.ActiveAnnotationDiscarded += OnControllerActiveAnnotationDiscarded;
        _controller.BackgroundChanged += OnControllerBackgroundChanged;
        _controller.CropChanged += (_, _) =>
        {
            if (_controller.Tool == EditTool.Crop) ClearCropSelection();
        };
        _controller.CalloutLayoutError += (_, message) => HintText.Text = message;
        _controller.ViewSwitchFailed += (_, message) =>
        {
            HintText.Text = message;
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(HintText)
                ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(HintText);
            peer?.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent, message, "ScreenshotEditorViewSwitchFailed");
        };

        // Sync the hint text to the controller's initial tool.
        OnControllerToolChanged(this, _controller.Tool);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(_observedXamlRoot, XamlRoot))
        {
            if (_observedXamlRoot is not null)
            {
                _observedXamlRoot.Changed -= OnXamlRootChanged;
            }

            _observedXamlRoot = XamlRoot;
            if (_observedXamlRoot is not null)
            {
                _observedXamlRoot.Changed += OnXamlRootChanged;
            }
        }

        ApplyNativeSizeZoom();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        foreach (var visual in _visuals.Values)
        {
            visual.ImageBitmap?.Dispose();
            visual.ImageBitmap = null;
        }
        if (_observedXamlRoot is not null)
        {
            _observedXamlRoot.Changed -= OnXamlRootChanged;
            _observedXamlRoot = null;
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) =>
        ApplyNativeSizeZoom();

    // -- Controller reactions ----------------------------------------------------------------

    private void OnControllerImageChanged(object? sender, EventArgs e)
    {
        PreviewImage.Source = _controller.PreviewSource;
        LayoutCanvas();
        ClearCropSelection();
        FullRebuild();
        ApplyNativeSizeZoom();
    }

    private void OnControllerAnnotationVisualInvalidated(object? sender, Annotation ann)
    {
        // Guards against a stale async callback (e.g. a redaction blur finishing after the
        // annotation was deleted/undone) resurrecting a visual for an annotation that is no
        // longer live. An annotation is live either once committed to the list, or while it is
        // still the in-progress drag preview (not yet committed).
        if (!Contains(_controller.Annotations, ann) && !ReferenceEquals(ann, _controller.ActiveAnnotation))
        {
            return;
        }

        if (ann.Tool == EditTool.Redact) RefreshLenses();
        UpdateVisual(ann);
        if (ann.Tool == EditTool.Spotlight) UpdateSpotlightShade();
        if (ReferenceEquals(ann, _controller.SelectedAnnotation))
        {
            PositionMarquee(ann);
            UpdateCanvasAccessibleName(ann);
        }
    }

    private void UpdateCanvasAccessibleName(Annotation? ann)
    {
        var name = ann?.Tool == EditTool.Text ? AppText.Format("EditorCanvasText", ann.Text ?? string.Empty) : AppText.Get("EditorCanvas");
        if (_controller.Tool == EditTool.Crop)
        {
            name = _cropBounds is { } crop
                ? crop == _controller.AppliedCrop
                    ? AppText.Format("ShotToolsCropApplied", crop.Width, crop.Height, crop.X, crop.Y)
                    : AppText.Format("ShotToolsCropSelection", crop.Width, crop.Height, crop.X, crop.Y)
                : _controller.HasAppliedCrop
                    ? AppText.Get("ShotToolsCropRemove")
                    : AppText.Get("ShotToolsCropStart");
        }
        if (ann is { Tool: EditTool.Callout } && ann.Points.Count == 1)
        {
            var shape = ann.CalloutShape switch
            {
                CalloutShape.Thought => AppText.Get("ShotToolsThoughtLabel.Text"),
                CalloutShape.Oval => AppText.Get("ShotToolsOvalCallout"),
                _ => AppText.Get("ShotToolsRectangleCallout"),
            };
            var tip = RotatableAnnotationGeometry.Rotate(new(ann.Points[0].X, ann.Points[0].Y),
                EditorController.ToRectD(ann.Bounds).Center, ann.Rotation);
            name = AppText.Format("ShotToolsCalloutDescription", shape, ann.Text ?? string.Empty, ann.Bounds.X, ann.Bounds.Y, ann.Bounds.Width, tip.X, tip.Y);
        }
        if (ann is { Tool: EditTool.Magnify })
        {
            var center = EditorController.ToRectD(ann.Bounds).Center;
            name = AppText.Format("ShotToolsLensDescription", center.X, center.Y, ann.Lens.Zoom, ann.Bounds.Width);
        }
        if (ann is { Tool: EditTool.Spotlight })
        {
            var b = EditorController.NormalizedBounds(ann);
            name = AppText.Format("EditorSpotlightDescription", b.X, b.Y, b.Width, b.Height);
        }
        if (ann is { Tool: EditTool.Image }) name = AppText.Get("ShotImageTool");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(OverlayCanvas,
            ann is { Tool: EditTool.Image } ? AppText.Get("ShotImageHint") : string.Empty);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(OverlayCanvas, name);
    }

    private void OnControllerActiveAnnotationDiscarded(object? sender, Annotation ann)
    {
        // The controller already dropped ActiveAnnotation (and will never add this annotation
        // to Annotations/undo history) — just drop the now-orphaned retained preview visual, if
        // one was created for it, so nothing keeps rendering it.
        RemoveVisual(ann);
        if (ann.Tool == EditTool.Redact) RefreshLenses();
        if (ann.Tool == EditTool.Spotlight) UpdateSpotlightShade();
    }

    private void RefreshLenses()
    {
        foreach (var ann in _controller.Annotations)
            if (ann.Tool == EditTool.Magnify) UpdateVisual(ann);
    }

    /// <summary>
    /// Cancels whichever pointer interaction is currently in flight: an in-progress drag
    /// annotation is discarded without ever being committed to
    /// <see cref="EditorController.Annotations"/> or the undo history, and an in-progress
    /// annotation move is stopped in place. Safe to call at any time, including when nothing is
    /// in flight — it is intentionally narrow (it never touches undo history or the annotation
    /// list itself). Used by <see cref="OnOverlayPointerCaptureLost"/>/
    /// <see cref="OnOverlayPointerCanceled"/> for involuntary pointer-capture loss, and by
    /// <see cref="ScreenshotEditorWindow"/>'s Undo/Delete commands so a still-in-flight
    /// draw/move never turns into a pointer-tracking "ghost" of an annotation the controller is
    /// about to remove.
    /// </summary>
    public void CancelActiveInteraction()
    {
        if (IsDraggingCrop) SetCropSelection(_cropDragOriginal);
        _controller.CancelActiveAnnotation();
        FinishPointerInteraction();
    }

    /// <summary>Release capture and settle the canvas side of a gesture, whether it completed
    /// or was interrupted. Only a normal release may commit a drawing preview.</summary>
    private void FinishPointerInteraction()
    {
        if (_capturedPointer is { } pointer)
        {
            // Null the field *before* releasing capture: ReleasePointerCapture synchronously
            // raises PointerCaptureLost on OverlayCanvas, and OnOverlayPointerCaptureLost checks
            // this field to tell "we just released capture ourselves" apart from "capture was
            // lost involuntarily" — seeing null here lets it no-op instead of recursing back into
            // this same cleanup.
            _capturedPointer = null;
            _controller.IsCapturingPointer = false;
            OverlayCanvas.ReleasePointerCapture(pointer);
        }

        if (IsDraggingCrop && !_spacePressed) ProtectedCursor = ArrowCursor;
        _dragging = false;
        _cropDragOriginal = null;
        _panning = false;
        var resized = _resizingAnnotation;
        _resizingAnnotation = null;
        _resizeHandle = null;
        _endpointAnnotation = null;
        _bendAnnotation = null;
        _rotatingAnnotation = null;
        _controller.EndAnnotationEdit();

        var moved = _movingAnnotation;
        _movingAnnotation = null;
        if (moved is { Tool: EditTool.Redact } && Contains(_controller.Annotations, moved))
        {
            // A moved redact block only shows a placeholder while dragging; re-blur it now.
            // Guarded on list membership because Undo/Delete cancel the interaction (see
            // ScreenshotEditorWindow) before removing the annotation — if it's already gone,
            // UpdateVisual must not resurrect a visual for it.
            UpdateVisual(moved);
        }
        if (moved is { Tool: EditTool.Redact }) RefreshLenses();
        if (resized is { Tool: EditTool.Text or EditTool.Counter } && ReferenceEquals(resized, _controller.SelectedAnnotation))
        {
            // Handle resizing changes the font/box or badge size shown in the inspector.
            _controller.Select(resized);
        }
    }

    private void OnOverlayPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_capturedPointer?.PointerId != e.Pointer.PointerId)
        {
            // Either we released capture ourselves or this isn't our gesture's pointer.
            return;
        }

        // Capture was lost involuntarily — e.g. a system flyout/dialog stealing the pointer, or
        // the window losing focus mid-drag. Treat it exactly like any other interrupted
        // interaction.
        CancelActiveInteraction();
    }

    private void OnOverlayPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        // PointerCanceled (e.g. touch/pen input becoming unavailable mid-gesture) doesn't always
        // guarantee a PointerCaptureLost follows, so cancel the interaction directly here too;
        // Ignore other pointers (e.g. a touch contact while dragging with the pen).
        if (_capturedPointer?.PointerId == e.Pointer.PointerId) CancelActiveInteraction();
    }

    private void OnControllerToolChanged(object? sender, EditTool tool)
    {
        FinishPointerInteraction();
        ClearCropSelection();
        // Leave room for margin drags and keep the corner grips clear of the zoom toolbar at Fit.
        ImageHost.Margin = tool == EditTool.Crop ? new Thickness(12, 64, 12, 40) : default;
        ProtectedCursor = _spacePressed ? MoveCursor : ArrowCursor;
        if (tool == EditTool.Crop && IsLoaded) OverlayCanvas.Focus(FocusState.Programmatic);
        UpdateSpotlightShade();
        UpdateHint();
    }

    private void UpdateHint()
    {
        var tool = _controller.Tool;
        if (_controller.SelectedAnnotation is not null)
        {
            HintText.Text = tool switch
            {
                _ when _controller.SelectedAnnotation.Tool == EditTool.Magnify => AppText.Get("ShotToolsAdjustLens"),
                _ when _controller.SelectedAnnotation.Tool == EditTool.Spotlight => AppText.Get("EditorSpotlightAdjust"),
                _ when _controller.SelectedAnnotation.Tool == EditTool.Image => AppText.Get("ShotImageHint"),
                _ when _controller.SelectedAnnotation.Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape => tool == EditTool.Select
                    ? AppText.Get("ShotToolsAdjustShapeSelection")
                    : AppText.Get("ShotToolsAdjustShape"),
                EditTool.Select => AppText.Get("ShotToolsAdjustSelection"),
                EditTool.Text when _controller.SelectedAnnotation.Tool == EditTool.Callout => AppText.Get("ShotToolsAdjustCallout"),
                EditTool.Text => AppText.Get("ShotToolsAdjustText"),
                EditTool.Counter or EditTool.Emoji or EditTool.Pointer => AppText.Get("ShotToolsAdjustStamp"),
                _ => AppText.Get("ShotToolsAdjustDrawing"),
            };
            return;
        }

        HintText.Text = tool switch
        {
            EditTool.Crop when !_controller.IsCropViewReady => AppText.Get("ShotToolsShowingOriginal"),
            EditTool.Crop when _cropBounds is { } crop => _cropBounds == _controller.AppliedCrop
                ? AppText.Format("ShotToolsReframeHint", crop.Width, crop.Height)
                : AppText.Format("ShotToolsApplyCropHint", crop.Width, crop.Height),
            EditTool.Crop when _controller.HasAppliedCrop => AppText.Get("ShotToolsRemoveCropHint"),
            EditTool.Crop => AppText.Get("ShotToolsCropHint"),
            EditTool.Select => AppText.Get("ShotToolsSelectHint"),
            EditTool.Background => AppText.Get("ShotToolsBackgroundHint"),
            EditTool.Text => AppText.Get("ShotToolsTextHint"),
            EditTool.Counter => AppText.Get("ShotToolsCounterHint"),
            EditTool.Emoji => AppText.Get("ShotToolsEmojiHint"),
            EditTool.Image => AppText.Get("ShotImageAdd"),
            EditTool.Pointer => AppText.Get("ShotToolsPointerHint"),
            EditTool.Magnify => AppText.Get("ShotToolsMagnifyHint"),
            EditTool.Spotlight => AppText.Get("EditorSpotlightHint"),
            EditTool.Pen => AppText.Get("ShotToolsPenHint"),
            EditTool.Redact => AppText.Get("ShotToolsRedactHint"),
            EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape => AppText.Get("ShotToolsShapeHint"),
            EditTool.Line or EditTool.Arrow => AppText.Get("ShotToolsLineHint"),
            _ => AppText.Get("ShotToolsDrawHint"),
        };
    }

    private void OnControllerBackgroundChanged(object? sender, EventArgs e)
    {
        LayoutCanvas();
        RepositionAll();
        ApplyNativeSizeZoom();
    }

    // -- Layout ------------------------------------------------------------------------------

    private void OnImageHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // XAML lays out a window's content even when the window's constructor threw before
        // Attach ran, so this can fire with no controller. Crashing here hid the real failure.
        if (_controller is null)
        {
            return;
        }

        LayoutCanvas();
        RepositionAll();
        ApplyNativeSizeZoom();
    }

    private void OnViewportViewChanged(ScrollView sender, object args)
    {
        if (Math.Abs(sender.ZoomFactor - _zoomFactor) > 0.001f
            && _nativeSizeSelected)
        {
            SetNativeSizeMode(false);
            SetZoomBounds(MinZoomFactor, MaxZoomFactor);
        }

        _zoomFactor = sender.ZoomFactor;
        if (_controller?.Tool == EditTool.Crop) PositionCropSelection();
        ZoomPercentageButton.Content = AppText.Format("ShotToolsPercent", Math.Round(sender.ZoomFactor * 100));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ZoomPercentageButton,
            AppText.Format("EditorZoomValue", Math.Round(sender.ZoomFactor * 100)));
    }

    private void OnZoomOut(object sender, RoutedEventArgs e) => ZoomOut();

    private void OnZoomIn(object sender, RoutedEventArgs e) => ZoomIn();

    private void OnFit(object sender, RoutedEventArgs e) => Fit();

    private void OnNativeSize(object sender, RoutedEventArgs e)
    {
        var useNativeSize = NativeSizeToggleButton.IsChecked == true;
        SetNativeSizeMode(useNativeSize);

        if (useNativeSize)
        {
            ApplyNativeSizeZoom();
        }
        else
        {
            Fit();
        }
    }

    private void OnZoomPreset(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string value }
            && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var zoom))
        {
            SetZoom(zoom);
        }
    }

    private void SetZoom(float zoom, Point? focalPoint = null, bool keepNativeSizeMode = false)
    {
        var minimumZoomFactor = keepNativeSizeMode ? Math.Min(MinZoomFactor, zoom) : MinZoomFactor;
        var maximumZoomFactor = keepNativeSizeMode ? Math.Max(MaxZoomFactor, zoom) : MaxZoomFactor;
        var clamped = Math.Clamp(zoom, minimumZoomFactor, maximumZoomFactor);
        var currentZoomFactor = Math.Max(0.001f, ViewportScrollView.ZoomFactor);
        var focal = focalPoint ?? new Point(
            (ViewportScrollView.HorizontalOffset + ViewportScrollView.ViewportWidth / 2.0) / currentZoomFactor,
            (ViewportScrollView.VerticalOffset + ViewportScrollView.ViewportHeight / 2.0) / currentZoomFactor);

        SetNativeSizeMode(keepNativeSizeMode);
        _zoomFactor = clamped;
        SetZoomBounds(minimumZoomFactor, maximumZoomFactor);
        ViewportScrollView.ZoomTo(
            clamped,
            new Vector2((float)focal.X, (float)focal.Y),
            ZoomOptions);
    }

    private void SetNativeSizeMode(bool selected)
    {
        _nativeSizeSelected = selected;
        NativeSizeToggleButton.IsChecked = selected;
        if (_settings is not null)
        {
            _settings.ScreenshotEditorNativeSize = selected;
        }
    }

    private void SetZoomBounds(float minimumZoomFactor, float maximumZoomFactor)
    {
        ViewportScrollView.MinZoomFactor = minimumZoomFactor;
        ViewportScrollView.MaxZoomFactor = maximumZoomFactor;
    }

    private void ApplyNativeSizeZoom()
    {
        if (!_nativeSizeSelected
            || _controller?.Bitmap is null
            || ImageHost.ActualWidth <= 0
            || ImageHost.ActualHeight <= 0)
        {
            return;
        }

        var layout = HostLayout();
        var rasterizationScale = XamlRoot?.RasterizationScale ?? 1.0;
        var nativeZoomFactor = ScreenshotEditorZoomMath.NativeSizeZoomFactor(layout.Scale, rasterizationScale);
        if (nativeZoomFactor is not { } zoomFactor || zoomFactor > float.MaxValue)
        {
            return;
        }

        SetZoom((float)zoomFactor, keepNativeSizeMode: true);
    }

    private (double Scale, double OffsetX, double OffsetY) HostLayout() =>
        _controller.ImageLayout(ImageHost.ActualWidth, ImageHost.ActualHeight);

    private void LayoutCanvas()
    {
        if (_controller.Bitmap is null)
        {
            return;
        }

        double imgW = _controller.Bitmap.PixelWidth;
        double imgH = _controller.Bitmap.PixelHeight;
        var (scale, imageOffX, imageOffY) = HostLayout();
        var frame = _controller.GetExportFrameLayout();
        var frameOffX = imageOffX - frame.ImageBounds.X * scale;
        var frameOffY = imageOffY - frame.ImageBounds.Y * scale;

        var showBackground = _controller.BgStyle is ExportBackgroundStyle.Solid or ExportBackgroundStyle.Gradient;
        CanvasBackground.Visibility = showBackground ? Visibility.Visible : Visibility.Collapsed;
        if (showBackground)
        {
            Canvas.SetLeft(CanvasBackground, frameOffX);
            Canvas.SetTop(CanvasBackground, frameOffY);
            CanvasBackground.Width = frame.FrameSize.Width * scale;
            CanvasBackground.Height = frame.FrameSize.Height * scale;
            CanvasBackground.Background = MakeBackgroundBrush(frame.FrameSize);
        }

        var showImage = _controller.BgStyle == ExportBackgroundStyle.Image;
        BackgroundImageLayer.Visibility = showImage ? Visibility.Visible : Visibility.Collapsed;
        // Keep the SoftwareBitmapSource attached while hidden so Image can be selected again.
        if (!ReferenceEquals(BackgroundImage.Source, _controller.BackgroundPreviewSource))
            BackgroundImage.Source = _controller.BackgroundPreviewSource;
        if (showImage)
        {
            var bounds = ScreenshotBackgroundLayout.Create(_controller.BackgroundImageSize.Width,
                _controller.BackgroundImageSize.Height, frame.FrameSize, _controller.ImagePlacement);
            Canvas.SetLeft(BackgroundImageLayer, frameOffX);
            Canvas.SetTop(BackgroundImageLayer, frameOffY);
            BackgroundImageLayer.Width = frame.FrameSize.Width * scale;
            BackgroundImageLayer.Height = frame.FrameSize.Height * scale;
            BackgroundImageLayer.Clip = new RectangleGeometry
            {
                Rect = new Rect(0, 0, BackgroundImageLayer.Width, BackgroundImageLayer.Height),
            };
            Canvas.SetLeft(BackgroundImage, bounds.X * scale);
            Canvas.SetTop(BackgroundImage, bounds.Y * scale);
            BackgroundImage.Width = bounds.Width * scale;
            BackgroundImage.Height = bounds.Height * scale;
        }

        Canvas.SetLeft(ImageCard, imageOffX);
        Canvas.SetTop(ImageCard, imageOffY);
        ImageCard.Width = imgW * scale;
        ImageCard.Height = imgH * scale;
        if (_controller.Tool == EditTool.Crop) PositionCropSelection();
        var scaledCornerRadius = Math.Min(
            _controller.CanvasCornerRadius * scale,
            Math.Min(ImageCard.Width, ImageCard.Height) / 2.0);
        ImageCard.CornerRadius = new CornerRadius(Math.Max(0, scaledCornerRadius));
        ImageCard.Translation = new Vector3(0, 0, (float)(_controller.CanvasShadow > 0 ? Math.Max(8, _controller.CanvasShadow) : 0));
        ApplyAnnotationLayerClip(new Rect(imageOffX, imageOffY, ImageCard.Width, ImageCard.Height), Math.Max(0, scaledCornerRadius));
    }

    private RectangleClip? _annotationLayerClip;

    /// <summary>
    /// Mirrors export clipping in the preview: with canvas expansion off every annotation is drawn
    /// inside the rounded image card, so the annotation layer gets the card's clip. With expansion on
    /// the layer is unclipped (redaction keeps its own image clip). Selection adorners live outside
    /// this layer and are never clipped.
    /// </summary>
    private void ApplyAnnotationLayerClip(Rect card, double cornerRadius)
    {
        var layerVisual = ElementCompositionPreview.GetElementVisual(AnnotationLayer);
        if (_controller.AllowsCanvasExpansion)
        {
            layerVisual.Clip = null;
            return;
        }

        _annotationLayerClip ??= layerVisual.Compositor.CreateRectangleClip();
        _annotationLayerClip.Left = (float)card.Left;
        _annotationLayerClip.Top = (float)card.Top;
        _annotationLayerClip.Right = (float)card.Right;
        _annotationLayerClip.Bottom = (float)card.Bottom;
        var radius = new Vector2((float)cornerRadius);
        _annotationLayerClip.TopLeftRadius = radius;
        _annotationLayerClip.TopRightRadius = radius;
        _annotationLayerClip.BottomRightRadius = radius;
        _annotationLayerClip.BottomLeftRadius = radius;
        layerVisual.Clip = _annotationLayerClip;
    }

    private Brush MakeBackgroundBrush(Size frameSize)
    {
        if (_controller.BgStyle == ExportBackgroundStyle.Gradient)
        {
            var endpoints = ScreenshotGradientMath.Endpoints(
                _controller.GradientDirectionDegrees, frameSize.Width, frameSize.Height);
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(endpoints.Start.X, endpoints.Start.Y),
                EndPoint = new Point(endpoints.End.X, endpoints.End.Y),
            };
            brush.GradientStops.Add(new GradientStop { Color = _controller.BgColor, Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = _controller.BgColor2, Offset = 1 });
            return brush;
        }
        return new SolidColorBrush(_controller.BgColor);
    }

    // -- Retained-visual rebuild / reposition ------------------------------------------------

    /// <summary>Structural pass: reconcile the visual set against the annotation list (add
    /// missing, remove stale) then reposition everything. Only runs for add/delete/undo/crop/reset
    /// — never on pointer move.</summary>
    private void FullRebuild()
    {
        if (_visuals.Count > 0)
        {
            var live = new HashSet<Annotation>(_controller.Annotations);
            List<Annotation>? stale = null;
            foreach (var key in _visuals.Keys)
            {
                if (!live.Contains(key))
                {
                    (stale ??= new List<Annotation>()).Add(key);
                }
            }
            if (stale is not null)
            {
                foreach (var ann in stale)
                {
                    RemoveVisual(ann);
                }
            }
        }

        RepositionAll();
    }

    private void RepositionAll()
    {
        foreach (var ann in _controller.Annotations)
        {
            UpdateVisual(ann);
        }
        UpdateSpotlightShade();
        PositionMarquee(_controller.SelectedAnnotation);
        PositionSensitiveTextHighlights();
    }

    private RectangleClip? _spotlightClip;
    private SoftwareBitmap? _spotlightMaskBitmap;
    private Color _spotlightMaskColor;
    private bool _spotlightMaskOpaque;
    private SoftwareBitmapSource? _spotlightMaskSource;
    private int _spotlightMaskRequest;

    /// <summary>
    /// Draws the spotlight's tint with an even-odd fill: the whole frame, or only the rounded image
    /// card when the spotlight leaves the background alone, minus the opening. Composition clips keep
    /// an opening that reaches past the frame or card from tinting outside it. Hidden while
    /// reframing, since the original outside the crop is showing, and when the opening has no area
    /// in the image (still being drawn, or cropped away).
    /// </summary>
    private void UpdateSpotlightShade()
    {
        var ann = _controller.ActiveAnnotation is { Tool: EditTool.Spotlight } active ? active : _controller.ExistingSpotlight;
        if (ann is null || _controller.Bitmap is not { } bitmap || _controller.IsReframing || _controller.Tool == EditTool.Crop
            || !SpotlightGeometry.IsVisible(ann.Bounds, bitmap.PixelWidth, bitmap.PixelHeight))
        {
            SpotlightShade.Visibility = Visibility.Collapsed;
            SpotlightShade.Data = null;
            return;
        }

        var style = ann.Spotlight.Sanitized();
        var (scale, offX, offY) = HostLayout();
        var card = new Rect(offX, offY, bitmap.PixelWidth * scale, bitmap.PixelHeight * scale);
        // The whole opening, not its clamped bounds: a cropped circle stays part of that circle.
        var opening = SpotlightGeometry.OpeningInOutput(ann.Bounds, card, scale);
        Rect outer;
        if (style.IncludeBackground)
        {
            var frame = _controller.GetExportFrameLayout();
            outer = new Rect(offX - frame.ImageBounds.X * scale, offY - frame.ImageBounds.Y * scale,
                frame.FrameSize.Width * scale, frame.FrameSize.Height * scale);
        }
        else
        {
            outer = card;
        }

        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new RectangleGeometry { Rect = outer });
        if (opening.Width > 0 && opening.Height > 0)
        {
            group.Children.Add(style.Shape == SpotlightShape.Ellipse
                ? new EllipseGeometry
                {
                    Center = new Point(opening.X + opening.Width / 2, opening.Y + opening.Height / 2),
                    RadiusX = opening.Width / 2,
                    RadiusY = opening.Height / 2,
                }
                : new RectangleGeometry { Rect = opening });
        }
        SpotlightShade.Data = group;
        SpotlightShade.Fill = style.IncludeBackground ? SolidShade(style) : MaskedShade(style, bitmap, card, outer, opening);

        var shadeVisual = ElementCompositionPreview.GetElementVisual(SpotlightShade);
        var clipBounds = style.IncludeBackground ? outer : card;
        // Without the background the tint follows the image card's rounded corners.
        var radius = style.IncludeBackground
            ? 0f
            : (float)Math.Max(0, Math.Min(_controller.CanvasCornerRadius * scale, Math.Min(card.Width, card.Height) / 2));
        _spotlightClip ??= shadeVisual.Compositor.CreateRectangleClip();
        _spotlightClip.Left = (float)clipBounds.Left;
        _spotlightClip.Top = (float)clipBounds.Top;
        _spotlightClip.Right = (float)clipBounds.Right;
        _spotlightClip.Bottom = (float)clipBounds.Bottom;
        _spotlightClip.TopLeftRadius = _spotlightClip.TopRightRadius =
            _spotlightClip.BottomRightRadius = _spotlightClip.BottomLeftRadius = new Vector2(radius);
        shadeVisual.Clip = _spotlightClip;
        SpotlightShade.Visibility = Visibility.Visible;
    }

    private static SolidColorBrush SolidShade(SpotlightStyle style) =>
        new(Color.FromArgb(255, style.Color.R, style.Color.G, style.Color.B)) { Opacity = style.Opacity };

    /// <summary>
    /// The tint, kept to the screenshot's alpha so transparent pixels stay transparent. An opaque
    /// screenshot (or one whose mask is still being built) uses a plain fill.
    /// </summary>
    private Brush MaskedShade(SpotlightStyle style, SoftwareBitmap bitmap, Rect card, Rect outer, Rect opening)
    {
        if (!ReferenceEquals(_spotlightMaskBitmap, bitmap) || _spotlightMaskColor != style.Color)
        {
            BuildSpotlightMask(bitmap, style.Color);
        }
        if (_spotlightMaskOpaque || _spotlightMaskSource is null) return SolidShade(style);

        // An image brush fills the path's bounds: the card, widened by any opening past it. Map the
        // mask back onto the card so each tint pixel sits on its screenshot pixel.
        var bounds = outer;
        if (opening.Width > 0 && opening.Height > 0)
        {
            var left = Math.Min(outer.Left, opening.Left);
            var top = Math.Min(outer.Top, opening.Top);
            bounds = new Rect(left, top,
                Math.Max(outer.Right, opening.Right) - left, Math.Max(outer.Bottom, opening.Bottom) - top);
        }
        var sx = card.Width / Math.Max(bounds.Width, double.Epsilon);
        var sy = card.Height / Math.Max(bounds.Height, double.Epsilon);
        return new ImageBrush
        {
            ImageSource = _spotlightMaskSource,
            Stretch = Stretch.Fill,
            Opacity = style.Opacity,
            Transform = new MatrixTransform
            {
                Matrix = new Matrix(sx, 0, 0, sy, card.X - bounds.X * sx, card.Y - bounds.Y * sy),
            },
        };
    }

    private async void BuildSpotlightMask(SoftwareBitmap bitmap, Color color)
    {
        var request = ++_spotlightMaskRequest;
        _spotlightMaskBitmap = bitmap;
        _spotlightMaskColor = color;
        _spotlightMaskOpaque = false;
        var previous = _spotlightMaskSource;
        _spotlightMaskSource = null;
        previous?.Dispose();
        try
        {
            var width = bitmap.PixelWidth;
            var height = bitmap.PixelHeight;
            var pixels = new byte[checked(width * height * 4)];
            bitmap.CopyToBuffer(pixels.AsBuffer());
            var layer = await Task.Run(() => SpotlightGeometry.AlphaMaskedTint(pixels, color));
            if (request != _spotlightMaskRequest) return;
            if (layer is null)
            {
                _spotlightMaskOpaque = true;
                return;
            }

            using var mask = SoftwareBitmap.CreateCopyFromBuffer(layer.AsBuffer(), BitmapPixelFormat.Bgra8,
                width, height, BitmapAlphaMode.Premultiplied);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(mask);
            if (request != _spotlightMaskRequest)
            {
                source.Dispose();
                return;
            }
            _spotlightMaskSource = source;
            UpdateSpotlightShade();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or ArgumentException)
        {
            // The screenshot changed or closed while the mask was built; the plain fill stays.
        }
    }

    private IReadOnlyList<Rect> _sensitiveTextBounds = Array.Empty<Rect>();
    private Rect? _activeSensitiveTextBounds;
    private bool _hideLensesForReview;

    internal void HideLensesForReview(bool hide)
    {
        if (_hideLensesForReview == hide) return;
        _hideLensesForReview = hide;
        RefreshLenses();
    }

    internal void SetSensitiveTextHighlights(IReadOnlyList<Rect> bounds, Rect? activeBounds = null)
    {
        _sensitiveTextBounds = bounds;
        _activeSensitiveTextBounds = activeBounds;
        PositionSensitiveTextHighlights();
        // The flyout owns input. Don't cover a title or footer match with canvas controls.
        ZoomToolbar.Visibility = HintText.Visibility = activeBounds is null ? Visibility.Visible : Visibility.Collapsed;
        if (activeBounds is not null && SensitiveTextLayer.Children.Count > 0)
        {
            var highlight = (FrameworkElement)SensitiveTextLayer.Children[^1];
            SensitiveTextLayer.StartBringIntoView(new BringIntoViewOptions
            {
                TargetRect = new Rect(Canvas.GetLeft(highlight), Canvas.GetTop(highlight), highlight.Width, highlight.Height),
                HorizontalAlignmentRatio = 0.5,
                VerticalAlignmentRatio = 0.5,
            });
        }
    }

    private void PositionSensitiveTextHighlights()
    {
        SensitiveTextLayer.Children.Clear();
        if (_controller.Bitmap is null) return;
        var (scale, offX, offY) = HostLayout();
        foreach (var bounds in _sensitiveTextBounds)
            AddHighlight(bounds, false);
        if (_activeSensitiveTextBounds is { } active) AddHighlight(active, true);

        void AddHighlight(Rect frameBounds, bool isActive)
        {
            // Suggestions are in applied-crop pixels; the canvas may be showing the whole original.
            var bounds = _controller.FrameToView(frameBounds);
            var rectangle = new Rectangle
            {
                Style = (Style)Resources["SensitiveTextHighlightStyle"],
                Width = bounds.Width * scale,
                Height = bounds.Height * scale,
            };
            if (isActive)
            {
                rectangle.Fill = null;
                rectangle.Opacity = 1;
                rectangle.StrokeThickness = 3;
            }
            Canvas.SetLeft(rectangle, offX + bounds.X * scale);
            Canvas.SetTop(rectangle, offY + bounds.Y * scale);
            SensitiveTextLayer.Children.Add(rectangle);
        }
    }

    private void RemoveVisual(Annotation ann)
    {
        if (_visuals.Remove(ann, out var visual))
        {
            visual.ImageBitmap?.Dispose();
            if (visual.Group is not null)
            {
                AnnotationLayer.Children.Remove(visual.Group);
                return;
            }
            AnnotationLayer.Children.Remove(visual.Primary);
            if (visual.Secondary is not null)
            {
                AnnotationLayer.Children.Remove(visual.Secondary);
            }
        }
    }

    /// <summary>Targeted update for one annotation: creates its visual on first use, otherwise
    /// mutates the existing element(s) in place. This is the hot path invoked on every pointer-move
    /// while drawing/dragging/moving an annotation.</summary>
    private void UpdateVisual(Annotation ann)
    {
        var exists = _visuals.TryGetValue(ann, out var visual);
        if (exists && visual!.Tool != ann.Tool)
        {
            // Conversion and its undo keep the document object and z-order, not the old XAML element type.
            RemoveVisual(ann);
            exists = false;
        }

        if (ann.Tool == EditTool.Redact)
        {
            var isMoving = ReferenceEquals(ann, _movingAnnotation);
            if (!isMoving && ann.RedactStyle != RedactionStyle.Solid)
            {
                _controller.EnsureRedactPreview(ann);
            }
            var wantsImage = ann.RedactStyle != RedactionStyle.Solid && !isMoving
                && !ReferenceEquals(ann, _controller.ActiveAnnotation) && ann.RedactPreview is not null;
            var isImage = exists && visual!.Primary is Image;
            if (wantsImage != isImage)
            {
                RemoveVisual(ann);
                exists = false;
            }
        }

        var v = exists ? visual! : GetOrCreateVisual(ann);
        ApplyZOrder(ann, v);
        PositionVisual(ann, v);
    }

    /// <summary>
    /// Assigns a stable <c>Canvas.ZIndex</c> derived from this annotation's position in the
    /// controller's ordered <see cref="EditorController.Annotations"/> list (or, for the
    /// not-yet-committed drag preview, just above the topmost committed annotation). Recreating a
    /// visual — a redaction's placeholder Rectangle swapping for its blurred Image — changes elements in
    /// <see cref="OverlayCanvas"/>'s Children collection. Pinning ZIndex to list order keeps preview
    /// stacking stable and matching export/undo order no matter how many times an element is
    /// replaced. The fixed crop-selection and selection-marquee adorners are pinned to a much
    /// higher ZIndex in XAML so they always stay above every annotation visual.
    /// </summary>
    private void ApplyZOrder(Annotation ann, AnnotationVisual visual)
    {
        var z = AnnotationZIndex(ann);
        if (visual.Group is not null)
        {
            Canvas.SetZIndex(visual.Group, z);
            return;
        }
        Canvas.SetZIndex(visual.Primary, z);
        if (visual.Secondary is not null)
        {
            // Same ZIndex as Primary: ties are broken by Children collection order, and Primary
            // is always added before Secondary (see CreateVisual), so e.g. a rectangle's stroke
            // ring stays above its own fill.
            Canvas.SetZIndex(visual.Secondary, z);
        }
    }

    private int AnnotationZIndex(Annotation ann)
    {
        var list = _controller.Annotations;
        for (var i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], ann))
            {
                if (ann.Tool == EditTool.Redact && ann.RedactStyle == RedactionStyle.Solid)
                    return i + list.Count + 1;
                return ann.Tool switch
                {
                    EditTool.Spotlight => -list.Count - 1,
                    EditTool.Magnify => i - list.Count,
                    _ => i,
                };
            }
        }

        // Not committed yet — this is the in-progress drag preview (ActiveAnnotation). Keep it
        // above every committed annotation so the shape currently being drawn is always visible.
        return list.Count;
    }

    private AnnotationVisual GetOrCreateVisual(Annotation ann)
    {
        var visual = CreateVisual(ann);
        visual.Tool = ann.Tool;
        _visuals[ann] = visual;
        return visual;
    }

    private AnnotationVisual CreateVisual(Annotation ann)
    {
        switch (ann.Tool)
        {
            case EditTool.Rectangle:
            {
                // The fill and the stroke ring are separate so the ring can sit inside, centered on,
                // or outside the edge with the same corners the export draws.
                var stroke = new SolidColorBrush();
                var fill = new SolidColorBrush();
                var rect = new Rectangle { Fill = fill };
                MakeRotatable(rect);
                var ring = new ShapesPath { Fill = stroke, RenderTransform = new RotateTransform() };
                AnnotationLayer.Children.Add(rect);
                AnnotationLayer.Children.Add(ring);
                return new AnnotationVisual { Primary = rect, Secondary = ring, StrokeBrush = stroke, FillBrush = fill };
            }
            case EditTool.Shape:
            {
                // Closed shapes fill their outline and paint the export's stroke area above it;
                // open ones stroke the primary path.
                var stroke = new SolidColorBrush();
                var fill = new SolidColorBrush();
                var shape = new ShapesPath { Stroke = stroke, Fill = fill, RenderTransform = new RotateTransform() };
                var ring = new ShapesPath { Fill = stroke, RenderTransform = new RotateTransform() };
                AnnotationLayer.Children.Add(shape);
                AnnotationLayer.Children.Add(ring);
                return new AnnotationVisual { Primary = shape, Secondary = ring, StrokeBrush = stroke, FillBrush = fill };
            }
            case EditTool.Ellipse:
            {
                var stroke = new SolidColorBrush();
                var fill = new SolidColorBrush();
                var ellipse = new Ellipse { Stroke = stroke, Fill = fill };
                MakeRotatable(ellipse);
                AnnotationLayer.Children.Add(ellipse);
                return new AnnotationVisual { Primary = ellipse, StrokeBrush = stroke, FillBrush = fill };
            }
            case EditTool.Line:
            case EditTool.Arrow:
            {
                // One filled body (shaft, head, and caps), so a translucent color stays even, plus
                // an optional outline drawn around it.
                var fill = new SolidColorBrush();
                var stroke = new SolidColorBrush();
                var body = new Polygon { Fill = fill, FillRule = FillRule.Nonzero };
                var outline = new Polygon { Stroke = stroke };
                var group = new Canvas();
                group.Children.Add(body);
                group.Children.Add(outline);
                AnnotationLayer.Children.Add(group);
                return new AnnotationVisual { Primary = body, Secondary = outline, Group = group, StrokeBrush = stroke, FillBrush = fill };
            }
            case EditTool.Pen:
            {
                // One filled, tapered outline, so a translucent color stays even.
                var fill = new SolidColorBrush();
                var stroke = new ShapesPath { Fill = fill };
                AnnotationLayer.Children.Add(stroke);
                return new AnnotationVisual { Primary = stroke, FillBrush = fill };
            }
            case EditTool.Redact:
            {
                var isMoving = ReferenceEquals(ann, _movingAnnotation);
                var wantsImage = ann.RedactStyle != RedactionStyle.Solid && !isMoving
                    && !ReferenceEquals(ann, _controller.ActiveAnnotation) && ann.RedactPreview is not null;
                if (wantsImage)
                {
                    var img = new Image { Stretch = Stretch.Fill, Source = ann.RedactPreview };
                    AnnotationLayer.Children.Add(img);
                    return new AnnotationVisual { Primary = img };
                }
                var placeholder = new Rectangle
                {
                    Fill = new SolidColorBrush(Color.FromArgb(200, 40, 40, 40)),
                    RadiusX = 4,
                    RadiusY = 4,
                };
                AnnotationLayer.Children.Add(placeholder);
                return new AnnotationVisual { Primary = placeholder };
            }
            case EditTool.Text:
            {
                var textBrush = new SolidColorBrush();
                var fillBrush = new SolidColorBrush();
                var borderBrush = new SolidColorBrush();
                var text = new TextBlock
                {
                    Foreground = textBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var border = new Border
                {
                    Child = text,
                    Background = fillBrush,
                    BorderBrush = borderBrush,
                };
                MakeRotatable(border);
                AnnotationLayer.Children.Add(border);
                return new AnnotationVisual
                {
                    Primary = border,
                    TextBrush = textBrush,
                    FillBrush = fillBrush,
                    StrokeBrush = borderBrush,
                };
            }
            case EditTool.Callout:
            {
                var fill = new SolidColorBrush();
                var stroke = new SolidColorBrush();
                var textBrush = new SolidColorBrush();
                var path = new ShapesPath { Fill = fill, Stroke = stroke, StrokeLineJoin = PenLineJoin.Round };
                var text = new TextBlock { Foreground = textBrush, TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center, IsTextScaleFactorEnabled = false };
                var group = new Canvas { IsHitTestVisible = false };
                group.RenderTransform = new RotateTransform();
                group.Children.Add(path);
                group.Children.Add(text);
                AnnotationLayer.Children.Add(group);
                return new AnnotationVisual { Primary = path, Secondary = text, Group = group,
                    FillBrush = fill, StrokeBrush = stroke, TextBrush = textBrush };
            }
            case EditTool.Counter:
            {
                var circleBrush = new SolidColorBrush();
                var textBrush = new SolidColorBrush();
                var grid = new Grid();
                grid.Children.Add(new Ellipse { Fill = circleBrush });
                grid.Children.Add(new TextBlock
                {
                    Foreground = textBrush,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                AnnotationLayer.Children.Add(grid);
                return new AnnotationVisual { Primary = grid, StrokeBrush = circleBrush, TextBrush = textBrush };
            }
            case EditTool.Emoji:
            {
                var grid = new Grid();
                MakeRotatable(grid);
                grid.Children.Add(new TextBlock
                {
                    FontFamily = new FontFamily("Segoe UI Emoji"),
                    IsColorFontEnabled = true,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextLineBounds = TextLineBounds.Tight,
                });
                AnnotationLayer.Children.Add(grid);
                return new AnnotationVisual { Primary = grid };
            }
            case EditTool.Image:
            case EditTool.Magnify:
            {
                var image = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
                AnnotationLayer.Children.Add(image);
                return new AnnotationVisual { Primary = image };
            }
            case EditTool.Spotlight:
            {
                // The tint itself is SpotlightShade, below the image's annotations; this keeps the
                // opening's place in the annotation layer without painting anything.
                var opening = new Rectangle { IsHitTestVisible = false };
                AnnotationLayer.Children.Add(opening);
                return new AnnotationVisual { Primary = opening };
            }
            case EditTool.Pointer:
            {
                var grid = new Grid { IsHitTestVisible = false };
                MakeRotatable(grid);
                var fill = new SolidColorBrush();
                var stroke = new SolidColorBrush();
                grid.Children.Add(new Polygon
                {
                    Fill = new SolidColorBrush(),
                    Stroke = new SolidColorBrush(),
                    StrokeLineJoin = PenLineJoin.Round,
                    RenderTransform = new TranslateTransform(),
                });
                grid.Children.Add(new Polygon { Fill = fill, Stroke = stroke, StrokeLineJoin = PenLineJoin.Round });
                AnnotationLayer.Children.Add(grid);
                return new AnnotationVisual { Primary = grid, FillBrush = fill, StrokeBrush = stroke };
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(ann), ann.Tool, "Unsupported annotation tool.");
        }
    }

    /// <summary>The XAML twin of the export's ring geometry: the outer outline minus the inner rectangle.</summary>
    private static PathGeometry CreateRingGeometry(RectStrokeRing ring)
    {
        var geometry = new PathGeometry { FillRule = FillRule.EvenOdd };
        geometry.Figures.Add(OuterRingFigure(ring.Outer, ring.OuterJoin, ring.CornerSize));
        var i = ring.Inner;
        geometry.Figures.Add(PolygonFigure(
            new Point(i.Left, i.Top),
            new Point(i.Right, i.Top),
            new Point(i.Right, i.Bottom),
            new Point(i.Left, i.Bottom)));
        return geometry;
    }

    /// <summary>A rounded rectangle's ring: both edges keep the corner radius, offset by the alignment.</summary>
    private static PathGeometry CreateRoundedRingGeometry(RectD bounds, double radius, RectStrokeRing ring)
    {
        var geometry = new PathGeometry { FillRule = FillRule.EvenOdd };
        geometry.Figures.Add(OuterRingFigure(ring.Outer, StrokeJoin.Round, radius + (bounds.X - ring.Outer.X)));
        geometry.Figures.Add(OuterRingFigure(ring.Inner, StrokeJoin.Round, Math.Max(0, radius - (ring.Inner.X - bounds.X))));
        return geometry;
    }

    // Fine enough that the curved and mitered edges stay smooth when the canvas is zoomed in.
    private const float ShapeStrokeFlatteningTolerance = 0.05f;

    /// <summary>The XAML twin of a Shape-tool outline. A closed shape fills its outline and paints the
    /// stroke area the export draws, so inside and outside strokes match it exactly.</summary>
    private void PositionShape(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY, double thickness)
    {
        var b = EditorController.NormalizedBounds(ann);
        var tl = ToCanvas(new Point(b.X, b.Y), scale, offX, offY);
        var bounds = new RectD(tl.X, tl.Y, b.Width * scale, b.Height * scale);
        var closed = ann.Shape.IsClosed();
        var outline = ShapeGeometry.Outline(ann.Shape, bounds, ann.ShapeOptions);
        var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        if (outline.Curves.Count > 0)
        {
            var figure = new PathFigure { StartPoint = ToXamlPoint(outline.Start), IsClosed = true, IsFilled = true };
            foreach (var curve in outline.Curves)
            {
                figure.Segments.Add(new BezierSegment
                {
                    Point1 = ToXamlPoint(curve.Control1),
                    Point2 = ToXamlPoint(curve.Control2),
                    Point3 = ToXamlPoint(curve.End),
                });
            }
            geometry.Figures.Add(figure);
        }
        foreach (var subpath in outline.Subpaths)
        {
            var figure = PolygonFigure(subpath.Select(ToXamlPoint).ToArray());
            figure.IsClosed = closed;
            figure.IsFilled = closed;
            geometry.Figures.Add(figure);
        }

        var path = (ShapesPath)visual.Primary;
        path.Data = geometry;
        path.StrokeThickness = closed ? 0 : thickness;
        path.StrokeLineJoin = ann.LineJoin switch
        {
            StrokeJoin.Miter => PenLineJoin.Miter,
            StrokeJoin.Bevel => PenLineJoin.Bevel,
            _ => PenLineJoin.Round,
        };
        path.StrokeStartLineCap = PenLineCap.Round;
        path.StrokeEndLineCap = PenLineCap.Round;
        visual.StrokeBrush!.Color = ann.Color;
        visual.FillBrush!.Color = closed ? ann.FillColor : Microsoft.UI.Colors.Transparent;
        var start = new Point(bounds.X, bounds.Y);
        var end = new Point(bounds.X + bounds.Width, bounds.Y + bounds.Height);
        path.Fill = closed ? visual.Inside(ann, start, end) : visual.FillBrush;

        var ring = (ShapesPath)visual.Secondary!;
        if (closed)
        {
            ring.Fill = visual.Ink(ann, start, end);
            using var shape = EditorController.CreateShapeGeometry(CanvasDevice.GetSharedDevice(), outline);
            using var area = EditorController.CreateAlignedStrokeArea(
                shape, (float)thickness, ann.StrokeAlignment, ann.LineJoin, ShapeStrokeFlatteningTolerance);
            ring.Data = Win2DXamlGeometry.From(area);
        }
        else
        {
            ring.Data = null;
            path.Stroke = visual.Ink(ann, start, end);
        }

        foreach (var element in new[] { path, ring })
        {
            if (element.RenderTransform is RotateTransform rotation)
            {
                rotation.CenterX = bounds.Center.X;
                rotation.CenterY = bounds.Center.Y;
                rotation.Angle = ann.Rotation;
            }
        }
    }

    private static Point ToXamlPoint(PointD point) => new(point.X, point.Y);

    private static PathFigure OuterRingFigure(RectD o, StrokeJoin join, double c)
    {
        if (c <= 0 || join == StrokeJoin.Miter)
        {
            return PolygonFigure(
                new Point(o.Left, o.Top),
                new Point(o.Right, o.Top),
                new Point(o.Right, o.Bottom),
                new Point(o.Left, o.Bottom));
        }

        if (join == StrokeJoin.Bevel)
        {
            return PolygonFigure(
                new Point(o.Left + c, o.Top),
                new Point(o.Right - c, o.Top),
                new Point(o.Right, o.Top + c),
                new Point(o.Right, o.Bottom - c),
                new Point(o.Right - c, o.Bottom),
                new Point(o.Left + c, o.Bottom),
                new Point(o.Left, o.Bottom - c),
                new Point(o.Left, o.Top + c));
        }

        var figure = new PathFigure { StartPoint = new Point(o.Left + c, o.Top), IsClosed = true, IsFilled = true };
        void Corner(Point lineTo, Point arcTo)
        {
            figure.Segments.Add(new LineSegment { Point = lineTo });
            figure.Segments.Add(new ArcSegment { Point = arcTo, Size = new Size(c, c), SweepDirection = SweepDirection.Clockwise });
        }
        Corner(new Point(o.Right - c, o.Top), new Point(o.Right, o.Top + c));
        Corner(new Point(o.Right, o.Bottom - c), new Point(o.Right - c, o.Bottom));
        Corner(new Point(o.Left + c, o.Bottom), new Point(o.Left, o.Bottom - c));
        Corner(new Point(o.Left, o.Top + c), new Point(o.Left + c, o.Top));
        return figure;
    }

    private static PathFigure PolygonFigure(params Point[] points)
    {
        var figure = new PathFigure { StartPoint = points[0], IsClosed = true, IsFilled = true };
        foreach (var point in points.Skip(1))
        {
            figure.Segments.Add(new LineSegment { Point = point });
        }
        return figure;
    }

    /// <summary>Gives a visual a center-anchored <see cref="RotateTransform"/> so <see cref="ApplyRotation"/> can turn it in place.</summary>
    private static void MakeRotatable(FrameworkElement element)
    {
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = new RotateTransform();
    }

    private static void ApplyRotation(FrameworkElement element, double degrees)
    {
        if (element.RenderTransform is RotateTransform rotate)
        {
            rotate.Angle = degrees;
        }
    }

    private void PositionVisual(Annotation ann, AnnotationVisual visual)
    {
        var (scale, offX, offY) = HostLayout();
        var thickness = Math.Max(1, ann.Thickness * scale);

        switch (ann.Tool)
        {
            case EditTool.Rectangle:
            {
                var b = EditorController.NormalizedBounds(ann);
                var tl = ToCanvas(new Point(b.X, b.Y), scale, offX, offY);
                var rect = (Rectangle)visual.Primary;
                Canvas.SetLeft(rect, tl.X);
                Canvas.SetTop(rect, tl.Y);
                rect.Width = b.Width * scale;
                rect.Height = b.Height * scale;
                visual.StrokeBrush!.Color = ann.Color;
                visual.FillBrush!.Color = ann.FillColor;
                rect.Fill = visual.Inside(ann, new Point(), new Point(rect.Width, rect.Height));
                ApplyRotation(rect, ann.Rotation);

                var bounds = new RectD(tl.X, tl.Y, b.Width * scale, b.Height * scale);
                var radius = ShapeGeometry.ClampCornerRadius(ann.CornerRadius, b.Width, b.Height) * scale;
                rect.RadiusX = radius;
                rect.RadiusY = radius;
                var ring = (ShapesPath)visual.Secondary!;
                ring.Fill = visual.Ink(ann, tl, new Point(tl.X + bounds.Width, tl.Y + bounds.Height));
                var strokeRing = StrokeAlignmentGeometry.RectangleRing(bounds, thickness, ann.StrokeAlignment, ann.LineJoin);
                ring.Data = radius > 0 ? CreateRoundedRingGeometry(bounds, radius, strokeRing) : CreateRingGeometry(strokeRing);
                if (ring.RenderTransform is RotateTransform ringRotation)
                {
                    ringRotation.CenterX = bounds.Center.X;
                    ringRotation.CenterY = bounds.Center.Y;
                    ringRotation.Angle = ann.Rotation;
                }
                break;
            }
            case EditTool.Shape:
                PositionShape(ann, visual, scale, offX, offY, thickness);
                break;
            case EditTool.Ellipse:
            {
                var b = EditorController.NormalizedBounds(ann);
                var tl = ToCanvas(new Point(b.X, b.Y), scale, offX, offY);
                var ellipse = (Ellipse)visual.Primary;
                // XAML cannot clip to an ellipse, so inside and outside strokes are approximated
                // by stroking a smaller or larger ellipse; the export is exact.
                var centerline = StrokeAlignmentGeometry.EllipseCenterline(
                    new RectD(tl.X, tl.Y, b.Width * scale, b.Height * scale), thickness, ann.StrokeAlignment);
                Canvas.SetLeft(ellipse, centerline.X);
                Canvas.SetTop(ellipse, centerline.Y);
                ellipse.Width = centerline.Width;
                ellipse.Height = centerline.Height;
                ellipse.StrokeThickness = thickness;
                visual.StrokeBrush!.Color = ann.Color;
                visual.FillBrush!.Color = ann.FillColor;
                var local = new Point(tl.X - centerline.X, tl.Y - centerline.Y);
                var end = new Point(local.X + b.Width * scale, local.Y + b.Height * scale);
                ellipse.Stroke = visual.Ink(ann, local, end);
                ellipse.Fill = visual.Inside(ann, local, end);
                ApplyRotation(ellipse, ann.Rotation);
                break;
            }
            case EditTool.Line:
            {
                var (s, en) = EditorController.Segment(ann);
                var start = ToCanvas(new Point(s.X, s.Y), scale, offX, offY);
                var end = ToCanvas(new Point(en.X, en.Y), scale, offX, offY);
                var outline = LineGeometry.Outline(
                    new PointD(start.X, start.Y), new PointD(end.X, end.Y), ann.Thickness, ann.StartCap, ann.EndCap, scale);
                PositionBody(ann, visual, outline, start, end, scale);
                break;
            }
            case EditTool.Arrow:
                PositionArrow(ann, visual, scale, offX, offY);
                break;
            case EditTool.Pen:
                PositionPen(ann, visual, scale, offX, offY);
                break;
            case EditTool.Redact:
                PositionRedact(ann, visual, scale, offX, offY);
                break;
            case EditTool.Text:
                PositionText(ann, visual, scale, offX, offY);
                break;
            case EditTool.Callout:
                PositionCallout(ann, visual, scale, offX, offY);
                break;
            case EditTool.Counter:
                PositionCounter(ann, visual, scale, offX, offY);
                break;
            case EditTool.Emoji:
                PositionEmoji(ann, visual, scale, offX, offY);
                break;
            case EditTool.Image:
                PositionImage(ann, visual, scale, offX, offY);
                break;
            case EditTool.Pointer:
                PositionPointer(ann, visual, scale, offX, offY);
                break;
            case EditTool.Magnify:
                PositionLens(ann, visual, scale, offX, offY);
                break;
            case EditTool.Spotlight:
            {
                var b = EditorController.NormalizedBounds(ann);
                var opening = (Rectangle)visual.Primary;
                Canvas.SetLeft(opening, offX + b.X * scale);
                Canvas.SetTop(opening, offY + b.Y * scale);
                opening.Width = b.Width * scale;
                opening.Height = b.Height * scale;
                break;
            }
        }
    }

    private void PositionImage(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        var image = (Image)visual.Primary;
        var mark = ann.CaptureSnapshot() with { Bounds = new Rect(0, 0, ann.Bounds.Width, ann.Bounds.Height) };
        var extent = ScreenshotCropFrame.VisualBounds(mark);
        Canvas.SetLeft(image, offX + (ann.Bounds.X + extent.X) * scale);
        Canvas.SetTop(image, offY + (ann.Bounds.Y + extent.Y) * scale);
        image.Width = extent.Width * scale;
        image.Height = extent.Height * scale;

        // Moving only repositions the retained visual. Bound the preview surface independently of export.
        var density = Math.Min(Math.Max(1, scale * (XamlRoot?.RasterizationScale ?? 1)),
            2048 / Math.Max(extent.Width, extent.Height));
        var width = Math.Max(1, (int)Math.Ceiling(extent.Width * density));
        var height = Math.Max(1, (int)Math.Ceiling(extent.Height * density));
        var request = (new Size(mark.Bounds.Width, mark.Bounds.Height), mark.Rotation, mark.ImageAppearance, width, height);
        if (visual.ImageRender == request) return;
        try
        {
            var device = CanvasDevice.GetSharedDevice();
            visual.ImageBitmap ??= EditorController.ImageBitmap(device, mark);
            var surface = image.Source as CanvasImageSource;
            if (surface is null || visual.ImageRender?.Width != width || visual.ImageRender?.Height != height)
                surface = new CanvasImageSource(device, width, height, 96);
            using (var ds = surface.CreateDrawingSession(Microsoft.UI.Colors.Transparent))
            {
                ds.Transform = Matrix3x2.CreateTranslation((float)-extent.X, (float)-extent.Y)
                    * Matrix3x2.CreateScale((float)(width / extent.Width), (float)(height / extent.Height));
                EditorController.DrawImageAnnotation(ds, mark, visual.ImageBitmap);
            }
            image.Source = surface;
            visual.ImageRender = request;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or OutOfMemoryException)
        {
            visual.ImageBitmap?.Dispose();
            visual.ImageBitmap = null;
            visual.ImageRender = null;
            image.Source = null;
            HintText.Text = AppText.Get("ShotImagePreviewFailed");
            System.Diagnostics.Debug.WriteLine($"Image annotation preview failed: {ex}");
        }
    }

    private async void PositionLens(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        var image = (Image)visual.Primary;
        var bounds = MagnifyLens.VisualBounds(ann.Bounds);
        image.Width = image.Height = bounds.Width * scale;
        Canvas.SetLeft(image, offX + bounds.X * scale);
        Canvas.SetTop(image, offY + bounds.Y * scale);
        // While reframing, the original outside the applied crop is visible; a lens there would
        // sample beyond what Copy and Save may show, so lenses wait until the crop is applied.
        var hidden = _controller.IsReframing || _hideLensesForReview;
        image.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        if (hidden)
        {
            image.Source = null;
            visual.LensRequest = null;
            return;
        }
        if (!_controller.CanExport) return;

        var next = _controller.CaptureLensPreview(ann);
        var previous = visual.LensRequest;
        if (_movingAnnotation is { Tool: EditTool.Redact }
            && next.ShouldPauseForRedactionDrag(previous, visual.LensPausedForRedactionDrag))
        {
            // Once the sampled redactions change, keep the lens paused until release rather
            // than clearing and republishing it between pointer moves.
            visual.LensPausedForRedactionDrag = true;
            image.Source = null;
            visual.LensRequest = null;
            return;
        }
        visual.LensPausedForRedactionDrag = false;
        if (previous is not null && (previous.SameSource(next) || previous.SameSampleRedactions(next)))
        {
            if (previous.Bounds == next.Bounds && previous.Lens == next.Lens && previous.Side == next.Side
                && previous.IsInteractive == next.IsInteractive && (!visual.RenderingLens || previous.SameSource(next)))
            {
                if (!visual.RenderingLens) visual.LensRequest = next;
                return;
            }
        }
        else
        {
            // Never retain or publish a frame sampled before the current redactions.
            image.Source = null;
        }
        visual.LensRequest = next;
        if (visual.RenderingLens) return;
        visual.RenderingLens = true;
        var request = next;
        try
        {
            // Keep only the newest request queued. During a move, show completed frames from the
            // same redacted source rather than discarding every frame while the pointer is moving.
            while (true)
            {
                byte[]? pixels = null;
                Exception? failure = null;
                try
                {
                    pixels = await _controller.RenderLensPreviewAsync(request);
                }
                catch (OperationCanceledException) when (request.Document.IsCancellationRequested || _controller.IsReframing)
                {
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or ArgumentException or OutOfMemoryException)
                {
                    failure = ex;
                }
                if (_visuals.GetValueOrDefault(ann) != visual) return;
                var latest = visual.LensRequest;
                var isLatest = ReferenceEquals(latest, request);
                if (failure is not null && isLatest)
                {
                    // Only the request still on screen may clear the lens; a superseded failure is ignored.
                    image.Source = null;
                    visual.LensRequest = null;
                    HintText.Text = AppText.Get("ShotToolsLensFailed");
                    System.Diagnostics.Debug.WriteLine($"Lens preview failed: {failure}");
                    return;
                }
                if (pixels is not null && latest?.CanUseCompletedFrame(request) == true && !_controller.IsReframing)
                {
                    try
                    {
                        if (image.Source is not WriteableBitmap bitmap || bitmap.PixelWidth != request.Side)
                            bitmap = new WriteableBitmap(request.Side, request.Side);
                        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
                        bitmap.Invalidate();
                        image.Source = bitmap;
                    }
                    catch (Exception ex) when (!isLatest && ex is (System.Runtime.InteropServices.COMException or IOException or ArgumentException or OutOfMemoryException))
                    {
                        System.Diagnostics.Debug.WriteLine($"Intermediate lens preview failed: {ex}");
                    }
                }
                // Stop when hidden, when caught up, or when the latest request belongs to a view that
                // has already been replaced (the next layout pass posts a fresh one).
                if (latest is null || isLatest || latest.Document.IsCancellationRequested) return;
                request = latest;
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or ArgumentException or OutOfMemoryException)
        {
            // Publishing the latest request failed.
            if (ReferenceEquals(visual.LensRequest, request))
            {
                image.Source = null;
                visual.LensRequest = null;
                HintText.Text = AppText.Get("ShotToolsLensFailed");
            }
            System.Diagnostics.Debug.WriteLine($"Lens preview failed: {ex}");
        }
        finally
        {
            visual.RenderingLens = false;
        }
    }

    // XAML shapes cannot blur, so the preview shows the shadow as a soft-edged silhouette; the
    // export draws the real blurred shadow. The offset is counter-rotated so it stays
    // screen-aligned like the export's.
    private static void PositionPointer(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        var b = EditorController.NormalizedBounds(ann);
        var tl = ToCanvas(new Point(b.X, b.Y), scale, offX, offY);
        var width = b.Width * scale;
        var height = b.Height * scale;
        var pointer = ann.Pointer;
        var grid = (Grid)visual.Primary;
        grid.Width = width;
        grid.Height = height;
        grid.Opacity = Math.Clamp(pointer.Opacity, 0, 1);
        ApplyRotation(grid, ann.Rotation);

        var fit = PointerGeometry.Fit(new RectD(0, 0, width, height));
        var points = new PointCollection();
        foreach (var p in PointerGeometry.Outline(pointer.Style))
        {
            points.Add(new Point(fit.X + p.X * fit.Width, fit.Y + p.Y * fit.Height));
        }

        var body = (Polygon)grid.Children[1];
        body.Points = points;
        visual.FillBrush!.Color = pointer.Fill;
        visual.StrokeBrush!.Color = pointer.Stroke;
        body.StrokeThickness = pointer.StrokeWidth * scale;

        var shadowShape = (Polygon)grid.Children[0];
        var shadow = pointer.Shadow;
        var showsShadow = shadow.Enabled && shadow.Opacity > 0;
        shadowShape.Visibility = showsShadow ? Visibility.Visible : Visibility.Collapsed;
        if (showsShadow)
        {
            var shadowPoints = new PointCollection();
            foreach (var p in points)
            {
                shadowPoints.Add(p);
            }
            shadowShape.Points = shadowPoints;
            ((SolidColorBrush)shadowShape.Fill).Color = Color.FromArgb(pointer.Fill.A, 0, 0, 0);
            ((SolidColorBrush)shadowShape.Stroke).Color = Color.FromArgb(pointer.Stroke.A, 0, 0, 0);
            shadowShape.StrokeThickness = pointer.StrokeWidth > 0 ? (pointer.StrokeWidth + shadow.Blur * 0.5) * scale : 0;
            shadowShape.Opacity = Math.Clamp(shadow.Opacity, 0, 1) * (shadow.Blur > 0 ? 0.75 : 1);
            var radians = -ann.Rotation * Math.PI / 180.0;
            var dx = shadow.OffsetX * scale;
            var dy = shadow.OffsetY * scale;
            var translate = (TranslateTransform)shadowShape.RenderTransform;
            translate.X = dx * Math.Cos(radians) - dy * Math.Sin(radians);
            translate.Y = dx * Math.Sin(radians) + dy * Math.Cos(radians);
        }

        Canvas.SetLeft(grid, tl.X);
        Canvas.SetTop(grid, tl.Y);
    }

    private static void PositionEmoji(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        var b = ann.Bounds;
        var tl = ToCanvas(new Point(b.X, b.Y), scale, offX, offY);
        var side = b.Width * scale;
        var grid = (Grid)visual.Primary;
        grid.Width = side;
        grid.Height = side;
        ApplyRotation(grid, ann.Rotation);

        var textBlock = (TextBlock)grid.Children[0];
        textBlock.Text = ann.Text;
        textBlock.FontSize = EmojiAnnotationMath.GlyphFontSize(side);

        Canvas.SetLeft(grid, tl.X);
        Canvas.SetTop(grid, tl.Y);
    }

    private static void PositionArrow(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        var (s, en) = EditorController.Segment(ann);
        var start = ToCanvas(new Point(s.X, s.Y), scale, offX, offY);
        var end = ToCanvas(new Point(en.X, en.Y), scale, offX, offY);
        // Sizes come from the image-pixel width and scale with the view, matching the export.
        var outline = ArrowGeometry.Build(
            new PointD(start.X, start.Y),
            new PointD(end.X, end.Y),
            ann.Thickness,
            ann.Arrow,
            ann.StartCap,
            ann.LineJoin,
            scale, ann.SizeScale);

        PositionBody(ann, visual, outline.Points, start, end, scale);
    }

    /// <summary>
    /// Shows an arrow's or line's filled body and its outline. A centered outline is drawn over
    /// the body and an outside one at double width behind it, both exact. XAML cannot clip to
    /// the body, so an inside outline is shown centered here; the export draws it exactly.
    /// </summary>
    private static void PositionBody(Annotation ann, AnnotationVisual visual, IReadOnlyList<PointD> points, Point start, Point end, double scale)
    {
        visual.FillBrush!.Color = ann.Color;
        var body = (Polygon)visual.Primary;
        SetPoints(body, points);
        body.Fill = visual.Ink(ann, start, end, ann.Thickness * scale);

        var outline = (Polygon)visual.Secondary!;
        var hasOutline = ann.OutlineWidth > 0 && points.Count >= 3;
        outline.Visibility = hasOutline ? Visibility.Visible : Visibility.Collapsed;
        if (!hasOutline)
        {
            return;
        }
        var isOutside = ann.StrokeAlignment == StrokeAlignment.Outside;
        visual.StrokeBrush!.Color = ann.OutlineColor;
        outline.StrokeThickness = ann.OutlineWidth * scale * (isOutside ? 2 : 1);
        outline.StrokeLineJoin = ann.LineJoin switch
        {
            StrokeJoin.Miter => PenLineJoin.Miter,
            StrokeJoin.Bevel => PenLineJoin.Bevel,
            _ => PenLineJoin.Round,
        };
        Canvas.SetZIndex(outline, isOutside ? 0 : 2);
        Canvas.SetZIndex(body, 1);
        SetPoints(outline, points);
    }

    private static void SetPoints(Polygon polygon, IReadOnlyList<PointD> points)
    {
        polygon.Points.Clear();
        foreach (var point in points)
        {
            polygon.Points.Add(new Point(point.X, point.Y));
        }
    }

    private static void PositionPen(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        visual.FillBrush!.Color = ann.Color;
        // The outline is built in image pixels, where its thresholds are defined, then placed.
        var outline = PenGeometry.Outline(ann.Points.Select(p => new PointD(p.X, p.Y)).ToArray(), ann.Thickness);
        var geometry = new PathGeometry();
        if (outline.Count >= 3)
        {
            Point Place(PointD p) => ToCanvas(new Point(p.X, p.Y), scale, offX, offY);
            var figure = new PathFigure { StartPoint = Place(outline[0]), IsClosed = true, IsFilled = true };
            // Quadratic curves through each pair of points' midpoints keep the edge from looking faceted.
            for (var i = 0; i < outline.Count; i++)
            {
                var point = outline[i];
                var next = outline[(i + 1) % outline.Count];
                figure.Segments.Add(new QuadraticBezierSegment
                {
                    Point1 = Place(point),
                    Point2 = Place(new PointD((point.X + next.X) / 2, (point.Y + next.Y) / 2)),
                });
            }
            geometry.Figures.Add(figure);
        }
        ((ShapesPath)visual.Primary).Data = geometry;
    }

    private void PositionRedact(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        var b = EditorController.NormalizedBounds(ann);
        var tl = ToCanvas(new Point(b.X, b.Y), scale, offX, offY);
        var w = b.Width * scale;
        var h = b.Height * scale;
        // Redaction samples the screenshot, so like the export it never paints past the image.
        var imageWidth = (_controller.Bitmap?.PixelWidth ?? 0) * scale;
        var imageHeight = (_controller.Bitmap?.PixelHeight ?? 0) * scale;
        var clip = new RectangleGeometry
        {
            Rect = new Rect(offX - tl.X, offY - tl.Y, Math.Max(0, imageWidth), Math.Max(0, imageHeight)),
        };

        if (visual.Primary is Image img)
        {
            Canvas.SetLeft(img, tl.X);
            Canvas.SetTop(img, tl.Y);
            img.Width = w;
            img.Height = h;
            img.Source = ann.RedactPreview;
            img.Clip = clip;
        }
        else if (visual.Primary is Rectangle rect)
        {
            // Solid redactions are opaque immediately, including while moving/drawing. Do not
            // briefly expose pixels through the rounded translucent blur-preview placeholder.
            var isSolid = ann.RedactStyle == RedactionStyle.Solid;
            rect.Fill = new SolidColorBrush(isSolid ? Microsoft.UI.Colors.Black : Color.FromArgb(200, 40, 40, 40));
            rect.RadiusX = rect.RadiusY = isSolid ? 0 : 4;
            Canvas.SetLeft(rect, tl.X);
            Canvas.SetTop(rect, tl.Y);
            rect.Width = w;
            rect.Height = h;
            rect.Clip = clip;
        }
    }

    private static void PositionText(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        var decorated = ann.TextBoxStyle.DecoratedBounds(ann.Bounds);
        var tl = ToCanvas(new Point(decorated.X, decorated.Y), scale, offX, offY);
        var border = (Border)visual.Primary;
        var text = (TextBlock)border.Child;
        text.Text = ann.Text;
        visual.TextBrush!.Color = ann.Color;
        visual.FillBrush!.Color = ann.TextBoxStyle.BackgroundColor;
        visual.StrokeBrush!.Color = ann.TextBoxStyle.BorderColor;
        text.FontSize = ann.FontSize * scale;
        text.FontFamily = new FontFamily(ann.FontFamily);
        text.FontWeight = ann.Bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
        text.FontStyle = ann.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;

        var decorations = Windows.UI.Text.TextDecorations.None;
        if (ann.Underline)
        {
            decorations |= Windows.UI.Text.TextDecorations.Underline;
        }

        if (ann.Strikethrough)
        {
            decorations |= Windows.UI.Text.TextDecorations.Strikethrough;
        }
        text.TextDecorations = decorations;
        border.Width = Math.Max(1, decorated.Width * scale);
        border.Height = Math.Max(1, decorated.Height * scale);
        border.Padding = new Thickness(0);
        border.BorderThickness = new Thickness(Math.Max(0, ann.TextBoxStyle.BorderWidth * scale));
        border.CornerRadius = new CornerRadius(Math.Max(0, ann.TextBoxStyle.CornerRadius * scale));
        ApplyRotation(border, ann.Rotation);

        Canvas.SetLeft(border, tl.X);
        Canvas.SetTop(border, tl.Y);
    }

    private static void PositionCallout(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        var b = ann.Bounds;
        var tip = ann.Points.Count == 1 ? ann.Points[0] : new Vector2((float)b.X, (float)b.Y);
        var body = EditorController.ToRectD(b);
        var path = (ShapesPath)visual.Primary;
        path.Data = CalloutXamlGeometry.Create(body, new(tip.X, tip.Y), ann.TextBoxStyle,
            ann.PointerWidth, ann.CalloutShape, scale, offX, offY);
        path.StrokeThickness = ann.TextBoxStyle.BorderWidth * scale;
        visual.FillBrush!.Color = ann.TextBoxStyle.BackgroundColor;
        visual.StrokeBrush!.Color = ann.TextBoxStyle.BorderColor;
        var text = (TextBlock)visual.Secondary!;
        visual.TextBrush!.Color = ann.Color;
        text.Text = ann.Text;
        text.FontSize = ann.FontSize * scale;
        text.FontFamily = new FontFamily(ann.FontFamily);
        text.FontWeight = ann.Bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
        text.FontStyle = ann.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;
        var decorations = Windows.UI.Text.TextDecorations.None;
        if (ann.Underline) decorations |= Windows.UI.Text.TextDecorations.Underline;
        if (ann.Strikethrough) decorations |= Windows.UI.Text.TextDecorations.Strikethrough;
        text.TextDecorations = decorations;
        var area = ann.CalloutInk.Apply(CalloutGeometry.TextArea(body, ann.CalloutShape, ann.TextBoxStyle));
        text.TextWrapping = ann.UsesCalloutSoftWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        text.Width = area.Width * scale;
        text.Height = area.Height * scale;
        Canvas.SetLeft(text, area.X * scale + offX);
        Canvas.SetTop(text, area.Y * scale + offY);
        var center = ToCanvas(new Point(b.X + b.Width / 2, b.Y + b.Height / 2), scale, offX, offY);
        var rotation = (RotateTransform)visual.Group!.RenderTransform;
        rotation.CenterX = center.X;
        rotation.CenterY = center.Y;
        rotation.Angle = ann.Rotation;
    }

    private static void PositionCounter(Annotation ann, AnnotationVisual visual, double scale, double offX, double offY)
    {
        var b = EditorController.InteractionBounds(ann);
        var tl = ToCanvas(new Point(b.X, b.Y), scale, offX, offY);
        var diameter = b.Width * scale;
        var grid = (Grid)visual.Primary;
        grid.Width = diameter;
        grid.Height = diameter;
        visual.StrokeBrush!.Color = ann.Color;

        var textBlock = (TextBlock)grid.Children[1];
        textBlock.Text = ann.Number.ToString();
        textBlock.FontSize = diameter * 0.5;
        visual.TextBrush!.Color = ann.TextColor;

        Canvas.SetLeft(grid, tl.X);
        Canvas.SetTop(grid, tl.Y);
    }

    private void PositionMarquee(Annotation? ann)
    {
        // A selection hidden by the crop has nothing to grab; handles outside it never respond.
        PositionMarqueeCore(ann is not null && _controller.IsAnnotationVisible(ann) ? ann : null);
        if (ann is null || !_controller.ClipsToAppliedCrop) return;
        var card = new Rect(Canvas.GetLeft(ImageCard), Canvas.GetTop(ImageCard), ImageCard.Width, ImageCard.Height);
        foreach (var handle in new FrameworkElement[]
        {
            TopLeftResizeHandle, TopRightResizeHandle, BottomLeftResizeHandle, BottomRightResizeHandle,
            StartEndpointHandle, EndEndpointHandle, ArrowBendHandle,
        })
        {
            if (handle.Visibility != Visibility.Visible) continue;
            var center = new Point(Canvas.GetLeft(handle) + handle.Width / 2, Canvas.GetTop(handle) + handle.Height / 2);
            if (!card.Contains(center)) handle.Visibility = Visibility.Collapsed;
        }
    }

    private void PositionMarqueeCore(Annotation? ann)
    {
        HideSelectionHandles();
        if (ann is null)
        {
            SelectionMarquee.Visibility = Visibility.Collapsed;
            return;
        }

        var (scale, offX, offY) = HostLayout();
        if (ann.Tool is EditTool.Line or EditTool.Arrow)
        {
            SelectionMarquee.Visibility = Visibility.Collapsed;
            var (start, end) = EditorController.Segment(ann);
            PositionHandle(StartEndpointHandle, ToCanvas(new Point(start.X, start.Y), scale, offX, offY));
            PositionHandle(EndEndpointHandle, ToCanvas(new Point(end.X, end.Y), scale, offX, offY));
            StartEndpointHandle.Visibility = Visibility.Visible;
            EndEndpointHandle.Visibility = Visibility.Visible;
            if (ann.Tool == EditTool.Arrow)
            {
                var handle = ArrowGeometry.Handle(new PointD(start.X, start.Y), new PointD(end.X, end.Y), ann.Arrow.Bend);
                PositionHandle(ArrowBendHandle, ToCanvas(new Point(handle.X, handle.Y), scale, offX, offY));
                ArrowBendHandle.Visibility = Visibility.Visible;
            }
            return;
        }

        var b = EditorController.NormalizedBounds(ann);
        var tl = ToCanvas(new Point(b.X, b.Y), scale, offX, offY);

        if (ann.Tool == EditTool.Magnify)
        {
            SelectionMarquee.Visibility = Visibility.Collapsed;
            Canvas.SetLeft(LensSelectionRing, tl.X);
            Canvas.SetTop(LensSelectionRing, tl.Y);
            LensSelectionRing.Width = LensSelectionRing.Height = b.Width * scale;
            LensSelectionRing.Visibility = Visibility.Visible;
            PositionHandle(EndEndpointHandle, ToCanvas(LensHandle(b), scale, offX, offY));
            EndEndpointHandle.Visibility = Visibility.Visible;
            return;
        }

        if (EditorController.RotationFrame(ann) is { } frame)
        {
            PositionRotatedMarquee(frame.Bounds, frame.Rotation, scale, offX, offY);
            if (ann.Tool == EditTool.Callout && ann.Points.Count == 1)
            {
                var tip = RotatableAnnotationGeometry.Rotate(new PointD(ann.Points[0].X, ann.Points[0].Y),
                    new RectD(b.X, b.Y, b.Width, b.Height).Center, ann.Rotation);
                PositionHandle(EndEndpointHandle, ToCanvas(new Point(tip.X, tip.Y), scale, offX, offY));
                EndEndpointHandle.Visibility = Visibility.Visible;
            }
            return;
        }

        SetMarqueeRotation(0);
        SelectionMarquee.Width = Math.Max(b.Width * scale, 8) + 12;
        SelectionMarquee.Height = Math.Max(b.Height * scale, 8) + 12;
        Canvas.SetLeft(SelectionMarquee, tl.X - 6);
        Canvas.SetTop(SelectionMarquee, tl.Y - 6);
        SelectionMarquee.Visibility = Visibility.Visible;
        PositionHandle(TopLeftResizeHandle, tl);
        PositionHandle(TopRightResizeHandle, new Point(tl.X + b.Width * scale, tl.Y));
        PositionHandle(BottomLeftResizeHandle, new Point(tl.X, tl.Y + b.Height * scale));
        PositionHandle(BottomRightResizeHandle, new Point(tl.X + b.Width * scale, tl.Y + b.Height * scale));
        TopLeftResizeHandle.Visibility = Visibility.Visible;
        TopRightResizeHandle.Visibility = Visibility.Visible;
        BottomLeftResizeHandle.Visibility = Visibility.Visible;
        BottomRightResizeHandle.Visibility = Visibility.Visible;
        if (ann.Tool == EditTool.Callout && ann.Points.Count == 1)
        {
            var tip = ann.Points[0];
            PositionHandle(EndEndpointHandle, ToCanvas(new Point(tip.X, tip.Y), scale, offX, offY));
            EndEndpointHandle.Visibility = Visibility.Visible;
        }
    }

    private Point LensHandle(Rect bounds) => new(
        !_controller.AllowsCanvasExpansion && bounds.Right > _controller.Bitmap!.PixelWidth ? bounds.Left : bounds.Right,
        bounds.Y + bounds.Height / 2);

    private void HideSelectionHandles()
    {
        LensSelectionRing.Visibility = Visibility.Collapsed;
        TopLeftResizeHandle.Visibility = Visibility.Collapsed;
        TopRightResizeHandle.Visibility = Visibility.Collapsed;
        BottomLeftResizeHandle.Visibility = Visibility.Collapsed;
        BottomRightResizeHandle.Visibility = Visibility.Collapsed;
        StartEndpointHandle.Visibility = Visibility.Collapsed;
        EndEndpointHandle.Visibility = Visibility.Collapsed;
        ArrowBendHandle.Visibility = Visibility.Collapsed;
        RotationHandle.Visibility = Visibility.Collapsed;
        RotationHandleStem.Visibility = Visibility.Collapsed;
    }

    /// <summary>Rotates the dashed marquee (and the square corner grips) so they hug a rotated sticker.</summary>
    private void SetMarqueeRotation(double degrees)
    {
        foreach (var element in new FrameworkElement[]
                 {
                     SelectionMarquee, TopLeftResizeHandle, TopRightResizeHandle, BottomLeftResizeHandle, BottomRightResizeHandle,
                 })
        {
            if (element.RenderTransform is not RotateTransform rotate)
            {
                rotate = new RotateTransform();
                element.RenderTransformOrigin = new Point(0.5, 0.5);
                element.RenderTransform = rotate;
            }
            rotate.Angle = degrees;
        }
    }

    /// <summary>Canvas-space geometry shared by the marquee, corner grips, and the rotation grip.</summary>
    private (RectD Bounds, double Offset) CanvasStickerGeometry(Rect pixelBounds, double scale, double offX, double offY)
    {
        var tl = ToCanvas(new Point(pixelBounds.X, pixelBounds.Y), scale, offX, offY);
        var bounds = new RectD(tl.X, tl.Y, pixelBounds.Width * scale, pixelBounds.Height * scale);
        return (bounds, RotatableAnnotationGeometry.RotationHandleOffset(bounds.Height));
    }

    private void PositionRotatedMarquee(Rect pixelBounds, double rotation, double scale, double offX, double offY)
    {
        var (bounds, offset) = CanvasStickerGeometry(pixelBounds, scale, offX, offY);
        var center = bounds.Center;

        SetMarqueeRotation(rotation);
        SelectionMarquee.Width = Math.Max(bounds.Width, 8) + 12;
        SelectionMarquee.Height = Math.Max(bounds.Height, 8) + 12;
        Canvas.SetLeft(SelectionMarquee, center.X - SelectionMarquee.Width / 2);
        Canvas.SetTop(SelectionMarquee, center.Y - SelectionMarquee.Height / 2);
        SelectionMarquee.Visibility = Visibility.Visible;

        var corners = RotatableAnnotationGeometry.Corners(bounds, rotation);
        PositionHandle(TopLeftResizeHandle, new Point(corners[0].X, corners[0].Y));
        PositionHandle(TopRightResizeHandle, new Point(corners[1].X, corners[1].Y));
        PositionHandle(BottomLeftResizeHandle, new Point(corners[2].X, corners[2].Y));
        PositionHandle(BottomRightResizeHandle, new Point(corners[3].X, corners[3].Y));
        TopLeftResizeHandle.Visibility = Visibility.Visible;
        TopRightResizeHandle.Visibility = Visibility.Visible;
        BottomLeftResizeHandle.Visibility = Visibility.Visible;
        BottomRightResizeHandle.Visibility = Visibility.Visible;

        var grip = RotatableAnnotationGeometry.RotationHandle(bounds, rotation, offset);
        var topCenter = RotatableAnnotationGeometry.Rotate(new PointD(center.X, bounds.Top), center, rotation);
        RotationHandleStem.X1 = topCenter.X;
        RotationHandleStem.Y1 = topCenter.Y;
        RotationHandleStem.X2 = grip.X;
        RotationHandleStem.Y2 = grip.Y;
        RotationHandleStem.Visibility = Visibility.Visible;
        PositionHandle(RotationHandle, new Point(grip.X, grip.Y));
        RotationHandle.Visibility = Visibility.Visible;
    }

    private bool IsRotationHandleAt(Point point, Annotation ann)
    {
        if (EditorController.RotationFrame(ann) is not { } frame)
        {
            return false;
        }
        var (scale, offX, offY) = HostLayout();
        var (bounds, offset) = CanvasStickerGeometry(frame.Bounds, scale, offX, offY);
        var grip = RotatableAnnotationGeometry.RotationHandle(bounds, frame.Rotation, offset);
        return RotatableAnnotationGeometry.Distance(new PointD(point.X, point.Y), grip) <= 11;
    }

    private static void PositionHandle(FrameworkElement handle, Point center)
    {
        Canvas.SetLeft(handle, center.X - handle.Width / 2);
        Canvas.SetTop(handle, center.Y - handle.Height / 2);
    }

    private AnnotationResizeHandle? ResizeHandleAt(Point point, Annotation ann)
    {
        if (ann.Tool is EditTool.Line or EditTool.Arrow)
        {
            return null;
        }
        var (scale, offX, offY) = HostLayout();

        if (ann.Tool == EditTool.Magnify)
        {
            var rim = ToCanvas(LensHandle(ann.Bounds), scale, offX, offY);
            var centerX = offX + (ann.Bounds.X + ann.Bounds.Width / 2) * scale;
            return Math.Abs(point.X - rim.X) <= Math.Min(10, Math.Abs(point.X - centerX)) && Math.Abs(point.Y - rim.Y) <= 10
                ? AnnotationResizeHandle.LensRim : null;
        }
        if (ann.Tool is EditTool.Emoji or EditTool.Pointer || ann.IsRotated)
        {
            var (stickerBounds, _) = CanvasStickerGeometry(EditorController.InteractionBounds(ann), scale, offX, offY);
            var corners = RotatableAnnotationGeometry.Corners(stickerBounds, ann.Rotation);
            var order = new[]
            {
                AnnotationResizeHandle.TopLeft, AnnotationResizeHandle.TopRight,
                AnnotationResizeHandle.BottomLeft, AnnotationResizeHandle.BottomRight,
            };
            for (var i = 0; i < corners.Length; i++)
            {
                if (RotatableAnnotationGeometry.Distance(new PointD(point.X, point.Y), corners[i]) <= 9)
                {
                    return order[i];
                }
            }
            return null;
        }

        var b = EditorController.InteractionBounds(ann);
        var tl = ToCanvas(new Point(b.Left, b.Top), scale, offX, offY);
        var br = ToCanvas(new Point(b.Right, b.Bottom), scale, offX, offY);
        var handles = new[]
        {
            (AnnotationResizeHandle.TopLeft, tl),
            (AnnotationResizeHandle.TopRight, new Point(br.X, tl.Y)),
            (AnnotationResizeHandle.BottomLeft, new Point(tl.X, br.Y)),
            (AnnotationResizeHandle.BottomRight, br),
        };
        foreach (var (handle, center) in handles)
        {
            if (Math.Abs(point.X - center.X) <= 8 && Math.Abs(point.Y - center.Y) <= 8)
            {
                return handle;
            }
        }
        return null;
    }

    /// <param name="allowBend">Only an arrow that was already selected shows its bend handle, so
    /// only then may pressing near its middle bend it rather than move it.</param>
    private bool TryBeginEndpointDrag(Point point, Annotation ann, bool allowBend)
    {
        if (ann.Tool is not (EditTool.Line or EditTool.Arrow))
        {
            return false;
        }
        var (scale, offX, offY) = HostLayout();
        var (start, end) = EditorController.Segment(ann);
        var startCanvas = ToCanvas(new Point(start.X, start.Y), scale, offX, offY);
        var endCanvas = ToCanvas(new Point(end.X, end.Y), scale, offX, offY);
        var startDistance = Math.Sqrt(Math.Pow(point.X - startCanvas.X, 2) + Math.Pow(point.Y - startCanvas.Y, 2));
        var endDistance = Math.Sqrt(Math.Pow(point.X - endCanvas.X, 2) + Math.Pow(point.Y - endCanvas.Y, 2));
        if (allowBend && ann.Tool == EditTool.Arrow)
        {
            // The bend handle sits on the curve's midpoint, between the two endpoint handles.
            var handle = ArrowGeometry.Handle(new PointD(start.X, start.Y), new PointD(end.X, end.Y), ann.Arrow.Bend);
            var handleCanvas = ToCanvas(new Point(handle.X, handle.Y), scale, offX, offY);
            var bendDistance = Math.Sqrt(Math.Pow(point.X - handleCanvas.X, 2) + Math.Pow(point.Y - handleCanvas.Y, 2));
            if (bendDistance <= 10 && bendDistance < Math.Min(startDistance, endDistance))
            {
                _bendAnnotation = ann;
                return true;
            }
        }
        if (Math.Min(startDistance, endDistance) > 10)
        {
            return false;
        }
        _endpointAnnotation = ann;
        _movingStartEndpoint = startDistance < endDistance;
        return true;
    }

    private static Point ToCanvas(Point pixel, double scale, double offX, double offY) =>
        new(pixel.X * scale + offX, pixel.Y * scale + offY);

    // -- Crop selection (pure UI state; never becomes an annotation) -------------------------

    internal bool IsDraggingCrop => _dragging && _controller.Tool == EditTool.Crop;

    // Crop drafts are in source pixels, so they wait until Crop shows the whole original.
    private ScreenshotCropLayout? CropLayout =>
        _controller.IsCropViewReady && _controller.Bitmap is { } bitmap &&
        ImageCard.Width > 0 && ImageCard.Height > 0 && ViewportScrollView.ZoomFactor > 0
            ? new ScreenshotCropLayout(
                new RectD(Canvas.GetLeft(ImageCard), Canvas.GetTop(ImageCard), ImageCard.Width, ImageCard.Height),
                bitmap.PixelWidth, bitmap.PixelHeight, ViewportScrollView.ZoomFactor)
            : null;

    /// <summary>True when the handles differ from the applied crop, so Apply would change the output.</summary>
    internal bool HasChangedCropDraft => !_dragging && CropDraftDiffers;

    private bool CropDraftDiffers => _controller.IsCropViewReady && _cropBounds != _controller.AppliedCrop;

    /// <summary>Returns the handles to the applied crop. A draft never touches history or Redo.</summary>
    public void ClearCropSelection()
    {
        if (IsDraggingCrop) FinishPointerInteraction();
        SetCropSelection(_controller.Tool == EditTool.Crop ? _controller.AppliedCrop : null);
    }

    /// <summary>Selects the whole original; applying it removes the crop.</summary>
    internal void SelectAllCrop()
    {
        if (CropLayout is null || _capturedPointer is not null) return;
        SetCropSelection(null);
    }

    /// <summary>The draft to apply, in source pixels (<c>null</c> is the full image), if it changes the output.</summary>
    internal bool TryGetCropDraft(out PixelRect? draft)
    {
        draft = _cropBounds;
        return HasChangedCropDraft;
    }

    private void UpdateCropSelection(Point end, bool isFinal = false)
    {
        if (CropLayout is not { } layout) return;
        var pixels = layout.Drag(_cropMode, _cropDragOriginal, new(_dragStart.X, _dragStart.Y), new(end.X, end.Y));
        // A click or tiny draw clears a first selection, but never turns a reframe into "no crop".
        if (_cropMode == CropDragMode.Draw && pixels is null && _controller.HasAppliedCrop) pixels = _cropDragOriginal;
        SetCropSelection(pixels, preview: !isFinal);
    }

    private void SetCropSelection(PixelRect? pixels, bool preview = false)
    {
        _cropBounds = pixels;
        PositionCropSelection();
        if (_controller.Tool == EditTool.Crop) UpdateHint();
        _controller.HasPendingCrop = CropDraftDiffers;
        if (preview) return;
        CropSelectionAvailabilityChanged?.Invoke(this, CropDraftDiffers);
        UpdateCanvasAccessibleName(_controller.SelectedAnnotation);
    }

    private void PositionCropSelection()
    {
        if (CropLayout is not { } layout)
        {
            CropOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var image = layout.Image;
        var rect = layout.Bounds(_cropBounds);
        Canvas.SetLeft(CropShade, image.Left);
        Canvas.SetTop(CropShade, image.Top);
        CropShade.Width = image.Width;
        CropShade.Height = image.Height;
        CropShade.BorderThickness = new Thickness(rect.Left - image.Left, rect.Top - image.Top,
            Math.Max(0, image.Right - rect.Right), Math.Max(0, image.Bottom - rect.Bottom));

        // The frame follows the zoomed image, but the grips and stroke stay the same size on screen.
        Canvas.SetLeft(CropFrame, rect.Left);
        Canvas.SetTop(CropFrame, rect.Top);
        CropFrame.Width = rect.Width * layout.Zoom;
        CropFrame.Height = rect.Height * layout.Zoom;
        CropFrameScale.ScaleX = CropFrameScale.ScaleY = 1 / layout.Zoom;
        CropTop.Visibility = CropBottom.Visibility = CropFrame.Width >= 40 ? Visibility.Visible : Visibility.Collapsed;
        CropLeft.Visibility = CropRight.Visibility = CropFrame.Height >= 40 ? Visibility.Visible : Visibility.Collapsed;
        CropOverlay.Visibility = Visibility.Visible;
    }

    private static InputSystemCursor CropCursor(CropDragMode mode) => mode switch
    {
        CropDragMode.TopLeft or CropDragMode.BottomRight => DiagonalCursor,
        CropDragMode.TopRight or CropDragMode.BottomLeft => ReverseDiagonalCursor,
        CropDragMode.Left or CropDragMode.Right => HorizontalCursor,
        CropDragMode.Top or CropDragMode.Bottom => VerticalCursor,
        CropDragMode.Move => MoveCursor,
        _ => DrawCursor,
    };

    private void OnOverlayPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_controller.Tool == EditTool.Crop && _capturedPointer is null && !_spacePressed)
            ProtectedCursor = ArrowCursor;
    }

    // Handle crop keys before the parent ScrollView can consume the arrows for panning.
    private void OnCropKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (CropLayout is not { } layout || _capturedPointer is not null || Down(VirtualKey.Control)) return;
        var alt = Down(VirtualKey.Menu);
        var shift = Down(VirtualKey.Shift);
        if (e.Key == VirtualKey.Enter && !alt && !shift && HasChangedCropDraft)
        {
            if (!e.KeyStatus.WasKeyDown) ApplyCropRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }
        if (!alt && !_cropBounds.HasValue) return;
        var step = shift ? 10 : 1;
        var dx = e.Key == VirtualKey.Left ? -step : e.Key == VirtualKey.Right ? step : 0;
        var dy = e.Key == VirtualKey.Up ? -step : e.Key == VirtualKey.Down ? step : 0;
        if (dx == 0 && dy == 0) return;
        SetCropSelection(layout.Adjust(alt ? CropDragMode.BottomRight : CropDragMode.Move, _cropBounds, dx, dy));
        e.Handled = true;
    }

    // -- Pointer input -------------------------------------------------------------------------

    private void CaptureInteraction(Pointer pointer)
    {
        if (OverlayCanvas.CapturePointer(pointer))
        {
            _capturedPointer = pointer;
            _controller.IsCapturingPointer = true;
        }
        else CancelActiveInteraction();
    }

    private bool TryBeginAnnotationEdit(Point p, Point pixel)
    {
        // Outside an applied crop nothing is drawn, so no handle or body there responds.
        var outsideCrop = _controller.ClipsToAppliedCrop && !IsInsideScreenshot(pixel);
        if (!outsideCrop && _controller.SelectedAnnotation is { } selected)
        {
            if (selected.Tool == EditTool.Callout && selected.Points.Count == 1)
            {
                var (scale, offX, offY) = HostLayout();
                var b = selected.Bounds;
                var tip = RotatableAnnotationGeometry.Rotate(new PointD(selected.Points[0].X, selected.Points[0].Y),
                    new RectD(b.X, b.Y, b.Width, b.Height).Center, selected.Rotation);
                var location = ToCanvas(new Point(tip.X, tip.Y), scale, offX, offY);
                if (Math.Abs(p.X - location.X) <= 10 && Math.Abs(p.Y - location.Y) <= 10)
                {
                    _endpointAnnotation = selected;
                    _controller.BeginAnnotationEdit();
                    return true;
                }

            }
            if (IsRotationHandleAt(p, selected))
            {
                _rotatingAnnotation = selected;
                _controller.BeginAnnotationEdit();
                _resizeOriginalBounds = EditorController.InteractionBounds(selected);
                _resizeOriginalPoints = new List<Vector2>(selected.Points);
                return true;
            }
            if (ResizeHandleAt(p, selected) is { } handle)
            {
                _resizingAnnotation = selected;
                _movingAnnotation = selected;
                _resizeHandle = handle;
                _resizeOriginalBounds = EditorController.InteractionBounds(selected);
                _resizeOriginalPoints = new List<Vector2>(selected.Points);
                _resizeOriginalFontSize = selected.FontSize;
                _resizeOriginalSizeScale = selected.SizeScale;
                _resizeOriginalTextBoxStyle = selected.TextBoxStyle;
                _controller.BeginAnnotationEdit();
                return true;
            }
            if (TryBeginEndpointDrag(p, selected, allowBend: true))
            {
                _controller.BeginAnnotationEdit();
                return true;
            }
        }

        var hit = outsideCrop ? null : _controller.HitTest(_controller.Tool, pixel);
        if (hit?.Tool == EditTool.Magnify && !_controller.AllowsCanvasExpansion && !IsInsideScreenshot(pixel)) hit = null;
        if (_controller.Tool is EditTool.Select or EditTool.Image || (_controller.Tool is EditTool.Text or EditTool.Magnify or EditTool.Spotlight && hit is not null))
            _controller.Select(hit);
        if (hit is null) return false;
        if (_controller.Tool == EditTool.Select && TryBeginEndpointDrag(p, hit, allowBend: false))
        {
            _controller.BeginAnnotationEdit();
            return true;
        }

        _movingAnnotation = hit;
        _controller.BeginAnnotationEdit();
        var origin = _controller.PixelToCanvas(new Point(hit.Bounds.X, hit.Bounds.Y), ImageHost.ActualWidth, ImageHost.ActualHeight);
        _moveOffset = new Point(p.X - origin.X, p.Y - origin.Y);
        return true;
    }

    internal void InvokeTextAction()
    {
        if (_controller.SelectedAnnotation is { Tool: EditTool.Text or EditTool.Callout } selected)
        {
            EditTextAnnotation(selected);
            return;
        }
        if (_controller.Bitmap is not { } bitmap) return;
        BeginTextEntry(_controller.PixelToCanvas(new Point(bitmap.PixelWidth / 2.0, bitmap.PixelHeight / 2.0),
            ImageHost.ActualWidth, ImageHost.ActualHeight));
    }

    private bool IsInsideScreenshot(Point point) => _controller.Bitmap is { } bitmap
        && new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight).Contains(point);

    internal bool HandleAnnotationKey(object source, Windows.System.VirtualKey key, bool ctrl, bool shift, bool alt, bool isRepeat)
    {
        if (!ReferenceEquals(source, OverlayCanvas) || _controller.Tool == EditTool.Crop) return false;
        if (key == Windows.System.VirtualKey.Enter && !ctrl && !shift && !alt
            && _controller.Tool == EditTool.Magnify && _controller.Bitmap is { } bitmap)
        {
            if (!isRepeat && _capturedPointer is null)
                _controller.PlaceLens(new Point(bitmap.PixelWidth / 2.0, bitmap.PixelHeight / 2.0));
            return true;
        }
        if (ctrl && key == Windows.System.VirtualKey.Tab)
        {
            var items = _controller.Annotations.Where(a => (_controller.Tool is EditTool.Magnify or EditTool.Image
                ? a.Tool == _controller.Tool : a.Tool is EditTool.Text or EditTool.Callout)
                && _controller.IsAnnotationVisible(a)).ToArray();
            if (items.Length == 0) return false;
            var index = Array.IndexOf(items, _controller.SelectedAnnotation);
            _controller.Select(items[shift ? (Math.Max(0, index) - 1 + items.Length) % items.Length : (index + 1) % items.Length]);
            return true;
        }
        if (_controller.SelectedAnnotation is not { Tool: EditTool.Callout or EditTool.Text or EditTool.Magnify or EditTool.Spotlight or EditTool.Image } ann || ctrl) return false;
        if (key == Windows.System.VirtualKey.Enter && ann.Tool is EditTool.Text or EditTool.Callout)
        {
            EditTextAnnotation(ann);
            return true;
        }
        if (ann.Tool == EditTool.Text) return false;
        var dx = key == Windows.System.VirtualKey.Left ? -1 : key == Windows.System.VirtualKey.Right ? 1 : 0;
        var dy = key == Windows.System.VirtualKey.Up ? -1 : key == Windows.System.VirtualKey.Down ? 1 : 0;
        if (dx == 0 && dy == 0) return false;
        if (ann.Tool == EditTool.Image)
        {
            if (alt)
            {
                var b = EditorController.ToRectD(ann.Bounds);
                var corner = RotatableAnnotationGeometry.Rotate(new(b.Right + dx, b.Bottom + dy), b.Center, ann.Rotation);
                _controller.ResizeAnnotation(ann, ann.Bounds, [], ann.FontSize, ann.SizeScale, ann.TextBoxStyle,
                    AnnotationResizeHandle.BottomRight, new Point(corner.X, corner.Y), shift);
            }
            else _controller.MoveAnnotationBy(ann, shift ? dx * 10 : dx, shift ? dy * 10 : dy);
            return true;
        }
        if (ann.Tool is EditTool.Magnify or EditTool.Spotlight)
        {
            if (alt) return false;
            _controller.MoveAnnotationBy(ann, shift ? dx * 10 : dx, shift ? dy * 10 : dy);
            return true;
        }
        if (alt)
        {
            var b = ann.Bounds;
            var tip = RotatableAnnotationGeometry.Rotate(new PointD(ann.Points[0].X, ann.Points[0].Y),
                new RectD(b.X, b.Y, b.Width, b.Height).Center, ann.Rotation);
            _controller.MoveCalloutTip(ann, new Point(tip.X + dx, tip.Y + dy));
        }
        else if (shift && dx != 0)
        {
            var corner = RotatableAnnotationGeometry.Rotate(new PointD(ann.Bounds.Right + dx, ann.Bounds.Bottom),
                new RectD(ann.Bounds.X, ann.Bounds.Y, ann.Bounds.Width, ann.Bounds.Height).Center, ann.Rotation);
            _controller.ResizeAnnotation(ann, ann.Bounds, ann.Points.ToArray(), ann.FontSize, ann.SizeScale,
                ann.TextBoxStyle, AnnotationResizeHandle.BottomRight, new Point(corner.X, corner.Y));
        }
        else if (!shift)
            _controller.MoveAnnotationBy(ann, dx, dy);
        return true;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_controller.Bitmap is null || _capturedPointer is not null)
        {
            return;
        }

        // Below Fit the zoomed overlay no longer covers the viewport. Only accept bare
        // viewport hits here, never bubbled content or scroll bar presses.
        var isViewportMargin = sender is ScrollView;
        if (sender is ScrollView viewport &&
            (_spacePressed ||
             e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch ||
             !(ReferenceEquals(e.OriginalSource, viewport.ScrollPresenter) || ReferenceEquals(e.OriginalSource, viewport))))
        {
            return;
        }

        var pointerPoint = e.GetCurrentPoint(OverlayCanvas);
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
        {
            if (pointerPoint.Properties.IsRightButtonPressed)
            {
                if (_controller.SelectedAnnotation is not null)
                {
                    _controller.Select(null);
                    e.Handled = true;
                }
                return;
            }
            if (!pointerPoint.Properties.IsLeftButtonPressed) return;
        }

        OverlayCanvas.Focus(FocusState.Pointer);

        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch)
        {
            return;
        }

        if (_spacePressed)
        {
            _panning = true;
            _panStart = e.GetCurrentPoint(ViewportScrollView).Position;
            _panStartHorizontalOffset = ViewportScrollView.HorizontalOffset;
            _panStartVerticalOffset = ViewportScrollView.VerticalOffset;
            CaptureInteraction(e.Pointer);
            e.Handled = true;
            return;
        }

        var p = pointerPoint.Position;
        var tool = _controller.Tool;

        if (isViewportMargin && tool != EditTool.Crop)
        {
            if (_controller.SelectedAnnotation is not null)
            {
                _controller.Select(null);
                e.Handled = true;
            }
            return;
        }

        if (tool == EditTool.Crop)
        {
            if (CropLayout is not { } layout) return;
            _cropDragOriginal = _cropBounds;
            _cropMode = layout.HitTest(new(p.X, p.Y), _cropBounds);
            ProtectedCursor = CropCursor(_cropMode);
            CropSelectionAvailabilityChanged?.Invoke(this, false);
            _dragging = true;
            _dragStart = p;
            CaptureInteraction(e.Pointer);
            e.Handled = true;
            return;
        }

        if (tool == EditTool.Background) return;

        // Decide once, on press. Subsequent moves act only on this captured gesture,
        // even if a drawing stroke later crosses the selected annotation or one of its handles.
        var pixel = _controller.CanvasToPixel(p, ImageHost.ActualWidth, ImageHost.ActualHeight);
        if (TryBeginAnnotationEdit(p, pixel))
        {
            CaptureInteraction(e.Pointer);
            return;
        }
        if (tool is EditTool.Select or EditTool.Image) return;

        if (tool == EditTool.Text)
        {
            BeginTextEntry(p);
            return;
        }

        if (tool == EditTool.Counter)
        {
            _controller.AddCounterAnnotation(pixel);
            return;
        }

        if (tool == EditTool.Emoji)
        {
            _controller.AddEmojiAnnotation(pixel);
            return;
        }

        if (tool == EditTool.Pointer)
        {
            _controller.AddPointerAnnotation(pixel);
            return;
        }

        if (tool == EditTool.Magnify)
        {
            if (IsInsideScreenshot(pixel)) _controller.PlaceLens(pixel);
            else if (_controller.SelectedAnnotation is not null) _controller.Select(null);
            return;
        }

        if (tool == EditTool.Spotlight && _controller.ExistingSpotlight is { } spotlight)
        {
            // One spotlight per screenshot: keep the existing one selected instead of drawing another.
            _controller.Select(spotlight);
            HintText.Text = AppText.Get("EditorSpotlightOnlyOne");
            return;
        }

        // Shape / line / arrow / pen / redact: begin a drag.
        _dragging = true;
        _dragStart = p;
        _controller.BeginAnnotation(tool, pixel);
        CaptureInteraction(e.Pointer);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_capturedPointer is null && !_spacePressed && CropLayout is { } layout)
        {
            var hover = e.GetCurrentPoint(OverlayCanvas).Position;
            ProtectedCursor = CropCursor(layout.HitTest(new(hover.X, hover.Y), _cropBounds));
            return;
        }
        if (_controller.Bitmap is null || _capturedPointer?.PointerId != e.Pointer.PointerId)
        {
            return;
        }

        if (_panning)
        {
            var panningPoint = e.GetCurrentPoint(ViewportScrollView).Position;
            ViewportScrollView.ScrollTo(
                _panStartHorizontalOffset - (panningPoint.X - _panStart.X),
                _panStartVerticalOffset - (panningPoint.Y - _panStart.Y),
                ScrollOptions);
            e.Handled = true;
            return;
        }

        var p = e.GetCurrentPoint(OverlayCanvas).Position;
        if (IsDraggingCrop)
        {
            UpdateCropSelection(p);
            return;
        }

        if (_rotatingAnnotation is not null)
        {
            var pixel = _controller.CanvasToPixel(p, ImageHost.ActualWidth, ImageHost.ActualHeight);
            _controller.RotateAnnotationToward(
                _rotatingAnnotation,
                _resizeOriginalBounds,
                _resizeOriginalPoints,
                pixel,
                EditorController.IsShiftDown());
            return;
        }

        if (_movingAnnotation is not null)
        {
            if (_resizingAnnotation is not null && _resizeHandle is { } handle)
            {
                var pixel = _controller.CanvasToPixel(p, ImageHost.ActualWidth, ImageHost.ActualHeight);
                _controller.ResizeAnnotation(
                    _resizingAnnotation,
                    _resizeOriginalBounds,
                    _resizeOriginalPoints,
                    _resizeOriginalFontSize,
                    _resizeOriginalSizeScale,
                    _resizeOriginalTextBoxStyle,
                    handle,
                    pixel,
                    EditorController.IsShiftDown());
                return;
            }
            var targetCanvas = new Point(p.X - _moveOffset.X, p.Y - _moveOffset.Y);
            var targetPixel = _controller.CanvasToPixel(targetCanvas, ImageHost.ActualWidth, ImageHost.ActualHeight);
            var b = _movingAnnotation.Bounds;
            _controller.MoveAnnotationBy(_movingAnnotation, targetPixel.X - b.X, targetPixel.Y - b.Y);
            return;
        }

        if (_bendAnnotation is not null)
        {
            var pixel = _controller.CanvasToPixel(p, ImageHost.ActualWidth, ImageHost.ActualHeight);
            var (scale, _, _) = HostLayout();
            // Snap straight within a few screen pixels of the chord.
            _controller.MoveArrowBend(_bendAnnotation, pixel, 6 / Math.Max(scale, 0.0001));
            return;
        }

        if (_endpointAnnotation is not null)
        {
            var pixel = _controller.CanvasToPixel(p, ImageHost.ActualWidth, ImageHost.ActualHeight);
            if (_endpointAnnotation.Tool == EditTool.Callout)
                _controller.MoveCalloutTip(_endpointAnnotation, pixel);
            else
                _controller.MoveAnnotationEndpoint(_endpointAnnotation, _movingStartEndpoint, pixel);
            return;
        }

        if (_dragging && _controller.ActiveAnnotation is not null)
        {
            var startPixel = _controller.CanvasToPixel(_dragStart, ImageHost.ActualWidth, ImageHost.ActualHeight);
            var currentPixel = _controller.CanvasToPixel(p, ImageHost.ActualWidth, ImageHost.ActualHeight);
            _controller.UpdateActiveAnnotationDrag(startPixel, currentPixel, EditorController.IsShiftDown());
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_capturedPointer?.PointerId != e.Pointer.PointerId) return;
        var wasDragging = _dragging;
        if (_panning) e.Handled = true;
        if (IsDraggingCrop)
        {
            UpdateCropSelection(e.GetCurrentPoint(OverlayCanvas).Position, isFinal: true);
        }
        FinishPointerInteraction();
        if (wasDragging && _controller.Tool != EditTool.Crop &&
            !_controller.CommitActiveAnnotation() && _controller.SelectedAnnotation is not null)
        {
            _controller.Select(null);
        }
    }

    private static bool Contains(IReadOnlyList<Annotation> list, Annotation ann)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], ann))
            {
                return true;
            }
        }
        return false;
    }

    private void OnOverlayDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_controller.Bitmap is null)
        {
            return;
        }

        var p = e.GetPosition(OverlayCanvas);
        var pixel = _controller.CanvasToPixel(p, ImageHost.ActualWidth, ImageHost.ActualHeight);
        // Crop and Background keep their existing text double-click shortcut. Drawing
        // tools must not open the edit dialog for older text under a placement gesture.
        var tool = _controller.Tool;
        var pickTool = tool is EditTool.Crop or EditTool.Background ? EditTool.Select : tool;
        if (_controller.HitTest(pickTool, pixel) is { Tool: EditTool.Text or EditTool.Callout } textAnn)
        {
            // The second press may still have capture when WinUI recognizes the double tap.
            // Settle that move before the dialog takes focus; keep the text selected.
            if (_movingAnnotation is not null) FinishPointerInteraction();
            if (tool == EditTool.Select) _controller.Select(textAnn);
            EditTextAnnotation(textAnn);
        }
    }

    // -- Text entry ----------------------------------------------------------------------------

    private async Task<ContentDialogResult> ShowTextEntryAsync(TextEntryDialog dialog)
    {
        _controller.IsEnteringText = true;
        try { return await dialog.ShowAsync(); }
        finally { _controller.IsEnteringText = false; }
    }

    private async void BeginTextEntry(Point canvasPoint)
    {
        if (_controller.Bitmap is not { } bitmap) return;
        var dialog = new TextEntryDialog(
            EditorFonts.Choices,
            string.Empty,
            _controller.TextFontFamily,
            _controller.TextFontSize,
            _controller.TextColorDefault,
            _controller.TextBold,
            _controller.TextItalic,
            _controller.TextUnderline,
            _controller.TextStrikethrough,
            _controller.TextBoxStyleDefault,
            isEdit: false, shape: _controller.TextShapeDefault, pointerWidth: _controller.CalloutPointerWidthDefault,
            hasExplicitPointerWidth: _controller.CalloutPointerWidthOverride.HasValue,
            key: _controller.TextDefault.Accent, imageWidth: bitmap.PixelWidth)
        {
            XamlRoot = XamlRoot,
            NewLabels = _controller.Labels,
        };

        while (true)
        {
            var result = await ShowTextEntryAsync(dialog);
            if ((result != ContentDialogResult.Primary && !dialog.IsKeyboardConfirmed) || string.IsNullOrWhiteSpace(dialog.ResultText))
                return;
            var pixel = _controller.CanvasToPixel(canvasPoint, ImageHost.ActualWidth, ImageHost.ActualHeight);
            if (_controller.TryAddTextAnnotation(pixel, dialog.Result, out var error)) return;
            await ShowCalloutErrorAsync(error);
        }
    }

    private async void EditTextAnnotation(Annotation ann)
    {
        if (_controller.Bitmap is not { } bitmap) return;
        var dialog = new TextEntryDialog(
            EditorFonts.Choices, ann.Text, ann.FontFamily, ann.FontSize, ann.Color,
            ann.Bold, ann.Italic, ann.Underline, ann.Strikethrough, ann.TextBoxStyle,
            isEdit: true, shape: ann.TextShape, pointerWidth: ann.PointerWidth,
            hasExplicitPointerWidth: ann.HasExplicitCalloutPointerWidth, key: _controller.Labels.For(ann.TextShape).Accent, imageWidth: bitmap.PixelWidth,
            fixedWidth: ann.TextShape.HasValue && !ann.IsCalloutAutoWidth ? ann.Bounds.Width : null,
            minimumHeight: ann.CalloutMinimumHeight)
        {
            XamlRoot = XamlRoot,
        };

        while (true)
        {
            var result = await ShowTextEntryAsync(dialog);
            if (result != ContentDialogResult.Primary && !dialog.IsKeyboardConfirmed) return;
            if (_controller.TryUpdateTextAnnotation(ann, dialog.Result, out var error)) return;
            await ShowCalloutErrorAsync(error);
        }
    }

    private async Task ShowCalloutErrorAsync(string message)
    {
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = AppText.Get("ShotToolsCalloutDoesNotFit"),
            Content = message, CloseButtonText = AppText.Get("ShotToolsBackToCallout") };
        await dialog.ShowAsync();
    }
}
