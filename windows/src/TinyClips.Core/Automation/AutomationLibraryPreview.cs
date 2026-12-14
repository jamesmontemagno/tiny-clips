using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using Windows.Graphics.Imaging;

namespace TinyClips.Core.Automation;

public static partial class AutomationLibraryPreview
{
    public const int MaximumBytes = 2 * 1024 * 1024;
    private const long MaximumInputBytes = 64 * 1024 * 1024;

    public static async Task<JsonObject> CreateAsync(string path, int maxDimension,
        IEnumerable<string> folders, IEnumerable<string> recents, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (maxDimension is < 256 or > 2048)
            throw new AutomationException(AutomationErrorCodes.InvalidParams, "maxDimension must be between 256 and 2048.");
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw NotFound();
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw NotFound();
        var resolved = StudioExportTarget.ResolvePath(full);
        var roots = folders.Select(StudioExportTargetPath).ToArray();
        var recentPaths = recents.Select(StudioExportTargetPath).ToArray();
        if (!roots.Contains(Path.GetDirectoryName(resolved), StringComparer.OrdinalIgnoreCase)
            && !recentPaths.Contains(resolved, StringComparer.OrdinalIgnoreCase)) throw NotFound();
        if ((File.GetAttributes(full) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            throw NotFound();
        if (ClipLibraryService.CaptureTypeFor(full) != Models.CaptureType.Screenshot)
            throw new AutomationException(AutomationErrorCodes.InvalidParams, "Preview requires a saved screenshot.");

        try
        {
            await using var file = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous);
            var buffer = new ushort[32768];
            var count = GetFinalPathNameByHandle(file.SafeFileHandle, buffer, (uint)buffer.Length, 0);
            if (count == 0 || count >= buffer.Length) throw NotFound();
            var opened = new string(MemoryMarshal.Cast<ushort, char>(buffer.AsSpan(0, (int)count)));
            opened = opened.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + opened[8..]
                : opened.StartsWith(@"\\?\", StringComparison.Ordinal) ? opened[4..] : opened;
            if (!string.Equals(opened, resolved, StringComparison.OrdinalIgnoreCase)) throw NotFound();
            if (file.Length is <= 0 or > MaximumInputBytes)
                throw new AutomationException(AutomationErrorCodes.InvalidParams, "Preview input must be between 1 byte and 64 MiB.");
            using var input = file.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellationToken);
            if (decoder.FrameCount != 1)
                throw new AutomationException(AutomationErrorCodes.InvalidParams, "Preview requires a still screenshot.");
            var sourceWidth = decoder.OrientedPixelWidth;
            var sourceHeight = decoder.OrientedPixelHeight;
            if (sourceWidth == 0 || sourceHeight == 0 || (ulong)sourceWidth * sourceHeight > 64_000_000)
                throw new AutomationException(AutomationErrorCodes.InvalidParams, "Screenshot dimensions exceed the preview decode limit of 64 megapixels.");

            var edge = maxDimension;
            for (var attempt = 0; attempt < 8; attempt++, edge /= 2)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var scale = Math.Min(1, (double)edge / Math.Max(sourceWidth, sourceHeight));
                using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    new BitmapTransform
                    {
                        ScaledWidth = (uint)Math.Max(1, Math.Floor(decoder.PixelWidth * scale)),
                        ScaledHeight = (uint)Math.Max(1, Math.Floor(decoder.PixelHeight * scale)),
                        InterpolationMode = BitmapInterpolationMode.Fant,
                    }, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(cancellationToken);
                using var encoded = new MemoryStream();
                using (var output = encoded.AsRandomAccessStream())
                {
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(cancellationToken);
                    encoder.SetSoftwareBitmap(bitmap);
                    await encoder.FlushAsync().AsTask(cancellationToken);
                    if (output.Size > MaximumBytes) continue;
                    var bytes = encoded.ToArray();
                    cancellationToken.ThrowIfCancellationRequested();
                    return new JsonObject
                    {
                        ["path"] = full, ["mimeType"] = "image/png",
                        ["sourceWidth"] = sourceWidth, ["sourceHeight"] = sourceHeight,
                        ["width"] = bitmap.PixelWidth, ["height"] = bitmap.PixelHeight,
                        ["scaleX"] = (double)bitmap.PixelWidth / sourceWidth, ["scaleY"] = (double)bitmap.PixelHeight / sourceHeight,
                        ["downscaled"] = bitmap.PixelWidth != sourceWidth || bitmap.PixelHeight != sourceHeight,
                        ["byteLength"] = bytes.Length, ["data"] = Convert.ToBase64String(bytes),
                    };
                }
            }
            throw new AutomationException(AutomationErrorCodes.Internal, "Could not encode a preview within 2 MiB.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            throw NotFound();
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x88982F50))
        {
            throw new AutomationException(AutomationErrorCodes.NotSupported, "The image decoder required for this screenshot is not installed.");
        }
        catch (Exception ex) when (ex is IOException or COMException)
        {
            throw new AutomationException(AutomationErrorCodes.Internal, "Could not decode or encode the saved screenshot.");
        }
    }

    private static string StudioExportTargetPath(string path) => StudioExportTarget.ResolvePath(path);
    private static AutomationException NotFound() => new(AutomationErrorCodes.NotFound, "That file is not an accessible saved Library screenshot.");

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] ushort[] path, uint length, uint flags);
}
