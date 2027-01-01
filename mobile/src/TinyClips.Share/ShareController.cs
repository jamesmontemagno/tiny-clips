using System.Resources;
using Foundation;
using ObjCRuntime;
using UIKit;
using UniformTypeIdentifiers;

namespace TinyClips.Mobile;

[Register("ShareController")]
public sealed class ShareController : UIViewController
{
    private static readonly ResourceManager Strings = new("TinyClips.Mobile.Resources.Strings.Editor", typeof(ShareController).Assembly);
    private string L(string key) => Strings.GetString(key) ?? throw new MissingManifestResourceException(key);
    private bool receiving;

    public ShareController() { }
    public ShareController(NativeHandle handle) : base(handle) { }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        if (receiving) return;
        receiving = true;
        var items = ExtensionContext!.InputItems.SelectMany(i => i.Attachments ?? [])
            .Where(p => p.HasItemConformingTo(UTTypes.Image.Identifier)).ToArray();
        if (items.Length != 1) { Finish(false); return; }
        var progress = new UIActivityIndicatorView(UIActivityIndicatorViewStyle.Large) { Center = View!.Center };
        View.AddSubview(progress);
        progress.StartAnimating();
        items[0].LoadFileRepresentation(UTTypes.Image.Identifier, (url, error) =>
        {
            bool saved = false;
            try
            {
                if (error != null || url?.Path == null) throw new IOException("Image unavailable.");
                using var stream = File.OpenRead(url.Path);
                Inbox.Store(stream);
                saved = true;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Share failed: {0}", e.GetType().Name);
            }
            BeginInvokeOnMainThread(() => { progress.StopAnimating(); Finish(saved); });
        });
    }

    private void Finish(bool saved)
    {
        var message = L(saved ? "InboxSaved" : "ReceiveFailed");
        var alert = UIAlertController.Create("Tiny Clips", message, UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create(L("Ok"), UIAlertActionStyle.Default, _ =>
        {
            if (saved) ExtensionContext!.CompleteRequest([], null);
            else ExtensionContext!.CancelRequest(new NSError(new NSString("TinyClips.Share"), 1));
        }));
        PresentViewController(alert, true, null);
    }
}
