using System.Xml.Linq;
using TinyClips.App;
using TinyClips.Core.Services.SettingsSearch;

namespace TinyClips.Core.Tests;

public sealed class SettingsSearchTests
{
    private static readonly (string Key, string Title)[] Sections = XDocument.Parse(ReadMarkup("SettingsWindow"))
        .Descendants()
        .Where(element => element.Name.LocalName == "NavigationViewItem")
        .Select(item => (item.Attribute("Tag")!.Value, item.Attribute("Content")?.Value ??
            AppText.Get(item.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Uid")!.Value + ".Content")))
        .ToArray();

    private static readonly Lazy<SettingsSearchIndex> RealIndex = new(() =>
        new SettingsSearchIndex(Sections.SelectMany(section =>
            SettingsXamlIndexer.Index(ReadMarkup($"{section.Key}SettingsSection"), section.Key, section.Title, AppText.FindProperty))));

    [Fact]
    public void Search_FindsDiagnosticReportingUnderAbout()
    {
        var result = RealIndex.Value.Search("send diagnostic reports")[0];

        Assert.False(result.IsClosestMatch);
        Assert.Equal("About", result.Entry.SectionKey);
        Assert.Equal("ExtraPrefSendDiagnostics", result.Entry.TargetName);
    }

    [Theory]
    [InlineData("Sprache", "sprache")]
    [InlineData("表示言語", "言語")]
    [InlineData("Préférences", "preferences")]
    public void LocalizedRowsKeepDistinctNavigationTargets(string title, string query)
    {
        const string markup = """
            <Grid xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <SettingsExpander x:Name="Group" x:Uid="Group">
                <SettingsCard x:Name="First" x:Uid="First" />
                <SettingsCard x:Name="Second" x:Uid="Second" />
              </SettingsExpander>
            </Grid>
            """;
        var index = new SettingsSearchIndex(SettingsXamlIndexer.Index(markup, "General", "General",
            (uid, property) => property != "Header" ? null : uid == "Group" ? "Options" : title));
        var results = index.Search(query);
        Assert.Equal(["First", "Second"], results.Select(result => result.Entry.TargetName));
        Assert.All(results, result => Assert.Equal("Group", result.Entry.ParentName));
    }

    [Theory]
    [InlineData("confirm")]
    [InlineData("Confirm delete")]
    [InlineData("recycle bin")]
    public void Search_FindsConfirmDeleteInClipsLibrary(string query)
    {
        var top = RealIndex.Value.Search(query)[0];

        Assert.False(top.IsClosestMatch);
        Assert.Equal("Confirm delete", top.Entry.Title);
        Assert.Equal("Clips Library › Behavior", top.Entry.Location);
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("trash")]
    public void Search_ListsConfirmDeleteAmongTheTopResults(string query)
    {
        var results = RealIndex.Value.Search(query, maxResults: 5);

        Assert.Contains(results, result => result.Entry.Title == "Confirm delete");
    }

    [Theory]
    [InlineData("fps", "Frame rate")]
    [InlineData("dark mode", "Theme")]
    [InlineData("watermark", "Branding overlay")]
    [InlineData("share analytics", "Share stats")]
    [InlineData("mic", "Microphone")]
    public void Search_MatchesCommonSynonymsAndPhrases(string query, string expectedTitle)
    {
        var top = RealIndex.Value.Search(query)[0];

        Assert.False(top.IsClosestMatch);
        Assert.Equal(expectedTitle, top.Entry.Title);
    }

    [Fact]
    public void Search_ShortWordsDoNotMatchInsideLongerDescriptionWords()
    {
        var results = RealIndex.Value.Search("mic");

        Assert.DoesNotContain(results, result => result.Entry.SectionKey == "Support");
    }

    [Theory]
    [InlineData("clips library", "ClipsLibrary")]
    [InlineData("agent control", "AgentControl")]
    [InlineData("keyboard shortcuts", "Hotkeys")]
    [InlineData("hotkeys", "Hotkeys")]
    [InlineData("capture stats", "Analytics")]
    [InlineData("analytics", "Analytics")]
    public void Search_RanksTheSectionFirstForItsCurrentOrPreviousName(string query, string key)
    {
        var top = RealIndex.Value.Search(query)[0];

        Assert.False(top.IsClosestMatch);
        Assert.True(top.Entry.IsSection);
        Assert.Equal(key, top.Entry.SectionKey);
    }

    [Fact]
    public void Search_WithATypo_ReturnsClosestMatches()
    {
        var results = RealIndex.Value.Search("confrim delte");

        Assert.NotEmpty(results);
        Assert.All(results, result => Assert.True(result.IsClosestMatch));
        Assert.Equal("Confirm delete", results[0].Entry.Title);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("zzqxv")]
    public void Search_WithNothingToMatch_ReturnsNoResults(string query)
    {
        Assert.Empty(RealIndex.Value.Search(query));
    }

    [Theory]
    [MemberData(nameof(SectionKeys))]
    public void Index_EverySectionHasSearchableSettings(string key)
    {
        var entries = RealIndex.Value.Entries.Where(entry => entry.SectionKey == key).ToList();

        Assert.Single(entries, entry => entry.IsSection);
        // Styles builds its lists in code; it is found by its page name only.
        if (key != "Styles")
        {
            Assert.Contains(entries, entry => !entry.IsSection);
        }
    }

    public static TheoryData<string> SectionKeys() => [.. Sections.Select(section => section.Key)];

    [Fact]
    public void Index_FilesSettingsUnderTheirHeadingAndExpander()
    {
        const string Markup = """
            <UserControl
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:controls="using:CommunityToolkit.WinUI.Controls">
              <StackPanel>
                <TextBlock Style="{StaticResource SubtitleTextBlockStyle}" Text="Library" />
                <TextBlock Style="{StaticResource CaptionTextBlockStyle}" Text="How the Library behaves." />
                <TextBlock Style="{StaticResource BodyStrongTextBlockStyle}" Text="Defaults" />
                <controls:SettingsExpander Header="Default view" Description="Used when nothing is remembered.">
                  <controls:SettingsExpander.Items>
                    <controls:SettingsCard Header="Sort" />
                  </controls:SettingsExpander.Items>
                </controls:SettingsExpander>
                <controls:SettingsCard Header="{x:Bind ViewModel.Name}" />
                <ItemsRepeater>
                  <ItemsRepeater.ItemTemplate>
                    <DataTemplate>
                      <controls:SettingsCard Header="Per item" />
                    </DataTemplate>
                  </ItemsRepeater.ItemTemplate>
                </ItemsRepeater>
                <TextBlock Style="{StaticResource BodyStrongTextBlockStyle}" Text="Behavior" />
                <controls:SettingsCard Header="Confirm delete">
                  <TextBlock Style="{StaticResource BodyStrongTextBlockStyle}" Text="Not a heading" />
                </controls:SettingsCard>
              </StackPanel>
            </UserControl>
            """;

        var entries = SettingsXamlIndexer.Index(Markup, "ClipsLibrary", "Clips Library");

        Assert.Collection(
            entries,
            section =>
            {
                Assert.True(section.IsSection);
                Assert.Equal("How the Library behaves.", section.Description);
            },
            expander =>
            {
                Assert.Equal("Default view", expander.Title);
                Assert.Equal("Used when nothing is remembered.", expander.Description);
                Assert.Equal("Clips Library › Defaults", expander.Location);
            },
            item =>
            {
                Assert.Equal("Sort", item.Title);
                Assert.Equal("Default view", item.ParentTitle);
                Assert.Equal("Clips Library › Defaults › Default view", item.Location);
            },
            card =>
            {
                Assert.Equal("Confirm delete", card.Title);
                Assert.Equal("Behavior", card.Group);
            });
    }

    private static string ReadMarkup(string name)
    {
        using var stream = typeof(SettingsSearchTests).Assembly.GetManifestResourceStream($"SettingsSearch.{name}.xaml")
            ?? throw new InvalidOperationException($"Settings markup for {name} is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
