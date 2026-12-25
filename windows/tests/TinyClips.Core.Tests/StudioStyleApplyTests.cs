using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>Applying a style to a project in the editor: one undo step, and only looks change.</summary>
public sealed class StudioStyleApplyTests
{
    private static readonly StudioStyle Loud = new()
    {
        Canvas = new StudioStyleCanvas
        {
            Aspect = StudioCanvasAspect.Square,
            Padding = 0.3,
            Background = new StudioStyleBackground { Style = StudioBackgroundStyle.Solid, Primary = "#AA0000", Secondary = null },
            MarkDefaults = new StudioMarkDefaults { Arrow = new StudioArrowMarkDefaults { Fill = "#FF0000" } },
        },
        Screen = new StudioStyleScreen { CornerRadius = 0.09, Shadow = 0.9 },
        Camera = new StudioStyleCamera { Shape = StudioCameraShape.Rectangle, BorderWidth = 0.015, BorderColor = "#00FF00" },
        Clicks = new StudioStyleClicks { Color = "#FFFF00", Size = 60, Style = StudioClickStyle.Burst },
        Pointer = new StudioStylePointer { Size = 1.5, Smoothing = 0.8, HideWhenIdle = true, IdleDelay = 4, ClickBounce = true, ClickBounceStyle = StudioClickBounceStyle.Spring, ClickBounceAmount = 0.6 },
        Captions = new StudioStyleCaptions { Size = StudioCaptionSize.Large, Position = StudioCaptionPosition.Top, Appearance = StudioCaptionAppearance.BoldImpact },
    };

    [Fact]
    public void AStyleIsOneUndoStep_WithoutTheFrame_AndRedoAppliesItAgain()
    {
        var model = Model();

        var result = model.ApplyStyle(Loud);

        Assert.True(result.Changed);
        Assert.Equal(StudioStyleSections.Default, result.Applied);
        Assert.Empty(result.Skipped);
        AssertLoud(model.Project);
        Assert.Equal((StudioCanvasAspect.Landscape16X9, 0.1), (model.Project.Canvas.Aspect, model.Project.Canvas.Padding));
        Assert.True(model.CanUndo);

        model.Undo();

        Assert.False(model.CanUndo);
        Assert.Equal(("#102030", 0.01), (model.Project.Canvas.Background.Primary, model.Project.Screen.CornerRadius));
        Assert.Null(model.Project.Canvas.MarkDefaults);
        Assert.Equal(StudioCaptionPosition.Bottom, model.Project.Overlays.Captions.Position);
        Assert.Equal(CursorLook(new StudioCursorOverlay { Enabled = false }), CursorLook(model.Project.Overlays.Cursor));

        model.Redo();

        AssertLoud(model.Project);
        Assert.False(model.CanRedo);
    }

    [Fact]
    public void TheFrameIsCopiedOnlyWhenAskedFor_AndNeverTheCanvasSize()
    {
        var model = Model();

        var result = model.ApplyStyle(Loud, [StudioStyleSection.Frame]);

        Assert.Equal([StudioStyleSection.Frame], result.Applied);
        Assert.Equal((StudioCanvasAspect.Square, 0.3), (model.Project.Canvas.Aspect, model.Project.Canvas.Padding));
        Assert.Equal(new StudioCanvasDimensions(1280, 720), model.Project.Canvas.Size);
        Assert.Equal("#102030", model.Project.Canvas.Background.Primary);
    }

    [Fact]
    public void ASectionIsReportedOnceInTheDocumentedOrder()
    {
        var model = Model();

        var result = model.ApplyStyle(Loud, [StudioStyleSection.Captions, StudioStyleSection.Screen, StudioStyleSection.Screen]);

        Assert.Equal([StudioStyleSection.Screen, StudioStyleSection.Captions], result.Applied);
        Assert.Equal(0.09, model.Project.Screen.CornerRadius);
        Assert.Equal("#102030", model.Project.Canvas.Background.Primary);
        Assert.Equal(StudioCameraShape.Circle, model.Project.Camera.Shape);
    }

    [Fact]
    public void ApplyingWhatTheProjectAlreadyLooksLike_IsNotAnEditAndHasNoUndoStep()
    {
        var model = Model();

        var result = model.ApplyStyle(model.CurrentStyle, StudioStyleSections.All);

        Assert.False(result.Changed);
        Assert.Equal(StudioStyleSections.All, result.Applied);
        Assert.False(model.CanUndo);
    }

    [Fact]
    public void TheSameStyleAgain_ChangesNothingAndAddsNoUndoStep()
    {
        var model = Model();
        Assert.True(model.ApplyStyle(Loud).Changed);

        var again = model.ApplyStyle(Loud);

        Assert.False(again.Changed);
        model.Undo();
        Assert.False(model.CanUndo);
    }

    [Fact]
    public void ABackgroundAlwaysLetsGoOfThePreset()
    {
        var model = Model(new StudioBackground { Style = StudioBackgroundStyle.Solid, Preset = "coral", Primary = "#FF7A6B", Secondary = null });

        var result = model.ApplyStyle(new StudioStyle
        {
            Canvas = new StudioStyleCanvas { Background = new StudioStyleBackground { Style = StudioBackgroundStyle.Solid, Primary = "#FF7A6B", Secondary = null } },
        }, [StudioStyleSection.Background]);

        Assert.True(result.Changed);
        Assert.Null(model.Project.Canvas.Background.Preset);
    }

    [Fact]
    public void NothingButLooksChanges_EvenWithEverySection()
    {
        var model = Model();
        var before = model.Project;

        model.ApplyStyle(Loud, StudioStyleSections.All);

        var after = model.Project;
        Assert.Equal(before.Canvas.Size, after.Canvas.Size);
        Assert.Same(before.Screen.Crop, after.Screen.Crop);
        Assert.Same(before.Camera.Crop, after.Camera.Crop);
        Assert.Same(before.Overlays.Annotations, after.Overlays.Annotations);
        Assert.Same(before.Captions, after.Captions);
        Assert.Same(before.Scenes, after.Scenes);
        Assert.Same(before.Zooms, after.Zooms);
        Assert.Same(before.Edits, after.Edits);
        Assert.Same(before.Audio, after.Audio);
        Assert.False(after.Overlays.Clicks.Enabled);
        Assert.False(after.Overlays.Cursor.Enabled);
        Assert.True(after.Overlays.Captions.Enabled);
        Assert.Equal(before.Overlays.Branding, after.Overlays.Branding);
    }

    [Fact]
    public void ThePointerTakesTheStylesLook_ButKeepsWhetherItIsShown_AndTheProjectsLookIsCaptured()
    {
        var model = Model();

        var result = model.ApplyStyle(Loud, [StudioStyleSection.Pointer]);

        Assert.True(result.Changed);
        Assert.Equal([StudioStyleSection.Pointer], result.Applied);
        Assert.Equal(
            CursorLook(new StudioCursorOverlay { Enabled = false, Size = 1.5, Smoothing = 0.8, HideWhenIdle = true, IdleDelay = 4, ClickBounce = true, ClickBounceStyle = StudioClickBounceStyle.Spring, ClickBounceAmount = 0.6 }),
            CursorLook(model.Project.Overlays.Cursor));
        Assert.Equal(0.01, model.Project.Screen.CornerRadius);
        Assert.Equal(Loud.Pointer, model.CurrentStyle.Pointer);
        Assert.Equal(Loud.Pointer, StudioStyle.FromProject(model.Project).Pointer);

        model.ApplyStyle(new StudioStyle(), [StudioStyleSection.Pointer]);

        Assert.Equal(CursorLook(new StudioCursorOverlay { Enabled = false }), CursorLook(model.Project.Overlays.Cursor));
        Assert.Null(model.Project.Overlays.Cursor.ClickBounceAmount);
    }

    [Fact]
    public void AnImageBackgroundIsLeftAlone_WithTheReasonGiven_AndTheRestStillApplies()
    {
        var model = Model(new StudioBackground { Style = StudioBackgroundStyle.Image, Image = "background.png", Primary = "#336699", Secondary = null });
        var before = model.Project.Canvas.Background;

        var result = model.ApplyStyle(Loud);

        Assert.Equal([new StudioStyleSkip(StudioStyleSection.Background, StudioStyleSkipReasons.Image)], result.Skipped);
        Assert.DoesNotContain(StudioStyleSection.Background, result.Applied);
        Assert.Same(before, model.Project.Canvas.Background);
        Assert.Equal(0.09, model.Project.Screen.CornerRadius);
        Assert.True(result.Changed);
    }

    [Fact]
    public void AnImageBackgroundAloneIsAnUnchangedProject()
    {
        var model = Model(new StudioBackground { Style = StudioBackgroundStyle.Image, Image = "background.png", Primary = "#336699", Secondary = null });

        var result = model.ApplyStyle(Loud, [StudioStyleSection.Background]);

        Assert.False(result.Changed);
        Assert.Empty(result.Applied);
        Assert.Equal(StudioStyleSkipReasons.Image, Assert.Single(result.Skipped).Reason);
        Assert.False(model.CanUndo);
    }

    [Fact]
    public void AStyleWithoutMarkDefaults_ClearsTheOnesTheProjectHas()
    {
        var model = Model();
        model.ApplyStyle(Loud, [StudioStyleSection.Marks]);
        Assert.Equal("#FF0000", model.Project.Canvas.MarkDefaults!.Arrow!.Fill);

        var result = model.ApplyStyle(new StudioStyle(), [StudioStyleSection.Marks]);

        Assert.True(result.Changed);
        Assert.Null(model.Project.Canvas.MarkDefaults);
    }

    [Fact]
    public void WhatAProjectLooksLikeCanBeCopiedToAnother_AnImageBecomingItsColors()
    {
        var source = Model(new StudioBackground { Style = StudioBackgroundStyle.Image, Image = "background.png", Primary = "#336699", Secondary = "#99CC33" });
        source.ApplyStyle(Loud, [StudioStyleSection.Screen, StudioStyleSection.Camera, StudioStyleSection.Marks, StudioStyleSection.Clicks, StudioStyleSection.Captions]);
        var style = source.CurrentStyle;

        Assert.Equal(StudioBackgroundStyle.Gradient, style.Canvas.Background.Style);
        Assert.Equal(("#336699", "#99CC33"), (style.Canvas.Background.Primary, style.Canvas.Background.Secondary));

        var target = Model();
        target.ApplyStyle(style, StudioStyleSections.All);

        Assert.True(target.CurrentStyle.ContentEquals(style));
    }

    [Fact]
    public void AStyleOutsideTheRangesWritesClampedValues_AndAnUnusableNumberTakesTheDefault()
    {
        var model = Model();
        var wild = new StudioStyle
        {
            Canvas = new StudioStyleCanvas
            {
                Padding = 9,
                Background = new StudioStyleBackground { Style = StudioBackgroundStyle.Gradient, Primary = "#112233", Secondary = "#445566", GradientDirectionDegrees = 720 },
            },
            Screen = new StudioStyleScreen { CornerRadius = 4, Shadow = -2 },
            Camera = new StudioStyleCamera { CornerRadius = 8, BorderWidth = 5, Shadow = 3 },
            Clicks = new StudioStyleClicks { Size = 5000, StrokeWidth = 0, Opacity = 0, Duration = double.NaN },
            Pointer = new StudioStylePointer { Size = 50, Smoothing = -1, IdleDelay = double.PositiveInfinity, ClickBounceAmount = 3 },
        };

        var result = model.ApplyStyle(wild, StudioStyleSections.All);

        Assert.True(result.Changed);
        var project = model.Project;
        Assert.Equal(0.4, project.Canvas.Padding);
        Assert.Equal(360, project.Canvas.Background.GradientDirectionDegrees);
        Assert.Equal((0.2, 0d), (project.Screen.CornerRadius, project.Screen.Shadow));
        Assert.Equal((0.5, 0.02, 1d), (project.Camera.CornerRadius, project.Camera.BorderWidth, project.Camera.Shadow));
        Assert.Equal((200d, 1d, 0.1), (project.Overlays.Clicks.Size, project.Overlays.Clicks.StrokeWidth, project.Overlays.Clicks.Opacity));
        Assert.Equal(new StudioClickOverlay().Duration, project.Overlays.Clicks.Duration);
        Assert.Equal((10d, 0d, 2d, (double?)0.8), (project.Overlays.Cursor.Size, project.Overlays.Cursor.Smoothing, project.Overlays.Cursor.IdleDelay, project.Overlays.Cursor.ClickBounceAmount));

        var low = Model();
        low.ApplyStyle(new StudioStyle { Clicks = new StudioStyleClicks { Size = 1, Duration = 0.01 } }, [StudioStyleSection.Clicks]);
        Assert.Equal((StudioStyleDraft.ClickSizeMinimum, StudioStyleDraft.ClickDurationMinimum), (low.Project.Overlays.Clicks.Size, low.Project.Overlays.Clicks.Duration));
        Assert.Equal((10d, 0.1), (StudioStyleDraft.ClickSizeMinimum, StudioStyleDraft.ClickDurationMinimum));
        Assert.Equal(2d, StudioStyleDraft.ClickDurationMaximum);
    }

    private static (bool, double, double, bool, double, bool, StudioClickBounceStyle, double) CursorLook(StudioCursorOverlay cursor) =>
        (cursor.Enabled, cursor.Size, cursor.Smoothing, cursor.HideWhenIdle, cursor.IdleDelay, cursor.ClickBounce, cursor.ClickBounceStyle, cursor.ResolvedClickBounceAmount);

    private static void AssertLoud(StudioProject project)
    {
        Assert.Equal((StudioBackgroundStyle.Solid, "#AA0000", (string?)null, (string?)null), (project.Canvas.Background.Style, project.Canvas.Background.Primary, project.Canvas.Background.Secondary, project.Canvas.Background.Preset));
        Assert.Equal((0.09, 0.9), (project.Screen.CornerRadius, project.Screen.Shadow));
        Assert.Equal((StudioCameraShape.Rectangle, 0.015, "#00FF00"), (project.Camera.Shape, project.Camera.BorderWidth, project.Camera.BorderColor));
        Assert.Equal("#FF0000", project.Canvas.MarkDefaults!.Arrow!.Fill);
        Assert.Equal(("#FFFF00", 60d, StudioClickStyle.Burst), (project.Overlays.Clicks.Color, project.Overlays.Clicks.Size, project.Overlays.Clicks.Style));
        Assert.Equal((false, 1.5, true, StudioClickBounceStyle.Spring), (project.Overlays.Cursor.Enabled, project.Overlays.Cursor.Size, project.Overlays.Cursor.ClickBounce, project.Overlays.Cursor.ClickBounceStyle));
        Assert.Equal((StudioCaptionSize.Large, StudioCaptionPosition.Top, StudioCaptionAppearance.BoldImpact), (project.Overlays.Captions.Size, project.Overlays.Captions.Position, project.Overlays.Captions.Appearance));
    }

    private static StudioEditorModel Model(StudioBackground? background = null) =>
        new(new StudioProject
        {
            Id = "p",
            Sources = new StudioSources { Screen = new StudioScreenSource { Width = 1920, Height = 1080, Duration = 60 } },
            Canvas = new StudioCanvas
            {
                Size = new StudioCanvasDimensions(1280, 720),
                Aspect = StudioCanvasAspect.Landscape16X9,
                Padding = 0.1,
                Background = background ?? new StudioBackground { Style = StudioBackgroundStyle.Solid, Preset = null, Primary = "#102030", Secondary = null },
            },
            Screen = new StudioScreenStyle { CornerRadius = 0.01, Shadow = 0.2, Crop = new StudioRect(0.1, 0.1, 0.5, 0.5) },
            Camera = new StudioCameraStyle { Crop = new StudioRect(0.2, 0.2, 0.4, 0.4) },
            Scenes = [new StudioScene { Layout = StudioLayout.Screen }],
            Zooms = [new StudioZoom { Start = 1, End = 3 }],
            Captions = new StudioCaptions { Cues = [new StudioCaptionCue { Id = "c", Start = 1, End = 2, Text = "Hello" }] },
            Overlays = new StudioOverlays
            {
                Clicks = new StudioClickOverlay { Enabled = false },
                Cursor = new StudioCursorOverlay { Enabled = false },
                Captions = new StudioCaptionOverlay { Enabled = true },
                Annotations = [new StudioAnnotation { Id = "a" }],
            },
        });
}
