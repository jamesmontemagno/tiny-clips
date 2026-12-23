using System.Buffers.Binary;
using System.Diagnostics;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace TinyClips.Core.Studio.Rendering;

/// <summary>What an audio-only export wrote.</summary>
/// <param name="Quality">The bitrate preset; null for WAV.</param>
/// <param name="Bitrate">Bits per second of the encoded sound; null for WAV.</param>
public sealed record StudioAudioExportResult(
    string Path,
    StudioAudioExportFormat Format,
    StudioExportQuality? Quality,
    int? Bitrate,
    long Samples,
    int SampleRate,
    int Channels)
{
    public double DurationSeconds => (double)Samples / SampleRate;
}

/// <summary>
/// Renders only the sound of a Studio project to M4A, MP3 or WAV: the mix and the length the
/// audio track of a full MP4 export has, at 48 kHz stereo. The work runs on a thread of its own.
/// </summary>
public sealed class StudioAudioExporter
{
    /// <summary>
    /// Writes the sound to <paramref name="outputPath"/>, whose extension chooses the format. The
    /// file is written under a temporary name next to it and given its name only when it is
    /// complete; an existing file is never replaced.
    /// </summary>
    /// <exception cref="StudioProjectInvalidException">
    /// Nothing is recorded yet, the project has no sound, or a WAV file could not hold it.
    /// </exception>
    /// <exception cref="IOException"><paramref name="outputPath"/> already exists.</exception>
    /// <exception cref="OperationCanceledException">The export was cancelled.</exception>
    /// <exception cref="FileNotFoundException">A source file is missing.</exception>
    /// <exception cref="DirectoryNotFoundException">The folder of <paramref name="outputPath"/> does not exist.</exception>
    /// <exception cref="StudioExportException">Anything else; the message can be shown to the user.</exception>
    public Task<StudioAudioExportResult> ExportAsync(
        StudioProject project,
        StudioProjectPaths paths,
        string outputPath,
        StudioExportQuality quality,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (!StudioAudioExportPresets.TryGetFormat(outputPath, out var format))
        {
            throw new ArgumentException("An audio export is an .m4a, .mp3 or .wav file.", nameof(outputPath));
        }

        RequireExportable(project, format);
        var job = new StudioAudioExportJob(project, paths, outputPath, format, quality, progress, cancellationToken);
        return StudioWorker.Run("Tiny Clips Studio audio export", job.Run, cancellationToken);
    }

    /// <summary>
    /// Throws <see cref="StudioProjectInvalidException"/> with a sentence for the user when the
    /// project cannot have its sound exported in <paramref name="format"/>: nothing is recorded
    /// yet, everything is muted, or the sound is too long for a WAV file. Opens no files.
    /// </summary>
    public static void RequireExportable(StudioProject project, StudioAudioExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (StudioEditorModel.IsPlanOnlyProject(project))
            throw new StudioProjectInvalidException("Record a segment of the plan before exporting.");
        if (project.SchemaVersion >= 2) _ = StudioTimelineProjection.Map(project);
        if (!StudioAudioExportPresets.HasSound(project))
            throw new StudioProjectInvalidException(StudioAudioExportPresets.NoSoundMessage);
        if (format == StudioAudioExportFormat.Wav && !StudioAudioExportPresets.WavFits(SampleCount(project)))
            throw new StudioProjectInvalidException(StudioAudioExportPresets.WavTooLongMessage);
    }

    /// <summary>
    /// How many 48 kHz samples the sound of the project has: what is kept of it, ended as the
    /// MP4 export ends its AAC track next to the video frames (<see cref="StudioRenderingMath.AudioSampleCount"/>).
    /// </summary>
    internal static long SampleCount(StudioProject project)
    {
        var rate = StudioRenderingMath.FrameRate(project.Sources.Screen.FrameRate);
        var duration = StudioTimelineProjection.Duration(project);
        if (!double.IsFinite(duration) || duration <= 0) return 0;
        var frames = StudioRenderingMath.CheckedFrameCount(duration, rate.FramesPerSecond);
        return StudioRenderingMath.AudioSampleCount(KeptSamples(project), frames, rate, StudioAudioExportPresets.SampleRate);
    }

    // What the audio source of the MP4 export counts as its kept samples, at 48 kHz.
    private static long KeptSamples(StudioProject project)
    {
        const int rate = StudioAudioExportPresets.SampleRate;
        if (project.SchemaVersion >= 2)
            return StudioRenderingMath.SecondsToSamples(StudioTimelineProjection.Map(project).Duration, rate);
        if (StudioSound.HasVoiceCleanup(project.Audio))
            return StudioRenderingMath.SecondsToSamples(
                StudioTimelineProjection.Map(StudioTimelineEditing.ToTimelineProject(project)).Duration, rate);
        return StudioRenderingMath.BuildAudioPlan(project, rate).TotalSamples;
    }
}

/// <summary>Takes interleaved 16-bit PCM at 48 kHz stereo and writes it to a file.</summary>
internal interface IStudioAudioFileWriter : IDisposable
{
    void Write(ReadOnlySpan<byte> pcm, long startSample);

    /// <summary>Completes the file. Without it the file is not valid.</summary>
    void Finish();
}

/// <summary>One audio export, start to finish, on the worker thread.</summary>
internal sealed class StudioAudioExportJob
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(50);
    private static readonly StudioAudioFormat Format = new(StudioAudioExportPresets.SampleRate, StudioAudioExportPresets.Channels);

    private readonly StudioProject _project;
    private readonly StudioProjectPaths _paths;
    private readonly string _outputPath;
    private readonly StudioAudioExportFormat _format;
    private readonly StudioExportQuality _quality;
    private readonly IProgress<double>? _progress;
    private readonly CancellationToken _cancellationToken;
    private double _reported = -1;

    public StudioAudioExportJob(
        StudioProject project,
        StudioProjectPaths paths,
        string outputPath,
        StudioAudioExportFormat format,
        StudioExportQuality quality,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        _project = project;
        _paths = paths;
        _outputPath = outputPath;
        _format = format;
        _quality = quality;
        _progress = progress;
        _cancellationToken = cancellationToken;
    }

    public StudioAudioExportResult Run()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var outputPath = Path.GetFullPath(_outputPath);
        var folder = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"The folder to export to does not exist: {folder}");
        }

        if (File.Exists(outputPath) || Directory.Exists(outputPath))
        {
            throw new IOException($"{Path.GetFileName(outputPath)} already exists. Choose a new filename.");
        }

        var screenPath = StudioSourceFiles.Screen(_project, _paths);
        if (_project.SchemaVersion >= 2)
        {
            StudioSourceFiles.RequireTimeline(_project, _paths);
        }
        else
        {
            StudioSourceFiles.Require(screenPath, "screen recording");
        }

        // The same frames as the MP4 export, so the sound ends where that video's track does.
        var rate = StudioRenderingMath.FrameRate(_project.Sources.Screen.FrameRate);
        var frames = StudioRenderingMath.BuildFramePlan(_project, rate.FramesPerSecond).Count;
        var bitrate = StudioAudioExportPresets.Bitrate(_format, _quality);
        var temporaryPath = StudioRenderingMath.TemporaryOutputPath(outputPath);
        try
        {
            long samples;
            using (StudioMediaFoundation.Startup())
            {
                samples = Encode(screenPath, temporaryPath, frames, rate, bitrate);
            }

            // A cancel that arrives after the last sample still must not leave a file.
            _cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputPath, overwrite: false);
            Report(1);
            return new StudioAudioExportResult(
                outputPath,
                _format,
                bitrate is null ? null : _quality,
                bitrate,
                samples,
                Format.SampleRate,
                Format.Channels);
        }
        catch (Exception ex)
        {
            StudioSourceFiles.DeleteQuietly(temporaryPath);
            if (Translate(ex, outputPath) is { } translated)
            {
                throw translated;
            }

            throw;
        }
    }

    private long Encode(string screenPath, string temporaryPath, int frames, StudioFrameRate rate, int? bitrate)
    {
        StudioTimelineAudio? timelineAudio = null;
        StudioAudioMixSource? audio = null;
        IStudioAudioFileWriter? writer = null;
        try
        {
            // What the MP4 export mixes (StudioExportJob.RunAttempt), always at 48 kHz stereo.
            StudioAudioPump pump;
            long samples;
            if (_project.SchemaVersion >= 2 || StudioSound.HasVoiceCleanup(_project.Audio))
            {
                timelineAudio = new StudioTimelineAudio(_project, _paths, _cancellationToken);
                samples = timelineAudio.HasAudio
                    ? StudioRenderingMath.AudioSampleCount(timelineAudio.TotalSamples, frames, rate, Format.SampleRate)
                    : 0;
                RequireSound(samples);
                writer = Open(temporaryPath, samples, bitrate);
                var sink = writer;
                pump = new StudioAudioPump(timelineAudio, [new StudioAudioSampleRange(0, samples, 0)], Format.BlockAlign,
                    (pcm, start) => sink.Write(pcm, start), samples);
            }
            else
            {
                audio = _project.Audio.Muted
                    ? null
                    : StudioAudioMixSource.TryOpen(screenPath, "screen recording", _project.Sources.Screen.Duration, Format);
                var audioPlan = audio is null ? null : StudioRenderingMath.BuildAudioPlan(_project, Format.SampleRate);
                samples = audioPlan is null
                    ? 0
                    : StudioRenderingMath.AudioSampleCount(audioPlan.TotalSamples, frames, rate, Format.SampleRate);
                RequireSound(samples);
                writer = Open(temporaryPath, samples, bitrate);
                var sink = writer;
                var gain = new StudioPcmGain(_project.Audio.Volume, Format.BitsPerSample);
                pump = new StudioAudioPump(audio!, StudioRenderingMath.LimitAudioRanges(audioPlan!.Ranges, samples), Format.BlockAlign,
                    (pcm, start) => sink.Write(gain.Apply(pcm), start), samples);
            }

            var lastProgress = Stopwatch.GetTimestamp();
            while (!pump.Done)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                pump.PumpTo(pump.OutputSamples + Format.SampleRate, _cancellationToken);
                if (Stopwatch.GetElapsedTime(lastProgress) >= ProgressInterval)
                {
                    lastProgress = Stopwatch.GetTimestamp();

                    // The last part is moving the file into place.
                    Report(0.99 * pump.OutputSamples / Math.Max(1, pump.TotalSamples));
                }
            }

            writer.Finish();
            return samples;
        }
        finally
        {
            writer?.Dispose();
            audio?.Dispose();
            timelineAudio?.Dispose();
        }
    }

    private void RequireSound(long samples)
    {
        if (samples <= 0)
        {
            throw new StudioProjectInvalidException(StudioAudioExportPresets.NoSoundMessage);
        }

        if (_format == StudioAudioExportFormat.Wav && !StudioAudioExportPresets.WavFits(samples))
        {
            throw new StudioProjectInvalidException(StudioAudioExportPresets.WavTooLongMessage);
        }
    }

    private IStudioAudioFileWriter Open(string path, long samples, int? bitrate) => _format == StudioAudioExportFormat.Wav
        ? new StudioWavFileWriter(path, samples)
        : StudioAudioFileEncoder.Create(path, _format, bitrate!.Value);

    /// <summary>Progress only moves forward.</summary>
    private void Report(double value)
    {
        if (_progress is not null && value > _reported)
        {
            _reported = value;
            _progress.Report(value);
        }
    }

    /// <summary>A failure as something to show the user, or null to let the exception through as it is.</summary>
    private Exception? Translate(Exception exception, string outputPath)
    {
        if (exception is OperationCanceledException or FileNotFoundException or DirectoryNotFoundException
            or StudioExportException or StudioProjectInvalidException or InvalidOperationException)
        {
            return null;
        }

        for (var inner = exception; inner is not null; inner = inner.InnerException)
        {
            if (inner.HResult == StudioMediaFoundation.DiskFull)
            {
                return new StudioExportException("There is not enough free space on the disk to finish the export.", exception);
            }
        }

        var label = StudioAudioExportPresets.Label(_format);
        return exception switch
        {
            IOException or UnauthorizedAccessException => new StudioExportException($"The audio could not be saved to {outputPath}. {exception.Message}", exception),
            SharpGenException => new StudioExportException($"The sound could not be encoded as {label} on this PC ({StudioMediaFoundation.Describe(exception)}).", exception),
            _ => new StudioExportException($"The audio export failed ({StudioMediaFoundation.Describe(exception)}).", exception),
        };
    }
}

/// <summary>
/// An M4A (AAC-LC in MPEG-4) or MP3 file written by Media Foundation's sink writer, from 48 kHz
/// stereo PCM. The container is named explicitly, so the path may have any extension.
/// </summary>
internal sealed class StudioAudioFileEncoder : IStudioAudioFileWriter
{
    // MFTranscodeContainerType_MP3 and MFAudioFormat_MP3.
    private static readonly Guid Mp3Container = new("E438B912-83F1-4DE6-9E3A-9FFBC6DD24D1");
    private static readonly Guid Mp3Subtype = new("00000055-0000-0010-8000-00AA00389B71");

    private readonly IMFSinkWriter _writer;
    private readonly int _stream;
    private bool _finished;
    private bool _disposed;

    private StudioAudioFileEncoder(IMFSinkWriter writer, int stream)
    {
        _writer = writer;
        _stream = stream;
    }

    public static StudioAudioFileEncoder Create(string path, StudioAudioExportFormat format, int bitrate)
    {
        if (format == StudioAudioExportFormat.Wav)
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "WAV is not encoded.");
        }

        const int rate = StudioAudioExportPresets.SampleRate;
        const int channels = StudioAudioExportPresets.Channels;
        IMFSinkWriter? writer = null;
        try
        {
            using var attributes = MediaFactory.MFCreateAttributes(1);
            attributes.Set(TranscodeAttributeKeys.TranscodeContainertype,
                format == StudioAudioExportFormat.M4a ? TranscodeContainerTypeGuids.Mpeg4 : Mp3Container);
            writer = MediaFactory.MFCreateSinkWriterFromURL(path, null!, attributes);

            using var output = MediaFactory.MFCreateMediaType();
            output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            output.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)rate);
            output.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)channels);
            output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(bitrate / 8));
            if (format == StudioAudioExportFormat.M4a)
            {
                output.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
                output.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
                output.Set(MediaTypeAttributeKeys.AacPayloadType, 0u);
                output.Set(MediaTypeAttributeKeys.AacAudioProfileLevelIndication, 0x29u);
            }
            else
            {
                output.Set(MediaTypeAttributeKeys.Subtype, Mp3Subtype);
                output.Set(MediaTypeAttributeKeys.AudioBlockAlignment, 1u);
            }

            var stream = writer.AddStream(output);

            using var input = MediaFactory.MFCreateMediaType();
            input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            input.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
            input.Set(MediaTypeAttributeKeys.AudioBitsPerSample, (uint)StudioAudioExportPresets.BitsPerSample);
            input.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)rate);
            input.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)channels);
            input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)StudioAudioExportPresets.BlockAlign);
            input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(StudioAudioExportPresets.BlockAlign * rate));
            input.Set(MediaTypeAttributeKeys.AllSamplesIndependent, 1u);
            writer.SetInputMediaType(stream, input, null!);
            writer.BeginWriting();

            var encoder = new StudioAudioFileEncoder(writer, stream);
            writer = null;
            return encoder;
        }
        finally
        {
            writer?.Dispose();
        }
    }

    public void Write(ReadOnlySpan<byte> pcm, long startSample)
    {
        if (pcm.Length == 0)
        {
            return;
        }

        const int rate = StudioAudioExportPresets.SampleRate;
        var samples = pcm.Length / StudioAudioExportPresets.BlockAlign;
        var time = SamplesToTicks(startSample, rate);
        using var sample = CreateMemorySample(pcm, time, SamplesToTicks(startSample + samples, rate) - time);
        _writer.WriteSample(_stream, sample);
    }

    public void Finish()
    {
        if (_finished || _disposed)
        {
            return;
        }

        _finished = true;
        _writer.Finalize();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _writer.Dispose();
    }

    private static long SamplesToTicks(long samples, int sampleRate) =>
        (long)(((Int128)samples * StudioMediaFoundation.TicksPerSecond) / sampleRate);

    private static unsafe IMFSample CreateMemorySample(ReadOnlySpan<byte> data, long time, long duration)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out var pointer, out _, out _);
        try
        {
            data.CopyTo(new Span<byte>((void*)pointer, data.Length));
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.CurrentLength = data.Length;
        var sample = MediaFactory.MFCreateSample();
        try
        {
            sample.AddBuffer(buffer);
            sample.SampleTime = time;
            sample.SampleDuration = duration;
            return sample;
        }
        catch
        {
            sample.Dispose();
            throw;
        }
    }
}

/// <summary>A 16-bit PCM WAV file, 48 kHz stereo, written in order.</summary>
internal sealed class StudioWavFileWriter : IStudioAudioFileWriter
{
    private readonly FileStream _stream;
    private long _dataBytes;
    private bool _finished;

    /// <param name="expectedSamples">The length the header says until <see cref="Finish"/> writes the real one.</param>
    public StudioWavFileWriter(string path, long expectedSamples)
    {
        if (!StudioAudioExportPresets.WavFits(expectedSamples))
        {
            throw new StudioProjectInvalidException(StudioAudioExportPresets.WavTooLongMessage);
        }

        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        _stream.Write(Header(expectedSamples * StudioAudioExportPresets.BlockAlign));
    }

    public void Write(ReadOnlySpan<byte> pcm, long startSample)
    {
        if (_finished)
        {
            throw new InvalidOperationException("The WAV file is already complete.");
        }

        // Every sample arrives once and in order (StudioAudioPump), so a gap would be a bug.
        if (startSample * StudioAudioExportPresets.BlockAlign != _dataBytes)
        {
            throw new InvalidOperationException("The sound arrived out of order.");
        }

        if (_dataBytes + pcm.Length > StudioAudioExportPresets.MaxWavDataBytes)
        {
            throw new StudioProjectInvalidException(StudioAudioExportPresets.WavTooLongMessage);
        }

        _stream.Write(pcm);
        _dataBytes += pcm.Length;
    }

    public void Finish()
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        _stream.Position = 0;
        _stream.Write(Header(_dataBytes));
        _stream.Flush(flushToDisk: true);
    }

    public void Dispose() => _stream.Dispose();

    /// <summary>The 44-byte RIFF header of a 16-bit PCM WAV file at 48 kHz stereo with <paramref name="dataBytes"/> of sound.</summary>
    internal static byte[] Header(long dataBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dataBytes, StudioAudioExportPresets.MaxWavDataBytes);
        const int rate = StudioAudioExportPresets.SampleRate;
        const int align = StudioAudioExportPresets.BlockAlign;
        var header = new byte[StudioAudioExportPresets.WavHeaderBytes];
        var span = header.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)(36 + dataBytes));
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..], StudioAudioExportPresets.Channels);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..], rate);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], rate * align);
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..], align);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..], StudioAudioExportPresets.BitsPerSample);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], (uint)dataBytes);
        return header;
    }
}
