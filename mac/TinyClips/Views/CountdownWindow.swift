import AppKit
import SwiftUI

class CountdownWindow: NSPanel {
    private var completion: (() -> Void)?
    private var onCancel: (() -> Void)?
    private var localEscapeMonitor: Any?
    private var globalEscapeMonitor: Any?
    private var countdownTimer: Timer?
    private let countdownState: CountdownState
    private var remaining: Int
    private var didComplete = false

    init(duration: Int, onCancel: @escaping () -> Void, completion: @escaping () -> Void) {
        let initialRemaining = max(1, duration)
        self.remaining = initialRemaining
        self.countdownState = CountdownState(remaining: initialRemaining)
        self.onCancel = onCancel
        self.completion = completion
        let size = NSSize(width: 120, height: 120)
        super.init(
            contentRect: NSRect(origin: .zero, size: size),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        self.isReleasedWhenClosed = false
        self.hidesOnDeactivate = false
        self.level = .floating
        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = true
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]

        let hostingView = NSHostingView(rootView: CountdownView(
            state: countdownState,
            cancel: { [weak self] in self?.cancel() }
        ))
        hostingView.frame = NSRect(origin: .zero, size: size)
        self.contentView = hostingView
        updateDisplay()
    }

    override var canBecomeKey: Bool { true }

    func show(on screen: NSScreen? = nil) {
        if let screen = screen ?? NSScreen.main {
            let x = screen.frame.midX - frame.width / 2
            let y = screen.frame.midY - frame.height / 2
            setFrameOrigin(NSPoint(x: x, y: y))
        }
        alphaValue = 0
        makeKeyAndOrderFront(nil)
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.18
            animator().alphaValue = 1
        }
        startCountdown()
        localEscapeMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard event.keyCode == 53, let self else { return event }
            if !event.isARepeat { self.cancel() }
            return nil
        }
        globalEscapeMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
            if event.keyCode == 53, !event.isARepeat { self?.cancel() }
        }
    }

    private func startCountdown() {
        countdownTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] timer in
            guard let self else { timer.invalidate(); return }
            self.remaining -= 1
            if self.remaining <= 0 {
                timer.invalidate()
                self.countdownTimer = nil
                NSAnimationContext.runAnimationGroup { context in
                    context.duration = 0.16
                    self.animator().alphaValue = 0
                } completionHandler: {
                    guard !self.didComplete else { return }
                    self.didComplete = true
                    let completion = self.completion
                    self.completion = nil
                    self.onCancel = nil
                    self.removeEscapeMonitors()
                    self.orderOut(nil)
                    completion?()
                }
            } else {
                self.updateDisplay()
            }
        }
    }

    private func updateDisplay() {
        countdownState.remaining = remaining
    }

    private func removeEscapeMonitors() {
        if let localEscapeMonitor { NSEvent.removeMonitor(localEscapeMonitor) }
        if let globalEscapeMonitor { NSEvent.removeMonitor(globalEscapeMonitor) }
        localEscapeMonitor = nil
        globalEscapeMonitor = nil
    }

    func cancel() {
        guard !didComplete, let callback = onCancel else { return }
        didComplete = true
        countdownTimer?.invalidate()
        countdownTimer = nil
        completion = nil
        onCancel = nil
        removeEscapeMonitors()
        orderOut(nil)
        callback()
    }
}

private final class CountdownState: ObservableObject {
    @Published var remaining: Int

    init(remaining: Int) {
        self.remaining = remaining
    }
}

private struct CountdownView: View {
    @ObservedObject var state: CountdownState
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency
    @State private var isHovered = false
    let cancel: () -> Void

    var body: some View {
        Button(action: cancel) {
            VStack(spacing: 2) {
                Text(state.remaining.formatted())
                    .font(.system(size: 46, weight: .bold, design: .rounded))
                    .monospacedDigit()
                    .contentTransition(.numericText(countsDown: true))
                    .animation(reduceMotion ? nil : .easeOut(duration: 0.2), value: state.remaining)
                Label(L10n.text("SetupCancel"), systemImage: "escape")
                    .font(.system(size: 11, weight: .medium))
                    .opacity(isHovered ? 1 : 0.85)
            }
            .foregroundStyle(.white)
            .frame(width: 112, height: 112)
            .background(.black.opacity(reduceTransparency ? 1 : 0.82), in: Circle())
            .overlay { Circle().strokeBorder(.white.opacity(isHovered ? 0.7 : 0.25), lineWidth: 1.5) }
            .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .keyboardShortcut(.cancelAction)
        .help(L10n.text("DeviceSetupCancelCapture"))
        .accessibilityLabel(L10n.text("PickerCancelLabel"))
        .accessibilityValue(L10n.format("DeviceSetupCountdownValue", L10n.count("PickerSeconds", state.remaining)))
        .frame(width: 120, height: 120)
    }
}
