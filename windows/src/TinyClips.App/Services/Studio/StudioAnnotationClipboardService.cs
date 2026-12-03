using System.Runtime.InteropServices.WindowsRuntime;
using TinyClips.Core.Studio;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace TinyClips.App.Services.Studio;

public interface IStudioAnnotationClipboardService : IDisposable
{
    event EventHandler? ContentChanged;
    bool HasAnnotation { get; }
    Task WriteAsync(byte[] payload);
    Task<byte[]?> ReadAsync();
}

/// <summary>Raw UTF-8 bytes in the custom format only; no text fallback or automation access.</summary>
public sealed class StudioAnnotationClipboardService : IStudioAnnotationClipboardService
{
    private bool _isDisposed;

    public StudioAnnotationClipboardService() => Clipboard.ContentChanged += OnContentChanged;

    public event EventHandler? ContentChanged;

    public bool HasAnnotation => !_isDisposed && Clipboard.GetContent().Contains(StudioAnnotationClipboard.Format);

    public async Task WriteAsync(byte[] payload)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        var request = ClipboardService.BeginCopy();
        var package = await CreatePackageAsync(payload);
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        await ClipboardService.SetContentAsync(package, request,
            ensureCurrent: () => ObjectDisposedException.ThrowIf(_isDisposed, this));
    }

    internal static async Task<DataPackage> CreatePackageAsync(byte[] payload)
    {
        if (payload.Length > StudioAnnotationClipboard.MaximumPayloadBytes)
        {
            throw new InvalidDataException("The annotation clipboard payload exceeds 1 MiB.");
        }
        var stream = new InMemoryRandomAccessStream();
        try
        {
            if (await stream.WriteAsync(payload.AsBuffer()) != payload.Length)
            {
                throw new IOException("Incomplete Tiny Clips annotation clipboard write.");
            }
            stream.Seek(0);
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            // The package retains this stream; readers must not close it out from under another paste.
            package.SetData(StudioAnnotationClipboard.Format, stream);
            return package;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public async Task<byte[]?> ReadAsync()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        var bytes = await ReadPayloadAsync(Clipboard.GetContent());
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return bytes;
    }

    internal static async Task<byte[]?> ReadPayloadAsync(DataPackageView content)
    {
        if (!content.Contains(StudioAnnotationClipboard.Format))
        {
            return null;
        }
        var data = await content.GetDataAsync(StudioAnnotationClipboard.Format);
        if (data is not IRandomAccessStream stream)
        {
            throw new InvalidDataException("Invalid Tiny Clips annotation clipboard data.");
        }
        var size = stream.Size;
        if (size > StudioAnnotationClipboard.MaximumPayloadBytes)
        {
            throw new InvalidDataException("The annotation clipboard payload exceeds 1 MiB.");
        }
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        var loaded = await reader.LoadAsync((uint)size);
        if (loaded != size)
        {
            throw new InvalidDataException("Incomplete Tiny Clips annotation clipboard data.");
        }
        var payload = new byte[loaded];
        reader.ReadBytes(payload);
        return payload;
    }

    private void OnContentChanged(object? sender, object args)
    {
        if (!_isDisposed)
        {
            ContentChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        Clipboard.ContentChanged -= OnContentChanged;
    }
}
