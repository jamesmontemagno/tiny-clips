using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace TinyClips.App;

internal sealed class ClipboardPublisher(
    Action flush,
    Func<uint> readSequence,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    Action<string>? report = null)
{
    internal const int ClipboardBusy = unchecked((int)0x800401D0);
    private long _request;

    public long BeginCopy() => Interlocked.Increment(ref _request);

    public async Task PublishAsync(
        long request, Action setContent, Func<Task<bool>> isCurrent, CancellationToken cancellationToken = default,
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
                try
                {
                    var changedDuringVerification = false;
                    if (attempt > 1)
                    {
                        var currentSequence = readSequence();
                        if (!contentSet)
                        {
                            // Before publication we cannot identify another app's clipboard object.
                            if (currentSequence != sequence)
                                throw new InvalidOperationException("Clipboard content changed while the copy was waiting to retry.");
                        }
                        else
                        {
                            stage = "VerifyOwnership";
                            if (!await isCurrent())
                                throw new InvalidOperationException("Clipboard content changed while the copy was waiting to retry.");
                            cancellationToken.ThrowIfCancellationRequested();
                            if (request != Interlocked.Read(ref _request))
                                throw new InvalidOperationException("Clipboard copy was superseded by a newer copy.");
                            ensureCurrent?.Invoke();
                            if (readSequence() != currentSequence)
                            {
                                if (attempt == 5)
                                    throw new InvalidOperationException("Clipboard changed during ownership verification.");
                                changedDuringVerification = true;
                            }
                        }
                    }

                    if (!changedDuringVerification)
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

internal sealed class ClipboardPublicationIdentity : IDisposable
{
    // A private format identifies the published package even when delayed rendering changes its sequence.
    internal const string Format = "application/x-tinyclips-clipboard-publication";
    private readonly byte[] _id = Guid.NewGuid().ToByteArray();
    private readonly InMemoryRandomAccessStream _stream = new();

    public static async Task<ClipboardPublicationIdentity> AttachAsync(DataPackage package)
    {
        var identity = new ClipboardPublicationIdentity();
        try
        {
            if (await identity._stream.WriteAsync(identity._id.AsBuffer()) != identity._id.Length)
                throw new IOException("Incomplete clipboard identity write.");
            identity._stream.Seek(0);
            package.SetData(Format, identity._stream);
            return identity;
        }
        catch
        {
            identity.Dispose();
            throw;
        }
    }

    public Task<bool> IsCurrentAsync() => MatchesAsync(Clipboard.GetContent());

    internal async Task<bool> MatchesAsync(DataPackageView content)
    {
        if (!content.Contains(Format))
            return false;
        if (await content.GetDataAsync(Format) is not IRandomAccessStream stream || stream.Size != (ulong)_id.Length)
            return false;
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        if (await reader.LoadAsync((uint)_id.Length) != _id.Length)
            return false;
        var actual = new byte[_id.Length];
        reader.ReadBytes(actual);
        return actual.AsSpan().SequenceEqual(_id);
    }

    public void Dispose() => _stream.Dispose();
}
