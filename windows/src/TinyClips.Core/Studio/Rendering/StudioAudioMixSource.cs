using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace TinyClips.Core.Studio.Rendering;

/// <summary>Mixes all sound tracks on their source timestamps, before cuts, speed and volume.</summary>
internal sealed class StudioAudioMixSource : IStudioPcmSource, IDisposable
{
    private const int BlockSamples = 4096;
    private readonly Track[] _tracks;
    private readonly long _totalSamples;
    private readonly int[] _sum;
    private readonly short[] _output;
    private float[]? _cleaned;
    private readonly string?[]? _labels;
    private long _cursor;

    internal StudioAudioMixSource(IEnumerable<IStudioPcmSource> sources, StudioAudioFormat format, long totalSamples,
        double[]? gains = null, string?[]? labels = null)
    {
        Format = format;
        _tracks = sources.Select((source, index) => new Track(source, gains?[index] ?? 1, BlockSamples * format.Channels)).ToArray();
        _totalSamples = totalSamples;
        _sum = new int[BlockSamples * format.Channels];
        _output = new short[_sum.Length];
        _labels = labels;
    }

    public StudioAudioFormat Format { get; }

    internal static List<SourceReaderIndex> AudioStreams(string path, bool audioOnly)
    {
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null!);
        var streams = new List<SourceReaderIndex>();
        for (var index = 0; ; index++)
        {
            try
            {
                using var native = reader.GetNativeMediaType((SourceReaderIndex)index, 0);
                var type = native.GetGUID(MediaTypeAttributeKeys.MajorType);
                if (audioOnly && type == MediaTypeGuids.Video)
                    throw new StudioProjectInvalidException("Choose an audio-only recording, not a video.");
                if (type == MediaTypeGuids.Audio) streams.Add((SourceReaderIndex)index);
            }
            catch (SharpGenException ex) when (ex.HResult == StudioMediaFoundation.InvalidStreamNumber)
            {
                return streams;
            }
        }
    }

    public static StudioAudioMixSource? TryOpen(string path, string description, double duration, StudioAudioFormat? requestedFormat = null,
        StudioScreenSource? screen = null, StudioAudio? audio = null)
    {
        var streams = AudioStreams(path, audioOnly: false);
        if (streams.Count == 0)
        {
            return null;
        }

        var sources = new List<StudioAudioSource>();
        try
        {
            // A single track retains its format. Multiple tracks use identical PCM for mixing.
            StudioAudioFormat? format = requestedFormat ?? (streams.Count > 1 ? new(48000, 2) : null);
            foreach (var stream in streams)
            {
                var source = StudioAudioSource.TryOpen(path, description, stream, format)
                    ?? throw new StudioExportException($"An audio track in the {description} could not be opened.");
                sources.Add(source);
                format = source.Format;
            }
            double[]? gains = null;
            if (screen is not null && audio is not null)
            {
                gains = StudioSound.TrackGains(screen, audio, streams.Count);
            }
            return new StudioAudioMixSource(sources, format!, (long)Math.Ceiling(duration * format!.SampleRate), gains,
                screen is null ? null : StudioSound.TrackLabels(screen, streams.Count));
        }
        catch
        {
            foreach (var source in sources)
            {
                source.Dispose();
            }
            throw;
        }
    }

    public void Seek(long sample)
    {
        _cursor = sample;
        foreach (var track in _tracks)
        {
            track.Source.Seek(sample);
            track.Samples = [];
            track.SampleCount = 0;
            track.Ended = false;
            track.Processor?.Reset();
            track.NextSample = -1;
        }
    }

    public bool TryRead(out long startSample, out ReadOnlySpan<byte> pcm)
    {
        pcm = default;
        if (!TryReadWide(out startSample, out var samples))
        {
            return false;
        }
        for (var i = 0; i < samples.Length; i++)
        {
            _output[i] = (short)Math.Clamp(samples[i], short.MinValue, short.MaxValue);
        }
        pcm = MemoryMarshal.AsBytes(_output.AsSpan(0, samples.Length));
        return true;
    }

    internal bool TryReadWide(out long startSample, out ReadOnlySpan<int> samples, int maxFrames = BlockSamples,
        StudioAudioCleanup? cleanup = null, StudioVoiceCleanup? narration = null)
    {
        startSample = _cursor;
        samples = default;
        var count = (int)Math.Min(Math.Min(BlockSamples, maxFrames), _totalSamples - _cursor);
        if (count <= 0)
        {
            return false;
        }
        Array.Clear(_sum);
        var end = _cursor + count;
        for (var index = 0; index < _tracks.Length; index++)
        {
            var track = _tracks[index];
            var settings = _labels is null ? narration : _labels[index] == "microphone" ? cleanup?.Microphone : cleanup?.System;
            if (settings?.IsActive != true && track.Processor is not null)
            {
                track.Processor.Reset();
                track.NextSample = -1;
            }
            while (!track.Ended)
            {
                var blockEnd = track.Start + track.SampleCount / Format.Channels;
                if (track.SampleCount == 0 || blockEnd <= _cursor)
                {
                    if (!track.Source.TryRead(out track.Start, out var block))
                    {
                        track.Ended = true;
                        break;
                    }
                    var decoded = MemoryMarshal.Cast<byte, short>(block);
                    // The decoder owns the span. Keep a bounded reusable copy, or an exact
                    // temporary copy for an unusually large block until it is consumed.
                    track.Samples = decoded.Length <= track.Buffer.Length ? track.Buffer : new short[decoded.Length];
                    decoded.CopyTo(track.Samples);
                    track.SampleCount = decoded.Length;
                    continue;
                }
                if (track.Start >= end)
                {
                    break;
                }
                var from = Math.Max(_cursor, track.Start);
                var to = Math.Min(end, blockEnd);
                var sourceOffset = checked((int)((from - track.Start) * Format.Channels));
                var targetOffset = checked((int)((from - _cursor) * Format.Channels));
                var values = checked((int)((to - from) * Format.Channels));
                if (settings is { IsActive: true })
                {
                    var processor = track.Processor ??= new StudioVoiceCleanupProcessor(Format.SampleRate, Format.Channels);
                    if (track.NextSample != from) processor.Reset();
                    var cleaned = _cleaned ??= new float[_sum.Length];
                    processor.Process(track.Samples.AsSpan(sourceOffset, values), cleaned.AsSpan(0, values), settings);
                    track.NextSample = to;
                    for (var i = 0; i < values; i++)
                        _sum[targetOffset + i] += (int)Math.Round(cleaned[i] * 32768 * track.Gain);
                }
                else
                    for (var i = 0; i < values; i++)
                        _sum[targetOffset + i] += (int)Math.Round(track.Samples[sourceOffset + i] * track.Gain);
                if (blockEnd >= end)
                {
                    break;
                }
                track.Samples = [];
                track.SampleCount = 0;
            }
        }
        _cursor = end;
        samples = _sum.AsSpan(0, count * Format.Channels);
        return true;
    }

    public void Dispose()
    {
        foreach (var track in _tracks)
        {
            (track.Source as IDisposable)?.Dispose();
        }
    }

    private sealed class Track(IStudioPcmSource source, double gain, int bufferSamples)
    {
        public StudioVoiceCleanupProcessor? Processor;
        public long NextSample = -1;
        public IStudioPcmSource Source { get; } = source;
        public double Gain { get; } = gain;
        public short[] Buffer { get; } = new short[bufferSamples];
        public short[] Samples = [];
        public int SampleCount;
        public long Start;
        public bool Ended;
    }
}
