namespace TinyClips.Core.Editing;

/// <summary>Stages an encoded snapshot beside its destination, then commits the complete file.</summary>
public static class ScreenshotExportFile
{
    private static readonly SemaphoreSlim NewExportGate = new(1, 1);

    public static async Task<string> WriteNewAsync(
        string path, Func<string, CancellationToken, Task> encode, CancellationToken cancellationToken,
        Action? validateCommit = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(encode);
        cancellationToken.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var temporaryPath = TemporaryPath(path);
        try
        {
            // Editor validation and publication must run together on the editor's context.
            await encode(temporaryPath, cancellationToken).ConfigureAwait(validateCommit is not null);
            await NewExportGate.WaitAsync(cancellationToken).ConfigureAwait(validateCommit is not null);
            try
            {
                for (var suffix = 1; ; suffix++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    validateCommit?.Invoke();
                    var candidate = suffix == 1 ? path : Path.Combine(directory, $"{stem} {suffix}{extension}");
                    try
                    {
                        File.Move(temporaryPath, candidate, overwrite: false);
                        return candidate;
                    }
                    catch (IOException) when (File.Exists(candidate))
                    {
                    }
                }
            }
            finally
            {
                NewExportGate.Release();
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static Task WriteAsync(
        string path, Func<string, CancellationToken, Task> encode, CancellationToken cancellationToken) =>
        TryReplaceAsync(path, encode, static () => true, cancellationToken);

    /// <summary>
    /// Stages the file, then replaces <paramref name="path"/> only if <paramref name="canReplace"/> still
    /// holds. Returns false, leaving the existing file untouched, when it does not.
    /// </summary>
    public static async Task<bool> TryReplaceAsync(string path, Func<string, CancellationToken, Task> encode,
        Func<bool> canReplace, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(encode);
        ArgumentNullException.ThrowIfNull(canReplace);
        cancellationToken.ThrowIfCancellationRequested();
        var temporaryPath = TemporaryPath(path);
        try
        {
            await encode(temporaryPath, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!canReplace()) return false;
            File.Move(temporaryPath, path, overwrite: true);
            return true;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    internal static string TemporaryPath(string path) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".tinyclips-export-{Guid.NewGuid():N}.tmp");
}
