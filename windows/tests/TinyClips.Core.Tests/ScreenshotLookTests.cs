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

    private static ScreenshotLookStyle Complete()
    {
        var tools = ScreenshotLookTools.Default;
        var strokes = tools.Strokes;
        foreach (var kind in Enum.GetValues<ShapeKind>())
            strokes = strokes.With(EditTool.Shape, kind, strokes.For(EditTool.Shape, kind) with
            {
                Ink = Color.FromArgb((byte)kind, 100, 40, 90), Width = 3 + (int)kind,
                HasFill = kind.IsFillable(), Position = StrokeAlignment.Inside, Join = StrokeJoin.Bevel,
            });
        var labels = tools.Labels;
        foreach (var shape in Enum.GetValues<CalloutShape>())
        {
            var text = labels.For(shape);
            labels = labels.With(shape, text with
            {
                Font = "Georgia", Bold = true, Italic = true, Strikethrough = true, Underline = true,
                Accent = Navy, Size = 19 + (int)shape, PointerWidth = 11 * (int)shape,
                Box = text.Box.WithExplicitForeground() with { Padding = 20, CornerRadius = 32, BorderWidth = 2 },
                Foreground = Color.FromArgb(0, 49, 87, (byte)shape),
            });
        }
        return new(null, Docs.Canvas with { Frame = new(ExportFramePreset.PortraitThreeByFour,
            ExportHorizontalAlignment.Left, ExportVerticalAlignment.Bottom, false, BackgroundImagePlacement.Fit) }, tools with
        {
            Strokes = strokes with
            {
                Arrow = strokes.Arrow with { Ink = Coral, Width = 12, OutlineWidth = 2, Start = StrokeCap.Butt },
                Line = strokes.Line with { Ink = White, End = StrokeCap.Square },
                Pen = strokes.Pen with { Ink = Navy, Width = 2 },
            },
            Arrow = ArrowShapeOptions.Tapered with { Bend = 0.35 }, Radius = 27, Shapes = new(8, .7, 9),
            Labels = labels, Counter = new(Coral, Navy, 2),
            Pointer = PointerAppearance.Default with { Style = PointerStyle.Hand, Stroke = Navy,
                Shadow = PointerShadow.Default with { Enabled = false } }, PointerSize = 74,
            Emoji = "👩🏽‍💻", Lens = new(3.1, false), LensSize = 77, Redaction = RedactionStyle.Solid, Strength = RedactionLevel.Light,
        });
    }

    [Fact]
    public void V1IsNotRewrittenOrExpandedUntilItsOwnEdit()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "looks.json");
            const string old = """
                {"Version":1,"Looks":[{"Id":"C4F07974-019F-4BD1-B081-C5C0DE5E1157","Name":"Old","Style":{
                    "Marks":{"Ink":4278190335,"Width":4,"Fill":0,"Outline":4294967295,"OutlineWidth":2,
                             "Numeral":4294967295,"Foreground":null,"BoxFill":4294967295,"BoxBorder":null},
                    "Canvas":{"Backdrop":"Keep","Primary":null,"Secondary":null,"Direction":null,"Padding":0,"Corners":4,"Shadow":3}}}]}
                """;
            File.WriteAllText(path, old);
            var catalog = new ScreenshotLookCatalog(path);
            catalog.Reload();
            Assert.Equal(old, File.ReadAllText(path));
            var legacy = Assert.Single(catalog.Looks);
            var current = Complete();
            var receiving = current.Tools!;
            var applied = legacy.Style.Resolve(receiving);
            Assert.Equal(receiving, applied with { Strokes = receiving.Strokes, Labels = receiving.Labels, Counter = receiving.Counter });
            Assert.Equal(receiving.Counter.Scale, applied.Counter.Scale);
            Assert.Equal(receiving.Labels.Oval.Size, applied.Labels.Oval.Size);
            Assert.Null(applied.Labels.Oval.Foreground);
            Assert.Equal(White, applied.Labels.Oval.Box.BackgroundColor);
            Assert.Equal(current.Canvas.Frame, legacy.Style.Canvas.Over(current.Canvas).Frame);
            foreach (var kind in Enum.GetValues<ShapeKind>())
            {
                var stroke = applied.Strokes.For(EditTool.Shape, kind);
                Assert.Equal((legacy.Style.Marks!.Ink, 4d, false, StrokeJoin.Bevel), (stroke.Ink, stroke.Width, stroke.HasFill, stroke.Join));
            }
            var complete = catalog.Create("Guide", current);
            var reopened = new ScreenshotLookCatalog(path);
            reopened.Reload();
            Assert.Equal([legacy, complete], reopened.Looks.ToArray());
            var file = JsonNode.Parse(File.ReadAllText(path))!;
            Assert.Equal(2, file["Version"]!.GetValue<int>());
            var edited = new ScreenshotLookStyle(null, legacy.Style.Canvas with { Frame = LookFrame.Default },
                legacy.Style.Resolve(ScreenshotLookTools.Default));
            reopened.SaveEdit(legacy, "Old", edited);
            catalog.Reload();
            Assert.Equal(legacy with { Style = edited }, catalog.Looks[0]);
            Assert.Equal(complete, catalog.Looks[1]);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void CorruptToolRecipesAreProtected()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "looks.json");
            var catalog = new ScreenshotLookCatalog(path);
            var original = catalog.Create("Guide", Complete());
            var valid = File.ReadAllText(path);
            Action<JsonNode>[] corruptions = [
                t => t["Strokes"]!.AsObject().Remove("Star"), t => t["Strokes"]!["Ellipse"]!["Width"] = 0,
                t => t["Strokes"]!["XMark"]!["Fill"] = 1, t => t["Shapes"]!["StarPoints"] = 13,
                t => t["Labels"]!["Oval"]!["Box"]!["Overrides"] = 128, t => t["Labels"]!["Plain"]!["PointerWidth"] = -1,
                t => t["Labels"]!["Thought"]!["Box"]!["BorderColor"] = -1, t => t["Arrow"]!["Bend"] = 2,
                t => t["Lens"]!.AsObject().Remove("GlassOptics"), t => t["LensSize"] = 101,
                t => t["Emoji"] = "private 😀", t => t["Pointer"]!["Style"] = 9, t => t["Strength"] = 6,
                t => t["ImagePath"] = "private", t => t["Counter"]!["Scale"] = 17,
            ];
            foreach (var corrupt in corruptions)
            {
                var file = JsonNode.Parse(valid)!;
                corrupt(file["Looks"]![0]!["Style"]!["Tools"]!);
                var bad = file.ToJsonString();
                File.WriteAllText(path, bad);
                Assert.Throws<InvalidDataException>(catalog.Reload);
                Assert.Throws<InvalidDataException>(() => catalog.Delete(original));
                Assert.Equal(bad, File.ReadAllText(path));
                Assert.Equal(original, Assert.Single(catalog.Looks));
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void RestyleUsesActualVariantsWithoutChangingGeometryOrTypography()
    {
        var tools = Complete().Tools!;
        foreach (var kind in Enum.GetValues<ShapeKind>())
        {
            var tool = kind switch { ShapeKind.Rectangle => EditTool.Rectangle, ShapeKind.Ellipse => EditTool.Ellipse, _ => EditTool.Shape };
            var mark = new ScreenshotAnnotation { Tool = tool, Shape = kind, CornerRadius = 31, ShapeOptions = ShapeOptions.Default };
            Assert.True(tools.Restyle(mark, false));
            Assert.True(tools.Restyle(mark, true));
            Assert.Equal((byte)kind, mark.Color.A);
            Assert.Equal(3 + (int)kind, mark.Thickness);
            Assert.Equal((31d, ShapeOptions.Default), (mark.CornerRadius, mark.ShapeOptions));
            Assert.False(tools.Restyle(mark, false));
        }
        foreach (var tool in new[] { EditTool.Line, EditTool.Arrow, EditTool.Pen, EditTool.Counter })
        {
            var mark = new ScreenshotAnnotation { Tool = tool, Number = 5, Arrow = ArrowShapeOptions.Classic };
            Assert.True(tools.Restyle(mark, true));
            Assert.Equal(tool == EditTool.Counter ? tools.Counter.Ink : tools.Strokes.For(tool, default).Ink, mark.Color);
            Assert.Equal((5, ArrowShapeOptions.Classic), (mark.Number, mark.Arrow));
            Assert.False(tools.Restyle(mark, true));
        }
        foreach (var shape in new CalloutShape?[] { null, CalloutShape.Rectangle, CalloutShape.Oval, CalloutShape.Thought })
        {
            var mark = new ScreenshotAnnotation { Tool = shape.HasValue ? EditTool.Callout : EditTool.Text,
                Color = Navy, FontSize = 47, CalloutShape = shape ?? default, Text = "Keep this" };
            Assert.True(tools.Restyle(mark, true));
            Assert.Equal(tools.Labels.For(shape).Color, mark.Color);
            Assert.Equal((47d, "Keep this", false), (mark.FontSize, mark.Text, mark.Bold));
            Assert.False(tools.Restyle(mark, false));
        }
    }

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
                draft with { Marks = draft.Marks! with { BoxBorder = default(Color) } }));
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
            foreach (var bad in new[] { "{", """{"Version":3,"Looks":[]}""", """{"Version":1,"Looks":[null]}""",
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
