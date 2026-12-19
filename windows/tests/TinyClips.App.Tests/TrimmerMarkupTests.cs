using System.Xml.Linq;

namespace TinyClips.App.Tests;

public sealed class TrimmerMarkupTests
{
    [Fact]
    public void GifCopyShortcutTargetsAnAccessibleButtonSeparateFromPngExport()
    {
        using var stream = typeof(TrimmerMarkupTests).Assembly.GetManifestResourceStream("GifEditor.Window.xaml");
        var markup = XDocument.Load(Assert.IsAssignableFrom<Stream>(stream));
        var shortcut = Assert.Single(markup.Descendants(), element =>
            element.Name.LocalName == "KeyboardAccelerator" && element.Attr("Key") == "C");
        Assert.Equal("Control", shortcut.Attr("Modifiers"));
        var copy = Assert.Single(shortcut.Ancestors(), element => element.Name.LocalName == "Button");
        Assert.Equal("GifCopyFrameButton", copy.Attr("AutomationProperties.AutomationId"));
        Assert.Equal("Copy current frame to clipboard", copy.Attr("AutomationProperties.Name"));
        Assert.NotEqual("False", copy.Attr("IsTabStop"));
        Assert.Equal("OnCopyFrame", copy.Attr("Click"));
        Assert.Contains(markup.Descendants(), element =>
            element.Attr("AutomationProperties.AutomationId") == "GifExportFrameButton" &&
            element.Attr("Click") == "OnExportFrame");
    }

    [Fact]
    public void VideoMenusLeadWithReturningEditorsAndLeavePlayToTheTransport()
    {
        using var stream = typeof(TrimmerMarkupTests).Assembly.GetManifestResourceStream("VideoEditor.Window.xaml");
        var markup = XDocument.Load(Assert.IsAssignableFrom<Stream>(stream));
        XElement Menu(string id) => markup.Descendants().Single(item => item.Attr("AutomationProperties.AutomationId") == id)
            .Descendants().Single(item => item.Name.LocalName == "MenuFlyout");

        var frame = Menu("VideoFrameMenuButton");
        var selection = Menu("VideoSelectionMenuButton");
        Assert.Equal("Annotate this frame", frame.Elements().First().Attr("Text"));
        Assert.Equal("Make GIF from selection", selection.Elements().First().Attr("Text"));
        Assert.DoesNotContain(selection.Elements(), item => item.Attr("Text") == "Play selection");
        Assert.Single(markup.Descendants(), item => item.Attr("AutomationProperties.AcceleratorKey") == "Space"
            && item.Attr("AutomationProperties.Name") == "Play selection");
    }

    [Theory]
    [InlineData("Gif")]
    [InlineData("Video")]
    public void TransportKeepsNamedKeyboardTargetsInPlaybackOrder(string editor)
    {
        using var stream = typeof(TrimmerMarkupTests).Assembly.GetManifestResourceStream($"{editor}Editor.Window.xaml");
        var markup = XDocument.Load(Assert.IsAssignableFrom<Stream>(stream));
        var order = new[] { $"{editor}PrevFrameButton", $"{editor}PlayToggle", $"{editor}NextFrameButton" };
        var controls = markup.Descendants()
            .Where(element => element.Attr("AutomationProperties.AutomationId") is { } id && order.Contains(id))
            .ToArray();

        Assert.Equal(order, controls.Select(element => element.Attr("AutomationProperties.AutomationId")));
        Assert.All(controls, button =>
        {
            Assert.False(string.IsNullOrWhiteSpace(button.Attr("AutomationProperties.Name")));
            Assert.NotEqual("False", button.Attr("IsTabStop"));
            var icon = Assert.Single(button.Descendants(), element => element.Name.LocalName == "FontIcon");
            Assert.Equal("Raw", icon.Attr("AutomationProperties.AccessibilityView"));
            // Without a target size, the zero-padding buttons shrink to the icon's 16 DIPs.
            Assert.True((double?)(button.Attribute("Height") ?? button.Attribute("MinHeight")) >= 32);
            Assert.True((double?)(button.Attribute("Width") ?? button.Attribute("MinWidth")) >= 32);
        });
    }
}
