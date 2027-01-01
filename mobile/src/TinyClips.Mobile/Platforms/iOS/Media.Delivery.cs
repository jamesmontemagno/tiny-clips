using Foundation;
using Photos;
using UIKit;
using UniformTypeIdentifiers;

namespace TinyClips.Mobile;

internal static partial class Media
{
    internal static async Task<NSUrl?> Document(UIViewController host, UIDocumentPickerViewController picker)
    {
        var result = new TaskCompletionSource<NSUrl?>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.ModalInPresentation = true;
        picker.WasCancelled += (_, _) => result.TrySetResult(null);
        picker.DidPickDocumentAtUrls += (_, args) => result.TrySetResult(args.Urls.FirstOrDefault());
        await host.PresentViewControllerAsync(picker, true);
        return await result.Task;
    }

    internal static void Copy(UTType type, NSObject value)
    {
        using var key = new NSString(type.Identifier);
        using var item = new NSDictionary<NSString, NSObject>(key, value);
        UIPasteboard.General.SetItems([item], new UIPasteboardOptions { LocalOnly = true });
    }

    internal static async Task SavePhoto(NSData image)
    {
        var access = await PHPhotoLibrary.RequestAuthorizationAsync(PHAccessLevel.AddOnly);
        if (access is not (PHAuthorizationStatus.Authorized or PHAuthorizationStatus.Limited)) throw new UnauthorizedAccessException();
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PHPhotoLibrary.SharedPhotoLibrary.PerformChanges(() =>
            PHAssetCreationRequest.CreationRequestForAsset().AddResource(PHAssetResourceType.Photo, image, null), (success, error) =>
            {
                if (success) saved.TrySetResult();
                else saved.TrySetException(new IOException(error?.Domain));
            });
        await saved.Task;
    }
}
