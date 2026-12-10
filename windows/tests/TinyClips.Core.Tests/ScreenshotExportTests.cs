using System.Collections.Immutable;
using System.Numerics;
using TinyClips.Core.Editing;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.Core.Tests;

public sealed class ScreenshotExportTests
{
    [Theory]
    [InlineData(0, 0, 0.5, 1, 0.5)]
    [InlineData(45, 0, 0, 1, 1)]
    [InlineData(90, 0.5, 0, 0.5, 1)]
    [InlineData(180, 1, 0.5, 0, 0.5)]
    [InlineData(270, 0.5, 1, 0.5, 0)]
    [InlineData(360, 0, 0.5, 1, 0.5)]
    public void GradientMath_CalculatesDirectionEndpoints(
        double degrees, double startX, double startY, double endX, double endY)
    {
        var endpoints = ScreenshotGradientMath.Endpoints(degrees, 100, 100);

        Assert.Equal(startX, endpoints.Start.X, 10);
        Assert.Equal(startY, endpoints.Start.Y, 10);
        Assert.Equal(endX, endpoints.End.X, 10);
        Assert.Equal(endY, endpoints.End.Y, 10);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(45)]
    [InlineData(135)]
    [InlineData(300)]
    public void GradientMath_PreservesAngleAndCoversCornersOnNonSquareFrames(double degrees)
    {
        const double width = 1600;
        const double height = 900;
        var endpoints = ScreenshotGradientMath.Endpoints(degrees, width, height);
        var startX = endpoints.Start.X * width;
        var startY = endpoints.Start.Y * height;
        var dx = endpoints.End.X * width - startX;
        var dy = endpoints.End.Y * height - startY;
        var rendered = Math.Atan2(dy, dx) * 180 / Math.PI;
        if (rendered < 0) rendered += 360;

        Assert.Equal(degrees, rendered, 8);
        var lengthSquared = dx * dx + dy * dy;
        foreach (var (x, y) in new[] { (0d, 0d), (width, 0d), (0d, height), (width, height) })
        {
            var t = ((x - startX) * dx + (y - startY) * dy) / lengthSquared;
            Assert.InRange(t, -1e-9, 1 + 1e-9);
        }
    }

    [Fact]
    public void GradientMath_RejectsNonFiniteDirection() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenshotGradientMath.Endpoints(double.NaN, 100, 100));

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(double.NaN, 100)]
    public void GradientMath_RejectsInvalidFrameSize(double width, double height) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenshotGradientMath.Endpoints(45, width, height));

    [Theory]
    [InlineData(1920, 1080, 100, 1920, 1080)]
    [InlineData(1920, 1080, 50, 960, 540)]
    [InlineData(101, 99, 50, 50, 50)]
    [InlineData(101.9, 99.9, 100, 101, 99)]
    [InlineData(101.9, 99.9, 10, 10, 10)]
    [InlineData(1, 1, 10, 1, 1)]
    public void OutputSize_UsesEstablishedTruncationAndScaleRounding(
        double width, double height, int scale, int expectedWidth, int expectedHeight)
    {
        var size = ScreenshotExportSize.Create(new Size(width, height), scale);

        Assert.Equal(expectedWidth, size.Width);
        Assert.Equal(expectedHeight, size.Height);
        Assert.Equal((int)(float)width, size.RenderWidth);
        Assert.Equal((int)(float)height, size.RenderHeight);
    }

    [Theory]
    [InlineData(ExportFramePreset.Original, 260, 160)]
    [InlineData(ExportFramePreset.Square, 260, 260)]
    [InlineData(ExportFramePreset.LandscapeFourByThree, 260, 195)]
    [InlineData(ExportFramePreset.LandscapeSixteenByNine, 285, 160)]
    [InlineData(ExportFramePreset.PortraitThreeByFour, 260, 347)]
    [InlineData(ExportFramePreset.PortraitNineBySixteen, 260, 463)]
    public void FramePresets_PreservePaddingAndFinalDimensions(
        ExportFramePreset preset, int width, int height)
    {
        var frame = ExportFrameLayout.Create(200, 100, 30, preset,
            ExportHorizontalAlignment.Right, ExportVerticalAlignment.Bottom);
        var size = ScreenshotExportSize.Create(frame.FrameSize, 50);

        Assert.Equal(new Size(width, height), frame.FrameSize);
        Assert.Equal(width - 30 - 200, frame.ImageBounds.X);
        Assert.Equal(height - 30 - 100, frame.ImageBounds.Y);
        Assert.Equal(200, frame.ImageBounds.Width);
        Assert.Equal(100, frame.ImageBounds.Height);
        Assert.Equal((int)Math.Round(width * 0.5), size.Width);
        Assert.Equal((int)Math.Round(height * 0.5), size.Height);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void OutputSize_RejectsUnsupportedScale(int scale) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenshotExportSize.Create(new Size(10, 10), scale));

    [Theory]
    [InlineData(0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void OutputSize_RejectsInvalidFrame(double width) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenshotExportSize.Create(new Size(width, 10), 100));

    [Fact]
    public void CaptureSnapshot_DeepCopiesAllAnnotationData()
    {
        var annotation = new ScreenshotAnnotation
        {
            Tool = EditTool.Text,
            Bounds = new Rect(10, 20, 30, 40),
            Color = Color.FromArgb(255, 1, 2, 3),
            FillColor = Color.FromArgb(96, 4, 5, 6),
            Thickness = 7,
            Text = "synthetic text",
            Number = 8,
            SizeScale = 1.5,
            Redaction = RedactionLevel.Heavy,
            RedactStyle = RedactionStyle.Pixelate,
            Arrow = new ArrowShapeOptions(-0.3, 0.5, 1.5, 2),
            TextColor = Color.FromArgb(255, 9, 10, 11),
            FontSize = 42,
            FontFamily = "Arial",
            Bold = true,
            Italic = true,
            Underline = true,
            Strikethrough = true,
            TextBoxStyle = new TextBoxStyle(
                TextBoxPreset.Dark,
                Color.FromArgb(240, 30, 30, 34),
                Color.FromArgb(56, 255, 255, 255),
                2,
                9,
                5),
            Rotation = 45,
        };
        annotation.Points.Add(new Vector2(12, 34));
        var snapshot = annotation.CaptureSnapshot();
        var expected = new AnnotationSnapshot(EditTool.Text, new Rect(10, 20, 30, 40),
            Color.FromArgb(255, 1, 2, 3), Color.FromArgb(96, 4, 5, 6), 7, "synthetic text",
            8, 1.5, RedactionLevel.Heavy, RedactionStyle.Pixelate, new ArrowShapeOptions(-0.3, 0.5, 1.5, 2),
            snapshot.Points, Color.FromArgb(255, 9, 10, 11), 42, "Arial", true, true, true, true,
            annotation.TextBoxStyle, 45, OutlineColor: Color.FromArgb(255, 0, 0, 0));
        Assert.Equal(expected, snapshot);

        annotation.Points[0] = Vector2.Zero;
        annotation.Points.Clear();
        annotation.Text = "changed";
        annotation.Bounds = new Rect(0, 0, 1, 1);
        annotation.Rotation = 0;
        annotation.Redaction = RedactionLevel.Light;
        annotation.FillColor = default;

        Assert.Equal(expected, snapshot);
        Assert.Equal(new Vector2(12, 34), Assert.Single(snapshot.Points));
        Assert.True(snapshot.IsRotated);
    }

    [Fact]
    public void LensMagnifiesTheCenterAndMasksBeforeResampling()
    {
        var bounds = new Rect(0, 0, 100, 100);
        var region = MagnifyLens.Default.SampleRegion(bounds, 100, 100);
        var side = (int)MagnifyLens.VisualBounds(bounds).Width;
        byte[] Render(bool glass, bool mask)
        {
            var source = new byte[(int)(region.Width * region.Height * 4)];
            for (var i = 0; i < source.Length; i += 4)
            {
                var x = region.X + i / 4 % region.Width;
                source[i + 2] = x is >= 60 and < 63 ? (byte)255 : (byte)0;
                source[i + 3] = 255;
            }
            return new MagnifyLens(2, glass).Render(source, region, bounds,
                mask ? [new Rect(60.4, 0, 2.2, 100)] : [], side, TestContext.Current.CancellationToken);
        }
        byte Red(byte[] pixels, int offset) => pixels[(side / 2 * side + side / 2 + offset) * 4 + 2];

        var plain = Render(glass: false, mask: false);
        var glass = Render(glass: true, mask: false);
        Assert.Equal(0, Red(glass, 11));
        Assert.Equal(255, Red(glass, 22));
        Assert.Equal(Red(plain, 22), Red(glass, 22));
        Assert.NotEqual(Red(plain, 49), Red(glass, 49));
        var masked = Render(glass: true, mask: true);
        for (var offset = 19; offset <= 26; offset++) Assert.Equal(0, Red(masked, offset));
    }

    [Fact]
    public void LensOutsideTheSourceIsTransparentRatherThanAStretchedEdge()
    {
        var lens = new MagnifyLens(2, false);
        var bounds = MagnifyLens.Place(new Point(0, 50), 100, 200, 100);
        var region = lens.SampleRegion(bounds, 200, 100);
        var side = (int)MagnifyLens.VisualBounds(bounds).Width;
        var source = new byte[(int)(region.Width * region.Height * 4)];
        Array.Fill(source, (byte)255);
        var pixels = lens.Render(source, region, bounds, [], side, TestContext.Current.CancellationToken);
        byte Alpha(int x) => pixels[(side / 2 * side + side / 2 + x) * 4 + 3];
        Assert.Equal(0, Alpha(-20));
        Assert.Equal(255, Alpha(20));
        Assert.InRange(Alpha(52), (byte)1, (byte)100);
    }

    [Fact]
    public void CaptureSnapshot_PreservesPointerAppearanceAfterFurtherEdits()
    {
        var appearance = PointerAppearance.Default with
        {
            Style = PointerStyle.Hand,
            Fill = Color.FromArgb(120, 10, 20, 30),
            Stroke = Color.FromArgb(180, 40, 50, 60),
            StrokeWidth = 3,
            Opacity = 0.6,
            Shadow = new PointerShadow(true, 0.4, 8, -3, 5),
        };
        var annotation = new ScreenshotAnnotation { Tool = EditTool.Pointer, Pointer = appearance, Rotation = 30 };

        var snapshot = annotation.CaptureSnapshot();
        annotation.Pointer = PointerAppearance.Default;

        Assert.Equal(appearance, snapshot.Pointer);
        Assert.True(snapshot.IsRotated);
    }

    [Fact]
    public void TextBoxStyle_DecoratesClampsAndScalesBounds()
    {
        var style = new TextBoxStyle(
            TextBoxPreset.Dark,
            Color.FromArgb(255, 0, 0, 0),
            Color.FromArgb(255, 255, 255, 255),
            4,
            8,
            6);

        Assert.Equal(new Rect(0, 10, 50, 60), style.DecoratedBounds(new Rect(10, 20, 30, 40)));
        Assert.Equal(
            new Rect(10, 20, 30, 40),
            style.ContentBounds(style.DecoratedBounds(new Rect(10, 20, 30, 40))));

        var scaled = style.Scale(2);
        Assert.Equal(TextBoxPreset.Custom, scaled.Preset);
        Assert.Equal(8, scaled.BorderWidth);
        Assert.Equal(16, scaled.Padding);
        Assert.Equal(12, scaled.CornerRadius);

        var clamped = (style with { BorderWidth = 100, Padding = -10, CornerRadius = 100 }).AsCustom();
        Assert.Equal(TextBoxStyle.MaximumBorderWidth, clamped.BorderWidth);
        Assert.Equal(0, clamped.Padding);
        Assert.Equal(TextBoxStyle.MaximumCornerRadius, clamped.CornerRadius);
        Assert.Equal(100, (style with { CornerRadius = 150 }).AsCustom().CornerRadius);
    }

    [Theory]
    [InlineData(255, 255, 255, 28, 32, 33, 36)]
    [InlineData(0, 0, 0, 16, 255, 255, 255)]
    [InlineData(0, 120, 215, 16, 255, 255, 255)]
    // Large text keeps white while white holds 3:1.
    [InlineData(148, 148, 148, 28, 255, 255, 255)]
    [InlineData(148, 148, 148, 24, 255, 255, 255)]
    [InlineData(149, 149, 149, 28, 32, 33, 36)]
    // Smaller text takes ink once ink reaches 4.5:1 (5.31:1 here, where white is only 3.03:1).
    [InlineData(148, 148, 148, 23.5, 32, 33, 36)]
    [InlineData(136, 136, 136, 16, 32, 33, 36)]
    [InlineData(135, 135, 135, 16, 255, 255, 255)]
    // Neither color reaches 4.5:1 on pure red, so its small text stays white (4.0:1).
    [InlineData(255, 0, 0, 16, 255, 255, 255)]
    [InlineData(229, 52, 46, 16, 255, 255, 255)]
    public void TextBoxStyle_ChoosesContrastForegroundForTheTextSize(
        byte red, byte green, byte blue, double fontSize,
        byte expectedRed, byte expectedGreen, byte expectedBlue)
    {
        var result = TextBoxStyle.ContrastTextColor(Color.FromArgb(255, red, green, blue), fontSize);

        Assert.Equal(Color.FromArgb(255, expectedRed, expectedGreen, expectedBlue), result);
    }

    [Fact]
    public void RenderState_PreservesOrderingStylingAndCropDimensions()
    {
        var annotations = new List<ScreenshotAnnotation>
        {
            new() { Tool = EditTool.Rectangle },
            new() { Tool = EditTool.Redact },
            new() { Tool = EditTool.Emoji, Rotation = 90, Text = "synthetic sticker" },
        };
        var frame = ExportFrameLayout.Create(320, 180, 40, ExportFramePreset.Square,
            ExportHorizontalAlignment.Left, ExportVerticalAlignment.Bottom);
        var state = new ScreenshotRenderState(annotations.Select(a => a.CaptureSnapshot()).ToImmutableArray(),
            frame, ExportBackgroundStyle.Gradient, Color.FromArgb(255, 1, 2, 3),
            Color.FromArgb(255, 4, 5, 6), 123, 20, 16, true, ScreenshotExportSize.Create(frame.FrameSize, 50));
        annotations.Reverse();
        annotations.Clear();

        Assert.Equal(new[] { EditTool.Rectangle, EditTool.Redact, EditTool.Emoji }, state.Annotations.Select(a => a.Tool));
        Assert.Equal(ExportBackgroundStyle.Gradient, state.BackgroundStyle);
        Assert.Equal(Color.FromArgb(255, 1, 2, 3), state.BackgroundColor);
        Assert.Equal(Color.FromArgb(255, 4, 5, 6), state.BackgroundColor2);
        Assert.Equal(123, state.GradientDirectionDegrees);
        Assert.Equal(20, state.CornerRadius);
        Assert.Equal(16, state.Shadow);
        Assert.Equal(200, state.OutputSize.Width);
        Assert.Equal(200, state.OutputSize.Height);
        var cropFrame = ExportFrameLayout.Create(320, 180, 0, ExportFramePreset.Original,
            ExportHorizontalAlignment.Center, ExportVerticalAlignment.Center);
        var cropSize = ScreenshotExportSize.Create(cropFrame.FrameSize, 100);
        Assert.Equal(320, cropSize.Width);
        Assert.Equal(180, cropSize.Height);
    }

    [Fact]
    public void SavingOlderRevision_DoesNotClearNewerEdits()
    {
        var document = new ScreenshotDocumentRevision();
        document.ReplaceDocument();
        document.MarkEdited();
        var savedRevision = document.Current;
        document.MarkEdited();

        Assert.False(document.IsCurrent(savedRevision, TestContext.Current.CancellationToken));
        Assert.True(document.IsSameDocument(savedRevision));
        Assert.False(document.MarkSaved(savedRevision));
        Assert.True(document.IsDirty);
        Assert.True(document.MarkSaved(document.Current));
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void EditUndoAndReplacement_NeverReviveAnOldRevision()
    {
        var document = new ScreenshotDocumentRevision();
        document.ReplaceDocument();
        var original = document.Current;
        document.MarkEdited();
        var edited = document.Current;
        document.MarkEdited(); // Undo is itself a committed mutation.

        Assert.False(document.IsCurrent(original, TestContext.Current.CancellationToken));
        Assert.False(document.IsCurrent(edited, TestContext.Current.CancellationToken));
        Assert.False(document.MarkSaved(original));
        Assert.True(document.IsDirty);

        document.ReplaceDocument();
        Assert.False(document.IsSameDocument(edited));
        Assert.False(document.MarkSaved(edited));
        Assert.False(document.IsDirty);
        var replacement = document.Current;
        document.Close();
        Assert.False(document.IsCurrent(replacement, TestContext.Current.CancellationToken));
        Assert.False(document.IsSameDocument(replacement));
        Assert.False(document.MarkSaved(replacement));
        Assert.Throws<ObjectDisposedException>(() => document.MarkEdited());
    }

    [Fact]
    public void CanceledRequestAtCurrentRevision_CannotApplyItsSnapshot()
    {
        var document = new ScreenshotDocumentRevision();
        document.ReplaceDocument();
        document.MarkEdited();
        var revision = document.Current;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.True(document.IsCurrent(revision, TestContext.Current.CancellationToken));
        Assert.False(document.IsCurrent(revision, cancellation.Token));
        Assert.True(document.IsDirty);
    }

    [Fact]
    public void NewerRequestAtSameRevision_DoesNotReviveCanceledWork()
    {
        var document = new ScreenshotDocumentRevision();
        document.ReplaceDocument();
        var revision = document.Current;
        using var olderRequest = new CancellationTokenSource();
        using var newerRequest = new CancellationTokenSource();
        olderRequest.Cancel();

        Assert.False(document.IsCurrent(revision, olderRequest.Token));
        Assert.True(document.IsCurrent(revision, newerRequest.Token));
    }

    [Fact]
    public void SourceOwnership_DisposesExactlyOnceAfterLastLease()
    {
        var resource = new TrackedResource();
        var owner = new SharedResource<TrackedResource>(resource);
        var first = owner.Acquire();
        var second = owner.Acquire();

        owner.Dispose();
        owner.Dispose();
        Assert.Throws<ObjectDisposedException>(() => owner.Acquire());
        Assert.Same(resource, first.Value);
        Assert.Equal(0, resource.DisposeCount);
        first.Dispose();
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.Value);
        Assert.Equal(0, resource.DisposeCount);
        second.Dispose();
        second.Dispose();
        Assert.Equal(1, resource.DisposeCount);
    }

    [Fact]
    public async Task LateWorker_AfterReplacementOrClosureKeepsItsLeaseButCannotPublish()
    {
        var document = new ScreenshotDocumentRevision();
        document.ReplaceDocument();
        var revision = document.Current;
        var resource = new TrackedResource();
        var owner = new SharedResource<TrackedResource>(resource);
        var lease = owner.Acquire();
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = Task.Run(async () =>
        {
            using (lease)
            {
                await resume.Task;
                Assert.Same(resource, lease.Value);
                Assert.Equal(0, resource.DisposeCount);
            }
        }, TestContext.Current.CancellationToken);

        document.ReplaceDocument();
        document.Close();
        owner.Dispose();
        Assert.False(document.IsCurrent(revision, TestContext.Current.CancellationToken));
        resume.SetResult();
        await worker;
        Assert.Equal(1, resource.DisposeCount);
    }

    private sealed class TrackedResource : IDisposable
    {
        private int _disposeCount;
        public int DisposeCount => Volatile.Read(ref _disposeCount);
        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }
}
