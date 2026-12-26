using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Services;

public sealed class CaptureSettings : ICaptureSettings
{
    public const double DefaultTeleprompterScrollSpeed = 20.0;

    private const string StudioDefaultStyleIdKey = "studioDefaultStyleId";
    private const string LegacyStudioDefaultLookKey = "studioDefaultLook";
    private const string ScreenshotEditorDefaultToolKey = "screenshotEditorDefaultTool";
    private const string ScreenshotEditorDefaultToolMigrationKey = "screenshotEditorDefaultToolBackgroundMigration";

    private readonly ISettingsService _settings;
    private readonly IClipAnalyticsService? _analytics;

    public CaptureSettings(ISettingsService settings, IClipAnalyticsService? analytics = null)
    {
        _settings = settings;
        _analytics = analytics;
        if (!_settings.Get("studioPreviewEnabled", true))
        {
            // Studio used to suspend cleanup while disabled. Preserve those sources on upgrade.
            _settings.Set("studioSourceRetentionDays", 0);
            _settings.Set("studioStorageCapGigabytes", 0);
            _settings.Set("studioPreviewEnabled", true);
        }

        if (_settings.Get("screenshotPreviewMode", string.Empty).Length == 0 &&
            _settings.Get<bool?>("showScreenshotPreview", null) is { } enabled)
        {
            ScreenshotPreviewMode = enabled ? ScreenshotPreviewMode.Always : ScreenshotPreviewMode.Never;
        }

        MigrateLegacySaveDirectory();
        MigrateScreenshotEditorDefaultTool();
    }

    public string SaveDirectory
    {
        get => _settings.SaveDirectory;
        set => _settings.SaveDirectory = value;
    }

    public bool UseDefaultSaveDirectories
    {
        get => _settings.Get("useDefaultSaveDirectories", true);
        set => _settings.Set("useDefaultSaveDirectories", value);
    }

    public string ScreenshotSaveDirectory
    {
        get => _settings.Get("screenshotSaveDirectory", DefaultSaveDirectory(CaptureType.Screenshot));
        set => _settings.Set("screenshotSaveDirectory", value);
    }

    public string VideoSaveDirectory
    {
        get => _settings.Get("videoSaveDirectory", DefaultSaveDirectory(CaptureType.Video));
        set => _settings.Set("videoSaveDirectory", value);
    }

    public string GifSaveDirectory
    {
        get => _settings.Get("gifSaveDirectory", DefaultSaveDirectory(CaptureType.Gif));
        set => _settings.Set("gifSaveDirectory", value);
    }

    /// <summary>
    /// The folder created under Pictures and Videos. Tiny Clips Nightly sets its own at startup so its
    /// captures stay apart from the release app's.
    /// </summary>
    public static string DefaultFolderName { get; set; } = "TinyClips";

    public static string DefaultSaveDirectory(CaptureType type)
    {
        var folder = type == CaptureType.Screenshot
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        }

        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = AppContext.BaseDirectory;
        }

        return Path.Combine(folder, DefaultFolderName);
    }

    public AppTheme Theme
    {
        get => _settings.Theme;
        set => _settings.Theme = value;
    }

    public bool SaveScreenshotToDisk
    {
        // The legacy saveImmediatelyScreenshot setting was not used by Windows captures.
        get => _settings.Get("saveScreenshotToDisk", true);
        set => _settings.Set("saveScreenshotToDisk", value);
    }

    public bool CopyScreenshotToClipboard
    {
        get => _settings.Get("copyScreenshotToClipboard", true);
        set => _settings.Set("copyScreenshotToClipboard", value);
    }

    public bool CopyVideoToClipboard
    {
        get => _settings.Get("copyVideoToClipboard", false);
        set => _settings.Set("copyVideoToClipboard", value);
    }

    public bool CopyGifToClipboard
    {
        get => _settings.Get("copyGifToClipboard", false);
        set => _settings.Set("copyGifToClipboard", value);
    }

    public bool ShowInExplorer
    {
        get => _settings.Get("showInExplorer", false);
        set => _settings.Set("showInExplorer", value);
    }

    public bool ShowSaveNotifications
    {
        get => _settings.Get("showSaveNotifications", false);
        set => _settings.Set("showSaveNotifications", value);
    }

    public bool WarnAboutCloudSyncedFolders
    {
        get => _settings.Get("warnAboutCloudSyncedFolders", true);
        set => _settings.Set("warnAboutCloudSyncedFolders", value);
    }

    public bool LegacyUploadcareCredentialsRemoved
    {
        get => _settings.Get("legacyUploadcareCredentialsRemoved", false);
        set => _settings.Set("legacyUploadcareCredentialsRemoved", value);
    }

    public bool LaunchAtLogin
    {
        get => _settings.Get("launchAtLogin", false);
        set => _settings.Set("launchAtLogin", value);
    }

    public bool ReopenPickerAfterCapture
    {
        get => _settings.Get("reopenPickerAfterCapture", false);
        set => _settings.Set("reopenPickerAfterCapture", value);
    }

    public string FileNameTemplate
    {
        get => _settings.Get("fileNameTemplate", "TinyClips {date} at {time}");
        set => _settings.Set("fileNameTemplate", value);
    }

    public int RecentCapturesLimit
    {
        get => Math.Clamp(_settings.Get("recentCapturesLimit", 10), 5, 30);
        set
        {
            var next = Math.Clamp(value, 5, 30);
            var changed = RecentCapturesLimit != next;
            _settings.Set("recentCapturesLimit", next);
            if (changed)
            {
                RecentCapturesLimitChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public event EventHandler? RecentCapturesLimitChanged;

    public double GifFrameRate
    {
        get => _settings.Get("gifFrameRate", 10.0);
        set => _settings.Set("gifFrameRate", value);
    }

    public int GifMaxWidth
    {
        get => _settings.Get("gifMaxWidth", 640);
        set => _settings.Set("gifMaxWidth", value);
    }

    public int VideoFrameRate
    {
        get => _settings.Get("videoFrameRate", 30);
        set => _settings.Set("videoFrameRate", value);
    }

    public bool UseGpuRecordingPipeline
    {
        get => _settings.Get("useGpuRecordingPipeline", true);
        set => _settings.Set("useGpuRecordingPipeline", value);
    }

    public VideoEncoderBackend VideoEncoderBackend
    {
        get => string.Equals(_settings.Get("videoEncoderBackend", "sinkWriter"), "transcoder", StringComparison.OrdinalIgnoreCase)
            ? VideoEncoderBackend.Transcoder
            : VideoEncoderBackend.SinkWriter;
        set => _settings.Set("videoEncoderBackend", value == VideoEncoderBackend.SinkWriter ? "sinkWriter" : "transcoder");
    }

    public VideoCodec VideoCodec
    {
        get => string.Equals(_settings.Get("videoCodec", "h264"), "hevc", StringComparison.OrdinalIgnoreCase)
            ? VideoCodec.Hevc
            : VideoCodec.H264;
        set => _settings.Set("videoCodec", value == VideoCodec.Hevc ? "hevc" : "h264");
    }

    public StudioExportResolution StudioExportResolution
    {
        get => StudioExportPresets.TryParseResolution(_settings.Get("studioExportResolution", string.Empty), out var resolution)
            ? resolution
            : StudioExportChoice.Default.Resolution;
        set
        {
            var changed = StudioExportResolution != value;
            _settings.Set("studioExportResolution", StudioExportPresets.Id(value));
            if (changed)
            {
                StudioExportResolutionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public event EventHandler? StudioExportResolutionChanged;

    public StudioExportQuality StudioExportQuality
    {
        get => StudioExportPresets.TryParseQuality(_settings.Get("studioExportQuality", string.Empty), out var quality)
            ? quality
            : StudioExportChoice.Default.Quality;
        set => _settings.Set("studioExportQuality", StudioExportPresets.Id(value));
    }

    public StudioAudioExportFormat StudioAudioExportFormat
    {
        get => StudioAudioExportPresets.TryParseFormat(_settings.Get("studioAudioExportFormat", string.Empty), out var format)
            ? format
            : StudioAudioExportFormat.M4a;
        set => _settings.Set("studioAudioExportFormat", StudioAudioExportPresets.Id(value));
    }

    public StudioExportQuality StudioAudioExportQuality
    {
        get => StudioExportPresets.TryParseQuality(_settings.Get("studioAudioExportQuality", string.Empty), out var quality)
            ? quality
            : StudioExportQuality.High;
        set => _settings.Set("studioAudioExportQuality", StudioExportPresets.Id(value));
    }

    public StudioDemoKitPreset DemoKitPreset
    {
        get => new StudioDemoKitPreset(
            (StudioDemoKitOutputs)_settings.Get("demoKitOutputs", (int)StudioDemoKitPreset.Default.Outputs),
            _settings.Get("demoKitLimitMb", StudioDemoKitPreset.Default.LimitMb),
            (TinyClips.Core.Editing.GifFitPriority)_settings.Get("demoKitFit", (int)StudioDemoKitPreset.Default.FitPriority),
            (StudioCaptionFormat)_settings.Get("demoKitCaptionFormat", (int)StudioDemoKitPreset.Default.CaptionFormat)).Normalize();
        set
        {
            var preset = value.Normalize();
            _settings.Set("demoKitOutputs", (int)preset.Outputs);
            _settings.Set("demoKitLimitMb", preset.LimitMb);
            _settings.Set("demoKitFit", (int)preset.FitPriority);
            _settings.Set("demoKitCaptionFormat", (int)preset.CaptionFormat);
        }
    }

    /// <summary>Version string (e.g. "1.8.0.0") of the last "What's new" the user has seen; empty if never.</summary>
    public string LastSeenWhatsNewVersion
    {
        get => _settings.Get("lastSeenWhatsNewVersion", string.Empty);
        set => _settings.Set("lastSeenWhatsNewVersion", value ?? string.Empty);
    }

    public bool KeepDisplayAwakeWhileRecording
    {
        get => _settings.Get("keepDisplayAwakeWhileRecording", true);
        set => _settings.Set("keepDisplayAwakeWhileRecording", value);
    }

    public bool ShowMouseClickVisualsInVideo
    {
        get => _settings.Get("showMouseClickVisualsInVideo", false);
        set => _settings.Set("showMouseClickVisualsInVideo", value);
    }

    public bool ShowMouseClickVisualsInGif
    {
        get => _settings.Get("showMouseClickVisualsInGif", false);
        set => _settings.Set("showMouseClickVisualsInGif", value);
    }

    public bool StudioShowClickHighlights
    {
        get => _settings.Get("studioShowClickHighlights", ShowMouseClickVisualsInVideo);
        set => _settings.Set("studioShowClickHighlights", value);
    }

    public bool GifMouseClicksUseVideoSettings
    {
        get => _settings.Get("gifMouseClicksUseVideoSettings", false);
        set => _settings.Set("gifMouseClicksUseVideoSettings", value);
    }

    public string VideoMouseClickColorHex
    {
        get => _settings.Get("videoMouseClickColorHex", "#0A84FF");
        set => _settings.Set("videoMouseClickColorHex", value);
    }

    public double VideoMouseClickSize
    {
        get => _settings.Get("videoMouseClickSize", 40.0);
        set => _settings.Set("videoMouseClickSize", value);
    }

    public double VideoMouseClickStrokeWidth
    {
        get => _settings.Get("videoMouseClickStrokeWidth", 3.0);
        set => _settings.Set("videoMouseClickStrokeWidth", value);
    }

    public double VideoMouseClickOpacity
    {
        get => _settings.Get("videoMouseClickOpacity", 0.85);
        set => _settings.Set("videoMouseClickOpacity", value);
    }

    public double VideoMouseClickDuration
    {
        get => _settings.Get("videoMouseClickDuration", 0.45);
        set => _settings.Set("videoMouseClickDuration", value);
    }

    public string GifMouseClickColorHex
    {
        get => _settings.Get("gifMouseClickColorHex", "#0A84FF");
        set => _settings.Set("gifMouseClickColorHex", value);
    }

    public double GifMouseClickSize
    {
        get => _settings.Get("gifMouseClickSize", 40.0);
        set => _settings.Set("gifMouseClickSize", value);
    }

    public double GifMouseClickStrokeWidth
    {
        get => _settings.Get("gifMouseClickStrokeWidth", 3.0);
        set => _settings.Set("gifMouseClickStrokeWidth", value);
    }

    public double GifMouseClickOpacity
    {
        get => _settings.Get("gifMouseClickOpacity", 0.85);
        set => _settings.Set("gifMouseClickOpacity", value);
    }

    public double GifMouseClickDuration
    {
        get => _settings.Get("gifMouseClickDuration", 0.45);
        set => _settings.Set("gifMouseClickDuration", value);
    }

    public bool ShowTrimmer
    {
        get => _settings.Get("showTrimmer", true);
        set => _settings.Set("showTrimmer", value);
    }

    public string StudioCaptionModelId
    {
        get => (TinyClips.Core.Studio.Transcription.StudioCaptionModels.Find(_settings.Get("studioCaptionModel", string.Empty))
            ?? TinyClips.Core.Studio.Transcription.StudioCaptionModels.Default).Id;
        set => _settings.Set("studioCaptionModel", value);
    }

    public const int DefaultStudioSourceRetentionDays = 30;
    public const int MinStudioSourceRetentionDays = 0;
    public const int MaxStudioSourceRetentionDays = 365;

    public int StudioSourceRetentionDays
    {
        get => Math.Clamp(
            _settings.Get("studioSourceRetentionDays", DefaultStudioSourceRetentionDays),
            MinStudioSourceRetentionDays,
            MaxStudioSourceRetentionDays);
        set => _settings.Set(
            "studioSourceRetentionDays",
            Math.Clamp(value, MinStudioSourceRetentionDays, MaxStudioSourceRetentionDays));
    }

    public const int DefaultStudioStorageCapGigabytes = 10;
    public const int MinStudioStorageCapGigabytes = 0;
    public const int MaxStudioStorageCapGigabytes = 500;

    public int StudioStorageCapGigabytes
    {
        get => Math.Clamp(
            _settings.Get("studioStorageCapGigabytes", DefaultStudioStorageCapGigabytes),
            MinStudioStorageCapGigabytes,
            MaxStudioStorageCapGigabytes);
        set => _settings.Set(
            "studioStorageCapGigabytes",
            Math.Clamp(value, MinStudioStorageCapGigabytes, MaxStudioStorageCapGigabytes));
    }

    public string? StudioDefaultStyleId
    {
        get => _settings.Get(StudioDefaultStyleIdKey, string.Empty).Trim() is { Length: > 0 } id ? id : null;
        set => _settings.Set(StudioDefaultStyleIdKey, value?.Trim() ?? string.Empty);
    }

    public string? LegacyStudioDefaultLook
    {
        get => _settings.Get(LegacyStudioDefaultLookKey, string.Empty) is { Length: > 0 } text ? text : null;
        set => _settings.Set(LegacyStudioDefaultLookKey, value ?? string.Empty);
    }

    public string StudioProjectFolder
    {
        get => _settings.Get("studioProjectFolder", string.Empty);
        set => _settings.Set("studioProjectFolder", value ?? string.Empty);
    }

    public bool StudioRevealAfterFirstSave
    {
        get => _settings.Get("studioRevealAfterFirstSave", false);
        set => _settings.Set("studioRevealAfterFirstSave", value);
    }

    public bool StudioAskHowToStart
    {
        get => _settings.Get("studioAskHowToStart", true);
        set => _settings.Set("studioAskHowToStart", value);
    }

    public const double MinStudioPlanPaneWidth = 280;
    public const double MaxStudioPlanPaneWidth = 560;
    public const double DefaultStudioPlanPaneWidth = 360;

    public double StudioPlanPaneWidth
    {
        get => ClampStudioPlanPaneWidth(_settings.Get("studioPlanPaneWidth", DefaultStudioPlanPaneWidth));
        set => _settings.Set("studioPlanPaneWidth", ClampStudioPlanPaneWidth(value));
    }

    private static double ClampStudioPlanPaneWidth(double width) =>
        double.IsFinite(width)
            ? Math.Clamp(width, MinStudioPlanPaneWidth, MaxStudioPlanPaneWidth)
            : DefaultStudioPlanPaneWidth;

    public bool RecordAudio
    {
        get => _settings.Get("recordAudio", false);
        set => _settings.Set("recordAudio", value);
    }

    public bool RecordMicrophone
    {
        get => _settings.Get("recordMicrophone", false);
        set => _settings.Set("recordMicrophone", value);
    }

    public string SelectedMicrophoneId
    {
        get => _settings.Get("selectedMicrophoneID", string.Empty);
        set => _settings.Set("selectedMicrophoneID", value);
    }

    public bool MicrophoneLimiterEnabled
    {
        get => _settings.Get("microphoneLimiterEnabled", true);
        set => _settings.Set("microphoneLimiterEnabled", value);
    }

    public const int MaxAudioOffsetMilliseconds = 500;

    public int AudioOffsetMilliseconds
    {
        get => Math.Clamp(_settings.Get("audioOffsetMilliseconds", 0), -MaxAudioOffsetMilliseconds, MaxAudioOffsetMilliseconds);
        set => _settings.Set("audioOffsetMilliseconds", Math.Clamp(value, -MaxAudioOffsetMilliseconds, MaxAudioOffsetMilliseconds));
    }

    public bool WebcamEnabled
    {
        get => _settings.Get("webcamEnabled", false);
        set => _settings.Set("webcamEnabled", value);
    }

    public string SelectedWebcamId
    {
        get => _settings.Get("selectedWebcamID", string.Empty);
        set => _settings.Set("selectedWebcamID", value);
    }

    public WebcamShape WebcamShape
    {
        get => ParseWebcamShape(_settings.Get("webcamShape", "circle"));
        set => _settings.Set("webcamShape", ToPersistedWebcamShape(value));
    }

    public WebcamSizePreset WebcamSizePreset
    {
        get => ParseWebcamSizePreset(_settings.Get("webcamSize", "medium"));
        set => _settings.Set("webcamSize", ToPersistedWebcamSizePreset(value));
    }

    public WebcamCornerPosition WebcamCornerPosition
    {
        get => ParseWebcamCornerPosition(_settings.Get("webcamCorner", "bottomRight"));
        set => _settings.Set("webcamCorner", ToPersistedWebcamCornerPosition(value));
    }

    public double? WebcamCornerRadius
    {
        get
        {
            var persisted = _settings.Get("webcamCornerRadius", -1.0);
            return persisted < 0 ? null : persisted;
        }
        set => _settings.Set("webcamCornerRadius", value ?? -1.0);
    }

    public bool ShowScreenshotEditor
    {
        get => _settings.Get("showScreenshotEditor", true);
        set => _settings.Set("showScreenshotEditor", value);
    }

    public bool ScreenshotEditorNativeSize
    {
        get => _settings.Get("screenshotEditorNativeSize", false);
        set => _settings.Set("screenshotEditorNativeSize", value);
    }

    public bool ScreenshotEditorExpandCanvasForAnnotations
    {
        get => _settings.Get("screenshotEditorExpandCanvasForAnnotations", true);
        set => _settings.Set("screenshotEditorExpandCanvasForAnnotations", value);
    }

    public EditTool ScreenshotEditorDefaultTool
    {
        get
        {
            var persisted = _settings.Get(ScreenshotEditorDefaultToolKey, EditTool.Background.ToString());
            return Enum.TryParse<EditTool>(persisted, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : EditTool.Background;
        }
        set => _settings.Set(
            ScreenshotEditorDefaultToolKey,
            Enum.IsDefined(value) ? value.ToString() : EditTool.Background.ToString());
    }

    public ScreenshotShapeDefaults ScreenshotEditorShapeDefaults
    {
        get
        {
            ShapeGeometry.TryParseSettingId(_settings.Get("screenshotEditorShapeKind", ShapeKind.Rectangle.SettingId()), out var kind);
            var options = ShapeOptions.Resolve(
                _settings.Get("screenshotEditorStarPoints", ShapeOptions.DefaultStarPoints),
                _settings.Get("screenshotEditorStarInnerRatio", ShapeOptions.DefaultStarInnerRatio),
                _settings.Get("screenshotEditorPolygonSides", ShapeOptions.DefaultPolygonSides));
            var radius = _settings.Get("screenshotEditorRectangleCornerRadius", 0.0);
            return new ScreenshotShapeDefaults(kind, options,
                double.IsFinite(radius) ? Math.Clamp(radius, 0, ShapeGeometry.MaximumCornerRadius) : 0);
        }
        set
        {
            _settings.Set("screenshotEditorShapeKind", value.Kind.SettingId());
            _settings.Set("screenshotEditorStarPoints", value.Options.StarPoints);
            _settings.Set("screenshotEditorStarInnerRatio", value.Options.StarInnerRatio);
            _settings.Set("screenshotEditorPolygonSides", value.Options.PolygonSides);
            _settings.Set("screenshotEditorRectangleCornerRadius", value.CornerRadius);
        }
    }

    private const string ScreenshotEditorToolDefaultsKey = "screenshotEditorToolDefaults";

    public ScreenshotLookTools ReadScreenshotEditorToolDefaults()
    {
        var text = _settings is ILargeTextSettingsService large
            ? large.GetLargeTextForEditing(ScreenshotEditorToolDefaultsKey, string.Empty)
            : _settings.Get(ScreenshotEditorToolDefaultsKey, string.Empty);
        if (text.Length > 0) return ScreenshotLookCatalog.DecodeToolDefaults(text);
        var shapes = ScreenshotEditorShapeDefaults;
        return ScreenshotLookTools.Default with { Shapes = shapes.Options, Radius = shapes.CornerRadius };
    }

    public void RememberScreenshotEditorToolDefaults(ScreenshotLookTools before, ScreenshotLookTools after)
    {
        var saved = ReadScreenshotEditorToolDefaults();
        var next = saved.RememberChanges(before, after);
        if (saved == next) return;
        var text = ScreenshotLookCatalog.EncodeToolDefaults(next);
        if (_settings is ILargeTextSettingsService large) large.SetLargeTextForEditing(ScreenshotEditorToolDefaultsKey, text);
        else _settings.Set(ScreenshotEditorToolDefaultsKey, text);
    }

    public bool ConfirmEditorEscape
    {
        get => _settings.Get("confirmEditorEscape", true);
        set => _settings.Set("confirmEditorEscape", value);
    }

    public bool ShowGifTrimmer
    {
        get => _settings.Get("showGifTrimmer", true);
        set => _settings.Set("showGifTrimmer", value);
    }

    public bool SaveImmediatelyScreenshot
    {
        get => _settings.Get("saveImmediatelyScreenshot", true);
        set => _settings.Set("saveImmediatelyScreenshot", value);
    }

    public bool SaveImmediatelyVideo
    {
        get => _settings.Get("saveImmediatelyVideo", true);
        set => _settings.Set("saveImmediatelyVideo", value);
    }

    public bool SaveImmediatelyGif
    {
        get => _settings.Get("saveImmediatelyGif", true);
        set => _settings.Set("saveImmediatelyGif", value);
    }

    public bool ShowScreenshotCapturePicker
    {
        get => _settings.Get("showScreenshotCapturePicker", true);
        set
        {
            _settings.Set("showScreenshotCapturePicker", value);
            if (!value)
            {
                ShowScreenshotCapturePickerAfterCapture = false;
            }
        }
    }

    public bool ShowScreenshotCapturePickerAfterCapture
    {
        get => _settings.Get("showScreenshotCapturePickerAfterCapture", false);
        set => _settings.Set("showScreenshotCapturePickerAfterCapture", value && ShowScreenshotCapturePicker);
    }

    public bool ShowVideoCapturePicker
    {
        get => _settings.Get("showVideoCapturePicker", true);
        set
        {
            _settings.Set("showVideoCapturePicker", value);
            if (!value)
            {
                ShowVideoCapturePickerAfterCapture = false;
            }
        }
    }

    public bool ShowVideoCapturePickerAfterCapture
    {
        get => _settings.Get("showVideoCapturePickerAfterCapture", false);
        set => _settings.Set("showVideoCapturePickerAfterCapture", value && ShowVideoCapturePicker);
    }

    public bool ShowGifCapturePicker
    {
        get => _settings.Get("showGifCapturePicker", true);
        set
        {
            _settings.Set("showGifCapturePicker", value);
            if (!value)
            {
                ShowGifCapturePickerAfterCapture = false;
            }
        }
    }

    public bool ShowGifCapturePickerAfterCapture
    {
        get => _settings.Get("showGifCapturePickerAfterCapture", false);
        set => _settings.Set("showGifCapturePickerAfterCapture", value && ShowGifCapturePicker);
    }

    public string ScreenshotFormat
    {
        get => _settings.Get("screenshotFormat", "jpg");
        set => _settings.Set("screenshotFormat", value);
    }

    public int ScreenshotScale
    {
        get => _settings.Get("screenshotScale", 100);
        set => _settings.Set("screenshotScale", value);
    }

    public ScreenshotPreviewMode ScreenshotPreviewMode
    {
        get => _settings.Get("screenshotPreviewMode", ScreenshotPreviewMode.WhenNoEditor);
        set => _settings.Set("screenshotPreviewMode", value.ToString());
    }

    public int ScreenshotPreviewTimeout
    {
        get => Math.Clamp(_settings.Get("screenshotPreviewTimeout", 10), 5, 60);
        set => _settings.Set("screenshotPreviewTimeout", Math.Clamp(value, 5, 60));
    }

    public double JpegQuality
    {
        get => _settings.Get("jpegQuality", 0.85);
        set => _settings.Set("jpegQuality", value);
    }

    public bool VideoCountdownEnabled
    {
        get => _settings.Get("videoCountdownEnabled", true);
        set => _settings.Set("videoCountdownEnabled", value);
    }

    public int VideoCountdownDuration
    {
        get => _settings.Get("videoCountdownDuration", 3);
        set => _settings.Set("videoCountdownDuration", value);
    }

    public int VideoRecordingTimeLimitMinutes
    {
        get => _settings.Get("videoRecordingTimeLimitMinutes", 0);
        set => _settings.Set("videoRecordingTimeLimitMinutes", value);
    }

    public bool GifCountdownEnabled
    {
        get => _settings.Get("gifCountdownEnabled", true);
        set => _settings.Set("gifCountdownEnabled", value);
    }

    public int GifCountdownDuration
    {
        get => _settings.Get("gifCountdownDuration", 3);
        set => _settings.Set("gifCountdownDuration", value);
    }

    public bool ScreenshotCountdownEnabled
    {
        get => _settings.Get("screenshotCountdownEnabled", false);
        set => _settings.Set("screenshotCountdownEnabled", value);
    }

    public int ScreenshotCountdownDuration
    {
        get => _settings.Get("screenshotCountdownDuration", 3);
        set => _settings.Set("screenshotCountdownDuration", value);
    }

    public bool ScreenshotFreezeBeforeSelecting
    {
        get => _settings.Get("screenshotFreezeBeforeSelecting", false);
        set => _settings.Set("screenshotFreezeBeforeSelecting", value);
    }

    public bool HasCompletedOnboarding
    {
        get => _settings.Get("hasCompletedOnboarding", false);
        set => _settings.Set("hasCompletedOnboarding", value);
    }

    public MultiMonitorCaptureMode MultiMonitorCaptureMode
    {
        get
        {
            var persisted = _settings.Get("multiMonitorCaptureMode", string.Empty);
            if (string.IsNullOrWhiteSpace(persisted))
            {
                // Back-compat with the previous boolean toggle.
                return _settings.Get("alwaysCaptureMainDisplay", false)
                    ? MultiMonitorCaptureMode.MainDisplay
                    : MultiMonitorCaptureMode.Picker;
            }

            return Enum.TryParse<MultiMonitorCaptureMode>(persisted, ignoreCase: true, out var parsed)
                ? parsed
                : MultiMonitorCaptureMode.Picker;
        }
        set => _settings.Set("multiMonitorCaptureMode", value.ToString());
    }

    public bool ShowRegionIndicator
    {
        get => _settings.Get("showRegionIndicator", true);
        set => _settings.Set("showRegionIndicator", value);
    }

    public bool RegionMagnifierEnabled
    {
        get => _settings.Get("regionMagnifierEnabled", false);
        set => _settings.Set("regionMagnifierEnabled", value);
    }

    public bool ConfirmRegionSelectionAfterDragging
    {
        get => _settings.Get("confirmRegionSelectionAfterDragging", false);
        set => _settings.Set("confirmRegionSelectionAfterDragging", value);
    }

    public bool ShowRegionCaptureInstructions
    {
        get => _settings.Get("showRegionCaptureInstructions", true);
        set => _settings.Set("showRegionCaptureInstructions", value);
    }

    public const int MinRegionSlowPointerPercent = 5;
    public const int MaxRegionSlowPointerPercent = 50;
    public const int DefaultRegionSlowPointerPercent = 12;

    public int RegionSlowPointerPercent
    {
        get => Math.Clamp(
            _settings.Get("regionSlowPointerPercent", DefaultRegionSlowPointerPercent),
            MinRegionSlowPointerPercent, MaxRegionSlowPointerPercent);
        set => _settings.Set(
            "regionSlowPointerPercent",
            Math.Clamp(value, MinRegionSlowPointerPercent, MaxRegionSlowPointerPercent));
    }

    public string RegionAspectRatio
    {
        get => Capture.RegionDragGeometry.AspectRatio(_settings.Get("regionAspectRatio", "1:1")).Id;
        set => _settings.Set("regionAspectRatio", Capture.RegionDragGeometry.AspectRatio(value).Id);
    }

    public bool IncludeTinyClipsInCapture
    {
        get => _settings.Get("includeTinyClipsInCapture", false);
        set
        {
            var changed = IncludeTinyClipsInCapture != value;
            _settings.Set("includeTinyClipsInCapture", value);
            if (changed)
            {
                IncludeTinyClipsInCaptureChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public event EventHandler? IncludeTinyClipsInCaptureChanged;

    public bool ShowBrandingOverlay
    {
        get => _settings.Get("showBrandingOverlay", false);
        set => _settings.Set("showBrandingOverlay", value);
    }

    public bool TeleprompterEnabled
    {
        get => _settings.Get("teleprompterEnabled", false);
        set => _settings.Set("teleprompterEnabled", value);
    }

    public string TeleprompterTranscript
    {
        get => _settings is ILargeTextSettingsService largeTextSettings
            ? largeTextSettings.GetLargeText("teleprompterTranscript", string.Empty)
            : _settings.Get("teleprompterTranscript", string.Empty);
        set
        {
            if (_settings is ILargeTextSettingsService largeTextSettings)
            {
                largeTextSettings.SetLargeText("teleprompterTranscript", value);
            }
            else
            {
                _settings.Set("teleprompterTranscript", value);
            }
        }
    }

    public string GetTeleprompterTranscriptForEditing() =>
        _settings is ILargeTextSettingsService largeTextSettings
            ? largeTextSettings.GetLargeTextForEditing("teleprompterTranscript", string.Empty)
            : _settings.Get("teleprompterTranscript", string.Empty);

    public double TeleprompterScrollSpeed
    {
        get => _settings.Get("teleprompterScrollSpeed", DefaultTeleprompterScrollSpeed);
        set => _settings.Set("teleprompterScrollSpeed", value);
    }

    public TeleprompterDisplaySize TeleprompterFontSize
    {
        get => ParseTeleprompterDisplaySize(_settings.Get("teleprompterFontSize", "medium"));
        set => _settings.Set("teleprompterFontSize", ToPersistedTeleprompterDisplaySize(value));
    }

    public TeleprompterDisplaySize TeleprompterPanelHeight
    {
        get => ParseTeleprompterDisplaySize(_settings.Get("teleprompterPanelHeight", "medium"));
        set => _settings.Set("teleprompterPanelHeight", ToPersistedTeleprompterDisplaySize(value));
    }

    public double TeleprompterPosX
    {
        get => _settings.Get("teleprompterPosX", -1.0);
        set => _settings.Set("teleprompterPosX", value);
    }

    public double TeleprompterPosY
    {
        get => _settings.Get("teleprompterPosY", -1.0);
        set => _settings.Set("teleprompterPosY", value);
    }

    public string TeleprompterMonitorDeviceName
    {
        get => _settings.Get("teleprompterMonitorDeviceName", string.Empty);
        set => _settings.Set("teleprompterMonitorDeviceName", value);
    }

    public int ScreenshotHotKeyCode
    {
        get => _settings.Get("screenshotHotKeyCode", 53);
        set => _settings.Set("screenshotHotKeyCode", value);
    }

    public int ScreenshotHotKeyModifiers
    {
        get => _settings.Get("screenshotHotKeyModifiers", 6);
        set => _settings.Set("screenshotHotKeyModifiers", value);
    }

    public int VideoHotKeyCode
    {
        get => _settings.Get("videoHotKeyCode", 0);
        set => _settings.Set("videoHotKeyCode", value);
    }

    public int VideoHotKeyModifiers
    {
        get => _settings.Get("videoHotKeyModifiers", 0);
        set => _settings.Set("videoHotKeyModifiers", value);
    }

    public int StudioRecordingHotKeyCode
    {
        get => _settings.Get("studioRecordingHotKeyCode", 0);
        set => _settings.Set("studioRecordingHotKeyCode", value);
    }

    public int StudioRecordingHotKeyModifiers
    {
        get => _settings.Get("studioRecordingHotKeyModifiers", 0);
        set => _settings.Set("studioRecordingHotKeyModifiers", value);
    }

    public int GifHotKeyCode
    {
        get => _settings.Get("gifHotKeyCode", 0);
        set => _settings.Set("gifHotKeyCode", value);
    }

    public int GifHotKeyModifiers
    {
        get => _settings.Get("gifHotKeyModifiers", 0);
        set => _settings.Set("gifHotKeyModifiers", value);
    }

    public int OcrHotKeyCode
    {
        get => _settings.Get("ocrHotKeyCode", 0);
        set => _settings.Set("ocrHotKeyCode", value);
    }

    public int OcrHotKeyModifiers
    {
        get => _settings.Get("ocrHotKeyModifiers", 0);
        set => _settings.Set("ocrHotKeyModifiers", value);
    }

    public int PickScreenColorHotKeyCode
    {
        get => _settings.Get("pickScreenColorHotKeyCode", 0);
        set => _settings.Set("pickScreenColorHotKeyCode", value);
    }

    public int PickScreenColorHotKeyModifiers
    {
        get => _settings.Get("pickScreenColorHotKeyModifiers", 0);
        set => _settings.Set("pickScreenColorHotKeyModifiers", value);
    }

    public int ScreenshotRegionHotKeyCode
    {
        get => _settings.Get("screenshotRegionHotKeyCode", 0);
        set => _settings.Set("screenshotRegionHotKeyCode", value);
    }

    public int ScreenshotRegionHotKeyModifiers
    {
        get => _settings.Get("screenshotRegionHotKeyModifiers", 0);
        set => _settings.Set("screenshotRegionHotKeyModifiers", value);
    }

    public int ScreenshotWindowHotKeyCode
    {
        get => _settings.Get("screenshotWindowHotKeyCode", 0);
        set => _settings.Set("screenshotWindowHotKeyCode", value);
    }

    public int ScreenshotWindowHotKeyModifiers
    {
        get => _settings.Get("screenshotWindowHotKeyModifiers", 0);
        set => _settings.Set("screenshotWindowHotKeyModifiers", value);
    }

    public int ScreenshotScreenHotKeyCode
    {
        get => _settings.Get("screenshotScreenHotKeyCode", 0);
        set => _settings.Set("screenshotScreenHotKeyCode", value);
    }

    public int ScreenshotScreenHotKeyModifiers
    {
        get => _settings.Get("screenshotScreenHotKeyModifiers", 0);
        set => _settings.Set("screenshotScreenHotKeyModifiers", value);
    }

    public int StopRecordingHotKeyCode
    {
        get => _settings.Get("stopRecordingHotKeyCode", 0);
        set => _settings.Set("stopRecordingHotKeyCode", value);
    }

    public int StopRecordingHotKeyModifiers
    {
        get => _settings.Get("stopRecordingHotKeyModifiers", 0);
        set => _settings.Set("stopRecordingHotKeyModifiers", value);
    }

    public ImageFormat ImageFormat
    {
        get => ScreenshotFormat.ToLowerInvariant() switch
        {
            "png" => Models.ImageFormat.Png,
            "webp" => Models.ImageFormat.Webp,
            _ => Models.ImageFormat.Jpeg,
        };
        set => ScreenshotFormat = value switch
        {
            Models.ImageFormat.Png => "png",
            Models.ImageFormat.Webp => "webp",
            _ => "jpg",
        };
    }

    public bool ShouldCopyToClipboard(CaptureType type) => type switch
    {
        CaptureType.Screenshot => CopyScreenshotToClipboard,
        CaptureType.Video => CopyVideoToClipboard,
        CaptureType.Gif => CopyGifToClipboard,
        _ => false,
    };

    public bool ShouldShowCapturePicker(CaptureType type) => type switch
    {
        CaptureType.Screenshot => ShowScreenshotCapturePicker,
        CaptureType.Video => ShowVideoCapturePicker,
        CaptureType.Gif => ShowGifCapturePicker,
        _ => false,
    };

    public bool ShouldShowCapturePickerAfterCapture(CaptureType type) => type switch
    {
        CaptureType.Screenshot => ShowScreenshotCapturePicker && ShowScreenshotCapturePickerAfterCapture,
        CaptureType.Video => ShowVideoCapturePicker && ShowVideoCapturePickerAfterCapture,
        CaptureType.Gif => ShowGifCapturePicker && ShowGifCapturePickerAfterCapture,
        _ => false,
    };

    public MouseClickOverlayStyle MouseClickOverlayStyleFor(CaptureType type) => type switch
    {
        CaptureType.Video => new MouseClickOverlayStyle(VideoMouseClickColorHex, VideoMouseClickSize, VideoMouseClickStrokeWidth, VideoMouseClickOpacity, VideoMouseClickDuration),
        CaptureType.Gif when GifMouseClicksUseVideoSettings => new MouseClickOverlayStyle(VideoMouseClickColorHex, VideoMouseClickSize, VideoMouseClickStrokeWidth, VideoMouseClickOpacity, VideoMouseClickDuration),
        CaptureType.Gif => new MouseClickOverlayStyle(GifMouseClickColorHex, GifMouseClickSize, GifMouseClickStrokeWidth, GifMouseClickOpacity, GifMouseClickDuration),
        CaptureType.Screenshot => new MouseClickOverlayStyle("#FFFFFF", 32, 3, 0.85, 0.45),
        _ => new MouseClickOverlayStyle("#FFFFFF", 32, 3, 0.85, 0.45),
    };

    public bool ShouldShowMouseClickVisuals(CaptureType type) => type switch
    {
        CaptureType.Video => ShowMouseClickVisualsInVideo,
        CaptureType.Gif when GifMouseClicksUseVideoSettings => ShowMouseClickVisualsInVideo,
        CaptureType.Gif => ShowMouseClickVisualsInGif,
        _ => false,
    };

    public void SetShowMouseClickVisuals(bool enabled, CaptureType type)
    {
        switch (type)
        {
            case CaptureType.Video:
                ShowMouseClickVisualsInVideo = enabled;
                break;
            case CaptureType.Gif:
                if (GifMouseClicksUseVideoSettings)
                {
                    ShowMouseClickVisualsInVideo = enabled;
                }
                else
                {
                    ShowMouseClickVisualsInGif = enabled;
                }

                break;
            case CaptureType.Screenshot:
                break;
        }
    }

    public void ResetToDefaults()
    {
        SaveDirectory = string.Empty;
        UseDefaultSaveDirectories = true;
        ScreenshotSaveDirectory = DefaultSaveDirectory(CaptureType.Screenshot);
        VideoSaveDirectory = DefaultSaveDirectory(CaptureType.Video);
        GifSaveDirectory = DefaultSaveDirectory(CaptureType.Gif);
        Theme = AppTheme.Default;
        SaveScreenshotToDisk = true;
        CopyScreenshotToClipboard = true;
        CopyVideoToClipboard = false;
        CopyGifToClipboard = false;
        ShowInExplorer = false;
        ShowSaveNotifications = false;
        WarnAboutCloudSyncedFolders = true;
        LaunchAtLogin = false;
        ReopenPickerAfterCapture = false;
        FileNameTemplate = "TinyClips {date} at {time}";
        RecentCapturesLimit = 10;
        GifFrameRate = 10.0;
        GifMaxWidth = 640;
        VideoFrameRate = 30;
        UseGpuRecordingPipeline = true;
        VideoEncoderBackend = VideoEncoderBackend.SinkWriter;
        VideoCodec = VideoCodec.H264;
        StudioExportResolution = StudioExportChoice.Default.Resolution;
        StudioExportQuality = StudioExportChoice.Default.Quality;
        StudioAudioExportFormat = StudioAudioExportFormat.M4a;
        StudioAudioExportQuality = StudioExportQuality.High;
        DemoKitPreset = StudioDemoKitPreset.Default;
        KeepDisplayAwakeWhileRecording = true;
        ShowMouseClickVisualsInVideo = false;
        ShowMouseClickVisualsInGif = false;
        StudioShowClickHighlights = false;
        GifMouseClicksUseVideoSettings = false;
        VideoMouseClickColorHex = "#0A84FF";
        VideoMouseClickSize = 40.0;
        VideoMouseClickStrokeWidth = 3.0;
        VideoMouseClickOpacity = 0.85;
        VideoMouseClickDuration = 0.45;
        GifMouseClickColorHex = "#0A84FF";
        GifMouseClickSize = 40.0;
        GifMouseClickStrokeWidth = 3.0;
        GifMouseClickOpacity = 0.85;
        GifMouseClickDuration = 0.45;
        ShowTrimmer = true;
        StudioSourceRetentionDays = DefaultStudioSourceRetentionDays;
        StudioCaptionModelId = TinyClips.Core.Studio.Transcription.StudioCaptionModels.Default.Id;
        StudioStorageCapGigabytes = DefaultStudioStorageCapGigabytes;
        StudioDefaultStyleId = null;
        LegacyStudioDefaultLook = null;
        StudioProjectFolder = string.Empty;
        StudioRevealAfterFirstSave = false;
        StudioAskHowToStart = true;
        StudioPlanPaneWidth = DefaultStudioPlanPaneWidth;
        RecordAudio = false;
        RecordMicrophone = false;
        SelectedMicrophoneId = string.Empty;
        MicrophoneLimiterEnabled = true;
        AudioOffsetMilliseconds = 0;
        WebcamEnabled = false;
        SelectedWebcamId = string.Empty;
        WebcamShape = WebcamShape.Circle;
        WebcamSizePreset = WebcamSizePreset.Medium;
        WebcamCornerPosition = WebcamCornerPosition.BottomRight;
        WebcamCornerRadius = null;
        ShowScreenshotEditor = true;
        ScreenshotEditorNativeSize = false;
        ScreenshotEditorExpandCanvasForAnnotations = true;
        // Stored, so finishing onboarding again can't make the migration treat this as an upgrade.
        ScreenshotEditorDefaultTool = EditTool.Background;
        ScreenshotEditorShapeDefaults = ScreenshotShapeDefaults.Default;
        if (_settings is ILargeTextSettingsService large) large.SetLargeText(ScreenshotEditorToolDefaultsKey, string.Empty);
        else _settings.Set(ScreenshotEditorToolDefaultsKey, string.Empty);
        ConfirmEditorEscape = true;
        ShowGifTrimmer = true;
        SaveImmediatelyScreenshot = true;
        SaveImmediatelyVideo = true;
        SaveImmediatelyGif = true;
        ShowScreenshotCapturePicker = true;
        ShowScreenshotCapturePickerAfterCapture = false;
        ShowVideoCapturePicker = true;
        ShowVideoCapturePickerAfterCapture = false;
        ShowGifCapturePicker = true;
        ShowGifCapturePickerAfterCapture = false;
        ScreenshotFormat = "jpg";
        ScreenshotScale = 100;
        ScreenshotPreviewMode = ScreenshotPreviewMode.WhenNoEditor;
        ScreenshotPreviewTimeout = 10;
        JpegQuality = 0.85;
        VideoCountdownEnabled = true;
        VideoCountdownDuration = 3;
        VideoRecordingTimeLimitMinutes = 0;
        GifCountdownEnabled = true;
        GifCountdownDuration = 3;
        ScreenshotCountdownEnabled = false;
        ScreenshotCountdownDuration = 3;
        ScreenshotFreezeBeforeSelecting = false;
        HasCompletedOnboarding = false;
        MultiMonitorCaptureMode = MultiMonitorCaptureMode.Picker;
        ShowRegionIndicator = true;
        RegionMagnifierEnabled = false;
        ConfirmRegionSelectionAfterDragging = false;
        ShowRegionCaptureInstructions = true;
        RegionSlowPointerPercent = DefaultRegionSlowPointerPercent;
        RegionAspectRatio = "1:1";
        IncludeTinyClipsInCapture = false;
        ShowBrandingOverlay = false;
        TeleprompterEnabled = false;
        TeleprompterTranscript = string.Empty;
        TeleprompterScrollSpeed = DefaultTeleprompterScrollSpeed;
        TeleprompterFontSize = TeleprompterDisplaySize.Medium;
        TeleprompterPanelHeight = TeleprompterDisplaySize.Medium;
        TeleprompterPosX = -1.0;
        TeleprompterPosY = -1.0;
        TeleprompterMonitorDeviceName = string.Empty;
        ScreenshotHotKeyCode = 53;
        ScreenshotHotKeyModifiers = 6;
        VideoHotKeyCode = 0;
        VideoHotKeyModifiers = 0;
        StudioRecordingHotKeyCode = 0;
        StudioRecordingHotKeyModifiers = 0;
        GifHotKeyCode = 0;
        GifHotKeyModifiers = 0;
        StopRecordingHotKeyCode = 0;
        StopRecordingHotKeyModifiers = 0;
        OcrHotKeyCode = 0;
        OcrHotKeyModifiers = 0;
        PickScreenColorHotKeyCode = 0;
        PickScreenColorHotKeyModifiers = 0;
        ScreenshotRegionHotKeyCode = 0;
        ScreenshotRegionHotKeyModifiers = 0;
        ScreenshotWindowHotKeyCode = 0;
        ScreenshotWindowHotKeyModifiers = 0;
        ScreenshotScreenHotKeyCode = 0;
        ScreenshotScreenHotKeyModifiers = 0;
        _analytics?.Clear();
    }

    // Select was the legacy pre-Background default. Migrate that one-time fallback while
    // preserving a different explicit choice made before this migration runs.
    private void MigrateScreenshotEditorDefaultTool()
    {
        if (_settings.Get(ScreenshotEditorDefaultToolMigrationKey, false))
        {
            return;
        }

        var persisted = _settings.Get(ScreenshotEditorDefaultToolKey, string.Empty);
        if (!Enum.TryParse<EditTool>(persisted, ignoreCase: true, out var tool)
            || !Enum.IsDefined(tool)
            || tool == EditTool.Select)
        {
            ScreenshotEditorDefaultTool = EditTool.Background;
        }
        _settings.Set(ScreenshotEditorDefaultToolMigrationKey, true);
    }

    private void MigrateLegacySaveDirectory()
    {
        if (_settings.Get("saveDirectoryFoldersMigrated", false))
        {
            EnsureSaveDirectoryDefaults();
            return;
        }

        var legacyDirectory = SaveDirectory.Trim();
        if (!string.IsNullOrWhiteSpace(legacyDirectory))
        {
            UseDefaultSaveDirectories = false;
            ScreenshotSaveDirectory = legacyDirectory;
            VideoSaveDirectory = legacyDirectory;
            GifSaveDirectory = legacyDirectory;
        }

        EnsureSaveDirectoryDefaults();
        _settings.Set("saveDirectoryFoldersMigrated", true);
    }

    private void EnsureSaveDirectoryDefaults()
    {
        if (string.IsNullOrWhiteSpace(_settings.Get("screenshotSaveDirectory", string.Empty)))
        {
            ScreenshotSaveDirectory = DefaultSaveDirectory(CaptureType.Screenshot);
        }

        if (string.IsNullOrWhiteSpace(_settings.Get("videoSaveDirectory", string.Empty)))
        {
            VideoSaveDirectory = DefaultSaveDirectory(CaptureType.Video);
        }

        if (string.IsNullOrWhiteSpace(_settings.Get("gifSaveDirectory", string.Empty)))
        {
            GifSaveDirectory = DefaultSaveDirectory(CaptureType.Gif);
        }
    }

    private static WebcamShape ParseWebcamShape(string value) =>        (value ?? string.Empty).ToLowerInvariant() switch
        {
            "rectangle" => WebcamShape.Rectangle,
            "rounded" or "roundedrectangle" => WebcamShape.RoundedRectangle,
            "circle" => WebcamShape.Circle,
            _ => WebcamShape.Circle,
        };


    private static string ToPersistedWebcamShape(WebcamShape value) => value switch
    {
        WebcamShape.Rectangle => "rectangle",
        WebcamShape.RoundedRectangle => "rounded",
        WebcamShape.Circle => "circle",
        _ => "circle",
    };

    private static WebcamSizePreset ParseWebcamSizePreset(string value) =>
        (value ?? string.Empty).ToLowerInvariant() switch
        {
            "small" => WebcamSizePreset.Small,
            "medium" => WebcamSizePreset.Medium,
            "large" => WebcamSizePreset.Large,
            _ => WebcamSizePreset.Medium,
        };

    private static string ToPersistedWebcamSizePreset(WebcamSizePreset value) => value switch
    {
        WebcamSizePreset.Small => "small",
        WebcamSizePreset.Medium => "medium",
        WebcamSizePreset.Large => "large",
        _ => "medium",
    };

    private static TeleprompterDisplaySize ParseTeleprompterDisplaySize(string value) =>
        (value ?? string.Empty).ToLowerInvariant() switch
        {
            "small" => TeleprompterDisplaySize.Small,
            "large" => TeleprompterDisplaySize.Large,
            _ => TeleprompterDisplaySize.Medium,
        };

    private static string ToPersistedTeleprompterDisplaySize(TeleprompterDisplaySize value) => value switch
    {
        TeleprompterDisplaySize.Small => "small",
        TeleprompterDisplaySize.Large => "large",
        _ => "medium",
    };

    private static WebcamCornerPosition ParseWebcamCornerPosition(string value) =>
        (value ?? string.Empty).ToLowerInvariant() switch
        {
            "topleft" => WebcamCornerPosition.TopLeft,
            "topright" => WebcamCornerPosition.TopRight,
            "bottomleft" => WebcamCornerPosition.BottomLeft,
            "bottomright" => WebcamCornerPosition.BottomRight,
            _ => WebcamCornerPosition.BottomRight,
        };

    private static string ToPersistedWebcamCornerPosition(WebcamCornerPosition value) => value switch
    {
        WebcamCornerPosition.TopLeft => "topLeft",
        WebcamCornerPosition.TopRight => "topRight",
        WebcamCornerPosition.BottomLeft => "bottomLeft",
        WebcamCornerPosition.BottomRight => "bottomRight",
        _ => "bottomRight",
    };
}
