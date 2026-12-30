using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.App;

/// <summary>
/// Offline, read-only handbook with stable feature-topic identifiers.
/// </summary>
public sealed partial class GuideWindow : Window
{
    // Each guide tab scrolls independently; native tab overflow keeps every topic reachable
    // at the minimum width while the header and topic navigation stay visible.
    private const int MinimumWidthDip  = 460;
    private const int MinimumHeightDip = 400;

    private readonly WindowChromeController _chromeController;

    /// <summary>The lower-case identifier of the currently selected topic.</summary>
    public string SelectedTopic => GuideTabs.SelectedItem is TabViewItem { Tag: string topic }
        ? topic
        : throw new InvalidOperationException("Guide topic invariant violated: the selected tab must have a string topic ID.");

    /// <summary>
    /// Selects a handbook topic on this window without reopening it or changing its page content.
    /// Call on the UI thread. Identifiers are exact and lower-case; invalid input leaves selection unchanged.
    /// </summary>
    /// <exception cref="ArgumentException">The identifier is not a Guide topic.</exception>
    public void SelectTopic(string topic)
    {
        foreach (var tab in GuideTabs.TabItems.OfType<TabViewItem>())
        {
            if (string.Equals(tab.Tag as string, topic, StringComparison.Ordinal))
            {
                GuideTabs.SelectedItem = tab;
                return;
            }
        }

        throw new ArgumentException("Unknown Guide topic.", nameof(topic));
    }

    public GuideWindow()
    {
        InitializeComponent();
        Title = AppText.Get("GuideWindowTitle");
#if TINYCLIPS_NIGHTLY_BUILD
        AgentSetupCommands.Text = AgentControlSetup.Current.Command(AgentSetupCommands.Text);
#endif
        WindowCaptureVisibility.Register(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(AppWindow, hwnd, 720, 660);

        // WindowChromeController owns: icon-on-activation, DIP minimum enforcement, XamlRoot
        // scale tracking, and cleanup of all three on Closed.
        _chromeController = new WindowChromeController(this, RootGrid, MinimumWidthDip, MinimumHeightDip);

        var settings = App.Services.GetRequiredService<ICaptureSettings>();
        RootGrid.RequestedTheme = settings.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        RefreshShortcuts();
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                RefreshShortcuts();
            }
        };
    }

    private void RefreshShortcuts()
    {
        var hotKeys = App.Services.GetRequiredService<IHotKeyService>();
        ScreenshotShortcut.Text = hotKeys.GetBinding(HotKeyAction.Screenshot).DisplayString;
        ScreenshotRegionShortcut.Text = hotKeys.GetBinding(HotKeyAction.ScreenshotRegion).DisplayString;
        ScreenshotWindowShortcut.Text = hotKeys.GetBinding(HotKeyAction.ScreenshotWindow).DisplayString;
        ScreenshotScreenShortcut.Text = hotKeys.GetBinding(HotKeyAction.ScreenshotScreen).DisplayString;
        VideoShortcut.Text = hotKeys.GetBinding(HotKeyAction.RecordVideo).DisplayString;
        StudioRecordingShortcut.Text = hotKeys.GetBinding(HotKeyAction.StudioRecording).DisplayString;
        GifShortcut.Text = hotKeys.GetBinding(HotKeyAction.RecordGif).DisplayString;
        OcrShortcut.Text = hotKeys.GetBinding(HotKeyAction.RecognizeText).DisplayString;
        StopRecordingShortcut.Text = hotKeys.GetStopBinding().DisplayString;
    }
}
