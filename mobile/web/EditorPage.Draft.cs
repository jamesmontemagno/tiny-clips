using System.Runtime.InteropServices.JavaScript;

namespace TinyClips.Mobile;

internal sealed partial class EditorPage
{
    private readonly Button saveDraft;
    private BrowserDraft? draft;
    private Task saving = Task.CompletedTask;
    private Task<bool> writeReady = Task.FromResult(false);
    private bool previewAtRisk;
    private Task checking = Task.CompletedTask;
    private int pendingChecks;
    private enum DraftState { Current, Unverified, Conflict }
    private DraftState draftState;
    private bool MatchesLastSave => draft?.File?.Revision == session.Revision && draftState == DraftState.Current;
    private bool Saved => pendingChecks == 0 && MatchesLastSave;

    internal EditorPage(PhotoSession session, BrowserDraft? draft) : this(session)
    {
        delivered = session.Revision;
        this.draft = draft;
    }

    [JSImport("draftStatus", "navigation")] private static partial void DraftStatus(string key, bool dirty);

    private Button DraftButton(Grid header)
    {
        var slot = new Grid { AutomationId = "DraftStatus", MaximumWidthRequest = 196 };
        var button = ActionButton(L("SaveDraft"), () =>
        {
            if (pendingChecks == 0 && !Saved && saving.IsCompleted) Run(RequestSave);
        });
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
        var key = draft == null ? "SaveDraft" : pending ? "WebSaving" :
            pendingChecks != 0 ? "WebChecking" : Saved ? "Saved" : "RetryDraft";
        var description = L(key);
        saveDraft.Text = key == "RetryDraft" ? L("Retry") : description;
        SemanticProperties.SetDescription(saveDraft, description);
        ToolTipProperties.SetText(saveDraft, description);
        DraftStatus(draft == null ? "WebSaveDraft" : key, draft == null ? session.Revision != delivered : !Saved);
    }

    internal Task CheckDraft(string? id = null)
    {
        if (draft == null || id != null && id != draft.Id || draftState == DraftState.Conflict) return Task.CompletedTask;
        if (++pendingChecks == 1) checking = VerifyDraft();
        return checking;
    }

    private async Task VerifyDraft()
    {
        try
        {
            while (true)
            {
                await saving;
                if (draft?.File is not { } expected || draftState == DraftState.Conflict || !Navigation.ModalStack.Contains(this)) return;
                var latest = pendingChecks;
                // The read can wait on a write in another window. Warn before yielding, not after.
                ShowDraftStatus();
                DraftState state;
                try { state = await draft.IsCurrent() ? DraftState.Current : DraftState.Conflict; }
                catch (Exception error) when (IsUserError(error))
                {
                    System.Diagnostics.Trace.TraceWarning("Browser draft check failed: {0}", error.GetType().Name);
                    state = DraftState.Unverified;
                }
                if (latest != pendingChecks || !saving.IsCompleted || !ReferenceEquals(expected, draft.File)) continue;
                if (draftState != DraftState.Conflict) draftState = state;
                return;
            }
        }
        finally
        {
            pendingChecks = 0;
            if (Navigation.ModalStack.Contains(this)) ShowDraftStatus();
        }
    }

    private async Task RequestSave()
    {
        await checking;
        if (Saved || !saving.IsCompleted) return;
        do
        {
            if (draft == null || draftState == DraftState.Conflict)
            {
                var message = L(draft == null ? "WebSaveConsent" : "WebSaveConflict");
                var name = await DisplayPromptAsync(L("SaveDraft"), message, L("Save"), L("Cancel"),
                    placeholder: L("WebOptionalName"), maxLength: 80, initialValue: draft?.File?.Name ?? "");
                if (name == null) return;
                if (name.Any(char.IsControl))
                {
                    await DisplayAlertAsync(L("Name"), L("EnterName"), L("Ok"));
                    return;
                }
                draft = BrowserDraft.New(string.IsNullOrWhiteSpace(name) ? null : name.Trim());
                draftState = DraftState.Current;
            }
            QueueSave();
            await saving;
            await checking;
        } while (draftState == DraftState.Conflict);
        if (!Saved && !previewAtRisk) await DisplayAlertAsync(L("WebDrafts"), L("WebStorageFailed"), L("Ok"));
    }

    partial void Changed()
    {
        if (draft?.File == null && saving.IsCompleted) ShowDraftStatus();
        else QueueSave();
    }

    private async Task<bool> PreparePreview(bool writing)
    {
        var earlier = writeReady;
        // Revoke immediately, but don't orphan a pending retraction when edits overlap.
        bool ready = draft!.TryRequestPreview(writing);
        if (!ready && (draft.File != null || !saving.IsCompleted))
        {
            try { await draft.RetractPreview(); }
            catch (JSException error)
            {
                if (!previewAtRisk)
                {
                    previewAtRisk = true;
                    await Report(this, error, "WebPreviewAtRisk");
                }
            }
        }
        await earlier;
        return ready && writing;
    }

    private void QueueSave()
    {
        if (saving.IsCompleted) previewAtRisk = false;
        writeReady = PreparePreview(writing: draftState != DraftState.Conflict);
        if (saving.IsCompleted) saving = SavePending();
    }

    private async Task SavePending()
    {
        ShowDraftStatus(pending: true);
        while (true)
        {
            var latest = writeReady;
            bool ready = await latest;
            if (latest != writeReady) continue;
            if (!ready || MatchesLastSave) break;
            var revision = session.Revision;
            try
            {
                if (await draft!.Save(session, canvas.DraftPreview) is { } version)
                {
                    draftState = DraftState.Current;
                    // No yield between the final revision check and publication.
                    try { draft.Publish(version, session.Revision); }
                    catch (JSException error) { await Report(this, error, "WebNoPreview"); }
                    continue;
                }
                draftState = DraftState.Conflict;
            }
            catch (Exception error) when (IsUserError(error))
            {
                System.Diagnostics.Trace.TraceWarning("Browser draft save failed: {0}", error.GetType().Name);
                if (revision != session.Revision) continue;
            }
            writeReady = PreparePreview(writing: false);
        }
        ShowDraftStatus();
    }

    private async Task<bool> FinishSave()
    {
        // A known conflict skips verification, but can still be retracting a preview.
        await saving;
        await CheckDraft();
        if (Saved) return true;
        var action = await Panel.Menu(this, L("WebDrafts"), L(draftState == DraftState.Conflict ? "WebSaveConflict" : "SaveFailed"), "Retry", "Discard");
        if (action == "Retry") await RequestSave();
        return Saved || action == "Discard";
    }
}
