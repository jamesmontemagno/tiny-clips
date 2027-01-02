namespace TinyClips.Mobile;

internal sealed partial class EditorPage
{
    private Guid? draft;
    private Task saving = Task.CompletedTask;
    private long saved;
    private bool draftTooLarge;
    private Button? retry;
    private Guid? styleId;
    private Border? notice;
    internal event Action? ReadyForNotice;

    public EditorPage(PhotoSession session, Guid? draft) : this(session)
    {
        this.draft = draft;
        saved = draft == null ? 0 : session.Revision;
        styleId = saved == 0 ? Guid.Empty : null;
        Loaded += (_, _) => ReadyForNotice?.Invoke();
        NavigatedTo += (_, _) => ReadyForNotice?.Invoke();
    }

    internal bool TryNotifyQueued()
    {
        if (busy || !IsLoaded || notice != null) return false;
        ShowNotice(L("SharedWaiting"));
        return true;
    }

    private void ShowNotice(string message)
    {
        if (notice != null) stage.Remove(notice);
        var current = notice = Round(Caption(message), padding: 12);
        current.InputTransparent = true;
        current.Margin = new Thickness(16, 72, 16, 0);
        current.HorizontalOptions = LayoutOptions.Center;
        current.VerticalOptions = LayoutOptions.Start;
        current.MaximumWidthRequest = 380;
        stage.Add(current);
        SemanticScreenReader.Default.Announce(message);
        Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(4), () =>
        {
            if (notice != current) return;
            stage.Remove(current);
            notice = null;
            ReadyForNotice?.Invoke();
        });
    }

    private async Task<bool> SaveQuickEdit(bool leaving)
    {
        var consent = L("SaveDraftConsent");
        if (leaving)
        {
            var panel = new Panel(this, L("KeepEdits"));
            panel.Note(consent);
            panel.Fields.Add(ActionButton(L("SaveDraft"), () => panel.End(true), prominent: true));
            bool close = false;
            var exported = delivered == session.Revision;
            panel.Fields.Add(ActionButton(L(exported ? "CloseWithoutDraft" : "Discard"),
                () => { close = true; panel.End(true); }, destructive: !exported));
            if (!await panel.Show()) return false;
            if (close) return true;
        }
        else if (!await DisplayAlertAsync(L("SaveDraft"), consent, L("Save"), L("Cancel"))) return false;

        var id = Guid.NewGuid();
        while (true)
        {
            try
            {
                saved = await Working(() => SaveRevision(id));
                break;
            }
            catch (Exception e) when (IsUserError(e))
            {
                System.Diagnostics.Trace.TraceWarning("Draft save failed: {0}", e.GetType().Name);
                if (!await OfferDraftRetry(e is PhotoLimitException)) return false;
            }
        }
        draft = id;
        if (!leaving) ShowNotice(L("DraftSaved"));
        return true;
    }

    private Task<bool> OfferDraftRetry(bool tooLarge) =>
        DisplayAlertAsync(L("SaveDraft"), L(tooLarge ? "DraftTooLarge" : "QuickSaveFailed"), L("Retry"), L("Cancel"));

    private async Task<long> SaveRevision(Guid id)
    {
        var revision = session.Revision;
        var scene = Scene;
        var replacement = session.HasReplacement;
        await Task.Run(() => Media.Library.Save(id, scene, revision, replacement));
        return revision;
    }

    partial void Changed()
    {
        if (draft.HasValue && saving.IsCompleted) saving = SavePending();
    }

    private async Task SavePending()
    {
        while (draft is { } id && saved != session.Revision)
        {
            var revision = session.Revision;
            try { saved = await SaveRevision(id); }
            catch (Exception e) when (IsUserError(e))
            {
                System.Diagnostics.Trace.TraceWarning("Draft save failed: {0}", e.GetType().Name);
                if (session.Revision != revision) continue;
                draftTooLarge = e is PhotoLimitException;
                if (retry == null)
                {
                    retry = ActionButton(L("RetryDraft"), () => Run(async () =>
                    {
                        if (saving.IsCompleted && (!draftTooLarge || await OfferDraftRetry(true))) Changed();
                    }), true);
                    retry.Margin = new Thickness(18, 72, 18, 0);
                    retry.VerticalOptions = LayoutOptions.Start;
                    retry.HorizontalOptions = LayoutOptions.Center;
                    stage.Add(retry);
                }
                SemanticScreenReader.Default.Announce(draftTooLarge ? L("DraftTooLarge") : retry.Text);
                return;
            }
        }
        draftTooLarge = false;
        if (retry != null) stage.Remove(retry);
        retry = null;
    }

    private async Task<bool> FinishSave()
    {
        await saving;
        if (saved == session.Revision) return true;
        var action = await Panel.Menu(this, L("Drafts"), L(draftTooLarge ? "DraftTooLarge" : "SaveFailed"), "Retry", "Discard");
        if (action == "Discard") return true;
        if (action != "Retry") return false;
        Changed();
        await saving;
        return saved == session.Revision;
    }

    private void RememberDefault(ScreenshotLookTools tools)
    {
        if (draft == null || styleId != Guid.Empty || Scene.Style.Tools == tools) return;
        try
        {
            var library = Media.Library;
            var source = Scene.Source;
            var defaults = PhotoTools.DefaultStyle(source) with { Tools = tools with { Redaction = RedactionStyle.Solid } };
            library.SaveStyles([new(Guid.Empty, "", defaults, Math.Min(source.Width, source.Height)),
                .. library.LoadStyles().Where(l => l.Id != Guid.Empty)]);
        }
        catch (Exception e) when (IsUserError(e))
        {
            System.Diagnostics.Trace.TraceWarning("Tool defaults not saved: {0}", e.GetType().Name);
        }
    }

    private async Task Styles()
    {
        var library = Media.Library;
        var looks = library.LoadStyles().ToList();
        var initial = PhotoTools.DefaultStyle(Scene.Source, looks.FirstOrDefault(l => l.Id == Guid.Empty));
        var panel = new Panel(this, L("Styles"));
        var restyle = false;
        var active = styleId == Guid.Empty ? initial : looks.Find(l => l.Id == styleId)?.Style;
        var current = active == Scene.Style ? styleId : null;
        void Select(Guid? id, ScreenshotLookStyle style)
        {
            styleId = id;
            Commit(Scene.ApplyStyle(style, restyle), EditTool.Select);
            panel.End(true);
        }
        void Build()
        {
            panel.Form.Reset();
            panel.Toggle("Restyle", restyle, v => restyle = v);
            panel.Fields.Add(ActionButton(L("Default"), () => Select(Guid.Empty, initial), current == Guid.Empty));
            panel.Fields.Add(ActionButton(L("Custom"), () => Select(null, Scene.Style), current == null));
            panel.Form.NextColumn();
            foreach (var item in looks.Where(l => l.Id != Guid.Empty))
            {
                var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
                row.Add(ActionButton(item.Name, () => Select(item.Id, item.Style), current == item.Id));
                row.Add(Icon("More", async () => await Guard(panel.Owner, async () =>
                {
                    var choice = await Panel.Menu(panel.Owner, item.Name, null, "Rename", "UpdateStyle", "Delete");
                    if (choice == "Rename" && await Prompt(item) is { } name) Store(item, item with { Name = name });
                    else if (choice == "UpdateStyle") Store(item, item with { Style = Scene.Style });
                    else if (choice == "Delete" && await panel.Owner.DisplayAlertAsync(L("Delete"), item.Name, L("Delete"), L("Cancel"))) Store(item, null);
                }), label: $"{L("More")}, {item.Name}"), 1, 0);
                panel.Fields.Add(row);
            }
            panel.Fields.Add(Panel.Item("Add", L("SaveStyle"), async () => await Guard(panel.Owner, async () =>
            {
                if (await Prompt(null) is { } name) Store(null, new(Guid.NewGuid(), name, Scene.Style));
            })));
        }
        async Task<string?> Prompt(PhotoLook? old)
        {
            var name = await LibraryPage.PromptName(panel.Owner, old?.Name);
            if (name == null) return null;
            if (looks.Any(l => l != old && string.Equals(name, l.Name, StringComparison.OrdinalIgnoreCase)))
            {
                await panel.Owner.DisplayAlertAsync(L("Name"), L("NameTaken"), L("Ok"));
                return null;
            }
            return name;
        }
        void Store(PhotoLook? old, PhotoLook? item)
        {
            var next = looks.Where(l => l != old).ToList();
            if (item != null) next.Add(item);
            library.SaveStyles([.. next]);
            looks = next;
            if (item?.Style == Scene.Style) current = styleId = item.Id;
            else if (old?.Id == styleId) current = styleId = null;
            Build();
        }
        Build();
        await ShowInspector(panel, true);
    }
}
