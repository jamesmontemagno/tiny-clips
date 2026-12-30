import AppKit
import SwiftUI

final class TeleprompterPanel: NSPanel {
    private static let positionXKey = "teleprompterPanelX"
    private static let positionYKey = "teleprompterPanelY"

    private var didPersistPosition = false
    private let scrollState: TeleprompterScrollState
    private let panelSize: NSSize
    override var canBecomeKey: Bool { true }

    init(
        transcript: String,
        scrollSpeed: Double,
        fontSize: TeleprompterDisplaySize,
        panelHeight: TeleprompterDisplaySize
    ) {
        let panelSize = NSSize(width: 600, height: panelHeight.panelHeight + 44)
        let scrollState = TeleprompterScrollState(scrollSpeed: scrollSpeed, viewportHeight: panelHeight.viewportHeight)
        self.panelSize = panelSize
        self.scrollState = scrollState
        super.init(
            contentRect: NSRect(origin: .zero, size: panelSize),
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
        sharingType = .none
        isMovableByWindowBackground = true

        let hostingView = NSHostingView(
            rootView: TeleprompterView(
                state: scrollState,
                transcript: transcript,
                panelSize: panelSize,
                viewportHeight: panelHeight.viewportHeight,
                fontSize: fontSize.fontSize
            )
        )
        title = L10n.text("NavTeleprompter")
        contentView = hostingView
    }

    func prepareHidden(relativeTo region: CaptureRegion?) {
        restorePosition(for: region)
        alphaValue = 0
        ignoresMouseEvents = true
        orderFront(nil)
    }

    func reveal() {
        alphaValue = 1
        ignoresMouseEvents = false
    }

    func pause() {
        scrollState.setRecordingPaused(true)
    }

    func resume() {
        scrollState.setRecordingPaused(false)
    }

    override func close() {
        scrollState.setRecordingPaused(true)
        persistPosition()
        super.close()
    }

    private func restorePosition(for region: CaptureRegion?) {
        let defaults = UserDefaults.standard
        if let x = defaults.object(forKey: Self.positionXKey) as? Double,
           let y = defaults.object(forKey: Self.positionYKey) as? Double {
            let origin = NSPoint(x: x, y: y)
            if Self.isUsableOrigin(origin, panelSize: frame.size) {
                setFrameOrigin(origin)
                return
            }
        }

        guard let screen = Self.screen(for: region) ?? NSScreen.main else { return }
        let frame = screen.frame
        setFrameOrigin(NSPoint(
            x: frame.midX - panelSize.width / 2,
            y: frame.maxY - panelSize.height - 120
        ))
    }

    private func persistPosition() {
        guard !didPersistPosition else { return }
        didPersistPosition = true
        let defaults = UserDefaults.standard
        defaults.set(Double(frame.origin.x), forKey: Self.positionXKey)
        defaults.set(Double(frame.origin.y), forKey: Self.positionYKey)
    }

    private static func isUsableOrigin(_ origin: NSPoint, panelSize: NSSize) -> Bool {
        let panelRect = NSRect(origin: origin, size: panelSize)
        return NSScreen.screens.contains { screen in
            let visibleIntersection = screen.visibleFrame.intersection(panelRect)
            return visibleIntersection.width >= 80 && visibleIntersection.height >= 40
        }
    }

    private static func screen(for region: CaptureRegion?) -> NSScreen? {
        guard let region else { return nil }
        return NSScreen.screens.first(where: {
            ($0.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) == region.displayID
        })
    }
}

final class TeleprompterScrollState: ObservableObject {
    @Published private(set) var scrollOffset: CGFloat = 0
    @Published private(set) var maximumOffset: CGFloat = 0
    @Published private(set) var recordingPaused = true
    @Published private(set) var readerPaused = false
    @Published var scrollSpeed: Double
    private let viewportHeight: CGFloat
    private var timer: Timer?
    private var lastTick: TimeInterval = 0

    init(scrollSpeed: Double, viewportHeight: CGFloat) {
        self.scrollSpeed = scrollSpeed > 0 ? min(max(scrollSpeed, 1), 100) : CaptureSettings.defaultTeleprompterScrollSpeed
        self.viewportHeight = viewportHeight
    }

    var playing: Bool {
        !recordingPaused && !readerPaused && scrollOffset < maximumOffset
    }

    func setContentHeight(_ height: CGFloat) {
        maximumOffset = max(0, height - viewportHeight)
        scrollOffset = min(scrollOffset, maximumOffset)
        updateTimer()
    }

    func setRecordingPaused(_ paused: Bool) {
        recordingPaused = paused
        updateTimer()
    }

    func togglePlayback() {
        if scrollOffset >= maximumOffset {
            restart()
        } else {
            readerPaused.toggle()
            updateTimer()
        }
    }

    func restart() {
        scrollOffset = 0
        readerPaused = false
        lastTick = ProcessInfo.processInfo.systemUptime
        updateTimer()
    }

    func advance(seconds: TimeInterval) {
        guard playing else { return }
        scrollOffset = min(maximumOffset, scrollOffset + scrollSpeed * seconds)
        if !playing { updateTimer() }
    }

    private func updateTimer() {
        guard playing else {
            timer?.invalidate()
            timer = nil
            return
        }
        guard timer == nil else { return }
        lastTick = ProcessInfo.processInfo.systemUptime
        let timer = Timer(timeInterval: 1.0 / 60, repeats: true) { [weak self] _ in
            guard let self else { return }
            let now = ProcessInfo.processInfo.systemUptime
            self.advance(seconds: now - self.lastTick)
            self.lastTick = now
        }
        self.timer = timer
        RunLoop.main.add(timer, forMode: .common)
    }
}

private struct TeleprompterView: View {
    @ObservedObject var state: TeleprompterScrollState
    let transcript: String
    let panelSize: NSSize
    let viewportHeight: CGFloat
    let fontSize: CGFloat

    var body: some View {
        VStack(spacing: 8) {
            Text(RecordingTeleprompter.displayText(transcript))
                .font(.system(size: fontSize, weight: .medium))
                .foregroundStyle(.white)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, 20)
                .padding(.vertical, 12)
                .frame(width: panelSize.width)
                .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { state.setContentHeight($0) }
                .offset(y: -state.scrollOffset)
                .frame(height: viewportHeight, alignment: .top)
                .clipped()

            HStack(spacing: 12) {
                let playbackLabel = state.playing ? L10n.text("DeviceSetupPauseScroll") : L10n.text("DeviceSetupPlayScroll")
                Button(action: state.togglePlayback) {
                    Image(systemName: state.playing ? "pause.fill" : "play.fill")
                        .frame(width: 20, height: 20)
                }
                .accessibilityLabel(playbackLabel)
                .help(playbackLabel)
                .disabled(state.recordingPaused || state.maximumOffset == 0)
                Button(action: state.restart) {
                    Image(systemName: "backward.end.fill").frame(width: 20, height: 20)
                }
                .accessibilityLabel(L10n.text("DeviceSetupRestartScroll"))
                .help(L10n.text("DeviceSetupRestartScroll"))
                .disabled(state.recordingPaused || state.maximumOffset == 0)
                let speed = Int(state.scrollSpeed)
                Text(L10n.text("StudioLabelSpeed"))
                Slider(value: $state.scrollSpeed, in: 1...100, step: 1)
                    .accessibilityLabel(L10n.text("DeviceSetupScrollSpeed"))
                    .accessibilityValue(speed == 1
                        ? L10n.format("DeviceSetupPointPerSecond", speed)
                        : L10n.format("DeviceSetupPointsPerSecond", speed))
                Text(L10n.format("DeviceSetupSpeedShort", speed))
                    .monospacedDigit()
                    .frame(width: 65, alignment: .trailing)
            }
            .padding(.horizontal, 16)
        }
        .frame(width: panelSize.width, height: panelSize.height)
        .preferredColorScheme(.dark)
        .background {
            RoundedRectangle(cornerRadius: 12)
                .fill(Color.black.opacity(0.7))
        }
    }
}
