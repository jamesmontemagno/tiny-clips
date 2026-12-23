using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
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
    public string AppHeading => BuildFlavor.IsNightlyBuild ? BuildFlavor.DisplayName : "Tiny Clips for Windows";

    public AboutSettingsSection(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        _realizationScope = viewModel.BeginSectionRealization(SettingsSectionKind.About);
        _updateService = App.Services.GetRequiredService<IAppUpdateService>();
        InitializeComponent();
        SectionLifecycle.HookFirstLoad(this, viewModel, _realizationScope);

        ApplyBuildFlavorVisibility();
        UpdateAboutInfo();
        ApplyUpdateCheckResult(_updateService.LastResult);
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
                notices = $"The notices could not be read: {ex.Message}";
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
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(text, "Third-party notices");
            var dialog = new ContentDialog
            {
                Title = "Third-party notices",
                Content = text,
                CloseButtonText = "Close",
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

        AboutVersionText.Text = $"Version {_appVersion}";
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
            UpdateStatusText.Text = "Check for updates to see whether a newer version is available.";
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
                UpdateStatusText.Text = $"You're up to date (v{result.CurrentVersion}).";
                CopyWingetCommandButton.Visibility = Visibility.Collapsed;
                OpenLatestReleaseButton.Visibility = Visibility.Collapsed;
                break;
            case AppUpdateStatus.UpdateAvailable:
                UpdateStatusText.Text = $"Update available: v{result.LatestVersion} (current v{result.CurrentVersion}).";
                CopyWingetCommandButton.Visibility = Visibility.Visible;
                OpenLatestReleaseButton.Visibility = result.ReleaseUri is not null ? Visibility.Visible : Visibility.Collapsed;
                InstallUpdateButton.Visibility = TryGetAppInstallerFeed() is not null ? Visibility.Visible : Visibility.Collapsed;
                break;
            default:
                UpdateStatusText.Text = $"Couldn't check for updates: {result.Message ?? "Unknown error."}";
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
            UpdateStatusText.Text = "Checking for updates...";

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
            ApplyUpdateCheckResult(AppUpdateCheckResult.Failed(AppVersionInfo.GetCurrentVersion(), "Unexpected error while checking for updates."));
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
            SetStatus(UpdateStatusText, "This install has no App Installer update feed. Use winget or the latest release instead.");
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
            SetNightlyUpdateStatus("Checking for Nightly updates...");

            var package = App.FindAppInstallerPackage();
            if (package is null)
            {
                SetNightlyUpdateStatus("No App Installer update feed is registered. Use the Nightly installer to enable updates.");
                return;
            }

            var result = await package.CheckUpdateAvailabilityAsync().AsTask(cancellationToken);
            switch (result.Availability)
            {
                case PackageUpdateAvailability.Available:
                case PackageUpdateAvailability.Required:
                    InstallNightlyUpdateButton.Visibility = Visibility.Visible;
                    SetNightlyUpdateStatus("A Nightly update is available. Update now to install it; Tiny Clips closes and reopens.");
                    break;
                case PackageUpdateAvailability.NoUpdates:
                    SetNightlyUpdateStatus("You're on the latest Nightly build.");
                    break;
                default:
                    Debug.WriteLine($"Nightly update check returned {result.Availability}: {result.ExtendedError}");
                    SetNightlyUpdateStatus("Couldn't check for Nightly updates. Try again or get the latest Nightly installer.");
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
            SetNightlyUpdateStatus("Couldn't check for Nightly updates. Try again or get the latest Nightly installer.");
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
            SetNightlyUpdateStatus("No App Installer update feed is registered. Use the Nightly installer to enable updates.");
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
            SetStatus(status, "Downloading the update... Tiny Clips closes and reopens when it's installed.");
            var lastReported = -1;
            var progress = new Progress<double>(percent =>
            {
                // Announce in steps of ten so a screen reader isn't flooded.
                var step = (int)percent / 10 * 10;
                if (step > lastReported)
                {
                    lastReported = step;
                    SetStatus(status, $"Installing the update ({step}%)... Tiny Clips closes and reopens when it's done.");
                }
            });

            var result = await app.InstallAppInstallerUpdateAsync(feed, progress);
            switch (result.Status)
            {
                case PackageUpdateInstallStatus.Installed:
                    installButton.Visibility = Visibility.Collapsed;
                    SetStatus(status, "The update is installed. Restart Tiny Clips to finish.");
                    break;
                case PackageUpdateInstallStatus.UpToDate:
                    installButton.Visibility = Visibility.Collapsed;
                    SetStatus(status, "The update feed has nothing newer yet. Try again later, or use winget or the latest release.");
                    break;
                case PackageUpdateInstallStatus.Blocked:
                    SetStatus(status, result.Message ?? "The update can't be installed right now.");
                    break;
                default:
                    SetStatus(status, $"Couldn't install the update: {result.Message ?? "Unknown error."}");
                    break;
            }
        }
        catch (Exception ex)
        {
            // An async void caller: an exception that got out would end the app.
            Debug.WriteLine($"Installing the update failed unexpectedly: {ex}");
            SetStatus(status, "Couldn't install the update. Try again later.");
        }
        finally
        {
            installButton.IsEnabled = true;
            checkButton.IsEnabled = true;
        }
    }

    private static App? AppInstance => Application.Current as App;

    private const string CheckStoppedByCaptureMessage = "A capture started, so the update check stopped. Check again when it's finished.";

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
            SetStatus(status, reason ?? "Try again later.");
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
            UpdateStatusText.Text = "Copied: winget upgrade command. Run it in Terminal to update.";
            CopyFeedback.Show(CopyWingetCommandButton);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Copy winget command failed: {ex}");
            UpdateStatusText.Text = "Couldn't copy the winget command.";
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
            UpdateStatusText.Text = "Couldn't open the latest release page.";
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
