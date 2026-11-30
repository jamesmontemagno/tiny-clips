using NAudio.Wave;
using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class PlannedAudioStartupTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlannedTakeFailsIfEitherRequestedSourceFails(bool failedSystem)
    {
        var system = new FakeSource { Fail = failedSystem };
        var microphone = new FakeSource { Fail = !failedSystem };
        using (var audio = new AudioCaptureService(true, true, loopback => loopback ? system : microphone))
        {
            var error = Assert.Throws<RecordingDeviceStartException>(() => audio.TryStart(requireAllSources: true));
            Assert.Contains(failedSystem ? "System audio" : "microphone", error.Message);
        }

        Assert.True((failedSystem ? system : microphone).Disposed);
        if (!failedSystem)
        {
            Assert.True(system.Disposed);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OrdinaryRecordingStillUsesTheSourceThatStarted(bool failedSystem)
    {
        var system = new FakeSource { Fail = failedSystem };
        var microphone = new FakeSource { Fail = !failedSystem };
        using var audio = new AudioCaptureService(true, true, loopback => loopback ? system : microphone);

        Assert.True(audio.TryStart());
        Assert.Equal(!failedSystem, audio.CanMuteSystemAudio);
        Assert.Equal(failedSystem, audio.CanMuteMicrophone);
        Assert.False(system.WaitedForStartup);
        Assert.False(microphone.WaitedForStartup);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlannedTakeDetectsSourceThatStoppedDuringPreparation(bool stoppedSystem)
    {
        var system = new FakeSource();
        var microphone = new FakeSource();
        using var audio = new AudioCaptureService(true, true, loopback => loopback ? system : microphone);
        Assert.True(audio.TryStart(requireAllSources: true));
        Assert.True(system.WaitedForStartup);
        Assert.True(microphone.WaitedForStartup);

        (stoppedSystem ? system : microphone).Stop();
        var error = Assert.Throws<RecordingDeviceStartException>(audio.EnsureRequestedSourcesRunning);
        Assert.Contains(stoppedSystem ? "System audio" : "microphone", error.Message);
    }

    [Fact]
    public void DisabledSourcesAreNotRequired()
    {
        using var audio = new AudioCaptureService(false, false, _ => throw new InvalidOperationException());
        Assert.False(audio.TryStart(requireAllSources: true));
        audio.EnsureRequestedSourcesRunning();
    }

    private sealed class FakeSource : IAudioCaptureSource
    {
        public bool Fail { get; init; }
        public bool Disposed { get; private set; }
        public bool WaitedForStartup { get; private set; }
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        public bool IsRunning { get; private set; }
        public TimeSpan CaptureLatency => TimeSpan.Zero;
        public long DiscontinuityCount => 0;
        public event Action<byte[], int, TimeSpan, bool>? DataAvailable { add { } remove { } }
        public void Start(bool waitForStartup = false)
        {
            WaitedForStartup = waitForStartup;
            if (Fail) throw new InvalidOperationException("Device unavailable");
            IsRunning = true;
        }
        public void Stop() => IsRunning = false;
        public void Dispose() { Disposed = true; Stop(); }
    }
}
