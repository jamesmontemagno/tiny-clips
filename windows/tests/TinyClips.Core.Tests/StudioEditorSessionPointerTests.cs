using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>The Pointer group of the Screen panel: each change is one edit and one undo step.</summary>
public sealed class StudioEditorSessionPointerTests : StudioEditorSessionTestBase
{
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
    public async Task ARecordingWithThePointerInItsVideo_HasNoStudioPointer()
    {
        var id = CreateProject();
        Projects.SaveEvents(id, new StudioEvents { Cursor = [new StudioCursorSample { T = 0, X = 0.5, Y = 0.5 }] });
        var session = await OpenAsync(id);
        Assert.False(session.HasStudioPointer);
    }
}
