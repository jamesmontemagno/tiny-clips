using TinyClips.Core.Services.SettingsSearch;

namespace TinyClips.Core.Tests;

public sealed class SettingsSearchTests
{
    private static readonly (string Key, string Title)[] Sections =
    [
        ("General", "General"),
        ("CaptureBehavior", "Capture Behavior"),
        ("FilesAndSaving", "Files & Saving"),
        ("Analytics", "Analytics"),
        ("Screenshot", "Screenshot"),
        ("Video", "Video"),
        ("Studio", "Studio"),
        ("Teleprompter", "Teleprompter"),
        ("Gif", "GIF"),
        ("MouseClicks", "Mouse Clicks"),
        ("Styles", "Styles"),
        ("Hotkeys", "Hotkeys"),
        ("ClipsLibrary", "Clips Library"),
        ("AgentControl", "Agent control"),
        ("Support", "Support"),
        ("About", "About"),
    ];

    private static readonly Lazy<SettingsSearchIndex> RealIndex = new(() =>
        new SettingsSearchIndex(Sections.SelectMany(section =>
            SettingsXamlIndexer.Index(ReadSectionMarkup(section.Key), section.Key, section.Title))));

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

    [Fact]
    public void Search_RanksTheSectionItselfFirstForItsName()
    {
        var top = RealIndex.Value.Search("clips library")[0];

        Assert.True(top.Entry.IsSection);
        Assert.Equal("ClipsLibrary", top.Entry.SectionKey);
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

    private static string ReadSectionMarkup(string key)
    {
        using var stream = typeof(SettingsSearchTests).Assembly.GetManifestResourceStream($"SettingsSearch.{key}SettingsSection.xaml")
            ?? throw new InvalidOperationException($"Settings section markup for {key} is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
