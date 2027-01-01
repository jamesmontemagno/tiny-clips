using CoreGraphics;
using Foundation;
using ImageIO;
using Photos;
using PhotosUI;
using UIKit;
using UniformTypeIdentifiers;

namespace TinyClips.Mobile;

internal static partial class Media
{
    private static UIViewController Host => Platform.GetCurrentUIViewController() ?? throw new NotSupportedException();
    public static string PrivateFolder(string name) => Inbox.Protect(Path.Combine(FileSystem.AppDataDirectory, name));
    private static string HandoffFolder(string name) => Inbox.Protect(Path.Combine(FileSystem.CacheDirectory, name));

    private static async Task<byte[]?> Pick(string action, long budget)
    {
        switch (action)
        {
            case "Paste":
                var provider = UIPasteboard.General.ItemProviders.FirstOrDefault(i => i.HasItemConformingTo(UTTypes.Image.Identifier));
                return provider == null ? null : await ReadProvider(provider);
            case "Camera": return await Camera(budget);
            case "Photos":
                using (var picker = new PHPickerViewController(new PHPickerConfiguration
                {
                    PreferredAssetRepresentationMode = PHPickerConfigurationAssetRepresentationMode.Current,
                    SelectionLimit = 1, Filter = PHPickerFilter.ImagesFilter,
                }))
                {
                    using var listener = new PickedPhoto();
                    picker.Delegate = listener;
                    picker.ModalInPresentation = true;
                    await Host.PresentViewControllerAsync(picker, true);
                    var selected = await listener.Result.Task;
                    await picker.DismissViewControllerAsync(true);
                    return selected == null ? null : await ReadProvider(selected);
                }
            case "Files":
                using (var picker = new UIDocumentPickerViewController([UTTypes.Image], false))
                {
                    using var url = await Document(picker);
                    if (url == null) return null;
                    bool granted = url.StartAccessingSecurityScopedResource();
                    try
                    {
                        using var file = File.OpenRead(url.Path ?? throw new InvalidDataException());
                        return await PhotoAsset.ReadAsync(file);
                    }
                    finally { if (granted) url.StopAccessingSecurityScopedResource(); }
                }
            default: throw new NotSupportedException();
        }
    }

    private sealed class PickedPhoto : PHPickerViewControllerDelegate
    {
        public TaskCompletionSource<NSItemProvider?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void DidFinishPicking(PHPickerViewController picker, PHPickerResult[] results) => Result.TrySetResult(results.FirstOrDefault()?.ItemProvider);
    }

    private static Task<byte[]> ReadProvider(NSItemProvider provider)
    {
        var read = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        // The file is only guaranteed to exist inside the provider callback.
        provider.LoadFileRepresentation(UTTypes.Image.Identifier, (url, error) =>
        {
            try
            {
                if (error != null || url?.Path == null) throw new IOException("Image unavailable.");
                using var file = File.OpenRead(url.Path);
                if (file.Length > PhotoAsset.MaximumBytes) throw new PhotoLimitException();
                var data = new byte[(int)file.Length];
                file.ReadExactly(data);
                read.TrySetResult(data);
            }
            catch (Exception ex) when (IsUserError(ex)) { read.TrySetException(ex); }
        });
        return read.Task;
    }

    private static async Task<byte[]?> Camera(long budget)
    {
        if (!UIImagePickerController.IsSourceTypeAvailable(UIImagePickerControllerSourceType.Camera)) throw new NotSupportedException();
        if (await Permissions.RequestAsync<Permissions.Camera>() != PermissionStatus.Granted) throw new UnauthorizedAccessException();
        var result = new TaskCompletionSource<UIImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var picker = new UIImagePickerController { SourceType = UIImagePickerControllerSourceType.Camera, ModalPresentationStyle = UIModalPresentationStyle.FullScreen };
        picker.Canceled += (_, _) => result.TrySetResult(null);
        picker.FinishedPickingMedia += (_, args) => result.TrySetResult(args.OriginalImage);
        await Host.PresentViewControllerAsync(picker, true);
        using var original = await result.Task;
        await picker.DismissViewControllerAsync(true);
        if (original == null) return null;
        var size = new CGSize(original.Size.Width * original.CurrentScale, original.Size.Height * original.CurrentScale);
        PhotoAsset.CheckSize((int)size.Width, (int)size.Height, budget);
        using var format = new UIGraphicsImageRendererFormat { Scale = 1, Opaque = true };
        using var renderer = new UIGraphicsImageRenderer(size, format);
        using var upright = renderer.CreateImage(_ => original.Draw(new CGRect(CGPoint.Empty, size)));
        return Png(upright);
    }

    private static byte[] DecodeHeif(byte[] data, long budget)
    {
        using var bytes = NSData.FromArray(data);
        using var source = CGImageSource.FromData(bytes, new CGImageOptions { ShouldCache = false });
        if (source == null || source.TypeIdentifier is not ("public.heic" or "public.heif") || source.ImageCount != 1
            || source.GetStatus() != CGImageSourceStatus.Complete) throw new InvalidDataException();
        var info = source.GetProperties(0, new CGImageOptions { ShouldCache = false });
        if (info?.PixelWidth is not { } w || info.PixelHeight is not { } h) throw new InvalidDataException();
        PhotoAsset.CheckSize(w, h, budget);
        using var pixels = source.CreateThumbnail(0, new CGImageThumbnailOptions
        {
            CreateThumbnailFromImageAlways = true, CreateThumbnailWithTransform = true, MaxPixelSize = Math.Max(w, h),
        });
        if (pixels == null || (long)pixels.Width * (long)pixels.Height != (long)w * h) throw new InvalidDataException();
        using var upright = UIImage.FromImage(pixels);
        return Png(upright);
    }

    private static byte[] Png(UIImage image)
    {
        using var png = image.AsPNG() ?? throw new InvalidDataException();
        if (png.Length > PhotoAsset.MaximumBytes) throw new PhotoLimitException();
        return png.ToArray();
    }

    private static async Task<NSUrl?> Document(UIDocumentPickerViewController picker)
    {
        var result = new TaskCompletionSource<NSUrl?>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.ModalInPresentation = true;
        picker.WasCancelled += (_, _) => result.TrySetResult(null);
        picker.DidPickDocumentAtUrls += (_, args) => result.TrySetResult(args.Urls.FirstOrDefault());
        await Host.PresentViewControllerAsync(picker, true);
        return await result.Task;
    }

    private static void Copy(UTType type, NSObject value)
    {
        using var key = new NSString(type.Identifier);
        using var item = new NSDictionary<NSString, NSObject>(key, value);
        UIPasteboard.General.SetItems([item], new UIPasteboardOptions { LocalOnly = true });
    }

    public static void CopyText(string text)
    {
        using var value = new NSString(text);
        Copy(UTTypes.Utf8PlainText, value);
    }

    public static async Task<bool> Send(string destination, byte[] data, string extension)
    {
        if (destination == "Copy")
        {
            using var image = NSData.FromArray(data);
            Copy(UTTypes.Png, image);
            return true;
        }
        if (destination == "Photos")
        {
            var access = await PHPhotoLibrary.RequestAuthorizationAsync(PHAccessLevel.AddOnly);
            if (access is not (PHAuthorizationStatus.Authorized or PHAuthorizationStatus.Limited)) throw new UnauthorizedAccessException();
            using var image = NSData.FromArray(data);
            var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PHPhotoLibrary.SharedPhotoLibrary.PerformChanges(() =>
                PHAssetCreationRequest.CreationRequestForAsset().AddResource(PHAssetResourceType.Photo, image, null), (success, error) =>
                {
                    if (success) saved.TrySetResult();
                    else saved.TrySetException(new IOException(error?.Domain));
                });
            await saved.Task;
            return true;
        }
        var path = Path.Combine(HandoffFolder("Export"), FileName(extension));
        try
        {
            await File.WriteAllBytesAsync(path, data);
            using var url = NSUrl.FromFilename(path);
            if (destination == "Files")
            {
                using var picker = new UIDocumentPickerViewController([url], true);
                return await Document(picker) != null;
            }
            if (destination != "Share") throw new NotSupportedException();
            using var sheet = new UIActivityViewController([url], null);
            var host = Host;
            if (sheet.PopoverPresentationController is { } popover && host.View is { } view)
            {
                popover.SourceView = view;
                popover.SourceRect = new CGRect(view.Bounds.Width / 2, view.SafeAreaInsets.Top, 1, 1);
            }
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            sheet.CompletionWithItemsHandler = (_, _, _, error) =>
            {
                if (error != null) done.TrySetException(new NSErrorException(error)); else done.TrySetResult();
            };
            await host.PresentViewControllerAsync(sheet, true);
            await done.Task;
            return false;
        }
        finally { File.Delete(path); }
    }
}
