using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Transcription;

namespace TinyClips.Core.Tests;

/// <summary>Proposal, comparison, guarded publication and movie-only omission in the live editor.</summary>
public sealed class StudioEditorSessionFinishedCaptionTests : StudioEditorSessionTestBase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const StudioCaptionInput Finished = StudioCaptionInput.FinishedVideo;
    private const string Subtitles = "1\n00:00:01,250 --> 00:00:01,900\nClick Save\n\n2\n00:00:03,500 --> 00:00:05,000\nDone\n";
    private static readonly StudioCaptionCue Heard = new()
    {
        Id = "heard", Start = 1.25, End = 1.9, Text = "Click Save",
        Words = [new() { Start = 1.25, End = 1.5, Text = "Click" }, new() { Start = 1.5, End = 1.9, Text = "Save" }],
    };

    private async Task<StudioEditorSession> OpenCutAsync(bool withFinished, FakeCaptionGenerator? generator = null, bool withMusic = false)
    {
        var id = CreateProject(duration: 6);
        var file = Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "finished-captions.json");
        var project = StudioProjectJson.ReadProject(File.ReadAllText(file)) with { Id = id };
        if (!withFinished)
        {
            project = project with { SchemaVersion = 3, Timeline = project.Timeline! with { FinishedCaptions = null } };
        }
        if (withMusic)
        {
            var timeline = project.Timeline!;
            var clips = timeline.AudioClips!;
            project = project with { Timeline = timeline with { AudioClips = [clips[0] with { Music = new() { FadeIn = 0.5 } }, clips[1]] } };
            if (timeline.FinishedCaptions is { } finished)
                project = project with { Timeline = project.Timeline! with { FinishedCaptions = finished with { ReviewedMix = StudioFinishedCaptionTrack.Fingerprint(project) } } };
        }

        Projects.Save(project);
        CaptionGenerator = generator;
        var session = await OpenAsync(id);
        Assert.True(session.IsReady, session.UnavailableMessage);
        return session;
    }

    [Fact]
    public async Task MusicVolumeDrag_CoalescesOnlyAudioAndCommitsOnce()
    {
        var session = await OpenCutAsync(withFinished: true, withMusic: true);
        var clips = session.Model!.Manifest.Timeline!.AudioClips!;
        var song = clips[0];
        double LiveGain() => session.Manifest!.Timeline!.AudioClips![0].Volume;
        Assert.False(session.Model.FinishedCaptionsStale);
        Changes.Clear();
        Log.Clear();
        Preview.Calls.Clear();

        session.BeginGesture();
        session.SetAudioClipGain(song.Id, 0.6);
        session.SetAudioClipGain(song.Id, 0.7);
        session.SetAudioClipGain(song.Id, 0.8);
        session.SetAudioClipGain(song.Id, 0.8);
        Assert.Throws<StudioProjectInvalidException>(() => session.SetAudioClipGain(song.Id, double.NaN));
        Assert.Equal(0.8, LiveGain());
        Assert.Equal(0.6, Assert.Single(Preview.AudioSettingsUpdates).Timeline!.AudioClips![0].Volume);
        Advance(15);
        Assert.Single(Preview.AudioSettingsUpdates);
        Advance(1);
        Assert.Equal([0.6, 0.8], Preview.AudioSettingsUpdates.Select(update => update.Timeline!.AudioClips![0].Volume));
        Advance(StudioEditorSession.AutosaveDelay.TotalMilliseconds * 2);
        Assert.Equal(0, LogCount("store.save"));
        Assert.Empty(Preview.Calls);
        Assert.False(session.CanUndo);

        session.SetAudioClipGain(song.Id, 0.85);
        session.SetAudioClipGain(song.Id, 0.9);
        Assert.Equal(Enumerable.Repeat(StudioEditorChanges.AudioClipGain, 5), Changes);
        session.EndGesture();
        Assert.Single(Changes, change => change == StudioEditorChanges.Project);
        Assert.Single(Preview.Calls, call => call == "UpdateProject");
        Assert.Equal(0.9, Preview.LastProject!.Timeline!.AudioClips![0].Volume);
        var edited = session.Model.Manifest.Timeline!.AudioClips!;
        Assert.Equal(song with { Volume = 0.9 }, edited[0]);
        Assert.Same(clips[1], edited[1]);
        Assert.True(session.Model.FinishedCaptionsStale);
        Advance(StudioEditorSession.AutosaveDelay.TotalMilliseconds);
        Assert.Equal(1, LogCount("store.save"));
        Assert.Equal([0.6, 0.8, 0.85], Preview.AudioSettingsUpdates.Select(update => update.Timeline!.AudioClips![0].Volume));
        Assert.Equal(0.9, Projects.Load(session.ProjectId).Timeline!.AudioClips![0].Volume);
        session.Undo();
        Assert.False(session.CanUndo);
        Assert.False(session.Model.FinishedCaptionsStale);
        Assert.Equal(song.Volume, LiveGain());
        session.Redo();
        Assert.Equal(0.9, LiveGain());
    }

    [Fact]
    public async Task ClosingDuringAMusicGainDragKeepsTheUnflushedSample()
    {
        var session = await OpenCutAsync(withFinished: false, withMusic: true);
        const string id = "first";
        session.BeginGesture();
        session.SetAudioClipGain(id, 0.6);
        session.SetAudioClipGain(id, 0.75);

        await FinishAsync(session.CloseAsync());
        Advance(StudioEditorSession.AutosaveDelay.TotalMilliseconds);
        Assert.Single(Preview.AudioSettingsUpdates);
        Assert.Equal(0.75, Projects.Load(session.ProjectId).Timeline!.AudioClips![0].Volume);
    }

    [Fact]
    public async Task DefaultHearsOnlyTheSelectedRecording()
    {
        var generator = new FakeCaptionGenerator();
        var session = await OpenCutAsync(false, generator);
        Assert.True(session.SelectClip("b"));
        var job = session.GenerateCaptionsAsync(StudioCaptionModels.Default);
        Assert.False(generator.IsFinishedInput);
        Assert.Equal(1, generator.InputProject!.SchemaVersion);
        Assert.Null(generator.InputProject.Timeline);
        Assert.Equal("Previous take", Assert.Single(generator.InputProject.Captions.Cues).Text);
        generator.Finish("en", new StudioCaptionCue { Start = 4, End = 5, Text = "Only B" });
        await PumpUntilCompletedAsync(job);

        Assert.Equal(StudioCaptionGenerationOutcome.Generated, (await job).Outcome);
        Assert.Equal("Only B", Assert.Single(session.Project!.Captions.Cues).Text);
        Assert.Equal("Click Delete", Assert.Single(session.Manifest!.Captions.Cues).Text);
        Assert.Null(session.FinishedCaptionDraft);
    }

    [Fact]
    public async Task WholeCutIsDetachedFromSelectionAndDraftIsOutsideSaveAndUndoUntilApply()
    {
        var generator = new FakeCaptionGenerator();
        var session = await OpenCutAsync(false, generator);
        Assert.True(session.SelectClip("b"));
        var job = session.GenerateCaptionsAsync(StudioCaptionModels.Default, Finished);
        Assert.True(generator.IsFinishedInput);
        Assert.NotSame(session.Model!.Manifest, generator.InputProject);
        Assert.Equal(2, generator.InputProject!.Timeline!.Clips.Length);
        Assert.Equal(2, generator.InputProject.Timeline.AudioClips!.Length);
        Assert.Equal(4, StudioTimelineProjection.Duration(generator.InputProject), Precision);
        Assert.Equal(Projects.GetPaths(session.ProjectId).ProjectDirectory, generator.InputPaths!.ProjectDirectory);
        Assert.True(session.SelectClip("a"));
        generator.Finish("en", Heard, new StudioCaptionCue { Start = 3.5, End = 4, Text = "End" });
        await PumpUntilCompletedAsync(job);

        Assert.Equal(StudioCaptionGenerationOutcome.ReadyForReview, (await job).Outcome);
        var draft = Assert.IsType<StudioFinishedCaptionDraft>(session.FinishedCaptionDraft);
        Assert.Equal("Click Save", draft.SelectedCue.Text);
        Assert.Equal("Click Delete", session.GetCurrentTextForDraft());
        Assert.Equal("Click Delete", Assert.Single(session.GetResolvedCaptions()).Text);
        Assert.Equal(1.25, session.ProjectPlayhead, Precision);
        Assert.Equal(2.25, session.Playhead, Precision);
        session.SelectDraftCaption(1);
        Assert.Equal("b", session.SelectedClipId);
        Assert.Equal(3.5, session.ProjectPlayhead, Precision);
        Assert.Equal(5, session.Playhead, Precision);
        session.ReplayDraftCaption();
        Assert.True(Preview.IsPlaying);
        Preview.RaisePosition(4);
        Pump();
        Assert.False(Preview.IsPlaying);
        Assert.Equal(3.5, Preview.Position, Precision);
        session.SetDraftCaptionText("Done");
        Advance(1000);
        Assert.False(session.CanUndo);
        Assert.False(session.HasUnsavedEdits);
        Assert.Equal(3, Projects.Load(session.ProjectId).SchemaVersion);
        Assert.False((await session.ApplyFinishedCaptionsAsync(draft, cancellationToken: Token)).Succeeded);

        var result = await session.ApplyFinishedCaptionsAsync(draft, confirmUpgrade: true, cancellationToken: Token);
        Assert.True(result.Succeeded, result.Message);
        Assert.Null(session.FinishedCaptionDraft);
        Assert.Equal(4, Projects.Load(session.ProjectId).SchemaVersion);
        Assert.True(session.Model.UsesFinishedCaptions);
        Assert.False(session.Model.EditingCaptionOverlay.Enabled);
        Assert.Equal(["Click Save", "Done"], session.GetResolvedCaptions().Select(cue => cue.Text));
        Assert.True(session.SelectCaption(0));
        Assert.Equal("a", session.SelectedClipId);
        Assert.Equal("Click Save", session.SelectedCaption!.Text);
        Assert.Equal(2, session.SelectedCaption.Words.Length);
        Assert.Equal(1.25, session.CaptionPlayhead, Precision);
        Assert.Equal("Click Delete", Assert.Single(session.Project!.Captions.Cues).Text);
        session.Undo();
        Assert.Equal(3, session.Manifest!.SchemaVersion);
        Assert.False(session.Model.UsesFinishedCaptions);
        Assert.False(session.CanUndo);
        session.Redo();
        Assert.True(session.Model.UsesFinishedCaptions);
    }

    [Fact]
    public async Task RegenerationSurvivesAnUnrelatedEditFromADetachedSnapshotAtBothChecks()
    {
        var generator = new FakeCaptionGenerator();
        var session = await OpenCutAsync(true, generator);
        void ChangeCanvas(double padding)
        {
            var snapshot = session.Manifest!;
            var update = snapshot with { Canvas = snapshot.Canvas with { Padding = padding } };
            Assert.True(session.ApplyAutomationProject(update, snapshot.ModifiedAt));
        }

        var job = session.GenerateCaptionsAsync(StudioCaptionModels.Default, Finished);
        ChangeCanvas(0.12);
        generator.Finish("en", Heard);
        await PumpUntilCompletedAsync(job);
        Assert.Equal(StudioCaptionGenerationOutcome.ReadyForReview, (await job).Outcome);
        var draft = Assert.IsType<StudioFinishedCaptionDraft>(session.FinishedCaptionDraft);
        ChangeCanvas(0.16);
        var outcome = await session.ApplyFinishedCaptionsAsync(draft, cancellationToken: Token);

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Single(session.GetResolvedCaptions());
        session.Undo();
        Assert.Equal(0.16, session.Manifest!.Canvas.Padding, Precision);
        Assert.Equal(3, session.GetResolvedCaptions().Length);
    }

    [Fact]
    public async Task RegenerateKeepsTheLookAndOneUndoRestoresCorrectionsAndPriorOutput()
    {
        var generator = new FakeCaptionGenerator();
        var session = await OpenCutAsync(true, generator);
        session.SelectCaption(0);
        session.SetSelectedCaptionText("My correction");
        session.SetFinishedCaptionsActive(false);
        var job = session.GenerateCaptionsAsync(StudioCaptionModels.Default, Finished);
        generator.Finish("en", Heard);
        await PumpUntilCompletedAsync(job);
        var draft = Assert.IsType<StudioFinishedCaptionDraft>(session.FinishedCaptionDraft);
        Assert.True(draft.ReplacesFinishedCaptions);
        Assert.Equal("My correction", session.GetCurrentTextForDraft());
        session.SetDraftCaptionText("Edited proposal");
        var result = await session.ApplyFinishedCaptionsAsync(draft, cancellationToken: Token);
        Assert.True(result.Succeeded, result.Message);
        var model = session.Model!;
        Assert.True(model.UsesFinishedCaptions);
        Assert.True(model.EditingCaptionOverlay.Enabled);
        Assert.Equal(StudioCaptionSize.Large, model.EditingCaptionOverlay.Size);
        var applied = Assert.Single(model.EditingCaptions.Cues);
        Assert.Equal("Edited proposal", applied.Text);
        Assert.Empty(applied.Words);
        Assert.Equal("retained", model.Manifest.Timeline!.FinishedCaptions!.ExtensionData["futureTrack"].GetString());

        session.Undo();
        Assert.False(model.UsesFinishedCaptions);
        Assert.Equal("My correction", model.Manifest.Timeline!.FinishedCaptions!.Cues[0].Text);
        Assert.Equal("Click Delete", Assert.Single(model.EditingCaptions.Cues).Text);
        Assert.Equal(2, model.EditingCaptions.Cues[0].Words.Length);
    }

    [Fact]
    public async Task ImportNeedsNoEngineUsesTheWholeEditedClockAndDiscardedDraftCannotApply()
    {
        var session = await OpenCutAsync(false);
        Assert.False(session.CanGenerateCaptions);
        var imported = session.ImportCaptions(Subtitles, StudioCaptionTiming.EditedVideo, Finished);
        Assert.Equal(2, imported?.Count);
        var draft = Assert.IsType<StudioFinishedCaptionDraft>(session.FinishedCaptionDraft);
        Assert.Equal(1.25, draft.SelectedCue.Start, Precision);
        session.SelectDraftCaption(1);
        Assert.Equal(3.5, draft.SelectedCue.Start, Precision);
        Assert.Equal(4, draft.SelectedCue.End, Precision);
        session.KeepCurrentCaptions();
        Assert.Null(session.FinishedCaptionDraft);
        Assert.False(session.CanUndo);
        session.ImportCaptions(Subtitles, StudioCaptionTiming.EditedVideo, Finished);
        var late = await session.ApplyFinishedCaptionsAsync(draft, confirmUpgrade: true, cancellationToken: Token);
        Assert.False(late.Succeeded);
        Assert.NotSame(draft, session.FinishedCaptionDraft);
        Assert.Equal(3, Projects.Load(session.ProjectId).SchemaVersion);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelAndCloseBothIgnoreAResultThatArrivesLate(bool close)
    {
        var generator = new FakeCaptionGenerator { StopsLate = true };
        var session = await OpenCutAsync(true, generator);
        var job = session.GenerateCaptionsAsync(StudioCaptionModels.Default, Finished);
        var closing = close ? session.CloseAsync() : Task.CompletedTask;
        if (!close) session.CancelCaptionGeneration();
        generator.Finish("en", Heard);
        await PumpUntilCompletedAsync(Task.WhenAll(job, closing));
        Assert.Equal(StudioCaptionGenerationOutcome.Cancelled, (await job).Outcome);
        Assert.Null(session.FinishedCaptionDraft);
        Assert.Equal(3, Projects.Load(session.ProjectId).Timeline!.FinishedCaptions!.Cues.Length);
        Assert.False(session.CanUndo);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ChangesToAudioOrDestinationAreCheckedAtCompletionAndAgainAtApply(bool audio, bool duringReview)
    {
        var generator = new FakeCaptionGenerator();
        var session = await OpenCutAsync(true, generator);
        session.SelectCaption(0);
        var job = session.GenerateCaptionsAsync(StudioCaptionModels.Default, Finished);
        void Change()
        {
            if (audio) session.SetMuted(true);
            else session.SetSelectedCaptionText("Do not overwrite");
        }

        if (!duringReview) Change();
        generator.Finish("en", Heard);
        await PumpUntilCompletedAsync(job);
        if (duringReview)
        {
            var draft = Assert.IsType<StudioFinishedCaptionDraft>(session.FinishedCaptionDraft);
            Change();
            var outcome = await session.ApplyFinishedCaptionsAsync(draft, cancellationToken: Token);
            Assert.Equal(StudioTimelineChangeFailure.StaleLease, outcome.Failure);
        }
        else
        {
            Assert.Equal(StudioCaptionGenerationOutcome.Failed, (await job).Outcome);
            Assert.Null(session.FinishedCaptionDraft);
        }

        Assert.Equal(audio, session.Model!.FinishedCaptionsStale);
        Assert.Equal(audio ? "Click Save" : "Do not overwrite", session.Model.EditingCaptions.Cues[0].Text);
        Assert.Equal(3, session.Model.EditingCaptions.Cues.Length);
    }

    [Fact]
    public async Task ExternalRecordingIsNotCopiedBeforeConsentAndCancelledStagingRollsBack()
    {
        var original = CreateVideoFile("Original");
        var project = Projects.GetOrCreateFlatProject(original, new(1280, 720, 6, 30), "1.9.0");
        var session = await OpenAsync(project.Id);
        var paths = Projects.GetPaths(project.Id);
        var before = File.ReadAllBytes(paths.ProjectJsonPath);
        var files = Directory.GetFiles(paths.ProjectDirectory).Order().ToArray();
        session.ImportCaptions(Subtitles, StudioCaptionTiming.EditedVideo, Finished);
        var draft = Assert.IsType<StudioFinishedCaptionDraft>(session.FinishedCaptionDraft);
        Assert.True(draft.RequiresConversion);
        Assert.True(draft.RequiresCopy);
        Assert.False((await session.ApplyFinishedCaptionsAsync(draft, confirmUpgrade: true, cancellationToken: Token)).Succeeded);
        Assert.Equal(0, LogCount("store.stage"));
        Assert.Equal(before, File.ReadAllBytes(paths.ProjectJsonPath));

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Store.Staged = cancellation.Cancel;
        var cancelled = await session.ApplyFinishedCaptionsAsync(draft, true, true, cancellation.Token);
        Assert.Equal(StudioTimelineChangeFailure.Canceled, cancelled.Failure);
        Assert.Equal(before, File.ReadAllBytes(paths.ProjectJsonPath));
        Assert.Equal(files, Directory.GetFiles(paths.ProjectDirectory).Order().ToArray());
        Assert.Empty(Directory.GetDirectories(paths.ProjectDirectory, ".import-*"));
        Assert.True(session.IsEditable);
        Assert.False(session.CanUndo);

        Store.Staged = null;
        var applied = await session.ApplyFinishedCaptionsAsync(draft, true, true, Token);
        Assert.True(applied.Succeeded, applied.Message);
        Pump();
        var saved = Projects.Load(project.Id);
        Assert.Equal(4, saved.SchemaVersion);
        Assert.False(saved.Sources.Screen.External);
        Assert.Equal("Original", File.ReadAllText(Projects.GetPaths(saved).ScreenPath));
        Assert.True(File.Exists(original));
        session.Undo();
        Pump();
        Assert.Equal(1, session.Manifest!.SchemaVersion);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task ConversionRechecksTheActuallyMeasuredRecordingBeforePublishing()
    {
        var original = CreateVideoFile("Measured");
        // The fake probe measures six seconds when staging, not the five in the old manifest.
        var project = Projects.GetOrCreateFlatProject(original, new(1280, 720, 5, 30), "1.9.0");
        var session = await OpenAsync(project.Id);
        session.ImportCaptions(Subtitles, StudioCaptionTiming.EditedVideo, Finished);
        var outcome = await session.ApplyFinishedCaptionsAsync(session.FinishedCaptionDraft!, true, true, Token);
        Assert.False(outcome.Succeeded);
        Assert.Equal(1, Projects.Load(project.Id).SchemaVersion);
        Assert.True(Projects.Load(project.Id).Sources.Screen.External);
        Assert.Empty(Directory.GetDirectories(Projects.GetPaths(project.Id).ProjectDirectory, ".import-*"));
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task AFailedCopyCannotInstallMediaOrUpgradeTheManifest()
    {
        var original = CreateVideoFile("Original");
        var project = Projects.GetOrCreateFlatProject(original, new(1280, 720, 6, 30), "1.9.0");
        var session = await OpenAsync(project.Id);
        var paths = Projects.GetPaths(project.Id);
        var before = File.ReadAllBytes(paths.ProjectJsonPath);
        var files = Directory.GetFiles(paths.ProjectDirectory).Order().ToArray();
        session.ImportCaptions(Subtitles, StudioCaptionTiming.EditedVideo, Finished);
        Store.Staged = () =>
        {
            var staging = Directory.GetDirectories(paths.ProjectDirectory, ".import-*").Single();
            File.AppendAllText(Directory.GetFiles(staging).Single(), "damaged copy");
        };

        var outcome = await session.ApplyFinishedCaptionsAsync(session.FinishedCaptionDraft!, true, true, Token);
        Assert.False(outcome.Succeeded);
        Assert.Equal(1, LogCount("store.stage"));
        Assert.True(session.IsEditable);
        Assert.NotNull(session.FinishedCaptionDraft);
        Assert.False(session.CanUndo);
        Assert.Equal(before, File.ReadAllBytes(paths.ProjectJsonPath));
        Assert.Equal(files, Directory.GetFiles(paths.ProjectDirectory).Order().ToArray());
        Assert.Empty(Directory.GetDirectories(paths.ProjectDirectory, ".import-*"));
        Assert.Equal("Original", File.ReadAllText(original));
    }

    [Fact]
    public async Task EmptyPlanCannotStartRecognitionOrImport()
    {
        var generator = new FakeCaptionGenerator();
        CaptionGenerator = generator;
        var project = Projects.CreatePlannedProject("Empty", null, "1.9.0");
        var session = await OpenAsync(project.Id);
        Assert.True(session.IsReady);
        Assert.False(session.CanGenerateCaptions);
        Assert.False(session.CanImportCaptions);
        Assert.Equal(StudioCaptionGenerationOutcome.NotStarted,
            (await session.GenerateCaptionsAsync(StudioCaptionModels.Default, Finished)).Outcome);
        Assert.Null(session.ImportCaptions(Subtitles, StudioCaptionTiming.EditedVideo, Finished));
        Assert.Empty(generator.Requests);
    }

    [Fact]
    public async Task AnEarlierPickerCannotReopenReviewAfterANewerImportWasDiscarded()
    {
        var session = await OpenCutAsync(false);
        var picked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var importing = session.ImportCaptionFileAsync(() => picked.Task, StudioCaptionTiming.EditedVideo, Finished);
        session.ImportCaptions(Subtitles, StudioCaptionTiming.EditedVideo, Finished);
        session.KeepCurrentCaptions();
        // The obsolete selection must not even be read.
        picked.SetResult(Path.Combine(Projects.RootDirectory, "No longer available.srt"));
        Assert.Null(await importing);
        Assert.Null(session.FinishedCaptionDraft);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task LateImportCannotReplaceAnEditMadeDuringThePicker()
    {
        var session = await OpenCutAsync(true);
        session.SelectCaption(0);
        var picked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var file = Path.ChangeExtension(CreateVideoFile("Picked"), ".srt");
        File.WriteAllText(file, Subtitles);
        var importing = session.ImportCaptionFileAsync(() => picked.Task, StudioCaptionTiming.EditedVideo, Finished);
        session.SetSelectedCaptionText("Updated while choosing");
        picked.SetResult(file);
        await Assert.ThrowsAsync<InvalidOperationException>(() => importing);
        Assert.Null(session.FinishedCaptionDraft);
        Assert.Equal("Updated while choosing", session.SelectedCaption!.Text);
    }

    [Fact]
    public async Task StaleMovieNeedsAnExplicitOmissionThatNeitherPublishesNorMarksTheProjectExported()
    {
        var session = await OpenCutAsync(true);
        session.SetMuted(true);
        var original = session.Model!.Manifest;
        Assert.True(session.Model.FinishedCaptionsStale);
        Assert.Empty(session.GetResolvedCaptions());
        var path = Projects.GetPaths(session.ProjectId).ProjectJsonPath;
        var before = File.ReadAllBytes(path);
        Assert.Equal(StudioExportOutcome.NotStarted, await session.ExportAsync(() => ExportPath, default));
        Assert.Empty(Exporter.Exports);
        Assert.Contains("review captions", Assert.Single(Errors));

        var export = session.ExportAsync(() => ExportPath, default, selectedTarget: null, choice: null, omitCaptions: true);
        var movie = Assert.Single(Exporter.Exports).Project;
        Assert.True(movie.Timeline!.FinishedCaptions!.Active);
        Assert.False(movie.Timeline.FinishedCaptions.Overlay.Enabled);
        Assert.True(movie.Overlays.Captions.Enabled);
        Exporter.Complete();
        Assert.Equal(StudioExportOutcome.Exported, await FinishAsync(export));
        Assert.True(File.Exists(ExportPath));
        Assert.Empty(Exporter.Posters);
        Assert.Same(original, session.Model.Manifest);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(0, LogCount("store.recordExport"));
        Assert.True(session.HasNeverExported);
        Assert.True(session.Model.EditingCaptionOverlay.Enabled);
        session.MarkFinishedCaptionsReviewed();
        Assert.False(session.Model.FinishedCaptionsStale);
        Assert.Equal("Click Save", session.GetResolvedCaptions()[0].Text);
        session.Undo();
        Assert.True(session.Model.FinishedCaptionsStale);
    }
}
