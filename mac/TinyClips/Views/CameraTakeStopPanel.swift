import AppKit
import AVFoundation
import Combine
import SwiftUI

/// The camera-only recording monitor. Its preview layer uses the recorder's own session.
final class CameraTakeStopPanel: NSPanel {
    private var onStop: (() -> Void)?
    private var onDiscard: (() -> Void)?
    private var onRestart: (() -> Void)?

    override var canBecomeKey: Bool { true }

    convenience init(
        cue: String?,
        previewSession: AVCaptureSession,
        startedAt: Date,
        recordsMicrophone: Bool,
        countdownDuration: Int,
        onSetPaused: @escaping (Bool) -> Void,
        onDiscard: @escaping () -> Void,
        onRestart: @escaping () -> Void,
        onStop: @escaping () -> Void
    ) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 420, height: 44),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        self.onStop = onStop
        self.onDiscard = onDiscard
        self.onRestart = onRestart
        self.title = "Camera take recording"
        self.isReleasedWhenClosed = false
        self.level = .floating
        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = true
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.isMovableByWindowBackground = true
        self.sharingType = .none

        let hostingView = NSHostingView(rootView: CameraTakeStopView(
            cue: cue,
            previewSession: previewSession,
            startedAt: startedAt,
            recordsMicrophone: recordsMicrophone,
            countdownDuration: countdownDuration,
            onSetPaused: { [weak self] paused in
                guard self?.onStop != nil else { return }
                onSetPaused(paused)
            },
            onDiscard: { [weak self] in
                guard let panel = self, let onDiscard = panel.onDiscard else { return }
                panel.onStop = nil
                panel.onDiscard = nil
                panel.onRestart = nil
                onDiscard()
            },
            onRestart: { [weak self] in
                guard let panel = self, let onRestart = panel.onRestart else { return }
                panel.onStop = nil
                panel.onDiscard = nil
                panel.onRestart = nil
                onRestart()
            },
            onStop: { [weak self] in
                guard let panel = self, let onStop = panel.onStop else { return }
                panel.onStop = nil
                panel.onDiscard = nil
                panel.onRestart = nil
                onStop()
            }
        ))
        self.setContentSize(hostingView.fittingSize)
        self.contentView = hostingView
    }

    func show(at position: NSPoint? = nil) {
        CameraTakePanelPlacement.position(self, near: position)
        makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    func dismiss() {
        onStop = nil
        onDiscard = nil
        onRestart = nil
        orderOut(nil)
        contentView = nil
    }
}

private struct CameraTakeStopView: View {
    @Environment(\.colorScheme) private var colorScheme
    @ObservedObject private var settings = CaptureSettings.shared

    let cue: String?
    let previewSession: AVCaptureSession
    let startedAt: Date
    let recordsMicrophone: Bool
    let countdownDuration: Int
    let onSetPaused: (Bool) -> Void
    let onDiscard: () -> Void
    let onRestart: () -> Void
    let onStop: () -> Void
    @State private var elapsed: TimeInterval = 0
    @State private var pausedAt: Date?
    @State private var pausedDuration: TimeInterval = 0
    @State private var restartCountdownRemaining: Int?
    @State private var restartCountdownTask: Task<Void, Never>?

    private let timer = Timer.publish(every: 1, on: .main, in: .common).autoconnect()

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            ZStack {
                CameraTakeRecordingPreview(session: previewSession)
                    .frame(width: 320, height: 180)
                    .background(.black)
                    .clipShape(RoundedRectangle(cornerRadius: 8))
                    .accessibilityLabel("Live camera preview")

                if let restartCountdownRemaining {
                    Text("\(restartCountdownRemaining)")
                        .font(.system(size: 48, weight: .bold, design: .rounded))
                        .monospacedDigit()
                        .foregroundStyle(.white)
                        .frame(width: 100, height: 100)
                        .background(.black.opacity(0.78), in: Circle())
                        .overlay {
                            Circle().strokeBorder(.white.opacity(0.35), lineWidth: 2)
                        }
                        .accessibilityElement()
                        .accessibilityLabel("Recording countdown")
                        .accessibilityValue("\(restartCountdownRemaining) seconds")
                        .accessibilityAddTraits(.updatesFrequently)
                }
            }
            controls
        }
        .padding(14)
        .fixedSize()
        .background {
            RoundedRectangle(cornerRadius: 10)
                .fill(colorScheme == .dark ? Color.black.opacity(0.9) : Color.white.opacity(0.95))
                .overlay {
                    RoundedRectangle(cornerRadius: 10)
                        .strokeBorder(.primary.opacity(0.15), lineWidth: 0.5)
                }
        }
        .onAppear {
            elapsed = (pausedAt ?? Date()).timeIntervalSince(startedAt) - pausedDuration
        }
        .onReceive(timer) { _ in
            elapsed = (pausedAt ?? Date()).timeIntervalSince(startedAt) - pausedDuration
        }
        .onDisappear {
            restartCountdownTask?.cancel()
        }
    }

    private var controls: some View {
        HStack(spacing: 10) {
            Circle()
                .fill(pausedAt == nil ? Color.red : Color.secondary)
                .frame(width: 10, height: 10)
                .accessibilityHidden(true)

            Text(formattedTime)
                .monospacedDigit()
                .foregroundStyle(.primary)
                .font(.system(size: 13, weight: .medium))
                .accessibilityLabel("Elapsed recording time")
                .accessibilityValue(formattedTime)

            if let cue {
                Text(cue)
                    .font(.system(size: 12, weight: .medium))
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .help(cue)
                    .accessibilityLabel("Recording \(cue)")
            }

            Image(systemName: recordsMicrophone ? "mic.fill" : "mic.slash.fill")
                .font(.system(size: 12))
                .foregroundStyle(.primary.opacity(recordsMicrophone ? 0.8 : 0.45))
                .help(recordsMicrophone ? "Recording the microphone" : "Not recording the microphone")
                .accessibilityLabel(recordsMicrophone ? "Microphone is recording" : "Microphone is off")

            Button(pausedAt == nil ? "Pause" : "Resume") {
                let now = Date()
                if let pausedAt {
                    pausedDuration += now.timeIntervalSince(pausedAt)
                    self.pausedAt = nil
                    onSetPaused(false)
                } else {
                    pausedAt = now
                    onSetPaused(true)
                }
                elapsed = now.timeIntervalSince(startedAt) - pausedDuration
            }
            .accessibilityLabel(pausedAt == nil ? "Pause recording" : "Resume recording")
            .disabled(restartCountdownRemaining != nil)

            controlButton(title: "Start over", systemName: "arrow.counterclockwise", tint: .gray, action: startOver)
                .accessibilityHint("Discards this unsaved camera take and repeats the countdown with the same devices.")
                .disabled(restartCountdownRemaining != nil)

            controlButton(title: "Discard", systemName: "trash.fill", tint: .gray) {
                restartCountdownTask?.cancel()
                onDiscard()
            }
            .keyboardShortcut(.delete, modifiers: [])
            .accessibilityHint("Deletes this take without starting another recording.")

            Button(action: onStop) {
                Image(systemName: "stop.fill")
                    .foregroundStyle(.white)
                    .font(.system(size: 12))
                    .frame(width: 28, height: 28)
                    .background(.red)
                    .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .keyboardShortcut(settings.hotKeyBinding(for: .stopRecording).swiftUIShortcut)
            .help(settings.hotKeyBinding(for: .stopRecording).isUnbound
                ? "Stop recording"
                : "Stop recording (\(settings.hotKeyBinding(for: .stopRecording).displayString))")
            .accessibilityLabel("Stop recording")
            .accessibilityHint("Stops recording and adds the take to the segment.")
            .disabled(restartCountdownRemaining != nil)
        }
        .frame(width: 320)
    }

    private struct CameraTakeRecordingPreview: NSViewRepresentable {
        let session: AVCaptureSession

        func makeNSView(context: Context) -> NSView {
            let view = NSView(frame: .zero)
            view.wantsLayer = true
            let layer = AVCaptureVideoPreviewLayer(session: session)
            layer.videoGravity = .resizeAspect
            view.layer = layer
            return view
        }

        func updateNSView(_ view: NSView, context: Context) {}

        static func dismantleNSView(_ view: NSView, coordinator: ()) {
            (view.layer as? AVCaptureVideoPreviewLayer)?.session = nil
        }
    }

    private var formattedTime: String {
        CameraTakeTime.format(elapsed)
    }

    private func startOver() {
        guard restartCountdownRemaining == nil else { return }
        guard countdownDuration > 0 else {
            onRestart()
            return
        }

        if pausedAt == nil {
            let now = Date()
            pausedAt = now
            elapsed = now.timeIntervalSince(startedAt) - pausedDuration
            onSetPaused(true)
        }
        restartCountdownRemaining = countdownDuration
        restartCountdownTask = Task { @MainActor in
            for remaining in stride(from: countdownDuration - 1, through: 0, by: -1) {
                try? await Task.sleep(for: .seconds(1))
                guard !Task.isCancelled else { return }
                if remaining == 0 { break }
                restartCountdownRemaining = remaining
            }
            restartCountdownRemaining = nil
            onRestart()
        }
    }

    private func controlButton(title: String, systemName: String, tint: Color, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: systemName)
                .foregroundStyle(.white)
                .font(.system(size: 12))
                .frame(width: 28, height: 28)
                .background(tint)
                .clipShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .accessibilityLabel(title)
        .help(title)
    }
}
