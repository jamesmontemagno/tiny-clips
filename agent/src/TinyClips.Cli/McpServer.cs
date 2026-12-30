using System.Reflection;
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SdkServer = ModelContextProtocol.Server.McpServer;

namespace TinyClips.Cli;

internal static class McpServer
{
    internal const string StatusTool = "tinyclips_status";
    internal const string DoctorTool = "tinyclips_doctor";
    internal const string PairTool = "tinyclips_pair";
    private static readonly string[] ExportJobCommands = ["studio.export.start", "studio.export.status", "studio.export.cancel"];

    /// <summary>
    /// Commands listed with a command that needs them, even when their own toolset is off.
    /// A Studio take is stopped with recording.stop and checked with recording.status.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Companions = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["studio.timeline.record"] = ["recording.stop", "recording.status"],
        ["studio.plan.segment.record"] = ["recording.stop", "recording.status"],
    };

    public static async Task RunAsync(CliEnvironment env, McpSettings settings, CancellationToken cancellationToken)
    {
        using var logging = LoggerFactory.Create(builder => builder
            .SetMinimumLevel(LogLevel.Warning)
            .AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace));
        await using var transport = new StdioServerTransport("tinyclips", logging);
        await using var server = Create(transport, env, settings, logging);
        await server.RunAsync(cancellationToken);
    }

    internal static SdkServer Create(ITransport transport, CliEnvironment env, McpSettings? settings = null, ILoggerFactory? logging = null)
    {
        settings ??= McpSettings.Default;
        var services = new ServiceCollection();
        var builder = services.AddMcpServer(options =>
        {
            options.ServerInfo = ServerInfo;
            options.ServerInstructions = Instructions(settings, HasEnvironmentToken(env));
            options.Capabilities ??= new ServerCapabilities();
            options.Capabilities.Tools = new ToolsCapability();
            options.Capabilities.Prompts = new PromptsCapability();
            options.Handlers.ListToolsHandler = (request, _) =>
            {
                var tools = ListTools(Contract.CurrentPlatform, settings);
                if (!SupportsStructured(request.JsonRpcRequest.Context?.ProtocolVersion ?? request.Server.NegotiatedProtocolVersion))
                    foreach (var tool in tools) tool.OutputSchema = null;
                return ValueTask.FromResult(new ListToolsResult
                {
                    Tools = tools, TimeToLive = TimeSpan.FromMinutes(5), CacheScope = CacheScope.Public,
                });
            };
            options.Handlers.CallToolHandler = async (request, cancellationToken) =>
            {
                var parameters = request.Params ?? throw new McpProtocolException("Expected tool parameters.", McpErrorCode.InvalidParams);
                if (!IsEnabled(parameters.Name, settings))
                    throw new McpProtocolException($"Unknown tool: {parameters.Name}", McpErrorCode.InvalidParams);
                var progress = new ProgressReporter(request.Server, parameters.ProgressToken);
                var result = await CallAsync(parameters, env, progress, request.Server.ClientInfo, cancellationToken);
                if (!SupportsStructured(request.JsonRpcRequest.Context?.ProtocolVersion ?? request.Server.NegotiatedProtocolVersion))
                    result.StructuredContent = null;
                return result;
            };
            options.Handlers.ListPromptsHandler = (_, _) => ValueTask.FromResult(McpPrompts.List(settings));
            options.Handlers.GetPromptHandler = (request, _) => ValueTask.FromResult(McpPrompts.Get(
                request.Params ?? throw new McpProtocolException("Expected prompt parameters.", McpErrorCode.InvalidParams), settings));
        });
        if (settings.Skills) builder.WithTinyClipsSkills(settings);
        var provider = services.BuildServiceProvider();
        return SdkServer.Create(transport, provider.GetRequiredService<IOptions<McpServerOptions>>().Value, logging, provider);
    }

    internal static Implementation ServerInfo => new()
    {
        Name = "tinyclips",
        Title = "Tiny Clips",
        Version = Discovery.Version,
        Description = "Capture screens, record video, and edit clips in Tiny Clips on macOS and Windows.",
        WebsiteUrl = "https://github.com/jamesmontemagno/tiny-clips/blob/main/docs/agent-integration.md",
        Icons = [new Icon { Source = IconDataUri.Value, MimeType = "image/png", Sizes = ["64x64"] }],
    };

    private static readonly Lazy<string> IconDataUri = new(() =>
    {
        using var stream = typeof(McpServer).Assembly.GetManifestResourceStream("TinyClips.Cli.icon.png")
            ?? throw new InvalidOperationException("The Tiny Clips icon is missing from the tinyclips tool.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return "data:image/png;base64," + Convert.ToBase64String(memory.ToArray());
    });

    internal static string Instructions(McpSettings settings, bool environmentToken = false)
    {
        var contract = Contract.Current;
        var enabled = contract.Toolsets.Where(t => settings.Toolsets.Contains(t.Id)).Select(t => t.Id).ToArray();
        var disabled = contract.Toolsets.Where(t => !settings.Toolsets.Contains(t.Id)).Select(t => t.Id).ToArray();
        var lines = new List<string>
        {
            "Controls the Tiny Clips screen capture app on this computer. Start with tinyclips_status for live app support, or tinyclips_doctor to diagnose the connection.",
            environmentToken
                ? "This server uses the TINYCLIPS_TOKEN in its environment, which overrides any saved pairing. If a tool returns unauthorized, ask the user to replace or remove that token in the MCP server's configuration, then restart the MCP connection."
                : settings.ReadOnly
                    ? "If a tool returns unauthorized, ask the user to run \"tinyclips pair\" and approve it in Tiny Clips."
                    : "If a tool returns unauthorized, call tinyclips_pair with only the scopes the task needs; the user approves it in Tiny Clips. The user can also run \"tinyclips pair\".",
            "Sensitive tools (delete, discard) wait for the user to approve in the app.",
            $"Enabled toolsets: {string.Join(", ", enabled)}." + (disabled.Length > 0
                ? $" Not enabled: {string.Join(", ", disabled)}. To use them, restart this server with --toolsets or TINYCLIPS_MCP_TOOLSETS."
                : ""),
        };
        if (settings.ReadOnly)
            lines.Add("Read-only mode: only tools that don't change Tiny Clips or your files are listed.");
        if (settings.Skills && EmbeddedSkills.For(settings).Select(skill => skill.Uri).ToArray() is { Length: > 0 } skills)
            lines.Add($"Workflow Skills: {string.Join(", ", skills)}.");
        return string.Join(" ", lines);
    }

    private static bool IsReadOnly(CommandSpec command) => command.Scope == "read" || command.Name == "library.preview";

    private static bool HasEnvironmentToken(CliEnvironment env) => env.GetVariable("TINYCLIPS_TOKEN") is { Length: > 0 };

    internal static bool IsEnabled(string toolName, McpSettings settings)
    {
        if (toolName is StatusTool or DoctorTool) return true;
        if (toolName == PairTool) return !settings.ReadOnly;
        return Contract.Current.FromToolName(toolName) is { } command && (IsSelected(command, settings) ||
            Companions.Any(pair => pair.Value.Contains(command.Name, StringComparer.Ordinal) &&
                Contract.Current.Find(pair.Key) is { } owner && IsSelected(owner, settings)));
    }

    private static bool IsSelected(CommandSpec command, McpSettings settings) =>
        settings.Toolsets.Contains(command.Toolset!) && (!settings.ReadOnly || IsReadOnly(command));

    internal static IList<Tool> ListTools(string? platform = null, McpSettings? settings = null)
    {
        settings ??= McpSettings.Default;
        var contract = Contract.Current;
        var tools = new List<Tool>();
        foreach (var command in contract.CommandsForPlatform(platform ?? Contract.CurrentPlatform))
        {
            if (!IsEnabled(Contract.ToolName(command.Name), settings)) continue;
            var sensitive = contract.IsSensitive(command);
            tools.Add(new Tool
            {
                Name = Contract.ToolName(command.Name),
                Title = command.Title,
                Description = $"{command.Description} (scope: {string.Join(", ", new[] { command.Scope }.Concat(command.AdditionalScopes))}{(sensitive ? "; asks the user to approve in Tiny Clips" : "")})",
                InputSchema = JsonSerializer.SerializeToElement(Contract.InputSchema(command)),
                OutputSchema = contract.OutputSchema(command.Name, imageMetadata: true) is { } outputSchema
                    ? JsonSerializer.SerializeToElement(outputSchema) : null,
                Annotations = new ToolAnnotations
                {
                    ReadOnlyHint = IsReadOnly(command),
                    DestructiveHint = IsReadOnly(command) ? null : sensitive,
                    IdempotentHint = command.Idempotent ? true : null,
                    OpenWorldHint = false,
                },
            });
        }
        tools.Add(new Tool
        {
            Name = StatusTool,
            Title = "Check Tiny Clips status",
            Description = "Read session.hello: app version/platform, Agent Control, live supported commands and feature extensions. Does not verify pairing or permissions; use tinyclips_doctor for read-only diagnostics.",
            InputSchema = JsonSerializer.SerializeToElement(new JsonObject
            {
                ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false,
            }),
            Annotations = new ToolAnnotations { ReadOnlyHint = true, OpenWorldHint = false },
            OutputSchema = JsonSerializer.SerializeToElement(contract.OutputSchema("session.hello")),
        });
        tools.Add(new Tool
        {
            Name = DoctorTool,
            Title = "Diagnose Tiny Clips connection",
            Description = "Read-only connection, pairing-read-access and capability diagnostics. Optional command checks advertised support and required scopes without executing it. Unknown grants/device permissions are not a readiness guarantee. Never pairs, changes settings, captures, or prints credentials.",
            InputSchema = JsonSerializer.SerializeToElement(new JsonObject
            {
                ["type"] = "object", ["properties"] = new JsonObject { ["command"] = new JsonObject { ["type"] = "string" } },
                ["additionalProperties"] = false,
            }),
            OutputSchema = JsonSerializer.SerializeToElement(Contract.WithErrorSchema((JsonObject)Discovery.DoctorSchema.DeepClone())),
            Annotations = new ToolAnnotations { ReadOnlyHint = true, OpenWorldHint = false },
        });
        if (!settings.ReadOnly)
        {
            tools.Add(new Tool
            {
                Name = PairTool,
                Title = "Pair with Tiny Clips",
                Description = "Ask Tiny Clips for access with the given scopes and wait while the user approves or declines it in the app, then save the token to this computer's pairing config for later tools. Request only the scopes the task needs. Replaces any saved pairing; never returns the token. Not available when TINYCLIPS_TOKEN is set.",
                InputSchema = JsonSerializer.SerializeToElement(new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["scopes"] = new JsonObject
                        {
                            ["type"] = "array", ["minItems"] = 1, ["uniqueItems"] = true,
                            ["items"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["enum"] = new JsonArray(contract.Scopes.Keys.Select(scope => (JsonNode)scope).ToArray()),
                            },
                        },
                        ["clientName"] = new JsonObject
                        {
                            ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 100,
                            ["description"] = "Name shown in the Tiny Clips approval and in Settings > Agent control. Defaults to the MCP client's name.",
                        },
                    },
                    ["required"] = new JsonArray("scopes"),
                    ["additionalProperties"] = false,
                }),
                OutputSchema = JsonSerializer.SerializeToElement(Contract.WithErrorSchema(PairSchema())),
                Annotations = new ToolAnnotations { ReadOnlyHint = false, DestructiveHint = true, IdempotentHint = false, OpenWorldHint = false },
            });
        }
        return tools;
    }

    private static JsonObject PairSchema() => JsonNode.Parse("""
        {"type":"object","properties":{"paired":{"type":"boolean"},"clientName":{"type":"string"},
        "scopes":{"type":"array","items":{"type":"string"}},"config":{"type":"string"}},
        "required":["paired","clientName","scopes","config"]}
        """)!.AsObject();

    private static async ValueTask<CallToolResult> CallAsync(
        CallToolRequestParams request, CliEnvironment env, ProgressReporter progress, Implementation? client, CancellationToken cancellationToken)
    {
        var arguments = request.Arguments is null
            ? new JsonObject()
            : JsonSerializer.SerializeToNode(request.Arguments)!.AsObject();
        try
        {
            if (request.Name == DoctorTool)
            {
                if (arguments.Any(pair => pair.Key != "command") ||
                    (arguments.ContainsKey("command") && (arguments["command"] is not JsonValue text || !text.TryGetValue<string>(out _))))
                    return Error("invalid_params", "Doctor accepts only an optional command string.");
                var report = await Discovery.DoctorAsync(env, arguments["command"]?.GetValue<string>(), cancellationToken);
                return Result(report, isError: !report["ready"]!.GetValue<bool>());
            }
            if (request.Name == StatusTool)
            {
                if (arguments.Count != 0)
                    return Error("invalid_params", "Status does not accept arguments.");
                return Result(await AutomationClient.SendAsync(env, "session.hello", cancellationToken: cancellationToken));
            }
            if (request.Name == PairTool)
                return await PairAsync(arguments, env, progress, client, cancellationToken);

            var command = Contract.Current.FromToolName(request.Name)
                ?? throw new McpProtocolException($"Unknown tool: {request.Name}", McpErrorCode.InvalidParams);
            if (Contract.Validate(command, arguments) is { } problem)
                return Error("invalid_params", problem);
            await Discovery.PreflightAsync(env, command.Name, arguments, cancellationToken);
            if (command.Name == "studio.export" && await ExportWithProgressAsync(env, arguments, progress, cancellationToken) is { } exported)
                return exported;
            var value = CliEnvironment.IsMediaCommand(command.Name)
                ? await WithHeartbeatAsync(env, progress, $"Waiting for Tiny Clips: {command.Title}",
                    token => AutomationClient.SendAsync(env, command.Name, arguments, cancellationToken: token), cancellationToken)
                : await AutomationClient.SendAsync(env, command.Name, arguments, cancellationToken: cancellationToken);
            return command.Name == "library.preview" ? PreviewResult(value) : Result(value);
        }
        catch (AutomationException ex)
        {
            return Error(ex.Code, ex.Message);
        }
        catch (UsageException ex)
        {
            return Error("invalid_params", ex.Message);
        }
    }

    private static async Task<CallToolResult> PairAsync(
        JsonObject arguments, CliEnvironment env, ProgressReporter progress, Implementation? client, CancellationToken cancellationToken)
    {
        if (arguments.Any(pair => pair.Key is not ("scopes" or "clientName")))
            return Error("invalid_params", "Pairing accepts only scopes and an optional clientName.");
        if (arguments["scopes"] is not JsonArray requested || requested.Count == 0 ||
            requested.Any(scope => scope is not JsonValue value || !value.TryGetValue<string>(out _)))
            return Error("invalid_params", "\"scopes\" must be a non-empty array of scope names.");
        var scopes = requested.Select(scope => scope!.GetValue<string>()).Distinct(StringComparer.Ordinal).ToArray();
        var unknown = scopes.Where(scope => !Contract.Current.Scopes.ContainsKey(scope)).ToArray();
        if (unknown.Length > 0)
            return Error("invalid_params", $"Unknown scope(s): {string.Join(", ", unknown)}. Known: {string.Join(", ", Contract.Current.Scopes.Keys)}.");
        string? clientName = null;
        if (arguments.ContainsKey("clientName"))
        {
            if (arguments["clientName"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var name) ||
                name.Trim() is not { Length: > 0 and <= 100 } trimmed)
                return Error("invalid_params", "\"clientName\" must be 1 to 100 characters.");
            clientName = trimmed;
        }
        if (HasEnvironmentToken(env))
            return Error("invalid_config", "TINYCLIPS_TOKEN is set for this MCP server and overrides any saved pairing, so pairing here or with \"tinyclips pair\" would not take effect. Ask the user to replace or remove TINYCLIPS_TOKEN in the MCP server's configuration, then restart the MCP connection.");

        clientName ??= DefaultClientName(client, Environment.MachineName);
        var paired = await Pairing.PairAsync(env, clientName, scopes, (attempt, token) =>
            progress.ReportAsync(attempt + 1, null, "Approve the pairing request in Tiny Clips.", token), cancellationToken);
        return Result(paired);
    }

    /// <summary>
    /// The approval name when the agent doesn't pass one: the MCP client and this computer, shortened to the
    /// apps' 100-character limit so a long client name can't make pairing fail.
    /// </summary>
    internal static string DefaultClientName(Implementation? client, string machineName)
    {
        const int MaxLength = 100;
        var label = new[] { client?.Title, client?.Name }.Select(name => name?.Trim()).FirstOrDefault(name => !string.IsNullOrEmpty(name)) ?? "MCP agent";
        var suffix = " via Tiny Clips MCP" + (machineName.Trim() is { Length: > 0 } machine ? " on " + Shorten(machine, 27) : "");
        return Shorten(label, MaxLength - suffix.Length) + suffix;
    }

    /// <summary>Shortens text to at most maxLength UTF-16 units with an ellipsis, without splitting a character.</summary>
    private static string Shorten(string text, int maxLength)
    {
        if (text.Length <= maxLength) return text;
        var end = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext() && elements.ElementIndex + elements.GetTextElement().Length <= maxLength - 1)
            end = elements.ElementIndex + elements.GetTextElement().Length;
        return text[..end].TrimEnd() + "…";
    }

    /// <summary>
    /// Runs studio.export as an app export job when the caller asked for progress and the app supports jobs,
    /// so the client sees progress and MCP cancellation stops the render. Returns null to use the one-request export.
    /// </summary>
    private static async Task<CallToolResult?> ExportWithProgressAsync(
        CliEnvironment env, JsonObject arguments, ProgressReporter progress, CancellationToken cancellationToken)
    {
        if (!progress.Enabled) return null;
        try
        {
            var commands = Discovery.Names(await Discovery.HelloAsync(env, cancellationToken), "commands", required: true);
            if (!ExportJobCommands.All(commands.Contains)) return null;
            // Polling needs the read scope, which studio.export doesn't; without it, keep the one-request export.
            await AutomationClient.SendAsync(env, "app.status", cancellationToken: cancellationToken);
        }
        catch (AutomationException)
        {
            return null;
        }

        // Start without the caller's token: a start cancelled in flight could create a job without telling us its id.
        // It's a quick request with its own deadline; cancellation is honored right after it returns.
        JsonNode started;
        try
        {
            started = await AutomationClient.SendAsync(env, "studio.export.start", arguments, cancellationToken: CancellationToken.None);
        }
        catch (AutomationException ex) when (ex.Code == "busy")
        {
            // Another job is rendering; the one-request export doesn't wait for it, as before export jobs.
            return null;
        }
        var jobId = (started as JsonObject)?["jobId"] is JsonValue id && id.TryGetValue<string>(out var value) ? value : null;
        var job = ExportJob(started);
        if (job is null || jobId is null)
        {
            if (jobId is not null) await CancelExportAsync(env, jobId);
            return Error("protocol", "Tiny Clips returned an invalid export job.");
        }

        var finished = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (env.RequestTimeoutFor("studio.export") is var limit && limit != Timeout.InfiniteTimeSpan) deadline.CancelAfter(limit);
        try
        {
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var fraction = job["progress"]!.GetValue<double>();
                await progress.ReportAsync((float)fraction, 1, $"Exporting Studio video: {fraction:P0}", deadline.Token);
                var state = job["state"]!.GetValue<string>();
                finished = state != "running";
                switch (state)
                {
                    case "succeeded":
                        return job["result"] is JsonObject result
                            ? Result(result.DeepClone())
                            : Error("protocol", "Tiny Clips finished the export without its result.");
                    case "failed":
                        return Error(job["error"]?["code"]?.GetValue<string>() ?? "internal",
                            job["error"]?["message"]?.GetValue<string>() ?? "The export failed.");
                    case "cancelled":
                        return Error("cancelled", "The export was cancelled, and nothing was saved.");
                }
                await Task.Delay(env.PollInterval, deadline.Token);
                job = ExportJob(await AutomationClient.SendAsync(env, "studio.export.status", new JsonObject { ["jobId"] = jobId },
                    cancellationToken: deadline.Token));
                if (job is null) return Error("protocol", "Tiny Clips returned an invalid export job.");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Error("timeout", "Tiny Clips did not finish \"studio.export\" in time, so the export was cancelled.");
        }
        finally
        {
            // Any exit before the job ends (cancellation, timeout, a failed or invalid status poll) stops the render,
            // so no file is left and the app's single export slot is freed.
            if (!finished) await CancelExportAsync(env, jobId);
        }
    }

    private static JsonObject? ExportJob(JsonNode value) =>
        value is JsonObject job && Contract.Current.ValidateResult("studio.export.status", job) is null ? job : null;

    private static async Task CancelExportAsync(CliEnvironment env, string jobId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await AutomationClient.SendAsync(env, "studio.export.cancel", new JsonObject { ["jobId"] = jobId }, cancellationToken: timeout.Token);
        }
        catch (Exception ex) when (ex is AutomationException or OperationCanceledException)
        {
        }
    }

    /// <summary>Sends periodic progress while a long app request runs, so progress-aware clients keep waiting.</summary>
    private static async Task<JsonNode> WithHeartbeatAsync(
        CliEnvironment env, ProgressReporter progress, string message, Func<CancellationToken, Task<JsonNode>> work, CancellationToken cancellationToken)
    {
        var task = work(cancellationToken);
        if (!progress.Enabled) return await task;
        using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            for (var beat = 1; ; beat++)
            {
                if (await Task.WhenAny(task, Task.Delay(env.ProgressInterval, heartbeat.Token)) == task ||
                    cancellationToken.IsCancellationRequested)
                    return await task;
                await progress.ReportAsync(beat, null, message, cancellationToken);
            }
        }
        finally
        {
            heartbeat.Cancel();
        }
    }

    private sealed class ProgressReporter(SdkServer server, ProgressToken? token)
    {
        private float _last = float.NegativeInfinity;

        public bool Enabled => token is not null;

        /// <summary>Best effort: progress must increase, and a failed notification never fails the tool call.</summary>
        public async Task ReportAsync(float value, float? total, string message, CancellationToken cancellationToken)
        {
            if (token is not { } progressToken || value <= _last) return;
            _last = value;
            try
            {
                await server.NotifyProgressAsync(progressToken,
                    new ProgressNotificationValue { Progress = value, Total = total, Message = message }, cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }
        }
    }

    private static bool SupportsStructured(string? protocolVersion) =>
        string.CompareOrdinal(protocolVersion, "2025-06-18") >= 0;

    internal static CallToolResult PreviewResult(JsonNode value)
    {
        if (value is not JsonObject obj || Contract.Current.ValidateResult("library.preview", obj) is not null)
            return Error("protocol", "Tiny Clips returned invalid preview metadata.");
        var encoded = obj["data"]!.GetValue<string>();
        if (encoded.Length > 4 * ((2097152 + 2) / 3))
            return Error("protocol", "Tiny Clips returned an oversized preview.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(encoded); }
        catch (FormatException) { return Error("protocol", "Tiny Clips returned invalid preview data."); }
        if (bytes.Length < 24 || bytes.Length > 2097152 || bytes.Length != obj["byteLength"]!.GetValue<int>() ||
            !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4)) != obj["width"]!.GetValue<int>() ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4)) != obj["height"]!.GetValue<int>())
            return Error("protocol", "Tiny Clips returned inconsistent PNG preview data.");
        var width = obj["width"]!.GetValue<int>();
        var height = obj["height"]!.GetValue<int>();
        var sourceWidth = obj["sourceWidth"]!.GetValue<int>();
        var sourceHeight = obj["sourceHeight"]!.GetValue<int>();
        if ((long)sourceWidth * sourceHeight > 64_000_000 || width > sourceWidth || height > sourceHeight ||
            Math.Abs(obj["scaleX"]!.GetValue<double>() - (double)width / sourceWidth) > 1e-9 ||
            Math.Abs(obj["scaleY"]!.GetValue<double>() - (double)height / sourceHeight) > 1e-9 ||
            obj["downscaled"]!.GetValue<bool>() != (width != sourceWidth || height != sourceHeight))
            return Error("protocol", "Tiny Clips returned inconsistent preview scale metadata.");
        var metadata = (JsonObject)obj.DeepClone();
        metadata.Remove("data");
        var result = Result(metadata);
        result.Content.Add(ImageContentBlock.FromBytes(bytes, "image/png"));
        return result;
    }

    private static CallToolResult Error(string code, string message) =>
        Result(new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }, isError: true);

    private static CallToolResult Result(JsonNode value, bool isError = false) => new()
    {
        Content = [new TextContentBlock { Text = value.ToJsonString(Cli.Indented) }],
        StructuredContent = JsonSerializer.SerializeToElement(value is JsonObject ? value :
            new JsonObject { ["result"] = value.DeepClone() }),
        IsError = isError,
    };
}
