using UIKit;
using Microsoft.Maui.Platform;

namespace TinyClips.Mobile;

internal static partial class Ui
{
    public static void SetSymbol(Button button, string symbol, bool prominent)
    {
        if (button.Handler?.PlatformView is not UIButton native) return;
        var image = UIImage.GetSystemImage(symbol, UIImageSymbolConfiguration.Create((float)button.FontSize, UIImageSymbolWeight.Semibold));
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
            native.TintColor = button.TextColor?.ToPlatform() ?? UIColor.Label;
            native.SetImage(image?.ImageWithRenderingMode(UIImageRenderingMode.AlwaysTemplate), UIControlState.Normal);
        }
        native.AccessibilityLabel = SemanticProperties.GetDescription(button);
    }

    private static void UseGlassLabel(Button button)
    {
        button.RemoveBinding(Button.TextColorProperty);
        button.ClearValue(Button.TextColorProperty);
        button.HandlerChanged += (_, _) =>
        {
            if (button.Handler?.PlatformView is UIButton native) native.SetTitleColor(UIColor.Label, UIControlState.Normal);
        };
    }
}

internal sealed class GlassGroup : Microsoft.Maui.Controls.ContentView;

internal sealed class GlassGroupHandler() : Microsoft.Maui.Handlers.ContentViewHandler(GlassMapper)
{
    private static readonly PropertyMapper<IContentView, GlassGroupHandler> GlassMapper = new(Mapper)
    {
        [nameof(IContentView.Content)] = MapMaterial,
    };

    private static void MapMaterial(GlassGroupHandler handler, IContentView group)
    {
        var host = handler.PlatformView;
        host.ClearSubviews();
        if (group.PresentedContent is not { } content) return;
        UIVisualEffect effect = OperatingSystem.IsIOSVersionAtLeast(26)
            ? UIGlassEffect.Create(UIGlassEffectStyle.Regular)
            : UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemMaterial);
        var material = new UIVisualEffectView(effect)
        {
            Frame = host.Bounds, ClipsToBounds = true,
            AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
        };
        material.Layer.CornerRadius = 28;
        // Only descendants of the material inherit its light/dark appearance as the photo moves.
        material.ContentView.AddSubview(content.ToPlatform(handler.MauiContext!));
        host.AddSubview(material);
    }
}
