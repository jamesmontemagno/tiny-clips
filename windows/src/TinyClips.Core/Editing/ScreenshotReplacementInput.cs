using System.Runtime.InteropServices.WindowsRuntime;
using TinyClips.Core.Capture;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace TinyClips.Core.Editing;

public static class ScreenshotReplacementInput
{
    public static void ValidateDimensions(int width, int height, int deviceLimit)
    {
        if (width <= 0 || height <= 0 || (long)width * height > ScreenshotBackgroundDecoder.MaximumPixels ||
            width > deviceLimit || height > deviceLimit)
            throw new InvalidDataException($"Choose a still image up to 32 megapixels and {deviceLimit:N0} pixels per side.");
    }

    private static void ValidateFile(Stream file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (file.Length is <= 0 or > 128L * 1024 * 1024)
            throw new InvalidDataException("Choose an image up to 128 MB.");
        ScreenshotBackgroundDecoder.RejectAnimatedPng(file, token, requireEnd: true);
    }

    public static ScreenshotBackgroundPixels ReadAnnotation(string path, int deviceLimit, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        ValidateFile(file, token);
        return ScreenshotBackgroundDecoder.Decode(path, token, deviceLimit);
    }

    public static async Task<ScreenshotBackgroundPixels?> ReadClipboardAsync(DataPackageView content, int deviceLimit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Prefer PNG over the clipboard's generated bitmap, which can lose transparency.
        var png = content.Contains("PNG") ? await content.GetDataAsync("PNG").AsTask(token) : null;
        var reference = png as RandomAccessStreamReference;
        if (reference is null && png is not IRandomAccessStream && content.Contains(StandardDataFormats.Bitmap))
            reference = await content.GetBitmapAsync().AsTask(token);
        using var stream = reference is null ? png as IRandomAccessStream : await reference.OpenReadAsync().AsTask(token);
        if (stream is null) return null;
        if (stream.Size is 0 or > 128 * 1024 * 1024) throw new InvalidDataException();
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token);
        if (decoder.FrameCount != 1) throw new InvalidDataException();
        var width = checked((int)decoder.OrientedPixelWidth);
        var height = checked((int)decoder.OrientedPixelHeight);
        ValidateDimensions(width, height, deviceLimit);
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(token);
        return new(pixels.DetachPixelData(), width, height);
    }

    public static ScreenshotBackgroundPixels AnnotationPixels(CapturedFrame frame, int deviceLimit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateDimensions(frame.Width, frame.Height, deviceLimit);
        if (frame.BgraPixels.Length != checked(frame.Width * frame.Height * 4))
            throw new InvalidDataException("The replacement frame is incomplete.");
        return new(frame.BgraPixels, frame.Width, frame.Height);
    }

    public static SoftwareBitmap CopyFrame(CapturedFrame frame, int deviceLimit, CancellationToken token)
    {
        var pixels = AnnotationPixels(frame, deviceLimit, token);
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.BgraPixels.AsBuffer(), BitmapPixelFormat.Bgra8,
            pixels.Width, pixels.Height, BitmapAlphaMode.Premultiplied);
    }

    /// <summary>Read only. Keep physical pixels, not DIPs. WIC applies EXIF orientation and
    /// exposes density; use the built-in WebP decoder even without the optional system codec.</summary>
    public static async Task<SoftwareBitmap> ReadAsync(string path, int deviceLimit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        ValidateFile(file, token);
        if (Path.GetExtension(path).Equals(".webp", StringComparison.OrdinalIgnoreCase))
        {
            var decoded = ScreenshotBackgroundDecoder.Decode(path, token, deviceLimit);
            return CopyFrame(new(decoded.BgraPixels, decoded.Width, decoded.Height), deviceLimit, token);
        }
        using var stream = file.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token);
        if (decoder.FrameCount != 1 || (decoder.DecoderInformation.CodecId != BitmapDecoder.PngDecoderId &&
            decoder.DecoderInformation.CodecId != BitmapDecoder.JpegDecoderId))
            throw new InvalidDataException("Choose a still PNG, JPEG, or WebP image.");
        ValidateDimensions(checked((int)decoder.OrientedPixelWidth), checked((int)decoder.OrientedPixelHeight), deviceLimit);
        var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(token);
        var swapped = decoder.PixelWidth != decoder.OrientedPixelWidth;
        static double Dpi(double value) => double.IsFinite(value) && value > 0 ? value : 96;
        bitmap.DpiX = Dpi(swapped ? decoder.DpiY : decoder.DpiX);
        bitmap.DpiY = Dpi(swapped ? decoder.DpiX : decoder.DpiY);
        return bitmap;
    }
}
