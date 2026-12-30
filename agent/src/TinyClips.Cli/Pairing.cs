using System.Text.Json.Nodes;

namespace TinyClips.Cli;

/// <summary>Requests pairing through the app's in-app approval and saves the granted token (CLI and MCP).</summary>
internal static class Pairing
{
    /// <summary>
    /// Sends session.pair, waits for the user to approve it in Tiny Clips, then saves the token to the pairing config.
    /// The result never contains the token. <paramref name="waiting"/> runs before each status poll with its zero-based attempt.
    /// </summary>
    public static async Task<JsonObject> PairAsync(
        CliEnvironment env, string clientName, IReadOnlyList<string> scopes,
        Func<int, CancellationToken, Task>? waiting, CancellationToken cancellationToken)
    {
        var pairing = await AutomationClient.SendAsync(env, "session.pair", new JsonObject
        {
            ["clientName"] = clientName,
            ["scopes"] = new JsonArray(scopes.Select(s => (JsonNode)s).ToArray()),
        }, useToken: false, cancellationToken);
        var pairingId = pairing["pairingId"]?.GetValue<string>() ?? throw new AutomationException("protocol", "Tiny Clips did not return a pairing id.");

        var deadline = DateTime.UtcNow + env.PairTimeout;
        for (var attempt = 0; DateTime.UtcNow < deadline; attempt++)
        {
            if (waiting is not null) await waiting(attempt, cancellationToken);
            var status = await AutomationClient.SendAsync(env, "session.pairStatus", new JsonObject { ["pairingId"] = pairingId }, useToken: false, cancellationToken);
            switch (status["status"]?.GetValue<string>())
            {
                case "approved":
                {
                    var granted = status["scopes"]?.DeepClone() ?? new JsonArray(scopes.Select(s => (JsonNode)s).ToArray());
                    var config = AgentConfig.Read(env);
                    config["token"] = status["token"]?.GetValue<string>() ?? throw new AutomationException("protocol", "Tiny Clips did not return a token.");
                    config["scopes"] = granted.DeepClone();
                    config["clientName"] = clientName;
                    AgentConfig.Write(env, config);
                    return new JsonObject
                    {
                        ["paired"] = true,
                        ["clientName"] = clientName,
                        ["scopes"] = granted,
                        ["config"] = env.ConfigPath(),
                    };
                }
                case "denied":
                    throw new AutomationException("approval_denied", "Pairing was declined in Tiny Clips.");
            }
            await Task.Delay(env.PollInterval, cancellationToken);
        }
        throw new AutomationException("approval_denied", "Pairing was not approved in time.");
    }
}
