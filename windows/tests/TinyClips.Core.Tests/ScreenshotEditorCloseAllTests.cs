using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotEditorCloseAllTests
{
    [Fact]
    public void Evaluate_UsesTheMacOSReasonOrder()
    {
        var everything = new ScreenshotEditorCloseState(IsReady: false, IsSaving: true, IsBusy: true, HasUnsavedCapture: true, HasUnsavedChanges: true);
        Assert.Equal(ScreenshotEditorCloseReason.NotReady, ScreenshotEditorCloseSafety.Evaluate(everything));
        Assert.Equal(ScreenshotEditorCloseReason.Saving, ScreenshotEditorCloseSafety.Evaluate(everything with { IsReady = true }));
        Assert.Equal(ScreenshotEditorCloseReason.Busy, ScreenshotEditorCloseSafety.Evaluate(everything with { IsReady = true, IsSaving = false }));
        Assert.Equal(ScreenshotEditorCloseReason.UnsavedCapture,
            ScreenshotEditorCloseSafety.Evaluate(everything with { IsReady = true, IsSaving = false, IsBusy = false }));
        Assert.Equal(ScreenshotEditorCloseReason.UnsavedChanges,
            ScreenshotEditorCloseSafety.Evaluate(new(IsReady: true, IsSaving: false, IsBusy: false, HasUnsavedCapture: false, HasUnsavedChanges: true)));
        Assert.Null(ScreenshotEditorCloseSafety.Evaluate(new(true, false, false, false, false)));
    }

    [Theory]
    [InlineData(ScreenshotEditorCloseReason.UnsavedChanges, false, true)]
    [InlineData(ScreenshotEditorCloseReason.UnsavedCapture, false, true)]
    [InlineData(ScreenshotEditorCloseReason.Saving, true, true)]
    [InlineData(ScreenshotEditorCloseReason.NotReady, true, true)]
    [InlineData(ScreenshotEditorCloseReason.Busy, true, true)]
    public void BlockReason_OnlyInteractiveCanAskAboutUnsavedWork(ScreenshotEditorCloseReason reason, bool blocksInteractive, bool blocksSafeOnly)
    {
        Assert.Equal(blocksInteractive, ScreenshotEditorCloseSafety.BlockReason(reason, ScreenshotEditorCloseMode.Interactive) is not null);
        Assert.Equal(blocksSafeOnly, ScreenshotEditorCloseSafety.BlockReason(reason, ScreenshotEditorCloseMode.SafeOnly) is not null);
    }

    [Fact]
    public async Task Interactive_AsksInOrderAndCancelLeavesTheRestOpen()
    {
        var clean = new FakeSession("clean");
        var dirty = new FakeSession("dirty", ScreenshotEditorCloseReason.UnsavedChanges) { Answer = false };
        var later = new FakeSession("later");

        var result = await new ScreenshotEditorCloseAll().RunAsync([clean, dirty, later], ScreenshotEditorCloseMode.Interactive, TestContext.Current.CancellationToken);

        Assert.True(result.Cancelled);
        Assert.Equal(["clean"], result.Closed);
        Assert.True(dirty.IsOpen);
        Assert.Equal(1, dirty.Prompts);
        Assert.True(later.IsOpen);
        Assert.Equal(0, later.Requests);
    }

    [Fact]
    public async Task Interactive_DiscardsConfirmedWorkAndSkipsBusyEditors()
    {
        var capture = new FakeSession("capture", ScreenshotEditorCloseReason.UnsavedCapture) { Answer = true };
        var saving = new FakeSession("saving", ScreenshotEditorCloseReason.Saving);
        var frame = new FakeSession("frame") { IsVideoFrame = true };

        var result = await new ScreenshotEditorCloseAll().RunAsync([capture, saving, frame], ScreenshotEditorCloseMode.Interactive, TestContext.Current.CancellationToken);

        Assert.False(result.Cancelled);
        Assert.True(result.Blocked);
        Assert.Equal(["capture", "frame"], result.Closed);
        Assert.True(saving.IsOpen);
        Assert.Equal(0, saving.Prompts);
    }

    [Fact]
    public async Task SafeOnly_NeverAsksAndLeavesUnsavedWorkAndVideoFramesOpen()
    {
        var clean = new FakeSession("clean");
        var dirty = new FakeSession("dirty", ScreenshotEditorCloseReason.UnsavedChanges) { Answer = true };
        var capture = new FakeSession("capture", ScreenshotEditorCloseReason.UnsavedCapture) { Answer = true };
        var frame = new FakeSession("frame") { IsVideoFrame = true };
        var sessions = new[] { clean, dirty, capture, frame };

        var result = await new ScreenshotEditorCloseAll().RunAsync(sessions, ScreenshotEditorCloseMode.SafeOnly, TestContext.Current.CancellationToken);

        Assert.Equal(["clean"], result.Closed);
        Assert.True(result.Blocked);
        Assert.All(new[] { dirty, capture, frame }, session => Assert.True(session.IsOpen));
        Assert.All(sessions, session => Assert.Equal(0, session.Prompts));
        Assert.Equal(0, frame.Requests);

        var json = AutomationScreenshotEditors.CloseAllResult(result.Closed, sessions);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"closed":["clean"],"remaining":[
              {"id":"dirty","path":"C:\\dirty.png","canCloseSafely":false,"reason":"unsavedChanges"},
              {"id":"capture","path":null,"canCloseSafely":false,"reason":"unsavedCapture"}]}
            """), json), json.ToJsonString());
    }

    [Fact]
    public async Task SafeOnly_OnlyTargetsEditorsOpenWhenItStarted()
    {
        var sessions = new List<IScreenshotEditorSession>();
        var opened = new FakeSession("opened");
        var first = new FakeSession("first") { OnClose = () => sessions.Add(opened) };
        sessions.Add(first);

        var result = await new ScreenshotEditorCloseAll().RunAsync(sessions, ScreenshotEditorCloseMode.SafeOnly, TestContext.Current.CancellationToken);

        Assert.Equal(["first"], result.Closed);
        Assert.True(opened.IsOpen);
        var remaining = AutomationScreenshotEditors.List(sessions)["editors"]!.AsArray();
        Assert.Equal("opened", Assert.Single(remaining)!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task RevokedAccessStopsBeforeTheNextEditor()
    {
        using var revoked = new CancellationTokenSource();
        var first = new FakeSession("first") { OnClose = revoked.Cancel };
        var second = new FakeSession("second");

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new ScreenshotEditorCloseAll().RunAsync([first, second], ScreenshotEditorCloseMode.SafeOnly, revoked.Token));

        Assert.True(second.IsOpen);
    }

    [Fact]
    public async Task OnlyOneRunAtATime()
    {
        var closeAll = new ScreenshotEditorCloseAll();
        var gate = new TaskCompletionSource<bool>();
        var waiting = new FakeSession("waiting", ScreenshotEditorCloseReason.UnsavedChanges) { PendingAnswer = gate.Task };

        var running = closeAll.RunAsync([waiting], ScreenshotEditorCloseMode.Interactive, TestContext.Current.CancellationToken);
        Assert.True(closeAll.IsRunning);
        await Assert.ThrowsAsync<InvalidOperationException>(() => closeAll.RunAsync([], ScreenshotEditorCloseMode.SafeOnly, TestContext.Current.CancellationToken));

        gate.SetResult(true);
        Assert.Equal(["waiting"], (await running).Closed);
        Assert.False(closeAll.IsRunning);
    }

    [Fact]
    public void List_LeavesOutVideoFramesAndClosedEditors()
    {
        var json = AutomationScreenshotEditors.List([
            new FakeSession("open"),
            new FakeSession("frame") { IsVideoFrame = true },
            new FakeSession("closed") { IsOpen = false },
        ]);

        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"editors":[{"id":"open","path":"C:\\open.png","canCloseSafely":true}]}"""), json), json.ToJsonString());
    }

    private sealed class FakeSession(string id, ScreenshotEditorCloseReason? reason = null) : IScreenshotEditorSession
    {
        public string SessionId => id;
        public string? SessionPath => reason == ScreenshotEditorCloseReason.UnsavedCapture ? null : $@"C:\{id}.png";
        public bool IsVideoFrame { get; init; }
        public bool IsOpen { get; set; } = true;
        public ScreenshotEditorCloseReason? CloseReason => reason;
        public bool Answer { get; init; }
        public Task<bool>? PendingAnswer { get; init; }
        public Action? OnClose { get; init; }
        public int Prompts { get; private set; }
        public int Requests { get; private set; }

        public async Task<ScreenshotEditorCloseOutcome> RequestCloseAsync(ScreenshotEditorCloseMode mode)
        {
            Requests++;
            if (ScreenshotEditorCloseSafety.BlockReason(reason, mode) is not null) return ScreenshotEditorCloseOutcome.Blocked;
            if (reason is not null)
            {
                Prompts++;
                if (!(PendingAnswer is null ? Answer : await PendingAnswer)) return ScreenshotEditorCloseOutcome.Cancelled;
            }

            IsOpen = false;
            OnClose?.Invoke();
            return ScreenshotEditorCloseOutcome.Closed;
        }
    }
}
