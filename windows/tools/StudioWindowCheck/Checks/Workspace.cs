using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Controls.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

internal sealed partial class WindowChecks
{
    private void Workspace()
    {
        if (OpenReady(NewCameraProject("Camera walkthrough", WithScenesZoomsAndCuts), "camera workspace") is { } camera)
        {
            OnUi(() => camera.Window.ViewModel.ShowInspectorPanel(StudioInspectorPanel.Background));
            Resize(camera, DefaultWindowWidth, DefaultWindowHeight);
            _report.Check("Style and Padding precede gradient presets, then custom colors",
                OnUi(() =>
                {
                    var root = camera.Window.Content;
                    double Top(string id) => DescendantIn<FrameworkElement>(root, id)!.TransformToVisual(root).TransformPoint(default).Y;
                    return Top("StudioBackgroundStyleChoice") < Top("StudioPaddingSlider")
                        && Top("StudioPaddingSlider") < Top("StudioGradientSwatches")
                        && Top("StudioGradientSwatches") < Top("StudioBackgroundPrimaryColorPicker");
                }) && Gone(camera, "StudioSolidSwatches", 1));
            ProjectPicture(camera, "camera");
            Resize(camera, SmallestWindowWidth, SmallestWindowHeight);
            _report.Check("switching to solid swaps palettes; Undo brings back gradients",
                ChooseBackgroundStyle(camera, 1) && Find(camera, "StudioSolidSwatches") is not null
                && Gone(camera, "StudioGradientSwatches", 1) && Invoke(camera, "StudioUndoButton")
                && Find(camera, "StudioGradientSwatches") is not null && Gone(camera, "StudioSolidSwatches", 1));
            ProjectPicture(camera, "camera-compact");
            var panels = camera.Root.FindAsItIs(InspectorRailId)!.Children();
            var rail = OnUi(() =>
            {
                var inspector = First<StudioInspector>(camera.Window.Content)!;
                var list = DescendantIn<ListView>(inspector, InspectorRailId)!;
                var scroll = (ScrollViewer)inspector.FindName("RailScroll");
                var last = list.Items.OfType<ListViewItem>().Last();
                var bottom = last.TransformToVisual(inspector).TransformPoint(new(0, last.ActualHeight)).Y;
                return (Fits: bottom <= inspector.ActualHeight,
                    Detail: $"rail ends at {bottom:0.0} of {inspector.ActualHeight:0.0} DIPs, scroll {scroll.ActualHeight:0.0}, "
                        + $"item {last.ActualHeight:0.0} (minimum {last.MinHeight:0.0})");
            });
            _report.Check("the compact camera rail shows all panel names above three populated lanes",
                rail.Fits && panels.Count() == StudioInspectorPanels.GetAvailable(true).Count && panels.All(item => !item.IsOffscreen),
                rail.Detail + " " + string.Join(", ", panels.Where(item => item.IsOffscreen).Select(item => item.Name)));
            CloseQuietly(camera);
        }

        SimpleWorkspace();
        PlannedWorkspace();
    }

    private void SimpleWorkspace()
    {
        var folder = NewScreenProject("Screen walkthrough", p => StudioTimelineEditing.ToTimelineProject(
            p with { Edits = new StudioEdits { TrimStart = 2 } }));
        if (OpenReady(folder, "simple workspace") is not { } editor) return;
        var model = editor.Window.ViewModel;
        var strip = OnUi(() => First<StudioClipStripView>(editor.Window.Content)!);
        Resize(editor, DefaultWindowWidth, DefaultWindowHeight);
        ProjectPicture(editor, "simple");
        Resize(editor, SmallestWindowWidth, SmallestWindowHeight);
        ProjectPicture(editor, "simple-compact");
        _report.Check("a lone clip keeps its name, menus, drop target and waveform in a compact timeline",
            OnUi(() => strip.Track is { IsCompact: true, AllowDrop: true, SelectedItem.Name: "Screen walkthrough" }
                && strip.ActualHeight <= 38 && model.OriginalAudioPeaks is not null)
            && editor.Root.FindAsItIs("StudioClipMenuButton") is { IsEnabled: true, IsOffscreen: false }
            && editor.Root.FindAsItIs("StudioAddClipButton") is { IsEnabled: true, IsOffscreen: false }
            && editor.Root.FindAsItIs("StudioTrimBar") is { IsOffscreen: false }
            && editor.Root.FindAsItIs("StudioProjectPlayheadSlider") is null,
            OnUi(() => $"strip {strip.ActualHeight:0.0} DIPs high, clip {strip.Track.SelectedItem?.Name}"));

        var expanded = Invoke(editor, "StudioClipTrackToggle") && SetSlider(editor, "StudioProjectPlayheadSlider", 4);
        _report.Check("Show track exposes edited time; the trim bar stays in source time",
            expanded && OnUi(() => !strip.Track.IsCompact && Same(model.Playhead, 6) && Same(model.ProjectPlayhead, 4)));
        ProjectPicture(editor, "single-track");
        var selected = OnUi(() => model.SelectedClipId);
        _report.Check("hiding the timeline and folding the clip track keep selection, position and timeline zoom",
            SetSlider(editor, "StudioTimelineZoom", 1) && Invoke(editor, "StudioHideTimelineButton")
            && Invoke(editor, "StudioShowTimelineButton") && Find(editor, "StudioProjectPlayheadSlider") is { IsOffscreen: false }
            && Invoke(editor, "StudioClipTrackToggle") && Same(SliderValue(editor, "StudioTimelineZoom"), 1)
            && OnUi(() => strip.Track.IsCompact && Same(model.Playhead, 6) && model.SelectedClipId == selected && !model.CanUndo));

        var input = Path.Combine(_services.Root, "Closeup.mp4");
        File.Copy(folder.Paths.ScreenPath, input);
        var added = OnUi(() => model.AddClipsAsync([new StudioTimelineImport(input)], StudioClipPlacement.AtIndex(1)))
            .WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        _report.Check("adding a file after the clip expands the track and selects the new clip",
            added.Succeeded && OnUi(() => !strip.Track.IsCompact && strip.Track.SelectedItem?.Index == 1), added.Message);
        OnUi(() => model.AddZoomAtPlayhead());
        ProjectPicture(editor, "multi-compact");
        _report.Check("both clips and their join fit without scrolling at minimum window width",
            OnUi(() => strip.Track.Content is ScrollViewer { ScrollableWidth: <= 1 }));
        Resize(editor, DefaultWindowWidth, DefaultWindowHeight);
        ProjectPicture(editor, "multi");
        OnUi(() =>
        {
            var timeline = First<TinyClips.App.Controls.Studio.StudioTimeline>(editor.Window.Content)!;
            var height = timeline.ActualHeight;
            var hasZoom = model.IsZoomLaneShown;
            model.ScrubProject(1);
            editor.Window.Content.UpdateLayout();
            _report.Check("multiple clips show a join and reserve the taller lane stack when switching clips",
                hasZoom && !model.IsZoomLaneShown && strip.Track.SelectedItem?.Index == 0 && !strip.Track.IsCompact
                && DescendantIn<Button>(strip.Track, "StudioClipJoin_1") is not null && Same(timeline.ActualHeight, height));
            model.Undo();
            model.Undo();
            editor.Window.Content.UpdateLayout();
            _report.Check("Undo of an import restores the compact recording", strip.Track.IsCompact && model.ClipStrip.Count == 1);
        });
        CloseQuietly(editor);
    }

    private void PlannedWorkspace()
    {
        var folder = NewScreenProject("Planned walkthrough", p => StudioPlanEditing.CreatePlan(StudioTimelineEditing.ToTimelineProject(p)));
        if (OpenReady(folder, "planned workspace") is not { } editor) return;
        var model = editor.Window.ViewModel;
        double CanvasWidth() => OnUi(() => First<StudioCanvasHost>(editor.Window.Content)!.CanvasRect.Width);
        bool Shown(string id) => editor.Root.FindAsItIs(id) is { IsOffscreen: false };
        bool Toggle(string id) => editor.Root.FindAsItIs(id)?.Toggle() == true;

        Resize(editor, DefaultWindowWidth, DefaultWindowHeight);
        ProjectPicture(editor, "planned");
        _report.Check("a regular planned window has both panes and a project playhead",
            Shown("StudioPlanChaptersButton") && Shown("StudioInspectorPanelTitle") && Shown("StudioProjectPlayheadSlider"));
        Resize(editor, SmallestWindowWidth, SmallestWindowHeight);
        HeaderControlsLineUp(editor);
        _report.Check("Plan names the action to review chapter timestamps",
            editor.Root.FindAsItIs("StudioPlanChaptersButton") is { Name: "Review chapters", IsOffscreen: false });
        ProjectPicture(editor, "planned-compact");
        var width = CanvasWidth();
        _report.Check("a narrow window keeps the plan, rail and a usable preview instead of squeezing in two panes",
            !Shown("StudioInspectorPanelTitle") && Shown(InspectorRailId) && Shown("StudioBothPanesToggleButton") && width >= 440,
            $"canvas {width:0.0} DIPs wide at {editor.Scale:P0}");
        Invoke(editor, "StudioHideTimelineButton");
        ProjectPicture(editor, "planned-collapsed");
        var collapsed = CanvasWidth();
        _report.Check("separators stay between rail groups when the tall rows come back", OnUi(() =>
        {
            var inspector = First<StudioInspector>(editor.Window.Content)!;
            var list = DescendantIn<ListView>(inspector, InspectorRailId)!;
            var lines = new[] { "RailLineOne", "RailLineTwo" };
            var starts = list.Items.OfType<ListViewItem>().Where(item => item.Margin.Top > 0).ToArray();
            return starts.Length == lines.Length && starts.Zip(lines).All(pair =>
            {
                var line = (FrameworkElement)inspector.FindName(pair.Second);
                var y = line.TransformToVisual(pair.First).TransformPoint(default).Y;
                return y >= -pair.First.Margin.Top && y + line.ActualHeight <= 0;
            });
        }));
        _report.Check("collapsing the timeline keeps playback, stepping and time without changing plan width",
            Shown("StudioCollapsedPlayPauseButton") && Shown("StudioCollapsedTimeText")
            && Invoke(editor, "StudioCollapsedNextFrameButton") && OnUi(() => model.Playhead > 0)
            && Invoke(editor, "StudioCollapsedPreviousFrameButton") && Math.Abs(width - collapsed) <= 1,
            $"canvas {width:0.0} open, {collapsed:0.0} collapsed");
        Invoke(editor, "StudioShowTimelineButton");

        var both = Toggle("StudioBothPanesToggleButton");
        ProjectPicture(editor, "planned-both");
        var together = CanvasWidth();
        _report.Check("Both panes opts back into the smaller canvas",
            both && Shown("StudioPlanChaptersButton") && Shown("StudioInspectorPanelTitle") && width - together >= 160,
            $"canvas {together:0.0} together, {width:0.0} with Plan");
        Toggle("StudioBothPanesToggleButton");
        var switched = editor.Root.FindAsItIs("StudioInspectorRail_Captions")?.Select() == true;
        ProjectPicture(editor, "planned-inspector");
        _report.Check("choosing a panel on the rail swaps Plan for the inspector",
            switched && Shown("StudioInspectorPanelTitle") && !Shown("StudioPlanChaptersButton"));
        Resize(editor, DefaultWindowWidth, DefaultWindowHeight);
        var restored = Shown("StudioPlanChaptersButton") && Shown("StudioInspectorPanelTitle");
        Resize(editor, SmallestWindowWidth, SmallestWindowHeight);
        _report.Check("resizing remembers the active panel and Plan switches back without editing the project",
            restored && !Shown("StudioPlanChaptersButton") && Toggle("StudioPlanToggleButton")
            && OnUi(() => model.IsPlanExpanded && !model.IsInspectorExpanded && model.InspectorPanel == StudioInspectorPanel.Captions && !model.CanUndo));

        FocusOn(editor, "StudioBothPanesToggleButton");
        Resize(editor, DefaultWindowWidth, DefaultWindowHeight);
        _report.Check("widening moves focus from Both panes to Plan before the toggle goes away",
            FocusedId(editor) == "StudioPlanToggleButton" && !Shown("StudioBothPanesToggleButton"));
        OnUi(() => model.ShowInspectorPanel(StudioInspectorPanel.Background));
        FocusOn(editor, "StudioPlanSegmentTitle");
        Resize(editor, SmallestWindowWidth, SmallestWindowHeight);
        _report.Check("a focused Plan title stays visible and focused even if the inspector was used last",
            FocusedId(editor) == "StudioPlanSegmentTitle" && Shown("StudioPlanSegmentTitle") && !Shown("StudioInspectorPanelTitle"));
        CloseQuietly(editor);
    }
}
