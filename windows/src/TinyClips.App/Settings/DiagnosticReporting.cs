using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using Sentry;
using TinyClips.Core.Reporting;
using Windows.Storage;

namespace TinyClips.App.Settings;

internal static class DiagnosticReporting
{
    private const string PreferenceKey = "SendDiagnosticReports";
    private static volatile bool _isEnabled;
    private static HttpClientHandler? _transportHandler;

    public const string StartupTransactionName = "Tiny Clips Startup";
    private static ITransactionTracer? _startupTransaction;

    public static bool IsEnabled => _isEnabled;

    /// <summary>Times launch until the tray icon can be used. Only the first call starts a measurement.</summary>
    public static void BeginStartup()
    {
        if (_isEnabled && SentrySdk.IsEnabled && _startupTransaction is null)
        {
            _startupTransaction = SentrySdk.StartTransaction(StartupTransactionName, "app.startup");
        }
    }

    public static void FinishStartup(bool isUsable)
    {
        var transaction = _startupTransaction;
        _startupTransaction = null;
        if (isUsable)
        {
            transaction?.Finish();
        }
    }

    public static void Initialize()
    {
        try
        {
            ApplicationData.Current.LocalSettings.Values.TryGetValue(PreferenceKey, out var saved);
            _isEnabled = saved is null or true;
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            Trace.TraceError($"Could not read the diagnostic reporting preference: {ex}");
        }

        if (_isEnabled)
        {
            Start();
        }
    }

    public static bool TrySetEnabled(bool enabled)
    {
        if (enabled == _isEnabled)
        {
            return true;
        }

        try
        {
            ApplicationData.Current.LocalSettings.Values[PreferenceKey] = enabled;
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            Trace.TraceError($"Could not save the diagnostic reporting preference: {ex}");
            return false;
        }

        _isEnabled = enabled;
        if (enabled)
        {
            Start();
        }
        else
        {
            DiagnosticFailure.Reporter = null;
            _startupTransaction = null;
            _transportHandler?.Dispose();
            _transportHandler = null;
            SentrySdk.Close();
        }
        return true;
    }

    private static bool IsSettingsError(Exception ex) =>
        ex is COMException or UnauthorizedAccessException or InvalidOperationException or IOException;

    private static void Start()
    {
        var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false };
        _transportHandler = handler;
        var buildDsn = typeof(DiagnosticReporting).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "TinyClipsSentryDsn")?.Value;
        SentrySdk.Init(options =>
        {
            options.Dsn = Environment.GetEnvironmentVariable("SENTRY_DSN")
                ?? buildDsn
                ?? "https://3539b496241cedb2bba09f9281e73b46@o4512545015726080.ingest.us.sentry.io/4512696998035456";
            options.SendDefaultPii = false;
            options.IsGlobalModeEnabled = true;
            options.CreateHttpMessageHandler = () => handler;
            options.AutoSessionTracking = false;
            options.DisableFileWrite = true;
            options.ShutdownTimeout = TimeSpan.Zero;
            options.SendClientReports = false;
            options.CaptureFailedRequests = false;
            options.DisableDiagnosticSourceIntegration();
            options.DisableSystemDiagnosticsMetricsIntegration();
            options.TracePropagationTargets.Clear();
            options.MaxBreadcrumbs = 0;
            options.SetBeforeBreadcrumb(_ => null);
            options.SetBeforeSendLog(_ => null);
            options.SetBeforeSendMetric(_ => null);
            options.SetBeforeSend(report => _isEnabled ? Scrub(report) : null);
            options.SetBeforeSendTransaction(transaction => _isEnabled ? Scrub(transaction) : null);
#if DEBUG
            options.Environment = Environment.GetEnvironmentVariable("SENTRY_ENVIRONMENT") ?? "development";
            options.TracesSampleRate = 1.0;
#else
            options.Environment = Environment.GetEnvironmentVariable("SENTRY_ENVIRONMENT") ?? "production";
            options.TracesSampleRate = 0.1;
#endif
        });
        DiagnosticFailure.Reporter = static (exception, tags) => SentrySdk.CaptureException(exception, scope =>
        {
            foreach (var (key, value) in tags)
            {
                scope.SetTag(key, value);
            }
        });
    }

    internal static SentryEvent? Scrub(SentryEvent report)
    {
        if (report.SentryExceptions is not { } exceptions)
        {
            return null;
        }

        report.User = new SentryUser();
        report.Request = new SentryRequest();
        report.ServerName = null;
        report.Message = null;
        report.Logger = null;
        report.Modules.Clear();
        report.Contexts = OsContextOnly(report.Contexts);
        KeepAllowedTags(report);
        foreach (var key in report.Extra.Keys.ToArray())
        {
            report.SetExtra(key, null);
        }

        foreach (var exception in exceptions)
        {
            exception.Value = null;
            exception.Module = Path.GetFileName(exception.Module);
            if (exception.Mechanism is { } mechanism)
            {
                mechanism.Description = null;
                mechanism.Data.Clear();
                mechanism.Meta.Clear();
            }
            ScrubStack(exception.Stacktrace);
        }
        foreach (var thread in report.SentryThreads ?? [])
        {
            thread.Name = null;
            ScrubStack(thread.Stacktrace);
        }
        foreach (var image in report.DebugImages ?? [])
        {
            image.CodeFile = Path.GetFileName(image.CodeFile);
            image.DebugFile = Path.GetFileName(image.DebugFile);
        }
        return report;
    }

    internal static SentryTransaction? Scrub(SentryTransaction transaction)
    {
        if (transaction.Operation != "app.startup" || transaction.Name != StartupTransactionName || transaction.Spans.Count != 0)
        {
            return null;
        }

        transaction.User = new SentryUser();
        transaction.Request = new SentryRequest();
        // Sentry rejects transactions without these trace fields. Do not copy arbitrary trace data.
        var contexts = OsContextOnly(transaction.Contexts);
        contexts.Trace.TraceId = transaction.TraceId;
        contexts.Trace.SpanId = transaction.SpanId;
        contexts.Trace.Operation = transaction.Operation;
        transaction.Contexts = contexts;
        foreach (var key in transaction.Tags.Keys.ToArray())
        {
            transaction.UnsetTag(key);
        }
        return transaction;
    }

    private static void KeepAllowedTags(SentryEvent report)
    {
        foreach (var (key, value) in report.Tags.ToArray())
        {
            if (!DiagnosticFailure.IsAllowedTag(key, value))
            {
                report.UnsetTag(key);
            }
        }
    }

    private static SentryContexts OsContextOnly(SentryContexts original)
    {
        var contexts = new SentryContexts();
        contexts.OperatingSystem.Name = original.OperatingSystem.Name;
        contexts.OperatingSystem.Version = original.OperatingSystem.Version;
        return contexts;
    }

    private static void ScrubStack(SentryStackTrace? stack)
    {
        if (stack is null)
        {
            return;
        }
        foreach (var frame in stack.Frames)
        {
            frame.FileName = Path.GetFileName(frame.FileName);
            frame.AbsolutePath = null;
            frame.Package = Path.GetFileName(frame.Package);
            frame.ContextLine = null;
            frame.PreContext.Clear();
            frame.PostContext.Clear();
            frame.Vars.Clear();
        }
    }
}
