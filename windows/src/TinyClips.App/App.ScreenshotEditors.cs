using System.Text.Json.Nodes;
using Microsoft.UI.Windowing;
using TinyClips.Core.Automation;
using TinyClips.Core.Editing;
using TinyClips.Core.Services;

namespace TinyClips.App;

/// <summary>Close All Screenshot Editors, from an editor or an agent.</summary>
public partial class App
{
    private readonly ScreenshotEditorCloseAll _editorCloseAll = new();

    internal void ActivateScreenshotEditor(ScreenshotEditorWindow editor)
    {
        if (_isExiting || !_editorWindows.Contains(editor)) return;
        if (editor.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }
        ActivateWindowToForeground(editor);
    }

    /// <summary>
    /// Closes every screenshot editor, oldest first. An editor with unsaved work comes forward and
    /// asks with its usual discard prompt; Cancel stops and leaves it and the rest open. Busy or
    /// still-opening editors stay open.
    /// </summary>
    internal async void CloseAllScreenshotEditorsInteractively()
    {
        if (_isExiting || _editorCloseAll.IsRunning || _editorWindows.Count == 0) return;
        try
        {
            var result = await _editorCloseAll.RunAsync(_editorWindows.ToArray(), ScreenshotEditorCloseMode.Interactive);
            if (!result.Cancelled && result.Blocked && !_isExiting)
            {
                ShowMessageNotification("Some screenshot editors are busy or still opening. Finish their current action, then try Close all screenshot editors again.");
            }
        }
        catch (Exception ex)
        {
            CrashDiagnostics.Log("Close all screenshot editors", ex, handled: true);
        }
    }

    JsonNode IAutomationAppActions.ListScreenshotEditorsForAutomation() => AutomationScreenshotEditors.List(_editorWindows);

    async Task<JsonNode> IAutomationAppActions.CloseScreenshotEditorsForAutomationAsync(CancellationToken cancellationToken)
    {
        if (_editorCloseAll.IsRunning)
        {
            throw new AutomationException(AutomationErrorCodes.Busy, "Screenshot editors are already being closed.");
        }

        var result = await _editorCloseAll.RunAsync(_editorWindows.ToArray(), ScreenshotEditorCloseMode.SafeOnly, cancellationToken);
        return AutomationScreenshotEditors.CloseAllResult(result.Closed, _editorWindows);
    }
}
