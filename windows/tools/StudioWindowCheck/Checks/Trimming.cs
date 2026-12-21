using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Controls.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Preview;
using TinyClips.Tools.StudioPreviewCheck.Media;
using TinyClips.Tools.StudioWindowCheck.Automation;
using TinyClips.Tools.StudioWindowCheck.Host;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

// 4. Trimming: the two handles of the trim bar, and trimming at the playhead.
internal sealed partial class WindowChecks
{
    private void TrimDrag()
    {
        CheckTrimDrag("Single recording", null);
        CheckTrimDrag("Two-clip timeline", TwoClips);
        CheckTrimPreviewFollows("Single recording", null);
        CheckTrimPreviewFollows("Timeline of one clip", StudioTimelineEditing.ToTimelineProject);
        CheckTrimPreviewFollows("Two-clip timeline", TwoClips);
    }

    private static StudioProject TwoClips(StudioProject project)
    {
        var root = StudioTimelineEditing.ToTimelineProject(project);
        var lane = root.Timeline!;
        return root with { Timeline = StudioTimelineEditing.Split(lane, lane.Clips[0].Id, 6)! };
    }

    private void CheckTrimDrag(string label, Func<StudioProject, StudioProject>? setup)
    {
        if (OpenReady(NewScreenProject(label, setup), label) is not { } editor) return;
        try
        {
            OnUi(() =>
            {
                var vm = editor.Window.ViewModel;
                var root = editor.Window.Content;
                root.UpdateLayout();
                CheckHandle("StudioTrimStart", vm.SetTrimStart, 0.04);
                CheckHandle("StudioTrimEnd", vm.SetTrimEnd, -0.04);

                void CheckHandle(string id, Action<double> move, double step)
                {
                    var thumb = Descendant<StudioTrimThumb>(root, id)!;
                    var head = Descendant<StudioTrimThumb>(root, "StudioPlayhead")!;
                    var before = thumb.Value;
                    var left = Canvas.GetLeft(thumb);
                    var live = true;
                    var full = 0;
                    var samples = new double[60];
                    void Count(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                    {
                        if (string.IsNullOrEmpty(e.PropertyName)) full++;
                    }
                    vm.BeginGesture();
                    vm.PropertyChanged += Count;
                    try
                    {
                        for (var i = 0; i < samples.Length; i++)
                        {
                            var value = before + (i + 1) * step;
                            var tick = Stopwatch.GetTimestamp();
                            move(value);
                            root.UpdateLayout();
                            samples[i] = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                            live &= Same(thumb.Value, value) && Same(head.Value, value);
                        }
                        live &= (Canvas.GetLeft(thumb) - left) * step > 0;
                    }
                    finally
                    {
                        vm.PropertyChanged -= Count;
                        vm.EndGesture();
                    }
                    Array.Sort(samples);
                    var committed = Same(thumb.Value, before + samples.Length * step);
                    vm.Undo();
                    root.UpdateLayout();
                    _report.Check($"{id} moves live without refreshing the editor and undoes in one step",
                        live && full == 0 && committed && Same(thumb.Value, before),
                        $"{label}; live: {live}; {full} full refreshes in 60 updates; median {samples[30]:F2} ms, p95 {samples[56]:F2} ms");
                    _report.Check($"{id} stays within a 60 Hz UI frame budget", samples[56] < 1000.0 / 60,
                        $"{label}; p95 {samples[56]:F2} ms (UI update and layout, not GPU rendering)");
                }
            });
        }
        finally
        {
            CloseQuietly(editor);
        }
    }

    // The picture has to follow a trim handle while it is dragged, not catch up when it is let go.
    // The drag is paced from this thread, one pointer sample every 16 ms, as a hand moves it, and
    // what the preview has drawn is read after each sample.
    private void CheckTrimPreviewFollows(string label, Func<StudioProject, StudioProject>? setup)
    {
        if (OpenReady(NewScreenProject($"{label} follows", setup), $"{label} follows the handles") is not { } editor) return;
        try
        {
            const int Steps = 40;
            const double FrameRate = 30;
            var vm = OnUi(() => editor.Window.ViewModel);
            var (timeline, engine) = OnUi(() => vm.Preview switch
            {
                StudioTimelinePreview own => ((StudioTimelinePreview?)own, (StudioPreviewEngine?)null),
                StudioPreviewEngine frames => (null, frames),
                WatchedPreview watched => (watched.Inner as StudioTimelinePreview, watched.Inner as StudioPreviewEngine),
                _ => (null, null),
            });
            if (timeline is null && engine is null)
            {
                _report.Check($"{label}: the preview follows the trim handles", false, "the editor has neither kind of preview");
                return;
            }

            var clipId = OnUi(() => vm.SelectedClipId);
            (long Drawn, double Shown) Read()
            {
                if (timeline is not null)
                {
                    return (timeline.DraftFramesDrawn, timeline.LastDraftDrawn is { } drawn && drawn.ClipId == clipId ? drawn.SourceTime : double.NaN);
                }

                var diagnostics = engine!.GetDiagnostics();
                return (diagnostics.FramesDrawn, diagnostics.ShownTimelineFrame / FrameRate);
            }

            var start = OnUi(() => vm.TrimStart);
            var end = OnUi(() => vm.TrimEnd);
            Drag("start, inward", true, start, start + 3);
            Drag("start, outward", true, start + 3, start + 1);
            Drag("end, inward", false, end, end - 3);
            Drag("end, outward", false, end - 3, end - 1);

            void Drag(string name, bool isStart, double from, double to)
            {
                var id = isStart ? "StudioTrimStart" : "StudioTrimEnd";
                var edge = () => OnUi(() => isStart ? vm.TrimStart : vm.TrimEnd);
                // The Undo and Redo of the drag before it draw a picture of their own, late; wait for it so it is not counted as this drag's.
                var quiet = Stopwatch.StartNew();
                var settledAt = Read().Drawn;
                while (quiet.ElapsedMilliseconds < 300)
                {
                    Thread.Sleep(25);
                    if (Read().Drawn != settledAt)
                    {
                        settledAt = Read().Drawn;
                        quiet.Restart();
                    }
                }
                var begin = Read();
                var full = 0;
                void Count(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (string.IsNullOrEmpty(e.PropertyName)) Interlocked.Increment(ref full);
                }
                OnUi(() =>
                {
                    vm.BeginGesture();
                    vm.PropertyChanged += Count;
                });
                var lags = new List<double>(Steps);
                var firstPicture = -1.0;
                var pace = Stopwatch.StartNew();
                for (var i = 0; i < Steps; i++)
                {
                    var value = from + (to - from) * (i + 1) / Steps;
                    OnUi(() =>
                    {
                        if (isStart) vm.SetTrimStart(value);
                        else vm.SetTrimEnd(value);
                    });
                    var wait = TimeSpan.FromMilliseconds(16 * (i + 1)) - pace.Elapsed;
                    if (wait > TimeSpan.Zero) Thread.Sleep(wait);
                    var read = Read();
                    // Before the first picture the preview still shows where the playhead was, which says nothing of the lag.
                    if (firstPicture < 0 && read.Drawn > begin.Drawn) firstPicture = pace.Elapsed.TotalMilliseconds;
                    if (firstPicture >= 0)
                    {
                        lags.Add(double.IsNaN(read.Shown) ? 9999 : Math.Abs(value - read.Shown) / (Math.Abs(to - from) / (Steps * 0.016)) * 1000);
                    }
                }

                var drawn = Read().Drawn - begin.Drawn;
                var settled = Stopwatch.StartNew();
                var final = Until(Read, read => Math.Abs(read.Shown - to) <= 0.1, 1.5, 5);
                var settleMs = settled.Elapsed.TotalMilliseconds;
                OnUi(() =>
                {
                    vm.PropertyChanged -= Count;
                    vm.EndGesture();
                });
                lags.Sort();
                var p95 = lags.Count == 0 ? 9999 : lags[(int)(lags.Count * 0.95)];
                // The timeline preview draws a frame in a few milliseconds; the older frame server waits for a MediaPlayer seek of 40 to 150 ms or more, so its bounds are wider.
                var (minPictures, maxFirst, maxLag) = timeline is null ? (3, 500.0, 400.0) : (8, 150.0, 250.0);
                _report.Check($"{id} drag, {name}: the picture follows the handle while it moves",
                    drawn >= minPictures && firstPicture is >= 0 && firstPicture <= maxFirst && Math.Abs(final.Shown - to) <= 0.1 && p95 <= maxLag,
                    $"{label}; {drawn} pictures drawn during {Steps} samples, the first after {firstPicture:F0} ms; lags the handle by {p95:F0} ms (p95); reaches it {settleMs:F0} ms after the last sample; shows {final.Shown:F2} s for a handle at {to:F2} s");

                // One ordinary edit now owns the result: the playhead is on the edge and the picture is the frame there.
                var playhead = OnUi(() => vm.Playhead);
                var expected = timeline is null ? to : OnUi(() => vm.ProjectPlayhead);
                var position = Until(() => OnUi(() => vm.Preview!.Position), at => Math.Abs(at - expected) <= 2 / FrameRate, 2);
                var exact = Math.Abs(playhead - to) <= 1 / FrameRate && Math.Abs(position - expected) <= 2 / FrameRate && Same(edge(), to, 1e-6);
                OnUi(vm.Undo);
                var undone = Same(edge(), from, 1e-6);
                OnUi(vm.Redo);
                var redone = Same(edge(), to, 1e-6);
                _report.Check($"{id} drag, {name}: the release lands on the exact frame as one undo step",
                    full == 0 && exact && undone && redone,
                    $"{label}; {full} full refreshes; playhead {playhead:F3} s, preview at {position:F3} s (expected {expected:F3} s); handle at {edge():F3} s; undo restores {undone}, redo {redone}");
            }
        }
        finally
        {
            CloseQuietly(editor);
        }
    }

    private void Trimming()
    {
        Timeline.Mark("4: trimming");
        if (OpenReady(NewCameraProject("Trimming"), "trimming") is not { } editor)
        {
            return;
        }

        double duration = TestMedia.Screen.Seconds;
        var frame = 1.0 / Fps;
        var step = Math.Max(frame, Math.Min(1, duration / 100));
        var trimStart = CameraOffset;
        var trimEnd = duration;
        string TimeFor(double playhead) => StudioEditorText.GetTimeText(playhead - trimStart, trimEnd - trimStart);
        double Start() => SliderValue(editor, "StudioTrimStart");
        double End() => SliderValue(editor, "StudioTrimEnd");
        bool Is(double value, double wanted) => Math.Abs(value - wanted) < 1e-6;
        LookFor(editor, s => s.Shown == Both(editor, FrameOf(trimStart)), 5);

        // What the bar tells a screen reader before anything is moved.
        var bar = Find(editor, "StudioTrimBar");
        var startThumb = Find(editor, "StudioTrimStart");
        var endThumb = Find(editor, "StudioTrimEnd");
        var headThumb = Find(editor, "StudioPlayhead");
        string Told(UiaElement? thumb) => thumb?.Range is { } r
            ? $"{thumb.ControlTypeName} \"{thumb.Name}\" {F(r.Value)} in {F(r.Minimum)} to {F(r.Maximum)}, step {F(r.SmallChange, "0.####")}, \"{thumb.ValueText}\""
            : "missing";
        bool Tells(UiaElement? thumb, string name, double value, double small, string text) =>
            thumb is { ControlType: ControlTypeNames.Slider, Range: { } r } && thumb.Name == name && Is(r.Value, value) && Is(r.Minimum, 0) && Is(r.Maximum, duration) && Is(r.SmallChange, small) && !r.IsReadOnly && thumb.ValueText == text;
        _report.Check(
            "the trim bar is a group of three sliders, Start, End and Playhead, each with its time in seconds, the length of the recording as its range, and its step",
            bar is { ControlType: ControlTypeNames.Group, Name: "Trim bar" }
                && Tells(startThumb, "Start", trimStart, step, "0.2 seconds")
                && Tells(endThumb, "End", duration, step, "12.0 seconds")
                && Tells(headThumb, "Playhead", trimStart, frame, "0:00.0 of 0:11.8"),
            $"{bar}: {Told(startThumb)}; {Told(endThumb)}; {Told(headThumb)}");

        // Start, to a time on a frame boundary.
        Timeline.Mark("4: the Start handle");
        var startSet = SetSlider(editor, "StudioTrimStart", 2.0);
        trimStart = Start();
        Expect(editor, p => p with { Edits = p.Edits with { TrimStart = trimStart } });
        var atStart = LookFor(editor, s => s.Shown == Both(editor, 60), 3);
        _report.Check(
            "Start set to 2.0 s: the handle reports it, the playhead goes there, the picture shows the frame the video now starts on, and the time reads the new length",
            startSet && Is(trimStart, 2.0) && Find(editor, "StudioTrimStart")?.ValueText == "2.0 seconds" && Is(Playhead(editor), 2.0) && atStart?.Shown == Both(editor, 60) && TimeText(editor) == "0:00.0 / 0:10.0",
            $"Start {F(trimStart)} s \"{Find(editor, "StudioTrimStart")?.ValueText}\"; playhead {F(Playhead(editor))} s; {atStart?.Shown} (expected {Both(editor, 60)}); time \"{TimeText(editor)}\"");

        // End, to the middle of a frame. Such a time is kept to a millisecond.
        Timeline.Mark("4: the End handle");
        var endSet = SetSlider(editor, "StudioTrimEnd", MiddleOf(105));
        trimEnd = End();
        Expect(editor, p => p with { Edits = p.Edits with { TrimEnd = Math.Round(trimEnd, 3) } });
        var atEnd = LookFor(editor, s => s.Shown == Both(editor, 105), 3);
        _report.Check(
            "End set to the middle of frame 105: the handle reports that time to a millisecond, the playhead goes there, the picture shows that frame, and the time reads the new length",
            endSet && Is(trimEnd, 3.517) && Find(editor, "StudioTrimEnd")?.ValueText == "3.5 seconds" && Is(Playhead(editor), 3.517) && atEnd?.Shown == Both(editor, 105) && TimeText(editor) == TimeFor(trimEnd) && TimeText(editor) == "0:01.5 / 0:01.5",
            $"End {F(trimEnd, "0.######")} s \"{Find(editor, "StudioTrimEnd")?.ValueText}\"; playhead {F(Playhead(editor), "0.######")} s; {atEnd?.Shown} (expected {Both(editor, 105)}); time \"{TimeText(editor)}\"");

        // One step, the way a screen reader takes it: the value it read plus the step it read.
        var stepSet = SetSlider(editor, "StudioTrimEnd", trimEnd + (Find(editor, "StudioTrimEnd")?.Range?.SmallChange ?? 0));
        var stepped = End();
        _report.Check(
            "End raised by one step, as a screen reader raises it: exactly one step on",
            stepSet && Is(stepped, 3.637) && Math.Abs(OnUi(() => editor.Window.ViewModel.TrimEnd) - (3.517 + step)) < 1e-12,
            $"End {F(stepped, "0.######")} s; the editor holds {F(OnUi(() => editor.Window.ViewModel.TrimEnd), "0.#########")} s, and one step is {F(step)} s");
        trimEnd = OnUi(() => editor.Window.ViewModel.TrimEnd);
        Expect(editor, p => p with { Edits = p.Edits with { TrimEnd = trimEnd } });

        // Start cannot pass End: it stops a tenth of a second before it.
        var pastSet = SetSlider(editor, "StudioTrimStart", 11.0);
        var stopped = Start();
        _report.Check(
            "Start asked to go past End stops a tenth of a second before it, and End stays",
            pastSet && Is(stopped, trimEnd - 0.1) && Is(End(), trimEnd),
            $"Start {F(stopped, "0.######")} s, End {F(End(), "0.######")} s");

        // Undo and Redo, by the buttons: three steps back, and forward again.
        Timeline.Mark("4: undo and redo of the trim");
        Invoke(editor, "StudioUndoButton");
        var undo1 = (Until(Start, value => Is(value, 2.0), 2), End());
        Invoke(editor, "StudioUndoButton");
        var undo2 = (Start(), Until(End, value => Is(value, 3.517), 2));
        Invoke(editor, "StudioUndoButton");
        var undo3 = (Start(), Until(End, value => Is(value, duration), 2));
        var lengthAfterUndo = TimeText(editor);
        Invoke(editor, "StudioRedoButton");
        Invoke(editor, "StudioRedoButton");
        var redo = (Start(), Until(End, value => Is(value, 3.637), 2));
        _report.Check(
            "Undo takes the trims back one at a time, the time reads the length again, and Redo brings them back",
            Is(undo1.Item1, 2.0) && Is(undo1.Item2, 3.637) && Is(undo2.Item1, 2.0) && Is(undo2.Item2, 3.517) && Is(undo3.Item1, 2.0) && Is(undo3.Item2, duration)
                && lengthAfterUndo.EndsWith("/ 0:10.0", StringComparison.Ordinal) && Is(redo.Item1, 2.0) && Is(redo.Item2, 3.637),
            $"Start and End after each Undo: {F(undo1.Item1)} and {F(undo1.Item2)}, {F(undo2.Item1)} and {F(undo2.Item2)}, {F(undo3.Item1)} and {F(undo3.Item2)} (time \"{lengthAfterUndo}\"); after two Redo: {F(redo.Item1)} and {F(redo.Item2)}");
        trimStart = 2.0;

        TrimAtPlayhead(editor, ref trimStart, ref trimEnd);
        ThumbsAreWhereTheTimesAre(editor, duration);

        // What was saved, once the editor has saved by itself.
        var wanted = Describe(editor.Expected);
        var saved = Until(() => Describe(_services.Store.Load(editor.Id)), text => text == wanted, 3, 100);
        _report.Check(
            "the editor saves the trim by itself: the project file holds the start and the end the handles report",
            saved == wanted,
            saved == wanted ? saved[..saved.IndexOf(';')] : $"saved: {saved[..saved.IndexOf(';')]} | expected: {wanted[..wanted.IndexOf(';')]}");
        CloseQuietly(editor);
    }

    /// <summary>Start here and End here, by the buttons and by what the keys I and O run. The playhead stays where it is.</summary>
    private void TrimAtPlayhead(Editor editor, ref double trimStart, ref double trimEnd)
    {
        Timeline.Mark("4: trimming at the playhead");
        var wrong = new List<string>();
        (string What, int Frame, bool IsStart, Func<bool> Do)[] trims =
        [
            ("the Start here button", 75, true, () => Invoke(editor, "StudioStartHereButton")),
            ("the End here button", 95, false, () => Invoke(editor, "StudioEndHereButton")),
            ("what the I key runs", 80, true, () => Key(editor, StudioShortcutKey.I) == StudioShortcutAction.SetTrimStartAtPlayhead),
            ("what the O key runs", 90, false, () => Key(editor, StudioShortcutKey.O) == StudioShortcutAction.SetTrimEndAtPlayhead),
        ];
        foreach (var (what, frame, isStart, act) in trims)
        {
            SetSlider(editor, "StudioPlayhead", MiddleOf(frame));
            var playhead = Until(() => Playhead(editor), value => FrameOf(value) == frame, 2);
            var done = act();
            var handle = isStart ? "StudioTrimStart" : "StudioTrimEnd";
            var value = Until(() => SliderValue(editor, handle), v => Math.Abs(v - playhead) < 1e-6, 2);
            if (isStart)
            {
                trimStart = value;
            }
            else
            {
                trimEnd = value;
            }

            var (start, end) = (trimStart, trimEnd);
            Expect(editor, p => p with { Edits = p.Edits with { TrimStart = start, TrimEnd = end } });
            var sight = LookFor(editor, s => s.Shown == Both(editor, frame), 3);
            var time = TimeText(editor);
            var expected = StudioEditorText.GetTimeText(playhead - start, end - start);
            if (!done || Math.Abs(value - playhead) >= 1e-6 || Math.Abs(Playhead(editor) - playhead) >= 1e-6 || sight?.Shown != Both(editor, frame) || time != expected)
            {
                wrong.Add($"{what} with the playhead at {F(playhead)} s: done {done}, the handle is at {F(value)} s, the playhead at {F(Playhead(editor))} s, the picture shows {sight?.Shown}, the time reads \"{time}\" (expected \"{expected}\")");
            }
        }

        _report.Check(
            "Start here and End here, by the buttons and by what the keys I and O run, put the handle on the playhead: the playhead and the picture stay, and the time reads the new start and length",
            wrong.Count == 0,
            wrong.Count == 0 ? $"the video now runs from {F(trimStart)} s to {F(trimEnd)} s" : string.Join("; ", wrong));
    }

    /// <summary>The handles and the playhead are drawn where their times are along the bar, and the part between the handles is tinted.</summary>
    private void ThumbsAreWhereTheTimesAre(Editor editor, double duration)
    {
        Timeline.Mark("4: where the handles are drawn");
        if (Find(editor, "StudioTrimBar") is not { } bar || Find(editor, "StudioTrimStart") is not { } start || Find(editor, "StudioTrimEnd") is not { } end || Find(editor, "StudioPlayhead") is not { } head
            || Look(editor) is not { } sight)
        {
            _report.Check("the handles are drawn where their times are", false, "the trim bar was not found");
            return;
        }

        // A handle is 12 effective pixels wide, and the times run over the bar less both handles.
        var handle = 12 * editor.Scale;
        var usable = bar.Bounds.Width - (2 * handle);
        double At(double time) => bar.Bounds.X + (time / duration * usable);
        var startApart = Math.Abs(start.Bounds.X - At(start.Range?.Value ?? 0));
        var endApart = Math.Abs(end.Bounds.X - (At(end.Range?.Value ?? 0) + handle));
        var headApart = Math.Abs(head.Bounds.X + (head.Bounds.Width / 2.0) - (At(head.Range?.Value ?? 0) + handle));

        // In the screenshot: the middle of the bar's height, inside each handle, between them, and outside them.
        var y = bar.Bounds.Y + (bar.Bounds.Height / 2.0) - sight.Shot.ScreenY;
        Rgb Pixel(double screenX) => sight.Shot.Color(screenX - sight.Shot.ScreenX, y - (bar.Bounds.Height / 4.0), 0);
        var startColor = Pixel(start.Bounds.X + (handle / 2) + (handle / 4));
        var endColor = Pixel(end.Bounds.X + (handle / 2) + (handle / 4));
        var kept = Pixel((start.Bounds.X + handle + end.Bounds.X) / 2);
        var before = Pixel(start.Bounds.X - (4 * handle));
        var after = Pixel(end.Bounds.X + (5 * handle));
        _report.Check(
            "the Start and End handles and the playhead are drawn where their times are along the bar; the handles have one colour, and the part between them is tinted where the rest of the bar is not",
            startApart <= 2 && endApart <= 2 && headApart <= 2 && Near(startColor, endColor, 6) && startColor.Distance(before) > 30 && kept.Distance(before) > 12 && Near(before, after, 6),
            $"Start {F(startApart, "0.#")} px, End {F(endApart, "0.#")} px and the playhead {F(headApart, "0.#")} px from where their times are; handles {startColor} and {endColor}, between them {kept}, before Start {before}, after End {after}");
    }
}
