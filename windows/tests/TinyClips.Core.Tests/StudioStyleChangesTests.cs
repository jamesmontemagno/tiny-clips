using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioStyleChangesTests
{
    private static readonly StudioStyle Other = new()
    {
        Canvas = new StudioStyleCanvas
        {
            Aspect = StudioCanvasAspect.Square,
            Background = new StudioStyleBackground { Style = StudioBackgroundStyle.Solid, Primary = "#101010", Secondary = null },
            MarkDefaults = new StudioMarkDefaults { Arrow = new StudioArrowMarkDefaults { Fill = "#FF8800" } },
        },
        Screen = new StudioStyleScreen { CornerRadius = 0.1 },
        Camera = new StudioStyleCamera { Mirror = false },
        Clicks = new StudioStyleClicks { Size = 80 },
        Pointer = new StudioStylePointer { ClickBounce = true },
        Captions = new StudioStyleCaptions { Position = StudioCaptionPosition.Top },
    };

    [Fact]
    public void AStyleThatIsTheSameAsTheProjectMatchesInEverySection()
    {
        var rows = StudioStyleChanges.Compare(new StudioStyle(), new StudioStyle(), hasImageBackground: false);

        Assert.Equal(StudioStyleSections.All, rows.Select(row => row.Section));
        Assert.All(rows, row =>
        {
            Assert.False(row.Differs);
            Assert.Equal(StudioStyleChanges.AlreadyMatches, row.Summary);
        });
    }

    [Fact]
    public void EachSectionIsComparedOnItsOwn()
    {
        var rows = StudioStyleChanges.Compare(new StudioStyle(), Other, hasImageBackground: false);

        Assert.All(rows, row => Assert.True(row.Differs, row.Title));
        var camera = StudioStyleChanges.Compare(new StudioStyle(), new StudioStyle { Camera = new StudioStyleCamera { Mirror = false } }, false);
        Assert.Equal([StudioStyleSection.Camera], camera.Where(row => row.Differs).Select(row => row.Section));
        var pointer = StudioStyleChanges.Compare(new StudioStyle(), new StudioStyle { Pointer = new StudioStylePointer { Size = 2 } }, false);
        Assert.Equal([StudioStyleSection.Pointer], pointer.Where(row => row.Differs).Select(row => row.Section));
    }

    [Fact]
    public void AnImageBackgroundIsSkippedAndFrameStartsOff()
    {
        var rows = StudioStyleChanges.Compare(new StudioStyle(), Other, hasImageBackground: true);
        var background = rows.Single(row => row.Section == StudioStyleSection.Background);

        Assert.Equal(StudioStyleSkipReasons.Image, background.Skipped);
        Assert.Equal("Skipped: this project uses an image", background.Summary);
        Assert.False(background.Differs);
        var selection = StudioStyleChanges.DefaultSelection(rows);
        Assert.DoesNotContain(StudioStyleSection.Background, selection);
        Assert.DoesNotContain(StudioStyleSection.Frame, selection);
        Assert.Contains(StudioStyleSection.Screen, selection);
    }

    [Fact]
    public void ADefaultSelectionIsEverythingButTheFrame()
    {
        var rows = StudioStyleChanges.Compare(new StudioStyle(), Other, hasImageBackground: false);

        Assert.Equal(StudioStyleSections.Default, StudioStyleChanges.DefaultSelection(rows));
    }

    [Fact]
    public void OnlyAMultiClipProjectGetsTheClipNote()
    {
        Assert.Null(StudioStyleChanges.ClipNote(false));
        Assert.Contains("selected clip", StudioStyleChanges.ClipNote(true));
    }

    [Fact]
    public void ALookMatchesAStyleWhenNoDefaultSectionDiffers_WhateverItsFrame()
    {
        var framed = new StudioStyle { Canvas = new StudioStyleCanvas { Aspect = StudioCanvasAspect.Square, Padding = 0.3 } };

        Assert.True(StudioStyleChanges.Matches(new StudioStyle(), framed, hasImageBackground: false));
        Assert.False(StudioStyleChanges.Matches(new StudioStyle(), Other, hasImageBackground: false));
        Assert.True(StudioStyleChanges.Matches(new StudioStyle(), new StudioStyle { Canvas = new StudioStyleCanvas { Background = Other.Canvas.Background } }, hasImageBackground: true));
    }

    [Fact]
    public void TheStatusNamesTheStyleChosenLastAndSaysWhetherTheLookMovedAway()
    {
        var plain = new StudioSavedStyle(Guid.NewGuid(), "Plain", null, new StudioStyle());
        var bold = new StudioSavedStyle(Guid.NewGuid(), "Bold", null, Other);
        StudioSavedStyle[] styles = [plain, bold];

        var unchanged = StudioStyleChanges.Status(Other, styles, bold.Id, hasImageBackground: false);
        Assert.Equal(bold, unchanged.Style);
        Assert.False(unchanged.IsModified);

        var moved = StudioStyleChanges.Status(new StudioStyle(), styles, bold.Id, hasImageBackground: false);
        Assert.Equal(bold, moved.Style);
        Assert.True(moved.IsModified);
    }

    [Fact]
    public void WithoutAChosenStyleTheStatusIsTheFirstStyleTheLookMatches_OrNone()
    {
        var plain = new StudioSavedStyle(Guid.NewGuid(), "Plain", null, new StudioStyle());
        var bold = new StudioSavedStyle(Guid.NewGuid(), "Bold", null, Other);

        var found = StudioStyleChanges.Status(Other, [plain, bold], chosenId: null, hasImageBackground: false);
        Assert.Equal(bold, found.Style);
        Assert.False(found.IsModified);

        // A chosen style that was deleted falls back to what the look matches.
        Assert.Equal(plain, StudioStyleChanges.Status(new StudioStyle(), [plain, bold], Guid.NewGuid(), false).Style);

        var custom = StudioStyleChanges.Status(new StudioStyle { Clicks = new StudioStyleClicks { Size = 33 } }, [plain, bold], null, false);
        Assert.Null(custom.Style);
        Assert.False(custom.IsModified);
        Assert.Null(StudioStyleChanges.Status(Other, [], null, false).Style);
    }

    [Fact]
    public void AResultNamesWhatWasAppliedAndSkipped()
    {
        var text = StudioStyleChanges.DescribeResult(new StudioStyleApplyResult(
            [StudioStyleSection.Screen, StudioStyleSection.Clicks],
            [new StudioStyleSkip(StudioStyleSection.Background, StudioStyleSkipReasons.Image)],
            true));

        Assert.Equal("Applied: Screen card, Click highlights. Skipped: Background (this project uses an image).", text);
    }
}

public sealed class StudioStyleDraftTests
{
    [Fact]
    public void ValuesOutsideTheRangesAreBroughtInsideAndAnImageBecomesSolid()
    {
        var style = StudioStyleDraft.Normalize(new StudioStyle
        {
            Canvas = new StudioStyleCanvas
            {
                Padding = 3,
                Background = new StudioStyleBackground { Style = StudioBackgroundStyle.Image, Primary = "#abcdef", Secondary = null, GradientDirectionDegrees = 900 },
            },
            Screen = new StudioStyleScreen { CornerRadius = -1, Shadow = double.NaN },
            Camera = new StudioStyleCamera { BorderWidth = 1, BorderColor = "red" },
            Clicks = new StudioStyleClicks { Size = 1, StrokeWidth = 99, Opacity = 0, Duration = 50, Color = "#00ff00" },
        });

        Assert.Equal(StudioStyleDraft.PaddingMaximum, style.Canvas.Padding);
        Assert.Equal(StudioBackgroundStyle.Solid, style.Canvas.Background.Style);
        Assert.Equal("#ABCDEF", style.Canvas.Background.Primary);
        Assert.Null(style.Canvas.Background.Secondary);
        Assert.Equal(360, style.Canvas.Background.GradientDirectionDegrees);
        Assert.Equal(0, style.Screen.CornerRadius);
        Assert.Equal(new StudioStyle().Screen.Shadow, style.Screen.Shadow);
        Assert.Equal(StudioStyleDraft.CameraBorderWidthMaximum, style.Camera.BorderWidth);
        Assert.Equal(new StudioStyle().Camera.BorderColor, style.Camera.BorderColor);
        Assert.Equal(StudioStyleDraft.ClickSizeMinimum, style.Clicks.Size);
        Assert.Equal(StudioStyleDraft.ClickStrokeMaximum, style.Clicks.StrokeWidth);
        Assert.Equal(StudioStyleDraft.ClickOpacityMinimum, style.Clicks.Opacity);
        Assert.Equal(StudioStyleDraft.ClickDurationMaximum, style.Clicks.Duration);
        Assert.Equal("#00FF00", style.Clicks.Color);
    }

    [Fact]
    public void AnImageWithASecondColorBecomesAGradient_ColorsDropTheirAlpha_AndRangesAreTheContractOnes()
    {
        var style = StudioStyleDraft.Normalize(new StudioStyle
        {
            Canvas = new StudioStyleCanvas
            {
                Background = new StudioStyleBackground { Style = StudioBackgroundStyle.Image, Primary = "#11223344", Secondary = "#aabbccdd" },
            },
            Camera = new StudioStyleCamera { BorderColor = "#12345" },
            Clicks = new StudioStyleClicks { Size = 9, Duration = 0.05 },
        });

        Assert.Equal(StudioBackgroundStyle.Gradient, style.Canvas.Background.Style);
        Assert.Equal(("#112233", "#AABBCC"), (style.Canvas.Background.Primary, style.Canvas.Background.Secondary));
        Assert.Equal(new StudioStyle().Camera.BorderColor, style.Camera.BorderColor);
        Assert.Equal((10d, 0.1), (style.Clicks.Size, style.Clicks.Duration));
        Assert.Equal(2d, StudioStyleDraft.Normalize(new StudioStyle { Clicks = new StudioStyleClicks { Duration = 3 } }).Clicks.Duration);
    }

    [Fact]
    public void ANewStyleIsTheBuiltInOneAndANameThatIsTakenGetsANumber()
    {
        Assert.True(StudioStyleDraft.New().ContentEquals(new StudioStyle()));
        Assert.Equal("Ocean", StudioStyleDraft.SuggestName("Ocean", []));
        Assert.Equal("Ocean 3", StudioStyleDraft.SuggestName(" Ocean ", ["ocean", "Ocean 2"]));
        Assert.Equal("New style", StudioStyleDraft.SuggestName("  ", []));
    }

    [Fact]
    public void TheReportIsPutInPlainLanguage()
    {
        var report = new StudioStyleFromScreenshotReport(["arrow"], ["padding"], ["backgroundKeep"], ["fonts"]);
        var lines = StudioStyleReportText.Describe(report);

        Assert.Equal(4, lines.Count);
        Assert.Equal(StudioStyleReportText.NotBroughtOver, lines[3].Bucket);
        Assert.Equal("Fonts", lines[3].Text);
        Assert.DoesNotContain(lines, line => line.Text is "arrow" or "padding" or "backgroundKeep" or "fonts");
    }
}
