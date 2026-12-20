using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioRecordingIntentTests : IDisposable
{
    private const string Version = "1.9.0";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "TinyClipsIntentTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData(VideoRecordingCommand.StudioRecording, true)]
    [InlineData(VideoRecordingCommand.RecordVideo, false)]
    [InlineData(VideoRecordingCommand.RecordVideoHotKey, false)]
    public void TheRequestedCommandDeterminesWhetherRecordingUsesStudio(VideoRecordingCommand command, bool forStudio)
    {
        var intent = Create();

        intent.Begin(command);

        Assert.Equal(forStudio, intent.IsForStudio);
        Assert.Equal(forStudio, intent.CreateOptions(Version).RecordForStudio);
    }

    [Theory]
    [InlineData(VideoRecordingCommand.StudioRecording, CapturePickerIntent.Studio, "Studio", true)]
    [InlineData(VideoRecordingCommand.RecordVideo, CapturePickerIntent.Video, "Video", false)]
    [InlineData(VideoRecordingCommand.RecordVideoHotKey, CapturePickerIntent.Video, "Video", false)]
    public void PickerPresentation_AgreesWithRecordingRouting(
        VideoRecordingCommand command, CapturePickerIntent expected, string label, bool recordsForStudio)
    {
        var intent = Create();
        intent.Begin(command);

        var picker = intent.GetPickerIntent(CaptureType.Video);

        Assert.Equal(expected, picker);
        Assert.Equal(label, picker.GetLabel());
        Assert.Equal(CaptureType.Video, picker.GetCaptureType());
        Assert.Equal(recordsForStudio, intent.CreateOptions(Version).RecordForStudio);

        intent.Begin(VideoRecordingCommand.PickerReturned);
        Assert.Equal(picker, intent.GetPickerIntent(CaptureType.Video));
        Assert.Equal(recordsForStudio, intent.CreateOptions(Version).RecordForStudio);
    }

    [Theory]
    [InlineData(CaptureType.Screenshot, CapturePickerIntent.Screenshot, "Screenshot")]
    [InlineData(CaptureType.Gif, CapturePickerIntent.Gif, "GIF")]
    public void OtherCaptureModes_DoNotInheritTheStudioPicker(
        CaptureType type, CapturePickerIntent expected, string label)
    {
        var intent = Create();
        intent.Begin(VideoRecordingCommand.StudioRecording);

        var picker = intent.GetPickerIntent(type);

        Assert.Equal(expected, picker);
        Assert.Equal(label, picker.GetLabel());
        Assert.Equal(type, picker.GetCaptureType());
        Assert.Equal(CapturePickerIntent.Studio, intent.GetPickerIntent(CaptureType.Video));
    }

    [Theory]
    [InlineData(CaptureType.Video, VideoRecordingCommand.RecordVideo, CapturePickerIntent.Video)]
    [InlineData(CaptureType.Video, VideoRecordingCommand.RecordVideoHotKey, CapturePickerIntent.Video)]
    [InlineData(CaptureType.Video, VideoRecordingCommand.StudioRecording, CapturePickerIntent.Studio)]
    [InlineData(CaptureType.Video, VideoRecordingCommand.PickerReturned, CapturePickerIntent.Studio)]
    [InlineData(CaptureType.Screenshot, null, CapturePickerIntent.Screenshot)]
    [InlineData(CaptureType.Gif, null, CapturePickerIntent.Gif)]
    public void RequestedPicker_ComesFromTheNewCommandWithoutChangingTheCurrentOne(
        CaptureType type, VideoRecordingCommand? command, CapturePickerIntent expected)
    {
        var intent = Create();
        intent.Begin(VideoRecordingCommand.StudioRecording);

        Assert.Equal(expected, intent.GetRequestedPickerIntent(type, command));
        Assert.True(intent.IsForStudio);
    }

    [Fact]
    public void ANewVideoCommandReplacesThePreviousIntent()
    {
        var intent = Create();
        intent.Begin(VideoRecordingCommand.StudioRecording);
        Assert.True(intent.IsForStudio);

        intent.Begin(VideoRecordingCommand.RecordVideo);

        Assert.False(intent.IsForStudio);
        Assert.Same(VideoRecordingOptions.Default, intent.CreateOptions(Version));
    }

    [Fact]
    public void StudioRecording_UsesTheDefaultStyleAndAppVersion()
    {
        var settings = new CaptureSettings(new TestSettingsService());
        var catalog = NewCatalog(settings);
        var saved = catalog.Create("Roomy", new StudioStyle { Canvas = new StudioStyleCanvas { Padding = 0.2 } });
        catalog.SetDefault(saved.Id);
        var intent = new StudioRecordingIntent(catalog);

        intent.Begin(VideoRecordingCommand.StudioRecording);
        var options = intent.CreateOptions(Version);

        Assert.True(options.RecordForStudio);
        Assert.Equal(Version, options.AppVersion);
        Assert.Equal(0.2, Assert.IsType<StudioStyle>(options.Style).Canvas.Padding);
    }

    [Fact]
    public void StudioRecording_WithoutADefaultStyleKeepsTheBuiltInLook()
    {
        var intent = Create();

        intent.Begin(VideoRecordingCommand.StudioRecording);

        Assert.Null(intent.CreateOptions(Version).Style);
    }

    [Fact]
    public void RecordVideoAndItsHotKeyAlwaysUseOrdinaryRecordingOptions()
    {
        var intent = Create();

        intent.Begin(VideoRecordingCommand.StudioRecording);
        intent.Begin(VideoRecordingCommand.RecordVideoHotKey);

        Assert.False(intent.IsForStudio);
        Assert.Same(VideoRecordingOptions.Default, intent.CreateOptions(Version));
    }

    [Fact]
    public void PickerReturnedRetainsThePreviousCommandUntilAnotherRecordingIsRequested()
    {
        var intent = Create();

        intent.Begin(VideoRecordingCommand.StudioRecording);
        intent.Begin(VideoRecordingCommand.PickerReturned);
        Assert.True(intent.IsForStudio);
        Assert.True(intent.CreateOptions(Version).RecordForStudio);

        intent.Begin(VideoRecordingCommand.RecordVideo);
        intent.Begin(VideoRecordingCommand.PickerReturned);
        Assert.False(intent.IsForStudio);
        Assert.Same(VideoRecordingOptions.Default, intent.CreateOptions(Version));
    }

    private StudioStyleCatalog NewCatalog(ICaptureSettings? settings = null) =>
        new(Path.Combine(_root, "StudioStyles.json"), settings);

    private StudioRecordingIntent Create() => new(NewCatalog());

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
