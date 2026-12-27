namespace TinyClips.Core.Services;

/// <summary>
/// Persistent progress for the Microsoft Store review prompt. The count intentionally starts
/// independently of lifetime analytics. Automatic prompts are claimed before they are shown;
/// a successful user-initiated review also claims the prompt.
/// </summary>
public sealed class StoreReviewPromptState
{
    public const int Threshold = 30;
    public const string CaptureCountKey = "storeReviewCaptureCountV1";
    public const string PromptClaimedKey = "storeReviewPromptClaimedV1";
    public const string ReviewSubmittedKey = "storeReviewSubmittedV1";

    private readonly ISettingsService _settings;
    private readonly object _gate = new();
    private int _completedCaptureCount;
    private bool _hasClaimedPrompt;
    private bool _hasSubmittedReview;

    public StoreReviewPromptState(ISettingsService settings)
    {
        _settings = settings;
        _completedCaptureCount = Math.Max(0, _settings.Get(CaptureCountKey, 0));
        _hasClaimedPrompt = _settings.Get(PromptClaimedKey, false);
        _hasSubmittedReview = _settings.Get(ReviewSubmittedKey, false);
    }

    /// <summary>True once the Microsoft Store has reported a submitted review.</summary>
    public bool HasSubmittedReview
    {
        get
        {
            lock (_gate)
            {
                return _hasSubmittedReview;
            }
        }
    }

    public int CompletedCaptureCount
    {
        get
        {
            lock (_gate)
            {
                return _completedCaptureCount;
            }
        }
    }

    public bool HasClaimedPrompt
    {
        get
        {
            lock (_gate)
            {
                return _hasClaimedPrompt;
            }
        }
    }

    public bool IsEligible
    {
        get
        {
            lock (_gate)
            {
                return !_hasClaimedPrompt && _completedCaptureCount >= Threshold;
            }
        }
    }

    /// <summary>Counts one capture reported by the successful-completion analytics source.</summary>
    public void RecordCompletedCapture()
    {
        lock (_gate)
        {
            if (_hasClaimedPrompt)
            {
                return;
            }

            _completedCaptureCount++;
            _settings.Set(CaptureCountKey, _completedCaptureCount);
        }
    }

    /// <summary>
    /// Atomically marks an eligible prompt as claimed. Persisting happens before the UI is shown.
    /// </summary>
    public bool TryClaimPromptAfterEditorWindowClosed(
        bool isCaptureInProgress,
        bool hasOpenCaptureEditor)
    {
        lock (_gate)
        {
            if (isCaptureInProgress ||
                hasOpenCaptureEditor ||
                _hasClaimedPrompt ||
                _completedCaptureCount < Threshold)
            {
                return false;
            }

            _hasClaimedPrompt = true;
            _settings.Set(PromptClaimedKey, true);
            return true;
        }
    }

    /// <summary>Suppresses the automatic prompt after a user-initiated review succeeds.</summary>
    public void MarkPromptClaimed()
    {
        lock (_gate)
        {
            if (_hasClaimedPrompt)
            {
                return;
            }

            _settings.Set(PromptClaimedKey, true);
            _hasClaimedPrompt = true;
        }
    }

    /// <summary>
    /// Records that the Microsoft Store reported a submitted review. This also claims the
    /// automatic prompt, and the tray stops offering its Rate action.
    /// </summary>
    public void MarkReviewSubmitted()
    {
        lock (_gate)
        {
            if (!_hasSubmittedReview)
            {
                _settings.Set(ReviewSubmittedKey, true);
                _hasSubmittedReview = true;
            }

            if (!_hasClaimedPrompt)
            {
                _settings.Set(PromptClaimedKey, true);
                _hasClaimedPrompt = true;
            }
        }
    }
}
