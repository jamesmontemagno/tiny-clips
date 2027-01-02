using TinyClips.Mobile;

namespace TinyClips.Photo.Tests;

public sealed class ToolbarToolsTests
{
    [Fact]
    public void StoredOrderSurvivesResizingWithoutDuplicatingFixedOrObsoleteTools()
    {
        var order = ToolbarTools.Read("Magnify,Shape,Line,Counter,Crop,Unknown,Line,Text");
        var dock = ToolbarTools.Fit(320, 640, rail: false, wide: false, order.Length);
        Assert.Equal([EditTool.Magnify, EditTool.Shape, EditTool.Line], order.Take(dock.Count));
        var rail = ToolbarTools.Fit(800, 450, rail: true, wide: true, order.Length);
        Assert.Equal(2, rail.Columns);
        Assert.Equal([EditTool.Magnify, EditTool.Shape, EditTool.Line, EditTool.Counter, EditTool.Text], order.Take(rail.Count));
        Assert.Empty(ToolbarTools.Read(""));
    }

    [Theory]
    [InlineData(700, 2)]
    [InlineData(900, 1)]
    public void HidingShortcutsKeepsTheTabletRailWidthAndCanvasInset(int height, int columns)
    {
        var full = ToolbarTools.Fit(1100, height, rail: true, wide: true, ToolbarTools.All.Length);
        Assert.Equal(columns, full.Columns);
        Assert.Equal((full.Columns, 1), ToolbarTools.Fit(1100, height, rail: true, wide: true, 1));
        Assert.Equal((full.Columns, 0), ToolbarTools.Fit(1100, height, rail: true, wide: true, 0));
    }

    [Fact]
    public void DefaultsKeepThePhoneShortcutsAndAllowEveryAnnotationOnATablet()
    {
        var order = ToolbarTools.Read(null);
        var dock = ToolbarTools.Fit(390, 790, false, false, order.Length);
        Assert.Equal([EditTool.Arrow, EditTool.Pen, EditTool.Text, EditTool.Redact], order.Take(dock.Count));
        var rail = ToolbarTools.Fit(1100, 700, true, true, order.Length);
        Assert.Equal(ToolbarTools.All.Order(), order.Take(rail.Count).Order());
    }
}
