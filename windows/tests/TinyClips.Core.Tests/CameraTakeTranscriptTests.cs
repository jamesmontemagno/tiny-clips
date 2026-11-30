using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class CameraTakeTranscriptTests
{
    [Theory]
    [InlineData("First line\nSecond line", false, "Saved", "First line\nSecond line")]
    [InlineData("Segment", true, "Saved", "Segment")]
    [InlineData(" \t", true, " Saved ", "Saved")]
    [InlineData(null, false, "Saved", null)]
    [InlineData(null, true, "\n", null)]
    public void CameraTakeUsesSegmentScriptOrEnabledFallback(string? script, bool enabled, string? saved, string? expected)
    {
        Assert.Equal(expected, CameraTakeTranscript.Resolve(script, enabled, saved));
    }
}
