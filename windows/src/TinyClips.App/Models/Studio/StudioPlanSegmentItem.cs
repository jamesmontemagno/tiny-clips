using TinyClips.Core.Studio;

namespace TinyClips.App.Models.Studio;

/// <summary>A take of a plan segment, as the plan pane lists it.</summary>
public sealed record StudioPlanTakeItem(string SegmentId, string Id, string Name, DateTimeOffset CreatedAt, StudioTakeOrigin Origin, bool IsActive)
{
    /// <summary>"Recorded 5/12/2025 3:04 PM", or "Imported …".</summary>
    public string Detail => Origin == StudioTakeOrigin.Recorded
        ? AppText.Format("PlanUIRecordedAt", CreatedAt.ToLocalTime().ToString("g"))
        : AppText.Format("PlanUIImportedAt", CreatedAt.ToLocalTime().ToString("g"));

    /// <summary>"Take 2, recorded 5/12/2025 3:04 PM, playing".</summary>
    public string AccessibleName => IsActive
        ? AppText.Format("PlanUIPlaying", Name, Detail)
        : AppText.Format("PlanUITakeName", Name, Detail);

    public override string ToString() => AccessibleName;
}

/// <summary>
/// A segment of the plan, as the plan pane lists it. Two items are equal when they say the same,
/// so the pane replaces only the rows that changed and the focus stays where it was.
/// </summary>
public sealed record StudioPlanSegmentItem(
    string Id,
    int Number,
    int Count,
    string Title,
    StudioSegmentStatus Status,
    IReadOnlyList<StudioPlanTakeItem> Takes)
{
    // Record, Accept, Next (a skipped segment is passed over), Cancel (left out of the video).
    private const string ToRecordGlyph = "\uE7C8";
    private const string RecordedGlyph = "\uE73E";
    private const string SkippedGlyph = "\uE893";
    private const string ExcludedGlyph = "\uE711";

    public static StudioPlanSegmentItem From(StudioPlanSegment segment, int index, int count) => new(
        segment.Id,
        index + 1,
        count,
        string.IsNullOrWhiteSpace(segment.Title) ? AppText.Get("PlanUIUntitled") : segment.Title,
        segment.Status,
        segment.Takes
            .OrderByDescending(take => take.CreatedAt)
            .Select(take => new StudioPlanTakeItem(segment.Id, take.Id, take.Name, take.CreatedAt, take.Origin, take.Id == segment.ActiveTakeId))
            .ToArray());

    public bool Equals(StudioPlanSegmentItem? other) =>
        other is not null
        && Id == other.Id
        && Number == other.Number
        && Count == other.Count
        && Title == other.Title
        && Status == other.Status
        && Takes.SequenceEqual(other.Takes);

    public override int GetHashCode() => HashCode.Combine(Id, Number, Count, Title, Status, Takes.Count);

    public string NumberText => Number.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public string StatusText => GetStatusText(Status);

    public string StatusGlyph => Status switch
    {
        StudioSegmentStatus.Recorded => RecordedGlyph,
        StudioSegmentStatus.Skipped => SkippedGlyph,
        StudioSegmentStatus.Excluded => ExcludedGlyph,
        _ => ToRecordGlyph,
    };

    public bool IsOpen => Status == StudioSegmentStatus.NotRecorded;

    public bool HasTakes => Takes.Count > 0;

    public string TakeCountText => Takes.Count == 0 ? AppText.Get("PlanUINoTakes") : AppText.Count("PlanUITakes", Takes.Count);

    /// <summary>"Recorded · 2 takes".</summary>
    public string Detail => $"{StatusText} · {TakeCountText}";

    /// <summary>"Segment 2 of 5: Walkthrough, to record, no takes".</summary>
    public string AccessibleName => AppText.Format("PlanUIRow", Number, Count, Title, StatusText, TakeCountText);

    public string AutomationId => "StudioPlanSegment_" + Id;

    // A list item with no name of its own is read by what its item says.
    public override string ToString() => AccessibleName;

    public static string GetStatusText(StudioSegmentStatus status) => status switch
    {
        StudioSegmentStatus.Recorded => AppText.Get("PlanUIRecorded"),
        StudioSegmentStatus.Skipped => AppText.Get("PlanUISkipped"),
        StudioSegmentStatus.Excluded => AppText.Get("PlanUIExcluded"),
        _ => AppText.Get("PlanUIToRecord"),
    };
}

/// <summary>What came of a template operation started from the plan pane.</summary>
public enum StudioPlanTemplateOutcomeKind
{
    Done,

    /// <summary>A template with that name is there already; the same call with replace would overwrite it.</summary>
    Exists,

    Failed,
}

/// <summary>What came of a template operation: whether it worked, a sentence for the user, and the template it was about.</summary>
public sealed record StudioPlanTemplateOutcome(StudioPlanTemplateOutcomeKind Kind, string Message, string? TemplateId = null)
{
    public bool Succeeded => Kind == StudioPlanTemplateOutcomeKind.Done;

    public static StudioPlanTemplateOutcome Done(string message, string? templateId = null) => new(StudioPlanTemplateOutcomeKind.Done, message, templateId);

    public static StudioPlanTemplateOutcome Failed(string message) => new(StudioPlanTemplateOutcomeKind.Failed, message);
}
