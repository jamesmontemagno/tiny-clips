namespace TinyClips.App.ViewModels.Studio;

// Whether the timeline at the bottom of the window is on show. It is hidden to give the preview
// and the plan the room, and what it edits stays where it is: the keys still act on the playhead.
// Like the inspector's, it is a choice of this window and is not saved with the project.
public sealed partial class StudioViewModel
{
    private bool _isTimelineExpanded = true;

    public bool IsTimelineExpanded => _isTimelineExpanded;

    public bool IsTimelineCollapsed => !_isTimelineExpanded;

    public string TimelineToggleLabel => IsTimelineExpanded ? "Hide timeline" : "Show timeline";

    // Chevron down to put the timeline away, chevron up to bring it back.
    public string TimelineToggleGlyph => IsTimelineExpanded ? "\uE70D" : "\uE70E";

    /// <summary>
    /// The timeline was put away or brought back by its button, which has gone with what it was
    /// in. Not raised when the editor does it on its own, which leaves the keyboard where it is.
    /// </summary>
    public event EventHandler? TimelineToggled;

    public void ToggleTimeline()
    {
        SetTimelineExpanded(!IsTimelineExpanded);
        TimelineToggled?.Invoke(this, EventArgs.Empty);
    }

    private void SetTimelineExpanded(bool expanded)
    {
        if (SetProperty(ref _isTimelineExpanded, expanded, nameof(IsTimelineExpanded)))
        {
            OnPropertyChanged(nameof(IsTimelineCollapsed));
            OnPropertyChanged(nameof(TimelineToggleLabel));
            OnPropertyChanged(nameof(TimelineToggleGlyph));
            RaiseHighlightLaneVisibility();
        }
    }
}
