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
#if MOBILE_REPORTING
        CrashReporting.Initialize();
#endif
        var builder = MauiApp.CreateBuilder().UseMauiApp<App>().UseSkiaSharp();
#if IOS
        builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<GlassGroup, GlassGroupHandler>());
#elif ANDROID
        builder.UseShinyControls().ConfigureFonts(fonts => fonts.AddFont("Symbols.ttf", "Symbols"));
#endif
        return builder.Build();
    }

    internal static LibraryPage Home => (Current?.Windows.FirstOrDefault()?.Page as NavigationPage)?.RootPage as LibraryPage
        ?? throw new NotSupportedException();

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var home = new LibraryPage();
        var navigation = new NavigationPage(home);
        var window = new Window(navigation);
#if IOS
        Ui.ProtectSwitcher(window);
#elif ANDROID
        navigation.SetAppThemeColor(NavigationPage.BarBackgroundColorProperty, Paper, Night);
        navigation.SetAppThemeColor(NavigationPage.BarTextColorProperty, Ink, Chalk);
        // Modal editors inherit the activity's soft-input mode. Pan hides the canvas behind the keyboard.
        AndroidConfig.Application.SetWindowSoftInputModeAdjust(this, AndroidConfig.WindowSoftInputModeAdjust.Resize);
#endif
        window.Activated += (_, _) => home.SetActive(true);
        window.Deactivated += (_, _) => home.SetActive(false);
        return window;
    }
}
