using System.Text.Json.Nodes;

namespace TinyClips.Cli.Tests;

public sealed class DiscoveryTests
{
    [Theory]
    [InlineData("{\"ok\":\"true\"}")]
    [InlineData("{\"ok\":false,\"error\":[]}")]
    public async Task MalformedTransportResponsesBecomeProtocolDiagnostics(string response)
    {
        await using var app = new FakeApp { ResponseLine = response };
        var report = await Discovery.DoctorAsync(app.Environment(new StringWriter(), new StringWriter()), null, TestContext.Current.CancellationToken);
        Assert.Equal("protocol", (string?)report["error"]!["code"]);
    }

    [Fact]
    public async Task StoppingAnEstablishedRecordingDoesNotDependOnHello()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["record"];
        Assert.Equal(0, await Cli.RunAsync(["recording.stop"],
            app.Environment(new StringWriter(), new StringWriter(), "t"), TestContext.Current.CancellationToken));
        Assert.Equal("recording.stop", (string?)Assert.Single(app.Received)["command"]);
    }

    [Fact]
    public async Task SupportedCatalogUsesLiveCommandsWithoutChangingOfflineCatalog()
    {
        await using var app = new FakeApp();
        app.Replies["session.hello"] = JsonNode.Parse("""
            {"app":"TinyClips","version":"test","build":"direct","protocolVersion":1,"platform":"windows","automationEnabled":true,"commands":["app.status"]}
            """)!;
        var output = new StringWriter();
        var error = new StringWriter();
        var env = app.Environment(output, error);
        Assert.Equal(0, await Cli.RunAsync(["commands", "--supported"], env, TestContext.Current.CancellationToken));
        Assert.Equal("app.status", (string?)Assert.Single(JsonNode.Parse(output.ToString())!.AsArray())!["name"]);
        Assert.Single(app.Received);
        output.GetStringBuilder().Clear();
        Assert.Equal(0, await Cli.RunAsync(["commands"], env, TestContext.Current.CancellationToken));
        Assert.True(JsonNode.Parse(output.ToString())!.AsArray().Count > 1);
        Assert.Single(app.Received);
    }

    [Fact]
    public async Task OldAppsNeverReceiveNewFiltersButLegacyCallsStillRun()
    {
        await using var app = new FakeApp();
        app.Clients["test-token"] = ["read"];
        app.Replies["session.hello"] = JsonNode.Parse("""
            {"app":"TinyClips","version":"test","build":"direct","protocolVersion":1,"platform":"windows","automationEnabled":true,"commands":["library.list"]}
            """)!;
        var env = app.Environment(new StringWriter(), new StringWriter(), "test-token");
        Assert.Equal(2, await Cli.RunAsync(["library.list", "query=demo"], env, TestContext.Current.CancellationToken));
        Assert.Equal("session.hello", (string?)Assert.Single(app.Received)["command"]);
        Assert.Equal(0, await Cli.RunAsync(["library.list"], env, TestContext.Current.CancellationToken));
        Assert.Equal("library.list", (string?)app.Received[^1]["command"]);
    }

    [Fact]
    public async Task DoctorNeverUsesSavedScopesAsCurrentGrantsOrPrintsTokens()
    {
        await using var app = new FakeApp();
        app.Clients["test-secret"] = ["export"];
        var env = app.Environment(new StringWriter(), new StringWriter(), "test-secret");
        var result = await Discovery.DoctorAsync(env, "library.preview", TestContext.Current.CancellationToken);
        Assert.True((bool)result["ready"]!);
        Assert.Equal("missing_scope", (string?)result["readAccess"]);
        Assert.Equal("unknown", (string?)result["grants"]);
        Assert.DoesNotContain("test-secret", result.ToJsonString());
        Assert.All(app.Received, request => Assert.Contains((string)request["command"]!, new[] { "session.hello", "app.status" }));
        Assert.False((bool)(await Discovery.DoctorAsync(env, null, TestContext.Current.CancellationToken))["ready"]!);
    }

    [Fact]
    public async Task MalformedConfigAndHandshakeHaveExplicitDiagnostics()
    {
        await using var app = new FakeApp();
        File.WriteAllText(app.ConfigPath, "{broken");
        var result = await Discovery.DoctorAsync(app.Environment(new StringWriter(), new StringWriter()), null, TestContext.Current.CancellationToken);
        Assert.Equal("invalid_config", (string?)result["error"]!["code"]);
        Assert.Empty(app.Received);
        app.Replies["session.hello"] = new JsonObject { ["commands"] = "not an array" };
        result = await Discovery.DoctorAsync(app.Environment(new StringWriter(), new StringWriter(), "override"), null, TestContext.Current.CancellationToken);
        Assert.Equal("protocol", (string?)result["error"]!["code"]);
        Assert.DoesNotContain("{broken", result.ToJsonString());
    }
}
