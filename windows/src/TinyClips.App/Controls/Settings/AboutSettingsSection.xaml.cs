using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Controls;
using TinyClips.Core.Services;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace TinyClips.App.Settings.Sections;

/// <summary>App version, update messaging, GitHub links, and the notices for what others made.</summary>
public sealed partial class AboutSettingsSection : UserControl
{
    private const string WingetUpgradeCommand = "winget upgrade Refractored.TinyClips";
    private static readonly Uri RepositoryUri = new("https://github.com/jamesmontemagno/tiny-clips");

    // Shipped next to the app, with the file it is about.
    private static readonly string ThirdPartyNoticesPath =
        System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "THIRD-PARTY-NOTICES.txt");

    private readonly IDisposable _realizationScope;
    private readonly IAppUpdateService _updateService;
    private Uri? _detailedIssueUri;
    private Uri? _latestReleaseUri;
    private string _appVersion = "1.0.0";
    private bool _isShowingNotices;

    public SettingsViewModel ViewModel { get; }

    public bool IsStoreBuild => BuildFlavor.IsStoreBuild;
    public bool IsDirectBuild => BuildFlavor.IsDirectBuild && !BuildFlavor.IsNightlyBuild;
    public string AppHeading => BuildFlavor.IsNightlyBuild ? BuildFlavor.DisplayName : AppText.Get("ExtraPrefAppHeading");

    public AboutSettingsSection(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        _realizationScope = viewModel.BeginSectionRealization(SettingsSectionKind.About);
        _updateService = App.Services.GetRequiredService<IAppUpdateService>();
        InitializeComponent();
        AutomationProperties.SetName(DiagnosticReportingToggle, AppText.Get("ExtraPrefSendDiagnostics.Header"));
        AutomationProperties.SetHelpText(DiagnosticReportingToggle, AppText.Get("ExtraPrefSendDiagnostics.Description"));
        DiagnosticReportingToggle.IsOn = DiagnosticReporting.IsEnabled;
        DiagnosticReportingToggle.Toggled += OnDiagnosticReportingToggled;
        SectionLifecycle.HookFirstLoad(this, viewModel, _realizationScope);

        ApplyBuildFlavorVisibility();
        UpdateAboutInfo();
        ApplyUpdateCheckResult(_updateService.LastResult);
    }

    private void OnDiagnosticReportingToggled(object sender, RoutedEventArgs e)
    {
        if (DiagnosticReportingToggle.IsOn == DiagnosticReporting.IsEnabled)
        {
            return;
        }

        DiagnosticReportingError.IsOpen = !DiagnosticReporting.TrySetEnabled(DiagnosticReportingToggle.IsOn);
        DiagnosticReportingToggle.IsOn = DiagnosticReporting.IsEnabled;
    }

    private void ApplyBuildFlavorVisibility()
    {
        DirectBuildUpdatesCard.Visibility = IsDirectBuild ? Visibility.Visible : Visibility.Collapsed;
        StoreBuildUpdatesCard.Visibility = IsStoreBuild ? Visibility.Visible : Visibility.Collapsed;
        NightlyBuildUpdatesCard.Visibility = BuildFlavor.IsNightlyBuild ? Visibility.Visible : Visibility.Collapsed;
        ThirdPartyNoticesCard.Visibility = System.IO.File.Exists(ThirdPartyNoticesPath) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows the notices in a dialog: the app can always read its own files, which another app may not.</summary>
    private async void OnShowThirdPartyNoticesClicked(object sender, RoutedEventArgs e)
    {
        // A second press while the file is being read would ask for a second dialog.
        if (_isShowingNotices)
        {
            return;
        }

        _isShowingNotices = true;
        try
        {
            string notices;
            try
            {
                notices = await System.IO.File.ReadAllTextAsync(ThirdPartyNoticesPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Reading the third-party notices failed: {ex}");
                notices = AppText.Format("ExtraPrefNoticesError", ex.Message);
            }

            // The section may have left the window while the file was read.
            if (XamlRoot is not { } xamlRoot)
            {
                return;
            }

            var text = new ScrollViewer
            {
                MaxHeight = 420,

                // A stop for the Tab key, so the arrow and Page keys scroll the text.
                IsTabStop = true,
                Content = new TextBlock
                {
                    Text = notices,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                },
            };
            var heading = AppText.Get("ExtraPrefNotices.Header");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(text, heading);
            var dialog = new ContentDialog
            {
                Title = heading,
                Content = text,
                CloseButtonText = AppText.Get("ExtraPrefClose"),
            };

            // Another dialog of Settings may have opened while the file was read. The notices
            // are then not shown, and the button is there to be pressed again.
            await SettingsDialog.TryShowAsync(dialog, xamlRoot);
        }
        catch (Exception ex)
        {
            // An async void handler: an exception that got out would end the app.
            Debug.WriteLine($"Showing the third-party notices failed: {ex}");
        }
        finally
        {
            _isShowingNotices = false;
        }
    }

    private void UpdateAboutInfo()
    {
        _appVersion = BuildFlavor.IsNightlyBuild
            ? QuickBugReport.GetNightlyVersionLabel(QuickBugReport.GetAppVersion())
            : QuickBugReport.GetAppVersion();

        AboutVersionText.Text = AppText.Format("ExtraPrefVersion", _appVersion);
        _detailedIssueUri = QuickBugReport.BuildDetailedIssueRequestUri(_appVersion);
        AboutCopyrightText.Text = $"© {DateTime.Now.Year} Refractored LLC";
    }

    private void ApplyUpdateCheckResult(AppUpdateCheckResult? result)
    {
        if (!IsDirectBuild)
        {
            return;
        }

        if (result is null)
        {
            UpdateStatusText.Text = AppText.Get("ExtraPrefCheckStatus");
            CopyWingetCommandButton.Visibility = Visibility.Collapsed;
            OpenLatestReleaseButton.Visibility = Visibility.Collapsed;
            InstallUpdateButton.Visibility = Visibility.Collapsed;
            _latestReleaseUri = null;
            return;
        }

        _latestReleaseUri = result.ReleaseUri;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        switch (result.Status)
        {
            case AppUpdateStatus.UpToDate:
                UpdateStatusText.Text = AppText.Format("ExtraPrefCurrent", result.CurrentVersion);
                CopyWingetCommandButton.Visibility = Visibility.Collapsed;
                OpenLatestReleaseButton.Visibility = Visibility.Collapsed;
                break;
            case AppUpdateStatus.UpdateAvailable:
                UpdateStatusText.Text = AppText.Format("ExtraPrefAvailable", result.LatestVersion!, result.CurrentVersion);
                CopyWingetCommandButton.Visibility = Visibility.Visible;
                OpenLatestReleaseButton.Visibility = result.ReleaseUri is not null ? Visibility.Visible : Visibility.Collapsed;
                InstallUpdateButton.Visibility = TryGetAppInstallerFeed() is not null ? Visibility.Visible : Visibility.Collapsed;
                break;
            default:
                UpdateStatusText.Text = AppText.Format("ExtraPrefCheckFailed", result.Message ?? AppText.Get("ExtraPrefUnknown"));
                CopyWingetCommandButton.Visibility = Visibility.Collapsed;
                OpenLatestReleaseButton.Visibility = Visibility.Collapsed;
                break;
        }

        FrameworkElementAutomationPeer.CreatePeerForElement(UpdateStatusText)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private async void OnCheckForUpdatesClicked(object sender, RoutedEventArgs e)
    {
        if (!TryBeginUpdateCheck(UpdateStatusText, out var cancellationToken))
        {
            return;
        }

        try
        {
            CheckForUpdatesButton.IsEnabled = false;
            UpdateStatusText.Text = AppText.Get("ExtraPrefChecking");

            var result = await _updateService.CheckForUpdatesAsync(AppVersionInfo.GetCurrentVersion(), cancellationToken);
            ApplyUpdateCheckResult(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ApplyUpdateCheckResult(_updateService.LastResult);
            SetStatus(UpdateStatusText, CheckStoppedByCaptureMessage);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Check for updates failed unexpectedly: {ex}");
            ApplyUpdateCheckResult(AppUpdateCheckResult.Failed(AppVersionInfo.GetCurrentVersion(), AppText.Get("ExtraPrefUnexpected")));
        }
        finally
        {
            CheckForUpdatesButton.IsEnabled = true;
        }
    }

    private async void OnInstallUpdateClicked(object sender, RoutedEventArgs e)
    {
        if (TryGetAppInstallerFeed() is not { } feed)
        {
            InstallUpdateButton.Visibility = Visibility.Collapsed;
            SetStatus(UpdateStatusText, AppText.Get("ExtraPrefNoFeed"));
            return;
        }

        await InstallUpdateAsync(feed, InstallUpdateButton, CheckForUpdatesButton, UpdateStatusText);
    }

    private async void OnCheckForNightlyUpdatesClicked(object sender, RoutedEventArgs e)
    {
        InstallNightlyUpdateButton.Visibility = Visibility.Collapsed;
        if (!TryBeginUpdateCheck(NightlyUpdateStatusText, out var cancellationToken))
        {
            return;
        }

        CheckForNightlyUpdatesButton.IsEnabled = false;
        try
        {
            SetNightlyUpdateStatus(AppText.Get("ExtraPrefNightlyChecking"));

            var package = App.FindAppInstallerPackage();
            if (package is null)
            {
                SetNightlyUpdateStatus(AppText.Get("ExtraPrefNightlyNoFeed"));
                return;
            }

            var result = await package.CheckUpdateAvailabilityAsync().AsTask(cancellationToken);
            switch (result.Availability)
            {
                case PackageUpdateAvailability.Available:
                case PackageUpdateAvailability.Required:
                    InstallNightlyUpdateButton.Visibility = Visibility.Visible;
                    SetNightlyUpdateStatus(AppText.Get("ExtraPrefNightlyAvailable"));
                    break;
                case PackageUpdateAvailability.NoUpdates:
                    SetNightlyUpdateStatus(AppText.Get("ExtraPrefNightlyCurrent"));
                    break;
                default:
                    Debug.WriteLine($"Nightly update check returned {result.Availability}: {result.ExtendedError}");
                    SetNightlyUpdateStatus(AppText.Get("ExtraPrefNightlyFailed"));
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetNightlyUpdateStatus(CheckStoppedByCaptureMessage);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Nightly update check failed: {ex}");
            SetNightlyUpdateStatus(AppText.Get("ExtraPrefNightlyFailed"));
        }
        finally
        {
            CheckForNightlyUpdatesButton.IsEnabled = true;
        }
    }

    private async void OnInstallNightlyUpdateClicked(object sender, RoutedEventArgs e)
    {
        if (TryGetAppInstallerFeed() is not { } feed)
        {
            InstallNightlyUpdateButton.Visibility = Visibility.Collapsed;
            SetNightlyUpdateStatus(AppText.Get("ExtraPrefNightlyNoFeed"));
            return;
        }

        await InstallUpdateAsync(feed, InstallNightlyUpdateButton, CheckForNightlyUpdatesButton, NightlyUpdateStatusText);
    }

    /// <summary>Installs from the App Installer feed; on success Windows closes and reopens Tiny Clips.</summary>
    private async Task InstallUpdateAsync(Uri feed, Button installButton, Button checkButton, TextBlock status)
    {
        if (AppInstance is not { } app)
        {
            return;
        }

        installButton.IsEnabled = false;
        checkButton.IsEnabled = false;
        try
        {
            SetStatus(status, AppText.Get("ExtraPrefDownloading"));
            var lastReported = -1;
            var progress = new Progress<double>(percent =>
            {
                // Announce in steps of ten so a screen reader isn't flooded.
                var step = (int)percent / 10 * 10;
                if (step > lastReported)
                {
                    lastReported = step;
                    SetStatus(status, AppText.Format("ExtraPrefInstalling", step / 100.0));
                }
            });

            var result = await app.InstallAppInstallerUpdateAsync(feed, progress);
            switch (result.Status)
            {
                case PackageUpdateInstallStatus.Installed:
                    installButton.Visibility = Visibility.Collapsed;
                    SetStatus(status, AppText.Get("ExtraPrefInstalled"));
                    break;
                case PackageUpdateInstallStatus.UpToDate:
                    installButton.Visibility = Visibility.Collapsed;
                    SetStatus(status, AppText.Get("ExtraPrefFeedCurrent"));
                    break;
                case PackageUpdateInstallStatus.Blocked:
                    SetStatus(status, result.Message ?? AppText.Get("ExtraPrefBlocked"));
                    break;
                default:
                    SetStatus(status, AppText.Format("ExtraPrefInstallFailed", result.Message ?? AppText.Get("ExtraPrefUnknown")));
                    break;
            }
        }
        catch (Exception ex)
        {
            // An async void caller: an exception that got out would end the app.
            Debug.WriteLine($"Installing the update failed unexpectedly: {ex}");
            SetStatus(status, AppText.Get("ExtraPrefInstallRetry"));
        }
        finally
        {
            installButton.IsEnabled = true;
            checkButton.IsEnabled = true;
        }
    }

    private static App? AppInstance => Application.Current as App;

    private static string CheckStoppedByCaptureMessage => AppText.Get("ExtraPrefCheckStopped");

    /// <summary>
    /// Starts a check that a capture starting meanwhile cancels, or shows why it can't run now.
    /// </summary>
    private static bool TryBeginUpdateCheck(TextBlock status, out CancellationToken cancellationToken)
    {
        cancellationToken = CancellationToken.None;
        if (AppInstance is not { } app)
        {
            return true;
        }

        if (app.BeginUpdateCheck(out var reason) is not { } token)
        {
            SetStatus(status, reason ?? AppText.Get("ExtraPrefRetryLater"));
            return false;
        }

        cancellationToken = token;
        return true;
    }

    private static Uri? TryGetAppInstallerFeed()
    {
        try
        {
            return App.FindAppInstallerPackage()?.GetAppInstallerInfo()?.Uri;
        }
        catch (Exception ex)
        {
            // An unpackaged run has no Package.Current.
            Debug.WriteLine($"Reading the App Installer feed failed: {ex}");
            return null;
        }
    }

    private void SetNightlyUpdateStatus(string message) => SetStatus(NightlyUpdateStatusText, message);

    private static void SetStatus(TextBlock status, string message)
    {
        status.Text = message;
        FrameworkElementAutomationPeer.CreatePeerForElement(status)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private async void OnCopyWingetCommandClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            await ClipboardService.CopyTextAsync(WingetUpgradeCommand);
            UpdateStatusText.Text = AppText.Get("ExtraPrefWingetCopied");
            CopyFeedback.Show(CopyWingetCommandButton);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Copy winget command failed: {ex}");
            UpdateStatusText.Text = AppText.Get("ExtraPrefWingetError");
        }
    }

    private void OnOpenLatestReleaseClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var target = _latestReleaseUri ?? new Uri("https://github.com/jamesmontemagno/tiny-clips/releases/latest");
            Process.Start(new ProcessStartInfo(target.ToString())
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Open latest release failed: {ex}");
            UpdateStatusText.Text = AppText.Get("ExtraPrefReleaseError");
        }
    }

    private async void OnFileBugClick(object sender, RoutedEventArgs e)
    {
        await OpenQuickBugReportAsync();
    }

    private void OnOpenRepositoryClicked(object sender, RoutedEventArgs e)
    {
        OpenExternalUri(RepositoryUri);
    }

    private void OnOpenDetailedIssueClicked(object sender, RoutedEventArgs e)
    {
        if (_detailedIssueUri is not null)
        {
            OpenExternalUri(_detailedIssueUri);
        }
    }

    private static void OpenExternalUri(Uri target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target.ToString())
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Open external URI failed: {ex}");
        }
    }

    private static Task OpenQuickBugReportAsync()
    {
        (Application.Current as App)?.OpenQuickBugReportWindow();
        return Task.CompletedTask;
    }
}
