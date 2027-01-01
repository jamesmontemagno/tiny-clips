import AppKit
import CoreMedia
import CoreVideo
import ScreenCaptureKit

/// The selector's monospaced label fonts, created once. On macOS 27, measuring text in a
/// monospaced system font that was released and created again can throw inside CoreText and
/// crash; the magnifier redraws its labels many times a second, so it hit this within seconds.
enum RegionLabelFont {
    static let monospaced10 = NSFont.monospacedSystemFont(ofSize: 10, weight: .medium)
    static let monospaced11 = NSFont.monospacedSystemFont(ofSize: 11, weight: .medium)
    static let monospaced12 = NSFont.monospacedSystemFont(ofSize: 12, weight: .medium)
}

struct RegionMagnifierState {
    private(set) var isActive = false
    private(set) var generation = 0
    /// Samples requested at or before this token are stale: the last toggle or stop.
    private var invalidated = 0
    /// The request of the sample on screen. Later screen frames for it refresh the image.
    private var shown = 0

    mutating func setActive(_ active: Bool) {
        guard isActive != active else { return }
        isActive = active
        invalidate()
    }

    /// Drops every sample requested so far, such as when the sampler stops.
    mutating func invalidate() {
        generation += 1
        invalidated = generation
    }

    func activeAfterKeyDown(isRepeat: Bool) -> Bool {
        isRepeat ? isActive : !isActive
    }

    mutating func nextRequest() -> Int {
        generation += 1
        return generation
    }

    /// Accepts a sample for the shown request or a newer one. Samples arrive after the pointer has
    /// moved on, so waiting for the latest request would drop nearly all of them while it moves,
    /// and the sampler sends each new screen frame for the same request, which refreshes the
    /// image while the pointer stays still.
    mutating func accept(_ token: Int) -> Bool {
        guard isActive, token > invalidated, token >= shown, token <= generation else { return false }
        shown = token
        return true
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

    func selectionPoint(forViewPoint point: CGPoint, picksPixel: Bool = false) -> RegionPixelPoint {
        if picksPixel {
            let pixel = imagePixel(forViewPoint: point)
            return RegionPixelPoint(
                x: Int((contentRect.minX * scale).rounded()) + Int(pixel.x),
                y: Int((contentRect.minY * scale).rounded()) + Int(pixel.y)
            )
        }
        let edge = sourceBoundary(forViewPoint: point)
        return RegionPixelPoint(x: Int((edge.x * scale).rounded()), y: Int((edge.y * scale).rounded()))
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

    /// The display's size in capture pixels, the range of selection points.
    var selectionSize: (width: Int, height: Int) {
        (max(1, Int((screenFrame.width * scale).rounded())), max(1, Int((screenFrame.height * scale).rounded())))
    }

    /// The view point (bottom-left origin) on a display-local capture-pixel edge.
    func viewPoint(forSelectionPoint point: RegionPixelPoint) -> CGPoint {
        CGPoint(x: CGFloat(point.x) / scale, y: screenFrame.height - CGFloat(point.y) / scale)
    }

    func viewRect(forSelectionRect rect: RegionPixelRect) -> CGRect {
        CGRect(
            x: CGFloat(rect.x) / scale,
            y: screenFrame.height - CGFloat(rect.y + rect.height) / scale,
            width: CGFloat(rect.width) / scale,
            height: CGFloat(rect.height) / scale
        )
    }

    func imageBoundary(forSelectionPoint point: RegionPixelPoint) -> CGPoint {
        CGPoint(
            x: min(max(CGFloat(point.x) - (contentRect.minX * scale).rounded(), 0), CGFloat(pixelWidth)),
            y: min(max(CGFloat(point.y) - (contentRect.minY * scale).rounded(), 0), CGFloat(pixelHeight))
        )
    }

    func imagePixel(forSelectionPixel point: RegionPixelPoint) -> CGPoint {
        let edge = imageBoundary(forSelectionPoint: point)
        return CGPoint(x: min(edge.x, CGFloat(pixelWidth - 1)), y: min(edge.y, CGFloat(pixelHeight - 1)))
    }

    func sampleBounds(forViewPoint point: CGPoint, side: Int = 16) -> CGRect {
        sampleBounds(forImageBoundary: imageBoundary(forViewPoint: point), side: side)
    }

    /// Live samples cover more than the panel shows: a sample taken a frame before a fast move still
    /// holds the pixels the panel needs now, so the panel stays filled instead of going dark at the edges.
    func liveSampleBounds(forImageBoundary edge: CGPoint) -> CGRect {
        sampleBounds(forImageBoundary: edge, side: 112)
    }

    func sampleBounds(forImageBoundary edge: CGPoint, side: Int = 16) -> CGRect {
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

    static func placeMagnifiers(
        at point: CGPoint, opposite: CGPoint?, in size: CGSize, magnifier: CGSize, gap: CGFloat
    ) -> (primary: CGRect, secondary: CGRect?) {
        func preferred(at point: CGPoint) -> CGRect {
            CGRect(origin: placeMagnifier(at: point, in: size, magnifier: magnifier, gap: gap), size: magnifier)
        }
        let primary = preferred(at: point)
        guard let opposite else { return (primary, nil) }

        func candidates(at corner: CGPoint, preferred: CGRect, beside other: CGRect) -> [CGRect] {
            let right = max(0, size.width - magnifier.width)
            let top = max(0, size.height - magnifier.height)
            let x = min(max(preferred.minX > corner.x ? corner.x - gap - magnifier.width : corner.x + gap, 0), right)
            let y = min(max(preferred.minY > corner.y ? corner.y - gap - magnifier.height : corner.y + gap, 0), top)
            return [
                preferred.origin, CGPoint(x: x, y: preferred.minY), CGPoint(x: preferred.minX, y: y), CGPoint(x: x, y: y),
                CGPoint(x: min(right, other.maxX + gap), y: other.minY),
                CGPoint(x: max(0, other.minX - gap - magnifier.width), y: other.minY),
                CGPoint(x: other.minX, y: min(top, other.maxY + gap)),
                CGPoint(x: other.minX, y: max(0, other.minY - gap - magnifier.height)),
                .zero, CGPoint(x: right, y: 0), CGPoint(x: 0, y: top), CGPoint(x: right, y: top),
            ].compactMap { origin in
                let rect = CGRect(origin: origin, size: magnifier)
                let covered = rect.insetBy(dx: -0.5, dy: -0.5)
                return covered.contains(point) || covered.contains(opposite) ? nil : rect
            }
        }

        let secondary = preferred(at: opposite)
        let first = candidates(at: point, preferred: primary, beside: secondary)
        let second = candidates(at: opposite, preferred: secondary, beside: primary)
        for a in first {
            if let b = second.first(where: { !a.intersects($0) }) { return (a, b) }
        }
        // On very small displays leave the primary visible rather than painting over it.
        return (first.first ?? primary, nil)
    }
}

struct RegionPixelPoint: Equatable {
    let x: Int
    let y: Int
}

struct RegionPixelRect: Equatable {
    let x: Int
    let y: Int
    let width: Int
    let height: Int
}

enum RegionKeyboardSelectionPhase: Equatable {
    case aiming
    case anchored
    case ready
}

struct RegionKeyboardSelection {
    private(set) var point: RegionPixelPoint
    private var lastPointer: RegionPixelPoint
    private(set) var anchor: RegionPixelPoint?
    private(set) var region: RegionPixelRect?
    private(set) var phase: RegionKeyboardSelectionPhase = .aiming
    private let maxX: Int
    private let maxY: Int
    var previewRegion: RegionPixelRect? {
        guard let anchor else { return nil }
        return RegionPixelRect(
            x: min(anchor.x, point.x),
            y: min(anchor.y, point.y),
            width: abs(point.x - anchor.x),
            height: abs(point.y - anchor.y)
        )
    }

    init(point: RegionPixelPoint, width: Int, height: Int) {
        maxX = max(0, width)
        maxY = max(0, height)
        self.point = RegionPixelPoint(
            x: min(max(point.x, 0), maxX),
            y: min(max(point.y, 0), maxY)
        )
        lastPointer = self.point
    }

    mutating func move(dx: Int, dy: Int) {
        guard phase != .ready else { return }
        point = RegionPixelPoint(
            x: min(max(point.x + dx, 0), maxX),
            y: min(max(point.y + dy, 0), maxY)
        )
    }

    mutating func aim(at point: RegionPixelPoint) {
        guard phase == .aiming || phase == .anchored else { return }
        self.point = RegionPixelPoint(
            x: min(max(point.x, 0), maxX),
            y: min(max(point.y, 0), maxY)
        )
        lastPointer = self.point
    }

    /// Returns the rectangle to capture immediately, or nil if more input is needed.
    @discardableResult
    mutating func placeCorner(at click: RegionPixelPoint? = nil, confirm: Bool) -> RegionPixelRect? {
        guard phase != .ready else { return nil }
        if let click {
            guard phase == .anchored else { return nil }
            // A stationary click accepts the virtual crosshair, including any arrow-key adjustments.
            if click != lastPointer { aim(at: click) }
        }
        guard let candidate = previewRegion else {
            self.anchor = point
            phase = .anchored
            return nil
        }
        guard candidate.width > 0, candidate.height > 0 else { return nil }
        region = candidate
        phase = .ready
        return confirm ? nil : candidate
    }

    mutating func review(_ rect: RegionPixelRect) {
        guard rect.width > 0, rect.height > 0 else { return }
        anchor = RegionPixelPoint(x: rect.x, y: rect.y)
        point = RegionPixelPoint(x: rect.x + rect.width, y: rect.y + rect.height)
        region = rect
        phase = .ready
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
    /// A second area to sample, for the magnifier on the opposite corner while a region moves.
    var secondaryBounds: CGRect?
}

private struct RegionMagnifierSample {
    let token: Int
    let bounds: CGRect
    let image: CGImage
    var secondary: (bounds: CGRect, image: CGImage)?
}

private enum RegionMagnifierError: LocalizedError {
    case displayNotFound
    case applicationNotFound
    case invalidGeometry
    case invalidFrame

    var errorDescription: String? {
        switch self {
        case .displayNotFound: return L10n.text("OverlayUIDisplayGone")
        case .applicationNotFound: return L10n.text("OverlayUIExcludeFailed")
        case .invalidGeometry: return L10n.text("OverlayUIGeometryMissing")
        case .invalidFrame: return L10n.text("OverlayUIFrameMissing")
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
            overlayWindowIDs: overlayWindowIDs.union(await MainActor.run {
                ScreenshotPins.shared.windowIDs.union(ScreenshotPreviewStack.shared.windowIDs)
            })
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
        guard let source = CVPixelBufferGetBaseAddress(buffer),
              let image = Self.crop(source, bytesPerRow: CVPixelBufferGetBytesPerRow(buffer), to: request.bounds)
        else {
            reportFailure(RegionMagnifierError.invalidFrame)
            return
        }
        var sample = RegionMagnifierSample(token: request.token, bounds: request.bounds, image: image)
        if let bounds = request.secondaryBounds,
           let secondary = Self.crop(source, bytesPerRow: CVPixelBufferGetBytesPerRow(buffer), to: bounds) {
            sample.secondary = (bounds, secondary)
        }
        DispatchQueue.main.async { [onSample] in onSample(sample) }
    }

    private static func crop(_ source: UnsafeMutableRawPointer, bytesPerRow sourceStride: Int, to bounds: CGRect) -> CGImage? {
        let x = Int(bounds.minX)
        let y = Int(bounds.minY)
        let width = Int(bounds.width)
        let height = Int(bounds.height)
        let stride = width * 4
        var pixels = Data(count: stride * height)
        pixels.withUnsafeMutableBytes { bytes in
            guard let destination = bytes.baseAddress else { return }
            for row in 0..<height {
                destination.advanced(by: row * stride).copyMemory(
                    from: source.advanced(by: (y + row) * sourceStride + x * 4), byteCount: stride
                )
            }
        }
        guard let provider = CGDataProvider(data: pixels as CFData) else { return nil }
        return CGImage(
            width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: stride,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGBitmapInfo.byteOrder32Little.union(
                CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedFirst.rawValue)
            ),
            provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent
        )
    }

    private func reportFailure(_ error: Error) {
        guard !reportedFailure else { return }
        reportedFailure = true
        DispatchQueue.main.async { [onFailure] in onFailure(error) }
    }
}

/// macOS warps to whole points. Keep the remaining capture pixels for both mouse and keyboard
/// input, but never carry them over to a different display or pixel scale.
struct RegionCursorPosition {
    struct Display: Equatable {
        let frame: CGRect
        let scale: CGFloat

        var size: (width: Int, height: Int) {
            (max(1, Int((frame.width * scale).rounded())), max(1, Int((frame.height * scale).rounded())))
        }

        func pixel(forGlobal point: CGPoint) -> RegionPixelPoint {
            clamp(RegionPixelPoint(
                x: Int(((point.x - frame.minX) * scale).rounded()),
                y: Int(((frame.maxY - point.y) * scale).rounded())
            ))
        }

        func global(forPixel pixel: RegionPixelPoint) -> CGPoint {
            CGPoint(x: frame.minX + CGFloat(pixel.x) / scale, y: frame.maxY - CGFloat(pixel.y) / scale)
        }

        /// The cursor stays on the display: the last pixel column and row map to the far edges.
        func clamp(_ pixel: RegionPixelPoint) -> RegionPixelPoint {
            RegionPixelPoint(x: min(max(pixel.x, 0), size.width - 1), y: min(max(pixel.y, 0), size.height - 1))
        }
    }

    private var offset = RegionPixelPoint(x: 0, y: 0)
    private var offsetDisplay: Display?

    mutating func remember(_ pointer: RegionPixelPoint, cursor: RegionPixelPoint, on display: Display) {
        offset = RegionPixelPoint(x: pointer.x - cursor.x, y: pointer.y - cursor.y)
        offsetDisplay = display
    }

    func pixel(at location: CGPoint, on display: Display) -> RegionPixelPoint {
        let pixel = display.pixel(forGlobal: location)
        guard offsetDisplay == display else { return pixel }
        return RegionPixelPoint(x: pixel.x + offset.x, y: pixel.y + offset.y)
    }

    func adjustedLocation(at location: CGPoint, on display: Display) -> CGPoint? {
        guard offsetDisplay == display, offset.x != 0 || offset.y != 0 else { return nil }
        return display.global(forPixel: display.clamp(pixel(at: location, on: display)))
    }
}

/// While slowing, the cursor is detached from the mouse and hidden. Each move's delta is scaled
/// by `RegionPrecisionPointer` and the cursor follows it. `end()` re-attaches and shows it.
@MainActor
private final class RegionCursorController {
    /// Command, not Control: Control-click is a right-click and Control-arrows switch Spaces.
    static let slowModifier: NSEvent.ModifierFlags = .command
    private typealias Display = RegionCursorPosition.Display

    private var precision: RegionPrecisionPointer
    private var position = RegionCursorPosition()
    private var residual = CGPoint.zero
    /// The display the pointer is slowed on; nil when it is not slowed.
    private var slowDisplay: Display?
    /// Where the last warp put the real cursor.
    private var cursorPixel = RegionPixelPoint(x: 0, y: 0)
    private var cursorHidden = false
    private var detached = false
    var onSlowEnded: (() -> Void)?

    init(slowPointerPercent: Int) {
        precision = RegionPrecisionPointer(factor: Double(slowPointerPercent) / 100) ?? RegionPrecisionPointer()
    }

    var isSlowing: Bool { slowDisplay != nil }

    func logicalLocation(at location: CGPoint, geometry: RegionMagnifierGeometry) -> CGPoint {
        let display = Display(frame: geometry.screenFrame, scale: geometry.scale)
        if slowDisplay == display { return display.global(forPixel: precision.lastWarp) }
        return position.adjustedLocation(at: location, on: display) ?? location
    }

    /// The pointer for a mouse event at `location` (AppKit global coordinates), slowed while
    /// Command is held. Nil when the event's own location is the pointer.
    func pointer(
        for event: NSEvent, at location: CGPoint, frame: CGRect, scale: CGFloat
    ) -> (location: CGPoint, slowed: Bool)? {
        let display = Display(frame: frame, scale: scale)
        guard event.modifierFlags.contains(Self.slowModifier) else {
            end()
            return position.adjustedLocation(at: location, on: display).map { ($0, false) }
        }
        if let slowDisplay, slowDisplay != display {
            end()
        }
        if slowDisplay == nil {
            // Start where the pointer was before this event, so its own move is slowed too.
            begin(on: display, at: location, before: CGPoint(x: event.deltaX * scale, y: event.deltaY * scale))
        }

        residual.x += event.deltaX * scale
        residual.y += event.deltaY * scale
        let step = RegionPixelPoint(x: Int(residual.x.rounded(.towardZero)), y: Int(residual.y.rounded(.towardZero)))
        residual.x -= CGFloat(step.x)
        residual.y -= CGFloat(step.y)
        let previous = precision.lastWarp
        guard step.x != 0 || step.y != 0 else { return (display.global(forPixel: previous), true) }

        let moved = RegionPixelPoint(x: previous.x + step.x, y: previous.y + step.y)
        var settled = precision.next(moved) ?? moved
        let clamped = display.clamp(settled)
        if clamped != settled {
            precision.rebase(clamped)
            settled = clamped
        }
        if settled != previous {
            warp(to: settled, on: display)
        }
        return (display.global(forPixel: settled), true)
    }

    /// Moves the pointer by whole capture pixels and returns its new AppKit global location.
    func nudge(dx: Int, dy: Int, frame: CGRect, scale: CGFloat) -> CGPoint {
        let display = Display(frame: frame, scale: scale)
        let start = slowDisplay == display
            ? precision.lastWarp : display.clamp(position.pixel(at: NSEvent.mouseLocation, on: display))
        return move(to: RegionPixelPoint(x: start.x + dx, y: start.y + dy), on: display)
    }

    /// Puts the pointer on a capture-pixel edge, so a press after keyboard aiming starts there.
    @discardableResult
    func move(to pixel: RegionPixelPoint, frame: CGRect, scale: CGFloat) -> CGPoint {
        move(to: pixel, on: Display(frame: frame, scale: scale))
    }

    func end() {
        if detached {
            CGAssociateMouseAndMouseCursorPosition(1)
            detached = false
        }
        if cursorHidden {
            NSCursor.unhide()
            cursorHidden = false
        }
        guard let display = slowDisplay else { return }
        // Keep the slowed position as the pointer, although the cursor is on a whole point.
        position.remember(precision.lastWarp, cursor: cursorPixel, on: display)
        precision.reset()
        residual = .zero
        slowDisplay = nil
        onSlowEnded?()
    }

    private func move(to pixel: RegionPixelPoint, on display: Display) -> CGPoint {
        if let slowDisplay, slowDisplay != display {
            end()
        }
        let target = display.clamp(pixel)
        warp(to: target, on: display)
        if isSlowing {
            precision.rebase(target)
            residual = .zero
        } else {
            position.remember(target, cursor: cursorPixel, on: display)
        }
        return display.global(forPixel: target)
    }

    private func begin(on display: Display, at location: CGPoint, before move: CGPoint) {
        var start = position.pixel(at: location, on: display)
        start = display.clamp(RegionPixelPoint(
            x: start.x - Int(move.x.rounded()), y: start.y - Int(move.y.rounded())
        ))
        slowDisplay = display
        _ = precision.next(start)
        residual = .zero
        // The crosshair shows the slowed position; the system cursor would hop between warps.
        if !cursorHidden {
            NSCursor.hide()
            cursorHidden = true
        }
        if !detached {
            detached = CGAssociateMouseAndMouseCursorPosition(0) == .success
        }
        warp(to: start, on: display)
    }

    /// Warps the real cursor to the whole point at or before `pixel`, and remembers its pixel.
    private func warp(to pixel: RegionPixelPoint, on display: Display) {
        let primaryHeight = CaptureCoordinateMath.primaryDisplayHeight(forDisplayFrames: NSScreen.screens.map(\.frame))
        let location = display.global(forPixel: pixel)
        let point = CGPoint(x: location.x.rounded(.down), y: (primaryHeight - location.y).rounded(.down))
        CGWarpMouseCursorPosition(point)
        cursorPixel = display.pixel(forGlobal: CGPoint(x: point.x, y: primaryHeight - point.y))
        // A warp pauses mouse input briefly unless the cursor is attached again right away.
        if !detached {
            CGAssociateMouseAndMouseCursorPosition(1)
        }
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

    static func selectRegion(
        on screen: NSScreen?, excludingApplications: Set<String> = [],
        frozenFrames: [CGDirectDisplayID: FrozenDisplayFrame]? = nil,
        precisionTool: PrecisionTool? = nil
    ) async -> CaptureRegion? {
        activeSelector?.cancel()

        return await withCheckedContinuation { continuation in
            let selector = RegionSelectorController(
                screen: screen, excludedBundleIdentifiers: excludingApplications, frozenFrames: frozenFrames,
                precisionTool: precisionTool, completion: { region in
                    Self.activeSelector = nil
                    continuation.resume(returning: region)
                }
            )
            Self.activeSelector = selector
            selector.show()
        }
    }
}

enum PrecisionTool {
    case color
    case measure
    case barcode

    var picksPixel: Bool {
        if case .color = self { return true }
        return false
    }
}

struct SampledColor: Hashable {
    let red: UInt8
    let green: UInt8
    let blue: UInt8

    static func sample(from image: CGImage) throws -> Self {
        var rgba = [UInt8](repeating: 0, count: 4)
        let drawn = rgba.withUnsafeMutableBytes { bytes in
            guard image.width == 1, image.height == 1,
                  let space = CGColorSpace(name: CGColorSpace.sRGB),
                  let context = CGContext(data: bytes.baseAddress, width: 1, height: 1, bitsPerComponent: 8,
                                          bytesPerRow: 4, space: space,
                                          bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return false }
            context.draw(image, in: CGRect(x: 0, y: 0, width: 1, height: 1))
            return true
        }
        guard drawn else { throw CaptureError.regionCropFailed }
        return Self(red: rgba[0], green: rgba[1], blue: rgba[2])
    }

    func formatted(_ format: PrecisionColorFormat) -> String {
        format.string(red: red, green: green, blue: blue)
    }

    var swatches: [Self] {
        // Keep seven distinct choices even when the sampled color is near black or white.
        let roomAbove = (255 - Int(min(red, green, blue))) / 16
        let roomBelow = Int(max(red, green, blue)) / 16
        let darker = min(roomBelow, max(3, 6 - roomAbove))
        return (-darker...(6 - darker)).map { step in
            func shift(_ channel: UInt8) -> UInt8 { UInt8(clamping: Int(channel) + step * 16) }
            return Self(red: shift(red), green: shift(green), blue: shift(blue))
        }
    }
}

enum PrecisionColorFormat: String, CaseIterable {
    case hex = "HEX"
    case rgb = "RGB"
    case hsl = "HSL"

    func string(from image: CGImage) throws -> String {
        try SampledColor.sample(from: image).formatted(self)
    }

    func string(red: UInt8, green: UInt8, blue: UInt8) -> String {
        switch self {
        case .hex: return String(format: "#%02X%02X%02X", Int(red), Int(green), Int(blue))
        case .rgb: return "rgb(\(red), \(green), \(blue))"
        case .hsl:
            let r = Double(red) / 255, g = Double(green) / 255, b = Double(blue) / 255
            let high = max(r, g, b), low = min(r, g, b)
            let delta = high - low, lightness = (high + low) / 2
            let saturation = delta == 0 ? 0 : delta / (1 - abs(2 * lightness - 1))
            var hue = 0.0
            if delta > 0 {
                if high == r { hue = (g - b) / delta }
                else if high == g { hue = (b - r) / delta + 2 }
                else { hue = (r - g) / delta + 4 }
            }

            let degrees = (Int((hue * 60).rounded()) + 360) % 360
            return "hsl(\(degrees), \(Int((saturation * 100).rounded()))%, \(Int((lightness * 100).rounded()))%)"
        }
    }
}

extension CaptureRegion {
    var precisionDimensions: String {
        "\(pixelWidth) × \(pixelHeight) px · "
            + String(format: "%.2f × %.2f pt", Double(pixelWidth) / Double(scaleFactor),
                     Double(pixelHeight) / Double(scaleFactor))
    }

    /// The region as the frozen frame crops it: pixels from the top-left corner of the display's content.
    func precisionMeasurement(contentOrigin: CGPoint) -> PrecisionMeasurement {
        PrecisionMeasurement(
            x: Int(((sourceRect.minX - contentOrigin.x) * scaleFactor).rounded()),
            y: Int(((sourceRect.minY - contentOrigin.y) * scaleFactor).rounded()),
            width: pixelWidth,
            height: pixelHeight,
            scale: Double(scaleFactor)
        )
    }
}

/// A measured area written out for the result window: its size, its aspect ratio and every value
/// worth pasting. The area is in pixels from the top-left corner of its display; the display's
/// scale turns it into points.
struct PrecisionMeasurement: Equatable {
    /// One value of the measurement, listed with its own copy button.
    struct Row: Identifiable, Equatable {
        /// Stable row identity, independent of the localized label and clipboard text.
        let label: String
        /// The order of a row of numbers, shown quietly beside the label: "x, y".
        let hint: String?
        let value: String
        /// A unit or note shown quietly after the value: "px", "px²", "pt at 2×".
        let unit: String?
        let copyText: String
        let spokenLabel: String
        let spokenValue: String
        /// The row as one line of the block that copies everything.
        let line: String

        var id: String { label }
        var accessibilityLabel: String {
            // English uses sentence case after "Copy". Other languages may require capitalized nouns.
            let noun = L10n.language == "en" ? spokenLabel.lowercased() : spokenLabel
            return L10n.format("OverlayUICopyValue", noun, spokenValue)
        }
    }

    // The largest term a reduced ratio can have and still read as a ratio: 16:9 and 64:27 do,
    // 683:384 (a 1366 × 768 area) does not.
    private static let maxRatioTerm = 64

    let x: Int
    let y: Int
    let width: Int
    let height: Int
    let scale: Double

    init(x: Int, y: Int, width: Int, height: Int, scale: Double) {
        self.x = x
        self.y = y
        self.width = max(1, width)
        self.height = max(1, height)
        self.scale = scale.isFinite && scale > 0 ? scale : 1
    }

    /// Whether the display is scaled, so that points differ from pixels.
    var isScaled: Bool { abs(scale - 1) >= 0.005 }

    /// The size as the headline shows it, and as the size button copies it: "1280 × 720".
    var size: String { "\(width) × \(height)" }

    /// The reduced aspect ratio, "16:9", or a decimal one such as "1.78:1" where the reduced one is no ratio.
    var aspectRatio: String { aspect.ratio }

    var aspectCaption: String { L10n.format("OverlayUIAspectCaption", aspectRatio) }

    /// The size in points, where the display is scaled: "640 × 360 pt at 2×".
    var scaleCaption: String? { isScaled ? L10n.format("OverlayUIScaleCaption", pointSize, scaleText) : nil }

    var rows: [Row] { groups.flatMap { $0 } }

    /// Every value as one line each, for the button that copies everything.
    func copyAll() -> String {
        rows.map(\.line).joined(separator: "\n")
    }

    /// The rows in the groups they are listed in, with a divider between groups.
    var groups: [[Row]] {
        let area = Int64(width) * Int64(height)
        let diagonal = Self.number(hypot(Double(width), Double(height)))
        let (ratio, decimal, isExact) = aspect
        let terms = ratio.components(separatedBy: ":")
        let spokenRatio = L10n.format("OverlayUIRatio", terms[0], terms[1])
        let right = x + width
        let bottom = y + height
        let position = "\(x), \(y)"
        let region = "\(x), \(y), \(width), \(height)"
        let edges = "\(x), \(y), \(right), \(bottom)"

        var dimensions = [
            Row(label: "Width", hint: nil, value: "\(width)", unit: "px", copyText: "\(width)",
                spokenLabel: L10n.text("OverlayUIWidth"), spokenValue: L10n.format("OverlayUIPixels", "\(width)"), line: "Width: \(width) px"),
            Row(label: "Height", hint: nil, value: "\(height)", unit: "px", copyText: "\(height)",
                spokenLabel: L10n.text("OverlayUIHeight"), spokenValue: L10n.format("OverlayUIPixels", "\(height)"), line: "Height: \(height) px"),
            Row(label: "Size", hint: nil, value: size, unit: "px", copyText: size,
                spokenLabel: L10n.text("EditorLabelSize"), spokenValue: L10n.format("OverlayUIDimensions", width, height), line: "Size: \(size) px"),
        ]
        if isScaled {
            dimensions.append(
                Row(label: "Size in points", hint: nil, value: pointSize, unit: L10n.format("OverlayUIPointsUnit", scaleText), copyText: pointSize,
                    spokenLabel: L10n.text("OverlayUIPointSize"),
                    spokenValue: L10n.format("OverlayUIPoints", Self.number(Double(width) / scale), Self.number(Double(height) / scale)),
                    line: "Size in points at \(scaleText)×: \(pointSize)")
            )
        }

        let measures = [
            Row(label: "Aspect ratio", hint: nil, value: ratio, unit: isExact ? decimal : L10n.text("OverlayUIApprox"), copyText: ratio,
                spokenLabel: L10n.text("StudioAspectRatio"),
                spokenValue: decimal.map { L10n.format("OverlayUIDecimalRatio", spokenRatio, $0) } ?? spokenRatio,
                line: "Aspect ratio: " + (decimal.map { "\(ratio) (\($0))" } ?? ratio)),
            Row(label: "Area", hint: nil, value: area.formatted(), unit: "px²", copyText: "\(area)",
                spokenLabel: L10n.text("OverlayUIArea"), spokenValue: L10n.format("OverlayUISquarePixels", "\(area)"), line: "Area: \(area) px²"),
            Row(label: "Diagonal", hint: nil, value: diagonal, unit: "px", copyText: diagonal,
                spokenLabel: L10n.text("OverlayUIDiagonal"), spokenValue: L10n.format("OverlayUIPixels", diagonal), line: "Diagonal: \(diagonal) px"),
        ]

        let placement = [
            Row(label: "Position", hint: "x, y", value: position, unit: "px", copyText: position,
                spokenLabel: L10n.text("StudioLabelPosition"), spokenValue: L10n.format("OverlayUIPosition", x, y), line: "Position (x, y): \(position) px"),
            Row(label: "Region", hint: L10n.text("OverlayUIRegionHint"), value: region, unit: "px", copyText: region,
                spokenLabel: L10n.text("PickerRegion"), spokenValue: L10n.format("OverlayUIRegionValue", x, y, width, height),
                line: "Region (x, y, width, height): \(region) px"),
            Row(label: "Edges", hint: L10n.text("OverlayUIEdgesHint"), value: edges, unit: "px", copyText: edges,
                spokenLabel: L10n.text("OverlayUIEdges"), spokenValue: L10n.format("OverlayUIEdgesValue", x, y, right, bottom),
                line: "Edges (left, top, right, bottom): \(edges) px"),
        ]
        return [dimensions, measures, placement]
    }

    private var pointSize: String {
        "\(Self.number(Double(width) / scale)) × \(Self.number(Double(height) / scale))"
    }

    private var scaleText: String { Self.number(scale) }

    /// The reduced ratio, its decimal where there is one, and whether the ratio is exact.
    private var aspect: (ratio: String, decimal: String?, isExact: Bool) {
        let divisor = Self.greatestCommonDivisor(width, height)
        let reducedWidth = width / divisor
        let reducedHeight = height / divisor
        let quotient = Double(width) / Double(height)
        if max(reducedWidth, reducedHeight) <= Self.maxRatioTerm {
            return ("\(reducedWidth):\(reducedHeight)", reducedWidth == reducedHeight ? nil : Self.number(quotient), true)
        }
        return width >= height
            ? ("\(Self.number(quotient)):1", nil, false)
            : ("1:\(Self.number(1 / quotient))", nil, false)
    }

    private static func greatestCommonDivisor(_ a: Int, _ b: Int) -> Int {
        b == 0 ? a : greatestCommonDivisor(b, a % b)
    }

    /// At most two decimals, without trailing zeros or a trailing point.
    private static func number(_ value: Double) -> String {
        var text = String(format: "%.2f", value)
        while text.hasSuffix("0") { text.removeLast() }
        if text.hasSuffix(".") { text.removeLast() }
        return text
    }

}

@MainActor
private class RegionSelectorController {
    private var windows: [RegionOverlayWindow] = []
    private let frozenFrames: [CGDirectDisplayID: FrozenDisplayFrame]?
    private let precisionTool: PrecisionTool?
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
    private let confirmRegionSelection = CaptureSettings.shared.confirmRegionSelection
    private let showRegionCaptureInstructions = CaptureSettings.shared.showRegionCaptureInstructions
    private var keyboardGeometrySessions: [ObjectIdentifier: UUID] = [:]
    private weak var keyboardOwner: RegionSelectionView?
    // Snap-to-content (S) lasts only for this region selection.
    private var snapProbe: RegionSnapProbe?
    private var snapSelection = RegionSnapSelection()
    private var snapSession = 0
    /// The overlay the pointer was last over while snapping; only it shows the highlight.
    private weak var snapView: RegionSelectionView?
    private let cursor = RegionCursorController(
        slowPointerPercent: CaptureSettings.shared.regionSlowPointerPercent
    )
    private var aspectRatio = RegionDragGeometry.aspectRatio(CaptureSettings.shared.regionAspectRatio)
    /// True while Space moving a region turned the magnifier on although M had it off.
    private var magnifierShownForMove = false

    init(
        screen: NSScreen? = nil,
        excludedBundleIdentifiers: Set<String> = [],
        frozenFrames: [CGDirectDisplayID: FrozenDisplayFrame]?,
        precisionTool: PrecisionTool?,
        completion: @escaping (CaptureRegion?) -> Void
    ) {
        self.targetScreen = screen
        self.excludedBundleIdentifiers = excludedBundleIdentifiers
        self.frozenFrames = frozenFrames
        self.precisionTool = precisionTool
        self.completion = completion
    }

    func show() {
        let screens = targetScreen.map { [$0] } ?? NSScreen.screens
        for screen in screens {
            let window = RegionOverlayWindow(
                contentRect: NSRect(origin: .zero, size: screen.frame.size),
                styleMask: [.borderless, .nonactivatingPanel],
                backing: .buffered,
                defer: false,
                screen: screen
            )
            window.hidesOnDeactivate = false
            window.level = .screenSaver
            window.isOpaque = false
            window.backgroundColor = .clear
            window.hasShadow = false
            window.ignoresMouseEvents = false
            window.acceptsMouseMovedEvents = true
            window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]

            let view = RegionSelectionView(frame: NSRect(origin: .zero, size: screen.frame.size))
            window.selectionView = view
            if let frozenFrames {
                guard let id = CaptureRegion.fullScreen(for: screen)?.displayID,
                      let frame = frozenFrames[id], frame.geometry.screenFrame == screen.frame else {
                    finish(with: nil)
                    SaveService.shared.showError(L10n.text("OverlayUIDisplayChanged"))
                    return
                }
                window.isOpaque = true
                window.backgroundColor = .black
                let container = NSView(frame: view.bounds)
                container.wantsLayer = true
                let backdrop = NSImageView(frame: view.bounds)
                backdrop.setAccessibilityElement(false)
                backdrop.image = NSImage(cgImage: frame.image, size: screen.frame.size)
                backdrop.imageScaling = .scaleAxesIndependently
                view.wantsLayer = true
                view.frozenImage = frame.image
                view.keyboardGeometry = frame.geometry
                view.setMagnifierGeometry(frame.geometry)
                container.addSubview(backdrop)
                container.addSubview(view)
                window.contentView = container
            } else {
                window.contentView = view
            }
            view.precisionTool = precisionTool
            view.confirmRegionSelection = precisionTool == nil && confirmRegionSelection
            view.showRegionCaptureInstructions = precisionTool != nil || showRegionCaptureInstructions
            view.cursorController = cursor
            view.aspectRatio = aspectRatio
            view.setAccessibilityElement(true)
            let confirmation = confirmRegionSelection ? L10n.text("OverlayUIConfirmRegion") : L10n.text("OverlayUIImmediate")
            view.setAccessibilityLabel(
                precisionTool?.picksPixel == true
                    ? L10n.text("OverlayUIPickColorHelp")
                    : [
                        L10n.text("OverlayUIRegionHelp"),
                        frozenFrames == nil ? nil : L10n.text("OverlayUIFrozen"),
                        L10n.text("OverlayUISnapHelp"),
                        precisionTool == nil ? confirmation : nil,
                        L10n.text("OverlayUIMagnifyHelp"),
                    ].compactMap { $0 }.joined(separator: " ")
            )
            view.onComplete = { [weak self] region in
                self?.finish(with: region)
            }
            view.onMouseBegin = { [weak self, weak view] in
                guard let self, let view else { return false }
                if let owner = self.keyboardOwner, owner !== view,
                   owner.hasStartCorner || owner.keyboardSelection?.phase == .ready {
                    return false
                }
                if self.snapSelection.isCommitPending {
                    self.snapSelection.reset()
                    self.showSnap()
                }
                self.keyboardGeometrySessions.removeAll()
                if let owner = self.keyboardOwner, owner !== view {
                    owner.abandonKeyboardSelection()
                }
                self.keyboardOwner = nil
                return true
            }
            view.onReview = { [weak self, weak view] in
                guard let self, let view else { return }
                self.setSnapActive(false)
                self.keyboardGeometrySessions.removeAll()
                if self.keyboardOwner !== view {
                    self.keyboardOwner?.abandonKeyboardSelection()
                }
                self.keyboardOwner = view
            }
            view.onCancel = { [weak self] in
                self?.finish(with: nil)
            }
            view.onMove = { [weak self, weak view] point in
                guard let self, let view else { return }
                guard self.keyboardOwner == nil || self.keyboardOwner === view else { return }
                self.moveMagnifier(in: view, to: point)
                self.updateSnap(in: view, at: point)
            }
            view.onSnapStep = { [weak self] delta in
                self?.stepSnap(delta) ?? false
            }
            view.onSnapCommit = { [weak self, weak view] point in
                guard let self, let view, let window = view.window else { return }
                self.commitSnap(in: view, at: window.convertPoint(toScreen: view.convert(point, to: nil)))
            }
            view.onMoveHeldChanged = { [weak self, weak view] held in
                guard let self, let view else { return }
                self.moveRegionMagnifiers(held, in: view)
            }
            view.onExit = { [weak self, weak view] in
                guard let self, let view, self.magnifierView === view,
                      !view.isDragging, !view.keyboardSelectionActive else { return }
                self.stopSampler()
            }
            window.orderFrontRegardless()
            window.makeFirstResponder(view)
            windows.append(window)
        }

        cursor.onSlowEnded = { [weak self] in
            self?.selectionViews.forEach { $0.slowPointerEnded() }
        }
        localMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .keyUp, .flagsChanged]) { [weak self] event in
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
                self?.cursor.end()
                self?.setMagnifierActive(false)
            }
        })
        observers.append(NotificationCenter.default.addObserver(
            forName: NSApplication.willTerminateNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.cursor.end()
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
                if self.frozenFrames != nil {
                    self.finish(with: nil)
                    SaveService.shared.showError(L10n.text("OverlayUIDisplayChanged"))
                    return
                }
                if !self.keyboardGeometrySessions.isEmpty
                    || self.selectionViews.contains(where: { $0.keyboardSelectionActive || $0.isMouseDragging }) {
                    self.finish(with: nil)
                    AccessibilityAnnouncementService.shared.announce(
                        L10n.text("OverlayUIGeometryChanged"), priority: .high
                    )
                    return
                }
                self.selectionViews.forEach {
                    $0.invalidateMagnifierGeometry()
                    $0.invalidateKeyboardGeometry()
                }
                if self.magnifierState.isActive, let view = self.magnifierView {
                    self.failMagnifier(in: view, error: RegionMagnifierError.invalidGeometry)
                }
            }
        })

        if frozenFrames != nil {
            let cursor = NSEvent.mouseLocation
            (windows.first(where: { $0.screen?.frame.contains(cursor) == true }) ?? windows.first)?.makeKey()
            let announcement: String
            switch precisionTool {
            case .color: announcement = L10n.text("OverlayUIFrozenColor")
            case .measure: announcement = L10n.text("OverlayUIFrozenMeasure")
            case .barcode: announcement = L10n.text("OverlayUIFrozenScan")
            case nil: announcement = L10n.text("OverlayUIFrozenCapture")
            }
            AccessibilityAnnouncementService.shared.announce(announcement, priority: .high)
        } else {
            windows.first?.makeKey()
        }
        restoreMagnifierPreference()

        // Secondary screens may need a delayed key-window request.
        if targetScreen != nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) { [weak self] in
                guard let self, !self.didFinish else { return }
                if let window = self.windows.first, !window.isKeyWindow {
                    window.makeKey()
                }
                self.restoreMagnifierPreference()
            }
        }
    }

    private func restoreMagnifierPreference() {
        guard !didFinish, precisionTool?.picksPixel == true || CaptureSettings.shared.regionMagnifierEnabled,
              !snapActive else { return }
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
        if event.type == .flagsChanged {
            if !event.modifierFlags.contains(RegionCursorController.slowModifier) {
                cursor.end()
            }
            selectionViews.forEach { $0.setModifiers(event.modifierFlags) }
            return event
        }
        if let dragging = selectionViews.first(where: { $0.isMouseDragging }),
           let handled = handleDragKey(event, in: dragging) {
            return handled ? nil : event
        }
        if event.type == .keyUp, event.keyCode == 49, selectionViews.contains(where: { $0.moveHeld }) {
            selectionViews.forEach { $0.setMoveHeld(false) }
            return nil
        }
        guard event.type == .keyDown else { return event }
        if precisionTool?.picksPixel != true, let index = Self.aspectRatioIndex(event) {
            if !event.isARepeat {
                setAspectRatio(RegionDragGeometry.aspectRatios[index])
            }
            return nil
        }
        if event.type == .keyDown,
           event.charactersIgnoringModifiers?.lowercased() == "m",
           event.modifierFlags.intersection([.command, .control, .option]).isEmpty {
            if precisionTool?.picksPixel == true { return nil }
            if magnifierShownForMove {
                // M while Space shows the magnifier keeps it on, now as the saved choice.
                magnifierShownForMove = false
                if !event.isARepeat, precisionTool == nil {
                    CaptureSettings.shared.regionMagnifierEnabled = true
                }
                return nil
            }
            let active = magnifierState.activeAfterKeyDown(isRepeat: event.isARepeat)
            if !event.isARepeat, precisionTool == nil {
                CaptureSettings.shared.regionMagnifierEnabled = active
            }
            if active, snapActive {
                setSnapActive(false)
            }
            setMagnifierActive(active)
            return nil
        }
        if event.type == .keyDown,
           event.charactersIgnoringModifiers?.lowercased() == "s",
           event.modifierFlags.intersection([.command, .control, .option]).isEmpty {
            if precisionTool?.picksPixel == true { return nil }
            if keyboardOwner?.keyboardSelection == nil, keyboardOwner != nil {
                return nil
            }
            if selectionViews.contains(where: {
                guard let phase = $0.keyboardSelection?.phase else { return false }
                return phase != .aiming
            }) {
                return nil
            }
            if !event.isARepeat {
                let active = !snapActive
                if active, let owner = keyboardOwner {
                    owner.abandonKeyboardSelection()
                    keyboardOwner = nil
                }
                if active, magnifierState.isActive {
                    if precisionTool == nil { CaptureSettings.shared.regionMagnifierEnabled = false }
                    setMagnifierActive(false)
                }
                setSnapActive(active)
                AccessibilityAnnouncementService.shared.announce(
                    active ? L10n.text("OverlayUISnapOn") : L10n.text("OverlayUISnapOff"), priority: .medium
                )
            }
            return nil
        }
        if Self.isRegionSelectionKey(event),
           selectionViews.contains(where: { $0.isMouseDragging }) {
            return nil
        }
        if event.keyCode == 36 || event.keyCode == 76 {
            guard !event.isARepeat else { return nil }
            if snapActive {
                if let pointer = snapPointer() {
                    commitSnap(in: pointer.view, at: pointer.global)
                }
                return nil
            }
        }
        // While snapping, Up and Down choose a larger or smaller area, as on Windows; Left and
        // Right do nothing. Space still switches to keyboard selection.
        if event.type == .keyDown, snapActive, keyboardOwner == nil,
           [123, 124, 125, 126].contains(Int(event.keyCode)),
           event.modifierFlags.intersection([.command, .control, .option]).isEmpty {
            if event.keyCode == 126 || event.keyCode == 125 {
                stepSnap(event.keyCode == 126 ? 1 : -1)
            }
            return nil
        }
        let pointer = NSEvent.mouseLocation
        let pointerView = windows.first(where: { $0.screen?.frame.contains(pointer) == true })?.selectionView
        let focusedView = windows.first(where: { $0.isKeyWindow })?.selectionView
        guard let view = keyboardOwner ?? pointerView ?? focusedView,
              !view.isMouseDragging,
              Self.isRegionSelectionKey(event) else { return event }

        if event.keyCode == 49, snapActive {
            setSnapActive(false)
        }
        guard let geometry = view.keyboardGeometry else {
            prepareKeyboardSelection(in: view, event: event, pointer: pointer)
            return nil
        }
        if !view.keyboardSelectionActive {
            keyboardOwner = view
            view.beginKeyboardSelection(at: pointerLocation(in: view, at: pointer), geometry: geometry)
        }
        return view.handleKeyboardEvent(event) ? nil : event
    }

    /// While dragging, arrows nudge the pointer, Space moves the region and C draws from the center.
    /// Returns nil for keys the drag does not use.
    private func handleDragKey(_ event: NSEvent, in view: RegionSelectionView) -> Bool? {
        if event.charactersIgnoringModifiers?.lowercased() == "c" {
            if event.type == .keyDown, !event.modifierFlags.intersection([.command, .control, .option]).isEmpty {
                return nil
            }
            view.setCenterHeld(event.type == .keyDown)
            return true
        }
        let keyCode = Int(event.keyCode)
        switch event.type {
        case .keyDown where [123, 124, 125, 126].contains(keyCode):
            guard !event.modifierFlags.contains(.control) else { return true }
            let step = event.modifierFlags.contains(.shift) ? 10 : 1
            switch keyCode {
            case 123: view.nudgePointer(dx: -step, dy: 0)
            case 124: view.nudgePointer(dx: step, dy: 0)
            case 125: view.nudgePointer(dx: 0, dy: step)
            default: view.nudgePointer(dx: 0, dy: -step)
            }
            return true
        case .keyDown where keyCode == 49:
            // Space moves the dragged region; it must not start or finish a keyboard selection.
            view.setMoveHeld(true)
            return true
        case .keyUp where keyCode == 49:
            view.setMoveHeld(false)
            return true
        case .keyDown where [36, 76].contains(keyCode):
            return true
        default:
            return nil
        }
    }

    /// Number keys 1 to 5, on the main row or the keypad, pick the ratio Shift locks to.
    private static func aspectRatioIndex(_ event: NSEvent) -> Int? {
        guard event.type == .keyDown, !event.modifierFlags.contains(.control) else { return nil }
        let keys: [UInt16] = [18, 19, 20, 21, 23]
        let keypad: [UInt16] = [83, 84, 85, 86, 87]
        return keys.firstIndex(of: event.keyCode) ?? keypad.firstIndex(of: event.keyCode)
    }

    private func setAspectRatio(_ ratio: RegionAspectRatio) {
        aspectRatio = ratio
        CaptureSettings.shared.regionAspectRatio = ratio.id
        selectionViews.forEach { $0.aspectRatio = ratio }
        AccessibilityAnnouncementService.shared.announce(L10n.format("OverlayUILockRatio", ratio.id), priority: .medium)
    }

    /// Space moving a region shows a magnifier on the pointer and one on the opposite corner,
    /// even when M has the magnifier off.
    private func moveRegionMagnifiers(_ held: Bool, in view: RegionSelectionView) {
        guard !didFinish else { return }
        if held {
            if !magnifierState.isActive {
                magnifierShownForMove = true
                setMagnifierActive(true)
            } else {
                moveMagnifier(in: view, to: view.magnifierPoint)
            }
        } else if magnifierShownForMove {
            magnifierShownForMove = false
            setMagnifierActive(false)
        } else {
            moveMagnifier(in: view, to: view.magnifierPoint)
        }
    }

    private static func isRegionSelectionKey(_ event: NSEvent) -> Bool {
        guard event.modifierFlags.intersection([.command, .control, .option]).isEmpty else { return false }
        return [36, 49, 76, 123, 124, 125, 126].contains(Int(event.keyCode))
    }

    private func prepareKeyboardSelection(in view: RegionSelectionView, event: NSEvent, pointer: CGPoint) {
        let identifier = ObjectIdentifier(view)
        view.pendingInputs.append(.key(event))
        guard keyboardGeometrySessions[identifier] == nil else { return }
        keyboardOwner = view
        let start = pointerLocation(in: view, at: pointer)
        view.needsDisplay = true
        let session = UUID()
        keyboardGeometrySessions[identifier] = session
        let windowIDs = Set(windows.compactMap { window -> CGWindowID? in
            window.windowNumber > 0 ? CGWindowID(window.windowNumber) : nil
        })
        guard windowIDs.count == windows.count else {
            keyboardGeometrySessions[identifier] = nil
            view.showKeyboardGeometryUnavailable()
            AccessibilityAnnouncementService.shared.announce(
                L10n.text("OverlayUIUseMouse"), priority: .high
            )
            return
        }
        let excluded = excludedBundleIdentifiers
        let includeTinyClips = CaptureSettings.shared.includeTinyClipsInCapture
        Task {
            do {
                let geometry = try await Self.resolveKeyboardGeometry(
                    for: view, overlayWindowIDs: windowIDs,
                    excludedBundleIdentifiers: excluded, includeTinyClips: includeTinyClips
                )
                guard !didFinish, keyboardGeometrySessions[identifier] == session,
                      windows.contains(where: { $0.selectionView === view }) else { return }
                keyboardGeometrySessions[identifier] = nil
                if magnifierView === view, samplerReady, view.magnifierGeometry != geometry {
                    failMagnifier(in: view, error: RegionMagnifierError.invalidGeometry)
                }
                let inputs = view.pendingInputs
                view.beginKeyboardSelection(at: start, geometry: geometry)
                for input in inputs where !didFinish {
                    switch input {
                    case .key(let event): _ = view.handleKeyboardEvent(event)
                    case .move(let point): view.aimKeyboardSelection(at: point)
                    case .click(let point): view.placeKeyboardCorner(at: point)
                    }
                }
            } catch is CancellationError {
                return
            } catch {
                guard keyboardGeometrySessions[identifier] == session else { return }
                keyboardGeometrySessions[identifier] = nil
                view.showKeyboardGeometryUnavailable()
                NSLog("Region keyboard geometry unavailable: %@", error.localizedDescription)
                AccessibilityAnnouncementService.shared.announce(
                    L10n.text("OverlayUIUseMouse"), priority: .high
                )
            }
        }
    }

    private func pointerLocation(in view: RegionSelectionView, at location: CGPoint) -> NSPoint {
        if let window = view.window,
           targetScreen != nil || window.screen?.frame.contains(location) == true {
            let pointer = view.pointerGeometry.map { cursor.logicalLocation(at: location, geometry: $0) } ?? location
            return view.convert(window.convertPoint(fromScreen: pointer), from: nil)
        }
        return NSPoint(x: view.bounds.midX, y: view.bounds.midY)
    }

    private static func resolveKeyboardGeometry(
        for view: RegionSelectionView,
        overlayWindowIDs: Set<CGWindowID>,
        excludedBundleIdentifiers: Set<String>,
        includeTinyClips: Bool
    ) async throws -> RegionMagnifierGeometry {
        guard let screen = view.window?.screen,
              let displayID = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID
        else {
            throw RegionMagnifierError.displayNotFound
        }
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: false)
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
            overlayWindowIDs: overlayWindowIDs.union(ScreenshotPins.shared.windowIDs)
                .union(ScreenshotPreviewStack.shared.windowIDs)
        )
        let filter = SCContentFilter(
            display: display,
            excludingApplications: content.applications.filter { policy.excludesApplication($0.bundleIdentifier) },
            exceptingWindows: content.windows.filter {
                policy.includesWindow($0.windowID, owner: $0.owningApplication?.bundleIdentifier)
            }
        )
        let scale = CGFloat(filter.pointPixelScale)
        let contentRect = filter.contentRect
        guard scale.isFinite, scale > 0, contentRect.width > 0, contentRect.height > 0 else {
            throw RegionMagnifierError.invalidGeometry
        }
        guard let currentScreen = view.window?.screen else { throw RegionMagnifierError.invalidGeometry }
        let currentDisplayID = currentScreen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")]
            as? CGDirectDisplayID
        guard currentScreen.frame == screen.frame, currentDisplayID == displayID else {
            throw RegionMagnifierError.invalidGeometry
        }
        return RegionMagnifierGeometry(screenFrame: screen.frame, contentRect: contentRect, scale: scale)
    }

    private var selectionViews: [RegionSelectionView] {
        windows.compactMap(\.selectionView)
    }

    private func setSnapActive(_ active: Bool) {
        guard !didFinish else { return }
        snapActive = active
        stopSnapProbe()
        selectionViews.forEach { $0.setSnapMode(active) }
        guard active else { return }

        let primaryHeight = CaptureCoordinateMath.primaryDisplayHeight(
            forDisplayFrames: NSScreen.screens.map(\.frame)
        )
        snapSession += 1
        let session = snapSession
        snapProbe = RegionSnapProbe(
            windows: currentSnapWindows(primaryScreenHeight: primaryHeight),
            source: RegionSnapPixelSource()
        ) { [weak self] result in
            self?.applySnapResult(result, session: session)
        }

        let cursor = NSEvent.mouseLocation
        guard let window = windows.first(where: { $0.screen?.frame.contains(cursor) == true }),
              let view = window.selectionView else { return }
        updateSnap(in: view, at: view.convert(window.convertPoint(fromScreen: cursor), from: nil))
    }

    private func stopSnapProbe() {
        snapProbe?.stop()
        snapProbe = nil
        snapSelection.reset()
        snapView = nil
    }

    private func updateSnap(in view: RegionSelectionView, at point: NSPoint) {
        guard snapActive, !didFinish, !view.isDragging, !view.keyboardSelectionActive,
              !snapSelection.isCommitPending, let window = view.window, let snapProbe else { return }
        let global = window.convertPoint(toScreen: view.convert(point, to: nil))
        snapView = view
        snapSelection.move(to: global, token: snapProbe.request(at: global))
        showSnap()
    }

    private func applySnapResult(_ result: RegionSnapProbe.Result, session: Int) {
        guard snapActive, !didFinish, session == snapSession,
              snapSelection.update(result.target, token: result.token) else { return }
        showSnap()
        if let commit = snapSelection.takePendingCommit() {
            completeSnap(commit)
        }
    }

    private func showSnap() {
        let selected = snapSelection.selected
        for view in selectionViews {
            if view === snapView {
                view.setSnapFrame(selected?.bounds, label: selected.map { RegionSnapGeometry.describe($0.role) })
            } else {
                view.setSnapFrame(nil, label: nil)
            }
        }
    }

    /// The overlay under the pointer and the pointer's position in AppKit global coordinates.
    private func snapPointer() -> (view: RegionSelectionView, global: CGPoint)? {
        let cursor = NSEvent.mouseLocation
        guard let view = windows.first(where: { $0.screen?.frame.contains(cursor) == true })?
            .selectionView else { return nil }
        return (view, cursor)
    }

    /// Wait for the lookup at the click or Return position so a previous area is never selected.
    private func commitSnap(in view: RegionSelectionView, at global: CGPoint) {
        guard snapActive, !didFinish, !view.keyboardSelectionActive, let snapProbe else { return }
        snapView = view
        let commit = snapSelection.commit(at: global) { snapProbe.request(at: global) }
        showSnap()
        completeSnap(commit)
    }

    private func completeSnap(_ commit: RegionSnapCommit) {
        guard case .capture(let element) = commit else { return }
        snapView?.commitSnap(element.bounds)
    }

    /// Moves the highlight to a larger (positive `delta`) or smaller area. Returns false when
    /// nothing is highlighted, so the event is not consumed.
    @discardableResult
    private func stepSnap(_ delta: Int) -> Bool {
        guard snapActive, !didFinish, snapSelection.selected != nil, !snapSelection.isCommitPending,
              !selectionViews.contains(where: { $0.isDragging }) else { return false }
        if snapSelection.step(delta) {
            showSnap()
        }
        return true
    }

    /// Reads visible app windows from Window Server, frontmost first. Bounds stay readable in the
    /// App Sandbox without Screen Recording access.
    private func currentSnapWindows(primaryScreenHeight: CGFloat) -> [RegionSnapWindow] {
        guard let info = CGWindowListCopyWindowInfo(
            [.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID
        ) as? [[String: Any]] else { return [] }
        let overlayIDs = Set(windows.map { CGWindowID($0.windowNumber) })
        let includeTinyClips = CaptureSettings.shared.includeTinyClipsInCapture
        let ownPID = ProcessInfo.processInfo.processIdentifier
        return info.compactMap { window -> RegionSnapWindow? in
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
            return RegionSnapWindow(
                windowID: CGWindowID(number.uint32Value),
                ownerPID: pid,
                frame: RegionSnapWindow.appKitFrame(
                    fromWindowServerFrame: bounds, primaryScreenHeight: primaryScreenHeight
                )
            )
        }
    }

    private func setMagnifierActive(_ active: Bool) {
        guard magnifierState.isActive != active else { return }
        magnifierState.setActive(active)
        if !active {
            stopSampler()
            return
        }

        let draggingWindow = windows.first {
            $0.selectionView?.isDragging == true
        }
        let keyboardWindow = windows.first {
            $0.selectionView?.keyboardSelectionActive == true
        }
        let cursor = NSEvent.mouseLocation
        guard let window = draggingWindow ?? keyboardWindow
                ?? windows.first(where: { $0.screen?.frame.contains(cursor) == true }),
              let view = window.selectionView else { return }
        let point = view.keyboardSelectionActive ? view.keyboardAimViewPoint : pointerLocation(in: view, at: cursor)
        moveMagnifier(in: view, to: point)
    }

    private func moveMagnifier(in view: RegionSelectionView, to point: NSPoint) {
        guard magnifierState.isActive, !didFinish else { return }
        if magnifierView !== view {
            startSampler(in: view)
        }
        view.moveMagnifier(to: point)
        if let image = view.frozenImage, let geometry = view.magnifierGeometry {
            let bounds = geometry.sampleBounds(forImageBoundary: view.magnifierImageBoundary(geometry))
            guard let sample = image.cropping(to: bounds) else {
                failMagnifier(in: view, error: RegionMagnifierError.invalidFrame)
                return
            }
            var frozenSample = RegionMagnifierSample(token: magnifierState.nextRequest(), bounds: bounds, image: sample)
            if let corner = view.moveMagnifierCorner {
                let secondaryBounds = geometry.sampleBounds(
                    forImageBoundary: geometry.imageBoundary(forSelectionPoint: corner.edge)
                )
                frozenSample.secondary = image.cropping(to: secondaryBounds).map { (secondaryBounds, $0) }
            }
            view.setMagnifierSample(frozenSample)
            return
        }
        guard !samplerFailed, samplerReady, let sampler, let geometry = view.magnifierGeometry else { return }
        var request = RegionMagnifierRequest(
            token: magnifierState.nextRequest(),
            bounds: geometry.liveSampleBounds(forImageBoundary: view.magnifierImageBoundary(geometry))
        )
        if let corner = view.moveMagnifierCorner {
            request.secondaryBounds = geometry.liveSampleBounds(
                forImageBoundary: geometry.imageBoundary(forSelectionPoint: corner.edge)
            )
        }
        sampler.update(request)
    }

    private func startSampler(in view: RegionSelectionView) {
        stopSampler()
        magnifierView = view
        view.showMagnifier()
        guard view.frozenImage == nil else { return }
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
                      self.magnifierState.accept(sample.token) else { return }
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
                if view.keyboardSelectionActive, let keyboardGeometry = view.keyboardGeometry,
                   keyboardGeometry != geometry {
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
        magnifierState.invalidate()
        sampler?.stop()
        NSLog("Region magnifier unavailable: %@", error.localizedDescription)
        view.showMagnifierUnavailable()
        AccessibilityAnnouncementService.shared.announce(
            L10n.text("OverlayUIMagnifierFallback"), priority: .medium
        )
    }

    private func stopSampler() {
        magnifierState.invalidate()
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
        cursor.end()
        magnifierShownForMove = false
        keyboardOwner = nil
        keyboardGeometrySessions.removeAll()
        setMagnifierActive(false)
        stopSnapProbe()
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
    var precisionTool: PrecisionTool?
    var frozenImage: CGImage?
    var onComplete: ((CaptureRegion) -> Void)?
    var onCancel: (() -> Void)?
    var onMove: ((NSPoint) -> Void)?
    var onExit: (() -> Void)?
    var onMouseBegin: (() -> Bool)?
    var onReview: (() -> Void)?
    /// Asks for a larger (positive) or smaller snap area; returns whether it was handled.
    var onSnapStep: ((Int) -> Bool)?
    /// Asks to capture the snap area at this view point (a click while snapping).
    var onSnapCommit: ((NSPoint) -> Void)?
    /// Space started or stopped moving the dragged region.
    var onMoveHeldChanged: ((Bool) -> Void)?
    var cursorController: RegionCursorController?
    /// The ratio Shift locks a drag to.
    var aspectRatio = RegionDragGeometry.square {
        didSet { refreshDrag() }
    }
    /// Where the slowed pointer is while Command is held; the system cursor is hidden then.
    private var slowPointerPoint: NSPoint?
    private var drag: RegionDrag?
    private var modifiers: NSEvent.ModifierFlags = []
    private(set) var moveHeld = false
    private var centerHeld = false

    private var startPoint: NSPoint?
    private var currentPoint: NSPoint?
    // Preserve input order while ScreenCaptureKit resolves the display's pixel scale.
    enum PendingInput {
        case key(NSEvent)
        case move(NSPoint)
        case click(NSPoint)
    }
    var pendingInputs: [PendingInput] = []
    private var keyboardPreparation: Bool { !pendingInputs.isEmpty }
    var hasStartCorner: Bool {
        keyboardSelection?.phase == .anchored || pendingInputs.contains {
            if case .key(let event) = $0 { return event.keyCode == 49 && !event.isARepeat }
            return false
        }
    }
    private var keyboardGeometryUnavailable = false
    var keyboardSelectionActive = false
    var keyboardGeometry: RegionMagnifierGeometry?
    var keyboardSelection: RegionKeyboardSelection?
    var confirmRegionSelection = false
    var showRegionCaptureInstructions = true
    private var trackingArea: NSTrackingArea?
    private var magnifierVisible = false
    private var magnifierUnavailable = false
    private var magnifierSample: RegionMagnifierSample?
    private(set) var magnifierGeometry: RegionMagnifierGeometry?
    private(set) var magnifierPoint: NSPoint = .zero
    private var snapMode = false
    /// The snapped area in view coordinates, shown until a drag turns freeform.
    private(set) var snapFrame: NSRect?
    private var snapLabel = L10n.text("PickerWindow")
    private var snapScrollDistance: CGFloat = 0
    private var freeform = false
    private static let clickSlop: CGFloat = 4
    /// Trackpad scrolling distance, in points, that steps one snap level.
    private static let snapScrollStep: CGFloat = 24

    var isDragging: Bool { startPoint != nil }
    var isMouseDragging: Bool { startPoint != nil }

    /// The capture-pixel grid of this display: the magnifier's or keyboard aiming's when it matches,
    /// so a drag after aiming stays on the grid it aimed on, else the screen's.
    var pointerGeometry: RegionMagnifierGeometry? {
        guard let screen = window?.screen else { return nil }
        if let drag { return drag.geometry.screenFrame == screen.frame ? drag.geometry : nil }
        return magnifierGeometry.flatMap { $0.screenFrame == screen.frame ? $0 : nil }
            ?? keyboardGeometry.flatMap { $0.screenFrame == screen.frame ? $0 : nil }
            ?? RegionMagnifierGeometry(
                screenFrame: screen.frame,
                contentRect: CGRect(origin: .zero, size: screen.frame.size),
                scale: screen.backingScaleFactor
            )
    }

    /// The region corner opposite the pointer while Space moves the region, for a second magnifier.
    var moveMagnifierCorner: (edge: RegionPixelPoint, pixel: RegionPixelPoint)? {
        guard moveHeld, freeform, let drag, let region = drag.region else { return nil }
        return RegionDragGeometry.oppositeCorner(of: region, pointer: drag.corner)
    }

    /// The pointer for a mouse event: slowed while Command is held, and kept on the capture pixel
    /// a nudge put it on; otherwise the event's location.
    private func pointerPoint(for event: NSEvent) -> NSPoint {
        modifiers = event.modifierFlags
        let point = clampedPoint(convert(event.locationInWindow, from: nil))
        guard let cursorController, let window, let geometry = pointerGeometry,
              let pointer = cursorController.pointer(
                for: event, at: window.convertPoint(toScreen: event.locationInWindow),
                frame: geometry.screenFrame, scale: geometry.scale
              ) else { return point }
        let adjusted = clampedPoint(convert(window.convertPoint(fromScreen: pointer.location), from: nil))
        if pointer.slowed {
            slowPointerPoint = adjusted
            needsDisplay = true
        }
        return adjusted
    }

    func slowPointerEnded() {
        guard slowPointerPoint != nil else { return }
        slowPointerPoint = nil
        needsDisplay = true
    }

    /// Shift or Command changed; the region follows at once, without a mouse move.
    func setModifiers(_ flags: NSEvent.ModifierFlags) {
        modifiers = flags
        refreshDrag()
        needsDisplay = true
    }

    func setCenterHeld(_ held: Bool) {
        guard held != centerHeld else { return }
        centerHeld = held
        refreshDrag()
    }

    func setMoveHeld(_ held: Bool) {
        guard held != moveHeld, !held || (isMouseDragging && freeform) else { return }
        moveHeld = held
        if !held {
            movePointerToCorner()
        }
        refreshDrag()
        onMoveHeldChanged?(held)
    }

    /// After Space stopped the region at the frame, puts the pointer back on the dragged corner,
    /// so the drag carries on from where the region is.
    private func movePointerToCorner() {
        guard let drag, drag.corner != drag.pointer,
              let cursorController, let window, let geometry = pointerGeometry else { return }
        let global = cursorController.move(to: drag.corner, frame: geometry.screenFrame, scale: geometry.scale)
        let point = clampedPoint(convert(window.convertPoint(fromScreen: global), from: nil))
        self.drag?.rebasePointer(to: point)
        currentPoint = point
        if cursorController.isSlowing {
            slowPointerPoint = point
        }
    }

    /// Moves the real cursor by whole capture pixels during a drag, so arrows fine-tune the corner
    /// under the pointer and releasing the button keeps it.
    func nudgePointer(dx: Int, dy: Int) {
        guard isMouseDragging, let cursorController, let window, let geometry = pointerGeometry else { return }
        let global = cursorController.nudge(dx: dx, dy: dy, frame: geometry.screenFrame, scale: geometry.scale)
        let point = clampedPoint(convert(window.convertPoint(fromScreen: global), from: nil))
        if cursorController.isSlowing {
            slowPointerPoint = point
        }
        dragPointer(to: point)
    }

    private func dragPointer(to point: NSPoint) {
        guard let start = startPoint else { return }
        updateDrag(from: start, to: point)
        guard !hasStartCorner else { return }
        currentPoint = point
        updateDragRegion()
        onMove?(point)
        needsDisplay = true
    }

    private func refreshDrag() {
        guard isMouseDragging, freeform, let point = currentPoint else { return }
        updateDragRegion()
        onMove?(point)
        needsDisplay = true
    }

    private func updateDragRegion() {
        guard freeform, let point = currentPoint else { return }
        drag?.update(
            to: point, moving: moveHeld, fromCenter: centerHeld,
            ratio: modifiers.contains(.shift) ? aspectRatio : nil
        )
    }

    private var dragCaptureRegion: CaptureRegion? {
        guard freeform, let region = drag?.region, let geometry = pointerGeometry else { return nil }
        return keyboardCaptureRegion(region, geometry: geometry)
    }

    var keyboardAimViewPoint: NSPoint {
        guard let geometry = keyboardGeometry, let point = keyboardSelection?.point else { return magnifierPoint }
        return NSPoint(
            x: CGFloat(point.x) / geometry.scale,
            y: geometry.screenFrame.height - CGFloat(point.y) / geometry.scale
        )
    }

    /// Color picking targets the pixel under the pointer. Region drags instead outline the
    /// pixel inside the fitted corner, which can stop short of the pointer.
    private func magnifierPixel(_ geometry: RegionMagnifierGeometry, at point: NSPoint) -> CGPoint {
        if precisionTool?.picksPixel == true, !keyboardSelectionActive {
            return geometry.imagePixel(forViewPoint: point)
        }
        if let region = drag?.region, let edge = dragMagnifierEdge {
            return geometry.imagePixel(forSelectionPixel: RegionDragGeometry.cornerPixel(of: region, at: edge))
        }
        let edge = magnifierImageBoundary(geometry)
        return CGPoint(x: min(edge.x, CGFloat(geometry.pixelWidth - 1)), y: min(edge.y, CGFloat(geometry.pixelHeight - 1)))
    }

    /// While dragging, the region corner under the dragged corner. A locked ratio, the centre anchor
    /// or the frame can stop the region short of the pointer; the magnifier shows where it ends.
    private var dragMagnifierEdge: RegionPixelPoint? {
        guard !keyboardSelectionActive, isMouseDragging, freeform, let drag, let region = drag.region else { return nil }
        return RegionDragGeometry.nearestCorner(of: region, to: drag.corner)
    }

    func magnifierImageBoundary(_ geometry: RegionMagnifierGeometry) -> CGPoint {
        if let edge = dragMagnifierEdge {
            return geometry.imageBoundary(forSelectionPoint: edge)
        }
        guard keyboardSelectionActive, let point = keyboardSelection?.point else {
            return geometry.imageBoundary(forViewPoint: magnifierPoint)
        }
        return CGPoint(
            x: min(max(CGFloat(point.x) - geometry.contentRect.minX * geometry.scale, 0), CGFloat(geometry.pixelWidth)),
            y: min(max(CGFloat(point.y) - geometry.contentRect.minY * geometry.scale, 0), CGFloat(geometry.pixelHeight))
        )
    }

    private func selectPixel(at point: NSPoint) {
        guard let geometry = magnifierGeometry, let screen = window?.screen,
              let displayID = CaptureRegion.fullScreen(for: screen)?.displayID else {
            SaveService.shared.showError(L10n.text("OverlayUIDisplayGone"))
            return
        }
        let pixel = magnifierPixel(geometry, at: point)
        onComplete?(CaptureRegion(
            sourceRect: CGRect(x: geometry.contentRect.minX + pixel.x / geometry.scale,
                               y: geometry.contentRect.minY + pixel.y / geometry.scale,
                               width: 1 / geometry.scale, height: 1 / geometry.scale),
            displayID: displayID, scaleFactor: geometry.scale
        ))
    }

    func abandonKeyboardSelection() {
        keyboardSelectionActive = false
        keyboardSelection = nil
        pendingInputs.removeAll()
        needsDisplay = true
    }

    func invalidateKeyboardGeometry() {
        keyboardGeometry = nil
        keyboardGeometryUnavailable = false
    }

    func showKeyboardGeometryUnavailable() {
        pendingInputs.removeAll()
        keyboardGeometryUnavailable = true
        keyboardSelectionActive = false
        needsDisplay = true
        setAccessibilityValue(L10n.text("OverlayUINoCoordinates"))
    }

    func beginKeyboardSelection(at point: NSPoint, geometry: RegionMagnifierGeometry) {
        pendingInputs.removeAll()
        keyboardGeometry = geometry
        keyboardGeometryUnavailable = false
        keyboardSelectionActive = true
        keyboardSelection = RegionKeyboardSelection(
            point: geometry.selectionPoint(forViewPoint: clampedPoint(point), picksPixel: precisionTool?.picksPixel == true),
            width: Int((geometry.screenFrame.width * geometry.scale).rounded()),
            height: Int((geometry.screenFrame.height * geometry.scale).rounded())
        )
        moveMagnifier(to: clampedPoint(point))
        updateKeyboardAccessibilityValue()
        needsDisplay = true
    }

    func handleKeyboardEvent(_ event: NSEvent) -> Bool {
        guard keyboardSelectionActive, let geometry = keyboardGeometry,
              var selection = keyboardSelection else { return false }
        switch Int(event.keyCode) {
        case 123, 124, 125, 126:
            guard selection.phase != .ready else { return true }
            let step = event.modifierFlags.contains(.shift) ? 10 : 1
            let delta: RegionPixelPoint
            switch event.keyCode {
            case 123: delta = RegionPixelPoint(x: -step, y: 0)
            case 124: delta = RegionPixelPoint(x: step, y: 0)
            case 125: delta = RegionPixelPoint(x: 0, y: step)
            default: delta = RegionPixelPoint(x: 0, y: -step)
            }
            selection.move(dx: delta.x, dy: delta.y)
            keyboardSelection = selection
            // Keep the real cursor on the crosshair, so a press after nudging starts there.
            cursorController?.move(to: selection.point, frame: geometry.screenFrame, scale: geometry.scale)
            moveMagnifier(to: keyboardAimViewPoint)
            updateKeyboardAccessibilityValue()
            onMove?(keyboardAimViewPoint)
            needsDisplay = true
            return true
        case 49:
            guard !event.isARepeat else { return true }
            if precisionTool?.picksPixel == true {
                selectPixel(at: keyboardAimViewPoint)
                return true
            }
            placeKeyboardCorner()
            return true
        case 36, 76:
            if precisionTool?.picksPixel == true {
                selectPixel(at: keyboardAimViewPoint)
                return true
            }
            guard selection.phase == .ready, let rect = selection.region,
                  let region = keyboardCaptureRegion(rect, geometry: geometry) else { return true }
            onComplete?(region)
            return true
        default:
            return false
        }
    }

    func placeKeyboardCorner(at click: NSPoint? = nil) {
        guard let geometry = keyboardGeometry, var selection = keyboardSelection,
              selection.phase != .ready else { return }
        let wasAiming = selection.phase == .aiming
        let immediate = selection.placeCorner(
            at: click.map { geometry.selectionPoint(forViewPoint: $0) }, confirm: confirmRegionSelection
        )
        keyboardSelection = selection
        if let immediate, let region = keyboardCaptureRegion(immediate, geometry: geometry) {
            onComplete?(region)
            return
        }
        if click != nil {
            onMove?(keyboardAimViewPoint)
        }
        if selection.phase == .ready {
            announceReady()
        } else if wasAiming {
            AccessibilityAnnouncementService.shared.announce(
                L10n.text("OverlayUIStartSet"), priority: .medium
            )
        } else {
            AccessibilityAnnouncementService.shared.announce(
                L10n.text("OverlayUIChangeCorner"), priority: .medium
            )
        }
        updateKeyboardAccessibilityValue()
        needsDisplay = true
    }

    private func announceReady() {
        AccessibilityAnnouncementService.shared.announce(
            L10n.text("OverlayUIReady"), priority: .medium
        )
    }

    private func keyboardCaptureRegion(
        _ rect: RegionPixelRect, geometry: RegionMagnifierGeometry
    ) -> CaptureRegion? {
        guard let window, let screen = window.screen,
              let displayID = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID
        else { return nil }
        return CaptureRegion(
            sourceRect: CGRect(
                x: CGFloat(rect.x) / geometry.scale,
                y: CGFloat(rect.y) / geometry.scale,
                width: CGFloat(rect.width) / geometry.scale,
                height: CGFloat(rect.height) / geometry.scale
            ),
            displayID: displayID,
            scaleFactor: geometry.scale
        ).pixelAligned()
    }

    private func updateKeyboardAccessibilityValue() {
        guard let selection = keyboardSelection else { return }
        if precisionTool?.picksPixel == true {
            setAccessibilityValue(L10n.format("OverlayUIColorCoordinates", selection.point.x, selection.point.y))
            return
        }
        let preview = selection.previewRegion
        let stage: String
        switch selection.phase {
        case .aiming: stage = L10n.text("OverlayUIChooseStart")
        case .anchored: stage = L10n.text("OverlayUIChooseEnd")
        case .ready: stage = L10n.text("OverlayUIConfirmCapture")
        }
        setAccessibilityValue(
            L10n.format("OverlayUISelectionValue", stage, selection.point.x, selection.point.y, preview?.width ?? 0, preview?.height ?? 0)
        )
    }

    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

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

        if keyboardPreparation {
            drawKeyboardPreparation()
        } else if keyboardGeometryUnavailable {
            drawKeyboardGeometryUnavailable()
        } else if keyboardSelectionActive, let geometry = keyboardGeometry,
                  let keyboardSelection {
            if let pixels = keyboardSelection.previewRegion, pixels.width > 0, pixels.height > 0 {
                let selectionRect = NSRect(
                    x: CGFloat(pixels.x) / geometry.scale,
                    y: geometry.screenFrame.height - CGFloat(pixels.y + pixels.height) / geometry.scale,
                    width: CGFloat(pixels.width) / geometry.scale,
                    height: CGFloat(pixels.height) / geometry.scale
                )
                NSColor.clear.setFill()
                selectionRect.fill(using: .copy)
                NSColor.controlAccentColor.setStroke()
                let path = NSBezierPath(rect: selectionRect)
                path.lineWidth = 1.5
                path.stroke()
            }
            drawKeyboardCrosshair(at: keyboardAimViewPoint)
            drawKeyboardReadout()
        } else if freeform, startPoint != nil, let region = drag?.region, let geometry = pointerGeometry {
            let selectionRect = geometry.viewRect(forSelectionRect: region)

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
            drawDimensionsLabel(for: region, near: selectionRect)
        } else if snapMode, let snapFrame {
            drawSnap(snapFrame)
        }
        if let slowPointerPoint, !keyboardSelectionActive {
            drawKeyboardCrosshair(at: slowPointerPoint)
        }
        drawHint()
        if magnifierVisible {
            drawMagnifier()
        }
    }

    private func drawKeyboardPreparation() {
        let text = L10n.text("OverlayUIPreparing")
        let attributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 13, weight: .medium),
            .foregroundColor: NSColor.white,
        ]
        let size = (text as NSString).size(withAttributes: attributes)
        let rect = NSRect(x: bounds.midX - size.width / 2 - 12, y: bounds.midY - 14,
                          width: size.width + 24, height: 28)
        NSColor.black.withAlphaComponent(0.8).setFill()
        NSBezierPath(roundedRect: rect, xRadius: 6, yRadius: 6).fill()
        (text as NSString).draw(at: NSPoint(x: rect.minX + 12, y: rect.minY + 7), withAttributes: attributes)
    }

    private func drawKeyboardGeometryUnavailable() {
        let text = L10n.text("OverlayUIMouseRetry")
        let attributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 13, weight: .medium),
            .foregroundColor: NSColor.white,
        ]
        let size = (text as NSString).size(withAttributes: attributes)
        let rect = NSRect(x: bounds.midX - size.width / 2 - 12, y: bounds.midY - 14,
                          width: size.width + 24, height: 28)
        NSColor.black.withAlphaComponent(0.85).setFill()
        NSBezierPath(roundedRect: rect, xRadius: 6, yRadius: 6).fill()
        (text as NSString).draw(at: NSPoint(x: rect.minX + 12, y: rect.minY + 7), withAttributes: attributes)
    }

    private func drawKeyboardCrosshair(at point: NSPoint) {
        let path = NSBezierPath()
        path.move(to: NSPoint(x: point.x - 12, y: point.y))
        path.line(to: NSPoint(x: point.x + 12, y: point.y))
        path.move(to: NSPoint(x: point.x, y: point.y - 12))
        path.line(to: NSPoint(x: point.x, y: point.y + 12))
        path.lineWidth = 3
        NSColor.black.withAlphaComponent(0.8).setStroke()
        path.stroke()
        path.lineWidth = 1
        NSColor.white.setStroke()
        path.stroke()
    }

    private func drawKeyboardReadout() {
        guard showRegionCaptureInstructions else { return }
        guard let selection = keyboardSelection else { return }
        let preview = selection.previewRegion
        let text: String
        if case .measure = precisionTool, let preview, let geometry = keyboardGeometry,
           let region = keyboardCaptureRegion(preview, geometry: geometry) {
            text = region.precisionDimensions
        } else if magnifierVisible && magnifierSample != nil && !magnifierUnavailable {
            text = "\(preview?.width ?? 0) × \(preview?.height ?? 0) px"
        } else {
            text = "X \(selection.point.x), Y \(selection.point.y)  ·  \(preview?.width ?? 0) × \(preview?.height ?? 0) px"
        }
        let attributes: [NSAttributedString.Key: Any] = [
            .font: RegionLabelFont.monospaced11,
            .foregroundColor: NSColor.white,
        ]
        let size = (text as NSString).size(withAttributes: attributes)
        let point = keyboardAimViewPoint
        let width = min(size.width + 16, bounds.width)
        let height = size.height + 10
        let x = min(max(point.x + 14, bounds.minX), max(bounds.minX, bounds.maxX - width))
        let y = min(max(point.y - height - 14, bounds.minY), max(bounds.minY, bounds.maxY - height))
        let rect = NSRect(x: x, y: y, width: width, height: height)
        NSColor.black.withAlphaComponent(0.82).setFill()
        NSBezierPath(roundedRect: rect, xRadius: 5, yRadius: 5).fill()
        (text as NSString).draw(at: NSPoint(x: rect.minX + 8, y: rect.minY + 5), withAttributes: attributes)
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
        guard showRegionCaptureInstructions else { return }
        let hints: [String]
        if case .color = precisionTool {
            hints = [L10n.text("OverlayUIColorHint")]
        } else if keyboardPreparation {
            hints = [L10n.text("OverlayUIPreparing")]
        } else if keyboardGeometryUnavailable {
            hints = [L10n.text("OverlayUINoCoordinates"), L10n.text("OverlayUIArrowRetry")]
        } else if keyboardSelectionActive, let keyboardSelection {
            switch keyboardSelection.phase {
            case .aiming:
                hints = [L10n.text("OverlayUIAim")]
            case .anchored:
                let action = switch precisionTool {
                case .measure: L10n.text("OverlayUIFinishMeasure")
                case .barcode: L10n.text("OverlayUIFinishScan")
                default: confirmRegionSelection ? L10n.text("OverlayUIFinishReview") : L10n.text("OverlayUIFinishCapture")
                }
                hints = [L10n.text("OverlayUIMoveCorner"), action]
            case .ready:
                hints = [L10n.text("OverlayUIConfirmCapture")]
            }
        } else if isMouseDragging && freeform {
            let action = switch precisionTool {
            case .measure: L10n.text("OverlayUIReleaseMeasure")
            case .barcode: L10n.text("OverlayUIReleaseScan")
            default: confirmRegionSelection ? L10n.text("OverlayUIReleaseReview") : L10n.text("OverlayUIReleaseCapture")
            }
            hints = [L10n.format("OverlayUIDragHint", aspectRatio.id), action]
        } else if snapMode {
            let action = switch precisionTool {
            case .measure: L10n.text("OverlayUISnapMeasure")
            case .barcode: L10n.text("OverlayUISnapScan")
            default: confirmRegionSelection ? L10n.text("OverlayUISnapReview") : L10n.text("OverlayUISnapCapture")
            }
            hints = [action, L10n.text("OverlayUISnapHint")]
        } else {
            var items: [String] = []
            if frozenImage != nil { items.append(L10n.text("OverlayUIFrozen")) }
            if case .measure = precisionTool { items.append(L10n.text("OverlayUISelectMeasure")) }
            if case .barcode = precisionTool { items.append(L10n.text("OverlayUISelectScan")) }
            items.append(L10n.format("OverlayUIStartHint", aspectRatio.id))
            hints = items
        }
        let text = (hints + [L10n.text("OverlayUIEsc")]).joined(separator: " · ")
        let attributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 11, weight: .medium),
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
        if let edge = dragMagnifierEdge, let geometry = pointerGeometry {
            magnifierPoint = NSPoint(
                x: CGFloat(edge.x) / geometry.scale,
                y: geometry.screenFrame.height - CGFloat(edge.y) / geometry.scale
            )
        } else {
            magnifierPoint = clampedPoint(point)
        }
        needsDisplay = true
    }

    func setMagnifierGeometry(_ geometry: RegionMagnifierGeometry) {
        if let currentPoint {
            drag?.resolveGeometry(geometry, at: currentPoint)
        }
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
        snapScrollDistance = 0
        if !active {
            snapFrame = nil
        }
        needsDisplay = true
    }

    /// Highlights `globalFrame` (AppKit global coordinates) as a `label` area; nil clears it.
    /// Ignored during a freeform drag.
    func setSnapFrame(_ globalFrame: CGRect?, label: String?) {
        guard snapMode, !(isDragging && freeform), !keyboardSelectionActive else { return }
        let frame = globalFrame.flatMap(localSnapFrame)
        let label = label ?? L10n.text("PickerWindow")
        guard frame != snapFrame || label != snapLabel else { return }
        snapFrame = frame
        snapLabel = label
        needsDisplay = true
        if let frame, let region = captureRegion(for: frame) {
            AccessibilityAnnouncementService.shared.announce(
                L10n.format("OverlayUISnapped", label, region.pixelWidth, region.pixelHeight), priority: .low
            )
        }
    }

    /// Captures `globalFrame` (AppKit global coordinates), the area the controller resolved under
    /// the pointer.
    func commitSnap(_ globalFrame: CGRect) {
        guard snapMode, !(isDragging && freeform),
              let frame = localSnapFrame(globalFrame), let region = captureRegion(for: frame) else { return }
        finishPointerSelection(region)
    }

    private func localSnapFrame(_ globalFrame: CGRect) -> NSRect? {
        guard let window else { return nil }
        let local = convert(window.convertFromScreen(globalFrame), from: nil).intersection(bounds)
        return local.isNull || local.isEmpty ? nil : local
    }

    private func drawSnap(_ frame: NSRect) {
        let rect = displayRect(for: frame) ?? frame
        NSColor.clear.setFill()
        rect.fill(using: .copy)

        NSColor.controlAccentColor.setStroke()
        let border = NSBezierPath(rect: rect.insetBy(dx: 1.5, dy: 1.5))
        border.lineWidth = 3
        border.stroke()

        guard showRegionCaptureInstructions, let region = captureRegion(for: frame) else { return }
        let text = "\(snapLabel) · \(region.pixelWidth) × \(region.pixelHeight)"
        let attributes: [NSAttributedString.Key: Any] = [
            .font: RegionLabelFont.monospaced12,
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
        let geometry = magnifierGeometry
        let corner = moveMagnifierCorner
        let moveGeometry = geometry ?? pointerGeometry
        let panels = RegionMagnifierGeometry.placeMagnifiers(
            at: magnifierPoint, opposite: corner.flatMap { moveGeometry?.viewPoint(forSelectionPoint: $0.edge) },
            in: bounds.size, magnifier: CGSize(width: 180, height: showRegionCaptureInstructions ? 204 : 180), gap: 20
        )
        let labelEdge: CGPoint?
        if let geometry, !magnifierUnavailable {
            if keyboardSelectionActive, let point = keyboardSelection?.point {
                labelEdge = CGPoint(x: CGFloat(point.x), y: CGFloat(point.y))
            } else if let edge = dragMagnifierEdge {
                labelEdge = CGPoint(x: CGFloat(edge.x), y: CGFloat(edge.y))
            } else {
                labelEdge = geometry.imageBoundary(forViewPoint: magnifierPoint)
            }
        } else {
            labelEdge = nil
        }
        drawMagnifierPanel(
            in: panels.primary,
            sample: magnifierSample.map { ($0.bounds, $0.image) },
            pixel: geometry.map { magnifierPixel($0, at: magnifierPoint) },
            edge: geometry.map(magnifierImageBoundary),
            labelEdge: labelEdge
        )

        guard let corner, let panel = panels.secondary, let moveGeometry else { return }
        drawMagnifierPanel(
            in: panel,
            sample: geometry == nil ? nil : magnifierSample?.secondary,
            pixel: moveGeometry.imagePixel(forSelectionPixel: corner.pixel),
            edge: moveGeometry.imageBoundary(forSelectionPoint: corner.edge),
            labelEdge: magnifierUnavailable ? nil : CGPoint(x: CGFloat(corner.edge.x), y: CGFloat(corner.edge.y))
        )
    }

    private func drawMagnifierPanel(
        in panel: NSRect, sample: (bounds: CGRect, image: CGImage)?,
        pixel: CGPoint?, edge: CGPoint?, labelEdge: CGPoint?
    ) {
        NSColor(white: 0.11, alpha: 0.96).setFill()
        NSBezierPath(roundedRect: panel, xRadius: 8, yRadius: 8).fill()
        NSColor(white: 0.5, alpha: 1).setStroke()
        NSBezierPath(roundedRect: panel.insetBy(dx: 0.5, dy: 0.5), xRadius: 8, yRadius: 8).stroke()

        let imageRect = NSRect(x: panel.minX + 10, y: panel.maxY - 170, width: 160, height: 160)
        NSColor(white: 0.06, alpha: 1).setFill()
        imageRect.fill()
        if let geometry = magnifierGeometry, let sample, let pixel, let edge,
           let context = NSGraphicsContext.current?.cgContext {
            drawMagnifierSample(
                sample, geometry: geometry, pixel: pixel, edge: edge, in: imageRect, context: context
            )
        } else {
            let message = magnifierUnavailable ? L10n.text("OverlayUINoMagnifier") : L10n.text("OverlayUILoadingMagnifier")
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

        guard showRegionCaptureInstructions else { return }
        let labelAttributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 10, weight: .medium),
            .foregroundColor: NSColor(white: 0.75, alpha: 1),
        ]
        (L10n.text("OverlayUIEdge") as NSString).draw(
            at: NSPoint(x: panel.minX + 10, y: panel.minY + 11), withAttributes: labelAttributes
        )
        if let labelEdge {
            let text = "\(Int(labelEdge.x)), \(Int(labelEdge.y)) px"
            let attributes: [NSAttributedString.Key: Any] = [
                .font: RegionLabelFont.monospaced10,
                .foregroundColor: NSColor.white,
            ]
            let size = (text as NSString).size(withAttributes: attributes)
            (text as NSString).draw(
                at: NSPoint(x: panel.maxX - size.width - 10, y: panel.minY + 11), withAttributes: attributes
            )
        }
    }

    private func drawMagnifierSample(
        _ sample: (bounds: CGRect, image: CGImage), geometry: RegionMagnifierGeometry,
        pixel: CGPoint, edge: CGPoint, in imageRect: NSRect, context: CGContext
    ) {
        // Samples arrive after the pointer moves. Lay out the panel for where the pointer is now and
        // put the latest sample at its own place in it, so the crosshair and pixel box stay locked
        // to the pointer instead of jumping ahead of a stale image for a frame.
        let frame = geometry.sampleBounds(forImageBoundary: edge)
        let cellWidth = imageRect.width / frame.width
        let cellHeight = imageRect.height / frame.height
        context.saveGState()
        context.clip(to: imageRect)
        context.interpolationQuality = .none
        context.setShouldAntialias(false)
        context.draw(sample.image, in: NSRect(
            x: imageRect.minX + (sample.bounds.minX - frame.minX) * cellWidth,
            y: imageRect.maxY - (sample.bounds.maxY - frame.minY) * cellHeight,
            width: sample.bounds.width * cellWidth,
            height: sample.bounds.height * cellHeight
        ))

        let highlightedRegion: CaptureRegion?
        if keyboardSelectionActive, let keyboardGeometry,
           let pixels = keyboardSelection?.previewRegion, pixels.width > 0, pixels.height > 0 {
            highlightedRegion = keyboardCaptureRegion(pixels, geometry: keyboardGeometry)
        } else {
            highlightedRegion = dragCaptureRegion
        }
        if let region = highlightedRegion {
            let selection = CaptureCoordinateMath.cropPixelRect(
                forSourceRect: region.sourceRect,
                contentOrigin: geometry.contentRect.origin,
                scaleFactor: geometry.scale,
                imagePixelSize: CGSize(width: geometry.pixelWidth, height: geometry.pixelHeight)
            ).intersection(frame)
            if !selection.isNull, !selection.isEmpty {
                NSColor.systemBlue.withAlphaComponent(0.19).setFill()
                NSRect(
                    x: imageRect.minX + (selection.minX - frame.minX) * cellWidth,
                    y: imageRect.maxY - (selection.maxY - frame.minY) * cellHeight,
                    width: selection.width * cellWidth,
                    height: selection.height * cellHeight
                ).fill()
            }
        }

        let grid = NSBezierPath()
        for column in 1..<Int(frame.width) {
            let x = imageRect.minX + CGFloat(column) * cellWidth
            grid.move(to: NSPoint(x: x, y: imageRect.minY))
            grid.line(to: NSPoint(x: x, y: imageRect.maxY))
        }
        for row in 1..<Int(frame.height) {
            let y = imageRect.minY + CGFloat(row) * cellHeight
            grid.move(to: NSPoint(x: imageRect.minX, y: y))
            grid.line(to: NSPoint(x: imageRect.maxX, y: y))
        }
        NSColor.black.withAlphaComponent(0.4).setStroke()
        grid.lineWidth = 1
        grid.stroke()

        let pixelRect = NSRect(
            x: imageRect.minX + (pixel.x - frame.minX) * cellWidth,
            y: imageRect.maxY - (pixel.y - frame.minY + 1) * cellHeight,
            width: cellWidth, height: cellHeight
        )
        NSColor.yellow.setStroke()
        NSBezierPath(rect: pixelRect).stroke()

        let x = min(max(imageRect.minX + (edge.x - frame.minX) * cellWidth,
                        imageRect.minX + 0.5), imageRect.maxX - 0.5)
        let y = min(max(imageRect.maxY - (edge.y - frame.minY) * cellHeight,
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

    /// The readout is the drag region itself, so it always matches what release captures.
    private func drawDimensionsLabel(for region: RegionPixelRect, near rect: NSRect) {
        guard showRegionCaptureInstructions else { return }
        guard region.width >= 1, region.height >= 1 else { return }

        var text: String
        if case .measure = precisionTool, let capture = dragCaptureRegion {
            text = capture.precisionDimensions
        } else {
            text = "X \(region.x), Y \(region.y)  ·  \(region.width) × \(region.height) px"
        }
        if modifiers.contains(.shift) {
            text += "  ·  \(aspectRatio.id)"
        }
        let attrs: [NSAttributedString.Key: Any] = [
            .font: RegionLabelFont.monospaced12,
            .foregroundColor: NSColor.white,
        ]
        let size = (text as NSString).size(withAttributes: attrs)
        let labelRect = NSRect(
            x: min(max(rect.midX - size.width / 2 - 6, 0), max(0, bounds.width - size.width - 12)),
            y: min(rect.maxY + 8, bounds.height - size.height - 6),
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
        if precisionTool?.picksPixel == true {
            selectPixel(at: pointerPoint(for: event))
            return
        }
        let anchored = hasStartCorner
        guard anchored || beginMouseSelection() else { return }
        let point = pointerPoint(for: event)
        startPoint = point
        currentPoint = point
        modifiers = event.modifierFlags
        drag = pointerGeometry.map { RegionDrag(at: point, geometry: $0) }
        moveHeld = false
        // Keep an anchored corner or snap target until the press becomes a freeform drag.
        freeform = !anchored && !snapMode
        if !anchored { onMove?(point) }
        needsDisplay = true
    }

    private func beginMouseSelection() -> Bool {
        guard onMouseBegin?() != false else { return false }
        abandonKeyboardSelection()
        keyboardGeometryUnavailable = false
        return true
    }

    override func mouseMoved(with event: NSEvent) {
        let point = pointerPoint(for: event)
        if keyboardPreparation || keyboardSelectionActive {
            guard event.deltaX != 0 || event.deltaY != 0 else { return }
            if keyboardPreparation {
                if case .move = pendingInputs.last { pendingInputs.removeLast() }
                pendingInputs.append(.move(point))
                return
            }
            aimKeyboardSelection(at: point)
        } else {
            onMove?(point)
        }
    }

    func aimKeyboardSelection(at point: NSPoint) {
        guard let keyboardGeometry, var keyboardSelection, keyboardSelection.phase != .ready else { return }
        keyboardSelection.aim(at: keyboardGeometry.selectionPoint(forViewPoint: point, picksPixel: precisionTool?.picksPixel == true))
        self.keyboardSelection = keyboardSelection
        updateKeyboardAccessibilityValue()
        needsDisplay = true
        onMove?(point)
    }

    override func mouseExited(with event: NSEvent) {
        onExit?()
    }

    /// While snapping, scrolling up (in the device's direction, so natural scrolling does not flip
    /// it) picks a larger area and scrolling down a smaller one, like ↑ and ↓.
    override func scrollWheel(with event: NSEvent) {
        guard snapMode, snapFrame != nil, !isDragging, event.momentumPhase.isEmpty else {
            if !snapMode { super.scrollWheel(with: event) }
            return
        }
        if event.phase.contains(.began) || event.phase.contains(.mayBegin) {
            snapScrollDistance = 0
        }
        let deltaY = event.isDirectionInvertedFromDevice ? -event.scrollingDeltaY : event.scrollingDeltaY
        guard deltaY != 0 else { return }
        if !event.hasPreciseScrollingDeltas {
            _ = onSnapStep?(deltaY > 0 ? 1 : -1)
            return
        }
        if (snapScrollDistance > 0) != (deltaY > 0) {
            snapScrollDistance = 0
        }
        snapScrollDistance += deltaY
        if abs(snapScrollDistance) >= Self.snapScrollStep {
            _ = onSnapStep?(snapScrollDistance > 0 ? 1 : -1)
            snapScrollDistance = 0
        }
    }

    private func updateDrag(from start: NSPoint, to point: NSPoint) {
        guard !freeform, hypot(point.x - start.x, point.y - start.y) > Self.clickSlop else { return }
        if hasStartCorner, !beginMouseSelection() { return }
        freeform = true
    }

    override func mouseDragged(with event: NSEvent) {
        guard startPoint != nil else { return }
        dragPointer(to: pointerPoint(for: event))
    }

    override func mouseUp(with event: NSEvent) {
        guard let start = startPoint else { return }
        let end = pointerPoint(for: event)
        // The region is the last one drawn, so Space, Shift and C still apply at release.
        dragPointer(to: end)
        let region = drag?.region
        let geometry = pointerGeometry
        let wasMoving = moveHeld
        startPoint = nil
        currentPoint = nil
        drag = nil
        moveHeld = false
        centerHeld = false
        if wasMoving {
            onMoveHeldChanged?(false)
        }
        needsDisplay = true
        if !freeform {
            if keyboardPreparation {
                pendingInputs.append(.click(start))
            } else if keyboardSelection?.phase == .anchored {
                placeKeyboardCorner(at: start)
            } else if snapMode {
                onSnapCommit?(start)
            }
            return
        }
        freeform = false
        let minimum = precisionTool == nil ? 2 : 1
        guard let region, region.width >= minimum, region.height >= minimum, let geometry else {
            onMove?(end)
            return
        }
        guard let capture = keyboardCaptureRegion(region, geometry: geometry) else { return }
        finishPointerSelection(capture)
    }

    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 {
            onCancel?()
        }
    }

    private func finishPointerSelection(_ region: CaptureRegion) {
        guard confirmRegionSelection else {
            onComplete?(region)
            return
        }
        guard let screen = window?.screen else { return }
        let geometry = keyboardGeometry.flatMap {
            $0.screenFrame == screen.frame && $0.scale == region.scaleFactor ? $0 : nil
        }
            ?? RegionMagnifierGeometry(
                screenFrame: screen.frame,
                contentRect: CGRect(origin: .zero, size: screen.frame.size),
                scale: region.scaleFactor
            )
        pendingInputs.removeAll()
        keyboardGeometry = geometry
        let rect = RegionPixelRect(
            x: Int((region.sourceRect.minX * geometry.scale).rounded()),
            y: Int((region.sourceRect.minY * geometry.scale).rounded()),
            width: region.pixelWidth,
            height: region.pixelHeight
        )
        keyboardSelection = RegionKeyboardSelection(
            point: RegionPixelPoint(x: rect.x + rect.width, y: rect.y + rect.height),
            width: Int((screen.frame.width * geometry.scale).rounded()),
            height: Int((screen.frame.height * geometry.scale).rounded())
        )
        keyboardSelection?.review(rect)
        keyboardSelectionActive = true
        onReview?()
        moveMagnifier(to: keyboardAimViewPoint)
        onMove?(keyboardAimViewPoint)
        updateKeyboardAccessibilityValue()
        announceReady()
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
private class RegionOverlayWindow: NSPanel {
    weak var selectionView: RegionSelectionView?
    override var canBecomeKey: Bool { true }
}
