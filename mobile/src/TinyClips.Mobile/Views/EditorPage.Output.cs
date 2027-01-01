using SkiaSharp;

namespace TinyClips.Mobile;

internal sealed partial class EditorPage
{
    private async Task ReplaceSource()
    {
        var asset = await Media.Import(this, Scene.RemainingPixels + (long)Scene.Source.Width * Scene.Source.Height);
        if (asset == null) return;
        var panel = new Panel(this, L("Replace"), true);
        var preview = new PhotoCanvas(Scene) { ReadOnly = true };
        panel.Preview(preview);
        var proposal = Scene.Propose(asset, ReplacementPlacement.FitAndCenter);
        var warnings = new VerticalStackLayout { Spacing = 10 };
        panel.Options("Placement", ReplacementPlacement.FitAndCenter, p => { proposal = Scene.Propose(asset, p); Update(); });
        panel.Note(L("ReplaceWarning"));
        panel.Fields.Add(warnings);
        void Update()
        {
            panel.AllowApply(!proposal.IsCropEmpty);
            warnings.Clear();
            if (proposal.IsCropClipped || proposal.IsCropEmpty) warnings.Add(Caption(L(proposal.IsCropEmpty ? "EmptyCrop" : "ClippedCrop")));
            preview.IsVisible = !proposal.IsCropEmpty;
            if (proposal.IsCropEmpty) return;
            preview.Show(Scene.Replace(asset, proposal), EditTool.Select);
            for (var i = 0; i < proposal.Marks.Length; i++)
            {
                var index = i;
                var overflow = ScreenshotReplacement.Overflow(proposal.Marks[i], proposal.Frame);
                if (overflow == MarkOverflow.None) continue;
                warnings.Add(Caption($"{i + 1}. {Name(proposal.Marks[i])} · {Name(overflow)}"));
                if (proposal.BringIntoFrame(i).Marks[i] != proposal.Marks[i])
                    warnings.Add(ActionButton(L("BringIn"), () => { proposal = proposal.BringIntoFrame(index); Update(); }));
            }
        }
        Update();
        var apply = await panel.Show(true);
        preview.Release();
        if (apply) Commit(Scene.Replace(asset, proposal), EditTool.Select);
    }

    private async Task<bool> Review()
    {
        if (!session.NeedsReview) return true;
        var revision = session.Revision;
        var page = new ReviewPage(Scene);
        if (!await page.Show(this)) return false;
        session.Approve(revision);
        return true;
    }

    private async Task Export()
    {
        if (!await Review()) return;
        var revision = session.Revision;
        var scene = session.ForOutput(revision);
        var layout = scene.Layout();
        var panel = new Panel(this, L("Export"));
        string? destination = null;
        var settings = output;
        var dimensions = Caption("", 22, true);
        void Measure()
        {
            var size = ScreenshotExportSize.Create(layout.FrameSize, settings.Percent);
            dimensions.Text = $"{size.Width} × {size.Height} px";
        }
        void Build()
        {
            panel.Form.Reset();
            panel.Fields.Add(dimensions);
            Measure();
            panel.Note(L("OutputHint"));
            if (scene.Layers.Any(l => l.Mark.Tool == EditTool.Redact && l.Mark.RedactStyle != RedactionStyle.Solid))
                panel.Note(L("SoftWarning"));
            panel.Choice("Format", [SKEncodedImageFormat.Png, SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Webp],
                settings.Format, f => f == SKEncodedImageFormat.Webp ? "WebP" : f.ToString().ToUpperInvariant(), f =>
                {
                    settings = settings with { Format = f, Matte = f == SKEncodedImageFormat.Jpeg ? InkColor.White : null };
                    Build();
                });
            panel.Number("Scale", settings.Percent, 1, 100, n => { settings = settings with { Percent = (int)n }; Measure(); }, suffix: "%");
            if (settings.Format != SKEncodedImageFormat.Png)
                panel.Number("Quality", settings.Quality, 1, 100, n => settings = settings with { Quality = (int)n }, suffix: "%");
            if (settings.Format == SKEncodedImageFormat.Jpeg)
                panel.Swatch("Matte", settings.Matte!.Value, c => settings = settings with { Matte = c }, opaque: true);
            panel.Form.NextColumn();
            void Destination(string key, string label) => panel.Fields.Add(Panel.Item(key, L(label), () => { destination = key; panel.End(true); }));
#if BROWSER
            Destination("Download", "Download");
#else
            Destination("Photos", "SavePhotos");
            Destination("Files", "SaveFiles");
            Destination("Copy", "CopyImage");
            Destination("Share", "Share");
#endif
        }
        Build();
        if (!await ShowInspector(panel, true) || destination == null) return;
        output = settings;
        // Image clipboards on both platforms accept PNG regardless of the file format.
        var recipe = destination == "Copy" ? settings with { Format = SKEncodedImageFormat.Png, Matte = null } : settings;
        var data = await Working(() => Task.Run(() => PhotoRenderer.Encode(scene, recipe)));
        session.ForOutput(revision);
        if (await Media.Send(destination, data, recipe.Extension))
        {
            delivered = revision;
            await DisplayAlertAsync("Tiny Clips", L(destination == "Copy" ? "Copied" : "Saved"), L("Ok"));
        }
    }

    private async Task<T> Working<T>(Func<Task<T>> work)
    {
        var activity = Round(Progress(), 18, 16);
        activity.HorizontalOptions = activity.VerticalOptions = LayoutOptions.Center;
        stage.Add(activity);
        try { return await work(); }
        finally { stage.Remove(activity); }
    }
}

internal sealed class ReviewPage : ContentPage
{
    private readonly TaskCompletionSource<bool> approved = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly PhotoCanvas preview;

    public ReviewPage(PhotoScene scene)
    {
        Surface(this);
        Title = L("Review");
        SafeAreaEdges = SafeAreaEdges.All;
        var grid = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], Padding = 12, RowSpacing = 12 };
        var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 12 };
        preview = new PhotoCanvas(scene) { ReadOnly = true };
        header.Add(Group(Icon("Cancel", () => approved.TrySetResult(false))));
        header.Add(Caption(Title, 20, heading: true), 1, 0);
        header.Add(Group(Icon("Fit", () => { if (preview.IsFit) preview.ActualSize(); else preview.Fit(); })), 2, 0);
        grid.Add(header);
        grid.Add(preview, 0, 1);
        var footer = new VerticalStackLayout { Spacing = 10, MaximumWidthRequest = 500, HorizontalOptions = LayoutOptions.Center };
        footer.Add(Caption(L("ReviewHint"), 15));
        var confirm = ActionButton(L("CheckedImage"), () => approved.TrySetResult(true), true);
        preview.Failed += async error => { confirm.IsEnabled = false; await Report(this, error, "ActionFailed"); };
        footer.Add(confirm);
        grid.Add(footer, 0, 2);
        Content = grid;
    }

    public async Task<bool> Show(Page owner)
    {
        await owner.Navigation.PushModalAsync(this);
        var confirmed = await approved.Task;
        await owner.Navigation.PopModalAsync();
        preview.Release();
        return confirmed;
    }

    protected override bool OnBackButtonPressed() { approved.TrySetResult(false); return true; }
}
