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
        Assert.Contains("SetStatus(AppText.Get(\"OverlayUIRetrySave\"))", source);
        Assert.Contains("Your screenshot is still available", AppText.Get("OverlayUIRetrySave"));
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
    public void EditorTopBarHasSizeThenStylesAndDropDownSaveAndIconOnlyMoreWhereTheCloseButtonWas()
    {
        var document = XDocument.Parse(Read("ScreenshotEditorWindow.xaml"));
        var elements = document.Descendants().ToList();
        Assert.DoesNotContain(elements, element => Attribute(element, "AutomationProperties.AutomationId") == "EditorCloseButton"
            || Attribute(element, "Click") == "OnClose");

        var bar = Assert.Single(elements, element => Attribute(element, "Name") == "EditorCommands");
        var content = Assert.Single(bar.Elements(), element => element.Name.LocalName == "CommandBar.Content");
        var topBar = content.Descendants().ToList();
        var styles = Assert.Single(topBar, element => element.Name.LocalName == "EditorLooksPicker");
        Assert.True(Assert.Single(topBar, element => Attribute(element, "Name") == "OutputScaleButton").IsBefore(styles));

        var save = Assert.Single(elements, element => Attribute(element, "AutomationProperties.AutomationId") == "EditorSaveButton");
        Assert.Equal("DropDownButton", save.Name.LocalName);
        Assert.Equal("Save", Attribute(save, "AutomationProperties.Name"));
        Assert.Equal("{StaticResource EditorCommandDropDownButtonStyle}", Attribute(save, "Style"));
        Assert.Equal("AppBarElementContainer", save.Parent!.Name.LocalName);
        Assert.Contains(save.Descendants(), element => element.Name.LocalName == "MenuFlyout");

        var more = Assert.Single(elements, element => Attribute(element, "AutomationProperties.AutomationId") == "EditorMoreButton");
        Assert.Equal("AppBarButton", more.Name.LocalName);
        Assert.Equal("More", Attribute(more, "AutomationProperties.Name"));
        Assert.Equal("Collapsed", Attribute(more, "LabelPosition"));
        Assert.Equal("More screenshot actions", Attribute(more, "ToolTipService.ToolTip"));
        Assert.Equal("\uE712", Attribute(Assert.Single(more.Descendants(), element => element.Name.LocalName == "FontIcon"), "Glyph"));
        Assert.Contains(more.Descendants(), element => element.Name.LocalName == "MenuFlyout");
        Assert.DoesNotContain(more.Descendants(), element => element.Name.LocalName == "TextBlock");
        var overflowOrders = elements.Where(element => Attribute(element, "DynamicOverflowOrder") is not null)
            .ToDictionary(element => element.Name.LocalName == "AppBarElementContainer" ? "Save" : Attribute(element, "Name")!, element => int.Parse(Attribute(element, "DynamicOverflowOrder")!));
        Assert.Equal(1, overflowOrders["MoreButton"]);
        Assert.Equal(overflowOrders.Values.Max(), overflowOrders["Save"]);
        Assert.Equal(overflowOrders.Count, overflowOrders.Values.Distinct().Count());
        Assert.Contains(elements, element => Attribute(element, "AutomationProperties.AutomationId") == "EditorSaveItem");
        Assert.Contains(elements, element => Attribute(element, "AutomationProperties.AutomationId") == "EditorSaveAsButton");

        var style = XDocument.Parse(Read("EditorCommandStyles.xaml", "ScreenshotEditorMarkup."));
        Assert.Contains(style.Descendants(), element => Attribute(element, "Name") == "ChevronIcon"
            && Attribute(element, "Glyph") == "\uE70D");

        // The size button, the picker and Save share the AppBarButton insets so one centre line runs through the row.
        string Setter(string property) => Attribute(Assert.Single(style.Descendants(), element => element.Name.LocalName == "Setter"
            && Attribute(element, "Property") == property), "Value")!;
        Assert.Equal("{StaticResource EditorCommandMargin}", Setter("Margin"));
        Assert.Equal("{StaticResource EditorCommandHeight}", Setter("MinHeight"));
        var size = Assert.Single(topBar, element => Attribute(element, "Name") == "OutputScaleButton");
        Assert.Equal("{StaticResource EditorCommandMargin}", Attribute(size, "Margin"));
        Assert.Equal("{StaticResource EditorCommandHeight}", Attribute(size, "MinHeight"));
        Assert.Equal("{StaticResource EditorCommandRowHeight}", Attribute(Assert.Single(content.Elements()), "MinHeight"));

        var picker = XDocument.Parse(Read("EditorLooksPicker.xaml", "ScreenshotEditorMarkup."));
        Assert.Equal("{StaticResource EditorCommandDropDownButtonStyle}", Attribute(Assert.Single(picker.Descendants(),
            element => Attribute(element, "AutomationProperties.AutomationId") == "EditorLooksButton"), "Style"));
        Assert.Equal("BottomEdgeAlignedLeft", Attribute(Assert.Single(picker.Descendants(),
            element => Attribute(element, "Name") == "LooksFlyout"), "Placement"));
    }

    [Fact]
    public void MoreMenuOffersCloseAllScreenshotEditorsWithItsShortcut()
    {
        var document = XDocument.Parse(Read("ScreenshotEditorWindow.xaml"));
        var more = Assert.Single(document.Descendants(), element => Attribute(element, "AutomationProperties.AutomationId") == "EditorMoreButton");
        var item = Assert.Single(more.Descendants(), element => Attribute(element, "AutomationProperties.AutomationId") == "EditorCloseAllEditorsItem");

        Assert.Equal("MenuFlyoutItem", item.Name.LocalName);
        Assert.Equal("Close all screenshot editors", Attribute(item, "Text"));
        Assert.Equal("Ctrl+Shift+W", Attribute(item, "KeyboardAcceleratorTextOverride"));
        Assert.Equal("OnCloseAllEditors", Attribute(item, "Click"));
        Assert.False(string.IsNullOrWhiteSpace(Attribute(item, "AutomationProperties.HelpText")));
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
        element.Attr(name);
}
