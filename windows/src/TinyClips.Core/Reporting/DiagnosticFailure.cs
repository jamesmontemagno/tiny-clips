using System.Text.RegularExpressions;
using TinyClips.Core.Capture;

namespace TinyClips.Core.Reporting;

public enum DiagnosticOperation
{
    RecordingStart,
    RecordingFinish,
    StudioExport,
}

public enum DiagnosticStage
{
    Start,
    Writer,
    Finalize,
    StudioProject,
    Render,
    AudioRender,
}

/// <summary>
/// Reports failures the user saw to the app's opt-in diagnostics. A report carries only the
/// operation, the stage and the exception's HRESULT, never its message, a path or any media.
/// </summary>
public static partial class DiagnosticFailure
{
    private const int EAccessDenied = unchecked((int)0x80070005);
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromMinutes(10);
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, DateTimeOffset> LastReports = [];

    // Cancellations, refusals and limits the user is told about are not failures of the app.
    private static readonly HashSet<string> ExpectedTypeNames =
    [
        "FreezeCaptureException",
        "CaptureVisibilityException",
        "GifCapacityException",
        "GifRecordingException",
        "AutomationException",
        "StudioProjectInvalidException",
    ];

    /// <summary>Set by the app while diagnostic reporting is on. Receives the exception and its tags.</summary>
    public static Action<Exception, IReadOnlyDictionary<string, string>>? Reporter { get; set; }

    public static void Report(DiagnosticOperation operation, DiagnosticStage stage, Exception exception)
    {
        if (Reporter is not { } reporter || IsExpected(exception))
        {
            return;
        }

        var tags = Tags(operation, stage, exception);
        if (!ShouldReport(string.Join('|', tags.Values), DateTimeOffset.UtcNow))
        {
            return;
        }

        try
        {
            reporter(exception, tags);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"Could not send a diagnostic report: {ex.GetType().Name}");
        }
    }

    public static bool IsExpected(Exception exception) => exception switch
    {
        OperationCanceledException or UnauthorizedAccessException => true,
        { HResult: EAccessDenied } => true,
        RecordingDeviceStartException { InnerException: { } cause } => IsExpected(cause),
        AggregateException aggregate => aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(IsExpected),
        _ => ExpectedTypeNames.Contains(exception.GetType().Name),
    };

    public static IReadOnlyDictionary<string, string> Tags(DiagnosticOperation operation, DiagnosticStage stage, Exception exception) =>
        new Dictionary<string, string>
        {
            ["operation"] = Name(operation),
            ["stage"] = Name(stage),
            ["error_code"] = $"0x{exception.HResult:X8}",
        };

    /// <summary>Whether a tag may leave the device: only the fixed failure fields.</summary>
    public static bool IsAllowedTag(string key, string? value) => key switch
    {
        "operation" => Enum.GetValues<DiagnosticOperation>().Any(operation => Name(operation) == value),
        "stage" => Enum.GetValues<DiagnosticStage>().Any(stage => Name(stage) == value),
        "error_code" => value is not null && HResultPattern().IsMatch(value),
        _ => false,
    };

    public static bool ShouldReport(string key, DateTimeOffset now)
    {
        lock (Gate)
        {
            if (LastReports.TryGetValue(key, out var last) && now - last < RepeatInterval)
            {
                return false;
            }

            LastReports[key] = now;
            return true;
        }
    }

    private static string Name(DiagnosticOperation operation) => operation switch
    {
        DiagnosticOperation.RecordingStart => "recording_start",
        DiagnosticOperation.RecordingFinish => "recording_finish",
        _ => "studio_export",
    };

    private static string Name(DiagnosticStage stage) => stage switch
    {
        DiagnosticStage.Start => "start",
        DiagnosticStage.Writer => "writer",
        DiagnosticStage.Finalize => "finalize",
        DiagnosticStage.StudioProject => "studio_project",
        DiagnosticStage.Render => "render",
        _ => "audio_render",
    };

    [GeneratedRegex("^0x[0-9A-F]{8}$")]
    private static partial Regex HResultPattern();
}
