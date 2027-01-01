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
public class SceneDelegate : MauiUISceneDelegate;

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
