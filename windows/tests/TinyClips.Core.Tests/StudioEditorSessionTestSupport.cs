using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Core.Studio.Preview;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

/// <summary>
/// What every <see cref="StudioEditorSession"/> test needs: a real project store on a temporary
/// folder, a preview and an exporter the test controls, a clock it advances by hand, and a queue
/// standing in for the UI thread. Nothing here sleeps.
/// </summary>
public abstract class StudioEditorSessionTestBase : IDisposable
{
    protected const int Precision = 9;
    protected const double Frame = 1.0 / 30;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TinyClipsTests", Guid.NewGuid().ToString("N"));

    // What the session posted. A test runs it on its own thread. The session mostly posts from
    // there too, but not always: what it posts when a file it was copying is finished comes
    // from the thread the copy ended on, so the list is guarded.
    private readonly List<Action> _posted = [];
    private readonly object _postedGate = new();
    private TaskCompletionSource? _somethingPosted;

    protected StudioEditorSessionTestBase()
    {
        Time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 3, 12, 0, 0, TimeSpan.Zero));
        Projects = new StudioProjectStore(Path.Combine(_directory, "Projects"), Time, _ => new StudioRecordingSourceInfo(1280, 720, 6, 30));
        Store = new RecordingStore(Projects, Log);
        Previews = new FakePreviewFactory(Log);
        Exporter = new FakeExporter(Log);
        Settings = new CaptureSettings(new TestSettingsService());
    }

    internal ManualTimeProvider Time { get; }

    /// <summary>The store itself, for what "another part of the app" does to a project.</summary>
    protected StudioProjectStore Projects { get; }

    /// <summary>The same store as the session sees it, with every call written to <see cref="Log"/>.</summary>
    private protected RecordingStore Store { get; }

    private protected FakePreviewFactory Previews { get; }

    private protected FakeExporter Exporter { get; }

    protected CaptureSettings Settings { get; }

    /// <summary>Store, preview and exporter calls in the order they happened.</summary>
    protected List<string> Log { get; } = [];

    protected List<string> Errors { get; } = [];

    /// <summary>What the session was doing for each entry of <see cref="Errors"/>.</summary>
    protected List<StudioEditorErrorKind> ErrorKinds { get; } = [];

    protected List<string> ExportedPaths { get; } = [];

    protected List<StudioEditorChanges> Changes { get; } = [];

    /// <summary>Actions the session has posted to its thread and that have not run yet.</summary>
    protected int PostedCount
    {
        get
        {
            lock (_postedGate)
            {
                return _posted.Count;
            }
        }
    }

    private protected FakePreview Preview => Previews.Opened[^1];

    protected string ExportPath => Path.Combine(_directory, "Videos", "TinyClips 2026-10-03 at 12.00.00.mp4");

    /// <summary>Creates a legacy v1 recording with placeholder media for source-local editor tests.</summary>
    protected string CreateProject(
        bool camera = false,
        double duration = 10,
        double frameRate = 30,
        double cameraStartOffset = 0,
        bool writeScreenFile = true,
        string name = "Recording")
    {
        var paths = Projects.BeginRecording();
        var request = new StudioProjectCreationRequest(
            name,
            new StudioRecordingSourceInfo(1920, 1080, duration, frameRate),
            camera ? new StudioCameraSourceInfo(1280, 720, duration, cameraStartOffset) : null,
            StudioAnchor.BottomRight,
            new StudioClickOverlay(),
            false,
            "1.9.0");
        Projects.Save(StudioProjectStore.BuildDefaultProjectForRecording(paths.ProjectId, request, Time.GetUtcNow()));
        if (writeScreenFile)
        {
            File.WriteAllBytes(paths.ScreenPath, [1, 2, 3]);
        }

        if (camera)
        {
            File.WriteAllBytes(paths.CameraPath!, [4, 5, 6]);
        }

        return paths.ProjectId;
    }

    /// <summary>What a session a test creates generates captions with. Without it, it cannot.</summary>
    protected TinyClips.Core.Studio.Transcription.IStudioCaptionGenerator? CaptionGenerator { get; set; }

    /// <summary>A video outside the store, as one a person picks or drops. The fake probe reads every one as six seconds.</summary>
    protected string CreateVideoFile(string name)
    {
        var folder = Path.Combine(_directory, "Incoming");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".mp4");
        File.WriteAllText(path, name);
        return path;
    }

    protected StudioEditorSession CreateSession(string projectId)
    {
        var session = new StudioEditorSession(projectId, Store, Previews, Exporter, Settings, Post, Time, CaptionGenerator);
        session.Changed += (_, e) => Changes.Add(e.Changes);
        session.ErrorReported += (_, e) =>
        {
            Errors.Add(e.Message);
            ErrorKinds.Add(e.Kind);
        };
        session.Exported += (_, e) => ExportedPaths.Add(e.Path);
        return session;
    }

    /// <summary>Opens a project and runs everything the session posted, so it is ready or unavailable.</summary>
    protected async Task<StudioEditorSession> OpenAsync(string projectId)
    {
        var session = CreateSession(projectId);
        await FinishAsync(session.LoadAsync());
        return session;
    }

    /// <summary>Runs what the session posted to its thread, including anything those actions post.</summary>
    protected void Pump()
    {
        while (true)
        {
            Action action;
            lock (_postedGate)
            {
                if (_posted.Count == 0)
                {
                    return;
                }

                action = _posted[0];
                _posted.RemoveAt(0);
            }

            action();
        }
    }

    /// <summary>
    /// Waits until the session has posted something, and runs it. For what the session posts
    /// from another thread, which a test cannot pump for before it is there: the end of a file
    /// copy. Nothing is waited for when something is posted already. A hang becomes a failure.
    /// </summary>
    protected async Task PumpWhenPostedAsync()
    {
        await WhenPosted().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Pump();
    }

    private Task WhenPosted()
    {
        lock (_postedGate)
        {
            return _posted.Count > 0
                ? Task.CompletedTask
                : (_somethingPosted ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }

    /// <summary>Pumps until the operation completes, even if its final continuation posts nothing.</summary>
    protected async Task PumpUntilCompletedAsync(Task task)
    {
        Pump();
        while (!task.IsCompleted)
        {
            await Task.WhenAny(task, WhenPosted()).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Pump();
        }

        await task;
    }

    private void Post(Action action)
    {
        TaskCompletionSource? waiting;
        lock (_postedGate)
        {
            _posted.Add(action);
            waiting = _somethingPosted;
            _somethingPosted = null;
        }

        waiting?.TrySetResult();
    }

    /// <summary>Pumps, then waits for a task that should now be finished. A hang becomes a failure.</summary>
    protected async Task FinishAsync(Task task)
    {
        Pump();
        await task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    protected async Task<T> FinishAsync<T>(Task<T> task)
    {
        Pump();
        return await task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    /// <summary>Advances the clock, which fires due timers, then runs what they posted.</summary>
    protected void Advance(double milliseconds)
    {
        Time.Advance(TimeSpan.FromMilliseconds(milliseconds));
        Pump();
    }

    protected int LogCount(string entry) => Log.Count(item => item == entry);

    protected void AssertLoggedInOrder(params string[] entries)
    {
        var position = -1;
        foreach (var entry in entries)
        {
            var next = Log.FindIndex(position + 1, item => item == entry);
            Assert.True(next >= 0, $"'{entry}' was not logged after position {position}. Log: {string.Join(", ", Log)}");
            position = next;
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        GC.SuppressFinalize(this);
    }

    private sealed class TestSettingsService : ISettingsService
    {
        private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);

        public AppTheme Theme { get; set; }

        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typedValue ? typedValue : defaultValue;

        public void Set<T>(string key, T value) => _values[key] = value is null ? string.Empty : value;
    }
}

/// <summary>A preview that records what it is told and raises events only when a test says so.</summary>
internal sealed class FakePreview(List<string> log) : IStudioPreview, IStudioInitialSeek, IStudioSourceSeek, IStudioTimelineAudioSettings
{
    public event EventHandler? PositionChanged;

    public event EventHandler? IsPlayingChanged;

    public event EventHandler<StudioPreviewFailedEventArgs>? Failed;

    public double Position { get; set; }

    public bool IsPlaying { get; set; }

    /// <summary>Play, Pause, Seek, SeekSource, Rate and UpdateProject, in order.</summary>
    public List<string> Calls { get; } = [];

    public List<double> Seeks { get; } = [];

    /// <summary>Whether it can show a clip's picture at a time of its recording, as a timeline preview can. One that cannot is left to the project's clock.</summary>
    public bool ShowsSources { get; set; }

    public List<(string ClipId, double SourceTime)> SourceSeeks { get; } = [];

    bool IStudioSourceSeek.SeekSource(string clipId, double sourceTime)
    {
        if (!ShowsSources)
        {
            return false;
        }

        SourceSeeks.Add((clipId, sourceTime));
        Calls.Add("SeekSource");
        return true;
    }

    public TaskCompletionSource InitialFrame { get; } = new();

    public Task SeekAndConfirmAsync(double sourceTime, CancellationToken cancellationToken)
    {
        Seek(sourceTime);
        return InitialFrame.Task.WaitAsync(cancellationToken);
    }

    /// <summary>Every rate the preview was told to play at, in order.</summary>
    public List<double> Rates { get; } = [];

    public StudioProject? LastProject { get; private set; }

    public List<StudioProject> AudioSettingsUpdates { get; } = [];

    void IStudioTimelineAudioSettings.UpdateAudioSettings(StudioProject project) => AudioSettingsUpdates.Add(project);

    public bool IsDisposed { get; private set; }

    /// <summary>When set, disposing waits for it, as a real preview waits for its decoders.</summary>
    public TaskCompletionSource? DisposeGate { get; set; }

    public bool HasSubscribers => PositionChanged is not null || IsPlayingChanged is not null || Failed is not null;

    public void UpdateProject(StudioProject project)
    {
        LastProject = project;
        Calls.Add("UpdateProject");
    }

    public void Play()
    {
        IsPlaying = true;
        Calls.Add("Play");
    }

    public void Pause()
    {
        IsPlaying = false;
        Calls.Add("Pause");
    }

    public void Seek(double sourceTime)
    {
        // A preview reports a requested position from the moment the call returns.
        Position = sourceTime;
        Seeks.Add(sourceTime);
        Calls.Add("Seek");
    }

    public void SetPlaybackRate(double rate)
    {
        Rates.Add(rate);
        Calls.Add("Rate");
    }

    /// <summary>Every annotation the preview was told to draw without its fades, null for none, in order. Not in <see cref="Calls"/>.</summary>
    public List<StudioUnfadedAnnotation?> Unfaded { get; } = [];

    public void SetUnfadedAnnotation(StudioUnfadedAnnotation? annotation) => Unfaded.Add(annotation);

    public async ValueTask DisposeAsync()
    {
        log.Add("preview.dispose");
        if (DisposeGate is { } gate)
        {
            await gate.Task;
        }

        IsDisposed = true;
        log.Add("preview.disposed");
    }

    // The contract does not promise a sender, so none is passed.
    public void RaisePosition(double position)
    {
        Position = position;
        PositionChanged?.Invoke(null, EventArgs.Empty);
    }

    public void RaiseIsPlaying(bool isPlaying)
    {
        IsPlaying = isPlaying;
        IsPlayingChanged?.Invoke(null, EventArgs.Empty);
    }

    public void RaiseFailed(string message) => Failed?.Invoke(null, new StudioPreviewFailedEventArgs(message));
}

internal sealed record PreviewRequest(StudioProject Project, StudioEvents Events, StudioProjectPaths Paths);

internal sealed class FakePreviewFactory(List<string> log) : IStudioPreviewFactory
{
    public List<PreviewRequest> Requests { get; } = [];

    public List<FakePreview> Opened { get; } = [];

    public Exception? Failure { get; set; }

    /// <summary>When set, opening waits for it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public CancellationToken LastCancellationToken { get; private set; }

    public async Task<IStudioPreview> OpenAsync(
        StudioProject project,
        StudioEvents events,
        StudioProjectPaths paths,
        CancellationToken cancellationToken = default)
    {
        log.Add("preview.open");
        Requests.Add(new PreviewRequest(project, events, paths));
        LastCancellationToken = cancellationToken;
        if (Gate is { } gate)
        {
            await gate.Task;
        }

        if (Failure is { } failure)
        {
            throw failure;
        }

        var preview = new FakePreview(log);
        Opened.Add(preview);
        return preview;
    }
}

internal sealed record ExportRequest(
    StudioProject Project,
    StudioEvents Events,
    StudioProjectPaths Paths,
    string OutputPath,
    VideoCodec Codec,
    StudioExportChoice Choice);

/// <summary>
/// An exporter that finishes, fails or is cancelled when a test says so. One that finishes leaves
/// a few bytes at the path it was told to write to, as the real one leaves a video there. It
/// writes nothing else.
/// </summary>
internal sealed class FakeExporter(List<string> log) : IStudioExportService
{
    private readonly TaskCompletionSource _completion = new();

    /// <summary>What a finished export leaves in its file.</summary>
    public static byte[] VideoBytes => [0x54, 0x43, 0x53, 0x01];

    public List<ExportRequest> Exports { get; } = [];

    public List<StudioProject> Posters { get; } = [];

    public IProgress<double>? Progress { get; private set; }

    public CancellationToken ExportCancellationToken { get; private set; }

    public Exception? PosterFailure { get; set; }

    /// <summary>Runs when the export is asked for, before it returns.</summary>
    public Action? ExportStarted { get; set; }

    public Task ExportAsync(
        StudioProject project,
        StudioEvents events,
        StudioProjectPaths paths,
        string outputPath,
        VideoCodec codec,
        StudioExportChoice choice,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        log.Add("exporter.export");
        Exports.Add(new ExportRequest(project, events, paths, outputPath, codec, choice));
        Progress = progress;
        ExportCancellationToken = cancellationToken;
        ExportStarted?.Invoke();
        if (_completion.Task.IsCompletedSuccessfully)
        {
            // A second export from an exporter that was already told to finish.
            WriteVideo(outputPath);
        }

        cancellationToken.Register(() => _completion.TrySetCanceled(cancellationToken));
        return _completion.Task;
    }

    public Task WritePosterAsync(
        StudioProject project,
        StudioEvents events,
        StudioProjectPaths paths,
        CancellationToken cancellationToken)
    {
        log.Add("exporter.poster");
        Posters.Add(project);
        return PosterFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
    }

    public void Complete()
    {
        if (!_completion.Task.IsCompleted && Exports.Count > 0)
        {
            WriteVideo(Exports[^1].OutputPath);
        }

        _completion.TrySetResult();
    }

    /// <summary>An audio export is real: it writes the sound of the project's media.</summary>
    public Task<StudioAudioExportResult> ExportAudioAsync(
        StudioProject project,
        StudioProjectPaths paths,
        string outputPath,
        StudioExportQuality quality,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        log.Add("exporter.audio");
        return new StudioAudioExporter().ExportAsync(project, paths, outputPath, quality, progress, cancellationToken);
    }

    public void Fail(Exception exception) => _completion.TrySetException(exception);

    private static void WriteVideo(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, VideoBytes);
    }
}

/// <summary>Passes every call to a real store and writes the ones a session makes to a log.</summary>
internal sealed class RecordingStore(StudioProjectStore inner, List<string> log) : IStudioProjectStore, IStudioTimelineMediaStore
{
    public string RootDirectory => inner.RootDirectory;

    /// <summary>Runs after a timeline edit is staged and before the session commits it, to change the world in between.</summary>
    public Action? Staged { get; set; }

    public async Task<StudioPreparedTimelineEdit> StageTimelineAsync(
        StudioProject destination,
        IReadOnlyList<StudioTimelineImport> imports,
        CancellationToken cancellationToken = default)
    {
        log.Add("store.stage");
        var prepared = await inner.StageTimelineAsync(destination, imports, cancellationToken);
        Staged?.Invoke();
        return prepared;
    }

    public StudioProject CommitMediaRemoval(StudioProject expected, StudioProject proposal)
    {
        log.Add("store.removeMedia");
        return inner.CommitMediaRemoval(expected, proposal);
    }

    public StudioProject CreatePlannedProject(string name, StudioPlanTemplate? template, string appVersion) =>
        inner.CreatePlannedProject(name, template, appVersion);

    public StudioProjectPaths BeginRecording() => inner.BeginRecording();

    public StudioProject CompleteRecording(string projectId, StudioProjectCreationRequest request) =>
        inner.CompleteRecording(projectId, request);

    public StudioProjectPaths GetPaths(string projectId) => inner.GetPaths(projectId);

    public StudioProjectPaths GetPaths(StudioProject project) => inner.GetPaths(project);

    public bool Exists(string projectId) => inner.Exists(projectId);

    public StudioProject Load(string projectId)
    {
        log.Add("store.load");
        return inner.Load(projectId);
    }

    public StudioProject Save(StudioProject project, StudioEditableState? replacing = null)
    {
        log.Add("store.save");
        return inner.Save(project, replacing);
    }

    public void Delete(string projectId)
    {
        log.Add("store.delete");
        inner.Delete(projectId);
    }

    public IDisposable AcquireProjectUse(string projectId) => inner.AcquireProjectUse(projectId);

    public StudioProject MarkOpened(string projectId)
    {
        log.Add("store.markOpened");
        return inner.MarkOpened(projectId);
    }

    public StudioProject SetKeepSources(string projectId, bool keepSources)
    {
        log.Add("store.setKeepSources");
        return inner.SetKeepSources(projectId, keepSources);
    }

    public IReadOnlyList<StudioProjectSummary> ListSummaries() => inner.ListSummaries();
    public StudioProjectListing ListLibraryProjects() => inner.ListLibraryProjects();

    public IReadOnlyList<StudioUnreadableProject> ListUnreadableProjects() => inner.ListUnreadableProjects();

    // Not written to the log: a session only looks, and only when it cannot show its project.
    public string? FindScreenRecording(string projectId) => inner.FindScreenRecording(projectId);

    public StudioStorageSummary GetStorageSummary() => inner.GetStorageSummary();

    public StudioProject RecordExport(string projectId, string exportedPath)
    {
        log.Add("store.recordExport");
        return inner.RecordExport(projectId, exportedPath);
    }

    public string? FindProjectIdByExportPath(string exportedPath) => inner.FindProjectIdByExportPath(exportedPath);

    public bool UpdateExportPath(string oldPath, string newPath) => inner.UpdateExportPath(oldPath, newPath);

    public bool RemoveExportPath(string exportedPath) => inner.RemoveExportPath(exportedPath);

    public StudioProject GetOrCreateFlatProject(string videoPath, StudioRecordingSourceInfo video, string appVersion) =>
        inner.GetOrCreateFlatProject(videoPath, video, appVersion);

    public StudioEvents LoadEvents(string projectId)
    {
        log.Add("store.loadEvents");
        return inner.LoadEvents(projectId);
    }

    public void SaveEvents(string projectId, StudioEvents events) => inner.SaveEvents(projectId, events);

    public StudioCleanupResult Cleanup(
        StudioCleanupOptions? options = null,
        IReadOnlyCollection<string>? inUseProjectIds = null,
        Func<string, bool>? isInUse = null) =>
        inner.Cleanup(options, inUseProjectIds, isInUse);

    /// <summary>
    /// Runs when a save of a project as a folder is asked for, before anything of it is done,
    /// on the thread the copy runs on: a test that waits in it holds the save under way.
    /// </summary>
    public Action? SavingProjectFolder { get; set; }

    public void SaveProjectFolder(
        string projectId,
        string folder,
        bool replaceSavedProject = false,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        lock (log)
        {
            log.Add("store.saveProjectFolder");
        }

        try
        {
            SavingProjectFolder?.Invoke();
            inner.SaveProjectFolder(projectId, folder, replaceSavedProject, progress, cancellationToken);
        }
        finally
        {
            lock (log)
            {
                log.Add("store.saveProjectFolder.ended");
            }
        }
    }

    public StudioProject OpenProjectFolder(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        inner.OpenProjectFolder(path, progress, cancellationToken);
}
