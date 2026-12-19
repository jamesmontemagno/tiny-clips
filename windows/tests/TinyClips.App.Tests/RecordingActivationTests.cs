using TinyClips.App.Infrastructure;

namespace TinyClips.App.Tests;

public sealed class RecordingActivationTests
{
    [Fact]
    public void Run_AFailingStep_IsTracedAndTheLaterStepsStillRun()
    {
        var ran = new List<string>();
        var trace = new List<string>();

        var failed = RecordingActivation.Run(
        [
            ("stop", () => ran.Add("stop")),
            ("clock", () => ran.Add("clock")),
            ("recording state", () => throw new InvalidOperationException(@"UpdateToolTip failed for C:\Users\someone\clip.mp4")),
            ("announcement", () => ran.Add("announcement")),
        ], trace.Add);

        Assert.Equal(["stop", "clock", "announcement"], ran);
        Assert.Equal(["recording state"], failed);
        Assert.StartsWith("activation: recording state failed: InvalidOperationException 0x80131509 at ", trace[0]);
        Assert.Equal("activation: complete, 1 step(s) failed", trace[^1]);
        Assert.DoesNotContain(trace, line => line.Contains("someone", StringComparison.Ordinal) || line.Contains("UpdateToolTip failed", StringComparison.Ordinal));
    }

    [Fact]
    public void Describe_NamesTheThrowingMethodButNotTheMessage()
    {
        Exception caught;
        try
        {
            ThrowWithPath();
            return;
        }
        catch (Exception ex)
        {
            caught = ex;
        }

        Assert.Equal(
            $"InvalidOperationException 0x80131509 at {nameof(RecordingActivationTests)}.{nameof(ThrowWithPath)}",
            RecordingActivation.Describe(caught));
    }

    private static void ThrowWithPath() => throw new InvalidOperationException(@"C:\Users\someone\secret.gif");
}
