using TinyClips.App.Models.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Transcription;

namespace TinyClips.App.Tests;

/// <summary>The Captions panel while it makes captions: the model, the progress, and what it says afterwards.</summary>
public sealed class StudioViewModelCaptionGenerationTests : StudioViewModelTestBase
{
    private static readonly StudioCaptionCue Heard = new() { Id = "heard", Start = 1, End = 2, Text = "Hello" };

    private sealed class Generator : IStudioCaptionGenerator
    {
        private readonly TaskCompletionSource<StudioGeneratedCaptions> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HashSet<string> Installed { get; } = [];

        public StudioCaptionModel? Requested { get; private set; }

        public StudioProject? FinishedInput { get; private set; }

        public IProgress<StudioCaptionProgress>? Progress { get; private set; }

        /// <summary>Goes on after being told to stop, as speech recognition does for a while.</summary>
        public bool StopsLate { get; set; }

        public bool IsModelInstalled(StudioCaptionModel model) => Installed.Contains(model.Id);

        public Task<StudioGeneratedCaptions> GenerateFinishedAsync(
            StudioProject project, StudioProjectPaths paths, StudioCaptionModel model,
            IProgress<StudioCaptionProgress>? progress, CancellationToken cancellationToken)
        {
            FinishedInput = project;
            return GenerateAsync(project, paths, model, progress, cancellationToken);
        }

        public async Task<StudioGeneratedCaptions> GenerateAsync(
            StudioProject project,
            StudioProjectPaths paths,
            StudioCaptionModel model,
            IProgress<StudioCaptionProgress>? progress,
            CancellationToken cancellationToken)
        {
            Requested = model;
            Progress = progress;
            if (StopsLate)
            {
                return await _completion.Task.ConfigureAwait(false);
            }

            await using (cancellationToken.Register(() => _completion.TrySetCanceled(cancellationToken)))
            {
                return await _completion.Task.ConfigureAwait(false);
            }
        }

        public void Finish(params StudioCaptionCue[] cues) => _completion.SetResult(new StudioGeneratedCaptions("en", cues));

        public void Fail(string message) => _completion.SetException(new StudioCaptionException(message));
    }

    private async Task<(StudioViewModel ViewModel, Generator Generator)> OpenWithGeneratorAsync(Func<StudioProject, StudioProject>? change = null)
    {
        var generator = new Generator();
        CaptionGenerator = generator;
        return (await OpenAsync(CreateProject(change)), generator);
    }

    /// <summary>Waits for what ran beside the UI thread, and runs what it posted back.</summary>
    private async Task FinishAsync(Task task)
    {
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < limit)
        {
            Pump();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await task;
        Pump();
    }

    [Fact]
    public async Task WithoutAGenerator_ThereIsNothingToStart()
    {
        var viewModel = await OpenAsync(CreateProject());

        Assert.False(viewModel.CanGenerateCaptions);
        Assert.True(viewModel.IsCaptionGenerateVisible);

        await viewModel.GenerateCaptionsAsync();

        Assert.False(viewModel.IsGeneratingCaptions);
        Assert.DoesNotContain(StudioCaptionText.GeneratingMessage, Announcements);
    }

    [Fact]
    public async Task ItUsesTheModelThatWasChosen_AndKeepsTheChoice()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync();
        var small = viewModel.CaptionModelOptions.Single(static option => option.Model.Id == "Small");
        var index = viewModel.CaptionModelOptions.ToList().IndexOf(small);

        viewModel.SelectedCaptionModelIndex = index;
        var generating = viewModel.GenerateCaptionsAsync();

        Assert.Equal("Small", Settings.StudioCaptionModelId);
        Assert.Equal(index, viewModel.SelectedCaptionModelIndex);
        Assert.Same(small.Model, generator.Requested);

        generator.Finish(Heard);
        await FinishAsync(generating);
    }

    [Fact]
    public async Task AModelThatWasRemovedFromTheList_FallsBackToTheDefault()
    {
        var (viewModel, _) = await OpenWithGeneratorAsync();

        Settings.StudioCaptionModelId = "NotAModel";

        Assert.Same(StudioCaptionModels.Default, viewModel.CaptionModelOptions[viewModel.SelectedCaptionModelIndex].Model);
    }

    [Fact]
    public async Task TheButtonAndTheNote_SayWhetherItDownloadsFirst()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync();
        var model = StudioCaptionModels.Default;

        Assert.Equal(StudioCaptionText.GetGenerateActionText(model, isInstalled: false), viewModel.CaptionGenerateActionText);
        Assert.Equal(StudioCaptionText.GetModelNote(model, isInstalled: false), viewModel.CaptionModelNote);

        generator.Installed.Add(model.Id);

        Assert.Equal(StudioCaptionText.GetGenerateActionText(model, isInstalled: true), viewModel.CaptionGenerateActionText);
        Assert.Equal(StudioCaptionText.GetModelNote(model, isInstalled: true), viewModel.CaptionModelNote);
    }

    [Fact]
    public async Task ChoosingFinishedVideoAndAnEnglishOnlyModelDoesNotEditOrDownloadUntilAsked()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync();
        Assert.Equal((int)StudioCaptionInput.SelectedRecording, viewModel.CaptionInputIndex);
        viewModel.CaptionInputIndex = (int)StudioCaptionInput.FinishedVideo;
        viewModel.SelectedCaptionModelIndex = viewModel.CaptionModelOptions.ToList().FindIndex(option => option.Model.IsEnglishOnly);
        Assert.Contains("English only", viewModel.CaptionModelNote);
        Assert.Contains("Download", viewModel.CaptionGenerateActionText);
        Assert.Contains("narration", viewModel.CaptionInputNote);
        Assert.Null(generator.Requested);
        Assert.False(viewModel.CanUndo);

        var generating = viewModel.GenerateCaptionsAsync();
        Assert.Equal(1, generator.FinishedInput!.SchemaVersion);
        generator.Finish(Heard);
        await FinishAsync(generating);
        Assert.True(viewModel.HasFinishedCaptionDraft);
        Assert.Equal("Hello", viewModel.CaptionDraftText);
        Assert.Empty(viewModel.CaptionRows);
        Assert.False(viewModel.CanExportCaptions);
        Assert.False(viewModel.CanUndo);
        viewModel.KeepCurrentCaptions();
        Assert.False(viewModel.HasFinishedCaptionDraft);
        Assert.False(viewModel.CanUndo);
        Assert.Equal(1, viewModel.Manifest!.SchemaVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BufferedCorrectionsWinOverRecognitionAndApply(bool duringReview)
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync(project =>
        {
            var timeline = StudioTimelineEditing.ToTimelineProject(project);
            return StudioFinishedCaptionTrack.Apply(timeline, "en", [Heard with { Text = "Old" }],
                StudioFinishedCaptionTrack.Fingerprint(timeline));
        });
        Assert.True(viewModel.UsesFinishedCaptions);
        Assert.Equal((int)StudioCaptionInput.FinishedVideo, viewModel.CaptionInputIndex);
        viewModel.SelectCaptionRow(0);
        var generating = viewModel.GenerateCaptionsAsync();
        if (!duringReview) viewModel.SetPendingCaptionText("My correction");
        generator.Finish(Heard);
        await FinishAsync(generating);
        Assert.Equal(duringReview, viewModel.HasFinishedCaptionDraft);
        if (duringReview)
        {
            Assert.Equal("Replace finished captions", viewModel.CaptionDraftApplyText);
            viewModel.SetPendingCaptionText("My correction");
            await viewModel.ApplyFinishedCaptionsAsync();
        }

        Assert.Equal(StudioCaptionNoticeKind.Problem, viewModel.CaptionNoticeKind);
        Assert.Equal("My correction", Assert.Single(viewModel.CaptionRows).Text);
        Assert.Equal("My correction", Assert.Single(viewModel.Manifest!.Timeline!.FinishedCaptions!.Cues).Text);
        viewModel.Undo();
        Assert.Equal("Old", Assert.Single(viewModel.CaptionRows).Text);
    }

    [Fact]
    public async Task WhileItRuns_ProgressShows_AndWhatItWouldInterruptIsOff()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync();

        var generating = viewModel.GenerateCaptionsAsync();

        Assert.True(viewModel.IsGeneratingCaptions);
        Assert.False(viewModel.IsCaptionGenerateVisible);
        Assert.False(viewModel.CanGenerateCaptions);
        Assert.False(viewModel.CanSaveProject);
        Assert.Contains(StudioCaptionText.GeneratingMessage, Announcements);

        var progress = new StudioCaptionProgress(StudioCaptionStage.Transcribing, 0.5);
        generator.Progress!.Report(progress);
        Pump();

        Assert.Equal(50, viewModel.CaptionProgressPercent);
        Assert.Equal(StudioCaptionText.GetProgressText(progress), viewModel.CaptionProgressText);

        generator.Finish(Heard);
        await FinishAsync(generating);

        Assert.False(viewModel.IsGeneratingCaptions);
        Assert.True(viewModel.IsCaptionGenerateVisible);
        Assert.True(viewModel.CanSaveProject);
    }

    [Fact]
    public async Task WhenItFinishes_TheListHasTheCaptions_AndItSaysHowMany()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync();

        var generating = viewModel.GenerateCaptionsAsync();
        generator.Finish(Heard);
        await FinishAsync(generating);

        Assert.Equal(["Hello"], viewModel.CaptionRows.Select(static row => row.Text));
        Assert.Equal(StudioCaptionNoticeKind.Done, viewModel.CaptionNoticeKind);
        Assert.Equal(StudioCaptionText.GetGeneratedMessage(1), viewModel.CaptionNoticeMessage);
        Assert.Contains(StudioCaptionText.GetGeneratedMessage(1), Announcements);
    }

    [Fact]
    public async Task WhenItFails_ThePanelSaysWhy_UntilItIsClosed()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync();

        var generating = viewModel.GenerateCaptionsAsync();
        generator.Fail("This recording has no sound to make captions from.");
        await FinishAsync(generating);

        Assert.Equal(StudioCaptionNoticeKind.Problem, viewModel.CaptionNoticeKind);
        Assert.Equal("This recording has no sound to make captions from.", viewModel.CaptionNoticeMessage);
        Assert.False(viewModel.HasError);
        Assert.Empty(viewModel.CaptionRows);
        Assert.True(viewModel.CanGenerateCaptions);

        Time.Advance(StudioCaptionNotice.ShownFor * 2);
        Pump();
        Assert.True(viewModel.IsCaptionNoticeOpen);

        viewModel.IsCaptionNoticeOpen = false;
        Assert.Null(viewModel.CaptionNotice);
    }

    [Fact]
    public async Task HearingNobodySpeak_SaysSo_OffersAnotherModel_AndKeepsTheCaptions()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync(static project => project with
        {
            Captions = new StudioCaptions { Cues = [new StudioCaptionCue { Id = "kept", Start = 1, End = 2, Text = "Kept" }] },
        });

        var generating = viewModel.GenerateCaptionsAsync();
        generator.Finish();
        await FinishAsync(generating);

        var expected = StudioCaptionPanelText.GetNoSpeechMessage(StudioCaptionModels.Default.IsEnglishOnly, hasCaptions: true);
        Assert.Equal(StudioCaptionNoticeKind.NoSpeech, viewModel.CaptionNoticeKind);
        Assert.Equal(StudioCaptionPanelText.NoSpeechTitle, viewModel.CaptionNoticeTitle);
        Assert.Equal(expected, viewModel.CaptionNoticeMessage);
        Assert.EndsWith("The captions are as they were.", expected, StringComparison.Ordinal);
        Assert.True(viewModel.IsCaptionNoticeRetryVisible);
        Assert.Contains($"{StudioCaptionPanelText.NoSpeechTitle}. {expected}", Announcements);
        Assert.Equal(["Kept"], viewModel.CaptionRows.Select(static row => row.Text));

        Time.Advance(StudioCaptionNotice.ShownFor * 2);
        Pump();
        Assert.True(viewModel.IsCaptionNoticeOpen);
    }

    [Fact]
    public async Task NobodyHeardByAnEnglishOnlyModel_SuggestsOneThatHearsOtherLanguages()
    {
        Assert.Contains("not English-only", StudioCaptionPanelText.GetNoSpeechMessage(isEnglishOnly: true, hasCaptions: false), StringComparison.Ordinal);
        var (viewModel, generator) = await OpenWithGeneratorAsync();
        viewModel.SelectedCaptionModelIndex = viewModel.CaptionModelOptions.ToList().FindIndex(static option => option.Model.IsEnglishOnly);

        var generating = viewModel.GenerateCaptionsAsync();
        generator.Finish();
        await FinishAsync(generating);

        Assert.Equal(StudioCaptionPanelText.GetNoSpeechMessage(isEnglishOnly: true, hasCaptions: false), viewModel.CaptionNoticeMessage);
    }

    [Fact]
    public async Task WhenTheWindowIsBehind_ANotificationSaysWhatCameOfIt_InsteadOfAScreenReader()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync();
        var notifications = new List<StudioProjectNotificationEventArgs>();
        viewModel.CaptionNotificationRequested += (_, e) => notifications.Add(e);
        viewModel.IsWindowInFront = static () => false;

        var generating = viewModel.GenerateCaptionsAsync();
        generator.Finish(Heard);
        await FinishAsync(generating);

        var notification = Assert.Single(notifications);
        Assert.Equal(viewModel.ProjectId, notification.ProjectId);
        Assert.Equal("Captions ready", notification.Title);
        Assert.Equal($"{viewModel.ClipName}: {StudioCaptionText.GetGeneratedMessage(1)}", notification.Message);
        Assert.DoesNotContain(StudioCaptionText.GetGeneratedMessage(1), Announcements);
        Assert.Equal(StudioCaptionText.GetGeneratedMessage(1), viewModel.CaptionNoticeMessage);
    }

    [Fact]
    public async Task CancellingSaysSo_AndChangesNothing()
    {
        var (viewModel, _) = await OpenWithGeneratorAsync();

        var generating = viewModel.GenerateCaptionsAsync();
        viewModel.CancelCaptionGeneration();
        await FinishAsync(generating);

        Assert.Equal(StudioCaptionText.CancelledMessage, viewModel.CaptionNoticeMessage);
        Assert.Empty(viewModel.CaptionRows);
        Assert.False(viewModel.IsGeneratingCaptions);

        Time.Advance(StudioCaptionNotice.ShownFor);
        Pump();
        Assert.False(viewModel.IsCaptionNoticeOpen);
    }

    [Fact]
    public async Task WhileItIsStopping_ThePanelSaysSo_AndCancelIsOff()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync();
        generator.StopsLate = true;
        Assert.False(viewModel.CanCancelCaptionGeneration);

        var generating = viewModel.GenerateCaptionsAsync();

        Assert.True(viewModel.CanCancelCaptionGeneration);
        Assert.False(viewModel.IsStoppingCaptionGeneration);

        viewModel.CancelCaptionGeneration();
        viewModel.CancelCaptionGeneration();

        Assert.True(viewModel.IsStoppingCaptionGeneration);
        Assert.False(viewModel.CanCancelCaptionGeneration);
        Assert.True(viewModel.IsGeneratingCaptions);
        Assert.Equal(StudioCaptionText.StoppingMessage, viewModel.CaptionProgressText);
        Assert.Single(Announcements, static message => message == StudioCaptionText.StoppingMessage);

        generator.Progress!.Report(new StudioCaptionProgress(StudioCaptionStage.Transcribing, 0.9));
        Pump();

        Assert.Equal(StudioCaptionText.StoppingMessage, viewModel.CaptionProgressText);

        generator.Finish(Heard);
        await FinishAsync(generating);

        Assert.False(viewModel.IsStoppingCaptionGeneration);
        Assert.False(viewModel.CanCancelCaptionGeneration);
        Assert.Equal(StudioCaptionText.CancelledMessage, viewModel.CaptionNoticeMessage);
        Assert.Empty(viewModel.CaptionRows);
    }

    [Fact]
    public async Task TextBeingTyped_IsKeptBeforeItStarts()
    {
        var (viewModel, generator) = await OpenWithGeneratorAsync(static project => project with
        {
            Captions = new StudioCaptions { Cues = [new StudioCaptionCue { Id = "typo", Start = 1, End = 2, Text = "Typo" }] },
        });
        viewModel.SelectCaptionRow(0);
        viewModel.SetPendingCaptionText("Typed");

        var generating = viewModel.GenerateCaptionsAsync();

        Assert.Equal("Typed", viewModel.CaptionRows[0].Text);

        generator.Finish(Heard);
        await FinishAsync(generating);
        Assert.Equal("Hello", viewModel.CaptionRows[0].Text);
    }

    [Fact]
    public async Task ClosingTheWindowWhileItRuns_LeavesNoCaptions()
    {
        var (viewModel, _) = await OpenWithGeneratorAsync();
        var projectId = viewModel.ProjectId;

        var generating = viewModel.GenerateCaptionsAsync();
        await CloseAsync(viewModel);
        await FinishAsync(generating);

        Assert.Empty(Projects.Load(projectId).Captions.Cues);
        Assert.Null(viewModel.CaptionNotice);
    }
}
