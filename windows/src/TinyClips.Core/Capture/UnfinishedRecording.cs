using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.Core.Capture;

internal static class UnfinishedRecording
{
    /// <summary>An unreadable size is not proof that the file is empty.</summary>
    public static bool MayHaveData(string path)
    {
        try
        {
            return new FileInfo(path).Length > 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Returns the actual location of the only copy, or null if there was nothing to keep.</summary>
    public static string? Keep(string? path, IClipStorageService storage)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        if (!MayHaveData(path))
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return null;
        }

        try
        {
            // Regular recordings already have their chosen name. Studio's private screen track
            // needs a public name, as does a recording whose unfinished name is already taken.
            var folder = storage.OutputDirectory(CaptureType.Video);
            var destination = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)} (unfinished).mp4");
            if (!string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase) || File.Exists(destination))
            {
                destination = storage.GenerateFilePath(CaptureType.Video, stemSuffix: "(unfinished)");
            }

            File.Move(path, destination);
            return destination;
        }
        catch (Exception ex)
        {
            WebcamDiagnostics.Log($"Could not move the unfinished recording: {ex.GetType().Name}: {ex.Message}");
            return path;
        }
    }
}
