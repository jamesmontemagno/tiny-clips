namespace TinyClips.Core.Capture;

/// <summary>Delivery belongs to this one shot, never to the next capture or a global preference.</summary>
public static class SingleScreenshot
{
    public static async Task DeliverAsync(Func<Task<CapturedFrame>> acquire,
        Func<CapturedFrame, Task> present, Action<CapturedFrame>? privateSink, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var frame = await acquire();
        token.ThrowIfCancellationRequested();
        if (privateSink is not null) privateSink(frame);
        else await present(frame);
    }
}
