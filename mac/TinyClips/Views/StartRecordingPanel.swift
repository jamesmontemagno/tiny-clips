import AppKit
import SwiftUI
import AVFoundation

class StartRecordingPanel: CaptureBarPanel {
    struct MicrophoneSelection {
        let enabled: Bool
        let deviceID: String
    }

    struct WebcamSelection {
        let enabled: Bool
        let deviceID: String
        let shape: String
        var corner: String
        let size: String
    }

    /// What a plan segment asks of this recording. Its choices replace the saved ones in the panel
    /// for this recording only; the saved settings are not changed.
    struct SegmentSetup {
        var cue: String
        var systemAudio: Bool?
        var microphone: Bool?
        var microphoneDeviceID: String?
        var webcam: Bool?
        var webcamDeviceID: String?
        var notices: [String]
    }

    /// The arguments are: output audio, microphone, webcam, mouse click visuals, shortcuts, the video
    /// time limit in minutes, and the GIF take duration.
    private var onStart: ((Bool, MicrophoneSelection, WebcamSelection, Bool, Bool, Int, GifTakeDuration) -> Void)?
    private var onCancel: (() -> Void)?
    private let microphonePreview = MicrophoneSetupMonitor()
    private var isDismissed = false
    private var allowsKeyFocus = false

    override var canBecomeKey: Bool { allowsKeyFocus }

    /// `forStudio` says the recording was started with Studio Recording. The panel shows that
    /// and does not change it.
    convenience init(
        captureType: CaptureType,
        forStudio: Bool = false,
        target: CaptureTarget? = nil,
        segment: SegmentSetup? = nil,
        gifCapacity: GifCapacity? = nil,
        gifNotice: String? = nil,
        onStart: @escaping (Bool, MicrophoneSelection, WebcamSelection, Bool, Bool, Int, GifTakeDuration) -> Void,
        onCancel: @escaping () -> Void
    ) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 520, height: 44),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        self.onStart = onStart
        self.onCancel = onCancel
        self.allowsKeyFocus = captureType == .video
        self.isReleasedWhenClosed = false
        self.level = .floating
        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = true
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.isMovableByWindowBackground = true

        let settings = CaptureSettings.shared
        let availableMicrophones = MicrophoneDeviceCatalog.availableOptions()
        let availableWebcams = WebcamDeviceCatalog.availableOptions()
        let resolvedMicrophoneID: String = {
            let saved = settings.selectedMicrophoneID
            guard !saved.isEmpty, availableMicrophones.contains(where: { $0.id == saved }) else {
                if !saved.isEmpty {
                    settings.selectedMicrophoneID = ""
                }
                return ""
            }
            return saved
        }()
        let resolvedWebcamID: String = {
            let saved = settings.selectedWebcamID
            guard !saved.isEmpty, availableWebcams.contains(where: { $0.id == saved }) else {
                if !saved.isEmpty {
                    settings.selectedWebcamID = ""
                }
                return ""
            }
            return saved
        }()
        let segmentMicrophoneID = segment?.microphoneDeviceID.flatMap { id in
            availableMicrophones.contains { $0.id == id } ? id : nil
        }
        let segmentWebcamID = segment?.webcamDeviceID.flatMap { id in
            availableWebcams.contains { $0.id == id } ? id : nil
        }
        let hostingView = NSHostingView(rootView: StartRecordingView(
            microphonePreview: microphonePreview,
            captureType: captureType,
            systemAudio: segment?.systemAudio ?? settings.recordAudio,
            microphone: segment?.microphone ?? settings.recordMicrophone,
            selectedMicrophoneID: segmentMicrophoneID ?? resolvedMicrophoneID,
            availableMicrophones: availableMicrophones,
            webcamEnabled: segment?.webcam ?? settings.webcamEnabled,
            selectedWebcamID: segmentWebcamID ?? resolvedWebcamID,
            webcamShape: settings.webcamShape,
            webcamCorner: settings.webcamCorner,
            webcamSize: settings.webcamSize,
            availableWebcams: availableWebcams,
            mouseClicksEnabled: captureType == .video && forStudio
                ? settings.studioShowClickHighlights
                : settings.shouldShowMouseClickVisuals(for: captureType),
            target: target,
            isStudioRecording: captureType == .video && forStudio,
            segmentCue: segment?.cue,
            segmentNotices: segment?.notices ?? [],
            gifCapacity: captureType == .gif ? gifCapacity : nil,
            gifNotice: gifNotice,
            isSetupWindow: { [weak self] window in window === self },
            onStart: { [weak self] systemAudio, microphone, webcam, mouseClicksEnabled, shortcuts, videoTimeLimitMinutes, gifDuration in
                guard let panel = self, let onStart = panel.onStart else { return }
                panel.onStart = nil
                panel.onCancel = nil
                panel.orderOut(nil)
                Task { @MainActor in
                    await panel.microphonePreview.finish()
                    guard !panel.isDismissed else { return }
                    onStart(systemAudio, microphone, webcam, mouseClicksEnabled, shortcuts, videoTimeLimitMinutes, gifDuration)
                }
            },
            onCancel: { [weak self] in
                guard let panel = self, let onCancel = panel.onCancel else { return }
                panel.onStart = nil
                panel.onCancel = nil
                panel.orderOut(nil)
                Task { @MainActor in
                    await panel.microphonePreview.finish()
                    guard !panel.isDismissed else { return }
                    onCancel()
                }
            }
        ))
        let fittingSize = hostingView.fittingSize
        self.setContentSize(fittingSize)
        self.contentView = hostingView
    }

    func show(at position: FloatingPanelPosition? = nil) {
        place(at: position)
        if allowsKeyFocus {
            makeKeyAndOrderFront(nil)
            NSApp.activate()
        } else {
            orderFront(nil)
        }
    }

    func dismiss() {
        // A Record/Cancel still awaiting preview cleanup must not act on a replacement setup.
        isDismissed = true
        orderOut(nil)
        let preview = microphonePreview
        Task { @MainActor in await preview.finish() }
    }
}

private struct StartRecordingView: View {
    @ObservedObject var microphonePreview: MicrophoneSetupMonitor

    let captureType: CaptureType
    @State var systemAudio: Bool
    @State var microphone: Bool
    @State var selectedMicrophoneID: String
    let availableMicrophones: [MicrophoneDeviceOption]
    @State var webcamEnabled: Bool
    @State var selectedWebcamID: String
    @State var webcamShape: String
    @State var webcamCorner: String
    @State var webcamSize: String
    let availableWebcams: [WebcamDeviceOption]
    /// What the recording starts with. A Studio recording never draws clicks into its video, so
    /// there this is whether the project starts with click highlights on.
    @State var mouseClicksEnabled: Bool
    let target: CaptureTarget?
    /// The recording was started with Studio Recording and opens in Tiny Clips Studio. Chosen
    /// in the menu, not here: the panel only says so.
    let isStudioRecording: Bool
    /// "Segment N of M — Title" when this records a segment of a Studio plan.
    let segmentCue: String?
    /// What the segment asked for that is not here, so it is not used silently.
    let segmentNotices: [String]
    /// What a GIF of this area can hold at the current frame rate; nil for video.
    let gifCapacity: GifCapacity?
    /// Why the last Record was refused because the GIF no longer fit.
    let gifNotice: String?
    let isSetupWindow: (NSWindow) -> Bool
    let onStart: (Bool, StartRecordingPanel.MicrophoneSelection, StartRecordingPanel.WebcamSelection, Bool, Bool, Int, GifTakeDuration) -> Void
    let onCancel: () -> Void

    /// Tracks that the user tried to enable an input but was blocked by a denied
    /// permission. When the app regains focus (e.g. after granting access in System
    /// Settings) the toggle is re-applied automatically.
    @State private var pendingMicrophoneEnable = false
    @State private var pendingWebcamEnable = false
    @State private var gifDuration: GifTakeDuration = .manual
    @State private var showsGifInfo = false
    @State private var recordShortcuts = false
    @State private var shortcutPermissionMissing = false

    private var canStart: Bool {
        guard let gifCapacity else { return true }
        return gifCapacity.fits(gifDuration)
    }

    private func gifDurationLabel(_ duration: GifTakeDuration) -> String {
        switch duration {
        case .manual:
            guard let gifCapacity, gifCapacity.canRecord else { return L10n.text("SetupManual") }
            let seconds = Int(gifCapacity.manualLimitSeconds.rounded(.down))
            return seconds < 1 ? L10n.text("SetupManualSubsecond") : L10n.format("SetupManualLimit", seconds)
        case .fiveSeconds: return L10n.format("SetupSeconds", 5)
        case .tenSeconds: return L10n.format("SetupSeconds", 10)
        }
    }

    private func gifDurationSpokenLabel(_ duration: GifTakeDuration) -> String {
        switch duration {
        case .manual:
            guard let gifCapacity, gifCapacity.canRecord else { return L10n.text("SetupManual") }
            let seconds = Int(gifCapacity.manualLimitSeconds.rounded(.down))
            if seconds < 1 { return L10n.text("SetupManualSubsecondSpoken") }
            if seconds == 1 { return L10n.text("SetupManualOneSpoken") }
            return L10n.format("SetupManualLimitSpoken", seconds)
        case .fiveSeconds: return L10n.format("SetupSecondsSpoken", 5)
        case .tenSeconds: return L10n.format("SetupSecondsSpoken", 10)
        }
    }

    /// Explains, before Record, any preset this area can't hold.
    private var gifCapacityNote: String? {
        if let gifNotice { return gifNotice }
        guard let gifCapacity else { return nil }
        return gifCapacity.unavailableReason(for: .fiveSeconds) ?? gifCapacity.unavailableReason(for: .tenSeconds)
    }

    private var webcamShapeLabel: String {
        switch webcamShape.lowercased() {
        case "rectangle":
            return L10n.text("SetupRectangle")
        case "rounded", "roundedrectangle":
            return L10n.text("SetupRounded")
        default:
            return L10n.text("SetupCircle")
        }
    }

    private var webcamCornerLabel: String {
        switch webcamCorner.lowercased() {
        case "topleft":
            return L10n.text("SetupTopLeft")
        case "topright":
            return L10n.text("SetupTopRight")
        case "bottomleft":
            return L10n.text("SetupBottomLeft")
        default:
            return L10n.text("SetupBottomRight")
        }
    }

    private var webcamSizeLabel: String {
        switch webcamSize.lowercased() {
        case "small":
            return L10n.text("SetupSmall")
        case "large":
            return L10n.text("SetupLarge")
        default:
            return L10n.text("SetupMedium")
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            if let segmentCue {
                Text(segmentCue)
                    .font(.system(size: 12, weight: .semibold))
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .frame(width: 440, alignment: .leading)
                    .help(segmentCue)
                    .accessibilityLabel(L10n.format("SetupRecordingCue", segmentCue))
                    .accessibilityAddTraits(.isHeader)
            }
            ForEach(segmentNotices, id: \.self) { notice in
                Label(notice, systemImage: "exclamationmark.triangle.fill")
                    .font(.system(size: 11))
                    .foregroundStyle(.orange)
                    .lineLimit(2)
                    .frame(width: 440, alignment: .leading)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityLabel(L10n.format("SetupUnavailable", notice))
            }
            controls
        }
        .modifier(CaptureBarChrome())
        .fixedSize()
        .onAppear {
            updateMicrophonePreview()
            // Pre-warm permissions for any inputs that are already enabled (e.g. from
            // saved settings) so the system prompt doesn't interrupt the countdown.
            if captureType == .video && microphone {
                prewarmMicrophonePermission()
            }
            if captureType == .video && webcamEnabled {
                prewarmCameraPermission()
            }
        }
        .onChange(of: microphone) { _, _ in updateMicrophonePreview() }
        .onChange(of: selectedMicrophoneID) { _, _ in updateMicrophonePreview() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            // The user may have flipped a permission in System Settings; re-apply any
            // toggle they intended to enable once access has been granted.
            reapplyPendingPermissionsOnReturn()
            updateMicrophonePreview()
        }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didBecomeKeyNotification)) { notification in
            if let window = notification.object as? NSWindow, isSetupWindow(window) {
                reapplyShortcutPermissionOnReturn()
            }
        }
    }

    private var controls: some View {
        HStack(spacing: 8) {
            if captureType != .gif {
                // System audio toggle
                Button {
                    systemAudio.toggle()
                } label: {
                    Image(systemName: systemAudio ? "speaker.wave.2.fill" : "speaker.slash.fill")
                        .font(.system(size: 13))
                        .foregroundStyle(systemAudio ? .white : .primary.opacity(0.5))
                        .frame(width: 28, height: 28)
                        .background(systemAudio ? .blue : .primary.opacity(0.12))
                        .clipShape(RoundedRectangle(cornerRadius: 6))
                }
                .buttonStyle(.plain)
                .help(systemAudio ? L10n.text("SetupOutputOn") : L10n.text("SetupOutputOff"))
                .accessibilityLabel(L10n.text("SetupOutput"))
                .accessibilityValue(systemAudio ? L10n.text("SetupOn") : L10n.text("SetupOff"))
                .accessibilityHint(L10n.text("SetupOutputHint"))

                // Microphone toggle
                Button {
                    if microphone {
                        microphone = false
                        pendingMicrophoneEnable = false
                    } else {
                        enableMicrophoneRequestingPermission(openSettingsIfDenied: true)
                    }
                } label: {
                    Image(systemName: microphone ? "mic.fill" : "mic.slash.fill")
                        .font(.system(size: 13))
                        .foregroundStyle(microphone ? .white : .primary.opacity(0.5))
                        .frame(width: 28, height: 28)
                        .background(microphone ? .blue : .primary.opacity(0.12))
                        .clipShape(RoundedRectangle(cornerRadius: 6))
                }
                .buttonStyle(.plain)
                .help(microphone ? L10n.text("SetupMicrophoneOn") : L10n.text("SetupMicrophoneOff"))
                .accessibilityLabel(L10n.text("SetupMicrophone"))
                .accessibilityValue(microphone ? L10n.text("SetupOn") : L10n.text("SetupOff"))
                .accessibilityHint(L10n.text("SetupMicrophoneHint"))

                if captureType == .video && (microphone || pendingMicrophoneEnable) {
                    MicrophoneInputMeter(monitor: microphonePreview)
                        .padding(.leading, -4)
                }
            }

            if captureType == .video {
                if webcamEnabled {
                    WebcamSetupPreview(deviceID: selectedWebcamID)
                        .frame(width: 80, height: 45)
                        .clipShape(RoundedRectangle(cornerRadius: 6))
                        .accessibilityLabel(L10n.text("SetupWebcamPreview"))
                }

                Button {
                    if webcamEnabled {
                        webcamEnabled = false
                    } else {
                        enableWebcamRequestingPermission()
                    }
                } label: {
                    Image(systemName: webcamEnabled ? "video.fill.badge.checkmark" : "video.slash.fill")
                        .font(.system(size: 13))
                        .foregroundStyle(webcamEnabled ? .white : .primary.opacity(0.5))
                        .frame(width: 28, height: 28)
                        .background(webcamEnabled ? .blue : .primary.opacity(0.12))
                        .clipShape(RoundedRectangle(cornerRadius: 6))
                }
                .buttonStyle(.plain)
                .help(webcamEnabled ? L10n.text("SetupWebcamOn") : L10n.text("SetupWebcamOff"))
                .accessibilityLabel(L10n.text("SetupWebcamOverlay"))
                .accessibilityValue(webcamEnabled ? L10n.text("SetupOn") : L10n.text("SetupOff"))
                .accessibilityHint(L10n.text("SetupWebcamHint"))
            }

            if let gifCapacity {
                Menu {
                    ForEach(GifTakeDuration.allCases) { duration in
                        Toggle(gifDurationLabel(duration), isOn: Binding(
                            get: { gifDuration == duration },
                            set: { if $0 { gifDuration = duration } }
                        ))
                        .disabled(!gifCapacity.fits(duration))
                        .accessibilityLabel(gifDurationSpokenLabel(duration))
                    }
                } label: {
                    Label(gifDurationLabel(gifDuration), systemImage: "stopwatch")
                        .font(.system(size: 12, weight: .medium))
                        .lineLimit(1)
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
                .help(L10n.text("SetupGifLengthHelp"))
                .accessibilityLabel(L10n.text("SetupGifLength"))
                .accessibilityValue(gifDurationSpokenLabel(gifDuration))
                .accessibilityHint(L10n.text("SetupGifLengthHint"))

                if let gifCapacityNote {
                    Button { showsGifInfo.toggle() } label: {
                        Image(systemName: gifCapacity.canRecord && gifNotice == nil ? "info.circle" : "exclamationmark.circle")
                            .font(.system(size: 14, weight: .medium))
                            .frame(width: 24, height: 28)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .help(gifCapacityNote)
                    .accessibilityLabel(L10n.text("SetupGifLimit"))
                    .accessibilityValue(gifCapacityNote)
                    .popover(isPresented: $showsGifInfo) {
                        Text(gifCapacityNote)
                            .fixedSize(horizontal: false, vertical: true)
                            .frame(width: 250, alignment: .leading)
                            .padding(14)
                    }
                }
            }

            // Mouse click visuals toggle (Pro only). A Studio recording keeps clicks as a layer
            // and never draws them into its video; there it only sets whether the new project
            // starts with click highlights on.
            Button {
                mouseClicksEnabled.toggle()
            } label: {
                Image(systemName: "cursorarrow.rays")
                    .font(.system(size: 13))
                    .foregroundStyle(mouseClicksEnabled ? .white : .primary.opacity(0.5))
                    .frame(width: 28, height: 28)
                    .background(mouseClicksEnabled ? .blue : .primary.opacity(0.12))
                    .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .help(mouseClicksHelp)
            .accessibilityLabel(isStudioRecording ? L10n.text("SetupStudioClicks") : L10n.text("SetupMouseClicks"))
            .accessibilityValue(mouseClicksEnabled ? L10n.text("SetupOn") : L10n.text("SetupOff"))
            .accessibilityHint(isStudioRecording
                ? L10n.text("SetupStudioClicksHint")
                : L10n.text("SetupMouseClicksHint"))

            if captureType == .video {
                recordingSettings
            }

            if isStudioRecording {
                // Not a control: it says which of the two menu commands this recording came from.
                Label { Text(verbatim: "Studio") } icon: { Image(systemName: "square.stack.3d.up.fill") }
                    .font(.system(size: 11, weight: .medium))
                    .foregroundStyle(.primary.opacity(0.75))
                    .padding(.horizontal, 6)
                    .help(L10n.text("SetupStudioHelp"))
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(L10n.text("SetupStudioRecording"))
            }

            if let area = target?.windowAreaSelection {
                Label(area.wasClipped ? L10n.text("SetupWindowClipped") : L10n.text("SetupWindowFixed"), systemImage: "viewfinder.rectangular")
                    .font(.system(size: 11, weight: .medium))
                    .help(L10n.text("SetupWindowAreaHelp"))
                    .accessibilityHint(L10n.text("SetupWindowAreaHelp"))
            } else if let window = target?.window {
                Label(L10n.text("SetupWindowOnly"), systemImage: "macwindow")
                    .font(.system(size: 11, weight: .medium))
                    .help(window.title ?? L10n.text("SetupWindowOnlyHelp"))
                    .accessibilityValue(window.title ?? L10n.text("SetupSelectedWindow"))
            }

            Divider()
                .frame(height: 20)
                .overlay(.primary.opacity(0.2))

            // Start button
            Button {
                onStart(
                    systemAudio,
                    .init(enabled: microphone, deviceID: selectedMicrophoneID),
                    .init(
                        enabled: webcamEnabled,
                        deviceID: selectedWebcamID,
                        shape: webcamShape,
                        corner: webcamCorner,
                        size: webcamSize
                    ),
                    mouseClicksEnabled,
                    isStudioRecording && recordShortcuts,
                    CaptureSettings.shared.videoRecordingTimeLimitMinutes,
                    gifDuration
                )
            } label: {
                HStack(spacing: 5) {
                    Circle()
                        .fill(.red)
                        .frame(width: 10, height: 10)
                    Text(L10n.text("SetupRecord"))
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(.white)
                }
                .padding(.horizontal, 14)
                .padding(.vertical, 8)
                .background(.red.opacity(0.8))
                .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .keyboardShortcut(.defaultAction)
            .disabled(!canStart)
            .opacity(canStart ? 1 : 0.5)
            .accessibilityHint(
                segmentCue != nil
                    ? L10n.text("SetupSegmentRecordHint")
                    : isStudioRecording
                    ? L10n.text("SetupStudioRecordHint")
                    : L10n.text("SetupRecordHint")
            )

            // Cancel button
            Button {
                onCancel()
            } label: {
                Image(systemName: "xmark")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.primary.opacity(0.6))
                    .frame(width: 24, height: 24)
                    .background(.primary.opacity(0.1))
                    .clipShape(RoundedRectangle(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .help(L10n.text("SetupCancel"))
            .keyboardShortcut(.cancelAction)
            .accessibilityLabel(L10n.text("SetupCancelRecording"))
            .accessibilityHint(L10n.text("SetupCancelHint"))
        }
    }

    // MARK: - Recording Settings

    private var recordingSettings: some View {
        Menu {
            Picker(selection: $selectedMicrophoneID) {
                Text(L10n.text("SetupSystemDefault")).tag("")
                ForEach(availableMicrophones) { device in
                    Text(device.name).tag(device.id)
                }
            } label: {
                Label(L10n.text("SetupMicrophone"), systemImage: "mic")
            }
            .pickerStyle(.menu)

            if webcamEnabled {
                Picker(selection: $selectedWebcamID) {
                    Text(L10n.text("SetupSystemDefault")).tag("")
                    ForEach(availableWebcams) { device in
                        Text(device.name).tag(device.id)
                    }
                } label: {
                    Label(L10n.text("SetupWebcam"), systemImage: "video")
                }
                .pickerStyle(.menu)

                Divider()

                Picker(L10n.text("SetupShape"), selection: $webcamShape) {
                    Text(L10n.text("SetupCircle")).tag("circle")
                    Text(L10n.text("SetupRoundedRectangle")).tag("rounded")
                    Text(L10n.text("SetupRectangle")).tag("rectangle")
                }
                Picker(L10n.text("SetupCorner"), selection: $webcamCorner) {
                    Text(L10n.text("SetupTopLeft")).tag("topLeft")
                    Text(L10n.text("SetupTopRight")).tag("topRight")
                    Text(L10n.text("SetupBottomLeft")).tag("bottomLeft")
                    Text(L10n.text("SetupBottomRight")).tag("bottomRight")
                }
                Picker(L10n.text("SetupSize"), selection: $webcamSize) {
                    Text(L10n.text("SetupSmall")).tag("small")
                    Text(L10n.text("SetupMedium")).tag("medium")
                    Text(L10n.text("SetupLarge")).tag("large")
                }
            }

            if isStudioRecording {
                Divider()
                Toggle(isOn: Binding(
                    get: { recordShortcuts },
                    set: { enabled in
                        recordShortcuts = enabled && (CGPreflightListenEventAccess() || CGRequestListenEventAccess())
                        shortcutPermissionMissing = enabled && !recordShortcuts
                    }
                )) {
                    Label(L10n.text("SetupShowShortcuts"), systemImage: "keyboard")
                }
                .accessibilityHint(L10n.text("SetupShortcutsHint"))
                Text(L10n.text("SetupShortcutsNote"))
                if shortcutPermissionMissing {
                    Text(L10n.text("SetupInputMonitoringOff"))
                    Button(L10n.text("SetupOpenInputMonitoring"), systemImage: "gear") {
                        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent") {
                            NSWorkspace.shared.open(url)
                        }
                    }
                }
            }
        } label: {
            Image(systemName: shortcutPermissionMissing ? "exclamationmark.triangle" : "gearshape.fill")
                .font(.system(size: 13))
                .frame(width: 28, height: 28)
                .background(.primary.opacity(0.12), in: RoundedRectangle(cornerRadius: 6))
        }
        .menuStyle(.borderlessButton)
        .fixedSize()
        .help(L10n.format("SetupRecordingSettingsHelp", settingsSummary))
        .accessibilityLabel(L10n.text("SetupRecordingSettings"))
        .accessibilityValue(settingsSummary)
    }

    private var mouseClicksHelp: String {
        if isStudioRecording {
            return mouseClicksEnabled ? L10n.text("SetupStudioClicksOn") : L10n.text("SetupStudioClicksOff")
        }
        return mouseClicksEnabled ? L10n.text("SetupMouseClicksOn") : L10n.text("SetupMouseClicksOff")
    }

    private var settingsSummary: String {
        let deviceName = availableMicrophones.first { $0.id == selectedMicrophoneID }?.name ?? L10n.text("SetupSystemDefault")
        var summary = [microphone
            ? L10n.format("SetupMicrophoneSummary", deviceName)
            : L10n.format("SetupMicrophoneOffSummary", deviceName)]
        if webcamEnabled {
            summary.append(L10n.format("SetupWebcamSummary", webcamShapeLabel, webcamCornerLabel, webcamSizeLabel))
        }
        if isStudioRecording {
            summary.append(shortcutPermissionMissing
                ? L10n.text("SetupInputMonitoringOff")
                : recordShortcuts ? L10n.text("SetupShortcutsOn") : L10n.text("SetupShortcutsOff"))
        }
        return summary.joined(separator: " ")
    }

    // MARK: - Permission Handling

    private func updateMicrophonePreview() {
        microphonePreview.update(enabled: captureType == .video && microphone, deviceID: selectedMicrophoneID)
    }

    /// Enables the microphone toggle, requesting permission first. If access was
    /// previously denied, optionally routes the user to System Settings since the
    /// system can no longer present the prompt.
    private func enableMicrophoneRequestingPermission(openSettingsIfDenied: Bool) {
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized:
            microphone = true
        case .notDetermined:
            Task { @MainActor in
                microphone = await PermissionManager.shared.requestMicrophonePermission()
                pendingMicrophoneEnable = !microphone
                updateMicrophonePreview()
            }
        case .denied, .restricted:
            microphone = false
            if openSettingsIfDenied {
                pendingMicrophoneEnable = true
                PermissionManager.shared.openMicrophoneSettings()
            }
        @unknown default:
            break
        }
    }

    /// Enables the webcam overlay, requesting camera permission first. Webcam
    /// recordings include the microphone by default, so this also ensures
    /// microphone permission once the camera is authorized.
    private func enableWebcamRequestingPermission() {
        switch AVCaptureDevice.authorizationStatus(for: .video) {
        case .authorized:
            webcamEnabled = true
            enableMicrophoneRequestingPermission(openSettingsIfDenied: false)
        case .notDetermined:
            Task { @MainActor in
                guard await PermissionManager.shared.requestCameraPermission() else { return }
                webcamEnabled = true
                enableMicrophoneRequestingPermission(openSettingsIfDenied: false)
            }
        case .denied, .restricted:
            webcamEnabled = false
            pendingWebcamEnable = true
            PermissionManager.shared.openCameraSettings()
        @unknown default:
            break
        }
    }

    /// Re-applies any input the user intended to enable but that was blocked by a
    /// denied permission, now that the app is active again and the permission may
    /// have been granted in System Settings.
    private func reapplyPendingPermissionsOnReturn() {
        reapplyShortcutPermissionOnReturn()

        if pendingWebcamEnable,
           AVCaptureDevice.authorizationStatus(for: .video) == .authorized {
            pendingWebcamEnable = false
            webcamEnabled = true
            enableMicrophoneRequestingPermission(openSettingsIfDenied: false)
        }

        if pendingMicrophoneEnable,
           AVCaptureDevice.authorizationStatus(for: .audio) == .authorized {
            pendingMicrophoneEnable = false
            microphone = true
        }
    }

    private func reapplyShortcutPermissionOnReturn() {
        if shortcutPermissionMissing, CGPreflightListenEventAccess() {
            shortcutPermissionMissing = false
            recordShortcuts = true
        }
    }

    /// Requests microphone permission ahead of time when the toggle is already on,
    /// without nudging the user to System Settings on appear.
    private func prewarmMicrophonePermission() {
        if AVCaptureDevice.authorizationStatus(for: .audio) == .notDetermined {
            Task { @MainActor in
                microphone = await PermissionManager.shared.requestMicrophonePermission()
                pendingMicrophoneEnable = !microphone
                updateMicrophonePreview()
            }
        }
    }

    /// Requests camera permission ahead of time when the webcam toggle is already on.
    private func prewarmCameraPermission() {
        if AVCaptureDevice.authorizationStatus(for: .video) == .notDetermined {
            Task { @MainActor in
                webcamEnabled = await PermissionManager.shared.requestCameraPermission()
                if webcamEnabled {
                    prewarmMicrophonePermission()
                }
            }
        }
    }

}

struct WebcamSetupPreview: NSViewRepresentable {
    let deviceID: String
    var videoGravity: AVLayerVideoGravity = .resizeAspectFill
    var onCreate: ((WebcamSetupPreviewView) -> Void)? = nil

    func makeNSView(context: Context) -> WebcamSetupPreviewView {
        let view = WebcamSetupPreviewView(deviceID: deviceID, videoGravity: videoGravity)
        onCreate?(view)
        return view
    }

    func updateNSView(_ view: WebcamSetupPreviewView, context: Context) {
        view.useCamera(deviceID: deviceID)
    }

    static func dismantleNSView(_ view: WebcamSetupPreviewView, coordinator: ()) {
        view.stop()
    }
}

final class WebcamSetupPreviewView: NSView {
    private let capture = WebcamSetupCapture()
    private var isStopped = false

    init(deviceID: String, videoGravity: AVLayerVideoGravity) {
        super.init(frame: .zero)
        wantsLayer = true
        let previewLayer = AVCaptureVideoPreviewLayer(session: capture.session)
        previewLayer.videoGravity = videoGravity
        layer = previewLayer
        useCamera(deviceID: deviceID)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    override func layout() {
        super.layout()
        layer?.frame = bounds
    }

    func useCamera(deviceID: String) {
        Task { @MainActor [weak self] in
            guard let self, !self.isStopped else { return }
            guard await PermissionManager.shared.requestCameraPermission(), !self.isStopped else { return }
            capture.useCamera(deviceID)
        }
    }

    func stop(onStopped: (@Sendable () -> Void)? = nil) {
        isStopped = true
        capture.stop(onStopped: onStopped)
    }
}

/// Serializes preview reconfiguration and release, including when SwiftUI replaces the preview view.
private final class WebcamSetupCapture: @unchecked Sendable {
    let session = AVCaptureSession()
    private static let queue = DispatchQueue(label: "com.tinyclips.webcam-setup-preview")
    private var requestedDeviceID: String?

    func useCamera(_ deviceID: String) {
        Self.queue.async {
            guard self.requestedDeviceID != deviceID else { return }
            self.requestedDeviceID = deviceID
            let device = WebcamDeviceCatalog.device(for: deviceID) ?? AVCaptureDevice.default(for: .video)
            guard let device, let input = try? AVCaptureDeviceInput(device: device) else { return }
            self.session.beginConfiguration()
            self.session.inputs.forEach(self.session.removeInput)
            if self.session.canAddInput(input) {
                self.session.addInput(input)
            }
            self.session.commitConfiguration()
            if !self.session.isRunning {
                self.session.startRunning()
            }
        }
    }

    func stop(onStopped: (@Sendable () -> Void)?) {
        Self.queue.async {
            self.requestedDeviceID = nil
            if self.session.isRunning {
                self.session.stopRunning()
            }
            self.session.inputs.forEach(self.session.removeInput)
            onStopped?()
        }
    }
}
