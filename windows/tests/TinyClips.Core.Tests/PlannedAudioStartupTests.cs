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

    [Fact]
    public async Task NarrationCountsThreeSecondsBeforeStartingThePictureAndOnlyWritesAudioFromThatOrigin()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.wav");
        var microphone = new FakeSource();
        var samples = new byte[4800 * 2 * sizeof(float)];
        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(samples).Fill(0.25f);
        var countdown = new List<int>();
        var elapsed = new System.Diagnostics.Stopwatch();
        try
        {
            using (var audio = new AudioCaptureService(false, true, _ => microphone))
            {
                await Studio.StudioNarrationRecorder.WriteAsync(audio, path, 0.08,
                    seconds =>
                    {
                        elapsed.Start();
                        countdown.Add(seconds);
                        microphone.Deliver(samples, RecordingTimeline.StartNow().Origin);
                        return Task.CompletedTask;
                    },
                    clock =>
                    {
                        Assert.Equal([3, 2, 1], countdown);
                        Assert.True(elapsed.Elapsed >= TimeSpan.FromSeconds(2.95));
                        microphone.Deliver(samples, clock.Origin - TimeSpan.FromSeconds(3));
                        microphone.Deliver(samples, clock.Origin - TimeSpan.FromSeconds(1));
                        microphone.Deliver(samples, clock.Origin + TimeSpan.FromMilliseconds(10));
                    },
                    _ => { }, CancellationToken.None, TestContext.Current.CancellationToken);
            }
            Assert.True(microphone.Disposed);
            using var file = new WaveFileReader(path);
            Assert.Equal(3840 * 4, file.Length);
            var recorded = new byte[3840 * 4];
            file.ReadExactly(recorded);
            Assert.All(recorded.Take(480 * 4), value => Assert.Equal(0, value));
            Assert.InRange(BitConverter.ToInt16(recorded, 480 * 4), 8100, 8300);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task CancelDuringNarrationCountdownNeverStartsThePictureOrWritesSamples()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.wav");
        var microphone = new FakeSource();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        try
        {
            using var audio = new AudioCaptureService(false, true, _ => microphone);
            List<int> shown = [];
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Studio.StudioNarrationRecorder.WriteAsync(
                audio, path, 1, seconds =>
                {
                    shown.Add(seconds);
                    if (seconds == 2) cancel.Cancel();
                    return Task.CompletedTask;
                }, _ => Assert.Fail("Playback started"), _ => Assert.Fail("Recording started"),
                CancellationToken.None, cancel.Token));
            Assert.Equal([3, 2], shown);
            using var file = new WaveFileReader(path);
            Assert.Equal(0, file.Length);
        }
        finally { File.Delete(path); }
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
        public event Action<byte[], int, TimeSpan, bool>? DataAvailable;
        public void Deliver(byte[] samples, TimeSpan time) => DataAvailable?.Invoke(samples, samples.Length, time, false);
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
