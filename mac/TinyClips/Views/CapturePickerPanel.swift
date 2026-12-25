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

@MainActor
private final class CapturePickerState: ObservableObject {
    @Published var countdownEnabled: Bool
    @Published var countdownDuration: Int
    @Published var freezeBeforeSelecting: Bool
    @Published var videoTimeLimitMinutes: Int
    var isReplacement = false

    init(countdownEnabled: Bool, countdownDuration: Int, freezeBeforeSelecting: Bool, videoTimeLimitMinutes: Int) {
        self.countdownEnabled = countdownEnabled
        self.countdownDuration = countdownDuration
        self.freezeBeforeSelecting = freezeBeforeSelecting
        self.videoTimeLimitMinutes = videoTimeLimitMinutes
    }
}

// MARK: - Floating capture bars

@MainActor
class CaptureBarPanel: NSPanel {
    private var initialOrigin: NSPoint?

    // Leave each bar centered until the user moves it. A wider replacement may need
    // to shift inward temporarily without overwriting the user's preferred position.
    var movedOrigin: NSPoint? {
        guard let initialOrigin, frame.origin != initialOrigin else { return nil }
        return frame.origin
    }

    func place(at position: NSPoint?) {
        let savedScreen = position.flatMap { point in NSScreen.screens.first { $0.frame.contains(point) } }
        guard let screen = savedScreen ?? NSScreen.main else { return }
        let preferred = position ?? NSPoint(x: screen.frame.midX - frame.width / 2, y: screen.frame.maxY - frame.height - 60)
        setFrameOrigin(Self.fittingOrigin(preferred, size: frame.size, in: screen.visibleFrame))
        initialOrigin = frame.origin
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

        func showGrip() {
            showsGrip = true
            toolTip = String(localized: "Drag to move panel")
            setAccessibilityElement(true)
            setAccessibilityRole(.handle)
            setAccessibilityLabel(String(localized: "Move panel"))
            setAccessibilityCustomActions([
                moveAction("Move to top left", left: true, top: true),
                moveAction("Move to top right", left: false, top: true),
                moveAction("Move to bottom left", left: true, top: false),
                moveAction("Move to bottom right", left: false, top: false)
            ])
        }

        private func moveAction(_ name: String.LocalizationValue, left: Bool, top: Bool) -> NSAccessibilityCustomAction {
            NSAccessibilityCustomAction(name: String(localized: name)) { [weak self] in
                guard let window = self?.window, let work = window.screen?.visibleFrame else { return false }
                let corner = NSPoint(x: left ? work.minX : work.maxX, y: top ? work.maxY : work.minY)
                window.setFrameOrigin(CaptureBarPanel.fittingOrigin(corner, size: window.frame.size, in: work))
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
            grabOffset = event.locationInWindow
            window?.invalidateCursorRects(for: self)
        }

        override func mouseDragged(with event: NSEvent) {
            guard let window, let grabOffset else { return }
            let mouse = event.cgEvent?.unflippedLocation ?? window.convertPoint(toScreen: event.locationInWindow)
            window.setFrameOrigin(NSPoint(x: mouse.x - grabOffset.x, y: mouse.y - grabOffset.y))
        }

        override func mouseUp(with event: NSEvent) {
            grabOffset = nil
            guard let window else { return }
            window.invalidateCursorRects(for: self)
            // Allow crossing displays mid-drag, but keep Stop reachable on the destination display.
            let mouse = window.convertPoint(toScreen: event.locationInWindow)
            if let work = NSScreen.screens.first(where: { $0.frame.contains(mouse) })?.visibleFrame,
               !work.contains(window.frame) {
                window.setFrameOrigin(CaptureBarPanel.fittingOrigin(window.frame.origin, size: window.frame.size, in: work))
            }
        }
    }
}

// MARK: - Panel

@MainActor
class CapturePickerPanel: CaptureBarPanel {
    private var didComplete = false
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
        isReplacement: Bool = false,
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
        self.state.isReplacement = isReplacement
        self.state.videoTimeLimitMinutes = videoTimeLimitMinutes
        self.intent = intent
        self.onCapture = onCapture
        self.onCancel = onCancel
        self.isReleasedWhenClosed = false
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

    func show(at position: NSPoint? = nil) {
        place(at: position)
        makeKeyAndOrderFront(nil)
        NSApp.activate()
        installKeyboardMonitors()
    }

    func dismiss() {
        if state.isReplacement { finishCancel() }
        removeKeyboardMonitors()
        orderOut(nil)
    }

    private func installKeyboardMonitors() {
        removeKeyboardMonitors()

        globalMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
            _ = self?.handleKeyDown(event)
        }
    }

    private func removeKeyboardMonitors() {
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

        guard let key = event.charactersIgnoringModifiers?.lowercased() else {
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
            if intent.captureType == .screenshot && !state.isReplacement {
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
        state.countdownEnabled ? "\(state.countdownDuration)s" : "Off"
    }

    private var videoTimeLimitLabel: String {
        state.videoTimeLimitMinutes == 0 ? "Unlimited" : "\(state.videoTimeLimitMinutes)m"
    }

    private var modeIcon: String {
        switch intent {
        case .screenshot: return "camera.fill"
        case .video, .studio: return "video.fill"
        case .gif: return "photo.stack"
        }
    }

    private var modeLabel: String {
        state.isReplacement ? "Replace Image" : intent.label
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
            .accessibilityLabel("\(modeLabel) mode")
            .allowsHitTesting(false)

            Divider()
                .frame(height: 20)
                .overlay(.primary.opacity(0.2))
            Button { onCapture(.region, state.countdownEnabled, state.countdownDuration, state.videoTimeLimitMinutes) } label: {
                HStack(spacing: 5) {
                    Image(systemName: "viewfinder.rectangular")
                        .font(.system(size: 12))
                    Text("Region")
                        .font(.system(size: 13, weight: .medium))
                }
                .foregroundStyle(.white)
                .padding(.horizontal, 12)
                .padding(.vertical, 7)
                .background(.blue.opacity(0.8))
                .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .help("Select a region (R)")
            .keyboardShortcut("r", modifiers: [])
            .accessibilityHint("Starts region capture.")

            Button { onCapture(.screen, state.countdownEnabled, state.countdownDuration, state.videoTimeLimitMinutes) } label: {
                HStack(spacing: 5) {
                    Image(systemName: "display")
                        .font(.system(size: 12))
                    Text("Screen")
                        .font(.system(size: 13, weight: .medium))
                }
                .foregroundStyle(.primary)
                .padding(.horizontal, 12)
                .padding(.vertical, 7)
                .background(.primary.opacity(0.1))
                .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .help("Full screen (S)")
            .keyboardShortcut("s", modifiers: [])
            .accessibilityHint("Starts full screen capture.")

            windowOptions

            if intent.captureType == .screenshot && !state.isReplacement {
                Button { onCapture(.scrolling, false, 0, 0) } label: {
                    HStack(spacing: 5) {
                        Image(systemName: "arrow.down.doc")
                            .font(.system(size: 12))
                        Text("Scroll")
                            .font(.system(size: 13, weight: .medium))
                    }
                    .foregroundStyle(.primary)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 7)
                    .background(.primary.opacity(0.1))
                    .clipShape(RoundedRectangle(cornerRadius: 6))
                }
                .buttonStyle(.plain)
                .help("Scrolling capture (P)")
                .keyboardShortcut("p", modifiers: [])
                .accessibilityLabel("Scrolling capture")
                .accessibilityHint("Select a region and stitch a long page while you scroll.")
            }

            Divider()
                .frame(height: 20)
                .overlay(.primary.opacity(0.2))

            Menu {
                Button("Off") {
                    state.countdownEnabled = false
                }
                Divider()
                ForEach([1, 2, 3, 5, 10], id: \.self) { seconds in
                    Button("\(seconds)s") {
                        state.countdownEnabled = true
                        state.countdownDuration = seconds
                    }
                }
                if intent.captureType == .screenshot {
                    Divider()
                    Toggle("Freeze before selecting", isOn: Binding(
                        get: { state.freezeBeforeSelecting },
                        set: {
                            state.freezeBeforeSelecting = $0
                            CaptureSettings.shared.screenshotFreezeBeforeSelecting = $0
                        }
                    ))
                    .help("After the countdown, freeze the displays before choosing Region, Screen, or Window area.")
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
            .help("Countdown timer")
            .accessibilityLabel("Countdown timer")
            .accessibilityValue(state.countdownEnabled ? "\(state.countdownDuration) seconds" : "Off")
            .accessibilityHint("Choose a delay before capture starts.")

            if intent.captureType == .video {
                Menu {
                    Button("Unlimited") {
                        state.videoTimeLimitMinutes = 0
                    }
                    Divider()
                    ForEach([1, 3, 5, 10, 15, 30, 45, 60], id: \.self) { minutes in
                        Button("\(minutes) minute\(minutes == 1 ? "" : "s")") {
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
                .help("Auto-stop recording time limit")
                .accessibilityLabel("Recording time limit")
                .accessibilityValue(videoTimeLimitLabel)
                .accessibilityHint("Choose when recording should automatically stop.")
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
            .help("Cancel (Esc)")
            .keyboardShortcut(.cancelAction)
            .accessibilityLabel("Cancel capture")
            .accessibilityHint("Closes the capture picker.")
        }
        .modifier(CaptureBarChrome())
        .fixedSize()
    }

    private var windowOptions: some View {
        let windowHint = "Capture only the selected window. Separate dialogs and menus may be omitted."
        let areaHint = "Capture a fixed screen area inside the window bounds, including visible overlays."
        return HStack(spacing: 0) {
            Button {
                onCapture(.window, state.countdownEnabled, state.countdownDuration, state.videoTimeLimitMinutes)
            } label: {
                Label("Window", systemImage: "macwindow")
                    .font(.system(size: 13, weight: .medium))
                    .padding(.horizontal, 12)
                    .frame(height: 30)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help("Window only (W)")
            .keyboardShortcut("w", modifiers: [])
            .accessibilityHint(windowHint)

            Divider().frame(height: 18)
            Menu {
                Button("Window only", systemImage: "macwindow") {
                    onCapture(.window, state.countdownEnabled, state.countdownDuration, state.videoTimeLimitMinutes)
                }
                .help(windowHint)
                .accessibilityHint(windowHint)
                Button("Window area", systemImage: "viewfinder.rectangular") {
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
            .help("Choose Window only or Window area")
            .accessibilityLabel("Window capture options")
            .accessibilityHint(areaHint)
        }
        .background(.primary.opacity(0.1), in: RoundedRectangle(cornerRadius: 6))
    }
}
