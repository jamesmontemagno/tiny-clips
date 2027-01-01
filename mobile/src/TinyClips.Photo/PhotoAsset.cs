using System.Runtime.InteropServices;

namespace TinyClips.Photo;

public sealed class PhotoAsset
{
    public const int MaximumBytes = 128 * 1024 * 1024;
    public const int MaximumEdge = 16383;
    public const long MaximumPixels = ScreenshotBackgroundDecoder.MaximumPixels;

    public Guid Id { get; }
    internal ScreenshotBackgroundPixels Pixels { get; }
    public int Width => Pixels.Width;
    public int Height => Pixels.Height;
    public PixelRect Extent => new(0, 0, Width, Height);

    private PhotoAsset(Guid id, ScreenshotBackgroundPixels pixels)
    {
        Id = id;
        Pixels = pixels;
    }

    public static async Task<byte[]> ReadAsync(Stream source, CancellationToken token = default)
    {
        if (source.CanSeek && source.Length > MaximumBytes) throw new PhotoLimitException();
        using var buffer = new MemoryStream();
        var chunk = new byte[65536];
        int n;
        while ((n = await source.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + n > MaximumBytes) throw new PhotoLimitException();
            buffer.Write(chunk, 0, n);
        }
        return buffer.ToArray();
    }

    public static void CheckSize(int width, int height, long budget = MaximumPixels)
    {
        if (width <= 0 || height <= 0) throw new InvalidDataException("Invalid pixel dimensions.");
        if (Math.Max(width, height) > MaximumEdge || (long)width * height > Math.Min(MaximumPixels, budget))
            throw new PhotoLimitException();
    }

    public static PhotoAsset Decode(byte[] data, long budget = MaximumPixels)
    {
        if (data.Length > MaximumBytes) throw new PhotoLimitException();
        using var stream = new MemoryStream(data, writable: false);
        return Decode(stream, Guid.NewGuid(), budget);
    }

    internal static PhotoAsset Decode(Stream stream, Guid id, long budget)
    {
        using (var codec = SKCodec.Create(new SKManagedStream(stream, disposeManagedStream: false))
            ?? throw new InvalidDataException("Invalid image."))
            CheckSize(codec.Info.Width, codec.Info.Height, budget);
        stream.Position = 0;
        return new(id, ScreenshotBackgroundDecoder.Decode(stream, default, MaximumEdge, normalizeColor: true));
    }

    // A read-only view with the crop's own dimensions. Even an interpolating sampler
    // cannot read across its edges into a hidden part of the original.
    internal SKBitmap Bitmap(PixelRect? crop = null)
    {
        if (crop.HasValue && crop != Extent && crop != ScreenshotCropFrame.Normalize(crop, Width, Height))
            throw new InvalidDataException("The crop is outside the source.");
        var visible = ScreenshotCropFrame.Resolve(crop, Width, Height);
        return Borrow(Pixels.BgraPixels, Width, visible);
    }

    internal static SKBitmap Borrow(byte[] pixels, int stridePixels, PixelRect rect)
    {
        var bitmap = new SKBitmap();
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        var start = pinned.AddrOfPinnedObject() + (rect.Y * stridePixels + rect.X) * 4;
        var info = new SKImageInfo(rect.Width, rect.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (!bitmap.InstallPixels(info, start, stridePixels * 4, (_, _) => pinned.Free()))
        {
            bitmap.Dispose();
            throw new InvalidDataException("Could not map image pixels.");
        }
        bitmap.SetImmutable();
        return bitmap;
    }
}

public sealed class PhotoLimitException() : Exception("The image, layers or output exceed the pixel budget.");
