using TinyClips.Core.Capture;
using TinyClips.Core.Studio;

namespace TinyClips.App.Tests;

public sealed class PlannedRecordingFailureTests : StudioViewModelTestBase
{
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
