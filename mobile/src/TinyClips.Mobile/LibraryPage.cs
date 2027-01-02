namespace TinyClips.Mobile;

internal sealed class LibraryPage : ContentPage
{
    private readonly Grid root = new() { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
    private readonly ContentView body = new();
    private readonly Button incoming;
    private bool busy;
    private bool reload = true;
    private bool initialized;
    private bool active;
    private bool noticePending;
    private bool Editing => Navigation.ModalStack.Count > 0 || (busy && !reload);

    public LibraryPage()
    {
        Title = "Tiny Clips";
        var settings = new ToolbarItem { Text = L("Settings"), IconImageSource = SettingsSheet.Gear, AutomationId = "Settings" };
        settings.Clicked += (_, _) => Run(() => SettingsSheet.Show(this), "ActionFailed");
        ToolbarItems.Add(settings);
        SafeAreaEdges = SafeAreaEdges.All;
        Surface(this);
        incoming = ActionButton(L("Incoming"), () => Run(OpenIncoming, "ImportFailed"), true);
        incoming.IsVisible = false;
        incoming.Margin = 16;
        root.Add(incoming);
        root.Add(body, 0, 1);
        Content = root;
        Loaded += (_, _) => RefreshInbox();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (reload) Run(Reload);
    }

    private async void Run(Func<Task> action, string error = "LibraryFailed")
    {
        if (busy) return;
        busy = true;
        try { await Guard(this, action, error); }
        finally { busy = false; RefreshInbox(); }
    }

    public void SetActive(bool value)
    {
        active = value;
        if (active) RefreshInbox();
    }

    public async Task Receive(Action<bool> store)
    {
        // A provider can finish long after the user has opened or closed another edit.
        bool autoOpen = !Editing;
        await Task.Run(() => store(autoOpen));
        noticePending |= !autoOpen;
        RefreshInbox();
    }

    private void NotifyQueued()
    {
        if (noticePending && active && !busy && Navigation.ModalStack.LastOrDefault() is EditorPage editor
            && editor.TryNotifyQueued()) noticePending = false;
    }

    private void RefreshInbox()
    {
        try
        {
            if (!Editing && (!active || !IsLoaded || busy)) return;
            var inbox = Inbox.Current;
            var count = inbox.Pending().Length;
            if (count != 0 && inbox.TakeArrival() is { } path)
            {
                if (!Editing)
                {
                    noticePending = count > 1;
                    Run(() => OpenShared(path, quick: true), "ImportFailed");
                    return;
                }
                noticePending = true;
            }
            if (count == 0 || !Editing) noticePending = false;
            NotifyQueued();
            incoming.IsVisible = count != 0 && !busy;
            incoming.Text = $"{L("Incoming")} ({count})";
        }
        catch (Exception e) when (IsUserError(e))
        {
            System.Diagnostics.Trace.TraceWarning("Inbox unavailable: {0}", e.GetType().Name);
            incoming.Text = L("InboxFailed");
            incoming.IsVisible = true;
        }
    }

    private async Task Reload()
    {
        body.Content = Progress();
        IReadOnlyList<DraftInfo> items;
        try
        {
            if (!initialized) { Media.CleanHandoffs(); initialized = true; }
            bool cleanupDeferred;
            do
            {
                (items, cleanupDeferred) = await Task.Run(() =>
                {
                    var library = Media.Library;
                    return (library.List(), library.CleanupDeferred);
                });
            } while (cleanupDeferred && await DisplayAlertAsync(L("Drafts"), L("DraftCleanupFailed"), L("Retry"), L("Close")));
        }
        catch (Exception e) when (IsUserError(e))
        {
            body.Content = ActionButton(L("Retry"), () => Run(Reload));
            throw;
        }
        void Start(bool quick) => Run(async () =>
        {
            if (await Media.Import(this, quick: quick) is { } image) await Begin(image, quick);
        }, "ImportFailed");
        if (items.Count == 0) body.Content = new Welcome(Start);
        else
        {
            // The native collection subscribes to its layout. Don't resize or reuse it after removing the list.
            var layout = new GridItemsLayout(2, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 12, VerticalItemSpacing = 12 };
            var list = new CollectionView { ItemsLayout = layout, ItemTemplate = new DataTemplate(Tile), ItemsSource = items,
                SelectionMode = SelectionMode.None, Margin = new Thickness(16, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Never };
            list.SizeChanged += (_, _) => layout.Span = Math.Clamp((int)list.Width / 160, 1, 6);
            var header = new VerticalStackLayout { Spacing = 6, Padding = new Thickness(4, 16, 4, 20) };
            header.Add(Caption(L("Drafts"), 28, true));
            header.Add(Caption(L("DraftHint"), 15, muted: true));
            list.Header = header;
            var footer = new BoxView { Color = Colors.Transparent, HeightRequest = 90 };
            list.Footer = footer;
            var stage = new Grid();
            stage.Add(list);
            var actions = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)],
                RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)] };
            var open = ActionButton(L("New"), () => Start(false), true);
            var quick = DockAction(L("Quick"), () => Start(true));
            SemanticProperties.SetHint(quick, L("QuickHint"));
            actions.Add(open);
            actions.Add(quick, 1, 0);
            actions.SizeChanged += (_, _) =>
            {
                var stack = actions.Children.Any(item => item.Measure(double.PositiveInfinity, double.PositiveInfinity).Width > actions.Width / 2);
                Grid.SetColumnSpan(open, stack ? 2 : 1);
                Grid.SetColumnSpan(quick, stack ? 2 : 1);
                Grid.SetColumn(quick, stack ? 0 : 1);
                Grid.SetRow(quick, stack ? 1 : 0);
            };
            var dock = Floating(actions);
            dock.Margin = new Thickness(16, 0, 16, 12);
            dock.VerticalOptions = LayoutOptions.End;
            dock.HorizontalOptions = LayoutOptions.Fill;
            dock.MaximumWidthRequest = 380;
            dock.SizeChanged += (_, _) => footer.HeightRequest = dock.Height + 32;
            stage.Add(dock);
            body.Content = stage;
        }
        reload = false;
    }

    private View Tile()
    {
        var content = new Grid { RowDefinitions = [new(122), new(GridLength.Auto)] };
        var preview = new ContentView { Padding = 10, InputTransparent = true };
        AutomationProperties.SetIsInAccessibleTree(preview, false);
        content.Add(preview);
        var info = Caption("", 14);
        info.Margin = new Thickness(12, 4, 48, 4);
        info.MaxLines = 2;
        info.LineBreakMode = LineBreakMode.TailTruncation;
        AutomationProperties.SetIsInAccessibleTree(info, false);
        content.Add(info, 0, 1);
        var open = ActionButton("", () => Run(async () =>
        {
            var draft = (DraftInfo)content.BindingContext;
            await Edit(await Task.Run(() => Media.Library.Open(draft.Id)), draft.Id);
        }, "UnreadableDraft"));
        content.Add(open);
        Grid.SetRowSpan(open, 2);
        var more = Icon("More", () => Run(() => Manage((DraftInfo)content.BindingContext)));
        more.HorizontalOptions = LayoutOptions.End;
        content.Add(more, 0, 1);
        content.BindingContextChanged += (_, _) =>
        {
            preview.Content = null;
            if (content.BindingContext is not DraftInfo draft) return;
            info.Text = draft.Name ?? draft.Edited.LocalDateTime.ToString("g");
            var state = draft.Review ? L("ReviewRequired") : draft.Unreadable ? L("UnreadableDraft") : L("Drafts");
            preview.Content = draft.Thumbnail is { } thumbnail ? new Image { Source = ImageSource.FromFile(thumbnail), Aspect = Aspect.AspectFit }
                : Caption(state, 14, muted: true);
            SemanticProperties.SetDescription(open, $"{info.Text}, {state}");
            SemanticProperties.SetDescription(more, $"{L("More")}, {info.Text}");
        };
        return Round(content);
    }

    private async Task Manage(DraftInfo draft)
    {
        string[] keys = draft.Unreadable ? ["Delete"] : ["Rename", "Delete"];
        var choice = await Panel.Menu(this, draft.Name ?? L("Drafts"), null, keys);
        if (choice == "Delete" && await DisplayAlertAsync(L("Delete"), L("DeleteDraft"), L("Delete"), L("Cancel")))
            await Task.Run(() => Media.Library.Delete(draft.Id));
        if (choice == "Rename" && await PromptName(this, draft.Name) is { } name)
            await Task.Run(() => Media.Library.Rename(draft.Id, name));
        await Reload();
    }

    internal static async Task<string?> PromptName(Page page, string? name)
    {
        var text = await page.DisplayPromptAsync(L("Name"), "", L("Save"), L("Cancel"), maxLength: 80, initialValue: name ?? "");
        if (text == null) return null;
        if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
        {
            await page.DisplayAlertAsync(L("Name"), L("EnterName"), L("Ok"));
            return null;
        }
        return text.Trim();
    }

    private async Task OpenIncoming()
    {
        if (Inbox.Current.Pending().FirstOrDefault() is not { } path) return;
        var action = await Panel.Menu(this, L("Incoming"), L("DraftHint"), "New", "Quick", "Discard");
        if (action is null) return;
        if (action == "Discard")
        {
            if (await DisplayAlertAsync(L("Discard"), L("DiscardIncoming"), L("Discard"), L("Cancel"))) File.Delete(path);
            return;
        }
        await OpenShared(path, action == "Quick");
    }

    private async Task OpenShared(string path, bool quick)
    {
        var opening = new VerticalStackLayout { Spacing = 12, Margin = 16, VerticalOptions = LayoutOptions.Center };
        var message = Caption(L("OpeningImage"), muted: true);
        message.HorizontalTextAlignment = TextAlignment.Center;
        opening.Add(Progress());
        opening.Add(message);
        incoming.IsVisible = body.IsVisible = false;
        root.Add(opening, 0, 1);
        try
        {
            byte[] bytes;
            using (var stream = File.OpenRead(path)) bytes = await PhotoAsset.ReadAsync(stream);
            await Begin(await Media.Decode(bytes), quick);
            File.Delete(path);
        }
        finally
        {
            root.Remove(opening);
            body.IsVisible = true;
        }
    }

    private Task Begin(PhotoAsset source, bool quick)
    {
        PhotoLook? defaults = null;
        try { defaults = Media.Library.LoadStyles().FirstOrDefault(l => l.Id == Guid.Empty); }
        catch (Exception e) when (IsUserError(e))
        {
            System.Diagnostics.Trace.TraceWarning("Tool defaults unavailable: {0}", e.GetType().Name);
        }
        // Like the browser, Quick Edit can save the untouched image as revision one.
        return Edit(new(PhotoScene.Open(source, defaults), revision: quick ? 1 : 0), quick ? null : Guid.NewGuid());
    }

    private async Task Edit(PhotoSession session, Guid? id)
    {
        var editor = new EditorPage(session, id);
        editor.ReadyForNotice += NotifyQueued;
        await Navigation.PushModalAsync(editor);
        // No previous revision may flash while the library is reloading on return.
        body.Content = null;
        reload = true;
    }
}
