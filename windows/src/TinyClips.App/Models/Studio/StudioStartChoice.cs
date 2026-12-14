using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Models.Studio;

/// <summary>What the Studio start chooser can begin.</summary>
public enum StudioStartChoiceKind
{
    /// <summary>Today's Studio recording: the capture picker, then the recording, then Studio.</summary>
    RecordNow,

    /// <summary>A blank plan-only project, opened in Studio on its first segment.</summary>
    PlanBlank,

    /// <summary>A plan-only project made from the template whose id is <see cref="StudioStartChoice.Value"/>.</summary>
    Template,

    /// <summary>The planned project whose id is <see cref="StudioStartChoice.Value"/>, opened on its next open segment.</summary>
    Continue,

    /// <summary>The saved Studio project whose <c>.tinyclips</c> file is <see cref="StudioStartChoice.Value"/>.</summary>
    OpenFile,
}

/// <summary>A choice made in the Studio start chooser.</summary>
/// <param name="Notice">Something to tell the user once the choice is carried out, such as the values an imported template didn't recognize.</param>
public sealed record StudioStartChoice(StudioStartChoiceKind Kind, string? Value = null, string? Notice = null)
{
    public static StudioStartChoice RecordNow { get; } = new(StudioStartChoiceKind.RecordNow);

    public static StudioStartChoice PlanBlank { get; } = new(StudioStartChoiceKind.PlanBlank);

    public static StudioStartChoice FromTemplate(string templateId, string? notice = null) => new(StudioStartChoiceKind.Template, templateId, notice);

    public static StudioStartChoice ContinuePlan(string projectId) => new(StudioStartChoiceKind.Continue, projectId);

    public static StudioStartChoice OpenFile(string path) => new(StudioStartChoiceKind.OpenFile, path);
}

/// <summary>
/// How the chooser closed: the choice, or null when it was cancelled, and whether "Don't ask
/// again" was ticked. A cancelled chooser changes nothing, the setting included.
/// </summary>
public sealed record StudioStartResult(StudioStartChoice? Choice, bool DontAskAgain)
{
    public static StudioStartResult Cancelled { get; } = new(null, false);
}

/// <summary>A template the chooser offers. Only templates that can be read are offered.</summary>
public sealed record StudioStartTemplateItem(string Id, string Name, string? Description, int SegmentCount, bool IsBuiltIn)
{
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    /// <summary>"Built-in · 4 segments", or "4 segments" for one of the user's own.</summary>
    public string Detail => IsBuiltIn ? $"Built-in · {Segments(SegmentCount)}" : Segments(SegmentCount);

    public string AutomationId => "StudioStartTemplate_" + Id.Replace(':', '_');

    /// <summary>What a screen reader reads for the item: the name, then whether it is built in and how many segments it has.</summary>
    public string AccessibleName => IsBuiltIn
        ? $"{Name}, built-in template, {Segments(SegmentCount)}"
        : $"{Name}, your template, {Segments(SegmentCount)}";

    // A list item with no name of its own is read by what its item says.
    public override string ToString() => AccessibleName;

    internal static string Segments(int count) => count == 1 ? "1 segment" : $"{count} segments";
}

/// <summary>A planned project the chooser offers to continue.</summary>
public sealed record StudioStartPlanItem(string ProjectId, string Name, int OpenSegmentCount, DateTimeOffset LastUsedAt)
{
    public static StudioStartPlanItem From(StudioProjectSummary summary) =>
        new(summary.Id, StudioEditorText.GetClipName(summary.Name), summary.OpenSegmentCount, summary.LastUsedAt);

    /// <summary>"2 segments to record · 5/12/2025".</summary>
    public string Detail => $"{ToRecord} · {LastUsedAt.ToLocalTime():d}";

    public string AutomationId => "StudioStartPlan_" + ProjectId;

    public string AccessibleName => $"{Name}, {ToRecord}, last worked on {LastUsedAt.ToLocalTime():d}";

    public override string ToString() => AccessibleName;

    private string ToRecord => OpenSegmentCount == 1 ? "1 segment to record" : $"{OpenSegmentCount} segments to record";
}
