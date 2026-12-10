using System.Security.Cryptography;
using SkiaSharp;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Studio;

/// <summary>Copies an image the user chose into a Studio project folder for the canvas background.</summary>
public static class StudioBackgroundImageImporter
{
    public const string FileNamePrefix = "background-";

    /// <summary>
    /// Checks that <paramref name="sourcePath"/> is a still PNG, JPEG, or WebP image of 32
    /// megapixels or less and copies it into <paramref name="projectDirectory"/>. The copy is
    /// named after its content, so choosing the same image again reuses it, and a copy an undo
    /// may still point at is never overwritten with something else. Returns the plain file name.
    /// </summary>
    public static string Import(string sourcePath, string projectDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        if (!Directory.Exists(projectDirectory))
            throw new DirectoryNotFoundException("The Studio project folder is missing.");

        SKEncodedImageFormat format;
        using (var validation = File.OpenRead(sourcePath))
        {
            format = ScreenshotBackgroundDecoder.Validate(validation, cancellationToken);
        }

        string hash;
        using (var hashing = File.OpenRead(sourcePath))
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
        if (File.Exists(destination))
            return fileName;

        var staging = Path.Combine(projectDirectory, $".{fileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(sourcePath, staging);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(staging, destination);
            }
            catch (IOException) when (File.Exists(destination))
            {
                // Another import of the same image finished first; its copy has the same bytes.
            }
        }
        finally
        {
            if (File.Exists(staging))
                File.Delete(staging);
        }

        return fileName;
    }
}
