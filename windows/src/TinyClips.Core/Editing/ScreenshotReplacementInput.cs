using System.Runtime.InteropServices.WindowsRuntime;
using TinyClips.Core.Capture;
using Windows.Graphics.Imaging;

namespace TinyClips.Core.Editing;

public static class ScreenshotReplacementInput
{
    public static void ValidateDimensions(int width, int height, int deviceLimit)
    {
        if (width <= 0 || height <= 0 || (long)width * height > ScreenshotBackgroundDecoder.MaximumPixels ||
            width > deviceLimit || height > deviceLimit)
            throw new InvalidDataException($"Choose a still image up to 32 megapixels and {deviceLimit:N0} pixels per side.");
    }

    public static SoftwareBitmap CopyFrame(CapturedFrame frame, int deviceLimit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateDimensions(frame.Width, frame.Height, deviceLimit);
        if (frame.BgraPixels.Length != checked(frame.Width * frame.Height * 4))
            throw new InvalidDataException("The replacement frame is incomplete.");
        return SoftwareBitmap.CreateCopyFromBuffer(frame.BgraPixels.AsBuffer(), BitmapPixelFormat.Bgra8,
            frame.Width, frame.Height, BitmapAlphaMode.Premultiplied);
    }

    /// <summary>Read only. Keep physical pixels, not DIPs. WIC applies EXIF orientation and
    /// exposes density; use the built-in WebP decoder even without the optional system codec.</summary>
    public static async Task<SoftwareBitmap> ReadAsync(string path, int deviceLimit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > 128L * 1024 * 1024)
            throw new InvalidDataException("Choose an image up to 128 MB.");
        if (Path.GetExtension(path).Equals(".webp", StringComparison.OrdinalIgnoreCase))
        {
            var decoded = ScreenshotBackgroundDecoder.Decode(path, token, deviceLimit);
            return CopyFrame(new(decoded.BgraPixels, decoded.Width, decoded.Height), deviceLimit, token);
        }
        // WIC can return pixels even if the PNG stream was truncated.
        ScreenshotBackgroundDecoder.RejectAnimatedPng(file, token, requireEnd: true);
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
