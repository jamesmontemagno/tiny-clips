using TinyClips.Core.Studio;

namespace TinyClips.App.Models.Studio;

internal static class StudioProjectDisplay
{
    public static string Name(string? name) =>
        string.IsNullOrWhiteSpace(name) ? AppText.Get("MenuUntitledRecording") : name.Trim();

    public static string? DeletionNote(StudioProjectSummary project)
    {
        var notes = new List<string>();
        if (project.TakeOf is { } take)
            notes.Add(AppText.Format("ProjectListKeepCopy", Name(take.Name)));
        if (project.TakeCount == 1)
            notes.Add(AppText.Get("ProjectListKeepTake"));
        else if (project.TakeCount > 1)
            notes.Add(AppText.Count("StatsVMKeepTakes", project.TakeCount));
        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    public static string OpenFailure(Exception failure) => AppText.Format("ProjectUIOpenFailure", Reason(failure));

    public static string SaveFailure(Exception failure) => AppText.Format("ProjectUISaveFailure", Reason(failure));

    private static string Reason(Exception failure)
    {
        if (failure is not StudioProjectFolderException folder)
            return string.IsNullOrWhiteSpace(failure.Message) ? AppText.Get("FolderUnknown") : failure.Message.Trim();

        return folder.Problem switch
        {
            StudioProjectFolderProblem.ExternalSource => AppText.Get("FolderExternal"),
            StudioProjectFolderProblem.MissingFile when folder.FileName is { } name => AppText.Format("FolderMissing", name),
            StudioProjectFolderProblem.DestinationExists => AppText.Get("FolderExists"),
            StudioProjectFolderProblem.DestinationHasOtherFiles when folder.FileName is { } name => AppText.Format("FolderOtherFiles", name),
            StudioProjectFolderProblem.NotAProjectFile => AppText.Get("FolderChooseProject"),
            StudioProjectFolderProblem.FileOutsideFolder when folder.Property is { } property => AppText.Format("FolderOutside", property),
            StudioProjectFolderProblem.NewerVersion => AppText.Get("FolderNewerVersion"),
            StudioProjectFolderProblem.Unreadable => AppText.Get("FolderUnreadable"),
            _ => folder.Message,
        };
    }
}
