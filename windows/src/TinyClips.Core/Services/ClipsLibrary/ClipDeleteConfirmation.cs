namespace TinyClips.Core.Services.ClipsLibrary;

/// <summary>What the user answered when asked whether to delete clips.</summary>
/// <param name="Confirmed">They chose to delete.</param>
/// <param name="DontAskAgain">"Don't ask again" was checked.</param>
public readonly record struct ClipDeleteAnswer(bool Confirmed, bool DontAskAgain);

public static class ClipDeleteConfirmation
{
    public static string Title(string fileName) => $"Move \u201C{fileName}\u201D to the Recycle Bin?";

    public static string Title(int count) =>
        count == 1 ? "Move 1 clip to the Recycle Bin?" : $"Move {count} clips to the Recycle Bin?";

    public static string Message(int count) =>
        count == 1 ? "You can restore it from the Recycle Bin." : "You can restore them from the Recycle Bin.";

    /// <summary>
    /// Asks with <paramref name="confirmAsync"/> only while Confirm delete is on. Choosing to
    /// delete with "Don't ask again" checked turns Confirm delete off; cancelling never changes it,
    /// so a box checked by accident does not make the next delete silent.
    /// </summary>
    public static async Task<bool> ApproveAsync(IClipsLibrarySettings settings, Func<Task<ClipDeleteAnswer>> confirmAsync)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(confirmAsync);
        if (!settings.ConfirmDelete)
        {
            return true;
        }

        var answer = await confirmAsync();
        if (answer.Confirmed && answer.DontAskAgain)
        {
            settings.ConfirmDelete = false;
        }

        return answer.Confirmed;
    }
}
