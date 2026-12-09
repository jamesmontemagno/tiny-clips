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
                    VStack(spacing: 6) {
                        Text("What's new in 2.4")
                            .font(.largeTitle.bold())
                            .accessibilityAddTraits(.isHeader)
                        Text("Plan videos in Studio and make your point with new screenshot drawing tools.")
                            .foregroundStyle(.secondary)
                    }
                    .multilineTextAlignment(.center)

                    VStack(alignment: .leading, spacing: 14) {
                        sectionHeading("Studio Plan Mode")
                        feature("Start with a storyboard", icon: "list.bullet.rectangle",
                                detail: "Open Studio Recording… from the menu bar and choose Plan a video or Start from a template. Give each segment a script, notes, and a layout.")
                        feature("Record when you're ready", icon: "video",
                                detail: "Record screen or camera-only segments in any order, or import footage. The teleprompter shows your segment script, and you can switch takes without losing earlier ones.")
                        feature("Build one timeline", icon: "film",
                                detail: "Combine recordings and imported clips in one edit. Split and reorder clips, then join them with fades or cross-dissolves.")
                    }

                    VStack(alignment: .leading, spacing: 14) {
                        sectionHeading("Screenshot annotations")
                        feature("Draw with smoother ink", icon: "pencil.tip",
                                detail: "Draw freehand with smooth, tapered strokes. Adjust stroke width and opacity after drawing.")
                        feature("Make arrows your own", icon: "arrow.up.right",
                                detail: "Start with Classic or Tapered, drag to bend the arrow, and fine-tune the shaft, head, fill, and outline.")
                        feature("Add callouts and pointers", icon: "text.bubble",
                                detail: "Turn text into a rectangle, oval, or thought bubble. Place editable arrow, hand, and I-beam pointers to mark the spot.")
                        feature("Draw beyond the edge", icon: "arrow.up.left.and.arrow.down.right",
                                detail: "The canvas can expand to fit annotations that extend past the screenshot.")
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
            .padding(.top, 8)
            .accessibilityAddTraits(.isHeader)
    }

    private func feature(_ title: String, icon: String, detail: String) -> some View {
        HStack(alignment: .top, spacing: 14) {
            Image(systemName: icon)
                .font(.title3)
                .foregroundStyle(.tint)
                .frame(width: 40, height: 40)
                .background(Color.accentColor.opacity(0.12), in: RoundedRectangle(cornerRadius: 10))
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 4) {
                Text(title).font(.headline)
                Text(detail).font(.callout).foregroundStyle(.secondary)
            }
        }
        .accessibilityElement(children: .combine)
    }
}
