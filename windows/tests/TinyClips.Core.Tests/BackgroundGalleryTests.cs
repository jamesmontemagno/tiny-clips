using SkiaSharp;
using TinyClips.App.Models;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class BackgroundGalleryTests
{
    [Fact]
    public void PackagedGallery_HasUniqueSquareImagesAndSmallThumbnails()
    {
        var items = BackgroundGalleryItem.Load();
        Assert.NotEmpty(items);
        Assert.Equal(items.Count, items.Select(item => item.Id).Distinct().Count());
        Assert.Equal(items.Count, items.Select(item => item.StudioFileName).Distinct().Count());
        long bytes = 0;
        foreach (var item in items)
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Name));
            var image = ScreenshotBackgroundDecoder.Decode(item.ImagePath, TestContext.Current.CancellationToken);
            Assert.Equal(image.Width, image.Height);
            Assert.InRange(image.Width, 1024, 4096);
            using var thumbnail = SKBitmap.Decode(item.ThumbnailPath);
            Assert.NotNull(thumbnail);
            Assert.Equal(192, thumbnail.Width);
            Assert.Equal(thumbnail.Width, thumbnail.Height);
            bytes += new FileInfo(item.ImagePath).Length + new FileInfo(item.ThumbnailPath).Length;
        }
        Assert.InRange(bytes, 1, 4 * 1024 * 1024);
    }

    [Fact]
    public void GallerySelections_ImportAsPortableImagesWithMatchingSelectionNames()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TinyClipsGallery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var item in BackgroundGalleryItem.Load())
            {
                var name = StudioBackgroundImageImporter.Import(item.ImagePath, directory, TestContext.Current.CancellationToken);
                Assert.Equal(item.StudioFileName, name);
                Assert.Equal(name, StudioBackgroundImageImporter.Import(item.ImagePath, directory, TestContext.Current.CancellationToken));
                Assert.Equal(File.ReadAllBytes(item.ImagePath), File.ReadAllBytes(Path.Combine(directory, name)));
            }
            Assert.Equal(BackgroundGalleryItem.Load().Count, Directory.GetFiles(directory).Length);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
