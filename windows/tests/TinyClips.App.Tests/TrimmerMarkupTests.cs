using System.Xml.Linq;

namespace TinyClips.App.Tests;

public sealed class TrimmerMarkupTests
{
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
