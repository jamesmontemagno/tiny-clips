using System.Globalization;
using TinyClips.Core.Models;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.ViewModels.Studio;

/// <summary>A highlight as the Highlights lane draws it: where it is on the selected clip, in its source time.</summary>
public sealed record StudioHighlightLaneItem(StudioHighlightItem Item, StudioHighlightBand Band);

// Highlights (studio-project-format.md section 20): named ranges of the finished video, on a lane
// above the trim bar in the selected clip's source time, and in a bar under the transport with
// their In and Out in finished-video seconds. Make GIF, Export highlight video and Demo Kit all
// take one. A drag on the lane draws its own draft and commits once, on release.
public sealed partial class StudioViewModel
{
    private const string HighlightActivityId = "StudioHighlight";

    // A moment marked while recording gives a highlight this long on each side of it.
    private const double MomentHighlightSeconds = 2.5;

    // What changes when another highlight is selected and the project stays as it is.
    private static readonly string[] HighlightSelectionPropertyNames =
    [
        nameof(SelectedHighlight),
        nameof(HasSelectedHighlight),
        nameof(SelectedLaneHighlightIndex),
        nameof(SelectedHighlightTag),
        nameof(SelectedHighlightName),
        nameof(SelectedHighlightIn),
        nameof(SelectedHighlightOut),
        nameof(SelectedHighlightLengthText),
        nameof(SelectedHighlightAccessibleName),
        nameof(SelectedHighlightNeedsReview),
        nameof(IsSelectedHighlightResolved),
        nameof(CanMakeHighlightGif),
        nameof(MakeGifToolTip),
        nameof(CanExportHighlight),
        nameof(ExportHighlightToolTip),
        nameof(IsPlayingHighlight),
        nameof(IsLoopingHighlight),
    ];

    private static readonly string[] HighlightPlaybackPropertyNames =
    [
        nameof(IsPlayingHighlight),
        nameof(IsLoopingHighlight),
        nameof(CanMakeHighlightGif),
    ];

    private (string Id, string? SegmentId)? _highlightSelection;
    private bool _showsHighlights;
    private IReadOnlyList<StudioHighlightLaneItem>? _laneHighlights;
    private IReadOnlyList<StudioHighlightItem>? _laneHighlightsOf;
    private string? _laneHighlightsClip;
    private StudioProject? _laneHighlightsProject;

    /// <summary>
    /// Asks before the first project highlight upgrades the project to version 4, saying what
    /// else it does. Set by the window; without it the upgrade goes ahead, as it does for the Agent API.
    /// </summary>
    public Func<StudioHighlightUpgrade, Task<bool>>? ConfirmHighlightUpgrade { get; set; }

    /// <summary>Every highlight, the project's and then each step's, in finished-video time.</summary>
    public IReadOnlyList<StudioHighlightItem> Highlights => IsReady ? _session.Highlights : [];

    public bool HasHighlights => Highlights.Count > 0;

    /// <summary>Whether a highlight can be added now: there is recorded video and the editor is free.</summary>
    public bool CanAddHighlight => IsReady && !IsPlanOnly && _session.CanAddHighlight;

    public bool CanShowHighlights => IsReady && !IsPlanOnly;

    public bool IsHighlightLaneShown
    {
        get => CanShowHighlights && IsTimelineExpanded && _showsHighlights;
        set
        {
            if (!CanShowHighlights || value == IsHighlightLaneShown) return;
            _showsHighlights = value;
            if (value && !IsTimelineExpanded)
                SetTimelineExpanded(true);
            else
                RaiseHighlightLaneVisibility();
        }
    }

    public string HighlightLaneToggleHelp => IsHighlightLaneShown ? "Hide Highlights lane" : "Show Highlights lane";

    private void RaiseHighlightLaneVisibility()
    {
        OnPropertyChanged(nameof(IsHighlightLaneShown));
        OnPropertyChanged(nameof(HighlightLaneToggleHelp));
    }

    /// <summary>
    /// The highlights that reach the selected clip, with where each is on it. The same list for
    /// as long as no highlight, the selected clip or its edit changes.
    /// </summary>
    public IReadOnlyList<StudioHighlightLaneItem> LaneHighlights
    {
        get
        {
            var all = Highlights;
            var project = Project;
            if (_laneHighlights is null || !ReferenceEquals(all, _laneHighlightsOf)
                || !ReferenceEquals(project, _laneHighlightsProject) || SelectedClipId != _laneHighlightsClip)
            {
                _laneHighlightsOf = all;
                _laneHighlightsProject = project;
                _laneHighlightsClip = SelectedClipId;
                _laneHighlights = _session.Model is { } model
                    ? all.Select(item => model.GetHighlightBand(item) is { } band ? new StudioHighlightLaneItem(item, band) : null)
                        .OfType<StudioHighlightLaneItem>().ToArray()
                    : [];
            }

            return _laneHighlights;
        }
    }

    /// <summary>Whether the lane says how to add the first highlight.</summary>
    public bool IsHighlightLaneEmpty => IsReady && !IsPlanOnly && LaneHighlights.Count == 0;

    /// <summary>What the empty lane says, or the reason no highlight can be added.</summary>
    public string HighlightLaneHint => HasHighlights
        ? "No highlight in this clip. Drag across here or press Shift+I"
        : "Drag across here or press Shift+I to mark a highlight";

    // Selection

    public StudioHighlightItem? SelectedHighlight =>
        _highlightSelection is { } selection ? Highlights.FirstOrDefault(item => item.Is(selection.Id, selection.SegmentId)) : null;

    public bool HasSelectedHighlight => SelectedHighlight is not null;

    /// <summary>The selected highlight's place in <see cref="LaneHighlights"/>, or null when it is not on this clip.</summary>
    public int? SelectedLaneHighlightIndex
    {
        get
        {
            if (SelectedHighlight is not { } selected) return null;
            var lane = LaneHighlights;
            for (var index = 0; index < lane.Count; index++)
            {
                if (lane[index].Item.Is(selected.Id, selected.SegmentId)) return index;
            }

            return null;
        }
    }

    /// <summary>Selects a highlight, or none.</summary>
    public void SelectHighlight(StudioHighlightItem? item)
    {
        var next = item is null ? ((string, string?)?)null : (item.Id, item.SegmentId);
        if (next == _highlightSelection) return;
        _highlightSelection = next;
        Raise(HighlightSelectionPropertyNames);
    }

    /// <summary>Selects a highlight of the lane, or none.</summary>
    public void SelectLaneHighlight(int? index) =>
        SelectHighlight(index is { } at && at >= 0 && at < LaneHighlights.Count ? LaneHighlights[at].Item : null);

    /// <summary>Selects a highlight and puts the playhead on its In, as the lane's arrow keys do.</summary>
    public bool SelectAndShowHighlight(StudioHighlightItem item)
    {
        SelectHighlight(item);
        if (item.Range is not { } range) return false;
        CommitCaptionText();
        _session.ScrubProject(range.Start);
        return true;
    }

    public bool SelectAndShowLaneHighlight(int index) =>
        index >= 0 && index < LaneHighlights.Count && SelectAndShowHighlight(LaneHighlights[index].Item);

    public bool SelectPreviousLaneHighlight() => StepLaneHighlight(-1);

    public bool SelectNextLaneHighlight() => StepLaneHighlight(1);

    private bool StepLaneHighlight(int step)
    {
        var lane = LaneHighlights;
        if (lane.Count == 0) return false;
        var index = SelectedLaneHighlightIndex is { } current
            ? Math.Clamp(current + step, 0, lane.Count - 1)
            : step > 0 ? 0 : lane.Count - 1;
        return SelectAndShowLaneHighlight(index);
    }

    // The highlight bar

    public string SelectedHighlightTag => SelectedHighlight?.Tag ?? string.Empty;

    /// <summary>The selected highlight's name. Setting it renames the highlight, as one undo step.</summary>
    public string SelectedHighlightName
    {
        get => SelectedHighlight?.Name ?? string.Empty;
        set
        {
            if (SelectedHighlight is not { } item || value == item.Name) return;
            if (string.IsNullOrWhiteSpace(value))
            {
                ShowError("Enter a highlight name.");
                ResyncHighlightBar();
                return;
            }

            CommitCaptionText();
            if (_session.SaveHighlight(item.Id, item.SegmentId, value, null) is null) ResyncHighlightBar();
        }
    }

    /// <summary>Where the selected highlight starts in the finished video, in seconds. Setting it moves its In.</summary>
    public double SelectedHighlightIn
    {
        get => SelectedHighlight?.Range?.Start ?? 0;
        set
        {
            if (SelectedHighlight is not { Range: { } range } item || !double.IsFinite(value) || !IsRequest(value, range.Start)) return;
            var start = Math.Clamp(value, 0, ProjectDuration);
            var end = start < range.End ? range.End : Math.Min(ProjectDuration, start + range.Duration);
            SaveRange(item, new(start, end));
        }
    }

    /// <summary>Where the selected highlight ends in the finished video, in seconds. Setting it moves its Out.</summary>
    public double SelectedHighlightOut
    {
        get => SelectedHighlight?.Range?.End ?? 0;
        set
        {
            if (SelectedHighlight is not { Range: { } range } item || !double.IsFinite(value) || !IsRequest(value, range.End)) return;
            var end = Math.Clamp(value, 0, ProjectDuration);
            var start = end > range.Start ? range.Start : Math.Max(0, end - range.Duration);
            SaveRange(item, new(start, end));
        }
    }

    /// <summary>How long the selected highlight is in the finished video, such as "12.4 s".</summary>
    public string SelectedHighlightLengthText => SelectedHighlight?.Range is { } range
        ? string.Create(CultureInfo.CurrentCulture, $"{range.Duration:0.0} s")
        : string.Empty;

    /// <summary>The selected highlight as a screen reader says it.</summary>
    public string SelectedHighlightAccessibleName => SelectedHighlight is { } item ? DescribeHighlight(item) : string.Empty;

    public bool SelectedHighlightNeedsReview => SelectedHighlight?.NeedsReview == true;

    public bool IsSelectedHighlightResolved => SelectedHighlight is { NeedsReview: false };

    /// <summary>The largest In or Out, for the bar's number boxes.</summary>
    public double HighlightTimeMaximum => Math.Max(0, ProjectDuration);

    /// <summary>Whether the transport is playing the selected highlight once.</summary>
    public bool IsPlayingHighlight => IsPlayingSelected() && !_session.IsLoopingRange;

    /// <summary>Whether the transport is playing the selected highlight over and over.</summary>
    public bool IsLoopingHighlight => IsPlayingSelected() && _session.IsLoopingRange;

    private bool IsPlayingSelected() =>
        _session.PlayingRange is { } playing && SelectedHighlight?.Range is { } range
        && Math.Abs(playing.Start - range.Start) < 1e-6 && Math.Abs(playing.End - Math.Min(range.End, ProjectDuration)) < 1e-6;

    /// <summary>Whether Make GIF can use the selected highlight: it resolves and is at most 30 seconds.</summary>
    public bool CanMakeHighlightGif => CanUseFinishedFrames && (SelectedHighlight is null
        ? CanAddHighlight
        : SelectedHighlight.Range is { } range && range.Duration <= StudioProjectHighlights.MaxGifSeconds + 1e-6);

    /// <summary>What Make GIF does, or why it cannot now.</summary>
    public string MakeGifToolTip => SelectedHighlight switch
    {
        null => "Make a GIF of the scene at the playhead, and keep it as a highlight",
        { NeedsReview: true } => "Fix this highlight's In and Out to make a GIF",
        { Range: { } range } when range.Duration > StudioProjectHighlights.MaxGifSeconds + 1e-6 =>
            "A GIF can be at most 30 seconds. Shorten the highlight, or export it as a video",
        _ => "Open this highlight in the GIF editor",
    };

    /// <summary>Whether the selected highlight can be exported as a movie of its own.</summary>
    public bool CanExportHighlight => _session.CanExport && IsSelectedHighlightResolved;

    /// <summary>What Export highlight video does, or why it cannot now.</summary>
    public string ExportHighlightToolTip => SelectedHighlight switch
    {
        null => "Select a highlight on the timeline to export it as a video",
        { NeedsReview: true } => "Fix this highlight's In and Out to export it",
        _ => "Export this highlight as a video of any length",
    };

    // Adding

    /// <summary>Adds a highlight at the playhead: the scene there, at most 30 seconds.</summary>
    public Task<bool> AddHighlightAtPlayheadAsync() =>
        _session.Model is { } model ? AddHighlightAsync(model.GetDefaultHighlightRange(Playhead)) : Task.FromResult(false);

    /// <summary>Adds a highlight over the selected clip's trimmed range.</summary>
    public Task<bool> AddHighlightFromTrimAsync() =>
        _session.Model is { } model
            ? AddHighlightAsync(new(model.GetFinishedTime(model.TrimStart), model.GetFinishedTime(model.TrimEnd)))
            : Task.FromResult(false);

    /// <summary>The plan's recorded steps, for "From chapter".</summary>
    internal IReadOnlyList<StudioPlanChapter> HighlightChapters =>
        _session.Model is { IsTimeline: true } model && StudioPlanChapters.Build(model.Manifest, model.TimelineMap) is { } chapters
            ? chapters.Rows
            : [];

    internal Task<bool> AddHighlightFromChapterAsync(StudioPlanChapter chapter) =>
        AddHighlightAsync(new(chapter.Start, chapter.End), StudioPlanChapters.PublicTitle(chapter.WorkingTitle));

    /// <summary>The moments marked while recording, for "Around moment".</summary>
    internal IReadOnlyList<StudioMoment> HighlightMoments => MarkedMoments;

    internal Task<bool> AddHighlightAroundMomentAsync(StudioMoment moment) =>
        AddHighlightAsync(new(Math.Max(0, moment.ProjectTime - MomentHighlightSeconds),
            Math.Min(ProjectDuration, moment.ProjectTime + MomentHighlightSeconds)));

    /// <summary>Adds a highlight from the lane: a drag across it, in the selected clip's source time.</summary>
    internal Task<bool> AddHighlightFromLaneAsync(double startSource, double endSource)
    {
        if (_session.Model is not { } model) return Task.FromResult(false);
        var (from, to) = (Math.Min(startSource, endSource), Math.Max(startSource, endSource));
        return AddHighlightAsync(new(model.GetFinishedTime(from), model.GetFinishedTime(to)));
    }

    /// <summary>
    /// Adds a project highlight over a range of the finished video and selects it. The first one
    /// of a project below version 4 asks first, and upgrades it in the same undo step.
    /// </summary>
    public async Task<bool> AddHighlightAsync(StudioHighlightRange range, string? name = null)
    {
        CommitTypedPlanText();
        CommitCaptionText();
        if (!CanAddHighlight || IsInGesture) return false;
        if (!(range.Duration > 0))
        {
            ShowError("Choose an In before the Out to mark a highlight.");
            return false;
        }

        if (_session.HighlightUpgradesProject && ConfirmHighlightUpgrade is { } confirm && !await confirm(_session.HighlightUpgrade))
        {
            return false;
        }

        var id = await _session.AddHighlightAsync(name, range);
        if (id is null || _session.IsClosed) return false;
        if (IsTimelineExpanded) IsHighlightLaneShown = true;
        _highlightSelection = (id, null);
        Raise(HighlightSelectionPropertyNames);
        if (SelectedHighlight is { } added)
        {
            Announce($"{added.Name} added, {DescribeRange(added)}.", HighlightActivityId, StudioAnnouncementKind.Information);
        }

        return true;
    }

    // Step highlights: the plan pane adds them and shows them on the lane, and Export step offers them as its range.

    /// <summary>A step's own highlights, in the order the plan keeps them.</summary>
    public IReadOnlyList<StudioStepHighlight> StepHighlights(string segmentId) => _session.GetSegment(segmentId)?.Highlights ?? [];

    /// <summary>
    /// Adds a highlight to a recorded step, from its start and at most 30 seconds of it, and
    /// selects it on the timeline, where it is adjusted. False when that could not be done.
    /// </summary>
    public bool AddStepHighlight(string segmentId)
    {
        CommitTypedPlanText();
        CommitCaptionText();
        if (!CanAddHighlight || IsInGesture) return false;
        if (HighlightChapters.FirstOrDefault(chapter => chapter.SegmentId == segmentId) is not { } chapter)
        {
            ShowError("Include and record this step before marking a highlight in it.");
            return false;
        }

        var range = new StudioHighlightRange(chapter.Start, Math.Min(chapter.End, chapter.Start + StudioProjectHighlights.DefaultSeconds));
        if (_session.SaveHighlight(null, segmentId, null, range) is not { } id) return false;
        ShowStepHighlight(segmentId, id);
        if (SelectedHighlight is { } added)
        {
            Announce($"{added.Name} added, {DescribeRange(added)}. Adjust it on the timeline.", HighlightActivityId, StudioAnnouncementKind.Information);
        }

        return true;
    }

    /// <summary>Selects a step's highlight on the timeline and puts the playhead on its In when it has one.</summary>
    public bool ShowStepHighlight(string segmentId, string id)
    {
        if (Highlights.FirstOrDefault(item => item.Is(id, segmentId)) is not { } item) return false;
        if (IsTimelineExpanded) IsHighlightLaneShown = true;
        SelectAndShowHighlight(item);
        return true;
    }

    // Changing

    /// <summary>
    /// Shift+I: the selected highlight's In at the playhead, keeping its length when the Out
    /// would come first. Without one selected, a new highlight from the playhead to the end of
    /// its scene, at most 30 seconds.
    /// </summary>
    public async Task SetHighlightInAtPlayheadAsync()
    {
        if (_session.Model is not { } model) return;
        var playhead = model.GetFinishedTime(Playhead);
        if (SelectedHighlight is { Range: { } range } item)
        {
            var end = playhead < range.End ? range.End : Math.Min(ProjectDuration, playhead + range.Duration);
            if (SaveRange(item, new(playhead, end))) Announce($"In at {FormatSeconds(playhead)}.", HighlightActivityId, StudioAnnouncementKind.Information);
            return;
        }

        await AddHighlightAsync(model.GetHighlightFromPlayhead(Playhead));
    }

    /// <summary>
    /// Shift+O: the selected highlight's Out at the playhead, keeping its length when the In
    /// would come after. Without one selected, a new highlight that ends at the playhead.
    /// </summary>
    public async Task SetHighlightOutAtPlayheadAsync()
    {
        if (_session.Model is not { } model) return;
        var playhead = model.GetFinishedTime(Playhead);
        if (SelectedHighlight is { Range: { } range } item)
        {
            var start = playhead > range.Start ? range.Start : Math.Max(0, playhead - range.Duration);
            if (SaveRange(item, new(start, playhead))) Announce($"Out at {FormatSeconds(playhead)}.", HighlightActivityId, StudioAnnouncementKind.Information);
            return;
        }

        await AddHighlightAsync(model.GetHighlightToPlayhead(Playhead));
    }

    /// <summary>
    /// Where a lane block would be with one part dragged to a source time, without editing: the
    /// lane draws this while the pointer is down. In the selected clip's trimmed range.
    /// </summary>
    internal (double Start, double End)? HighlightTiming(int index, StudioLaneBlockPart part, double time)
    {
        if (index < 0 || index >= LaneHighlights.Count || _session.Model is not { } model || !double.IsFinite(time)) return null;
        var band = LaneHighlights[index].Band;
        var (low, high) = (model.TrimStart, model.TrimEnd);
        var shortest = Math.Max(FrameDuration, 1e-3);
        return part switch
        {
            StudioLaneBlockPart.Start => (Math.Clamp(time, low, Math.Max(low, band.End - shortest)), band.End),
            StudioLaneBlockPart.End => (band.Start, Math.Clamp(time, Math.Min(high, band.Start + shortest), high)),
            _ => Shift(band.Start, band.End, Math.Clamp(time, low, Math.Max(low, high - (band.End - band.Start))) - band.Start),
        };

        static (double, double) Shift(double start, double end, double by) => (start + by, end + by);
    }

    /// <summary>
    /// Commits a lane drag: one part of a lane highlight dragged to a source time of the selected
    /// clip. An edge keeps the other end where it is in the finished video; a move keeps the length.
    /// </summary>
    internal bool DragLaneHighlight(int index, StudioLaneBlockPart part, double time)
    {
        if (index < 0 || index >= LaneHighlights.Count || _session.Model is not { } model
            || LaneHighlights[index].Item is not { Range: { } range } item
            || HighlightTiming(index, part, time) is not { } draft)
        {
            return false;
        }

        var band = LaneHighlights[index].Band;
        StudioHighlightRange next = part switch
        {
            StudioLaneBlockPart.Start => new(model.GetFinishedTime(draft.Start), range.End),
            StudioLaneBlockPart.End => new(range.Start, model.GetFinishedTime(draft.End)),
            _ => Moved(range, model.GetFinishedTime(draft.Start) - model.GetFinishedTime(band.Start)),
        };
        return SaveRange(item, next);

        StudioHighlightRange Moved(StudioHighlightRange from, double by)
        {
            var shift = Math.Clamp(by, -from.Start, ProjectDuration - from.End);
            return new(from.Start + shift, from.End + shift);
        }
    }

    /// <summary>
    /// The times a dragged highlight edge snaps to on the selected clip, in its source time:
    /// the playhead, the trim, cuts, scenes, marked moments, the other highlights' edges, and
    /// chapter boundaries.
    /// </summary>
    internal IReadOnlyList<double> HighlightSnapTargets(int? draggedIndex)
    {
        if (_session.Model is not { } model) return [];
        var targets = new List<double> { Playhead, model.TrimStart, model.TrimEnd };
        foreach (var cut in Cuts)
        {
            targets.Add(cut.Start);
            targets.Add(cut.End);
        }

        foreach (var scene in model.Project.Scenes) targets.Add(scene.Start);
        var clip = SelectedClipId ?? StudioTimelineMap.SingleRecordingClipId;
        targets.AddRange(MarkedMoments.Where(moment => moment.ClipId == clip).Select(moment => moment.SourceTime));
        var lane = LaneHighlights;
        for (var index = 0; index < lane.Count; index++)
        {
            if (index == draggedIndex) continue;
            targets.Add(lane[index].Band.Start);
            targets.Add(lane[index].Band.End);
        }

        foreach (var chapter in HighlightChapters)
        {
            if (model.GetSelectedClipSourceTime(chapter.Start) is { } start) targets.Add(start);
            if (model.GetSelectedClipSourceTime(chapter.End) is { } end) targets.Add(end);
        }

        return targets;
    }

    /// <summary>Puts a highlight that needs review back on the video: what Fix proposes, as one undo step.</summary>
    public bool FixSelectedHighlight()
    {
        if (SelectedHighlight is not { NeedsReview: true } item || _session.Model is not { } model) return false;
        if (model.GetHighlightRepair(item) is not { } range)
        {
            ShowError("This highlight can't be placed again. Remove it, or mark a new one.");
            return false;
        }

        if (!SaveRange(item, range)) return false;
        Announce($"{item.Name} placed at {DescribeRange(SelectedHighlight ?? item)}.", HighlightActivityId, StudioAnnouncementKind.Information);
        return true;
    }

    public bool RemoveSelectedHighlight()
    {
        if (SelectedHighlight is not { } item || IsInGesture) return false;
        CommitCaptionText();
        if (!_session.RemoveHighlight(item.Id, item.SegmentId)) return false;
        _highlightSelection = null;
        Raise(HighlightSelectionPropertyNames);
        Announce($"{item.Name} removed.", HighlightActivityId, StudioAnnouncementKind.Information);
        return true;
    }

    public bool DuplicateSelectedHighlight()
    {
        if (SelectedHighlight is not { } item || IsInGesture) return false;
        CommitCaptionText();
        if (_session.DuplicateHighlight(item.Id, item.SegmentId) is not { } copy) return false;
        _highlightSelection = (copy, item.SegmentId);
        Raise(HighlightSelectionPropertyNames);
        Announce($"{SelectedHighlight?.Name ?? item.Name} added.", HighlightActivityId, StudioAnnouncementKind.Information);
        return true;
    }

    // Playing

    /// <summary>Plays the selected highlight once, from its In to its Out, or pauses it.</summary>
    public void PlaySelectedHighlight() => PlayHighlight(loop: false);

    /// <summary>Plays the selected highlight over and over, or stops it. L.</summary>
    public void LoopSelectedHighlight() => PlayHighlight(loop: true);

    private void PlayHighlight(bool loop)
    {
        if (SelectedHighlight is not { Range: { } range })
        {
            if (!HasSelectedHighlight) Announce("Select a highlight first.", HighlightActivityId, StudioAnnouncementKind.Information);
            return;
        }

        CommitCaptionText();
        if (IsPlayingSelected() && _session.IsLoopingRange == loop)
        {
            Pause();
            return;
        }

        _session.PlayRange(range, loop);
    }

    /// <summary>Puts the playhead on the selected highlight's In.</summary>
    public void JumpToSelectedHighlight()
    {
        if (SelectedHighlight is { } item) SelectAndShowHighlight(item);
    }

    // Make GIF and export

    /// <summary>
    /// The range Make GIF turns into a GIF: the selected highlight's, or that of a new highlight
    /// of the scene at the playhead, which is kept and selected. Null, after saying why, when none.
    /// </summary>
    public async Task<StudioGifRange?> PrepareHighlightGifRangeAsync()
    {
        if (SelectedHighlight is null && !await AddHighlightAtPlayheadAsync()) return null;
        if (SelectedHighlight is not { } item) return null;
        if (item.Range is not { } range)
        {
            ShowError("Fix this highlight's In and Out to make a GIF.");
            return null;
        }

        if (range.Duration > StudioProjectHighlights.MaxGifSeconds + 1e-6)
        {
            ShowError("A GIF can be at most 30 seconds. Shorten the highlight, or export it as a video.");
            return null;
        }

        return new StudioGifRange(range.Start, Math.Min(range.End, ProjectDuration));
    }

    /// <summary>Asks for a file and renders the selected highlight's range of the finished video to it.</summary>
    public async Task<StudioExportOutcome> ExportSelectedHighlightAsync()
    {
        CommitCaptionText();
        if (SelectedHighlight is not { } item || !_exportFlow.IsIdle || !_session.CanExport) return StudioExportOutcome.NotStarted;
        if (item.NeedsReview)
        {
            ShowExportError("Fix this highlight's In and Out to export it.");
            return StudioExportOutcome.NotStarted;
        }

        StudioExportTarget target;
        _exportFlow.TryBeginChoosing(StudioExportKind.Highlight);
        try
        {
            try
            {
                Pause();
                var saved = SavedProjectFile;
                var folder = saved is not null ? Path.GetDirectoryName(saved)! : _storage.OutputDirectory(CaptureType.Video);
                if (saved is not null && !Directory.Exists(folder)) folder = _storage.OutputDirectory(CaptureType.Video);
                if (ChooseExportFile is null) throw new InvalidOperationException("The Studio export file picker is not available.");
                var name = StudioPlanChapters.PublicTitle(item.Name) ?? ClipName;
                var path = await ChooseExportFile(folder, StudioProjectFolder.FolderName(name) + ".mp4");
                if (path is null) return StudioExportOutcome.Cancelled;
                target = StudioExportTarget.Capture(path);
                if (target.Length.HasValue)
                {
                    ShowExportError("Choose a new filename: a highlight export can't replace an existing file.");
                    return StudioExportOutcome.NotStarted;
                }
            }
            catch (Exception ex)
            {
                ShowExportError($"The export destination could not be chosen: {ex.Message}");
                return StudioExportOutcome.Failed;
            }

            _exportFlow.TryBeginRendering();
            var wasExporting = _session.IsExporting;
            var export = _session.ExportHighlightAsync(item.Id, item.SegmentId, () => target.Path, _settings.VideoCodec, target,
                new StudioExportChoice(_settings.StudioExportResolution, _settings.StudioExportQuality));
            if (!wasExporting && _session.IsExporting)
            {
                Announce("Exporting highlight.", "StudioExportStarted", StudioAnnouncementKind.Information);
            }

            var outcome = await export;
            if (outcome == StudioExportOutcome.Cancelled && !_session.IsClosed)
            {
                Announce("Export cancelled.", "StudioExportCancelled", StudioAnnouncementKind.Stopped);
            }

            return outcome;
        }
        finally
        {
            _exportFlow.Finish();
        }
    }

    // Helpers

    private bool SaveRange(StudioHighlightItem item, StudioHighlightRange range)
    {
        CommitCaptionText();
        if (!(range.Duration > 0))
        {
            ShowError("Choose an In before the Out.");
            ResyncHighlightBar();
            return false;
        }

        var saved = _session.SaveHighlight(item.Id, item.SegmentId, null, range) is not null;
        if (!saved) ResyncHighlightBar();
        return saved;
    }

    // A box that was given a value the editor did not take shows the real one again.
    private void ResyncHighlightBar() => _post(() => Raise(HighlightSelectionPropertyNames));

    private void RaiseHighlightPlayback() => Raise(HighlightPlaybackPropertyNames);

    internal static string DescribeHighlight(StudioHighlightItem item)
    {
        var kind = item.IsStep ? $"Step {item.Tag} highlight" : $"Highlight {item.Tag}";
        return item.Range is null
            ? $"{kind}, {item.Name}, needs review"
            : $"{kind}, {item.Name}, {DescribeRange(item)}";
    }

    private static string DescribeRange(StudioHighlightItem item) => item.Range is { } range
        ? $"{FormatSeconds(range.Start)} to {FormatSeconds(range.End)}"
        : "needs review";

    private static string FormatSeconds(double seconds) => StudioEditorModel.FormatTime(seconds);
}
