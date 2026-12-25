using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class CaptureSettingsStudioTests
{
    private const long BytesPerGigabyte = 1024L * 1024 * 1024;

    [Fact]
    public void DemoKitChoicesPersistAndResetIndependentlyOfVideoExportDefaults()
    {
        var settings = Create(out var service);
        var chosen = StudioDemoKitPreset.Default with { Outputs = StudioDemoKitOutputs.Still | StudioDemoKitOutputs.Loop, LimitMb = 2 };
        var video = settings.StudioExportQuality;
        settings.DemoKitPreset = chosen;
        var reopened = new CaptureSettings(service);
        Assert.Equal(chosen, reopened.DemoKitPreset);
        Assert.Equal(video, reopened.StudioExportQuality);
        reopened.ResetToDefaults();
        Assert.Equal(StudioDemoKitPreset.Default, new CaptureSettings(service).DemoKitPreset);
    }

    [Fact]
    public void Defaults_KeepOrdinaryVideoAndStudioStorageSettings()
    {
        var settings = Create(out _);

        Assert.True(settings.ShowTrimmer);
        Assert.Equal(30, settings.StudioSourceRetentionDays);
        Assert.Equal(10, settings.StudioStorageCapGigabytes);
        Assert.Null(settings.StudioDefaultStyleId);
    }

    [Fact]
    public void TheCaptionModel_DefaultsToBase_AndIsKept()
    {
        var settings = Create(out var service);

        Assert.Equal("Base", settings.StudioCaptionModelId);

        settings.StudioCaptionModelId = "Small";

        Assert.Equal("Small", new CaptureSettings(service).StudioCaptionModelId);
    }

    [Fact]
    public void PreviouslyDisabledStudio_PreservesProjectsWithoutRepeatedlyResettingStorageRules()
    {
        var service = new TestSettingsService();
        service.Set("studioPreviewEnabled", false);
        service.Set("studioSourceRetentionDays", 14);
        service.Set("studioStorageCapGigabytes", 5);
        service.Set("showTrimmer", false);
        service.Set("hasCompletedOnboarding", true);

        var settings = new CaptureSettings(service);
        Assert.Equal(0, settings.StudioSourceRetentionDays);
        Assert.Equal(0, settings.StudioStorageCapGigabytes);
        Assert.False(settings.ShowTrimmer);

        settings.StudioSourceRetentionDays = 7;
        settings.StudioStorageCapGigabytes = 2;
        var reopened = new CaptureSettings(service);
        Assert.Equal(7, reopened.StudioSourceRetentionDays);
        Assert.Equal(2, reopened.StudioStorageCapGigabytes);
    }

    [Fact]
    public void PreviouslyEnabledStudio_KeepsItsStorageRules()
    {
        var service = new TestSettingsService();
        service.Set("studioPreviewEnabled", true);
        service.Set("studioSourceRetentionDays", 14);
        service.Set("studioStorageCapGigabytes", 5);

        var settings = new CaptureSettings(service);

        Assert.Equal(14, settings.StudioSourceRetentionDays);
        Assert.Equal(5, settings.StudioStorageCapGigabytes);
    }

    /// <summary>
    /// Until 7 October there was an After recording choice, stored as "videoAfterRecording",
    /// with Open in Studio as one of three. A value that is still stored is left where it is
    /// and read by nothing: the trimmer switch says what it says, whatever was chosen there.
    /// </summary>
    [Theory]
    [InlineData("studio", true)]
    [InlineData("studio", false)]
    [InlineData("save", true)]
    [InlineData("trimmer", false)]
    public void AnAfterRecordingChoiceStoredByAnEarlierBuild_IsReadByNothing_AndIsLeftWhereItIs(string stored, bool showTrimmer)
    {
        var settings = Create(out var service);
        service.Set("videoAfterRecording", stored);
        service.Set("showTrimmer", showTrimmer);

        Assert.Equal(showTrimmer, settings.ShowTrimmer);

        settings.ShowTrimmer = !showTrimmer;
        Assert.Equal(!showTrimmer, settings.ShowTrimmer);
        Assert.Equal(stored, service.Get("videoAfterRecording", string.Empty));

        settings.ResetToDefaults();
        Assert.True(settings.ShowTrimmer);
        Assert.Equal(stored, service.Get("videoAfterRecording", string.Empty));
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(45, 45)]
    [InlineData(365, 365)]
    [InlineData(366, 365)]
    public void StudioSourceRetentionDays_ClampsToSupportedRange(int requested, int expected)
    {
        var settings = Create(out var service);

        settings.StudioSourceRetentionDays = requested;

        Assert.Equal(expected, settings.StudioSourceRetentionDays);
        Assert.Equal(expected, service.Get("studioSourceRetentionDays", -1));

        // A value stored by another build or edited by hand is clamped when read.
        service.Set("studioSourceRetentionDays", requested);
        Assert.Equal(expected, settings.StudioSourceRetentionDays);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(25, 25)]
    [InlineData(500, 500)]
    [InlineData(501, 500)]
    public void StudioStorageCapGigabytes_ClampsToSupportedRange(int requested, int expected)
    {
        var settings = Create(out var service);

        settings.StudioStorageCapGigabytes = requested;

        Assert.Equal(expected, settings.StudioStorageCapGigabytes);
        Assert.Equal(expected, service.Get("studioStorageCapGigabytes", -1));

        service.Set("studioStorageCapGigabytes", requested);
        Assert.Equal(expected, settings.StudioStorageCapGigabytes);
    }

    [Fact]
    public void StudioPlanPaneWidth_DefaultsWide_AndIsKept()
    {
        var settings = Create(out var service);

        Assert.Equal(CaptureSettings.DefaultStudioPlanPaneWidth, settings.StudioPlanPaneWidth);
        Assert.True(settings.StudioPlanPaneWidth > 280);

        settings.StudioPlanPaneWidth = 420;

        Assert.Equal(420, new CaptureSettings(service).StudioPlanPaneWidth);
    }

    [Theory]
    [InlineData(100, 280)]
    [InlineData(280, 280)]
    [InlineData(333, 333)]
    [InlineData(560, 560)]
    [InlineData(900, 560)]
    [InlineData(double.NaN, 360)]
    [InlineData(double.PositiveInfinity, 360)]
    public void StudioPlanPaneWidth_ClampsToSupportedRange(double requested, double expected)
    {
        var settings = Create(out var service);

        settings.StudioPlanPaneWidth = requested;
        Assert.Equal(expected, settings.StudioPlanPaneWidth);

        // A value stored by another build or edited by hand is clamped when read.
        service.Set("studioPlanPaneWidth", requested);
        Assert.Equal(expected, settings.StudioPlanPaneWidth);
    }

    [Fact]
    public void GetStudioCleanupOptions_UsesTheRetentionAndStorageSettings()
    {
        var settings = Create(out _);

        Assert.Equal(new StudioCleanupOptions(), settings.GetStudioCleanupOptions());

        settings.StudioSourceRetentionDays = 7;
        settings.StudioStorageCapGigabytes = 500;

        var options = settings.GetStudioCleanupOptions();

        Assert.Equal(7, options.RetentionDays);
        Assert.Equal(500 * BytesPerGigabyte, options.SizeCapBytes);
    }

    [Fact]
    public void GetStudioCleanupOptions_ZeroSwitchesBothRulesOff()
    {
        var settings = Create(out _);
        settings.StudioSourceRetentionDays = 0;
        settings.StudioStorageCapGigabytes = 0;

        var options = settings.GetStudioCleanupOptions();

        Assert.Equal(0, options.RetentionDays);
        Assert.Equal(0, options.SizeCapBytes);

        // With both rules off an old, large, exported project is kept.
        var now = DateTimeOffset.UtcNow;
        var old = new StudioProjectSummary(
            "11111111-2222-3333-4444-555555555555",
            "Old",
            now.AddDays(-400),
            now.AddDays(-400),
            IsDraft: false,
            IsFlat: false,
            KeepSources: false,
            SizeBytes: 900 * BytesPerGigabyte,
            ExternalVideoExists: true);
        Assert.Empty(StudioCleanupPolicy.Plan([old], now, options).ProjectIdsToDelete);
    }

    [Fact]
    public void StudioDefaultStyleId_IsNullByDefault_AndRoundTripsThroughItsOwnKey()
    {
        var settings = Create(out var service);
        Assert.Null(settings.StudioDefaultStyleId);

        settings.StudioDefaultStyleId = "  0f8fad5b-d9cb-469f-a165-70867728950e ";

        Assert.Equal("0f8fad5b-d9cb-469f-a165-70867728950e", settings.StudioDefaultStyleId);
        Assert.Equal("0f8fad5b-d9cb-469f-a165-70867728950e", service.Get("studioDefaultStyleId", "unset"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void StudioDefaultStyleId_ABlankValueClearsTheDefault(string? value)
    {
        var settings = Create(out var service);
        settings.StudioDefaultStyleId = "0f8fad5b-d9cb-469f-a165-70867728950e";

        settings.StudioDefaultStyleId = value;

        Assert.Null(settings.StudioDefaultStyleId);
        Assert.Equal(string.Empty, service.Get("studioDefaultStyleId", "unset"));
    }

    [Fact]
    public void StudioProjectFolder_IsEmptyForTheDefault_AndRoundTripsThroughItsOwnKey()
    {
        var settings = Create(out var service);
        Assert.Equal(string.Empty, settings.StudioProjectFolder);

        var chosen = @"D:\Projects" + "\u00A0";
        settings.StudioProjectFolder = chosen;

        Assert.Equal(chosen, settings.StudioProjectFolder);
        Assert.Equal(chosen, service.Get("studioProjectFolder", "unset"));

        settings.StudioProjectFolder = null!;
        Assert.Equal(string.Empty, settings.StudioProjectFolder);
    }

    [Fact]
    public void ResetToDefaults_RestoresStudioDefaults()
    {
        var settings = Create(out var service);
        settings.ShowTrimmer = false;
        settings.StudioSourceRetentionDays = 90;
        settings.StudioStorageCapGigabytes = 250;
        settings.StudioPlanPaneWidth = 500;
        settings.StudioDefaultStyleId = "0f8fad5b-d9cb-469f-a165-70867728950e";
        settings.StudioProjectFolder = @"D:\Projects";

        settings.ResetToDefaults();

        Assert.Equal(CaptureSettings.DefaultStudioPlanPaneWidth, settings.StudioPlanPaneWidth);
        Assert.Equal(string.Empty, settings.StudioProjectFolder);
        Assert.True(settings.ShowTrimmer);
        Assert.Equal(30, settings.StudioSourceRetentionDays);
        Assert.Equal(10, settings.StudioStorageCapGigabytes);
        Assert.Null(settings.StudioDefaultStyleId);
        Assert.Equal(30, service.Get("studioSourceRetentionDays", -1));
        Assert.Equal(10, service.Get("studioStorageCapGigabytes", -1));
        Assert.Equal(string.Empty, service.Get("studioDefaultStyleId", "unset"));
    }

    private static CaptureSettings Create(out TestSettingsService service)
    {
        service = new TestSettingsService();
        return new CaptureSettings(service);
    }

    private sealed class TestSettingsService : ISettingsService
    {
        private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);

        public AppTheme Theme { get; set; }

        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typedValue ? typedValue : defaultValue;

        public void Set<T>(string key, T value) => _values[key] = value is null ? string.Empty : value;
    }
}
