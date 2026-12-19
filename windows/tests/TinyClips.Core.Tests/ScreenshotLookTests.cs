using System.Text.Json.Nodes;
using TinyClips.Core.Editing;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotLookTests
{
    private static readonly Color Navy = Color.FromArgb(210, 12, 32, 76);
    private static readonly Color Coral = Color.FromArgb(255, 255, 122, 107);
    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);
    private static readonly ScreenshotLookMarks Marks = new(Navy, 2, Coral, White, 3, White, null, null, null);
    private static readonly ScreenshotLookStyle Docs = new(Marks, new(LookBackdrop.Solid, White, null, null, 0, 0, 0));

    [Fact]
    public void CatalogRoundTripsOnlyRecipesAndRejectsStaleOrInvalidChanges()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "looks.json");
            var catalog = new ScreenshotLookCatalog(path);
            var docs = catalog.Create("  Product docs  ", Docs);
            var demo = catalog.Create("Client demo", new(Marks with { Ink = Coral },
                new(LookBackdrop.Gradient, Coral, White, 123, 32, 10, 8)));
            Assert.Equal("Product docs", docs.Name);
            Assert.Throws<InvalidDataException>(() => catalog.Rename(demo, " product DOCS "));
            Assert.Throws<InvalidDataException>(() => catalog.Create(" ", Docs));
            Assert.Throws<InvalidDataException>(() => catalog.Create("Custom", Docs));
            Assert.Throws<InvalidDataException>(() => catalog.Update(docs, Docs with { Marks = Marks with { Width = double.NaN } }));
            var other = new ScreenshotLookCatalog(path);
            other.Reload();
            Assert.Equal([docs, demo], other.Looks.ToArray());
            var file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.Equal(["Looks", "Version"], file.Select(p => p.Key).Order());
            Assert.Equal(["Id", "Name", "Style"], file["Looks"]![0]!.AsObject().Select(p => p.Key).Order());
            Assert.Equal(0xD20C204Cu, file["Looks"]![0]!["Style"]!["Marks"]!["Ink"]!.GetValue<uint>());
            catalog.Rename(docs, "Docs");
            Assert.Throws<InvalidDataException>(() => other.Delete(docs));
            Assert.Equal(docs, other.Looks[0]);
            catalog.Update(catalog.Looks[0], demo.Style);
            catalog.Delete(demo);
            other.Reload();
            Assert.Equal(docs with { Name = "Docs", Style = demo.Style }, Assert.Single(other.Looks));
            Assert.Single(folder.EnumerateFiles());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void EditingAStyleCommitsNameAndPaintTogetherAndRejectsAStaleDraft()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "ScreenshotLooks.json");
            var catalog = new ScreenshotLookCatalog(path);
            var original = catalog.Create("Docs", Docs);
            var other = catalog.Create("Other", Docs);
            var before = File.ReadAllBytes(path);
            var draft = new ScreenshotLookStyle(
                Marks with { Ink = Coral, Width = 4.5, Foreground = White, BoxFill = Navy, BoxBorder = Coral },
                new(LookBackdrop.Keep, null, null, null, 0, 40, 30));
            var changes = 0;
            catalog.Changed += (_, _) => changes++;
            Assert.Throws<InvalidDataException>(() => catalog.SaveEdit(original, " other ", draft));
            Assert.Throws<InvalidDataException>(() => catalog.SaveEdit(original, "Guide",
                draft with { Marks = draft.Marks with { BoxBorder = default(Color) } }));
            Assert.Equal(0, changes);
            Assert.Equal(before, File.ReadAllBytes(path));
            catalog.SaveEdit(original, "  Guide  ", draft);
            var saved = original with { Name = "Guide", Style = draft };
            Assert.Equal([saved, other], catalog.Looks.ToArray());
            Assert.Throws<InvalidDataException>(() => catalog.SaveEdit(original, "Overwritten", Docs));
            catalog.SaveEdit(saved, saved.Name, saved.Style);
            Assert.Equal(1, changes);
            var reopened = new ScreenshotLookCatalog(path);
            reopened.Reload();
            Assert.Equal([saved, other], reopened.Looks.ToArray());
            Assert.Equal("Docs", original.Name);
            Assert.Equal(Docs, original.Style);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void InvalidNewerAndLockedCatalogsNeverReplaceTheLastGoodCopy()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "looks.json");
            var catalog = new ScreenshotLookCatalog(path);
            var docs = catalog.Create("Product docs", Docs);
            var original = File.ReadAllText(path);
            var invalid = JsonNode.Parse(original)!;
            invalid["Looks"]![0]!["Style"]!["Canvas"]!["Padding"] = -1;
            foreach (var bad in new[] { "{", """{"Version":2,"Looks":[]}""", """{"Version":1,"Looks":[null]}""",
                         """{"Version":1,"Looks":null}""", invalid.ToJsonString(), original.Insert(1, "\"ImagePath\":\"private\",") })
            {
                File.WriteAllText(path, bad);
                Assert.Throws<InvalidDataException>(catalog.Reload);
                Assert.Throws<InvalidDataException>(() => catalog.Delete(docs));
                Assert.Equal(docs, Assert.Single(catalog.Looks));
                Assert.Equal(bad, File.ReadAllText(path));
            }
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(path, original);
                using var held = File.OpenRead(path);
                Assert.True(Record.Exception(() => catalog.Delete(docs)) is IOException or UnauthorizedAccessException);
                Assert.Equal(docs, Assert.Single(catalog.Looks));
                Assert.Equal(original, File.ReadAllText(path));
                Assert.Single(folder.EnumerateFiles());
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void KeepBackdropNeverSubstitutesAnImageOrAddsStarterPadding()
    {
        var image = new ScreenshotLookCanvas(LookBackdrop.Keep, null, null, null, 48, 5, 4);
        Assert.Equal(image with { Padding = 0, Corners = 0, Shadow = 0 }, Docs.Canvas.Over(image));
        Assert.Equal(Docs.Canvas with { Padding = 48, Corners = 5, Shadow = 4 }, image.Over(Docs.Canvas));
    }

    [Theory]
    [InlineData(EditTool.Rectangle, ShapeKind.Rectangle, true)]
    [InlineData(EditTool.Ellipse, ShapeKind.Ellipse, true)]
    [InlineData(EditTool.Shape, ShapeKind.Star, true)]
    [InlineData(EditTool.Shape, ShapeKind.Checkmark, false)]
    [InlineData(EditTool.Shape, ShapeKind.XMark, false)]
    [InlineData(EditTool.Pen, ShapeKind.Star, false)]
    [InlineData(EditTool.Arrow, ShapeKind.Star, false)]
    [InlineData(EditTool.Line, ShapeKind.Star, false)]
    public void RestyleChangesOnlyEligiblePaintAndMatchesTheCount(EditTool tool, ShapeKind shape, bool fillable)
    {
        var mark = new ScreenshotAnnotation
        {
            Tool = tool, Shape = shape, Rotation = 35, Bounds = new Rect(2, 5, 91, 33), Points = { new(2, 5), new(93, 38) },
        };
        var before = mark.CaptureSnapshot();
        Assert.True(Marks.Restyle(mark, apply: false));
        Assert.Equal(before, mark.CaptureSnapshot() with { Points = before.Points });
        Assert.True(Marks.Restyle(mark, apply: true));
        var expected = before with { Color = Navy, Thickness = 2, FillColor = fillable ? Coral : before.FillColor };
        if (tool is EditTool.Line or EditTool.Arrow)
            expected = expected with { OutlineColor = White, OutlineWidth = 3 };
        Assert.Equal(before.Points, mark.Points);
        Assert.Equal(expected, mark.CaptureSnapshot() with { Points = before.Points });
        Assert.False(Marks.Restyle(mark, apply: false));
        Assert.False(Marks.Restyle(mark, apply: true));
    }

    [Fact]
    public void RestyleKeepsLayoutAndAutomaticContrastWithoutCreatingBoxes()
    {
        var marks = Marks with { BoxFill = White, BoxBorder = Navy };
        var plain = new ScreenshotAnnotation { Tool = EditTool.Text, Text = "plain" };
        Assert.True(marks.Restyle(plain, apply: true));
        Assert.Equal((Navy, TextBoxStyle.Plain), (plain.Color, plain.TextBoxStyle));
        var callout = new ScreenshotAnnotation
        {
            Tool = EditTool.Callout, Bounds = new Rect(2, 3, 90, 64), Rotation = 17, Text = "one\ntwo", FontSize = 14,
            TextBoxStyle = TextBoxStyle.Resolve(TextBoxPreset.Outline, Coral, 14).Style,
            UsesCalloutSoftWrap = true, Points = { new(100, 4) }, CalloutShape = CalloutShape.Thought,
        };
        var old = callout.CaptureSnapshot();
        Assert.True(marks.Restyle(callout, apply: true));
        Assert.Equal(TextBoxStyle.Ink, callout.Color);
        Assert.Equal(Navy, callout.TextBoxStyle.BorderColor);
        Assert.Equal(old.TextBoxStyle.BorderWidth, callout.TextBoxStyle.BorderWidth);
        Assert.Equal(old.TextBoxStyle.Padding, callout.TextBoxStyle.Padding);
        Assert.Equal(old.Points, callout.Points);
        Assert.Equal(old, callout.CaptureSnapshot() with { Points = old.Points, Color = old.Color, TextBoxStyle = old.TextBoxStyle });
        var badge = new ScreenshotAnnotation { Tool = EditTool.Counter, Number = 9, SizeScale = 2 };
        Assert.True(marks.Restyle(badge, apply: true));
        Assert.Equal((9, 2d, Navy, White), (badge.Number, badge.SizeScale, badge.Color, badge.TextColor));
    }

    [Theory]
    [InlineData(EditTool.Redact)]
    [InlineData(EditTool.Emoji)]
    [InlineData(EditTool.Pointer)]
    [InlineData(EditTool.Magnify)]
    public void NeverCountsOrChangesProtectedMarks(EditTool tool)
    {
        var mark = new ScreenshotAnnotation { Tool = tool, Bounds = new Rect(22, 8, 54, 41), RedactStyle = RedactionStyle.Solid };
        var before = mark.CaptureSnapshot();
        Assert.False(Marks.Restyle(mark, apply: false));
        Assert.False(Marks.Restyle(mark, apply: true));
        Assert.Equal(before, mark.CaptureSnapshot());
    }
}
