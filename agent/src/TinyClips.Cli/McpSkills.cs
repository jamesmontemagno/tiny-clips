#pragma warning disable MCPEXP005 // The MCP Skills extension (SEP-2640) is experimental in the C# SDK.
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Extensions.Skills;

namespace TinyClips.Cli;

/// <summary>Serves the embedded workflow Skills through the io.modelcontextprotocol/skills extension.</summary>
internal static class McpSkills
{
    public static IMcpServerBuilder WithTinyClipsSkills(this IMcpServerBuilder builder, McpSettings settings) =>
        builder.WithSkillPackages(EmbeddedSkills.For(settings).Select(skill => McpServerSkillPackage.Create(
            skill.Files.Select(file => McpServerSkillFile.FromText(file.Path, file.Text)),
            new McpServerSkillPackageCreateOptions { Uri = skill.Uri })).ToArray());
}
