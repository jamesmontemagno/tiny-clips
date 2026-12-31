using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI;
using TinyClips.Core.Editing;
using TinyClips.Core.Capture;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>
/// Owns all screenshot-editor domain state: the loaded bitmap, annotations, per-tool style
/// defaults, export/background settings, coordinate math, and Win2D baking/redaction. This is the
/// "shared editor state/controller" the toolbar, inspector, and canvas each hold a reference to
/// instead of reaching into each other or into the window. It has no dependency on any XAML
/// element — <see cref="EditorCanvas"/> owns pointer input and visuals, <see cref="EditorToolbar"/>
/// and <see cref="EditorInspector"/> own their own controls, and all three react to this
/// controller's narrow events.
/// </summary>
internal sealed partial class EditorController : IDisposable
{
    private readonly DispatcherQueue _dispatcherQueue;

    // The original pixels stay in memory for the whole session; a crop is only a rectangle.
    // _bitmap/_imageOwner are the displayed region (_view) of _source: the applied crop, or the
    // whole source while Crop is reframing. Live annotation coordinates are relative to _view.
    private SoftwareBitmap? _source;
    private SharedResource<EditorImage>? _sourceOwner;
    private PixelRect? _appliedCrop;
    private PixelRect _view;
    private int _viewRequest;
    private int _viewFailures;
    private CancellationTokenSource _viewCancellation = new();
    private SoftwareBitmap? _bitmap;
    private SharedResource<EditorImage>? _imageOwner;
    private SharedResource<EditorImage>? _backgroundOwner;
    private CancellationTokenSource? _backgroundCancellation;
    private readonly ScreenshotDocumentRevision _revision = new();
    private CancellationTokenSource _documentCancellation = new();
    private readonly SemaphoreSlim _renderGate = new(1, 1);
    private readonly Dictionary<Annotation, RedactPreviewRequest> _previewRequests = new();
    private bool _isReplacingImage;
    private bool _isDisposed;

    private readonly List<Annotation> _annotations = new();
    private AnnotationEditHistory<EditorHistoryState> _history = NewHistory();
    private int _counterValue = 1;
    private bool _isUndoing;
    private bool _hasResettableExportEdits;

    private sealed record AnnotationState(Annotation Annotation, AnnotationSnapshot Snapshot);

    /// <summary>
    /// One undo step: the ordered annotations, in coordinates relative to the applied crop, and
    /// that crop in source pixels. Consecutive states share the same Look marker until a
    /// canvas-changing switch. Only crossing that boundary restores defaults. Pixel owners are shared.
    /// </summary>
    private sealed record EditorHistoryState(AnnotationState[] Annotations, PixelRect? Crop,
        int NextNumber, LookSwitch? LastSwitch, SharedResource<EditorImage>? Source);

    private sealed class HistoryStateComparer : IEqualityComparer<EditorHistoryState>
    {
        public static readonly HistoryStateComparer Instance = new();

        public bool Equals(EditorHistoryState? left, EditorHistoryState? right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left is null || right is null || left.Crop != right.Crop || left.NextNumber != right.NextNumber
                || !ReferenceEquals(left.Source, right.Source) || !ReferenceEquals(left.LastSwitch, right.LastSwitch)
                || left.Annotations.Length != right.Annotations.Length) return false;
            for (var i = 0; i < left.Annotations.Length; i++)
            {
                var a = left.Annotations[i];
                var b = right.Annotations[i];
                if (!ReferenceEquals(a.Annotation, b.Annotation)
                    || a.Snapshot with { Points = ImmutableArray<Vector2>.Empty }
                        != b.Snapshot with { Points = ImmutableArray<Vector2>.Empty }
                    || !a.Snapshot.Points.SequenceEqual(b.Snapshot.Points))
                    return false;
            }
            return true;
        }

        public int GetHashCode(EditorHistoryState value) => value.Annotations.Length;
    }

    private static AnnotationEditHistory<EditorHistoryState> NewHistory(SharedResource<EditorImage>? source = null) =>
        new(new EditorHistoryState([], null, 1, null, source), HistoryStateComparer.Instance);

    private PixelRect SourceRect => _source is { } source
        ? new PixelRect(0, 0, source.PixelWidth, source.PixelHeight)
        : default;

    /// <summary>The source region Copy and Save render: the applied crop or the full image.</summary>
    private PixelRect OutputRect => _appliedCrop ?? SourceRect;

    /// <summary>Live (view-relative) coordinates to applied-frame coordinates.</summary>
    private (int Dx, int Dy) ViewToFrame => ScreenshotCropFrame.Offset(_view, OutputRect);

    private EditorHistoryState CaptureHistoryState()
    {
        var (dx, dy) = ViewToFrame;
        return new EditorHistoryState(
            _annotations.Select(a => new AnnotationState(a, ScreenshotCropFrame.Translate(a.CaptureSnapshot(), dx, dy))).ToArray(),
            _appliedCrop, _counterValue, _history.Current.LastSwitch, _sourceOwner);
    }

    public static readonly BackgroundPreset[] SolidPresets =
    {
        new("white", "White", ExportBackgroundStyle.Solid, Color.FromArgb(255, 255, 255, 255), null),
        new("ink", "Ink", ExportBackgroundStyle.Solid, Color.FromArgb(255, 20, 23, 26), null),
        new("coral", "Coral", ExportBackgroundStyle.Solid, Color.FromArgb(255, 255, 122, 107), null),
        new("lemon", "Lemon", ExportBackgroundStyle.Solid, Color.FromArgb(255, 255, 224, 64), null),
        new("mint", "Mint", ExportBackgroundStyle.Solid, Color.FromArgb(255, 105, 219, 158), null),
        new("sky", "Sky", ExportBackgroundStyle.Solid, Color.FromArgb(255, 87, 171, 245), null),
        new("lilac", "Lilac", ExportBackgroundStyle.Solid, Color.FromArgb(255, 179, 148, 240), null),
        new("bubblegum", "Bubblegum", ExportBackgroundStyle.Solid, Color.FromArgb(255, 255, 107, 194), null),
        new("tangerine", "Tangerine", ExportBackgroundStyle.Solid, Color.FromArgb(255, 255, 143, 41), null),
        new("lagoon", "Lagoon", ExportBackgroundStyle.Solid, Color.FromArgb(255, 0, 184, 199), null),
        new("plum", "Plum", ExportBackgroundStyle.Solid, Color.FromArgb(255, 99, 46, 148), null),
        new("slate", "Slate", ExportBackgroundStyle.Solid, Color.FromArgb(255, 86, 101, 115), null),
    };

    public static readonly BackgroundPreset[] GradientPresets =
    {
        new("sunset", "Sunset", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 255, 122, 94), Color.FromArgb(255, 255, 219, 79)),
        new("ocean", "Ocean", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 38, 135, 232), Color.FromArgb(255, 46, 224, 191)),
        new("candy", "Candy", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 255, 107, 173), Color.FromArgb(255, 140, 199, 255)),
        new("forest", "Forest", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 41, 143, 89), Color.FromArgb(255, 184, 224, 107)),
        new("ember", "Ember", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 56, 20, 13), Color.FromArgb(255, 255, 115, 41)),
        new("aurora", "Aurora", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 71, 240, 184), Color.FromArgb(255, 133, 107, 255)),
        new("peach", "Peach", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 255, 184, 133), Color.FromArgb(255, 250, 107, 138)),
        new("glacier", "Glacier", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 186, 240, 255), Color.FromArgb(255, 107, 148, 245)),
        new("neon", "Neon", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 13, 255, 138), Color.FromArgb(255, 255, 20, 179)),
        new("mango", "Mango", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 255, 199, 51), Color.FromArgb(255, 255, 66, 46)),
        new("midnight", "Midnight", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 13, 18, 46), Color.FromArgb(255, 0, 148, 209)),
        new("prism", "Prism", ExportBackgroundStyle.Gradient, Color.FromArgb(255, 250, 41, 97), Color.FromArgb(255, 46, 219, 237)),
    };

    public EditorController(DispatcherQueue dispatcherQueue, EditTool initialTool = EditTool.Background,
        ScreenshotShapeDefaults? shapeDefaults = null, ScreenshotLookTools? toolDefaults = null)
    {
        _dispatcherQueue = dispatcherQueue;
        if (shapeDefaults is { } shapes)
        {
            LastShapeKind = shapes.Kind;
            if (shapes.Kind is not (ShapeKind.Rectangle or ShapeKind.Ellipse)) ShapeToolKind = shapes.Kind;
            _tools = _tools with { Shapes = shapes.Options, Radius = Math.Clamp(shapes.CornerRadius, 0, ShapeGeometry.MaximumCornerRadius) };
        }
        if (toolDefaults is not null) _tools = toolDefaults;
        if (initialTool == EditTool.Shape) initialTool = ToolForShape(LastShapeKind);
        Tool = Enum.IsDefined(initialTool) ? initialTool.ToolbarTool() : EditTool.Background;
        if (initialTool == EditTool.Callout) TextShapeDefault = CalloutShape.Rectangle;
    }

    // -- State ------------------------------------------------------------------------------

    public SoftwareBitmap? Bitmap => _bitmap;

    public IReadOnlyList<Annotation> Annotations => _annotations;

    /// <summary>True when there is at least one annotation on the canvas.</summary>
    public bool HasAnnotations => _annotations.Count > 0;

    /// <summary>
    /// True when the document has genuine committed edits (annotation added/removed/undone,
    /// crop applied, an existing annotation moved/resized/restyled, or export styling changed) since the last
    /// <see cref="MarkSaved"/> call. Deliberately not derived from <see cref="AnnotationVisualInvalidated"/>
    /// or <see cref="AnnotationsStructureChanged"/> subscriptions — those also fire for
    /// non-edits (in-progress drag previews, async redaction-preview refreshes) and for
    /// self-cancelling sequences (add then undo), so callers would either miss real edits or
    /// see false positives. <see cref="MarkDirty"/> is called only at the specific mutation
    /// sites that represent a real, persistable change to the document.
    /// </summary>
    public bool IsDirty => _revision.IsDirty;

    public bool CanUndo => !_isUndoing && !IsSwitchingSource && CanExport && _history.CanUndo;

    public bool CanRedo => !_isUndoing && !IsSwitchingSource && CanExport && _history.CanRedo;

    public bool CanReset => CanExport
        && IsDirty
        && (_annotations.Count > 0 || _history.CanUndo || _hasResettableExportEdits);

    public bool CanDeleteSelected => CanExport && SelectedAnnotation is not null;

    public bool CanDuplicateSelected => CanExport && Tool is not (EditTool.Crop or EditTool.Background)
        && SelectedAnnotation is { Tool: not EditTool.Spotlight } selected && IsAnnotationVisible(selected);

    public event EventHandler? DocumentChanged;

    private void MarkDirty(bool resettableExportEdit = false)
    {
        if (IsStyleDraft) return;
        if (resettableExportEdit)
        {
            _hasResettableExportEdits = true;
        }
        if (!_isUndoing)
        {
            var state = CaptureHistoryState();
            if (HistoryStateComparer.Instance.Equals(_history.Current, state))
            {
                if (!_history.IsGrouping) _history.DiscardRedo();
            }
            else
            {
                _history.Record(state);
            }
        }
        NotifyEdit();
    }

    private void NotifyEdit()
    {
        PruneHistorySources();
        _review.Observe(_appliedCrop, _history.Current.Annotations.Select(entry => entry.Snapshot));
        _revision.MarkEdited();
        DocumentChanged?.Invoke(this, EventArgs.Empty);
        if (!_isLayoutFrozen)
        {
            RefreshAnnotationOverflow();
        }
    }

    private AnnotationOverflow _annotationOverflow;
    private bool _isLayoutFrozen;

    /// <summary>
    /// The saved preference: grow the exported canvas on the sides vector annotations reach past
    /// the screenshot. When off, annotations are clipped to the image card like before. An
    /// applied crop suspends it without changing it; see <see cref="AllowsCanvasExpansion"/>.
    /// </summary>
    public bool ExpandCanvasForAnnotations { get; private set; } = true;

    /// <summary>Whether annotations may currently grow the canvas: the preference, unless a crop is applied.</summary>
    public bool AllowsCanvasExpansion => ExpandCanvasForAnnotations && _appliedCrop is null;

    /// <summary>Per-side canvas growth for committed annotations, frozen while a drag is in progress.</summary>
    public AnnotationOverflow AnnotationOverflow => AllowsCanvasExpansion ? _annotationOverflow : AnnotationOverflow.Zero;

    public event EventHandler<bool>? ExpansionPreferenceChanged;

    public void SetExpandCanvasForAnnotations(bool expand)
    {
        if (ExpandCanvasForAnnotations == expand) return;
        ExpandCanvasForAnnotations = expand;
        if (CanRememberPreferences) ExpansionPreferenceChanged?.Invoke(this, expand);
        var hadOverflow = !_annotationOverflow.IsZero;
        RefreshAnnotationOverflow(raiseChanged: false);
        if (_bitmap is not null && (hadOverflow || !_annotationOverflow.IsZero))
        {
            // The exported frame and clipping change, so a saved file no longer matches.
            _revision.MarkEdited();
            DocumentChanged?.Invoke(this, EventArgs.Empty);
        }
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Pixel-space limit for drawing and moving an annotation of <paramref name="tool"/>: the image
    /// itself for image-only tools or when expansion is off, otherwise one image size past each edge.
    /// </summary>
    public Rect AnnotationPixelLimits(EditTool tool)
    {
        var width = _bitmap?.PixelWidth ?? 0;
        var height = _bitmap?.PixelHeight ?? 0;
        return AllowsCanvasExpansion && tool.CanOverflowImage()
            ? new Rect(-width, -height, width * 3.0, height * 3.0)
            : new Rect(0, 0, width, height);
    }

    /// <summary>
    /// Keeps a drawing point within the area the canvas can grow into. Leaves points untouched
    /// when expansion is off or the tool is image-only, matching the editor's earlier behavior.
    /// </summary>
    private Point ClampToOverflowLimits(EditTool tool, Point point)
    {
        if (tool == EditTool.Spotlight && _bitmap is not null)
        {
            // A spotlight's opening always stays on the image and never grows the canvas.
            return new Point(Math.Clamp(point.X, 0, _bitmap.PixelWidth), Math.Clamp(point.Y, 0, _bitmap.PixelHeight));
        }
        if (!AllowsCanvasExpansion || !tool.CanOverflowImage() || _bitmap is null) return point;
        var limits = AnnotationPixelLimits(tool);
        return new Point(Math.Clamp(point.X, limits.Left, limits.Right), Math.Clamp(point.Y, limits.Top, limits.Bottom));
    }

    private void RefreshAnnotationOverflow(bool raiseChanged = true)
    {
        var next = AllowsCanvasExpansion && _bitmap is not null
            ? AnnotationOverflowMath.Compute(
                _annotations.Select(a => a.CaptureSnapshot()), _bitmap.PixelWidth, _bitmap.PixelHeight)
            : AnnotationOverflow.Zero;
        if (next == _annotationOverflow) return;
        _annotationOverflow = next;
        if (raiseChanged)
        {
            BackgroundChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool CanExport => !_isDisposed && !_isReplacingImage && _bitmap is not null;

    public bool IsCurrent(DocumentRevision revision, CancellationToken cancellationToken = default) =>
        _revision.IsCurrent(revision, cancellationToken);

    public bool IsSameDocument(DocumentRevision revision) => _revision.IsSameDocument(revision);

    /// <summary>A save may clear dirty state only for the exact revision it encoded.</summary>
    public bool MarkSaved(DocumentRevision revision) => _revision.MarkSaved(revision);

    public void NotifyExportSettingsEdited()
    {
        VerifyAccess();
        if (!_isDisposed && _bitmap is not null) MarkDirty();
    }

    public Annotation? SelectedAnnotation { get; private set; }

    public Annotation? ActiveAnnotation { get; private set; }

    public EditTool Tool { get; private set; }

    private LookStroke Stroke => _tools.Strokes.For(Tool, CurrentShapeKind);
    public LookText TextDefault => _tools.Labels.For(TextShapeDefault);
    public Color StrokeColor => Tool switch
    {
        EditTool.Counter => _tools.Counter.Ink,
        EditTool.Text => TextDefault.Accent,
        _ => Stroke.Ink,
    };
    public double StrokeThickness => Stroke.Width;
    public bool FillEnabled => Stroke.HasFill;
    public Color FillColor => Stroke.Fill ?? ScreenshotLookTools.Default.Strokes.Rectangle.Fill!.Value;

    /// <summary>The shape the toolbar's Shape button shows and re-selects, including rectangle and ellipse.</summary>
    public ShapeKind LastShapeKind { get; private set; } = ShapeKind.Rectangle;

    /// <summary>The outline new <see cref="EditTool.Shape"/> annotations draw; never rectangle or ellipse.</summary>
    public ShapeKind ShapeToolKind { get; private set; } = ShapeKind.Star;

    public ShapeOptions ShapeOptionsDefault => _tools.Shapes;

    /// <summary>Corner radius for new rectangles, in source-image pixels.</summary>
    public double CornerRadiusDefault => _tools.Radius;

    public ScreenshotShapeDefaults ShapeDefaults => new(LastShapeKind, ShapeOptionsDefault, CornerRadiusDefault);

    /// <summary>The shape kind of the active tool, or the last shape used when another tool is active.</summary>
    public ShapeKind CurrentShapeKind => Tool switch
    {
        EditTool.Rectangle => ShapeKind.Rectangle,
        EditTool.Ellipse => ShapeKind.Ellipse,
        EditTool.Shape => ShapeToolKind,
        _ => LastShapeKind,
    };

    public double NumberScale => _tools.Counter.Scale;
    public Color NumberTextColor => _tools.Counter.Numeral;
    public double TextFontSize => TextDefault.Size;
    public string TextFontFamily => TextDefault.Font;
    public bool TextBold => TextDefault.Bold;
    public bool TextItalic => TextDefault.Italic;
    public bool TextUnderline => TextDefault.Underline;
    public bool TextStrikethrough => TextDefault.Strikethrough;
    public TextBoxStyle TextBoxStyleDefault => TextDefault.Box;
    public CalloutShape? TextShapeDefault { get; private set; }
    public double? CalloutPointerWidthOverride => TextDefault.PointerWidth;
    public double CalloutPointerWidthDefault => CalloutPointerWidthOverride ?? CalloutAppearance.InitialPointerWidth(TextFontSize);
    public Color TextColorDefault => TextDefault.Color;
    public RedactionLevel RedactionLevelDefault => _tools.Strength;
    public RedactionStyle RedactionStyleDefault => _tools.Redaction;
    public ArrowShapeOptions ArrowDefault => _tools.Arrow;
    public StrokeCap StartCapDefault => Stroke.Start;
    public StrokeCap EndCapDefault => Stroke.End;
    public StrokeJoin LineJoinDefault => Stroke.Join;
    public StrokeAlignment StrokeAlignmentDefault => Stroke.Position;
    public Color OutlineColorDefault => Stroke.Outline;
    public double OutlineWidthDefault => Stroke.OutlineWidth;
    public string EmojiDefault => _tools.Emoji;
    public PointerAppearance PointerDefault => _tools.Pointer;

    // Shared across editor windows for the lifetime of the process so the "Recent" row survives
    // closing and reopening the editor.
    private static List<string> s_recentEmoji = new();

    public IReadOnlyList<string> RecentEmoji => IsStyleDraft ? [] : s_recentEmoji;

    public ExportBackgroundStyle BgStyle { get; private set; } = ExportBackgroundStyle.Transparent;

    public SoftwareBitmapSource? BackgroundPreviewSource { get; private set; }
    public string? BackgroundFileName { get; private set; }
    public Size BackgroundImageSize { get; private set; }
    public bool HasBackgroundImage => _backgroundOwner is not null;
    public BackgroundImagePlacement ImagePlacement { get; private set; } = BackgroundImagePlacement.Fill;

    public Color BgColor { get; private set; } = Color.FromArgb(255, 245, 245, 250);

    public Color BgColor2 { get; private set; } = Color.FromArgb(255, 214, 230, 252);

    public double GradientDirectionDegrees { get; private set; } = 45;

    public double CanvasPadding { get; private set; }

    public double CanvasCornerRadius { get; private set; }

    public double CanvasShadow { get; private set; }

    public ExportFramePreset FramePreset { get; private set; } = ExportFramePreset.Original;

    public ExportHorizontalAlignment HorizontalExportAlignment { get; private set; } = ExportHorizontalAlignment.Center;

    public ExportVerticalAlignment VerticalExportAlignment { get; private set; } = ExportVerticalAlignment.Center;

    // -- Events -------------------------------------------------------------------------------

    /// <summary>The loaded bitmap changed (initial load, crop, or reset). Full relayout/redraw.</summary>
    public event EventHandler? ImageChanged;

    /// <summary>Annotations were added/removed (create, undo, delete, crop, reset). Full redraw.</summary>
    public event EventHandler? AnnotationsStructureChanged;

    /// <summary>
    /// One annotation's geometry/style changed in place (drag, move, inspector edit, redact
    /// preview ready). Consumers should update only this annotation's retained visual.
    /// </summary>
    public event EventHandler<Annotation>? AnnotationVisualInvalidated;

    public event EventHandler<EditTool>? ToolChanged;

    public event EventHandler<Annotation?>? SelectionChanged;

    public event EventHandler? TextDefaultsChanged;

    /// <summary>The remembered shape kind, star/polygon options or rectangle corner radius changed.</summary>
    public event EventHandler? ShapeDefaultsChanged;
    public event EventHandler<ShapeKind>? ShapeKindPreferenceChanged;

    /// <summary>The default emoji (or the selected sticker's emoji) changed via <see cref="SetEmoji"/>.</summary>
    public event EventHandler<string>? EmojiChanged;

    /// <summary>Raised when the pointer appearance shown in the inspector changes.</summary>
    public event EventHandler<PointerAppearance>? PointerAppearanceChanged;

    /// <summary>
    /// Raised when an in-progress (not yet committed) annotation is discarded without being
    /// added to <see cref="Annotations"/> or the undo history — e.g. the user switches tools
    /// with a keyboard shortcut while a drag is still in flight. Consumers must drop any
    /// retained preview visual for this annotation; it will never appear in
    /// <see cref="AnnotationsStructureChanged"/>.
    /// </summary>
    public event EventHandler<Annotation>? ActiveAnnotationDiscarded;

    /// <summary>Export background/padding/corner/shadow changed — affects canvas layout.</summary>
    public event EventHandler? BackgroundChanged;

    /// <summary>The applied crop changed (apply, undo, redo or load). Crop drafts restart from it.</summary>
    public event EventHandler? CropChanged;

    /// <summary>Raised with a user-facing message when the editor could not switch to the requested view.</summary>
    public event EventHandler<string>? ViewSwitchFailed;

    // -- Applied crop -------------------------------------------------------------------------

    /// <summary>The crop Copy and Save use, in source pixels; <c>null</c> for the full image.</summary>
    public PixelRect? AppliedCrop => _appliedCrop;

    public bool HasAppliedCrop => _appliedCrop is not null;

    public int SourcePixelWidth => _source?.PixelWidth ?? 0;

    public int SourcePixelHeight => _source?.PixelHeight ?? 0;

    /// <summary>
    /// True while Crop shows the whole original and the displayed bitmap matches it, so crop
    /// drafts in <see cref="Bitmap"/> pixels are source pixels.
    /// </summary>
    public bool IsCropViewReady => Tool == EditTool.Crop && _source is not null && _view == SourceRect;

    /// <summary>
    /// True while the display is not the applied output: Crop showing the whole original, or the
    /// moment between applying a crop and installing its view. Lenses must not sample then.
    /// </summary>
    public bool IsReframing => _source is not null && _view != OutputRect;

    /// <summary>True when the display is the applied crop, so markup outside it is hidden.</summary>
    public bool ClipsToAppliedCrop => _appliedCrop is not null && _view == _appliedCrop.Value;

    /// <summary>Maps an applied-frame rectangle (Copy/Save and OCR pixels) to live canvas pixels.</summary>
    public Rect FrameToView(Rect frame)
    {
        var (dx, dy) = ViewToFrame;
        return ScreenshotCropFrame.Translate(frame, -dx, -dy);
    }

    /// <summary>Whether any part of an annotation is drawn in the displayed region.</summary>
    public bool IsAnnotationVisible(Annotation annotation) =>
        _bitmap is null || !ClipsToAppliedCrop
        || ScreenshotCropFrame.IsVisible(annotation.CaptureSnapshot(), _bitmap.PixelWidth, _bitmap.PixelHeight);

    // -- Image lifecycle ---------------------------------------------------------------------

    public async Task LoadAsync(string filePath)
    {
        if (_isDisposed) return;
        var revision = BeginImageReplacement();
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(filePath);
            if (!IsSameDocument(revision)) return;
            using var stream = await file.OpenAsync(FileAccessMode.Read);
            if (!IsSameDocument(revision)) return;
            var decoder = await BitmapDecoder.CreateAsync(stream);
            if (!IsSameDocument(revision)) return;
            var bitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            await SetBitmapAsync(bitmap, revision, resetAnnotations: true);
        }
        finally
        {
            if (IsSameDocument(revision))
            {
                _isReplacingImage = false;
                DocumentChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>
    /// Loads captured pixels as the document. Invalidation starts before the worker copy so a
    /// second Reset or closure cannot allow an older result to replace the new document.
    /// </summary>
    public async Task LoadCapturedFrameAsync(CapturedFrame frame)
    {
        if (_isDisposed) return;
        var revision = BeginImageReplacement();
        try
        {
            var bitmap = await Task.Run(() => SoftwareBitmap.CreateCopyFromBuffer(
                frame.BgraPixels.AsBuffer(), BitmapPixelFormat.Bgra8,
                frame.Width, frame.Height, BitmapAlphaMode.Premultiplied));
            await SetBitmapAsync(bitmap, revision, resetAnnotations: true);
        }
        finally
        {
            if (IsSameDocument(revision))
            {
                _isReplacingImage = false;
                DocumentChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private DocumentRevision BeginImageReplacement()
    {
        VerifyAccess();
        CancelDocumentWork();
        _revision.ReplaceDocument();
        _hasResettableExportEdits = false;
        _isReplacingImage = true;
        DocumentChanged?.Invoke(this, EventArgs.Empty);
        return _revision.Current;
    }

    private void CancelDocumentWork()
    {
        CancelBackgroundSelection();
        _documentCancellation.Cancel();
        _documentCancellation.Dispose();
        _documentCancellation = new CancellationTokenSource();
        ResetViewCancellation();
        CancelRedactPreviews();
    }

    /// <summary>Lens previews and redaction previews are sampled from the displayed region.</summary>
    private void ResetViewCancellation()
    {
        _viewCancellation.Cancel();
        _viewCancellation.Dispose();
        _viewCancellation = CancellationTokenSource.CreateLinkedTokenSource(_documentCancellation.Token);
    }

    private void CancelRedactPreviews()
    {
        foreach (var request in _previewRequests.Values) request.Cancellation.Cancel();
        _previewRequests.Clear();
    }

    private static async Task SetPreviewBitmapAsync(SoftwareBitmapSource preview, SoftwareBitmap bitmap)
    {
        // Closing a XAML preview may close the supplied bitmap. Keep the original and
        // outstanding export leases alive across crop view changes without copying pixels.
        using var view = bitmap.GetReadOnlyView();
        await preview.SetBitmapAsync(view);
    }

    private async Task<bool> SetBitmapAsync(
        SoftwareBitmap bitmap,
        DocumentRevision revision,
        bool resetAnnotations,
        CancellationToken cancellationToken = default)
    {
        var ownsBitmap = true;
        SoftwareBitmapSource? source = null;
        try
        {
            bool CanInstall() => !cancellationToken.IsCancellationRequested
                && (resetAnnotations ? IsSameDocument(revision) : IsCurrent(revision, cancellationToken));
            if (!CanInstall()) return false;
            source = new SoftwareBitmapSource();
            await SetPreviewBitmapAsync(source, bitmap);
            if (!CanInstall()) return false;

            CancelActiveAnnotation();
            CancelDocumentWork();
            if (!resetAnnotations) _revision.ReplaceDocument();
            ReleaseImages();
            _source = bitmap;
            _sourceOwner = new SharedResource<EditorImage>(new EditorImage(bitmap));
            _bitmap = bitmap;
            _imageOwner = _sourceOwner;
            _appliedCrop = null;
            _view = SourceRect;
            _viewRequest++;
            ownsBitmap = false;
            PreviewSource?.Dispose();
            PreviewSource = source;
            source = null;
            _annotations.Clear();
            _annotationOverflow = AnnotationOverflow.Zero;
            _isLayoutFrozen = false;
            _historySources.Add(_sourceOwner);
            _history = NewHistory(_sourceOwner);
            if (HasReplacement) RestartReplacementOutput();
            _activeLook = null;
            _counterValue = 1;
            SelectedAnnotation = null;
            if (resetAnnotations)
            {
                ReleaseBackgroundImage();
                BgStyle = ExportBackgroundStyle.Transparent;
                ImagePlacement = BackgroundImagePlacement.Fill;
                _revision.MarkSaved(_revision.Current);
            }
            else MarkDirty();
            ImageChanged?.Invoke(this, EventArgs.Empty);
            CropChanged?.Invoke(this, EventArgs.Empty);
            if (resetAnnotations) BackgroundChanged?.Invoke(this, EventArgs.Empty);
            AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        finally
        {
            source?.Dispose();
            if (ownsBitmap) bitmap.Dispose();
        }
    }

    /// <summary>Releases the controller's references; running workers keep their own leases.</summary>
    private void ReleaseImages()
    {
        if (_imageOwner is not null && !ReferenceEquals(_imageOwner, _sourceOwner)) _imageOwner.Dispose();
        foreach (var source in _historySources) source.Dispose();
        _historySources.Clear();
        _history = NewHistory();
        _imageOwner = null;
        _sourceOwner = null;
        _bitmap = null;
        _source = null;
    }

    /// <summary>Bindable image source for the preview <c>Image</c> element.</summary>
    public SoftwareBitmapSource? PreviewSource { get; private set; }

    // -- Tool / selection ----------------------------------------------------------------------

    public void SetTool(EditTool tool, bool rememberShape = true)
    {
        // A tool hotkey (or toolbar click) can land mid-drag — e.g. the user starts drawing a
        // rectangle, then presses "A" for Arrow before releasing the mouse. Discard any
        // in-progress annotation up front so it never gets committed just because the tool
        // changed, and so it can never outlive the drag as an orphaned retained visual.
        CancelActiveAnnotation();

        Tool = tool.ToolbarTool();
        SelectedAnnotation = tool == EditTool.Spotlight ? ExistingSpotlight : null;
        if (tool == EditTool.Callout) TextShapeDefault = CalloutShape.Rectangle;
        if (rememberShape) RememberShapeKind(CurrentShapeKind);
        else LastShapeKind = CurrentShapeKind; // Keyboard switches update only this window.
        ToolChanged?.Invoke(this, Tool);
        SelectionChanged?.Invoke(this, SelectedAnnotation);
        if (!IsStyleDraft) _ = EnsureViewAsync();
    }

    private static EditTool ToolForShape(ShapeKind kind) => kind switch
    {
        ShapeKind.Rectangle => EditTool.Rectangle,
        ShapeKind.Ellipse => EditTool.Ellipse,
        _ => EditTool.Shape,
    };

    private void RememberShapeKind(ShapeKind kind)
    {
        if (LastShapeKind == kind) return;
        LastShapeKind = kind;
        if (CanRememberPreferences && SelectedAnnotation is null)
            ShapeKindPreferenceChanged?.Invoke(this, kind);
        ShapeDefaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Activates the drawing tool for <paramref name="kind"/>: rectangles and ellipses keep their own tools.</summary>
    public void SelectShapeTool(ShapeKind kind)
    {
        if (ToolForShape(kind) == EditTool.Shape) ShapeToolKind = kind;
        SetTool(ToolForShape(kind));
    }

    /// <summary>Changes the selected shape's outline, or picks the tool's shape when nothing is selected.</summary>
    public void SetShapeKind(ShapeKind kind)
    {
        if (SelectedAnnotation is not { ShapeOutlineKind: { } current } ann)
        {
            if (CurrentShapeKind != kind) SelectShapeTool(kind);
            return;
        }
        if (current == kind) return;
        // Open shapes never draw their fill, so it stays for turning the shape back into a closed one.
        ann.Tool = ToolForShape(kind);
        if (ann.Tool == EditTool.Shape)
        {
            ann.Shape = kind;
            ShapeToolKind = kind;
        }
        ann.Rotation = ann.Tool.StoresRotation() ? ann.Rotation : 0;
        RememberShapeKind(kind);
        MarkDirty();
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
        Select(ann);
    }

    public void SetRectangleCornerRadius(double radius)
    {
        radius = Math.Clamp(radius, 0, ShapeGeometry.MaximumCornerRadius);
        if (SelectedAnnotation is { Tool: EditTool.Rectangle } ann)
        {
            if (ann.CornerRadius == radius) return;
            ann.CornerRadius = radius;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            return;
        }
        if (CornerRadiusDefault == radius) return;
        SetTools(_tools with { Radius = radius });
        ShapeDefaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetShapeOptions(ShapeOptions options)
    {
        options = new ShapeOptions(options.StarPoints, options.StarInnerRatio, options.PolygonSides);
        if (SelectedAnnotation is { Tool: EditTool.Shape } ann)
        {
            if (ann.ShapeOptions == options) return;
            ann.ShapeOptions = options;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            return;
        }
        if (ShapeOptionsDefault == options) return;
        SetTools(_tools with { Shapes = options });
        ShapeDefaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Select(Annotation? annotation)
    {
        SelectedAnnotation = annotation;
        SelectionChanged?.Invoke(this, annotation);
    }

    public Annotation? HitTest(EditTool tool, Point pixelPoint)
    {
        if (!ClipsToAppliedCrop || _bitmap is null)
            return ScreenshotAnnotationHitTest.FindBody(tool, _annotations, SelectedAnnotation, pixelPoint);
        // Markup is clipped to the crop: only its visible part responds, and hidden marks never do.
        if (!new Rect(0, 0, _bitmap.PixelWidth, _bitmap.PixelHeight).Contains(pixelPoint)) return null;
        var visible = _annotations.Where(IsAnnotationVisible).ToArray();
        var selected = SelectedAnnotation is { } current && IsAnnotationVisible(current) ? current : null;
        return ScreenshotAnnotationHitTest.FindBody(tool, visible, selected, pixelPoint);
    }

    internal static RectD ToRectD(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    // -- Style defaults / selected-annotation edits --------------------------------------------
    // Each setter mirrors the original inline handlers: if an applicable annotation is selected,
    // the change applies to it (and only its retained visual is invalidated); otherwise it becomes
    // the default used for the next annotation created with that tool.

    public StrokeGradient? CurrentGradient => SelectedAnnotation is { } selected ? selected.Gradient : Stroke.Gradient;

    public AnnotationGradient? CurrentStrokeGradient => SelectedAnnotation is { } selected ? selected.StrokeGradient : Stroke.StrokeGradient;
    public AnnotationGradient? CurrentFillGradient => SelectedAnnotation is { } selected ? selected.FillGradient : Stroke.FillGradient;

    public void SetStrokeGradient(AnnotationGradient gradient)
    {
        if (!(SelectedAnnotation?.Tool ?? Tool).UsesGradient() || CurrentStrokeGradient == gradient) return;
        SetStrokePaint(SelectedAnnotation?.Color ?? StrokeColor, null, gradient);
    }

    public void SetStrokeGradient(StrokeGradient gradient)
    {
        if (!(SelectedAnnotation?.Tool ?? Tool).UsesGradient() || (CurrentGradient == gradient && CurrentStrokeGradient is null)) return;
        SetStrokePaint(SelectedAnnotation?.Color ?? StrokeColor, gradient);
    }

    public void SetStrokeColor(Color color) => SetStrokePaint(color, null);

    private void SetStrokePaint(Color color, StrokeGradient? gradient, AnnotationGradient? custom = null)
    {
        if (SelectedAnnotation is { Tool: EditTool.Text or EditTool.Callout } selectedText)
        {
            selectedText.Color = color;
            selectedText.TextBoxStyle = selectedText.TextBoxStyle.WithExplicitForeground();
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, selectedText);
            return;
        }

        if (SelectedAnnotation is not null)
        {
            SelectedAnnotation.Color = color;
            SelectedAnnotation.Gradient = gradient;
            SelectedAnnotation.StrokeGradient = custom;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, SelectedAnnotation);
            return;
        }
        if (Tool == EditTool.Text)
            SetTextDefault(TextDefault with { Foreground = color, Box = TextBoxStyleDefault.WithExplicitForeground() });
        else if (Tool == EditTool.Counter)
            SetTools(_tools with { Counter = _tools.Counter with { Ink = color } });
        else
            SetStroke(Stroke with { Ink = color, Gradient = gradient, StrokeGradient = custom });
    }

    public void SetStrokeOpacity(double opacity)
    {
        var source = SelectedAnnotation?.Color ?? (Tool == EditTool.Text ? TextColorDefault : StrokeColor);
        SetStrokePaint(AnnotationColorMath.WithOpacity(source, opacity), CurrentGradient, CurrentStrokeGradient);
    }

    public void SetNumberColor(Color color)
    {
        if (SelectedAnnotation is { Tool: EditTool.Counter } ann)
        {
            ann.TextColor = color;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetTools(_tools with { Counter = _tools.Counter with { Numeral = color } });
        }
    }

    public void SetStrokeThickness(double thickness)
    {
        if (SelectedAnnotation is { Tool: not EditTool.Counter and not EditTool.Text and not EditTool.Callout } ann)
        {
            ann.Thickness = thickness;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetStroke(Stroke with { Width = thickness });
        }
    }

    public void SetArrowShape(ArrowShapeOptions shape)
    {
        if (SelectedAnnotation is { Tool: EditTool.Arrow } ann)
        {
            ann.Arrow = shape;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetTools(_tools with { Arrow = shape });
            if (ActiveAnnotation is { Tool: EditTool.Arrow } active)
            {
                active.Arrow = shape;
                AnnotationVisualInvalidated?.Invoke(this, active);
            }
        }
    }

    /// <summary>
    /// Bends an arrow so its curve passes nearest <paramref name="pixelPoint"/>. Within
    /// <paramref name="snapPixels"/> of the straight line it snaps straight.
    /// </summary>
    public void MoveArrowBend(Annotation ann, Point pixelPoint, double snapPixels)
    {
        if (ann.Tool != EditTool.Arrow)
        {
            return;
        }
        var (start, end) = Segment(ann);
        var bend = ArrowGeometry.Bend(ToPoint(start), ToPoint(end), new PointD(pixelPoint.X, pixelPoint.Y));
        if (Math.Abs(bend) * Vector2.Distance(start, end) < snapPixels)
        {
            bend = 0;
        }
        if (bend == ann.Arrow.Bend)
        {
            return;
        }
        ann.Arrow = ann.Arrow with { Bend = bend };
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    public void SetStartCap(StrokeCap cap)
    {
        if (SelectedAnnotation is { } ann && ann.Tool.UsesStartCap())
        {
            ann.StartCap = cap;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetStroke(Stroke with { Start = cap });
        }
    }

    public void SetEndCap(StrokeCap cap)
    {
        if (SelectedAnnotation is { } ann && ann.Tool.UsesEndCap())
        {
            ann.EndCap = cap;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetStroke(Stroke with { End = cap });
        }
    }

    public void SetLineJoin(StrokeJoin join)
    {
        if (SelectedAnnotation is { } ann && ann.Tool.UsesJoin())
        {
            ann.LineJoin = join;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetStroke(Stroke with { Join = join });
        }
    }

    public void SetOutlineColor(Color color)
    {
        if (SelectedAnnotation is { } ann && ann.Tool.UsesOutline())
        {
            ann.OutlineColor = color;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetStroke(Stroke with { Outline = color });
        }
    }

    public void SetOutlineOpacity(double opacity)
    {
        var source = SelectedAnnotation is { } selected && selected.Tool.UsesOutline()
            ? selected.OutlineColor
            : OutlineColorDefault;
        SetOutlineColor(AnnotationColorMath.WithOpacity(source, opacity));
    }

    public void SetOutlineWidth(double width)
    {
        if (SelectedAnnotation is { } ann && ann.Tool.UsesOutline())
        {
            ann.OutlineWidth = width;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetStroke(Stroke with { OutlineWidth = width });
        }
    }

    public void SetStrokeAlignment(StrokeAlignment alignment)
    {
        if (SelectedAnnotation is { } ann && ann.Tool.UsesAlignment(ann.Shape))
        {
            ann.StrokeAlignment = alignment;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else SetStroke(Stroke with { Position = alignment });
    }

    public void SetFillEnabled(bool enabled)
    {
        if (SelectedAnnotation is { } fillable && fillable.Tool.UsesFill(fillable.Shape))
            SetFillPaint(enabled ? CurrentFillColor() : Colors.Transparent, CurrentFillGradient);
        else
        {
            if (Stroke.Fill.HasValue) SetStroke(Stroke with { HasFill = enabled });
        }
    }

    private Color CurrentFillColor() =>
        SelectedAnnotation is { } ann && ann.Tool.UsesFill(ann.Shape)
            ? ann.FillColor.A > 0 ? ann.FillColor : ann.LastVisibleFill ?? FillColor
            : FillColor;

    public void SetFillColor(Color color) => SetFillPaint(color, null);

    public void SetFillGradient(AnnotationGradient gradient)
    {
        if (!(SelectedAnnotation?.Tool ?? Tool).UsesFill(SelectedAnnotation?.Shape ?? CurrentShapeKind)) return;
        if (CurrentFillGradient == gradient) return;
        var visible = SelectedAnnotation?.FillColor ?? Stroke.VisibleFill;
        // Start an empty fill at full opacity; editing an existing gradient keeps even 0%.
        SetFillPaint(visible.A > 0 || CurrentFillGradient is not null ? visible : gradient.Stops().Start, gradient);
    }

    private void SetFillPaint(Color color, AnnotationGradient? gradient)
    {
        if (SelectedAnnotation is { } ann && ann.Tool.UsesFill(ann.Shape))
        {
            if (ann.FillColor.A > 0) ann.LastVisibleFill = ann.FillColor;
            ann.FillColor = color.A > 0 ? color : Colors.Transparent;
            ann.FillGradient = gradient;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            if (Stroke.Fill.HasValue) SetStroke(Stroke with { HasFill = color.A > 0, Fill = color.A > 0 ? color : Stroke.Fill, FillGradient = gradient });
        }
    }

    public void SetFillOpacity(double opacity)
    {
        SetFillPaint(AnnotationColorMath.WithOpacity(CurrentFillColor(), opacity), CurrentFillGradient);
    }

    public void SetFontFamily(string font)
    {
        if (SelectedAnnotation is { Tool: EditTool.Text or EditTool.Callout } ann)
        {
            var before = ann.CaptureSnapshot();
            ann.FontFamily = font;
            if (!TryReflowAfterStyleChange(ann, before)) return;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            return;
        }
        if (Tool != EditTool.Text) return;
        SetTextDefault(TextDefault with { Font = font });
    }

    public void SetFontSize(double size)
    {
        if (SelectedAnnotation is { Tool: EditTool.Text or EditTool.Callout } ann)
        {
            var before = ann.CaptureSnapshot();
            ann.FontSize = size;
            if (!TryReflowAfterStyleChange(ann, before)) return;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            return;
        }
        if (Tool != EditTool.Text) return;
        SetTextDefault(TextDefault with { Size = size, Box = TextBoxStyleDefault.AtFontSize(size) });
    }

    public void SetNumberSize(double scale)
    {
        if (SelectedAnnotation is { Tool: EditTool.Counter } ann)
        {
            ann.SizeScale = scale;
            var center = new Point(ann.Bounds.X + ann.Bounds.Width / 2, ann.Bounds.Y + ann.Bounds.Height / 2);
            var radius = CounterRadius(scale);
            ann.Bounds = new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2);
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetTools(_tools with { Counter = _tools.Counter with { Scale = scale } });
        }
    }

    public void SetRedactionLevel(RedactionLevel level)
    {
        if (SelectedAnnotation is { Tool: EditTool.Redact } ann)
        {
            ann.Redaction = level;
            ann.RedactPreview = null;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetTools(_tools with { Strength = level });
        }
    }

    public void SetRedactionStyle(RedactionStyle style)
    {
        if (SelectedAnnotation is { Tool: EditTool.Redact } ann)
        {
            ann.RedactStyle = style;
            ann.RedactPreview = null;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            SetTools(_tools with { Redaction = style });
        }
    }

    // -- Spotlight -------------------------------------------------------------------------------

    private SpotlightStyle _spotlightDefault = SpotlightStyle.Default;

    /// <summary>The screenshot's only spotlight, if it has one.</summary>
    public Annotation? ExistingSpotlight => _annotations.FirstOrDefault(a => a.Tool == EditTool.Spotlight);

    /// <summary>The selected spotlight's style, otherwise the style the next spotlight uses.</summary>
    public SpotlightStyle SpotlightForInspector =>
        SelectedAnnotation is { Tool: EditTool.Spotlight } ann ? ann.Spotlight : _spotlightDefault;

    public void SetSpotlightShape(SpotlightShape shape) => UpdateSpotlight(s => s with { Shape = shape });

    public void SetSpotlightColor(Color color) =>
        UpdateSpotlight(s => s with { Color = Color.FromArgb(255, color.R, color.G, color.B) });

    public void SetSpotlightOpacity(double opacity) => UpdateSpotlight(s => s with { Opacity = opacity });

    public void SetSpotlightIncludeBackground(bool include) => UpdateSpotlight(s => s with { IncludeBackground = include });

    private void UpdateSpotlight(Func<SpotlightStyle, SpotlightStyle> change)
    {
        if (SelectedAnnotation is { Tool: EditTool.Spotlight } ann)
        {
            var next = change(ann.Spotlight).Sanitized();
            if (next == ann.Spotlight) return;
            ann.Spotlight = next;
            ann.Color = next.Color;
            _spotlightDefault = next;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else
        {
            _spotlightDefault = change(_spotlightDefault).Sanitized();
        }
    }

    private void UpdateTextDefaults(AnnotationText text)
    {
        TextShapeDefault = text.Shape;
        SetTextDefault(new(TextDefault.Accent,
            text.Style.Overrides.HasFlag(TextStyleOverrides.Foreground) ? text.Color : null,
            text.Style, text.FontFamily, text.FontSize, text.Bold, text.Italic, text.Underline, text.Strikethrough,
            text.HasExplicitPointerWidth ? text.PointerWidth : null));
    }

    public void SetTextDefault(LookText text)
    {
        SetTools(_tools with { Labels = _tools.Labels.With(TextShapeDefault, text) });
        TextDefaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetTextAccent(Color color)
    {
        var text = TextDefault;
        var preset = text.Box.Preset;
        var starter = CalloutAppearance.Starter(TextShapeDefault, color, text.Size).Style;
        var box = preset == TextBoxPreset.Custom ? starter : TextBoxStyle.Resolve(preset, color, text.Size).Style;
        SetTextDefault(text with
        {
            Accent = color,
            Box = text.Box with
            {
                BackgroundColor = text.Box.Overrides.HasFlag(TextStyleOverrides.Background) ? text.Box.BackgroundColor : box.BackgroundColor,
                BorderColor = text.Box.Overrides.HasFlag(TextStyleOverrides.Border) ? text.Box.BorderColor : box.BorderColor,
            },
        });
    }

    public void SetTextShape(CalloutShape? shape)
    {
        if (SelectedAnnotation is { Tool: EditTool.Text or EditTool.Callout } ann)
        {
            if (shape == ann.TextShape) return;
            if (_bitmap is null || !CalloutLayout.TryChangeShape(ann, shape, _bitmap.PixelWidth, _bitmap.PixelHeight,
                _tools.Labels.For(ann.TextShape).Accent, CalloutTextMetrics.Measure, UpdateTextBounds, CalloutTextMetrics.NaturalWidth,
                InteractiveCalloutFitBounds()))
            {
                Select(ann); // Put the picker back on the actual shape.
                CalloutLayoutError?.Invoke(this, CalloutFitError);
                return;
            }
            _history.EndGroup();
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            Select(ann);
        }
        else if (SelectedAnnotation is null && Tool == EditTool.Text && shape != TextShapeDefault)
        {
            TextShapeDefault = shape;
            TextDefaultsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ApplyTextBoxPreset(TextBoxPreset preset)
    {
        if (SelectedAnnotation is { Tool: EditTool.Text or EditTool.Callout } ann)
        {
            var before = ann.CaptureSnapshot();
            var resolved = TextBoxStyle.Resolve(preset, _tools.Labels.For(ann.TextShape).Accent, ann.FontSize);
            if (ann.TextBoxStyle == (resolved.Style with { Overrides = TextStyleOverrides.All }) && ann.Color == resolved.TextColor) return;
            ann.TextBoxStyle = resolved.Style with { Overrides = TextStyleOverrides.All };
            ann.Color = resolved.TextColor;
            if (!TryReflowAfterStyleChange(ann, before)) return;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            return;
        }

        if (Tool != EditTool.Text)
        {
            return;
        }

        var defaults = TextBoxStyle.Resolve(preset, TextDefault.Accent, TextFontSize);
        SetTextDefault(TextDefault with { Box = defaults.Style, Foreground = null });
    }

    public void SetTextBoxBackground(Color color) =>
        UpdateTextBoxStyle(style => style with { BackgroundColor = color }, TextStyleOverrides.Background);

    public void SetTextBoxBackgroundOpacity(double opacity)
    {
        var current = SelectedAnnotation is { Tool: EditTool.Text or EditTool.Callout } selected
            ? selected.TextBoxStyle.BackgroundColor
            : TextBoxStyleDefault.BackgroundColor;
        SetTextBoxBackground(AnnotationColorMath.WithOpacity(
            current,
            opacity,
            Color.FromArgb(255, 245, 245, 248)));
    }

    public void SetTextBoxBorderColor(Color color) =>
        UpdateTextBoxStyle(style => style with { BorderColor = color }, TextStyleOverrides.Border);

    public void SetTextBoxBorderWidth(double width) =>
        UpdateTextBoxStyle(style => style with { BorderWidth = width }, TextStyleOverrides.BorderWidth);

    public void SetTextBoxPadding(double padding) =>
        UpdateTextBoxStyle(style => style with { Padding = padding }, TextStyleOverrides.Padding);

    public void SetTextBoxCornerRadius(double radius) =>
        UpdateTextBoxStyle(style => style with { CornerRadius = radius }, TextStyleOverrides.Radius);

    private void UpdateTextBoxStyle(Func<TextBoxStyle, TextBoxStyle> update, TextStyleOverrides fields)
    {
        if (SelectedAnnotation is { Tool: EditTool.Text or EditTool.Callout } ann)
        {
            var before = ann.CaptureSnapshot();
            ann.TextBoxStyle = update(ann.TextBoxStyle).AsCustom(fields);
            if (!TryReflowAfterStyleChange(ann, before)) return;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            return;
        }

        if (Tool != EditTool.Text)
        {
            return;
        }

        SetTextDefault(TextDefault with { Box = update(TextBoxStyleDefault).AsCustom(fields) });
    }

    public void BeginSelectedTextStyleEdit() => _history.BeginGroup();

    public void EndSelectedTextStyleEdit() => _history.EndGroup();

    public event EventHandler<string>? CalloutLayoutError;

    private bool TryReflowAfterStyleChange(Annotation ann, AnnotationSnapshot before)
    {
        if (ann.Tool != EditTool.Callout)
        {
            UpdateTextBounds(ann);
            return true;
        }
        if (_bitmap is not null && CalloutLayout.TryFinishEdit(ann, before, ann.TextShape, _bitmap.PixelWidth, _bitmap.PixelHeight,
            CalloutTextMetrics.Measure, UpdateTextBounds, CalloutTextMetrics.NaturalWidth, InteractiveCalloutFitBounds()))
            return true;
        ann.RestoreSnapshot(before);
        SelectionChanged?.Invoke(this, SelectedAnnotation);
        CalloutLayoutError?.Invoke(this, "The callout cannot fit. Increase its width or reduce the text or style size.");
        return false;
    }

    public void SetCalloutPointerWidth(double width)
    {
        if (SelectedAnnotation is not { Tool: EditTool.Callout } ann)
        {
            if (SelectedAnnotation is null && Tool == EditTool.Text && TextShapeDefault.HasValue)
                SetTextDefault(TextDefault with { PointerWidth = Math.Clamp(width, 0, 120) });
            return;
        }
        var before = ann.CaptureSnapshot();
        ann.PointerWidth = Math.Clamp(width, 0, 120);
        ann.HasExplicitCalloutPointerWidth = true;
        if (!TryReflowAfterStyleChange(ann, before)) return;
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    public static double CounterRadius(double scale) => Math.Max(12, 22 * scale);

    /// <summary>
    /// Picks the emoji used for new stickers, or swaps the glyph on the selected sticker, and
    /// records it in the recent list.
    /// </summary>
    public void SetEmoji(string emoji)
    {
        if (string.IsNullOrEmpty(emoji))
        {
            return;
        }

        if (!IsStyleDraft) s_recentEmoji = EmojiAnnotationMath.PushRecent(s_recentEmoji, emoji);
        if (SelectedAnnotation is { Tool: EditTool.Emoji } ann)
        {
            if (ann.Text != emoji)
            {
                ann.Text = emoji;
                MarkDirty();
                AnnotationVisualInvalidated?.Invoke(this, ann);
            }
        }
        else
        {
            SetTools(_tools with { Emoji = emoji });
        }
        EmojiChanged?.Invoke(this, emoji);
    }

    /// <summary>Sets the selected annotation's rotation (degrees, clockwise) — used by the inspector slider.</summary>
    public void SetRotation(double degrees)
    {
        if (SelectedAnnotation is not { } ann || !ann.Tool.StoresRotation())
        {
            return;
        }

        var normalized = RotatableAnnotationGeometry.NormalizeDegrees(degrees);
        if (Math.Abs(ann.Rotation - normalized) < 0.001)
        {
            return;
        }

        var previousRotation = ann.Rotation;
        ann.Rotation = normalized;
        if (ann.Tool == EditTool.Callout && !CalloutFits(ann))
        {
            ann.Rotation = previousRotation;
            AnnotationVisualInvalidated?.Invoke(this, ann);
            CalloutLayoutError?.Invoke(this, "The rotated callout would extend beyond the image.");
            return;
        }
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    /// <summary>
    /// Bounds and angle the rotation grip is anchored to, or null for tools that can't rotate.
    /// Pen strokes use their point bounds and always report 0° because rotation is baked into the
    /// points.
    /// </summary>
    public static (Rect Bounds, double Rotation)? RotationFrame(Annotation ann)
    {
        if (!ann.Tool.SupportsRotation())
        {
            return null;
        }
        return ann.Tool == EditTool.Pen
            ? (NormalizedBounds(ann), 0)
            : (InteractionBounds(ann), ann.Rotation);
    }

    /// <summary>
    /// Points the annotation's rotation grip at <paramref name="pixelPoint"/>; Shift snaps to 15°
    /// steps. <paramref name="originalBounds"/>/<paramref name="originalPoints"/> are captured at
    /// drag start so pen strokes (whose bounds move as their points turn) rotate about a fixed center.
    /// </summary>
    public void RotateAnnotationToward(
        Annotation ann,
        Rect originalBounds,
        IReadOnlyList<Vector2> originalPoints,
        Point pixelPoint,
        bool snap)
    {
        var center = ToRectD(originalBounds).Center;
        var angle = RotatableAnnotationGeometry.AngleDegrees(center, new PointD(pixelPoint.X, pixelPoint.Y));
        var snapped = RotatableAnnotationGeometry.NormalizeDegrees(RotatableAnnotationGeometry.Snap(angle, 15, snap));

        if (ann.Tool == EditTool.Pen)
        {
            ann.Points.Clear();
            foreach (var original in originalPoints)
            {
                var rotated = RotatableAnnotationGeometry.Rotate(new PointD(original.X, original.Y), center, snapped);
                ann.Points.Add(new Vector2((float)rotated.X, (float)rotated.Y));
            }
            UpdatePenBounds(ann);
        }
        else
        {
            var previousRotation = ann.Rotation;
            ann.Rotation = snapped;
            if (ann.Tool == EditTool.Callout && !CalloutFits(ann))
            {
                ann.Rotation = previousRotation;
                AnnotationVisualInvalidated?.Invoke(this, ann);
                CalloutLayoutError?.Invoke(this, "The rotated callout would extend beyond the image.");
                return;
            }
        }
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    public void AddImageAnnotation(ScreenshotBackgroundPixels pixels)
    {
        var (dx, dy) = ViewToFrame;
        var frame = new Rect(-dx, -dy, OutputRect.Width, OutputRect.Height);
        SetTool(EditTool.Image);
        CommitManualAnnotation(new Annotation
        {
            Tool = EditTool.Image,
            ImagePixels = pixels,
            ImageAppearance = _tools.Image,
            Bounds = ScreenshotImageGeometry.Place(pixels.Width, pixels.Height, frame),
        });
    }

    public ScreenshotImageAppearance ImageForInspector =>
        SelectedAnnotation is { Tool: EditTool.Image } ann ? ann.ImageAppearance : _tools.Image;

    public void SetImageAppearance(ScreenshotImageAppearance appearance)
    {
        if (appearance == ImageForInspector) return;
        if (SelectedAnnotation is { Tool: EditTool.Image } ann)
        {
            ann.ImageAppearance = appearance;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
        }
        else SetTools(_tools with { Image = appearance });
    }

    public Annotation AddEmojiAnnotation(Point pixelCenter)
    {
        var emoji = SelectedAnnotation is { Tool: EditTool.Emoji } selected ? selected.Text : EmojiDefault;
        var ann = NewEmoji(emoji, pixelCenter, _bitmap?.PixelWidth ?? 1000, _bitmap?.PixelHeight ?? 1000);
        if (!IsStyleDraft) s_recentEmoji = EmojiAnnotationMath.PushRecent(s_recentEmoji, emoji);
        CommitManualAnnotation(ann);
        EmojiChanged?.Invoke(this, emoji);
        return ann;
    }

    private static Annotation NewEmoji(string emoji, Point pixelCenter, int imageWidth, int imageHeight)
    {
        var side = EmojiAnnotationMath.DefaultSidePixels(imageWidth, imageHeight);
        var bounds = EmojiAnnotationMath.SquareBounds(new PointD(pixelCenter.X, pixelCenter.Y), side);
        return new Annotation
        {
            Tool = EditTool.Emoji,
            Thickness = 0,
            Text = emoji,
            Bounds = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height),
        };
    }

    public MagnifyLens LensForInspector => SelectedAnnotation is { Tool: EditTool.Magnify } ann ? ann.Lens : _tools.Lens;
    public double LensSizePercent => SelectedAnnotation is { Tool: EditTool.Magnify } ann && _bitmap is not null
        ? ann.Bounds.Width * 100 / Math.Min(_bitmap.PixelWidth, _bitmap.PixelHeight) : _tools.LensSize;

    public void PlaceLens(Point center)
    {
        if (_bitmap is null) return;
        CommitManualAnnotation(NewLens(_tools, center, _bitmap.PixelWidth, _bitmap.PixelHeight));
    }

    private static Annotation NewLens(ScreenshotLookTools tools, Point center, int width, int height) => new()
    {
        Tool = EditTool.Magnify, Lens = tools.Lens,
        Bounds = MagnifyLens.Place(center, tools.LensSize, width, height),
    };

    public void UpdateLens(MagnifyLens lens, double? sizePercent = null)
    {
        if (SelectedAnnotation is not { Tool: EditTool.Magnify } ann || _bitmap is null)
        {
            SetTools(_tools with { Lens = lens, LensSize = sizePercent ?? _tools.LensSize });
            return;
        }
        var b = ann.Bounds;
        var center = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        var bounds = sizePercent.HasValue
            ? MagnifyLens.Place(center, sizePercent.Value, _bitmap.PixelWidth, _bitmap.PixelHeight) : b;
        if (lens == ann.Lens && bounds == b) return;
        ann.Lens = lens;
        ann.Bounds = bounds;
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    // -- Pointer annotations -----------------------------------------------------------------

    /// <summary>The selected pointer's appearance, or the default for the next one.</summary>
    public PointerAppearance PointerForInspector =>
        SelectedAnnotation is { Tool: EditTool.Pointer } ann ? ann.Pointer : PointerDefault;

    public double MaximumPointerSize => EmojiAnnotationMath.MaximumSidePixels(
        _bitmap?.PixelWidth ?? 1000, _bitmap?.PixelHeight ?? 1000);

    private double DefaultPointerSize => Math.Min(
        _tools.PointerSize, MaximumPointerSize);

    public double PointerSizeForInspector =>
        SelectedAnnotation is { Tool: EditTool.Pointer } ann ? ann.Bounds.Width : DefaultPointerSize;

    /// <summary>Edits the selected pointer, or the default when no pointer is selected.</summary>
    public void SetPointerAppearance(Func<PointerAppearance, PointerAppearance> change)
    {
        if (SelectedAnnotation is { Tool: EditTool.Pointer } ann)
        {
            var updated = change(ann.Pointer);
            if (updated == ann.Pointer)
            {
                return;
            }
            ann.Pointer = updated;
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            PointerAppearanceChanged?.Invoke(this, updated);
            return;
        }

        var next = change(PointerDefault);
        if (next == PointerDefault)
        {
            return;
        }
        SetTools(_tools with { Pointer = next });
        PointerAppearanceChanged?.Invoke(this, next);
    }

    /// <summary>Places a pointer so its hotspot lands on <paramref name="pixelHotspot"/>.</summary>
    public Annotation AddPointerAnnotation(Point pixelHotspot)
    {
        var ann = NewPointer(PointerDefault, DefaultPointerSize, pixelHotspot);
        CommitManualAnnotation(ann);
        return ann;
    }

    private static Annotation NewPointer(PointerAppearance pointer, double size, Point pixelHotspot)
    {
        var bounds = PointerGeometry.Place(new PointD(pixelHotspot.X, pixelHotspot.Y), pointer.Style, size);
        return new Annotation
        {
            Tool = EditTool.Pointer,
            Color = pointer.Stroke,
            Thickness = 0,
            Pointer = pointer,
            Bounds = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height),
        };
    }

    /// <summary>Keyboard alternative to clicking: places a pointer at the image center and selects it.</summary>
    public Annotation? PlacePointerAtCenter()
    {
        if (_bitmap is null)
        {
            return null;
        }
        return AddPointerAnnotation(new Point(_bitmap.PixelWidth / 2.0, _bitmap.PixelHeight / 2.0));
    }

    public void SetPointerSize(double side)
    {
        side = Math.Clamp(side, EmojiAnnotationMath.MinimumSidePixels, MaximumPointerSize);
        if (SelectedAnnotation is not { Tool: EditTool.Pointer } ann)
        {
            SetTools(_tools with { PointerSize = side });
            return;
        }
        if (side == ann.Bounds.Width)
        {
            return;
        }

        var bounds = PointerGeometry.ResizeAtHotspot(ToRectD(ann.Bounds), ann.Pointer.Style, ann.Rotation, side);
        ann.Bounds = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    // -- Background / export ---------------------------------------------------------------

    public CancellationToken BeginBackgroundSelection()
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        CancelBackgroundSelection();
        _backgroundCancellation = CancellationTokenSource.CreateLinkedTokenSource(_documentCancellation.Token);
        return _backgroundCancellation.Token;
    }

    public void CancelBackgroundSelection()
    {
        _backgroundCancellation?.Cancel();
        _backgroundCancellation?.Dispose();
        _backgroundCancellation = null;
    }

    public async Task ImportBackgroundAsync(string path, CancellationToken cancellationToken)
    {
        VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        SoftwareBitmap? bitmap = null;
        SoftwareBitmapSource? preview = null;
        SharedResource<EditorImage>? owner = null;
        try
        {
            bitmap = await Task.Run(() =>
            {
                var maximumDimension = CanvasDevice.GetSharedDevice().MaximumBitmapSizeInPixels;
                var pixels = ScreenshotBackgroundDecoder.Decode(path, cancellationToken, maximumDimension);
                cancellationToken.ThrowIfCancellationRequested();
                return SoftwareBitmap.CreateCopyFromBuffer(pixels.BgraPixels.AsBuffer(),
                    BitmapPixelFormat.Bgra8, pixels.Width, pixels.Height, BitmapAlphaMode.Premultiplied);
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            preview = new SoftwareBitmapSource();
            // Keep the XAML preview's lifetime separate from pixels leased by render snapshots.
            using (var previewBitmap = await Task.Run(() => SoftwareBitmap.Copy(bitmap), cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await preview.SetBitmapAsync(previewBitmap);
            }
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            var fileName = System.IO.Path.GetFileName(path);
            var size = new Size(bitmap.PixelWidth, bitmap.PixelHeight);
            owner = new SharedResource<EditorImage>(new EditorImage(bitmap));
            bitmap = null;
            ReleaseBackgroundImage();
            _backgroundOwner = owner;
            owner = null;
            BackgroundImageSize = size;
            BackgroundPreviewSource = preview;
            preview = null;
            BackgroundFileName = fileName;
            BgStyle = ExportBackgroundStyle.Image;
            EnsureBackgroundPadding(BgStyle);
            MarkDirty(resettableExportEdit: true);
            BackgroundChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            preview?.Dispose();
            bitmap?.Dispose();
            owner?.Dispose();
        }
    }

    private void ReleaseBackgroundImage()
    {
        BackgroundPreviewSource?.Dispose();
        BackgroundPreviewSource = null;
        _backgroundOwner?.Dispose();
        _backgroundOwner = null;
        BackgroundFileName = null;
        BackgroundImageSize = default;
    }

    public void RemoveBackgroundImage()
    {
        VerifyAccess();
        CancelBackgroundSelection();
        if (!HasBackgroundImage && BgStyle == ExportBackgroundStyle.Transparent) return;
        ReleaseBackgroundImage();
        BgStyle = ExportBackgroundStyle.Transparent;
        MarkDirty(resettableExportEdit: true);
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetBackgroundImagePlacement(BackgroundImagePlacement placement)
    {
        if (!Enum.IsDefined(placement)) throw new ArgumentOutOfRangeException(nameof(placement));
        if (ImagePlacement == placement) return;
        ImagePlacement = placement;
        if (!IsStyleDraft && BgStyle != ExportBackgroundStyle.Image) return;
        MarkDirty(resettableExportEdit: true);
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyPreset(BackgroundPreset preset)
    {
        CancelBackgroundSelection();
        var paddingChanged = EnsureBackgroundPadding(preset.Style);
        if (!paddingChanged && BgStyle == preset.Style && BgColor == preset.Primary && BgColor2 == (preset.Secondary ?? preset.Primary)) return;
        BgStyle = preset.Style;
        BgColor = preset.Primary;
        BgColor2 = preset.Secondary ?? preset.Primary;
        MarkDirty(resettableExportEdit: true);
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetBackgroundStyle(ExportBackgroundStyle style)
    {
        if (style == ExportBackgroundStyle.Image && !IsStyleDraft && !HasBackgroundImage)
            throw new InvalidOperationException("Choose a background image before selecting Image.");
        CancelBackgroundSelection();
        var paddingChanged = EnsureBackgroundPadding(style);
        if (!paddingChanged && BgStyle == style) return;
        BgStyle = style;
        MarkDirty(resettableExportEdit: true);
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetCustomBgColor(Color color)
    {
        if (BgColor == color) return;
        BgColor = color;
        if (BgStyle is ExportBackgroundStyle.Solid or ExportBackgroundStyle.Gradient)
        {
            MarkDirty(resettableExportEdit: true);
            BackgroundChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SetCustomBgColor2(Color color)
    {
        if (BgColor2 == color) return;
        BgColor2 = color;
        if (BgStyle == ExportBackgroundStyle.Gradient)
        {
            MarkDirty(resettableExportEdit: true);
            BackgroundChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SetGradientDirectionDegrees(double degrees)
    {
        if (!double.IsFinite(degrees) || degrees is < 0 or > 360)
        {
            throw new ArgumentOutOfRangeException(nameof(degrees));
        }
        if (GradientDirectionDegrees == degrees) return;

        GradientDirectionDegrees = degrees;
        MarkDirty(resettableExportEdit: true);
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyCustomSolidBackground(Color color)
    {
        CancelBackgroundSelection();
        var paddingChanged = EnsureBackgroundPadding(ExportBackgroundStyle.Solid);
        if (!paddingChanged && BgStyle == ExportBackgroundStyle.Solid && BgColor == color) return;
        BgStyle = ExportBackgroundStyle.Solid;
        BgColor = color;
        MarkDirty(resettableExportEdit: true);
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool EnsureBackgroundPadding(ExportBackgroundStyle style)
    {
        if (IsStyleDraft) return false;
        if (style == ExportBackgroundStyle.Transparent || CanvasPadding != 0) return false;
        CanvasPadding = 48;
        return true;
    }

    public void SetPadding(double padding)
    {
        if (CanvasPadding == padding) return;
        CanvasPadding = padding;
        MarkDirty();
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetCornerRadius(double corner)
    {
        if (CanvasCornerRadius == corner) return;
        CanvasCornerRadius = corner;
        MarkDirty();
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetShadow(double shadow)
    {
        if (CanvasShadow == shadow) return;
        CanvasShadow = shadow;
        MarkDirty();
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetExportFramePreset(ExportFramePreset preset)
    {
        if (FramePreset == preset) return;
        FramePreset = preset;
        MarkDirty();
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetHorizontalExportAlignment(ExportHorizontalAlignment alignment)
    {
        if (HorizontalExportAlignment == alignment) return;
        HorizontalExportAlignment = alignment;
        MarkDirty();
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetVerticalExportAlignment(ExportVerticalAlignment alignment)
    {
        if (VerticalExportAlignment == alignment) return;
        VerticalExportAlignment = alignment;
        MarkDirty();
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The Copy/Save frame: the applied crop's size, padding, preset and overflow.</summary>
    public ExportFrameLayout GetExportFrameLayout()
    {
        var output = _source is null ? default : OutputRect;
        return CreateFrameLayout(output.Width, output.Height);
    }

    /// <summary>
    /// The frame around the displayed region. It equals <see cref="GetExportFrameLayout"/> except
    /// while Crop shows the whole original for reframing.
    /// </summary>
    public ExportFrameLayout GetViewFrameLayout() =>
        CreateFrameLayout(_bitmap?.PixelWidth ?? 0, _bitmap?.PixelHeight ?? 0);

    private ExportFrameLayout CreateFrameLayout(int imageWidth, int imageHeight, AnnotationOverflow? overflow = null) =>
        ExportFrameLayout.Create(
            imageWidth,
            imageHeight,
            CanvasPadding,
            FramePreset,
            HorizontalExportAlignment,
            VerticalExportAlignment,
            overflow ?? AnnotationOverflow);

    public bool HasHorizontalExportFrameSpace
    {
        get
        {
            if (_source is null)
            {
                return false;
            }

            var layout = GetExportFrameLayout();
            var output = OutputRect;
            var baseSize = ExportFrameLayout.BaseSize(output.Width, output.Height, CanvasPadding, AnnotationOverflow);
            return layout.FrameSize.Width > baseSize.Width;
        }
    }

    public bool HasVerticalExportFrameSpace
    {
        get
        {
            if (_source is null)
            {
                return false;
            }

            var layout = GetExportFrameLayout();
            var output = OutputRect;
            var baseSize = ExportFrameLayout.BaseSize(output.Width, output.Height, CanvasPadding, AnnotationOverflow);
            return layout.FrameSize.Height > baseSize.Height;
        }
    }

    // -- Coordinate mapping (pure; parameterized by the current host size) ------------------

    public (double Scale, double OffsetX, double OffsetY) ImageLayout(double hostW, double hostH)
    {
        double imgW = _bitmap?.PixelWidth ?? 1;
        double imgH = _bitmap?.PixelHeight ?? 1;
        if (imgW <= 0 || imgH <= 0 || hostW <= 0 || hostH <= 0)
        {
            return (1, 0, 0);
        }

        var frame = GetViewFrameLayout();
        var scale = Math.Min(hostW / frame.FrameSize.Width, hostH / frame.FrameSize.Height);
        var frameOffsetX = (hostW - frame.FrameSize.Width * scale) / 2.0;
        var frameOffsetY = (hostH - frame.FrameSize.Height * scale) / 2.0;
        // Offsets returned are the image card's top-left (inside the padded frame),
        // so annotation pixel<->canvas mapping stays aligned with the screenshot.
        var offsetX = frameOffsetX + frame.ImageBounds.X * scale;
        var offsetY = frameOffsetY + frame.ImageBounds.Y * scale;
        return (scale, offsetX, offsetY);
    }

    public Point CanvasToPixel(Point canvas, double hostW, double hostH)
    {
        var (scale, offX, offY) = ImageLayout(hostW, hostH);
        if (scale <= 0)
        {
            return canvas;
        }
        return new Point((canvas.X - offX) / scale, (canvas.Y - offY) / scale);
    }

    public Point PixelToCanvas(Point pixel, double hostW, double hostH)
    {
        var (scale, offX, offY) = ImageLayout(hostW, hostH);
        return new Point(pixel.X * scale + offX, pixel.Y * scale + offY);
    }

    // -- Annotation creation / drag lifecycle -----------------------------------------------

    public Annotation BeginAnnotation(EditTool tool, Point pixelStart)
    {
        pixelStart = ClampToOverflowLimits(tool, pixelStart);
        var ann = NewStroke(_tools, tool, ShapeToolKind, new Rect(pixelStart.X, pixelStart.Y, 0, 0));
        if (tool == EditTool.Spotlight)
        {
            ann.Spotlight = _spotlightDefault;
            ann.Color = _spotlightDefault.Color;
            ann.Thickness = 0;
            ann.Rotation = 0;
        }

        if (tool == EditTool.Pen)
        {
            ann.Points.Add(new Vector2((float)pixelStart.X, (float)pixelStart.Y));
        }
        else if (tool is EditTool.Line or EditTool.Arrow)
        {
            // Lines and arrows are stored as directed endpoints so they can point any direction.
            ann.Points.Add(new Vector2((float)pixelStart.X, (float)pixelStart.Y));
            ann.Points.Add(new Vector2((float)pixelStart.X, (float)pixelStart.Y));
        }

        ActiveAnnotation = ann;
        return ann;
    }

    public void UpdateActiveAnnotationDrag(Point startPixel, Point currentPixel, bool shiftDown)
    {
        var ann = ActiveAnnotation;
        if (ann is null)
        {
            return;
        }

        startPixel = ClampToOverflowLimits(ann.Tool, startPixel);
        currentPixel = ClampToOverflowLimits(ann.Tool, currentPixel);
        if (ann.Tool == EditTool.Pen)
        {
            ann.Points.Add(new Vector2((float)currentPixel.X, (float)currentPixel.Y));
        }

        if (ann.Tool is EditTool.Line or EditTool.Arrow)
        {
            // Store the directed endpoints; keep Bounds as a normalized box for hit-testing.
            var end = currentPixel;
            if (shiftDown)
            {
                end = ConstrainToAxisOrDiagonal(startPixel, end);
            }
            if (ann.Points.Count < 2)
            {
                ann.Points.Add(new Vector2((float)end.X, (float)end.Y));
            }
            else
            {
                ann.Points[1] = new Vector2((float)end.X, (float)end.Y);
            }
            var nx = Math.Min(startPixel.X, end.X);
            var ny = Math.Min(startPixel.Y, end.Y);
            ann.Bounds = new Rect(nx, ny, Math.Abs(end.X - startPixel.X), Math.Abs(end.Y - startPixel.Y));
        }
        else
        {
            var endX = currentPixel.X;
            var endY = currentPixel.Y;
            // Shift constrains rectangles/ellipses (and a spotlight's opening) to a perfect square/circle.
            if (shiftDown && ann.Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Spotlight)
            {
                var corner = ShapeGeometry.EvenSidedCorner(new(startPixel.X, startPixel.Y), new(currentPixel.X, currentPixel.Y));
                endX = corner.X;
                endY = corner.Y;
            }
            var x = Math.Min(endX, startPixel.X);
            var y = Math.Min(endY, startPixel.Y);
            ann.Bounds = new Rect(x, y, Math.Abs(endX - startPixel.X), Math.Abs(endY - startPixel.Y));
        }

        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    /// <summary>Returns whether the active drawing was large enough to commit.</summary>
    public bool CommitActiveAnnotation()
    {
        var ann = ActiveAnnotation;
        if (ann is null)
        {
            return false;
        }

        if (ann.Tool == EditTool.Pen)
        {
            UpdatePenBounds(ann);
        }

        var b = ann.Bounds;
        var significant = ann.Tool switch
        {
            EditTool.Pen => ann.Points.Any(p => p != ann.Points[0]),
            EditTool.Line or EditTool.Arrow => b.Width > 3 || b.Height > 3,
            _ => b.Width > 0 && b.Height > 0 && (b.Width > 3 || b.Height > 3),
        };

        ActiveAnnotation = null;

        // One spotlight per screenshot: a second gesture never adds another.
        if (ann.Tool == EditTool.Spotlight && ExistingSpotlight is not null) significant = false;

        if (significant)
        {
            CommitManualAnnotation(ann);
        }
        else
        {
            ActiveAnnotationDiscarded?.Invoke(this, ann);
        }
        return significant;
    }

    /// <summary>
    /// Discards the in-progress drag annotation (if any) without committing it to
    /// <see cref="Annotations"/> or the undo history. Safe to call even when there is no active
    /// annotation. Used when the interaction is interrupted rather than released normally — e.g.
    /// a tool-change keyboard shortcut fires mid-drag — so a hotkey press never silently commits
    /// (or leaves behind a retained-but-uncommitted) annotation.
    /// </summary>
    public void CancelActiveAnnotation()
    {
        var ann = ActiveAnnotation;
        if (ann is null)
        {
            return;
        }

        ActiveAnnotation = null;
        ActiveAnnotationDiscarded?.Invoke(this, ann);
    }

    public Annotation AddCounterAnnotation(Point pixelCenter)
    {
        var ann = NewCounter(_tools.Counter, pixelCenter, _counterValue++);
        CommitManualAnnotation(ann);
        return ann;
    }

    public bool TryAddTextAnnotation(Point pixelPoint, AnnotationText text, out string error)
    {
        error = CalloutFitError;
        if (_bitmap is null) return false;
        var ann = new Annotation
        {
            Tool = text.Shape.HasValue ? EditTool.Callout : EditTool.Text,
            Bounds = new Rect(pixelPoint.X, pixelPoint.Y, 0, 0),
            Thickness = StrokeThickness,
            CalloutShape = text.Shape ?? CalloutShape.Rectangle,
        };
        text.ApplyTo(ann);
        if (text.Shape.HasValue)
        {
            if (!CalloutLayout.TryPlace(ann, new(pixelPoint.X, pixelPoint.Y), _bitmap.PixelWidth, _bitmap.PixelHeight,
                CalloutTextMetrics.Measure, CalloutTextMetrics.NaturalWidth(ann))) return false;
        }
        else UpdateTextBounds(ann);
        UpdateTextDefaults(text);
        CommitManualAnnotation(ann);
        error = string.Empty;
        return true;
    }

    public bool TryUpdateTextAnnotation(Annotation ann, AnnotationText text, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text.Text))
        {
            if (text.Shape.HasValue)
            {
                error = "Callout text cannot be empty.";
                return false;
            }
            _annotations.Remove(ann);
            if (ReferenceEquals(SelectedAnnotation, ann)) SelectedAnnotation = null;
            MarkDirty();
            AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
            SelectionChanged?.Invoke(this, SelectedAnnotation);
            return true;
        }
        var before = ann.CaptureSnapshot();
        text.ApplyTo(ann);
        if (_bitmap is null || !CalloutLayout.TryFinishEdit(ann, before, text.Shape, _bitmap.PixelWidth, _bitmap.PixelHeight,
            CalloutTextMetrics.Measure, UpdateTextBounds, CalloutTextMetrics.NaturalWidth, InteractiveCalloutFitBounds()))
        {
            ann.RestoreSnapshot(before);
            error = CalloutFitError;
            return false;
        }
        _history.EndGroup();
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
        if (ReferenceEquals(SelectedAnnotation, ann)) Select(ann);
        return true;
    }

    public void BeginAnnotationEdit()
    {
        _history.BeginGroup();
        // Keep the frame still while dragging so the canvas doesn't rescale under the cursor.
        _isLayoutFrozen = true;
    }

    public void EndAnnotationEdit()
    {
        var wasEditing = _isLayoutFrozen;
        _history.EndGroup();
        _isLayoutFrozen = false;
        RefreshAnnotationOverflow();
        if (wasEditing && HasReplacement) ReplacementControlsChanged?.Invoke(this, EventArgs.Empty);
        if (wasEditing && SelectedAnnotation is { Tool: EditTool.Magnify } ann)
            AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    public void MoveCalloutTip(Annotation ann, Point point)
    {
        if (_bitmap is null || ann.Points.Count != 1) return;
        var half = ann.TextBoxStyle.BorderWidth / 2;
        var limits = AnnotationPixelLimits(ann.Tool);
        var world = new PointD(Math.Clamp(point.X, limits.Left + half, Math.Max(limits.Left + half, limits.Right - half)),
            Math.Clamp(point.Y, limits.Top + half, Math.Max(limits.Top + half, limits.Bottom - half)));
        var local = RotatableAnnotationGeometry.Rotate(world, ToRectD(ann.Bounds).Center, -ann.Rotation);
        var previous = ann.Points[0];
        ann.Points[0] = new Vector2((float)local.X, (float)local.Y);
        if (!CalloutFits(ann))
        {
            ann.Points[0] = previous;
            CalloutLayoutError?.Invoke(this, AllowsCanvasExpansion
                ? "The callout outline would extend too far beyond the image."
                : "The callout outline would extend beyond the image.");
            return;
        }
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    private void CommitManualAnnotation(Annotation ann)
    {
        _annotations.Add(ann);
        Select(ann);
        MarkDirty();
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MoveAnnotationBy(Annotation ann, double dx, double dy)
    {
        if (_bitmap is not null && ann.Tool == EditTool.Magnify)
        {
            var center = ToRectD(ann.Bounds).Center;
            dx = Math.Clamp(dx, -center.X, _bitmap.PixelWidth - center.X);
            dy = Math.Clamp(dy, -center.Y, _bitmap.PixelHeight - center.Y);
            if (dx == 0 && dy == 0) return;
        }
        else if (_bitmap is not null && ann.Tool == EditTool.Spotlight)
        {
            var b = ScreenshotAnnotationHitTest.NormalizeBounds(ann.Bounds);
            dx = Math.Clamp(dx, Math.Min(0, -b.Left), Math.Max(0, _bitmap.PixelWidth - b.Right));
            dy = Math.Clamp(dy, Math.Min(0, -b.Top), Math.Max(0, _bitmap.PixelHeight - b.Bottom));
            if (dx == 0 && dy == 0) return;
        }
        else if (_bitmap is not null && (ann.Tool == EditTool.Callout ? ann.Points.Count == 1
            : AllowsCanvasExpansion && ann.Tool.CanOverflowImage()))
        {
            // Callouts always stay inside their limit; other vector annotations stay within the
            // area the canvas can grow into, so the export never cuts them off.
            var visual = ann.Tool == EditTool.Callout
                ? CalloutVisualBounds(ann)
                : AnnotationOverflowMath.VisualBounds(ann.CaptureSnapshot()) ?? default;
            var limits = AnnotationPixelLimits(ann.Tool);
            dx = Math.Clamp(dx, Math.Min(0, limits.Left - visual.Left), Math.Max(0, limits.Right - visual.Right));
            dy = Math.Clamp(dy, Math.Min(0, limits.Top - visual.Top), Math.Max(0, limits.Bottom - visual.Bottom));
        }
        ann.Bounds = new Rect(ann.Bounds.X + dx, ann.Bounds.Y + dy, ann.Bounds.Width, ann.Bounds.Height);
        for (var i = 0; i < ann.Points.Count; i++)
        {
            ann.Points[i] = new Vector2(ann.Points[i].X + (float)dx, ann.Points[i].Y + (float)dy);
        }
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    /// <summary>
    /// Drags <paramref name="handle"/> to <paramref name="pixelPoint"/>, keeping the opposite corner
    /// where it was. With <paramref name="keepsSidesEqual"/> (Shift), a rectangle, ellipse or shape
    /// keeps its sides equal, as when drawing it.
    /// </summary>
    public void ResizeAnnotation(
        Annotation ann,
        Rect originalBounds,
        IReadOnlyList<Vector2> originalPoints,
        double originalFontSize,
        double originalSizeScale,
        TextBoxStyle originalTextBoxStyle,
        AnnotationResizeHandle handle,
        Point pixelPoint,
        bool keepsSidesEqual = false)
    {
        if (ann.Tool == EditTool.Magnify && _bitmap is not null)
        {
            var radius = RotatableAnnotationGeometry.Distance(ToRectD(originalBounds).Center, new(pixelPoint.X, pixelPoint.Y));
            UpdateLens(ann.Lens, radius * 200 / Math.Min(_bitmap.PixelWidth, _bitmap.PixelHeight));
            return;
        }
        if (ann.Tool == EditTool.Spotlight && _bitmap is not null)
        {
            pixelPoint = ClampToOverflowLimits(EditTool.Spotlight, pixelPoint);
        }
        if (ann.Tool == EditTool.Callout && _bitmap is not null)
        {
            var local = RotatableAnnotationGeometry.Rotate(new PointD(pixelPoint.X, pixelPoint.Y),
                ToRectD(originalBounds).Center, -ann.Rotation);
            var leftHandle = handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.BottomLeft;
            var left = leftHandle ? Math.Min(local.X, originalBounds.Right - 1) : originalBounds.Left;
            var right = leftHandle ? originalBounds.Right : Math.Max(local.X, originalBounds.Left + 1);
            if (!CalloutLayout.TryResizeWidth(ann, left, right - left, _bitmap.PixelWidth, _bitmap.PixelHeight,
                CalloutTextMetrics.Measure, InteractiveCalloutFitBounds()))
            {
                CalloutLayoutError?.Invoke(this, CalloutFitError);
                return;
            }
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            return;
        }
        if (ann.Tool == EditTool.Image && ann.ImagePixels is { } image)
        {
            ann.Bounds = ScreenshotImageGeometry.Resize(ToRectD(originalBounds), ann.Rotation,
                handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.BottomLeft,
                handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.TopRight,
                new(pixelPoint.X, pixelPoint.Y), image.Width, image.Height, keepsSidesEqual);
            MarkDirty();
            AnnotationVisualInvalidated?.Invoke(this, ann);
            return;
        }
        var keepsShapeSidesEqual = keepsSidesEqual && ann.Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape or EditTool.Spotlight;
        if (ann.Tool is EditTool.Emoji or EditTool.Pointer || ann.IsRotated)
        {
            ResizeRotatedAboutCenter(
                ann,
                originalBounds,
                originalFontSize,
                originalTextBoxStyle,
                handle,
                pixelPoint,
                keepsShapeSidesEqual);
            return;
        }

        var oppositeX = handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.BottomLeft
            ? originalBounds.Right
            : originalBounds.Left;
        var oppositeY = handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.TopRight
            ? originalBounds.Bottom
            : originalBounds.Top;
        if (keepsShapeSidesEqual)
        {
            var corner = ShapeGeometry.EvenSidedCorner(
                new(oppositeX, oppositeY),
                new(pixelPoint.X, pixelPoint.Y),
                handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.BottomLeft ? -1 : 1,
                handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.TopRight ? -1 : 1);
            pixelPoint = new Point(corner.X, corner.Y);
        }
        var resized = new Rect(
            Math.Min(pixelPoint.X, oppositeX),
            Math.Min(pixelPoint.Y, oppositeY),
            Math.Max(Math.Abs(pixelPoint.X - oppositeX), 1),
            Math.Max(Math.Abs(pixelPoint.Y - oppositeY), 1));
        if (ann.Tool is EditTool.Text or EditTool.Counter)
        {
            var clampedX = handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.BottomLeft
                ? Math.Min(pixelPoint.X, oppositeX - 1)
                : Math.Max(pixelPoint.X, oppositeX + 1);
            var clampedY = handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.TopRight
                ? Math.Min(pixelPoint.Y, oppositeY - 1)
                : Math.Max(pixelPoint.Y, oppositeY + 1);
            var originalDiagonal = Math.Sqrt(
                originalBounds.Width * originalBounds.Width + originalBounds.Height * originalBounds.Height);
            var draggedDiagonal = Math.Sqrt(
                Math.Pow(clampedX - oppositeX, 2) + Math.Pow(clampedY - oppositeY, 2));
            var minimumScale = ann.Tool == EditTool.Text
                ? 10 / Math.Max(originalFontSize, 1)
                : 0.5 / Math.Max(originalSizeScale, 0.001);
            var maximumScale = ann.Tool == EditTool.Text
                ? 200 / Math.Max(originalFontSize, 1)
                : 4 / Math.Max(originalSizeScale, 0.001);
            var scale = Math.Clamp(
                draggedDiagonal / Math.Max(originalDiagonal, 1),
                minimumScale,
                maximumScale);
            var width = originalBounds.Width * scale;
            var height = originalBounds.Height * scale;
            resized = new Rect(
                handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.BottomLeft ? oppositeX - width : oppositeX,
                handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.TopRight ? oppositeY - height : oppositeY,
                width,
                height);
        }

        if (ann.Tool == EditTool.Pen)
        {
            var width = Math.Max(originalBounds.Width, 1);
            var height = Math.Max(originalBounds.Height, 1);
            ann.Points.Clear();
            foreach (var original in originalPoints)
            {
                ann.Points.Add(new Vector2(
                    (float)(resized.Left + ((original.X - originalBounds.Left) / width) * resized.Width),
                    (float)(resized.Top + ((original.Y - originalBounds.Top) / height) * resized.Height)));
            }
            ann.Bounds = resized;
        }
        else if (ann.Tool == EditTool.Text)
        {
            var scale = resized.Width / Math.Max(originalBounds.Width, 1);
            ann.FontSize = Math.Max(8, originalFontSize * scale);
            ann.TextBoxStyle = originalTextBoxStyle.Scale(scale);
            ann.Bounds = new Rect(0, 0, 0, 0);
            UpdateTextBounds(ann);
            var measured = ann.Bounds;
            var measuredOuter = ann.TextBoxStyle.DecoratedBounds(measured);
            var outer = new Rect(
                handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.BottomLeft
                    ? oppositeX - measuredOuter.Width
                    : oppositeX,
                handle is AnnotationResizeHandle.TopLeft or AnnotationResizeHandle.TopRight
                    ? oppositeY - measuredOuter.Height
                    : oppositeY,
                measuredOuter.Width,
                measuredOuter.Height);
            var content = ann.TextBoxStyle.ContentBounds(outer);
            ann.Bounds = new Rect(
                content.X,
                content.Y,
                measured.Width,
                measured.Height);
        }
        else
        {
            ann.Bounds = resized;
            if (ann.Tool == EditTool.Counter)
            {
                ann.SizeScale = originalSizeScale * resized.Width / Math.Max(originalBounds.Width, 1);
            }
        }

        ann.RedactPreview = null;
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    /// <summary>
    /// Resizes a rotated annotation about its center, so the gesture works identically at any
    /// rotation. Most annotations scale uniformly, comparing the dragged corner's distance from
    /// the center with the original corner's. A rectangle, ellipse or shape instead puts its
    /// dragged corner under the pointer in its own frame, so its proportions can change, also
    /// after Shift made it even. With <paramref name="keepsSidesEqual"/>, a shape becomes
    /// even-sided, its corners as far from the center as the pointer.
    /// </summary>
    private void ResizeRotatedAboutCenter(
        Annotation ann,
        Rect originalBounds,
        double originalFontSize,
        TextBoxStyle originalTextBoxStyle,
        AnnotationResizeHandle handle,
        Point pixelPoint,
        bool keepsSidesEqual = false)
    {
        var original = ToRectD(originalBounds);
        var center = original.Center;
        var corners = RotatableAnnotationGeometry.Corners(original, ann.Rotation);
        var originalCorner = corners[handle switch
        {
            AnnotationResizeHandle.TopLeft => 0,
            AnnotationResizeHandle.TopRight => 1,
            AnnotationResizeHandle.BottomLeft => 2,
            _ => 3,
        }];
        var originalDistance = Math.Max(RotatableAnnotationGeometry.Distance(originalCorner, center), 0.5);
        var draggedDistance = RotatableAnnotationGeometry.Distance(new PointD(pixelPoint.X, pixelPoint.Y), center);
        var scale = draggedDistance / originalDistance;

        RectD resized;
        switch (ann.Tool)
        {
            case EditTool.Emoji:
            case EditTool.Pointer:
            {
                var imageWidth = _bitmap?.PixelWidth ?? 1000;
                var imageHeight = _bitmap?.PixelHeight ?? 1000;
                var side = EmojiAnnotationMath.ClampSidePixels(original.Width * scale, imageWidth, imageHeight);
                resized = EmojiAnnotationMath.SquareBounds(center, side);
                break;
            }
            case EditTool.Text:
            {
                scale = Math.Clamp(scale, 10 / Math.Max(originalFontSize, 1), 200 / Math.Max(originalFontSize, 1));
                ann.FontSize = originalFontSize * scale;
                ann.TextBoxStyle = originalTextBoxStyle.Scale(scale);
                // Re-measure so the box matches the new glyph size, then keep the center fixed.
                ann.Bounds = new Rect(0, 0, 0, 0);
                UpdateTextBounds(ann);
                var measured = ann.Bounds;
                var measuredOuter = ann.TextBoxStyle.DecoratedBounds(measured);
                var outer = new Rect(
                    center.X - measuredOuter.Width / 2,
                    center.Y - measuredOuter.Height / 2,
                    measuredOuter.Width,
                    measuredOuter.Height);
                var content = ann.TextBoxStyle.ContentBounds(outer);
                ann.Bounds = new Rect(content.X, content.Y, measured.Width, measured.Height);
                resized = new RectD(ann.Bounds.X, ann.Bounds.Y, ann.Bounds.Width, ann.Bounds.Height);
                break;
            }
            default:
            {
                if (keepsSidesEqual)
                {
                    var side = Math.Max(ShapeGeometry.EvenSideForCornerDistance(draggedDistance), 2);
                    resized = new RectD(center.X - side / 2, center.Y - side / 2, side, side);
                    break;
                }
                if (ann.Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape)
                {
                    resized = ShapeGeometry.RotatedBoundsReaching(original, ann.Rotation, new PointD(pixelPoint.X, pixelPoint.Y));
                    break;
                }
                var minimumScale = Math.Max(2 / Math.Max(original.Width, 1), 2 / Math.Max(original.Height, 1));
                scale = Math.Max(scale, minimumScale);
                var width = original.Width * scale;
                var height = original.Height * scale;
                resized = new RectD(center.X - width / 2, center.Y - height / 2, width, height);
                break;
            }
        }

        ann.Bounds = new Rect(resized.X, resized.Y, resized.Width, resized.Height);
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    public void MoveAnnotationEndpoint(Annotation ann, bool start, Point pixelPoint)
    {
        var (segmentStart, segmentEnd) = Segment(ann);
        if (ann.Points.Count < 2)
        {
            ann.Points.Clear();
            ann.Points.Add(segmentStart);
            ann.Points.Add(segmentEnd);
        }
        ann.Points[start ? 0 : 1] = new Vector2((float)pixelPoint.X, (float)pixelPoint.Y);
        var updatedStart = ann.Points[0];
        var updatedEnd = ann.Points[1];
        ann.Bounds = new Rect(
            Math.Min(updatedStart.X, updatedEnd.X),
            Math.Min(updatedStart.Y, updatedEnd.Y),
            Math.Abs(updatedEnd.X - updatedStart.X),
            Math.Abs(updatedEnd.Y - updatedStart.Y));
        MarkDirty();
        AnnotationVisualInvalidated?.Invoke(this, ann);
    }

    /// <summary>Each rectangle stays editable, but Apply records a single Undo step.</summary>
    public bool ApplySensitiveTextRedactions(DocumentRevision revision, IEnumerable<SensitiveTextSuggestion> approved)
    {
        VerifyAccess();
        if (!CanExport || !IsCurrent(revision)) return false;
        // Suggestions come from the applied frame; place them in the displayed region once.
        var (dx, dy) = ViewToFrame;
        var annotations = approved.Select(suggestion =>
        {
            var annotation = new Annotation();
            annotation.RestoreSnapshot(ScreenshotCropFrame.Translate(
                SensitiveTextDetector.CreateRedaction(suggestion).CaptureSnapshot(), -dx, -dy));
            return annotation;
        }).ToArray();
        if (annotations.Length == 0) return false;
        CancelActiveAnnotation();
        Select(null);
        _history.EndGroup();
        _annotations.AddRange(annotations);
        MarkDirty();
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Undo() => _ = UndoAsync();

    public Task UndoAsync()
    {
        VerifyAccess();
        if (!CanUndo) return Task.CompletedTask;
        if (!ReferenceEquals(_history.Previous.Source, _sourceOwner))
            return SwitchSourceAsync(_history.Previous, () => _history.Undo(), _documentCancellation.Token);
        _isUndoing = true;
        try
        {
            var change = _history.Current.LastSwitch;
            var state = _history.Undo();
            if (change is not null && !ReferenceEquals(change, state.LastSwitch))
                RestoreLook(change.Before);
            else
                ApplyHistory(state);
        }
        finally
        {
            _isUndoing = false;
        }
        return Task.CompletedTask;
    }

    public Task RedoAsync()
    {
        VerifyAccess();
        if (!CanRedo) return Task.CompletedTask;
        if (!ReferenceEquals(_history.Next.Source, _sourceOwner))
            return SwitchSourceAsync(_history.Next, () => _history.Redo(), _documentCancellation.Token);
        _isUndoing = true;
        try
        {
            var previous = _history.Current.LastSwitch;
            var state = _history.Redo();
            if (state.LastSwitch is { } change && !ReferenceEquals(previous, change))
                RestoreLook(change.After);
            else
                ApplyHistory(state);
        }
        finally
        {
            _isUndoing = false;
        }
        return Task.CompletedTask;
    }

    private void ApplyHistory(EditorHistoryState state)
    {
        CancelActiveAnnotation();
        foreach (var existing in _annotations)
        {
            CancelRedactPreview(existing);
            existing.RedactPreview = null;
        }
        var cropChanged = _appliedCrop != state.Crop;
        _appliedCrop = state.Crop;
        // History stores applied-frame coordinates; convert them to the displayed region.
        var (dx, dy) = ScreenshotCropFrame.Offset(OutputRect, _view);
        var old = _annotations.ToHashSet();
        _annotations.Clear();
        foreach (var entry in state.Annotations)
        {
            entry.Annotation.RedactPreview = null;
            entry.Annotation.RestoreSnapshot(ScreenshotCropFrame.Translate(entry.Snapshot, dx, dy));
            _annotations.Add(entry.Annotation);
        }
        if (cropChanged)
        {
            SelectedAnnotation = null;
        }
        else if (SelectedAnnotation is null || !_annotations.Contains(SelectedAnnotation))
        {
            SelectedAnnotation = _annotations.LastOrDefault(a => !old.Contains(a));
        }
        if (SelectedAnnotation is { } selected && (Tool == EditTool.Crop || !IsAnnotationVisible(selected)))
            SelectedAnnotation = null;
        _counterValue = state.NextNumber;
        NotifyEdit();
        if (cropChanged)
        {
            CropChanged?.Invoke(this, EventArgs.Empty);
            BackgroundChanged?.Invoke(this, EventArgs.Empty);
        }
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
        SelectionChanged?.Invoke(this, SelectedAnnotation);
        if (cropChanged) _ = EnsureViewAsync();
    }

    public void DeleteSelected()
    {
        if (SelectedAnnotation is null)
        {
            return;
        }

        CancelRedactPreview(SelectedAnnotation);
        _annotations.Remove(SelectedAnnotation);
        SelectedAnnotation = null;
        MarkDirty();
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
        SelectionChanged?.Invoke(this, null);
    }

    public void DuplicateSelected()
    {
        if (!CanDuplicateSelected || !CanApplyLook || SelectedAnnotation is not { } original) return;
        var index = _annotations.IndexOf(original);
        if (index < 0) return;

        var snapshot = original.CaptureSnapshot();
        var (dx, dy) = ScreenshotCropFrame.DuplicateOffset(snapshot, AnnotationPixelLimits(snapshot.Tool));
        snapshot = ScreenshotCropFrame.Translate(snapshot, dx, dy);
        if (snapshot.Tool == EditTool.Counter) snapshot = snapshot with { Number = _counterValue++ };

        var copy = new Annotation { LastVisibleFill = original.LastVisibleFill };
        copy.RestoreSnapshot(snapshot);
        _annotations.Insert(index + 1, copy);
        Select(copy);
        MarkDirty();
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    // -- Crop -------------------------------------------------------------------------------

    /// <summary>
    /// Commits a crop of the original, in source pixels. <c>null</c> or the full image removes the
    /// crop. A changed frame is one Undo step; annotations, their order and identity are kept and
    /// only clipped. Crop then returns to Select so the same marks can be edited.
    /// </summary>
    public Task ApplyCropAsync(PixelRect? crop)
    {
        VerifyAccess();
        if (!CanExport || _isUndoing) return Task.CompletedTask;
        var next = ScreenshotCropFrame.Normalize(crop, SourcePixelWidth, SourcePixelHeight);
        CancelActiveAnnotation();
        if (next != _appliedCrop)
        {
            _appliedCrop = next;
            SelectedAnnotation = null;
            MarkDirty();
            CropChanged?.Invoke(this, EventArgs.Empty);
            BackgroundChanged?.Invoke(this, EventArgs.Empty);
            SelectionChanged?.Invoke(this, null);
        }
        SetTool(EditTool.Select);
        return Task.CompletedTask;
    }

    /// <summary>The region the canvas should show: the whole original while cropping, otherwise the crop.</summary>
    private PixelRect DesiredView => Tool == EditTool.Crop ? SourceRect : OutputRect;

    /// <summary>
    /// Shows <see cref="DesiredView"/>. Only the latest request installs; the history and the
    /// committed crop never depend on which region is displayed.
    /// </summary>
    private async Task EnsureViewAsync()
    {
        var request = ++_viewRequest;
        if (_isDisposed || _source is null || _sourceOwner is null) return;
        var target = DesiredView;
        if (target == _view)
        {
            _viewFailures = 0;
            return;
        }
        var document = _revision.Current;
        SharedResource<EditorImage>? owner = null;
        SoftwareBitmapSource? preview = null;
        try
        {
            SoftwareBitmap bitmap;
            if (target == SourceRect)
            {
                bitmap = _source;
            }
            else
            {
                using (var lease = _sourceOwner.Acquire())
                {
                    var source = lease.Value.Bitmap;
                    bitmap = await Task.Run(() => CopyRegion(source, target));
                }
                owner = new SharedResource<EditorImage>(new EditorImage(bitmap));
            }
            preview = new SoftwareBitmapSource();
            await SetPreviewBitmapAsync(preview, bitmap);
            if (_isDisposed || request != _viewRequest || !IsSameDocument(document) || DesiredView != target
                || _sourceOwner is null) return;
            InstallView(target, bitmap, owner ?? _sourceOwner, preview);
            owner = null;
            preview = null;
        }
        catch (Exception ex) when (!_isDisposed)
        {
            System.Diagnostics.Debug.WriteLine($"Crop view failed: {ex}");
            if (request != _viewRequest || DesiredView != target) return;
            // Keep the picture and the tool consistent: if the crop can't be shown on its own, stay in
            // Crop over the whole original (the crop is still applied); otherwise keep the current view.
            if (++_viewFailures == 1) SetTool(target == SourceRect ? EditTool.Select : EditTool.Crop);
            ViewSwitchFailed?.Invoke(this, target == SourceRect
                ? "Couldn't show the whole screenshot. Try Crop again."
                : "Couldn't show the cropped image. The crop is still applied; Copy and Save use it.");
        }
        finally
        {
            owner?.Dispose();
            preview?.Dispose();
        }
    }

    private void InstallView(PixelRect view, SoftwareBitmap bitmap, SharedResource<EditorImage> owner, SoftwareBitmapSource preview)
    {
        _viewFailures = 0;
        CancelActiveAnnotation();
        CancelRedactPreviews();
        ResetViewCancellation();
        var (dx, dy) = ScreenshotCropFrame.Offset(_view, view);
        foreach (var annotation in _annotations)
        {
            annotation.RedactPreview = null;
            ScreenshotCropFrame.Translate(annotation, dx, dy);
        }
        if (_imageOwner is not null && !ReferenceEquals(_imageOwner, _sourceOwner)) _imageOwner.Dispose();
        _imageOwner = owner;
        _bitmap = bitmap;
        _view = view;
        var previousPreview = PreviewSource;
        PreviewSource = preview;
        if (SelectedAnnotation is { } selected && !IsAnnotationVisible(selected)) SelectedAnnotation = null;
        RefreshAnnotationOverflow(raiseChanged: false);
        ImageChanged?.Invoke(this, EventArgs.Empty);
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
        SelectionChanged?.Invoke(this, SelectedAnnotation);
        previousPreview?.Dispose();
    }

    /// <summary>Copies one region of a premultiplied BGRA bitmap into a new bitmap of that size.</summary>
    internal static SoftwareBitmap CopyRegion(SoftwareBitmap source, PixelRect region)
    {
        const int bytesPerPixel = 4;
        var sourceStride = source.PixelWidth * bytesPerPixel;
        var pixels = new byte[checked(sourceStride * source.PixelHeight)];
        source.CopyToBuffer(pixels.AsBuffer());
        var rowBytes = region.Width * bytesPerPixel;
        var cropped = new byte[checked(rowBytes * region.Height)];
        for (var row = 0; row < region.Height; row++)
        {
            System.Buffer.BlockCopy(pixels, (region.Y + row) * sourceStride + region.X * bytesPerPixel,
                cropped, row * rowBytes, rowBytes);
        }
        var result = SoftwareBitmap.CreateCopyFromBuffer(cropped.AsBuffer(), BitmapPixelFormat.Bgra8,
            region.Width, region.Height, BitmapAlphaMode.Premultiplied);
        result.DpiX = source.DpiX;
        result.DpiY = source.DpiY;
        return result;
    }

    // -- Win2D baking of annotations ----------------------------------------------------------

    private void VerifyAccess()
    {
        if (!_dispatcherQueue.HasThreadAccess)
        {
            throw new InvalidOperationException("Editor state must be accessed on its owning thread.");
        }
    }

    public EditorRenderSnapshot CaptureRenderSnapshot(int scalePercent = 100, bool includeBackground = true, bool includeLenses = true)
    {
        VerifyAccess();
        if (!CanExport || _imageOwner is null || _sourceOwner is null) throw new InvalidOperationException("No image ready for export.");
        // Copy and Save always use the applied crop, never a crop draft or the region on screen.
        var output = OutputRect;
        var frame = includeBackground
            ? GetExportFrameLayout()
            : ExportFrameLayout.Create(output.Width, output.Height, 0,
                ExportFramePreset.Original, ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center);
        var marks = CaptureHistoryState().Annotations.Select(entry => entry.Snapshot)
            .Where(a => includeLenses || a.Tool != EditTool.Magnify).ToImmutableArray();
        var state = CreateRenderState(marks, frame, scalePercent, includeBackground, includeBackground && AllowsCanvasExpansion);
        return _view == output ? LeaseSnapshot(_imageOwner, state, null) : LeaseSnapshot(_sourceOwner, state, _appliedCrop);
    }

    private ScreenshotRenderState CreateRenderState(ImmutableArray<AnnotationSnapshot> marks, ExportFrameLayout frame,
        int scalePercent, bool includeBackground, bool expand) =>
        new(marks, frame, BgStyle, BgColor, BgColor2, GradientDirectionDegrees, CanvasCornerRadius, CanvasShadow,
            includeBackground, ScreenshotExportSize.Create(frame.FrameSize, scalePercent), ImagePlacement, expand);

    private EditorRenderSnapshot LeaseSnapshot(SharedResource<EditorImage> owner, ScreenshotRenderState state, PixelRect? region)
    {
        var image = owner.Acquire();
        try
        {
            var background = state.IncludeBackground && BgStyle == ExportBackgroundStyle.Image
                ? (_backgroundOwner ?? throw new InvalidOperationException("No background image ready for export.")).Acquire()
                : null;
            return new EditorRenderSnapshot(image, state, Revision, _documentCancellation.Token, background, region);
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    public async Task<SoftwareBitmap> RenderToBitmapAsync(EditorRenderSnapshot snapshot, CancellationToken cancellationToken)
    {
        // The gate bounds GPU work per editor. Workers receive only immutable data and a source
        // lease; replacing/closing the editor cannot dispose the bitmap underneath them.
        await _renderGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RenderSnapshot(snapshot, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _renderGate.Release();
        }
    }

    private static SoftwareBitmap RenderSnapshot(EditorRenderSnapshot snapshot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = snapshot.State;
        var image = snapshot.Image;
        var device = CanvasDevice.GetSharedDevice();
        var fullSource = image.GetCanvasSource(device);
        // Copy just the applied crop first, so blur, pixelation and lenses can't sample beyond it.
        using var regionSource = snapshot.SourceRegion is { } region
            ? CanvasBitmap.CreateFromBytes(device,
                fullSource.GetPixelBytes(region.X, region.Y, region.Width, region.Height),
                region.Width, region.Height, fullSource.Format, fullSource.Dpi, fullSource.AlphaMode)
            : null;
        var source = regionSource ?? fullSource;
        var imgW = (float)source.SizeInPixels.Width;
        var imgH = (float)source.SizeInPixels.Height;
        var frame = state.Frame;
        var corner = (float)state.CornerRadius;
        var outW = (float)frame.FrameSize.Width;
        var outH = (float)frame.FrameSize.Height;

        var annotations = state.Annotations;
        var spotlight = annotations.FirstOrDefault(a => a.Tool == EditTool.Spotlight);
        annotations = annotations.Where(a => a.Tool != EditTool.Spotlight).ToImmutableArray();
        LensRedaction[] redactions = [];
        if (annotations.Any(a => a.Tool == EditTool.Magnify))
        {
            redactions = annotations.Where(a => a.Tool == EditTool.Redact)
                .Select(a => new LensRedaction(NormalizedBounds(a), a.Redaction, a.RedactStyle)).ToArray();
            annotations = annotations.OrderBy(a => a.Tool != EditTool.Magnify).ToImmutableArray();
        }
        annotations = annotations.OrderBy(a => a.Tool == EditTool.Redact && a.RedactStyle == RedactionStyle.Solid).ToImmutableArray();

        // Keep shared uploads alive until the command list has been replayed and released.
        using var images = new ImageBitmapCache(device);
        void DrawMark(CanvasDrawingSession ds, AnnotationSnapshot ann)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ann.Tool == EditTool.Image)
                DrawImageAnnotation(ds, ann, images.Get(ann));
            else
                DrawAnnotation(ds, source, ann, redactions, cancellationToken);
        }

        // Replay the logical-size composition once into the final-sized target.
        using var commands = new CanvasCommandList(device);
        using (var ds = commands.CreateDrawingSession())
        {
            var fullRect = new Rect(0, 0, outW, outH);
            if (state.IncludeBackground && state.BackgroundStyle == ExportBackgroundStyle.Solid)
            {
                ds.FillRectangle(fullRect, state.BackgroundColor);
            }
            else if (state.IncludeBackground && state.BackgroundStyle == ExportBackgroundStyle.Gradient)
            {
                DrawCanvasGradient(ds, fullRect, state.BackgroundColor, state.BackgroundColor2, state.GradientDirectionDegrees);
            }
            else if (state.IncludeBackground && state.BackgroundStyle == ExportBackgroundStyle.Image)
            {
                var background = snapshot.Background
                    ?? throw new InvalidOperationException("The render snapshot has no background image.");
                var bounds = ScreenshotBackgroundLayout.Create(background.Bitmap.PixelWidth,
                    background.Bitmap.PixelHeight, frame.FrameSize, state.ImagePlacement);
                using var clip = CanvasGeometry.CreateRectangle(device, fullRect);
                using (ds.CreateLayer(1f, clip))
                {
                    ds.DrawImage(background.GetCanvasSource(device), bounds,
                        new Rect(0, 0, background.Bitmap.PixelWidth, background.Bitmap.PixelHeight));
                }
            }

            if (!state.IncludeBackground)
            {
                ds.DrawImage(source);
                if (spotlight is not null)
                {
                    DrawSpotlight(ds, spotlight, new Rect(0, 0, outW, outH), new Rect(0, 0, imgW, imgH), 0, source);
                }
                foreach (var ann in annotations)
                {
                    if (!ScreenshotCropFrame.ShouldRender(ann, imgW, imgH, clipsToImage: true)) continue;
                    DrawMark(ds, ann);
                }
            }
            else
            {
                using var cardGeo = CanvasGeometry.CreateRoundedRectangle(
                    device,
                    (float)frame.ImageBounds.X,
                    (float)frame.ImageBounds.Y,
                    imgW,
                    imgH,
                    corner,
                    corner);

                if (state.Shadow > 0)
                {
                    DrawCardShadow(ds, cardGeo, state.Shadow);
                }

                var imageTransform = Matrix3x2.CreateTranslation((float)frame.ImageBounds.X, (float)frame.ImageBounds.Y);
                using (ds.CreateLayer(1f, cardGeo))
                {
                    ds.Transform = imageTransform;
                    ds.DrawImage(source);
                    ds.Transform = Matrix3x2.Identity;
                }

                if (spotlight is not null)
                {
                    DrawSpotlight(ds, spotlight, new Rect(0, 0, outW, outH),
                        new Rect(frame.ImageBounds.X, frame.ImageBounds.Y, imgW, imgH), corner, source);
                }

                foreach (var ann in annotations)
                {
                    var clipsToImage = !(state.AllowsAnnotationOverflow && ann.Tool.CanOverflowImage());
                    if (!ScreenshotCropFrame.ShouldRender(ann, imgW, imgH, clipsToImage)) continue;
                    using var clip = clipsToImage ? ds.CreateLayer(1f, cardGeo) : null;
                    ds.Transform = imageTransform;
                    DrawMark(ds, ann);
                    ds.Transform = Matrix3x2.Identity;
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var size = state.OutputSize;
        using var target = new CanvasRenderTarget(device, size.Width, size.Height, 96);
        using (var ds = target.CreateDrawingSession())
        {
            ds.Clear(Colors.Transparent);
            ds.DrawImage(commands,
                new Rect(0, 0, size.Width, size.Height),
                new Rect(0, 0, size.RenderWidth, size.RenderHeight));
        }

        var rendered = ReadTarget(target, size.Width, size.Height, cancellationToken);
        rendered.DpiX = image.Bitmap.DpiX;
        rendered.DpiY = image.Bitmap.DpiY;
        return rendered;
    }

    private static void DrawCanvasGradient(CanvasDrawingSession ds, Rect frame, Color first, Color second, double direction)
    {
        var endpoints = ScreenshotGradientMath.Endpoints(direction, frame.Width, frame.Height);
        using var brush = new CanvasLinearGradientBrush(ds.Device, first, second)
        {
            StartPoint = new Vector2((float)(endpoints.Start.X * frame.Width), (float)(endpoints.Start.Y * frame.Height)),
            EndPoint = new Vector2((float)(endpoints.End.X * frame.Width), (float)(endpoints.End.Y * frame.Height)),
        };
        ds.FillRectangle(frame, brush);
    }

    private static void DrawCardShadow(CanvasDrawingSession ds, CanvasGeometry card, double radius)
    {
        using var shadowList = new CanvasCommandList(ds.Device);
        using (var shadowSession = shadowList.CreateDrawingSession())
        {
            shadowSession.FillGeometry(card, Colors.Black);
        }
        using var shadow = new ShadowEffect
        {
            Source = shadowList,
            BlurAmount = (float)radius,
            ShadowColor = Color.FromArgb(120, 0, 0, 0),
        };
        ds.DrawImage(shadow, new Vector2(0, (float)(radius * 0.35)));
    }

    /// <summary>
    /// Flattens annotations onto premultiplied BGRA pixels without a live editor, using the same
    /// drawing code as editor export. Used by agent automation (<c>editor.annotate</c>).
    /// </summary>
    internal static Task<SoftwareBitmap> RenderAnnotationsAsync(
        byte[] premultipliedBgra,
        int width,
        int height,
        ImmutableArray<AnnotationSnapshot> annotations,
        CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bitmap = SoftwareBitmap.CreateCopyFromBuffer(premultipliedBgra.AsBuffer(),
                BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
            var frame = ExportFrameLayout.Create(width, height, 0,
                ExportFramePreset.Original, ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center);
            var state = new ScreenshotRenderState(
                annotations,
                frame,
                ExportBackgroundStyle.Transparent,
                Colors.Transparent,
                Colors.Transparent,
                0,
                0,
                0,
                false,
                ScreenshotExportSize.Create(frame.FrameSize, 100));
            using var owner = new SharedResource<EditorImage>(new EditorImage(bitmap));
            using var snapshot = new EditorRenderSnapshot(owner.Acquire(), state, default, cancellationToken);
            return RenderSnapshot(snapshot, cancellationToken);
        }, cancellationToken);

    private static SoftwareBitmap ReadTarget(CanvasRenderTarget target, int width, int height, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pixels = target.GetPixelBytes();
        cancellationToken.ThrowIfCancellationRequested();
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(),
            BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
    }

    // -- Redaction ----------------------------------------------------------------------------

    private static float BlurAmountFor(RedactionLevel level) => level switch
    {
        RedactionLevel.Light => 6f,
        RedactionLevel.Medium => 12f,
        RedactionLevel.Heavy => 22f,
        _ => 12f,
    };

    private static int PixelSizeFor(RedactionLevel level) => level switch
    {
        RedactionLevel.Light => 8,
        RedactionLevel.Medium => 16,
        RedactionLevel.Heavy => 28,
        _ => 16,
    };

    /// <summary>
    /// Ensures <paramref name="ann"/> has an up-to-date blurred/pixelated preview bitmap for live
    /// display. Committed redactions get a real preview computed off the UI thread; the
    /// in-progress drag (<see cref="ActiveAnnotation"/>) is left to the caller's lightweight
    /// frosted-rectangle fallback since recomputing the blur every pointer move is too costly.
    /// </summary>
    public void EnsureRedactPreview(Annotation ann)
    {
        VerifyAccess();
        if (ann.RedactStyle == RedactionStyle.Solid)
        {
            CancelRedactPreview(ann);
            ann.RedactPreview = null;
            return; // Canvas draws solid black directly; no worker/readback needed.
        }
        if (!CanExport || _imageOwner is null || !_annotations.Contains(ann)
            || ReferenceEquals(ann, ActiveAnnotation))
        {
            return;
        }

        var b = NormalizedBounds(ann);
        if (b.Width < 1 || b.Height < 1)
        {
            ann.RedactPreview = null;
            return;
        }

        // Reuse the cached preview when nothing relevant changed.
        if (ann.RedactPreview is not null
            && ann.RedactPreviewLevel == ann.Redaction
            && ann.RedactPreviewStyle == ann.RedactStyle
            && ann.RedactPreviewBounds == b)
        {
            return;
        }

        ann.RedactPreview = null;
        if (_previewRequests.TryGetValue(ann, out var pending))
        {
            if (pending.Revision == _revision.Current && pending.Bounds == b
                && pending.Level == ann.Redaction && pending.Style == ann.RedactStyle) return;
            pending.Cancellation.Cancel();
        }

        var request = new RedactPreviewRequest(b, ann.Redaction, ann.RedactStyle, _revision.Current,
            CancellationTokenSource.CreateLinkedTokenSource(_viewCancellation.Token));
        _previewRequests[ann] = request;
        _ = GenerateRedactPreviewAsync(ann, request, _imageOwner.Acquire());
    }

    private sealed record RedactPreviewRequest(
        Rect Bounds, RedactionLevel Level, RedactionStyle Style,
        DocumentRevision Revision, CancellationTokenSource Cancellation);

    private void CancelRedactPreview(Annotation ann)
    {
        if (_previewRequests.Remove(ann, out var request)) request.Cancellation.Cancel();
    }

    private bool IsCurrentPreview(Annotation ann, RedactPreviewRequest request) =>
        IsCurrent(request.Revision, request.Cancellation.Token)
        && _annotations.Contains(ann)
        && NormalizedBounds(ann) == request.Bounds
        && ann.Redaction == request.Level && ann.RedactStyle == request.Style
        && _previewRequests.TryGetValue(ann, out var current) && ReferenceEquals(current, request);

    private async Task GenerateRedactPreviewAsync(
        Annotation ann, RedactPreviewRequest request, SharedResource<EditorImage>.Lease image)
    {
        using (image)
        using (request.Cancellation)
        {
            var token = request.Cancellation.Token;
            try
            {
                await _renderGate.WaitAsync(token).ConfigureAwait(false);
                SoftwareBitmap bitmap;
                try
                {
                    bitmap = await Task.Run(() => RenderRedactPreview(image.Value, request.Bounds,
                        request.Level, request.Style, token), token).ConfigureAwait(false);
                }
                finally
                {
                    _renderGate.Release();
                }

                using (bitmap)
                {
                    await OnOwningThreadAsync(async () =>
                    {
                        if (!IsCurrentPreview(ann, request)) return;
                        var preview = new SoftwareBitmapSource();
                        var published = false;
                        try
                        {
                            await preview.SetBitmapAsync(bitmap);
                            if (!IsCurrentPreview(ann, request)) return;
                            ann.RedactPreview = preview;
                            ann.RedactPreviewBounds = request.Bounds;
                            ann.RedactPreviewLevel = request.Level;
                            ann.RedactPreviewStyle = request.Style;
                            published = true;
                            AnnotationVisualInvalidated?.Invoke(this, ann);
                        }
                        finally
                        {
                            if (!published) preview.Dispose();
                        }
                    }).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || _isDisposed)
            {
                // Superseded requests keep their leases until their worker finishes.
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Redact preview failed: {ex}");
            }
            finally
            {
                try
                {
                    await OnOwningThreadAsync(() =>
                    {
                        if (_previewRequests.TryGetValue(ann, out var current) && ReferenceEquals(current, request))
                        {
                            _previewRequests.Remove(ann);
                            // An unrelated edit can invalidate work without redrawing this annotation.
                            // Ask the canvas for the latest preview only after the stale worker drains.
                            if (IsSameDocument(request.Revision) && !IsCurrent(request.Revision) && _annotations.Contains(ann))
                                AnnotationVisualInvalidated?.Invoke(this, ann);
                        }
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_isDisposed)
                {
                    // Dispatcher shutdown: closure already cleared the pending requests.
                }
            }
        }
    }

    private Task OnOwningThreadAsync(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await action();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        }))
        {
            completion.SetCanceled();
        }
        return completion.Task;
    }

    private static SoftwareBitmap RenderRedactPreview(
        EditorImage image, Rect bounds, RedactionLevel level, RedactionStyle style, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var device = CanvasDevice.GetSharedDevice();
        var source = image.GetCanvasSource(device);
        var w = checked((int)Math.Round(bounds.Width));
        var h = checked((int)Math.Round(bounds.Height));
        var srcRect = new Rect(bounds.X, bounds.Y, w, h);
        using var target = new CanvasRenderTarget(device, w, h, 96);
        using (var ds = target.CreateDrawingSession())
        {
            ds.Clear(Colors.Transparent);
            using var effect = BuildRedactEffect(source, srcRect, level, style);
            ds.DrawImage(effect, new Rect(0, 0, w, h), srcRect);
        }
        return ReadTarget(target, w, h, token);
    }

    private static ICanvasImage BuildRedactEffect(ICanvasImage source, Rect region, RedactionLevel level, RedactionStyle style)
    {
        if (style == RedactionStyle.Solid)
        {
            return new ColorSourceEffect { Color = Colors.Black };
        }

        var crop = new CropEffect { Source = source, SourceRectangle = region };
        // Clamp the edges so the effect doesn't pull transparency in from outside the crop.
        var border = new BorderEffect
        {
            Source = crop,
            ExtendX = CanvasEdgeBehavior.Clamp,
            ExtendY = CanvasEdgeBehavior.Clamp,
        };

        if (style == RedactionStyle.Pixelate)
        {
            // Win2D has no pixelate effect: downscale (linear) then upscale (nearest-neighbor)
            // about the region center so the geometry is unchanged but the detail is quantized
            // into blocks.
            float size = PixelSizeFor(level);
            var center = new Vector2(
                (float)(region.X + region.Width / 2),
                (float)(region.Y + region.Height / 2));
            var down = new ScaleEffect
            {
                Source = border,
                Scale = new Vector2(1f / size, 1f / size),
                CenterPoint = center,
                InterpolationMode = CanvasImageInterpolation.Linear,
            };
            return new ScaleEffect
            {
                Source = down,
                Scale = new Vector2(size, size),
                CenterPoint = center,
                InterpolationMode = CanvasImageInterpolation.NearestNeighbor,
            };
        }

        return new GaussianBlurEffect
        {
            Source = border,
            BlurAmount = BlurAmountFor(level),
            BorderMode = EffectBorderMode.Hard,
        };
    }

    private static void DrawRedaction(CanvasDrawingSession ds, CanvasBitmap source, AnnotationSnapshot ann) =>
        DrawRedaction(ds, source, new LensRedaction(NormalizedBounds(ann), ann.Redaction, ann.RedactStyle));

    private static void DrawRedaction(CanvasDrawingSession ds, CanvasBitmap source, LensRedaction redaction,
        ICanvasImage? lensEffectSource = null)
    {
        // Like magnification, mask every touched physical pixel. A mapped redaction can
        // straddle an image edge or be less than a pixel wide; never silently drop it.
        var b = redaction.Bounds;
        var left = Math.Max(0, Math.Floor(b.Left));
        var top = Math.Max(0, Math.Floor(b.Top));
        var right = Math.Min(source.SizeInPixels.Width, Math.Ceiling(b.Right));
        var bottom = Math.Min(source.SizeInPixels.Height, Math.Ceiling(b.Bottom));
        if (right <= left || bottom <= top) return;
        var rect = new Rect(left, top, right - left, bottom - top);
        if (lensEffectSource is not null) ds.FillRectangle(rect, Colors.Black);
        using var effect = BuildRedactEffect(lensEffectSource ?? source, rect, redaction.Level, redaction.Style);
        ds.DrawImage(effect, rect, rect);
    }

    /// <summary>A redaction as a lens must see it: drawn exactly as the export draws it.</summary>
    internal readonly record struct LensRedaction(Rect Bounds, RedactionLevel Level, RedactionStyle Style)
    {
        public bool IntersectsSample(Rect region) => region.Width > 0 && region.Height > 0
            && Bounds.Left < region.Right && region.Left < Bounds.Right
            && Bounds.Top < region.Bottom && region.Top < Bounds.Bottom;

        public bool SharesPixelsWith(Rect area) =>
            Math.Floor(Bounds.Left) < Math.Ceiling(area.Right) && Math.Floor(area.Left) < Math.Ceiling(Bounds.Right)
            && Math.Floor(Bounds.Top) < Math.Ceiling(area.Bottom) && Math.Floor(area.Top) < Math.Ceiling(Bounds.Bottom);
    }

    internal sealed record LensPreview(Rect Bounds, MagnifyLens Lens, int Side, LensRedaction[] Redactions,
        CancellationToken Document, bool IsInteractive)
    {
        public Rect? SampleRegion { get; init; }
        public LensRedaction[] SampledRedactions => SampleRegion is { } region ? LensRedactionsForRegion(Redactions, region) : Redactions;

        public bool SameSource(LensPreview other) => Document == other.Document && Redactions.AsSpan().SequenceEqual(other.Redactions);
        public bool SameSampleRedactions(LensPreview other) => Document == other.Document
            && (SameSource(other) && SampleRegion == other.SampleRegion
                || SampledRedactions.AsSpan().SequenceEqual(other.SampledRedactions));

        public bool ShouldPauseForRedactionDrag(LensPreview? previous, bool alreadyPaused) =>
            alreadyPaused || (previous is null ? SampledRedactions.Length > 0 : !SameSampleRedactions(previous));

        public bool CanUseCompletedFrame(LensPreview completed) =>
            !Document.IsCancellationRequested && (ReferenceEquals(this, completed)
                || (IsInteractive && completed.IsInteractive && Side == completed.Side && Lens == completed.Lens
                    && Bounds.Width == completed.Bounds.Width && Bounds.Height == completed.Bounds.Height
                    && SameSource(completed)));
    }

    internal LensPreview CaptureLensPreview(Annotation ann)
    {
        var redactions = _annotations.Where(a => a.Tool == EditTool.Redact);
        if (ActiveAnnotation is { Tool: EditTool.Redact } drawing) redactions = redactions.Append(drawing);
        var interactive = _isLayoutFrozen && ReferenceEquals(ann, SelectedAnnotation);
        var limit = interactive ? 512 : 2048;
        var side = Math.Min(limit, (int)Math.Ceiling(MagnifyLens.VisualBounds(ann.Bounds).Width));
        var region = ann.Lens.SampleRegion(ann.Bounds, _bitmap?.PixelWidth ?? 0, _bitmap?.PixelHeight ?? 0);
        return new(ann.Bounds, ann.Lens, side,
            redactions.Select(a => new LensRedaction(NormalizedBounds(a), a.Redaction, a.RedactStyle)).ToArray(),
            _viewCancellation.Token, interactive) { SampleRegion = region };
    }

    private static LensRedaction[] LensRedactionsForRegion(LensRedaction[] redactions, Rect region)
    {
        var touching = redactions.Where(r => r.IntersectsSample(region)).ToArray();
        var effects = touching.Where(r => r.Style != RedactionStyle.Solid).ToArray();
        return redactions.Where(r => r.IntersectsSample(region)
            || (r.Style == RedactionStyle.Solid && effects.Any(effect => r.SharesPixelsWith(effect.Bounds)))).ToArray();
    }

    internal async Task<byte[]> RenderLensPreviewAsync(LensPreview request)
    {
        // A request from an earlier view must not read the bitmap that replaced it.
        request.Document.ThrowIfCancellationRequested();
        if (IsReframing || _imageOwner is null) throw new OperationCanceledException(request.Document);
        using var image = _imageOwner.Acquire();
        var token = request.Document;
        await _renderGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RenderLens(image.Value.GetCanvasSource(CanvasDevice.GetSharedDevice()),
                request.Bounds, request.Lens, request.Side, request.Redactions, token), token).ConfigureAwait(false);
        }
        finally
        {
            _renderGate.Release();
        }
    }

    private static byte[] RenderLens(CanvasBitmap source, Rect bounds, MagnifyLens lens, int side,
        LensRedaction[] redactions, CancellationToken token)
    {
        var size = source.SizeInPixels;
        var region = lens.SampleRegion(bounds, (int)size.Width, (int)size.Height);
        // A lens past the image (or the applied crop) has nothing to read; its glass renders empty.
        if (region.Width < 1 || region.Height < 1) return lens.Render([], region, bounds, side, token);
        // Apply every redaction, whatever the annotation order, before the lens resamples anything:
        // the lens magnifies what the export shows, never the pixels a redaction hides.
        var touching = redactions.Where(r => r.IntersectsSample(region)).ToArray();
        if (touching.Length == 0)
        {
            return lens.Render(source.GetPixelBytes((int)region.X, (int)region.Y, (int)region.Width, (int)region.Height),
                region, bounds, side, token);
        }
        var effects = touching.Where(r => r.Style != RedactionStyle.Solid).ToArray();
        var solids = LensRedactionsForRegion(redactions, region).Where(r => r.Style == RedactionStyle.Solid).ToArray();
        // Effects may read past the lens bounds. Cover solids in their input before filtering.
        using var masked = solids.Length > 0 && effects.Length > 0
            ? new CanvasRenderTarget(source.Device, (float)size.Width, (float)size.Height, 96) : null;
        if (masked is not null)
        {
            using var ds = masked.CreateDrawingSession();
            ds.Clear(Colors.Transparent);
            ds.DrawImage(source);
            foreach (var solid in solids) DrawRedaction(ds, source, solid);
        }
        using var target = new CanvasRenderTarget(source.Device, (float)region.Width, (float)region.Height, 96);
        using (var ds = target.CreateDrawingSession())
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation((float)-region.X, (float)-region.Y);
            ds.DrawImage(source, region, region);
            foreach (var redaction in effects) DrawRedaction(ds, source, redaction, (ICanvasImage?)masked ?? source);
            foreach (var solid in solids) DrawRedaction(ds, source, solid);
        }
        token.ThrowIfCancellationRequested();
        return lens.Render(target.GetPixelBytes(), region, bounds, side, token);
    }

    /// <summary>
    /// Tints <paramref name="canvas"/> (with the background) or the rounded image card (without it)
    /// minus the opening. Without the background the tint also follows <paramref name="image"/>'s
    /// alpha, so transparent screenshot pixels stay transparent.
    /// </summary>
    private static void DrawSpotlight(CanvasDrawingSession ds, AnnotationSnapshot ann, Rect canvas, Rect imageRect,
        float corner, CanvasBitmap image)
    {
        var style = ann.Spotlight.Sanitized();
        if (style.Opacity <= 0 || !SpotlightGeometry.IsVisible(ann.Bounds, imageRect.Width, imageRect.Height)) return;
        // The whole opening, not its clamped bounds: a cropped circle stays part of that circle.
        var opening = SpotlightGeometry.OpeningInOutput(ann.Bounds, imageRect, 1);
        var device = ds.Device;
        using var outer = style.IncludeBackground
            ? CanvasGeometry.CreateRectangle(device, canvas)
            : CanvasGeometry.CreateRoundedRectangle(device, imageRect, corner, corner);
        using var hole = style.Shape == SpotlightShape.Ellipse
            ? CanvasGeometry.CreateEllipse(device,
                (float)(opening.X + opening.Width / 2), (float)(opening.Y + opening.Height / 2),
                (float)(opening.Width / 2), (float)(opening.Height / 2))
            : CanvasGeometry.CreateRectangle(device, opening);
        using var dim = outer.CombineWith(hole, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
        var tint = Color.FromArgb((byte)Math.Round(style.Opacity * 255), style.Color.R, style.Color.G, style.Color.B);
        if (style.IncludeBackground)
        {
            ds.FillGeometry(dim, tint);
            return;
        }

        using var alpha = new CanvasImageBrush(device, image)
        {
            SourceRectangle = new Rect(0, 0, imageRect.Width, imageRect.Height),
            Transform = Matrix3x2.CreateTranslation((float)imageRect.X, (float)imageRect.Y),
        };
        using (ds.CreateLayer(alpha))
        {
            ds.FillGeometry(dim, tint);
        }
    }

    private static void DrawAnnotation(CanvasDrawingSession ds, CanvasBitmap source, AnnotationSnapshot ann,
        LensRedaction[] redactions, CancellationToken token)
    {
        if (ann.Tool == EditTool.Spotlight)
        {
            return;
        }

        if (ann.Tool == EditTool.Magnify)
        {
            var bounds = MagnifyLens.VisualBounds(ann.Bounds);
            var side = (int)Math.Ceiling(bounds.Width);
            var pixels = RenderLens(source, ann.Bounds, ann.Lens, side, redactions, token);
            using var bitmap = CanvasBitmap.CreateFromBytes(ds, pixels, side, side,
                Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
            ds.DrawImage(bitmap, bounds, new Rect(0, 0, side, side));
        }
        else if (ann.Tool == EditTool.Redact)
        {
            DrawRedaction(ds, source, ann);
        }
        else
        {
            DrawAnnotationToSession(ds, ann);
        }
    }

    private static void DrawAnnotationToSession(CanvasDrawingSession ds, AnnotationSnapshot ann)
    {
        if (ann.Tool == EditTool.Spotlight) return;
        if (ann.Tool == EditTool.Pointer)
        {
            DrawPointer(ds, ann);
            return;
        }

        var color = ann.Color;
        var thickness = (float)ann.Thickness;

        // Rotated shapes/text draw through a rotation about their center composed with whatever
        // transform the export path already applied (e.g. the padded-frame translation).
        var previousTransform = ds.Transform;
        if (ann.IsRotated)
        {
            var b = ann.Tool == EditTool.Text
                ? ann.TextBoxStyle.DecoratedBounds(ann.Bounds)
                : NormalizedBounds(ann);
            var center = new Vector2((float)(b.X + b.Width / 2), (float)(b.Y + b.Height / 2));
            ds.Transform = Matrix3x2.CreateRotation((float)(ann.Rotation * Math.PI / 180.0), center) * previousTransform;
        }

        try
        {
            DrawAnnotationCore(ds, ann, color, thickness);
        }
        finally
        {
            ds.Transform = previousTransform;
        }
    }

    internal sealed class ImageBitmapCache(CanvasDevice device) : IDisposable
    {
        private readonly Dictionary<ScreenshotBackgroundPixels, CanvasBitmap> _bitmaps = new(ReferenceEqualityComparer.Instance);

        public CanvasBitmap Get(AnnotationSnapshot ann)
        {
            var pixels = ann.ImagePixels ?? throw new InvalidDataException("Missing image annotation pixels.");
            if (!_bitmaps.TryGetValue(pixels, out var bitmap))
            {
                bitmap = ImageBitmap(device, ann);
                _bitmaps.Add(pixels, bitmap);
            }
            return bitmap;
        }

        public void Dispose()
        {
            foreach (var bitmap in _bitmaps.Values) bitmap.Dispose();
            _bitmaps.Clear();
        }
    }

    internal static CanvasBitmap ImageBitmap(ICanvasResourceCreator resources, AnnotationSnapshot ann)
    {
        var pixels = ann.ImagePixels ?? throw new InvalidDataException("Missing image annotation pixels.");
        return CanvasBitmap.CreateFromBytes(resources, pixels.BgraPixels, pixels.Width, pixels.Height,
            Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
    }

    internal static void DrawImageAnnotation(CanvasDrawingSession ds, AnnotationSnapshot ann, CanvasBitmap bitmap)
    {
        var appearance = ann.ImageAppearance;
        if (appearance.Opacity <= 0) return;
        var bounds = ann.Bounds;
        var radius = (float)ShapeGeometry.ClampCornerRadius(appearance.CornerRadius, bounds.Width, bounds.Height);
        using var body = new CanvasCommandList(ds.Device);
        using (var layer = body.CreateDrawingSession())
        {
            if (ann.IsRotated)
            {
                var center = new Vector2((float)(bounds.X + bounds.Width / 2), (float)(bounds.Y + bounds.Height / 2));
                layer.Transform = Matrix3x2.CreateRotation((float)(ann.Rotation * Math.PI / 180), center);
            }
            // ShadowEffect replays the body. A recorded Direct2D clip layer cannot be used twice
            // concurrently, so draw the bitmap as a rounded fill instead.
            using var brush = new CanvasImageBrush(ds.Device, bitmap)
            {
                Transform = Matrix3x2.CreateScale((float)(bounds.Width / bitmap.Bounds.Width), (float)(bounds.Height / bitmap.Bounds.Height))
                    * Matrix3x2.CreateTranslation((float)bounds.X, (float)bounds.Y),
            };
            layer.FillRoundedRectangle(bounds, radius, radius, brush);
        }
        var shadow = appearance.DropShadow;
        DrawShadowedBody(ds, body, appearance.Opacity,
            new PointerShadow(shadow.Enabled, shadow.Opacity, shadow.Blur, shadow.OffsetX, shadow.OffsetY));
    }

    /// <summary>Builds a pointer outline fitted into <paramref name="bounds"/>.</summary>
    internal static CanvasGeometry PointerOutlineGeometry(ICanvasResourceCreator resources, PointerStyle style, Rect bounds)
    {
        var fit = PointerGeometry.Fit(ToRectD(bounds));
        var points = PointerGeometry.Outline(style)
            .Select(p => new Vector2((float)(fit.X + p.X * fit.Width), (float)(fit.Y + p.Y * fit.Height)))
            .ToArray();
        return CanvasGeometry.CreatePolygon(resources, points);
    }

    // The pointer draws fill then stroke into one layer so opacity applies to the whole cursor,
    // and its shadow offset stays screen-aligned when rotated, matching the macOS export.
    private static void DrawPointer(CanvasDrawingSession ds, AnnotationSnapshot ann)
    {
        var pointer = ann.Pointer ?? PointerAppearance.Default;
        var bounds = NormalizedBounds(ann);
        if (bounds.Width <= 0 || bounds.Height <= 0 || pointer.Opacity <= 0)
        {
            return;
        }

        using var body = new CanvasCommandList(ds.Device);
        using (var bodySession = body.CreateDrawingSession())
        {
            if (ann.IsRotated)
            {
                var center = new Vector2((float)(bounds.X + bounds.Width / 2), (float)(bounds.Y + bounds.Height / 2));
                bodySession.Transform = Matrix3x2.CreateRotation((float)(ann.Rotation * Math.PI / 180.0), center);
            }
            using var outline = PointerOutlineGeometry(ds, pointer.Style, bounds);
            bodySession.FillGeometry(outline, pointer.Fill);
            if (pointer.StrokeWidth > 0 && pointer.Stroke.A > 0)
            {
                using var strokeStyle = new CanvasStrokeStyle { LineJoin = CanvasLineJoin.Round };
                bodySession.DrawGeometry(outline, pointer.Stroke, (float)pointer.StrokeWidth, strokeStyle);
            }
        }

        DrawShadowedBody(ds, body, pointer.Opacity, pointer.Shadow);
    }

    private static void DrawShadowedBody(CanvasDrawingSession ds, CanvasCommandList body, double opacity, PointerShadow shadow)
    {
        using var layer = opacity < 1 ? ds.CreateLayer((float)Math.Clamp(opacity, 0, 1)) : null;
        if (shadow.Enabled && shadow.Opacity > 0)
        {
            using var effect = new ShadowEffect
            {
                Source = body,
                BlurAmount = (float)Math.Max(0, shadow.Blur / 2),
                ShadowColor = Color.FromArgb((byte)Math.Round(Math.Clamp(shadow.Opacity, 0, 1) * 255), 0, 0, 0),
            };
            ds.DrawImage(effect, new Vector2((float)shadow.OffsetX, (float)shadow.OffsetY));
        }
        ds.DrawImage(body);
    }

    private static ICanvasBrush StrokePaint(CanvasDrawingSession ds, AnnotationSnapshot ann, Color color) =>
        MarkPaint(ds, ann, color, ann.StrokeGradient ?? ann.Gradient?.Expand());

    private static ICanvasBrush MarkPaint(CanvasDrawingSession ds, AnnotationSnapshot ann, Color color, AnnotationGradient? gradient)
    {
        if (gradient is null) return new CanvasSolidColorBrush(ds, color);
        var bounds = NormalizedBounds(ann);
        var (start, end) = ann.Tool.UsesOutline() ? Segment(ann)
            : (new Vector2((float)bounds.X, (float)bounds.Y), new Vector2((float)bounds.Right, (float)bounds.Bottom));
        (start, end) = AnnotationGradient.VectorAxis(start, end, gradient.Angle, ann.Tool.UsesOutline() ? ann.Thickness : 0);
        var stops = gradient.Stops();
        return new CanvasLinearGradientBrush(ds, stops.Start, stops.End)
        {
            StartPoint = start, EndPoint = end, Opacity = color.A / 255f,
        };
    }

    private static void DrawAnnotationCore(CanvasDrawingSession ds, AnnotationSnapshot ann, Color color, float thickness)
    {
        switch (ann.Tool)
        {
            case EditTool.Rectangle:
            {
                var b = NormalizedBounds(ann);
                var radius = (float)ShapeGeometry.ClampCornerRadius(ann.CornerRadius, b.Width, b.Height);
                if (ann.FillColor.A > 0)
                {
                    using var fill = MarkPaint(ds, ann, ann.FillColor, ann.FillGradient);
                    if (radius > 0) ds.FillRoundedRectangle(b, radius, radius, fill);
                    else ds.FillRectangle((float)b.X, (float)b.Y, (float)b.Width, (float)b.Height, fill);
                }
                var ring = StrokeAlignmentGeometry.RectangleRing(
                    new RectD(b.X, b.Y, b.Width, b.Height), thickness, ann.StrokeAlignment, ann.LineJoin);
                using (var ringGeometry = radius > 0
                    ? CreateRoundedRingGeometry(ds, new RectD(b.X, b.Y, b.Width, b.Height), radius, ring)
                    : CreateRingGeometry(ds, ring))
                {
                    using var ink = StrokePaint(ds, ann, color);
                    ds.FillGeometry(ringGeometry, ink);
                }
                break;
            }
            case EditTool.Shape:
            {
                var b = NormalizedBounds(ann);
                var outline = ShapeGeometry.Outline(ann.Shape, new RectD(b.X, b.Y, b.Width, b.Height), ann.ShapeOptions);
                using var ink = StrokePaint(ds, ann, color);
                using var geometry = CreateShapeGeometry(ds, outline);
                if (!outline.IsClosed)
                {
                    // Open shapes have no cap choice: both ends are round, as in Studio.
                    using var openStyle = new CanvasStrokeStyle
                    {
                        StartCap = CanvasCapStyle.Round,
                        EndCap = CanvasCapStyle.Round,
                        LineJoin = ToCanvasJoin(ann.LineJoin),
                        MiterLimit = (float)ShapeGeometry.MiterLimit,
                    };
                    ds.DrawGeometry(geometry, ink, thickness, openStyle);
                    break;
                }
                if (ann.FillColor.A > 0)
                {
                    using var fill = MarkPaint(ds, ann, ann.FillColor, ann.FillGradient);
                    ds.FillGeometry(geometry, fill);
                }
                DrawAlignedGeometryStroke(ds, geometry, ink, thickness, ann.StrokeAlignment, ann.LineJoin);
                break;
            }
            case EditTool.Ellipse:
            {
                var b = NormalizedBounds(ann);
                if (ann.FillColor.A > 0)
                {
                    using var fill = MarkPaint(ds, ann, ann.FillColor, ann.FillGradient);
                    ds.FillEllipse(
                        (float)(b.X + b.Width / 2),
                        (float)(b.Y + b.Height / 2),
                        (float)(b.Width / 2),
                        (float)(b.Height / 2),
                        fill);
                }
                using var ink = StrokePaint(ds, ann, color);
                DrawAlignedEllipseStroke(ds, b, ink, thickness, ann.StrokeAlignment);
                break;
            }
            case EditTool.Line:
            {
                var (start, end) = Segment(ann);
                var outline = LineGeometry.Outline(ToPoint(start), ToPoint(end), thickness, ann.StartCap, ann.EndCap);
                DrawBodyWithOutline(ds, outline, color, ann);
                break;
            }
            case EditTool.Arrow:
            {
                DrawArrowToSession(ds, ann, color, thickness);
                break;
            }
            case EditTool.Pen:
            {
                var outline = PenGeometry.Outline(ann.Points.Select(p => new PointD(p.X, p.Y)).ToArray(), ann.Thickness);
                if (outline.Count < 3)
                {
                    break;
                }
                // Quadratic curves through each pair of points' midpoints keep the edge from looking faceted.
                using var pb = new CanvasPathBuilder(ds.Device);
                pb.SetFilledRegionDetermination(CanvasFilledRegionDetermination.Winding);
                pb.BeginFigure(ToVector2(outline[0]));
                for (var i = 0; i < outline.Count; i++)
                {
                    var point = outline[i];
                    var next = outline[(i + 1) % outline.Count];
                    pb.AddQuadraticBezier(ToVector2(point), ToVector2(new PointD((point.X + next.X) / 2, (point.Y + next.Y) / 2)));
                }
                pb.EndFigure(CanvasFigureLoop.Closed);
                using var geometry = CanvasGeometry.CreatePath(pb);
                ds.FillGeometry(geometry, color);
                break;
            }
            case EditTool.Text:
            {
                var box = ann.TextBoxStyle.DecoratedBounds(ann.Bounds);
                var cornerRadius = (float)Math.Min(
                    ann.TextBoxStyle.CornerRadius,
                    Math.Min(box.Width, box.Height) / 2);
                if (ann.TextBoxStyle.BackgroundColor.A > 0)
                {
                    ds.FillRoundedRectangle(box, cornerRadius, cornerRadius, ann.TextBoxStyle.BackgroundColor);
                }
                if (ann.TextBoxStyle.BorderWidth > 0 && ann.TextBoxStyle.BorderColor.A > 0)
                {
                    var halfBorder = ann.TextBoxStyle.BorderWidth / 2;
                    var strokeBox = new Rect(
                        box.X + halfBorder,
                        box.Y + halfBorder,
                        Math.Max(0, box.Width - ann.TextBoxStyle.BorderWidth),
                        Math.Max(0, box.Height - ann.TextBoxStyle.BorderWidth));
                    var strokeRadius = (float)Math.Max(0, cornerRadius - halfBorder);
                    ds.DrawRoundedRectangle(
                        strokeBox,
                        strokeRadius,
                        strokeRadius,
                        ann.TextBoxStyle.BorderColor,
                        (float)ann.TextBoxStyle.BorderWidth);
                }
                var fontSize = (float)ann.FontSize;
                using var format = new CanvasTextFormat
                {
                    FontSize = fontSize,
                    FontFamily = ann.FontFamily,
                    FontWeight = ann.Bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                    FontStyle = ann.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
                    WordWrapping = CanvasWordWrapping.NoWrap,
                };
                using var layout = new CanvasTextLayout(ds, ann.Text, format, 0, 0);
                if (ann.Underline)
                {
                    layout.SetUnderline(0, ann.Text.Length, true);
                }
                if (ann.Strikethrough)
                {
                    layout.SetStrikethrough(0, ann.Text.Length, true);
                }
                ds.DrawTextLayout(layout, new Vector2((float)ann.Bounds.X, (float)ann.Bounds.Y), color);
                break;
            }
            case EditTool.Callout:
                CalloutPainter.Draw(ds, ann);
                break;
            case EditTool.Counter:
            {
                var b = NormalizedBounds(ann);
                var cx = (float)(b.X + b.Width / 2);
                var cy = (float)(b.Y + b.Height / 2);
                var radius = (float)(b.Width / 2);
                ds.FillCircle(cx, cy, radius, color);
                var fontSize = radius;
                using var format = new CanvasTextFormat
                {
                    FontSize = fontSize,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    HorizontalAlignment = CanvasHorizontalAlignment.Center,
                    VerticalAlignment = CanvasVerticalAlignment.Center,
                };
                ds.DrawText(ann.Number.ToString(), new Rect(b.X, b.Y, b.Width, b.Height), ann.TextColor, format);
                break;
            }
            case EditTool.Emoji:
            {
                var b = ann.Bounds;
                using var format = new CanvasTextFormat
                {
                    FontSize = (float)EmojiAnnotationMath.GlyphFontSize(b.Height),
                    FontFamily = "Segoe UI Emoji",
                    HorizontalAlignment = CanvasHorizontalAlignment.Center,
                    VerticalAlignment = CanvasVerticalAlignment.Center,
                    WordWrapping = CanvasWordWrapping.NoWrap,
                    Options = CanvasDrawTextOptions.EnableColorFont,
                };
                ds.DrawText(ann.Text, b, Colors.Black, format);
                break;
            }
        }
    }

    private static void DrawArrowToSession(CanvasDrawingSession ds, AnnotationSnapshot ann, Color color, float thickness)
    {
        var (start, end) = Segment(ann);
        var outline = ArrowGeometry.Build(ToPoint(start), ToPoint(end), thickness, ann.Arrow, ann.StartCap, ann.LineJoin, sizeScale: ann.SizeScale);
        DrawBodyWithOutline(ds, outline.Points, color, ann);
    }

    /// <summary>
    /// Fills an arrow's or line's body, then draws its outline. Inside and outside outlines are
    /// drawn at double width clipped to (or outside) the body, so they sit exactly where asked.
    /// </summary>
    private static void DrawBodyWithOutline(CanvasDrawingSession ds, IReadOnlyList<PointD> points, Color fill, AnnotationSnapshot ann)
    {
        if (points.Count < 3)
        {
            return;
        }

        // The nonzero rule keeps a tight bend that folds the shaft over itself solid.
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.SetFilledRegionDetermination(CanvasFilledRegionDetermination.Winding);
        pb.BeginFigure(ToVector2(points[0]));
        for (var i = 1; i < points.Count; i++)
        {
            pb.AddLine(ToVector2(points[i]));
        }
        pb.EndFigure(CanvasFigureLoop.Closed);
        using var body = CanvasGeometry.CreatePath(pb);
        using var ink = StrokePaint(ds, ann, fill);
        ds.FillGeometry(body, ink);

        var width = (float)ann.OutlineWidth;
        if (width <= 0 || ann.OutlineColor.A == 0)
        {
            return;
        }
        var style = new CanvasStrokeStyle { LineJoin = ToCanvasJoin(ann.LineJoin) };
        if (ann.StrokeAlignment == StrokeAlignment.Center)
        {
            ds.DrawGeometry(body, ann.OutlineColor, width, style);
            return;
        }

        CanvasGeometry? outside = null;
        try
        {
            var clip = body;
            if (ann.StrokeAlignment == StrokeAlignment.Outside)
            {
                // Cover everything the doubled stroke reaches, mitered points included.
                var bounds = body.ComputeStrokeBounds(width * 2, style);
                using var around = CanvasGeometry.CreateRectangle(
                    ds, (float)bounds.X - 1, (float)bounds.Y - 1, (float)bounds.Width + 2, (float)bounds.Height + 2);
                outside = around.CombineWith(body, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
                clip = outside;
            }
            using (ds.CreateLayer(1f, clip))
            {
                ds.DrawGeometry(body, ann.OutlineColor, width * 2, style);
            }
        }
        finally
        {
            outside?.Dispose();
        }
    }

    // -- Geometry helpers (also used by EditorCanvas for the live XAML preview) ----------------

    private static PointD ToPoint(Vector2 v) => new(v.X, v.Y);

    /// <summary>A rectangle's stroke as one fillable ring, matching the macOS renderer exactly.</summary>
    private static CanvasGeometry CreateRingGeometry(ICanvasResourceCreator resources, RectStrokeRing ring)
    {
        var o = ring.Outer;
        var c = (float)ring.CornerSize;
        using var outer = ring.OuterJoin switch
        {
            StrokeJoin.Round when c > 0 => CanvasGeometry.CreateRoundedRectangle(
                resources, (float)o.X, (float)o.Y, (float)o.Width, (float)o.Height, c, c),
            StrokeJoin.Bevel when c > 0 => CanvasGeometry.CreatePolygon(resources, new[]
            {
                new Vector2((float)o.Left + c, (float)o.Top),
                new Vector2((float)o.Right - c, (float)o.Top),
                new Vector2((float)o.Right, (float)o.Top + c),
                new Vector2((float)o.Right, (float)o.Bottom - c),
                new Vector2((float)o.Right - c, (float)o.Bottom),
                new Vector2((float)o.Left + c, (float)o.Bottom),
                new Vector2((float)o.Left, (float)o.Bottom - c),
                new Vector2((float)o.Left, (float)o.Top + c),
            }),
            _ => CanvasGeometry.CreateRectangle(resources, (float)o.X, (float)o.Y, (float)o.Width, (float)o.Height),
        };
        var i = ring.Inner;
        using var inner = CanvasGeometry.CreateRectangle(resources, (float)i.X, (float)i.Y, (float)i.Width, (float)i.Height);
        return outer.CombineWith(inner, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
    }

    /// <summary>A rounded rectangle's stroke ring: both edges follow the corner radius, offset by the alignment.</summary>
    private static CanvasGeometry CreateRoundedRingGeometry(ICanvasResourceCreator resources, RectD bounds, double radius, RectStrokeRing ring)
    {
        var o = ring.Outer;
        var i = ring.Inner;
        var outerRadius = (float)(radius + (bounds.X - o.X));
        var innerRadius = (float)Math.Max(0, radius - (i.X - bounds.X));
        using var outer = CanvasGeometry.CreateRoundedRectangle(
            resources, (float)o.X, (float)o.Y, (float)o.Width, (float)o.Height, outerRadius, outerRadius);
        using var inner = CanvasGeometry.CreateRoundedRectangle(
            resources, (float)i.X, (float)i.Y, (float)i.Width, (float)i.Height, innerRadius, innerRadius);
        return outer.CombineWith(inner, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
    }

    /// <summary>Builds a Shape-tool outline: polygon figures, open strokes, or the heart's cubic curves.</summary>
    internal static CanvasGeometry CreateShapeGeometry(ICanvasResourceCreator resources, ShapeOutline outline)
    {
        using var pb = new CanvasPathBuilder(resources);
        if (outline.Curves.Count > 0)
        {
            pb.BeginFigure(ToVector2(outline.Start));
            foreach (var curve in outline.Curves)
            {
                pb.AddCubicBezier(ToVector2(curve.Control1), ToVector2(curve.Control2), ToVector2(curve.End));
            }
            pb.EndFigure(CanvasFigureLoop.Closed);
        }
        foreach (var path in outline.Subpaths)
        {
            if (path.Count < 2) continue;
            pb.BeginFigure(ToVector2(path[0]));
            for (var p = 1; p < path.Count; p++)
            {
                pb.AddLine(ToVector2(path[p]));
            }
            pb.EndFigure(outline.IsClosed ? CanvasFigureLoop.Closed : CanvasFigureLoop.Open);
        }
        return CanvasGeometry.CreatePath(pb);
    }

    /// <summary>
    /// The area <see cref="DrawAlignedGeometryStroke"/> paints for <paramref name="shape"/>: the stroke,
    /// or for an inside or outside one the doubled stroke kept within (or outside) the shape.
    /// </summary>
    internal static CanvasGeometry CreateAlignedStrokeArea(CanvasGeometry shape, float thickness,
        StrokeAlignment alignment, StrokeJoin join, float flatteningTolerance)
    {
        using var style = new CanvasStrokeStyle { LineJoin = ToCanvasJoin(join), MiterLimit = (float)ShapeGeometry.MiterLimit };
        if (alignment == StrokeAlignment.Center)
        {
            return shape.Stroke(thickness, style, Matrix3x2.Identity, flatteningTolerance);
        }

        using var doubled = shape.Stroke(thickness * 2, style, Matrix3x2.Identity, flatteningTolerance);
        return doubled.CombineWith(shape, Matrix3x2.Identity,
            alignment == StrokeAlignment.Inside ? CanvasGeometryCombine.Intersect : CanvasGeometryCombine.Exclude,
            flatteningTolerance);
    }

    /// <summary>Strokes a closed outline; inside and outside strokes are doubled and clipped to (or outside) it.</summary>
    private static void DrawAlignedGeometryStroke(CanvasDrawingSession ds, CanvasGeometry shape, ICanvasBrush color, float thickness,
        StrokeAlignment alignment, StrokeJoin join)
    {
        using var style = new CanvasStrokeStyle { LineJoin = ToCanvasJoin(join), MiterLimit = (float)ShapeGeometry.MiterLimit };
        if (alignment == StrokeAlignment.Center)
        {
            ds.DrawGeometry(shape, color, thickness, style);
            return;
        }

        CanvasGeometry? outside = null;
        try
        {
            var clip = shape;
            if (alignment == StrokeAlignment.Outside)
            {
                var bounds = shape.ComputeStrokeBounds(thickness * 2, style);
                using var around = CanvasGeometry.CreateRectangle(
                    ds, (float)bounds.X - 1, (float)bounds.Y - 1, (float)bounds.Width + 2, (float)bounds.Height + 2);
                outside = around.CombineWith(shape, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
                clip = outside;
            }
            using (ds.CreateLayer(1f, clip))
            {
                ds.DrawGeometry(shape, color, thickness * 2, style);
            }
        }
        finally
        {
            outside?.Dispose();
        }
    }

    /// <summary>
    /// An ellipse's offset curve is not an ellipse, so inside and outside strokes are drawn at
    /// double width and clipped to the shape (or to everything outside it).
    /// </summary>
    private static void DrawAlignedEllipseStroke(CanvasDrawingSession ds, Rect b, ICanvasBrush color, float thickness, StrokeAlignment alignment)
    {
        var center = new Vector2((float)(b.X + b.Width / 2), (float)(b.Y + b.Height / 2));
        var rx = (float)(b.Width / 2);
        var ry = (float)(b.Height / 2);
        if (alignment == StrokeAlignment.Center)
        {
            ds.DrawEllipse(center, rx, ry, color, thickness);
            return;
        }

        using var ellipse = CanvasGeometry.CreateEllipse(ds, center, rx, ry);
        CanvasGeometry clip = ellipse;
        CanvasGeometry? outside = null;
        if (alignment == StrokeAlignment.Outside)
        {
            var margin = thickness * 2;
            using var around = CanvasGeometry.CreateRectangle(
                ds, (float)b.X - margin, (float)b.Y - margin, (float)b.Width + margin * 2, (float)b.Height + margin * 2);
            outside = around.CombineWith(ellipse, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
            clip = outside;
        }

        try
        {
            using (ds.CreateLayer(1f, clip))
            {
                ds.DrawEllipse(center, rx, ry, color, thickness * 2);
            }
        }
        finally
        {
            outside?.Dispose();
        }
    }

    private static CanvasCapStyle ToCanvasCap(StrokeCap cap) => cap switch
    {
        StrokeCap.Butt => CanvasCapStyle.Flat,
        StrokeCap.Square => CanvasCapStyle.Square,
        _ => CanvasCapStyle.Round,
    };

    private static CanvasLineJoin ToCanvasJoin(StrokeJoin join) => join switch
    {
        StrokeJoin.Miter => CanvasLineJoin.Miter,
        StrokeJoin.Bevel => CanvasLineJoin.Bevel,
        _ => CanvasLineJoin.Round,
    };

    private static Vector2 ToVector2(PointD p) => new((float)p.X, (float)p.Y);

    public static Rect NormalizedBounds(Annotation ann) => ScreenshotAnnotationHitTest.NormalizeBounds(ann.Bounds);

    private static Rect NormalizedBounds(AnnotationSnapshot ann) => ScreenshotAnnotationHitTest.NormalizeBounds(ann.Bounds);

    public static Rect InteractionBounds(Annotation ann) => ScreenshotAnnotationHitTest.InteractionBounds(ann);

    private static RectD CalloutVisualBounds(ScreenshotAnnotation ann)
    {
        var tip = ann.Points[0];
        return CalloutGeometry.VisualBounds(ToRectD(ann.Bounds), new PointD(tip.X, tip.Y),
            ann.TextBoxStyle.CornerRadius, ann.PointerWidth, ann.Rotation, ann.TextBoxStyle.BorderWidth, ann.CalloutShape);
    }

    private bool CalloutFits(ScreenshotAnnotation ann)
    {
        if (_bitmap is null || ann.Points.Count != 1) return false;
        var visual = CalloutVisualBounds(ann);
        var limits = AnnotationPixelLimits(ann.Tool);
        const double tolerance = 0.001;
        return visual.Left >= limits.Left - tolerance && visual.Top >= limits.Top - tolerance
            && visual.Right <= limits.Right + tolerance && visual.Bottom <= limits.Bottom + tolerance;
    }

    /// <summary>
    /// Fit area for interactive callout edits (text, style, shape, width): the same expansion-aware
    /// limits used for drawing and moving, so a callout whose tip already sits past the image can
    /// still be edited. Image-only when expansion is off; automation keeps its strict image fit.
    /// </summary>
    private RectD InteractiveCalloutFitBounds() => ToRectD(AnnotationPixelLimits(EditTool.Callout));

    private const string CalloutFitError = "The callout does not fit in the image. Increase its width or reduce the text size or padding.";

    /// <summary>Measures at export resolution and grows the body without shrinking the font.</summary>
    internal static bool TryLayoutCallout(ScreenshotAnnotation ann, int imageWidth, int imageHeight, out string error)
    {
        var fits = CalloutLayout.TryReflow(ann, imageWidth, imageHeight, CalloutTextMetrics.Measure);
        error = fits ? string.Empty : CalloutFitError;
        return fits;
    }

    // Freehand strokes track their path in Points but not in Bounds; recompute the bounding box
    // (padded by half the stroke width) so hit-testing and the selection marquee cover the whole
    // drawing rather than just the start point.
    public static void UpdatePenBounds(Annotation ann)
    {
        if (ann.Points.Count == 0)
        {
            return;
        }

        float minX = ann.Points[0].X, minY = ann.Points[0].Y, maxX = minX, maxY = minY;
        foreach (var pt in ann.Points)
        {
            minX = Math.Min(minX, pt.X);
            minY = Math.Min(minY, pt.Y);
            maxX = Math.Max(maxX, pt.X);
            maxY = Math.Max(maxY, pt.Y);
        }

        var half = ann.Thickness / 2.0;
        ann.Bounds = new Rect(
            minX - half,
            minY - half,
            (maxX - minX) + ann.Thickness,
            (maxY - minY) + ann.Thickness);
    }

    // Text annotations are created with a zero-size box; measure the laid-out text so Bounds
    // matches what's rendered, giving the selection marquee and hit-test the full text area.
    public static void UpdateTextBounds(ScreenshotAnnotation ann)
    {
        if (ann.Tool != EditTool.Text || string.IsNullOrEmpty(ann.Text))
        {
            return;
        }

        try
        {
            var device = CanvasDevice.GetSharedDevice();
            using var format = new CanvasTextFormat
            {
                FontSize = (float)ann.FontSize,
                FontFamily = ann.FontFamily,
                FontWeight = ann.Bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                FontStyle = ann.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
                WordWrapping = CanvasWordWrapping.NoWrap,
            };
            using var layout = new CanvasTextLayout(device, ann.Text, format, 0, 0);
            if (ann.Underline)
            {
                layout.SetUnderline(0, ann.Text.Length, true);
            }
            if (ann.Strikethrough)
            {
                layout.SetStrikethrough(0, ann.Text.Length, true);
            }

            // Union the layout box with the (possibly overhanging, e.g. italic) ink bounds.
            var lb = layout.LayoutBounds;
            var db = layout.DrawBounds;
            var width = Math.Max(lb.Width, db.X + db.Width);
            var height = Math.Max(lb.Height, db.Y + db.Height);
            ann.Bounds = new Rect(ann.Bounds.X, ann.Bounds.Y, width, height);
        }
        catch
        {
            // Measurement is best-effort; leave bounds as-is on failure.
        }
    }

    public static (Vector2 Start, Vector2 End) Segment(Annotation ann) => ScreenshotAnnotationHitTest.Segment(ann);

    private static (Vector2 Start, Vector2 End) Segment(AnnotationSnapshot ann)
    {
        if (ann.Points.Length >= 2) return (ann.Points[0], ann.Points[^1]);
        var start = new Vector2((float)ann.Bounds.X, (float)ann.Bounds.Y);
        return (start, start);
    }

    public static bool IsShiftDown() =>
        Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static Point ConstrainToAxisOrDiagonal(Point start, Point end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var adx = Math.Abs(dx);
        var ady = Math.Abs(dy);
        // Snap to the nearest of horizontal, vertical, or 45° diagonal.
        if (adx > ady * 2)
        {
            return new Point(end.X, start.Y);
        }
        if (ady > adx * 2)
        {
            return new Point(start.X, end.Y);
        }
        var len = Math.Max(adx, ady);
        return new Point(start.X + Math.Sign(dx) * len, start.Y + Math.Sign(dy) * len);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _revision.Close();
        CancelDocumentWork();
        _documentCancellation.Dispose();
        _viewCancellation.Cancel();
        _viewCancellation.Dispose();
        ReleaseImages();
        PreviewSource?.Dispose();
        PreviewSource = null;
        ReleaseBackgroundImage();
    }
}
