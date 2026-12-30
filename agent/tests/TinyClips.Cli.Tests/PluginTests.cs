using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TinyClips.Cli.Tests;

public class PluginTests
{
    static readonly string RepoRoot = FindRepoRoot();
    static readonly string PluginRoot = RepoRoot;

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "plugin.json")))
                return dir.FullName;
        }
        throw new InvalidOperationException("Could not find plugin.json above the test output.");
    }

    static JsonObject Read(string file) => JsonNode.Parse(File.ReadAllText(Path.Combine(PluginRoot, file)))!.AsObject();

    [Fact]
    public void ManifestTargetsAgentPlugins1AndHasAReleasePinnedMarketplaceSource()
    {
        var manifest = Read("plugin.json");
        string[] allowed = ["$schema", "name", "version", "description", "author", "homepage", "repository", "license", "keywords", "extensions"];
        Assert.All(manifest.Select(p => p.Key), key => Assert.Contains(key, allowed));
        Assert.Equal("https://agent-plugins.org/schemas/1.0.0/plugin.schema.json", (string?)manifest["$schema"]);
        Assert.Equal("tinyclips", (string?)manifest["name"]);

        var csproj = XDocument.Load(Path.Combine(RepoRoot, "agent", "src", "TinyClips.Cli", "TinyClips.Cli.csproj"));
        var packageVersion = csproj.Descendants("PackageVersion").Single().Value;
        Assert.Equal(packageVersion, (string?)manifest["version"]);
        var registry = JsonNode.Parse(File.ReadAllText(Path.Combine(
            RepoRoot, "agent", "src", "TinyClips.Cli", ".mcp", "server.json")))!;
        Assert.Equal(packageVersion, (string?)registry["version"]);
        var package = Assert.Single(registry["packages"]!.AsArray());
        Assert.Equal("TinyClips", (string?)package!["identifier"]);
        Assert.Equal(packageVersion, (string?)package["version"]);
        var marketplace = Read(Path.Combine(".github", "plugin", "marketplace.json"));
        var entry = Assert.Single(marketplace["plugins"]!.AsArray(), p => (string?)p!["name"] == "tinyclips");
        Assert.Matches(@"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$", (string?)entry!["version"]);
        var source = entry["source"]!.AsObject();
        Assert.Equal("github", (string?)source["source"]);
        Assert.Equal("jamesmontemagno/tiny-clips", (string?)source["repo"]);
        Assert.Equal(".", (string?)source["path"]);
        Assert.Contains((string?)source["ref"], new[] { "main", $"agent-v{(string?)entry["version"]}" });
        Assert.Matches("^[0-9a-f]{40}$", (string?)source["sha"]);
    }

    [Fact]
    public void RepositorySettingsRegisterMarketplaceWithoutEnablingThePlugin()
    {
        var settings = Read(Path.Combine(".github", "copilot", "settings.json"));
        var marketplace = settings["extraKnownMarketplaces"]!["tinyclips"]!;
        Assert.Equal("github", (string?)marketplace["source"]!["source"]);
        Assert.Equal("jamesmontemagno/tiny-clips", (string?)marketplace["source"]!["repo"]);
        Assert.False(settings.ContainsKey("enabledPlugins"));
    }

    [Fact]
    public void McpConfigLaunchesThePublishedTool()
    {
        var mcp = Read("mcp.json");
        Assert.Equal(["$schema", "mcpServers"], mcp.Select(p => p.Key).Order());
        Assert.Equal("https://agent-plugins.org/schemas/1.0.0/mcp.schema.json", (string?)mcp["$schema"]);
        var server = mcp["mcpServers"]!["tinyclips"]!.AsObject();
        Assert.Equal("stdio", (string?)server["type"]);
        Assert.Equal("dotnet", (string?)server["command"]);
        var version = (string)Read("plugin.json")["version"]!;
        Assert.Equal(["dnx", $"TinyClips@{version}", "--verbosity", "quiet", "--yes", "--", "mcp"],
            server["args"]!.AsArray().Select(a => (string)a!));
    }

    [Fact]
    public void SkillReferencesRemainPortableAndCommandNamesExist()
    {
        var knownTools = McpServer.ListTools("macos").Concat(McpServer.ListTools("windows")).Select(tool => tool.Name).ToHashSet();
        foreach (var skill in Directory.GetDirectories(Path.Combine(PluginRoot, "skills")))
        foreach (var file in Directory.GetFiles(skill, "*.md", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match link in Regex.Matches(text, @"\[[^\]]+\]\(([^)#]+)(?:#[^)]*)?\)"))
            {
                var target = link.Groups[1].Value;
                if (Uri.TryCreate(target, UriKind.Absolute, out _)) continue;
                var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, target));
                Assert.StartsWith(skill + Path.DirectorySeparatorChar, resolved);
                Assert.True(File.Exists(resolved), $"Missing portable reference: {target}");
            }
            foreach (Match tool in Regex.Matches(text, @"\btinyclips_[a-z][A-Za-z0-9_]*"))
                Assert.Contains(tool.Value, knownTools);
            foreach (Match command in Regex.Matches(text, @"\b(?:app|capture|editor|recording|library|studio|settings|notifications)\.[a-zA-Z][a-zA-Z0-9.]*[a-zA-Z0-9]\b"))
                Assert.True(Contract.Current.Find(command.Value) is not null ||
                    command.Value == Discovery.LibraryQueryFeature || command.Value == Discovery.VoiceCleanupFeature ||
                    Contract.Current.Commands.Any(entry => entry.Name.StartsWith(command.Value + ".", StringComparison.Ordinal)),
                    $"Unknown Skill command: {command.Value}");
        }
    }

    [Fact]
    public void SkillsFollowTheAgentSkillsNamingRules()
    {
        var skills = Directory.GetDirectories(Path.Combine(PluginRoot, "skills"));
        Assert.NotEmpty(skills);
        foreach (var dir in skills)
        {
            var folder = Path.GetFileName(dir);
            var text = File.ReadAllText(Path.Combine(dir, "SKILL.md"));
            var frontmatter = Regex.Match(text, "^---\\r?\\n(.*?)\\r?\\n---", RegexOptions.Singleline);
            Assert.True(frontmatter.Success, $"{folder} is missing frontmatter");
            var name = Regex.Match(frontmatter.Groups[1].Value, "^name:\\s*(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
            var description = Regex.Match(frontmatter.Groups[1].Value, "^description:\\s*(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
            Assert.Equal(folder, name);
            Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", name);
            Assert.InRange(name.Length, 1, 64);
            Assert.InRange(description.Length, 1, 1024);
        }
    }

    [Fact]
    public void ToolEmbedsEverySkillFileWithAToolsetMapping()
    {
        var skillsRoot = Path.Combine(PluginRoot, "skills");
        var onDisk = Directory.GetFiles(skillsRoot, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(skillsRoot, file).Replace('\\', '/'), File.ReadAllText);
        var embedded = EmbeddedSkills.All
            .SelectMany(skill => skill.Files.Select(file => (Path: $"{skill.Name}/{file.Path}", file.Text)))
            .ToDictionary(file => file.Path, file => file.Text);
        Assert.Equal(onDisk.Keys.Order(), embedded.Keys.Order());
        Assert.All(onDisk, file => Assert.Equal(file.Value, embedded[file.Key]));
        var toolsets = Contract.Current.Toolsets.Select(toolset => toolset.Id).ToHashSet();
        Assert.All(EmbeddedSkills.All, skill => Assert.All(skill.Toolsets, toolset => Assert.Contains(toolset, toolsets)));
        Assert.All(McpSettings.Presets, preset => Assert.All(preset.Value, toolset => Assert.Contains(toolset, toolsets)));
        Assert.All(McpSettings.Presets.Keys, name => Assert.DoesNotContain(name, toolsets));
        Assert.All(McpPrompts.All, prompt => Assert.Contains(prompt.Skill, EmbeddedSkills.SkillToolsets.Keys));
    }

    [Fact]
    public void PluginConfigKeepsSkillsOffOverMcpBecauseThePluginInstallsThem()
    {
        var server = Read("mcp.json")["mcpServers"]!["tinyclips"]!.AsObject();
        Assert.Equal("off", (string?)server["env"]?["TINYCLIPS_MCP_SKILLS"]);
    }
}
