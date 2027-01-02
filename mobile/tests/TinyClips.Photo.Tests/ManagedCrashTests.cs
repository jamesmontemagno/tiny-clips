using System.Text;
using System.Text.Json;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;
using TinyClips.Mobile;

namespace TinyClips.Photo.Tests;

public sealed class ManagedCrashTests
{
    private const string Private = "/private/photos/customer@invalid.test.png";

    private sealed class Transport : ITransport
    {
        public string? Body { get; private set; }
        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken)
        {
            using var stream = new MemoryStream();
            await envelope.SerializeAsync(stream, null, cancellationToken);
            Body = Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    [Fact]
    public async Task EnvelopeKeepsManagedSymbolsButNeverCarriesExceptionTextOrScopeData()
    {
        var transport = new Transport();
        var options = ManagedCrash.Options("https://key@example.invalid/1", "mobile@1+2", "iOS", new(26, 0), () => true);
        options.Transport = transport;
        using var client = new SentryClient(options);
        static void Fail() => throw new IOException(Private, new FormatException(Private));
        var error = Assert.Throws<IOException>(Fail);
        error.Data["OCR"] = Private;
        var crash = ManagedCrash.Create(options, error);
        crash.User.Id = Private;
        crash.User.IpAddress = "192.0.2.1";
        crash.Contexts.Device.Name = Private;
        crash.Request.Url = Private;
        crash.SetExtra("image", Private);
        crash.SetTag("source", Private);
        Assert.NotEqual(SentryId.Empty, client.CaptureEvent(crash));
        await client.FlushAsync(TimeSpan.FromSeconds(2));

        Assert.NotNull(transport.Body);
        Assert.DoesNotContain(Private, transport.Body);
        Assert.DoesNotContain("192.0.2.1", transport.Body);
        var lines = transport.Body.Trim().Split('\n');
        Assert.Equal(3, lines.Length);
        using var document = JsonDocument.Parse(lines[2]);
        var report = document.RootElement;
        Assert.Equal(["os"], report.GetProperty("contexts").EnumerateObject().Select(p => p.Name));
        Assert.False(report.TryGetProperty("user", out _));
        Assert.False(report.TryGetProperty("threads", out _));
        Assert.Equal("sentry.dotnet", report.GetProperty("sdk").GetProperty("name").GetString());
        Assert.True(Version.TryParse(report.GetProperty("sdk").GetProperty("version").GetString(), out _));
        var errors = report.GetProperty("exception").GetProperty("values");
        Assert.Equal("System.FormatException", errors[0].GetProperty("type").GetString());
        Assert.Equal("System.IO.IOException", errors[1].GetProperty("type").GetString());
        var frames = errors[1].GetProperty("stacktrace").GetProperty("frames");
        Assert.Contains(frames.EnumerateArray(), f => f.TryGetProperty("function_id", out _) && f.TryGetProperty("addr_mode", out _));
        Assert.All(frames.EnumerateArray(), f => Assert.False(f.TryGetProperty("filename", out _) || f.TryGetProperty("abs_path", out _)));
        Assert.Contains(report.GetProperty("debug_meta").GetProperty("images").EnumerateArray(), image =>
            image.GetProperty("code_file").GetString() == "TinyClips.Photo.Tests.dll" && image.TryGetProperty("debug_id", out _));
    }

    [Fact]
    public void TurningOffReportingEvenAfterPreparingAReportDropsIt()
    {
        bool enabled = true;
        var options = ManagedCrash.Options("https://key@example.invalid/1", "mobile@1+2", "Android", new(16, 0), () => enabled);
        options.Transport = new Transport();
        using var client = new SentryClient(options);
        var crash = ManagedCrash.Create(options, new IOException(Private));
        enabled = false;
        Assert.Equal(SentryId.Empty, client.CaptureEvent(crash));
    }
}
