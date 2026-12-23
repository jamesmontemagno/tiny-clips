import AppKit
import ImageIO
import SwiftUI

@MainActor
final class ScreenshotPreviewStack: ObservableObject {
    static let shared = ScreenshotPreviewStack()
    @Published private(set) var previewIDs: [UUID] = []
    private var panels: [ScreenshotPreviewPanel] = []

    var windowIDs: Set<CGWindowID> {
        Set(panels.map { CGWindowID($0.windowNumber) })
    }

    func show(url: URL, lease: ScreenshotTemporaryFileLease?, canAnnotate: Bool,
              displayID: CGDirectDisplayID? = nil, timeout: Int, annotate: @escaping () -> Void,
              saveOrShow: @escaping () -> Bool) {
        let capturedScreen = displayID.flatMap { id in
            NSScreen.screens.first {
                ($0.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) == id
            }
        }
        guard let screen = capturedScreen
            ?? NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) })
            ?? NSScreen.main else {
            NSLog("Could not show screenshot preview: no display available.")
            return
        }
        let capacity = max(1, min(3, Int((screen.visibleFrame.height - 16) / (ScreenshotPreviewPanel.height + 8))))
        let targetDisplayID = monitorID(for: screen)
        var onScreen = panels.filter { monitorID(for: $0.screen) == targetDisplayID }
        while onScreen.count >= capacity || panels.count >= 3 {
            let candidates = onScreen.count >= capacity ? onScreen : panels
            guard let oldest = candidates.last(where: { !$0.isPinned && !$0.isInteracting }) else { return }
            oldest.dismiss()
            onScreen.removeAll { $0 === oldest }
        }
        guard let panel = ScreenshotPreviewPanel(url: url, lease: lease, canAnnotate: canAnnotate,
                                                 timeout: timeout, annotate: annotate, saveOrShow: saveOrShow) else {
            return
        }
        panel.onDismiss = { [weak self] panel in
            guard let self else { return }
            panels.removeAll { $0 === panel }
            previewIDs.removeAll { $0 == panel.previewID }
            layout(on: panel.screen ?? screen)
        }
        panels.insert(panel, at: 0)
        previewIDs.insert(panel.previewID, at: 0)
        layout(on: screen, placing: panel)
        panel.showPreview()
    }

    func dismissAll() {
        for panel in panels { panel.dismiss() }
    }

    func focus(_ id: UUID) {
        panels.first { $0.previewID == id }?.focusForKeyboard()
    }

    private func layout(on fallbackScreen: NSScreen, placing newPanel: ScreenshotPreviewPanel? = nil) {
        var indices: [CGDirectDisplayID: Int] = [:]
        for panel in panels {
            let screen = panel === newPanel ? fallbackScreen : (panel.screen ?? fallbackScreen)
            let monitor = monitorID(for: screen) ?? CGMainDisplayID()
            let index = indices[monitor, default: 0]
            indices[monitor] = index + 1
            let work = screen.visibleFrame
            panel.setFrameOrigin(NSPoint(x: work.maxX - ScreenshotPreviewPanel.width - 16,
                                         y: work.minY + 16 + CGFloat(index) * (ScreenshotPreviewPanel.height + 8)))
        }
    }

    private func monitorID(for screen: NSScreen?) -> CGDirectDisplayID? {
        screen?.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID
    }
}

@MainActor
private final class ScreenshotPreviewPanel: NSPanel {
    static let width: CGFloat = 252
    static let height: CGFloat = 174
    /// How long the preview stays after a copy, so its Copy button's checkmark is seen.
    private static let copyConfirmationHold: Duration = .milliseconds(600)

    let previewID = UUID()
    private let timeout: TimeInterval
    private let lease: ScreenshotTemporaryFileLease?
    private var timer: Timer?
    private var isHovered = false
    private var isBusy = false
    private var isDraggingFile = false
    private var isLeaving = false
    private var isConfirmingCopy = false
    private var keyboardMode = false
    private(set) var isPinned = false
    var isInteracting: Bool { isBusy || isDraggingFile || keyboardMode || isHovered }
    var onDismiss: ((ScreenshotPreviewPanel) -> Void)?

    init?(url: URL, lease: ScreenshotTemporaryFileLease?, canAnnotate: Bool,
          timeout: Int, annotate: @escaping () -> Void, saveOrShow: @escaping () -> Bool) {
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: 640,
            kCGImageSourceShouldCache: false
        ]
        guard let source = CGImageSourceCreateWithURL(url as CFURL, nil),
              let thumbnail = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else {
            NSLog("Could not decode screenshot preview.")
            return nil
        }
        self.timeout = TimeInterval(min(60, max(5, timeout)))
        self.lease = lease
        super.init(contentRect: NSRect(x: 0, y: 0, width: Self.width, height: Self.height),
                   styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        title = "Screenshot Preview"
        setAccessibilityLabel(title)
        isReleasedWhenClosed = false
        level = .floating
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        animationBehavior = .none
        hidesOnDeactivate = false
        sharingType = .none
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        let image = NSImage(cgImage: thumbnail, size: .zero)
        contentView = NSHostingView(rootView: ScreenshotPreviewCard(
            image: image, url: url, canAnnotate: canAnnotate, isTemporary: lease != nil,
            copy: { [weak self] in
                guard let self, !self.isLeaving, !self.isConfirmingCopy else { return false }
                guard SaveService.shared.copyScreenshotToClipboard(from: url) else {
                    SaveService.shared.showError("Could not copy the screenshot.")
                    return false
                }
                leaveAfterCopyConfirmation()
                return true
            },
            annotate: { [weak self] in
                guard let self, !self.isLeaving, !self.isConfirmingCopy else { return }
                annotate()
                leavePreview()
            },
            saveOrShow: { [weak self] in
                guard let self, !self.isLeaving, !self.isConfirmingCopy else { return }
                isBusy = true
                restartTimeout()
                let completed = saveOrShow()
                isBusy = false
                if completed { leavePreview() } else { restartTimeout() }
            },
            pin: { [weak self] pinned in
                self?.isPinned = pinned
                self?.restartTimeout()
            },
            close: { [weak self] in self?.leavePreview() },
            hover: { [weak self] hovering in
                self?.isHovered = hovering
                self?.restartTimeout()
            },
            drag: { [weak self] dragging in
                self?.isDraggingFile = dragging
                self?.restartTimeout()
            }
        ))
    }

    override var canBecomeKey: Bool { keyboardMode && !isLeaving }
    override var canBecomeMain: Bool { false }

    func showPreview() {
        let animate = !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        let target = frame
        if animate {
            alphaValue = 0
            setFrameOrigin(NSPoint(x: target.minX, y: target.minY - 10))
        }
        orderFrontRegardless()
        if animate {
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.16
                context.timingFunction = CAMediaTimingFunction(name: .easeOut)
                animator().alphaValue = 1
                animator().setFrame(target, display: true)
            }
        }
        restartTimeout()
    }

    func focusForKeyboard() {
        guard !isLeaving else { return }
        keyboardMode = true
        restartTimeout()
        makeKeyAndOrderFront(nil)
        NSApp.activate()
        selectNextKeyView(nil)
    }

    override func resignKey() {
        super.resignKey()
        keyboardMode = false
        restartTimeout()
    }

    func restartTimeout() {
        timer?.invalidate()
        timer = nil
        guard onDismiss != nil, !isLeaving, !isConfirmingCopy, !isPinned, !isInteracting else { return }
        timer = .scheduledTimer(withTimeInterval: timeout, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.leavePreview() }
        }
    }

    /// Holds the preview briefly after a copy, then dismisses it as before.
    private func leaveAfterCopyConfirmation() {
        isConfirmingCopy = true
        timer?.invalidate()
        timer = nil
        Task { [weak self] in
            try? await Task.sleep(for: ScreenshotPreviewPanel.copyConfirmationHold)
            self?.leavePreview()
        }
    }

    private func leavePreview() {
        guard onDismiss != nil, !isLeaving else { return }
        guard !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else {
            dismiss()
            return
        }
        isLeaving = true
        timer?.invalidate()
        ignoresMouseEvents = true
        // Remain in the stack's capture exclusions until the panel is actually hidden.
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.10
            animator().alphaValue = 0
        } completionHandler: { [weak self] in
            Task { @MainActor [weak self] in self?.dismiss() }
        }
    }

    // Eviction and disabling previews must remove the panel synchronously.
    func dismiss() {
        guard let onDismiss else { return }
        self.onDismiss = nil
        timer?.invalidate()
        timer = nil
        orderOut(nil)
        onDismiss(self)
    }
}

private struct ScreenshotPreviewCard: View {
    let image: NSImage
    let url: URL
    let canAnnotate: Bool
    let isTemporary: Bool
    /// Returns whether the screenshot reached the clipboard.
    let copy: () -> Bool
    let annotate: () -> Void
    let saveOrShow: () -> Void
    let pin: (Bool) -> Void
    let close: () -> Void
    let hover: (Bool) -> Void
    let drag: (Bool) -> Void
    @State private var pinned = false
    @StateObject private var copyFeedback = CopyFeedback()

    var body: some View {
        VStack(spacing: 8) {
            ScreenshotPreviewDragImage(image: image, url: url, drag: drag)
                .frame(minWidth: 0, maxWidth: .infinity, minHeight: 0, maxHeight: .infinity)
                .background(.quaternary)
                .clipShape(RoundedRectangle(cornerRadius: 7))
                .overlay {
                    RoundedRectangle(cornerRadius: 7)
                        .strokeBorder(Color(nsColor: .separatorColor))
                        .allowsHitTesting(false)
                }
                .accessibilityLabel("Screenshot thumbnail")
                .accessibilityHint("Drag the screenshot into another app.")
                .help("Drag the screenshot into another app")
            HStack(spacing: 4) {
                action("Copy screenshot", perform: { if copy() { copyFeedback.didCopy() } }) {
                    CopyFeedbackIcon(systemImage: "document.on.document", isCopied: copyFeedback.isCopied(),
                                     tintsCheckmark: false)
                }
                .buttonStyle(.borderedProminent)
                if canAnnotate { action("Annotate screenshot", icon: "pencil", perform: annotate) }
                action(isTemporary ? "Save As…" : "Show in Finder",
                       icon: isTemporary ? "square.and.arrow.down" : "folder", perform: saveOrShow)
                Spacer(minLength: 4)
                Divider().frame(height: 18).padding(.horizontal, 3)
                Toggle(isOn: Binding(get: { pinned }, set: { pinned = $0; pin($0) })) {
                    Label("Pin preview", systemImage: pinned ? "pin.fill" : "pin")
                        .labelStyle(.iconOnly)
                        .frame(width: 20, height: 22)
                }
                .toggleStyle(.button)
                .accessibilityHint("Keep the preview open until you close or unpin it.")
                .help(pinned ? "Unpin preview" : "Pin preview")
                action("Close preview", icon: "xmark", perform: close)
                    .keyboardShortcut(.cancelAction)
            }
            .buttonStyle(.borderless)
        }
        .padding(10)
        .frame(width: ScreenshotPreviewPanel.width, height: ScreenshotPreviewPanel.height)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 14))
        .overlay {
            RoundedRectangle(cornerRadius: 14)
                .strokeBorder(Color(nsColor: .separatorColor))
                .allowsHitTesting(false)
        }
        .onHover(perform: hover)
    }

    private func action(_ title: LocalizedStringKey, icon: String, perform: @escaping () -> Void) -> some View {
        action(title, perform: perform) { Image(systemName: icon) }
    }

    private func action<Icon: View>(_ title: LocalizedStringKey, perform: @escaping () -> Void,
                                    @ViewBuilder label: () -> Icon) -> some View {
        let icon = label()
        return Button(action: perform) {
            Label { Text(title) } icon: { icon }
                .labelStyle(.iconOnly)
                .frame(width: 26, height: 24)
        }
        .accessibilityLabel(Text(title))
        .help(Text(title))
    }
}

private struct ScreenshotPreviewDragImage: NSViewRepresentable {
    let image: NSImage
    let url: URL
    let drag: (Bool) -> Void

    func makeNSView(context: Context) -> DragView {
        let view = DragView()
        view.imageScaling = .scaleProportionallyUpOrDown
        view.setAccessibilityRole(.image)
        view.setAccessibilityLabel("Screenshot thumbnail")
        return view
    }

    func updateNSView(_ view: DragView, context: Context) {
        view.image = image
        view.url = url
        view.drag = drag
    }

    final class DragView: NSImageView, NSDraggingSource {
        var url: URL?
        var drag: ((Bool) -> Void)?
        private var dragWindow: NSWindow?

        override func mouseDown(with event: NSEvent) {}

        override func mouseDragged(with event: NSEvent) {
            guard dragWindow == nil, let url, let image, let window else { return }
            guard FileManager.default.fileExists(atPath: url.path) else {
                SaveService.shared.showError("The screenshot file is no longer available.")
                return
            }
            let item = NSDraggingItem(pasteboardWriter: url as NSURL)
            let scale = min(bounds.width / image.size.width, bounds.height / image.size.height)
            let size = NSSize(width: image.size.width * scale, height: image.size.height * scale)
            item.setDraggingFrame(NSRect(x: bounds.midX - size.width / 2, y: bounds.midY - size.height / 2,
                                         width: size.width, height: size.height), contents: image)
            dragWindow = window
            drag?(true)
            beginDraggingSession(with: [item], event: event, source: self)
        }

        func draggingSession(_ session: NSDraggingSession, sourceOperationMaskFor context: NSDraggingContext)
            -> NSDragOperation { .copy }

        func draggingSession(_ session: NSDraggingSession, endedAt screenPoint: NSPoint, operation: NSDragOperation) {
            drag?(false)
            dragWindow = nil
        }
    }
}
