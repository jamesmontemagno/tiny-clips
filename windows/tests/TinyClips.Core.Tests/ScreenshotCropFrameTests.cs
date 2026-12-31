using System.Collections.Immutable;
using System.Numerics;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using Windows.Foundation;

namespace TinyClips.Core.Tests;

/// <summary>
/// Editable crops keep annotations as objects in the original's pixel space. The editor stores
/// them relative to the applied crop in history and relative to the displayed region live.
/// </summary>
public sealed class ScreenshotCropFrameTests
{
    private const int SourceWidth = 800;
    private const int SourceHeight = 600;
    private static readonly PixelRect Full = new(0, 0, SourceWidth, SourceHeight);
    private static readonly PixelRect A = new(100, 50, 400, 200);
    private static readonly PixelRect B = new(40, 20, 600, 300);

    [Fact]
    public void Normalize_TreatsTheFullImageAsNoCropAndClampsToTheSource()
    {
        Assert.Null(ScreenshotCropFrame.Normalize(null, SourceWidth, SourceHeight));
        Assert.Null(ScreenshotCropFrame.Normalize(Full, SourceWidth, SourceHeight));
        Assert.Null(ScreenshotCropFrame.Normalize(new PixelRect(900, 0, 10, 10), SourceWidth, SourceHeight));
        Assert.Equal(A, ScreenshotCropFrame.Normalize(A, SourceWidth, SourceHeight));
        Assert.Equal(new PixelRect(700, 500, 100, 100),
            ScreenshotCropFrame.Normalize(new PixelRect(700, 500, 300, 300), SourceWidth, SourceHeight));
        Assert.Equal(Full, ScreenshotCropFrame.Resolve(null, SourceWidth, SourceHeight));
    }

    [Fact]
    public void ReframingMovesMarkupWithTheImageNotTheFrame()
    {
        var mark = Mark(new Vector2(160, 90));

        // Applying A shows source point (160,90) at (60,40).
        var inA = mark.Translate(ScreenshotCropFrame.Offset(Full, A));
        Assert.Equal(new Vector2(60, 40), inA.Points[0]);

        // Move it 20 right and 10 down, then widen to B: it lands at (140,80).
        var moved = ScreenshotCropFrame.Translate(inA, 20, 10);
        var inB = moved.Translate(ScreenshotCropFrame.Offset(A, B));
        Assert.Equal(new Vector2(140, 80), inB.Points[0]);
        Assert.Equal(new Rect(140, 80, 0, 0), inB.Bounds);
    }

    [Fact]
    public void OnePixelEdgeCropSurvivesRepeatedReframesWithoutDrift()
    {
        var edge = new PixelRect(SourceWidth - 1, 0, 1, SourceHeight);
        Assert.Equal(edge, ScreenshotCropFrame.Normalize(edge, SourceWidth, SourceHeight));
        var annotation = new ScreenshotAnnotation { Tool = EditTool.Pen, Bounds = new Rect(799.25, 10.5, 3, 4) };
        annotation.Points.Add(new Vector2(799.25f, 10.5f));
        var view = Full;
        for (var i = 0; i < 1000; i++)
        {
            var next = i % 2 == 0 ? edge : Full;
            var (dx, dy) = ScreenshotCropFrame.Offset(view, next);
            ScreenshotCropFrame.Translate(annotation, dx, dy);
            view = next;
        }
        Assert.Equal(new Vector2(799.25f, 10.5f), annotation.Points[0]);
        Assert.Equal(new Rect(799.25, 10.5, 3, 4), annotation.Bounds);
    }

    [Fact]
    public void Visibility_UsesVisualExtentsIncludingStrokesAndRotation()
    {
        // A thick line just outside the left edge still reaches into the frame.
        var line = new ScreenshotAnnotation { Tool = EditTool.Line, Thickness = 20 };
        line.Points.Add(new Vector2(-6, 50));
        line.Points.Add(new Vector2(-6, 150));
        line.Bounds = new Rect(-6, 50, 0, 100);
        Assert.True(ScreenshotCropFrame.IsVisible(line.CaptureSnapshot(), 400, 200));

        var hidden = new ScreenshotAnnotation { Tool = EditTool.Counter, Bounds = new Rect(420, 10, 30, 30), Number = 3 };
        Assert.False(ScreenshotCropFrame.IsVisible(hidden.CaptureSnapshot(), 400, 200));

        // A long, thin rectangle rotated 45° crosses the corner although its unrotated box doesn't.
        var rotated = new ScreenshotAnnotation
        {
            Tool = EditTool.Rectangle, Bounds = new Rect(-120, -20, 200, 10), Rotation = 45, Thickness = 2,
        };
        Assert.True(ScreenshotCropFrame.IsVisible(rotated.CaptureSnapshot(), 400, 200));

        var redaction = new ScreenshotAnnotation { Tool = EditTool.Redact, Bounds = new Rect(398, 198, 10, 10) };
        Assert.True(ScreenshotCropFrame.IsVisible(redaction.CaptureSnapshot(), 400, 200));
        redaction.Bounds = new Rect(400, 0, 10, 10);
        Assert.False(ScreenshotCropFrame.IsVisible(redaction.CaptureSnapshot(), 400, 200));
    }

    [Fact]
    public void DuplicateOffsetUsesVisualExtentsAndMovesLineEndpointsTogether()
    {
        var line = new ScreenshotAnnotation { Tool = EditTool.Line, Thickness = 20, Bounds = new Rect(160, 90, 35, 15) };
        line.Points.AddRange([new(160, 90), new(195, 105)]);
        var original = line.CaptureSnapshot();

        var (dx, dy) = ScreenshotCropFrame.DuplicateOffset(original, new Rect(0, 0, 200, 200));
        Assert.Equal((-16, 16), (dx, dy));
        var copy = new ScreenshotAnnotation();
        copy.RestoreSnapshot(ScreenshotCropFrame.Translate(original, dx, dy));
        Assert.Equal(new Rect(144, 106, 35, 15), copy.Bounds);
        Assert.Equal([new Vector2(144, 106), new Vector2(179, 121)], copy.Points);
        copy.Points[0] = Vector2.Zero;
        Assert.Equal(new Vector2(160, 90), line.Points[0]);
    }

    [Fact]
    public void DuplicateOffsetUsesAvailableSpaceWithoutMakingExistingClippingWorse()
    {
        var mask = new ScreenshotAnnotation { Tool = EditTool.Redact, Bounds = new Rect(-2, 2, 25, 16) };
        var limits = new Rect(0, 0, 20, 20);

        Assert.Equal((0, 2), ScreenshotCropFrame.DuplicateOffset(mask.CaptureSnapshot(), limits));
    }

    [Theory]
    [InlineData(500, 50)]
    [InlineData(-150, -150)]
    public void HiddenLens_IsSkippedOnClippedOutputs(double x, double y)
    {
        var lens = new ScreenshotAnnotation { Tool = EditTool.Magnify, Bounds = new Rect(x, y, 100, 100), Lens = MagnifyLens.Default };
        var snapshot = lens.CaptureSnapshot();
        // Undecorated output and decorated output without canvas expansion both clip to the crop.
        Assert.False(ScreenshotCropFrame.ShouldRender(snapshot, 400, 200, clipsToImage: true));
        // Only an expanded canvas (never while a crop is applied) draws marks past the image.
        Assert.True(ScreenshotCropFrame.ShouldRender(snapshot, 400, 200, clipsToImage: false));
        var region = MagnifyLens.Default.SampleRegion(lens.Bounds, 400, 200);
        Assert.True(region.Width == 0 || region.Height == 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LensWithOnlyItsRimInside_RendersEmptyGlassWithoutReading(bool glassOptics)
    {
        var bounds = new Rect(404, 50, 100, 100);
        var lens = new ScreenshotAnnotation { Tool = EditTool.Magnify, Bounds = bounds, Lens = new MagnifyLens(2, glassOptics) };
        Assert.True(ScreenshotCropFrame.ShouldRender(lens.CaptureSnapshot(), 400, 200, clipsToImage: true));

        var region = lens.Lens.SampleRegion(bounds, 400, 200);
        Assert.Equal(0, region.Width);
        var side = (int)MagnifyLens.VisualBounds(bounds).Width;
        var pixels = lens.Lens.Render([], region, bounds, side, TestContext.Current.CancellationToken);

        var center = (side / 2 * side + side / 2) * 4;
        Assert.Equal([0, 0, 0, 0], pixels[center..(center + 4)]);
        if (!glassOptics)
        {
            // Without the rim highlight, nothing but the shadow's alpha is painted.
            for (var i = 0; i < pixels.Length; i += 4)
                Assert.True(pixels[i] == 0 && pixels[i + 1] == 0 && pixels[i + 2] == 0);
        }
    }

    [Fact]
    public void LensAcrossTheCropEdge_ShowsOnlyPixelsInsideIt()
    {
        var bounds = new Rect(350, 50, 100, 100);
        var lens = new MagnifyLens(2, false);
        var region = lens.SampleRegion(bounds, 400, 200);
        Assert.Equal(400, region.Right);
        var source = Enumerable.Repeat((byte)255, (int)(region.Width * region.Height * 4)).ToArray();
        var side = (int)MagnifyLens.VisualBounds(bounds).Width;
        var pixels = lens.Render(source, region, bounds, side, TestContext.Current.CancellationToken);

        byte Alpha(int dx) => pixels[(side / 2 * side + side / 2 + dx) * 4 + 3];
        Assert.Equal(255, Alpha(-20));
        Assert.Equal(0, Alpha(20));
    }

    [Fact]
    public void AppliedCropSizesTheFramedOutputBeforeScaling()
    {
        // A at 20 px padding, original aspect and 50% output is 220 × 120 whatever the
        // expand-canvas preference: an applied crop supplies no annotation overflow.
        var frame = ExportFrameLayout.Create(A.Width, A.Height, 20, ExportFramePreset.Original,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center, AnnotationOverflow.Zero);
        var size = ScreenshotExportSize.Create(frame.FrameSize, 50);
        Assert.Equal((220, 120), (size.Width, size.Height));
        Assert.Equal(new Rect(20, 20, A.Width, A.Height), frame.ImageBounds);
    }

    [Fact]
    public void InterleavedCropsAndEditsUndoInOrderAndKeepIdentity()
    {
        // Mirrors the editor: history holds applied-frame coordinates plus the crop.
        var arrow = Mark(new Vector2(160, 90));
        var label = Mark(new Vector2(300, 120)) with { Tool = EditTool.Text, Text = "Label" };
        var history = new AnnotationEditHistory<State>(new State([arrow, label], null), StateComparer.Instance);

        history.Record(Apply(history.Current, A));
        var afterA = history.Current;
        history.Record(afterA with { Marks = [ScreenshotCropFrame.Translate(afterA.Marks[0], 20, 10), afterA.Marks[1]] });
        var moved = history.Current;
        history.Record(moved with { Marks = [moved.Marks[0], moved.Marks[1] with { Text = "Renamed" }] });
        var renamed = history.Current;
        history.Record(Apply(renamed, B));

        // Undo B alone restores A with both edits intact.
        Assert.Equal(renamed, history.Undo(), StateComparer.Instance);
        Assert.Equal(new Vector2(80, 50), history.Current.Marks[0].Points[0]);
        Assert.Equal("Renamed", history.Current.Marks[1].Text);

        // Then rename, move and A come off in that order.
        Assert.Equal(moved, history.Undo(), StateComparer.Instance);
        Assert.Equal(afterA, history.Undo(), StateComparer.Instance);
        var original = history.Undo();
        Assert.Null(original.Crop);
        Assert.Equal(new Vector2(160, 90), original.Marks[0].Points[0]);

        // Redo replays in order; a new edit after Undo drops the redo branch.
        Assert.Equal(afterA, history.Redo(), StateComparer.Instance);
        history.Record(afterA with { Marks = [afterA.Marks[0]] });
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void ReapplyingTheSameFrameAddsNoStepAndKeepsRedo()
    {
        var history = new AnnotationEditHistory<State>(new State([Mark(new Vector2(160, 90))], null), StateComparer.Instance);
        history.Record(Apply(history.Current, A));
        history.Undo();
        history.Redo();
        history.Undo();
        history.Record(history.Current);
        Assert.True(history.CanRedo);
    }

    private sealed record State(ImmutableArray<AnnotationSnapshot> Marks, PixelRect? Crop);

    private sealed class StateComparer : IEqualityComparer<State>
    {
        public static readonly StateComparer Instance = new();

        public bool Equals(State? x, State? y) => x is not null && y is not null && x.Crop == y.Crop
            && x.Marks.Length == y.Marks.Length
            && x.Marks.Zip(y.Marks).All(pair =>
                pair.First with { Points = [] } == pair.Second with { Points = [] }
                && pair.First.Points.SequenceEqual(pair.Second.Points));

        public int GetHashCode(State obj) => obj.Marks.Length;
    }

    private static State Apply(State state, PixelRect? crop)
    {
        var (dx, dy) = ScreenshotCropFrame.Offset(state.Crop ?? Full, crop ?? Full);
        return new State([.. state.Marks.Select(mark => ScreenshotCropFrame.Translate(mark, dx, dy))], crop);
    }

    private static AnnotationSnapshot Mark(Vector2 point)
    {
        var annotation = new ScreenshotAnnotation { Tool = EditTool.Counter, Bounds = new Rect(point.X, point.Y, 0, 0) };
        annotation.Points.Add(point);
        return annotation.CaptureSnapshot();
    }
}

internal static class ScreenshotCropFrameTestExtensions
{
    public static AnnotationSnapshot Translate(this AnnotationSnapshot snapshot, (int Dx, int Dy) offset) =>
        ScreenshotCropFrame.Translate(snapshot, offset.Dx, offset.Dy);
}
