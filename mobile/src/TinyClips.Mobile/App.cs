using SkiaSharp.Views.Maui.Controls.Hosting;
#if ANDROID
using Shiny;
using AndroidConfig = Microsoft.Maui.Controls.PlatformConfiguration.AndroidSpecific;
#endif

namespace TinyClips.Mobile;

internal sealed class App : Application
{
    public static MauiApp Create()
    {
        var builder = MauiApp.CreateBuilder().UseMauiApp<App>().UseSkiaSharp();
#if IOS
        builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<GlassGroup, GlassGroupHandler>());
#elif ANDROID
        builder.UseShinyControls().ConfigureFonts(fonts => fonts.AddFont("Symbols.ttf", "Symbols"));
#endif
        return builder.Build();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var home = new LibraryPage();
        var window = new Window(new NavigationPage(home));
#if IOS
        Ui.ProtectSwitcher(window);
#elif ANDROID
        // Modal editors inherit the activity's soft-input mode. Pan hides the canvas behind the keyboard.
        AndroidConfig.Application.SetWindowSoftInputModeAdjust(this, AndroidConfig.WindowSoftInputModeAdjust.Resize);
#endif
        window.Activated += (_, _) => home.RefreshInbox();
        return window;
    }
}
