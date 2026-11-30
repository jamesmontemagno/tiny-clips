import AppKit
import AVFoundation
import Combine
import SwiftUI

/// Confirms a camera-only take before it records: a live preview, the camera and microphone to use, and the
/// segment it is for. It is shown every time, even when the plan names the devices.
final class CameraTakeSetupPanel: NSPanel {
    private var onRecord: ((CameraTakeSetupChoice) -> Void)?
    private var onCancel: (() -> Void)?
    private var livePreview: WebcamSetupPreviewView?

    override var canBecomeKey: Bool { true }

    convenience init(
        cue: String,
        transcript: String?,
        notices: [String],
        cameras: [WebcamDeviceOption],
        microphones: [MicrophoneDeviceOption],
        initial: CameraTakeSetupChoice,
        onRecord: @escaping (CameraTakeSetupChoice) -> Void,
        onCancel: @escaping () -> Void
    ) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 360, height: 360),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        self.onRecord = onRecord
        self.onCancel = onCancel
        self.title = "Camera take setup"
        self.isReleasedWhenClosed = false
        self.level = .floating
        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = true
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.isMovableByWindowBackground = true
        self.sharingType = .none

        let hostingView = NSHostingView(rootView: CameraTakeSetupView(
            cue: cue,
            transcript: transcript,
            notices: notices,
            cameras: cameras,
            microphones: microphones,
            initial: initial,
            onPreview: { [weak self] view in
                self?.livePreview?.stop()
                self?.livePreview = view
            },
            onRecord: { [weak self] choice in
                guard let panel = self, let onRecord = panel.onRecord else { return }
                panel.onRecord = nil
                panel.onCancel = nil
                onRecord(choice)
            },
            onCancel: { [weak self] in
                guard let panel = self, let onCancel = panel.onCancel else { return }
                panel.onRecord = nil
                panel.onCancel = nil
                onCancel()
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

    func dismiss() async {
        onRecord = nil
        onCancel = nil
        orderOut(nil)
        let preview = livePreview
        livePreview = nil
        contentView = nil
        // The countdown may be off. Wait for device release, not just for the panel to disappear.
        if let preview {
            await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
                preview.stop { continuation.resume() }
            }
        }
    }
}

private struct CameraTakeSetupView: View {
    @Environment(\.colorScheme) private var colorScheme

    private enum CameraAccess {
        case unknown
        case granted
        case denied
    }

    private static let contentWidth: CGFloat = 320
    private static let microphoneDeniedNotice = "Microphone access is off for TinyClips, so this take records without sound."

    let cue: String
    let transcript: String?
    let notices: [String]
    let onPreview: (WebcamSetupPreviewView) -> Void
    let onRecord: (CameraTakeSetupChoice) -> Void
    let onCancel: () -> Void

    @State private var cameras: [WebcamDeviceOption]
    @State private var microphones: [MicrophoneDeviceOption]
    @State private var selectedCameraID: String
    @State private var selectedMicrophoneID: String
    @State private var microphoneEnabled: Bool
    @State private var cameraAccess: CameraAccess
    @State private var microphoneNotice: String?
    @State private var microphoneRequestPending = false
    /// The user wants the microphone on but access was denied. Re-applied when the app becomes active
    /// again, because they may have allowed it in System Settings.
    @State private var pendingMicrophoneEnable = false

    init(
        cue: String,
        transcript: String?,
        notices: [String],
        cameras: [WebcamDeviceOption],
        microphones: [MicrophoneDeviceOption],
        initial: CameraTakeSetupChoice,
        onPreview: @escaping (WebcamSetupPreviewView) -> Void,
        onRecord: @escaping (CameraTakeSetupChoice) -> Void,
        onCancel: @escaping () -> Void
    ) {
        self.cue = cue
        self.transcript = transcript
        self.notices = notices
        self.onPreview = onPreview
        self.onRecord = onRecord
        self.onCancel = onCancel
        _cameras = State(initialValue: cameras)
        _microphones = State(initialValue: microphones)
        _selectedCameraID = State(initialValue: initial.cameraID)
        _selectedMicrophoneID = State(initialValue: initial.microphoneID)
        _microphoneEnabled = State(initialValue: initial.microphoneEnabled)
        _cameraAccess = State(initialValue: Self.currentCameraAccess())
    }

    private static func currentCameraAccess() -> CameraAccess {
        switch AVCaptureDevice.authorizationStatus(for: .video) {
        case .authorized:
            return .granted
        case .denied, .restricted:
            return .denied
        default:
            return .unknown
        }
    }

    private var hasCamera: Bool {
        !cameras.isEmpty || AVCaptureDevice.default(for: .video) != nil
    }

    private var canRecord: Bool {
        cameraAccess == .granted && hasCamera && !microphoneRequestPending
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Label("Camera only", systemImage: "video")
                .font(.headline)
                .accessibilityAddTraits(.isHeader)
            Text(cue)
                .foregroundStyle(.secondary)
                .lineLimit(2)
                .fixedSize(horizontal: false, vertical: true)
                .help(cue)
                .accessibilityLabel("Camera take for \(cue)")

            ForEach(notices, id: \.self) { notice in
                Label(notice, systemImage: "exclamationmark.triangle.fill")
                    .font(.system(size: 11))
                    .foregroundStyle(.orange)
                    .lineLimit(3)
                    .frame(width: Self.contentWidth, alignment: .leading)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityLabel("Unavailable: \(notice)")
            }

            HStack(alignment: .top, spacing: 14) {
                VStack(alignment: .leading, spacing: 8) {
                    preview
                    cameraRow
                    microphoneRow
                }
                if let transcript {
                    CameraTakePrompter(transcript: transcript, recording: false)
                        .frame(width: Self.contentWidth, height: 236)
                }
            }

            if let microphoneNotice {
                VStack(alignment: .leading, spacing: 4) {
                    Label(microphoneNotice, systemImage: "exclamationmark.triangle.fill")
                        .font(.system(size: 11))
                        .foregroundStyle(.orange)
                        .lineLimit(3)
                        .fixedSize(horizontal: false, vertical: true)
                        .accessibilityLabel("Microphone: \(microphoneNotice)")
                    Button("Open System Settings") {
                        PermissionManager.shared.openMicrophoneSettings()
                    }
                    .accessibilityHint("Opens the Microphone privacy settings.")
                }
                .frame(width: Self.contentWidth, alignment: .leading)
            }

            Divider()
            buttons
        }
        .padding(14)
        .frame(width: (transcript == nil ? Self.contentWidth : Self.contentWidth * 2 + 14) + 28)
        .fixedSize(horizontal: false, vertical: true)
        .background {
            RoundedRectangle(cornerRadius: 12)
                .fill(colorScheme == .dark ? Color.black.opacity(0.85) : Color.white.opacity(0.95))
                .shadow(color: .black.opacity(0.15), radius: 8, x: 0, y: 2)
                .overlay {
                    RoundedRectangle(cornerRadius: 12)
                        .strokeBorder(.primary.opacity(0.15), lineWidth: 0.5)
                }
        }
        .task {
            await prepareInputs()
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            refreshAfterReturn()
        }
        .onReceive(
            NotificationCenter.default.publisher(for: AVCaptureDevice.wasConnectedNotification)
                .receive(on: DispatchQueue.main)
        ) { _ in
            refreshDevices()
        }
        .onReceive(
            NotificationCenter.default.publisher(for: AVCaptureDevice.wasDisconnectedNotification)
                .receive(on: DispatchQueue.main)
        ) { _ in
            refreshDevices()
        }
    }

    @ViewBuilder
    private var preview: some View {
        if cameraAccess == .granted && hasCamera {
            WebcamSetupPreview(deviceID: selectedCameraID, videoGravity: .resizeAspect, onCreate: onPreview)
                .frame(width: Self.contentWidth, height: 180)
                .background(.black)
                .clipShape(RoundedRectangle(cornerRadius: 8))
                .accessibilityLabel("Camera preview")
        } else {
            VStack(spacing: 8) {
                Image(systemName: "video.slash.fill")
                    .font(.system(size: 22))
                    .foregroundStyle(.primary.opacity(0.5))
                    .accessibilityHidden(true)
                Text(previewMessage)
                    .font(.system(size: 12))
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
                if cameraAccess == .denied {
                    Button("Open System Settings") {
                        PermissionManager.shared.openCameraSettings()
                    }
                    .accessibilityHint("Opens the Camera privacy settings.")
                }
            }
            .padding(12)
            .frame(width: Self.contentWidth, height: 180)
            .background {
                RoundedRectangle(cornerRadius: 8)
                    .fill(.primary.opacity(0.08))
            }
            .accessibilityElement(children: .contain)
        }
    }

    private var previewMessage: String {
        switch cameraAccess {
        case .denied:
            return "Camera access is off for TinyClips. Allow it in System Settings to record this segment."
        case .unknown:
            return "Waiting for camera access…"
        case .granted:
            return "No camera is connected. Connect one to record this segment."
        }
    }

    private var cameraRow: some View {
        HStack(spacing: 8) {
            Text("Camera")
                .font(.system(size: 12, weight: .medium))
                .frame(width: 64, alignment: .leading)
                .accessibilityHidden(true)
            Picker("Camera", selection: $selectedCameraID) {
                Text("System Default").tag("")
                ForEach(cameras) { device in
                    Text(device.name).tag(device.id)
                }
            }
            .labelsHidden()
            .pickerStyle(.menu)
            .frame(maxWidth: .infinity)
            .help("Choose the camera for this take.")
            .accessibilityLabel("Camera")
        }
        .frame(width: Self.contentWidth)
    }

    private var microphoneRow: some View {
        HStack(spacing: 8) {
            Toggle("Microphone", isOn: microphoneBinding)
                .toggleStyle(.checkbox)
                .font(.system(size: 12, weight: .medium))
                .frame(width: 84, alignment: .leading)
                .help(microphoneEnabled ? "Microphone: ON" : "Microphone: OFF")
                .accessibilityHint("Records sound from the microphone with this take.")
            if microphoneEnabled {
                Picker("Microphone input", selection: $selectedMicrophoneID) {
                    Text("System Default").tag("")
                    ForEach(microphones) { device in
                        Text(device.name).tag(device.id)
                    }
                }
                .labelsHidden()
                .pickerStyle(.menu)
                .frame(maxWidth: .infinity)
                .help("Choose the microphone input device.")
                .accessibilityLabel("Microphone input")
            } else {
                Spacer(minLength: 0)
            }
        }
        .frame(width: Self.contentWidth)
    }

    private var buttons: some View {
        HStack(spacing: 8) {
            Spacer(minLength: 0)

            Button("Cancel", action: onCancel)
                .keyboardShortcut(.cancelAction)
                .accessibilityHint("Closes this panel without recording.")

            Button(action: record) {
                Label("Record", systemImage: "record.circle")
            }
            .buttonStyle(.borderedProminent)
            .keyboardShortcut(.defaultAction)
            .disabled(!canRecord)
            .accessibilityHint("Records the camera for this segment. The recording becomes the segment's active take.")
        }
        .controlSize(.large)
    }

    private var microphoneBinding: Binding<Bool> {
        Binding(
            get: { microphoneEnabled },
            set: { newValue in
                if newValue {
                    enableMicrophone()
                } else {
                    microphoneEnabled = false
                    microphoneNotice = nil
                    pendingMicrophoneEnable = false
                }
            }
        )
    }

    private func record() {
        onRecord(CameraTakeSetupChoice(
            cameraID: selectedCameraID,
            microphoneID: selectedMicrophoneID,
            microphoneEnabled: microphoneEnabled
        ))
    }

    /// Asks for camera access when the panel opens, and for the microphone when it starts out on.
    @MainActor
    private func prepareInputs() async {
        if cameraAccess == .unknown {
            let granted = await PermissionManager.shared.requestCameraPermission()
            guard !Task.isCancelled else { return }
            cameraAccess = granted ? .granted : .denied
        }
        if microphoneEnabled {
            enableMicrophone()
        }
    }

    /// Turns the microphone on if access allows it. A denial turns it off with a notice, and recording can
    /// still go ahead without sound.
    private func enableMicrophone() {
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized:
            microphoneEnabled = true
            microphoneNotice = nil
            pendingMicrophoneEnable = false
        case .notDetermined:
            microphoneEnabled = true
            microphoneRequestPending = true
            Task { @MainActor in
                let granted = await PermissionManager.shared.requestMicrophonePermission()
                microphoneRequestPending = false
                microphoneEnabled = granted
                microphoneNotice = granted ? nil : Self.microphoneDeniedNotice
                pendingMicrophoneEnable = !granted
            }
        default:
            microphoneEnabled = false
            microphoneNotice = Self.microphoneDeniedNotice
            pendingMicrophoneEnable = true
        }
    }

    private func refreshAfterReturn() {
        cameraAccess = Self.currentCameraAccess()
        if pendingMicrophoneEnable, AVCaptureDevice.authorizationStatus(for: .audio) == .authorized {
            enableMicrophone()
        }
        refreshDevices()
    }

    private func refreshDevices() {
        cameras = WebcamDeviceCatalog.availableOptions()
        microphones = MicrophoneDeviceCatalog.availableOptions()
        if !selectedCameraID.isEmpty, !cameras.contains(where: { $0.id == selectedCameraID }) {
            selectedCameraID = ""
        }
        if !selectedMicrophoneID.isEmpty, !microphones.contains(where: { $0.id == selectedMicrophoneID }) {
            selectedMicrophoneID = ""
        }
    }
}

@MainActor
enum CameraTakePanelPlacement {
    static func position(_ panel: NSPanel, near saved: NSPoint?) {
        let screen = saved.flatMap { point in NSScreen.screens.first { $0.frame.contains(point) } } ?? NSScreen.main
        guard let work = screen?.visibleFrame else { return }
        let size = panel.frame.size
        let preferred = saved ?? NSPoint(x: work.midX - size.width / 2, y: work.maxY - size.height - 60)
        panel.setFrameOrigin(NSPoint(
            x: max(work.minX, min(preferred.x, work.maxX - size.width)),
            y: max(work.minY, min(preferred.y, work.maxY - size.height))
        ))
    }
}

/// A local reader, never an input or a layer in the camera recording.
struct CameraTakePrompter: View {
    @ObservedObject private var settings = CaptureSettings.shared
    @State private var autoScroll = true
    let transcript: String
    let recording: Bool
    let paused: Bool

    init(transcript: String, recording: Bool, paused: Bool = false) {
        self.transcript = transcript
        self.recording = recording
        self.paused = paused
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text("Teleprompter")
                    .font(.headline)
                    .accessibilityAddTraits(.isHeader)
                Spacer()
                if recording && settings.teleprompterScrollSpeed > 0 {
                    Toggle("Auto-scroll", isOn: $autoScroll)
                        .toggleStyle(.checkbox)
                        .accessibilityLabel("Auto-scroll script")
                }
            }
            CameraTakeScriptReader(
                transcript: transcript,
                fontSize: (TeleprompterDisplaySize(rawValue: settings.teleprompterFontSize) ?? .medium).fontSize,
                speed: recording && autoScroll && !paused ? settings.teleprompterScrollSpeed : 0
            )
        }
        .padding(10)
        .background(.primary.opacity(0.06), in: RoundedRectangle(cornerRadius: 8))
    }
}

private struct CameraTakeScriptReader: NSViewRepresentable {
    let transcript: String
    let fontSize: CGFloat
    let speed: Double

    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeNSView(context: Context) -> NSScrollView {
        let scroll = NSTextView.scrollableTextView()
        scroll.drawsBackground = false
        scroll.autohidesScrollers = false
        if let text = scroll.documentView as? NSTextView {
            text.isEditable = false
            text.isSelectable = true
            text.drawsBackground = false
            text.textColor = .labelColor
            text.string = transcript
            text.setAccessibilityLabel("Teleprompter script")
            text.setAccessibilityHelp("Scroll to read. This text is not recorded.")
        }
        context.coordinator.scroll = scroll
        return scroll
    }

    func updateNSView(_ scroll: NSScrollView, context: Context) {
        if let text = scroll.documentView as? NSTextView, text.font?.pointSize != fontSize {
            text.font = .systemFont(ofSize: fontSize)
        }
        context.coordinator.setSpeed(speed)
    }

    static func dismantleNSView(_ scroll: NSScrollView, coordinator: Coordinator) {
        coordinator.setSpeed(0)
    }

    @MainActor
    final class Coordinator: NSObject {
        weak var scroll: NSScrollView?
        private var timer: Timer?
        private var speed: Double = 0
        private var fractionalOffset: CGFloat = 0

        func setSpeed(_ value: Double) {
            guard value != speed else { return }
            speed = value
            fractionalOffset = 0
            timer?.invalidate()
            timer = nil
            if speed > 0 {
                let timer = Timer(timeInterval: 1.0 / 30, target: self, selector: #selector(advance(_:)), userInfo: nil, repeats: true)
                RunLoop.main.add(timer, forMode: .common)
                self.timer = timer
            }
        }

        @objc private func advance(_ timer: Timer) {
            guard let scroll, let document = scroll.documentView else { return }
            let clip = scroll.contentView
            let offset = clip.bounds.minY
            fractionalOffset += speed / 30
            let step = floor(fractionalOffset)
            fractionalOffset -= step
            let next = min(document.bounds.height - clip.bounds.height, offset + step)
            guard next > offset else { return }
            clip.scroll(to: NSPoint(x: 0, y: next))
            scroll.reflectScrolledClipView(clip)
        }
    }
}
