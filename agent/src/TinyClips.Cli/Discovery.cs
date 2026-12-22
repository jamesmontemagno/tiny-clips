using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TinyClips.Cli;

internal static class Discovery
{
    internal const string LibraryQueryFeature = "library.query.v1";
    internal static readonly string[] QueryParameters = ["cursor", "query", "since", "before"];
    internal const string VoiceCleanupFeature = "studio.voiceCleanup.v1";
    internal static readonly string[] VoiceCleanupParameters = ["voiceCleanup", "systemCleanup"];
    internal static string Version => typeof(Discovery).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+')[0];

    internal static readonly JsonObject DoctorSchema = JsonNode.Parse("""
        {"type":"object","properties":{"ready":{"type":"boolean"},"cliVersion":{"type":"string"},
        "endpointSource":{"type":"string"},"configSource":{"type":"string"},"tokenSource":{"type":"string"},
        "tokenPresent":{"type":"boolean"},"readAccess":{"type":"string"},"grants":{"type":"string"},
        "devicePermissions":{"type":"string"},"app":{"type":"object"},"command":{"type":"string"},
        "requiredScopes":{"type":"array","items":{"type":"string"}},
        "unsupportedCommands":{"type":"array","items":{"type":"string"}},
        "error":{"type":"object","properties":{"code":{"type":"string"},"message":{"type":"string"}},"required":["code","message"]}},
        "required":["ready","cliVersion","endpointSource","configSource","grants","devicePermissions"]}
        """)!.AsObject();

    internal static async Task<JsonObject> HelloAsync(CliEnvironment env, CancellationToken cancellationToken)
    {
        var hello = await AutomationClient.SendAsync(env, "session.hello", useToken: false, cancellationToken: cancellationToken);
        if (hello is not JsonObject obj || Contract.Current.ValidateResult("session.hello", obj) is not null ||
            obj["protocolVersion"] is not JsonValue protocol || !protocol.TryGetValue<int>(out var version) ||
            obj["automationEnabled"] is not JsonValue enabled || !enabled.TryGetValue<bool>(out _) ||
            obj["platform"] is not JsonValue platform || !platform.TryGetValue<string>(out var platformName) ||
            platformName is not ("macos" or "windows"))
            throw new AutomationException("protocol", "Tiny Clips returned incomplete capability metadata.");
        _ = Names(obj, "commands", required: true);
        _ = Names(obj, "features", required: false);
        if (version != Contract.Current.ProtocolVersion)
            throw new AutomationException("not_supported", "The app's automation protocol differs from this CLI; update the app or plugin to compatible releases.");
        return obj;
    }

    internal static HashSet<string> Names(JsonObject hello, string field, bool required)
    {
        if (!hello.ContainsKey(field) && !required) return new(StringComparer.Ordinal);
        if (hello[field] is not JsonArray list ||
            list.Any(value => value is not JsonValue text || !text.TryGetValue<string>(out _)))
            throw new AutomationException("protocol", $"Tiny Clips returned invalid {field} capability metadata.");
        return list.Select(value => value!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
    }

    internal static async Task PreflightAsync(CliEnvironment env, string command, JsonObject arguments, CancellationToken cancellationToken)
    {
        var query = command == "library.list" && QueryParameters.Any(arguments.ContainsKey);
        var cleanup = command == "studio.timeline.audio" && VoiceCleanupParameters.Any(arguments.ContainsKey);
        if (!query && !cleanup && command != "library.preview") return;
        var hello = await HelloAsync(env, cancellationToken);
        if (cleanup && (!Names(hello, "commands", true).Contains(command) ||
            !Names(hello, "features", false).Contains(VoiceCleanupFeature)))
            throw new AutomationException("not_supported", "The running app does not support Studio voice cleanup. Update Tiny Clips or use the macOS app; the cleanup was not ignored.");
        if (!Names(hello, "commands", true).Contains(command) ||
            (query && !Names(hello, "features", false).Contains(LibraryQueryFeature)))
            throw new AutomationException("not_supported", "The running app does not support this Library workflow. Update Tiny Clips; requested filters were not ignored.");
    }

    internal static async Task<JsonObject> DoctorAsync(CliEnvironment env, string? commandName, CancellationToken cancellationToken)
    {
        var command = commandName is null ? null : Contract.Current.Find(commandName)
            ?? throw new UsageException($"Unknown command \"{commandName}\".");
        var report = new JsonObject
        {
            ["ready"] = false, ["cliVersion"] = Version,
            ["endpointSource"] = string.IsNullOrEmpty(env.GetVariable("TINYCLIPS_AUTOMATION_ENDPOINT")) ? "default" : "environment",
            ["configSource"] = string.IsNullOrEmpty(env.GetVariable("TINYCLIPS_AGENT_CONFIG")) ? "default" : "environment",
            ["grants"] = "unknown", ["devicePermissions"] = "unknown", ["readAccess"] = "unknown",
        };
        if (command is not null)
        {
            report["command"] = command.Name;
            report["requiredScopes"] = new JsonArray(new[] { command.Scope }.Concat(command.AdditionalScopes)
                .Select(scope => (JsonNode)JsonValue.Create(scope)).ToArray());
        }
        try
        {
            InspectToken(env, report);
            var hello = await HelloAsync(env, cancellationToken);
            var app = new JsonObject();
            foreach (var key in new[] { "app", "version", "platform", "build", "protocolVersion", "automationEnabled", "commands", "features" })
                if (hello.TryGetPropertyValue(key, out var value)) app[key] = value?.DeepClone();
            report["app"] = app;
            var supported = Names(hello, "commands", true);
            report["unsupportedCommands"] = new JsonArray(Contract.Current.CommandsForPlatform(hello["platform"]!.GetValue<string>())
                .Where(entry => !supported.Contains(entry.Name)).Select(entry => (JsonNode)JsonValue.Create(entry.Name)).ToArray());
            if (!hello["automationEnabled"]!.GetValue<bool>())
                throw new AutomationException("automation_disabled", "Enable Agent Control in Tiny Clips Settings.");
            if (command is not null && !supported.Contains(command.Name))
                throw new AutomationException("not_supported", "The running app does not advertise this command.");
            try
            {
                await AutomationClient.SendAsync(env, "app.status", cancellationToken: cancellationToken);
                report["readAccess"] = "granted";
            }
            catch (AutomationException ex) when (ex.Code == "missing_scope")
            {
                report["readAccess"] = "missing_scope";
                if (command is null || command.Scope == "read") throw;
            }
            report["ready"] = true;
        }
        catch (AutomationException ex)
        {
            report["error"] = new JsonObject { ["code"] = ex.Code, ["message"] = DiagnosticMessage(ex.Code) };
        }
        return report;
    }

    private static void InspectToken(CliEnvironment env, JsonObject report)
    {
        if (env.GetVariable("TINYCLIPS_TOKEN") is { Length: > 0 })
        {
            report["tokenPresent"] = true;
            report["tokenSource"] = "environment";
            return;
        }
        report["tokenSource"] = "config";
        report["tokenPresent"] = false;
        try
        {
            using var file = File.OpenRead(env.ConfigPath());
            var config = JsonNode.Parse(file) as JsonObject ?? throw new JsonException();
            if (config.TryGetPropertyValue("token", out var value))
            {
                if (value is not JsonValue token || !token.TryGetValue<string>(out var text)) throw new JsonException();
                report["tokenPresent"] = !string.IsNullOrEmpty(text);
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            throw new AutomationException("invalid_config", "The selected pairing config cannot be read. Repair it or select another config.");
        }
    }

    private static string DiagnosticMessage(string code) => code switch
    {
        "not_running" => "Tiny Clips is not reachable. Open the app and check Settings > Agent Control; an absent endpoint cannot distinguish these causes.",
        "unauthorized" => "Pair with Tiny Clips from this OS account and approve the request in the app.",
        "missing_scope" => "Read access was not granted; other commands may still be authorized. Review the paired agent's permissions in Tiny Clips.",
        "automation_disabled" => "Enable Agent Control in Tiny Clips Settings.",
        "not_supported" => "The app does not support the requested command or protocol. Check app and plugin versions.",
        "invalid_config" => "The selected pairing config is unreadable or malformed. Repair it or select another config.",
        "protocol" => "The app returned malformed capability metadata.",
        _ => $"The diagnostic failed ({code}). Check Tiny Clips and its local Agent Control connection.",
    };
}
