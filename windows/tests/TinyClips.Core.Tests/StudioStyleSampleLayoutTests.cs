using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

public sealed class StudioStyleSampleLayoutTests
{
    private static StudioAnnotationBox Box(StudioResolvedAnnotation resolved, double width, double height) =>
        StudioAnnotationGeometry.LayoutBox(resolved, 100, 30, width, height);

    [Fact]
    public void TheCardAndTheCameraAreWhatTheLayoutResolverGivesForTheSameValues()
    {
        var style = new StudioStyle
        {
            Canvas = new StudioStyleCanvas { Aspect = StudioCanvasAspect.Portrait9X16, Padding = 0.1 },
            Screen = new StudioStyleScreen { CornerRadius = 0.05, Shadow = 0.8 },
            Camera = new StudioStyleCamera { Shape = StudioCameraShape.Squircle, CornerRadius = 0.3, BorderWidth = 0.01, Shadow = 0.6 },
        };

        var sample = StudioStyleSampleLayout.Compute(style, Box);

        var project = StudioStyleApplier.Apply(
            new StudioProject
            {
                Sources = new StudioSources
                {
                    Screen = new StudioScreenSource { Width = 1920, Height = 1080, Duration = 10 },
                    Camera = new StudioCameraSource { Width = 1280, Height = 720, Duration = 10 },
                },
            },
            style,
            StudioStyleSections.All).Project;
        var size = StudioCanvasMath.NaturalSize(project);
        var frame = StudioLayoutResolver.Resolve(project, 5, size.Width, size.Height);

        Assert.Equal(size.Width, sample.CanvasWidth);
        Assert.Equal(size.Height, sample.CanvasHeight);
        Assert.True(sample.CanvasHeight > sample.CanvasWidth);
        Assert.Equal(frame.Screen, sample.Screen);
        Assert.Equal(frame.Camera, sample.Camera);
    }

    [Fact]
    public void MarksTakeTheColorsOfTheDraft()
    {
        var style = new StudioStyle
        {
            Canvas = new StudioStyleCanvas
            {
                MarkDefaults = new StudioMarkDefaults
                {
                    Arrow = new() { Fill = "#112233" },
                    Callout = new() { Fill = "#445566", TextColor = "#778899" },
                    Text = new() { Fill = "#AABBCC", TextColor = "#DDEEFF", FillOpacity = 0.5 },
                    Shape = new() { Fill = "#010203", ShapeFill = "#040506", ShapeFillOpacity = 0.25 },
                },
            },
        };

        var sample = StudioStyleSampleLayout.Compute(style, Box);

        Assert.Equal("#112233", sample.Arrow!.Resolved.Fill);
        Assert.Equal("#445566", sample.Callout!.Resolved.Fill);
        Assert.Equal("#778899", sample.Callout.Resolved.TextColor);
        Assert.NotNull(sample.Callout.Box);
        Assert.Equal("#AABBCC", sample.Text!.Resolved.Fill);
        Assert.Equal(0.5, sample.Text.Resolved.FillOpacity, 3);
        Assert.Equal("#010203", sample.Shape!.Resolved.Fill);
        Assert.Equal("#040506", sample.Shape.Resolved.ShapeFill);
        Assert.Null(sample.Arrow.Box);
    }

    [Fact]
    public void TheLineThePointerAndTheCalloutShapeFollowTheDraft_AndALineWithoutItsOwnColorTakesTheArrows()
    {
        StudioStyleSampleGeometry Sample(StudioMarkDefaults marks) =>
            StudioStyleSampleLayout.Compute(new StudioStyle { Canvas = new StudioStyleCanvas { MarkDefaults = marks } }, Box);

        var own = Sample(new StudioMarkDefaults
        {
            Arrow = new() { Fill = "#112233" },
            Line = new() { Fill = "#445566" },
            Pointer = new() { Fill = "#778899", FillOpacity = 0.4 },
            Callout = new() { CalloutShape = StudioCalloutShape.Thought },
        });
        Assert.Equal("#445566", own.Line!.Resolved.Fill);
        Assert.Equal(("#778899", 0.4), (own.Pointer!.Resolved.Fill, own.Pointer.Resolved.FillOpacity));
        Assert.Equal(StudioCalloutShape.Thought, own.Callout!.Resolved.CalloutShape);
        Assert.Equal(StudioCalloutShape.Thought, own.Callout.Box!.Value.Shape);

        var fallback = Sample(new StudioMarkDefaults { Arrow = new() { Fill = "#112233" } });
        Assert.Equal("#112233", fallback.Line!.Resolved.Fill);
        Assert.Equal(StudioCalloutShape.Rectangle, fallback.Callout!.Box!.Value.Shape);
    }

    [Fact]
    public void TheClickRingAndCaptionFollowTheDraft()
    {
        var style = new StudioStyle
        {
            Clicks = new StudioStyleClicks { Color = "#FF0000", Size = 100, StrokeWidth = 6, Opacity = 0.5 },
            Captions = new StudioStyleCaptions { Size = StudioCaptionSize.Large, Position = StudioCaptionPosition.Top, Appearance = StudioCaptionAppearance.BoldImpact },
        };

        var small = StudioStyleSampleLayout.Compute(style with { Clicks = style.Clicks with { Size = 40 } }, Box);
        var sample = StudioStyleSampleLayout.Compute(style, Box);

        Assert.Equal("#FF0000", sample.ClickColor);
        var ring = Assert.Single(sample.ClickPrimitives);
        Assert.Equal(StudioClickPrimitiveKind.Ring, ring.Kind);
        Assert.True(ring.Radius > Assert.Single(small.ClickPrimitives).Radius);
        Assert.Equal(0.7 * 0.5, ring.Alpha, 6);
        Assert.Equal(StudioCaptionPosition.Top, sample.Caption.Position);
        Assert.True(sample.Caption.Style.IsBold);
        Assert.True(sample.Caption.Style.TextHeight > StudioStyleSampleLayout.Compute(new StudioStyle(), Box).Caption.Style.TextHeight);
    }

    [Theory]
    [InlineData(StudioClickStyle.Ripple, StudioClickPrimitiveKind.Ring)]
    [InlineData(StudioClickStyle.Pulse, StudioClickPrimitiveKind.Disc)]
    [InlineData(StudioClickStyle.Target, StudioClickPrimitiveKind.Line)]
    [InlineData(StudioClickStyle.Burst, StudioClickPrimitiveKind.Line)]
    [InlineData(StudioClickStyle.Confetti, StudioClickPrimitiveKind.Chip)]
    public void TheClickSampleDrawsTheChosenStyleAtItsPreviewProgress(StudioClickStyle clickStyle, StudioClickPrimitiveKind expected)
    {
        var style = new StudioStyle { Clicks = new StudioStyleClicks { Style = clickStyle } };

        var sample = StudioStyleSampleLayout.Compute(style, Box);

        Assert.NotEmpty(sample.ClickPrimitives);
        Assert.Contains(sample.ClickPrimitives, primitive => primitive.Kind == expected);
    }
}
