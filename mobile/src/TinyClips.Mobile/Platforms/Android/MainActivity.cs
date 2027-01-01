using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using AndroidX.Core.Content;
using Uri = Android.Net.Uri;

namespace TinyClips.Mobile;

[Android.App.Application]
public class MainApplication(nint handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership)
{
    protected override MauiApp CreateMauiApp() => App.Create();
}

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout
                         | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.FontScale)]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "image/*")]
public class MainActivity : MauiAppCompatActivity, IActivityResultCallback
{
    private ActivityResultLauncher? launcher;
    private TaskCompletionSource<ActivityResult>? pending;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) SetRecentsScreenshotEnabled(false);
        else Window!.AddFlags(Android.Views.WindowManagerFlags.Secure);
        launcher = RegisterForActivityResult(new ActivityResultContracts.StartActivityForResult(), this);
        if (savedInstanceState == null && Intent is { } initial && !initial.Flags.HasFlag(ActivityFlags.LaunchedFromHistory)) Receive(initial);
    }

    public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        if (Window is not { } window || AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView) is not { } bars) return;
        var light = (newConfig.UiMode & Android.Content.Res.UiMode.NightMask) != Android.Content.Res.UiMode.NightYes;
        bars.AppearanceLightStatusBars = light;
        bars.AppearanceLightNavigationBars = light;
        // MAUI opens modal pages in their own windows, separate from the activity.
        if (!OperatingSystem.IsAndroidVersionAtLeast(30) ||
            Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Page is not { } page) return;
        const int mask = (int)(Android.Views.WindowInsetsControllerAppearance.LightStatusBars |
            Android.Views.WindowInsetsControllerAppearance.LightNavigationBars);
        foreach (var modal in page.Navigation.ModalStack)
            if (modal.Handler?.PlatformView is Android.Views.View view)
                view.WindowInsetsController?.SetSystemBarsAppearance(light ? mask : 0, mask);
    }

    internal async Task<ActivityResult> Pick(Intent intent)
    {
        if (pending != null || launcher == null) throw new NotSupportedException();
        pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            launcher.Launch(intent);
            return await pending.Task;
        }
        finally { pending = null; }
    }

    public void OnActivityResult(Java.Lang.Object? result)
    {
        if (result is ActivityResult completed) pending?.TrySetResult(completed);
        else pending?.TrySetException(new IOException("No picker result."));
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent != null) Receive(intent);
    }

    private async void Receive(Intent incoming)
    {
        if (incoming.Action != Intent.ActionSend) return;
        try
        {
            var stream = IntentCompat.GetParcelableExtra(incoming, Intent.ExtraStream, Java.Lang.Class.FromType(typeof(Uri))) as Uri;
            if (incoming.Type?.StartsWith("image/", StringComparison.Ordinal) != true || stream?.Scheme != "content"
                || !incoming.Flags.HasFlag(ActivityFlags.GrantReadUriPermission) || stream.Authority == PackageName + ".images"
                || CheckUriPermission(stream, Android.OS.Process.MyPid(), Android.OS.Process.MyUid(), ActivityFlags.GrantReadUriPermission) != Permission.Granted)
                throw new UnauthorizedAccessException();
            incoming.SetAction(Intent.ActionMain);
            await Task.Run(() =>
            {
                using var file = Media.ReadImageUri(stream);
                Inbox.Store(file);
            });
            var root = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Page as NavigationPage;
            if (root?.RootPage is LibraryPage home) home.RefreshInbox();
            if (root?.Navigation.ModalStack.Count > 0) Notify(L("InboxSaved"));
        }
        catch (Exception e) when (IsUserError(e))
        {
            System.Diagnostics.Trace.TraceWarning("Image share failed: {0}", e.GetType().Name);
            Notify(L("ReceiveFailed"));
        }
    }

    private void Notify(string text) => Android.Widget.Toast.MakeText(this, text, Android.Widget.ToastLength.Long)!.Show();
}
