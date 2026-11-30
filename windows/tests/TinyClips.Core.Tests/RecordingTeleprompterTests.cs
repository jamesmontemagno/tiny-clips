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

    [Theory]
    [InlineData("First line\nSecond line", false, "Saved", "\nFirst line\nSecond line")]
    [InlineData(null, true, "Saved transcript", "\nSaved transcript")]
    public void DisplayAddsABlankLineWithoutChangingSavedText(string? script, bool enabled, string saved, string expected)
    {
        var transcript = RecordingTeleprompter.Resolve(script, enabled, saved);

        Assert.NotNull(transcript);
        Assert.Equal(expected, RecordingTeleprompter.DisplayText(transcript));
        Assert.Equal(script is null ? "Saved transcript" : "First line\nSecond line", script ?? saved);
    }
}
