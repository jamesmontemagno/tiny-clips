using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.Core.Tests;

/// <summary>Applying a style through the live editor, where a project can be several clips or carry a finished caption track.</summary>
public sealed class StudioStyleApplySessionTests : StudioEditorSessionTestBase
{
    private static readonly StudioStyle Loud = new()
    {
        Canvas = new StudioStyleCanvas
        {
            Background = new StudioStyleBackground { Style = StudioBackgroundStyle.Solid, Primary = "#123456", Secondary = null },
        },
        Screen = new StudioStyleScreen { CornerRadius = 0.07, Shadow = 0.9 },
        Camera = new StudioStyleCamera { Shape = StudioCameraShape.Squircle },
        Clicks = new StudioStyleClicks { Color = "#FF0000" },
        Captions = new StudioStyleCaptions { Size = StudioCaptionSize.Small, Position = StudioCaptionPosition.Bottom, Appearance = StudioCaptionAppearance.BoldImpact },
    };

    [Fact]
    public async Task InAProjectOfSeveralClips_TheClipSectionsGoToTheSelectedClipAndTheCanvasToTheWholeProject()
    {
        var id = CreateProject(camera: true);
        Projects.Save(StudioTimelineEditing.ToTimelineProject(Projects.Load(id)));
        var session = await OpenAsync(id);
        session.Scrub(4);
        Assert.True(session.SplitClipAtPlayhead());
        var second = session.SelectedClipId!;
        var first = session.Manifest!.Timeline!.Clips[0];

        // The editor's Project is the selected clip's projection and has no timeline; the manifest does.
        Assert.Null(session.Project!.Timeline);
        Assert.True(StudioStyleChanges.IsMultiClip(session.Manifest));

        var result = session.ApplyStyle(Loud);

        Assert.NotNull(result);
        Assert.True(result.Changed);
        Assert.Equal(StudioStyleSections.Default, result.Applied);
        var clips = session.Manifest!.Timeline!.Clips;
        Assert.Equal("#123456", session.Manifest.Canvas.Background.Primary);
        Assert.Equal(first.Id, clips[0].Id);
        Assert.Equal(first.Screen!.CornerRadius, clips[0].Screen!.CornerRadius);
        Assert.Equal(first.Camera!.Shape, clips[0].Camera!.Shape);
        Assert.Equal(first.Overlays!.Clicks.Color, clips[0].Overlays!.Clicks.Color);
        Assert.Equal(first.Overlays.Captions.Appearance, clips[0].Overlays!.Captions.Appearance);
        Assert.Equal(second, clips[1].Id);
        Assert.Equal(0.07, clips[1].Screen!.CornerRadius);
        Assert.Equal(StudioCameraShape.Squircle, clips[1].Camera!.Shape);
        Assert.Equal("#FF0000", clips[1].Overlays!.Clicks.Color);
        Assert.Equal(StudioCaptionAppearance.BoldImpact, clips[1].Overlays!.Captions.Appearance);

        session.Undo();

        Assert.Equal(2, session.Manifest!.Timeline!.Clips.Length);
        Assert.NotEqual("#123456", session.Manifest.Canvas.Background.Primary);
        Assert.NotEqual(0.07, session.Project!.Screen.CornerRadius);
        Assert.NotEqual(StudioCameraShape.Squircle, session.Project.Camera.Shape);
    }

    [Fact]
    public async Task WhileAFinishedCaptionTrackIsInUse_TheCaptionsLookGoesToTheTrackAndItsOtherSettingsStay()
    {
        var id = CreateProject(duration: 6);
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "finished-captions.json");
        Projects.Save(StudioProjectJson.ReadProject(File.ReadAllText(file)) with { Id = id });
        var session = await OpenAsync(id);
        Assert.True(session.IsReady, session.UnavailableMessage);
        var rootCaptions = session.Manifest!.Overlays.Captions;
        var rootLook = (rootCaptions.Enabled, rootCaptions.Size, rootCaptions.Position, rootCaptions.Appearance);
        Assert.Equal(StudioCaptionSize.Large, session.CurrentStyle!.Captions.Size);

        var result = session.ApplyStyle(Loud, [StudioStyleSection.Captions]);

        Assert.NotNull(result);
        Assert.Equal([StudioStyleSection.Captions], result.Applied);
        var track = session.Manifest!.Timeline!.FinishedCaptions!;
        Assert.Equal((StudioCaptionSize.Small, StudioCaptionPosition.Bottom, StudioCaptionAppearance.BoldImpact), (track.Overlay.Size, track.Overlay.Position, track.Overlay.Appearance));
        Assert.True(track.Overlay.Enabled);
        Assert.Contains("futureStyle", track.Overlay.ExtensionData.Keys);
        var rootAfter = session.Manifest.Overlays.Captions;
        Assert.Equal(rootLook, (rootAfter.Enabled, rootAfter.Size, rootAfter.Position, rootAfter.Appearance));
        Assert.Equal(StudioCaptionAppearance.BoldImpact, session.CurrentStyle!.Captions.Appearance);

        session.Undo();

        Assert.Equal(StudioCaptionSize.Large, session.Manifest!.Timeline!.FinishedCaptions!.Overlay.Size);
        Assert.Equal(StudioCaptionAppearance.ContrastPanel, session.Manifest.Timeline.FinishedCaptions.Overlay.Appearance);
    }
}
