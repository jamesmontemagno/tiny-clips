using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using Windows.UI;

namespace TinyClips.Core.Tests;

public sealed class StyleSummaryTests
{
    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);

    private static ScreenshotLookStyle Look(ScreenshotLookCanvas canvas) => new(canvas, ScreenshotLookTools.Default);

    [Fact]
    public void ScreenshotSummaryNamesOnlyWhatTheCanvasChanges()
    {
        var gradient = new ScreenshotLookCanvas(LookBackdrop.Gradient, White, White, 35, 52.4, 22, 14,
            LookFrame.Default with { Preset = ExportFramePreset.LandscapeSixteenByNine });
        Assert.Equal("Gradient backdrop · 16:9 · 52 px padding · 22 px corners · Shadow", ScreenshotLookSummary.Describe(Look(gradient)));

        var keep = new ScreenshotLookCanvas(LookBackdrop.Keep, null, null, null, 0, 0, 0, LookFrame.Default);
        Assert.Equal("Keeps your background", ScreenshotLookSummary.Describe(Look(keep)));

        var none = keep with { Backdrop = LookBackdrop.None, Corners = 8 };
        Assert.Equal("No backdrop · 8 px corners", ScreenshotLookSummary.Describe(Look(none)));
    }

    [Fact]
    public void StudioSummaryLeavesOutAnAutomaticAspect()
    {
        var style = new StudioStyle
        {
            Canvas = new StudioStyleCanvas
            {
                Aspect = StudioCanvasAspect.Landscape16X9,
                Background = new StudioStyleBackground { Style = StudioBackgroundStyle.Gradient },
            },
            Camera = new StudioStyleCamera { Shape = StudioCameraShape.Squircle },
        };
        Assert.Equal("Gradient background · 16:9 · Squircle camera", StudioStyleSummary.Describe(style));

        var auto = style with { Canvas = style.Canvas with { Aspect = StudioCanvasAspect.Auto } };
        Assert.Equal("Gradient background · Squircle camera", StudioStyleSummary.Describe(auto));
    }

    [Fact]
    public void StudioSummaryNamesOnlyAPointerThatIsNotTheBuiltInOne()
    {
        var style = new StudioStyle { Pointer = new StudioStylePointer { Smoothing = 0.9, HideWhenIdle = true } };
        Assert.Equal("Gradient background · Circle camera", StudioStyleSummary.Describe(style));

        Assert.Equal("Gradient background · Circle camera · 150% pointer",
            StudioStyleSummary.Describe(style with { Pointer = style.Pointer with { Size = 1.5 } }));
        Assert.Equal("Gradient background · Circle camera · Bouncing pointer",
            StudioStyleSummary.Describe(style with { Pointer = style.Pointer with { ClickBounce = true } }));
        Assert.Equal("Gradient background · Circle camera · 150% bouncing pointer",
            StudioStyleSummary.Describe(style with { Pointer = style.Pointer with { Size = 1.5, ClickBounce = true } }));
    }

    [Fact]
    public void DuplicatedScreenshotStylesGetFreeCopyNames()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var catalog = new ScreenshotLookCatalog(Path.Combine(folder.FullName, "looks.json"));
            var style = Look(new ScreenshotLookCanvas(LookBackdrop.Solid, White, null, null, 10, 4, 0, LookFrame.Default));
            var guide = catalog.Create("Guide", style);

            var first = catalog.Duplicate(guide);
            var second = catalog.Duplicate(guide);
            var ofCopy = catalog.Duplicate(first);

            Assert.Equal(["Guide", "Guide copy", "Guide copy 2", "Guide copy copy"], catalog.Looks.Select(look => look.Name));
            Assert.Equal(guide.Style, second.Style);
            Assert.Equal(4, catalog.Looks.Select(look => look.Id).Distinct().Count());
            Assert.Equal("Guide copy copy", ofCopy.Name);

            catalog.Delete(guide);
            Assert.Throws<InvalidDataException>(() => catalog.Duplicate(guide));
            Assert.Equal(3, catalog.Looks.Length);
        }
        finally { folder.Delete(recursive: true); }
    }
}
