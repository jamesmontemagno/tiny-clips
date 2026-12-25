using System.Runtime.InteropServices;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Studio;

public sealed class StudioSourceAudioPeaks
{
    private readonly float[][] _tracks;
    private readonly double _duration;

    internal StudioSourceAudioPeaks(float[][] tracks, double duration)
    {
        _tracks = tracks;
        _duration = duration;
    }

    public int TrackCount => _tracks.Length;

    /// <summary>
    /// Reads a recording's audio peaks off the calling thread. Used outside Studio, where no
    /// project gain or silence rules apply.
    /// </summary>
    public static Task<StudioSourceAudioPeaks> ReadAsync(string path, double duration, CancellationToken token) =>
        Task.Run(() => Read(path, duration, token), token);

    /// <summary>
    /// The whole recording as one envelope of <paramref name="count"/> levels in 0 to 1: the
    /// loudest of all tracks in each slot, with no project gain or silence applied.
    /// </summary>
    public float[] Envelope(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var result = new float[count];
        if (count == 0) return result;
        foreach (var track in _tracks)
        {
            if (track.Length == 0) continue;
            for (var i = 0; i < count; i++)
            {
                var first = (int)((long)i * track.Length / count);
                var last = Math.Max(first, (int)((long)(i + 1) * track.Length / count) - 1);
                for (var j = first; j <= last && j < track.Length; j++) result[i] = Math.Max(result[i], track[j]);
            }
        }
        for (var i = 0; i < count; i++) result[i] = Math.Min(1, result[i]);
        return result;
    }

    public float[] Levels(StudioProject project, double start, double end, int count)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var result = new float[count];
        if (count == 0 || project.Audio.Muted || _duration <= 0 || end <= start) return result;
        var gains = StudioSound.TrackGains(project.Sources.Screen, project.Audio, _tracks.Length);
        var ranges = StudioRenderingMath.BuildAudioRanges(project, 48000);
        for (var i = 0; i < count; i++)
        {
            var a = start + (end - start) * i / count;
            var b = start + (end - start) * (i + 1) / count;
            var time = (a + b) * 0.5 * 48000;
            if (!ranges.Any(range => time >= range.SourceStartSample && time < range.SourceEndSample)) continue;
            for (var t = 0; t < _tracks.Length; t++)
            {
                var track = _tracks[t];
                if (track.Length == 0 || gains[t] <= 0) continue;
                var first = Math.Clamp((int)(a / _duration * track.Length), 0, track.Length - 1);
                var last = Math.Clamp((int)Math.Ceiling(b / _duration * track.Length) - 1, first, track.Length - 1);
                float peak = 0;
                for (var j = first; j <= last; j++) peak = Math.Max(peak, track[j]);
                result[i] += peak * (float)(gains[t] * StudioSound.Volume(project.Audio));
            }
            result[i] = Math.Min(1, result[i]);
        }
        return result;
    }

    internal static StudioSourceAudioPeaks Read(string path, double duration, CancellationToken token)
    {
        using var startup = StudioMediaFoundation.Startup();
        var tracks = new List<float[]>();
        foreach (var stream in StudioAudioMixSource.AudioStreams(path, audioOnly: false))
        {
            token.ThrowIfCancellationRequested();
            using var decoder = Rendering.StudioAudioSource.TryOpen(path, "original clip audio", stream)
                ?? throw new StudioExportException("The clip's original audio could not be opened.");
            var peaks = new float[8192];
            while (decoder.TryRead(out var start, out var pcm))
            {
                token.ThrowIfCancellationRequested();
                AddSamples(peaks, MemoryMarshal.Cast<byte, short>(pcm), start, decoder.Format.SampleRate, decoder.Format.Channels, duration);
            }
            tracks.Add(peaks);
        }
        return new(tracks.ToArray(), duration);
    }

    internal static void AddSamples(float[] peaks, ReadOnlySpan<short> samples, long startSample, int sampleRate, int channels, double duration)
    {
        for (var frame = 0; frame < samples.Length / channels; frame++)
        {
            var time = (startSample + frame) / (double)sampleRate;
            if (time < 0 || time >= duration) continue;
            var slot = Math.Min(peaks.Length - 1, (int)(time / duration * peaks.Length));
            for (var channel = 0; channel < channels; channel++)
                peaks[slot] = Math.Max(peaks[slot], Math.Abs((int)samples[frame * channels + channel]) / 32768f);
        }
    }
}
