using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

public sealed class StudioRenderingMathTests
{
    [Theory]
    [InlineData(0, 0, 50, 200, 50)]
    [InlineData(90, 100, 0, 100, 100)]
    [InlineData(45, 25, -25, 175, 125)]
    public void GradientEndpoints_MatchScreenshotEditorDirection(
        double degrees,
        double startX,
        double startY,
        double endX,
        double endY)
    {
        var endpoints = StudioRenderingMath.GradientEndpoints(200, 100, degrees);

        Assert.Equal(startX, endpoints.StartX, 6);
        Assert.Equal(startY, endpoints.StartY, 6);
        Assert.Equal(endX, endpoints.EndX, 6);
        Assert.Equal(endY, endpoints.EndY, 6);
    }

    // Frame rates

    [Theory]
    [InlineData(30, 30, 1)]
    [InlineData(60, 60, 1)]
    [InlineData(25, 25, 1)]
    [InlineData(29.97, 30000, 1001)]
    [InlineData(29.97002997, 30000, 1001)]
    [InlineData(59.94, 60000, 1001)]
    [InlineData(23.976, 24000, 1001)]
    [InlineData(12.5, 25, 2)]
    [InlineData(14.999, 15, 1)]
    [InlineData(7.123, 7123, 1000)]
    [InlineData(29.67, 2967, 100)]
    [InlineData(2500000.0 / 186567, 67, 5)]
    public void FrameRate_KeepsTheExactRate(double framesPerSecond, int numerator, int denominator)
    {
        Assert.Equal(new StudioFrameRate(numerator, denominator), StudioRenderingMath.FrameRate(framesPerSecond));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-30)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void FrameRate_TreatsAnImpossibleRateAs30(double framesPerSecond)
    {
        Assert.Equal(new StudioFrameRate(30, 1), StudioRenderingMath.FrameRate(framesPerSecond));
    }

    [Fact]
    public void FrameRate_IsLimitedToOneTo240()
    {
        Assert.Equal(new StudioFrameRate(240, 1), StudioRenderingMath.FrameRate(1000));
        Assert.Equal(new StudioFrameRate(1, 1), StudioRenderingMath.FrameRate(0.2));
    }

    [Fact]
    public void FrameTimeTicks_RoundsToTheNearestTickAndDoesNotDrift()
    {
        var thirty = new StudioFrameRate(30, 1);
        Assert.Equal(0, thirty.FrameTimeTicks(0));
        Assert.Equal(333_333, thirty.FrameTimeTicks(1));
        Assert.Equal(666_667, thirty.FrameTimeTicks(2));
        Assert.Equal(1_000_000, thirty.FrameTimeTicks(3));
        Assert.Equal(36_000_000_000, thirty.FrameTimeTicks(108_000));

        var ntsc = new StudioFrameRate(30000, 1001);
        Assert.Equal(333_667, ntsc.FrameTimeTicks(1));
        Assert.Equal(10_010_000_000, ntsc.FrameTimeTicks(30000));

        // A week of frames does not overflow.
        Assert.Equal(6_048_000_000_000, thirty.FrameTimeTicks(30L * 604_800));
    }

    // The frame plan

    [Fact]
    public void BuildFramePlan_WithoutEdits_SamplesTheMiddleOfEveryFrame()
    {
        var frames = StudioRenderingMath.BuildFramePlan(Project(), 30);

        Assert.Equal(300, frames.Count);
        for (var index = 0; index < frames.Count; index++)
        {
            Assert.Equal(index, frames[index].Index);
            AssertClose((index + 0.5) / 30, frames[index].OutputTimeSeconds);
            AssertClose((index + 0.5) / 30, frames[index].SourceTimeSeconds);
        }
    }

    [Theory]
    [InlineData(29.97)]
    [InlineData(60)]
    [InlineData(23.976)]
    [InlineData(12.5)]
    public void BuildFramePlan_Trimmed_UsesMiddleOfOutputFrames(double fps)
    {
        var project = Project() with { Edits = new StudioEdits { TrimStart = 1, TrimEnd = 3 } };

        var frames = StudioRenderingMath.BuildFramePlan(project, fps);

        Assert.Equal((int)Math.Floor((2 * fps) + 1e-9), frames.Count);
        AssertClose(1 + (0.5 / fps), frames[0].SourceTimeSeconds);
        AssertClose(1 + (((frames.Count / 2) + 0.5) / fps), frames[frames.Count / 2].SourceTimeSeconds);
        AssertClose(1 + (((frames.Count - 1) + 0.5) / fps), frames[^1].SourceTimeSeconds);
    }

    [Fact]
    public void BuildFramePlan_TrimOffFrameBoundaries_DropsThePartialLastFrame()
    {
        // 4.615 s is 138.45 frames.
        var project = Project() with { Edits = new StudioEdits { TrimStart = 0.525, TrimEnd = 5.14 } };

        var frames = StudioRenderingMath.BuildFramePlan(project, 30);

        Assert.Equal(138, frames.Count);
        AssertClose(0.525 + (0.5 / 30), frames[0].SourceTimeSeconds);
        AssertClose(0.525 + (137.5 / 30), frames[^1].SourceTimeSeconds);
        Assert.True(frames[^1].SourceTimeSeconds < 5.14);
    }

    [Theory]
    [InlineData(0.1, 2.8, 30, 81)]
    [InlineData(0, 4.004, 30000.0 / 1001, 120)]
    [InlineData(1, 1.1, 30, 3)]
    [InlineData(0.3, 0.3 + (1.0 / 30), 30, 1)]
    [InlineData(2, 2.5, 60, 30)]
    public void BuildFramePlan_AWholeNumberOfFramesIsNotLostToRounding(double start, double end, double fps, int expected)
    {
        var project = Project() with { Edits = new StudioEdits { TrimStart = start, TrimEnd = end } };

        Assert.Equal(expected, StudioRenderingMath.BuildFramePlan(project, fps).Count);
    }

    [Fact]
    public void BuildFramePlan_WithACut_JumpsOverIt()
    {
        // Kept: 0.525–2.31 s (1.785 s) and 3.77–5.14 s (1.37 s). 3.155 s is 94.65 frames.
        var project = Project() with
        {
            Edits = new StudioEdits { TrimStart = 0.525, TrimEnd = 5.14, Cuts = [new StudioTimeRange { Start = 2.31, End = 3.77 }] },
        };

        var frames = StudioRenderingMath.BuildFramePlan(project, 30);

        Assert.Equal(94, frames.Count);
        AssertClose(0.525 + (53.5 / 30), frames[53].SourceTimeSeconds);
        AssertClose(3.77 + ((54.5 / 30) - 1.785), frames[54].SourceTimeSeconds);
    }

    [Theory]
    [InlineData(0, 0, 30)]
    [InlineData(0.525, 5.14, 30)]
    [InlineData(1.0 / 3, 9.99, 29.97)]
    [InlineData(2, 7, 60)]
    public void BuildFramePlan_EveryFrameShowsAMomentThatIsKept(double start, double end, double fps)
    {
        var project = Project() with
        {
            Edits = new StudioEdits
            {
                TrimStart = start,
                TrimEnd = end == 0 ? null : end,
                Cuts = [new StudioTimeRange { Start = 3, End = 3.7 }, new StudioTimeRange { Start = 4.01, End = 4.02 }],
            },
        };
        var map = StudioTimeMap.FromProject(project);

        var frames = StudioRenderingMath.BuildFramePlan(project, fps);

        Assert.Equal((int)Math.Floor((map.OutputDuration * fps) + 1e-9), frames.Count);
        var previous = double.NegativeInfinity;
        foreach (var frame in frames)
        {
            Assert.Contains(map.Segments, segment => frame.SourceTimeSeconds >= segment.Start && frame.SourceTimeSeconds < segment.End);
            Assert.True(frame.SourceTimeSeconds > previous);
            previous = frame.SourceTimeSeconds;
        }
    }

    [Fact]
    public void BuildFramePlan_RejectsTrimShorterThanOneFrame()
    {
        var project = Project() with { Edits = new StudioEdits { TrimStart = 0, TrimEnd = 0.01 } };

        var ex = Assert.Throws<InvalidOperationException>(() => StudioRenderingMath.BuildFramePlan(project, 30));

        Assert.Contains("shorter than one output frame", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildFramePlan_RejectsATrimThatLeavesNothing()
    {
        var project = Project() with { Edits = new StudioEdits { TrimStart = 4, TrimEnd = 4 } };

        var ex = Assert.Throws<InvalidOperationException>(() => StudioRenderingMath.BuildFramePlan(project, 30));

        Assert.Contains("Nothing is left", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void BuildFramePlan_RejectsAnImpossibleFrameRate(double fps)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StudioRenderingMath.BuildFramePlan(Project(), fps));
    }

    [Fact]
    public void CheckedFrameCount_RejectsAVideoTooLongToCount()
    {
        Assert.Throws<InvalidOperationException>(() => StudioRenderingMath.CheckedFrameCount(1e9, 60));
    }

    // Camera time

    [Theory]
    [InlineData(0.2, 1.0, 0.8, true)]
    [InlineData(-0.5, 0.1, 0.6, true)]
    [InlineData(2.0, 1.0, -1.0, false)]
    [InlineData(0.0, 3.5, 3.5, false)]
    [InlineData(0.2, 0.2, 0.0, true)]
    [InlineData(0.2, 3.2, 3.0, true)]
    public void CameraTimeMapping_UsesStartOffsetAndVisibility(double offset, double sourceTime, double expectedCameraTime, bool visible)
    {
        var project = WithCameraOffset(offset);

        AssertClose(expectedCameraTime, StudioRenderingMath.CameraSourceTime(project, sourceTime));
        Assert.Equal(visible, StudioRenderingMath.CameraVisible(project, sourceTime));
    }

    [Theory]
    [InlineData(0.2)]
    [InlineData(-0.4)]
    [InlineData(2.5)]
    public void CameraTimeMapping_AgreesWithTheLayoutResolver(double offset)
    {
        var project = WithCameraOffset(offset);
        for (var step = -40; step <= 400; step++)
        {
            var time = step / 30.0;
            var camera = StudioLayoutResolver.Resolve(project, time, 1920, 1080).Camera!.Value;

            Assert.Equal(camera.Visible, StudioRenderingMath.CameraVisible(project, time));
            if (camera.Visible)
            {
                AssertClose(camera.SourceTime, StudioRenderingMath.CameraSourceTime(project, time));
            }
        }
    }

    [Fact]
    public void CameraVisible_IsFalseWithoutACamera()
    {
        var project = Project() with { Sources = new StudioSources { Screen = Project().Sources.Screen } };

        Assert.False(StudioRenderingMath.CameraVisible(project, 1));
        AssertClose(1, StudioRenderingMath.CameraSourceTime(project, 1));
    }

    // Sizes and bitrates

    [Theory]
    [InlineData(1921, 1081, 1000, 1000, 562)]
    [InlineData(2560, 1440, 0, 2560, 1440)]
    [InlineData(9, 16, 15, 8, 16)]
    [InlineData(2560, 4552, 3840, 2160, 3840)]
    [InlineData(1920, 1080, 3840, 1920, 1080)]
    public void ExportSize_ReturnsEvenNumbers(double width, double height, double limit, double expectedWidth, double expectedHeight)
    {
        var size = StudioCanvasMath.ExportSize(new StudioSize(width, height), limit);

        AssertClose(expectedWidth, size.Width);
        AssertClose(expectedHeight, size.Height);
        Assert.Equal(0, (int)size.Width % 2);
        Assert.Equal(0, (int)size.Height % 2);
    }

    [Theory]
    [InlineData(96, true)]
    [InlineData(360, true)]
    [InlineData(576, true)]
    [InlineData(577, false)]
    [InlineData(720, false)]
    [InlineData(2160, false)]
    public void EncodingMatrix_IsBt601UpTo576LinesAndBt709Above(int height, bool bt601)
    {
        var expected = bt601 ? Vortice.MediaFoundation.VideoTransferMatrix.Bt601 : Vortice.MediaFoundation.VideoTransferMatrix.Bt709;

        Assert.Equal(expected, StudioMediaFoundation.EncodingMatrix(height));
    }

    // Click rings

    [Theory]
    [InlineData(0, 20, 3, 0.85)]
    [InlineData(0.225, 31.6, 3, 0.425)]
    [InlineData(0.36, 38.56, 3, 0.17)]
    public void ClickRingGeometry_FollowsSpec(double elapsed, double expectedRadius, double expectedStroke, double expectedAlpha)
    {
        var ok = StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1 + elapsed, Events(), Project(), Screen(), out var ring);

        Assert.True(ok);
        AssertClose(960, ring.CenterX);
        AssertClose(540, ring.CenterY);
        AssertClose(expectedRadius, ring.Radius);
        AssertClose(expectedStroke, ring.StrokeWidth);
        AssertClose(expectedAlpha, ring.Alpha);
    }

    [Theory]
    [InlineData(-0.001)]
    [InlineData(0.4501)]
    [InlineData(5)]
    public void ClickRing_IsNotDrawnOutsideItsDuration(double elapsed)
    {
        Assert.False(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1 + elapsed, Events(), Project(), Screen(), out _));
    }

    [Fact]
    public void ClickRing_AtTheEndOfItsDurationHasFadedOut()
    {
        Assert.False(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1.45, Events(), Project(), Screen(), out var ring));
        Assert.True(ring.Alpha < 1e-9);
    }

    [Fact]
    public void ClickRing_ScalesWithTheCardTheCaptureAndTheCrop()
    {
        // A card half the screen's width: 0.5 canvas pixels per screen pixel.
        var half = new StudioResolvedScreen(new StudioFrameRect(100, 50, 960, 540), new StudioFrameRect(0, 0, 1, 1), 0, default);
        Assert.True(StudioRenderingMath.TryComputeClickRing(Click(0.25, 0.5), 1, Events(), Project(), half, out var ring));
        AssertClose(100 + 240, ring.CenterX);
        AssertClose(50 + 270, ring.CenterY);
        AssertClose(10, ring.Radius);
        AssertClose(1.5, ring.StrokeWidth);

        // A capture at two pixels per point.
        Assert.True(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1, Events(scale: 2), Project(), Screen(), out ring));
        AssertClose(40, ring.Radius);
        AssertClose(6, ring.StrokeWidth);

        // A video twice as wide as the capture it was made from.
        Assert.True(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1, Events(captureWidth: 960), Project(), Screen(), out ring));
        AssertClose(40, ring.Radius);

        // No capture width, or a scale that is not positive: one pixel per point.
        Assert.True(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1, Events(captureWidth: 0), Project(), Screen(), out ring));
        AssertClose(20, ring.Radius);
        Assert.True(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1, Events(scale: 0), Project(), Screen(), out ring));
        AssertClose(20, ring.Radius);

        // The middle half of the screen shown on the whole card: twice the scale, measured from the crop's corner.
        var cropped = new StudioResolvedScreen(new StudioFrameRect(0, 0, 1920, 1080), new StudioFrameRect(0.25, 0.25, 0.5, 0.5), 0, default);
        Assert.True(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.375), 1, Events(), Project(), cropped, out ring));
        AssertClose(960, ring.CenterX);
        AssertClose(270, ring.CenterY);
        AssertClose(40, ring.Radius);
    }

    [Theory]
    [InlineData(0.24, 0.5)]
    [InlineData(0.76, 0.5)]
    [InlineData(0.5, 0.2)]
    [InlineData(0.5, 0.8)]
    public void ClickRing_OutsideTheVisibleSourceIsNotDrawn(double x, double y)
    {
        var cropped = new StudioResolvedScreen(new StudioFrameRect(0, 0, 1920, 1080), new StudioFrameRect(0.25, 0.25, 0.5, 0.5), 0, default);

        Assert.False(StudioRenderingMath.TryComputeClickRing(Click(x, y), 1, Events(), Project(), cropped, out _));
    }

    [Fact]
    public void ClickRing_IsNotDrawnWhenSwitchedOffOrInvisible()
    {
        StudioProject With(StudioClickOverlay clicks) => Project() with { Overlays = new StudioOverlays { Clicks = clicks } };

        Assert.False(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1, Events(), With(new StudioClickOverlay { Enabled = false }), Screen(), out _));
        Assert.False(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1, Events(), With(new StudioClickOverlay { Duration = 0 }), Screen(), out _));
        Assert.False(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1, Events(), With(new StudioClickOverlay { Opacity = 0 }), Screen(), out _));
        Assert.False(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1, Events(), With(new StudioClickOverlay { StrokeWidth = 0 }), Screen(), out _));

        // Opacity above 1 is 1.
        Assert.True(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1, Events(), With(new StudioClickOverlay { Opacity = 4 }), Screen(), out var ring));
        AssertClose(1, ring.Alpha);
    }

    // Click effects

    private const double FixtureTolerance = 1e-9;

    [Fact]
    public void ClickEffects_MatchTheSharedFixtureOfEveryStyle()
    {
        using var document = ReadClickFixture("effects.json");
        var cases = document.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(60, cases.Length);
        foreach (var fixture in cases)
        {
            var center = fixture.GetProperty("center");
            var style = ParseStyle(fixture.GetProperty("style").GetString()!);
            var progress = fixture.GetProperty("progress").GetDouble();
            var drawn = new List<StudioClickPrimitive>();
            StudioClickEffects.Append(
                drawn,
                style,
                center.GetProperty("x").GetDouble(),
                center.GetProperty("y").GetDouble(),
                fixture.GetProperty("diameter").GetDouble(),
                fixture.GetProperty("strokeWidth").GetDouble(),
                fixture.GetProperty("opacity").GetDouble(),
                progress,
                fixture.GetProperty("clickTime").GetDouble());

            AssertPrimitives($"{style} at {progress}", fixture.GetProperty("primitives"), drawn);
        }
    }

    [Theory]
    [InlineData("ring")]
    [InlineData("ripple")]
    [InlineData("pulse")]
    [InlineData("target")]
    [InlineData("burst")]
    [InlineData("confetti")]
    public void ClickEffects_InAFrameMatchTheSharedFixtures(string style)
    {
        using var document = ReadClickFixture($"in-a-frame-{style}.json");
        var root = document.RootElement;
        var project = StudioProjectJson.ReadProject(root.GetProperty("project").GetRawText());
        var events = StudioProjectJson.ReadEvents(root.GetProperty("events").GetRawText());
        Assert.Equal(ParseStyle(style), project.Overlays.Clicks.Style);

        var sawAnEffect = false;
        foreach (var fixture in root.GetProperty("cases").EnumerateArray())
        {
            var time = fixture.GetProperty("time").GetDouble();
            var canvas = fixture.GetProperty("canvas");
            var frame = StudioLayoutResolver.Resolve(project, events, time, canvas.GetProperty("width").GetDouble(), canvas.GetProperty("height").GetDouble());
            var drawn = new List<StudioClickPrimitive>();
            foreach (var click in events.Clicks)
            {
                StudioRenderingMath.TryComputeClickEffect(click, time, events, project, frame.Screen!.Value, drawn);
            }

            var expected = fixture.GetProperty("primitives");
            AssertPrimitives($"{style} at {time} on {canvas}", expected, drawn);
            sawAnEffect |= expected.GetArrayLength() > 0;
        }

        Assert.True(sawAnEffect);
    }

    [Fact]
    public void ConfettiRandomNumbers_MatchTheSharedFixture()
    {
        using var document = ReadClickFixture("confetti-random.json");
        var root = document.RootElement;
        foreach (var item in root.GetProperty("hashes").EnumerateArray())
        {
            Assert.Equal(item.GetProperty("hash").GetUInt32(), StudioClickEffects.Hash(item.GetProperty("input").GetUInt32()));
        }

        foreach (var item in root.GetProperty("random").EnumerateArray())
        {
            var seed = item.GetProperty("seed").GetUInt32();
            var piece = item.GetProperty("piece").GetInt32();
            var values = item.GetProperty("values").EnumerateArray().ToArray();
            for (var slot = 0; slot < values.Length; slot++)
            {
                Assert.True(
                    Math.Abs(values[slot].GetDouble() - StudioClickEffects.Random(seed, piece, slot)) <= 1e-12,
                    $"Seed {seed} piece {piece} number {slot}.");
            }
        }

        foreach (var item in root.GetProperty("seedOfTime").EnumerateArray())
        {
            Assert.Equal(item.GetProperty("seed").GetUInt32(), StudioClickEffects.ConfettiSeed(item.GetProperty("clickTime").GetDouble()));
        }

        foreach (var item in root.GetProperty("hues").EnumerateArray())
        {
            var color = item.GetProperty("color").EnumerateArray().Select(value => (byte)value.GetInt32()).ToArray();
            var expected = item.GetProperty("rgb").EnumerateArray().Select(value => value.GetInt32()).ToArray();
            var (red, green, blue) = StudioClickEffects.RotateHue(color[0], color[1], color[2], item.GetProperty("degrees").GetDouble());
            Assert.True(
                Math.Abs(expected[0] - red) <= 1 && Math.Abs(expected[1] - green) <= 1 && Math.Abs(expected[2] - blue) <= 1,
                $"{string.Join(",", color)} turned by {item.GetProperty("degrees")}: expected {string.Join(",", expected)}, got {red},{green},{blue}.");
        }
    }

    [Fact]
    public void ClickEffect_OfTheRingStyleIsTheSameRingAsBefore()
    {
        var drawn = new List<StudioClickPrimitive>();

        Assert.True(StudioRenderingMath.TryComputeClickEffect(Click(0.5, 0.5), 1.225, Events(), Project(), Screen(), drawn));
        Assert.True(StudioRenderingMath.TryComputeClickRing(Click(0.5, 0.5), 1.225, Events(), Project(), Screen(), out var ring));

        var primitive = Assert.Single(drawn);
        Assert.Equal(StudioClickPrimitiveKind.Ring, primitive.Kind);
        Assert.Equal((ring.CenterX, ring.CenterY, ring.Radius, ring.StrokeWidth, ring.Alpha), (primitive.X, primitive.Y, primitive.Radius, primitive.StrokeWidth, primitive.Alpha));
    }

    [Fact]
    public void ClickEffect_WithoutAStrokeStillDrawsWhatDoesNotNeedOne()
    {
        StudioProject With(StudioClickStyle style) => Project() with
        {
            Overlays = new StudioOverlays { Clicks = new StudioClickOverlay { Style = style, StrokeWidth = 0 } },
        };

        foreach (var style in new[] { StudioClickStyle.Pulse, StudioClickStyle.Confetti })
        {
            var drawn = new List<StudioClickPrimitive>();
            Assert.True(StudioRenderingMath.TryComputeClickEffect(Click(0.5, 0.5), 1.2, Events(), With(style), Screen(), drawn));
            Assert.All(drawn, primitive => Assert.True(primitive.Kind is StudioClickPrimitiveKind.Disc or StudioClickPrimitiveKind.Chip));
        }

        foreach (var style in new[] { StudioClickStyle.Ring, StudioClickStyle.Ripple, StudioClickStyle.Burst })
        {
            Assert.False(StudioRenderingMath.TryComputeClickEffect(Click(0.5, 0.5), 1.2, Events(), With(style), Screen(), []));
        }

        var target = new List<StudioClickPrimitive>();
        Assert.True(StudioRenderingMath.TryComputeClickEffect(Click(0.5, 0.5), 1.2, Events(), With(StudioClickStyle.Target), Screen(), target));
        Assert.Equal(StudioClickPrimitiveKind.Disc, Assert.Single(target).Kind);
    }

    [Fact]
    public void ClickEffect_OutsideItsDurationOrTheVisibleSourceDrawsNothingInAnyStyle()
    {
        foreach (var style in Enum.GetValues<StudioClickStyle>())
        {
            var project = Project() with { Overlays = new StudioOverlays { Clicks = new StudioClickOverlay { Style = style } } };
            Assert.False(StudioRenderingMath.TryComputeClickEffect(Click(0.5, 0.5), 0.99, Events(), project, Screen(), []), $"{style} before the click");
            Assert.False(StudioRenderingMath.TryComputeClickEffect(Click(0.5, 0.5), 1.51, Events(), project, Screen(), []), $"{style} after its duration");
            Assert.False(StudioRenderingMath.TryComputeClickEffect(Click(1.01, 0.5), 1.1, Events(), project, Screen(), []), $"{style} off the screen");
            Assert.True(StudioRenderingMath.TryComputeClickEffect(Click(0.5, 0.5), 1.1, Events(), project, Screen(), []), $"{style} while it plays");
        }
    }

    [Fact]
    public void ClickPrimitiveReach_CoversWhatEachKindDraws()
    {
        var chip = StudioClickPrimitive.CreateChip(100, 50, 30, 10, Math.PI / 4, 1, 0);
        chip.GetReach(out var left, out var top, out var right, out var bottom);
        // A chip reaches half its diagonal, whichever way it is turned, plus the pixel to spare.
        var half = (Math.Sqrt((30 * 30) + (10 * 10)) / 2) + 1;
        AssertClose(100 - half, left);
        AssertClose(50 - half, top);
        AssertClose(100 + half, right);
        AssertClose(50 + half, bottom);

        var line = StudioClickPrimitive.CreateLine(10, 20, 4, 30, 6, 1);
        line.GetReach(out left, out top, out right, out bottom);
        Assert.Equal((0.0, 16.0, 14.0, 34.0), (left, top, right, bottom));

        var ring = StudioClickPrimitive.CreateRing(50, 50, 20, 4, 1);
        ring.GetReach(out left, out top, out right, out bottom);
        Assert.Equal((27.0, 27.0, 73.0, 73.0), (left, top, right, bottom));
    }

    private static StudioClickStyle ParseStyle(string name) => Enum.Parse<StudioClickStyle>(name, ignoreCase: true);

    private static System.Text.Json.JsonDocument ReadClickFixture(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "clicks", name);
        Assert.True(File.Exists(path), $"The click fixture {name} was not copied to {path}.");
        return System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
    }

    private static void AssertPrimitives(string name, System.Text.Json.JsonElement expected, List<StudioClickPrimitive> actual)
    {
        var items = expected.EnumerateArray().ToArray();
        Assert.True(items.Length == actual.Count, $"{name}: expected {items.Length} primitives, got {actual.Count}.");
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var got = actual[i];
            var kind = item.GetProperty("kind").GetString();
            void Number(string field, double value) =>
                Assert.True(
                    Math.Abs(item.GetProperty(field).GetDouble() - value) <= FixtureTolerance * Math.Max(1, Math.Abs(value)),
                    $"{name}, primitive {i} ({kind}) {field}: expected {item.GetProperty(field).GetDouble()}, got {value}.");

            switch (kind)
            {
                case "ring":
                    Assert.Equal(StudioClickPrimitiveKind.Ring, got.Kind);
                    Number("x", got.X);
                    Number("y", got.Y);
                    Number("radius", got.Radius);
                    Number("stroke", got.StrokeWidth);
                    break;
                case "disc":
                    Assert.Equal(StudioClickPrimitiveKind.Disc, got.Kind);
                    Number("x", got.X);
                    Number("y", got.Y);
                    Number("radius", got.Radius);
                    break;
                case "line":
                    Assert.Equal(StudioClickPrimitiveKind.Line, got.Kind);
                    Number("x1", got.X);
                    Number("y1", got.Y);
                    Number("x2", got.X2);
                    Number("y2", got.Y2);
                    Number("stroke", got.StrokeWidth);
                    break;
                default:
                    Assert.Equal(StudioClickPrimitiveKind.Chip, got.Kind);
                    Number("x", got.X);
                    Number("y", got.Y);
                    Number("width", got.Width);
                    Number("height", got.Height);
                    Number("rotation", got.Rotation);
                    Number("hue", got.HueDegrees);
                    break;
            }

            Number("alpha", got.Alpha);
        }
    }

    // Small things

    [Fact]
    public void GradientEndpoints_DefaultsToTheScreenshotEditorDirection()
    {
        var endpoints = StudioRenderingMath.GradientEndpoints(1920, 1080);

        Assert.Equal(210, endpoints.StartX, 6);
        Assert.Equal(-210, endpoints.StartY, 6);
        Assert.Equal(1710, endpoints.EndX, 6);
        Assert.Equal(1290, endpoints.EndY, 6);
    }

    [Fact]
    public void TemporaryOutputPath_StaysNextToOutputAndUsesUnscannedExtension()
    {
        var temp = StudioRenderingMath.TemporaryOutputPath(@"C:\Exports\clip.mp4");

        Assert.Equal(@"C:\Exports", Path.GetDirectoryName(temp));
        Assert.StartsWith(".clip.", Path.GetFileName(temp), StringComparison.Ordinal);
        Assert.EndsWith(StudioRenderingMath.TemporaryExtension, temp, StringComparison.Ordinal);
        foreach (var scanned in new[] { ".png", ".jpg", ".jpeg", ".webp", ".mp4", ".gif" })
        {
            Assert.False(temp.EndsWith(scanned, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void TemporaryOutputPath_IsDifferentEveryTimeAndWorksForAPoster()
    {
        var first = StudioRenderingMath.TemporaryOutputPath(@"C:\Projects\abc\poster.jpg");
        var second = StudioRenderingMath.TemporaryOutputPath(@"C:\Projects\abc\poster.jpg");

        Assert.NotEqual(first, second);
        Assert.Equal(@"C:\Projects\abc", Path.GetDirectoryName(first));
        Assert.StartsWith(".poster.", Path.GetFileName(first), StringComparison.Ordinal);
        Assert.Equal(".", Path.GetDirectoryName(StudioRenderingMath.TemporaryOutputPath("clip.mp4")));
    }

    [Theory]
    [InlineData(1.0, 48000, 48000)]
    [InlineData(0.525, 48000, 25200)]
    [InlineData(1.0 / 3, 48000, 16000)]
    [InlineData(0.00001, 48000, 0)]
    [InlineData(0.0000105, 48000, 1)]
    [InlineData(2.5, 44100, 110250)]
    public void SecondsToSamples_RoundsToTheNearestSample(double seconds, int rate, long expected)
    {
        Assert.Equal(expected, StudioRenderingMath.SecondsToSamples(seconds, rate));
    }

    [Fact]
    public void SecondsToMfTicks_RoundsToTheNearestTick()
    {
        Assert.Equal(10_000_000, StudioRenderingMath.SecondsToMfTicks(1));
        Assert.Equal(166_667, StudioRenderingMath.SecondsToMfTicks(0.5 / 30));
        Assert.Equal(-2_000_000, StudioRenderingMath.SecondsToMfTicks(-0.2));
    }

    private static StudioProject Project() =>
        new()
        {
            Id = "p",
            Sources = new StudioSources
            {
                Screen = new StudioScreenSource { Width = 1920, Height = 1080, Duration = 10, FrameRate = 30 },
                Camera = new StudioCameraSource { Width = 640, Height = 480, Duration = 3, StartOffset = 0.2 },
            },
        };

    private static StudioProject WithCameraOffset(double offset) =>
        Project() with
        {
            Sources = new StudioSources
            {
                Screen = new StudioScreenSource { Width = 1920, Height = 1080, Duration = 10, FrameRate = 30 },
                Camera = new StudioCameraSource { Width = 640, Height = 480, Duration = 3, StartOffset = offset },
            },
        };

    private static StudioEvents Events(double scale = 1, int captureWidth = 1920) =>
        new() { Capture = new StudioCaptureInfo { Width = captureWidth, Height = 1080, Scale = scale } };

    private static StudioClickEvent Click(double x, double y) => new() { T = 1, X = x, Y = y };

    private static StudioResolvedScreen Screen() =>
        new(new StudioFrameRect(0, 0, 1920, 1080), new StudioFrameRect(0, 0, 1, 1), 0, default);

    private static void AssertClose(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= 1e-6, $"Expected {expected}, actual {actual}.");
}
