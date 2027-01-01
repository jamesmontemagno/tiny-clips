using SkiaSharp;

namespace TinyClips.Mobile;

internal sealed partial class EditorPage : ContentPage
{
    private readonly PhotoSession session;
    private readonly PhotoCanvas canvas;
    private readonly Grid stage = new();
    private readonly Grid root = new() { SafeAreaEdges = SafeAreaEdges.All,
        ColumnDefinitions = [new(GridLength.Star), new(0)], RowDefinitions = [new(GridLength.Star), new(0)] };
    private readonly ContentView side = new();
    private readonly Dictionary<EditTool, SymbolButton> toolButtons = [];
    private readonly Button zoom;
    private readonly SymbolButton undo, redo, more, export;
    private readonly View bar;
    private View? toolbar, context;
    private Panel? inline;
    private bool wide, rail, busy, reporting;
    private ShapeKind shape;
    private CalloutShape callout;
    private long delivered;
    private PhotoOutput output = new();
    private PhotoScene Scene => session.Scene;
    private EditTool Tool => canvas.Tool;
    private Layer? Selected => canvas.Selected;
    private static readonly EditTool[] DrawingTools = [EditTool.Arrow, EditTool.Line, EditTool.Pen, EditTool.Shape, EditTool.Text,
        EditTool.Callout, EditTool.Counter,
#if !BROWSER
        EditTool.Emoji,
#endif
        EditTool.Pointer, EditTool.Image];

    internal EditorPage(PhotoSession session)
    {
        this.session = session;
        Title = L("Editor");
        SafeAreaEdges = SafeAreaEdges.All;
        Surface(this);
        canvas = new PhotoCanvas(Scene);
        stage.Add(canvas);
        root.Add(stage);
        Surface(side, true);
        root.Add(side, 1, 0);
        Content = root;

        undo = Icon("Undo", () => ChangeHistory(false));
        redo = Icon("Redo", () => ChangeHistory(true));
#if BROWSER
        more = Icon("More", () => Run(async () => await More(await Panel.Menu(this, L("Editor"), null, MoreActions))));
#else
        more = Panel.MenuButton(MoreActions, key => Run(() => More(key)));
#endif
        export = Icon("Export", () => Run(Export, "ExportFailed"), true);
        zoom = DockAction(L("Fit"), SwitchZoom);
        zoom.Padding = new Thickness(10, 0);
        SemanticProperties.SetHint(zoom, L("ZoomHint"));
        var header = new Grid { Margin = new Thickness(12, 4), VerticalOptions = LayoutOptions.Start,
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)], ColumnSpacing = 6 };
        header.Add(Group(Icon("Back", Back)));
        header.Add(Group(undo, redo), 1, 0);
        header.Add(Group(more), 3, 0);
        header.Add(export, 4, 0);
        bar = header;
        stage.Add(header);
        canvas.Edited += layer => Put(layer, remember: false);
        canvas.Picked += layer => Present(Tool, layer?.Id);
        canvas.CropResized += ContextBar;
        canvas.Zoomed += RefreshZoom;
        canvas.Failed += async error =>
        {
            if (reporting) return;
            reporting = true;
            canvas.CancelGesture();
            await Report(this, error, "ActionFailed");
            reporting = false;
        };
        side.IsVisible = false;
        BuildToolbar();
        Present(EditTool.Select);
        SizeChanged += (_, _) => Dispatcher.Dispatch(() => Adapt());
    }

    protected override void OnDisappearing()
    {
        canvas.CancelGesture();
        base.OnDisappearing();
    }

    private async void Run(Func<Task> action, string error = "ActionFailed")
    {
        if (busy) return;
        busy = true;
        canvas.CancelGesture();
        var readOnly = canvas.ReadOnly;
        canvas.ReadOnly = true;
        try { await Guard(this, action, error); }
        finally
        {
            busy = false;
            canvas.ReadOnly = readOnly;
            canvas.Refresh();
        }
    }

    private void Back()
    {
        if (inline != null) { inline.End(false); return; }
        if (canvas.Cropping) { Present(EditTool.Select); return; }
        Run(Leave);
    }

    protected override bool OnBackButtonPressed() { Back(); return true; }

    private async Task Leave()
    {
#if !BROWSER
        if (draft != null)
        {
            if (!await FinishSave()) return;
        }
        else
#endif
        if (session.Revision != delivered && !await DisplayAlertAsync(L("Quick"), L("LeaveQuick"), L("Discard"), L("Cancel"))) return;
        await Navigation.PopModalAsync();
        canvas.Release();
    }

    private void Adapt(bool panelClosed = false)
    {
        // A docked keyboard reduces height, not the space available beside the inspector.
        bool nextWide = Width >= 740 && (Height >= 440 || inline != null);
        bool nextRail = nextWide || Width > Height && Width >= 560;
        root.ColumnDefinitions[1].Width = new GridLength(nextWide ? Math.Clamp(Width * .32, 288, 344) : 0);
        if (!panelClosed && nextWide == wide && nextRail == rail) return;
        wide = nextWide;
        if (nextRail != rail)
        {
            rail = nextRail;
            BuildToolbar();
        }
        if (wide) BuildInspector();
        else if (inline == null) side.Content = null;
        PositionPanel();
    }

    private void BuildToolbar()
    {
        if (toolbar != null) stage.Remove(toolbar);
        toolButtons.Clear();
        EditTool[] main = [EditTool.Select, EditTool.Crop, EditTool.Arrow, EditTool.Pen, EditTool.Text, EditTool.Redact];
        StackBase stack = rail ? new VerticalStackLayout() : new HorizontalStackLayout();
        foreach (var tool in main)
        {
            var button = Icon("EditTool_" + tool, () => Run(() => ChooseTool(tool)));
            toolButtons.Add(tool, button);
            stack.Add(button);
        }
        stack.Add(Icon("Tools", () => Run(AllTools)));
        var scroll = new ScrollView { Content = stack, Orientation = rail ? ScrollOrientation.Vertical : ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never, VerticalScrollBarVisibility = ScrollBarVisibility.Never };
        toolbar = Floating(scroll, rail);
        // Maximum requests include the dock inset. Allow native rounding at fractional densities.
        var length = stack.Children.Count * 49;
        if (rail)
        {
            scroll.WidthRequest = 48;
            scroll.MaximumHeightRequest = length + scroll.Margin.VerticalThickness;
        }
        else
        {
            scroll.HeightRequest = 48;
            scroll.MaximumWidthRequest = length + scroll.Margin.HorizontalThickness;
        }
        toolbar.VerticalOptions = rail ? LayoutOptions.Center : LayoutOptions.End;
        toolbar.HorizontalOptions = rail ? LayoutOptions.Start : LayoutOptions.Center;
        toolbar.Margin = rail ? new Thickness(12, 64, 0, 8) : new Thickness(10, 0, 10, 8);
        toolbar.IsVisible = !canvas.Cropping;
        stage.Add(toolbar);
        SelectTool();
    }

    private void SelectTool()
    {
        foreach (var pair in toolButtons) pair.Value.Select(pair.Key == Tool);
    }

    private void Present(EditTool tool, Guid? selected = null)
    {
        canvas.Show(Scene, tool, selected);
        canvas.Template = tool is EditTool.Select or EditTool.Crop or EditTool.Image or EditTool.Text or EditTool.Callout or EditTool.Emoji
            ? null : PhotoTools.Template(Scene, tool, shape, callout);
        undo.IsEnabled = session.CanUndo;
        redo.IsEnabled = session.CanRedo;
        bar.IsVisible = !canvas.Cropping;
        if (toolbar != null) toolbar.IsVisible = !canvas.Cropping;
        SelectTool();
        RefreshZoom();
        ContextBar();
        BuildInspector();
    }

    private void Commit(PhotoScene next, EditTool tool, Guid? selected = null)
    {
        if (session.Commit(next)) Changed();
        Present(tool, selected);
    }

    partial void Changed();

    private void Put(Layer layer, bool remember)
    {
        var next = Scene.Put(layer);
        if (remember && next != Scene)
        {
            next = Remember(next, layer.Mark);
#if !BROWSER
            RememberDefault(next.Style.Tools);
#endif
        }
        var tool = layer.Mark.Tool;
        var continueDrawing = Tool == tool && tool is EditTool.Pen or EditTool.Arrow or EditTool.Line or EditTool.Shape or EditTool.Redact or EditTool.Counter;
        Commit(next, continueDrawing ? tool : EditTool.Select, layer.Id);
    }

    private static PhotoScene Remember(PhotoScene scene, AnnotationSnapshot mark)
    {
        var tools = PhotoTools.Remember(scene.Style.Tools, mark, Math.Min(scene.Visible.Width, scene.Visible.Height));
        return scene with { Style = scene.Style with { Tools = tools } };
    }

    private void ChangeHistory(bool forward)
    {
        if (busy || canvas.Cropping || !(forward ? session.CanRedo : session.CanUndo)) return;
        var selected = Selected?.Id;
        if (forward) session.Redo(); else session.Undo();
        Changed();
        Present(Tool, selected);
    }

    private void SwitchZoom()
    {
        if (canvas.IsFit) canvas.ActualSize(); else canvas.Fit();
        RefreshZoom();
    }

    private void RefreshZoom() => zoom.Text = canvas.IsFit ? L("Fit") : canvas.PixelScale.ToString("P0");

    private void ContextBar()
    {
        if (context != null) stage.Remove(context);
        if (zoom.Parent is Layout parent) parent.Remove(zoom);
        if (inline != null)
        {
            context = null;
            canvas.Insets = new Thickness(16, 8);
            return;
        }
        var items = new HorizontalStackLayout();
        if (canvas.Cropping)
        {
            var crop = canvas.ProposedCrop ?? Scene.Source.Extent;
            items.Add(Icon("Cancel", Back));
            items.Add(Icon("Reset", () => { canvas.ProposedCrop = null; canvas.Fit(); ContextBar(); }));
            items.Add(DockAction($"{crop.Width} × {crop.Height}", () => Run(AdjustCrop)));
            items.Add(Icon("Apply", () => Commit(Scene with { Crop = canvas.ProposedCrop }, EditTool.Select), true));
        }
        else if (!wide && (Selected != null || canvas.Template != null))
        {
            var mark = Selected?.Mark ?? canvas.Template!;
            var label = DockAction(Name(mark), () => Run(EditMark));
            label.Padding = new Thickness(4, 4);
            label.MaximumWidthRequest = Math.Clamp(Width - 194, 80, 176);
            items.Add(Icon("Adjust", () => Run(EditMark)));
            items.Add(label);
            AddMarkActions(items);
        }
        else
        {
            items.Add(zoom);
            if (!wide) items.Add(Icon("Layers", () => Run(ShowLayers)));
        }
        context = Floating(items);
        context.HorizontalOptions = LayoutOptions.Center;
        context.VerticalOptions = LayoutOptions.End;
        var bottom = canvas.Cropping || rail ? 8 : 72;
        context.Margin = new Thickness(rail && !canvas.Cropping ? 72 : 8, 0, 8, bottom);
        stage.Add(context);
        canvas.Insets = new Thickness(rail && !canvas.Cropping ? 88 : 18, canvas.Cropping ? 28 : 74, 18, bottom + 70);
        canvas.Refresh();
    }

    private void AddMarkActions(HorizontalStackLayout items)
    {
        if (Selected is { } layer)
        {
            if (layer.Mark.Tool != EditTool.Spotlight) items.Add(Icon("Duplicate", () => Run(() =>
            {
                Commit(Scene.Duplicate(layer, out var copy), EditTool.Select, copy);
                return Task.CompletedTask;
            })));
            items.Add(Icon("Delete", () => { if (!busy) Commit(Scene with { Layers = Scene.Layers.Remove(layer) }, EditTool.Select); }));
        }
        else items.Add(Icon("Add", () => Run(AddCentered)));
    }

    private Task AddCentered()
    {
        if (canvas.Template is { } mark)
            Put(Layer.Create(PhotoTools.Place(Scene, mark, Scene.Image.Center, Scene.Image.Center)), false);
        return Task.CompletedTask;
    }

    private void BuildInspector()
    {
        if (!wide || inline != null) return;
        var fields = new VerticalStackLayout { Padding = 20, Spacing = 12 };
        var mark = Selected?.Mark ?? canvas.Template;
        fields.Add(Caption(mark != null ? Name(mark) : canvas.Cropping ? Name(Tool) : L("Editor"), 24, true));
        var size = ScreenshotExportSize.Create(Scene.Layout().FrameSize, 100);
        fields.Add(Caption($"{size.Width} × {size.Height} px", 15, muted: true));
        if (canvas.Cropping)
        {
            fields.Add(ActionButton(L("Adjust"), () => Run(AdjustCrop)));
        }
        else
        {
            if (mark != null)
            {
                var actions = new HorizontalStackLayout();
                actions.Add(Icon("Adjust", () => Run(EditMark), true));
                AddMarkActions(actions);
                fields.Add(actions);
            }
            else
            {
                fields.Add(Panel.Item("EditTool_Background", Name(EditTool.Background), () => Run(BackgroundSettings)));
#if !BROWSER
                fields.Add(Panel.Item("Scan", L("Scan"), () => Run(Recognize)));
                fields.Add(Panel.Item("Styles", L("Styles"), () => Run(Styles)));
#endif
            }
            fields.Add(Caption(L("Layers"), 18, true));
            AddLayerRows(fields, PickLayer);
        }
        side.Content = new ScrollView { Content = fields };
    }

    private void AddLayerRows(VerticalStackLayout fields, Action<Layer> pick)
    {
        if (Scene.Layers.IsEmpty) fields.Add(Caption(L("NoMarks"), muted: true));
        for (int i = Scene.Layers.Length - 1; i >= 0; i--)
        {
            var l = Scene.Layers[i];
            var row = ActionButton($"{i + 1}   {Name(l.Mark)}", () => pick(l), l == Selected);
            fields.Add(row);
        }
    }

    private void PickLayer(Layer layer)
    {
        Present(EditTool.Select, layer.Id);
        canvas.Focus(ScreenshotCropFrame.VisualBounds(layer.Mark));
        RefreshZoom();
    }

    private async Task ShowLayers()
    {
        var panel = new Panel(this, L("Layers"));
        Layer? picked = null;
        AddLayerRows(panel.Fields, layer => { picked = layer; panel.End(true); });
        if (await ShowInspector(panel) && picked != null) PickLayer(picked);
    }

    private void PositionPanel()
    {
        var stacked = inline != null && !wide;
        side.IsVisible = wide || stacked;
        Grid.SetColumn(side, stacked ? 0 : 1);
        Grid.SetRow(side, stacked ? 1 : 0);
        root.RowDefinitions[1].Height = stacked ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        bar.IsVisible = inline == null && !canvas.Cropping;
        if (toolbar != null) toolbar.IsVisible = bar.IsVisible;
        ContextBar();
    }

    private async Task<bool> ShowInspector(Panel panel, bool large = false)
    {
        if (!wide) return await panel.Show(large);
        inline = panel;
        PositionPanel();
        side.Content = panel;
        try { return await panel.Result; }
        finally
        {
            inline = null;
            Adapt(panelClosed: true);
        }
    }

    private static readonly string[] MoreActions = ["Layers",
#if !BROWSER
        "Scan", "Styles",
#endif
        "EditTool_Background", "Replace", "Fit", "Reset"];

    private async Task More(string? action)
    {
        switch (action)
        {
            case "Layers": await ShowLayers(); break;
            case "Fit": SwitchZoom(); break;
            case "EditTool_Background": await BackgroundSettings(); break;
            case "Replace": await ReplaceSource(); break;
            case "Reset":
                if (await DisplayAlertAsync(L("Reset"), L("ResetEdit"), L("Reset"), L("Cancel")))
                    Commit(PhotoScene.Open(Scene.Source), EditTool.Select);
                break;
#if !BROWSER
            case "Scan": await Recognize(); break;
            case "Styles": await Styles(); break;
#endif
        }
    }

    private async Task AllTools()
    {
        var panel = new Panel(this, L("Tools"));
        EditTool? choice = null;
        void Section(string title, params EditTool[] tools)
        {
            panel.Heading(title);
            var grid = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 8, RowSpacing = 8 };
            for (int i = 0; i < tools.Length; i++)
            {
                var tool = tools[i];
                if (i % 2 == 0) grid.RowDefinitions.Add(new(GridLength.Auto));
                grid.Add(Panel.Item("EditTool_" + tool, Name(tool), () => { choice = tool; panel.End(true); }), i % 2, i / 2);
            }
            panel.Fields.Add(grid);
        }
        Section("Markup", DrawingTools);
        Section("Focus", EditTool.Redact, EditTool.Spotlight, EditTool.Magnify);
#if !BROWSER
        panel.Fields.Add(Panel.Item("Scan", L("Scan"), () => panel.End(true)));
#endif
        Section("Frame", EditTool.Crop, EditTool.Background);
        panel.Toggle("Snap", canvas.Snap, b => canvas.Snap = b);
        if (!await panel.Show(true)) return;
        if (choice.HasValue) await ChooseTool(choice.Value);
#if !BROWSER
        else await Recognize();
#endif
    }

    private async Task ChooseTool(EditTool tool)
    {
        if (tool == EditTool.Background) { await BackgroundSettings(); return; }
        if (tool == EditTool.Image)
        {
            var asset = await Media.Import(this, Scene.RemainingPixels);
            if (asset == null) return;
            var bounds = ScreenshotImageGeometry.Place(asset.Width, asset.Height, Scene.Image);
            Put(Layer.Create(PhotoTools.Template(Scene, EditTool.Image) with { Bounds = bounds }, asset), false);
            return;
        }
        if (tool is EditTool.Text or EditTool.Callout or EditTool.Emoji)
        {
            await EditLabel(tool);
            return;
        }
        if (tool == EditTool.Shape)
        {
            var panel = new Panel(this, Name(tool));
            foreach (var kind in Enum.GetValues<ShapeKind>())
                panel.Fields.Add(ActionButton(Name(kind), () => { shape = kind; panel.End(true); }));
            if (!await ShowInspector(panel, true)) return;
        }
        Present(tool);
    }

    private async Task AdjustCrop()
    {
        var panel = new Panel(this, Name(EditTool.Crop), true);
        var full = Scene.Source.Extent;
        var crop = canvas.ProposedCrop ?? full;
        void Check() => panel.AllowApply(crop.X + crop.Width <= full.Width && crop.Y + crop.Height <= full.Height);
        panel.Note($"{full.Width} × {full.Height} px");
        panel.Number("PositionX", crop.X, 0, full.Width - 1, n => { crop = crop with { X = (int)n }; Check(); }, slider: false);
        panel.Number("PositionY", crop.Y, 0, full.Height - 1, n => { crop = crop with { Y = (int)n }; Check(); }, slider: false);
        panel.Number("Width", crop.Width, 1, full.Width, n => { crop = crop with { Width = (int)n }; Check(); }, slider: false);
        panel.Number("Height", crop.Height, 1, full.Height, n => { crop = crop with { Height = (int)n }; Check(); }, slider: false);
        if (await ShowInspector(panel))
        {
            canvas.ProposedCrop = crop == full ? null : crop;
            ContextBar();
        }
    }
}
