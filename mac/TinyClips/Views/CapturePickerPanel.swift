import AppKit
import SwiftUI

// MARK: - Capture Picker Mode

enum CapturePickerMode {
    case region
    case screen
    case window
    case windowArea
    case scrolling

    func shouldFreezeBeforeSelection(isRegionShortcut: Bool, hasCountdown: Bool, freezeAfterCountdown: Bool) -> Bool {
        guard hasCountdown else { return self == .region && isRegionShortcut }
        return freezeAfterCountdown && (self == .region || self == .screen || self == .windowArea)
    }
}

enum ScreenshotEditorCapture {
    case replace, add
}

@MainActor
private final class CapturePickerState: ObservableObject {
    @Published var countdownEnabled: Bool
    @Published var countdownDuration: Int
    @Published var freezeBeforeSelecting: Bool
    @Published var videoTimeLimitMinutes: Int
    var editorCapture: ScreenshotEditorCapture?

    init(countdownEnabled: Bool, countdownDuration: Int, freezeBeforeSelecting: Bool, videoTimeLimitMinutes: Int) {
        self.countdownEnabled = countdownEnabled
        self.countdownDuration = countdownDuration
        self.freezeBeforeSelecting = freezeBeforeSelecting
        self.videoTimeLimitMinutes = videoTimeLimitMinutes
    }
}

// MARK: - Floating capture bars

/// Where the user dragged a floating panel: its frame and the display it was on at the time, so
/// the same spot can be found again after the displays change.
struct FloatingPanelPosition: Equatable {
    var frame: NSRect
    var displayID: CGDirectDisplayID?
    var visibleFrame: NSRect
}

/// Placement for floating capture panels that keeps a dragged spot for the app session and keeps
/// panels fully visible when a display is rescaled, resized, rearranged, or disconnected.
enum FloatingPanelPlacement {
    struct Display: Equatable {
        var id: CGDirectDisplayID?
        var frame: NSRect
        var visibleFrame: NSRect
    }

    /// Where a panel goes when the user has not dragged it, or its display is gone.
    enum DefaultPosition {
        /// Centered, 60 pt below the top of the screen.
        case screenTop
        /// Centered, 60 pt below the top of the visible frame.
        case visibleTop
        /// Centered, 32 pt above the bottom of the visible frame.
        case visibleBottom
    }

    @MainActor static func display(for screen: NSScreen) -> Display {
        Display(
            id: screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID,
            frame: screen.frame,
            visibleFrame: screen.visibleFrame
        )
    }

    @MainActor static var currentDisplays: [Display] { NSScreen.screens.map { display(for: $0) } }

    /// A dragged frame, against the display it covers most or else the nearest one.
    static func position(of frame: NSRect, in displays: [Display]) -> FloatingPanelPosition? {
        let covering = displays.max { area(frame.intersection($0.frame)) < area(frame.intersection($1.frame)) }
        let display: Display?
        if let covering, area(frame.intersection(covering.frame)) > 0 {
            display = covering
        } else {
            let center = NSPoint(x: frame.midX, y: frame.midY)
            display = displays.min { distance(from: center, to: $0.frame) < distance(from: center, to: $1.frame) }
        }
        guard let display else { return nil }
        return FloatingPanelPosition(frame: frame, displayID: display.id, visibleFrame: display.visibleFrame)
    }

    /// The display a saved spot belongs on now: the same display, or one with the same visible frame.
    static func display(for saved: FloatingPanelPosition, in displays: [Display]) -> Display? {
        if let id = saved.displayID, let match = displays.first(where: { $0.id == id }) {
            return match
        }
        return displays.first { $0.visibleFrame == saved.visibleFrame }
    }

    /// The origin for a panel of `size`. A saved spot keeps each edge's share of the free space on
    /// its display, so a panel left at an edge or centered stays there after a resolution, scale,
    /// or size change. Without one, or when its display is gone, the default spot on `fallback`.
    static func origin(
        for saved: FloatingPanelPosition?,
        size: NSSize,
        displays: [Display],
        fallback: Display?,
        default defaultPosition: DefaultPosition
    ) -> NSPoint? {
        if let saved, let display = Self.display(for: saved, in: displays) {
            let work = display.visibleFrame
            let old = saved.visibleFrame
            let preferred = NSPoint(
                x: work.minX + mapped(saved.frame.minX - old.minX, oldTravel: old.width - saved.frame.width,
                                      newTravel: work.width - size.width),
                y: work.minY + mapped(saved.frame.minY - old.minY, oldTravel: old.height - saved.frame.height,
                                      newTravel: work.height - size.height)
            )
            return CaptureBarPanel.fittingOrigin(preferred, size: size, in: work)
        }
        guard let display = fallback ?? displays.first else { return nil }
        let preferred: NSPoint
        switch defaultPosition {
        case .screenTop:
            preferred = NSPoint(x: display.frame.midX - size.width / 2, y: display.frame.maxY - size.height - 60)
        case .visibleTop:
            preferred = NSPoint(x: display.visibleFrame.midX - size.width / 2,
                                y: display.visibleFrame.maxY - size.height - 60)
        case .visibleBottom:
            preferred = NSPoint(x: display.visibleFrame.midX - size.width / 2, y: display.visibleFrame.minY + 32)
        }
        return CaptureBarPanel.fittingOrigin(preferred, size: size, in: display.visibleFrame)
    }

    private static func mapped(_ offset: CGFloat, oldTravel: CGFloat, newTravel: CGFloat) -> CGFloat {
        guard newTravel > 0 else { return 0 }
        guard oldTravel > 0, oldTravel != newTravel else { return min(max(offset, 0), newTravel) }
        return min(max(offset / oldTravel, 0), 1) * newTravel
    }

    private static func area(_ rect: NSRect) -> CGFloat {
        rect.isNull || rect.isEmpty ? 0 : rect.width * rect.height
    }

    private static func distance(from point: NSPoint, to rect: NSRect) -> CGFloat {
        let dx = max(rect.minX - point.x, 0, point.x - rect.maxX)
        let dy = max(rect.minY - point.y, 0, point.y - rect.maxY)
        return dx * dx + dy * dy
    }
}

@MainActor
class CaptureBarPanel: NSPanel {
    private var lastObservedOrigin: NSPoint?
    private var userPosition: FloatingPanelPosition?
    private var requestedPosition: FloatingPanelPosition?
    private var observesDisplayChanges = false

    /// Where the panel goes when it has no saved spot.
    var defaultPosition: FloatingPanelPlacement.DefaultPosition = .screenTop
    /// Use the display under the pointer, not the main display, for the default spot.
    var prefersDisplayUnderPointer = false
    /// Called after the panel refit itself to changed displays, so callers can make room again.
    var onDisplaysChanged: (() -> Void)?

    // Leave each bar where the app put it until the user moves it. Placement, recovery after a
    // display change, and making room for other panels never count as the user's position.
    var movedPosition: FloatingPanelPosition? { userPosition }

    func place(at position: FloatingPanelPosition?) {
        requestedPosition = position
        userPosition = nil
        applyPlacement(position)
        observeDisplayChanges()
    }

    /// Moves the panel for the app, such as to clear another panel. This is not a drag.
    func moveAutomatically(to origin: NSPoint) {
        // Ignore move notifications during setFrameOrigin, even if AppKit adjusts the origin.
        lastObservedOrigin = nil
        setFrameOrigin(origin)
        lastObservedOrigin = frame.origin
    }

    /// Records the current frame as the user's; for moves made with the keyboard or after a drag.
    func noteUserMove() {
        lastObservedOrigin = frame.origin
        if let position = FloatingPanelPlacement.position(of: frame, in: FloatingPanelPlacement.currentDisplays) {
            userPosition = position
        }
    }

    private func applyPlacement(_ position: FloatingPanelPosition?) {
        let displays = FloatingPanelPlacement.currentDisplays
        let underPointer = NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) })
        let fallbackScreen = (prefersDisplayUnderPointer ? underPointer : nil) ?? NSScreen.main
        guard let origin = FloatingPanelPlacement.origin(
            for: position,
            size: frame.size,
            displays: displays,
            fallback: fallbackScreen.map { FloatingPanelPlacement.display(for: $0) },
            default: defaultPosition
        ) else { return }
        moveAutomatically(to: origin)
    }

    private func observeDisplayChanges() {
        guard !observesDisplayChanges else { return }
        observesDisplayChanges = true
        NotificationCenter.default.addObserver(
            self, selector: #selector(screenParametersChanged(_:)),
            name: NSApplication.didChangeScreenParametersNotification, object: nil
        )
        NotificationCenter.default.addObserver(
            self, selector: #selector(panelDidMove(_:)), name: NSWindow.didMoveNotification, object: self
        )
    }

    @objc private func panelDidMove(_ notification: Notification) {
        guard let lastObservedOrigin, frame.origin != lastObservedOrigin else { return }
        self.lastObservedOrigin = frame.origin
        // Remember a drag as it happens, so a display change later in the take cannot lose it.
        // Only a move with the mouse down counts; macOS relocating a window off a removed display
        // does not.
        guard NSEvent.pressedMouseButtons & 1 != 0 else { return }
        noteUserMove()
    }

    @objc private func screenParametersChanged(_ notification: Notification) {
        guard isVisible, lastObservedOrigin != nil else { return }
        applyPlacement(userPosition ?? requestedPosition)
        onDisplaysChanged?()
    }

    nonisolated static func fittingOrigin(_ origin: NSPoint, size: NSSize, in work: NSRect) -> NSPoint {
        NSPoint(x: max(work.minX, min(origin.x, work.maxX - size.width)),
                y: max(work.minY, min(origin.y, work.maxY - size.height)))
    }
}

struct CaptureBarChrome: ViewModifier {
    @Environment(\.colorScheme) private var colorScheme

    func body(content: Content) -> some View {
        content
            .padding(.leading, 34)
            .padding(.trailing, 14)
            .padding(.vertical, 8)
            .overlay(alignment: .leading) {
                CapturePanelDragArea().frame(width: 32)
            }
            .background {
                RoundedRectangle(cornerRadius: 10)
                    .fill(colorScheme == .dark ? Color.black.opacity(0.8) : Color.white.opacity(0.9))
                    .shadow(color: .black.opacity(0.15), radius: 8, x: 0, y: 2)
                    .overlay {
                        RoundedRectangle(cornerRadius: 10)
                            .strokeBorder(.primary.opacity(0.15), lineWidth: 0.5)
                    }
                    .overlay { CapturePanelDragArea(showsGrip: false) }
            }
    }
}

struct CapturePanelDragArea: NSViewRepresentable {
    var showsGrip = true

    func makeNSView(context: Context) -> NSView {
        let view = DragView()
        if showsGrip { view.showGrip() }
        return view
    }

    func updateNSView(_ view: NSView, context: Context) {}

    private final class DragView: NSView {
        private var showsGrip = false
        private var grabOffset: NSPoint?
        private var didDrag = false

        func showGrip() {
            showsGrip = true
            toolTip = L10n.text("PickerDragPanel")
            setAccessibilityElement(true)
            setAccessibilityRole(.handle)
            setAccessibilityLabel(L10n.text("PickerMovePanel"))
            setAccessibilityCustomActions([
                moveAction(L10n.text("PickerMoveTopLeft"), left: true, top: true),
                moveAction(L10n.text("PickerMoveTopRight"), left: false, top: true),
                moveAction(L10n.text("PickerMoveBottomLeft"), left: true, top: false),
                moveAction(L10n.text("PickerMoveBottomRight"), left: false, top: false)
            ])
        }

        private func moveAction(_ name: String, left: Bool, top: Bool) -> NSAccessibilityCustomAction {
            NSAccessibilityCustomAction(name: name) { [weak self] in
                guard let window = self?.window, let work = window.screen?.visibleFrame else { return false }
                let corner = NSPoint(x: left ? work.minX : work.maxX, y: top ? work.maxY : work.minY)
                let previousOrigin = window.frame.origin
                window.setFrameOrigin(CaptureBarPanel.fittingOrigin(corner, size: window.frame.size, in: work))
                if window.frame.origin != previousOrigin {
                    (window as? CaptureBarPanel)?.noteUserMove()
                }
                return true
            }
        }

        override func draw(_ dirtyRect: NSRect) {
            guard showsGrip else { return }
            NSColor.secondaryLabelColor.setFill()
            for x in [-3, 3] {
                for y in [-6, 0, 6] {
                    NSBezierPath(ovalIn: NSRect(x: bounds.midX + CGFloat(x) - 1.5, y: bounds.midY + CGFloat(y) - 1.5,
                                                width: 3, height: 3)).fill()
                }
            }
        }

        override func resetCursorRects() {
            if showsGrip { addCursorRect(bounds, cursor: grabOffset == nil ? .openHand : .closedHand) }
        }

        override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
        override var mouseDownCanMoveWindow: Bool { false }

        override func mouseDown(with event: NSEvent) {
            didDrag = false
            grabOffset = event.locationInWindow
            window?.invalidateCursorRects(for: self)
        }

        override func mouseDragged(with event: NSEvent) {
            guard let window, let grabOffset else { return }
            let mouse = event.cgEvent?.unflippedLocation ?? window.convertPoint(toScreen: event.locationInWindow)
            let previousOrigin = window.frame.origin
            window.setFrameOrigin(NSPoint(x: mouse.x - grabOffset.x, y: mouse.y - grabOffset.y))
            didDrag = didDrag || window.frame.origin != previousOrigin
        }

        override func mouseUp(with event: NSEvent) {
            grabOffset = nil
            guard let window else { return }
            window.invalidateCursorRects(for: self)
            guard didDrag else { return }
            // Allow crossing displays mid-drag, but keep Stop reachable on the destination display.
            let mouse = window.convertPoint(toScreen: event.locationInWindow)
            if let work = NSScreen.screens.first(where: { $0.frame.contains(mouse) })?.visibleFrame,
               !work.contains(window.frame) {
                window.setFrameOrigin(CaptureBarPanel.fittingOrigin(window.frame.origin, size: window.frame.size, in: work))
            }
            (window as? CaptureBarPanel)?.noteUserMove()
        }
    }
}

// MARK: - Panel

@MainActor
class CapturePickerPanel: CaptureBarPanel {
    private var didComplete = false
    private var localMonitor: Any?
    private var globalMonitor: Any?
    private var onCapture: ((CapturePickerMode, Bool, Int, Int) -> Void)?
    private var onCancel: (() -> Void)?
    private let state: CapturePickerState
    private(set) var intent: CapturePickerIntent = .screenshot

    override var canBecomeKey: Bool { true }

    override init(contentRect: NSRect, styleMask style: NSWindow.StyleMask, backing bufferingType: NSWindow.BackingStoreType, defer flag: Bool) {
        self.state = CapturePickerState(countdownEnabled: false, countdownDuration: 0, freezeBeforeSelecting: false, videoTimeLimitMinutes: 0)
        super.init(contentRect: contentRect, styleMask: style, backing: bufferingType, defer: flag)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    convenience init(
        intent: CapturePickerIntent = .screenshot,
        countdownEnabled: Bool,
        countdownDuration: Int,
        freezeBeforeSelecting: Bool = false,
        editorCapture: ScreenshotEditorCapture? = nil,
        videoTimeLimitMinutes: Int = 0,
        onCapture: @escaping (CapturePickerMode, Bool, Int, Int) -> Void,
        onCancel: @escaping () -> Void
    ) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 100, height: 44),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        self.state.countdownEnabled = countdownEnabled
        self.state.countdownDuration = countdownDuration
        self.state.freezeBeforeSelecting = freezeBeforeSelecting
        self.state.editorCapture = editorCapture
        self.state.videoTimeLimitMinutes = videoTimeLimitMinutes
        self.intent = intent
        self.onCapture = onCapture
        self.onCancel = onCancel
        self.isReleasedWhenClosed = false
        self.hidesOnDeactivate = false
        self.level = .floating
        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = true
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.isMovableByWindowBackground = true

        let hostingView = NSHostingView(rootView: CapturePickerView(
            intent: intent,
            state: state,
            onCapture: { [weak self] mode, enabled, duration, timeLimitMinutes in
                self?.finishCapture(
                    mode: mode,
                    countdownEnabled: enabled,
                    countdownDuration: duration,
                    videoTimeLimitMinutes: timeLimitMinutes
                )
            },
            onCancel: { [weak self] in
                self?.finishCancel()
            }
        ))
        let fittingSize = hostingView.fittingSize
        self.setContentSize(fittingSize)
        self.contentView = hostingView
    }

    func show(at position: FloatingPanelPosition? = nil) {
        place(at: position)
        makeKeyAndOrderFront(nil)
        installKeyboardMonitors()
    }

    func dismiss() {
        if state.editorCapture != nil { finishCancel() }
        removeKeyboardMonitors()
        orderOut(nil)
    }

    private func installKeyboardMonitors() {
        removeKeyboardMonitors()

        localMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self, event.window === self else { return event }
            return self.handleKeyDown(event) ? nil : event
        }
        globalMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
            _ = self?.handleKeyDown(event)
        }
    }

    private func removeKeyboardMonitors() {
        if let localMonitor {
            NSEvent.removeMonitor(localMonitor)
            self.localMonitor = nil
        }
        if let globalMonitor {
            NSEvent.removeMonitor(globalMonitor)
            self.globalMonitor = nil
        }
    }

    private func handleKeyDown(_ event: NSEvent) -> Bool {
        guard !didComplete else { return true }

        if event.keyCode == 53 {
            finishCancel()
            return true
        }

        guard event.modifierFlags.intersection([.command, .control, .option, .shift]).isEmpty,
              let key = event.charactersIgnoringModifiers?.lowercased() else {
            return false
        }

        switch key {
        case "r":
            finishCapture(
                mode: .region,
                countdownEnabled: state.countdownEnabled,
                countdownDuration: state.countdownDuration,
                videoTimeLimitMinutes: state.videoTimeLimitMinutes
            )
            return true
        case "s":
            finishCapture(
                mode: .screen,
                countdownEnabled: state.countdownEnabled,
                countdownDuration: state.countdownDuration,
                videoTimeLimitMinutes: state.videoTimeLimitMinutes
            )
            return true
        case "w":
            finishCapture(
                mode: .window,
                countdownEnabled: state.countdownEnabled,
                countdownDuration: state.countdownDuration,
                videoTimeLimitMinutes: state.videoTimeLimitMinutes
            )
            return true
        case "p":
            if intent.captureType == .screenshot && state.editorCapture == nil {
                finishCapture(
                    mode: .scrolling,
                    countdownEnabled: false,
                    countdownDuration: 0,
                    videoTimeLimitMinutes: 0
                )
                return true
            }
            return false
        default:
            return false
        }
    }

    private func finishCapture(
        mode: CapturePickerMode,
        countdownEnabled: Bool,
        countdownDuration: Int,
        videoTimeLimitMinutes: Int
    ) {
        guard !didComplete else { return }
        didComplete = true
        removeKeyboardMonitors()
        orderOut(nil)
        let callback = onCapture
        onCapture = nil
        onCancel = nil
        callback?(mode, countdownEnabled, countdownDuration, videoTimeLimitMinutes)
    }

    private func finishCancel() {
        guard !didComplete else { return }
        didComplete = true
        removeKeyboardMonitors()
        orderOut(nil)
        let callback = onCancel
        onCapture = nil
        onCancel = nil
        callback?()
    }
}

// MARK: - View

private struct CapturePickerView: View {
    let intent: CapturePickerIntent
    @ObservedObject var state: CapturePickerState

    let onCapture: (CapturePickerMode, Bool, Int, Int) -> Void
    let onCancel: () -> Void

    init(
        intent: CapturePickerIntent,
        state: CapturePickerState,
        onCapture: @escaping (CapturePickerMode, Bool, Int, Int) -> Void,
        onCancel: @escaping () -> Void
    ) {
        self.intent = intent
        self.state = state
        self.onCapture = onCapture
        self.onCancel = onCancel
    }

    private var timerLabel: String {
        state.countdownEnabled ? L10n.format("PickerSecondsShort", state.countdownDuration) : L10n.text("PickerOff")
    }

    private var timerValue: String {
        guard state.countdownEnabled else { return L10n.text("PickerOff") }
        return L10n.count("PickerSeconds", state.countdownDuration)
    }

    private var videoTimeLimitLabel: String {
        state.videoTimeLimitMinutes == 0
            ? L10n.text("PickerUnlimited")
            : L10n.format("PickerMinutesShort", state.videoTimeLimitMinutes)
    }

    private func timeLimitValue(_ minutes: Int) -> String {
        minutes == 0 ? L10n.text("PickerUnlimited") : L10n.count("PickerMinutes", minutes)
    }

    private var modeIcon: String {
        switch intent {
        case .screenshot: return "camera.fill"
        case .video, .studio: return "video.fill"
        case .gif: return "photo.stack"
        }
    }

    private var modeLabel: String {
        if let action = state.editorCapture {
            return action == .add ? L10n.text("ShotImageAdd") : L10n.text("PickerReplaceImage")
        }
        switch intent {
        case .screenshot: return L10n.text("PickerScreenshot")
        case .video: return L10n.text("PickerVideo")
        case .gif: return L10n.text("PickerGIF")
        case .studio: return L10n.text("PickerStudio")
        }
    }

    var body: some View {
        HStack(spacing: 8) {
            HStack(spacing: 4) {
                Image(systemName: modeIcon)
                    .font(.system(size: 11))
                Text(modeLabel)
                    .font(.system(size: 12, weight: .semibold))
            }
            .foregroundStyle(.secondary)
            .accessibilityElement(children: .combine)
            .accessibilityLabel(L10n.format("PickerMode", modeLabel))
            .allowsHitTesting(false)

            Divider()
                .frame(height: 20)
                .overlay(.primary.opacity(0.2))
            Button { onCapture(.region, state.countdownEnabled, state.countdownDuration, state.videoTimeLimitMinutes) } label: {
                HStack(spacing: 5) {
                    Image(systemName: "viewfinder.rectangular")
                        .font(.system(size: 12))
                    Text(L10n.text("PickerRegion"))
                        .font(.system(size: 13, weight: .medium))
                }
                .foregroundStyle(.white)
                .padding(.horizontal, 12)
                .padding(.vertical, 7)
                .background(.blue.opacity(0.8))
                .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .help(L10n.text("PickerRegionTip"))
            .keyboardShortcut("r", modifiers: [])
            .accessibilityHint(L10n.text("PickerRegionHint"))

            Button { onCapture(.screen, state.countdownEnabled, state.countdownDuration, state.videoTimeLimitMinutes) } label: {
                HStack(spacing: 5) {
                    Image(systemName: "display")
                        .font(.system(size: 12))
                    Text(L10n.text("PickerScreen"))
                        .font(.system(size: 13, weight: .medium))
                }
                .foregroundStyle(.primary)
                .padding(.horizontal, 12)
                .padding(.vertical, 7)
                .background(.primary.opacity(0.1))
                .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .help(L10n.text("PickerScreenTip"))
            .keyboardShortcut("s", modifiers: [])
            .accessibilityHint(L10n.text("PickerScreenHint"))

            windowOptions

            if intent.captureType == .screenshot && state.editorCapture == nil {
                Button { onCapture(.scrolling, false, 0, 0) } label: {
                    HStack(spacing: 5) {
                        Image(systemName: "arrow.down.doc")
                            .font(.system(size: 12))
                        Text(L10n.text("PickerScroll"))
                            .font(.system(size: 13, weight: .medium))
                    }
                    .foregroundStyle(.primary)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 7)
                    .background(.primary.opacity(0.1))
                    .clipShape(RoundedRectangle(cornerRadius: 6))
                }
                .buttonStyle(.plain)
                .help(L10n.text("PickerScrollTip"))
                .keyboardShortcut("p", modifiers: [])
                .accessibilityLabel(L10n.text("PickerScrollLabel"))
                .accessibilityHint(L10n.text("PickerScrollHint"))
            }

            Divider()
                .frame(height: 20)
                .overlay(.primary.opacity(0.2))

            Menu {
                Button(L10n.text("PickerOff")) {
                    state.countdownEnabled = false
                }
                Divider()
                ForEach([1, 2, 3, 5, 10], id: \.self) { seconds in
                    Button(L10n.format("PickerSecondsShort", seconds)) {
                        state.countdownEnabled = true
                        state.countdownDuration = seconds
                    }
                }
                if intent.captureType == .screenshot {
                    Divider()
                    Toggle(L10n.text("PickerFreeze"), isOn: Binding(
                        get: { state.freezeBeforeSelecting },
                        set: {
                            state.freezeBeforeSelecting = $0
                            CaptureSettings.shared.screenshotFreezeBeforeSelecting = $0
                        }
                    ))
                    .help(L10n.text("PickerFreezeTip"))
                }
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "timer")
                        .font(.system(size: 11))
                    Text(timerLabel)
                        .font(.system(size: 12, weight: .medium))
                    Image(systemName: "chevron.down")
                        .font(.system(size: 9))
                }
                .foregroundStyle(.primary)
                .padding(.horizontal, 8)
                .padding(.vertical, 6)
                .background(.primary.opacity(0.08))
                .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .menuStyle(.borderlessButton)
            .fixedSize()
            .help(L10n.text("PickerCountdown"))
            .accessibilityLabel(L10n.text("PickerCountdown"))
            .accessibilityValue(timerValue)
            .accessibilityHint(L10n.text("PickerCountdownHint"))

            if intent.captureType == .video {
                Menu {
                    Button(L10n.text("PickerUnlimited")) {
                        state.videoTimeLimitMinutes = 0
                    }
                    Divider()
                    ForEach([1, 3, 5, 10, 15, 30, 45, 60], id: \.self) { minutes in
                        Button(timeLimitValue(minutes)) {
                            state.videoTimeLimitMinutes = minutes
                        }
                    }
                } label: {
                    HStack(spacing: 4) {
                        Image(systemName: "hourglass")
                            .font(.system(size: 11))
                        Text(videoTimeLimitLabel)
                            .font(.system(size: 12, weight: .medium))
                        Image(systemName: "chevron.down")
                            .font(.system(size: 9))
                    }
                    .foregroundStyle(.primary)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 6)
                    .background(.primary.opacity(0.08))
                    .clipShape(RoundedRectangle(cornerRadius: 6))
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
                .help(L10n.text("PickerLimitTip"))
                .accessibilityLabel(L10n.text("PickerLimitLabel"))
                .accessibilityValue(timeLimitValue(state.videoTimeLimitMinutes))
                .accessibilityHint(L10n.text("PickerLimitHint"))
            }

            Button { onCancel() } label: {
                Image(systemName: "xmark")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.primary.opacity(0.5))
                    .frame(width: 24, height: 24)
                    .background(.primary.opacity(0.08))
                    .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .help(L10n.text("PickerCancelTip"))
            .keyboardShortcut(.cancelAction)
            .accessibilityLabel(L10n.text("PickerCancelLabel"))
            .accessibilityHint(L10n.text("PickerCancelHint"))
        }
        .modifier(CaptureBarChrome())
        .fixedSize()
    }

    private var windowOptions: some View {
        let windowHint = L10n.text("PickerWindowOnlyHint")
        let areaHint = L10n.text("PickerWindowAreaHint")
        return HStack(spacing: 0) {
            Button {
                onCapture(.window, state.countdownEnabled, state.countdownDuration, state.videoTimeLimitMinutes)
            } label: {
                Label(L10n.text("PickerWindow"), systemImage: "macwindow")
                    .font(.system(size: 13, weight: .medium))
                    .padding(.horizontal, 12)
                    .frame(height: 30)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help(L10n.text("PickerWindowTip"))
            .keyboardShortcut("w", modifiers: [])
            .accessibilityHint(windowHint)

            Divider().frame(height: 18)
            Menu {
                Button(L10n.text("PickerWindowOnly"), systemImage: "macwindow") {
                    onCapture(.window, state.countdownEnabled, state.countdownDuration, state.videoTimeLimitMinutes)
                }
                .help(windowHint)
                .accessibilityHint(windowHint)
                Button(L10n.text("PickerWindowArea"), systemImage: "viewfinder.rectangular") {
                    onCapture(.windowArea, state.countdownEnabled, state.countdownDuration, state.videoTimeLimitMinutes)
                }
                .help(areaHint)
                .accessibilityHint(areaHint)
            } label: {
                Image(systemName: "chevron.down")
                    .font(.system(size: 10, weight: .semibold))
                    .frame(width: 26, height: 30)
                    .contentShape(Rectangle())
            }
            .menuStyle(.button)
            .buttonStyle(.plain)
            .menuIndicator(.hidden)
            .fixedSize()
            .help(L10n.text("PickerWindowOptionsTip"))
            .accessibilityLabel(L10n.text("PickerWindowOptions"))
            .accessibilityHint(areaHint)
        }
        .background(.primary.opacity(0.1), in: RoundedRectangle(cornerRadius: 6))
    }
}
