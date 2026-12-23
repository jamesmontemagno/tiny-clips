using System.Text.Json;

namespace TinyClips.Core.Studio;

// Planned projects (section 17 of the format): a storyboard that starts with nothing recorded, and
// the one edit to a plan that deletes media, which is why it is published here and not by a save.
public sealed partial class StudioProjectStore
{
    public const string UntitledPlanName = "Untitled plan";

    public StudioProject CreatePlannedProject(string name, StudioPlanTemplate? template, string appVersion)
    {
        lock (_sync)
        {
            var now = _timeProvider.GetUtcNow().ToUniversalTime();
            var project = new StudioProject
            {
                // Like a new recording, a new plan starts at v4, so captions or image annotations never upgrade it.
                SchemaVersion = 4,
                Id = Guid.NewGuid().ToString("D"),
                Name = string.IsNullOrWhiteSpace(name) ? template?.Name ?? UntitledPlanName : name.Trim(),
                CreatedAt = now,
                ModifiedAt = now,
                LastOpenedAt = now,
                App = new StudioAppInfo { Platform = "windows", Version = appVersion ?? string.Empty },
                Canvas = new StudioCanvas { Size = StudioCanvasDimensions.FullHD },
                // Nothing is recorded yet: the root sources are a placeholder until the first take lands.
                Sources = new StudioSources { Camera = null, Events = null },
                MediaSources = [],
                Timeline = new StudioTimeline { Clips = [] },
                Plan = new StudioPlan { Segments = [] },
                Scenes = [new StudioScene { Layout = StudioLayout.Screen }],
            };
            // A blank plan starts with one segment to write, so there is something to fill in.
            project = template is null
                ? StudioPlanEditing.AddSegments(project, [new StudioSegmentDetails()], null, out _)
                : StudioPlanEditing.ApplyTemplate(project, template, null, out _);
            SaveProjectFile(ProjectDirectory(project.Id), project);
            _exportIndexLoaded = false;
            return project;
        }
    }

    public StudioProject CommitMediaRemoval(StudioProject expected, StudioProject proposal)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(proposal);
        if (proposal.Id != expected.Id || proposal.SchemaVersion < 2 || expected.SchemaVersion < 2)
            throw new StudioProjectInvalidException("Media can only be removed from the timeline project it belongs to.");

        // Only media the expected project already has may stay; nothing new is published here.
        var kept = (expected.MediaSources ?? []).ToDictionary(source => source.Id, StringComparer.Ordinal);
        if ((proposal.MediaSources ?? []).Any(source => !kept.TryGetValue(source.Id, out var before)
            || JsonSerializer.Serialize(source, StudioJsonContext.Default.StudioMediaSource)
                != JsonSerializer.Serialize(before, StudioJsonContext.Default.StudioMediaSource)))
        {
            throw new StudioProjectInvalidException("Removing media cannot add or change the recordings that stay.");
        }

        RequireSameNarrationSources(expected, proposal);
        var allowed = StudioProjectDestination.OwnedFiles(expected);

        lock (_sync)
        {
            if (_projectUseCounts.ContainsKey(expected.Id))
                throw new StudioProjectInUseException("The project is being used by another operation. Try deleting the take again when it finishes.");

            var directory = ProjectDirectory(expected.Id);
            using var reader = new StreamReader(new MemoryStream(ReadTimelineManifest(expected.Id), writable: false));
            var onDisk = StudioProjectJson.ReadProject(reader.ReadToEnd()) with { Id = expected.Id };
            if (StudioProjectJson.WriteProject(onDisk) != StudioProjectJson.WriteProject(expected))
                throw new StudioProjectStaleException();

            // Legacy implicit events belong to the old root, not a promoted take.
            var sameRoot = string.Equals(expected.Sources.Screen.File, proposal.Sources.Screen.File,
                StringComparison.OrdinalIgnoreCase);
            var remaining = StudioProjectDestination.OwnedFiles(proposal,
                includeImplicitEvents: File.Exists(Path.Combine(directory, EventsFileName))
                    && (sameRoot || !allowed.Contains(EventsFileName)));
            if (!remaining.IsSubsetOf(allowed))
                throw new StudioProjectInvalidException("The proposal names media that is not in the project.");

            var updated = CloneProject(proposal) with { ModifiedAt = _timeProvider.GetUtcNow().ToUniversalTime() };
            _ = StudioProjectMedia.Files(updated, directory, directory);
            AtomicWrite(Path.Combine(directory, ProjectFileName), StudioProjectJson.WriteProject(updated));
            _exportIndexLoaded = false;

            // The manifest no longer names them, so a file that cannot be deleted now is only left over.
            foreach (var name in allowed.Where(file => !remaining.Contains(file)))
            {
                try
                {
                    StudioProjectMedia.ValidateName(name, "source");
                    var path = Path.Combine(directory, name);
                    if (File.Exists(path) && !StudioProjectFolder.IsLink(path)) File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StudioProjectInvalidException
                    or StudioProjectFolderException or ArgumentException)
                {
                }
            }

            return updated;
        }
    }
}
