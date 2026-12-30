using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TinyClips.App.Models.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.App.Views.Studio;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Preview;
using TinyClips.Core.Studio.Rendering;
using TinyClips.Core.Studio.Transcription;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace TinyClips.App.Services.Studio;

/// <summary>What came of opening a project from its <c>.tinyclips</c> file.</summary>
/// <param name="Window">The editor on the copy that was made, when one was opened.</param>
/// <param name="Failure">
/// Why none was, as a sentence for the user. Null where there is nothing to say: the editor
/// is open, the app is exiting, or the same file was being opened already.
/// </param>
public sealed record StudioProjectOpenResult(Window? Window, string? Failure);

internal enum StudioTrimmerChoice { Cancel, NewDraft, OpenExisting }

/// <summary>
/// What an editor window asks of the app for the project as a whole: another project opened,
/// the system's pickers, and a folder shown in Explorer. <see cref="StudioWindowService"/> is
/// the one that answers.
/// </summary>
public interface IStudioProjectHost
{
    /// <summary>Opens the editor for a project in the store, or brings its window to the front.</summary>
    Window? Open(string projectId);

    /// <summary>Asks for a <c>.tinyclips</c> file. Null when none was chosen.</summary>
    Task<string?> ChooseProjectFileAsync(Window owner);

    /// <summary>Asks for the folder a project is to be saved in. Null when none was chosen.</summary>
    Task<string?> ChooseSaveFolderAsync(Window owner);
    Task<string?> ChooseExportFileAsync(Window owner, string folder, string filename);

    /// <summary>Asks for an SRT or WebVTT file to read. Null when none was chosen.</summary>
    Task<string?> ChooseCaptionFileAsync(Window owner);

    /// <summary>Asks where to write captions. Null when nowhere was chosen.</summary>
    Task<string?> ChooseCaptionExportFileAsync(Window owner, string folder, string filename, StudioCaptionFormat format);

    /// <summary>Asks where to write a project's sound, as a file of the given format. Null when nowhere was chosen.</summary>
    Task<string?> ChooseAudioExportFileAsync(Window owner, string folder, string filename, StudioAudioExportFormat format);

    /// <summary>Asks for the MP4 or MOV videos to add to a timeline. Empty when none was chosen.</summary>
    Task<IReadOnlyList<string>> ChooseVideoFilesAsync(Window owner);

    /// <summary>Asks for a plan template file to import. Null when none was chosen.</summary>
    Task<string?> ChoosePlanTemplateFileAsync(Window owner);

    /// <summary>Asks where to write a plan template file. Null when nowhere was chosen.</summary>
    Task<string?> ChoosePlanTemplateExportFileAsync(Window owner, string filename);

    /// <summary>Where plan templates are kept, or null when this app has none.</summary>
    StudioPlanTemplateStore? PlanTemplates { get; }

    /// <summary>
    /// Asks for a video of the Clips Library to add to the timeline of <paramref name="destination"/>.
    /// Null when none was chosen. A video that was exported from a single recording brings that
    /// recording's layers and edits with it; any other is a video of its own. Fails with a
    /// sentence for the user when the choice cannot be used.
    /// </summary>
    Task<StudioTimelineImport?> ChooseLibraryVideoAsync(Window owner, StudioViewModel destination, CancellationToken cancellationToken);

    /// <summary>Whether another recording can be made for a timeline now, which it cannot while a capture is under way.</summary>
    bool CanRecordSegment { get; }

    /// <summary>
    /// Puts the editor away, records a take with the app's own capture flow, and brings the editor
    /// back. Null when the take was cancelled. The take stays in the Studio drafts either way.
    /// A plan segment brings its target, devices, cue and script to the recording.
    /// </summary>
    Task<StudioTimelineImport?> RecordSegmentAsync(
        Window owner,
        StudioViewModel destination,
        StudioSegmentRecordingRequest? segment,
        CancellationToken cancellationToken);

    /// <summary>Whether Export asks for a resolution and quality, or uses the saved ones.</summary>
    bool AsksForExportOptions { get; }

    /// <summary>Copies a saved project into the store as a new draft and opens the editor on the copy.</summary>
    Task<StudioProjectOpenResult> OpenProjectFileAsync(string path);

    /// <summary>Shows a file in Explorer, selected in its folder.</summary>
    void Reveal(string path);

    /// <summary>Says a sentence to the user where no window is left to show it.</summary>
    void Tell(string message);
}

/// <summary>
/// Opens Studio editor windows, one per project, and looks after what follows from one closing:
/// the project stops counting as open, and storage cleanup gets a turn. It also opens a project
/// that was saved as a folder. Used on the UI thread.
/// </summary>
public sealed class StudioWindowService : IStudioProjectHost
{
    // A copy that is still running after this long is said to be running: nothing else shows
    // that a project file was opened until its editor is there.
    private static readonly TimeSpan OpeningNoticeDelay = TimeSpan.FromSeconds(2);

    // Exit does not wait for a poster image. The edits are on disk before the wait starts.
    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(3);

    private readonly IStudioProjectStore _store;
    private readonly IStudioPreviewFactory _previews;
    private readonly IStudioExportService _exporter;
    private readonly IStudioCaptionGenerator _captionGenerator;
    private readonly IStudioPreviewViewFactory _previewViews;
    private readonly ICaptureSettings _settings;
    private readonly IClipStorageService _storage;
    private readonly StudioProjectTracker _tracker;
    private readonly StudioProjectCleanupService _cleanup;
    private readonly Dictionary<string, StudioWindow> _windows = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deletingProjectIds = new(StringComparer.Ordinal);
    private readonly List<Task> _teardowns = [];

    // The project files that are being copied into the store right now, by their full path.
    private readonly HashSet<string> _openingProjectFiles = new(StringComparer.OrdinalIgnoreCase);
    private bool _isExiting;

    public StudioWindowService(
        IStudioProjectStore store,
        IStudioPreviewFactory previews,
        IStudioExportService exporter,
        IStudioPreviewViewFactory previewViews,
        ICaptureSettings settings,
        IClipStorageService storage,
        StudioProjectTracker tracker,
        StudioProjectCleanupService cleanup,
        IStudioCaptionGenerator captionGenerator)
    {
        _store = store;
        _captionGenerator = captionGenerator;
        _previews = previews;
        _exporter = exporter;
        _previewViews = previewViews;
        _settings = settings;
        _storage = storage;
        _tracker = tracker;
        _cleanup = cleanup;

        // An editor that opened or closed changes what the others list under Open recent.
        _tracker.Changed += OnOpenProjectsChanged;
    }

    /// <summary>Raised once an export has finished, with the path of the video that was written.</summary>
    public event EventHandler<StudioExportedEventArgs>? Exported;

    /// <summary>Raised after a Studio editor and its asynchronous teardown have finished.</summary>
    internal event EventHandler? EditorClosed;

    /// <summary>Whether any Studio editor is visible or still completing teardown.</summary>
    internal bool HasOpenEditors =>
        _windows.Count > 0 || _teardowns.Any(static task => !task.IsCompleted);

    /// <summary>
    /// Raised once the screen recording of a project that could not be shown has been saved as a
    /// video of its own, with the path of that video.
    /// </summary>
    public event EventHandler<StudioExportedEventArgs>? ScreenRecordingSaved;

    /// <summary>
    /// Raised with a sentence for the user when something failed and the window that would have
    /// shown it is gone, for example a project that could not be deleted, or a screen recording
    /// that was still being saved when its window closed and could not be.
    /// </summary>
    public event EventHandler<StudioEditorErrorEventArgs>? ErrorReported;

    /// <summary>
    /// Raised when an editor that is not in front has finished something with its captions, such
    /// as generating them, so the app can say so in a notification that opens the editor.
    /// </summary>
    public event EventHandler<StudioProjectNotificationEventArgs>? CaptionNotificationRequested;

    /// <summary>
    /// How a window is shown and brought to the front. The app replaces this with the way it
    /// activates its other windows.
    /// </summary>
    public Action<Window> ActivateWindow { get; set; } = static window => window.Activate();

    /// <summary>
    /// Whether people can be found in a camera picture, which is what blurring or removing the
    /// camera's background takes. It is asked once for each editor, when its window is opened,
    /// and the editor offers the Camera background choice of its Camera panel only when the answer
    /// is yes. The app's answer is whether the model that finds people is next to it.
    /// </summary>
    public Func<bool> CanFindPeople { get; set; } = static () => StudioPersonFinders.IsAvailable;

    /// <summary>
    /// How a <c>.tinyclips</c> file is asked for: the system's open picker, owned by the window
    /// that asks. Returns the file's path, or null when none was chosen.
    /// </summary>
    public Func<Window, Task<string?>> ChooseProjectFile { get; set; } = PickProjectFileAsync;

    /// <summary>
    /// How the folder a project is saved in is asked for: the system's folder picker, owned by
    /// the window that asks. Returns the folder's path, or null when none was chosen.
    /// </summary>
    public Func<Window, Task<string?>> ChooseSaveFolder { get; set; } = PickFolderAsync;
    public Func<Window, string, string, Task<string?>> ChooseExportFile { get; set; } = PickExportFileAsync;

    /// <summary>Whether Export asks for a resolution and quality, or uses the saved ones.</summary>
    public bool AsksForExportOptions { get; set; } = true;

    Task<string?> IStudioProjectHost.ChooseExportFileAsync(Window owner, string folder, string filename) =>
        ChooseExportFile(owner, folder, filename);

    Task<string?> IStudioProjectHost.ChooseCaptionFileAsync(Window owner) => PickCaptionFileAsync(owner);

    Task<IReadOnlyList<string>> IStudioProjectHost.ChooseVideoFilesAsync(Window owner) => ChooseVideoFiles(owner);

    Task<string?> IStudioProjectHost.ChoosePlanTemplateFileAsync(Window owner) => PickPlanTemplateFileAsync(owner);

    Task<string?> IStudioProjectHost.ChoosePlanTemplateExportFileAsync(Window owner, string filename) =>
        PickPlanTemplateExportFileAsync(owner, filename);

    /// <summary>
    /// Where plan templates are kept: the built-in ones and the user's own. Set by the app; each
    /// editor opened after it is set offers them.
    /// </summary>
    public StudioPlanTemplateStore? PlanTemplates { get; set; }

    /// <summary>Where saved Studio styles are kept. Set by the app; each editor opened after it is set offers them.</summary>
    public StudioStyleCatalog? StyleCatalog { get; set; }

    bool IStudioProjectHost.CanRecordSegment => _editorHiddenForRecording is null && CanRecordStudioSegment();

    /// <summary>
    /// How videos are asked for: the system's open picker, owned by the window that asks. Returns
    /// the paths in the order the picker gives them, none when nothing was chosen.
    /// </summary>
    public Func<Window, Task<IReadOnlyList<string>>> ChooseVideoFiles { get; set; } = PickVideoFilesAsync;

    /// <summary>
    /// How a video of the Clips Library is asked for, owned by the window that asks. Returns the
    /// entry that was chosen, or null when none was. The app answers with the Clips Library's videos.
    /// </summary>
    public Func<Window, Task<ClipEntry?>> ChooseLibraryVideo { get; set; } = static _ => Task.FromResult<ClipEntry?>(null);

    /// <summary>Whether a take can be recorded for a timeline now: nothing else is being captured.</summary>
    public Func<bool> CanRecordStudioSegment { get; set; } = static () => false;

    /// <summary>
    /// Records one take as the app records a Studio video, for a plan segment when there is one,
    /// and returns the id of the draft it made, or null when it was cancelled or discarded. Throws
    /// with a sentence for the user when the take cannot be made.
    /// </summary>
    public Func<StudioSegmentRecordingRequest?, CancellationToken, Task<string?>> RecordStudioSegment { get; set; } =
        static (_, _) => throw new InvalidOperationException("Recording another segment is not available.");

    /// <summary>
    /// Records a camera-only take for a plan segment and returns the path of the video it made, or
    /// null when it was cancelled or discarded. Throws with a sentence for the user when the take
    /// cannot be made.
    /// </summary>
    public Func<StudioSegmentRecordingRequest, CancellationToken, Task<string?>> RecordStudioCameraTake { get; set; } =
        static (_, _) => throw new InvalidOperationException("Recording a camera take is not available.");

    internal IAudioDeviceService? Microphones { get; set; }
    internal Func<StudioViewModel, AudioInputDevice, CancellationToken, Task>? RecordNarration { get; set; }

    internal static async Task<string?> PickNarrationAsync(Window owner)
    {
        var picker = new FileOpenPicker { ViewMode = PickerViewMode.List };
        foreach (var extension in new[] { ".wav", ".m4a", ".aac", ".mp3" }) picker.FileTypeFilter.Add(extension);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    internal static async Task<string?> PickMusicAsync(Window owner)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary, ViewMode = PickerViewMode.List };
        foreach (var extension in new[] { ".mp3", ".m4a", ".aac", ".wav" }) picker.FileTypeFilter.Add(extension);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    internal static async Task<string?> PickImageOverlayAsync(Window owner)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            ViewMode = PickerViewMode.Thumbnail,
        };
        foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".webp" })
        {
            picker.FileTypeFilter.Add(extension);
        }
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    internal static async Task<string?> PickVideoOverlayAsync(Window owner)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary,
            ViewMode = PickerViewMode.Thumbnail,
        };
        foreach (var extension in StudioAnnotationVideoImporter.Extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    // The editor that is put away while its take is recorded. Its project is open all the while.
    private StudioWindow? _editorHiddenForRecording;

    private static async Task<IReadOnlyList<string>> PickVideoFilesAsync(Window owner)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary,
            ViewMode = PickerViewMode.Thumbnail,
        };
        foreach (var extension in ActivatedFile.VideoExtensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        var files = await picker.PickMultipleFilesAsync();
        return files.Select(static file => file.Path).ToArray();
    }

    /// <summary>
    /// What a chosen or dropped video is as an import: the file with what it was when it was chosen,
    /// so a file that is changed or swapped before it is copied is refused. Reads the files, so it
    /// runs off the UI thread.
    /// </summary>
    internal static Task<IReadOnlyList<StudioTimelineImport>> CaptureFileImportsAsync(
        IEnumerable<string> paths,
        CancellationToken cancellationToken)
    {
        var batch = paths.ToArray();
        return Task.Run<IReadOnlyList<StudioTimelineImport>>(
            () => batch
                .Select(path =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return new StudioTimelineImport(path, null, StudioMediaFileIdentity.Capture(path));
                })
                .ToArray(),
            cancellationToken);
    }

    async Task<StudioTimelineImport?> IStudioProjectHost.ChooseLibraryVideoAsync(
        Window owner,
        StudioViewModel destination,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await ChooseLibraryVideo(owner) is not { } entry)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var path = entry.Path;
        var linkedId = await Task.Run(() => _store.FindProjectIdByExportPath(path), cancellationToken);

        // A video exported from a recording comes in with the recording's own layers, as it was
        // last edited: the open editor has the newest edits (including caption text still being
        // typed), the store the saved ones. Keep the full manifest until the store stages its layers.
        StudioProject? recording = null;
        if (linkedId is not null && !string.Equals(linkedId, destination.ProjectId, StringComparison.Ordinal))
        {
            var current = FindOpenViewModel(linkedId) is { } open
                ? open.SnapshotForTimelineImport() ?? throw new InvalidOperationException(
                    "The linked Studio project is not ready. Wait for it to load and try again.")
                : await Task.Run(() => _store.Load(linkedId), cancellationToken);
            recording = StudioTimelineProjection.SingleRecording(current) is not null ? current : null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var identity = await Task.Run(() => StudioMediaFileIdentity.Capture(path), cancellationToken);
        return new StudioTimelineImport(path, recording, identity);
    }

    async Task<StudioTimelineImport?> IStudioProjectHost.RecordSegmentAsync(
        Window owner,
        StudioViewModel destination,
        StudioSegmentRecordingRequest? segment,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_windows.TryGetValue(destination.ProjectId, out var window) || !ReferenceEquals(window, owner))
        {
            throw new InvalidOperationException("Open the destination Studio project before recording a segment.");
        }

        if (_editorHiddenForRecording is not null || !CanRecordStudioSegment())
        {
            throw new InvalidOperationException("Finish the current capture before recording another segment.");
        }

        // Hiding, not closing, keeps the project, the selection and the undo history. The project
        // stays open, so cleanup leaves its folder alone throughout the take.
        destination.Pause();
        _editorHiddenForRecording = window;
        window.AppWindow.Hide();
        try
        {
            if (segment is { Segment.Capture.Mode: StudioCaptureMode.Camera })
            {
                var takePath = await RecordStudioCameraTake(segment, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!_windows.TryGetValue(destination.ProjectId, out var cameraWindow) || !ReferenceEquals(cameraWindow, window))
                {
                    throw new OperationCanceledException();
                }

                if (takePath is null)
                {
                    return null;
                }

                // A plain video, as one that was imported: it has no screen, so there is no draft to open.
                var identity = await Task.Run(() => StudioMediaFileIdentity.Capture(takePath), cancellationToken);
                return new StudioTimelineImport(takePath, null, identity);
            }

            var draftId = await RecordStudioSegment(segment, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!_windows.TryGetValue(destination.ProjectId, out var current) || !ReferenceEquals(current, window))
            {
                throw new OperationCanceledException();
            }

            if (draftId is null)
            {
                return null;
            }

            var draft = await Task.Run(() => _store.Load(draftId), cancellationToken);
            return new StudioTimelineImport(_store.GetPaths(draft).ScreenPath, draft, IsRecordedTake: true);
        }
        finally
        {
            _editorHiddenForRecording = null;
            if (_windows.TryGetValue(destination.ProjectId, out var current) && ReferenceEquals(current, window))
            {
                window.AppWindow.Show();
                ActivateWindow(window);
            }
        }
    }

    Task<string?> IStudioProjectHost.ChooseCaptionExportFileAsync(Window owner, string folder, string filename, StudioCaptionFormat format) =>
        PickCaptionExportFileAsync(owner, folder, filename, format);

    Task<string?> IStudioProjectHost.ChooseAudioExportFileAsync(Window owner, string folder, string filename, StudioAudioExportFormat format) =>
        PickAudioExportFileAsync(owner, folder, filename, format);

    private static async Task<string?> PickAudioExportFileAsync(Window owner, string folder, string filename, StudioAudioExportFormat format)
    {
        var extension = StudioAudioExportPresets.Extension(format);
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(owner.AppWindow.Id)
        {
            SuggestedFolder = folder,
            SuggestedFileName = filename,
            DefaultFileExtension = extension,
            CommitButtonText = "Export",
        };
        picker.FileTypeChoices.Add(StudioAudioExportPresets.FileTypeLabel(format), [extension]);
        return (await picker.PickSaveFileAsync())?.Path;
    }

    private static async Task<string?> PickCaptionFileAsync(Window owner)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".srt");
        picker.FileTypeFilter.Add(".vtt");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private static async Task<string?> PickCaptionExportFileAsync(Window owner, string folder, string filename, StudioCaptionFormat format)
    {
        var extension = StudioCaptionFiles.GetExtension(format);
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(owner.AppWindow.Id)
        {
            SuggestedFolder = folder,
            SuggestedFileName = filename,
            DefaultFileExtension = extension,
            CommitButtonText = "Export",
        };
        picker.FileTypeChoices.Add(format == StudioCaptionFormat.Vtt ? "WebVTT captions" : "SubRip captions", [extension]);
        return (await picker.PickSaveFileAsync())?.Path;
    }

    private static async Task<string?> PickExportFileAsync(Window owner, string folder, string filename)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(owner.AppWindow.Id)
        {
            SuggestedFolder = folder,
            SuggestedFileName = filename,
            DefaultFileExtension = ".mp4",
            CommitButtonText = "Export",
        };
        picker.FileTypeChoices.Add("MP4 video", [".mp4"]);
        return (await picker.PickSaveFileAsync())?.Path;
    }

    private static async Task<string?> PickPlanTemplateFileAsync(Window owner)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".json");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private static async Task<string?> PickPlanTemplateExportFileAsync(Window owner, string filename)
    {
        // The picker adds the extension it is given; a name that ends with it already keeps it once.
        var name = filename.EndsWith(StudioPlanTemplate.FileExtension, StringComparison.OrdinalIgnoreCase)
            ? filename[..^".json".Length]
            : filename + StudioPlanTemplate.FileExtension[..^".json".Length];
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(owner.AppWindow.Id)
        {
            SuggestedFileName = name,
            DefaultFileExtension = ".json",
            CommitButtonText = "Export",
        };
        picker.FileTypeChoices.Add("Tiny Clips plan template", [".json"]);
        return (await picker.PickSaveFileAsync())?.Path;
    }

    /// <summary>How a file is shown in its folder: an Explorer window with the file selected.</summary>
    public Action<string> RevealFile { get; set; } = RevealInExplorer;

    /// <summary>
    /// How a sentence is said to the user where no window shows it: that a project is being
    /// copied, or that it could not be opened when the editor that asked has closed. The app
    /// replaces this with a notification.
    /// </summary>
    public Action<string> Notify { get; set; } = static message => Debug.WriteLine(message);

    /// <summary>
    /// Opens the editor for a project, or brings the window that already has it open to the front.
    /// There is one window per project.
    /// </summary>
    /// <returns>
    /// The window, or null when none was opened: the app is exiting, or the project is being
    /// deleted.
    /// </returns>
    public Window? Open(string projectId) => OpenEditor(projectId);

    private StudioWindow? OpenEditor(string projectId, StudioTrimmerDraft? draft = null, double initialSourceTime = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectId);
        if (_isExiting || _deletingProjectIds.Contains(projectId))
        {
            return null;
        }

        if (!_windows.TryGetValue(projectId, out var window))
        {
            global::TinyClips.Core.Capture.CaptureFlowTrace.Mark("studio window: creating");
            var viewModel = new StudioViewModel(
                projectId,
                _store,
                _previews,
                _exporter,
                _settings,
                _storage,
                DispatcherQueue.GetForCurrentThread(),
                CanFindPeople(),
                _captionGenerator);
            viewModel.Exported += OnExported;
            viewModel.ScreenRecordingSaved += OnScreenRecordingSaved;
            viewModel.ErrorReported += OnErrorReported;
            viewModel.CaptionNotificationRequested += OnCaptionNotificationRequested;
            viewModel.StateChanged += OnEditorStateChanged;
            viewModel.Templates = PlanTemplates;
            viewModel.StyleCatalog = StyleCatalog;
            viewModel.Microphones = Microphones;
            viewModel.RecordNarration = RecordNarration;
            global::TinyClips.Core.Capture.CaptureFlowTrace.Mark("studio window: view model created");

            // The preview opens on worker threads and only comes back to this thread through a
            // post, so it can open while the window below is built, which takes this thread for
            // a second or more. The window's own call to LoadAsync gets this same task.
            _ = draft is null ? viewModel.LoadAsync() : viewModel.LoadFromTrimmerAsync(draft, initialSourceTime);
            try
            {
                window = new StudioWindow(viewModel, _previewViews, _settings, this, OnWindowClosed);
            }
            catch
            {
                _ = viewModel.CloseAsync(deleteProject: false);
                throw;
            }
            global::TinyClips.Core.Capture.CaptureFlowTrace.Mark("studio window: window constructed");
            _windows[projectId] = window;
            _tracker.MarkOpened(projectId);
        }

        ActivateWindow(window);
        global::TinyClips.Core.Capture.CaptureFlowTrace.Mark("studio window: activated");
        return window;
    }

    /// <summary>Returns the live editor for agent reads and undoable edits, if one is open.</summary>
    internal StudioViewModel? FindOpenViewModel(string projectId) =>
        _windows.TryGetValue(projectId, out var window) ? window.ViewModel : null;

    /// <summary>Only a new, ready draft completes the transfer. Focusing an existing project never does.</summary>
    internal async Task<Window?> ContinueTrimmerAsync(
        StudioTrimmerHandoff handoff, StudioTrimmerDraft? draft,
        Func<string, CancellationToken, Task<StudioTrimmerChoice>> chooseDraft,
        Action<StudioTrimmerDraft> rememberDraft, CancellationToken token)
    {
        if (_store is not StudioProjectStore store)
            throw new InvalidOperationException("This Studio store cannot import a trimmer selection.");
        if (draft is not null && !store.Exists(draft.Project.Id)) draft = null;

        while (draft is null)
        {
            var match = await Task.Run(() => store.FindTrimmerMatch(handoff), token);
            token.ThrowIfCancellationRequested();
            if (_isExiting) return null;
            if (match is not null)
            {
                var choice = await chooseDraft(match.Name, token);
                token.ThrowIfCancellationRequested();
                if (choice == StudioTrimmerChoice.Cancel || _isExiting) return null;
                if (choice == StudioTrimmerChoice.OpenExisting)
                {
                    if (await Task.Run(() => store.FindTrimmerMatch(handoff)?.Id, token) != match.Id) continue;
                    token.ThrowIfCancellationRequested();
                    if (Open(match.Id) is null) throw new IOException("That Studio project is no longer available.");
                    return null;
                }
            }

            var version = AppVersionInfo.GetCurrentVersionText();
            draft = await Task.Run(() => store.TryCreateTrimmerDraft(handoff, version, match?.Id, token), token);
            if (draft is not null) rememberDraft(draft);
        }

        var id = draft.Project.Id;
        using var use = store.AcquireProjectUse(id);
        using var media = await Task.Run(() => store.HoldTrimmerMedia(draft), token);
        token.ThrowIfCancellationRequested();
        if (_windows.TryGetValue(id, out var current))
        {
            ActivateWindow(current);
            return null;
        }

        var editor = OpenEditor(id, draft, handoff.InitialSourceTime)
            ?? throw new IOException("The Studio editor could not open.");
        await editor.ViewModel.LoadAsync();
        if (!editor.HasTrimmerPreview || _isExiting || token.IsCancellationRequested)
        {
            var reason = editor.ViewModel.UnavailableMessage;
            if (!editor.IsClosing && !editor.HasTrimmerPreview) await editor.CloseForExit();
            token.ThrowIfCancellationRequested();
            throw new IOException(string.IsNullOrEmpty(reason) ? "The Studio preview didn't open." : reason);
        }

        editor.ShowTrimmerNotice(handoff);
        ActivateWindow(editor);
        return editor;
    }

    internal async Task OpenLibraryFolderAsync(string projectId)
    {
        var folder = StudioProjectDestination.LibraryFolder(_store, projectId);
        if (!await Windows.System.Launcher.LaunchFolderPathAsync(folder))
            throw new IOException("File Explorer could not open the project folder.");
    }

    internal async Task<bool> TryDeleteLibraryProjectAsync(string projectId)
    {
        if (_cleanup.IsInUse(projectId) || !_deletingProjectIds.Add(projectId)) return false;
        try
        {
            await Task.Run(() =>
            {
                if (!_store.Exists(projectId)) throw new DirectoryNotFoundException("The Studio project no longer exists.");
                _store.Delete(projectId);
            });
            _tracker.NotifyProjectDeleted();
            return true;
        }
        catch (StudioProjectInUseException)
        {
            return false;
        }
        finally
        {
            _deletingProjectIds.Remove(projectId);
        }
    }

    /// <summary>
    /// Opens a project that was saved as a folder, from its <c>.tinyclips</c> file or from the
    /// folder that holds one: the project is copied into the store as a new draft, and the
    /// editor opens on the copy. What was chosen is only read. Never fails.
    /// </summary>
    /// <remarks>
    /// The copy runs off the UI thread and takes as long as the recordings are large. Nothing
    /// of the app shows meanwhile, as on the Mac, so a copy that is still running after two
    /// seconds is said to be running (<see cref="Notify"/>), and the same file asked for again
    /// in that time is not copied twice.
    /// </remarks>
    public async Task<StudioProjectOpenResult> OpenProjectFileAsync(string path)
    {
        if (_isExiting)
        {
            return new StudioProjectOpenResult(null, null);
        }

        string key;
        try
        {
            key = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            key = path;
        }

        if (!_openingProjectFiles.Add(key))
        {
            return new StudioProjectOpenResult(null, null);
        }

        try
        {
            var copy = Task.Run(() => _store.OpenProjectFolder(path));
            if (await Task.WhenAny(copy, Task.Delay(OpeningNoticeDelay)) != copy)
            {
                Notify(AppText.Format("FolderOpening", Path.GetFileName(Path.TrimEndingDirectorySeparator(key))));
            }

            var project = await copy;

            // An app that is exiting opens nothing more. The copy stays in the store as a draft.
            return new StudioProjectOpenResult(Open(project.Id), null);
        }
        catch (Exception ex)
        {
            return new StudioProjectOpenResult(null, StudioProjectDisplay.OpenFailure(ex));
        }
        finally
        {
            _openingProjectFiles.Remove(key);
        }
    }

    /// <summary>
    /// Opens an existing video in the editor as a flat project (one per video).
    /// The result carries a failure message when nothing opened. Cancellation propagates.
    /// </summary>
    public async Task<StudioProjectOpenResult> OpenVideoAsync(string videoPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_isExiting)
        {
            return new StudioProjectOpenResult(null, null);
        }

        try
        {
            var projectId = await Task.Run(() => _store.FindProjectIdByExportPath(videoPath), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_isExiting)
            {
                return new StudioProjectOpenResult(null, null);
            }
            if (projectId is not null)
            {
                return new StudioProjectOpenResult(Open(projectId), null);
            }
            var info = await StudioVideoProbe.ReadAsync(videoPath);
            cancellationToken.ThrowIfCancellationRequested();
            if (_isExiting)
            {
                return new StudioProjectOpenResult(null, null);
            }
            var project = _store.GetOrCreateFlatProject(videoPath, info, AppVersionInfo.GetCurrentVersionText());
            cancellationToken.ThrowIfCancellationRequested();
            return new StudioProjectOpenResult(Open(project.Id), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Debug.WriteLine($"StudioWindowService: opening a video failed: {ex}");
            return new StudioProjectOpenResult(null, $"This video could not be opened in Studio: {ex.Message}");
        }
    }

    Task<string?> IStudioProjectHost.ChooseProjectFileAsync(Window owner) => ChooseProjectFile(owner);

    Task<string?> IStudioProjectHost.ChooseSaveFolderAsync(Window owner) => ChooseSaveFolder(owner);

    void IStudioProjectHost.Reveal(string path) => RevealFile(path);

    void IStudioProjectHost.Tell(string message) => Notify(message);

    private static async Task<string?> PickProjectFileAsync(Window owner)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(StudioProjectFolder.ProjectFileExtension);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private static async Task<string?> PickFolderAsync(Window owner)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private static void RevealInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio could not show {path} in Explorer: {ex.Message}");
        }
    }

    // An editor has read its project, which made that project the one opened last. The lists
    // that were read when its window opened, a moment before, still have it where it was.
    private void OnEditorStateChanged(object? sender, EventArgs e)
    {
        if (sender is StudioViewModel { IsLoading: false } viewModel)
        {
            _tracker.MarkRead(viewModel.ProjectId);
        }
    }

    private void OnOpenProjectsChanged(object? sender, EventArgs e)
    {
        foreach (var window in _windows.Values)
        {
            _ = window.ViewModel.RefreshRecentProjectsAsync();
        }
    }

    /// <summary>
    /// Closes every editor without asking anything, for when the app is exiting. Edits are saved
    /// and running exports are stopped before this returns to its caller for the first time; the
    /// task then waits a short while for the windows to let go of their files.
    /// </summary>
    public async Task CloseAllForExitAsync()
    {
        _isExiting = true;
        foreach (var window in _windows.Values.ToArray())
        {
            _ = window.CloseForExit();
        }

        var teardowns = _teardowns.Where(static task => !task.IsCompleted).ToArray();
        if (teardowns.Length > 0)
        {
            await Task.WhenAny(Task.WhenAll(teardowns), Task.Delay(ExitWait));
        }
    }

    private void OnExported(object? sender, StudioExportedEventArgs e) => Exported?.Invoke(this, e);

    private void OnScreenRecordingSaved(object? sender, StudioExportedEventArgs e) => ScreenRecordingSaved?.Invoke(this, e);

    private void OnCaptionNotificationRequested(object? sender, StudioProjectNotificationEventArgs e) =>
        CaptionNotificationRequested?.Invoke(this, e);

    private void OnErrorReported(object? sender, StudioEditorErrorEventArgs e)
    {
        // A window that is still open shows the message itself. One that is closing does not:
        // it saves its edits as its last act, while it is still in the list here, and a save
        // that fails then would otherwise be told to nobody. Neither does one that has closed,
        // and is in the list no more: a project that could not be deleted, or a screen
        // recording whose copy failed after its window had gone.
        if (sender is StudioViewModel viewModel
            && _windows.TryGetValue(viewModel.ProjectId, out var window)
            && ReferenceEquals(window.ViewModel, viewModel)
            && !window.IsClosing)
        {
            return;
        }

        ErrorReported?.Invoke(this, e);
    }

    private void OnWindowClosed(StudioWindow window, Task teardown)
    {
        var projectId = window.ViewModel.ProjectId;
        if (_windows.TryGetValue(projectId, out var current) && ReferenceEquals(current, window))
        {
            _windows.Remove(projectId);
        }

        if (window.IsDeletingProject)
        {
            // Opening it again would bring back a project that is on its way out.
            _deletingProjectIds.Add(projectId);
        }

        _teardowns.RemoveAll(static task => task.IsCompleted);
        _teardowns.Add(teardown);
        _ = FinishClosingAsync(window, teardown);
    }

    /// <summary>
    /// Waits until the closed window has let go of the project's files, and only then says that
    /// the project is no longer open. Cleanup skips open projects, so it cannot take a folder away
    /// from under an editor that is still closing.
    /// </summary>
    private async Task FinishClosingAsync(StudioWindow window, Task teardown)
    {
        var projectId = window.ViewModel.ProjectId;
        try
        {
            await teardown;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio window for {projectId} did not close cleanly: {ex}");
        }

        // Only now, when the editor has closed and has nothing more to report. Until then it
        // can have: a project that could not be deleted, and a screen recording that was still
        // being saved when its window closed, which is then saved or could not be.
        window.ViewModel.Exported -= OnExported;
        window.ViewModel.ScreenRecordingSaved -= OnScreenRecordingSaved;
        window.ViewModel.ErrorReported -= OnErrorReported;
        window.ViewModel.CaptionNotificationRequested -= OnCaptionNotificationRequested;
        window.ViewModel.StateChanged -= OnEditorStateChanged;
        _deletingProjectIds.Remove(projectId);

        // Unless it was opened again in the meantime.
        if (!_windows.ContainsKey(projectId))
        {
            _tracker.MarkClosed(projectId);
        }

        EditorClosed?.Invoke(this, EventArgs.Empty);

        if (!_isExiting)
        {
            // Runs on a background thread and never throws.
            _ = _cleanup.RunAsync();
        }
    }
}
