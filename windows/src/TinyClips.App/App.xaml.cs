using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using TinyClips.App.Controls;
using TinyClips.App.Controls.ClipsLibrary;
using TinyClips.App.Infrastructure;
using TinyClips.App.Models.Studio;
using TinyClips.App.Services.ClipsLibrary;
using TinyClips.App.Services.Files;
using TinyClips.App.Services.Studio;
using TinyClips.App.Settings;
using TinyClips.App.ViewModels.Studio;
using TinyClips.App.Views.ClipsLibrary;
using TinyClips.App.Views.Studio;
using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Reporting;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Services.ClipsLibrary;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Preview;
using TinyClips.Core.Studio.Rendering;
using Windows.Storage;

namespace TinyClips.App;

public partial class App : Application
{
    private static readonly FontFamily FluentIconFont = new("Segoe Fluent Icons");
    private static readonly object NotificationRegistrationGate = new();
    private static readonly SavedClipNotifications SavedClips = new(TimeProvider.System, ShowMessageNotification);
    private const string NotificationActionArgument = SavedClipNotifications.ActionArgument;
    private const string NotificationProjectArgument = "projectId";
    private const string OpenStudioProjectAction = "openStudioProject";

    // Segoe Fluent Icons glyphs.
    private const string GlyphScreenshot = "\uE722";
    private const string GlyphVideo = "\uE714";
    private const string GlyphGif = "\uF4A9";
    private const string GlyphStop = "\uE71A";
    private const string GlyphCheckForUpdates = "\uE895";
    private const string GlyphFolder = "\uE8B7";
    private const string GlyphHistory = "\uE81C";
    private const string GlyphDocument = "\uE8A5";
    private const string GlyphMediaGallery = "\uE7AA";
    private const string GlyphTextRecognition = "\uE8D2";
    private const string GlyphBug = "\uEBE8";
    private const string GlyphSettings = "\uE713";
    private const string GlyphHeart = "\uEB51";
#if TINYCLIPS_STORE_BUILD
    private const string GlyphStar = "\uE734";
#endif
    private const string GlyphExit = "\uE7E8";
    private const string GlyphStudio = "\uE81E";
    private const uint MonitorDefaultToNearest = 2;

    private TaskbarIcon? _taskbarIcon;
    private DispatcherQueueTimer? _trayIconRetryTimer;
    private int _trayIconRetryAttempts;
    private bool _trayIconCanFallBackToPathId;
    private SettingsWindow? _settingsWindow;
    private GuideWindow? _guideWindow;
    private ClipsLibraryWindow? _clipsManagerWindow;
    private PrecisionResultWindow? _precisionResultWindow;
    private QuickBugReportWindow? _quickBugReportWindow;
    private OnboardingWindow? _onboardingWindow;
    // In open order, oldest first, which is the order Close All Screenshot Editors visits them.
    private readonly List<ScreenshotEditorWindow> _editorWindows = [];
    private readonly HashSet<ScreenshotRecoveryWindow> _screenshotRecoveryWindows = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ScreenshotOutputNoticeWindow> _screenshotOutputNoticeWindows = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Task> _pendingScreenshotPresentations = new(ReferenceEqualityComparer.Instance);
    private readonly List<Action> _deferredScreenshotRecoveries = [];
    private static string NoScreenshotOutputMessage => AppText.Get("NoticeChooseScreenshotOutput");
    private VideoTrimmerWindow? _trimmerWindow;
    private readonly HashSet<VideoTrimmerWindow> _videoTrimmers = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<GifTrimmerWindow> _gifEditors = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Window> _replacedTrimmerWindows = new(ReferenceEqualityComparer.Instance);
    private StudioWindowService? _studioWindows;
    private StudioStartWindow? _studioStartWindow;
    private RecordingIndicatorWindow? _recordingIndicator;
    // Where the user dragged the recording controls, kept until the app quits. The camera take's
    // taller monitor keeps its own spot.
    private DraggedPanelPosition? _draggedRecordingControls;
    private DraggedPanelPosition? _draggedCameraTakeControls;
    // The GIF duration chosen in setup, kept for Restart; a new take starts at Manual.
    private GifTakeDuration _activeGifDuration = GifTakeDuration.Manual;
    // The one owner of the video or GIF take's phase. Agents read recording.status from it, and
    // a GIF stop that is already finalizing is joined rather than started again.
    private readonly RecordingLifecycle _recording = CreateRecordingLifecycle();
    private bool _gifLimitWarningAnnounced;
    private TeleprompterWindow? _teleprompter;
    private WebcamPreviewWindow? _webcamPreview;
    private ProcessingIndicatorWindow? _processingIndicator;
    private RegionIndicatorWindow? _recordingRegionIndicator;
    private ScrollingCaptureWindow? _scrollingPanel;
    private RegionIndicatorWindow? _scrollingRegionIndicator;
    private bool _scrollingWasPickerInitiated;
    private bool _scrollingWasAutomation;
    private bool _scrollingStopping;
    private int _scrollingFrameCount;
    private Action<int>? _scrollingProgressHandler;
    private Action<PanoramaCaptureLimitReason>? _scrollingLimitHandler;
    private Action<Exception>? _scrollingFailedHandler;
    private CancellationTokenSource? _captureFlowCts;

    // Completes once the capture flow that owns _captureFlowCts has ended.
    private TaskCompletionSource? _captureFlowEnded;

    // The capture picker that is open and may be replaced by another capture command.
    private CapturePickerIntent? _replaceablePickerIntent;
    private bool _recordingClockRunning;
    private bool _recordingClockTicked;
    private RecordingIndicatorWindow? _recordingClockOwner;
    private DateTime _recordingStartedUtc;
    private TimeSpan _recordingElapsedBeforePause;
    private TargetSelection? _activeRecordingSelection;
    private CaptureType? _activeRecordingType;
    private VideoRecordingOptions _activeVideoRecordingOptions = VideoRecordingOptions.Default;
    private bool _activeRecordingWasPickerInitiated;
    private bool _activeRecordingWasStartedByAutomation;

    // Drives panel feedback and the trimmer. The recording service saves Studio marks at stop.
    private readonly List<double> _recordingMoments = [];
    private bool _canMarkRecordingMoments;

    // Whether the video recording being set up was asked for with Studio recording. Kept from
    // one recording to the next, so that a capture picker that comes back by itself is for the
    // kind of recording that was asked for last.
    private StudioRecordingIntent? _studioRecordingIntent;

    // The Studio recording that is being made for a caller who waits for the draft it leaves: the
    // editor adding a segment to a timeline, or an agent. It is kept from just before the recorder
    // starts until the caller has been told, so that a restart keeps it and a discard ends it.
    private volatile StudioTake? _studioTake;

    // Whether the recording that completed last was started from the capture picker. A Studio
    // recording reports its project in a second callback, queued right after the first one.
    private bool _completedRecordingWasPickerInitiated;
    private bool _recordingStopAnnounced;
    private CaptureTile? _videoTile;
    private CaptureTile? _gifTile;

    // The fourth capture tile, between Video and GIF. Only there while Studio is switched on.
    private CaptureTile? _studioTile;

    // The retained tiles currently visible in the popup, in their order.
    private IReadOnlyList<CaptureTile> _captureTiles = [];
    private TrayPopupWindow? _trayPopup;
    private Grid? _trayLayout;
    private Grid? _trayTiles;
    private CaptureTile? _screenshotTile;
    private Button? _trayTextButton;
#if TINYCLIPS_STORE_BUILD
    private Button? _trayRateButton;
#endif
    private double _trayPopupWidth = TrayPopupLayout.Width;
    private double _trayPopupHeight = TrayPopupFallbackHeight;
    private bool _isTrayTilesRefreshPending;
    private bool _isTrayWidthRefreshPending;
    private CoalescedAction? _trayWidthInvalidation;
    private Windows.UI.ViewManagement.UISettings? _trayUiSettings;
    private DispatcherQueueTimer? _trayRefreshTimer;
    private CoalescedRefresh<IReadOnlyList<RecentCapture>>? _trayRecentRefresh;
    private IReadOnlyList<RecentCapture> _trayCaptures = [];
    private IRecentCaptureService? _trayRecentService;
    private ICaptureSettings? _trayCaptureSettings;
    private StudioRecentDrafts? _trayDrafts;
    private StudioProjectTracker? _trayProjectTracker;
    private AutomationNotificationAnnouncer? _automationNotificationAnnouncer;
    // The popup's height until its content is measured, and where it cannot be.
    private const double TrayPopupFallbackHeight = 254;
    private const double TrayPopupContentSpacing = 12;
    private const double TrayPopupFooterHeight = 48;
    private const double TrayPopupFooterButtonSize = 32;
    // Shell_NotifyIcon(NIM_ADD) fails while Explorer's taskbar is not yet up (fresh sign-in,
    // Explorer restart, or a bare automation session such as winget's validation VM). Retry so
    // the icon appears once the shell is ready; after that H.NotifyIcon re-adds it on the
    // TaskbarCreated broadcast without further help from us.
    //
    // Each failed Shell_NotifyIcon call can block the calling (UI) thread for the shell's
    // 4-second reply timeout, so the retries back off exponentially: a fixed 2 s cadence would
    // keep the UI thread pinned and make the process look hung to the user and to automation.
    private static readonly TimeSpan TrayIconInitialRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TrayIconMaxRetryDelay = TimeSpan.FromSeconds(40);
    private const int TrayIconMaxRetryAttempts = 6; // 5 + 10 + 20 + 40 + 40 + 40 s ≈ 2.5 min
    // Studio project cleanup waits until launch work has settled. Nothing at startup depends on it.
    private static readonly TimeSpan StudioCleanupStartupDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StudioStaleExportAge = TimeSpan.FromMinutes(10);
    private GlobalHotKeyManager? _hotKeyManager;
    private bool _hotKeysRegisteredForRecording;
    private GlobalHotKeyRegistrationResult _hotKeyRegistrationResult = GlobalHotKeyRegistrationResult.Success;
    private DispatcherQueue? _dispatcher;
    private bool _isExiting;
    private bool _isInStartupPhase = true;
    private static bool _notificationsRegistered;
    private SavedClipDialogs? _savedClipDialogs;

    public static IServiceProvider Services { get; private set; } = null!;

    public App()
    {
        DiagnosticReporting.Initialize();
        DiagnosticReporting.BeginStartup();

        Settings.AppLanguage.Current.Initialize();
#if TINYCLIPS_NIGHTLY_BUILD
        CaptureSettings.DefaultFolderName = "TinyClips Nightly";
#endif
        InitializeComponent();
        RegisterGlobalExceptionHandlers();
        var services = new ServiceCollection().AddTinyClipsCore();
#if TINYCLIPS_STORE_BUILD
        services.AddSingleton<StoreReviewPromptState>();
#endif

        Services = services
            .AddSingleton<IThumbnailCache, ThumbnailCacheService>()
            .AddSingleton<IMediaDevicePermissionService, MediaDevicePermissionService>()
            .AddSingleton<IDisplaySleepAssertion, WindowsDisplaySleepAssertion>()
            .AddSingleton<StudioProjectTracker>()
            .AddSingleton<StudioProjectCleanupService>()
            .AddSingleton<IStudioPreviewFactory, StudioPreviewFactory>()
            .AddSingleton<IStudioExportService, StudioExportService>()
            .AddSingleton<IStudioPreviewViewFactory, StudioPreviewViewFactory>()
            .AddSingleton<StudioWindowService>()
            .AddSingleton<StudioRecentDrafts>()
            .AddSingleton(_ => new ScreenshotLookCatalog(
                Path.Combine(ClipsLibraryPaths.LocalDataDirectory(), "TinyClips", "ScreenshotLooks.json")))
            .AddSingleton(provider =>
            {
                var settings = provider.GetRequiredService<ICaptureSettings>();
                var catalog = new StudioStyleCatalog(
                    Path.Combine(ClipsLibraryPaths.LocalDataDirectory(), "TinyClips", "StudioStyles.json"),
                    settings);
                // Moves the default look that earlier releases kept in settings into the saved styles, once.
                StudioLegacyLook.Migrate(catalog, settings);
                return catalog;
            })
            .AddSingleton(provider => new ScreenshotTemporaryCleanupService(
                provider.GetRequiredService<ScreenshotTemporaryFileStore>()))
            .AddSingleton<AgentControlService>(CreateAgentControlService)
            .BuildServiceProvider();

        ApplyTheme();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // This is a tray app: closing its last window must not end the process. The only way out is
        // ExitApplicationAsync, which exits explicitly.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;

        _dispatcher = DispatcherQueue.GetForCurrentThread();

        // Nothing may escape OnLaunched: XAML treats an exception here as fatal and terminates the
        // process with a stowed exception (0xC000027B) *even when* Application.UnhandledException
        // marks it handled. That exit code is what winget's Validation-Executable-Error reported
        // for 1.5.3 / 1.7.0 / 1.7.1, where Shell_NotifyIcon failed on the validation VM. Every
        // step is therefore guarded; the tray icon and hotkeys are the app, everything else is
        // best-effort.
        RunStartupStep(nameof(WireRecordingEvents), WireRecordingEvents);
        RunStartupStep(nameof(CreateTrayIcon), CreateTrayIcon);
        RunStartupStep(nameof(RegisterGlobalHotKeys), () => RegisterGlobalHotKeys());
        RunStartupStep(nameof(ShowOnboardingIfNeeded), ShowOnboardingIfNeeded);
        // Register before reading launch arguments, even on ordinary launches. Otherwise a
        // previous session's toast can launch a second process before we show our first toast.
        RunStartupStep(nameof(EnsureNotificationsRegistered), EnsureNotificationsRegistered);
        RunStartupStep(nameof(HandleLaunchActivation), HandleLaunchActivation);
        // From here on, later launches are forwarded to this process instead of starting another.
        RunStartupStep(nameof(SingleInstance), () => SingleInstance.SetActivationHandler(OnRedirectedActivation));
        // Create the shared D3D capture device off the UI thread so the first capture is instant.
        _ = Task.Run(() => RunStartupStep("ScreenCaptureWarmUp", () =>
            Services.GetRequiredService<IScreenCaptureService>().WarmUp()));
#if !TINYCLIPS_STORE_BUILD && !TINYCLIPS_NIGHTLY_BUILD
        RunStartupStep(nameof(RunStartupUpdateCheckAsync), () => _ = RunStartupUpdateCheckAsync());
#endif
        RunStartupStep(nameof(ScheduleStudioProjectCleanup), ScheduleStudioProjectCleanup);
        RunStartupStep(nameof(ScheduleScreenshotTemporaryCleanup), ScheduleScreenshotTemporaryCleanup);
        RunStartupStep(nameof(ScheduleLegacyUploadcareCleanup), ScheduleLegacyUploadcareCleanup);
        RunStartupStep(nameof(WatchStudioDrafts), WatchStudioDrafts);
        RunStartupStep(nameof(StartAgentControl), StartAgentControl);
        RunStartupStep(nameof(EndStartupPhaseAfterFirstDispatcherPass), EndStartupPhaseAfterFirstDispatcherPass);
    }

    /// <summary>
    /// Queues the Studio project cleanup for a short while after launch, on a background thread.
    /// </summary>
    private static void ScheduleStudioProjectCleanup()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(StudioCleanupStartupDelay).ConfigureAwait(false);
            await Services.GetRequiredService<StudioProjectCleanupService>().RunAsync().ConfigureAwait(false);
            DeleteStaleStudioExportFiles();
        });
    }

    private static void ScheduleLegacyUploadcareCleanup()
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        if (settings.LegacyUploadcareCredentialsRemoved)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(StudioCleanupStartupDelay).ConfigureAwait(false);
            try
            {
                LegacyUploadcareCleanup.RunOnce(settings);
            }
            catch (Exception ex)
            {
                CrashDiagnostics.Log("Legacy Uploadcare cleanup", ex, handled: true);
            }
        });
    }

    private static void ScheduleScreenshotTemporaryCleanup()
    {
        var cleanup = Services.GetRequiredService<ScreenshotTemporaryCleanupService>();
        _ = Task.Run(async () =>
        {
            await Task.Delay(StudioCleanupStartupDelay).ConfigureAwait(false);
            try
            {
                await cleanup.PurgeStaleAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                CrashDiagnostics.Log("Screenshot temporary cleanup", ex, handled: true);
            }
        });
    }

    /// <summary>
    /// Refreshes the retained menu independently of opening it. Internal mutations notify us;
    /// a single slow timer covers externally deleted/moved captures and edited Studio projects.
    /// </summary>
    private void WatchStudioDrafts()
    {
        _trayDrafts = Services.GetRequiredService<StudioRecentDrafts>();
        _trayDrafts.Changed += OnTrayDraftsChanged;
        _trayProjectTracker = Services.GetRequiredService<StudioProjectTracker>();
        _trayProjectTracker.Changed += OnTrayProjectTrackerChanged;
        _trayRecentService = Services.GetRequiredService<IRecentCaptureService>();
        _trayRecentService.Changed += OnRecentCapturesChanged;
        _trayCaptureSettings = Services.GetRequiredService<ICaptureSettings>();
        _trayCaptureSettings.RecentCapturesLimitChanged += OnRecentCapturesLimitChanged;
        _trayRecentRefresh = new CoalescedRefresh<IReadOnlyList<RecentCapture>>(
            () => _trayRecentService!.GetRecentCaptures(),
            captures =>
            {
                _trayCaptures = captures;
                RefreshRecentCapturesButton();
            },
            ex => Debug.WriteLine($"Tray recent capture refresh failed: {ex}"));
        _trayUiSettings = new Windows.UI.ViewManagement.UISettings();
        _trayUiSettings.TextScaleFactorChanged += OnTrayTextScaleChanged;
        _trayUiSettings.ColorValuesChanged += OnTrayColorValuesChanged;
        ApplyTrayTheme();
        _trayRefreshTimer = _dispatcher!.CreateTimer();
        _trayRefreshTimer.Interval = TimeSpan.FromSeconds(30);
        _trayRefreshTimer.Tick += OnTrayRefreshTick;
        _trayRecentRefresh.Request();
        ReloadStudioDrafts();
    }

    // External changes are only polled for while the tray is in use, so an idle app never
    // keeps waking capture/project drives. Internal changes are pushed by events regardless.
    private static readonly TimeSpan TrayRefreshActiveWindow = TimeSpan.FromMinutes(5);
    private long _trayLastShownTicks;

    private void OnTrayRefreshTick(DispatcherQueueTimer sender, object args)
    {
        if (_isExiting)
        {
            return;
        }

        // QPC includes sleep on Windows; .NET 11 TickCount64 no longer expires this idle window while asleep.
        if (Stopwatch.GetElapsedTime(_trayLastShownTicks) > TrayRefreshActiveWindow)
        {
            sender.Stop();
            return;
        }

        ProbeTrayExternalChanges();
    }

    private void ProbeTrayExternalChanges()
    {
        _trayRecentRefresh?.Request(invalidate: false);
        _ = _trayDrafts?.ReloadAsync(invalidate: false);
    }

    /// <summary>
    /// Keeps the external-change poll alive while the tray is in use. Never reads storage on
    /// the click: after an idle period the catch-up probe is queued behind the popup's show.
    /// </summary>
    private void ResumeTrayRefresh()
    {
        _trayLastShownTicks = Stopwatch.GetTimestamp();
        if (_isExiting || _trayRefreshTimer is not { IsRunning: false } timer)
        {
            return;
        }

        timer.Start();
        _dispatcher?.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_isExiting)
            {
                ProbeTrayExternalChanges();
            }
        });
    }

    private void OnTrayDraftsChanged(object? sender, EventArgs args) => RefreshRecentCapturesButton();

    private void OnTrayProjectTrackerChanged(object? sender, EventArgs args) => ReloadStudioDrafts();

    private void OnRecentCapturesChanged(object? sender, EventArgs args) =>
        _dispatcher?.TryEnqueue(() => _trayRecentRefresh?.Request());

    private void OnRecentCapturesLimitChanged(object? sender, EventArgs args) =>
        _dispatcher?.TryEnqueue(RefreshRecentCapturesButton);

    private void OnIncludeTinyClipsInCaptureChanged(object? sender, EventArgs args) =>
        _dispatcher?.TryEnqueue(() =>
        {
            if (!_isExiting)
            {
                SyncCaptureVisibility(Services.GetRequiredService<ICaptureSettings>().IncludeTinyClipsInCapture);
            }
        });

    private void SyncCaptureVisibility(bool includeTinyClips)
    {
        try
        {
            WindowCaptureVisibility.Policy.BeginCapture(includeTinyClips, IsAnyRecordingActive());
        }
        catch (CaptureVisibilityException ex)
        {
            CrashDiagnostics.Log("SyncCaptureVisibility", ex, handled: true);
        }
    }

    private void OnTrayTextScaleChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
        _dispatcher?.TryEnqueue(() => _trayWidthInvalidation?.Request());

    private void OnTrayColorValuesChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
        _dispatcher?.TryEnqueue(ApplyTrayTheme);

    private void ApplyTrayTheme()
    {
        if (_isExiting || _trayLayout is null || _trayUiSettings is null)
        {
            return;
        }

        var theme = Services.GetRequiredService<ICaptureSettings>().Theme;
        // Application.RequestedTheme is fixed at startup. Resolve System independently so
        // changing from an explicit theme to System follows Windows without a restart.
        var background = _trayUiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
        _trayLayout.RequestedTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => background.R + background.G + background.B > 382 ? ElementTheme.Light : ElementTheme.Dark,
        };
    }

    private void ReloadStudioDrafts()
    {
        if (!_isExiting)
        {
            _ = Services.GetRequiredService<StudioRecentDrafts>().ReloadAsync();
        }
    }

    /// <summary>
    /// An export that was cut short by the app being closed leaves its temporary file next to
    /// where the video would have gone. Nothing is exporting this soon after launch, and a file
    /// that is in use is left alone in any case.
    /// </summary>
    private static void DeleteStaleStudioExportFiles()
    {
        try
        {
            var videoFolder = Services.GetRequiredService<IClipStorageService>().OutputDirectory(CaptureType.Video);
            StudioRenderingMath.DeleteStaleTemporaryFiles(videoFolder, StudioStaleExportAge);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Stale Studio export files could not be removed: {ex}");
        }
    }

    private static void RunStartupStep(string name, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Startup step '{name}' failed: {ex}");
            CrashDiagnostics.Log($"Startup step '{name}'", ex, handled: true);
        }
    }

    /// <summary>
    /// Keeps <see cref="_isInStartupPhase"/> set until the queued work that launch scheduled on the
    /// UI thread (window activation, tray icon creation callbacks, first layout) has drained, so
    /// startup-time framework exceptions are treated as recoverable while later ones are not.
    /// </summary>
    private void EndStartupPhaseAfterFirstDispatcherPass()
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null ||
            !dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                _isInStartupPhase = false;
            }))
        {
            _isInStartupPhase = false;
        }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        // A XAML-thread exception that reaches the framework terminates the process with a stowed
        // exception (0xC000027B). During launch we log and swallow so a non-fatal startup hiccup
        // cannot produce a crash exit code for a tray app that has no main window to tear down.
        // NOTE: this does not cover exceptions thrown out of OnLaunched itself - XAML fail-fasts
        // on those even when Handled is set - which is why OnLaunched guards each step directly.
        // After launch the handler only records diagnostics: continuing past an arbitrary
        // mid-operation failure could leave app state partially mutated, so we let it terminate.
        UnhandledException += (_, e) =>
        {
            // Visibility registration closes the failed window before propagating this error.
            var visibilityFailure = e.Exception is CaptureVisibilityException;
            var handled = visibilityFailure || (_isInStartupPhase && !_isExiting);
            if (visibilityFailure)
            {
                ShowMessageNotification(AppText.Format("TrayRetryWindowNotOpened", e.Exception.Message));
            }
            Debug.WriteLine($"Unhandled XAML exception (startup={_isInStartupPhase}): {e.Exception}");
            CrashDiagnostics.Log("Application.UnhandledException", e.Exception, handled);
            e.Handled = handled;
        };

        // Unobserved task faults are raised from the finalizer thread and would otherwise be
        // silently dropped (or, with ThrowUnobservedTaskExceptions, crash the process); record them.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Debug.WriteLine($"Unobserved task exception: {e.Exception}");
            CrashDiagnostics.Log("TaskScheduler.UnobservedTaskException", e.Exception, handled: true);
            e.SetObserved();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Debug.WriteLine($"Unhandled AppDomain exception (terminating={e.IsTerminating}): {e.ExceptionObject}");
            CrashDiagnostics.Log("AppDomain.UnhandledException", e.ExceptionObject, handled: false);
        };
    }

    /// <summary>
    /// Handle a notification click or a file opened with Tiny Clips at launch.
    /// </summary>
    private void HandleLaunchActivation()
    {
        try
        {
            var args = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
            if (args?.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.AppNotification
                && args.Data is AppNotificationActivatedEventArgs notification)
            {
                OnNotificationInvoked(AppNotificationManager.Default, notification);
                return;
            }

            var activation = SingleInstance.Read(args);
            if (activation.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.File)
            {
                TryOpenActivatedFile(activation.FilePaths);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Launch activation handling failed: {ex}");
        }
    }

    /// <summary>
    /// Opens the first file of a file activation that the app has an editor for: an image in
    /// the screenshot editor, a project or video in Studio.
    /// </summary>
    private bool TryOpenActivatedFile(IEnumerable<string?> paths)
    {
        if (ActivatedFile.FirstSupported(paths) is not { } file)
        {
            return false;
        }

        return file.Kind switch
        {
            ActivatedFileKind.StudioProject => _dispatcher?.TryEnqueue(() => _ = OpenActivatedStudioProjectAsync(file.Path)) == true,
            ActivatedFileKind.StudioVideo => _dispatcher?.TryEnqueue(() => _ = OpenVideoInStudioAsync(file.Path)) == true,
            ActivatedFileKind.Image => _dispatcher?.TryEnqueue(() => OpenScreenshotEditor(file.Path)) == true,
            _ => false,
        };
    }

    /// <summary>
    /// Opens a Studio project file the system handed over. The app has no window to say in
    /// why a project was not opened, so it says it in a notification, as it says that a
    /// recording was saved: the store's sentence for the file.
    /// Never fails. Must be called on the UI thread.
    /// </summary>
    private async Task OpenActivatedStudioProjectAsync(string path)
    {
        try
        {
            if (await OpenStudioProjectFileAsync(path) is { } failure)
            {
                Announce(
                    AutomationNotificationKind.ActionAborted,
                    AutomationNotificationProcessing.ImportantMostRecent,
                    failure,
                    "StudioProjectNotOpened");
                ShowMessageNotification(failure);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"The Studio project {path} could not be opened: {ex}");
            CrashDiagnostics.Log("Studio project file activation", ex, handled: true);
        }
    }

    /// <summary>
    /// Opens a Studio project that was saved as a folder, from its <c>.tinyclips</c> file: the
    /// project is copied into Studio's own storage as a new draft, and the editor opens on the
    /// copy. Must be called on the UI thread.
    /// </summary>
    /// <returns>Why the project was not opened, as a sentence for the user, or null.</returns>
    internal async Task<string?> OpenStudioProjectFileAsync(string path)
    {
        if (_isExiting)
        {
            return null;
        }

        return (await StudioWindows().OpenProjectFileAsync(path)).Failure;
    }

    /// <summary>
    /// Asks for a Studio project file with the open picker, owned by the Settings window, and
    /// opens it. Called by the Studio page of Settings. Must be called on the UI thread.
    /// </summary>
    /// <returns>Why the project was not opened, or null: it is open, or none was chosen.</returns>
    internal async Task<string?> ChooseAndOpenStudioProjectFromSettingsAsync()
    {
        if (_isExiting || _settingsWindow is not { } owner)
        {
            return null;
        }

        var windows = StudioWindows();
        return await windows.ChooseProjectFile(owner) is { Length: > 0 } path
            ? await OpenStudioProjectFileAsync(path)
            : null;
    }

    /// <summary>
    /// Receives the activation of a later launch that <see cref="SingleInstance"/> forwarded here,
    /// already read: the launch itself is gone by the time the UI thread gets to it. Runs on a
    /// background thread, so the work is queued to the UI thread.
    /// </summary>
    private void OnRedirectedActivation(ForwardedActivation activation)
    {
        var queued = _dispatcher?.TryEnqueue(() =>
        {
            try
            {
                HandleRedirectedActivation(activation);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Redirected activation failed: {ex}");
                CrashDiagnostics.Log("Redirected activation", ex, handled: true);
            }
        });

        if (queued != true)
        {
            Debug.WriteLine("Redirected activation dropped: the UI thread is not available.");
        }
    }

    private void HandleRedirectedActivation(ForwardedActivation activation)
    {
        if (_isExiting)
        {
            return;
        }

        switch (activation.Kind)
        {
            case Microsoft.Windows.AppLifecycle.ExtendedActivationKind.File:
                TryOpenActivatedFile(activation.FilePaths);
                break;

            case Microsoft.Windows.AppLifecycle.ExtendedActivationKind.Launch:
                // Tiny Clips has no main window, so launching it again while it is running used to
                // look like nothing happened. Show where it lives instead.
                if (_onboardingWindow is not null)
                {
                    ActivateWindowToForeground(_onboardingWindow);
                }
                else
                {
                    ShowTrayPopup();
                }

                break;

            default:
                // Startup-task and other activations need nothing when the app is already running.
                break;
        }
    }


    private void CreateTrayIcon()
    {
        if (_taskbarIcon is not null)
        {
            return;
        }

        var hotKeys = Services.GetRequiredService<IHotKeyService>();

        // Font/scale invalidations can arrive in a burst. Measure once after WinUI has
        // applied them, never while handling a tray click.
        _trayWidthInvalidation = new CoalescedAction(
            callback => _dispatcher!.TryEnqueue(DispatcherQueuePriority.Low, () => callback()),
            UpdateTrayPopupWidth);
        _trayLayout = BuildTrayPopupContent(hotKeys);

        // Apply the saved setting before the tray exists, and keep it applied as it changes, so a
        // capture never flips display affinity on the just-hidden tray (that leaves a white box).
        var captureSettings = Services.GetRequiredService<ICaptureSettings>();
        SyncCaptureVisibility(captureSettings.IncludeTinyClipsInCapture);
        captureSettings.IncludeTinyClipsInCaptureChanged += OnIncludeTinyClipsInCaptureChanged;

        RefreshTrayTiles();

        _taskbarIcon = new TaskbarIcon
        {
            ToolTipText = BuildFlavor.DisplayName,
            IconSource = new BitmapImage(new Uri("ms-appx:///Assets/TrayIcon.ico")),
            NoLeftClickDelay = true,
        };
        if (TrayIconIdentity.ForCurrentPackage() is { } packageTrayIconId)
        {
            _taskbarIcon.Id = packageTrayIconId;
            _trayIconCanFallBackToPathId = true;
        }

        // We host our own PowerToys-style popup window rather than a context flyout, so
        // both mouse buttons just open it next to the tray icon.
        var showPopup = new RelayCommand(ShowTrayPopup);
        _taskbarIcon.LeftClickCommand = showPopup;
        _taskbarIcon.RightClickCommand = showPopup;
        // Created fires only after shell registration, including retries and TaskbarCreated recovery.
        _taskbarIcon.TrayIcon.Created += (_, _) =>
        {
            _dispatcher?.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!_isExiting && _taskbarIcon?.IsCreated == true)
                {
                    DiagnosticReporting.FinishStartup();
                }
            });
        };

        UpdateRecordingState();

        if (!TryRegisterTrayIconWithShell())
        {
            ScheduleTrayIconRetry();
        }
    }

    /// <summary>
    /// Asks the shell to add the notification icon. Returns <see langword="false"/> instead of
    /// throwing when <c>Shell_NotifyIcon</c> refuses (no taskbar yet); the <see cref="TaskbarIcon"/>
    /// stays alive so a later attempt, or the shell's own <c>TaskbarCreated</c> broadcast, can add it.
    /// </summary>
    private bool TryRegisterTrayIconWithShell()
    {
        if (_taskbarIcon is null || _isExiting)
        {
            return true;
        }

        if (_taskbarIcon.IsCreated)
        {
            return true;
        }

        try
        {
            // The default also puts the whole process in Efficiency Mode (idle priority + EcoQoS)
            // and nothing restores it, which delays every hotkey, overlay, editor and recording.
            _taskbarIcon.ForceCreate(enablesEfficiencyMode: false);
            return true;
        }
        catch (Exception ex)
        {
            if (!TrayIconIdentity.IsShellAddFailure(ex))
            {
                // Explorer may already own this GUID even though IsCreated is still false.
                _trayIconCanFallBackToPathId = false;
            }
            else if (TryRegisterTrayIconWithPathId(ex))
            {
                return true;
            }

            Debug.WriteLine($"Tray icon registration failed (attempt {_trayIconRetryAttempts + 1}): {ex.Message}");
            if (_trayIconRetryAttempts == 0)
            {
                CrashDiagnostics.Log("TaskbarIcon.ForceCreate", ex, handled: true);
            }

            return false;
        }
    }

    /// <summary>
    /// Microsoft documents that the shell can refuse a GUID first registered from another unsigned
    /// path. If the taskbar is up and the per-path GUID works, keep it for this run; only its Show/Hide
    /// choice then resets on update, as before. Without a taskbar, skip this second blocking call.
    /// </summary>
    private bool TryRegisterTrayIconWithPathId(Exception packageAddFailure)
    {
        if (!_trayIconCanFallBackToPathId || _taskbarIcon is null || !TrayIconIdentity.IsTaskbarAvailable())
        {
            return false;
        }

        var packageId = _taskbarIcon.Id;
        _trayIconCanFallBackToPathId = false;
        try
        {
            _taskbarIcon.Id = TrayIconIdentity.ForProcessPath();
            _taskbarIcon.ForceCreate(enablesEfficiencyMode: false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Per-path tray icon registration failed: {ex.Message}");
            if (TrayIconIdentity.IsShellAddFailure(ex))
            {
                _taskbarIcon.Id = packageId;
                _trayIconCanFallBackToPathId = true;
            }
            else
            {
                CrashDiagnostics.Log("TaskbarIcon.PathId", ex, handled: true);
            }

            return false;
        }

        CrashDiagnostics.Log(
            "TaskbarIcon.PackageId",
            new InvalidOperationException("The shell refused the package tray icon ID; using the per-path ID.", packageAddFailure),
            handled: true);
        return true;
    }

    private void ScheduleTrayIconRetry()
    {
        if (_trayIconRetryTimer is not null || _dispatcher is null || _isExiting)
        {
            return;
        }

        _trayIconRetryTimer = _dispatcher.CreateTimer();
        _trayIconRetryTimer.Interval = TrayIconInitialRetryDelay;
        _trayIconRetryTimer.IsRepeating = false;
        _trayIconRetryTimer.Tick += OnTrayIconRetryTick;
        _trayIconRetryTimer.Start();
    }

    private void OnTrayIconRetryTick(DispatcherQueueTimer sender, object args)
    {
        _trayIconRetryAttempts++;
        var registered = TryRegisterTrayIconWithShell();
        if (registered)
        {
            Debug.WriteLine($"Tray icon registered after {_trayIconRetryAttempts} retr{(_trayIconRetryAttempts == 1 ? "y" : "ies")}.");
        }
        else if (_trayIconRetryAttempts < TrayIconMaxRetryAttempts && !_isExiting)
        {
            // Exponential backoff, capped: the next delay doubles until TrayIconMaxRetryDelay.
            var next = TimeSpan.FromTicks(Math.Min(sender.Interval.Ticks * 2, TrayIconMaxRetryDelay.Ticks));
            sender.Interval = next;
            sender.Start();
            return;
        }
        else
        {
            // Give up polling; H.NotifyIcon still listens for TaskbarCreated and the hotkeys keep
            // the app usable. Recorded once so a persistent failure leaves evidence in crash.log.
            CrashDiagnostics.Log(
                "TaskbarIcon.ForceCreate",
                new InvalidOperationException($"Tray icon still not registered after {_trayIconRetryAttempts} attempts; waiting for TaskbarCreated."),
                handled: true);
        }

        StopTrayIconRetry();
    }

    private void StopTrayIconRetry()
    {
        if (_trayIconRetryTimer is null)
        {
            return;
        }

        _trayIconRetryTimer.Stop();
        _trayIconRetryTimer.Tick -= OnTrayIconRetryTick;
        _trayIconRetryTimer = null;
    }

    /// <summary>
    /// Lazily creates the off-screen UI Automation anchor window. Creation is deferred to the first
    /// announcement so tray-first launch creates no XAML window, and failures degrade to a log line.
    /// </summary>
    private AutomationNotificationAnnouncer? GetOrCreateAutomationNotificationAnnouncer()
    {
        if (_automationNotificationAnnouncer is not null || _isExiting)
        {
            return _automationNotificationAnnouncer;
        }

        try
        {
            _automationNotificationAnnouncer = new AutomationNotificationAnnouncer();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to create automation announcer: {ex}");
            CrashDiagnostics.Log("AutomationNotificationAnnouncer", ex, handled: true);
        }

        return _automationNotificationAnnouncer;
    }

    private void ShowTrayPopup()
    {
        if (_isExiting)
        {
            return;
        }

        if (_deferredScreenshotRecoveries.Count > 0)
        {
            RetryDeferredScreenshotRecovery();
            return;
        }

        if (_trayLayout is null) return;
        // Prepare the content ahead of time, but create no window until it is requested.
        // A hidden acrylic window can otherwise leave an empty surface at startup.
        _trayPopup ??= new TrayPopupWindow(_trayLayout);
        _trayPopup.ShowNearCursor(_trayPopupWidth, _trayPopupHeight);
        ResumeTrayRefresh();
    }

    private void RefreshTrayTiles()
    {
        if (_isExiting || _trayTiles is null || _screenshotTile is null || _videoTile is null
            || _studioTile is null || _gifTile is null)
        {
            return;
        }

        if (_recentCapturesButton?.Flyout is { IsOpen: true })
        {
            _isTrayTilesRefreshPending = true;
            return;
        }

        _isTrayTilesRefreshPending = false;
        _captureTiles = new CaptureTile[] { _screenshotTile, _videoTile, _studioTile, _gifTile };
        _studioTile.Button.Visibility = Visibility.Visible;
        _trayTiles.ColumnDefinitions.Clear();
        for (var column = 0; column < _captureTiles.Count; column++)
        {
            _trayTiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_captureTiles[column].Button, column);
        }

        UpdateRecordingState();
        UpdateTrayPopupWidth();
    }

    private void UpdateTrayPopupWidth()
    {
        if (_isExiting || _trayLayout is null)
        {
            return;
        }

        if (_recentCapturesButton?.Flyout is { IsOpen: true })
        {
            _isTrayWidthRefreshPending = true;
            return;
        }

        _isTrayWidthRefreshPending = false;
        _trayPopupWidth = Math.Max(_trayLayout.MinWidth, TrayPopupLayout.WidthFor(_captureTiles.Count,
            _captureTiles.Count > 3 ? WidestCaptureTileLabel() : 0));
        _trayLayout.Width = _trayPopupWidth;
        _trayPopupHeight = MeasureTrayPopupHeight(_trayPopupWidth);
        _trayPopup?.Resize(_trayPopupWidth, _trayPopupHeight);
    }

    /// <summary>
    /// How tall the popup is at this width: its content as tall as it needs to be, and its footer.
    /// Text drawn larger in Windows makes the content taller, so a fixed height would clip it or
    /// leave a gap above the footer. The fallback where it cannot be measured.
    /// </summary>
    private double MeasureTrayPopupHeight(double width)
    {
        if (_trayLayout is null)
        {
            return TrayPopupFallbackHeight;
        }

        try
        {
            _trayLayout.InvalidateMeasure();
            _trayLayout.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            var height = Math.Ceiling(_trayLayout.DesiredSize.Height);
            return double.IsFinite(height) && height > TrayPopupFooterHeight ? height : TrayPopupFallbackHeight;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"The tray popup's height could not be measured: {ex}");
            return TrayPopupFallbackHeight;
        }
    }

    /// <summary>
    /// How wide the widest label of the capture tiles is on one line, as text is drawn now:
    /// a text block is measured with the text size chosen in Windows. Zero when it cannot be told.
    /// </summary>
    private double WidestCaptureTileLabel()
    {
        var widest = 0.0;
        try
        {
            foreach (var tile in _captureTiles)
            {
                tile.Label.InvalidateMeasure();
                tile.Label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                widest = Math.Max(widest, tile.Label.DesiredSize.Width);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"The tray popup's tile labels could not be measured: {ex}");
            return 0;
        }

        return widest;
    }

    // PowerToys-style "quick access" popup: capture actions on a layered acrylic content
    // surface with a separate acrylic command bar along the bottom.
    private Grid BuildTrayPopupContent(IHotKeyService hotKeys)
    {
        void Dismiss() => _trayPopup?.Hide();

        // Even 12 DIP between the title row, the tiles, the quick-access row and the footer.
        var content = new StackPanel
        {
            Padding = new Thickness(TrayPopupLayout.ContentPadding, TrayPopupContentSpacing, TrayPopupLayout.ContentPadding, TrayPopupContentSpacing),
            Spacing = TrayPopupContentSpacing,
        };

        content.Children.Add(BuildTrayHeader(new TextBlock
        {
            Text = BuildFlavor.DisplayName,
            Style = ResourceStyle("BodyStrongTextBlockStyle"),
        }));

        _screenshotTile = CreateCaptureTile(
            AppText.Get("MenuScreenshot"),
            "TrayScreenshotCaptureButton",
            GlyphScreenshot,
            hotKeys.GetBinding(HotKeyAction.Screenshot).DisplayString,
            new AsyncRelayCommand(CaptureScreenshotAsync),
            Dismiss);

        _videoTile = CreateCaptureTile(
            AppText.Get("MenuVideo"),
            "TrayVideoCaptureButton",
            GlyphVideo,
            hotKeys.GetBinding(HotKeyAction.RecordVideo).DisplayString,
            new AsyncRelayCommand(ToggleVideoAsync),
            Dismiss);

        // Retained even while switched off; RefreshTrayTiles controls visibility and columns.
        // Video is always ordinary recording; Studio has its own tile and optional shortcut.
        _studioTile = CreateCaptureTile(
            AppText.Get("MenuStudio"),
            "TrayStudioRecordingButton",
            GlyphStudio,
            hotKeys.GetBinding(HotKeyAction.StudioRecording).DisplayString,
            new AsyncRelayCommand(StartStudioRecordingAsync),
            Dismiss);

        var studioButton = _studioTile.Button;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(studioButton, AppText.Get("MenuStudioRecording"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(
            studioButton,
            AppText.Get("MenuStudioHint"));
        ToolTipService.SetToolTip(studioButton, AppText.Get("MenuStudioTip"));

        _gifTile = CreateCaptureTile(
            AppText.Get("MenuGif"),
            "TrayGIFCaptureButton",
            GlyphGif,
            hotKeys.GetBinding(HotKeyAction.RecordGif).DisplayString,
            new AsyncRelayCommand(ToggleGifAsync),
            Dismiss);

        // Screenshot, Video, Studio, GIF: three columns, or four with Studio, each as wide as
        // the others.
        _captureTiles = new CaptureTile[] { _screenshotTile, _videoTile, _studioTile, _gifTile };
        var tiles = new Grid { ColumnSpacing = TrayPopupLayout.TileSpacing };
        _trayTiles = tiles;
        for (var column = 0; column < _captureTiles.Count; column++)
        {
            tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_captureTiles[column].Button, column);
            tiles.Children.Add(_captureTiles[column].Button);
        }

        content.Children.Add(tiles);

        var quickAccess = new Grid { ColumnSpacing = 6 };
        quickAccess.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        quickAccess.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var folders = CreateFolderButton(Dismiss);
        Grid.SetColumn(folders, 0);
        quickAccess.Children.Add(folders);

        var recent = CreateRecentCapturesButton();
        Grid.SetColumn(recent, 1);
        quickAccess.Children.Add(recent);
        _recentCapturesButton = recent;
        content.Children.Add(quickAccess);

        var contentArea = new Border
        {
            Style = ResourceStyle("TrayPopupContentBorderStyle"),
            Child = content,
        };

        var footer = new Grid
        {
            Height = TrayPopupFooterHeight,
            Padding = new Thickness(12, 0, 12, 0),
        };

        var footerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
        };
        footerActions.Children.Add(CreateFooterButton(
            GlyphMediaGallery,
            AppText.Get("MenuClipsLibrary"),
            "TrayClipsLibraryButton",
            new RelayCommand(OpenClipsManagerWindow),
            Dismiss));

        footerActions.Children.Add(CreatePrecisionToolsButton());
        _trayTextButton = CreateFooterButton(
            GlyphTextRecognition,
            TrayShortcut(AppText.Get("MenuRecognizeText"), hotKeys.GetBinding(HotKeyAction.RecognizeText).DisplayString),
            "TrayCaptureTextButton",
            new AsyncRelayCommand(RecognizeTextAsync),
            Dismiss);
        footerActions.Children.Add(_trayTextButton);
#if !TINYCLIPS_STORE_BUILD
#if !TINYCLIPS_NIGHTLY_BUILD
        footerActions.Children.Add(CreateFooterButton(
            GlyphCheckForUpdates,
            AppText.Get("MenuCheckUpdates"),
            "TrayCheckForUpdatesButton",
            new AsyncRelayCommand(CheckForUpdatesFromTrayAsync),
            Dismiss));
#endif
#else
        footerActions.Children.Add(CreateFooterButton(
            GlyphHeart,
            AppText.Get("MenuSupportApp"),
            "TraySupportButton",
            new RelayCommand(() => OpenSettingsWindow(SettingsSectionKind.Support)),
            Dismiss));
        if (!Services.GetRequiredService<StoreReviewPromptState>().HasSubmittedReview)
        {
            _trayRateButton = CreateFooterButton(
                GlyphStar,
                AppText.Get("MenuRate"),
                "TrayRateAppButton",
                new RelayCommand(OpenStoreReviewPromptFromTray),
                Dismiss);
            footerActions.Children.Add(_trayRateButton);
        }
#endif

        footerActions.Children.Add(CreateFooterButton(
            GlyphDocument,
            AppText.Get("MenuOpenGuide"),
            "TrayGuideButton",
            new RelayCommand(OpenGuideWindow),
            Dismiss));
        footerActions.Children.Add(CreateFooterButton(
            GlyphBug,
            AppText.Get("MenuSendFeedback"),
            "TrayFeedbackButton",
            new RelayCommand(OpenQuickBugReportWindow),
            Dismiss));
        footerActions.Children.Add(CreateFooterButton(
            GlyphSettings,
            AppText.Get("MenuOpenSettings"),
            "TraySettingsButton",
            new RelayCommand(OpenSettingsWindow),
            Dismiss));
        footerActions.Children.Add(CreateFooterButton(
            GlyphExit,
            AppText.Get("MenuExit"),
            "TrayExitButton",
            new RelayCommand(() => _ = ExitApplicationAsync()),
            Dismiss));
        footer.Children.Add(footerActions);

        var layout = new Grid
        {
            Width = TrayPopupLayout.Width,
            MinWidth = footer.Padding.Left + footer.Padding.Right
                + footerActions.Children.Count * TrayPopupFooterButtonSize
                + (footerActions.Children.Count - 1) * footerActions.Spacing,
        };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TrayPopupFooterHeight) });
        layout.Children.Add(contentArea);
        Grid.SetRow(footer, 1);
        layout.Children.Add(footer);

        return layout;
    }

    private Button CreatePrecisionToolsButton()
    {
        var flyout = new MenuFlyout();
        var button = CreateFooterButton("\uEF3C", AppText.Get("MenuPrecisionTools"), "TrayPrecisionToolsButton", null, null);
        button.Flyout = flyout;
        Add(AppText.Get("MenuPickColor"), "\uEF3C", PrecisionTool.Color);
        Add(AppText.Get("MenuMeasureArea"), "\uECC6", PrecisionTool.Measure);
        Add(AppText.Get("MenuReadBarcode"), "\uED14", PrecisionTool.Barcode);
        return button;

        void Add(string label, string glyph, PrecisionTool tool)
        {
            var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph, FontFamily = FluentIconFont } };
            item.Click += async (_, _) => await RunPrecisionToolAsync(tool);
            flyout.Items.Add(item);
        }
    }

    private ButtonBase CreateFolderButton(Action dismiss)
    {
        var storage = Services.GetRequiredService<IClipStorageService>();

        var flyout = new MenuFlyout();
        var button = new DropDownButton
        {
            Content = QuickAccessContent(GlyphFolder, AppText.Get("MenuOpenFolders")),
            Flyout = flyout,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(8, 6, 8, 6),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, "TrayFoldersButton");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, AppText.Get("MenuOpenCaptureFolders"));
        foreach (var type in Enum.GetValues<CaptureType>())
        {
            var capturedType = type;
            var item = new MenuFlyoutItem
            {
                Text = type switch
                {
                    CaptureType.Screenshot => AppText.Get("MenuScreenshotFolder"),
                    CaptureType.Video => AppText.Get("MenuVideoFolder"),
                    CaptureType.Gif => AppText.Get("MenuGifFolder"),
                    _ => type.ToString(),
                },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, $"TrayFolder{type}Item");
            item.Click += (_, _) =>
            {
                dismiss();
                OpenFolder(storage.OutputDirectory(capturedType));
            };
            flyout.Items.Add(item);
        }
        var studio = new MenuFlyoutItem { Text = AppText.Get("MenuStudioFolder") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(studio, "TrayFolderStudioItem");
        studio.Click += (_, _) =>
        {
            dismiss();
            var settings = Services.GetRequiredService<ICaptureSettings>();
            OpenFolder(StudioProjectSaveLocation.Prepare(settings.StudioProjectFolder,
                storage.OutputDirectory(CaptureType.Video), settings.UseDefaultSaveDirectories));
        };
        flyout.Items.Add(studio);
        return button;
    }

    private DropDownButton? _recentCapturesButton;
    private readonly List<ScreenshotPinWindow> _screenshotPins = new();
    private Button? _pinnedScreenshotsButton;

    private Button CreatePinnedScreenshotsButton(Action dismissTray)
    {
        var button = CreateFooterButton("\uE718", AppText.Get("MenuPinnedScreenshots"), "TrayPinsButton", null, null);
        button.Visibility = Visibility.Collapsed;
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            foreach (var pin in _screenshotPins)
            {
                var item = new MenuFlyoutSubItem { Text = pin.Title };
                var focus = new MenuFlyoutItem { Text = AppText.Get("MenuRestorePin") };
                focus.Click += (_, _) =>
                {
                    dismissTray();
                    pin.RestoreInteraction();
                };
                var close = new MenuFlyoutItem { Text = AppText.Get("MenuDismissPin") };
                close.Click += (_, _) => pin.Close();
                item.Items.Add(focus);
                item.Items.Add(close);
                flyout.Items.Add(item);
            }
        };
        button.Flyout = flyout;
        return button;
    }

    internal async Task PinScreenshotAsync(string path)
    {
        try
        {
            ShowScreenshotPin(await ScreenshotPinWindow.CreateFromFileAsync(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException
                                   or System.ComponentModel.Win32Exception or ArgumentException)
        {
            CrashDiagnostics.Log("Pin screenshot from file", ex, handled: true);
            ShowMessageNotification(AppText.Get("TrayRetryPinFailed"));
        }
    }

    internal async Task<bool> PinScreenshotAsync(Windows.Graphics.Imaging.SoftwareBitmap bitmap, string title,
        Func<bool>? canPublish = null, CancellationToken cancellationToken = default)
        => ShowScreenshotPin(await ScreenshotPinWindow.CreateAsync(bitmap, title, cancellationToken),
            () => !cancellationToken.IsCancellationRequested && canPublish?.Invoke() != false);

    private bool ShowScreenshotPin(ScreenshotPinWindow pin, Func<bool>? canPublish = null)
    {
        if (_isExiting || canPublish?.Invoke() == false)
        {
            pin.Close();
            return false;
        }
        _screenshotPins.Add(pin);
        pin.Closed += OnPinClosed;
        if (_pinnedScreenshotsButton is { } button)
            button.Visibility = Visibility.Visible;
        pin.RestoreInteraction();
        return true;

        void OnPinClosed(object sender, WindowEventArgs args)
        {
            pin.Closed -= OnPinClosed;
            _screenshotPins.Remove(pin);
            if (_pinnedScreenshotsButton is { } trayButton && _screenshotPins.Count == 0)
                trayButton.Visibility = Visibility.Collapsed;
        }
    }

    internal async Task OpenPinnedScreenshotAsync(byte[] png)
    {
        try
        {
            using var source = Services.GetRequiredService<ScreenshotTemporaryFileStore>().Reserve("png");
            await using (var file = new FileStream(source.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await file.WriteAsync(png);
            var editorLease = source.Retain();
            if (OpenScreenshotEditorCore(() => new ScreenshotEditorWindow(editorLease.Path, editorLease),
                    fallbackPath: null, reopenPickerAfterClose: false, onClosed: _ => { }) is null)
            {
                editorLease.Dispose();
                ShowMessageNotification(AppText.Get("TrayRetryPinEditorFailed"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            CrashDiagnostics.Log("Open pinned screenshot", ex, handled: true);
            ShowMessageNotification(AppText.Get("TrayRetryPinEditorFailed"));
        }
    }

    private DropDownButton CreateRecentCapturesButton()
    {
        var flyout = new RecentCapturesFlyout(
            Services.GetRequiredService<IThumbnailCache>(),
            Services.GetRequiredService<IStudioProjectStore>(),
            _dispatcher!,
            HandleRecentCaptureCardActionAsync);
        var button = new DropDownButton
        {
            Content = QuickAccessContent(GlyphHistory, AppText.Get("MenuNoCaptures")),
            Flyout = flyout,
            IsEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(8, 6, 8, 6),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, "TrayRecentCapturesButton");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, AppText.Get("MenuRecentCaptures"));
        // Never mutate an open flyout underneath the pointer or keyboard focus. Apply the
        // latest cached snapshot at Closed, even if the popup is now hidden.
        flyout.Closed += OnTrayRecentClosed;
        return button;
    }

    private void OnTrayRecentClosed(object? sender, object args)
    {
        // A native resize can dismiss a flyout too. Defer Studio/text-size layout changes,
        // not just its item diff, until the pointer/keyboard user has dismissed Recent.
        if (_isTrayTilesRefreshPending)
        {
            RefreshTrayTiles();
        }
        else if (_isTrayWidthRefreshPending)
        {
            UpdateTrayPopupWidth();
        }

        RefreshRecentCapturesButton();
    }

    private async Task HandleRecentCaptureCardActionAsync(
        RecentMenuEntry entry,
        RecentCaptureCardAction action)
    {
        try
        {
            if (action == RecentCaptureCardAction.Copy && entry.Capture is { } copy)
            {
                await ClipboardService.CopySavedClipAsync(copy.Path, copy.Type);
                return;
            }

            if (action == RecentCaptureCardAction.Edit)
            {
                _trayPopup?.Hide();
                if (entry.Capture is { } capture)
                {
                    OpenRecentCapture(capture);
                }
                else
                {
                    OpenStudioWindow(entry.StudioDraft!.Id);
                }
                return;
            }

            if (action == RecentCaptureCardAction.Pin && entry.Capture is { Type: CaptureType.Screenshot } screenshot)
            {
                _trayPopup?.Hide();
                await PinScreenshotAsync(screenshot.Path);
                return;
            }

            if (action == RecentCaptureCardAction.Reveal)
            {
                _trayPopup?.Hide();
                if (entry.Capture is { } capture)
                {
                    RevealInExplorer(capture.Path);
                }
                else
                {
                    OpenFolder(Services.GetRequiredService<IStudioProjectStore>().GetPaths(entry.StudioDraft!.Id).ProjectDirectory);
                }
                return;
            }

            if (action == RecentCaptureCardAction.Delete)
            {
                await DeleteRecentEntryAsync(entry);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Recent capture action failed: {ex}");
            ShowMessageNotification(AppText.Get("TrayRetryRecentActionFailed"));
            throw;
        }
    }

    private async Task DeleteRecentEntryAsync(RecentMenuEntry entry)
    {
        var title = RecentCapturesFlyout.EntryTitle(entry);
        var isStudio = entry.StudioDraft is not null;
        if (isStudio)
        {
            // A Studio project's recording and edits are deleted for good, so this always asks.
            var dialog = new ContentDialog
            {
                Title = AppText.Get("MenuDeleteStudioQuestion"),
                Content = AppText.Format("MenuRemoveStudioMessage", title),
                PrimaryButtonText = AppText.Get("MenuRemoveProject"),
                CloseButtonText = AppText.Get("MenuCancel"),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = _trayLayout?.XamlRoot,
            };
            if (dialog.XamlRoot is null || await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }
        else if (!await ClipDeleteConfirmation.ApproveAsync(
                     Services.GetRequiredService<IClipsLibrarySettings>(),
                     async () => _trayLayout?.XamlRoot is { } xamlRoot
                         ? await ClipDeleteDialog.ShowAsync(
                             xamlRoot, ClipDeleteConfirmation.Title(title), ClipDeleteConfirmation.Message(1), "RecentDeleteDialog")
                         : default))
        {
            return;
        }

        if (entry.Capture is { } saved)
        {
            if (!File.Exists(saved.Path) || !ShellRecycleBin.MoveFile(saved.Path, warnBeforePermanentDelete: true))
            {
                ShowMessageNotification(AppText.Get("TrayRetryRecycleFailed"));
                return;
            }

            Services.GetRequiredService<IClipMetadataStore>().Remove(saved.Path);
            Services.GetRequiredService<IRecentCaptureService>().Remove(saved.Path);
        }
        else
        {
            if (!await StudioWindows().TryDeleteLibraryProjectAsync(entry.StudioDraft!.Id))
            {
                ShowMessageNotification(AppText.Get("ProjectListInUse"));
                return;
            }
        }

        ShowMessageNotification(isStudio ? AppText.Get("TrayRetryProjectDeleted") : AppText.Get("TrayRetryRecycled"));
        RefreshRecentCapturesButton();
    }

    /// <summary>
    /// Diffs the cached entries without rebuilding an open flyout underneath keyboard focus.
    /// Thumbnail loading is delegated to realized cards and never happens during a tray refresh.
    /// </summary>
    private void RefreshRecentCapturesButton()
    {
        if (_isExiting
            || _recentCapturesButton is not { Flyout: RecentCapturesFlyout flyout } button
            || flyout.IsOpen)
        {
            return;
        }

        var settings = Services.GetRequiredService<ICaptureSettings>();
        var entries = Services.GetRequiredService<StudioRecentDrafts>().EntriesFor(
            _trayCaptures,
            settings.RecentCapturesLimit);
        flyout.Update(entries);
        var count = flyout.Count;
        button.Content = QuickAccessContent(GlyphHistory, count == 0
            ? AppText.Get("MenuNoCaptures")
            : AppText.Format("MenuRecentCount", count));
        if (count == 0 && button.FocusState != FocusState.Unfocused)
        {
            _screenshotTile?.Button.Focus(FocusState.Programmatic);
        }

        button.IsEnabled = count > 0;
    }

    private static Grid QuickAccessContent(string glyph, string text)
    {
        var panel = new Grid { ColumnSpacing = 6 };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition());
        panel.Children.Add(new FontIcon { Glyph = glyph, FontFamily = FluentIconFont, FontSize = 14 });
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(label, 1);
        panel.Children.Add(label);
        return panel;
    }

    private static string TrayShortcut(string label, string? accelerator) =>
        string.IsNullOrEmpty(accelerator) ? label : AppText.Format("MenuShortcut", label, accelerator);

    private sealed class CaptureTile
    {
        public required Button Button { get; init; }
        public required FontIcon Icon { get; init; }
        public required TextBlock Label { get; init; }
    }

    private CaptureTile CreateCaptureTile(string text, string automationId, string glyph, string? accelerator, ICommand command, Action dismiss)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontFamily = FluentIconFont,
            FontSize = 22,
        };
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        foreach (var property in new[]
        {
            TextBlock.FontFamilyProperty,
            TextBlock.FontSizeProperty,
            TextBlock.FontWeightProperty,
            TextBlock.FontStyleProperty,
            TextBlock.FontStretchProperty,
            TextBlock.CharacterSpacingProperty,
            TextBlock.IsTextScaleFactorEnabledProperty,
        })
        {
            label.RegisterPropertyChangedCallback(property, (_, _) => _trayWidthInvalidation?.Request());
        }

        var panel = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(icon);
        panel.Children.Add(label);

        var button = new Button
        {
            Content = panel,
            Command = command,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(TrayPopupLayout.TileSidePadding, 14, TrayPopupLayout.TileSidePadding, 14),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, automationId);
        ToolTipService.SetToolTip(button, TrayShortcut(text, accelerator));
        button.Click += (_, _) => dismiss();
        return new CaptureTile { Button = button, Icon = icon, Label = label };
    }

    private Button CreateFooterButton(
        string glyph,
        string tooltip,
        string automationId,
        ICommand? command,
        Action? dismiss)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontFamily = FluentIconFont, FontSize = 16 },
            Width = TrayPopupFooterButtonSize,
            Height = TrayPopupFooterButtonSize,
            Padding = new Thickness(6),
            Command = command,
            Style = ResourceStyle("SubtleButtonStyle"),
        };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, automationId);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        if (dismiss is not null) button.Click += (_, _) => dismiss();
        return button;
    }

    private static Style? ResourceStyle(string key)
        => Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    private Task CaptureScreenshotAsync() => BeginCaptureAsync(CaptureType.Screenshot);

    private Task CaptureScreenshotRegionAsync() => BeginCaptureAsync(CaptureType.Screenshot, CapturePickerMode.Region);

    private Task CaptureScreenshotWindowAsync() => BeginCaptureAsync(CaptureType.Screenshot, CapturePickerMode.Window);

    private Task CaptureScreenshotScreenAsync() => BeginCaptureAsync(CaptureType.Screenshot, CapturePickerMode.Screen);

    private Task RecognizeTextAsync() => BeginCaptureAsync(CaptureType.Screenshot, CapturePickerMode.RecognizeText);

    private async Task RunPrecisionToolAsync(PrecisionTool tool)
    {
        _trayPopup?.Hide();
        if (!CanStartEditorCapture())
        {
            ShowMessageNotification(AppText.Get("TrayRetryPrecisionBusy"));
            return;
        }

        using var flow = new CancellationTokenSource();
        _captureFlowCts = flow;
        CancelUpdateChecks();
        try
        {
            var monitorService = Services.GetRequiredService<IMonitorService>();
            var monitors = monitorService.GetMonitors();
            var frames = await RegionSelectController.CaptureFrozenMonitorFramesAsync(
                monitors, RegionSelectWindow.ShowCaptureHelper, flow.Token);
            var selection = await RegionSelectController.RunAsync(
                monitors, flow.Token, requireFrozenBackdrop: true, frozenBackdrops: frames, precisionTool: tool);
            flow.Token.ThrowIfCancellationRequested();
            if (selection is not { } result)
                return;
            if (!monitors.All(monitorService.GetMonitors().Contains))
                throw new FreezeCaptureException();

            if (tool == PrecisionTool.Measure)
            {
                var scale = monitors.First(m => m.HMonitor == result.HMonitor).ScaleFactor;
                ShowPrecisionResultWindow(new PrecisionResultWindow(PrecisionMeasurement.Create(result.Region, scale)));
                return;
            }

            var frame = result.CropFrozen();
            if (tool == PrecisionTool.Color)
            {
                var color = PrecisionCapture.Sample(frame);
                var window = new PrecisionResultWindow(color);
                ShowPrecisionResultWindow(window);
                await window.CopyAsync("HEX", color.Hex);
                return;
            }

            var values = await Task.Run(() => PrecisionCapture.ReadBarcodes(frame), flow.Token);
            flow.Token.ThrowIfCancellationRequested();
            if (values.Length == 0)
                ShowMessageNotification(AppText.Get("TrayRetryNoBarcode"));
            else
                ShowPrecisionResultWindow(new PrecisionResultWindow(values));
        }
        catch (OperationCanceledException) when (flow.IsCancellationRequested)
        {
        }
        catch (FreezeCaptureException ex)
        {
            ShowMessageNotification(ex.Message);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Precision tool {tool} failed: {ex.GetType().Name}");
            ShowMessageNotification(AppText.Get("TrayRetryPrecisionFailed"));
        }
        finally
        {
            _captureFlowCts = null;
        }
    }

    private void ShowPrecisionResultWindow(PrecisionResultWindow window)
    {
        _precisionResultWindow?.Close();
        _precisionResultWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_precisionResultWindow, window))
                _precisionResultWindow = null;
        };
        ActivateWindowToForeground(window);
    }

    /// <summary>
    /// Shows the capture picker bar (Region / Screen / Window + countdown), resolves the
    /// chosen target, runs the countdown, then performs the capture or starts recording.
    /// </summary>
    /// <param name="videoCommand">
    /// What a video recording was asked for with, which decides whether it is one for Studio.
    /// Null for a screenshot or a GIF.
    /// </param>
    /// <param name="studioDraftCompleted">
    /// For a Studio recording whose caller waits for the draft it leaves; a recording asked for
    /// with anything but <see cref="VideoRecordingCommand.StudioRecording"/> ignores it. Called on
    /// the UI thread with the id of the finished draft, instead of opening the editor. The
    /// recording counts as still being processed (<see cref="HasPendingStudioDraftCompletion"/>)
    /// until it returns. It is kept when the recording is restarted, and dropped when the
    /// recording fails to start, is cancelled or discarded, or leaves no draft.
    /// </param>
    /// <param name="validateStudioStart">
    /// Called on the UI thread right before the recorder starts, after the countdown and the
    /// preparation, to check what the caller depends on. What it throws cancels the recording,
    /// is not reported as a failure to save, and reaches an automation caller as it was thrown.
    /// </param>
    /// <param name="studioTakeEnded">
    /// Called once when the Studio recording that <paramref name="studioDraftCompleted"/> waits
    /// for will leave no draft: it never started, was discarded, or was kept as a plain video.
    /// </param>
    /// <param name="studioSegment">
    /// The plan segment a Studio take is recorded for: its target is used instead of the picker
    /// when it is here, its devices are preselected for this recording only, and its cue and
    /// script are shown while it records.
    /// </param>
    /// <param name="replacementSink">Private, single-shot editor request; never route to screenshot outputs.</param>
    /// <param name="replacementToken">Canceled when the requesting editor goes away.</param>
    /// <param name="editorTitle">Picker title for an editor-only image request.</param>
    private async Task BeginCaptureAsync(
        CaptureType type,
        CapturePickerMode? forcedMode = null,
        bool abortIfRecording = false,
        VideoRecordingCommand? videoCommand = null,
        TargetSelection? automationSelection = null,
        VideoRecordingOptions? automationOptions = null,
        Func<string, Task>? studioDraftCompleted = null,
        Action? validateStudioStart = null,
        Action? studioTakeEnded = null,
        StudioSegmentRecordingRequest? studioSegment = null,
        Action<CapturedFrame>? replacementSink = null,
        CancellationToken replacementToken = default,
        string? editorTitle = null)
    {
        var studioTake = type == CaptureType.Video
            && videoCommand == VideoRecordingCommand.StudioRecording
            && studioDraftCompleted is not null
                ? new StudioTake(studioDraftCompleted, studioTakeEnded)
                : null;

        if (replacementSink is null && automationSelection is null && studioTake is null && studioSegment is null && !abortIfRecording)
        {
            var requested = forcedMode is null
                ? StudioRecording.GetRequestedPickerIntent(type, videoCommand)
                : (CapturePickerIntent?)null;
            await CloseReplaceablePickerAsync(requested);
        }

        // Another take, or its callback, still holds the recorder's result.
        if (_captureFlowCts is not null || _scrollingPanel is not null
            || (type is CaptureType.Video or CaptureType.Gif && !_recording.CanApply(RecordingTrigger.Prepare))
            || (studioTake is not null && _studioTake is not null))
        {
            FinishStudioTake(studioTake);
            if (automationSelection is not null)
            {
                throw new AutomationException(AutomationErrorCodes.Busy, "Another capture is in progress.");
            }
            return;
        }

        // After the check above: a command that is ignored because a capture is being set up
        // must not change which kind of recording that one is.
        if (type == CaptureType.Video && videoCommand is { } command)
        {
            StudioRecording.Begin(command);
        }

        var captureFlowCts = replacementSink is null ? new CancellationTokenSource()
            : CancellationTokenSource.CreateLinkedTokenSource(replacementToken);
        _captureFlowCts = captureFlowCts;
        CancelUpdateChecks();
        var captureFlowEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _captureFlowEnded = captureFlowEnded;
        Task? recorderPrepare = null;
        var windowAreaDisplayChanged = false;
        var studioTakeStarted = false;
        var studioStartRejected = false;
        // Set once a recorder's StartAsync returns; from then on the recording is live.
        var recordingStarted = false;
        // This flow began a video or GIF take, and ends it if its recorder never starts.
        var ownsRecordingTake = false;
        var returnToPicker = false;
        try
        {
            CaptureFlowTrace.Begin(type.ToString().ToLowerInvariant() + (forcedMode is null ? string.Empty : $"/{forcedMode}"));

            // Warm the shared D3D capture device in the background so the first capture is fast.
            Services.GetRequiredService<IScreenCaptureService>().WarmUp();

            // For an auto-reopened picker, bail out if a recording started during the delay.
            if (abortIfRecording && (_isExiting || IsAnyRecordingActive()))
            {
                return;
            }

            var settings = Services.GetRequiredService<ICaptureSettings>();
            WindowCaptureVisibility.Policy.BeginCapture(settings.IncludeTinyClipsInCapture, IsAnyRecordingActive());
            var (cdEnabled, cdDuration) = GetCountdown(settings, type);
            var segment = type == CaptureType.Video && automationSelection is null && studioSegment is not null
                ? await ResolveStudioSegmentAsync(studioSegment)
                : null;
            var segmentMode = segment?.PickerMode;
            var wasPickerInitiated = automationSelection is null
                && forcedMode is null
                && segmentMode is null
                && (replacementSink is not null || settings.ShouldShowCapturePicker(type));

            var pick = automationSelection is not null
                ? new CapturePickerResult(CapturePickerMode.Screen, cdEnabled, cdDuration, settings.VideoRecordingTimeLimitMinutes)
                : segmentMode is { } plannedMode
                    ? new CapturePickerResult(plannedMode, cdEnabled, cdDuration, settings.VideoRecordingTimeLimitMinutes)
                    : wasPickerInitiated
                        ? await RunCapturePickerAsync(
                            StudioRecording.GetPickerIntent(type),
                            isReplaceable: replacementSink is null && studioTake is null && studioSegment is null,
                            cdEnabled,
                            cdDuration,
                            settings.VideoRecordingTimeLimitMinutes,
                            editorTitle, captureFlowCts.Token)
                        : new CapturePickerResult(
                            forcedMode ?? CapturePickerMode.Region,
                            cdEnabled,
                            cdDuration,
                            settings.VideoRecordingTimeLimitMinutes);
            CaptureFlowTrace.Mark($"picker: result {(pick is null ? "cancelled" : pick.Mode.ToString())}");
            if (pick is null)
            {
                return;
            }

            captureFlowCts.Token.ThrowIfCancellationRequested();
            if (replacementSink is not null && !pick.Mode.IsSingleScreenshot())
                throw new InvalidOperationException(AppText.Get("TrayRetryChooseTarget"));

            var hasCountdown = pick.CountdownEnabled && pick.CountdownDuration > 0;
            var freezeBeforeSelecting = type == CaptureType.Screenshot
                && automationSelection is null
                && pick.Mode.ShouldFreezeBeforeSelection(
                    forcedMode == CapturePickerMode.Region, hasCountdown, settings.ScreenshotFreezeBeforeSelecting);
            IReadOnlyDictionary<nint, CapturedFrame>? frozenBackdrops = null;
            if (freezeBeforeSelecting && hasCountdown)
            {
                var monitors = Services.GetRequiredService<IMonitorService>();
                await CountdownWindow.RunAsync(
                    pick.CountdownDuration,
                    monitors.GetMonitorUnderCursor(),
                    captureFlowCts.Token,
                    nonActivating: true,
                    alwaysExcluded: true);
                frozenBackdrops = await RegionSelectController.CaptureFrozenMonitorFramesAsync(
                    monitors.GetMonitors(), RegionSelectWindow.ShowCaptureHelper, captureFlowCts.Token);
            }

            var isTextRecognition = pick.Mode == CapturePickerMode.RecognizeText;
            var isScrolling = type == CaptureType.Screenshot && pick.Mode == CapturePickerMode.Scrolling;
            var resolved = automationSelection is { } selected
                ? selected
                : segment is { PickerMode: not null }
                    ? await ResolveStudioSegmentTargetAsync(segment, captureFlowCts.Token)
                    : await ResolveTargetAsync(
                        isTextRecognition || isScrolling ? CapturePickerMode.Region : pick.Mode,
                        captureFlowCts.Token,
                        freezeBeforeSelecting,
                        frozenBackdrops);
            CaptureFlowTrace.Mark($"target: {(resolved is null ? "cancelled" : "resolved")}");
            if (resolved is not { } selection)
            {
                // Esc in a selector chosen from the picker goes back to the picker, as on macOS.
                // A flow cancelled from outside (another capture, exit) does not.
                returnToPicker = wasPickerInitiated && replacementSink is null && studioTake is null
                    && studioSegment is null && !captureFlowCts.IsCancellationRequested;
                return;
            }
            frozenBackdrops = null;

            RecordingSetupResult? recordingSetup = null;
            var videoOptions = VideoRecordingOptions.Default;
            if (type is CaptureType.Video or CaptureType.Gif)
            {
                if (automationSelection is null)
                {
                    // Asked here, when the recording is set up, and again before it starts.
                    var isStudioRecording = type == CaptureType.Video && StudioRecording.IsForStudio;
                    recordingSetup = await ShowRecordingSetupAsync(type, selection, settings, isStudioRecording, segment?.Setup);
                    CaptureFlowTrace.Mark($"setup: {(recordingSetup is null ? "cancelled" : "confirmed")}");
                    if (recordingSetup is null)
                    {
                        CloseRecordingRegionIndicator();
                        return;
                    }

                    ApplyRecordingSetup(type, recordingSetup, settings, isStudioRecording, segment?.Request.Segment.Recording);
                }

                // The pre-warm below and the start after the countdown get this same value: the
                // recorder only reuses a prepared pipeline for a start with matching options.
                videoOptions = BuildVideoRecordingOptions(type);
                if (videoOptions.RecordForStudio && recordingSetup?.RecordStudioShortcuts == true)
                {
                    videoOptions = videoOptions with
                    {
                        RecordStudioShortcuts = true,
                        ReportShortcutCaptureUnavailable = () => ShowMessageNotification(
                            AppText.Get("TrayRetryShortcutUnavailable")),
                    };
                }
                if (segment is not null && recordingSetup is not null)
                {
                    videoOptions = WithStudioSegment(videoOptions, segment.Request, recordingSetup);
                }

                if (automationOptions is not null)
                {
                    videoOptions = videoOptions with
                    {
                        RecordMicrophone = automationOptions.RecordMicrophone,
                        WebcamEnabled = automationOptions.WebcamEnabled,
                        RecordSystemAudio = automationOptions.RecordSystemAudio ?? videoOptions.RecordSystemAudio,
                        RequireRequestedDevices = automationOptions.RequireRequestedDevices,
                        TeleprompterScript = automationOptions.TeleprompterScript ?? videoOptions.TeleprompterScript,
                        ValidateDeviceAccess = EnsureAutomationDevicePermissions,
                    };
                    EnsureAutomationDevicePermissions(videoOptions);
                }

                // A stopped GIF can still own the recorder while its frames are being encoded.
                ownsRecordingTake = _recording.Begin(type);
                if (!ownsRecordingTake)
                {
                    return;
                }
                _activeSegmentCue = segment?.Request.Cue;

                // Pre-warm the whole recording pipeline (capture session, encoder, webcam, audio)
                // while the countdown runs so the recording starts the instant it hits zero.
                recorderPrepare = PrepareRecorderAsync(type, selection, videoOptions, captureFlowCts.Token);
            }

            var showDisabledStopDuringCountdown = type is CaptureType.Video or CaptureType.Gif
                && pick.CountdownEnabled
                && pick.CountdownDuration > 0;
            if (showDisabledStopDuringCountdown)
            {
                ShowRecordingIndicator(type, selection, stopEnabled: false, startTimer: false);
            }

            RegionIndicatorWindow? regionIndicator = null;
            // Scrolling capture has no countdown: the user controls timing by scrolling.
            var countdownRan = hasCountdown && !isScrolling && !freezeBeforeSelecting;
            if (countdownRan)
            {
                if (ownsRecordingTake)
                {
                    _recording.Apply(RecordingTrigger.BeginCountdown);
                }

                try
                {
                    var recordingRegionAlreadyShown = type is CaptureType.Video or CaptureType.Gif
                        && _recordingRegionIndicator is not null;
                    if (selection.Region is { } region && !recordingRegionAlreadyShown)
                    {
                        regionIndicator = new RegionIndicatorWindow();
                        regionIndicator.Show(ToVirtualDesktopRegion(selection.Target, region));
                    }

                    await CountdownWindow.RunAsync(
                        pick.CountdownDuration, selection.Monitor, captureFlowCts.Token,
                        cancelRecording: ownsRecordingTake && automationSelection is null ? captureFlowCts.Cancel : null);
                }
                finally
                {
                    regionIndicator?.ClosePanel();
                }
            }

            if (!EnsureWindowAreaDisplayAvailable(selection, replacementSink is not null))
            {
                // Cancel rather than return so the handler below discards the pre-warmed
                // recorder and closes the countdown indicators.
                windowAreaDisplayChanged = true;
                captureFlowCts.Cancel();
                captureFlowCts.Token.ThrowIfCancellationRequested();
            }

            switch (type)
            {
                case CaptureType.Screenshot when isTextRecognition:
                    captureFlowCts.Token.ThrowIfCancellationRequested();
                    try
                    {
                        var text = await Services.GetRequiredService<IOcrService>()
                            .RecognizeAsync(selection.Target, selection.Region, captureFlowCts.Token);
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            ShowMessageNotification(AppText.Get("TrayRetryNoText"));
                        }
                        else
                        {
                            await ClipboardService.CopyTextAsync(text);
                            ShowMessageNotification(AppText.Get("TrayRetryTextCopied"));
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Debug.WriteLine($"Text recognition failed: {ex}");
                        ShowMessageNotification(AppText.Get("TrayRetryTextFailed"));
                    }

                    break;

                case CaptureType.Screenshot when isScrolling:
                    captureFlowCts.Token.ThrowIfCancellationRequested();
                    await StartScrollingCaptureAsync(selection, settings, wasPickerInitiated, captureFlowCts.Token);
                    break;

                case CaptureType.Screenshot:
                    captureFlowCts.Token.ThrowIfCancellationRequested();
                    await CaptureScreenshotAndPresentAsync(
                        selection, settings, countdownRan, wasPickerInitiated, captureFlowCts.Token, freezeBeforeSelecting, replacementSink);
                    break;

                case CaptureType.Video:
                    captureFlowCts.Token.ThrowIfCancellationRequested();

                    if (automationOptions is not null)
                    {
                        EnsureAutomationDevicePermissions(videoOptions);
                    }
                    settings.VideoRecordingTimeLimitMinutes = (int)Math.Round(Math.Max(0, pick.VideoTimeLimitMinutes));
                    _activeRecordingSelection = selection with { Backdrop = null };
                    _activeRecordingType = CaptureType.Video;
                    _activeVideoRecordingOptions = videoOptions;
                    _activeRecordingWasPickerInitiated = wasPickerInitiated;
                    _activeRecordingWasStartedByAutomation = automationSelection is not null;
                    ShowRecordingRegionIndicator(selection);
                    if (!showDisabledStopDuringCountdown)
                    {
                        ShowRecordingIndicator(CaptureType.Video, selection);
                    }
                    AcquireDisplaySleepAssertionIfEnabled();
                    await AwaitRecorderPrepareAsync(recorderPrepare);
                    videoOptions.ValidateDeviceAccess?.Invoke(videoOptions);
                    if (validateStudioStart is not null)
                    {
                        try
                        {
                            validateStudioStart();
                        }
                        catch
                        {
                            studioStartRejected = true;
                            throw;
                        }
                    }

                    // Kept before the recorder starts: its completion is queued to this thread,
                    // and can run while StartAsync is still awaited.
                    if (studioTake is not null)
                    {
                        if (videoOptions.RecordForStudio)
                        {
                            _studioTake = studioTake;
                        }
                        else
                        {
                            FinishStudioTake(studioTake);
                        }
                    }

                    await Services.GetRequiredService<IVideoRecordingService>()
                        .StartAsync(selection.Target, selection.Region, pick.VideoTimeLimitMinutes, videoOptions, captureFlowCts.Token);
                    recordingStarted = true;
                    MarkRecordingTakeStarted(Services.GetRequiredService<IVideoRecordingService>().IsRecording);
                    studioTakeStarted = studioTake is not null && videoOptions.RecordForStudio;
                    CaptureFlowTrace.Mark("video: StartAsync returned");
                    ActivateRecordingIndicatorForStartedCapture(CaptureType.Video);
                    break;

                case CaptureType.Gif:
                    captureFlowCts.Token.ThrowIfCancellationRequested();
                    // An agent's start has no setup and records Manual, with the same safety stop.
                    _activeGifDuration = recordingSetup?.GifDuration ?? GifTakeDuration.Manual;
                    _activeRecordingSelection = selection with { Backdrop = null };
                    _activeRecordingType = CaptureType.Gif;
                    _activeRecordingWasPickerInitiated = wasPickerInitiated;
                    _activeRecordingWasStartedByAutomation = automationSelection is not null;
                    ShowRecordingRegionIndicator(selection);
                    if (!showDisabledStopDuringCountdown)
                    {
                        ShowRecordingIndicator(CaptureType.Gif, selection);
                    }
                    AcquireDisplaySleepAssertionIfEnabled();
                    await AwaitRecorderPrepareAsync(recorderPrepare);
                    await Services.GetRequiredService<IGifRecordingService>()
                        .StartAsync(selection.Target, selection.Region, _activeGifDuration, captureFlowCts.Token);
                    recordingStarted = true;
                    MarkRecordingTakeStarted(Services.GetRequiredService<IGifRecordingService>().IsRecording);
                    CaptureFlowTrace.Mark("gif: StartAsync returned");
                    ActivateRecordingIndicatorForStartedCapture(CaptureType.Gif);
                    break;
            }
        }
        catch (Exception ex) when (recordingStarted)
        {
            // The recorder is running and Stop ends it as usual: this is not a failed capture, so
            // nothing is reset or reported as unsaved.
            Debug.WriteLine($"Capture flow failed after the recording started: {ex}");
            CaptureFlowTrace.Mark($"flow failed after the recording started; keeping it: {RecordingActivation.Describe(ex)}");
        }
        catch (OperationCanceledException) when (replacementSink is null)
        {
            CaptureFlowTrace.Mark("flow cancelled");
            if (_scrollingPanel is not null)
            {
                Services.GetRequiredService<IScrollingCaptureService>().Cancel();
                FinishScrollingCapture(null);
            }
            CloseRecordingRegionIndicator();
            HideRecordingIndicatorIfNotRecording();
            // Keep ownership until this countdown's pre-warm can no longer discard a retry.
            if (ownsRecordingTake)
            {
                await DiscardPreparedRecordersAsync(recorderPrepare);
            }
            _activeRecordingSelection = null;
            _activeRecordingType = null;
            _activeRecordingWasPickerInitiated = false;
            _activeRecordingWasStartedByAutomation = false;
            if (type is CaptureType.Video or CaptureType.Gif)
            {
                _activeSegmentCue = null;
            }
            if (!IsAnyRecordingActive())
            {
                ReleaseDisplaySleepAssertion();
            }
            UpdateRecordingState();
            if (automationSelection is not null)
            {
                if (windowAreaDisplayChanged)
                {
                    throw new AutomationException(AutomationErrorCodes.Conflict,
                        "The selected display changed. Call capture.targets and start again.");
                }
                throw;
            }
        }
        catch (Exception ex) when (replacementSink is null)
        {
            Debug.WriteLine($"Capture failed: {ex}");
            CaptureFlowTrace.Mark($"flow failed: {RecordingActivation.Describe(ex)}");
            if (_scrollingPanel is not null)
            {
                Services.GetRequiredService<IScrollingCaptureService>().Cancel();
                FinishScrollingCapture(null);
            }
            if (ownsRecordingTake)
            {
                await DiscardPreparedRecordersAsync(recorderPrepare);
            }
            // A start the caller refused is reported by that caller, not as a failure to save.
            if (!studioStartRejected)
            {
                if (type is CaptureType.Video or CaptureType.Gif)
                {
                    DiagnosticFailure.Report(DiagnosticOperation.RecordingStart, DiagnosticStage.Start, ex);
                }
                if (ex is FreezeCaptureException)
                {
                    ShowMessageNotification(ex.Message);
                }
                else if (ex is CaptureVisibilityException)
                {
                    ShowMessageNotification(AppText.Format("TrayRetryCaptureCancelled", ex.Message));
                }
                else if (ex is GifCapacityException)
                {
                    ShowRecordingFailureNotification(AppText.Get("NoticeGIFStartFailed"), ex.Message);
                }
                else if (ex is not RecordingDeviceStartException)
                {
                    ShowSaveFailureNotification(CaptureOutputDescription(type));
                }
            }
            UpdateRecordingState();
            CloseRecordingRegionIndicator();
            _activeRecordingSelection = null;
            _activeRecordingType = null;
            _activeRecordingWasPickerInitiated = false;
            _activeRecordingWasStartedByAutomation = false;
            if (type is CaptureType.Video or CaptureType.Gif)
            {
                _activeSegmentCue = null;
            }
            if (!IsAnyRecordingActive())
            {
                ReleaseDisplaySleepAssertion();
            }
            HideRecordingIndicatorIfNotRecording();
            if (ex is RecordingDeviceStartException && studioSegment is not null)
            {
                // The Studio editor is restored by its host and shows this actionable error.
                throw;
            }
            if (automationSelection is not null)
            {
                if (ex is AutomationException || studioStartRejected)
                {
                    throw;
                }
                throw new AutomationException(AutomationErrorCodes.Internal,
                    $"Recording failed to start: {ex.Message}");
            }
        }
        finally
        {
            if (ownsRecordingTake && !recordingStarted
                && _recording.Phase is RecordingPhase.Starting or RecordingPhase.Countdown)
            {
                _recording.Apply(RecordingTrigger.Abandon);
            }

            if (!studioTakeStarted)
            {
                FinishStudioTake(studioTake);
            }

            if (ReferenceEquals(_captureFlowCts, captureFlowCts))
            {
                _captureFlowCts = null;
            }

            if (ReferenceEquals(_captureFlowEnded, captureFlowEnded))
            {
                _captureFlowEnded = null;
            }

            captureFlowCts.Dispose();
            captureFlowEnded.TrySetResult();

            // After the flow is cleared, so the reopened picker can start a new one.
            if (returnToPicker && !_isExiting)
            {
                _ = ReopenPickerAfterCaptureAsync(type);
            }
        }
    }

    /// <summary>
    /// Shows the capture picker. A replaceable picker is closed when another kind of capture is
    /// asked for while it is open, so that capture starts instead of being ignored.
    /// </summary>
    private async Task<CapturePickerResult?> RunCapturePickerAsync(
        CapturePickerIntent intent,
        bool isReplaceable,
        bool countdownEnabled,
        int countdownDuration,
        double videoTimeLimitMinutes, string? editorTitle, CancellationToken token)
    {
        _replaceablePickerIntent = isReplaceable ? intent : null;
        try
        {
            return await CapturePickerWindow.RunAsync(intent, countdownEnabled, countdownDuration, videoTimeLimitMinutes, editorTitle, token);
        }
        finally
        {
            _replaceablePickerIntent = null;
        }
    }

    /// <summary>
    /// Cancels an open, replaceable capture picker unless it is the one asked for, and waits for
    /// its capture flow to end. <paramref name="requested"/> is null for a capture that skips the
    /// picker, which always replaces it.
    /// </summary>
    private async Task CloseReplaceablePickerAsync(CapturePickerIntent? requested)
    {
        if (_replaceablePickerIntent is not { } open || open == requested || _captureFlowEnded is not { } flowEnded)
        {
            return;
        }

        CapturePickerWindow.CancelActive();
        await flowEnded.Task;
    }

    /// <summary>
    /// Pre-warms the recorder on a worker thread. The recorders' prepare paths rarely yield, so
    /// called directly they would hold the UI thread for seconds (capture session, audio devices,
    /// encoder activation) and the countdown would only appear once they were done.
    /// </summary>
    private static Task PrepareRecorderAsync(
        CaptureType type,
        TargetSelection selection,
        VideoRecordingOptions videoOptions,
        CancellationToken cancellationToken)
    {
        var target = selection.Target;
        var region = selection.Region;
        return type == CaptureType.Video
            ? Task.Run(() => Services.GetRequiredService<IVideoRecordingService>().PrepareAsync(target, region, videoOptions, cancellationToken), CancellationToken.None)
            : Task.Run(() => Services.GetRequiredService<IGifRecordingService>().PrepareAsync(target, region, cancellationToken), CancellationToken.None);
    }

    /// <summary>
    /// Decides whether a video recording is one for Studio: by the command it was asked for
    /// with, and only while Studio is switched on. The recording setup panel has no say in it.
    /// </summary>
    private StudioRecordingIntent StudioRecording =>
        _studioRecordingIntent ??= new StudioRecordingIntent(Services.GetRequiredService<StudioStyleCatalog>());

    /// <summary>
    /// The per-recording options for a video. Anything other than a recording made for Studio gets
    /// <see cref="VideoRecordingOptions.Default"/>, which is the ordinary recording path.
    /// </summary>
    private VideoRecordingOptions BuildVideoRecordingOptions(CaptureType type) =>
        type == CaptureType.Video
            ? StudioRecording.CreateOptions(AppVersionInfo.GetCurrentVersionText())
            : VideoRecordingOptions.Default;

    /// <summary>
    /// Waits for a background pre-warm to settle. Failures are swallowed here: StartAsync will
    /// rebuild the pipeline itself and surface any real error through the normal path.
    /// </summary>
    private static async Task AwaitRecorderPrepareAsync(Task? prepare)
    {
        if (prepare is null)
        {
            return;
        }

        try
        {
            await prepare;
            CaptureFlowTrace.Mark("recorder: pre-warm complete");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Recorder pre-warm failed (will retry in StartAsync): {ex}");
            CaptureFlowTrace.Mark("recorder: pre-warm failed");
        }
    }

    private static async Task DiscardPreparedRecordersAsync(Task? pendingPrepare = null)
    {
        // A pre-warm still running on its worker would otherwise finish after the discard and
        // leave the capture session, camera and audio devices running.
        if (pendingPrepare is not null)
        {
            try
            {
                await pendingPrepare;
            }
            catch
            {
                // The prepare cleans up after its own failure.
            }
        }

        try
        {
            await Services.GetRequiredService<IVideoRecordingService>().DiscardPreparedAsync();
            await Services.GetRequiredService<IGifRecordingService>().DiscardPreparedAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Discarding prepared recorder failed: {ex}");
        }
    }

    /// <summary>
    /// Produces the screenshot and gets it in front of the user as fast as possible. A strict
    /// frozen selection or countdown-first screenshot uses its selected backdrop directly, so it
    /// never captures the screen a second time. The editor is opened from the in-memory frame
    /// while encoding/saving/clipboard run concurrently, so the window appears before the PNG hits disk.
    /// </summary>
    private async Task CaptureScreenshotAndPresentAsync(
        TargetSelection selection,
        ICaptureSettings settings,
        bool countdownRan,
        bool wasPickerInitiated,
        CancellationToken cancellationToken,
        bool freezeBeforeSelecting,
        Action<CapturedFrame>? replacementSink)
    {
        if (replacementSink is null && !ScreenshotOutputPolicy.Read(settings).HasAnyOutput)
        {
            PresentScreenshotOutputProblem(NoScreenshotOutputMessage, offerSettings: true);
            ReopenPickerAfterCaptureIfNeeded(CaptureType.Screenshot, wasPickerInitiated);
            return;
        }

        await SingleScreenshot.DeliverAsync(
            () => AcquireScreenshotAsync(selection, countdownRan, freezeBeforeSelecting, cancellationToken),
            PresentAsync, replacementSink, cancellationToken);

        async Task PresentAsync(CapturedFrame frame)
        {
            if (settings.ShowBrandingOverlay)
            {
                // Brand once, up front, so the in-memory editor preview matches the saved file.
                new BrandingOverlayCompositor().Draw(frame.BgraPixels, frame.Width, frame.Height);
            }

            await TrackScreenshotPresentationAsync(
                PresentScreenshotFrameAsync(frame, settings, wasPickerInitiated, alreadyBranded: true,
                    capturedHMonitor: ResolveMonitorForTarget(selection.Target)?.HMonitor));
        }
    }

    private static async Task<CapturedFrame> AcquireScreenshotAsync(TargetSelection selection,
        bool countdownRan, bool freezeBeforeSelecting, CancellationToken cancellationToken)
    {
        CapturedFrame frame;
        var selectedBackdrop = freezeBeforeSelecting
            ? RegionSelectController.RequireFrozenFrame(selection.Monitor, selection.Backdrop)
            : selection.Backdrop;
        if (selectedBackdrop is { } backdrop && !countdownRan)
        {
            frame = selection.Region is { } region
                ? new RegionSelectResult(selection.Target.HMonitor, region, backdrop).CropFrozen()
                : backdrop;
            CaptureFlowTrace.Mark("screenshot: cropped from frozen backdrop");
        }
        else
        {
            frame = await Services.GetRequiredService<IScreenCaptureService>()
                .CaptureAsync(selection.Target, selection.Region, includeCursor: false, cancellationToken);
            CaptureFlowTrace.Mark("screenshot: live frame captured");
        }

        return frame;
    }

    /// <summary>
    /// Shared post-capture path for normal and scrolling screenshots. Temporary files never enter
    /// the saved-clip path; the editor can still open from memory while encoding runs.
    /// </summary>
    private async Task PresentScreenshotFrameAsync(
        CapturedFrame frame,
        ICaptureSettings settings,
        bool wasPickerInitiated,
        bool alreadyBranded,
        bool allowEditor = true,
        nint? capturedHMonitor = null)
    {
        var selection = ScreenshotOutputPolicy.Read(settings);
        var state = new ScreenshotPresentationState(
            frame, selection, allowEditor, alreadyBranded, wasPickerInitiated, capturedHMonitor);
        if (!selection.HasAnyOutput)
        {
            ShowScreenshotRecovery(state, NoScreenshotOutputMessage);
            return;
        }

        if (!await RouteAndPresentScreenshotAsync(state, selection))
            ShowScreenshotRecovery(state, ScreenshotRecoveryReason(state.LastResult!, state.Progress.Copied));
    }

    private sealed class ScreenshotPresentationState(
        CapturedFrame frame, ScreenshotOutputSelection selection, bool fitsEditor,
        bool alreadyBranded, bool wasPickerInitiated, nint? capturedHMonitor)
    {
        public CapturedFrame Frame => Progress.Frame ??
            throw new InvalidOperationException("The screenshot no longer needs recovery.");
        public bool FitsEditor { get; } = fitsEditor;
        public bool AlreadyBranded { get; } = alreadyBranded;
        public bool WasPickerInitiated { get; } = wasPickerInitiated;
        public nint? CapturedHMonitor { get; } = capturedHMonitor;
        public ScreenshotRecoveryProgress Progress { get; } = new(selection, fitsEditor, frame);
        public ScreenshotRoutingResult? LastResult { get; set; }
        public ScreenshotEditorWindow? Editor { get; set; }
        public bool AnalyticsRecorded { get; set; }
        public bool IsRouting { get; set; }
        public bool IsRecoveryOpen { get; set; }
        public bool IsFinished { get; set; }
        public bool PreviewPresented { get; set; }
    }

    private async Task TrackScreenshotPresentationAsync(Task presentation)
    {
        _pendingScreenshotPresentations.Add(presentation);
        try { await presentation; }
        finally { _pendingScreenshotPresentations.Remove(presentation); }
    }

    private async Task<bool> RouteAndPresentScreenshotAsync(
        ScreenshotPresentationState state, ScreenshotOutputSelection selection)
    {
        state.IsRouting = true;
        try
        {
            ScreenshotTemporaryFileLease? previewSource = null;
            var settings = Services.GetRequiredService<ICaptureSettings>();
            Action<ScreenshotTemporaryFileLease>? retainPreviewSource = settings.ScreenshotPreviewMode != ScreenshotPreviewMode.Never && !state.PreviewPresented
                ? source => previewSource = source.Retain()
                : null;
            var (result, editor) = await RouteScreenshotAsync(state, selection, retainPreviewSource);
            using var source = previewSource;
            if (result.Editor == ScreenshotEditorOutcome.Loaded && editor is { HasImageLoadFailure: true })
                result = result with { Editor = ScreenshotEditorOutcome.Failed };
            else if (result.Editor == ScreenshotEditorOutcome.Loaded && editor is { IsClosed: true })
                result = result with { Editor = ScreenshotEditorOutcome.Closed };

            state.LastResult = result;
            state.Editor = editor;
            state.AnalyticsRecorded |= result.AnalyticsRecorded;
            state.Progress.RecordResult(selection, result);
            var editorIsOpen = result.Editor == ScreenshotEditorOutcome.Loaded && editor is { IsClosed: false };
            ShowScreenshotPreview(state, result, editor, source);
            if (state.Progress.RequiresRecovery(result, editorIsOpen, editor?.HasPermanentSave == true))
            {
                LogScreenshotRoutingFailures(result);
                return false;
            }

            PresentScreenshotResult(result, editor);
            if (!editorIsOpen && !state.IsRecoveryOpen)
                FinishScreenshotPresentation(state, result.EditorHandlesLifecycle);
            return true;
        }
        finally { state.IsRouting = false; }
    }

    private async Task<(ScreenshotRoutingResult Result, ScreenshotEditorWindow? Editor)> RouteScreenshotAsync(
        ScreenshotPresentationState state, ScreenshotOutputSelection selection,
        Action<ScreenshotTemporaryFileLease>? retainPreviewSource)
    {
        var completion = new TaskCompletionSource<ScreenshotRoutingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settings = Services.GetRequiredService<ICaptureSettings>();
        ScreenshotRoutingResult result;
        ScreenshotEditorWindow? editor = null;
        try
        {
            result = await Services.GetRequiredService<ScreenshotCaptureRouter>().RouteAsync(
                state.Frame, selection, state.FitsEditor, useMemoryEditor: settings.ScreenshotScale is not (> 0 and < 100),
                state.AlreadyBranded,
                path => selection.SaveToDisk
                    ? ClipboardService.CopySavedClipAsync(path, CaptureType.Screenshot)
                    : ClipboardService.CopyTemporaryScreenshotAsync(path),
                request => OpenRoutedScreenshotEditorAsync(request, state, completion.Task,
                    window => { editor = window; state.Editor = window; }),
                recordCapture: !state.AnalyticsRecorded, retainPreviewSource: retainPreviewSource);
        }
        catch (Exception ex)
        {
            // Keep the frame recoverable even for an unexpected service or analytics failure.
            result = new(selection.SaveToDisk, null, false, ScreenshotEditorOutcome.NotRequested,
                selection.OpenEditor && !state.FitsEditor, false, ex, null, null);
        }
        completion.TrySetResult(result);
        return (result, editor);
    }

    private void PresentScreenshotResult(ScreenshotRoutingResult result, ScreenshotEditorWindow? editor)
    {
        LogScreenshotRoutingFailures(result);
        var problems = new List<string>();
        var editorIsOpen = result.Editor == ScreenshotEditorOutcome.Loaded && editor is { IsClosed: false };
        var savedPath = (result.IsPermanent ? result.Path : null) ?? editor?.PermanentSavePath;
        if (result.CopyError is not null)
        {
            problems.Add(editorIsOpen
                ? AppText.Get("NoticeCopyFromEditor")
                : savedPath is not null
                    ? AppText.Get("NoticeCopyFromFile")
                    : AppText.Get("NoticeCopyFailed"));
        }
        if (result.WriteError is not null && editorIsOpen)
            problems.Add(AppText.Get("NoticeSaveFromEditor"));
        if (result.EditorUnavailable)
            problems.Add(result.IsPermanent
                ? AppText.Get("NoticeLargeScreenshotSaved")
                : AppText.Get("NoticeLargeScreenshotCopied"));
        else if (result.Editor == ScreenshotEditorOutcome.Failed)
            problems.Add(result.IsPermanent
                ? AppText.Get("NoticeScreenshotEditorSaved")
                : AppText.Get("NoticeScreenshotEditorCopied"));

        if (problems.Count > 0)
            PresentScreenshotOutputProblem(string.Join(" ", problems),
                editorIsOpen ? editor : null, savedPath,
                revealFile: result.EditorUnavailable || result.Editor == ScreenshotEditorOutcome.Failed);

        if (!result.EditorHandlesLifecycle)
        {
            if (result.ShouldPresentSavedResult && result.Path is { } path)
            {
                if (Services.GetRequiredService<ICaptureSettings>().ShowInExplorer) RevealInExplorer(path);
                ShowSaveToast(path);
            }
            else if (result.Copied)
            {
                Announce(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent,
                    AppText.Get("NoticeScreenshotCopied"), "ScreenshotCopied");
            }
        }
    }

    private static void LogScreenshotRoutingFailures(ScreenshotRoutingResult result)
    {
        if (result.WriteError is not null) CrashDiagnostics.Log("Screenshot output", result.WriteError, handled: true);
        if (result.CopyError is not null) CrashDiagnostics.Log("Screenshot clipboard", result.CopyError, handled: true);
        if (result.EditorError is not null) CrashDiagnostics.Log("Screenshot editor", result.EditorError, handled: true);
    }

    private static string ScreenshotRecoveryReason(ScreenshotRoutingResult result, bool copied)
    {
        if (result.EditorUnavailable)
            return copied
                ? AppText.Get("TrayRetryTooLargeCopied")
                : AppText.Get("TrayRetryTooLargeScrolling");
        if (result.WriteError is not null)
            return AppText.Get("TrayRetryPrepareFailed");
        if (result.CopyError is not null)
            return AppText.Get("TrayRetryCopyFailed");
        if (copied)
            return AppText.Get("TrayRetryOpenFailedCopied");
        return AppText.Get("TrayRetryOpenFailed");
    }

    private void ReportScreenshotOutputProblem(string message)
    {
        Announce(AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.ImportantMostRecent,
            message, "ScreenshotOutputProblem");
        ShowMessageNotification(message);
    }

    private void PresentScreenshotOutputProblem(
        string message, ScreenshotEditorWindow? editor = null, string? savedPath = null,
        bool offerSettings = false, bool revealFile = false)
    {
        ReportScreenshotOutputProblem(message);
        if (editor?.ShowOutputWarning(message) == true) return;

        ScreenshotOutputNoticeWindow? window = null;
        try
        {
            Action? action = null;
            string? label = null;
            if (savedPath is { } path)
            {
                action = revealFile ? () => RevealInExplorer(path) : () => OpenScreenshotEditor(path);
                label = revealFile ? AppText.Get("NoticeShowInFolder") : AppText.Get("NoticeOpenScreenshot");
            }
            else if (offerSettings)
            {
                action = OpenSettingsWindow;
                label = AppText.Get("NoticeOpenSettings");
            }
            window = new ScreenshotOutputNoticeWindow(message, Services.GetRequiredService<ICaptureSettings>(), label, action);
            _screenshotOutputNoticeWindows.Add(window);
            window.Closed += (_, _) => _screenshotOutputNoticeWindows.Remove(window);
            ActivateWindowToForeground(window);
        }
        catch (Exception ex)
        {
            CrashDiagnostics.Log("Show screenshot output notice", ex, handled: true);
            if (window is not null)
            {
                _screenshotOutputNoticeWindows.Remove(window);
                try { window.Close(); }
                catch (Exception closeException) { CrashDiagnostics.Log("Close screenshot output notice", closeException, handled: true); }
            }
        }
    }

    private void ShowScreenshotRecovery(ScreenshotPresentationState state, string reason)
    {
        if (state.IsRecoveryOpen || state.IsFinished) return;
        ScreenshotRecoveryWindow? window = null;
        Func<Task<bool>>? retry = state.Progress.CanRetry
            ? async () =>
            {
                var delivered = await RouteAndPresentScreenshotAsync(state, state.Progress.RetrySelection);
                if (!delivered && !state.Progress.CanRetry) window?.DisableRetry();
                return delivered;
            }
            : null;
        async Task<bool> SaveAsync()
        {
            var path = await Services.GetRequiredService<ScreenshotCaptureRouter>()
                .SaveRecoveredAsync(state.Frame, state.AlreadyBranded, recordCapture: !state.AnalyticsRecorded);
            state.Progress.ReleaseFrame();
            state.AnalyticsRecorded = true;
            PresentRecoverySave(path);
            return true;
        }
        async Task<bool> SaveAsAsync(string destination)
        {
            var path = await Services.GetRequiredService<ScreenshotCaptureRouter>()
                .SaveRecoveredAsAsync(state.Frame, destination, state.AlreadyBranded, recordCapture: !state.AnalyticsRecorded);
            state.Progress.ReleaseFrame();
            state.AnalyticsRecorded = true;
            PresentRecoverySave(path);
            return true;
        }
        void PresentRecoverySave(string path)
        {
            if (state.LastResult is { } result)
                ShowScreenshotPreview(state, result with { IsPermanent = true, Path = path }, state.Editor, null);
            if (Services.GetRequiredService<ICaptureSettings>().ShowInExplorer) RevealInExplorer(path);
            ShowSaveToast(path);
        }

        var suppressClosedFlow = false;
        try
        {
            state.IsRecoveryOpen = true;
            window = new ScreenshotRecoveryWindow(reason, retry, SaveAsync, SaveAsAsync,
                Services.GetRequiredService<ICaptureSettings>());
            _screenshotRecoveryWindows.Add(window);
            window.Closed += (_, _) =>
            {
                _screenshotRecoveryWindows.Remove(window);
                state.IsRecoveryOpen = false;
                if (!suppressClosedFlow && (state.Editor is null || state.Editor.IsClosed))
                    FinishScreenshotPresentation(state, state.LastResult?.EditorHandlesLifecycle == true);
            };
            Announce(AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.ImportantMostRecent,
                reason, "ScreenshotRecovery");
            ActivateWindowToForeground(window);
        }
        catch (Exception ex)
        {
            state.IsRecoveryOpen = false;
            CrashDiagnostics.Log("Show screenshot recovery", ex, handled: true);
            if (window is not null)
            {
                suppressClosedFlow = true;
                _screenshotRecoveryWindows.Remove(window);
                try { window.CloseForPresentationRetry(); }
                catch (Exception closeException) { CrashDiagnostics.Log("Close screenshot recovery", closeException, handled: true); }
            }
            // Keep the pixels in memory and provide a way to retry even if window creation failed.
            _deferredScreenshotRecoveries.Add(() => ShowScreenshotRecovery(state, reason));
            ReportScreenshotOutputProblem(AppText.Get("TrayRetryRecoveryUnavailable"));
        }
    }

    private void RetryDeferredScreenshotRecovery()
    {
        if (_deferredScreenshotRecoveries.Count == 0) return;
        var retry = _deferredScreenshotRecoveries[0];
        _deferredScreenshotRecoveries.RemoveAt(0);
        retry();
    }

    /// <summary>Automation always uses this permanent path, regardless of interactive save settings.</summary>
    private async Task<string> SavePersistentScreenshotFrameAsync(
        IScreenshotService screenshots, CapturedFrame frame, bool alreadyBranded, CancellationToken cancellationToken = default)
    {
        var path = await screenshots.SaveFrameAsync(frame, applyBranding: !alreadyBranded, cancellationToken);
        Services.GetRequiredService<IRecentCaptureService>().Record(path, CaptureType.Screenshot);
        await CopyToClipboardAsync(path, CaptureType.Screenshot);
        CaptureFlowTrace.Mark("screenshot: saved + clipboard");
        return path;
    }

    // -- Scrolling (panorama) capture --------------------------------------------------------

    /// <summary>
    /// Starts a scrolling capture of the selected region and shows the floating Done/Cancel
    /// panel. Returns as soon as capture is streaming; the panel's callbacks drive stop/cancel.
    /// </summary>
    private async Task StartScrollingCaptureAsync(
        TargetSelection selection,
        ICaptureSettings settings,
        bool wasPickerInitiated,
        CancellationToken cancellationToken,
        bool isAutomation = false)
    {
        var service = Services.GetRequiredService<IScrollingCaptureService>();
        if (service.IsActive || _scrollingPanel is not null)
        {
            return;
        }

        // Agent scrolling captures start here without the capture flow.
        if (isAutomation && _isInstallingPackageUpdate)
        {
            throw new InvalidOperationException("An update is being installed. Try again after Tiny Clips restarts.");
        }

        CancelUpdateChecks();

        if (!isAutomation && !ScreenshotOutputPolicy.Read(settings).HasAnyOutput)
        {
            ReportScreenshotOutputProblem(NoScreenshotOutputMessage);
            ReopenPickerAfterCaptureIfNeeded(CaptureType.Screenshot, wasPickerInitiated);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // The editor renders through Win2D/XAML textures, which cap at 16 384 px; only let the
        // panorama grow past that when it will be saved straight to disk.
        var limits = !isAutomation && settings.ShowScreenshotEditor
            ? PanoramaCaptureLimits.ForEditor
            : PanoramaCaptureLimits.Default;

        var panel = new ScrollingCaptureWindow();
        _scrollingPanel = panel;
        _scrollingWasPickerInitiated = wasPickerInitiated;
        _scrollingWasAutomation = isAutomation;
        _scrollingFrameCount = 0;
        _scrollingStopping = false;
        panel.StopRequested = () =>
        {
            if (isAutomation)
            {
                _ = StopAutomationScrollingCaptureFromUiAsync();
            }
            else
            {
                _ = StopScrollingCaptureAsync();
            }
        };
        panel.CancelRequested = CancelScrollingCapture;

        _scrollingProgressHandler = count => _dispatcher?.TryEnqueue(() =>
        {
            if (ReferenceEquals(_scrollingPanel, panel))
            {
                panel.UpdateFrameCount(count);
                _scrollingFrameCount = count;
            }
        });
        _scrollingLimitHandler = reason => _dispatcher?.TryEnqueue(() =>
        {
            if (!ReferenceEquals(_scrollingPanel, panel))
            {
                return;
            }

            var message = reason switch
            {
                PanoramaCaptureLimitReason.Memory => AppText.Get("TrayRetryScrollMemory"),
                PanoramaCaptureLimitReason.OutputHeight => AppText.Get("TrayRetryScrollHeight"),
                PanoramaCaptureLimitReason.FrameCount => AppText.Get("TrayRetryScrollFrames"),
                _ => AppText.Get("TrayRetryScrollLimit"),
            };
            panel.ShowStatus(message);
            Announce(
                AutomationNotificationKind.Other,
                AutomationNotificationProcessing.ImportantMostRecent,
                message,
                "ScrollingCaptureLimit");
            if (isAutomation)
            {
                _ = StopAutomationScrollingCaptureFromUiAsync();
            }
            else
            {
                _ = StopScrollingCaptureAsync();
            }
        });
        _scrollingFailedHandler = error => _dispatcher?.TryEnqueue(() =>
        {
            if (!ReferenceEquals(_scrollingPanel, panel) || (_scrollingWasAutomation && _scrollingStopping))
            {
                return;
            }

            service.Cancel();
            FinishScrollingCapture(error);
        });
        service.Progress += _scrollingProgressHandler;
        service.LimitReached += _scrollingLimitHandler;
        service.Failed += _scrollingFailedHandler;

        if (settings.ShowRegionIndicator)
        {
            _scrollingRegionIndicator = ShowRegionIndicator(selection);
        }

        var monitor = selection.Monitor ?? ResolveMonitorForTarget(selection.Target);
        PixelRect? regionInVirtualDesktop = selection.Region is { } region
            ? ToVirtualDesktopRegion(selection.Target, region)
            : null;
        panel.ShowNear(monitor, regionInVirtualDesktop);
        Announce(
            AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent,
            AppText.Get("TrayRetryScrollStarted"),
            "ScrollingCaptureStarted");

        try
        {
            await service.StartAsync(selection.Target, selection.Region, limits, cancellationToken);
        }
        catch (Exception ex)
        {
            FinishScrollingCapture(ex);
            if (ex is OperationCanceledException || isAutomation)
            {
                throw;
            }
        }
    }

    private async Task StopScrollingCaptureAsync()
    {
        if (_scrollingStopping || _scrollingPanel is not { } panel)
        {
            return;
        }

        _scrollingStopping = true;
        panel.MarkFinishing();
        CaptureFlowTrace.Mark("scrolling: stop requested");

        var service = Services.GetRequiredService<IScrollingCaptureService>();
        CapturedFrame frame;
        try
        {
            frame = await service.StopAsync();
        }
        catch (Exception ex)
        {
            FinishScrollingCapture(ex);
            return;
        }

        var wasPickerInitiated = _scrollingWasPickerInitiated;
        FinishScrollingCapture(null);

        var settings = Services.GetRequiredService<ICaptureSettings>();
        try
        {
            if (settings.ShowBrandingOverlay)
            {
                new BrandingOverlayCompositor().Draw(frame.BgraPixels, frame.Width, frame.Height);
            }

            // The editor setting may have changed mid-capture. An oversized image is never
            // automatically saved when saving is off; routing offers explicit recovery instead.
            var fitsEditor = frame.Width <= PanoramaCaptureLimits.EditorMaxOutputHeight
                && frame.Height <= PanoramaCaptureLimits.EditorMaxOutputHeight;
            await TrackScreenshotPresentationAsync(PresentScreenshotFrameAsync(
                frame, settings, wasPickerInitiated, alreadyBranded: true, allowEditor: fitsEditor));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Scrolling capture save failed: {ex}");
            ShowSaveFailureNotification(AppText.Get("NoticeScrollingCapture"));
            ReopenPickerAfterCaptureIfNeeded(CaptureType.Screenshot, wasPickerInitiated);
        }
    }

    private void CancelScrollingCapture()
    {
        if (_scrollingPanel is null || (_scrollingWasAutomation && _scrollingStopping))
        {
            return;
        }

        Services.GetRequiredService<IScrollingCaptureService>().Cancel();
        FinishScrollingCapture(new PanoramaCaptureException(PanoramaCaptureError.Cancelled));
    }

    /// <summary>
    /// Tears down the scrolling panel, region indicator and service subscriptions. With an
    /// <paramref name="error"/>, reports it (unless it is a cancellation) and reopens the picker
    /// if configured; on success the caller presents the stitched image instead.
    /// </summary>
    private void FinishScrollingCapture(Exception? error)
    {
        var service = Services.GetRequiredService<IScrollingCaptureService>();
        if (_scrollingProgressHandler is { } progress)
        {
            service.Progress -= progress;
        }

        if (_scrollingLimitHandler is { } limit)
        {
            service.LimitReached -= limit;
        }

        if (_scrollingFailedHandler is { } failed)
        {
            service.Failed -= failed;
        }

        _scrollingProgressHandler = null;
        _scrollingLimitHandler = null;
        _scrollingFailedHandler = null;

        var panel = _scrollingPanel;
        _scrollingPanel = null;
        panel?.ClosePanel();

        var indicator = _scrollingRegionIndicator;
        _scrollingRegionIndicator = null;
        indicator?.ClosePanel();

        var wasPickerInitiated = _scrollingWasPickerInitiated;
        _scrollingWasPickerInitiated = false;
        _scrollingWasAutomation = false;
        _scrollingFrameCount = 0;
        _scrollingStopping = false;

        if (error is null)
        {
            return;
        }

        if (error is PanoramaCaptureException { IsCancellation: true } || error is OperationCanceledException)
        {
            CaptureFlowTrace.Mark("scrolling: cancelled");
        }
        else
        {
            Debug.WriteLine($"Scrolling capture failed: {error}");
            CaptureFlowTrace.Mark($"scrolling: failed ({error.GetType().Name})");
            ShowScrollingCaptureFailureNotification(error.Message);
        }

        ReopenPickerAfterCaptureIfNeeded(CaptureType.Screenshot, wasPickerInitiated);
    }

    private void ShowScrollingCaptureFailureNotification(string details)
    {
        Announce(
            AutomationNotificationKind.ActionAborted,
            AutomationNotificationProcessing.ImportantMostRecent,
            AppText.Format("NoticeScrollingFailedDetails", details),
            "ScrollingCaptureFailed");

        try
        {
            EnsureNotificationsRegistered();
            AppNotificationManager.Default.Show(
                new AppNotificationBuilder()
                    .AddText(AppText.Get("NoticeScrollingFailed"))
                    .AddText(details)
                    .BuildNotification());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show scrolling capture notification: {ex}");
        }
    }

    private async Task<RecordingSetupResult?> ShowRecordingSetupAsync(
        CaptureType type,
        TargetSelection selection,
        ICaptureSettings settings,
        bool isStudioRecording,
        RecordingSetupSegment? segment = null)
    {
        if (type != CaptureType.Gif)
        {
            return await ShowRecordingSetupOnceAsync(type, selection, settings, isStudioRecording, segment);
        }

        // A GIF duration is checked against the target again once chosen: a window can change
        // size while setup is open. A choice that no longer fits comes back with the reason.
        string? notice = null;
        while (true)
        {
            var result = await ShowRecordingSetupOnceAsync(
                type, selection, settings, isStudioRecording, segment, TryMeasureGifCapacity(selection), notice);
            if (result is null)
            {
                return null;
            }

            var recheck = TryMeasureGifCapacity(selection);
            if (recheck?.Fits(result.GifDuration) == true)
            {
                return result;
            }

            notice = recheck?.UnavailableReason(result.GifDuration)
                ?? AppText.Get("DeviceSetupGifTargetChanged");
        }
    }

    private static GifCapacity? TryMeasureGifCapacity(TargetSelection selection)
    {
        try
        {
            return Services.GetRequiredService<IGifRecordingService>().MeasureCapacity(selection.Target, selection.Region);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"GIF capacity measurement failed: {ex}");
            return null;
        }
    }

    private async Task<RecordingSetupResult?> ShowRecordingSetupOnceAsync(
        CaptureType type,
        TargetSelection selection,
        ICaptureSettings settings,
        bool isStudioRecording,
        RecordingSetupSegment? segment = null,
        GifCapacity? gifCapacity = null,
        string? gifNotice = null)
    {
        var windowAreaSummary = selection.WindowArea is { } area
            ? area.WasClipped
                ? AppText.Format("TrayRetryWindowAreaClipped", WindowPickerGeometry.FormatSize(area.ClippedBounds))
                : AppText.Format("TrayRetryWindowArea", WindowPickerGeometry.FormatSize(area.ClippedBounds))
            : null;
        PixelRect? region = null;
        if (selection.Region is { } selectedRegion)
        {
            region = ToVirtualDesktopRegion(selection.Target, selectedRegion);
            RegionIndicatorWindow? setupRegionIndicator = null;
            try
            {
                if (settings.ShowRegionIndicator)
                {
                    setupRegionIndicator = ShowRegionIndicator(selection);
                }

                var monitor = selection.Monitor ?? ResolveMonitorForTarget(selection.Target);
                var audioDevices = Services.GetRequiredService<IAudioDeviceService>();
                var webcamDevices = Services.GetRequiredService<IWebcamDeviceEnumerator>();
                var mediaPermissions = Services.GetRequiredService<IMediaDevicePermissionService>();
                return await RecordingSetupWindow.RunAsync(
                    type,
                    settings,
                    audioDevices,
                    webcamDevices,
                    mediaPermissions,
                    monitor,
                    region,
                    isStudioRecording,
                    windowAreaSummary,
                    segment,
                    gifCapacity,
                    gifNotice);
            }
            finally
            {
                setupRegionIndicator?.ClosePanel();
            }
        }

        var setupMonitor = selection.Monitor ?? ResolveMonitorForTarget(selection.Target);
        var setupAudioDevices = Services.GetRequiredService<IAudioDeviceService>();
        var setupWebcamDevices = Services.GetRequiredService<IWebcamDeviceEnumerator>();
        var setupMediaPermissions = Services.GetRequiredService<IMediaDevicePermissionService>();
        return await RecordingSetupWindow.RunAsync(
            type,
            settings,
            setupAudioDevices,
            setupWebcamDevices,
            setupMediaPermissions,
            setupMonitor,
            region,
            isStudioRecording,
            windowAreaSummary,
            segment,
            gifCapacity,
            gifNotice);
    }

    /// <summary>
    /// Saves the choices made in recording setup as the next recording's defaults. What a plan
    /// segment chose for itself is used for this recording only, so it is not saved. A Studio
    /// recording's click choice is Studio's own default, not the video one.
    /// </summary>
    private static void ApplyRecordingSetup(
        CaptureType type,
        RecordingSetupResult setup,
        ICaptureSettings settings,
        bool isStudioRecording,
        StudioPlanRecording? sessionOnly = null)
    {
        if (setup.ShowMouseClicks is { } showMouseClicks)
        {
            if (isStudioRecording)
            {
                settings.StudioShowClickHighlights = showMouseClicks;
            }
            else
            {
                settings.SetShowMouseClickVisuals(showMouseClicks, type);
            }
        }

        if (type != CaptureType.Video)
        {
            return;
        }

        if (sessionOnly?.SystemAudio is null)
        {
            settings.RecordAudio = setup.RecordSystemAudio;
        }

        if (sessionOnly?.Microphone is null)
        {
            settings.RecordMicrophone = setup.RecordMicrophone;
        }

        if (string.IsNullOrWhiteSpace(sessionOnly?.MicrophoneDevice))
        {
            settings.SelectedMicrophoneId = setup.SelectedMicrophoneId;
        }

        if (sessionOnly?.Camera is null)
        {
            settings.WebcamEnabled = setup.WebcamEnabled;
        }

        if (string.IsNullOrWhiteSpace(sessionOnly?.CameraDevice))
        {
            settings.SelectedWebcamId = setup.SelectedWebcamId;
        }

        settings.WebcamShape = setup.WebcamShape;
        settings.WebcamSizePreset = setup.WebcamSizePreset;
        settings.WebcamCornerPosition = setup.WebcamCornerPosition;
        settings.WebcamCornerRadius = setup.WebcamCornerRadius;
    }

    private async Task<TargetSelection?> ResolveTargetAsync(
        CapturePickerMode mode,
        CancellationToken cancellationToken = default,
        bool requireFrozenBackdrop = false,
        IReadOnlyDictionary<nint, CapturedFrame>? frozenBackdrops = null)
    {
        var monitors = Services.GetRequiredService<IMonitorService>();
        var settings = Services.GetRequiredService<ICaptureSettings>();

        switch (mode)
        {
            case CapturePickerMode.Region:
            case CapturePickerMode.RecognizeText:
            {
                var all = monitors.GetMonitors();
                if (all.Count == 0)
                {
                    if (requireFrozenBackdrop)
                    {
                        throw new FreezeCaptureException();
                    }
                    return null;
                }

                var preferredMonitor = ResolvePreferredMonitor(monitors, settings.MultiMonitorCaptureMode);
                var overlayMonitors = preferredMonitor is { } single ? new[] { single } : all;

                CaptureFlowTrace.Mark("region: starting overlay");
                var result = await RegionSelectController.RunAsync(
                    overlayMonitors, cancellationToken, requireFrozenBackdrop, frozenBackdrops);
                if (result is not { } selection)
                {
                    return null;
                }

                if (requireFrozenBackdrop && !overlayMonitors.All(monitors.GetMonitors().Contains))
                {
                    throw new FreezeCaptureException();
                }

                var selectedMonitor = overlayMonitors.FirstOrDefault(m => m.HMonitor == selection.HMonitor)
                    ?? (requireFrozenBackdrop ? throw new FreezeCaptureException() : monitors.GetPrimaryMonitor());
                return new TargetSelection(CaptureTarget.Monitor(selection.HMonitor), selection.Region, selectedMonitor, selection.Backdrop);
            }

            case CapturePickerMode.Screen:
            {
                var all = monitors.GetMonitors();
                if (all.Count == 0)
                {
                    return null;
                }

                var chosen = ResolvePreferredMonitor(monitors, settings.MultiMonitorCaptureMode);
                if (chosen is null)
                {
                    chosen = all.Count <= 1
                        ? all.FirstOrDefault() ?? monitors.GetPrimaryMonitor()
                        : await ScreenPickerWindow.RunAsync(all, frozenBackdrops, cancellationToken);
                }

                if (chosen is not { } monitor)
                {
                    return null;
                }

                if (frozenBackdrops is null)
                {
                    return new TargetSelection(CaptureTarget.Monitor(monitor.HMonitor), null, monitor);
                }

                if (!monitors.GetMonitors().Contains(monitor)
                    || !frozenBackdrops.TryGetValue(monitor.HMonitor, out var screenBackdrop))
                {
                    throw new FreezeCaptureException();
                }

                return new TargetSelection(CaptureTarget.Monitor(monitor.HMonitor), null, monitor, screenBackdrop);
            }

            case CapturePickerMode.Window:
            {
                // The window picker always spans every monitor so any window can be chosen.
                var all = monitors.GetMonitors();
                var picked = await WindowPickerController.RunAsync(all, cancellationToken);
                return picked is { } selection
                    ? new TargetSelection(CaptureTarget.Window(selection.Hwnd), null, null)
                    : null;
            }

            case CapturePickerMode.WindowArea:
            {
                var all = monitors.GetMonitors();
                var picked = await WindowPickerController.RunAsync(
                    all, cancellationToken, selectArea: true, frozenBackdrops: frozenBackdrops);
                if (picked is not { Area: { } area, Monitor: { } monitor })
                {
                    return null;
                }

                CapturedFrame? areaBackdrop = null;
                if (frozenBackdrops is not null)
                {
                    if (!frozenBackdrops.TryGetValue(monitor.HMonitor, out var frozenAreaBackdrop))
                    {
                        throw new FreezeCaptureException();
                    }

                    areaBackdrop = frozenAreaBackdrop;
                }

                return new TargetSelection(
                    CaptureTarget.Monitor(monitor.HMonitor),
                    area.MonitorLocalBounds,
                    monitor,
                    areaBackdrop,
                    WindowArea: area);
            }

            default:
                return null;
        }
    }

    private static (bool Enabled, int Duration) GetCountdown(ICaptureSettings settings, CaptureType type) => type switch
    {
        CaptureType.Video => (settings.VideoCountdownEnabled, settings.VideoCountdownDuration),
        CaptureType.Gif => (settings.GifCountdownEnabled, settings.GifCountdownDuration),
        _ => (settings.ScreenshotCountdownEnabled, settings.ScreenshotCountdownDuration),
    };

    private static PixelRect ToVirtualDesktopRegion(CaptureTarget target, PixelRect region)
    {
        if (target.HMonitor == 0)
        {
            return region;
        }

        var monitors = Services.GetRequiredService<IMonitorService>().GetMonitors();
        var monitor = monitors.FirstOrDefault(m => m.HMonitor == target.HMonitor);
        return monitor is null
            ? region
            : region with { X = monitor.X + region.X, Y = monitor.Y + region.Y };
    }

    private static MonitorInfo? ResolvePreferredMonitor(IMonitorService monitors, MultiMonitorCaptureMode mode) => mode switch
    {
        MultiMonitorCaptureMode.UnderCursor => monitors.GetMonitorUnderCursor() ?? monitors.GetPrimaryMonitor(),
        MultiMonitorCaptureMode.MainDisplay => monitors.GetPrimaryMonitor(),
        _ => null,
    };

    private static MonitorInfo? ResolveMonitorForTarget(CaptureTarget target)
    {
        var monitorService = Services.GetRequiredService<IMonitorService>();

        if (target.HMonitor != 0)
        {
            var monitors = monitorService.GetMonitors();
            return monitors.FirstOrDefault(m => m.HMonitor == target.HMonitor)
                ?? monitorService.GetPrimaryMonitor();
        }

        if (target.Hwnd != 0)
        {
            return ResolveMonitorForWindowTarget(target.Hwnd) ?? monitorService.GetPrimaryMonitor();
        }

        return monitorService.GetPrimaryMonitor();
    }

    private static MonitorInfo? ResolveMonitorForWindowTarget(nint hwnd)
    {
        var monitorService = Services.GetRequiredService<IMonitorService>();
        var hMonitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (hMonitor == nint.Zero)
        {
            return monitorService.GetPrimaryMonitor();
        }

        var monitors = monitorService.GetMonitors();
        return monitors.FirstOrDefault(m => m.HMonitor == hMonitor) ?? monitorService.GetPrimaryMonitor();
    }

    private bool EnsureWindowAreaDisplayAvailable(TargetSelection selection, bool privateRequest = false)
    {
        if (selection.WindowArea is not { } area || selection.Monitor is not { } selectedMonitor)
        {
            return true;
        }

        var current = Services.GetRequiredService<IMonitorService>().GetMonitors()
            .FirstOrDefault(monitor => monitor.HMonitor == selectedMonitor.HMonitor);
        if (current is not null
            && current.X == selectedMonitor.X
            && current.Y == selectedMonitor.Y
            && current.Width == selectedMonitor.Width
            && current.Height == selectedMonitor.Height
            && current.ScaleFactor == selectedMonitor.ScaleFactor)
        {
            return true;
        }

        CaptureFlowTrace.Mark($"window area: display changed before capture ({area.MonitorIndex})");
        if (privateRequest) throw new InvalidOperationException(AppText.Get("TrayRetryDisplayChanged"));
        ShowMessageNotification(AppText.Get("TrayRetryDisplayChangedNotice"));
        return false;
    }

    private readonly record struct TargetSelection(
        CaptureTarget Target,
        PixelRect? Region,
        MonitorInfo? Monitor,
        CapturedFrame? Backdrop = null,
        WindowAreaSelection? WindowArea = null);

    private Task ToggleVideoAsync() => ToggleVideoAsync(VideoRecordingCommand.RecordVideo);

    /// <summary>
    /// Record video, from the tray menu or from its global hotkey: stops the video recording
    /// that is running, or sets up a new one, which is always an ordinary recording.
    /// </summary>
    private async Task ToggleVideoAsync(VideoRecordingCommand command)
    {
        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();

        try
        {
            if (video.IsRecording)
            {
                await StopActiveRecordingAsync();
                return;
            }

            if (gif.IsRecording)
            {
                return;
            }

            await BeginCaptureAsync(CaptureType.Video, videoCommand: command);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Video recording toggle failed: {ex}");
            UpdateRecordingState();
        }
    }

    /// <summary>
    /// Studio, from the tray menu or its global hotkey. Unless the user said not to ask, it first
    /// asks how to start (#593): record now, plan a video, start a plan from a template, or
    /// continue a planned project. Recording now sets up a video recording that keeps the screen
    /// and the camera as separate layers and opens in Tiny Clips Studio. It only starts one: a
    /// recording that is running is stopped with the Video or GIF command, or its hotkey.
    /// </summary>
    private async Task StartStudioRecordingAsync()
    {
        try
        {
            if (IsAnyRecordingActive() || _isExiting)
            {
                return;
            }

            var settings = Services.GetRequiredService<ICaptureSettings>();
            if (!settings.StudioAskHowToStart)
            {
                await BeginCaptureAsync(CaptureType.Video, videoCommand: VideoRecordingCommand.StudioRecording);
                return;
            }

            // The Studio picker is already open; any other picker gives way to the chooser.
            if (_replaceablePickerIntent == CapturePickerIntent.Studio)
            {
                return;
            }

            await CloseReplaceablePickerAsync(CapturePickerIntent.Studio);

            if (_studioStartWindow is { } open)
            {
                ActivateWindowToForeground(open);
                return;
            }

            var window = new StudioStartWindow(new StudioStartViewModel(
                Services.GetRequiredService<StudioPlanTemplateStore>(),
                Services.GetRequiredService<IStudioProjectStore>()));
            _studioStartWindow = window;
            StudioStartResult result;
            try
            {
                ActivateWindowToForeground(window);
                result = await window.Result;
            }
            finally
            {
                _studioStartWindow = null;
            }

            if (result.Choice is not { } choice || _isExiting)
            {
                return;
            }

            if (result.DontAskAgain)
            {
                settings.StudioAskHowToStart = false;
                if (_settingsWindow is { } settingsWindow)
                {
                    settingsWindow.ViewModel.StudioAskHowToStart = false;
                }
            }

            await StartStudioAsync(choice);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio recording could not be started: {ex}");
            UpdateRecordingState();
        }
    }

    /// <summary>Carries out a choice of the Studio start chooser.</summary>
    private async Task StartStudioAsync(StudioStartChoice choice)
    {
        switch (choice.Kind)
        {
            case StudioStartChoiceKind.RecordNow:
                // A recording may have started while the chooser was open.
                if (!IsAnyRecordingActive())
                {
                    await BeginCaptureAsync(CaptureType.Video, videoCommand: VideoRecordingCommand.StudioRecording);
                }

                return;
            case StudioStartChoiceKind.Continue when choice.Value is { } projectId:
                OpenStudioWindow(projectId);
                return;
            case StudioStartChoiceKind.OpenFile when choice.Value is { } path:
                if (await OpenStudioProjectFileAsync(path) is { } failure)
                {
                    ShowMessageNotification(failure);
                }

                return;
            case StudioStartChoiceKind.PlanBlank:
            case StudioStartChoiceKind.Template when choice.Value is not null:
                break;
            default:
                return;
        }

        var templates = Services.GetRequiredService<StudioPlanTemplateStore>();
        var projects = Services.GetRequiredService<IStudioProjectStore>();
        var version = AppVersionInfo.GetCurrentVersionText();
        try
        {
            var (projectId, notice) = await Task.Run(() =>
            {
                var read = choice.Kind == StudioStartChoiceKind.Template ? templates.Get(choice.Value!) : null;
                var project = projects.CreatePlannedProject(string.Empty, read?.Template, version);
                return (project.Id, choice.Notice ?? read?.WarningMessage);
            });

            if (OpenStudioWindow(projectId) is not null && notice is not null)
            {
                ShowMessageNotification(notice);
            }
        }
        catch (Exception ex) when (ex is StudioPlanTemplateNotFoundException or StudioPlanTemplateInvalidException or IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"A Studio plan could not be created: {ex}");
            ShowMessageNotification(choice.Kind == StudioStartChoiceKind.Template
                ? AppText.Format("TrayRetryTemplateFailed", ex.Message)
                : AppText.Format("TrayRetryPlanFailed", ex.Message));
        }
    }

    private async Task ToggleGifAsync()
    {
        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();

        try
        {
            if (gif.IsRecording)
            {
                await StopActiveRecordingAsync();
                return;
            }

            if (video.IsRecording)
            {
                return;
            }

            await BeginCaptureAsync(CaptureType.Gif);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"GIF recording toggle failed: {ex}");
            UpdateRecordingState();
            HideRecordingIndicatorIfNotRecording();
        }
    }

    private void WireRecordingEvents()
    {
        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();
        video.RecordingCompleted += OnRecordingCompleted;
        video.RecordingFailed += (sender, failure) => OnRecordingEnded(sender, failure.FallbackScreenPath, failure);
        video.StudioRecordingCompleted += OnStudioRecordingCompleted;
        gif.RecordingCompleted += OnRecordingCompleted;
        gif.RecordingStopped += OnGifRecordingStopped;
        gif.LimitReached += OnGifLimitReached;
        video.WebcamCaptureFailed += OnWebcamCaptureFailed;
    }

    /// <summary>
    /// A GIF take reached its duration or capacity. It finishes exactly as if Stop were pressed,
    /// unless that take already ended or was replaced by a restart.
    /// </summary>
    private void OnGifLimitReached(object? sender, GifLimitReachedEventArgs args)
    {
        _dispatcher?.TryEnqueue(() =>
        {
            var gif = Services.GetRequiredService<IGifRecordingService>();
            if (_isExiting || !gif.IsRecording || gif.CurrentTakeId != args.TakeId)
            {
                return;
            }

            _ = StopActiveRecordingAsync();
        });
    }

    private void OnGifRecordingStopped(object? sender, EventArgs args)
    {
        _dispatcher?.TryEnqueue(() =>
        {
            if (!_isExiting)
            {
                UpdateRecordingState();
            }
        });
    }

    private void OnWebcamCaptureFailed(object? sender, string reason)
    {
        _dispatcher?.TryEnqueue(() =>
        {
            HideWebcamPreview();
            ShowRecordingFailureNotification(AppText.Get("NoticeWebcamUnavailableTitle"),
                MediaDevicePermissionService.WebcamFailureText(reason));
        });
    }

    private void ShowVideoRecordingFailure(VideoRecordingFailure failure)
    {
        var reason = failure switch
        {
            { FallbackScreenPath: not null } => AppText.Get("TrayRetryStudioSaveFailed"),
            { WriteFailed: true } => AppText.Get("TrayRetryVideoWriteFailed"),
            _ => AppText.Get("TrayRetryVideoFinishFailed"),
        };
        var screen = failure switch
        {
            { FallbackScreenPath: not null, IsTemporary: true } => AppText.Get("TrayRetryScreenTemporary"),
            { FallbackScreenPath: not null } => AppText.Get("TrayRetryScreenKept"),
            { UnfinishedPath: { } path, IsTemporary: true } => AppText.Format("TrayRetryUnfinishedTemporary", path),
            { UnfinishedPath: { } path } => AppText.Format("TrayRetryUnfinishedKept", path),
            _ => AppText.Get("TrayRetryScreenLost"),
        };
        var details = failure switch
        {
            { SavedCameraPath: { } saved } => AppText.Format("TrayRetryCameraKept", saved, screen),
            { TemporaryCameraPath: { } temporary } => AppText.Format("TrayRetryCameraTemporary", temporary, screen),
            _ => screen,
        };
        Announce(AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.ImportantMostRecent,
            $"{reason} {details}", "VideoRecordingFailed");
        ShowRecordingFailureNotification(reason, details);
    }

    private static void ShowRecordingFailureNotification(string title, string details)
    {
        try
        {
            EnsureNotificationsRegistered();
            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(details)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show recording failure notification: {ex}");
        }
    }

    private static void ShowTeleprompterFailureNotification()
    {
        try
        {
            EnsureNotificationsRegistered();
            var notification = new AppNotificationBuilder()
                .AddText(AppText.Get("TrayRetryTeleprompterUnavailable"))
                .AddText(AppText.Get("TrayRetryTeleprompterHidden"))
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show teleprompter failure notification: {ex}");
        }
    }

    private async Task RunStartupUpdateCheckAsync()
    {
        // A capture can start before this runs; never check during one.
        if (BeginUpdateCheck(out _) is not { } cancellationToken)
        {
            return;
        }

        var result = await CheckForUpdatesAsync(isManualCheck: false, cancellationToken);
        if (result?.Status == AppUpdateStatus.UpdateAvailable)
        {
            ShowUpdateAvailableNotification(result);
        }
    }

    private async Task CheckForUpdatesFromTrayAsync()
    {
        if (BeginUpdateCheck(out var reason) is not { } cancellationToken)
        {
            ShowUpdateCheckNotification(AppText.Get("TrayRetryCheckFailed"), reason ?? AppText.Get("TrayRetryLater"));
            return;
        }

        // Null when a capture started meanwhile: stay quiet rather than notify during it.
        var result = await CheckForUpdatesAsync(isManualCheck: true, cancellationToken);
        switch (result?.Status)
        {
            case null:
                break;
            case AppUpdateStatus.UpToDate:
                ShowUpdateCheckNotification(AppText.Get("TrayRetryUpToDate"),
                    AppText.Format("TrayRetryVersionCurrent", result.CurrentVersion));
                break;
            case AppUpdateStatus.UpdateAvailable:
                ShowUpdateAvailableNotification(result);
                break;
            default:
                ShowUpdateCheckNotification(AppText.Get("TrayRetryCheckFailed"), result.Message ?? AppText.Get("TrayRetryLater"));
                break;
        }
    }

    private static void ShowUpdateAvailableNotification(AppUpdateCheckResult result) =>
        ShowUpdateCheckNotification(AppText.Get("TrayRetryUpdateAvailable"),
            AppText.Format("TrayRetryVersionAvailable", result.LatestVersion?.ToString() ?? string.Empty));

    /// <summary>Checks for updates, or returns null when a capture started and cancelled the check.</summary>
    private async Task<AppUpdateCheckResult?> CheckForUpdatesAsync(bool isManualCheck, CancellationToken cancellationToken)
    {
        var currentVersion = AppVersionInfo.GetCurrentVersion();
        try
        {
            var updateService = Services.GetRequiredService<IAppUpdateService>();
            var result = await updateService.CheckForUpdatesAsync(currentVersion, cancellationToken);
            // The request can finish just before a capture starts and cancels the check.
            cancellationToken.ThrowIfCancellationRequested();
            Debug.WriteLine($"Update check ({(isManualCheck ? "manual" : "startup")}): {result.Status}, current={result.CurrentVersion}, latest={result.LatestVersion}");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Debug.WriteLine($"Update check ({(isManualCheck ? "manual" : "startup")}) stopped: a capture started.");
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Update check ({(isManualCheck ? "manual" : "startup")}) failed unexpectedly: {ex}");
            return AppUpdateCheckResult.Failed(currentVersion, AppText.Get("ExtraPrefUnexpected"));
        }
    }

    private void OnRecordingCompleted(object? sender, string? path) => OnRecordingEnded(sender, path, null);

    private void OnRecordingEnded(object? sender, string? path, VideoRecordingFailure? failure)
    {
        _dispatcher?.TryEnqueue(async () =>
        {
            CaptureFlowTrace.Mark("recording: completed event on UI thread");
            // A take still starting is settled where its recorder starts; a restarted take is one.
            if (_recording.Phase is RecordingPhase.Recording or RecordingPhase.Paused or RecordingPhase.Finalizing)
            {
                if (failure is null)
                {
                    _recording.Complete();
                }
                else
                {
                    _recording.Apply(RecordingTrigger.Abandon);
                }
            }
            double[] recordingMoments = sender is IGifRecordingService ? [] : TakeRecordingMoments();
            UpdateRecordingState();
            HideRecordingIndicator();
            HideProcessingIndicator();
            CloseRecordingRegionIndicator();
            ReleaseDisplaySleepAssertion();
            _activeRecordingSelection = null;
            _activeRecordingType = null;
            var wasPickerInitiated = _activeRecordingWasPickerInitiated;
            var wasStartedByAutomation = _activeRecordingWasStartedByAutomation;
            _activeRecordingWasPickerInitiated = false;
            _activeRecordingWasStartedByAutomation = false;
            _completedRecordingWasPickerInitiated = wasPickerInitiated;
            if (_isExiting && failure is null)
            {
                AbandonStudioTake();
                return;
            }

            var type = sender is IGifRecordingService
                ? CaptureType.Gif
                : CaptureType.Video;
            AnnounceRecordingStopped(type);

            if (failure is not null)
            {
                AbandonStudioTake();
                if (wasStartedByAutomation)
                {
                    _timelineRecordingError = new AutomationException(AutomationErrorCodes.Internal, failure.AutomationMessage);
                    _timelineRecordingTake = null;
                }

                ShowVideoRecordingFailure(failure);
                if (failure.SavedCameraPath is { } camera)
                {
                    Services.GetRequiredService<IRecentCaptureService>().Record(camera, CaptureType.Video);
                }

                // A failed Studio project can still have a regular screen video for the trimmer.
                if (_isExiting || path is null)
                {
                    return;
                }
            }

            if (string.IsNullOrEmpty(path))
            {
                // A Studio recording that made a project reports it right after this, in the
                // second event. A recording that ended with nothing at all never does.
                if (type == CaptureType.Video && _studioTake is { } waiting)
                {
                    SettleStudioTakeWithoutProject(waiting);
                }

                return;
            }

            Services.GetRequiredService<IRecentCaptureService>().Record(path, type);

            var settings = Services.GetRequiredService<ICaptureSettings>();
            var showTrimmer = type == CaptureType.Gif ? settings.ShowGifTrimmer : settings.ShowTrimmer;
            if (showTrimmer && !wasStartedByAutomation)
            {
                OpenTrimmer(path, type, pickerInitiated: wasPickerInitiated, recordingMoments: recordingMoments);
            }
            else
            {
                await FinalizeClipAsync(path, type);
                ReopenPickerAfterCaptureIfNeeded(type, wasPickerInitiated);
            }
        });
    }

    private void OnStudioRecordingCompleted(object? sender, string projectId)
    {
        // The recorder raises RecordingCompleted(null) just before this, so OnRecordingCompleted
        // has already queued the recording UI cleanup ahead of this callback.
        _dispatcher?.TryEnqueue(async () =>
        {
            CaptureFlowTrace.Mark("studio: completed event on UI thread");
            var wasPickerInitiated = _completedRecordingWasPickerInitiated;
            _completedRecordingWasPickerInitiated = false;

            // A caller waits for this draft, so it is theirs: no editor opens and no picker comes
            // back. The take stays pending until their callback is done, which is how a status
            // that asks whether the recording is still processed can tell.
            if (_studioTake is { Completing: false } take)
            {
                if (_isExiting)
                {
                    FinishStudioTake(take);
                    return;
                }

                take.Completing = true;
                try
                {
                    await take.Completed(projectId);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Studio recording callback failed: {ex}");
                }
                finally
                {
                    FinishStudioTake(take);
                }

                return;
            }

            if (_isExiting)
            {
                return;
            }

            OpenStudioProject(projectId, wasPickerInitiated);
            CaptureFlowTrace.Mark("studio: editor window opened");
        });
    }

    /// <summary>
    /// A Studio recording whose caller waits for the draft it leaves, kept from just before the
    /// recorder starts until the caller has been told. Used on the UI thread.
    /// </summary>
    private sealed class StudioTake(Func<string, Task> completed, Action? ended)
    {
        public Func<string, Task> Completed { get; } = completed;

        public Action? Ended { get; } = ended;

        /// <summary>A draft was made and the callback has been, or is being, called.</summary>
        public bool Completing { get; set; }

        public bool Settled { get; set; }
    }

    /// <summary>
    /// Whether a Studio recording that was started for a caller is still being handled: from
    /// before the recorder starts until the caller's callback has returned, or until it is known
    /// that no draft will come. A status that sees no recording running reports processing while
    /// this holds. May be read from any thread.
    /// </summary>
    internal bool HasPendingStudioDraftCompletion => _studioTake is not null;

    /// <summary>
    /// Lets go of a take. The caller is told that no draft will come, unless it already has one.
    /// </summary>
    private void FinishStudioTake(StudioTake? take)
    {
        if (take is null || take.Settled)
        {
            return;
        }

        take.Settled = true;
        if (ReferenceEquals(_studioTake, take))
        {
            _studioTake = null;
        }

        if (take.Completing)
        {
            return;
        }

        try
        {
            take.Ended?.Invoke();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio recording end callback failed: {ex}");
        }
    }

    /// <summary>Ends the take that is kept, as a recording that leaves no draft, unless its draft is on its way.</summary>
    private void AbandonStudioTake()
    {
        if (_studioTake is { Completing: false } take)
        {
            FinishStudioTake(take);
        }
    }

    /// <summary>
    /// Ends a take whose recording said it was done but never reports a project. The recorder
    /// raises the event of a project right after the one before it, from its own thread, so a
    /// moment is given before concluding there is none.
    /// </summary>
    private void SettleStudioTakeWithoutProject(StudioTake take)
    {
        _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(
            _ => _dispatcher?.TryEnqueue(() =>
            {
                if (!take.Completing)
                {
                    FinishStudioTake(take);
                }
            }),
            TaskScheduler.Default);
    }

    /// <summary>
    /// Opens a Studio project for editing, as a finished Studio recording asks for. A recording
    /// started from the capture picker goes back to the picker once the editor window has closed.
    /// Must be called on the UI thread.
    /// </summary>
    private void OpenStudioProject(string projectId, bool pickerInitiated)
    {
        if (OpenStudioWindow(projectId) is { } window)
        {
            void OnEditorClosed(object sender, WindowEventArgs args)
            {
                window.Closed -= OnEditorClosed;
                EditorWindowClosed(() =>
                {
                    if (pickerInitiated)
                    {
                        ReopenPickerAfterCaptureIfNeeded(
                            CaptureType.Video,
                            pickerInitiated: true);
                    }
                });
            }

            window.Closed += OnEditorClosed;
            return;
        }

        if (pickerInitiated)
        {
            ReopenPickerAfterCaptureIfNeeded(CaptureType.Video, pickerInitiated: true);
        }
    }

    /// <summary>
    /// Opens an existing video in Studio as a flat project, and says why when it cannot. Must be
    /// called on the UI thread.
    /// </summary>
    /// <returns>True when an editor window is open for the video.</returns>
    internal async Task<bool> OpenVideoInStudioAsync(string videoPath)
    {
        var result = await StudioWindows().OpenVideoAsync(videoPath);
        if (result.Failure is { } failure)
        {
            ShowMessageNotification(failure);
        }

        return result.Window is not null;
    }

    /// <summary>
    /// Opens a project in the Studio editor, or brings the window that already has it open to the
    /// front. Called for a finished Studio recording, by Settings for a draft, and by the Clips
    /// Library and the recent captures for a video that was exported from a project. Must be
    /// called on the UI thread.
    /// </summary>
    /// <returns>
    /// The window, or null when the app is exiting or the project is being deleted.
    /// </returns>
    internal Window? OpenStudioWindow(string projectId)
    {
        if (_isExiting)
        {
            return null;
        }

        return StudioWindows().Open(projectId);
    }

    /// <summary>The service that opens Studio editors, wired to the app the first time it is asked for.</summary>
    internal StudioWindowService StudioWindows()
    {
        if (_studioWindows is null)
        {
            _studioWindows = Services.GetRequiredService<StudioWindowService>();
            _studioWindows.ActivateWindow = ActivateWindowToForeground;
            _studioWindows.Notify = ShowMessageNotification;
            _studioWindows.Exported += OnStudioExported;
            _studioWindows.ScreenRecordingSaved += OnStudioExported;
            _studioWindows.ErrorReported += (_, e) => ShowMessageNotification(e.Message);
            _studioWindows.CaptionNotificationRequested += (_, e) => ShowStudioProjectNotification(e);
            _studioWindows.ChooseLibraryVideo = ChooseStudioLibraryVideoAsync;
            _studioWindows.CanRecordStudioSegment = CanStartEditorCapture;
            _studioWindows.RecordStudioSegment = RecordStudioSegmentAsync;
            _studioWindows.RecordStudioCameraTake = RecordStudioCameraTakeAsync;
            _studioWindows.Microphones = Services.GetRequiredService<IAudioDeviceService>();
            _studioWindows.RecordNarration = async (editor, device, token) =>
            {
                if (!CanStartEditorCapture()) throw new InvalidOperationException(AppText.Get("TrayRetryNarrationBusy"));
                using var flow = CancellationTokenSource.CreateLinkedTokenSource(token);
                _captureFlowCts = flow;
                CancelUpdateChecks();
                try
                {
                    await editor.RecordNarrationAsync(device,
                        Services.GetRequiredService<IMediaDevicePermissionService>().RequestMicrophoneAccessAsync, flow.Token);
                }
                finally { _captureFlowCts = null; }
            };
            _studioWindows.PlanTemplates = Services.GetRequiredService<StudioPlanTemplateStore>();
            _studioWindows.StyleCatalog = Services.GetRequiredService<StudioStyleCatalog>();
#if TINYCLIPS_STORE_BUILD
            _studioWindows.EditorClosed += OnStudioEditorClosed;
#endif
        }

        return _studioWindows;
    }

    /// <summary>
    /// Whether an editor can start a private capture: nothing is being captured
    /// or recorded, and no earlier take is still being handled. Must be called on the UI thread.
    /// </summary>
    private bool CanStartEditorCapture() =>
        !_isExiting
        && _captureFlowCts is null
        && _scrollingPanel is null
        && _studioTake is null
        && !IsAnyRecordingActive();

    /// <summary>
    /// Records a Studio take for the editor that asked: the capture picker and the recording
    /// follow as they do for Studio recording, but the draft goes to the editor instead of
    /// opening in a window of its own. A plan segment's target, devices and script are used
    /// instead of asking for them where they are known. Returns the id of the draft, or null
    /// when nothing was recorded: the capture was cancelled, discarded or did not start.
    /// </summary>
    private async Task<string?> RecordStudioSegmentAsync(StudioSegmentRecordingRequest? segment, CancellationToken cancellationToken)
    {
        if (!CanStartEditorCapture())
        {
            throw new InvalidOperationException(AppText.Get("TrayRetrySegmentBusy"));
        }

        var draft = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = cancellationToken.Register(() =>
        {
            draft.TrySetCanceled(cancellationToken);

            // Still being set up: stop that. A recording that is under way is left to its user.
            _dispatcher?.TryEnqueue(() =>
            {
                if (_studioTake is null)
                {
                    CancelCaptureFlow();
                }
            });
        });

        await BeginCaptureAsync(
            CaptureType.Video,
            videoCommand: VideoRecordingCommand.StudioRecording,
            studioDraftCompleted: projectId =>
            {
                draft.TrySetResult(projectId);
                return Task.CompletedTask;
            },
            studioTakeEnded: () => draft.TrySetResult(null),
            studioSegment: segment);

        return await draft.Task;
    }

    private static Task<ClipEntry?> ChooseStudioLibraryVideoAsync(Window owner) =>
        TinyClips.App.Views.Studio.StudioLibraryVideoDialog.ChooseAsync(
            owner,
            Services.GetRequiredService<IClipLibraryService>(),
            Services.GetRequiredService<IThumbnailCache>());

    /// <summary>
    /// A video exported from Studio is a saved video like any other: it is copied, revealed and
    /// announced as the settings say, and joins the recent captures, as a trimmed video does. So
    /// is a screen recording that was saved out of a project an editor could not show.
    /// </summary>
    private void OnStudioExported(object? sender, StudioExportedEventArgs e) => AnnounceStudioVideoSaved(e.Path);

    /// <summary>
    /// Treats a video that came out of a Studio project as the saved video it is. Called for an
    /// export, and by Settings for a screen recording saved from the drafts list. May be called
    /// from any thread.
    /// </summary>
    internal void AnnounceStudioVideoSaved(string path)
    {
        _dispatcher?.TryEnqueue(async () =>
        {
            if (_isExiting)
            {
                return;
            }

            await FinalizeClipAsync(path, CaptureType.Video);
            Services.GetRequiredService<IRecentCaptureService>().Record(path, CaptureType.Video);
        });
    }

    private static async Task StopVideoAndProcessResultAsync(IVideoRecordingService video)
    {
        await video.StopAsync();
        // Even a synchronous stop posts OnRecordingEnded to the UI queue. Let it report
        // recovery before clearing the active take or terminating the process on Quit.
        await Task.Yield();
    }

    private static RecordingLifecycle CreateRecordingLifecycle()
    {
        var lifecycle = new RecordingLifecycle();
        lifecycle.Rejected += (phase, trigger) =>
        {
            Debug.WriteLine($"Recording take ignored {trigger} while {phase}.");
            CaptureFlowTrace.Mark($"recording: ignored {trigger} while {phase}");
        };
        return lifecycle;
    }

    /// <summary>
    /// After a recorder's StartAsync returns: the take records, unless it already ended or a
    /// stop has taken it over.
    /// </summary>
    private void MarkRecordingTakeStarted(bool recorderRunning)
    {
        if (_recording.Phase is RecordingPhase.Starting or RecordingPhase.Countdown)
        {
            _recording.Apply(recorderRunning ? RecordingTrigger.Start : RecordingTrigger.Abandon);
        }
    }

    /// <summary>
    /// A running recorder of <paramref name="kind"/> is being stopped. A stop that lands while
    /// StartAsync is still returning stops a take that already records.
    /// </summary>
    private void BeginFinalizingRecordingTake(CaptureType kind)
    {
        if (!_recording.CanApply(RecordingTrigger.Stop) && _recording.Phase != RecordingPhase.Finalizing)
        {
            if (_recording.Phase is not (RecordingPhase.Starting or RecordingPhase.Countdown))
            {
                Debug.WriteLine($"A {kind} recorder was stopped while its take was {_recording.Phase}.");
                _recording.Apply(RecordingTrigger.Abandon);
                _recording.Begin(kind);
            }

            _recording.Apply(RecordingTrigger.Start);
        }

        _recording.Apply(RecordingTrigger.Stop);
    }

    /// <summary>
    /// Once a stop returns: a recorder that still runs failed to stop and keeps recording, and a
    /// take still finalizing has no result on the way.
    /// </summary>
    private void SettleStoppedRecordingTake(CaptureType? stoppedType)
    {
        if (_recording.Phase != RecordingPhase.Finalizing || stoppedType is not { } kind)
        {
            return;
        }

        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();
        var (running, paused) = kind == CaptureType.Video
            ? (video.IsRecording, video.IsPaused)
            : (gif.IsRecording, gif.IsPaused);
        _recording.SettleStop(running, paused);
    }

    private async Task StopActiveRecordingAsync(bool throwOnFailure = false)
    {
        // A camera take cleans up after itself where it is recorded.
        if (_cameraTake is not null)
        {
            await FinishCameraTakeAsync(discard: false);
            return;
        }

        CaptureType? stoppedType = null;

        try
        {
            var video = Services.GetRequiredService<IVideoRecordingService>();
            var gif = Services.GetRequiredService<IGifRecordingService>();

            if (video.IsRecording)
            {
                stoppedType = CaptureType.Video;
                BeginFinalizingRecordingTake(CaptureType.Video);
                CaptureFlowTrace.Begin("stop-video");
                HideRecordingIndicator();
                ShowProcessingIndicator(CaptureType.Video, _activeRecordingSelection);
                CaptureFlowTrace.Mark("video: processing indicator shown");
                await StopVideoAndProcessResultAsync(video);
                CaptureFlowTrace.Mark("video: StopAsync returned");
            }
            else if (gif.IsRecording)
            {
                // Fix the end where Stop landed, before hiding windows or showing progress.
                gif.FreezeStopBoundary();
                stoppedType = CaptureType.Gif;
                // A second stop (the limit and Stop together) joins the first one's finish.
                var alreadyFinishing = _recording.Phase == RecordingPhase.Finalizing;
                if (!alreadyFinishing)
                {
                    BeginFinalizingRecordingTake(CaptureType.Gif);
                    CaptureFlowTrace.Begin("stop-gif");
                    HideRecordingIndicator();
                    // The take may have ended by itself; that reason is shown until the GIF is done.
                    var duration = gif.ActivePlan?.Duration ?? GifTakeDuration.Manual;
                    var reason = gif.EndReason;
                    string? title = null;
                    if (reason is not null)
                    {
                        var seconds = reason == GifLimitReason.Duration ? duration.Seconds() : null;
                        title = seconds is { } completed
                            ? AppText.Format("TrayRetryGifComplete", AppText.Format("DeviceSetupSeconds", completed))
                            : reason == GifLimitReason.Capacity
                                ? AppText.Get("TrayRetryGifLimitReached")
                                : AppText.Get("OverlayUIProcessing.Text");
                        Announce(
                            AutomationNotificationKind.ActionCompleted,
                            AutomationNotificationProcessing.ImportantMostRecent,
                            seconds is { } elapsed
                                ? AppText.Format("TrayRetryGifFinishing", AppText.Count("DeviceSetupSecondsSpoken", elapsed))
                                : AppText.Get("TrayRetryGifLimitFinishing"),
                            "GifRecordingLimitReached");
                    }
                    ShowProcessingIndicator(CaptureType.Gif, _activeRecordingSelection, title);
                }
                var path = await gif.StopAsync();
                if (path is null && _recording.Phase == RecordingPhase.Finalizing)
                {
                    // Nothing was saved, so no completion follows.
                    _recording.Apply(RecordingTrigger.Abandon);
                }
                CaptureFlowTrace.Mark("gif: StopAsync returned");
            }
            else
            {
                CancelCaptureFlow();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to stop active recording: {ex}");
            DiagnosticFailure.Report(DiagnosticOperation.RecordingFinish, DiagnosticStage.Finalize, ex);
            if (stoppedType == CaptureType.Gif && _recording.Phase == RecordingPhase.Finalizing)
            {
                _recording.Apply(RecordingTrigger.Abandon);
            }

            if (ex is GifRecordingException)
            {
                ShowRecordingFailureNotification(AppText.Get("NoticeGIFNotSaved"), ex.Message);
            }
            else if (stoppedType is { } type)
            {
                ShowSaveFailureNotification(CaptureOutputDescription(type));
            }

            // A stop that fails leaves a recorder that is still recording as it is. One that is
            // not leaves no draft to wait for.
            if (!IsAnyRecordingActive())
            {
                AbandonStudioTake();
            }
            if (throwOnFailure)
            {
                throw new AutomationException(AutomationErrorCodes.Internal, $"Recording failed to stop: {ex.Message}");
            }
        }
        finally
        {
            SettleStoppedRecordingTake(stoppedType);
            if (stoppedType is { } type && !IsAnyRecordingActive())
            {
                AnnounceRecordingStopped(type);
            }

            HideProcessingIndicator();
            UpdateRecordingState();
            CloseRecordingRegionIndicatorIfNotRecording();
            HideRecordingIndicatorIfNotRecording();
            if (!IsAnyRecordingActive())
            {
                ReleaseDisplaySleepAssertion();
            }
            _activeRecordingSelection = null;
            _activeRecordingType = null;
            _activeRecordingWasPickerInitiated = false;
        }
    }

    private async Task PauseActiveRecordingAsync()
    {
        if (_cameraTake is not null)
        {
            await PauseCameraTakeAsync();
            return;
        }

        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();

        if (video.IsRecording)
        {
            if (video.IsPaused)
            {
                return;
            }

            await video.PauseAsync();
        }
        else if (gif.IsRecording)
        {
            if (gif.IsPaused)
            {
                return;
            }

            await gif.PauseAsync();
        }
        else
        {
            return;
        }

        _recording.Apply(RecordingTrigger.Pause);
        _recordingElapsedBeforePause += DateTime.UtcNow - _recordingStartedUtc;
        StopRecordingTimer();
        UpdateRecordingIndicatorTime();
        _recordingIndicator?.SetPaused(true);
        _teleprompter?.PauseScrolling();
    }

    private async Task ResumeActiveRecordingAsync()
    {
        if (_cameraTake is not null)
        {
            await ResumeCameraTakeAsync();
            return;
        }

        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();

        if (video.IsRecording)
        {
            if (!video.IsPaused)
            {
                return;
            }

            await video.ResumeAsync();
        }
        else if (gif.IsRecording)
        {
            if (!gif.IsPaused)
            {
                return;
            }

            await gif.ResumeAsync();
        }
        else
        {
            return;
        }

        _recording.Apply(RecordingTrigger.Resume);
        _recordingStartedUtc = DateTime.UtcNow;
        _recordingIndicator?.SetPaused(false);
        _teleprompter?.ResumeScrolling();
        StartRecordingTimer();
    }

    private async Task RestartActiveRecordingAsync(bool throwOnFailure = false)
    {
        if (_activeRecordingSelection is not { } selection || _activeRecordingType is not { } type)
        {
            return;
        }

        var wasStartedByAutomation = _activeRecordingWasStartedByAutomation || throwOnFailure;
        var restartOptions = _activeVideoRecordingOptions;
        if (type == CaptureType.Video && wasStartedByAutomation)
        {
            try
            {
                restartOptions = restartOptions.ResolveDevices(Services.GetRequiredService<ICaptureSettings>()) with
                    {
                        RecordStudioShortcuts = false,
                        ReportShortcutCaptureUnavailable = null,
                        ValidateDeviceAccess = EnsureAutomationDevicePermissions,
                    };
                EnsureAutomationDevicePermissions(restartOptions);
            }
            catch (Exception ex)
            {
                if (throwOnFailure)
                {
                    throw;
                }

                Debug.WriteLine($"Failed to authorize {type} restart: {ex}");
                ShowSaveFailureNotification(CaptureOutputDescription(type));
                return;
            }
        }

        if (!await DiscardActiveRecordingAsync(clearActiveSelection: false, throwOnFailure))
        {
            return;
        }

        try
        {
            _activeRecordingSelection = selection;
            _activeRecordingType = type;
            _activeRecordingWasStartedByAutomation = wasStartedByAutomation;
            ShowRecordingRegionIndicator(selection);
            ShowRecordingIndicator(type, selection, stopEnabled: false, startTimer: false);

            if (type == CaptureType.Video)
            {
                var settings = Services.GetRequiredService<ICaptureSettings>();
                AcquireDisplaySleepAssertionIfEnabled();
                // A restart records the same kind of video again.
                _activeVideoRecordingOptions = restartOptions;
                var video = Services.GetRequiredService<IVideoRecordingService>();
                await video.StartAsync(selection.Target, selection.Region, settings.VideoRecordingTimeLimitMinutes, _activeVideoRecordingOptions);
                MarkRecordingTakeStarted(video.IsRecording);
            }
            else
            {
                AcquireDisplaySleepAssertionIfEnabled();
                // A restart keeps the take's GIF duration.
                var gif = Services.GetRequiredService<IGifRecordingService>();
                await gif.StartAsync(selection.Target, selection.Region, _activeGifDuration);
                MarkRecordingTakeStarted(gif.IsRecording);
            }

            // Never throws: once the recorder runs, a restart can't fail.
            ActivateRecordingIndicatorForStartedCapture(type);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to restart {type} recording: {ex}");
            if (_recording.Phase is RecordingPhase.Starting or RecordingPhase.Countdown)
            {
                _recording.Apply(RecordingTrigger.Abandon);
            }
            if (ex is GifCapacityException)
            {
                ShowRecordingFailureNotification(AppText.Get("NoticeGIFRestartFailed"), ex.Message);
            }
            else
            {
                ShowSaveFailureNotification(CaptureOutputDescription(type));
            }
            AbandonStudioTake();
            HideRecordingIndicator();
            CloseRecordingRegionIndicator();
            _activeRecordingSelection = null;
            _activeRecordingType = null;
            _activeRecordingWasPickerInitiated = false;
            if (!IsAnyRecordingActive())
            {
                ReleaseDisplaySleepAssertion();
            }
            UpdateRecordingState();
            if (throwOnFailure)
            {
                throw;
            }
        }
    }

    private Task DiscardActiveRecordingAsync() => DiscardActiveRecordingAsync(clearActiveSelection: true);

    private async Task<bool> DiscardActiveRecordingAsync(bool clearActiveSelection, bool throwOnFailure = false)
    {
        if (_cameraTake is not null)
        {
            await FinishCameraTakeAsync(discard: true);
            return true;
        }

        // A discard owns the recorder through cancellation and UI teardown, just like Stop.
        var kind = _recording.Kind;
        if (!_recording.Apply(clearActiveSelection ? RecordingTrigger.Stop : RecordingTrigger.Restart))
        {
            if (throwOnFailure)
            {
                throw new AutomationException(AutomationErrorCodes.Busy, "The recording is not running.");
            }
            return false;
        }

        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();
        var cancelled = false;
        try
        {
            if (video.IsRecording)
            {
                await video.CancelAsync();
            }
            else if (gif.IsRecording)
            {
                await gif.CancelAsync();
            }
            else
            {
                CancelCaptureFlow();
            }
            if (video.IsRecording || gif.IsRecording)
            {
                throw new InvalidOperationException("The recorder is still running.");
            }
            cancelled = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to discard active recording: {ex}");
            if (throwOnFailure)
            {
                throw new AutomationException(AutomationErrorCodes.Internal, $"Could not discard the recording: {ex.Message}");
            }
            ShowMessageNotification(AppText.Get("TrayRetryDiscardFailed"));
            return false;
        }
        finally
        {
            var running = video.IsRecording || gif.IsRecording;
            if (!running)
            {
                HideProcessingIndicator();
                HideRecordingIndicator();
                CloseRecordingRegionIndicator();
                ReleaseDisplaySleepAssertion();
                if (clearActiveSelection || !cancelled)
                {
                    _activeRecordingSelection = null;
                    _activeRecordingType = null;
                    AbandonStudioTake();
                }
            }
            UpdateRecordingState();
            if (clearActiveSelection)
            {
                SettleStoppedRecordingTake(kind);
            }
            else if (!cancelled && !running)
            {
                _recording.Apply(RecordingTrigger.Abandon);
            }
            else if (running)
            {
                MarkRecordingTakeStarted(true);
                if (kind == CaptureType.Video ? video.IsPaused : gif.IsPaused)
                {
                    _recording.Apply(RecordingTrigger.Pause);
                }
            }
            if (running)
            {
                _recordingIndicator?.RestoreAfterFailedDiscard(_recording.Phase == RecordingPhase.Paused);
            }
        }
        return true;
    }

    private void ShowRecordingRegionIndicator(TargetSelection selection)
    {
        if (selection.Region is null)
        {
            return;
        }

        CloseRecordingRegionIndicator();
        var indicator = ShowRegionIndicator(selection)!;
        _recordingRegionIndicator = indicator;
        indicator.Closed += (_, _) =>
        {
            if (ReferenceEquals(_recordingRegionIndicator, indicator))
            {
                _recordingRegionIndicator = null;
            }
        };
    }

    private RegionIndicatorWindow? ShowRegionIndicator(TargetSelection selection)
    {
        if (selection.Region is not { } region)
        {
            return null;
        }

        var indicator = new RegionIndicatorWindow();
        indicator.Show(ToVirtualDesktopRegion(selection.Target, region));
        return indicator;
    }

    private void CloseRecordingRegionIndicatorIfNotRecording()
    {
        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();

        if (!video.IsRecording && !gif.IsRecording)
        {
            CloseRecordingRegionIndicator();
        }
    }

    private void CloseRecordingRegionIndicator()
    {
        var window = _recordingRegionIndicator;
        _recordingRegionIndicator = null;
        window?.ClosePanel();
    }

    private void CancelCaptureFlow()
    {
        _captureFlowCts?.Cancel();
    }

    private void ShowRecordingIndicator(CaptureType type, TargetSelection selection, bool stopEnabled = true, bool startTimer = true)
    {
        HideRecordingIndicator();

        var hotKeys = Services.GetRequiredService<IHotKeyService>();
        var window = new RecordingIndicatorWindow(hotKeys.StopRecordingDisplayString);
        window.StopRequested = () => _ = StopActiveRecordingAsync();
        window.PauseRequested = () => _ = PauseActiveRecordingAsync();
        window.ResumeRequested = () => _ = ResumeActiveRecordingAsync();
        window.RestartRequested = () => _ = RestartActiveRecordingAsync();
        window.DiscardRequested = () => _ = DiscardActiveRecordingAsync();
        window.MarkMomentRequested = MarkRecordingMoment;
        window.SystemAudioMuteChanged = muted =>
            Services.GetRequiredService<IVideoRecordingService>().SetSystemAudioMuted(muted);
        window.MicrophoneMuteChanged = muted =>
            Services.GetRequiredService<IVideoRecordingService>().SetMicrophoneMuted(muted);
        window.RememberedPosition = _draggedRecordingControls;
        window.PositionDragged = position => _draggedRecordingControls = position;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_recordingIndicator, window))
            {
                StopRecordingTimer();
                _recordingIndicator = null;
            }
        };

        _recordingIndicator = window;
        window.UpdateElapsed(TimeSpan.Zero);
        window.SetStopEnabled(stopEnabled);
        window.SetSegmentCue(type == CaptureType.Video ? _activeSegmentCue : null);

        var monitor = selection.Monitor ?? ResolveMonitorForTarget(selection.Target);
        PixelRect? region = null;
        if (selection.Region is { } selectedRegion)
        {
            region = ToVirtualDesktopRegion(selection.Target, selectedRegion);
        }
        window.ShowNear(monitor, region);

        if (startTimer)
        {
            _recordingStartedUtc = DateTime.UtcNow;
            _recordingElapsedBeforePause = TimeSpan.Zero;
            StartRecordingTimer();
        }
    }

    /// <summary>
    /// Brings up everything that follows a recorder's start. The recorder is already live, so this
    /// never throws: Stop and the clock come first, and a failing step is traced and skipped
    /// rather than failing a capture that is still recording.
    /// </summary>
    private void ActivateRecordingIndicatorForStartedCapture(CaptureType type)
    {
        // A recording can already have ended while StartAsync was awaited.
        if (_activeRecordingType != type)
        {
            RecordingActivation.Run([("recording state", UpdateRecordingState)], CaptureFlowTrace.Mark);
            return;
        }

        _timelineRecordingError = null;
        _timelineRecordingTake = null;
        _recordingStopAnnounced = false;
        _gifLimitWarningAnnounced = false;
        _recordingStartedUtc = DateTime.UtcNow;
        _recordingElapsedBeforePause = TimeSpan.Zero;
        RecordingActivation.Run(
        [
            ("stop", () => _recordingIndicator?.SetStopEnabled(true)),
            ("moments", () => ConfigureRecordingMoments(type)),
            ("clock", StartRecordingTimer),
            // Registers the recording hotkeys, including Stop.
            ("recording state", UpdateRecordingState),
            ("audio controls", () =>
            {
                var video = Services.GetRequiredService<IVideoRecordingService>();
                _recordingIndicator?.ConfigureAudioControls(
                    video.CanMuteSystemAudio,
                    video.IsSystemAudioMuted,
                    video.CanMuteMicrophone,
                    video.IsMicrophoneMuted);
            }),
            ("webcam preview", ShowWebcamPreviewForActiveRecording),
            ("teleprompter", () =>
            {
                if (_activeRecordingSelection is { } selection)
                {
                    var monitor = selection.Monitor ?? ResolveMonitorForTarget(selection.Target);
                    ShowTeleprompterIfNeeded(
                        type,
                        monitor,
                        Services.GetRequiredService<ICaptureSettings>());
                }
            }),
            ("announcement", () => AnnounceRecordingStarted(type)),
        ], CaptureFlowTrace.Mark);
    }

    /// <summary>Interactive Studio recordings and ordinary videos that open in the trimmer.</summary>
    private void ConfigureRecordingMoments(CaptureType type)
    {
        _recordingMoments.Clear();
        var offered = type == CaptureType.Video &&
            !_activeRecordingWasStartedByAutomation &&
            (_activeVideoRecordingOptions.RecordForStudio || Services.GetRequiredService<ICaptureSettings>().ShowTrimmer);
        // The panel is left out of the recording first; if that fails, no moment can be marked.
        _canMarkRecordingMoments = _recordingIndicator?.SetMarkMomentVisible(offered) ?? false;
        if (_canMarkRecordingMoments && _recordingIndicator is { } indicator)
        {
            // It is not in the picture, so pressing its buttons adds no click ring.
            Services.GetRequiredService<IVideoRecordingService>().IgnoreClicksOnWindow(indicator.Handle);
        }
    }

    /// <summary>
    /// Notes the playable recording time for the editor. Nothing is added to the picture or sound,
    /// and a mark before the first frame or while paused is ignored.
    /// </summary>
    private void MarkRecordingMoment()
    {
        if (!_canMarkRecordingMoments || _activeRecordingType != CaptureType.Video)
        {
            return;
        }

        var video = Services.GetRequiredService<IVideoRecordingService>();
        if (video.IsPaused)
        {
            Announce(AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.MostRecent,
                AppText.Get("TrayRetryMomentPaused"), "RecordingMoment");
            return;
        }

        var result = video.MarkRecordingMoment();
        if (result.Status != RecordingMomentMarkStatus.Marked || result.Time is not { } time)
        {
            var message = result.Status switch
            {
                RecordingMomentMarkStatus.Busy => AppText.Get("TrayRetryMomentBusy"),
                RecordingMomentMarkStatus.Paused => AppText.Get("TrayRetryMomentPaused"),
                RecordingMomentMarkStatus.AwaitingFrame => AppText.Get("TrayRetryMomentNoFrame"),
                _ => AppText.Get("TrayRetryMomentInactive"),
            };
            Announce(AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.MostRecent,
                message, "RecordingMoment");
            return;
        }

        _recordingMoments.Add(time.TotalSeconds);
        _recordingIndicator?.ShowMomentCount(_recordingMoments.Count);
        Announce(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent,
            AppText.Format("TrayRetryMomentMarked", _recordingMoments.Count, VideoTrimRange.FormatTime(time.TotalSeconds)), "RecordingMoment");
    }

    private double[] TakeRecordingMoments()
    {
        double[] moments = _canMarkRecordingMoments ? _recordingMoments.ToArray() : [];
        _recordingMoments.Clear();
        _canMarkRecordingMoments = false;
        return moments;
    }

    private void ShowWebcamPreviewForActiveRecording()
    {
        HideWebcamPreview();
        if (_activeRecordingType != CaptureType.Video ||
            _activeRecordingSelection is not { } selection)
        {
            return;
        }

        var settings = Services.GetRequiredService<ICaptureSettings>();
        var capture = Services.GetRequiredService<IWebcamCaptureService>();
        if (!(_activeVideoRecordingOptions.WebcamEnabled ?? settings.WebcamEnabled) || !capture.IsRunning)
        {
            return;
        }

        var video = Services.GetRequiredService<IVideoRecordingService>();
        var monitor = selection.Monitor ?? ResolveMonitorForTarget(selection.Target);
        PixelRect? region = selection.Region is { } selectedRegion
            ? ToVirtualDesktopRegion(selection.Target, selectedRegion)
            : null;
        var window = new WebcamPreviewWindow(
            capture,
            selection.Target,
            monitor,
            region,
            settings.WebcamCornerPosition,
            settings.WebcamSizePreset,
            settings.WebcamShape,
            settings.WebcamCornerRadius,
            corner => video.SetWebcamCorner(corner));
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_webcamPreview, window))
            {
                _webcamPreview = null;
            }
        };
        _webcamPreview = window;
        window.Show();
    }

    private void StartRecordingTimer()
    {
        StopRecordingTimer();
        // A GIF limit counts down, so it is refreshed often enough to read the last seconds.
        var interval = _activeRecordingType == CaptureType.Gif ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(1);
        _recordingClockRunning = true;
        _recordingClockTicked = false;
        // The panel refreshes itself from its own dispatcher for as long as it is up.
        _recordingClockOwner = _recordingIndicator;
        _recordingClockOwner?.StartClock(interval, OnRecordingClockTick);
        CaptureFlowTrace.Mark(_recordingClockOwner is null ? "recording clock started without a panel" : "recording clock started");
        try
        {
            UpdateRecordingIndicatorTime();
        }
        catch (Exception ex)
        {
            // The clock is already running; its next tick tries again.
            CaptureFlowTrace.Mark($"recording clock first update failed: {RecordingActivation.Describe(ex)}");
        }
    }

    private void OnRecordingClockTick()
    {
        if (!_recordingClockTicked)
        {
            _recordingClockTicked = true;
            CaptureFlowTrace.Mark("recording clock first tick");
        }

        UpdateRecordingIndicatorTime();
    }

    private void UpdateRecordingIndicatorTime()
    {
        var gif = Services.GetRequiredService<IGifRecordingService>();
        if (_activeRecordingType != CaptureType.Gif || gif.ActivePlan is not { } plan)
        {
            var running = _recordingClockRunning ? DateTime.UtcNow - _recordingStartedUtc : TimeSpan.Zero;
            _recordingIndicator?.UpdateElapsed(_recordingElapsedBeforePause + running);
            _recordingIndicator?.UpdateLimit(null);
            return;
        }

        // The GIF's own pause-aware clock, so the label matches when the take ends.
        var elapsed = gif.Elapsed;
        var remaining = plan.Limit - elapsed;
        _recordingIndicator?.UpdateElapsed(elapsed);
        _recordingIndicator?.UpdateLimit(GifRemainingLabel(elapsed, plan));
        if (!_gifLimitWarningAnnounced && plan.LimitSeconds > 3 && remaining <= TimeSpan.FromSeconds(3) && remaining > TimeSpan.Zero)
        {
            _gifLimitWarningAnnounced = true;
            Announce(
                AutomationNotificationKind.Other,
                AutomationNotificationProcessing.MostRecent,
                plan.IsPreset ? AppText.Get("TrayRetryGifWarning") : AppText.Get("TrayRetryGifLimitWarning"),
                "GifRecordingLimitWarning");
        }
    }

    private static string GifRemainingLabel(TimeSpan elapsed, GifTakePlan plan)
    {
        // Match GifTakeText.RemainingLabelForElapsed: tick with the elapsed clock, not the fractional deadline.
        var seconds = Math.Floor(plan.LimitSeconds) - Math.Max(0, elapsed.Ticks / TimeSpan.TicksPerSecond);
        var text = seconds <= 0 && elapsed < plan.Limit
            ? AppText.Get("DeviceSetupSubsecond")
            : AppText.Format("DeviceSetupSeconds", Math.Max(0, seconds));
        return plan.IsPreset ? AppText.Format("TrayRetryGifLeft", text) : AppText.Format("TrayRetryGifToLimit", text);
    }

    private void HideRecordingIndicatorIfNotRecording()
    {
        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();

        if (!video.IsRecording && !gif.IsRecording && !s_cameraTakeActive)
        {
            HideRecordingIndicator();
        }
    }

    private void ShowTeleprompterIfNeeded(CaptureType type, MonitorInfo? monitor, ICaptureSettings settings)
    {
        HideTeleprompter();

        // Video recordings only: the teleprompter never appears for GIFs or screenshots. A plan
        // segment's script shows even when the teleprompter setting is off; otherwise the saved
        // transcript shows only when that setting is on.
        var transcript = RecordingTeleprompter.Resolve(
            _activeVideoRecordingOptions.TeleprompterScript,
            settings.TeleprompterEnabled,
            settings.TeleprompterTranscript);
        if (type != CaptureType.Video || transcript is null)
        {
            return;
        }

        ShowTeleprompter(transcript, monitor, settings);
    }

    private void ShowTeleprompter(
        string transcript,
        MonitorInfo? monitor,
        ICaptureSettings settings,
        bool startPaused = false)
    {
        HideTeleprompter();

        var monitorService = Services.GetRequiredService<IMonitorService>();
        var window = new TeleprompterWindow(settings, monitorService, monitor, transcript);
        if (startPaused)
        {
            window.PauseScrolling();
        }
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_teleprompter, window))
            {
                _teleprompter = null;
            }
        };
        if (!window.TryShow())
        {
            ShowTeleprompterFailureNotification();
            return;
        }

        _teleprompter = window;
    }

    private void HideTeleprompter()
    {
        var window = _teleprompter;
        _teleprompter = null;
        window?.ClosePanel();
    }

    private void HideRecordingIndicator(bool preserveTeleprompter = false)
    {
        StopRecordingTimer();
        HideWebcamPreview();
        if (!preserveTeleprompter)
        {
            HideTeleprompter();
        }

        var window = _recordingIndicator;
        _recordingIndicator = null;
        window?.ClosePanel();
    }

    private void AcquireDisplaySleepAssertionIfEnabled()
    {
        if (!Services.GetRequiredService<ICaptureSettings>().KeepDisplayAwakeWhileRecording)
        {
            return;
        }

        try
        {
            Services.GetRequiredService<IDisplaySleepAssertion>().Acquire();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to acquire display sleep assertion: {ex}");
        }
    }

    private static void ReleaseDisplaySleepAssertion()
    {
        try
        {
            Services.GetRequiredService<IDisplaySleepAssertion>().Release();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to release display sleep assertion: {ex}");
        }
    }

    private void HideWebcamPreview()
    {
        var window = _webcamPreview;
        _webcamPreview = null;
        window?.ClosePanel();
    }

    private void ShowProcessingIndicator(CaptureType type, TargetSelection? selection = null, string? title = null)
    {
        HideProcessingIndicator();

        ProcessingIndicatorWindow window;
        try
        {
            window = new ProcessingIndicatorWindow(type, title);
        }
        catch (CaptureVisibilityException ex)
        {
            Debug.WriteLine($"Processing indicator capture visibility failed: {ex}");
            ShowMessageNotification(AppText.Get("TrayRetryProcessingHidden"));
            return;
        }

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_processingIndicator, window))
            {
                _processingIndicator = null;
            }
        };

        _processingIndicator = window;
        var monitor = selection is { } current ? current.Monitor ?? ResolveMonitorForTarget(current.Target) : null;
        PixelRect? region = null;
        if (selection is { Region: { } selectedRegion, Target: { } selectedTarget })
        {
            region = ToVirtualDesktopRegion(selectedTarget, selectedRegion);
        }
        window.ShowNear(monitor, region);
    }

    private void HideProcessingIndicator()
    {
        var window = _processingIndicator;
        _processingIndicator = null;
        if (window is null)
        {
            return;
        }

        // A panel that says why a GIF ended stays readable even when finishing was quick.
        var hold = window.RemainingHold;
        if (hold <= TimeSpan.Zero || _dispatcher is not { } dispatcher || _isExiting)
        {
            window.ClosePanel();
            return;
        }

        var timer = dispatcher.CreateTimer();
        timer.Interval = hold;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            window.ClosePanel();
        };
        timer.Start();
    }

    private void StopRecordingTimer()
    {
        if (!_recordingClockRunning)
        {
            return;
        }

        _recordingClockRunning = false;
        _recordingClockOwner?.StopClock();
        _recordingClockOwner = null;
    }

    private async Task FinalizeClipAsync(string path, CaptureType type, string? detail = null, bool preserveClipboard = false)
    {
        if (!preserveClipboard) await CopyToClipboardAsync(path, type);
        var settings = Services.GetRequiredService<ICaptureSettings>();
        if (settings.ShowInExplorer)
        {
            RevealInExplorer(path);
        }
        ShowSaveNotification(path, detail);
    }

    // A selection is an independent GIF document, not the video trimmer's terminal action.
    // On false the caller still owns the source. On success the GIF editor releases it.
    internal static bool OpenGifSelection(GifEditorSource source) => OpenGifSelection(source, out _);

    internal static bool OpenGifSelection(GifEditorSource source,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out GifTrimmerWindow? editor)
    {
        editor = null;
        if (!source.IsVideo || Current is not App app || app._isExiting) return false;
        editor = new GifTrimmerWindow(source);
        app.ShowGifEditor(editor, async result =>
        {
            if (result is null || app._isExiting) return;
            await app.FinalizeClipAsync(result, CaptureType.Gif);
            Services.GetRequiredService<IRecentCaptureService>().Record(result, CaptureType.Gif);
        });
        return true;
    }

    internal ScreenshotEditorWindow? OpenFrameAnnotation(ScreenshotTemporaryFileLease image, Action closed,
        string frameName = "Video frame")
    {
        if (_isExiting) return null;
        var lease = image.Retain();
        var editor = OpenScreenshotEditorCore(
            () => new ScreenshotEditorWindow(lease.Path, lease) { IsVideoFrame = true, FrameName = frameName },
            fallbackPath: null, reopenPickerAfterClose: false, onClosed: _ => closed());
        if (editor is null) lease.Dispose();
        return editor;
    }

    /// <summary>
    /// Opens a still from another editor in the screenshot editor, and ends when that editor
    /// closes, with whether it could show the still.
    /// </summary>
    internal async Task<bool> AnnotateFrameAsync(ScreenshotTemporaryFileLease image, string frameName,
        Action<ScreenshotEditorWindow> opened)
    {
        var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var editor = OpenFrameAnnotation(image, () => dismissed.TrySetResult(), frameName)
            ?? throw new InvalidOperationException(AppText.Get("TrayRetryFrameEditorFailed"));
        opened(editor);
        await dismissed.Task;
        await editor.DrainFrameReadsAsync();
        return !editor.HasImageLoadFailure;
    }

    private void ShowGifEditor(GifTrimmerWindow window, Func<string?, Task> complete, Action? afterClose = null)
    {
        var finalization = Task.CompletedTask;
        _gifEditors.Add(window);
        window.Completed += (_, result) => finalization = complete(result);
        window.Closed += async (_, _) =>
        {
            _gifEditors.Remove(window);
            try
            {
                await finalization;
            }
            catch (Exception ex)
            {
                CrashDiagnostics.Log("GifEditorFinalization", ex, handled: true);
                ShowMessageNotification(AppText.Format("NoticeGIFSaveActionsFailed", ex.Message));
            }
            if (!window.IsVideoSelection) EditorWindowClosed(afterClose);
        };
        if (!window.IsVideoSelection)
        {
            ActivateWindowToForeground(window);
            return;
        }
        try
        {
            window.Activate();
            BringWindowToForeground(window);
        }
        catch
        {
            _gifEditors.Remove(window);
            window.Close();
            throw;
        }
    }

    private void OpenTrimmer(
        string path,
        CaptureType type,
        bool isRecentCapture = false,
        bool pickerInitiated = false,
        IReadOnlyList<double>? recordingMoments = null)
    {
        if (type == CaptureType.Gif)
        {
            var gifTrimmer = new GifTrimmerWindow(path);
            ShowGifEditor(gifTrimmer,
                result => OnTrimmerCompleted(path, result, isRecentCapture,
                    preserveClipboard: result is null && gifTrimmer.HasCopiedFrame),
                isRecentCapture ? null : () => ReopenPickerAfterCaptureIfNeeded(type, pickerInitiated));
            return;
        }

        if (isRecentCapture && _videoTrimmers.FirstOrDefault(t => t.IsEditingVideo(path)) is { } owner)
        {
            owner.Activate();
            return;
        }

        // A trimmer that is saving or owns another editor cannot close. Leave it open as its own
        // window; it finalizes its own source when it closes.
        if (_trimmerWindow is { IsCommitting: false } previous)
        {
            _replacedTrimmerWindows.Add(previous);
            previous.CloseWithoutCompletion();
        }
        var finalizationTask = Task.CompletedTask;

        var videoTrimmer = new VideoTrimmerWindow(path, recordingMoments);
        _videoTrimmers.Add(videoTrimmer);
        videoTrimmer.Completed += (sender, result) =>
            finalizationTask = OnTrimmerCompleted(path, result, isRecentCapture);
        videoTrimmer.ContinuedInStudio += (_, editor) =>
        {
            // No movie was saved. This editor, not the trimmer, now owns the picker return.
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            editor.Closed += (_, _) => closed.TrySetResult();
            finalizationTask = closed.Task;
        };
        _trimmerWindow = videoTrimmer;

        var openedWindow = _trimmerWindow;
        openedWindow.Closed += async (_, _) =>
        {
            _videoTrimmers.Remove(videoTrimmer);
            var wasReplaced = _replacedTrimmerWindows.Remove(openedWindow);
            if (ReferenceEquals(_trimmerWindow, openedWindow))
            {
                _trimmerWindow = null;
            }

            if (!wasReplaced)
            {
                try
                {
                    await finalizationTask;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Trimmer finalization failed: {ex}");
                    CrashDiagnostics.Log("TrimmerFinalization", ex, handled: true);
                    ShowMessageNotification(AppText.Get("NoticeEditorSaveActionsFailed"));
                }

                EditorWindowClosed(() =>
                {
                    if (!isRecentCapture)
                    {
                        ReopenPickerAfterCaptureIfNeeded(type, pickerInitiated);
                    }
                });
            }
        };
        ActivateWindowToForeground(_trimmerWindow);
    }

    /// <summary>
    /// Finalizes one trimmer's result. <paramref name="sourcePath"/> is that trimmer's own source;
    /// a deleted source raises Discarded instead, so nothing is finalized for it.
    /// </summary>
    private Task OnTrimmerCompleted(
        string sourcePath,
        string? trimmedPath,
        bool isRecentCapture,
        bool preserveClipboard = false)
    {
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (_dispatcher?.TryEnqueue(async () =>
        {
            try
            {
                var path = TrimmerFollowUp.PathToFinalize(sourcePath, trimmedPath, isRecentCapture);
                if (!_isExiting && path is not null)
                {
                    var type = Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase)
                        ? CaptureType.Gif
                        : CaptureType.Video;
                    // A video trimmer result is always a new copy; its original is never changed.
                    var detail = type == CaptureType.Video && !string.IsNullOrEmpty(trimmedPath)
                        ? AppText.Get("NoticeOriginalKept")
                        : null;
                    await FinalizeClipAsync(path, type, detail, preserveClipboard);
                    if (!string.IsNullOrEmpty(trimmedPath))
                    {
                        Services.GetRequiredService<IRecentCaptureService>().Record(path, type);
                    }
                }
                completion.TrySetResult();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }) != true)
        {
            completion.TrySetResult();
        }

        return completion.Task;
    }

    private void UpdateRecordingState()
    {
        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();
        var hotKeys = Services.GetRequiredService<IHotKeyService>();
        var isRecording = video.IsRecording || gif.IsRecording || s_cameraTakeActive;
        if (_hotKeysRegisteredForRecording != isRecording)
        {
            var result = RegisterGlobalHotKeys();
            if (!result.IsSuccess)
            {
                ShowMessageNotification(AppText.Format("TrayRetryStopShortcutFailed",
                    GlobalHotKeyFailureFormatter.FormatApply(result.Failures)));
            }
        }

        var stopShortcut = _hotKeyRegistrationResult.BlockingFailuresFor(HotKeyAction.StopRecording).Count == 0
            ? hotKeys.StopRecordingDisplayString
            : string.Empty;
        _recordingIndicator?.UpdateStopHint(stopShortcut);

        if (_taskbarIcon is { } icon)
        {
            string tooltip = video.IsRecording ? AppText.Format("MenuRecordingVideo", BuildFlavor.DisplayName)
                : gif.IsRecording ? AppText.Format("MenuRecordingGif", BuildFlavor.DisplayName)
                : s_cameraTakeActive ? AppText.Format("MenuRecordingCamera", BuildFlavor.DisplayName) : BuildFlavor.DisplayName;
            try
            {
                icon.ToolTipText = TrayToolTipWithAgentState(tooltip);
            }
            catch (Exception ex)
            {
                // H.NotifyIcon throws InvalidOperationException when the shell refuses the change
                // (Shell_NotifyIcon fails, as it can while Explorer is busy or the icon is gone).
                // The tooltip is cosmetic; the tiles below must still update.
                Debug.WriteLine($"Tray tooltip update failed: {ex}");
                CaptureFlowTrace.Mark($"tray tooltip update failed: {RecordingActivation.Describe(ex)}");
            }
        }

        if (_videoTile is not null)
        {
            var recording = video.IsRecording;
            _videoTile.Label.Text = recording ? AppText.Get("MenuStop") : AppText.Get("MenuVideo");
            _videoTile.Icon.Glyph = recording ? GlyphStop : GlyphVideo;
            var binding = hotKeys.GetBinding(HotKeyAction.RecordVideo);
            var accel = recording ? stopShortcut : binding.IsUnbound ? string.Empty : binding.DisplayString;
            var label = recording ? AppText.Get("MenuStopTake") : AppText.Get("MenuRecordVideo");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_videoTile.Button, label);
            ToolTipService.SetToolTip(_videoTile.Button, TrayShortcut(label, accel));
            _videoTile.Button.IsEnabled = !gif.IsRecording && !s_cameraTakeActive;
        }

        if (_gifTile is not null)
        {
            var recording = gif.IsRecording;
            _gifTile.Label.Text = recording ? AppText.Get("MenuStop") : AppText.Get("MenuGif");
            _gifTile.Icon.Glyph = recording ? GlyphStop : GlyphGif;
            var binding = hotKeys.GetBinding(HotKeyAction.RecordGif);
            var accel = recording ? stopShortcut : binding.IsUnbound ? string.Empty : binding.DisplayString;
            var label = recording ? AppText.Get("MenuStopTake") : AppText.Get("MenuRecordGif");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_gifTile.Button, label);
            ToolTipService.SetToolTip(_gifTile.Button, TrayShortcut(label, accel));
            _gifTile.Button.IsEnabled = !video.IsRecording && !s_cameraTakeActive;
        }

        // The Studio tile only starts a recording. While one runs, of either kind, it is
        // greyed: a Studio recording is a video recording, and the Video tile says Stop for it.
        if (_studioTile is not null)
        {
            _studioTile.Button.IsEnabled = !video.IsRecording && !gif.IsRecording && !s_cameraTakeActive;
            var binding = hotKeys.GetBinding(HotKeyAction.StudioRecording);
            ToolTipService.SetToolTip(_studioTile.Button, TrayShortcut(
                AppText.Get("MenuStudioTip"), binding.IsUnbound ? null : binding.DisplayString));
        }
    }

    // A later toast can retry if registration failed during startup.
    private static void EnsureNotificationsRegistered()
    {
        if (_notificationsRegistered)
        {
            return;
        }

        lock (NotificationRegistrationGate)
        {
            if (_notificationsRegistered)
            {
                return;
            }

            try
            {
                // A click on a toast is told only to a handler that was there before Register.
                AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
                AppNotificationManager.Default.Register();
                _notificationsRegistered = true;
            }
            catch (Exception ex)
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
                Debug.WriteLine($"Notification registration failed: {ex}");
            }
        }
    }

    // Comes on a worker thread. Read the arguments here and run UI actions on the dispatcher.
    private static void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        if (Current is not App app || !args.Arguments.TryGetValue(NotificationActionArgument, out var action))
            return;

        if (action == OpenStudioProjectAction
            && args.Arguments.TryGetValue(NotificationProjectArgument, out var projectId)
            && !string.IsNullOrEmpty(projectId))
        {
            app._dispatcher?.TryEnqueue(() => app.OpenStudioWindow(projectId));
        }
        else if (args.Arguments.TryGetValue(SavedClipNotifications.IdArgument, out var id))
        {
            app._dispatcher?.TryEnqueue(() => _ = app.InvokeSavedClipActionAsync(action, id));
        }
    }

    private async Task InvokeSavedClipActionAsync(string action, string id)
    {
        if (_isExiting) return;
        try
        {
            _savedClipDialogs ??= new SavedClipDialogs(Services.GetRequiredService<ICaptureSettings>(), SavedClips);
            await SavedClips.InvokeAsync(action, id, ClipboardService.CopySavedClipAsync,
                _savedClipDialogs.SaveAsAsync, _savedClipDialogs.Share);
        }
        catch (OperationCanceledException) { }
        catch (FileNotFoundException)
        {
            ShowMessageNotification(AppText.Get("NoticeClipUnavailable"));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Saved clip action failed: {ex}");
            ShowMessageNotification(action switch
            {
                SavedClipNotifications.Copy => AppText.Get("NoticeCopyClipFailed"),
                SavedClipNotifications.SaveAs => AppText.Get("NoticeChooseAnotherFile"),
                _ => AppText.Get("NoticeShareClipFailed"),
            });
        }
    }

    /// <summary>Shows a toast about a Studio project, which opens its editor when it is clicked.</summary>
    private static void ShowStudioProjectNotification(StudioProjectNotificationEventArgs e)
    {
        try
        {
            EnsureNotificationsRegistered();
            var notification = new AppNotificationBuilder()
                .AddArgument(NotificationActionArgument, OpenStudioProjectAction)
                .AddArgument(NotificationProjectArgument, e.ProjectId)
                .AddText(e.Title)
                .AddText(e.Message)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show Studio notification '{e.Title}': {ex}");
        }
    }

    private async Task CopyToClipboardAsync(string path, CaptureType type)
    {
        try
        {
            var settings = Services.GetRequiredService<ICaptureSettings>();
            if (!settings.ShouldCopyToClipboard(type))
            {
                return;
            }

            await ClipboardService.CopySavedClipAsync(path, type);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Clipboard copy failed: {ex}");
            ShowClipboardFailureNotification(Path.GetFileName(path));
        }
    }

    private void ShowSaveToast(string path)
    {
        ShowSaveNotification(path);
    }

    /// <summary>Shows a one-line toast whether or not save notifications are turned on.</summary>
    internal static void ShowMessageNotification(string message)
    {
        try
        {
            EnsureNotificationsRegistered();
            AppNotificationManager.Default.Show(
                new AppNotificationBuilder().AddText(message).BuildNotification());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show notification '{message}': {ex}");
        }
    }

    /// <summary>
    /// Shows a "Saved to Tiny Clips" toast for a freshly written file (honoring the user's
    /// notification preference). Safe to call from any window (e.g. the trimmers' frame export).
    /// </summary>
    internal static void ShowSaveNotification(string path, string? detail = null)
    {
        AnnounceCaptureSaved(path);

        try
        {
            var settings = Services.GetRequiredService<ICaptureSettings>();
            if (!settings.ShowSaveNotifications)
            {
                SavedClips.Retire(path);
                return;
            }

            EnsureNotificationsRegistered();
            AppNotificationManager.Default.Show(SavedClips.Build(path, detail));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show save notification: {ex}");
        }
    }

    internal static void ShowClipboardFailureNotification(string fileName)
    {
        try
        {
            EnsureNotificationsRegistered();
            var notification = new AppNotificationBuilder()
                .AddText(AppText.Get("NoticeClipboardFailed"))
                .AddText(fileName)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show clipboard failure notification: {ex}");
        }
    }

    internal static void ShowImageLoadFailureNotification(string fileName)
    {
        try
        {
            EnsureNotificationsRegistered();
            var notification = new AppNotificationBuilder()
                .AddText(AppText.Get("NoticeImageOpenFailed"))
                .AddText(AppText.Format("NoticeImageOpenFailedDetails", fileName))
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show image load failure notification: {ex}");
        }
    }

    private static void ShowUpdateCheckNotification(string title, string details)
    {
        try
        {
            EnsureNotificationsRegistered();
            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(details)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show update notification: {ex}");
        }
    }

    /// <summary>
    /// Shows a "Couldn't save" toast when a file write (e.g. the screenshot editor's Save /
    /// Save a copy) fails. Mirrors <see cref="ShowClipboardFailureNotification"/> so save
    /// failures surface to the user the same way copy failures already do.
    /// </summary>
    internal static void ShowSaveFailureNotification(string fileName)
    {
        AnnounceSaveFailure(fileName);

        try
        {
            EnsureNotificationsRegistered();
            var notification = new AppNotificationBuilder()
                .AddText(AppText.Get("NoticeFileSaveFailed"))
                .AddText(fileName)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to show save failure notification: {ex}");
        }
    }

    private void AnnounceRecordingStarted(CaptureType type)
    {
        var message = type switch
        {
            CaptureType.Gif when Services.GetRequiredService<IGifRecordingService>().ActivePlan is { } plan =>
                GifRecordingStartedMessage(plan),
            CaptureType.Gif => AppText.Get("TrayRetryGifStarted"),
            CaptureType.Video => AppText.Get("TrayRetryVideoStarted"),
            _ => AppText.Get("TrayRetryScreenshotStarted"),
        };
        Announce(
            AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent,
            message,
            $"{CaptureTypeName(type)}RecordingStarted");
    }

    private static string GifRecordingStartedMessage(GifTakePlan plan)
    {
        var seconds = plan.LimitSeconds is > 0 and < 1
            ? AppText.Get("TrayRetrySubsecondSpoken")
            : AppText.Count("DeviceSetupSecondsSpoken", Math.Floor(Math.Max(0, plan.LimitSeconds)));
        return plan.IsPreset
            ? AppText.Format("TrayRetryGifPresetStarted", seconds)
            : AppText.Format("TrayRetryGifManualStarted", seconds);
    }

    private void AnnounceRecordingStopped(CaptureType type)
    {
        if (_recordingStopAnnounced)
        {
            return;
        }

        _recordingStopAnnounced = true;
        Announce(
            AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.MostRecent,
            type switch
            {
                CaptureType.Gif => AppText.Get("NoticeGIFStopped"),
                CaptureType.Video => AppText.Get("NoticeVideoStopped"),
                _ => AppText.Get("NoticeScreenshotStopped"),
            },
            $"{CaptureTypeName(type)}RecordingStopped");
    }

    private static void AnnounceCaptureSaved(string path)
    {
        var type = Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase)
            ? CaptureType.Gif
            : Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase)
                ? CaptureType.Video
                : CaptureType.Screenshot;
        var fileName = Path.GetFileName(path);
        var message = (type, string.IsNullOrWhiteSpace(fileName)) switch
        {
            (CaptureType.Gif, true) => AppText.Get("NoticeGIFSavedAnnouncement"),
            (CaptureType.Video, true) => AppText.Get("NoticeVideoSavedAnnouncement"),
            (_, true) => AppText.Get("NoticeScreenshotSavedAnnouncement"),
            (CaptureType.Gif, _) => AppText.Format("NoticeGIFSavedFile", fileName),
            (CaptureType.Video, _) => AppText.Format("NoticeVideoSavedFile", fileName),
            _ => AppText.Format("NoticeScreenshotSavedFile", fileName),
        };

        if (Application.Current is App app)
        {
            app.Announce(
                AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.MostRecent,
                message,
                $"{CaptureTypeName(type)}Saved");
        }
    }

    private static void AnnounceSaveFailure(string fileName)
    {
        var message = string.IsNullOrWhiteSpace(fileName)
            ? AppText.Get("NoticeFileSaveFailureAnnouncement")
            : AppText.Format("NoticeNamedSaveFailureAnnouncement", fileName);

        if (Application.Current is App app)
        {
            app.Announce(
                AutomationNotificationKind.ActionAborted,
                AutomationNotificationProcessing.ImportantMostRecent,
                message,
                "CaptureSaveFailed");
        }
    }

    private void Announce(
        AutomationNotificationKind kind,
        AutomationNotificationProcessing processing,
        string message,
        string activityId)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null)
        {
            Debug.WriteLine($"Automation announcement dispatcher unavailable: {message}");
            return;
        }

        if (dispatcher.HasThreadAccess)
        {
            AnnounceOnUiThread(kind, processing, message, activityId);
            return;
        }

        if (!dispatcher.TryEnqueue(() => AnnounceOnUiThread(kind, processing, message, activityId)))
        {
            Debug.WriteLine($"Automation announcement dispatch failed: {message}");
        }
    }

    private void AnnounceOnUiThread(
        AutomationNotificationKind kind,
        AutomationNotificationProcessing processing,
        string message,
        string activityId)
    {
        var announcer = GetOrCreateAutomationNotificationAnnouncer();
        if (announcer is null)
        {
            Debug.WriteLine($"Automation announcement unavailable: {message}");
            return;
        }

        try
        {
            announcer.Announce(kind, processing, message, activityId);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Automation announcement failed: {ex}");
        }
    }

    private static string CaptureTypeName(CaptureType type) => type switch
    {
        CaptureType.Gif => "GIF",
        CaptureType.Video => "Video",
        _ => "Screenshot",
    };

    private static string CaptureOutputDescription(CaptureType type) => type switch
    {
        CaptureType.Gif => AppText.Get("NoticeGIFCapture"),
        CaptureType.Video => AppText.Get("NoticeVideoCapture"),
        _ => AppText.Get("NoticeScreenshotCapture"),
    };

    private GlobalHotKeyRegistrationResult RegisterGlobalHotKeys()
    {
        if (_dispatcher is null)
        {
            return GlobalHotKeyRegistrationResult.Failed(
                new GlobalHotKeyRegistrationFailure(
                    null,
                    "TinyClips hotkey service",
                    0,
                    AppText.Get("TrayRetryDispatcherUnavailable")));
        }

        // Allow re-registration after the user edits a shortcut: tear down the old manager first.
        _hotKeyManager?.Dispose();
        _hotKeyManager = null;
        var isRecording = IsAnyRecordingActive();
        _hotKeysRegisteredForRecording = isRecording;
        try
        {
            var hotKeys = Services.GetRequiredService<IHotKeyService>();
            var manager = new GlobalHotKeyManager(_dispatcher);

            foreach (var (action, binding) in hotKeys.GetActiveBindings(isRecording))
            {
                Action callback = action switch
                {
                    HotKeyAction.Screenshot => () => _ = CaptureScreenshotAsync(),
                    HotKeyAction.ScreenshotRegion => () => _ = CaptureScreenshotRegionAsync(),
                    HotKeyAction.ScreenshotWindow => () => _ = CaptureScreenshotWindowAsync(),
                    HotKeyAction.ScreenshotScreen => () => _ = CaptureScreenshotScreenAsync(),
                    HotKeyAction.RecordVideo => () => _ = ToggleVideoAsync(VideoRecordingCommand.RecordVideoHotKey),
                    HotKeyAction.StudioRecording => () => _ = StartStudioRecordingAsync(),
                    HotKeyAction.RecordGif => () => _ = ToggleGifAsync(),
                    HotKeyAction.RecognizeText => () => _ = RecognizeTextAsync(),
                    HotKeyAction.PickScreenColor => () => _ = RunPrecisionToolAsync(PrecisionTool.Color),
                    HotKeyAction.StopRecording => () =>
                    {
                        if (IsAnyRecordingActive())
                        {
                            _ = StopActiveRecordingAsync();
                        }
                    },
                    _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
                };
                manager.Add(
                    action,
                    $"{HotKeyEditOperation.ActionName(action)} ({binding.DisplayString})",
                    binding.ModifiersValue,
                    binding.VirtualKey,
                    callback);
            }

            var result = manager.Start();
            _hotKeyRegistrationResult = result;
            if (!result.IsSuccess)
            {
                foreach (var failure in result.Failures)
                {
                    Debug.WriteLine(
                        $"Global hotkey registration failed for {failure.Name}: " +
                        $"{failure.Message} Win32 error {failure.NativeErrorCode}.");
                }

                // Keep any other shortcuts that Windows accepted active. A Settings rollback
                // will dispose this manager before restoring the previous complete set.
                _hotKeyManager = manager;
                return result;
            }

            _hotKeyManager = manager;
            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Global hotkey registration failed: {ex}");
            _hotKeyRegistrationResult = GlobalHotKeyRegistrationResult.Failed(
                new GlobalHotKeyRegistrationFailure(
                    null,
                    "TinyClips hotkey service",
                    ex.HResult,
                    ex.Message));
            return _hotKeyRegistrationResult;
        }
    }

    /// <summary>Re-registers the global hotkeys after the user edits a shortcut in Settings.</summary>
    internal GlobalHotKeyRegistrationResult ReapplyGlobalHotKeys()
    {
        if (_dispatcher is null || !_dispatcher.HasThreadAccess)
        {
            return GlobalHotKeyRegistrationResult.Failed(
                new GlobalHotKeyRegistrationFailure(
                    null,
                    "TinyClips hotkey service",
                    0,
                    AppText.Get("TrayRetryHotkeyThread")));
        }

        var result = RegisterGlobalHotKeys();
        var hotKeys = Services.GetRequiredService<IHotKeyService>();
        if (_screenshotTile is { } screenshot)
        {
            ToolTipService.SetToolTip(screenshot.Button, TrayShortcut(
                AppText.Get("MenuScreenshot"), hotKeys.GetBinding(HotKeyAction.Screenshot).DisplayString));
        }

        if (_trayTextButton is { } textButton)
        {
            var label = TrayShortcut(AppText.Get("MenuRecognizeText"), hotKeys.GetBinding(HotKeyAction.RecognizeText).DisplayString);
            ToolTipService.SetToolTip(textButton, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(textButton, label);
        }

        UpdateRecordingState();
        return result;
    }

    private static void RevealInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to reveal file in Explorer: {ex}");
        }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"OpenFolder failed: {ex}");
        }
    }

    private void OpenRecentCapture(RecentCapture capture)
    {
        if (!File.Exists(capture.Path))
        {
            Services.GetRequiredService<IRecentCaptureService>().Remove(capture.Path);
            return;
        }

        if (capture.Type == CaptureType.Screenshot)
        {
            OpenScreenshotEditor(capture.Path, reopenPickerAfterClose: false);
        }
        else if (capture.Type == CaptureType.Video && TryOpenStudioProjectForVideo(capture.Path))
        {
            // A video exported from Studio reopens its project, which is still editable.
        }
        else
        {
            OpenTrimmer(capture.Path, capture.Type, isRecentCapture: true);
        }
    }

    /// <summary>
    /// Opens the Studio project a video was exported from. Returns false when the video did not
    /// come from a project that is still stored.
    /// </summary>
    private bool TryOpenStudioProjectForVideo(string path)
    {
        try
        {
            var projectId = Services.GetRequiredService<IStudioProjectStore>().FindProjectIdByExportPath(path);
            return projectId is not null && OpenStudioWindow(projectId) is not null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio project lookup failed for {path}: {ex}");
            return false;
        }
    }

    private void OpenSettingsWindow() => OpenSettingsWindow(section: null);

    internal void OpenSettingsWindow(SettingsSectionKind? section, bool focusStyles = false, Guid? styleId = null, bool studioStyles = false)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow();
            _settingsWindow.ViewModel.TeleprompterDisplayChanged += () => _teleprompter?.ApplyDisplaySettings();
            _settingsWindow.ViewModel.ClipsLibrarySettingsChanged += () => _clipsManagerWindow?.ReloadSettings();
            _settingsWindow.ViewModel.ScreenshotPreviewChanged += () =>
            {
                if (Services.GetRequiredService<ICaptureSettings>().ScreenshotPreviewMode == ScreenshotPreviewMode.Never)
                    DismissScreenshotPreviews();
            };
            _settingsWindow.ViewModel.ThemeChanged += ApplyTrayTheme;
            _settingsWindow.Closed += (sender, _) =>
            {
                if (sender is SettingsWindow closed)
                {
                    closed.ViewModel.ThemeChanged -= ApplyTrayTheme;
                }

                _settingsWindow = null;
            };
        }

        if (_settingsWindow.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
            { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();

        if (section is { } kind)
        {
            _settingsWindow.NavigateTo(kind, focusStyles, styleId, studioStyles);
        }

        ActivateWindowToForeground(_settingsWindow);
    }

    private void OpenGuideWindow()
    {
        if (_guideWindow is null)
        {
            _guideWindow = new GuideWindow();
            _guideWindow.Closed += (_, _) => _guideWindow = null;
        }

        ActivateWindowToForeground(_guideWindow);
    }

    private void OpenClipsManagerWindow()
    {
        if (_clipsManagerWindow is null)
        {
            _clipsManagerWindow = new ClipsLibraryWindow();
            _clipsManagerWindow.Closed += (_, _) => _clipsManagerWindow = null;
        }

        ActivateWindowToForeground(_clipsManagerWindow);
    }

    /// <summary>Opens the Clips Library at its Studio projects, searched to one project such as a recorded take.</summary>
    internal void ShowStudioProjectInLibrary(string projectId, string name)
    {
        OpenClipsManagerWindow();
        _clipsManagerWindow?.ShowStudioProject(projectId, name);
    }

    /// <summary>
    /// Opens a clip from the Clips Library in its appropriate editor or trimmer.
    /// Called by <see cref="ClipsLibraryWindow"/> when the user opens a clip.
    /// </summary>
    internal void OpenRecentCaptureFromLibrary(RecentCapture capture)
    {
        if (!File.Exists(capture.Path))
        {
            return;
        }

        if (capture.Type == CaptureType.Screenshot)
        {
            OpenScreenshotEditor(capture.Path, reopenPickerAfterClose: false);
        }
        else
        {
            OpenTrimmer(capture.Path, capture.Type, isRecentCapture: true);
        }
    }

    internal void OpenQuickBugReportWindow()
        => OpenQuickBugReportWindow(null);

    private void OpenQuickBugReportWindow(Action? onClosed)
    {
        if (_quickBugReportWindow is null)
        {
            _quickBugReportWindow = new QuickBugReportWindow(
                QuickBugReport.GetAppFeedbackVersion(),
                QuickBugReport.GetAppBuild(),
                QuickBugReport.GetDistributionChannel());
            _quickBugReportWindow.Closed += (_, _) => _quickBugReportWindow = null;
        }

        if (onClosed is not null)
        {
            var window = _quickBugReportWindow;
            void OnClosed(object sender, WindowEventArgs args)
            {
                window.Closed -= OnClosed;
                onClosed();
            }
            window.Closed += OnClosed;
        }

        ActivateWindowToForeground(_quickBugReportWindow);
    }

    private void OpenScreenshotEditor(string path, bool reopenPickerAfterClose = false)
    {
        if (OpenScreenshotEditorCore(
                () => new ScreenshotEditorWindow(path),
                path,
                reopenPickerAfterClose) is null)
        {
            ContinueAfterScreenshotEditorFailure(reopenPickerAfterClose);
        }
    }

    private async Task<ScreenshotEditorOutcome> OpenRoutedScreenshotEditorAsync(
        ScreenshotEditorRequest request, ScreenshotPresentationState state, Task<ScreenshotRoutingResult> routingCompleted,
        Action<ScreenshotEditorWindow> onWindowCreated)
    {
        ScreenshotEditorWindow? window;
        try
        {
            var path = request.UseMemory ? null : await request.File;
            window = OpenScreenshotEditorCore(
                () => request.UseMemory
                    ? request.IsTemporary
                        ? new ScreenshotEditorWindow(request.Frame, request.File, request.Lease!)
                        : new ScreenshotEditorWindow(request.Frame, request.File)
                    : request.IsTemporary
                        ? new ScreenshotEditorWindow(path!, request.Lease!)
                        : new ScreenshotEditorWindow(path!),
                fallbackPath: null, state.WasPickerInitiated,
                onClosed: closed => _ = HandleRoutedEditorClosedAsync(state, closed, routingCompleted));
            if (window is null)
            {
                request.Lease?.Dispose();
                return ScreenshotEditorOutcome.Failed;
            }
        }
        catch
        {
            request.Lease?.Dispose();
            throw;
        }

        onWindowCreated(window);
        window.PermanentSaveCompleted += state.Progress.ReleaseFrame;
        window.ImageLoadFailed += exception =>
        {
            _ = HandleRoutedEditorLoadFailureAsync(state, window, routingCompleted);
        };
        var initialLoad = await window.InitialLoad;
        try { await request.File; }
        catch { /* Routing reports write failures and preserves the captured frame. */ }
        var outcome = initialLoad switch
        {
            ScreenshotEditorLoadOutcome.Loaded => ScreenshotEditorOutcome.Loaded,
            ScreenshotEditorLoadOutcome.Closed => ScreenshotEditorOutcome.ClosedBeforeLoad,
            _ => ScreenshotEditorOutcome.Failed,
        };
        return ScreenshotEditorOutcomePolicy.AfterPendingWrite(outcome, window.IsClosed);
    }

    private async Task HandleRoutedEditorLoadFailureAsync(
        ScreenshotPresentationState state, ScreenshotEditorWindow window, Task<ScreenshotRoutingResult> routingCompleted)
    {
        var result = await routingCompleted;
        // The main presentation handles initial load failures. A later Reset/reload failure needs
        // its own recovery because the editor has already been reported as successfully opened.
        if (result.Editor != ScreenshotEditorOutcome.Loaded || state.IsRouting || state.IsRecoveryOpen ||
            state.IsFinished || state.Editor != window) return;
        state.Progress.MarkEditorFailed();
        var saved = window.HasPermanentSave || (result.IsPermanent && result.Path is not null);
        if (!saved)
        {
            ShowScreenshotRecovery(state, state.Progress.Copied
                ? AppText.Get("TrayRetryReloadFailedCopied")
                : AppText.Get("TrayRetryReloadFailed"));
            return;
        }

        PresentScreenshotOutputProblem(AppText.Get("NoticeScreenshotReloadFailed"),
            savedPath: (result.IsPermanent ? result.Path : null) ?? window.PermanentSavePath, revealFile: true);
        FinishScreenshotPresentation(state, afterEditor: true);
    }

    private async Task HandleRoutedEditorClosedAsync(
        ScreenshotPresentationState state, ScreenshotEditorWindow window, Task<ScreenshotRoutingResult> routingCompleted)
    {
        var result = await routingCompleted;
        if (window.HasImageLoadFailure || state.IsRouting || state.IsRecoveryOpen ||
            state.IsFinished || state.Editor != window) return;
        result = (state.LastResult ?? result) with { Editor = ScreenshotEditorOutcome.Closed };
        if (state.Progress.RequiresRecovery(result, editorIsOpen: false, window.HasPermanentSave))
        {
            ShowScreenshotRecovery(state, ScreenshotRecoveryReason(result, state.Progress.Copied));
            return;
        }
        FinishScreenshotPresentation(state, afterEditor: true);
    }

    private void FinishScreenshotPresentation(ScreenshotPresentationState state, bool afterEditor)
    {
        if (state.IsFinished || state.IsRecoveryOpen) return;
        state.IsFinished = true;
        state.Progress.ReleaseFrame();
        if (afterEditor) FinishScreenshotCaptureFlow(state.WasPickerInitiated, state.Editor?.ClosedByAgent == true);
        else ReopenPickerAfterCaptureIfNeeded(CaptureType.Screenshot, state.WasPickerInitiated);
    }

    private async Task<CapturedFrame?> CaptureEditorImageAsync(ScreenshotEditorWindow editor, string title, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanStartEditorCapture())
            throw new InvalidOperationException(AppText.Get("TrayRetryReplacementBusy"));

        CapturedFrame? replacement = null;
        try
        {
            editor.AppWindow.Hide();
            await BeginCaptureAsync(CaptureType.Screenshot, replacementSink: frame => replacement = frame,
                replacementToken: token, editorTitle: title);
            token.ThrowIfCancellationRequested();
            return replacement;
        }
        finally
        {
            if (!editor.IsClosed && !_isExiting)
            {
                editor.AppWindow.Show();
                ActivateWindowToForeground(editor);
            }
        }
    }

    private ScreenshotEditorWindow? OpenScreenshotEditorCore(
        Func<ScreenshotEditorWindow> create,
        string? fallbackPath,
        bool reopenPickerAfterClose,
        Action<ScreenshotEditorWindow>? onClosed = null)
    {
        ScreenshotEditorWindow? createdWindow = null;
        try
        {
            var window = create();
            createdWindow = window;
            // Removes itself: the native window holds its Closed handlers, and this one holds the window.
            void OnEditorClosed(object sender, WindowEventArgs args)
            {
                window.Closed -= OnEditorClosed;
                if (_editorWindows.Remove(window))
                {
                    if (onClosed is not null) onClosed(window);
                    else FinishScreenshotCaptureFlow(reopenPickerAfterClose, window.ClosedByAgent);
                }
            }
            window.Closed += OnEditorClosed;
            window.CaptureEditorImage = CaptureEditorImageAsync;
            _editorWindows.Add(window);
            if (window.IsVideoFrame)
            {
                window.Activate();
                BringWindowToForeground(window);
            }
            else ActivateWindowToForeground(window);
            return window;
        }
        catch (Exception ex)
        {
            // A constructor failure used to be invisible outside a debugger; record it so a
            // packaged build leaves evidence in crash.log.
            Debug.WriteLine($"OpenScreenshotEditor failed: {ex}");
            CrashDiagnostics.Log("OpenScreenshotEditor", ex, handled: true);
            if (createdWindow is not null)
            {
                _editorWindows.Remove(createdWindow);
                try { createdWindow.CloseAfterOpenFailure(); }
                catch (Exception closeException) { CrashDiagnostics.Log("Close failed screenshot editor", closeException, handled: true); }
            }
            if (fallbackPath is not null)
            {
                if (Services.GetRequiredService<ICaptureSettings>().ShowInExplorer)
                {
                    RevealInExplorer(fallbackPath);
                }
                ShowSaveToast(fallbackPath);
            }
            return null;
        }
    }

    private void FinishScreenshotCaptureFlow(bool reopenPickerAfterClose, bool closedByAgent)
    {
        if (closedByAgent) ContinueCaptureFlow();
        else EditorWindowClosed(ContinueCaptureFlow);

        void ContinueCaptureFlow()
        {
            if (reopenPickerAfterClose)
            {
                ReopenPickerAfterCaptureIfNeeded(
                    CaptureType.Screenshot,
                    pickerInitiated: true);
            }
        }
    }

    private void ContinueAfterScreenshotEditorFailure(bool reopenPickerAfterClose)
    {
        if (reopenPickerAfterClose)
        {
            ReopenPickerAfterCaptureIfNeeded(
                CaptureType.Screenshot,
                pickerInitiated: true);
        }
    }

    private void ShowOnboardingIfNeeded()
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        if (settings.HasCompletedOnboarding)
        {
            ShowWhatsNewIfNeeded(settings);
            return;
        }

        // A brand-new install gets the tour, not the update notes; stamp the version so the
        // next launch doesn't show "what's new" for features they have always had.
        WhatsNewWindow.MarkSeenForCurrentVersion(settings);
        _onboardingWindow = new OnboardingWindow();
        _onboardingWindow.Closed += (_, _) => _onboardingWindow = null;
        ActivateWindowToForeground(_onboardingWindow);
    }

    private WhatsNewWindow? _whatsNewWindow;

    private void ShowWhatsNewIfNeeded(ICaptureSettings settings)
    {
        if (_whatsNewWindow is not null || !WhatsNewWindow.ShouldShow(settings))
        {
            return;
        }

        _whatsNewWindow = new WhatsNewWindow();
        _whatsNewWindow.Closed += (_, _) => _whatsNewWindow = null;
        ActivateWindowToForeground(_whatsNewWindow);
    }

    private async Task ExitApplicationAsync()
    {
        if (_isExiting)
        {
            return;
        }

        if (_deferredScreenshotRecoveries.Count > 0)
        {
            ReportScreenshotOutputProblem(AppText.Get("TrayRetryResolveBeforeQuit"));
            RetryDeferredScreenshotRecovery();
            return;
        }

        if (_screenshotRecoveryWindows.FirstOrDefault() is { } recovery)
        {
            ReportScreenshotOutputProblem(AppText.Get("TrayRetryRecoverBeforeQuit"));
            ActivateWindowToForeground(recovery);
            return;
        }

        if (_editorWindows.FirstOrDefault(window => window.HasUnsavedUnbackedScreenshot || window.HasUnsavedVideoFrame) is { } unsavedEditor)
        {
            ReportScreenshotOutputProblem(AppText.Get("TrayRetrySaveBeforeQuit"));
            ActivateWindowToForeground(unsavedEditor);
            return;
        }

        if (_pendingScreenshotPresentations.Count != 0 || _scrollingStopping)
        {
            ReportScreenshotOutputProblem(AppText.Get("TrayRetryPreparingBeforeQuit"));
            return;
        }

        if (!SavedClips.TryBeginExit())
        {
            ShowMessageNotification(AppText.Get("NoticeSavingCopy"));
            return;
        }

        _isExiting = true;
        DismissScreenshotPreviews();
        var editorOperations = _videoTrimmers.Select(trimmer => trimmer.BeginExit()).ToArray();
        if (_trayRefreshTimer is { } refreshTimer)
        {
            refreshTimer.Stop();
            refreshTimer.Tick -= OnTrayRefreshTick;
            _trayRefreshTimer = null;
        }

        _trayRecentRefresh?.Dispose();
        _trayWidthInvalidation?.Dispose();
        if (_trayUiSettings is { } uiSettings)
        {
            uiSettings.TextScaleFactorChanged -= OnTrayTextScaleChanged;
            uiSettings.ColorValuesChanged -= OnTrayColorValuesChanged;
        }

        if (_trayRecentService is { } recentService)
        {
            recentService.Changed -= OnRecentCapturesChanged;
        }

        if (_trayCaptureSettings is { } captureSettings)
        {
            captureSettings.RecentCapturesLimitChanged -= OnRecentCapturesLimitChanged;
        }

        if (_trayDrafts is { } drafts)
        {
            drafts.Changed -= OnTrayDraftsChanged;
        }

        if (_trayProjectTracker is { } tracker)
        {
            tracker.Changed -= OnTrayProjectTrackerChanged;
        }

        if (_settingsWindow is { } settingsWindow)
        {
            settingsWindow.ViewModel.ThemeChanged -= ApplyTrayTheme;
        }

        Services.GetRequiredService<ICaptureSettings>().IncludeTinyClipsInCaptureChanged -= OnIncludeTinyClipsInCaptureChanged;

        await StopAgentControlForExitAsync();
        CancelCaptureFlow();
        try
        {
            Services.GetRequiredService<IScrollingCaptureService>().Cancel();
            _scrollingPanel?.ClosePanel();
            _scrollingPanel = null;
            _scrollingRegionIndicator?.ClosePanel();
            _scrollingRegionIndicator = null;

            var video = Services.GetRequiredService<IVideoRecordingService>();
            var gif = Services.GetRequiredService<IGifRecordingService>();
            if (video.IsRecording || _activeRecordingType == CaptureType.Video)
            {
                // Overlapping stops wait for any automatic save/recovery already in progress.
                await StopVideoAndProcessResultAsync(video);
            }

            if (gif.IsRecording)
            {
                await gif.StopAsync();
            }

            await FinishCameraTakeAsync(discard: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to stop recording on exit: {ex}");
        }

        _recording.Apply(RecordingTrigger.Abandon);
        HideRecordingIndicator();
        CloseRecordingRegionIndicator();
        ReleaseDisplaySleepAssertion();
        _hotKeyManager?.Dispose();
        _hotKeyManager = null;
        StopTrayIconRetry();
        _taskbarIcon?.Dispose();
        _taskbarIcon = null;
        // The tray icon and hotkeys are gone; let a new launch start fresh from here on.
        SingleInstance.Release();
        _automationNotificationAnnouncer?.Close();
        _automationNotificationAnnouncer = null;
        _savedClipDialogs?.Close();
        _settingsWindow?.Close();
        _guideWindow?.Close();
        _clipsManagerWindow?.Close();
        _onboardingWindow?.Close();
        _whatsNewWindow?.Close();
        foreach (var pin in _screenshotPins.ToArray())
            pin.Close();
        foreach (var editor in _editorWindows.ToArray())
        {
            editor.Close();
        }
        foreach (var gif in _gifEditors.ToArray())
        {
            gif.CloseForExit();
        }
        await Task.WhenAll(editorOperations);
        _editorWindows.Clear();
        foreach (var trimmer in _videoTrimmers.ToArray()) trimmer.Close();
        if (_studioWindows is { } studioWindows)
        {
            try
            {
                // No questions on the way out: edits are saved and a running export is stopped.
                await studioWindows.CloseAllForExitAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to close Studio windows on exit: {ex}");
            }
        }

        CapturePickerWindow.ReleasePooled();
        Application.Current.Exit();
        // No persistent host window keeps the process alive, so force termination
        // to guarantee the user can always quit from the tray menu.
        Environment.Exit(0);
    }

    private void ReopenPickerAfterCaptureIfNeeded(CaptureType type, bool pickerInitiated)
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        if (!pickerInitiated || !settings.ShouldShowCapturePickerAfterCapture(type) || _isExiting || IsAnyRecordingActive())
        {
            return;
        }

        _ = ReopenPickerAfterCaptureAsync(type);
    }

    private async Task ReopenPickerAfterCaptureAsync(CaptureType type)
    {
        // Yield one dispatcher turn so the previous flow's windows finish closing.
        await Task.Yield();
        if (_isExiting || IsAnyRecordingActive())
        {
            return;
        }

        // Nobody asked for this one: a video is of the kind that was asked for last.
        await BeginCaptureAsync(
            type,
            abortIfRecording: true,
            videoCommand: type == CaptureType.Video ? VideoRecordingCommand.PickerReturned : null);
    }

    private static bool IsAnyRecordingActive()
    {
        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();
        return video.IsRecording || gif.IsRecording || s_cameraTakeActive;
    }

    private void ActivateWindowToForeground(Window window)
    {
        try
        {
            using (WindowOpenDiagnostics.Measure(window, WindowOpenPhase.NativeActivation))
            {
                window.Activate();
            }
            using (WindowOpenDiagnostics.Measure(window, WindowOpenPhase.ForegroundRequest))
            {
                BringWindowToForeground(window);
            }
            _ = ActivateWindowToForegroundDelayedAsync(window);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to activate window: {ex}");
        }
    }

    private async Task ActivateWindowToForegroundDelayedAsync(Window window)
    {
        await Task.Delay(100);
        if (_isExiting || window is VideoTrimmerWindow { HasReturningAction: true })
        {
            return;
        }

        try
        {
            using var activation = WindowOpenDiagnostics.Measure(window, WindowOpenPhase.DeferredActivation);
            window.Activate();
            BringWindowToForeground(window);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to reactivate window: {ex}");
        }
    }

    private static void BringWindowToForeground(Window window)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (hwnd != IntPtr.Zero)
            {
                SetForegroundWindow(hwnd);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to foreground window: {ex}");
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    private void ApplyTheme()
    {
        var settings = Services.GetRequiredService<ISettingsService>();

        // RequestedTheme can only be set once, before any window is created. Leaving it
        // unset for AppTheme.Default lets the app follow the current system theme.
        switch (settings.Theme)
        {
            case AppTheme.Light:
                RequestedTheme = ApplicationTheme.Light;
                break;
            case AppTheme.Dark:
                RequestedTheme = ApplicationTheme.Dark;
                break;
        }
    }
}
