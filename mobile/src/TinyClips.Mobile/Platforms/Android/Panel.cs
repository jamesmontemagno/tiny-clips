using Google.Android.Material.BottomSheet;
using Microsoft.Maui.Platform;

namespace TinyClips.Mobile;

internal sealed partial class Panel
{
    public static SymbolButton MenuButton(string[] keys, Action<string> select)
    {
        var button = Icon("More", () => { });
        button.Clicked += (_, _) =>
        {
            if (button.Handler?.PlatformView is not Android.Views.View anchor) return;
            var menu = new AndroidX.AppCompat.Widget.PopupMenu(anchor.Context!, anchor);
            var items = menu.Menu ?? throw new InvalidOperationException("Missing native menu.");
            for (int i = 0; i < keys.Length; i++) items.Add(0, i, i, new Java.Lang.String(L(keys[i])));
            menu.MenuItemClick += (_, e) => { if (e.Item != null) select(keys[e.Item.ItemId]); };
            menu.Show();
        };
        return button;
    }

    private async Task<bool> BottomSheet(bool large)
    {
        var context = Owner.Handler?.MauiContext ?? throw new InvalidOperationException("No active page.");
        var activity = Platform.CurrentActivity ?? throw new NotSupportedException();
        using var dialog = new BottomSheetDialog(activity);
        var host = new Microsoft.Maui.Controls.ContentView { Content = this };
        var layout = new Android.Widget.LinearLayout(dialog.Context) { Orientation = Android.Widget.Orientation.Vertical };
        var handle = new BottomSheetDragHandleView(dialog.Context);
        var app = Application.Current!;
        void ThemeSheet(object? sender, AppThemeChangedEventArgs e)
        {
            var light = e.RequestedTheme != AppTheme.Dark;
            if (layout.Parent is Android.Views.View sheet)
            {
                var color = Android.Content.Res.ColorStateList.ValueOf((light ? Paper : Night).ToPlatform());
                sheet.BackgroundTintList = color;
                if (sheet.Background is Google.Android.Material.Shape.MaterialShapeDrawable shape) shape.FillColor = color;
            }
            handle.ImageTintList = Android.Content.Res.ColorStateList.ValueOf((light ? MutedInk : MutedChalk).ToPlatform());
            if (dialog.Window is { } window && AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView) is { } bars)
            {
                bars.AppearanceLightStatusBars = bars.AppearanceLightNavigationBars = light;
                // Material caches the sheet's fill color for status-bar contrast when it receives insets.
                window.DecorView.RequestApplyInsets();
            }
        }

        // A dialog owns the native view. Keep the logical parent so MAUI still propagates theme changes.
        Owner.AddLogicalChild(host);
        try
        {
            layout.AddView(handle, -1, (int)activity.ToPixels(32));
            layout.AddView(host.ToPlatform(context), -1, -1);
            dialog.SetContentView(layout, new Android.Views.ViewGroup.LayoutParams(-1, -1));
            dialog.DismissEvent += (_, _) => End(false);
            dialog.Behavior.PeekHeight = activity.Window!.DecorView.Height * 2 / 3;
            if (large) dialog.Behavior.State = BottomSheetBehavior.StateExpanded;
            dialog.Show();
            app.RequestedThemeChanged += ThemeSheet;
            ThemeSheet(app, new(app.RequestedTheme));
            return await Result;
        }
        finally
        {
            app.RequestedThemeChanged -= ThemeSheet;
            if (dialog.IsShowing) dialog.Dismiss();
            Owner.RemoveLogicalChild(host);
            host.DisconnectHandlers();
        }
    }
}
