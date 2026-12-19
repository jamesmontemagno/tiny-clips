using Windows.Foundation;
using TinyClips.Core.Editing;
using Windows.UI;

namespace TinyClips.App.ScreenshotEditor;

internal sealed partial class EditorController
{
    private sealed record ActiveLook(Guid Id, ScreenshotLookStyle Saved, ScreenshotLookStyle Applied);
    private sealed record LookSnapshot(ScreenshotLookStyle Style, ActiveLook? Active,
        Color Primary, Color Secondary, double Direction, bool CanRememberPreferences, LegacyLabels? Legacy);
    private sealed record LookSwitch(LookSnapshot Before, LookSnapshot After);
    private sealed record LegacyLabels(ScreenshotLookMarks Paint, LookLabels Applied);
    private ActiveLook? _activeLook;
    private LegacyLabels? _legacyLabels;
    private ScreenshotLookTools _tools = ScreenshotLookTools.Default;

    public LookLabels Labels => _tools.Labels;
    public bool CanRememberPreferences { get; private set; } = true;
    public bool IsStyleDraft { get; private set; }

    private void SetTools(ScreenshotLookTools tools)
    {
        _tools = tools;
        LookDefaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetStroke(LookStroke stroke) =>
        SetTools(_tools with { Strokes = _tools.Strokes.With(Tool, CurrentShapeKind, stroke) });

    // Settings gets a controller with no document, service subscriptions or global preferences.
    internal static EditorController CreateStyleDraft(Microsoft.UI.Dispatching.DispatcherQueue queue, ScreenshotLookStyle style)
    {
        var draft = new EditorController(queue) { IsStyleDraft = true, CanRememberPreferences = false };
        draft._tools = style.Resolve(ScreenshotLookTools.Default);
        draft.SetLookCanvas(style.Canvas);
        if (style.Canvas.Backdrop == LookBackdrop.Keep) draft.BgStyle = ExportBackgroundStyle.Image;
        return draft;
    }

    public event EventHandler? LookDefaultsChanged;
    public event EventHandler? LookApplied;
    public Guid? ActiveLookId => _activeLook?.Id;
    public bool HasPendingCrop { get; set; }
    public bool IsCapturingPointer { get; set; }
    public bool IsEnteringText { get; set; }
    public bool CanApplyLook => CanExport && !HasPendingCrop && !IsEnteringText && !IsCapturingPointer
        && !_history.IsGrouping && ActiveAnnotation is null && !_isUndoing && _backgroundCancellation is null
        && _view == DesiredView;

    private ScreenshotLookCanvas CaptureLookCanvas() => new(
        BgStyle switch
        {
            ExportBackgroundStyle.Solid => LookBackdrop.Solid,
            ExportBackgroundStyle.Gradient => LookBackdrop.Gradient,
            ExportBackgroundStyle.Image => LookBackdrop.Keep,
            _ => LookBackdrop.None,
        },
        BgStyle is ExportBackgroundStyle.Solid or ExportBackgroundStyle.Gradient ? BgColor : null,
        BgStyle == ExportBackgroundStyle.Gradient ? BgColor2 : null,
        BgStyle == ExportBackgroundStyle.Gradient ? GradientDirectionDegrees : null,
        CanvasPadding, CanvasCornerRadius, CanvasShadow,
        new(FramePreset, HorizontalExportAlignment, VerticalExportAlignment, ExpandCanvasForAnnotations, ImagePlacement));

    public ScreenshotLookStyle CaptureLookStyle() => new(null, CaptureLookCanvas(), _tools);

    // Compare to the applied result, not a possibly incompatible backdrop or v1 recipe.
    // Catalog changes update the indicator, never a live document.
    public bool IsModified(ScreenshotLook look) => _activeLook is { } active && active.Id == look.Id
        && (active.Saved != look.Style || active.Applied.Tools != _tools || active.Applied.Canvas != CaptureLookCanvas());

    public void AssociateLook(ScreenshotLook? look)
    {
        _activeLook = look is null ? null : new(look.Id, look.Style, CaptureLookStyle());
        LookDefaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    private LookSnapshot CaptureLook() => new(CaptureLookStyle(), _activeLook, BgColor, BgColor2,
        GradientDirectionDegrees, CanRememberPreferences, _legacyLabels);

    public void ApplyLook(ScreenshotLook look)
    {
        VerifyAccess();
        if (!CanApplyLook) return;
        var before = CaptureLook();
        var canvas = look.Style.Canvas.Over(before.Style.Canvas);
        var changedCanvas = canvas != before.Style.Canvas;
        CanRememberPreferences = false;
        _tools = look.Style.Resolve(_tools);
        _legacyLabels = look.Style.Marks is { } paint ? new(paint, Labels) : null;
        SetLookCanvas(canvas);
        AssociateLook(look);
        if (changedCanvas)
        {
            _history.Record(_history.Current with { LastSwitch = new(before, CaptureLook()) });
            NotifyEdit();
            BackgroundChanged?.Invoke(this, EventArgs.Empty);
        }
        LookApplied?.Invoke(this, EventArgs.Empty);
    }

    private void SetLookCanvas(ScreenshotLookCanvas canvas)
    {
        if (BgStyle != ExportBackgroundStyle.Image && canvas.Backdrop != LookBackdrop.Keep)
        {
            BgStyle = canvas.Backdrop switch
            {
                LookBackdrop.Solid => ExportBackgroundStyle.Solid,
                LookBackdrop.Gradient => ExportBackgroundStyle.Gradient,
                _ => ExportBackgroundStyle.Transparent,
            };
            BgColor = canvas.Primary ?? BgColor;
            BgColor2 = canvas.Secondary ?? BgColor2;
            GradientDirectionDegrees = canvas.Direction ?? GradientDirectionDegrees;
        }
        // Explicit zero belongs to the recipe; only the manual picker supplies starter padding.
        CanvasPadding = canvas.Padding;
        CanvasCornerRadius = canvas.Corners;
        CanvasShadow = canvas.Shadow;
        if (canvas.Frame is { } frame)
        {
            FramePreset = frame.Preset;
            HorizontalExportAlignment = frame.Horizontal;
            VerticalExportAlignment = frame.Vertical;
            ExpandCanvasForAnnotations = frame.Expand;
            ImagePlacement = frame.Placement;
        }
    }

    private void RestoreLook(LookSnapshot snapshot)
    {
        _activeLook = snapshot.Active;
        _tools = snapshot.Style.Tools!;
        _legacyLabels = snapshot.Legacy;
        CanRememberPreferences = snapshot.CanRememberPreferences;
        BgColor = snapshot.Primary;
        BgColor2 = snapshot.Secondary;
        GradientDirectionDegrees = snapshot.Direction;
        SetLookCanvas(snapshot.Style.Canvas);
        NotifyEdit();
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
        LookApplied?.Invoke(this, EventArgs.Empty);
    }

    private bool Restyle(Annotation mark, bool apply)
    {
        // A legacy box override also works on placed boxes when the next label is plain.
        if (mark.Tool is EditTool.Text or EditTool.Callout && _legacyLabels is { } legacy
            && legacy.Applied.For(mark.TextShape) == Labels.For(mark.TextShape))
            return legacy.Paint.Restyle(mark, apply);
        return _tools.Restyle(mark, apply);
    }

    public int RestyleCount => _annotations.Count(a => Restyle(a, apply: false));

    public void RestyleExistingMarkup()
    {
        VerifyAccess();
        if (!CanApplyLook) return;
        var changed = false;
        foreach (var annotation in _annotations) changed |= Restyle(annotation, apply: true);
        if (!changed) return;
        MarkDirty();
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Annotation NewStroke(ScreenshotLookTools tools, EditTool tool, ShapeKind kind, Rect bounds)
    {
        var stroke = tools.Strokes.For(tool, kind);
        return new()
        {
            Tool = tool, Bounds = bounds, Shape = kind, ShapeOptions = tools.Shapes,
            CornerRadius = tool == EditTool.Rectangle ? tools.Radius : 0,
            Color = stroke.Ink, FillColor = stroke.VisibleFill, Thickness = stroke.Width,
            Redaction = tools.Strength, RedactStyle = tools.Redaction, Arrow = tools.Arrow,
            StartCap = stroke.Start, EndCap = stroke.End, LineJoin = stroke.Join,
            StrokeAlignment = stroke.Position, OutlineColor = stroke.Outline, OutlineWidth = stroke.OutlineWidth,
        };
    }

    private static Annotation NewCounter(LookCounter badge, Point center, int number)
    {
        var radius = CounterRadius(badge.Scale);
        return new()
        {
            Tool = EditTool.Counter, Color = badge.Ink, SizeScale = badge.Scale, TextColor = badge.Numeral,
            Number = number, Bounds = new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2),
        };
    }
}
