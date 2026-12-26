using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.Core.Tests;

public sealed class CaptureSettingsTests
{
    [Theory]
    [InlineData(false, ScreenshotPreviewMode.Never)]
    [InlineData(true, ScreenshotPreviewMode.Always)]
    public void ScreenshotPreview_MigratesExplicitChoicesButDefaultsAndResetsToWhenNoEditor(bool enabled, ScreenshotPreviewMode expected)
    {
        var store = new TestSettingsService();
        Assert.Equal(ScreenshotPreviewMode.WhenNoEditor, new CaptureSettings(store).ScreenshotPreviewMode);
        store.Set("showScreenshotPreview", enabled);
        var settings = new CaptureSettings(store);
        Assert.Equal(expected, settings.ScreenshotPreviewMode);
        settings.ScreenshotPreviewMode = ScreenshotPreviewMode.Always;
        Assert.Equal(ScreenshotPreviewMode.Always, new CaptureSettings(store).ScreenshotPreviewMode);
        settings.ResetToDefaults();
        Assert.Equal(ScreenshotPreviewMode.WhenNoEditor, new CaptureSettings(store).ScreenshotPreviewMode);
    }

    [Fact]
    public void IncludeTinyClipsNotifiesOnlyActualChangesIncludingReset()
    {
        var settings = new CaptureSettings(new TestSettingsService());
        var observed = new List<bool>();
        settings.IncludeTinyClipsInCaptureChanged += (_, _) => observed.Add(settings.IncludeTinyClipsInCapture);
        settings.IncludeTinyClipsInCapture = false; // Default, not a change.
        settings.IncludeTinyClipsInCapture = true;
        settings.IncludeTinyClipsInCapture = true;
        settings.ResetToDefaults();
        Assert.Equal([true, false], observed);
    }

    [Fact]
    public void StudioShowClickHighlights_FollowsVideoUntilSet_ThenStaysIndependent()
    {
        var store = new TestSettingsService();
        var settings = new CaptureSettings(store);
        Assert.False(settings.StudioShowClickHighlights);

        settings.ShowMouseClickVisualsInVideo = true;
        Assert.True(settings.StudioShowClickHighlights);

        settings.StudioShowClickHighlights = false;
        Assert.False(new CaptureSettings(store).StudioShowClickHighlights);
        Assert.True(settings.ShowMouseClickVisualsInVideo);

        settings.StudioShowClickHighlights = true;
        settings.ShowMouseClickVisualsInVideo = false;
        Assert.True(settings.StudioShowClickHighlights);

        settings.ResetToDefaults();
        Assert.False(settings.StudioShowClickHighlights);
    }

    [Fact]
    public void IncludeTinyClips_DefaultsOff_PersistsAcrossInstances_AndResets()
    {
        var store = new TestSettingsService();
        var settings = new CaptureSettings(store);
        Assert.False(settings.IncludeTinyClipsInCapture);
        settings.IncludeTinyClipsInCapture = true;
        Assert.True(new CaptureSettings(store).IncludeTinyClipsInCapture);
        settings.IncludeTinyClipsInCapture = false;
        Assert.False(new CaptureSettings(store).IncludeTinyClipsInCapture);
        settings.IncludeTinyClipsInCapture = true;
        settings.ResetToDefaults();
        Assert.False(settings.IncludeTinyClipsInCapture);
    }

    [Fact]
    public void ConfirmRegionSelectionAfterDragging_DefaultsOff_RoundTrips_AndResets()
    {
        var store = new TestSettingsService();
        var settings = new CaptureSettings(store);

        Assert.False(settings.ConfirmRegionSelectionAfterDragging);
        Assert.False(store.Get("confirmRegionSelectionAfterDragging", false));

        settings.ConfirmRegionSelectionAfterDragging = true;
        Assert.True(new CaptureSettings(store).ConfirmRegionSelectionAfterDragging);
        settings.ResetToDefaults();

        Assert.False(settings.ConfirmRegionSelectionAfterDragging);
        Assert.False(new CaptureSettings(store).ConfirmRegionSelectionAfterDragging);
    }

    [Fact]
    public void ShowRegionCaptureInstructions_DefaultsOn_RoundTrips_AndResets()
    {
        var store = new TestSettingsService();
        var settings = new CaptureSettings(store);
        Assert.True(settings.ShowRegionCaptureInstructions);

        settings.ShowRegionCaptureInstructions = false;
        Assert.False(new CaptureSettings(store).ShowRegionCaptureInstructions);
        settings.ResetToDefaults();
        Assert.True(settings.ShowRegionCaptureInstructions);
        Assert.True(new CaptureSettings(store).ShowRegionCaptureInstructions);
    }

    [Fact]
    public void ScreenshotFreezeBeforeSelecting_DefaultsOff_RoundTrips_AndResets()
    {
        var store = new TestSettingsService();
        var settings = new CaptureSettings(store);

        Assert.False(settings.ScreenshotFreezeBeforeSelecting);
        settings.ScreenshotFreezeBeforeSelecting = true;
        Assert.True(new CaptureSettings(store).ScreenshotFreezeBeforeSelecting);

        settings.ResetToDefaults();

        Assert.False(settings.ScreenshotFreezeBeforeSelecting);
        Assert.False(new CaptureSettings(store).ScreenshotFreezeBeforeSelecting);
    }

    [Fact]
    public void RegionSlowPointerPercent_DefaultsTo12_ClampsToFiveToFifty_AndResets()
    {
        var store = new TestSettingsService();
        var settings = new CaptureSettings(store);
        Assert.Equal(12, settings.RegionSlowPointerPercent);

        settings.RegionSlowPointerPercent = 30;
        Assert.Equal(30, new CaptureSettings(store).RegionSlowPointerPercent);
        settings.RegionSlowPointerPercent = 1;
        Assert.Equal(5, settings.RegionSlowPointerPercent);
        store.Set("regionSlowPointerPercent", 400);
        Assert.Equal(50, settings.RegionSlowPointerPercent);

        settings.ResetToDefaults();
        Assert.Equal(12, new CaptureSettings(store).RegionSlowPointerPercent);
    }

    [Fact]
    public void LegacyUploadcareKeys_AreIgnored_AndCleanupFlagSurvivesReset()
    {
        var store = new TestSettingsService();
        store.Set("uploadcareEnabled", true);
        store.Set("uploadcarePublicKey", "legacy-public-key");
        store.Set("uploadcareAutoUpload", true);
        var settings = new CaptureSettings(store);
        Assert.False(settings.LegacyUploadcareCredentialsRemoved);

        settings.LegacyUploadcareCredentialsRemoved = true;
        settings.ResetToDefaults();

        Assert.True(new CaptureSettings(store).LegacyUploadcareCredentialsRemoved);
    }

    [Fact]
    public void Defaults_ReturnDocumentedValues()
    {
        var settingsService = new TestSettingsService();
        var settings = new CaptureSettings(settingsService);

        Assert.True(settings.SaveScreenshotToDisk);
        Assert.True(settings.CopyScreenshotToClipboard);
        Assert.True(settings.ShowScreenshotEditor);
        Assert.False(settings.CopyVideoToClipboard);
        Assert.False(settings.CopyGifToClipboard);
        Assert.True(settings.UseDefaultSaveDirectories);
        Assert.Equal(CaptureSettings.DefaultSaveDirectory(CaptureType.Screenshot), settings.ScreenshotSaveDirectory);
        Assert.Equal(CaptureSettings.DefaultSaveDirectory(CaptureType.Video), settings.VideoSaveDirectory);
        Assert.Equal(CaptureSettings.DefaultSaveDirectory(CaptureType.Gif), settings.GifSaveDirectory);
        Assert.Equal(
            CaptureSettings.DefaultSaveDirectory(CaptureType.Screenshot),
            settingsService.Get("screenshotSaveDirectory", string.Empty));
        Assert.Equal(
            CaptureSettings.DefaultSaveDirectory(CaptureType.Video),
            settingsService.Get("videoSaveDirectory", string.Empty));
        Assert.Equal(
            CaptureSettings.DefaultSaveDirectory(CaptureType.Gif),
            settingsService.Get("gifSaveDirectory", string.Empty));
        Assert.Equal(10.0, settings.GifFrameRate);
        Assert.Equal(30, settings.VideoFrameRate);
        Assert.True(settings.UseGpuRecordingPipeline);
        Assert.Equal(VideoEncoderBackend.SinkWriter, settings.VideoEncoderBackend);
        Assert.Equal(VideoCodec.H264, settings.VideoCodec);
        Assert.Equal(string.Empty, settings.LastSeenWhatsNewVersion);
        Assert.True(settings.KeepDisplayAwakeWhileRecording);
        Assert.Equal(100, settings.ScreenshotScale);
        Assert.Equal("TinyClips {date} at {time}", settings.FileNameTemplate);
        Assert.True(settings.ShowTrimmer);
        Assert.True(settings.MicrophoneLimiterEnabled);
        Assert.Equal(0, settings.AudioOffsetMilliseconds);
        Assert.False(settings.WebcamEnabled);
        Assert.Equal(string.Empty, settings.SelectedWebcamId);
        Assert.Equal(WebcamShape.Circle, settings.WebcamShape);
        Assert.Equal(WebcamSizePreset.Medium, settings.WebcamSizePreset);
        Assert.Equal(WebcamCornerPosition.BottomRight, settings.WebcamCornerPosition);
        Assert.Null(settings.WebcamCornerRadius);
        Assert.Equal(MultiMonitorCaptureMode.Picker, settings.MultiMonitorCaptureMode);
        Assert.Equal(EditTool.Background, settings.ScreenshotEditorDefaultTool);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ScreenshotSave_DefaultIgnoresLegacyValue_PersistsAndResets(bool legacyValue, bool editorEnabled)
    {
        var store = new TestSettingsService();
        store.Set("saveImmediatelyScreenshot", legacyValue);
        store.Set("showScreenshotEditor", editorEnabled);
        var settings = new CaptureSettings(store);

        Assert.True(settings.SaveScreenshotToDisk);
        Assert.Equal(legacyValue, settings.SaveImmediatelyScreenshot);
        Assert.Equal(editorEnabled, settings.ShowScreenshotEditor);

        settings.SaveScreenshotToDisk = false;
        Assert.False(store.Get("saveScreenshotToDisk", true));
        store.Set("saveImmediatelyScreenshot", !legacyValue);
        Assert.False(new CaptureSettings(store).SaveScreenshotToDisk);

        settings.ResetToDefaults();
        Assert.True(settings.SaveScreenshotToDisk);
        Assert.True(new CaptureSettings(store).SaveScreenshotToDisk);
        Assert.True(settings.ShowScreenshotEditor);
        Assert.True(settings.CopyScreenshotToClipboard);
        Assert.True(settings.SaveImmediatelyVideo);
        Assert.True(settings.SaveImmediatelyGif);
        Assert.False(settings.CopyVideoToClipboard);
        Assert.False(settings.CopyGifToClipboard);
    }

    [Fact]
    public void ScreenshotOutputPolicy_AppliesEveryValidTransitionWithoutPartialWrites()
    {
        foreach (var mask in Enumerable.Range(1, 7))
        {
            foreach (var output in Enum.GetValues<ScreenshotOutput>())
            {
                foreach (var enabled in new[] { false, true })
                {
                    var settings = new CaptureSettings(new TestSettingsService())
                    {
                        SaveScreenshotToDisk = (mask & 1) != 0,
                        CopyScreenshotToClipboard = (mask & 2) != 0,
                        ShowScreenshotEditor = (mask & 4) != 0,
                    };
                    var bit = output switch
                    {
                        ScreenshotOutput.SaveToDisk => 1,
                        ScreenshotOutput.CopyToClipboard => 2,
                        ScreenshotOutput.OpenEditor => 4,
                        _ => throw new InvalidOperationException(),
                    };
                    var allowed = enabled || (mask & ~bit) != 0;
                    var expectedMask = !allowed ? mask : enabled ? mask | bit : mask & ~bit;

                    Assert.Equal(allowed, ScreenshotOutputPolicy.TrySet(settings, output, enabled));
                    var actualMask = (settings.SaveScreenshotToDisk ? 1 : 0)
                        | (settings.CopyScreenshotToClipboard ? 2 : 0)
                        | (settings.ShowScreenshotEditor ? 4 : 0);
                    Assert.Equal(expectedMask, actualMask);
                }
            }
        }
    }

    [Fact]
    public void ScreenshotEditorDefaultTool_DefaultsToBackground_RoundTrips_AndFallsBackForInvalidValues()
    {
        var store = new TestSettingsService();
        var settings = new CaptureSettings(store);

        Assert.Equal(EditTool.Background, settings.ScreenshotEditorDefaultTool);

        settings.ScreenshotEditorDefaultTool = EditTool.Arrow;
        Assert.Equal("Arrow", store.Get("screenshotEditorDefaultTool", string.Empty));
        Assert.Equal(EditTool.Arrow, new CaptureSettings(store).ScreenshotEditorDefaultTool);

        store.Set("screenshotEditorDefaultTool", "NotATool");
        Assert.Equal(EditTool.Background, settings.ScreenshotEditorDefaultTool);
        store.Set("screenshotEditorDefaultTool", "999");
        Assert.Equal(EditTool.Background, settings.ScreenshotEditorDefaultTool);

        settings.ScreenshotEditorDefaultTool = EditTool.Arrow;
        settings.ResetToDefaults();
        Assert.Equal(EditTool.Background, settings.ScreenshotEditorDefaultTool);
        // Onboarding again after a reset is not an upgrade.
        settings.HasCompletedOnboarding = true;
        Assert.Equal(EditTool.Background, new CaptureSettings(store).ScreenshotEditorDefaultTool);
    }

    [Fact]
    public void ScreenshotEditorDefaultTool_MigratesLegacySelectToBackgroundAndPreservesChoices()
    {
        var upgrade = new TestSettingsService();
        upgrade.Set("hasCompletedOnboarding", true);
        upgrade.Set("screenshotEditorDefaultTool", "Select");
        Assert.Equal(EditTool.Background, new CaptureSettings(upgrade).ScreenshotEditorDefaultTool);
        Assert.Equal("Background", upgrade.Get("screenshotEditorDefaultTool", string.Empty));

        var newInstall = new TestSettingsService();
        var settings = new CaptureSettings(newInstall);
        Assert.Equal("Background", newInstall.Get("screenshotEditorDefaultTool", string.Empty));
        settings.HasCompletedOnboarding = true;
        Assert.Equal(EditTool.Background, new CaptureSettings(newInstall).ScreenshotEditorDefaultTool);

        var chosen = new TestSettingsService();
        chosen.Set("hasCompletedOnboarding", true);
        chosen.Set("screenshotEditorDefaultTool", "Arrow");
        Assert.Equal(EditTool.Arrow, new CaptureSettings(chosen).ScreenshotEditorDefaultTool);

        settings.ScreenshotEditorDefaultTool = EditTool.Select;
        Assert.Equal(EditTool.Select, new CaptureSettings(newInstall).ScreenshotEditorDefaultTool);
    }

    [Fact]
    public void SaveDirectoryDefaults_ArePersistedForExistingSettings()
    {
        var settingsService = new TestSettingsService();
        settingsService.Set("saveDirectoryFoldersMigrated", true);

        _ = new CaptureSettings(settingsService);

        Assert.Equal(
            CaptureSettings.DefaultSaveDirectory(CaptureType.Screenshot),
            settingsService.Get("screenshotSaveDirectory", string.Empty));
        Assert.Equal(
            CaptureSettings.DefaultSaveDirectory(CaptureType.Video),
            settingsService.Get("videoSaveDirectory", string.Empty));
        Assert.Equal(
            CaptureSettings.DefaultSaveDirectory(CaptureType.Gif),
            settingsService.Get("gifSaveDirectory", string.Empty));
    }

    [Fact]
    public void SaveDirectoryMigration_PreservesHotkeys_AndResetRestoresDefaults()
    {
        var settingsService = new TestSettingsService { SaveDirectory = @"C:\Captures" };
        settingsService.Set("screenshotHotKeyCode", 80);
        settingsService.Set("screenshotHotKeyModifiers", 4);
        settingsService.Set("videoHotKeyCode", 81);
        settingsService.Set("videoHotKeyModifiers", 5);
        settingsService.Set("gifHotKeyCode", 82);
        settingsService.Set("gifHotKeyModifiers", 7);
        settingsService.Set("ocrHotKeyCode", 84);
        settingsService.Set("ocrHotKeyModifiers", 6);
        settingsService.Set("screenshotScreenHotKeyCode", 65);
        settingsService.Set("screenshotScreenHotKeyModifiers", 6);
        settingsService.Set("stopRecordingHotKeyCode", 83);
        settingsService.Set("stopRecordingHotKeyModifiers", 6);

        var settings = new CaptureSettings(settingsService);

        Assert.Equal(80, settings.ScreenshotHotKeyCode);
        Assert.Equal(4, settings.ScreenshotHotKeyModifiers);
        Assert.Equal(81, settings.VideoHotKeyCode);
        Assert.Equal(5, settings.VideoHotKeyModifiers);
        Assert.Equal(82, settings.GifHotKeyCode);
        Assert.Equal(7, settings.GifHotKeyModifiers);
        Assert.Equal(84, settings.OcrHotKeyCode);
        Assert.Equal(6, settings.OcrHotKeyModifiers);
        Assert.Equal(65, settings.ScreenshotScreenHotKeyCode);
        Assert.Equal(6, settings.ScreenshotScreenHotKeyModifiers);
        Assert.Equal(83, settings.StopRecordingHotKeyCode);
        Assert.Equal(6, settings.StopRecordingHotKeyModifiers);

        settings.ResetToDefaults();

        Assert.Equal(53, settings.ScreenshotHotKeyCode);
        Assert.Equal(6, settings.ScreenshotHotKeyModifiers);
        Assert.Equal(0, settings.VideoHotKeyCode);
        Assert.Equal(0, settings.VideoHotKeyModifiers);
        Assert.Equal(0, settings.GifHotKeyCode);
        Assert.Equal(0, settings.GifHotKeyModifiers);
        Assert.Equal(0, settings.StopRecordingHotKeyCode);
        Assert.Equal(0, settings.StopRecordingHotKeyModifiers);
        Assert.Equal(0, settings.OcrHotKeyCode);
        Assert.Equal(0, settings.OcrHotKeyModifiers);
        Assert.Equal(0, settings.ScreenshotScreenHotKeyCode);
        Assert.Equal(0, settings.ScreenshotScreenHotKeyModifiers);
        Assert.Equal(CaptureSettings.DefaultSaveDirectory(CaptureType.Screenshot), settings.ScreenshotSaveDirectory);
        Assert.Equal(CaptureSettings.DefaultSaveDirectory(CaptureType.Video), settings.VideoSaveDirectory);
        Assert.Equal(CaptureSettings.DefaultSaveDirectory(CaptureType.Gif), settings.GifSaveDirectory);
        Assert.False(settings.ShouldShowCapturePickerAfterCapture(CaptureType.Screenshot));
        Assert.False(settings.ShouldShowCapturePickerAfterCapture(CaptureType.Video));
        Assert.False(settings.ShouldShowCapturePickerAfterCapture(CaptureType.Gif));
    }

    [Fact]
    public void MicrophoneLimiterEnabled_RoundTripsAndResetsToTrue()
    {
        var settingsService = new TestSettingsService();
        var settings = new CaptureSettings(settingsService);

        settings.MicrophoneLimiterEnabled = false;

        Assert.False(settings.MicrophoneLimiterEnabled);
        Assert.False(settingsService.Get("microphoneLimiterEnabled", true));

        settings.ResetToDefaults();

        Assert.True(settings.MicrophoneLimiterEnabled);
    }

    [Fact]
    public void AudioOffsetMilliseconds_RoundTripsAndResetsToZero()
    {
        var settingsService = new TestSettingsService();
        var settings = new CaptureSettings(settingsService);

        settings.AudioOffsetMilliseconds = -150;

        Assert.Equal(-150, settings.AudioOffsetMilliseconds);
        Assert.Equal(-150, settingsService.Get("audioOffsetMilliseconds", 0));

        settings.ResetToDefaults();

        Assert.Equal(0, settings.AudioOffsetMilliseconds);
    }

    [Theory]
    [InlineData(600, 500)]
    [InlineData(500, 500)]
    [InlineData(-500, -500)]
    [InlineData(-9999, -500)]
    public void AudioOffsetMilliseconds_ClampsToSupportedRange(int requested, int expected)
    {
        var settingsService = new TestSettingsService();
        var settings = new CaptureSettings(settingsService);

        settings.AudioOffsetMilliseconds = requested;

        Assert.Equal(expected, settings.AudioOffsetMilliseconds);
        Assert.Equal(expected, settingsService.Get("audioOffsetMilliseconds", 0));
    }

    [Fact]
    public void AudioOffsetMilliseconds_ClampsOutOfRangeStoredValueOnRead()
    {
        // A value written by an older/newer build or edited by hand must never leak outside the range.
        var settingsService = new TestSettingsService();
        settingsService.Set("audioOffsetMilliseconds", 2000);
        var settings = new CaptureSettings(settingsService);

        Assert.Equal(CaptureSettings.MaxAudioOffsetMilliseconds, settings.AudioOffsetMilliseconds);
    }

    [Fact]
    public void TeleprompterDisplaySizes_DefaultToMediumAndRoundTrip()
    {
        var settingsService = new TestSettingsService();
        var settings = new CaptureSettings(settingsService);

        Assert.Equal(TeleprompterDisplaySize.Medium, settings.TeleprompterFontSize);
        Assert.Equal(TeleprompterDisplaySize.Medium, settings.TeleprompterPanelHeight);

        settings.TeleprompterFontSize = TeleprompterDisplaySize.Large;
        settings.TeleprompterPanelHeight = TeleprompterDisplaySize.Small;

        Assert.Equal(TeleprompterDisplaySize.Large, settings.TeleprompterFontSize);
        Assert.Equal(TeleprompterDisplaySize.Small, settings.TeleprompterPanelHeight);
        // Persisted as the same lowercase tokens the macOS app uses.
        Assert.Equal("large", settingsService.Get("teleprompterFontSize", string.Empty));
        Assert.Equal("small", settingsService.Get("teleprompterPanelHeight", string.Empty));

        settings.ResetToDefaults();

        Assert.Equal(TeleprompterDisplaySize.Medium, settings.TeleprompterFontSize);
        Assert.Equal(TeleprompterDisplaySize.Medium, settings.TeleprompterPanelHeight);
    }

    [Fact]
    public void TeleprompterDisplaySizes_UnknownPersistedValueFallsBackToMedium()
    {
        var settingsService = new TestSettingsService();
        settingsService.Set("teleprompterFontSize", "gigantic");
        var settings = new CaptureSettings(settingsService);

        Assert.Equal(TeleprompterDisplaySize.Medium, settings.TeleprompterFontSize);
    }

    [Theory]
    [InlineData(TeleprompterDisplaySize.Small, 20, 120)]
    [InlineData(TeleprompterDisplaySize.Medium, 24, 140)]
    [InlineData(TeleprompterDisplaySize.Large, 30, 220)]
    public void TeleprompterDisplaySize_PresetsMatchMacParity(TeleprompterDisplaySize size, double fontSize, double panelHeight)
    {
        Assert.Equal(fontSize, size.FontSize());
        Assert.Equal(panelHeight, size.PanelHeight());
        Assert.Equal(panelHeight - TeleprompterDisplaySizeExtensions.PanelVerticalPaddingDip, size.ViewportHeight());
    }

    [Fact]
    public void RoundTrip_StoresExpectedValues()
    {
        var settings = CreateSettings();

        settings.CopyScreenshotToClipboard = false;
        settings.UseDefaultSaveDirectories = false;
        settings.ScreenshotSaveDirectory = @"C:\Captures\Screenshots";
        settings.VideoSaveDirectory = @"C:\Captures\Videos";
        settings.GifSaveDirectory = @"C:\Captures\Gifs";
        settings.GifFrameRate = 24.5;
        settings.VideoFrameRate = 60;
        settings.KeepDisplayAwakeWhileRecording = false;
        settings.FileNameTemplate = "Custom {date}";
        settings.MultiMonitorCaptureMode = MultiMonitorCaptureMode.UnderCursor;
        settings.WebcamEnabled = true;
        settings.SelectedWebcamId = "webcam-1";
        settings.WebcamShape = WebcamShape.RoundedRectangle;
        settings.WebcamSizePreset = WebcamSizePreset.Large;
        settings.WebcamCornerPosition = WebcamCornerPosition.TopLeft;
        settings.WebcamCornerRadius = 16.0;

        Assert.False(settings.CopyScreenshotToClipboard);
        Assert.False(settings.UseDefaultSaveDirectories);
        Assert.Equal(@"C:\Captures\Screenshots", settings.ScreenshotSaveDirectory);
        Assert.Equal(@"C:\Captures\Videos", settings.VideoSaveDirectory);
        Assert.Equal(@"C:\Captures\Gifs", settings.GifSaveDirectory);
        Assert.Equal(24.5, settings.GifFrameRate);
        Assert.Equal(60, settings.VideoFrameRate);
        Assert.False(settings.KeepDisplayAwakeWhileRecording);
        Assert.Equal("Custom {date}", settings.FileNameTemplate);
        Assert.Equal(MultiMonitorCaptureMode.UnderCursor, settings.MultiMonitorCaptureMode);
        Assert.True(settings.WebcamEnabled);
        Assert.Equal("webcam-1", settings.SelectedWebcamId);
        Assert.Equal(WebcamShape.RoundedRectangle, settings.WebcamShape);
        Assert.Equal(WebcamSizePreset.Large, settings.WebcamSizePreset);
        Assert.Equal(WebcamCornerPosition.TopLeft, settings.WebcamCornerPosition);
        Assert.Equal(16.0, settings.WebcamCornerRadius);
    }

    [Fact]
    public void WebcamSettings_ParsePersistedStringsAndCornerRadiusSentinel()
    {
        var settingsService = new TestSettingsService();
        settingsService.Set("webcamShape", "rectangle");
        settingsService.Set("webcamSize", "small");
        settingsService.Set("webcamCorner", "topRight");
        settingsService.Set("webcamCornerRadius", -1.0);
        var settings = new CaptureSettings(settingsService);

        Assert.Equal(WebcamShape.Rectangle, settings.WebcamShape);
        Assert.Equal(WebcamSizePreset.Small, settings.WebcamSizePreset);
        Assert.Equal(WebcamCornerPosition.TopRight, settings.WebcamCornerPosition);
        Assert.Null(settings.WebcamCornerRadius);

        settings.WebcamShape = WebcamShape.Circle;
        settings.WebcamSizePreset = WebcamSizePreset.Medium;
        settings.WebcamCornerPosition = WebcamCornerPosition.BottomLeft;
        settings.WebcamCornerRadius = null;

        Assert.Equal(WebcamShape.Circle, settings.WebcamShape);
        Assert.Equal(WebcamSizePreset.Medium, settings.WebcamSizePreset);
        Assert.Equal(WebcamCornerPosition.BottomLeft, settings.WebcamCornerPosition);
        Assert.Null(settings.WebcamCornerRadius);
    }

    [Fact]
    public void MultiMonitorCaptureMode_UsesLegacyAlwaysCaptureMainDisplay_WhenModeIsMissing()
    {
        var mainDisplaySettingsService = new TestSettingsService();
        mainDisplaySettingsService.Set("alwaysCaptureMainDisplay", true);
        var mainDisplaySettings = new CaptureSettings(mainDisplaySettingsService);

        Assert.Equal(MultiMonitorCaptureMode.MainDisplay, mainDisplaySettings.MultiMonitorCaptureMode);

        var pickerSettingsService = new TestSettingsService();
        pickerSettingsService.Set("alwaysCaptureMainDisplay", false);
        var pickerSettings = new CaptureSettings(pickerSettingsService);

        Assert.Equal(MultiMonitorCaptureMode.Picker, pickerSettings.MultiMonitorCaptureMode);
    }

    [Fact]
    public void ImageFormat_RoundTripsThroughScreenshotFormat()
    {
        var settings = CreateSettings();

        settings.ImageFormat = ImageFormat.Png;

        Assert.Equal("png", settings.ScreenshotFormat);
        Assert.Equal(ImageFormat.Png, settings.ImageFormat);

        settings.ImageFormat = ImageFormat.Jpeg;

        Assert.Equal("jpg", settings.ScreenshotFormat);
        Assert.Equal(ImageFormat.Jpeg, settings.ImageFormat);

        settings.ImageFormat = ImageFormat.Webp;

        Assert.Equal("webp", settings.ScreenshotFormat);
        Assert.Equal(ImageFormat.Webp, settings.ImageFormat);

        settings.ScreenshotFormat = "WEBP";
        Assert.Equal(ImageFormat.Webp, settings.ImageFormat);
    }

    [Fact]
    public void ShouldCopyToClipboard_And_ShouldShowCapturePicker_ReturnPerTypeValues()
    {
        var settings = CreateSettings();

        settings.CopyScreenshotToClipboard = true;
        settings.CopyVideoToClipboard = false;
        settings.CopyGifToClipboard = true;
        settings.ShowScreenshotCapturePicker = true;
        settings.ShowVideoCapturePicker = false;
        settings.ShowGifCapturePicker = true;

        Assert.True(settings.ShouldCopyToClipboard(CaptureType.Screenshot));
        Assert.False(settings.ShouldCopyToClipboard(CaptureType.Video));
        Assert.True(settings.ShouldCopyToClipboard(CaptureType.Gif));

        Assert.True(settings.ShouldShowCapturePicker(CaptureType.Screenshot));
        Assert.False(settings.ShouldShowCapturePicker(CaptureType.Video));
        Assert.True(settings.ShouldShowCapturePicker(CaptureType.Gif));
    }

    [Fact]
    public void CapturePickerAfterCapture_IsConfiguredPerTypeAndRequiresTheBeforePicker()
    {
        var settings = CreateSettings();

        settings.ShowScreenshotCapturePickerAfterCapture = true;
        settings.ShowVideoCapturePickerAfterCapture = true;
        settings.ShowGifCapturePickerAfterCapture = true;

        Assert.True(settings.ShouldShowCapturePickerAfterCapture(CaptureType.Screenshot));
        Assert.True(settings.ShouldShowCapturePickerAfterCapture(CaptureType.Video));
        Assert.True(settings.ShouldShowCapturePickerAfterCapture(CaptureType.Gif));

        settings.ShowVideoCapturePicker = false;

        Assert.False(settings.ShowVideoCapturePickerAfterCapture);
        Assert.False(settings.ShouldShowCapturePickerAfterCapture(CaptureType.Video));
        Assert.True(settings.ShouldShowCapturePickerAfterCapture(CaptureType.Screenshot));
        Assert.True(settings.ShouldShowCapturePickerAfterCapture(CaptureType.Gif));
    }

    [Fact]
    public void MouseClickStyleFor_GifAndScreenshot_UsesExpectedValues()
    {
        var settings = CreateSettings();

        settings.GifMouseClicksUseVideoSettings = true;
        settings.VideoMouseClickColorHex = "#112233";
        settings.VideoMouseClickSize = 12.5;
        settings.VideoMouseClickStrokeWidth = 4.5;
        settings.VideoMouseClickOpacity = 0.2;
        settings.VideoMouseClickDuration = 1.25;

        var gifStyle = settings.MouseClickOverlayStyleFor(CaptureType.Gif);

        Assert.Equal("#112233", gifStyle.ColorHex);
        Assert.Equal(12.5, gifStyle.Size);
        Assert.Equal(4.5, gifStyle.StrokeWidth);
        Assert.Equal(0.2, gifStyle.Opacity);
        Assert.Equal(1.25, gifStyle.DurationSeconds);

        var screenshotStyle = settings.MouseClickOverlayStyleFor(CaptureType.Screenshot);

        Assert.Equal("#FFFFFF", screenshotStyle.ColorHex);
        Assert.Equal(32.0, screenshotStyle.Size);
        Assert.Equal(3.0, screenshotStyle.StrokeWidth);
        Assert.Equal(0.85, screenshotStyle.Opacity);
        Assert.Equal(0.45, screenshotStyle.DurationSeconds);
    }

    [Fact]
    public void ShouldShowMouseClickVisuals_And_SetShowMouseClickVisuals_HonorsGifMode()
    {
        var settings = CreateSettings();

        settings.GifMouseClicksUseVideoSettings = true;
        settings.ShowMouseClickVisualsInVideo = true;
        settings.ShowMouseClickVisualsInGif = false;

        Assert.True(settings.ShouldShowMouseClickVisuals(CaptureType.Gif));

        settings.SetShowMouseClickVisuals(false, CaptureType.Gif);

        Assert.False(settings.ShowMouseClickVisualsInVideo);

        settings.GifMouseClicksUseVideoSettings = false;
        settings.ShowMouseClickVisualsInGif = true;

        Assert.True(settings.ShouldShowMouseClickVisuals(CaptureType.Gif));

        settings.SetShowMouseClickVisuals(false, CaptureType.Gif);

        Assert.False(settings.ShowMouseClickVisualsInGif);
    }

    [Fact]
    public void ResetToDefaults_ClearsAnalyticsCacheSoStaleDataCannotReappear()
    {
        var settingsService = new TestSettingsService();
        var analytics = new ClipAnalyticsService(settingsService);
        var settings = new CaptureSettings(settingsService, analytics);

        settings.FileNameTemplate = "Changed";
        settings.CopyScreenshotToClipboard = false;
        settings.GifFrameRate = 99;
        settings.KeepDisplayAwakeWhileRecording = false;
        analytics.RecordCapture(CaptureType.Screenshot);
        analytics.RecordCapture(CaptureType.Video);

        settings.ResetToDefaults();

        Assert.Equal("TinyClips {date} at {time}", settings.FileNameTemplate);
        Assert.True(settings.CopyScreenshotToClipboard);
        Assert.Equal(10.0, settings.GifFrameRate);
        Assert.True(settings.KeepDisplayAwakeWhileRecording);
        Assert.Equal(string.Empty, settingsService.Get("captureAnalyticsHistoryV1", string.Empty));

        // Regression check: recording after reset must not resurrect the cleared history by
        // re-serializing a stale in-memory cache that ResetToDefaults() didn't know about.
        analytics.RecordCapture(CaptureType.Gif);
        var today = Assert.Single(analytics.GetDailyCounts(1));
        Assert.Equal(0, today.ScreenshotCount);
        Assert.Equal(0, today.VideoCount);
        Assert.Equal(1, today.GifCount);
    }

    [Fact]
    public void TeleprompterSettings_DefaultToHiddenOverlayWithNoTranscript()
    {
        var settings = CreateSettings();

        Assert.False(settings.TeleprompterEnabled);
        Assert.Equal(string.Empty, settings.TeleprompterTranscript);
        Assert.Equal(20.0, settings.TeleprompterScrollSpeed);
        Assert.Equal(-1.0, settings.TeleprompterPosX);
        Assert.Equal(-1.0, settings.TeleprompterPosY);
        Assert.Equal(string.Empty, settings.TeleprompterMonitorDeviceName);
    }

    [Fact]
    public void ScreenshotEditorNativeSize_DefaultsFalse_RoundTrips_AndResetRestoresDefault()
    {
        var settingsService = new TestSettingsService();
        var settings = new CaptureSettings(settingsService);

        Assert.False(settings.ScreenshotEditorNativeSize);

        settings.ScreenshotEditorNativeSize = true;
        Assert.True(settings.ScreenshotEditorNativeSize);
        Assert.True(settingsService.Get("screenshotEditorNativeSize", false));

        settings.ResetToDefaults();
        Assert.False(settings.ScreenshotEditorNativeSize);
        Assert.False(settingsService.Get("screenshotEditorNativeSize", true));
    }

    [Fact]
    public void ScreenshotEditorExpandCanvasForAnnotations_DefaultsTrue_RoundTrips_AndResetRestoresDefault()
    {
        var settingsService = new TestSettingsService();
        var settings = new CaptureSettings(settingsService);

        Assert.True(settings.ScreenshotEditorExpandCanvasForAnnotations);

        settings.ScreenshotEditorExpandCanvasForAnnotations = false;
        Assert.False(settings.ScreenshotEditorExpandCanvasForAnnotations);
        Assert.False(settingsService.Get("screenshotEditorExpandCanvasForAnnotations", true));

        settings.ResetToDefaults();
        Assert.True(settings.ScreenshotEditorExpandCanvasForAnnotations);
        Assert.True(settingsService.Get("screenshotEditorExpandCanvasForAnnotations", false));
    }

    [Fact]
    public void ScreenshotEditorToolDefaults_RememberChangedFieldsAcrossEditorsAndReset()
    {
        var store = new TestSettingsService();
        var settings = new CaptureSettings(store);
        var initial = settings.ReadScreenshotEditorToolDefaults();
        var ink = Windows.UI.Color.FromArgb(255, 40, 90, 120);
        var fill = Windows.UI.Color.FromArgb(128, 10, 20, 30);
        settings.RememberScreenshotEditorToolDefaults(initial, initial with
        {
            Strokes = initial.Strokes with
            {
                Rectangle = initial.Strokes.Rectangle with { Width = 17 },
                Arrow = initial.Strokes.Arrow with { Width = 9 },
            },
        });
        settings.RememberScreenshotEditorToolDefaults(initial, initial with
        {
            Strokes = initial.Strokes with
            {
                Rectangle = initial.Strokes.Rectangle with { Ink = ink, HasFill = true, Fill = fill },
            },
            Labels = initial.Labels with { Thought = initial.Labels.Thought with { Bold = true } },
        });

        var reopened = new CaptureSettings(store);
        var tools = reopened.ReadScreenshotEditorToolDefaults();
        Assert.Equal(initial.Strokes.Rectangle with { Width = 17, Ink = ink, HasFill = true, Fill = fill }, tools.Strokes.Rectangle);
        Assert.Equal(9, tools.Strokes.Arrow.Width);
        Assert.Equal(initial.Strokes.Ellipse, tools.Strokes.Ellipse);
        Assert.True(tools.Labels.Thought.Bold);
        Assert.Equal(initial.Labels.Plain, tools.Labels.Plain);

        reopened.ResetToDefaults();
        Assert.Equal(ScreenshotLookTools.Default, new CaptureSettings(store).ReadScreenshotEditorToolDefaults());
    }

    [Fact]
    public void ScreenshotEditorToolDefaults_DoNotOverwriteUnreadableSettings()
    {
        const string key = "screenshotEditorToolDefaults";
        var store = new TestSettingsService();
        store.SetLargeText(key, """{"strokes":{}}""");
        var settings = new CaptureSettings(store);
        var initial = ScreenshotLookTools.Default;
        Assert.Throws<InvalidDataException>(() => settings.ReadScreenshotEditorToolDefaults());
        Assert.Throws<InvalidDataException>(() => settings.RememberScreenshotEditorToolDefaults(initial, initial with { Radius = 9 }));
        Assert.Equal("""{"strokes":{}}""", store.GetLargeText(key, string.Empty));
    }

    [Fact]
    public void ConfirmEditorEscape_DefaultsTrue_RoundTrips_AndResetRestoresDefault()
    {
        var settingsService = new TestSettingsService();
        var settings = new CaptureSettings(settingsService);

        Assert.True(settings.ConfirmEditorEscape);

        settings.ConfirmEditorEscape = false;
        Assert.False(settings.ConfirmEditorEscape);
        Assert.False(settingsService.Get("confirmEditorEscape", true));

        settings.ResetToDefaults();
        Assert.True(settings.ConfirmEditorEscape);
        Assert.True(settingsService.Get("confirmEditorEscape", false));
    }

    [Fact]
    public void TeleprompterSettings_RoundTripThroughPersistedKeys()
    {
        var settingsService = new TestSettingsService();
        var settings = new CaptureSettings(settingsService);

        settings.TeleprompterEnabled = true;
        settings.TeleprompterTranscript = "Hello\nworld";
        settings.TeleprompterScrollSpeed = 120.5;
        settings.TeleprompterPosX = 640.0;
        settings.TeleprompterPosY = 42.25;
        settings.TeleprompterMonitorDeviceName = @"\\.\DISPLAY2";

        Assert.True(settings.TeleprompterEnabled);
        Assert.Equal("Hello\nworld", settings.TeleprompterTranscript);
        Assert.Equal(120.5, settings.TeleprompterScrollSpeed);
        Assert.Equal(120.5, new CaptureSettings(settingsService).TeleprompterScrollSpeed);
        Assert.Equal(640.0, settings.TeleprompterPosX);
        Assert.Equal(42.25, settings.TeleprompterPosY);
        Assert.Equal(@"\\.\DISPLAY2", settings.TeleprompterMonitorDeviceName);

        Assert.True(settingsService.Get("teleprompterEnabled", false));
        Assert.Equal("Hello\nworld", settingsService.Get("teleprompterTranscript", string.Empty));
        Assert.Equal(120.5, settingsService.Get("teleprompterScrollSpeed", 20.0));
        Assert.Equal(640.0, settingsService.Get("teleprompterPosX", -1.0));
        Assert.Equal(42.25, settingsService.Get("teleprompterPosY", -1.0));
        Assert.Equal(@"\\.\DISPLAY2", settingsService.Get("teleprompterMonitorDeviceName", string.Empty));
    }

    [Fact]
    public void ResetToDefaults_RestoresTeleprompterDefaults()
    {
        var settings = CreateSettings();

        settings.TeleprompterEnabled = true;
        settings.TeleprompterTranscript = "Script";
        settings.TeleprompterScrollSpeed = 180.0;
        settings.TeleprompterPosX = 100.0;
        settings.TeleprompterPosY = 200.0;
        settings.TeleprompterMonitorDeviceName = @"\\.\DISPLAY2";

        settings.ResetToDefaults();

        Assert.False(settings.TeleprompterEnabled);
        Assert.Equal(string.Empty, settings.TeleprompterTranscript);
        Assert.Equal(20.0, settings.TeleprompterScrollSpeed);
        Assert.Equal(-1.0, settings.TeleprompterPosX);
        Assert.Equal(-1.0, settings.TeleprompterPosY);
        Assert.Equal(string.Empty, settings.TeleprompterMonitorDeviceName);
    }

    private static ICaptureSettings CreateSettings() => new CaptureSettings(new TestSettingsService());

    private sealed class TestSettingsService : ISettingsService, ILargeTextSettingsService
    {
        private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);

        public AppTheme Theme { get; set; }

        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue)
        {
            if (_values.TryGetValue(key, out var value))
            {
                if (value is T typedValue)
                {
                    return typedValue;
                }

                if (value is string stringValue && typeof(T).IsEnum)
                {
                    return (T)Enum.Parse(typeof(T), stringValue, true);
                }
            }

            return defaultValue;
        }

        public void Set<T>(string key, T value)
        {
            _values[key] = value is null ? string.Empty : value;
        }

        public string GetLargeText(string key, string defaultValue) => Get(key, defaultValue);

        public void SetLargeText(string key, string value) => Set(key, value);
    }
}
