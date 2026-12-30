using Windows.Foundation;
using TinyClips.Core.Editing;
using Windows.UI;

namespace TinyClips.App.ScreenshotEditor;

internal sealed partial class EditorController
{
    private sealed record ActiveLook(Guid Id, ScreenshotLookStyle Saved, ScreenshotLookStyle Applied);
    private sealed record LookSnapshot(ScreenshotLookStyle Style, ActiveLook? Active,
        Color Primary, Color Secondary, double Direction, bool CanRememberPreferences);
    private sealed record LookSwitch(LookSnapshot Before, LookSnapshot After);
    private ActiveLook? _activeLook;
    private ScreenshotLookTools _tools = ScreenshotLookTools.Default;

    public LookLabels Labels => _tools.Labels;
    public bool CanRememberPreferences { get; private set; } = true;
    public bool IsStyleDraft { get; private set; }

    private void SetTools(ScreenshotLookTools tools)
    {
        var previous = _tools;
        if (tools == previous) return;
        _tools = tools;
        if (CanRememberPreferences && SelectedAnnotation is null)
            DefaultToolsEdited?.Invoke(this, (previous, tools));
        LookDefaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetStroke(LookStroke stroke) =>
        SetTools(_tools with { Strokes = _tools.Strokes.With(Tool, CurrentShapeKind, stroke) });

    // Settings gets a controller with no document, service subscriptions or global preferences.
    internal static EditorController CreateStyleDraft(Microsoft.UI.Dispatching.DispatcherQueue queue, ScreenshotLookStyle style)
    {
        var draft = new EditorController(queue) { IsStyleDraft = true, CanRememberPreferences = false };
        draft._tools = style.Tools;
        draft.SetLookCanvas(style.Canvas);
        if (style.Canvas.Backdrop == LookBackdrop.Keep) draft.BgStyle = ExportBackgroundStyle.Image;
        return draft;
    }

    public event EventHandler? LookDefaultsChanged;
    public event EventHandler? LookApplied;
    public event EventHandler<(ScreenshotLookTools Before, ScreenshotLookTools After)>? DefaultToolsEdited;
    public Guid? ActiveLookId => _activeLook?.Id;
    public bool HasPendingCrop { get; set; }
    public bool IsCapturingPointer { get; set; }
    public bool IsEnteringText { get; set; }
    public bool CanApplyLook => CanExport && !IsSwitchingSource && !HasPendingCrop && !IsEnteringText && !IsCapturingPointer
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

    public ScreenshotLookStyle CaptureLookStyle() => new(CaptureLookCanvas(), _tools);

    // Compare to the applied result, not a possibly incompatible backdrop.
    // Catalog changes update the indicator, never a live document.
    public bool IsModified(ScreenshotLook look) => _activeLook is { } active && active.Id == look.Id
        && (active.Saved != look.Style || active.Applied.Tools != _tools || active.Applied.Canvas != CaptureLookCanvas());

    public void AssociateLook(ScreenshotLook? look)
    {
        CanRememberPreferences = false;
        _activeLook = look is null ? null : new(look.Id, look.Style, CaptureLookStyle());
        LookDefaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyDefaultTools(ScreenshotLookTools tools)
    {
        VerifyAccess();
        if (!CanApplyLook) return;
        CanRememberPreferences = true;
        _activeLook = null;
        _tools = tools;
        LookApplied?.Invoke(this, EventArgs.Empty);
    }

    private LookSnapshot CaptureLook() => new(CaptureLookStyle(), _activeLook, BgColor, BgColor2,
        GradientDirectionDegrees, CanRememberPreferences);

    public void ApplyLook(ScreenshotLook look)
    {
        VerifyAccess();
        if (!CanApplyLook) return;
        var before = CaptureLook();
        var canvas = look.Style.Canvas.Over(before.Style.Canvas);
        var changedCanvas = canvas != before.Style.Canvas;
        _tools = look.Style.Tools;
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
        var frame = canvas.Frame;
        FramePreset = frame.Preset;
        HorizontalExportAlignment = frame.Horizontal;
        VerticalExportAlignment = frame.Vertical;
        ExpandCanvasForAnnotations = frame.Expand;
        ImagePlacement = frame.Placement;
    }

    private void RestoreLook(LookSnapshot snapshot)
    {
        _activeLook = snapshot.Active;
        _tools = snapshot.Style.Tools;
        CanRememberPreferences = snapshot.CanRememberPreferences;
        BgColor = snapshot.Primary;
        BgColor2 = snapshot.Secondary;
        GradientDirectionDegrees = snapshot.Direction;
        SetLookCanvas(snapshot.Style.Canvas);
        NotifyEdit();
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
        LookApplied?.Invoke(this, EventArgs.Empty);
    }

    private bool Restyle(Annotation mark, bool apply) => _tools.Restyle(mark, apply);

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
        if (SelectedAnnotation?.Tool == EditTool.Image) SelectionChanged?.Invoke(this, SelectedAnnotation);
    }

    private static Annotation NewStroke(ScreenshotLookTools tools, EditTool tool, ShapeKind kind, Rect bounds)
    {
        var stroke = tools.Strokes.For(tool, kind);
        return new()
        {
            Tool = tool, Bounds = bounds, Shape = kind, ShapeOptions = tools.Shapes,
            CornerRadius = tool == EditTool.Rectangle ? tools.Radius : 0,
            Gradient = tool.UsesGradient() ? stroke.Gradient : null,
            StrokeGradient = tool.UsesGradient() ? stroke.StrokeGradient : null,
            FillGradient = tool.UsesFill(kind) ? stroke.FillGradient : null,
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
