using System.Reflection;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SdkServer = ModelContextProtocol.Server.McpServer;

namespace TinyClips.Cli;

internal static class McpServer
{
    private const string Instructions =
        "Controls the Tiny Clips screen capture app. If a tool returns unauthorized, ask the user to run \"tinyclips pair\" " +
        "and approve it in Tiny Clips. Sensitive tools (delete, discard) wait for the user to approve in the app.";

    public static async Task RunAsync(CliEnvironment env, CancellationToken cancellationToken)
    {
        using var logging = LoggerFactory.Create(builder => builder
            .SetMinimumLevel(LogLevel.Warning)
            .AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace));
        await using var transport = new StdioServerTransport("tinyclips", logging);
        await using var server = Create(transport, env, logging);
        await server.RunAsync(cancellationToken);
    }

    internal static SdkServer Create(ITransport transport, CliEnvironment env, ILoggerFactory? logging = null) =>
        SdkServer.Create(transport, new McpServerOptions
        {
            ServerInfo = new Implementation
            {
                Name = "tinyclips",
                Version = typeof(McpServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                    .InformationalVersion.Split('+')[0],
            },
            ServerInstructions = Instructions,
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (request, _) =>
                {
                    var tools = ListTools();
                    if (!SupportsStructured(request.JsonRpcRequest.Context?.ProtocolVersion ?? request.Server.NegotiatedProtocolVersion))
                        foreach (var tool in tools) tool.OutputSchema = null;
                    return ValueTask.FromResult(new ListToolsResult
                    {
                        Tools = tools, TimeToLive = TimeSpan.FromMinutes(5), CacheScope = CacheScope.Public,
                    });
                },
                CallToolHandler = async (request, cancellationToken) =>
                {
                    var result = await CallAsync(
                        request.Params ?? throw new McpProtocolException("Expected tool parameters.", McpErrorCode.InvalidParams),
                        env, cancellationToken);
                    if (!SupportsStructured(request.JsonRpcRequest.Context?.ProtocolVersion ?? request.Server.NegotiatedProtocolVersion))
                        result.StructuredContent = null;
                    return result;
                },
            },
        }, logging);

    internal static IList<Tool> ListTools(string? platform = null)
    {
        var contract = Contract.Current;
        var tools = new List<Tool>();
        foreach (var command in contract.CommandsForPlatform(platform ?? Contract.CurrentPlatform))
        {
            var sensitive = contract.IsSensitive(command);
            tools.Add(new Tool
            {
                Name = Contract.ToolName(command.Name),
                Description = $"{command.Description} (scope: {string.Join(", ", new[] { command.Scope }.Concat(command.AdditionalScopes))}{(sensitive ? "; asks the user to approve in Tiny Clips" : "")})",
                InputSchema = JsonSerializer.SerializeToElement(Contract.InputSchema(command)),
                OutputSchema = contract.OutputSchema(command.Name, imageMetadata: true) is { } outputSchema
                    ? JsonSerializer.SerializeToElement(outputSchema) : null,
                Annotations = new ToolAnnotations
                {
                    ReadOnlyHint = command.Scope == "read" || command.Name == "library.preview",
                    DestructiveHint = sensitive,
                },
            });
        }
        tools.Add(new Tool
        {
            Name = "tinyclips_status",
            Description = "Read session.hello: app version/platform, Agent Control, live supported commands and feature extensions. Does not verify pairing or permissions; use tinyclips_doctor for read-only diagnostics.",
            InputSchema = JsonSerializer.SerializeToElement(new JsonObject
            {
                ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false,
            }),
            Annotations = new ToolAnnotations { ReadOnlyHint = true },
            OutputSchema = JsonSerializer.SerializeToElement(contract.OutputSchema("session.hello")),
        });
        tools.Add(new Tool
        {
            Name = "tinyclips_doctor",
            Description = "Read-only connection, pairing-read-access and capability diagnostics. Optional command checks advertised support and required scopes without executing it. Unknown grants/device permissions are not a readiness guarantee. Never pairs, changes settings, captures, or prints credentials.",
            InputSchema = JsonSerializer.SerializeToElement(new JsonObject
            {
                ["type"] = "object", ["properties"] = new JsonObject { ["command"] = new JsonObject { ["type"] = "string" } },
                ["additionalProperties"] = false,
            }),
            OutputSchema = JsonSerializer.SerializeToElement(Contract.WithErrorSchema((JsonObject)Discovery.DoctorSchema.DeepClone())),
            Annotations = new ToolAnnotations { ReadOnlyHint = true },
        });
        return tools;
    }

    private static async ValueTask<CallToolResult> CallAsync(
        CallToolRequestParams request, CliEnvironment env, CancellationToken cancellationToken)
    {
        var arguments = request.Arguments is null
            ? new JsonObject()
            : JsonSerializer.SerializeToNode(request.Arguments)!.AsObject();
        try
        {
            if (request.Name == "tinyclips_doctor")
            {
                if (arguments.Any(pair => pair.Key != "command") ||
                    (arguments.ContainsKey("command") && (arguments["command"] is not JsonValue text || !text.TryGetValue<string>(out _))))
                    return Error("invalid_params", "Doctor accepts only an optional command string.");
                var report = await Discovery.DoctorAsync(env, arguments["command"]?.GetValue<string>(), cancellationToken);
                return Result(report, isError: !report["ready"]!.GetValue<bool>());
            }
            if (request.Name == "tinyclips_status")
            {
                if (arguments.Count != 0)
                    return Error("invalid_params", "Status does not accept arguments.");
                return Result(await AutomationClient.SendAsync(env, "session.hello", cancellationToken: cancellationToken));
            }

            var command = Contract.Current.FromToolName(request.Name)
                ?? throw new McpProtocolException($"Unknown tool: {request.Name}", McpErrorCode.InvalidParams);
            if (Contract.Validate(command, arguments) is { } problem)
                return Error("invalid_params", problem);
            await Discovery.PreflightAsync(env, command.Name, arguments, cancellationToken);
            var value = await AutomationClient.SendAsync(env, command.Name, arguments, cancellationToken: cancellationToken);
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
