using System.Diagnostics;
using System.Threading.Channels;
using TinyClips.Core.Services;

namespace TinyClips.Core.Capture;

/// <summary>
/// Lightweight latency instrumentation for the capture flow (hotkey → picker → overlay →
/// capture → editor/recorder). Each <see cref="Mark"/> records the elapsed time since
/// <see cref="Begin"/> and since the previous mark, so transitions that feel laggy can be
/// measured instead of guessed. Output goes to <see cref="Debug"/> always, and additionally to
/// <c>%LOCALAPPDATA%\TinyClips\Temp\capture-flow-trace.log</c> when the
/// <c>TINYCLIPS_CAPTURE_TRACE</c> environment variable is set (or in DEBUG builds), so packaged
/// builds can be profiled without a debugger. All I/O is best-effort and never throws.
/// </summary>
public static class CaptureFlowTrace
{
    private const int QueueCapacity = 256;
    private static readonly object Gate = new();
    private static readonly Channel<string>? FileLog = ResolveFileLogging() ? StartFileLog() : null;
    private static long _flowStart;
    private static long _lastMark;
    private static string _flowName = string.Empty;

    private static bool ResolveFileLogging()
    {
#if DEBUG
        return true;
#else
        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TINYCLIPS_CAPTURE_TRACE"));
#endif
    }

    /// <summary>Starts a new timed flow (e.g. "screenshot", "video"). Resets the clock.</summary>
    public static void Begin(string flowName)
    {
        lock (Gate)
        {
            _flowName = flowName;
            _flowStart = Stopwatch.GetTimestamp();
            _lastMark = _flowStart;
            Write($"[{flowName}] begin");
        }
    }

    /// <summary>Records a named point in the current flow with total and delta elapsed time.</summary>
    public static void Mark(string label)
    {
        lock (Gate)
        {
            var now = Stopwatch.GetTimestamp();
            if (_flowStart == 0)
            {
                _flowStart = now;
                _lastMark = now;
            }

            var totalMs = Stopwatch.GetElapsedTime(_flowStart, now).TotalMilliseconds;
            var deltaMs = Stopwatch.GetElapsedTime(_lastMark, now).TotalMilliseconds;
            _lastMark = now;
            Write($"[{_flowName}] +{deltaMs,7:F1} ms  (t={totalMs,8:F1} ms)  {label}");
        }
    }

    private static void Write(string line)
    {
        Debug.WriteLine($"CaptureFlowTrace {line}");
        if (FileLog is not null && !FileLog.Writer.TryWrite($"{DateTimeOffset.Now:HH:mm:ss.fff}  {line}"))
        {
            Debug.WriteLine("CaptureFlowTrace file queue full; skipped trace entry.");
        }
    }

    // Timestamp on the caller, but never make the picker wait for disk I/O between frames.
    private static Channel<string> StartFileLog()
    {
        var log = Channel.CreateBounded<string>(new BoundedChannelOptions(QueueCapacity) { SingleReader = true });
        _ = Task.Run(async () =>
        {
            var batch = new List<string>();
            while (await log.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                batch.Clear();
                while (batch.Count < QueueCapacity && log.Reader.TryRead(out var entry))
                {
                    batch.Add(entry);
                }
                try
                {
                    var path = Path.Combine(TinyClipsTemporaryFiles.EnsureDirectoryExists(), "capture-flow-trace.log");
                    File.AppendAllLines(path, batch);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine($"CaptureFlowTrace file write failed: {ex.Message}");
                }
            }
        });
        return log;
    }
}
