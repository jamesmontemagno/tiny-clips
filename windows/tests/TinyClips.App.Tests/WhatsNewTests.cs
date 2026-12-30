using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.App.Tests;

public sealed class WhatsNewTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("1.8.0", true)]
    [InlineData("rev1;1.8.0", true)]
    [InlineData("rev2", true)]
    [InlineData("rev2;1.8.0", true)]
    [InlineData("rev3;2.0.0", true)]
    [InlineData("rev4;2.3.0", true)]
    [InlineData("rev5;2.4.0", true)]
    [InlineData("rev5;3.0.0", true)]
    [InlineData("rev6;3.0.0", false)]
    [InlineData("rev7;3.0.0", false)]
    [InlineData("revnot-a-number", true)]
    [InlineData("rev-1", true)]
    public void ContentRevision_NotPackageVersion_DecidesWhetherToShow(string seen, bool shouldShow)
    {
        var settings = new CaptureSettings(new MemorySettings()) { LastSeenWhatsNewVersion = seen };

        Assert.Equal(shouldShow, WhatsNewViewModel.ShouldShow(settings));
    }

    [Fact]
    public void DismissalStampsTheCurrentContentRevision()
    {
        var settings = new CaptureSettings(new MemorySettings());

        WhatsNewViewModel.MarkSeen(settings, "3.0.0");

        Assert.Equal($"rev{WhatsNewViewModel.ContentRevision};3.0.0", settings.LastSeenWhatsNewVersion);
        Assert.False(WhatsNewViewModel.ShouldShow(settings));
    }

    [Fact]
    public void MarkupPresentsNavigableReleaseHighlightsWithoutASettingsAction()
    {
        const string markup = "WhatsNewWindow.xaml";
        var elements = SettingsMarkup.Elements(markup).ToList();
        var headings = elements
            .Where(element => element.Attr("AutomationProperties.HeadingLevel") is "Level1" or "Level2")
            .Select(element => element.LocalizedAttr("Text"));
        Assert.Equal(new[] { "What's new in 3.0", "One recording, three ways to edit", "More in 3.0" }, headings);

        var featured = elements.TakeWhile(element => element.Attr("Uid") != "WelcomeNewsMore");
        var featuredRows = featured
            .Where(element => element.Attr("AutomationProperties.HeadingLevel") == "Level3")
            .Select(element => element.LocalizedAttr("Text"));
        Assert.Equal(new[] { "Annotate this frame", "Make GIF from selection", "Continue in Studio" }, featuredRows);
        var illustrations = featured.Where(element => element.Name.LocalName == "Image").ToList();
        Assert.Equal(3, illustrations.Select(image => image.Attr("Source")).Distinct().Count());
        Assert.All(illustrations, image => Assert.Equal("Raw", image.Attr("AutomationProperties.AccessibilityView")));

        Assert.DoesNotContain(elements, element => element.Name.LocalName == "ToggleSwitch");
        var automationIds = SettingsMarkup.AutomationIds(markup);
        Assert.Contains("WhatsNewDoneButton", automationIds);
        Assert.Contains("WhatsNewChangelogLink", automationIds);
        Assert.DoesNotContain("WhatsNewOpenAgentSettingsButton", automationIds);
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

        public AppTheme Theme { get; set; }
        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;

        public void Set<T>(string key, T value) => _values[key] = value;
    }
}
