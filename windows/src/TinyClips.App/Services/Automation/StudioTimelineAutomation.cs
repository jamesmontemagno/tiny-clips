using System.IO;
using System.Text.Json.Nodes;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Automation;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App;

internal sealed class StudioTimelineAutomation(
    IStudioProjectStore store, Func<string, StudioViewModel?> editorFor,
    Func<string, string> resolveImportPath, Action<TimelineRequest> checkAccess,
    Func<string, StudioPlanTemplate>? templateFor = null, Func<string, StudioStyle>? styleFor = null,
    Func<string, StudioOverlaySourceKind, string>? resolveAnnotationMediaPath = null)
{
    private StudioProject CheckedTimelineProject(TimelineRequest request)
    {
        checkAccess(request);
        var project = ReadProject(request.ProjectId, store, editorFor(request.ProjectId));
        AutomationStudioTimeline.CheckRevision(project, request.Parameters);
        return project;
    }

    internal void ValidateRecordingStart(TimelineRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var project = CheckedTimelineProject(request);
        _ = AutomationStudioTimeline.InsertionTime(project, request.Parameters);
        if (request.Command == "studio.plan.segment.record")
            _ = AutomationStudioPlan.RequireSegment(project, request.RequiredString("segmentId"));
        if (editorFor(request.ProjectId) is { IsReadyForTimelineChange: false })
            throw new AutomationException(AutomationErrorCodes.Busy, "The Studio editor is busy.");
    }

    /// <summary>The segment a studio.plan.segment.record take is for: its recording intent and script shape the take.</summary>
    internal StudioPlanSegment PlannedSegment(TimelineRequest request)
    {
        checkAccess(request);
        var project = ReadProject(request.ProjectId, store, editorFor(request.ProjectId));
        return AutomationStudioPlan.RequireSegment(project, request.RequiredString("segmentId"));
    }

    internal async Task<JsonNode> ExecuteAsync(TimelineRequest request, string? recordingId, CancellationToken cancellationToken)
    {
        var id = request.ProjectId;
        var command = request.Command;
        if (command == AutomationStudioAnnotationMedia.Command)
            return await AddAnnotationMediaAsync(request, cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (command is "studio.timeline.get" or "studio.plan.get" or "studio.plan.next" or AutomationStudioHighlights.ListCommand)
            {
                checkAccess(request);
                var project = ReadProject(id, store, editorFor(id));
                return command switch
                {
                    "studio.plan.get" => AutomationStudioPlan.Describe(project),
                    "studio.plan.next" => AutomationStudioPlan.DescribeNext(project),
                    AutomationStudioHighlights.ListCommand => AutomationStudioHighlights.Describe(project),
                    _ => AutomationStudioTimeline.Describe(project, store.GetPaths(project)),
                };
            }

            var parameters = request.Parameters;
            if (command == "studio.plan.create")
            {
                // Without a projectId a new project is created elsewhere; planning an existing one needs its tokens.
                if (!parameters.ContainsKey("expectedModifiedAt") || !parameters.ContainsKey("expectedRevision"))
                    throw Invalid("expectedModifiedAt and expectedRevision are required with projectId.");
                if (parameters.ContainsKey("name") || parameters.ContainsKey("templateId"))
                    throw Invalid("name and templateId can't be used with projectId.");
            }
            var current = CheckedTimelineProject(request);
            var removesMedia = command == "studio.plan.take.delete";
            using var projectUse = removesMedia ? null : store.AcquireProjectUse(id);
            var time = AutomationStudioTimeline.InsertionTime(current, parameters);
            var isPlan = command.StartsWith("studio.plan.", StringComparison.Ordinal);
            var landsTake = command is "studio.plan.segment.import" or "studio.plan.segment.record";
            var addingMedia = landsTake || command is "studio.timeline.import" or "studio.timeline.record";
            string? segmentId = null, takeId = null, landedTakeId = null;
            if (landsTake || removesMedia || command == "studio.plan.take.select")
            {
                segmentId = request.RequiredString("segmentId");
                var segment = AutomationStudioPlan.RequireSegment(current, segmentId);
                if (!landsTake) AutomationStudioPlan.RequireTake(segment, takeId = request.RequiredString("takeId"));
            }
            string[] addedSegmentIds = [], removedSourceIds = [];
            AutomationStyleApplyOutcome? styleOutcome = null;
            string? highlightId = null, highlightSegmentId = null;
            StudioProject Edit(StudioProject project)
            {
                if (command == AutomationStudioHighlights.SetCommand)
                {
                    var set = AutomationStudioHighlights.Set(project, parameters, out var setId, out highlightSegmentId);
                    highlightId = setId;
                    return set;
                }
                if (command == AutomationStudioHighlights.DeleteCommand)
                {
                    var removed = AutomationStudioHighlights.Delete(project, parameters, out var removedId, out highlightSegmentId);
                    highlightId = removedId;
                    return removed;
                }
                if (command == "studio.project.edit")
                {
                    return PatchProject(project, parameters["patch"]!.AsObject());
                }
                if (command == "studio.style.apply")
                {
                    styleOutcome = AutomationStudioStyles.Apply(project,
                        (styleFor ?? throw new InvalidOperationException("Studio styles are not available."))(request.RequiredString("styleId")),
                        AutomationStudioStyles.ParseSections(parameters["sections"]));
                    return styleOutcome.Project;
                }
                if (command == "studio.plan.create")
                    return StudioPlanEditing.CreatePlan(StudioTimelineEditing.ToTimelineProject(project));
                if (command == "studio.plan.take.select")
                    return StudioPlanEditing.SelectTake(project, segmentId!, takeId!);
                if (command != "studio.plan.edit")
                    return AutomationStudioTimeline.Edit(command, project, parameters);
                var edited = AutomationStudioPlan.ApplyOps(project, parameters["ops"],
                    templateFor ?? throw new InvalidOperationException("Plan templates are not available."), out var added);
                addedSegmentIds = added;
                return edited;
            }
            JsonObject Result(StudioProject saved)
            {
                if (command == "studio.style.apply") return AutomationStudioStyles.ApplyResult(saved, styleOutcome!);
                if (command == AutomationStudioHighlights.SetCommand)
                    return AutomationStudioHighlights.SetResult(saved, highlightId!, highlightSegmentId);
                if (command == AutomationStudioHighlights.DeleteCommand)
                    return AutomationStudioHighlights.DeleteResult(saved, highlightId!, highlightSegmentId);
                if (!isPlan) return ProjectResult(saved);
                var plan = AutomationStudioPlan.Describe(saved);
                if (command == "studio.plan.create") plan["created"] = false;
                else if (command == "studio.plan.edit") plan["addedSegmentIds"] = AutomationStudioPlan.Strings(addedSegmentIds);
                else if (removesMedia) plan["removedSourceIds"] = AutomationStudioPlan.Strings(removedSourceIds);
                else if (landsTake) plan["takeId"] = landedTakeId;
                return plan;
            }
            var editor = editorFor(id);
            if (!addingMedia && !removesMedia)
            {
                var checkedEdit = Edit(current);
                if (ReferenceEquals(current, checkedEdit)) return Result(current);
                // Legacy whole-clip gain and mute need neither a migration nor a copy of an external video.
                if (command == "studio.timeline.audio" && current.SchemaVersion == 1 && checkedEdit.SchemaVersion == 2)
                {
                    var updated = current with { Audio = checkedEdit.Timeline!.Clips[0].Audio! };
                    _ = CheckedTimelineProject(request);
                    if (editor is null) return Result(store.Save(updated, StudioEditableState.From(current)));
                    if (!editor.ApplyAutomationProject(updated, current.ModifiedAt)) throw EditorNotReady();
                    return Result(store.Load(id));
                }
            }

            var start = editor?.BeginTimelineChange();
            if (start is { Succeeded: false })
                throw EditorFailure(start.Failure, start.Message);
            using var lease = start?.Lease;
            if (lease is not null)
            {
                // Flushing the exact edit the client saw can advance modifiedAt, but must not
                // silently accept different edits or new bookkeeping along with that timestamp.
                var flushed = lease.BaseProject;
                if (AutomationStudioTimeline.Revision(flushed with { ModifiedAt = current.ModifiedAt })
                    != AutomationStudioTimeline.Revision(current))
                    throw TimelineConflict("The Studio project changed while flushing the editor.");
                current = flushed;
            }
            var revision = AutomationStudioTimeline.Revision(current);

            if (removesMedia)
            {
                var removal = StudioPlanEditing.DeleteTake(current, segmentId!, takeId!, out removedSourceIds);
                StudioProject CommitRemoval(StudioProject project)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    checkAccess(request);
                    if (AutomationStudioTimeline.Revision(ReadProject(id, store, editor)) != revision)
                        throw TimelineConflict("The Studio project changed before the take could be deleted.");
                    return ((IStudioTimelineMediaStore)store).CommitMediaRemoval(current, project);
                }
                if (!ReferenceEquals(editor, editorFor(id)))
                    throw TimelineConflict("The Studio editor opened or closed while preparing the edit.");
                return Result(editor is null ? CommitRemoval(removal)
                    : Saved(editor.CommitMediaRemoval(lease!, removal, CommitRemoval, StudioPlanEditing.FirstRunClipId(removal, segmentId!))));
            }
            var imports = new List<StudioTimelineImport>();
            Action? revalidateSource = null;
            if (recordingId is not null)
            {
                var recording = ReadProject(recordingId, store, editorFor(recordingId));
                if (StudioTimelineProjection.SingleRecording(recording) is null)
                    throw TimelineConflict("The finished recording is no longer a single take.");
                imports.Add(new StudioTimelineImport(store.GetPaths(recording).ScreenPath, recording, IsRecordedTake: true));
                var takeRevision = AutomationStudioTimeline.Revision(recording);
                revalidateSource = () =>
                {
                    if (AutomationStudioTimeline.Revision(ReadProject(recordingId, store, editorFor(recordingId))) != takeRevision)
                        throw TimelineConflict("The finished take changed before insertion.");
                };
            }
            else if (addingMedia)
            {
                var path = request.RequiredString("path");
                var resolved = resolveImportPath(path);
                var identity = StudioMediaFileIdentity.Capture(resolved);
                string? LinkedProjectId() => parameters["mode"]?.GetValue<string>() == "file" ? null
                    : store.FindProjectIdByExportPath(path) ?? store.FindProjectIdByExportPath(resolved);
                var linkedId = LinkedProjectId();
                StudioProject ReadLinked(string sourceId)
                {
                    var sourceEditor = editorFor(sourceId);
                    return sourceEditor is null ? ReadProject(sourceId, store, null)
                        : sourceEditor.SnapshotForTimelineImport() ?? throw EditorNotReady();
                }
                var linked = linkedId is null ? null : ReadLinked(linkedId);
                if (linked is not null && StudioTimelineProjection.SingleRecording(linked) is null)
                    throw new AutomationException(AutomationErrorCodes.NotSupported,
                        "The linked project is not a single recording. Use mode=file to import its rendered video.");
                var linkedRevision = linked is null ? null : AutomationStudioTimeline.Revision(linked);
                imports.Add(new StudioTimelineImport(resolved, linked, identity));
                revalidateSource = () =>
                {
                    if (!StringComparer.OrdinalIgnoreCase.Equals(resolved, resolveImportPath(path))
                        || identity != StudioMediaFileIdentity.Capture(resolved) || LinkedProjectId() != linkedId
                        || (linkedId is not null && AutomationStudioTimeline.Revision(ReadLinked(linkedId)) != linkedRevision))
                        throw TimelineConflict("The Library source changed while importing.");
                };
            }

            using var prepared = await ((IStudioTimelineMediaStore)store).StageTimelineAsync(current, imports, cancellationToken);
            var proposal = addingMedia ? prepared.ProposedProject : Edit(prepared.BaseProject);
            var selectClipId = prepared.ImportedClips.FirstOrDefault()?.Id;
            var now = DateTimeOffset.UtcNow;
            if (landsTake)
            {
                proposal = StudioPlanEditing.LandTake(StudioPlanEditing.WithoutStagedClips(prepared), segmentId!, prepared.ImportedClips,
                    recordingId is null ? StudioTakeOrigin.Imported : StudioTakeOrigin.Recorded, now, out var landed);
                landedTakeId = landed;
                selectClipId = StudioPlanEditing.FirstRunClipId(proposal, segmentId!);
            }
            else if (addingMedia && proposal.Plan is not null)
            {
                // A planned timeline places each new clip as a recorded segment of its own, between segments.
                var basis = StudioPlanEditing.WithoutStagedClips(prepared);
                var index = time is null ? basis.Timeline!.Clips.Length : StudioPlanEditing.InsertionIndexAtProjectTime(basis, time.Value);
                proposal = StudioPlanEditing.PlaceImports(basis, prepared.ImportedClips, index, now);
            }
            else if (addingMedia && time is not null)
            {
                proposal = proposal with { Timeline = AutomationStudioTimeline.Insert(
                    prepared.BaseProject.Timeline!, prepared.ImportedClips.Single(), proposal.MediaSources!, time) };
            }

            StudioProject Commit(StudioProject project)
            {
                cancellationToken.ThrowIfCancellationRequested();
                checkAccess(request);
                if (AutomationStudioTimeline.Revision(ReadProject(id, store, editor)) != revision)
                    throw TimelineConflict("The Studio project changed before the edit could be saved.");
                revalidateSource?.Invoke();
                return prepared.Commit(project, cancellationToken);
            }

            if (!ReferenceEquals(editor, editorFor(id)))
                throw TimelineConflict("The Studio editor opened or closed while preparing the edit.");
            if (editor is null) return Result(Commit(proposal));
            return Result(Saved(editor.CommitTimelineChange(lease!, proposal, Commit, selectClipId)));
        }
        catch (Exception ex) when (ex is StudioProjectStaleException or StudioMediaFileChangedException or StudioProjectInUseException)
        {
            throw TimelineConflict(ex.Message);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException
            or StudioProjectFolderException { Problem: StudioProjectFolderProblem.MissingFile })
        {
            throw new AutomationException(AutomationErrorCodes.NotFound, ex.Message);
        }
        catch (Exception ex) when (ex is StudioProjectInvalidException or StudioProjectFolderException or ArgumentException)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
        }
    }

    // Copies the file into the project only after the request, the clip and the file's place are
    // checked, and publishes it with the annotation as one edit: one undo step in an open editor.
    private async Task<JsonNode> AddAnnotationMediaAsync(TimelineRequest request, CancellationToken cancellationToken)
    {
        const string changedFile = "The file changed while it was being added. Try again.";
        var id = request.ProjectId;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = CheckedTimelineProject(request);
            var media = AutomationStudioAnnotationMedia.Parse(current, request.Parameters);
            if (store is not StudioProjectStore projects || resolveAnnotationMediaPath is null)
                throw new AutomationException(AutomationErrorCodes.NotSupported, "Studio can't add images or videos here.");
            using var projectUse = store.AcquireProjectUse(id);
            var editor = editorFor(id);
            var start = editor?.BeginTimelineChange();
            if (start is { Succeeded: false })
                throw EditorFailure(start.Failure, start.Message);
            using var lease = start?.Lease;
            if (lease is not null)
            {
                var flushed = lease.BaseProject;
                if (AutomationStudioTimeline.Revision(flushed with { ModifiedAt = current.ModifiedAt })
                    != AutomationStudioTimeline.Revision(current))
                    throw TimelineConflict("The Studio project changed while flushing the editor.");
                current = flushed;
            }
            var revision = AutomationStudioTimeline.Revision(current);
            var resolved = resolveAnnotationMediaPath(media.Path, media.Kind);
            var identity = StudioMediaFileIdentity.Capture(resolved);

            using var prepared = await projects.StageAnnotationMediaAsync(current, resolved, media.Kind, identity, cancellationToken);
            var (proposal, annotation) = AutomationStudioAnnotationMedia.Build(prepared.Edit.BaseProject, media, prepared.Source);
            StudioProject Commit(StudioProject project)
            {
                cancellationToken.ThrowIfCancellationRequested();
                checkAccess(request);
                if (AutomationStudioTimeline.Revision(ReadProject(id, store, editor)) != revision)
                    throw TimelineConflict("The Studio project changed before the edit could be saved.");
                if (!StringComparer.OrdinalIgnoreCase.Equals(resolved, resolveAnnotationMediaPath(media.Path, media.Kind))
                    || identity != StudioMediaFileIdentity.Capture(resolved))
                    throw TimelineConflict(changedFile);
                return prepared.Edit.Commit(project, cancellationToken);
            }

            if (!ReferenceEquals(editor, editorFor(id)))
                throw TimelineConflict("The Studio editor opened or closed while preparing the edit.");
            var saved = editor is null ? Commit(proposal)
                : Saved(editor.CommitTimelineChange(lease!, proposal, Commit, media.ClipId));
            return AutomationStudioAnnotationMedia.Result(saved, media, annotation);
        }
        catch (StudioMediaFileChangedException)
        {
            throw TimelineConflict(changedFile);
        }
        catch (Exception ex) when (ex is StudioProjectStaleException or StudioProjectInUseException)
        {
            throw TimelineConflict(ex.Message);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException
            or StudioProjectFolderException { Problem: StudioProjectFolderProblem.MissingFile })
        {
            throw new AutomationException(AutomationErrorCodes.NotFound, "The file is no longer available.");
        }
        catch (Exception ex) when (ex is InvalidDataException or StudioProjectInvalidException or StudioProjectFolderException
            or ArgumentException)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
        }
    }

    private static AutomationException TimelineConflict(string message) => new(AutomationErrorCodes.Conflict, message);

    private static AutomationException Invalid(string message) => new(AutomationErrorCodes.InvalidParams, message);

    private static StudioProject Saved(StudioTimelineChangeOutcome result)
    {
        if (!result.Succeeded)
        {
            if (result.Manifest is not null)
                throw new AutomationException(AutomationErrorCodes.Internal, result.Message);
            throw EditorFailure(result.Failure, result.Message);
        }
        return result.Manifest ?? throw new InvalidOperationException("The Studio editor did not return the saved timeline.");
    }

    private static AutomationException EditorNotReady() =>
        new(AutomationErrorCodes.Busy, "The Studio project is not ready for agent control.");

    private static AutomationException EditorFailure(StudioTimelineChangeFailure failure, string message) =>
        new(failure switch
        {
            StudioTimelineChangeFailure.NotReady => AutomationErrorCodes.Busy,
            StudioTimelineChangeFailure.StaleDisk or StudioTimelineChangeFailure.StaleLease
                or StudioTimelineChangeFailure.Closed or StudioTimelineChangeFailure.WrongProject => AutomationErrorCodes.Conflict,
            StudioTimelineChangeFailure.Invalid => AutomationErrorCodes.InvalidParams,
            _ => AutomationErrorCodes.Internal,
        }, message);

    internal static JsonObject ProjectResult(StudioProject project) =>
        new() { ["project"] = ProjectNode(project), ["revision"] = AutomationStudioTimeline.Revision(project) };

    internal static StudioProject RequireRecording(StudioProject project) =>
        StudioTimelineProjection.SingleRecording(project) ?? throw new AutomationException(AutomationErrorCodes.NotSupported,
            "This command works on a single recording, not an assembled timeline.");

    // A fresh recording still exposes its current source settings at the top level. Never hash
    // or save this view: the manifest owns the timeline, its defaults and the revision.
    internal static JsonObject ProjectNode(StudioProject project)
    {
        if (project.SchemaVersion >= 2 && StudioTimelineProjection.SingleRecording(project) is { } recording)
            project = recording with
            {
                SchemaVersion = project.SchemaVersion, MediaSources = project.MediaSources, Timeline = project.Timeline,
                Highlights = project.Highlights,
            };
        return JsonNode.Parse(StudioProjectJson.WriteProject(project))!.AsObject();
    }

    internal static JsonObject SuggestZooms(StudioProject project, IStudioProjectStore store)
    {
        var recording = RequireRecording(project);
        var events = project.SchemaVersion == 1 ? store.LoadEvents(project.Id)
            : StudioTimelineProjection.EventsForClip(project, store.GetPaths(recording), project.Timeline!.Clips[0].Id);
        var suggestions = StudioZoomSuggestions.Suggest(recording, events);
        // Written as studio.project.get shows it: the version 1 view can't hold image or video overlays.
        var shown = project.SchemaVersion == 1 ? project with { Zooms = suggestions } : project with
        {
            Timeline = project.Timeline! with { Clips = [project.Timeline.Clips[0] with { Zooms = suggestions }] },
        };
        return new JsonObject
        {
            ["projectId"] = project.Id,
            ["suggestions"] = ProjectNode(shown)["zooms"]?.DeepClone(),
            ["count"] = suggestions.Length,
        };
    }

    internal static StudioProject PatchProject(StudioProject project, JsonObject patch)
    {
        if (patch.Any(item => item.Key is not ("canvas" or "screen" or "camera" or "scenes" or "zooms"
            or "edits" or "audio" or "overlays" or "captions")))
            throw Invalid("patch may contain editable Studio properties only.");
        AutomationStudioTimeline.ValidateAnnotationLenses(patch);
        AutomationStudioTimeline.ValidatePointerEffects(patch);
        AutomationStudioStyles.ValidateMarkDefaults(patch);
        var root = JsonNode.Parse(StudioProjectJson.WriteProject(project))!.AsObject();
        if (project.SchemaVersion == 1 || (patch.Count == 1 && patch["canvas"] is JsonObject))
        {
            MergeEditableFields(patch, root);
            AutomationStudioStyles.ClearEmptyMarkDefaults(patch, root);
        }
        else
        {
            // Merge against effective clip values, including inherited defaults. Only the
            // requested properties become overrides; a canvas change stays project-wide. The
            // version 1 view can't hold an image or video overlay's registry, so a recording with
            // one is merged and checked in the shape studio.project.get returns.
            var recording = RequireRecording(project);
            var local = ProjectNode(project.OverlaySources is { Length: > 0 } ? project : recording);
            MergeEditableFields(patch, local);
            AutomationStudioStyles.ClearEmptyMarkDefaults(patch, local);
            _ = StudioProjectJson.ReadProject(local.ToJsonString());
            var clip = root["timeline"]!["clips"]![0]!.AsObject();
            foreach (var (key, _) in patch)
                (key == "canvas" ? root : clip)[key] = local[key]?.DeepClone();
        }
        return StudioProjectJson.ReadProject(root.ToJsonString());
    }

    internal static StudioProject WithRecordingCaptions(StudioProject project, StudioCaptions captions)
    {
        if (project.SchemaVersion == 1) return project with { Captions = captions };
        _ = RequireRecording(project);
        var timeline = project.Timeline!;
        return project with { Timeline = timeline with { Clips = [timeline.Clips[0] with { Captions = captions }] } };
    }

    internal static StudioProject ReadProject(string id, IStudioProjectStore store, StudioViewModel? editor)
    {
        if (editor is not null)
            return editor.Manifest ?? throw EditorNotReady();
        if (!store.Exists(id)) throw new AutomationException(AutomationErrorCodes.NotFound, $"No Studio project with ID {id}.");
        try { return store.Load(id); }
        catch (DirectoryNotFoundException) { throw new AutomationException(AutomationErrorCodes.NotFound, $"No Studio project with ID {id}."); }
    }

    private static void MergeEditableFields(JsonObject patch, JsonObject target)
    {
        foreach (var (key, value) in patch)
        {
            // A gradient is one paint; an omitted angle resets to Auto rather than inheriting the old angle.
            if (key is not ("strokeGradient" or "fillGradient") && value is JsonObject patchObject && target[key] is JsonObject targetObject)
                MergeEditableFields(patchObject, targetObject);
            else
                target[key] = value?.DeepClone();
        }
    }
}

// A take can outlive the start request. Keep the originating identity, not its token or the identity of the stopper.
internal sealed record TimelineRequest(string Command, string ClientId, string ClientName, JsonObject Parameters)
{
    public string ProjectId => RequiredString("projectId");
    public string RequiredString(string key) => Parameters[key]?.GetValue<string>() is { Length: > 0 } value ? value
        : throw new AutomationException(AutomationErrorCodes.InvalidParams, $"{key} is required.");
    public static TimelineRequest From(AutomationCommandContext context) =>
        new(context.Command.Name, context.Client.Id, context.Client.Name, context.Params);

    public void RequireAccess(bool enabled, AutomationClientStore clients)
    {
        var client = clients.List().FirstOrDefault(candidate => candidate.Id == ClientId);
        var decision = new AutomationPolicy(AutomationContract.Default).Decide(enabled, client?.Scopes, Command);
        // Approval for a sensitive command was obtained when it was received; only a lost scope stops it now.
        if (decision.Kind == AutomationDecisionKind.Deny)
            throw new AutomationException(decision.ErrorCode ?? AutomationErrorCodes.ApprovalDenied,
                "The originating client no longer has permission for this timeline operation.");
    }
}
