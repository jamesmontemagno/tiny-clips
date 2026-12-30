import AppKit
import SwiftUI

/// A confirmation that shows for a while. Each `show` returns a generation, and only that latest
/// generation can clear it, so an older timer never hides a newer confirmation.
struct CopyConfirmationState<Value: Equatable> {
    private(set) var value: Value?
    private var generation = 0

    @discardableResult
    mutating func show(_ newValue: Value) -> Int {
        generation += 1
        value = newValue
        return generation
    }

    mutating func expire(_ shownGeneration: Int) {
        guard shownGeneration == generation else { return }
        value = nil
    }
}

/// Confirms a clipboard copy that succeeded. A copy button on screen flips to a checkmark
/// (`didCopy`); a copy with no button of its own, such as a menu item, shows a toast
/// (`showToast`). Either lasts `duration`, and copying again restarts it.
@MainActor
final class CopyFeedback: ObservableObject {
    static let duration: Duration = .milliseconds(1500)

    @Published private var copied = CopyConfirmationState<String>()
    @Published private var toast = CopyConfirmationState<String>()

    /// The toast's message while one shows.
    var toastMessage: String? { toast.value }

    /// Whether the copy button identified by `key` shows its checkmark.
    func isCopied(_ key: String = "") -> Bool {
        copied.value == key
    }

    /// Flips the copy button identified by `key`. Pass a nil announcement where the surface
    /// already announces its own status, so VoiceOver hears the copy once.
    func didCopy(_ key: String = "", announcement: String? = L10n.text("MenuCopied")) {
        let generation = copied.show(key)
        announce(announcement)
        Task { [weak self] in
            try? await Task.sleep(for: CopyFeedback.duration)
            self?.copied.expire(generation)
        }
    }

    /// Shows a toast for a copy that has no button to flip.
    func showToast(_ message: String = L10n.text("MenuCopied"), announce shouldAnnounce: Bool = true) {
        let generation = toast.show(message)
        if shouldAnnounce { announce(message) }
        Task { [weak self] in
            try? await Task.sleep(for: CopyFeedback.duration)
            self?.toast.expire(generation)
        }
    }

    private func announce(_ message: String?) {
        guard let message else { return }
        AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
    }
}

/// A copy button's icon, which becomes a checkmark while `isCopied`. Both symbols stay in the
/// layout, so the button never changes size.
struct CopyFeedbackIcon: View {
    private let systemImage: String
    private let isCopied: Bool
    private let tintsCheckmark: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    /// The checkmark is accent-tinted for icon-only buttons. Pass `tintsCheckmark: false` where the
    /// title also changes, or on an accent-filled button, where an accent checkmark would vanish.
    init(systemImage: String = "doc.on.doc", isCopied: Bool, tintsCheckmark: Bool = true) {
        self.systemImage = systemImage
        self.isCopied = isCopied
        self.tintsCheckmark = tintsCheckmark
    }

    var body: some View {
        ZStack {
            Image(systemName: systemImage)
                .opacity(isCopied ? 0 : 1)
            checkmark
                .opacity(isCopied ? 1 : 0)
                .scaleEffect(isCopied || reduceMotion ? 1 : 0.5)
        }
        .animation(reduceMotion ? nil : .easeOut(duration: 0.2), value: isCopied)
        .accessibilityHidden(true)
    }

    @ViewBuilder private var checkmark: some View {
        if tintsCheckmark {
            Image(systemName: "checkmark").foregroundStyle(Color.accentColor)
        } else {
            Image(systemName: "checkmark")
        }
    }
}

/// A copy button's title, which reads "Copied" while `isCopied`. Both titles stay in the layout,
/// so the button keeps its width, and VoiceOver always hears the original title.
struct CopyFeedbackText: View {
    private let title: Text
    private let isCopied: Bool
    private let alignment: Alignment
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    init(_ title: LocalizedStringKey, isCopied: Bool, alignment: Alignment = .center) {
        self.init(title: Text(title), isCopied: isCopied, alignment: alignment)
    }

    init(verbatim title: String, isCopied: Bool, alignment: Alignment = .center) {
        self.init(title: Text(verbatim: title), isCopied: isCopied, alignment: alignment)
    }

    private init(title: Text, isCopied: Bool, alignment: Alignment) {
        self.title = title
        self.isCopied = isCopied
        self.alignment = alignment
    }

    var body: some View {
        ZStack(alignment: alignment) {
            title
                .opacity(isCopied ? 0 : 1)
            Text(L10n.text("MenuCopied"))
                .opacity(isCopied ? 1 : 0)
        }
        .animation(reduceMotion ? nil : .easeOut(duration: 0.2), value: isCopied)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(title)
    }
}

/// A copy button's label: its icon becomes a checkmark and its title reads "Copied".
struct CopyFeedbackLabel: View {
    private let title: CopyFeedbackText
    private let icon: CopyFeedbackIcon

    init(_ title: LocalizedStringKey, systemImage: String = "doc.on.doc", isCopied: Bool) {
        self.title = CopyFeedbackText(title, isCopied: isCopied, alignment: .leading)
        icon = CopyFeedbackIcon(systemImage: systemImage, isCopied: isCopied, tintsCheckmark: false)
    }

    var body: some View {
        Label {
            title
        } icon: {
            icon
        }
    }
}

/// The capsule that confirms a copy with no button of its own. VoiceOver hears the
/// announcement instead, so the capsule itself is hidden from it.
struct CopyToastView: View {
    private let message: String

    init(message: String) {
        self.message = message
    }

    var body: some View {
        Label {
            Text(verbatim: message)
        } icon: {
            Image(systemName: "checkmark")
                .foregroundStyle(Color.accentColor)
        }
        .font(.callout.weight(.medium))
        .lineLimit(1)
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .background(.regularMaterial, in: Capsule())
        .overlay {
            Capsule().strokeBorder(Color(nsColor: .separatorColor))
        }
        .shadow(color: .black.opacity(0.18), radius: 10, y: 4)
        .fixedSize()
        .accessibilityHidden(true)
    }
}

private struct CopyToastModifier: ViewModifier {
    @ObservedObject var feedback: CopyFeedback
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func body(content: Content) -> some View {
        content.overlay(alignment: .bottom) {
            ZStack {
                if let message = feedback.toastMessage {
                    CopyToastView(message: message)
                        .transition(toastTransition)
                }
            }
            .padding(.bottom, 20)
            .animation(.easeOut(duration: reduceMotion ? 0.15 : 0.2), value: feedback.toastMessage)
            .allowsHitTesting(false)
        }
    }

    private var toastTransition: AnyTransition {
        reduceMotion ? .opacity : .opacity.combined(with: .scale(scale: 0.9))
    }
}

extension View {
    /// Shows `feedback`'s toast at the bottom centre of this view, without taking any clicks.
    func copyToast(_ feedback: CopyFeedback) -> some View {
        modifier(CopyToastModifier(feedback: feedback))
    }
}

/// The SwiftUI content of `CopyToastHostingView`.
struct CopyToastOverlay: View {
    let feedback: CopyFeedback

    var body: some View {
        Color.clear.copyToast(feedback)
    }
}

/// Shows a copy toast over an AppKit view. It fills the view it is added to and never takes a
/// click, so dragging and clicking reach the views beneath.
final class CopyToastHostingView: NSView {
    init(feedback: CopyFeedback) {
        super.init(frame: .zero)
        autoresizingMask = [.width, .height]
        let host = NSHostingView(rootView: CopyToastOverlay(feedback: feedback))
        host.sizingOptions = []
        host.frame = bounds
        host.autoresizingMask = [.width, .height]
        addSubview(host)
    }

    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }
}
