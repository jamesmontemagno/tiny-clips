using NAudio.Wave;
using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class MicrophoneInputMonitorTests
{
    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void ReadsPcmAcrossBothChannels(int bits)
    {
        var source = new FakeSource { WaveFormat = new WaveFormat(48000, bits, 2) };
        using var monitor = new MicrophoneInputMonitor(() => source, new Clock());
        monitor.Start();
        var bytes = new byte[bits / 8 * 2];
        bytes[^1] = 0x40; // Only the second channel carries a half-scale sample.
        source.Send(bytes);

        var expectedRms = Math.Sqrt(0.25 / 2);
        Assert.Equal((20 * Math.Log10(expectedRms) + 60) / 60, monitor.Read().Level, 6);
    }

    [Fact]
    public void MapsFloatInputLogarithmicallyAndClampsHotSignals()
    {
        var source = new FakeSource();
        using var monitor = new MicrophoneInputMonitor(() => source, new Clock());
        monitor.Start();
        source.Send(FloatSamples(0.01f, -0.01f));
        Assert.Equal(1.0 / 3, monitor.Read().Level, 6);
        source.Send(FloatSamples(2, -2));
        Assert.Equal(1, monitor.Read().Level);
    }

    [Fact]
    public void MeasuresOnlyTheChannelsRecordingKeeps()
    {
        var source = new FakeSource { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 4) };
        using var monitor = new MicrophoneInputMonitor(() => source, new Clock());
        monitor.Start();
        source.Send(FloatSamples(0, 0, 0.5f, 0.5f));
        Assert.Equal(0, monitor.Read().Level);
        source.Send(FloatSamples(0.01f, -0.01f, 0, 0));
        Assert.Equal(1.0 / 3, monitor.Read().Level, 6);
    }

    [Fact]
    public void QuietInputIsInformationalAndRecoversImmediately()
    {
        var source = new FakeSource();
        var clock = new Clock();
        using var monitor = new MicrophoneInputMonitor(() => source, clock);
        monitor.Start();
        Assert.Equal("Starting microphone…", monitor.Read().Status);
        clock.Advance(2.9);
        source.Send(FloatSamples(0, 0));
        Assert.Equal("Listening", monitor.Read().Status);
        clock.Advance(0.1);
        source.Send(FloatSamples(0.001f, -0.001f));
        var quiet = monitor.Read();
        Assert.Equal("No input detected", quiet.Status);
        Assert.False(quiet.Failed);
        source.Send(FloatSamples(0.1f, 0));
        Assert.Equal("Listening", monitor.Read().Status);
    }

    [Fact]
    public void MissingCallbacksAndStoppedDevicesAreNotReportedAsSilence()
    {
        var source = new FakeSource();
        var clock = new Clock();
        using var monitor = new MicrophoneInputMonitor(() => source, clock);
        monitor.Start();
        source.Send(FloatSamples(0.5f, 0));
        clock.Advance(2);
        Assert.True(monitor.Read().Failed);
        Assert.Equal(0, monitor.Read().Level);
        source.Send(FloatSamples(0.5f, 0));
        Assert.False(monitor.Read().Failed);
        source.Stop();
        Assert.True(monitor.Read().Failed);
    }

    [Fact]
    public void InvalidSamplesReportReadFailureRatherThanAHealthyZero()
    {
        var source = new FakeSource();
        using var monitor = new MicrophoneInputMonitor(() => source, new Clock());
        monitor.Start();
        source.Send(FloatSamples(float.NaN, 0));
        var reading = monitor.Read();
        Assert.True(reading.Failed);
        Assert.Contains("couldn't be read", reading.Status);
    }

    [Fact]
    public void PartialFramesReportReadFailure()
    {
        var source = new FakeSource();
        using var monitor = new MicrophoneInputMonitor(() => source, new Clock());
        monitor.Start();
        source.Send(new byte[3]);
        Assert.True(monitor.Read().Failed);
    }

    [Fact]
    public void InputBelowTheDisplayFloorDoesNotLightTheMeter()
    {
        var source = new FakeSource();
        using var monitor = new MicrophoneInputMonitor(() => source, new Clock());
        monitor.Start();
        source.Send(FloatSamples(0.00001f, -0.00001f));
        Assert.Equal(0, monitor.Read().Level);
    }

    [Fact]
    public void FailedStartupReleasesTheSourceAndPropagatesTheFailure()
    {
        var source = new FakeSource { FailStartup = true };
        using var monitor = new MicrophoneInputMonitor(() => source, new Clock());
        Assert.Throws<InvalidOperationException>(monitor.Start);
        Assert.True(source.Disposed);
        Assert.Equal(0, source.SubscriberCount);
    }

    [Fact]
    public void UnsupportedFormatsFailBeforeOpeningTheInput()
    {
        var source = new FakeSource { WaveFormat = new WaveFormat(48000, 8, 1) };
        using var monitor = new MicrophoneInputMonitor(() => source, new Clock());
        Assert.Throws<NotSupportedException>(monitor.Start);
        Assert.False(source.Started);
        Assert.True(source.Disposed);
    }

    [Fact]
    public void DisposalDetachesCallbacksAndAReplacementStartsWithNoOldLevel()
    {
        var old = new FakeSource();
        using var first = new MicrophoneInputMonitor(() => old, new Clock());
        first.Start();
        old.Send(FloatSamples(1, 1));
        first.Dispose();
        first.Dispose();
        Assert.True(old.Disposed);
        Assert.Equal(0, old.SubscriberCount);
        Assert.Equal(0, first.Read().Level);

        var replacement = new FakeSource();
        using var next = new MicrophoneInputMonitor(() => replacement, new Clock());
        next.Start();
        old.Send(FloatSamples(1, 1));
        replacement.Send(FloatSamples(0, 0));
        Assert.Equal(0, next.Read().Level);
    }

    private static byte[] FloatSamples(params float[] values)
    {
        var bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private sealed class Clock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(double seconds) => _timestamp += TimeSpan.FromSeconds(seconds).Ticks;
    }

    private sealed class FakeSource : IAudioCaptureSource
    {
        private Action<byte[], int, TimeSpan, bool>? _dataAvailable;
        public WaveFormat WaveFormat { get; init; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        public bool IsRunning { get; private set; }
        public bool Started { get; private set; }
        public bool Disposed { get; private set; }
        public bool FailStartup { get; init; }
        public int SubscriberCount => _dataAvailable?.GetInvocationList().Length ?? 0;
        public TimeSpan CaptureLatency => TimeSpan.Zero;
        public long DiscontinuityCount => 0;
        public event Action<byte[], int, TimeSpan, bool>? DataAvailable
        {
            add => _dataAvailable += value;
            remove => _dataAvailable -= value;
        }
        public void Start(bool waitForStartup = false)
        {
            Started = true;
            if (FailStartup) throw new InvalidOperationException("Device unavailable");
            IsRunning = true;
        }
        public void Send(byte[] samples) => _dataAvailable?.Invoke(samples, samples.Length, TimeSpan.Zero, false);
        public void Stop() => IsRunning = false;
        public void Dispose() { Disposed = true; Stop(); }
    }
}
