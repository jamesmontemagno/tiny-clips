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
    [JSImport("onPaste", "images")] private static partial void OnPaste([JSMarshalAs<JSType.Function<JSType.Object>>] Action<JSObject> open);

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var home = new ContentPage { Title = "Tiny Clips", SafeAreaEdges = SafeAreaEdges.All };
        Surface(home);
        async void Start(bool paste, JSObject? image = null)
        {
            using var clipboardImage = image;
            if (home.Navigation.ModalStack.Count > 0 || home.Content is Welcome { ManagingDraft: true }) return;
            await Guard(home, async () =>
            {
                // Revision one can be saved explicitly even before the first mark.
                if (await Media.Import(home, paste: paste, image: clipboardImage) is { } source)
                    await home.Navigation.PushModalAsync(new EditorPage(new(PhotoScene.Open(source), revision: 1), null));
            }, "ImportFailed");
        }
        var welcome = new Welcome(paste => Start(paste));
        home.Content = welcome;
        home.Loaded += (_, _) => welcome.Refresh(home);
        BrowserDraft.Watch(async (id, previewOnly) =>
        {
            if (id != null) welcome.InvalidatePreview(id);
            if (previewOnly) return;
            if (home.Navigation.ModalStack.FirstOrDefault() is EditorPage editor) await editor.CheckDraft(id);
            else welcome.Refresh(home);
        });
        OnPaste(image => Start(true, image));
        var root = new NavigationPage(home);
        var window = new Window(root);
        // Capture the trigger before the transition: a nested push can finish before its parent.
        window.ModalPushing += (_, _) => Cover(Element(window.Navigation.ModalStack.LastOrDefault() ?? root));
        window.ModalPushed += async (_, e) =>
        {
            Show(Element(e.Modal), e.Modal.Title);
            if (e.Modal is EditorPage editor)
            {
                editor.ShowDraftStatus();
                await editor.CheckDraft();
            }
        };
        window.ModalPopped += (_, e) =>
        {
            Restore();
            if (e.Modal is EditorPage) welcome.Refresh(home);
        };
        return window;
    }

    private static JSObject Element(Page page) => ((WebElement)page.Handler!.PlatformView!).Js;
}

internal static partial class Media
{
    [JSImport("choose", "images")] private static partial Task<string> Choose(int maximum, bool paste, JSObject? image);
    [JSImport("take", "images")] private static partial byte[] Take();
    [JSImport("download", "images")] private static partial void Download(byte[] bytes, string type);
    [JSImport("offerDesktop", "navigation")] private static partial void OfferDesktop(
        string heading, string detail, string action, string newTab, string dismiss);
    private static bool readingImage;
    public static bool ReadingImage => readingImage;
    private static bool offeredDesktop;

    public static async Task<PhotoAsset?> Import(Page page, long budget = PhotoAsset.MaximumPixels,
        bool paste = false, JSObject? image = null)
    {
        if (readingImage) return null;
        readingImage = true;
        string notice;
        try
        {
            switch (await Choose(PhotoAsset.MaximumBytes, paste, image))
            {
                case "image": return PhotoAsset.Decode(Take(), budget);
                case "cancel": return null;
                case "limit": throw new PhotoLimitException();
                case "empty": notice = L("EmptyClipboard"); break;
                case "blocked": notice = L("WebPasteBlocked"); break;
                default: throw new InvalidDataException("Unsupported image.");
            }
        }
        catch (JSException e) { throw new IOException("Could not load image.", e); }
        finally { readingImage = false; }
        // Shiny closes the dialog before its task completes. Allow an immediate paste retry.
        await page.DisplayAlertAsync(L("WebPasteImage"), notice, L("Ok"));
        return null;
    }

    public static Task<bool> Send(string destination, byte[] data, string extension)
    {
        if (destination != "Download") throw new NotSupportedException();
        try { Download(data, extension); }
        catch (JSException e) { throw new IOException("Could not start download.", e); }
        if (!offeredDesktop)
        {
            OfferDesktop(L("WebDesktopTitle"), L("WebDesktopDetail"), L("WebDesktopAction"), L("WebNewTab"), L("Dismiss"));
            offeredDesktop = true;
        }
        return Task.FromResult(false); // Browsers don't report download completion.
    }
}
