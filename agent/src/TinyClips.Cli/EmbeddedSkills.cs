using System.Text;

namespace TinyClips.Cli;

internal sealed record SkillFile(string Path, string Text);

internal sealed record EmbeddedSkill(string Name, IReadOnlyList<string> Toolsets, IReadOnlyList<SkillFile> Files)
{
    public string Uri => $"skill://{Name}/SKILL.md";

    public string Markdown => Files.Single(file => file.Path == "SKILL.md").Text;
}

/// <summary>The repository's workflow Skills (skills/), embedded in the tool so MCP can serve them.</summary>
internal static class EmbeddedSkills
{
    private const string Prefix = "TinyClips.Cli.skills/";

    /// <summary>The toolsets each Skill drives. A Skill is served when any of them is enabled.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> SkillToolsets = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["tinyclips-setup"] = [McpSettings.CoreToolset],
        ["tinyclips-capture"] = ["capture", "editor"],
        ["tinyclips-library"] = ["library"],
        ["tinyclips-record-demo"] = ["record"],
        ["tinyclips-studio"] = ["studio", "studio-plan", "styles"],
    };

    private static readonly Lazy<IReadOnlyList<EmbeddedSkill>> Embedded = new(Load);

    public static IReadOnlyList<EmbeddedSkill> All => Embedded.Value;

    public static EmbeddedSkill Find(string name) => All.Single(skill => skill.Name == name);

    public static IEnumerable<EmbeddedSkill> For(McpSettings settings) =>
        All.Where(skill => skill.Toolsets.Any(settings.Toolsets.Contains));

    private static IReadOnlyList<EmbeddedSkill> Load()
    {
        var assembly = typeof(EmbeddedSkills).Assembly;
        var files = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(name =>
            {
                var relative = name[Prefix.Length..].Replace('\\', '/');
                using var stream = assembly.GetManifestResourceStream(name)!;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return (Skill: relative[..relative.IndexOf('/')], File: new SkillFile(relative[(relative.IndexOf('/') + 1)..], reader.ReadToEnd()));
            });
        return files.GroupBy(entry => entry.Skill, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new EmbeddedSkill(
                group.Key,
                SkillToolsets.TryGetValue(group.Key, out var toolsets)
                    ? toolsets
                    : throw new InvalidOperationException($"Skill {group.Key} has no toolset mapping."),
                group.Select(entry => entry.File).OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()))
            .ToArray();
    }
}
