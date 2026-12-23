namespace TinyClips.Core.Services.ClipsLibrary;

public static class ClipRecycling
{
    /// <summary>
    /// Moves each clip to the Recycle Bin and forgets its tags, notes and favorite. A clip that
    /// could not be moved keeps both its file and its metadata. Returns the paths that were moved.
    /// </summary>
    public static IReadOnlyList<string> MoveToRecycleBin(IEnumerable<string> paths, IRecycleBin recycleBin, IClipMetadataStore metadata)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(recycleBin);
        ArgumentNullException.ThrowIfNull(metadata);

        var moved = new List<string>();
        foreach (var path in paths)
        {
            bool gone;
            try
            {
                gone = recycleBin.TryMove(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                gone = false;
            }

            if (!gone)
            {
                continue;
            }

            metadata.Remove(path);
            moved.Add(path);
        }

        return moved;
    }
}
