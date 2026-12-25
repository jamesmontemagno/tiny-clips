using TinyClips.App.Models.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Tests;

/// <summary>The plan pane's view model (#593): making a plan, changing its segments, what the empty canvas says, and templates.</summary>
public sealed class StudioViewModelPlanTests : StudioViewModelTestBase
{
    // Beside the test's videos folder, so it goes when the test does.
    private string TemplatesDirectory => Path.Combine(Path.GetDirectoryName(VideosFolder)!, "Templates");

    private string BuiltInFolder => Path.Combine(TemplatesDirectory, "BuiltIn");

    private static StudioPlanTemplate Plan(params string[] titles) => new()
    {
        Name = "Plan",
        Segments = titles.Select(title => new StudioPlanTemplateSegment { Title = title }).ToArray(),
    };

    private string[] SegmentIds(TinyClips.App.ViewModels.Studio.StudioViewModel viewModel) =>
        viewModel.PlanSegments.Select(item => item.Id).ToArray();

    [Fact]
    public async Task CreatingAPlanFromTheTimeline_MakesARecordedSegmentAndChoosesIt()
    {
        var id = CreateProject();
        var viewModel = await OpenAsync(id);
        Assert.False(viewModel.IsPlanned);
        Assert.True(viewModel.CanCreatePlan);

        Assert.True(await viewModel.CreatePlanFromTimelineAsync(TestContext.Current.CancellationToken));
        Pump();

        Assert.True(viewModel.IsPlanned);
        Assert.False(viewModel.IsPlanOnly);
        Assert.False(viewModel.CanCreatePlan);
        var segment = Assert.Single(viewModel.PlanSegments);
        Assert.Equal(StudioSegmentStatus.Recorded, segment.Status);
        Assert.Equal(segment.Id, viewModel.SelectedSegmentId);
        Assert.Equal("1 segment · nothing left to record", viewModel.PlanSummary);
        Assert.False(viewModel.HasPlanTarget);
        Assert.Contains("Plan created with 1 segment.", Announcements);

        await CloseAsync(viewModel);
        Assert.Single(Projects.Load(id).Plan!.Segments);
    }

    [Fact]
    public async Task CreatingAPlanFromAnExternalVideo_AdoptsItBeforeShowingThePlan()
    {
        Directory.CreateDirectory(VideosFolder);
        var path = Path.Combine(VideosFolder, "external.mov");
        File.WriteAllText(path, "video");
        var project = Projects.GetOrCreateFlatProject(path, new(1280, 720, 6, 30), "1.9.0");
        var viewModel = await OpenAsync(project.Id, enableTimelineImports: true);

        Assert.True(await viewModel.CreatePlanFromTimelineAsync(TestContext.Current.CancellationToken));
        Pump();

        var saved = Projects.Load(project.Id);
        Assert.True(viewModel.IsPlanned);
        Assert.Single(viewModel.PlanSegments);
        Assert.Contains("Plan created with 1 segment.", Announcements);
        Assert.False(saved.Sources.Screen.External);
        Assert.False(Assert.Single(saved.MediaSources!).Sources.Screen.External);
        Assert.Equal("video", File.ReadAllText(Projects.GetPaths(saved).ScreenPath));
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task APlanWithNothingRecorded_PointsTheEmptyCanvasAtTheSegmentToRecord()
    {
        var viewModel = await OpenAsync(Projects.CreatePlannedProject("", Plan("Hello", "Demo", "Wrap"), "1.9.0").Id);
        Assert.True(viewModel.IsPlanned);
        Assert.True(viewModel.IsPlanOnly);

        viewModel.SelectOpeningSegment();
        Pump();
        var ids = SegmentIds(viewModel);
        Assert.Equal(ids[0], viewModel.SelectedSegmentId);
        Assert.Equal("3 segments · 3 to record", viewModel.PlanSummary);
        Assert.Equal("Record or import Segment 1", viewModel.PlanCanvasHeading);
        Assert.Equal("Hello", viewModel.PlanCanvasMessage);

        Assert.True(viewModel.SetSegmentInclusion(ids[0], StudioSegmentInclusion.Skip));
        Pump();
        Assert.Equal(ids[0], viewModel.SelectedSegmentId);
        Assert.Equal("Record or import Segment 2", viewModel.PlanCanvasHeading);
        Assert.Equal("Demo", viewModel.PlanCanvasMessage);
        Assert.Contains("Segment skipped.", Announcements);

        Assert.True(viewModel.SetSegmentInclusion(ids[1], StudioSegmentInclusion.Exclude));
        Assert.True(viewModel.SetSegmentInclusion(ids[2], StudioSegmentInclusion.Skip));
        Pump();
        Assert.False(viewModel.HasPlanTarget);
        Assert.Equal("Nothing left to record", viewModel.PlanCanvasHeading);
        Assert.Equal("Every segment is skipped or excluded. Include one, or add another, to record it.", viewModel.PlanCanvasMessage);
        Assert.Equal("3 segments · nothing left to record", viewModel.PlanSummary);

        Assert.True(viewModel.SetSegmentInclusion(ids[1], StudioSegmentInclusion.Include));
        Pump();
        Assert.Equal("Record or import Segment 2", viewModel.PlanCanvasHeading);
        Assert.Contains("Segment included again, and still to record.", Announcements);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task AddingMovingAndRemovingSegments_KeepsAChoiceAndSaysWhatHappened()
    {
        var viewModel = await OpenAsync(Projects.CreatePlannedProject("", Plan("One", "Two"), "1.9.0").Id);
        var (one, two) = (SegmentIds(viewModel)[0], SegmentIds(viewModel)[1]);
        Assert.True(viewModel.SelectSegment(one));

        var added = viewModel.AddSegment();
        Pump();

        Assert.NotNull(added);
        Assert.Equal([one, added, two], SegmentIds(viewModel));
        Assert.Equal(added, viewModel.SelectedSegmentId);
        Assert.Equal(StudioPlanTemplate.UntitledSegment, viewModel.SelectedPlanSegment!.Title);
        Assert.Contains("Segment 2 added.", Announcements);

        Assert.True(viewModel.MoveSegmentBy(added, 5));
        Pump();
        Assert.Equal([one, two, added], SegmentIds(viewModel));
        Assert.Contains("Segment moved to position 3 of 3.", Announcements);
        Assert.False(viewModel.MoveSegmentBy(added, 1));

        Assert.True(viewModel.RemoveSegment(added));
        Pump();
        Assert.Equal([one, two], SegmentIds(viewModel));
        Assert.Equal(two, viewModel.SelectedSegmentId);
        Assert.Contains($"Removed “{StudioPlanTemplate.UntitledSegment}” from the plan.", Announcements);

        Assert.True(viewModel.RemoveSegment(one));
        Pump();
        Assert.Equal(two, viewModel.SelectedSegmentId);
        await CloseAsync(viewModel);
    }

    [Theory]
    [InlineData(false, StudioTakeOrigin.Recorded)]
    [InlineData(false, StudioTakeOrigin.Imported)]
    [InlineData(true, StudioTakeOrigin.Recorded)]
    [InlineData(true, StudioTakeOrigin.Imported)]
    public async Task TakingASegment_ReachesAcquisitionWithTheWholePlan_NotTheClipProjection(bool hasRecording, StudioTakeOrigin origin)
    {
        var id = hasRecording
            ? CreateProject(StudioTimelineEditing.ToTimelineProject)
            : Projects.CreatePlannedProject("", Plan("Intro"), "1.9.0").Id;
        var viewModel = await OpenAsync(id, enableTimelineImports: true);
        if (hasRecording) Assert.True(await viewModel.CreatePlanFromTimelineAsync(TestContext.Current.CancellationToken));
        var segmentId = Assert.IsType<string>(viewModel.AddSegment());
        viewModel.UpdateSegment(segmentId, details => details with { Title = "Demo Recording", Script = "Show the demo." });
        Pump();
        Assert.True(viewModel.CanAddClips);
        if (!hasRecording) Assert.Null(viewModel.Project?.Plan);
        else Assert.Single(viewModel.Manifest!.Timeline!.Clips);
        StudioSegmentRecordingRequest? requested = null;

        var outcome = await viewModel.LandTakeAsync((request, _) =>
        {
            requested = request;
            return Task.FromResult<IReadOnlyList<StudioTimelineImport>>(Array.Empty<StudioTimelineImport>());
        }, segmentId, origin, TestContext.Current.CancellationToken);

        Assert.NotNull(requested);
        Assert.Equal((segmentId, "Demo Recording", "Show the demo.", 2, 2),
            (requested.Segment.Id, requested.Segment.Title, requested.Segment.Script, requested.Number, requested.Count));
        Assert.Equal(StudioTimelineChangeFailure.Canceled, outcome.Failure);
        Assert.False(viewModel.IsAddingClips);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task TakingARemovedSegment_ReportsWhyWithoutOpeningThePicker()
    {
        var viewModel = await OpenAsync(Projects.CreatePlannedProject("", Plan("Intro"), "1.9.0").Id, enableTimelineImports: true);
        var outcome = await viewModel.LandTakeAsync((_, _) =>
            throw new InvalidOperationException("The picker must not open."), "missing", StudioTakeOrigin.Imported, TestContext.Current.CancellationToken);

        Assert.Equal("The segment is no longer in the plan.", outcome.Message);
        Assert.True(viewModel.HasError);
        Assert.False(viewModel.IsAddingClips);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task APlanWithNothingRecorded_OpensWithThePanelsPutAway_AndBringsThemBackWithItsFirstTake()
    {
        var viewModel = await OpenAsync(Projects.CreatePlannedProject("", Plan("Intro", "Demo"), "1.9.0").Id, enableTimelineImports: true);
        var toggled = 0;
        viewModel.TimelineToggled += (_, _) => toggled++;
        Assert.True(viewModel.IsPlanOnly);
        Assert.False(viewModel.IsTimelineExpanded);
        Assert.False(viewModel.IsInspectorExpanded);

        // Shown by hand and put away again, it still comes back with the first take.
        viewModel.ToggleInspector();
        Assert.True(viewModel.IsInspectorExpanded);
        viewModel.ToggleInspector();

        var folder = Path.Combine(Path.GetDirectoryName(VideosFolder)!, "Incoming");
        Directory.CreateDirectory(folder);
        var video = Path.Combine(folder, "Intro take.mp4");
        File.WriteAllText(video, "Intro take");
        var outcome = await viewModel.LandTakeAsync(
            (_, _) => Task.FromResult<IReadOnlyList<StudioTimelineImport>>([new(video)]),
            SegmentIds(viewModel)[0],
            StudioTakeOrigin.Recorded,
            TestContext.Current.CancellationToken);
        Pump();

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.False(viewModel.IsPlanOnly);
        Assert.True(viewModel.IsTimelineExpanded);
        Assert.True(viewModel.IsInspectorExpanded);
        Assert.Equal(0, toggled);

        // Back to nothing recorded, they stay as they are.
        viewModel.Undo();
        Pump();
        Assert.True(viewModel.IsPlanOnly);
        Assert.True(viewModel.IsTimelineExpanded);
        Assert.True(viewModel.IsInspectorExpanded);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task NarrowPanes_RespectFocusAndRememberExplicitChoices_WithoutEditingTheProject()
    {
        var model = await OpenAsync(CreateProject());
        Assert.True(await model.CreatePlanFromTimelineAsync(TestContext.Current.CancellationToken));
        model.ShowInspectorPanel(StudioInspectorPanel.Audio);
        model.ScrubProject(2);
        var before = StudioProjectJson.WriteProject(model.Manifest!);
        var clip = model.SelectedClipId;

        model.SetNarrowPanes(true, focusInPlan: true);
        Assert.True(model.IsPlanExpanded);
        Assert.False(model.IsInspectorExpanded);
        model.ShowInspectorPanel(StudioInspectorPanel.Audio);
        Assert.False(model.IsPlanExpanded);
        Assert.True(model.IsInspectorExpanded);

        model.ShowBothPanes = true;
        model.SetNarrowPanes(false);
        model.SetNarrowPanes(true);
        Assert.True(model.IsPlanExpanded && model.IsInspectorExpanded);
        model.ToggleInspector();
        model.SetNarrowPanes(false);
        Assert.False(model.ShowBothPanes);
        Assert.False(model.IsInspectorExpanded);
        Assert.True(model.IsPlanExpanded);
        Assert.Equal(StudioInspectorPanel.Audio, model.InspectorPanel);
        Assert.Equal(clip, model.SelectedClipId);
        Assert.Equal(2, model.ProjectPlayhead, 5);
        Assert.Equal(before, StudioProjectJson.WriteProject(model.Manifest!));
        await CloseAsync(model);
    }

    [Fact]
    public async Task SelectingAnAnnotationInThePreview_DoesNotSwapPanesUntilRelease()
    {
        var model = await OpenAsync(CreateProject());
        Assert.True(await model.CreatePlanFromTimelineAsync(TestContext.Current.CancellationToken));
        model.AddArrowAtPlayhead();
        model.SetNarrowPanes(true);
        model.IsPlanExpanded = true;
        model.SetPreviewPressed(true);
        Assert.NotNull(model.BeginAnnotationDrag(0));
        Assert.True(model.IsPlanExpanded);
        Assert.False(model.IsInspectorExpanded);
        model.SetPreviewPressed(false);
        Assert.False(model.IsPlanExpanded);
        Assert.True(model.IsInspectorExpanded);
        Assert.Equal(StudioInspectorPanel.Annotate, model.InspectorPanel);
        await CloseAsync(model);
    }

    [Fact]
    public async Task UpdatingASegment_TidiesWhatWasTyped_AndChangesNothingWhenNothingChanged()
    {
        var viewModel = await OpenAsync(Projects.CreatePlannedProject("", Plan("One"), "1.9.0").Id);
        var one = SegmentIds(viewModel)[0];

        Assert.True(viewModel.UpdateSegment(one, details => details with { Title = "  Intro  ", Notes = "  ", Script = "Say hi." }));
        Pump();

        var segment = viewModel.Plan!.Segments[0];
        Assert.Equal(("Intro", null, "Say hi."), (segment.Title, segment.Notes, segment.Script));
        Assert.Equal("Intro", viewModel.PlanSegments[0].Title);
        Assert.False(viewModel.UpdateSegment(one, details => details with { Title = "Intro ", Notes = "" }));
        Assert.False(viewModel.UpdateSegment("segment-missing", details => details with { Title = "Elsewhere" }));
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task EditingAWindowSegmentPreservesItsLegacyHints()
    {
        var template = new StudioPlanTemplate
        {
            Name = "Plan",
            Segments = new[]
            {
                new StudioPlanTemplateSegment
                {
                    Title = "Demo",
                    Capture = new StudioPlanCapture
                    {
                        Mode = StudioCaptureMode.Window,
                        Window = new StudioPlanWindow { AppName = "Editor", TitleContains = "Demo" },
                    },
                },
            },
        };
        var id = Projects.CreatePlannedProject("", template, "1.9.0").Id;
        var viewModel = await OpenAsync(id);
        var segmentId = SegmentIds(viewModel)[0];

        Assert.True(viewModel.UpdateSegment(segmentId, details => details with { Title = "Updated demo" }));
        Pump();
        await CloseAsync(viewModel);

        var segment = Assert.Single(Projects.Load(id).Plan!.Segments);
        Assert.Equal("Updated demo", segment.Title);
        Assert.Equal(StudioCaptureMode.Window, segment.Capture!.Mode);
        Assert.Equal(("Editor", "Demo"), (segment.Capture.Window!.AppName, segment.Capture.Window.TitleContains));
    }

    [Fact]
    public async Task TextTypedInThePane_IsPutInBeforeTheNextEdit_WithoutComingBackRound()
    {
        var viewModel = await OpenAsync(Projects.CreatePlannedProject("", Plan("One"), "1.9.0").Id);
        var one = SegmentIds(viewModel)[0];
        Assert.True(viewModel.SelectSegment(one));
        var commits = 0;
        viewModel.PlanTextCommitter = () =>
        {
            commits++;
            _ = viewModel.UpdateSegment(one, details => details with { Title = "Typed" });
        };

        var added = viewModel.AddSegment();
        Pump();

        Assert.Equal(1, commits);
        Assert.Equal(["Typed", StudioPlanTemplate.UntitledSegment], viewModel.PlanSegments.Select(item => item.Title));
        Assert.Equal(added, viewModel.SelectedSegmentId);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task ChapterReviewCommitsPendingTitleJumpsAndKeepsTheDraftOnCopyFailure()
    {
        var viewModel = await OpenAsync(CreateProject(StudioTimelineEditing.ToTimelineProject), enableTimelineImports: true);
        Assert.True(await viewModel.CreatePlanFromTimelineAsync(TestContext.Current.CancellationToken));
        var first = Assert.Single(viewModel.PlanSegments);
        viewModel.PlanTextCommitter = () =>
        {
            viewModel.PlanTextCommitter = null;
            Assert.True(viewModel.UpdateSegment(first.Id, details => details with { Title = "Pending title", Notes = "Do not copy" }));
        };
        viewModel.BeginChapterReview();
        var review = Assert.IsType<StudioPlanChapters>(viewModel.ChapterReview);
        var chapter = Assert.Single(review.Rows);
        Assert.Equal("Pending title", chapter.SuggestedTitle);

        viewModel.ScrubProject(2);
        Assert.Same(review, viewModel.ChapterReview);
        Assert.True(viewModel.JumpToChapter(review, chapter));
        Assert.Equal(0d, Preview.Position);

        var rows = new[] { (chapter, "Public title", true) };
        string? copied = null;
        var failed = await viewModel.CopyChaptersAsync(review, rows, (text, current) =>
        {
            current();
            copied = text;
            throw new System.Runtime.InteropServices.COMException();
        });
        Assert.Equal("Could not copy chapters. Your draft is still here.", failed);
        Assert.Equal("00:00 Public title", copied);
        Assert.Same(review, viewModel.ChapterReview);
        Assert.Equal("Pending title", Assert.Single(viewModel.PlanSegments).Title);

        var stale = await viewModel.CopyChaptersAsync(review, rows, (_, current) =>
        {
            viewModel.Undo();
            current();
            throw new InvalidOperationException("The old cut must not reach the clipboard.");
        });
        Assert.Contains("changed", stale);
        Assert.NotSame(review, viewModel.ChapterReview);
        Assert.Equal("Recording", Assert.Single(viewModel.PlanSegments).Title);
        viewModel.Redo();
        Assert.Equal("Pending title", Assert.Single(viewModel.ChapterReview!.Rows).SuggestedTitle);
        viewModel.EndChapterReview();
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task JumpToIncomingChapterSelectsItsClipAtTheExactDissolveStart()
    {
        var id = Projects.CreatePlannedProject("", Plan("Intro", "Demo"), "1.9.0").Id;
        var viewModel = await OpenAsync(id, enableTimelineImports: true);
        Directory.CreateDirectory(VideosFolder);
        foreach (var segment in viewModel.PlanSegments)
        {
            var path = Path.Combine(VideosFolder, $"{segment.Title}.mp4");
            File.WriteAllText(path, "video");
            var landed = await viewModel.LandTakeAsync((_, _) =>
                Task.FromResult<IReadOnlyList<StudioTimelineImport>>([new(path)]),
                segment.Id, StudioTakeOrigin.Imported, TestContext.Current.CancellationToken);
            Assert.True(landed.Succeeded, landed.Message);
        }
        Pump();

        var lane = viewModel.Manifest!.Timeline!.Clips;
        Assert.True(viewModel.SetClipTransition(lane[1].Id, StudioClipTransition.CrossDissolve));
        viewModel.BeginChapterReview();
        var review = Assert.IsType<StudioPlanChapters>(viewModel.ChapterReview);
        var incoming = review.Rows[1];
        Assert.Equal(5.5, incoming.Start);
        Assert.True(viewModel.SelectClip(lane[0].Id));
        viewModel.ScrubProject(5.6);
        Assert.Equal(lane[0].Id, viewModel.SelectedClipId);
        Assert.True(viewModel.JumpToChapter(review, incoming));
        Assert.Equal(lane[1].Id, viewModel.SelectedClipId);
        Assert.Equal(5.5, viewModel.ProjectPlayhead);
        Assert.Equal(5.5, Preview.Position);
        viewModel.ScrubProject(6);
        Assert.True(viewModel.JumpToChapter(review, incoming));
        Assert.Equal(5.5, Preview.Position);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task Templates_AddTheirSegmentsAfterTheChoice_SaveAsTheUsersOwn_AndBuiltInsStay()
    {
        Directory.CreateDirectory(BuiltInFolder);
        File.WriteAllText(
            Path.Combine(BuiltInFolder, "tutorial" + StudioPlanTemplate.FileExtension),
            """{ "format": "tinyclips-plan-template", "version": 1, "name": "Tutorial", "segments": [ { "title": "Intro" }, { "title": "Steps" }, { "title": "Wrap" } ] }""");
        var viewModel = await OpenAsync(Projects.CreatePlannedProject("", Plan("One", "Two"), "1.9.0").Id);
        viewModel.Templates = new StudioPlanTemplateStore(BuiltInFolder, Path.Combine(TemplatesDirectory, "Local"));
        await viewModel.RefreshPlanTemplatesAsync();
        Assert.Equal(["builtin:tutorial"], viewModel.PlanTemplates.Select(info => info.Id));
        Assert.True((await viewModel.SetTemplateHiddenAsync("builtin:tutorial", true)).Succeeded);
        Assert.True(Assert.Single(viewModel.PlanTemplates).IsHidden);
        Assert.True((await viewModel.SetTemplateHiddenAsync("builtin:tutorial", false)).Succeeded);
        Assert.False(Assert.Single(viewModel.PlanTemplates).IsHidden);
        Assert.True(viewModel.SelectSegment(SegmentIds(viewModel)[0]));

        var applied = await viewModel.ApplyTemplateAsync("builtin:tutorial");
        Pump();

        Assert.True(applied.Succeeded, applied.Message);
        Assert.Equal("Added 3 segments from “Tutorial”.", applied.Message);
        Assert.Equal(["One", "Intro", "Steps", "Wrap", "Two"], viewModel.PlanSegments.Select(item => item.Title));
        Assert.Equal(viewModel.PlanSegments[1].Id, viewModel.SelectedSegmentId);

        var saved = await viewModel.SaveAsTemplateAsync(" Launch ", null, replace: false);
        Assert.True(saved.Succeeded, saved.Message);
        Assert.False(StudioPlanTemplateStore.IsBuiltIn(saved.TemplateId!));
        Assert.Equal(["builtin:tutorial", saved.TemplateId], viewModel.PlanTemplates.Select(info => info.Id));
        Assert.Equal(5, viewModel.Templates.Get(saved.TemplateId!).Template.Segments.Count);

        var again = await viewModel.SaveAsTemplateAsync("Launch", "Again", replace: false);
        Assert.Equal(StudioPlanTemplateOutcomeKind.Exists, again.Kind);
        Assert.Equal(saved.TemplateId, again.TemplateId);
        var replaced = await viewModel.SaveAsTemplateAsync("Launch", "Again", replace: true);
        Assert.True(replaced.Succeeded, replaced.Message);
        Assert.Equal("Again", viewModel.Templates.Get(saved.TemplateId!).Template.Description);

        var refused = await viewModel.DeleteTemplateAsync("builtin:tutorial");
        Assert.Equal(StudioPlanTemplateOutcomeKind.Failed, refused.Kind);
        Assert.Equal("Built-in templates can't be deleted.", refused.Message);
        var deleted = await viewModel.DeleteTemplateAsync(saved.TemplateId!);
        Assert.True(deleted.Succeeded, deleted.Message);
        Assert.Equal(["builtin:tutorial"], viewModel.PlanTemplates.Select(info => info.Id));
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task WithoutTemplates_TemplateActionsSaySo()
    {
        var viewModel = await OpenAsync(Projects.CreatePlannedProject("", Plan("One"), "1.9.0").Id);

        var applied = await viewModel.ApplyTemplateAsync("builtin:tutorial");

        Assert.Equal(StudioPlanTemplateOutcomeKind.Failed, applied.Kind);
        Assert.Equal("Templates aren't available.", applied.Message);
        Assert.Single(viewModel.PlanSegments);
        await CloseAsync(viewModel);
    }
}
