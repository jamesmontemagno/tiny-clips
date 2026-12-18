using System;
using System.Diagnostics;
using System.Linq;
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
    /// <summary>The feed has nothing newer than this install, so nothing was installed.</summary>
    UpToDate,
    Blocked,
    Failed,
}

internal sealed record PackageUpdateInstallResult(PackageUpdateInstallStatus Status, string? Message = null);

public partial class App
{
    private bool _isInstallingPackageUpdate;

    // Shared by every update check in flight; a capture starting cancels them all.
    private CancellationTokenSource? _updateChecks;

    // Agent screenshots and OCR that are capturing or saving; they don't use the capture flow.
    private int _automationCaptureWork;

    /// <summary>
    /// Marks agent capture work for its whole lifetime, including saving, so no update check or
    /// install overlaps it. Throws while an update installs, since that closes the app.
    /// </summary>
    private IDisposable BeginAutomationCaptureWork()
    {
        if (_isInstallingPackageUpdate)
        {
            throw new InvalidOperationException("An update is being installed. Try again after Tiny Clips restarts.");
        }

        Interlocked.Increment(ref _automationCaptureWork);
        CancelUpdateChecks();
        return new AutomationCaptureWork(this);
    }

    private sealed class AutomationCaptureWork(App app) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref app._automationCaptureWork);
            }
        }
    }

    /// <summary>
    /// Capture work an update must wait for, beyond <see cref="HasActiveCaptureWork"/>: a recording
    /// or screenshot that is still being finalized or saved, and agent captures.
    /// </summary>
    private bool HasCaptureWorkForUpdates() =>
        HasActiveCaptureWork()
        || _activeRecordingType is not null
        || HasPendingStudioDraftCompletion
        || _pendingScreenshotPresentations.Count != 0
        || _scrollingStopping
        || Volatile.Read(ref _automationCaptureWork) > 0;

    /// <summary>A screenshot held only in memory until it is saved, retried, or discarded.</summary>
    private bool HasRetainedScreenshot() =>
        _deferredScreenshotRecoveries.Count > 0
        || _screenshotRecoveryWindows.Count > 0
        || _editorWindows.Any(static window => window.HasUnsavedUnbackedScreenshot);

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
        if (Interlocked.Exchange(ref _updateChecks, null) is not { } checks)
        {
            return;
        }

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

        if (HasCaptureWorkForUpdates())
        {
            return forInstall
                ? "Finish the current capture, then update."
                : "Finish the current capture, then check for updates.";
        }

        if (forInstall && HasRetainedScreenshot())
        {
            return "Save, retry, or discard the retained screenshot, then update.";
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
            // The Direct card offers Update now from GitHub Releases; the feed may not have it yet.
            if (FindAppInstallerPackage() is { } package
                && (await package.CheckUpdateAvailabilityAsync()).Availability == PackageUpdateAvailability.NoUpdates)
            {
                return new(PackageUpdateInstallStatus.UpToDate);
            }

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
