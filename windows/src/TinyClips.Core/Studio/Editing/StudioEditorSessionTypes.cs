namespace TinyClips.Core.Studio.Editing;

/// <summary>Where a <see cref="StudioEditorSession"/> is in opening its project.</summary>
public enum StudioEditorLoadState
{
    /// <summary>The project is being opened.</summary>
    Loading,

    /// <summary>The project is open and can be edited, played and exported.</summary>
    Ready,

    /// <summary>The project cannot be shown. <see cref="StudioEditorSession.UnavailableMessage"/> says why.</summary>
    Unavailable,
}

/// <summary>What a <see cref="StudioEditorSession"/> needs asked before its window closes.</summary>
public enum StudioClosePrompt
{
    /// <summary>Nothing. Close without asking.</summary>
    None,

    /// <summary>An export is running: keep exporting, or stop and close.</summary>
    ExportRunning,

    /// <summary>The project is being saved as a folder: keep saving, or stop and close.</summary>
    ProjectSaveRunning,

    /// <summary>The project has no saved project folder: keep it as a draft, or delete it.</summary>
    Draft,

    /// <summary>
    /// The project was saved as a folder and has changed since: save the folder, discard the
    /// changes, or keep editing.
    /// </summary>
    UnsavedChanges,
}

/// <summary>How a movie export from <see cref="StudioEditorSession"/> ended.</summary>
public enum StudioExportOutcome
{
    /// <summary>
    /// Nothing was rendered: there was nothing to export, an export was already running, or the
    /// edits could not be saved first.
    /// </summary>
    NotStarted,

    /// <summary>The video was written and its link is recorded in the project.</summary>
    Exported,

    /// <summary>The export was stopped. Nothing was written and nothing is reported.</summary>
    Cancelled,

    /// <summary>The export failed. The error has been reported.</summary>
    Failed,
}

/// <summary>How <see cref="StudioEditorSession.SaveScreenRecordingAsync"/> ended.</summary>
public enum StudioScreenRecordingOutcome
{
    /// <summary>
    /// Nothing was copied: there is no screen recording to save, a save was already under way,
    /// or the session has closed.
    /// </summary>
    NotStarted,

    /// <summary>The recording is saved as a video of its own, and that has been reported.</summary>
    Saved,

    /// <summary>
    /// The recording could not be saved. <see cref="StudioEditorSession.ScreenRecordingStatus"/>
    /// says why, and a session that had closed by then has reported it as an error.
    /// </summary>
    Failed,
}

/// <summary>How <see cref="StudioEditorSession.SaveProjectFolderAsync"/> ended.</summary>
public enum StudioProjectFolderSaveOutcome
{
    /// <summary>
    /// Nothing was copied: the project cannot be edited just now, a save was already under
    /// way, or the edits could not be written into the project first, which has been reported.
    /// </summary>
    NotStarted,

    /// <summary>The folder is there, with the project as it was when the save began.</summary>
    Saved,

    /// <summary>The save was stopped. Nothing is left of it.</summary>
    Cancelled,

    /// <summary>The save failed. <see cref="StudioProjectFolderSaveResult.Failure"/> says why.</summary>
    Failed,
}

/// <summary>What came of saving a project as a folder.</summary>
/// <param name="Outcome">How the save ended.</param>
/// <param name="ProjectFilePath">The <c>.tinyclips</c> file in the folder that was made, when one was.</param>
/// <param name="Failure">
/// What the store or the system refused with, when the save failed: a
/// <see cref="StudioProjectFolderException"/>, or what the system threw. The session does not
/// report it as an error: whoever asked for the save puts it into words.
/// </param>
public sealed record StudioProjectFolderSaveResult(
    StudioProjectFolderSaveOutcome Outcome,
    string? ProjectFilePath = null,
    Exception? Failure = null)
{
    public bool IsFirstSave { get; init; }
}

/// <summary>The parts of a <see cref="StudioEditorSession"/> that can change.</summary>
[Flags]
public enum StudioEditorChanges
{
    None = 0,

    /// <summary>Loading, ready or unavailable.</summary>
    State = 1,

    /// <summary>The project and what follows from it: undo, redo, the export size, the trim.</summary>
    Project = 2,

    /// <summary>The playhead, and whether the preview is playing.</summary>
    Playback = 4,

    /// <summary>Whether an export is running, and how far it is.</summary>
    Export = 8,

    /// <summary>Which zoom is selected.</summary>
    Selection = 16,

    /// <summary>Which scene the playhead is in. The layout controls show and change that scene.</summary>
    Scene = 32,

    /// <summary>Whether the screen recording is being saved as a video of its own, and what came of that.</summary>
    ScreenRecording = 64,

    /// <summary>Which panel of the inspector is on show, and whether a crop group of it is open.</summary>
    Inspector = 128,

    /// <summary>How far the save of the project as a folder is. That one starts or ends changes everything.</summary>
    ProjectFolder = 256,

    /// <summary>Whether captions are being generated, and how far that is.</summary>
    Captions = 512,

    /// <summary>The preview was replaced, because the project became a timeline or stopped being one. The view binds its surface to the new one.</summary>
    Preview = 1024,

    /// <summary>Only the geometry of the annotation being dragged in the preview changed.</summary>
    AnnotationGeometry = 2048,

    /// <summary>Only the selected zoom's focus changed during a gesture.</summary>
    ZoomFocus = 4096,

    /// <summary>A slider changed the selected annotation without changing its timing or layer.</summary>
    AnnotationSlider = 8192,

    CanvasPadding = 16384,
    GradientDirection = 32768,
    CameraPlacement = 65536,
    TrimDraft = 131072,

    /// <summary>Only the pointer's size changed during a slider gesture.</summary>
    PointerSize = 262144,

    /// <summary>Only the pointer's click bounce amount changed during a slider gesture.</summary>
    PointerBounceAmount = 524288,
    VoiceCleanup = 1048576,

    /// <summary>Only the selected music or narration gain changed during a slider gesture.</summary>
    AudioClipGain = 2097152,

    All = State | Project | Playback | Export | Selection | Scene | ScreenRecording | Inspector | ProjectFolder | Captions
        | Preview | AnnotationGeometry | ZoomFocus | AnnotationSlider | CanvasPadding | GradientDirection | CameraPlacement | TrimDraft | PointerSize | PointerBounceAmount | VoiceCleanup | AudioClipGain,
}

public sealed record StudioTrimDraft(string? ClipId, bool IsStart, double Start, double End, StudioTimeMap Map)
{
    public double Edge => IsStart ? Start : End;
}

public sealed class StudioEditorChangedEventArgs(StudioEditorChanges changes) : EventArgs
{
    public StudioEditorChanges Changes { get; } = changes;
    public StudioAnnotation? PreviousAnnotation { get; init; }

    public bool Includes(StudioEditorChanges change) => (Changes & change) != 0;
}

public sealed class StudioExportedEventArgs(string projectId, string path) : EventArgs
{
    public string ProjectId { get; } = projectId;

    /// <summary>The full path of the video that was written.</summary>
    public string Path { get; } = path;
}

/// <summary>What a <see cref="StudioEditorSession"/> was doing when something went wrong.</summary>
public enum StudioEditorErrorKind
{
    /// <summary>Saving the edits. The edits are still unsaved, and the next save tries again.</summary>
    Save,

    /// <summary>Rendering the video.</summary>
    Export,

    /// <summary>Deleting the project.</summary>
    Delete,

    /// <summary>Pinning the project against cleanup, or letting go of it. The project keeps what it had.</summary>
    Keep,

    /// <summary>
    /// Saving the screen recording of a project that cannot be shown as a video of its own.
    /// Reported only by a session that has closed: one that is open says it in
    /// <see cref="StudioEditorSession.ScreenRecordingStatus"/>, under the button that was pressed.
    /// </summary>
    ScreenRecording,

    /// <summary>Adding recordings to the timeline, or saving what that changed. The project keeps what it had.</summary>
    Timeline,

    /// <summary>Changing the plan: its segments, their takes, or a template. The plan keeps what it had.</summary>
    Plan,

    /// <summary>Adding, changing or removing a highlight. The project keeps what it had.</summary>
    Highlight,
}

public sealed class StudioEditorErrorEventArgs(StudioEditorErrorKind kind, string message) : EventArgs
{
    public StudioEditorErrorKind Kind { get; } = kind;

    /// <summary>A sentence that can be shown to the user.</summary>
    public string Message { get; } = message;
}
