using TinyClips.Core.Automation;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

/// <summary>A planned project in the editor: a plan with nothing recorded, takes landing and being deleted, and plan edits.</summary>
public sealed class StudioEditorSessionPlanTests : StudioEditorSessionTestBase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly StudioPlanTemplate Walkthrough = new()
    {
        Name = "Walkthrough",
        Segments = [new() { Title = "Hello", Script = "Say hello." }, new() { Title = "Demo" }, new() { Title = "Wrap" }],
    };

    private async Task<(StudioEditorSession Session, string ProjectId)> OpenPlanAsync(StudioPlanTemplate? template = null)
    {
        var project = Projects.CreatePlannedProject("", template, "1.9.0");
        return (await OpenAsync(project.Id), project.Id);
    }

    private async Task<StudioTimelineChangeOutcome> LandAsync(StudioEditorSession session, string segmentId, string name)
    {
        var outcome = await session.LandTakeAsync(segmentId, [new(CreateVideoFile(name))], StudioTakeOrigin.Recorded, Token);
        Pump();
        Assert.True(outcome.Succeeded, outcome.Message);
        return outcome;
    }

    private string ScreenFileOfTake(StudioEditorSession session, string projectId, string segmentId, string takeId)
    {
        var take = session.GetSegment(segmentId)!.Takes.Single(item => item.Id == takeId);
        var source = session.Manifest!.MediaSources!.Single(item => item.Id == take.SourceIds.Single());
        return Path.Combine(Projects.GetPaths(projectId).ProjectDirectory, source.Sources.Screen.File);
    }

    [Fact]
    public void CreatePlannedProject_StartsWithSomethingToWriteAndNoMedia()
    {
        var blank = Projects.CreatePlannedProject("  ", null, "1.9.0");
        var templated = Projects.CreatePlannedProject("", Walkthrough, "1.9.0");
        var named = Projects.CreatePlannedProject(" Launch video ", Walkthrough, "1.9.0");

        Assert.Equal((StudioProjectStore.UntitledPlanName, 1), (blank.Name, blank.Plan!.Segments.Length));
        Assert.All([blank, templated, named], plan => Assert.Equal(4, plan.SchemaVersion));
        Assert.Equal("Walkthrough", templated.Name);
        Assert.Equal(["Hello", "Demo", "Wrap"], templated.Plan!.Segments.Select(segment => segment.Title));
        Assert.Equal("Say hello.", templated.Plan.Segments[0].Script);
        Assert.Equal("Launch video", named.Name);
        Assert.All(templated.Plan.Segments, segment => Assert.Equal(StudioSegmentStatus.NotRecorded, segment.Status));
        Assert.Equal(["poster.jpg"], StudioProjectDestination.OwnedFiles(templated));
        var loaded = Projects.Load(templated.Id);
        Assert.Equal(StudioProjectJson.WriteProject(templated), StudioProjectJson.WriteProject(loaded));
        Assert.True(StudioEditorModel.IsPlanOnlyProject(loaded));
    }

    [Fact]
    public async Task APlanWithNothingRecordedIsListedAsPlannedButNotOfferedAsARecording()
    {
        var plan = Projects.CreatePlannedProject("", Walkthrough, "1.9.0");
        var paths = Projects.GetPaths(plan.Id);

        var summary = Assert.Single(Projects.ListSummaries(), item => item.Id == plan.Id);
        Assert.True(summary.IsPlanned);
        Assert.True(summary.IsPlanOnly);
        Assert.True(summary.SourceExists);
        Assert.Equal("Planned", StudioTakeLinkage.LibraryKind(summary));
        Assert.Empty(StudioProjectSummary.MenuDrafts([summary]));
        Assert.Equal([plan.Id], StudioProjectSummary.Recent([summary], excludingId: null, limit: 5).Select(item => item.Id));

        var described = AutomationStudioTimeline.Describe(plan, paths);
        Assert.Empty(described["clips"]!.AsArray());
        Assert.Equal(0, (double)described["duration"]!);
        var refused = Assert.Throws<StudioProjectInvalidException>(() =>
        {
            _ = new StudioExporter().ExportAsync(plan, new StudioEvents(), paths, Path.Combine(paths.ProjectDirectory, "out.mp4"), cancellationToken: Token);
        });
        Assert.Equal("Record a segment of the plan before exporting.", refused.Message);

        var session = await OpenAsync(plan.Id);
        await LandAsync(session, session.Plan!.Segments[0].Id, "Hello take");

        var recorded = Assert.Single(Projects.ListSummaries(), item => item.Id == plan.Id);
        Assert.True(recorded.IsPlanned);
        Assert.False(recorded.IsPlanOnly);
        Assert.Equal([plan.Id], StudioProjectSummary.MenuDrafts([recorded]).Select(item => item.Id));
        Assert.Single(AutomationStudioTimeline.Describe(Projects.Load(plan.Id), paths)["clips"]!.AsArray());
    }

    [Fact]
    public async Task APlanWithNothingRecordedOpensWithoutAPreviewAndCannotExport()
    {
        var (session, _) = await OpenPlanAsync(Walkthrough);

        Assert.True(session.IsEditable);
        Assert.True(session.IsPlanned);
        Assert.True(session.IsPlanOnly);
        Assert.False(session.CanExport);
        Assert.Empty(Previews.Opened);
        Assert.Empty(Errors);
        Assert.Equal(3, session.Plan!.Segments.Length);
        Assert.Null(session.SelectedClipId);
    }

    [Fact]
    public async Task CanvasChosenBeforeFirstTakeSurvivesItsArrivalAndUndo()
    {
        var (session, id) = await OpenPlanAsync(Walkthrough);
        session.SetCanvasSize(new(1080, 1920));
        await LandAsync(session, session.Plan!.Segments[0].Id, "Intro camera");

        Assert.Equal(new StudioSize(1080, 1920), session.CanvasSize);
        Assert.Equal(new StudioCanvasDimensions(1080, 1920), Projects.Load(id).Canvas.Size);
        session.Undo();
        Assert.True(session.IsPlanOnly);
        Assert.Equal(new StudioSize(1080, 1920), session.CanvasSize);
        session.Undo();
        Assert.Equal(new StudioSize(1920, 1080), session.CanvasSize);
    }

    [Fact]
    public async Task TheFirstTakeLandsAsTheRecordingThePlanPlays()
    {
        var (session, id) = await OpenPlanAsync(Walkthrough);
        var demo = session.Plan!.Segments[1].Id;

        var outcome = await LandAsync(session, demo, "Demo take");

        Assert.False(session.IsPlanOnly);
        Assert.True(session.CanExport);
        Assert.Single(Previews.Opened);
        Assert.False(Preview.IsDisposed);
        Assert.Equal(1280, session.Manifest!.Sources.Screen.Width);
        Assert.Equal(new StudioSize(1920, 1080), session.CanvasSize);
        var segment = session.GetSegment(demo)!;
        Assert.Equal(["Hello", "Demo", "Wrap"], session.Plan!.Segments.Select(item => item.Title));
        Assert.Equal(StudioSegmentStatus.Recorded, segment.Status);
        Assert.Equal(segment.ActiveTakeId, Assert.Single(session.Manifest.Timeline!.Clips).TakeId);
        Assert.Equal(session.Manifest.Timeline.Clips[0].Id, session.SelectedClipId);
        Assert.Equal(demo, session.SelectedSegmentId);
        Assert.Equal(StudioProjectJson.WriteProject(outcome.Manifest!), StudioProjectJson.WriteProject(Projects.Load(id)));
        Assert.Empty(Errors);

        session.Undo();
        Pump();
        Assert.True(session.IsPlanOnly);
        Assert.False(session.CanExport);
        Assert.True(Preview.IsDisposed);

        session.Redo();
        Pump();
        Assert.False(session.IsPlanOnly);
        Assert.Equal(2, Previews.Opened.Count);
        Assert.False(Preview.IsDisposed);
    }

    [Fact]
    public async Task DeletingATakeDeletesItsRecordingAndPutsTheOneBeforeBack()
    {
        var (session, id) = await OpenPlanAsync();
        var segment = session.Plan!.Segments[0].Id;
        await LandAsync(session, segment, "First");
        var first = session.GetSegment(segment)!.ActiveTakeId!;
        var firstFile = ScreenFileOfTake(session, id, segment, first);
        await LandAsync(session, segment, "Second");
        var second = session.GetSegment(segment)!.ActiveTakeId!;
        var secondFile = ScreenFileOfTake(session, id, segment, second);
        Assert.NotEqual(first, second);
        Assert.True(File.Exists(secondFile));

        var outcome = session.DeleteTake(segment, second);
        Pump();

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Contains("store.removeMedia", Log);
        Assert.False(File.Exists(secondFile));
        Assert.True(File.Exists(firstFile));
        var after = session.GetSegment(segment)!;
        Assert.Equal([first], after.Takes.Select(take => take.Id));
        Assert.Equal(first, after.ActiveTakeId);
        Assert.Equal(first, Assert.Single(session.Manifest!.Timeline!.Clips).TakeId);
        Assert.False(session.CanUndo);
        Assert.False(session.IsPlanOnly);
        Assert.Equal(StudioProjectJson.WriteProject(session.Manifest), StudioProjectJson.WriteProject(Projects.Load(id)));
        Assert.Empty(Errors);

        Assert.True(session.DeleteTake(segment, first).Succeeded);
        Pump();
        Assert.True(session.IsPlanOnly);
        Assert.False(File.Exists(firstFile));
        Assert.True(Preview.IsDisposed);
        Assert.True(StudioProjectMedia.HasNoRootRecording(Projects.Load(id)));
    }

    [Fact]
    public async Task DeletingTheFirstTakeKeepsALaterTakeWithoutEvents()
    {
        var (session, id) = await OpenPlanAsync();
        var segment = session.Plan!.Segments[0].Id;
        var original = Projects.BeginRecording();
        File.WriteAllBytes(original.ScreenPath, [1, 2, 3]);
        Projects.SaveEvents(original.ProjectId, new StudioEvents());
        var recording = Projects.CompleteRecording(original.ProjectId, new StudioProjectCreationRequest(
            "Native take", new(1920, 1080, 10), null, StudioAnchor.BottomRight, new(), false, "test"));
        var landed = await session.LandTakeAsync(segment,
            [new(original.ScreenPath, recording, IsRecordedTake: true)], StudioTakeOrigin.Recorded, Token);
        Pump();
        Assert.True(landed.Succeeded, landed.Message);
        Assert.Equal(4, Projects.Load(recording.Id).SchemaVersion);
        Assert.Equal(4, Projects.Load(id).SchemaVersion);
        var first = session.GetSegment(segment)!.ActiveTakeId!;
        var firstFile = ScreenFileOfTake(session, id, segment, first);
        var firstEvents = Projects.GetPaths(session.Manifest!).EventsPath;
        Assert.True(File.Exists(firstEvents));
        await LandAsync(session, segment, "Camera only");
        var second = session.GetSegment(segment)!.ActiveTakeId!;
        var secondFile = ScreenFileOfTake(session, id, segment, second);

        var expected = Projects.Load(id);
        var proposal = StudioPlanEditing.DeleteTake(expected, segment, first, out _);
        var defaultEvents = Path.Combine(Projects.GetPaths(id).ProjectDirectory, StudioProjectStore.EventsFileName);
        Assert.Throws<StudioProjectInvalidException>(() => Projects.CommitMediaRemoval(expected,
            proposal with { Sources = proposal.Sources with { Events = StudioProjectStore.EventsFileName } }));
        File.WriteAllText(defaultEvents, "not part of either take");
        Assert.Throws<StudioProjectInvalidException>(() => Projects.CommitMediaRemoval(expected, proposal));
        Assert.Equal("not part of either take", File.ReadAllText(defaultEvents));
        File.Delete(defaultEvents);

        var deleted = session.DeleteTake(segment, first);
        Pump();

        Assert.True(deleted.Succeeded, deleted.Message);
        var saved = Projects.Load(id);
        Assert.Equal(second, Assert.Single(saved.Plan!.Segments[0].Takes).Id);
        Assert.Equal(second, Assert.Single(saved.Timeline!.Clips).TakeId);
        Assert.Equal(Path.GetFileName(secondFile), saved.Sources.Screen.File);
        Assert.Null(saved.Sources.Events);
        Assert.True(File.Exists(secondFile));
        Assert.False(File.Exists(firstFile));
        Assert.False(File.Exists(firstEvents));
        Assert.True(File.Exists(original.ScreenPath));
        Assert.True(File.Exists(original.EventsPath));
        Assert.True(session.DeleteTake(segment, second).Succeeded);
        Assert.True(StudioProjectMedia.HasNoRootRecording(Projects.Load(id)));
    }

    [Fact]
    public async Task CommitMediaRemoval_IsRefusedWhenTheFileChangedOrTheProposalAddsMedia()
    {
        var (session, id) = await OpenPlanAsync();
        var segment = session.Plan!.Segments[0].Id;
        await LandAsync(session, segment, "Only");
        var expected = Projects.Load(id);
        var take = session.GetSegment(segment)!.ActiveTakeId!;
        var proposal = StudioPlanEditing.DeleteTake(expected, segment, take, out _);
        var added = expected.MediaSources![0] with { Id = "extra-source" };

        var changed = expected.MediaSources![0] with { Kind = StudioMediaSourceKind.NativeRecording };
        Assert.Throws<StudioProjectInvalidException>(() =>
            Projects.CommitMediaRemoval(expected, expected with { MediaSources = [changed] }));
        Assert.Throws<StudioProjectInvalidException>(() =>
            Projects.CommitMediaRemoval(expected, expected with { MediaSources = [.. expected.MediaSources, added] }));
        Projects.Save(expected with { Name = "Changed elsewhere" });
        Assert.Throws<StudioProjectStaleException>(() => Projects.CommitMediaRemoval(expected, proposal));
        Assert.Single(Projects.Load(id).MediaSources!);
    }

    [Fact]
    public async Task DeletingATakeWaitsForProjectReaders()
    {
        var (session, id) = await OpenPlanAsync();
        var segment = session.Plan!.Segments[0].Id;
        await LandAsync(session, segment, "Take");
        var take = session.GetSegment(segment)!.ActiveTakeId!;
        var file = ScreenFileOfTake(session, id, segment, take);
        using (Projects.AcquireProjectUse(id))
        {
            var refused = session.DeleteTake(segment, take);
            Assert.False(refused.Succeeded);
            Assert.True(File.Exists(file));
            Assert.Single(Projects.Load(id).Plan!.Segments[0].Takes);
        }
        Assert.True(session.DeleteTake(segment, take).Succeeded);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task DeletingOriginalRootRemovesItsImplicitEventsWhenFlatTakeSurvives()
    {
        var (session, id) = await OpenPlanAsync();
        var segment = session.Plan!.Segments[0].Id;
        var recording = Projects.Load(CreateProject());
        Projects.SaveEvents(recording.Id, new StudioEvents());
        var landed = await session.LandTakeAsync(segment,
            [new(Projects.GetPaths(recording).ScreenPath, recording, IsRecordedTake: true)], StudioTakeOrigin.Recorded, Token);
        Pump();
        Assert.True(landed.Succeeded, landed.Message);
        var first = session.GetSegment(segment)!.ActiveTakeId!;
        await LandAsync(session, segment, "Flat take");
        var saved = Projects.Load(id);
        var firstSource = saved.MediaSources!.Single(source => source.Id == saved.Plan!.Segments[0].Takes[0].SourceIds[0]);
        var directory = Projects.GetPaths(id).ProjectDirectory;
        var defaultEvents = Path.Combine(directory, StudioProjectStore.EventsFileName);
        File.Move(Path.Combine(directory, firstSource.Sources.Events!), defaultEvents);
        saved = Projects.Save(saved with
        {
            Sources = saved.Sources with { Events = null },
            MediaSources = saved.MediaSources!.Select(source => source.Id == firstSource.Id
                ? source with { Sources = source.Sources with { Events = StudioProjectStore.EventsFileName } }
                : source).ToArray(),
        });
        var proposal = StudioPlanEditing.DeleteTake(saved, segment, first, out _);

        var result = Projects.CommitMediaRemoval(saved, proposal);

        Assert.False(File.Exists(defaultEvents));
        Assert.Null(result.Sources.Events);
        Assert.Single(result.MediaSources!);
    }

    [Fact]
    public async Task AMistakeInAPlanEditIsSaidAndChangesNothing()
    {
        var (session, id) = await OpenPlanAsync(Walkthrough);
        var before = StudioProjectJson.WriteProject(session.Manifest!);

        Assert.Empty(session.AddSegments(Enumerable.Repeat(new StudioSegmentDetails(), StudioPlanTemplate.MaxSegments).ToArray()));
        Assert.False(session.UpdateSegment("missing", new() { Title = "Nope" }));
        Assert.False(session.SelectTake(session.Plan!.Segments[0].Id, "take-missing"));

        Assert.Equal([StudioEditorErrorKind.Plan, StudioEditorErrorKind.Plan, StudioEditorErrorKind.Plan], ErrorKinds);
        Assert.Equal(before, StudioProjectJson.WriteProject(session.Manifest!));
        Assert.False(session.CanUndo);
        Advance(600);
        Assert.Equal(before, StudioProjectJson.WriteProject(Projects.Load(id) with { ModifiedAt = session.Manifest!.ModifiedAt }));
    }

    [Fact]
    public async Task PlanEditsAreUndoStepsThatAreSaved()
    {
        var (session, id) = await OpenPlanAsync(Walkthrough);
        var hello = session.Plan!.Segments[0].Id;

        var added = session.AddSegments([new() { Title = "Bonus" }], 1);
        Assert.True(session.UpdateSegment(hello, StudioSegmentDetails.From(session.GetSegment(hello)!) with { Title = "Hi" }));
        Assert.True(session.MoveSegment(hello, 3));
        Assert.True(session.SetSegmentInclusion(added[0], StudioSegmentInclusion.Skip));
        Advance(600);

        var onDisk = Projects.Load(id).Plan!;
        Assert.Equal(["Bonus", "Demo", "Wrap", "Hi"], onDisk.Segments.Select(segment => segment.Title));
        Assert.Equal(StudioSegmentStatus.Skipped, onDisk.Segments[0].Status);
        Assert.False(session.HasUnsavedEdits);
        Assert.Empty(Errors);

        session.Undo();
        session.Undo();
        Assert.Equal(["Hi", "Bonus", "Demo", "Wrap"], session.Plan!.Segments.Select(segment => segment.Title));
        session.Undo();
        session.Undo();
        Assert.Equal(["Hello", "Demo", "Wrap"], session.Plan!.Segments.Select(segment => segment.Title));
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task APlanIsOfferedToContinueWhileASegmentIsStillToRecord()
    {
        var (session, id) = await OpenPlanAsync(Walkthrough);
        var segments = session.Plan!.Segments.Select(segment => segment.Id).ToArray();
        var ordinary = CreateProject();

        StudioProjectSummary Listed() => Assert.Single(Projects.ListSummaries(), item => item.Id == id);
        Assert.Equal(3, Listed().OpenSegmentCount);
        Assert.Equal(0, Assert.Single(Projects.ListSummaries(), item => item.Id == ordinary).OpenSegmentCount);
        Assert.Equal([id], StudioProjectSummary.ContinuablePlans(Projects.ListSummaries()).Select(item => item.Id));

        await LandAsync(session, segments[0], "Hello take");
        Assert.True(session.SetSegmentInclusion(segments[1], StudioSegmentInclusion.Skip));
        Advance(600);
        Assert.Equal(segments[2], Projects.Load(id).Plan!.NextOpenSegment?.Id);
        Assert.Equal(1, Listed().OpenSegmentCount);

        Assert.True(session.SetSegmentInclusion(segments[2], StudioSegmentInclusion.Exclude));
        Advance(600);
        Assert.Null(Projects.Load(id).Plan!.NextOpenSegment);
        Assert.Equal(0, Listed().OpenSegmentCount);
        Assert.Empty(StudioProjectSummary.ContinuablePlans(Projects.ListSummaries()));
    }

    [Fact]
    public async Task ChoosingASegmentIsASelectionChange()
    {
        var (session, _) = await OpenPlanAsync(Walkthrough);
        var wrap = session.Plan!.Segments[2].Id;
        Changes.Clear();

        Assert.True(session.SelectSegment(wrap));

        Assert.Equal(wrap, session.SelectedSegmentId);
        Assert.Contains(Changes, change => change.HasFlag(StudioEditorChanges.Selection));
        Assert.False(session.SelectSegment("missing"));
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task CreatePlan_TurnsARecordingIntoAPlanAsOneUndoStep()
    {
        var id = CreateProject();
        var session = await OpenAsync(id);
        Assert.True(session.CanCreatePlan);

        Assert.True(await session.CreatePlanAsync(Token));

        var segment = Assert.Single(session.Plan!.Segments);
        Assert.Equal(StudioSegmentStatus.Recorded, segment.Status);
        Assert.Equal(segment.Id, session.Manifest!.Timeline!.Clips.Single().SegmentId);
        Assert.False(session.CanCreatePlan);
        Assert.True(session.CanExport);
        Advance(600);
        Assert.NotNull(Projects.Load(id).Plan);

        session.Undo();
        Assert.False(session.IsPlanned);
        Assert.True(session.CanCreatePlan);
    }

    [Theory]
    [InlineData(".mp4")]
    [InlineData(".mov")]
    public async Task CreatePlan_AdoptsExternalVideoAndKeepsItForPreviewExportAndUndo(string extension)
    {
        var original = CreateVideoFile("External");
        var path = Path.ChangeExtension(original, extension);
        if (path != original) File.Move(original, path);
        var project = Projects.GetOrCreateFlatProject(path, new(1280, 720, 6, 30), "1.9.0");
        var session = await OpenAsync(project.Id);
        session.SetTrimEnd(4);

        Assert.True(await session.CreatePlanAsync(Token));
        Pump();

        var saved = Projects.Load(project.Id);
        var source = Assert.Single(saved.MediaSources!);
        var copied = Projects.GetPaths(saved).ScreenPath;
        Assert.False(saved.Sources.Screen.External);
        Assert.False(source.Sources.Screen.External);
        Assert.Equal(StudioMediaSourceKind.FlatVideo, source.Kind);
        Assert.Equal(saved.Sources.Screen.File, source.Sources.Screen.File);
        Assert.Equal("External", File.ReadAllText(copied));
        Assert.Equal(4, saved.Timeline!.Clips.Single().Edits!.TrimEnd);
        Assert.NotNull(saved.Plan);
        File.Delete(path);
        Assert.True(File.Exists(copied));
        Assert.Equal(copied, Previews.Requests[^1].Paths.ScreenPath);
        Assert.Equal(source.Sources.Screen.File, Previews.Requests[^1].Project.MediaSources![0].Sources.Screen.File);

        session.Undo();
        Pump();
        Assert.False(session.IsPlanned);
        Assert.Equal(1, session.Manifest!.SchemaVersion);
        Assert.Equal(copied, Previews.Requests[^1].Paths.ScreenPath);
        Assert.False(session.Manifest.Sources.Screen.External);
        Assert.True(session.SaveNow());
        Assert.Equal(copied, Projects.GetPaths(Projects.Load(project.Id)).ScreenPath);

        session.Redo();
        Pump();
        Assert.True(session.IsPlanned);
        var export = session.ExportAsync(() => ExportPath, default);
        Assert.Equal(copied, Assert.Single(Exporter.Exports).Paths.ScreenPath);
        Assert.False(Exporter.Exports[0].Project.MediaSources![0].Sources.Screen.External);
        Exporter.Complete();
        await FinishAsync(export);
        Assert.Empty(Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreatePlan_WhenStagingIsCanceledOrTheDiskChanges_DoesNotPublish(bool cancel)
    {
        var path = CreateVideoFile("External");
        var project = Projects.GetOrCreateFlatProject(path, new(1280, 720, 6, 30), "1.9.0");
        var session = await OpenAsync(project.Id);
        var directory = Projects.GetPaths(project.Id).ProjectDirectory;
        var filesBefore = Directory.GetFiles(directory).Select(Path.GetFileName).Order().ToArray();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var wasHeld = false;
        Store.Staged = () =>
        {
            wasHeld = !session.IsEditable;
            if (cancel) cancellation.Cancel();
            else Projects.Save(Projects.Load(project.Id) with { Audio = new StudioAudio { Volume = 0.3 } });
        };

        Assert.False(await session.CreatePlanAsync(cancellation.Token));

        var saved = Projects.Load(project.Id);
        Assert.True(wasHeld);
        Assert.True(session.IsEditable);
        Assert.False(session.IsPlanned);
        Assert.False(session.CanUndo);
        Assert.Equal(1, saved.SchemaVersion);
        Assert.True(saved.Sources.Screen.External);
        Assert.Empty(Directory.GetDirectories(directory, ".import-*"));
        Assert.Equal(filesBefore, Directory.GetFiles(directory).Select(Path.GetFileName).Order().ToArray());
        Assert.True(File.Exists(path));
        if (cancel) Assert.Empty(Errors);
        else Assert.Single(Errors);
    }

    [Fact]
    public async Task CreatePlan_WhenExternalVideoIsMissing_LeavesProjectUnchanged()
    {
        var path = CreateVideoFile("External");
        var project = Projects.GetOrCreateFlatProject(path, new(1280, 720, 6, 30), "1.9.0");
        var session = await OpenAsync(project.Id);
        var manifest = File.ReadAllBytes(Projects.GetPaths(project.Id).ProjectJsonPath);
        File.Delete(path);

        Assert.False(await session.CreatePlanAsync(Token));

        Assert.Equal(manifest, File.ReadAllBytes(Projects.GetPaths(project.Id).ProjectJsonPath));
        Assert.True(session.IsEditable);
        Assert.False(session.IsPlanned);
        Assert.False(session.CanUndo);
        Assert.Single(Errors);
        Assert.Empty(Directory.GetDirectories(Projects.GetPaths(project.Id).ProjectDirectory, ".import-*"));
    }

    [Fact]
    public async Task AddingClipsToAPlanGivesEachItsOwnRecordedSegment()
    {
        var (session, _) = await OpenPlanAsync(Walkthrough);

        var outcome = await session.AddClipsAsync(
            [new(CreateVideoFile("Extra A")), new(CreateVideoFile("Extra B"))], StudioClipPlacement.End, Token);
        Pump();

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Equal(["Hello", "Demo", "Wrap", "Extra A", "Extra B"], session.Plan!.Segments.Select(segment => segment.Title));
        Assert.All(session.Plan.Segments.Skip(3), segment => Assert.Equal(StudioSegmentStatus.Recorded, segment.Status));
        Assert.Equal(
            session.Plan.Segments.Skip(3).Select(segment => segment.Id),
            session.Manifest!.Timeline!.Clips.Select(clip => clip.SegmentId));
        Assert.Single(Previews.Opened);
        Assert.True(session.CanExport);
    }
}
