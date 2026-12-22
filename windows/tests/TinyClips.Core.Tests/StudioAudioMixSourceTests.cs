using System.Runtime.InteropServices;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

public sealed class StudioAudioMixSourceTests
{
    [Fact]
    public void CleanupTargetsOnlyTheRequestedTrackAndDoesNotCarryHistoryAcrossSeeks()
    {
        var audio = new StudioAudioCleanup { Microphone = new() { ReduceNoise = true, NoiseStrength = 1 } };
        var voice = Enumerable.Repeat((short)3000, 2048).ToArray();
        var computer = Enumerable.Repeat((short)1234, voice.Length).ToArray();
        using var mixer = new StudioAudioMixSource([new Source((0, voice)), new Source((0, computer))],
            new(48000, 1), voice.Length, labels: ["microphone", "system"]);
        Assert.True(mixer.TryReadWide(out _, out var first, 800, audio));
        Assert.Equal(1234, first[0]);
        var initial = first.ToArray();
        Assert.True(mixer.TryReadWide(out _, out _, 800, audio));
        mixer.Seek(0);
        Assert.True(mixer.TryReadWide(out _, out var restarted, 800, audio));
        Assert.Equal(initial, restarted.ToArray());
        mixer.Seek(0);
        Assert.True(mixer.TryReadWide(out _, out var bypass, 800));
        Assert.All(bypass.ToArray(), sample => Assert.Equal(4234, sample));
        Assert.All(voice, sample => Assert.Equal(3000, sample));
    }

    [Fact]
    public void StreamingCleanupReducesNoiseAndKeepsTheVoiceRegardlessOfBlockSize()
    {
        const int rate = 48000;
        var random = new Random(855);
        var noiseAndTone = Enumerable.Range(0, 3 * rate).Select(i =>
            (short)Math.Round((random.NextDouble() * 2 - 1) * 1638
                + (i >= 2 * rate ? 3277 * Math.Sin(2 * Math.PI * 1000 * i / rate) : 0))).ToArray();
        var settings = new StudioVoiceCleanup { ReduceNoise = true, NoiseStrength = 1 };
        var output = Process(noiseAndTone, settings, 1024);
        Assert.Equal(output, Process(noiseAndTone, settings, 317));
        var originalNoise = Rms(noiseAndTone[rate..(2 * rate)].Select(value => value / 32768f));
        Assert.True(20 * Math.Log10(Rms(output[rate..(2 * rate)]) / originalNoise) < -12);
        Assert.InRange(Rms(output[(2 * rate + rate / 4)..]), 0.0557, 0.0857);
    }

    [Fact]
    public void CleanupLearnsTonalNoiseAfterDigitalSilenceWithoutSuppressingVoicedStarts()
    {
        const int rate = 48000;
        var noise = new short[3 * rate];
        var voice = new short[3 * rate];
        for (var i = 0; i < voice.Length; i++)
        {
            double Tone(int hz) => Math.Sin(2 * Math.PI * hz * i / rate);
            if (i >= rate / 2) noise[i] = (short)(1000 * Tone(700));
            voice[i] = (short)(2800 * Tone(440) + 1150 * Tone(880) + 820 * Tone(1320));
        }
        var settings = new StudioVoiceCleanup { ReduceNoise = true, NoiseStrength = 1 };
        var cleaned = Process(noise, settings, 317);
        Assert.All(cleaned[..(rate / 2)], value => Assert.Equal(0, value));
        Assert.True(Rms(cleaned[rate..(3 * rate)]) < Rms(noise[rate..].Select(value => value / 32768f)) * 0.25);
        var voiced = Process(voice, settings, 317);
        foreach (var start in new[] { rate / 20, rate, 2 * rate })
            Assert.True(Rms(voiced[start..(start + rate / 5)]) > Rms(voice[start..(start + rate / 5)].Select(value => value / 32768f)) * 0.75);
    }

    [Fact]
    public void LevelingLearnsAudibleRoomNoiseBeforeBoosting()
    {
        const int rate = 48000;
        var random = new Random(855);
        var input = Enumerable.Range(0, 4 * rate)
            .Select(i => i < rate / 2 ? (short)0 : (short)((random.NextDouble() * 2 - 1) * 255)).ToArray();
        var output = Process(input, new() { LevelVoice = true, LevelStrength = 1 }, 317);
        var original = Rms(input[rate..].Select(value => value / 32768f));
        Assert.InRange(Rms(output[rate..]) / original, 0.98, 1.02);
    }

    [Fact]
    public void LevelingKeepsTheRoomQuietAndLimitsPeaks()
    {
        const int rate = 48000;
        var voice = Enumerable.Range(0, 3 * rate).Select(i =>
            (short)((i < rate ? 20 : 327) * Math.Sin(2 * Math.PI * 300 * i / rate))).ToArray();
        var settings = new StudioVoiceCleanup { LevelVoice = true, LevelStrength = 1 };
        var output = Process(voice, settings, 301);
        Assert.Equal(output, Process(voice, settings, 1024));
        Assert.InRange(Rms(output[(rate / 4)..rate]), 0.0003, 0.0005);
        var before = Rms(voice[(5 * rate / 2)..].Select(value => value / 32768f));
        Assert.InRange(20 * Math.Log10(Rms(output[(5 * rate / 2)..]) / before), 16, 20);
        var loud = Process(Enumerable.Repeat(short.MaxValue, 128).ToArray(), settings, 67);
        Assert.InRange(loud.Max(), 0.88, 0.892);
    }

    private static double Rms(IEnumerable<float> samples) => Math.Sqrt(samples.Average(sample => sample * sample));

    private static float[] Process(short[] input, StudioVoiceCleanup settings, int block)
    {
        var output = new float[input.Length];
        var processor = new StudioVoiceCleanupProcessor(48000, 1);
        for (var start = 0; start < input.Length; start += block)
        {
            var count = Math.Min(block, input.Length - start);
            processor.Process(input.AsSpan(start, count), output.AsSpan(start, count), settings);
        }
        return output;
    }

    [Fact]
    public void MixesEveryTrackAtItsTimestampAndClampsClipping()
    {
        using var mixer = new StudioAudioMixSource(
            [new Source((0, [100, 200, 30000, 400])), new Source((2, [10000, -100, 500]))],
            new StudioAudioFormat(48000, 1), 6);
        Assert.True(mixer.TryRead(out var start, out var pcm));
        Assert.Equal(0, start);
        Assert.Equal<short>([100, 200, short.MaxValue, 300, 500, 0], MemoryMarshal.Cast<byte, short>(pcm).ToArray());
        Assert.False(mixer.TryRead(out _, out _));
    }

    [Fact]
    public void WideReadKeepsTheUnclampedSumForTimelineGains()
    {
        using var mixer = new StudioAudioMixSource(
            [new Source((0, [20000, -20000])), new Source((0, [20000, -20000]))],
            new StudioAudioFormat(48000, 1), 2);

        Assert.True(mixer.TryReadWide(out var start, out var samples));
        Assert.Equal(0, start);
        Assert.Equal([40000, -40000], samples.ToArray());
    }

    [Fact]
    public void KeepsFutureBlocksAcrossReadsAndResetsAllTracksOnSeek()
    {
        using var mixer = new StudioAudioMixSource(
            [new Source((4095, [10, 20, 30])), new Source((4096, [100, 200]))],
            new StudioAudioFormat(48000, 1), 4098);
        Assert.True(mixer.TryRead(out _, out var first));
        Assert.Equal(10, MemoryMarshal.Cast<byte, short>(first)[4095]);
        Assert.True(mixer.TryRead(out var next, out var second));
        Assert.Equal(4096, next);
        Assert.Equal<short>([120, 230], MemoryMarshal.Cast<byte, short>(second).ToArray());

        mixer.Seek(4096);
        Assert.True(mixer.TryRead(out next, out second));
        Assert.Equal(4096, next);
        Assert.Equal<short>([120, 230], MemoryMarshal.Cast<byte, short>(second).ToArray());
    }

    [Fact]
    public void MixesStereoChannelsIndependentlyAcrossGaps()
    {
        using var mixer = new StudioAudioMixSource(
            [new Source((0, [10, 20]), (2, [30, 40])), new Source((1, [100, 200, 300, 400]))],
            new StudioAudioFormat(48000, 2), 3);
        Assert.True(mixer.TryRead(out _, out var pcm));
        Assert.Equal<short>([10, 20, 100, 200, 330, 440], MemoryMarshal.Cast<byte, short>(pcm).ToArray());
    }

    [Fact]
    public void BorrowedBlocksKeepTheirValuesAcrossReadsOversizedBlocksAndSeek()
    {
        using var mixer = new StudioAudioMixSource(
            [new ReusingSource((4095, 10), (9000, 20), (2, 30))],
            new StudioAudioFormat(48000, 1), 13097);

        for (var pass = 0; pass < 2; pass++)
        {
            long position = 0;
            while (mixer.TryRead(out var start, out var pcm))
            {
                Assert.Equal(position, start);
                foreach (var value in MemoryMarshal.Cast<byte, short>(pcm))
                {
                    Assert.Equal(position < 4095 ? 10 : position < 13095 ? 20 : 30, value);
                    position++;
                }
            }
            Assert.Equal(13097, position);
            mixer.Seek(0);
        }
    }

    [Fact]
    public void RepeatedNormalBlocksDoNotAllocateASeparateCopyPerRead()
    {
        using var mixer = new StudioAudioMixSource(
            [new ReusingSource(Enumerable.Repeat((4096, (short)100), 128).ToArray())],
            new StudioAudioFormat(48000, 1), 4096 * 128);
        Assert.True(mixer.TryRead(out _, out _));
        var correct = true;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var blocks = 0;
        while (mixer.TryRead(out _, out var pcm))
        {
            correct &= MemoryMarshal.Cast<byte, short>(pcm)[0] == 100;
            blocks++;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(127, blocks);
        Assert.True(correct);
        Assert.True(allocated < 64 * 1024, $"Steady-state mixing allocated {allocated} bytes.");
    }

    private sealed class ReusingSource(params (int Count, short Value)[] blocks) : IStudioPcmSource
    {
        private readonly short[] _buffer = new short[blocks.Max(block => block.Count)];
        private int _index;
        private long _position;
        public void Seek(long sample) { _index = 0; _position = 0; }
        public bool TryRead(out long startSample, out ReadOnlySpan<byte> pcm)
        {
            startSample = _position;
            pcm = default;
            if (_index == blocks.Length) return false;
            var block = blocks[_index++];
            _buffer.AsSpan().Fill(block.Value);
            pcm = MemoryMarshal.AsBytes(_buffer.AsSpan(0, block.Count));
            _position += block.Count;
            return true;
        }
    }

    private sealed class Source(params (long Start, short[] Values)[] blocks) : IStudioPcmSource
    {
        private int _index;
        public void Seek(long sample) => _index = 0;
        public bool TryRead(out long startSample, out ReadOnlySpan<byte> pcm)
        {
            if (_index == blocks.Length)
            {
                startSample = 0;
                pcm = default;
                return false;
            }
            var block = blocks[_index++];
            startSample = block.Start;
            pcm = MemoryMarshal.AsBytes(block.Values.AsSpan());
            return true;
        }
    }
}
