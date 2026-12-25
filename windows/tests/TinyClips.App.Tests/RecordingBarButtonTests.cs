using System.Xml.Linq;

namespace TinyClips.App.Tests;

public sealed class RecordingBarButtonTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void EveryButtonInTheRowSharesOneHeightRule()
    {
        var document = LoadMarkup();
        var row = Named(document, "MarkMomentButton").Parent!;
        var buttons = row.Elements()
            .Where(element => element.Name == Presentation + "Button" || element.Name == Presentation + "ToggleButton")
            .ToArray();

        Assert.Contains(Named(document, "MarkMomentButton"), buttons);
        Assert.Contains(Named(document, "PauseButton"), buttons);
        Assert.Contains(Named(document, "StopButton"), buttons);
        Assert.Equal("Center", (string?)row.Attribute("VerticalAlignment"));
        foreach (var button in buttons)
        {
            var key = ((string?)button.Attribute("Style") ?? string.Empty)
                .Replace("{StaticResource ", string.Empty, StringComparison.Ordinal).TrimEnd('}');
            var style = row.Element(Presentation + "StackPanel.Resources")!.Elements(Presentation + "Style")
                .Single(candidate => (string?)candidate.Attribute(Xaml + "Key") == key);

            Assert.StartsWith("RecordingBar", key);
            Assert.Equal("32", SetterValue(style, "MinHeight"));
            Assert.Equal("Stretch", SetterValue(style, "VerticalAlignment"));
        }
    }

    [Fact]
    public void MarkMomentIconAndCountShareOneCenterLine()
    {
        var document = LoadMarkup();
        var count = Named(document, "MarkMomentCount");
        var icon = count.Parent!.Elements(Presentation + "FontIcon").Single();

        Assert.Equal("Center", (string?)count.Parent.Attribute("VerticalAlignment"));
        Assert.Equal("Center", (string?)icon.Attribute("VerticalAlignment"));
        Assert.Equal("Center", (string?)count.Attribute("VerticalAlignment"));
    }

    private static XDocument LoadMarkup()
    {
        using var stream = typeof(RecordingBarButtonTests).Assembly.GetManifestResourceStream("RecordingMarkup.RecordingIndicatorWindow.xaml");
        Assert.NotNull(stream);
        return XDocument.Load(stream);
    }

    private static XElement Named(XDocument document, string name) =>
        document.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == name);

    private static string? SetterValue(XElement style, string property) =>
        (string?)style.Elements(Presentation + "Setter").Single(setter => (string?)setter.Attribute("Property") == property).Attribute("Value");
}
