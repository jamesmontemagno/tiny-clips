using System.Text.Json.Nodes;
using NAudio.Wave;
using TinyClips.Core.Automation;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

/// <summary>Audio-only exports of real Studio projects: the files they write, and what they refuse.</summary>
public sealed class StudioAudioExporterTests : StudioEditorSessionTestBase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VideoFolder
    {
        get
        {
            var folder = Path.GetDirectoryName(ExportPath)!;
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    // A 3-second recording of a 440 Hz tone with its middle second cut, so two seconds are kept.
    private (StudioProject Project, StudioProjectPaths Paths) Recording(bool muted = false)
    {
        var id = CreateProject(writeScreenFile: false);
        var file = Path.Combine(Projects.GetPaths(id).ProjectDirectory, "original.wav");
        WriteTone(file, 3);
        var project = Projects.Load(id) with
        {
            Sources = new() { Screen = new() { Duration = 3, External = true, File = file, Width = 640, Height = 360 } },
            Edits = new() { Cuts = [new() { Start = 1, End = 2 }] },
            Audio = new() { Muted = muted },
        };
        Projects.Save(project);
        return (project, Projects.GetPaths(project));
    }

    private static void WriteTone(string path, int seconds)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(48000, 16, 2));
        for (var i = 0; i < 48000 * seconds; i++)
        {
            var value = (float)(0.2 * Math.Sin(2 * Math.PI * 440 * i / 48000));
            writer.WriteSample(value);
            writer.WriteSample(value);
        }
    }

    private static long DecodedSamples(string path)
    {
        using var reader = new MediaFoundationReader(path);
        Assert.Equal(48000, reader.WaveFormat.SampleRate);
        Assert.Equal(2, reader.WaveFormat.Channels);
        var buffer = new byte[1 << 16];
        long bytes = 0;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            bytes += read;
        }

        return bytes / reader.WaveFormat.BlockAlign;
    }

    [Theory]
    [InlineData("m4a", StudioAudioExportFormat.M4a, 160_000)]
    [InlineData("mp3", StudioAudioExportFormat.Mp3, 256_000)]
    [InlineData("WAV", StudioAudioExportFormat.Wav, null)]
    public async Task WritesTheKeptSoundAt48kHzStereoInTheFormatTheExtensionNames(string extension, StudioAudioExportFormat format, int? bitrate)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation is only on Windows.");
        var (project, paths) = Recording();
        var output = Path.Combine(VideoFolder, "Sound." + extension);
        var progress = new List<double>();

        var result = await new StudioAudioExporter().ExportAsync(project, paths, output, StudioExportQuality.High,
            new SynchronousProgress(progress.Add), Token);

        Assert.Equal(output, result.Path);
        Assert.Equal(format, result.Format);
        Assert.Equal(bitrate, result.Bitrate);
        Assert.Equal(bitrate is null ? null : StudioExportQuality.High, result.Quality);
        Assert.Equal((96_000L, 2.0, 48000, 2), (result.Samples, result.DurationSeconds, result.SampleRate, result.Channels));
        Assert.Equal(96_000, StudioAudioExporter.SampleCount(project));
        Assert.Equal(1, progress[^1]);
        Assert.Equal([output], Directory.GetFiles(VideoFolder));
        var header = new byte[12];
        using (var stream = File.OpenRead(output))
        {
            stream.ReadExactly(header);
        }

        switch (format)
        {
            case StudioAudioExportFormat.Wav:
                Assert.Equal(StudioWavFileWriter.Header(96_000 * 4).AsSpan(0, 12).ToArray(), header);
                Assert.Equal(44 + (96_000 * 4), new FileInfo(output).Length);
                using (var wav = new WaveFileReader(output))
                {
                    Assert.Equal((48000, 2, 16, 96_000L), (wav.WaveFormat.SampleRate, wav.WaveFormat.Channels, wav.WaveFormat.BitsPerSample, wav.SampleCount));
                    var samples = new float[96_000 * 2];
                    Assert.Equal(samples.Length, wav.ToSampleProvider().Read(samples.AsSpan()));
                    Assert.InRange(Math.Sqrt(samples.Average(value => value * value)), 0.13, 0.15);
                }
                break;
            case StudioAudioExportFormat.M4a:
                Assert.Equal("ftyp"u8.ToArray(), header[4..8]);
                Assert.InRange(DecodedSamples(output), 96_000 - 2048, 96_000 + 2048);
                break;
            default:
                Assert.True(header.AsSpan(0, 3).SequenceEqual("ID3"u8) || (header[0] == 0xFF && (header[1] & 0xE0) == 0xE0));
                Assert.InRange(DecodedSamples(output), 96_000 - 2304, 96_000 + 2304);
                break;
        }

        Assert.Equal(1, Projects.Load(project.Id).SchemaVersion);
        Assert.Empty(Projects.Load(project.Id).Exports);
    }

    [Theory]
    [InlineData(StudioAudioExportFormat.M4a)]
    [InlineData(StudioAudioExportFormat.Mp3)]
    public async Task TheQualityChoosesTheBitrateOfLossyFiles(StudioAudioExportFormat format)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation is only on Windows.");
        var (project, paths) = Recording();
        var sizes = new List<long>();
        foreach (var quality in new[] { StudioExportQuality.Small, StudioExportQuality.Standard, StudioExportQuality.High, StudioExportQuality.Best })
        {
            var output = Path.Combine(VideoFolder, $"{quality}{StudioAudioExportPresets.Extension(format)}");
            var result = await new StudioAudioExporter().ExportAsync(project, paths, output, quality, cancellationToken: Token);
            Assert.Equal(StudioAudioExportPresets.Bitrate(format, quality), result.Bitrate);
            var size = new FileInfo(output).Length;
            var estimate = StudioAudioExportPresets.EstimateBytes(format, quality, result.DurationSeconds);
            Assert.InRange(size, estimate * 0.7, (estimate * 1.3) + 4096);
            sizes.Add(size);
        }

        Assert.Equal(sizes.Order(), sizes);
        Assert.Equal(sizes.Count, sizes.Distinct().Count());
    }

    [Fact]
    public async Task TheSoundIsAsLongAsTheAudioTrackOfTheVideoExport()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation is only on Windows.");
        var id = CreateProject(writeScreenFile: false);
        var directory = Projects.GetPaths(id).ProjectDirectory;
        foreach (var name in new[] { "native.mp4", "flat.mp4" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "StudioMediaFixtures", name), Path.Combine(directory, name));
        }

        File.WriteAllText(Path.Combine(directory, "recording-events.json"), """{"schemaVersion":1,"clicks":[]}""");
        Projects.Save(StudioProjectJson.ReadProject(RenderFixture.Replace("render-test", id, StringComparison.Ordinal)));
        var project = Projects.Load(id);
        var paths = Projects.GetPaths(project);
        var video = Path.Combine(VideoFolder, "Video.mp4");
        await new StudioExporter().ExportAsync(project, new StudioEvents(), paths, video, cancellationToken: Token);
        var sound = Path.Combine(VideoFolder, "Sound.wav");
        var result = await new StudioAudioExporter().ExportAsync(project, paths, sound, StudioExportQuality.High, cancellationToken: Token);

        Assert.Equal(StudioAudioExporter.SampleCount(project), result.Samples);
        Assert.InRange(result.Samples, 1, long.MaxValue);
        Assert.InRange(DecodedSamples(video), result.Samples - 1024, result.Samples + 1024);
        var m4a = await new StudioAudioExporter().ExportAsync(project, paths, Path.Combine(VideoFolder, "Sound.m4a"), StudioExportQuality.High, cancellationToken: Token);
        Assert.Equal(result.Samples, m4a.Samples);
    }

    // The macOS rendering fixture: a native recording with a cut and a speed change, then a rotated import.
    internal const string RenderFixture = """
        {
          "schemaVersion": 2,
          "id": "render-test",
          "sources": { "screen": { "file": "not-used.mp4", "width": 96, "height": 64, "frameRate": 30, "duration": 99 } },
          "canvas": { "padding": 0, "background": { "style": "none" } },
          "screen": { "cornerRadius": 0, "shadow": 0 },
          "audio": { "muted": true },
          "mediaSources": [
            {
              "id": "recording", "kind": "nativeRecording",
              "sources": {
                "screen": { "file": "native.mp4", "width": 64, "height": 48, "frameRate": 24, "duration": 1, "audioTracks": ["microphone"] },
                "camera": { "file": "native.mp4", "width": 64, "height": 48, "duration": 1, "startOffset": 0.125 },
                "events": "recording-events.json"
              }
            },
            {
              "id": "import", "kind": "flatVideo",
              "sources": { "screen": { "file": "flat.mp4", "width": 64, "height": 32, "rotationDegrees": 270, "frameRate": 60, "duration": 1 } }
            }
          ],
          "timeline": { "clips": [
            {
              "id": "native", "sourceId": "recording", "sourceStart": 0, "sourceEnd": 1,
              "edits": { "cuts": [{ "start": 0.25, "end": 0.5 }], "speed": [{ "start": 0.5, "end": 1, "rate": 2 }] },
              "scenes": [{ "start": 0, "layout": "camera" }],
              "audio": { "microphoneVolume": 0.75 }
            },
            {
              "id": "rotated", "sourceId": "import", "sourceStart": 0.25, "sourceEnd": 0.75,
              "audio": { "volume": 0.25 }
            }
          ] }
        }
        """;

    [Fact]
    public async Task NeverReplacesAFileAndLeavesNothingWhenCancelled()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation is only on Windows.");
        var (project, paths) = Recording();
        var existing = Path.Combine(VideoFolder, "Taken.m4a");
        File.WriteAllText(existing, "mine");

        await Assert.ThrowsAsync<IOException>(() =>
            new StudioAudioExporter().ExportAsync(project, paths, existing, StudioExportQuality.High, cancellationToken: Token));
        Assert.Equal("mine", File.ReadAllText(existing));

        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new StudioAudioExporter().ExportAsync(project, paths, Path.Combine(VideoFolder, "Cancelled.wav"), StudioExportQuality.High, cancellationToken: cancel.Token));
        Assert.Equal([existing], Directory.GetFiles(VideoFolder));
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new StudioAudioExporter().ExportAsync(project, paths, Path.Combine(VideoFolder, "Sound.aac"), StudioExportQuality.High, cancellationToken: Token);
        });
    }

    [Fact]
    public void RefusesAPlanAndAProjectWithNoSound()
    {
        var plan = Projects.CreatePlannedProject("", null, "1.9.0");
        var planned = Assert.Throws<StudioProjectInvalidException>(() =>
        {
            _ = new StudioAudioExporter().ExportAsync(plan, Projects.GetPaths(plan.Id), Path.Combine(VideoFolder, "Plan.m4a"), StudioExportQuality.High, cancellationToken: Token);
        });
        Assert.Equal("Record a segment of the plan before exporting.", planned.Message);

        var (muted, paths) = Recording(muted: true);
        foreach (var format in StudioAudioExportPresets.Formats)
        {
            var silent = Assert.Throws<StudioProjectInvalidException>(() =>
            {
                _ = new StudioAudioExporter().ExportAsync(muted, paths, Path.Combine(VideoFolder, "Muted" + StudioAudioExportPresets.Extension(format)), StudioExportQuality.High, cancellationToken: Token);
            });
            Assert.Equal(StudioAudioExportPresets.NoSoundMessage, silent.Message);
        }

        Assert.Empty(Directory.GetFiles(VideoFolder));
    }

    [Fact]
    public async Task FinishedCaptionsThatNeedReviewDoNotStopTheSoundWhichHasTheNarration()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation is only on Windows.");
        var fixture = StudioProjectJson.ReadProject(StudioFinishedCaptionTests.Fixture());
        var source = fixture.MediaSources![0];
        var id = CreateProject();
        var directory = Projects.GetPaths(id).ProjectDirectory;
        WriteTone(Path.Combine(directory, "screen.wav"), 6);
        WriteTone(Path.Combine(directory, "narration-test.wav"), 5);
        var captions = fixture.Timeline!.FinishedCaptions!;
        Projects.Save(fixture with
        {
            Id = id,
            MediaSources = [source with { Sources = source.Sources with { Screen = source.Sources.Screen with { File = "screen.wav" } } }],
            Timeline = fixture.Timeline with
            {
                FinishedCaptions = captions with { Active = true, ReviewedMix = "mix1:" + new string('0', 64), Overlay = captions.Overlay with { Enabled = true } },
            },
        });
        var project = Projects.Load(id);
        Assert.True(StudioFinishedCaptionTrack.WouldDrawStale(project));

        var result = await new StudioAudioExporter().ExportAsync(project, Projects.GetPaths(project), Path.Combine(VideoFolder, "Captioned.wav"),
            StudioExportQuality.High, cancellationToken: Token);

        Assert.Equal(StudioAudioExporter.SampleCount(project), result.Samples);
        var expected = StudioRenderingMath.SecondsToSamples(StudioTimelineProjection.Duration(project), 48000);
        Assert.InRange(result.Samples, expected - 1600, expected + 1600);
        Assert.Null(result.Quality);
        Assert.Empty(Projects.Load(id).Exports);
    }

    [Fact]
    public async Task TheEditorExportsTheSoundWithoutChangingTheProject()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation is only on Windows.");
        var (project, _) = Recording();
        var before = File.ReadAllBytes(Path.Combine(Projects.GetPaths(project.Id).ProjectDirectory, StudioProjectStore.ProjectFileName));
        var session = await OpenAsync(project.Id);
        var audioExported = new List<string>();
        session.AudioExported += (_, e) => audioExported.Add(e.Path);
        var output = Path.Combine(VideoFolder, "Editor.mp3");

        var export = session.ExportAudioAsync(output, StudioExportQuality.Small);
        Assert.True(session.IsExporting);
        await PumpUntilCompletedAsync(export);

        Assert.Equal(StudioExportOutcome.Exported, await export);
        Assert.Equal([output], audioExported);
        Assert.Empty(ExportedPaths);
        Assert.Empty(Errors);
        Assert.False(session.IsExporting);
        Assert.Equal(1, LogCount("exporter.audio"));
        Assert.True(File.Exists(output));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Projects.GetPaths(project.Id).ProjectDirectory, StudioProjectStore.ProjectFileName)));

        Assert.Equal(StudioExportOutcome.NotStarted, await session.ExportAudioAsync(output, StudioExportQuality.Small));
        Assert.Contains("never replaces", Assert.Single(Errors));
    }

    [Fact]
    public void TheWavHeaderDescribes48kHzStereo16BitPcm()
    {
        var header = StudioWavFileWriter.Header(192_000);
        Assert.Equal(44, header.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(header, 0, 4));
        Assert.Equal(36u + 192_000, BitConverter.ToUInt32(header, 4));
        Assert.Equal("WAVEfmt ", System.Text.Encoding.ASCII.GetString(header, 8, 8));
        Assert.Equal(16u, BitConverter.ToUInt32(header, 16));
        Assert.Equal((ushort)1, BitConverter.ToUInt16(header, 20));
        Assert.Equal((ushort)2, BitConverter.ToUInt16(header, 22));
        Assert.Equal(48_000u, BitConverter.ToUInt32(header, 24));
        Assert.Equal(192_000u, BitConverter.ToUInt32(header, 28));
        Assert.Equal((ushort)4, BitConverter.ToUInt16(header, 32));
        Assert.Equal((ushort)16, BitConverter.ToUInt16(header, 34));
        Assert.Equal("data", System.Text.Encoding.ASCII.GetString(header, 36, 4));
        Assert.Equal(192_000u, BitConverter.ToUInt32(header, 40));

        Assert.Equal(uint.MaxValue - 3, BitConverter.ToUInt32(StudioWavFileWriter.Header(StudioAudioExportPresets.MaxWavDataBytes), 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => StudioWavFileWriter.Header(StudioAudioExportPresets.MaxWavDataBytes + 4));
    }

    [Fact]
    public void AgentsNameANewAudioFileDirectlyInTheVideoFolder()
    {
        var folder = VideoFolder;
        var (path, format) = AutomationStudioAudioExport.Destination(Path.Combine(folder, "Sound.MP3"), folder + Path.DirectorySeparatorChar);
        Assert.Equal(Path.Combine(folder, "Sound.MP3"), path);
        Assert.Equal(StudioAudioExportFormat.Mp3, format);

        File.WriteAllText(Path.Combine(folder, "Taken.wav"), "x");
        foreach (var bad in new[]
        {
            Path.Combine(folder, "Sound.aac"),
            Path.Combine(folder, "Sound.mp4"),
            Path.Combine(folder, ".wav"),
            Path.Combine(folder, "Inner", "Sound.m4a"),
            Path.Combine(Path.GetDirectoryName(folder)!, "Sound.m4a"),
            "Sound.m4a",
            @"\\?\" + Path.Combine(folder, "Sound.m4a"),
            Path.Combine(folder, "Taken.wav"),
            Path.Combine(folder, "taken.WAV"),
        })
        {
            var error = Assert.Throws<AutomationException>(() => AutomationStudioAudioExport.Destination(bad, folder));
            Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
        }
    }

    [Fact]
    public void AgentsGetTheRememberedQualityUnlessTheyNameAPreset()
    {
        Assert.Equal(StudioExportQuality.Small, AutomationStudioAudioExport.Quality(new JsonObject(), StudioExportQuality.Small));
        Assert.Equal(StudioExportQuality.Small, AutomationStudioAudioExport.Quality(new JsonObject { ["quality"] = null }, StudioExportQuality.Small));
        Assert.Equal(StudioExportQuality.Best, AutomationStudioAudioExport.Quality(new JsonObject { ["quality"] = "best" }, StudioExportQuality.Small));
        foreach (var bad in new JsonNode[] { "lossless", 192, true })
        {
            var error = Assert.Throws<AutomationException>(() => AutomationStudioAudioExport.Quality(new JsonObject { ["quality"] = bad }, StudioExportQuality.High));
            Assert.Equal(AutomationErrorCodes.InvalidParams, error.Code);
            Assert.Contains("best, high, standard, small", error.Message);
        }

        var (muted, _) = Recording(muted: true);
        var silent = Assert.Throws<AutomationException>(() => AutomationStudioAudioExport.RequireExportable(muted, StudioAudioExportFormat.M4a));
        Assert.Equal(AutomationErrorCodes.InvalidParams, silent.Code);
        var plan = Assert.Throws<AutomationException>(() =>
            AutomationStudioAudioExport.RequireExportable(Projects.CreatePlannedProject("", null, "1.9.0"), StudioAudioExportFormat.Wav));
        Assert.Equal(AutomationErrorCodes.InvalidParams, plan.Code);
    }

    [Fact]
    public void AgentsLearnTheFormatBitrateAndLengthOfTheFile()
    {
        var wav = AutomationStudioAudioExport.Result("p", new StudioAudioExportResult(@"C:\Videos\a.wav", StudioAudioExportFormat.Wav, null, null, 96_000, 48_000, 2));
        Assert.Equal("wav", wav["format"]!.GetValue<string>());
        Assert.Null(wav["quality"]);
        Assert.Null(wav["bitrate"]);
        Assert.True(wav.ContainsKey("quality"));
        Assert.True(wav.ContainsKey("bitrate"));
        Assert.Equal(2.0, wav["durationSeconds"]!.GetValue<double>());
        Assert.Equal(48_000, wav["sampleRate"]!.GetValue<int>());
        Assert.Equal(2, wav["channels"]!.GetValue<int>());

        var m4a = AutomationStudioAudioExport.Result("p", new StudioAudioExportResult(@"C:\Videos\a.m4a", StudioAudioExportFormat.M4a, StudioExportQuality.High, 160_000, 72_000, 48_000, 2));
        Assert.Equal("high", m4a["quality"]!.GetValue<string>());
        Assert.Equal(160_000, m4a["bitrate"]!.GetValue<int>());
        Assert.Equal(1.5, m4a["durationSeconds"]!.GetValue<double>());
    }

    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
