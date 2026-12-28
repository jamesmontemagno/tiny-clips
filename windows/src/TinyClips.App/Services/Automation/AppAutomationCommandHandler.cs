using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using TinyClips.App.Services.Files;
using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Services.ClipsLibrary;

namespace TinyClips.App;

/// <summary>
/// Runs agent commands from the automation contract against the app. Commands that touch the UI
/// or the capture pipeline run on the UI thread; file and settings checks happen here so the app
/// keeps the same rules as the macOS router (library files only, allowlisted settings).
/// </summary>
internal sealed partial class AppAutomationCommandHandler : IAutomationCommandHandler
{
    private static readonly string[] Supported =
    [
        "app.status",
        "app.open",
        "recording.status",
        "library.list",
        "library.preview",
        "settings.get",
        "capture.targets",
        "capture.screenshot",
        "capture.ocr",
        "capture.scrolling.start",
        "capture.scrolling.stop",
        "capture.scrolling.status",
        "capture.scrolling.cancel",
        "recording.startVideo",
        "recording.startGif",
        "recording.stop",
        "recording.togglePause",
        "recording.restart",
        "recording.discard",
        "editor.open",
        "editor.list",
        "editor.closeAll",
        "studio.projects.list",
        "studio.project.open",
        "studio.project.openFolder",
        "studio.project.delete",
        "studio.project.get",
        "studio.project.saveCopy",
        "studio.project.edit",
        "studio.timeline.get",
        "studio.timeline.import",
        "studio.timeline.insert",
        "studio.timeline.move",
        "studio.timeline.split",
        "studio.timeline.trim",
        "studio.timeline.transition",
        "studio.timeline.audio",
        "studio.timeline.remove",
        "studio.timeline.record",
        "studio.annotation.media.add",
        "studio.plan.get",
        "studio.plan.next",
        "studio.plan.create",
        "studio.plan.edit",
        "studio.plan.take.select",
        "studio.plan.take.delete",
        "studio.plan.segment.record",
        "studio.plan.segment.import",
        "studio.plan.template.list",
        "studio.plan.template.get",
        "studio.plan.template.save",
        "studio.plan.template.import",
        "studio.plan.template.export",
        "studio.plan.template.delete",
        "studio.style.list",
        "studio.style.get",
        "studio.style.save",
        "studio.style.apply",
        "studio.style.delete",
        "screenshot.style.list",
        "screenshot.style.get",
        "screenshot.style.save",
        "screenshot.style.delete",
        "studio.zoom.suggest",
        "studio.export.options",
        "studio.export",
        "studio.export.start",
        "studio.export.status",
        "studio.export.cancel",
        "studio.export.audio",
        "studio.export.frame",
        "studio.highlight.list",
        "studio.highlight.set",
        "studio.highlight.delete",
        "studio.highlight.export",
        "studio.captions.check",
        "studio.captions.import",
        "studio.captions.fix",
        "studio.captions.export",
        "studio.captions.models",
        "studio.captions.generate",
        "editor.annotate",
        "editor.trim",
        "editor.saveFrame",
        "library.reveal",
        "library.copy",
        "settings.set",
        "library.delete",
        "library.export",
    ];

    private readonly IAutomationAppActions _app;
    private readonly Func<DispatcherQueue?> _dispatcher;
    private readonly Func<bool> _isEnabled;

    public AppAutomationCommandHandler(IAutomationAppActions app, Func<DispatcherQueue?> dispatcher, Func<bool> isEnabled)
    {
        _app = app;
        _dispatcher = dispatcher;
        _isEnabled = isEnabled;
    }

    public string AppVersion => AppVersionInfo.GetCurrentVersionText();

    public string BuildFlavor => TinyClips.App.BuildFlavor.IsStoreBuild ? "store" : "direct";

    public IReadOnlyCollection<string> SupportedCommands => Supported;
    public IReadOnlyCollection<string> SupportedFeatures { get; } = new[] { AutomationLibraryQuery.Feature, AutomationStudioTimeline.VoiceCleanupFeature };

    public async Task<JsonNode?> ExecuteAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return context.Command.Name switch
        {
            "app.status" => await OnUiAsync(AppStatus),
            "app.open" => await OnUiAsync(() => OpenWindow(context)),
            "recording.status" => await OnUiAsync(RecordingStatus),
            "library.list" => await ListLibraryAsync(context),
            "library.preview" => await PreviewAsync(context, cancellationToken),
            "settings.get" => await OnUiAsync(() => GetSettings(context)),
            "settings.set" => await OnUiAsync(() => SetSetting(context)),
            "capture.targets" => await OnUiAsync(() => ListCaptureTargets(context)),
            "capture.screenshot" => await CaptureScreenshotAsync(context, cancellationToken),
            "capture.ocr" => await RecognizeTextAsync(context, cancellationToken),
            "recording.startVideo" or "studio.timeline.record" or "studio.plan.segment.record"
                => await OnUiAsync(() => StartVideoAsync(context, cancellationToken), cancellationToken),
            "recording.startGif" => await OnUiAsync(() => StartGifAsync(context)),
            "capture.scrolling.start" => await OnUiAsync(async () => { await StartScrollingCaptureAsync(context, cancellationToken); return true; }),
            "capture.scrolling.stop" => await OnUiAsync(StopScrollingCaptureAsync),
            "capture.scrolling.status" => await OnUiAsync(ScrollingStatus),
            "capture.scrolling.cancel" => await OnUiAsync(CancelScrollingCapture, cancellationToken),
            "recording.stop" => await OnUiAsync(StopRecordingAsync),
            "recording.togglePause" => await OnUiAsync(TogglePauseAsync),
            "recording.restart" => await OnUiAsync(RestartRecordingAsync, cancellationToken),
            "recording.discard" => await OnUiAsync(DiscardRecordingAsync, cancellationToken),
            "editor.open" => await OpenEditorAsync(context, cancellationToken),
            "editor.list" => await OnUiAsync(() => _app.ListScreenshotEditorsForAutomation(), cancellationToken),
            "editor.closeAll" => await OnUiAsync(() => _app.CloseScreenshotEditorsForAutomationAsync(cancellationToken), cancellationToken),
            "studio.timeline.get" or "studio.timeline.import" or "studio.timeline.insert" or "studio.timeline.move"
                or "studio.timeline.split" or "studio.timeline.trim" or "studio.timeline.transition" or "studio.timeline.remove" or "studio.timeline.audio"
                or "studio.annotation.media.add"
                or "studio.highlight.list" or "studio.highlight.set" or "studio.highlight.delete"
                or "studio.plan.get" or "studio.plan.next" or "studio.plan.create" or "studio.plan.edit"
                or "studio.plan.take.select" or "studio.plan.take.delete" or "studio.plan.segment.import"
                or "studio.plan.template.list" or "studio.plan.template.get" or "studio.plan.template.save"
                or "studio.plan.template.import" or "studio.plan.template.export" or "studio.plan.template.delete"
                or "studio.style.list" or "studio.style.get" or "studio.style.save" or "studio.style.delete"
                or "screenshot.style.list" or "screenshot.style.get" or "screenshot.style.save" or "screenshot.style.delete"
                => await OnUiAsync(() => _app.ExecuteTimelineCommandAsync(context, cancellationToken), cancellationToken),
            "studio.projects.list" or "studio.project.open" or "studio.project.get" or "studio.project.saveCopy" or "studio.project.edit"
                or "studio.project.openFolder" or "studio.project.delete" or "studio.style.apply"
                or "studio.zoom.suggest" or "studio.export.options" or "studio.export" or "studio.export.audio" or "studio.export.frame"
                or "studio.export.start" or "studio.export.status" or "studio.export.cancel"
                or "studio.highlight.export"
                or "studio.captions.check" or "studio.captions.import" or "studio.captions.fix" or "studio.captions.export"
                or "studio.captions.models" or "studio.captions.generate"
                => await OnUiAsync(() => _app.ExecuteStudioAutomationCommandAsync(context, cancellationToken), cancellationToken),
            "editor.annotate" => await AnnotateAsync(context, cancellationToken),
            "editor.trim" => await TrimAsync(context, cancellationToken),
            "editor.saveFrame" => await SaveFrameAsync(context, cancellationToken),
            "library.reveal" => await OnUiAsync(() => Reveal(context)),
            "library.copy" => await CopyAsync(context),
            "library.delete" => await DeleteAsync(context, cancellationToken),
            "library.export" => await ExportAsync(context, cancellationToken),
            _ => throw new AutomationException(AutomationErrorCodes.NotSupported, $"{context.Command.Name} is not supported on Windows."),
        };
    }

    // -- App ---------------------------------------------------------------------------------

    private JsonNode AppStatus()
    {
        var snapshot = _app.GetRecordingSnapshot();
        return new JsonObject
        {
            ["app"] = AutomationHost.AppName,
            ["version"] = AppVersion,
            ["platform"] = AutomationHost.Platform,
            ["build"] = BuildFlavor,
            ["recording"] = snapshot.State,
            ["busy"] = snapshot.Busy,
            ["automationEnabled"] = _isEnabled(),
        };
    }

    private JsonNode OpenWindow(AutomationCommandContext context)
    {
        var window = context.GetString("window") ?? string.Empty;
        var topic = context.GetString("guideTopic");
        var selectedTopic = _app.OpenAutomationWindow(window, topic);
        var result = new JsonObject { ["opened"] = window };
        if (selectedTopic is not null)
        {
            result["guideTopic"] = selectedTopic;
        }
        return result;
    }

    private JsonNode RecordingStatus()
    {
        var snapshot = _app.GetRecordingSnapshot();
        var result = new JsonObject
        {
            ["state"] = snapshot.State,
            ["busy"] = snapshot.Busy,
            ["microphone"] = snapshot.Microphone,
            ["camera"] = snapshot.Camera,
        };
        if (snapshot.Kind is { } kind)
        {
            result["kind"] = KindName(kind);
        }
        if (snapshot.Error is { } error)
            result["error"] = new JsonObject { ["code"] = error.Code, ["message"] = error.Message };
        if (snapshot.StudioTake is { } take)
        {
            var studioTake = new JsonObject { ["takeProjectId"] = take.TakeProjectId, ["inserted"] = take.Inserted };
            if (take.SegmentId is not null)
            {
                studioTake["segmentId"] = take.SegmentId;
                studioTake["takeId"] = take.TakeId;
            }
            result["studioTake"] = studioTake;
        }

        return result;
    }

    // -- Settings ----------------------------------------------------------------------------

    private static AutomationSettingsCatalog SettingsCatalog()
    {
        var storage = App.Services.GetRequiredService<IClipStorageService>();
        return new AutomationSettingsCatalog(App.Services.GetRequiredService<ICaptureSettings>(), storage.OutputDirectory);
    }

    private static JsonNode GetSettings(AutomationCommandContext context)
    {
        var key = context.GetString("key");
        return string.IsNullOrEmpty(key) ? SettingsCatalog().GetAll() : SettingsCatalog().Get(key);
    }

    private JsonNode SetSetting(AutomationCommandContext context)
    {
        var key = context.GetString("key") ?? string.Empty;
        var value = context.Params["value"];
        return SettingsCatalog().Set(key, value?.DeepClone());
    }

    // -- Capture and recording ---------------------------------------------------------------

    private async Task<JsonNode> StartVideoAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var segmentTake = context.Command.Name == "studio.plan.segment.record";
        var timeline = segmentTake || context.Command.Name == "studio.timeline.record";
        var studio = timeline || context.GetBoolean("studio");
        var settings = App.Services.GetRequiredService<ICaptureSettings>();
        var (target, region, windowArea, monitor) = ResolveCaptureTarget(
            AutomationCaptureRequest.Parse(context.Params),
            allowWindowArea: true);
        var mediaPermissions = App.Services.GetRequiredService<IMediaDevicePermissionService>();
        // A segment's recording intent sets the mic and camera unless the agent asks otherwise; its script is the teleprompter.
        var segment = segmentTake ? _app.ReadPlannedSegment(context) : null;
        var options = AutomationRecordingOptions.Resolve(context.Params, settings,
            mediaPermissions.HasMicrophoneAccess, mediaPermissions.HasCameraAccess, segment?.Recording);
        if (segment is not null)
            options = options with
            {
                RequireRequestedDevices = true,
                RecordSystemAudio = segment.Recording?.SystemAudio ?? settings.RecordAudio,
                TeleprompterScript = string.IsNullOrWhiteSpace(segment.Script) ? null : segment.Script,
            };

        EnsureIdle();
        (Action ValidateStart, Func<string, Task> Complete)? take =
            timeline ? _app.PrepareTimelineRecording(context, cancellationToken) : null;
        await _app.BeginTargetedAutomationRecordingAsync(CaptureType.Video, studio, target, region, options, windowArea, monitor,
            take?.Complete, take?.ValidateStart);
        var snapshot = _app.GetRecordingSnapshot();
        var result = new JsonObject
        {
            ["started"] = true,
            ["studio"] = studio,
            ["microphone"] = snapshot.Microphone,
            ["camera"] = snapshot.Camera,
        };
        if (timeline) result["projectId"] = context.GetString("projectId");
        if (windowArea is { } area && monitor is { } display)
        {
            result["windowArea"] = CreateWindowAreaResult(area, display);
        }

        return result;
    }

    private async Task<JsonNode> StartGifAsync(AutomationCommandContext context)
    {
        var (target, region, windowArea, monitor) = ResolveCaptureTarget(
            AutomationCaptureRequest.Parse(context.Params),
            allowWindowArea: true);
        EnsureIdle();
        await _app.BeginTargetedAutomationRecordingAsync(CaptureType.Gif, false, target, region, null, windowArea, monitor);
        var result = new JsonObject { ["started"] = true };
        if (windowArea is { } area && monitor is { } display)
        {
            result["windowArea"] = CreateWindowAreaResult(area, display);
        }

        return result;
    }

    private async Task StartScrollingCaptureAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureIdle();
        var (target, region, _, _) = ResolveCaptureTarget(AutomationCaptureRequest.Parse(context.Params));
        await _app.StartAutomationScrollingCaptureAsync(target, region);
    }

    private JsonNode ScrollingStatus()
    {
        var snapshot = _app.GetScrollingSnapshot();
        return new JsonObject
        {
            ["state"] = snapshot.State,
            ["active"] = snapshot.Active,
            ["stopping"] = snapshot.Stopping,
            ["frameCount"] = snapshot.FrameCount,
        };
    }

    private async Task<JsonNode> StopScrollingCaptureAsync()
    {
        var result = await _app.StopAutomationScrollingCaptureAsync();
        return new JsonObject
        {
            ["path"] = result,
        };
    }

    private JsonNode CancelScrollingCapture()
    {
        _app.CancelAutomationScrollingCapture();
        return new JsonObject { ["cancelled"] = true };
    }

    private void EnsureIdle()
    {
        if (_app.GetRecordingSnapshot().Busy)
        {
            throw new AutomationException(AutomationErrorCodes.Busy, "Tiny Clips is already capturing or recording.");
        }
    }

    private AutomationRecordingSnapshot RequireRecording()
    {
        var snapshot = _app.GetRecordingSnapshot();
        if (snapshot.State is not ("recording" or "paused"))
        {
            throw new AutomationException(AutomationErrorCodes.Busy, "No recording is in progress.");
        }

        return snapshot;
    }

    private async Task<JsonNode> StopRecordingAsync()
    {
        RequireRecording();
        await _app.StopRecordingForAutomationAsync();
        return new JsonObject { ["stopped"] = true };
    }

    private async Task<JsonNode> TogglePauseAsync()
    {
        var snapshot = RequireRecording();
        if (snapshot.State == "paused")
        {
            await _app.ResumeRecordingForAutomationAsync();
        }
        else
        {
            await _app.PauseRecordingForAutomationAsync();
        }

        return new JsonObject { ["paused"] = _app.GetRecordingSnapshot().State == "paused" };
    }

    private async Task<JsonNode> RestartRecordingAsync()
    {
        RequireRecording();
        if (!await _app.RestartRecordingForAutomationAsync())
        {
            throw new AutomationException(AutomationErrorCodes.Busy, "This recording cannot be restarted.");
        }

        return new JsonObject { ["restarted"] = true };
    }

    private async Task<JsonNode> DiscardRecordingAsync()
    {
        RequireRecording();
        await _app.DiscardRecordingForAutomationAsync();
        return new JsonObject { ["discarded"] = true };
    }

    // -- Library -----------------------------------------------------------------------------

    private static Task<JsonObject> PreviewAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var library = App.Services.GetRequiredService<IClipLibraryService>();
        var recents = App.Services.GetRequiredService<IRecentCaptureService>().GetRecentCaptures();
        return AutomationLibraryPreview.CreateAsync(context.GetString("path") ?? "", context.GetInt32("maxDimension", 1600),
            library.GetLibraryDirectories(), recents.Select(item => item.Path), cancellationToken);
    }

    private static async Task<JsonNode> ListLibraryAsync(AutomationCommandContext context)
    {
        var library = App.Services.GetRequiredService<IClipLibraryService>();
        var clips = await library.GetClipsAsync().ConfigureAwait(false);
        return AutomationLibraryQuery.Apply(clips.Select(clip => new AutomationLibraryQuery.Item(
            clip.Path, clip.FileName, KindName(clip.Type), clip.CapturedAt, clip.FileSizeBytes)),
            context.Params, library.GetLibraryDirectories());
    }

    private async Task<JsonNode> OpenEditorAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var raw = context.GetString("path") ?? string.Empty;
        JsonObject Result(string path, string editor)
        {
            var result = new JsonObject { ["opened"] = true, ["editor"] = editor };
            if (context.GetString("resultFormat") == "standard") result["path"] = path;
            return result;
        }
        var studio = context.GetBoolean("studio");
        if (studio && ActivatedFile.KindOf(raw) != ActivatedFileKind.StudioVideo)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, "studio=true requires an MP4 or MOV video.");
        }

        if (ActivatedFile.KindOf(raw) == ActivatedFileKind.StudioProject)
        {
            var project = FullPathOrNotFound(raw);
            if (!File.Exists(project))
            {
                throw NotFound();
            }

            var editor = await OnUiAsync(() => _app.OpenEditorForAutomationAsync(project, null));
            return Result(project, editor);
        }

        var (path, type) = ResolveLibraryFile(raw);
        var opened = await OnUiAsync(() => _app.OpenEditorForAutomationAsync(path, type, studio, cancellationToken), cancellationToken);
        return Result(path, opened);
    }

    private JsonNode Reveal(AutomationCommandContext context)
    {
        var (path, _) = ResolveLibraryFile(context.GetString("path"));
        _app.RevealForAutomation(path);
        return new JsonObject { ["revealed"] = true };
    }

    private async Task<JsonNode> CopyAsync(AutomationCommandContext context)
    {
        var (path, type) = ResolveLibraryFile(context.GetString("path"));
        await OnUiAsync(async () =>
        {
            await ClipboardService.CopySavedClipAsync(path, type);
            return true;
        });
        return new JsonObject { ["copied"] = true };
    }

    private async Task<JsonNode> DeleteAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var (path, _) = ResolveLibraryFile(context.GetString("path"));
        cancellationToken.ThrowIfCancellationRequested();
        if (!ShellRecycleBin.MoveFile(path))
        {
            throw new AutomationException(AutomationErrorCodes.Internal, "The capture could not be moved to the Recycle Bin. It may be open in another app.");
        }

        await OnUiAsync(() =>
        {
            App.Services.GetRequiredService<IClipMetadataStore>().Remove(path);
            App.Services.GetRequiredService<IRecentCaptureService>().Remove(path);
            return true;
        });
        return new JsonObject { ["deleted"] = true, ["trashPath"] = null };
    }

    private static async Task<JsonNode> ExportAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var (path, _) = ResolveLibraryFile(context.GetString("path"));
        var storage = App.Services.GetRequiredService<IClipStorageService>();
        var folders = new[] { CaptureType.Screenshot, CaptureType.Video, CaptureType.Gif }
            .Select(storage.OutputDirectory)
            .ToArray();
        var destination = AutomationLibraryExport.DestinationPath(context.GetString("outputPath"), path, folders);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await Task.Run(() => File.Copy(path, destination, overwrite: false), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AutomationException(AutomationErrorCodes.Internal, $"The capture could not be copied: {ex.Message}");
        }

        return new JsonObject { ["path"] = path, ["outputPath"] = destination };
    }

    /// <summary>
    /// Agents may only touch captures Tiny Clips knows about: files directly in a library folder
    /// or in the recent captures list, with a capture file type. Anything else is <c>not_found</c>.
    /// </summary>
    private static (string Path, CaptureType Type) ResolveLibraryFile(string? raw)
    {
        var path = FullPathOrNotFound(raw);
        var type = ClipLibraryService.CaptureTypeFor(path);
        if (!File.Exists(path) || type is null)
        {
            throw NotFound();
        }

        var directory = Path.GetDirectoryName(path);
        var library = App.Services.GetRequiredService<IClipLibraryService>();
        var inLibrary = directory is not null && library.GetLibraryDirectories()
            .Any(d => PathsEqual(d, directory));
        var inRecents = App.Services.GetRequiredService<IRecentCaptureService>().GetRecentCaptures()
            .Any(c => PathsEqual(c.Path, path));
        if (!inLibrary && !inRecents)
        {
            throw NotFound();
        }

        return (path, type.Value);
    }

    private static string FullPathOrNotFound(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, "path is required.");
        }

        try
        {
            return Path.GetFullPath(raw);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw NotFound();
        }
    }

    private static bool PathsEqual(string a, string b)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static AutomationException NotFound() =>
        new(AutomationErrorCodes.NotFound, "That file is not a capture in the Tiny Clips library.");

    internal static string KindName(CaptureType type) => type switch
    {
        CaptureType.Screenshot => "screenshot",
        CaptureType.Video => "video",
        CaptureType.Gif => "gif",
        _ => type.ToString().ToLowerInvariant(),
    };

    // -- Threading ---------------------------------------------------------------------------

    private Task<T> OnUiAsync<T>(Func<T> action, CancellationToken cancellationToken = default) =>
        OnUiAsync(() => Task.FromResult(action()), cancellationToken);

    private Task<T> OnUiAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_dispatcher() is not { } dispatcher)
        {
            throw new AutomationException(AutomationErrorCodes.Internal, "Tiny Clips is still starting.");
        }

        if (dispatcher.HasThreadAccess)
        {
            return action();
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = dispatcher.TryEnqueue(async () =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                completion.TrySetResult(await action());
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
        if (!queued)
        {
            completion.TrySetException(new AutomationException(AutomationErrorCodes.Internal, "Tiny Clips is shutting down."));
        }

        return completion.Task;
    }
}
