using TinyClips.Core.Services;

namespace TinyClips.Core.Studio;

/// <summary>
/// Where a camera-only take is written before Studio copies it into the project. Each take gets its
/// own folder, so its file keeps a readable name ("Camera take.mp4") without ever colliding.
/// </summary>
public static class StudioCameraTakeFiles
{
    public const string FolderName = "StudioCameraTakes";
    public const string FileName = "Camera take.mp4";

    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(7);

    public static string RootPath => Path.Combine(TinyClipsTemporaryFiles.DirectoryPath, FolderName);

    /// <summary>Reserves a new take folder and returns the path its recording should be written to.</summary>
    public static string NewPath() => NewPath(RootPath);

    public static string NewPath(string root)
    {
        var folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, FileName);
    }

    /// <summary>True when the path is a file that <see cref="NewPath()"/> handed out.</summary>
    public static bool IsTakeFile(string? path) => IsTakeFile(path, RootPath);

    public static bool IsTakeFile(string? path, string root)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            var full = Path.GetFullPath(path);
            var folder = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(folder))
            {
                return false;
            }

            var parent = Path.GetDirectoryName(folder);
            return parent is not null &&
                string.Equals(
                    Path.TrimEndingDirectorySeparator(parent),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileName(full), FileName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Deletes a take's file and its folder. Returns false when something is left behind. Never throws.</summary>
    public static bool Delete(string? path) => Delete(path, RootPath);

    public static bool Delete(string? path, string root)
    {
        if (!IsTakeFile(path, root))
        {
            return false;
        }

        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path!))!;
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes take folders nobody has touched for <see cref="StaleAfter"/>. Returns how many went. Never throws.</summary>
    public static int CleanStale() => CleanStale(RootPath, StaleAfter, DateTime.UtcNow);

    public static int CleanStale(string root, TimeSpan maxAge, DateTime utcNow)
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(root))
            {
                return 0;
            }

            foreach (var folder in new DirectoryInfo(root).EnumerateDirectories())
            {
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0 || utcNow - NewestWrite(folder) < maxAge)
                {
                    continue;
                }

                try
                {
                    folder.Delete(recursive: true);
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // In use or locked; the next take tries again.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return removed;
        }

        return removed;
    }

    private static DateTime NewestWrite(DirectoryInfo folder)
    {
        var newest = folder.LastWriteTimeUtc;
        try
        {
            foreach (var file in folder.EnumerateFiles())
            {
                if (file.LastWriteTimeUtc > newest)
                {
                    newest = file.LastWriteTimeUtc;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.UtcNow;
        }

        return newest;
    }
}
