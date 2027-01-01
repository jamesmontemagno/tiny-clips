namespace TinyClips.Photo;

/// <summary>Uncommitted frame edits. Browsing images need not change the active paint.</summary>
public sealed class PhotoBackgroundEdit(PhotoScene scene)
{
    private static readonly BackgroundPreset Coral = ScreenshotPalette.Solids.First(p => p.Id == "coral");
    private static readonly BackgroundPreset Ocean = ScreenshotPalette.Gradients.First(p => p.Id == "ocean");
    private InkColor solid = Coral.Primary;
    private AnnotationGradient gradient = new(Ocean.Primary, Ocean.Secondary!.Value, 45);

    public ScreenshotLookCanvas Canvas { get; set; } = scene.Style.Canvas;
    public LookBackdrop Tab { get; private set; } = scene.Style.Canvas.Backdrop;
    public PhotoAsset? Image { get; private set; } = scene.Backdrop;
    public string? GalleryId { get; private set; } = scene.GalleryId;
    public InkColor Solid => Canvas.Backdrop == LookBackdrop.Solid ? Canvas.Primary!.Value : solid;
    public AnnotationGradient Gradient => Canvas.Backdrop == LookBackdrop.Gradient
        ? new(Canvas.Primary!.Value, Canvas.Secondary!.Value, Canvas.Direction) : gradient;
    public long ImageBudget => (scene with { Backdrop = null }).RemainingPixels;
    public PhotoScene Preview => scene with
    {
        Style = scene.Style with { Canvas = Canvas },
        Backdrop = Canvas.Backdrop == LookBackdrop.Keep ? Image : null,
        GalleryId = Canvas.Backdrop == LookBackdrop.Keep ? GalleryId : null,
    };

    public void Select(LookBackdrop tab)
    {
        Tab = tab;
        if (tab == Canvas.Backdrop || tab == LookBackdrop.Keep && Image == null) return;
        switch (tab)
        {
            case LookBackdrop.None or LookBackdrop.Keep: SetPaint(tab); break;
            case LookBackdrop.Solid: SetPaint(tab, Solid); break;
            case LookBackdrop.Gradient: SetPaint(tab, Gradient.Start, Gradient.End); break;
            default: throw new ArgumentOutOfRangeException(nameof(tab));
        }
    }

    public void Use(BackgroundPreset preset) => SetPaint(preset.Secondary.HasValue ? LookBackdrop.Gradient : LookBackdrop.Solid,
        preset.Primary, preset.Secondary);

    public void Use(PhotoAsset image, string? galleryId = null)
    {
        Image = image;
        GalleryId = galleryId;
        SetPaint(LookBackdrop.Keep);
    }

    private void SetPaint(LookBackdrop tab, InkColor? primary = null, InkColor? secondary = null)
    {
        solid = Solid;
        gradient = Gradient;
        Tab = tab;
        Canvas = Canvas with
        {
            Backdrop = tab, Primary = primary, Secondary = secondary,
            Direction = tab == LookBackdrop.Gradient ? gradient.Angle : null,
            Padding = tab != LookBackdrop.None && Canvas.Padding == 0 ? 48 : Canvas.Padding,
        };
    }
}
