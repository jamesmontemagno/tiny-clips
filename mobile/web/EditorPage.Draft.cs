using System.Runtime.InteropServices.JavaScript;

namespace TinyClips.Mobile;

internal sealed partial class EditorPage
{
    private readonly Button saveDraft;
    private BrowserDraft? draft;
    private Task saving = Task.CompletedTask;
    private bool conflict;
    private bool Saved => draft?.File?.Revision == session.Revision && !conflict;

    internal EditorPage(PhotoSession session, BrowserDraft? draft) : this(session)
    {
        delivered = session.Revision;
        this.draft = draft;
    }

    [JSImport("draftStatus", "navigation")] private static partial void DraftStatus(string key, bool dirty);

    private Button DraftButton(Grid header)
    {
        var slot = new Grid { AutomationId = "DraftStatus", MaximumWidthRequest = 196 };
        var button = ActionButton(L("WebSaveDraft"), () => { if (!Saved && saving.IsCompleted) Run(RequestSave); });
        button.AutomationId = "SaveDraft";
        button.FontSize = 14;
        button.Padding = new Thickness(6, 0);
        button.HeightRequest = 48;
        button.VerticalOptions = LayoutOptions.Center;
        Surface(button, true);
        slot.Add(button);
        header.Add(slot, 2, 0);
        stage.SizeChanged += (_, _) =>
        {
            header.Margin = new Thickness(stage.Width < 480 ? 4 : 12, 4);
            header.ColumnSpacing = stage.Width < 360 ? 1 : stage.Width < 480 ? 3 : 6;
        };
        return button;
    }

    internal void ShowDraftStatus(bool pending = false)
    {
        var key = draft == null ? "WebSaveDraft" : pending ? "WebSaving" : Saved ? "Saved" : "RetryDraft";
        var description = L(key);
        saveDraft.Text = key == "RetryDraft" ? L("Retry") : description;
        SemanticProperties.SetDescription(saveDraft, description);
        ToolTipProperties.SetText(saveDraft, description);
        DraftStatus(key, draft == null ? session.Revision != delivered : !Saved);
    }

    private async Task RequestSave()
    {
        if (Saved || !saving.IsCompleted) return;
        if (draft == null || conflict)
        {
            string message = conflict ? L("WebSaveConflict") : L("WebSaveConsent");
            var name = await DisplayPromptAsync(L("WebSaveDraft"), message, L("Save"), L("Cancel"),
                placeholder: L("WebOptionalName"), maxLength: 80, initialValue: draft?.File?.Name ?? "");
            if (name == null) return;
            if (name.Any(char.IsControl))
            {
                await DisplayAlertAsync(L("Name"), L("EnterName"), L("Ok"));
                return;
            }
            draft = BrowserDraft.New(string.IsNullOrWhiteSpace(name) ? null : name.Trim());
            conflict = false;
        }
        saving = SavePending();
        await saving;
        if (!Saved) await DisplayAlertAsync(L("WebDrafts"), L(conflict ? "WebDraftChanged" : "WebStorageFailed"), L("Ok"));
    }

    partial void Changed()
    {
        if (!saving.IsCompleted) return;
        if (draft?.File == null || conflict) ShowDraftStatus();
        else saving = SavePending();
    }

    private async Task SavePending()
    {
        ShowDraftStatus(pending: true);
        while (!Saved)
        {
            var revision = session.Revision;
            try
            {
                if (!await draft!.Save(Scene, revision, session.HasReplacement))
                {
                    conflict = true;
                    break;
                }
            }
            catch (Exception error) when (IsUserError(error))
            {
                System.Diagnostics.Trace.TraceWarning("Browser draft save failed: {0}", error.GetType().Name);
                if (revision == session.Revision) break;
            }
        }
        ShowDraftStatus();
    }

    private async Task<bool> FinishSave()
    {
        await saving;
        if (Saved) return true;
        var action = await Panel.Menu(this, L("WebDrafts"), L(conflict ? "WebSaveConflict" : "SaveFailed"), "Retry", "Discard");
        if (action == "Retry") await RequestSave();
        return Saved || action == "Discard";
    }
}
