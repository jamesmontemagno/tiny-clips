using System.Xml.Linq;

namespace TinyClips.App.Tests;

public sealed class SettingsCaptureGroupingTests
{
    private const string Id = "AutomationProperties.AutomationId";

    [Fact]
    public void Screenshot_GroupsEveryControlByQualityAndCaptureStage()
    {
        var groups = Groups("ScreenshotSettingsSection.xaml", "Screenshot");

        Assert.Equal(["Image & quality", "Before capture", "After capture", "Floating preview", "Styles"], groups.Keys);
        Assert.Equal(["ScreenshotFormatComboBox", "JpegQualitySlider", "ScreenshotScaleSlider"], groups["Image & quality"]);
        Assert.Equal(
            ["ShowScreenshotCapturePickerToggle", "ScreenshotCountdownDurationNumberBox", "ScreenshotCountdownToggle", "ScreenshotFreezeBeforeSelectingToggle"],
            groups["Before capture"]);
        Assert.Equal(
            ["ShowScreenshotCapturePickerAfterCaptureToggle", "SaveScreenshotToDiskToggle", "CopyScreenshotToggle", "ShowScreenshotEditorToggle", "ScreenshotEditorDefaultToolComboBox"],
            groups["After capture"]);
        Assert.Equal(["ScreenshotPreviewModeComboBox", "ScreenshotPreviewTimeoutNumberBox"], groups["Floating preview"]);
        Assert.Empty(groups["Styles"]);
        Assert.Contains("ManageScreenshotStylesButton", SettingsMarkup.AutomationIds("ScreenshotSettingsSection.xaml"));
    }

    [Fact]
    public void ScreenshotStyles_NameTheEditorControlsAndRequireASeparateDeleteConfirmation()
    {
        // Screenshot and Studio styles share one list: a row's Delete only asks, and this panel deletes.
        var list = SettingsMarkup.Elements("StyleListView.xaml");
        var confirm = Assert.Single(list, e => e.Attr("Name") == "ConfirmDeleteButton");
        Assert.NotNull(confirm.Attr("Click"));
        Assert.Contains(confirm.Ancestors(), e => e.Attr("Name") == "ConfirmPanel");
        Assert.Contains(list, e => e.Attr("Name") == "ConfirmCancelButton");
        Assert.Equal("Assertive", Assert.Single(list, e => e.Attr("Name") == "PromptError").Attr("AutomationProperties.LiveSetting"));

        var row = SettingsMarkup.Elements("StyleListRow.xaml");
        Assert.Contains(row, e => e.Attr("Name") == "EditButton");
        Assert.Contains(row, e => e.Attr("Name") == "MoreButton");
        Assert.Equal("True", row[0].Attr("IsTabStop"));

        var editor = SettingsMarkup.Elements("ScreenshotStyleEditor.xaml");
        Assert.All(editor.Where(e => e.Name.LocalName is "TextBox" or "CheckBox" or "SwatchColorPicker" or "ComboBox" or "StudioSegmented"),
            e => Assert.False(string.IsNullOrWhiteSpace(e.Attr("AutomationProperties.Name"))));
        Assert.Equal("ComboBox", Assert.Single(editor, e => e.Attr(Id) == "ScreenshotStyleTool").Name.LocalName);
        Assert.Equal("EditorInspector", Assert.Single(editor, e => e.Attr(Id) == "ScreenshotStyleInspector").Name.LocalName);
        Assert.DoesNotContain(editor, e => e.Name.LocalName is "Image" or "BackgroundGallery" or "StudioSliderRow" or "SwatchColorPicker");
        Assert.Contains(editor, e => e.Attr(Id) == "SaveScreenshotStyle");
        Assert.Contains(editor, e => e.Attr(Id) == "CancelScreenshotStyle");
        Assert.Contains(editor, e => e.Attr("AutomationProperties.LiveSetting") == "Assertive");
    }

    [Fact]
    public void Gif_GroupsEveryControlByQualityAndRecordingStage()
    {
        var groups = Groups("GifSettingsSection.xaml", "GIF");

        Assert.Equal(["GIF quality", "Before recording", "After recording"], groups.Keys);
        Assert.Equal(["GifFrameRateNumberBox", "GifMaxWidthNumberBox"], groups["GIF quality"]);
        Assert.Equal(
            ["ShowGifCapturePickerToggle", "GifCountdownDurationNumberBox", "GifCountdownToggle"],
            groups["Before recording"]);
        Assert.Equal(
            ["ShowGifCapturePickerAfterCaptureToggle", "ShowGifTrimmerToggle", "CopyGifToggle"],
            groups["After recording"]);
    }

    [Theory]
    [InlineData("Screenshot")]
    [InlineData("Gif")]
    public void CountdownAndRepeatPicker_KeepTheirEnabledBindings(string kind)
    {
        var controls = SettingsMarkup.Elements(kind + "SettingsSection.xaml")
            .Where(element => element.Attr(Id) is not null)
            .ToDictionary(element => element.Attr(Id)!);

        Assert.Equal(
            $"{{x:Bind ViewModel.{kind}CountdownEnabled, Mode=OneWay}}",
            controls[kind + "CountdownDurationNumberBox"].Attr("IsEnabled"));
        Assert.Equal(
            $"{{x:Bind ViewModel.{kind}CapturePickerAfterCaptureEnabled, Mode=OneWay}}",
            controls["Show" + kind + "CapturePickerAfterCaptureToggle"].Attr("IsEnabled"));
    }

    [Fact]
    public void ShortcutReferences_PopulateTheExpanderItemsCollection()
    {
        var expanders = SettingsMarkup.Elements("HotkeysSettingsSection.xaml")
            .Where(element => element.Name.LocalName == "SettingsExpander")
            .ToList();

        Assert.NotEmpty(expanders);
        Assert.All(expanders, expander =>
        {
            var items = Assert.Single(expander.Elements());
            Assert.Equal("SettingsExpander.Items", items.Name.LocalName);
            Assert.NotEmpty(items.Elements());
            Assert.All(items.Elements(), card => Assert.Equal("SettingsCard", card.Name.LocalName));
        });
    }

    [Fact]
    public void OnlyGeneralSettingsOffersTheRecentCaptureLimit()
    {
        var elements = SettingsMarkup.Elements("GeneralSettingsSection.xaml");
        var control = Assert.Single(elements,
            element => element.Attr(Id) == "LibraryRecentCapturesLimitBox");

        Assert.Equal("5", control.Attr("Minimum"));
        Assert.Equal("30", control.Attr("Maximum"));
        Assert.Equal("{x:Bind ViewModel.RecentCapturesLimit, Mode=TwoWay}", control.Attr("Value"));
        Assert.Equal("Recent captures to show", control.Attr("AutomationProperties.Name"));
        var page = elements
            .First(element => element.Name.LocalName == "StackPanel");
        var children = page.Elements().ToList();
        var appearanceIndex = children.FindIndex(element => element.Attr("Text") == "Appearance");
        var cardIndex = children.IndexOf(control.Parent!);
        Assert.Equal(appearanceIndex + 2, cardIndex);
        Assert.DoesNotContain(SettingsMarkup.Elements("ClipsLibrarySettingsSection.xaml"),
            element => element.Attr("Value") == control.Attr("Value"));
    }

    [Fact]
    public void Navigation_GroupsPagesWithoutNestingThem()
    {
        var navigation = SettingsMarkup.Elements("SettingsWindow.xaml");
        var menu = navigation.Single(element => element.Name.LocalName == "NavigationView.MenuItems");
        var footer = navigation.Single(element => element.Name.LocalName == "NavigationView.FooterMenuItems");
        Assert.Equal(
            ["General", "Hotkeys",
             "Capture", "CaptureBehavior", "Screenshot", "Video", "Gif",
             "Recording & Editing", "Studio", "Styles", "Teleprompter", "MouseClicks",
             "Files & Activity", "FilesAndSaving", "ClipsLibrary", "Analytics"],
            menu.Elements().Select(item => item.Name.LocalName == "NavigationViewItemHeader"
                ? item.Attr("Content") : item.Attr("Tag")));
        Assert.Equal(["AgentControl", "Support", "About"], footer.Elements().Select(item => item.Attr("Tag")));
    }

    [Fact]
    public void CaptureAndFilesPages_OwnTheirMovedControls()
    {
        var general = SettingsMarkup.AutomationIds("GeneralSettingsSection.xaml");
        var files = SettingsMarkup.AutomationIds("FilesAndSavingSettingsSection.xaml");
        var capture = Groups("CaptureBehaviorSettingsSection.xaml", "Capture Behavior");
        Assert.Equal(
            ["MultiMonitorCaptureModeComboBox", "ShowRegionCaptureInstructionsToggle", "ConfirmRegionSelectionToggle",
             "RegionSlowPointerPercentBox"],
            capture["Display and region selection"]);
        Assert.Equal(["IncludeTinyClipsInCaptureToggle", "ShowBrandingOverlayToggle"], capture["Capture contents"]);
        Assert.Contains("ConfirmEditorEscapeToggle", general);
        Assert.Contains("ResetAllSettingsButton", general);
        Assert.Contains("FileNameTemplateTextBox", files);
        Assert.Contains("OpenTempFolderButton", files);
        Assert.Contains("PurgeTempFilesButton", files);
        Assert.Empty(general.Intersect(files));
        Assert.Empty(general.Intersect(capture.Values.SelectMany(ids => ids)));
    }

    private static Dictionary<string, string[]> Groups(string page, string title)
    {
        var column = SettingsMarkup.Elements(page).First(element => element.Name.LocalName == "StackPanel");
        var children = column.Elements().ToList();
        Assert.Equal(title, children[0].Attr("Text"));
        Assert.Equal("Level1", children[0].Attr("AutomationProperties.HeadingLevel"));

        var groups = new Dictionary<string, string[]>();
        for (var index = 1; index < children.Count; index++)
        {
            var heading = children[index];
            Assert.Equal("Level2", heading.Attr("AutomationProperties.HeadingLevel"));
            XElement content;
            string name;
            if (heading.Name.LocalName == "SettingsExpander")
            {
                name = heading.Attr("Header")!;
                content = heading;
            }
            else
            {
                Assert.Equal("TextBlock", heading.Name.LocalName);
                name = heading.Attr("Text")!;
                content = children[++index];
                Assert.Equal("StackPanel", content.Name.LocalName);
                Assert.Equal("2", content.Attr("Spacing"));
                Assert.All(content.Elements(), element => Assert.True(
                    element.Name.LocalName == "SettingsCard"
                    || (name is "After capture" or "Styles" && element.Name.LocalName == "InfoBar")
                    || (name == "Styles" && element.Attr("Name") == "StyleEditorHost" && element.Name.LocalName == "Border")));
            }

            var controls = content.Descendants()
                .Where(element => element.Name.LocalName is "ComboBox" or "Slider" or "NumberBox" or "ToggleSwitch")
                .ToList();
            if (name != "Styles")
            {
                Assert.NotEmpty(controls);
            }

            Assert.All(controls, control => Assert.False(string.IsNullOrWhiteSpace(control.Attr("AutomationProperties.Name"))));
            groups.Add(name, controls.Select(control => control.Attr(Id)!).ToArray());
        }

        var ids = groups.Values.SelectMany(ids => ids).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        return groups;
    }
}
