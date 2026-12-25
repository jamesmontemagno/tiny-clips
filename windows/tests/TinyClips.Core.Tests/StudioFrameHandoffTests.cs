using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

/// <summary>
/// Studio's finished video handed to the other editors: the part Make GIF takes, the GIF editor's
/// input it becomes, and the frame an Agent saves.
/// </summary>
public sealed class StudioFrameHandoffTests : StudioEditorSessionTestBase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void MakeGifStartsAtThePlayheadAndSaysWhatItCannotMake()
    {
        Assert.Equal(new StudioGifRange(2, 7), StudioGifRange.Default(2, 60));
        Assert.Equal(new StudioGifRange(1.5, 4), StudioGifRange.Default(1.5, 4));
        // Less than a second after the playhead: the last five seconds, or all of a shorter video.
        Assert.Equal(new StudioGifRange(55, 60), StudioGifRange.Default(59.5, 60));
        Assert.Equal(new StudioGifRange(0, 3), StudioGifRange.Default(2.9, 3));
        Assert.Equal(new StudioGifRange(0, 5), StudioGifRange.Default(double.NaN, 60));
        Assert.Equal(new StudioGifRange(0, 0), StudioGifRange.Default(1, 0));

        Assert.Null(StudioGifRange.Problem(0, 30, 60));
        Assert.Equal("There is no video to make a GIF from.", StudioGifRange.Problem(0, 1, 0));
        Assert.Equal("Choose times within the video.", StudioGifRange.Problem(-0.1, 1, 60));
        Assert.Equal("Choose times within the video.", StudioGifRange.Problem(50, 60.1, 60));
        Assert.Equal("Set the end after the start.", StudioGifRange.Problem(5, 5, 60));
        Assert.Equal("Choose 30 seconds or less.", StudioGifRange.Problem(0, 30.1, 60));

        Assert.Equal("Launch Demo GIF.gif", StudioGifInput.SuggestedName("Launch Demo."));
        Assert.Equal("Step 1 GIF.gif", StudioGifInput.SuggestedName("Step: 1"));
        Assert.Equal(StudioGifInput.DefaultName, StudioGifInput.SuggestedName("  "));
    }

    [Fact]
    public async Task MakeGifDrawsTheFinishedVideoForTheGifEditor()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation and Direct3D are only on Windows.");
        var (project, paths) = RenderedProject();
        var snapshot = new StudioKitSnapshot(project, paths, new StudioEvents(), Exporter, StudioTimelineProjection.Duration(project));

        await using var gif = await StudioGifInput.PrepareAsync(snapshot, new(0, snapshot.Duration), 10, 32, "Render GIF.gif", Token);

        Assert.Equal(GifSelectionOrigin.Studio, gif.Origin);
        Assert.True(gif.IsVideo);
        Assert.InRange(gif.Width, 2, 32);
        Assert.Equal((0, 0), (gif.Width % 2, gif.Height % 2));
        Assert.InRange(gif.Count, (int)Math.Floor(snapshot.Duration * 10), (int)Math.Ceiling(snapshot.Duration * 10));
        using var reader = gif.OpenReader();
        var last = await reader.ReadAsync(gif.Count - 1, Token);
        Assert.Equal((gif.Width, gif.Height), (last.Width, last.Height));
        Assert.Contains(last.BgraPixels, value => value != 0);
    }

    [Fact]
    public async Task MakeGifRefusesARangeItCannotMakeAndCaptionsThatNeedReview()
    {
        var (project, paths) = RenderedProject();
        var snapshot = new StudioKitSnapshot(project, paths, new StudioEvents(), Exporter, 1);
        var empty = await Assert.ThrowsAsync<StudioProjectInvalidException>(() =>
            StudioGifInput.PrepareAsync(snapshot, new(0.5, 0.5), 10, 32, "x.gif", Token));
        Assert.Equal("Set the end after the start.", empty.Message);

        var fixture = StudioProjectJson.ReadProject(StudioFinishedCaptionTests.Fixture());
        var captions = fixture.Timeline!.FinishedCaptions!;
        var stale = fixture with
        {
            Timeline = fixture.Timeline with
            {
                FinishedCaptions = captions with { Active = true, ReviewedMix = "mix1:" + new string('0', 64), Overlay = captions.Overlay with { Enabled = true } },
            },
        };
        Assert.True(StudioFinishedCaptionTrack.WouldDrawStale(stale));
        var review = await Assert.ThrowsAsync<StudioProjectInvalidException>(() =>
            StudioGifInput.PrepareAsync(new StudioKitSnapshot(stale, paths, new StudioEvents(), Exporter, 5), new(0, 2), 10, 32, "x.gif", Token));
        Assert.Equal(StudioFinishedCaptionTrack.ReviewMessage, review.Message);
    }

    [Fact]
    public void AgentsSaveAFrameAsANewPngDirectlyInTheVideoFolderAtATimeInTheVideo()
    {
        var folder = Path.GetDirectoryName(ExportPath)!;
        Directory.CreateDirectory(folder);
        Assert.Equal(Path.Combine(folder, "Frame.PNG"),
            AutomationStudioFrameExport.Destination(Path.Combine(folder, "Frame.PNG"), folder + Path.DirectorySeparatorChar));

        File.WriteAllText(Path.Combine(folder, "Taken.png"), "x");
        foreach (var bad in new[]
        {
            Path.Combine(folder, "Frame.jpg"),
            Path.Combine(folder, ".png"),
            Path.Combine(folder, "Inner", "Frame.png"),
            Path.Combine(Path.GetDirectoryName(folder)!, "Frame.png"),
            "Frame.png",
            @"\\?\" + Path.Combine(folder, "Frame.png"),
            Path.Combine(folder, "taken.PNG"),
        })
        {
            var error = Assert.Throws<AutomationException>(() => AutomationStudioFrameExport.Destination(bad, folder));
            Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
        }

        // The video's length itself is its last frame.
        Assert.Equal(0, AutomationStudioFrameExport.Time(new JsonObject { ["time"] = 0 }, 4.5));
        Assert.Equal(4.5, AutomationStudioFrameExport.Time(new JsonObject { ["time"] = 4.5 }, 4.5));
        foreach (var bad in new JsonNode?[] { null, -0.1, 4.6, "1", true })
        {
            var parameters = new JsonObject { ["time"] = bad };
            var error = Assert.Throws<AutomationException>(() => AutomationStudioFrameExport.Time(parameters, 4.5));
            Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
            Assert.Contains("(4.5 s)", error.Message);
        }
    }

    // The rendering fixture: a native recording with a cut and a speed change, then a rotated import.
    private (StudioProject Project, StudioProjectPaths Paths) RenderedProject()
    {
        var id = CreateProject(writeScreenFile: false);
        var directory = Projects.GetPaths(id).ProjectDirectory;
        foreach (var name in new[] { "native.mp4", "flat.mp4" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "StudioMediaFixtures", name), Path.Combine(directory, name));
        }

        File.WriteAllText(Path.Combine(directory, "recording-events.json"), """{"schemaVersion":1,"clicks":[]}""");
        Projects.Save(StudioProjectJson.ReadProject(StudioAudioExporterTests.RenderFixture.Replace("render-test", id, StringComparison.Ordinal)));
        var project = Projects.Load(id);
        return (project, Projects.GetPaths(project));
    }
}
