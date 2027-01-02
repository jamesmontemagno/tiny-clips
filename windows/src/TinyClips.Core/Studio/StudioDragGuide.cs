namespace TinyClips.Core.Studio;

/// <summary>
/// Where the edge being dragged on the timeline is, on both of its clocks, so every row can draw
/// the same vertical guide: the selected clip's source time for the editing lanes and the trim
/// bar, and project time for the narration and music rows. A clock the edge is not on is null,
/// and rows on that clock show no guide.
/// </summary>
public readonly record struct StudioDragGuide(double? SourceTime, double? ProjectTime)
{
    /// <summary>The guide's time on a row's clock.</summary>
    public double? TimeOn(bool projectTime) => projectTime ? ProjectTime : SourceTime;

    /// <summary>The time a dragged block's guide is at: the end for its end, otherwise its start.</summary>
    public static double EdgeOf(StudioLaneBlockPart part, double start, double end) =>
        part == StudioLaneBlockPart.End ? end : start;

    /// <summary>A guide at a source time of the selected clip.</summary>
    public static StudioDragGuide AtSourceTime(StudioEditorModel? model, double sourceTime) =>
        double.IsFinite(sourceTime) ? new(sourceTime, model?.GetProjectTime(sourceTime)) : default;

    /// <summary>
    /// A guide at a project time. The lanes only show it while that time plays from the selected
    /// clip; a single recording's project time is its output time.
    /// </summary>
    public static StudioDragGuide AtProjectTime(StudioEditorModel? model, double projectTime)
    {
        if (!double.IsFinite(projectTime)) return default;
        double? source = model is null ? null
            : model.TimelineMap is null
                ? projectTime >= 0 && projectTime <= model.OutputDuration ? model.GetSourceTime(projectTime) : null
                : model.GetSelectedClipSourceTime(projectTime);
        return new(source, projectTime);
    }
}
