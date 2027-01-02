using Microsoft.Maui.Platform;
using UIKit;
using PageStyle = Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific;

namespace TinyClips.Mobile;

internal sealed partial class Panel
{
    public static SymbolButton MenuButton(Func<string[]> actions, Action<string> select)
    {
        var button = Icon("More", () => { });
        button.HandlerChanged += (_, _) =>
        {
            if (button.Handler?.PlatformView is not UIButton native) return;
            var items = UIDeferredMenuElement.CreateUncached(complete => complete(actions().Select(key =>
                UIAction.Create(L(key), UIImage.GetSystemImage(Symbols.Get(key).Apple), key, _ => select(key))).ToArray()));
            native.Menu = UIMenu.Create([items]);
            native.ShowsMenuAsPrimaryAction = true;
        };
        return button;
    }

    private static void ConfigurePresentation(ContentPage page, bool large)
    {
        PageStyle.Page.SetModalPresentationStyle(page.On<Microsoft.Maui.Controls.PlatformConfiguration.iOS>(), PageStyle.UIModalPresentationStyle.PageSheet);
        page.Loaded += (_, _) =>
        {
            var controller = Platform.GetCurrentUIViewController();
            if (controller?.SheetPresentationController is not { } sheet) return;
            sheet.PrefersGrabberVisible = true;
            if (!large) sheet.Detents = [UISheetPresentationControllerDetent.CreateMediumDetent(), UISheetPresentationControllerDetent.CreateLargeDetent()];
        };
    }

    public static async Task<InkColor?> PickColor(Page page, InkColor initial, bool opaque)
    {
        var controller = Platform.GetCurrentUIViewController() ?? throw new NotSupportedException();
        var result = new TaskCompletionSource<InkColor?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var picker = new UIColorPickerViewController { SelectedColor = initial.MauiColor().ToPlatform(), SupportsAlpha = !opaque,
            ModalInPresentation = true };
        using var listener = new ColorDelegate(result);
        picker.Delegate = listener;
        await controller.PresentViewControllerAsync(picker, true);
        return await result.Task;
    }

    private sealed class ColorDelegate(TaskCompletionSource<InkColor?> result) : UIColorPickerViewControllerDelegate
    {
        public override void DidFinish(UIColorPickerViewController controller)
        {
            var color = controller.SelectedColor.ToColor() ?? throw new InvalidOperationException("No selected color.");
            result.TrySetResult(InkColorOf(color));
        }
    }
}
