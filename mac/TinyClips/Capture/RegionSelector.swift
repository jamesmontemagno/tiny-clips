import AppKit
import CoreMedia
import CoreVideo
import ScreenCaptureKit

struct RegionMagnifierState {
    private(set) var isActive = false
    private(set) var generation = 0

    mutating func setActive(_ active: Bool) {
        guard isActive != active else { return }
        isActive = active
        generation += 1
    }

    func activeAfterKeyDown(isRepeat: Bool) -> Bool {
        isRepeat ? isActive : !isActive
    }

    mutating func nextRequest() -> Int {
        generation += 1
        return generation
    }

    func accepts(_ token: Int) -> Bool {
        isActive && token == generation
    }
}

/// Snap-to-window for region selection (S). The App Sandbox blocks reading other apps' UI
/// elements, so macOS snaps to whole windows; Windows also snaps to panes via UI Automation.
enum RegionWindowSnap {
    /// Converts a ScreenCaptureKit / Window Server frame (top-left origin, Y down) to AppKit
    /// global coordinates (bottom-left origin of the primary screen, Y up).
    static func appKitFrame(fromWindowServerFrame frame: CGRect, primaryScreenHeight: CGFloat) -> CGRect {
        CGRect(x: frame.minX, y: primaryScreenHeight - frame.maxY, width: frame.width, height: frame.height)
    }

    /// The part of the topmost window under `point` that lies on `screen`, in AppKit global
    /// coordinates. `frontToBack` must be ordered frontmost first. Nil when no window is there.
    static func target(at point: CGPoint, frontToBack: [CGRect], screen: CGRect) -> CGRect? {
        guard screen.contains(point),
              let index = WindowPickerHitTesting.topmostIndex(in: frontToBack, containing: point)
        else { return nil }
        let clipped = frontToBack[index].intersection(screen)
        return clipped.isNull || clipped.isEmpty ? nil : clipped
    }
}

struct RegionMagnifierGeometry: Equatable {
    let screenFrame: CGRect
    let contentRect: CGRect
    let scale: CGFloat

    var pixelWidth: Int { max(1, Int((contentRect.width * scale).rounded())) }
    var pixelHeight: Int { max(1, Int((contentRect.height * scale).rounded())) }

    private func boundary(_ point: CGFloat, extent: CGFloat) -> CGFloat {
        let pixels = max(1, Int((extent * scale).rounded()))
        let raw = min(max(point * scale, 0), CGFloat(pixels))
        let edge = raw >= CGFloat(pixels - 1) ? CGFloat(pixels) : raw.rounded()
        return edge / scale
    }

    func sourceBoundary(forViewPoint point: CGPoint) -> CGPoint {
        CGPoint(
            x: boundary(point.x, extent: screenFrame.width),
            y: boundary(screenFrame.height - point.y, extent: screenFrame.height)
        )
    }

    func sourceRect(forViewRect rect: CGRect) -> CGRect {
        alignedSourceRect(CGRect(
            x: rect.minX, y: screenFrame.height - rect.maxY,
            width: rect.width, height: rect.height
        ))
    }

    func alignedSourceRect(_ rect: CGRect) -> CGRect {
        let topLeft = CGPoint(
            x: boundary(rect.minX, extent: screenFrame.width),
            y: boundary(rect.minY, extent: screenFrame.height)
        )
        let bottomRight = CGPoint(
            x: boundary(rect.maxX, extent: screenFrame.width),
            y: boundary(rect.maxY, extent: screenFrame.height)
        )
        return CGRect(
            x: topLeft.x, y: topLeft.y,
            width: max(0, bottomRight.x - topLeft.x),
            height: max(0, bottomRight.y - topLeft.y)
        )
    }

    func imageBoundary(forViewPoint point: CGPoint) -> CGPoint {
        let source = sourceBoundary(forViewPoint: point)
        return CGPoint(
            x: min(max(((source.x - contentRect.minX) * scale).rounded(), 0), CGFloat(pixelWidth)),
            y: min(max(((source.y - contentRect.minY) * scale).rounded(), 0), CGFloat(pixelHeight))
        )
    }

    func imagePixel(forViewPoint point: CGPoint) -> CGPoint {
        let sourceX = point.x
        let sourceY = screenFrame.height - point.y
        return CGPoint(
            x: min(max(floor((sourceX - contentRect.minX) * scale), 0), CGFloat(pixelWidth - 1)),
            y: min(max(floor((sourceY - contentRect.minY) * scale), 0), CGFloat(pixelHeight - 1))
        )
    }

    func sampleBounds(forViewPoint point: CGPoint, side: Int = 16) -> CGRect {
        let edge = imageBoundary(forViewPoint: point)
        let width = min(max(1, side), pixelWidth)
        let height = min(max(1, side), pixelHeight)
        return CGRect(
            x: min(max(Int(edge.x) - width / 2, 0), pixelWidth - width),
            y: min(max(Int(edge.y) - height / 2, 0), pixelHeight - height),
            width: width,
            height: height
        )
    }

    static func placeMagnifier(
        at point: CGPoint, in size: CGSize, magnifier: CGSize, gap: CGFloat
    ) -> CGPoint {
        let x = point.x + gap + magnifier.width <= size.width
            ? point.x + gap : point.x - gap - magnifier.width
        let y = point.y + gap + magnifier.height <= size.height
            ? point.y + gap : point.y - gap - magnifier.height
        return CGPoint(
            x: min(max(x, 0), max(0, size.width - magnifier.width)),
            y: min(max(y, 0), max(0, size.height - magnifier.height))
        )
    }
}

struct RegionMagnifierFilterPolicy {
    let ownIdentifier: String
    let excludedBundleIdentifiers: Set<String>
    let includeTinyClips: Bool
    let overlayWindowIDs: Set<CGWindowID>

    func excludesApplication(_ identifier: String) -> Bool {
        identifier == ownIdentifier || excludedBundleIdentifiers.contains(identifier)
    }

    func includesWindow(_ windowID: CGWindowID, owner: String?) -> Bool {
        includeTinyClips && !excludedBundleIdentifiers.contains(ownIdentifier)
            && owner == ownIdentifier && !overlayWindowIDs.contains(windowID)
    }
}

private struct RegionMagnifierRequest {
    let token: Int
    let bounds: CGRect
}

private struct RegionMagnifierSample {
    let token: Int
    let bounds: CGRect
    let image: CGImage
}

private enum RegionMagnifierError: LocalizedError {
    case displayNotFound
    case applicationNotFound
    case invalidGeometry
    case invalidFrame

    var errorDescription: String? {
        switch self {
        case .displayNotFound: return "The selected display is no longer available."
        case .applicationNotFound: return "The picker could not be excluded from the preview."
        case .invalidGeometry: return "The display's capture geometry is unavailable."
        case .invalidFrame: return "The display's preview frame could not be read."
        }
    }
}

private final class RegionMagnifierSampler: NSObject, SCStreamOutput, SCStreamDelegate, @unchecked Sendable {
    private let displayID: CGDirectDisplayID
    private let screenFrame: CGRect
    private let overlayWindowIDs: Set<CGWindowID>
    private let excludedBundleIdentifiers: Set<String>
    private let includeTinyClips: Bool
    private let onSample: @MainActor (RegionMagnifierSample) -> Void
    private let onFailure: @MainActor (Error) -> Void
    private let queue = DispatchQueue(label: "com.tinyclips.region-magnifier")
    private let lock = NSLock()
    private var stopped = false
    private var stream: SCStream?
    private var pendingRequest: RegionMagnifierRequest?
    private var requestScheduled = false
    private var request: RegionMagnifierRequest?
    private var latestBuffer: CVPixelBuffer?
    private var expectedSize: CGSize = .zero
    private var reportedFailure = false

    init(
        displayID: CGDirectDisplayID,
        screenFrame: CGRect,
        overlayWindowIDs: Set<CGWindowID>,
        excludedBundleIdentifiers: Set<String>,
        includeTinyClips: Bool,
        onSample: @escaping @MainActor (RegionMagnifierSample) -> Void,
        onFailure: @escaping @MainActor (Error) -> Void
    ) {
        self.displayID = displayID
        self.screenFrame = screenFrame
        self.overlayWindowIDs = overlayWindowIDs
        self.excludedBundleIdentifiers = excludedBundleIdentifiers
        self.includeTinyClips = includeTinyClips
        self.onSample = onSample
        self.onFailure = onFailure
        super.init()
    }

    func start() async throws -> RegionMagnifierGeometry {
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: false)
        guard !lock.withLock({ stopped }) else { throw CancellationError() }
        guard let display = content.displays.first(where: { $0.displayID == displayID }) else {
            throw RegionMagnifierError.displayNotFound
        }
        guard let ownIdentifier = Bundle.main.bundleIdentifier,
              content.applications.contains(where: { $0.bundleIdentifier == ownIdentifier }) else {
            throw RegionMagnifierError.applicationNotFound
        }

        let policy = RegionMagnifierFilterPolicy(
            ownIdentifier: ownIdentifier,
            excludedBundleIdentifiers: excludedBundleIdentifiers,
            includeTinyClips: includeTinyClips,
            overlayWindowIDs: overlayWindowIDs
        )
        let excludedApps = content.applications.filter { policy.excludesApplication($0.bundleIdentifier) }
        let includedOwnWindows = content.windows.filter {
            policy.includesWindow($0.windowID, owner: $0.owningApplication?.bundleIdentifier)
        }
        let filter = SCContentFilter(
            display: display, excludingApplications: excludedApps, exceptingWindows: includedOwnWindows
        )
        let scale = CGFloat(filter.pointPixelScale)
        let contentRect = filter.contentRect
        guard scale.isFinite, scale > 0, contentRect.width > 0, contentRect.height > 0 else {
            throw RegionMagnifierError.invalidGeometry
        }
        let geometry = RegionMagnifierGeometry(screenFrame: screenFrame, contentRect: contentRect, scale: scale)
        let config = SCStreamConfiguration()
        config.sourceRect = CGRect(origin: .zero, size: contentRect.size)
        config.width = geometry.pixelWidth
        config.height = geometry.pixelHeight
        config.scalesToFit = false
        config.showsCursor = false
        config.pixelFormat = kCVPixelFormatType_32BGRA
        config.minimumFrameInterval = CMTime(value: 1, timescale: 20)
        config.queueDepth = 3

        let stream = SCStream(filter: filter, configuration: config, delegate: self)
        try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: queue)
        queue.sync { expectedSize = CGSize(width: geometry.pixelWidth, height: geometry.pixelHeight) }
        try await stream.startCapture()
        let accepted = lock.withLock {
            guard !stopped else { return false }
            self.stream = stream
            return true
        }
        if !accepted {
            do {
                try await stream.stopCapture()
            } catch {
                NSLog("Region magnifier could not stop after cancellation: %@", error.localizedDescription)
            }
            throw CancellationError()
        }
        return geometry
    }

    func update(_ request: RegionMagnifierRequest) {
        let schedule = lock.withLock {
            guard !stopped else { return false }
            pendingRequest = request
            guard !requestScheduled else { return false }
            requestScheduled = true
            return true
        }
        if schedule {
            queue.async { [weak self] in
                guard let self else { return }
                let pending = self.lock.withLock {
                    self.requestScheduled = false
                    let pending = self.pendingRequest
                    self.pendingRequest = nil
                    return pending
                }
                self.request = pending
                self.emitLatestSample()
            }
        }
    }

    func stop() {
        let stream = lock.withLock {
            stopped = true
            pendingRequest = nil
            let stream = self.stream
            self.stream = nil
            return stream
        }
        queue.async { [weak self] in
            self?.latestBuffer = nil
            self?.request = nil
        }
        if let stream {
            Task {
                do {
                    try await stream.stopCapture()
                } catch {
                    NSLog("Region magnifier could not stop: %@", error.localizedDescription)
                }
            }
        }
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen, sampleBuffer.isValid,
              let buffer = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
        guard CVPixelBufferGetWidth(buffer) == Int(expectedSize.width),
              CVPixelBufferGetHeight(buffer) == Int(expectedSize.height),
              CVPixelBufferGetPixelFormatType(buffer) == kCVPixelFormatType_32BGRA else {
            reportFailure(RegionMagnifierError.invalidFrame)
            return
        }
        latestBuffer = buffer
        emitLatestSample()
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        queue.async { [weak self] in self?.reportFailure(error) }
    }

    private func emitLatestSample() {
        guard let buffer = latestBuffer, let request else { return }
        guard CVPixelBufferLockBaseAddress(buffer, .readOnly) == kCVReturnSuccess else {
            reportFailure(RegionMagnifierError.invalidFrame)
            return
        }
        defer { CVPixelBufferUnlockBaseAddress(buffer, .readOnly) }
        guard let source = CVPixelBufferGetBaseAddress(buffer) else {
            reportFailure(RegionMagnifierError.invalidFrame)
            return
        }

        let x = Int(request.bounds.minX)
        let y = Int(request.bounds.minY)
        let width = Int(request.bounds.width)
        let height = Int(request.bounds.height)
        let stride = width * 4
        let sourceStride = CVPixelBufferGetBytesPerRow(buffer)
        var pixels = Data(count: stride * height)
        pixels.withUnsafeMutableBytes { bytes in
            guard let destination = bytes.baseAddress else { return }
            for row in 0..<height {
                destination.advanced(by: row * stride).copyMemory(
                    from: source.advanced(by: (y + row) * sourceStride + x * 4), byteCount: stride
                )
            }
        }
        guard let provider = CGDataProvider(data: pixels as CFData),
              let image = CGImage(
                width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: stride,
                space: CGColorSpaceCreateDeviceRGB(),
                bitmapInfo: CGBitmapInfo.byteOrder32Little.union(
                    CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedFirst.rawValue)
                ),
                provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent
              ) else {
            reportFailure(RegionMagnifierError.invalidFrame)
            return
        }
        let sample = RegionMagnifierSample(token: request.token, bounds: request.bounds, image: image)
        DispatchQueue.main.async { [onSample] in onSample(sample) }
    }

    private func reportFailure(_ error: Error) {
        guard !reportedFailure else { return }
        reportedFailure = true
        DispatchQueue.main.async { [onFailure] in onFailure(error) }
    }
}

@MainActor
class RegionSelector {
    private static var activeSelector: RegionSelectorController?

    static var isSelecting: Bool {
        activeSelector != nil
    }

    static func selectRegion(excludingApplications: Set<String> = []) async -> CaptureRegion? {
        return await selectRegion(on: nil, excludingApplications: excludingApplications)
    }

    static func selectRegion(on screen: NSScreen?, excludingApplications: Set<String> = []) async -> CaptureRegion? {
        activeSelector?.cancel()

        return await withCheckedContinuation { continuation in
            let selector = RegionSelectorController(
                screen: screen, excludedBundleIdentifiers: excludingApplications, completion: { region in
                    Self.activeSelector = nil
                    continuation.resume(returning: region)
                }
            )
            Self.activeSelector = selector
            selector.show()
        }
    }
}

@MainActor
private class RegionSelectorController {
    private var windows: [NSWindow] = []
    private let completion: (CaptureRegion?) -> Void
    private var localMonitor: Any?
    private var globalMonitor: Any?
    private let targetScreen: NSScreen?
    private let excludedBundleIdentifiers: Set<String>
    private var observers: [NSObjectProtocol] = []
    private var magnifierState = RegionMagnifierState()
    private var magnifierView: RegionSelectionView?
    private var sampler: RegionMagnifierSampler?
    private var samplerSession: UUID?
    private var samplerReady = false
    private var samplerFailed = false
    private var didFinish = false
    private var snapActive = false
    /// Snappable window frames in AppKit global coordinates, frontmost first.
    private var snapFrames: [CGRect] = []

    init(
        screen: NSScreen? = nil,
        excludedBundleIdentifiers: Set<String> = [],
        completion: @escaping (CaptureRegion?) -> Void
    ) {
        self.targetScreen = screen
        self.excludedBundleIdentifiers = excludedBundleIdentifiers
        self.completion = completion
    }

    func show() {
        let screens = targetScreen.map { [$0] } ?? NSScreen.screens
        for screen in screens {
            let window = RegionOverlayWindow(
                contentRect: NSRect(origin: .zero, size: screen.frame.size),
                styleMask: .borderless,
                backing: .buffered,
                defer: false,
                screen: screen
            )
            window.level = .screenSaver
            window.isOpaque = false
            window.backgroundColor = .clear
            window.hasShadow = false
            window.ignoresMouseEvents = false
            window.acceptsMouseMovedEvents = true
            window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]

            let view = RegionSelectionView(frame: NSRect(origin: .zero, size: screen.frame.size))
            view.setAccessibilityElement(true)
            view.setAccessibilityLabel(
                "Choose a region to capture. Drag to select. Press S to snap to the window under the pointer, then click or press Return to capture it. Press M to show or hide the pixel magnifier. Press Escape to cancel."
            )
            view.onComplete = { [weak self] region in
                self?.finish(with: region)
            }
            view.onCancel = { [weak self] in
                self?.finish(with: nil)
            }
            view.onMove = { [weak self, weak view] point in
                guard let self, let view else { return }
                self.moveMagnifier(in: view, to: point)
                self.updateSnap(in: view, at: point)
            }
            view.onExit = { [weak self, weak view] in
                guard let self, let view, self.magnifierView === view, !view.isDragging else { return }
                self.stopSampler()
            }
            window.contentView = view
            window.makeKeyAndOrderFront(nil)
            window.makeFirstResponder(view)
            windows.append(window)
        }

        localMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self else { return event }
            return self.handleKey(event)
        }
        globalMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
            if event.keyCode == 53 {
                self?.finish(with: nil)
            }
        }
        observers.append(NotificationCenter.default.addObserver(
            forName: NSApplication.didResignActiveNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.setMagnifierActive(false)
            }
        })
        observers.append(NotificationCenter.default.addObserver(
            forName: NSWindow.didResignKeyNotification, object: nil, queue: .main
        ) { [weak self] _ in
            DispatchQueue.main.async {
                guard let self, !self.windows.contains(where: { $0.isKeyWindow }) else { return }
                self.setMagnifierActive(false)
            }
        })
        observers.append(NotificationCenter.default.addObserver(
            forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.windows.compactMap { $0.contentView as? RegionSelectionView }.forEach {
                    $0.invalidateMagnifierGeometry()
                }
                if self.magnifierState.isActive, let view = self.magnifierView {
                    self.failMagnifier(in: view, error: RegionMagnifierError.invalidGeometry)
                }
            }
        })

        NSApp.activate()
        windows.first?.makeKey()
        setSnapActive(CaptureSettings.shared.regionSnapEnabled)
        restoreMagnifierPreference()

        // Secondary screens may need a delayed activation to properly receive focus
        if targetScreen != nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) { [weak self] in
                NSApp.activate()
                self?.windows.first?.makeKeyAndOrderFront(nil)
                self?.restoreMagnifierPreference()
            }
        }
    }

    private func restoreMagnifierPreference() {
        // Settings saved before the two became exclusive may have both on; snapping wins.
        guard !didFinish, CaptureSettings.shared.regionMagnifierEnabled,
              !CaptureSettings.shared.regionSnapEnabled else { return }
        setMagnifierActive(true)
    }

    func cancel() {
        finish(with: nil)
    }

    private func handleKey(_ event: NSEvent) -> NSEvent? {
        if event.type == .keyDown, event.keyCode == 53 {
            finish(with: nil)
            return nil
        }
        guard windows.contains(where: { $0.isKeyWindow }) else { return event }
        if event.type == .keyDown,
           event.charactersIgnoringModifiers?.lowercased() == "m",
           event.modifierFlags.intersection([.command, .control, .option]).isEmpty {
            let active = magnifierState.activeAfterKeyDown(isRepeat: event.isARepeat)
            if !event.isARepeat {
                CaptureSettings.shared.regionMagnifierEnabled = active
            }
            // The magnifier and snapping are mutually exclusive; turning one on turns the other off.
            if active, snapActive {
                if !event.isARepeat {
                    CaptureSettings.shared.regionSnapEnabled = false
                }
                setSnapActive(false)
            }
            setMagnifierActive(active)
            return nil
        }
        if event.type == .keyDown,
           event.charactersIgnoringModifiers?.lowercased() == "s",
           event.modifierFlags.intersection([.command, .control, .option]).isEmpty {
            if !event.isARepeat {
                let active = !snapActive
                CaptureSettings.shared.regionSnapEnabled = active
                if active, magnifierState.isActive {
                    CaptureSettings.shared.regionMagnifierEnabled = false
                    setMagnifierActive(false)
                }
                setSnapActive(active)
                AccessibilityAnnouncementService.shared.announce(
                    active ? "Snapping on" : "Snapping off", priority: .medium
                )
            }
            return nil
        }
        if event.type == .keyDown, event.keyCode == 36 || event.keyCode == 76, snapActive,
           let view = selectionViews.first(where: { $0.snapFrame != nil }) {
            view.commitSnap()
            return nil
        }
        return event
    }

    private var selectionViews: [RegionSelectionView] {
        windows.compactMap { $0.contentView as? RegionSelectionView }
    }

    private func setSnapActive(_ active: Bool) {
        guard !didFinish else { return }
        snapActive = active
        snapFrames = active ? currentSnapFrames() : []
        selectionViews.forEach { $0.setSnapMode(active) }
        guard active else { return }

        let cursor = NSEvent.mouseLocation
        guard let window = windows.first(where: { $0.screen?.frame.contains(cursor) == true }),
              let view = window.contentView as? RegionSelectionView else { return }
        updateSnap(in: view, at: view.convert(window.convertPoint(fromScreen: cursor), from: nil))
    }

    private func updateSnap(in view: RegionSelectionView, at point: NSPoint) {
        guard snapActive, !didFinish, !view.isDragging,
              let window = view.window, let screen = window.screen else { return }
        let global = window.convertPoint(toScreen: view.convert(point, to: nil))
        let target = RegionWindowSnap.target(at: global, frontToBack: snapFrames, screen: screen.frame)
        for other in selectionViews where other !== view {
            other.setSnapFrame(nil)
        }
        view.setSnapFrame(target)
    }

    /// Reads visible app windows from Window Server. Bounds stay readable in the App Sandbox
    /// without Screen Recording access; other apps' UI element trees do not.
    private func currentSnapFrames() -> [CGRect] {
        guard let info = CGWindowListCopyWindowInfo(
            [.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID
        ) as? [[String: Any]] else { return [] }
        let overlayIDs = Set(windows.map { CGWindowID($0.windowNumber) })
        let includeTinyClips = CaptureSettings.shared.includeTinyClipsInCapture
        let ownPID = ProcessInfo.processInfo.processIdentifier
        let primaryHeight = NSScreen.screens.first?.frame.height ?? 0
        return info.compactMap { window -> CGRect? in
            guard let number = window[kCGWindowNumber as String] as? NSNumber,
                  !overlayIDs.contains(CGWindowID(number.uint32Value)),
                  ((window[kCGWindowLayer as String] as? NSNumber)?.intValue ?? 0) == 0,
                  ((window[kCGWindowAlpha as String] as? NSNumber)?.doubleValue ?? 1)
                    > WindowPickerHitTesting.minimumVisibleAlpha,
                  let boundsInfo = window[kCGWindowBounds as String] as? NSDictionary,
                  let bounds = CGRect(dictionaryRepresentation: boundsInfo as CFDictionary),
                  bounds.width >= 50, bounds.height >= 50,
                  let pid = (window[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value
            else { return nil }
            if pid == ownPID {
                guard includeTinyClips else { return nil }
            } else if let bundleIdentifier = NSRunningApplication(processIdentifier: pid)?.bundleIdentifier,
                      WindowSelector.systemChromeBundleIdentifiers.contains(bundleIdentifier)
                        || excludedBundleIdentifiers.contains(bundleIdentifier) {
                return nil
            }
            return RegionWindowSnap.appKitFrame(fromWindowServerFrame: bounds, primaryScreenHeight: primaryHeight)
        }
    }

    private func setMagnifierActive(_ active: Bool) {
        guard magnifierState.isActive != active else { return }
        magnifierState.setActive(active)
        if !active {
            stopSampler()
            return
        }

        let cursor = NSEvent.mouseLocation
        let draggingWindow = windows.first {
            ($0.contentView as? RegionSelectionView)?.isDragging == true
        }
        guard let window = draggingWindow ?? windows.first(where: { $0.screen?.frame.contains(cursor) == true }),
              let view = window.contentView as? RegionSelectionView else { return }
        let point = view.convert(window.convertPoint(fromScreen: cursor), from: nil)
        moveMagnifier(in: view, to: point)
    }

    private func moveMagnifier(in view: RegionSelectionView, to point: NSPoint) {
        guard magnifierState.isActive, !didFinish else { return }
        if magnifierView !== view {
            startSampler(in: view)
        }
        view.moveMagnifier(to: point)
        guard !samplerFailed, samplerReady, let sampler, let geometry = view.magnifierGeometry else { return }
        let request = RegionMagnifierRequest(
            token: magnifierState.nextRequest(),
            bounds: geometry.sampleBounds(forViewPoint: view.magnifierPoint)
        )
        sampler.update(request)
    }

    private func startSampler(in view: RegionSelectionView) {
        stopSampler()
        magnifierView = view
        view.showMagnifier()
        guard let screen = view.window?.screen,
              let displayID = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID
        else {
            failMagnifier(in: view, error: RegionMagnifierError.displayNotFound)
            return
        }
        let overlayIDs = Set(windows.compactMap { window -> CGWindowID? in
            window.windowNumber > 0 ? CGWindowID(window.windowNumber) : nil
        })
        guard overlayIDs.count == windows.count else {
            failMagnifier(in: view, error: RegionMagnifierError.applicationNotFound)
            return
        }

        let session = UUID()
        samplerSession = session
        let sampler = RegionMagnifierSampler(
            displayID: displayID,
            screenFrame: screen.frame,
            overlayWindowIDs: overlayIDs,
            excludedBundleIdentifiers: excludedBundleIdentifiers,
            includeTinyClips: CaptureSettings.shared.includeTinyClipsInCapture,
            onSample: { [weak self, weak view] sample in
                guard let self, let view, self.magnifierView === view,
                      self.magnifierState.accepts(sample.token) else { return }
                view.setMagnifierSample(sample)
            },
            onFailure: { [weak self, weak view] error in
                guard let self, let view, self.magnifierView === view,
                      self.samplerSession == session else { return }
                self.failMagnifier(in: view, error: error)
            }
        )
        self.sampler = sampler
        Task {
            do {
                let geometry = try await sampler.start()
                guard !didFinish, magnifierState.isActive, self.sampler === sampler,
                      magnifierView === view else {
                    sampler.stop()
                    return
                }
                guard view.window?.screen?.frame == geometry.screenFrame else {
                    failMagnifier(in: view, error: RegionMagnifierError.invalidGeometry)
                    return
                }
                view.setMagnifierGeometry(geometry)
                samplerReady = true
                moveMagnifier(in: view, to: view.magnifierPoint)
            } catch is CancellationError {
                return
            } catch {
                guard self.sampler === sampler, magnifierView === view else { return }
                failMagnifier(in: view, error: error)
            }
        }
    }

    private func failMagnifier(in view: RegionSelectionView, error: Error) {
        guard magnifierState.isActive, magnifierView === view, !samplerFailed else { return }
        samplerFailed = true
        _ = magnifierState.nextRequest()
        sampler?.stop()
        NSLog("Region magnifier unavailable: %@", error.localizedDescription)
        view.showMagnifierUnavailable()
        AccessibilityAnnouncementService.shared.announce(
            "Magnifier unavailable. You can still select a region.", priority: .medium
        )
    }

    private func stopSampler() {
        _ = magnifierState.nextRequest()
        sampler?.stop()
        sampler = nil
        samplerSession = nil
        samplerReady = false
        samplerFailed = false
        magnifierView?.hideMagnifier()
        magnifierView = nil
    }

    private func finish(with region: CaptureRegion?) {
        guard !didFinish else { return }
        didFinish = true
        setMagnifierActive(false)
        observers.forEach { NotificationCenter.default.removeObserver($0) }
        observers.removeAll()

        if let monitor = localMonitor {
            NSEvent.removeMonitor(monitor)
            localMonitor = nil
        }
        if let monitor = globalMonitor {
            NSEvent.removeMonitor(monitor)
            globalMonitor = nil
        }
        for window in windows {
            window.orderOut(nil)
        }
        windows.removeAll()
        completion(region)
    }
}

private class RegionSelectionView: NSView {
    var onComplete: ((CaptureRegion) -> Void)?
    var onCancel: (() -> Void)?
    var onMove: ((NSPoint) -> Void)?
    var onExit: (() -> Void)?

    private var startPoint: NSPoint?
    private var currentPoint: NSPoint?
    private var trackingArea: NSTrackingArea?
    private var magnifierVisible = false
    private var magnifierUnavailable = false
    private var magnifierSample: RegionMagnifierSample?
    private(set) var magnifierGeometry: RegionMagnifierGeometry?
    private(set) var magnifierPoint: NSPoint = .zero
    private var snapMode = false
    /// The snapped window in view coordinates, shown until a drag turns freeform.
    private(set) var snapFrame: NSRect?
    private var freeform = false
    private static let snapClickSlop: CGFloat = 4

    var isDragging: Bool { startPoint != nil }

    override var acceptsFirstResponder: Bool { true }

    override func updateTrackingAreas() {
        if let trackingArea {
            removeTrackingArea(trackingArea)
        }
        let trackingArea = NSTrackingArea(
            rect: .zero, options: [.activeAlways, .inVisibleRect, .mouseMoved, .mouseEnteredAndExited],
            owner: self, userInfo: nil
        )
        addTrackingArea(trackingArea)
        self.trackingArea = trackingArea
        super.updateTrackingAreas()
    }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: .crosshair)
    }

    override func draw(_ dirtyRect: NSRect) {
        NSColor.black.withAlphaComponent(0.3).setFill()
        bounds.fill()

        if freeform, let start = startPoint, let current = currentPoint {
            let rawRect = makeRect(from: start, to: current)
            let selectionRect = displayRect(for: rawRect) ?? rawRect

            // Clear the selection area
            NSColor.clear.setFill()
            selectionRect.fill(using: .copy)

            // Draw border
            NSColor.white.setStroke()
            let path = NSBezierPath(rect: selectionRect)
            path.lineWidth = 1.5
            path.stroke()

            // Draw dashed inner border
            NSColor.white.withAlphaComponent(0.5).setStroke()
            let dashedPath = NSBezierPath(rect: selectionRect.insetBy(dx: 1, dy: 1))
            dashedPath.lineWidth = 0.5
            dashedPath.setLineDash([4, 4], count: 2, phase: 0)
            dashedPath.stroke()

            // Draw dimensions label
            drawDimensionsLabel(for: rawRect)
        } else if snapMode, let snapFrame {
            drawSnap(snapFrame)
        }
        drawHint()
        if magnifierVisible {
            drawMagnifier()
        }
    }

    /// Builds the exact region `mouseUp` would emit, so the drag readout can never disagree with the
    /// saved capture. Alignment must happen after the Y-flip: rounding both edges away from zero in
    /// view space can shift a half-pixel edge the other way.
    private func captureRegion(for viewRect: NSRect) -> CaptureRegion? {
        guard let window, let screen = window.screen,
              let displayID = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID
        else { return nil }

        let screenRect = window.convertToScreen(convert(viewRect, to: nil))
        let sourceRect = CGRect(
            x: screenRect.minX - screen.frame.minX,
            y: screen.frame.maxY - screenRect.maxY,
            width: screenRect.width,
            height: screenRect.height
        )

        let geometry = magnifierGeometry.flatMap { $0.screenFrame == screen.frame ? $0 : nil }
            ?? RegionMagnifierGeometry(
                screenFrame: screen.frame,
                contentRect: CGRect(origin: .zero, size: screen.frame.size),
                scale: screen.backingScaleFactor
            )
        return CaptureRegion(
            sourceRect: geometry.alignedSourceRect(sourceRect),
            displayID: displayID,
            scaleFactor: geometry.scale
        ).pixelAligned()
    }

    private func displayRect(for viewRect: NSRect) -> NSRect? {
        guard let window, let screen = window.screen, let region = captureRegion(for: viewRect) else {
            return nil
        }
        let source = region.sourceRect
        let screenRect = NSRect(
            x: screen.frame.minX + source.minX,
            y: screen.frame.maxY - source.maxY,
            width: source.width,
            height: source.height
        )
        return convert(window.convertFromScreen(screenRect), from: nil)
    }

    private func drawHint() {
        let text = snapMode
            ? "Click or Return to capture window  ·  Drag to select a region  ·  S to stop snapping  ·  Esc to cancel"
            : "Drag to select a region  ·  S to snap  ·  M to toggle magnifier  ·  Esc to cancel"
        let attributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 12, weight: .medium),
            .foregroundColor: NSColor.white,
        ]
        let size = (text as NSString).size(withAttributes: attributes)
        let rect = NSRect(
            x: bounds.midX - size.width / 2 - 12, y: bounds.maxY - size.height - 44,
            width: size.width + 24, height: size.height + 12
        )
        NSColor.black.withAlphaComponent(0.75).setFill()
        NSBezierPath(roundedRect: rect, xRadius: 7, yRadius: 7).fill()
        (text as NSString).draw(at: NSPoint(x: rect.minX + 12, y: rect.minY + 6), withAttributes: attributes)
    }

    func showMagnifier() {
        magnifierVisible = true
        magnifierUnavailable = false
        magnifierSample = nil
        needsDisplay = true
    }

    func hideMagnifier() {
        magnifierVisible = false
        magnifierSample = nil
        needsDisplay = true
    }

    func moveMagnifier(to point: NSPoint) {
        magnifierPoint = clampedPoint(point)
        needsDisplay = true
    }

    func setMagnifierGeometry(_ geometry: RegionMagnifierGeometry) {
        magnifierGeometry = geometry
        magnifierSample = nil
        needsDisplay = true
    }

    func invalidateMagnifierGeometry() {
        magnifierGeometry = nil
        magnifierSample = nil
        needsDisplay = true
    }

    func setMagnifierSample(_ sample: RegionMagnifierSample) {
        magnifierSample = sample
        needsDisplay = true
    }

    func showMagnifierUnavailable() {
        magnifierUnavailable = true
        magnifierSample = nil
        needsDisplay = true
    }

    func setSnapMode(_ active: Bool) {
        snapMode = active
        if !active {
            snapFrame = nil
        }
        needsDisplay = true
    }

    /// Highlights `globalFrame` (AppKit global coordinates); nil clears it.
    func setSnapFrame(_ globalFrame: CGRect?) {
        guard snapMode, !isDragging else { return }
        let frame = globalFrame.flatMap { global -> NSRect? in
            guard let window else { return nil }
            let local = convert(window.convertFromScreen(global), from: nil).intersection(bounds)
            return local.isNull || local.isEmpty ? nil : local
        }
        guard frame != snapFrame else { return }
        snapFrame = frame
        needsDisplay = true
        if let frame, let region = captureRegion(for: frame) {
            AccessibilityAnnouncementService.shared.announce(
                "Window, \(region.pixelWidth) by \(region.pixelHeight) pixels", priority: .low
            )
        }
    }

    func commitSnap() {
        guard snapMode, !(isDragging && freeform),
              let snapFrame, let region = captureRegion(for: snapFrame) else { return }
        onComplete?(region)
    }

    private func drawSnap(_ frame: NSRect) {
        let rect = displayRect(for: frame) ?? frame
        NSColor.clear.setFill()
        rect.fill(using: .copy)

        NSColor.controlAccentColor.setStroke()
        let border = NSBezierPath(rect: rect.insetBy(dx: 1.5, dy: 1.5))
        border.lineWidth = 3
        border.stroke()

        guard let region = captureRegion(for: frame) else { return }
        let text = "Window · \(region.pixelWidth) × \(region.pixelHeight)"
        let attributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.monospacedSystemFont(ofSize: 12, weight: .medium),
            .foregroundColor: NSColor.white,
        ]
        let size = (text as NSString).size(withAttributes: attributes)
        let labelRect = NSRect(
            x: rect.minX + 8, y: rect.maxY - size.height - 14,
            width: size.width + 12, height: size.height + 6
        )
        NSColor.black.withAlphaComponent(0.75).setFill()
        NSBezierPath(roundedRect: labelRect, xRadius: 4, yRadius: 4).fill()
        (text as NSString).draw(at: NSPoint(x: labelRect.minX + 6, y: labelRect.minY + 3), withAttributes: attributes)
    }

    private func drawMagnifier() {
        let panelSize = CGSize(width: 180, height: 204)
        let origin = RegionMagnifierGeometry.placeMagnifier(
            at: magnifierPoint, in: bounds.size, magnifier: panelSize, gap: 20
        )
        let panel = NSRect(origin: origin, size: panelSize)
        NSColor(white: 0.11, alpha: 0.96).setFill()
        NSBezierPath(roundedRect: panel, xRadius: 8, yRadius: 8).fill()
        NSColor(white: 0.5, alpha: 1).setStroke()
        NSBezierPath(roundedRect: panel.insetBy(dx: 0.5, dy: 0.5), xRadius: 8, yRadius: 8).stroke()

        let imageRect = NSRect(x: panel.minX + 10, y: panel.minY + 34, width: 160, height: 160)
        NSColor(white: 0.06, alpha: 1).setFill()
        imageRect.fill()
        if let geometry = magnifierGeometry, let sample = magnifierSample,
           sample.bounds.contains(geometry.imagePixel(forViewPoint: magnifierPoint)),
           let context = NSGraphicsContext.current?.cgContext {
            drawMagnifierSample(sample, geometry: geometry, in: imageRect, context: context)
        } else {
            let message = magnifierUnavailable ? "Magnifier unavailable" : "Loading magnifier…"
            let attributes: [NSAttributedString.Key: Any] = [
                .font: NSFont.systemFont(ofSize: 12, weight: .medium),
                .foregroundColor: NSColor.white,
            ]
            let size = (message as NSString).size(withAttributes: attributes)
            (message as NSString).draw(
                at: NSPoint(x: imageRect.midX - size.width / 2, y: imageRect.midY - size.height / 2),
                withAttributes: attributes
            )
        }

        let labelAttributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 10, weight: .medium),
            .foregroundColor: NSColor(white: 0.75, alpha: 1),
        ]
        ("PIXEL EDGE" as NSString).draw(
            at: NSPoint(x: panel.minX + 10, y: panel.minY + 11), withAttributes: labelAttributes
        )
        if let geometry = magnifierGeometry, !magnifierUnavailable {
            let edge = geometry.imageBoundary(forViewPoint: magnifierPoint)
            let text = "\(Int(edge.x)), \(Int(edge.y)) px"
            let attributes: [NSAttributedString.Key: Any] = [
                .font: NSFont.monospacedSystemFont(ofSize: 10, weight: .medium),
                .foregroundColor: NSColor.white,
            ]
            let size = (text as NSString).size(withAttributes: attributes)
            (text as NSString).draw(
                at: NSPoint(x: panel.maxX - size.width - 10, y: panel.minY + 11), withAttributes: attributes
            )
        }
    }

    private func drawMagnifierSample(
        _ sample: RegionMagnifierSample, geometry: RegionMagnifierGeometry,
        in imageRect: NSRect, context: CGContext
    ) {
        let cellWidth = imageRect.width / sample.bounds.width
        let cellHeight = imageRect.height / sample.bounds.height
        context.saveGState()
        context.clip(to: imageRect)
        context.interpolationQuality = .none
        context.setShouldAntialias(false)
        context.draw(sample.image, in: imageRect)

        if freeform, let start = startPoint, let current = currentPoint,
           let region = captureRegion(for: makeRect(from: start, to: current)) {
            let selection = CaptureCoordinateMath.cropPixelRect(
                forSourceRect: region.sourceRect,
                contentOrigin: geometry.contentRect.origin,
                scaleFactor: geometry.scale,
                imagePixelSize: CGSize(width: geometry.pixelWidth, height: geometry.pixelHeight)
            ).intersection(sample.bounds)
            if !selection.isNull, !selection.isEmpty {
                NSColor.systemBlue.withAlphaComponent(0.19).setFill()
                NSRect(
                    x: imageRect.minX + (selection.minX - sample.bounds.minX) * cellWidth,
                    y: imageRect.maxY - (selection.maxY - sample.bounds.minY) * cellHeight,
                    width: selection.width * cellWidth,
                    height: selection.height * cellHeight
                ).fill()
            }
        }

        let grid = NSBezierPath()
        for column in 1..<sample.image.width {
            let x = imageRect.minX + CGFloat(column) * cellWidth
            grid.move(to: NSPoint(x: x, y: imageRect.minY))
            grid.line(to: NSPoint(x: x, y: imageRect.maxY))
        }
        for row in 1..<sample.image.height {
            let y = imageRect.minY + CGFloat(row) * cellHeight
            grid.move(to: NSPoint(x: imageRect.minX, y: y))
            grid.line(to: NSPoint(x: imageRect.maxX, y: y))
        }
        NSColor.black.withAlphaComponent(0.4).setStroke()
        grid.lineWidth = 1
        grid.stroke()

        let pixel = geometry.imagePixel(forViewPoint: magnifierPoint)
        let pixelRect = NSRect(
            x: imageRect.minX + (pixel.x - sample.bounds.minX) * cellWidth,
            y: imageRect.maxY - (pixel.y - sample.bounds.minY + 1) * cellHeight,
            width: cellWidth, height: cellHeight
        )
        NSColor.yellow.setStroke()
        NSBezierPath(rect: pixelRect).stroke()

        let edge = geometry.imageBoundary(forViewPoint: magnifierPoint)
        let x = min(max(imageRect.minX + (edge.x - sample.bounds.minX) * cellWidth,
                        imageRect.minX + 0.5), imageRect.maxX - 0.5)
        let y = min(max(imageRect.maxY - (edge.y - sample.bounds.minY) * cellHeight,
                        imageRect.minY + 0.5), imageRect.maxY - 0.5)
        let crosshair = NSBezierPath()
        crosshair.move(to: NSPoint(x: x, y: imageRect.minY))
        crosshair.line(to: NSPoint(x: x, y: imageRect.maxY))
        crosshair.move(to: NSPoint(x: imageRect.minX, y: y))
        crosshair.line(to: NSPoint(x: imageRect.maxX, y: y))
        NSColor.black.setStroke()
        crosshair.lineWidth = 3
        crosshair.stroke()
        NSColor.white.setStroke()
        crosshair.lineWidth = 1
        crosshair.stroke()
        context.restoreGState()
    }

    private func drawDimensionsLabel(for rect: NSRect) {
        guard rect.width >= 1, rect.height >= 1 else { return }
        guard let region = captureRegion(for: rect) else { return }

        let width = Int(region.sourceRect.width.rounded())
        let height = Int(region.sourceRect.height.rounded())
        let pixelWidth = region.pixelWidth
        let pixelHeight = region.pixelHeight
        let text: String
        if pixelWidth != width || pixelHeight != height {
            text = "\(width) × \(height) pt · \(pixelWidth) × \(pixelHeight) px"
        } else {
            text = "\(width) × \(height)"
        }
        let attrs: [NSAttributedString.Key: Any] = [
            .font: NSFont.monospacedSystemFont(ofSize: 12, weight: .medium),
            .foregroundColor: NSColor.white,
        ]
        let size = (text as NSString).size(withAttributes: attrs)
        let labelRect = NSRect(
            x: rect.midX - size.width / 2 - 6,
            y: rect.maxY + 8,
            width: size.width + 12,
            height: size.height + 6
        )

        NSColor.black.withAlphaComponent(0.7).setFill()
        let pill = NSBezierPath(roundedRect: labelRect, xRadius: 4, yRadius: 4)
        pill.fill()

        let textPoint = NSPoint(x: labelRect.minX + 6, y: labelRect.minY + 3)
        (text as NSString).draw(at: textPoint, withAttributes: attrs)
    }

    override func mouseDown(with event: NSEvent) {
        startPoint = clampedPoint(convert(event.locationInWindow, from: nil))
        currentPoint = startPoint
        freeform = !(snapMode && snapFrame != nil)
        if let startPoint { onMove?(startPoint) }
        needsDisplay = true
    }

    override func mouseMoved(with event: NSEvent) {
        onMove?(clampedPoint(convert(event.locationInWindow, from: nil)))
    }

    override func mouseExited(with event: NSEvent) {
        onExit?()
    }

    override func mouseDragged(with event: NSEvent) {
        currentPoint = clampedPoint(convert(event.locationInWindow, from: nil))
        if !freeform, let start = startPoint, let current = currentPoint,
           hypot(current.x - start.x, current.y - start.y) > Self.snapClickSlop {
            freeform = true
        }
        if let currentPoint { onMove?(currentPoint) }
        needsDisplay = true
    }

    override func mouseUp(with event: NSEvent) {
        guard let start = startPoint else { return }
        let end = clampedPoint(convert(event.locationInWindow, from: nil))
        if !freeform, snapFrame != nil {
            commitSnap()
            return
        }
        let selectionRect = makeRect(from: start, to: end)

        guard selectionRect.width >= 10, selectionRect.height >= 10 else {
            startPoint = nil
            currentPoint = nil
            freeform = false
            onMove?(end)
            needsDisplay = true
            return
        }

        guard let region = captureRegion(for: selectionRect) else { return }
        onComplete?(region)
    }

    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 {
            onCancel?()
        }
    }

    private func makeRect(from p1: NSPoint, to p2: NSPoint) -> NSRect {
        NSRect(
            x: min(p1.x, p2.x),
            y: min(p1.y, p2.y),
            width: abs(p2.x - p1.x),
            height: abs(p2.y - p1.y)
        )
    }

    private func clampedPoint(_ point: NSPoint) -> NSPoint {
        NSPoint(
            x: min(max(point.x, bounds.minX), bounds.maxX),
            y: min(max(point.y, bounds.minY), bounds.maxY)
        )
    }
}

// MARK: - Overlay Window

/// Borderless windows return false for canBecomeKey by default,
/// which prevents mouse event delivery on secondary screens.
private class RegionOverlayWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}
