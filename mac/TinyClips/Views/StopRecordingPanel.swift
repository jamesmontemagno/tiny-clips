import AppKit
import AVFoundation
import Combine
import SwiftUI

final class WebcamPreviewPanel: NSPanel {
    private let captureFrame: CGRect
    private let onCornerChange: (String) -> Void
    private var corner: String
    private let margin: CGFloat

    init(
        session: AVCaptureSession,
        selection: StartRecordingPanel.WebcamSelection,
        region: CaptureRegion,
        onCornerChange: @escaping (String) -> Void
    ) {
        let captureFrame = Self.captureFrame(for: region)
        let margin = min(16, min(captureFrame.width, captureFrame.height) * 0.1)
        let previewSize = Self.previewSize(for: selection, in: captureFrame, session: session, margin: margin)
        self.captureFrame = captureFrame
        self.corner = selection.corner
        self.onCornerChange = onCornerChange
        self.margin = margin

        super.init(
            contentRect: NSRect(origin: .zero, size: previewSize),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )

        isReleasedWhenClosed = false
        level = .floating
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]

        let preview = WebcamPreviewView(session: session, size: previewSize)
        preview.onDragEnd = { [weak self] in self?.finishDrag() }
        let radius: CGFloat
        switch selection.shape.lowercased() {
        case "circle": radius = previewSize.width / 2
        case "rounded", "roundedrectangle": radius = min(previewSize.width, previewSize.height) * 0.12
        default: radius = 0
        }
        preview.layer?.cornerRadius = radius
        preview.layer?.masksToBounds = true
        preview.layer?.borderColor = NSColor.white.withAlphaComponent(0.8).cgColor
        preview.layer?.borderWidth = 2
        preview.setAccessibilityElement(true)
        preview.setAccessibilityLabel(L10n.text("SetupDragWebcam"))
        preview.setAccessibilityCustomActions([
            accessibilityAction(named: L10n.text("SetupMoveTopLeft"), corner: "topLeft"),
            accessibilityAction(named: L10n.text("SetupMoveTopRight"), corner: "topRight"),
            accessibilityAction(named: L10n.text("SetupMoveBottomLeft"), corner: "bottomLeft"),
            accessibilityAction(named: L10n.text("SetupMoveBottomRight"), corner: "bottomRight")
        ])
        contentView = preview

#if DEBUG
        assert(Self.nearestCorner(for: CGPoint(x: 9, y: 9), in: CGRect(x: 0, y: 0, width: 10, height: 10)) == "topRight")
#endif
    }

    func show() {
        snap(to: corner)
        orderFront(nil)
    }

    private func finishDrag() {
        changeCorner(to: Self.nearestCorner(
            for: CGPoint(x: frame.midX, y: frame.midY),
            in: captureFrame
        ))
    }

    private func changeCorner(to corner: String) {
        self.corner = corner
        snap(to: corner)
        onCornerChange(corner)
    }

    private func accessibilityAction(named name: String, corner: String) -> NSAccessibilityCustomAction {
        NSAccessibilityCustomAction(name: name) { [weak self] in
            guard let self else { return false }
            self.changeCorner(to: corner)
            return true
        }
    }

    private func snap(to corner: String) {
        let isLeft = corner.lowercased().hasSuffix("left")
        let isTop = corner.lowercased().hasPrefix("top")
        setFrameOrigin(NSPoint(
            x: isLeft ? captureFrame.minX + margin : captureFrame.maxX - frame.width - margin,
            y: isTop ? captureFrame.maxY - frame.height - margin : captureFrame.minY + margin
        ))
    }

    private static func nearestCorner(for point: CGPoint, in frame: CGRect) -> String {
        let vertical = point.y >= frame.midY ? "top" : "bottom"
        let horizontal = point.x >= frame.midX ? "Right" : "Left"
        return vertical + horizontal
    }

    private static func captureFrame(for region: CaptureRegion) -> CGRect {
        guard let screen = NSScreen.screens.first(where: {
            ($0.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) == region.displayID
        }) else {
            return NSScreen.main?.frame ?? .zero
        }

        return CGRect(
            x: screen.frame.minX + region.sourceRect.minX,
            y: screen.frame.maxY - region.sourceRect.maxY,
            width: region.sourceRect.width,
            height: region.sourceRect.height
        )
    }

    private static func previewSize(
        for selection: StartRecordingPanel.WebcamSelection,
        in captureFrame: CGRect,
        session: AVCaptureSession,
        margin: CGFloat
    ) -> CGSize {
        let scale: CGFloat
        switch selection.size.lowercased() {
        case "small": scale = 0.18
        case "large": scale = 0.30
        default: scale = 0.24
        }
        let minDimension = min(captureFrame.width, captureFrame.height)
        let aspectRatio = selection.shape.lowercased() == "circle" ? 1 : cameraAspectRatio(for: session)
        let availableWidth = max(0, captureFrame.width - margin * 2)
        let availableHeight = max(0, captureFrame.height - margin * 2)
        let width = min(minDimension * scale, availableWidth, availableHeight * aspectRatio)
        return CGSize(
            width: width,
            height: width / aspectRatio
        )
    }

    private static func cameraAspectRatio(for session: AVCaptureSession) -> CGFloat {
        guard let input = session.inputs.compactMap({ $0 as? AVCaptureDeviceInput }).first else {
            return 16 / 9
        }
        let dimensions = CMVideoFormatDescriptionGetDimensions(input.device.activeFormat.formatDescription)
        guard dimensions.width > 0, dimensions.height > 0 else { return 16 / 9 }
        return CGFloat(dimensions.width) / CGFloat(dimensions.height)
    }
}

private final class WebcamPreviewView: NSView {
    private var dragStartMouse: NSPoint?
    private var dragStartOrigin: NSPoint?
    var onDragEnd: (() -> Void)?

    init(session: AVCaptureSession, size: CGSize) {
        super.init(frame: NSRect(origin: .zero, size: size))
        wantsLayer = true
        let previewLayer = AVCaptureVideoPreviewLayer(session: session)
        previewLayer.frame = bounds
        previewLayer.videoGravity = .resizeAspectFill
        layer?.addSublayer(previewLayer)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    override func mouseDown(with event: NSEvent) {
        dragStartMouse = NSEvent.mouseLocation
        dragStartOrigin = window?.frame.origin
    }

    override func mouseDragged(with event: NSEvent) {
        guard let dragStartMouse, let dragStartOrigin else { return }
        let mouse = NSEvent.mouseLocation
        window?.setFrameOrigin(NSPoint(
            x: dragStartOrigin.x + mouse.x - dragStartMouse.x,
            y: dragStartOrigin.y + mouse.y - dragStartMouse.y
        ))
    }

    override func mouseUp(with event: NSEvent) {
        dragStartMouse = nil
        dragStartOrigin = nil
        onDragEnd?()
    }
}

class StopRecordingPanel: CaptureBarPanel {
    override var canBecomeKey: Bool { true }

    convenience init(
        captureManager: CaptureManager,
        onPauseResume: @escaping () -> Void,
        onRestart: @escaping () -> Void,
        onDiscard: @escaping () -> Void,
        onStop: @escaping () -> Void
    ) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 500, height: 44),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        self.isReleasedWhenClosed = false
        self.level = .floating
        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = true
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.isMovableByWindowBackground = true

        let hostingView = NSHostingView(rootView: StopRecordingView(
            captureManager: captureManager,
            onPauseResume: onPauseResume,
            onRestart: onRestart,
            onDiscard: onDiscard,
            onStop: onStop
        ))
        self.setContentSize(hostingView.fittingSize)
        self.contentView = hostingView
    }

    /// Whether the panel is left out of recordings, so a press on it is not a click in the picture.
    var isOutsideCapture: Bool {
        sharingType == .none || !CaptureSettings.shared.includeTinyClipsInCapture
    }

    func show(at position: FloatingPanelPosition? = nil) {
        place(at: position)
        alphaValue = 1
        ignoresMouseEvents = false
        makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    /// Puts the panel on screen invisibly, so ScreenCaptureKit can name its window and the
    /// recording can leave it out before the first frame. `show` reveals it.
    func prepareHidden(at position: FloatingPanelPosition?) {
        sharingType = .none
        place(at: position)
        alphaValue = 0
        ignoresMouseEvents = true
        orderFront(nil)
    }
}

private struct StopRecordingView: View {
    @ObservedObject private var settings = CaptureSettings.shared

    @ObservedObject var captureManager: CaptureManager
    let onPauseResume: () -> Void
    let onRestart: () -> Void
    let onDiscard: () -> Void
    let onStop: () -> Void
    @State private var elapsed: TimeInterval = 0
    @State private var startDate = Date()
    @State private var pauseStartedAt: Date?

    private let timer = Timer.publish(every: 1, on: .main, in: .common).autoconnect()

    var body: some View {
        HStack(spacing: 10) {
            Circle()
                .fill(.red)
                .frame(width: 10, height: 10)
                .allowsHitTesting(false)

            ZStack(alignment: .leading) {
                Text("0:00:00")
                    .hidden()
                    .accessibilityHidden(true)
                Text(formattedTime)
                    .fixedSize(horizontal: true, vertical: false)
                    .accessibilityLabel(L10n.text("SetupElapsedTime"))
                    .accessibilityValue(formattedTime)
            }
            .monospacedDigit()
            .foregroundStyle(.primary)
            .font(.system(size: 13, weight: .medium))
            .allowsHitTesting(false)

            if let gifRemainingLabel = captureManager.gifClock?.remainingLabel {
                Text(gifRemainingLabel)
                    .font(.system(size: 12, weight: .medium))
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
                    .fixedSize()
                    .accessibilityLabel(L10n.text("SetupGifTimeRemaining"))
                    .accessibilityValue(gifRemainingLabel)
                    .allowsHitTesting(false)
            }
            if let segmentCue = captureManager.activeStudioSegment?.cue {
                Text(segmentCue)
                    .font(.system(size: 12, weight: .medium))
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .frame(maxWidth: 180)
                    .help(segmentCue)
                    .accessibilityLabel(L10n.format("SetupRecordingCue", segmentCue))
            }
            if captureManager.recordingSystemAudioEnabled {
                audioControlButton(
                    title: captureManager.isRecordingSystemAudioMuted ? L10n.text("SetupUnmuteSystem") : L10n.text("SetupMuteSystem"),
                    systemName: captureManager.isRecordingSystemAudioMuted ? "speaker.slash.fill" : "speaker.wave.2.fill",
                    isMuted: captureManager.isRecordingSystemAudioMuted,
                    action: captureManager.toggleRecordingSystemAudioMute
                )
            }

            if captureManager.recordingMicrophoneEnabled {
                audioControlButton(
                    title: captureManager.isRecordingMicrophoneMuted ? L10n.text("SetupUnmuteMic") : L10n.text("SetupMuteMic"),
                    systemName: captureManager.isRecordingMicrophoneMuted ? "mic.slash.fill" : "mic.fill",
                    isMuted: captureManager.isRecordingMicrophoneMuted,
                    action: captureManager.toggleRecordingMicrophoneMute
                )
                .help(captureManager.microphoneWarningMessage ?? captureManager.activeMicrophoneName ?? L10n.text("SetupRecordingMicrophone"))
            }

            if captureManager.canMarkRecordingMoments {
                markMomentButton
            }

            controlButton(
                title: captureManager.isRecordingPaused ? L10n.text("SetupResume") : L10n.text("SetupPause"),
                systemName: captureManager.isRecordingPaused ? "play.fill" : "pause.fill",
                tint: .blue,
                action: onPauseResume
            )
            .keyboardShortcut("p", modifiers: [])
            .accessibilityHint(captureManager.isRecordingPaused ? L10n.text("SetupResumeHint") : L10n.text("SetupPauseHint"))

            controlButton(title: L10n.text("SetupRestart"), systemName: "arrow.clockwise", tint: .orange, action: onRestart)
                .keyboardShortcut("r", modifiers: [])
                .accessibilityHint(L10n.text("SetupRestartHint"))

            controlButton(title: L10n.text("SetupDiscard"), systemName: "trash.fill", tint: .gray, action: onDiscard)
                .keyboardShortcut(.delete, modifiers: [])
                .accessibilityHint(L10n.text("SetupDiscardHint"))

            Button(action: onStop) {
                barButtonFace(fill: .red) {
                    Image(systemName: "stop.fill")
                        .foregroundStyle(.white)
                }
            }
            .buttonStyle(.plain)
            .keyboardShortcut(settings.hotKeyBinding(for: .stopRecording).swiftUIShortcut)
            .help(settings.hotKeyBinding(for: .stopRecording).isUnbound
                ? L10n.text("SetupStop")
                : L10n.format("SetupStopShortcut", settings.hotKeyBinding(for: .stopRecording).displayString))
            .accessibilityLabel(L10n.text("SetupStop"))
            .accessibilityHint(L10n.text("SetupStopHint"))
        }
        .modifier(CaptureBarChrome())
        .onReceive(timer) { _ in
            guard captureManager.gifClock == nil, !captureManager.isRecordingPaused else { return }
            elapsed = Date().timeIntervalSince(startDate)
        }
        .onChange(of: captureManager.isRecordingPaused) { _, paused in
            if paused {
                pauseStartedAt = Date()
            } else if let pauseStartedAt {
                startDate = startDate.addingTimeInterval(Date().timeIntervalSince(pauseStartedAt))
                self.pauseStartedAt = nil
            }
        }
    }

    private var formattedTime: String {
        CameraTakeTime.format(captureManager.gifClock?.elapsed ?? elapsed)
    }

    /// Marks stay out of the recording; the count in the button is the only visible confirmation.
    /// The count sits inside the button's face, so the button keeps the size of its neighbors and
    /// the panel keeps its width as the count grows.
    private var markMomentButton: some View {
        let count = captureManager.recordingMoments.count
        let paused = captureManager.isRecordingPaused
        return Button(action: captureManager.markRecordingMoment) {
            barButtonFace(fill: paused ? Color.gray : Color.purple) {
                HStack(spacing: 2) {
                    Image(systemName: count > 0 ? "flag.fill" : "flag")
                    if count > 0 {
                        Text("\(count)")
                            .font(.system(size: 10, weight: .bold))
                            .monospacedDigit()
                            .contentTransition(.numericText())
                            .lineLimit(1)
                            .minimumScaleFactor(0.6)
                            .accessibilityHidden(true)
                    }
                }
                .foregroundStyle(.white)
                .padding(.horizontal, 2)
                .animation(.snappy, value: count)
            }
        }
        .buttonStyle(.plain)
        .disabled(paused)
        .keyboardShortcut("m", modifiers: [])
        .accessibilityLabel(L10n.text("SetupMarkMoment"))
        .accessibilityValue(count == 0 ? L10n.text("SetupNoneMarked") : L10n.format("SetupMarked", count))
        .accessibilityHint(L10n.text("SetupMarkMomentHint"))
        .help(paused
            ? L10n.text("SetupMarkPaused")
            : L10n.text("SetupMarkHelp"))
    }

    private func controlButton(title: String, systemName: String, tint: Color, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            barButtonFace(fill: tint) {
                Image(systemName: systemName)
                    .foregroundStyle(.white)
            }
        }
        .buttonStyle(.plain)
        .accessibilityLabel(title)
        .help(title)
    }

    private func audioControlButton(title: String, systemName: String, isMuted: Bool, action: @escaping () -> Void) -> some View {
        SwiftUI.Button(action: { action() }, label: {
            barButtonFace(fill: isMuted ? Color.primary.opacity(0.12) : Color.blue) {
                Image(systemName: systemName)
                    .foregroundStyle(isMuted ? Color.primary.opacity(0.55) : Color.white)
            }
        })
        .buttonStyle(.plain)
        .accessibilityLabel(title)
        .accessibilityValue(isMuted ? L10n.text("SetupMuted") : L10n.text("SetupRecording"))
        .help(title)
    }

    /// The face every button in the bar shares, so none drifts from the others in size, corner
    /// radius, or the weight of its icon.
    private func barButtonFace<Content: View>(fill: Color, @ViewBuilder content: () -> Content) -> some View {
        content()
            .font(.system(size: 12))
            .frame(width: 28, height: 28)
            .background(fill)
            .clipShape(RoundedRectangle(cornerRadius: 6))
    }
}
