using System.Xml.Linq;

namespace TinyClips.App.Tests;

public sealed class ScreenshotOutputUiMarkupTests
{
    [Fact]
    public void EditorHasAnAccessibleInitiallyClosedOutputWarning()
    {
        var document = XDocument.Parse(Read("ScreenshotEditorWindow.xaml"));
        var warning = Assert.Single(document.Descendants(), element =>
            Attribute(element, "AutomationProperties.AutomationId") == "ScreenshotEditorOutputStatus");

        Assert.Equal("InfoBar", warning.Name.LocalName);
        Assert.Equal("Polite", Attribute(warning, "AutomationProperties.LiveSetting"));
        Assert.Equal("False", Attribute(warning, "IsOpen"));
        Assert.Equal("Warning", Attribute(warning, "Severity"));
    }

    [Fact]
    public void RecoveryProvidesAWindowOwnedPickerAndKeepsTheImageOnCancellation()
    {
        var source = Read("ScreenshotRecoveryWindow.cs");
        Assert.Contains("ScreenshotRecoverySaveAsButton", source);
        Assert.Contains("InitializeWithWindow.Initialize(picker", source);
        Assert.Contains("await picker.PickSaveFileAsync()", source);
        Assert.Contains("file is not null && await _saveAs(file.Path)", source);
        Assert.Contains("Your screenshot is still available", source);
    }

    [Fact]
    public void StandaloneWarningOffersAccessibleActionsWithoutDependingOnToastNotifications()
    {
        var source = Read("ScreenshotOutputNoticeWindow.cs");
        Assert.Contains("ScreenshotOutputNoticeStatus", source);
        Assert.Contains("ScreenshotOutputNoticeActionButton", source);
        Assert.Contains("ScreenshotOutputNoticeCloseButton", source);
        Assert.DoesNotContain("ShowMessageNotification", source);
    }

    [Fact]
    public void EditorTopBarHasStylesAndDropDownSaveAndMoreButWhereTheCloseButtonWas()
    {
        var document = XDocument.Parse(Read("ScreenshotEditorWindow.xaml"));
        var elements = document.Descendants().ToList();
        Assert.DoesNotContain(elements, element => Attribute(element, "AutomationProperties.AutomationId") == "EditorCloseButton"
            || Attribute(element, "Click") == "OnClose");

        var bar = Assert.Single(elements, element => Attribute(element, "Name") == "EditorCommands");
        var content = Assert.Single(bar.Elements(), element => element.Name.LocalName == "CommandBar.Content");
        var topBar = content.Descendants().ToList();
        var styles = Assert.Single(topBar, element => element.Name.LocalName == "EditorLooksPicker");
        Assert.True(styles.IsBefore(Assert.Single(topBar, element => Attribute(element, "Name") == "OutputScaleButton")));

        foreach (var (id, name) in new[] { ("EditorSaveButton", "Save"), ("EditorMoreButton", "More") })
        {
            var button = Assert.Single(elements, element => Attribute(element, "AutomationProperties.AutomationId") == id);
            Assert.Equal("DropDownButton", button.Name.LocalName);
            Assert.Equal(name, Attribute(button, "AutomationProperties.Name"));
            Assert.Equal("{StaticResource EditorCommandDropDownButtonStyle}", Attribute(button, "Style"));
            Assert.Equal("AppBarElementContainer", button.Parent!.Name.LocalName);
            Assert.Contains(button.Descendants(), element => element.Name.LocalName == "MenuFlyout");
        }
        Assert.Contains(elements, element => Attribute(element, "AutomationProperties.AutomationId") == "EditorSaveItem");
        Assert.Contains(elements, element => Attribute(element, "AutomationProperties.AutomationId") == "EditorSaveAsButton");

        var style = XDocument.Parse(Read("EditorCommandStyles.xaml", "ScreenshotEditorMarkup."));
        Assert.Contains(style.Descendants(), element => Attribute(element, "Name") == "ChevronIcon"
            && Attribute(element, "Glyph") == "\uE70D");

        var picker = XDocument.Parse(Read("EditorLooksPicker.xaml", "ScreenshotEditorMarkup."));
        Assert.Equal("{StaticResource EditorCommandDropDownButtonStyle}", Attribute(Assert.Single(picker.Descendants(),
            element => Attribute(element, "AutomationProperties.AutomationId") == "EditorLooksButton"), "Style"));
        Assert.Equal("BottomEdgeAlignedLeft", Attribute(Assert.Single(picker.Descendants(),
            element => Attribute(element, "Name") == "LooksFlyout"), "Placement"));
    }

    private static string Read(string name) => Read(name, "ScreenshotOutputMarkup.");

    private static string Read(string name, string prefix)
    {
        using var stream = typeof(ScreenshotOutputUiMarkupTests).Assembly
            .GetManifestResourceStream(prefix + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string? Attribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value;
}
