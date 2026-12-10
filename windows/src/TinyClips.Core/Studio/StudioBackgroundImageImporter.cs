using System.Security.Cryptography;
using SkiaSharp;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio;

/// <summary>Copies an image the user chose into a Studio project folder for the canvas background.</summary>
public static class StudioBackgroundImageImporter
{
    public const string FileNamePrefix = "background-";

    /// <summary>Whether <paramref name="fileName"/> has the form of an imported background: <c>background-</c>, 16 hex digits and an image extension.</summary>
    public static bool IsContentFileName(string fileName)
    {
        if (!fileName.StartsWith(FileNamePrefix, StringComparison.Ordinal))
            return false;

        var extension = Path.GetExtension(fileName);
        var hash = Path.GetFileNameWithoutExtension(fileName)[FileNamePrefix.Length..];
        return extension is ".png" or ".jpg" or ".webp"
            && hash.Length == 16
            && hash.All(static c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
    }

    /// <summary>Whether the two files hold the same bytes.</summary>
    public static bool HasSameBytes(string first, string second, CancellationToken cancellationToken = default)
    {
        using var a = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var b = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (a.Length != b.Length)
            return false;

        var left = new byte[81920];
        var right = new byte[81920];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = a.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
            if (count == 0)
                return true;
            b.ReadExactly(right, 0, count);
            if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count)))
                return false;
        }
    }

    /// <summary>
    /// Checks that <paramref name="sourcePath"/> is a still PNG, JPEG, or WebP image of 32
    /// megapixels or less and copies it into <paramref name="projectDirectory"/>. The source is
    /// read once, into a private copy, and that copy is what is checked, named and published, so
    /// a save to the source in the meantime cannot put other bytes under the name. The copy is
    /// named after its content, so choosing the same image again reuses it, and a copy an undo
    /// may still point at is never overwritten with something else. Returns the plain file name.
    /// </summary>
    public static string Import(string sourcePath, string projectDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        if (!Directory.Exists(projectDirectory))
            throw new DirectoryNotFoundException("The Studio project folder is missing.");

        var staging = Path.Combine(projectDirectory, $".{FileNamePrefix}{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(sourcePath, staging);
            cancellationToken.ThrowIfCancellationRequested();

            SKEncodedImageFormat format;
            using (var validation = new FileStream(staging, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                format = ScreenshotBackgroundDecoder.Validate(validation, cancellationToken);
            }

            string hash;
            using (var hashing = new FileStream(staging, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                hash = Convert.ToHexStringLower(SHA256.HashData(hashing))[..16];
            }

            cancellationToken.ThrowIfCancellationRequested();
            var extension = format switch
            {
                SKEncodedImageFormat.Png => ".png",
                SKEncodedImageFormat.Jpeg => ".jpg",
                _ => ".webp",
            };
            var fileName = FileNamePrefix + hash + extension;
            var destination = Path.Combine(projectDirectory, fileName);
            if (!File.Exists(destination))
            {
                try
                {
                    File.Move(staging, destination);
                }
                catch (IOException) when (File.Exists(destination))
                {
                    // Another import of the same image finished first; its copy has the same bytes.
                }
            }

            return fileName;
        }
        finally
        {
            if (File.Exists(staging))
                File.Delete(staging);
        }
    }
}
