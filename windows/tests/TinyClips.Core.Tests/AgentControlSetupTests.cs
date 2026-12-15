using System.Text.Json.Nodes;
using TinyClips.App;
using TinyClips.Core.Automation;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.Core.Tests;

public sealed class AgentControlSetupTests
{
    [Fact]
    public void NightlyCommandsAndMcpUseTheListeningPipeAndSeparatePairing()
    {
        var setup = new AgentControlSetup(IsNightly: true);
        var command = setup.Command("tinyclips status");
        var env = JsonNode.Parse(setup.McpConfiguration())!["mcpServers"]!["tinyclips"]!["env"]!;
        Assert.NotEqual(AutomationPipeServer.DefaultPipeName, setup.PipeName);
        Assert.Equal(@"\\.\pipe\" + setup.PipeName, (string?)env["TINYCLIPS_AUTOMATION_ENDPOINT"]);
        var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyClips", "agent-nightly.json");
        Assert.Equal(config, (string?)env["TINYCLIPS_AGENT_CONFIG"]);
        Assert.Contains($"$env:TINYCLIPS_AUTOMATION_ENDPOINT = '{setup.Endpoint.Replace("'", "''")}'", command);
        Assert.Contains($"$env:TINYCLIPS_AGENT_CONFIG = '{config.Replace("'", "''")}'", command);
        Assert.EndsWith("tinyclips status", command);

        var release = new AgentControlSetup(IsNightly: false);
        Assert.Equal("tinyclips status", release.Command("tinyclips status"));
        Assert.Null(JsonNode.Parse(release.McpConfiguration())!["mcpServers"]!["tinyclips"]!["env"]);
    }

    [Fact]
    public void FirstEnableRequestsSetupOnlyOnce()
    {
        var settings = new MemorySettings();

        Assert.False(AgentControlService.UpdateEnabledSetting(settings, false));
        Assert.Null(settings.Get<bool?>(AgentControlService.EnabledSettingKey, null));
        Assert.True(AgentControlService.UpdateEnabledSetting(settings, true));
        Assert.True(settings.Get<bool?>(AgentControlService.EnabledSettingKey, null));
        Assert.False(AgentControlService.UpdateEnabledSetting(settings, true));
        Assert.False(AgentControlService.UpdateEnabledSetting(settings, false));
        Assert.False(AgentControlService.UpdateEnabledSetting(settings, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingPreferenceDoesNotRequestSetup(bool enabled)
    {
        var settings = new MemorySettings();
        settings.Set(AgentControlService.EnabledSettingKey, enabled);

        Assert.False(AgentControlService.UpdateEnabledSetting(settings, true));
        Assert.True(settings.Get<bool?>(AgentControlService.EnabledSettingKey, null));
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

        public AppTheme Theme { get; set; }
        public string SaveDirectory { get; set; } = string.Empty;

        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;

        public void Set<T>(string key, T value) => _values[key] = value;
    }
}
