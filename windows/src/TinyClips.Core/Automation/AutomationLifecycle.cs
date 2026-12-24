using System.Text.Json;

namespace TinyClips.Core.Automation;

/// <summary>
/// One move in a contract lifecycle: a command an agent sends, or an event the app reports.
/// An empty <see cref="From"/> list means the command creates a new instance.
/// </summary>
public sealed record AutomationLifecycleTransition(
    string? Command,
    string? Event,
    IReadOnlyList<string> From,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Platforms)
{
    public bool AppliesTo(string platform) => Platforms.Count == 0 || Platforms.Contains(platform, StringComparer.Ordinal);
}

/// <summary>
/// The legal states and transitions of something an agent starts and then polls, from the
/// contract's <c>lifecycles</c> table: a recording, a scrolling capture, or an export job.
/// </summary>
public sealed record AutomationLifecycle(
    string Name,
    string Status,
    string Initial,
    IReadOnlyList<string> States,
    IReadOnlyList<string> Terminal,
    string? RejectedWith,
    IReadOnlyList<AutomationLifecycleTransition> Transitions)
{
    internal static IReadOnlyDictionary<string, AutomationLifecycle> ParseAll(JsonElement root)
    {
        var lifecycles = new Dictionary<string, AutomationLifecycle>(StringComparer.Ordinal);
        if (!root.TryGetProperty("lifecycles", out var element))
        {
            return lifecycles;
        }

        foreach (var lifecycle in element.EnumerateObject())
        {
            var value = lifecycle.Value;
            lifecycles[lifecycle.Name] = new AutomationLifecycle(
                lifecycle.Name,
                value.GetProperty("status").GetString()!,
                value.GetProperty("initial").GetString()!,
                Strings(value, "states"),
                Strings(value, "terminal"),
                value.TryGetProperty("rejectedWith", out var rejected) ? rejected.GetString() : null,
                value.GetProperty("transitions").EnumerateArray().Select(transition => new AutomationLifecycleTransition(
                    transition.TryGetProperty("command", out var command) ? command.GetString() : null,
                    transition.TryGetProperty("event", out var @event) ? @event.GetString() : null,
                    Strings(transition, "from"),
                    Strings(transition, "to"),
                    Strings(transition, "platforms"))).ToArray());
        }

        return lifecycles;
    }

    private static string[] Strings(JsonElement element, string name) =>
        element.TryGetProperty(name, out var values)
            ? values.EnumerateArray().Select(value => value.GetString()!).ToArray()
            : [];
}
