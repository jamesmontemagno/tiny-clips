using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Services;

namespace TinyClips.App;

public partial class App
{
#if TINYCLIPS_STORE_BUILD
    private StoreReviewPromptCoordinator? _storeReviewPromptCoordinator;
#endif

    /// <summary>
    /// Runs review eligibility only after an actual capture-editor window has closed. Capture
    /// completion paths never call this method; direct builds continue exactly as before.
    /// </summary>
    private void EditorWindowClosed(Action? continuation = null)
    {
#if TINYCLIPS_STORE_BUILD
        if (!_isExiting)
        {
            GetStoreReviewPromptCoordinator().EditorWindowClosed(continuation);
            return;
        }
#endif

        continuation?.Invoke();
    }

#if TINYCLIPS_STORE_BUILD
    private StoreReviewPromptCoordinator GetStoreReviewPromptCoordinator() =>
        _storeReviewPromptCoordinator ??= new StoreReviewPromptCoordinator(
            Services.GetRequiredService<StoreReviewPromptState>(),
            HasOpenCaptureEditor,
            HasActiveCaptureWork,
            () => _isExiting,
            ActivateWindowToForeground,
            OpenQuickBugReportWindow,
            ShowMessageNotification,
            () => _dispatcher?.TryEnqueue(RemoveTrayRateButton));

    private void OpenStoreReviewPromptFromTray()
    {
        if (!_isExiting)
        {
            GetStoreReviewPromptCoordinator().ShowManualPrompt();
        }
    }

    /// <summary>Drops the tray's Rate action once a review has been submitted.</summary>
    private void RemoveTrayRateButton()
    {
        if (_isExiting || _trayRateButton is not { Parent: StackPanel footerActions } button)
        {
            return;
        }

        footerActions.Children.Remove(button);
        _trayRateButton = null;
        if (_trayLayout is not null)
        {
            _trayLayout.MinWidth -= TrayPopupFooterButtonSize + footerActions.Spacing;
        }

        UpdateTrayPopupWidth();
    }
#endif

    private bool HasOpenCaptureEditor() =>
        _editorWindows.Count > 0
        || _gifEditors.Count > 0
        || _videoTrimmers.Count > 0
        || (_studioWindows?.HasOpenEditors ?? false);

    private bool HasActiveCaptureWork() =>
        _captureFlowCts is not null
        || _scrollingPanel is not null
        || _processingIndicator is not null
        || IsAnyRecordingActive();

#if TINYCLIPS_STORE_BUILD
    private void OnStudioEditorClosed(object? sender, EventArgs e)
    {
        _dispatcher?.TryEnqueue(() =>
        {
            if (!_isExiting)
            {
                EditorWindowClosed();
            }
        });
    }
#endif
}
