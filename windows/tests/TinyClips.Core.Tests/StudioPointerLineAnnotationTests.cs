using System.Text.Json.Nodes;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>The mouse pointer and the line: two kinds of annotation of the v4 project. The same on the Mac.</summary>
public sealed class StudioPointerLineAnnotationTests
{
    private const double Tolerance = 1e-9;
    private const double Width = 1000;
    private const double Height = 500;

    private static StudioEditorModel Model(StudioAnnotation[]? annotations = null, StudioMarkDefaults? marks = null) =>
        new(new StudioProject
        {
            Id = "p",
            Sources = new StudioSources { Screen = new StudioScreenSource { Width = 1920, Height = 1080, Duration = 60 } },
            Canvas = new StudioCanvas { Padding = 0, MarkDefaults = marks },
            Scenes = [new StudioScene { Layout = StudioLayout.Screen }],
            Overlays = new StudioOverlays { Annotations = annotations ?? [] },
        });

    private static StudioResolvedAnnotation Resolve(StudioAnnotation annotation)
    {
        Assert.True(StudioAnnotationGeometry.TryResolve(annotation with { Attach = StudioAnnotationAttach.Frame, End = 5 }, 0, default, 1, Width, Height, out var resolved));
        return resolved;
    }

    private static readonly StudioAnnotation FrameLine = new()
    {
        Kind = StudioAnnotationKinds.Line, Attach = StudioAnnotationAttach.Frame, X = 0.2, Y = 0.2, OffsetX = 0.2, OffsetY = 0.2,
    };

    private static readonly StudioAnnotation FramePointer = new()
    {
        Kind = StudioAnnotationKinds.Pointer, Attach = StudioAnnotationAttach.Frame, X = 0.2, Y = 0.2,
    };

    [Fact]
    public void BothKindsAreKnown_AndOnlyTheLineIsAStrokeWithAnOffset()
    {
        Assert.True(StudioAnnotationKinds.IsKnown(StudioAnnotationKinds.Line));
        Assert.True(StudioAnnotationKinds.IsKnown(StudioAnnotationKinds.Pointer));
        Assert.False(StudioAnnotationKinds.IsKnown("highlight"));
        Assert.True(StudioAnnotationKinds.IsStroke(StudioAnnotationKinds.Line));
        Assert.True(StudioAnnotationKinds.HasOffset(StudioAnnotationKinds.Line));
        Assert.False(StudioAnnotationKinds.IsStroke(StudioAnnotationKinds.Pointer));
        Assert.False(StudioAnnotationKinds.HasOffset(StudioAnnotationKinds.Pointer));
        Assert.False(StudioAnnotationKinds.IsArea(StudioAnnotationKinds.Line));
        Assert.False(StudioAnnotationKinds.IsArea(StudioAnnotationKinds.Pointer));
    }

    [Fact]
    public void ALine_IsAShaftWithNoHead_DrawnInItsColorAtAStrokeOfItsSize()
    {
        var line = Resolve(FrameLine with { Size = StudioAnnotationSize.Large, Scale = 2, FillOpacity = 0.5, Rotation = 450 });

        Assert.True(line.IsLine);
        Assert.Equal(new StudioPoint(200, 100), line.Anchor);
        Assert.Equal(new StudioPoint(300, 200), line.Tail);
        Assert.Equal(line.Anchor, line.HeadBase);
        Assert.Equal(0, line.HalfWidth);
        Assert.True(line.HasShaft);
        Assert.Equal(Height * 0.013 * 2, line.Stroke, Tolerance);
        Assert.Equal(0.5, line.FillOpacity);
        Assert.Equal(90, line.Rotation);
        Assert.Equal(StudioAnnotationGeometry.GetStyleColors(StudioAnnotationStyle.Red).Fill, line.Fill);
        Assert.Equal("#102030", Resolve(FrameLine with { Fill = "#102030" }).Fill);
        Assert.Equal(1, Resolve(FrameLine).FillOpacity);
    }

    [Fact]
    public void ALineThatStartsWhereItEnds_IsNotDrawn()
    {
        var empty = FrameLine with { OffsetX = 0, OffsetY = 0, End = 5 };
        Assert.False(StudioAnnotationGeometry.TryResolve(empty, 0, default, 1, Width, Height, out _));
    }

    [Theory]
    [InlineData(StudioAnnotationSize.Small, 0.035)]
    [InlineData(StudioAnnotationSize.Medium, 0.05)]
    [InlineData(StudioAnnotationSize.Large, 0.075)]
    public void APointer_HasASideOfAShareOfTheShortSide_TimesItsScale(StudioAnnotationSize size, double share)
    {
        var pointer = Resolve(FramePointer with { Size = size, Scale = 1.5, Shadow = true, Rotation = -90 });

        Assert.True(pointer.IsPointer);
        Assert.Equal(Height * share * 1.5, pointer.PointerSide, Tolerance);
        Assert.Equal(pointer.PointerSide * StudioAnnotationGeometry.PointerOutlineInSides, pointer.Stroke, Tolerance);
        Assert.True(pointer.HasShadow);
        Assert.Equal(-90, pointer.Rotation);
        Assert.Equal(1, pointer.FillOpacity);
        Assert.False(Resolve(FramePointer).HasShadow);
    }

    [Fact]
    public void APointer_IsWhiteWithABlackOutline_UntilItHasColorsOfItsOwn_AndItsStyleIsIgnored()
    {
        Assert.Equal(("#FFFFFF", "#000000"), StudioAnnotationGeometry.GetEffectiveColors(FramePointer with { Style = StudioAnnotationStyle.Blue }));
        Assert.Equal(("#112233", "#445566"), StudioAnnotationGeometry.GetEffectiveColors(FramePointer with { Fill = "#112233", TextColor = "#445566" }));
        var pointer = Resolve(FramePointer with { Style = StudioAnnotationStyle.Dark, TextColor = "#445566" });
        Assert.Equal(("#FFFFFF", "#445566"), (pointer.Fill, pointer.TextColor));
    }

    [Fact]
    public void APointerDoesNotNeedText_AndIsOnlyDrawnWhileItLasts()
    {
        Assert.Equal(string.Empty, FramePointer.Text);
        Assert.True(StudioAnnotationGeometry.TryResolve(FramePointer with { End = 5 }, 0, default, 1, Width, Height, out _));
        Assert.False(StudioAnnotationGeometry.TryResolve(FramePointer with { End = 5 }, 0, default, 5, Width, Height, out _));
    }

    [Fact]
    public void ThePointersOutlinesAndHotspotsAreTheScreenshotEditors()
    {
        (PointerStyle Style, (double, double) Hotspot, double[] Outline)[] documented =
        [
            (PointerStyle.Arrow, (0.08, 0.04), [.08, .04, .08, .84, .29, .64, .45, .96, .59, .89, .42, .58, .72, .58]),
            (PointerStyle.Hand, (0.36, 0.04), [.36, .04, .46, .04, .46, .40, .55, .36, .63, .40, .70, .38, .81, .45, .81, .72, .70, .96, .35, .96, .25, .74, .12, .62, .13, .52, .20, .48, .36, .61]),
            (PointerStyle.Text, (0.5, 0.5), [.24, .04, .76, .04, .76, .16, .58, .16, .58, .84, .76, .84, .76, .96, .24, .96, .24, .84, .42, .84, .42, .16, .24, .16]),
        ];
        foreach (var (style, hotspot, outline) in documented)
        {
            Assert.Equal(hotspot, (PointerGeometry.Hotspot(style).X, PointerGeometry.Hotspot(style).Y));
            var points = PointerGeometry.Outline(style);
            Assert.Equal(outline.Length / 2, points.Count);
            for (var i = 0; i < points.Count; i++)
            {
                Assert.Equal(outline[2 * i], points[i].X, 9);
                Assert.Equal(outline[(2 * i) + 1], points[i].Y, 9);
            }
        }
    }

    [Theory]
    [InlineData(StudioPointerStyle.Arrow)]
    [InlineData(StudioPointerStyle.Hand)]
    [InlineData(StudioPointerStyle.Text)]
    public void ThePointerIsHeldByItsHotspot_AndItsBoundsHoldTheOutline(StudioPointerStyle style)
    {
        var anchor = new StudioPoint(300, 150);
        var side = 40.0;
        var outline = StudioAnnotationGeometry.GetPointerOutline(anchor, style, side);
        var bounds = StudioAnnotationGeometry.GetPointerBounds(anchor, style, side);
        var square = StudioAnnotationGeometry.GetPointerSquare(anchor, style, side);

        Assert.Equal(side, square.Width);
        Assert.Equal(outline.Min(point => point.X), bounds.X, 9);
        Assert.Equal(outline.Min(point => point.Y), bounds.Y, 9);
        Assert.Equal(outline.Max(point => point.X), bounds.X + bounds.Width, 9);
        Assert.Equal(outline.Max(point => point.Y), bounds.Y + bounds.Height, 9);
        var hotspot = PointerGeometry.Hotspot(style == StudioPointerStyle.Hand ? PointerStyle.Hand : style == StudioPointerStyle.Text ? PointerStyle.Text : PointerStyle.Arrow);
        Assert.Equal(anchor.X, square.X + (hotspot.X * side), 9);
        Assert.Equal(anchor.Y, square.Y + (hotspot.Y * side), 9);
    }

    // Dragging, on a canvas of 1000 by 500 that the screen fills

    private static StudioResolvedFrame WholeCanvas()
    {
        var frame = StudioLayoutResolver.Resolve(Model().Project, null, 0, Width, Height);
        return frame with
        {
            Screen = frame.Screen!.Value with { Rect = new StudioFrameRect(0, 0, Width, Height), Source = new StudioFrameRect(0, 0, 1, 1) },
        };
    }

    private static StudioAnnotationMove? Moved(StudioAnnotation annotation, StudioAnnotationPart part, double x, double y, StudioPoint? drawnBoxCenter = null) =>
        StudioAnnotationGeometry.GetMoved(annotation, part, x, y, WholeCanvas(), Width, Height, drawnBoxCenter);

    private static StudioPoint DrawnFarEnd(StudioAnnotation annotation, StudioAnnotationMove move)
    {
        var anchor = new StudioPoint(move.X * Width, move.Y * Height);
        return StudioAnnotationGeometry.Rotate(new StudioPoint(anchor.X + (move.OffsetX * Height), anchor.Y + (move.OffsetY * Height)), anchor, annotation.Rotation);
    }

    private static void AssertNear(StudioPoint expected, StudioPoint actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
    }

    // A quarter, a half and a turn that is neither, which is where a sign or a missed rotation shows.
    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(33)]
    public void ATurnedLine_KeepsWhatIsDraggedUnderThePointer_AndTheOtherEndWhereItIs(double rotation)
    {
        var line = FrameLine with { Rotation = rotation };
        var farEnd = StudioAnnotationGeometry.Rotate(new StudioPoint(300, 200), new StudioPoint(200, 100), rotation);

        var tail = Moved(line, StudioAnnotationPart.Tail, 50, -25)!.Value;
        Assert.Equal((0.2, 0.2), (tail.X, tail.Y));
        AssertNear(new StudioPoint(farEnd.X + 50, farEnd.Y - 25), DrawnFarEnd(line, tail));

        var tip = Moved(line, StudioAnnotationPart.Tip, 100, 50)!.Value;
        Assert.Equal(0.3, tip.X, 9);
        Assert.Equal(0.3, tip.Y, 9);
        AssertNear(farEnd, DrawnFarEnd(line, tip));

        var body = Moved(line, StudioAnnotationPart.Body, 100, 50)!.Value;
        Assert.Equal((0.3, 0.3, 0.2, 0.2), (Math.Round(body.X, 9), Math.Round(body.Y, 9), body.OffsetX, body.OffsetY));
    }

    [Fact]
    public void ALine_DoesNotCollapseUnderADrag_ButItsBodyMovesAsItIs()
    {
        var line = FrameLine with { OffsetX = 0.1, OffsetY = 0 };
        Assert.Null(Moved(line, StudioAnnotationPart.Tail, -50, 0));
        Assert.Null(Moved(line, StudioAnnotationPart.Tip, 50, 0));
        Assert.NotNull(Moved(line, StudioAnnotationPart.Body, 50, 0));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(33)]
    public void ATurnedPointer_IsMovedByItsHotspot_WhereverItsOutlineIsDrawn(double rotation)
    {
        var pointer = FramePointer with { Rotation = rotation, OffsetX = 0.3, OffsetY = -0.3 };

        // The press lands on the drawn outline, away from the hotspot: the hotspot goes by the same pixels.
        var move = Moved(pointer, StudioAnnotationPart.Box, 100, 50, new StudioPoint(260, 130))!.Value;

        Assert.Equal(0.3, move.X, 9);
        Assert.Equal(0.3, move.Y, 9);
        Assert.Equal((0.3, -0.3), (move.OffsetX, move.OffsetY));
    }

    [Fact]
    public void APointerSettlesOnTheCenterLines_AndSaysSo()
    {
        var near = Moved(FramePointer, StudioAnnotationPart.Box, 298, 148)!.Value;

        Assert.Equal((0.5, 0.5, true, true), (near.X, near.Y, near.IsOnVerticalCenter, near.IsOnHorizontalCenter));
    }

    [Fact]
    public void ACornerScalesAPointerAndALineAroundTheAnchor_AndOnlyTheLinesFarEndScalesWithIt()
    {
        var anchor = new StudioPoint(500, 250);
        var pressed = new StudioPoint(500, 350);
        var current = new StudioPoint(500, 450);
        var pointer = StudioAnnotationGeometry.Transform(FramePointer with { OffsetX = 0.1, OffsetY = 0.2, Rotation = 90 }, StudioAnnotationPart.BottomRight, anchor, pressed, current)!.Value;
        Assert.Equal(2, pointer.Scale);
        Assert.Equal((0.1, 0.2), (pointer.OffsetX, pointer.OffsetY));
        Assert.Null(pointer.Rotation);

        var line = StudioAnnotationGeometry.Transform(FrameLine with { OffsetX = 0.1, OffsetY = 0.2, Rotation = 90 }, StudioAnnotationPart.BottomRight, anchor, pressed, current)!.Value;
        Assert.Equal(2, line.Scale);
        Assert.Equal((0.2, 0.4), (line.OffsetX, line.OffsetY));

        var turned = StudioAnnotationGeometry.Transform(FramePointer with { Rotation = 170 }, StudioAnnotationPart.Rotate, anchor, new StudioPoint(500, 150), new StudioPoint(600, 250))!.Value;
        Assert.Equal(-100, turned.Rotation);
    }

    [Fact]
    public void AnAnnotationThatFollowsTheScreen_StaysOnWhatItPointsAt()
    {
        var project = Model().Project with { Zooms = [new StudioZoom { Start = 0, End = 10, Scale = 2, Focus = new StudioZoomFocus { X = 0.25, Y = 0.25 }, EaseIn = 0, EaseOut = 0 }] };
        var frame = StudioLayoutResolver.Resolve(project, null, 5, Width, Height);

        foreach (var kind in new[] { StudioAnnotationKinds.Pointer, StudioAnnotationKinds.Line })
        {
            var annotation = FrameLine with { Kind = kind, Attach = StudioAnnotationAttach.Screen, X = 0.25, Y = 0.25, End = 10 };
            Assert.True(StudioAnnotationGeometry.TryResolve(annotation, 0, frame, 5, Width, Height, out var resolved));
            Assert.Equal(new StudioPoint(Width / 2, Height / 2), resolved.Anchor);
            var beside = annotation with { X = 0.9, Y = 0.9 };
            Assert.False(StudioAnnotationGeometry.TryResolve(beside, 0, frame, 5, Width, Height, out _));
        }
    }

    // The model

    [Fact]
    public void AddingAPointer_GivesItItsStyleAndAShadow_AndAddingALineGivesItNoText()
    {
        var model = Model();

        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Pointer, 10, null, pointerStyle: StudioPointerStyle.Hand).Changed);
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Pointer, 10, null, pointerStyle: (StudioPointerStyle)99).Changed);
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Line, 10, null, pointerStyle: StudioPointerStyle.Hand).Changed);
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Arrow, 10, null, pointerStyle: StudioPointerStyle.Text).Changed);

        var (hand, unknown, line, arrow) = (model.Project.Overlays.Annotations[0], model.Project.Overlays.Annotations[1], model.Project.Overlays.Annotations[2], model.Project.Overlays.Annotations[3]);
        Assert.Equal((StudioAnnotationKinds.Pointer, StudioPointerStyle.Hand, true, string.Empty, StudioAnnotationAttach.Screen), (hand.Kind, hand.PointerStyle, hand.Shadow, hand.Text, hand.Attach));
        Assert.Equal((StudioPointerStyle.Arrow, true), (unknown.PointerStyle, unknown.Shadow));
        Assert.Equal((StudioAnnotationKinds.Line, StudioPointerStyle.Arrow, false, string.Empty), (line.Kind, line.PointerStyle, line.Shadow, line.Text));
        Assert.Equal((StudioPointerStyle.Arrow, false), (arrow.PointerStyle, arrow.Shadow));
        Assert.Equal((10, 13), (line.Start, line.End));
    }

    [Fact]
    public void ThePointersLookIsEditedOnAPointerOnly_AndTheFadeOnAPointerAndALine()
    {
        var model = Model([
            new StudioAnnotation { Id = "p", Kind = StudioAnnotationKinds.Pointer, Start = 0, End = 5 },
            new StudioAnnotation { Id = "l", Kind = StudioAnnotationKinds.Line, Start = 0, End = 5 },
            new StudioAnnotation { Id = "a", Kind = StudioAnnotationKinds.Arrow, Start = 0, End = 5 },
        ]);

        Assert.True(model.SetAnnotationPointerStyle(0, StudioPointerStyle.Text).Changed);
        Assert.False(model.SetAnnotationPointerStyle(0, StudioPointerStyle.Text).Changed);
        Assert.False(model.SetAnnotationPointerStyle(0, (StudioPointerStyle)7).Changed);
        Assert.False(model.SetAnnotationPointerStyle(1, StudioPointerStyle.Hand).Changed);
        Assert.False(model.SetAnnotationPointerStyle(2, StudioPointerStyle.Hand).Changed);

        Assert.True(model.SetAnnotationFillOpacity(0, 0.4).Changed);
        Assert.True(model.SetAnnotationFillOpacity(1, 3).Changed);
        Assert.False(model.SetAnnotationFillOpacity(2, 0.4).Changed);
        var list = model.Project.Overlays.Annotations;
        Assert.Equal((StudioPointerStyle.Text, 0.4, 1.0, (double?)null), (list[0].PointerStyle, list[0].FillOpacity, list[1].FillOpacity, list[2].FillOpacity));
    }

    [Fact]
    public void ALineTakesTheArrowsMarkDefault_AndAPointerTakesNone()
    {
        var marks = new StudioMarkDefaults { Arrow = new StudioArrowMarkDefaults { Fill = "#111111" }, Shape = new StudioShapeMarkDefaults { Fill = "#222222" } };
        var line = AddedWith(marks, StudioAnnotationKinds.Line);
        var pointer = AddedWith(marks, StudioAnnotationKinds.Pointer);
        var plain = AddedWith(null, StudioAnnotationKinds.Pointer);

        Assert.Equal("#111111", line.Fill);
        Assert.Equal((plain.Fill, plain.TextColor), (pointer.Fill, pointer.TextColor));
        Assert.Equal(string.Empty, pointer.Fill);
    }

    private static StudioAnnotation AddedWith(StudioMarkDefaults? marks, string kind)
    {
        var model = Model(marks: marks);
        Assert.True(model.AddAnnotation(kind, 10, null).Changed);
        return Assert.Single(model.Project.Overlays.Annotations);
    }

    // Text and a callout are one tool in the panel: switching between them leaves the box where it is.

    [Theory]
    [InlineData(StudioAnnotationAttach.Frame, 0)]
    [InlineData(StudioAnnotationAttach.Frame, 90)]
    [InlineData(StudioAnnotationAttach.Frame, 180)]
    [InlineData(StudioAnnotationAttach.Frame, 33)]
    [InlineData(StudioAnnotationAttach.Screen, 90)]
    [InlineData(StudioAnnotationAttach.Screen, 33)]
    public void SwitchingTextToACalloutAndBack_LeavesTheBoxWhereItIs(StudioAnnotationAttach attach, double rotation)
    {
        var text = new StudioAnnotation
        {
            Id = "t", Kind = StudioAnnotationKinds.Text, Attach = attach, Start = 0, End = 5, X = 0.4, Y = 0.5, Text = "Hi",
            OffsetX = 0.1, OffsetY = -0.2, Rotation = rotation, Style = StudioAnnotationStyle.Blue, Fill = "#102030",
        };
        var model = Model([text]);
        var size = StudioCanvasMath.NaturalSize(model.Project);

        StudioPoint BoxCenter(StudioAnnotation annotation)
        {
            var frame = StudioLayoutResolver.Resolve(model.Project, null, 1, size.Width, size.Height);
            Assert.True(StudioAnnotationGeometry.TryResolve(annotation, 0, frame, 1, size.Width, size.Height, out var resolved));
            return StudioAnnotationGeometry.Rotate(resolved.BoxCenter, resolved.Anchor, resolved.Rotation);
        }

        var before = BoxCenter(model.Project.Overlays.Annotations[0]);
        Assert.True(model.SetAnnotationKind(0, StudioAnnotationKinds.Callout, null, 1).Changed);
        var callout = model.Project.Overlays.Annotations[0];
        Assert.Equal((StudioAnnotationKinds.Callout, "Hi", StudioAnnotationStyle.Blue, "#102030", rotation), (callout.Kind, callout.Text, callout.Style, callout.Fill, callout.Rotation));
        AssertNear(before, BoxCenter(callout));

        Assert.False(model.SetAnnotationKind(0, StudioAnnotationKinds.Callout, null, 1).Changed);
        Assert.True(model.SetAnnotationKind(0, StudioAnnotationKinds.Text, null, 1).Changed);
        AssertNear(before, BoxCenter(model.Project.Overlays.Annotations[0]));
    }

    [Theory]
    [InlineData(StudioCalloutShape.Oval)]
    [InlineData(StudioCalloutShape.Thought)]
    public void ACalloutShape_IsOneEditThatKeepsTheContentAndTheBoxInPlace(StudioCalloutShape shape)
    {
        var text = new StudioAnnotation
        {
            Id = "t", Kind = StudioAnnotationKinds.Text, Attach = StudioAnnotationAttach.Frame, Start = 0, End = 5, X = 0.4, Y = 0.5, Text = "Hi",
            OffsetX = 0.1, OffsetY = -0.2, Rotation = 33, Style = StudioAnnotationStyle.Blue, Fill = "#102030",
        };
        var model = Model([text]);

        Assert.True(model.SetAnnotationKind(0, StudioAnnotationKinds.Callout, null, 1, shape).Changed);
        var bubble = model.Project.Overlays.Annotations[0];
        Assert.Equal((StudioAnnotationKinds.Callout, shape, "Hi", StudioAnnotationStyle.Blue, "#102030", 33d), (bubble.Kind, bubble.CalloutShape, bubble.Text, bubble.Style, bubble.Fill, bubble.Rotation));

        // Callout to callout changes only the shape, so the box does not move.
        var other = shape == StudioCalloutShape.Oval ? StudioCalloutShape.Thought : StudioCalloutShape.Oval;
        Assert.True(model.SetAnnotationKind(0, StudioAnnotationKinds.Callout, null, 1, other).Changed);
        var changed = model.Project.Overlays.Annotations[0];
        Assert.Equal((other, bubble.X, bubble.Y, bubble.OffsetX, bubble.OffsetY), (changed.CalloutShape, changed.X, changed.Y, changed.OffsetX, changed.OffsetY));
        Assert.False(model.SetAnnotationKind(0, StudioAnnotationKinds.Callout, null, 1, other).Changed);

        // Without a shape the callout keeps the one it has; text has none.
        Assert.False(model.SetAnnotationKind(0, StudioAnnotationKinds.Callout, null, 1).Changed);
        Assert.True(model.SetAnnotationKind(0, StudioAnnotationKinds.Text, null, 1).Changed);
        Assert.Equal(StudioCalloutShape.Rectangle, model.Project.Overlays.Annotations[0].CalloutShape);
        Assert.False(model.SetAnnotationKind(0, StudioAnnotationKinds.Callout, null, 1, (StudioCalloutShape)9).Changed);
    }

    [Fact]
    public void OnlyATextAndACalloutSwitch()
    {
        var model = Model([new StudioAnnotation { Id = "a", Kind = StudioAnnotationKinds.Arrow, Start = 0, End = 5 }]);

        Assert.False(model.SetAnnotationKind(0, StudioAnnotationKinds.Callout, null, 1).Changed);
        Assert.False(model.SetAnnotationKind(0, StudioAnnotationKinds.Pointer, null, 1).Changed);
        Assert.False(model.SetAnnotationKind(5, StudioAnnotationKinds.Text, null, 1).Changed);
        Assert.Equal(StudioAnnotationKinds.Arrow, model.Project.Overlays.Annotations[0].Kind);
    }

    // The file

    private const string MinimalProject = """
        { "id": "p", "sources": { "screen": { "width": 1920, "height": 1080, "duration": 10 } }, "overlays": OVERLAYS }
        """;

    [Fact]
    public void APointersStyle_IsWrittenOnlyWhenItIsNotAnArrow_AndAnythingElseReadsAsAnArrow()
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", """
            { "annotations": [
              { "id": "a", "kind": "pointer", "start": 0, "end": 2, "pointerStyle": "arrow" },
              { "id": "h", "kind": "pointer", "start": 0, "end": 2, "pointerStyle": "hand", "shadow": true, "fillOpacity": 0.4, "rotation": 450 },
              { "id": "t", "kind": "pointer", "start": 0, "end": 2, "pointerStyle": "text" },
              { "id": "u", "kind": "pointer", "start": 0, "end": 2, "pointerStyle": "cross" },
              { "id": "n", "kind": "pointer", "start": 0, "end": 2, "pointerStyle": 3 },
              { "id": "m", "kind": "pointer", "start": 0, "end": 2 }
            ] }
            """));

        var annotations = project.Overlays.Annotations;
        Assert.Equal(
            [StudioPointerStyle.Arrow, StudioPointerStyle.Hand, StudioPointerStyle.Text, StudioPointerStyle.Arrow, StudioPointerStyle.Arrow, StudioPointerStyle.Arrow],
            annotations.Select(annotation => annotation.PointerStyle));

        var written = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["overlays"]!["annotations"]!.AsArray();
        Assert.Null(written[0]!.AsObject()["pointerStyle"]);
        Assert.Equal("hand", (string)written[1]!["pointerStyle"]!);
        Assert.Equal("text", (string)written[2]!["pointerStyle"]!);
        Assert.Null(written[3]!.AsObject()["pointerStyle"]);
        Assert.Null(written[5]!.AsObject()["pointerStyle"]);
        Assert.True((bool)written[1]!["shadow"]!);
        Assert.Equal(0.4, (double)written[1]!["fillOpacity"]!);
        Assert.Equal(450, (double)written[1]!["rotation"]!);

        var again = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project)).Overlays.Annotations;
        Assert.Equal((StudioPointerStyle.Hand, true, 0.4, 450.0), (again[1].PointerStyle, again[1].Shadow, again[1].FillOpacity, again[1].Rotation));
    }

    [Fact]
    public void ALinesFields_RoundTrip_AndTheKindIsStillKeptWhereItIsNotKnown()
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", """
            { "annotations": [
              { "id": "l", "kind": "line", "start": 1, "end": 2, "x": 0.1, "y": 0.2, "offsetX": 0.3, "offsetY": -0.1, "fill": "#abcdef", "size": "large", "scale": 2, "fillOpacity": 0.25, "rotation": 30 },
              { "id": "f", "kind": "wavy", "start": 0, "end": 1, "pointerStyle": "hand", "later": { "keep": true } }
            ] }
            """));

        var again = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project)).Overlays.Annotations;
        var line = again[0];
        Assert.Equal((StudioAnnotationKinds.Line, 0.1, 0.2, 0.3, -0.1, "#abcdef", StudioAnnotationSize.Large, 2.0, 0.25, 30.0),
            (line.Kind, line.X, line.Y, line.OffsetX, line.OffsetY, line.Fill, line.Size, line.Scale, line.FillOpacity, line.Rotation));

        Assert.False(StudioAnnotationKinds.IsKnown(again[1].Kind));
        Assert.False(StudioAnnotationGeometry.TryResolve(again[1], 1, default, 0.5, Width, Height, out _));
        var written = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["overlays"]!["annotations"]![1]!;
        Assert.Equal("wavy", (string)written["kind"]!);
        Assert.True((bool)written["later"]!["keep"]!);
    }
}
