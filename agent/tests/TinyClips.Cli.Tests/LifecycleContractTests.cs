using System.Text.Json.Nodes;

namespace TinyClips.Cli.Tests;

/// <summary>
/// The contract's lifecycles table describes what agents can poll for. It must only name
/// commands, states, platforms and errors the rest of the contract defines.
/// </summary>
public class LifecycleContractTests
{
    private static readonly JsonObject Root = LoadRoot();

    public static TheoryData<string> LifecycleNames()
    {
        var names = new TheoryData<string>();
        foreach (var (name, _) in Root["lifecycles"]!.AsObject())
        {
            names.Add(name);
        }
        return names;
    }

    [Fact]
    public void RecordingScrollingCaptureAndExportJobsHaveLifecycles() =>
        Assert.Equal(
            ["recording", "scrollingCapture", "studioExport"],
            Root["lifecycles"]!.AsObject().Select(pair => pair.Key).Order());

    [Theory]
    [MemberData(nameof(LifecycleNames))]
    public void LifecycleNamesOnlyKnownCommandsStatesPlatformsAndErrors(string name)
    {
        var lifecycle = Root["lifecycles"]![name]!.AsObject();
        var contract = Contract.Current;
        var states = Strings(lifecycle["states"]);
        var terminal = Strings(lifecycle["terminal"]);

        var status = contract.Find(lifecycle["status"]!.GetValue<string>());
        Assert.NotNull(status);
        Assert.Equal("read", status.Scope);
        Assert.Contains(lifecycle["initial"]!.GetValue<string>(), states);
        Assert.All(terminal, state => Assert.Contains(state, states));
        if (lifecycle["rejectedWith"] is { } rejectedWith)
        {
            Assert.True(Root["errors"]!.AsObject().ContainsKey(rejectedWith.GetValue<string>()));
        }

        // The status command reports exactly these states.
        var stateSchema = Root["resultSchemas"]![status.Name]?["properties"]?["state"];
        Assert.NotNull(stateSchema);
        Assert.Equal(states.Order(), Strings(stateSchema["enum"]).Order());

        foreach (var transition in lifecycle["transitions"]!.AsArray().Select(node => node!.AsObject()))
        {
            var commandName = transition["command"]?.GetValue<string>();
            var eventName = transition["event"]?.GetValue<string>();
            Assert.True(commandName is null != eventName is null, $"{name}: a transition is a command or an event.");
            var from = Strings(transition["from"]);
            var to = Strings(transition["to"]);
            Assert.All(from.Concat(to), state => Assert.Contains(state, states));
            Assert.NotEmpty(to);

            var platforms = Strings(transition["platforms"]);
            Assert.All(platforms, platform => Assert.Contains(platform, new[] { "macos", "windows" }));
            if (commandName is not null)
            {
                var command = contract.Find(commandName);
                Assert.True(command is not null, $"{name}: {commandName} is not a contract command.");
                Assert.All(platforms, platform => Assert.Contains(command, contract.CommandsForPlatform(platform)));
            }
            else
            {
                // Only a command creates an instance.
                Assert.NotEmpty(from);
            }

            // A terminal state is final: nothing moves a job out of it.
            foreach (var state in from.Where(terminal.Contains))
            {
                Assert.Equal([state], to);
            }
        }

        var reachable = lifecycle["transitions"]!.AsArray().SelectMany(node => Strings(node!["to"]))
            .Append(lifecycle["initial"]!.GetValue<string>());
        Assert.All(states, state => Assert.Contains(state, reachable));
    }

    [Fact]
    public void ARecordingCanBeActedOnOnlyWhileItRecords()
    {
        var transitions = Root["lifecycles"]!["recording"]!["transitions"]!.AsArray().Select(node => node!.AsObject()).ToArray();
        string[] From(string command, string? platform = null) => transitions
            .Where(transition => transition["command"]?.GetValue<string>() == command
                && (transition["platforms"] is null || Strings(transition["platforms"]).Contains(platform)))
            .SelectMany(transition => Strings(transition["from"]))
            .Order()
            .ToArray();

        Assert.Equal(["paused", "recording"], From("recording.stop", "windows"));
        Assert.Equal(["paused", "recording"], From("recording.stop", "macos"));
        Assert.Equal(["paused", "recording"], From("recording.togglePause"));
        Assert.Equal(["paused", "recording"], From("recording.restart"));
        Assert.Equal(["paused", "recording"], From("recording.discard"));
        Assert.All(
            new[] { "recording.startVideo", "recording.startGif", "studio.timeline.record", "studio.plan.segment.record" },
            command => Assert.Equal(["idle"], From(command)));
    }

    private static string[] Strings(JsonNode? node) =>
        node?.AsArray().Select(value => value!.GetValue<string>()).ToArray() ?? [];

    private static JsonObject LoadRoot()
    {
        using var stream = typeof(Contract).Assembly.GetManifestResourceStream("TinyClips.Cli.commands.json")!;
        return JsonNode.Parse(stream)!.AsObject();
    }
}
