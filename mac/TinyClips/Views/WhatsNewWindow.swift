import AppKit
import SwiftUI

@MainActor
final class WhatsNewWindow: NSWindow, NSWindowDelegate {
    private var onDismiss: (() -> Void)?
    private var didClose = false

    convenience init(onDismiss: @escaping () -> Void) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 660, height: 820),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        self.onDismiss = onDismiss
        delegate = self
        isReleasedWhenClosed = false
        title = L10n.text("WelcomeNewsTitle")
        contentMinSize = NSSize(width: 480, height: 520)
        if let screen = NSScreen.main {
            setContentSize(NSSize(width: min(660, screen.visibleFrame.width - 40),
                                  height: min(820, screen.visibleFrame.height - 80)))
        }
        center()
        contentView = NSHostingView(rootView: WhatsNewView(
            onDone: { [weak self] in
                self?.close()
            }
        ))
    }

    func windowWillClose(_ notification: Notification) {
        guard !didClose else { return }
        didClose = true
        let callback = onDismiss
        onDismiss = nil
        callback?()
    }

    override func cancelOperation(_ sender: Any?) {
        close()
    }
}

private struct WhatsNewView: View {
    let onDone: () -> Void

    var body: some View {
        VStack(spacing: 0) {
            ScrollView {
                VStack(spacing: 20) {
                    Text(L10n.text("WelcomeNewsVersion"))
                        .font(.largeTitle.bold())
                        .multilineTextAlignment(.center)
                        .accessibilityAddTraits(.isHeader)

                    VStack(alignment: .leading, spacing: 12) {
                        VStack(alignment: .leading, spacing: 4) {
                            sectionHeading(L10n.text("WelcomeNewsRecording"))
                            Text(L10n.text("WelcomeNewsTrimmer"))
                        }
                        handoff(L10n.text("WelcomeNewsAnnotate"), illustration: "AnnotateFrame",
                                detail: L10n.text("WelcomeNewsAnnotateDetail"))
                        handoff(L10n.text("WelcomeNewsGif"), illustration: "LoopSelection",
                                detail: L10n.text("WelcomeNewsGifDetail"))
                        handoff(L10n.text("WelcomeNewsStudio"), illustration: "StudioDraft",
                                detail: L10n.text("WelcomeNewsStudioDetail"))
                        Text(L10n.text("WelcomeNewsReturn"))
                            .font(.callout)
                            .foregroundStyle(.secondary)
                    }
                    .padding(18)
                    .background(Color.accentColor.opacity(0.07), in: RoundedRectangle(cornerRadius: 14))

                    VStack(alignment: .leading, spacing: 12) {
                        sectionHeading(L10n.text("WelcomeNewsMore"))
                        feature(L10n.text("WelcomeNewsPin"), icon: "pin",
                                detail: L10n.text("WelcomeNewsPinDetail"))
                        feature(L10n.text("WelcomeNewsTools"), icon: "ruler",
                                detail: L10n.text("WelcomeNewsToolsDetail"))
                        feature(L10n.text("WelcomeNewsStyles"), icon: "paintpalette",
                                detail: L10n.text("WelcomeNewsStylesDetail"))
                        feature(L10n.text("WelcomeNewsTrim"), icon: "scissors",
                                detail: L10n.text("WelcomeNewsTrimDetail"))
                        feature(L10n.text("WelcomeNewsDemo"), icon: "shippingbox",
                                detail: L10n.text("WelcomeNewsDemoDetail"))
                    }
                }
                .padding(28)
                .frame(maxWidth: 660)
                .frame(maxWidth: .infinity)
            }

            Divider()
            HStack {
                Link(L10n.text("WelcomeNewsChangelog"), destination: URL(string: "https://github.com/jamesmontemagno/tiny-clips/blob/main/CHANGELOG.md")!)
                Spacer()
                Button(L10n.text("WelcomeNewsDone"), action: onDone)
                    .buttonStyle(.borderedProminent)
                    .keyboardShortcut(.defaultAction)
                    .accessibilityIdentifier("WhatsNewDoneButton")
            }
            .padding(.horizontal, 24)
            .padding(.vertical, 16)
        }
        .background(.background)
    }

    private func sectionHeading(_ title: String) -> some View {
        Text(title)
            .font(.title2.bold())
            .frame(maxWidth: .infinity, alignment: .leading)
            .accessibilityAddTraits(.isHeader)
    }

    private func handoff(_ title: String, illustration: String, detail: String) -> some View {
        HStack(spacing: 14) {
            Image(decorative: illustration)
                .resizable()
                .scaledToFit()
                .frame(width: 108, height: 72)
            featureText(title, detail: detail)
        }
    }

    private func feature(_ title: String, icon: String, detail: String) -> some View {
        HStack(alignment: .top, spacing: 14) {
            Image(systemName: icon)
                .font(.title3)
                .foregroundStyle(.tint)
                .frame(width: 40, height: 40)
                .background(Color.accentColor.opacity(0.12), in: RoundedRectangle(cornerRadius: 10))
                .accessibilityHidden(true)
            featureText(title, detail: detail)
        }
    }

    private func featureText(_ title: String, detail: String) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.headline)
            Text(detail).font(.callout).foregroundStyle(.secondary)
        }
        .accessibilityElement(children: .combine)
    }
}
