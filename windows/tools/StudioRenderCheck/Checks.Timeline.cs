using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Preview;
using TinyClips.Core.Studio.Rendering;
using TinyClips.Core.Studio.Transcription;
using Vortice.Direct3D11;

namespace TinyClips.Tools.StudioRenderCheck;

internal static class TimelineChecks
{
    public static async Task Run(Harness harness)
    {
        if (!harness.Wants("timeline")) return;
        foreach (var join in Enum.GetValues<StudioClipTransition>())
        {
            await harness.Check("timeline", $"timeline: decoded pictures, sound, posters and preview through {join}", context => Joins(context, join));
        }
        await harness.Check("timeline", "timeline: dissolve with software rendering and encoding", context => Joins(context, StudioClipTransition.CrossDissolve, warp: true));
        await harness.Check("timeline", "timeline: slow fade preparation and seeking between fades", SeekBetweenFades);
        await harness.Check("timeline", "timeline: overlapping narration, original silences and a muted incoming clip", Narration);
        await harness.Check("timeline", "timeline: voice cleanup in edited PCM, caption review and decoded export", VoiceCleanup);
        await harness.Check("timeline", "timeline: finished captions in preview and decoded MP4", FinishedCaptions);
        await harness.Check("timeline", "timeline: reopen and export a new native recording without finished captions", NativeRecording);
        await harness.Check("timeline", "timeline: native camera offset and rotated Mac test card", NativeAndRotated);
        await harness.Check("timeline", "timeline: cancellation preserves destination and releases media", Cancellation);
    }

    private static (StudioProject Project, StudioProjectPaths Paths, TestClip Screen, TestClip Other) Setup(CheckContext context, StudioClipTransition join)
    {
        var screen = context.Harness.Clips.SmallScreen;
        var other = context.Harness.Clips.Camera;
        if (join is StudioClipTransition.FadeThroughBlack or StudioClipTransition.FadeThroughWhite)
            other = other with { Spec = ClipSpec.Camera(3840, 2160) };
        var folder = context.Folder();
        File.Copy(screen.Path, Path.Combine(folder, "first.mp4"), true);
        // Keep the independently generated green camera test card, but give its screen stream sound.
        var secondPath = Path.Combine(folder, "second.mp4");
        Media.WriteClip(secondPath, other.Spec, 30, 1, 120, Tones.Synthesize(4, Media.AudioRate));
        var project = StudioTimelineEditing.ToTimelineProject(Projects.Create(screen, null) with
        {
            Sources = new StudioSources { Screen = new StudioScreenSource { File = "first.mp4", Width = 640, Height = 480, Duration = screen.DurationSeconds, FrameRate = 30 } },
            Canvas = new StudioCanvas { Padding = 0, Background = new StudioBackground { Style = StudioBackgroundStyle.None } },
            Screen = new StudioScreenStyle { Shadow = 0, CornerRadius = 0 },
            Edits = new StudioEdits { TrimEnd = 2 },
            Audio = new StudioAudio { Volume = 0.8 },
        });
        project = project with
        {
            MediaSources = [project.MediaSources![0], new StudioMediaSource
            {
                Id = "other", Kind = StudioMediaSourceKind.FlatVideo,
                Sources = new StudioSources { Screen = new StudioScreenSource { File = "second.mp4", Width = other.Spec.Width, Height = other.Spec.Height, Duration = 4, FrameRate = 30 } },
            }],
            Timeline = project.Timeline! with
            {
                Clips = [project.Timeline.Clips[0] with
                {
                    Overlays = new StudioOverlays { Annotations = [new StudioAnnotation
                    {
                        Id = "redaction", Kind = StudioAnnotationKinds.Redact, Attach = StudioAnnotationAttach.Frame,
                        Start = 0, End = 2, X = .5, Y = .72, Width = .2, Height = .12,
                        RedactStyle = StudioRedactStyle.Solid, Fill = "#000000",
                    }, new StudioAnnotation
                    {
                        Id = "lens", Kind = StudioAnnotationKinds.Magnify, Attach = StudioAnnotationAttach.Frame,
                        Start = 0, End = 2, X = .5, Y = .66, Diameter = .48,
                    }] },
                }, new StudioTimelineClip
                {
                    Id = "second", SourceId = "other", SourceStart = 1, SourceEnd = 3, TransitionIn = join,
                    Audio = new StudioAudio { Volume = 0.4 },
                    Overlays = new StudioOverlays(),
                }],
            },
        };
        return (project, Projects.Paths(folder, screen, null), screen, other);
    }

    private static async Task Joins(CheckContext context, StudioClipTransition join, bool warp = false)
    {
        var (project, paths, screen, other) = Setup(context, join);
        var colorFade = join is StudioClipTransition.FadeThroughBlack or StudioClipTransition.FadeThroughWhite;
        var map = StudioTimelineProjection.Map(project);
        var duration = join == StudioClipTransition.CrossDissolve ? 3.5 : 4;
        var incoming = join == StudioClipTransition.CrossDissolve ? 1.5 : 2;
        var output = Path.Combine(paths.ProjectDirectory, "joined.mp4");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var result = await new StudioExporter().ExportAsync(project, new StudioEvents(), paths, output,
            new StudioExportOptions(LongSideLimit: 640,
                DevicePreference: warp ? StudioRenderDevicePreference.WarpOnly : StudioRenderDevicePreference.HardwareWithWarpFallback),
            cancellationToken: timeout.Token);
        context.Expect(result.Width == 640 && result.Height == 480 && result.FrameCount == (int)(duration * 30), $"canvas/fps/duration: {result.Width}x{result.Height}, {result.FrameCount} frames");
        var decoded = new Dictionary<int, Picture>();
        Media.ReadFrames(output, true, frame => { decoded[frame.Index] = frame.Picture; return true; });
        foreach (var index in new[] { 15, 46, 52, 57, 59, 60, 63, 68, 84 })
        {
            var time = (index + 0.5) / 30;
            var picture = decoded[index];
            var expected = time < incoming ? screen.Spec.Background : other.Spec.Background;
            if (join == StudioClipTransition.CrossDissolve && time is >= 1.5 and < 2)
                expected = screen.Spec.Background.Mix(other.Spec.Background, (time - 1.5) / 0.5);
            if (join is StudioClipTransition.FadeThroughBlack or StudioClipTransition.FadeThroughWhite && time is >= 1.75 and < 2.25)
                expected = expected.Mix(join == StudioClipTransition.FadeThroughWhite ? new Rgb(255, 255, 255) : new Rgb(0, 0, 0), 1 - Math.Abs(time - 2) / 0.25);
            var got = picture.Average(480, 360, 3);
            context.Expect(got.Distance(expected) < 14, $"frame {index}: color {got}, expected {expected}");
            var redaction = time < incoming ? new Rgb(0, 0, 0) : other.Spec.Background;
            if (join == StudioClipTransition.CrossDissolve && time is >= 1.5 and < 2)
                redaction = new Rgb(0, 0, 0).Mix(other.Spec.Background, (time - 1.5) / .5);
            if (join is StudioClipTransition.FadeThroughBlack or StudioClipTransition.FadeThroughWhite && time is >= 1.75 and < 2.25)
                redaction = redaction.Mix(join == StudioClipTransition.FadeThroughWhite ? new Rgb(255, 255, 255) : new Rgb(0, 0, 0), 1 - Math.Abs(time - 2) / .25);
            context.Expect(picture.Average(320, 346, 2).Distance(redaction) < 15, $"frame {index}: outgoing redaction remains local before/during/after join");
            // Outside the redaction itself, the outgoing lens must enlarge only the masked copy.
            context.Expect(picture.Average(320, 398, 2).Distance(redaction) < 15, $"frame {index}: outgoing lens is masked before blending");
        }
        // The coded frames distinguish a new source and its trim, not just its background.
        context.Expect(FrameCode.Decode(decoded[15], screen.Spec, ClipMap.Identity) == 15, "outgoing source frame is 15");
        var secondIndex = 84;
        var local = StudioTimelineProjection.ProjectForClip(project, "second");
        var resolved = StudioLayoutResolver.Resolve(local, new StudioEvents(), 1 + (secondIndex + .5) / 30 - incoming, 640, 480);
        var decodedNumber = FrameCode.Decode(decoded[secondIndex], other.Spec, Projects.ScreenMap(resolved.Screen!.Value, other.Spec));
        context.Expect(decodedNumber == (int)Math.Floor((1 + (secondIndex + .5) / 30 - incoming) * 30), $"incoming coded frame {decodedNumber} has its own trim/time");

        var audio = Media.ReadAudio(output)!;
        double Expected(long sample)
        {
            var t = sample / (double)audio.SampleRate;
            var firstGain = t < 2 ? 0.8 : 0;
            var secondGain = t >= incoming ? 0.4 : 0;
            if (join == StudioClipTransition.CrossDissolve && t is >= 1.5 and < 2)
            {
                firstGain *= (2 - t) / .5;
                secondGain *= (t - 1.5) / .5;
            }
            return Tones.Value(sample, audio.SampleRate) * firstGain
                + Tones.Value((long)Math.Round((t - incoming + 1) * audio.SampleRate), audio.SampleRate) * secondGain;
        }
        var alignment = Tones.Align(audio.Left, Expected, Math.Min(audio.Length, (long)(duration * audio.SampleRate)), 240);
        context.Expect(Math.Abs(alignment.Lag) <= 4 && alignment.Match > .985, $"decoded sound lag={alignment.Lag}, correlation={alignment.Match:0.0000}");

        var poster = Path.Combine(paths.ProjectDirectory, "poster.jpg");
        await new StudioExporter().WritePosterAsync(project, new StudioEvents(), paths, poster, 640, 52 / 30d, timeout.Token);
        using (var bitmap = new Bitmap(poster))
        {
            var pixel = bitmap.GetPixel(480, 360);
            context.Expect(new Rgb(pixel.R, pixel.G, pixel.B).Distance(decoded[52].Average(480, 360, 2)) < 15, "poster matches the composed join frame");
        }

        // Same public factory and same surface as the app; zero volume still exercises the audio clock.
        await using var preview = await new StudioPreviewFactory(new StudioPreviewOptions
        {
            ZeroVolume = true,
            SoftwareDevice = warp || colorFade,
        }).OpenAsync(project, new StudioEvents(), paths, timeout.Token);
        var engine = (IStudioSurfacePreview)preview;
        var surface = new Surface();
        engine.AttachSurface(surface);
        foreach (var index in new[] { 15, 52, 63, 84, 0, 59 })
        {
            var before = surface.Count;
            preview.Seek(index / 30d);
            context.Expect(Math.Abs(preview.Position - index / 30d) < .001, "Seek immediately reports requested project position");
            await Wait(() => surface.Count > before, timeout.Token);
            // A queued preceding frame may finish immediately before the seek is admitted.
            await Task.Delay(80, timeout.Token);
            var got = surface.Picture!.Average(480, 360, 3);
            context.Expect(got.Distance(decoded[index].Average(480, 360, 3)) < 15, $"preview frame {index} agrees with export");
            context.Expect(surface.Picture!.Average(320, 398, 2).Distance(decoded[index].Average(320, 398, 2)) < 15,
                $"preview lens at frame {index} agrees with export");
        }
        // Also seek back into the fade-out and play again from there without waiting for a paused frame.
        foreach (var start in colorFade ? new[] { 0.6, 1.8 } : new[] { 1.4 })
        {
            var playbackPixels = new ConcurrentQueue<(Rgb Outgoing, Rgb Incoming)>();
            if (colorFade)
                surface.OnPresent = picture => playbackPixels.Enqueue((picture.Average(480, 360, 3), picture.Average(320, 346, 2)));
            preview.Seek(start);
            preview.Play();
            await Wait(() => preview.Position > 2.4, timeout.Token);
            preview.Pause();
            surface.OnPresent = null;
            if (colorFade)
            {
                var color = join == StudioClipTransition.FadeThroughWhite ? new Rgb(255, 255, 255) : new Rgb(0, 0, 0);
                var outgoingBlend = screen.Spec.Background.Mix(color, .5);
                var incomingBlend = other.Spec.Background.Mix(color, .5);
                context.Expect(playbackPixels.Any(pixel => pixel.Outgoing.Distance(outgoingBlend) < 14),
                    $"live playback from {start}s fades out the outgoing picture through {join}");
                context.Expect(playbackPixels.Any(pixel => pixel.Incoming.Distance(incomingBlend) < 14),
                    $"live playback from {start}s reveals the incoming picture through {join}: {string.Join(", ", playbackPixels)}");
            }
        }
        var paused = preview.Position;
        await Task.Delay(150, timeout.Token);
        context.Expect(!preview.IsPlaying && preview.Position == paused, "pause freezes project clock across cut");
        preview.UpdateProject(project with { Timeline = project.Timeline! with
        {
            Clips = [project.Timeline.Clips[0], project.Timeline.Clips[1] with { Audio = new StudioAudio { Muted = true } }],
        } });
        await Task.Delay(150, timeout.Token);
        context.Expect(preview.Position == paused, "updating clip state preserves project position");
        preview.Seek(duration - .2);
        preview.Play();
        await Wait(() => !preview.IsPlaying, timeout.Token);
        context.Expect(preview.Position >= duration - .07, "playback stops at project end");
        engine.DetachSurface(surface);
        context.Note($"duration {result.DurationSeconds:0.000}s; decoded audio correlation {alignment.Match:0.0000}; preview crossed join and stopped");
    }

    private static async Task SeekBetweenFades(CheckContext context)
    {
        var (project, paths, _, other) = Setup(context, StudioClipTransition.FadeThroughBlack);
        var timeline = project.Timeline!;
        project = project with
        {
            Timeline = timeline with
            {
                Clips = [.. timeline.Clips, timeline.Clips[0] with { Id = "third" },
                    timeline.Clips[1] with { Id = "fourth", TransitionIn = StudioClipTransition.FadeThroughWhite }],
            },
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var releaseSecond = new ManualResetEventSlim();
        using var releaseFourth = new ManualResetEventSlim();
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fourthStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPrepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pixelSamples = new ConcurrentQueue<Rgb>();
        await using var preview = await StudioTimelinePreview.OpenAsync(project, paths, new StudioPreviewOptions
        {
            ForceMuted = true,
            BeforeFadeDecode = (id, cancellationToken) =>
            {
                if (id == "second")
                {
                    secondStarted.TrySetResult();
                    releaseSecond.Wait(cancellationToken);
                }
                else if (id == "fourth")
                {
                    fourthStarted.TrySetResult();
                    releaseFourth.Wait(cancellationToken);
                }
            },
            Trace = message =>
            {
                if (message == "Timeline fade prepared: second") secondPrepared.TrySetResult();
            },
        }, timeout.Token);
        var surface = new Surface();
        preview.AttachSurface(surface);
        preview.Play();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), timeout.Token);
        var startFrameCount = surface.Count;
        await Wait(() => preview.Position >= 1.3, timeout.Token);
        context.Expect(surface.Count >= startFrameCount + 8, "outgoing frames continue presenting while the incoming decoder is blocked");
        preview.Pause();
        releaseSecond.Set();
        await secondPrepared.Task.WaitAsync(TimeSpan.FromSeconds(10), timeout.Token);

        surface.OnPresent = picture => pixelSamples.Enqueue(picture.Average(320, 346, 2));
        preview.Seek(5.8);
        preview.Play();
        await fourthStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), timeout.Token);
        await Task.Delay(350, timeout.Token);
        context.Expect(Math.Abs(preview.Position - 5.8) < .001, "the second fade's play clock waits at the seek point for the correct decoder");
        releaseFourth.Set();
        await Wait(() => preview.Position > 6.35, timeout.Token);
        preview.Pause();
        surface.OnPresent = null;
        var incomingBlend = other.Spec.Background.Mix(new Rgb(255, 255, 255), .5);
        context.Expect(pixelSamples.Any(pixel => pixel.Distance(incomingBlend) < 14),
            $"the white fade reveals the fourth clip after seeking: {string.Join(", ", pixelSamples)}");

        pixelSamples.Clear();
        releaseSecond.Reset();
        surface.OnPresent = picture => pixelSamples.Enqueue(picture.Average(320, 346, 2));
        preview.Seek(0.6);
        preview.Play();
        await Wait(() => preview.Position >= 1.9, timeout.Token);
        await Task.Delay(350, timeout.Token);
        context.Expect(preview.Position < 2, "an overdue decoder does not let the clock run past the join");
        releaseSecond.Set();
        await Wait(() => preview.Position > 2.35, timeout.Token);
        preview.Pause();
        surface.OnPresent = null;
        var blackBlend = other.Spec.Background.Mix(new Rgb(0, 0, 0), .5);
        context.Expect(pixelSamples.Any(pixel => pixel.Distance(blackBlend) < 14),
            $"the black fade still reveals the second clip after the clock waits: {string.Join(", ", pixelSamples)}");
        preview.DetachSurface(surface);
    }

    private static async Task Narration(CheckContext context)
    {
        var (project, paths, _, _) = Setup(context, StudioClipTransition.CrossDissolve);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var input = Path.Combine(paths.ProjectDirectory, "test.wav");
        using (var file = new NAudio.Wave.WaveFileWriter(input, new NAudio.Wave.WaveFormat(48000, 16, 2)))
        {
            for (int i = 0; i < 48000 * 3; i++)
            {
                var value = (float)(0.1 * Math.Sin(2 * Math.PI * 1200 * i / 48000));
                file.WriteSample(value);
                file.WriteSample(value);
            }
        }
        var source = StudioNarrationMedia.Import(input, paths.ProjectDirectory, timeout.Token);
        project = StudioTimelineSound.Edit(project, project.Timeline!.Clips[0].Id, silences: [new() { Start = 0.9, End = 1.1 }]);
        project = StudioTimelineSound.Edit(project, "second", muted: true);
        project = StudioTimelineSound.Add(project, source, "First", 1.25);
        var first = project.Timeline!.AudioClips![0];
        project = project with { Timeline = project.Timeline with { AudioClips = [first,
            first with { Id = "again", ProjectStart = 1.5, SourceStart = 0.25, SourceEnd = 1.25, Volume = 0.5 }] } };
        var output = Path.Combine(paths.ProjectDirectory, "narrated.mp4");
        var result = await new StudioExporter().ExportAsync(project, new StudioEvents(), paths, output,
            new StudioExportOptions(LongSideLimit: 640), cancellationToken: timeout.Token);
        context.Expect(result.HasAudio && result.FrameCount == 105, "Narration adds sound without extending the picture");
        var sound = Media.ReadAudio(output)!;
        double Rms(double from, double to) => Tones.Rms(sound.Left[(int)(sound.SampleRate * from)..(int)(sound.SampleRate * to)]);
        var level = Rms(1.3, 1.45);
        context.Expect(Rms(0.01, 0.04) > 2000 && Rms(0.95, 1.08) < 10, "Only the second original burst is silenced");
        context.Expect(level > 1800 && Math.Abs(Rms(1.65, 1.85) / level - 1.5) < 0.05
            && Math.Abs(Rms(2.8, 3.3) / level - 1) < 0.05, "Narrations retain their gains across the dissolve and muted video");
        using var startup = StudioMediaFoundation.Startup();
        using var mix = new StudioTimelineAudio(project, paths, timeout.Token);
        mix.Seek(84000);
        context.Expect(mix.TryRead(out var start, out var pcm) && start == 84000, "Preview seeks inside the overlap");
        var previewLevel = Tones.Rms(MemoryMarshal.Cast<byte, short>(pcm).ToArray());
        context.Expect(Math.Abs(previewLevel / level - 1.5) < 0.05, "Preview PCM agrees with decoded export after seeking");
        context.Note($"Original silence RMS {Rms(0.95, 1.08):0.0}; overlap / single {Rms(1.65, 1.85) / level:0.000}; preview / single {previewLevel / level:0.000}");
    }

    private static async Task VoiceCleanup(CheckContext context)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var folder = context.Folder();
        var input = Path.Combine(folder, "noise.mp4");
        var random = new Random(855);
        var samples = new short[3 * Media.AudioRate * 2];
        for (var i = 0; i < samples.Length / 2; i++)
        {
            var noise = (random.NextDouble() * 2 - 1) * 0.05;
            double Tone(int hz) => Math.Sin(2 * Math.PI * hz * i / Media.AudioRate);
            var voice = i >= 2 * Media.AudioRate ? 0.085 * Tone(440) + 0.035 * Tone(880) + 0.025 * Tone(1320) : 0;
            samples[2 * i] = samples[2 * i + 1] = (short)((noise + voice) * short.MaxValue);
        }
        Media.WriteClip(input, ClipSpec.Screen(640, 480), 30, 1, 90, samples);
        var before = File.ReadAllBytes(input);
        var single = new StudioProject
        {
            Id = "voice-cleanup",
            Sources = new() { Screen = new() { File = "noise.mp4", Duration = 3, Width = 640, Height = 480, FrameRate = 30 } },
            Edits = new() { Cuts = [new() { Start = 0.5, End = 0.75 }] },
        };
        var project = StudioTimelineEditing.ToTimelineProject(single);
        var clipId = project.Timeline!.Clips[0].Id;
        project = StudioTimelineSound.Edit(project, clipId, silences: [new() { Start = 1.75, End = 2 }]);
        var paths = new StudioProjectPaths(project.Id, folder, "", input, null, "", "");
        var plain = StudioCaptionGenerator.ReadFinishedSound(project, paths, null, timeout.Token);
        project = StudioTimelineSound.EditWithCleanup(project, clipId,
            systemCleanup: new() { ReduceNoise = true, NoiseStrength = 1 });
        var review = StudioCaptionGenerator.ReadFinishedSound(project, paths, null, timeout.Token);
        var output = Path.Combine(folder, "cleaned.mp4");
        await new StudioExporter().ExportAsync(project, new StudioEvents(), paths, output,
            new StudioExportOptions(LongSideLimit: 640), cancellationToken: timeout.Token);
        var sound = Media.ReadAudio(output)!;
        using var startup = StudioMediaFoundation.Startup();
        using var mix = new StudioTimelineAudio(project, paths, timeout.Token);
        var preview = new List<short>();
        while (mix.TryRead(out _, out var pcm))
        {
            var interleaved = MemoryMarshal.Cast<byte, short>(pcm);
            for (var i = 0; i < interleaved.Length; i += 2) preview.Add(interleaved[i]);
        }
        static double Rms(float[] values, int rate, double from, double to) =>
            Math.Sqrt(values[(int)(rate * from)..(int)(rate * to)].Average(value => value * value));
        var rendered = Array.ConvertAll(sound.Left, value => value / 32768f);
        var playing = preview.Select(value => value / 32768f).ToArray();
        var noiseBefore = Rms(plain, 16000, 0.85, 1.35);
        foreach (var (audio, rate) in new[] { (review, 16000), (rendered, sound.SampleRate), (playing, mix.Format.SampleRate) })
        {
            context.Expect(Rms(audio, rate, 0.85, 1.35) < noiseBefore * 0.4, "Cleanup attenuates the background after the cut");
            context.Expect(Rms(audio, rate, 1.55, 1.70) < 0.001, "Cleanup does not leak into the silence");
            context.Expect(Math.Abs(Rms(audio, rate, 2.25, 2.55) - Rms(review, 16000, 2.25, 2.55)) < 0.006,
                "Voice level agrees in preview PCM, caption review and exported audio");
        }
        var plainVoice = Rms(plain, 16000, 2.25, 2.55);
        var cleanedVoice = Rms(review, 16000, 2.25, 2.55);
        context.Expect(cleanedVoice > Math.Max(0.045, plainVoice * 0.7),
            $"Cleanup preserves the voice immediately after a silence (RMS {plainVoice:F4} → {cleanedVoice:F4})");
        context.Expect(before.AsSpan().SequenceEqual(File.ReadAllBytes(input)), "Cleanup never writes the original recording");

        single = single with { Audio = project.Timeline!.Clips[0].Audio! };
        single = single with { Audio = single.Audio with { Silences = null } };
        foreach (var manifest in new[] { single, project })
        {
            await using var player = await new StudioPreviewFactory(new StudioPreviewOptions { ZeroVolume = true })
                .OpenAsync(manifest, new StudioEvents(), paths, timeout.Token);
            var failure = new TaskCompletionSource<StudioPreviewFailedEventArgs>();
            player.Failed += (_, e) => failure.TrySetResult(e);
            foreach (var start in new[] { 0.8, 2.15 })
            {
                player.Seek(start);
                player.Play();
                await Wait(() => player.Position >= start + 0.15 || failure.Task.IsCompleted, timeout.Token);
                if (failure.Task.IsCompleted)
                    throw new InvalidOperationException(failure.Task.Result.Message, failure.Task.Result.Exception);
                player.Pause();
            }
        }
    }

    private static async Task FinishedCaptions(CheckContext context)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var folder = context.Folder();
        var manifest = Path.Combine(AppContext.BaseDirectory, "TimelineFixture", "finished-captions.json");
        var fixture = StudioProjectJson.ReadProject(File.ReadAllText(manifest));
        var screen = Path.Combine(folder, "screen.mp4");
        var paths = new StudioProjectPaths(fixture.Id, folder, manifest, screen, null, "", "");
        Media.WriteClip(screen, ClipSpec.Screen(640, 480), 30, 1, 180, Tones.Synthesize(6, Media.AudioRate));
        using (var voice = new NAudio.Wave.WaveFileWriter(Path.Combine(folder, "narration-test.wav"), new NAudio.Wave.WaveFormat(48000, 16, 2)))
            voice.Write(new byte[5 * 48000 * 4]);
        var source = fixture.MediaSources![0];
        var project = fixture with
        {
            Sources = fixture.Sources with { Screen = fixture.Sources.Screen with { Height = 480 } },
            MediaSources = [source with { Sources = source.Sources with { Screen = source.Sources.Screen with { Height = 480 } } }],
            Canvas = new StudioCanvas { Padding = 0, Background = new StudioBackground { Style = StudioBackgroundStyle.None } },
        };
        var track = project.Timeline!.FinishedCaptions!;
        var output = Path.Combine(folder, "finished.mp4");
        var result = await new StudioExporter().ExportAsync(project, new StudioEvents(), paths, output,
            new StudioExportOptions(LongSideLimit: 640), cancellationToken: timeout.Token);
        context.Expect(result.FrameCount == 120 && result.HasAudio, "narration must stop with the four-second picture");
        var expected = new Dictionary<int, string?> { [45] = "Click Save", [60] = null, [78] = "Next", [87] = "Next", [112] = "Done" };
        var decoded = new Dictionary<int, Picture>();
        Media.ReadFrames(output, true, frame =>
        {
            if (expected.ContainsKey(frame.Index)) decoded.Add(frame.Index, frame.Picture);
            return true;
        });

        // Draw the expected words once on a caption-free frame. Compare both text regions, so
        // an original at the top, a faded second copy or a shifted cue at the bottom fails.
        var plain = project with
        {
            SchemaVersion = 3, Captions = new(),
            Timeline = project.Timeline with { FinishedCaptions = null, Clips = [.. project.Timeline.Clips.Select(clip => clip with { Captions = new() })] },
        };
        using var graphics = StudioGraphicsDevice.CreateWarp();
        using var target = graphics.CreateRenderTexture(640, 480);
        using var renderer = new StudioTimelineRenderer(plain, paths, graphics);
        using var lettering = new StudioSceneRenderer(graphics.Device);
        Picture Reference(int index, string? text)
        {
            lock (graphics.Gate)
            {
                renderer.Render((index + .5) / 30, target, 640, 480, StudioRenderQuality.Preview, timeout.Token);
                if (text is not null) lettering.DrawFinishedCaption(target, 640, 480, track, text);
                return Picture.FromBgra(graphics.ReadTexture(target), 640, 480);
            }
        }
        void Compare(Picture actual, Picture reference, string description)
        {
            var differences = 0;
            for (var y = 0; y < 480; y++)
            {
                if (y is > 90 and < 390) continue;
                for (var x = 170; x < 470; x++)
                    if (Math.Abs(actual.Luma(x, y) - reference.Luma(x, y)) > 30) differences++;
            }
            context.Expect(differences < 40, $"{description}: {differences} caption pixels differ from the expected words");
        }
        await using var preview = await StudioTimelinePreview.OpenAsync(project, paths,
            new StudioPreviewOptions { ForceMuted = true, SoftwareDevice = true }, timeout.Token);
        var surface = new Surface();
        preview.AttachSurface(surface);
        await Wait(() => surface.Count > 0, timeout.Token);
        foreach (var (index, text) in expected)
        {
            var before = surface.Count;
            preview.Seek(index / 30d);
            await Wait(() => surface.Count > before, timeout.Token);
            var reference = Reference(index, text);
            if (text is not null)
                context.Expect(Picture.MaxDifference(reference, Reference(index, null), 170, 390, 470, 480).Difference > 100,
                    $"reference text '{text}' is visible");
            Compare(surface.Picture!, reference, $"preview {index}");
            Compare(decoded[index], reference, $"decoded movie {index}");
        }
        var stale = StudioTimelineSound.Edit(project, "first", muted: true);
        var count = surface.Count;
        preview.UpdateProject(stale);
        await Wait(() => surface.Count > count, timeout.Token);
        Compare(surface.Picture!, Reference(112, null), "stale preview");
        preview.DetachSurface(surface);
        var omitted = Path.Combine(folder, "omitted.mp4");
        await new StudioExporter().ExportAsync(StudioFinishedCaptionTrack.OmitForMovie(stale), new StudioEvents(), paths, omitted,
            new StudioExportOptions(LongSideLimit: 640), cancellationToken: timeout.Token);
        var without = Reference(45, null);
        Media.ReadFrames(omitted, true, frame =>
        {
            if (frame.Index == 45) Compare(frame.Picture, without, "omitted movie");
            return frame.Index < 45;
        });
    }

    private static async Task NativeRecording(CheckContext context)
    {
        var folder = context.Folder();
        var store = new StudioProjectStore(folder);
        var paths = store.BeginRecording();
        var card = Path.Combine(AppContext.BaseDirectory, "TimelineFixture", "native.mp4");
        File.Copy(card, paths.ScreenPath);
        File.Copy(card, paths.CameraPath!);
        store.SaveEvents(paths.ProjectId, new StudioEvents());
        var recording = store.CompleteRecording(paths.ProjectId, new StudioProjectCreationRequest(
            "Native", new(64, 48, 1, 24), new(64, 48, 1, 0.125), StudioAnchor.BottomRight, new(), false, "test"));
        var editor = new StudioEditorModel(recording);
        editor.SetTrimEnd(0.75);
        store.Save(editor.Manifest);
        var reopened = new StudioProjectStore(folder).Load(recording.Id);
        context.Expect(reopened is { SchemaVersion: 4, Timeline.FinishedCaptions: null }, "a trackless native timeline survives editing");
        var output = Path.Combine(folder, "native-trimmed.mp4");
        var result = await new StudioExporter().ExportAsync(reopened, new StudioEvents(), paths, output,
            new StudioExportOptions(LongSideLimit: 640));
        context.Expect(result.FrameCount == 15, $"expected [0.125, 0.75) at 24 fps, got {result.FrameCount} frames");
        context.Expect(Media.ReadAudio(output) is { } audio && Tones.Rms(audio.Left) > 100, "the screen soundtrack survived export");
    }

    private static async Task NativeAndRotated(CheckContext context)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "TimelineFixture");
        var project = StudioProjectJson.ReadProject(File.ReadAllText(Path.Combine(folder, "project.json")));
        var paths = new StudioProjectPaths("render-test", folder, Path.Combine(folder, "project.json"), "", null, "", "");
        var output = Path.Combine(context.Folder(), "mac-cards.mp4");
        try { await new StudioExporter().ExportAsync(project, new StudioEvents(), paths, output); }
        catch (StudioExportException ex) { context.Note(ex.ToString()); throw; }
        var frames = new Dictionary<int, Picture>();
        Media.ReadFrames(output, true, frame => { frames[frame.Index] = frame.Picture; return true; });
        context.Expect(frames.Count == 30 && frames[0].Width == 96 && frames[0].Height == 64, "root 96x64 30fps canvas and one second duration");
        context.Expect(frames[0].Average(48, 32, 2).Luma < 8, "camera is absent before its source offset");
        context.Expect(frames[6].Average(48, 32, 2).Luma > 15, "native camera decodes after its source offset");
        var nativeFrames = new Dictionary<int, Picture>();
        Media.ReadFrames(Path.Combine(folder, "native.mp4"), true, frame => { nativeFrames[frame.Index] = frame.Picture; return true; });
        context.Expect(frames[12].Average(48, 32, 2).Distance(nativeFrames[17].Average(32, 24, 2)) < 15,
            "camera time follows the native cut, 2x speed, and .125s source offset");
        context.Expect(frames[23].Average(6, 12, 2).Luma < 8, "rotated portrait card fits with sidebars");
        context.Expect(frames[23].Average(48, 12, 2).Luma > 10, "portrait picture remains visible");
        var sourceFrames = new Dictionary<int, Picture>();
        using (var graphics = StudioGraphicsDevice.Create())
        using (var source = StudioVideoSource.Open(Path.Combine(folder, "flat.mp4"), "rotation fixture", graphics, null))
            context.Note($"MF card {source.Width}x{source.Height}, rotation {source.RotationDegrees}; sidebar={frames[23].Average(6, 12, 2)} center={frames[23].Average(48, 12, 2)}");
        Media.ReadFrames(Path.Combine(folder, "flat.mp4"), true, frame => { sourceFrames[frame.Index] = frame.Picture; return true; });
        // 270-degree clockwise rotation: top-left output is top-right encoded picture.
        var raw = sourceFrames[46];
        context.Expect(frames[23].Average(37, 8, 1).Distance(raw.Average(55, 5, 1)) < 20, $"rotated top-left marker {frames[23].Average(37, 8, 1)} equals source top-right {raw.Average(55, 5, 1)}");
        var audio = Media.ReadAudio(output)!;
        var silent = audio.Left.Skip((int)(.3 * audio.SampleRate)).Take((int)(.15 * audio.SampleRate)).Select(value => Math.Abs((int)value)).Average();
        context.Expect(silent < 60, $"speed-changed native range is silent, mean {silent:0.0}");

        var native = project.Timeline!.Clips[0] with
        {
            Scenes = [new StudioScene { Layout = StudioLayout.Screen }],
            Overlays = new StudioOverlays { Clicks = new StudioClickOverlay { Enabled = true, Color = "#FFFFFF", Size = 16, StrokeWidth = 3 } },
        };
        var clicks = project with { Timeline = project.Timeline with { Clips = [native, project.Timeline.Clips[1]] } };
        using (var graphics = StudioGraphicsDevice.Create())
        using (var target = graphics.CreateRenderTexture(96, 64))
        {
            byte[] before;
            byte[] after;
            lock (graphics.Gate)
            {
                using (var renderer = new StudioTimelineRenderer(clicks, paths, graphics))
                {
                    renderer.Render(.15, target, 96, 64, StudioRenderQuality.Export, CancellationToken.None);
                    before = graphics.ReadTexture(target);
                }
                var quiet = clicks with { Timeline = clicks.Timeline! with
                {
                    Clips = [native with { Overlays = new StudioOverlays { Clicks = new StudioClickOverlay { Enabled = false } } }, clicks.Timeline.Clips[1]],
                } };
                using var quietRenderer = new StudioTimelineRenderer(quiet, paths, graphics);
                quietRenderer.Render(.15, target, 96, 64, StudioRenderQuality.Export, CancellationToken.None);
                after = graphics.ReadTexture(target);
            }
            context.Expect(Picture.MaxDifference(Picture.FromBgra(before, 96, 64), Picture.FromBgra(after, 96, 64)).Difference > 100,
                "native registry events, not legacy root events, draw the source-local click");
        }
    }

    private static async Task Cancellation(CheckContext context)
    {
        var (project, paths, _, _) = Setup(context, StudioClipTransition.CrossDissolve);
        var output = Path.Combine(paths.ProjectDirectory, "cancel.mp4");
        File.WriteAllText(output, "keep");
        using var cancel = new CancellationTokenSource();
        var progress = new CancellingProgress(cancel);
        try
        {
            await new StudioExporter().ExportAsync(project, new StudioEvents(), paths, output,
                new StudioExportOptions(LongSideLimit: 640), progress, cancel.Token);
            context.Fail("export was not cancelled");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        context.Expect(File.ReadAllText(output) == "keep", "cancel leaves existing destination unchanged");
        context.Expect(Directory.GetFiles(paths.ProjectDirectory, "*" + StudioRenderingMath.TemporaryExtension).Length == 0, "cancel removes partial export");
        foreach (var name in new[] { "first.mp4", "second.mp4" })
        {
            using var file = new FileStream(Path.Combine(paths.ProjectDirectory, name), FileMode.Open, FileAccess.Read, FileShare.None);
            context.Expect(file.Length > 0, $"cancel releases {name}");
        }
    }

    private static async Task Wait(Func<bool> condition, CancellationToken token)
    {
        var start = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            token.ThrowIfCancellationRequested();
            if (start.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Timeline preview did not advance.");
            await Task.Delay(10, token);
        }
    }

    private sealed class CancellingProgress(CancellationTokenSource source) : IProgress<double>
    {
        public void Report(double value) { if (value > .05) source.Cancel(); }
    }

    private sealed class Surface : IStudioPreviewSurface
    {
        private ID3D11Texture2D? _target;
        private ID3D11DeviceContext? _context;
        private ID3D11Texture2D? _staging;
        private byte[]? _pixels;
        private int _count;
        public Picture? Picture => _pixels is { } pixels ? StudioRenderCheck.Picture.FromBgra(pixels, 640, 480) : null;
        public int Count => Volatile.Read(ref _count);
        public Action<Picture>? OnPresent { get; set; }
        public bool NeedsConfigure => _target is null;
        public event EventHandler? Invalidated { add { } remove { } }
        public void Configure(ID3D11Device device)
        {
            _context = device.ImmediateContext;
            var description = new Texture2DDescription
            {
                Width = 640, Height = 480, MipLevels = 1, ArraySize = 1,
                Format = Vortice.DXGI.Format.B8G8R8A8_UNorm,
                SampleDescription = new Vortice.DXGI.SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            };
            _target = device.CreateTexture2D(description);
            description.Usage = ResourceUsage.Staging;
            description.BindFlags = BindFlags.None;
            description.CPUAccessFlags = CpuAccessFlags.Read;
            _staging = device.CreateTexture2D(description);
        }
        public ID3D11Texture2D? AcquireTarget(out int pixelWidth, out int pixelHeight)
        {
            pixelWidth = 640; pixelHeight = 480;
            return _target?.QueryInterface<ID3D11Texture2D>();
        }
        public void Present()
        {
            _context!.CopyResource(_staging!, _target!);
            var mapped = _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            var pixels = new byte[640 * 480 * 4];
            try
            {
                for (var row = 0; row < 480; row++)
                    Marshal.Copy(mapped.DataPointer + checked((int)(row * mapped.RowPitch)), pixels, row * 640 * 4, 640 * 4);
            }
            finally { _context.Unmap(_staging!, 0); }
            Volatile.Write(ref _pixels, pixels);
            OnPresent?.Invoke(StudioRenderCheck.Picture.FromBgra(pixels, 640, 480));
            Interlocked.Increment(ref _count);
        }
        public void ReleaseDeviceResources()
        {
            _target?.Dispose(); _target = null;
            _staging?.Dispose(); _staging = null;
            _context?.Dispose(); _context = null;
        }
    }
}
