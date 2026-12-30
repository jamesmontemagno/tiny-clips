using System.Xml.Linq;

namespace TinyClips.App.Tests;

public sealed class CapturePickerTests
{
    [Theory]
    [InlineData("en-US", 0, "Other")]
    [InlineData("fr-CA", 0, "One")]
    [InlineData("PT-BR", 1.5, "One")]
    [InlineData("de", 1, "One")]
    [InlineData("it", 2, "Other")]
    [InlineData("es", 1000000, "Many")]
    [InlineData("ja", 1, "Other")]
    [InlineData("zh-Hans", 1, "Other")]
    [InlineData("ko", 1, "Other")]
    public void CountdownUsesMatchedResourceLanguage(string language, double value, string form)
    {
        Assert.Equal(form, AppText.CountForm(language, value));
    }

    [Theory]
    [InlineData(CapturePickerMode.Region, true, false, false, true)]
    [InlineData(CapturePickerMode.Region, false, false, true, false)]
    [InlineData(CapturePickerMode.Region, true, true, false, false)]
    [InlineData(CapturePickerMode.Region, true, true, true, true)]
    [InlineData(CapturePickerMode.Region, false, true, true, true)]
    [InlineData(CapturePickerMode.Screen, false, true, true, true)]
    [InlineData(CapturePickerMode.WindowArea, false, true, true, true)]
    [InlineData(CapturePickerMode.Window, false, true, true, false)]
    [InlineData(CapturePickerMode.Scrolling, false, true, true, false)]
    public void OnlyRegionShortcutFreezesAutomaticallyAndCountdownRespectsPreference(
        CapturePickerMode mode, bool isRegionShortcut, bool hasCountdown, bool freezeAfterCountdown, bool expected)
    {
        Assert.Equal(expected, mode.ShouldFreezeBeforeSelection(isRegionShortcut, hasCountdown, freezeAfterCountdown));
    }

    [Fact]
    public void ScreenshotPicker_DoesNotDuplicateTrayTextRecognition()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "CapturePickerWindow.xaml");
        var document = XDocument.Load(path);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var automationIds = document
            .Descendants()
            .Select(element => (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Where(id => id is not null)
            .ToArray();
        var names = document
            .Descendants()
            .Select(element => (string?)element.Attribute(x + "Name"))
            .Where(name => name is not null)
            .ToArray();

        Assert.Contains("CaptureRegionButton", automationIds);
        Assert.Contains("CaptureScreenButton", automationIds);
        Assert.Contains("CaptureWindowButton", automationIds);
        Assert.Contains("CaptureWindowOnlyMenuItem", automationIds);
        Assert.Contains("CaptureWindowAreaMenuItem", automationIds);
        Assert.Contains("CaptureScrollButton", automationIds);
        // WinUI cannot assign Window.Title from x:Uid; the code-behind sets it.
        Assert.Null(document.Root?.Attribute(x + "Uid"));
        Assert.Equal("Tiny Clips capture picker", AppText.Get("PickerCaptureWindow.Title"));
        Assert.DoesNotContain("RecognizeTextButton", automationIds);
        Assert.DoesNotContain("RecognizeTextButton", names);
    }

    [Theory]
    [InlineData("CaptureRegionButton", "Capture region", "(R)")]
    [InlineData("CaptureScreenButton", "Capture screen", "(S)")]
    [InlineData("CaptureWindowButton", "Capture window", "(W)")]
    [InlineData("CaptureScrollButton", "Scrolling capture", "(P)")]
    [InlineData("CaptureCancelButton", "Cancel capture", "(Esc)")]
    public void PickerButtons_ExposeAccessibleNamesAndShortcutHints(string automationId, string name, string shortcut)
    {
        var document = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CapturePickerWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var button = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == automationId);
        var uid = (string?)button.Attribute(x + "Uid");

        Assert.Equal(name, AppText.Get($"{uid}.AutomationProperties.Name"));
        Assert.Contains(shortcut, AppText.Get($"{uid}.ToolTipService.ToolTip"), StringComparison.Ordinal);
    }

    [Fact]
    public void TrayAndCaptureStatusWindows_HaveMeaningfulTitles()
    {
        Assert.Contains("Title = \"Tiny Clips\";", ReadWindowSource("TrayPopupWindow.cs"), StringComparison.Ordinal);
        Assert.Contains("Title = AppText.Get(\"CaptureStatusWindow\");", ReadWindowSource("AutomationNotificationAnnouncer.cs"), StringComparison.Ordinal);
        Assert.Equal("Tiny Clips capture status", AppText.Get("CaptureStatusWindow"));
    }

    private static string ReadWindowSource(string name)
    {
        using var stream = typeof(CapturePickerTests).Assembly.GetManifestResourceStream($"WindowTitles.{name}")
            ?? throw new InvalidOperationException($"{name} is not in the test assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
