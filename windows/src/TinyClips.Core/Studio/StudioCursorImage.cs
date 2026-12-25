using SkiaSharp;

namespace TinyClips.Core.Studio;

/// <summary>
/// Turns a system pointer, drawn once on black and once on white, into an image with straight
/// alpha, and moves such images in and out of the base64 PNG that events.json keeps (section 4).
/// </summary>
public static class StudioCursorImage
{
    // How much darker on white than on black a pixel must be to count as one that inverts what
    // is under it, rather than as noise.
    private const int InvertTolerance = 16;

    /// <summary>The largest pointer image side, in pixels, that is recorded or decoded (as on macOS).</summary>
    public const int MaximumSide = 1024;

    /// <summary>
    /// The straight-alpha BGRA pixels of a pointer drawn over black and over white, both as BGRA
    /// rows from the top. A pixel the same on both is opaque; one that is the background on both is
    /// clear; between, alpha is one less how much of the background shows through, and the colour
    /// is what is left over black, divided by alpha. A pixel that inverts the screen (bright over
    /// black, dark over white) cannot be drawn as an image and comes out opaque black.
    /// </summary>
    public static byte[] ComposeStraightAlpha(ReadOnlySpan<byte> onBlack, ReadOnlySpan<byte> onWhite)
    {
        if (onBlack.Length != onWhite.Length || onBlack.Length % 4 != 0)
        {
            throw new ArgumentException("Both drawings must be BGRA pixels of the same size.", nameof(onWhite));
        }

        var result = new byte[onBlack.Length];
        for (var i = 0; i < onBlack.Length; i += 4)
        {
            int b0 = onBlack[i], g0 = onBlack[i + 1], r0 = onBlack[i + 2];
            int b1 = onWhite[i], g1 = onWhite[i + 1], r1 = onWhite[i + 2];
            var sumBlack = b0 + g0 + r0;
            var sumWhite = b1 + g1 + r1;
            if (sumBlack - sumWhite > InvertTolerance * 3)
            {
                result[i + 3] = 255;
                continue;
            }

            var shown = (sumWhite - sumBlack) / (3.0 * 255);
            var alpha = Math.Clamp(1 - shown, 0, 1);
            var a = (int)Math.Round(alpha * 255, MidpointRounding.AwayFromZero);
            if (a == 0)
            {
                continue;
            }

            result[i] = Unpremultiply(b0, alpha);
            result[i + 1] = Unpremultiply(g0, alpha);
            result[i + 2] = Unpremultiply(r0, alpha);
            result[i + 3] = (byte)a;
        }

        return result;
    }

    /// <summary>A base64 PNG of straight-alpha BGRA pixels, or null when it cannot be made.</summary>
    public static string? EncodePng(byte[] straightBgra, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(straightBgra);
        if (width <= 0 || height <= 0 || straightBgra.Length != width * height * 4)
        {
            return null;
        }

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var image = SKImage.FromPixelCopy(info, straightBgra, width * 4);
        using var data = image?.Encode(SKEncodedImageFormat.Png, 100);
        return data is null ? null : Convert.ToBase64String(data.AsSpan());
    }

    /// <summary>Premultiplied BGRA rows from the top of a base64 PNG, or false when it is not one.</summary>
    public static bool TryDecodePng(string? base64, out byte[] premultipliedBgra, out int width, out int height)
    {
        premultipliedBgra = [];
        width = 0;
        height = 0;
        if (string.IsNullOrEmpty(base64))
        {
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return false;
        }

        using var codec = SKCodec.Create(new MemoryStream(bytes));
        // A project's PNG may ask for any size. Refuse more than a pointer can be before allocating.
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0
            || codec.Info.Width > MaximumSide || codec.Info.Height > MaximumSide)
        {
            return false;
        }

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var pixels = new byte[info.Width * info.Height * 4];
        unsafe
        {
            fixed (byte* address = pixels)
            {
                var result = codec.GetPixels(info, (IntPtr)address, info.Width * 4, SKCodecOptions.Default);
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                {
                    return false;
                }
            }
        }

        premultipliedBgra = pixels;
        width = info.Width;
        height = info.Height;
        return true;
    }

    private static byte Unpremultiply(int value, double alpha) =>
        (byte)Math.Clamp((int)Math.Round(value / alpha, MidpointRounding.AwayFromZero), 0, 255);
}
