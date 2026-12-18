using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Tests;

public sealed class StudioDestinationFlowTests : StudioViewModelTestBase
{
    [Fact]
    public async Task StaleFinishedCaptionsRequireAnExplicitMovieOnlyAnswerEvenWithDrawingOff()
    {
        var id = CreateProject(project =>
        {
            var timeline = StudioTimelineEditing.ToTimelineProject(project);
            return StudioFinishedCaptionTrack.Apply(timeline, "en",
                [new() { Start = 1, End = 2, Text = "Review" }], StudioFinishedCaptionTrack.Fingerprint(timeline));
        });
        var viewModel = await OpenAsync(id);
        viewModel.IsMuted = true;
        Assert.True(viewModel.IsCaptionReviewRequired);
        Assert.Equal(StudioClosePrompt.Draft, viewModel.GetClosePrompt());
        var output = Path.Combine(Projects.RootDirectory, "Without.mp4");
        var ordinary = 0;
        var destinations = 0;
        viewModel.ChooseExportOptions = _ => { ordinary++; return Task.FromResult(true); };
        viewModel.ChooseExportFile = (_, _) => { destinations++; return Task.FromResult<string?>(output); };
        Assert.Equal(StudioExportOutcome.NotStarted, await viewModel.ExportAsync());
        viewModel.ChooseExportWithoutCaptionsOptions = _ => Task.FromResult(false);
        Assert.Equal(StudioExportOutcome.Cancelled, await viewModel.ExportAsync());
        Assert.Equal(0, destinations);
        viewModel.ChooseExportWithoutCaptionsOptions = _ => Task.FromResult(true);
        var export = viewModel.ExportAsync();
        Pump();
        Assert.Equal(StudioExportOutcome.Exported, await export.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(0, ordinary);
        Assert.Equal(1, destinations);
        Assert.True(File.Exists(output));
        Assert.True(viewModel.UsesFinishedCaptions);
        Assert.True(viewModel.IsCaptionReviewRequired);
        Assert.Empty(Projects.Load(id).Exports);
    }

    [Fact]
    public async Task ExportOptionsAreAskedBeforeTheFileAndCancellingThemAsksNothingElse()
    {
        var model = await OpenAsync(CreateProject());
        StudioExportOptionsModel? offered = null;
        var filesAsked = 0;
        model.ChooseExportOptions = options =>
        {
            offered = options;
            return Task.FromResult(false);
        };
        model.ChooseExportFile = (_, _) =>
        {
            filesAsked++;
            return Task.FromResult<string?>(null);
        };

        Assert.Equal(StudioExportOutcome.Cancelled, await model.ExportAsync());

        Assert.Equal(StudioExportChoice.Default.Quality, offered?.Choice.Quality);
        Assert.Equal(0, filesAsked);
        Assert.False(model.IsExporting);
    }

    [Fact]
    public async Task ExportUsesTheOptionsChosenAndOffersThemNextTime()
    {
        var model = await OpenAsync(CreateProject());
        var chosen = new StudioExportChoice(StudioExportResolution.P480, StudioExportQuality.Small);
        var folder = Path.Combine(Path.GetTempPath(), "tinyclips-export-options-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        StudioExportChoice? offeredNext = null;
        model.ChooseExportOptions = options =>
        {
            options.Choice = chosen;
            return Task.FromResult(true);
        };
        model.ChooseExportFile = (_, name) => Task.FromResult<string?>(Path.Combine(folder, name));
        try
        {
            var outcome = model.ExportAsync();
            for (var turns = 0; turns < 200 && !outcome.IsCompleted; turns++)
            {
                Pump();
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            Assert.Equal(StudioExportOutcome.Exported, await outcome);
            Assert.Equal("Exports at 854 × 480", model.ExportSizeText);

            model.ChooseExportOptions = options =>
            {
                offeredNext = options.Choice;
                return Task.FromResult(false);
            };
            Assert.Equal(StudioExportOutcome.Cancelled, await model.ExportAsync());
            Assert.Equal(chosen, offeredNext);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task EveryOpenEditorsHeaderFollowsAResolutionChosenElsewhereUntilItCloses()
    {
        var settings = CreateSettings();
        var first = await OpenAsync(CreateProject(), settings: settings);
        var second = await OpenAsync(CreateProject(), settings: settings);
        var raised = new List<string?>();
        second.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.Equal("Exports at 1920 × 1080", second.ExportSizeText);

        settings.StudioExportResolution = StudioExportResolution.P720;

        // It comes on the UI thread, wherever the setting was changed from.
        Assert.DoesNotContain(nameof(StudioViewModel.ExportSizeText), raised);
        Pump();
        Assert.Contains(nameof(StudioViewModel.ExportSizeText), raised);
        Assert.Equal("Exports at 1280 × 720", second.ExportSizeText);

        await CloseAsync(second);
        raised.Clear();
        settings.StudioExportResolution = StudioExportResolution.P480;
        Pump();

        Assert.DoesNotContain(nameof(StudioViewModel.ExportSizeText), raised);
        Assert.Equal("Exports at 854 × 480", first.ExportSizeText);
    }

    [Fact]
    public async Task CancelledExportAsksWithConfiguredDefaultsAndStartsNothing()
    {
        var model = await OpenAsync(CreateProject());
        string? suggestedFolder = null;
        string? suggestedName = null;
        model.ChooseExportFile = (folder, name) =>
        {
            suggestedFolder = folder;
            suggestedName = name;
            return Task.FromResult<string?>(null);
        };
        var outcome = await model.ExportAsync();
        Assert.Equal(StudioExportOutcome.Cancelled, outcome);
        Assert.EndsWith("Videos", suggestedFolder, StringComparison.Ordinal);
        Assert.Equal("Recording.mp4", suggestedName);
        Assert.False(model.IsExporting);
        Assert.Empty(Projects.Load(model.ProjectId).Exports);
    }

    [Fact]
    public async Task SavedAndReopenedProjectDefaultsToItsOwnFolder()
    {
        var id = CreateProject();
        var folder = Path.Combine(Projects.RootDirectory, "Saved");
        Projects.SaveProjectFolder(id, folder, cancellationToken: TestContext.Current.CancellationToken);
        var file = Path.Combine(folder, "Saved.tinyclips");
        StudioProjectDestination.Remember(Projects, id, file);
        var model = await OpenAsync(id);
        model.ChooseExportFile = (place, name) =>
        {
            Assert.Equal(folder, place);
            Assert.Equal("Recording.mp4", name);
            return Task.FromResult<string?>(null);
        };
        Assert.Equal(StudioExportOutcome.Cancelled, await model.ExportAsync());
        Assert.Equal(file, model.SavedProjectFile);
    }

    [Fact]
    public async Task OverlappingPickerRequestsAreCoalesced()
    {
        var model = await OpenAsync(CreateProject());
        var selection = new TaskCompletionSource<string?>();
        var asks = 0;
        model.ChooseExportFile = (_, _) =>
        {
            asks++;
            return selection.Task;
        };
        var first = model.ExportAsync();
        Assert.Equal(StudioExportOutcome.NotStarted, await model.ExportAsync());
        selection.SetResult(null);
        Assert.Equal(StudioExportOutcome.Cancelled, await first);
        Assert.Equal(1, asks);
    }

    [Fact]
    public async Task SaveAsHasADistinctCommand()
    {
        var model = await OpenAsync(CreateProject());
        var save = 0;
        var saveAs = 0;
        model.SaveProjectRequested += (_, _) => save++;
        model.SaveProjectAsRequested += (_, _) => saveAs++;
        model.Run(StudioShortcutAction.SaveProject);
        model.Run(StudioShortcutAction.SaveProjectAs);
        Assert.Equal(1, save);
        Assert.Equal(1, saveAs);
    }
}
