using System.Numerics;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using Windows.Foundation;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotReplacementTests
{
    private static AnnotationSnapshot Mark(EditTool tool, Rect bounds) =>
        new ScreenshotAnnotation { Tool = tool, Bounds = bounds, Thickness = 2 }.CaptureSnapshot();

    [Fact]
    public void FitUsesFullPhysicalSourceAndRoundsBothCropEdgesBeforeRebasingMarks()
    {
        var crop = new PixelRect(11, 5, 90, 60);
        var hidden = Mark(EditTool.Redact, new(-10, 5, 7, 6)) with { RedactStyle = RedactionStyle.Solid };
        var arrow = Mark(EditTool.Arrow, new(10, 10, 40, 20)) with
        {
            Points = [new(50, 10), new(10, 30)], Arrow = ArrowShapeOptions.Tapered with { Bend = -0.4 }, OutlineWidth = 3,
        };
        ScreenshotReplacement Map(ReplacementPlacement placement) =>
            ScreenshotReplacement.Map(200, 100, crop, [hidden, arrow], 300, 200, placement);
        var fit = Map(ReplacementPlacement.FitAndCenter); // scale 1.5, offset (0,25)
        Assert.Equal(new PixelRect(17, 33, 135, 90), fit.Crop);
        Assert.Equal(MarkOverflow.Outside, ScreenshotReplacement.Overflow(fit.Marks[0], fit.Frame));
        Assert.Equal(new Rect(-15.5, 7, 10.5, 9), fit.Marks[0].Bounds);
        Assert.Equal(RedactionStyle.Solid, fit.Marks[0].RedactStyle);
        var mapped = fit.Marks[1];
        Assert.Equal(arrow.Arrow, mapped.Arrow);
        Assert.Equal(3, mapped.Thickness);
        Assert.Equal(ScreenshotCropFrame.VisualBounds(arrow).Height * 1.5, ScreenshotCropFrame.VisualBounds(mapped).Height, 3);
        Assert.Equal(4.5, mapped.OutlineWidth);
        Assert.Equal(new Vector2(74.5f, 14.5f), mapped.Points[0]);
        Assert.Equal(new Vector2(14.5f, 44.5f), mapped.Points[1]);
        var recovered = fit.BringIntoFrame(0);
        Assert.Equal(MarkOverflow.None, ScreenshotReplacement.Overflow(recovered.Marks[0], fit.Frame));
        Assert.Same(mapped, recovered.Marks[1]);
        Assert.Same(hidden, Map(ReplacementPlacement.KeepPixels).Marks[0]);
        Assert.Equal(fit.Marks[0], Map(ReplacementPlacement.FitAndCenter).Marks[0]);
    }

    [Fact]
    public void ClippingIsExplicitAndAnEmptyCropCannotBecomeFullFrame()
    {
        var crop = new PixelRect(50, 25, 120, 65);
        var clipped = ScreenshotReplacement.Map(200, 100, crop, [], 80, 70, ReplacementPlacement.KeepPixels);
        Assert.True(clipped.IsCropClipped);
        Assert.False(clipped.IsCropEmpty);
        Assert.Equal(new PixelRect(50, 25, 30, 45), clipped.Crop);
        Assert.True(ScreenshotReplacement.Map(200, 100, crop, [], 50, 50, ReplacementPlacement.KeepPixels).IsCropEmpty);
        Assert.True(ScreenshotReplacement.Map(200, 100, new PixelRect(0, 0, 1, 1), [], 2, 1, ReplacementPlacement.FitAndCenter).IsCropEmpty);
        Assert.Null(ScreenshotReplacement.Map(200, 100, null, [], 80, 70, ReplacementPlacement.FitAndCenter).Crop);
    }

    [Fact]
    public void MetricsScaleButShapesRatiosAndRelativeOrderingSurvive()
    {
        var label = Mark(EditTool.Callout, new(20, 20, 80, 50)) with
        {
            Points = [new(-20, 45)], Rotation = 10, PointerWidth = 12, CalloutMinimumHeight = 45,
            CalloutInk = new(1, 2, 3), TextBoxStyle = TextBoxStyle.Plain with { BorderWidth = 2, CornerRadius = 6, Padding = 8 },
        };
        var shape = Mark(EditTool.Shape, new(20, 20, 65, 55)) with
        {
            Shape = ShapeKind.Star, ShapeOptions = new(9, .67, 7), Rotation = 75, CornerRadius = 8,
        };
        var pen = Mark(EditTool.Pen, default) with { Points = [new(1, 2), new(0, 6), new(4, 3)] };
        var lens = Mark(EditTool.Magnify, new(10, 20, 40, 40)) with { Lens = new(3.2, false) };
        var draft = ScreenshotReplacement.Map(150, 100, null, [label, shape, pen, lens], 300, 200, ReplacementPlacement.FitAndCenter);
        var text = draft.Marks[0];
        Assert.Equal(new Vector2(-40, 90), Assert.Single(text.Points));
        Assert.Equal(10, text.Rotation);
        Assert.Equal(label.FontSize * 2, text.FontSize);
        Assert.Equal(new CalloutInkInsets(2, 4, 6), text.CalloutInk);
        Assert.Equal(24, text.PointerWidth);
        Assert.Equal(90, text.CalloutMinimumHeight);
        Assert.Equal(16, text.TextBoxStyle.Padding);
        Assert.Equal(MarkOverflow.Partial, ScreenshotReplacement.Overflow(text, draft.Frame));
        Assert.Equal(shape.ShapeOptions, draft.Marks[1].ShapeOptions);
        Assert.Equal(75, draft.Marks[1].Rotation);
        Assert.Equal(16, draft.Marks[1].CornerRadius);
        Assert.Equal(pen.Points.Select(p => p * 2), draft.Marks[2].Points);
        Assert.Equal(lens.Lens, draft.Marks[3].Lens);
        Assert.Equal(80, draft.Marks[3].Bounds.Width);
        var smallFrame = new PixelRect(30, 30, 20, 10);
        var oversized = ScreenshotReplacement.BringIntoFrame(text, smallFrame);
        Assert.Equal(text.Bounds.Width, oversized.Bounds.Width);
        var center = ScreenshotCropFrame.VisualBounds(oversized).Center;
        Assert.Equal(10, center.X, 3);
        Assert.Equal(5, center.Y, 3);
        Assert.Equal(MarkOverflow.Partial, ScreenshotReplacement.Overflow(oversized, smallFrame));
    }

    [Fact]
    public void ReviewIsStickyAcrossUndoButIgnoresOrdinaryMarkup()
    {
        var review = new ScreenshotPrivacyReview();
        var mask = Mark(EditTool.Redact, new(70, 60, 8, 6));
        var lens = Mark(EditTool.Magnify, new(5, 5, 20, 20));
        var callout = Mark(EditTool.Callout, new(30, 20, 30, 15));
        review.Observe(null, [mask]);
        Assert.False(review.IsRequired);
        review.SourceChanged();
        Assert.True(review.IsRequired);
        review.Confirm(null, []);
        Assert.False(review.IsRequired);
        review.Observe(null, [mask, lens]);
        Assert.True(review.IsRequired);
        review.Confirm(null, [mask, callout, lens]);
        review.Observe(null, [callout with { Rotation = 16 }, mask, lens]);
        Assert.False(review.IsRequired);
        review.Observe(null, [mask with { RedactStyle = RedactionStyle.Solid }, lens]);
        review.Observe(null, [mask, lens]);
        Assert.True(review.IsRequired);
        review.Confirm(null, [mask, lens]);
        review.Observe(null, [mask, lens with { Lens = new(4, false) }]);
        Assert.True(review.IsRequired);
        review.Confirm(null, [mask, lens]);
        review.Observe(new PixelRect(0, 0, 20, 20), [mask, lens]);
        Assert.True(review.IsRequired);
        review.Confirm(null, []);
        review.SourceChanged();
        Assert.True(review.IsRequired);
    }

    [Fact]
    public async Task PrivateShotSkipsAllPresentationEvenOnFailureAndRejectsLateCompletion()
    {
        var frame = new CapturedFrame([1, 2, 3, 255], 1, 1);
        var ordinary = 0;
        Task Present(CapturedFrame _) { ordinary++; return Task.CompletedTask; }
        CapturedFrame? received = null;
        var token = TestContext.Current.CancellationToken;
        await SingleScreenshot.DeliverAsync(() => Task.FromResult(frame), Present, image => received = image, token);
        Assert.Same(frame, received);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SingleScreenshot.DeliverAsync(
            () => Task.FromResult(frame), Present, _ => throw new InvalidOperationException(), token));
        using var canceled = new CancellationTokenSource();
        var work = new TaskCompletionSource<CapturedFrame>();
        var pending = SingleScreenshot.DeliverAsync(() => work.Task, Present, _ => Assert.Fail("Stale capture"), canceled.Token);
        canceled.Cancel();
        work.SetResult(frame);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(0, ordinary);
        await SingleScreenshot.DeliverAsync(() => Task.FromResult(frame), Present, null, token);
        Assert.Equal(1, ordinary);
    }

    [Theory]
    [InlineData(0, 30, 100)]
    [InlineData(201, 50, 200)]
    [InlineData(8000, 8000, 16000)]
    public void RejectsOversizedAndInvalidImagesBeforeDecoding(int width, int height, int limit) =>
        Assert.Throws<InvalidDataException>(() => ScreenshotReplacementInput.ValidateDimensions(width, height, limit));
}
