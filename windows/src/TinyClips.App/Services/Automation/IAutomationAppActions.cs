using System.Text.Json.Nodes;
using TinyClips.Core.Automation;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Studio;

namespace TinyClips.App;

/// <summary>What the recording UI is doing, as reported by <c>recording.status</c>.</summary>
internal sealed record AutomationRecordingSnapshot(
    string State, bool Busy, CaptureType? Kind, bool Microphone = false, bool Camera = false, AutomationException? Error = null,
    AutomationStudioTake? StudioTake = null);

/// <summary>
/// The take a <c>studio.timeline.record</c> or <c>studio.plan.segment.record</c> recording left. It is
/// always a separate Library draft; <paramref name="Inserted"/> says whether the destination project
/// received its own copy, and for a segment, <paramref name="TakeId"/> is the take it landed as.
/// </summary>
internal sealed record AutomationStudioTake(string TakeProjectId, bool Inserted, string? SegmentId = null, string? TakeId = null);
internal sealed record AutomationScrollingSnapshot(bool Active, bool Stopping, int FrameCount)
{
    /// <summary>The contract's scrolling capture state: idle, capturing, or stopping.</summary>
    public string State => !Active ? "idle" : Stopping ? "stopping" : "capturing";
}

/// <summary>
/// The parts of <see cref="App"/> that agent commands drive. Every member is called on the UI
/// thread by <see cref="AppAutomationCommandHandler"/>.
/// </summary>
internal interface IAutomationAppActions
{
    AutomationRecordingSnapshot GetRecordingSnapshot();

    /// <summary>Opens a window and returns the selected topic for <c>guide</c>, otherwise null.</summary>
    string? OpenAutomationWindow(string window, string? guideTopic);

    /// <summary>The display a screen capture uses when no displayId is given.</summary>
    MonitorInfo? GetPreferredAutomationMonitor();

    /// <summary>
    /// Captures a display (optionally a display-local region) or a window without a picker,
    /// saves it to the library, and returns the saved path and pixel size.
    /// </summary>
    Task<(string Path, int Width, int Height)> CaptureForAutomationAsync(CaptureTarget target, PixelRect? region, CancellationToken cancellationToken);

    /// <summary>Recognizes text in a display, region, or window without a picker or clipboard change.</summary>
    Task<string> RecognizeTextForAutomationAsync(CaptureTarget target, PixelRect? region, CancellationToken cancellationToken);

    /// <summary>Adds a file the agent created to recent captures and shows the saved toast.</summary>
    void RecordAutomationScreenshot(string path);

    /// <summary>Adds a video, GIF, or screenshot the agent created to recent captures and shows the saved toast.</summary>
    void RecordAutomationCapture(string path, CaptureType type);

    /// <summary>Starts a targeted recording without showing the picker or recording setup.</summary>
    Task BeginTargetedAutomationRecordingAsync(
        CaptureType type,
        bool studio,
        CaptureTarget target,
        PixelRect? region,
        VideoRecordingOptions? options = null,
        WindowAreaSelection? windowArea = null,
        MonitorInfo? monitor = null,
        Func<string, Task>? studioDraftCompleted = null,
        Action? validateStudioStart = null);

    Task StartAutomationScrollingCaptureAsync(CaptureTarget target, PixelRect? region);

    AutomationScrollingSnapshot GetScrollingSnapshot();

    Task<string> StopAutomationScrollingCaptureAsync();

    void CancelAutomationScrollingCapture();

    Task StopRecordingForAutomationAsync();

    Task PauseRecordingForAutomationAsync();

    Task ResumeRecordingForAutomationAsync();

    /// <summary>Returns false when there is no recording that can be restarted.</summary>
    Task<bool> RestartRecordingForAutomationAsync();

    Task DiscardRecordingForAutomationAsync();

    /// <summary>Opens a clip or Studio project and returns the editor it opened in.</summary>
    Task<string> OpenEditorForAutomationAsync(string path, CaptureType? type, bool studio = false, CancellationToken cancellationToken = default);

    /// <summary>Lists open screenshot editors for <c>editor.list</c>; frames grabbed from a video are left out.</summary>
    JsonNode ListScreenshotEditorsForAutomation();

    /// <summary>
    /// Closes only screenshot editors that have nothing to save or discard, without asking, for
    /// <c>editor.closeAll</c>. Frames grabbed from a video stay open.
    /// </summary>
    Task<JsonNode> CloseScreenshotEditorsForAutomationAsync(CancellationToken cancellationToken);

    /// <summary>Reads or edits a Studio project, suggests zooms, or exports its current snapshot.</summary>
    Task<JsonNode> ExecuteStudioAutomationCommandAsync(AutomationCommandContext context, CancellationToken cancellationToken);

    Task<JsonNode> ExecuteTimelineCommandAsync(AutomationCommandContext context, CancellationToken cancellationToken);

    (Action ValidateStart, Func<string, Task> Complete) PrepareTimelineRecording(AutomationCommandContext context, CancellationToken cancellationToken);

    /// <summary>The planned segment a <c>studio.plan.segment.record</c> take is for.</summary>
    StudioPlanSegment ReadPlannedSegment(AutomationCommandContext context);

    void RevealForAutomation(string path);

}
