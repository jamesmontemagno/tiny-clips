import AppKit
import AVFoundation
import Combine
import SwiftUI

/// What the camera take's recording panel shows as the take gets going: the camera once it runs,
/// then the countdown over it, then the elapsed time once recording starts.
@MainActor
final class CameraTakeStopModel: ObservableObject {
    /// The recorder's session, once the camera is running.
    @Published var previewSession: AVCaptureSession?
    @Published var countdownRemaining: Int?
    /// When recording began. Nil while the camera starts and the countdown runs.
    @Published var startedAt: Date?
}

/// The camera-only recording monitor. It opens before the camera starts and counts down over the live
/// preview before recording; its preview layer uses the recorder's own session.
final class CameraTakeStopPanel: CaptureBarPanel {
    private var onStop: (() -> Void)?
    private var onDiscard: (() -> Void)?
    private var onRestart: (() -> Void)?

    override var canBecomeKey: Bool { true }

    convenience init(
        cue: String?,
        model: CameraTakeStopModel,
        recordsMicrophone: Bool,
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
        self.title = L10n.text("DeviceSetupRecordingTitle")
        self.isReleasedWhenClosed = false
        self.level = .floating
        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = true
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.isMovableByWindowBackground = true
        self.defaultPosition = .visibleTop
        self.sharingType = .none

        let hostingView = NSHostingView(rootView: CameraTakeStopView(
            cue: cue,
            model: model,
            recordsMicrophone: recordsMicrophone,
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

    func show(at position: FloatingPanelPosition? = nil) {
        place(at: position)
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
    @ObservedObject var model: CameraTakeStopModel
    let recordsMicrophone: Bool
    let onSetPaused: (Bool) -> Void
    let onDiscard: () -> Void
    let onRestart: () -> Void
    let onStop: () -> Void
    @State private var elapsed: TimeInterval = 0
    @State private var pausedAt: Date?
    @State private var pausedDuration: TimeInterval = 0

    private let timer = Timer.publish(every: 1, on: .main, in: .common).autoconnect()

    private var isRecording: Bool { model.startedAt != nil }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            ZStack {
                Group {
                    if let session = model.previewSession {
                        CameraTakeRecordingPreview(session: session)
                            .accessibilityLabel(L10n.text("DeviceSetupLiveCamera"))
                    } else {
                        VStack(spacing: 8) {
                            ProgressView()
                                .controlSize(.small)
                            Text(L10n.text("DeviceSetupCameraStarting"))
                                .font(.system(size: 12, weight: .medium))
                                .foregroundStyle(.white.opacity(0.85))
                        }
                        .environment(\.colorScheme, .dark)
                        .accessibilityElement(children: .ignore)
                        .accessibilityLabel(L10n.text("DeviceSetupCameraStartingLabel"))
                    }
                }
                .frame(width: 320, height: 180)
                .background(.black)
                .clipShape(RoundedRectangle(cornerRadius: 8))

                if let countdownRemaining = model.countdownRemaining {
                    Text(countdownRemaining.formatted())
                        .font(.system(size: 48, weight: .bold, design: .rounded))
                        .monospacedDigit()
                        .foregroundStyle(.white)
                        .frame(width: 100, height: 100)
                        .background(.black.opacity(0.78), in: Circle())
                        .overlay {
                            Circle().strokeBorder(.white.opacity(0.35), lineWidth: 2)
                        }
                        .accessibilityElement()
                        .accessibilityLabel(L10n.text("DeviceSetupRecordingCountdown"))
                        .accessibilityValue(L10n.count("PickerSeconds", countdownRemaining))
                        .accessibilityAddTraits(.updatesFrequently)
                }
            }
            controls
            if let cue {
                Text(cue)
                    .font(.system(size: 12, weight: .medium))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .frame(width: 320, alignment: .leading)
                    .help(cue)
                    .accessibilityLabel(L10n.format("SetupRecordingCue", cue))
            }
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
            elapsed = currentElapsed()
        }
        .onReceive(timer) { _ in
            elapsed = currentElapsed()
        }
    }

    private var controls: some View {
        HStack(spacing: 8) {
            CapturePanelDragArea().frame(width: 22, height: 28)
            Circle()
                .fill(isRecording && pausedAt == nil ? Color.red : Color.secondary)
                .frame(width: 10, height: 10)
                .accessibilityHidden(true)

            Text(formattedTime)
                .monospacedDigit()
                .foregroundStyle(.primary)
                .font(.system(size: 13, weight: .medium))
                .accessibilityLabel(L10n.text("SetupElapsedTime"))
                .accessibilityValue(isRecording ? formattedTime : L10n.text("DeviceSetupStartsAfterCountdown"))

            Spacer(minLength: 0)

            Image(systemName: recordsMicrophone ? "mic.fill" : "mic.slash.fill")
                .font(.system(size: 12))
                .foregroundStyle(.primary.opacity(recordsMicrophone ? 0.8 : 0.45))
                .help(recordsMicrophone ? L10n.text("DeviceSetupRecordingMic") : L10n.text("DeviceSetupNotRecordingMic"))
                .accessibilityLabel(recordsMicrophone ? L10n.text("DeviceSetupMicRecording") : L10n.text("DeviceSetupMicOff"))

            Button(pausedAt == nil ? L10n.text("SetupPause") : L10n.text("SetupResume")) {
                guard let startedAt = model.startedAt else { return }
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
            .accessibilityLabel(pausedAt == nil ? L10n.text("DeviceSetupPauseRecording") : L10n.text("DeviceSetupResumeRecording"))
            .disabled(!isRecording)

            controlButton(title: L10n.text("DeviceSetupStartOver"), systemName: "arrow.counterclockwise", tint: .gray, action: onRestart)
                .accessibilityHint(L10n.text("DeviceSetupStartOverHint"))
                .disabled(!isRecording)

            controlButton(title: L10n.text("SetupDiscard"), systemName: "trash.fill", tint: .gray, action: onDiscard)
                .keyboardShortcut(.delete, modifiers: [])
                .accessibilityHint(L10n.text("DeviceSetupDiscardHint"))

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
                ? L10n.text("SetupStop")
                : L10n.format("SetupStopShortcut", settings.hotKeyBinding(for: .stopRecording).displayString))
            .accessibilityLabel(L10n.text("SetupStop"))
            .accessibilityHint(L10n.text("DeviceSetupStopHint"))
            .disabled(!isRecording)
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

    private func currentElapsed() -> TimeInterval {
        guard let startedAt = model.startedAt else { return 0 }
        return (pausedAt ?? Date()).timeIntervalSince(startedAt) - pausedDuration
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
