using System.Reflection;
using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using Windows.Graphics.Imaging;

namespace TinyClips.Core.Tests;

/// <summary>
/// What a start of the video recorder that fails does to the recording made before it. Each
/// start here is cancelled when the recorder first looks at its token, which is how a countdown
/// that is cancelled while the recorder is still getting ready ends. That is before the recorder
/// reads a setting, writes its log or asks Windows for anything, so nothing is captured, no
/// camera or microphone is opened, and no file outside the test's own folder is touched.
/// </summary>
public sealed class VideoRecordingServiceStartTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TinyClipsTests", Guid.NewGuid().ToString("N"));
    private readonly CancellingMonitors _monitors = new();
    private readonly NoSettings _saved = new();
    private readonly NoCamera _camera = new();
    private readonly NoNames _storage = new();
    private readonly NoAnalytics _analytics = new();
    private readonly VideoRecordingService _recorder;
    private readonly string _lastRecording;

    public VideoRecordingServiceStartTests()
    {
        Directory.CreateDirectory(_directory);
        _lastRecording = Path.Combine(_directory, "TinyClips 2026-10-05 at 12.00.00.mp4");
        File.WriteAllBytes(_lastRecording, [1, 2, 3]);

        _recorder = new VideoRecordingService(
            _monitors,
            _storage,
            new CaptureSettings(_saved),
            _analytics,
            _camera,
            new StudioProjectStore(Path.Combine(_directory, "Projects")));
        _saved.MayBeRead = false;

        // What a finished recording leaves behind: the recorder keeps the path of the video it
        // saved, for a discard that arrives after the stop.
        var outputPath = typeof(VideoRecordingService).GetField("_outputPath", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(outputPath is not null, "The recorder no longer keeps the path of its video in a field called _outputPath. These tests have to be told where it is.");
        outputPath.SetValue(_recorder, _lastRecording);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temp folder that stays behind fails no test.
        }
    }

    [Fact]
    public void MarkGateRetryDoesNotBlockOrStealAnOccupiedGate()
    {
        using var gate = new SemaphoreSlim(1, 1);
        Assert.True(VideoRecordingService.TryAcquireMarkGate(gate));
        Assert.False(VideoRecordingService.TryAcquireMarkGate(gate));
        gate.Release();
        Assert.True(VideoRecordingService.TryAcquireMarkGate(gate));
        gate.Release();
    }

    [Fact]
    public void MarkRecordingMomentReportsGateContentionSeparatelyFromAnUnstartedRecording()
    {
        Assert.Equal(RecordingMomentMarkStatus.NotRecording, _recorder.MarkRecordingMoment().Status);

        var gateField = typeof(VideoRecordingService).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(gateField);
        var gate = Assert.IsType<SemaphoreSlim>(gateField.GetValue(_recorder));
        gate.Wait(TestContext.Current.CancellationToken);
        try
        {
            Assert.Equal(RecordingMomentMarkStatus.Busy, _recorder.MarkRecordingMoment().Status);
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public async Task APreparationThatFailsBeforeItHasAFile_LeavesTheLastRecordingWhereItIs()
    {
        await CancelAsItBegins(token => _recorder.PrepareAsync(null, null, token));
        Assert.False(_recorder.IsRecording);
        Assert.True(File.Exists(_lastRecording), "The start that failed deleted the recording made before it.");
        Assert.Equal([1, 2, 3], File.ReadAllBytes(_lastRecording));
    }

    [Fact]
    public async Task AStartThatFailsBeforeItHasAFile_LeavesTheLastRecordingWhereItIs()
    {
        await CancelAsItBegins(token => _recorder.StartAsync(null, null, null, token));
        Assert.False(_recorder.IsRecording);
        Assert.True(File.Exists(_lastRecording), "The start that failed deleted the recording made before it.");
    }

    [Fact]
    public async Task ASecondStartThatFails_LeavesItToo()
    {
        await CancelAsItBegins(token => _recorder.PrepareAsync(null, null, token));
        await CancelAsItBegins(token => _recorder.StartAsync(null, null, null, token));

        Assert.True(File.Exists(_lastRecording));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RevokedConsentStopsPreparationAndStartBeforeDevicesOpen(bool prepare)
    {
        _saved.MayBeRead = true;
        var options = new VideoRecordingOptions
        {
            RecordMicrophone = true,
            WebcamEnabled = false,
            ValidateDeviceAccess = _ => throw new AutomationException(
                AutomationErrorCodes.PermissionRequired, "Microphone consent was revoked."),
        };

        var error = await Assert.ThrowsAsync<AutomationException>(() => prepare
            ? _recorder.PrepareAsync(null, null, options, TestContext.Current.CancellationToken)
            : _recorder.StartAsync(null, null, null, options, TestContext.Current.CancellationToken));

        Assert.Equal(AutomationErrorCodes.PermissionRequired, error.Code);
        Assert.False(_recorder.IsRecording);
        Assert.True(File.Exists(_lastRecording));
    }

    [Fact]
    public async Task ADiscardThatArrivesAfterTheStop_StillDeletesTheRecordingItWasMeantFor()
    {
        // Why the recorder keeps the path at all. A fix that forgot it at the stop would break this.
        await _recorder.CancelAsync();

        Assert.False(File.Exists(_lastRecording));
    }

    [Fact]
    public async Task OnceAnotherStartHasBegun_ADiscardNoLongerReachesTheRecordingBeforeIt()
    {
        await CancelAsItBegins(token => _recorder.PrepareAsync(null, null, token));

        await _recorder.CancelAsync();

        Assert.True(File.Exists(_lastRecording));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CameraStartupFailureAbortsOnlyPlannedTakes(bool planned)
    {
        _saved.MayBeRead = true;
        _camera.StartError = new InvalidOperationException("Camera unavailable");
        SetActiveOptions(new VideoRecordingOptions { RecordForStudio = true, WebcamEnabled = true, RequireRequestedDevices = planned });
        string? notification = null;
        _recorder.WebcamCaptureFailed += (_, message) => notification = message;

        if (planned)
        {
            var error = await Assert.ThrowsAsync<RecordingDeviceStartException>(StartCamera);
            Assert.Contains("camera", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Null(notification);
        }
        else
        {
            await StartCamera();
            Assert.Contains("continued", notification);
        }

        Assert.True(File.Exists(_lastRecording));
    }

    [Fact]
    public async Task PlannedCameraMustActuallyRun()
    {
        _saved.MayBeRead = true;
        SetActiveOptions(new VideoRecordingOptions { RecordForStudio = true, WebcamEnabled = true, RequireRequestedDevices = true });
        var error = await Assert.ThrowsAsync<RecordingDeviceStartException>(StartCamera);
        Assert.Contains("camera", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PlannedCameraFailureDuringPreparationAbortsBeforeRecording()
    {
        _saved.MayBeRead = true;
        _camera.RunsOnStart = true;
        SetActiveOptions(new VideoRecordingOptions { RecordForStudio = true, WebcamEnabled = true, RequireRequestedDevices = true });
        await StartCamera();
        _camera.FailDuringPreparation();

        var error = await Assert.ThrowsAsync<RecordingDeviceStartException>(() =>
            (Task)typeof(VideoRecordingService).GetMethod("WaitForFirstWebcamFrameAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(_recorder, [TestContext.Current.CancellationToken])!);
        Assert.Contains("camera", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(_recorder.IsRecording);
        Assert.True(File.Exists(_lastRecording));
    }

    [Fact]
    public async Task PlannedCameraThatSendsNoFramesCannotStart()
    {
        _saved.MayBeRead = true;
        _camera.RunsOnStart = true;
        SetActiveOptions(new VideoRecordingOptions { RecordForStudio = true, WebcamEnabled = true, RequireRequestedDevices = true });
        await StartCamera();
        var error = await Assert.ThrowsAsync<RecordingDeviceStartException>(() =>
            (Task)typeof(VideoRecordingService).GetMethod("WaitForFirstWebcamFrameAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(_recorder, [TestContext.Current.CancellationToken])!);
        Assert.Contains("didn't send any video", error.Message);
        Assert.False(_recorder.IsRecording);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersistentWriteFailures_StopOnceAndReportTheFileOnlyAfterCameraShutdown(bool cameraRunning)
    {
        SimulateRecording();
        _saved.MayBeRead = true;
        SetActiveOptions(new VideoRecordingOptions { WebcamEnabled = true });
        // A disconnected camera reports IsRunning=false before its reader has been released.
        _camera.RunsOnStart = cameraRunning;
        await StartCamera();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _camera.StopDelay = release.Task;
        var failures = new List<VideoRecordingFailure>();
        var completed = false;
        _recorder.RecordingCompleted += (_, _) => completed = true;
        _recorder.RecordingFailed += (_, failure) => failures.Add(failure);
        var failWrite = typeof(VideoRecordingService).GetMethod("HandleEncoderWriteFailure", BindingFlags.Instance | BindingFlags.NonPublic)!;

        failWrite.Invoke(_recorder, [new IOException(), false]);
        Assert.True(_recorder.IsRecording);
        failWrite.Invoke(_recorder, [new IOException(), false]);
        failWrite.Invoke(_recorder, [new IOException(), false]);
        await _camera.Stopping.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var overlappingStop = _recorder.StopAsync();
        Assert.False(overlappingStop.IsCompleted);
        Assert.Empty(failures);
        release.SetResult();

        Assert.Null(await overlappingStop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.False(_camera.IsRunning);
        Assert.False(_recorder.IsRecording);
        Assert.False(completed);
        var failure = Assert.Single(failures);
        Assert.True(failure.WriteFailed);
        Assert.EndsWith(" (unfinished).mp4", failure.UnfinishedPath);
        Assert.Contains(failure.UnfinishedPath!, failure.Details);
        Assert.DoesNotContain(_directory, failure.Reason);
        await _recorder.CancelAsync();
        Assert.Equal([1, 2, 3], File.ReadAllBytes(failure.UnfinishedPath!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedFinalization_ClosesTheFileAndHonorsExplicitDiscard(bool discard)
    {
        SimulateRecording();
        using var stream = File.Open(_lastRecording, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        typeof(VideoRecordingService).GetField("_fileStream", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(_recorder, stream);
        typeof(VideoRecordingService).GetField("_transcodeTask", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_recorder, Task.FromException(new IOException("Disk full")));
        VideoRecordingFailure? failure = null;
        _recorder.RecordingFailed += (_, result) => failure = result;

        if (discard)
        {
            await _recorder.CancelAsync();
            Assert.Null(failure);
            Assert.Empty(Directory.EnumerateFiles(_directory));
        }
        else
        {
            Assert.Null(await _recorder.StopAsync());
            Assert.NotNull(failure);
            Assert.False(failure.WriteFailed);
            Assert.EndsWith(" (unfinished).mp4", failure.UnfinishedPath);
            Assert.Equal([1, 2, 3], File.ReadAllBytes(failure.UnfinishedPath!));
        }

        Assert.False(stream.CanWrite);
        Assert.False(_recorder.IsRecording);
        Assert.False(File.Exists(_lastRecording));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnexpectedStudioTranscodeEnd_KeepsBothTracksEvenIfTheScreenFileCannotMove(bool canMove)
    {
        SimulateRecording();
        SetActiveOptions(new VideoRecordingOptions { RecordForStudio = true, WebcamEnabled = false });
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var service = typeof(VideoRecordingService);
        var paths = (StudioProjectPaths)service.GetMethod("BeginStudioRecording", flags)!.Invoke(_recorder, null)!;
        File.WriteAllBytes(paths.ScreenPath, [1, 2, 3]);
        File.WriteAllBytes(paths.CameraPath!, [4, 5, 6]);
        _storage.Destination = canMove ? Path.Combine(_directory, "Take (unfinished).mp4") : null;
        service.GetField("_outputPath", flags)!.SetValue(_recorder, paths.ScreenPath);
        var writes = service.GetField("_encoderWrites", flags)!.GetValue(_recorder);
        var transcode = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watched = service.GetMethod("WatchTranscodeAsync", flags)!.Invoke(_recorder, [transcode.Task, writes]);
        service.GetField("_transcodeTask", flags)!.SetValue(_recorder, watched);
        var reported = new TaskCompletionSource<VideoRecordingFailure>(TaskCreationOptions.RunContinuationsAsynchronously);
        _recorder.RecordingFailed += (_, failure) => reported.TrySetResult(failure);

        if (canMove) { transcode.SetResult(); }
        else { transcode.SetException(new IOException("Disk full")); }
        var failure = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.False(_recorder.IsRecording);
        Assert.Null(_recorder.ActiveStudioProjectId);
        Assert.Equal(!canMove, failure.IsTemporary);
        Assert.Equal(_storage.Destination ?? paths.ScreenPath, failure.UnfinishedPath);
        Assert.Contains(failure.UnfinishedPath!, failure.Details);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(failure.UnfinishedPath!));
        Assert.Contains(paths.CameraPath!, failure.Details);
        Assert.Equal([4, 5, 6], File.ReadAllBytes(paths.CameraPath!));
        Assert.Null(failure.SavedCameraPath);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task FailedStudioScreen_RecoversFinishedCameraWithoutReportingScreenSuccess(bool writerFailed, bool canMove)
    {
        var paths = SimulateStudioRecording();
        File.WriteAllBytes(paths.ScreenPath, writerFailed ? [1, 2, 3] : []);
        if (writerFailed)
        {
            typeof(VideoRecordingService).GetField("_transcodeTask", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(_recorder, Task.FromException(new IOException("Disk full")));
        }
        _storage.Destination = Path.Combine(_directory, "Take (unfinished).mp4");
        _storage.CameraDestination = Path.Combine(_directory, "Take (webcam).mp4");
        if (!canMove) { File.WriteAllBytes(_storage.CameraDestination, [9]); }
        var failures = new List<VideoRecordingFailure>();
        _recorder.RecordingFailed += (_, failure) => failures.Add(failure);
        _recorder.RecordingCompleted += (_, _) => Assert.Fail("No completed screen recording");

        Assert.Null(await _recorder.StopAsync());

        var failure = Assert.Single(failures);
        Assert.Equal(writerFailed ? _storage.Destination : null, failure.UnfinishedPath);
        if (writerFailed) { Assert.Equal([1, 2, 3], File.ReadAllBytes(failure.UnfinishedPath!)); }
        var camera = canMove ? _storage.CameraDestination : paths.CameraPath!;
        Assert.Equal(canMove ? camera : null, failure.SavedCameraPath);
        Assert.Equal(canMove ? null : camera, failure.TemporaryCameraPath);
        Assert.Contains(camera, failure.Details);
        Assert.Contains(canMove ? "video save folder" : "temporary", failure.AutomationMessage);
        Assert.DoesNotContain(_directory, failure.AutomationMessage);
        Assert.Equal(!canMove, Directory.Exists(paths.ProjectDirectory));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(camera));
        if (!canMove) { Assert.Equal([9], File.ReadAllBytes(_storage.CameraDestination)); }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task FailedStudioProject_RescuesScreenAndCameraIndependently(bool moveScreen, bool moveCamera)
    {
        var paths = SimulateStudioRecording();
        // Nonempty, but not an MP4: the project cannot be built from the screen track.
        File.WriteAllBytes(paths.ScreenPath, [1, 2, 3]);
        _storage.Destination = moveScreen ? Path.Combine(_directory, "Take.mp4") : null;
        _storage.CameraDestination = moveCamera ? Path.Combine(_directory, "Take (webcam).mp4") : null;
        _analytics.AllowVideo = true;
        var failures = new List<VideoRecordingFailure>();
        _recorder.RecordingFailed += (_, failure) => failures.Add(failure);

        var screen = await _recorder.StopAsync();

        var failure = Assert.Single(failures);
        Assert.Equal(_storage.Destination ?? paths.ScreenPath, screen);
        Assert.Equal(screen, failure.FallbackScreenPath);
        Assert.Null(failure.UnfinishedPath);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(screen!));
        Assert.Equal(_storage.CameraDestination, failure.SavedCameraPath);
        var camera = _storage.CameraDestination ?? paths.CameraPath!;
        Assert.Equal([4, 5, 6], File.ReadAllBytes(camera));
        Assert.Contains(camera, failure.Details);
        Assert.Contains("Studio project", failure.AutomationMessage);
        Assert.DoesNotContain(_directory, failure.AutomationMessage);
        Assert.Equal(!moveCamera || !moveScreen, Directory.Exists(paths.ProjectDirectory));
        Assert.Equal(1, _analytics.Videos);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingStudioScreen_DoesNotReportMissingOrEmptyCamera(bool empty)
    {
        var paths = SimulateStudioRecording();
        if (empty) { File.WriteAllBytes(paths.CameraPath!, []); }
        else { File.Delete(paths.CameraPath!); }
        var failures = new List<VideoRecordingFailure>();
        _recorder.RecordingFailed += (_, failure) => failures.Add(failure);

        Assert.Null(await _recorder.StopAsync());

        var failure = Assert.Single(failures);
        Assert.Null(failure.SavedCameraPath);
        Assert.Null(failure.TemporaryCameraPath);
        Assert.DoesNotContain("camera", failure.Details, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(paths.ProjectDirectory));
    }

    [Fact]
    public async Task MissingStudioScreen_SaveFolderInProjectDoesNotLoseCamera()
    {
        var paths = SimulateStudioRecording();
        _storage.CameraDestination = Path.Combine(paths.ProjectDirectory, "Take (webcam).mp4");
        var failures = new List<VideoRecordingFailure>();
        _recorder.RecordingFailed += (_, failure) => failures.Add(failure);

        Assert.Null(await _recorder.StopAsync());

        var failure = Assert.Single(failures);
        Assert.Null(failure.SavedCameraPath);
        Assert.Equal(paths.CameraPath, failure.TemporaryCameraPath);
        Assert.Equal([4, 5, 6], File.ReadAllBytes(paths.CameraPath!));
    }

    [Fact]
    public async Task StudioDiscard_DeletesBothTracksWithoutRecovery()
    {
        var paths = SimulateStudioRecording();
        File.WriteAllBytes(paths.ScreenPath, [1]);
        _storage.CameraDestination = Path.Combine(_directory, "Take (webcam).mp4");
        _recorder.RecordingFailed += (_, _) => Assert.Fail("Discard is not a save failure");

        await _recorder.CancelAsync();

        Assert.False(Directory.Exists(paths.ProjectDirectory));
        Assert.False(File.Exists(_storage.CameraDestination));
    }

    private StudioProjectPaths SimulateStudioRecording()
    {
        SimulateRecording();
        SetActiveOptions(new VideoRecordingOptions { RecordForStudio = true, WebcamEnabled = true });
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var service = typeof(VideoRecordingService);
        var paths = (StudioProjectPaths)service.GetMethod("BeginStudioRecording", flags)!.Invoke(_recorder, null)!;
        service.GetField("_outputPath", flags)!.SetValue(_recorder, paths.ScreenPath);
        File.WriteAllBytes(paths.CameraPath!, [4, 5, 6]);
        var recorder = new StudioCameraRecorder(paths.CameraPath!, RecordingTimeline.FromOrigin(TimeSpan.Zero), 30);
        typeof(StudioCameraRecorder).GetProperty(nameof(StudioCameraRecorder.HasFinalizedVideo))!.SetValue(recorder, true);
        service.GetField("_studioCameraRecorder", flags)!.SetValue(_recorder, recorder);
        return paths;
    }

    private void SimulateRecording()
    {
        _storage.VideoFolder = _directory;
        SetActiveOptions(new VideoRecordingOptions { WebcamEnabled = false });
        typeof(VideoRecordingService).GetProperty(nameof(VideoRecordingService.IsRecording))!.SetValue(_recorder, true);
    }

    private void SetActiveOptions(VideoRecordingOptions options) =>
        typeof(VideoRecordingService).GetField("_activeOptions", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(_recorder, options);

    private Task StartCamera() =>
        (Task)typeof(VideoRecordingService).GetMethod("StartWebcamOverlayAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(_recorder, [TestContext.Current.CancellationToken])!;

    /// <summary>
    /// Makes one start and cancels it between the recorder taking its turn and its first look at
    /// the token: the recorder asks for the primary monitor in between, and that is where the
    /// token is cancelled. So the start gets into its preparation and fails at the first line
    /// that can fail.
    /// </summary>
    private async Task CancelAsItBegins(Func<CancellationToken, Task> start)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var askedBefore = _monitors.Asked;
        _monitors.CancelWhenAsked = cancel;

        await Assert.ThrowsAsync<OperationCanceledException>(() => start(cancel.Token));

        Assert.Equal(askedBefore + 1, _monitors.Asked);
    }

    // The settings, the file names, the capture counts and the camera may not be asked for
    // anything: the start fails before it gets to any of them. If it does get further, the test
    // fails on the wrong exception instead of capturing something.
    private static InvalidOperationException NotReached(string what) =>
        new($"The start was to fail before it asked for {what}.");

    /// <summary>The one thing a start asks for before it looks at its token, and where the tests cancel it.</summary>
    private sealed class CancellingMonitors : IMonitorService
    {
        public CancellationTokenSource? CancelWhenAsked { get; set; }

        public int Asked { get; private set; }

        public MonitorInfo? GetPrimaryMonitor()
        {
            Asked++;
            CancelWhenAsked?.Cancel();
            return new MonitorInfo
            {
                DeviceName = "A display that is never captured",
                X = 0,
                Y = 0,
                Width = 1920,
                Height = 1080,
                WorkAreaX = 0,
                WorkAreaY = 0,
                WorkAreaWidth = 1920,
                WorkAreaHeight = 1040,
                DpiX = 96,
                DpiY = 96,
                IsPrimary = true,
                HMonitor = 1,
            };
        }

        public IReadOnlyList<MonitorInfo> GetMonitors() => throw NotReached("the monitors");

        public MonitorInfo? GetMonitorUnderCursor() => throw NotReached("the monitor under the pointer");
    }

    /// <summary>Settings that may be read while the recorder is built, and not after.</summary>
    private sealed class NoSettings : ISettingsService
    {
        public bool MayBeRead { get; set; } = true;

        public AppTheme Theme { get; set; }

        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue) => MayBeRead ? defaultValue : throw NotReached($"the setting {key}");

        public void Set<T>(string key, T value)
        {
            if (!MayBeRead)
            {
                throw NotReached($"the setting {key}");
            }
        }
    }

    private sealed class NoNames : IClipStorageService
    {
        public string? VideoFolder { get; set; }
        public string? Destination { get; set; }
        public string? CameraDestination { get; set; }

        public string FileExtensionFor(CaptureType type) => throw NotReached("a file extension");

        public string GenerateFilePath(CaptureType type, string? fileExtension = null, string? stemSuffix = null) =>
            (stemSuffix == "(webcam)" ? CameraDestination : Destination) ?? throw NotReached("a file name");

        public string OutputDirectory(CaptureType type) => VideoFolder ?? throw NotReached("the save folder");
    }

    private sealed class NoAnalytics : IClipAnalyticsService
    {
        public bool AllowVideo { get; set; }
        public int Videos { get; private set; }

        public void RecordCapture(CaptureType type)
        {
            if (!AllowVideo || type != CaptureType.Video) { throw NotReached("the capture counts"); }
            Videos++;
        }

        public IReadOnlyList<DailyCaptureAnalytics> GetDailyCounts(int days) => throw NotReached("the capture counts");

        public LifetimeCaptureAnalytics GetLifetimeTotals() => throw NotReached("the capture counts");

        public IReadOnlyList<WeekdayCaptureTotal> GetWeekdayTotals(int days) => throw NotReached("the capture counts");

        public WeekdayCaptureTotal? GetBusiestWeekday(int days) => throw NotReached("the capture counts");

        public IReadOnlyList<HourCaptureTotal> GetHourlyTotals() => throw NotReached("the capture counts");

        public HourCaptureTotal? GetMostActiveHour() => throw NotReached("the capture counts");

        public void Clear() => throw NotReached("the capture counts");
    }

    /// <summary>A camera that is off, and that says so when the failed start tidies up.</summary>
    private sealed class NoCamera : IWebcamCaptureService
    {
        public Exception? StartError { get; set; }

        public bool RunsOnStart { get; set; }

        public TaskCompletionSource Stopping { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task StopDelay { get; set; } = Task.CompletedTask;

        public bool IsRunning { get; private set; }

        public event EventHandler<WebcamCaptureFailedEventArgs>? CaptureFailed;

        public event EventHandler<WebcamFrameArrivedEventArgs>? FrameArrived
        {
            add { }
            remove { }
        }

        public Task StartAsync(string? deviceId, BitmapSize bitmapSize, CancellationToken cancellationToken = default)
        {
            if (StartError is { } error) return Task.FromException(error);
            IsRunning = RunsOnStart;
            return Task.CompletedTask;
        }

        public async Task StopAsync()
        {
            IsRunning = false;
            Stopping.TrySetResult();
            await StopDelay;
        }

        public void FailDuringPreparation() => CaptureFailed?.Invoke(this, new WebcamCaptureFailedEventArgs(1, "Camera disconnected"));

        public bool TryGetLatestFrame(out WebcamFrame? frame)
        {
            frame = null;
            return false;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
