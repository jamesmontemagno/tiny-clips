using System.Diagnostics;

namespace TinyClips.App;

internal sealed class ClipboardPublisher(
    Action flush,
    Func<uint> readSequence,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    Action<string>? report = null)
{
    private const int ClipboardBusy = unchecked((int)0x800401D0);
    private long _request;

    public long BeginCopy() => Interlocked.Increment(ref _request);

    public async Task PublishAsync(
        long request, Action setContent, CancellationToken cancellationToken = default,
        Action? ensureCurrent = null)
    {
        var started = Stopwatch.GetTimestamp();
        var attempt = 1;
        var stage = "SetContent";
        var lastBusyStage = stage;
        var contentSet = false;
        var sequence = readSequence();
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (request != Interlocked.Read(ref _request))
                    throw new InvalidOperationException("Clipboard copy was superseded by a newer copy.");
                ensureCurrent?.Invoke();
                if (attempt > 1 && readSequence() != sequence)
                    throw new InvalidOperationException("Clipboard content changed while the copy was waiting to retry.");

                try
                {
                    if (!contentSet)
                    {
                        stage = "SetContent";
                        setContent();
                        contentSet = true;
                        sequence = readSequence();
                    }

                    stage = "Flush";
                    flush();
                    if (attempt > 1)
                        Report("recovered", lastBusyStage, ClipboardBusy);
                    return;
                }
                catch (Exception ex) when (ex.HResult == ClipboardBusy && attempt < 5)
                {
                    lastBusyStage = stage;
                }

                // Native clipboard calls must stay on the owning UI thread across retry waits.
                await (delay ?? Task.Delay)(TimeSpan.FromMilliseconds(50 << (attempt - 1)), cancellationToken);
                attempt++;
            }
        }
        catch (Exception ex)
        {
            Report("failed", stage, ex.HResult);
            throw;
        }

        void Report(string outcome, string operation, int hresult) =>
            report?.Invoke($"{outcome}; stage={operation}; attempts={attempt}; " +
                $"elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}; HRESULT=0x{hresult:X8}");
    }
}
