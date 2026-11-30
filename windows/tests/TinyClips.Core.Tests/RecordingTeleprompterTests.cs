using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class RecordingTeleprompterTests
{
    [Theory]
    [InlineData("First line\nSecond line", false, "Saved", "First line\nSecond line")]
    [InlineData("Segment", true, "Saved", "Segment")]
    [InlineData(" \t", true, " Saved ", "Saved")]
    [InlineData(null, false, "Saved", null)]
    [InlineData(null, true, "\n", null)]
    public void ASegmentScriptShowsEvenWithTheSettingOff_OtherwiseTheSavedTranscriptOnlyWhenOn(string? script, bool enabled, string? saved, string? expected)
    {
        Assert.Equal(expected, RecordingTeleprompter.Resolve(script, enabled, saved));
    }
}
