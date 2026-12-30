using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using Windows.Foundation;

namespace TinyClips.App;

public sealed partial class ScreenshotEditorWindow
{
    private enum SensitiveTextReviewDecision { Unreviewed, Approved, Dismissed }

    private IReadOnlyList<SensitiveTextSuggestion> _sensitiveTextSuggestions = Array.Empty<SensitiveTextSuggestion>();
    private SensitiveTextReviewDecision[] _sensitiveTextDecisions = [];
    private CancellationTokenSource? _sensitiveTextCancellation;
    private DocumentRevision _sensitiveTextRevision;
    private int _sensitiveTextIndex;
    private bool _isSensitiveTextReviewOpen;
    private TextBox? _phraseInput;
    private string? _scannedPhrase;

    private void ShowSensitiveTextReview(bool phraseSearch)
    {
        if (_isClosed || SensitiveTextFlyout.IsOpen) return;
        SensitiveTextTitle.Text = phraseSearch ? AppText.Get("OverlayUIFindPhrase") : AppText.Get("EditorControlFindSensitiveTextText.Text");
        SensitiveTextFindAgain.Content = phraseSearch ? AppText.Get("OverlayUIFind") : AppText.Get("OverlayUIFindAgain");
        SensitiveTextApply.Content = AppText.Format("OverlayUIApplyCount", 0);
        SensitiveTextFindAgain.IsEnabled = !phraseSearch;
        PhraseSearchPanel.Visibility = phraseSearch ? Visibility.Visible : Visibility.Collapsed;
        if (phraseSearch)
        {
            // A new control per review keeps old queries out of the TextBox undo stack.
            _phraseInput = new TextBox
            {
                PlaceholderText = AppText.Get("OverlayUIPhrase"),
                IsSpellCheckEnabled = false,
                IsTextPredictionEnabled = false,
            };
            AutomationProperties.SetName(_phraseInput, _phraseInput.PlaceholderText);
            _phraseInput.TextChanged += OnPhraseChanged;
            _phraseInput.KeyDown += OnPhraseKeyDown;
            PhraseInputHost.Child = _phraseInput;
        }
        // Open over the inspector, not over a match on the canvas.
        SensitiveTextFlyout.ShowAt(Canvas);
    }

    private void OnSensitiveTextReviewOpened(object? sender, object e)
    {
        _isSensitiveTextReviewOpen = true;
        if (_phraseInput is not null) _phraseInput.Focus(FocusState.Programmatic);
        else _ = FindSensitiveTextAsync();
    }

    private void OnPhraseChanged(object sender, TextChangedEventArgs e)
    {
        if (_phraseInput is null || _phraseInput.Text == _scannedPhrase) return;
        ClearSensitiveTextReview();
        SensitiveTextStatus.Text = string.Empty;
    }

    private void OnPhraseKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        if (!e.KeyStatus.WasKeyDown) _ = FindSensitiveTextAsync();
    }

    private void OnSensitiveTextCancel(object sender, RoutedEventArgs e) => SensitiveTextFlyout.Hide();

    private void OnSensitiveTextReviewClosed(object? sender, object e) => EndSensitiveTextReview();

    private void EndSensitiveTextReview()
    {
        _isSensitiveTextReviewOpen = false;
        if (_phraseInput is not null)
        {
            _phraseInput.TextChanged -= OnPhraseChanged;
            _phraseInput.KeyDown -= OnPhraseKeyDown;
            _phraseInput.Text = string.Empty;
            PhraseInputHost.Child = null;
            _phraseInput = null;
        }
        ClearSensitiveTextReview();
        SensitiveTextStatus.Text = string.Empty;
    }

    private void ClearSensitiveTextReview()
    {
        // The worker owns/disposes its CTS after native OCR has drained.
        _sensitiveTextCancellation?.Cancel();
        _sensitiveTextCancellation = null;
        _sensitiveTextSuggestions = Array.Empty<SensitiveTextSuggestion>();
        _sensitiveTextDecisions = [];
        _sensitiveTextIndex = 0;
        Canvas.SetSensitiveTextHighlights(Array.Empty<Rect>());
        SensitiveTextApply.IsEnabled = false;
        SensitiveTextApply.Content = AppText.Format("OverlayUIApplyCount", 0);
        SensitiveTextReviewPanel.Visibility = Visibility.Collapsed;
        SensitiveTextProgress.Visibility = Visibility.Collapsed;
        SensitiveTextFindAgain.IsEnabled = _phraseInput is null || !string.IsNullOrWhiteSpace(_phraseInput.Text);
        SensitiveTextValue.Text = string.Empty;
        SensitiveTextPosition.Text = string.Empty;
        SensitiveTextDecision.Text = string.Empty;
        AutomationProperties.SetName(SensitiveTextDecision, string.Empty);
        _scannedPhrase = null;
        if (!_isClosed) Canvas.HideLensesForReview(false);
    }

    private void OnSensitiveTextDocumentChanged(object? sender, EventArgs e)
    {
        if (!_isSensitiveTextReviewOpen) return;
        ClearSensitiveTextReview();
        SetSensitiveTextStatus(AppText.Get("OverlayUIChanged"));
    }

    private async Task FindSensitiveTextAsync()
    {
        if (_isClosed || !_isSensitiveTextReviewOpen || _sensitiveTextCancellation is not null) return;
        var phrase = _phraseInput?.Text;
        if (phrase is not null && string.IsNullOrWhiteSpace(phrase)) return;
        Canvas.CancelActiveInteraction();
        ClearSensitiveTextReview();
        _scannedPhrase = phrase;
        if (!_controller.CanExport)
        {
            SetSensitiveTextStatus(AppText.Get("OverlayUINotReady"));
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _sensitiveTextCancellation = cancellation;
        var token = cancellation.Token;
        SetSensitiveTextStatus(phrase is null
            ? AppText.Get("OverlayUIFindingSensitive")
            : AppText.Get("OverlayUIFindingMatches"));
        SensitiveTextProgress.Visibility = Visibility.Visible;
        SensitiveTextFindAgain.IsEnabled = false;
        try
        {
            // Native-size, no export frame/padding/scale. Existing annotations and redactions are
            // included, so OCR never inspects text already covered by an opaque redaction.
            Canvas.HideLensesForReview(phrase is not null);
            using var snapshot = _controller.CaptureRenderSnapshot(includeBackground: false, includeLenses: phrase is null);
            _sensitiveTextRevision = snapshot.Revision;
            using var documentRegistration = snapshot.DocumentCancellation.Register(cancellation.Cancel);
            using var bitmap = await _controller.RenderToBitmapAsync(snapshot, token);
            var suggestions = await Task.Run(() => OcrService.FindSensitiveTextAsync(bitmap, phrase, token), token);
            if (_isClosed || !ReferenceEquals(_sensitiveTextCancellation, cancellation) ||
                _phraseInput?.Text != phrase || !_controller.IsCurrent(snapshot.Revision, token)) return;
            _sensitiveTextSuggestions = suggestions;
            _sensitiveTextDecisions = new SensitiveTextReviewDecision[suggestions.Count];
            var noMatches = phrase is null
                ? AppText.Get("OverlayUINoSensitive")
                : AppText.Get("OverlayUINoMatches");
            SetSensitiveTextStatus(suggestions.Count == 0 ? noMatches
                : AppText.Format("OverlayUISuggestions", suggestions.Count));
            UpdateSensitiveTextReview();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Edits, Reset, crop or closure invalidated this scan.
        }
        catch (Exception)
        {
            // Never log OCR values or native exception details that may contain image content.
            if (!_isClosed && ReferenceEquals(_sensitiveTextCancellation, cancellation))
                SetSensitiveTextStatus(AppText.Get("OverlayUIOcrFailed"));
        }
        finally
        {
            if (ReferenceEquals(_sensitiveTextCancellation, cancellation))
            {
                _sensitiveTextCancellation = null;
                if (!_isClosed)
                {
                    SensitiveTextProgress.Visibility = Visibility.Collapsed;
                    SensitiveTextFindAgain.IsEnabled = true;
                    if (_sensitiveTextSuggestions.Count == 0) Canvas.HideLensesForReview(false);
                }
            }
        }
    }

    private void UpdateSensitiveTextReview()
    {
        var hasSuggestions = _sensitiveTextSuggestions.Count > 0;
        SensitiveTextReviewPanel.Visibility = hasSuggestions ? Visibility.Visible : Visibility.Collapsed;
        var approved = _sensitiveTextDecisions.Count(d => d == SensitiveTextReviewDecision.Approved);
        var isCurrent = _controller.IsCurrent(_sensitiveTextRevision);
        SensitiveTextApply.IsEnabled = approved > 0 && isCurrent;
        SensitiveTextApproveAll.IsEnabled = isCurrent && _sensitiveTextDecisions.Contains(SensitiveTextReviewDecision.Unreviewed);
        SensitiveTextApply.Content = AppText.Format("OverlayUIApplyCount", approved);
        if (!hasSuggestions) return;
        var suggestion = _sensitiveTextSuggestions[_sensitiveTextIndex];
        var width = _controller.AppliedCrop?.Width ?? _controller.SourcePixelWidth;
        var height = _controller.AppliedCrop?.Height ?? _controller.SourcePixelHeight;
        var kind = suggestion.Kind switch
        {
            "Email address" => AppText.Get("OverlayUIEmail"),
            "API key or token" => AppText.Get("OverlayUIApiKey"),
            "IP address" => AppText.Get("OverlayUIIP"),
            "Payment card" => AppText.Get("OverlayUICard"),
            "Phone number" => AppText.Get("OverlayUIPhone"),
            "Name or phrase" => AppText.Get("OverlayUIPhrase"),
            _ => suggestion.Kind,
        };
        SensitiveTextPosition.Text = AppText.Format("OverlayUIMatchLocation",
            _sensitiveTextIndex + 1, _sensitiveTextSuggestions.Count, kind,
            suggestion.Bounds.X * 100 / width, suggestion.Bounds.Y * 100 / height);
        SensitiveTextValue.Text = suggestion.Text;
        SensitiveTextDecision.Text = _sensitiveTextDecisions[_sensitiveTextIndex] switch
        {
            SensitiveTextReviewDecision.Approved => AppText.Get("OverlayUIApproved"),
            SensitiveTextReviewDecision.Dismissed => AppText.Get("OverlayUIDismissed"),
            _ => AppText.Get("OverlayUIUnreviewed"),
        };
        AutomationProperties.SetName(SensitiveTextDecision,
            $"{SensitiveTextPosition.Text}. {suggestion.Text}. {SensitiveTextDecision.Text}");
        AnnounceSensitiveTextChange(SensitiveTextDecision);
        SensitiveTextPrevious.IsEnabled = _sensitiveTextIndex > 0;
        SensitiveTextNext.IsEnabled = _sensitiveTextIndex < _sensitiveTextSuggestions.Count - 1;
        if (_isSensitiveTextReviewOpen)
        {
            var bounds = _sensitiveTextSuggestions
                .Where((_, index) => _sensitiveTextDecisions[index] != SensitiveTextReviewDecision.Dismissed)
                .Select(s => s.Bounds).ToArray();
            Canvas.SetSensitiveTextHighlights(bounds, suggestion.Bounds);
        }
    }

    private void OnSensitiveTextPrevious(object sender, RoutedEventArgs e)
    {
        if (_sensitiveTextIndex > 0) _sensitiveTextIndex--;
        UpdateSensitiveTextReview();
    }

    private void OnSensitiveTextNext(object sender, RoutedEventArgs e)
    {
        if (_sensitiveTextIndex + 1 < _sensitiveTextSuggestions.Count) _sensitiveTextIndex++;
        UpdateSensitiveTextReview();
    }

    private void OnSensitiveTextApprove(object sender, RoutedEventArgs e) => DecideSensitiveText(SensitiveTextReviewDecision.Approved);
    private void OnSensitiveTextDismiss(object sender, RoutedEventArgs e) => DecideSensitiveText(SensitiveTextReviewDecision.Dismissed);

    private void OnSensitiveTextApproveAll(object sender, RoutedEventArgs e)
    {
        if (!_isSensitiveTextReviewOpen || !_controller.IsCurrent(_sensitiveTextRevision)) return;
        for (var i = 0; i < _sensitiveTextDecisions.Length; i++)
        {
            if (_sensitiveTextDecisions[i] == SensitiveTextReviewDecision.Unreviewed)
                _sensitiveTextDecisions[i] = SensitiveTextReviewDecision.Approved;
        }
        UpdateSensitiveTextReview();
    }

    private void DecideSensitiveText(SensitiveTextReviewDecision decision)
    {
        if (_sensitiveTextSuggestions.Count == 0) return;
        _sensitiveTextDecisions[_sensitiveTextIndex] = decision;
        UpdateSensitiveTextReview();
    }

    private void OnSensitiveTextFindAgain(object sender, RoutedEventArgs e) => _ = FindSensitiveTextAsync();

    private void OnSensitiveTextApply(object sender, RoutedEventArgs e)
    {
        if (!_isSensitiveTextReviewOpen || _phraseInput?.Text != _scannedPhrase) return;
        Canvas.CancelActiveInteraction();
        var approved = _sensitiveTextSuggestions
            .Where((_, index) => _sensitiveTextDecisions[index] == SensitiveTextReviewDecision.Approved).ToArray();
        // Controller validates the exact revision again before committing any annotation.
        if (_controller.ApplySensitiveTextRedactions(_sensitiveTextRevision, approved))
        {
            SetSensitiveTextStatus(AppText.Format("OverlayUIApplied", approved.Length));
            // Return keyboard ownership to the editor so Ctrl+Z works immediately. Native
            // flyout dismissal restores focus to its invoking command.
            SensitiveTextFlyout.Hide();
        }
    }

    private void SetSensitiveTextStatus(string message)
    {
        SensitiveTextStatus.Text = message;
        AnnounceSensitiveTextChange(SensitiveTextStatus);
    }

    private void AnnounceSensitiveTextChange(FrameworkElement element)
    {
        if (!_isSensitiveTextReviewOpen || _isClosed) return;
        var peer = FrameworkElementAutomationPeer.FromElement(element)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
