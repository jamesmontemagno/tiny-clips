namespace TinyClips.Mobile;

internal sealed partial class Welcome : ScrollView
{
    public Welcome(Action<bool> start)
    {
        var content = new VerticalStackLayout { Spacing = 16, VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center, MaximumWidthRequest = 420, Padding = new Thickness(24, 36) };
        var art = new Image { HeightRequest = 186, WidthRequest = 260, Rotation = -5, HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, 0, 0, 20), Source = ImageSource.FromStream(() => new MemoryStream(Example.Value)) };
        AutomationProperties.SetIsInAccessibleTree(art, false);
        content.Add(art);
        var heading = Caption(L("Welcome"), 28, heading: true);
        heading.HorizontalTextAlignment = TextAlignment.Center;
        content.Add(heading);
#if BROWSER
        var hint = Caption(L("WebHint"), 17, muted: true);
#else
        var hint = Caption(L("DraftHint"), 17, muted: true);
#endif
        hint.HorizontalTextAlignment = TextAlignment.Center;
        hint.Margin = new Thickness(0, 0, 0, 12);
        content.Add(hint);
        var open = ActionButton(L("New"), () => start(false), true);
        open.MinimumHeightRequest = 54;
        VerticalOptions = LayoutOptions.Center;
        VerticalScrollBarVisibility = ScrollBarVisibility.Never;
#if BROWSER
        var paste = ActionButton(L("WebPasteImage"), () => start(true));
        paste.AutomationId = "PasteImage";
        Surface(paste, true);
        AddGallery(content, art, heading, hint, open, paste);
#else
        content.Add(open);
        var quick = ActionButton(L("Quick"), () => start(true));
        SemanticProperties.SetHint(quick, L("QuickHint"));
        content.Add(quick);
        Content = content;
#endif
    }

    private static readonly Lazy<byte[]> Example = new(() =>
    {
        using var source = EditorPage.OpenResource("Gallery.cobalt-silk");
        using var data = new MemoryStream();
        source.CopyTo(data);
        var image = PhotoAsset.Decode(data.ToArray());
        int w = image.Width, h = (int)(w * .66), top = image.Height - h;
        var scene = PhotoScene.Open(image) with { Crop = new(0, top, w, h) };
        PointD At(double x, double y) => new(x * w, top + y * h);
        var lens = PhotoTools.Template(scene, EditTool.Magnify) with { Bounds = PhotoTools.Centered(At(.29, .57), .42 * w, .42 * w) };
        var arrow = PhotoTools.Template(scene, EditTool.Arrow) with { Thickness = .031 * w, Arrow = ArrowShapeOptions.Tapered with { Bend = -.27 },
            Color = new(255, 255, 197, 51) };
        var cursor = PhotoTools.Template(scene, EditTool.Pointer) with { Bounds = PointerGeometry.Place(At(.70, .44), PointerStyle.Arrow, .23 * w),
            Pointer = PointerAppearance.Default with { StrokeWidth = .007 * w } };
        scene = scene.Put(Layer.Create(lens)).Put(Layer.Create(PhotoTools.Segment(arrow, At(.84, .31), At(.47, .35), false))).Put(Layer.Create(cursor));
        var frame = scene.Style.Canvas with { Padding = .09 * w, Corners = .08 * w, Shadow = .034 * w };
        return PhotoRenderer.Thumbnail(scene with { Style = scene.Style with { Canvas = frame } }, 720);
    });
}
