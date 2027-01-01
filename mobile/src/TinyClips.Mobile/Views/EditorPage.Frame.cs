using System.Text.Json;

namespace TinyClips.Mobile;

internal sealed partial class EditorPage
{
    private async Task BackgroundSettings()
    {
        var panel = new Panel(this, Name(EditTool.Background), true);
        var paint = Scene.Style.Canvas;
        var asset = Scene.Backdrop;
        var preview = wide ? canvas : new PhotoCanvas(Scene) { ReadOnly = true };
        if (preview != canvas) panel.Preview(preview);
        var beforeTool = Tool;
        var selection = Selected?.Id;
        bool queued = false;
        PhotoScene Result() => Scene with { Backdrop = asset, Style = Scene.Style with { Canvas = paint } };
        void Change(ScreenshotLookCanvas value)
        {
            paint = value;
            if (queued) return;
            queued = true;
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () =>
            {
                queued = false;
                if (!panel.Result.IsCompleted) preview.Show(Result(), EditTool.Select);
            });
        }
        void Frame(LookFrame value) => Change(paint with { Frame = value });
        var budget = Scene.RemainingPixels + (Scene.Backdrop is { } b ? (long)b.Width * b.Height : 0);
        void SetBackdrop(LookBackdrop kind, PhotoAsset? image = null)
        {
            asset = image;
            Change(paint with
            {
                Backdrop = kind,
                Primary = kind is LookBackdrop.Solid or LookBackdrop.Gradient ? paint.Primary ?? InkColorOf(Blue) : null,
                Secondary = kind == LookBackdrop.Gradient ? paint.Secondary ?? InkColorOf(Sky) : null,
                Direction = kind == LookBackdrop.Gradient ? paint.Direction ?? 135 : null,
                Padding = paint.Padding == 0 && kind != LookBackdrop.None ? Math.Clamp(Scene.Visible.Width * .06, 8, 160) : paint.Padding,
            });
            Build();
        }
        void Build()
        {
            panel.Fields.Clear();
            panel.Options("Style", paint.Backdrop, kind =>
            {
                if (kind != LookBackdrop.Keep) SetBackdrop(kind);
                else _ = Guard(panel.Owner, async () =>
                {
                    if (await Media.Import(panel.Owner, budget) is { } image) SetBackdrop(kind, image);
                    else Build();
                }, "ImportFailed");
            });
            if (paint.Primary is { } color) panel.Swatch("Color", color, c => Change(paint with { Primary = c }));
            if (paint.Secondary is { } end)
            {
                panel.Swatch("End", end, c => Change(paint with { Secondary = c }));
                panel.Number("Angle", paint.Direction!.Value, 0, 360, n => Change(paint with { Direction = n }));
            }
#if !BROWSER
            var samples = new HorizontalStackLayout { Spacing = 8 };
            using var catalog = OpenResource("Gallery");
            using var list = JsonDocument.Parse(catalog);
            foreach (var item in list.RootElement.EnumerateArray())
            {
                var id = item.GetProperty("id").GetString()!;
                var swatch = new ImageButton { Source = ImageSource.FromStream(() => OpenResource("Swatch." + id)),
                    Aspect = Aspect.AspectFill, WidthRequest = 72, HeightRequest = 56, CornerRadius = 12 };
                SemanticProperties.SetDescription(swatch, L("Gallery_" + id));
                swatch.Clicked += async (_, _) => await Guard(panel.Owner, async () =>
                {
                    using var source = OpenResource("Gallery." + id);
                    var data = await PhotoAsset.ReadAsync(source);
                    SetBackdrop(LookBackdrop.Keep, await Task.Run(() => PhotoAsset.Decode(data, budget)));
                }, "ImportFailed");
                samples.Add(swatch);
            }
            panel.Fields.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, HeightRequest = 56, Content = samples });
#endif
            if (asset != null)
            {
                panel.Options("Placement", paint.Frame.Placement, v => Frame(paint.Frame with { Placement = v }));
                panel.Fields.Add(ActionButton(L("ChooseImage"), async () => await Guard(panel.Owner, async () =>
                {
                    if (await Media.Import(panel.Owner, budget) is { } image) SetBackdrop(LookBackdrop.Keep, image);
                }, "ImportFailed")));
            }
            panel.Number("Padding", paint.Padding, 0, 160, n => Change(paint with { Padding = n }));
            panel.Number("Corners", paint.Corners, 0, 60, n => Change(paint with { Corners = n }));
            panel.Number("Shadow", paint.Shadow, 0, 40, n => Change(paint with { Shadow = n }));
            panel.Options("Frame", paint.Frame.Preset, v => Frame(paint.Frame with { Preset = v }));
            panel.Options("Horizontal", paint.Frame.Horizontal, v => Frame(paint.Frame with { Horizontal = v }));
            panel.Options("Vertical", paint.Frame.Vertical, v => Frame(paint.Frame with { Vertical = v }));
            if (Scene.Crop == null) panel.Toggle("Expand", paint.Frame.Expand, b => Frame(paint.Frame with { Expand = b }));
        }
        Build();
        var apply = await ShowInspector(panel, true);
        if (preview != canvas) preview.Release();
        if (apply) Commit(Result(), beforeTool, selection);
        else Present(beforeTool, selection);
    }

    internal static Stream OpenResource(string name) => typeof(EditorPage).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidDataException("Missing application asset: " + name);
}
