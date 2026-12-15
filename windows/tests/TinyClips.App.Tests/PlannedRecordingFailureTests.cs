using TinyClips.Core.Capture;
using TinyClips.Core.Studio;
using System.Xml.Linq;

namespace TinyClips.App.Tests;

public sealed class PlannedRecordingFailureTests : StudioViewModelTestBase
{
    [Fact]
    public void CameraSegmentCueHasItsOwnRowOutsideTheTimerAndButtons()
    {
        using var stream = typeof(PlannedRecordingFailureTests).Assembly.GetManifestResourceStream("RecordingMarkup.RecordingIndicatorWindow.xaml");
        Assert.NotNull(stream);
        var document = XDocument.Load(stream);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => document.Descendants().Single(element => (string?)element.Attribute(xaml + "Name") == name);
        var cue = Named("CameraSegmentCueText");
        Assert.Same(Named("ControlsBar").Parent, cue.Parent);
        Assert.Equal("2", (string?)cue.Attribute("Grid.Row"));
        Assert.Contains(Named("ElapsedText"), Named("ControlsBar").Descendants());
        Assert.Contains(Named("SegmentCueText"), Named("ControlsBar").Descendants());
        Assert.DoesNotContain(cue, Named("ControlsBar").Descendants());
    }

    [Fact]
    public async Task FailedRetakeReportsErrorAndLeavesExistingTakeActive()
    {
        var id = CreateProject(StudioTimelineEditing.ToTimelineProject);
        var viewModel = await OpenAsync(id, enableTimelineImports: true);
        Assert.True(await viewModel.CreatePlanFromTimelineAsync(TestContext.Current.CancellationToken));
        var segment = Assert.Single(viewModel.Plan!.Segments);
        var takeIds = segment.Takes.Select(take => take.Id).ToArray();
        var activeTake = segment.ActiveTakeId;
        var clips = viewModel.Manifest!.Timeline!.Clips.Select(clip => clip.Id).ToArray();
        const string message = "The microphone couldn't start. Choose another microphone, then try again.";

        var outcome = await viewModel.LandTakeAsync(
            (_, _) => throw new RecordingDeviceStartException(message),
            segment.Id, StudioTakeOrigin.Recorded, TestContext.Current.CancellationToken);

        Assert.Equal(message, outcome.Message);
        Assert.True(viewModel.HasError);
        var after = Assert.Single(viewModel.Plan!.Segments);
        Assert.Equal(segment.Status, after.Status);
        Assert.Equal(activeTake, after.ActiveTakeId);
        Assert.Equal(takeIds, after.Takes.Select(take => take.Id).ToArray());
        Assert.Equal(clips, viewModel.Manifest!.Timeline!.Clips.Select(clip => clip.Id).ToArray());
        await CloseAsync(viewModel);
    }
}
