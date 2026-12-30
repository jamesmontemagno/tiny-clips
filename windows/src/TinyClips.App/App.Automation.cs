using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Settings;
using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Transcription;

namespace TinyClips.App;

/// <summary>Agent control: the pipe server's lifetime, its tray indicator, and the commands it runs.</summary>
public partial class App : IAutomationAppActions
{
    private const string GlyphAgent = "\uE99A";
    private TrayAgentIndicator? _trayAgentIndicator;
    private bool _agentControlWired;
    private AutomationException? _timelineRecordingError;
    private AutomationStudioTake? _timelineRecordingTake;
    // studio.export.start jobs, kept until the app quits.
    private readonly AutomationExportJobs _studioExportJobs = new();

    internal AgentControlService AgentControl => Services.GetRequiredService<AgentControlService>();

    private AgentControlService CreateAgentControlService(IServiceProvider services)
    {
        AgentControlService? created = null;
        var handler = new AppAutomationCommandHandler(this, () => _dispatcher, () => created?.IsEnabled == true);
        created = new AgentControlService(
            services.GetRequiredService<ISettingsService>(),
            handler,
            new AutomationApprovalPrompt(() => _isExiting ? null : _dispatcher));
        return created;
    }

    /// <summary>Startup step: listens for agents when agent control was left on.</summary>
    private void StartAgentControl()
    {
        var service = AgentControl;
        if (!_agentControlWired)
        {
            _agentControlWired = true;
            service.StateChanged += OnAgentControlStateChanged;
        }

        _ = StartAgentControlAsync(service);
    }

    private static async Task StartAgentControlAsync(AgentControlService service)
    {
        try
        {
            await service.StartIfEnabledAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Agent control could not start: {ex}");
        }
    }

    private async Task StopAgentControlForExitAsync()
    {
        try
        {
            await _studioExportJobs.ShutdownAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Studio export cancellation failed during exit: {ex}");
        }

        if (!_agentControlWired)
        {
            return;
        }

        try
        {
            AgentControl.StateChanged -= OnAgentControlStateChanged;
            await AgentControl.ShutdownAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Agent control did not stop cleanly: {ex}");
        }
    }

    private void OnAgentControlStateChanged(object? sender, EventArgs e) =>
        _dispatcher?.TryEnqueue(() =>
        {
            if (_isExiting)
            {
                return;
            }

            UpdateRecordingState();
            RefreshTrayAgentIndicator();
        });

    private static string TrayToolTipWithAgentState(string toolTip) =>
        Services.GetRequiredService<AgentControlService>().IsEnabled ? AppText.Format("MenuAgentStatusTip", toolTip) : toolTip;

    /// <summary>The tray popup's title row, with a button that shows agent control state and toggles it.</summary>
    private Grid BuildTrayHeader(TextBlock title)
    {
        // The pin and preview buttons come and go; a row as tall as they are never changes height.
        var header = new Grid { Margin = title.Margin, ColumnSpacing = 8, MinHeight = TrayPopupFooterButtonSize };
        title.Margin = new Thickness(0);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var titleActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        titleActions.Children.Add(title);
        _pinnedScreenshotsButton = CreatePinnedScreenshotsButton(() => _trayPopup?.Hide());
        _focusScreenshotPreviewButton = CreateScreenshotPreviewButton(() => _trayPopup?.Hide());
        var titleButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleButtons.Children.Add(_pinnedScreenshotsButton);
        titleButtons.Children.Add(_focusScreenshotPreviewButton);
        titleActions.Children.Add(titleButtons);
        header.Children.Add(titleActions);

        var label = new Grid { ColumnSpacing = 6 };
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        label.ColumnDefinitions.Add(new ColumnDefinition());
        label.Children.Add(new FontIcon { Glyph = GlyphAgent, FontFamily = FluentIconFont, FontSize = 14 });
        var labelText = new TextBlock
        {
            Style = ResourceStyle("CaptionTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetColumn(labelText, 1);
        label.Children.Add(labelText);

        var status = new MenuFlyoutItem { IsEnabled = false };
        var toggle = new MenuFlyoutItem();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(toggle, "TrayAgentControlToggleItem");
        toggle.Click += async (_, _) =>
        {
            _trayPopup?.Hide();
            var isFirstEnable = await AgentControl.SetEnabledAsync(!AgentControl.IsEnabled);
            if (isFirstEnable && AgentControl.IsEnabled)
            {
                OpenSettingsWindow(SettingsSectionKind.AgentControl);
            }
        };

        var openSettings = new MenuFlyoutItem
        {
            Text = AppText.Get("MenuAgentSettings"),
            Icon = new FontIcon { Glyph = GlyphSettings, FontFamily = FluentIconFont },
        };
        openSettings.Click += (_, _) =>
        {
            _trayPopup?.Hide();
            OpenSettingsWindow(SettingsSectionKind.AgentControl);
        };

        var flyout = new MenuFlyout();
        flyout.Items.Add(status);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(toggle);
        flyout.Items.Add(openSettings);

        var indicator = new Button
        {
            Content = label,
            Flyout = flyout,
            Style = ResourceStyle("SubtleButtonStyle"),
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(indicator, "TrayAgentControlIndicator");
        Grid.SetColumn(indicator, 1);
        header.Children.Add(indicator);

        _trayAgentIndicator = new TrayAgentIndicator(indicator, label, labelText, status, toggle);
        RefreshTrayAgentIndicator();
        return header;
    }

    private void RefreshTrayAgentIndicator()
    {
        if (_trayAgentIndicator is not { } parts)
        {
            return;
        }

        var enabled = AgentControl.IsEnabled;
        parts.Label.Text = enabled ? AppText.Get("MenuAgentActive") : AppText.Get("MenuAgentInactive");
        parts.Content.Opacity = enabled ? 1.0 : 0.6;
        parts.Status.Text = enabled ? AppText.Get("MenuAgentAllowed") : AppText.Get("MenuAgentDenied");
        parts.Toggle.Text = enabled ? AppText.Get("MenuTurnAgentOff") : AppText.Get("MenuTurnAgentOn");
        parts.Toggle.Icon = new FontIcon { Glyph = enabled ? "\uE711" : GlyphAgent, FontFamily = FluentIconFont };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            parts.Button, enabled ? AppText.Get("MenuAgentOnLabel") : AppText.Get("MenuAgentOffLabel"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(
            parts.Toggle,
            enabled
                ? AppText.Get("MenuTurnAgentOffHint")
                : AppText.Get("MenuTurnAgentOnHint"));
        ToolTipService.SetToolTip(
            parts.Button,
            enabled ? AppText.Get("MenuAgentActiveTip") : AppText.Get("MenuAgentInactiveTip"));
    }

    private sealed record TrayAgentIndicator(
        Button Button,
        Grid Content,
        TextBlock Label,
        MenuFlyoutItem Status,
        MenuFlyoutItem Toggle);

    // -- IAutomationAppActions (UI thread) ----------------------------------------------------

    AutomationRecordingSnapshot IAutomationAppActions.GetRecordingSnapshot()
    {
        var video = Services.GetRequiredService<IVideoRecordingService>();
        var gif = Services.GetRequiredService<IGifRecordingService>();
        if (_cameraTake is { } cameraTake)
        {
            return new(
                !cameraTake.Live ? "countdown" : cameraTake.Recorder.IsPaused ? "paused" : "recording",
                true,
                CaptureType.Video,
                cameraTake.Recorder.HasAudio,
                true);
        }

        var phase = _recording.Phase;
        var kind = _recording.Kind;
        switch (phase)
        {
            case RecordingPhase.Countdown:
                return new("countdown", true, kind);
            case RecordingPhase.Recording or RecordingPhase.Paused when kind == CaptureType.Video && video.IsRecording:
                return new(RecordingLifecycle.ContractState(phase), true, CaptureType.Video,
                    video.IsMicrophoneCapturing,
                    Services.GetRequiredService<IWebcamCaptureService>().IsRunning
                        && _activeVideoRecordingOptions.WebcamEnabled != false);
            case RecordingPhase.Recording or RecordingPhase.Paused when kind == CaptureType.Gif && gif.IsRecording:
                return new(RecordingLifecycle.ContractState(phase), true, CaptureType.Gif);
            case RecordingPhase.Recording or RecordingPhase.Paused or RecordingPhase.Finalizing:
                // Stopping, or a recorder that stopped by itself (a limit or a failure): the take
                // stays busy until OnRecordingEnded handles its result, with or without a
                // processing window.
                return new("processing", true, kind);
        }

        // Studio may still be moving a finished take's files.
        if (_processingIndicator is not null || HasPendingStudioDraftCompletion)
        {
            return new("processing", true, _activeRecordingType);
        }

        // A take that is starting, including a restarted one, reads idle but busy.
        var busy = phase != RecordingPhase.Idle || _captureFlowCts is not null || _scrollingPanel is not null || _isExiting;
        return new("idle", busy, null, Error: _timelineRecordingError, StudioTake: _timelineRecordingTake);
    }

    string? IAutomationAppActions.OpenAutomationWindow(string window, string? guideTopic)
    {
        switch (window)
        {
            case "settings":
                OpenSettingsWindow(section: null);
                break;
            case "library":
                OpenClipsManagerWindow();
                break;
            case "guide":
                OpenGuideWindow();
                var guide = _guideWindow
                    ?? throw new AutomationException(AutomationErrorCodes.Busy, "The Guide could not be opened.");
                if (guideTopic is not null)
                {
                    guide.SelectTopic(guideTopic);
                }
                return guide.SelectedTopic;
            default:
                throw new AutomationException(AutomationErrorCodes.InvalidParams, $"Unknown window {window}.");
        }
        return null;
    }

    MonitorInfo? IAutomationAppActions.GetPreferredAutomationMonitor()
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        var monitors = Services.GetRequiredService<IMonitorService>();
        return ResolvePreferredMonitor(monitors, settings.MultiMonitorCaptureMode)
            ?? monitors.GetMonitorUnderCursor()
            ?? monitors.GetPrimaryMonitor();
    }

    async Task<(string Path, int Width, int Height)> IAutomationAppActions.CaptureForAutomationAsync(
        CaptureTarget target, PixelRect? region, CancellationToken cancellationToken)
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        using var captureWork = BeginAutomationCaptureWork();
        WindowCaptureVisibility.Policy.BeginCapture(settings.IncludeTinyClipsInCapture, IsAnyRecordingActive());
        var frame = await Services.GetRequiredService<IScreenCaptureService>()
            .CaptureAsync(target, region, includeCursor: false, cancellationToken);
        if (settings.ShowBrandingOverlay)
        {
            new BrandingOverlayCompositor().Draw(frame.BgraPixels, frame.Width, frame.Height);
        }

        var path = await SavePersistentScreenshotFrameAsync(
            Services.GetRequiredService<IScreenshotService>(), frame, alreadyBranded: true, cancellationToken);
        var (width, height) = await Task.Run(
            () => ScreenshotBackgroundDecoder.ReadDimensions(path, cancellationToken), cancellationToken);
        ShowSaveToast(path);
        return (path, width, height);
    }

    async Task<string> IAutomationAppActions.RecognizeTextForAutomationAsync(
        CaptureTarget target, PixelRect? region, CancellationToken cancellationToken)
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        using var captureWork = BeginAutomationCaptureWork();
        WindowCaptureVisibility.Policy.BeginCapture(settings.IncludeTinyClipsInCapture, IsAnyRecordingActive());
        return await Services.GetRequiredService<IOcrService>().RecognizeAsync(target, region, cancellationToken);
    }

    void IAutomationAppActions.RecordAutomationScreenshot(string path)
    {
        Services.GetRequiredService<IRecentCaptureService>().Record(path, CaptureType.Screenshot);
        ShowSaveToast(path);
    }

    void IAutomationAppActions.RecordAutomationCapture(string path, CaptureType type)
    {
        Services.GetRequiredService<IRecentCaptureService>().Record(path, type);
        ShowSaveToast(path);
    }

    async Task IAutomationAppActions.BeginTargetedAutomationRecordingAsync(
        CaptureType type,
        bool studio,
        CaptureTarget target,
        PixelRect? region,
        VideoRecordingOptions? options,
        WindowAreaSelection? windowArea,
        MonitorInfo? monitor,
        Func<string, Task>? studioDraftCompleted,
        Action? validateStudioStart)
    {
        VideoRecordingCommand? videoCommand = type == CaptureType.Video
            ? studio ? VideoRecordingCommand.StudioRecording : VideoRecordingCommand.RecordVideo
            : null;
        // A window area keeps the display snapshot it was resolved against, so a display
        // change before the start is rejected instead of recording a shifted region.
        var selection = windowArea is not null && monitor is not null
            ? new TargetSelection(target, region, monitor, WindowArea: windowArea)
            : new TargetSelection(target, region, ResolveMonitorForTarget(target));
        await BeginCaptureAsync(
            type,
            abortIfRecording: true,
            videoCommand: videoCommand,
            automationSelection: selection,
            automationOptions: options,
            studioDraftCompleted: studioDraftCompleted,
            validateStudioStart: validateStudioStart);
    }

    private static void EnsureAutomationDevicePermissions(VideoRecordingOptions options)
    {
        var permissions = Services.GetRequiredService<IMediaDevicePermissionService>();
        AutomationRecordingOptions.EnsureAuthorized(options, Services.GetRequiredService<ICaptureSettings>(),
            permissions.HasMicrophoneAccess, permissions.HasCameraAccess);
    }

    Task IAutomationAppActions.StartAutomationScrollingCaptureAsync(CaptureTarget target, PixelRect? region)
    {
        var settings = Services.GetRequiredService<ICaptureSettings>();
        WindowCaptureVisibility.Policy.BeginCapture(settings.IncludeTinyClipsInCapture, IsAnyRecordingActive());
        var selection = new TargetSelection(target, region, ResolveMonitorForTarget(target));
        return StartScrollingCaptureAsync(
            selection,
            settings,
            wasPickerInitiated: false,
            cancellationToken: CancellationToken.None,
            isAutomation: true);
    }

    AutomationScrollingSnapshot IAutomationAppActions.GetScrollingSnapshot() =>
        new(_scrollingPanel is not null, _scrollingStopping, _scrollingFrameCount);

    Task<string> IAutomationAppActions.StopAutomationScrollingCaptureAsync() =>
        StopAutomationScrollingCaptureAsync();

    void IAutomationAppActions.CancelAutomationScrollingCapture() => CancelAutomationScrollingCapture();

    private async Task<string> StopAutomationScrollingCaptureAsync()
    {
        if (!_scrollingWasAutomation || _scrollingPanel is not { } panel || _scrollingStopping)
        {
            throw new AutomationException(AutomationErrorCodes.Busy, "No automated scrolling capture is active.");
        }

        _scrollingStopping = true;
        panel.MarkFinishing();
        CaptureFlowTrace.Mark("scrolling: automation stop requested");
        var service = Services.GetRequiredService<IScrollingCaptureService>();
        try
        {
            var frame = await service.StopAsync();
            var settings = Services.GetRequiredService<ICaptureSettings>();
            if (settings.ShowBrandingOverlay)
            {
                new BrandingOverlayCompositor().Draw(frame.BgraPixels, frame.Width, frame.Height);
            }

            var path = await SavePersistentScreenshotFrameAsync(
                Services.GetRequiredService<IScreenshotService>(),
                frame,
                alreadyBranded: true);
            FinishScrollingCapture(null);
            ShowSaveToast(path);
            return path;
        }
        catch (Exception ex)
        {
            if (_scrollingPanel is not null)
            {
                FinishScrollingCapture(ex);
            }
            else
            {
                ShowSaveFailureNotification(AppText.Get("NoticeScrollingCapture"));
            }

            throw new AutomationException(AutomationErrorCodes.Internal,
                $"Scrolling capture failed: {ex.Message}");
        }
    }

    private async Task StopAutomationScrollingCaptureFromUiAsync()
    {
        try
        {
            await StopAutomationScrollingCaptureAsync();
        }
        catch (AutomationException ex)
        {
            Debug.WriteLine($"Agent scrolling capture could not be saved: {ex.Message}");
        }
    }

    private void CancelAutomationScrollingCapture()
    {
        if (!_scrollingWasAutomation || _scrollingPanel is null)
        {
            throw new AutomationException(AutomationErrorCodes.Busy, "No automated scrolling capture is active.");
        }

        // Stitching has begun and its file will be saved; cancelling now would race it.
        if (_scrollingStopping)
        {
            throw new AutomationException(AutomationErrorCodes.Busy, "The scrolling capture is stopping and will be saved.");
        }

        Services.GetRequiredService<IScrollingCaptureService>().Cancel();
        FinishScrollingCapture(new PanoramaCaptureException(PanoramaCaptureError.Cancelled));
    }

    Task IAutomationAppActions.StopRecordingForAutomationAsync() => StopActiveRecordingAsync(throwOnFailure: true);

    Task IAutomationAppActions.PauseRecordingForAutomationAsync() => PauseActiveRecordingAsync();

    Task IAutomationAppActions.ResumeRecordingForAutomationAsync() => ResumeActiveRecordingAsync();

    async Task<bool> IAutomationAppActions.RestartRecordingForAutomationAsync()
    {
        if (_activeRecordingSelection is null || _activeRecordingType is null)
        {
            return false;
        }

        await RestartActiveRecordingAsync(throwOnFailure: true);
        return true;
    }

    Task IAutomationAppActions.DiscardRecordingForAutomationAsync() =>
        DiscardActiveRecordingAsync(clearActiveSelection: true, throwOnFailure: true);

    async Task<string> IAutomationAppActions.OpenEditorForAutomationAsync(string path, CaptureType? type, bool studio, CancellationToken cancellationToken)
    {
        switch (type)
        {
            case null:
                if (await OpenStudioProjectFileAsync(path) is { } failure)
                {
                    throw new AutomationException(AutomationErrorCodes.Internal, failure);
                }

                return "studio";
            case CaptureType.Screenshot:
                OpenScreenshotEditor(path, reopenPickerAfterClose: false);
                return "screenshot";
            case CaptureType.Video when studio:
                var result = await StudioWindows().OpenVideoAsync(path, cancellationToken);
                if (result.Window is null)
                {
                    throw new AutomationException(AutomationErrorCodes.Internal, result.Failure ?? "This video could not be opened in Studio.");
                }
                return "studio";
            case CaptureType.Video when TryOpenStudioProjectForVideo(path):
                return "studio";
            case CaptureType.Video:
                OpenTrimmer(path, CaptureType.Video, isRecentCapture: true);
                return "videoTrimmer";
            default:
                OpenTrimmer(path, CaptureType.Gif, isRecentCapture: true);
                return "gifTrimmer";
        }
    }

    async Task<JsonNode> IAutomationAppActions.ExecuteStudioAutomationCommandAsync(
        AutomationCommandContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = Services.GetRequiredService<ICaptureSettings>();
        var store = Services.GetRequiredService<IStudioProjectStore>();
        var commandName = context.Command.Name;
        var parameters = context.Params;
        switch (commandName)
        {
            case "studio.projects.list":
            {
                var limit = parameters["limit"]?.GetValue<int>() ?? 20;
                if (limit is < 1 or > 100)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams, "limit must be from 1 to 100.");
                }

                return StudioProjectAutomationListing.Create(store.ListLibraryProjects(), limit);
            }
            case "studio.project.get":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                return StudioTimelineAutomation.ProjectResult(ReadAutomationProject(projectId, store));
            }
            case "studio.project.saveCopy":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var folderName = RequiredStudioString(parameters, "folderName");
                using var projectUse = store.AcquireProjectUse(projectId);
                _ = ReadAutomationProject(projectId, store);
                if (StudioWindows().FindOpenViewModel(projectId) is { } openEditor
                    && !openEditor.PrepareAutomationProjectCopy())
                {
                    throw new AutomationException(AutomationErrorCodes.Busy, "The Studio project is not ready to save.");
                }

                return await AutomationStudioProjectCopy.SaveAsync(
                    store, projectId, folderName,
                    Services.GetRequiredService<IClipStorageService>().OutputDirectory(CaptureType.Video),
                    cancellationToken);
            }
            case "studio.project.open":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                if (StudioWindows().FindOpenViewModel(projectId) is null)
                {
                    _ = ReadAutomationProject(projectId, store);
                }

                if (OpenStudioWindow(projectId) is null)
                {
                    throw new AutomationException(AutomationErrorCodes.Busy, "The Studio project could not be opened.");
                }

                return new JsonObject { ["projectId"] = projectId, ["opened"] = true };
            }
            case "studio.project.openFolder":
            case "studio.project.delete":
            {
                var id = RequiredStudioString(parameters, "projectId");
                try
                {
                    if (commandName == "studio.project.openFolder")
                    {
                        await StudioWindows().OpenLibraryFolderAsync(id);
                        return new JsonObject { ["projectId"] = id, ["opened"] = true };
                    }
                    if (!await StudioWindows().TryDeleteLibraryProjectAsync(id))
                        throw new AutomationException(AutomationErrorCodes.Busy, "The Studio project is in use.");
                    return new JsonObject { ["projectId"] = id, ["deleted"] = true };
                }
                catch (DirectoryNotFoundException ex)
                {
                    throw new AutomationException(AutomationErrorCodes.NotFound, ex.Message);
                }
                catch (ArgumentException ex)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
                }
            }
            case "studio.project.edit":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var expectedModifiedAt = RequiredStudioString(parameters, "expectedModifiedAt");
                var expectedRevision = RequiredStudioString(parameters, "expectedRevision");
                if (parameters["patch"] is not JsonObject patch || patch.Count == 0)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams, "patch must be a non-empty object.");
                }

                var current = ReadAutomationProject(projectId, store);
                if (current.SchemaVersion >= 2)
                {
                    return await CreateTimelineAutomation().ExecuteAsync(TimelineRequest.From(context), null, cancellationToken);
                }
                if (!string.Equals(AutomationStudioTimeline.ModifiedAt(current), expectedModifiedAt, StringComparison.Ordinal)
                    || !string.Equals(ProjectRevision(current), expectedRevision, StringComparison.Ordinal))
                {
                    throw new AutomationException(AutomationErrorCodes.Conflict,
                        "The Studio project changed since it was read. Get it again before editing.");
                }

                StudioProject updated;
                try
                {
                    updated = StudioTimelineAutomation.PatchProject(current, patch);
                }
                catch (StudioProjectInvalidException ex)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        $"The Studio patch is invalid: {ex.Message}");
                }
                return StudioTimelineAutomation.ProjectResult(ApplyAutomationEdit(projectId, current, updated, store));
            }
            case "studio.style.apply":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var expectedModifiedAt = RequiredStudioString(parameters, "expectedModifiedAt");
                var expectedRevision = RequiredStudioString(parameters, "expectedRevision");
                var styleId = RequiredStudioString(parameters, "styleId");
                var current = ReadAutomationProject(projectId, store);
                if (current.SchemaVersion >= 2)
                {
                    return await CreateTimelineAutomation().ExecuteAsync(TimelineRequest.From(context), null, cancellationToken);
                }
                if (!string.Equals(AutomationStudioTimeline.ModifiedAt(current), expectedModifiedAt, StringComparison.Ordinal)
                    || !string.Equals(ProjectRevision(current), expectedRevision, StringComparison.Ordinal))
                {
                    throw new AutomationException(AutomationErrorCodes.Conflict,
                        "The Studio project changed since it was read. Get it again before editing.");
                }

                var style = AutomationStudioStyles.Require(Services.GetRequiredService<StudioStyleCatalog>(), styleId).Style;
                var outcome = AutomationStudioStyles.Apply(current, style, AutomationStudioStyles.ParseSections(parameters["sections"]));
                var saved = ReferenceEquals(outcome.Project, current) ? current : ApplyAutomationEdit(projectId, current, outcome.Project, store);
                return AutomationStudioStyles.ApplyResult(saved, outcome);
            }
            case "studio.captions.check":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var project = StudioTimelineAutomation.RequireRecording(ReadAutomationProject(projectId, store));
                var findings = StudioCaptionQuality.Check(project.Captions.Cues, project.Sources.Screen.Duration);
                var result = CaptionFindingsNode(findings);
                result["projectId"] = projectId;
                result["cueCount"] = project.Captions.Cues.Length;
                return result;
            }
            case "studio.captions.import":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var timing = AutomationCaptionTiming.Parse(parameters["timing"]);
                var (current, recording) = ReadCheckedRecording(parameters, projectId, store);
                var contents = StudioCaptionFiles.Read(
                    RequiredStudioString(parameters, "text"), timing, StudioTimeMap.FromProject(recording));
                if (contents.Cues.Length == 0)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "No captions could be read from that text.");
                }

                var captions = recording.Captions with { Language = null, Cues = StudioCaptionQuality.InOrder(contents.Cues) };
                var saved = ApplyAutomationEdit(projectId, current, StudioTimelineAutomation.WithRecordingCaptions(current, captions), store);
                return new JsonObject
                {
                    ["project"] = StudioTimelineAutomation.ProjectNode(saved),
                    ["revision"] = ProjectRevision(saved),
                    ["cueCount"] = contents.Cues.Length,
                    ["skipped"] = contents.SkippedBlocks,
                };
            }
            case "studio.captions.fix":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var (current, recording) = ReadCheckedRecording(parameters, projectId, store);
                var duration = recording.Sources.Screen.Duration;
                var fixes = StudioCaptionQuality.Fix(recording.Captions.Cues, duration);
                var saved = fixes.Applied == 0
                    ? current
                    : ApplyAutomationEdit(projectId, current, StudioTimelineAutomation.WithRecordingCaptions(
                        current, recording.Captions with { Cues = fixes.Cues }), store);
                var result = CaptionFindingsNode(StudioCaptionQuality.Check(StudioTimelineAutomation.RequireRecording(saved).Captions.Cues, duration));
                result["project"] = StudioTimelineAutomation.ProjectNode(saved);
                result["revision"] = ProjectRevision(saved);
                result["applied"] = fixes.Applied;
                return result;
            }
            case "studio.captions.models":
            {
                var models = Services.GetRequiredService<StudioCaptionModelStore>();
                var items = new JsonArray();
                foreach (var model in StudioCaptionModels.All)
                {
                    items.Add(new JsonObject
                    {
                        ["id"] = model.Id,
                        ["name"] = model.Name,
                        ["size"] = model.SizeText,
                        ["guidance"] = model.Guidance,
                        ["installed"] = models.IsInstalled(model),
                    });
                }

                return new JsonObject { ["models"] = items, ["selected"] = settings.StudioCaptionModelId };
            }
            case "studio.captions.generate":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var (current, recording) = ReadCheckedRecording(parameters, projectId, store);
                var model = parameters["model"]?.GetValue<string>() is { } modelId
                    ? StudioCaptionModels.Find(modelId)
                        ?? throw new AutomationException(AutomationErrorCodes.InvalidParams, $"There is no speech model called {modelId}.")
                    : StudioCaptionModels.Find(settings.StudioCaptionModelId) ?? StudioCaptionModels.Default;
                var generator = Services.GetRequiredService<IStudioCaptionGenerator>();
                if (!generator.IsModelInstalled(model) && parameters["allowModelDownload"]?.GetValue<bool>() != true)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        $"The {model.Name} model ({model.SizeText}) is not on this computer. Set allowModelDownload to true to download it.");
                }

                StudioGeneratedCaptions heard;
                try
                {
                    var paths = store.GetPaths(recording);
                    if (current.SchemaVersion >= 2)
                        paths = StudioTimelineProjection.PathsForClip(current, paths, current.Timeline!.Clips[0].Id);
                    heard = await generator.GenerateAsync(recording, paths, model, progress: null, cancellationToken);
                }
                catch (StudioCaptionException ex)
                {
                    throw new AutomationException(AutomationErrorCodes.Internal, ex.Message);
                }

                // Nothing heard leaves the captions as they were, as in the editor.
                if (heard.Cues.Length == 0)
                {
                    throw new AutomationException(AutomationErrorCodes.Internal, StudioGeneratedCaptions.NoSpeechMessage);
                }

                // It took a while. The cues are in source time, so an edit made meanwhile is kept: the
                // open editor's, with what is being typed in it, or else the saved project.
                StudioWindows().FindOpenViewModel(projectId)?.CommitCaptionText();
                var latest = ReadAutomationProject(projectId, store);
                var source = StudioTimelineAutomation.RequireRecording(latest);
                if (current.Timeline?.Clips.FirstOrDefault()?.SourceId != latest.Timeline?.Clips.FirstOrDefault()?.SourceId
                    || recording.Sources.Screen.File != source.Sources.Screen.File)
                    throw new AutomationException(AutomationErrorCodes.Conflict, "The recording changed during caption generation.");
                var captions = source.Captions with { Language = heard.Language, Cues = heard.Cues };
                var saved = ApplyAutomationEdit(projectId, latest, StudioTimelineAutomation.WithRecordingCaptions(latest, captions), store);
                return new JsonObject
                {
                    ["project"] = StudioTimelineAutomation.ProjectNode(saved),
                    ["revision"] = ProjectRevision(saved),
                    ["cueCount"] = heard.Cues.Length,
                    ["language"] = heard.Language,
                    ["model"] = model.Id,
                };
            }
            case "studio.captions.export":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var outputPath = Path.GetFullPath(RequiredStudioString(parameters, "outputPath"));
                var outputDirectory = Path.GetFullPath(
                    Services.GetRequiredService<IClipStorageService>().OutputDirectory(CaptureType.Video));
                if (StudioCaptionFiles.GetFormat(outputPath) is not { } format
                    || !string.Equals(Path.GetDirectoryName(outputPath), outputDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "outputPath must be an .srt or .vtt file directly inside the configured video folder.");
                }

                if (!Directory.Exists(outputDirectory))
                {
                    throw new AutomationException(AutomationErrorCodes.Internal,
                        "The configured video-save folder does not exist.");
                }

                StudioWindows().FindOpenViewModel(projectId)?.CommitCaptionText();
                var recording = StudioTimelineAutomation.RequireRecording(ReadAutomationProject(projectId, store));
                var captions = StudioCaptionResolver.Resolve(recording);
                if (captions.Length == 0)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "This video has no captions to export.");
                }

                try
                {
                    StudioCaptionFiles.WriteNewFile(outputPath, StudioCaptionFiles.Write(format, captions));
                }
                catch (IOException) when (File.Exists(outputPath))
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "The export destination already exists; choose a new filename.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new AutomationException(AutomationErrorCodes.Internal, $"Captions could not be written: {ex.Message}");
                }

                return new JsonObject
                {
                    ["projectId"] = projectId,
                    ["path"] = outputPath,
                    ["captionCount"] = captions.Length,
                };
            }
            case "studio.zoom.suggest":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                return StudioTimelineAutomation.SuggestZooms(ReadAutomationProject(projectId, store), store);
            }
            case "studio.export.options":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var project = ReadAutomationProject(projectId, store);
                var choice = ReadStudioExportChoice(parameters, settings);
                var natural = StudioCanvasMath.NaturalSize(project);
                var options = StudioExportPresets.CreateOptions(project, settings.VideoCodec, choice);
                var resolutions = new JsonArray();
                foreach (var option in options.Resolutions)
                {
                    resolutions.Add(new JsonObject
                    {
                        ["id"] = option.Id,
                        ["label"] = option.Label,
                        ["width"] = (int)option.Size.Width,
                        ["height"] = (int)option.Size.Height,
                    });
                }

                var qualities = new JsonArray();
                foreach (var option in options.Qualities)
                {
                    qualities.Add(new JsonObject
                    {
                        ["id"] = option.Id,
                        ["label"] = option.Label,
                        ["videoBitrate"] = option.VideoBitrate,
                        ["estimatedBytes"] = option.EstimatedBytes,
                    });
                }

                return new JsonObject
                {
                    ["projectId"] = projectId,
                    ["resolution"] = StudioExportPresets.Id(options.Choice.Resolution),
                    ["quality"] = StudioExportPresets.Id(options.Choice.Quality),
                    ["width"] = (int)options.Size.Width,
                    ["height"] = (int)options.Size.Height,
                    ["canvasWidth"] = (int)natural.Width,
                    ["canvasHeight"] = (int)natural.Height,
                    ["codec"] = settings.VideoCodec == VideoCodec.Hevc ? "hevc" : "h264",
                    ["resolutions"] = resolutions,
                    ["qualities"] = qualities,
                };
            }
            case "studio.export":
            {
                var export = PrepareStudioAutomationExport(parameters, settings, store);
                using (export.ProjectUse)
                {
                    return await export.RenderAsync(null, cancellationToken);
                }
            }
            case "studio.export.start":
            {
                if (_studioExportJobs.HasRunningJob)
                {
                    throw new AutomationException(AutomationErrorCodes.Busy,
                        "Another Studio export job is running. Wait for it with studio.export.status, or cancel it.");
                }

                var export = PrepareStudioAutomationExport(parameters, settings, store);
                try
                {
                    return _studioExportJobs.Start(export.ProjectId, export.OutputPath, async (progress, token) =>
                    {
                        using (export.ProjectUse)
                        {
                            return await export.RenderAsync(progress, token);
                        }
                    });
                }
                catch
                {
                    export.ProjectUse.Dispose();
                    throw;
                }
            }
            case "studio.export.status":
                return _studioExportJobs.Status(RequiredStudioString(parameters, "jobId"));
            case "studio.export.cancel":
                return _studioExportJobs.Cancel(RequiredStudioString(parameters, "jobId"));
            case "studio.export.audio":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var outputDirectory = Path.GetFullPath(
                    Services.GetRequiredService<IClipStorageService>().OutputDirectory(CaptureType.Video));
                var (outputPath, format) = AutomationStudioAudioExport.Destination(
                    RequiredStudioString(parameters, "outputPath"), outputDirectory);
                var quality = AutomationStudioAudioExport.Quality(parameters, settings.StudioAudioExportQuality);
                if (!Directory.Exists(outputDirectory))
                {
                    throw new AutomationException(AutomationErrorCodes.Internal,
                        "The configured video-save folder does not exist.");
                }

                using var projectUse = store.AcquireProjectUse(projectId);
                var project = ReadAutomationProject(projectId, store);
                var openEditor = StudioWindows().FindOpenViewModel(projectId);
                openEditor?.CommitCaptionText();
                if (openEditor is not null)
                {
                    if (!openEditor.SaveForAutomationExport() || openEditor.Manifest is not { } current)
                    {
                        throw new AutomationException(AutomationErrorCodes.Busy,
                            "The Studio project is not ready to export.");
                    }

                    project = current;
                }

                if (AutomationStudioPlan.IsPlanOnly(project))
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "This project has nothing recorded yet. Record a segment before exporting.");
                }

                // Captions are not heard, so finished captions never stop an audio export.
                AutomationStudioAudioExport.RequireExportable(project, format);
                var paths = store.GetPaths(project);
                try
                {
                    StudioExportTarget.Capture(outputPath).Validate(project, paths, savedProjectFile: null);
                }
                catch (IOException ex)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
                }

                try
                {
                    // Not an export of the project, a capture or a video: no export link, Library
                    // entry, recent capture, toast or video analytics.
                    var exported = await Services.GetRequiredService<IStudioExportService>().ExportAudioAsync(
                        project, paths, outputPath, quality, progress: null, cancellationToken);
                    return AutomationStudioAudioExport.Result(projectId, exported);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (StudioProjectInvalidException ex)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
                }
                catch (Exception) when (File.Exists(outputPath))
                {
                    // The exporter names its file only as its last step, so a file there now is someone else's.
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "The export destination was created by another process; choose a new filename.");
                }
                catch (Exception ex)
                {
                    throw new AutomationException(AutomationErrorCodes.Internal, $"Studio audio export failed: {ex.Message}");
                }
            }
            case "studio.export.frame":
            {
                var projectId = RequiredStudioString(parameters, "projectId");
                var outputDirectory = Path.GetFullPath(
                    Services.GetRequiredService<IClipStorageService>().OutputDirectory(CaptureType.Video));
                var outputPath = AutomationStudioFrameExport.Destination(
                    RequiredStudioString(parameters, "outputPath"), outputDirectory);
                if (!Directory.Exists(outputDirectory))
                {
                    throw new AutomationException(AutomationErrorCodes.Internal,
                        "The configured video-save folder does not exist.");
                }

                using var projectUse = store.AcquireProjectUse(projectId);
                var project = ReadAutomationProject(projectId, store);
                var openEditor = StudioWindows().FindOpenViewModel(projectId);
                openEditor?.CommitCaptionText();
                if (openEditor is not null)
                {
                    if (!openEditor.SaveForAutomationExport() || openEditor.Manifest is not { } current)
                    {
                        throw new AutomationException(AutomationErrorCodes.Busy,
                            "The Studio project is not ready to export.");
                    }

                    project = current;
                }

                if (AutomationStudioPlan.IsPlanOnly(project))
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams,
                        "This project has nothing recorded yet. Record a segment before exporting.");
                }

                var time = AutomationStudioFrameExport.Time(parameters, StudioTimelineProjection.Duration(project));
                if (StudioFinishedCaptionTrack.WouldDrawStale(project))
                    throw new AutomationException(AutomationErrorCodes.Conflict, StudioFinishedCaptionTrack.ReviewMessage);

                var paths = store.GetPaths(project);
                try
                {
                    StudioExportTarget.Capture(outputPath).Validate(project, paths, savedProjectFile: null);
                }
                catch (IOException ex)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
                }

                var temporaryPath = Path.Combine(outputDirectory,
                    $".{Path.GetFileNameWithoutExtension(outputPath)}.{Guid.NewGuid():N}.frame.png");
                try
                {
                    var png = await new TinyClips.Core.Studio.Rendering.StudioExporter().RenderPngAsync(project,
                        project.SchemaVersion >= 2 ? new StudioEvents() : store.LoadEvents(projectId),
                        paths, time, cancellationToken);
                    await File.WriteAllBytesAsync(temporaryPath, png, cancellationToken);
                    try
                    {
                        File.Move(temporaryPath, outputPath, overwrite: false);
                    }
                    catch (IOException) when (File.Exists(outputPath))
                    {
                        throw new AutomationException(AutomationErrorCodes.InvalidParams,
                            "The export destination was created by another process; choose a new filename.");
                    }

                    // Not an export of the project or a capture: no export link, Library entry,
                    // recent capture, toast or analytics.
                    return AutomationStudioFrameExport.Result(projectId, outputPath, time,
                        BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (AutomationException)
                {
                    throw;
                }
                catch (StudioProjectInvalidException ex)
                {
                    throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
                }
                catch (Exception ex)
                {
                    throw new AutomationException(AutomationErrorCodes.Internal, $"Studio frame export failed: {ex.Message}");
                }
                finally
                {
                    try
                    {
                        if (File.Exists(temporaryPath))
                        {
                            File.Delete(temporaryPath);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Debug.WriteLine($"Studio automation frame export could not remove its temporary file: {ex.Message}");
                    }
                }
            }
            case AutomationStudioHighlights.ExportCommand:
                return await ExportStudioHighlightAsync(parameters, settings, store, cancellationToken);
            default:
                throw new AutomationException(AutomationErrorCodes.NotSupported, $"Studio command {commandName} is not supported.");
        }
    }

    // studio.highlight.export: a highlight's range of the finished video as a new MP4 or GIF. Not
    // an export of the project or a capture: no export link, Library entry, toast or analytics.
    private async Task<JsonNode> ExportStudioHighlightAsync(
        JsonObject parameters, ICaptureSettings settings, IStudioProjectStore store, CancellationToken cancellationToken)
    {
        var projectId = RequiredStudioString(parameters, "projectId");
        var highlightId = RequiredStudioString(parameters, "id");
        var segmentId = parameters["segmentId"] is null ? null : RequiredStudioString(parameters, "segmentId");
        var outputDirectory = Path.GetFullPath(
            Services.GetRequiredService<IClipStorageService>().OutputDirectory(CaptureType.Video));
        var (outputPath, isGif) = AutomationStudioHighlights.Destination(
            parameters, RequiredStudioString(parameters, "outputPath"), outputDirectory);
        var choice = isGif ? StudioExportChoice.Default : ReadStudioExportChoice(parameters, settings);
        var limit = AutomationStudioHighlights.GifLimit(parameters);
        if (!Directory.Exists(outputDirectory))
        {
            throw new AutomationException(AutomationErrorCodes.Internal, "The configured video-save folder does not exist.");
        }

        using var projectUse = store.AcquireProjectUse(projectId);
        var project = ReadAutomationProject(projectId, store);
        var openEditor = StudioWindows().FindOpenViewModel(projectId);
        openEditor?.CommitCaptionText();
        if (openEditor is not null)
        {
            if (!openEditor.SaveForAutomationExport() || openEditor.Manifest is not { } current)
            {
                throw new AutomationException(AutomationErrorCodes.Busy, "The Studio project is not ready to export.");
            }

            project = current;
        }

        if (AutomationStudioPlan.IsPlanOnly(project))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams,
                "This project has nothing recorded yet. Record a segment before exporting.");
        }

        var range = AutomationStudioHighlights.ExportRange(project, highlightId, segmentId, isGif);
        var paths = store.GetPaths(project);
        try
        {
            StudioExportTarget.Capture(outputPath).Validate(project, paths, savedProjectFile: null);
        }
        catch (IOException ex)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
        }

        var temporaryPath = Path.Combine(outputDirectory,
            $".{Path.GetFileNameWithoutExtension(outputPath)}.{Guid.NewGuid():N}.highlight{Path.GetExtension(outputPath)}");
        try
        {
            int width, height;
            if (isGif)
            {
                var gif = await AutomationStudioHighlights.RenderGifAsync(project, paths, range, limit, cancellationToken);
                temporaryPath = await gif.SaveNewAsync(temporaryPath, cancellationToken);
                (width, height) = (gif.Width, gif.Height);
            }
            else
            {
                var exported = await new TinyClips.Core.Studio.Rendering.StudioExporter().ExportAsync(project, new StudioEvents(), paths,
                    temporaryPath,
                    new TinyClips.Core.Studio.Rendering.StudioExportOptions(
                        Codec: settings.VideoCodec, Resolution: choice.Resolution, Quality: choice.Quality, Excerpt: range),
                    progress: null, cancellationToken);
                (width, height) = (exported.Width, exported.Height);
            }

            try
            {
                File.Move(temporaryPath, outputPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(outputPath))
            {
                throw new AutomationException(AutomationErrorCodes.InvalidParams,
                    "The export destination was created by another process; choose a new filename.");
            }

            return AutomationStudioHighlights.ExportResult(projectId, outputPath, isGif, range, width, height,
                new FileInfo(outputPath).Length);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AutomationException)
        {
            throw;
        }
        catch (StudioProjectInvalidException ex)
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
        }
        catch (Exception ex)
        {
            throw new AutomationException(AutomationErrorCodes.Internal, $"Studio highlight export failed: {ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Studio automation highlight export could not remove its temporary file: {ex.Message}");
            }
        }
    }

    // The project an edit is to change, when it is still the one the agent read.
    private (StudioProject Manifest, StudioProject Recording) ReadCheckedRecording(
        JsonObject parameters, string projectId, IStudioProjectStore store)
    {
        var expectedModifiedAt = RequiredStudioString(parameters, "expectedModifiedAt");
        var expectedRevision = RequiredStudioString(parameters, "expectedRevision");
        var current = ReadAutomationProject(projectId, store);
        if (!string.Equals(AutomationStudioTimeline.ModifiedAt(current), expectedModifiedAt, StringComparison.Ordinal)
            || !string.Equals(ProjectRevision(current), expectedRevision, StringComparison.Ordinal))
        {
            throw new AutomationException(AutomationErrorCodes.Conflict,
                "The Studio project changed since it was read. Get it again before editing.");
        }

        return (current, StudioTimelineAutomation.RequireRecording(current));
    }

    // Saves an edit: through the undo history of an open editor, and directly otherwise.
    private StudioProject ApplyAutomationEdit(string projectId, StudioProject current, StudioProject updated, IStudioProjectStore store)
    {
        if (StudioWindows().FindOpenViewModel(projectId) is not { } openEditor)
        {
            try
            {
                return store.Save(updated, StudioEditableState.From(current));
            }
            catch (StudioProjectStaleException ex)
            {
                throw new AutomationException(AutomationErrorCodes.Conflict, ex.Message);
            }
        }

        if (!openEditor.ApplyAutomationProject(updated, current.ModifiedAt))
        {
            throw new AutomationException(AutomationErrorCodes.Conflict,
                "The Studio project changed or became unavailable while applying the edit.");
        }

        return store.Load(projectId);
    }

    private static JsonObject CaptionFindingsNode(StudioCaptionFinding[] findings)
    {
        var items = new JsonArray();
        foreach (var finding in findings)
        {
            items.Add(new JsonObject
            {
                ["cue"] = finding.Cue,
                ["kind"] = StudioCaptionQuality.GetKindName(finding.Kind),
                ["canFix"] = finding.CanFix,
            });
        }

        return new JsonObject { ["findings"] = items, ["summary"] = StudioCaptionQuality.GetSummary(findings) };
    }

    private StudioProject ReadAutomationProject(string projectId, IStudioProjectStore store) =>
        StudioTimelineAutomation.ReadProject(projectId, store, StudioWindows().FindOpenViewModel(projectId));

    /// <summary>A Studio export an agent asked for, checked and ready to render.</summary>
    private sealed record StudioAutomationExport(
        string ProjectId,
        string OutputPath,
        IDisposable ProjectUse,
        Func<IProgress<double>?, CancellationToken, Task<JsonObject>> RenderAsync);

    /// <summary>
    /// Makes every check studio.export makes before it renders, so studio.export.start reports
    /// their errors at once. The project stays in use until the render's lease is disposed.
    /// </summary>
    private StudioAutomationExport PrepareStudioAutomationExport(JsonObject parameters, ICaptureSettings settings, IStudioProjectStore store)
    {
        var projectId = RequiredStudioString(parameters, "projectId");
        var choice = ReadStudioExportChoice(parameters, settings);
        var outputPath = Path.GetFullPath(RequiredStudioString(parameters, "outputPath"));
        var outputDirectory = Path.GetFullPath(
            Services.GetRequiredService<IClipStorageService>().OutputDirectory(CaptureType.Video));
        if (!string.Equals(Path.GetExtension(outputPath), ".mp4", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetDirectoryName(outputPath), outputDirectory, StringComparison.OrdinalIgnoreCase))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams,
                "outputPath must be an MP4 directly inside the configured video folder.");
        }

        if (File.Exists(outputPath))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams,
                "The export destination already exists; choose a new filename.");
        }
        if (!Directory.Exists(outputDirectory))
        {
            throw new AutomationException(AutomationErrorCodes.Internal,
                "The configured video-save folder does not exist.");
        }

        var projectUse = store.AcquireProjectUse(projectId);
        try
        {
            var project = ReadAutomationProject(projectId, store);
            var openEditor = StudioWindows().FindOpenViewModel(projectId);
            openEditor?.CommitCaptionText();
            if (openEditor is not null)
            {
                if (!openEditor.SaveForAutomationExport() || openEditor.Manifest is not { } current)
                {
                    throw new AutomationException(AutomationErrorCodes.Busy,
                        "The Studio project is not ready to export.");
                }

                project = current;
            }

            if (AutomationStudioPlan.IsPlanOnly(project))
            {
                throw new AutomationException(AutomationErrorCodes.InvalidParams,
                    "This project has nothing recorded yet. Record a segment before exporting.");
            }

            var step = AutomationStep(project, parameters);
            var movie = step?.Movie ?? project;
            if (StudioFinishedCaptionTrack.WouldDrawStale(movie))
                throw new AutomationException(AutomationErrorCodes.Conflict, StudioFinishedCaptionTrack.ReviewMessage);

            var paths = store.GetPaths(project);
            var target = StudioExportTarget.Capture(outputPath);
            try
            {
                target.Validate(project, paths, savedProjectFile: null);
            }
            catch (IOException ex)
            {
                throw new AutomationException(AutomationErrorCodes.InvalidParams, ex.Message);
            }

            var events = project.SchemaVersion >= 2 ? new StudioEvents() : store.LoadEvents(projectId);
            return new StudioAutomationExport(projectId, outputPath, projectUse,
                (progress, cancellationToken) => RenderStudioAutomationExportAsync(
                    projectId, outputPath, outputDirectory, movie, events, paths, choice, step, settings, store, progress, cancellationToken));
        }
        catch
        {
            projectUse.Dispose();
            throw;
        }
    }

    private async Task<JsonObject> RenderStudioAutomationExportAsync(
        string projectId,
        string outputPath,
        string outputDirectory,
        StudioProject movie,
        StudioEvents events,
        StudioProjectPaths paths,
        StudioExportChoice choice,
        (string SegmentId, string[] NarrationIds, StudioProject Movie)? step,
        ICaptureSettings settings,
        IStudioProjectStore store,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var temporaryPath = Path.Combine(outputDirectory,
            $".{Path.GetFileNameWithoutExtension(outputPath)}.{Guid.NewGuid():N}.export.mp4");
        var codec = settings.VideoCodec;
        try
        {
            await Services.GetRequiredService<IStudioExportService>().ExportAsync(
                movie,
                events,
                paths,
                temporaryPath,
                codec,
                choice,
                progress,
                cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, outputPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(outputPath))
            {
                throw new AutomationException(AutomationErrorCodes.InvalidParams,
                    "The export destination was created by another process; choose a new filename.");
            }

            // A step is not an export of the project's edit (studio-project-format.md section 17.7).
            if (step is null)
            {
                var saved = store.RecordExport(projectId, outputPath);
                StudioWindows().FindOpenViewModel(projectId)?.RefreshExportBookkeeping(saved);
            }
            Services.GetRequiredService<IRecentCaptureService>().Record(outputPath, CaptureType.Video);
            ShowSaveToast(outputPath);
            var natural = StudioCanvasMath.NaturalSize(movie);
            var exported = StudioExportPresets.GetSize(natural, choice.Resolution);
            var result = new JsonObject
            {
                ["projectId"] = projectId,
                ["path"] = outputPath,
                ["resolution"] = StudioExportPresets.Id(StudioExportPresets.Effective(natural, choice.Resolution)),
                ["quality"] = StudioExportPresets.Id(choice.Quality),
                ["width"] = (int)exported.Width,
                ["height"] = (int)exported.Height,
                ["codec"] = codec == VideoCodec.Hevc ? "hevc" : "h264",
            };
            if (step is { } exportedStep)
            {
                result["segmentId"] = exportedStep.SegmentId;
                result["narration"] = new JsonArray(exportedStep.NarrationIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AutomationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AutomationException(AutomationErrorCodes.Internal, $"Studio export failed: {ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Studio automation export could not remove its temporary file: {ex.Message}");
            }
        }
    }

    private static string ProjectRevision(StudioProject project) => AutomationStudioTimeline.Revision(project);

    // What was asked for, and for what was not (left out or null), the choice last made in Export's flyout.
    private static StudioExportChoice ReadStudioExportChoice(JsonObject parameters, ICaptureSettings settings)
    {
        var resolution = settings.StudioExportResolution;
        if (parameters["resolution"] is { } askedResolution
            && !(askedResolution.GetValueKind() == JsonValueKind.String && StudioExportPresets.TryParseResolution(askedResolution.GetValue<string>(), out resolution)))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams,
                $"resolution must be one of: {string.Join(", ", StudioExportPresets.ResolutionIds)}.");
        }

        var quality = settings.StudioExportQuality;
        if (parameters["quality"] is { } askedQuality
            && !(askedQuality.GetValueKind() == JsonValueKind.String && StudioExportPresets.TryParseQuality(askedQuality.GetValue<string>(), out quality)))
        {
            throw new AutomationException(AutomationErrorCodes.InvalidParams,
                $"quality must be one of: {string.Join(", ", StudioExportPresets.QualityIds)}.");
        }

        return new StudioExportChoice(resolution, quality);
    }

    // The movie for studio.export with a segmentId, or null for the whole project.
    private static (string SegmentId, string[] NarrationIds, StudioProject Movie)? AutomationStep(StudioProject project, JsonObject parameters)
    {
        if (!parameters.ContainsKey("segmentId"))
        {
            if (parameters.ContainsKey("captions") || parameters.ContainsKey("includeNarration"))
                throw new AutomationException(AutomationErrorCodes.InvalidParams, "includeNarration and captions are only used with segmentId.");
            return null;
        }

        var segmentId = RequiredStudioString(parameters, "segmentId");
        var found = StudioSegmentExport.Find(project, segmentId)
            ?? throw new AutomationException(AutomationErrorCodes.InvalidParams, "Only an included, recorded segment can be exported on its own.");
        var narration = parameters["includeNarration"]?.GetValue<bool>() == true
            ? found.OverlappingNarration.Select(clip => clip.Id).ToArray()
            : [];
        var movie = StudioSegmentExport.Build(project, segmentId, narration).Project;
        if (parameters["captions"]?.GetValue<bool>() == false)
            movie = StudioFinishedCaptionTrack.OmitForMovie(movie);
        else if (StudioFinishedCaptionTrack.WouldDrawStale(movie))
            throw new AutomationException(AutomationErrorCodes.Conflict,
                "The finished captions were reviewed for the full video, not this step. Export it with captions false, or review the step in Studio.");
        return (segmentId, narration, movie);
    }

    private static string RequiredStudioString(JsonObject parameters, string key) =>
        parameters[key]?.GetValue<string>() is { Length: > 0 } value
            ? value
            : throw new AutomationException(AutomationErrorCodes.InvalidParams, $"{key} is required.");

    private static string FormatStudioTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private StudioTimelineAutomation CreateTimelineAutomation() => new(
        Services.GetRequiredService<IStudioProjectStore>(), StudioWindows().FindOpenViewModel,
        path => AutomationStudioTimeline.ResolveImportPath(path,
            Services.GetRequiredService<IClipLibraryService>().GetLibraryDirectories(),
            Services.GetRequiredService<IRecentCaptureService>().GetRecentCaptures().Select(item => item.Path)),
        request => request.RequireAccess(!_isExiting && AgentControl.IsEnabled, AgentControl.Clients),
        id => Services.GetRequiredService<StudioPlanTemplateStore>().Get(id).Template,
        id => AutomationStudioStyles.Require(Services.GetRequiredService<StudioStyleCatalog>(), id).Style,
        (path, kind) => AutomationStudioAnnotationMedia.ResolvePath(path, kind,
            Services.GetRequiredService<IClipLibraryService>().GetLibraryDirectories(),
            Services.GetRequiredService<IRecentCaptureService>().GetRecentCaptures().Select(item => item.Path)));

    private StudioStyleAutomation CreateStyleAutomation() => new(
        Services.GetRequiredService<IStudioProjectStore>(), Services.GetRequiredService<StudioStyleCatalog>(),
        Services.GetRequiredService<ScreenshotLookCatalog>(), StudioWindows().FindOpenViewModel,
        request => request.RequireAccess(!_isExiting && AgentControl.IsEnabled, AgentControl.Clients));

    private StudioPlanTemplateAutomation CreatePlanTemplateAutomation() => new(
        Services.GetRequiredService<IStudioProjectStore>(), Services.GetRequiredService<StudioPlanTemplateStore>(),
        StudioWindows().FindOpenViewModel,
        () => Services.GetRequiredService<IClipStorageService>().OutputDirectory(CaptureType.Video),
        AppVersionInfo.GetCurrentVersionText(),
        request => request.RequireAccess(!_isExiting && AgentControl.IsEnabled, AgentControl.Clients));

    Task<JsonNode> IAutomationAppActions.ExecuteTimelineCommandAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var request = TimelineRequest.From(context);
        if (StudioStyleAutomation.Handles(request))
            return Task.FromResult(CreateStyleAutomation().Execute(request));
        return StudioPlanTemplateAutomation.Handles(request)
            ? Task.FromResult(CreatePlanTemplateAutomation().Execute(request))
            : CreateTimelineAutomation().ExecuteAsync(request, null, cancellationToken);
    }

    StudioPlanSegment IAutomationAppActions.ReadPlannedSegment(AutomationCommandContext context) =>
        CreateTimelineAutomation().PlannedSegment(TimelineRequest.From(context));

    (Action ValidateStart, Func<string, Task> Complete) IAutomationAppActions.PrepareTimelineRecording(
        AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var request = TimelineRequest.From(context);
        var timeline = CreateTimelineAutomation();
        void ValidateStart() => timeline.ValidateRecordingStart(request, cancellationToken);
        ValidateStart();
        return (ValidateStart, id => CompleteTimelineRecordingAsync(timeline, request, id));
    }

    private async Task CompleteTimelineRecordingAsync(StudioTimelineAutomation timeline, TimelineRequest request, string recordingId)
    {
        string? error = null;
        JsonNode? result = null;
        try
        {
            result = await timeline.ExecuteAsync(request, recordingId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            error = ex is AutomationException failure ? failure.Code : AutomationErrorCodes.Internal;
            _timelineRecordingError = new AutomationException(error,
                $"{ex.Message} The finished take was kept as Studio draft {recordingId}.");
            throw _timelineRecordingError;
        }
        finally
        {
            var segmentId = request.Command == "studio.plan.segment.record" ? request.Parameters["segmentId"]?.GetValue<string>() : null;
            _timelineRecordingTake = new AutomationStudioTake(recordingId, error is null, segmentId,
                segmentId is null ? null : result?["takeId"]?.GetValue<string>());
            AgentControl.AuditLog.Write(new AutomationAuditEntry
            {
                Timestamp = DateTimeOffset.UtcNow, Command = request.Command, ClientId = request.ClientId,
                ClientName = request.ClientName, ErrorCode = error, Outcome = error is null ? "ok" : "error",
            });
        }
    }

    void IAutomationAppActions.RevealForAutomation(string path) => RevealInExplorer(path);


    /// <summary>Brings an agent approval prompt to the front, the way the app's other windows open.</summary>
    internal void ActivateAutomationWindow(Window window) => ActivateWindowToForeground(window);
}
