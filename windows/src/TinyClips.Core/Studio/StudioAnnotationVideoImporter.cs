using System.Buffers;
using System.Security.Cryptography;
using SharpGen.Runtime;
using TinyClips.Core.Studio.Rendering;
using Vortice.MediaFoundation;

namespace TinyClips.Core.Studio;

/// <summary>
/// Copies a checked video into a Studio working folder under a content-addressed name, for a
/// muted video annotation (section 6.10 of the project format).
/// </summary>
public static class StudioAnnotationVideoImporter
{
    internal const long MaximumFileBytes = 2L * 1024 * 1024 * 1024;
    private const int MaximumSide = 4096;
    private const int CopyPieceBytes = 1024 * 1024;

    /// <summary>The file types the Video… picker offers.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".mp4", ".m4v", ".mov"];

    /// <exception cref="InvalidDataException">The file is not a video Studio can play as an overlay.</exception>
    /// <exception cref="IOException">The file or the project folder is unavailable.</exception>
    public static StudioOverlaySource Import(string sourcePath, string projectDirectory, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var source = Path.GetFullPath(sourcePath);
        var directory = Path.GetFullPath(projectDirectory);
        if (StudioProjectFolder.IsLink(source) || StudioProjectFolder.IsLink(directory)
            || !Directory.Exists(directory) || !File.Exists(source))
        {
            throw new IOException("The chosen video or Studio project folder is unavailable.");
        }

        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (!Extensions.Contains(extension))
        {
            throw new InvalidDataException("Choose an MP4, M4V, or MOV video.");
        }

        var info = new FileInfo(source);
        if (info.Length <= 0 || info.Length > MaximumFileBytes)
        {
            throw new InvalidDataException("The video must be smaller than 2 GB.");
        }

        token.ThrowIfCancellationRequested();
        var (width, height, duration, hasAudio) = Probe(source);
        if (width < 1 || height < 1 || Math.Max(width, height) > MaximumSide)
        {
            throw new InvalidDataException("The video must be no larger than 4096 pixels on its longer side.");
        }

        if (!double.IsFinite(duration) || duration <= 0)
        {
            throw new InvalidDataException("The video does not say how long it is.");
        }

        var staging = Path.Combine(directory, $".annotation-video-{Guid.NewGuid():N}.tmp");
        try
        {
            var digest = CopyAndHash(source, staging, token);
            var name = $"annotation-{Convert.ToHexString(digest).ToLowerInvariant()[..16]}{extension}";
            var destination = Path.Combine(directory, name);
            if (!File.Exists(destination))
            {
                try
                {
                    File.Move(staging, destination);
                }
                catch (IOException) when (File.Exists(destination))
                {
                    // A concurrent import may have installed the same content first.
                }
            }

            if (File.Exists(staging))
            {
                using var installed = File.OpenRead(destination);
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(installed), digest))
                {
                    throw new IOException("A video file already exists with the imported video's name but different contents.");
                }
            }

            return new StudioOverlaySource
            {
                Id = Guid.NewGuid().ToString("D"),
                Kind = StudioOverlaySourceKind.Video,
                File = name,
                Width = width,
                Height = height,
                Duration = duration,
                HasAudio = hasAudio,
            };
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }

    // Decodes one frame of the first video stream, and reads the upright size, the length and
    // whether there is a sound track (which an overlay never plays).
    private static (int Width, int Height, double Duration, bool HasAudio) Probe(string path)
    {
        try
        {
            var video = MediaFileProbe.Probe(path, requireDecodableFrame: true);
            var sideways = video.RotationDegrees is 90 or 270;
            return (sideways ? video.Height : video.Width, sideways ? video.Width : video.Height, video.Duration, HasAudioStream(path));
        }
        catch (SharpGenException ex)
        {
            throw new InvalidDataException("The video is damaged or uses a format Windows cannot decode.", ex);
        }
    }

    private static bool HasAudioStream(string path)
    {
        using var startup = StudioMediaFoundation.Startup();
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null!);
        try
        {
            using var audio = reader.GetNativeMediaType(SourceReaderIndex.FirstAudioStream, 0);
            return true;
        }
        catch (SharpGenException)
        {
            return false;
        }
    }

    private static byte[] CopyAndHash(string source, string target, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = ArrayPool<byte>.Shared.Rent(CopyPieceBytes);
            try
            {
                long total = 0;
                int read;
                while ((read = input.Read(buffer, 0, CopyPieceBytes)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    total += read;
                    if (total > MaximumFileBytes)
                    {
                        throw new InvalidDataException("The video must be smaller than 2 GB.");
                    }

                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        return hash.GetHashAndReset();
    }
}
