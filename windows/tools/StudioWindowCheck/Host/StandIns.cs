using Microsoft.UI.Windowing;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;

// The stand-ins for what the tool leaves out of the app. Each is listed in README.md.
namespace TinyClips.App
{
    // The region overlay must not write the real app's capture-flow log in Debug builds.
    internal static class CaptureFlowTrace
    {
        public static void Mark(string label) => TinyClips.Tools.StudioWindowCheck.Host.Timeline.Mark(label);
    }

    internal sealed class App : Microsoft.UI.Xaml.Application
    {
        public static IServiceProvider Services { get; set; } = null!;

        public void ShowStudioProjectInLibrary(string projectId, string name) =>
            throw new NotSupportedException("StudioWindowCheck does not test app-shell navigation.");
        public Microsoft.UI.Xaml.Window? OpenStudioWindow(string projectId) => throw new NotSupportedException("No app-shell navigation.");
        public void OpenRecentCaptureFromLibrary(RecentCapture capture) => throw new NotSupportedException("No app-shell navigation.");
        public Task OpenVideoInStudioAsync(string path) => throw new NotSupportedException("No app-shell navigation.");
        public Task PinScreenshotAsync(string path) => throw new NotSupportedException("StudioWindowCheck does not open pins.");
        public Task<bool> PinScreenshotAsync(Windows.Graphics.Imaging.SoftwareBitmap bitmap, string title,
            Func<bool>? canPublish = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("StudioWindowCheck does not open pins.");
        public void OpenSettingsWindow(Settings.SettingsSectionKind section, bool focusStyles = false, Guid? styleId = null, bool studioStyles = false) => throw new NotSupportedException("No app-shell navigation.");

        public static void ShowMessageNotification(string message) => throw new InvalidOperationException(message);
        public static void ShowImageLoadFailureNotification(string name) => throw new InvalidOperationException($"Image load failed: {name}");
        public static void ShowSaveNotification(string path) => throw new NotSupportedException("No save notifications in this tool.");
        public static void ShowSaveFailureNotification(string name) => throw new NotSupportedException($"No save notifications in this tool: {name}");
        public static void ShowClipboardFailureNotification(string name) => throw new InvalidOperationException($"Clipboard requested: {name}");

        // Studio's frame and GIF handoffs open the app's other editors, which this tool leaves out.
        internal static bool OpenGifSelection(GifEditorSource source,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out GifTrimmerWindow? editor) =>
            throw new NotSupportedException("StudioWindowCheck does not open the GIF editor.");
        internal Task<bool> AnnotateFrameAsync(ScreenshotTemporaryFileLease image, string frameName,
            Action<ScreenshotEditorWindow> opened) =>
            throw new NotSupportedException("StudioWindowCheck does not hand frames to the screenshot editor.");
    }

    internal static class ClipboardService
    {
        private static readonly ClipboardPublisher Publisher = new(
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush, GetClipboardSequenceNumber,
            report: message => TinyClips.Tools.StudioWindowCheck.Host.Timeline.Mark(message));

        internal static long BeginCopy() => Publisher.BeginCopy();

        internal static async Task SetContentAsync(
            Windows.ApplicationModel.DataTransfer.DataPackage package, long request,
            CancellationToken cancellationToken = default, Action? ensureCurrent = null)
        {
            if (!package.GetView().Contains(StudioAnnotationClipboard.Format)) throw NotHere();
            using var identity = await ClipboardPublicationIdentity.AttachAsync(package);
            await Publisher.PublishAsync(request,
                () => Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package),
                identity.IsCurrentAsync, cancellationToken, ensureCurrent);
        }

        public static Task CopySavedClipAsync(string path, CaptureType type) => throw NotHere();
        public static Task CopyFilesAsync(IReadOnlyList<string> paths) => throw NotHere();
        public static Task CopyTextAsync(string text) => throw NotHere();
        internal static Task CopyTextAsync(string text, Action? ensureCurrent) => throw NotHere();
        public static Task<Windows.Storage.Streams.InMemoryRandomAccessStream> EncodeBitmapAsync(
            Windows.Graphics.Imaging.SoftwareBitmap bitmap, CancellationToken cancellationToken = default) => throw NotHere();
        public static Task SetBitmapContentAsync(
            Windows.Storage.Streams.IRandomAccessStream stream, CancellationToken cancellationToken = default,
            Action? ensureCurrent = null, long? request = null) => throw NotHere();
        private static NotSupportedException NotHere() => new("StudioWindowCheck must not touch the clipboard.");

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();
    }

    // The tool reads its own Studio window through WGC, so it must remain capturable.
    internal static class WindowCaptureVisibility
    {
        public static void Register(Microsoft.UI.Xaml.Window window, bool alwaysExcluded = false)
        {
            if (alwaysExcluded) throw new NotSupportedException("The tool does not open capture helpers.");
        }
    }

    internal static class OverlayWindowHelpers
    {
        public static bool ExcludeFromCapture(nint hwnd) =>
            throw new NotSupportedException("The tool uses synthetic backdrops, not live capture helpers.");
    }

    internal sealed class CaptureVisibilityException(int error, bool excluded)
        : System.ComponentModel.Win32Exception(error, $"Capture exclusion: {excluded}");

    internal sealed record WindowPickerCandidate(nint Hwnd, WindowPickerTarget Target);

    internal static class WindowEnumerator
    {
        public static IReadOnlyList<WindowPickerCandidate> GetWindows() =>
            throw new NotSupportedException("StudioWindowCheck does not enumerate desktop windows.");
    }

    /// <summary>
    /// Stands in for the app's <c>Infrastructure\WindowIcon.cs</c>, which WindowChromeController
    /// calls when a window is first activated. The app's class writes to the app's crash log when
    /// the icon cannot be set, and this tool must never write there. Its windows are kept out of
    /// the taskbar, so they need no icon.
    /// </summary>
    internal static class WindowIcon
    {
        public static void Apply(AppWindow appWindow)
        {
        }
    }
}

namespace TinyClips.App.Services.ClipsLibrary
{
    internal static class ShareService
    {
        public static void PopulateDragPackage(Windows.ApplicationModel.DataTransfer.DataPackage data, IReadOnlyList<string> paths) =>
            throw new NotSupportedException("StudioWindowCheck does not drag files.");
        public static void Share(nint hwnd, IReadOnlyList<string> paths, string title) =>
            throw new NotSupportedException("StudioWindowCheck does not share files.");
    }
}

namespace TinyClips.App.Services.Files
{
    // Nothing the tool makes goes to the user's Recycle Bin.
    internal sealed class WindowRecycleBin(Func<nint> owner) : IRecycleBin
    {
        public bool TryMove(string path) =>
            throw new NotSupportedException($"StudioWindowCheck does not recycle files ({owner()}).");
    }
}

namespace TinyClips.App
{
    /// <summary>Stands in for the GIF editor, which Studio's Make GIF opens and waits for.</summary>
    internal sealed class GifTrimmerWindow : Microsoft.UI.Xaml.Window
    {
        private GifTrimmerWindow() => throw new NotSupportedException("StudioWindowCheck does not open the GIF editor.");

        internal bool IsClosed => true;
        internal Task InputReleased => Task.CompletedTask;
    }
}

namespace TinyClips.Tools.StudioWindowCheck.Host
{
    /// <summary>Settings that live as long as the object does. Nothing is read from or written to the machine.</summary>
    internal sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new();

        public AppTheme Theme { get; set; }

        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue)
        {
            lock (_gate)
            {
                return _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;
            }
        }

        public void Set<T>(string key, T value)
        {
            lock (_gate)
            {
                _values[key] = value is null ? string.Empty : value;
            }
        }
    }

    /// <summary>
    /// Stands in for the app's ClipStorageService: every exported video goes into one folder under
    /// the tool's temp folder, never into the Videos folder.
    /// </summary>
    internal sealed class TempClipStorage(string directory) : IClipStorageService
    {
        private readonly object _gate = new();
        private readonly List<string> _given = [];
        private int _serial;
        private string? _nextPath;
        private byte[]? _takeNext;
        private byte[]? _takeEvery;
        private Action? _whenAsked;

        public string Directory { get; } = directory;

        /// <summary>Makes the next export write to this path instead, once: for an export that has to fail.</summary>
        public void SendNextTo(string path) => Volatile.Write(ref _nextPath, path);

        /// <summary>Every path that was given out for a video, in the order they were asked for.</summary>
        public string[] Given()
        {
            lock (_gate)
            {
                return [.. _given];
            }
        }

        /// <summary>
        /// Makes the next name that is given out a taken one, once: a file with these bytes is
        /// written under it before the name is handed back, as when something else was saved
        /// under it while the file that asked for the name was still being made. Null to take none.
        /// </summary>
        public void TakeNextName(byte[]? content) => Volatile.Write(ref _takeNext, content);

        /// <summary>
        /// Makes every name that is given out from now on a taken one, as
        /// <see cref="TakeNextName"/> does once: for a file that finds no free name, however
        /// often it asks. Null to take none.
        /// </summary>
        public void TakeEveryName(byte[]? content) => Volatile.Write(ref _takeEvery, content);

        /// <summary>
        /// Something to do, once, in the middle of the next request for a name: on the thread
        /// that asks, before the name is handed back. Null to do nothing.
        /// </summary>
        public void WhenNextAsked(Action? act) => Volatile.Write(ref _whenAsked, act);

        public string FileExtensionFor(CaptureType type) => type switch
        {
            CaptureType.Video => "mp4",
            CaptureType.Gif => "gif",
            _ => "png",
        };

        public string OutputDirectory(CaptureType type) => Directory;

        public string GenerateFilePath(CaptureType type, string? fileExtension = null, string? stemSuffix = null)
        {
            if (Interlocked.Exchange(ref _nextPath, null) is { } elsewhere)
            {
                return elsewhere;
            }

            System.IO.Directory.CreateDirectory(Directory);
            var extension = string.IsNullOrWhiteSpace(fileExtension) ? FileExtensionFor(type) : fileExtension.Trim('.');
            var serial = Interlocked.Increment(ref _serial);
            var path = Path.Combine(Directory, $"StudioWindowCheck export {serial}{(string.IsNullOrWhiteSpace(stemSuffix) ? string.Empty : " " + stemSuffix.Trim())}.{extension}");
            lock (_gate)
            {
                _given.Add(path);
            }

            if ((Interlocked.Exchange(ref _takeNext, null) ?? Volatile.Read(ref _takeEvery)) is { } content)
            {
                File.WriteAllBytes(path, content);
            }

            Interlocked.Exchange(ref _whenAsked, null)?.Invoke();
            return path;
        }
    }

    /// <summary>Stands in for the recorder, which the cleanup service asks whether a Studio recording is running. None ever is.</summary>
    internal sealed class NoRecorder : IVideoRecordingService
    {
#pragma warning disable CS0067 // Nothing is ever recorded, so nothing is ever raised.
        public event EventHandler<string?>? RecordingCompleted;

        public event EventHandler<VideoRecordingFailure>? RecordingFailed;

        public event EventHandler<string>? StudioRecordingCompleted;

        public event EventHandler<string>? WebcamCaptureFailed;
#pragma warning restore CS0067

        public bool IsRecording => false;

        public string? ActiveStudioProjectId => null;

        public bool IsPaused => false;

        public TimeSpan? PlayableRecordingTime => null;
        public RecordingMomentMarkResult MarkRecordingMoment() =>
            new(RecordingMomentMarkStatus.NotRecording, null);

        public void IgnoreClicksOnWindow(nint hwnd)
        {
        }

        public bool CanMuteSystemAudio => false;

        public bool CanMuteMicrophone => false;

        public bool IsMicrophoneCapturing => false;

        public bool IsSystemAudioMuted => false;

        public bool IsMicrophoneMuted => false;

        public RecordingPerformanceReport? LastPerformanceReport => null;

        public Task StartAsync(CaptureTarget? target = null, PixelRect? region = null, double? timeLimitMinutesOverride = null, CancellationToken cancellationToken = default) => throw NotHere();

        public Task StartAsync(CaptureTarget? target, PixelRect? region, double? timeLimitMinutesOverride, VideoRecordingOptions options, CancellationToken cancellationToken = default) => throw NotHere();

        public Task PrepareAsync(CaptureTarget? target = null, PixelRect? region = null, CancellationToken cancellationToken = default) => throw NotHere();

        public Task PrepareAsync(CaptureTarget? target, PixelRect? region, VideoRecordingOptions options, CancellationToken cancellationToken = default) => throw NotHere();

        public Task DiscardPreparedAsync() => Task.CompletedTask;

        public Task<string?> StopAsync() => Task.FromResult<string?>(null);

        public Task PauseAsync() => Task.CompletedTask;

        public Task ResumeAsync() => Task.CompletedTask;

        public void SetWebcamCorner(WebcamCornerPosition corner)
        {
        }

        public void SetSystemAudioMuted(bool muted)
        {
        }

        public void SetMicrophoneMuted(bool muted)
        {
        }

        public Task CancelAsync() => Task.CompletedTask;

        private static NotSupportedException NotHere() => new("StudioWindowCheck records nothing.");
    }

    /// <summary>
    /// The real project store on the tool's temp folder, with six additions: it can hold a save
    /// of a project as a folder before anything of it is copied, for as long as a check wants
    /// to look at the editor meanwhile; it refuses a root
    /// outside the temp folder, it counts how often a delete was tried and how often it failed, it
    /// never lets a cleanup throw, it can be told to refuse to write, as a disk that is full
    /// or a folder that may not be written does, and it can be told to say, once, that a
    /// project's screen recording is somewhere else: where it is read as slowly as a check
    /// wants (<see cref="SlowRecording"/>). The app's cleanup service writes a cleanup that
    /// threw to the app's crash log, and this tool must never write there.
    /// </summary>
    internal sealed class GuardedStore : IStudioProjectStore, IStudioTimelineMediaStore
    {
        private readonly StudioProjectStore _inner;
        private readonly object _gate = new();
        private readonly List<string> _cleanupFailures = [];
        private readonly List<string> _cleanedUp = [];
        private int _deletes;
        private int _failedDeletes;
        private int _cleanups;
        private int _refusedKeeps;
        private int _refusedSaves;
        private string? _refuseNextKeep;
        private (string ProjectId, string Message)? _refuseSaves;
        private (string ProjectId, string Path)? _recordingElsewhere;
        private ManualResetEventSlim? _projectSaveGate;
        private int _projectSavesBegun;

        public GuardedStore(string rootDirectory)
        {
            var root = Path.GetFullPath(rootDirectory);
            var temp = Path.GetFullPath(Path.GetTempPath());
            if (!root.StartsWith(temp, StringComparison.OrdinalIgnoreCase) || root.Length <= temp.Length)
            {
                throw new InvalidOperationException($"The project store has to be inside {temp}, and {root} is not.");
            }

            _inner = new StudioProjectStore(root);
        }

        public int Deletes => Volatile.Read(ref _deletes);

        public int FailedDeletes => Volatile.Read(ref _failedDeletes);

        /// <summary>How often the cleanup that follows a closed window has run.</summary>
        public int Cleanups => Volatile.Read(ref _cleanups);

        public string RootDirectory => _inner.RootDirectory;

        /// <summary>How often a request to keep a project, or to let go of it, was refused because a check asked for that.</summary>
        public int RefusedKeeps => Volatile.Read(ref _refusedKeeps);

        /// <summary>How often a save was refused because a check asked for that.</summary>
        public int RefusedSaves => Volatile.Read(ref _refusedSaves);

        /// <summary>Refuses the next request to keep a project or to let go of it, once, with this to say for itself. Null to refuse none.</summary>
        public void RefuseNextKeep(string? message) => Volatile.Write(ref _refuseNextKeep, message);

        /// <summary>Refuses every save of one project from now on, with this to say for itself. Null to save again.</summary>
        public void RefuseSaves(string? projectId, string message = "")
        {
            lock (_gate)
            {
                _refuseSaves = projectId is null ? null : (projectId, message);
            }
        }

        /// <summary>
        /// Says, once, that the screen recording of one project is somewhere else: the next time
        /// it is looked for, this path is handed out in its place. Null to say nothing.
        /// </summary>
        public void SendNextRecordingFrom(string? projectId, string path = "")
        {
            lock (_gate)
            {
                _recordingElsewhere = projectId is null ? null : (projectId, path);
            }
        }

        /// <summary>The ids of the projects a cleanup deleted, and what a cleanup threw. Both should stay empty.</summary>
        public (string[] Deleted, string[] Failures) CleanupOutcome()
        {
            lock (_gate)
            {
                return ([.. _cleanedUp], [.. _cleanupFailures]);
            }
        }

        public StudioProjectPaths BeginRecording() => _inner.BeginRecording();

        public StudioProject CompleteRecording(string projectId, StudioProjectCreationRequest request) => _inner.CompleteRecording(projectId, request);

        public StudioProjectPaths GetPaths(string projectId) => _inner.GetPaths(projectId);

        public StudioProjectPaths GetPaths(StudioProject project) => _inner.GetPaths(project);

        public bool Exists(string projectId) => _inner.Exists(projectId);

        public StudioProject Load(string projectId) => _inner.Load(projectId);

        public Task<StudioPreparedTimelineEdit> StageTimelineAsync(StudioProject destination,
            IReadOnlyList<StudioTimelineImport> imports, CancellationToken cancellationToken = default)
        {
            var root = RootDirectory + Path.DirectorySeparatorChar;
            if (imports.Any(item => !Path.GetFullPath(item.VideoPath).StartsWith(root, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Import only test clips from the tool's temporary folder.");
            }

            return _inner.StageTimelineAsync(destination, imports, cancellationToken);
        }

        public StudioProject CommitMediaRemoval(StudioProject expected, StudioProject proposal) =>
            _inner.CommitMediaRemoval(expected, proposal);

        public StudioProject Save(StudioProject project, StudioEditableState? replacing = null)
        {
            (string ProjectId, string Message)? refuse;
            lock (_gate)
            {
                refuse = _refuseSaves;
            }

            if (refuse is { } refused && refused.ProjectId == project.Id)
            {
                Interlocked.Increment(ref _refusedSaves);
                throw new IOException(refused.Message);
            }

            return _inner.Save(project, replacing);
        }

        public IDisposable AcquireProjectUse(string projectId) => _inner.AcquireProjectUse(projectId);

        public void Delete(string projectId)
        {
            Interlocked.Increment(ref _deletes);
            try
            {
                _inner.Delete(projectId);
            }
            catch
            {
                Interlocked.Increment(ref _failedDeletes);
                throw;
            }
        }

        public StudioProject MarkOpened(string projectId) => _inner.MarkOpened(projectId);

        public StudioProject SetKeepSources(string projectId, bool keepSources)
        {
            if (Interlocked.Exchange(ref _refuseNextKeep, null) is { } message)
            {
                Interlocked.Increment(ref _refusedKeeps);
                throw new IOException(message);
            }

            return _inner.SetKeepSources(projectId, keepSources);
        }

        public IReadOnlyList<StudioProjectSummary> ListSummaries() => _inner.ListSummaries();

        public IReadOnlyList<StudioUnreadableProject> ListUnreadableProjects() => _inner.ListUnreadableProjects();
        public StudioProjectListing ListLibraryProjects() => _inner.ListLibraryProjects();

        public string? FindScreenRecording(string projectId)
        {
            lock (_gate)
            {
                if (_recordingElsewhere is { } elsewhere && elsewhere.ProjectId == projectId)
                {
                    _recordingElsewhere = null;
                    return elsewhere.Path;
                }
            }

            return _inner.FindScreenRecording(projectId);
        }

        public StudioStorageSummary GetStorageSummary() => _inner.GetStorageSummary();

        public StudioProject RecordExport(string projectId, string exportedPath) => _inner.RecordExport(projectId, exportedPath);

        public string? FindProjectIdByExportPath(string exportedPath) => _inner.FindProjectIdByExportPath(exportedPath);

        public bool UpdateExportPath(string oldPath, string newPath) => _inner.UpdateExportPath(oldPath, newPath);

        public bool RemoveExportPath(string exportedPath) => _inner.RemoveExportPath(exportedPath);

        public StudioProject GetOrCreateFlatProject(string videoPath, StudioRecordingSourceInfo video, string appVersion) => _inner.GetOrCreateFlatProject(videoPath, video, appVersion);

        public StudioProject CreatePlannedProject(string name, StudioPlanTemplate? template, string appVersion) => _inner.CreatePlannedProject(name, template, appVersion);

        public StudioEvents LoadEvents(string projectId) => _inner.LoadEvents(projectId);

        public void SaveEvents(string projectId, StudioEvents events) => _inner.SaveEvents(projectId, events);

        public StudioCleanupResult Cleanup(
            StudioCleanupOptions? options = null,
            IReadOnlyCollection<string>? inUseProjectIds = null,
            Func<string, bool>? isInUse = null)
        {
            try
            {
                var result = _inner.Cleanup(options, inUseProjectIds, isInUse);
                lock (_gate)
                {
                    _cleanedUp.AddRange(result.ProjectIdsDeleted);
                }

                return result;
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _cleanupFailures.Add(ex.ToString());
                }

                return new StudioCleanupResult(0, []);
            }
            finally
            {
                Interlocked.Increment(ref _cleanups);
            }
        }

        /// <summary>How often a save of a project as a folder was begun.</summary>
        public int ProjectSavesBegun => Volatile.Read(ref _projectSavesBegun);

        /// <summary>
        /// Holds every save of a project as a folder, from now on, before anything of it is
        /// copied, until the gate is set: the editor is then saving for as long as a check
        /// looks at it. Null to hold none. A save is held for a minute at most.
        /// </summary>
        public void HoldProjectSaves(ManualResetEventSlim? gate) => Volatile.Write(ref _projectSaveGate, gate);

        public void SaveProjectFolder(
            string projectId,
            string folder,
            bool replaceSavedProject = false,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _projectSavesBegun);
            Volatile.Read(ref _projectSaveGate)?.Wait(TimeSpan.FromSeconds(60));
            _inner.SaveProjectFolder(projectId, folder, replaceSavedProject, progress, cancellationToken);
        }

        public StudioProject OpenProjectFolder(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
            _inner.OpenProjectFolder(path, progress, cancellationToken);
    }
}
