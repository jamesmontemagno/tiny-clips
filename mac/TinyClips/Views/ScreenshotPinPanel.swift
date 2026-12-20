import AppKit
import Combine

struct ScreenshotPinNativeLayout {
    let imageSize: NSSize
    let frame: NSRect

    init(pixels: NSSize, scale: CGFloat, workArea: NSRect, anchor: NSPoint) {
        imageSize = NSSize(width: pixels.width / scale, height: pixels.height / scale)
        let width = min(imageSize.width, workArea.width)
        let height = min(imageSize.height, workArea.height)
        let x = min(max(anchor.x, workArea.minX), workArea.maxX - width)
        let y = min(max(anchor.y - height, workArea.minY), workArea.maxY - height)
        frame = NSRect(x: (x * scale).rounded() / scale, y: (y * scale).rounded() / scale,
                       width: width, height: height)
    }
}

@MainActor
final class ScreenshotPins: ObservableObject {
    static let shared = ScreenshotPins()

    @Published private(set) var panels: [ScreenshotPinPanel] = []

    var windowIDs: Set<CGWindowID> {
        Set(panels.compactMap { CGWindowID(exactly: $0.windowNumber) })
    }

    func pin(url: URL) {
        guard let image = ImagePixelDensity.loadImage(contentsOf: url),
              let pixels = image.cgImage(forProposedRect: nil, context: nil, hints: nil) else {
            SaveService.shared.showError("Could not load the screenshot to pin it.")
            return
        }
        pin(image: pixels, title: url.lastPathComponent)
    }

    func pin(image: CGImage, title: String = String(localized: "Edited Screenshot")) {
        guard let screen = NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) })
                ?? NSScreen.main else {
            SaveService.shared.showError("Could not find a display for the pinned screenshot.")
            return
        }
        let panel = ScreenshotPinPanel(image: image, title: title, screen: screen)
        panel.onClose = { [weak self, weak panel] in
            guard let panel else { return }
            DispatchQueue.main.async { [weak self] in
                self?.panels.removeAll { $0 === panel }
            }
        }
        panels.append(panel)
        panel.restoreInteraction()
    }
}

@MainActor
final class ScreenshotPinPanel: NSPanel, NSWindowDelegate {
    private let pixels: CGImage
    private let viewport = NSScrollView()
    private let picture = DraggablePinImageView()
    private var atNativeSize = false
    var onClose: (() -> Void)?

    override var canBecomeKey: Bool { true }

    init(image: CGImage, title: String, screen: NSScreen) {
        pixels = image
        let visible = screen.visibleFrame
        let native = NSSize(width: CGFloat(image.width) / screen.backingScaleFactor,
                            height: CGFloat(image.height) / screen.backingScaleFactor)
        let fraction = min(1, visible.width * 0.55 / native.width, visible.height * 0.55 / native.height)
        let size = NSSize(width: native.width * fraction, height: native.height * fraction)
        super.init(contentRect: NSRect(origin: .zero, size: size),
                   styleMask: [.borderless, .resizable, .nonactivatingPanel], backing: .buffered,
                   defer: false, screen: screen)
        self.title = title
        isReleasedWhenClosed = false
        level = .floating
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        hidesOnDeactivate = false
        sharingType = .none
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        isMovableByWindowBackground = true
        contentAspectRatio = NSSize(width: image.width, height: image.height)
        delegate = self
        let rep = NSBitmapImageRep(cgImage: image)
        let displayImage = NSImage(size: rep.size)
        displayImage.addRepresentation(rep)
        picture.image = displayImage
        picture.imageScaling = .scaleAxesIndependently
        picture.setAccessibilityLabel(title)
        picture.setAccessibilityHelp(String(localized: "Space opens pin actions. Escape closes the pin. Arrow keys move it; Shift and arrow keys resize it."))
        viewport.drawsBackground = false
        viewport.borderType = .noBorder
        viewport.scrollerStyle = .overlay
        viewport.documentView = picture
        contentView = viewport
        setFrameOrigin(NSPoint(x: visible.midX - size.width / 2, y: visible.midY - size.height / 2))
        setAccessibilityLabel(String(localized: "Pinned Screenshot: \(title)"))
        layoutPicture()
    }

    func restoreInteraction() {
        ignoresMouseEvents = false
        if !NSScreen.screens.contains(where: { $0.visibleFrame.intersects(frame) }), let visible = NSScreen.main?.visibleFrame {
            setFrameOrigin(visible.origin)
        }
        makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    func windowWillClose(_ notification: Notification) {
        let callback = onClose
        onClose = nil
        callback?()
    }

    func windowDidResize(_ notification: Notification) { layoutPicture() }

    func windowWillStartLiveResize(_ notification: Notification) {
        atNativeSize = false
    }

    func windowDidChangeBackingProperties(_ notification: Notification) {
        if atNativeSize { showNativePixels() }
    }

    private func layoutPicture() {
        viewport.hasHorizontalScroller = atNativeSize
        viewport.hasVerticalScroller = atNativeSize
        let size = atNativeSize
            ? NSSize(width: CGFloat(pixels.width) / backingScaleFactor,
                     height: CGFloat(pixels.height) / backingScaleFactor)
            : viewport.contentSize
        picture.frame = NSRect(origin: .zero, size: size)
    }

    private func resize(by factor: CGFloat) {
        atNativeSize = false
        guard let visible = screen?.visibleFrame else { return }
        let ratio = CGFloat(pixels.width) / CGFloat(pixels.height)
        let maxWidth = min(visible.maxX - frame.minX, (frame.maxY - visible.minY) * ratio)
        guard maxWidth > 0 else { return }
        let width = min(maxWidth, max(min(64, maxWidth), frame.width * factor))
        setFrame(NSRect(x: frame.minX, y: frame.maxY - width / ratio, width: width, height: width / ratio),
                 display: true)
        layoutPicture()
    }

    @objc private func showNativePixels() {
        guard let visible = screen?.visibleFrame else { return }
        let scale = backingScaleFactor
        let layout = ScreenshotPinNativeLayout(
            pixels: NSSize(width: pixels.width, height: pixels.height), scale: scale,
            workArea: visible, anchor: NSPoint(x: frame.minX, y: frame.maxY)
        )
        atNativeSize = true
        setFrame(layout.frame, display: true)
        layoutPicture()
    }

    @objc private func makeSmaller() { resize(by: 0.8) }
    @objc private func makeLarger() { resize(by: 1.25) }
    @objc private func enableClickThrough() { ignoresMouseEvents = true }

    @objc private func changeOpacity(_ sender: NSMenuItem) {
        alphaValue = CGFloat(sender.tag) / 100
    }

    @objc private func copyPin() {
        let rep = NSBitmapImageRep(cgImage: pixels)
        rep.size = NSSize(width: CGFloat(pixels.width) / backingScaleFactor,
                          height: CGFloat(pixels.height) / backingScaleFactor)
        let image = NSImage(size: rep.size)
        image.addRepresentation(rep)
        if !SaveService.shared.copyImageToClipboard(image) {
            SaveService.shared.showError("Could not copy the pinned screenshot.")
        }
    }

    @objc private func openPinInEditor() {
        do {
            let lease = try TinyClipsTemporaryFiles.makeScreenshotLease(fileExtension: "png")
            guard let data = NSBitmapImageRep(cgImage: pixels).representation(using: .png, properties: [:]) else {
                throw CocoaError(.fileWriteUnknown)
            }
            try data.write(to: lease.url)
            let name = SaveService.shared.generatedFileName(for: .screenshot, fileExtension: "png")
            ScreenshotEditorRegistry.shared.present(
                imageURL: lease.url,
                initialSaveURL: lease.url.deletingLastPathComponent().appendingPathComponent(name),
                deleteSourceAfterSave: true,
                onSaved: { url in SaveService.shared.handleSavedFile(url: url, type: .screenshot) },
                onPresentationFailure: {
                    lease.discard()
                    SaveService.shared.showError("Could not open the pinned screenshot in the editor.")
                },
                onUnexpectedClose: { lease.discard() },
                onComplete: { _ in lease.discard() }
            )
        } catch {
            SaveService.shared.showError("Could not open the pinned screenshot in the editor: \(error.localizedDescription)")
        }
    }

    override func sendEvent(_ event: NSEvent) {
        if event.type == .rightMouseDown || (event.type == .leftMouseDown && event.modifierFlags.contains(.control)) {
            NSMenu.popUpContextMenu(actions(), with: event, for: viewport)
            return
        }
        if event.type == .keyDown {
            switch event.keyCode {
            case 53: close()
            case 49: actions().popUp(positioning: nil, at: NSPoint(x: 8, y: viewport.bounds.midY), in: viewport)
            case 123...126:
                if event.modifierFlags.contains(.shift) {
                    resize(by: event.keyCode == 124 || event.keyCode == 126 ? 1.10 : 1 / 1.10)
                    return
                }
                let offsets = [NSPoint(x: -12, y: 0), NSPoint(x: 12, y: 0),
                               NSPoint(x: 0, y: -12), NSPoint(x: 0, y: 12)]
                let delta = offsets[Int(event.keyCode) - 123]
                setFrameOrigin(NSPoint(x: frame.minX + delta.x, y: frame.minY + delta.y))
            default:
                if event.charactersIgnoringModifiers == "c", event.modifierFlags.contains(.command) { copyPin() }
                else { super.sendEvent(event) }
            }
            return
        }
        super.sendEvent(event)
    }

    private func actions() -> NSMenu {
        let menu = NSMenu()
        func add(_ title: String, _ action: Selector, to menu: NSMenu) -> NSMenuItem {
            let item = menu.addItem(withTitle: title, action: action, keyEquivalent: "")
            item.target = self
            return item
        }
        _ = add(String(localized: "Zoom 1:1"), #selector(showNativePixels), to: menu)
        _ = add(String(localized: "Make Larger"), #selector(makeLarger), to: menu)
        _ = add(String(localized: "Make Smaller"), #selector(makeSmaller), to: menu)
        let opacity = NSMenu()
        for percent in [100, 80, 60, 40, 20] {
            let item = add("\(percent)%", #selector(changeOpacity(_:)), to: opacity)
            item.tag = percent
            item.state = abs(alphaValue * 100 - CGFloat(percent)) < 1 ? .on : .off
        }
        menu.addItem(withTitle: String(localized: "Opacity"), action: nil, keyEquivalent: "").submenu = opacity
        _ = add(String(localized: "Enable Click-Through"), #selector(enableClickThrough), to: menu)
        menu.addItem(.separator())
        _ = add(String(localized: "Copy"), #selector(copyPin), to: menu)
        _ = add(String(localized: "Open in Editor"), #selector(openPinInEditor), to: menu)
        _ = add(String(localized: "Close Pin"), #selector(close), to: menu)
        return menu
    }
}

private final class DraggablePinImageView: NSImageView {
    override func mouseDown(with event: NSEvent) {
        window?.performDrag(with: event)
    }
}
