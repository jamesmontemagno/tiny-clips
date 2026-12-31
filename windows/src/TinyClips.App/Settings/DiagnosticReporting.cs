using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using Sentry;
using Windows.Storage;

namespace TinyClips.App.Settings;

internal static class DiagnosticReporting
{
    private const string PreferenceKey = "SendDiagnosticReports";
    private static volatile bool _isEnabled;
    private static HttpClientHandler? _transportHandler;

    public static bool IsEnabled => _isEnabled;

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
        SentrySdk.Init(options =>
        {
            options.Dsn = Environment.GetEnvironmentVariable("SENTRY_DSN")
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
        if (transaction.Operation != "app.startup" || transaction.Name != "Tiny Clips Startup" || transaction.Spans.Count != 0)
        {
            return null;
        }

        transaction.User = new SentryUser();
        transaction.Request = new SentryRequest();
        transaction.Contexts = OsContextOnly(transaction.Contexts);
        return transaction;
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
