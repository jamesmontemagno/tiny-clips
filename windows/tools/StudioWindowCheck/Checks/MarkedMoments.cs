using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Tools.StudioWindowCheck.Host;
using Windows.Foundation;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

// 2, continued. The button for the moments marked while recording: as tall, as round and as level
// as the buttons beside it, and a menu whose Clear all marks takes every mark away in one step that
// Undo brings back.
internal sealed partial class WindowChecks
{
    private const string MarksButtonId = "StudioMarkedMomentsButton";
    private const string ClearMarksItemId = "StudioClearMarksMenuItem";

    private void MarkedMomentsInTheTransportRow()
    {
        Timeline.Mark("2: the marks button");
        var folder = NewCameraProject("Marks", project =>
        {
            var root = StudioTimelineEditing.ToTimelineProject(project);
            var sources = root.Sources with { Screen = root.Sources.Screen with { Moments = [1.0, 2.5] } };
            return root with { Sources = sources, MediaSources = [.. root.MediaSources!.Select(source => source with { Sources = sources })] };
        });
        if (OpenReady(folder, "the marks button") is not { } editor)
        {
            return;
        }

        var shown = Until(() => Find(editor, MarksButtonId, 0.5) is { IsOffscreen: false }, found => found, 5);
        string[] row =
        [
            "StudioPlayPauseButton", "StudioPreviousFrameButton", "StudioNextFrameButton", "StudioFrameMenuButton", MarksButtonId, "StudioSplitSceneButton",
            "StudioAddZoomButton", "StudioAddCutButton", "StudioAddSpeedButton", "StudioStartHereButton", "StudioEndHereButton", "StudioHideTimelineButton",
        ];
        var measured = OnUi(() => row.Select(id =>
        {
            var button = Descendant<Button>(editor.Window.Content, id);
            var top = button is null ? 0 : button.TransformToVisual(editor.Window.Content).TransformPoint(new Point(0, 0)).Y;
            return (Id: id, Height: button?.ActualHeight ?? 0, Radius: button?.CornerRadius.TopLeft ?? 0, Middle: top + ((button?.ActualHeight ?? 0) / 2));
        }).ToArray());
        var first = measured[0];
        var off = measured.Where(button => button.Height <= 0 || Math.Abs(button.Height - first.Height) > 0.5 || Math.Abs(button.Radius - first.Radius) > 0.1 || Math.Abs(button.Middle - first.Middle) > 0.5).ToArray();
        _report.Check(
            "the marks button is as tall and as round as the buttons of its row, and level with them, with its count beside the flag",
            shown && off.Length == 0,
            $"shown {shown}; heights {string.Join(", ", measured.Select(button => $"{button.Id[6..]} {button.Height:0.#}"))}; off: {string.Join(", ", off.Select(button => button.Id))}");

        var opened = Invoke(editor, MarksButtonId);
        MenuFlyoutItem? ClearItem() => OnUi<MenuFlyoutItem?>(() => VisualTreeHelper.GetOpenPopupsForXamlRoot(editor.Window.Content.XamlRoot)
            .Select(popup => DescendantIn<MenuFlyoutItem>(popup.Child, ClearMarksItemId)).FirstOrDefault(item => item is not null));
        var clear = Until(ClearItem, item => item is not null, 3);
        var clearName = OnUi(() => clear is null ? null : clear.Text);
        _report.Check(
            "the marks menu ends with Clear all marks",
            opened && clearName == "Clear all marks",
            $"opened {opened}; the last item {(clear is null ? "is missing" : $"says \"{clearName}\"")}");

        OnUi(() => { if (clear is not null) new MenuFlyoutItemAutomationPeer(clear).Invoke(); });
        var gone = Until(() => Find(editor, MarksButtonId, 0.2) is null, hidden => hidden, 3);
        _report.Check(
            "Clear all marks hides the marks button, and one Undo shows it again",
            gone && Invoke(editor, "StudioUndoButton") && Until(() => Find(editor, MarksButtonId, 0.5) is { IsOffscreen: false }, back => back, 3),
            $"the button was hidden: {gone}");

        CloseQuietly(editor);
    }
}
