using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Services;

public interface ICaptureSettings
{
    string SaveDirectory { get; set; }
    bool UseDefaultSaveDirectories { get; set; }
    string ScreenshotSaveDirectory { get; set; }
    string VideoSaveDirectory { get; set; }
    string GifSaveDirectory { get; set; }
    AppTheme Theme { get; set; }
    /// <summary>Save interactive screenshots to the screenshot folder. Default true.</summary>
    bool SaveScreenshotToDisk { get; set; }
    bool CopyScreenshotToClipboard { get; set; }
    bool CopyVideoToClipboard { get; set; }
    bool CopyGifToClipboard { get; set; }
    bool ShowInExplorer { get; set; }
    bool ShowSaveNotifications { get; set; }
    /// <summary>Whether choosing a OneDrive, Dropbox, Google Drive, or other cloud-synced folder asks first.</summary>
    bool WarnAboutCloudSyncedFolders { get; set; }
    bool LaunchAtLogin { get; set; }
    bool ReopenPickerAfterCapture { get; set; }
    string FileNameTemplate { get; set; }
    /// <summary>Number of newest capture/Studio entries shown in the tray Recent flyout, clamped to 5 through 30.</summary>
    int RecentCapturesLimit { get; set; }
    /// <summary>Raised when <see cref="RecentCapturesLimit"/> changes.</summary>
    event EventHandler? RecentCapturesLimitChanged;
    double GifFrameRate { get; set; }
    int GifMaxWidth { get; set; }
    int VideoFrameRate { get; set; }

    /// <summary>
    /// Keep recorded frames on the GPU (WGC texture → Direct2D overlays → encoder surface) instead of
    /// reading them back to system memory and compositing on the CPU. Falls back to the CPU pipeline
    /// automatically if the GPU path cannot start.
    /// </summary>
    bool UseGpuRecordingPipeline { get; set; }

    /// <summary>
    /// Media Foundation front-end for MP4 writing. <see cref="VideoEncoderBackend.SinkWriter"/> enables
    /// low-latency encoder configuration and HEVC; falls back to the transcoder if it cannot start.
    /// </summary>
    VideoEncoderBackend VideoEncoderBackend { get; set; }

    /// <summary>H.264 (default, universally playable) or HEVC (smaller files, needs an HEVC decoder to play).</summary>
    VideoCodec VideoCodec { get; set; }

    /// <summary>The resolution Studio's Export popup offers first: the last one chosen there.</summary>
    StudioExportResolution StudioExportResolution { get; set; }

    /// <summary>Raised when <see cref="StudioExportResolution"/> changes value, on the thread that changed it.</summary>
    event EventHandler? StudioExportResolutionChanged;

    /// <summary>The quality Studio's Export popup offers first: the last one chosen there.</summary>
    StudioExportQuality StudioExportQuality { get; set; }

    /// <summary>The format Studio's Export audio popup offers first: the last one chosen there.</summary>
    StudioAudioExportFormat StudioAudioExportFormat { get; set; }

    /// <summary>
    /// The bitrate preset Studio's Export audio popup offers first, and what an agent's
    /// <c>studio.export.audio</c> uses when it names none.
    /// </summary>
    StudioExportQuality StudioAudioExportQuality { get; set; }
    StudioDemoKitPreset DemoKitPreset { get => StudioDemoKitPreset.Default; set { } }

    /// <summary>
    /// Marker for the last "What's new" the user dismissed: <c>rev{N};{version}</c>, where N is the
    /// window's content revision. Empty = never shown.
    /// </summary>
    string LastSeenWhatsNewVersion { get; set; }
    bool KeepDisplayAwakeWhileRecording { get; set; }
    bool ShowMouseClickVisualsInVideo { get; set; }
    bool ShowMouseClickVisualsInGif { get; set; }
    /// <summary>
    /// Whether a new Studio project starts with click highlights on. Studio recording setup's
    /// Click highlights toggle; until set, it follows <see cref="ShowMouseClickVisualsInVideo"/>.
    /// </summary>
    bool StudioShowClickHighlights { get; set; }
    bool GifMouseClicksUseVideoSettings { get; set; }
    string VideoMouseClickColorHex { get; set; }
    double VideoMouseClickSize { get; set; }
    double VideoMouseClickStrokeWidth { get; set; }
    double VideoMouseClickOpacity { get; set; }
    double VideoMouseClickDuration { get; set; }
    string GifMouseClickColorHex { get; set; }
    double GifMouseClickSize { get; set; }
    double GifMouseClickStrokeWidth { get; set; }
    double GifMouseClickOpacity { get; set; }
    double GifMouseClickDuration { get; set; }
    bool ShowTrimmer { get; set; }

    /// <summary>The id of the Whisper model captions are generated with. See <see cref="TinyClips.Core.Studio.Transcription.StudioCaptionModels"/>.</summary>
    string StudioCaptionModelId { get; set; }

    /// <summary>
    /// Days after an exported Studio project was last opened before its sources are deleted.
    /// Default 30, clamped to 0 through 365. Zero keeps them until the project is deleted by hand.
    /// </summary>
    int StudioSourceRetentionDays { get; set; }

    /// <summary>
    /// Storage, in gigabytes, the Studio projects that cleanup may remove can use before the ones
    /// opened longest ago are deleted. Drafts and pinned projects are not counted. Default 10,
    /// clamped to 0 through 500. Zero means no limit.
    /// </summary>
    int StudioStorageCapGigabytes { get; set; }

    /// <summary>
    /// The id of the Studio style new Studio projects start from (a lowercase <c>D</c> format GUID),
    /// or null for the built-in look. It can name a style that no longer exists, which also means the
    /// built-in look. See <c>StudioStyleCatalog.DefaultStyle</c>, which resolves it and clears it
    /// when the style is deleted.
    /// </summary>
    string? StudioDefaultStyleId { get; set; }

    /// <summary>
    /// The text of the single default look that releases before Studio styles kept in settings, or
    /// null. <see cref="StudioLegacyLook"/> moves a valid one into the saved styles once and clears it.
    /// Nothing else reads or writes it.
    /// </summary>
    string? LegacyStudioDefaultLook { get; set; }

    /// <summary>
    /// The folder Save project and Save project as start in, chosen in Settings. Empty for the
    /// default, a <c>Studio</c> folder inside the videos folder. See
    /// <see cref="StudioProjectSaveLocation"/>.
    /// </summary>
    string StudioProjectFolder { get; set; }
    bool StudioRevealAfterFirstSave { get; set; }
    /// <summary>
    /// Whether starting Studio from the tray menu or its hotkey first asks how to start: record
    /// now, plan a video, start from a template, or continue a planned project. Default true.
    /// </summary>
    bool StudioAskHowToStart { get; set; }

    /// <summary>
    /// How wide the plan pane beside the Studio canvas is, in device-independent pixels, as the user
    /// dragged it. Kept from <see cref="CaptureSettings.MinStudioPlanPaneWidth"/> through
    /// <see cref="CaptureSettings.MaxStudioPlanPaneWidth"/>; default <see cref="CaptureSettings.DefaultStudioPlanPaneWidth"/>.
    /// A window too narrow for it shows the pane narrower without changing this.
    /// </summary>
    double StudioPlanPaneWidth { get; set; }

    bool RecordAudio { get; set; }
    bool RecordMicrophone { get; set; }
    string SelectedMicrophoneId { get; set; }
    /// <summary>Apply a soft-knee limiter to microphone audio so hot input rounds off instead of clipping. Default true.</summary>
    bool MicrophoneLimiterEnabled { get; set; }
    /// <summary>
    /// Manual A/V correction in milliseconds applied to all recorded audio. Positive delays audio
    /// relative to video; negative plays it earlier (e.g. for Bluetooth headsets whose latency
    /// WASAPI does not report). Clamped to ±<see cref="CaptureSettings.MaxAudioOffsetMilliseconds"/>. Default 0.
    /// </summary>
    int AudioOffsetMilliseconds { get; set; }
    bool WebcamEnabled { get; set; }
    string SelectedWebcamId { get; set; }
    WebcamShape WebcamShape { get; set; }
    WebcamSizePreset WebcamSizePreset { get; set; }
    WebcamCornerPosition WebcamCornerPosition { get; set; }
    double? WebcamCornerRadius { get; set; }
    bool ShowScreenshotEditor { get; set; }
    /// <summary>Open the screenshot editor at native pixel size instead of fitting it to the viewport. Default false.</summary>
    bool ScreenshotEditorNativeSize { get; set; }
    /// <summary>
    /// Grow the screenshot editor's exported canvas on just the sides annotations reach past the
    /// screenshot edge, on top of the even padding. When false, annotations are clipped to the image. Default true.
    /// </summary>
    bool ScreenshotEditorExpandCanvasForAnnotations { get; set; }
    /// <summary>The tool selected when a new screenshot editor opens. Default Background; installs that
    /// finished onboarding before it existed keep Select (Move / select).</summary>
    EditTool ScreenshotEditorDefaultTool { get; set; }
    /// <summary>The screenshot editor's last shape kind, star and polygon options, and rectangle corner radius.</summary>
    ScreenshotShapeDefaults ScreenshotEditorShapeDefaults { get; set; }
    ScreenshotLookTools ReadScreenshotEditorToolDefaults();
    void RememberScreenshotEditorToolDefaults(ScreenshotLookTools before, ScreenshotLookTools after);

    /// <summary>
    /// Ask before Esc closes the screenshot editor, video trimmer, or GIF trimmer. When false, Esc
    /// closes them straight away and discards anything unsaved. Default true.
    /// </summary>
    bool ConfirmEditorEscape { get; set; }

    bool ShowGifTrimmer { get; set; }
    bool SaveImmediatelyScreenshot { get; set; }
    bool SaveImmediatelyVideo { get; set; }
    bool SaveImmediatelyGif { get; set; }
    bool ShowScreenshotCapturePicker { get; set; }
    bool ShowScreenshotCapturePickerAfterCapture { get; set; }
    bool ShowVideoCapturePicker { get; set; }
    bool ShowVideoCapturePickerAfterCapture { get; set; }
    bool ShowGifCapturePicker { get; set; }
    bool ShowGifCapturePickerAfterCapture { get; set; }
    string ScreenshotFormat { get; set; }
    int ScreenshotScale { get; set; }
    ScreenshotPreviewMode ScreenshotPreviewMode { get; set; }
    int ScreenshotPreviewTimeout { get; set; }
    double JpegQuality { get; set; }
    bool VideoCountdownEnabled { get; set; }
    int VideoCountdownDuration { get; set; }
    int VideoRecordingTimeLimitMinutes { get; set; }
    bool GifCountdownEnabled { get; set; }
    int GifCountdownDuration { get; set; }
    bool ScreenshotCountdownEnabled { get; set; }
    int ScreenshotCountdownDuration { get; set; }
    bool ScreenshotFreezeBeforeSelecting { get; set; }
    bool HasCompletedOnboarding { get; set; }
    MultiMonitorCaptureMode MultiMonitorCaptureMode { get; set; }
    bool ShowRegionIndicator { get; set; }

    /// <summary>Last state the user toggled the region-selection pixel magnifier to with M.</summary>
    bool RegionMagnifierEnabled { get; set; }

    /// <summary>
    /// After a manual mouse drag, show a fixed region review that requires Enter. Keyboard
    /// selections always require Enter. This affects only the region-selection UI.
    /// </summary>
    bool ConfirmRegionSelectionAfterDragging { get; set; }

    /// <summary>Shows visual instructions and coordinate labels in the region selector.</summary>
    bool ShowRegionCaptureInstructions { get; set; }

    /// <summary>
    /// Mouse speed, in percent, while Ctrl slows the pointer in the region selector (5 to 50).
    /// </summary>
    int RegionSlowPointerPercent { get; set; }

    /// <summary>
    /// The width:height ratio Shift locks a region drag to, such as "1:1" or "16:9". Number keys
    /// 1 to 5 change it in the region selector.
    /// </summary>
    string RegionAspectRatio { get; set; }

    bool IncludeTinyClipsInCapture { get; set; }

    /// <summary>Raised when <see cref="IncludeTinyClipsInCapture"/> changes value, on the thread that changed it.</summary>
    event EventHandler? IncludeTinyClipsInCaptureChanged;
    bool ShowBrandingOverlay { get; set; }
    bool TeleprompterEnabled { get; set; }
    string TeleprompterTranscript { get; set; }
    /// <summary>Loads the transcript for editing, surfacing failures instead of caching an empty fallback.</summary>
    string GetTeleprompterTranscriptForEditing() => TeleprompterTranscript;
    double TeleprompterScrollSpeed { get; set; }
    /// <summary>Overlay transcript text size preset. Default Medium (24 DIP).</summary>
    TeleprompterDisplaySize TeleprompterFontSize { get; set; }
    /// <summary>Overlay panel height preset. Default Medium (140 DIP).</summary>
    TeleprompterDisplaySize TeleprompterPanelHeight { get; set; }
    double TeleprompterPosX { get; set; }
    double TeleprompterPosY { get; set; }
    string TeleprompterMonitorDeviceName { get; set; }
    /// <summary>True once credentials left by the retired Uploadcare integration have been removed.</summary>
    bool LegacyUploadcareCredentialsRemoved { get; set; }
    int ScreenshotHotKeyCode { get; set; }
    int ScreenshotHotKeyModifiers { get; set; }
    int VideoHotKeyCode { get; set; }
    int VideoHotKeyModifiers { get; set; }
    int StudioRecordingHotKeyCode { get; set; }
    int StudioRecordingHotKeyModifiers { get; set; }
    int GifHotKeyCode { get; set; }
    int GifHotKeyModifiers { get; set; }
    int OcrHotKeyCode { get; set; }
    int OcrHotKeyModifiers { get; set; }
    int PickScreenColorHotKeyCode { get; set; }
    int PickScreenColorHotKeyModifiers { get; set; }
    int ScreenshotRegionHotKeyCode { get; set; }
    int ScreenshotRegionHotKeyModifiers { get; set; }
    int ScreenshotWindowHotKeyCode { get; set; }
    int ScreenshotWindowHotKeyModifiers { get; set; }
    int ScreenshotScreenHotKeyCode { get; set; }
    int ScreenshotScreenHotKeyModifiers { get; set; }
    int StopRecordingHotKeyCode { get; set; }
    int StopRecordingHotKeyModifiers { get; set; }

    ImageFormat ImageFormat { get; set; }
    bool ShouldCopyToClipboard(CaptureType type);
    bool ShouldShowCapturePicker(CaptureType type);
    bool ShouldShowCapturePickerAfterCapture(CaptureType type);
    MouseClickOverlayStyle MouseClickOverlayStyleFor(CaptureType type);
    bool ShouldShowMouseClickVisuals(CaptureType type);
    void SetShowMouseClickVisuals(bool enabled, CaptureType type);
    void ResetToDefaults();
}
