import AppKit
import Combine
import SwiftUI

/// The small floating panel shown while a camera-only take records: elapsed time, the segment, Discard and Stop.
final class CameraTakeStopPanel: NSPanel {
    private var onStop: (() -> Void)?
    private var onDiscard: (() -> Void)?

    override var canBecomeKey: Bool { true }

    convenience init(
        cue: String?,
        startedAt: Date,
        recordsMicrophone: Bool,
        onDiscard: @escaping () -> Void,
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
        self.title = "Camera take recording"
        self.isReleasedWhenClosed = false
        self.level = .floating
        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = true
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.isMovableByWindowBackground = true

        let hostingView = NSHostingView(rootView: CameraTakeStopView(
            cue: cue,
            startedAt: startedAt,
            recordsMicrophone: recordsMicrophone,
            onDiscard: { [weak self] in
                guard let panel = self, let onDiscard = panel.onDiscard else { return }
                panel.onStop = nil
                panel.onDiscard = nil
                onDiscard()
            },
            onStop: { [weak self] in
                guard let panel = self, let onStop = panel.onStop else { return }
                panel.onStop = nil
                panel.onDiscard = nil
                onStop()
            }
        ))
        self.setContentSize(hostingView.fittingSize)
        self.contentView = hostingView
    }

    func show(at position: NSPoint? = nil) {
        if let position {
            setFrameOrigin(position)
        } else if let screen = NSScreen.main {
            let x = screen.frame.midX - frame.width / 2
            let y = screen.frame.maxY - frame.height - 60
            setFrameOrigin(NSPoint(x: x, y: y))
        }
        makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    func dismiss() {
        onStop = nil
        onDiscard = nil
        orderOut(nil)
    }
}

private struct CameraTakeStopView: View {
    @Environment(\.colorScheme) private var colorScheme
    @ObservedObject private var settings = CaptureSettings.shared

    let cue: String?
    let startedAt: Date
    let recordsMicrophone: Bool
    let onDiscard: () -> Void
    let onStop: () -> Void
    @State private var elapsed: TimeInterval = 0

    private let timer = Timer.publish(every: 1, on: .main, in: .common).autoconnect()

    var body: some View {
        HStack(spacing: 10) {
            Circle()
                .fill(.red)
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
                    .frame(maxWidth: 180)
                    .help(cue)
                    .accessibilityLabel("Recording \(cue)")
            }

            Image(systemName: recordsMicrophone ? "mic.fill" : "mic.slash.fill")
                .font(.system(size: 12))
                .foregroundStyle(.primary.opacity(recordsMicrophone ? 0.8 : 0.45))
                .help(recordsMicrophone ? "Recording the microphone" : "Not recording the microphone")
                .accessibilityLabel(recordsMicrophone ? "Microphone is recording" : "Microphone is off")

            controlButton(title: "Discard", systemName: "trash.fill", tint: .gray, action: onDiscard)
                .keyboardShortcut(.delete, modifiers: [])
                .accessibilityHint("Deletes this take and stops recording.")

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
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .background {
            RoundedRectangle(cornerRadius: 10)
                .fill(colorScheme == .dark ? Color.black.opacity(0.8) : Color.white.opacity(0.9))
                .shadow(color: .black.opacity(0.15), radius: 8, x: 0, y: 2)
                .overlay {
                    RoundedRectangle(cornerRadius: 10)
                        .strokeBorder(.primary.opacity(0.15), lineWidth: 0.5)
                }
        }
        .onAppear {
            elapsed = Date().timeIntervalSince(startedAt)
        }
        .onReceive(timer) { _ in
            elapsed = Date().timeIntervalSince(startedAt)
        }
    }

    private var formattedTime: String {
        CameraTakeTime.format(elapsed)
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
