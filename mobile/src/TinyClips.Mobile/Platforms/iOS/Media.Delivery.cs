using System.Runtime.InteropServices;
using Foundation;
using Microsoft.Win32.SafeHandles;
using Photos;
using UIKit;
using UniformTypeIdentifiers;

namespace TinyClips.Mobile;

internal static partial class Media
{
    // .NET disables FileShare locking on iOS. Lock only our private gate files;
    // closing the handle or terminating the process releases the lock.
    internal enum GateMode { Shared = 1, Exclusive = 2, TryExclusive = 2 | 4 }

    [DllImport(ObjCRuntime.Constants.libSystemLibrary, EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle handle, GateMode mode);

    internal static SafeFileHandle OpenGate(string folder) =>
        File.OpenHandle(Path.Combine(folder, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);

    internal static bool LockGate(SafeFileHandle gate, GateMode mode)
    {
        const int interrupted = 4, wouldBlock = 35;
        while (Flock(gate, mode) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == interrupted) continue;
            if (error == wouldBlock && mode == GateMode.TryExclusive) return false;
            throw new IOException($"Cannot lock the handoff directory (errno {error}).");
        }
        return true;
    }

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
