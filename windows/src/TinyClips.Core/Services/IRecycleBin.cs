namespace TinyClips.Core.Services;

/// <summary>The Windows Recycle Bin, where a deleted capture can be restored from.</summary>
public interface IRecycleBin
{
    /// <summary>
    /// Moves the file at <paramref name="path"/> to the Recycle Bin. Returns true once the file is
    /// no longer there, and false, with the file left in place, when it could not be moved: for
    /// example when another app has it open, or the user declined to delete it permanently from a
    /// drive that has no Recycle Bin.
    /// </summary>
    bool TryMove(string path);
}
