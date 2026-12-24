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
        Assert.Equal(StudioFinishedCaptionTrack.ReviewMessage, viewModel.ErrorMessage);
        Assert.Equal(0, destinations);
        viewModel.ChooseExportWithoutCaptionsOptions = _ => Task.FromResult(true);
        var export = viewModel.ExportAsync();
        Pump();
        Assert.Equal(StudioExportOutcome.Exported, await export.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(viewModel.HasError);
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

    [Fact]
    public async Task AudioRetryClearsTheExportFailureButNotAnUnrelatedError()
    {
        var model = await OpenAsync(CreateProject());
        Directory.CreateDirectory(VideosFolder);
        var destination = Path.Combine(VideosFolder, "existing.m4a");
        File.WriteAllText(destination, "original");
        model.ChooseAudioExportOptions = _ => Task.FromResult(true);
        model.ChooseAudioExportFile = (_, _, _) => Task.FromResult<string?>(destination);

        Assert.Equal(StudioExportOutcome.NotStarted, await model.ExportAudioAsync());
        Assert.Contains("never replaces", model.ErrorMessage, StringComparison.Ordinal);

        await ExportToAsync("retry.m4a");
        Assert.True(model.IsAudioExportedOpen);
        Assert.False(model.HasError);

        Assert.Equal(StudioExportOutcome.NotStarted, await model.ExportAudioAsync());
        model.ShowError("The preview could not be shown.");
        await ExportToAsync("another.m4a");
        Assert.Equal("The preview could not be shown.", model.ErrorMessage);

        async Task ExportToAsync(string name)
        {
            destination = Path.Combine(VideosFolder, name);
            var export = model.ExportAudioAsync();
            for (var turns = 0; turns < 200 && !export.IsCompleted; turns++)
            {
                Pump();
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
            Assert.True(export.IsCompleted, "The audio export did not finish.");
            Assert.Equal(StudioExportOutcome.Exported, await export);
        }
    }

    [Fact]
    public async Task AudioExportAsksTheFormatThenANewFileRemembersTheChoiceAndLeavesTheProjectAlone()
    {
        var model = await OpenAsync(CreateProject());
        Directory.CreateDirectory(VideosFolder);
        var videos = 0;
        model.Exported += (_, _) => videos++;
        (StudioAudioExportFormat Format, StudioExportQuality Quality)? offered = null;
        string? suggestedFolder = null;
        string? suggestedName = null;
        StudioAudioExportFormat? askedFormat = null;
        model.ChooseAudioExportOptions = options =>
        {
            offered = (options.Format, options.Quality);
            options.Format = StudioAudioExportFormat.Mp3;
            options.Quality = StudioExportQuality.Small;
            return Task.FromResult(true);
        };
        model.ChooseAudioExportFile = (folder, name, format) =>
        {
            (suggestedFolder, suggestedName, askedFormat) = (folder, name, format);
            return Task.FromResult<string?>(Path.Combine(folder, name));
        };

        Assert.True(model.CanExportAudio);
        var outcome = model.ExportAudioAsync();
        for (var turns = 0; turns < 200 && !outcome.IsCompleted; turns++)
        {
            Pump();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Equal(StudioExportOutcome.Exported, await outcome);
        Assert.Equal(StudioAudioExportFormat.M4a, offered?.Format);
        Assert.Equal(StudioExportQuality.High, offered?.Quality);
        Assert.Equal(VideosFolder, suggestedFolder);
        Assert.Equal("Recording.mp3", suggestedName);
        Assert.Equal(StudioAudioExportFormat.Mp3, askedFormat);
        Assert.True(File.Exists(Path.Combine(VideosFolder, "Recording.mp3")));
        Assert.Equal(StudioAudioExportFormat.Mp3, Settings.StudioAudioExportFormat);
        Assert.Equal(StudioExportQuality.Small, Settings.StudioAudioExportQuality);
        Assert.True(model.IsAudioExportedOpen);
        Assert.Equal("Saved Recording.mp3", model.AudioExportedMessage);
        Assert.Equal("Exporting…", model.ExportingText);
        Assert.Equal(0, videos);
        Assert.Empty(Projects.Load(model.ProjectId).Exports);

        model.IsAudioExportedOpen = false;
        Assert.Null(model.AudioExportedPath);

        // The next export offers what was chosen, and a file that is there already is never replaced.
        model.ChooseAudioExportOptions = options =>
        {
            offered = (options.Format, options.Quality);
            return Task.FromResult(true);
        };
        Assert.Equal(StudioExportOutcome.NotStarted, await model.ExportAudioAsync());
        Assert.Equal(StudioAudioExportFormat.Mp3, offered?.Format);
        Assert.Equal(StudioExportQuality.Small, offered?.Quality);
        Assert.Contains("never replaces", model.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal("sound", File.ReadAllText(Path.Combine(VideosFolder, "Recording.mp3")));
    }

    [Fact]
    public async Task OnlyOneExportOfAnyKindIsChosenAtATime()
    {
        var model = await OpenAsync(CreateProject());
        Assert.True(await model.AddHighlightAsync(new StudioHighlightRange(1, 3), "Intro"));
        Pump();
        var audioOptions = new TaskCompletionSource<bool>();
        var videoAsked = 0;
        model.ChooseAudioExportOptions = _ => audioOptions.Task;
        model.ChooseExportOptions = _ => { videoAsked++; return Task.FromResult(false); };
        model.ChooseExportFile = (_, _) => { videoAsked++; return Task.FromResult<string?>(null); };

        var audio = model.ExportAudioAsync();
        Assert.False(audio.IsCompleted);
        Assert.Equal(StudioExportOutcome.NotStarted, await model.ExportAsync());
        Assert.Equal(StudioExportOutcome.NotStarted, await model.ExportSelectedHighlightAsync());
        Assert.Equal(StudioExportOutcome.NotStarted, await model.ExportAudioAsync());
        Assert.Equal(0, videoAsked);

        audioOptions.SetResult(false);
        for (var turns = 0; turns < 200 && !audio.IsCompleted; turns++)
        {
            Pump();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Equal(StudioExportOutcome.Cancelled, await audio);
        Assert.Equal(StudioExportOutcome.Cancelled, await model.ExportSelectedHighlightAsync());
        Assert.Equal(1, videoAsked);
    }

    [Fact]
    public async Task AudioExportIsOffWhileNothingCanBeHeardAndAsksNothing()
    {
        var model = await OpenAsync(CreateProject());
        var asked = 0;
        model.ChooseAudioExportOptions = _ => { asked++; return Task.FromResult(true); };
        model.ChooseAudioExportFile = (_, _, _) => { asked++; return Task.FromResult<string?>(null); };

        model.IsMuted = true;
        Pump();

        Assert.False(model.CanExportAudio);
        Assert.True(model.CanExport);
        Assert.Equal(StudioAudioExportPresets.NoSoundMessage, model.ExportAudioToolTip);
        Assert.Equal(StudioExportOutcome.NotStarted, await model.ExportAudioAsync());
        Assert.Equal(0, asked);

        model.IsMuted = false;
        Pump();
        Assert.True(model.CanExportAudio);
        Assert.Equal(StudioExportOutcome.Cancelled, await model.ExportAudioAsync());
        Assert.Equal(2, asked);
    }
}
