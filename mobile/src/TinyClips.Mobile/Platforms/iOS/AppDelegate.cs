using Foundation;
using UIKit;

namespace TinyClips.Mobile;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    private static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
    protected override MauiApp CreateMauiApp() => App.Create();
}

[Register("SceneDelegate")]
public class SceneDelegate : MauiUISceneDelegate
{
    public override void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        base.WillConnect(scene, session, connectionOptions);
        // A cold Open In is not replayed through OpenUrl.
        if (connectionOptions?.UrlContexts is { Count: > 0 } urls) OpenUrl(scene, urls);
    }

    public override bool OpenUrl(UIScene scene, NSSet<UIOpenUrlContext> urlContexts)
    {
        var files = urlContexts.ToArray().Where(context => context.Url.IsFileUrl).ToArray();
        if (files.Length == 0) return base.OpenUrl(scene, urlContexts);
        Receive(files);
        return true;
    }

    private static async void Receive(UIOpenUrlContext[] contexts)
    {
        var home = App.Home;
        foreach (var context in contexts)
        {
            try
            {
                var url = context.Url;
                bool inPlace = context.Options.OpenInPlace;
                await home.Receive((inbox, autoOpen) => Media.ReceiveDocument(inbox, autoOpen, url, inPlace));
            }
            catch (Exception e) when (IsUserError(e))
            {
                await Report(home.Navigation.ModalStack.LastOrDefault() ?? home, e, "ReceiveFailed");
            }
        }
    }
}

internal static partial class Ui
{
    internal static void ProtectSwitcher(Window window)
    {
        UIView? cover = null;
        window.Deactivated += (_, _) =>
        {
            if (cover != null || window.Handler?.PlatformView is not UIWindow host) return;
            cover = new UIView(host.Bounds)
            {
                BackgroundColor = UIColor.SystemBackground,
                AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
                AccessibilityElementsHidden = true,
            };
            host.AddSubview(cover);
        };
        window.Activated += (_, _) =>
        {
            cover?.RemoveFromSuperview();
            cover?.Dispose();
            cover = null;
        };
    }
}
