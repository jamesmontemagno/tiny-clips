using System.Text.Json;

namespace TinyClips.Mobile;

internal sealed partial class EditorPage
{
    private static readonly Lazy<string[]> Gallery = new(() =>
    {
        using var catalog = OpenResource("Gallery");
        using var list = JsonDocument.Parse(catalog);
        return [.. list.RootElement.EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];
    });

    private static Border Thumbnail(string id) => SwatchGrid.Sample(new Image
    {
        Source = ImageSource.FromStream(() => OpenResource("Swatch." + id)), Aspect = Aspect.AspectFill,
    });

    private static Grid BackgroundChoices(PhotoBackgroundEdit edit, Action<LookBackdrop> choose)
    {
        var grid = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)], RowSpacing = 8, ColumnSpacing = 8 };
        void Option(LookBackdrop tab, View sample)
        {
            var selected = edit.Tab == tab;
            var row = new Grid { ColumnDefinitions = [new(44), new(GridLength.Star)] };
            sample.WidthRequest = sample.HeightRequest = 28;
            sample.HorizontalOptions = sample.VerticalOptions = LayoutOptions.Center;
            sample.InputTransparent = true;
            AutomationProperties.SetIsInAccessibleTree(sample, false);
            row.Add(sample);
            var label = Caption(Name(tab), 15);
            label.Margin = new Thickness(0, 4, 6, 4);
            AutomationProperties.SetIsInAccessibleTree(label, false);
            row.Add(label, 1, 0);
            var button = ActionButton("", () => choose(tab));
            button.CornerRadius = 14;
            button.AutomationId = "LookBackdrop_" + tab;
            button.BorderWidth = selected ? 2 : 1;
            button.SetAppThemeColor(Button.BorderColorProperty, selected ? Blue : MutedInk.WithAlpha(.28f),
                selected ? Sky : MutedChalk.WithAlpha(.28f));
            SemanticProperties.SetDescription(button, selected ? Format("Selected", Name(tab)) : Name(tab));
            row.Add(button);
            Grid.SetColumnSpan(button, 2);
            var i = grid.Children.Count;
            grid.Add(row, i % 2, i / 2);
        }
        Option(LookBackdrop.None, SwatchGrid.Paint(default));
        Option(LookBackdrop.Solid, SwatchGrid.Paint(edit.Solid));
        Option(LookBackdrop.Gradient, SwatchGrid.Paint(edit.Gradient.Start, edit.Gradient.End));
        Option(LookBackdrop.Keep, edit.Image == null ? Thumbnail("cobalt-silk") :
            Gallery.Value.Contains(edit.GalleryId) ? Thumbnail(edit.GalleryId!) : Icon("Photos", () => choose(LookBackdrop.Keep)));
        grid.SizeChanged += (_, _) =>
        {
            var available = (grid.Width - grid.ColumnSpacing) / 2;
            var columns = grid.Children.Any(v => v.Measure(double.PositiveInfinity, double.PositiveInfinity).Width > available) ? 1 : 2;
            if (grid.RowDefinitions.Count == grid.Children.Count / columns) return;
            grid.RowDefinitions.Clear();
            for (int i = 0; i < grid.Children.Count; i++)
            {
                if (i % columns == 0) grid.RowDefinitions.Add(new(GridLength.Auto));
                var choice = (Grid)grid.Children[i];
                Grid.SetColumn(choice, i % columns);
                Grid.SetColumnSpan(choice, 2 / columns);
                Grid.SetRow(choice, i / columns);
            }
        };
        return grid;
    }

    private Task BackgroundSettings() => BackgroundSettings(Scene.Style.Canvas.Backdrop);

    private async Task BackgroundSettings(LookBackdrop tab)
    {
        var panel = new Panel(this, Name(EditTool.Background), true);
        var edit = new PhotoBackgroundEdit(Scene);
        var preview = wide ? canvas : new PhotoCanvas(Scene) { ReadOnly = true };
        if (preview != canvas) panel.Preview(preview);
        var beforeTool = Tool;
        var selection = Selected?.Id;
        bool queued = false;
        void Change(ScreenshotLookCanvas value, bool rebuild = false)
        {
            edit.Canvas = value;
            if (rebuild) Build();
            if (queued) return;
            queued = true;
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () =>
            {
                queued = false;
                if (!panel.Result.IsCompleted) preview.Show(edit.Preview, EditTool.Select);
            });
        }
        void Frame(LookFrame value) => Change(edit.Canvas with { Frame = value });
        void Select(LookBackdrop kind)
        {
            edit.Select(kind);
            Change(edit.Canvas, true);
        }
        void Colors()
        {
            var gradient = edit.Tab == LookBackdrop.Gradient;
            var presets = gradient ? ScreenshotPalette.Gradients : ScreenshotPalette.Solids;
            var choices = new SwatchGrid();
            foreach (var preset in presets)
            {
                var key = "Paint_" + preset.Id;
                choices.Choice(key, SwatchGrid.Paint(preset.Primary, preset.Secondary), () =>
                {
                    edit.Use(preset);
                    Change(edit.Canvas, true);
                });
                if (preset.Primary == edit.Canvas.Primary && preset.Secondary == edit.Canvas.Secondary) choices.Select(key);
            }
            panel.Fields.Add(choices);
            panel.Swatch(gradient ? "Start" : "Color", edit.Canvas.Primary!.Value, c => Change(edit.Canvas with { Primary = c }, true));
            if (!gradient) return;
            panel.Swatch("End", edit.Gradient.End, c => Change(edit.Canvas with { Secondary = c }, true));
            panel.Number("Angle", edit.Canvas.Direction!.Value, 0, 360, n => Change(edit.Canvas with { Direction = n }), suffix: "\u00b0");
        }
        async Task LoadImage(string? id)
        {
            if (!panel.Form.IsEnabled) return;
            panel.Form.IsEnabled = false;
            panel.AllowApply(false);
            try
            {
                await Guard(panel.Owner, async () =>
                {
                    PhotoAsset? image;
                    if (id == null) image = await Media.Import(panel.Owner, edit.ImageBudget);
                    else if (id == edit.GalleryId) image = edit.Image;
                    else
                    {
                        using var source = OpenResource("Gallery." + id);
                        var data = await PhotoAsset.ReadAsync(source);
                        image = await Task.Run(() => PhotoAsset.Decode(data, edit.ImageBudget));
                    }
                    if (image == null || panel.Result.IsCompleted) return;
                    edit.Use(image, id);
                    Change(edit.Canvas, true);
                }, "ImportFailed");
            }
            finally { panel.Form.IsEnabled = true; panel.AllowApply(true); }
        }
        void Images()
        {
            var choices = new SwatchGrid(4, 64);
            choices.Choice("ChooseImage", null, async () => await LoadImage(null));
            foreach (var id in Gallery.Value)
                choices.Choice("Gallery_" + id, Thumbnail(id), async () => await LoadImage(id));
            panel.Fields.Add(choices);
            if (edit.Image == null) return;
            var bundled = Gallery.Value.Contains(edit.GalleryId);
            choices.Select(bundled ? "Gallery_" + edit.GalleryId : "ChooseImage");
            panel.Note(bundled ? L("Gallery_" + edit.GalleryId) : L("YourImage"));
            panel.Options("Placement", edit.Canvas.Frame.Placement, v => Frame(edit.Canvas.Frame with { Placement = v }));
        }
        void Build()
        {
            panel.Form.Reset();
            panel.Fields.Add(BackgroundChoices(edit, Select));
            if (edit.Tab is LookBackdrop.Solid or LookBackdrop.Gradient) Colors();
            else if (edit.Tab == LookBackdrop.Keep) Images();
            panel.Form.NextColumn();
            panel.Number("Padding", edit.Canvas.Padding, 0, 160, n => Change(edit.Canvas with { Padding = n }));
            panel.Number("Corners", edit.Canvas.Corners, 0, 60, n => Change(edit.Canvas with { Corners = n }));
            panel.Number("Shadow", edit.Canvas.Shadow, 0, 40, n => Change(edit.Canvas with { Shadow = n }));
            panel.Options("Frame", edit.Canvas.Frame.Preset, v => Frame(edit.Canvas.Frame with { Preset = v }));
            panel.Options("Horizontal", edit.Canvas.Frame.Horizontal, v => Frame(edit.Canvas.Frame with { Horizontal = v }));
            panel.Options("Vertical", edit.Canvas.Frame.Vertical, v => Frame(edit.Canvas.Frame with { Vertical = v }));
            if (Scene.Crop == null) panel.Toggle("Expand", edit.Canvas.Frame.Expand, b => Frame(edit.Canvas.Frame with { Expand = b }));
        }
        var restore = preview.FitForPreview();
        Select(tab);
        var apply = await ShowInspector(panel, true);
        if (preview != canvas) preview.Release();
        if (apply) Commit(edit.Preview, beforeTool, selection);
        else Present(beforeTool, selection);
        if (preview == canvas) restore();
    }

    internal static Stream OpenResource(string name) => typeof(EditorPage).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidDataException("Missing application asset: " + name);
}
