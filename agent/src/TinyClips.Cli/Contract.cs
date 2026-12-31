using System.Text.Json;
using System.Text.Json.Nodes;

namespace TinyClips.Cli;

internal sealed record ParamSpec(string? Type, IReadOnlyList<string>? Enum, JsonNode? Default, bool Required, JsonObject Schema);

internal sealed record CommandSpec(
    string Name,
    string Scope,
    IReadOnlyList<string> AdditionalScopes,
    string Description,
    IReadOnlyDictionary<string, ParamSpec> Params,
    IReadOnlyList<string> Platforms)
{
    public string? Title { get; init; }
    public string? Toolset { get; init; }
    public bool Idempotent { get; init; }
}

internal sealed record ToolsetSpec(string Id, string Title, string Description);

internal sealed class Contract
{
    private static readonly Lazy<Contract> Embedded = new(LoadEmbedded);

    public static Contract Current => Embedded.Value;

    public required int ProtocolVersion { get; init; }
    public required IReadOnlyDictionary<string, string> Scopes { get; init; }
    public required IReadOnlyList<string> SensitiveScopes { get; init; }
    public IReadOnlyList<string> RetiredScopes { get; init; } = [];
    public required IReadOnlyList<CommandSpec> Commands { get; init; }
    public IReadOnlyList<ToolsetSpec> Toolsets { get; init; } = [];
    public IReadOnlyDictionary<string, JsonObject> ResultSchemas { get; init; } = new Dictionary<string, JsonObject>();

    public static string? CurrentPlatform =>
        OperatingSystem.IsWindows() ? "windows" :
        OperatingSystem.IsMacOS() ? "macos" : null;

    public IEnumerable<CommandSpec> CommandsForPlatform(string? platform) =>
        Commands.Where(command =>
            command.Platforms.Count == 0 ||
            platform is null ||
            command.Platforms.Contains(platform, StringComparer.OrdinalIgnoreCase));

    public CommandSpec? Find(string name) => Commands.FirstOrDefault(c => c.Name == name);

    public bool IsSensitive(CommandSpec command) =>
        SensitiveScopes.Contains(command.Scope) || command.AdditionalScopes.Any(SensitiveScopes.Contains);

    public static string ToolName(string commandName) => "tinyclips_" + commandName.Replace('.', '_');

    public CommandSpec? FromToolName(string toolName) =>
        toolName.StartsWith("tinyclips_", StringComparison.Ordinal)
            ? Commands.FirstOrDefault(c => c.Name.Replace('.', '_') == toolName["tinyclips_".Length..])
            : null;

    public static Contract Parse(string json)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        var commands = root["commands"]!.AsArray().Select(node =>
        {
            var command = node!.AsObject();
            var parameters = new Dictionary<string, ParamSpec>();
            foreach (var (key, value) in command["params"]?.AsObject() ?? [])
            {
                var spec = value!.AsObject();
                var required = spec["required"] is JsonValue requiredValue &&
                    requiredValue.TryGetValue<bool>(out var requiredFlag) && requiredFlag;
                var schema = (JsonObject)spec.DeepClone();
                if (spec["required"] is JsonValue) schema.Remove("required");
                parameters[key] = new ParamSpec(
                    spec["type"]?.GetValue<string>(),
                    spec["enum"]?.AsArray().Select(e => e!.GetValue<string>()).ToArray(),
                    spec["default"]?.DeepClone(),
                    required,
                    schema);
            }
            return new CommandSpec(
                command["name"]!.GetValue<string>(),
                command["scope"]!.GetValue<string>(),
                command["additionalScopes"]?.AsArray().Select(s => s!.GetValue<string>()).ToArray() ?? [],
                command["description"]!.GetValue<string>(),
                parameters,
                command["platforms"]?.AsArray().Select(p => p!.GetValue<string>()).ToArray() ?? [])
            {
                Title = command["title"]?.GetValue<string>(),
                Toolset = command["toolset"]?.GetValue<string>(),
                Idempotent = command["idempotent"]?.GetValue<bool>() ?? false,
            };
        }).ToArray();

        return new Contract
        {
            ProtocolVersion = root["protocolVersion"]!.GetValue<int>(),
            Scopes = root["scopes"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>()),
            SensitiveScopes = root["sensitiveScopes"]!.AsArray().Select(s => s!.GetValue<string>()).ToArray(),
            RetiredScopes = root["retiredScopes"]?.AsArray().Select(s => s!.GetValue<string>()).ToArray() ?? [],
            Commands = commands,
            Toolsets = root["toolsets"]?.AsObject().Select(p => new ToolsetSpec(
                p.Key, p.Value!["title"]!.GetValue<string>(), p.Value!["description"]!.GetValue<string>())).ToArray() ?? [],
            ResultSchemas = root["resultSchemas"]?.AsObject().ToDictionary(p => p.Key, p => p.Value!.AsObject())
                ?? new Dictionary<string, JsonObject>(),
        };
    }

    public JsonObject? OutputSchema(string name, bool imageMetadata = false)
    {
        if (!ResultSchemas.TryGetValue(name, out var source)) return null;
        var result = (JsonObject)source.DeepClone();
        if (imageMetadata && name == "library.preview")
        {
            result["properties"]!.AsObject().Remove("data");
            var required = result["required"]!.AsArray();
            required.Remove(required.First(node => node?.GetValue<string>() == "data"));
        }
        return WithErrorSchema(result);
    }

    internal static JsonObject WithErrorSchema(JsonObject result) =>
        new()
        {
            ["type"] = "object",
            ["anyOf"] = new JsonArray(result, JsonNode.Parse("""
                {"type":"object","properties":{"error":{"type":"object","properties":{"code":{"type":"string"},"message":{"type":"string"}},"required":["code","message"]}},"required":["error"],"additionalProperties":false}
                """)),
        };

    internal string? ValidateResult(string name, JsonObject value) =>
        ResultSchemas.TryGetValue(name, out var schema) ? ValidateValue(value, schema, "result") : null;

    public static JsonObject InputSchema(CommandSpec command)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (key, spec) in command.Params)
        {
            var property = (JsonObject)spec.Schema.DeepClone();
            if (spec.Type == "any") property.Remove("type");
            properties[key] = property;
            if (spec.Required) required.Add(key);
        }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        if (required.Count > 0) schema["required"] = required;
        return schema;
    }

    public static string? Validate(CommandSpec command, JsonObject parameters)
    {
        if (command.Name == "app.open" && parameters.ContainsKey("guideTopic"))
        {
            if (parameters["guideTopic"] is null) return "\"guideTopic\" must be string.";
            if (parameters["window"] is not JsonValue window ||
                !window.TryGetValue<string>(out var windowName) || windowName != "guide")
                return "\"guideTopic\" is valid only when window is guide.";
        }
        foreach (var (key, spec) in command.Params)
        {
            if (!parameters.TryGetPropertyValue(key, out var value) || value is null)
            {
                if (spec.Required) return $"Missing required parameter \"{key}\".";
                continue;
            }

            if (ValidateValue(value, spec.Schema, key) is { } error) return error;
        }

        var unknown = parameters.Select(p => p.Key).Where(k => !command.Params.ContainsKey(k)).ToArray();
        return unknown.Length > 0 ? $"Unknown parameter(s): {string.Join(", ", unknown)}." : null;
    }

    private static string? ValidateValue(JsonNode value, JsonObject schema, string path)
    {
        var kind = value.GetValueKind();
        bool MatchesType(string? type) => type switch
        {
            "string" => kind == JsonValueKind.String,
            "integer" => kind == JsonValueKind.Number && value.AsValue().TryGetValue<long>(out _),
            "number" => kind == JsonValueKind.Number && value.AsValue().TryGetValue<double>(out var number) && double.IsFinite(number),
            "boolean" => kind is JsonValueKind.True or JsonValueKind.False,
            "object" => kind == JsonValueKind.Object,
            "array" => kind == JsonValueKind.Array,
            "null" => kind == JsonValueKind.Null,
            _ => true,
        };
        var typeNode = schema["type"];
        var type = typeNode is JsonArray choices
            ? string.Join(" or ", choices.Select(c => c!.GetValue<string>()))
            : typeNode?.GetValue<string>();
        var matchesType = typeNode is JsonArray types
            ? types.Any(t => MatchesType(t!.GetValue<string>()))
            : MatchesType(type);
        if (!matchesType)
            return $"\"{path}\" must be {(type == "boolean" ? "true or false" : type)}.";

        if (kind == JsonValueKind.String && schema["minLength"]?.GetValue<int>() is { } length &&
            value.GetValue<string>().Length < length)
            return $"\"{path}\" must contain at least {length} character(s).";

        if (schema["enum"] is JsonArray values &&
            !values.Any(candidate => JsonNode.DeepEquals(candidate, value)))
        {
            return $"\"{path}\" must be one of: {string.Join(", ", values.Select(v => v?.ToJsonString()))}.";
        }

        if (kind == JsonValueKind.Number &&
            value.AsValue().TryGetValue<double>(out var numericValue))
        {
            if (schema["minimum"]?.GetValue<double>() is { } minimum && numericValue < minimum)
                return $"\"{path}\" must be at least {minimum}.";
            if (schema["exclusiveMinimum"]?.GetValue<double>() is { } exclusive && numericValue <= exclusive)
                return $"\"{path}\" must be greater than {exclusive}.";
            if (schema["maximum"]?.GetValue<double>() is { } maximum && numericValue > maximum)
                return $"\"{path}\" must be at most {maximum}.";
            if (schema["multipleOf"]?.GetValue<double>() is { } multiple && numericValue % multiple != 0)
                return $"\"{path}\" must be a multiple of {multiple}.";
        }

        if (value is JsonArray array)
        {
            if (schema["minItems"]?.GetValue<int>() is { } minimum && array.Count < minimum)
                return $"\"{path}\" must contain at least {minimum} item(s).";
            if (schema["items"] is JsonObject itemSchema)
            {
                for (var index = 0; index < array.Count; index++)
                {
                    if (array[index] is not { } item) return $"\"{path}[{index}]\" cannot be null.";
                    if (ValidateValue(item, itemSchema, $"{path}[{index}]") is { } error) return error;
                }
            }
        }

        if (value is JsonObject obj && schema["properties"] is JsonObject properties)
        {
            if (schema["required"] is JsonArray requiredProperties)
            {
                foreach (var required in requiredProperties)
                {
                    if (required?.GetValue<string>() is { } requiredName &&
                        (!obj.TryGetPropertyValue(requiredName, out var requiredValue) || requiredValue is null))
                    {
                        return $"Missing required parameter \"{path}.{requiredName}\".";
                    }
                }
            }

            foreach (var (key, child) in obj)
            {
                if (!properties.TryGetPropertyValue(key, out var propertySchema))
                {
                    if (schema["additionalProperties"]?.GetValue<bool>() == false)
                        return $"Unknown parameter \"{path}.{key}\".";
                    continue;
                }
                if (propertySchema is JsonValue flag && flag.TryGetValue<bool>(out var allowedProperty) && !allowedProperty)
                    return $"\"{path}.{key}\" is not allowed.";
                if (child is null)
                {
                    if (propertySchema?["type"] is JsonArray allowed && allowed.Any(t => t?.GetValue<string>() == "null"))
                        continue;
                    return $"\"{path}.{key}\" cannot be null.";
                }
                if (propertySchema is JsonObject childSchema &&
                    ValidateValue(child, childSchema, $"{path}.{key}") is { } error)
                    return error;
            }
        }

        if (schema["if"] is JsonObject condition)
        {
            var branch = ValidateValue(value, condition, path) is null ? "then" : "else";
            if (schema[branch] is JsonObject rules) return ValidateValue(value, rules, path);
        }

        return null;
    }

    private static Contract LoadEmbedded()
    {
        using var stream = typeof(Contract).Assembly.GetManifestResourceStream("TinyClips.Cli.commands.json")
            ?? throw new InvalidOperationException("commands.json is missing from the tinyclips tool.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}
