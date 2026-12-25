import AppKit
import SwiftUI
import UniformTypeIdentifiers

private final class ScreenshotEditorViewportMonitorView: NSView {
    var onBackingScaleChange: ((CGFloat) -> Void)?

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        reportBackingScaleChange()
    }

    override func viewDidChangeBackingProperties() {
        super.viewDidChangeBackingProperties()
        reportBackingScaleChange()
    }

    func reportBackingScaleChange() {
        guard window != nil else { return }
        DispatchQueue.main.async { [weak self] in
            guard let self, let scale = self.window?.backingScaleFactor, scale.isFinite, scale > 0 else { return }
            self.onBackingScaleChange?(scale)
        }
    }
}

enum ScreenshotEditorKeyboardShortcut {
    static func selectsCallout(characters: String?, modifiers: NSEvent.ModifierFlags,
                               isRepeat: Bool, isTextInput: Bool, isControl: Bool, hasModal: Bool) -> Bool {
        !isRepeat && !isTextInput && !isControl && !hasModal
            && modifiers.isDisjoint(with: [.command, .option, .control, .shift])
            && characters?.lowercased() == "c"
    }
}

struct ScreenshotEditorViewportEventMonitor: NSViewRepresentable {
    let isEnabled: Bool
    let isReviewingSensitiveText: Bool
    let onZoom: (CGFloat, CGPoint) -> Void
    let onPan: (CGSize) -> Void
    /// Called for an unmodified Return/Enter outside text input; returns whether it was handled.
    let onReturn: () -> Bool
    /// Called for an unmodified Delete outside text input; returns whether it was handled.
    let onDelete: () -> Bool
    let onCalloutShortcut: () -> Void
    /// Called for a secondary click inside the viewport; returns whether it cleared a selection.
    let onRightClick: () -> Bool
    /// Called for an unmodified Esc unless a sheet, popover, or input method needs it. The argument
    /// says whether a text field has focus. Returns whether Esc was acted on; when it was not, the
    /// focused text field just gives up focus.
    let onEscape: (Bool) -> Bool
    let onBackingScaleChange: (CGFloat) -> Void

    func makeCoordinator() -> Coordinator {
        Coordinator(
            isEnabled: isEnabled,
            onZoom: onZoom,
            onPan: onPan,
            onReturn: onReturn,
            onDelete: onDelete,
            onCalloutShortcut: onCalloutShortcut,
            onRightClick: onRightClick,
            onEscape: onEscape
        )
    }

    func makeNSView(context: Context) -> NSView {
        let view = ScreenshotEditorViewportMonitorView()
        view.onBackingScaleChange = onBackingScaleChange
        context.coordinator.install(for: view)
        return view
    }

    func updateNSView(_ nsView: NSView, context: Context) {
        context.coordinator.isEnabled = isEnabled
        context.coordinator.isReviewingSensitiveText = isReviewingSensitiveText
        if !isEnabled || isReviewingSensitiveText {
            context.coordinator.resetSpaceState()
        }
        context.coordinator.onZoom = onZoom
        context.coordinator.onPan = onPan
        context.coordinator.onReturn = onReturn
        context.coordinator.onDelete = onDelete
        context.coordinator.onCalloutShortcut = onCalloutShortcut
        context.coordinator.onRightClick = onRightClick
        context.coordinator.onEscape = onEscape
        if let view = nsView as? ScreenshotEditorViewportMonitorView {
            view.onBackingScaleChange = onBackingScaleChange
        }
    }

    static func dismantleNSView(_ nsView: NSView, coordinator: Coordinator) {
        coordinator.uninstall()
    }

    final class Coordinator {
        var isEnabled: Bool
        var isReviewingSensitiveText = false
        var onZoom: (CGFloat, CGPoint) -> Void
        var onPan: (CGSize) -> Void
        var onReturn: () -> Bool
        var onDelete: () -> Bool
        var onCalloutShortcut: () -> Void
        var onRightClick: () -> Bool
        var onEscape: (Bool) -> Bool

        private weak var monitoredView: NSView?
        private var eventMonitor: Any?
        private var resignActiveObserver: NSObjectProtocol?
        private var isSpacePressed = false
        private var isSpaceDragging = false

        init(
            isEnabled: Bool,
            onZoom: @escaping (CGFloat, CGPoint) -> Void,
            onPan: @escaping (CGSize) -> Void,
            onReturn: @escaping () -> Bool,
            onDelete: @escaping () -> Bool,
            onCalloutShortcut: @escaping () -> Void,
            onRightClick: @escaping () -> Bool,
            onEscape: @escaping (Bool) -> Bool
        ) {
            self.isEnabled = isEnabled
            self.onZoom = onZoom
            self.onPan = onPan
            self.onReturn = onReturn
            self.onDelete = onDelete
            self.onCalloutShortcut = onCalloutShortcut
            self.onRightClick = onRightClick
            self.onEscape = onEscape
        }

        func install(for view: NSView) {
            monitoredView = view
            eventMonitor = NSEvent.addLocalMonitorForEvents(
                matching: [.scrollWheel, .magnify, .keyDown, .keyUp, .leftMouseDown, .leftMouseDragged, .leftMouseUp, .rightMouseDown]
            ) { [weak self] event in
                guard let self else { return event }
                if self.handleSecondaryClick(event) { return nil }
                if self.handleCalloutShortcut(event) { return nil }
                return self.handle(event)
            }
            resignActiveObserver = NotificationCenter.default.addObserver(
                forName: NSApplication.didResignActiveNotification,
                object: nil,
                queue: .main
            ) { [weak self] _ in
                self?.resetSpaceState()
            }
        }

        func uninstall() {
            if let eventMonitor {
                NSEvent.removeMonitor(eventMonitor)
            }
            eventMonitor = nil
            if let resignActiveObserver {
                NotificationCenter.default.removeObserver(resignActiveObserver)
            }
            resignActiveObserver = nil
            resetSpaceState()
        }

        func resetSpaceState() {
            isSpacePressed = false
            isSpaceDragging = false
        }

        private func handle(_ event: NSEvent) -> NSEvent? {
            guard let view = monitoredView,
                  event.window === view.window else {
                return event
            }

            // Esc is handled even while text input has the rest of the monitor switched off.
            if event.type == .keyDown, event.keyCode == 53, let window = view.window {
                return handleEscapeKey(event, in: window)
            }

            guard isEnabled else { return event }

            switch event.type {
            case .keyDown where event.keyCode == 49:
                guard !isReviewingSensitiveText, pointerIsInside(view),
                      !(view.window?.firstResponder is NSTextView) else {
                    return event
                }
                isSpacePressed = true
                return nil
            case .keyUp where event.keyCode == 49:
                guard isSpacePressed else { return event }
                isSpacePressed = false
                isSpaceDragging = false
                return nil
            case .keyDown where event.keyCode == 36 || event.keyCode == 76:
                // Return / keypad Enter. Text fields and controls that use modifiers keep the key.
                guard !event.isARepeat,
                      event.modifierFlags.isDisjoint(with: [.command, .option, .control]),
                      !(view.window?.firstResponder is NSTextView),
                      onReturn() else {
                    return event
                }
                return nil
            case .keyDown where event.keyCode == 51 || event.keyCode == 117:
                // Backspace / forward Delete. Text fields and modified shortcuts keep the key.
                guard !event.isARepeat,
                      event.modifierFlags.isDisjoint(with: [.command, .option, .control, .shift]),
                      !(view.window?.firstResponder is NSTextView),
                      onDelete() else {
                    return event
                }
                return nil
            case .leftMouseDown where isSpacePressed:
                guard contains(event, in: view) else { return event }
                isSpaceDragging = true
                return nil
            case .leftMouseDragged where isSpaceDragging:
                onPan(CGSize(width: event.deltaX, height: event.deltaY))
                return nil
            case .leftMouseUp where isSpaceDragging:
                isSpaceDragging = false
                return nil
            case .scrollWheel:
                guard contains(event, in: view) else { return event }
                if event.modifierFlags.contains(.command) {
                    onZoom(exp(event.scrollingDeltaY * 0.015), localPoint(for: event, in: view))
                } else {
                    onPan(CGSize(width: event.scrollingDeltaX, height: -event.scrollingDeltaY))
                }
                return nil
            case .magnify:
                guard contains(event, in: view) else { return event }
                onZoom(max(0.5, 1 + event.magnification), localPoint(for: event, in: view))
                return nil
            default:
                return event
            }
        }

        private func handleCalloutShortcut(_ event: NSEvent) -> Bool {
            guard isEnabled, event.type == .keyDown, let view = monitoredView,
                  let window = view.window, event.window === window,
                  ScreenshotEditorKeyboardShortcut.selectsCallout(
                    characters: event.charactersIgnoringModifiers, modifiers: event.modifierFlags,
                    isRepeat: event.isARepeat, isTextInput: window.firstResponder is NSTextView,
                    isControl: window.firstResponder is NSControl,
                    hasModal: window.attachedSheet != nil || (window.childWindows ?? []).contains(where: \.isVisible)
                  ) else { return false }
            onCalloutShortcut()
            return true
        }

        private func handleSecondaryClick(_ event: NSEvent) -> Bool {
            guard event.type == .rightMouseDown || (event.type == .leftMouseDown && event.modifierFlags.contains(.control)),
                  let view = monitoredView,
                  event.window === view.window,
                  contains(event, in: view) else {
                return false
            }
            return onRightClick()
        }

        /// SwiftUI's `onExitCommand` only fires while one of the editor's controls has keyboard
        /// focus, which a freshly opened editor does not, so Esc is taken here for the whole window.
        private func handleEscapeKey(_ event: NSEvent, in window: NSWindow) -> NSEvent? {
            guard !event.isARepeat,
                  event.modifierFlags.isDisjoint(with: [.command, .option, .control, .shift]),
                  window.attachedSheet == nil,
                  !(window.childWindows ?? []).contains(where: \.isVisible) else {
                return event
            }

            let textView = window.firstResponder as? NSTextView
            // An input method uses Esc to cancel its composition.
            if textView?.hasMarkedText() == true {
                return event
            }

            if !onEscape(textView != nil), textView != nil {
                window.makeFirstResponder(nil)
            }
            return nil
        }

        private func contains(_ event: NSEvent, in view: NSView) -> Bool {
            view.bounds.contains(view.convert(event.locationInWindow, from: nil))
        }

        private func localPoint(for event: NSEvent, in view: NSView) -> CGPoint {
            let point = view.convert(event.locationInWindow, from: nil)
            return CGPoint(x: point.x, y: view.bounds.height - point.y)
        }

        private func pointerIsInside(_ view: NSView) -> Bool {
            guard let window = view.window else { return false }
            let pointInWindow = window.convertPoint(fromScreen: NSEvent.mouseLocation)
            return view.bounds.contains(view.convert(pointInWindow, from: nil))
        }
    }
}

struct ScreenshotEditorScrollBars: View {
    let contentSize: CGSize
    let viewportSize: CGSize
    let panOffset: CGSize
    let onSetHorizontalPan: (CGFloat) -> Void
    let onSetVerticalPan: (CGFloat) -> Void

    var body: some View {
        ZStack {
            if contentSize.width > viewportSize.width {
                ZoomHorizontalScrollBar(
                    contentWidth: contentSize.width,
                    viewportWidth: viewportSize.width,
                    pan: panOffset.width,
                    onSetPan: onSetHorizontalPan
                )
                .padding(.horizontal, 12)
                .padding(.bottom, 6)
                .frame(maxHeight: .infinity, alignment: .bottom)
            }

            if contentSize.height > viewportSize.height {
                ZoomVerticalScrollBar(
                    contentHeight: contentSize.height,
                    viewportHeight: viewportSize.height,
                    pan: panOffset.height,
                    onSetPan: onSetVerticalPan
                )
                .padding(.trailing, 6)
                .padding(.vertical, 12)
                .frame(maxWidth: .infinity, alignment: .trailing)
            }
        }
    }
}

private struct ZoomHorizontalScrollBar: View {
    let contentWidth: CGFloat
    let viewportWidth: CGFloat
    let pan: CGFloat
    let onSetPan: (CGFloat) -> Void

    var body: some View {
        GeometryReader { geometry in
            let trackWidth = geometry.size.width
            let thumbWidth = max(28, trackWidth * min(1, viewportWidth / contentWidth))
            let travel = max(0, trackWidth - thumbWidth)
            let maxPan = max(0, (contentWidth - viewportWidth) / 2)
            let progress = maxPan > 0 ? (maxPan - pan) / (2 * maxPan) : 0

            ZStack(alignment: .leading) {
                Capsule().fill(.black.opacity(0.12))
                Capsule()
                    .fill(.secondary.opacity(0.55))
                    .frame(width: thumbWidth)
                    .offset(x: travel * progress)
            }
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        let thumbPosition = min(travel, max(0, value.location.x - thumbWidth / 2))
                        let newProgress = travel > 0 ? thumbPosition / travel : 0
                        onSetPan(maxPan - newProgress * 2 * maxPan)
                    }
            )
            .accessibilityElement()
            .accessibilityLabel("Horizontal canvas scroll")
            .accessibilityValue("\(Int(progress * 100)) percent")
            .focusable()
            .onMoveCommand { direction in
                switch direction {
                case .left:
                    onSetPan(min(maxPan, pan + 40))
                case .right:
                    onSetPan(max(-maxPan, pan - 40))
                default:
                    break
                }
            }
            .accessibilityAdjustableAction { direction in
                switch direction {
                case .increment:
                    onSetPan(max(-maxPan, pan - 40))
                case .decrement:
                    onSetPan(min(maxPan, pan + 40))
                @unknown default:
                    break
                }
            }
        }
        .frame(height: 8)
    }
}

private struct ZoomVerticalScrollBar: View {
    let contentHeight: CGFloat
    let viewportHeight: CGFloat
    let pan: CGFloat
    let onSetPan: (CGFloat) -> Void

    var body: some View {
        GeometryReader { geometry in
            let trackHeight = geometry.size.height
            let thumbHeight = max(28, trackHeight * min(1, viewportHeight / contentHeight))
            let travel = max(0, trackHeight - thumbHeight)
            let maxPan = max(0, (contentHeight - viewportHeight) / 2)
            let progress = maxPan > 0 ? (maxPan - pan) / (2 * maxPan) : 0

            ZStack(alignment: .top) {
                Capsule().fill(.black.opacity(0.12))
                Capsule()
                    .fill(.secondary.opacity(0.55))
                    .frame(height: thumbHeight)
                    .offset(y: travel * progress)
            }
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        let thumbPosition = min(travel, max(0, value.location.y - thumbHeight / 2))
                        let newProgress = travel > 0 ? thumbPosition / travel : 0
                        onSetPan(maxPan - newProgress * 2 * maxPan)
                    }
            )
            .accessibilityElement()
            .accessibilityLabel("Vertical canvas scroll")
            .accessibilityValue("\(Int(progress * 100)) percent")
            .focusable()
            .onMoveCommand { direction in
                switch direction {
                case .up:
                    onSetPan(min(maxPan, pan + 40))
                case .down:
                    onSetPan(max(-maxPan, pan - 40))
                default:
                    break
                }
            }
            .accessibilityAdjustableAction { direction in
                switch direction {
                case .increment:
                    onSetPan(max(-maxPan, pan - 40))
                case .decrement:
                    onSetPan(min(maxPan, pan + 40))
                @unknown default:
                    break
                }
            }
        }
        .frame(width: 8)
    }
}

private struct ExportAlignmentGrid: View {
    @Binding var horizontalAlignment: ExportHorizontalAlignment
    @Binding var verticalAlignment: ExportVerticalAlignment

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("Image alignment")
                .font(.caption)
                .foregroundStyle(.secondary)

            VStack(spacing: 4) {
                ForEach(ExportVerticalAlignment.allCases) { vertical in
                    HStack(spacing: 4) {
                        ForEach(ExportHorizontalAlignment.allCases) { horizontal in
                            alignmentButton(horizontal: horizontal, vertical: vertical)
                        }
                    }
                }
            }
            .padding(4)
            .background(.secondary.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
            .fixedSize()
        }
        .accessibilityElement(children: .contain)
    }

    private func alignmentButton(
        horizontal: ExportHorizontalAlignment,
        vertical: ExportVerticalAlignment
    ) -> some View {
        let isSelected = horizontalAlignment == horizontal && verticalAlignment == vertical

        return Button {
            horizontalAlignment = horizontal
            verticalAlignment = vertical
        } label: {
            RoundedRectangle(cornerRadius: 5)
            .fill(isSelected ? Color.accentColor : .secondary.opacity(0.14))
            .frame(width: 30, height: 30)
            .overlay {
                RoundedRectangle(cornerRadius: 2)
                    .fill(isSelected ? .white : .secondary)
                    .frame(width: 10, height: 6)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: previewAlignment(horizontal: horizontal, vertical: vertical))
                    .padding(5)
            }
        }
        .buttonStyle(.plain)
        .help("\(vertical.label) \(horizontal.label)")
        .accessibilityLabel("\(vertical.label) \(horizontal.label) image alignment")
        .accessibilityValue(isSelected ? "Selected" : "Not selected")
    }

    private func previewAlignment(
        horizontal: ExportHorizontalAlignment,
        vertical: ExportVerticalAlignment
    ) -> Alignment {
        switch (horizontal, vertical) {
        case (.leading, .top): return .topLeading
        case (.center, .top): return .top
        case (.trailing, .top): return .topTrailing
        case (.leading, .center): return .leading
        case (.center, .center): return .center
        case (.trailing, .center): return .trailing
        case (.leading, .bottom): return .bottomLeading
        case (.center, .bottom): return .bottom
        case (.trailing, .bottom): return .bottomTrailing
        }
    }
}

// MARK: - Screenshot Styles

private struct ScreenshotLookPicker: View {
    @ObservedObject var editor: ScreenshotEditorViewModel
    @ObservedObject private var catalog = ScreenshotLookCatalog.shared
    @Binding var isPresented: Bool
    @Environment(\.openWindow) private var openWindow
    @State private var errorMessage: String?
    @State private var defaultStyle: ScreenshotLookStyle?

    private var active: ScreenshotLook? { editor.activeLook(in: catalog) }
    private var styleName: String { active?.name ?? (editor.usesDefaultTools ? "Default" : "Custom") }
    private var modified: Bool { active.map(editor.isModified) ?? false }

    var body: some View {
        Button {
            do {
                try catalog.reload()
                errorMessage = nil
            } catch {
                errorMessage = error.localizedDescription
                AccessibilityAnnouncementService.shared.announce(error.localizedDescription, priority: .medium)
            }
            defaultStyle = editor.defaultLookPreview()
            isPresented = true
        } label: {
            EditorStylesLabel(modified: modified)
        }
        .accessibilityLabel("Styles")
        .accessibilityValue("\(styleName)\(modified ? ", modified" : "")")
        .help("Style: \(styleName)\(modified ? " (modified)" : ""). Choose a style for the canvas and your next mark.")
        .popover(isPresented: $isPresented, arrowEdge: .bottom) {
            VStack(alignment: .leading, spacing: 10) {
                picker
                if let defaultToolsError = editor.defaultToolsError {
                    Text(defaultToolsError)
                        .foregroundStyle(.red)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if let errorMessage {
                    Text(errorMessage)
                        .foregroundStyle(.red)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .frame(width: 312, alignment: .leading)
            .padding()
        }
    }

    private var picker: some View {
        let count = editor.restyleCount
        return VStack(alignment: .leading, spacing: 10) {
            Text("Styles").font(.headline)
            Group {
                if !editor.canApplyLook {
                    Text("Finish the current edit before changing styles.")
                } else if editor.backgroundStyle == .wallpaper {
                    Text("Your image stays in place. Styles never save background images.")
                } else {
                    Text("Default remembers tool settings. Named styles also change the canvas. Existing markup stays as it is.")
                }
            }
            .fixedSize(horizontal: false, vertical: true)
            ScrollView {
                LazyVStack(spacing: 4) {
                    row(nil, isDefault: true)
                    row(nil)
                    ForEach(catalog.looks) { look in row(look) }
                }
                .padding(3)
            }
            .frame(height: min(240, CGFloat(catalog.looks.count + 2) * 60 + 6))
            Button("Restyle existing markup (\(count))") {
                editor.restyleExistingMarkup()
                isPresented = false
            }
            .disabled(!editor.canApplyLook || count == 0)
            Divider()
            Button("Manage styles…") {
                isPresented = false
                let manager = SettingsWindowManager.shared
                manager.styleFocusRequest = .init(styleID: active?.id)
                manager.selectedTab = .styles
                openWindow(id: "settings-window")
            }
            .help("Create and edit styles in Settings → Styles.")
        }
    }

    private func row(_ look: ScreenshotLook?, isDefault: Bool = false) -> some View {
        let title = look?.name ?? (isDefault ? "Default" : "Custom")
        let style = look?.style ?? (isDefault ? defaultStyle : nil) ?? editor.lookStyle
        let selected = look?.id == active?.id && (look != nil || isDefault == editor.usesDefaultTools)
        let changed = selected && modified
        return HStack(spacing: 6) {
            Button {
                guard editor.canApplyLook else { return }
                if isDefault {
                    editor.applyDefaultTools()
                    guard editor.defaultToolsError == nil else { return }
                } else if let look { editor.applyLook(look) }
                else { editor.associateLook(nil) }
                isPresented = false
            } label: {
                HStack(spacing: 8) {
                    ScreenshotLookPreview(style: style)
                    VStack(alignment: .leading) {
                        Text(title).lineLimit(1)
                        if isDefault { Text("Remembers tool settings").font(.caption).foregroundStyle(.secondary) }
                        else if look == nil { Text("This editor only").font(.caption).foregroundStyle(.secondary) }
                        if changed { Text("Modified").font(.caption).foregroundStyle(.secondary) }
                        if style.canvas.backdrop == .keep {
                            Text("Keep backdrop").font(.caption).foregroundStyle(.secondary)
                        }
                    }
                    Spacer()
                    if selected { Image(systemName: "checkmark").foregroundStyle(.tint) }
                }
                .padding(4)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .background(selected ? Color.accentColor.opacity(0.12) : .clear, in: RoundedRectangle(cornerRadius: 6))
            .accessibilityLabel("\(title)\(changed ? ", modified" : "")\(style.canvas.backdrop == .keep ? ", keep backdrop" : "")")
            .accessibilityAddTraits(selected ? .isSelected : [])
            .help(isDefault ? "Use remembered annotation settings without changing the canvas."
                  : look == nil ? "Keep current values without saving changes for other screenshots." : title)
            .disabled(!editor.canApplyLook || (isDefault && defaultStyle == nil))
        }
    }
}

// MARK: - Editor View

enum ScreenshotEditorSaveDestination {
    static func resolve(
        currentURL: URL,
        format: ImageFormat,
        needsPermanentURL: Bool,
        configuredDirectory: URL,
        temporaryRoot: URL = TinyClipsTemporaryFiles.directoryURL,
        generate: () -> URL
    ) -> URL? {
        if needsPermanentURL {
            guard TinyClipsTemporaryFiles.canSaveScreenshotPermanently(
                at: configuredDirectory,
                root: temporaryRoot
            ) else { return nil }
            let generated = generate()
            return TinyClipsTemporaryFiles.canSaveScreenshotPermanently(at: generated, root: temporaryRoot)
                ? generated
                : nil
        }
        let currentExtension = currentURL.pathExtension.lowercased()
        if currentExtension == format.rawValue || (format == .jpeg && currentExtension == "jpeg") {
            return currentURL
        }
        return SaveService.uniqueURL(
            in: currentURL.deletingLastPathComponent(),
            filename: "\(currentURL.deletingPathExtension().lastPathComponent).\(format.rawValue)"
        )
    }
}

private struct ScreenshotEditorCopyLabel: View {
    @ObservedObject var feedback: CopyFeedback

    var body: some View {
        Label {
            Text("Copy")
        } icon: {
            CopyFeedbackIcon(isCopied: feedback.isCopied())
        }
    }
}

private struct OutsideMarksMenu: View {
    @ObservedObject var editor: ScreenshotEditorViewModel
    let inPreview: Bool

    private func description(_ mark: ScreenshotAnnotation, index: Int) -> String {
        let bounds = editor.markBounds(mark)
        let frame = editor.visiblePixelRect ?? .zero
        let extent = frame.intersects(bounds) ? "partly outside" : "fully outside"
        let oversized = bounds.width > frame.width || bounds.height > frame.height
        return "\(index + 1). \(mark.tool.label), \(extent)\(oversized ? " (too large to fit)" : "")"
    }

    var body: some View {
        let outside = editor.marksOutsideFrame
        let marks = editor.annotations
        if !outside.isEmpty {
            Menu {
                Text("Bring into frame")
                ForEach(outside, id: \.self) { index in
                    let mark = marks[index]
                    let label = description(mark, index: index)
                    Button(label) {
                        editor.bringIntoFrame(mark.id, inPreview: inPreview)
                    }
                    .accessibilityLabel("Bring into frame: \(label)")
                }
                Divider()
                Text("Oversized marks are centered. Resize them in the editor.")
            } label: {
                Label("Outside frame: \(outside.count)", systemImage: "exclamationmark.triangle")
            }
            .fixedSize()
            .disabled(!editor.canApplyLook)
            .help("Keep these marks or bring them into the frame individually.")
        }
    }
}

private struct ScreenshotReplacementPreview: View {
    let source: ScreenshotReplacement
    let editor: ScreenshotEditorViewModel
    @StateObject private var draft: ScreenshotEditorViewModel
    @State private var placement: ScreenshotPlacement = .fit
    @Environment(\.dismiss) private var dismiss
    @Environment(\.displayScale) private var displayScale

    init(source: ScreenshotReplacement, editor: ScreenshotEditorViewModel) {
        self.source = source
        self.editor = editor
        _draft = StateObject(wrappedValue: editor.replacementPreview(source))
    }

    private var dimensions: String {
        let size = draft.imagePixelSize
        let pixels = "\(Int(size.width)) × \(Int(size.height)) px"
        guard let crop = draft.appliedCropPixelRect else { return pixels }
        return "\(pixels) · Crop: \(Int(crop.width)) × \(Int(crop.height)) at (\(Int(crop.minX)), \(Int(crop.minY)))"
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("Replace Image").font(.title2.bold())
                Spacer()
                Text(dimensions).monospacedDigit().foregroundStyle(.secondary)
            }
            Picker("Marks and crop", selection: $placement) {
                ForEach(ScreenshotPlacement.allCases, id: \.self) { Text($0.rawValue).tag($0) }
            }
            .pickerStyle(.segmented)
            .onChange(of: placement) { _, mode in draft.placeMarks(from: editor, placement: mode) }
            GeometryReader { geo in
                ScreenshotEditorCanvasView(viewModel: draft, containerSize: geo.size, zoomScale: 1,
                                           backingScale: displayScale, panOffset: .zero)
                    .allowsHitTesting(false)
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel("Replacement preview, \(draft.annotations.count) editable marks")
            }
            .clipped()
            if draft.replacementCropEmpty {
                Label("The crop misses the image. Switch placement or cancel and adjust the crop.", systemImage: "exclamationmark.triangle")
            } else if draft.replacementCropClipped {
                Label("The crop is clipped to the new image bounds.", systemImage: "exclamationmark.triangle")
            }
            Text("Sensitive fields may have moved. All masks are unverified. Review the new image after applying before you copy or save.")
                .fixedSize(horizontal: false, vertical: true)
            HStack {
                OutsideMarksMenu(editor: draft, inPreview: true)
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Apply") {
                    if editor.applyReplacement(source, preview: draft) { dismiss() }
                }
                .keyboardShortcut(.defaultAction)
                .disabled(draft.replacementCropEmpty || !editor.canApplyLook)
            }
        }
        .padding(20)
        .frame(minWidth: 580, idealWidth: 760, minHeight: 400, idealHeight: 520)
    }
}

private struct ScreenshotPrivacyPreview: View {
    let editor: ScreenshotEditorViewModel
    @Environment(\.dismiss) private var dismiss
    @Environment(\.displayScale) private var displayScale
    @State private var image: CGImage?
    @State private var actualSize = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("Review privacy").font(.title2.bold())
                Spacer()
                Toggle("Actual size", isOn: $actualSize)
            }
            Text("Inspect the whole image, including magnifiers. Sensitive fields may have moved. If anything is exposed, keep editing and adjust your masks. Finding sensitive text can miss details.")
                .fixedSize(horizontal: false, vertical: true)
            Group {
                if let image {
                    let picture = Image(image, scale: displayScale, label: Text("Flattened screenshot"))
                    if actualSize {
                        ScrollView([.horizontal, .vertical]) { picture.fixedSize() }
                    } else {
                        picture.resizable().scaledToFit()
                    }
                } else {
                    Text("Could not render the review. Keep editing and try again.")
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            HStack {
                Spacer()
                Button("Keep editing") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("I reviewed the image") {
                    editor.confirmPrivacyReview()
                    dismiss()
                }
                .disabled(image == nil)
                .accessibilityHint("Enables copying and saving this replacement.")
            }
        }
        .padding(20)
        .frame(minWidth: 580, idealWidth: 760, minHeight: 400, idealHeight: 520)
        .onAppear { image = editor.renderFinalImage()?.cgImage }
    }
}

struct ScreenshotEditorView: View {
    let imageURL: URL
    let initialSaveURL: URL
    let deleteSourceAfterSave: Bool
    let onSaved: ((URL) -> Void)?
    let onDone: (URL?) -> Void

    @StateObject private var viewModel: ScreenshotEditorViewModel
    @EnvironmentObject private var captureManager: CaptureManager
    @State private var replacement: ScreenshotReplacement?
    @State private var isReviewingPrivacy = false
    private var isPreviewing: Bool { isReviewingPrivacy || viewModel.isReplacingImage }
    @ObservedObject private var lifecycle: ScreenshotEditorLifecycle
    private var isSaving: Bool { lifecycle.isSaving }
    private var lastSavedURL: URL? { lifecycle.lastSavedURL }
    @State private var showsInspector = true
    @State private var activePopover: EditorPopover?
    @State private var showExitConfirmation = false
    @State private var closePrompt: ScreenshotEditorClosePrompt = .discardChanges
    @AppStorage(CaptureSettings.confirmEditorEscapeKey) private var confirmOnEscape = true
    @State private var nativeSizeSelected: Bool
    @State private var showDeleteConfirmation = false
    @State private var showClearAnnotationsConfirmation = false
    @State private var currentSaveURL: URL
    @State private var zoomScale: CGFloat = 1
    @State private var panOffset: CGSize = .zero
    @State private var viewportSize: CGSize = .zero
    @State private var backingScaleFactor: CGFloat = 1
    @State private var isEmojiTextEntryFocused = false
    @State private var isScalePopoverPresented = false
    @State private var isShapePickerPresented = false
    @State private var isLookPickerPresented = false
    @State private var selectedTextDraft = ""
    @FocusState private var isAnnotationTextFocused: Bool
    @FocusState private var isPhraseFocused: Bool

    init(
        imageURL: URL,
        initialSaveURL: URL,
        deleteSourceAfterSave: Bool,
        lifecycle: ScreenshotEditorLifecycle,
        onSaved: ((URL) -> Void)? = nil,
        onDone: @escaping (URL?) -> Void
    ) {
        self.imageURL = imageURL
        self.initialSaveURL = initialSaveURL
        self.deleteSourceAfterSave = deleteSourceAfterSave
        self.onSaved = onSaved
        self.onDone = onDone
        self.lifecycle = lifecycle
        _viewModel = StateObject(wrappedValue: ScreenshotEditorViewModel(
            url: imageURL, toolPreferences: ScreenshotDefaultToolPreferences(defaults: .standard)))
        _currentSaveURL = State(initialValue: initialSaveURL)
        _nativeSizeSelected = State(
            initialValue: UserDefaults.standard.bool(forKey: CaptureSettings.screenshotEditorNativeSizeKey)
        )
    }

    private var propertyInspector: some View {
        ScreenshotPropertyInspector(viewModel: viewModel, selectedTextDraft: $selectedTextDraft,
                                    isEmojiTextEntryFocused: $isEmojiTextEntryFocused, textFocus: $isAnnotationTextFocused)
    }
}

private struct ScreenshotRailSymbol: View {
    let tool: EditTool
    let shape: ShapeKind
    let isSelected: Bool
    let size: CGFloat
    @State private var isHovered = false

    var body: some View {
        let background = RoundedRectangle(cornerRadius: 9)
        Image(systemName: tool == .shape ? shape.symbolName : tool.rawValue)
            .font(.system(size: 16, weight: isSelected ? .semibold : .regular))
            .frame(width: size, height: size)
            .overlay(alignment: .bottomTrailing) {
                if tool == .shape {
                    Image(systemName: "chevron.right")
                        .font(.system(size: 8, weight: .bold))
                        .padding(4)
                }
            }
            .background(isSelected ? Color.accentColor.opacity(0.18) : Color.primary.opacity(isHovered ? 0.08 : 0), in: background)
            .overlay { if isSelected { background.strokeBorder(Color.accentColor, lineWidth: 1.5) } }
            .contentShape(background)
            .onHover { isHovered = $0 }
    }
}

struct ScreenshotToolTile: View {
    let tool: EditTool
    let shape: ShapeKind
    let isSelected: Bool
    let title: String

    var body: some View {
        VStack(spacing: 3) {
            Image(systemName: tool == .shape ? shape.symbolName : tool.rawValue)
                .font(.system(size: 16))
                .frame(height: 20)
            Text(title)
                .font(.system(size: 10))
                .lineLimit(1)
                .minimumScaleFactor(0.75)
        }
        .padding(.horizontal, 2)
        .frame(maxWidth: .infinity, minHeight: 46)
        .background(isSelected ? Color.accentColor.opacity(0.2) : Color.clear)
        .clipShape(RoundedRectangle(cornerRadius: 6))
        .contentShape(RoundedRectangle(cornerRadius: 6))
    }
}

struct ScreenshotPropertyInspector: View {
    @ObservedObject var viewModel: ScreenshotEditorViewModel
    @Binding var selectedTextDraft: String
    @Binding var isEmojiTextEntryFocused: Bool
    let textFocus: FocusState<Bool>.Binding
    @State private var isStrokeAdvancedExpanded = false
    /// Set when Custom is chosen while the values still match a preset, so the picker stays on
    /// Custom while the sliders are adjusted.
    @State private var isChoosingCustomArrow = false
    @State private var isTextBoxDetailsExpanded = false

    var body: some View {
        if viewModel.selectedTool == .background { backgroundControls }
        else { styleControls }
    }

    private var inspectorTool: EditTool {
        viewModel.inspectorTool
    }

    private var primaryColorLabel: String? {
        switch inspectorTool {
        case .arrow, .line:
            // Arrows and lines are filled bodies; their stroke is a separate outline.
            return "Fill"
        case .rectangle, .circle, .shape, .pencil:
            return "Stroke color"
        case .text, .callout:
            return "Text color"
        case .number:
            return "Badge"
        default:
            return nil
        }
    }

    private var showsFillColorPicker: Bool {
        viewModel.showsShapeFillControl
    }

    private var showsNumberTextColorPicker: Bool {
        inspectorTool == .number
    }

    private var primaryColorBinding: Binding<Color> {
        Binding(
            get: {
                switch viewModel.inspectorTool {
                case .text, .callout:
                    viewModel.selectedTextColor() ?? viewModel.defaultTextAppearance.textColor
                case .number:
                    viewModel.selectedNumberBadgeColor() ?? viewModel.selectedColor
                default:
                    viewModel.selectedShapeColor() ?? viewModel.selectedColor
                }
            },
            set: { newValue in
                if viewModel.inspectorTool == .text || viewModel.inspectorTool == .callout {
                    _ = viewModel.updateTextColor(newValue)
                } else if viewModel.inspectorTool != .number || !viewModel.updateSelectedNumberBadgeColor(newValue) {
                    viewModel.setStrokeColor(newValue)
                }
            }
        )
    }

    private var fillColorBinding: Binding<Color> {
        Binding(
            get: {
                viewModel.selectedShapeFillColor() ?? viewModel.selectedFillColor
            },
            set: { viewModel.setShapeFill($0) }
        )
    }

    private var primaryFillOpacityBinding: Binding<CGFloat> {
        Binding(
            get: {
                AnnotationColorOpacity.percent(for: primaryColorBinding.wrappedValue)
            },
            set: { newValue in
                let color = AnnotationColorOpacity.applying(newValue, to: primaryColorBinding.wrappedValue)
                if viewModel.inspectorTool.usesGradient {
                    viewModel.setStrokeColor(color, keepingGradient: true)
                } else {
                    primaryColorBinding.wrappedValue = color
                }
            }
        )
    }

    private var shapeFillOpacityBinding: Binding<CGFloat> {
        Binding(
            get: {
                AnnotationColorOpacity.percent(for: fillColorBinding.wrappedValue)
            },
            set: { newValue in
                let color = AnnotationColorOpacity.applying(
                    newValue,
                    to: fillColorBinding.wrappedValue,
                    fallback: Color(nsColor: NSColor(srgbRed: 1, green: 0.835, blue: 0, alpha: 1))
                )
                viewModel.setShapeFill(color, gradient: viewModel.inspectorFillGradient)
            }
        )
    }

    private var textBoxBackgroundOpacityBinding: Binding<CGFloat> {
        Binding(
            get: {
                AnnotationColorOpacity.percent(for: textBoxBackgroundBinding.wrappedValue)
            },
            set: { newValue in
                textBoxBackgroundBinding.wrappedValue = AnnotationColorOpacity.applying(
                    newValue,
                    to: textBoxBackgroundBinding.wrappedValue,
                    fallback: Color(nsColor: NSColor(srgbRed: 0.95, green: 0.95, blue: 0.96, alpha: 1))
                )
            }
        )
    }

    private var startCapBinding: Binding<StrokeCap> {
        Binding(
            get: { viewModel.selectedStartCap() ?? viewModel.startCap },
            set: { newValue in
                if !viewModel.updateSelectedStartCap(newValue) {
                    viewModel.startCap = newValue
                }
            }
        )
    }

    private var endCapBinding: Binding<StrokeCap> {
        Binding(
            get: { viewModel.selectedEndCap() ?? viewModel.endCap },
            set: { newValue in
                if !viewModel.updateSelectedEndCap(newValue) {
                    viewModel.endCap = newValue
                }
            }
        )
    }

    private var strokeAlignmentBinding: Binding<StrokeAlignment> {
        Binding(
            get: {
                viewModel.selectedStrokeAlignment()
                    ?? (viewModel.inspectorTool.usesOutline ? viewModel.outlineAlignment : viewModel.strokeAlignment)
            },
            set: { newValue in
                if viewModel.updateSelectedStrokeAlignment(newValue) {
                    return
                }
                if viewModel.inspectorTool.usesOutline {
                    viewModel.outlineAlignment = newValue
                } else {
                    viewModel.strokeAlignment = newValue
                }
            }
        )
    }

    private var lineJoinBinding: Binding<StrokeJoin> {
        Binding(
            get: { viewModel.selectedLineJoin() ?? viewModel.lineJoin },
            set: { newValue in
                if !viewModel.updateSelectedLineJoin(newValue) {
                    viewModel.lineJoin = newValue
                }
            }
        )
    }

    private var outlineColorBinding: Binding<Color> {
        Binding(
            get: { viewModel.selectedOutlineColor() ?? viewModel.outlineColor },
            set: { newValue in
                if !viewModel.updateSelectedOutlineColor(newValue) {
                    viewModel.outlineColor = newValue
                }
            }
        )
    }

    private var outlineWidthBinding: Binding<CGFloat> {
        Binding(
            get: { viewModel.selectedOutlineWidth() ?? viewModel.outlineWidth },
            set: { newValue in
                let width = newValue.rounded()
                if !viewModel.updateSelectedOutlineWidth(width) {
                    viewModel.outlineWidth = width
                }
            }
        )
    }

    private var lineWidthBinding: Binding<CGFloat> {
        Binding(
            get: {
                viewModel.selectedShapeLineWidth() ?? viewModel.lineWidth
            },
            set: { newValue in
                let width = newValue.rounded()
                if !viewModel.updateSelectedShapeLineWidth(width) {
                    viewModel.lineWidth = width
                }
            }
        )
    }

    private var numberTextColorBinding: Binding<Color> {
        Binding(
            get: {
                viewModel.selectedNumberTextColor() ?? viewModel.numberTextColor
            },
            set: { newValue in
                if !viewModel.updateSelectedNumberTextColor(newValue) {
                    viewModel.numberTextColor = newValue
                }
            }
        )
    }

    private var numberSizeBinding: Binding<CGFloat> {
        Binding(
            get: {
                viewModel.selectedNumberSizeMultiplier() ?? viewModel.numberSizeMultiplier
            },
            set: { newValue in
                if !viewModel.updateSelectedNumberSizeMultiplier(newValue) {
                    viewModel.numberSizeMultiplier = newValue
                }
            }
        )
    }

    private var redactionStrengthBinding: Binding<RedactionStrength> {
        Binding(
            get: {
                viewModel.selectedRedactionStrength() ?? viewModel.redactionStrength
            },
            set: { newValue in
                if !viewModel.updateSelectedRedactionStrength(newValue) {
                    viewModel.redactionStrength = newValue
                }
            }
        )
    }

    private var arrowShapeBinding: Binding<ArrowShapeOptions> {
        Binding(
            get: { viewModel.selectedArrowShape() ?? viewModel.arrowShape },
            set: { newValue in
                if !viewModel.updateSelectedArrowShape(newValue) {
                    viewModel.arrowShape = newValue
                }
            }
        )
    }

    private var arrowPresetBinding: Binding<ArrowPreset> {
        Binding(
            get: { isChoosingCustomArrow ? .custom : arrowShapeBinding.wrappedValue.preset },
            set: { preset in
                guard preset != .custom else {
                    // Custom is whatever the sliders say, so choosing it opens them.
                    isChoosingCustomArrow = true
                    isStrokeAdvancedExpanded = true
                    return
                }
                isChoosingCustomArrow = false
                arrowShapeBinding.wrappedValue = ArrowShapeOptions(preset: preset)
            }
        )
    }

    /// A percent slider bound to one field of the arrow's shape.
    private func arrowSlider(_ title: String, _ keyPath: WritableKeyPath<ArrowShapeOptions, CGFloat>, in range: ClosedRange<CGFloat>) -> some View {
        let percent = Binding<CGFloat>(
            get: { (arrowShapeBinding.wrappedValue[keyPath: keyPath] * 100).rounded() },
            set: { newValue in
                var shape = arrowShapeBinding.wrappedValue
                shape[keyPath: keyPath] = newValue.rounded() / 100
                arrowShapeBinding.wrappedValue = shape
            }
        )
        return annotationSlider(
            title,
            value: percent,
            range: (range.lowerBound * 100)...(range.upperBound * 100),
            displayValue: "\(Int(percent.wrappedValue))%",
            onEditingChanged: viewModel.setAdjustingSelectedArrowShape
        )
    }

    /// A short list of choices as segments, titled above so they fit the inspector's width.
    private func segmentedPicker<Option: Identifiable & Hashable>(
        _ title: String,
        accessibilityLabel: String? = nil,
        selection: Binding<Option>,
        options: [Option],
        label: @escaping (Option) -> String
    ) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title)
                .accessibilityHidden(true)
            Picker(accessibilityLabel ?? title, selection: selection) {
                ForEach(options) { option in
                    Text(label(option)).tag(option)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .controlSize(.small)
        }
    }

    private var textFontFamilyBinding: Binding<String> {
        Binding(
            get: {
                viewModel.selectedTextFontFamily() ?? viewModel.textFontFamily
            },
            set: { newValue in
                if !viewModel.updateSelectedTextFontFamily(newValue) {
                    viewModel.textFontFamily = newValue
                }
            }
        )
    }

    private var textFontSizeBinding: Binding<CGFloat> {
        Binding(
            get: {
                viewModel.selectedTextFontSize() ?? viewModel.textFontSize
            },
            set: { newValue in
                // Whole sizes, without a stepped slider's tick marks.
                let size = newValue.rounded()
                if !viewModel.updateSelectedTextFontSize(size) {
                    viewModel.textFontSize = size
                }
            }
        )
    }

    private var textBoldBinding: Binding<Bool> {
        Binding(
            get: {
                viewModel.selectedTextBold() ?? viewModel.textIsBold
            },
            set: { newValue in
                if !viewModel.updateSelectedTextBold(newValue) {
                    viewModel.textIsBold = newValue
                }
            }
        )
    }

    private var textItalicBinding: Binding<Bool> {
        Binding(
            get: {
                viewModel.selectedTextItalic() ?? viewModel.textIsItalic
            },
            set: { newValue in
                if !viewModel.updateSelectedTextItalic(newValue) {
                    viewModel.textIsItalic = newValue
                }
            }
        )
    }

    private var textUnderlineBinding: Binding<Bool> {
        Binding(
            get: {
                viewModel.selectedTextUnderline() ?? viewModel.textIsUnderlined
            },
            set: { newValue in
                if !viewModel.updateSelectedTextUnderline(newValue) {
                    viewModel.textIsUnderlined = newValue
                }
            }
        )
    }

    private var textBoxBackgroundBinding: Binding<Color> {
        Binding(
            get: { viewModel.textBoxStyleForInspector().backgroundColor },
            set: viewModel.updateTextBoxBackgroundColor
        )
    }

    private var textBoxBorderColorBinding: Binding<Color> {
        Binding(
            get: { viewModel.textBoxStyleForInspector().borderColor },
            set: viewModel.updateTextBoxBorderColor
        )
    }

    private var textBoxBorderWidthBinding: Binding<CGFloat> {
        Binding(
            get: { viewModel.textBoxStyleForInspector().borderWidth },
            set: viewModel.updateTextBoxBorderWidth
        )
    }

    private var textBoxPaddingBinding: Binding<CGFloat> {
        Binding(
            get: { viewModel.textBoxStyleForInspector().padding },
            set: viewModel.updateTextBoxPadding
        )
    }

    private var textBoxCornerRadiusBinding: Binding<CGFloat> {
        Binding(
            get: { viewModel.textBoxStyleForInspector().cornerRadius },
            set: viewModel.updateTextBoxCornerRadius
        )
    }

    private func handleTextSliderEditing(_ isEditing: Bool) {
        if isEditing {
            viewModel.beginSelectedTextStyleEdit()
        } else {
            viewModel.endSelectedTextStyleEdit()
        }
    }

    private func opacitySlider(
        _ title: String,
        value: Binding<CGFloat>,
        onEditingChanged: @escaping (Bool) -> Void
    ) -> some View {
        annotationSlider(
            title,
            value: Binding(get: { value.wrappedValue }, set: { value.wrappedValue = $0.rounded() }),
            range: AnnotationColorOpacity.percentRange,
            displayValue: "\(Int(value.wrappedValue))%",
            onEditingChanged: onEditingChanged
        )
    }

    /// The canvas and export bar. Kept out of `body`, whose modifier chain is already near what
    /// the compiler can type-check in one expression.
}

extension ScreenshotEditorView {
    private var canvasPane: some View {
        VStack(spacing: 0) {
            if viewModel.replacementSaves.protectsInputs { replacementReview }
            GeometryReader { geo in
                ZStack {
                    ScreenshotEditorCanvasView(
                        viewModel: viewModel,
                        containerSize: geo.size,
                        zoomScale: zoomScale,
                        backingScale: backingScaleFactor,
                        panOffset: panOffset
                    )

                    ScreenshotEditorViewportEventMonitor(
                        isEnabled: !isTextInputActive && !isPreviewing && !isSaving,
                        isReviewingSensitiveText: viewModel.isReviewingSensitiveText,
                        onZoom: { multiplier, focalPoint in
                            setZoom(zoomScale * multiplier, focalPoint: focalPoint)
                        },
                        onPan: panCanvas,
                        onReturn: applyCropFromKeyboard,
                        onDelete: viewModel.deleteSelectedAnnotation,
                        onCalloutShortcut: viewModel.chooseRectangleCallout,
                        onRightClick: { !isPreviewing && !isSaving && viewModel.clearAnnotationSelection() },
                        onEscape: handleEscape,
                        onBackingScaleChange: updateBackingScaleFactor
                    )
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .allowsHitTesting(false)

                    ScreenshotEditorScrollBars(
                        contentSize: zoomContentSize(in: geo.size),
                        viewportSize: geo.size,
                        panOffset: panOffset,
                        onSetHorizontalPan: { panOffset.width = $0 },
                        onSetVerticalPan: { panOffset.height = $0 }
                    )
                }
                .onAppear {
                    updateViewportSize(geo.size)
                }
                .onChange(of: geo.size) { _, newSize in
                    updateViewportSize(newSize)
                }
            }
            .background(Color(nsColor: .windowBackgroundColor).opacity(0.5))
            .clipped()

            Divider()

            exportControls
                .padding(14)
                .background(.regularMaterial)
        }
        // The sidebar can be collapsed, so the text draft is kept in step from here.
        .onChange(of: viewModel.selectedTextAnnotation?.id) { syncSelectedTextDraft() }
        .onChange(of: viewModel.selectedTextAnnotation?.text) { syncSelectedTextDraft() }
    }

    private func syncSelectedTextDraft() {
        selectedTextDraft = viewModel.selectedTextAnnotation?.text ?? ""
    }

    private var canReplace: Bool {
        !isSaving && !lifecycle.isFinishing && !viewModel.isReplacingImage && viewModel.canApplyLook && !isTextInputActive
    }

    private var canDeleteSource: Bool {
        !deleteSourceAfterSave && !lifecycle.isVideoFrame
            && !viewModel.replacementSaves.protectsInputs && !viewModel.isReplacingImage
    }

    private var commandActions: ScreenshotEditorCommandActions {
        ScreenshotEditorCommandActions(
            close: requestClose,
            deleteSource: canDeleteSource ? { showDeleteConfirmation = true } : nil,
            save: saveCurrentImage,
            saveAs: beginSaveAs,
            chooseReplacement: chooseReplacement,
            captureReplacement: captureReplacement,
            isBusy: isPreviewing || isSaving || lifecycle.isFinishing,
            canReplace: canReplace,
            canSave: !isSaving && viewModel.canPublishImage,
            revealInFinder: openSaveFolder,
            undo: viewModel.undo,
            redo: viewModel.redo,
            deleteSelectedAnnotation: { viewModel.deleteSelectedAnnotation() },
            clearAnnotations: { showClearAnnotationsConfirmation = true },
            applyCrop: applyCrop,
            findSensitiveText: findSensitivePatterns,
            findNameOrPhrase: showPhraseSearch,
            showsToolOptions: $showsInspector,
            zoomIn: zoomIn,
            zoomOut: zoomOut,
            fitZoom: fitZoom,
            nativeSizeZoom: nativeSizeZoom,
            canUndo: viewModel.canUndo,
            canRedo: viewModel.canRedo,
            canDeleteSelectedAnnotation: viewModel.canDeleteSelectedAnnotation,
            hasAnnotations: viewModel.hasAnnotations,
            canApplyCrop: viewModel.canApplyCrop,
            canFindSensitiveText: viewModel.canFindSensitiveText && !isSaving,
            isEditingText: isTextInputActive,
            canZoomIn: !isTextInputActive && zoomScale < ScreenshotEditorZoomMath.maximumScale,
            canZoomOut: !isTextInputActive && zoomScale > ScreenshotEditorZoomMath.minimumScale
        )
    }

    /// The applied crop, or `nil` while Crop mode shows the whole source around it.
    private var shownCropFrame: CGRect? {
        viewModel.selectedTool == .crop ? nil : viewModel.appliedCropPixelRect
    }

    private var editorContent: some View {
        HStack(spacing: 0) {
            toolRail
            Divider()
            if showsInspector {
                inspector
                Divider()
            }
            canvasPane
        }
        .onChange(of: viewModel.selectedTool) { _, _ in showsInspector = true }
        .disabled(lifecycle.isFinishing)
        .onAppear {
            lifecycle.attach(viewModel)
            if lifecycle.isVideoFrame && viewModel.originalImage == nil {
                lifecycle.frameLoadFailed = true
                onDone(nil)
            }
        }
        .onChange(of: lifecycle.closeRequest) { _, request in
            guard let request else { return }
            if let reason = lifecycle.blockReason(for: request.mode) {
                lifecycle.resolve(.blocked(reason))
            } else {
                close(trigger: .closeAll)
            }
        }
        .onChange(of: showExitConfirmation) { _, isPresented in
            if !isPresented && !lifecycle.isFinishing {
                lifecycle.resolve(.cancelled)
            }
        }
        .focusedSceneValue(\.screenshotEditorCommandActions, commandActions)
        .confirmationDialog(closePrompt.title, isPresented: $showExitConfirmation, titleVisibility: .visible) {
            if closePrompt.isDestructive {
                Button(closePrompt.confirmTitle) {
                    onDone(lastSavedURL)
                }
            } else {
                Button(closePrompt.confirmTitle) {
                    onDone(lastSavedURL)
                }
                .keyboardShortcut(.defaultAction)
            }
            Button("Cancel", role: .cancel) {
                lifecycle.resolve(.cancelled)
            }
                .keyboardShortcut(closePrompt.isDestructive ? .defaultAction : .cancelAction)
        } message: {
            Text(closePrompt.message)
        }
        .confirmationDialog("Delete \(imageURL.lastPathComponent)?", isPresented: $showDeleteConfirmation, titleVisibility: .visible) {
            Button("Delete Screenshot") {
                deleteSource()
            }
            Button("Cancel", role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: {
            if let lastSavedURL,
               lastSavedURL.standardizedFileURL != imageURL.standardizedFileURL {
                Text("This permanently deletes the original screenshot\(viewModel.hasUnsavedChanges ? " and discards your unsaved edits" : ""). Your saved copy, \(lastSavedURL.lastPathComponent), will remain. This cannot be undone.")
            } else if viewModel.hasUnsavedChanges {
                Text("This permanently deletes the original screenshot and discards your unsaved edits. This cannot be undone.")
            } else {
                Text("This permanently deletes the original screenshot. This cannot be undone.")
            }
        }
        .confirmationDialog("Clear all annotations?", isPresented: $showClearAnnotationsConfirmation, titleVisibility: .visible) {
            Button("Clear Annotations") {
                viewModel.clearAnnotations()
            }
            Button("Cancel", role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: {
            Text("This removes all annotations from the screenshot.")
        }
        .toolbar {
            ToolbarItem(placement: .navigation) {
                Button {
                    showsInspector.toggle()
                } label: {
                    Label(showsInspector ? "Hide tool options" : "Show tool options", systemImage: "sidebar.left")
                        .labelStyle(.iconOnly)
                }
                .keyboardShortcut("s", modifiers: [.control, .command])
                .help(showsInspector ? "Hide tool options" : "Show tool options")
            }
            ToolbarItem(placement: .primaryAction) {
                ScreenshotLookPicker(editor: viewModel, isPresented: $isLookPickerPresented)
                    .disabled(viewModel.isEditingText || isAnnotationTextFocused || isEmojiTextEntryFocused)
            }
            ToolbarItemGroup(placement: .primaryAction) {
                Button {
                    viewModel.undo()
                } label: {
                    Label("Undo", systemImage: "arrow.uturn.backward")
                }
                .disabled(!viewModel.canUndo || isPhraseFocused)
                .keyboardShortcut("z", modifiers: .command)
                .help("Undo the last edit.")

                Button {
                    viewModel.redo()
                } label: {
                    Label("Redo", systemImage: "arrow.uturn.forward")
                }
                .disabled(!viewModel.canRedo || isPhraseFocused)
                .keyboardShortcut("Z", modifiers: [.command, .shift])
                .help("Redo the last undone edit.")

                Button {
                    showClearAnnotationsConfirmation = true
                } label: {
                    Label("Clear Annotations", systemImage: "eraser")
                }
                .disabled(!viewModel.hasAnnotations)
                .help("Clear all annotations.")

                Button {
                    viewModel.copyToClipboard()
                } label: {
                    ScreenshotEditorCopyLabel(feedback: viewModel.copyFeedback)
                }
                .disabled(!viewModel.canPublishImage)
                .help("Copy the edited image to the clipboard (⌘C).")

                Menu {
                    Button("Save", systemImage: "internaldrive", action: saveCurrentImage)
                        .keyboardShortcut("s", modifiers: .command)
                    Button("Save As…", systemImage: "square.and.arrow.down.on.square", action: beginSaveAs)
                        .keyboardShortcut("s", modifiers: [.command, .shift])
                } label: {
                    Label("Save", systemImage: "internaldrive")
                        .labelStyle(.titleAndIcon)
                }
                .disabled(!viewModel.canPublishImage)
                .help("Save the edited image or choose a new file.")
                .menuIndicator(.visible)
                .popover(item: $activePopover) { item in
                    switch item {
                    case .saveOptions:
                        saveOptionsPopover
                    }
                }

                Menu {
                    Button("Open Folder", systemImage: "folder", action: openSaveFolder)
                    Button("Pin to Screen", systemImage: "pin") {
                        guard let pixels = viewModel.renderFinalImage()?.cgImage else {
                            SaveService.shared.showError("Could not render the edited screenshot to pin it.")
                            return
                        }
                        ScreenshotPins.shared.pin(image: pixels)
                    }
                    .disabled(!viewModel.canPublishImage)
                    Menu("Replace Image", systemImage: "photo.on.rectangle") {
                        Button("Choose File…", action: chooseReplacement)
                        Button("Capture Replacement…", action: captureReplacement)
                    }
                    .disabled(!canReplace)
                    if canDeleteSource {
                        Divider()
                        Button(role: .destructive) {
                            showDeleteConfirmation = true
                        } label: {
                            Label("Delete Screenshot…", systemImage: "trash")
                        }
                        .accessibilityLabel("Delete original screenshot")
                        .accessibilityHint("Permanently deletes the original screenshot after confirmation.")
                    }
                } label: {
                    Label("More", systemImage: "ellipsis")
                        .labelStyle(.iconOnly)
                }
                .help("More screenshot actions")
                .accessibilityLabel("More")
                .menuIndicator(.hidden)
            }
        }
    }

    var body: some View {
        editorContent
            .onChange(of: viewModel.canvasPadding) { _, _ in updateZoomForLayoutChange() }
            .onChange(of: viewModel.annotationOverflow) { _, _ in updateZoomForLayoutChange() }
            .onChange(of: viewModel.expandsCanvasForAnnotations) { _, _ in updateZoomForLayoutChange() }
            // Crop mode shows the whole source, so switching in or out changes the zoom frame.
            .onChange(of: shownCropFrame) { _, _ in updateZoomAfterImageChange() }
            .onChange(of: viewModel.selectedSensitiveTextID) { _, _ in revealSensitiveTextSuggestion() }
            .onChange(of: viewModel.exportFramePreset) { _, _ in updateZoomForLayoutChange() }
            .onChange(of: viewModel.horizontalExportAlignment) { _, _ in updateZoomForLayoutChange() }
            .onChange(of: viewModel.verticalExportAlignment) { _, _ in updateZoomForLayoutChange() }
            .disabled(isSaving || isPreviewing)
            .allowsHitTesting(!isPreviewing)
            .sheet(isPresented: $isReviewingPrivacy) { ScreenshotPrivacyPreview(editor: viewModel) }
            .sheet(item: $replacement, onDismiss: { viewModel.isReplacingImage = false }) { source in
                ScreenshotReplacementPreview(source: source, editor: viewModel)
            }
            .onChange(of: viewModel.replacementID) { _, _ in fitZoom() }
            .onDisappear { if !viewModel.isReplacingImage { viewModel.invalidateSensitiveText() } }
            .overlay {
                if isSaving { ScreenshotEditorProgressOverlayView(title: "Saving…") }
            }
    }

    private var replacementReview: some View {
        // Keep the canvas in place when a mask drag invalidates the review.
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                if viewModel.requiresPrivacyReview {
                    Label("Review required", systemImage: "exclamationmark.shield")
                } else {
                    Label("Image reviewed", systemImage: "checkmark.shield")
                }
                Spacer()
                OutsideMarksMenu(editor: viewModel, inPreview: false)
            }
            .font(.headline)
            .frame(minHeight: 22)
            Text("Sensitive fields may have moved. Check the whole image and verify every mask before copying or saving.")
                .font(.callout)
                .fixedSize(horizontal: false, vertical: true)
            HStack {
                Button("Find sensitive text", action: commandActions.findSensitiveText)
                    .disabled(!viewModel.canFindSensitiveText || !viewModel.canApplyLook)
                Button("Review privacy…") { isReviewingPrivacy = true }
                    .disabled(!viewModel.requiresPrivacyReview || !viewModel.canApplyLook)
                    .accessibilityHint("Shows the flattened image for review before copying or saving.")
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .background(.regularMaterial)
        .onChange(of: viewModel.requiresPrivacyReview, initial: true) { _, required in
            if required {
                AccessibilityAnnouncementService.shared.announce("Review the replacement before copying or saving.", priority: .high)
            }
        }
    }

    private func chooseReplacement() {
        guard canReplace else { return }
        let panel = NSOpenPanel()
        panel.title = "Choose replacement image"
        panel.allowedContentTypes = [.png, .jpeg, .webP]
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        viewModel.isReplacingImage = true
        guard panel.runModal() == .OK, let url = panel.url else {
            viewModel.isReplacingImage = false
            return
        }
        Task {
            do {
                let frame = try await Task.detached(priority: .userInitiated) { try ScreenshotReplacement.decode(url) }.value
                guard lifecycle.window != nil, !lifecycle.isFinishing else { return }
                replacement = try ScreenshotReplacement(image: frame.image, scale: frame.scale, fileURL: url)
            } catch {
                viewModel.isReplacingImage = false
                SaveService.shared.showError("Could not open replacement: \(error.localizedDescription)")
            }
        }
    }

    private func captureReplacement() {
        guard canReplace, let window = lifecycle.window as? NSWindow else { return }
        viewModel.isReplacingImage = true
        window.orderOut(nil)
        Task {
            let result: Result<ScreenshotReplacement?, Error>
            do { result = .success(try await captureManager.captureReplacement()) }
            catch { result = .failure(error) }
            guard lifecycle.window === window, !lifecycle.isFinishing else { return }
            WindowPresenter.shared.present(window)
            switch result {
            case .success(let image):
                replacement = image
                viewModel.isReplacingImage = image != nil
            case .failure(let error):
                viewModel.isReplacingImage = false
                SaveService.shared.showError("Could not capture replacement: \(error.localizedDescription)")
            }
        }
    }

    private var inspector: some View {
        VStack(spacing: 0) {
            HStack {
                Text(viewModel.inspectorTool.label)
                    .font(.headline)
                    .accessibilityAddTraits(.isHeader)
                Spacer()
                if viewModel.showsAnyStyleControls {
                    Text(viewModel.editableSelectionIndex == nil ? "Tool defaults" : "Selection style")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
            }
            .padding(.horizontal, 12)
            .frame(height: 44)
            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    if viewModel.selectedTool == .blur {
                        sensitiveTextControls
                        Divider()
                    }
                    if viewModel.selectedTool == .crop {
                        cropControls
                    } else if viewModel.selectedTool == .background || viewModel.showsAnyStyleControls {
                        propertyInspector
                    } else {
                        Text("Select a mark on the image to edit its style or drag it to move it.")
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)
                .padding(.horizontal, 12)
                .padding(.vertical, 16)
            }
            .id(viewModel.selectedTool.toolbarTool)
        }
        .frame(width: 235)
        .background(Color(nsColor: .controlBackgroundColor))
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Tool options")
    }

    private func findSensitivePatterns() {
        showsInspector = true
        viewModel.selectedTool = .blur
        viewModel.cancelSensitiveText()
        viewModel.findSensitiveText()
    }

    private func showPhraseSearch() {
        showsInspector = true
        viewModel.selectedTool = .blur
        if viewModel.redactionPhrase == nil { viewModel.setRedactionPhrase("") }
        isPhraseFocused = true
    }

    private func submitPhraseSearch() {
        guard viewModel.canSubmitRedactionPhrase else { return }
        isPhraseFocused = false
        viewModel.findSensitiveText()
    }

    private var phraseSearchField: some View {
        VStack(alignment: .leading, spacing: 6) {
            TextField("Name or phrase", text: Binding(
                get: { viewModel.redactionPhrase ?? "" },
                set: { if viewModel.redactionPhrase != nil { viewModel.setRedactionPhrase($0) } }
            ))
            .textFieldStyle(.roundedBorder)
            .autocorrectionDisabled()
            .privacySensitive()
            .focused($isPhraseFocused)
            .onAppear { isPhraseFocused = true }
            .onSubmit(submitPhraseSearch)
            Button("Find", action: submitPhraseSearch)
                .disabled(!viewModel.canSubmitRedactionPhrase)
            Text("Matches whole words on one line, ignoring case and extra spaces. Lenses are hidden during review.")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var sensitiveTextControls: some View {
        VStack(alignment: .leading, spacing: 8) {
            Button("Find sensitive text", action: findSensitivePatterns)
                .disabled(!viewModel.canFindSensitiveText)
                .accessibilityHint("Uses on-device OCR to suggest email addresses, phone numbers, IP addresses, payment cards, and API keys or tokens. Does not change the image.")
            if viewModel.redactionPhrase == nil {
                Button("Find name or phrase", action: showPhraseSearch)
                    .disabled(!viewModel.canFindSensitiveText)
            } else {
                phraseSearchField
            }
            Text("On-device OCR can miss text, including wrapped phrases. Review the entire image before sharing.")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            if viewModel.isFindingSensitiveText {
                ProgressView().controlSize(.small)
            }
            if viewModel.isReviewingSensitiveText {
                Button("Cancel", action: viewModel.cancelSensitiveText)
                    .accessibilityHint("Clears the search and suggestions without applying redactions.")
            }
            if let status = viewModel.sensitiveTextStatus {
                Text(status)
                    .font(.caption)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityLabel("Sensitive text status: \(status)")
            }
            if !viewModel.sensitiveTextSuggestions.isEmpty {
                Button("Approve all remaining", action: viewModel.approveAllSensitiveText)
                    .disabled(viewModel.approvedSensitiveTextCount == viewModel.sensitiveTextSuggestions.count
                              || !viewModel.canFindSensitiveText)
                    .accessibilityHint("Approves every suggestion you have not dismissed. Nothing changes until you apply.")
            }
            ForEach(Array(viewModel.sensitiveTextSuggestions.enumerated()), id: \.element.id) { index, suggestion in
                VStack(alignment: .leading, spacing: 4) {
                    Button {
                        viewModel.selectedSensitiveTextID = suggestion.id
                        revealSensitiveTextSuggestion()
                    } label: {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("\(index + 1). \(suggestion.kind.rawValue)")
                            Text(suggestion.text)
                                .privacySensitive()
                                .font(.caption)
                                .lineLimit(3)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .accessibilityLabel("Review suggestion \(index + 1), \(suggestion.kind.rawValue): \(suggestion.text), \(suggestionLocation(suggestion))")
                    .accessibilityValue(suggestion.isApproved ? "Approved" : "Not approved")
                    .accessibilityHint("Reveals the numbered highlight on the screenshot.")
                    Text(suggestionLocation(suggestion))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    HStack {
                        Button(suggestion.isApproved ? "Unapprove" : "Approve") {
                            viewModel.approveSensitiveText(suggestion.id)
                        }
                        .accessibilityLabel("\(suggestion.isApproved ? "Unapprove" : "Approve") suggestion \(index + 1): \(suggestion.text)")
                        Button("Dismiss") { viewModel.dismissSensitiveText(suggestion.id) }
                            .accessibilityLabel("Dismiss suggestion \(index + 1): \(suggestion.text)")
                    }
                }
                .padding(4)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(viewModel.selectedSensitiveTextID == suggestion.id ? Color.accentColor.opacity(0.12) : .clear)
            }
            if !viewModel.sensitiveTextSuggestions.isEmpty {
                Button("Apply redactions (\(viewModel.approvedSensitiveTextCount))", action: viewModel.applyApprovedSensitiveText)
                    .disabled(viewModel.approvedSensitiveTextCount == 0 || !viewModel.canFindSensitiveText)
                    .help("Apply only the approved redactions")
                    .accessibilityLabel("Apply approved redactions")
                    .accessibilityValue("\(viewModel.approvedSensitiveTextCount) approved")
                    .accessibilityHint("Adds opaque black redactions to approved regions in one undoable step. Unapproved suggestions are cleared.")
            }
        }
        .buttonStyle(.bordered)
    }

    private func suggestionLocation(_ suggestion: SensitiveTextSuggestion) -> String {
        let rect = viewModel.displayedRect(for: suggestion)
        return "\(Int(100 * rect.minX))% from left, \(Int(100 * rect.minY))% from top"
    }

    private func revealSensitiveTextSuggestion() {
        guard let suggestion = viewModel.sensitiveTextSuggestions.first(where: { $0.id == viewModel.selectedSensitiveTextID }),
              viewportSize.width > 0, viewportSize.height > 0 else { return }
        let layout = viewModel.displayLayout(in: viewportSize, zoomScale: zoomScale, backingScale: backingScaleFactor)
        let rect = viewModel.displayedRect(for: suggestion)
        panOffset = ScreenshotEditorZoomMath.clampedPan(
            CGSize(width: layout.frameSize.width / 2 - layout.imageRect.minX - rect.midX * layout.imageRect.width,
                   height: layout.frameSize.height / 2 - layout.imageRect.minY - rect.midY * layout.imageRect.height),
            contentSize: layout.frameSize,
            viewportSize: viewportSize
        )
    }

    private var toolRail: some View {
        GeometryReader { geometry in
            ScrollView(.vertical) {
                VStack(spacing: 2) {
                    ForEach(EditTool.toolbarTools, id: \.self) { tool in
                        if tool == .shape || tool == .blur {
                            Divider().frame(width: 24).padding(.vertical, 4)
                        }
                        toolButton(tool, size: geometry.size.height < 600 ? 34 : 40)
                    }
                }
                .frame(maxWidth: .infinity)
                .padding(.vertical, 10)
            }
            .scrollBounceBehavior(.basedOnSize)
        }
        .frame(width: 58)
        .background(.regularMaterial)
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Screenshot tools")
    }

    private func toolButton(_ tool: EditTool, size: CGFloat) -> some View {
        let isSelected = viewModel.selectedTool.toolbarTool == tool
        let isShape = tool == .shape
        let label = isShape ? "Shape: \(viewModel.toolbarShapeKind.label)" : "\(tool.label) tool"
        let value = isSelected ? "Selected" : "Not selected"
        let tile = Button {
            if isSelected && !showsInspector {
                showsInspector = true
                return
            }
            showsInspector = true
            if isShape {
                // The toolbar picks what to draw next; only the inspector changes a selected shape.
                if isSelected { viewModel.clearAnnotationSelection() } else { viewModel.selectShapeTool() }
                isShapePickerPresented = true
            } else {
                viewModel.selectedTool = tool
            }
        } label: {
            ScreenshotRailSymbol(tool: tool, shape: viewModel.toolbarShapeKind, isSelected: isSelected, size: size)
        }
        .buttonStyle(.plain)
        .help(isShape ? "Draw a shape. Click to choose rectangle, ellipse, star, and more." : tool.label)
        .accessibilityLabel(label)
        .accessibilityValue(value)
        .accessibilityAddTraits(isSelected ? .isSelected : [])
        .accessibilityHint(isShape && (showsInspector || !isSelected) ? "Choose a shape" : "Show tool options")
        return tile.popover(isPresented: shapePickerBinding(for: tool), arrowEdge: .trailing) {
            shapePicker
        }
    }

    private func shapePickerBinding(for tool: EditTool) -> Binding<Bool> {
        guard tool == .shape else { return Binding<Bool>.constant(false) }
        return $isShapePickerPresented
    }

    /// The nine shapes the Shape tool draws, with the current one highlighted.
    private var shapePicker: some View {
        LazyVGrid(columns: Array(repeating: GridItem(.fixed(72), spacing: 4), count: 3), spacing: 4) {
            ForEach(ShapeKind.allCases) { kind in
                shapePickerButton(kind)
            }
        }
        .padding(10)
    }

    private func shapePickerButton(_ kind: ShapeKind) -> some View {
        let isCurrent = viewModel.toolbarShapeKind == kind
        return Button {
            viewModel.selectShapeTool(kind)
            isShapePickerPresented = false
        } label: {
            VStack(spacing: 3) {
                Image(systemName: kind.symbolName)
                    .font(.system(size: 16))
                    .frame(height: 20)
                Text(kind.label)
                    .font(.system(size: 10))
                    .lineLimit(1)
                    .minimumScaleFactor(0.75)
            }
            .frame(maxWidth: .infinity, minHeight: 46)
            .background(isCurrent ? Color.accentColor.opacity(0.2) : Color.clear)
            .clipShape(RoundedRectangle(cornerRadius: 6))
            .contentShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .help(kind.label)
        .accessibilityLabel("Shape: \(kind.label)")
        .accessibilityValue(isCurrent ? "Selected" : "Not selected")
    }

    private var cropControls: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(viewModel.hasCropSelection
                ? "Drag a handle to resize the selection, or drag inside it to move it. Arrow keys move it, and Option-arrow keys resize it."
                : "Drag an edge or corner to trim the image. To draw a selection, start inside the image or in the margin. With the crop area focused, use Option–Left or Option–Up to trim.")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            LabeledContent("Selection") {
                Text(cropSelectionText)
                    .monospacedDigit()
            }
            .accessibilityElement(children: .combine)

            Button(action: applyCrop) {
                Label("Apply Crop", systemImage: "crop")
            }
            .buttonStyle(.borderedProminent)
            .disabled(!viewModel.canApplyCrop)
            .help("Show only the selection (Return). Annotations stay editable.")
            .accessibilityHint("Shows only the selected area. Annotations stay editable, and Undo restores the previous crop.")

            Text("Copy and Save use the last applied crop.")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            HStack(spacing: 8) {
                Button("Select All") {
                    viewModel.selectEntireImageForCrop()
                }
                .buttonStyle(.bordered)
                .help("Select the whole image, then adjust the selection with the arrow keys. Apply to remove the crop.")
                .accessibilityLabel("Select entire image for cropping")

                Button("Reset") {
                    viewModel.clearCropSelection()
                }
                .buttonStyle(.bordered)
                .disabled(!viewModel.hasCropDraftChanges)
                .help("Return the selection to the applied crop without changing it (Esc).")
                .accessibilityLabel("Reset crop selection")
            }
        }
    }

    private var cropSelectionText: String {
        guard let size = viewModel.cropSelectionPixelSize else { return "No selection" }
        return "\(Int(size.width)) × \(Int(size.height)) px"
    }
}

extension ScreenshotPropertyInspector {
    private func pointerBinding<Value>(_ keyPath: WritableKeyPath<PointerAppearance, Value>) -> Binding<Value> {
        Binding(
            get: { viewModel.pointerForInspector()[keyPath: keyPath] },
            set: { value in
                var pointer = viewModel.pointerForInspector()
                pointer[keyPath: keyPath] = value
                viewModel.updatePointer(pointer)
            }
        )
    }

    private func pointerColorOpacityBinding(_ keyPath: WritableKeyPath<PointerAppearance, Color>) -> Binding<CGFloat> {
        let color = pointerBinding(keyPath)
        return Binding(
            get: { AnnotationColorOpacity.percent(for: color.wrappedValue) },
            set: { color.wrappedValue = AnnotationColorOpacity.applying($0, to: color.wrappedValue) }
        )
    }

    private func pointerSlider(
        _ label: String,
        value: Binding<CGFloat>,
        range: ClosedRange<CGFloat>,
        suffix: String
    ) -> some View {
        annotationSlider(
            label,
            value: value,
            range: range,
            displayValue: "\(Int(value.wrappedValue.rounded()))\(suffix)",
            onEditingChanged: viewModel.setAdjustingPointer
        )
    }

    private func annotationSlider(
        _ title: String,
        value: Binding<CGFloat>,
        range: ClosedRange<CGFloat>,
        step: CGFloat? = nil,
        displayValue: String,
        onEditingChanged: @escaping (Bool) -> Void
    ) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text(title)
                    .accessibilityHidden(true)
                Spacer()
                Text(displayValue)
                    .font(.caption.monospacedDigit())
                    .accessibilityHidden(true)
            }
            Group {
                if let step {
                    EditorStepSlider(value: value, range: range, step: step, onEditingChanged: onEditingChanged)
                } else {
                    Slider(value: value, in: range, onEditingChanged: onEditingChanged)
                }
            }
            .accessibilityLabel(title)
            .accessibilityValue(displayValue)
        }
    }

    private var lensControls: some View {
        VStack(alignment: .leading, spacing: 10) {
            annotationSlider("Zoom", value: Binding(
                get: { viewModel.lensForInspector.zoom },
                set: { value in
                    var lens = viewModel.lensForInspector
                    lens.zoom = (value * 10).rounded() / 10
                    viewModel.updateLens(lens)
                }), range: MagnifyLens.zoomRange, step: 0.1,
                displayValue: String(format: "%.1f×", viewModel.lensForInspector.zoom),
                onEditingChanged: viewModel.setAdjustingLens)
                .accessibilityHint("Magnification inside the lens, not the editor view.")
            annotationSlider("Size", value: Binding(
                get: { viewModel.lensSizePercent },
                set: { viewModel.updateLens(viewModel.lensForInspector, sizePercent: $0) }),
                range: MagnifyLens.sizeRange, step: 1, displayValue: "\(Int(viewModel.lensSizePercent.rounded()))%",
                onEditingChanged: viewModel.setAdjustingLens)
                .accessibilityHint("Lens diameter as a percentage of the shorter image side.")
            Text("Diameter as a percentage of the shorter image side.")
                .font(.caption).foregroundStyle(.secondary)
            Toggle("Glass optics", isOn: Binding(
                get: { viewModel.lensForInspector.glassOptics },
                set: { enabled in
                    var lens = viewModel.lensForInspector
                    lens.glassOptics = enabled
                    viewModel.updateLens(lens)
                }))
                .toggleStyle(.switch)
            Text("Bend light and add a subtle color fringe at the rim. Turn off for a plain lens.")
                .font(.caption).foregroundStyle(.secondary)
            if viewModel.selectedLensPreviewFailed {
                Text("Could not preview the lens. Try a smaller size.").font(.caption).foregroundStyle(.red)
            }
        }
    }

    private var startCapTitle: String {
        viewModel.inspectorShapeKind != nil ? "Ends" : "Start"
    }

    private var startCapAccessibilityLabel: String {
        viewModel.inspectorShapeKind != nil ? "Line ends" : "Line start"
    }

    private func shapeControls(for kind: ShapeKind) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Shape")
                    .accessibilityHidden(true)
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 4), count: 5), spacing: 4) {
                    ForEach(ShapeKind.allCases) { option in
                        Button {
                            viewModel.chooseShapeKind(option)
                        } label: {
                            Image(systemName: option.symbolName)
                                .font(.system(size: 14))
                                .frame(maxWidth: .infinity, minHeight: 28)
                                .background(option == kind ? Color.accentColor.opacity(0.2) : Color.clear)
                                .clipShape(RoundedRectangle(cornerRadius: 5))
                                .contentShape(RoundedRectangle(cornerRadius: 5))
                        }
                        .buttonStyle(.plain)
                        .help(option.label)
                        .accessibilityLabel("Shape: \(option.label)")
                        .accessibilityValue(option == kind ? "Selected" : "Not selected")
                    }
                }
            }
            .accessibilityElement(children: .contain)
            .accessibilityLabel("Shape")

            if kind == .rectangle {
                annotationSlider(
                    "Corner radius",
                    value: Binding(
                        get: { viewModel.inspectorShapeParameters.cornerRadius },
                        set: { value in viewModel.updateShapeParameters { $0.cornerRadius = value.rounded() } }
                    ),
                    range: ShapeGeometry.cornerRadiusRange,
                    step: 1,
                    displayValue: "\(Int(viewModel.inspectorShapeParameters.cornerRadius)) px",
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
            }
            if kind == .star {
                annotationSlider(
                    "Points",
                    value: Binding(
                        get: { CGFloat(viewModel.inspectorShapeParameters.starPoints) },
                        set: { value in viewModel.updateShapeParameters { $0.starPoints = ShapeGeometry.clampedStarPoints(Double(value)) } }
                    ),
                    range: CGFloat(ShapeGeometry.starPointsRange.lowerBound)...CGFloat(ShapeGeometry.starPointsRange.upperBound),
                    step: 1,
                    displayValue: "\(viewModel.inspectorShapeParameters.starPoints)",
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
                annotationSlider(
                    "Pointiness",
                    value: starPointinessBinding,
                    range: 0...1,
                    step: 0.01,
                    displayValue: "\(Int((starPointinessBinding.wrappedValue * 100).rounded()))%",
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
            }
            if kind == .polygon {
                annotationSlider(
                    "Sides",
                    value: Binding(
                        get: { CGFloat(viewModel.inspectorShapeParameters.polygonSides) },
                        set: { value in viewModel.updateShapeParameters { $0.polygonSides = ShapeGeometry.clampedPolygonSides(Double(value)) } }
                    ),
                    range: CGFloat(ShapeGeometry.polygonSidesRange.lowerBound)...CGFloat(ShapeGeometry.polygonSidesRange.upperBound),
                    step: 1,
                    displayValue: "\(viewModel.inspectorShapeParameters.polygonSides)",
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
            }
        }
    }

    /// A star's pointiness: 0% at the widest inner radius, 100% at the narrowest.
    private var starPointinessBinding: Binding<CGFloat> {
        let range = ShapeGeometry.starInnerRatioRange
        let span = range.upperBound - range.lowerBound
        return Binding(
            get: { (range.upperBound - viewModel.inspectorShapeParameters.starInnerRatio) / span },
            set: { value in
                viewModel.updateShapeParameters {
                    $0.starInnerRatio = ShapeGeometry.clampedStarInnerRatio(Double(range.upperBound - value * span))
                }
            }
        )
    }

    private var styleControls: some View {
        VStack(alignment: .leading, spacing: 10) {
            if inspectorTool == .magnify { lensControls }
            if inspectorTool == .pointer {
                segmentedPicker("Pointer style", selection: pointerBinding(\.style), options: PointerAnnotationStyle.allCases, label: \.label)
                let range = viewModel.pointerSizeRange
                if range.lowerBound < range.upperBound {
                    pointerSlider("Size", value: Binding(get: { viewModel.pointerSizeForInspector }, set: viewModel.setPointerSize),
                                  range: range, suffix: " px")
                } else {
                    LabeledContent("Size", value: "\(Int(range.lowerBound)) px")
                }
                SwatchColorPicker(label: "Fill", color: pointerBinding(\.fill), supportsOpacity: true, allowsTransparent: true)
                pointerSlider("Fill opacity", value: pointerColorOpacityBinding(\.fill), range: AnnotationColorOpacity.percentRange, suffix: "%")
                SwatchColorPicker(label: "Stroke", color: pointerBinding(\.stroke), supportsOpacity: true, allowsTransparent: true)
                pointerSlider("Stroke opacity", value: pointerColorOpacityBinding(\.stroke), range: AnnotationColorOpacity.percentRange, suffix: "%")
                pointerSlider("Stroke width", value: pointerBinding(\.strokeWidth), range: 0...20, suffix: "px")

                Toggle("Drop shadow", isOn: pointerBinding(\.shadow.enabled))
                if viewModel.isStyleDraft {
                    Text("Large pointers scale down to fit smaller images.").font(.caption).foregroundStyle(.secondary)
                }
                if !viewModel.isStyleDraft && viewModel.selectedTool == .pointer {
                    Button("Place pointer at center") { viewModel.placePointerAtCenter() }
                        .accessibilityHint("Adds a pointer at the center and selects it for adjustment.")
                }
            }
            if viewModel.showsArrowStyleControl {
                segmentedPicker("Arrow", selection: arrowPresetBinding, options: ArrowPreset.allCases, label: \.label)
            }

            if let shapeKind = viewModel.inspectorShapeKind {
                shapeControls(for: shapeKind)
            }

            // Stroked shapes show their color beside the stroke width below; text shows it with its font.
            if let primaryColorLabel, !viewModel.showsLineWidthControl, !viewModel.showsTextStyleControls {
                SwatchColorPicker(label: primaryColorLabel, color: primaryColorBinding, supportsOpacity: true)
            }

            if showsNumberTextColorPicker {
                SwatchColorPicker(label: "Text", color: numberTextColorBinding, supportsOpacity: true)
            }

            // Text: what it says, its shape, its look, its type, then the details.
            if viewModel.showsTextStyleControls {
                if !viewModel.isStyleDraft && viewModel.selectedTool.toolbarTool == .text {
                    if viewModel.selectedTextAnnotation == nil && !viewModel.isEditingText {
                        Button("Add text at center…", action: viewModel.beginTextAtCenter)
                    }
                    let indices = viewModel.annotations.indices.filter { viewModel.annotations[$0].tool.toolbarTool == .text }
                    if !indices.isEmpty && !viewModel.isEditingText {
                        Menu("Select text") {
                            ForEach(indices, id: \.self) { index in
                                Button("\(index + 1): \(viewModel.annotations[index].text)") { viewModel.selectedAnnotationIndex = index }
                            }
                        }
                    }
                }
                if let annotation = viewModel.selectedTextAnnotation {
                    TextEditor(text: $selectedTextDraft)
                        .focused(textFocus)
                        .frame(minHeight: 55, maxHeight: 100)
                        .border(Color.secondary.opacity(0.35))
                        .accessibilityLabel("Annotation text")
                    Button("Apply text") { viewModel.updateSelectedText(selectedTextDraft) }
                        .disabled(selectedTextDraft == annotation.text)
                }
                if let error = viewModel.calloutError {
                    Text(error).font(.caption).foregroundStyle(.red)
                        .accessibilityLabel("Text annotation error: \(error)")
                }
                VStack(alignment: .leading, spacing: 6) {
                    Text("Callout")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    Picker("Callout", selection: Binding(get: { viewModel.inspectorCalloutShape }, set: viewModel.setCalloutShape)) {
                        Image(systemName: "textformat").accessibilityLabel("None").help("No callout")
                            .tag(nil as CalloutShape?)
                        ForEach(CalloutShape.allCases, id: \.self) { shape in
                            Image(systemName: shape.symbolName).accessibilityLabel(shape.label).help(shape.label)
                                .tag(Optional(shape))
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .accessibilityHint("Changes the shape around the text without replacing it.")
                }
                VStack(alignment: .leading, spacing: 6) {
                    HStack {
                        Text("Style")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        Spacer()
                        if viewModel.textBoxStyleForInspector().preset == .custom {
                            Text("Custom")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                    }

                    HStack(spacing: 3) {
                        ForEach(inspectorTool == .callout ? [TextBoxPreset.solid, .outline, .dark, .light] : [.plain, .solid, .outline, .dark, .light]) { preset in
                            let resolved = viewModel.resolvedTextPreset(preset)
                            let selected = viewModel.textBoxStyleForInspector().preset == preset
                            Button {
                                viewModel.applyTextBoxPreset(preset)
                            } label: {
                                Text("Aa")
                                    .font(.system(size: 12, weight: .semibold))
                                    .foregroundStyle(resolved.textColor)
                                    .frame(width: 30, height: 22)
                                    .background {
                                        RoundedRectangle(cornerRadius: 5).fill(resolved.style.backgroundColor)
                                    }
                                    .overlay {
                                        // A thin neutral edge keeps white and clear chips visible in both appearances.
                                        RoundedRectangle(cornerRadius: 5).strokeBorder(
                                            resolved.style.borderWidth > 0 ? resolved.style.borderColor : Color.primary.opacity(0.18),
                                            lineWidth: resolved.style.borderWidth > 1 ? 2 : 1
                                        )
                                    }
                                    .padding(3)
                                    .overlay {
                                        RoundedRectangle(cornerRadius: 8)
                                            .strokeBorder(selected ? Color.accentColor : .clear, lineWidth: 2)
                                    }
                            }
                            .buttonStyle(.plain)
                            .help("\(preset.label) style")
                            .accessibilityLabel("\(preset.label) style")
                            .accessibilityValue(selected ? "Selected" : "Not selected")
                        }
                    }
                }

                HStack {
                    Text("Font").accessibilityHidden(true)
                    InspectorMenuPicker(label: "Font", selection: textFontFamilyBinding, value: textFontFamilyBinding.wrappedValue) {
                        ForEach(viewModel.availableTextFontFamilies, id: \.self) { family in
                            Text(family).tag(family)
                        }
                    }
                }

                annotationSlider(
                    "Size",
                    value: textFontSizeBinding,
                    range: ScreenshotEditorViewModel.textFontSizeRange,
                    displayValue: "\(Int(textFontSizeBinding.wrappedValue)) pt",
                    onEditingChanged: handleTextSliderEditing
                )

                HStack(spacing: 8) {
                    TextStyleToggleButton(title: "Bold", systemImage: "bold", isOn: textBoldBinding)
                    TextStyleToggleButton(title: "Italic", systemImage: "italic", isOn: textItalicBinding)
                    TextStyleToggleButton(title: "Underline", systemImage: "underline", isOn: textUnderlineBinding)
                }

                SwatchColorPicker(label: "Text color", color: primaryColorBinding, supportsOpacity: true)
                if viewModel.hasToolStyles && viewModel.editableSelectionIndex == nil {
                    textDefaultControls
                }

                DisclosureGroup("Fill and outline", isExpanded: $isTextBoxDetailsExpanded) {
                    VStack(alignment: .leading, spacing: 10) {
                        SwatchColorPicker(
                            label: "Fill",
                            color: textBoxBackgroundBinding,
                            supportsOpacity: true,
                            allowsTransparent: true
                        )
                        opacitySlider(
                            "Fill opacity",
                            value: textBoxBackgroundOpacityBinding,
                            onEditingChanged: handleTextSliderEditing
                        )
                        SwatchColorPicker(
                            label: "Outline",
                            color: textBoxBorderColorBinding,
                            supportsOpacity: true,
                            allowsTransparent: true
                        )
                        annotationSlider(
                            "Outline width",
                            value: textBoxBorderWidthBinding,
                            range: TextBoxStyle.borderWidthRange,
                            displayValue: "\(Int(textBoxBorderWidthBinding.wrappedValue)) px",
                            onEditingChanged: handleTextSliderEditing
                        )
                        annotationSlider(
                            "Padding",
                            value: textBoxPaddingBinding,
                            range: TextBoxStyle.paddingRange,
                            displayValue: "\(Int(textBoxPaddingBinding.wrappedValue)) px",
                            onEditingChanged: handleTextSliderEditing
                        )
                        if viewModel.inspectorCalloutShape == nil || viewModel.inspectorCalloutShape == .rectangle {
                            annotationSlider(
                                "Corner radius",
                                value: textBoxCornerRadiusBinding,
                                range: TextBoxStyle.cornerRadiusRange,
                                displayValue: "\(Int(textBoxCornerRadiusBinding.wrappedValue)) px",
                                onEditingChanged: handleTextSliderEditing
                            )
                        }
                        if inspectorTool == .callout {
                            annotationSlider(
                                "Pointer size",
                                value: Binding(get: { viewModel.calloutPointerWidthForInspector }, set: viewModel.updateCalloutPointerWidth),
                                range: viewModel.isStyleDraft ? 1...120 : 0...120,
                                displayValue: "\(Int(viewModel.calloutPointerWidthForInspector)) px",
                                onEditingChanged: handleTextSliderEditing
                            )
                            if viewModel.hasToolStyles && viewModel.editableSelectionIndex == nil {
                                Toggle("Automatic pointer size", isOn: Binding(
                                    get: { viewModel.usesAutomaticPointerWidth },
                                    set: { automatic in
                                        if automatic { viewModel.resetCalloutPointerWidth() }
                                        else { viewModel.updateCalloutPointerWidth(viewModel.calloutPointerWidthForInspector) }
                                    }
                                ))
                            }
                        }
                    }
                    .padding(.top, 6)
                }
                if viewModel.selectedCallout != nil {
                    calloutPositionControls
                }
            }

            if viewModel.showsLineWidthControl, let primaryColorLabel {
                SwatchColorPicker(label: primaryColorLabel, color: primaryColorBinding,
                                  gradient: viewModel.inspectorTool.usesGradient
                                    ? Binding(get: { viewModel.inspectorGradient }, set: viewModel.setStrokeGradient) : nil,
                                  onGradientEditing: viewModel.setAdjustingSelectedPaint)
                if viewModel.showsOutlineControls || viewModel.inspectorGradient != nil {
                    opacitySlider(
                        viewModel.showsOutlineControls ? "Fill opacity" : "Stroke opacity",
                        value: primaryFillOpacityBinding,
                        onEditingChanged: viewModel.setAdjustingSelectedPaint
                    )
                }
            }

            if viewModel.showsLineWidthControl {
                annotationSlider(
                    viewModel.showsOutlineControls ? "Size" : "Stroke",
                    value: lineWidthBinding,
                    range: AnnotationStrokeMath.widthRange,
                    displayValue: "\(Int(lineWidthBinding.wrappedValue)) px",
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
            }

            if viewModel.showsOutlineControls {
                SwatchColorPicker(label: "Stroke color", color: outlineColorBinding, supportsOpacity: true)

                annotationSlider(
                    "Stroke",
                    value: outlineWidthBinding,
                    range: 0...20,
                    displayValue: outlineWidthBinding.wrappedValue > 0 ? "\(Int(outlineWidthBinding.wrappedValue)) px" : "None",
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
            }

            if viewModel.showsStrokeAlignmentControl {
                segmentedPicker(
                    "Stroke position",
                    selection: strokeAlignmentBinding,
                    options: StrokeAlignment.allCases,
                    label: \.label
                )
            }

            if showsFillColorPicker {
                SwatchColorPicker(label: "Fill", color: fillColorBinding,
                                  gradient: Binding(get: { viewModel.inspectorFillGradient }, set: viewModel.setFillGradient),
                                  onGradientEditing: viewModel.setAdjustingSelectedPaint, allowsTransparent: true)
                opacitySlider(
                    "Fill opacity",
                    value: shapeFillOpacityBinding,
                    onEditingChanged: viewModel.setAdjustingSelectedPaint
                )
            }

            if inspectorTool == .number {
                opacitySlider(
                    "Badge opacity",
                    value: primaryFillOpacityBinding,
                    onEditingChanged: viewModel.setAdjustingSelectedPaint
                )
            }

            if viewModel.showsStartCapControl {
                segmentedPicker(
                    startCapTitle,
                    accessibilityLabel: startCapAccessibilityLabel,
                    selection: startCapBinding,
                    options: StrokeCap.allCases,
                    label: \.label
                )
            }

            if viewModel.showsEndCapControl {
                segmentedPicker(
                    "End",
                    accessibilityLabel: "Line end",
                    selection: endCapBinding,
                    options: StrokeCap.allCases,
                    label: \.label
                )
            }

            if viewModel.showsLineJoinControl {
                // A plain toggle row: a DisclosureGroup nested in this sidebar's outline list
                // never shows its content.
                Button {
                    isStrokeAdvancedExpanded.toggle()
                } label: {
                    HStack(spacing: 6) {
                        Image(systemName: "chevron.right")
                            .font(.caption.weight(.semibold))
                            .rotationEffect(.degrees(isStrokeAdvancedExpanded ? 90 : 0))
                        Text("Advanced")
                        Spacer()
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel("Advanced")
                .accessibilityValue(isStrokeAdvancedExpanded ? "Expanded" : "Collapsed")

                if isStrokeAdvancedExpanded {
                    VStack(alignment: .leading, spacing: 8) {
                        if viewModel.showsArrowStyleControl {
                            arrowSlider("Arc", \.bend, in: ArrowShapeOptions.bendRange)
                            arrowSlider("Start width", \.startWidthScale, in: ArrowShapeOptions.widthScaleRange)
                            arrowSlider("End width", \.endWidthScale, in: ArrowShapeOptions.widthScaleRange)
                            arrowSlider("Head size", \.headScale, in: ArrowShapeOptions.headScaleRange)
                        }
                        segmentedPicker("Corners", selection: lineJoinBinding, options: StrokeJoin.allCases, label: \.label)
                    }
                }
            }

            if viewModel.showsNumberSizeControl {
                Picker("Number size", selection: numberSizeBinding) {
                    Text("20%").tag(CGFloat(0.2))
                    Text("30%").tag(CGFloat(0.3))
                    Text("40%").tag(CGFloat(0.4))
                    Text("50%").tag(CGFloat(0.5))
                    Text("60%").tag(CGFloat(0.6))
                    Text("70%").tag(CGFloat(0.7))
                    Text("80%").tag(CGFloat(0.8))
                    Text("90%").tag(CGFloat(0.9))
                    Text("100%").tag(CGFloat(1.0))
                    Text("110%").tag(CGFloat(1.1))
                    Text("125%").tag(CGFloat(1.25))
                    Text("150%").tag(CGFloat(1.5))
                    Text("175%").tag(CGFloat(1.75))
                    Text("200%").tag(CGFloat(2.0))
                }
            }

            if viewModel.showsRedactionStrengthControl {
                VStack(alignment: .leading, spacing: 6) {
                    Picker("Redaction style", selection: Binding(get: { viewModel.redactMode }, set: viewModel.setRedactMode)) {
                        ForEach(ScreenshotEditorViewModel.RedactMode.allCases, id: \.self) { mode in
                            Text(mode.rawValue).tag(mode)
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    if viewModel.redactMode != .solid {
                        Picker("Strength", selection: redactionStrengthBinding) {
                            ForEach(RedactionStrength.allCases.filter { $0 != .solid }) { strength in
                                Text(strength.label).tag(strength)
                            }
                        }
                        .pickerStyle(.segmented)
                        .labelsHidden()
                        .controlSize(.small)
                    }
                    Text(viewModel.redactMode == .solid ? RedactionStrength.solid.guidance
                         : "Blur and pixelation can leave text readable. Use Solid for secrets.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }

            if viewModel.showsRotationControl, let rotationDegrees = viewModel.selectedAnnotationRotationDegrees() {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(spacing: 8) {
                        Text("Rotation")
                            .accessibilityHidden(true)
                        Spacer()
                        Text("\(Int(rotationDegrees.rounded()))°")
                            .font(.caption.monospacedDigit())
                            .accessibilityHidden(true)
                        Button {
                            viewModel.resetSelectedAnnotationRotation()
                        } label: {
                            Image(systemName: "arrow.counterclockwise")
                        }
                        .buttonStyle(.borderless)
                        .disabled(abs(rotationDegrees) < 0.5)
                        .help("Reset rotation")
                        .accessibilityLabel("Reset rotation")
                    }
                    Slider(value: rotationBinding, in: -180...180, onEditingChanged: { isEditing in
                        if isEditing {
                            viewModel.beginSelectedAnnotationRotationEdit()
                        }
                    })
                    .accessibilityLabel("Rotation")
                    .accessibilityValue("\(Int(rotationDegrees.rounded())) degrees")
                }
            }

            if viewModel.showsEmojiPicker {
                EmojiPickerView(
                    selectedEmoji: viewModel.selectedEmojiValue() ?? viewModel.selectedEmoji,
                    recentEmoji: viewModel.recentEmoji,
                    isTextEntryFocused: $isEmojiTextEntryFocused
                ) { emoji in
                    viewModel.chooseEmoji(emoji)
                }
            }
        }
        // A different arrow (or tool) shows its own preset again.
        .onChange(of: viewModel.selectedAnnotationIndex) { isChoosingCustomArrow = false }
        .onChange(of: viewModel.selectedTool) { isChoosingCustomArrow = false }
    }

    @ViewBuilder private var textDefaultControls: some View {
        Toggle("Automatic text color", isOn: Binding(
            get: { viewModel.usesAutomaticTextColor },
            set: { automatic in
                if automatic { viewModel.useAutomaticTextColor() }
                else { viewModel.updateTextColor(viewModel.defaultTextAppearance.textColor) }
            }
        ))
        .help("Follow the accent or contrast with the fill.")
        SwatchColorPicker(label: "Preset accent", color: Binding(get: { viewModel.selectedColor }, set: viewModel.setTextAccent),
                          supportsOpacity: true)
        Button("Reset box and color", action: viewModel.resetTextAppearance)
            .controlSize(.small)
    }

    private var calloutPositionControls: some View {
        DisclosureGroup("Position and size") {
            Text(viewModel.calloutPositionDescription)
                .font(.caption.monospacedDigit())
                .foregroundStyle(.secondary)
            HStack {
                calloutAdjustment("Move left", symbol: "arrow.left") { viewModel.adjustCallout(bodyX: -1) }
                calloutAdjustment("Move right", symbol: "arrow.right") { viewModel.adjustCallout(bodyX: 1) }
                calloutAdjustment("Move up", symbol: "arrow.up") { viewModel.adjustCallout(bodyY: -1) }
                calloutAdjustment("Move down", symbol: "arrow.down") { viewModel.adjustCallout(bodyY: 1) }
            }
            HStack {
                Button("Narrower") { viewModel.adjustCallout(width: -1) }
                Button("Wider") { viewModel.adjustCallout(width: 1) }
            }
            .accessibilityLabel("Callout body width")
            HStack {
                calloutAdjustment("Move pointer left", symbol: "arrow.left") { viewModel.adjustCallout(tipX: -1) }
                calloutAdjustment("Move pointer right", symbol: "arrow.right") { viewModel.adjustCallout(tipX: 1) }
                calloutAdjustment("Move pointer up", symbol: "arrow.up") { viewModel.adjustCallout(tipY: -1) }
                calloutAdjustment("Move pointer down", symbol: "arrow.down") { viewModel.adjustCallout(tipY: 1) }
            }
        }
    }

    private func calloutAdjustment(_ label: String, symbol: String, action: @escaping () -> Void) -> some View {
        Button(action: action) { Image(systemName: symbol) }
            .accessibilityLabel(label)
            .help(label)
    }

    private var rotationBinding: Binding<Double> {
        Binding(
            get: { viewModel.selectedAnnotationRotationDegrees() ?? 0 },
            set: { viewModel.updateSelectedAnnotationRotationDegrees($0.rounded(), recordsHistory: false) }
        )
    }
    private var backgroundControls: some View {
        VStack(alignment: .leading, spacing: 10) {
            Picker("Style", selection: Binding(
                get: { viewModel.backgroundStyleSelection },
                set: { viewModel.setBackgroundStyle($0) }
            )) {
                Text("None").tag(ExportBackgroundStyle.transparent)
                Text("Solid").tag(ExportBackgroundStyle.solid)
                Text("Gradient").tag(ExportBackgroundStyle.gradient)
                Text(viewModel.isStyleDraft ? "Keep backdrop" : "Image").tag(ExportBackgroundStyle.wallpaper)
            }
            .pickerStyle(.menu)
            .accessibilityLabel("Background style")

            if viewModel.isStyleDraft && viewModel.backgroundStyleSelection == .wallpaper {
                Text("Keep the current backdrop. The sample uses a neutral color.")
                    .font(.caption).foregroundStyle(.secondary)
            } else if viewModel.backgroundStyleSelection == .wallpaper {
                BackgroundGallery(
                    selectedFileName: viewModel.backgroundStyle == .wallpaper ? "\(viewModel.selectedBackgroundPresetID).jpg" : nil,
                    onSelect: { viewModel.applyGalleryBackground($0) },
                    onChooseCustomImage: { viewModel.chooseWallpaperBackground() }
                )
                if viewModel.wallpaperImage != nil {
                    HStack {
                        Button("Remove") {
                            viewModel.clearWallpaperBackground()
                        }
                        .buttonStyle(.link)
                    }
                }
            } else if viewModel.backgroundStyleSelection != .transparent {
                backgroundPresetSection(
                    viewModel.backgroundStyle == .solid ? "Solid" : "Gradient",
                    presets: viewModel.backgroundStyle == .solid ? solidBackgroundPresets : gradientBackgroundPresets
                )
                SwatchColorPicker(label: "Color", color: $viewModel.backgroundColor, supportsOpacity: true)
                if viewModel.backgroundStyle == .gradient {
                    SwatchColorPicker(label: "Color 2", color: $viewModel.backgroundSecondaryColor, supportsOpacity: true)
                    VStack(alignment: .leading, spacing: 4) {
                        Text("Direction: \(Int(viewModel.gradientDirectionDegrees))°")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        EditorStepSlider(value: $viewModel.gradientDirectionDegrees, range: 0...360, step: 1)
                            .accessibilityLabel("Gradient direction")
                            .accessibilityValue("\(Int(viewModel.gradientDirectionDegrees)) degrees")
                            .accessibilityHint("Direction from the first color to the second. 0 degrees is left to right; 90 degrees is top to bottom.")
                    }
                }
            }

            VStack(alignment: .leading, spacing: 4) {
                Text("Padding: \(Int(viewModel.canvasPadding)) px")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                EditorStepSlider(value: $viewModel.canvasPadding, range: 0...160, step: 2)
                    .accessibilityLabel("Padding")
                    .accessibilityValue("\(Int(viewModel.canvasPadding)) pixels")
            }

            Toggle("Expand canvas to fit annotations", isOn: Binding(
                get: { viewModel.effectiveExpandsCanvasForAnnotations },
                set: { expands in
                    viewModel.expandsCanvasForAnnotations = expands
                    if !viewModel.hasToolStyles || viewModel.usesDefaultTools {
                        CaptureSettings.shared.screenshotEditorExpandCanvasForAnnotations = expands
                    }
                }
            ))
            .toggleStyle(.checkbox)
            .disabled(viewModel.appliedCropPixelRect != nil)
            .help("Grow the canvas on any side where an annotation is drawn past the screenshot's edge.")
            .accessibilityHint(viewModel.appliedCropPixelRect != nil
                ? "Off while a crop is applied. Remove the crop to expand the canvas."
                : "When on, annotations drawn past the screenshot's edge add space on that side of the export.")

            if viewModel.appliedCropPixelRect != nil {
                Text("Off while a crop is applied. Remove the crop to expand the canvas.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityHidden(true)
            }

            Picker("Frame", selection: $viewModel.exportFramePreset) {
                ForEach(ExportFramePreset.allCases) { preset in
                    Text(preset.label).tag(preset)
                }
            }
            .accessibilityHint("Sets the export frame without stretching the screenshot.")

            ExportAlignmentGrid(
                horizontalAlignment: $viewModel.horizontalExportAlignment,
                verticalAlignment: $viewModel.verticalExportAlignment
            )

            VStack(alignment: .leading, spacing: 4) {
                Text("Image corners: \(Int(viewModel.canvasCornerRadius)) px")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                EditorStepSlider(value: $viewModel.canvasCornerRadius, range: 0...60, step: 1)
                    .accessibilityLabel("Image corners")
                    .accessibilityValue("\(Int(viewModel.canvasCornerRadius)) pixels")
            }

            VStack(alignment: .leading, spacing: 4) {
                Text("Shadow: \(Int(viewModel.canvasShadowRadius))")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                EditorStepSlider(value: $viewModel.canvasShadowRadius, range: 0...40, step: 1)
                    .accessibilityLabel("Shadow")
                    .accessibilityValue("\(Int(viewModel.canvasShadowRadius))")
            }
        }
    }

    private func backgroundPresetSection(_ title: String, presets: [ExportBackgroundPreset]) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title)
                .font(.caption)
                .foregroundStyle(.secondary)

            LazyVGrid(columns: Array(repeating: GridItem(.fixed(19), spacing: 5), count: 6), spacing: 5) {
                ForEach(presets) { preset in
                    Button {
                        viewModel.applyBackgroundPreset(preset)
                    } label: {
                        BackgroundPresetSwatch(preset: preset, isSelected: viewModel.selectedBackgroundPresetID == preset.id)
                    }
                    .buttonStyle(.plain)
                    .help(preset.label)
                    .accessibilityLabel("\(preset.label) background")
                    .accessibilityValue(viewModel.selectedBackgroundPresetID == preset.id ? "Selected" : "Not selected")
                }
            }
        }
    }
}

extension ScreenshotEditorView {
    private var exportControls: some View {
        HStack(spacing: 8) {
            if let outputResolution = viewModel.outputResolutionText {
                Button {
                    isScalePopoverPresented = true
                } label: {
                    Text(outputResolution)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                }
                .buttonStyle(.plain)
                .help("Set copied and saved image resolution")
                .accessibilityLabel("Output resolution")
                .accessibilityValue("\(outputResolution), \(viewModel.saveScale) percent")
                .popover(isPresented: $isScalePopoverPresented, arrowEdge: .bottom) {
                    scalePopover
                }
            }

            Divider()
                .frame(height: 18)

            Button(action: zoomOut) {
                Image(systemName: "minus.magnifyingglass")
            }
            .buttonStyle(.borderless)
            .disabled(zoomScale <= ScreenshotEditorZoomMath.minimumScale)
            .help("Zoom Out (Command-minus)")
            .accessibilityLabel("Zoom out")

            Menu {
                ForEach(ScreenshotEditorZoomMath.presets, id: \.self) { preset in
                    Button {
                        setZoom(preset)
                    } label: {
                        if abs(zoomScale - preset) < 0.001 {
                            Label("\(Int(preset * 100))%", systemImage: "checkmark")
                        } else {
                            Text("\(Int(preset * 100))%")
                        }
                    }
                }
            } label: {
                Text("\(Int((zoomScale * 100).rounded()))%")
                    .monospacedDigit()
                    .frame(minWidth: 42)
            }
            .menuStyle(.borderlessButton)
            .accessibilityLabel("Canvas zoom")
            .accessibilityValue("\(Int((zoomScale * 100).rounded())) percent")

            Button(action: zoomIn) {
                Image(systemName: "plus.magnifyingglass")
            }
            .buttonStyle(.borderless)
            .disabled(zoomScale >= ScreenshotEditorZoomMath.maximumScale)
            .help("Zoom In (Command-plus)")
            .accessibilityLabel("Zoom in")

            Button(action: fitZoom) {
                Label("Fit", systemImage: "arrow.down.right.and.arrow.up.left")
            }
            .controlSize(.small)
            .help("Fit to Window (Command-0)")
            .accessibilityLabel("Fit canvas to window")

            Button(action: nativeSizeZoom) {
                HStack(spacing: 4) {
                    if nativeSizeSelected {
                        Image(systemName: "checkmark")
                    }
                    Text("1:1")
                }
            }
            .controlSize(.small)
            .help("Display one captured pixel per screen pixel")
            .accessibilityLabel("Display screenshot at actual size")
            .accessibilityValue(nativeSizeSelected ? "Selected" : "Not selected")

            Spacer()
        }
    }

    private var scalePopover: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Image Scale")
                .font(.headline)

            scaleSliderRow

            if let outputResolution = viewModel.outputResolutionText {
                Text("Output: \(outputResolution)")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
        }
        .frame(width: 240)
        .padding(14)
    }

    private var scaleSliderRow: some View {
        HStack(spacing: 8) {
            EditorStepSlider(value: scaleBinding, range: 10...100, step: 1)
                .accessibilityLabel("Image scale")
                .accessibilityValue("\(viewModel.saveScale) percent")

            Text("\(viewModel.saveScale)%")
                .font(.caption.monospacedDigit())
                .frame(width: 36, alignment: .trailing)
        }
    }

    private var scaleBinding: Binding<Double> {
        Binding(
            get: { Double(viewModel.saveScale) },
            set: { viewModel.saveScale = Int($0.rounded()) }
        )
    }

    private var saveOptionsPopover: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Export")
                .font(.headline)

            VStack(alignment: .leading, spacing: 4) {
                Text("Format")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .accessibilityHidden(true)
                Picker("Format", selection: $viewModel.saveFormat) {
                    ForEach(ImageFormat.allCases, id: \.self) { format in
                        Text(format.label).tag(format)
                    }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
            }

            VStack(alignment: .leading, spacing: 4) {
                Text("Scale")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                scaleSliderRow
            }

            if let outputResolution = viewModel.outputResolutionText {
                Text("Output: \(outputResolution)")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }

            if viewModel.saveFormat == .jpeg || viewModel.saveFormat == .webp {
                VStack(alignment: .leading, spacing: 4) {
                    Text("\(viewModel.saveFormat.label) quality: \(Int(viewModel.saveJpegQuality * 100))%")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    EditorStepSlider(value: $viewModel.saveJpegQuality, range: 0.1...1.0, step: 0.05)
                        .accessibilityLabel("\(viewModel.saveFormat.label) quality")
                        .accessibilityValue("\(Int(viewModel.saveJpegQuality * 100)) percent")
                }
            }

            HStack {
                Spacer()
                Button("Cancel") { activePopover = nil }
                Button("Continue…") {
                    activePopover = nil
                    DispatchQueue.main.async {
                        saveAsImage()
                    }
                }
                .keyboardShortcut(.defaultAction)
            }
        }
        .frame(width: 260)
        .padding(14)
    }

    private func zoomIn() {
        guard !isTextInputActive else { return }
        setZoom(ScreenshotEditorZoomMath.steppedScale(from: zoomScale, direction: 1))
    }

    private func applyCrop() {
        let croppedSize = viewModel.cropSelectionPixelSize
        guard viewModel.applyCrop() else { return }
        updateZoomAfterImageChange()
        if viewModel.appliedCropPixelRect == nil {
            AccessibilityAnnouncementService.shared.announce("Crop removed. Showing the full image.", priority: .medium)
        } else if let croppedSize {
            AccessibilityAnnouncementService.shared.announce(
                "Cropped to \(Int(croppedSize.width)) by \(Int(croppedSize.height)) pixels.",
                priority: .medium
            )
        }
    }

    private func applyCropFromKeyboard() -> Bool {
        guard viewModel.canApplyCrop else { return false }
        applyCrop()
        return true
    }

    private func zoomOut() {
        guard !isTextInputActive else { return }
        setZoom(ScreenshotEditorZoomMath.steppedScale(from: zoomScale, direction: -1))
    }

    private var isTextInputActive: Bool {
        viewModel.isEditingText || isAnnotationTextFocused || isEmojiTextEntryFocused || isPhraseFocused || isLookPickerPresented
    }

    private func fitZoom() {
        setNativeSizeSelected(false)
        zoomScale = 1
        panOffset = .zero
    }

    private func setZoom(_ requestedScale: CGFloat, focalPoint: CGPoint? = nil) {
        setNativeSizeSelected(false)
        applyZoom(requestedScale, focalPoint: focalPoint, maximumScale: ScreenshotEditorZoomMath.maximumScale)
    }

    private func nativeSizeZoom() {
        setNativeSizeSelected(true)
        applyNativeSizeZoom()
    }

    private func setNativeSizeSelected(_ selected: Bool) {
        nativeSizeSelected = selected
        UserDefaults.standard.set(selected, forKey: CaptureSettings.screenshotEditorNativeSizeKey)
    }

    private func applyNativeSizeZoom() {
        guard nativeSizeSelected,
              let requestedScale = viewModel.nativeSizeZoomScale(
                  in: viewportSize,
                  backingScale: backingScaleFactor
              ) else {
            return
        }

        applyZoom(
            requestedScale,
            maximumScale: max(ScreenshotEditorZoomMath.maximumScale, requestedScale)
        )
    }

    private func applyZoom(
        _ requestedScale: CGFloat,
        focalPoint: CGPoint? = nil,
        maximumScale: CGFloat
    ) {
        let newScale = ScreenshotEditorZoomMath.clamp(requestedScale, maximumScale: maximumScale)
        guard abs(newScale - zoomScale) > 0.0001 else { return }
        let focalPoint = focalPoint ?? CGPoint(x: viewportSize.width / 2, y: viewportSize.height / 2)
        let adjustedPan = ScreenshotEditorZoomMath.focalAdjustedPan(
            panOffset,
            oldScale: zoomScale,
            newScale: newScale,
            focalPoint: focalPoint,
            viewportSize: viewportSize
        )
        zoomScale = newScale
        panOffset = ScreenshotEditorZoomMath.clampedPan(
            adjustedPan,
            contentSize: zoomContentSize(in: viewportSize, scale: newScale),
            viewportSize: viewportSize
        )
    }

    private func panCanvas(by delta: CGSize) {
        let proposed = CGSize(
            width: panOffset.width + delta.width,
            height: panOffset.height + delta.height
        )
        panOffset = ScreenshotEditorZoomMath.clampedPan(
            proposed,
            contentSize: zoomContentSize(in: viewportSize),
            viewportSize: viewportSize
        )
    }

    private func updateViewportSize(_ size: CGSize) {
        viewportSize = size
        updateZoomForLayoutChange()
    }

    private func updateBackingScaleFactor(_ scale: CGFloat) {
        guard scale.isFinite, scale > 0, abs(backingScaleFactor - scale) > 0.001 else { return }
        backingScaleFactor = scale
        updateZoomForLayoutChange()
    }

    private func updateZoomAfterImageChange() {
        if nativeSizeSelected {
            applyNativeSizeZoom()
        } else {
            fitZoom()
        }
    }

    private func updateZoomForLayoutChange() {
        if nativeSizeSelected {
            applyNativeSizeZoom()
        } else {
            constrainPan()
        }
    }

    private func constrainPan() {
        panOffset = ScreenshotEditorZoomMath.clampedPan(
            panOffset,
            contentSize: zoomContentSize(in: viewportSize),
            viewportSize: viewportSize
        )
    }

    private func zoomContentSize(in size: CGSize, scale: CGFloat? = nil) -> CGSize {
        viewModel.displayLayout(
            in: size,
            zoomScale: scale ?? zoomScale,
            backingScale: backingScaleFactor
        ).frameSize
    }

    private func saveCurrentImage() {
        guard !isSaving, viewModel.canPublishImage else { return }
        if viewModel.replacementSaves.protectsInputs {
            if let copy = viewModel.replacementSaves.copyURL,
               copy.pathExtension.lowercased() == viewModel.saveFormat.rawValue
                || (viewModel.saveFormat == .jpeg && copy.pathExtension.lowercased() == "jpeg") {
                saveEditedImage(to: copy, createNew: false)
            } else {
                saveAsImage()
            }
            return
        }
        lifecycle.isSaving = true

        DispatchQueue.main.async {
            let needsPermanentURL = deleteSourceAfterSave && lastSavedURL == nil
            let directory = needsPermanentURL
                ? SaveService.shared.outputDirectoryURL(for: .screenshot)
                : currentSaveURL.deletingLastPathComponent()
            guard let saveURL = ScreenshotEditorSaveDestination.resolve(
                currentURL: currentSaveURL,
                format: viewModel.saveFormat,
                needsPermanentURL: needsPermanentURL,
                configuredDirectory: directory,
                generate: {
                    SaveService.shared.generateURL(
                        for: .screenshot,
                        fileExtension: viewModel.saveFormat.rawValue
                    )
                }
            ), !lifecycle.isVideoFrame || isPermanentSaveLocation(saveURL) else {
                SaveService.shared.showError("Choose a screenshot save folder outside the temporary screenshot folder.")
                lifecycle.isSaving = false
                return
            }
            saveEditedImage(to: saveURL, createNew: false)
        }
    }

    private func beginSaveAs() {
        guard !isSaving, viewModel.canPublishImage else { return }
        activePopover = .saveOptions
    }

    private func saveAsImage() {
        guard !isSaving, viewModel.canPublishImage else { return }

        guard let targetURL = chooseSaveLocation() else { return }
        guard isPermanentSaveLocation(targetURL) else {
            SaveService.shared.showError("Choose a location outside the temporary screenshot folder.")
            return
        }

        saveEditedImage(to: targetURL, createNew: true)
    }

    private func saveEditedImage(to url: URL, createNew: Bool) {
        lifecycle.isSaving = true
        DispatchQueue.main.async {
            defer { lifecycle.isSaving = false }
            if viewModel.replacementSaves.protectsInputs {
                do { try viewModel.saveReplacement(to: url, createNew: createNew) }
                catch {
                    SaveService.shared.showError("Could not save the copy: \(error.localizedDescription)")
                    return
                }
            } else if viewModel.save(to: url) == nil {
                SaveService.shared.showError("Could not save the edited image.")
                return
            }
            currentSaveURL = url
            lifecycle.lastSavedURL = url
            viewModel.markSaved()
            if onSaved == nil { removeTemporarySourceAfterSave(to: url) }
            onSaved?(url)
            activePopover = nil
        }
    }

    private func chooseSaveLocation() -> URL? {
        let panel = NSSavePanel()
        panel.title = "Save edited screenshot"
        panel.message = viewModel.replacementSaves.protectsInputs
            ? "Choose a new filename for the flattened copy. Both inputs will be kept."
            : "Choose where to save the edited screenshot."
        panel.nameFieldLabel = "Name"
        panel.canCreateDirectories = true
        panel.allowedContentTypes = [viewModel.saveFormat.utType]
        panel.nameFieldStringValue = suggestedSaveName
        panel.directoryURL = SaveService.shared.outputDirectoryURL(for: .screenshot)

        guard panel.runModal() == .OK, let selectedURL = panel.url else {
            return nil
        }

        if selectedURL.pathExtension.isEmpty {
            return selectedURL.appendingPathExtension(viewModel.saveFormat.rawValue)
        }

        return selectedURL
    }

    private var suggestedSaveName: String {
        let baseName = currentSaveURL.deletingPathExtension().lastPathComponent
        let stem = baseName.isEmpty ? imageURL.deletingPathExtension().lastPathComponent : baseName
        let name = viewModel.replacementSaves.protectsInputs ? "\(stem) (edited)" : stem
        return "\(name).\(viewModel.saveFormat.rawValue)"
    }

    private func openSaveFolder() {
        let directoryURL = SaveService.shared.outputDirectoryURL(for: .screenshot)
        NSWorkspace.shared.open(directoryURL)
    }

    private func removeTemporarySourceAfterSave(to savedURL: URL) {
        guard deleteSourceAfterSave,
              imageURL.standardizedFileURL != savedURL.standardizedFileURL else {
            return
        }
        try? FileManager.default.removeItem(at: imageURL)
    }

    private func isPermanentSaveLocation(_ url: URL) -> Bool {
        TinyClipsTemporaryFiles.canSaveScreenshotPermanently(at: url)
            && (!lifecycle.isVideoFrame || !TinyClipsTemporaryFiles.isInsideAnyDirectory(
                url, directories: [TinyClipsTemporaryFiles.directoryURL]
            ))
    }

    private func requestClose() {
        close(trigger: .closeCommand)
    }

    private func close(trigger: ScreenshotEditorClosePrompt.Trigger) {
        guard !isSaving, !viewModel.isReplacingImage else { return }
        let prompt = ScreenshotEditorClosePrompt.resolve(
            trigger: trigger,
            confirmOnEscape: confirmOnEscape,
            hasUnsavedChanges: viewModel.hasUnsavedChanges || viewModel.isEditingText,
            discardsUnsavedCapture: deleteSourceAfterSave && lastSavedURL == nil
        )
        if let prompt {
            closePrompt = prompt
            showExitConfirmation = true
        } else {
            onDone(lastSavedURL)
        }
    }

    private func deleteSource() {
        guard canDeleteSource else { return }
        do {
            try FileManager.default.removeItem(at: imageURL)
            completeSourceDeletion()
        } catch let error as CocoaError where error.code == .fileNoSuchFile {
            completeSourceDeletion()
        } catch {
            SaveService.shared.showError("Could not delete \(imageURL.lastPathComponent): \(error.localizedDescription)")
        }
    }

    private func completeSourceDeletion() {
        RecentCaptureStore.shared.remove(url: imageURL)
        onDone(lastSavedURL)
    }

    private func handleEscape(textFieldHasFocus: Bool) -> Bool {
        guard !isSaving, !viewModel.isReplacingImage else { return true }
        if isLookPickerPresented {
            isLookPickerPresented = false
            return true
        }
        if viewModel.isReviewingSensitiveText {
            isPhraseFocused = false
            viewModel.cancelSensitiveText()
            return true
        }
        if !textFieldHasFocus && viewModel.cancelAnnotationDrag() { return true }

        switch ScreenshotEditorEscapeAction.resolve(
            isEditingTextAnnotation: viewModel.textEditPosition != nil,
            textFieldHasFocus: textFieldHasFocus,
            hasCropSelection: viewModel.hasCropDraftChanges
                || (viewModel.hasCropSelection && viewModel.appliedCropPixelRect == nil),
            hasAnnotationSelection: viewModel.editableSelectionIndex != nil
        ) {
        case .cancelTextAnnotation:
            viewModel.cancelTextAnnotation()
        case .leaveTextField:
            return false
        case .clearCropSelection:
            viewModel.clearCropSelection()
        case .clearAnnotationSelection:
            viewModel.clearAnnotationSelection()
        case .close:
            close(trigger: .escapeKey)
        }
        return true
    }
}
