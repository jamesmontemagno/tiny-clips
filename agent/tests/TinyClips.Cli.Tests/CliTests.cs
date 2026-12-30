using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;

namespace TinyClips.Cli.Tests;

public class CliTests
{
    private static JsonNode Json(StringWriter writer) => JsonNode.Parse(writer.ToString())!;

    [Theory]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"callout","calloutShape":"oval","text":"Click here","bounds":{"x":10,"y":20,"width":200,"height":40},"points":[{"x":50,"y":100}],"pointerWidth":24,"padding":8}]}""")]
    [InlineData("""{"path":"shot.png","annotations":[{"type":"image","imagePath":"logo.png","bounds":{"x":10,"y":20,"width":200,"height":40},"rotationDegrees":20,"opacity":0.8,"dropShadow":{"enabled":true,"offsetY":-4}}]}""")]
    public async Task ScreenshotAnnotationsAreForwardedOnlyWithEditScope(string parameters)
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["read"];
        var error = new StringWriter();
        Assert.Equal(2, await Cli.RunAsync(["call", "editor.annotate", "--params", parameters],
            app.Environment(new StringWriter(), error, token: "t"), TestContext.Current.CancellationToken));
        Assert.Equal("missing_scope", Json(error)["error"]!["code"]!.GetValue<string>());

        app.Clients["t"] = ["edit"];
        Assert.Equal(0, await Cli.RunAsync(["call", "editor.annotate", "--params", parameters],
            app.Environment(new StringWriter(), new StringWriter(), token: "t"), TestContext.Current.CancellationToken));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(parameters), app.Received[^1]["params"]));
    }

    [Theory]
    [InlineData("capture")]
    [InlineData("editor")]
    [InlineData("recording")]
    [InlineData("studio")]
    [InlineData("library")]
    [InlineData("agents")]
    [InlineData("help")]
    public async Task GuideTopicReachesTheAppWithReadScope(string topic)
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["read"];
        Assert.Equal(0, await Cli.RunAsync(["app.open", "window=guide", $"guideTopic={topic}"],
            app.Environment(new StringWriter(), new StringWriter(), token: "t"),
            TestContext.Current.CancellationToken));
        Assert.Equal("guide", app.Received[^1]["params"]!["window"]!.GetValue<string>());
        Assert.Equal(topic, app.Received[^1]["params"]!["guideTopic"]!.GetValue<string>());
    }

    [Fact]
    public void KeyValueParamsAreTypedByTheContract()
    {
        var list = Cli.BuildParams(Contract.Current.Find("library.list"), ["limit=5", "kind=gif"], null);
        Assert.Equal(5, list["limit"]!.GetValue<int>());
        Assert.Equal("gif", list["kind"]!.GetValue<string>());

        var open = Cli.BuildParams(Contract.Current.Find("editor.open"), ["path=123"], null);
        Assert.Equal("123", open["path"]!.GetValue<string>());

        var openInStudio = Cli.BuildParams(Contract.Current.Find("editor.open"), ["path=My Clip.mp4", "studio=true", "resultFormat=standard"], null);
        Assert.True(openInStudio["studio"]!.GetValue<bool>());
        Assert.Equal("standard", openInStudio["resultFormat"]!.GetValue<string>());
    }

    [Fact]
    public async Task CommandsListsOnlyCommandsForTheCurrentPlatform()
    {
        await using var app = new FakeApp();
        var output = new StringWriter();
        Assert.Equal(0, await Cli.RunAsync(["commands"], app.Environment(output, new StringWriter()), TestContext.Current.CancellationToken));

        var listedCommands = Json(output).AsArray()
            .Select(command => command!["name"]!.GetValue<string>());
        var expectedCommands = Contract.Current.CommandsForPlatform(Contract.CurrentPlatform)
            .Select(command => command.Name);
        Assert.Equal(expectedCommands, listedCommands);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordingDeviceChoicesReachTheAppWithRecordingScopeOnly(bool studio)
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["record"];
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(0, await Cli.RunAsync(
            ["recording.startVideo", "microphone=false", "camera=false", $"studio={studio.ToString().ToLowerInvariant()}"],
            app.Environment(output, error, token: "t"), TestContext.Current.CancellationToken));
        var parameters = app.Received[^1]["params"]!;
        Assert.False(parameters["microphone"]!.GetValue<bool>());
        Assert.False(parameters["camera"]!.GetValue<bool>());
        Assert.Equal(studio, parameters["studio"]!.GetValue<bool>());
    }

    [Fact]
    public async Task PairingSavesATokenAndLaterCommandsUseIt()
    {
        await using var app = new FakeApp();
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(0, await Cli.RunAsync(["pair", "--name", "test agent", "--scopes", "read,capture"], app.Environment(output, error), TestContext.Current.CancellationToken));
        var saved = JsonNode.Parse(File.ReadAllText(app.ConfigPath))!;
        Assert.Equal("tok-p1", saved["token"]!.GetValue<string>());
        Assert.Equal(["read", "capture"], saved["scopes"]!.AsArray().Select(s => s!.GetValue<string>()));

        output = new StringWriter();
        Assert.Equal(0, await Cli.RunAsync(["capture.screenshot", "mode=screen"], app.Environment(output, error), TestContext.Current.CancellationToken));
        Assert.Equal("/tmp/shot-screen.png", Json(output)["path"]!.GetValue<string>());
        Assert.Equal("tok-p1", app.Received[^1]["token"]!.GetValue<string>());

        error = new StringWriter();
        Assert.Equal(2, await Cli.RunAsync(["recording.startVideo"], app.Environment(new StringWriter(), error), TestContext.Current.CancellationToken));
        Assert.Equal("missing_scope", Json(error)["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task PairingDropsTheRetiredUploadScope()
    {
        await using var app = new FakeApp();
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(0, await Cli.RunAsync(["pair", "--scopes", "read,upload"], app.Environment(output, error), TestContext.Current.CancellationToken));
        Assert.Equal(["read"], app.Received[0]["params"]!["scopes"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Contains("upload", error.ToString());

        Assert.Equal(1, await Cli.RunAsync(["pair", "--scopes", "upload"], app.Environment(new StringWriter(), new StringWriter()), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("notifications.status", "read")]
    [InlineData("notifications.requestPermission", "settings")]
    [InlineData("notifications.openSettings", "settings")]
    public async Task NotificationCommandsReachTheAppWithTheRequiredScope(string command, string scope)
    {
        await using var app = new FakeApp();
        app.Clients["t"] = [scope];
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(0, await Cli.RunAsync([command], app.Environment(output, error, token: "t"), TestContext.Current.CancellationToken));
        Assert.Equal(command, Json(output)["command"]!.GetValue<string>());
        Assert.Empty(app.Received[^1]["params"]!.AsObject());
    }

    [Fact]
    public async Task SafeEditorCleanupPreservesPartialResults()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["edit"];
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(0, await Cli.RunAsync(["editor.closeAll"], app.Environment(output, error, token: "t"), TestContext.Current.CancellationToken));
        var result = Json(output);
        Assert.Equal("clean", result["closed"]![0]!.GetValue<string>());
        Assert.Equal("unsavedChanges", result["remaining"]![0]!["reason"]!.GetValue<string>());
        Assert.False(result["remaining"]![0]!["canCloseSafely"]!.GetValue<bool>());
    }

    [Fact]
    public async Task TimelineImportRequiresAndForwardsConcurrencyTokens()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["edit"];
        var (output, error) = (new StringWriter(), new StringWriter());
        var env = app.Environment(output, error, token: "t");
        var path = Path.Combine(Path.GetTempPath(), "Part.mp4");
        string[] args = ["studio.timeline.import", "projectId=p", $"path={path}", "expectedModifiedAt=now", "projectTime=1.5", "mode=file"];
        Assert.NotEqual(0, await Cli.RunAsync(args, env, TestContext.Current.CancellationToken));
        Assert.Empty(app.Received);
        Assert.Equal(0, await Cli.RunAsync([.. args, "expectedRevision=r"], env, TestContext.Current.CancellationToken));
        var parameters = Json(output)["params"]!;
        Assert.Equal(path, (string?)parameters["path"]);
        Assert.Equal("r", (string?)parameters["expectedRevision"]);
        Assert.Equal(1.5, (double?)parameters["projectTime"]);
        Assert.Equal("file", (string?)parameters["mode"]);
    }

    [Fact]
    public async Task MediaAnnotationAddChecksItsContractBeforeSending()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["edit"];
        var (output, error) = (new StringWriter(), new StringWriter());
        var env = app.Environment(output, error, token: "t");
        string[] args = ["studio.annotation.media.add", "projectId=p", "expectedModifiedAt=now", "expectedRevision=r", "clipId=c", "path=/tmp/Clip.mov"];
        Assert.NotEqual(0, await Cli.RunAsync([.. args, "kind=audio"], env, TestContext.Current.CancellationToken));
        Assert.NotEqual(0, await Cli.RunAsync([.. args, "kind=video", "width=0"], env, TestContext.Current.CancellationToken));
        Assert.Empty(app.Received);
        Assert.Equal(0, await Cli.RunAsync([.. args, "kind=video", "width=0.5", "start=1.25", "mediaLoop=true"], env, TestContext.Current.CancellationToken));
        var parameters = Json(output)["params"]!;
        Assert.Equal("video", (string?)parameters["kind"]);
        Assert.Equal(0.5, (double?)parameters["width"]);
        Assert.Equal(1.25, (double?)parameters["start"]);
        Assert.True((bool?)parameters["mediaLoop"]);
    }

    [Fact]
    public async Task ProjectCopyCommandForwardsParameters()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["export"];
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(0, await Cli.RunAsync(
            ["studio.project.saveCopy", "projectId=project", "folderName=Copy"],
            app.Environment(output, error, token: "t"), TestContext.Current.CancellationToken));
        Assert.Equal("studio.project.saveCopy", Json(output)["command"]!.GetValue<string>());
        Assert.Equal("Copy", Json(output)["params"]!["folderName"]!.GetValue<string>());
    }

    [Fact]
    public async Task OpenStudioProjectCommandForwardsId()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["edit"];
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(0, await Cli.RunAsync(
            ["studio.project.open", "projectId=project"],
            app.Environment(output, error, token: "t"), TestContext.Current.CancellationToken));
        Assert.Equal("studio.project.open", Json(output)["command"]!.GetValue<string>());
        Assert.Equal("project", Json(output)["params"]!["projectId"]!.GetValue<string>());
    }

    [Fact]
    public async Task NamedPipeAcceptsSameUserAndCarriesAuthenticatedRequests()
    {
        await using var app = new FakeApp(useNamedPipe: true);
        app.Clients["t"] = ["read"];
        var result = await AutomationClient.SendAsync(
            app.Environment(new StringWriter(), new StringWriter(), token: "t"),
            "app.status", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("app.status", result["command"]!.GetValue<string>());
        Assert.Equal("t", app.Received[^1]["token"]!.GetValue<string>());
    }

    [Fact]
    public void WindowsPipeOwnerMustMatchTheUserRatherThanAGroup()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows SIDs are available only on Windows.");
            return;
        }

        var user = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var otherUser = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        AssertWindowsPipeOwnerChecks(user, otherUser, administrators);
    }

    [SupportedOSPlatform("windows")]
    private static void AssertWindowsPipeOwnerChecks(SecurityIdentifier user, SecurityIdentifier otherUser, SecurityIdentifier administrators)
    {
        AutomationClient.EnsurePipeOwner(user, user);
        Assert.Throws<UnauthorizedAccessException>(() => AutomationClient.EnsurePipeOwner(otherUser, user));
        Assert.Throws<UnauthorizedAccessException>(() => AutomationClient.EnsurePipeOwner(administrators, user));
        Assert.Throws<UnauthorizedAccessException>(() => AutomationClient.EnsurePipeOwner(null, user));
        Assert.Throws<UnauthorizedAccessException>(() => AutomationClient.EnsurePipeOwner(user, null));
    }

    [Fact]
    public async Task WindowsPipeWithGroupOwnerNeverReceivesToken()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows pipe security is available only on Windows.");
            return;
        }

        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User;
        var groupOwner = identity.Owner;
        if (user is null || groupOwner is null || user.Equals(groupOwner))
        {
            Assert.Skip("This token does not have a different default owner SID.");
            return;
        }

        var name = $"tc-test-{Guid.NewGuid():N}";
        var security = new PipeSecurity();
        security.SetOwner(groupOwner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, security);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var read = Task.Run(async () =>
        {
            await pipe.WaitForConnectionAsync(timeout.Token);
            return await pipe.ReadAsync(new byte[512], timeout.Token);
        }, timeout.Token);
        var env = new CliEnvironment
        {
            GetVariable = key => key switch
            {
                "TINYCLIPS_AUTOMATION_ENDPOINT" => $@"\\.\pipe\{name}",
                "TINYCLIPS_TOKEN" => "must-not-be-sent",
                _ => null,
            },
        };

        var error = await Assert.ThrowsAsync<AutomationException>(() =>
            AutomationClient.SendAsync(env, "app.status", cancellationToken: timeout.Token));
        Assert.Equal("not_running", error.Code);
        Assert.Equal(0, await read);
    }

    [Fact]
    public async Task PairAndUnpairSupportAConfigFileInTheCurrentDirectory()
    {
        await using var app = new FakeApp();
        var configPath = $"tinyclips-agent-test-{Guid.NewGuid():N}.json";
        var env = new CliEnvironment
        {
            GetVariable = name => name switch
            {
                "TINYCLIPS_AUTOMATION_ENDPOINT" => app.Endpoint,
                "TINYCLIPS_AGENT_CONFIG" => configPath,
                _ => null,
            },
            Out = new StringWriter(),
            Error = new StringWriter(),
            PollInterval = TimeSpan.FromMilliseconds(5),
            RequestTimeout = TimeSpan.FromSeconds(10),
        };
        try
        {
            Assert.Equal(0, await Cli.RunAsync(["pair"], env, TestContext.Current.CancellationToken));
            Assert.Equal("tok-p1", JsonNode.Parse(File.ReadAllText(configPath))!["token"]!.GetValue<string>());
            Assert.Equal(0, await Cli.RunAsync(["unpair"], env, TestContext.Current.CancellationToken));
            Assert.Null(JsonNode.Parse(File.ReadAllText(configPath))!["token"]);
        }
        finally
        {
            File.Delete(configPath);
        }
    }

    [Fact]
    public async Task StaleDirectSocketFallsBackToStoreSocketButExplicitOverrideDoesNot()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "macOS socket discovery uses Unix domain sockets.");
        var home = Path.Combine("/tmp", $"tc-{Guid.NewGuid():N}"[..11]);
        var direct = Path.Combine(home, "Library", "Application Support", "TinyClips", "automation.sock");
        var store = Path.Combine(home, "Library", "Containers", "com.refractored.tinyclips", "Data", "tinyclips-automation.sock");
        Directory.CreateDirectory(Path.GetDirectoryName(direct)!);
        File.WriteAllText(direct, "stale socket");
        try
        {
            await using var app = new FakeApp(store);
            var output = new StringWriter();
            var env = new CliEnvironment
            {
                GetVariable = name => name == "HOME" ? home : null,
                Out = output,
                Error = new StringWriter(),
                IsWindows = false,
                RequestTimeout = TimeSpan.FromSeconds(10),
            };
            Assert.Equal(0, await Cli.RunAsync(["status"], env, TestContext.Current.CancellationToken));
            Assert.True(Json(output)["automationEnabled"]!.GetValue<bool>());

            var error = new StringWriter();
            var overridden = new CliEnvironment
            {
                GetVariable = name => name switch
                {
                    "HOME" => home,
                    "TINYCLIPS_AUTOMATION_ENDPOINT" => direct,
                    _ => null,
                },
                Out = new StringWriter(),
                Error = error,
                IsWindows = false,
                RequestTimeout = TimeSpan.FromSeconds(10),
            };
            Assert.Equal(2, await Cli.RunAsync(["status"], overridden, TestContext.Current.CancellationToken));
            Assert.Equal("not_running", Json(error)["error"]!["code"]!.GetValue<string>());
            Assert.Single(app.Received);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task ConnectedEndpointClosingAfterRequestDoesNotRetryOnAnotherEndpoint()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "macOS socket discovery uses Unix domain sockets.");
        var home = Path.Combine("/tmp", $"tc-{Guid.NewGuid():N}"[..11]);
        var direct = Path.Combine(home, "Library", "Application Support", "TinyClips", "automation.sock");
        var store = Path.Combine(home, "Library", "Containers", "com.refractored.tinyclips", "Data", "tinyclips-automation.sock");
        try
        {
            await using var first = new FakeApp(direct) { CloseBeforeReply = true };
            await using var second = new FakeApp(store);
            var error = new StringWriter();
            var env = new CliEnvironment
            {
                GetVariable = name => name == "HOME" ? home : null,
                Out = new StringWriter(),
                Error = error,
                IsWindows = false,
                RequestTimeout = TimeSpan.FromSeconds(10),
            };

            Assert.Equal(2, await Cli.RunAsync(["status"], env, TestContext.Current.CancellationToken));
            Assert.Equal("connection", Json(error)["error"]!["code"]!.GetValue<string>());
            Assert.Single(first.Received);
            Assert.Empty(second.Received);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task DeclinedPairingIsAnError()
    {
        await using var app = new FakeApp { Approve = false };
        var error = new StringWriter();
        Assert.Equal(2, await Cli.RunAsync(["pair"], app.Environment(new StringWriter(), error), TestContext.Current.CancellationToken));
        Assert.Contains("approval_denied", error.ToString());
        Assert.False(File.Exists(app.ConfigPath));
    }

    [Fact]
    public async Task CommandsWithoutATokenAreUnauthorized()
    {
        await using var app = new FakeApp();
        var error = new StringWriter();
        Assert.Equal(2, await Cli.RunAsync(["app.status"], app.Environment(new StringWriter(), error), TestContext.Current.CancellationToken));
        Assert.Equal("unauthorized", Json(error)["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task SensitiveCommandsReportApprovalDenied()
    {
        await using var app = new FakeApp { Approve = false };
        app.Clients["t"] = ["delete"];
        var error = new StringWriter();
        Assert.Equal(2, await Cli.RunAsync(["library.delete", "path=/tmp/a.png"], app.Environment(new StringWriter(), error, token: "t"), TestContext.Current.CancellationToken));
        Assert.Equal("approval_denied", Json(error)["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public void RequestDeadlinesDefaultToLongerMediaOperationsAndAllowOverrides()
    {
        var defaults = new CliEnvironment { GetVariable = _ => null };
        Assert.Equal(TimeSpan.FromSeconds(150), defaults.RequestTimeoutFor("app.status"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.export"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.export.audio"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.export.frame"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.highlight.export"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.highlight.set"));
        Assert.Equal(TimeSpan.FromSeconds(150), defaults.RequestTimeoutFor("studio.highlight.list"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.project.saveCopy"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.timeline.import"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.annotation.media.add"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.plan.create"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.plan.segment.import"));
        Assert.Equal(TimeSpan.FromSeconds(150), defaults.RequestTimeoutFor("studio.plan.segment.record"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("editor.trim"));
        Assert.Equal(TimeSpan.FromHours(2), defaults.RequestTimeoutFor("studio.captions.generate"));

        var configured = new CliEnvironment
        {
            GetVariable = name => name == "TINYCLIPS_REQUEST_TIMEOUT_SECONDS" ? "3600" : null,
        };
        Assert.Equal(TimeSpan.FromHours(1), configured.RequestTimeoutFor("app.status"));
        Assert.Equal(TimeSpan.FromHours(1), configured.RequestTimeoutFor("studio.export"));

        var unlimited = new CliEnvironment
        {
            GetVariable = name => name == "TINYCLIPS_REQUEST_TIMEOUT_SECONDS" ? "0" : null,
        };
        Assert.Equal(Timeout.InfiniteTimeSpan, unlimited.RequestTimeoutFor("studio.export"));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("0.0001")]
    [InlineData("4294968")]
    [InlineData("invalid")]
    public void InvalidRequestDeadlineIsReported(string value)
    {
        var env = new CliEnvironment
        {
            GetVariable = name => name == "TINYCLIPS_REQUEST_TIMEOUT_SECONDS" ? value : null,
        };
        var error = Assert.Throws<AutomationException>(() => env.RequestTimeoutFor("studio.export"));
        Assert.Equal("invalid_config", error.Code);
        Assert.Contains("TINYCLIPS_REQUEST_TIMEOUT_SECONDS", error.Message);
    }

    [Fact]
    public async Task MediaRequestOutlivesOrdinaryDeadline()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = new FakeApp
        {
            BeforeReply = async token =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
            },
        };
        app.Clients["t"] = ["export"];
        var env = new CliEnvironment
        {
            GetVariable = name => name switch
            {
                "TINYCLIPS_AUTOMATION_ENDPOINT" => app.Endpoint,
                "TINYCLIPS_TOKEN" => "t",
                _ => null,
            },
            RequestTimeout = TimeSpan.FromMilliseconds(50),
            MediaRequestTimeout = TimeSpan.FromSeconds(5),
        };
        try
        {
            var pending = AutomationClient.SendAsync(env, "studio.export", new JsonObject
            {
                ["projectId"] = "project",
                ["outputPath"] = "output.mp4",
            }, cancellationToken: TestContext.Current.CancellationToken);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await Task.Delay(150, TestContext.Current.CancellationToken);
            Assert.False(pending.IsCompleted);
            release.TrySetResult();
            Assert.Equal("studio.export", (await pending)["command"]!.GetValue<string>());
        }
        finally
        {
            release.TrySetResult();
        }

    }

    [Fact]
    public async Task MediaRequestHonorsCallerCancellationWhileWaiting()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = new FakeApp
        {
            BeforeReply = async token =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            },
        };
        app.Clients["t"] = ["export"];
        var env = app.Environment(new StringWriter(), new StringWriter(), token: "t");
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pending = AutomationClient.SendAsync(env, "studio.export", cancellationToken: cancelled.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            pending);
    }

    [Fact]
    public async Task DisabledAppStillAnswersStatus()
    {
        await using var app = new FakeApp { Enabled = false };
        var output = new StringWriter();
        Assert.Equal(0, await Cli.RunAsync(["status"], app.Environment(output, new StringWriter()), TestContext.Current.CancellationToken));
        Assert.False(Json(output)["automationEnabled"]!.GetValue<bool>());
    }

    [Fact]
    public async Task InvalidParamsAndUnknownCommandsNeverReachTheApp()
    {
        await using var app = new FakeApp();
        Assert.Equal(1, await Cli.RunAsync(["editor.open"], app.Environment(new StringWriter(), new StringWriter()), TestContext.Current.CancellationToken));
        Assert.Equal(1, await Cli.RunAsync(["nope.command"], app.Environment(new StringWriter(), new StringWriter()), TestContext.Current.CancellationToken));
        Assert.Equal(1, await Cli.RunAsync(["call", "app.status", "--params", "{bad"], app.Environment(new StringWriter(), new StringWriter()), TestContext.Current.CancellationToken));
        Assert.Empty(app.Received);
    }

    [Fact]
    public async Task AppNotRunningIsAClearError()
    {
        var error = new StringWriter();
        var env = new CliEnvironment
        {
            GetVariable = name => name == "TINYCLIPS_AUTOMATION_ENDPOINT"
                ? (OperatingSystem.IsWindows() ? @"\\.\pipe\tc-missing" : Path.Combine(Path.GetTempPath(), "tc-missing.sock"))
                : null,
            Out = new StringWriter(),
            Error = error,
        };
        Assert.Equal(2, await Cli.RunAsync(["status"], env, TestContext.Current.CancellationToken));
        Assert.Equal("not_running", Json(error)["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task HelpExitsZero()
    {
        var output = new StringWriter();
        Assert.Equal(0, await Cli.RunAsync(["help"], new CliEnvironment { Out = output }, TestContext.Current.CancellationToken));
        Assert.Contains("tinyclips mcp", output.ToString());
        Assert.Contains("--params '{\"k\":\"v\"}'", output.ToString());
    }

    [Fact]
    public async Task McpOptionsAreValidatedBeforeTheServerStarts()
    {
        foreach (var args in new[]
        {
            new[] { "mcp", "--toolsets", "bogus" }, ["mcp", "--toolsets"], ["mcp", "--skills", "maybe"],
            ["mcp", "--read-only", "sometimes"], ["mcp", "--verbose"], ["mcp", "extra"],
        })
        {
            var error = new StringWriter();
            Assert.Equal(1, await Cli.RunAsync(args, new CliEnvironment { Out = new StringWriter(), Error = error }, TestContext.Current.CancellationToken));
            Assert.Equal("usage", Json(error)["error"]!["code"]!.GetValue<string>());
        }
        var invalidVariable = new CliEnvironment
        {
            GetVariable = name => name == "TINYCLIPS_MCP_TOOLSETS" ? "capture,nope" : null,
            Out = new StringWriter(),
            Error = new StringWriter(),
        };
        Assert.Equal(1, await Cli.RunAsync(["mcp"], invalidVariable, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void McpSettingsDefaultToEverythingAndLetFlagsOverrideTheEnvironment()
    {
        var none = new Dictionary<string, string?>();
        var all = Contract.Current.Toolsets.Select(toolset => toolset.Id).Order().ToArray();
        var defaults = McpSettings.Parse(none, [], new CliEnvironment { GetVariable = _ => null });
        Assert.Equal(all, defaults.Toolsets.Order());
        Assert.False(defaults.ReadOnly);
        Assert.True(defaults.Skills);

        var env = new CliEnvironment
        {
            GetVariable = name => name switch
            {
                "TINYCLIPS_MCP_TOOLSETS" => "library, studio",
                "TINYCLIPS_MCP_READ_ONLY" => "1",
                "TINYCLIPS_MCP_SKILLS" => "off",
                _ => null,
            },
        };
        var fromEnvironment = McpSettings.Parse(none, [], env);
        Assert.Equal(["core", "library", "studio"], fromEnvironment.Toolsets.Order());
        Assert.True(fromEnvironment.ReadOnly);
        Assert.False(fromEnvironment.Skills);
        Assert.Equal(["capture", "core", "editor", "library", "record", "studio"],
            McpSettings.Parse(new Dictionary<string, string?> { ["toolsets"] = "essentials,studio" }, [], env).Toolsets.Order());

        var flags = McpSettings.Parse(new Dictionary<string, string?>
        {
            ["toolsets"] = "all", ["read-only"] = "false", ["skills"] = "on",
        }, [], env);
        Assert.Equal(all, flags.Toolsets.Order());
        Assert.False(flags.ReadOnly);
        Assert.True(flags.Skills);
        Assert.True(McpSettings.Parse(new Dictionary<string, string?> { ["read-only"] = null }, [], new CliEnvironment { GetVariable = _ => null }).ReadOnly);
    }

    [Fact]
    public async Task CommandsListsSchemasForStructuredArguments()
    {
        var output = new StringWriter();
        Assert.Equal(0, await Cli.RunAsync(["commands"], new CliEnvironment { Out = output }, TestContext.Current.CancellationToken));
        var commands = JsonNode.Parse(output.ToString())!.AsArray();
        var screenshot = commands.Single(c => c!["name"]!.GetValue<string>() == "capture.screenshot")!;
        Assert.Equal("object", screenshot["inputSchema"]!["properties"]!["region"]!["type"]!.GetValue<string>());
        Assert.Contains("width", screenshot["inputSchema"]!["properties"]!["region"]!["required"]!
            .AsArray().Select(value => value!.GetValue<string>()));
    }
}
