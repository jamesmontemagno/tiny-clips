using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>The edits a plan makes to a project (studio-project-format.md section 17.5), without an editor.</summary>
public sealed class StudioPlanEditingTests
{
    private static readonly string PlanFixtures = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan");
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 9, 0, 0, TimeSpan.Zero);

    private static StudioProject Fixture(string name) =>
        StudioProjectJson.ReadProject(File.ReadAllText(Path.Combine(PlanFixtures, name)));

    // The intro segment is on the timeline with take 2 active, take 1 kept; demo is excluded and wrap not recorded.
    private static StudioProject Stash() => Fixture("planned-with-stash.json");

    private static StudioProject WithIntroSplit() =>
        StudioPlanReconciler.Reconcile(Stash() with
        {
            Timeline = StudioTimelineEditing.Split(Stash().Timeline!, "intro-2-clip", 3)!,
        });

    private static string?[] SegmentsOnTimeline(StudioProject project) =>
        [.. project.Timeline!.Clips.Select(clip => clip.SegmentId)];

    private static StudioPlanSegment Segment(StudioProject project, string id) =>
        project.Plan!.Segments.Single(segment => segment.Id == id);

    // A recording copied into the project that no take uses yet.
    private static (StudioProject Project, StudioTimelineClip Clip) WithNewRecording(StudioProject project, string id)
    {
        var template = Stash().MediaSources![1];
        var source = template with
        {
            Id = id + "-source",
            Sources = template.Sources with
            {
                Screen = template.Sources.Screen with { File = id + "-screen.mp4" },
                Camera = template.Sources.Camera! with { File = id + "-camera.mp4" },
                Events = id + "-events.json",
            },
        };
        var clip = Stash().Timeline!.Clips[0] with { Id = id + "-clip", SourceId = source.Id, Name = id, SegmentId = null, TakeId = null };
        return (project with { MediaSources = [.. project.MediaSources ?? [], source] }, clip);
    }

    [Fact]
    public void CreatePlan_MakesARecordedSegmentOfEachRunFromOneRecording()
    {
        var stash = Stash();
        var intro = stash.Timeline!.Clips[0] with { SegmentId = null, TakeId = null };
        var demo = stash.Plan!.Segments[1].Takes[0].Clips![0] with { SegmentId = null, TakeId = null };
        var unplanned = stash with { Plan = null, Timeline = new StudioTimeline { Clips = [intro, intro with { Id = "intro-b" }, demo] } };

        var planned = StudioPlanEditing.CreatePlan(unplanned);

        Assert.Equal(["segment-intro-2-clip", "segment-demo-clip"], planned.Plan!.Segments.Select(segment => segment.Id));
        Assert.Equal(["Intro", "demo.mp4"], planned.Plan.Segments.Select(segment => segment.Title));
        Assert.All(planned.Plan.Segments, segment => Assert.Equal(StudioSegmentStatus.Recorded, segment.Status));
        Assert.Equal([StudioTakeOrigin.Recorded, StudioTakeOrigin.Imported], planned.Plan.Segments.Select(segment => segment.Takes[0].Origin));
        Assert.Equal(["segment-intro-2-clip", "segment-intro-2-clip", "segment-demo-clip"], SegmentsOnTimeline(planned));
        Assert.Throws<StudioProjectInvalidException>(() => StudioPlanEditing.CreatePlan(planned));
    }

    [Fact]
    public void AddSegments_GoWhereTheyAreAsked_UpToFifty()
    {
        var project = Fixture("plan-only.json");

        var added = StudioPlanEditing.AddSegments(project, [new() { Title = "A" }, new() { Title = "B" }], 1, out var ids);

        Assert.Equal(["context", ids[0], ids[1], "steps", "expected"], added.Plan!.Segments.Select(segment => segment.Id));
        Assert.All(added.Plan.Segments, segment => Assert.Equal(StudioSegmentStatus.NotRecorded, segment.Status));
        var full = StudioPlanEditing.AddSegments(project, Enumerable.Repeat(new StudioSegmentDetails(), 47).ToArray(), null, out _);
        Assert.Equal(StudioPlanTemplate.MaxSegments, full.Plan!.Segments.Length);
        Assert.Throws<StudioProjectInvalidException>(() => StudioPlanEditing.AddSegment(full, new(), null, out _));
        Assert.Throws<StudioProjectInvalidException>(() => StudioPlanEditing.AddSegment(
            project, new() { Title = new string('x', StudioPlanTemplate.MaxTitleLength + 1) }, null, out _));
    }

    [Fact]
    public void ApplyTemplate_AddsItsSegmentsInOrderWithNewIds()
    {
        var template = new StudioPlanTemplate
        {
            Name = "Walkthrough",
            Segments = [new() { Title = "One", Script = "Say one." }, new() { Title = "Two", Layout = StudioLayout.Camera }],
        };

        var applied = StudioPlanEditing.ApplyTemplate(Fixture("plan-only.json"), template, 0, out var ids);
        var again = StudioPlanEditing.ApplyTemplate(applied, template, null, out var moreIds);

        Assert.Equal(["One", "Two", "Context", "Steps to reproduce", "Expected vs. actual"], applied.Plan!.Segments.Select(segment => segment.Title));
        Assert.Equal("Say one.", Segment(applied, ids[0]).Script);
        Assert.Equal(StudioLayout.Camera, Segment(applied, ids[1]).Layout);
        Assert.Equal(7, again.Plan!.Segments.Length);
        Assert.Empty(ids.Intersect(moreIds));
    }

    [Fact]
    public void UpdateSegment_ChangesOnlyWhatIsPlanned()
    {
        var stash = Stash();
        var intro = Segment(stash, "intro");

        var updated = StudioPlanEditing.UpdateSegment(stash, "intro", StudioSegmentDetails.From(intro) with { Title = "Opening", Script = "New words." });

        var after = Segment(updated, "intro");
        Assert.Equal(("Opening", "New words."), (after.Title, after.Script));
        Assert.Equal(StudioSegmentStatus.Recorded, after.Status);
        Assert.Equal(StudioProjectJson.WriteProject(stash), StudioProjectJson.WriteProject(
            StudioPlanEditing.UpdateSegment(updated, "intro", StudioSegmentDetails.From(intro))));
        Assert.Same(stash, StudioPlanEditing.UpdateSegment(stash, "intro", StudioSegmentDetails.From(intro)));
        Assert.Throws<StudioProjectInvalidException>(() => StudioPlanEditing.UpdateSegment(stash, "missing", new()));
    }

    [Fact]
    public void MoveSegment_TakesItsClipsAlong()
    {
        var both = StudioPlanEditing.SetSegmentInclusion(WithIntroSplit(), "demo", StudioSegmentInclusion.Include);
        Assert.Equal(["intro", "intro", "demo"], SegmentsOnTimeline(both));

        var moved = StudioPlanEditing.MoveSegment(both, "demo", 0);

        Assert.Equal(["demo", "intro", "wrap"], moved.Plan!.Segments.Select(segment => segment.Id));
        Assert.Equal(["demo", "intro", "intro"], SegmentsOnTimeline(moved));
        Assert.Equal(["demo", "intro", "wrap"], StudioPlanEditing.MoveSegment(moved, "wrap", 99).Plan!.Segments.Select(segment => segment.Id));
        Assert.Same(moved, StudioPlanEditing.MoveSegment(moved, "demo", -4));
    }

    [Fact]
    public void RemoveSegment_TakesItsClipsOffAndKeepsItsRecordings()
    {
        var removed = StudioPlanEditing.RemoveSegment(Stash(), "intro");

        Assert.Equal(["demo", "wrap"], removed.Plan!.Segments.Select(segment => segment.Id));
        Assert.Empty(removed.Timeline!.Clips);
        Assert.Equal(Stash().MediaSources!.Select(source => source.Id), removed.MediaSources!.Select(source => source.Id));
    }

    [Fact]
    public void SkippingASegmentKeepsItsTake_AndIncludingItPutsItBack()
    {
        var stash = Stash();

        var skipped = StudioPlanEditing.SetSegmentInclusion(stash, "intro", StudioSegmentInclusion.Skip);

        var intro = Segment(skipped, "intro");
        Assert.Equal(StudioSegmentStatus.Skipped, intro.Status);
        Assert.Empty(skipped.Timeline!.Clips);
        Assert.Equal(["intro-2-clip"], intro.Takes.Single(take => take.Id == "take-intro-2").Clips!.Select(clip => clip.Id));
        Assert.Same(skipped, StudioPlanEditing.SetSegmentInclusion(skipped, "intro", StudioSegmentInclusion.Skip));

        var included = StudioPlanEditing.SetSegmentInclusion(skipped, "intro", StudioSegmentInclusion.Include);

        Assert.Equal(StudioProjectJson.WriteProject(stash), StudioProjectJson.WriteProject(included));
        var unrecorded = StudioPlanEditing.SetSegmentInclusion(
            StudioPlanEditing.SetSegmentInclusion(stash, "wrap", StudioSegmentInclusion.Exclude), "wrap", StudioSegmentInclusion.Include);
        Assert.Equal(StudioSegmentStatus.NotRecorded, Segment(unrecorded, "wrap").Status);
    }

    [Fact]
    public void SelectTake_SwapsTheTakeOnTheTimeline()
    {
        var stash = Stash();

        var first = StudioPlanEditing.SelectTake(stash, "intro", "take-intro-1");

        var clip = Assert.Single(first.Timeline!.Clips);
        Assert.Equal(("intro-1-clip", "take-intro-1", 0.5), (clip.Id, clip.TakeId, clip.Edits.TrimStart));
        var intro = Segment(first, "intro");
        Assert.Equal("take-intro-1", intro.ActiveTakeId);
        Assert.Equal(["intro-2-clip"], intro.Takes.Single(take => take.Id == "take-intro-2").Clips!.Select(item => item.Id));
        Assert.Equal(StudioProjectJson.WriteProject(stash), StudioProjectJson.WriteProject(StudioPlanEditing.SelectTake(first, "intro", "take-intro-2")));
        Assert.Throws<StudioProjectInvalidException>(() => StudioPlanEditing.SelectTake(stash, "intro", "take-missing"));
        Assert.Equal("take-demo-1", Segment(StudioPlanEditing.SelectTake(stash, "demo", "take-demo-1"), "demo").ActiveTakeId);
    }

    [Fact]
    public void DeleteTake_OfThePlayingTake_PutsTheNextNewestOnTheTimelineAndDropsItsRecording()
    {
        var deleted = StudioPlanEditing.DeleteTake(Stash(), "intro", "take-intro-2", out var removed);

        Assert.Equal(["intro-2-source"], removed);
        Assert.Equal(["intro-1-source", "demo-source"], deleted.MediaSources!.Select(source => source.Id));
        var clip = Assert.Single(deleted.Timeline!.Clips);
        Assert.Equal(("intro-1-clip", "take-intro-1"), (clip.Id, clip.TakeId));
        var intro = Segment(deleted, "intro");
        Assert.Equal((StudioSegmentStatus.Recorded, "take-intro-1"), (intro.Status, intro.ActiveTakeId));
        Assert.Equal("intro-1-screen.mp4", deleted.Sources.Screen.File);
    }

    [Fact]
    public void DeleteTake_OfTheRecordingThatAnchorsTheProject_MovesTheAnchor()
    {
        var deleted = StudioPlanEditing.DeleteTake(Stash(), "intro", "take-intro-1", out var removed);

        Assert.Equal(["intro-1-source"], removed);
        Assert.Equal(["intro-2-clip"], deleted.Timeline!.Clips.Select(clip => clip.Id));
        Assert.Equal("intro-2-screen.mp4", deleted.Sources.Screen.File);
        Assert.Equal("intro-2-camera.mp4", deleted.Sources.Camera!.File);
    }

    [Fact]
    public void DeleteTake_OfTheOnlyTake_LeavesAPlanWithNothingRecorded()
    {
        var (project, clip) = WithNewRecording(Fixture("plan-only.json"), "context");
        var landed = StudioPlanEditing.LandTake(project, "context", [clip], StudioTakeOrigin.Imported, Now, out var takeId);
        landed = landed with { Sources = landed.MediaSources![0].Sources };

        var deleted = StudioPlanEditing.DeleteTake(landed, "context", takeId, out var removed);

        Assert.Equal(["context-source"], removed);
        Assert.Empty(deleted.MediaSources!);
        Assert.Empty(deleted.Timeline!.Clips);
        Assert.Equal((StudioSegmentStatus.NotRecorded, (string?)null), (Segment(deleted, "context").Status, Segment(deleted, "context").ActiveTakeId));
        Assert.True(StudioEditorModel.IsPlanOnlyProject(deleted));
        Assert.True(StudioProjectMedia.HasNoRootRecording(deleted));
        Assert.Equal(["poster.jpg"], StudioProjectDestination.OwnedFiles(deleted));
    }

    [Fact]
    public void LandTake_MakesANewActiveTake_AndKeepsTheOneBefore()
    {
        var (project, clip) = WithNewRecording(Stash(), "retake");

        var landed = StudioPlanEditing.LandTake(project, "intro", [clip], StudioTakeOrigin.Recorded, Now, out var takeId);

        var intro = Segment(landed, "intro");
        Assert.Equal(["take-intro-1", "take-intro-2", takeId], intro.Takes.Select(take => take.Id));
        var take = intro.Takes[^1];
        Assert.Equal(("Take 3", StudioTakeOrigin.Recorded, Now), (take.Name, take.Origin, take.CreatedAt));
        Assert.Equal(["retake-source"], take.SourceIds);
        Assert.Equal(takeId, intro.ActiveTakeId);
        var onTimeline = Assert.Single(landed.Timeline!.Clips);
        Assert.Equal(("retake-clip", "Intro", "intro", takeId), (onTimeline.Id, onTimeline.Name, onTimeline.SegmentId, onTimeline.TakeId));
        Assert.Equal(["intro-2-clip"], intro.Takes[1].Clips!.Select(item => item.Id));

        var wrap = StudioPlanEditing.LandTake(project, "wrap", [clip], StudioTakeOrigin.Imported, Now, out _);
        Assert.Equal(["intro", "wrap"], SegmentsOnTimeline(wrap));
        Assert.Equal(StudioSegmentStatus.Recorded, Segment(wrap, "wrap").Status);
        Assert.Throws<StudioProjectInvalidException>(() =>
            StudioPlanEditing.LandTake(Stash(), "intro", [clip], StudioTakeOrigin.Recorded, Now, out _));
    }

    [Fact]
    public void PlaceImports_GivesEachImportASegment_AtTheEdgeOfARun()
    {
        var (project, clip) = WithNewRecording(WithIntroSplit(), "extra");
        var planned = project with { Timeline = project.Timeline! with { Clips = [.. project.Timeline.Clips] } };

        var after = StudioPlanEditing.PlaceImports(planned, [clip], 1, Now);
        var before = StudioPlanEditing.PlaceImports(planned, [clip], 0, Now);

        var added = after.Plan!.Segments[^1];
        Assert.Equal(["intro", "intro", added.Id], SegmentsOnTimeline(after));
        Assert.Equal(("extra", StudioSegmentStatus.Recorded, StudioTakeOrigin.Recorded), (added.Title, added.Status, added.Takes[0].Origin));
        Assert.Equal(before.Plan!.Segments[0].Id, SegmentsOnTimeline(before)[0]);
        Assert.Equal("intro", before.Plan.Segments[1].Id);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(99, 3)]
    public void AnInsertionIndexInsideARunMovesToItsEnd(int index, int expected)
    {
        StudioTimelineClip[] clips =
        [
            new() { Id = "a", SourceId = "s", SegmentId = "one" },
            new() { Id = "b", SourceId = "s", SegmentId = "one" },
            new() { Id = "c", SourceId = "s", SegmentId = "two" },
        ];

        Assert.Equal(expected, StudioPlanEditing.SnapInsertionIndex(clips, index));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(4, 2)]
    [InlineData(5, 2)]
    public void AProjectTimeInsideARunGoesToItsNearerEdge(double time, int expected)
    {
        Assert.Equal(expected, StudioPlanEditing.InsertionIndexAtProjectTime(WithIntroSplit(), time));
    }

    [Fact]
    public void InAPlan_RemovingTheLastClipLeavesNothingRecorded()
    {
        var model = new StudioEditorModel(Stash());

        Assert.True(model.RemoveClip("intro-2-clip"));

        Assert.True(model.IsPlanOnly);
        Assert.Empty(model.Manifest.Timeline!.Clips);
        Assert.Equal(StudioSegmentStatus.NotRecorded, model.GetSegment("intro")!.Status);
        Assert.Null(model.SelectedClipId);
        model.Undo();
        Assert.False(model.IsPlanOnly);
        Assert.Equal("intro", model.SelectedSegmentId);
    }

    [Fact]
    public void InAPlan_AClipMovesOnlyInsideItsSegment()
    {
        var model = new StudioEditorModel(StudioPlanEditing.SetSegmentInclusion(WithIntroSplit(), "demo", StudioSegmentInclusion.Include));
        var second = model.Manifest.Timeline!.Clips[1].Id;

        Assert.False(model.MoveClip("demo-clip", 0));
        Assert.True(model.MoveClip(second, 0));

        Assert.Equal(second, model.Manifest.Timeline!.Clips[0].Id);
        Assert.Equal(["intro", "intro", "demo"], SegmentsOnTimeline(model.Manifest));
        Assert.True(model.MoveClip(second, 2));
        Assert.Equal(second, model.Manifest.Timeline!.Clips[1].Id);
    }

    [Fact]
    public void PlanEditsInTheModelAreOneUndoStepEach()
    {
        var model = new StudioEditorModel(Stash());

        var ids = model.AddSegments([new() { Title = "Outro" }]);
        Assert.True(model.MoveSegment("wrap", 0));
        Assert.True(model.SelectTake("intro", "take-intro-1"));

        Assert.Equal(["wrap", "intro", "demo", ids[0]], model.Plan!.Segments.Select(segment => segment.Id));
        model.Undo();
        Assert.Equal("take-intro-2", model.GetSegment("intro")!.ActiveTakeId);
        model.Undo();
        model.Undo();
        Assert.Equal(StudioProjectJson.WriteProject(Stash()), StudioProjectJson.WriteProject(model.Manifest));
        Assert.False(model.CanUndo);
    }
}
