using TinyClips.App.Models.Studio;
using TinyClips.Core.Studio;

namespace TinyClips.App.Views.ClipsLibrary;

public sealed record StudioLibraryRow(
    string Name, string Detail, string ProjectId, string DatedName, bool CanOpen, string? DeleteNote = null)
{
    public string OpenAutomationName => AppText.Format("ExtraPrefOpenDraftLabel", DatedName);
    public string FolderAutomationName => AppText.Format("ProjectListFolderName", DatedName);
    public string DeleteAutomationName => AppText.Format("ProjectListDeleteName", DatedName);
    public string OpenAutomationId => $"OpenStudioProject-{ProjectId}";
    public string AutomationName => AppText.Format("StudioSpeechWarning", Name, Detail);

    // Show in Library can still search for the store's fallback name for an untitled take.
    private string? SearchAlias { get; init; }

    internal static StudioLibraryRow[] FromListing(StudioProjectListing listing)
    {
        var readable = StudioProjectSummary.LibraryProjects(listing.Summaries, "").Select(project =>
        {
            var name = StudioProjectDisplay.Name(project.Name);
            var date = project.LastUsedAt.LocalDateTime.ToString("g");
            var kind = project switch
            {
                { ExportMissing: true } => AppText.Get("ProjectListMissingExport"),
                { IsDraft: false } => AppText.Get("StudioProject.Text"),
                { IsPlanned: true } => AppText.Get("ProjectListPlanned"),
                { TakeOf: { } take } => AppText.Format("ProjectListTakeFor", StudioProjectDisplay.Name(take.Name)),
                _ => AppText.Get("ProjectListDraft"),
            };
            var detail = $"{kind} · {date}";
            if (!project.SourceExists) detail += " · " + AppText.Get("ProjectListMissingRecording");
            return new StudioLibraryRow(name, detail, project.Id, AppText.Format("PickerAccessibleDetails", name, date), true,
                StudioProjectDisplay.DeletionNote(project))
            {
                SearchAlias = string.IsNullOrWhiteSpace(project.Name) ? project.LibraryName : null,
            };
        });
        var unreadable = listing.Unreadable.OrderByDescending(project => project.CreatedAt).Select(project =>
        {
            var name = AppText.Get("ProjectListUnreadable");
            var date = project.CreatedAt.LocalDateTime.ToString("g");
            return new StudioLibraryRow(name, AppText.Format("ProjectListUnreadableDetail", date),
                project.Id, AppText.Format("PickerAccessibleDetails", name, date), false);
        });
        return [.. readable, .. unreadable];
    }

    internal static StudioLibraryRow[] Matching(StudioLibraryRow[] rows, string search)
    {
        var query = search.Trim();
        return query.Length == 0 ? rows : rows.Where(row =>
            row.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || row.SearchAlias?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true).ToArray();
    }
}
