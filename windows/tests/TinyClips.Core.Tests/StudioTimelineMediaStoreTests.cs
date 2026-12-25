using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioTimelineMediaStoreTests : StudioProjectFolderTestBase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private StudioProjectStore FakeStore(Func<string, StudioRecordingSourceInfo>? probe = null) =>
        new(StoreRoot, Time, probe ?? (path => File.ReadAllText(path) == "bad"
            ? throw new InvalidDataException("Bad video")
            : new(640, 360, 10, 24)));

    private string Video(string name, string content = "video")
    {
        var path = Path.Combine(Outside, name + ".mp4");
        File.WriteAllText(path, content);
        return path;
    }

    private static StudioTrimmerHandoff FromTrimmer(string path) =>
        new(path, StudioMediaFileIdentity.Capture(path), VideoTrimSnapshot.Create(10, 2, 8, true, true), 5, 1d / 24, 2);

    [Fact]
    public void TrimmerDraftReopensOnFullSourceWithReversibleTrimAndMuteNotPreviewSpeed()
    {
        var store = FakeStore(_ => new(640, 360, 10, 24) { RotationDegrees = 90 });
        var handoff = FromTrimmer(Video("Take"));
        Assert.Null(store.FindTrimmerMatch(handoff));
        var draft = store.TryCreateTrimmerDraft(handoff, "1", null, Token)!;
        var loaded = store.Load(draft.Project.Id);
        Assert.True(draft.Matches(loaded));
        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Equal("flatVideo", loaded.Sources.ExtensionData["mediaKind"].GetString());
        Assert.True(loaded.Sources.Screen.External);
        Assert.Equal(90, loaded.Sources.Screen.RotationDegrees);
        Assert.Equal((360, 640), (loaded.Sources.Screen.Width, loaded.Sources.Screen.Height));
        Assert.Equal(10, loaded.Sources.Screen.Duration);
        Assert.Equal(handoff.VideoPath, loaded.Sources.Screen.File);
        Assert.Null(loaded.Sources.Camera);
        Assert.Null(loaded.Sources.Events);
        Assert.Null(loaded.Sources.Screen.Moments);
        Assert.Empty(loaded.Edits.Speed);
        Assert.True(loaded.Audio.Muted);
        var model = new StudioEditorModel(loaded);
        Assert.Equal(2, model.TrimStart);
        Assert.Equal(8, model.TrimEnd);
        Assert.Equal(6, model.ProjectDuration);
        Assert.Equal(3, model.GetProjectTime(handoff.InitialSourceTime));
        Assert.Equal(2, (handoff with { Playhead = 1 }).InitialSourceTime);
        Assert.Equal(8 - 1d / 24, (handoff with { Playhead = 8 }).InitialSourceTime, 9);
        Assert.Equal(8 - 1d / 24, (handoff with { Playhead = 10 }).InitialSourceTime, 9);
        var betweenFrames = handoff with { Selection = VideoTrimSnapshot.Create(10, 2, 8.01, true, true), Playhead = 9 };
        Assert.Equal(8, betweenFrames.InitialSourceTime);
        model.SetMuted(false);
        model.SetTrim(0, null);
        Assert.False(model.Project.Audio.Muted);
        Assert.Equal(10, model.ProjectDuration);
        Assert.Equal("video", File.ReadAllText(handoff.VideoPath));
    }

    [Fact]
    public void TrimmerDraftKeepsTheTakesMarksOnTheFullSourceAndStaysAV1Draft()
    {
        var store = FakeStore();
        // The draft plays the whole take, so marks outside the 2-8 selection are kept, only hidden.
        var handoff = FromTrimmer(Video("Marked")) with { Moments = [9, 1, -1, double.NaN, 1.004, 5, 12] };
        var draft = store.TryCreateTrimmerDraft(handoff, "1", null, Token)!;
        var loaded = store.Load(draft.Project.Id);

        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Null(loaded.MediaSources);
        var moments = loaded.Sources.Screen.Moments!.Select(moment => moment!.Value).ToArray();
        Assert.Equal(new double[] { 1, 5, 9 }, moments[..3]);
        Assert.Equal(10 - 1d / 24, moments[3], 9);
        var model = new StudioEditorModel(loaded);
        Assert.Equal(4, model.MarkCount);
        var shown = Assert.Single(model.MarkedMoments);
        Assert.Equal(StudioTimelineMap.SingleRecordingClipId, shown.ClipId);
        Assert.Equal(5, shown.SourceTime);
        Assert.Equal(3, shown.ProjectTime, 9);
        model.SetTrim(0, null);
        Assert.Equal(new[] { 1, 5, 9, 10 - 1d / 24 }, model.MarkedMoments.Select(moment => moment.SourceTime));
    }

    [Fact]
    public void TrimmerRechecksMatchesAndCopiesOnlyIntoSeparateDraftEvenForTimelineExports()
    {
        var store = FakeStore();
        var handoff = FromTrimmer(Video("Movie"));
        var existing = store.GetOrCreateFlatProject(handoff.VideoPath, new(640, 360, 10, 24), "1");
        Assert.Null(store.TryCreateTrimmerDraft(handoff, "1", null, Token));
        Assert.Equal(existing.Id, store.FindTrimmerMatch(handoff)!.Id);
        var linked = StudioTimelineEditing.ToTimelineProject(store.Load(MakeProject(camera: true)));
        var timeline = linked.Timeline!;
        var split = StudioTimelineEditing.Split(timeline, timeline.Clips[0].Id, 2);
        Assert.NotNull(split);
        store.Save(linked with { Timeline = split });
        store.RecordExport(linked.Id, handoff.VideoPath);
        var before = File.ReadAllBytes(store.GetPaths(linked).ProjectJsonPath);
        Assert.Null(store.TryCreateTrimmerDraft(handoff, "1", existing.Id, Token));
        Assert.Equal(linked.Id, store.FindTrimmerMatch(handoff)!.Id);
        var copy = store.TryCreateTrimmerDraft(handoff, "1", linked.Id, Token)!;
        var draft = store.Load(copy.Project.Id);
        Assert.NotEqual(existing.Name, draft.Name);
        Assert.False(draft.Sources.Screen.External);
        Assert.Empty(draft.Exports);
        Assert.Null(draft.Timeline);
        Assert.Null(draft.Sources.Camera);
        Assert.True(draft.Audio.Muted);
        Assert.False(store.Load(existing.Id).Audio.Muted);
        Assert.Equal(before, File.ReadAllBytes(store.GetPaths(linked).ProjectJsonPath));
        Assert.Equal(linked.Id, store.FindProjectIdByExportPath(handoff.VideoPath));
        Assert.Equal(existing.Id, store.GetOrCreateFlatProject(handoff.VideoPath, new(640, 360, 10), "1").Id);
        File.Delete(handoff.VideoPath);
        using var held = store.HoldTrimmerMedia(copy);
        Assert.Equal("video", File.ReadAllText(store.GetPaths(draft).ScreenPath));
        Assert.Equal(3, Directory.GetDirectories(StoreRoot).Length);
    }

    [Fact]
    public void TrimmerRejectsReplacedFilesAndInvalidSelectionsBeforePublishing()
    {
        var store = FakeStore();
        var handoff = FromTrimmer(Video("Movie"));
        Assert.Throws<StudioProjectInvalidException>(() =>
            store.TryCreateTrimmerDraft(handoff with { Playhead = double.NaN }, "1", null, Token));
        Assert.Throws<StudioProjectInvalidException>(() => store.TryCreateTrimmerDraft(
            handoff with { Selection = VideoTrimSnapshot.Create(10, 2, 2.01, false, true) }, "1", null, Token));
        File.Move(handoff.VideoPath, handoff.VideoPath + ".old");
        File.WriteAllText(handoff.VideoPath, "video");
        Assert.Throws<StudioMediaFileChangedException>(() => store.FindTrimmerMatch(handoff));
        Assert.Throws<StudioMediaFileChangedException>(() => store.TryCreateTrimmerDraft(handoff, "1", null, Token));
        Assert.Empty(store.ListSummaries());
    }

    [Fact]
    public async Task BatchSnapshotsNativeLayersAndFlatFilesInOrderAndReopensWithoutOriginals()
    {
        var store = FakeStore();
        var destination = Store.Load(MakeProject(camera: false));
        var recording = Store.Load(MakeProject(camera: true, events: true));
        var recordingPaths = Store.GetPaths(recording);
        using (var image = new Bitmap(4, 4))
            image.Save(Path.Combine(recordingPaths.ProjectDirectory, "backdrop.png"), ImageFormat.Png);
        // These unsaved edits, not the on-disk recording or an export, are what is imported.
        recording = recording with
        {
            Name = "Native snapshot",
            Edits = new() { TrimStart = 1, TrimEnd = 9 },
            Zooms = [new() { Start = 2, End = 4 }],
            Canvas = recording.Canvas with { Background = recording.Canvas.Background with { Image = "backdrop.png" } },
            Sources = recording.Sources with { Camera = recording.Sources.Camera! with { StartOffset = 0.125 } },
        };
        var first = Video("First");
        var second = Video("Second");
        using var prepared = await store.StageTimelineAsync(destination,
            [new(first), new(recordingPaths.ScreenPath, recording), new(second)], Token);
        Assert.Equal(["First", "Native snapshot", "Second"], prepared.ImportedClips.Select(clip => clip.Name));
        Assert.Equal(1, store.Load(destination.Id).SchemaVersion);
        var saved = prepared.Commit(prepared.ProposedProject, Token);
        Assert.Equal(4, saved.Timeline!.Clips.Length);
        Assert.Equal(1, saved.Timeline.Clips[2].Edits.TrimStart);
        Assert.Single(saved.Timeline.Clips[2].Zooms!);
        Assert.Equal(0.125, saved.MediaSources![2].Sources.Camera!.StartOffset);
        Assert.NotEqual("backdrop.png", saved.MediaSources[2].ExtensionData["recordingBackgroundImage"].GetString());
        Assert.Equal(JsonSerializer.Serialize(destination.Canvas), JsonSerializer.Serialize(saved.Canvas));
        Assert.Equal(StudioLayout.Screen, saved.Timeline.Clips[1].Scenes![0].Layout);
        Assert.Null(saved.MediaSources[1].Sources.Camera);
        Assert.Null(saved.MediaSources[1].Sources.Events);

        File.Move(first, first + ".moved");
        File.Move(second, second + ".moved");
        store.Delete(recording.Id);
        var copy = Path.Combine(Outside, "Portable");
        Save(saved.Id, copy);
        Assert.Null(StudioProjectFolder.WhyASaveWouldNotReplace(copy));
        var copyManifest = Path.Combine(copy, "Portable.tinyclips");
        // Linked Save follows the same full-registry inventory.
        StudioProjectDestination.Update(store, saved.Id, copyManifest, cancellationToken: Token);
        Save(saved.Id, copy, replaceSavedProject: true);
        var opened = Open(copy);
        Assert.Equal(4, opened.Timeline!.Clips.Length);
        var reopenedStore = new StudioProjectStore(StoreRoot, Time);
        var reopened = reopenedStore.Load(opened.Id);
        foreach (var name in StudioProjectDestination.OwnedFiles(reopened).Where(name => name != "poster.jpg" && name != "events.json"))
            Assert.True(File.Exists(Path.Combine(Store.GetPaths(reopened).ProjectDirectory, name)), name);
        var native = reopened.MediaSources![2];
        Assert.Equal("camera", File.ReadAllText(Path.Combine(Store.GetPaths(reopened).ProjectDirectory, native.Sources.Camera!.File)));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(Store.GetPaths(reopened).ProjectDirectory, native.Sources.Events!)));
    }

    [Fact]
    public async Task RecordingImageAndVideoAnnotationsAreCopiedUnderNewIdsAndGoWithThePortableFolder()
    {
        var store = FakeStore();
        var destination = Store.Load(MakeProject(camera: false));
        // A v4 recording names events.json only when it was written, so give this one its events.
        var single = Store.Load(MakeProject(camera: false, events: true));
        var recordingPaths = Store.GetPaths(single);
        var picture = Path.Combine(recordingPaths.ProjectDirectory, "badge.png");
        using (var image = new Bitmap(4, 4))
            image.Save(picture, ImageFormat.Png);
        var badge = new StudioOverlaySource { Id = "badge", File = "badge.png", Width = 4, Height = 4 };
        // Staging copies a video as it is: it was checked when it was added, so this one need not decode.
        var movie = Path.Combine(recordingPaths.ProjectDirectory, "intro.mp4");
        File.WriteAllBytes(movie, [0, 0, 0, 24, 102, 116, 121, 112]);
        var intro = new StudioOverlaySource
        {
            Id = "intro", Kind = StudioOverlaySourceKind.Video, File = "intro.mp4", Width = 640, Height = 360, Duration = 5, HasAudio = true,
        };
        var editor = new StudioEditorModel(StudioTimelineEditing.ToTimelineProject(single) with { SchemaVersion = 4 });
        Assert.True(editor.AddAnnotation(StudioAnnotationKinds.Image, 1, null, mediaSource: badge).Changed);
        Assert.True(editor.AddAnnotation(StudioAnnotationKinds.Video, 1, null, mediaSource: intro).Changed);
        var recording = editor.Manifest;

        // The same recording twice: each copy of its image and video gets an id and a file of its own.
        using var prepared = await store.StageTimelineAsync(destination,
            [new(recordingPaths.ScreenPath, recording), new(recordingPaths.ScreenPath, recording)], Token);
        var proposed = prepared.ProposedProject;
        Assert.Equal(StudioOverlaySource.MinimumSchemaVersion, proposed.SchemaVersion);
        var registry = proposed.OverlaySources!;
        Assert.Equal(4, registry.Length);
        Assert.Equal(4, registry.Select(entry => entry.File).Distinct().Count());
        Assert.DoesNotContain(registry, entry => entry.Id is "badge" or "intro" || entry.File is "badge.png" or "intro.mp4");
        Assert.Equal(registry.Select(entry => entry.Id),
            prepared.ImportedClips.SelectMany(clip => clip.Overlays!.Annotations).Select(annotation => annotation.MediaSourceId));
        Assert.Equal(
            [StudioOverlaySourceKind.Image, StudioOverlaySourceKind.Video, StudioOverlaySourceKind.Image, StudioOverlaySourceKind.Video],
            registry.Select(entry => entry.Kind));
        Assert.All(registry.Where(entry => entry.Kind == StudioOverlaySourceKind.Video), entry =>
        {
            Assert.Equal((5.0, true, 640, 360), (entry.Duration, entry.HasAudio, entry.Width, entry.Height));
            Assert.EndsWith(".mp4", entry.File, StringComparison.Ordinal);
        });
        var saved = prepared.Commit(proposed, Token);
        var directory = store.GetPaths(saved).ProjectDirectory;
        foreach (var entry in registry)
            Assert.Equal(File.ReadAllBytes(entry.Kind == StudioOverlaySourceKind.Video ? movie : picture), File.ReadAllBytes(Path.Combine(directory, entry.File)));

        var folder = Path.Combine(Outside, "Badged");
        Save(saved.Id, folder);
        Assert.Null(StudioProjectFolder.WhyASaveWouldNotReplace(folder));
        var opened = Open(folder);
        Assert.Equal(registry.Select(entry => entry.File), opened.OverlaySources!.Select(entry => entry.File));
        foreach (var entry in opened.OverlaySources!)
            Assert.True(File.Exists(Path.Combine(Store.GetPaths(opened).ProjectDirectory, entry.File)), entry.File);
    }

    [Fact]
    public async Task NarrationIsStagedAndPortableAndUndoKeepsItsMedia()
    {
        var project = Store.Load(MakeProject(camera: false));
        var path = Path.Combine(Outside, "speech.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(44100, 16, 1)))
        {
            for (int i = 0; i < 44100; i++) writer.WriteSample(i < 22050 ? 0.5f : -0.5f);
        }
        var initial = StudioProjectJson.WriteProject(project);
        using (var abandoned = await Store.StageNarrationAsync(project, path, "Test", 1, Token))
        {
            Assert.Equal(initial, StudioProjectJson.WriteProject(Store.Load(project.Id)));
            Assert.False(File.Exists(Path.Combine(Store.GetPaths(project).ProjectDirectory, abandoned.ProposedProject.Timeline!.AudioSources![0].File)));
        }
        using var edit = await Store.StageNarrationAsync(project, path, "Test", 1, Token);
        var saved = edit.Commit(edit.ProposedProject, Token);
        var source = Assert.Single(saved.Timeline!.AudioSources!);
        Assert.Equal(1, source.Duration, 2);
        File.Delete(path);
        var model = new StudioEditorModel(project);
        model.AdoptManifest(saved);
        model.Undo();
        Assert.Equal(1, model.Manifest.SchemaVersion);
        model.Redo();
        Assert.Equal(source.Id, Assert.Single(model.Manifest.Timeline!.AudioClips!).SourceId);
        var folder = Path.Combine(Outside, "Spoken");
        Save(saved.Id, folder);
        var reopened = Open(folder);
        var peaks = StudioNarrationMedia.ReadPeaks(source, Store.GetPaths(reopened).ProjectDirectory, Token);
        Assert.InRange(peaks[10], 0.3f, 0.6f);
    }

    [Fact]
    public async Task OnlyARecordedTakeIsLinkedToItsDraftAndTheLinkIsReadBack()
    {
        var store = FakeStore();
        var destination = Store.Load(MakeProject(camera: false));
        var take = Store.Load(MakeProject(camera: false));
        var imported = Store.Load(MakeProject(camera: false));
        using var prepared = await store.StageTimelineAsync(destination,
            [new(Store.GetPaths(take).ScreenPath, take, IsRecordedTake: true), new(Store.GetPaths(imported).ScreenPath, imported)], Token);
        prepared.Commit(prepared.ProposedProject, Token);

        // Read back from disk: the link survives the round trip, and the take's own manifest is untouched.
        var saved = new StudioProjectStore(StoreRoot, Time).Load(destination.Id);
        Assert.Equal(take.Id, StudioTakeLinkage.TakeProjectId(saved.MediaSources![1]));
        Assert.Null(StudioTakeLinkage.TakeProjectId(saved.MediaSources[2]));
        Assert.Null(StudioTakeLinkage.TakeProjectId(saved.MediaSources[0]));
        Assert.Equal(StudioProjectJson.WriteProject(take), StudioProjectJson.WriteProject(Store.Load(take.Id)));

        var summaries = store.ListSummaries().ToDictionary(summary => summary.Id);
        Assert.Equal(destination.Id, summaries[take.Id].TakeOf!.ProjectId);
        Assert.Null(summaries[imported.Id].TakeOf);
        Assert.Null(summaries[destination.Id].TakeOf);
        Assert.Equal(1, summaries[destination.Id].TakeCount);

        var timeline = TinyClips.Core.Automation.AutomationStudioTimeline.Describe(saved, store.GetPaths(saved))["sources"]!.AsArray();
        Assert.Equal(take.Id, timeline[1]!["takeProjectId"]!.GetValue<string>());
        Assert.False(timeline[2]!.AsObject().ContainsKey("takeProjectId"));
        var listed = TinyClips.Core.Automation.StudioProjectAutomationListing.Create(store.ListLibraryProjects(), 100)["projects"]!.AsArray();
        var listedTake = listed.Single(project => project!["projectId"]!.GetValue<string>() == take.Id)!;
        Assert.Equal(destination.Id, listedTake["takeOf"]!["projectId"]!.GetValue<string>());
        Assert.Equal(destination.Name, listedTake["takeOf"]!["name"]!.GetValue<string>());
        Assert.False(listed.Single(project => project!["projectId"]!.GetValue<string>() == imported.Id)!.AsObject().ContainsKey("takeOf"));

        // Nothing is deleted with it; the take simply stops being linked.
        store.Delete(destination.Id);
        Assert.Null(store.ListSummaries().Single(summary => summary.Id == take.Id).TakeOf);
        Assert.True(store.Exists(imported.Id));
    }

    [Fact]
    public async Task EmptyBatchAdoptsV1ExternalOriginalWithoutChangingCanvasAndFrameRate()
    {
        var path = Video("Portrait");
        var store = FakeStore(_ => new(1920, 1080, 10, 60) { RotationDegrees = 90 });
        var original = store.GetOrCreateFlatProject(path, new(1080, 1920, 10, 30), "1.0");
        using var prepared = await store.StageTimelineAsync(original, [], Token);
        Assert.True(store.Load(original.Id).Sources.Screen.External);
        Assert.Single(prepared.ProposedProject.Timeline!.Clips);
        Assert.Empty(prepared.ImportedClips);
        var saved = prepared.Commit(prepared.ProposedProject, Token);
        Assert.False(saved.Sources.Screen.External);
        Assert.Equal((1080, 1920, 30d), (saved.Sources.Screen.Width, saved.Sources.Screen.Height, saved.Sources.Screen.FrameRate));
        var source = Assert.Single(saved.MediaSources!);
        Assert.Equal(StudioMediaSourceKind.FlatVideo, source.Kind);
        Assert.Equal((1920, 1080, 60d, 90d), (source.Sources.Screen.Width, source.Sources.Screen.Height,
            source.Sources.Screen.FrameRate, source.Sources.Screen.RotationDegrees));
        Assert.Equal(saved.Sources.Screen.File, source.Sources.Screen.File);
        File.Move(path, path + ".moved");
        Assert.Equal("video", File.ReadAllText(store.GetPaths(store.Load(saved.Id)).ScreenPath));
        Assert.Empty(Directory.GetDirectories(store.GetPaths(saved).ProjectDirectory));
    }

    [Fact]
    public async Task BadSecondItemLeavesManifestAndAllExistingFilesUntouched()
    {
        var store = FakeStore();
        var project = store.Load(MakeProject(camera: false));
        var paths = store.GetPaths(project);
        var before = File.ReadAllBytes(paths.ProjectJsonPath);
        var names = Names(paths.ProjectDirectory);
        var good = Video("Good");
        var bad = Video("Bad", "bad");
        await Assert.ThrowsAsync<StudioProjectInvalidException>(() => store.StageTimelineAsync(project, [new(good), new(bad)], Token));
        Assert.Equal(before, File.ReadAllBytes(paths.ProjectJsonPath));
        Assert.Equal(names, Names(paths.ProjectDirectory));
        Assert.Equal("video", File.ReadAllText(good));
        Assert.Equal("bad", File.ReadAllText(bad));
        store.Delete(project.Id); // failed staging released its use lease
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringStagingOrCommitLeavesTheOriginalIntact(bool atCommit)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var probeCount = 0;
        var store = FakeStore(_ =>
        {
            if (!atCommit && ++probeCount == 2) cancellation.Cancel();
            return new(640, 360, 10);
        });
        var project = store.Load(MakeProject(camera: false));
        var paths = store.GetPaths(project);
        var before = File.ReadAllBytes(paths.ProjectJsonPath);
        if (atCommit)
        {
            using var prepared = await store.StageTimelineAsync(project, [new(Video("One")), new(Video("Two"))], Token);
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => prepared.Commit(prepared.ProposedProject, cancellation.Token));
        }
        else
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                store.StageTimelineAsync(project, [new(Video("One")), new(Video("Two"))], cancellation.Token));
        }
        Assert.Equal(before, File.ReadAllBytes(paths.ProjectJsonPath));
        Assert.Equal(["project.json", "screen.mp4"], Names(paths.ProjectDirectory));
    }

    [Fact]
    public async Task AbandoningAPreparedEditCleansOnlyItsFilesAndReleasesTheLease()
    {
        var store = FakeStore();
        var project = store.Load(MakeProject(camera: false));
        var path = Video("Incoming");
        var prepared = await store.StageTimelineAsync(project, [new(path)], Token);
        Assert.Throws<StudioProjectInUseException>(() => store.Delete(project.Id));
        Assert.Throws<StudioProjectInUseException>(() => new StudioProjectStore(StoreRoot).Delete(project.Id));
        Assert.Equal(1, store.Load(project.Id).SchemaVersion);
        prepared.Dispose();
        prepared.Dispose();
        Assert.Throws<ObjectDisposedException>(() => prepared.Commit(prepared.ProposedProject, Token));
        Assert.Equal(["project.json", "screen.mp4"], Names(store.GetPaths(project).ProjectDirectory));
        Assert.Equal("video", File.ReadAllText(path));
        store.Delete(project.Id);
    }

    [Fact]
    public async Task EditMadeBeforeStagingCannotBeOverwrittenByAnOlderEditorSnapshot()
    {
        var store = FakeStore();
        var old = store.Load(MakeProject(camera: false));
        store.Save(old with { Name = "Renamed elsewhere" });
        await Assert.ThrowsAsync<StudioProjectStaleException>(() =>
            store.StageTimelineAsync(old, [new(Video("Incoming"))], Token));
        Assert.Equal("Renamed elsewhere", store.Load(old.Id).Name);
        Assert.Empty(Directory.GetDirectories(store.GetPaths(old).ProjectDirectory));
    }

    [Fact]
    public async Task ExactDiskRevisionRejectsEvenAWhitespaceOnlyChangeAndKeepsThatChange()
    {
        var store = FakeStore();
        var project = store.Load(MakeProject(camera: false));
        using var prepared = await store.StageTimelineAsync(project, [new(Video("Incoming"))], Token);
        var path = store.GetPaths(project).ProjectJsonPath;
        File.AppendAllText(path, " ");
        var changed = File.ReadAllBytes(path);
        Assert.Throws<StudioProjectStaleException>(() => prepared.Commit(prepared.ProposedProject, Token));
        Assert.Equal(changed, File.ReadAllBytes(path));
        Assert.Equal(["project.json", "screen.mp4"], Names(store.GetPaths(project).ProjectDirectory));
    }

    [Fact]
    public async Task ApprovedInputIdentityCannotBeReplacedBySameSizedFileBeforeStaging()
    {
        var probes = 0;
        var store = FakeStore(_ => { probes++; return new(640, 360, 10); });
        var project = store.Load(MakeProject(camera: false));
        var path = Video("Selected");
        var expected = StudioMediaFileIdentity.Capture(path);
        var time = File.GetLastWriteTimeUtc(path);
        File.Move(path, path + ".original");
        File.WriteAllText(path, "other");
        File.SetLastWriteTimeUtc(path, time);
        await Assert.ThrowsAsync<StudioMediaFileChangedException>(() =>
            store.StageTimelineAsync(project, [new(path, ExpectedVideoIdentity: expected)], Token));
        Assert.Equal(0, probes);
        Assert.Equal("video", File.ReadAllText(path + ".original"));
        Assert.Equal("other", File.ReadAllText(path));
        Assert.Equal(["project.json", "screen.mp4"], Names(store.GetPaths(project).ProjectDirectory));
    }

    [Fact]
    public async Task FailedSecondInstallationRollsBackFirstAndPreservesTheConflictingUserFile()
    {
        var store = FakeStore();
        var project = store.Load(MakeProject(camera: false));
        var paths = store.GetPaths(project);
        var before = File.ReadAllBytes(paths.ProjectJsonPath);
        using var prepared = await store.StageTimelineAsync(project, [new(Video("First")), new(Video("Second"))], Token);
        var conflicting = prepared.ImportedSources[1].Sources.Screen.File;
        File.WriteAllText(Path.Combine(paths.ProjectDirectory, conflicting), "user file");
        Assert.Throws<IOException>(() => prepared.Commit(prepared.ProposedProject, Token));
        Assert.Equal("user file", File.ReadAllText(Path.Combine(paths.ProjectDirectory, conflicting)));
        Assert.Equal(before, File.ReadAllBytes(paths.ProjectJsonPath));
        Assert.Equal(new[] { conflicting, "project.json", "screen.mp4" }.Order(StringComparer.Ordinal), Names(paths.ProjectDirectory));
    }

    [Fact]
    public async Task ManifestWriteFailureRollsBackInstalledFilesAndTemporaryManifest()
    {
        var store = FakeStore();
        var project = store.Load(MakeProject(camera: false));
        var paths = store.GetPaths(project);
        var before = File.ReadAllBytes(paths.ProjectJsonPath);
        using var prepared = await store.StageTimelineAsync(project, [new(Video("Incoming"))], Token);
        using (File.Open(paths.ProjectJsonPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failure = Record.Exception(() => prepared.Commit(prepared.ProposedProject, Token));
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        }
        Assert.Equal(before, File.ReadAllBytes(paths.ProjectJsonPath));
        Assert.Equal(["project.json", "screen.mp4"], Names(paths.ProjectDirectory));
    }

    [Fact]
    public async Task ProposalCannotSubstituteUnprobedMediaMetadata()
    {
        var store = FakeStore();
        var project = store.Load(MakeProject(camera: false));
        using var prepared = await store.StageTimelineAsync(project, [new(Video("Incoming"))], Token);
        var proposal = prepared.ProposedProject;
        proposal.MediaSources![1] = proposal.MediaSources[1] with
        {
            Sources = proposal.MediaSources[1].Sources with { Screen = proposal.MediaSources[1].Sources.Screen with { Width = 999 } },
        };
        Assert.Throws<StudioProjectInvalidException>(() => prepared.Commit(proposal, Token));
        Assert.Equal(["project.json", "screen.mp4"], Names(store.GetPaths(project).ProjectDirectory));
    }

    [Fact]
    public async Task UnusedRegistrySourcesSurvivePortableSaveAndAreProtectedFromOverwrite()
    {
        var store = FakeStore();
        var project = store.Load(MakeProject(camera: false));
        using var prepared = await store.StageTimelineAsync(project, [new(Video("Incoming"))], Token);
        var proposal = prepared.ProposedProject;
        proposal = proposal with { Timeline = proposal.Timeline! with { Clips = [proposal.Timeline.Clips[0]] } };
        var saved = prepared.Commit(proposal, Token);
        var unused = saved.MediaSources![1].Sources.Screen.File;
        var folder = Path.Combine(Outside, "Unused");
        Save(saved.Id, folder);
        Assert.Contains(unused, Names(folder));
        Assert.Null(StudioProjectFolder.WhyASaveWouldNotReplace(folder));
        var opened = Open(folder);
        Assert.Equal(2, opened.MediaSources!.Length);
        Assert.Throws<IOException>(() => StudioExportTarget.Capture(Path.Combine(folder, unused))
            .Validate(saved, store.GetPaths(saved), Path.Combine(folder, "Unused.tinyclips")));
        File.WriteAllText(Path.Combine(folder, "personal.txt"), "keep");
        AssertRefused(StudioProjectFolderProblem.DestinationHasOtherFiles, () => Save(saved.Id, folder, true));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(folder, "personal.txt")));
    }

    [Fact]
    public async Task RegistryBackgroundPathsCannotEscapeOrUseTheLocalDestinationRecord()
    {
        foreach (var name in new[] { "..\\outside.png", "SAVED-PROJECT.JSON", "project.json" })
        {
            var store = FakeStore();
            var project = store.Load(MakeProject(camera: false));
            using var prepared = await store.StageTimelineAsync(project, [], Token);
            var saved = prepared.Commit(prepared.ProposedProject, Token);
            saved.MediaSources![0].ExtensionData["recordingBackgroundImage"] = JsonSerializer.SerializeToElement(name);
            store.Save(saved);
            var folder = Path.Combine(Outside, Guid.NewGuid().ToString("N"));
            AssertRefused(StudioProjectFolderProblem.FileOutsideFolder, () => Save(saved.Id, folder));
            Assert.False(Directory.Exists(folder));
        }
    }

    [Fact]
    public async Task ReferencedRegistryEventsCannotSilentlyDisappearAndCaseAliasesAreRefused()
    {
        var store = FakeStore();
        var project = store.Load(MakeProject(camera: false, events: true));
        using var prepared = await store.StageTimelineAsync(project, [], Token);
        var saved = prepared.Commit(prepared.ProposedProject, Token);
        File.Delete(store.GetPaths(saved).EventsPath);
        var folder = Path.Combine(Outside, "MissingEvents");
        AssertRefused(StudioProjectFolderProblem.MissingFile, () => Save(saved.Id, folder));
        File.WriteAllText(store.GetPaths(saved).EventsPath, "{}");
        saved.MediaSources![0] = saved.MediaSources[0] with
        {
            Sources = saved.MediaSources[0].Sources with
            {
                Screen = saved.MediaSources[0].Sources.Screen with { File = "SCREEN.MP4" },
            },
        };
        store.Save(saved);
        AssertRefused(StudioProjectFolderProblem.Unreadable, () => Save(saved.Id, folder));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task PortableFlatMarkerIsPreservedDuringAdoptionAndLinkedSnapshot()
    {
        var store = FakeStore();
        var flat = store.GetOrCreateFlatProject(Video("Original"), new(640, 360, 10), "1.0");
        var folder = Path.Combine(Outside, "Flat");
        Save(flat.Id, folder);
        var portable = Open(folder);
        Assert.Equal("flatVideo", portable.Sources.ExtensionData["mediaKind"].GetString());
        using (var conversion = await store.StageTimelineAsync(portable, [], Token))
        {
            Assert.Equal(StudioMediaSourceKind.FlatVideo, conversion.BaseProject.MediaSources![0].Kind);
            Assert.Null(conversion.BaseProject.MediaSources[0].Sources.Events);
        }
        var destination = store.Load(MakeProject(camera: false));
        using var prepared = await store.StageTimelineAsync(destination, [new(store.GetPaths(portable).ScreenPath, portable)], Token);
        Assert.Equal(StudioMediaSourceKind.FlatVideo, prepared.ImportedSources[0].Kind);
        Assert.Null(prepared.ImportedSources[0].Sources.Camera);
        Assert.Null(prepared.ImportedSources[0].Sources.Events);
    }

    [Fact]
    public async Task StagedMediaCannotBeChangedBetweenProbeAndPublication()
    {
        var store = FakeStore();
        var project = store.Load(MakeProject(camera: false));
        using var prepared = await store.StageTimelineAsync(project, [new(Video("Selected"))], Token);
        var directory = store.GetPaths(project).ProjectDirectory;
        var staging = Assert.Single(Directory.GetDirectories(directory));
        File.WriteAllText(Path.Combine(staging, prepared.ImportedSources[0].Sources.Screen.File), "changed");
        Assert.Throws<StudioMediaFileChangedException>(() => prepared.Commit(prepared.ProposedProject, Token));
        Assert.Equal(["project.json", "screen.mp4"], Names(directory));
    }

    [Fact]
    public async Task RealMediaFoundationProbePersistsCodedDimensionsRotationAndPlayableSources()
    {
        var project = Store.Load(MakeProject(camera: false));
        var recording = Store.Load(MakeProject(camera: true, events: true));
        var recordingPaths = Store.GetPaths(recording);
        var nativeFixture = Path.Combine(AppContext.BaseDirectory, "StudioMediaFixtures", "native.mp4");
        File.Copy(nativeFixture, recordingPaths.ScreenPath, overwrite: true);
        File.Copy(nativeFixture, recordingPaths.CameraPath!, overwrite: true);
        var nativeInfo = MediaFileProbe.Probe(nativeFixture);
        recording = recording with
        {
            Sources = recording.Sources with
            {
                Screen = recording.Sources.Screen with
                {
                    Width = nativeInfo.Width, Height = nativeInfo.Height, Duration = nativeInfo.Duration,
                    FrameRate = 24,
                },
                Camera = recording.Sources.Camera! with { Duration = nativeInfo.Duration, StartOffset = 0.125 },
            },
            Edits = new() { TrimStart = 0.25 },
        };
        var fixture = Path.Combine(AppContext.BaseDirectory, "StudioMediaFixtures", "flat.mp4");
        var selected = Path.Combine(Outside, "Rotated.mp4");
        File.Copy(fixture, selected);
        var info = MediaFileProbe.Probe(selected);
        Assert.Equal(270, info.RotationDegrees);
        using var prepared = await Store.StageTimelineAsync(project,
            [new(selected, ExpectedVideoIdentity: StudioMediaFileIdentity.Capture(selected)),
             new(recordingPaths.ScreenPath, recording, StudioMediaFileIdentity.Capture(recordingPaths.ScreenPath))], Token);
        var saved = prepared.Commit(prepared.ProposedProject, Token);
        var imported = saved.MediaSources![1].Sources.Screen;
        Assert.Equal(info.Width, imported.Width);
        Assert.Equal(info.Height, imported.Height);
        Assert.Equal(info.RotationDegrees, imported.RotationDegrees);
        Assert.True(imported.Duration > 0);
        File.Move(selected, selected + ".moved");
        Store.Delete(recording.Id);
        var folder = Path.Combine(Outside, "Real");
        Save(saved.Id, folder);
        var opened = Open(folder);
        var copied = Path.Combine(Store.GetPaths(opened).ProjectDirectory, opened.MediaSources![1].Sources.Screen.File);
        Assert.Equal(info, MediaFileProbe.Probe(copied));
        var native = opened.MediaSources[2].Sources;
        Assert.Equal(24, native.Screen.FrameRate);
        Assert.Equal(0.125, native.Camera!.StartOffset);
        Assert.Equal(0.25, opened.Timeline!.Clips[2].Edits.TrimStart);
        Assert.Equal(nativeInfo, MediaFileProbe.Probe(Path.Combine(Store.GetPaths(opened).ProjectDirectory, native.Camera.File)));
    }
}
