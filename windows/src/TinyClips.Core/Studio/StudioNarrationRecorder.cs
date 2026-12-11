using System.Runtime.InteropServices;
using NAudio.Wave;
using TinyClips.Core.Capture;

namespace TinyClips.Core.Studio;

public readonly record struct StudioNarrationLevel(double Seconds, double Peak);

internal static class StudioNarrationRecorder
{
    // WASAPI packet timestamps and the silent picture both advance on this QPC clock.
    internal static async Task WriteAsync(AudioCaptureService mic, string path, double duration,
        Func<int, Task> showCountdown, Action<RecordingTimeline> play, Action<StudioNarrationLevel> progress,
        CancellationToken stop, CancellationToken cancel)
    {
        const int rate = AudioCaptureService.SampleRate;
        var maximum = checked((long)Math.Floor(duration * rate));
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new WaveFileWriter(stream, new WaveFormat(rate, 16, 2));
        cancel.ThrowIfCancellationRequested();
        if (!mic.TryStart(requireAllSources: true)) throw AudioCaptureService.DeviceFailure(false);
        for (var seconds = 3; seconds > 0; seconds--)
        {
            cancel.ThrowIfCancellationRequested();
            await showCountdown(seconds).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(1), cancel).ConfigureAwait(false);
        }
        cancel.ThrowIfCancellationRequested();
        mic.EnsureRequestedSourcesRunning();
        var clock = RecordingTimeline.StartNow();
        mic.BeginTimeline(clock);
        play(clock);
        long written = 0;
        long? end = null;
        double nextUpdate = 0, peak = 0;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var elapsed = clock.Elapsed.TotalSeconds;
            if (!mic.IsMicrophoneCapturing || elapsed - written / (double)rate > 2)
                throw new IOException("The microphone stopped delivering sound. Check the input and try again.");
            var target = Math.Min(maximum, (long)(elapsed * rate));
            if (stop.IsCancellationRequested || target == maximum) end ??= target;
            target = end ?? target;
            var count = (int)Math.Min(target - written, Math.Min(4096, mic.AvailableFrames));
            if (count > 0)
            {
                var bytes = mic.ReadChunk(count) ?? throw new IOException("Could not read the microphone.");
                writer.Write(bytes.AsSpan());
                written += bytes.Length / 4;
                foreach (var sample in MemoryMarshal.Cast<byte, short>(bytes.AsSpan()))
                    peak = Math.Max(peak, Math.Abs((int)sample) / 32768d);
            }
            if (elapsed >= nextUpdate)
            {
                progress(new(Math.Min(duration, elapsed), peak));
                peak = 0;
                nextUpdate = elapsed + 0.08;
            }
            if (end.HasValue && written == target) break;
            if (count == 0) await Task.Delay(10, cancel).ConfigureAwait(false);
        }
        if (written == 0) throw new IOException("No microphone audio was recorded.");
    }
}
