namespace TinyClips.Cli;

/// <summary>Launch-time MCP options. They stay fixed for the process, so the tool list never changes per request.</summary>
internal sealed record McpSettings(IReadOnlySet<string> Toolsets, bool ReadOnly, bool Skills)
{
    internal const string Usage = "Usage: tinyclips mcp [--toolsets all|essentials|<toolset>,...] [--read-only] [--skills on|off]";
    internal const string CoreToolset = "core";

    /// <summary>Named groups of toolsets. "all" is every toolset; core is always added.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Presets = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["essentials"] = ["capture", "record", "library", "editor"],
    };

    public static McpSettings Default { get; } = new(AllToolsetIds(), ReadOnly: false, Skills: true);

    public bool HasAllToolsets => Contract.Current.Toolsets.All(toolset => Toolsets.Contains(toolset.Id));

    public static McpSettings Parse(IReadOnlyDictionary<string, string?> flags, IReadOnlyList<string> rest, CliEnvironment env)
    {
        if (rest.Count > 0) throw new UsageException($"Unexpected argument \"{rest[0]}\". {Usage}");
        var unknown = flags.Keys.Where(key => key is not ("toolsets" or "read-only" or "skills")).ToArray();
        if (unknown.Length > 0) throw new UsageException($"Unknown option(s): {string.Join(", ", unknown.Select(key => "--" + key))}. {Usage}");

        var toolsets = flags.TryGetValue("toolsets", out var toolsetFlag)
            ? ParseToolsets(toolsetFlag ?? throw new UsageException($"--toolsets needs a value. {Usage}"), "--toolsets")
            : env.GetVariable("TINYCLIPS_MCP_TOOLSETS") is { Length: > 0 } toolsetVariable
                ? ParseToolsets(toolsetVariable, "TINYCLIPS_MCP_TOOLSETS")
                : AllToolsetIds();
        var readOnly = flags.TryGetValue("read-only", out var readOnlyFlag)
            ? readOnlyFlag is null || ParseSwitch(readOnlyFlag, "--read-only")
            : env.GetVariable("TINYCLIPS_MCP_READ_ONLY") is { Length: > 0 } readOnlyVariable && ParseSwitch(readOnlyVariable, "TINYCLIPS_MCP_READ_ONLY");
        var skills = flags.TryGetValue("skills", out var skillsFlag)
            ? ParseSwitch(skillsFlag ?? throw new UsageException($"--skills needs on or off. {Usage}"), "--skills")
            : env.GetVariable("TINYCLIPS_MCP_SKILLS") is not { Length: > 0 } skillsVariable || ParseSwitch(skillsVariable, "TINYCLIPS_MCP_SKILLS");
        return new McpSettings(toolsets, readOnly, skills);
    }

    private static HashSet<string> AllToolsetIds() =>
        Contract.Current.Toolsets.Select(toolset => toolset.Id).ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> ParseToolsets(string value, string source)
    {
        var requested = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (requested.Length == 0) throw new UsageException($"{source} needs at least one toolset, or all.");
        if (requested.Contains("all", StringComparer.Ordinal)) return AllToolsetIds();
        var known = AllToolsetIds();
        var expanded = requested.SelectMany(id => Presets.TryGetValue(id, out var preset) ? preset : [id]).ToArray();
        var unknown = expanded.Where(id => !known.Contains(id)).ToArray();
        if (unknown.Length > 0)
            throw new UsageException($"Unknown toolset(s) in {source}: {string.Join(", ", unknown)}. Known: {KnownNames}.");
        return expanded.Append(CoreToolset).ToHashSet(StringComparer.Ordinal);
    }

    internal static string KnownNames =>
        string.Join(", ", new[] { "all" }.Concat(Presets.Keys).Concat(Contract.Current.Toolsets.Select(t => t.Id)));

    private static bool ParseSwitch(string value, string source) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "on" or "yes" => true,
        "0" or "false" or "off" or "no" => false,
        _ => throw new UsageException($"{source} must be on or off (true/false, 1/0)."),
    };
}
