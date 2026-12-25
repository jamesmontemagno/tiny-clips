using System.Text.Json;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class RecordingMomentsTests
{
    [Fact]
    public void Playable_MatchesTheSharedProjectRulesFixture()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "validation", "project-rules.json")));
        var moments = fixture.RootElement.GetProperty("moments");
        var actual = RecordingMoments.Playable(
            moments.GetProperty("raw").EnumerateArray().Select(value => value.GetDouble()),
            moments.GetProperty("duration").GetDouble(),
            moments.GetProperty("frameDuration").GetDouble());

        Assert.Equal(moments.GetProperty("expected").EnumerateArray().Select(value => value.GetDouble()), actual);
    }

    [Fact]
    public void Playable_SortsDropsDuplicatesAndKeepsLateMarksOnTheLastFrame()
    {
        // A video whose last frames never reached the file ends at 10 s; marks at 12 and 30 both land on its last frame.
        var moments = RecordingMoments.Playable([7, double.NaN, 2.004, -1, 2, 12, 30], duration: 10, frameDuration: 0.5);

        Assert.Equal([2, 7, 9.5], moments);
        Assert.Empty(RecordingMoments.Playable([1], duration: 0, frameDuration: 0.5));
        Assert.Equal([0], RecordingMoments.Playable([0.01], duration: 0.02, frameDuration: 1.0 / 30));
    }

    [Fact]
    public void Playable_MergesAMomentClampedOntoTheSameBoundary_SoEveryMomentIsReachable()
    {
        // 3 s clamps to 1.01, one tolerance after 1 s: navigation could never tell them apart.
        Assert.Equal([1], RecordingMoments.Playable([1, 3], duration: 1.51, frameDuration: 0.5));

        var apart = RecordingMoments.Playable([1, 3], duration: 1.52, frameDuration: 0.5);
        Assert.Equal([1, 1.02], apart);
        Assert.Equal(1, RecordingMoments.Next(apart, apart[0]));
        Assert.Equal(0, RecordingMoments.Previous(apart, apart[1]));
    }

    [Fact]
    public void PlayableTime_IsUnavailableUntilAFrameIsWrittenAndWhilePaused()
    {
        var elapsed = TimeSpan.FromSeconds(2);

        Assert.Null(RecordingMoments.PlayableTime(recording: true, paused: false, frameWritten: false, elapsed));
        Assert.Null(RecordingMoments.PlayableTime(recording: true, paused: true, frameWritten: true, elapsed));
        Assert.Null(RecordingMoments.PlayableTime(recording: false, paused: false, frameWritten: true, elapsed));
        Assert.Null(RecordingMoments.PlayableTime(recording: true, paused: false, frameWritten: true, TimeSpan.FromTicks(-1)));
        Assert.Equal(elapsed, RecordingMoments.PlayableTime(recording: true, paused: false, frameWritten: true, elapsed));
    }

    [Fact]
    public void Jumps_SkipTheMomentAtThePlayhead()
    {
        double[] moments = [2, 7, 9.5];

        Assert.Equal(0, RecordingMoments.Next(moments, 0));
        Assert.Equal(1, RecordingMoments.Next(moments, 2));
        Assert.Null(RecordingMoments.Next(moments, 9.5));
        Assert.Equal(0, RecordingMoments.Previous(moments, 7));
        Assert.Null(RecordingMoments.Previous(moments, 2));
        Assert.Equal("Moment 2 of 3, 00:07.000.", RecordingMoments.Announcement(1, 3, 7));
    }

    [Fact]
    public void ClearedAnnouncement_SaysHowManyMarksWereTakenOut()
    {
        Assert.Equal("Cleared 1 mark.", RecordingMoments.ClearedAnnouncement(1));
        Assert.Equal("Cleared 3 marks.", RecordingMoments.ClearedAnnouncement(3));
    }
}
