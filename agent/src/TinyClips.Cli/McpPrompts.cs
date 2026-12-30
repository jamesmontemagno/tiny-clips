using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace TinyClips.Cli;

internal sealed record PromptArgumentSpec(string Name, string Description, bool Required = false);

internal sealed record PromptSpec(
    string Name, string Title, string Description, string Skill, bool ReadOnly,
    IReadOnlyList<PromptArgumentSpec> Arguments, Func<IReadOnlyDictionary<string, string>, string> Task);

/// <summary>User-invoked prompts (slash commands) that start a Tiny Clips workflow with its Skill attached.</summary>
internal static class McpPrompts
{
    internal static readonly IReadOnlyList<PromptSpec> All =
    [
        new("setup", "Connect to Tiny Clips",
            "Check the Tiny Clips connection and pair this agent with only the access a task needs.",
            "tinyclips-setup", ReadOnly: true,
            [new("task", "What you want to do with Tiny Clips, so only the needed scopes are requested.")],
            args => "Connect to Tiny Clips" + (args.TryGetValue("task", out var task) ? $" so you can: {task}" : "") +
                ". Follow the attached tinyclips-setup Skill: run tinyclips_doctor first, and pair only if needed, requesting the fewest scopes."),
        new("screenshot", "Take a screenshot",
            "Capture a screen, window, or region, redact anything sensitive, and report the saved file.",
            "tinyclips-capture", ReadOnly: false,
            [
                new("target", "What to capture: a screen, an app window, or a region. Defaults to the main screen."),
                new("redact", "Anything to hide before sharing, such as email addresses or tokens."),
            ],
            args => $"Take a screenshot of {args.GetValueOrDefault("target", "the main screen")} with Tiny Clips." +
                (args.TryGetValue("redact", out var redact) ? $" Before sharing, redact: {redact}." : "") +
                " Follow the attached tinyclips-capture Skill and report the saved path."),
        new("record-demo", "Record a demo",
            "Record a short video, GIF, or Studio project that shows a workflow.",
            "tinyclips-record-demo", ReadOnly: false,
            [
                new("workflow", "What the recording should show.", Required: true),
                new("format", "video, gif, or studio. Defaults to video."),
            ],
            args => $"Record a {args.GetValueOrDefault("format", "video")} demo with Tiny Clips that shows: {args["workflow"]}." +
                " Follow the attached tinyclips-record-demo Skill, and confirm the target with me before recording."),
        new("find-capture", "Find a capture",
            "Find a saved screenshot, recording, or GIF in the Tiny Clips Library.",
            "tinyclips-library", ReadOnly: true,
            [new("query", "What you're looking for, such as part of a file name, a date range, or a kind.", Required: true)],
            args => $"Find the Tiny Clips capture that matches: {args["query"]}." +
                " Follow the attached tinyclips-library Skill and list the best matches with their paths."),
        new("polish-studio-project", "Polish a Studio project",
            "Inspect a Tiny Clips Studio project and suggest or apply edits such as zooms, captions, and trims.",
            "tinyclips-studio", ReadOnly: false,
            [
                new("project", "Project name or ID. Omit to choose from the most recent projects."),
                new("goal", "What to improve, such as zooms, captions, trimming, or export."),
            ],
            args => "Polish " + (args.TryGetValue("project", out var project) ? $"the Tiny Clips Studio project \"{project}\"" : "my most recent Tiny Clips Studio project") +
                (args.TryGetValue("goal", out var goal) ? $", focusing on: {goal}" : "") +
                ". Follow the attached tinyclips-studio Skill, and summarize the changes before exporting."),
    ];

    public static IEnumerable<PromptSpec> For(McpSettings settings) =>
        All.Where(prompt => (!settings.ReadOnly || prompt.ReadOnly) &&
            EmbeddedSkills.SkillToolsets[prompt.Skill].Any(settings.Toolsets.Contains));

    public static ListPromptsResult List(McpSettings settings) => new()
    {
        Prompts = For(settings).Select(prompt => new Prompt
        {
            Name = prompt.Name,
            Title = prompt.Title,
            Description = prompt.Description,
            Arguments = prompt.Arguments.Select(argument => new PromptArgument
            {
                Name = argument.Name, Description = argument.Description, Required = argument.Required,
            }).ToList(),
        }).ToList(),
        TimeToLive = TimeSpan.FromMinutes(5),
        CacheScope = CacheScope.Public,
    };

    public static GetPromptResult Get(GetPromptRequestParams request, McpSettings settings)
    {
        var prompt = For(settings).FirstOrDefault(candidate => candidate.Name == request.Name)
            ?? throw new McpProtocolException($"Unknown prompt: {request.Name}", McpErrorCode.InvalidParams);
        var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in request.Arguments ?? new Dictionary<string, JsonElement>())
        {
            if (prompt.Arguments.All(argument => argument.Name != key))
                throw new McpProtocolException($"Unknown argument \"{key}\" for prompt {prompt.Name}.", McpErrorCode.InvalidParams);
            if (value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } text)
                arguments[key] = text;
            else if (value.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                throw new McpProtocolException($"Argument \"{key}\" must be a string.", McpErrorCode.InvalidParams);
        }
        if (prompt.Arguments.FirstOrDefault(argument => argument.Required && !arguments.ContainsKey(argument.Name)) is { } missing)
            throw new McpProtocolException($"Missing required argument \"{missing.Name}\".", McpErrorCode.InvalidParams);

        var skill = EmbeddedSkills.Find(prompt.Skill);
        return new GetPromptResult
        {
            Description = prompt.Description,
            Messages =
            [
                new PromptMessage { Role = Role.User, Content = new TextContentBlock { Text = prompt.Task(arguments) } },
                new PromptMessage
                {
                    Role = Role.User,
                    Content = new EmbeddedResourceBlock
                    {
                        Resource = new TextResourceContents { Uri = skill.Uri, MimeType = "text/markdown", Text = skill.Markdown },
                    },
                },
            ],
        };
    }
}
