using System.Text.RegularExpressions;
using System.Xml.Linq;
using TinyClips.App.Settings;

namespace TinyClips.App.Tests;

/// <summary>
/// The Studio page of Settings, read from its markup and its code: what is on it, where it is
/// in the navigation, and that the General page, where some of it used to be, has
/// nothing of Studio left. What the page's values do is in <see cref="SettingsViewModelStudioTests"/>.
/// None of this shows that the page looks right or can be used: nobody has opened it.
/// </summary>
public sealed partial class SettingsStudioPageTests
{
    private const string StudioPage = "StudioSettingsSection.xaml";
    private const string GeneralPage = "GeneralSettingsSection.xaml";
    private const string Id = "AutomationProperties.AutomationId";

    // What the General page's Studio card held, in its order. The last three are one a row.
    private static readonly string[] MovedIds =
    [
        "StudioStorageSummaryText",
        "StudioUninstallNoteText",
        "StudioCleanupStatusText",
        "StudioCleanUpNowButton",
        "StudioSourceRetentionDaysNumberBox",
        "StudioStorageCapNumberBox",
        "StudioDraftsHeading",
        "StudioDraftsList",
        "{x:Bind OpenButtonId, Mode=OneTime}",
        "{x:Bind SaveRecordingButtonId, Mode=OneTime}",
        "{x:Bind DeleteButtonId, Mode=OneTime}",
    ];

    // ---- Where the page is

    [Fact]
    public void TheNavigation_HasOneItemForEverySection_AndStudioRightAfterVideo()
    {
        var items = SettingsMarkup.Elements("SettingsWindow.xaml")
            .Where(element => element.Name.LocalName == "NavigationViewItem")
            .ToList();
        var tags = items.Select(item => item.Attr("Tag")).ToList();

        // The window finds a section by its item's tag, which is the section's name.
        Assert.Equal(Enum.GetNames<SettingsSectionKind>().Order(StringComparer.Ordinal), tags.Order(StringComparer.Ordinal));
        Assert.Equal(tags.IndexOf("Video") + 1, tags.IndexOf("Studio"));

        var studio = items[tags.IndexOf("Studio")];
        Assert.Equal("Studio", studio.Attr("Content"));
        Assert.Equal("StudioNavigationItem", studio.Attr(Id));
    }

    [Fact]
    public void TheWindow_MakesAPageForEverySection()
    {
        var code = SettingsMarkup.Read("SettingsWindow.xaml.cs");

        // A section without one ends the app when its item is chosen.
        Assert.All(
            Enum.GetNames<SettingsSectionKind>(),
            kind => Assert.Contains($"SettingsSectionKind.{kind} => ", code, StringComparison.Ordinal));
        Assert.Contains("SettingsSectionKind.Studio => new StudioSettingsSection(ViewModel)", code, StringComparison.Ordinal);
        Assert.Contains("section.ChooseStudioProjectFolderRequested += OnChooseStudioProjectFolderRequested;", code, StringComparison.Ordinal);
    }

    // ---- What is on it

    [Fact]
    public void TheStudioPage_HasEveryStudioControlOnce_InTheOrderItHad_AndNoOtherPageHasOne()
    {
        var ids = SettingsMarkup.AutomationIds(StudioPage);

        Assert.All(MovedIds, id => Assert.Single(ids, candidate => candidate == id));
        Assert.Equal(MovedIds, ids.Where(id => MovedIds.Contains(id)));

        // Moved, not copied.
        Assert.Contains(GeneralPage, SettingsMarkup.Pages);
        foreach (var page in SettingsMarkup.Pages.Where(page => page != StudioPage))
        {
            var markup = SettingsMarkup.Read(page);
            Assert.All(MovedIds, id => Assert.DoesNotContain(id, markup, StringComparison.Ordinal));
        }

        // General holds only the Studio projects folder, with the other save folders; it reads
        // nothing of Studio's projects, because it is made whenever Settings opens.
        var general = SettingsMarkup.Elements(GeneralPage);
        var folderCard = Assert.Single(general, element => element.Attr(Id) == "StudioProjectFolderCard");
        Assert.Equal("SettingsExpander.Items", folderCard.Parent?.Name.LocalName);
        Assert.Equal("{x:Bind ViewModel.CustomSaveLocationsVisibility, Mode=OneWay}", folderCard.Attr("Visibility"));
        Assert.Equal(
            ["StudioProjectFolderCard", "StudioProjectFolderText", "StudioProjectFolderDefaultButton", "StudioProjectFolderChooseButton"],
            SettingsMarkup.AutomationIds(GeneralPage).Where(id => id.StartsWith("Studio", StringComparison.Ordinal)));
        Assert.DoesNotContain("StudioProjectFolder", SettingsMarkup.Read(StudioPage), StringComparison.Ordinal);
        Assert.DoesNotContain("EnsureStudioStorageInitializedAsync", SettingsMarkup.Read(GeneralPage + ".cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheStudioPageShowsStudioFeaturesWithoutAPreviewSwitch()
    {
        var column = SettingsMarkup.Elements(StudioPage).First(element => element.Name.LocalName == "StackPanel");
        var parts = column.Elements().ToList();

        // The page's name, its first heading and introduction, then its settings. Its switches are
        // Ask how to start Studio and Show project in File Explorer after first save, not a preview switch.
        Assert.Equal(["TextBlock", "TextBlock", "SettingsCard", "StackPanel"], parts.Select(part => part.Name.LocalName));
        Assert.Equal(
            ["StudioAskHowToStartToggle", "StudioRevealAfterFirstSaveToggle"],
            Controls(column).Where(control => control.Name.LocalName == "ToggleSwitch").Select(control => control.Attr(Id)));
        Assert.DoesNotContain("StudioPreviewVisibility", SettingsMarkup.Read(StudioPage), StringComparison.Ordinal);
        Assert.Contains("Studio recording", parts[2].Attr("Description"), StringComparison.Ordinal);
        Assert.Contains(Controls(parts[3]), control => control.Attr(Id) == "StudioOpenProjectButton");
    }

    [Fact]
    public void TheStudioPage_HasTheMacsSections_AsHeadings()
    {
        var headings = SettingsMarkup.Elements(StudioPage)
            .Where(element => element.Name.LocalName == "TextBlock" && element.Attr("AutomationProperties.HeadingLevel") is not null)
            .Select(element => (Text: element.Attr("Text"), Level: element.Attr("AutomationProperties.HeadingLevel")))
            .ToList();

        // Projects, between Recording and Storage as on the Mac, holds Open project (#429).
        Assert.Equal(
            [("Studio", "Level1"), ("Tiny Clips Studio", "Level2"), ("Recording", "Level2"), ("Projects", "Level2"), ("Storage", "Level2"), ("Drafts", "Level2")],
            headings);

        // No text that looks like a heading is only made to look like one.
        var styled = SettingsMarkup.Elements(StudioPage)
            .Where(element => element.Name.LocalName == "TextBlock"
                && element.Attr("Style") is "{StaticResource SubtitleTextBlockStyle}" or "{StaticResource BodyStrongTextBlockStyle}")
            .ToList();
        Assert.Equal(headings.Count, styled.Count);
        Assert.All(styled, element => Assert.NotNull(element.Attr("AutomationProperties.HeadingLevel")));
    }

    [Fact]
    public void TheStudioPage_SaysHowAStudioRecordingIsStarted_AndWhetherItAsksFirst()
    {
        var elements = SettingsMarkup.Elements(StudioPage);
        var recording = elements.Single(element => element.Attr("Text") == "Recording");

        // Under the heading, up to the next one: a card with words and nothing to press, then the
        // switch for the start chooser.
        var under = recording.ElementsAfterSelf()
            .TakeWhile(element => element.Attr("AutomationProperties.HeadingLevel") is null)
            .ToList();
        Assert.Equal(["SettingsCard", "SettingsCard"], under.Select(element => element.Name.LocalName));
        var card = under[0];
        Assert.Equal("Choose Studio in the tray menu", card.Attr("Header"));
        Assert.Contains("record now, plan a video, start from a template, or continue a planned project", card.Attr("Description"));
        Assert.Contains("Record video, from the tray menu or with its hotkey, is always an ordinary recording.", card.Attr("Description"));
        Assert.Empty(card.Elements());
        Assert.Null(card.Attr("IsClickEnabled"));
        Assert.Null(card.Attr("Click"));

        var ask = under[1];
        Assert.Equal("Ask how to start Studio", ask.Attr("Header"));
        var toggle = Assert.Single(ask.Elements());
        Assert.Equal("StudioAskHowToStartToggle", toggle.Attr(Id));
        Assert.Equal("Ask how to start Studio", toggle.Attr("AutomationProperties.Name"));
    }

    [Fact]
    public void TheStudioPage_HasOpenProjectUnderProjects_AButtonCalledByItsWords_AndSaysHowAProjectOutlivesAnUninstall()
    {
        var elements = SettingsMarkup.Elements(StudioPage);
        var projects = elements.Single(element => element.Attr("Text") == "Projects");

        // Under the heading, up to the next one: Open a saved project, then Show project after first save.
        var under = projects.ElementsAfterSelf()
            .TakeWhile(element => element.Attr("AutomationProperties.HeadingLevel") is null)
            .ToList();
        Assert.Equal(["SettingsCard", "SettingsCard"], under.Select(element => element.Name.LocalName));
        Assert.Contains(under[1].Descendants(), element => element.Attr(Id) == "StudioRevealAfterFirstSaveToggle");
        var card = under[0];
        Assert.Equal("SettingsCard", card.Name.LocalName);
        Assert.Equal("Open a saved project", card.Attr("Header"));
        Assert.Contains("The project is copied into Studio as a new draft, and the folder is only read.", card.Attr("Description"));
        var button = Assert.Single(card.Elements(), element => element.Name.LocalName != "SettingsCard.HeaderIcon");
        Assert.Equal("Button", button.Name.LocalName);
        Assert.Equal("StudioOpenProjectButton", button.Attr(Id));
        Assert.Equal("Open project\u2026", button.Attr("AutomationProperties.Name"));
        Assert.Equal("OnOpenStudioProject", button.Attr("Click"));

        // It holds what the editor's buttons hold: the glyph of Open project and then the
        // words, neither of which a screen reader is shown, so it reads the button's name,
        // the words alone. The card has the same glyph before its header.
        var label = Assert.Single(button.Elements());
        Assert.Equal("StudioButtonLabel", label.Name.LocalName);
        Assert.Equal("using:TinyClips.App.Controls.Studio", label.Name.NamespaceName);
        Assert.Equal("Open project\u2026", label.Attr("Text"));
        Assert.Equal("{x:Bind editing:StudioGlyphs.OpenProject}", label.Attr("Glyph"));
        Assert.Equal("using:TinyClips.Core.Studio.Editing", label.GetNamespaceOfPrefix("editing")?.NamespaceName);
        Assert.Null(button.Attr("Content"));
        var headerIcon = Assert.Single(elements, element => element.Name.LocalName == "SettingsCard.HeaderIcon" && element.Parent == card);
        Assert.Equal("{x:Bind editing:StudioGlyphs.OpenProject}", Assert.Single(headerIcon.Elements()).Attr("Glyph"));

        // The page asks the app, which owns the picker and says why a project was not opened.
        var code = SettingsMarkup.Read(StudioPage + ".cs");
        Assert.Contains("app.ChooseAndOpenStudioProjectFromSettingsAsync()", code, StringComparison.Ordinal);
        Assert.Contains("Title = \"The project was not opened\"", code, StringComparison.Ordinal);

        // Where the page says that uninstalling deletes the projects, it says how to keep one.
        var note = elements.Single(element => element.Attr(Id) == "StudioUninstallNoteText").Attr("Text");
        Assert.Equal(
            "Projects are stored with the app. Uninstalling Tiny Clips, or resetting it in Windows Settings, deletes all of them, drafts included. To keep one past that, save it as a folder with Save project in the editor.",
            note);
    }

    [Fact]
    public void Storage_ExplainsTheLimitAndWrapsTheSummaryAndLiveCleanupStatus()
    {
        var elements = SettingsMarkup.Elements(StudioPage);
        var summary = elements.Single(element => element.Attr(Id) == "StudioStorageSummaryText");
        Assert.Equal("{x:Bind ViewModel.StudioStorageDisplay, Mode=OneWay}", summary.Attr("Text"));
        Assert.Equal("Wrap", summary.Attr("TextWrapping"));
        var explanation = summary.ElementsAfterSelf().First();
        Assert.Contains("Drafts, pinned projects and projects without an available export don’t count toward the storage limit", explanation.Attr("Text"));
        Assert.Equal("Wrap", explanation.Attr("TextWrapping"));
        var limit = elements.Single(element => element.Attr("Header") == "Storage limit");
        Assert.Contains("guides cleanup, not what you can save", limit.Attr("Description"));

        var status = elements.Single(element => element.Attr(Id) == "StudioCleanupStatusText");
        Assert.Equal("{x:Bind ViewModel.StudioCleanupStatus, Mode=OneWay}", status.Attr("Text"));
        Assert.Equal("Wrap", status.Attr("TextWrapping"));
        Assert.Equal("Polite", status.Attr("AutomationProperties.LiveSetting"));
    }

    [Fact]
    public void TheStudioPage_NamesEveryControl_AndSetsNoColourOfItsOwn()
    {
        var column = SettingsMarkup.Elements(StudioPage).First(element => element.Name.LocalName == "StackPanel");

        Assert.All(Controls(column), control =>
        {
            Assert.False(string.IsNullOrWhiteSpace(control.Attr(Id)), $"A {control.Name.LocalName} has no AutomationId.");
            if (control.Name.LocalName != "ItemsRepeater")
            {
                Assert.False(string.IsNullOrWhiteSpace(control.Attr("AutomationProperties.Name")), $"{control.Attr(Id)} has no accessible name.");
            }
        });

        // Colours come from the theme, so that dark and contrast themes are right.
        var markup = SettingsMarkup.Read(StudioPage);
        Assert.DoesNotMatch(HexColour(), markup);
        Assert.All(
            column.DescendantsAndSelf().SelectMany(element => element.Attributes())
                .Where(attribute => attribute.Name.LocalName is "Foreground" or "Background" or "BorderBrush" or "Fill"),
            attribute => Assert.StartsWith("{ThemeResource ", attribute.Value, StringComparison.Ordinal));
    }

    // ---- How it is made

    [Fact]
    public void TheStudioPage_KeepsItsValuesFromBeingSaved_BeforeItsControlsAreMade_AndReadsTheProjectsItself()
    {
        var code = SettingsMarkup.Read(StudioPage + ".cs");
        var begins = code.IndexOf("viewModel.BeginSectionRealization(SettingsSectionKind.Studio)", StringComparison.Ordinal);
        var controls = code.IndexOf("InitializeComponent();", StringComparison.Ordinal);
        var completes = code.IndexOf("SectionLifecycle.HookFirstLoad(this, viewModel, _realizationScope);", StringComparison.Ordinal);
        var reads = code.IndexOf("viewModel.EnsureStudioStorageInitializedAsync()", StringComparison.Ordinal);

        // A control bound both ways writes its first value back when it is made. That is not an
        // edit only if the page has said beforehand that it is being made.
        Assert.True(begins >= 0, "The Studio page does not say that it is being made.");
        Assert.True(begins < controls, "The Studio page makes its controls before it says that it is being made.");
        Assert.True(controls < completes, "The Studio page is not told when it has been shown.");

        // The projects are read by this page, when it is first chosen. General, which is made
        // whenever Settings opens, reads none: its code has nothing of Studio (see above).
        Assert.True(completes < reads, "The Studio page does not read the projects when it is made.");
    }

    // The things on the page that take the keyboard focus, or hold what does.
    private static IEnumerable<XElement> Controls(XElement within) =>
        within.Descendants().Where(element => element.Name.LocalName is "Button" or "NumberBox" or "ToggleSwitch" or "ItemsRepeater");

    [GeneratedRegex("\"#[0-9A-Fa-f]{3,8}\"", RegexOptions.CultureInvariant)]
    private static partial Regex HexColour();
}
