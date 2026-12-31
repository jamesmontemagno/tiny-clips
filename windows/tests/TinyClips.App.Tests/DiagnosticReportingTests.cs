using System.IO;
using System.Text.Json;
using Sentry;
using TinyClips.App.Settings;

namespace TinyClips.App.Tests;

public sealed class DiagnosticReportingTests
{
    [Fact]
    public void StartupTransactionKeepsRequiredTraceFieldsWithoutPrivateContext()
    {
        var transaction = new SentryTransaction(DiagnosticReporting.StartupTransactionName, "app.startup");
        var traceId = transaction.TraceId.ToString();
        var spanId = transaction.SpanId.ToString();
        transaction.Contexts.OperatingSystem.Name = "Windows";
        transaction.Contexts.OperatingSystem.Version = "11";
        transaction.Contexts.Device.Name = "diagnostic-canary";
        transaction.Contexts.Trace.Description = "diagnostic-canary";
        transaction.SetData("file", "diagnostic-canary");
        transaction.User.Id = "diagnostic-canary";
        transaction.Request.Url = "https://example.test/diagnostic-canary";

        var scrubbed = Assert.IsType<SentryTransaction>(DiagnosticReporting.Scrub(transaction));
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            scrubbed.WriteTo(writer, null);
        }

        using var payload = JsonDocument.Parse(buffer.ToArray());
        var contexts = payload.RootElement.GetProperty("contexts");
        var trace = contexts.GetProperty("trace");
        Assert.Equal(traceId, trace.GetProperty("trace_id").GetString());
        Assert.Equal(spanId, trace.GetProperty("span_id").GetString());
        Assert.Equal("app.startup", trace.GetProperty("op").GetString());
        Assert.Equal("Windows", contexts.GetProperty("os").GetProperty("name").GetString());
        Assert.Equal("11", contexts.GetProperty("os").GetProperty("version").GetString());
        Assert.False(contexts.TryGetProperty("device", out _));
        Assert.DoesNotContain("diagnostic-canary", payload.RootElement.GetRawText());
    }
}
