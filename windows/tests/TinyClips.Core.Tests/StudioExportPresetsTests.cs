using System.Text.Json;
using TinyClips.Core.Automation;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioExportPresetsTests
{
    private static JsonElement Fixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "export", "presets.json");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement;
    }

    private static StudioSize SizeOf(JsonElement size) =>
        new(size.GetProperty("width").GetDouble(), size.GetProperty("height").GetDouble());

    private static StudioExportResolution Resolution(string id)
    {
        Assert.True(StudioExportPresets.TryParseResolution(id, out var resolution), id);
        return resolution;
    }

    private static StudioExportQuality Quality(string id)
    {
        Assert.True(StudioExportPresets.TryParseQuality(id, out var quality), id);
        return quality;
    }

    [Fact]
    public void SharedFixture_Sizes()
    {
        foreach (var testCase in Fixture().GetProperty("sizes").EnumerateArray())
        {
            var size = StudioExportPresets.GetSize(SizeOf(testCase.GetProperty("natural")), Resolution(testCase.GetProperty("resolution").GetString()!));
            Assert.Equal(SizeOf(testCase.GetProperty("expected")), size);
        }
    }

    [Fact]
    public void SharedFixture_OfferedResolutions()
    {
        foreach (var testCase in Fixture().GetProperty("offered").EnumerateArray())
        {
            var offered = StudioExportPresets.GetResolutionOptions(SizeOf(testCase.GetProperty("natural"))).Select(option => option.Id);
            Assert.Equal(testCase.GetProperty("expected").EnumerateArray().Select(id => id.GetString()!), offered);
        }
    }

    [Fact]
    public void SharedFixture_Bitrates()
    {
        foreach (var testCase in Fixture().GetProperty("bitrates").EnumerateArray())
        {
            var codec = testCase.GetProperty("codec").GetString() == "hevc" ? VideoCodec.Hevc : VideoCodec.H264;
            var bitrate = StudioExportPresets.GetVideoBitrate(
                testCase.GetProperty("width").GetDouble(),
                testCase.GetProperty("height").GetDouble(),
                testCase.GetProperty("frameRate").GetDouble(),
                codec,
                Quality(testCase.GetProperty("quality").GetString()!));
            Assert.Equal(testCase.GetProperty("expected").GetUInt32(), bitrate);
        }
    }

    [Fact]
    public void SharedFixture_Estimates()
    {
        foreach (var testCase in Fixture().GetProperty("estimates").EnumerateArray())
        {
            var bytes = StudioExportPresets.EstimateBytes(
                testCase.GetProperty("videoBitrate").GetUInt32(),
                testCase.GetProperty("duration").GetDouble(),
                testCase.GetProperty("hasSound").GetBoolean());
            Assert.Equal(testCase.GetProperty("expected").GetInt64(), bytes);
        }
    }

    [Theory]
    [InlineData(500_000, "Less than 1 MB")]
    [InlineData(71_303_168, "About 68 MB")]
    [InlineData(1_288_490_189, "About 1.2 GB")]
    public void EstimateText_ReadsInWholeMegabytesOrTenthsOfAGigabyte(long bytes, string expected)
    {
        Assert.Equal(expected, StudioExportPresets.GetEstimateText(bytes));
    }

    [Fact]
    public void Options_OfferTheSavedChoiceAndSayWhatItComesTo()
    {
        var options = new StudioExportOptionsModel(new StudioSize(3840, 2160), 30, VideoCodec.H264, 60, hasSound: true, StudioExportChoice.Default);

        Assert.Equal(StudioExportChoice.Default, options.Choice);
        Assert.Equal(new StudioSize(1920, 1080), options.Size);
        Assert.Equal("1920 × 1080 · 30 fps · H.264", options.DetailsText);
        Assert.Equal("About 68 MB", options.EstimateText);

        options.Choice = new StudioExportChoice(StudioExportResolution.P720, StudioExportQuality.Small);

        Assert.Equal("1280 × 720 · 30 fps · H.264", options.DetailsText);
        Assert.Equal(new StudioExportChoice(StudioExportResolution.P720, StudioExportQuality.Small), options.ChoiceToRemember);
    }

    [Fact]
    public void Options_OnASmallCanvas_OfferSourceAndKeepTheSavedResolutionUnlessItIsChanged()
    {
        var options = new StudioExportOptionsModel(new StudioSize(1280, 720), 30, VideoCodec.H264, 60, hasSound: false, StudioExportChoice.Default);

        Assert.Equal(StudioExportResolution.Source, options.Choice.Resolution);
        Assert.Equal(StudioExportResolution.P1080, options.ChoiceToRemember.Resolution);

        options.Choice = options.Choice with { Resolution = StudioExportResolution.P480 };

        Assert.Equal(StudioExportResolution.P480, options.ChoiceToRemember.Resolution);
    }

    [Fact]
    public void Options_OfferEveryQualityFromBestToSmallest()
    {
        var options = new StudioExportOptionsModel(new StudioSize(1920, 1080), 30, VideoCodec.H264, 10, hasSound: false, StudioExportChoice.Default);

        Assert.Equal(["best", "high", "standard", "small"], options.Qualities.Select(option => option.Id));
        Assert.True(options.Qualities.Zip(options.Qualities.Skip(1)).All(pair => pair.First.EstimatedBytes > pair.Second.EstimatedBytes));
    }

    [Fact]
    public void Settings_StartAt1080pAndHigh_AndKeepTheChoice()
    {
        var settings = new CaptureSettings(new MemorySettings());

        Assert.Equal(StudioExportChoice.Default, new StudioExportChoice(settings.StudioExportResolution, settings.StudioExportQuality));
        Assert.Equal(StudioExportResolution.P1080, StudioExportChoice.Default.Resolution);
        Assert.Equal(StudioExportQuality.High, StudioExportChoice.Default.Quality);

        settings.StudioExportResolution = StudioExportResolution.P2160;
        settings.StudioExportQuality = StudioExportQuality.Best;

        Assert.Equal(StudioExportResolution.P2160, settings.StudioExportResolution);
        Assert.Equal(StudioExportQuality.Best, settings.StudioExportQuality);
    }

    [Fact]
    public void Settings_SayWhenTheResolutionChanges_AndOnlyThen()
    {
        var settings = new CaptureSettings(new MemorySettings());
        var changes = 0;
        settings.StudioExportResolutionChanged += (_, _) => changes++;

        settings.StudioExportResolution = StudioExportChoice.Default.Resolution;
        settings.StudioExportQuality = StudioExportQuality.Best;
        Assert.Equal(0, changes);

        settings.StudioExportResolution = StudioExportResolution.P720;
        Assert.Equal(1, changes);

        new AutomationSettingsCatalog(settings).Set("studioExportResolution", JsonValue("480p"));
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Settings_AreAvailableToAgents_AndRefuseAnythingElse()
    {
        var settings = new CaptureSettings(new MemorySettings());
        var catalog = new AutomationSettingsCatalog(settings);

        catalog.Set("studioExportResolution", JsonValue("720p"));
        catalog.Set("studioExportQuality", JsonValue("small"));

        Assert.Equal(StudioExportResolution.P720, settings.StudioExportResolution);
        Assert.Equal(StudioExportQuality.Small, settings.StudioExportQuality);
        Assert.Throws<AutomationException>(() => catalog.Set("studioExportResolution", JsonValue("8k")));
        Assert.Throws<AutomationException>(() => catalog.Set("studioExportQuality", JsonValue("nice")));
        Assert.Equal(StudioExportResolution.P720, settings.StudioExportResolution);
    }

    private static System.Text.Json.Nodes.JsonNode JsonValue(string value) => System.Text.Json.Nodes.JsonValue.Create(value);

    [Fact]
    public void Audio_QualitiesChooseTheBitrateOfLossyFormats_AndWavIsLossless()
    {
        var qualities = new[] { StudioExportQuality.Small, StudioExportQuality.Standard, StudioExportQuality.High, StudioExportQuality.Best };
        Assert.Equal<int?>([96_000, 128_000, 160_000, 192_000], qualities.Select(quality => StudioAudioExportPresets.Bitrate(StudioAudioExportFormat.M4a, quality)));
        Assert.Equal<int?>([128_000, 192_000, 256_000, 320_000], qualities.Select(quality => StudioAudioExportPresets.Bitrate(StudioAudioExportFormat.Mp3, quality)));
        Assert.All(qualities, quality => Assert.Null(StudioAudioExportPresets.Bitrate(StudioAudioExportFormat.Wav, quality)));

        Assert.Equal(160_000 * 60 / 8, StudioAudioExportPresets.EstimateBytes(StudioAudioExportFormat.M4a, StudioExportQuality.High, 60));
        Assert.Equal(320_000 * 90 / 8, StudioAudioExportPresets.EstimateBytes(StudioAudioExportFormat.Mp3, StudioExportQuality.Best, 90));
        Assert.Equal((48_000L * 2 * 2 * 60) + 44, StudioAudioExportPresets.EstimateBytes(StudioAudioExportFormat.Wav, StudioExportQuality.Small, 60));
        Assert.Equal(44, StudioAudioExportPresets.EstimateBytes(StudioAudioExportFormat.Wav, StudioExportQuality.High, double.NaN));

        var options = StudioAudioExportPresets.GetQualityOptions(StudioAudioExportFormat.Mp3, 10);
        Assert.Equal(["best", "high", "standard", "small"], options.Select(option => option.Id));
        Assert.Equal("320 kbps", options[0].BitrateText);
        Assert.Equal(400_000, options[0].EstimatedBytes);
        Assert.Empty(StudioAudioExportPresets.GetQualityOptions(StudioAudioExportFormat.Wav, 10));
    }

    [Theory]
    [InlineData(@"C:\Videos\Demo.m4a", StudioAudioExportFormat.M4a)]
    [InlineData(@"C:\Videos\Demo.MP3", StudioAudioExportFormat.Mp3)]
    [InlineData(@"C:\Videos\Demo.mp4.Wav", StudioAudioExportFormat.Wav)]
    public void Audio_TheExtensionNamesTheFormat(string path, StudioAudioExportFormat expected)
    {
        Assert.True(StudioAudioExportPresets.TryGetFormat(path, out var format));
        Assert.Equal(expected, format);
        Assert.Equal(StudioAudioExportPresets.Id(expected), Path.GetExtension(path)[1..].ToLowerInvariant());
    }

    [Theory]
    [InlineData(@"C:\Videos\Demo.aac")]
    [InlineData(@"C:\Videos\Demo.mp4")]
    [InlineData(@"C:\Videos\Demo")]
    [InlineData(@"C:\Videos\Demo.")]
    [InlineData(null)]
    public void Audio_OtherExtensionsNameNoFormat(string? path) =>
        Assert.False(StudioAudioExportPresets.TryGetFormat(path, out _));

    [Fact]
    public void Audio_WavHoldsAtMost4GB()
    {
        var samples = StudioAudioExportPresets.MaxWavDataBytes / StudioAudioExportPresets.BlockAlign;
        Assert.True(StudioAudioExportPresets.WavFits(samples));
        Assert.False(StudioAudioExportPresets.WavFits(samples + 1));
        Assert.True(StudioAudioExportPresets.MaxWavDataBytes + 36 <= uint.MaxValue);
        Assert.InRange(samples / 48_000.0 / 3600, 6.2, 6.25);

        var shortSound = new StudioAudioExportOptionsModel(60, StudioAudioExportFormat.Wav, StudioExportQuality.High);
        Assert.True(shortSound.Fits);
        Assert.False(shortSound.HasQuality);
        Assert.Empty(shortSound.Qualities);
        Assert.Equal("Lossless · about 11 MB", shortSound.LosslessText);
        var longSound = new StudioAudioExportOptionsModel(7 * 3600, StudioAudioExportFormat.Wav, StudioExportQuality.High);
        Assert.False(longSound.Fits);
        longSound.Format = StudioAudioExportFormat.M4a;
        Assert.True(longSound.Fits);
        Assert.Equal("Small and plays everywhere", longSound.DescriptionText);
    }

    [Fact]
    public void Audio_HasSoundUnlessEveryClipAndNarrationIsMuted()
    {
        var v1 = new StudioProject { Id = "a", Sources = new() { Screen = new() { File = "screen.mp4", Duration = 1 } } };
        Assert.True(StudioAudioExportPresets.HasSound(v1));
        Assert.False(StudioAudioExportPresets.HasSound(v1 with { Audio = new() { Muted = true } }));

        var clip = new StudioTimelineClip { Id = "c", SourceId = "s", SourceStart = 0, SourceEnd = 1, Audio = new() { Muted = true } };
        var narration = new StudioAudioClip { Id = "n", SourceId = "narration", ProjectStart = 0, SourceEnd = 1, Muted = true };
        var v2 = v1 with { SchemaVersion = 2, Timeline = new() { Clips = [clip], AudioClips = [narration] } };
        Assert.False(StudioAudioExportPresets.HasSound(v2));
        Assert.True(StudioAudioExportPresets.HasSound(v2 with { Timeline = v2.Timeline with { AudioClips = [narration with { Muted = false }] } }));
        Assert.True(StudioAudioExportPresets.HasSound(v2 with { Timeline = v2.Timeline with { Clips = [clip with { Audio = null }] } }));
    }

    [Fact]
    public void Audio_SettingsRememberTheLastChoice_AndResetToM4aHigh()
    {
        var store = new MemorySettings();
        var settings = new CaptureSettings(store);
        Assert.Equal(StudioAudioExportFormat.M4a, settings.StudioAudioExportFormat);
        Assert.Equal(StudioExportQuality.High, settings.StudioAudioExportQuality);

        settings.StudioAudioExportFormat = StudioAudioExportFormat.Mp3;
        settings.StudioAudioExportQuality = StudioExportQuality.Small;
        var reopened = new CaptureSettings(store);
        Assert.Equal(StudioAudioExportFormat.Mp3, reopened.StudioAudioExportFormat);
        Assert.Equal(StudioExportQuality.Small, reopened.StudioAudioExportQuality);

        reopened.ResetToDefaults();
        Assert.Equal(StudioAudioExportFormat.M4a, reopened.StudioAudioExportFormat);
        Assert.Equal(StudioExportQuality.High, reopened.StudioAudioExportQuality);
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.OrdinalIgnoreCase);

        public AppTheme Theme { get; set; }

        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue) => _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;

        public void Set<T>(string key, T value) => _values[key] = value;
    }
}
