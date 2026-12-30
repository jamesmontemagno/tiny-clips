using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using TinyClips.Core.Automation;
using TinyClips.Core.Editing;
using TinyClips.Core.Studio;

namespace TinyClips.App;

/// <summary>
/// Shows pairing and sensitive-command approvals one at a time, on the UI thread. A prompt that is
/// cancelled (timeout, agent control turned off, client gone) closes and counts as denied.
/// </summary>
internal sealed class AutomationApprovalPrompt : IAutomationApprovalPrompt
{
    private readonly Func<DispatcherQueue?> _dispatcher;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public AutomationApprovalPrompt(Func<DispatcherQueue?> dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public async Task<IReadOnlyList<string>?> RequestPairingApprovalAsync(AutomationPairingRequest request, CancellationToken cancellationToken)
    {
        var contract = AutomationContract.Default;
        var choices = contract.Scopes
            .Select(s => new AutomationScopeChoice(
                s.Key,
                AutomationScopeChoice.Describe(s.Key, s.Value),
                contract.IsSensitiveScope(s.Key),
                request.Scopes.Contains(s.Key, StringComparer.Ordinal)))
            .ToArray();
        var content = new AutomationApprovalContent(
            Title: AppText.Get("ApprovalPairTitle"),
            Message: AppText.Format("ApprovalPairMessage", request.ClientName),
            ListHeader: AppText.Get("ApprovalPairOptions"),
            Items: [],
            Footnote: AppText.Get("ApprovalPairNote"),
            AllowText: AppText.Get("ApprovalAllow"),
            ScopeChoices: choices);
        return await ShowAsync(content, cancellationToken);
    }

    public async Task<bool> RequestCommandApprovalAsync(AutomationCommandContext context, CancellationToken cancellationToken)
    {
        var deletingProject = context.Command.Name == "studio.project.delete";
        var deletingStudioStyle = context.Command.Name == "studio.style.delete";
        var deletingScreenshotStyle = context.Command.Name == "screenshot.style.delete";
        var styleId = deletingStudioStyle || deletingScreenshotStyle ? context.GetString("styleId") : null;
        var styleName = styleId is null ? null : deletingStudioStyle
            ? App.Services.GetRequiredService<StudioStyleCatalog>().Find(styleId)?.Name
            : Guid.TryParse(styleId, out var screenshotStyleId)
                ? App.Services.GetRequiredService<ScreenshotLookCatalog>().Looks
                    .FirstOrDefault(style => style.Id == screenshotStyleId)?.Name
                : null;
        var target = context.Command.Name switch
        {
            "studio.project.delete" => context.GetString("projectId"),
            "studio.plan.take.delete" => context.GetString("takeId"),
            "studio.plan.template.delete" => context.GetString("templateId"),
            _ => context.GetString("path"),
        };
        var (description, allow) = context.Command.Name switch
        {
            "library.delete" => (AppText.Get("ApprovalRemoveCapture"), AppText.Get("ApprovalDelete")),
            "studio.project.delete" => (AppText.Get("ApprovalRemoveProject"), AppText.Get("ApprovalDeleteProject")),
            "studio.plan.take.delete" => (AppText.Get("ApprovalRemoveTake"), AppText.Get("ApprovalDelete")),
            "studio.plan.template.delete" => (AppText.Get("ApprovalRemoveTemplate"), AppText.Get("ApprovalDelete")),
            "studio.style.delete" => (AppText.Get("ApprovalRemoveStudioStyle"), AppText.Get("ApprovalDeleteStyle")),
            "screenshot.style.delete" => (AppText.Get("ApprovalRemoveShotStyle"), AppText.Get("ApprovalDeleteStyle")),
            "recording.discard" => (AppText.Get("ApprovalRecordingDiscard"), AppText.Get("ApprovalDiscard")),
            "recording.restart" => (AppText.Get("ApprovalRecordingRestart"), AppText.Get("ApprovalRestart")),
            "capture.scrolling.cancel" => (AppText.Get("ApprovalCancelScroll"), AppText.Get("ApprovalDiscard")),
            _ => (context.Command.Description, AppText.Get("ApprovalAllow")),
        };
        var targetHeader = styleId is not null
            ? AppText.Get("ApprovalStyleHeader")
            : target is null ? null : deletingProject ? AppText.Get("ApprovalProjectHeader")
            : context.Command.Name is "studio.plan.take.delete" or "studio.plan.template.delete" ? "ID:" : AppText.Get("ApprovalFile");
        var items = styleId is not null
            ? new[] { AppText.Format("ApprovalStyleName", styleName ?? AppText.Get("ApprovalMissing")), $"ID: {styleId}" }
            : target is null ? Array.Empty<string>() : new[] { target };
        var content = new AutomationApprovalContent(
            Title: AppText.Get("ApprovalQuestion"),
            Message: AppText.Format("ApprovalRequest", context.Client.Name, description),
            ListHeader: targetHeader,
            Items: items,
            Footnote: AppText.Format("ApprovalCommand", context.Command.Name),
            AllowText: allow);
        return await ShowAsync(content, cancellationToken) is not null;
    }

    /// <summary>Returns the chosen scopes (empty for a plain approval), or null if denied.</summary>
    private async Task<IReadOnlyList<string>?> ShowAsync(AutomationApprovalContent content, CancellationToken cancellationToken)
    {
        try
        {
            await _oneAtATime.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            if (_dispatcher() is not { } dispatcher || cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            var completion = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var queued = dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    completion.TrySetResult(await AutomationApprovalWindow.ShowAsync(content, cancellationToken));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Agent approval prompt failed: {ex}");
                    completion.TrySetResult(null);
                }
            });

            return queued ? await completion.Task : null;
        }
        finally
        {
            _oneAtATime.Release();
        }
    }
}

internal sealed record AutomationApprovalContent(
    string Title,
    string Message,
    string? ListHeader,
    IReadOnlyList<string> Items,
    string Footnote,
    string AllowText,
    IReadOnlyList<AutomationScopeChoice>? ScopeChoices = null);

internal sealed record AutomationScopeChoice(string Name, string Description, bool IsSensitive, bool IsRequested)
{
    internal static string Describe(string name, string fallback) => name switch
    {
        "read" => AppText.Get("AgentPrefScopeRead"),
        "capture" => AppText.Get("AgentPrefScopeCapture"),
        "record" => AppText.Get("AgentPrefScopeRecord"),
        "edit" => AppText.Get("AgentPrefScopeEdit"),
        "export" => AppText.Get("AgentPrefScopeExport"),
        "settings" => AppText.Get("AgentPrefScopeSettings"),
        "delete" => AppText.Get("AgentPrefScopeDelete"),
        "discard" => AppText.Get("AgentPrefScopeDiscard"),
        _ => fallback,
    };
}
