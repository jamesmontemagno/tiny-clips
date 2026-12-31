import AppKit
import SwiftUI

@MainActor
final class ScrollingCaptureState: ObservableObject {
    @Published var frameCount = 0
    @Published var statusMessage: String?
    @Published var isFinishing = false
}

@MainActor
final class ScrollingCapturePanel: CaptureBarPanel {
    private var didComplete = false
    private var localMonitor: Any?
    private var globalMonitor: Any?
    private let onStop: () -> Void
    private let onCancel: () -> Void
    private let state = ScrollingCaptureState()

    init(onStop: @escaping () -> Void, onCancel: @escaping () -> Void) {
        self.onStop = onStop
        self.onCancel = onCancel
        super.init(
            contentRect: NSRect(x: 0, y: 0, width: 100, height: 44),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        level = .floating
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        isMovableByWindowBackground = true
        defaultPosition = .visibleBottom
        prefersDisplayUnderPointer = true

        let hostingView = NSHostingView(rootView: ScrollingCapturePanelView(
            state: state,
            onStop: { [weak self] in self?.finish(stop: true) },
            onCancel: { [weak self] in self?.finish(stop: false) }
        ))
        setContentSize(hostingView.fittingSize)
        contentView = hostingView
    }

    override var canBecomeKey: Bool { true }

    func show(at position: FloatingPanelPosition? = nil) {
        place(at: position)
        makeKeyAndOrderFront(nil)
        installMonitors()
    }

    func updateFrameCount(_ count: Int) {
        state.frameCount = count
    }

    func showStatus(_ message: String) {
        state.statusMessage = message
    }

    func markCompleted() {
        guard !didComplete else { return }
        didComplete = true
        state.isFinishing = true
        removeMonitors()
    }

    func dismiss() {
        removeMonitors()
        orderOut(nil)
    }

    private func finish(stop: Bool) {
        guard !didComplete else { return }
        if stop {
            markCompleted()
            onStop()
        } else {
            didComplete = true
            removeMonitors()
            orderOut(nil)
            onCancel()
        }
    }

    private func installMonitors() {
        localMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self else { return event }
            if event.keyCode == 53 {
                self.finish(stop: false)
                return nil
            }
            if event.keyCode == 36 || event.keyCode == 76 {
                self.finish(stop: true)
                return nil
            }
            return event
        }
        globalMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
            if event.keyCode == 53 {
                self?.finish(stop: false)
            } else if event.keyCode == 36 || event.keyCode == 76 {
                self?.finish(stop: true)
            }
        }
    }

    private func removeMonitors() {
        if let localMonitor {
            NSEvent.removeMonitor(localMonitor)
            self.localMonitor = nil
        }
        if let globalMonitor {
            NSEvent.removeMonitor(globalMonitor)
            self.globalMonitor = nil
        }
    }
}

private struct ScrollingCapturePanelView: View {
    @ObservedObject var state: ScrollingCaptureState
    let onStop: () -> Void
    let onCancel: () -> Void

    @State private var isPulsing = false

    private var frameLabel: String {
        L10n.count("TrimFrames", state.frameCount)
    }

    private var statusText: String {
        state.statusMessage ?? (state.isFinishing ? L10n.text("TrimSavingProgress") : L10n.text("OverlayUIScrollPrompt"))
    }

    var body: some View {
        HStack(spacing: 8) {
            HStack(spacing: 4) {
                Image(systemName: "arrow.down.doc")
                    .font(.system(size: 11))
                Text(L10n.text("OverlayUIScrolling"))
                    .font(.system(size: 12, weight: .semibold))
            }
            .foregroundStyle(.secondary)
            .accessibilityElement(children: .combine)
            .accessibilityLabel(L10n.text("OverlayUIScrollMode"))
            .allowsHitTesting(false)

            Divider()
                .frame(height: 20)
                .overlay(.primary.opacity(0.2))

            HStack(spacing: 6) {
                Circle()
                    .fill(.red)
                    .frame(width: 8, height: 8)
                    .opacity(isPulsing ? 0.35 : 1)
                    .animation(.easeInOut(duration: 0.8).repeatForever(autoreverses: true), value: isPulsing)
                Text(frameLabel)
                    .font(.system(size: 13, weight: .medium))
                    .monospacedDigit()
                    .foregroundStyle(.primary)
            }
            .accessibilityElement(children: .combine)
            .accessibilityLabel(L10n.text("OverlayUIFrames"))
            .accessibilityValue(frameLabel)
            .allowsHitTesting(false)

            Text(statusText)
                .font(.system(size: 12))
                .foregroundStyle(state.statusMessage == nil ? .secondary : Color.orange)
                .lineLimit(1)
                .truncationMode(.tail)
                .frame(width: 260, alignment: .leading)
                .accessibilityLabel(state.statusMessage ?? (state.isFinishing ? L10n.text("OverlayUIScrollSaving") : L10n.text("OverlayUIScrollPromptHelp")))
                .allowsHitTesting(false)

            Divider()
                .frame(height: 20)
                .overlay(.primary.opacity(0.2))

            Button(action: onStop) {
                HStack(spacing: 5) {
                    Image(systemName: "checkmark")
                        .font(.system(size: 12))
                    Text(L10n.text("TrimDone"))
                        .font(.system(size: 13, weight: .medium))
                }
                .foregroundStyle(.white)
                .padding(.horizontal, 12)
                .padding(.vertical, 7)
                .background(.blue.opacity(0.8))
                .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .help(L10n.text("OverlayUIScrollFinishTip"))
            .keyboardShortcut(.defaultAction)
            .disabled(state.isFinishing)
            .opacity(state.isFinishing ? 0.45 : 1)
            .accessibilityLabel(L10n.text("OverlayUIScrollFinish"))
            .accessibilityHint(state.isFinishing ? L10n.text("OverlayUISavingFrames") : L10n.text("OverlayUIScrollFinishHelp"))

            Button(action: onCancel) {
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
            .disabled(state.isFinishing)
            .opacity(state.isFinishing ? 0.45 : 1)
            .accessibilityLabel(L10n.text("OverlayUIScrollCancel"))
            .accessibilityHint(state.isFinishing ? L10n.text("OverlayUISavingFrames") : L10n.text("OverlayUIScrollCancelHelp"))
        }
        .modifier(CaptureBarChrome())
        .fixedSize()
        .onAppear { isPulsing = true }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(state.isFinishing ? L10n.text("OverlayUIScrollSaving") : L10n.text("OverlayUIScrollProgress"))
    }
}
