using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>What the editor model does to annotations. The same on the Mac (<c>StudioAnnotationTests.swift</c>).</summary>
public sealed class StudioEditorModelAnnotationTests
{
    private static StudioEditorModel Model(StudioAnnotation[]? annotations = null, StudioZoom[]? zooms = null) =>
        new(new StudioProject
        {
            Id = "p",
            Sources = new StudioSources { Screen = new StudioScreenSource { Width = 1920, Height = 1080, Duration = 60 } },
            Canvas = new StudioCanvas { Padding = 0 },
            Scenes = [new StudioScene { Layout = StudioLayout.Screen }],
            Zooms = zooms ?? [],
            Overlays = new StudioOverlays { Annotations = annotations ?? [] },
        });

    private static StudioAnnotation[] List(StudioEditorModel model) => model.Project.Overlays.Annotations;

    [Fact]
    public void GradientEditsUndoIndependentlyAndSwitchingToSolidOrPresetClearsOnlyItsPaint()
    {
        var model = Model();
        model.AddAnnotation(StudioAnnotationKinds.Star, 10, null);
        model.SetAnnotationStyle(0, StudioAnnotationStyle.Berry);
        model.SetAnnotationStrokeGradient(0, new("#112233", "#AABBCC", 22.5));
        model.SetAnnotationFillGradient(0, new("#123456", "#00FF00"));
        var painted = List(model)[0];
        model.Undo();
        Assert.Null(List(model)[0].FillGradient);
        Assert.Equal(painted.StrokeGradient, List(model)[0].StrokeGradient);
        model.Redo();
        Assert.Equal(painted, List(model)[0]);
        model.SetAnnotationFill(0, "#112233"); // same RGB as the first stop, different paint
        Assert.Null(List(model)[0].StrokeGradient);
        Assert.Equal(painted.FillGradient, List(model)[0].FillGradient);
        model.Undo();
        model.SetAnnotationStyle(0, StudioAnnotationStyle.Berry);
        Assert.Null(List(model)[0].StrokeGradient);
        Assert.Equal(painted.FillGradient, List(model)[0].FillGradient);
        model.SetAnnotationShapeFill(0, "#123456");
        Assert.Null(List(model)[0].FillGradient);
        model.Undo();
        model.SetAnnotationShapeFilled(0, false);
        Assert.Null(List(model)[0].FillGradient);
    }

    [Fact]
    public void Adding_PutsItOnTop_ForThreeSeconds_WithTheDefaultsOfItsKind()
    {
        var model = Model();

        Assert.Equal(new StudioAnnotationEditResult(true, 0), model.AddAnnotation(StudioAnnotationKinds.Arrow, 10, null));
        Assert.Equal(new StudioAnnotationEditResult(true, 1), model.AddAnnotation(StudioAnnotationKinds.Callout, 10, null));
        Assert.Equal(new StudioAnnotationEditResult(true, 2), model.AddAnnotation(StudioAnnotationKinds.Text, 10, null));

        var (arrow, callout, text) = (List(model)[0], List(model)[1], List(model)[2]);
        Assert.Equal((10, 13), (arrow.Start, arrow.End));
        Assert.Equal((StudioAnnotationAttach.Screen, StudioAnnotationStyle.Red, string.Empty), (arrow.Attach, arrow.Style, arrow.Text));
        Assert.Equal((StudioAnnotationAttach.Screen, StudioAnnotationStyle.Dark, StudioEditorModel.NewAnnotationText), (callout.Attach, callout.Style, callout.Text));
        Assert.Equal((StudioAnnotationAttach.Frame, StudioAnnotationStyle.White, StudioEditorModel.NewAnnotationText), (text.Attach, text.Style, text.Text));
        Assert.Equal(3, List(model).Select(annotation => annotation.Id).Distinct().Count());
        Assert.All(List(model), annotation => Assert.NotEmpty(annotation.Id));
    }

    [Fact]
    public void Adding_Image_RegistersItsMediaUpgradesToV4AndKeepsItsAspectRatio()
    {
        var source = new StudioOverlaySource { Id = "image-source", File = "annotation-image.png", Width = 400, Height = 200 };

        // A single recording is converted to a timeline by the session first.
        var single = Model();
        Assert.False(single.AddAnnotation(StudioAnnotationKinds.Image, 1, null, mediaSource: source).Changed);
        Assert.Null(single.Manifest.OverlaySources);

        var original = StudioTimelineEditing.ToTimelineProject(Model().Project) with { SchemaVersion = 3 };
        var model = new StudioEditorModel(original);
        Assert.False(model.AddAnnotation(StudioAnnotationKinds.Image, 1, null).Changed);
        var result = model.AddAnnotation(StudioAnnotationKinds.Image, 1, null, mediaSource: source);

        Assert.Equal(new StudioAnnotationEditResult(true, 0), result);
        Assert.Equal([source], model.Manifest.OverlaySources ?? []);
        Assert.Equal(StudioOverlaySource.MinimumSchemaVersion, model.Manifest.SchemaVersion);
        var annotation = Assert.Single(List(model));
        Assert.Equal(source.Id, annotation.MediaSourceId);
        Assert.Equal(0.25, annotation.Width, 9);
        Assert.Equal(1920.0 / 1080.0 * 200.0 / 400.0, annotation.Height / annotation.Width, 9);

        // The same id naming another file is not the same image.
        Assert.False(model.AddAnnotation(StudioAnnotationKinds.Image, 1, null,
            mediaSource: source with { File = "other.png" }).Changed);

        // The registry is saved with the annotation, and opacity 1 is the default left unwritten.
        Assert.Null(annotation.MediaOpacity);
        var saved = model.EditableState.ApplyTo(original);
        Assert.Equal([source], saved.OverlaySources ?? []);
        Assert.Equal(4, saved.SchemaVersion);
        Assert.DoesNotContain("mediaOpacity", StudioProjectJson.WriteProject(saved));
        Assert.True(model.SetAnnotationMediaOpacity(0, 0.4).Changed);
        Assert.Equal(0.4, List(model)[0].ResolvedMediaOpacity, 9);
        Assert.Contains("\"mediaOpacity\": 0.4", StudioProjectJson.WriteProject(model.EditableState.ApplyTo(original)));
        Assert.True(model.SetAnnotationMediaOpacity(0, 2).Changed);
        Assert.Null(List(model)[0].MediaOpacity);

        model.Undo();
        model.Undo();
        model.Undo();
        Assert.Empty(List(model));
        Assert.Equal(3, model.Manifest.SchemaVersion);
        Assert.Null(model.Manifest.OverlaySources);
        Assert.True(model.EditableState.ContentEquals(StudioEditableState.From(original)));
        model.Redo();
        Assert.Equal((4, 1), (model.Manifest.SchemaVersion, model.Manifest.OverlaySources?.Length));
    }

    [Fact]
    public void MediaKeepsItsPixelShapeInTheFrameItIsAttachedTo()
    {
        var recording = new StudioProject
        {
            Id = "p",
            Sources = new StudioSources { Screen = new StudioScreenSource { Width = 64, Height = 48, Duration = 60 } },
            Canvas = new StudioCanvas { Padding = 0, Aspect = StudioCanvasAspect.Landscape16X9 },
            Scenes = [new StudioScene { Layout = StudioLayout.Screen }],
        };
        var model = new StudioEditorModel(StudioTimelineEditing.ToTimelineProject(recording) with { SchemaVersion = 3 });
        var canvas = StudioCanvasMath.NaturalSize(model.Project);
        var image = new StudioOverlaySource { Id = "wide", File = "annotation-wide.png", Width = 40, Height = 10 };

        Assert.Equal(10.0 / 40 * canvas.Width / canvas.Height,
            StudioEditorModel.MediaHeightPerWidth(image, StudioAnnotationAttach.Frame, model.Project)!.Value, 9);
        Assert.Equal(10.0 / 40 * 64 / 48,
            StudioEditorModel.MediaHeightPerWidth(image, StudioAnnotationAttach.Screen, model.Project)!.Value, 9);

        // Added over the screen, it is measured against the screen, and stays that shape when moved to the frame.
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Image, 1, null, mediaSource: image).Changed);
        var added = List(model)[0];
        Assert.Equal(StudioAnnotationAttach.Screen, added.Attach);
        Assert.Equal(StudioEditorModel.NewMediaWidth, added.Width, 9);
        Assert.Equal(0.25 * 10.0 / 40 * 64 / 48, added.Height, 9);
        Assert.True(model.SetAnnotationAttach(0, StudioAnnotationAttach.Frame, 1, null).Changed);
        Assert.Equal(model.MediaHeightPerWidth(0)!.Value, List(model)[0].Height / List(model)[0].Width, 9);
        Assert.True(model.SetAnnotationMediaWidth(0, 0.5).Changed);
        Assert.Equal(0.5, List(model)[0].Width, 9);
        Assert.Equal(0.5 * 10.0 / 40 * canvas.Width / canvas.Height, List(model)[0].Height, 9);

        // A tall video made as wide as it can be narrows so that its height fits.
        var tall = new StudioOverlaySource
        {
            Id = "tall", Kind = StudioOverlaySourceKind.Video, File = "annotation-tall.mp4", Width = 32, Height = 64, Duration = 5,
        };
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: tall).Changed);
        var ratio = model.MediaHeightPerWidth(1)!.Value;
        Assert.Equal(64.0 / 32 * 64 / 48, ratio, 9);
        Assert.Equal(ratio, List(model)[1].Height / List(model)[1].Width, 9);
        Assert.False(model.SetAnnotationMediaWidth(1, double.NaN).Changed);
        Assert.True(model.SetAnnotationMediaWidth(1, 1).Changed);
        Assert.Equal(1 / ratio, List(model)[1].Width, 9);
        Assert.Equal(1, List(model)[1].Height, 9);

        // Other kinds have no media shape.
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Rectangle, 1, null).Changed);
        Assert.Null(model.MediaHeightPerWidth(2));
        Assert.False(model.SetAnnotationMediaWidth(2, 0.5).Changed);
    }

    [Fact]
    public void ImageAnnotationsAndTheirRegistryRequireVersion4()
    {
        var source = new StudioOverlaySource { Id = "image-source", File = "annotation-image.png", Width = 400, Height = 200 };
        var model = new StudioEditorModel(StudioTimelineEditing.ToTimelineProject(Model().Project) with { SchemaVersion = 3 });
        model.AddAnnotation(StudioAnnotationKinds.Image, 1, null, mediaSource: source);
        var v4 = model.Manifest;

        // A project read back has extension data of its own, which a record compares by reference.
        var read = Assert.Single(StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(v4)).OverlaySources ?? []);
        Assert.Empty(read.ExtensionData);
        Assert.Equal(source, read with { ExtensionData = source.ExtensionData });
        foreach (var older in new[] { v4 with { SchemaVersion = 3 }, v4 with { SchemaVersion = 3, Timeline = v4.Timeline! with
            {
                Clips = [.. v4.Timeline.Clips.Select(clip => clip with { Overlays = clip.Overlays! with { Annotations = [] } })],
            } } })
        {
            var refused = Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.WriteProject(older));
            Assert.Contains("version 4", refused.Message);
        }
    }

    [Fact]
    public void Adding_NearTheEnd_StaysInsideTheRecording()
    {
        var model = Model();

        model.AddAnnotation(StudioAnnotationKinds.Arrow, 59, null);
        model.AddAnnotation(StudioAnnotationKinds.Arrow, 60, null);

        Assert.Equal((59, 60), (List(model)[0].Start, List(model)[0].End));
        Assert.Equal((60 - StudioEditorModel.MinimumAnnotationDuration, 60), (List(model)[1].Start, List(model)[1].End));
    }

    [Fact]
    public void Adding_GoesInTheMiddleOfWhatIsInView()
    {
        var zoom = new StudioZoom { Start = 5, End = 15, Scale = 2, Focus = new StudioZoomFocus { X = 0.25, Y = 0.25 }, EaseIn = 0, EaseOut = 0 };
        var model = Model(zooms: [zoom]);

        model.AddAnnotation(StudioAnnotationKinds.Arrow, 1, null);
        model.AddAnnotation(StudioAnnotationKinds.Arrow, 10, null);
        model.AddAnnotation(StudioAnnotationKinds.Text, 10, null);

        Assert.Equal((0.5, 0.5), (List(model)[0].X, List(model)[0].Y));
        Assert.Equal((0.25, 0.25), (List(model)[1].X, List(model)[1].Y));

        // Text is fixed to the frame, so the zoom has nothing to do with it.
        Assert.Equal((0.5, 0.5), (List(model)[2].X, List(model)[2].Y));
    }

    [Fact]
    public void LensRimResizesAroundTheFocusAndHistoryAndLayersStayIndependent()
    {
        var model = Model();
        model.AddAnnotation(StudioAnnotationKinds.Magnify, 1, null);
        var first = List(model)[0];
        model.BeginEditingGroup();
        model.SetAnnotationLens(0, zoom: 3, glassOptics: false);
        var drag = StudioAnnotationGeometry.Transform(first, StudioAnnotationPart.LensRim, new(960, 540),
            new(1122, 540), new(1284, 540));
        model.MoveAnnotation(0, drag!.Value);
        model.CommitEditingGroup();
        var resized = List(model)[0];
        Assert.Equal((first.X, first.Y, 0.6), (resized.X, resized.Y, resized.LensDiameter));
        model.Undo();
        Assert.Equal(first, List(model)[0]);
        model.Redo();
        Assert.Equal(resized, List(model)[0]);

        model.AddAnnotation(StudioAnnotationKinds.Arrow, 1, null);
        model.AddAnnotation(StudioAnnotationKinds.Magnify, 1, null);
        Assert.False(model.MoveAnnotationLayer(1, -1).Changed);
        Assert.Equal(2, model.MoveAnnotationLayer(0, 1).Index);
        Assert.Equal(first.Id, List(model)[2].Id);
        Assert.Equal([0, 2, 1], StudioAnnotationGeometry.DrawOrder(List(model)));
    }

    [Fact]
    public void SplitKeepsEachClipsLensEditableAndClipboardRetainsOptics()
    {
        var model = Model();
        model.AddAnnotation(StudioAnnotationKinds.Magnify, 1, null);
        model.SetAnnotationLens(0, zoom: 3.5, diameter: 0.42, glassOptics: false);
        var transfer = model.CopyAnnotation(0);
        Assert.True(model.SplitClip(2));
        model.SetAnnotationLens(0, zoom: 4);
        model.PasteAnnotation(transfer, 5);

        var saved = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(model.Manifest));
        var before = Assert.Single(saved.Timeline!.Clips[0].Overlays!.Annotations);
        var after = saved.Timeline.Clips[1].Overlays!.Annotations;
        Assert.Equal(3.5, before.Lens.Zoom);
        Assert.Equal(4, after[0].Lens.Zoom);
        Assert.NotEqual(before.Id, after[1].Id);
        Assert.Equal((5, 8, 0.42, 3.5, false), (after[1].Start, after[1].End, after[1].LensDiameter, after[1].Lens.Zoom, after[1].Lens.GlassOptics));
    }

    [Fact]
    public void AddingAnArea_FollowsTheScreen_AndLooksTheSameSizeInAZoom()
    {
        var zoom = new StudioZoom { Start = 5, End = 15, Scale = 2, Focus = new StudioZoomFocus { X = 0.25, Y = 0.25 }, EaseIn = 0, EaseOut = 0 };
        var model = Model(zooms: [zoom]);

        model.AddAnnotation(StudioAnnotationKinds.Rectangle, 1, null);
        model.AddAnnotation(StudioAnnotationKinds.Ellipse, 10, null);
        model.AddAnnotation(StudioAnnotationKinds.Redact, 10, null);

        var (rectangle, ellipse, redaction) = (List(model)[0], List(model)[1], List(model)[2]);
        Assert.Equal((StudioAnnotationAttach.Screen, StudioAnnotationStyle.Red, 0.0, string.Empty), (rectangle.Attach, rectangle.Style, rectangle.CornerRadius, rectangle.ShapeFill));
        Assert.Equal(rectangle.Height * 1080, rectangle.Width * 1920, 9);
        Assert.Equal(0.15, rectangle.Height, 9);
        Assert.Equal((10, 13), (ellipse.Start, ellipse.End));

        // The zoom shows half the recording each way, so the area is half as big in it.
        Assert.Equal((0.25, 0.25), (ellipse.X, ellipse.Y));
        Assert.Equal(rectangle.Width / 2, ellipse.Width, 9);
        Assert.Equal(rectangle.Height / 2, ellipse.Height, 9);
        Assert.Equal((0.1, 0.075), (redaction.Width, redaction.Height));
        Assert.Equal((StudioAnnotationAttach.Screen, StudioAnnotationStyle.Dark, StudioRedactStyle.Blur, StudioRedactLevel.Medium), (redaction.Attach, redaction.Style, redaction.RedactStyle, redaction.RedactLevel));
        Assert.Equal(string.Empty, redaction.Text);
    }

    [Fact]
    public void AStarsPointsAndAPolygonsSides_AreClamped_AndOnlyTheirOwn()
    {
        var model = Model([
            new StudioAnnotation { Kind = StudioAnnotationKinds.Star, End = 20 },
            new StudioAnnotation { Kind = StudioAnnotationKinds.Polygon, End = 20 },
        ]);

        Assert.True(model.SetAnnotationShapeOptions(0, 20, 0.05, 7).Changed);
        Assert.Equal((12.0, 0.2, (double?)null), (List(model)[0].StarPoints, List(model)[0].StarInnerRatio, List(model)[0].PolygonSides));
        Assert.True(model.SetAnnotationShapeOptions(1, 6, null, 3).Changed);
        Assert.Equal(((double?)null, 5.0), (List(model)[1].StarPoints, List(model)[1].PolygonSides));
        Assert.False(model.SetAnnotationShapeOptions(1, null, null, 5).Changed);
    }

    [Theory]
    [InlineData(1, StudioAnnotationAttach.Screen)]
    [InlineData(12, StudioAnnotationAttach.Frame)]
    public void NewShapes_HaveEqualPixelSidesOnACroppedScreenAndAPortraitFrame(double time, StudioAnnotationAttach attach)
    {
        var project = Model().Project;
        var model = new StudioEditorModel(project with
        {
            Canvas = project.Canvas with { Aspect = StudioCanvasAspect.Portrait9X16 },
            Screen = project.Screen with { Crop = new StudioRect(0.45, 0, 0.1, 1) },
            Zooms = [new StudioZoom { Start = 0, End = 5, Scale = 2, EaseIn = 0, EaseOut = 0 }],
            Sources = project.Sources with { Camera = new StudioCameraSource { Width = 1280, Height = 720, Duration = 60 } },
            Scenes = [.. project.Scenes, new StudioScene { Start = 10, Layout = StudioLayout.Camera }],
        });
        var canvas = StudioCanvasMath.NaturalSize(model.Project);
        var frame = StudioLayoutResolver.Resolve(model.Project, time, canvas.Width, canvas.Height);
        foreach (var kind in StudioAnnotationKinds.Shapes)
        {
            Assert.True(model.AddAnnotation(kind, time, null).Changed);
            var shape = List(model)[^1];
            Assert.Equal(attach, shape.Attach);
            Assert.True(StudioAnnotationGeometry.TryGetAreaRect(shape, frame, canvas.Width, canvas.Height, out var rect, out _));
            Assert.Equal(rect.Width, rect.Height, 6);
            Assert.True(Math.Min(shape.Width, shape.Height) >= StudioEditorModel.MinimumAreaSize - 1e-9);
        }
    }

    [Fact]
    public void AnAreasSettings_StayInRange_AndEachIsOneUndoStep()
    {
        var model = Model([new StudioAnnotation { Kind = StudioAnnotationKinds.Rectangle, End = 20, Style = StudioAnnotationStyle.Blue }]);

        Assert.True(model.SetAnnotationSize(0, 0, 2).Changed);
        Assert.Equal((StudioEditorModel.MinimumAreaSize, 1.0), (List(model)[0].Width, List(model)[0].Height));
        Assert.True(model.SetAnnotationCornerRadius(0, 3).Changed);
        Assert.Equal(0.5, List(model)[0].CornerRadius);
        Assert.True(model.SetAnnotationShapeFillOpacity(0, -1).Changed);
        Assert.Equal(0, List(model)[0].ShapeFillOpacity);

        // Filling takes the outline's color, until another one is chosen.
        Assert.True(model.SetAnnotationShapeFilled(0, true).Changed);
        Assert.Equal(StudioAnnotationGeometry.GetStyleColors(StudioAnnotationStyle.Blue).Fill, List(model)[0].ShapeFill);
        Assert.True(model.SetAnnotationShapeFill(0, "#00ff00").Changed);
        Assert.False(model.SetAnnotationShapeFilled(0, true).Changed);
        Assert.True(model.SetAnnotationShapeFilled(0, false).Changed);
        Assert.Equal(string.Empty, List(model)[0].ShapeFill);

        Assert.True(model.SetAnnotationRedactStyle(0, StudioRedactStyle.Solid).Changed);
        Assert.True(model.SetAnnotationRedactLevel(0, StudioRedactLevel.Heavy).Changed);
        Assert.False(model.SetAnnotationRedactLevel(0, StudioRedactLevel.Heavy).Changed);

        for (var step = 0; step < 8; step++)
        {
            Assert.True(model.CanUndo);
            model.Undo();
        }

        Assert.Equal((0.2, 0.15, 0.0, string.Empty), (List(model)[0].Width, List(model)[0].Height, List(model)[0].CornerRadius, List(model)[0].ShapeFill));
        Assert.False(model.CanUndo);
    }

    [Fact]
    public void ChangingWhatAnAreaIsFixedTo_KeepsItsPlaceAndSizeInThePicture()
    {
        var zoom = new StudioZoom { Start = 5, End = 15, Scale = 2, Focus = new StudioZoomFocus { X = 0.5, Y = 0.5 }, EaseIn = 0, EaseOut = 0 };
        var model = Model([new StudioAnnotation { Kind = StudioAnnotationKinds.Redact, End = 20, X = 0.5, Y = 0.5, Width = 0.2, Height = 0.1 }], [zoom]);

        model.SetAnnotationAttach(0, StudioAnnotationAttach.Frame, 10, null);
        Assert.Equal(0.5, List(model)[0].X, 9);
        Assert.Equal(0.5, List(model)[0].Y, 9);
        Assert.Equal(0.4, List(model)[0].Width, 9);
        Assert.Equal(0.2, List(model)[0].Height, 9);

        model.SetAnnotationAttach(0, StudioAnnotationAttach.Screen, 10, null);
        Assert.Equal(0.2, List(model)[0].Width, 9);
        Assert.Equal(0.1, List(model)[0].Height, 9);
    }

    [Fact]
    public void Adding_WithNoScreenInTheFrame_FixesItToTheFrame()
    {
        var model = new StudioEditorModel(new StudioProject
        {
            Id = "p",
            Sources = new StudioSources
            {
                Screen = new StudioScreenSource { Width = 1920, Height = 1080, Duration = 60 },
                Camera = new StudioCameraSource { Width = 1280, Height = 720, Duration = 60 },
            },
            Scenes = [new StudioScene { Layout = StudioLayout.Camera }],
        });

        model.AddAnnotation(StudioAnnotationKinds.Arrow, 1, null);

        Assert.Equal(StudioAnnotationAttach.Frame, List(model)[0].Attach);
    }

    [Fact]
    public void Timing_KeepsAnAnnotationInsideTheRecording_AndAtLeastTheShortest()
    {
        var model = Model([new StudioAnnotation { Start = 10, End = 20 }]);

        model.SetAnnotationStart(0, 30);
        Assert.Equal((20 - StudioEditorModel.MinimumAnnotationDuration, 20), (List(model)[0].Start, List(model)[0].End));
        model.SetAnnotationStart(0, -5);
        Assert.Equal((0, 20), (List(model)[0].Start, List(model)[0].End));

        model.SetAnnotationEnd(0, 500);
        Assert.Equal((0, 60), (List(model)[0].Start, List(model)[0].End));
        model.SetAnnotationEnd(0, -5);
        Assert.Equal((0, StudioEditorModel.MinimumAnnotationDuration), (List(model)[0].Start, List(model)[0].End));

        Assert.False(model.SetAnnotationStart(0, double.NaN).Changed);
        Assert.Equal(new StudioAnnotationEditResult(false, null), model.SetAnnotationStart(5, 1));
    }

    [Fact]
    public void Moving_KeepsItsLength_AndStopsAtBothEnds()
    {
        var model = Model([new StudioAnnotation { Start = 10, End = 14 }]);

        model.MoveAnnotation(0, 20);
        Assert.Equal((20, 24), (List(model)[0].Start, List(model)[0].End));
        model.MoveAnnotation(0, 100);
        Assert.Equal((56, 60), (List(model)[0].Start, List(model)[0].End));
        model.MoveAnnotation(0, -3);
        Assert.Equal((0, 4), (List(model)[0].Start, List(model)[0].End));
    }

    [Fact]
    public void AnnotationsMayOverlap_AndAnEditLeavesTheOthersAndTheOrderAlone()
    {
        var model = Model([new StudioAnnotation { Id = "a", Start = 1, End = 9 }, new StudioAnnotation { Id = "b", Start = 2, End = 8 }]);

        Assert.Equal(new StudioAnnotationEditResult(true, 1), model.MoveAnnotation(1, 0));

        Assert.Equal(["a", "b"], List(model).Select(annotation => annotation.Id));
        Assert.Equal((1, 9), (List(model)[0].Start, List(model)[0].End));
    }

    [Fact]
    public void TheLayer_MovesOnePlace_AndNotPastEitherEnd()
    {
        var model = Model([new StudioAnnotation { Id = "a", End = 1 }, new StudioAnnotation { Id = "b", End = 1 }]);

        Assert.Equal(new StudioAnnotationEditResult(true, 1), model.MoveAnnotationLayer(0, 1));
        Assert.Equal(["b", "a"], List(model).Select(annotation => annotation.Id));
        Assert.Equal(new StudioAnnotationEditResult(false, 1), model.MoveAnnotationLayer(1, 1));
        Assert.Equal(new StudioAnnotationEditResult(true, 0), model.MoveAnnotationLayer(1, -1));
        Assert.Equal(new StudioAnnotationEditResult(false, 0), model.MoveAnnotationLayer(0, -1));

        model.Undo();
        Assert.Equal(["b", "a"], List(model).Select(annotation => annotation.Id));
    }

    [Fact]
    public void Typing_IsOneUndoStep_UntilItStops()
    {
        var model = Model([new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Text = "x", End = 1 }]);

        model.SetAnnotationText(0, "a");
        model.SetAnnotationText(0, "ab");
        model.SetAnnotationText(0, "abc");
        model.EndAnnotationTyping();
        model.SetAnnotationText(0, "abcd");

        model.Undo();
        Assert.Equal("abc", List(model)[0].Text);
        model.Undo();
        Assert.Equal("x", List(model)[0].Text);
        Assert.False(model.CanUndo);
        model.Redo();
        Assert.Equal("abc", List(model)[0].Text);
    }

    [Fact]
    public void AnotherEdit_EndsTheTypingToo()
    {
        var model = Model([new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Text = "x", End = 1 }]);

        model.SetAnnotationText(0, "a");
        model.SetAnnotationStyle(0, StudioAnnotationStyle.Blue);
        model.SetAnnotationText(0, "ab");

        model.Undo();
        Assert.Equal(("a", StudioAnnotationStyle.Blue), (List(model)[0].Text, List(model)[0].Style));
    }

    [Fact]
    public void ThePointAndTheOffset_StayInRange()
    {
        var model = Model([new StudioAnnotation { End = 1 }]);

        model.SetAnnotationPoint(0, 2, -1);
        model.SetAnnotationOffset(0, 3, -3);

        Assert.Equal((1, 0, 1, -1), (List(model)[0].X, List(model)[0].Y, List(model)[0].OffsetX, List(model)[0].OffsetY));
    }

    [Fact]
    public void ChangingWhatItIsFixedTo_KeepsItWhereItIsInThePicture()
    {
        var zoom = new StudioZoom { Start = 5, End = 15, Scale = 2, Focus = new StudioZoomFocus { X = 0.5, Y = 0.5 }, EaseIn = 0, EaseOut = 0 };
        var model = Model([new StudioAnnotation { End = 20, X = 0.5, Y = 0.25 }], [zoom]);

        // At 10 s the zoom shows the middle half: a place a quarter of the way down the recording
        // is at the top of the picture.
        model.SetAnnotationAttach(0, StudioAnnotationAttach.Frame, 10, null);
        Assert.Equal((StudioAnnotationAttach.Frame, 0.5, 0), (List(model)[0].Attach, List(model)[0].X, List(model)[0].Y));

        model.SetAnnotationAttach(0, StudioAnnotationAttach.Screen, 10, null);
        Assert.Equal((StudioAnnotationAttach.Screen, 0.5, 0.25), (List(model)[0].Attach, List(model)[0].X, List(model)[0].Y));
    }

    [Fact]
    public void ChangingWhatItIsFixedTo_LeavesThePointOfOneOutOfView()
    {
        var zoom = new StudioZoom { Start = 5, End = 15, Scale = 2, Focus = new StudioZoomFocus { X = 0.5, Y = 0.5 }, EaseIn = 0, EaseOut = 0 };
        var model = Model([new StudioAnnotation { End = 20, X = 0.1, Y = 0.1 }], [zoom]);

        model.SetAnnotationAttach(0, StudioAnnotationAttach.Frame, 10, null);

        Assert.Equal((StudioAnnotationAttach.Frame, 0.1, 0.1), (List(model)[0].Attach, List(model)[0].X, List(model)[0].Y));
    }

    [Fact]
    public void Stepping_GoesByTime_AndThenByPlaceInTheList()
    {
        var model = Model(
        [
            new StudioAnnotation { Start = 20, End = 25 },
            new StudioAnnotation { Start = 5, End = 8 },
            new StudioAnnotation { Start = 5, End = 6 },
        ]);

        Assert.Equal(2, model.GetAnnotationIndexAfter(1, 0));
        Assert.Equal(0, model.GetAnnotationIndexAfter(2, 0));
        Assert.Null(model.GetAnnotationIndexAfter(0, 0));
        Assert.Equal(1, model.GetAnnotationIndexBefore(2, 0));
        Assert.Null(model.GetAnnotationIndexBefore(1, 0));

        // With nothing selected: the one at the playhead, or the nearest in that direction.
        Assert.Equal(1, model.GetAnnotationIndexAfter(null, 0));
        Assert.Equal(1, model.GetAnnotationIndexAfter(null, 7));
        Assert.Equal(0, model.GetAnnotationIndexAfter(null, 10));
        Assert.Null(model.GetAnnotationIndexAfter(null, 30));
        Assert.Equal(0, model.GetAnnotationIndexBefore(null, 30));
        Assert.Equal(2, model.GetAnnotationIndexBefore(null, 10));
        Assert.Null(model.GetAnnotationIndexBefore(null, 1));
    }

    [Fact]
    public void FollowingAnAnnotation_GoesByItsId_OrItsPlaceWithoutOne()
    {
        StudioAnnotation[] before = [new StudioAnnotation { Id = "a" }, new StudioAnnotation { Id = "b" }, new StudioAnnotation()];

        Assert.Equal(0, StudioEditorModel.FindAnnotationFollowing(before, 1, [new StudioAnnotation { Id = "b" }]));
        Assert.Null(StudioEditorModel.FindAnnotationFollowing(before, 1, [new StudioAnnotation { Id = "a" }]));
        Assert.Equal(2, StudioEditorModel.FindAnnotationFollowing(before, 2, [new StudioAnnotation(), new StudioAnnotation(), new StudioAnnotation()]));
        Assert.Null(StudioEditorModel.FindAnnotationFollowing(before, 2, [new StudioAnnotation()]));
        Assert.Null(StudioEditorModel.FindAnnotationFollowing(before, 9, before));
    }

    // Colors and size

    [Fact]
    public void AColorIsSixHexDigits_AndAnythingElseLeavesTheStyle()
    {
        Assert.Equal("#12AB9F", StudioAnnotationGeometry.GetCustomColor("#12ab9F"));
        foreach (var text in new[] { "", "red", "#12345", "#1234567", "#12345678", "#GGGGGG", "12345678", "#\uFF11\uFF12\uFF13\uFF14\uFF15\uFF16" })
        {
            Assert.Null(StudioAnnotationGeometry.GetCustomColor(text));
        }

        var (fill, textColor) = StudioAnnotationGeometry.GetEffectiveColors(new StudioAnnotation { Style = StudioAnnotationStyle.Blue, Fill = "#102030" });
        Assert.Equal("#102030", fill);
        Assert.Equal("#FFFFFF", textColor);
    }

    [Fact]
    public void ChoosingAColor_IsOneUndoStep_UntilSomethingElseIsEdited()
    {
        var editor = Model([new StudioAnnotation { Id = "a", Start = 0, End = 5 }]);
        Assert.True(editor.SetAnnotationFill(0, "#111111").Changed);
        Assert.True(editor.SetAnnotationFill(0, "#222222").Changed);
        Assert.False(editor.SetAnnotationFill(0, "#222222").Changed);
        Assert.False(editor.SetAnnotationFill(0, "nope").Changed);
        Assert.Equal("#222222", editor.Project.Overlays.Annotations[0].Fill);
        editor.Undo();
        Assert.Equal(string.Empty, editor.Project.Overlays.Annotations[0].Fill);

        Assert.True(editor.SetAnnotationFill(0, "#111111").Changed);
        Assert.True(editor.SetAnnotationTextColor(0, "#333333").Changed);
        editor.Undo();
        Assert.Equal(string.Empty, editor.Project.Overlays.Annotations[0].TextColor);
        Assert.Equal("#111111", editor.Project.Overlays.Annotations[0].Fill);
    }

    [Fact]
    public void AColorItAlreadyHas_IsNoEdit_AndDoesNotLeaveItsStyle()
    {
        var editor = Model([new StudioAnnotation { Id = "a", Start = 0, End = 5, Style = StudioAnnotationStyle.Blue }]);
        Assert.False(editor.SetAnnotationFill(0, "#0a84ff").Changed);
        Assert.False(editor.SetAnnotationTextColor(0, "#FFFFFF").Changed);
        Assert.Equal(string.Empty, editor.Project.Overlays.Annotations[0].Fill);
        Assert.Equal(string.Empty, editor.Project.Overlays.Annotations[0].TextColor);
    }

    [Fact]
    public void AChoiceThatHasEnded_IsItsOwnUndoStep()
    {
        var editor = Model([new StudioAnnotation { Id = "a", Start = 0, End = 5 }]);
        editor.SetAnnotationFill(0, "#111111");
        editor.EndAnnotationColorChoice();
        editor.SetAnnotationFill(0, "#222222");
        editor.Undo();
        Assert.Equal("#111111", editor.Project.Overlays.Annotations[0].Fill);
    }

    [Fact]
    public void ChoosingAStyle_TakesBackTheColorsChosenByHand()
    {
        var editor = Model([new StudioAnnotation { Id = "a", Start = 0, End = 5, Fill = "#111111", TextColor = "#222222" }]);
        Assert.True(editor.SetAnnotationStyle(0, StudioAnnotationStyle.Blue).Changed);
        var annotation = editor.Project.Overlays.Annotations[0];
        Assert.Equal(StudioAnnotationStyle.Blue, annotation.Style);
        Assert.Equal(string.Empty, annotation.Fill);
        Assert.Equal(string.Empty, annotation.TextColor);
    }

    [Fact]
    public void TheScale_StaysBetweenItsEnds()
    {
        var editor = Model([new StudioAnnotation { Id = "a", Start = 0, End = 5 }]);
        Assert.True(editor.SetAnnotationScale(0, 9).Changed);
        Assert.Equal(3, editor.Project.Overlays.Annotations[0].Scale);
        Assert.True(editor.SetAnnotationScale(0, 0).Changed);
        Assert.Equal(0.5, editor.Project.Overlays.Annotations[0].Scale);
        Assert.False(editor.SetAnnotationScale(0, double.NaN).Changed);
    }

    // Dragging, on a canvas of 1000 by 500 that the screen fills

    private static StudioResolvedFrame WholeCanvas(double x = 0, double y = 0, double size = 1)
    {
        var frame = StudioLayoutResolver.Resolve(Model([]).Project, null, 0, 1000, 500);
        return frame with
        {
            Screen = frame.Screen!.Value with
            {
                Rect = new StudioFrameRect(0, 0, 1000, 500),
                Source = new StudioFrameRect(x, y, size, size),
            },
        };
    }

    private static StudioAnnotationMove? Moved(StudioAnnotation annotation, StudioAnnotationPart part, double x, double y, StudioResolvedFrame? frame = null) =>
        StudioAnnotationGeometry.GetMoved(annotation, part, x, y, frame ?? WholeCanvas(), 1000, 500);

    private static readonly StudioAnnotation FrameArrow = new() { Attach = StudioAnnotationAttach.Frame, X = 0.2, Y = 0.2, OffsetX = 0.2, OffsetY = 0.2 };

    [Fact]
    public void DraggingAnArrowsTip_LeavesItsTailWhereItIs()
    {
        var move = Moved(FrameArrow, StudioAnnotationPart.Tip, 100, 50)!.Value;
        Assert.Equal(0.3, move.X, 9);
        Assert.Equal(0.3, move.Y, 9);
        Assert.Equal(0, move.OffsetX, 9);
        Assert.Equal(0.1, move.OffsetY, 9);
    }

    [Fact]
    public void DraggingAnArrowsTailOrShaft()
    {
        var tail = Moved(FrameArrow, StudioAnnotationPart.Tail, 50, -25)!.Value;
        Assert.Equal(0.2, tail.X, 9);
        Assert.Equal(0.3, tail.OffsetX, 9);
        Assert.Equal(0.15, tail.OffsetY, 9);
        var body = Moved(FrameArrow, StudioAnnotationPart.Body, 100, 50)!.Value;
        Assert.Equal(0.3, body.X, 9);
        Assert.Equal(0.3, body.Y, 9);
        Assert.Equal(0.2, body.OffsetX, 9);
    }

    [Fact]
    public void DraggingABox_MovesACalloutsBoxAndAWholeText()
    {
        var callout = new StudioAnnotation { Kind = StudioAnnotationKinds.Callout, Attach = StudioAnnotationAttach.Frame, X = 0.2, Y = 0.2, OffsetX = 0.1, OffsetY = 0.1 };
        var box = Moved(callout, StudioAnnotationPart.Box, 50, 25)!.Value;
        Assert.Equal(0.2, box.X, 9);
        Assert.Equal(0.2, box.OffsetX, 9);
        Assert.Equal(0.15, box.OffsetY, 9);
        var text = new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Attach = StudioAnnotationAttach.Frame, X = 0.2, Y = 0.2 };
        var whole = Moved(text, StudioAnnotationPart.Box, 100, 50)!.Value;
        Assert.Equal(0.3, whole.X, 9);
        Assert.Equal(0.3, whole.Y, 9);
        Assert.Equal(-0.12, whole.OffsetX, 9);
    }

    [Fact]
    public void ABoxPushedInsideTheCanvas_MovesFromWhereItIsDrawn()
    {
        var drawn = new StudioPoint(800, 125);
        var text = new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Attach = StudioAnnotationAttach.Frame, X = 1, Y = 0.25 };
        var whole = StudioAnnotationGeometry.GetMoved(text, StudioAnnotationPart.Box, -100, 0, WholeCanvas(), 1000, 500, drawn)!.Value;
        Assert.Equal(0.7, whole.X, 9);

        var callout = new StudioAnnotation { Kind = StudioAnnotationKinds.Callout, Attach = StudioAnnotationAttach.Frame, X = 0.9, Y = 0.25, OffsetX = 0.5, OffsetY = 0 };
        var box = StudioAnnotationGeometry.GetMoved(callout, StudioAnnotationPart.Box, -100, 0, WholeCanvas(), 1000, 500, drawn)!.Value;
        Assert.Equal(0.9, box.X, 9);
        Assert.Equal(-0.4, box.OffsetX, 9);
    }

    [Fact]
    public void ADrag_SettlesOnTheCenterLines_AndSaysSo()
    {
        var text = new StudioAnnotation { Kind = StudioAnnotationKinds.Text, Attach = StudioAnnotationAttach.Frame, X = 0.2, Y = 0.2 };
        var near = Moved(text, StudioAnnotationPart.Box, 298, 148)!.Value;
        Assert.Equal(0.5, near.X, 9);
        Assert.Equal(0.5, near.Y, 9);
        Assert.True(near.IsOnVerticalCenter);
        Assert.True(near.IsOnHorizontalCenter);
        var far = Moved(text, StudioAnnotationPart.Box, 290, 100)!.Value;
        Assert.Equal(0.49, far.X, 9);
        Assert.False(far.IsOnVerticalCenter);
        Assert.False(far.IsOnHorizontalCenter);
    }

    [Theory]
    [InlineData(StudioAnnotationKinds.Text, 90)]
    [InlineData(StudioAnnotationKinds.Text, 180)]
    [InlineData(StudioAnnotationKinds.Emoji, -45)]
    [InlineData(StudioAnnotationKinds.Emoji, 180)]
    public void ATurnedTextOrEmoji_FollowsThePointer(string kind, double rotation)
    {
        var turned = new StudioAnnotation { Kind = kind, Attach = StudioAnnotationAttach.Frame, X = 0.2, Y = 0.2, Rotation = rotation };
        var move = Moved(turned, StudioAnnotationPart.Box, 100, 50)!.Value;
        Assert.Equal(0.3, move.X, 9);
        Assert.Equal(0.3, move.Y, 9);
    }

    [Fact]
    public void ATurnedArrow_KeepsWhatIsDraggedUnderThePointer_AndTheOtherEndWhereItIs()
    {
        // Turned a quarter about its tip at (200, 100), the tail is drawn at (100, 200).
        var arrow = FrameArrow with { Rotation = 90 };
        var tail = Moved(arrow, StudioAnnotationPart.Tail, 50, -25)!.Value;
        Assert.Equal(0.2, tail.X, 9);
        Assert.Equal(new StudioPoint(150, 175), DrawnFarEnd(arrow, tail), PointComparer);

        var tip = Moved(arrow, StudioAnnotationPart.Tip, 100, 50)!.Value;
        Assert.Equal(0.3, tip.X, 9);
        Assert.Equal(0.3, tip.Y, 9);
        Assert.Equal(new StudioPoint(100, 200), DrawnFarEnd(arrow, tip), PointComparer);
    }

    [Fact]
    public void ATurnedCalloutsBox_FollowsThePointer_AndSettlesOnTheCenterLines()
    {
        // Turned half about its point at (200, 100), the box is drawn at (150, 50).
        var callout = new StudioAnnotation { Kind = StudioAnnotationKinds.Callout, Attach = StudioAnnotationAttach.Frame, X = 0.2, Y = 0.2, OffsetX = 0.1, OffsetY = 0.1, Rotation = 180 };
        var box = Moved(callout, StudioAnnotationPart.Box, 50, 25)!.Value;
        Assert.Equal(0.2, box.X, 9);
        Assert.Equal(new StudioPoint(200, 75), DrawnFarEnd(callout, box), PointComparer);

        var centered = Moved(callout, StudioAnnotationPart.Box, 348, 198)!.Value;
        Assert.True(centered.IsOnVerticalCenter);
        Assert.True(centered.IsOnHorizontalCenter);
        Assert.Equal(new StudioPoint(500, 250), DrawnFarEnd(callout, centered), PointComparer);
    }

    /// <summary>Where the far end of <paramref name="annotation"/> is drawn once <paramref name="move"/> is written, on the 1000 by 500 canvas.</summary>
    private static StudioPoint DrawnFarEnd(StudioAnnotation annotation, StudioAnnotationMove move)
    {
        var anchor = new StudioPoint(move.X * 1000, move.Y * 500);
        return StudioAnnotationGeometry.Rotate(new StudioPoint(anchor.X + (move.OffsetX * 500), anchor.Y + (move.OffsetY * 500)), anchor, annotation.Rotation);
    }

    private static readonly IEqualityComparer<StudioPoint> PointComparer = EqualityComparer<StudioPoint>.Create(
        (a, b) => Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6,
        _ => 0);

    [Fact]
    public void AScreenPoint_StaysOnWhatTheFrameShows()
    {
        var frame = WholeCanvas(0.25, 0.25, 0.5);
        var arrow = new StudioAnnotation { X = 0.3, Y = 0.3, OffsetX = 0.1, OffsetY = 0.1 };
        var inside = Moved(arrow, StudioAnnotationPart.Body, 200, 100, frame)!.Value;
        Assert.Equal(0.4, inside.X, 9);
        Assert.Equal(0.4, inside.Y, 9);
        var beyond = Moved(arrow, StudioAnnotationPart.Body, 5000, 5000, frame)!.Value;
        Assert.Equal(0.75, beyond.X, 9);
        Assert.Equal(0.75, beyond.Y, 9);
        Assert.Null(Moved(new StudioAnnotation { X = 0.1, Y = 0.1 }, StudioAnnotationPart.Body, 10, 10, frame));
    }

    [Fact]
    public void AnArrow_DoesNotCollapseUnderADrag()
    {
        var arrow = new StudioAnnotation { Attach = StudioAnnotationAttach.Frame, X = 0.2, Y = 0.2, OffsetX = 0.1, OffsetY = 0 };
        Assert.Null(Moved(arrow, StudioAnnotationPart.Tail, -50, 0));
        Assert.Null(Moved(arrow, StudioAnnotationPart.Tip, 50, 0));
    }

    [Fact]
    public void Moving_WritesEveryNumberAtOnce()
    {
        var editor = Model([new StudioAnnotation { Id = "a", Start = 0, End = 5 }]);
        Assert.True(editor.MoveAnnotation(0, new StudioAnnotationMove(0.1, 0.2, 0.3, 0.4, false, false)).Changed);
        var annotation = editor.Project.Overlays.Annotations[0];
        Assert.Equal([0.1, 0.2, 0.3, 0.4], [annotation.X, annotation.Y, annotation.OffsetX, annotation.OffsetY]);
    }

    [Fact]
    public void Spotlights_NeverShareTime_OnAddRetimePasteOrDuplicate()
    {
        var model = Model([new StudioAnnotation { Kind = StudioAnnotationKinds.Spotlight, Attach = StudioAnnotationAttach.Frame, Start = 10, End = 20 }]);

        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Spotlight, 15, null).RefusedSpotlightOverlap);
        Assert.Single(List(model));
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Spotlight, 20, null).Changed);
        Assert.Equal(StudioAnnotationAttach.Frame, List(model)[1].Attach);

        var second = List(model)[1];
        Assert.True(model.SetAnnotationStart(1, 15).RefusedSpotlightOverlap);
        Assert.True(model.MoveAnnotation(1, 12).RefusedSpotlightOverlap);
        Assert.Equal((second.Start, second.End), (List(model)[1].Start, List(model)[1].End));

        Assert.True(model.DuplicateAnnotation(0).RefusedSpotlightOverlap);
        Assert.True(model.PasteAnnotation(model.CopyAnnotation(0), 12).RefusedSpotlightOverlap);
        Assert.Equal(2, List(model).Length);
        Assert.True(model.AddAnnotation(StudioAnnotationKinds.Arrow, 15, null).Changed);
    }
}
