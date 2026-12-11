using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.Controls.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Tools.StudioWindowCheck.Automation;
using TinyClips.Tools.StudioWindowCheck.Host;
using Windows.System;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

// 3, continued. The Volume slider of the Audio panel. The recordings of this tool have no
// sound, and its previews are opened with every player muted and at volume zero whatever the
// project says (ToolServices), which the second check here reads back from the players. So
// what is checked is everything but the sound: the slider as a screen reader is given it,
// audio.volume in the project file, that the preview's engine was told, Undo and Redo, and Mute.
internal sealed partial class WindowChecks
{
    private const string VolumeSliderId = "StudioVolumeSlider";

    private void NarrationLanes()
    {
        var source = new StudioNarrationSource { Id = "voice", File = "narration-check.wav", Duration = 4 };
        var folder = NewCameraProject("Studio audio", project =>
        {
            var basis = StudioTimelineEditing.ToTimelineProject(WithScenesZoomsAndCuts(project));
            var updated = StudioTimelineSound.Add(basis, source, "First take", 1);
            var voice = updated.Timeline!.AudioClips![0];
            return updated with { Timeline = updated.Timeline with
            {
                AudioClips = [voice, voice with { Name = "Second take", Id = "second", ProjectStart = 3 }],
            } };
        });
        using (var file = new NAudio.Wave.WaveFileWriter(Path.Combine(folder.Paths.ProjectDirectory, source.File), new NAudio.Wave.WaveFormat(48000, 16, 2)))
        {
            for (var i = 0; i < 48000 * 4; i++)
            {
                var value = (float)(0.35 * Math.Sin(i * 0.05) * Math.Sin(i * 0.0003));
                file.WriteSample(value);
                file.WriteSample(value);
            }
        }
        if (OpenReady(folder, "narration") is not { } editor) return;
        try
        {
            var model = editor.Window.ViewModel;
            var peaks = Until(() => OnUi(() => model.NarrationPeaks.ContainsKey(source.Id)), found => found, 5);
            OnUi(() => { model.Scrub(6); model.AddSilence(); });
            var viewport = OnUi(() => Descendant<ScrollViewer>(editor.Window.Content, "StudioLaneViewport")!);
            var bottom = Until(() => OnUi(() => viewport.VerticalOffset > 0 && viewport.VerticalOffset >= viewport.ScrollableHeight - 2), shown => shown, 2);
            _report.Check("the new silence is revealed in the shared three-row lane viewport", bottom && OnUi(() =>
                Math.Abs(viewport.ViewportHeight - 3 * StudioTimelineLayout.RowHeight) <= 1 && viewport.ScrollableHeight > 0),
                OnUi(() => $"viewport {viewport.ViewportHeight:0.0}, offset {viewport.VerticalOffset:0.0} of {viewport.ScrollableHeight:0.0}"));
            OnUi(() =>
            {
                var end = (NumberBox)((StudioInspector)InspectorOf(editor.Window)!).FindName("SilenceOut");
                end.Value = 7.246;
                _report.Check("the inspector uses tenths of a second for silence edits",
                    model.Silences[0].End == 7.2 && Same(end.Value, 7.2) && Same(end.SmallChange, 0.1),
                    $"text {end.Text}, stored {model.Silences[0].End:R}, field {end.Value:R}, step {end.SmallChange:R}");
                model.Undo();
            });
            var silence = LaneItems(editor, "StudioSilenceLane").SingleOrDefault();
            _report.Check("a source silence is named and selectable through UI Automation", silence?.Select() == true);
            var voice = LaneItems(editor, "StudioNarrationLane_1").SingleOrDefault();
            _report.Check("overlapping narration has its own selectable waveform row", peaks && voice?.Select() == true);
            var top = Until(() => OnUi(() => viewport.VerticalOffset <= StudioTimelineLayout.RowHeight + 1), shown => shown, 2);
            _report.Check("selecting narration scrolls back up and leaves the project playhead and trim bar visible",
                top && Find(editor, "StudioProjectPlayheadSlider") is { IsOffscreen: false } && Find(editor, "StudioTrimBar") is { IsOffscreen: false });
            var toggle = Find(editor, "StudioMuteNarration");
            var muted = toggle?.Toggle() == true && Until(() => OnUi(() => model.SelectedNarration?.Muted == true && !model.IsMuted), value => value, 2);
            _report.Check("muting narration does not mute the clip", muted);
            OnUi(() =>
            {
                var lane = Descendant<StudioSoundLane>(editor.Window.Content, "StudioNarrationLane_1")!;
                var x = StudioTimelineMetrics.GetX(4, model.ProjectDuration, lane.ActualWidth);
                lane.PressAt(x);
                lane.DragTo(StudioTimelineMetrics.GetX(5, model.ProjectDuration, lane.ActualWidth));
                lane.DragTo(StudioTimelineMetrics.GetX(7, model.ProjectDuration, lane.ActualWidth));
                lane.EndPress();
                _report.Check("dragging a narration past its neighbor frees the extra row", model.NarrationRows.Count == 1 && model.SelectedNarration!.ProjectStart > 5);
                model.Undo();
                _report.Check("the whole drag undoes once and the overlap comes back", model.NarrationRows.Count == 2 && model.SelectedNarration?.ProjectStart == 3);
            });
            OnUi(() => CheckClipLayout(editor));
            CheckTimelineScrub(editor);
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                OnUi(() => ((FrameworkElement)editor.Window.Content).RequestedTheme = theme);
                Resize(editor, SmallestWindowWidth, SmallestWindowHeight);
                var shot = editor.Camera.Take();
                shot?.Save(Path.Combine(_output, $"studio-narration-{theme}.png"));
                _report.Check($"the audio lanes and preview fit the smallest {theme} window",
                    shot != null && Find(editor, "StudioPreview")?.Bounds.Height >= 180 * editor.Scale
                    && Find(editor, "StudioNarrationLane_1")?.Bounds.Height > 0);
            }
            foreach (var id in new[] { "StudioNarrationLane_1", "StudioSilenceLane" })
            {
                var cleared = OnUi(() =>
                {
                    var lane = LaneOf(editor, id)!;
                    lane.Select(0);
                    var selected = lane.SelectedBlock;
                    lane.PressAt(0);
                    lane.EndPress();
                    return selected is { IsSelected: false } && !model.HasSelectedSound && model.InspectorPanel == StudioInspectorPanel.Audio;
                });
                _report.Check($"clicking empty space on {id} clears the selection and leaves Delete inactive",
                    cleared && Key(editor, StudioShortcutKey.Delete) == StudioShortcutAction.None);
            }
            OnUi(() =>
            {
                model.Scrub(2);
                model.AddArrowAtPlayhead();
                CheckLaneDrag(editor, "StudioSilenceLane", () => model.Silences[0].End);
                CheckLaneDrag(editor, AnnotationLane, () => model.Annotations[0].End);
                var lane = LaneOf(editor, AnnotationLane)!;
                lane.Select(0);
                var annotation = model.Annotations[0];
                model.Scrub((annotation.Start + annotation.End) / 2);
                var slider = Descendant<Slider>(editor.Window.Content, "StudioTimelineZoom")!;
                var width = lane.SelectedBlock!.Width;
                var head = model.Playhead;
                var edits = StudioEditableState.From(model.Manifest!);
                slider.Value = 1;
                editor.Window.Content.UpdateLayout();
                _report.Check("timeline zoom doubles annotation width without seeking or editing the project",
                    Math.Abs(lane.SelectedBlock!.Width - width * 2) < 1 && head == model.Playhead && edits.ContentEquals(StudioEditableState.From(model.Manifest!)),
                    $"width {width} -> {lane.SelectedBlock.Width}, slider {slider.Value} of {slider.Maximum}, playhead {head} -> {model.Playhead}");
                CheckLaneDrag(editor, AnnotationLane, () => model.Annotations[0].End);
                slider.Value = slider.Maximum;
                model.Scrub(annotation.End);
                editor.Window.Content.UpdateLayout();
                var cropped = lane.SelectedBlock!;
                _report.Check("at maximum zoom the annotation's hidden start stays offscreen and the end matches the playhead",
                    Canvas.GetLeft(cropped) < 0 && Math.Abs(Canvas.GetLeft(cropped) + cropped.Width - lane.PlayheadLineX) < 1);
                var fit = editor.Window.RunShortcut(StudioShortcutKey.Digit0, true, false, false, false);
                editor.Window.Content.UpdateLayout();
                _report.Check("Ctrl+0 restores the original annotation scale", fit == StudioShortcutAction.FitTimeline
                    && Math.Abs(lane.SelectedBlock!.Width - width) < 1);
                CheckLaneDrag(editor, ZoomLane, () => model.Zooms[0].End);
                CheckLaneDrag(editor, CutLane, () => model.Cuts[0].End);
                CheckLaneDrag(editor, SpeedLane, () => model.SpeedChanges[0].End);
                CheckLaneDrag(editor, SceneLane, () => model.Scenes[1].Start, StudioLaneBlockPart.Start, index: 1);
                CheckLaneDrag(editor, "StudioNarrationLane_0", () => model.Narrations.First(clip => clip.Name == "First take").ProjectStart, StudioLaneBlockPart.Body);
            });
            OnUi(() =>
            {
                CheckLaneIcons(editor);
                CheckClipLayout(editor);
                CheckClipSplit(editor);
                CheckCompactToolbar(editor);
            });
        }
        finally { CloseQuietly(editor); }
    }

    private void CheckTimelineScrub(Editor editor)
    {
        var model = editor.Window.ViewModel;
        var (trim, slider) = OnUi(() => (Descendant<StudioTrimBar>(editor.Window.Content, "StudioTrimBar")!,
            Descendant<Slider>(editor.Window.Content, "StudioTimelineZoom")!));
        var edgeTime = OnUi(() =>
        {
            var root = editor.Window.Content;
            var head = Descendant<StudioTrimThumb>(root, "StudioPlayhead")!;
            var timeline = First<TinyClips.App.Controls.Studio.StudioTimeline>(root)!;
            model.Scrub(4);
            slider.Value = 1;
            var before = Canvas.GetLeft(head);
            var vertical = timeline.HandleWheel(100, -120, false, false, VirtualKeyModifiers.None);
            var bottom = timeline.HandleWheel(100, -120, false, true, VirtualKeyModifiers.None);
            var moved = Canvas.GetLeft(head) < before;
            var shifted = timeline.HandleWheel(100, 120, false, false, VirtualKeyModifiers.Shift);
            _report.Check("only the trim bar pans on a plain vertical wheel; Shift-wheel still pans over lanes without seeking",
                !vertical && bottom && moved && shifted && Math.Abs(Canvas.GetLeft(head) - before) < 1 && Same(model.Playhead, 4));
            trim.BeginScrub(Canvas.GetLeft(head) + head.Width / 2 + 3);
            _report.Check("grabbing the playhead off center does not move it", Same(model.Playhead, 4));
            trim.DragScrub(trim.ActualWidth);
            return model.Playhead;
        });
        try
        {
            var advanced = Until(() => OnUi(() => model.Playhead), time => time > edgeTime + 0.2, 2);
            _report.Check("holding the playhead at the right edge keeps scrubbing beyond the initial view",
                edgeTime > 4 && advanced > edgeTime + 0.2, $"initial edge {edgeTime}, after hold {advanced}");
        }
        finally
        {
            OnUi(() => { trim.EndScrub(); slider.Value = 0; model.Scrub(4); });
        }
    }

    private void CheckLaneIcons(Editor editor)
    {
        var root = editor.Window.Content;
        root.UpdateLayout();
        var trim = Descendant<StudioTrimBar>(root, "StudioTrimBar")!;
        string[] tracks = ["StudioProjectPlayheadSlider", "StudioNarrationLane_0", "StudioNarrationLane_1",
            SceneLane, ZoomLane, CutLane, SpeedLane, AnnotationLane, "StudioSilenceLane", "StudioTrimBar"];
        var glyphs = new HashSet<string>();
        var wrong = new List<string>();
        foreach (var id in tracks)
        {
            var track = Descendant<FrameworkElement>(root, id);
            if (track?.Parent is not Grid row || row.Children.OfType<FontIcon>().SingleOrDefault() is not { ActualWidth: > 0 } icon
                || string.IsNullOrEmpty(icon.Glyph) || ToolTipService.GetToolTip(icon) is null
                || icon.TransformToVisual(track).TransformPoint(default).X + icon.ActualWidth > 1
                || Math.Abs(track.TransformToVisual(trim).TransformPoint(default).X) > 1 || Math.Abs(track.ActualWidth - trim.ActualWidth) > 1)
            {
                wrong.Add(id);
                continue;
            }
            if (id.StartsWith("StudioNarrationLane_", StringComparison.Ordinal) && icon.Glyph != StudioGlyphs.AddNarration) wrong.Add(id);
            glyphs.Add(icon.Glyph);
        }
        _report.Check("each lane kind has a distinct named icon left of the aligned tracks, including both narration rows",
            wrong.Count == 0 && glyphs.Count == tracks.Length - 1,
            $"{glyphs.Count} distinct icons across {tracks.Length} tracks; misaligned or missing: {string.Join(", ", wrong)}");
    }

    /// <summary>
    /// Drags one part of a block 60 times and times each move with its layout: the lane has to
    /// draw the drag and leave the project alone until release, then commit it as one undo step.
    /// </summary>
    private void CheckLaneDrag(Editor editor, string id, Func<double> read, StudioLaneBlockPart part = StudioLaneBlockPart.End, int index = 0)
    {
        var model = editor.Window.ViewModel;
        var lane = LaneOf(editor, id)!;
        lane.Select(index);
        editor.Window.Content.UpdateLayout();
        var block = lane.SelectedBlock!;
        var before = read();
        var (left, width) = (Canvas.GetLeft(block), block.Width);
        var (x, step) = part switch
        {
            StudioLaneBlockPart.Start => (left + 1, -2.0),
            StudioLaneBlockPart.End => (left + width - 1, 2.0),
            _ => (left + (width / 2), 2.0),
        };
        var what = part switch
        {
            StudioLaneBlockPart.Start => "start",
            StudioLaneBlockPart.End => "end",
            _ => "body",
        };
        lane.PressAt(x);
        var refreshes = 0;
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName)) refreshes++;
        }
        model.PropertyChanged += Changed;
        var times = new List<double>();
        for (var sample = 1; sample <= 60; sample++)
        {
            var tick = System.Diagnostics.Stopwatch.GetTimestamp();
            lane.DragTo(x + (sample * step));
            editor.Window.Content.UpdateLayout();
            times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(tick).TotalMilliseconds);
        }
        model.PropertyChanged -= Changed;
        var badge = (Border)lane.FindName("DragTiming");
        var drawn = part == StudioLaneBlockPart.Body ? Canvas.GetLeft(block) > left : block.Width > width;
        var during = read();
        _report.Check($"{id}: dragging a block's {what} draws it and shows timing without publishing intermediate edits",
            drawn && badge.Visibility == Visibility.Visible && during == before && refreshes == 0,
            $"60 updates including layout: median {times.Order().ElementAt(30):F2} ms, p95 {times.Order().ElementAt(56):F2} ms; {refreshes} full refreshes; drawn {drawn}, value {before:R} -> {during:R}");
        lane.EndPress();
        var after = read();
        model.Undo();
        _report.Check($"{id}: the {what} drag commits on release and undoes in one step",
            badge.Visibility == Visibility.Collapsed && after != before && read() == before,
            $"{before:R} -> {after:R}, after Undo {read():R}");
        lane.PressAt(x);
        lane.DragTo(x + (30 * step));
        lane.EndPress(cancel: true);
        _report.Check($"{id}: canceling a {what} drag leaves the edit and redo history alone",
            !model.IsInGesture && model.CanRedo && read() == before && badge.Visibility == Visibility.Collapsed);
    }

    /// <summary>The project is not muted when this starts, and not when it ends. It leaves the volume at 35%.</summary>
    private void VolumeSlider(Editor editor)
    {
        Timeline.Mark("3: the volume");
        const string Mute = "StudioMuteCheckBox";

        // What it is.
        var mute = Find(editor, Mute);
        var slider = Find(editor, VolumeSliderId);
        var (tip, title, value) = OnUi(() => RowOf(editor) is { } row
            ? (ToolTipService.GetToolTip(row) as string, (row.FindName("TitleLabel") as TextBlock)?.Text, (row.FindName("ValueLabel") as TextBlock)?.Text)
            : default);
        var inkOn = OnUi(() => InkOf(editor));
        var stops = TabStopsAsItIs(editor);
        var inFile = _services.Store.Load(editor.Id).Audio.Volume;
        var range = slider?.Range;
        _report.Check(
            "the Audio panel has a slider called Volume under Mute: it is at 100% for a project that says nothing else, goes from 0 to 1 in steps of 0.05, which is what an arrow key moves it by, says its value as a percent, to a screen reader and beside its name, is the stop of the Tab key after Mute, and its tooltip says what it sets",
            slider is { ControlType: ControlTypeNames.Slider, Name: "Volume", IsEnabled: true, IsKeyboardFocusable: true, ValueText: "100%" }
                && range is { IsReadOnly: false } && Same(range.Value.Value, 1) && Same(range.Value.Minimum, 0) && Same(range.Value.Maximum, 1) && Same(range.Value.SmallChange, 0.05) && Same(range.Value.LargeChange, 0.5)
                && title == "Volume" && value == "100%" && tip == "How loud the video's sound is"
                && mute is { IsToggledOn: false } && mute.Bounds.Y + mute.Bounds.Height <= slider.Bounds.Y + 2
                && stops.IndexOf(Mute) is >= 0 and var muteStop && stops.IndexOf(VolumeSliderId) == muteStop + 1
                && Same(inFile, 1),
            $"{slider}, enabled {slider?.IsEnabled}, can take the focus {slider?.IsKeyboardFocusable}, says \"{slider?.ValueText}\"; range {Words(range)}; "
                + $"on show: \"{title}\" and \"{value}\"; the tooltip: \"{tip}\"; Mute is {OnOff(mute?.IsToggledOn)}, its bottom edge at {mute?.Bounds.Y + mute?.Bounds.Height} and the slider's top at {slider?.Bounds.Y}; "
                + $"the stops with the Audio panel on show: {string.Join(", ", stops.Select(id => id.Replace("Studio", string.Empty, StringComparison.Ordinal)))}; the file has volume {F(inFile)}");

        // Set as a screen reader sets it.
        var set = slider?.SetRange(0.35) ?? false;
        var shown = Slider(editor, VolumeSliderId, 0.35, "35%");
        var saved = Until(() => _services.Store.Load(editor.Id).Audio.Volume, volume => Same(volume, 0.35), 3, 50);
        var written = Regex.Matches(File.ReadAllText(_services.Store.GetPaths(editor.Id).ProjectJsonPath), "\"volume\":\\s*([0-9.eE+-]+)").Select(match => match.Groups[1].Value).ToArray();
        var engine = EngineOf(editor);
        var told = Until(() => engine?.GetDiagnostics(), state => state is not null && Same(state.ProjectVolume, 0.35), 2);
        var silent = told is not null && told.PlayerVolume.All(volume => volume == 0) && told.PlayerMuted.All(muted => muted);
        var undoPressed = Invoke(editor, "StudioUndoButton");
        var undone = Slider(editor, VolumeSliderId, 1, "100%");
        var savedUndone = Until(() => _services.Store.Load(editor.Id).Audio.Volume, volume => Same(volume, 1), 3, 50);
        var toldUndone = Until(() => engine?.GetDiagnostics().ProjectVolume ?? double.NaN, volume => Same(volume, 1), 2);
        var redoPressed = Invoke(editor, "StudioRedoButton");
        var redone = Slider(editor, VolumeSliderId, 0.35, "35%");
        var savedRedone = Until(() => _services.Store.Load(editor.Id).Audio.Volume, volume => Same(volume, 0.35), 3, 50);
        Expect(editor, p => p with { Audio = p.Audio with { Volume = 0.35 } });
        _report.Check(
            "set to 0.35 through UI Automation, the slider says 35%, the project file has audio.volume 0.35, written once, and the preview's engine was told 0.35, while its players stay muted and at volume zero as this tool opens them; Undo gives 100% back, in the slider, the file and the engine, and Redo 35%",
            set && shown is null && Same(saved, 0.35) && written is ["0.35"]
                && told is not null && Same(told.ProjectVolume, 0.35) && silent
                && undoPressed && undone is null && Same(savedUndone, 1) && Same(toldUndone, 1)
                && redoPressed && redone is null && Same(savedRedone, 0.35),
            $"set {set}{(shown is null ? string.Empty : $", but {shown}")}; the file then had {F(saved)}, written as {(written.Length == 0 ? "nothing" : string.Join(" and ", written))}; "
                + $"the engine {(told is null ? "was not there" : $"was told {F(told.ProjectVolume)}, its players' volume {string.Join("/", told.PlayerVolume.Select(volume => F(volume)))}, muted {string.Join("/", told.PlayerMuted)}")}; "
                + $"after Undo {(undone is null ? "100%" : undone)}, the file {F(savedUndone)}, the engine {F(toldUndone)}; after Redo {(redone is null ? "35%" : redone)}, the file {F(savedRedone)}");

        // Mute switches it off and leaves its value.
        var toggled = Find(editor, Mute)?.Toggle() ?? false;
        var off = Until(() => Find(editor, VolumeSliderId, 0.5), found => found is { IsEnabled: false }, 2);
        // Read now: the element is the live slider, and Mute is switched off again further down.
        var (offEnabled, offFocusable, offText) = (off?.IsEnabled, off?.IsKeyboardFocusable, off?.ValueText);
        var offRange = off?.Range;
        var refused = !(off?.SetRange(0.6) ?? false);
        var mutedInFile = Until(() => _services.Store.Load(editor.Id).Audio, audio => audio.Muted, 3, 50);
        var stopsMuted = TabStopsAsItIs(editor);
        var rowOff = OnUi(() => RowOf(editor) is { } row ? (row.IsEnabled, (row.FindName("ValueLabel") as TextBlock)?.Text) : default);
        var inkOff = OnUi(() => InkOf(editor));
        var partsOff = OnUi(() => Descendant<StudioSlider>(editor.Window.Content, VolumeSliderId) is { } part
            ? $"the slider itself enabled {part.IsEnabled}, a tab stop {part.IsTabStop}, its peer enabled {Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(part)?.IsEnabled()}"
            : "the slider itself was not found");
        var untoggled = Find(editor, Mute)?.Toggle() ?? false;
        var on = Until(() => Find(editor, VolumeSliderId, 0.5), found => found is { IsEnabled: true }, 2);
        var unmutedInFile = Until(() => _services.Store.Load(editor.Id).Audio, audio => !audio.Muted, 3, 50);
        _report.Check(
            "with Mute on the slider is switched off and keeps its value: it still says 35%, cannot be set, and is no stop of the Tab key, its name and its value are drawn in another colour than before, and the file is muted with its volume still 0.35; with Mute off again it is back as it was",
            toggled && offEnabled == false && offFocusable == false && offText == "35%" && offRange is { IsReadOnly: true } && Same(offRange.Value.Value, 0.35) && refused
                && mutedInFile.Muted && Same(mutedInFile.Volume, 0.35) && stopsMuted.Contains(Mute) && !stopsMuted.Contains(VolumeSliderId) && rowOff is (false, "35%") && inkOn.Length > 0 && inkOff.Length > 0 && inkOn != inkOff
                && untoggled && on is { IsEnabled: true, IsKeyboardFocusable: true, ValueText: "35%" } && on.Range is { IsReadOnly: false } back && Same(back.Value, 0.35)
                && !unmutedInFile.Muted && Same(unmutedInFile.Volume, 0.35),
            $"Mute toggled {toggled}: the slider enabled {offEnabled}, can take the focus {offFocusable}, says \"{offText}\", range {Words(offRange)}, a new value was {(refused ? "refused" : "taken")}; "
                + $"the file: muted {mutedInFile.Muted}, volume {F(mutedInFile.Volume)}; a stop of the Tab key: {stopsMuted.Contains(VolumeSliderId)}; the row enabled {rowOff.Item1}, showing \"{rowOff.Item2}\", its name and value drawn in {inkOff}, which were {inkOn}; {partsOff}; "
                + $"Mute toggled back {untoggled}: enabled {on?.IsEnabled}, says \"{on?.ValueText}\", range {Words(on?.Range)}; the file: muted {unmutedInFile.Muted}, volume {F(unmutedInFile.Volume)}");

        var sliderSettings = OnUi(() => Descendant<StudioSlider>(editor.Window.Content, VolumeSliderId) is { } control
            ? (control.TickPlacement, control.StepFrequency)
            : default);
        var setBetweenSteps = Find(editor, VolumeSliderId)?.SetRange(0.62) ?? false;
        var snapped = Slider(editor, VolumeSliderId, 0.6, "60%");
        _report.Check(
            "the volume slider has no tick marks and snaps an automation value between steps",
            sliderSettings.TickPlacement == Microsoft.UI.Xaml.Controls.Primitives.TickPlacement.None
                && Same(sliderSettings.StepFrequency, 0.05) && setBetweenSteps && snapped is null,
            $"tick placement {sliderSettings.TickPlacement}, step {sliderSettings.StepFrequency}; set {setBetweenSteps}, {snapped ?? "60%"}");
        SetSlider(editor, VolumeSliderId, 0.35);
    }

    /// <summary>The row that holds the Volume slider, which is what the tooltip and the two texts are on. UI thread.</summary>
    private static StudioSliderRow? RowOf(Editor editor)
    {
        DependencyObject? at = Descendant<StudioSlider>(editor.Window.Content, VolumeSliderId);
        while (at is not null and not StudioSliderRow)
        {
            at = VisualTreeHelper.GetParent(at);
        }

        return at as StudioSliderRow;
    }

    /// <summary>The colours the row's name and its value are drawn in. Empty when one of them is not a plain colour. UI thread.</summary>
    private static string InkOf(Editor editor) =>
        RowOf(editor) is { } row
        && (row.FindName("TitleLabel") as TextBlock)?.Foreground is SolidColorBrush name
        && (row.FindName("ValueLabel") as TextBlock)?.Foreground is SolidColorBrush value
            ? $"{name.Color} and {value.Color}"
            : string.Empty;

    private static string Words(UiaRange? range) =>
        range is { } r ? $"{F(r.Minimum)} to {F(r.Maximum)} at {F(r.Value)}, small step {F(r.SmallChange)}, large {F(r.LargeChange)}, read-only {r.IsReadOnly}" : "none";
}
