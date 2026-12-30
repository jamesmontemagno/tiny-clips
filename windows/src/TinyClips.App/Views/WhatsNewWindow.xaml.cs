using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.App;

/// <summary>
/// Shown once per content revision to introduce the release's highlights.
/// New installations see onboarding instead.
/// </summary>
public sealed partial class WhatsNewWindow : Window
{
    private const int MinimumWidthDip = 480;
    private const int MinimumHeightDip = 560;

    private readonly ICaptureSettings _settings;
    private readonly WindowChromeController _chromeController;

    public WhatsNewWindow()
    {
        _settings = App.Services.GetRequiredService<ICaptureSettings>();

        InitializeComponent();
        Title = AppText.Get("WelcomeNewsTitle");
        WindowCaptureVisibility.Register(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(AppWindow, hwnd, 760, 900);
        _chromeController = new WindowChromeController(this, RootGrid, MinimumWidthDip, MinimumHeightDip);

        RootGrid.RequestedTheme = _settings.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        Closed += (_, _) => MarkSeen();
    }

    /// <summary>
    /// True when this content revision has not been dismissed yet. First-run users see onboarding
    /// instead; <see cref="MarkSeenForCurrentVersion"/> keeps them from also getting this window
    /// on their second launch. Legacy values (a bare version string from before revisions existed)
    /// count as "seen nothing" — which is correct, since those users predate every revision.
    /// </summary>
    public static bool ShouldShow(ICaptureSettings settings) => WhatsNewViewModel.ShouldShow(settings);

    /// <summary>Records the current content revision (and version, for diagnostics) as seen.</summary>
    public static void MarkSeenForCurrentVersion(ICaptureSettings settings) =>
        WhatsNewViewModel.MarkSeen(settings, AppVersionInfo.GetCurrentVersionText());

    private void MarkSeen() => MarkSeenForCurrentVersion(_settings);

    private void OnDoneClicked(object sender, RoutedEventArgs e) => Close();
}
