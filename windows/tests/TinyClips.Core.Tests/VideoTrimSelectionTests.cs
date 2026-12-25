using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class VideoTrimSelectionTests
{
    [Fact]
    public void ClampStart_StopsAtMinimumBeforeOut_WithoutSwapping()
    {
        var mark = VideoTrimRange.ClampStart(15, end: 12, duration: 20);

        Assert.Equal(11.9, mark.Seconds, 9);
        Assert.Equal(VideoTrimLimit.MinimumLength, mark.Limit);
    }

    [Fact]
    public void ClampEnd_StopsAtMinimumAfterIn_WithoutSwapping()
    {
        var mark = VideoTrimRange.ClampEnd(1, start: 4, duration: 20);

        Assert.Equal(4.1, mark.Seconds, 9);
        Assert.Equal(VideoTrimLimit.MinimumLength, mark.Limit);
    }

    [Fact]
    public void Marks_KeepUnroundedTimes_AndReportSourceEdges()
    {
        Assert.Equal(new VideoTrimMark(4.0123, VideoTrimLimit.None), VideoTrimRange.ClampStart(4.0123, 12, 20));
        Assert.Equal(new VideoTrimMark(0, VideoTrimLimit.SourceStart), VideoTrimRange.ClampStart(-1, 12, 20));
        Assert.Equal(new VideoTrimMark(20, VideoTrimLimit.SourceEnd), VideoTrimRange.ClampEnd(21, 4, 20));
    }

    [Fact]
    public void MinimumLength_IsTheWholeSourceWhenShorterThanATenth()
    {
        Assert.Equal(0.05, VideoTrimRange.MinimumLength(0.05), 9);
        Assert.Equal(new VideoTrimMark(0, VideoTrimLimit.MinimumLength), VideoTrimRange.ClampStart(0.02, 0.05, 0.05));
    }

    [Theory]
    [InlineData(8, 4, 12, 8)]
    [InlineData(2, 4, 12, 4)]
    [InlineData(12, 4, 12, 4)]
    [InlineData(13, 4, 12, 4)]
    public void PlaybackStart_ResumesInsideSelection_OtherwiseStartsAtIn(double position, double start, double end, double expected) =>
        Assert.Equal(expected, VideoTrimRange.PlaybackStart(position, start, end));

    [Fact]
    public void StepFrame_UsesSourceFrameRate_AndLandsOnFrameStarts()
    {
        var frame = VideoTrimRange.FrameDuration(60, 1);

        Assert.Equal(1.0 / 60, frame, 12);
        Assert.Equal(2.0 / 60, VideoTrimRange.StepFrame(1.5 / 60, frame, 1, 10), 12);
        Assert.Equal(1.0 / 60, VideoTrimRange.StepFrame(1.5 / 60, frame, -1, 10), 12);
        Assert.Equal(0, VideoTrimRange.StepFrame(0, frame, -1, 10));
        Assert.Equal(VideoTrimRange.FallbackFrameDuration, VideoTrimRange.FrameDuration(0, 0));
    }

    [Fact]
    public void UnchangedSavedRecording_IsDone_WithoutAnotherFile()
    {
        var snapshot = VideoTrimSnapshot.Create(20, 0, 20, removeAudio: false, hasAudioTrack: true);

        Assert.Equal(VideoTrimAction.Done, snapshot.Action);
        Assert.Equal("Done", snapshot.PrimaryLabel);
        Assert.Equal("No duplicate or re-encode.", snapshot.OriginalPolicy("Videos / Tiny Clips"));
    }

    [Fact]
    public void TrimmedSelection_SavesA1xCopy_AndKeepsTheOriginal()
    {
        var snapshot = VideoTrimSnapshot.Create(20, 4, 12, removeAudio: false, hasAudioTrack: true);

        Assert.Equal(VideoTrimAction.SaveCopy, snapshot.Action);
        Assert.Equal("Save a copy", snapshot.PrimaryLabel);
        Assert.Equal(8, snapshot.OutputDuration, 9);
        Assert.Equal("MP4 · 8 s · 1x · Audio included", snapshot.ResultSummary);
        Assert.Equal("Original kept. New file in Videos / Tiny Clips.", snapshot.OriginalPolicy("Videos / Tiny Clips"));
        Assert.Equal(" (trimmed)", snapshot.FileNameSuffix);
    }

    [Fact]
    public void FullLengthAudioRemoval_IsAnEdit()
    {
        var snapshot = VideoTrimSnapshot.Create(20, 0, 20, removeAudio: true, hasAudioTrack: true);

        Assert.Equal(VideoTrimAction.SaveCopy, snapshot.Action);
        Assert.Equal(VideoTrimAudio.Removed, snapshot.Audio);
        Assert.Equal(" (no audio)", snapshot.FileNameSuffix);
    }

    [Fact]
    public void RemovingAudioWithoutATrack_IsNotAnEdit()
    {
        var snapshot = VideoTrimSnapshot.Create(20, 0, 20, removeAudio: true, hasAudioTrack: false);

        Assert.Equal(VideoTrimAction.Done, snapshot.Action);
        Assert.Equal(VideoTrimAudio.NoAudio, snapshot.Audio);
    }

    [Theory]
    [InlineData(4.25, "00:04.250")]
    [InlineData(3725.5, "1:02:05.500")]
    public void FormatTime_ShowsMilliseconds(double seconds, string expected) =>
        Assert.Equal(expected, VideoTrimRange.FormatTime(seconds));

    [Theory]
    [InlineData(8, "8 s")]
    [InlineData(2.54, "2.5 s")]
    [InlineData(64.2, "1 min 4.2 s")]
    public void FormatLength_IsShortAndReadable(double seconds, string expected) =>
        Assert.Equal(expected, VideoTrimRange.FormatLength(seconds));

    [Fact]
    public void Envelope_CollapsesTracksToTheLoudest_WithoutProjectRules()
    {
        var peaks = new StudioSourceAudioPeaks([[0.2f, 0.9f, 0f, 0f], [0.5f, 0.1f, 0f, 0.4f]], 4);

        Assert.Equal([0.9f, 0.4f], peaks.Envelope(2));
        Assert.Equal(2, peaks.TrackCount);
    }

    [Fact]
    public void Envelope_OfASilentTrack_IsFlat()
    {
        var peaks = new StudioSourceAudioPeaks([new float[8]], 1);

        Assert.All(peaks.Envelope(4), level => Assert.Equal(0f, level));
    }

    [Theory]
    [InlineData(@"C:\a.mp4", null, false, @"C:\a.mp4")]
    [InlineData(@"C:\a.mp4", @"C:\a (trimmed).mp4", false, @"C:\a (trimmed).mp4")]
    [InlineData(@"C:\a.mp4", @"C:\a (trimmed).mp4", true, @"C:\a (trimmed).mp4")]
    [InlineData(@"C:\a.mp4", null, true, null)]
    [InlineData(@"C:\a.mp4", "", true, null)]
    public void TrimmerFollowUp_UsesThatTrimmersOwnSource(string source, string? copy, bool recent, string? expected) =>
        Assert.Equal(expected, TrimmerFollowUp.PathToFinalize(source, copy, recent));

    [Fact]
    public void OpenTrimmer_BindsCompletionToEachSourceAndKeepsCommittingTrimmersOpen()
    {
        using var stream = typeof(VideoTrimSelectionTests).Assembly.GetManifestResourceStream("Tray.App.cs")!;
        var source = new StreamReader(stream).ReadToEnd();
        var start = source.IndexOf("private void OpenTrimmer(", StringComparison.Ordinal);
        var end = source.IndexOf("private void UpdateRecordingState()", start, StringComparison.Ordinal);
        var body = source[start..end];

        Assert.DoesNotContain("_lastTrimmerSourcePath", source, StringComparison.Ordinal);
        Assert.Contains("_trimmerWindow is { IsCommitting: false } previous", body, StringComparison.Ordinal);
        Assert.Contains("previous.CloseWithoutCompletion();", body, StringComparison.Ordinal);
        Assert.Contains("OnTrimmerCompleted(path, result, isRecentCapture)", body, StringComparison.Ordinal);
        Assert.Contains("OnTrimmerCompleted(path, result, isRecentCapture,", body, StringComparison.Ordinal);
        Assert.Contains("preserveClipboard: result is null && gifTrimmer.HasCopiedFrame", body, StringComparison.Ordinal);
        Assert.Contains("FinalizeClipAsync(path, type, detail, preserveClipboard)", body, StringComparison.Ordinal);
        Assert.Contains("if (!preserveClipboard) await CopyToClipboardAsync(path, type);", source, StringComparison.Ordinal);
        Assert.Contains("TrimmerFollowUp.PathToFinalize(sourcePath, trimmedPath, isRecentCapture)", body, StringComparison.Ordinal);
    }
}
