using System.Security.Cryptography;
using TinyClips.Core.Studio.Rendering;
using SkiaSharp;

namespace TinyClips.Core.Studio;

/// <summary>Copies a validated still image into a Studio working folder under a content-addressed name.</summary>
public static class StudioAnnotationImageImporter
{
    private const int MaximumPixels = 32_000_000;
    internal const long MaximumFileBytes = 128 * 1024 * 1024;
    private const int DecodeMaxSide = 4096;

    /// <summary>The file types an image annotation can be made from.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".png", ".jpg", ".jpeg", ".webp"];

    public static StudioOverlaySource Import(string sourcePath, string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var source = Path.GetFullPath(sourcePath);
        var directory = Path.GetFullPath(projectDirectory);
        if (StudioProjectFolder.IsLink(source) || StudioProjectFolder.IsLink(directory)
            || !Directory.Exists(directory) || !File.Exists(source))
        {
            throw new IOException("The chosen image or Studio project folder is unavailable.");
        }

        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (!Extensions.Contains(extension))
        {
            throw new InvalidDataException("Choose a PNG, JPEG, or WebP still image.");
        }
        var info = new FileInfo(source);
        if (info.Length <= 0 || info.Length > MaximumFileBytes)
        {
            throw new InvalidDataException("The image must be smaller than 128 MB.");
        }
        int originalWidth;
        int originalHeight;
        using (var codec = SKCodec.Create(source))
        {
            if (codec is null || codec.FrameCount > 1 || codec.Info.Width <= 0 || codec.Info.Height <= 0
                || codec.Info.Width > MaximumPixels / codec.Info.Height)
            {
                throw new InvalidDataException("The image is damaged or larger than 32 megapixels.");
            }

            originalWidth = codec.Info.Width;
            originalHeight = codec.Info.Height;
            if ((int)codec.EncodedOrigin is >= 5 and <= 8)
            {
                (originalWidth, originalHeight) = (originalHeight, originalWidth);
            }
        }
        if (!StudioBackgroundImage.TryDecode(source, DecodeMaxSide, out var pixels, out var width, out var height)
            || width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
        {
            throw new InvalidDataException("The image is damaged or uses a format Windows Studio cannot decode.");
        }

        using var input = File.OpenRead(source);
        var digest = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        var outputExtension = extension is ".jpeg" ? ".jpg" : extension;
        var name = $"annotation-{digest[..16]}{outputExtension}";
        var destination = Path.Combine(directory, name);
        if (!File.Exists(destination))
        {
            var staging = Path.Combine(directory, $".{name}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.Copy(source, staging);
                try
                {
                    File.Move(staging, destination);
                }
                catch (IOException) when (File.Exists(destination))
                {
                    // A concurrent import may have installed the same content first.
                }
            }
            finally
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
        }
        using (var installed = File.OpenRead(destination))
        {
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(installed), Convert.FromHexString(digest)))
            {
                throw new IOException("An image file already exists with the imported image's name but different contents.");
            }
        }

        return new StudioOverlaySource
        {
            Id = Guid.NewGuid().ToString("D"),
            File = name,
            Width = originalWidth,
            Height = originalHeight,
        };
    }
}
