#pragma warning disable MCPEXP005 // The MCP Skills client API is experimental.
using System.IO.Pipelines;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace TinyClips.Cli.Tests;

public class McpServerTests
{
    private static JsonNode Body(CallToolResult result) =>
        JsonNode.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text)!;

    [Fact]
    public async Task GuideToolSelectsATopicWithReadScopeAndRejectsInvalidRequests()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["read"];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var result = await client.CallToolAsync("tinyclips_app_open",
                new Dictionary<string, object?> { ["window"] = "guide", ["guideTopic"] = "studio" },
                cancellationToken: token);
            Assert.False(result.IsError);
            Assert.Equal("studio", app.Received[^1]["params"]!["guideTopic"]!.GetValue<string>());
            var count = app.Received.Count;
            foreach (var window in new[] { "settings", "library" })
            {
                var invalid = await client.CallToolAsync("tinyclips_app_open",
                    new Dictionary<string, object?> { ["window"] = window, ["guideTopic"] = "studio" },
                    cancellationToken: token);
                Assert.True(invalid.IsError);
                Assert.Equal("invalid_params", (string?)Body(invalid)["error"]!["code"]);
            }
            Assert.Equal(count, app.Received.Count);
        });
    }

    [Fact]
    public void OneToolPerCommandPlusStatusDoctorAndPair()
    {
        var tools = McpServer.ListTools();
        var commands = Contract.Current.CommandsForPlatform(Contract.CurrentPlatform).ToArray();
        Assert.Equal(commands.Length + 3, tools.Count);
        var delete = tools.Single(t => t.Name == "tinyclips_library_delete");
        Assert.True(delete.Annotations!.DestructiveHint);
        Assert.Contains("approve", delete.Description);
        Assert.True(tools.Single(t => t.Name == "tinyclips_studio_project_delete").Annotations!.DestructiveHint);
        foreach (var command in commands)
        {
            var tool = tools.Single(t => t.Name == Contract.ToolName(command.Name));
            Assert.True(JsonNode.DeepEquals(Contract.InputSchema(command), JsonNode.Parse(tool.InputSchema.GetRawText())));
            Assert.Equal(command.Title, tool.Title);
            Assert.False(tool.Annotations!.OpenWorldHint);
        }
        Assert.All(tools, tool => Assert.False(string.IsNullOrWhiteSpace(tool.Title)));
        Assert.True(tools.Single(t => t.Name == "tinyclips_library_list").Annotations!.ReadOnlyHint);
        Assert.True(tools.Single(t => t.Name == "tinyclips_library_preview").Annotations!.ReadOnlyHint);
        Assert.False(tools.Single(t => t.Name == "tinyclips_capture_screenshot").Annotations!.ReadOnlyHint);
        Assert.True(tools.Single(t => t.Name == "tinyclips_settings_set").Annotations!.IdempotentHint);
        Assert.Null(tools.Single(t => t.Name == "tinyclips_capture_screenshot").Annotations!.IdempotentHint);
        var pair = tools.Single(t => t.Name == McpServer.PairTool);
        Assert.False(pair.Annotations!.ReadOnlyHint);
        Assert.Equal(Contract.Current.Scopes.Keys.Order(), JsonNode.Parse(pair.InputSchema.GetRawText())!["properties"]!["scopes"]!["items"]!["enum"]!
            .AsArray().Select(scope => (string)scope!).Order());
    }

    [Fact]
    public async Task ToolsetsLimitListedAndCallableToolsAndPrompts()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["read", "capture"];
        var settings = McpSettings.Parse(new Dictionary<string, string?> { ["toolsets"] = "capture" }, [], new CliEnvironment());
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var tools = (await client.ListToolsAsync(new ListToolsRequestParams(), token)).Tools;
            var expected = Contract.Current.CommandsForPlatform(Contract.CurrentPlatform)
                .Where(command => command.Toolset is "core" or "capture")
                .Select(command => Contract.ToolName(command.Name))
                .Concat([McpServer.StatusTool, McpServer.DoctorTool, McpServer.PairTool]);
            Assert.Equal(expected.Order(), tools.Select(tool => tool.Name).Order());
            Assert.Contains("Not enabled: ", client.ServerInstructions);

            var hidden = await Assert.ThrowsAsync<McpProtocolException>(
                async () => await client.CallToolAsync("tinyclips_library_list", cancellationToken: token));
            Assert.Equal(McpErrorCode.InvalidParams, hidden.ErrorCode);
            Assert.Empty(app.Received);
            var screenshot = await client.CallToolAsync("tinyclips_capture_screenshot", cancellationToken: token);
            Assert.False(screenshot.IsError);

            Assert.Equal(["screenshot", "setup"], (await client.ListPromptsAsync(cancellationToken: token)).Select(p => p.Name).Order());
            await Assert.ThrowsAsync<McpProtocolException>(async () => await client.GetPromptAsync("polish-studio-project", cancellationToken: token));
        }, settings);
    }

    [Fact]
    public async Task ReadOnlyModeListsOnlyReadOnlyToolsAndRefusesTheRest()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["read", "capture", "delete"];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var tools = (await client.ListToolsAsync(new ListToolsRequestParams(), token)).Tools;
            Assert.All(tools, tool => Assert.True(tool.Annotations!.ReadOnlyHint));
            Assert.Contains(tools, tool => tool.Name == "tinyclips_library_list");
            Assert.Contains(tools, tool => tool.Name == "tinyclips_library_preview");
            Assert.Contains("Read-only mode", client.ServerInstructions);
            foreach (var name in new[] { "tinyclips_capture_screenshot", "tinyclips_library_delete", McpServer.PairTool })
            {
                Assert.DoesNotContain(tools, tool => tool.Name == name);
                var refused = await Assert.ThrowsAsync<McpProtocolException>(
                    async () => await client.CallToolAsync(name, cancellationToken: token));
                Assert.Equal(McpErrorCode.InvalidParams, refused.ErrorCode);
            }
            Assert.Empty(app.Received);
            Assert.Equal(["find-capture", "setup"], (await client.ListPromptsAsync(cancellationToken: token)).Select(p => p.Name).Order());
        }, McpSettings.Default with { ReadOnly = true });
    }

    [Fact]
    public async Task ServerAdvertisesItselfAndServesSkillsForEnabledToolsets()
    {
        await using var app = new FakeApp();
        var env = app.Environment(new StringWriter(), new StringWriter());
        await WithClientAsync(env, null, async (client, token) =>
        {
            Assert.Equal("Tiny Clips", client.ServerInfo!.Title);
            var icon = Assert.Single(client.ServerInfo.Icons!);
            Assert.StartsWith("data:image/png;base64,", icon.Source);
            Assert.True(McpSkillsClientExtensions.SupportsSkills(client.ServerCapabilities));
            var skills = await client.ListSkillsAsync(cancellationToken: token);
            Assert.Equal(EmbeddedSkills.All.Select(skill => skill.Name), skills.Select(skill => skill.Name).Order());
            Assert.All(skills, skill => Assert.Contains(skill.Uri, client.ServerInstructions));

            var studio = skills.Single(skill => skill.Name == "tinyclips-studio");
            Assert.Equal("skill://tinyclips-studio/SKILL.md", studio.Uri);
            foreach (var file in EmbeddedSkills.Find("tinyclips-studio").Files)
            {
                var read = await client.ReadSkillResourceAsync(studio, $"skill://tinyclips-studio/{file.Path}", cancellationToken: token);
                Assert.Equal(file.Text, Assert.IsType<TextResourceContents>(Assert.Single(read.Contents)).Text);
            }
        });

        var captureOnly = McpSettings.Parse(new Dictionary<string, string?> { ["toolsets"] = "capture" }, [], new CliEnvironment());
        await WithClientAsync(env, null, async (client, token) =>
            Assert.Equal(["tinyclips-capture", "tinyclips-setup"],
                (await client.ListSkillsAsync(cancellationToken: token)).Select(skill => skill.Name).Order()), captureOnly);

        await WithClientAsync(env, null, (client, _) =>
        {
            Assert.False(McpSkillsClientExtensions.SupportsSkills(client.ServerCapabilities));
            Assert.DoesNotContain("skill://", client.ServerInstructions);
            return Task.CompletedTask;
        }, McpSettings.Default with { Skills = false });
    }

    [Fact]
    public async Task PromptsStartWorkflowsWithTheirSkillAttached()
    {
        await using var app = new FakeApp();
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter()), null, async (client, token) =>
        {
            var prompts = await client.ListPromptsAsync(cancellationToken: token);
            Assert.Equal(McpPrompts.All.Select(prompt => prompt.Name).Order(), prompts.Select(prompt => prompt.Name).Order());
            Assert.True(prompts.Single(prompt => prompt.Name == "record-demo").ProtocolPrompt.Arguments!
                .Single(argument => argument.Name == "workflow").Required);

            foreach (var arguments in new Dictionary<string, object?>[] { new(), new() { ["workflow"] = "x", ["extra"] = "y" }, new() { ["workflow"] = 3 } })
            {
                var invalid = await Assert.ThrowsAsync<McpProtocolException>(
                    async () => await client.GetPromptAsync("record-demo", arguments, cancellationToken: token));
                Assert.Equal(McpErrorCode.InvalidParams, invalid.ErrorCode);
            }

            var prompt = await client.GetPromptAsync("record-demo",
                new Dictionary<string, object?> { ["workflow"] = "exporting a GIF", ["format"] = "gif" }, cancellationToken: token);
            Assert.Equal(2, prompt.Messages.Count);
            var task = Assert.IsType<TextContentBlock>(prompt.Messages[0].Content).Text;
            Assert.Contains("gif demo", task);
            Assert.Contains("exporting a GIF", task);
            var skill = Assert.IsType<TextResourceContents>(Assert.IsType<EmbeddedResourceBlock>(prompt.Messages[1].Content).Resource);
            Assert.Equal("skill://tinyclips-record-demo/SKILL.md", skill.Uri);
            Assert.Equal(EmbeddedSkills.Find("tinyclips-record-demo").Markdown, skill.Text);
            Assert.Empty(app.Received);
        });
    }

    [Fact]
    public async Task PairToolSavesTheTokenWithoutReturningItAndReportsProgress()
    {
        await using var app = new FakeApp();
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter()), null, async (client, token) =>
        {
            var before = await client.CallToolAsync("tinyclips_capture_screenshot", cancellationToken: token);
            Assert.Equal("unauthorized", (string?)Body(before)["error"]!["code"]);

            foreach (var scopes in new object[] { Array.Empty<string>(), new[] { "upload" }, new[] { "everything" } })
            {
                var invalid = await client.CallToolAsync(McpServer.PairTool,
                    new Dictionary<string, object?> { ["scopes"] = scopes }, cancellationToken: token);
                Assert.Equal("invalid_params", (string?)Body(invalid)["error"]!["code"]);
            }
            Assert.DoesNotContain(app.Received, request => (string?)request["command"] == "session.pair");

            var updates = new ProgressLog();
            var paired = await client.CallToolAsync(McpServer.PairTool,
                new Dictionary<string, object?> { ["scopes"] = new[] { "read", "capture" } }, updates, cancellationToken: token);
            Assert.False(paired.IsError);
            Assert.True((bool)Body(paired)["paired"]!);
            Assert.StartsWith("tinyclips-test via Tiny Clips MCP on ", (string?)Body(paired)["clientName"]);
            Assert.DoesNotContain("tok-", Assert.IsType<TextContentBlock>(Assert.Single(paired.Content)).Text);
            Assert.Contains("tok-", await File.ReadAllTextAsync(app.ConfigPath, token));
            await updates.WaitForAsync(values => values.Any(value => value.Message!.Contains("Approve")), token);

            var after = await client.CallToolAsync("tinyclips_capture_screenshot", cancellationToken: token);
            Assert.False(after.IsError);
        });
    }

    [Fact]
    public async Task PairToolReportsDenialAndRefusesWhenATokenIsConfigured()
    {
        await using var app = new FakeApp { Approve = false };
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter()), null, async (client, token) =>
        {
            var denied = await client.CallToolAsync(McpServer.PairTool, new Dictionary<string, object?>
            {
                ["scopes"] = new[] { "read" }, ["clientName"] = "Release checklist agent",
            }, cancellationToken: token);
            Assert.Equal("approval_denied", (string?)Body(denied)["error"]!["code"]);
            Assert.Equal("Release checklist agent", (string?)app.Received.Single(r => (string?)r["command"] == "session.pair")["params"]!["clientName"]);
            Assert.False(File.Exists(app.ConfigPath));
        });

        await using var configured = new FakeApp();
        await WithClientAsync(configured.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var refused = await client.CallToolAsync(McpServer.PairTool,
                new Dictionary<string, object?> { ["scopes"] = new[] { "read" } }, cancellationToken: token);
            Assert.Equal("invalid_config", (string?)Body(refused)["error"]!["code"]);
            Assert.Contains("restart the MCP connection", (string?)Body(refused)["error"]!["message"]);
            Assert.Empty(configured.Received);
            Assert.Contains("TINYCLIPS_TOKEN", client.ServerInstructions);
            Assert.DoesNotContain("call tinyclips_pair", client.ServerInstructions);
        });
    }

    [Fact]
    public void DefaultPairingNameFitsTheAppsLimit()
    {
        Assert.Equal("Copilot via Tiny Clips MCP on PC",
            McpServer.DefaultClientName(new Implementation { Name = "copilot", Title = "Copilot", Version = "1" }, "PC"));
        Assert.Equal("MCP agent via Tiny Clips MCP on PC", McpServer.DefaultClientName(null, "PC"));

        var name = McpServer.DefaultClientName(
            new Implementation { Name = "agent", Title = string.Concat(Enumerable.Repeat("😀", 60)), Version = "1" }, new string('m', 60));
        Assert.InRange(name.Length, 90, 100);
        Assert.StartsWith("😀😀", name);
        Assert.Contains("… via Tiny Clips MCP on mmm", name);
        Assert.Equal(name, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(name)));
    }

    [Theory]
    [InlineData("studio", "tinyclips_studio_timeline_record")]
    [InlineData("studio-plan", "tinyclips_studio_plan_segment_record")]
    public void StudioRecordingToolsetsAlsoListTheRecordingLifecycle(string toolset, string recordTool)
    {
        var settings = McpSettings.Parse(new Dictionary<string, string?> { ["toolsets"] = toolset }, [], new CliEnvironment());
        var names = McpServer.ListTools(Contract.CurrentPlatform, settings).Select(tool => tool.Name).ToArray();
        Assert.Contains(recordTool, names);
        Assert.Contains("tinyclips_recording_stop", names);
        Assert.Contains("tinyclips_recording_status", names);
        Assert.DoesNotContain("tinyclips_recording_startVideo", names);
        Assert.True(McpServer.IsEnabled("tinyclips_recording_stop", settings));

        var readOnly = settings with { ReadOnly = true };
        Assert.DoesNotContain("tinyclips_recording_status", McpServer.ListTools(Contract.CurrentPlatform, readOnly).Select(tool => tool.Name));
        Assert.All(McpServer.Companions, pair => Assert.All(pair.Value.Prepend(pair.Key), name => Assert.NotNull(Contract.Current.Find(name))));
    }

    [Fact]
    public async Task ExportRunsAsAnAppJobWithProgressWhenTheClientAsksForIt()
    {
        await using var app = new FakeApp { ExportJobPolls = 3 };
        app.Clients["t"] = ["read", "export"];
        var arguments = new Dictionary<string, object?> { ["projectId"] = "p", ["outputPath"] = "/tmp/out.mp4" };
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var updates = new ProgressLog();
            var exported = await client.CallToolAsync("tinyclips_studio_export", arguments, updates, cancellationToken: token);
            Assert.False(exported.IsError);
            Assert.Equal("/tmp/out.mp4", (string?)Body(exported)["path"]);
            Assert.Contains(app.Received, request => (string?)request["command"] == "studio.export.start");
            Assert.DoesNotContain(app.Received, request => (string?)request["command"] == "studio.export");
            var values = await updates.WaitForAsync(values => values.Count > 0, token);
            Assert.All(values, value => Assert.Equal(1, value.Total));
            Assert.All(values, value => Assert.InRange(value.Progress, 0, 1));
            Assert.Equal(values.Count, values.Select(value => value.Progress).Distinct().Count());

            var plain = await client.CallToolAsync("tinyclips_studio_export", arguments, cancellationToken: token);
            Assert.False(plain.IsError);
            Assert.Equal("studio.export", (string?)app.Received[^1]["command"]);
        });
    }

    [Theory]
    [InlineData("export", true, false)]
    [InlineData("read,export", false, false)]
    [InlineData("read,export", true, true)]
    public async Task ExportKeepsTheOneRequestExportWhenTheAppOrTokenCannotRunJobs(string scopes, bool advertiseJobs, bool jobAlreadyRunning)
    {
        await using var app = new FakeApp { ExportJobPolls = int.MaxValue };
        if (!advertiseJobs) app.Unadvertised.Add("studio.export.start");
        app.Clients["t"] = scopes.Split(',');
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var arguments = new Dictionary<string, object?> { ["projectId"] = "p", ["outputPath"] = "/tmp/out.mp4" };
            if (jobAlreadyRunning)
                Assert.False((await client.CallToolAsync("tinyclips_studio_export_start", arguments, cancellationToken: token)).IsError);
            var result = await client.CallToolAsync("tinyclips_studio_export", arguments, new ProgressLog(), cancellationToken: token);
            Assert.False(result.IsError);
            Assert.Equal("studio.export", (string?)app.Received[^1]["command"]);
            Assert.Equal(jobAlreadyRunning ? 2 : 0, app.Received.Count(request => (string?)request["command"] == "studio.export.start"));
        });
    }

    [Fact]
    public async Task ExportJobFailuresAndCancellationReachTheApp()
    {
        await using var failing = new FakeApp { ExportJobFailure = "export_failed" };
        failing.Clients["t"] = ["read", "export"];
        var arguments = new Dictionary<string, object?> { ["projectId"] = "p", ["outputPath"] = "/tmp/out.mp4" };
        await WithClientAsync(failing.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var failed = await client.CallToolAsync("tinyclips_studio_export", arguments, new ProgressLog(), cancellationToken: token);
            Assert.True(failed.IsError);
            Assert.Equal("export_failed", (string?)Body(failed)["error"]!["code"]);
            Assert.DoesNotContain(failing.Received, request => (string?)request["command"] == "studio.export.cancel");
        });

        await using var invalid = new FakeApp { ExportJobPolls = int.MaxValue };
        invalid.Clients["t"] = ["read", "export"];
        invalid.Replies["studio.export.status"] = JsonValue.Create("not a job")!;
        await WithClientAsync(invalid.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var broken = await client.CallToolAsync("tinyclips_studio_export", arguments, new ProgressLog(), cancellationToken: token);
            Assert.Equal("protocol", (string?)Body(broken)["error"]!["code"]);
            Assert.Equal("studio.export.cancel", (string?)invalid.Received[^1]["command"]);
        });

        await using var app = new FakeApp { ExportJobPolls = int.MaxValue };
        app.Clients["t"] = ["read", "export"];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            using var call = CancellationTokenSource.CreateLinkedTokenSource(token);
            var updates = new ProgressLog();
            var export = client.CallToolAsync("tinyclips_studio_export", arguments, updates, cancellationToken: call.Token).AsTask();
            await updates.WaitForAsync(values => values.Count > 0, token);
            call.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export);
            bool Cancelled()
            {
                lock (app.Received) return app.Received.Any(request => (string?)request["command"] == "studio.export.cancel");
            }
            while (!Cancelled()) await Task.Delay(10, token);
        });
    }

    [Fact]
    public async Task LongMediaCommandsSendHeartbeatsOnlyWhenProgressIsRequested()
    {
        await using var app = new FakeApp { BeforeReply = token => Task.Delay(100, token) };
        app.Clients["t"] = ["edit"];
        var env = new CliEnvironment
        {
            GetVariable = name => name switch
            {
                "TINYCLIPS_AUTOMATION_ENDPOINT" => app.Endpoint,
                "TINYCLIPS_AGENT_CONFIG" => app.ConfigPath,
                "TINYCLIPS_TOKEN" => "t",
                _ => null,
            },
            Out = new StringWriter(),
            Error = new StringWriter(),
            ProgressInterval = TimeSpan.FromMilliseconds(20),
        };
        var arguments = new Dictionary<string, object?> { ["projectId"] = "p", ["expectedModifiedAt"] = "m", ["expectedRevision"] = "r" };
        await WithClientAsync(env, null, async (client, token) =>
        {
            var updates = new ProgressLog();
            var result = await client.CallToolAsync("tinyclips_studio_captions_generate", arguments, updates, cancellationToken: token);
            Assert.False(result.IsError);
            var values = await updates.WaitForAsync(values => values.Count > 0, token);
            Assert.All(values, value => Assert.StartsWith("Waiting for Tiny Clips: ", value.Message));
            Assert.Null(values[0].Total);
        });
    }

    [Fact]
    public void WindowsToolListOmitsMacOnlyNotificationCommands()
    {
        var tools = McpServer.ListTools("windows");
        Assert.DoesNotContain(tools, tool => tool.Name.StartsWith("tinyclips_notifications_", StringComparison.Ordinal));
        Assert.Contains(tools, tool => tool.Name == "tinyclips_editor_list");
        Assert.Contains(tools, tool => tool.Name == "tinyclips_editor_closeAll");
        Assert.Contains(tools, tool => tool.Name == "tinyclips_studio_project_saveCopy");
        Assert.Contains(tools, tool => tool.Name == "tinyclips_app_status");

        var macTools = McpServer.ListTools("macos");
        Assert.Contains(macTools, tool => tool.Name == "tinyclips_notifications_status");
        Assert.Contains(macTools, tool => tool.Name == "tinyclips_notifications_requestPermission");
        Assert.Contains(macTools, tool => tool.Name == "tinyclips_notifications_openSettings");
        Assert.Contains(macTools, tool => tool.Name == "tinyclips_editor_list");
        Assert.Contains(macTools, tool => tool.Name == "tinyclips_editor_closeAll");
        Assert.Contains(macTools, tool => tool.Name == "tinyclips_studio_project_saveCopy");
    }

    [Fact]
    public async Task ScreenshotAnnotationsRequireEditAndForwardCalloutAndImageGeometry()
    {
        await using var app = new FakeApp();
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var arguments = new Dictionary<string, object?>
            {
                ["path"] = "shot.png",
                ["annotations"] = new object[]
                {
                    new
                    {
                        type = "callout",
                        calloutShape = "thought",
                        text = "Click here",
                        bounds = new { x = 10, y = 20, width = 200, height = 40 },
                        points = new[] { new { x = 50, y = 100 } },
                        pointerWidth = 24,
                    },
                    new
                    {
                        type = "image", imagePath = "logo.png", rotationDegrees = -30, cornerRadius = 6, opacity = .8,
                        bounds = new { x = 15, y = 40, width = 120, height = 96 },
                        dropShadow = new { enabled = true, opacity = 0.35, offsetX = -8 },
                    },
                },
            };
            app.Clients["t"] = ["read"];
            var denied = await client.CallToolAsync("tinyclips_editor_annotate", arguments, cancellationToken: token);
            Assert.True(denied.IsError);
            Assert.Equal("missing_scope", (string?)Body(denied)["error"]!["code"]);
            app.Clients["t"] = ["edit"];
            var accepted = await client.CallToolAsync("tinyclips_editor_annotate", arguments, cancellationToken: token);
            Assert.False(accepted.IsError);
            var annotation = app.Received[^1]["params"]!["annotations"]![0]!;
            Assert.Equal("callout", (string?)annotation["type"]);
            Assert.Equal("thought", (string?)annotation["calloutShape"]);
            Assert.Equal(50, (int?)annotation["points"]![0]!["x"]);
            Assert.Equal(24, (int?)annotation["pointerWidth"]);
            var image = app.Received[^1]["params"]!["annotations"]![1]!;
            Assert.Equal("logo.png", (string?)image["imagePath"]);
            Assert.Equal(.8, (double?)image["opacity"]);
            Assert.Equal(.35, (double?)image["dropShadow"]!["opacity"]);
            Assert.Equal(-30, (int?)image["rotationDegrees"]);
            Assert.Equal(-8, (int?)image["dropShadow"]!["offsetX"]);
        });
    }

    [Fact]
    public async Task TimelineRecordingRequiresRecordAndEditAndForwardsTarget()
    {
        var commands = new[] { "audio", "get", "import", "insert", "move", "record", "remove", "split", "transition", "trim" };
        foreach (var platform in new[] { "macos", "windows" })
        {
            const string prefix = "tinyclips_studio_timeline_";
            var tools = McpServer.ListTools(platform).Where(t => t.Name.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            Assert.Equal(commands, tools.Select(t => t.Name[prefix.Length..]).Order(StringComparer.Ordinal));
            Assert.False(tools.Single(t => t.Name == prefix + "remove").Annotations!.DestructiveHint);
        }
        await using var app = new FakeApp();
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var args = new Dictionary<string, object?>
            {
                ["projectId"] = "p", ["expectedModifiedAt"] = "now", ["expectedRevision"] = "rev",
                ["projectTime"] = 2.5, ["microphone"] = false, ["camera"] = false, ["mode"] = "screen"
            };
            foreach (var scope in new[] { "edit", "record" })
            {
                app.Clients["t"] = [scope];
                var denied = await client.CallToolAsync("tinyclips_studio_timeline_record", args, cancellationToken: token);
                Assert.True(denied.IsError);
                Assert.Equal("missing_scope", (string?)Body(denied)["error"]!["code"]);
            }
            app.Clients["t"] = ["edit", "record"];
            var accepted = await client.CallToolAsync("tinyclips_studio_timeline_record", args, cancellationToken: token);
            Assert.False(accepted.IsError);
            Assert.Equal(2.5, (double?)Body(accepted)["params"]!["projectTime"]);
            Assert.False((bool?)Body(accepted)["params"]!["camera"]);
        });
    }

    [Fact]
    public async Task ProjectCopyToolForwardsArgumentsAndRequiresExportScope()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var app = new FakeApp();
        app.Clients["t"] = ["export"];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var args = new Dictionary<string, object?> { ["projectId"] = "project", ["folderName"] = "Copy" };
            var result = await client.CallToolAsync("tinyclips_studio_project_saveCopy", args, cancellationToken: token);
            Assert.False(result.IsError);
            Assert.Equal("studio.project.saveCopy", (string?)Body(result)["command"]);
            Assert.Equal("Copy", (string?)Body(result)["params"]!["folderName"]);
            app.Clients["t"] = ["edit"];
            var denied = await client.CallToolAsync("tinyclips_studio_project_saveCopy", args, cancellationToken: token);
            Assert.True(denied.IsError);
            Assert.Equal("missing_scope", (string?)Body(denied)["error"]!["code"]);
        });
    }

    [Fact]
    public async Task RecordingToolForwardsDeviceRestrictionsWithoutSettingsScope()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["record"];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var result = await client.CallToolAsync("tinyclips_recording_startVideo",
                new Dictionary<string, object?> { ["microphone"] = false, ["camera"] = false, ["studio"] = true },
                cancellationToken: token);
            Assert.False(result.IsError);
            var parameters = app.Received[^1]["params"]!;
            Assert.False(parameters["microphone"]!.GetValue<bool>());
            Assert.False(parameters["camera"]!.GetValue<bool>());
            Assert.True(parameters["studio"]!.GetValue<bool>());
        });
    }

    [Fact]
    public async Task OpenStudioProjectToolForwardsIdAndRequiresEditScope()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var app = new FakeApp();
        app.Clients["t"] = ["edit"];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var args = new Dictionary<string, object?> { ["projectId"] = "project" };
            var result = await client.CallToolAsync("tinyclips_studio_project_open", args, cancellationToken: token);
            Assert.False(result.IsError);
            Assert.Equal("studio.project.open", (string?)Body(result)["command"]);
            Assert.Equal("project", (string?)Body(result)["params"]!["projectId"]);
            app.Clients["t"] = ["read"];
            var denied = await client.CallToolAsync("tinyclips_studio_project_open", args, cancellationToken: token);
            Assert.True(denied.IsError);
            Assert.Equal("missing_scope", (string?)Body(denied)["error"]!["code"]);
        });
    }

    [Fact]
    public async Task SafeEditorCleanupPreservesPartialResultsAndEnforcesScope()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["edit"];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var result = await client.CallToolAsync("tinyclips_editor_closeAll", cancellationToken: token);
            Assert.False(result.IsError);
            Assert.Equal("clean", (string?)Body(result)["closed"]![0]);
            Assert.Equal("unsavedChanges", (string?)Body(result)["remaining"]![0]!["reason"]);
            app.Clients["t"] = ["read"];
            var denied = await client.CallToolAsync("tinyclips_editor_closeAll", cancellationToken: token);
            Assert.True(denied.IsError);
            Assert.Equal("missing_scope", (string?)Body(denied)["error"]!["code"]);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2026-07-28")]
    [InlineData("2025-11-25")]
    [InlineData("2025-06-18")]
    [InlineData("2025-03-26")]
    [InlineData("2024-11-05")]
    public async Task OfficialClientConnectsAndCallsTools(string? protocolVersion)
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["capture"];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), protocolVersion, async (client, token) =>
        {
            if (protocolVersion is not null) Assert.Equal(protocolVersion, client.NegotiatedProtocolVersion);
            Assert.Equal("tinyclips", client.ServerInfo!.Name);
            Assert.Contains("approve", client.ServerInstructions);
            var listed = await client.ListToolsAsync(new ListToolsRequestParams(), token);
            Assert.Equal(Contract.Current.CommandsForPlatform(Contract.CurrentPlatform).Count() + 3, listed.Tools.Count);
            var screenshot = await client.CallToolAsync("tinyclips_capture_screenshot",
                new Dictionary<string, object?> { ["mode"] = "screen" }, cancellationToken: token);
            Assert.False(screenshot.IsError);
            Assert.Equal("/tmp/shot-screen.png", (string?)Body(screenshot)["path"]);
            var denied = await client.CallToolAsync("tinyclips_recording_stop", cancellationToken: token);
            Assert.True(denied.IsError);
            Assert.Equal("missing_scope", (string?)Body(denied)["error"]!["code"]);
        });
    }

    [Theory]
    [InlineData("notifications.status", "read")]
    [InlineData("notifications.requestPermission", "settings")]
    [InlineData("notifications.openSettings", "settings")]
    public async Task NotificationToolsForwardCommandsAndEnforceScopes(string command, string scope)
    {
        if (OperatingSystem.IsWindows()) return;

        await using var app = new FakeApp();
        app.Clients["t"] = [scope];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var result = await client.CallToolAsync(Contract.ToolName(command), cancellationToken: token);
            Assert.False(result.IsError);
            Assert.Equal(command, (string?)Body(result)["command"]);

            app.Clients["t"] = ["capture"];
            var denied = await client.CallToolAsync(Contract.ToolName(command), cancellationToken: token);
            Assert.True(denied.IsError);
            Assert.Equal("missing_scope", (string?)Body(denied)["error"]!["code"]);
        });
    }

    [Theory]
    [InlineData("tinyclips_editor_open")]
    [InlineData("tinyclips_status")]
    public async Task InvalidArgumentsDoNotReachTheApp(string tool)
    {
        await using var app = new FakeApp();
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter()), null, async (client, token) =>
        {
            var result = await client.CallToolAsync(tool,
                tool == "tinyclips_status" ? new Dictionary<string, object?> { ["unexpected"] = true } : null,
                cancellationToken: token);
            Assert.True(result.IsError);
            Assert.Equal("invalid_params", (string?)Body(result)["error"]!["code"]);
            Assert.Empty(app.Received);
            Assert.NotEmpty((await client.ListToolsAsync(new ListToolsRequestParams(), token)).Tools);
        });
    }

    [Fact]
    public async Task UnknownToolsReturnProtocolErrorsWithoutStoppingTheSession()
    {
        await using var app = new FakeApp();
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter()), null, async (client, token) =>
        {
            var error = await Assert.ThrowsAsync<McpProtocolException>(
                async () => await client.CallToolAsync("tinyclips_unknown", cancellationToken: token));
            Assert.Equal(McpErrorCode.InvalidParams, error.ErrorCode);
            Assert.Empty(app.Received);
            Assert.NotEmpty((await client.ListToolsAsync(new ListToolsRequestParams(), token)).Tools);
        });
    }

    [Theory]
    [InlineData("unauthorized")]
    [InlineData("automation_disabled")]
    [InlineData("approval_denied")]
    public async Task AppPolicyErrorsRemainToolErrors(string expected)
    {
        await using var app = new FakeApp { Enabled = expected != "automation_disabled", Approve = expected != "approval_denied" };
        if (expected != "unauthorized") app.Clients["t"] = ["delete"];
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), token: "t"), null, async (client, token) =>
        {
            var result = await client.CallToolAsync("tinyclips_library_delete",
                new Dictionary<string, object?> { ["path"] = "/tmp/smoke.png" }, cancellationToken: token);
            Assert.True(result.IsError);
            Assert.Equal(expected, (string?)Body(result)["error"]!["code"]);
            var project = await client.CallToolAsync("tinyclips_studio_project_delete",
                new Dictionary<string, object?> { ["projectId"] = "project" }, cancellationToken: token);
            Assert.True(project.IsError);
            Assert.Equal(expected, (string?)Body(project)["error"]!["code"]);
        });
    }

    [Fact]
    public async Task RequestDeadlineOverrideAppliesToMcpCalls()
    {
        await using var app = new FakeApp
        {
            BeforeReply = token => Task.Delay(Timeout.InfiniteTimeSpan, token),
        };
        var env = new CliEnvironment
        {
            GetVariable = name => name switch
            {
                "TINYCLIPS_AUTOMATION_ENDPOINT" => app.Endpoint,
                "TINYCLIPS_REQUEST_TIMEOUT_SECONDS" => "0.05",
                _ => null,
            },
        };
        await WithClientAsync(env, null, async (client, token) =>
        {
            var result = await client.CallToolAsync("tinyclips_status", cancellationToken: token);
            Assert.True(result.IsError);
            Assert.Equal("timeout", (string?)Body(result)["error"]!["code"]);
        });
    }

    [Theory]
    [InlineData("2024-11-05", false)]
    [InlineData("2025-03-26", false)]
    [InlineData("2025-06-18", true)]
    [InlineData("2025-11-25", true)]
    [InlineData("2026-07-28", true)]
    [InlineData(null, true)]
    public async Task StructuredResultsPreserveTextAndLegacyScalars(string? protocol, bool structured)
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["capture"];
        app.Replies["capture.scrolling.start"] = JsonValue.Create(true)!;
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), "t"), protocol, async (client, token) =>
        {
            var result = await client.CallToolAsync("tinyclips_capture_screenshot", cancellationToken: token);
            Assert.Equal(structured, result.StructuredContent.HasValue);
            if (structured) Assert.True(JsonNode.DeepEquals(Body(result), JsonNode.Parse(result.StructuredContent!.Value.GetRawText())));
            var tools = await client.ListToolsAsync(new ListToolsRequestParams(), token);
            Assert.Equal(structured, tools.Tools.Single(tool => tool.Name == "tinyclips_capture_screenshot").OutputSchema.HasValue);
            var scalar = await client.CallToolAsync("tinyclips_capture_scrolling_start", cancellationToken: token);
            Assert.Equal("true", Assert.IsType<TextContentBlock>(Assert.Single(scalar.Content)).Text);
            if (structured) Assert.True(scalar.StructuredContent!.Value.GetProperty("result").GetBoolean());
        });
    }

    [Fact]
    public async Task PreviewSendsOneImageAndMetadataWithoutDuplicatingBase64()
    {
        await using var app = new FakeApp();
        app.Clients["t"] = ["export"];
        var image = FakeApp.LargePreviewFixture();
        Assert.InRange((int)image["byteLength"]!, 1024 * 1024, 2 * 1024 * 1024);
        Assert.True(((string)image["data"]!).Length > 1024 * 1024);
        app.Replies["library.preview"] = image;
        await WithClientAsync(app.Environment(new StringWriter(), new StringWriter(), "t"), null, async (client, token) =>
        {
            var result = await client.CallToolAsync("tinyclips_library_preview",
                new Dictionary<string, object?> { ["path"] = "saved.png" }, cancellationToken: token);
            Assert.False(result.IsError);
            Assert.Equal(2, result.Content.Count);
            Assert.Single(result.Content.OfType<ImageContentBlock>());
            Assert.DoesNotContain("base64", result.Content.OfType<TextContentBlock>().Single().Text);
            Assert.False(result.StructuredContent!.Value.TryGetProperty("data", out _));
            Assert.Equal(768, result.StructuredContent.Value.GetProperty("width").GetInt32());
            app.Clients["t"] = ["read", "capture"];
            var denied = await client.CallToolAsync("tinyclips_library_preview",
                new Dictionary<string, object?> { ["path"] = "saved.png" }, cancellationToken: token);
            Assert.True(denied.IsError);
            Assert.Empty(denied.Content.OfType<ImageContentBlock>());
        });
    }

    [Fact]
    public void PreviewRejectsBadPayloadsAndSchemasCoverBothPlatforms()
    {
        static CallToolResult FromWire(JsonObject payload) =>
            McpServer.PreviewResult(JsonNode.Parse(payload.ToJsonString())!);
        var preview = FakeApp.PreviewFixture();
        Assert.False(FromWire(preview).IsError);
        preview["width"] = 2049;
        Assert.True(FromWire(preview).IsError);
        preview = FakeApp.PreviewFixture();
        preview["width"] = 2;
        Assert.True(FromWire(preview).IsError);
        preview = FakeApp.PreviewFixture();
        preview["data"] = "invalid";
        Assert.True(FromWire(preview).IsError);
        preview = FakeApp.PreviewFixture();
        preview["scaleX"] = 0.5;
        Assert.True(FromWire(preview).IsError);
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AutomationFixtures", "results.json")))!;
        foreach (var test in fixture["cases"]!.AsArray())
        {
            var command = (string)test!["command"]!;
            Assert.NotNull(Contract.Current.OutputSchema(command));
            Assert.Null(Contract.Current.ValidateResult(command, test["result"]!.AsObject()));
        }
    }

    private sealed class ProgressLog : IProgress<ProgressNotificationValue>
    {
        private readonly List<ProgressNotificationValue> _values = [];

        public void Report(ProgressNotificationValue value)
        {
            lock (_values) _values.Add(value);
        }

        /// <summary>
        /// The client handles notifications concurrently, so they can arrive out of order or, at the end of a call,
        /// after the response (when they're dropped). Wait only for ones sent well before the response.
        /// </summary>
        public async Task<IReadOnlyList<ProgressNotificationValue>> WaitForAsync(
            Func<IReadOnlyList<ProgressNotificationValue>, bool> condition, CancellationToken cancellationToken)
        {
            while (true)
            {
                ProgressNotificationValue[] values;
                lock (_values) values = [.. _values];
                if (condition(values)) return values;
                await Task.Delay(10, cancellationToken);
            }
        }
    }

    private static async Task WithClientAsync(
        CliEnvironment environment, string? protocolVersion, Func<McpClient, CancellationToken, Task> action, McpSettings? settings = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var input = new Pipe();
        var output = new Pipe();
        await using var transport = new StreamServerTransport(input.Reader.AsStream(), output.Writer.AsStream(), "tinyclips-test");
        var server = McpServer.Create(transport, environment, settings);
        var run = server.RunAsync(timeout.Token);
        try
        {
            await using var client = await McpClient.CreateAsync(
                new StreamClientTransport(input.Writer.AsStream(), output.Reader.AsStream()),
                new McpClientOptions
                {
                    ProtocolVersion = protocolVersion,
                    ClientInfo = new Implementation { Name = "tinyclips-test", Version = "1" },
                }, cancellationToken: timeout.Token);
            await action(client, timeout.Token);
        }
        finally
        {
            await server.DisposeAsync();
            await run;
        }
    }
}
