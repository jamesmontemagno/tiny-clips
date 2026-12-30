using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Preview;
using TinyClips.Core.Studio.Transcription;

namespace TinyClips.App.ViewModels.Studio;

/// <summary>
/// Binds one Studio editor window to its <see cref="StudioEditorSession"/>. The session decides
/// what happens; this class turns its state into bindable values and brings its events to the
/// window. Used on the UI thread only.
/// </summary>
/// <remarks>
/// Every value is read from the session when it is asked for, so there is no second copy to keep
/// in step. A change to the project refreshes every binding; the playhead and export progress,
/// which change many times a second, refresh only what depends on them, and so do selecting
/// another zoom, cut or speed change, the playhead coming into another scene, and the inspector
/// showing another panel.
/// </remarks>
public sealed partial class StudioViewModel : ObservableObject
{
    private const string PlayGlyph = "\uE768";
    private const string PauseGlyph = "\uE769";

    // One id for everything said about saving the screen recording, so that what is said last
    // takes the place of what has not been read out yet.
    private const string ScreenRecordingActivityId = "StudioScreenRecordingSaved";

    private static readonly string[] PlaybackPropertyNames =
    [
        nameof(Playhead),
        nameof(ProjectPlayhead),
        nameof(CanAddNarration),
        nameof(CanAddSilence),
        nameof(IsPlaying),
        nameof(PlayPauseGlyph),
        nameof(PlayPauseLabel),
        nameof(TimeText),
        nameof(TimeAccessibleName),
        nameof(PlayheadText),
    ];

    private static readonly string[] ExportPropertyNames =
    [
        nameof(ExportProgressPercent),
        nameof(ExportPercentText),
    ];

    // What changes when the inspector shows another panel, or one of its crop groups is opened
    // or closed, and the project stays as it is.
    private static readonly string[] InspectorPropertyNames =
    [
        nameof(InspectorPanel),
        nameof(IsScreenCropOpen),
        nameof(IsScreenCroppedNoteVisible),
        nameof(ScreenCropHelpText),
        nameof(ScreenCropHeaderToolTip),
        nameof(IsCameraCropOpen),
        nameof(IsCameraCroppedNoteVisible),
        nameof(CameraCropHelpText),
        nameof(CameraCropHeaderToolTip),
    ];

    private static readonly string[] ScreenRecordingPropertyNames =
    [
        nameof(IsSavingScreenRecording),
        nameof(SaveScreenRecordingLabel),
        nameof(SaveScreenRecordingHelpText),
        nameof(ScreenRecordingStatus),
        nameof(HasScreenRecordingStatus),
    ];

    private readonly StudioEditorSession _session;
    private readonly IStudioProjectStore _store;
    private readonly ICaptureSettings _settings;
    private readonly IClipStorageService _storage;

    // Runs something on the UI thread, a moment later.
    private readonly Action<Action> _post;
    private readonly TimeProvider _timeProvider;
    private StudioEditorLoadState _lastState = StudioEditorLoadState.Loading;
    private string _errorMessage = string.Empty;
    private StudioEditorErrorKind? _errorKind;

    public StudioViewModel(
        string projectId,
        IStudioProjectStore store,
        IStudioPreviewFactory previewFactory,
        IStudioExportService exporter,
        ICaptureSettings settings,
        IClipStorageService storage,
        DispatcherQueue dispatcher,
        bool canFindPeople,
        IStudioCaptionGenerator captionGenerator)
        : this(
            projectId,
            store,
            previewFactory,
            exporter,
            settings,
            storage,
            action => dispatcher.TryEnqueue(() => action()),
            canFindPeople,
            captionGenerator: captionGenerator)
    {
    }

    /// <summary>
    /// For whoever has its own way onto the UI thread and its own clock. The unit tests do: a
    /// test has no dispatcher queue, and runs what was posted when it chooses to.
    /// </summary>
    internal StudioViewModel(
        string projectId,
        IStudioProjectStore store,
        IStudioPreviewFactory previewFactory,
        IStudioExportService exporter,
        ICaptureSettings settings,
        IClipStorageService storage,
        Action<Action> post,
        bool canFindPeople,
        TimeProvider? timeProvider = null,
        IStudioCaptionGenerator? captionGenerator = null)
    {
        _store = store;
        _settings = settings;
        _storage = storage;
        _post = post;
        _timeProvider = timeProvider ?? TimeProvider.System;
        CanFindPeople = canFindPeople;
        _session = new StudioEditorSession(
            projectId,
            store,
            previewFactory,
            exporter,
            settings,
            post,
            timeProvider,
            captionGenerator);
        _session.Changed += OnSessionChanged;
        _session.CaptionTextCommitRequested += CommitCaptionText;
        _session.InspectorRequested += OnInspectorRequested;
        _session.Exported += OnSessionExported;
        _session.AudioExported += OnSessionAudioExported;
        _session.ScreenRecordingSaved += OnSessionScreenRecordingSaved;
        _session.ErrorReported += OnSessionErrorReported;
        _settings.StudioExportResolutionChanged += OnExportResolutionChanged;
    }

    /// <summary>Raised when the editor goes from loading to ready or unavailable, or stops being ready.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised with a sentence a screen reader should say.</summary>
    public event EventHandler<StudioAnnouncementEventArgs>? Announced;

    /// <summary>Raised once an export has finished, with the path of the video.</summary>
    public event EventHandler<StudioExportedEventArgs>? Exported;

    /// <summary>
    /// Raised once the screen recording of a project that cannot be shown has been saved as a
    /// video of its own, with the path of that video. Also when the window has closed in the
    /// meantime.
    /// </summary>
    public event EventHandler<StudioExportedEventArgs>? ScreenRecordingSaved;

    /// <summary>
    /// Raised with a sentence for the user when saving, exporting or deleting failed, or when
    /// the screen recording could not be saved and the window had closed by then.
    /// </summary>
    public event EventHandler<StudioEditorErrorEventArgs>? ErrorReported;

    public string ProjectId => _session.ProjectId;

    public StudioProject? Project => _session.Project;

    // What is being typed goes in first, so that it is not put on top of the agent's edit later.
    // When it changed the project, the agent edited one that is no longer there, and is told so.
    internal bool ApplyAutomationProject(StudioProject updated, DateTimeOffset expectedModifiedAt)
    {
        var read = _session.Project;
        CommitCaptionText();
        return ReferenceEquals(read, _session.Project) && _session.ApplyAutomationProject(updated, expectedModifiedAt);
    }

    internal bool SaveForAutomationExport() => _session.SaveNow();

    // State

    public bool IsLoading => _session.State == StudioEditorLoadState.Loading;

    public bool IsReady => _session.IsReady;

    public bool IsUnavailable => _session.State == StudioEditorLoadState.Unavailable;

    public string UnavailableHeading => AppText.Get("DetailVMUnavailableHeading");

    public string UnavailableMessage
    {
        get
        {
            // Core supplies a single message, sometimes with a recovery warning after the reason.
            const string warning = " Saving the screen recording recovers the unedited original, including muted sound, without narration.";
            var message = _session.UnavailableMessage;
            var showWarning = message.EndsWith(warning, StringComparison.Ordinal);
            var reason = showWarning ? message[..^warning.Length] : message;
            var detail = reason switch
            {
                StudioEditorSession.MissingRecordingMessage => AppText.Get("DetailVMMissingRecording"),
                StudioEditorSession.MissingProjectMessage => AppText.Get("DetailVMMissingProject"),
                "The project could not be opened." => AppText.Get("DetailVMOpenFailed"),
                "This preview can't confirm the selected frame." => AppText.Get("DetailVMFrameUnavailable"),
                _ => reason,
            };
            return showWarning ? AppText.Format("DetailVMRecoveryWarning", detail) : detail;
        }
    }

    /// <summary>The heading and the reason as one sentence pair, for a screen reader.</summary>
    public string UnavailableDescription =>
        IsUnavailable ? AppText.Format("DetailVMUnavailableDescription", UnavailableHeading, UnavailableMessage) : string.Empty;

    // The way out for a project that cannot be shown

    /// <summary>
    /// Whether the project that cannot be shown still has its screen recording, which can then be
    /// saved as an ordinary video. The button for it shows only then.
    /// </summary>
    public bool CanSaveScreenRecording => IsUnavailable && _session.HasScreenRecordingToSave;

    /// <summary>
    /// True while the recording is being copied. The button stays enabled then, so that it
    /// keeps the keyboard focus: a button that is disabled while it has the focus passes the
    /// focus on. It says that it is busy instead, and a press does nothing more.
    /// </summary>
    public bool IsSavingScreenRecording => _session.IsSavingScreenRecording;

    /// <summary>What the button is called: its name for a screen reader at all times, and what it shows while nothing is being saved.</summary>
    public string SaveScreenRecordingName => AppText.Get("DetailVMSaveRecording");

    /// <summary>What the button shows: what it does, or that it is doing it.</summary>
    public string SaveScreenRecordingLabel => IsSavingScreenRecording ? AppText.Get("ExtraPrefSaving") : SaveScreenRecordingName;

    /// <summary>
    /// What a screen reader reads after the button's name: what the button does, or, while the
    /// recording is being copied, that it is being saved.
    /// </summary>
    public string SaveScreenRecordingHelpText => IsSavingScreenRecording
        ? AppText.Get("DetailVMSavingRecordingHelp")
        : AppText.Get("DetailVMSaveRecordingHelp");

    /// <summary>
    /// What came of saving the screen recording: that it is being saved, the name it got, or why
    /// it was not saved. Empty before.
    /// </summary>
    public string ScreenRecordingStatus => RecordingStatusText(_session.ScreenRecordingStatus);

    private static string RecordingStatusText(string status)
    {
        // Only the wrappers belong to Studio. Keep the filename and external errors verbatim.
        if (status == StudioScreenRecording.SavingMessage) return AppText.Get("ExtraPrefSavingRecording");
        const string saved = "Saved as ";
        if (status.StartsWith(saved, StringComparison.Ordinal) && status.EndsWith('.'))
        {
            return AppText.Format("DetailVMRecordingSaved", status[saved.Length..^1]);
        }

        var failed = StudioScreenRecording.GetNotSavedMessage(string.Empty);
        if (!status.StartsWith(failed, StringComparison.Ordinal)) return status;
        var reason = status[failed.Length..];
        return AppText.Format("DetailVMRecordingFailed", reason == StudioScreenRecording.NothingToSaveMessage
            ? AppText.Get("DetailVMNoRecording") : reason);
    }

    public bool HasScreenRecordingStatus => ScreenRecordingStatus.Length > 0;

    /// <summary>
    /// Saves the screen recording of a project that cannot be shown as an ordinary video, in the
    /// folder and under the name any saved video gets, and says in
    /// <see cref="ScreenRecordingStatus"/> what came of it. The project is left as it is. Never
    /// fails.
    /// </summary>
    /// <remarks>
    /// A press while the recording is being copied saves nothing more. The window may close
    /// while the recording is being copied. The copy goes on, and <see cref="CloseAsync"/> does
    /// not finish before it has said what came of it: whoever listens until the editor has
    /// closed is told of the video (<see cref="ScreenRecordingSaved"/>), or that there is none
    /// (<see cref="ErrorReported"/>).
    /// </remarks>
    public async Task SaveScreenRecordingAsync()
    {
        var saving = _session.SaveScreenRecordingAsync(() => _storage.GenerateFilePath(CaptureType.Video));
        if (_session.IsSavingScreenRecording)
        {
            // Said when the copy starts, and again at every press while it is under way. The
            // button looks and reads as busy then, and its focus has not moved, so nothing
            // else would answer the press.
            Announce(ScreenRecordingStatus, ScreenRecordingActivityId, StudioAnnouncementKind.Information);
        }

        var outcome = await saving;
        if (outcome == StudioScreenRecordingOutcome.NotStarted || _session.IsClosed)
        {
            // Nothing was saved by this press, or the window closed while the recording was
            // being copied: nobody is left to read anything out to, and the session has told
            // whoever still listens.
            return;
        }

        Announce(
            ScreenRecordingStatus,
            ScreenRecordingActivityId,
            outcome == StudioScreenRecordingOutcome.Saved ? StudioAnnouncementKind.Completed : StudioAnnouncementKind.Stopped);
    }

    /// <summary>
    /// False while loading, while exporting, while the project is being saved as a folder,
    /// and after closing. The whole editor follows it.
    /// </summary>
    public bool IsEditable => _session.IsEditable;

    public bool IsExporting => _session.IsExporting;

    public double ExportProgressPercent => _session.ExportProgress * 100;

    public string ExportPercentText => StudioEditorText.GetPercentText(_session.ExportProgress);

    /// <summary>The last error, until dismissed or resolved by a successful save or export.</summary>
    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError
    {
        get => _errorMessage.Length > 0;
        set
        {
            // The message bar's close button turns this off.
            if (!value)
            {
                _errorKind = null;
                ErrorMessage = string.Empty;
            }
        }
    }

    // Header

    public string ClipName => _session.ClipName;

    /// <summary>The size the next export comes to with the resolution Export offers first.</summary>
    public string ExportSizeText
    {
        get
        {
            var size = _session.Model?.Manifest is { } project
                ? StudioExportPresets.GetSize(StudioCanvasMath.NaturalSize(project), _settings.StudioExportResolution)
                : _session.CanvasSize;
            return AppText.Format("StudioExportsAt",
                double.IsFinite(size.Width) ? (long)size.Width : 0,
                double.IsFinite(size.Height) ? (long)size.Height : 0);
        }
    }

    public bool CanUndo => _session.CanUndo;

    public bool CanRedo => _session.CanRedo;

    public bool CanExport => _session.CanExport;

    public StudioCanvasDimensions? BaseCanvasSize => Project?.Canvas.Size;

    public void SetCanvasSize(StudioCanvasDimensions? size) => _session.SetCanvasSize(size);

    public int CanvasAspectIndex
    {
        get => (int)(Project?.Canvas.Aspect ?? StudioCanvasAspect.Auto);
        set
        {
            if (value is >= 0 and <= (int)StudioCanvasAspect.Portrait9X16 && value != CanvasAspectIndex)
            {
                _session.SetCanvasAspect((StudioCanvasAspect)value);
            }

            ResyncIfDifferent(value, CanvasAspectIndex);
        }
    }

    /// <summary>What the Canvas button says: "Canvas", and its aspect ratio once it has one.</summary>
    public string CanvasButtonText =>
        Project?.Canvas.Aspect is { } aspect and not StudioCanvasAspect.Auto
            ? AppText.Format("StudioCanvasAspect", StudioEditorModel.GetAspectName(aspect))
            : AppText.Get("StudioCanvas");

    /// <summary>The Canvas button's name for a screen reader, which would not say the dot.</summary>
    public string CanvasButtonAccessibleName =>
        AppText.Format("StudioCanvasName", Project?.Canvas.Aspect is { } aspect and not StudioCanvasAspect.Auto
            ? StudioEditorModel.GetAspectName(aspect)
            : AppText.Get("StudioAspectAuto.Text"));

    // Preview

    /// <summary>The live preview, once the project is open.</summary>
    public IStudioPreview? Preview => _session.Preview;

    /// <summary>The size of the canvas everything is laid out on in the editor.</summary>
    public double CanvasWidth => _session.CanvasSize.Width;

    public double CanvasHeight => _session.CanvasSize.Height;

    /// <summary>Canvas width over height. 16:9 until a project is open.</summary>
    public double CanvasAspectRatio =>
        CanvasWidth > 0 && CanvasHeight > 0 ? CanvasWidth / CanvasHeight : 16.0 / 9;

    public string PreviewDescription
    {
        get
        {
            if (!IsReady || _session.Model is not { } model) return string.Empty;
            var layout = LayoutName(model.EffectiveLayout);
            if (model.EffectiveLayout != StudioLayout.Bubble) return layout;
            return model.CurrentScene.Bubble.Anchor switch
            {
                StudioAnchor.TopLeft => AppText.Format("DetailVMPreviewTopLeft", layout),
                StudioAnchor.TopRight => AppText.Format("DetailVMPreviewTopRight", layout),
                StudioAnchor.BottomLeft => AppText.Format("DetailVMPreviewBottomLeft", layout),
                _ => AppText.Format("DetailVMPreviewBottomRight", layout),
            };
        }
    }

    /// <summary>The camera bubble in canvas pixels, or null when the layout has none.</summary>
    public StudioFrameRect? BubbleRect =>
        IsReady ? _session.GetBubbleRect(CanvasWidth, CanvasHeight) : null;

    // Transport

    /// <summary>The playhead in source time, as the trim bar shows it.</summary>
    public double Playhead => _session.Playhead;

    public bool IsPlaying => _session.IsPlaying;

    public string PlayPauseGlyph => IsPlaying ? PauseGlyph : PlayGlyph;

    public string PlayPauseLabel => IsPlaying ? AppText.Get("TrimPause") : AppText.Get("LaneUIPlayVideo");

    public string TimeText => _session.TimeText;

    public string TimeAccessibleName => AppText.Format("LaneUITimeName", TimeText);

    public double SourceDuration => _session.Model?.SourceDuration ?? 0;

    public double FrameDuration => _session.Model?.FrameDuration ?? 1.0 / 30;

    internal StudioTrimDraft? TrimDraft => _session.TrimDraft;

    public double TrimStart => TrimDraft?.Start ?? _session.Model?.TrimStart ?? 0;

    public double TrimEnd => TrimDraft?.End ?? _session.Model?.TrimEnd ?? 0;

    /// <summary>How far one key press or screen reader step moves a trim handle.</summary>
    public double TrimStep => StudioEditorText.GetTrimStep(FrameDuration, SourceDuration);

    private static string SecondsText(double seconds) =>
        AppText.Format("DetailVMSeconds", double.IsFinite(seconds) ? seconds : 0);

    private static string SecondsRangeText(double start, double end) =>
        AppText.Format("SoundVMRange", double.IsFinite(start) ? start : 0, double.IsFinite(end) ? end : 0);

    private static double RangeLength(double start, double end) =>
        double.IsFinite(end - start) ? Math.Max(0, end - start) : 0;

    public string TrimStartText => SecondsText(TrimStart);

    public string TrimEndText => SecondsText(TrimEnd);

    public string PlayheadText => _session.Model is { } model
        ? AppText.Format("LaneUITimeOf", StudioEditorModel.FormatTime(model.GetOutputTime(Playhead)), StudioEditorModel.FormatTime(model.OutputDuration))
        : string.Empty;

    private StudioScene Scene => _session.Model?.CurrentScene ?? new StudioScene();

    // Loading

    /// <summary>Opens the project. Finishes when the editor is ready or unavailable, and never fails.</summary>
    public Task LoadAsync() => _session.LoadAsync();

    internal Task LoadFromTrimmerAsync(StudioTrimmerDraft draft, double initialSourceTime) =>
        _session.LoadFromTrimmerAsync(draft, initialSourceTime);

    // Commands

    /// <summary>True while a pointer is dragging something. The keys that change the project wait until it lets go.</summary>
    public bool IsInGesture => _session.IsInGesture;

    public void BeginGesture() => _session.BeginGesture();

    public void EndGesture()
    {
        _session.EndGesture();
        if (_narrationLayoutHeld) OnPropertyChanged(string.Empty);
    }

    public void Undo() => _session.Undo();

    public void Redo() => _session.Redo();

    public void TogglePlayback() => _session.TogglePlayback();

    public void Pause() => _session.Pause();

    public void StepPreviousFrame() => _session.StepFrames(-1);

    public void StepNextFrame() => _session.StepFrames(1);

    public void StepBackOneSecond() => _session.StepSeconds(-1);

    public void StepForwardOneSecond() => _session.StepSeconds(1);

    public void GoToStart() => _session.GoToStart();

    public void GoToEnd() => _session.GoToEnd();

    public void Scrub(double sourceTime) => _session.Scrub(sourceTime);

    public void SetTrimStart(double sourceTime) => _session.SetTrimStart(sourceTime);

    public void SetTrimEnd(double sourceTime) => _session.SetTrimEnd(sourceTime);

    public void SetTrimStartAtPlayhead() => _session.SetTrimStartAtPlayhead();

    public void SetTrimEndAtPlayhead() => _session.SetTrimEndAtPlayhead();

    /// <summary>Moves the camera bubble so its top-left corner is at a point in canvas pixels.</summary>
    public void MoveBubbleTopLeft(double x, double y) =>
        _session.MoveBubbleTopLeft(x, y, CanvasWidth, CanvasHeight);

    /// <summary>
    /// Runs what a key press means. A layout chosen this way is read out, and so is what came of a scene, a zoom, a cut or a speed change.
    /// Closing is the window's to do: <see cref="StudioShortcutAction.RequestClose"/> does nothing here.
    /// Opening a project and saving this one ask something first, which is the window's to do as
    /// well: here they only say that they were asked for.
    /// </summary>
    public void Run(StudioShortcutAction action)
    {
        switch (action)
        {
            case StudioShortcutAction.TogglePlayback:
                TogglePlayback();
                break;
            case StudioShortcutAction.PreviousFrame:
                StepPreviousFrame();
                break;
            case StudioShortcutAction.NextFrame:
                StepNextFrame();
                break;
            case StudioShortcutAction.BackOneSecond:
                StepBackOneSecond();
                break;
            case StudioShortcutAction.ForwardOneSecond:
                StepForwardOneSecond();
                break;
            case StudioShortcutAction.GoToStart:
                GoToStart();
                break;
            case StudioShortcutAction.GoToEnd:
                GoToEnd();
                break;
            case StudioShortcutAction.SetTrimStartAtPlayhead:
                SetTrimStartAtPlayhead();
                break;
            case StudioShortcutAction.SetTrimEndAtPlayhead:
                SetTrimEndAtPlayhead();
                break;
            case StudioShortcutAction.SetHighlightInAtPlayhead:
                _ = SetHighlightInAtPlayheadAsync();
                break;
            case StudioShortcutAction.SetHighlightOutAtPlayhead:
                _ = SetHighlightOutAtPlayheadAsync();
                break;
            case StudioShortcutAction.LoopHighlight:
                LoopSelectedHighlight();
                break;
            case StudioShortcutAction.RemoveSelectedHighlight:
                RemoveSelectedHighlight();
                break;
            case StudioShortcutAction.ShowScreenLayout:
                SetLayoutFromKey(StudioLayout.Screen);
                break;
            case StudioShortcutAction.ShowBubbleLayout:
                SetLayoutFromKey(StudioLayout.Bubble);
                break;
            case StudioShortcutAction.ShowSideBySideLayout:
                SetLayoutFromKey(StudioLayout.SideBySide);
                break;
            case StudioShortcutAction.ShowCameraLayout:
                SetLayoutFromKey(StudioLayout.Camera);
                break;
            case StudioShortcutAction.AddZoom:
                AddZoomAtPlayhead();
                break;
            case StudioShortcutAction.RemoveSelectedZoom:
                RemoveSelectedZoom();
                break;
            case StudioShortcutAction.SplitScene:
                SplitSceneAtPlayhead();
                break;
            case StudioShortcutAction.RemoveCurrentScene:
                RemoveCurrentScene();
                break;
            case StudioShortcutAction.AddCut:
                AddCutAtPlayhead();
                break;
            case StudioShortcutAction.RemoveSelectedCut:
                RemoveSelectedCut();
                break;
            case StudioShortcutAction.AddSpeed:
                AddSpeedAtPlayhead();
                break;
            case StudioShortcutAction.RemoveSelectedSpeed:
                RemoveSelectedSpeed();
                break;
            case StudioShortcutAction.AddArrow:
                AddArrowAtPlayhead();
                break;
            case StudioShortcutAction.AddCallout:
                AddCalloutAtPlayhead();
                break;
            case StudioShortcutAction.AddText:
                AddTextAtPlayhead();
                break;
            case StudioShortcutAction.AddRectangle:
                AddRectangleAtPlayhead();
                break;
            case StudioShortcutAction.AddEllipse:
                AddEllipseAtPlayhead();
                break;
            case StudioShortcutAction.AddRedaction:
                AddRedactionAtPlayhead();
                break;
            case StudioShortcutAction.AddEmoji:
                AddEmojiAtPlayhead();
                break;
            case StudioShortcutAction.DuplicateSelectedAnnotation:
                DuplicateSelectedAnnotation();
                break;
            case StudioShortcutAction.CopySelectedAnnotation:
                _ = CopyAnnotationAsync();
                break;
            case StudioShortcutAction.PasteAnnotation:
                _ = PasteAnnotationAsync();
                break;
            case StudioShortcutAction.RemoveSelectedSound:
                RemoveSelectedSound();
                break;
            case StudioShortcutAction.RemoveSelectedAnnotation:
                RemoveSelectedAnnotation();
                break;
            case StudioShortcutAction.DeselectAnnotation:
                DeselectAnnotation();
                break;
            case StudioShortcutAction.Undo:
                Undo();
                break;
            case StudioShortcutAction.Redo:
                Redo();
                break;
            case StudioShortcutAction.Export:
                _ = ExportAsync();
                break;
            case StudioShortcutAction.CancelExport:
                CancelExport();
                break;
            case StudioShortcutAction.OpenProject:
                RequestOpenProject();
                break;
            case StudioShortcutAction.SaveProject:
                RequestSaveProject();
                break;
            case StudioShortcutAction.SaveProjectAs:
                RequestSaveProjectAs();
                break;
            case StudioShortcutAction.CancelProjectSave:
                CancelProjectSave();
                break;
        }
    }

    // Export

    public Func<string, string, Task<string?>>? ChooseExportFile { get; set; }

    /// <summary>
    /// Asks for the resolution and quality, and answers whether to go on. The choices are read
    /// from the options it is given. Without one, the saved choice is used without asking.
    /// </summary>
    public Func<StudioExportOptionsModel, Task<bool>>? ChooseExportOptions { get; set; }

    /// <summary>Only an explicit "Export without captions" answer authorizes a movie with neither track.</summary>
    public Func<StudioExportOptionsModel, Task<bool>>? ChooseExportWithoutCaptionsOptions { get; set; }

    /// <summary>
    /// The window's one export, from choosing its options and file to the end of its render. Video,
    /// audio, step and highlight exports all start only from idle, so they never overlap.
    /// </summary>
    private readonly StudioExportFlow _exportFlow = new();

    /// <summary>
    /// Asks for the resolution and quality, then for the video filename and folder, and renders
    /// using the codec chosen in settings.
    /// </summary>
    public async Task<StudioExportOutcome> ExportAsync()
    {
        CommitCaptionText();
        if (!_exportFlow.IsIdle || !_session.CanExport) return StudioExportOutcome.NotStarted;
        StudioExportTarget target;
        StudioExportChoice choice;
        var finished = UsesFinishedCaptions;
        var omitCaptions = IsCaptionReviewRequired;
        if (omitCaptions && ChooseExportWithoutCaptionsOptions is null)
        {
            ShowExportError(AppText.Get("DetailVMReviewCaptions"));
            return StudioExportOutcome.NotStarted;
        }

        _exportFlow.TryBeginChoosing(StudioExportKind.Video);
        try
        {
            try
            {
                Pause();
                var chosen = await ChooseExportChoiceAsync(omitCaptions);
                if (!_session.CanExport) return StudioExportOutcome.NotStarted;
                if (chosen is not { } answered) return StudioExportOutcome.Cancelled;
                choice = answered;
                var saved = SavedProjectFile;
                var folder = saved is not null ? Path.GetDirectoryName(saved)! : _storage.OutputDirectory(CaptureType.Video);
                if (saved is not null && !Directory.Exists(folder))
                {
                    ShowExportError(AppText.Get("HandoffExportFolder"));
                    folder = _storage.OutputDirectory(CaptureType.Video);
                }

                if (ChooseExportFile is null)
                {
                    throw new InvalidOperationException(AppText.Get("PlanningVMNoExportPicker"));
                }

                var path = await ChooseExportFile(folder, StudioProjectFolder.FolderName(ClipName) + ".mp4");
                if (path is null) return StudioExportOutcome.Cancelled;
                if (!_session.CanExport) return StudioExportOutcome.NotStarted;
                CommitCaptionText();
                if (finished != UsesFinishedCaptions || omitCaptions != IsCaptionReviewRequired)
                {
                    ShowExportError(AppText.Get("HandoffExportCaptions"));
                    return StudioExportOutcome.NotStarted;
                }

                target = StudioExportTarget.Capture(path);
            }
            catch (Exception ex)
            {
                ShowExportError(AppText.Format("HandoffExportDestination", ex.Message));
                return StudioExportOutcome.Failed;
            }

            _exportFlow.TryBeginRendering();
            var wasExporting = _session.IsExporting;
            var export = _session.ExportAsync(() => target.Path, _settings.VideoCodec, target, choice, omitCaptions);
            if (!wasExporting && _session.IsExporting)
            {
                Announce(AppText.Get("HandoffExportStart"), "StudioExportStarted", StudioAnnouncementKind.Information);
            }

            // Finishing is announced when the session reports the video, and a failure by the message
            // bar that shows it.
            var outcome = await export;
            if (outcome == StudioExportOutcome.Cancelled && !_session.IsClosed)
            {
                Announce(AppText.Get("HandoffExportStop"), "StudioExportCancelled", StudioAnnouncementKind.Stopped);
            }

            return outcome;
        }
        finally
        {
            _exportFlow.Finish();
        }
    }

    public void CancelExport() => _session.CancelExport();

    // The saved choice is what Export offers first. Null when the user decided against exporting.
    private async Task<StudioExportChoice?> ChooseExportChoiceAsync(bool omitCaptions)
    {
        var saved = new StudioExportChoice(_settings.StudioExportResolution, _settings.StudioExportQuality);
        var ask = omitCaptions ? ChooseExportWithoutCaptionsOptions : ChooseExportOptions;
        if (ask is null || _session.Model?.Manifest is not { } project)
        {
            return omitCaptions ? null : saved;
        }

        var options = StudioExportPresets.CreateOptions(project, _settings.VideoCodec, saved);
        if (!await ask(options))
        {
            return null;
        }

        var remembered = options.ChoiceToRemember;
        _settings.StudioExportResolution = remembered.Resolution;
        _settings.StudioExportQuality = remembered.Quality;
        return options.Choice;
    }

    // Closing

    /// <summary>What to ask before the window closes.</summary>
    public StudioClosePrompt GetClosePrompt()
    {
        CommitCaptionText();
        return _session.GetClosePrompt();
    }

    /// <summary>
    /// Ends the editor when its window is closing for good. The edits are saved by the time this
    /// returns; the task finishes when the preview has let go of its files and, for
    /// <paramref name="deleteProject"/>, the project is gone. A screen recording that is being
    /// saved at that moment (<see cref="SaveScreenRecordingAsync"/>) is waited for as well, so
    /// that the editor has not closed before it has been said what came of that save.
    /// </summary>
    public Task CloseAsync(bool deleteProject)
    {
        if (!deleteProject && IsEditable) CommitCaptionText();
        _session.CaptionTextCommitRequested -= CommitCaptionText;
        _session.InspectorRequested -= OnInspectorRequested;
        _originalAudioCancel?.Cancel();
        DetachAnnotationClipboard();
        _captionNoticeTimer?.Dispose();
        _captionNoticeTimer = null;
        // The settings outlive every editor, and would keep this one in memory.
        _settings.StudioExportResolutionChanged -= OnExportResolutionChanged;
        return _session.CloseAsync(deleteProject);
    }

    // The header says what the next export comes to, and the resolution can be chosen in another
    // editor or by an agent.
    private void OnExportResolutionChanged(object? sender, EventArgs e) =>
        _post(() =>
        {
            if (!_session.IsClosed)
            {
                OnPropertyChanged(nameof(ExportSizeText));
            }
        });

    // Session events

    private void OnSessionChanged(object? sender, StudioEditorChangedEventArgs e)
    {
        if (e.Changes == StudioEditorChanges.AudioClipGain)
        {
            RaiseAudioClipGainChanges();
            return;
        }
        if (e.Changes == StudioEditorChanges.VoiceCleanup)
        {
            RaiseVoiceCleanupChanges();
            return;
        }
        if (e.Includes(StudioEditorChanges.TrimDraft))
        {
            OnPropertyChanged(nameof(TrimStart));
            OnPropertyChanged(nameof(TrimEnd));
            OnPropertyChanged(nameof(TrimStartText));
            OnPropertyChanged(nameof(TrimEndText));
            OnPropertyChanged(nameof(KeptSegments));
            OnPropertyChanged(nameof(TrimDraft));
            if (e.Changes == StudioEditorChanges.TrimDraft) return;
        }

        if (e.Includes(StudioEditorChanges.AnnotationSlider) && e.PreviousAnnotation is { } before && SelectedAnnotation is { } after)
        {
            RaiseAnnotationSliderChanges(before, after);
            if (e.Changes == StudioEditorChanges.AnnotationSlider) return;
        }

        RaiseAnnotationClipboardAvailability();
        if (e.Includes(StudioEditorChanges.State)
            || e.Includes(StudioEditorChanges.Project)
            || e.Includes(StudioEditorChanges.Selection))
        {
            InvalidateClipStrip();
            InvalidatePlan();
        }

        if (e.Includes(StudioEditorChanges.State) || e.Includes(StudioEditorChanges.Project))
        {
            RefreshChapterReview();
            ClearSaveErrorIfSaved();
            RememberZoomStateAtPlayhead();
            RememberCutStateAtPlayhead();
            RememberSpeedStateAtPlayhead();
            RememberAnnotationStateAtPlayhead();
            RememberSceneStateAtPlayhead();
            RememberCaptionStateAtPlayhead();
            AnnounceCaptionReviewIfNeeded();
            UpdatePanelsForEmptyPlan();
            OnPropertyChanged(string.Empty);
        }
        else
        {
            if (e.Includes(StudioEditorChanges.AnnotationGeometry))
            {
                OnPropertyChanged(nameof(AnnotationHandles));
                if (HasAnnotationLens)
                {
                    OnPropertyChanged(nameof(AnnotationLensDiameter));
                    OnPropertyChanged(nameof(AnnotationLensDiameterText));
                }
            }

            if (e.Includes(StudioEditorChanges.CanvasPadding))
            {
                OnPropertyChanged(nameof(CanvasPadding));
                OnPropertyChanged(nameof(CanvasPaddingText));
                OnPropertyChanged(nameof(BubbleRect));
            }

            if (e.Includes(StudioEditorChanges.GradientDirection))
            {
                OnPropertyChanged(nameof(GradientDirectionDegrees));
                OnPropertyChanged(nameof(GradientDirectionText));
                OnPropertyChanged(nameof(BackgroundPresetId));
            }

            if (e.Includes(StudioEditorChanges.CameraPlacement))
            {
                OnPropertyChanged(nameof(CameraAnchorIndex));
                OnPropertyChanged(nameof(CameraOffsetX));
                OnPropertyChanged(nameof(CameraOffsetXText));
                OnPropertyChanged(nameof(CameraOffsetY));
                OnPropertyChanged(nameof(CameraOffsetYText));
                OnPropertyChanged(nameof(PreviewDescription));
                OnPropertyChanged(nameof(BubbleRect));
            }

            if (e.Includes(StudioEditorChanges.PointerSize))
            {
                OnPropertyChanged(nameof(PointerSizePosition));
                OnPropertyChanged(nameof(PointerSizeText));
                OnPropertyChanged(nameof(CanResetPointerSize));
            }

            if (e.Includes(StudioEditorChanges.PointerBounceAmount))
            {
                OnPropertyChanged(nameof(PointerBounceAmountPosition));
                OnPropertyChanged(nameof(PointerBounceAmountText));
                OnPropertyChanged(nameof(CanResetPointerBounceAmount));
            }

            if (e.Includes(StudioEditorChanges.ZoomFocus))
            {
                OnPropertyChanged(nameof(ZoomPad));
                OnPropertyChanged(nameof(ZoomFocusX));
                OnPropertyChanged(nameof(ZoomFocusXText));
                OnPropertyChanged(nameof(ZoomFocusY));
                OnPropertyChanged(nameof(ZoomFocusYText));
                OnPropertyChanged(nameof(AnnotationHandles));
            }

            if (e.Includes(StudioEditorChanges.Selection))
            {
                RaiseSelectionChanged();
                RaiseTimelineChanged();
                RaisePlanSelectionChanged();
            }

            // The playhead has come into another scene: by a seek, or by playing.
            if (e.Includes(StudioEditorChanges.Scene))
            {
                RaiseSceneChanged();
            }

            if (e.Includes(StudioEditorChanges.Playback))
            {
                Raise(PlaybackPropertyNames);
                RaiseHighlightPlayback();
                RaiseZoomStateAtPlayhead();
                RaiseCutStateAtPlayhead();
                RaiseSpeedStateAtPlayhead();
                RaiseAnnotationStateAtPlayhead();
                RaiseSceneStateAtPlayhead();
                RaiseCaptionStateAtPlayhead();
            }

            if (e.Includes(StudioEditorChanges.Export))
            {
                Raise(ExportPropertyNames);
            }

            if (e.Includes(StudioEditorChanges.ScreenRecording))
            {
                Raise(ScreenRecordingPropertyNames);
            }

            if (e.Includes(StudioEditorChanges.Inspector))
            {
                Raise(InspectorPropertyNames);
            }

            if (e.Includes(StudioEditorChanges.Captions))
            {
                Raise(CaptionGenerationPropertyNames);
                if (!IsGeneratingCaptions) Raise(CaptionReviewPropertyNames);
            }

            if (e.Includes(StudioEditorChanges.ProjectFolder))
            {
                Raise(ProjectFolderPropertyNames);
            }
        }

        // The preview was opened again, or let go of: its view is bound again by the window.
        if (e.Includes(StudioEditorChanges.Preview))
        {
            if (IsRecordingNarration) StopNarration();
            OnPropertyChanged(nameof(Preview));
            OnPropertyChanged(nameof(CanReplayDraftCaption));
        }

        if (_session.State != _lastState)
        {
            _lastState = _session.State;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnSessionExported(object? sender, StudioExportedEventArgs e)
    {
        ClearExportError();
        Announce(AppText.Get("HandoffExportFinish"), "StudioExportFinished", StudioAnnouncementKind.Completed);
        Exported?.Invoke(this, e);
    }

    private void OnSessionScreenRecordingSaved(object? sender, StudioExportedEventArgs e) => ScreenRecordingSaved?.Invoke(this, e);

    private void OnSessionErrorReported(object? sender, StudioEditorErrorEventArgs e)
    {
        var message = SessionErrorText(e);
        ShowError(message, e.Kind);
        ErrorReported?.Invoke(this, new StudioEditorErrorEventArgs(e.Kind, message));
    }

    // The session exposes the error kind but embeds the underlying diagnostic in a sentence.
    private static string SessionErrorText(StudioEditorErrorEventArgs error)
    {
        const string save = "Studio could not save this project: ";
        const string keep = "Studio could not change whether this project is kept: ";
        const string delete = "The project could not be deleted: ";
        const string export = "Studio export failed: ";
        const string audio = "Audio export failed: ";
        const string highlight = "Studio could not add this highlight: ";
        var message = error.Message;
        return error.Kind switch
        {
            StudioEditorErrorKind.ScreenRecording => RecordingStatusText(message),
            StudioEditorErrorKind.Save when message.StartsWith(save, StringComparison.Ordinal) =>
                AppText.Format("DetailVMSaveFailed", message[save.Length..]),
            StudioEditorErrorKind.Keep when message.StartsWith(keep, StringComparison.Ordinal) =>
                AppText.Format("DetailVMKeepFailed", message[keep.Length..]),
            StudioEditorErrorKind.Delete when message.StartsWith(delete, StringComparison.Ordinal) =>
                AppText.Format("DetailVMDeleteFailed", message[delete.Length..]),
            StudioEditorErrorKind.Export when message.StartsWith(export, StringComparison.Ordinal) =>
                AppText.Format("DetailVMExportFailed", message[export.Length..]),
            StudioEditorErrorKind.Export when message.StartsWith(audio, StringComparison.Ordinal) =>
                AppText.Format("DetailVMAudioFailed", message[audio.Length..]),
            StudioEditorErrorKind.Highlight when message.StartsWith(highlight, StringComparison.Ordinal) =>
                AppText.Format("DetailVMHighlightFailed", message[highlight.Length..]),
            _ => message switch
            {
                StudioFinishedCaptionTrack.ReviewMessage => AppText.Get("DetailVMReviewCaptions"),
                "The caption output changed. Choose the export options again." => AppText.Get("HandoffExportCaptions"),
                "The project was changed outside the editor. Close the editor and open the project again." => AppText.Get("DetailVMChangedOutside"),
                "This highlight needs review. Fix its In and Out first." => AppText.Get("DetailVMReviewHighlight"),
                "This highlight needs review. Mark new bounds on the current take." => AppText.Get("DetailVMReviewBounds"),
                "Review the captions for this step, or export it without captions." => AppText.Get("DetailVMReviewStep"),
                "Choose an .m4a, .mp3 or .wav file for the audio." => AppText.Get("DetailVMAudioType"),
                "Choose a new filename: an audio export never replaces a file." => AppText.Get("DetailVMAudioName"),
                _ => message,
            },
        };
    }

    /// <summary>Shows a sentence in the window's message bar, which also reads it out.</summary>
    public void ShowError(string message) => ShowError(message, null);

    private void ShowExportError(string message) => ShowError(message, StudioEditorErrorKind.Export);

    private void ShowError(string message, StudioEditorErrorKind? kind)
    {
        _errorKind = kind;
        ErrorMessage = message;
    }

    private void ClearExportError()
    {
        if (_errorKind == StudioEditorErrorKind.Export)
        {
            HasError = false;
        }
    }

    private void ClearSaveErrorIfSaved()
    {
        if (_errorKind == StudioEditorErrorKind.Save && !_session.HasUnsavedEdits)
        {
            _errorKind = null;
            _errorMessage = string.Empty;
        }
    }

    // Helpers

    private void Announce(string message, string activityId, StudioAnnouncementKind kind) =>
        Announced?.Invoke(this, new StudioAnnouncementEventArgs(message, activityId, kind));

    private void Raise(string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>
    /// Whether a value that a control hands over asks for anything. A control that is bound both
    /// ways also hands back what it has just been told to show: every slider does when the
    /// project changes under it, with its panel on show or not. That is no request. Passed on, it
    /// would be taken for an edit of the selected zoom, which shows the Zoom panel, and a value
    /// that is worked out from the project, as where a zoom looks inside a crop is, would be
    /// written back in another form: an edit nobody made, in the middle of an Undo as well.
    /// Every setter that a control is bound to passes on only a value that is not the one on show.
    /// </summary>
    private static bool IsRequest(double value, double shown) => !(Math.Abs(value - shown) <= ValueTolerance);

    /// <summary>
    /// A control keeps the value it was given even when the editor did not take it, for example an
    /// index a list passes through while it is being built. This puts the real value back, a moment
    /// later so the control is not changed again from inside its own change notice.
    /// </summary>
    private void ResyncIfDifferent<T>(T requested, T actual, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (!EqualityComparer<T>.Default.Equals(requested, actual) && propertyName is not null)
        {
            _post(() => OnPropertyChanged(propertyName));
        }
    }
}
