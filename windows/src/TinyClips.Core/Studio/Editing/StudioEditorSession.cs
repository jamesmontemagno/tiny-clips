using System.Diagnostics;
using TinyClips.Core.Models;
using TinyClips.Core.Reporting;
using TinyClips.Core.Services;
using TinyClips.Core.Studio.Preview;
using TinyClips.Core.Studio.Rendering;
using TinyClips.Core.Studio.Transcription;

namespace TinyClips.Core.Studio.Editing;

/// <summary>
/// Everything one Studio editor window does that is not user interface: opening the project,
/// editing it, the transport, autosave, export, saving the screen recording of a project it
/// cannot show, and what closing means.
/// </summary>
/// <remarks>
/// <para>
/// A session belongs to one thread, the one that created it, which is the UI thread in the app.
/// Every member is called there and every event is raised there. The preview and the exporter
/// answer on other threads, and so do timers, so the session comes back through the <c>post</c>
/// delegate it was given.
/// </para>
/// <para>
/// The preview always plays the whole recording, so <see cref="Playhead"/> is in source time. The
/// trim is applied here, by deciding where playback starts and where it stops.
/// </para>
/// </remarks>
public sealed partial class StudioEditorSession
{
    /// <summary>Shown when the project is there but its screen recording is not.</summary>
    public const string MissingRecordingMessage =
        "The original recording for this project is no longer on this PC, so it cannot be previewed or exported here.";

    /// <summary>
    /// Shown when the project itself is gone: removed by the storage rules, or deleted, since the
    /// window that offered to open it last looked.
    /// </summary>
    public const string MissingProjectMessage =
        "This project is no longer stored on this PC, so it cannot be opened in Studio. A video that was exported from it is not affected.";

    /// <summary>How long after the last edit the project is saved.</summary>
    public static readonly TimeSpan AutosaveDelay = TimeSpan.FromMilliseconds(600);

    private const int DeleteAttempts = 5;
    private static readonly TimeSpan DeleteRetryDelay = TimeSpan.FromMilliseconds(120);

    private readonly IStudioProjectStore _store;
    private readonly IStudioTimelineMediaStore? _timelineStore;
    private readonly IStudioPreviewFactory _previewFactory;
    private readonly IStudioExportService _exporter;
    private readonly ICaptureSettings _settings;
    private readonly Action<Action> _post;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _lifetime = new();

    private StudioEvents _events = new();
    private StudioProjectPaths? _paths;
    private IStudioPreview? _preview;

    // Whether the open preview was opened for a timeline project. Its clock is the project's for
    // a timeline and the recording's for a single recording, so it is reopened when this changes.
    private bool _previewIsTimeline;
    private int _previewGeneration;

    // Whether a preview is being opened to replace one that was let go of. A plan with nothing on
    // its timeline has no preview at all, and the first take that lands opens one.
    private bool _isPreviewOpening;

    // The clip the events belong to: null before they are read, empty for a single recording.
    private string? _eventsClipId;

    // The composition as the project file on disk had it when this editor last read or wrote it.
    // A flush that must not overwrite changes made elsewhere compares the file with it.
    private StudioEditableState? _persisted;
    private StudioTimelineChangeLease? _timelineLease;
    private EventHandler? _positionHandler;
    private EventHandler? _isPlayingHandler;
    private EventHandler<StudioPreviewFailedEventArgs>? _failedHandler;
    private ITimer? _saveTimer;
    private int _saveGeneration;
    private CancellationTokenSource? _exportCancellation;
    private Task _exportTask = Task.CompletedTask;
    private int _exportGeneration;
    private Task? _loadTask;
    private Task? _closeTask;
    private bool _hasUnsavedEdits;

    // The composition as it was when the project was opened, or last saved as a folder here.
    // Closing a saved project asks about changes since then, and Don't save goes back to it.
    private StudioEditableState? _projectSaveBaseline;
    private bool _isClosed;

    // Holds the editor while a background image is copied, so that an export, a save or another
    // edit cannot start before the image is taken in.
    private bool _isImportingBackground;
    private int? _selectedZoomIndex;
    private bool _geometryDragChanged;
    private double _playhead;

    // Read on the threads the preview raises its events on.
    private int _playGeneration;
    private int _isPositionPosted;

    /// <param name="projectId">The project to edit.</param>
    /// <param name="store">Where the project is kept.</param>
    /// <param name="previewFactory">Opens the live preview.</param>
    /// <param name="exporter">Renders the video and the poster image.</param>
    /// <param name="settings">Where a look saved as the default goes.</param>
    /// <param name="post">Runs an action on the session's thread, later. It may be called from any thread.</param>
    /// <param name="timeProvider">The clock behind the autosave delay. Tests pass one they control.</param>
    /// <param name="captionGenerator">Makes the captions. Without one the session cannot generate them.</param>
    /// <param name="timelineStore">Copies recordings into the project for a timeline. Defaults to the store itself when it is one.</param>
    public StudioEditorSession(
        string projectId,
        IStudioProjectStore store,
        IStudioPreviewFactory previewFactory,
        IStudioExportService exporter,
        ICaptureSettings settings,
        Action<Action> post,
        TimeProvider? timeProvider = null,
        IStudioCaptionGenerator? captionGenerator = null,
        IStudioTimelineMediaStore? timelineStore = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectId);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(previewFactory);
        ArgumentNullException.ThrowIfNull(exporter);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(post);

        ProjectId = projectId;
        _store = store;
        _timelineStore = timelineStore ?? store as IStudioTimelineMediaStore;
        _previewFactory = previewFactory;
        _exporter = exporter;
        _settings = settings;
        _post = post;
        _captionGenerator = captionGenerator;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    // Events

    /// <summary>Raised after anything a window shows has changed. The arguments say which part.</summary>
    public event EventHandler<StudioEditorChangedEventArgs>? Changed;

    /// <summary>Raised once an export has finished and its link is recorded in the project.</summary>
    public event EventHandler<StudioExportedEventArgs>? Exported;

    /// <summary>
    /// Raised once an audio-only export has written its file. The project is not changed: an
    /// audio file is not one of its exports.
    /// </summary>
    public event EventHandler<StudioExportedEventArgs>? AudioExported;

    /// <summary>
    /// Raised with a sentence for the user when saving, exporting or deleting failed, or when
    /// the screen recording could not be saved and the session had closed by then.
    /// </summary>
    public event EventHandler<StudioEditorErrorEventArgs>? ErrorReported;

    // State

    public string ProjectId { get; }

    /// <summary>The project's folder once it has loaded.</summary>
    public string? ProjectDirectory => _paths?.ProjectDirectory;

    /// <summary>The background image's full path, when the project names one that is in its folder.</summary>
    public string? BackgroundImagePath =>
        Model?.Project.Canvas.Background.Image is { } name
        && StudioProjectJson.IsPlainFileName(name)
        && _paths is { } paths
        && File.Exists(Path.Combine(paths.ProjectDirectory, name))
            ? Path.Combine(paths.ProjectDirectory, name)
            : null;

    public StudioEditorLoadState State { get; private set; } = StudioEditorLoadState.Loading;

    /// <summary>Why the project cannot be shown. Empty unless <see cref="State"/> is Unavailable.</summary>
    public string UnavailableMessage { get; private set; } = string.Empty;

    /// <summary>
    /// Whether a project that cannot be shown still has its screen recording, to be saved as a
    /// video of its own (<see cref="StudioScreenRecording"/>). False unless <see cref="State"/>
    /// is Unavailable.
    /// </summary>
    public bool HasScreenRecordingToSave { get; private set; }

    /// <summary>The editor state. Null until the project has been read.</summary>
    public StudioEditorModel? Model { get; private set; }

    public StudioProject? Project => Model?.Project;

    /// <summary>
    /// The whole project, authoritative for saving, exporting and agents: for a timeline, every
    /// clip and the registry of sources. <see cref="Project"/> is the clip the inspectors edit.
    /// Each read is a detached copy that is free to change.
    /// </summary>
    public StudioProject? Manifest => Model is not { } model ? null
        : Detach(!_hasUnsavedEdits && _persisted is not null ? _persisted.ApplyTo(model.Manifest) : model.Manifest);

    /// <summary>Whether the project is a timeline of clips rather than one recording.</summary>
    public bool IsTimeline => Model?.IsTimeline ?? false;

    /// <summary>The live preview, for the view that shows it. Null until the session is ready, and while it is being reopened.</summary>
    public IStudioPreview? Preview => _narrationPreview ?? _preview;

    /// <summary>
    /// Where the editor is in the active clip's recording, in source time. It moves at once when
    /// the user seeks, steps or scrubs, and follows the preview only while that is playing.
    /// <see cref="ProjectPlayhead"/> is the same place on the project's timeline.
    /// </summary>
    public double Playhead
    {
        get => _playhead;
        private set
        {
            // The model is told as well: its layout controls change the scene the playhead is in.
            _playhead = value;
            if (Model is { } model)
            {
                model.SceneTime = value;
            }
        }
    }

    public bool IsPlaying { get; private set; }

    /// <summary>
    /// The playhead on the project's timeline, with cuts, speed changes and joins applied. For a
    /// single recording it is the output time.
    /// </summary>
    public double ProjectPlayhead => Model?.GetProjectTime(Playhead) ?? 0;

    /// <summary>The length of the project's own timeline.</summary>
    public double ProjectDuration => Model?.ProjectDuration ?? 0;

    public bool IsExporting { get; private set; }

    /// <summary>How far the running export is, from 0 to 1.</summary>
    public double ExportProgress { get; private set; }

    public bool IsReady => State == StudioEditorLoadState.Ready;

    /// <summary>
    /// Whether edits, the transport and export are accepted: ready, not exporting, not being
    /// saved as a folder, not closed, and not held for a change to the timeline that is being
    /// prepared (<see cref="BeginTimelineChange"/>).
    /// </summary>
    public bool IsEditable => IsReady && !IsExporting && !IsSavingProjectFolder && !_isClosed && _timelineLease is null && !_isImportingBackground;

    public bool CanUndo => IsEditable && Model is { CanUndo: true };

    public bool CanRedo => IsEditable && Model is { CanRedo: true };

    // Not while captions are being made: they are put in the project when they are done, and a
    // running export would refuse the edit.
    public bool CanExport => IsEditable && !IsGeneratingCaptions && Model is { IsPlanOnly: false, ProjectDuration: > 0 };

    /// <summary>
    /// Whether adding a zoom at the playhead has a zoom to answer with: one fits there, or one is
    /// already there to select.
    /// </summary>
    public bool CanAddZoomAtPlayhead => IsEditable && Model is { } model && model.CanAddZoom(Playhead);

    public bool HasCamera => Model?.HasCamera ?? false;

    public bool HasNeverExported => Model?.HasNeverExported ?? false;

    /// <summary>Whether the project is pinned against automatic cleanup.</summary>
    public bool KeepSources => Model?.Manifest.KeepSources ?? false;

    /// <summary>True from an edit until it has been written to the project on disk.</summary>
    public bool HasUnsavedEdits => _hasUnsavedEdits;

    /// <summary>True once <see cref="CloseAsync"/> has been called.</summary>
    public bool IsClosed => _isClosed;

    /// <summary>
    /// The zoom the inspector shows, as its place in <see cref="StudioProject.Zooms"/>, or null.
    /// It stays on its zoom while edits, undo and redo change the list around it.
    /// </summary>
    public int? SelectedZoomIndex =>
        _selectedZoomIndex is { } index && Model is { } model && index >= 0 && index < model.Project.Zooms.Length
            ? index
            : null;

    public StudioZoom? SelectedZoom => SelectedZoomIndex is { } index ? Model?.Project.Zooms[index] : null;

    /// <summary>Whether the recording has clicks to suggest zooms from. One of a window has none.</summary>
    public bool HasClicks => _events.Clicks is { Length: > 0 };

    /// <summary>Whether the recording has pointer positions for a zoom to follow. One of a window has none.</summary>
    public bool HasPointerPositions => _events.Cursor is { Length: > 0 };

    /// <summary>
    /// Whether the selected clip was recorded without the pointer in its video, so Studio draws
    /// it and its pointer settings apply (section 6.11).
    /// </summary>
    public bool HasStudioPointer => StudioPointer.IsDrawnByStudio(_events);

    // Text

    /// <summary>The project name, or "Untitled recording".</summary>
    public string ClipName => StudioEditorText.GetClipName(Project?.Name);

    /// <summary>The playhead and the length of the project, in project time: <c>0:02.5 / 0:10.0</c>.</summary>
    public string TimeText => Model is { } model
        ? StudioEditorText.GetTimeText(model.GetProjectTime(Playhead), model.ProjectDuration)
        : StudioEditorText.GetTimeText(0, 0);

    /// <summary>
    /// The pixel size the editor lays the canvas out at: the canvas, limited on its long side.
    /// What an export comes to depends on the resolution chosen for it.
    /// </summary>
    public StudioSize CanvasSize => Model is { } model
        ? StudioExportLimits.GetExportSize(model.Manifest)
        : new StudioSize(1920, 1080);

    /// <summary>The camera bubble on a canvas of the given size, while the bubble layout is showing.</summary>
    public StudioFrameRect? GetBubbleRect(double canvasWidth, double canvasHeight) =>
        Model is { EffectiveLayout: StudioLayout.Bubble } model ? model.GetBubbleRect(canvasWidth, canvasHeight) : null;

    // Loading

    /// <summary>
    /// Opens the project and its preview. The returned task finishes when the session is ready or
    /// unavailable. It never fails. Calling it again returns the same task.
    /// </summary>
    public Task LoadAsync() => _loadTask ??= LoadCoreAsync(null, null);

    public Task LoadFromTrimmerAsync(StudioTrimmerDraft draft, double initialSourceTime) =>
        _loadTask ??= LoadCoreAsync(draft, initialSourceTime);

    private async Task LoadCoreAsync(StudioTrimmerDraft? draft, double? initialSourceTime)
    {
        if (_isClosed)
        {
            return;
        }

        global::TinyClips.Core.Capture.CaptureFlowTrace.Mark("studio load: begin");
        StudioEditorModel model;
        StudioProjectPaths paths;
        try
        {
            var opened = _store.MarkOpened(ProjectId);
            if (draft is not null && !draft.Matches(opened))
                throw new StudioProjectStaleException();
            paths = _store.GetPaths(opened);
            // A v1 editor sorts scenes and clamps ranges for display. Those are not disk edits.
            _persisted = StudioEditableState.From(opened);
            model = new StudioEditorModel(opened);
        }
        catch (Exception ex)
        {
            // A project file that is not there says so in the words of the file system, with a
            // path nobody has seen before. Anything else is said as it is.
            SetUnavailable(ex is FileNotFoundException or DirectoryNotFoundException ? MissingProjectMessage : ex.Message);
            return;
        }

        _paths = paths;
        Model = model;
        _projectSaveBaseline = model.EditableState;
        global::TinyClips.Core.Capture.CaptureFlowTrace.Mark("studio load: project file read");

        if (!HasAllRecordings(model.Manifest, paths))
        {
            SetUnavailable(MissingRecordingMessage);
            return;
        }

        _events = LoadEvents(model);
        global::TinyClips.Core.Capture.CaptureFlowTrace.Mark("studio load: events read");

        if (model.IsPlanOnly)
        {
            // Nothing is recorded yet, so there is nothing to preview.
            await PostAsync(() => AttachWithoutPreview(model)).ConfigureAwait(false);
            return;
        }

        IStudioPreview? preview = null;
        try
        {
            _previewIsTimeline = model.IsTimeline;
            preview = await _previewFactory.OpenAsync(model.Manifest, _events, paths, _lifetime.Token).ConfigureAwait(false);
            if (initialSourceTime is { } time)
            {
                if (preview is not IStudioInitialSeek seek)
                    throw new InvalidOperationException("This preview can't confirm the selected frame.");
                await seek.SeekAndConfirmAsync(time, _lifetime.Token).ConfigureAwait(false);
            }
            global::TinyClips.Core.Capture.CaptureFlowTrace.Mark("studio load: preview opened");
        }
        catch (Exception ex)
        {
            if (preview is not null) await DisposeQuietlyAsync(preview).ConfigureAwait(false);
            global::TinyClips.Core.Capture.CaptureFlowTrace.Mark($"studio load: preview failed to open ({ex.GetType().Name})");
            await PostAsync(() =>
            {
                if (!_isClosed)
                {
                    SetUnavailable(ex.Message);
                }
            }).ConfigureAwait(false);
            return;
        }

        await PostAsync(() => AttachPreview(preview, model, initialSourceTime)).ConfigureAwait(false);
    }

    // A single recording has one file to find. A timeline has one for every clip, wherever its
    // source was copied to.
    private static bool HasAllRecordings(StudioProject project, StudioProjectPaths paths)
    {
        if (project.SchemaVersion < 2)
        {
            return File.Exists(paths.ScreenPath);
        }

        try
        {
            return project.Timeline!.Clips.All(clip =>
                File.Exists(StudioTimelineProjection.PathsForClip(project, paths, clip.Id).ScreenPath));
        }
        catch (StudioProjectInvalidException)
        {
            return false;
        }
    }

    /// <summary>
    /// Clicks and cursor samples are optional: a project without readable events has none. A
    /// timeline has them per source, so these are the selected clip's.
    /// </summary>
    private StudioEvents LoadEvents(StudioEditorModel model)
    {
        _eventsClipId = model.SelectedClipId ?? string.Empty;
        try
        {
            return model.SelectedClipId is { } clipId && _paths is { } paths
                ? StudioTimelineProjection.EventsForClip(model.Manifest, paths, clipId)
                : _store.LoadEvents(ProjectId);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio events could not be read for {ProjectId}: {ex.Message}");
            return new StudioEvents();
        }
    }

    // The events follow the clip the inspectors edit.
    private void RefreshEvents()
    {
        if (Model is { } model && !string.Equals(_eventsClipId, model.SelectedClipId ?? string.Empty, StringComparison.Ordinal))
        {
            _events = LoadEvents(model);
        }
    }

    private void HookPreview(IStudioPreview preview)
    {
        _preview = preview;
        _shownUnfaded = null;
        _positionHandler = (_, _) => OnPreviewPositionRaised(preview);
        _isPlayingHandler = (_, _) => OnPreviewIsPlayingRaised(preview);
        _failedHandler = (_, e) => OnPreviewFailedRaised(preview, e.Message);
        preview.PositionChanged += _positionHandler;
        preview.IsPlayingChanged += _isPlayingHandler;
        preview.Failed += _failedHandler;
    }

    private void AttachPreview(IStudioPreview preview, StudioEditorModel model, double? initialSourceTime)
    {
        if (_isClosed)
        {
            _ = DisposeQuietlyAsync(preview);
            return;
        }

        HookPreview(preview);

        // The contract has no separate mute call: muting is part of the project the preview draws.
        preview.UpdateProject(model.Manifest);
        _inspectorPanel = StudioInspectorPanels.GetInitial(model.HasCamera);
        State = StudioEditorLoadState.Ready;
        if (initialSourceTime is { } time)
        {
            Playhead = time;
        }
        else if (model.IsTimeline)
        {
            SeekProject(0, null);
        }
        else
        {
            Seek(model.TrimStart);
        }

        RaiseChanged(StudioEditorChanges.All);
        global::TinyClips.Core.Capture.CaptureFlowTrace.Mark("studio load: editor ready on UI thread");
    }

    private void AttachWithoutPreview(StudioEditorModel model)
    {
        if (_isClosed)
        {
            return;
        }

        _previewIsTimeline = true;
        _inspectorPanel = StudioInspectorPanels.GetInitial(model.HasCamera);
        State = StudioEditorLoadState.Ready;
        Playhead = 0;
        RaiseChanged(StudioEditorChanges.All);
    }

    // A plan whose timeline has emptied, by removing or skipping its last recorded segment or
    // deleting its last take, lets go of the preview and of one that is being opened.
    private void ReleasePreviewForPlan()
    {
        if (_preview is null && !_isPreviewOpening)
        {
            return;
        }

        var old = DetachPreview();
        ++_previewGeneration;
        _isPreviewOpening = false;
        if (old is not null)
        {
            _ = DisposeQuietlyAsync(old);
        }

        RaiseChanged(StudioEditorChanges.Preview | StudioEditorChanges.Playback);
    }

    // Hands the project to the preview after an edit. A preview is of one kind of project: its
    // clock is the recording's for a single recording and the project's for a timeline, and it
    // draws the one or the other. An edit, an undo or an adopted change that makes a single
    // recording a timeline, or the other way round, therefore replaces the preview, and the view
    // that shows it is told to bind its surface to the new one (StudioEditorChanges.Preview).
    private void SyncPreview()
    {
        if (Model is not { } model)
        {
            return;
        }

        if (TrimDraft is { } draft)
        {
            ShowTrimDraft(model, draft);
            return;
        }

        if (model.IsPlanOnly)
        {
            ReleasePreviewForPlan();
            return;
        }

        if (_preview is not { } preview)
        {
            // The first take of a plan has landed, or the plan's timeline has clips again.
            if (IsReady && !_isPreviewOpening && !_isClosed)
            {
                ReopenPreview(model);
            }

            return;
        }

        if (model.IsTimeline == _previewIsTimeline)
        {
            // Before the project, so a selected annotation that has just been given a fade is never drawn faded.
            SyncUnfadedAnnotation(IsPlaying);
            preview.UpdateProject(model.Manifest);

            // The timeline keeps the project clock where it was, but an edit that moves the
            // selected clip, or changes how much of it plays before the playhead, moves the
            // playhead's place on the timeline. A playing preview is the clock the playhead follows.
            if (model.IsTimeline && !IsPlaying)
            {
                var projectTime = model.GetProjectTime(Playhead);
                if (!(Math.Abs(preview.Position - projectTime) < model.ProjectFrameDuration / 2))
                {
                    preview.Seek(projectTime);
                }
            }

            return;
        }

        ReopenPreview(model);
    }

    private void ReopenPreview(StudioEditorModel model)
    {
        var old = DetachPreview();
        var generation = ++_previewGeneration;
        RefreshEvents();
        RaiseChanged(StudioEditorChanges.Preview | StudioEditorChanges.Playback);
        if (_paths is { } paths)
        {
            _isPreviewOpening = true;
            _ = ReopenPreviewAsync(old, model.Manifest, _events, paths, model.IsTimeline, generation);
        }
        else if (old is not null)
        {
            _ = DisposeQuietlyAsync(old);
        }
    }

    private async Task ReopenPreviewAsync(
        IStudioPreview? old,
        StudioProject project,
        StudioEvents events,
        StudioProjectPaths paths,
        bool isTimeline,
        int generation)
    {
        // The old preview holds the media files open: it lets go of them first.
        if (old is not null)
        {
            await DisposeQuietlyAsync(old).ConfigureAwait(false);
        }

        IStudioPreview preview;
        try
        {
            if (_isClosed || generation != Volatile.Read(ref _previewGeneration))
            {
                return;
            }

            preview = await _previewFactory.OpenAsync(project, events, paths, _lifetime.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await PostAsync(() =>
            {
                if (!_isClosed && generation == _previewGeneration)
                {
                    _isPreviewOpening = false;
                    SetUnavailable(ex.Message);
                }
            }).ConfigureAwait(false);
            return;
        }

        await PostAsync(() => AttachReopenedPreview(preview, isTimeline, generation)).ConfigureAwait(false);
    }

    private void AttachReopenedPreview(IStudioPreview preview, bool isTimeline, int generation)
    {
        if (_isClosed || generation != _previewGeneration || Model is not { } model)
        {
            _ = DisposeQuietlyAsync(preview);
            return;
        }

        _isPreviewOpening = false;
        if (model.IsPlanOnly)
        {
            _ = DisposeQuietlyAsync(preview);
            RaiseChanged(StudioEditorChanges.Preview | StudioEditorChanges.Playback);
            return;
        }

        _previewIsTimeline = isTimeline;
        HookPreview(preview);
        if (model.IsTimeline != isTimeline)
        {
            // The project crossed again while the preview was opening.
            ReopenPreview(model);
            return;
        }

        // Edits made while there was no preview are in the manifest, and the playhead is where it was.
        SyncUnfadedAnnotation(IsPlaying);
        preview.UpdateProject(model.Manifest);
        if (model.IsTimeline)
        {
            SeekProject(model.GetProjectTime(Playhead), model.SelectedClipId);
        }
        else
        {
            Seek(Playhead);
        }

        RaiseChanged(StudioEditorChanges.Preview | StudioEditorChanges.Playback);
    }

    private void SetUnavailable(string? message)
    {
        State = StudioEditorLoadState.Unavailable;
        UnavailableMessage = string.IsNullOrWhiteSpace(message) ? "The project could not be opened." : message;
        HasScreenRecordingToSave = FindScreenRecordingQuietly();
        if (HasScreenRecordingToSave && Model?.Manifest.SchemaVersion >= 3)
            UnavailableMessage += " Saving the screen recording recovers the unedited original, including muted sound, without narration.";
        IsPlaying = false;
        RaiseChanged(StudioEditorChanges.All);
    }

    private bool FindScreenRecordingQuietly()
    {
        try
        {
            return _store.FindScreenRecording(ProjectId) is not null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio could not look for the screen recording of {ProjectId}: {ex.Message}");
            return false;
        }
    }

    // Edits

    /// <summary>
    /// True from <see cref="BeginGesture"/> to <see cref="EndGesture"/>: a pointer is dragging
    /// something, and all it changes is one undo step. The keys that change the project wait
    /// until it is over (<see cref="StudioShortcutInput.IsDragging"/>).
    /// </summary>
    public bool IsInGesture => Model is { IsGroupingEdits: true };

    /// <summary>Starts a gesture such as a drag. Everything until <see cref="EndGesture"/> is one undo step.</summary>
    public void BeginGesture()
    {
        if (IsEditable)
        {
            _annotationPasteGeneration++;
            Model?.BeginEditingGroup();
        }
    }

    public void EndGesture()
    {
        if (Model is not { IsGroupingEdits: true } model)
        {
            return;
        }

        var couldUndo = model.CanUndo;
        var couldRedo = model.CanRedo;
        model.CommitEditingGroup();
        if (TrimDraft is { } draft)
        {
            // The group was empty. One ordinary edit now owns history, preview and autosave.
            _annotationPreviewPending = false;
            FinishAnnotationPreview();
            TrimDraft = null;
            if (model.SelectedClipId == draft.ClipId)
            {
                if (draft.IsStart) SetTrimStart(draft.Edge);
                else SetTrimEnd(draft.Edge);
            }
            if (_hasUnsavedEdits && _saveTimer is null) ScheduleSave();
            RaiseChanged(StudioEditorChanges.TrimDraft);
            return;
        }
        var audioClipGainChanged = _audioClipGainGestureChanged;
        _audioClipGainGestureChanged = false;
        if (audioClipGainChanged) _annotationPreviewPending = false; // The full update below carries the final gain.
        FinishAnnotationPreview();
        if (_voiceCleanupPreviewPending || audioClipGainChanged)
        {
            _voiceCleanupPreviewPending = false;
            if (!_isClosed) SyncPreview();
        }
        var geometryDragChanged = _geometryDragChanged;
        if (geometryDragChanged)
        {
            _geometryDragChanged = false;
            if (!_isClosed && _hasUnsavedEdits)
            {
                ScheduleSave();
            }
        }
        if (geometryDragChanged || model.CanUndo != couldUndo || model.CanRedo != couldRedo)
        {
            RaiseChanged(StudioEditorChanges.Project);
        }
    }

    public void Undo() => Edit(static model => model.Undo());

    public void Redo() => Edit(static model => model.Redo());

    public void SetLayout(StudioLayout layout) => EditCurrentScene(model => model.SetLayout(layout));

    public void SetCanvasAspect(StudioCanvasAspect aspect) => Edit(model => model.SetCanvasAspect(aspect));
    public void SetCanvasSize(StudioCanvasDimensions? size) => Edit(model => model.SetCanvasSize(size));

    public void SetCanvasPadding(double value) =>
        EditCanvasGesture(StudioEditorChanges.CanvasPadding, model => model.SetCanvasPadding(value));

    public void SetGradientDirection(double degrees) => EditCanvasGesture(StudioEditorChanges.GradientDirection, model =>
    {
        var background = model.Project.Canvas.Background;
        model.SetBackground(StudioBackgroundStyle.Gradient, null, background.Primary, background.Secondary,
            gradientDirectionDegrees: degrees);
    });

    /// <summary>
    /// Fills the canvas with a solid or gradient preset. The preset's id is stored next to the
    /// colors, which are <c>#RRGGBB</c>. A solid uses <paramref name="primary"/> only. Other
    /// styles are ignored.
    /// </summary>
    public void SetBackgroundPreset(StudioBackgroundStyle style, string presetId, string primary, string? secondary = null)
    {
        SetBackground(style, presetId, primary, style == StudioBackgroundStyle.Solid ? null : secondary);
    }

    public void SetBackground(
        StudioBackgroundStyle style,
        string? preset,
        string primary,
        string? secondary = null,
        double? gradientDirectionDegrees = null,
        string? image = null)
    {
        switch (style)
        {
            case StudioBackgroundStyle.Solid:
                Edit(model => model.SetBackground(StudioBackgroundStyle.Solid, preset, primary, secondary, image, gradientDirectionDegrees));
                break;
            case StudioBackgroundStyle.Gradient:
                Edit(model => model.SetBackground(StudioBackgroundStyle.Gradient, preset, primary, secondary, image, gradientDirectionDegrees));
                break;
        }
    }

    /// <summary>
    /// Fills the canvas with <paramref name="fileName"/>, an image already in the project folder.
    /// The colors stay in the project, for a missing image and for going back to a color.
    /// </summary>
    public void SetBackgroundImage(string fileName)
    {
        if (!StudioProjectJson.IsPlainFileName(fileName))
        {
            return;
        }

        Edit(model =>
        {
            var current = model.Project.Canvas.Background;
            model.SetBackground(StudioBackgroundStyle.Image, null, current.Primary, current.Secondary, fileName);
        });
    }

    /// <summary>
    /// Copies the image at <paramref name="sourcePath"/> into the project folder and fills the
    /// canvas with it as one edit. The editor is held while the image is copied: nothing else can
    /// be edited, exported or saved until it is taken in. Throws <see cref="InvalidDataException"/>
    /// for an image Studio cannot use. Returns false when the editor could not take it, because
    /// it was busy or closed.
    /// </summary>
    public async Task<bool> ImportBackgroundImageAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        if (!IsEditable || IsInGesture || _paths is not { } paths)
        {
            return false;
        }

        PausePreview();
        _isImportingBackground = true;
        RaiseChanged(StudioEditorChanges.State);
        string fileName;
        try
        {
            fileName = await Task.Run(
                () => StudioBackgroundImageImporter.Import(sourcePath, paths.ProjectDirectory, cancellationToken),
                cancellationToken);
        }
        finally
        {
            _isImportingBackground = false;
            RaiseChanged(StudioEditorChanges.State);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!IsEditable)
        {
            return false;
        }

        SetBackgroundImage(fileName);
        return true;
    }

    /// <summary>
    /// No background: the canvas is black, as in a recording made without Studio. The colors stay
    /// in the project.
    /// </summary>
    public void RemoveBackground() => Edit(static model =>
    {
        var current = model.Project.Canvas.Background;
        model.SetBackground(StudioBackgroundStyle.None, null, current.Primary, current.Secondary);
    });

    public void SetScreenCornerRadius(double value) => Edit(model => model.SetScreenCornerRadius(value));

    public void SetScreenShadow(double value) => Edit(model => model.SetScreenShadow(value));

    public void SetScreenCrop(StudioRect? crop) => Edit(model => model.SetScreenCrop(crop));

    public void ClearScreenCrop() => Edit(static model => model.ClearScreenCrop());

    /// <summary>
    /// Moves one edge of the screen crop to cut off a fraction of the frame. This is what a
    /// slider of the Screen panel's Crop group does, and an edge that moves while the group is
    /// open leaves it open (see <see cref="IsScreenCropOpen"/>).
    /// </summary>
    public void SetScreenCropInset(StudioCropEdge edge, double value)
    {
        var wasOpen = IsScreenCropOpen;
        Edit(model =>
        {
            var before = model.ScreenCropInsets;
            model.SetScreenCropInset(edge, value);
            if (wasOpen && model.ScreenCropInsets != before)
            {
                _isScreenCropOpen = true;
            }
        });
    }

    public void SetCameraShape(StudioCameraShape shape) => Edit(model => model.SetCameraShape(shape));

    public void SetCameraCornerRadius(double value) => Edit(model => model.SetCameraCornerRadius(value));

    public void SetCameraBubbleSize(double value) => EditCurrentScene(model => model.SetCameraBubbleSize(value));

    /// <summary>Snaps the bubble to a corner, clearing its offsets.</summary>
    public void SetCameraAnchor(StudioAnchor anchor) => EditCurrentScene(model => model.SetCameraAnchor(anchor));

    public void SetCameraBubbleOffsets(double x, double y) => EditCurrentScene(model => model.SetCameraBubbleOffsets(x, y));

    /// <summary>Moves the bubble sideways from its corner. The other offset stays as the scene has it.</summary>
    public void SetCameraBubbleOffsetX(double x) =>
        EditCurrentScene(model => model.SetCameraBubbleOffsets(x, model.CurrentScene.Bubble.OffsetY));

    /// <summary>Moves the bubble up or down from its corner. The other offset stays as the scene has it.</summary>
    public void SetCameraBubbleOffsetY(double y) =>
        EditCurrentScene(model => model.SetCameraBubbleOffsets(model.CurrentScene.Bubble.OffsetX, y));

    /// <summary>
    /// Moves the bubble so its top-left corner is at a point in canvas pixels. This is what a
    /// drag of the camera in the preview does, so the inspector shows the Camera panel.
    /// </summary>
    public void MoveBubbleTopLeft(double x, double y, double canvasWidth, double canvasHeight)
    {
        if (IsEditable)
        {
            ShowInspectorPanel(StudioInspectorPanel.Camera);
        }

        HoldSceneForDrag();
        EditCanvasGesture(StudioEditorChanges.CameraPlacement, model => model.MoveBubbleTopLeft(x, y, canvasWidth, canvasHeight));
    }

    public void SetCameraMirror(bool isMirrored) => Edit(model => model.SetCameraMirror(isMirrored));

    /// <summary>Keeps, blurs or takes away everything in the camera picture that is not a person.</summary>
    public void SetCameraCutout(StudioCameraCutout cutout) => Edit(model => model.SetCameraCutout(cutout));

    public void SetCameraBorderWidth(double value) => Edit(model => model.SetCameraBorderWidth(value));

    public void SetCameraShadow(double value) => Edit(model => model.SetCameraShadow(value));

    public void SetCameraCrop(StudioRect? crop) => Edit(model => model.SetCameraCrop(crop));

    public void ClearCameraCrop() => Edit(static model => model.ClearCameraCrop());

    /// <summary>
    /// Moves one edge of the camera crop to cut off a fraction of the frame, as
    /// <see cref="SetScreenCropInset"/> does for the screen: an edge that moves while the Camera
    /// panel's Crop group is open leaves it open.
    /// </summary>
    public void SetCameraCropInset(StudioCropEdge edge, double value)
    {
        var wasOpen = IsCameraCropOpen;
        Edit(model =>
        {
            var before = model.CameraCropInsets;
            model.SetCameraCropInset(edge, value);
            if (wasOpen && model.CameraCropInsets != before)
            {
                _isCameraCropOpen = true;
            }
        });
    }

    public void SetSideBySide(StudioCameraSide cameraSide, double fraction) =>
        EditCurrentScene(model => model.SetSideBySide(cameraSide, fraction));

    /// <summary>
    /// Sets how much of the canvas the camera takes side by side. Its side stays as the scene has it.
    /// </summary>
    public void SetCameraShare(double fraction) =>
        EditCurrentScene(model => model.SetSideBySide(model.CurrentScene.Split.CameraSide, fraction));

    public void SetMuted(bool isMuted) => Edit(model => model.SetMuted(isMuted));

    public void SetVolume(double value) => Edit(model => model.SetVolume(value));

    public void SetClickRingsEnabled(bool isEnabled) => Edit(model => model.SetClickRingsEnabled(isEnabled));

    public void SetClickRingColor(string value) => Edit(model => model.SetClickRingColor(value));
    public void SetClickRingSize(double value) => Edit(model => model.SetClickRingSize(value));
    public void SetClickRingStroke(double value) => Edit(model => model.SetClickRingStroke(value));
    public void SetClickRingOpacity(double value) => Edit(model => model.SetClickRingOpacity(value));
    public void SetClickRingDuration(double value) => Edit(model => model.SetClickRingDuration(value));
    public void SetClickStyle(StudioClickStyle style) => Edit(model => model.SetClickStyle(style));
    public void SetCursorClickBounce(bool enabled) => Edit(model => model.SetCursorClickBounce(enabled));
    public void SetCursorClickBounceStyle(StudioClickBounceStyle style) => Edit(model => model.SetCursorClickBounceStyle(style));

    /// <summary>The amount of the click bounce. Dragging its slider samples the preview and saves once on release.</summary>
    public void SetCursorClickBounceAmount(double amount) =>
        EditCanvasGesture(StudioEditorChanges.PointerBounceAmount, model => model.SetCursorClickBounceAmount(amount));

    public void SetBrandingEnabled(bool isEnabled) => Edit(model => model.SetBrandingEnabled(isEnabled));

    public void SetCursorEnabled(bool isEnabled) => Edit(model => model.SetCursorEnabled(isEnabled));

    public void SetCursorSize(double size) =>
        EditCanvasGesture(StudioEditorChanges.PointerSize, model => model.SetCursorSize(size));

    public void SetCursorSmoothing(double smoothing) => Edit(model => model.SetCursorSmoothing(smoothing));

    public void SetCursorHideWhenIdle(bool hide) => Edit(model => model.SetCursorHideWhenIdle(hide));

    public void SetCursorIdleDelay(double seconds) => Edit(model => model.SetCursorIdleDelay(seconds));

    // Zooms. An index is a zoom's place in Project.Zooms, which is kept in time order. Every edit
    // answers with the place the zoom has afterwards, or none when it is gone. An edit that is
    // refused, because the project cannot be edited just now, leaves the zoom where it was.
    //
    // One zoom can be selected, or one cut, or one speed change, never two of them. An edit to the
    // selected zoom takes the selection with it, and so does adding a zoom. Through every other
    // edit, and undo and redo, the selection follows its zoom as StudioEditorModel.FindZoomFollowing
    // finds it, or lets go when the zoom is gone.

    // What is selected. At most one of the four is not null.
    private (int? Zoom, int? Cut, int? Speed, int? Annotation) Selection => (SelectedZoomIndex, SelectedCutIndex, SelectedSpeedIndex, SelectedAnnotationIndex);

    /// <summary>The zoom that contains a source time, or null.</summary>
    public int? GetZoomIndexAt(double sourceTime) => Model?.GetZoomIndexAt(sourceTime);

    /// <summary>
    /// Selects a zoom, or none with null or a place that has no zoom. The playhead stays. A
    /// selected cut or speed change is let go when a zoom is selected, and the inspector shows
    /// the Zoom panel, also for the zoom that was selected already. The panel is said before
    /// the selection (see <see cref="ShowInspectorPanel"/>).
    /// </summary>
    public void SelectZoom(int? index)
    {
        var before = Selection;
        _selectedZoomIndex = index;
        _selectedZoomIndex = SelectedZoomIndex;
        if (_selectedZoomIndex is not null)
        {
            _selectedCutIndex = null;
            _selectedSpeedIndex = null;
            _selectedAnnotationIndex = null;
            ShowInspectorPanel(StudioInspectorPanel.Zoom);
        }

        if (Selection != before)
        {
            RaiseChanged(StudioEditorChanges.Selection);
        }
    }

    /// <summary>
    /// Lets go of whatever is selected: a zoom, a cut, a speed change, or an annotation. The playhead stays. A
    /// press on an empty part of a lane does this: selecting no zoom alone would leave a selected
    /// cut as it is.
    /// </summary>
    public void SelectNothing()
    {
        var before = Selection;
        _selectedZoomIndex = null;
        _selectedCutIndex = null;
        _selectedSpeedIndex = null;
        _selectedAnnotationIndex = null;
        if (Selection != before)
        {
            RaiseChanged(StudioEditorChanges.Selection);
        }
    }

    /// <summary>
    /// Selects the zoom after the selected one and shows it. With nothing selected, the zoom at
    /// the playhead or the first one after it. False when there is none.
    /// </summary>
    public bool SelectNextZoom() => SelectAndShowZoom(Model?.GetZoomIndexAfter(SelectedZoomIndex, Playhead));

    /// <summary>
    /// Selects the zoom before the selected one and shows it. With nothing selected, the zoom at
    /// the playhead or the last one before it. False when there is none.
    /// </summary>
    public bool SelectPreviousZoom() => SelectAndShowZoom(Model?.GetZoomIndexBefore(SelectedZoomIndex, Playhead));

    /// <summary>
    /// Adds a zoom that starts at a source time and looks at where the pointer is then, and
    /// selects it. Where a zoom already is, that one is selected instead.
    /// </summary>
    public StudioZoomEditResult AddZoom(double sourceTime)
    {
        var result = new StudioZoomEditResult(false, null);
        EditAndSelect(model =>
        {
            result = model.AddZoom(sourceTime, _events);
            return result.Index is { } index ? EditSelection.Zoom(index) : null;
        });
        return result;
    }

    /// <summary>
    /// Adds a zoom at the playhead and selects it. A zoom starts unzoomed, so a paused playhead
    /// then moves to where the zoom has moved in, which shows what it looks at.
    /// </summary>
    public StudioZoomEditResult AddZoomAtPlayhead()
    {
        var result = AddZoom(Playhead);
        if (result is { Changed: true, Index: { } index } && !IsPlaying && Model?.GetZoomLookTime(index) is { } time)
        {
            Scrub(time);
        }

        return result;
    }

    public StudioZoomEditResult RemoveZoom(int index) => EditZoom(index, model => model.RemoveZoom(index));

    /// <summary>Removes the selected zoom. Unchanged, with no index, when none is selected.</summary>
    public StudioZoomEditResult RemoveSelectedZoom() =>
        SelectedZoomIndex is { } index ? RemoveZoom(index) : new StudioZoomEditResult(false, null);

    public StudioZoomEditResult SetZoomStart(int index, double sourceTime) =>
        EditZoom(index, model => model.SetZoomStart(index, sourceTime));

    public StudioZoomEditResult SetZoomEnd(int index, double sourceTime) =>
        EditZoom(index, model => model.SetZoomEnd(index, sourceTime));

    /// <summary>Moves a whole zoom so it starts at a source time, keeping its length.</summary>
    public StudioZoomEditResult MoveZoom(int index, double sourceTime) =>
        EditZoom(index, model => model.MoveZoom(index, sourceTime));

    public StudioZoomEditResult SetZoomScale(int index, double scale) =>
        EditZoom(index, model => model.SetZoomScale(index, scale));

    public StudioZoomEditResult SetZoomFocusMode(int index, StudioZoomFocusMode mode) =>
        EditZoom(index, model => model.SetZoomFocusMode(index, mode));

    public StudioZoomEditResult SetZoomFocusPoint(int index, double x, double y) =>
        EditZoom(index, model => model.SetZoomFocusPoint(index, x, y));

    /// <summary>Points a zoom at a place on its focus pad, from 0 to 1 across and down the pad.</summary>
    public StudioZoomEditResult SetZoomFocusOnPad(int index, double x, double y)
    {
        if (!IsEditable || Model is not { IsGroupingEdits: true } model || SelectedZoomIndex != index)
        {
            return EditZoom(index, editor => editor.SetZoomFocusOnPad(index, x, y));
        }

        var result = model.SetZoomFocusOnPad(index, x, y);
        if (!result.Changed)
        {
            return result;
        }

        PublishGestureSample(StudioEditorChanges.ZoomFocus);
        return result;
    }

    public StudioZoomEditResult SetZoomEaseIn(int index, double seconds) =>
        EditZoom(index, model => model.SetZoomEaseIn(index, seconds));

    public StudioZoomEditResult SetZoomEaseOut(int index, double seconds) =>
        EditZoom(index, model => model.SetZoomEaseOut(index, seconds));

    /// <summary>
    /// Replaces the suggested zooms with new ones worked out from the recording's clicks, as one
    /// undo step, and shows the Zoom panel. Zooms the user made or changed stay. Returns whether
    /// anything changed. A recording without clicks has nothing to suggest from, and then no
    /// panel is shown either.
    /// </summary>
    public bool ApplyZoomSuggestions()
    {
        if (IsEditable && HasClicks)
        {
            ShowInspectorPanel(StudioInspectorPanel.Zoom);
        }

        return Edit(model => model.ApplyZoomSuggestions(StudioZoomSuggestions.Suggest(model.Project, _events)), false);
    }

    /// <summary>Removes the suggested zooms, as one undo step. Returns whether there were any.</summary>
    public bool RemoveZoomSuggestions() =>
        Edit(static model => model.ApplyZoomSuggestions([]), false);

    public StudioTrimDraft? TrimDraft { get; private set; }

    private bool DraftTrim(bool isStart, double sourceTime)
    {
        if (!IsEditable || Model is not { IsGroupingEdits: true } model) return false;
        if (TrimDraft is null)
        {
            Pause();
            CancelScheduledSave();
        }
        var edits = model.TrimTiming(isStart, sourceTime);
        if (edits is null && TrimDraft is not null) return true;
        edits ??= model.Project.Edits;
        var start = edits.TrimStart;
        var end = edits.TrimEnd ?? model.TrimBounds.End;
        if (TrimDraft is { } current && current.IsStart == isStart && current.Start == start && current.End == end)
        {
            return true;
        }

        TrimDraft = new(model.SelectedClipId, isStart, start, end, new StudioTimeMap(model.SourceDuration, edits with { TrimEnd = end }));
        RequestAnnotationPreview();
        RaiseChanged(StudioEditorChanges.TrimDraft);
        return true;
    }

    // The picture follows the dragged handle: the first frame the video would keep for the start,
    // the last one for the end, through the draft's time map so that cuts and speed are honoured.
    // A timeline preview owns its composition, which does not hold the frames a handle uncovers,
    // so it is asked for the clip's picture at that time of the recording. Rebuilding the
    // composition for each new edge would stall the drag. The release makes one ordinary edit
    // and seeks the project's clock, so the picture that stays is exact.
    private void ShowTrimDraft(StudioEditorModel model, StudioTrimDraft draft)
    {
        if (_preview is not { } preview)
        {
            return;
        }

        if (!model.IsTimeline)
        {
            preview.Seek(draft.Edge);
            return;
        }

        if (preview is IStudioSourceSeek source && draft.ClipId is { } clipId)
        {
            var half = model.ProjectFrameDuration / 2;
            var duration = draft.Map.OutputDuration;
            var output = draft.IsStart ? Math.Min(half, duration) : Math.Max(0, duration - half);
            if (source.SeekSource(clipId, draft.Map.OutputToSource(output)))
            {
                return;
            }
        }

        preview.Seek(model.GetProjectTime(draft.Edge));
    }

    /// <summary>Moves the trim start, from a handle, and shows the frame the video now starts on.</summary>
    public void SetTrimStart(double sourceTime)
    {
        if (DraftTrim(true, sourceTime)) return;
        Edit(model => model.SetTrimStart(sourceTime));
        if (IsEditable && Model is { } model)
        {
            Scrub(model.TrimStart);
        }
    }

    /// <summary>
    /// Moves the trim end, from a handle, and shows the picture at the new end. That picture is
    /// just past the last frame the video keeps: an export holds the frames before this instant.
    /// </summary>
    public void SetTrimEnd(double sourceTime)
    {
        if (DraftTrim(false, sourceTime)) return;
        Edit(model => model.SetTrimEnd(sourceTime));
        if (IsEditable && Model is { } model)
        {
            ScrubTrimEnd(model);
        }
    }

    // On a timeline a clip ends where the next one begins, so the project's clock at the new end
    // shows the next clip. The picture that belongs to the handle is the last one this clip keeps.
    private void ScrubTrimEnd(StudioEditorModel model)
    {
        if (model.TimelineMap is { } map
            && map.Clips.FirstOrDefault(entry => string.Equals(entry.ClipId, model.SelectedClipId, StringComparison.Ordinal)) is { } clip
            && clip.ProjectEnd < map.Duration)
        {
            PausePreview();
            Playhead = model.ClampPlayhead(model.TrimEnd);
            _preview?.Seek(Math.Max(clip.ProjectStart, clip.ProjectEnd - model.ProjectFrameDuration / 2 - 1e-9));
            RaiseChanged(StudioEditorChanges.Playback);
            return;
        }

        Scrub(model.TrimEnd);
    }

    /// <summary>Starts the video at the playhead. The playhead stays where it is.</summary>
    public void SetTrimStartAtPlayhead()
    {
        var time = Playhead;
        Edit(model => model.SetTrimStart(time));
    }

    /// <summary>Ends the video at the playhead. The playhead stays where it is.</summary>
    public void SetTrimEndAtPlayhead()
    {
        var time = Playhead;
        Edit(model => model.SetTrimEnd(time));
    }

    /// <summary>The look of the project as a style, for Save current as style. Null while no project is open.</summary>
    public StudioStyle? CurrentStyle => Model?.CurrentStyle;

    /// <summary>
    /// Applies a style as one undoable edit that is saved with the project (see
    /// <see cref="StudioEditorModel.ApplyStyle"/>). Null, with nothing changed, while the project
    /// cannot be edited.
    /// </summary>
    public StudioStyleApplyResult? ApplyStyle(StudioStyle style, IEnumerable<StudioStyleSection>? sections = null)
    {
        ArgumentNullException.ThrowIfNull(style);
        StudioStyleApplyResult? result = null;
        Edit(model => result = model.ApplyStyle(style, sections));
        return result;
    }

    /// <summary>
    /// Pins the project against automatic cleanup, or lets go of it. It is written into the
    /// project on disk at once. It is not an edit: Undo leaves it alone, and it does not have
    /// to wait for an export to end.
    /// </summary>
    /// <returns>False, after reporting the error, when it could not be written.</returns>
    public bool SetKeepSources(bool keepSources)
    {
        if (_isClosed || Model is not { } model)
        {
            return false;
        }

        if (model.Project.KeepSources == keepSources)
        {
            return true;
        }

        try
        {
            model.RefreshBookkeeping(_store.SetKeepSources(ProjectId, keepSources));
            RaiseChanged(StudioEditorChanges.Project);
            return true;
        }
        catch (Exception ex)
        {
            ReportError(StudioEditorErrorKind.Keep, $"Studio could not change whether this project is kept: {ex.Message}");
            return false;
        }
    }

    private void Edit(Action<StudioEditorModel> change) =>
        EditAndSelect(model =>
        {
            change(model);
            return null;
        });

    // These gestures affect the picture, not the time map or selection. Do not rebuild the
    // timeline or move the panes for each sample. Keys and automation still edit once.
    private void EditCanvasGesture(StudioEditorChanges changes, Action<StudioEditorModel> change)
    {
        if (!IsEditable || Model is not { IsGroupingEdits: true } model)
        {
            Edit(change);
            return;
        }

        var before = model.Manifest;
        change(model);
        if (!ReferenceEquals(before, model.Manifest)) PublishGestureSample(changes);
    }

    private void PublishGestureSample(StudioEditorChanges changes, StudioAnnotation? previous = null)
    {
        if (!_geometryDragChanged)
        {
            CancelScheduledSave();
            _geometryDragChanged = true;
        }
        _hasUnsavedEdits = true;
        if (changes is StudioEditorChanges.AnnotationGeometry or StudioEditorChanges.ZoomFocus) SyncPreview();
        else RequestAnnotationPreview();
        RaiseChanged(changes, previous);
    }

    private void SyncGesturePreview()
    {
        if (!_audioClipGainGestureChanged)
        {
            SyncPreview();
        }
        else if (_preview is IStudioTimelineAudioSettings audio && Model is { } model)
        {
            audio.UpdateAudioSettings(model.Manifest);
        }
    }

    // An edit to the scene the playhead is in: its layout, its bubble, its split, or how long the
    // move into it takes.
    private void EditCurrentScene(Action<StudioEditorModel> change)
    {
        HoldSceneForDrag();
        Edit(change);
    }

    // A drag is many changes to the scene the playhead is in. While the recording plays, the
    // playhead may come into the next scene before the drag is over, and the rest of the drag
    // would then change that scene as well. So the first such change of a drag stops playback
    // where the picture is, and the whole drag stays in one scene. A change that stands alone, a
    // key or a choice from a list, is over at once and leaves playback alone. So does a drag in a
    // recording with one scene, which has no other scene to come into.
    private void HoldSceneForDrag()
    {
        if (IsEditable && IsPlaying && Model is { IsGroupingEdits: true, Project.Scenes.Length: > 1 })
        {
            Pause();
        }
    }

    // An edit that may say where the selection goes: to a zoom, a cut or a speed change, or away
    // from the one it was on. One that does not leaves it to follow whichever it was on.
    private void EditAndSelect(Func<StudioEditorModel, EditSelection?> change)
    {
        if (!IsEditable || Model is not { } model)
        {
            return;
        }

        var before = model.EditableState;
        var clipBefore = model.SelectedClipId;
        var zoomsBefore = model.Project.Zooms;
        var cutsBefore = model.Project.Edits.Cuts;
        var speedBefore = model.Project.Edits.Speed;
        var annotationsBefore = model.Project.Overlays.Annotations;
        var selected = Selection;
        var selection = change(model);
        var isChanged = !model.EditableState.ContentEquals(before);

        // An edit that changes the clip the inspectors edit, as undo and redo do, leaves nothing
        // of the lanes it had: the indices were places in the lists of another clip.
        var clipChanged = !string.Equals(clipBefore, model.SelectedClipId, StringComparison.Ordinal);
        if (clipChanged)
        {
            selection = null;
            ClearClipSelections();
            RefreshEvents();
            _inspectorPanel = StudioInspectorPanels.Resolve(_inspectorPanel, model.HasCamera);
            Playhead = model.ClampPlayhead(Playhead);
        }

        if (selection is { Kind: EditSelectionKind.Zoom } zoomChosen)
        {
            _selectedZoomIndex = zoomChosen.Index;
        }
        else if (!clipChanged && isChanged && selected.Zoom is { } zoomIndex)
        {
            _selectedZoomIndex = StudioEditorModel.FindZoomFollowing(zoomsBefore, zoomIndex, model.Project.Zooms);
        }

        if (selection is { Kind: EditSelectionKind.Cut } cutChosen)
        {
            _selectedCutIndex = cutChosen.Index;
        }
        else if (!clipChanged && isChanged && selected.Cut is { } cutIndex)
        {
            _selectedCutIndex = StudioEditorModel.FindCutFollowing(cutsBefore, cutIndex, model.Project.Edits.Cuts);
        }

        if (selection is { Kind: EditSelectionKind.Speed } speedChosen)
        {
            _selectedSpeedIndex = speedChosen.Index;
        }
        else if (!clipChanged && isChanged && selected.Speed is { } speedIndex)
        {
            _selectedSpeedIndex = StudioEditorModel.FindSpeedFollowing(speedBefore, speedIndex, model.Project.Edits.Speed);
        }

        if (selection is { Kind: EditSelectionKind.Annotation } annotationChosen)
        {
            _selectedAnnotationIndex = annotationChosen.Index;
        }
        else if (!clipChanged && isChanged && selected.Annotation is { } annotationIndex)
        {
            _selectedAnnotationIndex = StudioEditorModel.FindAnnotationFollowing(annotationsBefore, annotationIndex, model.Project.Overlays.Annotations);
        }

        // One selection: an edit that says where a zoom is lets go of a cut and a speed change,
        // and so on. An edit to the selected zoom finds nothing else selected, so only adding one
        // does.
        if (selection is { } chosen)
        {
            if (chosen.Kind != EditSelectionKind.Zoom)
            {
                _selectedZoomIndex = null;
            }

            if (chosen.Kind != EditSelectionKind.Cut)
            {
                _selectedCutIndex = null;
            }

            if (chosen.Kind != EditSelectionKind.Speed)
            {
                _selectedSpeedIndex = null;
            }

            if (chosen.Kind != EditSelectionKind.Annotation)
            {
                _selectedAnnotationIndex = null;
            }
        }

        _selectedZoomIndex = SelectedZoomIndex;
        _selectedCutIndex = SelectedCutIndex;
        _selectedSpeedIndex = SelectedSpeedIndex;
        _selectedAnnotationIndex = SelectedAnnotationIndex;
        var selectionChange = Selection != selected || clipChanged
            ? StudioEditorChanges.Selection | (clipChanged ? StudioEditorChanges.Inspector : StudioEditorChanges.None)
            : StudioEditorChanges.None;
        if (!isChanged)
        {
            ShowPanelOf(selection);
            if (selectionChange != StudioEditorChanges.None)
            {
                RaiseChanged(selectionChange);
            }

            return;
        }

        _hasUnsavedEdits = true;
        ScheduleSave();
        SyncPreview();
        if (IsPlaying && !model.IsTimeline && model.IsAtPlaybackEnd(Playhead))
        {
            PausePreview();
        }

        // The panel first, and then the edit: see ShowInspectorPanel.
        ShowPanelOf(selection);
        RaiseChanged(StudioEditorChanges.Project | StudioEditorChanges.Playback | selectionChange);
    }

    // An edit that also has something to say about what it did.
    private TResult Edit<TResult>(Func<StudioEditorModel, TResult> change, TResult refused)
    {
        var result = refused;
        Edit(model => { result = change(model); });
        return result;
    }

    // An edit to one zoom. The selection goes with the zoom when it is the selected one. An edit
    // that changed nothing says nothing of the selection, and so shows no panel: a window hands
    // a slider's value back when it has only shown it, which is no hold of the zoom.
    private StudioZoomEditResult EditZoom(int index, Func<StudioEditorModel, StudioZoomEditResult> change)
    {
        var result = new StudioZoomEditResult(false, index);
        var isSelected = SelectedZoomIndex == index;
        EditAndSelect(model =>
        {
            result = change(model);
            return isSelected && result.Changed ? EditSelection.Zoom(result.Index) : null;
        });
        return result;
    }

    /// <summary>
    /// Selects a zoom and shows it where it has moved in: the playhead goes to the end of its
    /// ease in, as it does for <see cref="SelectNextZoom"/>. False, with nothing changed, when
    /// there is no such zoom or the project cannot be edited just now.
    /// </summary>
    public bool SelectAndShowZoom(int? index)
    {
        if (index is not { } zoom || !IsEditable || Model?.GetZoomLookTime(zoom) is not { } time)
        {
            return false;
        }

        SelectZoom(zoom);
        Scrub(time);
        return true;
    }

    private enum EditSelectionKind
    {
        Zoom,
        Cut,
        Speed,
        Annotation,
    }

    // Where the selection goes after an edit that knows: to a zoom, a cut or a speed change, or
    // away from the one it was on when there is no index.
    private readonly record struct EditSelection(EditSelectionKind Kind, int? Index)
    {
        public static EditSelection Zoom(int? index) => new(EditSelectionKind.Zoom, index);

        public static EditSelection Cut(int? index) => new(EditSelectionKind.Cut, index);

        public static EditSelection Speed(int? index) => new(EditSelectionKind.Speed, index);

        public static EditSelection Annotation(int? index) => new(EditSelectionKind.Annotation, index);
    }

    // Transport

    /// <summary>
    /// Pauses when playing. Otherwise plays from the playhead, or from the trim start when the
    /// playhead is outside the kept range or at its end. A timeline plays from the start of the
    /// project when it is at the end.
    /// </summary>
    public void TogglePlayback()
    {
        if (!IsEditable || Model is not { } model || _preview is not { } preview)
        {
            return;
        }

        if (IsPlaying)
        {
            Pause();
            return;
        }

        if (model.IsTimeline)
        {
            // The engine of a timeline plays through cuts, speed changes and joins itself.
            if (model.GetProjectTime(Playhead) >= model.ProjectDuration - model.ProjectFrameDuration / 2)
            {
                SeekProject(0, null);
            }

            Interlocked.Increment(ref _playGeneration);
            SyncUnfadedAnnotation(playing: true);
            preview.Play();
            IsPlaying = true;
            RaiseChanged(StudioEditorChanges.Playback);
            return;
        }

        var start = model.GetPlaybackStart(Playhead);
        if (Math.Abs(start - Playhead) > model.FrameDuration / 2)
        {
            Seek(start);
        }

        _cutSkipTarget = null;
        ApplyPlaybackRate(preview, model, start);
        Interlocked.Increment(ref _playGeneration);
        SyncUnfadedAnnotation(playing: true);
        preview.Play();
        IsPlaying = true;
        RaiseChanged(StudioEditorChanges.Playback);
    }

    public void Pause()
    {
        var wasPlaying = IsPlaying;
        PausePreview();
        if (wasPlaying)
        {
            RaiseChanged(StudioEditorChanges.Playback);
        }
    }

    /// <summary>Pauses and moves the playhead by a number of frames. Negative steps go back.</summary>
    public void StepFrames(int count)
    {
        if (!IsEditable || Model is not { } model)
        {
            return;
        }

        PausePreview();
        if (model.IsTimeline)
        {
            SeekProject(model.GetProjectTime(Playhead) + count * model.ProjectFrameDuration, model.SelectedClipId);
        }
        else
        {
            Seek(Playhead + count * model.FrameDuration);
        }

        RaiseChanged(StudioEditorChanges.Playback);
    }

    /// <summary>Pauses and moves the playhead whole seconds back (negative) or on, within the video.</summary>
    public void StepSeconds(int count)
    {
        if (!IsEditable || Model is not { } model)
        {
            return;
        }

        PausePreview();
        if (model.IsTimeline)
        {
            SeekProject(model.GetProjectTime(Playhead) + count, model.SelectedClipId);
        }
        else
        {
            Seek(Playhead + count);
        }

        RaiseChanged(StudioEditorChanges.Playback);
    }

    /// <summary>Pauses and moves the playhead to the first picture of the trimmed video, or of the project.</summary>
    public void GoToStart()
    {
        if (!IsEditable || Model is not { } model)
        {
            return;
        }

        PausePreview();
        if (model.IsTimeline)
        {
            SeekProject(0, null);
        }
        else
        {
            Seek(model.PlaybackStart);
        }

        RaiseChanged(StudioEditorChanges.Playback);
    }

    /// <summary>Pauses and moves the playhead to the last picture of the trimmed video, or of the project.</summary>
    public void GoToEnd()
    {
        if (!IsEditable || Model is not { } model)
        {
            return;
        }

        PausePreview();
        if (model.IsTimeline)
        {
            SeekProject(Math.Max(0, model.ProjectDuration - model.ProjectFrameDuration), null);
        }
        else
        {
            Seek(Math.Max(model.PlaybackStart, model.PlaybackEnd - model.FrameDuration));
        }

        RaiseChanged(StudioEditorChanges.Playback);
    }

    /// <summary>
    /// Pauses and moves the playhead to a source time of the selected clip, for dragging along
    /// a lane of the inspector.
    /// </summary>
    public void Scrub(double sourceTime)
    {
        if (!IsEditable)
        {
            return;
        }

        PausePreview();
        Seek(sourceTime);
        RaiseChanged(StudioEditorChanges.Playback);
    }

    /// <summary>
    /// Pauses and moves the playhead to a time on the project's timeline, for dragging along the
    /// clip strip. The clip there is selected, unless the time is in an overlap with the clip
    /// that is selected already.
    /// </summary>
    public void ScrubProject(double projectTime)
    {
        if (!IsEditable || Model is not { } model)
        {
            return;
        }

        if (!model.IsTimeline)
        {
            Scrub(model.GetSourceTime(projectTime));
            return;
        }

        PausePreview();
        SeekProject(projectTime, model.SelectedClipId);
        RaiseChanged(StudioEditorChanges.Playback);
    }

    /// <summary>
    /// Selects a clip and puts the playhead at its first picture, or at <paramref name="sourceTime"/>
    /// in it. The strip does this when a clip is chosen.
    /// </summary>
    public bool SelectClip(string clipId, double? sourceTime = null)
    {
        if (!IsEditable || Model is not { IsTimeline: true } model || model.TimelineMap is not { } map)
        {
            return false;
        }

        var entry = map.Clips.FirstOrDefault(clip => string.Equals(clip.ClipId, clipId, StringComparison.Ordinal));
        if (entry is null)
        {
            return false;
        }

        PausePreview();
        FollowClip(clipId);
        var time = sourceTime is { } requested
            ? model.ClampPlayhead(requested)
            : model.TrimStart;
        Seek(time);
        RaiseChanged(StudioEditorChanges.Playback | StudioEditorChanges.Selection);
        return true;
    }

    private void PausePreview()
    {
        _captionReplay = null;
        _rangePlayback = null;
        var wasPlaying = IsPlaying;
        _preview?.Pause();
        IsPlaying = false;

        // While playing, the playhead is the last position that was handled, which trails the
        // picture by however long the session's thread took to get to it. Once Pause has returned,
        // the preview's position is the frame the picture stays on. A step, or a trim at the
        // playhead, has to start from that frame.
        if (wasPlaying && _preview is { } preview && Model is { } model)
        {
            var position = preview.Position;
            if (double.IsFinite(position))
            {
                FollowPreviewPosition(model, position);
            }
        }
    }

    // The playhead goes where the preview is. A single recording's preview is in source time. A
    // timeline's is in project time, and the clip it is in is the one the editor follows.
    private void FollowPreviewPosition(StudioEditorModel model, double position)
    {
        if (model.IsTimeline)
        {
            ShowProjectPosition(model, position, model.SelectedClipId);
        }
        else
        {
            Playhead = model.ClampSourceTime(position);
        }
    }

    private void ShowProjectPosition(StudioEditorModel model, double projectTime, string? preferredClipId)
    {
        if (model.GetSourcePosition(projectTime, preferredClipId) is not { } position)
        {
            return;
        }

        if (!string.Equals(position.ClipId, model.SelectedClipId, StringComparison.Ordinal))
        {
            FollowClip(position.ClipId);
        }

        Playhead = model.ClampPlayhead(position.SourceTime);
    }

    private void Seek(double sourceTime)
    {
        if (Model is not { } model)
        {
            return;
        }

        var time = model.ClampPlayhead(sourceTime);
        Playhead = time;
        _preview?.Seek(model.IsTimeline ? model.GetProjectTime(time) : time);
    }

    private void SeekProject(double projectTime, string? preferredClipId)
    {
        if (Model is not { IsTimeline: true } model)
        {
            return;
        }

        var time = double.IsFinite(projectTime) ? Math.Clamp(projectTime, 0, model.ProjectDuration) : 0;
        ShowProjectPosition(model, time, preferredClipId);
        _preview?.Seek(time);
    }

    // The inspectors edit another clip. What was selected in the lanes belonged to the one before.
    private void FollowClip(string clipId)
    {
        if (Model is not { } model || !model.SelectClip(clipId))
        {
            return;
        }

        ClearClipSelections();
        RefreshEvents();
        _inspectorPanel = StudioInspectorPanels.Resolve(_inspectorPanel, model.HasCamera);
        RaiseChanged(StudioEditorChanges.Selection | StudioEditorChanges.Inspector | StudioEditorChanges.Project);
    }

    private void ClearClipSelections()
    {
        _selectedZoomIndex = null;
        _selectedCutIndex = null;
        _selectedSpeedIndex = null;
        _selectedAnnotationIndex = null;
        // A finished cue can span a cut or a join. Following the picture into another
        // recording must not close its editor or discard text being typed for it.
        if (Model?.UsesFinishedCaptions != true)
        {
            _selectedCaptionIndex = null;
            _selectedCaptionList = null;
        }
    }

    // Preview events. These three arrive on a worker thread.

    private void OnPreviewPositionRaised(IStudioPreview preview)
    {
        // A playing preview raises this for every frame, so only one notice waits at a time.
        if (Interlocked.Exchange(ref _isPositionPosted, 1) != 0)
        {
            return;
        }

        _post(() =>
        {
            Volatile.Write(ref _isPositionPosted, 0);
            HandlePreviewPosition(preview);
        });
    }

    private void OnPreviewIsPlayingRaised(IStudioPreview preview)
    {
        var generation = Volatile.Read(ref _playGeneration);
        _post(() => HandlePreviewIsPlayingChanged(preview, generation));
    }

    private void OnPreviewFailedRaised(IStudioPreview preview, string message) =>
        _post(() => HandlePreviewFailed(preview, message));

    private void HandlePreviewPosition(IStudioPreview preview)
    {
        if (!ReferenceEquals(preview, _preview) || !IsPlaying || Model is not { } model)
        {
            return;
        }

        var position = preview.Position;
        if (!double.IsFinite(position))
        {
            return;
        }

        if (_captionReplay is { } replay && (model.IsTimeline ? position : model.GetOutputTime(position)) >= replay.End)
        {
            ScrubProject(replay.Start);
            return;
        }

        if (model.IsTimeline && HandleRangePlayback(model, position))
        {
            RaiseChanged(StudioEditorChanges.Playback);
            return;
        }

        if (model.IsTimeline)
        {
            if (position >= model.ProjectDuration - 1e-6)
            {
                PausePreview();
                SeekProject(model.ProjectDuration, null);
            }
            else
            {
                ShowProjectPosition(model, position, model.SelectedClipId);
            }

            RaiseChanged(StudioEditorChanges.Playback);
            return;
        }

        if (!model.IsAtPlaybackEnd(position) && model.GetCutSkipTarget(position) is { } target)
        {
            // Playback has reached a cut and goes on from its end. The preview reports positions
            // inside the cut until its seek has landed. Those do not send it there again, and
            // they leave the playhead where it was sent.
            if (target != _cutSkipTarget)
            {
                _cutSkipTarget = target;
                Seek(target);

                // The stretch after the cut may play at another speed than the one before it.
                ApplyPlaybackRate(preview, model, target);
            }
        }
        else
        {
            Playhead = model.ClampSourceTime(position);
            if (model.IsAtPlaybackEnd(position))
            {
                PausePreview();
                Seek(model.PlaybackEnd);
            }
            else
            {
                ApplyPlaybackRate(preview, model, position);
            }
        }

        RaiseChanged(StudioEditorChanges.Playback);
    }

    private void HandlePreviewIsPlayingChanged(IStudioPreview preview, int generation)
    {
        // A notice raised before the latest Play is about an earlier pause.
        if (!ReferenceEquals(preview, _preview)
            || !IsPlaying
            || generation != Volatile.Read(ref _playGeneration)
            || preview.IsPlaying
            || Model is not { } model)
        {
            return;
        }

        // The preview stopped by itself: the end of the recording, or an interruption.
        IsPlaying = false;
        _rangePlayback = null;
        if (_captionReplay is { } replay)
        {
            ScrubProject(replay.Start);
            return;
        }

        var position = preview.Position;
        if (model.IsTimeline)
        {
            if (double.IsFinite(position))
            {
                // A preview reports the start of the frame it shows, so at the end it stops one
                // frame short of the end of the project.
                SeekProject(position >= model.ProjectDuration - model.ProjectFrameDuration * 1.5 ? model.ProjectDuration : position, model.SelectedClipId);
            }

            RaiseChanged(StudioEditorChanges.Playback);
            return;
        }

        if (double.IsFinite(position))
        {
            Playhead = model.ClampSourceTime(position);

            // A preview reports the start of the frame it shows, so at the end of the recording it
            // stops one frame short of the trim end. That is the end of playback all the same, and
            // the playhead goes to the end of the video as it does when playback is stopped there.
            if (model.IsAtPlaybackEnd(Playhead + model.FrameDuration))
            {
                Seek(model.PlaybackEnd);
            }
        }

        RaiseChanged(StudioEditorChanges.Playback);
    }

    private void HandlePreviewFailed(IStudioPreview preview, string message)
    {
        if (ReferenceEquals(preview, _preview))
        {
            SetUnavailable(message);
        }
    }

    // Autosave

    /// <summary>
    /// Writes the edits into the project on disk now. Only the edited parts are replaced, so export
    /// links or a name changed elsewhere are kept. Returns false, after reporting the error, when
    /// the project could not be saved.
    /// </summary>
    public bool SaveNow()
    {
        CancelScheduledSave();
        if (!_hasUnsavedEdits || Model is not { } model)
        {
            return true;
        }

        try
        {
            var saved = _store.Save(model.Manifest, _persisted ?? throw new InvalidOperationException("No saved Studio project baseline."));
            _persisted = StudioEditableState.From(Detach(saved));
            model.RefreshBookkeeping(saved);
            _hasUnsavedEdits = false;
            RaiseChanged(StudioEditorChanges.Project);
            return true;
        }
        catch (StudioProjectStaleException)
        {
            ReportError(StudioEditorErrorKind.Save, ChangedOutsideMessage);
            return false;
        }
        catch (Exception ex)
        {
            ReportError(StudioEditorErrorKind.Save, $"Studio could not save this project: {ex.Message}");
            return false;
        }
    }

    /// <summary>Applies an agent update to the live undo history when its observed revision is current.</summary>
    public bool ApplyAutomationProject(StudioProject updated, DateTimeOffset expectedModifiedAt)
    {
        ArgumentNullException.ThrowIfNull(updated);
        if (!IsEditable
            || IsInGesture
            || Model is not { } model
            || model.Manifest.ModifiedAt != expectedModifiedAt
            || !string.Equals(updated.Id, ProjectId, StringComparison.Ordinal))
        {
            return false;
        }

        if (!SaveNow())
        {
            return false;
        }

        Edit(model => model.ApplyAutomationProject(updated));
        if (SaveNow())
        {
            return true;
        }

        Undo();
        return false;
    }

    private void ScheduleSave()
    {
        CancelScheduledSave();
        var generation = _saveGeneration;
        _saveTimer = _timeProvider.CreateTimer(
            _ => _post(() => OnSaveTimer(generation)),
            null,
            AutosaveDelay,
            Timeout.InfiniteTimeSpan);
    }

    private void CancelScheduledSave()
    {
        _saveGeneration++;
        _saveTimer?.Dispose();
        _saveTimer = null;
    }

    private void OnSaveTimer(int generation)
    {
        if (!_isClosed && generation == _saveGeneration)
        {
            SaveNow();
        }
    }

    // Export

    public Task<StudioExportOutcome> ExportAsync(
        Func<string> createOutputPath, VideoCodec codec, StudioExportTarget? selectedTarget = null, StudioExportChoice? choice = null) =>
        ExportAsync(createOutputPath, codec, selectedTarget, choice, omitCaptions: false);

    /// <summary>
    /// Renders the project to a video. Does nothing unless <see cref="CanExport"/>. The edits are
    /// saved first, because the export link is written into the saved project. An explicit
    /// captionless copy is not an export of that saved composition and never updates the link.
    /// </summary>
    /// <param name="createOutputPath">
    /// Returns the full path to write, in the folder and with the name the app gives a saved video.
    /// Called on the session's thread: once when the export starts, and again when the video is
    /// finished and a file has taken that name in the meantime, for the name the video gets then.
    /// </param>
    /// <param name="codec">The video codec chosen in settings.</param>
    /// <param name="selectedTarget">The file the user chose, when one was.</param>
    /// <param name="choice">The size and quality to export at; <see cref="StudioExportChoice.Default"/> when not given.</param>
    /// <param name="omitCaptions">An explicit choice to leave the finished captions out of this movie only.</param>
    /// <returns>How the export ended. The task itself never fails.</returns>
    public Task<StudioExportOutcome> ExportAsync(
        Func<string> createOutputPath, VideoCodec codec, StudioExportTarget? selectedTarget,
        StudioExportChoice? choice, bool omitCaptions)
    {
        ArgumentNullException.ThrowIfNull(createOutputPath);
        if (!CanExport || Model is not { } model || _paths is not { } paths)
        {
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        Pause();
        // Check the live mix after any dialogs. In particular, a change of output must
        // never turn "without captions" into an export of the original clip transcripts.
        if ((omitCaptions && !model.UsesFinishedCaptions)
            || (!omitCaptions && model.UsesFinishedCaptions && StudioFinishedCaptionTrack.IsStale(model.Manifest)))
        {
            ReportError(StudioEditorErrorKind.Export, omitCaptions
                ? "The caption output changed. Choose the export options again."
                : StudioFinishedCaptionTrack.ReviewMessage);
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        if (!omitCaptions && !SaveNow())
        {
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        var project = omitCaptions ? StudioFinishedCaptionTrack.OmitForMovie(model.Manifest) : model.Manifest;
        var rendered = omitCaptions ? null : model.EditableState;
        var task = ExportCoreAsync(model, paths, project, rendered, createOutputPath, codec, selectedTarget, choice ?? StudioExportChoice.Default);
        _exportTask = task;
        return task;
    }

    /// <summary>
    /// Renders one planned step to a new movie (studio-project-format.md section 17.7). The project,
    /// its timeline, its exports and its poster are left as they are, and the project is not saved.
    /// </summary>
    /// <param name="segmentId">An included, recorded segment.</param>
    /// <param name="narrationIds">The overlapping narration clips the user chose to include.</param>
    /// <param name="reviewedMix">The step mix the user marked reviewed, when finished captions would be drawn.</param>
    /// <param name="omitCaptions">An explicit choice to leave the finished captions out of this movie.</param>
    public Task<StudioExportOutcome> ExportSegmentAsync(
        string segmentId, IEnumerable<string> narrationIds, string? reviewedMix, bool omitCaptions,
        Func<string> createOutputPath, VideoCodec codec, StudioExportTarget? selectedTarget, StudioExportChoice? choice,
        StudioStepHighlight? highlight = null)
    {
        ArgumentNullException.ThrowIfNull(createOutputPath);
        if (!CanExport || Model is not { } model || _paths is not { } paths)
        {
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        Pause();
        StudioProject movie;
        StudioHighlightRange? excerpt = null;
        try
        {
            if (highlight is not null)
            {
                var current = GetSegment(segmentId)?.Highlights?.FirstOrDefault(item => item.Id == highlight.Id);
                if (current != highlight || StudioStepHighlights.Resolve(model.Manifest, segmentId, highlight) is not { } range)
                    throw new StudioProjectInvalidException("This highlight needs review. Mark new bounds on the current take.");
                excerpt = range;
            }
            movie = SegmentMovie(StudioSegmentExport.Build(model.Manifest, segmentId, narrationIds).Project, reviewedMix, omitCaptions);
        }
        catch (StudioProjectInvalidException ex)
        {
            ReportError(StudioEditorErrorKind.Export, ex.Message);
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        var task = ExportCoreAsync(model, paths, movie, null, createOutputPath, codec, selectedTarget, choice ?? StudioExportChoice.Default, excerpt);
        _exportTask = task;
        return task;
    }

    /// <summary>Captions drawn in a step movie must have been reviewed against that step's own mix.</summary>
    public static StudioProject SegmentMovie(StudioProject step, string? reviewedMix, bool omitCaptions)
    {
        if (omitCaptions) return StudioFinishedCaptionTrack.OmitForMovie(step);
        if (!StudioFinishedCaptionTrack.WouldDrawStale(step)) return step;
        return reviewedMix is null
            ? throw new StudioProjectInvalidException("Review the captions for this step, or export it without captions.")
            : StudioSegmentExport.MarkReviewed(step, reviewedMix);
    }

    /// <summary>
    /// Opens a preview of its own for a step project, so the editor's preview and playhead stay
    /// where they are. The caller disposes it. Null when no project is open.
    /// </summary>
    public async Task<IStudioPreview?> OpenStepPreviewAsync(StudioProject step, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (_paths is not { } paths) return null;
        return await _previewFactory.OpenAsync(step, _events, paths, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops the running export. The session goes back to idle without a message.</summary>
    public void CancelExport() => _exportCancellation?.Cancel();

    /// <summary>
    /// Writes only the sound of the project, as the MP4 export would mix it, to a new .m4a, .mp3
    /// or .wav file (<see cref="StudioAudioExporter"/>). Does nothing unless <see cref="CanExport"/>.
    /// The project is not saved or changed: an audio file is not recorded among its exports, and
    /// finished captions, which are not heard, never stop it.
    /// </summary>
    /// <param name="outputPath">A file that does not exist yet; its extension chooses the format.</param>
    /// <param name="quality">The bitrate preset for M4A and MP3. WAV ignores it.</param>
    /// <returns>How the export ended. The task itself never fails.</returns>
    public Task<StudioExportOutcome> ExportAudioAsync(string outputPath, StudioExportQuality quality)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (!CanExport || Model is not { } model || _paths is not { } paths)
        {
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        Pause();
        var project = model.Manifest;
        try
        {
            if (!StudioAudioExportPresets.TryGetFormat(outputPath, out var format))
            {
                throw new StudioProjectInvalidException("Choose an .m4a, .mp3 or .wav file for the audio.");
            }

            StudioAudioExporter.RequireExportable(project, format);
            var target = StudioExportTarget.Capture(outputPath);
            if (target.Length.HasValue)
            {
                throw new IOException("Choose a new filename: an audio export never replaces a file.");
            }

            target.Validate(project, paths, StudioProjectDestination.Read(_store, ProjectId));
        }
        catch (Exception ex) when (ex is StudioProjectInvalidException or IOException or UnauthorizedAccessException)
        {
            ReportError(StudioEditorErrorKind.Export, ex.Message);
            return Task.FromResult(StudioExportOutcome.NotStarted);
        }

        var task = ExportAudioCoreAsync(paths, project, Path.GetFullPath(outputPath), quality);
        _exportTask = task;
        return task;
    }

    private async Task<StudioExportOutcome> ExportAudioCoreAsync(
        StudioProjectPaths paths, StudioProject project, string outputPath, StudioExportQuality quality)
    {
        var generation = ++_exportGeneration;
        var cancellation = new CancellationTokenSource();
        _exportCancellation = cancellation;
        IsExporting = true;
        ExportProgress = 0;
        RaiseChanged(StudioEditorChanges.All);

        string? failure = null;
        var isWritten = false;
        try
        {
            await _exporter.ExportAudioAsync(project, paths, outputPath, quality, new ExportProgressRelay(this, generation), cancellation.Token)
                .ConfigureAwait(false);
            isWritten = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            DiagnosticFailure.Report(DiagnosticOperation.StudioExport, DiagnosticStage.AudioRender, ex);
            failure = ex.Message;
        }

        var outcome = StudioExportOutcome.Cancelled;
        await PostAsync(() =>
        {
            if (ReferenceEquals(_exportCancellation, cancellation))
            {
                _exportCancellation = null;
            }

            cancellation.Dispose();
            IsExporting = false;
            ExportProgress = isWritten ? 1 : 0;
            RaiseChanged(StudioEditorChanges.All);
            if (isWritten)
            {
                // The exporter gave the file its name; a cancel that came after that is too late to undo it.
                AudioExported?.Invoke(this, new StudioExportedEventArgs(ProjectId, outputPath));
                outcome = StudioExportOutcome.Exported;
            }
            else if (failure is not null)
            {
                if (!_isClosed)
                {
                    ReportError(StudioEditorErrorKind.Export, $"Audio export failed: {failure}");
                }

                outcome = StudioExportOutcome.Failed;
            }
        }).ConfigureAwait(false);
        return outcome;
    }

    // A null rendered state renders a movie that is not an export of the saved edit: no poster and no export link.
    private async Task<StudioExportOutcome> ExportCoreAsync(
        StudioEditorModel model,
        StudioProjectPaths paths,
        StudioProject project,
        StudioEditableState? rendered,
        Func<string> createOutputPath,
        VideoCodec codec,
        StudioExportTarget? selectedTarget,
        StudioExportChoice choice,
        StudioHighlightRange? excerpt = null)
    {
        var generation = ++_exportGeneration;
        var cancellation = new CancellationTokenSource();
        _exportCancellation = cancellation;
        IsExporting = true;
        ExportProgress = 0;
        RaiseChanged(StudioEditorChanges.All);

        var events = _events;
        string? outputPath = null;
        string? stagedPath = null;
        string? failure = null;
        var isWritten = false;
        try
        {
            outputPath = createOutputPath();
            selectedTarget?.Validate(model.Manifest, paths, StudioProjectDestination.Read(_store, ProjectId));

            // The video is written under a name of its own, and gets the one that was made for
            // it only once it is complete, in FinishExport. Making it takes minutes. Whatever
            // else is saved in that time is offered the same name, because no file has it yet,
            // and would lose its file to this video if the video simply took the name at the end.
            stagedPath = StudioRenderingMath.StagedOutputPath(outputPath);
            var progress = new ExportProgressRelay(this, generation);
            if (excerpt is { } range)
                await new StudioExporter().ExportAsync(project, events, paths, stagedPath,
                    new StudioExportOptions(Codec: codec, Resolution: choice.Resolution, Quality: choice.Quality, Excerpt: range),
                    progress, cancellation.Token).ConfigureAwait(false);
            else
                await _exporter.ExportAsync(project, events, paths, stagedPath, codec, choice, progress, cancellation.Token)
                    .ConfigureAwait(false);
            isWritten = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            DiagnosticFailure.Report(DiagnosticOperation.StudioExport, DiagnosticStage.Render, ex);
            // An exporter that cannot write says which file, and that is the one under the
            // name nobody has seen. The message is about the video.
            failure = stagedPath is null || outputPath is null
                ? ex.Message
                : ex.Message.Replace(stagedPath, outputPath, StringComparison.OrdinalIgnoreCase);
        }

        if (isWritten && rendered is not null)
        {
            // The Clips Library thumbnail. The video is what matters, so a failure here is ignored.
            await WritePosterQuietlyAsync(project, events, paths, cancellation.Token).ConfigureAwait(false);
        }

        var outcome = StudioExportOutcome.Cancelled;
        await PostAsync(() =>
        {
            if (cancellation.IsCancellationRequested && stagedPath is not null)
            {
                DeleteQuietly(stagedPath);
                isWritten = false;
            }
            outcome = FinishExport(cancellation, isWritten ? stagedPath : null, outputPath, createOutputPath, rendered, failure, selectedTarget);
        }).ConfigureAwait(false);
        return outcome;
    }

    private StudioExportOutcome FinishExport(
        CancellationTokenSource cancellation,
        string? stagedPath,
        string? outputPath,
        Func<string> createOutputPath,
        StudioEditableState? rendered,
        string? failure,
        StudioExportTarget? selectedTarget)
    {
        if (ReferenceEquals(_exportCancellation, cancellation))
        {
            _exportCancellation = null;
        }

        cancellation.Dispose();

        string? exportedPath = null;
        if (stagedPath is not null && outputPath is not null)
        {
            try
            {
                // The video gets its name and the project its link to it in one step on this
                // thread, so that whatever notices the new file finds the link as well.
                string placedPath;
                if (selectedTarget is not null)
                {
                    selectedTarget.Commit(stagedPath);
                    placedPath = selectedTarget.Path;
                }
                else
                {
                    placedPath = StudioFilePlacement.Place(stagedPath, outputPath, createOutputPath, "the video was being made");
                }
                if (rendered is not null)
                {
                    var saved = _store.RecordExport(ProjectId, placedPath);
                    Model?.RefreshBookkeeping(saved);
                    Model?.MarkExported(rendered);
                }
                exportedPath = placedPath;
            }
            catch (Exception ex)
            {
                DiagnosticFailure.Report(DiagnosticOperation.StudioExport, DiagnosticStage.Finalize, ex);
                failure = ex.Message;

                // Still there when it could not be given a name. A video that has its name
                // stays, though the project could not take note of it.
                DeleteQuietly(stagedPath);
            }
        }

        IsExporting = false;
        ExportProgress = exportedPath is not null ? 1 : 0;
        RaiseChanged(StudioEditorChanges.All);

        if (exportedPath is not null)
        {
            Exported?.Invoke(this, new StudioExportedEventArgs(ProjectId, exportedPath));
            return StudioExportOutcome.Exported;
        }

        if (failure is null)
        {
            return StudioExportOutcome.Cancelled;
        }

        if (!_isClosed)
        {
            ReportError(StudioEditorErrorKind.Export, $"Studio export failed: {failure}");
        }

        return StudioExportOutcome.Failed;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Studio could not remove {path}: {ex.Message}");
        }
    }

    private void ApplyExportProgress(int generation, double value)
    {
        if (!IsExporting || generation != _exportGeneration || !double.IsFinite(value))
        {
            return;
        }

        ExportProgress = Math.Min(Math.Max(value, 0), 1);
        RaiseChanged(StudioEditorChanges.Export);
    }

    private async Task WritePosterQuietlyAsync(
        StudioProject project,
        StudioEvents events,
        StudioProjectPaths paths,
        CancellationToken cancellationToken)
    {
        try
        {
            await _exporter.WritePosterAsync(project, events, paths, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio poster could not be written for {project.Id}: {ex.Message}");
        }
    }

    /// <summary>Brings export progress, reported on the exporter's thread, to the session's thread.</summary>
    private sealed class ExportProgressRelay(StudioEditorSession session, int generation) : IProgress<double>
    {
        private double _latest;
        private int _isPosted;

        public void Report(double value)
        {
            Volatile.Write(ref _latest, value);
            if (Interlocked.Exchange(ref _isPosted, 1) != 0)
            {
                return;
            }

            session._post(() =>
            {
                Volatile.Write(ref _isPosted, 0);
                session.ApplyExportProgress(generation, Volatile.Read(ref _latest));
            });
        }
    }

    // Closing

    /// <summary>What to ask before the window closes. The window shows the question.</summary>
    public StudioClosePrompt GetClosePrompt()
    {
        if (IsExporting)
        {
            return StudioClosePrompt.ExportRunning;
        }

        if (IsSavingProjectFolder)
        {
            return StudioClosePrompt.ProjectSaveRunning;
        }

        if (!IsReady)
        {
            return StudioClosePrompt.None;
        }

        if (!HasSavedProjectFolder)
        {
            return StudioClosePrompt.Draft;
        }

        return HasChangesSinceProjectSave ? StudioClosePrompt.UnsavedChanges : StudioClosePrompt.None;
    }

    /// <summary>
    /// Whether the project was saved as a folder that is still there. A destination that cannot
    /// be read counts as none: closing then asks what a draft is asked.
    /// </summary>
    public bool HasSavedProjectFolder
    {
        get
        {
            try
            {
                return StudioProjectDestination.Read(_store, ProjectId) is { } file && File.Exists(file);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Studio could not read where {ProjectId} was saved: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// Whether the composition differs from what it was when the project was opened, or last
    /// saved as a folder in this editor.
    /// </summary>
    public bool HasChangesSinceProjectSave =>
        Model is { } model && _projectSaveBaseline is { } baseline && !baseline.ContentEquals(model.EditableState);

    /// <summary>
    /// Puts the composition back as it was when the project was opened, or last saved as a
    /// folder in this editor. The window closes next, which writes it into the project.
    /// </summary>
    public void DiscardChangesSinceProjectSave()
    {
        if (!IsEditable || _projectSaveBaseline is not { } baseline || !HasChangesSinceProjectSave)
        {
            return;
        }

        Edit(model => model.RestoreEditableState(baseline));
    }

    /// <summary>
    /// Ends the session, when its window is closing for good. A running export is stopped, the
    /// edits are saved, the preview is disposed, and then the poster image is written. The save has
    /// happened by the time this returns; the task finishes when the rest has. A screen recording
    /// that is being saved as a video (<see cref="SaveScreenRecordingAsync"/>) is not stopped:
    /// the task does not finish before that save has said what came of it. A save of the project
    /// as a folder (<see cref="SaveProjectFolderAsync"/>) is stopped, which leaves nothing of
    /// it, and waited for. Calling it again returns the same task.
    /// </summary>
    /// <param name="deleteProject">
    /// True to delete the project instead of saving it. The preview is disposed first, and waited
    /// for, because it holds the media files open.
    /// </param>
    public Task CloseAsync(bool deleteProject = false) => _closeTask ??= CloseCoreAsync(deleteProject);

    private async Task CloseCoreAsync(bool deleteProject)
    {
        var wasReady = IsReady;
        _isClosed = true;
        FinishedCaptionDraft = null;
        _captionReplay = null;
        FinishAnnotationPreview();
        if (TrimDraft is { } draft && Model is { } model && model.SelectedClipId == draft.ClipId && !deleteProject)
        {
            var before = model.Manifest;
            if (draft.IsStart) model.SetTrimStart(draft.Edge);
            else model.SetTrimEnd(draft.Edge);
            _hasUnsavedEdits |= !ReferenceEquals(before, model.Manifest);
        }
        TrimDraft = null;
        _lifetime.Cancel();
        _exportCancellation?.Cancel();
        _projectFolderCancellation?.Cancel();
        _captionCancellation?.Cancel();
        var captionGeneration = _captionGeneration;
        var exportTask = _exportTask;
        var screenRecordingSave = _screenRecordingSave;
        var projectFolderSave = _projectFolderSave;
        var preview = DetachPreview();

        if (deleteProject)
        {
            CancelScheduledSave();
        }
        else
        {
            SaveNow();
            MarkLastUsed();
        }

        var project = Model?.Manifest;
        var paths = _paths;
        var events = _events;

        if (preview is not null)
        {
            await DisposeQuietlyAsync(preview).ConfigureAwait(false);
        }

        await WaitQuietlyAsync(_audioTask).ConfigureAwait(false);
        await WaitQuietlyAsync(_captionApplication).ConfigureAwait(false);
        await WaitQuietlyAsync(Task.WhenAll(_sourcePeaksTasks)).ConfigureAwait(false);

        // A screen recording that is being saved as a video is waited for; that never fails.
        // The session has not closed before the save has said what came of it, so whoever
        // listens to the session until it has closed is told. And the copy reads the
        // recording, so the project is not deleted from under it.
        await screenRecordingSave.ConfigureAwait(false);

        // A save of the project as a folder was told to stop, and reads the recordings until
        // it has: the project is not deleted from under it either. That never fails.
        await projectFolderSave.ConfigureAwait(false);

        if (deleteProject)
        {
            // An export reads the same files, so it has to have let go of them as well.
            await WaitQuietlyAsync(exportTask).ConfigureAwait(false);
            await WaitQuietlyAsync(captionGeneration).ConfigureAwait(false);
            await DeleteProjectAsync().ConfigureAwait(false);
            return;
        }

        if (wasReady && project is not null && paths is not null && !StudioEditorModel.IsPlanOnlyProject(project))
        {
            await WritePosterQuietlyAsync(project, events, paths, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private IStudioPreview? DetachPreview()
    {
        if (_preview is not { } preview)
        {
            return null;
        }

        _preview = null;
        _shownUnfaded = null;
        preview.PositionChanged -= _positionHandler;
        preview.IsPlayingChanged -= _isPlayingHandler;
        preview.Failed -= _failedHandler;
        preview.Pause();
        IsPlaying = false;
        return preview;
    }

    /// <summary>
    /// Writes down that the project was in use until now. Cleanup removes the recordings of an
    /// exported project some days after it was last open, and counts from this time. Left at the
    /// time the editor opened, a project whose editor stayed open for longer than that would be
    /// removed the moment the editor closed, by the cleanup that follows every close. A project
    /// that was never read has nothing to write down, and a failure here is not the user's
    /// concern: the edits are saved separately, and that is reported.
    /// </summary>
    private void MarkLastUsed()
    {
        if (Model is not { } model)
        {
            return;
        }

        try
        {
            model.RefreshBookkeeping(_store.MarkOpened(ProjectId));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio could not note when {ProjectId} was last in use: {ex.Message}");
        }
    }

    private async Task DeleteProjectAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                _store.Delete(ProjectId);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= DeleteAttempts)
                {
                    var message = $"The project could not be deleted: {ex.Message}";
                    _post(() => ReportError(StudioEditorErrorKind.Delete, message));
                    return;
                }
            }

            // A decoder can keep a file open for a moment after it was told to let go.
            await Task.Delay(DeleteRetryDelay, _timeProvider).ConfigureAwait(false);
        }
    }

    private static async Task DisposeQuietlyAsync(IStudioPreview preview)
    {
        try
        {
            await preview.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio preview could not be disposed: {ex.Message}");
        }
    }

    private static async Task WaitQuietlyAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio export ended with an error while closing: {ex.Message}");
        }
    }

    // Helpers

    /// <summary>Runs <paramref name="action"/> on the session's thread and finishes when it has run.</summary>
    private Task PostAsync(Action action)
    {
        var completion = new TaskCompletionSource();
        _post(() =>
        {
            try
            {
                action();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        return completion.Task;
    }

    private void RaiseChanged(StudioEditorChanges changes, StudioAnnotation? previousAnnotation = null)
    {
        SyncUnfadedAnnotation(IsPlaying);
        if ((changes & (StudioEditorChanges.Project | StudioEditorChanges.Playback | StudioEditorChanges.State
            | StudioEditorChanges.Export | StudioEditorChanges.ProjectFolder | StudioEditorChanges.Captions)) != 0)
        {
            _annotationPasteGeneration++;
        }
        // Whatever moved the playhead or changed the scenes, a different current scene is said once.
        var sceneIndex = CurrentSceneIndex;
        if (sceneIndex != _raisedSceneIndex)
        {
            _raisedSceneIndex = sceneIndex;
            changes |= StudioEditorChanges.Scene;
        }

        Changed?.Invoke(this, new StudioEditorChangedEventArgs(changes) { PreviousAnnotation = previousAnnotation });
    }

    private void ReportError(StudioEditorErrorKind kind, string message) =>
        ErrorReported?.Invoke(this, new StudioEditorErrorEventArgs(kind, message));
}
