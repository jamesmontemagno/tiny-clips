using System.Runtime.InteropServices;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace TinyClips.App;

internal static class ClipboardService
{
    private static readonly ClipboardPublisher Publisher = new(
        Clipboard.Flush, GetClipboardSequenceNumber,
        report: message => CrashDiagnostics.Log("Clipboard publication", message, handled: true));

    internal static long BeginCopy() => Publisher.BeginCopy();

    public static async Task CopySavedClipAsync(string path, CaptureType type)
    {
        var request = BeginCopy();
        var file = await StorageFile.GetFileFromPathAsync(path);
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };

        package.SetStorageItems(new[] { file });

        if (type == CaptureType.Screenshot)
        {
            package.SetBitmap(RandomAccessStreamReference.CreateFromFile(file));
        }

        await SetContentAsync(package, request);
    }

    /// <summary>Copies owned bytes, never a reference to a file that will be deleted.</summary>
    public static Task CopyTemporaryScreenshotAsync(string path)
    {
        var request = BeginCopy();
        return CopyTemporaryScreenshotAsync(path, package => SetContentAsync(package, request));
    }

    internal static async Task CopyTemporaryScreenshotAsync(string path, Func<DataPackage, Task> publish)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var output = stream.AsStreamForWrite())
        {
            var bytes = await File.ReadAllBytesAsync(path);
            await output.WriteAsync(bytes);
            await output.FlushAsync();
            stream.Seek(0);
            // Flush the clipboard while its stream is open, before releasing the file lease.
            await publish(CreateBitmapPackage(stream));
        }
    }

    public static async Task CopyFilesAsync(IReadOnlyList<string> paths)
    {
        var request = BeginCopy();
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        var files = new List<IStorageItem>(paths.Count);
        foreach (var path in paths)
        {
            files.Add(await StorageFile.GetFileFromPathAsync(path));
        }

        package.SetStorageItems(files);
        await SetContentAsync(package, request);
    }

    public static Task CopyTextAsync(string text) => CopyTextAsync(text, null);

    internal static Task CopyTextAsync(string text, Action? ensureCurrent)
    {
        var request = BeginCopy();
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(text);
        return SetContentAsync(package, request, ensureCurrent: ensureCurrent);
    }

    internal static Task CopyPrivateTextAsync(string text)
    {
        var request = BeginCopy();
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(text);
        return SetContentAsync(package, request, options: new ClipboardContentOptions
        {
            IsAllowedInHistory = false,
            IsRoamable = false,
        });
    }

    public static async Task CopyBitmapAsync(SoftwareBitmap bitmap)
    {
        var request = BeginCopy();
        using var stream = await EncodeBitmapAsync(bitmap);
        await SetBitmapContentAsync(stream, request: request);
    }

    /// <summary>Encodes PNG on a worker; the caller retains the bitmap until this task completes.</summary>
    public static Task<InMemoryRandomAccessStream> EncodeBitmapAsync(
        SoftwareBitmap bitmap, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stream = new InMemoryRandomAccessStream();
        try
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            cancellationToken.ThrowIfCancellationRequested();
            stream.Seek(0);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }, cancellationToken);

    /// <summary>The caller keeps the stream alive until UI-thread publication and retries finish.</summary>
    public static Task SetBitmapContentAsync(
        IRandomAccessStream stream, CancellationToken cancellationToken = default,
        Action? ensureCurrent = null, long? request = null)
        => SetContentAsync(CreateBitmapPackage(stream), request ?? BeginCopy(), cancellationToken, ensureCurrent);

    private static DataPackage CreateBitmapPackage(IRandomAccessStream stream)
    {
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        return package;
    }

    internal static async Task SetContentAsync(
        DataPackage package, long request, CancellationToken cancellationToken = default,
        Action? ensureCurrent = null, ClipboardContentOptions? options = null)
    {
        using var identity = await ClipboardPublicationIdentity.AttachAsync(package);
        await Publisher.PublishAsync(request, Publish, identity.IsCurrentAsync,
            cancellationToken, ensureCurrent);

        void Publish()
        {
            if (options is null)
                Clipboard.SetContent(package);
            else if (!Clipboard.SetContentWithOptions(package, options))
                throw new InvalidOperationException("Windows rejected the private clipboard copy.");
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
