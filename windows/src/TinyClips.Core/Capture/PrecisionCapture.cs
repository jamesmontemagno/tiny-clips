using ZXing;
using ZXing.Common;

namespace TinyClips.Core.Capture;

public enum PrecisionColorFormat { Hex, Rgb, Hsl }

public static class PrecisionCapture
{
    public static string ReadColor(CapturedFrame pixel, PrecisionColorFormat format)
    {
        if (pixel.Width != 1 || pixel.Height != 1 || pixel.BgraPixels.Length != 4)
            throw new ArgumentException("Color sampling requires exactly one BGRA pixel.", nameof(pixel));

        var bgra = pixel.BgraPixels;
        return FormatColor(bgra[2], bgra[1], bgra[0], format);
    }

    public static string FormatColor(byte red, byte green, byte blue, PrecisionColorFormat format)
    {
        if (format == PrecisionColorFormat.Hex)
            return $"#{red:X2}{green:X2}{blue:X2}";
        if (format == PrecisionColorFormat.Rgb)
            return $"rgb({red}, {green}, {blue})";
        if (format != PrecisionColorFormat.Hsl)
            throw new ArgumentOutOfRangeException(nameof(format));

        var r = red / 255.0;
        var g = green / 255.0;
        var b = blue / 255.0;
        var high = Math.Max(r, Math.Max(g, b));
        var low = Math.Min(r, Math.Min(g, b));
        var delta = high - low;
        var lightness = (high + low) / 2;
        var saturation = delta == 0 ? 0 : delta / (1 - Math.Abs(2 * lightness - 1));
        var hue = delta == 0 ? 0 : high == r ? (g - b) / delta
            : high == g ? (b - r) / delta + 2 : (r - g) / delta + 4;
        var degrees = ((int)Math.Round(hue * 60, MidpointRounding.AwayFromZero) + 360) % 360;
        return FormattableString.Invariant($"hsl({degrees}, {Math.Round(saturation * 100, MidpointRounding.AwayFromZero):0}%, {Math.Round(lightness * 100, MidpointRounding.AwayFromZero):0}%)");
    }

    public static string Measure(PixelRect region, double scale)
    {
        var diagonal = Math.Sqrt((double)region.Width * region.Width + (double)region.Height * region.Height);
        var area = (long)region.Width * region.Height;
        return $"{region.Width} × {region.Height} px · {area} px²\n"
            + $"{region.Width / scale:0.##} × {region.Height / scale:0.##} DIP · {area / (scale * scale):0.##} DIP²\n"
            + $"Diagonal: {diagonal:0.##} px · {diagonal / scale:0.##} DIP";
    }

    public static string[] ReadBarcodes(CapturedFrame frame)
    {
        var reader = new BarcodeReaderGeneric { AutoRotate = true, Options = new DecodingOptions { TryHarder = true } };
        var source = new RGBLuminanceSource(frame.BgraPixels, frame.Width, frame.Height, RGBLuminanceSource.BitmapFormat.BGRA32);
        var results = reader.DecodeMultiple(source);
        if (results is null)
            return reader.Decode(source) is { Text.Length: > 0 } single ? [single.Text] : [];
        return results.Select(result => result.Text).Where(text => !string.IsNullOrEmpty(text)).Distinct().ToArray();
    }

    public static Uri? GetWebLink(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            && uri.Host.Length > 0 && uri.UserInfo.Length == 0
            ? uri : null;
}
