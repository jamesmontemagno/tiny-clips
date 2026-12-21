using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

// The Canvas button of the header, which is the aspect ratio and the base resolution in one flyout.
// It reads the UI Automation tree only, so that it holds where the screenshots are blank.
internal sealed partial class WindowChecks
{
    private void CanvasInTheHeader()
    {
        if (OpenReady(NewCameraProject("Canvas button"), "the Canvas button") is not { } editor)
        {
            return;
        }

        CanvasFlyoutLists(editor);
        CloseQuietly(editor);
        HeaderAtTheSmallestWidth();
    }

    // A planned project has the most in its header: Plan and Both panes come before Project, Undo, Redo, Styles, Canvas and Export.
    private void HeaderAtTheSmallestWidth()
    {
        var folder = NewScreenProject("Header, smallest", p => StudioPlanEditing.CreatePlan(StudioTimelineEditing.ToTimelineProject(p)));
        if (OpenReady(folder, "the header at the smallest width") is not { } editor)
        {
            return;
        }

        Resize(editor, SmallestWindowWidth, SmallestWindowHeight);
        var (window, exportRight, name, canvas) = OnUi(() =>
        {
            var root = (FrameworkElement)editor.Window.Content;
            root.UpdateLayout();
            var export = Descendant<SplitButton>(root, "StudioExportButton")!;
            var canvasButton = Descendant<DropDownButton>(root, "StudioCanvasSizeButton")!;
            var nameText = root.FindName("ClipNameText") as TextBlock;
            return (root.ActualWidth, export.TransformToVisual(root).TransformBounds(new(0, 0, export.ActualWidth, export.ActualHeight)).Right, nameText?.ActualWidth ?? 0, canvasButton.ActualWidth);
        });
        _report.Check(
            "at its smallest width, the header of a planned project keeps Export inside the window, the Canvas button whole, and room for the recording's name",
            exportRight <= window - 16 + 0.5 && canvas > 80 && name >= 100,
            $"window {window:0.#} wide; Export ends at {exportRight:0.#}; the Canvas button is {canvas:0.#} wide; the name has {name:0.#}");
        CloseQuietly(editor);
    }
}
