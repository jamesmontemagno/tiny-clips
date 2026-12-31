using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioAnnotationTests
{
    private const double Tolerance = 1e-6;

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(37)]
    public void DraggingARotatedMidpointChangesOnlyTheBend(double angle)
    {
        var arrow = new StudioAnnotation { Attach = StudioAnnotationAttach.Frame, OffsetX = -0.4, OffsetY = 0, Rotation = angle, ArrowBend = -0.1 };
        var radians = angle * Math.PI / 180;
        var move = StudioAnnotationGeometry.GetMoved(arrow, StudioAnnotationPart.Bend,
            60 * Math.Sin(radians), -60 * Math.Cos(radians), default, 1000, 500)!.Value;
        Assert.Equal(0.2, move.ArrowBend!.Value, 9);
        Assert.Equal((arrow.X, arrow.Y, arrow.OffsetX, arrow.OffsetY), (move.X, move.Y, move.OffsetX, move.OffsetY));
        Assert.Null(move.Rotation);
    }

    [Theory]
    [InlineData(StudioAnnotationStyle.Lagoon)]
    [InlineData(StudioAnnotationStyle.Neon)]
    public void CurvedPresetSurvivesTransferAndCustomInkOverridesOnlyTheEffect(StudioAnnotationStyle style)
    {
        var arrow = new StudioAnnotation { Id = "a", Attach = StudioAnnotationAttach.Frame, End = 5, Style = style, ArrowBend = 0.4 };
        var copy = StudioAnnotationClipboard.Decode(StudioAnnotationClipboard.Encode(new(arrow, 5))).Annotation;
        Assert.Equal(style, copy.Style);
        Assert.True(StudioAnnotationGeometry.TryResolve(copy, 0, default, 1, 1000, 500, out var preset));
        Assert.True(preset.HasEffect);
        Assert.True(StudioAnnotationGeometry.TryResolve(copy with { Fill = "#ABCDEF" }, 0, default, 1, 1000, 500, out var custom));
        Assert.False(custom.HasEffect);
        Assert.Equal(0.4, custom.ArrowBend);
        Assert.Equal("#ABCDEF", custom.Fill);
    }

    [Theory]
    [InlineData("arrow")]
    [InlineData("callout")]
    [InlineData("text")]
    [InlineData("emoji")]
    [InlineData("line")]
    [InlineData("pointer")]
    [InlineData("rectangle")]
    [InlineData("ellipse")]
    [InlineData("redact")]
    public void RotationRoundTripsAndResolvesWithoutMovingItsPivot(string kind)
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", "{}")) with
        {
            Overlays = new StudioOverlays
            {
                Annotations = [new StudioAnnotation { Kind = kind, Attach = StudioAnnotationAttach.Frame, End = 5, Text = "Hi", Rotation = 450 }],
            },
        };
        var again = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project)).Overlays.Annotations[0];
        Assert.Equal(450, again.Rotation);
        Assert.True(StudioAnnotationGeometry.TryResolve(again, 0, default, 1, 1000, 500, out var resolved));
        Assert.Equal(90, resolved.Rotation);
        Assert.Equal(new StudioPoint(500, 250), resolved.Anchor);
    }

    [Theory]
    [InlineData("arrow")]
    [InlineData("callout")]
    [InlineData("text")]
    [InlineData("emoji")]
    public void ACornerScalesFromThePressSnapshotAroundTheAnchor(string kind)
    {
        var start = new StudioAnnotation { Kind = kind, OffsetX = 0.1, OffsetY = 0.2, Rotation = 90 };
        var moved = StudioAnnotationGeometry.Transform(start, StudioAnnotationPart.BottomRight,
            new(500, 250), new(500, 350), new(500, 450))!.Value;
        Assert.Equal(2, moved.Scale);
        Assert.Equal(0.5, moved.X);
        Assert.Equal(kind is "arrow" or "callout" ? 0.2 : 0.1, moved.OffsetX, 6);
        Assert.Null(moved.Rotation);
    }

    [Fact]
    public void RotationTracksThePointerAcrossTheAngleBoundary()
    {
        var start = new StudioAnnotation { Rotation = 170 };
        var moved = StudioAnnotationGeometry.Transform(start, StudioAnnotationPart.Rotate,
            new(500, 250), new(500, 150), new(600, 250))!.Value;
        Assert.Equal(-100, moved.Rotation);
        Assert.Null(moved.Scale);
        Assert.Null(StudioAnnotationGeometry.Transform(start, StudioAnnotationPart.Rotate, new(500, 250), new(500, 250), new(600, 250)));
    }

    [Theory]
    [InlineData("rectangle")]
    [InlineData("ellipse")]
    [InlineData("redact")]
    public void ARotatedCornerKeepsTheOppositeCornerFixed(string kind)
    {
        var start = new StudioAnnotation { Kind = kind, Attach = StudioAnnotationAttach.Frame, End = 5, Width = 0.2, Height = 0.2, Rotation = 90 };
        var move = StudioAnnotationGeometry.GetAreaMoved(start, StudioAnnotationPart.BottomRight, 0, 100, default, 1000, 500)!.Value;
        Assert.Equal(0.3, move.Width!.Value, 6);
        Assert.Equal(0.2, move.Height!.Value, 6);
        var fixedCorner = StudioAnnotationGeometry.Rotate(new(400, 200), new(500, 250), 90);
        var center = new StudioPoint(move.X * 1000, move.Y * 500);
        var after = StudioAnnotationGeometry.Rotate(new(center.X - move.Width.Value * 500, center.Y - move.Height.Value * 250), center, 90);
        Assert.Equal(fixedCorner.X, after.X, 6);
        Assert.Equal(fixedCorner.Y, after.Y, 6);
    }

    [Fact]
    public void ARotatedScreenAreaCanEnterTheCropEvenWhenItsUnrotatedBoundsAreOutside()
    {
        var frame = new StudioResolvedFrame(0, StudioLayout.Screen,
            new StudioResolvedScreen(new(0, 0, 1000, 500), new(0.4, 0, 0.6, 1), 0, default), null);
        var start = new StudioAnnotation { Kind = StudioAnnotationKinds.Rectangle, End = 5, X = 0.35, Width = 0.04, Height = 0.6, Rotation = 90 };
        Assert.True(StudioAnnotationGeometry.TryResolve(start, 0, frame, 1, 1000, 500, out _));
        Assert.False(StudioAnnotationGeometry.TryResolve(start with { Rotation = 0 }, 0, frame, 1, 1000, 500, out _));
    }

    private const string MinimalProject = """
        { "id": "p", "sources": { "screen": { "width": 1920, "height": 1080, "duration": 10 } }, "overlays": OVERLAYS }
        """;

    [Fact]
    public void SharedFixturesMatchWindowsImplementation()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "annotations");
        var files = Directory.EnumerateFiles(folder, "*.json").Order().ToArray();
        Assert.NotEmpty(files);

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var root = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            var project = StudioProjectJson.ReadProject(root["project"]!.ToJsonString());
            var cases = root["cases"]!.AsArray();
            for (var caseIndex = 0; caseIndex < cases.Count; caseIndex++)
            {
                VerifyCase(name, caseIndex, project, cases[caseIndex]!.AsObject());
            }
        }
    }

    private static void VerifyCase(string name, int caseIndex, StudioProject project, JsonObject testCase)
    {
        var time = testCase["time"]!.GetValue<double>();
        var width = testCase["canvas"]!["width"]!.GetValue<double>();
        var height = testCase["canvas"]!["height"]!.GetValue<double>();
        var textWidth = testCase["textSize"]!["width"]!.GetValue<double>();
        var textHeight = testCase["textSize"]!["height"]!.GetValue<double>();
        var frame = StudioLayoutResolver.Resolve(project, time, width, height);

        var actual = new List<StudioResolvedAnnotation>();
        foreach (var index in StudioAnnotationGeometry.DrawOrder(project.Overlays.Annotations, time))
        {
            if (StudioAnnotationGeometry.TryResolve(project.Overlays.Annotations[index], index, frame, time, width, height, out var resolved))
            {
                actual.Add(resolved);
            }
        }

        var expected = testCase["expected"]!.AsArray();
        var where = $"{name} case {caseIndex}";
        Assert.True(expected.Count == actual.Count, $"{where}: {actual.Count} drawn, expected {expected.Count}");
        for (var i = 0; i < expected.Count; i++)
        {
            var entry = expected[i]!.AsObject();
            var item = actual[i];
            var label = $"{where} item {i}";
            Assert.True(entry["index"]!.GetValue<int>() == item.Index, $"{label} index");
            Assert.True(entry["kind"]!.GetValue<string>() == item.Kind, $"{label} kind");
            Near(label, "opacity", entry["opacity"], item.Opacity);
            NearPoint(label, "anchor", entry["anchor"], item.Anchor);
            if (item.IsSpotlight)
            {
                NearRect(label, "rect", entry["rect"], item.Rect);
                Assert.True(entry["spotlightShape"]!.GetValue<string>() == item.SpotlightShape.ToString().ToLowerInvariant(), $"{label} spotlightShape");
                Assert.True(entry["spotlightColor"]!.GetValue<string>() == item.SpotlightColor, $"{label} spotlightColor");
                Near(label, "spotlightOpacity", entry["spotlightOpacity"], item.SpotlightOpacity);
                Assert.True(entry["spotlightIncludeBackground"]!.GetValue<bool>() == item.SpotlightIncludeBackground, $"{label} spotlightIncludeBackground");
                continue;
            }
            Assert.True(entry["fill"]!.GetValue<string>() == item.Fill, $"{label} fill");
            Assert.True(entry["textColor"]!.GetValue<string>() == item.TextColor, $"{label} textColor");
            if (item.Kind == StudioAnnotationKinds.Magnify)
            {
                NearRect(label, "rect", entry["rect"], item.Rect);
                Near(label, "zoom", entry["zoom"], item.Lens.Zoom);
                Assert.Equal(entry["glassOptics"]!.GetValue<bool>(), item.Lens.GlassOptics);
                continue;
            }
            if (item.IsArea)
            {
                NearRect(label, "rect", entry["rect"], item.Rect);
                if (item.Kind == StudioAnnotationKinds.Redact)
                {
                    var style = item.RedactStyle switch
                    {
                        StudioRedactStyle.Pixelate => "pixelate",
                        StudioRedactStyle.Solid => "solid",
                        _ => "blur",
                    };
                    Assert.True(entry["redactStyle"]!.GetValue<string>() == style, $"{label} redactStyle");
                    Near(label, "redactAmount", entry["redactAmount"], item.RedactAmount);
                }
                else
                {
                    Near(label, "stroke", entry["stroke"], item.Stroke);
                    Near(label, "radius", entry["radius"], item.Radius);
                    Assert.True(entry["shapeFill"]!.GetValue<string>() == item.ShapeFill, $"{label} shapeFill");
                    Near(label, "shapeFillOpacity", entry["shapeFillOpacity"], item.ShapeFillOpacity);
                    if (item.Kind == StudioAnnotationKinds.Star)
                    {
                        Assert.True(entry["starPoints"]!.GetValue<int>() == item.ShapeOptions.StarPoints, $"{label} starPoints");
                        Near(label, "starInnerRatio", entry["starInnerRatio"], item.ShapeOptions.StarInnerRatio);
                    }
                    else if (item.Kind == StudioAnnotationKinds.Polygon)
                    {
                        Assert.True(entry["polygonSides"]!.GetValue<int>() == item.ShapeOptions.PolygonSides, $"{label} polygonSides");
                    }
                }

                continue;
            }

            if (item.IsPointer)
            {
                Assert.True(entry["pointerStyle"]!.GetValue<string>() == item.PointerStyle.ToString().ToLowerInvariant(), $"{label} pointerStyle");
                Near(label, "side", entry["side"], item.PointerSide);
                Near(label, "stroke", entry["stroke"], item.Stroke);
                Assert.True(entry["shadow"]!.GetValue<bool>() == item.HasShadow, $"{label} shadow");
                Near(label, "fillOpacity", entry["fillOpacity"], item.FillOpacity);
                Near(label, "rotation", entry["rotation"], item.Rotation);
                NearRect(label, "bounds", entry["bounds"], StudioAnnotationGeometry.GetPointerBounds(item.Anchor, item.PointerStyle, item.PointerSide));
                var corners = StudioAnnotationGeometry.GetPointerOutline(item.Anchor, item.PointerStyle, item.PointerSide);
                var expectedCorners = entry["corners"]!.AsArray();
                var expectedTurned = entry["turnedCorners"]!.AsArray();
                Assert.True(expectedCorners.Count == corners.Length && expectedTurned.Count == corners.Length, $"{label} corner count");
                for (var corner = 0; corner < corners.Length; corner++)
                {
                    NearPoint(label, $"corner {corner}", expectedCorners[corner], corners[corner]);
                    NearPoint(label, $"turned corner {corner}", expectedTurned[corner], StudioAnnotationGeometry.Rotate(corners[corner], item.Anchor, item.Rotation));
                }

                continue;
            }

            if (item.IsLine)
            {
                Near(label, "stroke", entry["stroke"], item.Stroke);
                Near(label, "halfWidth", entry["halfWidth"], item.HalfWidth);
                Assert.True(entry["hasShaft"]!.GetValue<bool>() == item.HasShaft, $"{label} hasShaft");
                NearPoint(label, "tail", entry["tail"], item.Tail);
                NearPoint(label, "headBase", entry["headBase"], item.HeadBase);
                Near(label, "fillOpacity", entry["fillOpacity"], item.FillOpacity);
                Near(label, "rotation", entry["rotation"], item.Rotation);
                NearPoint(label, "turned tail", entry["turnedTail"], StudioAnnotationGeometry.Rotate(item.Tail, item.Anchor, item.Rotation));
                continue;
            }

            if (item.IsArrow)
            {
                Near(label, "stroke", entry["stroke"], item.Stroke);
                Near(label, "halfWidth", entry["halfWidth"], item.HalfWidth);
                Assert.True(entry["hasShaft"]!.GetValue<bool>() == item.HasShaft, $"{label} hasShaft");
                NearPoint(label, "tail", entry["tail"], item.Tail);
                NearPoint(label, "headBase", entry["headBase"], item.HeadBase);
                continue;
            }

            Near(label, "font", entry["font"], item.Font);
            if (item.IsEmoji)
            {
                NearRect(label, "textRect", entry["textRect"], StudioAnnotationGeometry.LayoutEmoji(item, textWidth, textHeight, width, height));
                Assert.True(entry["shadow"]!.GetValue<bool>() == item.HasShadow, $"{label} shadow");
                continue;
            }

            Near(label, "maxTextWidth", entry["maxTextWidth"], item.MaxTextWidth);
            Near(label, "radius", entry["radius"], item.Radius);
            Near(label, "fillOpacity", entry["fillOpacity"] ?? JsonValue.Create(1.0), item.FillOpacity);
            var placed = StudioAnnotationGeometry.LayoutBox(item, textWidth, textHeight, width, height);
            NearRect(label, "box", entry["box"], placed.Box);
            NearRect(label, "textRect", entry["textRect"], placed.TextRect);
            var calloutShape = entry["calloutShape"]?.GetValue<string>() ?? "rectangle";
            Assert.True(calloutShape == placed.Shape.ToString().ToLowerInvariant(), $"{label} calloutShape");
            if (placed.Shape != StudioCalloutShape.Rectangle)
            {
                Assert.True(entry["pointer"] is null, $"{label} has no triangle pointer");
                VerifyBubble(label, entry, item, placed);
                continue;
            }

            var pointer = entry["pointer"];
            Assert.True((pointer is not null) == placed.HasPointer, $"{label} pointer");
            if (pointer is not null)
            {
                NearPoint(label, "pointer a", pointer[0], placed.PointerA);
                NearPoint(label, "pointer b", pointer[1], placed.PointerB);
            }
        }
    }

    private static void VerifyBubble(string label, JsonObject entry, StudioResolvedAnnotation item, StudioAnnotationBox placed)
    {
        var contours = StudioAnnotationGeometry.GetCalloutContours(item, placed);
        var tailBase = entry["tailBase"]?.AsArray();
        var dots = entry["dots"]?.AsArray();
        if (placed.Shape == StudioCalloutShape.Oval)
        {
            Assert.True(dots is null, $"{label} an oval has no dots");
            Assert.True((tailBase is not null) == placed.HasPointer, $"{label} tailBase");
            if (tailBase is not null)
            {
                var contour = Assert.Single(contours);
                NearPoint(label, "tailBase a", tailBase[0], new StudioPoint(contour.Start.X, contour.Start.Y));
                NearPoint(label, "tailBase b", tailBase[1], new StudioPoint(contour.Segments[1].End.X, contour.Segments[1].End.Y));
            }

            return;
        }

        Assert.True(tailBase is null, $"{label} a thought bubble has no tail");
        Assert.True((dots is not null) == placed.HasPointer, $"{label} dots");
        Assert.Equal(placed.HasPointer ? 4 : 1, contours.Count);
        for (var i = 0; dots is not null && i < dots.Count; i++)
        {
            var arc = contours[i + 1].Segments[0].Arc!.Value;
            NearPoint(label, $"dot {i}", dots[i], new StudioPoint(arc.Center.X, arc.Center.Y));
            Near(label, $"dot {i} r", dots[i]!["r"], arc.RadiusX);
        }
    }

    [Fact]
    public void ACalloutShape_IsWrittenOnlyWhenItIsNotRectangleAndOnlyForACallout_AndAnUnknownOneReadsAsRectangle()
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", """
            { "annotations": [
              { "id": "oval", "kind": "callout", "end": 2, "calloutShape": "oval" },
              { "id": "thought", "kind": "callout", "end": 2, "calloutShape": "thought" },
              { "id": "plain", "kind": "callout", "end": 2, "calloutShape": "rectangle" },
              { "id": "none", "kind": "callout", "end": 2 },
              { "id": "unknown", "kind": "callout", "end": 2, "calloutShape": "hexagon" },
              { "id": "number", "kind": "callout", "end": 2, "calloutShape": 3 },
              { "id": "text", "kind": "text", "end": 2, "calloutShape": "oval" }
            ] }
            """));

        var annotations = project.Overlays.Annotations;
        Assert.Equal(
            new[] { StudioCalloutShape.Oval, StudioCalloutShape.Thought, StudioCalloutShape.Rectangle, StudioCalloutShape.Rectangle, StudioCalloutShape.Rectangle, StudioCalloutShape.Rectangle, StudioCalloutShape.Rectangle },
            annotations.Select(a => a.CalloutShape).ToArray());

        var written = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["overlays"]!["annotations"]!.AsArray();
        Assert.Equal(
            new string?[] { "oval", "thought", null, null, null, null, null },
            written.Select(n => (string?)n!["calloutShape"]).ToArray());
    }

    [Fact]
    public void RoundTrip_KeepsEveryPropertyAndAKindFromALaterVersion()
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", """
            { "annotations": [
              { "id": "a", "kind": "callout", "attach": "frame", "start": 1.5, "end": 3.25, "x": 0.1, "y": 0.2, "offsetX": 0.3, "offsetY": -0.4, "text": "Line one\nLine two", "style": "dark", "size": "large", "later": { "keep": true } },
              { "id": "b", "kind": "highlight", "start": 1, "end": 2, "strength": 3 }
            ] }
            """));

        var written = StudioProjectJson.WriteProject(project);
        var again = StudioProjectJson.ReadProject(written);
        var first = again.Overlays.Annotations[0];
        Assert.Equal(("a", StudioAnnotationKinds.Callout, StudioAnnotationAttach.Frame), (first.Id, first.Kind, first.Attach));
        Assert.Equal((1.5, 3.25, 0.1, 0.2, 0.3, -0.4), (first.Start, first.End, first.X, first.Y, first.OffsetX, first.OffsetY));
        Assert.Equal(("Line one\nLine two", StudioAnnotationStyle.Dark, StudioAnnotationSize.Large), (first.Text, first.Style, first.Size));

        var node = JsonNode.Parse(written)!["overlays"]!["annotations"]!;
        Assert.True(node[0]!["later"]!["keep"]!.GetValue<bool>());
        Assert.Equal("highlight", node[1]!["kind"]!.GetValue<string>());
        Assert.Equal(3, node[1]!["strength"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("{ }")]
    [InlineData("""{ "annotations": null }""")]
    [InlineData("""{ "annotations": [] }""")]
    [InlineData("""{ "annotations": [ null ] }""")]
    public void AProjectWithoutAnnotations_ReadsAnEmptyList(string overlays)
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", overlays));

        Assert.Empty(project.Overlays.Annotations);
    }

    [Fact]
    public void MissingAndNullProperties_TakeTheDefaults()
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", """
            { "annotations": [ { }, { "id": null, "kind": null, "attach": null, "x": null, "offsetX": null, "offsetY": null, "text": null, "style": null, "size": null } ] }
            """));

        foreach (var annotation in project.Overlays.Annotations)
        {
            Assert.Equal((string.Empty, StudioAnnotationKinds.Arrow, StudioAnnotationAttach.Screen), (annotation.Id, annotation.Kind, annotation.Attach));
            Assert.Equal((0, 0, 0.5, 0.5, -0.12, 0.12), (annotation.Start, annotation.End, annotation.X, annotation.Y, annotation.OffsetX, annotation.OffsetY));
            Assert.Equal((string.Empty, StudioAnnotationStyle.Red, StudioAnnotationSize.Medium), (annotation.Text, annotation.Style, annotation.Size));
        }
    }

    [Fact]
    public void EditableState_SeesAChangedAnnotationAndEqualContentInAnotherArray()
    {
        StudioProject With(string text) => new()
        {
            Id = "p",
            Overlays = new StudioOverlays { Annotations = [new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Text = text, End = 1 }] },
        };

        var state = StudioEditableState.From(With("One"));

        Assert.True(state.ContentEquals(StudioEditableState.From(With("One"))));
        Assert.False(state.ContentEquals(StudioEditableState.From(With("Two"))));
    }

    [Fact]
    public void ChangesBetween_IsAboutTheFramesAfterTheFirst()
    {
        StudioAnnotation[] annotations = [new StudioAnnotation { Start = 2, End = 4 }];

        Assert.False(StudioAnnotationGeometry.ChangesBetween(annotations, 0, 1.9));
        Assert.True(StudioAnnotationGeometry.ChangesBetween(annotations, 1.9, 2));
        Assert.False(StudioAnnotationGeometry.ChangesBetween(annotations, 2, 3));
        Assert.True(StudioAnnotationGeometry.ChangesBetween(annotations, 3, 4));
        Assert.False(StudioAnnotationGeometry.ChangesBetween(annotations, 4, 5));
        Assert.True(StudioAnnotationGeometry.ChangesBetween(annotations, 1, 5));
        Assert.False(StudioAnnotationGeometry.ChangesBetween(null, 0, 5));
    }

    [Fact]
    public void ATextBoxsFillOpacity_IsWrittenOnlyWhenSet_AndOnlyTextUsesIt()
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", """
            { "annotations": [
              { "id": "t", "kind": "text", "start": 0, "end": 2, "text": "Hi", "fillOpacity": 0.25 },
              { "id": "c", "kind": "callout", "start": 0, "end": 2, "text": "Hi", "fillOpacity": 0.25 },
              { "id": "p", "kind": "text", "start": 0, "end": 2, "text": "Hi" }
            ] }
            """));

        var written = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["overlays"]!["annotations"]!;
        Assert.Equal(0.25, written[0]!["fillOpacity"]!.GetValue<double>());
        Assert.Equal(0.25, written[1]!["fillOpacity"]!.GetValue<double>());
        Assert.Null(written[2]!.AsObject()["fillOpacity"]);
        var annotations = project.Overlays.Annotations;
        Assert.Equal((0.25, 1.0, 1.0), (annotations[0].ResolvedFillOpacity, annotations[1].ResolvedFillOpacity, annotations[2].ResolvedFillOpacity));

        var frame = StudioLayoutResolver.Resolve(project, 1, 1920, 1080);
        Assert.True(StudioAnnotationGeometry.TryResolve(annotations[1], 1, frame, 1, 1920, 1080, out var callout));
        Assert.Equal(1, callout.FillOpacity);

        var model = new StudioEditorModel(project);
        model.SetAnnotationFillOpacity(2, 1.5);
        model.SetAnnotationFillOpacity(1, 0.5);
        model.SetAnnotationFillOpacity(0, double.NaN);
        Assert.Equal((0.25, 0.25, 1.0), (model.Project.Overlays.Annotations[0].FillOpacity, model.Project.Overlays.Annotations[1].FillOpacity, model.Project.Overlays.Annotations[2].FillOpacity));
    }

    [Fact]
    public void Areas_RoundTripTheirProperties_AndReadUnknownRedactionsAsTheDefault()
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", """
            { "annotations": [
              { "id": "r", "kind": "rectangle", "start": 0, "end": 2, "width": 0.3, "height": 0.25, "cornerRadius": 0.04, "shapeFill": "#00ff00", "shapeFillOpacity": 0.6 },
              { "id": "d", "kind": "redact", "start": 0, "end": 2, "redactStyle": "pixelate", "redactLevel": "heavy" },
              { "id": "u", "kind": "redact", "start": 0, "end": 2, "redactStyle": "swirl", "redactLevel": "max" },
              { "id": "e", "kind": "ellipse", "start": 0, "end": 2 }
            ] }
            """));

        var again = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project)).Overlays.Annotations;
        Assert.Equal((0.3, 0.25, 0.04, "#00ff00", 0.6), (again[0].Width, again[0].Height, again[0].CornerRadius, again[0].ShapeFill, again[0].ShapeFillOpacity));
        Assert.Equal((StudioRedactStyle.Pixelate, StudioRedactLevel.Heavy), (again[1].RedactStyle, again[1].RedactLevel));
        Assert.Equal((StudioRedactStyle.Blur, StudioRedactLevel.Medium), (again[2].RedactStyle, again[2].RedactLevel));
        Assert.Equal((0.2, 0.15, 0.0, "", 0.35), (again[3].Width, again[3].Height, again[3].CornerRadius, again[3].ShapeFill, again[3].ShapeFillOpacity));
    }

    [Fact]
    public void AnAgentPatch_OfAreas_IsReadWrittenAndReadAgain()
    {
        // studio.project.edit puts the patch over the project's JSON, reads it as a project, and saves it.
        var node = JsonNode.Parse(StudioProjectJson.WriteProject(StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", "{}"))))!.AsObject();
        node["overlays"] = JsonNode.Parse("""
            { "annotations": [
              { "id": "box", "kind": "rectangle", "attach": "screen", "start": 1, "end": 4, "x": 0.4, "y": 0.6, "width": 0.25, "height": 0.1,
                "style": "blue", "cornerRadius": 0.03, "shapeFill": "#FFCC00", "shapeFillOpacity": 0.5, "future": { "kept": true } },
              { "id": "hide", "kind": "redact", "start": 0, "end": 2, "x": 0.5, "y": 0.5, "width": 0.3, "height": 0.2, "redactStyle": "solid", "redactLevel": "light" }
            ] }
            """);

        var saved = StudioProjectJson.WriteProject(StudioProjectJson.ReadProject(node.ToJsonString()));
        var annotations = StudioProjectJson.ReadProject(saved).Overlays.Annotations;

        Assert.Equal((StudioAnnotationKinds.Rectangle, StudioAnnotationAttach.Screen, 0.25, 0.1, 0.03, "#FFCC00", 0.5),
            (annotations[0].Kind, annotations[0].Attach, annotations[0].Width, annotations[0].Height, annotations[0].CornerRadius, annotations[0].ShapeFill, annotations[0].ShapeFillOpacity));
        Assert.Equal((StudioAnnotationKinds.Redact, 0.3, 0.2, StudioRedactStyle.Solid, StudioRedactLevel.Light),
            (annotations[1].Kind, annotations[1].Width, annotations[1].Height, annotations[1].RedactStyle, annotations[1].RedactLevel));
        Assert.True(JsonNode.Parse(saved)!["overlays"]!["annotations"]![0]!["future"]!["kept"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("""{"kind":"magnify","zoom":5.1}""")]
    [InlineData("""{"kind":"magnify","diameter":0.01}""")]
    [InlineData("""{"kind":"magnify","glassOptics":1}""")]
    [InlineData("""{"kind":"emoji","zoom":2}""")]
    [InlineData("""{"kind":"polygon","starPoints":6}""")]
    [InlineData("""{"kind":"rectangle","starInnerRatio":0.5}""")]
    [InlineData("""{"kind":"star","polygonSides":7}""")]
    [InlineData("""{"kind":"star","starPoints":"five"}""")]
    [InlineData("""{"kind":"callout","fillOpacity":0.5}""")]
    [InlineData("""{"kind":"text","fillOpacity":"half"}""")]
    [InlineData("""{"kind":"arrow","fillOpacity":0.5}""")]
    [InlineData("""{"kind":"arrow","arrowBend":-2}""")]
    [InlineData("""{"kind":"arrow","pointerStyle":"hand"}""")]
    [InlineData("""{"kind":"line","pointerStyle":"arrow"}""")]
    [InlineData("""{"kind":"pointer","pointerStyle":"cross"}""")]
    [InlineData("""{"kind":"pointer","pointerStyle":2}""")]
    [InlineData("""{"kind":"pointer","fillOpacity":"half"}""")]
    [InlineData("""{"kind":"line","zoom":2}""")]
    [InlineData("""{"kind":"pointer","starPoints":6}""")]
    [InlineData("""{"kind":"callout","calloutShape":"hexagon"}""")]
    [InlineData("""{"kind":"callout","calloutShape":2}""")]
    [InlineData("""{"kind":"spotlight","spotlightShape":"triangle"}""")]
    [InlineData("""{"kind":"spotlight","spotlightColor":"red"}""")]
    [InlineData("""{"kind":"spotlight","spotlightOpacity":1.5}""")]
    [InlineData("""{"kind":"spotlight","spotlightIncludeBackground":"no"}""")]
    [InlineData("""{"kind":"arrow","spotlightOpacity":0.4}""")]
    public void AgentRejectsInvalidLensValues(string json)
    {
        var patch = new JsonObject { ["overlays"] = new JsonObject { ["annotations"] = new JsonArray(JsonNode.Parse(json)) } };
        var error = Assert.Throws<AutomationException>(() => AutomationStudioTimeline.ValidateAnnotationLenses(patch));
        Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
    }

    [Theory]
    [InlineData("""{"kind":"star","starPoints":20,"starInnerRatio":0.05}""")]
    [InlineData("""{"kind":"polygon","polygonSides":3}""")]
    [InlineData("""{"kind":"heart"}""")]
    [InlineData("""{"kind":"hexagram","starPoints":6}""")]
    [InlineData("""{"kind":"text","fillOpacity":2}""")]
    [InlineData("""{"kind":"pointer","pointerStyle":"hand","fillOpacity":0.5,"shadow":true}""")]
    [InlineData("""{"kind":"pointer","pointerStyle":"text"}""")]
    [InlineData("""{"kind":"line","fillOpacity":-1,"offsetX":0.3}""")]
    [InlineData("""{"kind":"highlight","pointerStyle":"cross"}""")]
    [InlineData("""{"kind":"callout","calloutShape":"thought"}""")]
    [InlineData("""{"kind":"text","calloutShape":"oval"}""")]
    public void AgentShapeOptions_OutOfRangeAreKeptToBeClamped(string json)
    {
        var patch = new JsonObject { ["overlays"] = new JsonObject { ["annotations"] = new JsonArray(JsonNode.Parse(json)) } };
        AutomationStudioTimeline.ValidateAnnotationLenses(patch);
    }

    [Theory]
    [InlineData("""{"kind":"arrow","fadeIn":0,"fadeOut":3}""")]
    [InlineData("""{"kind":"magnify","fadeIn":0.5}""")]
    [InlineData("""{"kind":"redact","fadeIn":1,"fadeOut":2}""")]
    public void AgentFades_FromZeroToThreeAreAccepted_OnARedactionToo(string json)
    {
        var patch = new JsonObject { ["overlays"] = new JsonObject { ["annotations"] = new JsonArray(JsonNode.Parse(json)) } };
        AutomationStudioTimeline.ValidateAnnotationLenses(patch);
    }

    [Theory]
    [InlineData("""{"kind":"arrow","fadeIn":3.5}""", "fadeIn")]
    [InlineData("""{"kind":"text","fadeOut":-0.1}""", "fadeOut")]
    [InlineData("""{"kind":"callout","fadeIn":"slow"}""", "fadeIn")]
    [InlineData("""{"kind":"redact","fadeOut":4}""", "fadeOut")]
    public void AgentFades_OutOfRangeOrNotANumber_AreRejectedByName(string json, string field)
    {
        var patch = new JsonObject { ["overlays"] = new JsonObject { ["annotations"] = new JsonArray(JsonNode.Parse(json)) } };
        var error = Assert.Throws<AutomationException>(() => AutomationStudioTimeline.ValidateAnnotationLenses(patch));
        Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
        Assert.Contains(field, error.Message);
    }

    [Fact]
    public void Fades_AreWrittenOnlyAboveZero_AndANonNumberReadsAsNone()
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", """
            { "annotations": [
              { "id": "a", "kind": "arrow", "start": 0, "end": 4, "fadeIn": 0.5, "fadeOut": 1.25 },
              { "id": "b", "kind": "text", "start": 0, "end": 4, "text": "Hi", "fadeIn": 0, "fadeOut": "slow" },
              { "id": "c", "kind": "callout", "start": 0, "end": 4, "text": "Hi", "fadeIn": -2, "fadeOut": null }
            ] }
            """));

        var annotations = project.Overlays.Annotations;
        Assert.Equal((0.5, 1.25), (annotations[0].FadeIn, annotations[0].FadeOut));
        Assert.Equal((0d, 0d, 0d, 0d), (annotations[1].FadeIn, annotations[1].FadeOut, annotations[2].FadeIn, annotations[2].FadeOut));
        var written = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["overlays"]!["annotations"]!;
        Assert.Equal((0.5, 1.25), (written[0]!["fadeIn"]!.GetValue<double>(), written[0]!["fadeOut"]!.GetValue<double>()));
        foreach (var plain in new[] { written[1]!.AsObject(), written[2]!.AsObject() })
        {
            Assert.False(plain.ContainsKey("fadeIn"));
            Assert.False(plain.ContainsKey("fadeOut"));
        }
    }

    [Fact]
    public void AFade_EasesTheOpacity_ButNeverARedactionOrAnAnnotationWithNoLength()
    {
        var arrow = new StudioAnnotation { Kind = StudioAnnotationKinds.Arrow, Start = 2, End = 6, FadeIn = 1, FadeOut = double.NaN };

        Assert.Equal(0, StudioAnnotationFade.Factor(arrow, 2), 6);
        Assert.Equal(0.5, StudioAnnotationFade.Factor(arrow, 2.5), 6);
        Assert.Equal(1, StudioAnnotationFade.Factor(arrow, 5.99), 6);
        Assert.Equal(1, StudioAnnotationFade.Factor(arrow with { Kind = StudioAnnotationKinds.Redact }, 2), 6);
        Assert.Equal(1, StudioAnnotationFade.Factor(arrow with { End = 2 }, 2), 6);
        Assert.Equal((2d, 2d), StudioAnnotationFade.Lengths(arrow with { FadeIn = 3, FadeOut = 3 }));
        Assert.False(StudioAnnotationFade.HasFade(arrow with { FadeIn = 0 }));
        Assert.Equal("0.5 s", StudioAnnotationFade.Text(0.5));
    }

    [Fact]
    public void AnAgentPatch_OfAnEmoji_IsReadWrittenAndReadAgain()
    {
        var node = JsonNode.Parse(StudioProjectJson.WriteProject(StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", "{}"))))!.AsObject();
        node["overlays"] = JsonNode.Parse("""
            { "annotations": [
              { "id": "wow", "kind": "emoji", "attach": "screen", "start": 1, "end": 4, "x": 0.4, "y": 0.6, "text": "🚀", "size": "large", "scale": 1.5, "shadow": true, "future": { "kept": true } },
              { "id": "meh", "kind": "emoji", "start": 0, "end": 2, "text": "👍", "shadow": "yes" },
              { "id": "none", "kind": "emoji", "start": 0, "end": 2, "text": "👍" }
            ] }
            """);

        var saved = StudioProjectJson.WriteProject(StudioProjectJson.ReadProject(node.ToJsonString()));
        var annotations = StudioProjectJson.ReadProject(saved).Overlays.Annotations;

        Assert.Equal((StudioAnnotationKinds.Emoji, StudioAnnotationAttach.Screen, "🚀", StudioAnnotationSize.Large, 1.5, true),
            (annotations[0].Kind, annotations[0].Attach, annotations[0].Text, annotations[0].Size, annotations[0].Scale, annotations[0].Shadow));
        Assert.False(annotations[1].Shadow);
        Assert.False(annotations[2].Shadow);
        Assert.True(JsonNode.Parse(saved)!["overlays"]!["annotations"]![0]!["future"]!["kept"]!.GetValue<bool>());
        Assert.True(JsonNode.Parse(saved)!["overlays"]!["annotations"]![0]!["shadow"]!.GetValue<bool>());
    }

    [Fact]
    public void AnArea_MovesByItsMiddle_AndResizesByACornerWhileTheOppositeOneStays()
    {
        var area = new StudioAnnotation { Kind = StudioAnnotationKinds.Rectangle, Attach = StudioAnnotationAttach.Frame, End = 5, X = 0.25, Y = 0.25, Width = 0.2, Height = 0.2 };
        var frame = default(StudioResolvedFrame);

        var moved = StudioAnnotationGeometry.GetAreaMoved(area, StudioAnnotationPart.Box, 100, 50, frame, 1000, 500)!.Value;
        Assert.Equal((0.35, 0.35, 0.2, 0.2), (moved.X, moved.Y, moved.Width!.Value, moved.Height!.Value), new TupleComparer());

        // The bottom right corner goes 100 pixels right; the top left corner (150, 75) stays.
        var resized = StudioAnnotationGeometry.GetAreaMoved(area, StudioAnnotationPart.BottomRight, 100, 0, frame, 1000, 500)!.Value;
        Assert.Equal((0.3, 0.25, 0.3, 0.2), (resized.X, resized.Y, resized.Width!.Value, resized.Height!.Value), new TupleComparer());

        // Dragged past the opposite corner, it keeps a size that can be taken hold of again.
        var smallest = StudioAnnotationGeometry.GetAreaMoved(area, StudioAnnotationPart.TopLeft, 900, 900, frame, 1000, 500)!.Value;
        Assert.True(smallest.Width > 0 && smallest.Height > 0);
        Assert.Equal(0.35, smallest.X + (smallest.Width!.Value / 2), 6);
    }

    [Fact]
    public void ShiftOnAShapesCorner_KeepsItsSidesEqualInThePicture_WhileTheOppositeCornerStays()
    {
        // 200 by 100 pixels on a 1000 by 500 canvas, its top left corner at (150, 75).
        var star = new StudioAnnotation { Kind = StudioAnnotationKinds.Star, Attach = StudioAnnotationAttach.Frame, End = 5, X = 0.25, Y = 0.25, Width = 0.2, Height = 0.2 };
        var frame = default(StudioResolvedFrame);

        // The pointer goes 100 pixels right, so the corner goes to (450, 375): 300 pixels a side.
        var even = StudioAnnotationGeometry.GetAreaMoved(star, StudioAnnotationPart.BottomRight, 100, 0, frame, 1000, 500, keepsSidesEqual: true)!.Value;
        Assert.Equal((0.3, 0.45, 0.3, 0.6), (even.X, even.Y, even.Width!.Value, even.Height!.Value), new TupleComparer());

        // Without Shift the corner settles on the middle of the canvas; with it, the sides stay equal.
        Assert.True(StudioAnnotationGeometry.GetAreaMoved(star, StudioAnnotationPart.BottomRight, 148, 0, frame, 1000, 500)!.Value.IsOnVerticalCenter);
        var near = StudioAnnotationGeometry.GetAreaMoved(star, StudioAnnotationPart.BottomRight, 148, 0, frame, 1000, 500, keepsSidesEqual: true)!.Value;
        Assert.False(near.IsOnVerticalCenter || near.IsOnHorizontalCenter);
        Assert.Equal(near.Width!.Value * 1000, near.Height!.Value * 500, 6);

        // Past the corner that stays, it keeps the smallest square that can be taken hold of again.
        var smallest = StudioAnnotationGeometry.GetAreaMoved(star, StudioAnnotationPart.TopLeft, 900, 900, frame, 1000, 500, keepsSidesEqual: true)!.Value;
        Assert.Equal(smallest.Width!.Value * 1000, smallest.Height!.Value * 500, 6);
        Assert.Equal(0.35, smallest.X + (smallest.Width.Value / 2), 6);
        Assert.Equal(0.35, smallest.Y + (smallest.Height.Value / 2), 6);

        // Far out, it stops where the height would go past the whole canvas.
        var largest = StudioAnnotationGeometry.GetAreaMoved(star, StudioAnnotationPart.BottomRight, 2000, 0, frame, 1000, 500, keepsSidesEqual: true)!.Value;
        Assert.Equal(0.5, largest.Width!.Value, 6);
        Assert.Equal(1.0, largest.Height!.Value, 6);

        // A spotlight's opening becomes a square or a circle the same way.
        var spotlight = StudioAnnotationGeometry.GetAreaMoved(star with { Kind = StudioAnnotationKinds.Spotlight },
            StudioAnnotationPart.BottomRight, 100, 0, frame, 1000, 500, keepsSidesEqual: true)!.Value;
        Assert.Equal((0.3, 0.45, 0.3, 0.6), (spotlight.X, spotlight.Y, spotlight.Width!.Value, spotlight.Height!.Value), new TupleComparer());
    }

    [Fact]
    public void ShiftLeavesARedactionAndAMoveOfTheWholeShapeAsTheyWere()
    {
        var area = new StudioAnnotation { Kind = StudioAnnotationKinds.Redact, Attach = StudioAnnotationAttach.Frame, End = 5, X = 0.25, Y = 0.25, Width = 0.2, Height = 0.2 };
        var redaction = StudioAnnotationGeometry.GetAreaMoved(area, StudioAnnotationPart.BottomRight, 100, 0, default, 1000, 500, keepsSidesEqual: true)!.Value;
        Assert.Equal((0.3, 0.25, 0.3, 0.2), (redaction.X, redaction.Y, redaction.Width!.Value, redaction.Height!.Value), new TupleComparer());

        var shape = area with { Kind = StudioAnnotationKinds.Rectangle };
        var moved = StudioAnnotationGeometry.GetAreaMoved(shape, StudioAnnotationPart.Box, 100, 50, default, 1000, 500, keepsSidesEqual: true)!.Value;
        Assert.Equal((0.35, 0.35, 0.2, 0.2), (moved.X, moved.Y, moved.Width!.Value, moved.Height!.Value), new TupleComparer());
    }

    [Fact]
    public void ShiftOnARotatedShapesCorner_KeepsItsSidesEqual_AndTheOppositeCornerWhereItWas()
    {
        var start = new StudioAnnotation { Kind = StudioAnnotationKinds.Ellipse, Attach = StudioAnnotationAttach.Frame, End = 5, Width = 0.2, Height = 0.2, Rotation = 90 };
        var move = StudioAnnotationGeometry.GetAreaMoved(start, StudioAnnotationPart.BottomRight, 0, 100, default, 1000, 500, keepsSidesEqual: true)!.Value;
        Assert.Equal(300, move.Width!.Value * 1000, 6);
        Assert.Equal(300, move.Height!.Value * 500, 6);
        var fixedCorner = StudioAnnotationGeometry.Rotate(new(400, 200), new(500, 250), 90);
        var center = new StudioPoint(move.X * 1000, move.Y * 500);
        var after = StudioAnnotationGeometry.Rotate(new(center.X - move.Width.Value * 500, center.Y - move.Height.Value * 250), center, 90);
        Assert.Equal(fixedCorner.X, after.X, 6);
        Assert.Equal(fixedCorner.Y, after.Y, 6);
    }

    [Fact]
    public void ShiftOnAScreenShapesCorner_StopsWhereTheRecordingCanStillHoldEqualSides()
    {
        // The frame shows the top left quarter of the recording, so a share of it is 2000 pixels across and 1000 down.
        var frame = new StudioResolvedFrame(0, StudioLayout.Screen,
            new StudioResolvedScreen(new(0, 0, 1000, 500), new(0, 0, 0.5, 0.5), 0, default), null);
        var start = new StudioAnnotation { Kind = StudioAnnotationKinds.Rectangle, Attach = StudioAnnotationAttach.Screen, End = 5, X = 0.25, Y = 0.25, Width = 0.1, Height = 0.1 };
        var move = StudioAnnotationGeometry.GetAreaMoved(start, StudioAnnotationPart.BottomRight, 5000, 0, frame, 1000, 500, keepsSidesEqual: true)!.Value;
        Assert.Equal(1.0, move.Height!.Value, 6);
        Assert.Equal(move.Width!.Value * 2000, move.Height.Value * 1000, 6);
    }

    [Fact]
    public void ImageCornerDrag_KeepsItsPixelAspectRatio()
    {
        var image = new StudioAnnotation
        {
            Kind = StudioAnnotationKinds.Image,
            Attach = StudioAnnotationAttach.Frame,
            End = 5,
            X = 0.5,
            Y = 0.5,
            Width = 0.2,
            Height = 0.2,
        };

        var move = StudioAnnotationGeometry.GetAreaMoved(
            image,
            StudioAnnotationPart.BottomRight,
            100,
            0,
            default,
            1000,
            500,
            imagePixelAspectRatio: 2)!.Value;

        Assert.Equal(2, move.Width!.Value * 1000 / (move.Height!.Value * 500), 6);
    }

    private sealed class TupleComparer : IEqualityComparer<(double, double, double, double)>
    {
        public bool Equals((double, double, double, double) x, (double, double, double, double) y) =>
            Math.Abs(x.Item1 - y.Item1) < Tolerance && Math.Abs(x.Item2 - y.Item2) < Tolerance
            && Math.Abs(x.Item3 - y.Item3) < Tolerance && Math.Abs(x.Item4 - y.Item4) < Tolerance;

        public int GetHashCode((double, double, double, double) obj) => 0;
    }

    private static void Near(string label, string field, JsonNode? expected, double actual) =>
        Assert.True(Math.Abs(expected!.GetValue<double>() - actual) <= Tolerance, $"{label} {field}: {actual}, expected {expected}");

    private static void NearPoint(string label, string field, JsonNode? expected, StudioPoint actual)
    {
        Near(label, field + ".x", expected!["x"], actual.X);
        Near(label, field + ".y", expected["y"], actual.Y);
    }

    private static void NearRect(string label, string field, JsonNode? expected, StudioFrameRect actual)
    {
        Near(label, field + ".x", expected!["x"], actual.X);
        Near(label, field + ".y", expected["y"], actual.Y);
        Near(label, field + ".width", expected["width"], actual.Width);
        Near(label, field + ".height", expected["height"], actual.Height);
    }

    [Fact]
    public void AgentRejectsOverlappingSpotlights_ButAllowsTouchingOnes()
    {
        static JsonObject Patch(params string[] items) => new()
        {
            ["overlays"] = new JsonObject { ["annotations"] = new JsonArray([.. items.Select(item => JsonNode.Parse(item))]) },
        };

        AutomationStudioTimeline.ValidateAnnotationLenses(Patch(
            """{"kind":"spotlight","start":0,"end":5}""", """{"kind":"spotlight","start":5,"end":8}"""));
        var error = Assert.Throws<AutomationException>(() => AutomationStudioTimeline.ValidateAnnotationLenses(Patch(
            """{"kind":"spotlight","start":0,"end":5}""", """{"kind":"spotlight","start":4,"end":8,"spotlightShape":"ellipse"}""")));
        Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
    }

    [Fact]
    public void SpotlightFields_RoundTripAndDefaultsAreNotWritten()
    {
        var project = StudioProjectJson.ReadProject(MinimalProject.Replace("OVERLAYS", """
            { "annotations": [
              { "id": "a", "kind": "spotlight", "start": 0, "end": 4 },
              { "id": "b", "kind": "spotlight", "start": 4, "end": 8, "spotlightShape": "ellipse", "spotlightColor": "#1a2b3c", "spotlightOpacity": 0.25, "spotlightIncludeBackground": false }
            ] }
            """));
        var saved = JsonNode.Parse(StudioProjectJson.WriteProject(project))!["overlays"]!["annotations"]!.AsArray();
        var plain = saved[0]!.AsObject();
        foreach (var key in new[] { "spotlightShape", "spotlightColor", "spotlightOpacity", "spotlightIncludeBackground" })
            Assert.False(plain.ContainsKey(key), key);
        var styled = saved[1]!.AsObject();
        Assert.Equal("ellipse", styled["spotlightShape"]!.GetValue<string>());
        Assert.Equal(0.25, styled["spotlightOpacity"]!.GetValue<double>());
        Assert.False(styled["spotlightIncludeBackground"]!.GetValue<bool>());
        var copy = StudioAnnotationClipboard.Decode(StudioAnnotationClipboard.Encode(new(project.Overlays.Annotations[1], 4))).Annotation;
        Assert.Equal((StudioSpotlightShape.Ellipse, "#1A2B3C", 0.25, false),
            (copy.ResolvedSpotlightShape, copy.ResolvedSpotlightColor, copy.ResolvedSpotlightOpacity, copy.ResolvedSpotlightIncludeBackground));
    }
}
