using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

/// <summary>
/// A lane draws where a dragged zoom, cut, speed change, scene line or narration would go without
/// editing the project, and commits it once on release. The draft and the commit share one rule,
/// so what is let go is exactly what was drawn.
/// </summary>
public sealed class StudioLaneDraftTimingTests
{
    private static readonly StudioLaneBlockPart[] Parts = [StudioLaneBlockPart.Start, StudioLaneBlockPart.End, StudioLaneBlockPart.Body];

    // Past both ends of the recording, into the neighbors, and in between.
    private static readonly double[] Times = [-2, 0, 0.7, 2.95, 3.1, 4.4, 5.5, 7.3, 9.9, 11.1, 30];

    [Fact]
    public void AZoomDraft_EditsNothing_AndIsExactlyWhereTheReleaseCommitsIt()
    {
        foreach (var part in Parts)
        {
            foreach (var time in Times)
            {
                var model = new StudioEditorModel(Project() with { Zooms = [Zoom(1, 3.1), Zoom(4, 6.3), Zoom(8, 9)] });
                var before = model.Project;

                var draft = model.ZoomTiming(1, part, time);

                Assert.Same(before, model.Project);
                Assert.NotNull(draft);
                Commit(model, part, time, model.SetZoomStart, model.SetZoomEnd, model.MoveZoom);
                Assert.Equal(draft, (model.Project.Zooms[1].Start, model.Project.Zooms[1].End));
            }
        }
    }

    [Fact]
    public void ACutDraft_EditsNothing_AndIsExactlyWhereTheReleaseCommitsIt()
    {
        foreach (var part in Parts)
        {
            foreach (var time in Times)
            {
                var model = new StudioEditorModel(Project() with { Edits = new StudioEdits { Cuts = [Range(1, 2), Range(4, 5.3), Range(8, 9)] } });
                var before = model.Project;

                var draft = model.CutTiming(1, part, time);

                Assert.Same(before, model.Project);
                Assert.NotNull(draft);
                Commit(model, part, time, model.SetCutStart, model.SetCutEnd, model.MoveCut);
                Assert.Equal(draft, (model.Project.Edits.Cuts[1].Start, model.Project.Edits.Cuts[1].End));
            }
        }
    }

    [Fact]
    public void ASpeedDraft_EditsNothing_AndIsExactlyWhereTheReleaseCommitsIt()
    {
        foreach (var part in Parts)
        {
            foreach (var time in Times)
            {
                var model = new StudioEditorModel(Project() with
                {
                    Edits = new StudioEdits { Speed = [Speed(1, 2), Speed(4, 5.3), Speed(8, 9)] },
                });
                var before = model.Project;

                var draft = model.SpeedTiming(1, part, time);

                Assert.Same(before, model.Project);
                Assert.NotNull(draft);
                Commit(model, part, time, model.SetSpeedStart, model.SetSpeedEnd, model.MoveSpeed);
                Assert.Equal(draft, (model.Project.Edits.Speed[1].Start, model.Project.Edits.Speed[1].End));
            }
        }
    }

    [Fact]
    public void ACutThatWouldLeaveTooLittleVideo_HasNoDraft_SoTheLastOneStays()
    {
        var model = new StudioEditorModel(Project(duration: 1) with { Edits = new StudioEdits { Cuts = [Range(0, 0.5)] } });

        Assert.Null(model.CutTiming(0, StudioLaneBlockPart.End, 0.95));
        Assert.False(model.SetCutEnd(0, 0.95).Changed);
        Assert.Equal((0, 0.85), model.CutTiming(0, StudioLaneBlockPart.End, 0.85));
        Assert.Null(model.CutTiming(1, StudioLaneBlockPart.End, 0.85));
        Assert.Null(model.CutTiming(0, StudioLaneBlockPart.End, double.NaN));
    }

    [Fact]
    public void ASceneLineDraft_StaysBetweenItsNeighbors_AndIsWhereTheReleaseCommitsIt()
    {
        foreach (var time in Times)
        {
            var model = new StudioEditorModel(Project() with { Scenes = [Scene(0), Scene(4), Scene(8.5)] });
            var before = model.Project;

            var start = model.SceneStartTiming(1, time);

            Assert.Same(before, model.Project);
            Assert.NotNull(start);
            Assert.InRange(start.Value, 0.3, 8.2);
            model.SetSceneStart(1, time);
            Assert.Equal(start, model.Project.Scenes[1].Start);
        }

        var scenes = new StudioEditorModel(Project() with { Scenes = [Scene(0), Scene(4)] });
        Assert.Null(scenes.SceneStartTiming(0, 2));
        Assert.Null(scenes.SceneStartTiming(2, 2));
        Assert.Null(scenes.SceneStartTiming(1, double.PositiveInfinity));
    }

    [Fact]
    public void ANarrationDraft_TrimsAndMovesWithinItsRecordingAndTheVideo()
    {
        // Two seconds into the video, playing 0.5 to 3 of a five-second recording.
        var clip = new StudioAudioClip { Id = "n", SourceId = "s", ProjectStart = 2, SourceStart = 0.5, SourceEnd = 3 };

        var start = StudioTimelineSound.NarrationTiming(clip, StudioLaneBlockPart.Start, 3, 10, 5);
        Assert.Equal((3, 1.5, 3, 4.5), (start.ProjectStart, start.SourceStart, start.SourceEnd, start.ProjectEnd));
        var uncovered = StudioTimelineSound.NarrationTiming(clip, StudioLaneBlockPart.Start, 0, 10, 5);
        Assert.Equal((1.5, 0, 4.5), (uncovered.ProjectStart, uncovered.SourceStart, uncovered.ProjectEnd));

        Assert.Equal(5, StudioTimelineSound.NarrationTiming(clip, StudioLaneBlockPart.End, 20, 10, 5).SourceEnd);
        Assert.Equal(0.51, StudioTimelineSound.NarrationTiming(clip, StudioLaneBlockPart.End, 0, 10, 5).SourceEnd, 9);

        var moved = StudioTimelineSound.NarrationTiming(clip, StudioLaneBlockPart.Body, 30, 10, 5);
        Assert.Equal(9.99, moved.ProjectStart, 9);
        Assert.Equal((0.5, 3), (moved.SourceStart, moved.SourceEnd));
        Assert.Equal(0, StudioTimelineSound.NarrationTiming(clip, StudioLaneBlockPart.Body, -1, 10, 5).ProjectStart);
    }

    private static void Commit<T>(
        StudioEditorModel model,
        StudioLaneBlockPart part,
        double time,
        Func<int, double, T> start,
        Func<int, double, T> end,
        Func<int, double, T> move) =>
        _ = part switch
        {
            StudioLaneBlockPart.Start => start(1, time),
            StudioLaneBlockPart.End => end(1, time),
            _ => move(1, time),
        };

    private static StudioZoom Zoom(double start, double end) => new() { Start = start, End = end };

    private static StudioTimeRange Range(double start, double end) => new() { Start = start, End = end };

    private static StudioSpeedRange Speed(double start, double end) => new() { Start = start, End = end, Rate = 2 };

    private static StudioScene Scene(double start) => new() { Start = start, Layout = StudioLayout.Screen };

    private static StudioProject Project(double duration = 11.1) => new()
    {
        Id = "3f0013cf-ba10-4453-af91-792b7882dae6",
        Sources = new StudioSources
        {
            Screen = new StudioScreenSource { Width = 1920, Height = 1080, FrameRate = 30, Duration = duration },
        },
        Scenes = [Scene(0)],
    };
}
