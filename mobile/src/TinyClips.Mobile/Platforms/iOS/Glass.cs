using UIKit;
using Microsoft.Maui.Platform;

namespace TinyClips.Mobile;

internal static partial class Ui
{
    public static void SetSymbol(Button button, string symbol, bool prominent)
    {
        if (button.Handler?.PlatformView is not UIButton native) return;
        var image = UIImage.GetSystemImage(symbol, UIImageSymbolConfiguration.Create(19, UIImageSymbolWeight.Semibold));
        if (prominent && OperatingSystem.IsIOSVersionAtLeast(26))
        {
            var config = UIButtonConfiguration.ProminentGlassButtonConfiguration;
            config.Image = image;
            config.BaseBackgroundColor = Blue.ToPlatform();
            config.BaseForegroundColor = UIColor.White;
            native.BackgroundColor = UIColor.Clear;
            native.TintColor = Blue.ToPlatform();
            native.Configuration = config;
        }
        else
        {
            native.TintColor = button.TextColor.ToPlatform();
            native.SetImage(image, UIControlState.Normal);
        }
        native.AccessibilityLabel = SemanticProperties.GetDescription(button);
    }

    private static View Glass()
    {
        var backdrop = new Microsoft.Maui.Controls.ContentView { InputTransparent = true };
        backdrop.HandlerChanged += (_, _) =>
        {
            if (backdrop.Handler?.PlatformView is not UIView host) return;
            UIVisualEffect effect = OperatingSystem.IsIOSVersionAtLeast(26)
                ? UIGlassEffect.Create(UIGlassEffectStyle.Regular)
                : UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemMaterial);
            var material = new UIVisualEffectView(effect)
            {
                Frame = host.Bounds,
                AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
                UserInteractionEnabled = false,
            };
            material.Layer.CornerRadius = 28;
            material.ClipsToBounds = true;
            host.AddSubview(material);
        };
        return backdrop;
    }
}
