using TinyClips.Core.Editing;

namespace TinyClips.Photo;

// Linked into the iOS extension without the Skia decoder.
public sealed partial class PhotoAsset
{
    public const int MaximumBytes = 128 * 1024 * 1024;
    public const int MaximumEdge = 16383;
    public const long MaximumPixels = ScreenshotBackgroundDecoder.MaximumPixels;

    public static void CheckSize(int width, int height, long budget = MaximumPixels)
    {
        if (width <= 0 || height <= 0) throw new InvalidDataException("Invalid pixel dimensions.");
        if (Math.Max(width, height) > MaximumEdge || (long)width * height > Math.Min(MaximumPixels, budget))
            throw new PhotoLimitException();
    }
}

public sealed class PhotoLimitException() : Exception("The image, layers or output exceed the pixel budget.");
