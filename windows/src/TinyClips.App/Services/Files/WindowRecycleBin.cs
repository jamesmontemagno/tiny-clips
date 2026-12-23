using TinyClips.Core.Services;

namespace TinyClips.App.Services.Files;

/// <summary>
/// The Recycle Bin as used from a window: Windows asks, over that window, before deleting a file
/// for good that cannot be recycled.
/// </summary>
internal sealed class WindowRecycleBin(Func<nint> owner) : IRecycleBin
{
    public bool TryMove(string path) =>
        ShellRecycleBin.MoveFile(path, owner(), warnBeforePermanentDelete: true) || !Path.Exists(path);
}
