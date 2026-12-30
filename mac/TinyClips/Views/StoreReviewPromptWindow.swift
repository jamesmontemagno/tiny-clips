#if APPSTORE
import AppKit
import StoreKit
import SwiftUI

@MainActor
final class StoreReviewPromptWindow: NSWindow, NSWindowDelegate {
    private static var current: StoreReviewPromptWindow?

    private let reviewController = NSViewController()
    private var onComplete: (@MainActor () -> Void)?
    private var didRequestReview = false
    private var didClose = false

    static func present(
        requestReview: @escaping StoreReviewPromptCoordinator.ReviewAction,
        onComplete: @escaping @MainActor () -> Void
    ) {
        let window = StoreReviewPromptWindow(requestReview: requestReview, onComplete: onComplete)
        current = window
        WindowPresenter.shared.present(window)
    }

    private init(
        requestReview: @escaping StoreReviewPromptCoordinator.ReviewAction,
        onComplete: @escaping @MainActor () -> Void
    ) {
        let contentSize = NSSize(width: 540, height: 370)
        super.init(
            contentRect: NSRect(origin: .zero, size: contentSize),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false
        )
        self.onComplete = onComplete
        delegate = self
        isReleasedWhenClosed = false
        title = L10n.text("ExtraPrefEnjoy")
        reviewController.view = NSHostingView(rootView: StoreReviewPromptView(
            onReview: { [weak self] in
                guard let self else { return false }
                return requestReview {
                    self.didRequestReview = true
                    AppStore.requestReview(in: self.reviewController)
                }
            },
            onDismiss: { [weak self] in
                self?.close()
            }
        ))
        contentViewController = reviewController
        // Installing the controller can resize the window to the hosting view's initial frame.
        setContentSize(contentSize)
        center()
    }

    func windowDidEndSheet(_ notification: Notification) {
        if didRequestReview {
            close()
        }
    }

    func windowWillClose(_ notification: Notification) {
        guard !didClose else { return }
        didClose = true
        let callback = onComplete
        onComplete = nil
        DispatchQueue.main.async {
            Self.current = nil
            callback?()
        }
    }

    override func cancelOperation(_ sender: Any?) {
        guard attachedSheet == nil else { return }
        close()
    }
}

private struct StoreReviewPromptView: View {
    let onReview: () -> Bool
    let onDismiss: () -> Void

    @State private var showFeedback = false
    @State private var feedbackFailedToOpen = false
    @State private var showFeedbackError = false
    @State private var reviewUnavailable = false
    @State private var reviewRequested = false

    var body: some View {
        VStack(spacing: 0) {
            Spacer()
            VStack(spacing: 12) {
                Image(nsImage: NSApp.applicationIconImage)
                    .resizable()
                    .scaledToFit()
                    .frame(width: 72, height: 72)
                    .accessibilityHidden(true)
                Text(reviewRequested ? L10n.text("ExtraPrefReviewStore") : L10n.text("ExtraPrefEnjoy"))
                    .font(.title2.bold())
                    .accessibilityAddTraits(.isHeader)
                Text(reviewRequested
                    ? L10n.text("ExtraPrefReviewMissing")
                    : L10n.text("ExtraPrefReviewBody"))
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 400)
                if reviewRequested {
                    Button(L10n.text("ExtraPrefReviewPage")) {
                        if !StoreReviewPromptState.shared.openReviewPage(using: NSWorkspace.shared.open) {
                            SaveService.shared.showError(L10n.text("ExtraPrefReviewPageError"))
                        }
                    }
                    .buttonStyle(.link)
                    .accessibilityIdentifier("StoreReviewOpenAppStoreLink")
                    .accessibilityHint(L10n.text("ExtraPrefReviewHint"))
                }
                if reviewUnavailable && !reviewRequested {
                    Text(L10n.text("ExtraPrefReviewBusy"))
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .accessibilityIdentifier("StoreReviewUnavailableMessage")
                }
            }
            Spacer()
            Divider()
            HStack(spacing: 10) {
                Spacer()
                if reviewRequested {
                    Button(L10n.text("ExtraPrefDone"), action: onDismiss)
                        .buttonStyle(.borderedProminent)
                        .keyboardShortcut(.defaultAction)
                } else {
                    Button(L10n.text("ExtraPrefNotNow"), action: onDismiss)
                        .keyboardShortcut(.cancelAction)
                        .accessibilityIdentifier("StoreReviewNotNowButton")
                    Button(L10n.text("ExtraPrefSendFeedback")) {
                        showFeedback = true
                    }
                    .accessibilityIdentifier("StoreReviewFeedbackButton")
                    Button(L10n.text("ExtraPrefReview")) {
                        reviewRequested = onReview()
                        reviewUnavailable = !reviewRequested
                    }
                    .buttonStyle(.borderedProminent)
                    .keyboardShortcut(.defaultAction)
                    .accessibilityIdentifier("StoreReviewConfirmButton")
                }
            }
            .padding(.horizontal, 24)
            .padding(.vertical, 16)
        }
        .background(UserWindowPresentationObserver())
        .sheet(isPresented: $showFeedback, onDismiss: feedbackSheetClosed) {
            QuickBugReportFormView(context: .current) { type, title, description in
                let url = QuickBugReportURLBuilder.makeURL(
                    type: type,
                    title: title,
                    description: description,
                    context: .current
                )
                if !NSWorkspace.shared.open(url) {
                    feedbackFailedToOpen = true
                }
            }
        }
        .alert(L10n.text("ExtraPrefGitHubError"), isPresented: $showFeedbackError) {
            Button(L10n.text("ExtraPrefClose"), role: .cancel, action: onDismiss)
        } message: {
            Text(L10n.text("ExtraPrefGitHubRetry"))
        }
    }

    private func feedbackSheetClosed() {
        if feedbackFailedToOpen {
            showFeedbackError = true
        } else {
            onDismiss()
        }
    }
}
#endif
