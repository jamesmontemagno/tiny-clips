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
        title = "What's new in Tiny Clips"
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
                    Text("What's new in 3.0")
                        .font(.largeTitle.bold())
                        .multilineTextAlignment(.center)
                        .accessibilityAddTraits(.isHeader)

                    VStack(alignment: .leading, spacing: 12) {
                        VStack(alignment: .leading, spacing: 4) {
                            sectionHeading("One recording, three ways to edit")
                            Text("Start in the video trimmer. No need to export first.")
                        }
                        handoff("Annotate This Frame", illustration: "AnnotateFrame",
                                detail: "Open the paused frame in the screenshot editor to mark up a detail.")
                        handoff("Make GIF from Selection", illustration: "LoopSelection",
                                detail: "Turn up to 30 seconds of your selection into a silent loop.")
                        handoff("Continue in Studio", illustration: "StudioDraft",
                                detail: "Take your selection into an editable Studio draft.")
                        Text("Close the screenshot or GIF editor to return to your paused video with your trim intact.")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                    }
                    .padding(18)
                    .background(Color.accentColor.opacity(0.07), in: RoundedRectangle(cornerRadius: 14))

                    VStack(alignment: .leading, spacing: 12) {
                        sectionHeading("More in 3.0")
                        feature("Keep screenshots in reach", icon: "pin",
                                detail: "Drag a floating preview into another app, annotate it, or pin it above your windows.")
                        feature("Try Precision Tools", icon: "ruler",
                                detail: "Pick a color, measure an area, or read a QR code or barcode right on your screen.")
                        feature("Reuse your styles", icon: "paintpalette",
                                detail: "Save your favorite backgrounds, frames, and markup settings for screenshots and Studio videos in Settings → Styles.")
                        feature("Fine-tune videos and GIFs", icon: "scissors",
                                detail: "Trim video using the audio waveform. Preview how a GIF loops and fit it to a file size limit.")
                        feature("Export a Demo Kit", icon: "shippingbox",
                                detail: "In Studio, choose which files to save together: a video, subtitles, a highlight GIF, a still image, or chapter text.")
                    }
                }
                .padding(28)
                .frame(maxWidth: 660)
                .frame(maxWidth: .infinity)
            }

            Divider()
            HStack {
                Link("Full changelog", destination: URL(string: "https://github.com/jamesmontemagno/tiny-clips/blob/main/CHANGELOG.md")!)
                Spacer()
                Button("Got it", action: onDone)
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
