#if TINYCLIPS_STORE_BUILD
using System.Diagnostics;
using Microsoft.UI.Xaml;
using TinyClips.Core.Services;

namespace TinyClips.App;

/// <summary>
/// Coordinates the automatic and user-initiated review prompts and holds picker continuations
/// until the review and feedback windows have closed.
/// </summary>
internal sealed class StoreReviewPromptCoordinator
{
    private readonly StoreReviewPromptState _state;
    private readonly Func<bool> _hasOpenCaptureEditor;
    private readonly Func<bool> _isCaptureInProgress;
    private readonly Func<bool> _isExiting;
    private readonly Action<Window> _activateWindow;
    private readonly Action<Action?> _openFeedback;
    private readonly Action<string> _reportFailure;
    private readonly Action? _reviewSubmitted;
    private readonly List<Action> _pendingContinuations = [];
    private StoreReviewPromptWindow? _window;
    private bool _windowIsManual;
    private bool _feedbackOpen;

    public StoreReviewPromptCoordinator(
        StoreReviewPromptState state,
        Func<bool> hasOpenCaptureEditor,
        Func<bool> isCaptureInProgress,
        Func<bool> isExiting,
        Action<Window> activateWindow,
        Action<Action?> openFeedback,
        Action<string> reportFailure,
        Action? reviewSubmitted = null)
    {
        _state = state;
        _hasOpenCaptureEditor = hasOpenCaptureEditor;
        _isCaptureInProgress = isCaptureInProgress;
        _isExiting = isExiting;
        _activateWindow = activateWindow;
        _openFeedback = openFeedback;
        _reportFailure = reportFailure;
        _reviewSubmitted = reviewSubmitted;
    }

    /// <summary>
    /// Evaluates the count only for an editor-window close. Capture completion paths never call
    /// this method, so reaching 30 while no editor is open cannot present the prompt.
    /// </summary>
    public void EditorWindowClosed(Action? continuation = null)
    {
        if (_isExiting())
        {
            _pendingContinuations.Clear();
            return;
        }

        if (continuation is not null)
        {
            _pendingContinuations.Add(continuation);
        }

        if (_window is not null || _feedbackOpen)
        {
            return;
        }

        if (_isCaptureInProgress())
        {
            FlushContinuations();
            return;
        }

        if (_state.HasClaimedPrompt)
        {
            FlushContinuations();
            return;
        }

        if (!_state.IsEligible)
        {
            FlushContinuations();
            return;
        }

        if (_hasOpenCaptureEditor())
        {
            return;
        }

        // The state persists the claim before the window is created or activated.
        if (!_state.TryClaimPromptAfterEditorWindowClosed(
                isCaptureInProgress: _isCaptureInProgress(),
                hasOpenCaptureEditor: _hasOpenCaptureEditor()))
        {
            FlushContinuations();
            return;
        }

        try
        {
            var window = new StoreReviewPromptWindow(OnPromptClosed, onReviewSucceeded: OnReviewSubmitted);
            _window = window;
            _windowIsManual = false;
            _activateWindow(window);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Store review prompt could not be shown: {ex}");
            _window = null;
            _windowIsManual = false;
            _reportFailure("Tiny Clips couldn't open the review prompt. It won't ask again.");
            FlushContinuations();
        }
    }

    /// <summary>Shows or reactivates the existing prompt for an explicit tray request.</summary>
    public void ShowManualPrompt()
    {
        if (_isExiting())
        {
            return;
        }

        if (_window is { } existingWindow)
        {
            _windowIsManual = true;
            _activateWindow(existingWindow);
            existingWindow.EnableManualMode();
            return;
        }

        try
        {
            var window = new StoreReviewPromptWindow(
                OnPromptClosed,
                isManualPrompt: true,
                onReviewSucceeded: OnReviewSubmitted);
            _window = window;
            _windowIsManual = true;
            _activateWindow(window);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Manual store review prompt could not be shown: {ex}");
            _window = null;
            _windowIsManual = false;
            _reportFailure("Tiny Clips couldn't open the review prompt.");
        }
    }

    private void OnReviewSubmitted()
    {
        // Persistence failures propagate so the prompt can say the review wasn't remembered.
        _state.MarkReviewSubmitted();
        try
        {
            _reviewSubmitted?.Invoke();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Store review submission handler failed: {ex}");
        }
    }

    private void OnPromptClosed(bool feedbackRequested)
    {
        var wasManual = _windowIsManual;
        _window = null;
        _windowIsManual = false;
        if (feedbackRequested)
        {
            var feedbackWasOpen = _feedbackOpen;
            try
            {
                _feedbackOpen = true;
                _openFeedback(feedbackWasOpen ? null : OnFeedbackClosed);
                return;
            }
            catch (Exception ex)
            {
                _feedbackOpen = feedbackWasOpen;
                Debug.WriteLine($"Store review feedback window could not be shown: {ex}");
                _reportFailure(wasManual
                    ? "Tiny Clips couldn't open the feedback form."
                    : "Tiny Clips couldn't open the feedback form. It won't ask to review again.");
            }
        }

        FlushContinuationsWhenIdle();
    }

    private void OnFeedbackClosed()
    {
        _feedbackOpen = false;
        FlushContinuationsWhenIdle();
    }

    private void FlushContinuationsWhenIdle()
    {
        if (_window is null && !_feedbackOpen)
        {
            FlushContinuations();
        }
    }

    private void FlushContinuations()
    {
        var continuations = _pendingContinuations.ToArray();
        _pendingContinuations.Clear();
        foreach (var continuation in continuations)
        {
            try
            {
                continuation();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Store review prompt continuation failed: {ex}");
            }
        }
    }
}
#endif
