import AppKit
import ScreenCaptureKit
import SwiftUI

class ScreenPickerWindow: NSPanel {
    private var didComplete = false
    private var onComplete: ((NSScreen?) -> Void)?
    private var localMonitor: Any?
    private var globalMonitor: Any?
    private var capturedScreens: [NSScreen] = []
    private var previewTask: Task<Void, Never>?

    override var canBecomeKey: Bool { true }

    convenience init(
        frozenFrames: [CGDirectDisplayID: FrozenDisplayFrame]? = nil,
        onComplete: @escaping (NSScreen?) -> Void
    ) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 400, height: 300),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        self.onComplete = onComplete
        self.isReleasedWhenClosed = false
        self.hidesOnDeactivate = false
        self.level = .floating
        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = true
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]

        let screens = NSScreen.screens
        self.capturedScreens = screens
        let screenInfos = Self.buildScreenInfos(screens: screens, maxSize: CGSize(width: 480, height: 260))
        let previews = ScreenPickerPreviews()
        if let frozenFrames {
            for screenInfo in screenInfos {
                guard let displayID = screenInfo.displayID, let frame = frozenFrames[displayID] else {
                    previews.byIndex[screenInfo.index] = .unavailable
                    continue
                }
                previews.byIndex[screenInfo.index] = .available(frame.image)
            }
        }

        let hostingView = NSHostingView(rootView: ScreenPickerView(
            screens: screenInfos,
            previews: previews,
            onSelect: { [weak self] index in
                guard let self, index < self.capturedScreens.count else { return }
                let screen = self.capturedScreens[index]
                self.finish(with: screen)
            },
            onCancel: { [weak self] in
                self?.finish(with: nil)
            }
        ))
        let fittingSize = hostingView.fittingSize
        self.setContentSize(fittingSize)
        self.contentView = hostingView
        if frozenFrames == nil {
            previewTask = Task {
                await Self.loadPreviews(for: screenInfos, into: previews)
            }
        }
    }

    func show() {
        if let screen = NSScreen.main {
            let x = screen.frame.midX - frame.width / 2
            let y = screen.frame.midY - frame.height / 2
            setFrameOrigin(NSPoint(x: x, y: y))
        }
        makeKeyAndOrderFront(nil)

        localMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self else { return event }
            if self.handleKeyDown(event) {
                return nil
            }
            return event
        }
        globalMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
            _ = self?.handleKeyDown(event)
        }
    }

    override func keyDown(with event: NSEvent) {
        if handleKeyDown(event) {
            return
        }
        super.keyDown(with: event)
    }

    private func finish(with screen: NSScreen?) {
        guard !didComplete, let callback = onComplete else { return }
        didComplete = true
        onComplete = nil
        previewTask?.cancel()
        previewTask = nil
        if let localMonitor {
            NSEvent.removeMonitor(localMonitor)
            self.localMonitor = nil
        }
        if let globalMonitor {
            NSEvent.removeMonitor(globalMonitor)
            self.globalMonitor = nil
        }
        orderOut(nil)
        contentView = nil
        callback(screen)
    }

    private func handleKeyDown(_ event: NSEvent) -> Bool {
        if event.keyCode == 53 {
            finish(with: nil)
            return true
        }

        guard let key = event.charactersIgnoringModifiers?.trimmingCharacters(in: .whitespacesAndNewlines),
              let number = Int(key),
              number >= 1,
              number <= capturedScreens.count else {
            return false
        }

        finish(with: capturedScreens[number - 1])
        return true
    }

    private static func loadPreviews(for screens: [ScreenInfo], into previews: ScreenPickerPreviews) async {
        guard !Task.isCancelled else { return }
        let content: SCShareableContent
        do {
            content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: false)
        } catch {
            guard !Task.isCancelled else { return }
            NSLog("Display previews unavailable: %@", error.localizedDescription)
            for screen in screens {
                previews.byIndex[screen.index] = .unavailable
            }
            return
        }

        let excludedBundleIDs = CaptureSettings.shared.screenshotExcludedApplicationBundleIdentifiers
        let excludedApps = content.applications.filter {
            $0.processID == ProcessInfo.processInfo.processIdentifier || excludedBundleIDs.contains($0.bundleIdentifier)
        }
        for screen in screens {
            guard !Task.isCancelled else { return }
            guard let display = content.displays.first(where: { $0.displayID == screen.displayID }) else {
                NSLog("Preview unavailable for display %d: ScreenCaptureKit could not find the display.", screen.displayNumber)
                previews.byIndex[screen.index] = .unavailable
                continue
            }

            let filter = SCContentFilter(display: display, excludingApplications: excludedApps, exceptingWindows: [])
            let pixelWidth = CGFloat(display.width)
            let pixelHeight = CGFloat(display.height)
            let scale = min(1, 768 / max(pixelWidth, pixelHeight, 1))
            let config = SCStreamConfiguration()
            config.width = max(1, Int((pixelWidth * scale).rounded()))
            config.height = max(1, Int((pixelHeight * scale).rounded()))
            config.scalesToFit = true
            config.showsCursor = false

            do {
                let image = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
                guard !Task.isCancelled else { return }
                previews.byIndex[screen.index] = .available(image)
            } catch {
                guard !Task.isCancelled else { return }
                NSLog("Preview unavailable for display %d: %@", screen.displayNumber, error.localizedDescription)
                previews.byIndex[screen.index] = .unavailable
            }
        }
    }

    // MARK: - Build Screen Layout

    private static func buildScreenInfos(screens: [NSScreen], maxSize: CGSize) -> [ScreenInfo] {
        guard !screens.isEmpty else { return [] }

        var minX = CGFloat.infinity, minY = CGFloat.infinity
        var maxX = -CGFloat.infinity, maxY = -CGFloat.infinity
        for screen in screens {
            minX = min(minX, screen.frame.minX)
            minY = min(minY, screen.frame.minY)
            maxX = max(maxX, screen.frame.maxX)
            maxY = max(maxY, screen.frame.maxY)
        }

        let totalWidth = maxX - minX
        let totalHeight = maxY - minY
        let gap: CGFloat = 4
        let gapCountX = CGFloat(screens.count - 1) // approximate gap allocation
        let scale = min((maxSize.width - gapCountX * gap) / totalWidth, maxSize.height / totalHeight)

        return screens.enumerated().map { index, screen in
            // Flip Y for SwiftUI (top-left origin)
            let scaledFrame = CGRect(
                x: (screen.frame.minX - minX) * scale,
                y: (maxY - screen.frame.maxY) * scale,
                width: max(1, screen.frame.width * scale - gap),
                height: max(1, screen.frame.height * scale - gap)
            )

            return ScreenInfo(
                index: index,
                displayNumber: index + 1,
                displayID: CaptureRegion.fullScreen(for: screen)?.displayID,
                resolution: "\(Int(screen.frame.width))×\(Int(screen.frame.height))",
                scaledFrame: scaledFrame,
                isMain: screen == NSScreen.main
            )
        }
    }
}

// MARK: - Screen Info

private struct ScreenInfo: Identifiable {
    let index: Int
    let displayNumber: Int
    let displayID: CGDirectDisplayID?
    let resolution: String
    let scaledFrame: CGRect
    let isMain: Bool

    var id: Int { index }
}

private enum ScreenPickerPreview {
    case available(CGImage)
    case unavailable
}

private final class ScreenPickerPreviews: ObservableObject {
    @Published var byIndex: [Int: ScreenPickerPreview] = [:]
}

// MARK: - Screen Picker View

private struct ScreenPickerView: View {
    let screens: [ScreenInfo]
    @ObservedObject var previews: ScreenPickerPreviews
    let onSelect: (Int) -> Void
    let onCancel: () -> Void
    @State private var hoveredIndex: Int?

    private var arrangementSize: CGSize {
        var maxX: CGFloat = 0
        var maxY: CGFloat = 0
        for screen in screens {
            maxX = max(maxX, screen.scaledFrame.maxX)
            maxY = max(maxY, screen.scaledFrame.maxY)
        }
        return CGSize(width: maxX, height: maxY)
    }

    var body: some View {
        VStack(spacing: 16) {
            Text(L10n.text("PickerChooseDisplay"))
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(.white)

            ZStack(alignment: .topLeading) {
                // Invisible spacer to force ZStack to the full arrangement size
                Color.clear
                    .frame(width: arrangementSize.width, height: arrangementSize.height)

                ForEach(screens) { screen in
                    Button {
                        onSelect(screen.index)
                    } label: {
                        ScreenCard(
                            info: screen,
                            preview: previews.byIndex[screen.index],
                            isHovered: hoveredIndex == screen.index
                        )
                    }
                    .buttonStyle(.plain)
                    .offset(x: screen.scaledFrame.minX, y: screen.scaledFrame.minY)
                    .onHover { hovering in
                        hoveredIndex = hovering ? screen.index : nil
                    }
                    .help(screen.isMain
                        ? L10n.text("PickerMainDisplayTip")
                        : L10n.format("PickerDisplayTip", screen.displayNumber))
                    .accessibilityLabel(L10n.format("PickerDisplay", screen.displayNumber))
                    .accessibilityValue(screen.isMain
                        ? L10n.format("PickerMainResolution", screen.resolution)
                        : screen.resolution)
                    .accessibilityHint(L10n.text("PickerDisplayHint"))
                }
            }

            Text(L10n.text("PickerDisplayShortcuts"))
                .font(.system(size: 11))
                .foregroundStyle(.white.opacity(0.7))
        }
        .padding(24)
        .fixedSize()
        .background {
            RoundedRectangle(cornerRadius: 12)
                .fill(.black.opacity(0.85))
                .overlay {
                    RoundedRectangle(cornerRadius: 12)
                        .strokeBorder(.white.opacity(0.2), lineWidth: 0.5)
                }
        }
    }
}

// MARK: - Screen Card

private struct ScreenCard: View {
    let info: ScreenInfo
    let preview: ScreenPickerPreview?
    let isHovered: Bool

    var body: some View {
        ZStack {
            Color.gray.opacity(0.2)

            if case let .available(image)? = preview {
                Image(decorative: image, scale: 1)
                    .resizable()
                    .scaledToFit()
            } else {
                Text(preview == nil ? L10n.text("PickerLoadingPreview") : L10n.text("PickerPreviewUnavailable"))
                    .font(.system(size: 10))
                    .foregroundStyle(.white.opacity(0.8))
                    .lineLimit(2)
                    .multilineTextAlignment(.center)
                    .minimumScaleFactor(0.75)
                    .padding(.horizontal, 4)
                    .padding(.bottom, 30)
                    .accessibilityHidden(true)
            }
        }
        .frame(width: info.scaledFrame.width, height: info.scaledFrame.height)
        .overlay(alignment: .bottom) {
            VStack(spacing: 2) {
                HStack(spacing: 4) {
                    Text(L10n.format("PickerDisplay", info.displayNumber))
                        .font(.system(size: 11, weight: .semibold))
                    if info.isMain {
                        Text(L10n.text("PickerMain"))
                            .font(.system(size: 9, weight: .medium))
                            .padding(.horizontal, 4)
                            .padding(.vertical, 1)
                            .background(.white.opacity(0.2))
                            .clipShape(RoundedRectangle(cornerRadius: 4))
                    }
                }
                Text(info.resolution)
                    .font(.system(size: 10))
                    .foregroundStyle(.white.opacity(0.8))
            }
            .foregroundStyle(.white)
            .lineLimit(1)
            .minimumScaleFactor(0.8)
            .padding(.horizontal, 6)
            .padding(.vertical, 4)
            .background(.black.opacity(0.8), in: RoundedRectangle(cornerRadius: 5))
            .padding(4)
        }
        .clipShape(RoundedRectangle(cornerRadius: 8))
        .overlay {
            RoundedRectangle(cornerRadius: 8)
                .strokeBorder(
                    isHovered ? Color.accentColor : .white.opacity(0.3),
                    lineWidth: isHovered ? 2 : 1
                )
        }
    }
}
