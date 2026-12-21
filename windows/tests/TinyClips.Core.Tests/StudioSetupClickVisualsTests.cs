namespace TinyClips.Core.Tests;

// The setup panel and the app that applies its choices cannot be built without WinUI, so, like
// the other setup-window tests, these read their source.
public sealed class StudioSetupClickVisualsTests
{
    [Fact]
    public void StudioSetup_OffersNoMouseClickChoice_SoTheToggleLeavesNoGap()
    {
        var source = ReadSource("Recording.SetupWindow.cs");
        var configure = source.IndexOf("private void ConfigureForCaptureType()", StringComparison.Ordinal);
        var body = source[configure..source.IndexOf("\n    }", configure, StringComparison.Ordinal)];

        Assert.Contains(
            "_showMouseClicks = _isStudioRecording ? null : settings.ShouldShowMouseClickVisuals(captureType);",
            source);
        Assert.Contains(
            "MouseClicksToggle.Visibility = _showMouseClicks is null ? Visibility.Collapsed : Visibility.Visible;",
            body);
    }

    [Fact]
    public void RecordingSetup_SavesTheMouseClickDefaultOnlyWhenTheChoiceWasOffered()
    {
        var source = ReadSource("Tray.App.cs");
        var apply = source.IndexOf("private static void ApplyRecordingSetup(", StringComparison.Ordinal);
        var body = source[apply..source.IndexOf("if (type != CaptureType.Video)", apply, StringComparison.Ordinal)];

        Assert.Contains("if (setup.ShowMouseClicks is { } showMouseClicks)", body);
        Assert.Contains("settings.SetShowMouseClickVisuals(showMouseClicks, type);", body);
    }

    private static string ReadSource(string name)
    {
        using var stream = typeof(StudioSetupClickVisualsTests).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
