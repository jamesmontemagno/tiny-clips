using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace TinyClips.App;

/// <summary>Result of installing an update from the package's App Installer feed.</summary>
internal enum PackageUpdateInstallStatus
{
    /// <summary>Windows registered the update without closing Tiny Clips; a restart finishes it.</summary>
    Installed,
    Blocked,
    Failed,
}

internal sealed record PackageUpdateInstallResult(PackageUpdateInstallStatus Status, string? Message = null);

public partial class App
{
    private bool _isInstallingPackageUpdate;

    // Shared by every update check in flight; a capture starting cancels them all.
    private CancellationTokenSource? _updateChecks;

    /// <summary>
    /// Starts an update check: returns the token that cancels it once a capture starts, or null
    /// with the reason it can't run now. Call on the UI thread, where captures start too.
    /// </summary>
    internal CancellationToken? BeginUpdateCheck(out string? blockedReason)
    {
        blockedReason = GetUpdateBlockedReason(forInstall: false);
        if (blockedReason is not null)
        {
            return null;
        }

        _updateChecks ??= new CancellationTokenSource();
        return _updateChecks.Token;
    }

    /// <summary>Cancels update checks in flight. Every capture start calls this.</summary>
    private void CancelUpdateChecks()
    {
        if (_updateChecks is not { } checks)
        {
            return;
        }

        _updateChecks = null;
        try
        {
            checks.Cancel();
        }
        catch (AggregateException ex)
        {
            Debug.WriteLine($"Cancelling update checks failed: {ex}");
        }
    }

    /// <summary>
    /// Why an update can't be checked for or installed now, or null when it can. A check never
    /// runs during a capture; an install also waits for open editors, since Windows closes the app.
    /// </summary>
    internal string? GetUpdateBlockedReason(bool forInstall)
    {
        if (_isExiting)
        {
            return "Tiny Clips is closing.";
        }

        if (_isInstallingPackageUpdate)
        {
            return "An update is already being installed.";
        }

        if (HasActiveCaptureWork())
        {
            return forInstall
                ? "Finish the current capture, then update."
                : "Finish the current capture, then check for updates.";
        }

        if (forInstall && HasOpenCaptureEditor())
        {
            return "Close open editors and Studio, then update. Updating closes and reopens Tiny Clips.";
        }

        return null;
    }

    /// <summary>
    /// This install's package when it was installed from an App Installer feed, or null. Windows
    /// denies update queries on <see cref="Package.Current"/> itself, so it is looked up again.
    /// </summary>
    internal static Package? FindAppInstallerPackage()
    {
        var package = new PackageManager().FindPackageForUser(string.Empty, Package.Current.Id.FullName);
        return package?.GetAppInstallerInfo() is null ? null : package;
    }

    /// <summary>
    /// Installs the latest package from the App Installer feed. Windows closes Tiny Clips to finish
    /// and, because the app registers for restart first, opens it again. No capture can start while
    /// the update downloads, so the forced close never interrupts one.
    /// </summary>
    internal async Task<PackageUpdateInstallResult> InstallAppInstallerUpdateAsync(Uri feed, IProgress<double>? progress = null)
    {
        if (GetUpdateBlockedReason(forInstall: true) is { } reason)
        {
            return new(PackageUpdateInstallStatus.Blocked, reason);
        }

        // The marker a capture being set up uses: every capture start declines while it is held.
        using var updateFlow = new CancellationTokenSource();
        _captureFlowCts = updateFlow;
        _isInstallingPackageUpdate = true;
        var restartRegistered = false;
        try
        {
            restartRegistered = RegisterApplicationRestart(null, 0) == 0;
            var packageManager = new PackageManager();
            var operation = packageManager.AddPackageByAppInstallerFileAsync(
                feed,
                AddPackageByAppInstallerOptions.ForceTargetAppShutdown,
                packageManager.GetDefaultPackageVolume());
            operation.Progress = (_, info) => progress?.Report(info.percentage);
            var result = await operation;

            // Reaching here means Windows didn't close the app: the feed had nothing newer, or the
            // update waits for the next start.
            if (result.ExtendedErrorCode is { } error)
            {
                Debug.WriteLine($"App Installer update failed: {result.ErrorText} ({error.HResult:X8})");
                return new(PackageUpdateInstallStatus.Failed, result.ErrorText);
            }

            return new(PackageUpdateInstallStatus.Installed);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"App Installer update failed: {ex}");
            return new(PackageUpdateInstallStatus.Failed, ex.Message);
        }
        finally
        {
            if (restartRegistered)
            {
                UnregisterApplicationRestart();
            }

            _isInstallingPackageUpdate = false;
            if (ReferenceEquals(_captureFlowCts, updateFlow))
            {
                _captureFlowCts = null;
            }
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string? commandLine, int flags);

    [DllImport("kernel32.dll")]
    private static extern int UnregisterApplicationRestart();
}
