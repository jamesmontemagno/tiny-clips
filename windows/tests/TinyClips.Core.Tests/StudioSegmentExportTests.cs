using System.Text.Json;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioSegmentExportTests
{
    private static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "plan", "segment-export.json");

    public static TheoryData<string> Steps() => ["intro", "step", "outro"];

    [Theory]
    [MemberData(nameof(Steps))]
    public void StepRendersOnlyItsOwnRunOnItsOwnClock(string segmentId)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Fixture));
        var project = StudioProjectJson.ReadProject(document.RootElement.GetProperty("project").GetRawText());
        var expected = document.RootElement.GetProperty("expected").GetProperty(segmentId);
        var all = project.Timeline!.AudioClips!.Select(clip => clip.Id);

        var step = StudioSegmentExport.Build(project, segmentId, all);
        var lane = step.Project.Timeline!;
        var map = StudioTimelineProjection.Map(step.Project);

        Assert.Equal(Strings(expected, "clips"), lane.Clips.Select(clip => clip.Id));
        Assert.Equal(Strings(expected, "transitions"), lane.Clips.Select(clip => Transition(clip.TransitionIn)));
        Assert.Equal(expected.GetProperty("origin").GetDouble(), step.Origin, 9);
        Assert.Equal(expected.GetProperty("duration").GetDouble(), step.Duration, 9);
        Assert.Equal(step.Duration, map.Duration, 9);
        Assert.Equal(Numbers(expected, "clipStarts"), map.Clips.Select(clip => Math.Round(clip.ProjectStart, 9)));
        Assert.Equal(Strings(expected, "mediaSources"), step.Project.MediaSources!.Select(source => source.Id));
        Assert.Equal(Strings(expected, "overlapping"), step.OverlappingNarration.Select(clip => clip.Id));

        var narration = expected.GetProperty("narration").EnumerateArray().ToArray();
        Assert.Equal(narration.Length, lane.AudioClips!.Length);
        foreach (var (want, clip) in narration.Zip(lane.AudioClips))
        {
            Assert.Equal(want.GetProperty("id").GetString(), clip.Id);
            Assert.Equal(want.GetProperty("projectStart").GetDouble(), clip.ProjectStart, 9);
            Assert.Equal(want.GetProperty("sourceStart").GetDouble(), clip.SourceStart, 9);
            Assert.Equal(want.GetProperty("sourceEnd").GetDouble(), clip.SourceEnd, 9);
        }
        Assert.Equal(["voice"], lane.AudioSources!.Select(source => source.Id));

        var cues = expected.GetProperty("cues").EnumerateArray().ToArray();
        var sliced = lane.FinishedCaptions!.Cues;
        Assert.Equal(cues.Length, sliced.Length);
        foreach (var (want, cue) in cues.Zip(sliced))
        {
            Assert.Equal(want.GetProperty("id").GetString(), cue.Id);
            Assert.Equal(want.GetProperty("start").GetDouble(), cue.Start, 9);
            Assert.Equal(want.GetProperty("end").GetDouble(), cue.End, 9);
            Assert.Equal(want.GetProperty("text").GetString(), cue.Text);
            Assert.Equal(
                want.GetProperty("words").EnumerateArray().Select(word =>
                    (word.GetProperty("start").GetDouble(), word.GetProperty("end").GetDouble(), word.GetProperty("text").GetString())),
                cue.Words.Select(word => (Math.Round(word.Start, 9), Math.Round(word.End, 9), (string?)word.Text)));
        }

        var mix = StudioFinishedCaptionTrack.Fingerprint(step.Project);
        Assert.Equal(expected.GetProperty("mix").GetString(), mix);
    }

    [Fact]
    public void StepLeavesOutPrivatePlanContentAndNarrationUnlessChosen()
    {
        var project = Project();
        var step = StudioSegmentExport.Build(project, "step", []);

        Assert.Null(step.Project.Plan);
        Assert.Empty(step.Project.Exports);
        Assert.Empty(step.Project.Timeline!.AudioClips!);
        Assert.Empty(step.Project.Timeline.AudioSources!);
        Assert.DoesNotContain(step.Project.MediaSources!, source => source.ExtensionData.ContainsKey(StudioSegmentExport.TakeProjectIdKey));
        var json = StudioProjectJson.WriteProject(step.Project);
        Assert.DoesNotContain("Click the gear", json, StringComparison.Ordinal);
        Assert.DoesNotContain("old-clip", json, StringComparison.Ordinal);
        Assert.DoesNotContain("old-source", json, StringComparison.Ordinal);
        Assert.Equal(4, project.Timeline!.Clips.Length);
    }

    [Fact]
    public void OnlyAnIncludedRecordedRunIsEligible()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Fixture));
        var project = StudioProjectJson.ReadProject(document.RootElement.GetProperty("project").GetRawText());
        foreach (var id in document.RootElement.GetProperty("ineligible").EnumerateArray())
        {
            Assert.False(StudioSegmentExport.CanExport(project, id.GetString()!));
        }
        var excluded = StudioPlanEditing.SetSegmentInclusion(project, "step", StudioSegmentInclusion.Exclude);
        Assert.False(StudioSegmentExport.CanExport(excluded, "step"));
        Assert.True(StudioSegmentExport.CanExport(excluded, "outro"));
        Assert.Throws<StudioProjectInvalidException>(() => StudioSegmentExport.Build(excluded, "step", []));
    }

    [Fact]
    public void FinishedCaptionsNeedAReviewOfTheStepMix()
    {
        var project = Project();
        var step = StudioSegmentExport.Build(project, "step", ["n2"]).Project;
        Assert.True(StudioFinishedCaptionTrack.WouldDrawStale(step));

        var mix = StudioFinishedCaptionTrack.Fingerprint(step);
        var reviewed = StudioSegmentExport.MarkReviewed(step, mix);
        Assert.False(StudioFinishedCaptionTrack.WouldDrawStale(reviewed));
        Assert.Equal(project.Timeline!.FinishedCaptions!.ReviewedMix, Project().Timeline!.FinishedCaptions!.ReviewedMix);

        var withBridge = StudioSegmentExport.Build(project, "step", ["n1", "n2"]).Project;
        Assert.NotEqual(mix, StudioFinishedCaptionTrack.Fingerprint(withBridge));
        Assert.Throws<StudioProjectInvalidException>(() => StudioSegmentExport.MarkReviewed(withBridge, mix));
        Assert.False(StudioFinishedCaptionTrack.WouldDrawStale(StudioFinishedCaptionTrack.OmitForMovie(step)));
    }

    [Fact]
    public void StepMovieDrawsCaptionsOnlyWhenReviewedOrExplicitlyOmitted()
    {
        var step = StudioSegmentExport.Build(Project(), "outro", []).Project;
        Assert.Throws<StudioProjectInvalidException>(() => TinyClips.Core.Studio.Editing.StudioEditorSession.SegmentMovie(step, null, false));
        var omitted = TinyClips.Core.Studio.Editing.StudioEditorSession.SegmentMovie(step, null, true);
        Assert.False(omitted.Timeline!.FinishedCaptions!.Overlay.Enabled);
        var mix = StudioFinishedCaptionTrack.Fingerprint(step);
        var reviewed = TinyClips.Core.Studio.Editing.StudioEditorSession.SegmentMovie(step, mix, false);
        Assert.Equal(mix, reviewed.Timeline!.FinishedCaptions!.ReviewedMix);
        Assert.True(reviewed.Timeline.FinishedCaptions.Overlay.Enabled);
        var omittedAfterReview = TinyClips.Core.Studio.Editing.StudioEditorSession.SegmentMovie(reviewed, null, true);
        Assert.False(omittedAfterReview.Timeline!.FinishedCaptions!.Overlay.Enabled);
    }

    private static StudioProject Project()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Fixture));
        return StudioProjectJson.ReadProject(document.RootElement.GetProperty("project").GetRawText());
    }

    private static string[] Strings(JsonElement element, string name) =>
        element.GetProperty(name).EnumerateArray().Select(value => value.GetString()!).ToArray();

    private static double[] Numbers(JsonElement element, string name) =>
        element.GetProperty(name).EnumerateArray().Select(value => value.GetDouble()).ToArray();

    private static string Transition(StudioClipTransition kind) => kind switch
    {
        StudioClipTransition.CrossDissolve => "crossDissolve",
        StudioClipTransition.FadeThroughBlack => "fadeThroughBlack",
        StudioClipTransition.FadeThroughWhite => "fadeThroughWhite",
        _ => "cut",
    };
}
