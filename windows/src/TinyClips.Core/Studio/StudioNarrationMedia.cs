using System.Runtime.InteropServices;
using NAudio.Wave;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Studio;

internal static class StudioNarrationMedia
{
    internal const int SampleRate = 48000;
    private static readonly StudioAudioFormat Format = new(SampleRate, 2);

    internal static StudioNarrationSource Import(string path, string directory, CancellationToken token, string kind = "spoken recording")
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".wav" or ".m4a" or ".mp3" or ".aac")
            || StudioProjectFolder.IsLink(path))
            throw new StudioProjectInvalidException($"Choose a regular WAV, M4A, AAC or MP3 {kind}.");
        using var input = StudioMediaFileIdentity.Open(path, out var identity);
        using var startup = StudioMediaFoundation.Startup();
        var streams = StudioAudioMixSource.AudioStreams(identity.Path, audioOnly: true);
        if (streams.Count != 1) throw new StudioProjectInvalidException($"Choose a {kind} with one audio track.");
        using var decoder = StudioAudioSource.TryOpen(identity.Path, "narration", streams[0], Format)
            ?? throw new StudioProjectInvalidException("There is no sound in this file.");
        var id = Guid.NewGuid().ToString("D");
        var name = $"narration-{id}.wav";
        long frames = 0;
        using (var file = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new WaveFileWriter(file, new WaveFormat(SampleRate, 16, 2)))
        {
            while (decoder.TryRead(out _, out var data))
            {
                token.ThrowIfCancellationRequested();
                writer.Write(data);
                frames += data.Length / Format.BlockAlign;
            }
        }
        if (frames == 0) throw new StudioProjectInvalidException($"The {kind} is empty.");
        return new() { Id = id, File = name, Duration = frames / (double)SampleRate };
    }

    internal static void Validate(WaveFileReader reader, StudioNarrationSource source)
    {
        var format = reader.WaveFormat is WaveFormatExtensible extended ? extended.ToStandardWaveFormat() : reader.WaveFormat;
        if (format.BitsPerSample != 16 || format.SampleRate != SampleRate || format.Channels != 2
            || format.Encoding != WaveFormatEncoding.Pcm || reader.Length / Format.BlockAlign != Math.Round(source.Duration * SampleRate))
            throw new StudioProjectInvalidException($"The format or length of {source.File} changed.");
    }

    internal static float[] ReadPeaks(StudioNarrationSource source, string directory, CancellationToken token)
    {
        using var reader = new WaveFileReader(StudioTimelineProjection.OwnedPath(directory, source.File));
        Validate(reader, source);
        var frames = reader.Length / Format.BlockAlign;
        var peaks = new float[(int)Math.Min(1024, frames)];
        var buffer = new byte[16384];
        long frame = 0;
        while (frame < frames)
        {
            token.ThrowIfCancellationRequested();
            var read = reader.Read(buffer.AsSpan());
            if (read <= 0 || read % Format.BlockAlign != 0) throw new EndOfStreamException($"Incomplete narration: {source.File}.");
            var samples = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, read));
            for (int i = 0; i < samples.Length; i += 2, frame++)
            {
                var slot = (int)(frame * peaks.Length / frames);
                var peak = Math.Max(Math.Abs((int)samples[i]), Math.Abs((int)samples[i + 1])) / 32768f;
                peaks[slot] = Math.Max(peaks[slot], peak);
            }
        }
        return peaks;
    }
}
