using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Rendering;
using TinyClips.Core.Studio.Transcription;

namespace TinyClips.Core.Tests;

public sealed class StudioVoiceCleanupProjectTests
{
    [Fact]
    public void RoundTripsSharedCleanupAndTracksOnlyActiveSettingsForReview()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StudioFixtures", "timeline", "voice-cleanup.json"));
        var project = StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(StudioProjectJson.ReadProject(json)));
        Assert.False(StudioFinishedCaptionTrack.IsStale(project));
        var cleanup = project.Timeline!.Clips[0].Audio!.Cleanup!.Microphone!;
        Assert.Equal(1, cleanup.ExtensionData["futureEffect"].GetInt32());
        var model = new StudioEditorModel(project);
        model.BeginEditingGroup();
        model.SetVoiceCleanup(false, null, cleanup with { NoiseStrength = 0.6 });
        model.SetVoiceCleanup(false, null, cleanup with { NoiseStrength = 0.3 });
        model.CommitEditingGroup();
        Assert.True(StudioFinishedCaptionTrack.IsStale(model.Manifest));
        model.Undo();
        Assert.False(StudioFinishedCaptionTrack.IsStale(model.Manifest));
        model.SetVoiceCleanup(false, null, cleanup with { LevelStrength = 0.95 });
        Assert.False(StudioFinishedCaptionTrack.IsStale(model.Manifest));
        Assert.Throws<StudioProjectInvalidException>(() =>
            StudioProjectJson.ReadProject(json.Replace("\"noiseStrength\": 0.75", "\"noiseStrength\": 2", StringComparison.Ordinal)));
    }
}

public sealed class StudioFinishedCaptionMixTests : StudioEditorSessionTestBase
{
    [Fact]
    public void FinishedReviewUsesCleanupOnTheAuthorizedRecordingWithoutWritingIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation is only on Windows.");
        var id = CreateProject(writeScreenFile: false);
        var paths = Projects.GetPaths(id);
        var file = Path.Combine(paths.ProjectDirectory, "original.wav");
        var random = new Random(855);
        using (var wav = new NAudio.Wave.WaveFileWriter(file, new NAudio.Wave.WaveFormat(48000, 16, 2)))
        {
            for (var i = 0; i < 144000; i++)
            {
                var noise = (random.NextDouble() * 2 - 1) * 0.05;
                var voice = i >= 96000 ? 0.10 * Math.Sin(2 * Math.PI * 1000 * i / 48000) : 0;
                wav.WriteSample((float)(noise + voice));
                wav.WriteSample((float)(noise + voice));
            }
        }
        var before = File.ReadAllBytes(file);
        var project = Projects.Load(id) with
        {
            Sources = new() { Screen = new() { Duration = 3, External = true, File = file, Width = 640, Height = 360 } },
        };
        var authorized = Projects.GetPaths(project);
        var token = TestContext.Current.CancellationToken;
        var plain = StudioCaptionGenerator.ReadFinishedSound(project, authorized, null, token);
        var cleaned = StudioCaptionGenerator.ReadFinishedSound(project with
        {
            Audio = new() { Cleanup = new() { System = new() { ReduceNoise = true, NoiseStrength = 1 } } },
        }, authorized, null, token);
        static double Rms(float[] samples) => Math.Sqrt(samples[16000..32000].Average(value => value * value));
        Assert.True(20 * Math.Log10(Rms(cleaned) / Rms(plain)) < -12);
        Assert.InRange(Level(cleaned, 1000, 2.5), 0.075, 0.125);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    private static void WriteTones(string path, int seconds, Func<double, int> frequency)
    {
        const int rate = 48000;
        using var writer = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(rate, 16, 2));
        for (var i = 0; i < rate * seconds; i++)
        {
            var t = (double)i / rate;
            var value = (float)(0.2 * Math.Sin(2 * Math.PI * frequency(t) * t));
            writer.WriteSample(value);
            writer.WriteSample(value);
        }
    }

    // Detect one marker in a 50 ms window, even when several voices play at once.
    private static double Level(float[] samples, int hz, double time)
    {
        const int rate = StudioCaptionAudio.SampleRate;
        var sine = 0d;
        var cosine = 0d;
        var window = samples.AsSpan((int)(time * rate) - rate / 40, rate / 20);
        for (var i = 0; i < window.Length; i++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * hz * i / rate);
            sine += window[i] * sin;
            cosine += window[i] * cos;
        }
        return 2 * double.Hypot(sine, cosine) / window.Length;
    }

    private sealed class MarkerRecognizer : IStudioCaptionGenerator
    {
        public float[] Heard { get; private set; } = [];
        public bool IsModelInstalled(StudioCaptionModel model) => true;

        public Task<StudioGeneratedCaptions> GenerateAsync(StudioProject project, StudioProjectPaths paths,
            StudioCaptionModel model, IProgress<StudioCaptionProgress>? progress, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Finished generation must not read the selected recording.");

        public Task<StudioGeneratedCaptions> GenerateFinishedAsync(StudioProject project, StudioProjectPaths paths,
            StudioCaptionModel model, IProgress<StudioCaptionProgress>? progress, CancellationToken cancellationToken)
        {
            Heard = StudioCaptionGenerator.ReadFinishedSound(project, paths, progress, cancellationToken);
            var text = Level(Heard, 1200, 1.5) > Level(Heard, 440, 1.5) ? "Click Save" : "Click Delete";
            return Task.FromResult(new StudioGeneratedCaptions("en", [new() { Start = 1.25, End = 2.75, Text = text }]));
        }
    }

    [Fact]
    public async Task RecognitionHearsOnlyTheCorrectionAndTheDraftAndSubtitlesStayOnTheProjectClock()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation is only on Windows.");
        var fixture = StudioProjectJson.ReadProject(StudioFinishedCaptionTests.Fixture());
        var source = fixture.MediaSources![0];
        var id = CreateProject();
        var directory = Projects.GetPaths(id).ProjectDirectory;
        WriteTones(Path.Combine(directory, "screen.wav"), 6, t => t switch { >= 1 and < 2 => 660, >= 4 => 880, _ => 440 });
        WriteTones(Path.Combine(directory, "narration-test.wav"), 5, t => t >= 4 ? 1600 : 1200);
        Projects.Save(fixture with
        {
            Id = id,
            SchemaVersion = 3,
            MediaSources = [source with { Sources = source.Sources with { Screen = source.Sources.Screen with { File = "screen.wav" } } }],
            Timeline = fixture.Timeline! with { FinishedCaptions = null },
        });
        var recognizer = new MarkerRecognizer();
        CaptionGenerator = recognizer;
        var session = await OpenAsync(id);
        var job = session.GenerateCaptionsAsync(StudioCaptionModels.Default, StudioCaptionInput.FinishedVideo);
        await PumpUntilCompletedAsync(job);
        var result = await job;
        Assert.True(result.Outcome == StudioCaptionGenerationOutcome.ReadyForReview, result.Message);
        var mix = recognizer.Heard;
        Assert.InRange(mix.Length, 63990, 64000);
        Assert.Equal(.075, Level(mix, 440, .5), .003);
        Assert.Equal(0, Level(mix, 660, 1.1), .001);
        Assert.Equal(0, Level(mix, 440, 1.5), .001);
        Assert.Equal(.1, Level(mix, 1200, 1.5), .003);
        Assert.Equal(.1, Level(mix, 1200, 2.25), .003);
        Assert.Equal(.2, Level(mix, 1600, 2.25), .003);
        Assert.Equal(0, Level(mix, 440, 2.625), .001);
        Assert.Equal(.025, Level(mix, 880, 2.625), .003);
        Assert.Equal(.075 * .25, Level(mix, 440, 2.875), .003);
        Assert.Equal(.075, Level(mix, 880, 2.875), .003);
        Assert.Equal(0, Level(mix, 880, 3.75), .001);
        Assert.Equal(.1, Level(mix, 1200, 3.75), .003);

        var draft = Assert.IsType<StudioFinishedCaptionDraft>(session.FinishedCaptionDraft);
        Assert.Equal("Click Save", draft.SelectedCue.Text);
        Assert.Equal("Click Delete", session.GetCurrentTextForDraft());
        Assert.Equal(3, Projects.Load(id).SchemaVersion);
        var applied = await session.ApplyFinishedCaptionsAsync(draft, confirmUpgrade: true,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(applied.Succeeded, applied.Message);
        session.SetCaptionsDrawn(true);
        var resolved = session.GetResolvedCaptions();
        Assert.Equal(new(1.25, 2.75, "Click Save"), Assert.Single(resolved));
        Assert.Equal("Click Save", StudioCaptionTrack.DrawnTextAt(session.Model!.Manifest, 1.5));
        foreach (var file in new[] { StudioCaptionFiles.WriteVtt(resolved), StudioCaptionFiles.WriteSrt(resolved) })
        {
            Assert.Equal("Click Save", Assert.Single(StudioCaptionFiles.Read(file).Cues).Text);
            Assert.DoesNotContain("Delete", file);
        }
        session.SetFinishedCaptionsActive(false);
        Assert.True(session.SelectCaption(0));
        Assert.Equal("Click Delete", session.SelectedCaption!.Text);
        session.SetSelectedCaptionText("Original");
        Assert.Equal("Original", session.SelectedCaption!.Text);
    }

    [Fact]
    public void SingleRecordingUsesTheAuthorizedExternalFileAndKeepsSilentTimeWithoutConverting()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation is only on Windows.");
        var id = CreateProject(writeScreenFile: false);
        var paths = Projects.GetPaths(id);
        var file = Path.Combine(paths.ProjectDirectory, "original.wav");
        WriteTones(file, 1, _ => 440);
        var project = Projects.Load(id) with
        {
            Sources = new() { Screen = new() { Duration = 1, External = true, File = file, Width = 640, Height = 360 } },
            Edits = new()
            {
                Speed = [new() { Start = 0, End = .2, Rate = 2 }, new() { Start = .4, End = .6, Rate = 2 },
                        new() { Start = .8, End = 1, Rate = 2 }]
            },
        };
        var authorized = Projects.GetPaths(project);
        var token = TestContext.Current.CancellationToken;
        var samples = StudioCaptionGenerator.ReadFinishedSound(project, authorized, null, token);
        Assert.InRange(samples.Length, 11190, 11200);
        foreach (var t in new[] { .05, .35, .65 }) Assert.Equal(0, Level(samples, 440, t), .001);
        foreach (var t in new[] { .2, .5 }) Assert.Equal(.2, Level(samples, 440, t), .003);
        Assert.Throws<StudioCaptionException>(() =>
            StudioCaptionGenerator.ReadFinishedSound(project with { Audio = new() { Muted = true } }, authorized, null, token));
        Assert.Equal(1, Projects.Load(id).SchemaVersion);
        Assert.False(File.Exists(paths.ScreenPath));
    }
}

public sealed class StudioFinishedCaptionTests
{
    internal static string Fixture(string name = "finished-captions.json", string directory = "timeline") =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StudioFixtures", directory, name));

    private static StudioProject Reopen(StudioProject project) =>
        StudioProjectJson.ReadProject(StudioProjectJson.WriteProject(project));

    [Fact]
    public void NativeV4WithoutATrackIsNotAnEmptyReviewedTrack()
    {
        var json = Fixture("native-recording-v4.json");
        var project = StudioProjectJson.ReadProject(json);
        foreach (var input in new[] { json, json.Replace("\"clips\":", "\"finishedCaptions\": null, \"clips\":") })
        {
            var saved = StudioProjectJson.WriteProject(StudioProjectJson.ReadProject(input));
            Assert.DoesNotContain("\"finishedCaptions\"", saved);
            var reopened = StudioProjectJson.ReadProject(saved);
            Assert.Equal(4, reopened.SchemaVersion);
            Assert.Null(reopened.Timeline!.FinishedCaptions);
            Assert.False(StudioFinishedCaptionTrack.IsStale(reopened));
            Assert.Equal("retained", reopened.Timeline.ExtensionData["futureLane"].GetString());
            Assert.Equal(0.875, StudioTimelineProjection.Duration(reopened));
        }

        var empty = new StudioFinishedCaptions { Active = true, ReviewedMix = StudioFinishedCaptionTrack.Fingerprint(project) };
        var reviewed = Reopen(project with { Timeline = project.Timeline! with { FinishedCaptions = empty } });
        Assert.True(reviewed.Timeline!.FinishedCaptions!.Active);
        Assert.Empty(reviewed.Timeline.FinishedCaptions.Cues);
        Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject(
            json.Replace("\"clips\":", "\"finishedCaptions\": {}, \"clips\":")));
        Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject(json.Replace("\"mediaSources\"", "\"other\"")));
        Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject("""{"schemaVersion":4,"id":"plan","plan":{}}"""));
        Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.WriteProject(project with { Timeline = null }));
    }

    [Fact]
    public void SingleRecordingProjectsTheNativeClipButNotTimelineOnlyEdits()
    {
        var project = StudioProjectJson.ReadProject(Fixture("native-recording-v4.json"));
        var lane = project.Timeline!;
        var clip = Assert.Single(lane.Clips) with { Audio = new() { Volume = 0.25 } };
        var edited = project with { Timeline = lane with { Clips = [clip] } };
        var local = Assert.IsType<StudioProject>(StudioTimelineProjection.SingleRecording(edited));
        Assert.Equal(1, local.SchemaVersion);
        Assert.Null(local.Timeline);
        Assert.Null(local.MediaSources);
        Assert.Equal(0.25, local.Audio.Volume);
        Assert.Equal(0.125, local.Edits.TrimStart);
        Assert.Null(local.Edits.TrimEnd);
        Assert.Same(local, StudioTimelineProjection.SingleRecording(local));

        var track = new StudioFinishedCaptions { ReviewedMix = StudioFinishedCaptionTrack.Fingerprint(project) };
        var silence = new StudioAudio { Silences = [new() { Start = 0.2, End = 0.3 }] };
        var voice = new StudioNarrationSource { Id = "voice", File = "narration-voice.wav", Duration = 1 };
        foreach (var timeline in new[]
        {
            lane with { FinishedCaptions = track },
            lane with { AudioSources = [voice] },
            lane with { AudioSources = [voice], AudioClips = [new() { Id = "line", SourceId = voice.Id, SourceEnd = 1 }] },
            lane with { Clips = [clip with { Audio = silence }] },
            lane with { Clips = [clip with { SourceStart = 0.1 }] },
            lane with { Clips = [clip with { SourceEnd = 0.9 }] },
            lane with { Clips = [clip, clip with { Id = "another" }] },
        })
            Assert.Null(StudioTimelineProjection.SingleRecording(project with { Timeline = timeline }));

        Assert.Null(StudioTimelineProjection.SingleRecording(project with { Plan = new() }));
        Assert.Null(StudioTimelineProjection.SingleRecording(project with { SchemaVersion = 2 }));
        Assert.Null(StudioTimelineProjection.SingleRecording(project with { SchemaVersion = 3 }));
        Assert.Null(StudioTimelineProjection.SingleRecording(project with
        {
            MediaSources = [project.MediaSources![0] with { Kind = StudioMediaSourceKind.FlatVideo }],
        }));
    }

    [Fact]
    public void PortableTrackUsesTheSameProjectTimeForDrawingAndBothSubtitleFormats()
    {
        var project = Reopen(StudioProjectJson.ReadProject(Fixture()));
        var track = project.Timeline!.FinishedCaptions!;
        Assert.Equal(track.ReviewedMix, StudioFinishedCaptionTrack.Fingerprint(project));
        Assert.Equal("retained", track.ExtensionData["futureTrack"].GetString());
        Assert.True(track.Overlay.ExtensionData["futureStyle"].GetBoolean());
        Assert.True(track.Cues[0].Words[1].ExtensionData["futureWord"].GetBoolean());
        Assert.Equal("Click Save", StudioCaptionTrack.DrawnTextAt(project, 1.5));
        Assert.Null(StudioCaptionTrack.DrawnTextAt(project, 2));
        Assert.Equal("Next", StudioCaptionTrack.DrawnTextAt(project, 2.5));
        Assert.Equal("Next", StudioCaptionTrack.DrawnTextAt(project, 3));
        Assert.Equal("Done", StudioCaptionTrack.DrawnTextAt(project, 3.75));
        Assert.Null(StudioCaptionTrack.DrawnTextAt(project, 4));
        var resolved = StudioCaptionResolver.Resolve(project);
        Assert.Equal([new(1.25, 1.9, "Click Save"), new(2.4, 3.25, "Next"), new(3.5, 4, "Done")], resolved);
        foreach (var text in new[] { StudioCaptionFiles.WriteSrt(resolved), StudioCaptionFiles.WriteVtt(resolved) })
        {
            Assert.DoesNotContain("Delete", text);
            var cues = StudioCaptionFiles.Read(text).Cues;
            Assert.Equal(resolved, cues.Select(cue => new StudioResolvedCaption(cue.Start, cue.End, cue.Text)));
        }

        var model = new StudioEditorModel(project);
        model.SetCaptionsDrawn(false);
        Assert.Null(StudioCaptionTrack.DrawnTextAt(model.Manifest, 1.5));
        Assert.Equal(resolved, StudioCaptionResolver.Resolve(model.Manifest));
        model.SetFinishedCaptionsActive(false);
        Assert.Equal("Click Delete", StudioCaptionTrack.DrawnTextAt(model.Project, 2.5));
        Assert.Equal(2, model.EditingCaptions.Cues[0].Words.Length);
        Assert.Equal(StudioCaptionPosition.Top, model.EditingCaptionOverlay.Position);
        Assert.True(model.SetCaptionText(0, "Click Cancel"));
        Assert.Equal("Click Delete", model.Manifest.Captions.Cues[0].Text);
        Assert.Equal("Click Cancel", model.Project.Captions.Cues[0].Text);
        model.SetFinishedCaptionsActive(true);
        Assert.Equal("Click Save", model.EditingCaptions.Cues[0].Text);
        Assert.Equal("Previous take", model.Manifest.Timeline!.Clips[1].Captions!.Cues[0].Text);
    }

    [Fact]
    public void MixTracksAudibleIntervalsNotPathsOrEquivalentSilenceAndTailEdits()
    {
        var project = StudioProjectJson.ReadProject(Fixture());
        var source = project.MediaSources![0];
        var renamed = project with
        {
            Id = "different",
            Name = "Renamed",
            MediaSources = [source with { Sources = source.Sources with { Screen = source.Sources.Screen with { File = "copy.mp4" } } }],
        };
        var equivalent = StudioTimelineSound.Edit(renamed, "a", silences: [new() { Start = 2.25, End = 3.75 }]);
        equivalent = StudioTimelineSound.Edit(equivalent, "first", sourceEnd: 3.75);
        Assert.False(StudioFinishedCaptionTrack.IsStale(Reopen(equivalent)));
        var precise = StudioTimelineSound.Edit(equivalent, "a", silences: [new() { Start = 2.2501, End = 3.75 }]);
        Assert.Equal(4, precise.SchemaVersion);
        Assert.True(StudioFinishedCaptionTrack.IsStale(Reopen(precise)));
        Assert.True(StudioFinishedCaptionTrack.IsStale(StudioTimelineSound.Edit(project, "b", muted: true)));
        Assert.True(StudioFinishedCaptionTrack.IsStale(StudioTimelineSound.Edit(project, "first", projectStart: 1.01)));
        Assert.True(StudioFinishedCaptionTrack.IsStale(StudioTimelineSound.Edit(project, "second", sourceStart: 4.01)));
        var added = StudioTimelineSound.Add(project,
            new StudioNarrationSource { Id = "more", File = "narration-more.wav", Duration = 1 }, "More", 2);
        Assert.Equal(4, added.SchemaVersion);
        Assert.True(StudioFinishedCaptionTrack.IsStale(added));
    }

    [Fact]
    public async Task StaleTextSurvivesForReviewButCannotBeDrawnOrExported()
    {
        var model = new StudioEditorModel(StudioProjectJson.ReadProject(Fixture()));
        model.SetVolume(0.9);
        Assert.True(model.FinishedCaptionsStale);
        var stale = Reopen(model.Manifest);
        Assert.True(StudioFinishedCaptionTrack.WouldDrawStale(stale));
        Assert.Null(StudioCaptionTrack.DrawnTextAt(stale, 1.5));
        Assert.Empty(StudioCaptionResolver.Resolve(stale));
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
        var paths = new StudioProjectPaths(stale.Id, Path.GetTempPath(), "", "", null, "", "");
        var error = await Assert.ThrowsAsync<StudioExportException>(() => new StudioExporter().ExportAsync(
            stale, new StudioEvents(), paths, path, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("review captions", error.Message);
        Assert.False(File.Exists(path));
        var omit = StudioFinishedCaptionTrack.OmitForMovie(stale);
        Assert.True(omit.Timeline!.FinishedCaptions!.Active);
        Assert.True(StudioFinishedCaptionTrack.IsStale(omit));
        Assert.False(StudioFinishedCaptionTrack.WouldDrawStale(omit));
        Assert.Null(StudioCaptionTrack.DrawnTextAt(omit, 1.5));
        Assert.True(stale.Timeline!.FinishedCaptions!.Overlay.Enabled);
        model.Undo();
        Assert.False(model.FinishedCaptionsStale);
        model.Redo();
        Assert.True(model.FinishedCaptionsStale);
        Assert.True(model.SetCaptionText(0, "My correction"));
        Assert.True(model.FinishedCaptionsStale);
        model.MarkFinishedCaptionsReviewed();
        Assert.Equal("My correction", StudioCaptionTrack.DrawnTextAt(model.Manifest, 1.5));
        model.Undo();
        Assert.True(model.FinishedCaptionsStale);
    }

    [Fact]
    public void ApplyAloneUpgradesAndReplacingCorrectedTextIsOneUndoStep()
    {
        var before = StudioProjectJson.ReadProject(Fixture("narration.json"));
        var mix = StudioFinishedCaptionTrack.Fingerprint(before);
        Assert.Equal("mix1:45c64658fff3417e9997152f42efa59ea923e52aa3fbec9e8fa8cc259d659dfd", mix);
        var cues = StudioCaptionFiles.Read("WEBVTT\n\n00:03.500 --> 00:04.000\nDone\n").Cues;
        Assert.Equal(3, Reopen(before).SchemaVersion);
        Assert.Throws<StudioProjectInvalidException>(() =>
            StudioFinishedCaptionTrack.Apply(StudioTimelineSound.Edit(before, "first", muted: true), null, cues, mix));
        Assert.Throws<StudioProjectInvalidException>(() => StudioFinishedCaptionTrack.Apply(before, null, [], mix));
        var model = new StudioEditorModel(before);
        Assert.True(model.AdoptManifest(StudioFinishedCaptionTrack.Apply(before, null, cues, mix)));
        Assert.True(model.UsesFinishedCaptions);
        Assert.False(model.EditingCaptionOverlay.Enabled);
        Assert.Equal(4, model.Manifest.SchemaVersion);
        model.Undo();
        Assert.Equal(3, model.Manifest.SchemaVersion);
        Assert.Null(model.Manifest.Timeline!.FinishedCaptions);
        model.Redo();
        model.SetCaptionsDrawn(true);
        model.SetCaptionSize(StudioCaptionSize.Large);
        Assert.True(model.SetCaptionText(0, "Corrected"));
        Assert.True(model.AdoptManifest(StudioFinishedCaptionTrack.Apply(model.Manifest, "en", cues, mix)));
        Assert.Equal("Done", StudioCaptionTrack.DrawnTextAt(model.Manifest, 3.75));
        Assert.Equal(StudioCaptionSize.Large, model.EditingCaptionOverlay.Size);
        model.Undo();
        Assert.Equal("Corrected", StudioCaptionTrack.DrawnTextAt(model.Manifest, 3.75));
    }

    [Fact]
    public void ChapterRenameAndStashesAreIndependentButAnEqualLengthRetakeIsStale()
    {
        var original = StudioProjectJson.ReadProject(Fixture("planned-with-stash.json", "plan"));
        var timeline = original.Timeline!;
        var before = original with { Timeline = timeline with { Clips = [timeline.Clips[0] with { SourceEnd = 4 }] } };
        var mix = StudioFinishedCaptionTrack.Fingerprint(before);
        var applied = StudioFinishedCaptionTrack.Apply(before, null, [new() { Start = 0, End = 1, Text = "Intro" }], mix);
        var plan = applied.Plan!;
        var renamed = Reopen(applied with
        {
            Plan = plan with
            {
                Segments = [plan.Segments[0] with { Title = "New chapter", Notes = "For me" }, .. plan.Segments.Skip(1)],
            }
        });
        Assert.False(StudioFinishedCaptionTrack.IsStale(renamed));
        Assert.Equal(0.5, renamed.Plan!.Segments[0].Takes[0].Clips![0].Edits.TrimStart);
        var next = StudioPlanEditing.SelectTake(renamed, "intro", "take-intro-1");
        Assert.Equal(StudioTimelineProjection.Duration(before), StudioTimelineProjection.Duration(next));
        Assert.True(StudioFinishedCaptionTrack.IsStale(next));
        Assert.False(StudioFinishedCaptionTrack.IsStale(StudioPlanEditing.SelectTake(next, "intro", "take-intro-2")));
    }

    [Theory]
    [InlineData("\"schemaVersion\": 4", "\"schemaVersion\": 3")]
    [InlineData("\"reviewedMix\"", "\"other\"")]
    [InlineData("\"active\": true", "\"active\": null")]
    [InlineData("mix1:", "mix2:")]
    [InlineData("\"end\": 1.9", "\"end\": -1")]
    public void InvalidOrAmbiguousTrackIsRejected(string field, string invalid) =>
        Assert.Throws<StudioProjectInvalidException>(() => StudioProjectJson.ReadProject(Fixture().Replace(field, invalid)));
}
