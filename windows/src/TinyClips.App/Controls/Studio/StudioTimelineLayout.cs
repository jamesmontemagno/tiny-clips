using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Controls.Studio;

internal static class StudioTimelineLayout
{
    internal const int VisibleRows = 3;
    internal const double RowHeight = 28;
    internal const double IconColumnWidth = 24;

    // Reserve the tallest actual stack so crossing a clip boundary doesn't resize the preview.
    internal static double ViewportHeight(StudioProject project, int narrationRows)
    {
        if (project.SchemaVersion < 2)
            return RowHeight * Math.Min(VisibleRows, narrationRows + StudioTimelineLanes.GetShown(project).Count);

        var rows = narrationRows;
        foreach (var clip in project.Timeline?.Clips ?? [])
        {
            if (rows >= VisibleRows) break;
            var local = StudioTimelineProjection.ProjectForClip(project, clip.Id);
            rows = Math.Max(rows, narrationRows + StudioTimelineLanes.GetShown(local).Count);
        }
        return RowHeight * Math.Min(VisibleRows, rows);
    }
}
