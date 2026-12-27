using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace Microsoft.UI.Xaml
{
    internal class Window { }
}

namespace TinyClips.App
{
    internal sealed class StoreReviewPromptWindow : Microsoft.UI.Xaml.Window
    {
        private readonly Action<bool> _onClosed;
        private readonly Action? _onReviewSucceeded;

        public StoreReviewPromptWindow(
            Action<bool> onClosed,
            bool isManualPrompt = false,
            Action? onReviewSucceeded = null)
        {
            _onClosed = onClosed;
            _onReviewSucceeded = onReviewSucceeded;
            IsManual = isManualPrompt;
        }

        public bool IsManual { get; private set; }

        public void EnableManualMode() => IsManual = true;

        public void Close(bool feedbackRequested = false) => _onClosed(feedbackRequested);

        public void CompleteReview()
        {
            _onReviewSucceeded?.Invoke();
            Close();
        }
    }
}

namespace TinyClips.Core.Tests
{
    using TinyClips.App;

    public sealed class StoreReviewPromptCoordinatorTests
    {
        [Fact]
        public void ManualWindow_IsReusedAndDismissalDoesNotClaimTheAutomaticPrompt()
        {
            var harness = new PromptHarness();
            harness.ReachThreshold();

            harness.Coordinator.ShowManualPrompt();
            var manual = Assert.Single(harness.Windows);
            Assert.True(manual.IsManual);
            harness.Coordinator.ShowManualPrompt();
            Assert.Single(harness.Windows);
            Assert.Equal(2, harness.Activations.Count);

            manual.Close();
            Assert.False(harness.State.HasClaimedPrompt);
            var continued = false;
            harness.Coordinator.EditorWindowClosed(() => continued = true);
            Assert.True(harness.State.HasClaimedPrompt);
            Assert.Equal(2, harness.Windows.Count);
            Assert.False(continued);
            harness.Windows[1].Close();
            Assert.True(continued);
        }

        [Fact]
        public void SuccessfulManualReview_SuppressesAutomaticPromptButAllowsAnotherManualRequest()
        {
            var harness = new PromptHarness();
            harness.Coordinator.ShowManualPrompt();
            Assert.Single(harness.Windows).CompleteReview();

            Assert.True(harness.State.HasClaimedPrompt);
            Assert.True(harness.State.HasSubmittedReview);
            Assert.Equal(1, harness.ReviewSubmissions);
            Assert.True(new StoreReviewPromptState(harness.Settings).HasClaimedPrompt);
            harness.ReachThreshold();
            var continued = false;
            harness.Coordinator.EditorWindowClosed(() => continued = true);
            Assert.True(continued);
            Assert.Single(harness.Windows);

            harness.Coordinator.ShowManualPrompt();
            Assert.Equal(2, harness.Windows.Count);
            Assert.True(harness.Windows[1].IsManual);
            harness.Windows[1].Close();
        }

        [Fact]
        public void ReviewFromAutomaticPrompt_IsRecordedAndReported()
        {
            var harness = new PromptHarness();
            harness.ReachThreshold();
            harness.Coordinator.EditorWindowClosed();

            Assert.Single(harness.Windows).CompleteReview();

            Assert.True(harness.State.HasSubmittedReview);
            Assert.Equal(1, harness.ReviewSubmissions);
        }

        [Fact]
        public void DismissedPrompt_DoesNotRecordAReview()
        {
            var harness = new PromptHarness();
            harness.Coordinator.ShowManualPrompt();
            Assert.Single(harness.Windows).Close();

            Assert.False(harness.State.HasSubmittedReview);
            Assert.Equal(0, harness.ReviewSubmissions);
        }

        [Fact]
        public void ManualRequest_PromotesAnExistingAutomaticPrompt()
        {
            var harness = new PromptHarness();
            harness.ReachThreshold();
            var continued = false;
            harness.Coordinator.EditorWindowClosed(() => continued = true);
            var automatic = Assert.Single(harness.Windows);
            Assert.False(automatic.IsManual);

            harness.Coordinator.ShowManualPrompt();

            Assert.Single(harness.Windows);
            Assert.True(automatic.IsManual);
            Assert.Equal(2, harness.Activations.Count);
            automatic.Close();
            Assert.True(continued);
        }

        [Fact]
        public void FeedbackAndReviewWindows_BothHoldPendingContinuations()
        {
            var harness = new PromptHarness();
            harness.ReachThreshold();
            harness.Coordinator.ShowManualPrompt();
            Assert.Single(harness.Windows).Close(feedbackRequested: true);
            var feedbackClosed = Assert.Single(harness.FeedbackCallbacks);
            Assert.NotNull(feedbackClosed);

            var continued = false;
            harness.Coordinator.EditorWindowClosed(() => continued = true);
            Assert.Single(harness.Windows);
            Assert.False(harness.State.HasClaimedPrompt);
            Assert.False(continued);

            harness.Coordinator.ShowManualPrompt();
            Assert.Equal(2, harness.Windows.Count);
            feedbackClosed();
            Assert.False(continued);
            harness.Windows[1].Close();
            Assert.True(continued);
            Assert.False(harness.State.HasClaimedPrompt);

            harness.Coordinator.EditorWindowClosed();
            Assert.Equal(3, harness.Windows.Count);
            Assert.False(harness.Windows[2].IsManual);
            Assert.True(harness.State.HasClaimedPrompt);
        }

        [Fact]
        public void ReopeningFeedback_RegistersOnlyOneCompletionAndKeepsThePromptUnclaimed()
        {
            var harness = new PromptHarness();
            harness.ReachThreshold();
            harness.Coordinator.ShowManualPrompt();
            Assert.Single(harness.Windows).Close(feedbackRequested: true);
            harness.Coordinator.ShowManualPrompt();
            harness.Windows[1].Close(feedbackRequested: true);

            Assert.Equal(2, harness.FeedbackCallbacks.Count);
            Assert.NotNull(harness.FeedbackCallbacks[0]);
            Assert.Null(harness.FeedbackCallbacks[1]);
            var continuations = 0;
            harness.Coordinator.EditorWindowClosed(() => continuations++);
            Assert.Equal(0, continuations);
            harness.FeedbackCallbacks[0]!();
            Assert.Equal(1, continuations);
            Assert.False(harness.State.HasClaimedPrompt);
        }

        [Fact]
        public void FeedbackFailure_ReleasesContinuationsWithoutClaimingManualPrompt()
        {
            var harness = new PromptHarness { FailFeedback = true };
            harness.Coordinator.ShowManualPrompt();
            var continued = false;
            harness.Coordinator.EditorWindowClosed(() => continued = true);

            Assert.Single(harness.Windows).Close(feedbackRequested: true);

            Assert.True(continued);
            Assert.False(harness.State.HasClaimedPrompt);
            Assert.Contains("couldn't open the feedback form", Assert.Single(harness.Errors));
        }

        private sealed class PromptHarness
        {
            public readonly TestSettingsService Settings = new();
            public readonly StoreReviewPromptState State;
            public readonly StoreReviewPromptCoordinator Coordinator;
            public readonly List<StoreReviewPromptWindow> Windows = [];
            public readonly List<StoreReviewPromptWindow> Activations = [];
            public readonly List<Action?> FeedbackCallbacks = [];
            public readonly List<string> Errors = [];
            public bool FailFeedback;
            public int ReviewSubmissions;

            public PromptHarness()
            {
                State = new StoreReviewPromptState(Settings);
                Coordinator = new StoreReviewPromptCoordinator(
                    State,
                    hasOpenCaptureEditor: () => false,
                    isCaptureInProgress: () => false,
                    isExiting: () => false,
                    activateWindow: window =>
                    {
                        var prompt = Assert.IsType<StoreReviewPromptWindow>(window);
                        if (!Windows.Contains(prompt))
                        {
                            Windows.Add(prompt);
                        }

                        Activations.Add(prompt);
                    },
                    openFeedback: onClosed =>
                    {
                        if (FailFeedback)
                        {
                            throw new InvalidOperationException("Feedback unavailable.");
                        }

                        FeedbackCallbacks.Add(onClosed);
                    },
                    reportFailure: Errors.Add,
                    reviewSubmitted: () => ReviewSubmissions++);
            }

            public void ReachThreshold()
            {
                for (var index = 0; index < StoreReviewPromptState.Threshold; index++)
                {
                    State.RecordCompletedCapture();
                }
            }
        }

        private sealed class TestSettingsService : ISettingsService
        {
            private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);

            public AppTheme Theme { get; set; }
            public string SaveDirectory { get; set; } = string.Empty;

            public T Get<T>(string key, T defaultValue) =>
                _values.TryGetValue(key, out var value) && value is T typedValue
                    ? typedValue
                    : defaultValue;

            public void Set<T>(string key, T value) => _values[key] = value is null ? string.Empty : value;
        }
    }
}
