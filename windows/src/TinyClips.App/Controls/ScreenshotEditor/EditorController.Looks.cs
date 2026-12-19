using Microsoft.UI;
using TinyClips.Core.Editing;
using Windows.UI;

namespace TinyClips.App.ScreenshotEditor;

internal sealed partial class EditorController
{
    private sealed record ActiveLook(Guid Id, ScreenshotLookStyle Saved, ScreenshotLookStyle Applied);
    private sealed record LookSnapshot(ScreenshotLookStyle Style, ActiveLook? Active,
        Color Fill, Color Text, TextBoxStyle TextBox, Color Primary, Color Secondary, double Direction);
    private sealed record LookSwitch(LookSnapshot Before, LookSnapshot After);
    private ActiveLook? _activeLook;
    // A plain next label can't display these swatches, but existing boxes and new callouts can.
    private Color? _lookBoxFill;
    private Color? _lookBoxBorder;

    public event EventHandler? LookDefaultsChanged;
    public event EventHandler? LookApplied;
    public Guid? ActiveLookId => _activeLook?.Id;
    public bool HasPendingCrop { get; set; }
    public bool IsCapturingPointer { get; set; }
    public bool IsEnteringText { get; set; }
    public bool CanApplyLook => CanExport && !IsSwitchingSource && !HasPendingCrop && !IsEnteringText && !IsCapturingPointer
        && !_history.IsGrouping && ActiveAnnotation is null && !_isUndoing && _backgroundCancellation is null
        && _view == DesiredView;
    public ScreenshotLookMarks? NewTextLook => _lookBoxFill.HasValue || _lookBoxBorder.HasValue ? CaptureLookMarks() : null;

    // A selection can own every inspector swatch. Read only the next-mark defaults here.
    private ScreenshotLookMarks CaptureLookMarks()
    {
        var box = TextBoxStyleDefault;
        return new(StrokeColor, StrokeThickness, FillEnabled ? FillColor : Colors.Transparent,
            OutlineColorDefault, OutlineWidthDefault, NumberTextColor,
            box.Overrides.HasFlag(TextStyleOverrides.Foreground) ? TextColorDefault : null,
            box.Overrides.HasFlag(TextStyleOverrides.Background) && box.BackgroundColor.A > 0 ? box.BackgroundColor : _lookBoxFill,
            box.Overrides.HasFlag(TextStyleOverrides.Border) && box.BorderWidth > 0 && box.BorderColor.A > 0 ? box.BorderColor : _lookBoxBorder);
    }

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
        CanvasPadding, CanvasCornerRadius, CanvasShadow);

    public ScreenshotLookStyle CaptureLookStyle() => new(CaptureLookMarks(), CaptureLookCanvas());

    // An image backdrop or an incompatible text box can make the applied paint differ from
    // the recipe. Editing a shared recipe in another window never pushes paint into this one.
    public bool IsModified(ScreenshotLook look) => _activeLook is { } active && active.Id == look.Id
        && (active.Saved == look.Style ? active.Applied : look.Style) != CaptureLookStyle();

    public void AssociateLook(ScreenshotLook? look)
    {
        _activeLook = look is null ? null : new(look.Id, look.Style, CaptureLookStyle());
        LookDefaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    private LookSnapshot CaptureLook() => new(CaptureLookStyle(), _activeLook, FillColor, TextColorDefault,
        TextBoxStyleDefault, BgColor, BgColor2, GradientDirectionDegrees);

    public void ApplyLook(ScreenshotLook look)
    {
        VerifyAccess();
        if (!CanApplyLook) return;
        var before = CaptureLook();
        var canvas = look.Style.Canvas.Over(before.Style.Canvas);
        var changedCanvas = canvas != before.Style.Canvas;
        SetLookMarks(look.Style.Marks);
        (TextBoxStyleDefault, TextColorDefault) = look.Style.Marks.TextPaint(TextBoxStyleDefault, TextShapeDefault, TextFontSize);
        if (changedCanvas) SetLookCanvas(canvas);
        AssociateLook(look);
        if (changedCanvas)
        {
            _history.Record(_history.Current with { LastSwitch = new(before, CaptureLook()) });
            NotifyEdit();
            BackgroundChanged?.Invoke(this, EventArgs.Empty);
        }
        LookApplied?.Invoke(this, EventArgs.Empty);
    }

    private void SetLookMarks(ScreenshotLookMarks marks)
    {
        StrokeColor = marks.Ink;
        StrokeThickness = marks.Width;
        FillEnabled = marks.Fill.A > 0;
        if (FillEnabled) FillColor = marks.Fill;
        OutlineColorDefault = marks.Outline;
        OutlineWidthDefault = marks.OutlineWidth;
        NumberTextColor = marks.Numeral;
        _lookBoxFill = marks.BoxFill;
        _lookBoxBorder = marks.BoxBorder;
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
    }

    private void RestoreLook(LookSnapshot snapshot)
    {
        _activeLook = snapshot.Active;
        SetLookMarks(snapshot.Style.Marks);
        FillColor = snapshot.Fill;
        TextColorDefault = snapshot.Text;
        const TextStyleOverrides paint = TextStyleOverrides.Foreground | TextStyleOverrides.Background | TextStyleOverrides.Border;
        TextBoxStyleDefault = TextBoxStyleDefault with
        {
            BackgroundColor = snapshot.TextBox.BackgroundColor,
            BorderColor = snapshot.TextBox.BorderColor,
            Preset = snapshot.TextBox.Preset,
            Overrides = (TextBoxStyleDefault.Overrides & ~paint) | (snapshot.TextBox.Overrides & paint),
        };
        BgColor = snapshot.Primary;
        BgColor2 = snapshot.Secondary;
        GradientDirectionDegrees = snapshot.Direction;
        SetLookCanvas(snapshot.Style.Canvas);
        NotifyEdit();
        BackgroundChanged?.Invoke(this, EventArgs.Empty);
        LookApplied?.Invoke(this, EventArgs.Empty);
    }

    public int RestyleCount
    {
        get
        {
            var marks = CaptureLookMarks();
            return _annotations.Count(a => marks.Restyle(a, apply: false));
        }
    }

    public void RestyleExistingMarkup()
    {
        VerifyAccess();
        if (!CanApplyLook) return;
        var marks = CaptureLookMarks();
        var changed = false;
        foreach (var annotation in _annotations) changed |= marks.Restyle(annotation, apply: true);
        if (!changed) return;
        MarkDirty();
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
    }
}
