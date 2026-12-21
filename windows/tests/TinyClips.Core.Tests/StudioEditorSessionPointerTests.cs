using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.Core.Tests;

/// <summary>The Pointer inspector: each change is one edit and one undo step.</summary>
public sealed class StudioEditorSessionPointerTests : StudioEditorSessionTestBase
{
    [Fact]
    public async Task ClickEffectsAreIndependentAndUndoable()
    {
        var session = await OpenAsync(CreateProject());
        session.SetClickRingColor("#123456");
        session.SetClickRingSize(70);
        session.SetClickRingStroke(5);
        session.SetClickRingOpacity(0.65);
        session.SetClickRingDuration(0.8);
        session.SetClickRingsEnabled(false);
        session.SetCursorClickBounce(true);
        Assert.True(session.Project!.Overlays.Cursor.ClickBounce);
        session.Undo();
        Assert.False(session.Project.Overlays.Cursor.ClickBounce);
        Assert.False(session.Project.Overlays.Clicks.Enabled);
        session.Undo();
        var rings = session.Project.Overlays.Clicks;
        Assert.Equal((true, "#123456", 70d, 5d, 0.65, 0.8),
            (rings.Enabled, rings.Color, rings.Size, rings.StrokeWidth, rings.Opacity, rings.Duration));
    }

    [Fact]
    public async Task EachPointerSetting_IsOneUndoStep()
    {
        var id = CreateProject();
        Projects.SaveEvents(id, new StudioEvents
        {
            Capture = new StudioCaptureInfo { Width = 1920, Height = 1080, CursorInVideo = false },
            Cursor = [new StudioCursorSample { T = 0, X = 0.5, Y = 0.5, Shape = "1" }],
            CursorShapes = [new StudioCursorShape { Id = "1", Width = 16, Height = 24 }],
        });
        var session = await OpenAsync(id);
        Assert.True(session.HasStudioPointer);

        session.SetCursorSize(2);
        session.SetCursorSmoothing(0.75);
        session.SetCursorHideWhenIdle(true);
        session.SetCursorIdleDelay(5);
        session.SetCursorEnabled(false);
        Assert.False(session.Project!.Overlays.Cursor.Enabled);

        session.Undo();
        Assert.True(session.Project.Overlays.Cursor.Enabled);
        Assert.Equal(5, session.Project.Overlays.Cursor.IdleDelay);
        session.Undo();
        Assert.Equal(2, session.Project.Overlays.Cursor.IdleDelay);
        Assert.True(session.Project.Overlays.Cursor.HideWhenIdle);
        session.Undo();
        Assert.False(session.Project.Overlays.Cursor.HideWhenIdle);
        Assert.Equal(0.75, session.Project.Overlays.Cursor.Smoothing);
        session.Undo();
        Assert.Equal(0.5, session.Project.Overlays.Cursor.Smoothing);
        Assert.Equal(2, session.Project.Overlays.Cursor.Size);
        session.Undo();
        Assert.Equal(1, session.Project.Overlays.Cursor.Size);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task SizeSlider_CoalescesPreviewAndSavesOnlyAfterRelease_AsOneUndoStep()
    {
        var id = CreateProject();
        Projects.SaveEvents(id, PointerEvents());
        var session = await OpenAsync(id);
        Log.Clear();
        Changes.Clear();
        Preview.Calls.Clear();

        session.BeginGesture();
        session.SetCursorSize(2);
        session.SetCursorSize(5);
        session.SetCursorSize(5);
        Assert.Single(Preview.Calls, call => call == "UpdateProject");
        Advance(20);
        Assert.Equal(StudioProjectJson.WriteProject(session.Manifest!), StudioProjectJson.WriteProject(Preview.LastProject!));
        session.SetCursorSize(10);
        Advance(StudioEditorSession.AutosaveDelay.TotalMilliseconds * 2);
        Assert.Equal(0, LogCount("store.save"));
        session.SetCursorSize(0.25);
        Assert.Equal(Enumerable.Repeat(StudioEditorChanges.PointerSize, 4), Changes);
        session.EndGesture();
        Assert.Equal(StudioEditorChanges.Project, Changes[^1]);
        Assert.Equal(StudioProjectJson.WriteProject(session.Manifest!), StudioProjectJson.WriteProject(Preview.LastProject!));
        var updates = Preview.Calls.Count;
        Advance(StudioEditorSession.AutosaveDelay.TotalMilliseconds);
        Assert.Equal(updates, Preview.Calls.Count);
        Assert.Equal(1, LogCount("store.save"));
        Assert.Equal(0.25, session.Project!.Overlays.Cursor.Size);

        session.Undo();
        Assert.Equal(1, session.Project.Overlays.Cursor.Size);
        Assert.False(session.CanUndo);
        session.Redo();
        Assert.Equal(0.25, session.Project.Overlays.Cursor.Size);
    }

    [Fact]
    public async Task AnOlderSize_LoadsUnchanged_AndTheLargestCanBeSet()
    {
        var id = CreateProject();
        var old = Projects.Load(id);
        Projects.Save(old with { Overlays = old.Overlays with { Cursor = old.Overlays.Cursor with { Size = 3 } } });
        Projects.SaveEvents(id, PointerEvents());
        var session = await OpenAsync(id);
        Assert.Equal(3, session.Project!.Overlays.Cursor.Size);

        session.SetCursorSize(StudioPointer.LargestSize);
        Assert.Equal(10, session.Project.Overlays.Cursor.Size);
        Assert.True(session.CanUndo);
    }

    private static StudioEvents PointerEvents() => new()
    {
        Capture = new StudioCaptureInfo { Width = 1920, Height = 1080, CursorInVideo = false },
        Cursor = [new StudioCursorSample { T = 0, X = 0.5, Y = 0.5, Shape = "1" }],
        CursorShapes = [new StudioCursorShape { Id = "1", Width = 16, Height = 24 }],
    };

    [Fact]
    public async Task ARecordingWithThePointerInItsVideo_HasNoStudioPointer()
    {
        var id = CreateProject();
        Projects.SaveEvents(id, new StudioEvents { Cursor = [new StudioCursorSample { T = 0, X = 0.5, Y = 0.5 }] });
        var session = await OpenAsync(id);
        Assert.False(session.HasStudioPointer);
    }
}
