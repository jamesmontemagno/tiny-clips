import Foundation
#if APPSTORE
import AppKit
#endif

@MainActor
final class StoreReviewPromptState {
    static let shared = StoreReviewPromptState()
    static let threshold = 30
    static let captureCountKey = "storeReviewCaptureCountV1"
    static let promptClaimedKey = "storeReviewPromptClaimedV1"
    static let reviewLinkOpenedKey = "storeReviewLinkOpenedV1"
    // The web URL can redirect without applying the review action; use the Mac App Store directly.
    static let reviewURL = URL(
        string: "macappstore://apps.apple.com/us/app/tiny-clips/id6759208660?action=write-review"
    )!

    private static let legacyCaptureCountKey = "appStoreClipCountForReview"
    private static let legacyPromptRequestedKey = "appStoreReviewRequested"

    private let defaults: UserDefaults

    private(set) var completedCaptureCount: Int
    private(set) var hasClaimedPrompt: Bool
    var isEligible: Bool {
        !hasClaimedPrompt && completedCaptureCount >= Self.threshold
    }

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        completedCaptureCount = max(0, defaults.integer(forKey: Self.captureCountKey))

        let wasPreviouslyRequested = defaults.bool(forKey: Self.legacyPromptRequestedKey)
            || defaults.bool(forKey: Self.reviewLinkOpenedKey)
        hasClaimedPrompt = defaults.bool(forKey: Self.promptClaimedKey) || wasPreviouslyRequested
        if wasPreviouslyRequested {
            defaults.set(true, forKey: Self.promptClaimedKey)
        }

        defaults.removeObject(forKey: Self.legacyCaptureCountKey)
        defaults.removeObject(forKey: Self.legacyPromptRequestedKey)
    }

    func recordCompletedCapture() {
        guard !hasClaimedPrompt else { return }
        completedCaptureCount += 1
        defaults.set(completedCaptureCount, forKey: Self.captureCountKey)
    }

    func openReviewPage(using open: (URL) -> Bool) -> Bool {
        guard open(Self.reviewURL) else { return false }
        defaults.set(true, forKey: Self.reviewLinkOpenedKey)
        claimPrompt()
        return true
    }

    func claimPromptAfterEditorWindowClosed(
        isCaptureInProgress: Bool = false,
        hasOpenCaptureEditor: Bool = false
    ) -> Bool {
        guard !isCaptureInProgress,
              !hasOpenCaptureEditor,
              !hasClaimedPrompt,
              completedCaptureCount >= Self.threshold else {
            return false
        }
        claimPrompt()
        return true
    }

    private func claimPrompt() {
        guard !hasClaimedPrompt else { return }
        hasClaimedPrompt = true
        defaults.set(true, forKey: Self.promptClaimedKey)
    }
}

@MainActor
final class StoreReviewPromptCoordinator {
    typealias ReviewAction = @MainActor (@MainActor () -> Void) -> Bool
    typealias PromptPresenter = @MainActor (
        @escaping ReviewAction,
        @escaping @MainActor () -> Void
    ) -> Void

#if APPSTORE
    static let shared = StoreReviewPromptCoordinator(
        state: .shared,
        isCaptureInProgress: { CaptureManager.current?.isAnyCaptureInProgress == true },
        hasActiveCaptureWork: { CaptureManager.current?.isCaptureWorkActive == true },
        hasScreenshotRecovery: { CaptureManager.current?.isScreenshotRecoveryInProgress == true },
        hasOpenCaptureEditor: {
            if ScreenshotEditorRegistry.shared.hasOpenSessions
                || StudioWindowRegistry.shared.hasOpenWindows {
                return true
            }
            return NSApp.windows.contains { window in
                window.isVisible && (window is VideoTrimmerWindow || window is GifTrimmerWindow)
            }
        },
        presentPrompt: { requestReview, completion in
            StoreReviewPromptWindow.present(requestReview: requestReview, onComplete: completion)
        }
    )
#endif

    private let state: StoreReviewPromptState
    private let isCaptureInProgress: @MainActor () -> Bool
    private let hasActiveCaptureWork: @MainActor () -> Bool
    private let hasScreenshotRecovery: @MainActor () -> Bool
    private let hasOpenCaptureEditor: @MainActor () -> Bool
    private let presentPrompt: PromptPresenter
    private var continuations: [@MainActor () -> Void] = []
    private var isPromptOpen = false
    private var didRequestReview = false

    init(
        state: StoreReviewPromptState,
        isCaptureInProgress: @escaping @MainActor () -> Bool,
        hasActiveCaptureWork: @escaping @MainActor () -> Bool,
        hasScreenshotRecovery: @escaping @MainActor () -> Bool = { false },
        hasOpenCaptureEditor: @escaping @MainActor () -> Bool,
        presentPrompt: @escaping PromptPresenter
    ) {
        self.state = state
        self.isCaptureInProgress = isCaptureInProgress
        self.hasActiveCaptureWork = hasActiveCaptureWork
        self.hasScreenshotRecovery = hasScreenshotRecovery
        self.hasOpenCaptureEditor = hasOpenCaptureEditor
        self.presentPrompt = presentPrompt
    }

    func editorWindowClosed(continuingWith continuation: @escaping @MainActor () -> Void = {}) {
        continuations.append(continuation)

        guard !isPromptOpen,
              !isCaptureInProgress(),
              !hasActiveCaptureWork(),
              !hasScreenshotRecovery(),
              !hasOpenCaptureEditor() else { return }

        if state.claimPromptAfterEditorWindowClosed() {
            isPromptOpen = true
            presentPrompt(
                { [weak self] requestReview in
                    guard let self, self.isPromptOpen, !self.didRequestReview,
                          !self.isCaptureInProgress(),
                          !self.hasActiveCaptureWork(),
                          !self.hasScreenshotRecovery(),
                          !self.hasOpenCaptureEditor() else { return false }
                    self.didRequestReview = true
                    requestReview()
                    return true
                },
                { [weak self] in
                    self?.promptClosed()
                }
            )
            return
        }

        resumePendingActionsWhenIdle()
    }

    func captureWorkBecameIdle() {
        resumePendingActionsWhenIdle()
    }

    private func promptClosed() {
        guard isPromptOpen else { return }
        isPromptOpen = false
        resumePendingActionsWhenIdle()
    }

    private func resumePendingActionsWhenIdle() {
        guard !isPromptOpen, !isCaptureInProgress(),
              !hasActiveCaptureWork(), !hasScreenshotRecovery(), !hasOpenCaptureEditor() else { return }
        flushContinuations()
    }

    private func flushContinuations() {
        let pending = continuations
        continuations.removeAll()
        pending.forEach { $0() }
    }
}
