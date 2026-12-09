using System.Runtime.InteropServices;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

public sealed class StudioAudioMixSourceTests
{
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
