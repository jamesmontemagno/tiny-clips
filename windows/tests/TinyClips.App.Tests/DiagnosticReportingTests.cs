using System.IO;
using System.Text.Json;
using Sentry;
using TinyClips.App.Settings;

namespace TinyClips.App.Tests;

public sealed class DiagnosticReportingTests
{
    [Fact]
    public void ErrorKeepsRawWindowsDescriptionWithoutOtherOsContext()
    {
        var report = new SentryEvent
        {
            SentryExceptions = [new Sentry.Protocol.SentryException { Type = "IOException" }],
        };
        report.Contexts.OperatingSystem.RawDescription = "Microsoft Windows 10.0.26100";
        report.Contexts.OperatingSystem.Build = "diagnostic-canary";

        var scrubbed = Assert.IsType<SentryEvent>(DiagnosticReporting.Scrub(report));
        using var payload = Serialize(writer => scrubbed.WriteTo(writer, null));
        var os = payload.RootElement.GetProperty("contexts").GetProperty("os");
        Assert.Equal("Microsoft Windows 10.0.26100", os.GetProperty("raw_description").GetString());
        Assert.False(os.TryGetProperty("build", out _));
    }

    [Fact]
    public void StartupTransactionKeepsRequiredTraceFieldsWithoutPrivateContext()
    {
        var transaction = new SentryTransaction(DiagnosticReporting.StartupTransactionName, "app.startup");
        var traceId = transaction.TraceId.ToString();
        var spanId = transaction.SpanId.ToString();
        transaction.Contexts.OperatingSystem.RawDescription = "Microsoft Windows 10.0.26100";
        transaction.Contexts.Device.Name = "diagnostic-canary";
        transaction.Contexts.Trace.Description = "diagnostic-canary";
        transaction.SetData("file", "diagnostic-canary");
        transaction.User.Id = "diagnostic-canary";
        transaction.Request.Url = "https://example.test/diagnostic-canary";

        var scrubbed = Assert.IsType<SentryTransaction>(DiagnosticReporting.Scrub(transaction));
        using var payload = Serialize(writer => scrubbed.WriteTo(writer, null));
        var contexts = payload.RootElement.GetProperty("contexts");
        var trace = contexts.GetProperty("trace");
        Assert.Equal(traceId, trace.GetProperty("trace_id").GetString());
        Assert.Equal(spanId, trace.GetProperty("span_id").GetString());
        Assert.Equal("app.startup", trace.GetProperty("op").GetString());
        Assert.Equal("Microsoft Windows 10.0.26100", contexts.GetProperty("os").GetProperty("raw_description").GetString());
        Assert.False(contexts.TryGetProperty("device", out _));
        Assert.DoesNotContain("diagnostic-canary", payload.RootElement.GetRawText());
    }

    private static JsonDocument Serialize(Action<Utf8JsonWriter> writeEvent)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writeEvent(writer);
        }

        return JsonDocument.Parse(buffer.ToArray());
    }
}
