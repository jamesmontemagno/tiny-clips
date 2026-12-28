using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TinyClips.Core.Editing;

namespace TinyClips.App;

/// <summary>Close All Screenshot Editors and the agent <c>editor.list</c> / <c>editor.closeAll</c> commands.</summary>
public sealed partial class ScreenshotEditorWindow : IScreenshotEditorSession
{
    internal string SessionId { get; } = Guid.NewGuid().ToString("D").ToUpperInvariant();

    string IScreenshotEditorSession.SessionId => SessionId;

    // A temporary screenshot's path is never reported; agents get the permanent file only.
    string? IScreenshotEditorSession.SessionPath =>
        !_isTemporarySource && !string.IsNullOrEmpty(_filePath) ? _filePath : PermanentSavePath;

    bool IScreenshotEditorSession.IsVideoFrame => IsVideoFrame;

    bool IScreenshotEditorSession.IsOpen => !_isClosed;

    ScreenshotEditorCloseReason? IScreenshotEditorSession.CloseReason => CloseReason;

    internal ScreenshotEditorCloseReason? CloseReason => ScreenshotEditorCloseSafety.Evaluate(new ScreenshotEditorCloseState(
        IsReady: _initialLoad.Task.IsCompletedSuccessfully && !HasImageLoadFailure && _controller.Bitmap is not null,
        IsSaving: (_isOutputBusy && _isOutputSaving) || IsWaitingForCaptureFile,
        IsBusy: IsPreviewBusy || _isOutputBusy || _isDeletingSource || _isChoosingBackground || _isClosePromptOpen
            || _isAppWindowCloseHandling || _isSensitiveTextReviewOpen || LooksPicker.IsOpen
            || Inspector.HasOpenBackgroundColorDialog || _controller.IsCapturingPointer || Canvas.IsDraggingCrop
            || HasOpenContentDialog(),
        HasUnsavedCapture: HasUnsavedUnbackedScreenshot,
        HasUnsavedChanges: HasUnsavedChanges || _controller.IsEnteringText));

    // The capture's file is still being written; it is not on disk yet.
    private bool IsWaitingForCaptureFile =>
        !_isTemporarySource && string.IsNullOrEmpty(_filePath) && _pendingSave is { IsCompleted: false };

    private bool HasOpenContentDialog() =>
        RootGrid.XamlRoot is { } root && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is ContentDialog);

    async Task<ScreenshotEditorCloseOutcome> IScreenshotEditorSession.RequestCloseAsync(ScreenshotEditorCloseMode mode)
    {
        if (_isClosed) return ScreenshotEditorCloseOutcome.Blocked;
        var reason = CloseReason;
        if (ScreenshotEditorCloseSafety.BlockReason(reason, mode) is not null) return ScreenshotEditorCloseOutcome.Blocked;
        if (reason is not null)
        {
            // The discard prompt belongs to this window, which may be minimized or behind others.
            (Application.Current as App)?.ActivateScreenshotEditor(this);
            if (!await ShowDiscardChangesDialogAsync()) return ScreenshotEditorCloseOutcome.Cancelled;
            if (_isClosed) return ScreenshotEditorCloseOutcome.Closed;
        }

        _closeConfirmed = true;
        Close();
        return ScreenshotEditorCloseOutcome.Closed;
    }

    private void OnCloseAllEditors(object sender, RoutedEventArgs e) =>
        (Application.Current as App)?.CloseAllScreenshotEditorsInteractively();
}
