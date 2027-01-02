using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol;

namespace TinyClips.Mobile;

internal static class ManagedCrash
{
    internal static SentryOptions Options(string dsn, string release, string os, Version version, Func<bool> enabled)
    {
        var options = new SentryOptions
        {
            Dsn = dsn, Release = release, Environment = "production",
            SendDefaultPii = false, AutoSessionTracking = false, SendClientReports = false,
            DisableFileWrite = true, MaxBreadcrumbs = 0, CaptureFailedRequests = false,
            StackTraceMode = StackTraceMode.Original, AttachStacktrace = false,
            CreateHttpMessageHandler = () => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }
        };
        options.SetBeforeSend((report, hint) =>
        {
            if (!enabled() || hint.Attachments.Count != 0 || report.SentryExceptions?.Any() != true ||
                report.DebugImages?.Any(image => image.Type != "pe_dotnet") == true) return null;

            // Project into a fresh event after SDK enrichment. Never copy the scope, device, thread or source paths.
            var clean = new SentryEvent
            {
                Level = SentryLevel.Fatal, Release = release, Environment = options.Environment,
                SentryExceptions = report.SentryExceptions.Select(error => new SentryException
                {
                    Type = error.Type, Stacktrace = Stack(error.Stacktrace),
                    Mechanism = new Mechanism { Type = "unhandled", Handled = false }
                }).ToArray(),
                // Preserve indices: managed frames refer to these images by relative address mode.
                DebugImages = report.DebugImages?.Select(image => new DebugImage
                {
                    Type = "pe_dotnet", CodeId = image.CodeId, DebugId = image.DebugId,
                    DebugChecksum = image.DebugChecksum, CodeFile = Path.GetFileName(image.CodeFile)
                }).ToList()
            };
            clean.Sdk.Name = "sentry.dotnet";
            clean.Sdk.Version = typeof(SentryEvent).Assembly.GetName().Version!.ToString(3);
            clean.Contexts.OperatingSystem.Name = os;
            clean.Contexts.OperatingSystem.Version = version.ToString();
            return clean;
        });
        return options;
    }

    internal static SentryEvent Create(SentryOptions options, Exception error)
    {
        // Only ask the SDK for managed frames. Never give an event processor Exception.Message, Data or ToString().
        var factory = new SentryStackTraceFactory(options);
        var chain = new List<SentryException>();
        for (Exception? current = error; current != null; current = current.InnerException)
            chain.Add(new SentryException { Type = current.GetType().FullName, Stacktrace = factory.Create(current) });
        chain.Reverse();
        return new SentryEvent { SentryExceptions = chain };
    }

    private static SentryStackTrace? Stack(SentryStackTrace? original)
    {
        if (original == null) return null;
        var trace = new SentryStackTrace();
        foreach (var frame in original.Frames)
            trace.Frames.Add(new SentryStackFrame
            {
                Module = frame.Module, Function = frame.Function, InApp = frame.InApp,
                AddressMode = frame.AddressMode, InstructionAddress = frame.InstructionAddress,
                FunctionId = frame.FunctionId, LineNumber = frame.LineNumber
            });
        return trace;
    }
}
