using System.Runtime.InteropServices;
using TinyClips.App;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace TinyClips.App.Tests;

public sealed class ScreenshotClipboardFormatTests
{
    [Fact]
    public async Task TemporaryBitmapStreamStaysOpenUntilBusyFlushRecovers()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "test-artifacts", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "synthetic.png");
        var bytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLttAAAAABJRU5ErkJggg==");
        try
        {
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
            await ClipboardService.CopyTemporaryScreenshotAsync(path, async package =>
            {
                var flushes = 0;
                var publisher = new ClipboardPublisher(
                    () =>
                    {
                        if (++flushes == 1)
                            throw new COMException("Clipboard busy.", unchecked((int)0x800401D0));
                    },
                    () => 1,
                    async (_, _) =>
                    {
                        File.Delete(path);
                        await AssertBitmapBytesAsync(package);
                    });
                await publisher.PublishAsync(publisher.BeginCopy(), () => { }, () => Task.FromResult(true),
                    TestContext.Current.CancellationToken);
                Assert.Equal(2, flushes);
                await AssertBitmapBytesAsync(package);
            });
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        async Task AssertBitmapBytesAsync(DataPackage package)
        {
            using var stream = await (await package.GetView().GetBitmapAsync()).OpenReadAsync();
            using var reader = new DataReader(stream);
            await reader.LoadAsync((uint)bytes.Length);
            var actual = new byte[bytes.Length];
            reader.ReadBytes(actual);
            Assert.Equal(bytes, actual);
        }
    }

    [Fact]
    public async Task TemporaryPackageContainsBitmapBytesAndIdentityWithoutFileReference()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "test-artifacts", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "synthetic.png");
        var bytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLttAAAAABJRU5ErkJggg==");
        try
        {
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
            await ClipboardService.CopyTemporaryScreenshotAsync(path, async package =>
            {
                using var identity = await ClipboardPublicationIdentity.AttachAsync(package);
                File.Delete(path);
                var content = package.GetView();
                Assert.Contains(StandardDataFormats.Bitmap, content.AvailableFormats);
                Assert.DoesNotContain(StandardDataFormats.StorageItems, content.AvailableFormats);
                Assert.All(content.AvailableFormats, format =>
                    Assert.True(format == StandardDataFormats.Bitmap || format == "Preferred DropEffect" ||
                        format == ClipboardPublicationIdentity.Format));
                Assert.True(await identity.MatchesAsync(content));
                using var stream = await (await content.GetBitmapAsync()).OpenReadAsync();
                using var reader = new DataReader(stream);
                await reader.LoadAsync((uint)bytes.Length);
                var actual = new byte[bytes.Length];
                reader.ReadBytes(actual);
                Assert.Equal(bytes, actual);
            });
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
