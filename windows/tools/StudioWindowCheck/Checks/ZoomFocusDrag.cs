using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Controls.Studio;
using TinyClips.Core.Studio;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

internal sealed partial class WindowChecks
{
    private void ZoomFocusDrag()
    {
        CheckZoomFocusDrag("Single recording", false);
        CheckZoomFocusDrag("Two-clip timeline", true);
    }

    private void CheckZoomFocusDrag(string label, bool timeline)
    {
        var folder = NewScreenProject(label, project =>
        {
            project = project with { Zooms = [PointZoom(0, 5, 0.5, 0.5)] };
            if (!timeline) return project;
            var root = StudioTimelineEditing.ToTimelineProject(project);
            var lane = root.Timeline!;
            return root with { Timeline = StudioTimelineEditing.Split(lane, lane.Clips[0].Id, 6)! };
        });
        if (OpenReady(folder, label) is not { } editor) return;
        try
        {
            OnUi(() =>
            {
                var vm = editor.Window.ViewModel;
                vm.SelectZoom(0);
                vm.Scrub(1);
                editor.Window.Content.UpdateLayout();
                var pad = Descendant<StudioFocusPad>(editor.Window.Content, "StudioZoomFocusPad")!;
                var dot = (FrameworkElement)pad.FindName("FocusDot");
                // The dot and pointer requests are Root-local; layout rounding can make the control a different size.
                var surface = (FrameworkElement)pad.FindName("Root");
                var original = vm.Zooms[0];
                var fullRefreshes = 0;
                void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (string.IsNullOrEmpty(e.PropertyName)) fullRefreshes++;
                }
                vm.PropertyChanged += Changed;
                var samples = new List<double>();
                vm.BeginGesture();
                try
                {
                    for (var i = 1; i <= 60; i++)
                    {
                        var tick = Stopwatch.GetTimestamp();
                        vm.SetZoomFocusOnPad(0.2 + i * 0.01, 0.3 + i * 0.005);
                        editor.Window.Content.UpdateLayout();
                        samples.Add(Stopwatch.GetElapsedTime(tick).TotalMilliseconds);
                    }
                    var x = (Canvas.GetLeft(dot) + dot.Width / 2) / surface.ActualWidth;
                    var y = (Canvas.GetTop(dot) + dot.Height / 2) / surface.ActualHeight;
                    var p95 = samples.Order().ElementAt(56);
                    _report.Check("zoom focus drag updates the pad without full-editor refreshes",
                        fullRefreshes == 0 && Same(x, 0.8) && Same(y, 0.6),
                        $"{label}; {fullRefreshes} full refreshes; 60 UI updates including layout: median {samples.Order().ElementAt(30):F2} ms, p95 {p95:F2} ms; dot ({x:F3}, {y:F3})");
                    _report.Check("zoom focus drag stays within a 60 Hz UI frame budget",
                        p95 < 1000.0 / 60, $"{label}; p95 {p95:F2} ms, budget 16.67 ms (UI update and layout, not GPU rendering)");
                }
                finally
                {
                    vm.EndGesture();
                    vm.PropertyChanged -= Changed;
                }
                var moved = vm.Zooms[0];
                vm.Undo();
                var undone = vm.Zooms[0] == original;
                vm.Redo();
                _report.Check("one undo and redo restore the entire zoom focus drag",
                    undone && vm.Zooms[0] == moved, $"{label}; 60 drag samples");

                var requests = new List<StudioFocusPadPoint>();
                void Requested(object? sender, StudioFocusPadPoint point) => requests.Add(point);
                pad.FocusRequested += Requested;
                try
                {
                    pad.PressAt(surface.ActualWidth * 0.2, surface.ActualHeight * 0.3);
                    for (var i = 1; i <= 60; i++)
                    {
                        pad.DragTo(surface.ActualWidth * (0.2 + i * 0.01), surface.ActualHeight * 0.7);
                    }
                    var queued = requests.Count == 1;
                    pad.FlushPendingFocus();
                    var flushed = requests.Count == 2 && Same(requests[^1].X, 0.8);
                    pad.DragTo(surface.ActualWidth * 0.9, surface.ActualHeight * 0.6);
                    pad.EndPress();
                    pad.FlushPendingFocus();
                    _report.Check("the focus pad coalesces moves and commits the last position on release",
                        queued && flushed && requests.Count == 3 && Same(requests[^1].X, 0.9)
                        && Same(vm.ZoomFocusX, 0.9) && Same(vm.ZoomFocusY, 0.6),
                        $"{label}; 60 moves, one frame flush and release: {requests.Count} requests including press");
                }
                finally
                {
                    pad.EndPress();
                    pad.FocusRequested -= Requested;
                }
                vm.ZoomScale = 1.6;
                vm.SetZoomFocusOnPad(0.5, 0.6);
                editor.Window.Content.UpdateLayout();
            });
            FocusPad(editor);
        }
        finally
        {
            CloseQuietly(editor);
        }
    }
}
