using System.Runtime.InteropServices.JavaScript;
using Microsoft.Maui.Essentials.Web;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platform.Web;
using Microsoft.Maui.Platform.Web.Hosting;
using SkiaSharp;

namespace TinyClips.Mobile;

internal sealed class Program : WebMauiApplication
{
    public static Task Main() => new Program().RunAsync();
    protected override MauiApp CreateMauiApp()
    {
        using var stream = EditorPage.OpenResource("PhotoFont");
        PhotoText.PackagedFace = SKTypeface.FromStream(stream) ?? throw new InvalidDataException("Missing browser typeface.");
        return MauiApp.CreateBuilder().UseMauiAppWeb(_ => new WebApp()).UseWebEssentials().UseSkiaSharpWeb().Build();
    }
}

internal sealed partial class WebApp : Application
{
    [JSImport("cover", "navigation")] private static partial void Cover(JSObject previous);
    [JSImport("show", "navigation")] private static partial void Show(JSObject page, string title);
    [JSImport("restore", "navigation")] private static partial void Restore();

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var home = new ContentPage { Title = "Tiny Clips", SafeAreaEdges = SafeAreaEdges.All };
        Surface(home);
        home.Content = new Welcome(async _ => await Guard(home, async () =>
        {
            if (await Media.Import(home) is { } source)
                await home.Navigation.PushModalAsync(new EditorPage(new(PhotoScene.Open(source))));
        }, "ImportFailed"));
        var root = new NavigationPage(home);
        var window = new Window(root);
        // Capture the trigger before the transition: a nested push can finish before its parent.
        window.ModalPushing += (_, _) => Cover(Element(window.Navigation.ModalStack.LastOrDefault() ?? root));
        window.ModalPushed += (_, e) => Show(Element(e.Modal), e.Modal.Title);
        window.ModalPopped += (_, _) => Restore();
        return window;
    }

    private static JSObject Element(Page page) => ((WebElement)page.Handler!.PlatformView!).Js;
}

internal static partial class Media
{
    [JSImport("choose", "images")] private static partial Task<int> Choose(int maximum);
    [JSImport("take", "images")] private static partial byte[] Take();
    [JSImport("download", "images")] private static partial void Download(byte[] bytes, string type);

    public static async Task<PhotoAsset?> Import(Page page, long budget = PhotoAsset.MaximumPixels)
    {
        try
        {
            return await Choose(PhotoAsset.MaximumBytes) switch
            {
                0 => null,
                1 => PhotoAsset.Decode(Take(), budget),
                _ => throw new PhotoLimitException(),
            };
        }
        catch (JSException e) { throw new IOException("Could not load image.", e); }
    }

    public static Task<bool> Send(string destination, byte[] data, string extension)
    {
        if (destination != "Download") throw new NotSupportedException();
        Download(data, extension);
        return Task.FromResult(false); // Browsers don't report download completion.
    }
}
