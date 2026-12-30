using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using TinyClips.App.Models.Studio;
using TinyClips.App.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.ViewModels.Studio;

/// <summary>
/// The plan of a planned project: its segments in order, which is chosen, what each is to show,
/// and the templates a plan can be made from and saved as. Each change is one edit of the project,
/// and a mistake in one is said in the message bar and changes nothing.
/// </summary>
public sealed partial class StudioViewModel
{
    private const string PlanActivityId = "StudioPlanEdited";

    private static readonly string[] PlanSelectionPropertyNames =
    [
        nameof(SelectedSegmentId),
        nameof(SelectedSegment),
        nameof(SelectedPlanSegment),
        nameof(PlanTargetSegment),
        nameof(HasPlanTarget),
        nameof(PlanCanvasHeading),
        nameof(PlanCanvasMessage),
    ];

    private IReadOnlyList<StudioPlanSegmentItem>? _planSegments;
    private IReadOnlyList<StudioPlanTemplateInfo> _planTemplates = [];
    private bool _hasSelectedOpeningSegment;
    private bool _isCommittingPlanText;
    private bool _hasLaidOutOpeningPanels;
    private bool _arePanelsPutAwayForEmptyPlan;
    private bool _isReviewingChapters;
    private StudioProject? _chapterManifest;

    internal StudioPlanChapters? ChapterReview { get; private set; }

    internal void BeginChapterReview()
    {
        CommitTypedPlanText();
        _isReviewingChapters = true;
        RefreshChapterReview();
    }

    internal void EndChapterReview()
    {
        _isReviewingChapters = false;
        _chapterManifest = null;
        ChapterReview = null;
    }

    private void RefreshChapterReview()
    {
        if (!_isReviewingChapters || IsInGesture) return;
        var model = _session.Model;
        var manifest = model?.Manifest;
        // Following another clip during playback also raises a Project notification.
        if (ReferenceEquals(manifest, _chapterManifest)) return;
        _chapterManifest = manifest;
        var next = manifest is not null ? StudioPlanChapters.Build(manifest, model?.TimelineMap) : null;
        if (next is null ? ChapterReview is null : ChapterReview is { } current && next.Matches(current)) return;
        ChapterReview = next;
        OnPropertyChanged(nameof(ChapterReview));
    }

    internal bool JumpToChapter(StudioPlanChapters review, StudioPlanChapter chapter)
    {
        CommitCaptionText();
        if (!ReferenceEquals(review, ChapterReview) || !review.Rows.Contains(chapter) || IsInGesture) return false;
        if (TimelineMap?.SourcePositionAt(chapter.Start, chapter.ClipId) is not { } position
            || position.ClipId != chapter.ClipId || !_session.SelectClip(position.ClipId, position.SourceTime)) return false;
        Announce(AppText.Format("PlanningVMChapterMoved", chapter.TimeText), "StudioChapterReview", StudioAnnouncementKind.Information);
        return true;
    }

    internal async Task<string> CopyChaptersAsync(
        StudioPlanChapters review,
        IReadOnlyList<(StudioPlanChapter Chapter, string Title, bool Included)> rows,
        Func<string, Action, Task>? copy = null)
    {
        CommitTypedPlanText();
        if (!ReferenceEquals(review, ChapterReview) || IsInGesture)
            return AppText.Get("PlanUIReviewAgain");
        if (!review.Rows.SequenceEqual(rows.Select(row => row.Chapter)))
            return AppText.Get("PlanningVMReviewList");
        var (text, message) = StudioPlanChapters.Preview(rows);
        if (message is not null)
        {
            return message switch
            {
                "Replace blank or file-like titles, or leave them out." => AppText.Get("PlanUIBlankTitles"),
                "Some times display the same. Combine the titles and leave out one of those labels." => AppText.Get("PlanUIDuplicateTimes"),
                "Include at least one label to copy." => AppText.Get("PlanUIIncludeCopy"),
                _ => message,
            };
        }

        try
        {
            await (copy ?? ClipboardService.CopyTextAsync)(text, () =>
            {
                if (!ReferenceEquals(review, ChapterReview) || IsInGesture)
                    throw new OperationCanceledException();
            });
        }
        catch (OperationCanceledException) when (!ReferenceEquals(review, ChapterReview) || IsInGesture)
        {
            return AppText.Get("PlanUIReviewAgain");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            return AppText.Get("PlanningVMCopyFailed");
        }
        return ChaptersCopied;
    }

    internal static string ChaptersCopied => AppText.Get("PlanningVMChaptersCopied");

    /// <summary>Where plan templates are kept. Without it, the plan has no templates to offer.</summary>
    public StudioPlanTemplateStore? Templates { get; set; }

    /// <summary>
    /// Puts what is typed in the plan pane, and not yet put in, into its segment. Set by the pane,
    /// and run before every other edit, save and close, as typed caption text is.
    /// </summary>
    internal Action? PlanTextCommitter { get; set; }

    /// <summary>Whether the open project has a plan.</summary>
    public bool IsPlanned => IsReady && _session.IsPlanned;

    /// <summary>Whether the open project is a plan with nothing recorded yet, so there is nothing to play or export.</summary>
    public bool IsPlanOnly => IsReady && _session.IsPlanOnly;

    /// <summary>Whether the project can be turned into a plan just now.</summary>
    public bool CanCreatePlan => _session.CanCreatePlan;

    /// <summary>Whether the plan can be changed just now.</summary>
    public bool CanEditPlan => _session.CanEditPlan;

    public StudioPlan? Plan => IsReady ? _session.Plan : null;

    /// <summary>The segment the plan shows as chosen, or null.</summary>
    public string? SelectedSegmentId => IsReady ? _session.SelectedSegmentId : null;

    public StudioPlanSegment? SelectedSegment => SelectedSegmentId is { } id ? _session.GetSegment(id) : null;

    /// <summary>The plan's segments, in order, as the plan pane lists them.</summary>
    public IReadOnlyList<StudioPlanSegmentItem> PlanSegments =>
        _planSegments ??= Plan is { } plan
            ? plan.Segments.Select((segment, index) =>
            {
                var item = StudioPlanSegmentItem.From(segment, index, plan.Segments.Length);
                return string.IsNullOrWhiteSpace(segment.Title) ? item with { Title = AppText.Get("PlanUIUntitled") } : item;
            }).ToArray()
            : Array.Empty<StudioPlanSegmentItem>();

    public StudioPlanSegmentItem? SelectedPlanSegment =>
        SelectedSegmentId is { } id ? PlanSegments.FirstOrDefault(item => item.Id == id) : null;

    /// <summary>"5 segments · 3 to record", or that the plan is empty.</summary>
    public string PlanSummary => Plan is not { } plan || plan.Segments.Length == 0
        ? AppText.Get("PlanningVMNoSegments")
        : plan.OpenSegmentCount == 0
            ? AppText.Format("PlanningVMSummaryComplete", AppText.Count("StudioSegments", plan.Segments.Length))
            : AppText.Format("PlanningVMSummaryOpen", AppText.Count("StudioSegments", plan.Segments.Length), plan.OpenSegmentCount);

    /// <summary>
    /// The segment Record and Import on the empty canvas are for: the chosen one while it is still
    /// to record, and otherwise the first one that is.
    /// </summary>
    public StudioPlanSegmentItem? PlanTargetSegment
    {
        get
        {
            if (SelectedPlanSegment is { IsOpen: true } selected)
            {
                return selected;
            }

            return Plan?.NextOpenSegment is { } next ? PlanSegments.FirstOrDefault(item => item.Id == next.Id) : null;
        }
    }

    public bool HasPlanTarget => PlanTargetSegment is not null;

    /// <summary>What the empty canvas of a plan says first.</summary>
    public string PlanCanvasHeading => PlanTargetSegment is { } target
        ? AppText.Format("PlanningVMRecordOrImport", target.NumberText)
        : PlanSegments.Count == 0 ? AppText.Get("PlanningVMAddFirst") : AppText.Get("PlanningVMNothingLeft");

    /// <summary>What the empty canvas of a plan says under its heading.</summary>
    public string PlanCanvasMessage => PlanTargetSegment is { } target
        ? target.Title
        : PlanSegments.Count == 0
            ? AppText.Get("PlanningVMEmptyPlan")
            : AppText.Get("PlanningVMAllExcluded");

    /// <summary>The templates there are, built-in first, as last read. <see cref="RefreshPlanTemplatesAsync"/> reads them again.</summary>
    public IReadOnlyList<StudioPlanTemplateInfo> PlanTemplates => _planTemplates;

    // The plan follows the project and the selection. Called from OnSessionChanged.
    private void InvalidatePlan() => _planSegments = null;

    private void RaisePlanSelectionChanged() => Raise(PlanSelectionPropertyNames);

    // The pane's commit edits the segment, which commits typed text first: that comes back here, and stops.
    private void CommitTypedPlanText()
    {
        if (_isCommittingPlanText || PlanTextCommitter is not { } commit || _session.IsClosed)
        {
            return;
        }

        _isCommittingPlanText = true;
        try
        {
            commit();
        }
        finally
        {
            _isCommittingPlanText = false;
        }
    }

    /// <summary>
    /// Chooses the segment a planned project opens on: the first still to record, or the first
    /// segment. Once per editor, and only when nothing is chosen yet.
    /// </summary>
    public void SelectOpeningSegment()
    {
        if (_hasSelectedOpeningSegment || !IsPlanned || _session.IsClosed)
        {
            return;
        }

        _hasSelectedOpeningSegment = true;
        if (Plan is not { } plan || plan.Segments.Length == 0)
        {
            return;
        }

        var opening = plan.NextOpenSegment ?? (SelectedSegmentId is null ? plan.Segments[0] : null);
        if (opening is not null && CanEditPlan)
        {
            _ = _session.SelectSegment(opening.Id);
        }
    }

    // A plan with nothing recorded opens with the timeline and the editor controls put away, to
    // give the plan the room, and they come back when its first take lands. Either can still be
    // shown by hand meanwhile, and going back to nothing recorded by Undo leaves them be.
    private void UpdatePanelsForEmptyPlan()
    {
        if (!IsReady)
        {
            return;
        }

        if (!_hasLaidOutOpeningPanels)
        {
            _hasLaidOutOpeningPanels = true;
            if (IsPlanOnly)
            {
                _arePanelsPutAwayForEmptyPlan = true;
                SetTimelineExpanded(false);
                _wantsInspector = false;
            }
        }
        else if (_arePanelsPutAwayForEmptyPlan && !IsPlanOnly)
        {
            _arePanelsPutAwayForEmptyPlan = false;
            SetTimelineExpanded(true);
            _wantsInspector = true;
        }
    }

    /// <summary>Chooses a segment. One with clips selects its first clip, as choosing it on the timeline does.</summary>
    public bool SelectSegment(string segmentId)
    {
        CommitCaptionText();
        return _session.SelectSegment(segmentId);
    }

    /// <summary>Adds a blank segment after the chosen one, or at the end, chooses it and returns its ID.</summary>
    public string? AddSegment()
    {
        CommitCaptionText();
        if (Plan is not { } plan)
        {
            return null;
        }

        var after = SelectedSegmentId is { } selected ? Array.FindIndex(plan.Segments, segment => segment.Id == selected) : -1;
        int? index = after >= 0 ? after + 1 : null;
        var ids = _session.AddSegments(new[] { new StudioSegmentDetails() }, index);
        if (ids.Count == 0)
        {
            return null;
        }

        _ = _session.SelectSegment(ids[0]);
        var number = Array.FindIndex(_session.Plan?.Segments ?? [], segment => segment.Id == ids[0]) + 1;
        Announce(AppText.Format("PlanningVMSegmentAdded", number), PlanActivityId, StudioAnnouncementKind.Information);
        return ids[0];
    }

    /// <summary>
    /// Changes what a segment is to show. Nothing is changed, and nothing goes on the undo list,
    /// when the change leaves it as it was. Empty notes and scripts are no notes or script.
    /// </summary>
    public bool UpdateSegment(string segmentId, Func<StudioSegmentDetails, StudioSegmentDetails> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        CommitCaptionText();
        if (_session.GetSegment(segmentId) is not { } segment)
        {
            return false;
        }

        var current = StudioSegmentDetails.From(segment);
        var updated = change(current);
        updated = updated with
        {
            Title = updated.Title?.Trim() ?? string.Empty,
            Notes = string.IsNullOrWhiteSpace(updated.Notes) ? null : updated.Notes,
            Script = string.IsNullOrWhiteSpace(updated.Script) ? null : updated.Script,
        };

        return updated != current && _session.UpdateSegment(segmentId, updated);
    }

    /// <summary>Moves a segment up or down the plan by <paramref name="places"/>, its clips with it.</summary>
    public bool MoveSegmentBy(string segmentId, int places)
    {
        CommitCaptionText();
        if (Plan is not { } plan)
        {
            return false;
        }

        var index = Array.FindIndex(plan.Segments, segment => segment.Id == segmentId);
        var target = Math.Clamp(index + places, 0, plan.Segments.Length - 1);
        if (index < 0 || target == index || !_session.MoveSegment(segmentId, target))
        {
            return false;
        }

        Announce(
            AppText.Format("PlanningVMSegmentMoved", target + 1, plan.Segments.Length),
            PlanActivityId,
            StudioAnnouncementKind.Information);
        return true;
    }

    /// <summary>
    /// Takes a segment and its clips out of the plan, and chooses the one after it, or before it.
    /// Its recordings stay in the project, so Undo brings it back.
    /// </summary>
    public bool RemoveSegment(string segmentId)
    {
        CommitCaptionText();
        if (Plan is not { } plan)
        {
            return false;
        }

        var index = Array.FindIndex(plan.Segments, segment => segment.Id == segmentId);
        if (index < 0)
        {
            return false;
        }

        var title = PlanSegments[index].Title;
        var neighbour = index + 1 < plan.Segments.Length
            ? plan.Segments[index + 1].Id
            : index > 0 ? plan.Segments[index - 1].Id : null;
        if (!_session.RemoveSegment(segmentId))
        {
            return false;
        }

        if (neighbour is not null)
        {
            _ = _session.SelectSegment(neighbour);
        }

        Announce(AppText.Format("PlanningVMSegmentRemoved", title), PlanActivityId, StudioAnnouncementKind.Information);
        return true;
    }

    /// <summary>Skips a segment, leaves it out of the video, or includes it again.</summary>
    public bool SetSegmentInclusion(string segmentId, StudioSegmentInclusion inclusion)
    {
        CommitCaptionText();
        if (!_session.SetSegmentInclusion(segmentId, inclusion))
        {
            return false;
        }

        Announce(
            inclusion switch
            {
                StudioSegmentInclusion.Skip => AppText.Get("PlanningVMSegmentSkipped"),
                StudioSegmentInclusion.Exclude => AppText.Get("PlanningVMSegmentExcluded"),
                _ => _session.GetSegment(segmentId)?.Status == StudioSegmentStatus.Recorded
                    ? AppText.Get("PlanningVMSegmentIncluded")
                    : AppText.Get("PlanningVMSegmentIncludedOpen"),
            },
            PlanActivityId,
            StudioAnnouncementKind.Information);
        return true;
    }

    /// <summary>Chooses the next segment still to record after the chosen one, going round to the start.</summary>
    public bool SelectNextOpenSegment()
    {
        CommitCaptionText();
        if (Plan is not { } plan || plan.Segments.Length == 0)
        {
            return false;
        }

        var from = SelectedSegmentId is { } selected ? Array.FindIndex(plan.Segments, segment => segment.Id == selected) : -1;
        for (var step = 1; step <= plan.Segments.Length; step++)
        {
            var index = (from + step + plan.Segments.Length) % plan.Segments.Length;
            var segment = plan.Segments[index];
            if (segment.Status != StudioSegmentStatus.NotRecorded)
            {
                continue;
            }

            if (!_session.SelectSegment(segment.Id))
            {
                return false;
            }

            Announce(
                AppText.Format("PlanningVMSegmentSelected", index + 1, plan.Segments.Length, PlanSegments[index].Title),
                PlanActivityId,
                StudioAnnouncementKind.Information);
            return true;
        }

        Announce(AppText.Get("PlanningVMNoOpenSegments"), PlanActivityId, StudioAnnouncementKind.Information);
        return false;
    }

    /// <summary>Makes a take the one that plays for its segment.</summary>
    public bool SelectTake(string segmentId, string takeId)
    {
        CommitCaptionText();
        var name = _session.GetSegment(segmentId)?.Takes.FirstOrDefault(take => take.Id == takeId)?.Name;
        if (!_session.SelectTake(segmentId, takeId))
        {
            return false;
        }

        Announce(name is null ? AppText.Get("PlanningVMTakeSelected") : AppText.Format("PlanningVMNamedTakeSelected", name),
            PlanActivityId, StudioAnnouncementKind.Information);
        return true;
    }

    /// <summary>
    /// Deletes a take and the recordings only it used. They cannot be brought back, so this
    /// clears Undo; the window asks first.
    /// </summary>
    public bool DeleteTake(string segmentId, string takeId)
    {
        CommitCaptionText();
        var name = _session.GetSegment(segmentId)?.Takes.FirstOrDefault(take => take.Id == takeId)?.Name;
        if (!_session.DeleteTake(segmentId, takeId).Succeeded)
        {
            return false;
        }

        Announce(name is null ? AppText.Get("PlanningVMTakeDeleted") : AppText.Format("PlanningVMNamedTakeDeleted", name),
            PlanActivityId, StudioAnnouncementKind.Completed);
        return true;
    }

    /// <summary>Turns the timeline into a plan, with a recorded segment for each run of clips from one recording.</summary>
    public async Task<bool> CreatePlanFromTimelineAsync(CancellationToken cancellationToken = default)
    {
        CommitCaptionText();
        if (!await _session.CreatePlanAsync(cancellationToken))
        {
            return false;
        }

        _hasSelectedOpeningSegment = false;
        if (Plan?.Segments is [var first, ..])
        {
            _ = _session.SelectSegment(SelectedSegmentId ?? first.Id);
        }

        _hasSelectedOpeningSegment = true;
        Announce(
            AppText.Format("PlanningVMPlanCreated", AppText.Count("StudioSegments", Plan?.Segments.Length ?? 0)),
            PlanActivityId,
            StudioAnnouncementKind.Completed);
        return true;
    }

    // Templates

    public async Task<StudioPlanTemplateOutcome> SetTemplateHiddenAsync(string templateId, bool hidden)
    {
        if (Templates is not { } store)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMNoTemplates"));
        }

        try
        {
            await Task.Run(() => store.SetHidden(templateId, hidden));
            await RefreshPlanTemplatesAsync();
            return StudioPlanTemplateOutcome.Done(hidden
                ? AppText.Get("PlanningVMTemplateHidden")
                : AppText.Get("StudioTemplateRestored"), templateId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or StudioPlanTemplateNotFoundException)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Format("StudioVisibilityFailed", ex.Message));
        }
    }

    /// <summary>Reads the list of templates again. One that cannot be read is listed with its error.</summary>
    public async Task RefreshPlanTemplatesAsync()
    {
        if (Templates is not { } store)
        {
            return;
        }

        IReadOnlyList<StudioPlanTemplateInfo> listed;
        try
        {
            listed = await Task.Run(store.List);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Studio templates could not be listed: {ex}");
            listed = [];
        }

        if (_session.IsClosed)
        {
            return;
        }

        _planTemplates = listed;
        OnPropertyChanged(nameof(PlanTemplates));
    }

    /// <summary>Adds a template's segments after the chosen segment, or at the end, and chooses the first of them.</summary>
    public async Task<StudioPlanTemplateOutcome> ApplyTemplateAsync(string templateId)
    {
        CommitCaptionText();
        if (Templates is not { } store)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMNoTemplates"));
        }

        StudioPlanTemplateReadResult read;
        try
        {
            read = await Task.Run(() => store.Get(templateId));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or StudioPlanTemplateNotFoundException or StudioPlanTemplateInvalidException)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Format("PlanningVMReadFailed", ex.Message));
        }

        if (_session.IsClosed || Plan is not { } plan)
        {
            return StudioPlanTemplateOutcome.Failed(string.Empty);
        }

        var after = SelectedSegmentId is { } selected ? Array.FindIndex(plan.Segments, segment => segment.Id == selected) : -1;
        var ids = _session.ApplyTemplate(read.Template, after >= 0 ? after + 1 : null);
        if (ids.Count == 0)
        {
            // The editor has said why in the message bar.
            return StudioPlanTemplateOutcome.Failed(string.Empty);
        }

        _ = _session.SelectSegment(ids[0]);
        var name = _planTemplates.FirstOrDefault(info => info.Id == templateId && info.IsBuiltIn)?.DisplayName() ?? read.Template.Name;
        var added = AppText.Format("PlanningVMTemplateAdded", AppText.Count("StudioSegments", ids.Count), name);
        Announce(added, PlanActivityId, StudioAnnouncementKind.Completed);
        return StudioPlanTemplateOutcome.Done(WithTemplateWarnings(added, name, read.Warnings.Count), templateId);
    }

    /// <summary>Saves the plan's segments, without their recordings, as a template of the user's own.</summary>
    public async Task<StudioPlanTemplateOutcome> SaveAsTemplateAsync(string name, string? description, bool replace)
    {
        CommitCaptionText();
        if (Templates is not { } store)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMNoTemplates"));
        }

        if (Plan is not { } plan || plan.Segments.Length == 0)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMAddBeforeSaving"));
        }

        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0 || StudioPlanTemplateStore.FileStem(trimmed).Length == 0)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMTemplateNameRequired"));
        }

        if (TextLength(trimmed) > StudioPlanTemplate.MaxNameLength)
        {
            return StudioPlanTemplateOutcome.Failed(
                AppText.Format("PlanningVMTemplateNameLimit", StudioPlanTemplate.MaxNameLength));
        }

        if (description is { } text && TextLength(text.Trim()) > StudioPlanTemplate.MaxDescriptionLength)
        {
            return StudioPlanTemplateOutcome.Failed(
                AppText.Format("PlanningVMTemplateDescriptionLimit", StudioPlanTemplate.MaxDescriptionLength));
        }

        var template = StudioPlanTemplate.FromPlan(trimmed, description, plan);
        try
        {
            var id = await Task.Run(() => store.Save(template, replace));
            await RefreshPlanTemplatesAsync();
            var saved = AppText.Format("PlanningVMTemplateSaved", template.Name);
            Announce(saved, PlanActivityId, StudioAnnouncementKind.Completed);
            return StudioPlanTemplateOutcome.Done(saved, id);
        }
        catch (StudioPlanTemplateExistsException ex)
        {
            return new StudioPlanTemplateOutcome(
                StudioPlanTemplateOutcomeKind.Exists,
                AppText.Format("PlanningVMReplaceTemplate", template.Name),
                ex.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StudioPlanTemplateInvalidException)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Format("PlanningVMSaveFailed", ex.Message));
        }
    }

    /// <summary>Reads a template file and keeps it as a template of the user's own.</summary>
    public async Task<StudioPlanTemplateOutcome> ImportTemplateAsync(string path, bool replace)
    {
        if (Templates is not { } store)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMNoTemplates"));
        }

        try
        {
            var (id, name, warnings) = await Task.Run(() =>
            {
                var (imported, found) = store.Import(path, replace);
                return (imported, store.Get(imported).Template.Name, found.Count);
            });
            await RefreshPlanTemplatesAsync();
            var message = AppText.Format("PlanningVMTemplateImported", name);
            Announce(message, PlanActivityId, StudioAnnouncementKind.Completed);
            return StudioPlanTemplateOutcome.Done(WithTemplateWarnings(message, name, warnings), id);
        }
        catch (StudioPlanTemplateExistsException ex)
        {
            var existing = _planTemplates.FirstOrDefault(info => info.Id == ex.Id)?.Name ?? ex.Id;
            return new StudioPlanTemplateOutcome(
                StudioPlanTemplateOutcomeKind.Exists,
                AppText.Format("StudioConfirmReplace", existing),
                ex.Id);
        }
        catch (StudioPlanTemplateInvalidException ex)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Format("StudioInvalidTemplate", ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StudioPlanTemplateNotFoundException)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Format("StudioImportFailed", ex.Message));
        }
    }

    /// <summary>
    /// Writes the plan as a template file, named after the file, to a place the user chose. The
    /// system's save picker has already asked whether to replace a file that is there.
    /// </summary>
    public async Task<StudioPlanTemplateOutcome> ExportPlanAsync(string path)
    {
        CommitCaptionText();
        if (Plan is not { } plan || plan.Segments.Length == 0)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMAddBeforeExport"));
        }

        var fileName = Path.GetFileName(path);
        var name = fileName.EndsWith(StudioPlanTemplate.FileExtension, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^StudioPlanTemplate.FileExtension.Length]
            : Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = StudioEditorText.GetClipName(ClipName);
        }

        var template = StudioPlanTemplate.FromPlan(Shorten(name.Trim(), StudioPlanTemplate.MaxNameLength), null, plan);
        try
        {
            await Task.Run(() => File.WriteAllText(path, StudioPlanTemplateJson.Write(template)));
            var exported = AppText.Format("PlanningVMPlanExported", fileName);
            Announce(exported, PlanActivityId, StudioAnnouncementKind.Completed);
            return StudioPlanTemplateOutcome.Done(exported);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Format("PlanningVMPlanExportFailed", ex.Message));
        }
    }

    /// <summary>Writes a template to a file the user chose, which the save picker has already asked about.</summary>
    public async Task<StudioPlanTemplateOutcome> ExportTemplateAsync(string templateId, string path)
    {
        if (Templates is not { } store)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMNoTemplates"));
        }

        try
        {
            await Task.Run(() => store.Export(templateId, path, replace: true));
            var exported = AppText.Format("PlanningVMTemplateExported", Path.GetFileName(path));
            Announce(exported, PlanActivityId, StudioAnnouncementKind.Completed);
            return StudioPlanTemplateOutcome.Done(exported, templateId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or StudioPlanTemplateNotFoundException or StudioPlanTemplateInvalidException)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Format("PlanningVMTemplateExportFailed", ex.Message));
        }
    }

    /// <summary>Deletes a template of the user's own. Built-in templates stay.</summary>
    public async Task<StudioPlanTemplateOutcome> DeleteTemplateAsync(string templateId)
    {
        if (Templates is not { } store)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMNoTemplates"));
        }

        if (StudioPlanTemplateStore.IsBuiltIn(templateId))
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMBuiltInDelete"));
        }

        var name = _planTemplates.FirstOrDefault(info => info.Id == templateId)?.Name ?? templateId;
        try
        {
            await Task.Run(() => store.Delete(templateId));
            await RefreshPlanTemplatesAsync();
            var deleted = AppText.Format("PlanningVMTemplateDeleted", name);
            Announce(deleted, PlanActivityId, StudioAnnouncementKind.Completed);
            return StudioPlanTemplateOutcome.Done(deleted, templateId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or StudioPlanTemplateNotFoundException)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Format("PlanningVMDeleteFailed", ex.Message));
        }
    }

    /// <summary>Copies a template, built-in or not, as a template of the user's own named "… copy".</summary>
    public async Task<StudioPlanTemplateOutcome> DuplicateTemplateAsync(string templateId)
    {
        if (Templates is not { } store)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Get("PlanningVMNoTemplates"));
        }

        try
        {
            var (id, name) = await Task.Run(() =>
            {
                var template = store.Get(templateId).Template;
                for (var copy = 1; copy <= 99; copy++)
                {
                    var suffix = copy == 1 ? " copy" : $" copy {copy}";
                    var candidate = Shorten(template.Name, StudioPlanTemplate.MaxNameLength - suffix.Length) + suffix;
                    try
                    {
                        return (store.Save(template with { Name = candidate }, replace: false), candidate);
                    }
                    catch (StudioPlanTemplateExistsException)
                    {
                        // Try the next number.
                    }
                }

                throw new IOException(AppText.Get("PlanningVMTooManyCopies"));
            });
            await RefreshPlanTemplatesAsync();
            var duplicated = AppText.Format("PlanningVMTemplateDuplicated", name);
            Announce(duplicated, PlanActivityId, StudioAnnouncementKind.Completed);
            return StudioPlanTemplateOutcome.Done(duplicated, id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or StudioPlanTemplateNotFoundException or StudioPlanTemplateInvalidException)
        {
            return StudioPlanTemplateOutcome.Failed(AppText.Format("PlanningVMDuplicateFailed", ex.Message));
        }
    }

    private static string WithTemplateWarnings(string message, string name, int count)
    {
        if (count == 0) return message;
        var warning = count == 1
            ? AppText.Format("StudioTemplateWarning", name)
            : AppText.Format("StudioTemplateWarnings", count, name);
        return $"{message} {warning}";
    }

    private static int TextLength(string value) => new StringInfo(value).LengthInTextElements;

    private static string Shorten(string value, int maximum)
    {
        var info = new StringInfo(value);
        return info.LengthInTextElements <= maximum ? value : info.SubstringByTextElements(0, maximum).TrimEnd();
    }
}
