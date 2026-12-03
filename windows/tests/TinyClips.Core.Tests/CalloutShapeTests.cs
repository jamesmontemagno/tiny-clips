using TinyClips.Core.Editing;

namespace TinyClips.Core.Tests;

public sealed class CalloutShapeTests
{
    [Theory]
    [InlineData(CalloutShape.Rectangle, 1)]
    [InlineData(CalloutShape.Oval, 0.7071067811865475)]
    [InlineData(CalloutShape.Thought, 0.56)]
    public void TextAreaIsCenteredAndBodyMeasurementInvertsIt(CalloutShape shape, double factor)
    {
        var body = new RectD(25, 30, 200, 150);
        var style = TextBoxStyle.Plain with { Padding = 8, BorderWidth = 2 };
        var area = CalloutGeometry.TextArea(body, shape, style);
        Assert.Equal(body.Center, area.Center);
        Assert.Equal(body.Width * factor - 18, area.Width, 8);
        Assert.Equal(body.Height * factor - 18, area.Height, 8);
        Assert.Equal(body.Height, CalloutGeometry.BodyExtent(area.Height, shape, style), 8);
    }

    [Fact]
    public void OvalReplacesAnArcWithOneJoinedTailInUnitEllipseSpace()
    {
        var body = new RectD(20, 40, 240, 100);
        var c = body.Center;
        const double angle = Math.PI / 3;
        var tip = new PointD(c.X + 2 * 120 * Math.Cos(angle), c.Y + 2 * 50 * Math.Sin(angle));
        var delta = Math.Asin(12 / double.Hypot(120 * Math.Sin(angle), 50 * Math.Cos(angle)));
        var oval = Assert.Single(CalloutGeometry.Contours(body, tip, 500, 24, CalloutShape.Oval));
        Assert.Equal(c.X + 120 * Math.Cos(angle + delta), oval.Start.X, 8);
        Assert.Equal(c.Y + 50 * Math.Sin(angle - delta), oval.Segments[1].End.Y, 8);
        Assert.Equal(Math.Tau - 2 * delta, oval.Segments.Sum(s => s.Arc?.Sweep ?? 0), 8);
        Assert.Equal(tip, oval.Segments[^2].End);
        Assert.Equal(oval.Start, oval.Segments[^1].End);
        Assert.Equal(4, oval.Segments.Count);

        var near = new PointD(body.Right + 0.01, c.Y);
        var nearPath = Assert.Single(CalloutGeometry.Contours(body, near, 6, 500, CalloutShape.Oval));
        Assert.InRange(nearPath.Segments[0].Arc!.Value.Start, 0, Math.Acos(120 / (near.X - c.X)) + 1e-10);
    }

    [Theory]
    [InlineData(CalloutShape.Oval)]
    [InlineData(CalloutShape.Thought)]
    public void InsideOrZeroWidthTipDrawsJustTheBody(CalloutShape shape)
    {
        var body = new RectD(0, 0, 100, 50);
        foreach (var (tip, width) in new[] { (body.Center, 24), (new PointD(200, 90), 0) })
        {
            var path = Assert.Single(CalloutGeometry.Contours(body, tip, 6, width, shape));
            if (shape == CalloutShape.Oval) Assert.Equal(2, path.Segments.Count);
            else Assert.InRange(path.Segments.Count, 10, 18);
            Assert.All(path.Segments, s => Assert.True(s.Arc.HasValue));
            Assert.False(CalloutGeometry.HasPointer(body, tip, 6, width, shape));
        }
        // Inside the bounding rectangle, but outside its ellipse.
        Assert.True(CalloutGeometry.HasPointer(body, new(1, 1), 6, 24, shape));
    }

    [Fact]
    public void ThoughtHasIrregularCloudPuffsAndThreeSeparateShrinkingCircles()
    {
        var body = new RectD(100, 100, 200, 120);
        var tip = new PointD(500, 160);
        var paths = CalloutGeometry.Contours(body, tip, 6, 24, CalloutShape.Thought);
        Assert.Equal(4, paths.Count);
        Assert.True(paths[0].Segments.Select(p => p.Arc!.Value.RadiusX).Distinct().Count() >= 10);
        foreach (var (path, (x, radius)) in paths.Skip(1).Zip(new[] { (344d, 12d), (410d, 7.92), (495.2, 4.8) }))
        {
            Assert.Equal(path.Start, path.Segments[^1].End);
            Assert.All(path.Segments, s =>
            {
                var arc = s.Arc!.Value;
                Assert.Equal(x, arc.Center.X, 8);
                Assert.Equal(160, arc.Center.Y);
                Assert.Equal(radius, arc.RadiusX, 8);
                Assert.Equal(radius, arc.RadiusY, 8);
            });
        }
        bool Hit(PointD p) => CalloutGeometry.Contains(body, tip, 6, 24, CalloutShape.Thought, p, 6);
        Assert.True(Hit(body.Center));
        Assert.True(Hit(new(344, 160)));
        Assert.True(Hit(tip));
        Assert.False(Hit(new(380, 160))); // Between dots, not a triangle.
        Assert.False(Hit(new(102, 102))); // Empty corner outside the cloud.
    }

    [Fact]
    public void BoundsIncludeActualDotRadiiNotJustTheBodyAndTip()
    {
        var body = new RectD(100, 100, 100, 50);
        var tip = new PointD(396, 296);
        var bounds = CalloutGeometry.VisualBounds(body, tip, 0, 140, 0, 2, CalloutShape.Thought);
        Assert.True(bounds.Right > 397 && bounds.Bottom > 297);
        var cloud = new ScreenshotAnnotation { Tool = EditTool.Callout, CalloutShape = CalloutShape.Thought,
            Bounds = new(100, 100, 100, 50), TextBoxStyle = CalloutAppearance.Starter(CalloutShape.Thought, CalloutAppearance.AgentKey, 28).Style, PointerWidth = 140 };
        cloud.Points.Add(new(396, 296));
        Assert.False(CalloutLayout.TryReflow(cloud, 397, 297, (_, _) => new(50)));
        Assert.Equal(new System.Numerics.Vector2(396, 296), Assert.Single(cloud.Points));
    }

    [Fact]
    public void RotatedCloudBoundsIncludePuffsOutsideTheInscribedEllipse()
    {
        var b = new RectD(10, 20, 300, 180);
        var envelope = CalloutGeometry.VisualBounds(b, b.Center, 0, 0, 38, 0, CalloutShape.Thought);
        var ellipse = CalloutGeometry.VisualBounds(b, b.Center, 0, 0, 38, 0, CalloutShape.Oval);
        var samples = CalloutGeometry.Contours(b, b.Center, 0, 0, CalloutShape.Thought)[0].Segments
            .SelectMany(s => Enumerable.Range(0, 11).Select(i =>
                RotatableAnnotationGeometry.Rotate(s.Arc!.Value.At(i / 10d), b.Center, 38))).ToArray();
        Assert.Contains(samples, p => p.X < ellipse.Left || p.Y < ellipse.Top || p.X > ellipse.Right || p.Y > ellipse.Bottom);
        Assert.All(samples, p => { Assert.InRange(p.X, envelope.Left, envelope.Right); Assert.InRange(p.Y, envelope.Top, envelope.Bottom); });
    }
}
