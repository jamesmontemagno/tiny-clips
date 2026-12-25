using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio;

[Flags]
public enum StudioDemoKitOutputs
{
    Video = 1, Subtitles = 2, Loop = 4, Still = 8, Chapters = 16,
}

// This is the entire local preference: no project-specific selection is ever serialized.
public readonly record struct StudioDemoKitPreset(StudioDemoKitOutputs Outputs, int LimitMb, GifFitPriority FitPriority,
    StudioCaptionFormat CaptionFormat)
{
    public const StudioDemoKitOutputs AllOutputs = StudioDemoKitOutputs.Video | StudioDemoKitOutputs.Subtitles |
        StudioDemoKitOutputs.Loop | StudioDemoKitOutputs.Still | StudioDemoKitOutputs.Chapters;
    public static StudioDemoKitPreset Default => new(StudioDemoKitOutputs.Video, 5, GifFitPriority.SharpText, StudioCaptionFormat.Srt);

    public StudioDemoKitPreset Normalize() => new(Outputs & AllOutputs,
        LimitMb is 1 or 2 or 5 or 10 ? LimitMb : Default.LimitMb,
        Enum.IsDefined(FitPriority) ? FitPriority : Default.FitPriority,
        Enum.IsDefined(CaptionFormat) ? CaptionFormat : Default.CaptionFormat);
}

public enum StudioKitItemState { Pending, Writing, Saved, Failed }

public sealed class StudioKitItem(string title, string path, Func<string, CancellationToken, Task<string>> write)
{
    public string Title { get; } = title;
    public string Path { get; } = path;
    public StudioKitItemState State { get; private set; }
    public string? Result { get; private set; }

    internal async Task WriteAsync(CancellationToken token)
    {
        State = StudioKitItemState.Writing;
        try
        {
            Result = await write(Path, token);
            State = StudioKitItemState.Saved;
        }
        catch (Exception ex)
        {
            Result = ex is OperationCanceledException ? "Cancelled before saving." : ex.Message;
            State = StudioKitItemState.Failed;
        }
    }
}

public sealed class StudioDemoKitBatch(IReadOnlyList<StudioKitItem> items)
{
    public IReadOnlyList<StudioKitItem> Items { get; } = items.ToArray();
    public bool IsRunning { get; private set; }
    public bool HasFailed => Items.Any(item => item.State == StudioKitItemState.Failed);

    public async Task RunAsync(bool retryFailed, Action changed, CancellationToken token)
    {
        if (IsRunning) return;
        IsRunning = true;
        try
        {
            var state = retryFailed ? StudioKitItemState.Failed : StudioKitItemState.Pending;
            foreach (var item in Items.Where(item => item.State == state))
            {
                var writing = item.WriteAsync(token);
                changed();
                await writing;
                changed();
            }
        }
        finally
        {
            IsRunning = false;
            changed();
        }
    }
}
