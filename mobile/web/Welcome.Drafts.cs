using System.Runtime.InteropServices.JavaScript;

namespace TinyClips.Mobile;

internal sealed partial class Welcome
{
    private readonly VerticalStackLayout gallery = new() { Spacing = 16, IsVisible = false };
    private readonly Grid tiles = new() { ColumnSpacing = 16, RowSpacing = 16 };
    private readonly Dictionary<string, Action> hidePreviews = [];
    private bool refreshing;
    private int request;
    public bool ManagingDraft { get; private set; }

    [JSImport("keepDraftFocus", "navigation")] private static partial void KeepDraftFocus();

    private void AddGallery(VerticalStackLayout intro, Image art, Label title, Label hint, Button open, Button paste)
    {
        var body = new VerticalStackLayout { Padding = intro.Padding, Spacing = 36, MaximumWidthRequest = 420 };
        intro.Padding = 0;
        intro.HorizontalOptions = LayoutOptions.Fill;
        var header = new Grid { RowSpacing = 16, ColumnSpacing = 16,
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)] };
        var actions = new Grid { RowSpacing = 12, ColumnSpacing = 16,
            VerticalOptions = LayoutOptions.Center, ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)] };
        open.AutomationId = "OpenImage";
        actions.Add(open);
        actions.Add(paste, 0, 1);
        header.Add(intro);
        header.Add(actions, 0, 1);
        body.Add(header);
        body.Add(gallery);
        Content = body;

        void Arrange()
        {
            bool populated = gallery.IsVisible;
            bool wide = populated && Width >= 840;
            bool row = populated && Width >= 448;
            body.MaximumWidthRequest = populated ? 1000 : 420;
            intro.MaximumWidthRequest = actions.MaximumWidthRequest = wide ? 480 : 420;
            VerticalOptions = populated ? LayoutOptions.Fill : LayoutOptions.Center;
            art.IsVisible = !populated;
            title.HorizontalTextAlignment = hint.HorizontalTextAlignment = wide ? TextAlignment.Start : TextAlignment.Center;
            hint.Margin = new Thickness(0, 0, 0, populated ? 0 : 12);
            header.RowSpacing = wide ? 0 : 16;
            actions.RowSpacing = row ? 0 : 12;
            Grid.SetColumnSpan(intro, wide ? 1 : 2);
            Grid.SetColumnSpan(actions, wide ? 1 : 2);
            Grid.SetColumn(actions, wide ? 1 : 0);
            Grid.SetRow(actions, wide ? 0 : 1);
            Grid.SetColumnSpan(open, row ? 1 : 2);
            Grid.SetColumnSpan(paste, row ? 1 : 2);
            Grid.SetColumn(paste, row ? 1 : 0);
            Grid.SetRow(paste, row ? 0 : 1);
            ArrangeTiles();
        }
        SizeChanged += (_, _) => Arrange();
        gallery.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IsVisible)) Arrange(); };
        Arrange();
    }

    private void ArrangeTiles()
    {
        int columns = Math.Clamp((int)(Width - 32) / 232, 1, 4);
        if (tiles.ColumnDefinitions.Count == columns) return;
        tiles.ColumnDefinitions.Clear();
        tiles.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++) tiles.ColumnDefinitions.Add(new(GridLength.Star));
        for (int i = 0; i < tiles.Children.Count; i++)
        {
            if (i % columns == 0) tiles.RowDefinitions.Add(new(GridLength.Auto));
            var tile = (View)tiles.Children[i];
            Grid.SetColumn(tile, i % columns);
            Grid.SetRow(tile, i / columns);
        }
    }

    public void InvalidatePreview(string? id)
    {
        request++; // A list read already in flight must not restore those pixels.
        if (id == null)
        {
            foreach (var invalidate in hidePreviews.Values) invalidate();
            hidePreviews.Clear();
        }
        else if (hidePreviews.Remove(id, out var hide)) hide();
    }

    private void ClearGallery()
    {
        hidePreviews.Clear();
        tiles.Clear();
        gallery.Clear();
    }

    public async void Refresh(Page page)
    {
        if (ManagingDraft || page.Navigation.ModalStack.Count > 0) return;
        int latest = ++request;
        if (refreshing) return;
        refreshing = true;
        try
        {
            var entries = await BrowserDraft.List();
            if (request != latest) return;
            KeepDraftFocus();
            ClearGallery();
            gallery.IsVisible = entries.Count > 0;
            if (!gallery.IsVisible) return;
            gallery.Add(Caption(L("WebDrafts"), 22, heading: true));
            foreach (var (draft, preview) in entries) tiles.Add(Tile(page, draft, preview));
            tiles.ColumnDefinitions.Clear();
            ArrangeTiles();
            gallery.Add(tiles);
        }
        catch (Exception e) when (IsUserError(e))
        {
            System.Diagnostics.Trace.TraceWarning("Browser drafts unavailable: {0}", e.GetType().Name);
            if (request != latest) return;
            ClearGallery();
            gallery.IsVisible = true;
            gallery.Add(Caption(L("WebStorageFailed")));
            gallery.Add(ActionButton(L("Retry"), () => Refresh(page)));
        }
        finally
        {
            refreshing = false;
            if (latest != request) Refresh(page);
        }
    }

    private View Tile(Page page, BrowserDraft draft, byte[]? preview)
    {
        string name = draft.File?.Name ?? L("WebUntitled");
        string? date = draft.File?.Edited.LocalDateTime.ToString("g");
        var card = new Grid { AutomationId = "Draft-" + draft.Id, RowDefinitions = [new(144), new(GridLength.Auto)] };
        var picture = new ContentView { Padding = 12, InputTransparent = true };
        AutomationProperties.SetIsInAccessibleTree(picture, false);
        card.Add(picture);
        var info = new VerticalStackLayout { Spacing = 4, Padding = new Thickness(16, 4, 48, 16), InputTransparent = true };
        AutomationProperties.SetIsInAccessibleTree(info, false);
        var title = Caption(name, 16);
        title.FontAttributes = FontAttributes.Bold;
        title.LineBreakMode = LineBreakMode.TailTruncation;
        info.Add(title);
        if (date != null) info.Add(Caption(date, 14, muted: true));
        card.Add(info, 0, 1);
        var open = ActionButton("", () => Run(page, async () =>
        {
            PhotoSession? session;
            try { session = await draft.Open(); }
            catch (JSException error) { await Report(page, error, "WebStorageFailed"); return; }
            if (session == null) { await ChangedElsewhere(page); return; }
            // Don't flash the old preview when the editor slides away after a redaction.
            picture.Content = null;
            await page.Navigation.PushModalAsync(new EditorPage(session, draft));
        }, "UnreadableDraft"));
        open.AutomationId = "OpenDraft";
        open.CornerRadius = 16;
        ToolTipProperties.SetText(open, name);
        Grid.SetRowSpan(open, 2);
        card.Add(open);
        var more = Icon("More", () => Run(page, () => Manage(page, draft), "WebStorageFailed"));
        more.HorizontalOptions = LayoutOptions.End;
        card.Add(more, 0, 1);

        void ShowPreview(byte[]? image)
        {
            string? state = null;
            if (image != null)
                picture.Content = new Image { Source = ImageSource.FromStream(() => new MemoryStream(image)), Aspect = Aspect.AspectFit };
            else
            {
                state = L(draft.File == null ? "UnreadableDraft" : draft.File.Replacement ? "ReviewRequired" : "WebNoPreview");
                var label = Caption(state, 14, muted: true);
                label.HorizontalTextAlignment = TextAlignment.Center;
                picture.Content = label;
            }
            var description = string.Join(", ", new[] { name, date, state }.OfType<string>());
            SemanticProperties.SetDescription(open, Format("WebOpenDraft", description));
            more.Describe($"{L("More")}, {description}");
        }
        ShowPreview(preview);
        if (preview != null) hidePreviews[draft.Id] = () => ShowPreview(null);
        return Round(card);
    }

    private async void Run(Page page, Func<Task> action, string error)
    {
        if (ManagingDraft || Media.ReadingImage || page.Navigation.ModalStack.Count > 0) return;
        ManagingDraft = true;
        request++;
        try { await Guard(page, action, error); }
        finally { ManagingDraft = false; Refresh(page); }
    }

    private static Task ChangedElsewhere(Page page) => page.DisplayAlertAsync(L("WebDrafts"), L("WebDraftChanged"), L("Ok"));

    private static async Task Manage(Page page, BrowserDraft draft)
    {
        string[] actions = draft.File == null ? ["Delete"] : ["Rename", "Delete"];
        var choice = await Panel.Menu(page, L("WebDrafts"), draft.File?.Name, actions);
        if (choice == "Delete" && await page.DisplayAlertAsync(L("Delete"), L("DeleteDraft"), L("Delete"), L("Cancel")))
        {
            if (!await draft.Delete()) await ChangedElsewhere(page);
        }
        if (choice == "Rename")
        {
            var name = await page.DisplayPromptAsync(L("Rename"), "", L("Save"), L("Cancel"),
                placeholder: L("Name"), maxLength: 80, initialValue: draft.File?.Name ?? "");
            if (name == null) return;
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
                await page.DisplayAlertAsync(L("Name"), L("EnterName"), L("Ok"));
            else if (!await draft.Rename(name.Trim())) await ChangedElsewhere(page);
        }
    }
}
