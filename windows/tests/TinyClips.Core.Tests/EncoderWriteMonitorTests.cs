using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class EncoderWriteMonitorTests
{
    [Fact]
    public void SuccessfulFramesResetTheRunOfFailures()
    {
        var monitor = new EncoderWriteMonitor();
        for (var i = 0; i < 10; i++)
        {
            Assert.False(monitor.VideoWriteFailed());
            Assert.False(monitor.VideoWriteFailed());
            monitor.VideoWritten();
        }

        Assert.False(monitor.Failed);
    }

    [Fact]
    public void ThreeConsecutiveVideoFailuresRequestOneStopDespiteHealthyAudio()
    {
        var monitor = new EncoderWriteMonitor();
        Assert.False(monitor.VideoWriteFailed());
        monitor.AudioWritten();
        Assert.False(monitor.VideoWriteFailed());
        monitor.AudioWritten();
        Assert.True(monitor.VideoWriteFailed());
        Assert.False(monitor.VideoWriteFailed());
        monitor.VideoWritten();
        Assert.True(monitor.Failed);
        Assert.False(monitor.TryFail());
    }

    [Fact]
    public void PersistentAudioFailuresAreIndependentOfVideo()
    {
        var monitor = new EncoderWriteMonitor();
        Assert.False(monitor.AudioWriteFailed());
        monitor.AudioWritten();
        Assert.False(monitor.AudioWriteFailed());
        Assert.False(monitor.AudioWriteFailed());
        monitor.VideoWritten();
        Assert.True(monitor.AudioWriteFailed());
        Assert.True(monitor.Failed);
    }
}
