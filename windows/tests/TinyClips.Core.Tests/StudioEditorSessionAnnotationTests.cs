using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Preview;

namespace TinyClips.Core.Tests;

/// <summary>Annotations in the editor session: adding and selecting one, one selection, undo, and the panel.</summary>
public sealed class StudioEditorSessionAnnotationTests : StudioEditorSessionTestBase
{
    [Theory]
    [InlineData(30, 120, 0.9)]
    [InlineData(60, 239, 0.9)]
    [InlineData(29.97, 121, 0.9)]
    [InlineData(30, 121, 0)]
    [InlineData(30, 0, 0.9)]
    public async Task AddingBetweenFrameBoundaries_IsVisibleOnTheDisplayedFrame_WithoutSeeking(
        double frameRate, long displayedFrame, double fractionIntoFrame)
    {
        var session = await OpenAsync(CreateProject(frameRate: frameRate));
        var playhead = (displayedFrame + fractionIntoFrame) / frameRate;
        session.Scrub(playhead);
        Preview.Calls.Clear();

        Assert.True(session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow).Changed);

        var annotation = Assert.Single(Preview.LastProject!.Overlays.Annotations);
        var renderTime = StudioPreviewTimeMath.FrameMiddle(displayedFrame, frameRate);
        var frame = StudioLayoutResolver.Resolve(Preview.LastProject, null, renderTime, 1920, 1080);
        Assert.True(StudioAnnotationGeometry.TryResolve(annotation, 0, frame, renderTime, 1920, 1080, out _));
        Assert.Equal(displayedFrame / frameRate, annotation.Start, Precision);
        Assert.Single(session.GetAnnotationHandles(1920, 1080));
        Assert.Equal(playhead, session.Playhead, Precision);
        Assert.Equal(["UpdateProject"], Preview.Calls);

        session.Undo();
        Assert.Empty(Preview.LastProject.Overlays.Annotations);
        session.Redo();
        Assert.Equal(annotation, Assert.Single(Preview.LastProject.Overlays.Annotations));
        Assert.Equal(playhead, session.Playhead, Precision);
    }

    [Fact]
    public async Task AddingAtASceneCut_UsesTheDisplayedFrameLayout()
    {
        var id = CreateProject(camera: true);
        var project = Projects.Load(id);
        Projects.Save(project with
        {
            Scenes =
            [
                new StudioScene { Start = 0, Layout = StudioLayout.Bubble },
                new StudioScene { Start = 4.01, Layout = StudioLayout.Camera },
            ],
        });
        var session = await OpenAsync(id);
        session.Scrub(4.03);
        var renderTime = StudioPreviewTimeMath.FrameMiddle(120, 30);

        Assert.True(session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow).Changed);

        var annotation = Assert.Single(Preview.LastProject!.Overlays.Annotations);
        var frame = StudioLayoutResolver.Resolve(Preview.LastProject, null, renderTime, 1920, 1080);
        Assert.Null(frame.Screen);
        Assert.Equal(StudioAnnotationAttach.Frame, annotation.Attach);
        Assert.True(StudioAnnotationGeometry.TryResolve(annotation, 0, frame, renderTime, 1920, 1080, out _));
        Assert.Single(session.GetAnnotationHandles(1920, 1080));
    }

    [Fact]
    public async Task AddingJustBeforeAFrameBoundary_KeepsTheStartAtThePlayhead_AndShowsAHandle()
    {
        var session = await OpenAsync(CreateProject(frameRate: 30));
        const double playhead = 3.999999;
        session.Scrub(playhead);

        Assert.True(session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow).Changed);

        var annotation = Assert.Single(Preview.LastProject!.Overlays.Annotations);
        Assert.True(annotation.Start <= playhead);
        Assert.Single(session.GetAnnotationHandles(1920, 1080));
        Assert.Equal(playhead, session.Playhead, Precision);
    }

    [Fact]
    public async Task AddingOnATimelineClipThatStartsBetweenFrames_IsVisibleOnTheShownProjectFrame()
    {
        // The clip starts 1.0125 s into its recording, 0.375 of a frame past a frame of it, so the
        // recording's frames and the project's do not line up. The timeline preview shows whole
        // project frames and draws each at its middle.
        const double fps = 30, clipStart = 1.0125;
        var id = CreateProject(frameRate: fps);
        var root = StudioTimelineEditing.ToTimelineProject(Projects.Load(id));
        Projects.Save(root with { Timeline = root.Timeline! with { Clips = [root.Timeline.Clips[0] with { SourceStart = clipStart }] } });
        var session = await OpenAsync(id);

        for (var playhead = 3.0; playhead < 3.1; playhead += 0.0037)
        {
            session.Scrub(playhead);
            Assert.True(session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow).Changed);
            var copy = StudioAnnotationClipboard.Decode(session.CopySelectedAnnotation()!);
            var added = session.SelectedAnnotation!;
            Assert.True(session.PasteAnnotation(session.CaptureAnnotationPasteIntent()!, copy).Changed);

            var shown = Math.Floor(((playhead - clipStart) * fps) + 1e-9);
            var drawnAt = clipStart + ((shown + 0.5) / fps);
            foreach (var annotation in new[] { added, session.SelectedAnnotation! })
            {
                Assert.True(annotation.Start <= drawnAt && drawnAt < annotation.End, $"{annotation.Start} at {playhead}, drawn at {drawnAt}");
                Assert.True(annotation.Start <= playhead);
                Assert.True(annotation.Start >= clipStart + (shown / fps) - 1e-9, $"{annotation.Start} starts before the shown frame at {playhead}");
            }
        }
    }

    [Fact]
    public async Task Adding_SelectsIt_ShowsThePanel_AndLeavesThePlayhead()
    {
        var session = await OpenAsync(CreateProject());
        session.Scrub(4);
        Assert.True(session.CanAddAnnotation);

        Assert.Equal(new StudioAnnotationEditResult(true, 0), session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow));

        Assert.Equal(0, session.SelectedAnnotationIndex);
        Assert.Equal(4, session.SelectedAnnotation!.Start, Precision);
        Assert.Equal(StudioInspectorPanel.Annotate, session.InspectorPanel);
        Assert.Equal(4, session.Playhead, Precision);
        Assert.Single(Preview.LastProject!.Overlays.Annotations);
        Assert.True(session.HasUnsavedEdits);

        session.Undo();
        Assert.Null(session.SelectedAnnotationIndex);
        Assert.Empty(Preview.LastProject!.Overlays.Annotations);

        session.Redo();
        Assert.Single(Preview.LastProject!.Overlays.Annotations);
    }

    [Fact]
    public async Task OneThingIsSelected_AtATime()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Text);
        session.Scrub(6);
        session.AddSpeedAtPlayhead();
        Assert.Null(session.SelectedAnnotationIndex);
        Assert.NotNull(session.SelectedSpeedIndex);

        session.SelectAnnotation(0);
        Assert.Null(session.SelectedSpeedIndex);
        Assert.Equal(0, session.SelectedAnnotationIndex);
        Assert.Equal(StudioInspectorPanel.Annotate, session.InspectorPanel);

        session.SelectSpeed(0);
        Assert.Null(session.SelectedAnnotationIndex);

        session.SelectAnnotation(0);
        session.SelectNothing();
        Assert.Null(session.SelectedAnnotationIndex);
    }

    [Fact]
    public async Task TheLayerButtons_TakeTheSelectionWithThem()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow);
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Text);
        Assert.Equal(1, session.SelectedAnnotationIndex);
        var id = session.SelectedAnnotation!.Id;

        Assert.Equal(new StudioAnnotationEditResult(true, 0), session.SendAnnotationBack(1));
        Assert.Equal(0, session.SelectedAnnotationIndex);
        Assert.Equal(id, session.SelectedAnnotation!.Id);

        // Undo goes by the id, so the selection stays on the same annotation.
        session.Undo();
        Assert.Equal(1, session.SelectedAnnotationIndex);
        Assert.Equal(id, session.SelectedAnnotation!.Id);
    }

    [Fact]
    public async Task Deleting_LetsGo_AndLeavesThePanel()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow);

        Assert.Equal(new StudioAnnotationEditResult(true, null), session.RemoveSelectedAnnotation());

        Assert.Null(session.SelectedAnnotationIndex);
        Assert.Equal(StudioInspectorPanel.Annotate, session.InspectorPanel);
        Assert.Equal(new StudioAnnotationEditResult(false, null), session.RemoveSelectedAnnotation());
    }

    [Fact]
    public async Task TheEnds_ShowThePictureThere_WhereTheAnnotationStillShows()
    {
        var session = await OpenAsync(CreateProject());
        session.Scrub(2);
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow);

        session.SetAnnotationStart(0, 3);
        Assert.Equal(3, session.Playhead, Precision);

        session.SetAnnotationEnd(0, 4);
        Assert.True(session.Playhead < 4);
        Assert.True(session.Playhead >= 3);
    }

    [Fact]
    public async Task Stepping_SelectsAndMovesThePlayhead()
    {
        var session = await OpenAsync(CreateProject());
        session.Scrub(1);
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow);
        session.Scrub(5);
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Text);

        Assert.True(session.SelectPreviousAnnotation());
        Assert.Equal(0, session.SelectedAnnotationIndex);
        Assert.Equal(1, session.Playhead, Precision);
        Assert.False(session.SelectPreviousAnnotation());
        Assert.True(session.SelectNextAnnotation());
        Assert.Equal(1, session.SelectedAnnotationIndex);
        Assert.Equal(5, session.Playhead, Precision);
    }

    [Fact]
    public async Task ACalloutShape_IsOneUndoStep_AndADuplicateKeepsIt()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Text);

        Assert.True(session.SetAnnotationKind(0, StudioAnnotationKinds.Callout, StudioCalloutShape.Thought).Changed);
        Assert.True(session.SetAnnotationKind(0, StudioAnnotationKinds.Callout, StudioCalloutShape.Oval).Changed);
        Assert.Equal(StudioCalloutShape.Oval, Preview.LastProject!.Overlays.Annotations[0].CalloutShape);

        session.Undo();
        var thought = Preview.LastProject!.Overlays.Annotations[0];
        Assert.Equal((StudioAnnotationKinds.Callout, StudioCalloutShape.Thought), (thought.Kind, thought.CalloutShape));
        session.Undo();
        Assert.Equal((StudioAnnotationKinds.Text, StudioCalloutShape.Rectangle), (Preview.LastProject!.Overlays.Annotations[0].Kind, Preview.LastProject.Overlays.Annotations[0].CalloutShape));

        session.Redo();
        session.Redo();
        session.DuplicateSelectedAnnotation();
        Assert.Equal(
            new[] { StudioCalloutShape.Oval, StudioCalloutShape.Oval },
            Preview.LastProject!.Overlays.Annotations.Select(a => a.CalloutShape).ToArray());
    }

    [Fact]
    public async Task AnEditThatChangesNothing_ShowsNoPanel()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow);
        session.ShowInspectorPanel(StudioInspectorPanel.Audio);

        session.SetAnnotationStyle(0, StudioAnnotationStyle.Red);
        Assert.Equal(StudioInspectorPanel.Audio, session.InspectorPanel);

        session.SetAnnotationStyle(0, StudioAnnotationStyle.Blue);
        Assert.Equal(StudioInspectorPanel.Annotate, session.InspectorPanel);
    }

    [Theory]
    [InlineData(StudioShortcutKey.A, StudioShortcutAction.AddArrow)]
    [InlineData(StudioShortcutKey.C, StudioShortcutAction.AddCallout)]
    [InlineData(StudioShortcutKey.T, StudioShortcutAction.AddText)]
    [InlineData(StudioShortcutKey.H, StudioShortcutAction.AddRectangle)]
    [InlineData(StudioShortcutKey.E, StudioShortcutAction.AddEllipse)]
    [InlineData(StudioShortcutKey.B, StudioShortcutAction.AddRedaction)]
    [InlineData(StudioShortcutKey.M, StudioShortcutAction.AddEmoji)]
    public void TheToolKeys_AddOnce_AndLeaveTextAlone(StudioShortcutKey key, StudioShortcutAction action)
    {
        StudioShortcutInput Input(bool repeat = false, bool text = false, bool control = false) =>
            new(key, IsControlDown: control, IsShiftDown: false, IsAltDown: false, IsRepeat: repeat, IsTextInputFocused: text, IsReady: true, IsExporting: false);

        Assert.Equal(action, StudioShortcuts.Resolve(Input()));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(Input(repeat: true)));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(Input(text: true)));
        // With Control, E is still Export.
        Assert.Equal(key == StudioShortcutKey.E ? StudioShortcutAction.Export : StudioShortcutAction.None, StudioShortcuts.Resolve(Input(control: true)));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(Input() with { IsDragging = true }));
    }

    [Fact]
    public void ControlE_StillExports()
    {
        var input = new StudioShortcutInput(StudioShortcutKey.E, IsControlDown: true, IsShiftDown: false, IsAltDown: false, IsRepeat: false, IsTextInputFocused: false, IsReady: true, IsExporting: false);

        Assert.Equal(StudioShortcutAction.Export, StudioShortcuts.Resolve(input));
    }

    [Fact]
    public void ControlD_DuplicatesOnlyASelectedAnnotation_AndOnlyWhenFree()
    {
        var input = new StudioShortcutInput(StudioShortcutKey.D, IsControlDown: true, IsShiftDown: false, IsAltDown: false, IsRepeat: false, IsTextInputFocused: false, IsReady: true, IsExporting: false) { HasSelectedAnnotation = true };

        Assert.Equal(StudioShortcutAction.DuplicateSelectedAnnotation, StudioShortcuts.Resolve(input));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(input with { HasSelectedAnnotation = false }));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(input with { IsDragging = true }));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(input with { IsTextInputFocused = true }));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(input with { IsExporting = true }));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(input with { IsTypeToSearchFocused = true }));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(input with { IsRepeat = true }));
        Assert.Equal(StudioShortcutAction.None, StudioShortcuts.Resolve(input with { IsControlDown = false }));
    }

    [Fact]
    public async Task Duplicating_CopiesAboveTheOriginal_NudgedAndSelected_AsOneUndoStep()
    {
        var session = await OpenAsync(CreateProject());
        session.Scrub(2);
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Emoji);
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow);
        session.SelectAnnotation(0);
        var original = session.SelectedAnnotation!;

        Assert.Equal(new StudioAnnotationEditResult(true, 1), session.DuplicateSelectedAnnotation());

        var annotations = Preview.LastProject!.Overlays.Annotations;
        Assert.Equal(3, annotations.Length);
        Assert.Equal(StudioAnnotationKinds.Arrow, annotations[2].Kind);
        var copy = annotations[1];
        Assert.Equal(1, session.SelectedAnnotationIndex);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.Equal(original.Text, copy.Text);
        Assert.Equal(original.Start, copy.Start, Precision);
        Assert.Equal(original.End, copy.End, Precision);
        Assert.Equal(Math.Clamp(original.X + 0.02, 0, 1), copy.X, Precision);
        Assert.Equal(Math.Clamp(original.Y + 0.02, 0, 1), copy.Y, Precision);

        session.Undo();
        Assert.Equal(2, Preview.LastProject!.Overlays.Annotations.Length);

        session.SelectNothing();
        Assert.Equal(new StudioAnnotationEditResult(false, null), session.DuplicateSelectedAnnotation());
    }

    [Fact]
    public async Task ChoosingAnEmoji_IsOneUndoStep_AndABlankOneIsIgnored()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Emoji);
        Assert.Equal("\U0001F44D", session.SelectedAnnotation!.Text);
        Assert.False(session.SelectedAnnotation.Shadow);

        session.SetAnnotationEmoji(0, "\U0001F680");
        session.SetAnnotationShadow(0, true);
        session.SetAnnotationSize(0, StudioAnnotationSize.Large);
        Assert.Equal(new StudioAnnotationEditResult(false, 0), session.SetAnnotationEmoji(0, " "));

        var emoji = session.SelectedAnnotation!;
        Assert.Equal("\U0001F680", emoji.Text);
        Assert.True(emoji.Shadow);
        Assert.Equal(StudioAnnotationSize.Large, emoji.Size);

        session.Undo();
        session.Undo();
        Assert.Equal("\U0001F680", session.SelectedAnnotation!.Text);
        session.Undo();
        Assert.Equal("\U0001F44D", session.SelectedAnnotation!.Text);
    }

    [Fact]
    public async Task AnArea_ShowsItsRect_AndADragOfACornerIsOneUndoStep()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Rectangle);
        var handle = Assert.Single(session.GetAnnotationHandles(1920, 1080));
        Assert.Equal(StudioAnnotationKinds.Rectangle, handle.Kind);
        var box = handle.Box!.Value;
        Assert.True(box.Width > 0 && box.Height > 0);

        var start = session.SelectedAnnotation!;
        var changes = new List<StudioEditorChanges>();
        session.Changed += (_, e) => changes.Add(e.Changes);
        session.BeginGesture();
        session.DragAnnotation(0, start, StudioAnnotationPart.BottomRight, 50, 0, null, 1920, 1080);
        session.DragAnnotation(0, start, StudioAnnotationPart.BottomRight, 100, 40, null, 1920, 1080);
        Assert.Equal([StudioEditorChanges.AnnotationGeometry, StudioEditorChanges.AnnotationGeometry], changes);
        Assert.Equal(session.SelectedAnnotation, Assert.Single(Preview.LastProject!.Overlays.Annotations));
        session.EndGesture();
        Assert.Equal(StudioEditorChanges.Project, changes[^1]);
        Assert.True(session.SelectedAnnotation!.Width > start.Width);

        session.Undo();
        Assert.Equal(start.Width, session.SelectedAnnotation!.Width, Precision);
        Assert.Equal(start.X, session.SelectedAnnotation!.X, Precision);
    }

    [Fact]
    public async Task ShiftOnAShapesCorner_PassesThroughTheSession_AndLeavesEqualSidesOnThePreview()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Star);
        var start = session.SelectedAnnotation!;

        session.BeginGesture();
        Assert.NotNull(session.DragAnnotation(0, start, StudioAnnotationPart.BottomRight, 160, 20, null, 1920, 1080, keepsSidesEqual: true));
        session.EndGesture();

        var box = Assert.Single(session.GetAnnotationHandles(1920, 1080)).Box!.Value;
        Assert.Equal(box.Width, box.Height, 3);
    }

    [Fact]
    public async Task AnnotationSliders_CoalescePreviewAndSaveOnlyAfterRelease()
    {
        var id = CreateProject();
        var root = StudioTimelineEditing.ToTimelineProject(Projects.Load(id));
        Projects.Save(root with { Timeline = StudioTimelineEditing.Split(root.Timeline!, root.Timeline!.Clips[0].Id, 5)! });
        var session = await OpenAsync(id);
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Rectangle);
        session.SetAnnotationStrokeGradient(0, new("#123456", "#ABCDEF", 30));
        session.SetAnnotationFillGradient(0, new("#00FF00", "#112233", 240));
        var start = session.SelectedAnnotation!;
        Log.Clear();
        Changes.Clear();
        Preview.Calls.Clear();
        session.BeginGesture();
        session.SetAnnotationScale(0, 1.5);
        session.SetAnnotationScale(0, 2);
        session.SetAnnotationScale(0, 2);
        Assert.Single(Preview.Calls, call => call == "UpdateProject");
        Advance(20);
        Assert.Equal(StudioProjectJson.WriteProject(session.Manifest!), StudioProjectJson.WriteProject(Preview.LastProject!));
        session.SetAnnotationScale(0, 2.5);
        Advance(StudioEditorSession.AutosaveDelay.TotalMilliseconds * 2);
        Assert.Equal(0, LogCount("store.save"));
        session.SetAnnotationScale(0, 1.75);
        session.SetAnnotationScale(0, 1.25);
        Assert.Equal(Enumerable.Repeat(StudioEditorChanges.AnnotationSlider, 5), Changes);
        session.EndGesture();
        Assert.Equal(StudioEditorChanges.Project, Changes[^1]);
        Assert.Equal(StudioProjectJson.WriteProject(session.Manifest!), StudioProjectJson.WriteProject(Preview.LastProject!));
        var updates = Preview.Calls.Count;
        Advance(StudioEditorSession.AutosaveDelay.TotalMilliseconds);
        Assert.Equal(updates, Preview.Calls.Count);
        Assert.Equal(1, LogCount("store.save"));
        var final = session.SelectedAnnotation;
        session.Undo();
        Assert.Equal(start, session.SelectedAnnotation);
        session.Redo();
        Assert.Equal(final, session.SelectedAnnotation);
    }

    [Fact]
    public async Task AFadeSwitch_TakesTheCanvasLength_AndItsSliderIsOneUndoStep()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow);
        var plain = session.SelectedAnnotation!;

        Assert.True(session.SetAnnotationFadeInEnabled(0, true).Changed);
        Assert.Equal(StudioAnnotationFade.DefaultSeconds, session.SelectedAnnotation!.FadeIn);
        session.BeginGesture();
        session.SetAnnotationFadeIn(0, 1.2);
        session.SetAnnotationFadeIn(0, 9);
        session.EndGesture();
        Assert.Equal(StudioAnnotationFade.MaximumSeconds, session.SelectedAnnotation!.FadeIn);
        Assert.True(session.SetAnnotationFadeInEnabled(0, false).Changed);
        Assert.Equal(0, session.SelectedAnnotation!.FadeIn);

        session.Undo();
        Assert.Equal(StudioAnnotationFade.MaximumSeconds, session.SelectedAnnotation!.FadeIn);
        session.Undo();
        Assert.Equal(StudioAnnotationFade.DefaultSeconds, session.SelectedAnnotation!.FadeIn);
        session.Undo();
        Assert.Equal(plain, session.SelectedAnnotation);

        session.ApplyStyle(new StudioStyle { Canvas = new StudioStyleCanvas { MarkDefaults = new StudioMarkDefaults { FadeOut = 1.5 } } }, [StudioStyleSection.Marks]);
        session.SelectAnnotation(0);
        Assert.True(session.SetAnnotationFadeOutEnabled(0, true).Changed);
        Assert.Equal((0d, 1.5), (session.SelectedAnnotation!.FadeIn, session.SelectedAnnotation.FadeOut));
    }

    [Fact]
    public async Task WhilePaused_TheSelectedAnnotationIsShownWithoutItsFades_AndPlayingFadesIt()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Arrow);
        Assert.Empty(Preview.Unfaded);

        session.SetAnnotationFadeOutEnabled(0, true);
        var id = session.SelectedAnnotation!.Id;
        Assert.Equal(id, Assert.Single(Preview.Unfaded)!.Value.AnnotationId);

        session.TogglePlayback();
        Assert.Null(Preview.Unfaded[^1]);
        session.TogglePlayback();
        Assert.Equal(id, Preview.Unfaded[^1]!.Value.AnnotationId);

        session.SelectAnnotation(null);
        Assert.Null(Preview.Unfaded[^1]);
        Assert.Equal(4, Preview.Unfaded.Count);
    }

    [Fact]
    public void Delete_RemovesTheSelectedAnnotation()
    {
        var input = new StudioShortcutInput(StudioShortcutKey.Delete, false, false, false, false, false, true, false) { HasSelectedAnnotation = true };

        Assert.Equal(StudioShortcutAction.RemoveSelectedAnnotation, StudioShortcuts.Resolve(input));
    }

    [Fact]
    public async Task TransformDraggingIsOneUndoStepAndTheRotationSliderIsIndependent()
    {
        var session = await OpenAsync(CreateProject());
        session.AddAnnotationAtPlayhead(StudioAnnotationKinds.Emoji);
        var start = session.SelectedAnnotation!;
        session.BeginGesture();
        session.TransformAnnotation(0, start, StudioAnnotationPart.BottomRight, new(500, 250), new(600, 350), new(650, 400));
        session.TransformAnnotation(0, start, StudioAnnotationPart.BottomRight, new(500, 250), new(600, 350), new(700, 450));
        session.EndGesture();
        Assert.Equal(2, session.SelectedAnnotation!.Scale);
        session.SetAnnotationRotation(0, 45);
        Assert.Equal(45, Assert.Single(session.GetAnnotationHandles(1920, 1080)).Rotation);
        session.Undo();
        Assert.Equal(0, session.SelectedAnnotation!.Rotation);
        Assert.Equal(2, session.SelectedAnnotation.Scale);
        session.Undo();
        Assert.Equal(start, session.SelectedAnnotation);
        session.Redo();
        Assert.Equal(2, session.SelectedAnnotation!.Scale);
    }

    [Fact]
    public void TheWords_NameAnAnnotation_InOneLine()
    {
        var callout = new StudioAnnotation { Kind = StudioAnnotationKinds.Callout, Text = "Billing lives\nhere", Start = 12, End = 16.5 };

        Assert.Equal("Arrow", StudioEditorText.GetAnnotationLabel(new StudioAnnotation()));
        Assert.Equal("Callout: Billing lives here", StudioEditorText.GetAnnotationLabel(callout));
        Assert.Equal("Text: a very long title that g…", StudioEditorText.GetAnnotationLabel(new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Text = "a very long title that goes on and on" }));
        Assert.Equal(
            "Text: " + string.Concat(Enumerable.Repeat("\U0001F600", 24)) + "\u2026",
            StudioEditorText.GetAnnotationLabel(new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Text = string.Concat(Enumerable.Repeat("\U0001F600", 30)) }));
        Assert.Equal("Annotation: later", StudioEditorText.GetAnnotationLabel(new StudioAnnotation { Kind = "highlight", Text = "later" }));
        Assert.Equal("Callout: Billing lives here, 12.0 to 16.5 seconds", StudioEditorText.GetAnnotationDescription(callout));
        Assert.Equal("Annotation 2 of 3, Callout: Billing lives here, 12.0 to 16.5 seconds", StudioEditorText.GetAnnotationStepText(1, 3, callout));
        Assert.Equal("Text added.", StudioEditorText.GetAnnotationAddedMessage(StudioAnnotationKinds.Text));
    }
}
