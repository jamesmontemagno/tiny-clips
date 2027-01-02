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
    private readonly SymbolButton undo, redo, more, export, inspector;
    private readonly View bar;
    private View? toolbar, context;
    private Panel? inline;
    private bool wide, rail, collapsed, busy, reporting;
    private int railColumns = 1;
    private bool HasInspector => wide && !collapsed && !canvas.Cropping;
    private ShapeKind shape;
    private CalloutShape callout;
    private long delivered;
    private PhotoOutput output = new();
    private PhotoScene Scene => session.Scene;
    private EditTool Tool => canvas.Tool;
    private Layer? Selected => canvas.Selected;
#if !BROWSER
    private EditTool[] favorites = SettingsSheet.Favorites;
    private int featuredCount;
#endif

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
        more = Panel.MenuButton(() => draft == null ? ["SaveDraft", .. MoreActions] : MoreActions, key => Run(() => More(key)));
#endif
        export = Icon("Export", () => Run(Export, "ExportFailed"), true);
        zoom = DockAction(L("Fit"), SwitchZoom);
        zoom.Padding = new Thickness(10, 0);
        SemanticProperties.SetHint(zoom, L("ZoomHint"));
        var header = new Grid { Margin = new Thickness(12, 4), VerticalOptions = LayoutOptions.Start,
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)], ColumnSpacing = 6 };
#if BROWSER
        header.Add(Group(Icon("Back", Back), undo, redo));
        saveDraft = DraftButton(header);
#else
        header.Add(Group(Icon("Back", Back)));
        header.Add(Group(undo, redo), 1, 0);
#endif
        inspector = Icon("HideInspector", ToggleInspector);
        inspector.IsVisible = false;
        header.Add(Group(inspector, more), 3, 0);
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
#if !BROWSER
            // Native pickers and Android sheets need not appear in the MAUI modal stack.
            ReadyForNotice?.Invoke();
#endif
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
        if (draft != null)
        {
            if (!await FinishSave()) return;
        }
#if BROWSER
        else if (session.Revision != delivered && !await DisplayAlertAsync(L("Quick"), L("LeaveQuick"), L("Discard"), L("Cancel"))) return;
#else
        else if ((session.CanUndo || session.CanRedo) && !await SaveQuickEdit(leaving: true)) return;
#endif
        await Navigation.PopModalAsync();
        canvas.Release();
    }

    private void Adapt(bool force = false)
    {
        // A docked keyboard reduces height, not the space available beside the inspector.
        bool nextWide = ToolbarTools.IsWide(Width, Height, inline != null);
        bool nextRail = ToolbarTools.HasRail(Width, Height, nextWide);
        bool rebuild = nextWide != wide || nextRail != rail;
        wide = nextWide;
        side.IsVisible = HasInspector || inline != null;
        var frame = Scene.Layout().FrameSize;
        bool below = side.IsVisible && (!wide || Height > Width * 1.1 && frame.Width >= frame.Height);
        double panelHeight = below ? wide ? Math.Min(Height * .38, 520) : Height * .6 : 0;
        root.ColumnDefinitions[1].Width = new GridLength(side.IsVisible && !below ? Math.Clamp(Width * .33, 320, 376) : 0);
        root.RowDefinitions[1].Height = new GridLength(panelHeight);
        bool movedInspector = below != (Grid.GetRow(side) == 1);
        Grid.SetColumn(side, below ? 0 : 1);
        Grid.SetRow(side, below ? 1 : 0);

#if BROWSER
        int columns = wide && Height - panelHeight < (ToolbarTools.All.Length + 3) * 49 + 90 ? 2 : 1;
#else
        var (columns, count) = ToolbarTools.Fit(Width, Height - panelHeight, nextRail, wide, favorites.Length);
        rebuild |= featuredCount != count;
        featuredCount = count;
#endif
        rebuild |= columns != railColumns;
        if (!force && !rebuild && !movedInspector) return;
        inspector.IsVisible = wide;
        if (rebuild)
        {
            rail = nextRail;
            railColumns = columns;
            BuildToolbar();
        }
        if (inline == null) side.Content = HasInspector ? BuildInspector(below) : null;
        bar.IsVisible = inline == null && !canvas.Cropping;
        if (toolbar != null) toolbar.IsVisible = bar.IsVisible;
        ContextBar();
    }

    private void BuildToolbar()
    {
        if (toolbar != null) stage.Remove(toolbar);
        toolButtons.Clear();
#if BROWSER
        var featured = wide ? ToolbarTools.All : ToolbarTools.Compact;
#else
        var featured = favorites.Take(featuredCount);
#endif
        EditTool[] main = [EditTool.Select, EditTool.Crop, .. featured];
        var columns = rail ? railColumns : main.Length + 1;
        var rows = main.Length / columns + 1;
        var grid = new Grid();
        for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new(48));
        for (int i = 0; i < rows; i++) grid.RowDefinitions.Add(new(48));
        for (int i = 0; i < main.Length; i++)
        {
            var tool = main[i];
            var button = Icon("EditTool_" + tool, () => Run(() => ChooseTool(tool)));
            toolButtons.Add(tool, button);
            grid.Add(button, i % columns, i / columns);
        }
        var tools = Icon("Tools", () => Run(AllTools));
        grid.Add(tools, main.Length % columns, rows - 1);
        if (railColumns == 2 && main.Length % 2 == 0) Grid.SetColumnSpan(tools, 2);
        var scroll = new ScrollView { Content = grid, Orientation = rail ? ScrollOrientation.Vertical : ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never, VerticalScrollBarVisibility = ScrollBarVisibility.Never };
        toolbar = Floating(scroll, rail);
        // Maximum requests include the dock inset. Allow native rounding at fractional densities.
        if (rail)
        {
            scroll.WidthRequest = columns * 48;
            scroll.MaximumHeightRequest = rows * 49 + scroll.Margin.VerticalThickness;
        }
        else
        {
            scroll.HeightRequest = 48;
            scroll.MaximumWidthRequest = columns * 49 + scroll.Margin.HorizontalThickness;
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
        if (pendingMark is { } pending && pending.Tool == tool && canvas.Template?.Shape == pending.Shape && Selected == null)
            canvas.Template = pending;
        else pendingMark = null;
        undo.IsEnabled = session.CanUndo;
        redo.IsEnabled = session.CanRedo;
        SelectTool();
        RefreshZoom();
        Adapt(force: true);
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
        if (pendingMark?.Tool == layer.Mark.Tool && next.Layers.Length > Scene.Layers.Length) remember = true;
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
        pendingMark = null;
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
        context = null;
        int left = rail && !canvas.Cropping ? 40 + railColumns * 48 : 18;
        if (inline != null || HasInspector)
        {
            canvas.Insets = inline != null && !canvas.Adjusting ? new Thickness(20, 16) : new Thickness(left, 74, 18, 24);
            return;
        }
        if (zoom.Parent is Layout parent) parent.Remove(zoom);
        var items = new HorizontalStackLayout();
        if (canvas.Cropping)
        {
            var crop = canvas.ProposedCrop ?? Scene.Source.Extent;
            items.Add(Icon("Cancel", Back));
            items.Add(Icon("Reset", () => { canvas.ProposedCrop = null; canvas.Fit(); ContextBar(); }));
            items.Add(DockAction($"{crop.Width} × {crop.Height}", () => Run(AdjustCrop)));
            items.Add(Icon("Apply", () => Commit(Scene with { Crop = canvas.ProposedCrop }, EditTool.Select), true));
        }
        else if (Selected != null || canvas.Template != null)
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
        context.Margin = new Thickness(left - 10, 0, 8, bottom);
        stage.Add(context);
        canvas.Insets = new Thickness(left, canvas.Cropping ? 28 : 74, 18, bottom + 70);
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

    private Layer CenteredLayer(AnnotationSnapshot mark) =>
        Layer.Create(PhotoTools.Place(Scene, mark, Scene.Image.Center, Scene.Image.Center, lockShape: canvas.LockShape));

    private Task AddCentered()
    {
        if (canvas.Template is { } mark) Put(CenteredLayer(mark), false);
        return Task.CompletedTask;
    }

    private void ToggleInspector()
    {
        collapsed = !collapsed;
        inspector.Describe(L(collapsed ? "ShowInspector" : "HideInspector"));
        Adapt(force: true);
    }

    private ScrollView BuildInspector(bool twoColumns)
    {
        var form = new InspectorFields { Padding = 16 };
        var fields = form.Current;
        var mark = Selected?.Mark ?? canvas.Template;
        var header = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        var info = new VerticalStackLayout { Spacing = 2 };
        info.Add(Caption(mark != null ? Name(mark) : L("Editor"), 22, true));
        var size = ScreenshotExportSize.Create(Scene.Layout().FrameSize, 100);
        info.Add(Caption($"{size.Width} × {size.Height} px", 15, muted: true));
        header.Add(info);
        if (zoom.Parent is Layout parent) parent.Remove(zoom);
        header.Add(zoom, 1, 0);
        fields.Add(header);
        if (mark != null)
        {
            QuickSettings(fields, mark);
            var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
            var adjust = ActionButton(L("MoreSettings"), () => Run(EditMark), true);
            adjust.AutomationId = "Adjust";
            row.Add(adjust);
            var actions = new HorizontalStackLayout();
            AddMarkActions(actions);
            row.Add(actions, 1, 0);
            fields.Add(row);
        }
        void Backgrounds()
        {
            var background = ActionButton(Name(EditTool.Background), () => Run(BackgroundSettings));
            background.FontSize = 18;
            background.Padding = 0;
            background.HorizontalOptions = LayoutOptions.Start;
            fields.Add(background);
            fields.Add(BackgroundChoices(new PhotoBackgroundEdit(Scene), kind => Run(() => BackgroundSettings(kind))));
        }
        bool backgroundFirst = mark == null || twoColumns;
        if (backgroundFirst) Backgrounds();
        form.NextColumn();
        fields = form.Current;
        var layers = Caption(L("Layers"), 18, true);
        layers.Margin = new Thickness(0, twoColumns ? 0 : 10, 0, 2);
        fields.Add(layers);
        AddLayerRows(fields, PickLayer);
        if (!backgroundFirst) Backgrounds();
#if !BROWSER
        fields.Add(Panel.Item("Scan", L("Scan"), () => Run(Recognize)));
        fields.Add(Panel.Item("Styles", L("Styles"), () => Run(Styles)));
#endif
        return new ScrollView { Content = form };
    }

    private void AddLayerRows(VerticalStackLayout fields, Action<Layer> pick)
    {
        if (Scene.Layers.IsEmpty) fields.Add(Caption(L("NoMarks"), muted: true));
        for (int i = Scene.Layers.Length - 1; i >= 0; i--)
        {
            var l = Scene.Layers[i];
            var text = $"{i + 1}   {Name(l.Mark)}";
            fields.Add(Panel.Item("EditTool_" + l.Mark.Tool, text, () => pick(l), l == Selected));
        }
    }

    private void PickLayer(Layer layer)
    {
        Present(EditTool.Select, layer.Id);
        canvas.RevealSelection();
    }

    private async Task ShowLayers()
    {
        var panel = new Panel(this, L("Layers"));
        Layer? picked = null;
        AddLayerRows(panel.Fields, layer => { picked = layer; panel.End(true); });
        if (await ShowInspector(panel) && picked != null) PickLayer(picked);
    }

    private async Task<bool> ShowInspector(Panel panel, bool large = false)
    {
        if (!wide) return await panel.Show(large);
        inline = panel;
        side.Content = panel;
        Adapt(force: true);
        try { return await panel.Result; }
        finally
        {
            inline = null;
            Adapt(force: true);
        }
    }

    private static readonly string[] MoreActions = ["Layers",
#if !BROWSER
        "Scan", "Styles", "Settings",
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
            case "SaveDraft" when draft == null: await SaveQuickEdit(leaving: false); break;
            case "Scan": await Recognize(); break;
            case "Styles": await Styles(); break;
            case "Settings":
                await SettingsSheet.Show(this, () => root.RowDefinitions[1].Height.Value);
                var updated = SettingsSheet.Favorites;
                if (!favorites.SequenceEqual(updated))
                {
                    favorites = updated;
                    featuredCount = -1;
                    Adapt();
                }
                break;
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
        Section("Markup", ToolbarTools.Drawing);
        panel.Form.NextColumn();
        Section("Focus", ToolbarTools.Focus);
#if !BROWSER
        panel.Fields.Add(Panel.Item("Scan", L("Scan"), () => panel.End(true)));
#endif
        Section("Frame", EditTool.Crop, EditTool.Background);
        panel.Toggle("Snap", canvas.Snap, b => canvas.Snap = b);
        if (!await ShowInspector(panel, true)) return;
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
            var locked = canvas.LockShape;
            if (!HasInspector) panel.Toggle("LockAspect", locked, b => locked = b);
            foreach (var kind in Enum.GetValues<ShapeKind>())
                panel.Fields.Add(ActionButton(Name(kind), () => { shape = kind; panel.End(true); }));
            if (!await ShowInspector(panel, true)) return;
            canvas.LockShape = locked;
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
