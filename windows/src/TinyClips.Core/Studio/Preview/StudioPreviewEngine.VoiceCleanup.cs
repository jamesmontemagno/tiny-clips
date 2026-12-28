using System.Diagnostics;
using NAudio.Wave;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Studio.Preview;

public sealed partial class StudioPreviewEngine
{
    private WaveOut? _cleanupWave;
    private StudioTimelineAudio? _cleanupSource;
    private StudioProject? _cleanupBasis;
    private IDisposable? _cleanupMediaFoundation;

    internal void UpdateVoiceCleanup(StudioProject project) =>
        Volatile.Read(ref _cleanupSource)?.UpdateAudioSettings(project);

    // The single-recording preview keeps its source-time video clock; only sound is replaced.
    // The transport lock keeps the replacement wave aligned on resume, seek and pause.
    private void PrepareCleanupSound(StudioProject project)
    {
        if (_forceMuted || !StudioSound.HasVoiceCleanup(project.Audio)) return;
        _clips[0].Player.IsMuted = true;
        _appliedProjectMuted = true;
        _cleanupBasis = project;
        _cleanupMediaFoundation = StudioMediaFoundation.Startup();
        try
        {
            var source = new StudioTimelineAudio(project, _cleanupPaths, CancellationToken.None, sourceClock: true);
            Volatile.Write(ref _cleanupSource, source);
            if (!source.HasAudio) return;
            source.Seek(StudioRenderingMath.SecondsToSamples(_controller.Position.TotalSeconds, source.Format.SampleRate));
            _cleanupWave = new WaveOut { BufferMilliseconds = 50, NumberOfBuffers = 2 };
            _cleanupWave.PlaybackStopped += (_, args) =>
            {
                if (args.Exception is { } error)
                    Post(new(SignalKind.CleanupFailed, 0, Stopwatch.GetTimestamp(),
                        Message: $"Studio voice cleanup could not play: {error.Message}", Error: error));
            };
            _cleanupWave.Init(new StudioTimelinePreview.WaveSource(source, source.Format));
            if (_zeroVolume) _cleanupWave.Volume = 0;
        }
        catch
        {
            StopCleanupSound();
            throw;
        }
    }

    private void StopCleanupSound()
    {
        _cleanupWave?.Dispose();
        _cleanupWave = null;
        _cleanupBasis = null;
        Interlocked.Exchange(ref _cleanupSource, null)?.Dispose();
        _cleanupMediaFoundation?.Dispose();
        _cleanupMediaFoundation = null;
    }
}
