using Microsoft.UI.Xaml;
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
            CloseQuietly(camera);
        }

        var plan = NewScreenProject("Planned walkthrough", p => StudioPlanEditing.CreatePlan(StudioTimelineEditing.ToTimelineProject(p)));
        if (OpenReady(plan, "planned workspace") is { } planned)
        {
            Resize(planned, DefaultWindowWidth, DefaultWindowHeight);
            ProjectPicture(planned, "planned");
            Resize(planned, SmallestWindowWidth, SmallestWindowHeight);
            _report.Check("Plan names the action to review chapter timestamps",
                Find(planned, "StudioPlanChaptersButton") is { Name: "Review chapters", IsOffscreen: false });
            ProjectPicture(planned, "planned-compact");
            CloseQuietly(planned);
        }
    }
}
