using System.Numerics;
using TinyClips.Core.Editing;
using Windows.Foundation;

namespace TinyClips.Core.Tests;

public sealed class AnnotationOverflowTests
{
    [Theory]
    [InlineData(ExportFramePreset.Original, ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center)]
    [InlineData(ExportFramePreset.Square, ExportHorizontalAlignment.Left, ExportVerticalAlignment.Bottom)]
    [InlineData(ExportFramePreset.PortraitNineBySixteen, ExportHorizontalAlignment.Right, ExportVerticalAlignment.Top)]
    public void FrameLayout_ZeroOverflow_MatchesLayoutWithoutOverflow(
        ExportFramePreset preset, ExportHorizontalAlignment horizontal, ExportVerticalAlignment vertical)
    {
        var expected = ExportFrameLayout.Create(200, 100, 30, preset, horizontal, vertical);
        var actual = ExportFrameLayout.Create(200, 100, 30, preset, horizontal, vertical, AnnotationOverflow.Zero);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FrameLayout_GrowsOnlyTheSidesWhereOverflowExceedsPadding()
    {
        // Right and bottom use the overflow (40, 25) instead of the 10 px padding; left and top keep 10.
        var frame = ExportFrameLayout.Create(200, 100, 10, ExportFramePreset.Original,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center,
            new AnnotationOverflow(Left: 0, Top: 0, Right: 40, Bottom: 25));

        Assert.Equal(new Size(250, 135), frame.FrameSize);
        Assert.Equal(new Rect(10, 10, 200, 100), frame.ImageBounds);
    }

    [Fact]
    public void FrameLayout_OverflowThatFitsInPadding_DoesNotGrowTheCanvas()
    {
        var expected = ExportFrameLayout.Create(200, 100, 40, ExportFramePreset.Original,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center);
        var actual = ExportFrameLayout.Create(200, 100, 40, ExportFramePreset.Original,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center,
            new AnnotationOverflow(Left: 0, Top: 0, Right: 28, Bottom: 0));

        Assert.Equal(expected, actual);
        Assert.Equal(new Size(280, 180), actual.FrameSize);
    }

    [Fact]
    public void FrameLayout_UsesLargerOfPaddingAndOverflowPerSide()
    {
        var frame = ExportFrameLayout.Create(200, 100, 10, ExportFramePreset.Original,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center,
            new AnnotationOverflow(Left: 30, Top: 0, Right: 0, Bottom: 0));

        Assert.Equal(new Size(240, 120), frame.FrameSize);
        Assert.Equal(new Rect(30, 10, 200, 100), frame.ImageBounds);
        Assert.Equal(new Size(240, 120), ExportFrameLayout.BaseSize(200, 100, 10, new AnnotationOverflow(30, 0, 0, 0)));
    }

    [Fact]
    public void FrameLayout_AppliesPresetAndAlignmentAfterOverflow()
    {
        // Base 30 + 200 + 10 = 240 wide, 10 + 100 + 10 = 120 tall; a square adds 120 of height.
        var frame = ExportFrameLayout.Create(200, 100, 10, ExportFramePreset.Square,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Bottom,
            new AnnotationOverflow(Left: 30, Top: 0, Right: 0, Bottom: 0));

        Assert.Equal(new Size(240, 240), frame.FrameSize);
        Assert.Equal(30, frame.ImageBounds.X);
        Assert.Equal(10 + 120, frame.ImageBounds.Y);
    }

    [Fact]
    public void FrameLayout_IgnoresNegativeOrNonFiniteOverflow()
    {
        var expected = ExportFrameLayout.Create(200, 100, 0, ExportFramePreset.Original,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center);
        var actual = ExportFrameLayout.Create(200, 100, 0, ExportFramePreset.Original,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center,
            new AnnotationOverflow(-5, double.NaN, double.PositiveInfinity, -1));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Compute_AnnotationsInsideTheImage_HaveNoOverflow()
    {
        var rectangle = Shape(EditTool.Rectangle, new Rect(20, 20, 50, 30), thickness: 4);

        Assert.Equal(AnnotationOverflow.Zero, AnnotationOverflowMath.Compute([rectangle], 200, 100));
    }

    [Fact]
    public void Compute_ArrowPastTheRightEdge_GrowsOnlyTheRightIncludingHeadAndMargin()
    {
        var arrow = Segment(EditTool.Arrow, new Vector2(150, 50), new Vector2(240, 50), thickness: 6);

        var overflow = AnnotationOverflowMath.Compute([arrow], 200, 100);

        Assert.Equal(0, overflow.Left);
        Assert.Equal(0, overflow.Top);
        Assert.Equal(0, overflow.Bottom);
        // The tip sits 40 px past the edge (its rounded point may stop a pixel or two short), plus the margin.
        Assert.InRange(overflow.Right, 36 + AnnotationOverflowMath.DefaultMargin, 40 + AnnotationOverflowMath.DefaultMargin + 8);
        Assert.Equal(Math.Ceiling(overflow.Right), overflow.Right);
    }

    [Fact]
    public void Compute_TextUsesDecoratedBoxOnTheLeftAndTop()
    {
        var text = new ScreenshotAnnotation
        {
            Tool = EditTool.Text,
            Bounds = new Rect(-20, -10, 80, 30),
            Text = "Hello",
            TextBoxStyle = TextBoxStyle.Plain with { Padding = 6, BorderWidth = 2 },
        }.CaptureSnapshot();

        var overflow = AnnotationOverflowMath.Compute([text], 200, 100);

        // Inset is padding + half the border = 7.
        Assert.Equal(20 + 7 + AnnotationOverflowMath.DefaultMargin, overflow.Left);
        Assert.Equal(10 + 7 + AnnotationOverflowMath.DefaultMargin, overflow.Top);
        Assert.Equal(0, overflow.Right);
        Assert.Equal(0, overflow.Bottom);
    }

    [Fact]
    public void Compute_RotatedRectangleUsesItsRotatedCorners()
    {
        // A 100x20 box centered at (180, 50) rotated 90° stands 100 tall, reaching y = 0..100 and x = 170..190.
        var unrotated = Shape(EditTool.Rectangle, new Rect(130, 40, 100, 20), thickness: 0);
        var rotated = Shape(EditTool.Rectangle, new Rect(130, 40, 100, 20), thickness: 0, rotation: 90);

        var flat = AnnotationOverflowMath.Compute([unrotated], 200, 100, margin: 0);
        var upright = AnnotationOverflowMath.Compute([rotated], 200, 100, margin: 0);

        Assert.Equal(30, flat.Right);
        Assert.Equal(AnnotationOverflow.Zero, upright);
    }

    [Fact]
    public void Compute_CapsEachSideAtTheImageSize()
    {
        var line = Segment(EditTool.Line, new Vector2(-1000, 50), new Vector2(100, 50), thickness: 4);

        var overflow = AnnotationOverflowMath.Compute([line], 200, 100);

        Assert.Equal(200, overflow.Left);
        Assert.Equal(0, overflow.Right);
    }

    [Fact]
    public void Compute_IgnoresImageOnlyRedactions()
    {
        var redact = Shape(EditTool.Redact, new Rect(-50, -50, 400, 300), thickness: 0);

        Assert.False(EditTool.Redact.CanOverflowImage());
        Assert.True(EditTool.Arrow.CanOverflowImage());
        Assert.Equal(AnnotationOverflow.Zero, AnnotationOverflowMath.Compute([redact], 200, 100));
    }

    private static AnnotationSnapshot Shape(EditTool tool, Rect bounds, double thickness, double rotation = 0) =>
        new ScreenshotAnnotation { Tool = tool, Bounds = bounds, Thickness = thickness, Rotation = rotation }.CaptureSnapshot();

    [Theory]
    [InlineData(StrokeAlignment.Center, 10)]
    [InlineData(StrokeAlignment.Outside, 20)]
    public void VisualBounds_MiteredStar_ReachesPastItsSharpTips(StrokeAlignment alignment, double halfWidth)
    {
        var star = Star(StrokeJoin.Miter, alignment);

        var bounds = AnnotationOverflowMath.VisualBounds(star)!.Value;

        // The top tip's edges run to the inner vertices at radius 10, 45 degrees either side of it.
        var inner = 10 * Math.Sqrt(0.5);
        var reach = halfWidth / Math.Sin(Math.Atan(inner / (50 - inner)));
        Assert.Equal(-reach, bounds.Top, 6);
        Assert.Equal(-reach, bounds.Left, 6);
        Assert.Equal(100 + reach, bounds.Bottom, 6);
        Assert.True(reach > 2 * halfWidth + 20);

        var overflow = AnnotationOverflowMath.Compute([star], 100, 100);
        Assert.Equal(Math.Min(100, Math.Ceiling(reach + AnnotationOverflowMath.DefaultMargin)), overflow.Top);
    }

    [Fact]
    public void VisualBounds_RoundJoinedStar_KeepsTheStrokeWidthReach()
    {
        var bounds = AnnotationOverflowMath.VisualBounds(Star(StrokeJoin.Round, StrokeAlignment.Center))!.Value;

        Assert.Equal(new RectD(-20, -20, 140, 140), bounds);
    }

    [Fact]
    public void MiterReach_IsCappedAtTheMiterLimit()
    {
        var tip = new PointD(0, 0);

        Assert.Equal(10 * Math.Sqrt(2), ShapeGeometry.MiterReach(tip, new PointD(0, 10), new PointD(10, 0), 10), 9);
        Assert.Equal(ShapeGeometry.MiterLimit * 10, ShapeGeometry.MiterReach(tip, new PointD(0.001, 100), new PointD(-0.001, 100), 10), 9);
    }

    [Fact]
    public void VisualBounds_RotatedMiteredTriangle_TurnsItsTipAboutTheShapesCenter()
    {
        var triangle = new ScreenshotAnnotation
        {
            Tool = EditTool.Shape,
            Shape = ShapeKind.Triangle,
            Bounds = new Rect(0, 0, 100, 200),
            Thickness = 20,
            LineJoin = StrokeJoin.Miter,
            StrokeAlignment = StrokeAlignment.Center,
            Rotation = 180,
        }.CaptureSnapshot();
        var tip = ShapeGeometry.MiterReach(new PointD(50, 0), new PointD(0, 200), new PointD(100, 200), 10);

        var bounds = AnnotationOverflowMath.VisualBounds(triangle)!.Value;

        // Rendering turns the triangle about (50, 100), so the tip mitered to y = -tip ends up at 200 + tip.
        Assert.Equal(200 + tip, bounds.Bottom, 6);
    }

    private static AnnotationSnapshot Star(StrokeJoin join, StrokeAlignment alignment) => new ScreenshotAnnotation
    {
        Tool = EditTool.Shape,
        Shape = ShapeKind.Star,
        ShapeOptions = new ShapeOptions(4, 0.2, ShapeOptions.DefaultPolygonSides),
        Bounds = new Rect(0, 0, 100, 100),
        Thickness = 20,
        LineJoin = join,
        StrokeAlignment = alignment,
    }.CaptureSnapshot();

    private static AnnotationSnapshot Segment(EditTool tool, Vector2 start, Vector2 end, double thickness)
    {
        var annotation = new ScreenshotAnnotation
        {
            Tool = tool,
            Thickness = thickness,
            Bounds = new Rect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)),
        };
        annotation.Points.Add(start);
        annotation.Points.Add(end);
        return annotation.CaptureSnapshot();
    }
}
