using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using TinyClips.App.Models.Studio;
using TinyClips.App.Services.Studio;
using TinyClips.App.Settings;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Transcription;

namespace TinyClips.App;

/// <summary>
/// View model for the Settings window. Each property mirrors a value on
/// <see cref="ICaptureSettings"/>; the generated change handlers persist edits
/// immediately so there is no explicit Save step.
/// </summary>
/// <remarks>
/// Field-based <c>[ObservableProperty]</c> is used intentionally. The MVVM Toolkit
/// source generator does not emit implementations for partial-property syntax in this
/// project configuration, and this view model is only consumed through compiled
/// <c>x:Bind</c> in C#; it never crosses the WinRT ABI, so the AOT-marshalling hint
/// (MVVMTK0045) does not apply.
/// </remarks>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ICaptureSettings _settings;
    private readonly IHotKeyService _hotKeys;
    private readonly ILaunchAtLoginService _launchAtLoginService;
    private readonly IAudioDeviceService _audioDevices;
    private readonly IWebcamDeviceEnumerator _webcamDevices;
    private readonly IClipStorageService _storage;
    private readonly IClipAnalyticsService _analytics;
    private readonly IStudioProjectStore? _studioProjects;
    private readonly StudioProjectCleanupService? _studioCleanup;
    private readonly StudioProjectTracker? _studioTracker;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly ITeleprompterTranscriptSaveScheduler? _teleprompterTranscriptSaveScheduler;
    private readonly Func<TemporaryFilesSummary> _getTemporaryFilesSummary;
    private readonly Func<Task<TemporaryFilesPurgeResult>> _purgeTemporaryFiles;
    private Task? _temporaryFilesInitialization;
    private static readonly EditTool[] _screenshotEditorToolChoices =
    [
        EditTool.Select,
        EditTool.Background,
        EditTool.Crop,
        EditTool.Rectangle,
        EditTool.Ellipse,
        EditTool.Shape,
        EditTool.Arrow,
        EditTool.Line,
        EditTool.Pen,
        EditTool.Text,
        EditTool.Counter,
        EditTool.Emoji,
        EditTool.Pointer,
        EditTool.Magnify,
        EditTool.Spotlight,
        EditTool.Redact,
    ];
    private bool _loading;
    private string? _pendingTeleprompterTranscript;
    private string _savedMicrophoneId = string.Empty;
    private string _savedWebcamId = string.Empty;
    private string? _savedTeleprompterTranscript;
    private bool _teleprompterTranscriptInitialized;

    // Persistence stays suppressed while one or more Settings sections are realizing their
    // visual tree for the first time. WinUI TwoWay x:Bind targets (ComboBox.SelectedIndex,
    // TextBox.Text, ToggleSwitch.IsOn) push their transient initial values back into the
    // source as their controls are realized — which happens *after* this constructor's
    // scalar restoration. Without this gate those write-backs overwrite the loaded values (blanking
    // ComboBoxes to -1, emptying text boxes) and persist the garbage.
    //
    // Because sections are now created lazily (one per first navigation, cached afterward),
    // this can no longer be a single one-shot bool: General realizes when the window opens,
    // but Analytics/Video/etc. may realize much later, or several sections may be mid-realization
    // at once if the user navigates quickly before an earlier section's Loaded has fired. This
    // counter is incremented when a section begins realizing (see <see cref="BeginSectionRealization"/>)
    // and decremented once that section's first layout pass has completed and its values have been
    // rehydrated (see <see cref="CompleteSectionRealization"/>). Each realizing section remains
    // suppressed independently, so edits in an already-realized section are not dropped while an
    // unrelated section is still waiting for its Loaded event or dispatcher fallback.
    private int _pendingSectionRealizations;
    private readonly Dictionary<SettingsSectionKind, int> _realizingSections = new();

    // Set once the owning SettingsWindow has closed, so in-flight async continuations (media
    // device enumeration, permission prompts) stop touching view-model state.
    private bool _closed;

    private Task? _analyticsInitialization;
    private Task? _mediaDeviceInitialization;
    private int _launchAtLoginRequestVersion;
    private Task _launchAtLoginMutation = Task.CompletedTask;
    internal Task LaunchAtLoginInitialization { get; }
    internal Task LaunchAtLoginMutation => _launchAtLoginMutation;
    private Task? _studioStorageInitialization;

    /// <summary>Raised when the selected theme changes so the window can re-apply it live.</summary>
    public event Action? ThemeChanged;
    public event Action? ScreenshotPreviewChanged;

    /// <summary>Raised when any Clips Library preference changes so an open Library window can re-read them.</summary>
    public event Action? ClipsLibrarySettingsChanged;

    public void NotifyClipsLibrarySettingsChanged() => ClipsLibrarySettingsChanged?.Invoke();

    public SettingsViewModel(
        ICaptureSettings settings,
        IHotKeyService hotKeys,
        ILaunchAtLoginService launchAtLogin,
        IAudioDeviceService audioDevices,
        IWebcamDeviceEnumerator webcamDevices,
        IClipStorageService storage,
        IClipAnalyticsService analytics,
        IStudioProjectStore studioProjects,
        StudioProjectCleanupService studioCleanup,
        StudioProjectTracker studioTracker,
        Func<Task<TemporaryFilesPurgeResult>>? purgeTemporaryFilesAsync = null)
        : this(settings, hotKeys, launchAtLogin, audioDevices, webcamDevices, storage, analytics,
            DispatcherQueue.GetForCurrentThread(), null, studioProjects, studioCleanup,
            studioTracker, purgeTemporaryFilesAsync: purgeTemporaryFilesAsync)
    {
    }

    internal SettingsViewModel(
        ICaptureSettings settings,
        IHotKeyService hotKeys,
        ILaunchAtLoginService launchAtLogin,
        IAudioDeviceService audioDevices,
        IWebcamDeviceEnumerator webcamDevices,
        IClipStorageService storage,
        IClipAnalyticsService analytics,
        IStudioProjectStore studioProjects,
        StudioProjectCleanupService studioCleanup,
        StudioProjectTracker studioTracker,
        DispatcherQueue? dispatcherQueue)
        : this(settings, hotKeys, launchAtLogin, audioDevices, webcamDevices, storage, analytics,
            dispatcherQueue, null, studioProjects, studioCleanup, studioTracker)
    {
    }

    internal SettingsViewModel(
        ICaptureSettings settings,
        IHotKeyService hotKeys,
        ILaunchAtLoginService launchAtLogin,
        IAudioDeviceService audioDevices,
        IWebcamDeviceEnumerator webcamDevices,
        IClipStorageService storage,
        IClipAnalyticsService analytics,
        DispatcherQueue? dispatcherQueue,
        ITeleprompterTranscriptSaveScheduler? transcriptSaveScheduler = null,
        IStudioProjectStore? studioProjects = null,
        StudioProjectCleanupService? studioCleanup = null,
        StudioProjectTracker? studioTracker = null,
        Func<TemporaryFilesSummary>? getTemporaryFilesSummary = null,
        Func<TemporaryFilesPurgeResult>? purgeTemporaryFiles = null,
        Func<Task<TemporaryFilesPurgeResult>>? purgeTemporaryFilesAsync = null)
    {
        _settings = settings;
        _hotKeys = hotKeys;
        _launchAtLoginService = launchAtLogin;
        _audioDevices = audioDevices;
        _webcamDevices = webcamDevices;
        _storage = storage;
        _analytics = analytics;
        _studioProjects = studioProjects;
        _studioCleanup = studioCleanup;
        _studioTracker = studioTracker;
        _getTemporaryFilesSummary = getTemporaryFilesSummary ?? TinyClipsTemporaryFiles.GetSummary;
        _purgeTemporaryFiles = purgeTemporaryFilesAsync ?? (() => Task.Run(purgeTemporaryFiles ?? (() =>
            TinyClipsTemporaryFiles.Purge(WebcamDiagnostics.ActiveFilePaths))));
        if (_studioTracker is not null)
        {
            _studioTracker.Changed += OnStudioOpenProjectsChanged;
        }
        if (_studioCleanup is not null)
        {
            _studioCleanup.CleanupCompleted += OnStudioCleanupCompleted;
        }
        _dispatcherQueue = dispatcherQueue;
        _teleprompterTranscriptSaveScheduler = transcriptSaveScheduler ??
            (_dispatcherQueue is null ? null : new DispatcherTranscriptSaveScheduler(_dispatcherQueue));
        RestoreScalarSettings();

        // Analytics history and microphone/webcam enumeration are deferred until their
        // sections are first selected (see EnsureAnalyticsInitializedAsync /
        // EnsureMediaDevicesInitializedAsync), since General is always the first section shown
        // and neither is needed to render it.

        // Reconcile the toggle with the OS-owned launch-at-login (StartupTask) state. General
        // is always the first section realized, so this stays eager.
        LaunchAtLoginInitialization = RefreshLaunchAtLoginAsync();
    }

    /// <summary>
    /// Marks the start of a settings section's first visual-tree realization. Callers must pass
    /// the returned token to <see cref="CompleteSectionRealization"/> once that section's root
    /// element has raised its first <c>Loaded</c> event. Reference-counted so multiple sections
    /// can be mid-realization at once (e.g. rapid navigation) without prematurely re-enabling
    /// persistence.
    /// </summary>
    public IDisposable BeginSectionRealization(SettingsSectionKind kind)
    {
        if (_closed)
        {
            throw new InvalidOperationException("Cannot realize a section after Settings has closed.");
        }

        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown Settings section.");
        }

        _pendingSectionRealizations++;
        _realizingSections[kind] = _realizingSections.GetValueOrDefault(kind) + 1;
        return new SectionRealizationScope(this, kind);
    }

    /// <summary>
    /// Completes a section's first realization: restores only that section's persisted scalars
    /// into the bound properties to overwrite anything the section's initial TwoWay binding
    /// write-backs may have corrupted, then releases this section's persistence suppression.
    /// Safe to call even if the window has since closed.
    /// </summary>
    public void CompleteSectionRealization(IDisposable realizationScope)
    {
        if (realizationScope is not SectionRealizationScope scope)
        {
            throw new ArgumentException("Expected a Settings section realization scope.", nameof(realizationScope));
        }

        if (scope.IsCompleted)
        {
            return;
        }

        if (!scope.IsOwnedBy(this))
        {
            throw new ArgumentException("The realization scope belongs to another Settings window.", nameof(realizationScope));
        }

        try
        {
            if (!_closed)
            {
                RestoreScalarSettings(scope.Kind);
                InitializeSectionState(scope.Kind);
            }
        }
        finally
        {
            scope.Dispose();
        }

        if (!_closed && scope.Kind == SettingsSectionKind.General)
        {
            ThemeChanged?.Invoke();
        }
    }

    private void EndSectionRealization(SettingsSectionKind kind)
    {
        if (_pendingSectionRealizations > 0)
        {
            _pendingSectionRealizations--;
            if (--_realizingSections[kind] == 0)
            {
                _realizingSections.Remove(kind);
            }
        }
    }

    private bool IsPersistenceSuppressed(SettingsSectionKind kind) =>
        _closed || _loading || (_pendingSectionRealizations > 0 && _realizingSections.ContainsKey(kind));

    /// <summary>Stops async continuations (media enumeration, permission prompts) from touching
    /// this view model once the owning window has closed.</summary>
    public void NotifyClosed()
    {
        if (_closed)
        {
            return;
        }

        if (_studioTracker is not null)
        {
            _studioTracker.Changed -= OnStudioOpenProjectsChanged;
        }
        if (_studioCleanup is not null)
        {
            _studioCleanup.CleanupCompleted -= OnStudioCleanupCompleted;
        }
        _closed = true;
        _teleprompterTranscriptSaveScheduler?.Stop();
        PersistPendingTeleprompterTranscript();
    }

    private void PersistPendingTeleprompterTranscript()
    {
        if (_pendingTeleprompterTranscript is not { } transcript)
        {
            return;
        }

        _settings.TeleprompterTranscript = transcript;
        _pendingTeleprompterTranscript = null;
    }

    private sealed class SectionRealizationScope : IDisposable
    {
        private SettingsViewModel? _owner;

        public SettingsSectionKind Kind { get; }
        public bool IsCompleted => _owner is null;

        public SectionRealizationScope(SettingsViewModel owner, SettingsSectionKind kind)
        {
            _owner = owner;
            Kind = kind;
        }

        public bool IsOwnedBy(SettingsViewModel owner) => ReferenceEquals(_owner, owner);

        public void Dispose()
        {
            _owner?.EndSectionRealization(Kind);
            _owner = null;
        }
    }

    public string ScreenshotSaveLocationDisplay => ResolveSaveLocation(CaptureType.Screenshot);

    public string VideoSaveLocationDisplay => ResolveSaveLocation(CaptureType.Video);

    public string GifSaveLocationDisplay => ResolveSaveLocation(CaptureType.Gif);

    public string SaveLocationModeDisplay => UseDefaultSaveDirectories
        ? AppText.Get("StatsVMDefaultFolders")
        : AppText.Get("StatsVMChooseFolders");

    public Microsoft.UI.Xaml.Visibility CustomSaveLocationsVisibility => UseDefaultSaveDirectories
        ? Microsoft.UI.Xaml.Visibility.Collapsed
        : Microsoft.UI.Xaml.Visibility.Visible;

    [ObservableProperty]
    private string _tempFolderSummary = AppText.Get("StatsVMLoadingFiles");

    /// <summary>False until the temporary folder was read, and when it could not be.</summary>
    public bool IsTempFolderSummaryAvailable { get; private set; }

    public Task EnsureTemporaryFilesInitializedAsync() => _closed
        ? Task.CompletedTask
        : _temporaryFilesInitialization ??= RefreshTemporaryFilesAsync();

    private async Task RefreshTemporaryFilesAsync()
    {
        string summary;
        var isAvailable = false;
        try
        {
            var files = await Task.Run(_getTemporaryFilesSummary);
            summary = FormatTemporaryFilesSummary(files);
            isAvailable = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            summary = AppText.Get("StatsVMReadFilesError");
        }

        await RunOnOwnerThreadAsync(() =>
        {
            IsTempFolderSummaryAvailable = isAvailable;
            TempFolderSummary = summary;
        });
    }

    private string ResolveSaveLocation(CaptureType type)
    {
        if (UseDefaultSaveDirectories)
        {
            return AppText.Format("StatsVMDefaultFolder", _storage.OutputDirectory(type));
        }

        var customDirectory = type switch
        {
            CaptureType.Screenshot => ScreenshotSaveDirectory,
            CaptureType.Video => VideoSaveDirectory,
            CaptureType.Gif => GifSaveDirectory,
            _ => string.Empty,
        };

        return string.IsNullOrWhiteSpace(customDirectory) ? AppText.Get("StatsVMNoFolder") : customDirectory;
    }

    public void OpenTempFolder()
    {
        var directory = TinyClipsTemporaryFiles.EnsureDirectoryExists();
        Process.Start(new ProcessStartInfo
        {
            FileName = directory,
            UseShellExecute = true,
        });
    }

    public async Task<TemporaryFilesPurgeResult> PurgeTempFilesAsync()
    {
        await EnsureTemporaryFilesInitializedAsync();
        if (_closed)
        {
            return default;
        }

        var result = await _purgeTemporaryFiles();
        if (!_closed)
        {
            await RefreshTemporaryFilesAsync();
        }
        return result;
    }

    private static string FormatTemporaryFilesSummary(TemporaryFilesSummary summary)
    {
        var files = AppText.Count("StatsVMFiles", summary.FileCount);
        return AppText.Format("PickerAccessibleDetails", files, FormatFileSize(summary.TotalSize));
    }

    private static string FormatFileSize(long bytes)
    {
        var value = (double)bytes;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < 3)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex switch
        {
            0 => AppText.Format("StatsVMBytes", value),
            1 => AppText.Format("StatsVMKilobytes", value),
            2 => AppText.Format("PlanUIMB", value.ToString("N1", CultureInfo.CurrentCulture)),
            _ => AppText.Format("StatsVMGigabytes", value.ToString("N1", CultureInfo.CurrentCulture)),
        };
    }

    // General
    [ObservableProperty]
    private int _themeIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScreenshotSaveLocationDisplay))]
    [NotifyPropertyChangedFor(nameof(VideoSaveLocationDisplay))]
    [NotifyPropertyChangedFor(nameof(GifSaveLocationDisplay))]
    [NotifyPropertyChangedFor(nameof(SaveLocationModeDisplay))]
    [NotifyPropertyChangedFor(nameof(CustomSaveLocationsVisibility))]
    [NotifyPropertyChangedFor(nameof(StudioProjectFolderDisplay))]
    private bool _useDefaultSaveDirectories;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScreenshotSaveLocationDisplay))]
    private string _screenshotSaveDirectory = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoSaveLocationDisplay))]
    [NotifyPropertyChangedFor(nameof(StudioProjectFolderDisplay))]
    private string _videoSaveDirectory = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GifSaveLocationDisplay))]
    private string _gifSaveDirectory = string.Empty;

    [ObservableProperty]
    private string _fileNameTemplate = string.Empty;

    [ObservableProperty]
    private bool _showInExplorer;

    [ObservableProperty]
    private bool _showSaveNotifications;

    [ObservableProperty]
    private bool _warnAboutCloudSyncedFolders;

    [ObservableProperty]
    private bool _confirmEditorEscape;

    [ObservableProperty]
    private bool _confirmRegionSelectionAfterDragging;

    [ObservableProperty]
    private bool _showRegionCaptureInstructions;

    [ObservableProperty]
    private double _recentCapturesLimit;

    [ObservableProperty]
    private double _regionSlowPointerPercent;

    [ObservableProperty]
    private bool _launchAtLogin;

    /// <summary>False when Windows owns the toggle (policy-locked), so the UI disables it.</summary>
    [ObservableProperty]
    private bool _launchAtLoginToggleEnabled = true;

    /// <summary>Explains OS-imposed launch-at-login states (e.g. disabled by the user in Windows Settings).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchAtLoginNoteVisibility))]
    private string _launchAtLoginNote = string.Empty;

    public Microsoft.UI.Xaml.Visibility LaunchAtLoginNoteVisibility =>
        string.IsNullOrEmpty(LaunchAtLoginNote)
            ? Microsoft.UI.Xaml.Visibility.Collapsed
            : Microsoft.UI.Xaml.Visibility.Visible;

    // Guards the toggle's change handler while we set LaunchAtLogin to reflect OS truth.
    private bool _suppressLaunchAtLogin;

    private bool _saveScreenshotToDisk;
    private bool _copyScreenshotToClipboard;
    private bool _showScreenshotEditor;
    private bool _hasScreenshotOutputWarning;
    private bool _refreshingScreenshotOutputs;

    public bool SaveScreenshotToDisk
    {
        get => _saveScreenshotToDisk;
        set => SetScreenshotOutput(ref _saveScreenshotToDisk, value, ScreenshotOutput.SaveToDisk, nameof(SaveScreenshotToDisk));
    }

    public bool CopyScreenshotToClipboard
    {
        get => _copyScreenshotToClipboard;
        set => SetScreenshotOutput(ref _copyScreenshotToClipboard, value, ScreenshotOutput.CopyToClipboard, nameof(CopyScreenshotToClipboard));
    }

    public bool ShowScreenshotEditor
    {
        get => _showScreenshotEditor;
        set => SetScreenshotOutput(ref _showScreenshotEditor, value, ScreenshotOutput.OpenEditor, nameof(ShowScreenshotEditor));
    }

    public bool HasScreenshotOutputWarning
    {
        get => _hasScreenshotOutputWarning;
        private set => SetProperty(ref _hasScreenshotOutputWarning, value);
    }

    public string ScreenshotOutputExplanation => AppText.Get("WelcomeOutputExplanation");

    [ObservableProperty]
    private bool _copyVideoToClipboard;

    [ObservableProperty]
    private bool _copyGifToClipboard;

    [ObservableProperty]
    private int _multiMonitorCaptureModeIndex;

    // Screenshot
    [ObservableProperty]
    private int _screenshotFormatIndex;

    [ObservableProperty]
    private double _screenshotScale;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScreenshotPreviewTimeoutEnabled))]
    private int _screenshotPreviewModeIndex;

    public bool ScreenshotPreviewTimeoutEnabled => ScreenshotPreviewModeIndex != (int)ScreenshotPreviewMode.Never;

    [ObservableProperty]
    private double _screenshotPreviewTimeout;

    [ObservableProperty]
    private double _jpegQuality;

    [ObservableProperty]
    private bool _screenshotCountdownEnabled;

    [ObservableProperty]
    private double _screenshotCountdownDuration;

    [ObservableProperty]
    private bool _screenshotFreezeBeforeSelecting;

    [ObservableProperty]
    private int _screenshotEditorDefaultToolIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScreenshotCapturePickerAfterCaptureEnabled))]
    private bool _showScreenshotCapturePicker;

    [ObservableProperty]
    private bool _showScreenshotCapturePickerAfterCapture;

    public bool ScreenshotCapturePickerAfterCaptureEnabled => ShowScreenshotCapturePicker;

    // Video
    [ObservableProperty]
    private double _videoFrameRate;

    [ObservableProperty]
    private bool _keepDisplayAwakeWhileRecording;

    [ObservableProperty]
    private bool _useGpuRecordingPipeline;

    [ObservableProperty]
    private int _videoEncoderBackendIndex;

    [ObservableProperty]
    private int _videoCodecIndex;

    [ObservableProperty]
    private bool _recordAudio;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MicrophoneSelectorEnabled))]
    private bool _recordMicrophone;

    /// <summary>Soft-knee limiter on the microphone path so hot input rounds off instead of clipping.</summary>
    [ObservableProperty]
    private bool _microphoneLimiterEnabled = true;

    /// <summary>Manual A/V offset in ms; positive delays audio, negative plays it earlier.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AudioOffsetIsNonZero))]
    private double _audioOffsetMilliseconds;

    public bool AudioOffsetIsNonZero => Math.Abs(AudioOffsetMilliseconds) >= 0.5;

    [RelayCommand]
    private void ResetAudioOffset() => AudioOffsetMilliseconds = 0;

    /// <summary>Microphone devices for the picker (first entry is the system default).</summary>
    public System.Collections.ObjectModel.ObservableCollection<AudioInputDevice> Microphones { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MicrophoneLoadingVisibility))]
    [NotifyPropertyChangedFor(nameof(MicrophoneSelectorVisibility))]
    [NotifyPropertyChangedFor(nameof(MicrophoneSelectorEnabled))]
    private bool _isMicrophonesLoading = true;

    [ObservableProperty]
    private AudioInputDevice? _selectedMicrophone;

    public Microsoft.UI.Xaml.Visibility MicrophoneLoadingVisibility => IsMicrophonesLoading
        ? Microsoft.UI.Xaml.Visibility.Visible
        : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility MicrophoneSelectorVisibility => IsMicrophonesLoading
        ? Microsoft.UI.Xaml.Visibility.Collapsed
        : Microsoft.UI.Xaml.Visibility.Visible;

    public bool MicrophoneSelectorEnabled => RecordMicrophone && !IsMicrophonesLoading;

    [ObservableProperty]
    private bool _webcamEnabled;

    /// <summary>Webcam devices for the picker (first entry is the system default).</summary>
    public System.Collections.ObjectModel.ObservableCollection<WebcamDeviceInfo> Webcams { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WebcamLoadingVisibility))]
    [NotifyPropertyChangedFor(nameof(WebcamSelectorVisibility))]
    [NotifyPropertyChangedFor(nameof(WebcamDeviceSelectorEnabled))]
    private bool _isWebcamsLoading = true;

    public Microsoft.UI.Xaml.Visibility WebcamLoadingVisibility => IsWebcamsLoading
        ? Microsoft.UI.Xaml.Visibility.Visible
        : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility WebcamSelectorVisibility => IsWebcamsLoading
        ? Microsoft.UI.Xaml.Visibility.Collapsed
        : Microsoft.UI.Xaml.Visibility.Visible;

    public bool WebcamDeviceSelectorEnabled => !IsWebcamsLoading;

    /// <summary>Set when microphone or webcam enumeration fails on first Video activation; null when there's no error.</summary>
    [ObservableProperty]
    private string? _mediaDevicesLoadError;

    [ObservableProperty]
    private WebcamDeviceInfo? _selectedWebcam;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WebcamCornerRadiusEnabled))]
    private int _webcamShapeIndex;

    [ObservableProperty]
    private int _webcamSizePresetIndex;

    [ObservableProperty]
    private int _webcamCornerPositionIndex;

    [ObservableProperty]
    private double _webcamCornerRadius = -1;

    public bool WebcamCornerRadiusEnabled => WebcamShapeIndex == 1;

    [ObservableProperty]
    private double _videoRecordingTimeLimitMinutes;

    [ObservableProperty]
    private bool _videoCountdownEnabled;

    [ObservableProperty]
    private double _videoCountdownDuration;

    [ObservableProperty]
    private bool _showTrimmer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoCapturePickerAfterCaptureEnabled))]
    private bool _showVideoCapturePicker;

    [ObservableProperty]
    private bool _showVideoCapturePickerAfterCapture;

    public bool VideoCapturePickerAfterCaptureEnabled => ShowVideoCapturePicker;

    // Studio
    [ObservableProperty]
    private double _studioSourceRetentionDays = CaptureSettings.DefaultStudioSourceRetentionDays;

    [ObservableProperty]
    private double _studioStorageCapGigabytes = CaptureSettings.DefaultStudioStorageCapGigabytes;

    /// <summary>The folder Save project starts in, as chosen here; empty for the default.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StudioProjectFolderDisplay))]
    [NotifyPropertyChangedFor(nameof(IsStudioProjectFolderCustom))]
    private string _studioProjectFolder = string.Empty;

    /// <summary>Where Save project starts, with "(default)" after the default folder.</summary>
    public string StudioProjectFolderDisplay => StudioProjectSaveLocation.IsCustom(StudioProjectFolder)
        ? StudioProjectFolder
        : AppText.Format("StatsVMDefaultFolder", StudioProjectSaveLocation.GetDefaultFolder(_storage.OutputDirectory(CaptureType.Video)));

    /// <summary>Whether a folder other than the default was chosen, which Use default puts back.</summary>
    public bool IsStudioProjectFolderCustom => StudioProjectSaveLocation.IsCustom(StudioProjectFolder);

    /// <summary>Goes back to the default folder for Save project: Studio inside the videos folder.</summary>
    public void UseDefaultStudioProjectFolder() => StudioProjectFolder = string.Empty;

    [ObservableProperty]
    private bool _studioRevealAfterFirstSave;

    /// <summary>Whether Studio from the tray menu or its hotkey first asks how to start.</summary>
    [ObservableProperty]
    private bool _studioAskHowToStart = true;

    /// <summary>What the speech models for captions take up, such as "1 model downloaded, using 141 MB."</summary>
    [ObservableProperty]
    private string _studioCaptionModelsDisplay = string.Empty;

    [ObservableProperty]
    private bool _canDeleteStudioCaptionModels;

    /// <summary>The speech models on this computer. Without it, Settings says nothing about them.</summary>
    public StudioCaptionModelStore? StudioCaptionModelStore { get; init; }

    /// <summary>Reads how much room the speech models take.</summary>
    public async Task RefreshStudioCaptionModelsAsync()
    {
        if (StudioCaptionModelStore is not { } models)
        {
            return;
        }

        try
        {
            var (count, bytes) = await Task.Run(() => (models.GetInstalled().Count, models.GetInstalledBytes()));
            StudioCaptionModelsDisplay = FormatInstalledModels(count, bytes);
            CanDeleteStudioCaptionModels = count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StudioCaptionModelsDisplay = AppText.Get("StatsVMReadModelsError");
            CanDeleteStudioCaptionModels = false;
        }
    }

    private static string FormatInstalledModels(int count, long bytes)
    {
        if (count == 0) return AppText.Get("StatsVMNoModels");

        const double megabyte = 1024 * 1024;
        const double gigabyte = megabyte * 1024;
        var size = bytes >= gigabyte
            ? AppText.Format("StatsVMGigabytes", (bytes / gigabyte).ToString("0.0", CultureInfo.CurrentCulture))
            : AppText.Format("PlanUIMB", (bytes / megabyte).ToString("0", CultureInfo.CurrentCulture));
        return AppText.Format("StatsVMModelStorage", AppText.Count("StatsVMModels", count), size);
    }

    /// <summary>Deletes the speech models. Captions already made are in their projects, and stay.</summary>
    public async Task DeleteStudioCaptionModelsAsync()
    {
        if (StudioCaptionModelStore is not { } models)
        {
            return;
        }

        try
        {
            await Task.Run(models.DeleteAll);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StudioCaptionModelsDisplay = AppText.Format("StatsVMDeleteModelsError", ex.Message);
            return;
        }

        await RefreshStudioCaptionModelsAsync();
    }

    private StudioStorageSummary? _studioStorageSummary;

    /// <summary>Project count and total size, with the breakdown when a storage limit is set.</summary>
    [ObservableProperty]
    private string _studioStorageDisplay = AppText.Get("StatsVMCalculating");

    /// <summary>What the last Clean up now did. Empty until one has run.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StudioCleanupStatusVisibility))]
    private string _studioCleanupStatus = string.Empty;

    public Microsoft.UI.Xaml.Visibility StudioCleanupStatusVisibility => string.IsNullOrEmpty(StudioCleanupStatus)
        ? Microsoft.UI.Xaml.Visibility.Collapsed
        : Microsoft.UI.Xaml.Visibility.Visible;

    private bool _studioCleanupRunning;
    private int _studioRefreshGeneration;
    private readonly HashSet<string> _studioRecordingsBeingSaved = new(StringComparer.Ordinal);

    /// <summary>
    /// The recordings that only their Studio project holds, newest first: the projects that were
    /// never exported, the ones whose exported video is gone, and after them the ones Studio
    /// cannot read. None of them has a video in the Clips Library: this list is the way back to
    /// them.
    /// </summary>
    public System.Collections.ObjectModel.ObservableCollection<StudioDraftItem> StudioDrafts { get; } = new();

    public Microsoft.UI.Xaml.Visibility StudioDraftsVisibility => StudioDrafts.Count > 0
        ? Microsoft.UI.Xaml.Visibility.Visible
        : Microsoft.UI.Xaml.Visibility.Collapsed;

    // GIF
    [ObservableProperty]
    private double _gifFrameRate;

    [ObservableProperty]
    private double _gifMaxWidth;

    [ObservableProperty]
    private bool _gifCountdownEnabled;

    [ObservableProperty]
    private double _gifCountdownDuration;

    [ObservableProperty]
    private bool _showGifTrimmer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GifCapturePickerAfterCaptureEnabled))]
    private bool _showGifCapturePicker;

    [ObservableProperty]
    private bool _showGifCapturePickerAfterCapture;

    public bool GifCapturePickerAfterCaptureEnabled => ShowGifCapturePicker;

    // Mouse clicks
    [ObservableProperty]
    private bool _showMouseClicksInVideo;

    [ObservableProperty]
    private bool _showMouseClicksInGif;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GifClicksEditable))]
    private bool _gifMouseClicksUseVideoSettings;

    [ObservableProperty]
    private double _videoMouseClickSize;

    [ObservableProperty]
    private double _videoMouseClickOpacity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MouseClickPreviewColorHex))]
    private string _videoMouseClickColorHex = "#FFD60A";

    [ObservableProperty]
    private double _gifMouseClickSize;

    [ObservableProperty]
    private double _gifMouseClickOpacity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GifMouseClickPreviewColorHex))]
    private string _gifMouseClickColorHex = "#FFD60A";

    /// <summary>Hex color surfaced to the settings preview swatch.</summary>
    public string MouseClickPreviewColorHex => VideoMouseClickColorHex;

    /// <summary>Hex color surfaced to the GIF click preview swatch.</summary>
    public string GifMouseClickPreviewColorHex => GifMouseClicksUseVideoSettings
        ? VideoMouseClickColorHex
        : GifMouseClickColorHex;

    /// <summary>True when the GIF click controls should be editable (i.e. not mirroring the video settings).</summary>
    public bool GifClicksEditable => !GifMouseClicksUseVideoSettings;

    // Branding
    [ObservableProperty]
    private bool _showBrandingOverlay;

    [ObservableProperty]
    private bool _includeTinyClipsInCapture;

    // Teleprompter
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TeleprompterTranscriptEditorEnabled))]
    private bool _teleprompterEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TeleprompterTranscriptEditorEnabled))]
    private bool _isTeleprompterTranscriptLoaded;

    [ObservableProperty]
    private string? _teleprompterTranscriptLoadError;

    public bool TeleprompterTranscriptEditorEnabled => TeleprompterEnabled && IsTeleprompterTranscriptLoaded;

    [ObservableProperty]
    private string _teleprompterTranscript = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TeleprompterScrollSpeedDisplay))]
    private double _teleprompterScrollSpeed = CaptureSettings.DefaultTeleprompterScrollSpeed;

    public string TeleprompterScrollSpeedDisplay => AppText.Format("DeviceSetupSpeedShort", TeleprompterScrollSpeed);

    /// <summary>0 = Small, 1 = Medium, 2 = Large (matches <see cref="TeleprompterDisplaySize"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TeleprompterPreviewFontSize))]
    private int _teleprompterFontSizeIndex = (int)TeleprompterDisplaySize.Medium;

    /// <summary>0 = Small, 1 = Medium, 2 = Large (matches <see cref="TeleprompterDisplaySize"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TeleprompterPreviewPanelHeight))]
    private int _teleprompterPanelHeightIndex = (int)TeleprompterDisplaySize.Medium;

    public double TeleprompterPreviewFontSize => ToTeleprompterDisplaySize(TeleprompterFontSizeIndex).FontSize();

    public double TeleprompterPreviewPanelHeight => ToTeleprompterDisplaySize(TeleprompterPanelHeightIndex).PanelHeight();

    /// <summary>Raised when the overlay text size or panel height preset changes, so a live overlay can re-apply it.</summary>
    public event Action? TeleprompterDisplayChanged;

    private static TeleprompterDisplaySize ToTeleprompterDisplaySize(int index) => index switch
    {
        0 => TeleprompterDisplaySize.Small,
        2 => TeleprompterDisplaySize.Large,
        _ => TeleprompterDisplaySize.Medium,
    };

    // Analytics
    public System.Collections.ObjectModel.ObservableCollection<CaptureAnalyticsDayViewModel> AnalyticsDays { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedAnalyticsDaySummary))]
    private CaptureAnalyticsDayViewModel? _selectedAnalyticsDay;

    public string SelectedAnalyticsDaySummary => SelectedAnalyticsDay?.AccessibilitySummary
        ?? AppText.Get("StatsVMSelectDay");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalyticsChartScaleLabel))]
    private int _analyticsChartMaximum;

    public string AnalyticsChartScaleLabel => AnalyticsChartMaximum == 0
        ? AppText.Get("StatsVMEmptyChart")
        : AppText.Format("StatsVMDailyPeak", AppText.Count("StatsVMCaptures", AnalyticsChartMaximum));

    /// <summary>Set when loading capture history fails on first Analytics activation; null when there's no error.</summary>
    [ObservableProperty]
    private string? _analyticsLoadError;

    [ObservableProperty]
    private int _analyticsRangeIndex;

    [ObservableProperty]
    private int _analyticsScreenshotTotal;

    [ObservableProperty]
    private int _analyticsVideoTotal;

    [ObservableProperty]
    private int _analyticsGifTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalyticsEmptyStateVisibility))]
    private int _analyticsCaptureTotal;

    public Microsoft.UI.Xaml.Visibility AnalyticsEmptyStateVisibility => AnalyticsCaptureTotal == 0
        ? Microsoft.UI.Xaml.Visibility.Visible
        : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>Whether the screenshot series is currently shown in the daily chart (does not affect totals).</summary>
    [ObservableProperty]
    private bool _showScreenshotsInChart = true;

    [ObservableProperty]
    private bool _showVideosInChart = true;

    [ObservableProperty]
    private bool _showGifsInChart = true;

    // Lifetime totals (never pruned by the rolling day window)
    [ObservableProperty]
    private int _lifetimeScreenshotTotal;

    [ObservableProperty]
    private int _lifetimeVideoTotal;

    [ObservableProperty]
    private int _lifetimeGifTotal;

    [ObservableProperty]
    private int _lifetimeCaptureTotal;

    // Insights: busiest weekday / most active hour
    public System.Collections.ObjectModel.ObservableCollection<WeekdayBreakdownViewModel> WeekdayBreakdown { get; } = new();

    public System.Collections.ObjectModel.ObservableCollection<HourBreakdownViewModel> HourlyBreakdown { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedWeekdaySummary))]
    private WeekdayBreakdownViewModel? _selectedWeekday;

    public string SelectedWeekdaySummary => SelectedWeekday?.AccessibilitySummary
        ?? AppText.Get("StatsVMSelectWeekday");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedHourSummary))]
    private HourBreakdownViewModel? _selectedHour;

    public string SelectedHourSummary => SelectedHour?.AccessibilitySummary
        ?? AppText.Get("StatsVMSelectHour");

    [ObservableProperty]
    private string _busiestWeekdayLabel = AppText.Get("StatsVMEmptyRange");

    [ObservableProperty]
    private string _mostActiveHourLabel = AppText.Get("StatsVMNoCaptures");

    private string ShortcutText(HotKeyAction action)
    {
        var binding = _hotKeys.GetBinding(action);
        return binding.IsUnbound ? AppText.Get("WelcomeNotSet") : binding.DisplayString;
    }

    public string ScreenshotHotKeyDisplay => ShortcutText(HotKeyAction.Screenshot);
    public string VideoHotKeyDisplay => ShortcutText(HotKeyAction.RecordVideo);
    public string StudioRecordingHotKeyDisplay => ShortcutText(HotKeyAction.StudioRecording);
    public string GifHotKeyDisplay => ShortcutText(HotKeyAction.RecordGif);
    public string OcrHotKeyDisplay => ShortcutText(HotKeyAction.RecognizeText);
    public string PickScreenColorHotKeyDisplay => ShortcutText(HotKeyAction.PickScreenColor);
    public string ScreenshotRegionHotKeyDisplay => ShortcutText(HotKeyAction.ScreenshotRegion);
    public string ScreenshotWindowHotKeyDisplay => ShortcutText(HotKeyAction.ScreenshotWindow);
    public string ScreenshotScreenHotKeyDisplay => ShortcutText(HotKeyAction.ScreenshotScreen);
    public string StopRecordingHotKeyDisplay => ShortcutText(HotKeyAction.StopRecording);

    /// <summary>Persists a new global shortcut for the given action and refreshes the display.</summary>
    public void SetHotKey(HotKeyAction action, HotKeyModifiers modifiers, uint virtualKey)
    {
        _hotKeys.SetBinding(action, new HotKeyDefinition(modifiers, virtualKey));
        RefreshHotKeyDisplays();
    }

    /// <summary>
    /// Rereads the cloud-folder warning, which Studio turns off through its own "Don't warn me
    /// again" while Settings may be open.
    /// </summary>
    internal void RefreshWarnAboutCloudSyncedFolders()
    {
        if (_closed)
        {
            return;
        }

        var wasLoading = _loading;
        _loading = true;
        try
        {
            WarnAboutCloudSyncedFolders = _settings.WarnAboutCloudSyncedFolders;
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    internal void RefreshHotKeyDisplays()
    {
        OnPropertyChanged(nameof(ScreenshotHotKeyDisplay));
        OnPropertyChanged(nameof(VideoHotKeyDisplay));
        OnPropertyChanged(nameof(StudioRecordingHotKeyDisplay));
        OnPropertyChanged(nameof(GifHotKeyDisplay));
        OnPropertyChanged(nameof(OcrHotKeyDisplay));
        OnPropertyChanged(nameof(PickScreenColorHotKeyDisplay));
        OnPropertyChanged(nameof(ScreenshotRegionHotKeyDisplay));
        OnPropertyChanged(nameof(ScreenshotWindowHotKeyDisplay));
        OnPropertyChanged(nameof(ScreenshotScreenHotKeyDisplay));
        OnPropertyChanged(nameof(StopRecordingHotKeyDisplay));
    }

    /// <summary>
    /// Loads capture analytics the first time the Analytics section is selected. Idempotent — the
    /// first call kicks off the (synchronous, but wrapped for future-proofing and error isolation)
    /// load and caches the task; later calls just await the same completed task instead of
    /// re-querying the analytics store.
    /// </summary>
    public Task EnsureAnalyticsInitializedAsync() => _closed
        ? Task.CompletedTask
        : _analyticsInitialization ??= InitializeAnalyticsAsync();

    private Task InitializeAnalyticsAsync()
    {
        try
        {
            RefreshAnalytics();
            AnalyticsLoadError = null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to load capture analytics: {ex}");
            AnalyticsLoadError = AppText.Get("StatsVMLoadError");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Enumerates microphones and webcams the first time the Video section is selected.
    /// Idempotent — the first call kicks off enumeration and caches the task; later calls just
    /// await the same in-flight/completed task instead of re-enumerating devices.
    /// </summary>
    public Task EnsureMediaDevicesInitializedAsync() => _closed
        ? Task.CompletedTask
        : _mediaDeviceInitialization ??= InitializeMediaDevicesAsync();

    private async Task InitializeMediaDevicesAsync()
    {
        MediaDevicesLoadError = null;

        var errors = await Task.WhenAll(LoadMicrophonesAsync(), LoadWebcamsAsync());
        await RunOnOwnerThreadAsync(() =>
        {
            MediaDevicesLoadError = string.Join(
                " ",
                errors
                    .Where(error => !string.IsNullOrWhiteSpace(error))
                    .Distinct());
        });
    }

    /// <summary>
    /// Reads the Studio project count and size the first time they are shown. Idempotent, like the
    /// analytics and media device loads. Where Studio was never used there is no folder to read,
    /// and none is made.
    /// </summary>
    public Task EnsureStudioStorageInitializedAsync()
    {
        if (_closed)
        {
            return Task.CompletedTask;
        }

        if (_studioProjects is null)
        {
            ShowStudioStorage(null);
            StudioDrafts.Clear();
            return Task.CompletedTask;
        }

        return _studioStorageInitialization ??= RefreshStudioStorageAsync();
    }

    private async Task RefreshStudioStorageAsync()
    {
        _ = RefreshStudioCaptionModelsAsync();
        if (_studioProjects is null)
        {
            return;
        }

        // Several things ask for a refresh at once: a window closing, then the cleanup it starts.
        // Only the answer to the newest request is shown.
        var generation = ++_studioRefreshGeneration;
        try
        {
            // Sizing every project folder reads the disk, so it stays off the UI thread.
            var (listing, storage) = await Task.Run(() =>
            {
                var projects = _studioProjects.ListLibraryProjects();
                return (projects, StudioStorageSummary.FromListing(projects));
            });
            if (!_closed && generation == _studioRefreshGeneration)
            {
                ShowStudioStorage(storage);
                ShowStudioDrafts(listing);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to read Studio project storage: {ex}");
            if (!_closed && generation == _studioRefreshGeneration)
            {
                ShowStudioStorage(null);
            }
        }
    }

    /// <summary>
    /// Shows projects without an available export, newest first, and after them the
    /// projects that cannot be read. Rows that are still there keep their place, and only what
    /// changes by itself is brought up to date, so a button in the list does not lose keyboard
    /// focus because another row changed.
    /// </summary>
    private void ShowStudioDrafts(StudioProjectListing listing)
    {
        // Include edits to external videos here; only the tray menu omits their duplicate entries.
        var drafts = listing.Summaries
            .Where(summary => summary.IsDraftOrLostItsExport)
            .OrderByDescending(summary => summary.CreatedAt)
            .Select(summary => new StudioDraftItem(
                summary.Id,
                summary.Name,
                DraftDetails(summary.CreatedAt, summary.SizeBytes),
                _studioTracker?.IsOpen(summary.Id) == true,
                note: string.Join(" ", new[]
                {
                    summary.ExportMissing ? StudioDraftItem.ExportMissingNote : null,
                    summary.TakeOf is { } take ? AppText.Format("StatsVMTakeNote", StudioProjectDisplay.Name(take.Name)) : null,
                }.OfType<string>()),
                canOpen: true,
                canSaveRecording: summary.HasScreenRecording,
                deleteNote: StudioProjectDisplay.DeletionNote(summary)))
            .Concat(listing.Unreadable
                .OrderByDescending(project => project.CreatedAt)
                .Select(project => new StudioDraftItem(
                    project.Id,
                    StudioDraftItem.UnreadableName,
                    DraftDetails(project.CreatedAt, project.SizeBytes),
                    _studioTracker?.IsOpen(project.Id) == true,
                    note: StudioDraftItem.UnreadableNote,
                    canOpen: false,
                    canSaveRecording: project.HasScreenRecording)))
            .ToList();

        var isSameList = drafts.Count == StudioDrafts.Count
            && drafts.Zip(StudioDrafts).All(pair => pair.First.IsSameDraft(pair.Second));
        if (isSameList)
        {
            for (var index = 0; index < drafts.Count; index++)
            {
                StudioDrafts[index].Details = drafts[index].Details;
                StudioDrafts[index].IsOpen = drafts[index].IsOpen;
            }
        }
        else
        {
            StudioDrafts.Clear();
            foreach (var draft in drafts)
            {
                // A copy that is under way belongs to the project, not to the row it was started from.
                draft.IsSavingRecording = _studioRecordingsBeingSaved.Contains(draft.Id);
                StudioDrafts.Add(draft);
            }
        }

        OnPropertyChanged(nameof(StudioDraftsVisibility));
    }

    private static string DraftDetails(DateTimeOffset createdAt, long sizeBytes) =>
        AppText.Format("PickerAccessibleDetails", createdAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), FormatFileSize(sizeBytes));

    // Raised on the UI thread, by a Studio window opening or having finished closing.
    private void OnStudioOpenProjectsChanged(object? sender, EventArgs e) => RefreshStudioProjectsIfShown();

    // Raised on a background thread. Clean up now refreshes by itself when it is done.
    private void OnStudioCleanupCompleted(object? sender, StudioCleanupResult e) =>
        _dispatcherQueue?.TryEnqueue(() =>
        {
            if (!_studioCleanupRunning)
            {
                RefreshStudioProjectsIfShown();
            }
        });

    private void RefreshStudioProjectsIfShown()
    {
        // Nothing to refresh until the Studio page has shown the numbers for the first time.
        if (!_closed && _studioStorageInitialization is not null)
        {
            _ = RefreshStudioStorageAsync();
        }
    }

    /// <summary>
    /// Deletes a draft and its recordings, off the UI thread, then refreshes the list and the
    /// storage numbers. A draft that is open in an editor is left alone.
    /// </summary>
    /// <returns>Null when the draft is gone or was left alone, otherwise a sentence saying why not.</returns>
    public async Task<string?> DeleteStudioDraftAsync(StudioDraftItem draft)
    {
        if (_studioProjects is null || _studioTracker?.IsOpen(draft.Id) == true)
        {
            return null;
        }

        string? error = null;
        try
        {
            await Task.Run(() => _studioProjects.Delete(draft.Id));
        }
        catch (Exception ex)
        {
            error = AppText.Format("StatsVMDeleteDraftError", ex.Message);
        }

        await RefreshStudioStorageAsync();
        return error;
    }

    /// <summary>
    /// Saves a row's screen recording as an ordinary video, in the folder and under the name any
    /// saved video gets. The project is left as it is. The copy is made off the UI thread. The
    /// row's button stays enabled meanwhile and says that it is busy
    /// (<see cref="StudioDraftItem.IsSavingRecording"/>); asked again then, this does nothing.
    /// </summary>
    /// <returns>
    /// The path of the video, or a sentence saying why there is none. Both are null when a copy
    /// of that recording was already under way.
    /// </returns>
    public async Task<(string? Path, string? Error)> SaveStudioScreenRecordingAsync(StudioDraftItem draft)
    {
        var id = draft.Id;
        var projects = _studioProjects;
        if (projects is null || !_studioRecordingsBeingSaved.Add(id))
        {
            return (null, null);
        }

        SetSavingStudioRecording(id, true);
        try
        {
            var path = await StudioScreenRecording.SaveAsync(
                projects,
                id,
                () => _storage.GenerateFilePath(CaptureType.Video));
            return (path, null);
        }
        catch (Exception ex)
        {
            return (null, AppText.Format("StatsVMSaveRecordingError", ex.Message));
        }
        finally
        {
            _studioRecordingsBeingSaved.Remove(id);
            SetSavingStudioRecording(id, false);
        }
    }

    // The list may have been filled again since the copy started, so the row is found by its project.
    private void SetSavingStudioRecording(string projectId, bool isSaving)
    {
        foreach (var row in StudioDrafts)
        {
            if (string.Equals(row.Id, projectId, StringComparison.Ordinal))
            {
                row.IsSavingRecording = isSaving;
            }
        }
    }

    /// <summary>
    /// Runs the Studio cleanup rules now, off the UI thread, then refreshes the storage numbers and
    /// reports the outcome in <see cref="StudioCleanupStatus"/>. A request made while one is already
    /// running is ignored.
    /// </summary>
    public async Task CleanUpStudioProjectsAsync()
    {
        if (_studioCleanupRunning || _studioCleanup is null)
        {
            return;
        }

        _studioCleanupRunning = true;
        StudioCleanupStatus = AppText.Get("StatsVMCleaning");
        try
        {
            var limit = _settings.GetStudioCleanupOptions().SizeCapBytes;
            var result = await _studioCleanup.RunAsync();
            await RefreshStudioStorageAsync();
            if (!_closed)
            {
                StudioCleanupStatus = result switch
                {
                    null => AppText.Get("StatsVMCleanupError"),
                    { DeletedProjectCount: 0 } => GetNothingRemovedStatus(limit),
                    _ => AppText.Count("StatsVMRemoved", result.DeletedProjectCount),
                };
            }
        }
        finally
        {
            _studioCleanupRunning = false;
        }
    }

    private string GetNothingRemovedStatus(long limit)
    {
        if (_studioStorageSummary is not { } summary || limit <= 0 || summary.TotalBytes <= limit)
        {
            return AppText.Get("StatsVMNoCleanup");
        }

        return summary.CountedBytes <= limit
            ? AppText.Get("StatsVMProtected")
            : AppText.Get("StatsVMKept");
    }

    private void ShowStudioStorage(StudioStorageSummary? summary)
    {
        _studioStorageSummary = summary;
        if (summary is null)
        {
            StudioStorageDisplay = AppText.Get("StatsVMReadStorageError");
            return;
        }

        var projects = AppText.Count("StatsVMProjects", summary.ProjectCount);
        var total = AppText.Format("PickerAccessibleDetails", projects, FormatFileSize(summary.TotalBytes));
        StudioStorageDisplay = summary.ProjectCount > 0 && _settings.StudioStorageCapGigabytes > 0
            ? AppText.Format("StatsVMStorageTotal", total) + "\n"
                + AppText.Format("StatsVMLimit", FormatFileSize(summary.CountedBytes), FormatFileSize(summary.ExcludedBytes))
            : total;
    }

    private void RestoreScalarSettings(SettingsSectionKind? kind = null)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            if (kind is null or SettingsSectionKind.General)
            {
                ThemeIndex = _settings.Theme switch
                {
                    AppTheme.Light => 1,
                    AppTheme.Dark => 2,
                    _ => 0,
                };
                ConfirmEditorEscape = _settings.ConfirmEditorEscape;
                RecentCapturesLimit = _settings.RecentCapturesLimit;
                LaunchAtLogin = _settings.LaunchAtLogin;
            }

            if (kind is null or SettingsSectionKind.FilesAndSaving)
            {
                UseDefaultSaveDirectories = _settings.UseDefaultSaveDirectories;
                ScreenshotSaveDirectory = _settings.ScreenshotSaveDirectory;
                VideoSaveDirectory = _settings.VideoSaveDirectory;
                GifSaveDirectory = _settings.GifSaveDirectory;
                StudioProjectFolder = _settings.StudioProjectFolder;
                FileNameTemplate = string.IsNullOrWhiteSpace(_settings.FileNameTemplate)
                    ? "TinyClips {date} at {time}"
                    : _settings.FileNameTemplate;
                ShowInExplorer = _settings.ShowInExplorer;
                ShowSaveNotifications = _settings.ShowSaveNotifications;
                WarnAboutCloudSyncedFolders = _settings.WarnAboutCloudSyncedFolders;
            }

            if (kind is null or SettingsSectionKind.CaptureBehavior)
            {
                ConfirmRegionSelectionAfterDragging = _settings.ConfirmRegionSelectionAfterDragging;
                ShowRegionCaptureInstructions = _settings.ShowRegionCaptureInstructions;
                RegionSlowPointerPercent = _settings.RegionSlowPointerPercent;
                ShowBrandingOverlay = _settings.ShowBrandingOverlay;
                IncludeTinyClipsInCapture = _settings.IncludeTinyClipsInCapture;
                MultiMonitorCaptureModeIndex = _settings.MultiMonitorCaptureMode switch
                {
                    MultiMonitorCaptureMode.UnderCursor => 1,
                    MultiMonitorCaptureMode.MainDisplay => 2,
                    _ => 0,
                };
            }

            if (kind is null or SettingsSectionKind.Studio)
            {
                StudioSourceRetentionDays = _settings.StudioSourceRetentionDays;
                StudioStorageCapGigabytes = _settings.StudioStorageCapGigabytes;
                StudioRevealAfterFirstSave = _settings.StudioRevealAfterFirstSave;
                StudioAskHowToStart = _settings.StudioAskHowToStart;
            }

            if (kind is null or SettingsSectionKind.Screenshot)
            {
                HasScreenshotOutputWarning = false;
                SaveScreenshotToDisk = _settings.SaveScreenshotToDisk;
                CopyScreenshotToClipboard = _settings.CopyScreenshotToClipboard;
                ScreenshotFormatIndex = _settings.ImageFormat switch
                {
                    ImageFormat.Png => 0,
                    ImageFormat.Webp => 2,
                    _ => 1,
                };
                ScreenshotScale = _settings.ScreenshotScale;
                ScreenshotPreviewModeIndex = (int)_settings.ScreenshotPreviewMode;
                ScreenshotPreviewTimeout = _settings.ScreenshotPreviewTimeout;
                JpegQuality = _settings.JpegQuality;
                ScreenshotCountdownEnabled = _settings.ScreenshotCountdownEnabled;
                ScreenshotCountdownDuration = _settings.ScreenshotCountdownDuration;
                ScreenshotFreezeBeforeSelecting = _settings.ScreenshotFreezeBeforeSelecting;
                ShowScreenshotEditor = _settings.ShowScreenshotEditor;
                var defaultToolIndex = Array.IndexOf(_screenshotEditorToolChoices, _settings.ScreenshotEditorDefaultTool.ToolbarTool());
                ScreenshotEditorDefaultToolIndex = defaultToolIndex >= 0
                    ? defaultToolIndex
                    : Array.IndexOf(_screenshotEditorToolChoices, EditTool.Background);
                ShowScreenshotCapturePicker = _settings.ShowScreenshotCapturePicker;
                ShowScreenshotCapturePickerAfterCapture = _settings.ShowScreenshotCapturePickerAfterCapture;
            }

            if (kind is null or SettingsSectionKind.Video)
            {
                CopyVideoToClipboard = _settings.CopyVideoToClipboard;
                VideoFrameRate = _settings.VideoFrameRate;
                KeepDisplayAwakeWhileRecording = _settings.KeepDisplayAwakeWhileRecording;
                UseGpuRecordingPipeline = _settings.UseGpuRecordingPipeline;
                VideoEncoderBackendIndex = _settings.VideoEncoderBackend == VideoEncoderBackend.SinkWriter ? 1 : 0;
                VideoCodecIndex = _settings.VideoCodec == VideoCodec.Hevc ? 1 : 0;
                RecordAudio = _settings.RecordAudio;
                RecordMicrophone = _settings.RecordMicrophone;
                MicrophoneLimiterEnabled = _settings.MicrophoneLimiterEnabled;
                AudioOffsetMilliseconds = _settings.AudioOffsetMilliseconds;

                _savedMicrophoneId = _settings.SelectedMicrophoneId ?? string.Empty;
                if (Microphones.Count > 0)
                {
                    SelectedMicrophone = Microphones.FirstOrDefault(device => device.Id == _savedMicrophoneId) ?? Microphones[0];
                }
                WebcamEnabled = _settings.WebcamEnabled;
                _savedWebcamId = _settings.SelectedWebcamId ?? string.Empty;
                if (Webcams.Count > 0)
                {
                    SelectedWebcam = Webcams.FirstOrDefault(device => device.Id == _savedWebcamId) ?? Webcams[0];
                }
                WebcamShapeIndex = _settings.WebcamShape switch
                {
                    WebcamShape.Rectangle => 0,
                    WebcamShape.RoundedRectangle => 1,
                    _ => 2,
                };
                WebcamSizePresetIndex = _settings.WebcamSizePreset switch
                {
                    WebcamSizePreset.Small => 0,
                    WebcamSizePreset.Large => 2,
                    _ => 1,
                };
                WebcamCornerPositionIndex = _settings.WebcamCornerPosition switch
                {
                    WebcamCornerPosition.TopLeft => 0,
                    WebcamCornerPosition.TopRight => 1,
                    WebcamCornerPosition.BottomLeft => 2,
                    _ => 3,
                };
                WebcamCornerRadius = _settings.WebcamCornerRadius ?? -1;

                VideoRecordingTimeLimitMinutes = _settings.VideoRecordingTimeLimitMinutes;
                VideoCountdownEnabled = _settings.VideoCountdownEnabled;
                VideoCountdownDuration = _settings.VideoCountdownDuration;
                ShowTrimmer = _settings.ShowTrimmer;
                ShowVideoCapturePicker = _settings.ShowVideoCapturePicker;
                ShowVideoCapturePickerAfterCapture = _settings.ShowVideoCapturePickerAfterCapture;
            }

            if (kind is null or SettingsSectionKind.Gif)
            {
                CopyGifToClipboard = _settings.CopyGifToClipboard;
                GifFrameRate = _settings.GifFrameRate;
                GifMaxWidth = _settings.GifMaxWidth;
                GifCountdownEnabled = _settings.GifCountdownEnabled;
                GifCountdownDuration = _settings.GifCountdownDuration;
                ShowGifTrimmer = _settings.ShowGifTrimmer;
                ShowGifCapturePicker = _settings.ShowGifCapturePicker;
                ShowGifCapturePickerAfterCapture = _settings.ShowGifCapturePickerAfterCapture;
            }

            if (kind is null or SettingsSectionKind.MouseClicks)
            {
                ShowMouseClicksInVideo = _settings.ShowMouseClickVisualsInVideo;
                ShowMouseClicksInGif = _settings.ShowMouseClickVisualsInGif;
                GifMouseClicksUseVideoSettings = _settings.GifMouseClicksUseVideoSettings;
                VideoMouseClickSize = _settings.VideoMouseClickSize;
                VideoMouseClickOpacity = _settings.VideoMouseClickOpacity;
                VideoMouseClickColorHex = _settings.VideoMouseClickColorHex;
                GifMouseClickSize = _settings.GifMouseClickSize;
                GifMouseClickOpacity = _settings.GifMouseClickOpacity;
                GifMouseClickColorHex = _settings.GifMouseClickColorHex;
            }

            if (kind is null or SettingsSectionKind.Teleprompter)
            {
                TeleprompterEnabled = _settings.TeleprompterEnabled;
                TeleprompterScrollSpeed = Math.Clamp(_settings.TeleprompterScrollSpeed, 10.0, 200.0);
                TeleprompterFontSizeIndex = (int)_settings.TeleprompterFontSize;
                TeleprompterPanelHeightIndex = (int)_settings.TeleprompterPanelHeight;
            }

        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private void InitializeSectionState(SettingsSectionKind kind)
    {
        if (_closed)
        {
            return;
        }

        var wasLoading = _loading;
        _loading = true;
        try
        {
            if (kind == SettingsSectionKind.Teleprompter)
            {
                if (!_teleprompterTranscriptInitialized)
                {
                    _teleprompterTranscriptInitialized = true;
                    try
                    {
                        _savedTeleprompterTranscript = _settings.GetTeleprompterTranscriptForEditing();
                        IsTeleprompterTranscriptLoaded = true;
                        TeleprompterTranscriptLoadError = null;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Unable to load the teleprompter transcript ({ex.GetType().Name}).");
                        TeleprompterTranscriptLoadError = AppText.Get("PromptReadError");
                    }
                }

                // An edit awaiting the debounce timer is newer than the persisted text.
                if (_savedTeleprompterTranscript is { } transcript)
                {
                    TeleprompterTranscript = _pendingTeleprompterTranscript ?? transcript;
                }
            }
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private async Task<string?> LoadMicrophonesAsync()
    {
        IsMicrophonesLoading = true;
        try
        {
            var microphones = await Task.Run(() => _audioDevices.GetMicrophones());
            if (_closed)
            {
                return null;
            }

            await RunOnOwnerThreadAsync(() => ApplyMicrophones(microphones));
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to enumerate microphones: {ex}");
            return _closed
                ? null
                : AppText.Get("VidPrefMicrophonesUnavailable");
        }
        finally
        {
            await RunOnOwnerThreadAsync(() => IsMicrophonesLoading = false);
        }
    }

    private async Task<string?> LoadWebcamsAsync()
    {
        IsWebcamsLoading = true;
        try
        {
            var webcams = await _webcamDevices.GetWebcamDevicesAsync();
            if (_closed)
            {
                return null;
            }

            await RunOnOwnerThreadAsync(() => ApplyWebcams(webcams));
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to enumerate webcams: {ex}");
            return _closed
                ? null
                : AppText.Get("VidPrefWebcamsUnavailable");
        }
        finally
        {
            await RunOnOwnerThreadAsync(() => IsWebcamsLoading = false);
        }
    }

    private async Task RunOnOwnerThreadAsync(Action apply)
    {
        if (_closed)
        {
            return;
        }

        if (_dispatcherQueue is null || _dispatcherQueue.HasThreadAccess)
        {
            apply();
            return;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    if (!_closed)
                    {
                        apply();
                    }
                    completion.SetResult(true);
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            }))
        {
            throw new InvalidOperationException("Unable to update Settings on the UI thread.");
        }

        await completion.Task;
    }

    private void ApplyMicrophones(IReadOnlyList<AudioInputDevice> microphones)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            SelectedMicrophone = null;
            Microphones.Clear();

            if (microphones.Count == 0)
            {
                Microphones.Add(new AudioInputDevice(string.Empty, AppText.Get("VidPrefSystemDefault")));
            }
            else
            {
                foreach (var mic in microphones)
                {
                    Microphones.Add(mic);
                }
            }

            SelectedMicrophone = Microphones.FirstOrDefault(m => m.Id == _savedMicrophoneId) ?? Microphones[0];
        }
        finally
        {
            IsMicrophonesLoading = false;
            _loading = wasLoading;
        }
    }

    private void ApplyWebcams(IReadOnlyList<WebcamDeviceInfo> webcams)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            Webcams.Clear();
            Webcams.Add(new WebcamDeviceInfo(string.Empty, AppText.Get("VidPrefSystemDefault")));

            foreach (var webcam in webcams)
            {
                Webcams.Add(webcam);
            }

            SelectedWebcam = Webcams.FirstOrDefault(device => device.Id == _savedWebcamId) ?? Webcams[0];
        }
        finally
        {
            IsWebcamsLoading = false;
            _loading = wasLoading;
        }
    }

    partial void OnThemeIndexChanged(int value)
    {
        if (IsPersistenceSuppressed(SettingsSectionKind.General))
        {
            return;
        }

        _settings.Theme = value switch
        {
            1 => AppTheme.Light,
            2 => AppTheme.Dark,
            _ => AppTheme.Default,
        };
        ThemeChanged?.Invoke();
    }

    partial void OnUseDefaultSaveDirectoriesChanged(bool value) =>
        Persist(SettingsSectionKind.FilesAndSaving, () => _settings.UseDefaultSaveDirectories = value);

    partial void OnScreenshotSaveDirectoryChanged(string value) =>
        Persist(SettingsSectionKind.FilesAndSaving, () => _settings.ScreenshotSaveDirectory = value);

    partial void OnVideoSaveDirectoryChanged(string value) =>
        Persist(SettingsSectionKind.FilesAndSaving, () => _settings.VideoSaveDirectory = value);

    partial void OnGifSaveDirectoryChanged(string value) =>
        Persist(SettingsSectionKind.FilesAndSaving, () => _settings.GifSaveDirectory = value);

    partial void OnFileNameTemplateChanged(string value) => Persist(SettingsSectionKind.FilesAndSaving, () => _settings.FileNameTemplate = value);

    partial void OnShowInExplorerChanged(bool value) => Persist(SettingsSectionKind.FilesAndSaving, () => _settings.ShowInExplorer = value);

    partial void OnShowSaveNotificationsChanged(bool value) => Persist(SettingsSectionKind.FilesAndSaving, () => _settings.ShowSaveNotifications = value);

    partial void OnWarnAboutCloudSyncedFoldersChanged(bool value) => Persist(SettingsSectionKind.FilesAndSaving, () => _settings.WarnAboutCloudSyncedFolders = value);

    partial void OnConfirmEditorEscapeChanged(bool value) => Persist(SettingsSectionKind.General, () => _settings.ConfirmEditorEscape = value);

    partial void OnConfirmRegionSelectionAfterDraggingChanged(bool value) =>
        Persist(SettingsSectionKind.CaptureBehavior, () => _settings.ConfirmRegionSelectionAfterDragging = value);

    partial void OnShowRegionCaptureInstructionsChanged(bool value) =>
        Persist(SettingsSectionKind.CaptureBehavior, () => _settings.ShowRegionCaptureInstructions = value);

    partial void OnRecentCapturesLimitChanged(double value)
    {
        if (IsPersistenceSuppressed(SettingsSectionKind.General))
        {
            return;
        }

        var saved = _settings.RecentCapturesLimit;
        var normalized = double.IsNaN(value) ? saved : (int)Math.Clamp(Math.Round(value), 5, 30);
        if (value != normalized)
        {
            RecentCapturesLimit = normalized;
        }
        else if (normalized != saved)
        {
            _settings.RecentCapturesLimit = normalized;
        }
    }

    partial void OnRegionSlowPointerPercentChanged(double value)
    {
        if (IsPersistenceSuppressed(SettingsSectionKind.CaptureBehavior))
        {
            return;
        }

        var saved = _settings.RegionSlowPointerPercent;
        var normalized = double.IsNaN(value)
            ? saved
            : (int)Math.Clamp(
                Math.Round(value),
                CaptureSettings.MinRegionSlowPointerPercent,
                CaptureSettings.MaxRegionSlowPointerPercent);
        if (value != normalized)
        {
            RegionSlowPointerPercent = normalized;
        }
        else if (normalized != saved)
        {
            _settings.RegionSlowPointerPercent = normalized;
        }
    }

    partial void OnLaunchAtLoginChanged(bool value)
    {
        if (IsPersistenceSuppressed(SettingsSectionKind.General) || _suppressLaunchAtLogin)
        {
            return;
        }

        _ = ApplyLaunchAtLoginAsync(value);
    }

    private Task ApplyLaunchAtLoginAsync(bool value)
    {
        var version = ++_launchAtLoginRequestVersion;
        return _launchAtLoginMutation = ApplyLaunchAtLoginAfterAsync(_launchAtLoginMutation, value, version);
    }

    private async Task ApplyLaunchAtLoginAfterAsync(Task previousMutation, bool value, int version)
    {
        // Consent may complete after a later toggle edit. Serialize OS mutations so the last
        // requested state is applied last, not merely displayed last.
        await previousMutation;
        if (_closed)
        {
            return;
        }

        await ReconcileLaunchAtLoginAsync(() => _launchAtLoginService.SetEnabledAsync(value), version);
    }

    private async Task RefreshLaunchAtLoginAsync()
    {
        var version = ++_launchAtLoginRequestVersion;
        await ReconcileLaunchAtLoginAsync(_launchAtLoginService.GetStateAsync, version);
    }

    private async Task ReconcileLaunchAtLoginAsync(Func<Task<LaunchAtLoginState>> readState, int version)
    {
        try
        {
            var state = await readState();
            await RunOnOwnerThreadAsync(() =>
            {
                if (version == _launchAtLoginRequestVersion)
                {
                    ApplyLaunchAtLoginState(state);
                }
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to reconcile launch at login ({ex.GetType().Name}).");
            await RunOnOwnerThreadAsync(() =>
            {
                if (version == _launchAtLoginRequestVersion)
                {
                    LaunchAtLoginNote = AppText.Get("GeneralLoginError");
                }
            });
        }
    }

    private void ApplyLaunchAtLoginState(LaunchAtLoginState state)
    {
        var enabled = state.IsOn();

        // Reflect OS truth without re-triggering the change handler.
        _suppressLaunchAtLogin = true;
        try
        {
            LaunchAtLogin = enabled;
        }
        finally
        {
            _suppressLaunchAtLogin = false;
        }

        // The app can only flip the toggle when Windows hasn't locked it.
        LaunchAtLoginToggleEnabled = state.CanChange();

        LaunchAtLoginNote = state switch
        {
            LaunchAtLoginState.DisabledByUser => AppText.Get("GeneralLoginDisabled"),
            LaunchAtLoginState.DisabledByPolicy => AppText.Get("GeneralLoginBlocked"),
            LaunchAtLoginState.EnabledByPolicy => AppText.Get("GeneralLoginRequired"),
            LaunchAtLoginState.Unavailable => AppText.Get("GeneralLoginUnavailable"),
            _ => string.Empty,
        };

        // Keep the persisted mirror aligned with the real state.
        _settings.LaunchAtLogin = enabled;
    }

    partial void OnCopyVideoToClipboardChanged(bool value) => Persist(SettingsSectionKind.Video, () => _settings.CopyVideoToClipboard = value);

    partial void OnCopyGifToClipboardChanged(bool value) => Persist(SettingsSectionKind.Gif, () => _settings.CopyGifToClipboard = value);

    partial void OnMultiMonitorCaptureModeIndexChanged(int value) => Persist(SettingsSectionKind.CaptureBehavior, () => _settings.MultiMonitorCaptureMode = value switch
    {
        1 => MultiMonitorCaptureMode.UnderCursor,
        2 => MultiMonitorCaptureMode.MainDisplay,
        _ => MultiMonitorCaptureMode.Picker,
    });

    partial void OnScreenshotFormatIndexChanged(int value) =>
        Persist(SettingsSectionKind.Screenshot, () => _settings.ImageFormat = value switch
        {
            0 => ImageFormat.Png,
            2 => ImageFormat.Webp,
            _ => ImageFormat.Jpeg,
        });

    partial void OnScreenshotScaleChanged(double value) => Persist(SettingsSectionKind.Screenshot, () => _settings.ScreenshotScale = (int)Math.Round(value));

    partial void OnScreenshotPreviewModeIndexChanged(int value) => Persist(SettingsSectionKind.Screenshot, () =>
    {
        if (!Enum.IsDefined((ScreenshotPreviewMode)value))
        {
            ScreenshotPreviewModeIndex = (int)_settings.ScreenshotPreviewMode;
            return;
        }
        _settings.ScreenshotPreviewMode = (ScreenshotPreviewMode)value;
        ScreenshotPreviewChanged?.Invoke();
    });

    partial void OnScreenshotPreviewTimeoutChanged(double value)
    {
        if (double.IsNaN(value))
        {
            ScreenshotPreviewTimeout = _settings.ScreenshotPreviewTimeout;
            return;
        }
        Persist(SettingsSectionKind.Screenshot, () => _settings.ScreenshotPreviewTimeout = (int)Math.Round(value));
    }

    partial void OnJpegQualityChanged(double value) => Persist(SettingsSectionKind.Screenshot, () => _settings.JpegQuality = value);

    partial void OnScreenshotCountdownEnabledChanged(bool value) => Persist(SettingsSectionKind.Screenshot, () => _settings.ScreenshotCountdownEnabled = value);

    partial void OnScreenshotCountdownDurationChanged(double value) =>
        Persist(SettingsSectionKind.Screenshot, () => _settings.ScreenshotCountdownDuration = (int)Math.Round(value));

    partial void OnScreenshotFreezeBeforeSelectingChanged(bool value) =>
        Persist(SettingsSectionKind.Screenshot, () => _settings.ScreenshotFreezeBeforeSelecting = value);

    partial void OnScreenshotEditorDefaultToolIndexChanged(int value) =>
        Persist(SettingsSectionKind.Screenshot, () => _settings.ScreenshotEditorDefaultTool =
            value >= 0 && value < _screenshotEditorToolChoices.Length
                ? _screenshotEditorToolChoices[value]
                : EditTool.Background);


    partial void OnShowScreenshotCapturePickerChanged(bool value) =>
        Persist(SettingsSectionKind.Screenshot, () =>
        {
            _settings.ShowScreenshotCapturePicker = value;
            if (!value)
            {
                ShowScreenshotCapturePickerAfterCapture = false;
            }
        });

    partial void OnShowScreenshotCapturePickerAfterCaptureChanged(bool value)
    {
        if (value && !ShowScreenshotCapturePicker)
        {
            ShowScreenshotCapturePickerAfterCapture = false;
            return;
        }

        Persist(SettingsSectionKind.Screenshot, () => _settings.ShowScreenshotCapturePickerAfterCapture = value);
    }

    partial void OnVideoFrameRateChanged(double value) => Persist(SettingsSectionKind.Video, () => _settings.VideoFrameRate = (int)Math.Round(value));

    partial void OnKeepDisplayAwakeWhileRecordingChanged(bool value) =>
        Persist(SettingsSectionKind.Video, () => _settings.KeepDisplayAwakeWhileRecording = value);

    partial void OnUseGpuRecordingPipelineChanged(bool value) =>
        Persist(SettingsSectionKind.Video, () => _settings.UseGpuRecordingPipeline = value);

    partial void OnVideoEncoderBackendIndexChanged(int value) =>
        Persist(SettingsSectionKind.Video, () => _settings.VideoEncoderBackend = value == 1 ? VideoEncoderBackend.SinkWriter : VideoEncoderBackend.Transcoder);

    partial void OnVideoCodecIndexChanged(int value) =>
        Persist(SettingsSectionKind.Video, () => _settings.VideoCodec = value == 1 ? VideoCodec.Hevc : VideoCodec.H264);

    partial void OnRecordAudioChanged(bool value) => Persist(SettingsSectionKind.Video, () => _settings.RecordAudio = value);

    partial void OnRecordMicrophoneChanged(bool value) => Persist(SettingsSectionKind.Video, () => _settings.RecordMicrophone = value);

    partial void OnMicrophoneLimiterEnabledChanged(bool value) => Persist(SettingsSectionKind.Video, () => _settings.MicrophoneLimiterEnabled = value);

    partial void OnAudioOffsetMillisecondsChanged(double value)
    {
        // NumberBox reports NaN when its text is cleared; treat that as "no offset".
        if (double.IsNaN(value))
        {
            AudioOffsetMilliseconds = 0;
            return;
        }

        Persist(SettingsSectionKind.Video, () => _settings.AudioOffsetMilliseconds = (int)Math.Round(value));
    }

    partial void OnSelectedMicrophoneChanged(AudioInputDevice? value) =>
        Persist(SettingsSectionKind.Video, () =>
        {
            _savedMicrophoneId = value?.Id ?? string.Empty;
            _settings.SelectedMicrophoneId = _savedMicrophoneId;
        });

    partial void OnWebcamEnabledChanged(bool value) => Persist(SettingsSectionKind.Video, () => _settings.WebcamEnabled = value);

    partial void OnSelectedWebcamChanged(WebcamDeviceInfo? value) =>
        Persist(SettingsSectionKind.Video, () =>
        {
            _savedWebcamId = value?.Id ?? string.Empty;
            _settings.SelectedWebcamId = _savedWebcamId;
        });

    partial void OnWebcamShapeIndexChanged(int value) => Persist(SettingsSectionKind.Video, () => _settings.WebcamShape = value switch
    {
        0 => WebcamShape.Rectangle,
        1 => WebcamShape.RoundedRectangle,
        _ => WebcamShape.Circle,
    });

    partial void OnWebcamSizePresetIndexChanged(int value) => Persist(SettingsSectionKind.Video, () => _settings.WebcamSizePreset = value switch
    {
        0 => WebcamSizePreset.Small,
        2 => WebcamSizePreset.Large,
        _ => WebcamSizePreset.Medium,
    });

    partial void OnWebcamCornerPositionIndexChanged(int value) => Persist(SettingsSectionKind.Video, () => _settings.WebcamCornerPosition = value switch
    {
        0 => WebcamCornerPosition.TopLeft,
        1 => WebcamCornerPosition.TopRight,
        2 => WebcamCornerPosition.BottomLeft,
        _ => WebcamCornerPosition.BottomRight,
    });

    partial void OnWebcamCornerRadiusChanged(double value) =>
        Persist(SettingsSectionKind.Video, () => _settings.WebcamCornerRadius = value < 0 ? null : value);

    partial void OnVideoRecordingTimeLimitMinutesChanged(double value) =>
        Persist(SettingsSectionKind.Video, () => _settings.VideoRecordingTimeLimitMinutes = (int)Math.Round(value));

    partial void OnVideoCountdownEnabledChanged(bool value) => Persist(SettingsSectionKind.Video, () => _settings.VideoCountdownEnabled = value);

    partial void OnVideoCountdownDurationChanged(double value) =>
        Persist(SettingsSectionKind.Video, () => _settings.VideoCountdownDuration = (int)Math.Round(value));

    partial void OnShowTrimmerChanged(bool value) => Persist(SettingsSectionKind.Video, () => _settings.ShowTrimmer = value);

    partial void OnStudioSourceRetentionDaysChanged(double value)
    {
        // NumberBox reports NaN when its text is cleared; put the saved value back.
        if (double.IsNaN(value))
        {
            StudioSourceRetentionDays = _settings.StudioSourceRetentionDays;
            return;
        }

        Persist(SettingsSectionKind.Studio, () => _settings.StudioSourceRetentionDays = (int)Math.Round(value));
    }

    partial void OnStudioProjectFolderChanged(string value) =>
        Persist(SettingsSectionKind.FilesAndSaving, () => _settings.StudioProjectFolder = value);

    partial void OnStudioRevealAfterFirstSaveChanged(bool value) =>
        Persist(SettingsSectionKind.Studio, () => _settings.StudioRevealAfterFirstSave = value);

    partial void OnStudioAskHowToStartChanged(bool value) =>
        Persist(SettingsSectionKind.Studio, () => _settings.StudioAskHowToStart = value);

    partial void OnStudioStorageCapGigabytesChanged(double value)
    {
        if (double.IsNaN(value))
        {
            StudioStorageCapGigabytes = _settings.StudioStorageCapGigabytes;
            return;
        }

        Persist(SettingsSectionKind.Studio, () => _settings.StudioStorageCapGigabytes = (int)Math.Round(value));
        if (_studioStorageSummary is not null)
        {
            ShowStudioStorage(_studioStorageSummary);
        }
    }

    partial void OnShowVideoCapturePickerChanged(bool value) =>
        Persist(SettingsSectionKind.Video, () =>
        {
            _settings.ShowVideoCapturePicker = value;
            if (!value)
            {
                ShowVideoCapturePickerAfterCapture = false;
            }
        });

    partial void OnShowVideoCapturePickerAfterCaptureChanged(bool value)
    {
        if (value && !ShowVideoCapturePicker)
        {
            ShowVideoCapturePickerAfterCapture = false;
            return;
        }

        Persist(SettingsSectionKind.Video, () => _settings.ShowVideoCapturePickerAfterCapture = value);
    }

    partial void OnGifFrameRateChanged(double value) => Persist(SettingsSectionKind.Gif, () => _settings.GifFrameRate = value);

    partial void OnGifMaxWidthChanged(double value) => Persist(SettingsSectionKind.Gif, () => _settings.GifMaxWidth = (int)Math.Round(value));

    partial void OnGifCountdownEnabledChanged(bool value) => Persist(SettingsSectionKind.Gif, () => _settings.GifCountdownEnabled = value);

    partial void OnGifCountdownDurationChanged(double value) =>
        Persist(SettingsSectionKind.Gif, () => _settings.GifCountdownDuration = (int)Math.Round(value));

    partial void OnShowGifTrimmerChanged(bool value) => Persist(SettingsSectionKind.Gif, () => _settings.ShowGifTrimmer = value);

    partial void OnShowGifCapturePickerChanged(bool value) =>
        Persist(SettingsSectionKind.Gif, () =>
        {
            _settings.ShowGifCapturePicker = value;
            if (!value)
            {
                ShowGifCapturePickerAfterCapture = false;
            }
        });

    partial void OnShowGifCapturePickerAfterCaptureChanged(bool value)
    {
        if (value && !ShowGifCapturePicker)
        {
            ShowGifCapturePickerAfterCapture = false;
            return;
        }

        Persist(SettingsSectionKind.Gif, () => _settings.ShowGifCapturePickerAfterCapture = value);
    }

    partial void OnShowMouseClicksInVideoChanged(bool value) => Persist(SettingsSectionKind.MouseClicks, () => _settings.ShowMouseClickVisualsInVideo = value);

    partial void OnShowMouseClicksInGifChanged(bool value) => Persist(SettingsSectionKind.MouseClicks, () => _settings.ShowMouseClickVisualsInGif = value);

    partial void OnGifMouseClicksUseVideoSettingsChanged(bool value) => Persist(SettingsSectionKind.MouseClicks, () =>
    {
        _settings.GifMouseClicksUseVideoSettings = value;
        OnPropertyChanged(nameof(GifMouseClickPreviewColorHex));
    });

    partial void OnVideoMouseClickSizeChanged(double value) => Persist(SettingsSectionKind.MouseClicks, () => _settings.VideoMouseClickSize = value);

    partial void OnVideoMouseClickOpacityChanged(double value) => Persist(SettingsSectionKind.MouseClicks, () => _settings.VideoMouseClickOpacity = value);

    partial void OnVideoMouseClickColorHexChanged(string value) => Persist(SettingsSectionKind.MouseClicks, () =>
    {
        _settings.VideoMouseClickColorHex = value;
        if (_settings.GifMouseClicksUseVideoSettings)
        {
            _settings.GifMouseClickColorHex = value;
            OnPropertyChanged(nameof(GifMouseClickPreviewColorHex));
        }
    });

    partial void OnGifMouseClickSizeChanged(double value) => Persist(SettingsSectionKind.MouseClicks, () => _settings.GifMouseClickSize = value);

    partial void OnGifMouseClickOpacityChanged(double value) => Persist(SettingsSectionKind.MouseClicks, () => _settings.GifMouseClickOpacity = value);

    partial void OnGifMouseClickColorHexChanged(string value) => Persist(SettingsSectionKind.MouseClicks, () => _settings.GifMouseClickColorHex = value);

    partial void OnShowBrandingOverlayChanged(bool value) => Persist(SettingsSectionKind.CaptureBehavior, () => _settings.ShowBrandingOverlay = value);

    partial void OnIncludeTinyClipsInCaptureChanged(bool value) => Persist(SettingsSectionKind.CaptureBehavior, () => _settings.IncludeTinyClipsInCapture = value);

    partial void OnTeleprompterEnabledChanged(bool value) => Persist(SettingsSectionKind.Teleprompter, () => _settings.TeleprompterEnabled = value);

    partial void OnTeleprompterTranscriptChanged(string value)
    {
        if (IsPersistenceSuppressed(SettingsSectionKind.Teleprompter))
        {
            return;
        }

        AcceptTeleprompterTranscript(value);
    }

    /// <summary>Applies an imported transcript as an intentional mutation, not a binding write-back.</summary>
    public void ImportTeleprompterTranscript(string transcript)
    {
        if (_closed)
        {
            return;
        }

        var wasLoading = _loading;
        _loading = true;
        try
        {
            TeleprompterTranscript = transcript;
            AcceptTeleprompterTranscript(transcript);
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private void AcceptTeleprompterTranscript(string value)
    {
        _savedTeleprompterTranscript = value;
        _teleprompterTranscriptInitialized = true;
        IsTeleprompterTranscriptLoaded = true;
        TeleprompterTranscriptLoadError = null;
        _pendingTeleprompterTranscript = value;
        if (_teleprompterTranscriptSaveScheduler is null)
        {
            PersistPendingTeleprompterTranscript();
            return;
        }

        _teleprompterTranscriptSaveScheduler.Restart(PersistPendingTeleprompterTranscript);
    }

    partial void OnTeleprompterScrollSpeedChanged(double value) => Persist(SettingsSectionKind.Teleprompter, () => _settings.TeleprompterScrollSpeed = value);

    partial void OnTeleprompterFontSizeIndexChanged(int value) => Persist(SettingsSectionKind.Teleprompter, () =>
    {
        _settings.TeleprompterFontSize = ToTeleprompterDisplaySize(value);
        TeleprompterDisplayChanged?.Invoke();
    });

    partial void OnTeleprompterPanelHeightIndexChanged(int value) => Persist(SettingsSectionKind.Teleprompter, () =>
    {
        _settings.TeleprompterPanelHeight = ToTeleprompterDisplaySize(value);
        TeleprompterDisplayChanged?.Invoke();
    });

    partial void OnAnalyticsRangeIndexChanged(int value)
    {
        if (_loading)
        {
            return;
        }

        RefreshAnalytics();
    }

    partial void OnShowScreenshotsInChartChanged(bool value) =>
        RefreshAnalyticsChartOrKeepSeriesSelected(value, () => ShowScreenshotsInChart = true);

    partial void OnShowVideosInChartChanged(bool value) =>
        RefreshAnalyticsChartOrKeepSeriesSelected(value, () => ShowVideosInChart = true);

    partial void OnShowGifsInChartChanged(bool value) =>
        RefreshAnalyticsChartOrKeepSeriesSelected(value, () => ShowGifsInChart = true);

    private void SetScreenshotOutput(ref bool current, bool value, ScreenshotOutput output, string propertyName)
    {
        if (_refreshingScreenshotOutputs)
        {
            return;
        }

        if (IsPersistenceSuppressed(SettingsSectionKind.Screenshot))
        {
            SetProperty(ref current, value, propertyName);
            return;
        }

        if (current == value)
        {
            RefreshScreenshotOutputs();
            return;
        }

        var accepted = ScreenshotOutputPolicy.TrySet(_settings, output, value);
        HasScreenshotOutputWarning = !accepted;
        RefreshScreenshotOutputs();
        if (!accepted)
        {
            OnPropertyChanged(propertyName);
        }
    }

    private void RefreshScreenshotOutputs()
    {
        var save = _settings.SaveScreenshotToDisk;
        var copy = _settings.CopyScreenshotToClipboard;
        var editor = _settings.ShowScreenshotEditor;
        _refreshingScreenshotOutputs = true;
        try
        {
            SetProperty(ref _saveScreenshotToDisk, save, nameof(SaveScreenshotToDisk));
            SetProperty(ref _copyScreenshotToClipboard, copy, nameof(CopyScreenshotToClipboard));
            SetProperty(ref _showScreenshotEditor, editor, nameof(ShowScreenshotEditor));
        }
        finally
        {
            _refreshingScreenshotOutputs = false;
        }
    }

    private void Persist(SettingsSectionKind kind, Action apply)
    {
        if (IsPersistenceSuppressed(kind))
        {
            return;
        }

        apply();
    }

    /// <summary>
    /// Resets every setting to its default value and reloads all bound properties so the
    /// Settings window immediately reflects the restored state.
    /// </summary>
    public void ResetAllSettings()
    {
        if (_closed)
        {
            return;
        }

        _settings.ResetToDefaults();
        _teleprompterTranscriptSaveScheduler?.Stop();
        _pendingTeleprompterTranscript = null;
        _savedTeleprompterTranscript = string.Empty;
        _teleprompterTranscriptInitialized = true;
        TeleprompterTranscriptLoadError = null;
        IsTeleprompterTranscriptLoaded = true;
        RestoreScalarSettings();
        InitializeSectionState(SettingsSectionKind.Teleprompter);
        ThemeChanged?.Invoke();
        // Restoration runs under the _loading guard, so the per-property persistence callbacks (and
        // their live notifications) are suppressed; tell an active overlay explicitly.
        TeleprompterDisplayChanged?.Invoke();
        _ = ApplyLaunchAtLoginAsync(_settings.LaunchAtLogin);
    }

    public void ResetAnalytics()
    {
        _analytics.Clear();
        RefreshAnalytics();
    }

    /// <summary>Builds a shareable plain-text summary of capture activity for the selected range.</summary>
    public string BuildAnalyticsSummaryText()
    {
        var rangeDays = AnalyticsRangeIndex == 1 ? 30 : 7;

        var lines = new List<string>
        {
            AppText.Count("StatsVMActivity", rangeDays),
            $"📸 {AppText.Count("StatsVMScreenshots", AnalyticsScreenshotTotal)}",
            $"🎥 {AppText.Count("StatsVMVideos", AnalyticsVideoTotal)}",
            $"🎞️ {AppText.Count("StatsVMGifs", AnalyticsGifTotal)}",
        };

        var busiestWeekday = _analytics.GetBusiestWeekday(rangeDays);
        if (busiestWeekday is not null)
        {
            lines.Add(AppText.Format("StatsVMBusiestDay", DateTimeFormatInfo.CurrentInfo.GetDayName(busiestWeekday.Weekday),
                AppText.Count("StatsVMCaptures", busiestWeekday.Count)));
        }

        var mostActiveHour = _analytics.GetMostActiveHour();
        if (mostActiveHour is not null)
        {
            lines.Add(AppText.Format("StatsVMActiveHour", FormatHourLabel(mostActiveHour.Hour)));
        }

        lines.Add(AppText.Format("StatsVMLifetime", AppText.Count("StatsVMCaptures", LifetimeCaptureTotal)));

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Copies the current analytics summary text to the clipboard.</summary>
    public Task CopyAnalyticsSummaryAsync() => ClipboardService.CopyTextAsync(BuildAnalyticsSummaryText());

    private void RefreshAnalyticsChartOrKeepSeriesSelected(bool value, Action keepSeriesSelected)
    {
        if (!value && !ShowScreenshotsInChart && !ShowVideosInChart && !ShowGifsInChart)
        {
            keepSeriesSelected();
            return;
        }

        RefreshAnalyticsChartOnly();
    }

    /// <summary>Re-renders just the chart bar heights/visibility for the active range
    /// without updating totals, lifetime counts, or insight summaries.</summary>
    private void RefreshAnalyticsChartOnly()
    {
        var rangeDays = AnalyticsRangeIndex == 1 ? 30 : 7;
        ApplyChartDays(_analytics.GetDailyCounts(rangeDays), rangeDays);
    }

    private void RefreshAnalytics()
    {
        var rangeDays = AnalyticsRangeIndex == 1 ? 30 : 7;
        var dailyCounts = _analytics.GetDailyCounts(rangeDays);

        ApplyChartDays(dailyCounts, rangeDays);

        AnalyticsScreenshotTotal = dailyCounts.Sum(day => day.ScreenshotCount);
        AnalyticsVideoTotal = dailyCounts.Sum(day => day.VideoCount);
        AnalyticsGifTotal = dailyCounts.Sum(day => day.GifCount);
        AnalyticsCaptureTotal = AnalyticsScreenshotTotal + AnalyticsVideoTotal + AnalyticsGifTotal;

        var lifetime = _analytics.GetLifetimeTotals();
        LifetimeScreenshotTotal = lifetime.ScreenshotCount;
        LifetimeVideoTotal = lifetime.VideoCount;
        LifetimeGifTotal = lifetime.GifCount;
        LifetimeCaptureTotal = lifetime.TotalCount;

        RefreshInsights(rangeDays);
    }

    private void ApplyChartDays(IReadOnlyList<DailyCaptureAnalytics> dailyCounts, int rangeDays)
    {
        const double chartHeight = 200.0;
        var selectedDate = SelectedAnalyticsDay?.Date;
        var culture = CultureInfo.CurrentCulture;
        var dateFormat = culture.Name is "" or "en-US" ? "ddd, MMM d" : "D";

        int VisibleCount(DailyCaptureAnalytics day) =>
            (ShowScreenshotsInChart ? day.ScreenshotCount : 0) +
            (ShowVideosInChart ? day.VideoCount : 0) +
            (ShowGifsInChart ? day.GifCount : 0);

        AnalyticsChartMaximum = dailyCounts.Count == 0 ? 0 : dailyCounts.Max(VisibleCount);
        var maxTotal = Math.Max(1, AnalyticsChartMaximum);

        AnalyticsDays.Clear();
        for (var index = 0; index < dailyCounts.Count; index++)
        {
            var day = dailyCounts[index];
            AnalyticsDays.Add(new CaptureAnalyticsDayViewModel(
                dateLabel: rangeDays == 7
                    ? day.Date.ToString("ddd", culture)
                    : index % 5 == 0 || index == dailyCounts.Count - 1
                        ? day.Date.ToString("%d", culture)
                        : string.Empty,
                fullDateLabel: day.Date.ToString(dateFormat, culture),
                screenshotCount: day.ScreenshotCount,
                videoCount: day.VideoCount,
                gifCount: day.GifCount,
                screenshotHeight: ShowScreenshotsInChart ? chartHeight * day.ScreenshotCount / maxTotal : 0,
                videoHeight: ShowVideosInChart ? chartHeight * day.VideoCount / maxTotal : 0,
                gifHeight: ShowGifsInChart ? chartHeight * day.GifCount / maxTotal : 0)
            {
                Date = day.Date,
            });
        }

        SelectedAnalyticsDay = AnalyticsDays.FirstOrDefault(day => day.Date == selectedDate)
            ?? AnalyticsDays.LastOrDefault();
    }

    private void RefreshInsights(int rangeDays)
    {
        const double breakdownHeight = 100.0;
        var selectedWeekday = SelectedWeekday?.Weekday;
        var selectedHour = SelectedHour?.Hour;
        var dates = DateTimeFormatInfo.CurrentInfo;

        var weekdayTotals = _analytics.GetWeekdayTotals(rangeDays);
        var maxWeekdayCount = Math.Max(1, weekdayTotals.Count == 0 ? 0 : weekdayTotals.Max(w => w.Count));
        var busiestWeekday = _analytics.GetBusiestWeekday(rangeDays);

        WeekdayBreakdown.Clear();
        foreach (var weekday in weekdayTotals)
        {
            WeekdayBreakdown.Add(new WeekdayBreakdownViewModel(
                dayLabel: dates.GetAbbreviatedDayName(weekday.Weekday),
                fullDayLabel: dates.GetDayName(weekday.Weekday),
                count: weekday.Count,
                height: breakdownHeight * weekday.Count / maxWeekdayCount,
                isBusiest: busiestWeekday is not null && weekday.Weekday == busiestWeekday.Weekday)
            {
                Weekday = weekday.Weekday,
            });
        }

        BusiestWeekdayLabel = busiestWeekday is null
            ? AppText.Get("StatsVMEmptyRange")
            : AppText.Format("StatsVMPeak", dates.GetDayName(busiestWeekday.Weekday), AppText.Count("StatsVMCaptures", busiestWeekday.Count));
        SelectedWeekday = WeekdayBreakdown.FirstOrDefault(day => day.Weekday == selectedWeekday)
            ?? WeekdayBreakdown.FirstOrDefault(day => day.IsBusiest)
            ?? WeekdayBreakdown.FirstOrDefault();

        var hourlyTotals = _analytics.GetHourlyTotals();
        var maxHourCount = Math.Max(1, hourlyTotals.Count == 0 ? 0 : hourlyTotals.Max(h => h.Count));
        var mostActiveHour = _analytics.GetMostActiveHour();

        HourlyBreakdown.Clear();
        foreach (var hour in hourlyTotals)
        {
            HourlyBreakdown.Add(new HourBreakdownViewModel(
                hourLabel: FormatHourLabel(hour.Hour),
                axisLabel: hour.Hour % 6 == 0 || hour.Hour == 23
                    ? hour.Hour.ToString("00", CultureInfo.CurrentCulture)
                    : string.Empty,
                count: hour.Count,
                height: breakdownHeight * hour.Count / maxHourCount,
                isBusiest: mostActiveHour is not null && hour.Hour == mostActiveHour.Hour)
            {
                Hour = hour.Hour,
            });
        }

        MostActiveHourLabel = mostActiveHour is null
            ? AppText.Get("StatsVMNoCaptures")
            : AppText.Format("StatsVMPeak", FormatHourLabel(mostActiveHour.Hour), AppText.Count("StatsVMCaptures", mostActiveHour.Count));
        SelectedHour = HourlyBreakdown.FirstOrDefault(hour => hour.Hour == selectedHour)
            ?? HourlyBreakdown.FirstOrDefault(hour => hour.IsBusiest)
            ?? HourlyBreakdown.FirstOrDefault();
    }

    private static string FormatHourLabel(int hour)
    {
        var date = DateTime.Today.AddHours(hour);
        var pattern = DateTimeFormatInfo.CurrentInfo.ShortTimePattern;
        var compact = CultureInfo.CurrentCulture.Name.Length == 0
            || (pattern.StartsWith('h') && pattern.EndsWith("tt", StringComparison.Ordinal));
        return date.ToString(compact ? "h tt" : "t", CultureInfo.CurrentCulture);
    }
}

public sealed class CaptureAnalyticsDayViewModel
{
    public CaptureAnalyticsDayViewModel(
        string dateLabel,
        string fullDateLabel,
        int screenshotCount,
        int videoCount,
        int gifCount,
        double screenshotHeight,
        double videoHeight,
        double gifHeight)
    {
        DateLabel = dateLabel;
        FullDateLabel = fullDateLabel;
        ScreenshotCount = screenshotCount;
        VideoCount = videoCount;
        GifCount = gifCount;
        ScreenshotHeight = screenshotHeight;
        VideoHeight = videoHeight;
        GifHeight = gifHeight;
    }

    internal DateTime Date { get; init; }
    public string DateLabel { get; }
    public string FullDateLabel { get; }
    public int ScreenshotCount { get; }
    public int VideoCount { get; }
    public int GifCount { get; }
    public double ScreenshotHeight { get; }
    public double VideoHeight { get; }
    public double GifHeight { get; }
    public int TotalCount => ScreenshotCount + VideoCount + GifCount;

    public string AccessibilitySummary => AppText.Format("StatsVMDayDetails", FullDateLabel,
        AppText.Count("StatsVMCaptures", TotalCount), AppText.Count("StatsVMScreenshots", ScreenshotCount),
        AppText.Count("StatsVMVideos", VideoCount), AppText.Count("StatsVMGifs", GifCount));
}

/// <summary>A single day-of-week bar in the "busiest day" insights breakdown.</summary>
public sealed class WeekdayBreakdownViewModel
{
    public WeekdayBreakdownViewModel(string dayLabel, string fullDayLabel, int count, double height, bool isBusiest)
    {
        DayLabel = dayLabel;
        FullDayLabel = fullDayLabel;
        Count = count;
        Height = height;
        IsBusiest = isBusiest;
    }

    internal DayOfWeek Weekday { get; init; }
    public string DayLabel { get; }
    public string FullDayLabel { get; }
    public int Count { get; }
    public double Height { get; }
    public bool IsBusiest { get; }

    /// <summary>Full opacity for the busiest bar, dimmed for all others.</summary>
    public double BarOpacity => IsBusiest ? 1.0 : 0.65;

    public string AccessibilitySummary => AppText.Format("StatsVMWeekdayDetails", FullDayLabel, AppText.Count("StatsVMCaptures", Count));
}

/// <summary>A single hour-of-day bar in the "most active hour" insights breakdown (all-time).</summary>
public sealed class HourBreakdownViewModel
{
    public HourBreakdownViewModel(string hourLabel, string axisLabel, int count, double height, bool isBusiest)
    {
        HourLabel = hourLabel;
        AxisLabel = axisLabel;
        Count = count;
        Height = height;
        IsBusiest = isBusiest;
    }

    internal int Hour { get; init; }
    public string HourLabel { get; }
    public string AxisLabel { get; }
    public int Count { get; }
    public double Height { get; }
    public bool IsBusiest { get; }

    /// <summary>Full opacity for the busiest bar, dimmed for all others.</summary>
    public double BarOpacity => IsBusiest ? 1.0 : 0.65;

    public string AccessibilitySummary => AppText.Format("StatsVMHourDetails", HourLabel, AppText.Count("StatsVMCaptures", Count));
}
