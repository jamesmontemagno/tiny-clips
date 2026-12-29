using System.Text.Json;
using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

/// <summary>Background music: narration-shaped clips with fades (project format section 18.2).</summary>
public sealed class StudioMusicTests : StudioProjectFolderTestBase
{
    private static string Fixture(string name, string folder = "timeline") =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StudioFixtures", folder, name));

    private static StudioProject Music() => StudioProjectJson.ReadProject(Fixture("music.json"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void MusicRoundTripsWithUnknownFieldsAndNarrationStaysWithoutIt()
    {
        var project = Music();
        var clips = project.Timeline!.AudioClips!;
        Assert.Null(clips[0].Music);
        Assert.Equal((0.5, 0.25), (clips[1].Music!.FadeIn, clips[1].Music!.FadeOut));
        var json = StudioProjectJson.WriteProject(project);
        var written = JsonNode.Parse(json)!["timeline"]!["audioClips"]!.AsArray();
        Assert.False(written[0]!.AsObject().ContainsKey("music"));
        Assert.Equal("kept", (string)written[1]!["music"]!["futureMusic"]!);
        Assert.Equal(json, StudioProjectJson.WriteProject(StudioProjectJson.ReadProject(json)));

        var negative = json.Replace("\"fadeIn\": 1", "\"fadeIn\": -1", StringComparison.Ordinal)
            .Replace("\"fadeIn\":1", "\"fadeIn\":-1", StringComparison.Ordinal);
        Assert.NotEqual(json, negative);
        Assert.ThrowsAny<Exception>(() => StudioProjectJson.ReadProject(negative));
    }

    [Fact]
    public void FadesEndWhereTheClipOrTheVideoEndsAndOverlappingFadesShrinkInProportion()
    {
        var project = Music();
        var duration = StudioTimelineProjection.Duration(project);
        var clips = project.Timeline!.AudioClips!;
        Assert.Equal((0.5, 0.25), StudioTimelineSound.MusicFades(clips[1], duration));
        Assert.Equal(0, StudioTimelineSound.MusicGain(clips[1], 0, duration));
        Assert.Equal(0.5, StudioTimelineSound.MusicGain(clips[1], 0.25, duration), 9);
        Assert.Equal(1, StudioTimelineSound.MusicGain(clips[1], 1, duration));
        Assert.Equal(0.5, StudioTimelineSound.MusicGain(clips[1], 1.875, duration), 9);
        Assert.Equal(0, StudioTimelineSound.MusicGain(clips[1], 2, duration));

        // The theme is cut off by the end of the video, which is less than its four seconds of fades.
        var length = duration - 2;
        var (fadeIn, fadeOut) = StudioTimelineSound.MusicFades(clips[2], duration);
        Assert.Equal(length / 4, fadeIn, 9);
        Assert.Equal(length * 3 / 4, fadeOut, 9);
        Assert.Equal(0, StudioTimelineSound.MusicGain(clips[2], duration, duration), 9);
        Assert.Equal(1, StudioTimelineSound.MusicGain(clips[2], 2 + fadeIn, duration), 9);

        // Narration has no envelope.
        Assert.Equal((0.0, 0.0), StudioTimelineSound.MusicFades(clips[0], duration));
    }

    [Fact]
    public void NewMusicFollowsTheLastMusicThenThePlayheadThenTheStart()
    {
        var project = Music();
        var duration = StudioTimelineProjection.Duration(project);
        var none = project with { Timeline = project.Timeline! with { AudioClips = [project.Timeline.AudioClips![0]] } };
        Assert.Equal(0, StudioTimelineSound.NextMusicStart(none, 1.5));

        var first = none with { Timeline = none.Timeline! with { AudioClips = [.. none.Timeline.AudioClips!, project.Timeline.AudioClips[1]] } };
        Assert.Equal(2, StudioTimelineSound.NextMusicStart(first, 0.25));

        // The theme runs past the end of the video, so the playhead decides.
        Assert.Equal(1.5, StudioTimelineSound.NextMusicStart(project, 1.5));
        Assert.Equal(0, StudioTimelineSound.NextMusicStart(project, duration));
    }

    [Fact]
    public void TheMixFingerprintCountsOnlyAudibleMusicFades()
    {
        var project = Music();
        var mix = StudioFinishedCaptionTrack.Fingerprint(project);
        Assert.Equal(MusicMix, mix);

        StudioProject WithMusic(Func<StudioAudioClip, StudioAudioClip> change) => project with
        {
            Timeline = project.Timeline! with { AudioClips = project.Timeline.AudioClips!.Select(clip => clip.Music is null ? clip : change(clip)).ToArray() },
        };
        var unfaded = WithMusic(clip => clip with { Music = new() });
        Assert.NotEqual(mix, StudioFinishedCaptionTrack.Fingerprint(unfaded));
        // Music without fades hashes as the narration it looks like to an older app.
        Assert.Equal(StudioFinishedCaptionTrack.Fingerprint(WithMusic(clip => clip with { Music = null })),
            StudioFinishedCaptionTrack.Fingerprint(unfaded));
        Assert.Equal(StudioFinishedCaptionTrack.Fingerprint(WithMusic(clip => clip with { Muted = true, Music = null })),
            StudioFinishedCaptionTrack.Fingerprint(WithMusic(clip => clip with { Muted = true })));

        var longer = StudioTimelineSound.EditMusic(project, "song-1", fadeOut: 0.5);
        Assert.NotEqual(mix, StudioFinishedCaptionTrack.Fingerprint(longer));
    }

    [Fact]
    public void AgentsNeitherSeeNorEditMusic()
    {
        var project = Music();
        var paths = new StudioProjectPaths("p", ".", "project.json", "screen.mp4", null, "events.json", "poster.jpg");
        var read = AutomationStudioTimeline.Describe(project, paths);
        Assert.Equal(["first"], read["audioClips"]!.AsArray().Select(clip => (string)clip!["clipId"]!));
        var args = new JsonObject { ["clipId"] = "song-1", ["muted"] = true };
        Assert.Equal("not_found", Assert.Throws<AutomationException>(() =>
            AutomationStudioTimeline.Edit("studio.timeline.audio", project, args)).Code);
    }

    [Fact]
    public void AStepExportLeavesMusicOut()
    {
        using var document = JsonDocument.Parse(Fixture("segment-export.json", "plan"));
        var project = StudioProjectJson.ReadProject(document.RootElement.GetProperty("project").GetRawText());
        var timeline = project.Timeline!;
        var song = timeline.AudioClips![0] with { Id = "song", Music = new() { FadeIn = 1 } };
        project = project with { Timeline = timeline with { AudioClips = [.. timeline.AudioClips, song] } };

        var step = StudioSegmentExport.Build(project, "step", project.Timeline!.AudioClips!.Select(clip => clip.Id));
        Assert.DoesNotContain(step.OverlappingNarration, clip => clip.Id == "song");
        Assert.DoesNotContain(step.Project.Timeline!.AudioClips!, clip => clip.Music is not null);
    }

    [Fact]
    public async Task MusicIsStagedBackToBackReplacedInPlaceAndMixedWithItsFades()
    {
        var project = Store.Load(MakeProject(camera: false));
        var song = WriteTone("song.wav", seconds: 1);
        var other = WriteTone("other.wav", seconds: 2);

        StudioProject Commit(StudioPreparedTimelineEdit edit) => edit.Commit(edit.ProposedProject, Token);
        using (var edit = await Store.StageMusicAsync(project, song, "Song", 0.75, null, Token)) project = Commit(edit);
        var first = Assert.Single(project.Timeline!.AudioClips!);
        Assert.Equal((0.0, StudioTimelineSound.MusicVolume, 3), (first.ProjectStart, first.Volume, project.SchemaVersion));
        Assert.NotNull(first.Music);

        using (var edit = await Store.StageMusicAsync(project, song, "Song again", 0.75, null, Token)) project = Commit(edit);
        var second = project.Timeline!.AudioClips![1];
        Assert.Equal(first.ProjectEnd, second.ProjectStart, 9);

        project = StudioTimelineSound.EditMusic(StudioTimelineSound.Edit(project, second.Id, volume: 0.5), second.Id, fadeIn: 0.25, fadeOut: 0.5);
        Store.Save(project);
        var before = project;
        using (var edit = await Store.StageMusicAsync(project, other, "Other", 0, second.Id, Token)) project = Commit(edit);
        var replaced = project.Timeline!.AudioClips![1];
        Assert.Equal((second.Id, second.ProjectStart, 0.5, "Other"), (replaced.Id, replaced.ProjectStart, replaced.Volume, replaced.Name));
        Assert.Equal((0.25, 0.5), (replaced.Music!.FadeIn, replaced.Music.FadeOut));
        Assert.Equal((0.0, 2.0), (replaced.SourceStart, Math.Round(replaced.SourceEnd, 3)));
        Assert.Contains(project.Timeline.AudioSources!, source => source.Id == second.SourceId);

        var model = new StudioEditorModel(before);
        model.AdoptManifest(project);
        model.Undo();
        Assert.Equal(second.SourceId, model.Manifest.Timeline!.AudioClips![1].SourceId);

        // Only the music is heard: the screen file is not a recording.
        var silent = StudioTimelineSound.Edit(project, project.Timeline.Clips[0].Id, muted: true);
        using var mediaFoundation = StudioMediaFoundation.Startup();
        using var mix = new StudioTimelineAudio(silent, Store.GetPaths(silent), Token);
        var samples = Read(mix);
        double At(double seconds) => Math.Abs(samples[(int)(seconds * 48000) * 2]) / (double)short.MaxValue;
        // The first track has no fades: a quarter of the tone's 0.5 at once.
        Assert.InRange(At(0.01), 0.12, 0.13);
        // The second, at half volume, rises over a quarter of a second.
        Assert.InRange(At(1.0 + 0.002), 0, 0.01);
        Assert.InRange(At(1.0 + 0.125), 0.12, 0.13);
        Assert.InRange(At(1.0 + 0.5), 0.24, 0.26);

        // Change gain between contiguous blocks in the same reader, while the second clip fades in.
        mix.Seek(54000);
        Assert.True(mix.TryRead(out _, out var beforeGain));
        Assert.InRange(Math.Abs(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(beforeGain)[0]) / (double)short.MaxValue, 0.12, 0.13);
        mix.UpdateAudioSettings(StudioTimelineSound.Edit(silent, replaced.Id, volume: 0.2));
        Assert.True(mix.TryRead(out var startSample, out var afterGain));
        var fade = (startSample / 48000d - replaced.ProjectStart) / 0.25;
        var amplitude = Math.Abs(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(afterGain)[0]) / (double)short.MaxValue;
        Assert.Equal(0.5 * 0.2 * fade, amplitude, 3);
    }

    // Shared with the macOS StudioProjectTests: both apps must hash this fixture the same way.
    private const string MusicMix = "mix1:8beee932ff3285f9bfa287c9f7c92ca59f2a1f001ff6fa1b6faa7abce942d569";

    private string WriteTone(string name, double seconds)
    {
        var path = Path.Combine(Outside, name);
        using var writer = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(48000, 16, 2));
        for (var i = 0; i < seconds * 48000; i++)
        {
            writer.WriteSample(0.5f);
            writer.WriteSample(0.5f);
        }
        return path;
    }

    private static short[] Read(StudioTimelineAudio mix)
    {
        var samples = new List<short>();
        while (mix.TryRead(out _, out var pcm)) samples.AddRange(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm).ToArray());
        return samples.ToArray();
    }
}
