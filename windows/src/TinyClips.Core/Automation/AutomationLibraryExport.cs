namespace TinyClips.Core.Automation;

/// <summary>Destination rules for <c>library.export</c>.</summary>
public static class AutomationLibraryExport
{
    /// <summary>
    /// Returns the full destination path: a new file directly inside one of the capture folders,
    /// with the source's extension, that is not the source itself.
    /// </summary>
    public static string DestinationPath(string? outputPath, string sourcePath, IEnumerable<string> captureFolders)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(captureFolders);
        if (string.IsNullOrWhiteSpace(outputPath) || !Path.IsPathFullyQualified(outputPath)
            || outputPath.StartsWith(@"\\?\", StringComparison.Ordinal) || outputPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw Invalid();
        }

        string full;
        try
        {
            full = Path.GetFullPath(outputPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw Invalid();
        }

        var name = Path.GetFileName(full);
        var extension = Path.GetExtension(sourcePath);
        var directory = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(extension)
            || !string.Equals(Path.GetExtension(full), extension, StringComparison.OrdinalIgnoreCase)
            || name.Length == extension.Length
            || directory is null
            || !captureFolders.Any(folder => !string.IsNullOrWhiteSpace(folder) && string.Equals(
                directory, Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase)))
        {
            throw Invalid();
        }

        if (string.Equals(full, Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase)
            || File.Exists(full) || Directory.Exists(full))
        {
            throw new AutomationException(AutomationErrorCodes.Conflict,
                "The export destination already exists; choose a new filename.");
        }

        return full;
    }

    private static AutomationException Invalid() => new(AutomationErrorCodes.InvalidParams,
        "outputPath must be a new file directly inside the configured screenshot, video, or GIF folder, with the capture's file extension.");
}
