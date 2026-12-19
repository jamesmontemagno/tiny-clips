using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;

namespace TinyClips.App;

public sealed partial class ScreenshotEditorWindow
{
    // The app owns the capture session; a linked editor host need not implement capture.
    internal Func<ScreenshotEditorWindow, CancellationToken, Task<CapturedFrame?>>? CaptureReplacement { get; set; }
    private readonly ScreenshotReplacementFiles _replacementFiles = new();
    private CancellationTokenSource? _previewSession;
    private CancellationTokenSource? _previewRender;
    private TaskCompletionSource<PreviewAction>? _decision;
    private ReplacementDraft? _draft;
    private ScreenshotReplacement? _proposal;
    private ScreenshotExportSize _previewSize;
    private bool IsPreviewBusy => _previewSession is not null || _controller.IsSwitchingSource;
    private enum PreviewKind { File, Capture, Privacy }
    private enum PreviewAction { Apply, Find }

    private void OnReplacementSourceChanged(object? sender, EventArgs e)
    {
        _replacementFiles.Protect(_filePath);
        _replacementFiles.StartSource();
        _activeSavePath = string.Empty;
        ScreenshotOutputStatus.IsOpen = false;
        // Reset can use the backing file now. Don't pin the original BGRA buffer past history eviction.
        if (!string.IsNullOrEmpty(_filePath)) _initialFrame = null;
    }

    private void UpdateReplacementControls()
    {
        if (_isClosed) return;
        var enabled = !IsPreviewBusy;
        EditorCommands.IsEnabled = Toolbar.IsEnabled = Inspector.IsEnabled = Canvas.IsEnabled = enabled;
        var ready = enabled && _controller.CanExport && !_isOutputBusy && !_isDeletingSource;
        ReplaceImageButton.IsEnabled = ReviewButton.IsEnabled = OutsideButton.IsEnabled = ready;
        CaptureReplacementItem.IsEnabled = CaptureReplacement is not null;
        SaveButton.IsEnabled = SaveAsButton.IsEnabled = CopyButton.IsEnabled = ready && _controller.CanPublish;
        DeleteScreenshotButton.IsEnabled = ready && !_isTemporarySource && !_controller.HasReplacement;
        // Block publishing immediately, but don't insert/remove a row or rewrap the banner
        // under a captured drag. EndAnnotationEdit refreshes it when the layout unfreezes.
        if (!_controller.HasReplacement || _controller.IsLayoutFrozen) return;

        OpenSaveFolderButton.IsEnabled = HasPermanentSave;
        ToolTipService.SetToolTip(SaveButton, HasPermanentSave ? "Update the edited copy" : "Save a new edited copy");
        var review = _controller.NeedsPrivacyReview;
        var outside = _controller.OutsideMarks().Any();
        PrivacyBanner.Visibility = review || outside ? Visibility.Visible : Visibility.Collapsed;
        OutsideButton.Visibility = outside ? Visibility.Visible : Visibility.Collapsed;
        ReviewButton.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
        var message = review ? "Review the whole image before copying or saving. Redactions are unverified." : "";
        if (outside) message = (message + " Some marks are outside the image frame.").TrimStart();
        SetLiveText(PrivacyMessage, message);
    }

    private static void SetLiveText(TextBlock block, string message)
    {
        if (block.Text == message) return;
        block.Text = message;
        var peer = FrameworkElementAutomationPeer.FromElement(block) ?? FrameworkElementAutomationPeer.CreatePeerForElement(block);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private bool CanStartPreview()
    {
        if (_isClosed || IsPreviewBusy || _isOutputBusy || _isChoosingBackground || _isDeletingSource ||
            _isClosePromptOpen || _isSensitiveTextReviewOpen || Inspector.IsLooksOpen || Inspector.HasOpenBackgroundColorDialog)
            return false;
        if (_controller.CanApplyLook) return true;
        ShowOutputWarning("Finish the current edit or apply or cancel the crop first.");
        return false;
    }

    private async void OnChooseReplacement(object sender, RoutedEventArgs e) => await PreviewAsync(PreviewKind.File);
    private async void OnCaptureReplacement(object sender, RoutedEventArgs e) => await PreviewAsync(PreviewKind.Capture);
    private async void OnReviewPrivacy(object sender, RoutedEventArgs e) => await PreviewAsync(PreviewKind.Privacy);

    private async Task PreviewAsync(PreviewKind kind)
    {
        if (!CanStartPreview()) return;
        var review = kind == PreviewKind.Privacy;
        var revision = _controller.Revision;
        using var session = new CancellationTokenSource();
        var token = session.Token;
        _previewSession = session;
        UpdateCommandButtonStates();
        SoftwareBitmap? pixels = null;
        string? inputPath = null;
        bool applied = false, find = false;
        try
        {
            if (kind == PreviewKind.File)
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
                foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".webp" }) picker.FileTypeFilter.Add(extension);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                if (await picker.PickSingleFileAsync() is not { } file) return;
                inputPath = file.Path;
                pixels = await Task.Run(() => ScreenshotReplacementInput.ReadAsync(inputPath,
                    CanvasDevice.GetSharedDevice().MaximumBitmapSizeInPixels, token), token);
            }
            else if (kind == PreviewKind.Capture)
            {
                if (CaptureReplacement is null || await CaptureReplacement(this, token) is not { } frame) return;
                pixels = await Task.Run(() => ScreenshotReplacementInput.CopyFrame(frame,
                    CanvasDevice.GetSharedDevice().MaximumBitmapSizeInPixels, token), token);
            }
            if (!_controller.IsCurrent(revision, token)) return;
            if (pixels is not null)
            {
                _draft = _controller.CreateReplacement(pixels);
                pixels = null;
            }

            EditorActions.Visibility = EditorMessages.Visibility = EditorBody.Visibility = Visibility.Collapsed;
            ProposalPanel.Visibility = Visibility.Visible;
            ProposalTitle.Text = review ? "Review privacy" : "Preview replacement";
            ApplyProposal.Content = review ? "I reviewed this image" : "Apply";
            CancelProposal.Content = review ? "Keep editing" : "Cancel";
            PlacementPicker.Visibility = review ? Visibility.Collapsed : Visibility.Visible;
            ReviewActualSize.Visibility = ReviewFind.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            ReviewActualSize.IsChecked = false;
            PlacementPicker.SelectedIndex = 0;
            _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = RefreshPreviewAsync();
            if (review) CancelProposal.Focus(FocusState.Programmatic);
            else PlacementPicker.Focus(FocusState.Programmatic);

            var action = await _decision.Task.WaitAsync(token);
            if (!_controller.IsCurrent(revision, token)) return;
            if (action == PreviewAction.Find) find = true;
            else if (review) _controller.ConfirmPrivacy(revision);
            else if (_draft is { } draft && _proposal is { IsCropEmpty: false } proposal)
            {
                await _controller.ApplyReplacementAsync(draft, proposal, token);
                _replacementFiles.Protect(inputPath);
                applied = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_isClosed && !token.IsCancellationRequested)
                ShowOutputWarning($"Couldn't {(review ? "review" : "replace")} this image. {ex.Message}");
        }
        finally
        {
            session.Cancel();
            _previewRender = null;
            _decision = null;
            _proposal = null;
            _draft?.Dispose();
            _draft = null;
            pixels?.Dispose();
            _previewSession = null;
            ClearPreviewImage();
            ProposalWarnings.Children.Clear();
            if (!_isClosed)
            {
                ProposalPanel.Visibility = Visibility.Collapsed;
                EditorActions.Visibility = EditorMessages.Visibility = EditorBody.Visibility = Visibility.Visible;
                UpdateCommandButtonStates();
                if (applied) Canvas.Fit();
                Control focus = applied || (review && _controller.NeedsPrivacyReview) ? ReviewButton :
                    review ? SaveButton : ReplaceImageButton;
                if (!focus.Focus(FocusState.Programmatic)) OutputScaleButton.Focus(FocusState.Programmatic);
                if (find)
                {
                    _controller.SetTool(EditTool.Redact);
                    ShowSensitiveTextReview(phraseSearch: false);
                }
            }
        }
    }

    private void OnPlacementChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_draft is not null && _decision is not null) _ = RefreshPreviewAsync();
    }

    private async Task RefreshPreviewAsync(ScreenshotReplacement? recovered = null)
    {
        if (_previewSession is null || _decision is null || _decision.Task.IsCompleted) return;
        _previewRender?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_previewSession.Token);
        _previewRender = request;
        var token = request.Token;
        ApplyProposal.IsEnabled = false;
        ProposalProgress.IsActive = true;
        ClearPreviewImage();
        ProposalWarnings.Children.Clear();
        SoftwareBitmapSource? preview = null;
        try
        {
            _proposal = recovered ?? _draft?.Propose((ReplacementPlacement)PlacementPicker.SelectedIndex);
            if (_proposal is { } proposal) DescribeProposal(proposal);
            // Review full-resolution pixels even when the current export scale is reduced.
            using var snapshot = _proposal is null ? _controller.CaptureRenderSnapshot()
                : _controller.PreviewReplacement(_draft!, _proposal);
            _previewSize = snapshot.State.OutputSize;
            SetReviewSize();
            if (_proposal is null)
                SetLiveText(ProposalDescription, $"Output: {_previewSize.Width} × {_previewSize.Height} px. Check the entire image, including magnifiers. Sensitive information may have moved. Keep editing to adjust redactions. Finding sensitive text is optional and can miss details.");
            using var bitmap = await _controller.RenderToBitmapAsync(snapshot, token);
            token.ThrowIfCancellationRequested();
            preview = new SoftwareBitmapSource();
            await preview.SetBitmapAsync(bitmap);
            if (!_controller.IsCurrent(snapshot.Revision, token)) return;
            ProposalImage.Source = preview;
            preview = null;
            ApplyProposal.IsEnabled = _proposal?.IsCropEmpty != true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                SetLiveText(ProposalDescription, $"Couldn't render the preview. {ex.Message}");
        }
        finally
        {
            preview?.Dispose();
            if (ReferenceEquals(_previewRender, request))
            {
                _previewRender = null;
                ProposalProgress.IsActive = false;
            }
        }
    }

    private void ClearPreviewImage()
    {
        var previous = ProposalImage.Source as SoftwareBitmapSource;
        ProposalImage.Source = null;
        previous?.Dispose();
    }

    private void DescribeProposal(ScreenshotReplacement proposal)
    {
        var description = $"New image: {proposal.Width} × {proposal.Height} px. ";
        description += proposal.IsCropEmpty ? "The crop contains no pixels. Showing the whole image for reference only. Change placement or cancel and adjust the crop."
            : proposal.Crop is { } crop ? $"Crop: {crop.Width} × {crop.Height} px at ({crop.X}, {crop.Y})."
            : "No crop.";
        if (proposal.IsCropClipped && !proposal.IsCropEmpty) description += " The crop was clipped to the new image.";
        for (var i = 0; i < proposal.Marks.Length; i++)
        {
            var index = i;
            var mark = proposal.Marks[i];
            var overflow = ScreenshotReplacement.Overflow(mark, proposal.Frame);
            if (overflow == MarkOverflow.None) continue;
            AddRecoveryButton(ProposalWarnings, index, mark, overflow, proposal.Frame, () =>
            {
                if (!ReferenceEquals(_proposal, proposal)) return;
                _ = RefreshPreviewAsync(proposal.BringIntoFrame(index));
                PlacementPicker.Focus(FocusState.Programmatic);
            });
        }
        if (ProposalWarnings.Children.Count > 0)
            description += " Marks outside the image frame stay where they are unless you move them. Oversized marks are centered, not resized.";
        SetLiveText(ProposalDescription, description);
    }

    private static void AddRecoveryButton(StackPanel list, int index, AnnotationSnapshot mark,
        MarkOverflow overflow, PixelRect frame, Action bring)
    {
        var type = mark.Tool switch
        {
            EditTool.Redact => "Redaction",
            EditTool.Magnify => "Magnifier",
            EditTool.Counter => $"Number {mark.Number}",
            EditTool.Shape => mark.Shape.ToString(),
            _ => mark.Tool.ToString(),
        };
        var bounds = ScreenshotCropFrame.VisualBounds(mark);
        var label = $"{index + 1}. {type} — {(overflow == MarkOverflow.Partial ? "partly" : "fully")} outside";
        if (bounds.Width > frame.Width || bounds.Height > frame.Height) label += " (too large to fit)";
        list.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        var button = new Button { Content = "Bring into frame" };
        AutomationProperties.SetAutomationId(button, $"EditorBringMark{index + 1}");
        AutomationProperties.SetName(button, $"Bring into frame: {label}");
        button.Click += (_, _) => bring();
        list.Children.Add(button);
    }

    private void OnOutsideMarks(object sender, RoutedEventArgs e)
    {
        if (!CanStartPreview()) return;
        var list = new StackPanel { Width = 280, Spacing = 8 };
        var flyout = new Flyout { Content = new ScrollViewer { Content = list, MaxHeight = 360 } };
        var frame = ScreenshotCropFrame.Resolve(_controller.AppliedCrop, _controller.SourcePixelWidth, _controller.SourcePixelHeight);
        var revision = _controller.Revision;
        foreach (var (index, mark, overflow) in _controller.OutsideMarks())
            AddRecoveryButton(list, index, mark, overflow, frame, () =>
            {
                flyout.Hide();
                _controller.BringIntoFrame(index, revision);
                Canvas.Fit();
            });
        flyout.ShowAt(OutsideButton);
    }

    private void OnReviewSize(object sender, RoutedEventArgs e) => SetReviewSize();

    private void SetReviewSize()
    {
        var actual = ReviewActualSize.IsChecked == true;
        var scale = RootGrid.XamlRoot.RasterizationScale;
        ProposalViewport.HorizontalScrollBarVisibility = ProposalViewport.VerticalScrollBarVisibility =
            actual ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        ProposalImage.Width = actual ? _previewSize.Width / scale : double.NaN;
        ProposalImage.Height = actual ? _previewSize.Height / scale : double.NaN;
    }

    private async Task SaveReplacementAsync(bool saveAs)
    {
        var revision = _controller.Revision;
        var copy = _replacementFiles.CopyPath;
        var createNew = saveAs || copy is null;
        if (createNew)
        {
            // Use the path-only App SDK picker. The StorageFile picker can create a placeholder,
            // which can't safely be distinguished from an existing file at commit time.
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
            {
                SuggestedFileName = "Screenshot (edited)",
                DefaultFileExtension = ".png",
                CommitButtonText = "Save new copy",
            };
            picker.FileTypeChoices.Add("PNG image", [".png"]);
            picker.FileTypeChoices.Add("JPEG image", [".jpg"]);
            picker.FileTypeChoices.Add("WebP image", [".webp"]);
            copy = (await picker.PickSaveFileAsync())?.Path;
            if (copy is null) return;
        }
        // The original capture may still be writing the very name the user just chose.
        if (_pendingSave is not null && string.IsNullOrEmpty(_filePath)) await BindToPendingSaveAsync();
        if (!_controller.IsCurrent(revision) || !_controller.CanPublish) return;
        await SaveToPathAsync(copy!, updateActiveSavePath: true, createNew);
    }

    private void OnReviewFind(object sender, RoutedEventArgs e) => _decision?.TrySetResult(PreviewAction.Find);
    private void OnCancelProposal(object sender, RoutedEventArgs e) => _previewSession?.Cancel();
    private void OnApplyProposal(object sender, RoutedEventArgs e)
    {
        if (ApplyProposal.IsEnabled) _decision?.TrySetResult(PreviewAction.Apply);
    }
}
