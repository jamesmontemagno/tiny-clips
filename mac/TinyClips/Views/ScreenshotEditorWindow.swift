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
            .accessibilityLabel(L10n.text("EditorScrollHorizontal"))
            .accessibilityValue(L10n.format("EditorPercent", Int(progress * 100)))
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
            .accessibilityLabel(L10n.text("EditorScrollVertical"))
            .accessibilityValue(L10n.format("EditorPercent", Int(progress * 100)))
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
            Text(L10n.text("EditorLabelImageAlignment"))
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
        let position = switch (vertical, horizontal) {
        case (.top, .leading): L10n.text("SetupTopLeft")
        case (.top, .center): L10n.text("ShotToolsTopCenter")
        case (.top, .trailing): L10n.text("SetupTopRight")
        case (.center, .leading): L10n.text("ShotToolsMiddleLeft")
        case (.center, .center): L10n.text("ShotToolsCenter")
        case (.center, .trailing): L10n.text("ShotToolsMiddleRight")
        case (.bottom, .leading): L10n.text("SetupBottomLeft")
        case (.bottom, .center): L10n.text("ShotToolsBottomCenter")
        case (.bottom, .trailing): L10n.text("SetupBottomRight")
        }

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
        .help(position)
        .accessibilityLabel(L10n.format("ShotToolsAlignment", position))
        .accessibilityValue(isSelected ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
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
    private var styleName: String { active?.name ?? (editor.usesDefaultTools ? L10n.text("EditorDefault") : L10n.text("EditorCustom")) }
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
        .accessibilityLabel(L10n.text("EditorStyles"))
        .accessibilityValue(modified ? L10n.format("EditorModifiedName", styleName) : styleName)
        .help(modified ? L10n.format("EditorModifiedStyleHelp", styleName) : L10n.format("EditorStyleHelp", styleName))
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
            Text(L10n.text("EditorStyles")).font(.headline)
            Group {
                if !editor.canApplyLook {
                    Text(L10n.text("EditorStyleBusy"))
                } else if editor.backgroundStyle == .wallpaper {
                    Text(L10n.text("EditorStyleImage"))
                } else {
                    Text(L10n.text("EditorStyleHint"))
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
            Button(L10n.format("EditorRestyle", count)) {
                editor.restyleExistingMarkup()
                isPresented = false
            }
            .disabled(!editor.canApplyLook || count == 0)
            Divider()
            Button(L10n.text("EditorManageStyles")) {
                isPresented = false
                let manager = SettingsWindowManager.shared
                manager.styleFocusRequest = .init(styleID: active?.id)
                manager.selectedTab = .styles
                openWindow(id: "settings-window")
            }
            .help(L10n.text("EditorManageStylesHelp"))
        }
    }

    private func row(_ look: ScreenshotLook?, isDefault: Bool = false) -> some View {
        let title = look?.name ?? (isDefault ? L10n.text("EditorDefault") : L10n.text("EditorCustom"))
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
                        if isDefault { Text(L10n.text("EditorDefaultHint")).font(.caption).foregroundStyle(.secondary) }
                        else if look == nil { Text(L10n.text("EditorCustomHint")).font(.caption).foregroundStyle(.secondary) }
                        if changed { Text(L10n.text("EditorModified")).font(.caption).foregroundStyle(.secondary) }
                        if style.canvas.backdrop == .keep {
                            Text(L10n.text("EditorKeepBackdrop")).font(.caption).foregroundStyle(.secondary)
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
            .accessibilityLabel([title, changed ? L10n.text("EditorModified") : nil, style.canvas.backdrop == .keep ? L10n.text("EditorKeepBackdrop") : nil].compactMap { $0 }.joined(separator: ", "))
            .accessibilityAddTraits(selected ? .isSelected : [])
            .help(isDefault ? L10n.text("EditorDefaultHelp")
                  : look == nil ? L10n.text("EditorCustomHelp") : title)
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
            Text(L10n.text("EditorCopy"))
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
        let oversized = bounds.width > frame.width || bounds.height > frame.height
        let description = frame.intersects(bounds)
            ? L10n.format("ShotToolsPartlyOutside", index + 1, mark.tool.label)
            : L10n.format("ShotToolsFullyOutside", index + 1, mark.tool.label)
        return oversized ? L10n.format("ShotToolsOversized", description) : description
    }

    var body: some View {
        let outside = editor.marksOutsideFrame
        let marks = editor.annotations
        if !outside.isEmpty {
            Menu {
                Text(L10n.text("ShotToolsBringIn"))
                ForEach(outside, id: \.self) { index in
                    let mark = marks[index]
                    let label = description(mark, index: index)
                    Button(label) {
                        editor.bringIntoFrame(mark.id, inPreview: inPreview)
                    }
                    .accessibilityLabel(L10n.format("ShotToolsBringInLabel", label))
                }
                Divider()
                Text(L10n.text("ShotToolsOversizedHint"))
            } label: {
                Label(L10n.format("ShotToolsOutsideCount", outside.count), systemImage: "exclamationmark.triangle")
            }
            .fixedSize()
            .disabled(!editor.canApplyLook)
            .help(L10n.text("ShotToolsOutsideHelp"))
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
        let pixels = L10n.format("ShotToolsDimensions", Int(size.width), Int(size.height))
        guard let crop = draft.appliedCropPixelRect else { return pixels }
        return L10n.format("ShotToolsDimensionsCrop", pixels, Int(crop.width), Int(crop.height), Int(crop.minX), Int(crop.minY))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text(L10n.text("EditorReplace")).font(.title2.bold())
                Spacer()
                Text(dimensions).monospacedDigit().foregroundStyle(.secondary)
            }
            Picker(L10n.text("ShotToolsMarksCrop"), selection: $placement) {
                ForEach(ScreenshotPlacement.allCases, id: \.self) { mode in
                    Text(mode == .fit ? L10n.text("ShotToolsFitMarks") : L10n.text("ShotToolsKeepPixels")).tag(mode)
                }
            }
            .pickerStyle(.segmented)
            .onChange(of: placement) { _, mode in draft.placeMarks(from: editor, placement: mode) }
            GeometryReader { geo in
                ScreenshotEditorCanvasView(viewModel: draft, containerSize: geo.size, zoomScale: 1,
                                           backingScale: displayScale, panOffset: .zero)
                    .allowsHitTesting(false)
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(L10n.format("ShotToolsReplacementPreview", draft.annotations.count))
            }
            .clipped()
            if draft.replacementCropEmpty {
                Label(L10n.text("ShotToolsCropMisses"), systemImage: "exclamationmark.triangle")
            } else if draft.replacementCropClipped {
                Label(L10n.text("ShotToolsCropClipped"), systemImage: "exclamationmark.triangle")
            }
            Text(L10n.text("ShotToolsReplacementWarning"))
                .fixedSize(horizontal: false, vertical: true)
            HStack {
                OutsideMarksMenu(editor: draft, inPreview: true)
                Spacer()
                Button(L10n.text("EditorCancel")) { dismiss() }.keyboardShortcut(.cancelAction)
                Button(L10n.text("EditorLabelApply")) {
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
                Text(L10n.text("ShotToolsReviewPrivacy")).font(.title2.bold())
                Spacer()
                Toggle(L10n.text("ShotToolsActualSize"), isOn: $actualSize)
            }
            Text(L10n.text("ShotToolsPrivacyHint"))
                .fixedSize(horizontal: false, vertical: true)
            Group {
                if let image {
                    let picture = Image(image, scale: displayScale, label: Text(L10n.text("ShotToolsFlattened")))
                    if actualSize {
                        ScrollView([.horizontal, .vertical]) { picture.fixedSize() }
                    } else {
                        picture.resizable().scaledToFit()
                    }
                } else {
                    Text(L10n.text("ShotToolsReviewFailed"))
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            HStack {
                Spacer()
                Button(L10n.text("EditorLabelKeepEditing")) { dismiss() }.keyboardShortcut(.cancelAction)
                Button(L10n.text("ShotToolsIReviewed")) {
                    editor.confirmPrivacyReview()
                    dismiss()
                }
                .disabled(image == nil)
                .accessibilityHint(L10n.text("ShotToolsReviewAllows"))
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
                if tool == .shape || tool == .image {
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

private extension SensitiveTextKind {
    var editorLabel: String {
        switch self {
        case .email: L10n.text("ShotToolsEmail")
        case .phone: L10n.text("ShotToolsPhone")
        case .ipAddress: L10n.text("ShotToolsIP")
        case .paymentCard: L10n.text("ShotToolsCard")
        case .token: L10n.text("ShotToolsToken")
        case .phrase: L10n.text("ShotToolsPhrase")
        }
    }
}

private extension StrokeAlignment {
    var editorLabel: String {
        switch self {
        case .center: L10n.text("ShotToolsCenter")
        case .inside: L10n.text("ShotToolsInside")
        case .outside: L10n.text("ShotToolsOutside")
        }
    }
}

private extension StrokeCap {
    var editorLabel: String {
        switch self {
        case .butt: L10n.text("ShotToolsFlat")
        case .round: L10n.text("ShotToolsRound")
        case .square: L10n.text("ShotToolsSquare")
        }
    }
}

private extension StrokeJoin {
    var editorLabel: String {
        switch self {
        case .miter: L10n.text("ShotToolsSharp")
        case .round: L10n.text("ShotToolsRound")
        case .bevel: L10n.text("ShotToolsBeveled")
        }
    }
}

private extension PointerAnnotationStyle {
    var editorLabel: String {
        switch self {
        case .arrow: L10n.text("EditorArrow")
        case .hand: L10n.text("ShotToolsHand")
        case .text: L10n.text("ShotToolsIBeam")
        }
    }
}

private extension ArrowPreset {
    var editorLabel: String {
        switch self {
        case .classic: L10n.text("ShotToolsClassic")
        case .tapered: L10n.text("ShotToolsTapered")
        case .custom: L10n.text("EditorCustom")
        }
    }
}

private extension CalloutShape {
    var editorLabel: String {
        switch self {
        case .rectangle: L10n.text("EditorRectangle")
        case .oval: L10n.text("ShotToolsOval")
        case .thought: L10n.text("ShotToolsThought")
        }
    }
}

private extension TextBoxPreset {
    var editorLabel: String {
        switch self {
        case .plain: L10n.text("ShotToolsPlainStyle")
        case .solid: L10n.text("ShotToolsSolidStyle")
        case .outline: L10n.text("ShotToolsOutlineStyle")
        case .dark: L10n.text("ShotToolsDarkStyle")
        case .light: L10n.text("ShotToolsLightStyle")
        case .custom: L10n.text("EditorCustom")
        }
    }
}

private extension ScreenshotEditorViewModel.RedactMode {
    var editorLabel: String {
        switch self {
        case .blur: L10n.text("StudioLabelBlur")
        case .pixelate: L10n.text("StudioLabelPixelate")
        case .solid: L10n.text("EditorLabelSolid")
        }
    }
}

private extension RedactionStrength {
    var editorLabel: String {
        switch self {
        case .light: L10n.text("StudioLabelLight")
        case .medium: L10n.text("StudioLabelMedium")
        case .heavy: L10n.text("StudioLabelHeavy")
        case .solid: L10n.text("EditorLabelSolid")
        }
    }
}

private extension ExportBackgroundPreset {
    var editorLabel: String {
        switch id {
        case "transparent": L10n.text("ShotToolsTransparentBackground")
        case "white": L10n.text("ShotToolsColorWhite")
        case "ink": L10n.text("ShotToolsColorInk")
        case "coral": L10n.text("ShotToolsColorCoral")
        case "lemon": L10n.text("ShotToolsColorLemon")
        case "mint": L10n.text("ShotToolsColorMint")
        case "sky": L10n.text("ShotToolsColorSky")
        case "lilac": L10n.text("ShotToolsColorLilac")
        case "bubblegum": L10n.text("ShotToolsColorBubblegum")
        case "tangerine": L10n.text("ShotToolsColorTangerine")
        case "lagoon": L10n.text("ShotToolsColorLagoon")
        case "plum": L10n.text("ShotToolsColorPlum")
        case "sunset": L10n.text("ShotToolsColorSunset")
        case "ocean": L10n.text("ShotToolsColorOcean")
        case "candy": L10n.text("ShotToolsColorCandy")
        case "forest": L10n.text("ShotToolsColorForest")
        case "ember": L10n.text("ShotToolsColorEmber")
        case "aurora": L10n.text("ShotToolsColorAurora")
        case "peach": L10n.text("ShotToolsColorPeach")
        case "glacier": L10n.text("ShotToolsColorGlacier")
        case "neon": L10n.text("ShotToolsColorNeon")
        case "mango": L10n.text("ShotToolsColorMango")
        case "midnight": L10n.text("ShotToolsColorMidnight")
        case "prism": L10n.text("ShotToolsColorPrism")
        default: label
        }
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
            return L10n.text("StudioLabelFill")
        case .rectangle, .circle, .shape, .pencil:
            return L10n.text("ShotToolsStrokeColor")
        case .text, .callout:
            return L10n.text("ShotToolsTextColor")
        case .number:
            return L10n.text("ShotToolsBadge")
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
            displayValue: L10n.format("ShotToolsPercent", Int(percent.wrappedValue)),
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
            displayValue: L10n.format("ShotToolsPercent", Int(value.wrappedValue)),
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

    private var canDuplicateAnnotation: Bool {
        !isPreviewing && !isSaving && !lifecycle.isFinishing && !isTextInputActive
            && viewModel.canDuplicateSelectedAnnotation
    }

    private func duplicateAnnotation() {
        guard canDuplicateAnnotation, NSApp.modalWindow == nil,
              NSApp.keyWindow?.attachedSheet == nil, !(NSApp.keyWindow?.firstResponder is NSTextView) else { return }
        if let event = NSApp.currentEvent, event.type == .keyDown, event.isARepeat { return }
        viewModel.duplicateSelectedAnnotation()
    }

    private var commandActions: ScreenshotEditorCommandActions {
        ScreenshotEditorCommandActions(
            close: requestClose,
            deleteSource: canDeleteSource ? { showDeleteConfirmation = true } : nil,
            save: saveCurrentImage,
            saveAs: beginSaveAs,
            chooseReplacement: chooseReplacement,
            captureReplacement: captureReplacement,
            addImage: addImage,
            isBusy: isPreviewing || isSaving || lifecycle.isFinishing,
            canReplace: canReplace,
            canSave: !isSaving && viewModel.canPublishImage,
            revealInFinder: openSaveFolder,
            undo: viewModel.undo,
            redo: viewModel.redo,
            duplicateAnnotation: duplicateAnnotation,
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
            canDuplicateAnnotation: canDuplicateAnnotation,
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
            Button(L10n.text("EditorCancel"), role: .cancel) {
                lifecycle.resolve(.cancelled)
            }
                .keyboardShortcut(closePrompt.isDestructive ? .defaultAction : .cancelAction)
        } message: {
            Text(closePrompt.message)
        }
        .confirmationDialog(L10n.format("EditorDeleteTitle", imageURL.lastPathComponent), isPresented: $showDeleteConfirmation, titleVisibility: .visible) {
            Button(L10n.text("EditorDeleteScreenshot")) {
                deleteSource()
            }
            Button(L10n.text("EditorCancel"), role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: {
            if let lastSavedURL,
               lastSavedURL.standardizedFileURL != imageURL.standardizedFileURL {
                Text(viewModel.hasUnsavedChanges
                     ? L10n.format("EditorDeleteEditsKeepCopy", lastSavedURL.lastPathComponent)
                     : L10n.format("EditorDeleteKeepCopy", lastSavedURL.lastPathComponent))
            } else if viewModel.hasUnsavedChanges {
                Text(L10n.text("EditorDeleteEdits"))
            } else {
                Text(L10n.text("EditorDeleteOriginal"))
            }
        }
        .confirmationDialog(L10n.text("EditorClearTitle"), isPresented: $showClearAnnotationsConfirmation, titleVisibility: .visible) {
            Button(L10n.text("EditorClear")) {
                viewModel.clearAnnotations()
            }
            Button(L10n.text("EditorCancel"), role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: {
            Text(L10n.text("EditorClearMessage"))
        }
        .toolbar {
            ToolbarItem(placement: .navigation) {
                Button {
                    showsInspector.toggle()
                } label: {
                    Label(showsInspector ? L10n.text("EditorHideOptions") : L10n.text("EditorShowOptions"), systemImage: "sidebar.left")
                        .labelStyle(.iconOnly)
                }
                .keyboardShortcut("s", modifiers: [.control, .command])
                .help(showsInspector ? L10n.text("EditorHideOptions") : L10n.text("EditorShowOptions"))
            }
            ToolbarItem(placement: .primaryAction) {
                ScreenshotLookPicker(editor: viewModel, isPresented: $isLookPickerPresented)
                    .disabled(viewModel.isEditingText || isAnnotationTextFocused || isEmojiTextEntryFocused)
            }
            ToolbarItemGroup(placement: .primaryAction) {
                Button {
                    viewModel.undo()
                } label: {
                    Label(L10n.text("EditorUndo"), systemImage: "arrow.uturn.backward")
                }
                .disabled(!viewModel.canUndo || isPhraseFocused)
                .keyboardShortcut("z", modifiers: .command)
                .help(L10n.text("EditorUndoHelp"))

                Button {
                    viewModel.redo()
                } label: {
                    Label(L10n.text("EditorRedo"), systemImage: "arrow.uturn.forward")
                }
                .disabled(!viewModel.canRedo || isPhraseFocused)
                .keyboardShortcut("Z", modifiers: [.command, .shift])
                .help(L10n.text("EditorRedoHelp"))

                Button(action: duplicateAnnotation) {
                    Label(L10n.text("EditorDuplicateAnnotation"), systemImage: "plus.square.on.square")
                        .labelStyle(.iconOnly)
                }
                .disabled(!canDuplicateAnnotation)
                .help(L10n.text("EditorDuplicateAnnotation"))

                Button {
                    showClearAnnotationsConfirmation = true
                } label: {
                    Label(L10n.text("EditorClear"), systemImage: "eraser")
                }
                .disabled(!viewModel.hasAnnotations)
                .help(L10n.text("EditorClearHelp"))

                Button {
                    viewModel.copyToClipboard()
                } label: {
                    ScreenshotEditorCopyLabel(feedback: viewModel.copyFeedback)
                }
                .disabled(!viewModel.canPublishImage)
                .help(L10n.text("EditorCopyHelp"))

                Menu {
                    Button(L10n.text("EditorSave"), systemImage: "internaldrive", action: saveCurrentImage)
                        .keyboardShortcut("s", modifiers: .command)
                    Button(L10n.text("EditorSaveAs"), systemImage: "square.and.arrow.down.on.square", action: beginSaveAs)
                        .keyboardShortcut("s", modifiers: [.command, .shift])
                } label: {
                    Label(L10n.text("EditorSave"), systemImage: "internaldrive")
                        .labelStyle(.titleAndIcon)
                }
                .disabled(!viewModel.canPublishImage)
                .help(L10n.text("EditorSaveHelp"))
                .menuIndicator(.visible)
                .popover(item: $activePopover) { item in
                    switch item {
                    case .saveOptions:
                        saveOptionsPopover
                    }
                }

                Menu {
                    Button(L10n.text("EditorOpenFolder"), systemImage: "folder", action: openSaveFolder)
                    Button(L10n.text("EditorPin"), systemImage: "pin") {
                        guard let pixels = viewModel.renderFinalImage()?.cgImage else {
                            SaveService.shared.showError(L10n.text("EditorPinFailed"))
                            return
                        }
                        ScreenshotPins.shared.pin(image: pixels)
                    }
                    .disabled(!viewModel.canPublishImage)
                    Menu(L10n.text("EditorReplace"), systemImage: "photo.on.rectangle") {
                        Button(L10n.text("EditorChooseFile"), action: chooseReplacement)
                        Button(L10n.text("EditorCaptureReplacement"), action: captureReplacement)
                    }
                    .disabled(!canReplace)
                    if canDeleteSource {
                        Divider()
                        Button(role: .destructive) {
                            showDeleteConfirmation = true
                        } label: {
                            Label(L10n.text("EditorDeleteMenu"), systemImage: "trash")
                        }
                        .accessibilityLabel(L10n.text("EditorDeleteName"))
                        .accessibilityHint(L10n.text("EditorDeleteHint"))
                    }
                } label: {
                    Label(L10n.text("EditorMore"), systemImage: "ellipsis")
                        .labelStyle(.iconOnly)
                }
                .help(L10n.text("EditorMoreHelp"))
                .accessibilityLabel(L10n.text("EditorMore"))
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
                if isSaving { ScreenshotEditorProgressOverlayView(title: L10n.text("EditorSaving")) }
            }
    }

    private var replacementReview: some View {
        // Keep the canvas in place when a mask drag invalidates the review.
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                if viewModel.requiresPrivacyReview {
                    Label(L10n.text("ShotToolsReviewRequired"), systemImage: "exclamationmark.shield")
                } else {
                    Label(L10n.text("ShotToolsReviewed"), systemImage: "checkmark.shield")
                }
                Spacer()
                OutsideMarksMenu(editor: viewModel, inPreview: false)
            }
            .font(.headline)
            .frame(minHeight: 22)
            Text(L10n.text("ShotToolsReviewWarning"))
                .font(.callout)
                .fixedSize(horizontal: false, vertical: true)
            HStack {
                Button(L10n.text("EditorFindSensitive"), action: commandActions.findSensitiveText)
                    .disabled(!viewModel.canFindSensitiveText || !viewModel.canApplyLook)
                Button(L10n.text("ShotToolsReviewButton")) { isReviewingPrivacy = true }
                    .disabled(!viewModel.requiresPrivacyReview || !viewModel.canApplyLook)
                    .accessibilityHint(L10n.text("ShotToolsReviewHint"))
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .background(.regularMaterial)
        .onChange(of: viewModel.requiresPrivacyReview, initial: true) { _, required in
            if required {
                AccessibilityAnnouncementService.shared.announce(L10n.text("ShotToolsReviewAnnouncement"), priority: .high)
            }
        }
    }

    private func chooseStillImage(title: String) -> URL? {
        let panel = NSOpenPanel()
        panel.title = title
        panel.allowedContentTypes = [.png, .jpeg, .webP]
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        return panel.runModal() == .OK ? panel.url : nil
    }

    private func addImage(_ input: ScreenshotImageInput) {
        guard canReplace, let window = lifecycle.window as? NSWindow else { return }
        Task {
            guard lifecycle.window === window else { return }
            do {
                try await lifecycle.addImage {
                    switch input {
                    case .file:
                        guard let url = chooseStillImage(title: L10n.text("ShotImageChoose")) else { return nil }
                        return try await Task.detached(priority: .userInitiated) {
                            try ScreenshotReplacement.decode(url).image
                        }.value
                    case .clipboard:
                        return try await ScreenshotImageInput.clipboardPixels { NSPasteboard.general.data(forType: $0) }
                    case .capture:
                        window.orderOut(nil)
                        defer {
                            if lifecycle.window === window, !lifecycle.isFinishing { WindowPresenter.shared.present(window) }
                        }
                        return try await captureManager.captureEditorImage(for: .add)?.image
                    }
                }
            } catch {
                guard lifecycle.window === window, !lifecycle.isFinishing else { return }
                SaveService.shared.showError(input.message(for: error))
            }
        }
    }

    private func chooseReplacement() {
        guard canReplace else { return }
        viewModel.isReplacingImage = true
        guard let url = chooseStillImage(title: L10n.text("ShotToolsChooseReplacement")) else {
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
                SaveService.shared.showError(L10n.format("ShotToolsOpenReplacementError", error.localizedDescription))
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
                SaveService.shared.showError(L10n.format("ShotToolsCaptureReplacementError", error.localizedDescription))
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
                    Text(viewModel.editableSelectionIndex == nil ? L10n.text("EditorToolDefaults") : L10n.text("EditorSelectionStyle"))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
            }
            .padding(.horizontal, 12)
            .frame(minHeight: 44)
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
                        Text(L10n.text("EditorSelectHelp"))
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
        .accessibilityLabel(L10n.text("EditorOptions"))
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
            TextField(L10n.text("ShotToolsPhrase"), text: Binding(
                get: { viewModel.redactionPhrase ?? "" },
                set: { if viewModel.redactionPhrase != nil { viewModel.setRedactionPhrase($0) } }
            ))
            .textFieldStyle(.roundedBorder)
            .autocorrectionDisabled()
            .privacySensitive()
            .focused($isPhraseFocused)
            .onAppear { isPhraseFocused = true }
            .onSubmit(submitPhraseSearch)
            Button(L10n.text("ShotToolsFind"), action: submitPhraseSearch)
                .disabled(!viewModel.canSubmitRedactionPhrase)
            Text(L10n.text("ShotToolsPhraseHelp"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var sensitiveTextControls: some View {
        VStack(alignment: .leading, spacing: 8) {
            Button(L10n.text("EditorFindSensitive"), action: findSensitivePatterns)
                .disabled(!viewModel.canFindSensitiveText)
                .accessibilityHint(L10n.text("ShotToolsSensitiveHint"))
            if viewModel.redactionPhrase == nil {
                Button(L10n.text("EditorFindPhrase"), action: showPhraseSearch)
                    .disabled(!viewModel.canFindSensitiveText)
            } else {
                phraseSearchField
            }
            Text(L10n.text("ShotToolsOCRWarning"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            if viewModel.isFindingSensitiveText {
                ProgressView().controlSize(.small)
            }
            if viewModel.isReviewingSensitiveText {
                Button(L10n.text("EditorCancel"), action: viewModel.cancelSensitiveText)
                    .accessibilityHint(L10n.text("ShotToolsClearSearch"))
            }
            if let status = viewModel.sensitiveTextStatus {
                Text(status)
                    .font(.caption)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityLabel(L10n.format("ShotToolsSensitiveStatus", status))
            }
            if !viewModel.sensitiveTextSuggestions.isEmpty {
                Button(L10n.text("ShotToolsApproveAll"), action: viewModel.approveAllSensitiveText)
                    .disabled(viewModel.approvedSensitiveTextCount == viewModel.sensitiveTextSuggestions.count
                              || !viewModel.canFindSensitiveText)
                    .accessibilityHint(L10n.text("ShotToolsApproveAllHint"))
            }
            ForEach(Array(viewModel.sensitiveTextSuggestions.enumerated()), id: \.element.id) { index, suggestion in
                VStack(alignment: .leading, spacing: 4) {
                    Button {
                        viewModel.selectedSensitiveTextID = suggestion.id
                        revealSensitiveTextSuggestion()
                    } label: {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(L10n.format("ShotToolsSuggestion", index + 1, suggestion.kind.editorLabel))
                            Text(suggestion.text)
                                .privacySensitive()
                                .font(.caption)
                                .lineLimit(3)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .accessibilityLabel(L10n.format("ShotToolsReviewSuggestion", index + 1, suggestion.kind.editorLabel,
                                                    suggestion.text, suggestionLocation(suggestion)))
                    .accessibilityValue(suggestion.isApproved ? L10n.text("ShotToolsApproved") : L10n.text("ShotToolsNotApproved"))
                    .accessibilityHint(L10n.text("ShotToolsRevealSuggestion"))
                    Text(suggestionLocation(suggestion))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    HStack {
                        Button(suggestion.isApproved ? L10n.text("ShotToolsUnapprove") : L10n.text("ShotToolsApprove")) {
                            viewModel.approveSensitiveText(suggestion.id)
                        }
                        .accessibilityLabel(suggestion.isApproved
                            ? L10n.format("ShotToolsUnapproveSuggestion", index + 1, suggestion.text)
                            : L10n.format("ShotToolsApproveSuggestion", index + 1, suggestion.text))
                        Button(L10n.text("EditorLabelDismiss")) { viewModel.dismissSensitiveText(suggestion.id) }
                            .accessibilityLabel(L10n.format("ShotToolsDismissSuggestion", index + 1, suggestion.text))
                    }
                }
                .padding(4)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(viewModel.selectedSensitiveTextID == suggestion.id ? Color.accentColor.opacity(0.12) : .clear)
            }
            if !viewModel.sensitiveTextSuggestions.isEmpty {
                Button(L10n.format("ShotToolsApplyRedactions", viewModel.approvedSensitiveTextCount), action: viewModel.applyApprovedSensitiveText)
                    .disabled(viewModel.approvedSensitiveTextCount == 0 || !viewModel.canFindSensitiveText)
                    .help(L10n.text("ShotToolsApplyRedactionsHelp"))
                    .accessibilityLabel(L10n.text("ShotToolsApplyApproved"))
                    .accessibilityValue(L10n.format("ShotToolsApprovedCount", viewModel.approvedSensitiveTextCount))
                    .accessibilityHint(L10n.text("ShotToolsApplyRedactionsHint"))
            }
        }
        .buttonStyle(.bordered)
    }

    private func suggestionLocation(_ suggestion: SensitiveTextSuggestion) -> String {
        let rect = viewModel.displayedRect(for: suggestion)
        return L10n.format("ShotToolsSuggestionLocation", Int(100 * rect.minX), Int(100 * rect.minY))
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
            // Leave room for all full-size tiles, their spacing, and the two group dividers.
            let size: CGFloat = geometry.size.height < 680 ? 34 : 40
            ScrollView(.vertical) {
                VStack(spacing: 2) {
                    ForEach(EditTool.toolbarTools, id: \.self) { tool in
                        if tool == .shape || tool == .blur {
                            Divider().frame(width: 24).padding(.vertical, 4)
                        }
                        if tool == .image { imageMenu(size: size) }
                        else { toolButton(tool, size: size) }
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
        .accessibilityLabel(L10n.text("EditorTools"))
    }

    private func imageMenu(size: CGFloat) -> some View {
        let selected = viewModel.selectedTool == .image
        return Menu {
            ForEach(ScreenshotImageInput.allCases, id: \.self) { input in
                Button(input.label, systemImage: input.symbol) { addImage(input) }
            }
        } label: {
            ScreenshotRailSymbol(tool: .image, shape: viewModel.toolbarShapeKind, isSelected: selected, size: size)
        }
        .menuStyle(.button)
        .buttonStyle(.plain)
        .menuIndicator(.hidden)
        .fixedSize()
        .disabled(!canReplace)
        .help(L10n.text("ShotImageAdd"))
        .accessibilityLabel(L10n.text("ShotImageTool"))
        .accessibilityHint(L10n.text("ShotImageAdd"))
        .accessibilityAddTraits(selected ? .isSelected : [])
    }

    private func toolButton(_ tool: EditTool, size: CGFloat) -> some View {
        let isSelected = viewModel.selectedTool.toolbarTool == tool
        let isShape = tool == .shape
        let label = isShape ? L10n.format("EditorShapeName", viewModel.toolbarShapeKind.label) : L10n.format("EditorToolName", tool.label)
        let value = isSelected ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected")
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
        .help(isShape ? L10n.text("EditorShapeHelp") : tool.label)
        .accessibilityLabel(label)
        .accessibilityValue(value)
        .accessibilityAddTraits(isSelected ? .isSelected : [])
        .accessibilityHint(isShape && (showsInspector || !isSelected) ? L10n.text("EditorChooseShape") : L10n.text("EditorShowOptions"))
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
        .accessibilityLabel(L10n.format("EditorShapeName", kind.label))
        .accessibilityValue(isCurrent ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
    }

    private var cropControls: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(viewModel.hasCropSelection
                ? L10n.text("EditorCropSelectionHelp")
                : L10n.text("EditorCropHelp"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            LabeledContent(L10n.text("EditorSelection")) {
                Text(cropSelectionText)
                    .monospacedDigit()
            }
            .accessibilityElement(children: .combine)

            Button(action: applyCrop) {
                Label(L10n.text("EditorApplyCrop"), systemImage: "crop")
            }
            .buttonStyle(.borderedProminent)
            .disabled(!viewModel.canApplyCrop)
            .help(L10n.text("EditorApplyCropHelp"))
            .accessibilityHint(L10n.text("EditorApplyCropHint"))

            Text(L10n.text("EditorCropNote"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            HStack(spacing: 8) {
                Button(L10n.text("EditorSelectAll")) {
                    viewModel.selectEntireImageForCrop()
                }
                .buttonStyle(.bordered)
                .help(L10n.text("EditorSelectWholeHelp"))
                .accessibilityLabel(L10n.text("EditorSelectWhole"))

                Button(L10n.text("EditorReset")) {
                    viewModel.clearCropSelection()
                }
                .buttonStyle(.bordered)
                .disabled(!viewModel.hasCropDraftChanges)
                .help(L10n.text("EditorResetCropHelp"))
                .accessibilityLabel(L10n.text("EditorResetCrop"))
            }
        }
    }

    private var cropSelectionText: String {
        guard let size = viewModel.cropSelectionPixelSize else { return L10n.text("EditorNoSelection") }
        return L10n.format("ShotToolsDimensions", Int(size.width), Int(size.height))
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
        asPercent: Bool = false
    ) -> some View {
        annotationSlider(
            label,
            value: value,
            range: range,
            displayValue: asPercent
                ? L10n.format("ShotToolsPercent", Int(value.wrappedValue.rounded()))
                : L10n.format("VidPrefPixels", Int(value.wrappedValue.rounded())),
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
            annotationSlider(L10n.text("StudioLabelZoom"), value: Binding(
                get: { viewModel.lensForInspector.zoom },
                set: { value in
                    var lens = viewModel.lensForInspector
                    lens.zoom = (value * 10).rounded() / 10
                    viewModel.updateLens(lens)
                }), range: MagnifyLens.zoomRange, step: 0.1,
                displayValue: String(format: "%.1f×", locale: Locale.current, viewModel.lensForInspector.zoom),
                onEditingChanged: viewModel.setAdjustingLens)
                .accessibilityHint(L10n.text("ShotToolsZoomHint"))
            annotationSlider(L10n.text("EditorLabelSize"), value: Binding(
                get: { viewModel.lensSizePercent },
                set: { viewModel.updateLens(viewModel.lensForInspector, sizePercent: $0) }),
                range: MagnifyLens.sizeRange, step: 1, displayValue: L10n.format("ShotToolsPercent", Int(viewModel.lensSizePercent.rounded())),
                onEditingChanged: viewModel.setAdjustingLens)
                .accessibilityHint(L10n.text("EditorLabelDiameterAsAPercentageOfTheShorter"))
            Text(L10n.text("EditorLabelDiameterAsAPercentageOfTheShorter"))
                .font(.caption).foregroundStyle(.secondary)
            Toggle(L10n.text("EditorLabelGlassOptics"), isOn: Binding(
                get: { viewModel.lensForInspector.glassOptics },
                set: { enabled in
                    var lens = viewModel.lensForInspector
                    lens.glassOptics = enabled
                    viewModel.updateLens(lens)
                }))
                .toggleStyle(.switch)
            Text(L10n.text("EditorLabelBendLightAndAddASubtleColor"))
                .font(.caption).foregroundStyle(.secondary)
            if viewModel.selectedLensPreviewFailed {
                Text(L10n.text("ShotToolsLensFailed")).font(.caption).foregroundStyle(.red)
            }
        }
    }

    private var spotlightControls: some View {
        VStack(alignment: .leading, spacing: 10) {
            segmentedPicker(L10n.text("EditorSpotlightShape"), selection: Binding(
                get: { viewModel.spotlightForInspector.shape },
                set: { shape in
                    var spotlight = viewModel.spotlightForInspector
                    spotlight.shape = shape
                    viewModel.updateSpotlight(spotlight)
                }), options: SpotlightShape.allCases, label: \.label)
            SwatchColorPicker(label: L10n.text("EditorSpotlightTint"), color: Binding(
                get: { viewModel.spotlightForInspector.tint },
                set: { tint in
                    var spotlight = viewModel.spotlightForInspector
                    spotlight.tint = tint
                    viewModel.updateSpotlight(spotlight)
                }), supportsOpacity: false)
            annotationSlider(L10n.text("EditorSpotlightOpacity"), value: Binding(
                get: { viewModel.spotlightForInspector.opacity },
                set: { value in
                    var spotlight = viewModel.spotlightForInspector
                    spotlight.opacity = (value * 100).rounded() / 100
                    viewModel.updateSpotlight(spotlight)
                }), range: 0...1, step: 0.01,
                displayValue: L10n.format("ShotToolsPercent", Int((viewModel.spotlightForInspector.opacity * 100).rounded())),
                onEditingChanged: viewModel.setAdjustingSpotlight)
            Toggle(L10n.text("EditorSpotlightIncludeBackground"), isOn: Binding(
                get: { viewModel.spotlightForInspector.includesBackground },
                set: { enabled in
                    var spotlight = viewModel.spotlightForInspector
                    spotlight.includesBackground = enabled
                    viewModel.updateSpotlight(spotlight)
                }))
                .toggleStyle(.switch)
            Text(L10n.text("EditorSpotlightOnlyOne"))
                .font(.caption).foregroundStyle(.secondary)
        }
    }

    private var startCapTitle: String {
        viewModel.inspectorShapeKind != nil ? L10n.text("ShotToolsEnds") : L10n.text("ShotToolsStart")
    }

    private var startCapAccessibilityLabel: String {
        viewModel.inspectorShapeKind != nil ? L10n.text("ShotToolsLineEnds") : L10n.text("ShotToolsLineStart")
    }

    private func shapeControls(for kind: ShapeKind) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.text("EditorShape"))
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
                        .accessibilityLabel(L10n.format("EditorShapeName", option.label))
                        .accessibilityValue(option == kind ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
                    }
                }
            }
            .accessibilityElement(children: .contain)
            .accessibilityLabel(L10n.text("EditorShape"))

            if kind == .rectangle {
                annotationSlider(
                    L10n.text("StudioLabelCornerRadius"),
                    value: Binding(
                        get: { viewModel.inspectorShapeParameters.cornerRadius },
                        set: { value in viewModel.updateShapeParameters { $0.cornerRadius = value.rounded() } }
                    ),
                    range: ShapeGeometry.cornerRadiusRange,
                    step: 1,
                    displayValue: L10n.format("VidPrefPixels", Int(viewModel.inspectorShapeParameters.cornerRadius)),
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
            }
            if kind == .star {
                annotationSlider(
                    L10n.text("ShotToolsPoints"),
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
                    L10n.text("ShotToolsPointiness"),
                    value: starPointinessBinding,
                    range: 0...1,
                    step: 0.01,
                    displayValue: L10n.format("ShotToolsPercent", Int((starPointinessBinding.wrappedValue * 100).rounded())),
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
            }
            if kind == .polygon {
                annotationSlider(
                    L10n.text("ShotToolsSides"),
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

    private func imageSlider(_ title: String, value: Binding<CGFloat>, range: ClosedRange<CGFloat> = 0...100,
                             percent: Bool = false) -> some View {
        let displayed = percent ? Binding<CGFloat>(
            get: { value.wrappedValue * 100 }, set: { value.wrappedValue = $0 / 100 }
        ) : value
        let amount = Int(displayed.wrappedValue.rounded())
        return annotationSlider(title, value: displayed, range: range, step: 1,
                                displayValue: percent ? L10n.format("ShotToolsPercent", amount) : L10n.format("VidPrefPixels", amount),
                                onEditingChanged: viewModel.setAdjustingSelectedPaint)
    }

    @ViewBuilder private var imageControls: some View {
        let style = $viewModel.imageAppearanceForInspector
        if !viewModel.isStyleDraft, viewModel.editableSelectionIndex != nil {
            Text(L10n.text("ShotImageHint"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        imageSlider(L10n.text("ShotImageOpacity"), value: style.opacity, percent: true)
        imageSlider(L10n.text("ShotImageRadius"), value: style.cornerRadius)
        Toggle(L10n.text("ShotImageShadow"), isOn: style.dropShadow.enabled)
        if style.wrappedValue.dropShadow.enabled {
            imageSlider(L10n.text("ShotImageBlur"), value: style.dropShadow.blur)
            imageSlider(L10n.text("ShotImageShadowOpacity"), value: style.dropShadow.opacity, percent: true)
            imageSlider(L10n.text("ShotImageOffsetX"), value: style.dropShadow.offsetX, range: -100...100)
            imageSlider(L10n.text("ShotImageOffsetY"), value: style.dropShadow.offsetY, range: -100...100)
        }
    }

    private var styleControls: some View {
        VStack(alignment: .leading, spacing: 10) {
            if inspectorTool == .image { imageControls }
            if inspectorTool == .magnify { lensControls }
            if inspectorTool == .spotlight { spotlightControls }
            if inspectorTool == .pointer {
                segmentedPicker(L10n.text("ShotToolsPointerStyle"), selection: pointerBinding(\.style), options: PointerAnnotationStyle.allCases, label: \.editorLabel)
                let range = viewModel.pointerSizeRange
                if range.lowerBound < range.upperBound {
                    pointerSlider(L10n.text("EditorLabelSize"), value: Binding(get: { viewModel.pointerSizeForInspector }, set: viewModel.setPointerSize),
                                  range: range)
                } else {
                    LabeledContent(L10n.text("EditorLabelSize"), value: L10n.format("VidPrefPixels", Int(range.lowerBound)))
                }
                SwatchColorPicker(label: L10n.text("StudioLabelFill"), color: pointerBinding(\.fill), supportsOpacity: true, allowsTransparent: true)
                pointerSlider(L10n.text("ShotToolsFillOpacity"), value: pointerColorOpacityBinding(\.fill), range: AnnotationColorOpacity.percentRange, asPercent: true)
                SwatchColorPicker(label: L10n.text("StudioLabelStroke"), color: pointerBinding(\.stroke), supportsOpacity: true, allowsTransparent: true)
                pointerSlider(L10n.text("ShotToolsStrokeOpacity"), value: pointerColorOpacityBinding(\.stroke), range: AnnotationColorOpacity.percentRange, asPercent: true)
                pointerSlider(L10n.text("ShotToolsStrokeWidth"), value: pointerBinding(\.strokeWidth), range: 0...20)

                Toggle(L10n.text("EditorLabelDropShadow"), isOn: pointerBinding(\.shadow.enabled))
                if viewModel.isStyleDraft {
                    Text(L10n.text("ShotToolsPointerScale")).font(.caption).foregroundStyle(.secondary)
                }
                if !viewModel.isStyleDraft && viewModel.selectedTool == .pointer {
                    Button(L10n.text("EditorLabelPlacePointerAtCenter")) { viewModel.placePointerAtCenter() }
                        .accessibilityHint(L10n.text("EditorLabelAddsAPointerAtTheCenterAnd"))
                }
            }
            if viewModel.showsArrowStyleControl {
                segmentedPicker(L10n.text("EditorArrow"), selection: arrowPresetBinding, options: ArrowPreset.allCases, label: \.editorLabel)
            }

            if let shapeKind = viewModel.inspectorShapeKind {
                shapeControls(for: shapeKind)
            }

            // Stroked shapes show their color beside the stroke width below; text shows it with its font.
            if let primaryColorLabel, !viewModel.showsLineWidthControl, !viewModel.showsTextStyleControls {
                SwatchColorPicker(label: primaryColorLabel, color: primaryColorBinding, supportsOpacity: true)
            }

            if showsNumberTextColorPicker {
                SwatchColorPicker(label: L10n.text("EditorText"), color: numberTextColorBinding, supportsOpacity: true)
            }

            // Text: what it says, its shape, its look, its type, then the details.
            if viewModel.showsTextStyleControls {
                if !viewModel.isStyleDraft && viewModel.selectedTool.toolbarTool == .text {
                    if viewModel.selectedTextAnnotation == nil && !viewModel.isEditingText {
                        Button(L10n.text("ShotToolsAddCenter"), action: viewModel.beginTextAtCenter)
                    }
                    let indices = viewModel.annotations.indices.filter { viewModel.annotations[$0].tool.toolbarTool == .text }
                    if !indices.isEmpty && !viewModel.isEditingText {
                        Menu(L10n.text("ShotToolsSelectText")) {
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
                        .accessibilityLabel(L10n.text("ShotToolsAnnotationText"))
                    Button(L10n.text("ShotToolsApplyText")) { viewModel.updateSelectedText(selectedTextDraft) }
                        .disabled(selectedTextDraft == annotation.text)
                }
                if let error = viewModel.calloutError {
                    Text(error).font(.caption).foregroundStyle(.red)
                        .accessibilityLabel(L10n.format("ShotToolsAnnotationError", error))
                }
                VStack(alignment: .leading, spacing: 6) {
                    Text(L10n.text("EditorCallout"))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    Picker(L10n.text("EditorCallout"), selection: Binding(get: { viewModel.inspectorCalloutShape }, set: viewModel.setCalloutShape)) {
                        Image(systemName: "textformat").accessibilityLabel(L10n.text("EditorLabelNone")).help(L10n.text("EditorLabelNoCallout"))
                            .tag(nil as CalloutShape?)
                        ForEach(CalloutShape.allCases, id: \.self) { shape in
                            Image(systemName: shape.symbolName).accessibilityLabel(shape.editorLabel).help(shape.editorLabel)
                                .tag(Optional(shape))
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .accessibilityHint(L10n.text("ShotToolsChangeCallout"))
                }
                VStack(alignment: .leading, spacing: 6) {
                    HStack {
                        Text(L10n.text("EditorLabelStyle"))
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        Spacer()
                        if viewModel.textBoxStyleForInspector().preset == .custom {
                            Text(L10n.text("EditorCustom"))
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
                            .help(preset.editorLabel)
                            .accessibilityLabel(preset.editorLabel)
                            .accessibilityValue(selected ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
                        }
                    }
                }

                HStack {
                    Text(L10n.text("EditorLabelFont")).accessibilityHidden(true)
                    InspectorMenuPicker(label: L10n.text("EditorLabelFont"), selection: textFontFamilyBinding, value: textFontFamilyBinding.wrappedValue) {
                        ForEach(viewModel.availableTextFontFamilies, id: \.self) { family in
                            Text(family).tag(family)
                        }
                    }
                }

                annotationSlider(
                    L10n.text("EditorLabelSize"),
                    value: textFontSizeBinding,
                    range: ScreenshotEditorViewModel.textFontSizeRange,
                    displayValue: L10n.format("ShotToolsPointSize", Int(textFontSizeBinding.wrappedValue)),
                    onEditingChanged: handleTextSliderEditing
                )

                HStack(spacing: 8) {
                    TextStyleToggleButton(title: L10n.text("ShotToolsBold"), systemImage: "bold", isOn: textBoldBinding)
                    TextStyleToggleButton(title: L10n.text("ShotToolsItalic"), systemImage: "italic", isOn: textItalicBinding)
                    TextStyleToggleButton(title: L10n.text("ShotToolsUnderline"), systemImage: "underline", isOn: textUnderlineBinding)
                }

                SwatchColorPicker(label: L10n.text("ShotToolsTextColor"), color: primaryColorBinding, supportsOpacity: true)
                if viewModel.hasToolStyles && viewModel.editableSelectionIndex == nil {
                    textDefaultControls
                }

                DisclosureGroup(L10n.text("ShotToolsFillOutline"), isExpanded: $isTextBoxDetailsExpanded) {
                    VStack(alignment: .leading, spacing: 10) {
                        SwatchColorPicker(
                            label: L10n.text("StudioLabelFill"),
                            color: textBoxBackgroundBinding,
                            supportsOpacity: true,
                            allowsTransparent: true
                        )
                        opacitySlider(
                            L10n.text("ShotToolsFillOpacity"),
                            value: textBoxBackgroundOpacityBinding,
                            onEditingChanged: handleTextSliderEditing
                        )
                        SwatchColorPicker(
                            label: L10n.text("ShotToolsOutline"),
                            color: textBoxBorderColorBinding,
                            supportsOpacity: true,
                            allowsTransparent: true
                        )
                        annotationSlider(
                            L10n.text("ShotToolsOutlineWidth"),
                            value: textBoxBorderWidthBinding,
                            range: TextBoxStyle.borderWidthRange,
                            displayValue: L10n.format("VidPrefPixels", Int(textBoxBorderWidthBinding.wrappedValue)),
                            onEditingChanged: handleTextSliderEditing
                        )
                        annotationSlider(
                            L10n.text("EditorLabelPadding"),
                            value: textBoxPaddingBinding,
                            range: TextBoxStyle.paddingRange,
                            displayValue: L10n.format("VidPrefPixels", Int(textBoxPaddingBinding.wrappedValue)),
                            onEditingChanged: handleTextSliderEditing
                        )
                        if viewModel.inspectorCalloutShape == nil || viewModel.inspectorCalloutShape == .rectangle {
                            annotationSlider(
                                L10n.text("StudioLabelCornerRadius"),
                                value: textBoxCornerRadiusBinding,
                                range: TextBoxStyle.cornerRadiusRange,
                                displayValue: L10n.format("VidPrefPixels", Int(textBoxCornerRadiusBinding.wrappedValue)),
                                onEditingChanged: handleTextSliderEditing
                            )
                        }
                        if inspectorTool == .callout {
                            annotationSlider(
                                L10n.text("ShotToolsPointerSize"),
                                value: Binding(get: { viewModel.calloutPointerWidthForInspector }, set: viewModel.updateCalloutPointerWidth),
                                range: viewModel.isStyleDraft ? 1...120 : 0...120,
                                displayValue: L10n.format("VidPrefPixels", Int(viewModel.calloutPointerWidthForInspector)),
                                onEditingChanged: handleTextSliderEditing
                            )
                            if viewModel.hasToolStyles && viewModel.editableSelectionIndex == nil {
                                Toggle(L10n.text("EditorLabelAutomaticPointerSize"), isOn: Binding(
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
                        viewModel.showsOutlineControls ? L10n.text("ShotToolsFillOpacity") : L10n.text("ShotToolsStrokeOpacity"),
                        value: primaryFillOpacityBinding,
                        onEditingChanged: viewModel.setAdjustingSelectedPaint
                    )
                }
            }

            if viewModel.showsLineWidthControl {
                annotationSlider(
                    viewModel.showsOutlineControls ? L10n.text("EditorLabelSize") : L10n.text("StudioLabelStroke"),
                    value: lineWidthBinding,
                    range: AnnotationStrokeMath.widthRange,
                    displayValue: L10n.format("VidPrefPixels", Int(lineWidthBinding.wrappedValue)),
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
            }

            if viewModel.showsOutlineControls {
                SwatchColorPicker(label: L10n.text("ShotToolsStrokeColor"), color: outlineColorBinding, supportsOpacity: true)

                annotationSlider(
                    L10n.text("StudioLabelStroke"),
                    value: outlineWidthBinding,
                    range: 0...20,
                    displayValue: outlineWidthBinding.wrappedValue > 0 ? L10n.format("VidPrefPixels", Int(outlineWidthBinding.wrappedValue)) : L10n.text("EditorLabelNone"),
                    onEditingChanged: viewModel.setAdjustingSelectedLineWidth
                )
            }

            if viewModel.showsStrokeAlignmentControl {
                segmentedPicker(
                    L10n.text("ShotToolsStrokePosition"),
                    selection: strokeAlignmentBinding,
                    options: StrokeAlignment.allCases,
                    label: \.editorLabel
                )
            }

            if showsFillColorPicker {
                SwatchColorPicker(label: L10n.text("StudioLabelFill"), color: fillColorBinding,
                                  gradient: Binding(get: { viewModel.inspectorFillGradient }, set: viewModel.setFillGradient),
                                  onGradientEditing: viewModel.setAdjustingSelectedPaint, allowsTransparent: true)
                opacitySlider(
                    L10n.text("ShotToolsFillOpacity"),
                    value: shapeFillOpacityBinding,
                    onEditingChanged: viewModel.setAdjustingSelectedPaint
                )
            }

            if inspectorTool == .number {
                opacitySlider(
                    L10n.text("ShotToolsBadgeOpacity"),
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
                    label: \.editorLabel
                )
            }

            if viewModel.showsEndCapControl {
                segmentedPicker(
                    L10n.text("ShotToolsEnd"),
                    accessibilityLabel: L10n.text("ShotToolsLineEnd"),
                    selection: endCapBinding,
                    options: StrokeCap.allCases,
                    label: \.editorLabel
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
                        Text(L10n.text("EditorLabelAdvanced"))
                        Spacer()
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(L10n.text("EditorLabelAdvanced"))
                .accessibilityValue(isStrokeAdvancedExpanded ? L10n.text("SettingsExpanded") : L10n.text("SettingsCollapsed"))

                if isStrokeAdvancedExpanded {
                    VStack(alignment: .leading, spacing: 8) {
                        if viewModel.showsArrowStyleControl {
                            arrowSlider(L10n.text("ShotToolsArc"), \.bend, in: ArrowShapeOptions.bendRange)
                            arrowSlider(L10n.text("ShotToolsStartWidth"), \.startWidthScale, in: ArrowShapeOptions.widthScaleRange)
                            arrowSlider(L10n.text("ShotToolsEndWidth"), \.endWidthScale, in: ArrowShapeOptions.widthScaleRange)
                            arrowSlider(L10n.text("ShotToolsHeadSize"), \.headScale, in: ArrowShapeOptions.headScaleRange)
                        }
                        segmentedPicker(L10n.text("ShotToolsCorners"), selection: lineJoinBinding, options: StrokeJoin.allCases, label: \.editorLabel)
                    }
                }
            }

            if viewModel.showsNumberSizeControl {
                Picker(L10n.text("ShotToolsNumberSize"), selection: numberSizeBinding) {
                    ForEach([20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 125, 150, 175, 200], id: \.self) { percent in
                        Text(L10n.format("ShotToolsPercent", percent)).tag(CGFloat(percent) / 100)
                    }
                }
            }

            if viewModel.showsRedactionStrengthControl {
                VStack(alignment: .leading, spacing: 6) {
                    Picker(L10n.text("EditorLabelRedactionStyle"), selection: Binding(get: { viewModel.redactMode }, set: viewModel.setRedactMode)) {
                        ForEach(ScreenshotEditorViewModel.RedactMode.allCases, id: \.self) { mode in
                            Text(mode.editorLabel).tag(mode)
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    if viewModel.redactMode != .solid {
                        Picker(L10n.text("EditorLabelStrength"), selection: redactionStrengthBinding) {
                            ForEach(RedactionStrength.allCases.filter { $0 != .solid }) { strength in
                                Text(strength.editorLabel).tag(strength)
                            }
                        }
                        .pickerStyle(.segmented)
                        .labelsHidden()
                        .controlSize(.small)
                    }
                    Text(viewModel.redactMode == .solid ? L10n.text("ShotToolsSolidAdvice")
                         : L10n.text("ShotToolsBlurAdvice"))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }

            if viewModel.showsRotationControl, let rotationDegrees = viewModel.selectedAnnotationRotationDegrees() {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(spacing: 8) {
                        Text(L10n.text("EditorLabelRotation"))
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
                        .help(L10n.text("ShotToolsResetRotation"))
                        .accessibilityLabel(L10n.text("ShotToolsResetRotation"))
                    }
                    Slider(value: rotationBinding, in: -180...180, onEditingChanged: { isEditing in
                        if isEditing {
                            viewModel.beginSelectedAnnotationRotationEdit()
                        }
                    })
                    .accessibilityLabel(L10n.text("EditorLabelRotation"))
                    .accessibilityValue(L10n.format("ShotToolsDegrees", Int(rotationDegrees.rounded())))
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
        Toggle(L10n.text("EditorLabelAutomaticTextColor"), isOn: Binding(
            get: { viewModel.usesAutomaticTextColor },
            set: { automatic in
                if automatic { viewModel.useAutomaticTextColor() }
                else { viewModel.updateTextColor(viewModel.defaultTextAppearance.textColor) }
            }
        ))
        .help(L10n.text("ShotToolsAccentHelp"))
        SwatchColorPicker(label: L10n.text("ShotToolsPresetAccent"), color: Binding(get: { viewModel.selectedColor }, set: viewModel.setTextAccent),
                          supportsOpacity: true)
        Button(L10n.text("ShotToolsResetBox"), action: viewModel.resetTextAppearance)
            .controlSize(.small)
    }

    private var calloutPositionDescription: String {
        guard let callout = viewModel.selectedCallout, let tip = callout.points.first else { return "" }
        let size = viewModel.imagePixelSize
        return L10n.format("ShotToolsCalloutPosition", Int((callout.rect.width * size.width).rounded()),
                           Int((tip.x * size.width).rounded()), Int((tip.y * size.height).rounded()))
    }

    private var calloutPositionControls: some View {
        DisclosureGroup(L10n.text("ShotToolsPositionSize")) {
            Text(calloutPositionDescription)
                .font(.caption.monospacedDigit())
                .foregroundStyle(.secondary)
            HStack {
                calloutAdjustment(L10n.text("EditorMoveLeft"), symbol: "arrow.left") { viewModel.adjustCallout(bodyX: -1) }
                calloutAdjustment(L10n.text("EditorMoveRight"), symbol: "arrow.right") { viewModel.adjustCallout(bodyX: 1) }
                calloutAdjustment(L10n.text("EditorMoveUp"), symbol: "arrow.up") { viewModel.adjustCallout(bodyY: -1) }
                calloutAdjustment(L10n.text("EditorMoveDown"), symbol: "arrow.down") { viewModel.adjustCallout(bodyY: 1) }
            }
            HStack {
                Button(L10n.text("ShotToolsNarrower")) { viewModel.adjustCallout(width: -1) }
                Button(L10n.text("ShotToolsWider")) { viewModel.adjustCallout(width: 1) }
            }
            .accessibilityLabel(L10n.text("ShotToolsCalloutWidth"))
            HStack {
                calloutAdjustment(L10n.text("ShotToolsPointerLeft"), symbol: "arrow.left") { viewModel.adjustCallout(tipX: -1) }
                calloutAdjustment(L10n.text("ShotToolsPointerRight"), symbol: "arrow.right") { viewModel.adjustCallout(tipX: 1) }
                calloutAdjustment(L10n.text("ShotToolsPointerUp"), symbol: "arrow.up") { viewModel.adjustCallout(tipY: -1) }
                calloutAdjustment(L10n.text("ShotToolsPointerDown"), symbol: "arrow.down") { viewModel.adjustCallout(tipY: 1) }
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
            Picker(L10n.text("EditorLabelStyle"), selection: Binding(
                get: { viewModel.backgroundStyleSelection },
                set: { viewModel.setBackgroundStyle($0) }
            )) {
                Text(L10n.text("EditorLabelNone")).tag(ExportBackgroundStyle.transparent)
                Text(L10n.text("EditorLabelSolid")).tag(ExportBackgroundStyle.solid)
                Text(L10n.text("EditorLabelGradient")).tag(ExportBackgroundStyle.gradient)
                Text(viewModel.isStyleDraft ? L10n.text("EditorKeepBackdrop") : L10n.text("StudioLabelImage")).tag(ExportBackgroundStyle.wallpaper)
            }
            .pickerStyle(.menu)
            .accessibilityLabel(L10n.text("EditorLabelBackgroundStyle"))

            if viewModel.isStyleDraft && viewModel.backgroundStyleSelection == .wallpaper {
                Text(L10n.text("ShotToolsKeepBackdrop"))
                    .font(.caption).foregroundStyle(.secondary)
            } else if viewModel.backgroundStyleSelection == .wallpaper {
                BackgroundGallery(
                    selectedFileName: viewModel.backgroundStyle == .wallpaper ? "\(viewModel.selectedBackgroundPresetID).jpg" : nil,
                    onSelect: { viewModel.applyGalleryBackground($0) },
                    onChooseCustomImage: { viewModel.chooseWallpaperBackground() }
                )
                if viewModel.wallpaperImage != nil {
                    HStack {
                        Button(L10n.text("EditorLabelRemove")) {
                            viewModel.clearWallpaperBackground()
                        }
                        .buttonStyle(.link)
                    }
                }
            } else if viewModel.backgroundStyleSelection != .transparent {
                backgroundPresetSection(
                    viewModel.backgroundStyle == .solid ? L10n.text("EditorLabelSolid") : L10n.text("EditorLabelGradient"),
                    presets: viewModel.backgroundStyle == .solid ? solidBackgroundPresets : gradientBackgroundPresets
                )
                SwatchColorPicker(label: L10n.text("ShotToolsColor"), color: $viewModel.backgroundColor, supportsOpacity: true)
                if viewModel.backgroundStyle == .gradient {
                    SwatchColorPicker(label: L10n.text("ShotToolsColor2"), color: $viewModel.backgroundSecondaryColor, supportsOpacity: true)
                    VStack(alignment: .leading, spacing: 4) {
                        Text(L10n.format("ShotToolsDirectionValue", Int(viewModel.gradientDirectionDegrees)))
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        EditorStepSlider(value: $viewModel.gradientDirectionDegrees, range: 0...360, step: 1)
                            .accessibilityLabel(L10n.text("EditorLabelGradientDirection"))
                            .accessibilityValue(L10n.format("ShotToolsDegrees", Int(viewModel.gradientDirectionDegrees)))
                            .accessibilityHint(L10n.text("ShotToolsDirectionHelp"))
                    }
                }
            }

            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.format("ShotToolsPaddingValue", Int(viewModel.canvasPadding)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                EditorStepSlider(value: $viewModel.canvasPadding, range: 0...160, step: 2)
                    .accessibilityLabel(L10n.text("EditorLabelPadding"))
                    .accessibilityValue(L10n.format("ShotToolsPixelValue", Int(viewModel.canvasPadding)))
            }

            Toggle(L10n.text("EditorLabelExpandCanvasToFitAnnotations"), isOn: Binding(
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
            .help(L10n.text("ShotToolsExpandHelp"))
            .accessibilityHint(viewModel.appliedCropPixelRect != nil
                ? L10n.text("ShotToolsExpandDisabled")
                : L10n.text("ShotToolsExpandHint"))

            if viewModel.appliedCropPixelRect != nil {
                Text(L10n.text("ShotToolsExpandDisabled"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityHidden(true)
            }

            Picker(L10n.text("EditorLabelFrame"), selection: $viewModel.exportFramePreset) {
                ForEach(ExportFramePreset.allCases) { preset in
                    Text(preset == .original ? L10n.text("ShotToolsOriginal") : preset.label).tag(preset)
                }
            }
            .accessibilityHint(L10n.text("ShotToolsFrameHint"))

            ExportAlignmentGrid(
                horizontalAlignment: $viewModel.horizontalExportAlignment,
                verticalAlignment: $viewModel.verticalExportAlignment
            )

            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.format("ShotToolsCornersValue", Int(viewModel.canvasCornerRadius)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                EditorStepSlider(value: $viewModel.canvasCornerRadius, range: 0...60, step: 1)
                    .accessibilityLabel(L10n.text("ShotToolsImageCorners"))
                    .accessibilityValue(L10n.format("ShotToolsPixelValue", Int(viewModel.canvasCornerRadius)))
            }

            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.format("ShotToolsShadowValue", Int(viewModel.canvasShadowRadius)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                EditorStepSlider(value: $viewModel.canvasShadowRadius, range: 0...40, step: 1)
                    .accessibilityLabel(L10n.text("EditorLabelShadow"))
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
                    .help(preset.editorLabel)
                    .accessibilityLabel(L10n.format("ShotToolsBackgroundName", preset.editorLabel))
                    .accessibilityValue(viewModel.selectedBackgroundPresetID == preset.id ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))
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
                .help(L10n.text("EditorResolutionHelp"))
                .accessibilityLabel(L10n.text("EditorResolution"))
                .accessibilityValue(L10n.format("EditorResolutionValue", outputResolution, viewModel.saveScale))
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
            .help(L10n.text("EditorZoomOutHelp"))
            .accessibilityLabel(L10n.text("EditorZoomOut"))

            Menu {
                ForEach(ScreenshotEditorZoomMath.presets, id: \.self) { preset in
                    Button {
                        setZoom(preset)
                    } label: {
                        if abs(zoomScale - preset) < 0.001 {
                            Label(L10n.format("ShotToolsPercent", Int(preset * 100)), systemImage: "checkmark")
                        } else {
                            Text(L10n.format("ShotToolsPercent", Int(preset * 100)))
                        }
                    }
                }
            } label: {
                Text(L10n.format("ShotToolsPercent", Int((zoomScale * 100).rounded())))
                    .monospacedDigit()
                    .frame(minWidth: 42)
            }
            .menuStyle(.borderlessButton)
            .accessibilityLabel(L10n.text("EditorCanvasZoom"))
            .accessibilityValue(L10n.format("EditorPercent", Int((zoomScale * 100).rounded())))

            Button(action: zoomIn) {
                Image(systemName: "plus.magnifyingglass")
            }
            .buttonStyle(.borderless)
            .disabled(zoomScale >= ScreenshotEditorZoomMath.maximumScale)
            .help(L10n.text("EditorZoomInHelp"))
            .accessibilityLabel(L10n.text("EditorZoomIn"))

            Button(action: fitZoom) {
                Label(L10n.text("EditorFit"), systemImage: "arrow.down.right.and.arrow.up.left")
            }
            .controlSize(.small)
            .help(L10n.text("EditorFitHelp"))
            .accessibilityLabel(L10n.text("EditorFitCanvas"))

            Button(action: nativeSizeZoom) {
                HStack(spacing: 4) {
                    if nativeSizeSelected {
                        Image(systemName: "checkmark")
                    }
                    Text("1:1")
                }
            }
            .controlSize(.small)
            .help(L10n.text("EditorActualSizeHelp"))
            .accessibilityLabel(L10n.text("EditorActualSize"))
            .accessibilityValue(nativeSizeSelected ? L10n.text("EditorSelected") : L10n.text("EditorNotSelected"))

            Spacer()
        }
    }

    private var scalePopover: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(L10n.text("EditorImageScaleTitle"))
                .font(.headline)

            scaleSliderRow

            if let outputResolution = viewModel.outputResolutionText {
                Text(L10n.format("EditorOutput", outputResolution))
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
                .accessibilityLabel(L10n.text("EditorImageScale"))
                .accessibilityValue(L10n.format("EditorPercent", viewModel.saveScale))

            Text(L10n.format("ShotToolsPercent", viewModel.saveScale))
                .font(.caption.monospacedDigit())
                .frame(minWidth: 36, alignment: .trailing)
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
            Text(L10n.text("EditorExport"))
                .font(.headline)

            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.text("EditorFormat"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .accessibilityHidden(true)
                Picker(L10n.text("EditorFormat"), selection: $viewModel.saveFormat) {
                    ForEach(ImageFormat.allCases, id: \.self) { format in
                        Text(format.label).tag(format)
                    }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
            }

            VStack(alignment: .leading, spacing: 4) {
                Text(L10n.text("EditorScale"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                scaleSliderRow
            }

            if let outputResolution = viewModel.outputResolutionText {
                Text(L10n.format("EditorOutput", outputResolution))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }

            if viewModel.saveFormat == .jpeg || viewModel.saveFormat == .webp {
                VStack(alignment: .leading, spacing: 4) {
                    Text(L10n.format("EditorQualityValue", viewModel.saveFormat.label, Int(viewModel.saveJpegQuality * 100)))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    EditorStepSlider(value: $viewModel.saveJpegQuality, range: 0.1...1.0, step: 0.05)
                        .accessibilityLabel(L10n.format("EditorQuality", viewModel.saveFormat.label))
                        .accessibilityValue(L10n.format("EditorPercent", Int(viewModel.saveJpegQuality * 100)))
                }
            }

            HStack {
                Spacer()
                Button(L10n.text("EditorCancel")) { activePopover = nil }
                Button(L10n.text("EditorContinue")) {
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
            AccessibilityAnnouncementService.shared.announce(L10n.text("ShotToolsCropRemoved"), priority: .medium)
        } else if let croppedSize {
            AccessibilityAnnouncementService.shared.announce(
                L10n.format("ShotToolsCropped", Int(croppedSize.width), Int(croppedSize.height)),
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
                SaveService.shared.showError(L10n.text("EditorSaveFolder"))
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
            SaveService.shared.showError(L10n.text("EditorSaveLocation"))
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
                    SaveService.shared.showError(L10n.format("EditorSaveCopyFailed", error.localizedDescription))
                    return
                }
            } else if viewModel.save(to: url) == nil {
                SaveService.shared.showError(L10n.text("EditorSaveFailed"))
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
        panel.title = L10n.text("EditorSaveTitle")
        panel.message = viewModel.replacementSaves.protectsInputs
            ? L10n.text("EditorSaveCopyMessage")
            : L10n.text("EditorSaveMessage")
        panel.nameFieldLabel = L10n.text("EditorFilename")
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
            SaveService.shared.showError(L10n.format("EditorDeleteFailed", imageURL.lastPathComponent, error.localizedDescription))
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
