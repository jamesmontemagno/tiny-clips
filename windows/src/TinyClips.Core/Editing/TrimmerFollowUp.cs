namespace TinyClips.Core.Editing;

/// <summary>
/// Decides what a closing trimmer finalizes. Each trimmer passes its own source, so a newer
/// trimmer opened in the meantime can never redirect another window's follow-up.
/// </summary>
public static class TrimmerFollowUp
{
    /// <summary>
    /// The file to copy, reveal and announce: a new copy when the trimmer made one, otherwise the
    /// source of a fresh capture. A reopened recent capture was announced already, so it gets none.
    /// </summary>
    public static string? PathToFinalize(string sourcePath, string? newCopyPath, bool isRecentCapture)
    {
        if (!string.IsNullOrEmpty(newCopyPath))
        {
            return newCopyPath;
        }

        return isRecentCapture || string.IsNullOrEmpty(sourcePath) ? null : sourcePath;
    }
}
