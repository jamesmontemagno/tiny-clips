using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using Windows.UI;

namespace TinyClips.App.Tests;

/// <summary>
/// The Studio editor's view model with the window's controls bound to it. A control that is
/// bound both ways hands back what it has just been told to show, and none of that may be an
/// edit: not when a project opens, not when something is selected, not in the middle of an
/// Undo. What a control is asked for by the user has to reach the project all the same.
/// </summary>
/// <remarks>
/// The controls are stand-ins (<see cref="StudioBoundControls"/>), bound to the values the markup
/// binds. So these say what the view model does with what a control hands it, and not what a
/// control hands it: that is read from the controls' code and from the framework's.
/// </remarks>
public sealed class StudioViewModelBindingTests : StudioViewModelTestBase
{
    // A crop as an editor stores it: 6% off the left and 3% off the top, 54% wide and 52% high,
    // which is 40% off the right and 45% off the bottom. And a zoom that looks at a point inside
    // it which does not survive being worked into a place in the crop and back: 0.57 comes back
    // as 0.5700000000000001 from this crop, and from the crop with its left edge at 7% as well.
    private const double CropLeft = 0.06;
    private const double CropTop = 0.03;
    private const double CropWidth = 0.54;
    private const double CropHeight = 0.52;
    private const double ZoomX = 0.57;
    private const double ZoomY = 0.45;

    private static readonly TimeSpan LongerThanAutosave = StudioEditorSession.AutosaveDelay * 3;

    private readonly StudioBoundControls _controls = new();

    // ---- The markup

    [Fact]
    public void EveryValueTheMarkupBindsBothWays_IsFound_AndTheViewModelHasIt()
    {
        var bindings = _controls.Bindings;

        // Every markup file of the Studio window and of its controls was read, and not these two only.
        Assert.Contains("StudioInspector.xaml", StudioBoundControls.MarkupFiles);
        Assert.Contains("StudioWindow.xaml", StudioBoundControls.MarkupFiles);
        Assert.Contains("StudioTimeline.xaml", StudioBoundControls.MarkupFiles);
        Assert.Contains("StudioSliderRow.xaml", StudioBoundControls.MarkupFiles);

        // Nothing that says Mode=TwoWay is written in a way the reader of the markup misses, and
        // no file makes a binding two-way without saying so.
        Assert.Equal(StudioBoundControls.CountTwoWayInMarkup(), bindings.Count);
        Assert.Empty(StudioBoundControls.FilesWithADefaultBindMode());

        var names = bindings.Select(binding => binding.Property).ToArray();
        Assert.Contains(nameof(StudioViewModel.ZoomFocusX), names);
        Assert.Contains(nameof(StudioViewModel.ScreenCropLeft), names);
        Assert.Contains(nameof(StudioViewModel.CameraBubbleSize), names);
        Assert.Contains(nameof(StudioViewModel.LayoutIndex), names);
        Assert.Contains(nameof(StudioViewModel.IsMuted), names);
        Assert.Contains(nameof(StudioViewModel.Volume), names);
        Assert.Contains(nameof(StudioViewModel.HasError), names);
        Assert.Equal("ComboBox", _controls.Find(nameof(StudioViewModel.BackgroundStyleIndex)).Control);

        // A slider says in the markup how far it goes, which is what the tests below move it by.
        Assert.All(
            bindings.Where(binding => binding.Control == "StudioSliderRow"),
            binding => Assert.True(binding.Minimum < binding.Maximum, $"{binding} has no range in the markup"));
    }

    [Fact]
    public async Task SpeedSlider_CrossesNormalSpeed_AsOneUndoStep()
    {
        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        viewModel.SelectSpeed(0);
        Pump();
        var original = viewModel.SpeedRate;
        var slider = _controls.Find(nameof(StudioViewModel.SpeedRate));
        Assert.Equal(0.25, slider.Minimum);
        Assert.Equal(8, slider.Maximum);
        viewModel.BeginGesture();
        for (var quarter = 1; quarter <= 32; quarter++)
        {
            var rate = quarter / 4d;
            _controls.Move(slider, rate);
            Pump();
            Assert.Equal(rate, viewModel.SpeedRate, Precision);
            Assert.True(viewModel.HasSelectedSpeed);
            Assert.Equal(StudioEditorText.GetSpeedRateText(rate), viewModel.SpeedRateText);
        }

        viewModel.EndGesture();
        viewModel.Undo();
        Pump();
        Assert.Equal(original, viewModel.SpeedRate);
        Assert.True(viewModel.HasSelectedSpeed);
        Assert.Empty(_controls.OutOfStep());
    }

    [Fact]
    public async Task TrimHandles_KeepTheLastValidEdgeWithoutRefreshingTheWindow()
    {
        var vm = await OpenAsync(CreateProject(project => project with
        {
            Edits = new() { Cuts = [new() { Start = 0.05, End = 3 }] },
        }), _controls);
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.BeginGesture();
        vm.SetTrimEnd(5);
        vm.SetTrimEnd(4);
        vm.SetTrimEnd(2);
        Pump();

        Assert.DoesNotContain(string.Empty, changes);
        Assert.Contains(nameof(vm.TrimEndText), changes);
        Assert.Contains(nameof(vm.KeptSegments), changes);
        Assert.Equal(4, vm.TrimEnd, Precision);
        Assert.Equal("4.0 seconds", vm.TrimEndText);
        Assert.Equal(4, vm.KeptSegments[^1].End, Precision);
        Assert.Null(vm.Project!.Edits.TrimEnd);
        vm.EndGesture();
        Pump();

        Assert.Single(changes, string.IsNullOrEmpty);
        Assert.Equal(4, vm.Playhead, Precision);
        Assert.Equal(4, vm.Project.Edits.TrimEnd);
        vm.Undo();
        Assert.False(vm.CanUndo);
        Assert.Equal(10, vm.TrimEnd, Precision);
    }

    [Fact]
    public async Task ZoomFocusDrag_RefreshesOnlyFocusAndAnnotationGeometry_WithTwoWayControlsInStep()
    {
        var vm = await OpenAsync(CreateProject(project => project with
        {
            Zooms = [new StudioZoom { Start = 1, End = 4, Scale = 2 }],
            Screen = project.Screen with { Crop = new StudioRect(0.1, 0.2, 0.8, 0.6) },
        }), _controls);
        vm.SelectZoom(0);
        Pump();
        var before = vm.Zooms[0];
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.BeginGesture();
        vm.SetZoomFocusOnPad(0.7, 0.8);
        Pump();

        Assert.DoesNotContain(string.Empty, changes);
        Assert.Contains(nameof(vm.ZoomPad), changes);
        Assert.Contains(nameof(vm.AnnotationHandles), changes);
        Assert.Equal(0.7, vm.ZoomFocusX, Precision);
        Assert.Equal(0.8, vm.ZoomFocusY, Precision);
        Assert.Equal(0.66, vm.Zooms[0].Focus.X, Precision);
        Assert.Equal(0.68, vm.Zooms[0].Focus.Y, Precision);
        Assert.Empty(_controls.OutOfStep());

        vm.EndGesture();
        Assert.Contains(string.Empty, changes);
        vm.Undo();
        Pump();
        Assert.Equal(before, vm.Zooms[0]);
        Assert.Empty(_controls.OutOfStep());
        await CloseAsync(vm);
    }

    [Fact]
    public async Task CanvasGestures_UpdateControlsAndHandlesWithoutRefreshingTheWindow()
    {
        var vm = await OpenAsync(CreateProject(StudioTimelineEditing.ToTimelineProject), _controls);
        var before = vm.Project!;
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.BeginGesture();
        vm.CanvasPadding = 0.2;
        vm.GradientDirectionDegrees = 130;
        vm.MoveBubbleTopLeft(25, 45);
        Pump();

        Assert.DoesNotContain(string.Empty, changes);
        Assert.Contains(nameof(vm.CanvasPaddingText), changes);
        Assert.Contains(nameof(vm.GradientDirectionText), changes);
        Assert.Contains(nameof(vm.CameraOffsetXText), changes);
        Assert.Contains(nameof(vm.BubbleRect), changes);
        Assert.Equal(25, vm.BubbleRect!.Value.X, Precision);
        Assert.Equal(45, vm.BubbleRect.Value.Y, Precision);
        Assert.Null(vm.BackgroundPresetId);
        Assert.Empty(_controls.OutOfStep());

        vm.EndGesture();
        Assert.Contains(string.Empty, changes);
        vm.Undo();
        Pump();
        Assert.Equal(before.Canvas, vm.Project!.Canvas);
        Assert.Equal(before.Scenes[0].Bubble, vm.Project.Scenes[0].Bubble);
        Assert.False(vm.CanUndo);
        Assert.Empty(_controls.OutOfStep());
        await CloseAsync(vm);
    }

    [Fact]
    public async Task VoiceCleanupStrengthRefreshesOnlySoundAndUndoesOneDrag()
    {
        var vm = await OpenAsync(CreateEditedProject(), _controls);
        Assert.False(vm.ShowVoiceCleanup);
        Assert.True(vm.ShowComputerCleanup);
        vm.ComputerReduceNoise = true;
        Pump();
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var previewUpdates = Preview.Updates.Count;
        vm.BeginGesture();
        vm.ComputerNoiseStrength = 0.65;
        vm.ComputerNoiseStrength = 0.85;
        Pump();
        Assert.Equal(0.85, vm.ComputerNoiseStrength);
        Assert.Contains(nameof(vm.ComputerNoiseStrengthText), changes);
        Assert.DoesNotContain(string.Empty, changes);
        Assert.Equal(previewUpdates, Preview.Updates.Count);
        vm.EndGesture();
        Assert.Equal(previewUpdates + 1, Preview.Updates.Count);
        Assert.Equal(0.85, Preview.Updates[^1].Audio.Cleanup?.System?.NoiseStrength);
        Assert.Single(changes, name => name == string.Empty);
        vm.Undo();
        Assert.Equal(0.5, vm.ComputerNoiseStrength);
        Assert.True(vm.ComputerReduceNoise);
        vm.Undo();
        Assert.False(vm.ComputerReduceNoise);
        await CloseAsync(vm);
    }

    [Theory]
    [InlineData(17.333333333333332, true)]
    [InlineData(17.333333333333336, true)]
    [InlineData(17.333333333333332 - 1.0 / 48_000, false)]
    public async Task AudioRowsTreatRoundingAsAdjacencyButKeepSampleOverlap(double nextStart, bool adjacent)
    {
        var id = CreateProject(project =>
        {
            var root = StudioTimelineEditing.ToTimelineProject(project with
            {
                Sources = project.Sources with { Screen = project.Sources.Screen with { Duration = 24, FrameRate = 24 } },
            });
            var first = new StudioAudioClip { Id = "a", SourceId = "voice", ProjectStart = 13.583333333333334, SourceEnd = 3.75 };
            var second = new StudioAudioClip { Id = "b", SourceId = "voice", ProjectStart = nextStart, SourceEnd = 2.2083333333333335 };
            return root with
            {
                SchemaVersion = 3,
                Timeline = root.Timeline! with
                {
                    AudioSources = [new() { Id = "voice", File = "narration-voice.wav", Duration = 4 }],
                    AudioClips =
                    [
                        first, second,
                        first with { Id = "music-a", Music = new() },
                        second with { Id = "music-b", Music = new() },
                    ],
                },
            };
        }, camera: false);
        var vm = await OpenAsync(id, _controls);

        var rows = vm.NarrationRows;
        Assert.Equal(adjacent ? 1 : 2, vm.MusicRowStart);
        Assert.Equal(adjacent ? 2 : 4, rows.Count);
        Assert.Equal(adjacent ? ["a", "b"] : new[] { "a" }, rows[0].Select(clip => clip.Id));
        Assert.Equal(adjacent ? ["music-a", "music-b"] : new[] { "music-a" }, rows[vm.MusicRowStart].Select(clip => clip.Id));
        if (!adjacent)
        {
            Assert.Equal("b", Assert.Single(rows[1]).Id);
            Assert.Equal("music-b", Assert.Single(rows[3]).Id);
        }
        await CloseAsync(vm);
    }

    [Fact]
    public async Task MusicVolumeDragRefreshesOnlyGainAndReadout()
    {
        var id = CreateProject(project =>
        {
            var root = StudioTimelineEditing.ToTimelineProject(project);
            return root with
            {
                SchemaVersion = 3,
                Timeline = root.Timeline! with
                {
                    AudioSources = [new() { Id = "song", File = "narration-song.wav", Duration = 2 }],
                    AudioClips = [new() { Id = "music", SourceId = "song", SourceEnd = 2, Volume = 0.25, Music = new() }],
                },
            };
        }, camera: false);
        var vm = await OpenAsync(id, _controls);
        vm.SelectSound(voiceId: "music");
        Pump();
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var previewUpdates = Preview.Updates.Count;
        vm.BeginGesture();
        changes.Clear();
        vm.NarrationVolume = 0.6;
        vm.NarrationVolume = 0.8;
        Pump();
        Assert.Equal("80%", vm.NarrationVolumeText);
        Assert.Equal([nameof(vm.NarrationVolume), nameof(vm.NarrationVolumeText), nameof(vm.NarrationVolume), nameof(vm.NarrationVolumeText)], changes);
        Assert.Equal(previewUpdates, Preview.Updates.Count);
        vm.EndGesture();
        Assert.Single(changes, name => name == string.Empty);
        vm.Undo();
        Assert.Equal("25%", vm.NarrationVolumeText);
        Assert.False(vm.CanUndo);

        // Keyboard and accessibility changes don't open a pointer gesture.
        vm.NarrationVolume = 0.4;
        Assert.Equal("40%", vm.NarrationVolumeText);
        Assert.True(vm.CanUndo);
        await CloseAsync(vm);
    }

    [Fact]
    public async Task AnnotationSliders_KeepLabelsAndHandlesInStepWithoutRefreshingTheWindow()
    {
        var vm = await OpenAsync(CreateEditedProject(), _controls);
        vm.SelectAnnotation(2);
        vm.SetAnnotationStrokeGradient(new("#FFFF00", "#123456", 180));
        vm.SetAnnotationFillGradient(new("#0000FF", "#00FF00"));
        Pump();
        Assert.True(vm.AnnotationShapeFilled);
        Assert.True(vm.HasCustomAnnotationColors);
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.BeginGesture();
        vm.AnnotationShapeFillOpacity = 0.65;
        vm.AnnotationStarPoints = 7;
        Pump();
        Assert.Contains(nameof(vm.AnnotationShapeFillOpacityText), changes);
        Assert.Contains(nameof(vm.AnnotationStarPointsText), changes);
        Assert.DoesNotContain(nameof(vm.AnnotationHandles), changes);
        vm.AnnotationScale = 1.5;
        Pump();
        Assert.Contains(nameof(vm.AnnotationHandles), changes);
        Assert.Contains(nameof(vm.AnnotationScaleText), changes);
        Assert.DoesNotContain(string.Empty, changes);
        Assert.Empty(_controls.OutOfStep());
        vm.EndGesture();
        Assert.Single(changes, name => name == string.Empty);
        vm.Undo();
        Pump();
        Assert.Empty(_controls.OutOfStep());
        await CloseAsync(vm);
    }

    [Fact]
    public async Task ArrowCurveUpdatesLiveAndUndoesAsOneGesture()
    {
        var vm = await OpenAsync(CreateEditedProject(), _controls);
        Select(vm, nameof(vm.AnnotationArrowBend));
        vm.AnnotationRotation = 45;
        Pump();
        Assert.Equal("45°", vm.AnnotationRotationText);
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.BeginGesture();
        vm.AnnotationArrowBend = 0.3;
        vm.AnnotationArrowBend = -0.25;
        Pump();
        Assert.Contains(nameof(vm.AnnotationArrowBendText), changes);
        Assert.Contains(nameof(vm.AnnotationHandles), changes);
        Assert.DoesNotContain(string.Empty, changes);
        Assert.Equal("-25%", vm.AnnotationArrowBendText);
        Assert.Empty(_controls.OutOfStep());
        vm.EndGesture();
        Assert.Single(changes, name => name == string.Empty);
        vm.Undo();
        Pump();
        Assert.Equal(0, vm.AnnotationArrowBend);
        Assert.Equal(45, vm.AnnotationRotation);
        await CloseAsync(vm);
    }

    [Fact]
    public async Task AMousePointerAndALine_ShowTheirOwnControls_AndTheirSlidersTakeTheGestureFastPath()
    {
        var vm = await OpenAsync(CreateEditedProject(), _controls);
        vm.SelectAnnotation(5);
        Pump();
        Assert.Equal((true, true, false, true, 1, "Size", "Outline", "Opacity"),
            (vm.HasAnnotationPointer, vm.HasAnnotationShadow, vm.HasAnnotationStyleChips, vm.HasAnnotationFillOpacity,
                vm.AnnotationPointerStyleIndex, vm.AnnotationScaleTitle, vm.AnnotationTextColorTitle, vm.AnnotationFillOpacityTitle));
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.BeginGesture();
        vm.AnnotationFillOpacity = 0.5;
        vm.AnnotationScale = 2;
        Pump();
        Assert.Contains(nameof(vm.AnnotationFillOpacityText), changes);
        Assert.Contains(nameof(vm.AnnotationHandles), changes);
        Assert.Contains(nameof(vm.AnnotationScaleText), changes);
        Assert.DoesNotContain(string.Empty, changes);
        Assert.Empty(_controls.OutOfStep());
        vm.EndGesture();
        Assert.Single(changes, name => name == string.Empty);
        var pointer = LastProject().Overlays.Annotations[5];
        Assert.Equal((0.5, 2d), (pointer.FillOpacity, pointer.Scale));

        vm.AnnotationPointerStyleIndex = 2;
        Assert.Equal(StudioPointerStyle.Text, LastProject().Overlays.Annotations[5].PointerStyle);
        vm.AnnotationPointerStyleIndex = 7;
        Assert.Equal(2, vm.AnnotationPointerStyleIndex);

        vm.SelectAnnotation(6);
        Pump();
        Assert.Equal((false, false, true, true, -1, "Thickness"),
            (vm.HasAnnotationPointer, vm.HasAnnotationShadow, vm.HasAnnotationStyleChips, vm.HasAnnotationFillOpacity,
                vm.AnnotationPointerStyleIndex, vm.AnnotationScaleTitle));
        Assert.Empty(_controls.OutOfStep());
        await CloseAsync(vm);
    }

    [Fact]
    public async Task AFade_IsSwitchedOnAtHalfASecond_AndItsSliderTakesTheGestureFastPath()
    {
        var vm = await OpenAsync(CreateEditedProject(), _controls);
        vm.SelectAnnotation(0);
        Pump();
        Assert.Equal((true, false, "0.0 s"), (vm.HasAnnotationFade, vm.AnnotationFadeInEnabled, vm.AnnotationFadeInText));

        vm.AnnotationFadeInEnabled = true;
        Pump();
        Assert.Equal((0.5, "0.5 s"), (LastProject().Overlays.Annotations[0].FadeIn, vm.AnnotationFadeInText));
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.BeginGesture();
        vm.AnnotationFadeIn = 1;
        vm.AnnotationFadeIn = 1.5;
        Pump();
        Assert.Contains(nameof(vm.AnnotationFadeInText), changes);
        Assert.DoesNotContain(string.Empty, changes);
        vm.EndGesture();
        Assert.Single(changes, name => name == string.Empty);
        Assert.Equal((1.5, 0d), (LastProject().Overlays.Annotations[0].FadeIn, LastProject().Overlays.Annotations[0].FadeOut));

        vm.Undo();
        Pump();
        Assert.Equal(0.5, vm.AnnotationFadeIn);
        Assert.Empty(_controls.OutOfStep());
        await CloseAsync(vm);
    }

    [Fact]
    public async Task ARedaction_HasNoFadeControls_AndCannotBeGivenAFade()
    {
        var vm = await OpenAsync(CreateProject(project => project with
        {
            Overlays = project.Overlays with { Annotations = [new StudioAnnotation { Id = "r", Kind = StudioAnnotationKinds.Redact, Start = 1, End = 3, FadeIn = 1 }] },
        }), _controls);
        vm.SelectAnnotation(0);
        Pump();
        Assert.Equal((false, false), (vm.HasAnnotationFade, vm.AnnotationFadeInEnabled));
        vm.AnnotationFadeOutEnabled = true;
        Pump();
        AssertNothingWasEdited(vm, "switching a redaction's fade on");
        await CloseAsync(vm);
    }

    [Fact]
    public async Task MediaOverlays_HideStyleFillAndScale_WithoutHidingMediaControls()
    {
        var vm = await OpenAsync(CreateProject(project =>
        {
            var editor = new StudioEditorModel(StudioTimelineEditing.ToTimelineProject(project));
            editor.AddAnnotation(StudioAnnotationKinds.Rectangle, 1, null);
            editor.AddAnnotation(StudioAnnotationKinds.Image, 1, null, mediaSource: new StudioOverlaySource
            {
                Id = "picture", Kind = StudioOverlaySourceKind.Image, File = "picture.png", Width = 640, Height = 360,
            });
            editor.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: new StudioOverlaySource
            {
                Id = "intro", Kind = StudioOverlaySourceKind.Video, File = "intro.mp4", Width = 640, Height = 360, Duration = 5,
            });
            return editor.Manifest;
        }), _controls);

        foreach (var (index, isVideo) in new[] { (1, false), (2, true) })
        {
            vm.SelectAnnotation(index);
            Pump();
            Assert.False(vm.HasAnnotationStyleChips);
            Assert.False(vm.HasAnnotationColor);
            Assert.False(vm.HasAnnotationScale);
            Assert.True(vm.HasAnnotationStyle); // The parent of the media controls stays visible.
            Assert.True(vm.HasAnnotationMedia);
            Assert.True(vm.HasAnnotationArea);
            Assert.True(vm.HasAnnotationCornerRadius);
            Assert.Equal(isVideo, vm.HasAnnotationVideo);
        }

        vm.SelectAnnotation(0);
        Pump();
        Assert.True(vm.HasAnnotationStyleChips);
        Assert.True(vm.HasAnnotationColor);
        Assert.True(vm.HasAnnotationScale);
        Assert.False(vm.HasAnnotationMedia);
        await CloseAsync(vm);
    }

    [Fact]
    public async Task AVideo_ShowsItsPlaybackControls_TheStartSliderTakesTheGestureFastPath_AndEachChoiceIsOneUndo()
    {
        var vm = await OpenAsync(CreateProject(project =>
        {
            var editor = new StudioEditorModel(StudioTimelineEditing.ToTimelineProject(project));
            editor.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: new StudioOverlaySource
            {
                Id = "intro", Kind = StudioOverlaySourceKind.Video, File = "intro.mp4", Width = 640, Height = 360, Duration = 5,
            });
            return editor.Manifest;
        }), _controls);
        vm.SelectAnnotation(0);
        Pump();
        Assert.Equal((true, true, false, true, 0d, 0, "0.0 seconds"),
            (vm.HasAnnotationVideo, vm.HasAnnotationMedia, vm.HasNonMediaAnnotationArea, vm.HasAnnotationCornerRadius,
                vm.AnnotationMediaStartPosition, vm.AnnotationMediaLoopIndex, vm.AnnotationMediaStartText));
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.BeginGesture();
        vm.AnnotationMediaStartPosition = 0.25;
        vm.AnnotationMediaStartPosition = 0.5;
        Pump();
        Assert.Contains(nameof(vm.AnnotationMediaStartText), changes);
        Assert.DoesNotContain(string.Empty, changes);
        Assert.Empty(_controls.OutOfStep());
        vm.EndGesture();
        Assert.Single(changes, name => name == string.Empty);
        Assert.Equal(0.5 * (5 - StudioEditorModel.MinimumAnnotationDuration), vm.Project!.Overlays.Annotations[0].MediaStart!.Value, Precision);
        Assert.Equal(0.5, vm.AnnotationMediaStartPosition, Precision);

        vm.AnnotationMediaLoopIndex = 1;
        Pump();
        Assert.True(vm.Project!.Overlays.Annotations[0].MediaLoop);
        vm.AnnotationMediaLoopIndex = 7;
        Assert.Equal(1, vm.AnnotationMediaLoopIndex);

        vm.Undo();
        Pump();
        Assert.Equal(0, vm.AnnotationMediaLoopIndex);
        vm.Undo();
        Pump();
        Assert.Null(vm.Project!.Overlays.Annotations[0].MediaStart);
        Assert.Empty(_controls.OutOfStep());
        await CloseAsync(vm);
    }

    [Fact]
    public async Task TheCalloutStyleChoice_TurnsATextIntoACalloutAndBack_AsOneUndoStepEach()
    {
        var vm = await OpenAsync(CreateEditedProject(), _controls);
        vm.SelectAnnotation(4);
        Pump();
        Assert.Equal((0, "Fill opacity"), (vm.AnnotationCalloutStyleIndex, vm.AnnotationFillOpacityTitle));

        vm.AnnotationCalloutStyleIndex = 1;
        Pump();
        Assert.Equal((StudioAnnotationKinds.Callout, "Title"), (LastProject().Overlays.Annotations[4].Kind, LastProject().Overlays.Annotations[4].Text));
        Assert.Equal(1, vm.AnnotationCalloutStyleIndex);
        Assert.Empty(_controls.OutOfStep());

        vm.Undo();
        Pump();
        Assert.Equal(StudioAnnotationKinds.Text, LastProject().Overlays.Annotations[4].Kind);
        Assert.Equal(0, vm.AnnotationCalloutStyleIndex);

        vm.AnnotationCalloutStyleIndex = 3;
        Pump();
        var thought = LastProject().Overlays.Annotations[4];
        Assert.Equal((StudioAnnotationKinds.Callout, StudioCalloutShape.Thought, "Title", 3),
            (thought.Kind, thought.CalloutShape, thought.Text, vm.AnnotationCalloutStyleIndex));
        vm.AnnotationCalloutStyleIndex = 2;
        Pump();
        Assert.Equal((StudioCalloutShape.Oval, "Title", 2),
            (LastProject().Overlays.Annotations[4].CalloutShape, LastProject().Overlays.Annotations[4].Text, vm.AnnotationCalloutStyleIndex));
        vm.Undo();
        Pump();
        Assert.Equal((StudioCalloutShape.Thought, 3), (LastProject().Overlays.Annotations[4].CalloutShape, vm.AnnotationCalloutStyleIndex));
        vm.AnnotationCalloutStyleIndex = 4;
        Assert.Equal(3, vm.AnnotationCalloutStyleIndex);
        vm.AnnotationCalloutStyleIndex = 0;
        Pump();
        Assert.Equal((StudioAnnotationKinds.Text, StudioCalloutShape.Rectangle),
            (LastProject().Overlays.Annotations[4].Kind, LastProject().Overlays.Annotations[4].CalloutShape));

        vm.SelectAnnotation(5);
        Assert.Equal(-1, vm.AnnotationCalloutStyleIndex);
        vm.AnnotationCalloutStyleIndex = 1;
        Assert.Equal(StudioAnnotationKinds.Pointer, LastProject().Overlays.Annotations[5].Kind);
        await CloseAsync(vm);
    }

    [Fact]
    public async Task PointerSizeSlider_UpdatesItsReadoutWithoutRefreshingTheWindow_AndResetsAsOneStep()
    {
        var id = CreateProject();
        Projects.SaveEvents(id, new StudioEvents
        {
            Capture = new StudioCaptureInfo { Width = 1920, Height = 1080, CursorInVideo = false },
            Cursor = [new StudioCursorSample { T = 0, X = 0.5, Y = 0.5, Shape = "1" }],
            CursorShapes = [new StudioCursorShape { Id = "1", Width = 16, Height = 24 }],
        });
        var vm = await OpenAsync(id, _controls);
        var slider = _controls.Find(nameof(StudioViewModel.PointerSizePosition));
        Assert.Equal(0, slider.Minimum);
        Assert.Equal(StudioPointerSizeScale.LastPosition, slider.Maximum);
        Assert.Equal(StudioPointerSizeScale.DefaultPosition, vm.PointerSizePosition);
        Assert.Equal("100%", vm.PointerSizeText);
        Assert.False(vm.CanResetPointerSize);
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        vm.BeginGesture();
        _controls.Move(slider, 20);
        _controls.Move(slider, StudioPointerSizeScale.LastPosition);
        Pump();
        Assert.DoesNotContain(string.Empty, changes);
        Assert.Contains(nameof(vm.PointerSizeText), changes);
        Assert.Equal("1000%", vm.PointerSizeText);
        Assert.Equal(10, vm.Project!.Overlays.Cursor.Size);
        Assert.True(vm.CanResetPointerSize);
        Assert.Empty(_controls.OutOfStep());
        vm.EndGesture();
        Assert.Single(changes, name => name == string.Empty);

        vm.ResetPointerSize();
        Pump();
        Assert.Equal(1, vm.Project.Overlays.Cursor.Size);
        Assert.Equal("100%", vm.PointerSizeText);
        Assert.False(vm.CanResetPointerSize);
        Assert.Empty(_controls.OutOfStep());
        vm.Undo();
        Pump();
        Assert.Equal(10, vm.Project.Overlays.Cursor.Size);
        vm.Undo();
        Pump();
        Assert.Equal(1, vm.Project.Overlays.Cursor.Size);
        Assert.Empty(_controls.OutOfStep());
        await CloseAsync(vm);
    }

    [Fact]
    public async Task PointerSizeSlider_KeepsASizeBetweenItsStopsUntilItIsMoved()
    {
        var id = CreateProject(project => project with
        {
            Overlays = project.Overlays with { Cursor = project.Overlays.Cursor with { Size = 1.375 } },
        });
        Projects.SaveEvents(id, new StudioEvents
        {
            Capture = new StudioCaptureInfo { Width = 1920, Height = 1080, CursorInVideo = false },
            Cursor = [new StudioCursorSample { T = 0, X = 0.5, Y = 0.5, Shape = "1" }],
            CursorShapes = [new StudioCursorShape { Id = "1", Width = 16, Height = 24 }],
        });
        var vm = await OpenAsync(id, _controls);
        var slider = _controls.Find(nameof(StudioViewModel.PointerSizePosition));
        Assert.Equal("137.5%", vm.PointerSizeText);

        _controls.Move(slider, vm.PointerSizePosition);
        Pump();
        Assert.Equal(1.375, vm.Project!.Overlays.Cursor.Size);
        _controls.Move(slider, vm.PointerSizePosition + 1);
        Pump();
        Assert.Equal(1.45, vm.Project.Overlays.Cursor.Size, Precision);
        await CloseAsync(vm);
    }

    // ---- Opening

    [Fact]
    public async Task CollapsingTheInspector_KeepsItsPanelAndDoesNotEditTheProject()
    {
        var viewModel = await OpenAsync(CreateProject());
        viewModel.ShowInspectorPanel(StudioInspectorPanel.Screen);
        var before = StudioProjectJson.WriteProject(viewModel.Manifest!);
        var undo = viewModel.CanUndo;

        viewModel.ToggleInspector();
        Assert.False(viewModel.IsInspectorExpanded);
        Assert.Equal("Show editor controls", viewModel.InspectorToggleLabel);
        Assert.Equal(StudioInspectorPanel.Screen, viewModel.InspectorPanel);
        viewModel.ShowInspectorPanel(StudioInspectorPanel.Screen);
        Assert.True(viewModel.IsInspectorExpanded);
        viewModel.ToggleInspector();
        viewModel.ShowInspectorPanel(StudioInspectorPanel.Audio);
        Assert.True(viewModel.IsInspectorExpanded);
        Assert.Equal(StudioInspectorPanel.Audio, viewModel.InspectorPanel);
        Assert.Equal(before, StudioProjectJson.WriteProject(viewModel.Manifest!));
        Assert.Equal(undo, viewModel.CanUndo);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task CollapsingTheTimeline_ChangesOnlyWhatShows_AndDoesNotEditTheProject()
    {
        var viewModel = await OpenAsync(CreateProject());
        var before = StudioProjectJson.WriteProject(viewModel.Manifest!);
        var undo = viewModel.CanUndo;
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var toggled = 0;
        viewModel.TimelineToggled += (_, _) => toggled++;

        Assert.True(viewModel.IsTimelineExpanded);
        Assert.False(viewModel.IsTimelineCollapsed);
        Assert.Equal("Hide timeline", viewModel.TimelineToggleLabel);

        viewModel.ToggleTimeline();

        Assert.False(viewModel.IsTimelineExpanded);
        Assert.True(viewModel.IsTimelineCollapsed);
        Assert.Equal("Show timeline", viewModel.TimelineToggleLabel);
        Assert.Equal(1, toggled);
        Assert.Contains(nameof(StudioViewModel.IsTimelineCollapsed), changed);
        Assert.Contains(nameof(StudioViewModel.TimelineToggleLabel), changed);
        Assert.Contains(nameof(StudioViewModel.TimelineToggleGlyph), changed);
        Assert.Equal(before, StudioProjectJson.WriteProject(viewModel.Manifest!));
        Assert.Equal(undo, viewModel.CanUndo);

        viewModel.ToggleTimeline();
        Assert.True(viewModel.IsTimelineExpanded);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task HighlightsToggle_ShowsAndHidesTheLaneWithoutEditingTheProject()
    {
        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        var toggle = _controls.Find(nameof(StudioViewModel.IsHighlightLaneShown));
        Assert.Equal(false, _controls.Held(toggle));

        Assert.True(await viewModel.AddHighlightAsync(new StudioHighlightRange(1, 3), "Intro"));
        Pump();
        Assert.Equal(true, _controls.Held(toggle));
        var before = StudioProjectJson.WriteProject(viewModel.Manifest!);
        var previewUpdates = Preview.Updates.Count;

        _controls.Move(toggle, false);
        Pump();
        Assert.False(viewModel.IsHighlightLaneShown);
        Assert.True(viewModel.IsTimelineExpanded);
        Assert.Equal("Intro", viewModel.SelectedHighlightName);

        viewModel.ToggleTimeline();
        Pump();
        _controls.Move(toggle, true);
        Pump();
        Assert.True(viewModel.IsTimelineExpanded);
        Assert.True(viewModel.IsHighlightLaneShown);

        viewModel.ToggleTimeline();
        Pump();
        Assert.Equal(false, _controls.Held(toggle));
        viewModel.ToggleTimeline();
        Pump();
        Assert.Equal(true, _controls.Held(toggle));
        Assert.Equal(before, StudioProjectJson.WriteProject(viewModel.Manifest!));
        Assert.Equal(previewUpdates, Preview.Updates.Count);
        Assert.Empty(_controls.OutOfStep());
    }

    [Theory]
    [InlineData("without a camera")]
    [InlineData("as recorded")]
    [InlineData("edited")]
    [InlineData("out of range")]
    public async Task OpeningAProject_IsNoEdit(string kind)
    {
        var id = kind switch
        {
            "without a camera" => CreateProject(camera: false),
            "as recorded" => CreateProject(),
            "edited" => CreateEditedProject(),
            _ => CreateProjectOutOfRange(),
        };

        var viewModel = await OpenAsync(id, _controls);

        // Each control was shown its value, twice: while the project was loading, and when it
        // was there. What they handed back changed nothing.
        Assert.NotEmpty(_controls.HandedBack);
        AssertNothingWasEdited(viewModel, "opening");
        Assert.Empty(_controls.OutOfStep());

        // Not later either, when the editor would save.
        Advance(LongerThanAutosave);
        Assert.Equal(0, Saves);
        await CloseAsync(viewModel);
        Assert.Equal(0, Saves);
        Assert.Equal(0, KeepWrites);
    }

    [Fact]
    public async Task AnAnnotationsTextWithOtherLineBreaks_IsNoEdit_UntilTheTextChanges()
    {
        var id = CreateProject(project => project with
        {
            Overlays = project.Overlays with
            {
                Annotations = [new StudioAnnotation { Id = "a", Kind = StudioAnnotationKinds.Text, Start = 1, End = 3, Text = "one\r\ntwo" }],
            },
        });
        var viewModel = await OpenAsync(id, _controls);
        viewModel.SelectAnnotation(0);
        Pump();

        // The text box holds a line break as \r, and hands back what it was given a moment later.
        viewModel.AnnotationText = "one\rtwo";
        viewModel.AnnotationText = "one\ntwo";
        Pump();
        AssertNothingWasEdited(viewModel, "the text box handing the text back");

        viewModel.AnnotationText = "one\rthree";
        Pump();
        Assert.Single(Preview.Updates);
        Assert.Equal("one\nthree", LastProject().Overlays.Annotations[0].Text);
    }

    [Fact]
    public async Task AProjectThatCannotBeShown_TakesWhatTheControlsHandBack()
    {
        // The screen recording is gone. The window opens all the same, with its controls
        // bound, and says that the project can't be opened.
        var id = CreateEditedProject();
        File.Delete(Projects.GetPaths(id).ScreenPath);

        var viewModel = await OpenAsync(id, _controls, expectReady: false);
        Assert.True(viewModel.IsUnavailable);
        _controls.HandBackEverything();
        Pump();

        Assert.False(viewModel.HasError, viewModel.ErrorMessage);
        Assert.False(viewModel.CanUndo);
        Advance(LongerThanAutosave);
        await CloseAsync(viewModel);
        Assert.Equal(0, Saves);
        Assert.Equal(0, KeepWrites);
    }

    [Fact]
    public async Task AnEditorThatHasClosed_TakesWhatAControlStillWrites()
    {
        var id = CreateEditedProject();
        var viewModel = await OpenAsync(id, _controls);
        viewModel.SelectZoom(0);
        await CloseAsync(viewModel);

        // The window is going, and its controls with it. What one of them still writes, a
        // value handed back or a slider that was being moved, is too late to be an edit.
        _controls.HandBackEverything();
        _controls.Move(nameof(StudioViewModel.CanvasPadding), 0.3);
        _controls.Move(nameof(StudioViewModel.ZoomScale), 4d);
        _controls.Move(nameof(StudioViewModel.KeepsProject), true);
        Pump();
        Advance(LongerThanAutosave);

        Assert.False(viewModel.HasError, viewModel.ErrorMessage);
        Assert.Equal(0, Saves);
        Assert.Equal(0, KeepWrites);
        var stored = Projects.Load(id);
        Assert.Equal(0.06, stored.Canvas.Padding, Precision);
        Assert.Equal(2, stored.Zooms[0].Scale, Precision);
        Assert.False(stored.KeepSources);
    }

    [Fact]
    public async Task TurningOffAGradient_StaysOffWhenTheStyleBindingWritesBack()
    {
        var id = CreateProject();
        var viewModel = await OpenAsync(id, _controls);

        _controls.Move(nameof(StudioViewModel.BackgroundStyleIndex), 0);
        _controls.HandBackEverything();
        Pump();

        Assert.False(viewModel.IsBackgroundShown);
        Assert.Equal(StudioBackgroundStyle.None, LastProject().Canvas.Background.Style);
        Assert.Single(Preview.Updates);
        viewModel.Undo();
        Pump();
        Assert.True(viewModel.IsGradientBackground);
        Assert.False(viewModel.CanUndo);
        await CloseAsync(viewModel);
    }

    [Theory]
    [InlineData(StudioBackgroundStyle.None)]
    [InlineData(StudioBackgroundStyle.Image)]
    public async Task OpeningANoneOrImageBackground_IsNoEdit(StudioBackgroundStyle style)
    {
        var id = CreateProject(project => project with
        {
            Canvas = project.Canvas with
            {
                Background = project.Canvas.Background with { Style = style, Image = "background.png" },
            },
        });
        var viewModel = await OpenAsync(id, _controls);

        _controls.HandBackEverything();
        Pump();

        AssertNothingWasEdited(viewModel, "showing a None or Image background");
        Assert.Equal(style, LastProject().Canvas.Background.Style);
        Assert.Equal("background.png", LastProject().Canvas.Background.Image);
        await CloseAsync(viewModel);
        Assert.Equal(0, Saves);
    }

    [Theory]
    [InlineData(0, StudioBackgroundStyle.None)]
    [InlineData(1, StudioBackgroundStyle.Solid)]
    [InlineData(2, StudioBackgroundStyle.Gradient)]
    public async Task BrowsingImageBackgrounds_DoesNotEditOrOpenAPicker_AndCanSwitchStyles(
        int nextIndex, StudioBackgroundStyle nextStyle)
    {
        var viewModel = await OpenAsync(CreateProject(), _controls);
        var pickerRequests = 0;
        viewModel.BackgroundImageRequested += (_, _) => pickerRequests++;

        _controls.Move(nameof(StudioViewModel.BackgroundStyleIndex), 3);
        _controls.HandBackEverything();
        Pump();

        Assert.Equal(3, viewModel.BackgroundStyleIndex);
        Assert.True(viewModel.IsImageBackground);
        Assert.False(viewModel.IsColorBackground);
        Assert.False(viewModel.IsGradientBackground);
        Assert.Equal(0, pickerRequests);
        AssertNothingWasEdited(viewModel, "browsing image backgrounds");

        _controls.Move(nameof(StudioViewModel.BackgroundStyleIndex), nextIndex);
        _controls.HandBackEverything();
        Pump();

        Assert.Equal(nextIndex, viewModel.BackgroundStyleIndex);
        Assert.False(viewModel.IsImageBackground);
        Assert.Equal(nextStyle, LastProject().Canvas.Background.Style);
        if (nextStyle == StudioBackgroundStyle.Gradient)
            AssertNothingWasEdited(viewModel, "returning from image browsing to the current gradient");
        else
            Assert.Single(Preview.Updates);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task ChoosingAnImageAfterBrowsing_IsOneUndoableEdit_AndUndoLeavesImageMode()
    {
        var id = CreateProject();
        var source = Path.Combine(Projects.GetPaths(id).ProjectDirectory, "chosen.png");
        using (var bitmap = new SkiaSharp.SKBitmap(2, 2))
        {
            bitmap.Erase(SkiaSharp.SKColors.Coral);
            using var image = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var file = File.Create(source);
            image.SaveTo(file);
        }
        var viewModel = await OpenAsync(id, _controls);
        _controls.Move(nameof(StudioViewModel.BackgroundStyleIndex), 3);

        await viewModel.ImportBackgroundImageAsync(source, TestContext.Current.CancellationToken);
        Pump();
        _controls.HandBackEverything();
        Pump();

        Assert.False(viewModel.HasError, viewModel.ErrorMessage);
        Assert.True(viewModel.HasBackgroundImage);
        Assert.Equal(StudioBackgroundStyle.Image, LastProject().Canvas.Background.Style);
        Assert.True(File.Exists(viewModel.BackgroundImagePath));
        viewModel.Undo();
        Pump();
        _controls.HandBackEverything();
        Pump();

        Assert.Equal(2, viewModel.BackgroundStyleIndex);
        Assert.False(viewModel.IsImageBackground);
        Assert.True(viewModel.IsGradientBackground);
        Assert.False(viewModel.CanUndo);
        await CloseAsync(viewModel);
    }

    [Fact]
    public async Task ChangingDirection_PreservesANullSecondaryColor_InPreviewAndOnDisk()
    {
        var id = CreateProject(project => project with
        {
            Canvas = project.Canvas with
            {
                Background = project.Canvas.Background with { Secondary = null },
            },
        });
        var viewModel = await OpenAsync(id, _controls);
        Assert.Equal(viewModel.BackgroundPrimaryColor, viewModel.BackgroundSecondaryColor);

        _controls.Move(nameof(StudioViewModel.GradientDirectionDegrees), 123d);
        Pump();

        Assert.Null(LastProject().Canvas.Background.Secondary);
        Assert.Equal(123, LastProject().Canvas.Background.GradientDirectionDegrees);
        viewModel.Undo();
        Pump();
        Assert.Equal(45, viewModel.GradientDirectionDegrees);
        Assert.False(viewModel.CanUndo);
        viewModel.Redo();
        Pump();
        await CloseAsync(viewModel);
        var stored = Projects.Load(id).Canvas.Background;
        Assert.Null(stored.Secondary);
        Assert.Equal(123, stored.GradientDirectionDegrees);
    }

    [Fact]
    public async Task CustomBackgroundControls_SaveColorsStyleAndGradientDirection()
    {
        var id = CreateProject();
        var viewModel = await OpenAsync(id, _controls);

        viewModel.SetBackgroundPrimaryColor(Color.FromArgb(255, 18, 52, 86));
        viewModel.SetBackgroundSecondaryColor(Color.FromArgb(255, 101, 67, 33));
        viewModel.BackgroundStyleIndex = 1;
        viewModel.BackgroundStyleIndex = 2;
        _controls.Move(nameof(StudioViewModel.GradientDirectionDegrees), 123d);
        await CloseAsync(viewModel);

        var stored = Projects.Load(id);
        Assert.Equal(StudioBackgroundStyle.Gradient, stored.Canvas.Background.Style);
        Assert.Null(stored.Canvas.Background.Preset);
        Assert.Equal("#123456", stored.Canvas.Background.Primary);
        Assert.Equal("#654321", stored.Canvas.Background.Secondary);
        Assert.Equal(123, stored.Canvas.Background.GradientDirectionDegrees);
    }

    [Fact]
    public async Task AValueItsSliderCannotShow_StaysInTheProject_UntilTheSliderIsMoved()
    {
        var id = CreateProjectOutOfRange();
        var viewModel = await OpenAsync(id, _controls);

        // The controls of a zoom and of a scene show the selected zoom and the scene the
        // playhead is in. Each is shown what it cannot show.
        viewModel.ShowScene(1);
        viewModel.SelectZoom(0);
        Pump();
        Assert.Equal(1, viewModel.CurrentSceneIndex);
        Assert.Equal(0, viewModel.SelectedZoomIndex);
        _controls.HandBackEverything();
        Pump();
        AssertNothingWasEdited(viewModel, "showing the second scene and selecting the zoom");

        // An annotation holds what no slider of its can show, which the format allows.
        viewModel.SelectAnnotation(0);
        Pump();
        Assert.Equal(0, viewModel.SelectedAnnotationIndex);
        _controls.HandBackEverything();
        Pump();
        AssertNothingWasEdited(viewModel, "selecting the annotation");

        // The one slider that is moved writes its own value, and no other.
        _controls.Move(nameof(StudioViewModel.CanvasPadding), 0.3);
        Pump();
        Assert.Single(Preview.Updates);
        await CloseAsync(viewModel);

        var stored = Projects.Load(id);
        Assert.Equal(0.3, stored.Canvas.Padding, Precision);
        Assert.Equal("ink", stored.Canvas.Background.Preset);
        Assert.Equal(0.5, stored.Screen.CornerRadius, Precision);
        Assert.Equal(1.7, stored.Screen.Shadow, Precision);
        Assert.Equal(0.9, stored.Camera.CornerRadius, Precision);
        Assert.Equal(0.5, stored.Camera.BorderWidth, Precision);
        Assert.Equal(-0.4, stored.Camera.Shadow, Precision);
        Assert.Equal(0.9, stored.Scenes[1].Bubble.Size, Precision);
        Assert.Equal(1.6, stored.Scenes[1].Bubble.OffsetX, Precision);
        Assert.Equal(-1.6, stored.Scenes[1].Bubble.OffsetY, Precision);
        Assert.Equal(0.9, stored.Scenes[1].Split.CameraFraction, Precision);
        Assert.Equal(5, stored.Scenes[1].Transition.Duration, Precision);
        Assert.Equal(7, stored.Zooms[0].Scale, Precision);
        Assert.Equal(1.4, stored.Zooms[0].Focus.X, Precision);
        Assert.Equal(-0.3, stored.Zooms[0].Focus.Y, Precision);
        Assert.Equal(9, stored.Zooms[0].EaseIn, Precision);
        Assert.Equal(9, stored.Zooms[0].EaseOut, Precision);
        Assert.Equal(-1, stored.Overlays.Annotations[0].X, Precision);
        Assert.Equal(1.5, stored.Overlays.Annotations[0].Y, Precision);
        Assert.Equal(5, stored.Overlays.Annotations[0].OffsetX, Precision);
        Assert.Equal(-5, stored.Overlays.Annotations[0].OffsetY, Precision);
        Assert.Equal(9, stored.Overlays.Annotations[0].Scale, Precision);
        Assert.Equal(450, stored.Overlays.Annotations[0].Rotation, Precision);
        Assert.Equal(3, stored.Audio.Volume, Precision);
    }

    // ---- The volume

    [Fact]
    public async Task TheVolume_IsShownAsItIsUsed_ADragIsOneStep_AndMuteSwitchesItOffAndLeavesItsValue()
    {
        var id = CreateProject(project => project with { Audio = project.Audio with { Volume = 3 } });
        var viewModel = await OpenAsync(id, _controls);

        // Out of range in the file: the slider shows what is heard, and that is no edit.
        Assert.Equal(1, viewModel.Volume, Precision);
        Assert.Equal("100%", viewModel.VolumeText);
        Assert.True(viewModel.IsVolumeEnabled);
        AssertNothingWasEdited(viewModel, "opening");

        // A drag is one step, however many values it passes.
        viewModel.BeginGesture();
        _controls.Move(nameof(StudioViewModel.Volume), 0.8);
        _controls.Move(nameof(StudioViewModel.Volume), 0.35);
        viewModel.EndGesture();
        Pump();
        Assert.Equal(0.35, viewModel.Volume, Precision);
        Assert.Equal("35%", viewModel.VolumeText);
        Assert.Equal(0.35, LastProject().Audio.Volume, Precision);

        _controls.Move(nameof(StudioViewModel.IsMuted), true);
        Pump();
        Assert.False(viewModel.IsVolumeEnabled);
        Assert.Equal(0.35, viewModel.Volume, Precision);
        Assert.Equal("35%", viewModel.VolumeText);
        Assert.Equal(0.35, LastProject().Audio.Volume, Precision);

        // Two steps back: the mute, and the whole drag.
        viewModel.Undo();
        Pump();
        Assert.True(viewModel.IsVolumeEnabled);
        Assert.Equal(0.35, viewModel.Volume, Precision);
        viewModel.Undo();
        Pump();
        Assert.Equal(1, viewModel.Volume, Precision);
        Assert.Equal(3, LastProject().Audio.Volume, Precision);
        Assert.False(viewModel.CanUndo);
        Assert.Empty(_controls.OutOfStep());
    }

    [Theory]
    [InlineData(false, 3.375)]
    [InlineData(true, 5.375)]
    public async Task NarrationUsesTheEditedPlayheadAndUndoesBackToTheOriginal(bool laterClip, double expectedStart)
    {
        var id = CreateProject(project => project with
        {
            Edits = new()
            {
                TrimStart = 1, Cuts = [new() { Start = 2, End = 3 }],
                Speed = [new() { Start = 4, End = 6, Rate = 2 }],
            },
        }, camera: false);
        if (laterClip)
        {
            Projects.SaveEvents(id, new StudioEvents());
            var timeline = StudioTimelineEditing.ToTimelineProject(Projects.Load(id));
            var lane = timeline.Timeline!;
            var intro = lane.Clips[0] with { Id = "intro", SourceEnd = 2, Edits = new() };
            Projects.Save(timeline with { Timeline = lane with { Clips = [intro, lane.Clips[0]] } });
        }
        var model = await OpenAsync(id, _controls, enableTimelineImports: true);
        var file = Path.Combine(Projects.GetPaths(Projects.Load(id)).ProjectDirectory, "sample.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(file, new NAudio.Wave.WaveFormat(48000, 16, 2)))
            writer.Write(new byte[48000 * 4].AsSpan());
        if (laterClip) model.ScrubProject(expectedStart);
        else model.Scrub(6.375);
        Assert.Equal(6.375, model.Playhead);
        var sawImportStatus = false;
        model.PropertyChanged += (_, _) => sawImportStatus |= model.IsImportingAudio && !model.ShowsNarrationStatus;
        await model.AddNarrationAsync(() =>
        {
            Assert.False(model.IsEditable);
            Assert.False(model.ShowsNarrationStatus || model.IsImportingAudio);
            model.Scrub(8);
            return Task.FromResult<string?>(file);
        }, null, TestContext.Current.CancellationToken);
        Pump();
        Assert.True(sawImportStatus);
        Assert.False(model.ShowsNarrationStatus || model.IsImportingAudio);
        Assert.False(model.HasError, model.ErrorMessage);
        Assert.Equal(expectedStart, model.SelectedNarration!.ProjectStart);
        Assert.Equal(expectedStart, model.ProjectPlayhead);
        _controls.Move(nameof(StudioViewModel.NarrationVolume), 0.35);
        _controls.Move(nameof(StudioViewModel.NarrationMuted), true);
        Pump();
        Assert.True(model.SelectedNarration.Muted);
        Assert.Equal(0.35, model.Manifest!.Timeline!.AudioClips![0].Volume);
        Assert.False(model.IsMuted);
        Assert.Equal(1, model.Volume);
        model.Undo();
        model.Undo();
        Pump();
        Assert.False(model.NarrationMuted);
        Assert.Equal(1, model.NarrationVolume);
        model.Undo();
        Pump();
        Assert.Equal(laterClip ? 2 : 1, model.Manifest!.SchemaVersion);
        Assert.Empty(_controls.OutOfStep());
    }

    [Fact]
    public async Task CancelingTheMusicPickerDoesNotLockSaveOrRefreshTheEditor()
    {
        var id = CreateProject();
        var model = await OpenAsync(id, enableTimelineImports: true);
        model.IsMuted = true;
        var changes = new List<string?>();
        model.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var choice = new TaskCompletionSource<string?>();
        var import = model.AddMusicAsync(() => choice.Task, null, TestContext.Current.CancellationToken);
        Assert.False(import.IsCompleted);
        Assert.True(model.IsEditable);
        Assert.False(model.ShowsNarrationStatus || model.IsImportingAudio);
        Assert.False(Projects.Load(id).Audio.Muted);
        choice.SetResult(null);
        await import;
        Assert.Empty(changes);
        Assert.False(Projects.Load(id).Audio.Muted);
        Assert.Empty(model.MusicClips);
        Assert.True(model.CanUndo);
        Assert.True(model.CanAddMusic);
        await CloseAsync(model);
    }

    [Fact]
    public async Task ChoosingMusicStartsImportAndKeepsPendingEdits()
    {
        var id = CreateProject();
        var model = await OpenAsync(id, enableTimelineImports: true);
        model.IsMuted = true;
        var file = Path.Combine(Projects.GetPaths(Projects.Load(id)).ProjectDirectory, "song.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(file, new NAudio.Wave.WaveFormat(48000, 16, 2)))
            writer.Write(new byte[48000 * 4].AsSpan());
        var sawImportStatus = false;
        model.PropertyChanged += (_, _) => sawImportStatus |= model.IsImportingAudio && !model.ShowsNarrationStatus;

        await model.AddMusicAsync(() => Task.FromResult<string?>(file), null, TestContext.Current.CancellationToken);

        Assert.False(model.HasError, model.ErrorMessage);
        Assert.True(sawImportStatus);
        Assert.False(model.IsImportingAudio);
        Assert.Equal(Assert.Single(model.MusicClips).Id, model.SelectedMusic?.Id);
        Assert.True(model.IsMuted);
        await CloseAsync(model);
    }

    [Fact]
    public async Task DeniedNarrationLeavesTheEditorReadyAndTheProjectUnchanged()
    {
        var model = await OpenAsync(CreateProject(), enableTimelineImports: true);
        model.RecordNarration = (vm, input, cancel) => vm.RecordNarrationAsync(input, () => Task.FromResult(false), cancel);
        await model.AddNarrationAsync(null, new("", "Test input"), TestContext.Current.CancellationToken);
        Pump();
        Assert.Contains("microphone access", model.ErrorMessage);
        Assert.False(model.IsAddingNarration);
        Assert.True(model.CanAddNarration);
        Assert.False(model.CanUndo);
        Assert.Equal(1, model.Manifest!.SchemaVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NarrationRetryDiscardsOnlyTheCurrentAttemptAndKeepsTheDeviceAndPlayhead(bool failRetry)
    {
        var model = await OpenAsync(CreateProject(), enableTimelineImports: true);
        model.Scrub(2.5);
        var before = StudioProjectJson.WriteProject(model.Manifest!);
        var microphone = new TinyClips.Core.Services.AudioInputDevice("microphone", "Test input");
        var attempts = 0;
        CancellationToken firstToken = default;
        model.RecordNarration = async (vm, input, cancel) =>
        {
            Assert.Equal(microphone, input);
            Assert.Equal(2.5, vm.ProjectPlayhead);
            Assert.True(vm.IsAddingNarration);
            Assert.False(vm.IsRecordingNarration);
            Assert.False(cancel.IsCancellationRequested);
            attempts++;
            if (attempts == 1)
            {
                firstToken = cancel;
                vm.ReportNarrationProgress(input, new(1, 0.6), cancel);
                vm.RetryNarration();
                vm.RetryNarration();
                Assert.True(cancel.IsCancellationRequested);
                Assert.False(vm.IsRecordingNarration);
                vm.ReportNarrationProgress(input, new(2, 0.8), cancel);
                Assert.False(vm.IsRecordingNarration);
            }
            else
            {
                Assert.Equal(2, attempts);
                Assert.True(firstToken.IsCancellationRequested);
                Assert.Equal(0, vm.NarrationLevel);
                Assert.Empty(vm.NarrationElapsed);
                if (failRetry) throw new IOException("Retry microphone disconnected.");
                vm.ReportNarrationProgress(input, new(0, 0.1), cancel);
                vm.CancelNarration();
            }
            await Task.Delay(Timeout.Infinite, cancel);
        };

        await model.AddNarrationAsync(null, microphone, TestContext.Current.CancellationToken);
        Pump();

        Assert.Equal(2, attempts);
        Assert.Equal(before, StudioProjectJson.WriteProject(model.Manifest!));
        Assert.False(model.CanUndo);
        Assert.True(model.CanAddNarration);
        Assert.False(model.IsAddingNarration);
        Assert.False(model.IsRecordingNarration);
        Assert.Equal(failRetry, model.HasError);
        if (failRetry) Assert.Contains("Retry microphone disconnected", model.ErrorMessage);
    }

    // ---- Selecting, stepping and playing

    [Fact]
    public async Task SelectingSteppingPlayingAndShowingPanels_HandNothingBackThatIsAnEdit()
    {
        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        (string What, Action Do)[] steps =
        [
            ("selecting the first zoom", () => viewModel.SelectZoom(0)),

            // The second zoom looks at a point below the crop, so its sliders show the nearest
            // place inside it. Handed back, that place is another point than the zoom stores.
            ("selecting the second zoom", () => viewModel.SelectZoom(1)),
            ("selecting the cut", () => viewModel.SelectCut(0)),
            ("selecting the speed change", () => viewModel.SelectSpeed(0)),
            ("selecting nothing", viewModel.SelectNothing),
            ("showing the second scene", () => viewModel.ShowScene(1)),
            ("showing the third scene", () => viewModel.ShowScene(2)),
            ("showing the first scene", () => viewModel.ShowScene(0)),
            ("going to the second zoom", () => viewModel.SelectAndShowZoom(1)),
            ("showing each panel", () =>
            {
                foreach (var panel in Enum.GetValues<StudioInspectorPanel>())
                {
                    viewModel.ShowInspectorPanel(panel);
                }
            }),
            ("opening and closing the crop groups", () =>
            {
                viewModel.SetScreenCropOpen(false);
                viewModel.SetCameraCropOpen(true);
                viewModel.SetScreenCropOpen(true);
                viewModel.SetCameraCropOpen(false);
            }),
            ("playing through all three scenes", () =>
            {
                viewModel.Scrub(3.5);
                viewModel.TogglePlayback();
                Preview.RaisePosition(4.2);
                Pump();
                Preview.RaisePosition(7.3);
                Pump();
                viewModel.Pause();
            }),
        ];

        foreach (var (what, step) in steps)
        {
            step();
            Pump();
            _controls.HandBackEverything();
            Pump();

            AssertNothingWasEdited(viewModel, what);
            Assert.True(viewModel.HasSuggestedZooms, $"after {what} the suggested zoom is still a suggestion");
            Assert.Empty(_controls.OutOfStep());
        }

        Advance(LongerThanAutosave);
        Assert.Equal(0, Saves);
        Assert.Equal(0, KeepWrites);
    }

    // ---- What was wrong on 6 October: a slider of the selected zoom handing its value back

    [Fact]
    public async Task ACropEdgeMovedWhileAZoomIsSelected_StaysInTheScreenPanel_AndIsOneUndoStep()
    {
        // What makes this a test: where the zoom looks, worked into a place in either crop and
        // back, is not the number the zoom stores. Passed on, it is an edit of the zoom.
        Assert.NotEqual(ZoomX, ThroughTheCrop(ZoomX, CropLeft, CropWidth));
        Assert.NotEqual(ZoomX, ThroughTheCrop(ZoomX, 0.07, 0.53));

        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        viewModel.SelectZoom(0);
        Assert.Equal(StudioInspectorPanel.Zoom, viewModel.InspectorPanel);
        viewModel.ShowInspectorPanel(StudioInspectorPanel.Screen);
        viewModel.SetScreenCropOpen(true);
        var zooms = viewModel.Zooms;
        var place = viewModel.ZoomFocusX;

        _controls.Move(nameof(StudioViewModel.ScreenCropLeft), 0.07);
        Pump();

        // The zoom's sliders were given a new place to show, and handed it back.
        Assert.NotEqual(place, viewModel.ZoomFocusX);
        Assert.Contains(_controls.HandedBack, handed => handed.Property == nameof(StudioViewModel.ZoomFocusX) && Equals(handed.Value, viewModel.ZoomFocusX));
        Assert.Equal(StudioInspectorPanel.Screen, viewModel.InspectorPanel);
        Assert.True(viewModel.IsScreenCropOpen);
        Assert.Equal(0.07, viewModel.ScreenCropLeft, Precision);
        Assert.Single(Preview.Updates);
        Assert.Same(zooms, viewModel.Zooms);
        Assert.Equal(0, viewModel.SelectedZoomIndex);

        // One step back is the whole of it, and it leaves the step forward.
        viewModel.Undo();
        Pump();
        Assert.Equal(CropLeft, viewModel.ScreenCropLeft, Precision);
        Assert.Equal(place, viewModel.ZoomFocusX);
        Assert.False(viewModel.CanUndo);
        Assert.True(viewModel.CanRedo);
        Assert.Equal(StudioInspectorPanel.Screen, viewModel.InspectorPanel);
        Assert.Same(zooms, viewModel.Zooms);

        viewModel.Redo();
        Pump();
        Assert.Equal(0.07, viewModel.ScreenCropLeft, Precision);
        Assert.False(viewModel.CanRedo);
        Assert.Equal(StudioInspectorPanel.Screen, viewModel.InspectorPanel);
        Assert.Same(zooms, viewModel.Zooms);
        Assert.Empty(_controls.OutOfStep());
    }

    [Fact]
    public async Task UndoAndRedoOfTheSelectedZoom_LeaveThePanelThatIsOnShow_AndEachOther()
    {
        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        viewModel.SelectZoom(0);
        _controls.Move(nameof(StudioViewModel.ZoomScale), 3d);
        Pump();
        Assert.Single(Preview.Updates);
        viewModel.ShowInspectorPanel(StudioInspectorPanel.Background);

        viewModel.Undo();
        Pump();
        Assert.Equal(2, viewModel.ZoomScale, Precision);
        Assert.Equal(StudioInspectorPanel.Background, viewModel.InspectorPanel);
        Assert.False(viewModel.CanUndo);
        Assert.True(viewModel.CanRedo);

        viewModel.Redo();
        Pump();
        Assert.Equal(3, viewModel.ZoomScale, Precision);
        Assert.Equal(StudioInspectorPanel.Background, viewModel.InspectorPanel);
        Assert.True(viewModel.CanUndo);
        Assert.False(viewModel.CanRedo);
        Assert.Equal(3, Preview.Updates.Count);
        Assert.Empty(_controls.OutOfStep());
    }

    [Fact]
    public async Task Esc_WithAnAnnotationSelected_LetsGoOfIt_AndChangesNoProject()
    {
        var viewModel = await OpenAsync(CreateProject(camera: false), _controls);
        viewModel.AddArrowAtPlayhead();
        Pump();
        Assert.Equal(0, viewModel.SelectedAnnotationIndex);
        var updates = Preview.Updates.Count;
        var canUndo = viewModel.CanUndo;

        viewModel.Run(StudioShortcutAction.DeselectAnnotation);
        Pump();

        Assert.Null(viewModel.SelectedAnnotationIndex);
        Assert.Single(viewModel.Annotations);
        Assert.Equal(updates, Preview.Updates.Count);
        Assert.Equal(canUndo, viewModel.CanUndo);

        // A second press away from it finds nothing to let go of.
        Assert.False(viewModel.DeselectAnnotation());
        Assert.Empty(_controls.OutOfStep());
    }

    // ---- One thing done, one step to undo

    [Fact]
    public async Task WhatIsDone_IsOneStepEach_AndUndoAndRedoGoThroughThemAll()
    {
        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        (string What, Action Do)[] steps =
        [
            ("moving the padding", () => _controls.Move(nameof(StudioViewModel.CanvasPadding), 0.2)),
            ("adding a zoom with Z", () =>
            {
                viewModel.Scrub(3.3);
                viewModel.Run(StudioShortcutAction.AddZoom);
            }),
            ("moving the new zoom's level", () =>
            {
                viewModel.SelectZoom(1);
                _controls.Move(nameof(StudioViewModel.ZoomScale), 4d);
            }),
            ("moving where the new zoom looks", () =>
            {
                viewModel.SelectZoom(1);
                _controls.Move(nameof(StudioViewModel.ZoomFocusX), 0.25);
            }),
            ("moving the top of the crop, with the zoom selected", () =>
            {
                viewModel.SelectZoom(1);
                _controls.Move(nameof(StudioViewModel.ScreenCropTop), 0.1);
            }),
            ("adding a cut with X", () =>
            {
                viewModel.Scrub(6.8);
                viewModel.Run(StudioShortcutAction.AddCut);
            }),
            ("adding a speed change with R", () =>
            {
                viewModel.Scrub(0.2);
                viewModel.Run(StudioShortcutAction.AddSpeed);
            }),
            ("splitting the scene with S", () =>
            {
                viewModel.Scrub(2);
                viewModel.Run(StudioShortcutAction.SplitScene);
            }),
            ("the side by side layout with 3", () =>
            {
                viewModel.Scrub(2);
                viewModel.Run(StudioShortcutAction.ShowSideBySideLayout);
            }),
            ("moving the camera's share", () =>
            {
                viewModel.Scrub(2);
                _controls.Move(nameof(StudioViewModel.CameraShare), 0.5);
            }),
            ("deleting the first zoom", () =>
            {
                viewModel.SelectZoom(0);
                viewModel.Run(StudioShortcutAction.RemoveSelectedZoom);
            }),
            ("muting", () => _controls.Move(nameof(StudioViewModel.IsMuted), true)),
            ("moving the volume", () => _controls.Move(nameof(StudioViewModel.Volume), 0.35)),
            ("resetting the crop", viewModel.ResetScreenCrop),
        ];

        // Each is one change to the project, with every control handing back what it is then
        // shown. And each is one step to undo: one step back gives the project as it was
        // before, and one step forward the project as it was after.
        var opened = LastProject();
        foreach (var (what, step) in steps)
        {
            var before = LastProject();
            var count = Preview.Updates.Count;
            step();
            Pump();
            Assert.True(
                Preview.Updates.Count == count + 1,
                $"{what}: the project was changed {Preview.Updates.Count - count} times. Handed back last: {string.Join(", ", _controls.HandedBack.TakeLast(4))}");
            var after = LastProject();
            Assert.False(SameContent(before, after), $"{what} changed nothing");

            viewModel.Undo();
            Pump();
            Assert.True(
                Preview.Updates.Count == count + 2 && SameContent(before, LastProject()),
                $"{what}: one step back made {Preview.Updates.Count - count - 1} changes, and the project is {(SameContent(before, LastProject()) ? "as" : "not as")} it was before");
            viewModel.Redo();
            Pump();
            Assert.True(
                Preview.Updates.Count == count + 3 && SameContent(after, LastProject()),
                $"{what}: one step forward made {Preview.Updates.Count - count - 2} changes, and the project is {(SameContent(after, LastProject()) ? "as" : "not as")} it was after");
            Assert.Empty(_controls.OutOfStep());
        }

        // As many steps back as things were done, and then there is none and the project is as it was opened.
        var edited = LastProject();
        for (var undone = 0; undone < steps.Length; undone++)
        {
            Assert.True(viewModel.CanUndo, $"after {undone} of {steps.Length} steps back there is nothing left to undo");
            viewModel.Undo();
            Pump();
        }

        Assert.False(viewModel.CanUndo, $"after {steps.Length} steps back there is still something to undo");
        Assert.True(SameContent(opened, LastProject()), "after every step back the project is not as it was opened");
        Assert.True(viewModel.HasSuggestedZooms);

        // No step back took a step forward away.
        for (var redone = 0; redone < steps.Length; redone++)
        {
            Assert.True(viewModel.CanRedo, $"after {redone} of {steps.Length} steps forward there is nothing left to redo");
            viewModel.Redo();
            Pump();
        }

        Assert.False(viewModel.CanRedo);
        Assert.True(SameContent(edited, LastProject()), "after every step forward the project is not as it was edited");
        Assert.Equal(5 * steps.Length, Preview.Updates.Count);
        Assert.Empty(_controls.OutOfStep());
    }

    // ---- A drag, while the recording plays into the next scene

    [Theory]
    [InlineData(nameof(StudioViewModel.LayoutIndex))]
    [InlineData(nameof(StudioViewModel.CameraBubbleSize))]
    [InlineData(nameof(StudioViewModel.CameraAnchorIndex))]
    [InlineData(nameof(StudioViewModel.CameraOffsetX))]
    [InlineData(nameof(StudioViewModel.CameraOffsetY))]
    [InlineData(nameof(StudioViewModel.CameraSideIndex))]
    [InlineData(nameof(StudioViewModel.CameraShare))]
    [InlineData(nameof(StudioViewModel.SceneEntryIndex))]
    [InlineData(nameof(StudioViewModel.SceneMoveDuration))]
    public async Task WithSomethingHeld_PlayingIntoASceneWithAnotherValue_GoesOnPlaying(string property)
    {
        // The second scene differs from the first in the one value.
        var second = new StudioScene { Start = 4 };
        second = property switch
        {
            nameof(StudioViewModel.SceneEntryIndex) => second with { Transition = second.Transition with { Kind = StudioTransitionKind.Morph } },
            nameof(StudioViewModel.SceneMoveDuration) => second with { Transition = second.Transition with { Duration = 0.8 } },
            nameof(StudioViewModel.LayoutIndex) => second with { Layout = StudioLayout.SideBySide },
            nameof(StudioViewModel.CameraBubbleSize) => second with { Bubble = second.Bubble with { Size = 0.4 } },
            nameof(StudioViewModel.CameraAnchorIndex) => second with { Bubble = second.Bubble with { Anchor = StudioAnchor.TopLeft } },
            nameof(StudioViewModel.CameraOffsetX) => second with { Bubble = second.Bubble with { OffsetX = 0.2 } },
            nameof(StudioViewModel.CameraOffsetY) => second with { Bubble = second.Bubble with { OffsetY = 0.2 } },
            nameof(StudioViewModel.CameraSideIndex) => second with { Split = second.Split with { CameraSide = StudioCameraSide.Leading } },
            _ => second with { Split = second.Split with { CameraFraction = 0.45 } },
        };
        var viewModel = await OpenAsync(CreateProject(project => project with { Scenes = [new StudioScene { Start = 0 }, second] }), _controls);
        viewModel.Scrub(3.5);
        viewModel.TogglePlayback();
        Preview.RaisePosition(3.8);
        Pump();
        Assert.True(viewModel.IsPlaying);

        // A pointer goes down on something that is not the scene's: a slider of another panel,
        // a block on a lane. Then the playhead comes into the second scene.
        viewModel.BeginGesture();
        _controls.HandedBack.Clear();
        Preview.RaisePosition(4.2);
        Pump();

        // The scene's control was shown the second scene's value and handed it back. That is no
        // change to a scene, and only a change to a scene stops playback in the middle of a drag.
        Assert.Equal(1, viewModel.CurrentSceneIndex);
        Assert.Contains(_controls.HandedBack, handed => handed.Property == property);
        Assert.True(viewModel.IsPlaying);
        AssertNothingWasEdited(viewModel, "playing into the second scene");
        viewModel.EndGesture();
    }

    [Fact]
    public async Task ACameraDraggedTowardsAnotherCorner_StaysWhereItWasDropped()
    {
        var viewModel = await OpenAsync(CreateProject(), _controls);
        Assert.Equal((int)StudioAnchor.BottomRight, viewModel.CameraAnchorIndex);

        // Towards the top left, and not into the corner itself: the camera is held to that
        // corner from here on, with a distance from it.
        viewModel.BeginGesture();
        viewModel.MoveBubbleTopLeft(300, 200);
        viewModel.EndGesture();
        Pump();

        // The list of corners was shown the new corner and handed it back. Choosing a corner
        // from that list puts the camera into it; a corner handed back must not.
        Assert.Equal((int)StudioAnchor.TopLeft, viewModel.CameraAnchorIndex);
        Assert.Contains(_controls.HandedBack, handed => handed.Property == nameof(StudioViewModel.CameraAnchorIndex) && Equals(handed.Value, (int)StudioAnchor.TopLeft));
        Assert.True(viewModel.BubbleRect is { } bubble && Math.Abs(bubble.X - 300) < 0.5 && Math.Abs(bubble.Y - 200) < 0.5, $"the camera is at {viewModel.BubbleRect}");
        Assert.Single(Preview.Updates);

        viewModel.Undo();
        Pump();
        Assert.Equal((int)StudioAnchor.BottomRight, viewModel.CameraAnchorIndex);
        Assert.False(viewModel.CanUndo);
        Assert.True(viewModel.CanRedo);
    }

    // ---- What a control is asked for

    [Fact]
    public async Task WhatTheUserAsksOfAControl_ReachesTheProject_AsOneEdit()
    {
        var viewModel = await OpenAsync(CreateEditedProject(withLabeledAudio: true), _controls);
        foreach (var binding in _controls.Bindings)
        {
            if (binding.Property is nameof(StudioViewModel.HasError) or nameof(StudioViewModel.IsAudioExportedOpen)
                or nameof(StudioViewModel.NarrationMuted) or nameof(StudioViewModel.NarrationVolume)
                or nameof(StudioViewModel.IsPlanExpanded) or nameof(StudioViewModel.ShowBothPanes) or nameof(StudioViewModel.IsHighlightLaneShown)
                || IsMediaOverlayControl(binding.Property)
                || binding.Property.StartsWith("SelectedHighlight", StringComparison.Ordinal))
            {
                // Message bars, view toggles, highlights and selected narration have separate tests.
                continue;
            }

            if ((binding.Property.StartsWith("Voice", StringComparison.Ordinal) ||
                 binding.Property.StartsWith("Computer", StringComparison.Ordinal)) && viewModel.IsMuted)
                viewModel.IsMuted = false;
            Select(viewModel, binding.Property);
            Pump();
            var before = Preview.Updates.Count;
            switch (_controls.Shown(binding))
            {
                case double shown:
                    // A tenth of the slider's way, upwards while there is room.
                    var tenth = (binding.Maximum!.Value - binding.Minimum!.Value) / 10;
                    var asked = Math.Round(shown + tenth <= binding.Maximum.Value ? shown + tenth : shown - tenth, 6);
                    if (binding.Property is nameof(StudioViewModel.PointerSizePosition))
                    {
                        // The pointer size slider stops at whole positions, as the real one does.
                        asked = Math.Round(asked);
                    }
                    _controls.Move(binding, asked);
                    Pump();
                    Assert.True(
                        _controls.Shown(binding) is double now && Math.Abs(now - asked) < 1e-6,
                        $"{binding} was moved from {shown} to {asked} and is {_controls.Shown(binding)}");
                    break;

                case bool shown:
                    _controls.Move(binding, !shown);
                    Pump();
                    Assert.True(Equals(_controls.Shown(binding), !shown), $"{binding} was switched from {shown} and still is");
                    break;

                case int shown:
                    // Another choice of the list. Not every choice is one the editor makes: a
                    // speed that would leave too little video is refused. One of them is.
                    var taken = false;
                    for (var choice = 0; choice < 8 && !taken; choice++)
                    {
                        if (choice != shown)
                        {
                            _controls.Move(binding, choice);
                            Pump();
                            taken = Equals(_controls.Shown(binding), choice);
                        }
                    }

                    Assert.True(taken, $"{binding} shows {shown}, and no other choice was taken");
                    break;
            }

            // Keeping a project is written at once. Neither choosing a speech model nor
            // choosing what to listen to edits the composition.
            var edits = binding.Property is nameof(StudioViewModel.KeepsProject)
                or nameof(StudioViewModel.SelectedCaptionModelIndex) or nameof(StudioViewModel.CaptionInputIndex) ? 0 : 1;
            Assert.True(
                Preview.Updates.Count == before + edits,
                $"{binding}: {Preview.Updates.Count - before} edits, where {edits} was asked for");
            Assert.Empty(_controls.OutOfStep());
        }
    }

    [Fact]
    public async Task TheHighlightBar_ShowsTheSelectedHighlight_AndEachChangeToItIsOneEdit()
    {
        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        Assert.True(await viewModel.AddHighlightAsync(new StudioHighlightRange(1, 3), "Intro"));
        Pump();

        // The bar was shown the new highlight and handed it back, which edits nothing.
        Assert.Equal("Intro", viewModel.SelectedHighlightName);
        Assert.Empty(_controls.OutOfStep());
        var before = Preview.Updates.Count;

        _controls.Move(nameof(StudioViewModel.SelectedHighlightName), "Opening");
        Pump();
        _controls.Move(nameof(StudioViewModel.SelectedHighlightIn), 1.5);
        Pump();
        _controls.Move(nameof(StudioViewModel.SelectedHighlightOut), 2.5);
        Pump();
        Assert.Equal(before + 3, Preview.Updates.Count);
        Assert.Equal("Opening", viewModel.SelectedHighlightName);
        Assert.Equal(1.5, viewModel.SelectedHighlightIn, 6);
        Assert.Equal(2.5, viewModel.SelectedHighlightOut, 6);

        // A blank name is refused, and the box is shown the name again.
        _controls.Move(nameof(StudioViewModel.SelectedHighlightName), "   ");
        Pump();
        Assert.Equal(before + 3, Preview.Updates.Count);
        Assert.Equal("Opening", _controls.Held(_controls.Find(nameof(StudioViewModel.SelectedHighlightName))));
        Assert.Empty(_controls.OutOfStep());

        viewModel.Undo();
        Pump();
        Assert.Equal(3, viewModel.SelectedHighlightOut, 6);
        Assert.Equal("Opening", viewModel.SelectedHighlightName);
        Assert.Empty(_controls.OutOfStep());
    }

    [Fact]
    public async Task AClickedInspectorChoice_HandsBackNoChoiceAndThenTheChoice_WhichIsOneEdit()
    {
        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        var groups = _controls.Bindings.Where(binding => binding.Control == "StudioSegmented"
            || binding.Property is nameof(StudioViewModel.LayoutIndex) or nameof(StudioViewModel.CameraShapeIndex)
                or nameof(StudioViewModel.BackgroundStyleIndex) or nameof(StudioViewModel.ClickStyleIndex)).ToArray();
        Assert.Equal(17, groups.Length);

        foreach (var group in groups)
        {
            Select(viewModel, group.Property);
            Pump();
            var shown = (int)_controls.Shown(group)!;
            var before = Preview.Updates.Count;
            var taken = false;
            for (var choice = 0; choice < 8 && !taken; choice++)
            {
                if (choice == shown)
                {
                    continue;
                }

                // A choice can hand back no choice first, as its items are rebuilt or its
                // template is applied. Then the choice that was clicked.
                _controls.Move(group, -1);
                _controls.Move(group, choice);
                Pump();
                taken = Equals(_controls.Shown(group), choice);
                Assert.True(
                    Equals(_controls.Held(group), _controls.Shown(group)),
                    $"{group} holds {_controls.Held(group)} after a click on {choice}, and the view model has {_controls.Shown(group)}");
            }

            Assert.True(taken, $"{group} shows {shown}, and no other choice was taken");
            Assert.True(Preview.Updates.Count == before + 1, $"{group}: a click made {Preview.Updates.Count - before} edits");
            Assert.Empty(_controls.OutOfStep());
        }
    }

    [Fact]
    public async Task ACropEdgeAskedPastWhereItStops_IsPutBackOnItsSlider()
    {
        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        var left = _controls.Find(nameof(StudioViewModel.ScreenCropLeft));

        // 40% is off the right, and a twentieth of the picture has to stay: the left edge stops at 55%.
        _controls.Move(left, 0.9);
        Pump();
        Assert.Equal(0.55, viewModel.ScreenCropLeft, Precision);
        Assert.Equal(0.55, (double)_controls.Held(left)!, Precision);
        Assert.Single(Preview.Updates);

        // Asked for more where it has stopped, the edge stays, and nothing tells the slider:
        // nothing changed. So it is told a moment later what the edge is.
        _controls.Move(left, 0.9);
        Assert.Equal(0.55, viewModel.ScreenCropLeft, Precision);
        Assert.Equal(0.9, _controls.Held(left));
        Pump();
        Assert.Equal(0.55, (double)_controls.Held(left)!, Precision);
        Assert.Single(Preview.Updates);
        Assert.Empty(_controls.OutOfStep());
    }

    [Fact]
    public async Task TheMessageBarsCloseButton_TakesTheMessageAway()
    {
        var viewModel = await OpenAsync(CreateProject(), _controls);
        viewModel.ShowError("The video could not be saved.");
        Assert.True(viewModel.HasError);
        Assert.Equal(true, _controls.Held(_controls.Find(nameof(StudioViewModel.HasError))));

        _controls.Move(nameof(StudioViewModel.HasError), false);

        Assert.False(viewModel.HasError);
        Assert.Equal(string.Empty, viewModel.ErrorMessage);
        AssertNothingWasEdited(viewModel, "closing the message bar");
    }

    [Fact]
    public async Task TheAudioExportedBarsCloseButton_TakesItAway_AndEditsNothing()
    {
        var viewModel = await OpenAsync(CreateProject(), _controls);
        Directory.CreateDirectory(VideosFolder);
        viewModel.ChooseAudioExportFile = (folder, name, _) => Task.FromResult<string?>(Path.Combine(folder, name));
        var export = viewModel.ExportAudioAsync();
        for (var turns = 0; turns < 200 && !export.IsCompleted; turns++)
        {
            Pump();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Equal(StudioExportOutcome.Exported, await export);
        Pump();
        Assert.Equal(true, _controls.Held(_controls.Find(nameof(StudioViewModel.IsAudioExportedOpen))));

        _controls.Move(nameof(StudioViewModel.IsAudioExportedOpen), false);

        Assert.False(viewModel.IsAudioExportedOpen);
        Assert.Equal(string.Empty, viewModel.AudioExportedMessage);
        AssertNothingWasEdited(viewModel, "closing the audio exported bar");
    }

    [Fact]
    public async Task AListThatHoldsNoChoiceWhileItIsBuilt_ChangesNothing_AndIsToldItsChoiceAgain()
    {
        var viewModel = await OpenAsync(CreateEditedProject(), _controls);
        viewModel.ShowScene(1);
        Pump();
        var lists = _controls.Bindings.Where(binding => _controls.Shown(binding) is int).ToArray();
        Assert.NotEmpty(lists);

        foreach (var list in lists.Where(binding => !IsMediaOverlayControl(binding.Property)))
        {
            // What is selected decides what a list has to show, and one thing is selected at a time.
            if (list.Property.StartsWith("Annotation", StringComparison.Ordinal))
            {
                Select(viewModel, list.Property);
            }
            Pump();
            var shown = (int)_controls.Shown(list)!;
            Assert.True(shown >= 0, $"{list} has no choice to show in this project");

            // A list has no choice until its items are there, and says so through its binding.
            _controls.Move(list, -1);
            Assert.Equal(shown, _controls.Shown(list));
            Assert.Equal(-1, _controls.Held(list));

            // A moment later it is told what the choice is.
            Pump();
            Assert.Equal(shown, _controls.Held(list));
        }

        AssertNothingWasEdited(viewModel, "lists being built");
    }

    // ---- Helpers

    /// <summary>Nothing reached the project: the preview was handed no new one, and there is nothing to undo.</summary>
    private void AssertNothingWasEdited(StudioViewModel viewModel, string after)
    {
        Assert.True(Preview.Updates.Count == 0, $"after {after} the project was changed {Preview.Updates.Count} times. Handed back last: {string.Join(", ", _controls.HandedBack.TakeLast(4))}");
        Assert.False(viewModel.CanUndo, $"after {after} there is something to undo");
        Assert.False(viewModel.CanRedo, $"after {after} there is something to redo");
    }

    /// <summary>The project as the editor last handed it to the preview.</summary>
    private StudioProject LastProject() => Preview.Updates.Count > 0 ? Preview.Updates[^1] : Preview.OpenedWith!;

    /// <summary>Whether two projects hold the same of everything that an edit can change.</summary>
    private static bool SameContent(StudioProject one, StudioProject other) =>
        StudioEditableState.From(one).ContentEquals(StudioEditableState.From(other));

    /// <summary>
    /// A control of an image or a video overlay only. Those are in timeline projects, and this
    /// recording is a legacy one: the editor's own tests hold what these controls ask of it.
    /// </summary>
    private static bool IsMediaOverlayControl(string property) =>
        property is nameof(StudioViewModel.AnnotationMediaOpacity) or nameof(StudioViewModel.AnnotationMediaStartPosition)
            or nameof(StudioViewModel.AnnotationMediaLoopIndex);

    /// <summary>Selects what a control edits: the first zoom or the speed change, and for a scene's controls the second scene.</summary>
    private static void Select(StudioViewModel viewModel, string property)
    {
        if (property.StartsWith("Zoom", StringComparison.Ordinal))
        {
            viewModel.SelectZoom(0);
        }
        else if (property.StartsWith("Speed", StringComparison.Ordinal))
        {
            viewModel.SelectSpeed(0);
        }
        else if (property.StartsWith("Annotation", StringComparison.Ordinal))
        {
            viewModel.SelectAnnotation(property switch
            {
                nameof(StudioViewModel.AnnotationLensZoom) or nameof(StudioViewModel.AnnotationLensDiameter) or nameof(StudioViewModel.AnnotationGlassOptics) => 1,
                nameof(StudioViewModel.AnnotationStarPoints) or nameof(StudioViewModel.AnnotationStarInnerRatio) => 2,
                nameof(StudioViewModel.AnnotationPolygonSides) => 3,
                nameof(StudioViewModel.AnnotationFillOpacity) => 4,
                nameof(StudioViewModel.AnnotationPointerStyleIndex) => 5,
                nameof(StudioViewModel.AnnotationArrowBend) => 7,
                nameof(StudioViewModel.AnnotationSpotlightShapeIndex)
                    or nameof(StudioViewModel.AnnotationSpotlightColor)
                    or nameof(StudioViewModel.AnnotationSpotlightOpacity)
                    or nameof(StudioViewModel.AnnotationSpotlightOpacityText)
                    or nameof(StudioViewModel.AnnotationSpotlightIncludeBackground) => 8,
                _ => 0,
            });
        }
        else if (property.StartsWith("Scene", StringComparison.Ordinal) && viewModel.CurrentSceneIndex != 1)
        {
            viewModel.ShowScene(1);
        }
    }

    /// <summary>A point of the screen as a place in a crop, and back, as the editor works it out.</summary>
    private static double ThroughTheCrop(double point, double cropStart, double cropLength) =>
        cropStart + (((point - cropStart) / cropLength) * cropLength);

    /// <summary>
    /// A recording with everything in it that a control can show: a cropped screen, two zooms,
    /// one of them a suggestion that looks below the crop, a cut, a speed change, and three
    /// scenes of which the second differs from the first in all a scene holds.
    /// </summary>
    private string CreateEditedProject(bool withLabeledAudio = false) => CreateProject(project => project with
    {
        Sources = withLabeledAudio ? project.Sources with
        {
            Screen = project.Sources.Screen with
            {
                ExtensionData = new() { ["audioTracks"] = System.Text.Json.JsonSerializer.SerializeToElement(new[] { "microphone", "system" }) },
            },
        } : project.Sources,
        Screen = project.Screen with
        {
            Crop = new StudioRect(CropLeft, CropTop, CropWidth, CropHeight),
        },
        Scenes =
        [
            new StudioScene { Start = 0, Layout = StudioLayout.Bubble },
            new StudioScene
            {
                Start = 4,
                Layout = StudioLayout.SideBySide,
                Bubble = new StudioBubble { Anchor = StudioAnchor.TopLeft, Size = 0.4, OffsetX = 0.1, OffsetY = 0.05 },
                Split = new StudioSplit { CameraSide = StudioCameraSide.Leading, CameraFraction = 0.45 },
                Transition = new StudioTransition { Kind = StudioTransitionKind.Morph, Duration = 0.8 },
            },
            new StudioScene { Start = 7, Layout = StudioLayout.Camera },
        ],
        Zooms =
        [
            new StudioZoom { Start = 1, End = 3, Scale = 2, Focus = new StudioZoomFocus { X = ZoomX, Y = ZoomY } },
            new StudioZoom { Start = 5, End = 6.5, Scale = 3, Focus = new StudioZoomFocus { X = 0.3, Y = 0.6 }, Origin = StudioZoomOrigin.Auto },
        ],
        Edits = project.Edits with
        {
            Cuts = [new StudioTimeRange { Start = 8.5, End = 9.2 }],
            Speed = [new StudioSpeedRange { Start = 3.2, End = 3.9, Rate = 2 }],
        },
        Overlays = project.Overlays with
        {
            Annotations =
            [
                new StudioAnnotation { Id = "a", Kind = StudioAnnotationKinds.Callout, Start = 2, End = 4, X = 0.4, Y = 0.4, OffsetX = 0.1, OffsetY = 0.1, Text = "Note" },
                new StudioAnnotation { Id = "lens", Kind = StudioAnnotationKinds.Magnify, Start = 2, End = 4 },
                new StudioAnnotation { Id = "star", Kind = StudioAnnotationKinds.Star, Start = 2, End = 4 },
                new StudioAnnotation { Id = "polygon", Kind = StudioAnnotationKinds.Polygon, Start = 2, End = 4 },
                new StudioAnnotation { Id = "title", Kind = StudioAnnotationKinds.Text, Start = 2, End = 4, Text = "Title" },
                new StudioAnnotation { Id = "pointer", Kind = StudioAnnotationKinds.Pointer, Start = 2, End = 4, PointerStyle = StudioPointerStyle.Hand },
                new StudioAnnotation { Id = "line", Kind = StudioAnnotationKinds.Line, Start = 2, End = 4 },
                new StudioAnnotation { Id = "arrow", Kind = StudioAnnotationKinds.Arrow, Start = 2, End = 4 },
                new StudioAnnotation { Id = "spotlight", Kind = StudioAnnotationKinds.Spotlight, Start = 0, End = 4 },
            ],
        },
    });

    /// <summary>
    /// A project as no editor writes it: every number that a slider shows is outside what its
    /// slider can show. It is what a project written by hand, or by another version, can hold.
    /// Its background is another one than "Show background" brings back.
    /// </summary>
    private string CreateProjectOutOfRange() => CreateProject(project => project with
    {
        Canvas = project.Canvas with
        {
            Padding = 0.9,
            Background = new StudioBackground { Style = StudioBackgroundStyle.Solid, Preset = "ink", Primary = "#1C1C1E", Secondary = null },
        },
        Screen = project.Screen with { CornerRadius = 0.5, Shadow = 1.7 },
        Camera = project.Camera with { CornerRadius = 0.9, BorderWidth = 0.5, Shadow = -0.4 },
        Scenes =
        [
            new StudioScene { Start = 0 },
            new StudioScene
            {
                Start = 4,
                Bubble = new StudioBubble { Size = 0.9, OffsetX = 1.6, OffsetY = -1.6 },
                Split = new StudioSplit { CameraFraction = 0.9 },
                Transition = new StudioTransition { Kind = StudioTransitionKind.Morph, Duration = 5 },
            },
        ],
        Zooms =
        [
            new StudioZoom { Start = 1, End = 3, Scale = 7, Focus = new StudioZoomFocus { X = 1.4, Y = -0.3 }, EaseIn = 9, EaseOut = 9 },
        ],
        Overlays = project.Overlays with
        {
            Annotations = [new StudioAnnotation { Id = "a", Kind = StudioAnnotationKinds.Arrow, Start = 1, End = 3, X = -1, Y = 1.5, OffsetX = 5, OffsetY = -5, Scale = 9, Rotation = 450 }],
        },
        Audio = project.Audio with { Volume = 3 },
    });
}
