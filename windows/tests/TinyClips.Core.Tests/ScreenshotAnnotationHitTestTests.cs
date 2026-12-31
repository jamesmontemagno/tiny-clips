using System.Numerics;
using TinyClips.Core.Editing;
using Windows.Foundation;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotAnnotationHitTestTests
{
    [Theory]
    // Dragging the bottom-right corner from a top-left anchor; the farther axis sets both sides.
    [InlineData(80, 100, 1, 1, 100, 100)]
    [InlineData(-120, 30, 1, 1, -120, 120)]
    // Level with the anchor on one axis, it goes the handle's way on that axis.
    [InlineData(0, 50, -1, -1, -50, 50)]
    [InlineData(40, 0, -1, -1, 40, -40)]
    [InlineData(0, 0, 1, 1, 0, 0)]
    public void ShiftKeepsAShapesSidesEqual(double dx, double dy, int fallbackX, int fallbackY, double cornerX, double cornerY)
    {
        var anchor = new PointD(200, 100);
        var corner = ShapeGeometry.EvenSidedCorner(anchor, new PointD(anchor.X + dx, anchor.Y + dy), fallbackX, fallbackY);
        Assert.Equal(anchor.X + cornerX, corner.X, 9);
        Assert.Equal(anchor.Y + cornerY, corner.Y, 9);
        Assert.Equal(Math.Abs(corner.X - anchor.X), Math.Abs(corner.Y - anchor.Y), 9);
    }

    [Fact]
    public void ARotatedEvenSidedShapesCornerIsAsFarFromItsCenterAsThePointer()
    {
        var side = ShapeGeometry.EvenSideForCornerDistance(50);
        var corner = RotatableAnnotationGeometry.Corners(new RectD(-side / 2, -side / 2, side, side), 30)[3];
        Assert.Equal(50, RotatableAnnotationGeometry.Distance(corner, new PointD(0, 0)), 9);
    }

    [Fact]
    public void ARotatedShapeMadeEvenWithShiftCanBeStretchedAgain()
    {
        // A square turned 30°, as Shift left it; its corner is dragged without Shift.
        var square = new RectD(100, 50, 80, 80);
        var center = square.Center;
        var pointer = RotatableAnnotationGeometry.Rotate(new PointD(center.X + 60, center.Y + 25), center, 30);

        var stretched = ShapeGeometry.RotatedBoundsReaching(square, 30, pointer);

        Assert.Equal(120, stretched.Width, 9);
        Assert.Equal(50, stretched.Height, 9);
        Assert.Equal(center.X, stretched.Center.X, 9);
        Assert.Equal(center.Y, stretched.Center.Y, 9);
        var corner = RotatableAnnotationGeometry.Corners(stretched, 30)[3];
        Assert.Equal(0, RotatableAnnotationGeometry.Distance(corner, pointer), 9);

        // Dragged onto its center, it keeps the smallest size.
        var smallest = ShapeGeometry.RotatedBoundsReaching(square, 30, center);
        Assert.Equal(2, smallest.Width, 9);
        Assert.Equal(2, smallest.Height, 9);
    }

    [Theory]
    [InlineData(EditTool.Rectangle)]
    [InlineData(EditTool.Ellipse)]
    [InlineData(EditTool.Pen)]
    [InlineData(EditTool.Line)]
    [InlineData(EditTool.Arrow)]
    [InlineData(EditTool.Counter)]
    [InlineData(EditTool.Emoji)]
    [InlineData(EditTool.Pointer)]
    [InlineData(EditTool.Redact)]
    public void DrawingToolHitsOnlyItsSelection(EditTool tool)
    {
        var old = new ScreenshotAnnotation { Tool = EditTool.Text, Bounds = new Rect(0, 0, 100, 100) };
        var selected = new ScreenshotAnnotation { Tool = tool, Bounds = new Rect(80, 80, 80, 80) };
        selected.Points.Add(new Vector2(80, 80));
        selected.Points.Add(new Vector2(160, 160));
        ScreenshotAnnotation[] items = [old, selected];

        Assert.Null(ScreenshotAnnotationHitTest.FindBody(tool, items, selected, new Point(20, 20)));
        Assert.Same(selected, ScreenshotAnnotationHitTest.FindBody(tool, items, selected, new Point(90, 90)));
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(tool, items, null, new Point(90, 90)));
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(tool, items, selected, new Point(300, 300)));

        // Explicit Select can pick old items, and still picks the topmost body in an overlap.
        Assert.Same(old, ScreenshotAnnotationHitTest.FindBody(EditTool.Select, items, selected, new Point(20, 20)));
        Assert.Same(selected, ScreenshotAnnotationHitTest.FindBody(EditTool.Select, items, old, new Point(90, 90)));
    }

    [Fact]
    public void TextToolPicksExistingTextAndCalloutsInDocumentOrderButNotOtherShapes()
    {
        var text = new ScreenshotAnnotation { Tool = EditTool.Text, Bounds = new(0, 0, 90, 50) };
        var bubble = new ScreenshotAnnotation { Tool = EditTool.Callout, CalloutShape = CalloutShape.Oval, Bounds = new(70, 0, 80, 50) };
        bubble.Points.Add(new(110, 75));
        var rectangle = new ScreenshotAnnotation { Tool = EditTool.Rectangle, Bounds = new(0, 0, 200, 200) };
        ScreenshotAnnotation[] items = [text, bubble, rectangle];
        Assert.Same(text, ScreenshotAnnotationHitTest.FindBody(EditTool.Text, items, bubble, new(20, 20)));
        Assert.Same(bubble, ScreenshotAnnotationHitTest.FindBody(EditTool.Text, items, text, new(85, 25)));
        Assert.Same(bubble, ScreenshotAnnotationHitTest.FindBody(EditTool.Text, items, null, new(110, 65)));
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(EditTool.Text, items, null, new(180, 90)));
        Assert.Same(rectangle, ScreenshotAnnotationHitTest.FindBody(EditTool.Select, items, text, new(85, 25)));
    }

    [Fact]
    public void LensStaysCircularAtTheEdgeAndSelectPicksMarkupAboveIt()
    {
        var lens = new ScreenshotAnnotation
        {
            Tool = EditTool.Magnify,
            Bounds = MagnifyLens.Place(new(10, 60), 50, 400, 120),
            Lens = new MagnifyLens(1.5, false),
        };
        var snapshot = lens.CaptureSnapshot();
        lens.Lens = MagnifyLens.Default;
        lens.RestoreSnapshot(snapshot);
        Assert.Equal(new MagnifyLens(1.5, false), lens.Lens);
        Assert.Equal(new Rect(-20, 30, 60, 60), lens.Bounds);
        Assert.True(AnnotationOverflowMath.Compute([snapshot], 400, 120).Left > 20);

        var text = new ScreenshotAnnotation { Tool = EditTool.Text, Bounds = new(0, 50, 20, 20) };
        ScreenshotAnnotation[] items = [text, lens];
        Assert.Same(text, ScreenshotAnnotationHitTest.FindBody(EditTool.Select, items, null, new(10, 60)));
        Assert.Same(lens, ScreenshotAnnotationHitTest.FindBody(EditTool.Magnify, items, null, new(10, 60)));
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(EditTool.Magnify, items, lens, new(39, 89)));
    }

    [Fact]
    public void SpotlightIsHitOnlyInsideItsOpeningAndBelowOtherAnnotations()
    {
        var spotlight = new ScreenshotAnnotation { Tool = EditTool.Spotlight, Bounds = new Rect(50, 50, 100, 60) };
        var lens = new ScreenshotAnnotation { Tool = EditTool.Magnify, Bounds = new Rect(80, 60, 40, 40) };
        var text = new ScreenshotAnnotation { Tool = EditTool.Text, Bounds = new Rect(140, 100, 40, 20) };
        ScreenshotAnnotation[] items = [lens, text, spotlight];

        Assert.Same(spotlight, ScreenshotAnnotationHitTest.FindBody(EditTool.Select, items, null, new Point(60, 60)));
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(EditTool.Select, items, null, new Point(10, 10)));
        Assert.Same(lens, ScreenshotAnnotationHitTest.FindBody(EditTool.Select, items, null, new Point(100, 80)));
        Assert.Same(text, ScreenshotAnnotationHitTest.FindBody(EditTool.Select, items, null, new Point(145, 105)));
        Assert.Same(spotlight, ScreenshotAnnotationHitTest.FindBody(EditTool.Spotlight, items, null, new Point(100, 80)));
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(EditTool.Spotlight, items, null, new Point(10, 10)));

        var snapshot = spotlight.CaptureSnapshot();
        spotlight.Spotlight = spotlight.Spotlight with { Shape = SpotlightShape.Ellipse, Opacity = 0.2 };
        spotlight.RestoreSnapshot(snapshot);
        Assert.Equal(SpotlightStyle.Default, spotlight.Spotlight);

        // An elliptical opening's bounding-box corners are tinted, so they don't pick it.
        spotlight.Spotlight = spotlight.Spotlight with { Shape = SpotlightShape.Ellipse };
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(EditTool.Spotlight, items, null, new Point(53, 53)));
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(EditTool.Select, items, null, new Point(53, 53)));
        Assert.Same(spotlight, ScreenshotAnnotationHitTest.FindBody(EditTool.Spotlight, items, null, new Point(100, 80)));
    }

    [Fact]
    public void DiagonalLineLeavesRoomToDrawInsideItsBoundsButAwayFromItsShaft()
    {
        var line = new ScreenshotAnnotation
        {
            Tool = EditTool.Line, Bounds = new Rect(10, 10, 200, 200), Thickness = 8,
            OutlineWidth = 12, StrokeAlignment = StrokeAlignment.Outside,
        };
        line.Points.Add(new Vector2(10, 10));
        line.Points.Add(new Vector2(210, 210));
        var offLine = new Point(35, 185);
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(EditTool.Line, [line], line, offLine));
        Assert.Same(line, ScreenshotAnnotationHitTest.FindBody(EditTool.Select, [line], null, offLine));
        Assert.Same(line, ScreenshotAnnotationHitTest.FindBody(EditTool.Line, [line], line, new Point(100, 100)));
        // About 14 px from the centerline: on its outside stroke, not on the 8 px shaft.
        Assert.Same(line, ScreenshotAnnotationHitTest.FindBody(EditTool.Line, [line], line, new Point(90, 110)));
    }

    [Fact]
    public void BentArrowHitsItsCurveRatherThanItsBoundingBox()
    {
        var arrow = new ScreenshotAnnotation
        {
            Tool = EditTool.Arrow, Bounds = new Rect(10, 100, 200, 0),
            Arrow = ArrowShapeOptions.Classic with { Bend = 0.4 }, Thickness = 4,
        };
        arrow.Points.Add(new Vector2(10, 100));
        arrow.Points.Add(new Vector2(210, 100));
        var handle = ArrowGeometry.Handle(new PointD(10, 100), new PointD(210, 100), arrow.Arrow.Bend);
        Assert.Same(arrow, ScreenshotAnnotationHitTest.FindBody(EditTool.Arrow, [arrow], arrow, new Point(handle.X, handle.Y)));
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(EditTool.Arrow, [arrow], arrow, new Point(110, 100)));
    }

    [Fact]
    public void SelectedTextIncludesItsRotatedBoxPadding()
    {
        var text = new ScreenshotAnnotation
        {
            Tool = EditTool.Text, Bounds = new Rect(50, 90, 100, 20), Rotation = 90,
            TextBoxStyle = TextBoxStyle.Plain with { Padding = 20 },
        };
        // In the decorated box after turning about (100, 100), beyond the bare text.
        Assert.Same(text, ScreenshotAnnotationHitTest.FindBody(EditTool.Text, [text], text, new Point(100, 35)));
        Assert.Null(ScreenshotAnnotationHitTest.FindBody(EditTool.Text, [text], text, new Point(40, 100)));
    }
}
