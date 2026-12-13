import AppKit
import ScreenCaptureKit
#if !APPSTORE
import ApplicationServices
#endif

/// Supplies the element chain inside a window for region snapping.
protocol RegionSnapContentSource: AnyObject {
    /// Called on the probe queue when content for a window that was preparing becomes available.
    var onReady: (() -> Void)? { get set }

    /// The areas under `point` (AppKit global points) inside `window`, innermost first, without
    /// the window itself. Nil while the source is still preparing that window.
    func chain(in window: RegionSnapWindow, at point: CGPoint) -> [RegionSnapElement]?

    func stop()
}

enum RegionSnapContent {
    /// Whether snapping can reach areas inside apps: the Accessibility API in Direct builds once
    /// the user allows it, and visible edges in Mac App Store builds, whose sandbox does not allow
    /// the Accessibility API.
    static var isAvailable: Bool {
        #if APPSTORE
        return true
        #else
        return AXIsProcessTrusted()
        #endif
    }

    /// The source for this build, or nil to snap to whole windows only.
    static func makeSource(primaryScreenHeight: CGFloat) -> RegionSnapContentSource? {
        #if APPSTORE
        return RegionSnapPixelSource()
        #else
        return AXIsProcessTrusted()
            ? RegionSnapAccessibilitySource(primaryScreenHeight: primaryScreenHeight)
            : nil
        #endif
    }
}

/// Resolves snap targets off the main thread. Windows come from a front-to-back snapshot taken
/// when snapping starts, so the selection overlays never win the hit-test; areas inside them come
/// from a `RegionSnapContentSource`. Requests are coalesced to the latest pointer position and
/// results are delivered on the main thread.
final class RegionSnapProbe: @unchecked Sendable {
    struct Result {
        var token: Int
        var point: CGPoint
        var target: RegionSnapTarget?
    }

    private let windows: [RegionSnapWindow]
    private let source: RegionSnapContentSource?
    private let onResult: @MainActor (Result) -> Void
    private let queue = DispatchQueue(label: "com.tinyclips.region-snap-probe", qos: .userInteractive)
    private let lock = NSLock()
    private var pending: (token: Int, point: CGPoint)?
    private var latest: (token: Int, point: CGPoint)?
    private var nextToken = 0
    private var draining = false
    private var stopped = false

    /// `frontToBack` must be ordered frontmost first and exclude the selection overlays.
    init(
        windows frontToBack: [RegionSnapWindow],
        source: RegionSnapContentSource?,
        onResult: @escaping @MainActor (Result) -> Void
    ) {
        windows = frontToBack
        self.source = source
        self.onResult = onResult
        source?.onReady = { [weak self] in self?.refresh() }
    }

    /// Queues a probe at `point` (AppKit global points), replacing any pending one. Returns the
    /// token its result will carry.
    @discardableResult
    func request(at point: CGPoint) -> Int {
        lock.lock()
        defer { lock.unlock() }
        guard !stopped else { return 0 }
        nextToken += 1
        let request = (token: nextToken, point: point)
        pending = request
        latest = request
        scheduleLocked()
        return nextToken
    }

    /// Probes the latest point again under the same token, after a source finished preparing.
    func refresh() {
        lock.lock()
        defer { lock.unlock() }
        guard !stopped, let latest else { return }
        pending = latest
        scheduleLocked()
    }

    /// Stops probing. An in-flight lookup finishes in the background but is not delivered.
    func stop() {
        lock.lock()
        stopped = true
        pending = nil
        lock.unlock()
        source?.stop()
    }

    private func scheduleLocked() {
        guard !draining else { return }
        draining = true
        queue.async { [self] in drain() }
    }

    private func drain() {
        while true {
            lock.lock()
            guard !stopped, let request = pending else {
                draining = false
                lock.unlock()
                return
            }
            pending = nil
            lock.unlock()

            let result = Result(token: request.token, point: request.point, target: resolve(at: request.point))
            let onResult = onResult
            DispatchQueue.main.async {
                MainActor.assumeIsolated { onResult(result) }
            }
        }
    }

    private func resolve(at point: CGPoint) -> RegionSnapTarget? {
        guard let window = RegionSnapWindow.topmost(in: windows, at: point) else { return nil }
        let chain = source?.chain(in: window, at: point) ?? []
        return RegionSnapGeometry.resolve(innermostFirst: chain, window: window.frame, point: point)
    }
}

#if !APPSTORE
/// Reads the element under the pointer and its ancestors through the Accessibility API. Read-only:
/// it only reads roles and frames, never performs actions or changes attributes, and every call
/// has a short timeout so a busy app cannot stall selection. Used only on the probe queue.
final class RegionSnapAccessibilitySource: RegionSnapContentSource {
    private static let budget: CFAbsoluteTime = 0.25
    private static let maxDepth = 64
    private static let frameTolerance: CGFloat = 4
    private static let attributes = [
        kAXRoleAttribute, kAXPositionAttribute, kAXSizeAttribute, kAXParentAttribute,
    ] as CFArray

    var onReady: (() -> Void)?
    private let primaryScreenHeight: CGFloat
    private var applications: [pid_t: AXUIElement] = [:]

    init(primaryScreenHeight: CGFloat) {
        self.primaryScreenHeight = primaryScreenHeight
    }

    func chain(in window: RegionSnapWindow, at point: CGPoint) -> [RegionSnapElement]? {
        let deadline = CFAbsoluteTimeGetCurrent() + Self.budget
        let application = applications[window.ownerPID] ?? {
            let element = AXUIElementCreateApplication(window.ownerPID)
            AXUIElementSetMessagingTimeout(element, Float(Self.budget))
            applications[window.ownerPID] = element
            return element
        }()

        // Asking the app (not the system-wide element) hit-tests only that app's windows, so the
        // selection overlay above it is ignored.
        var hit: AXUIElement?
        guard AXUIElementCopyElementAtPosition(
            application, Float(point.x), Float(primaryScreenHeight - point.y), &hit
        ) == .success, var element = hit else { return [] }

        var chain: [RegionSnapElement] = []
        for _ in 0..<Self.maxDepth {
            guard CFAbsoluteTimeGetCurrent() < deadline else { return [] }
            AXUIElementSetMessagingTimeout(element, Float(Self.budget))
            guard let info = read(element) else { return [] }

            if let frame = info.frame, Self.isWindowRole(info.role), Self.matches(frame, window.frame) {
                return chain
            }
            if info.role == kAXWindowRole || info.role == kAXApplicationRole {
                // A different window of the app (for example a floating panel) is in front here.
                return []
            }
            if let frame = info.frame {
                chain.append(RegionSnapElement(bounds: frame, role: Self.role(for: info.role)))
            }
            guard let parent = info.parent else { return [] }
            element = parent
        }
        return []
    }

    func stop() {}

    private struct ElementInfo {
        var role: String?
        var frame: CGRect?
        var parent: AXUIElement?
    }

    private func read(_ element: AXUIElement) -> ElementInfo? {
        var values: CFArray?
        guard AXUIElementCopyMultipleAttributeValues(
            element, Self.attributes, AXCopyMultipleAttributeOptions(rawValue: 0), &values
        ) == .success, let values = values as? [AnyObject], values.count == 4 else { return nil }

        var position = CGPoint.zero
        var size = CGSize.zero
        var frame: CGRect?
        if let positionValue = Self.axValue(values[1], type: .cgPoint),
           let sizeValue = Self.axValue(values[2], type: .cgSize),
           AXValueGetValue(positionValue, .cgPoint, &position),
           AXValueGetValue(sizeValue, .cgSize, &size),
           size.width > 0, size.height > 0 {
            frame = CGRect(
                x: position.x,
                y: primaryScreenHeight - position.y - size.height,
                width: size.width,
                height: size.height
            )
        }
        let parent = CFGetTypeID(values[3]) == AXUIElementGetTypeID() ? (values[3] as! AXUIElement) : nil
        return ElementInfo(role: values[0] as? String, frame: frame, parent: parent)
    }

    private static func axValue(_ value: AnyObject, type: AXValueType) -> AXValue? {
        guard CFGetTypeID(value) == AXValueGetTypeID() else { return nil }
        let axValue = value as! AXValue
        return AXValueGetType(axValue) == type ? axValue : nil
    }

    private static func isWindowRole(_ role: String?) -> Bool {
        role == kAXWindowRole || role == "AXSheet" || role == "AXDrawer" || role == "AXPopover"
    }

    private static func matches(_ a: CGRect, _ b: CGRect) -> Bool {
        abs(a.minX - b.minX) <= frameTolerance && abs(a.minY - b.minY) <= frameTolerance
            && abs(a.maxX - b.maxX) <= frameTolerance && abs(a.maxY - b.maxY) <= frameTolerance
    }

    static func role(for axRole: String?) -> RegionSnapRole {
        switch axRole {
        case "AXWebArea", "AXTextArea":
            return .document
        case "AXScrollArea", "AXSplitGroup", "AXLayoutArea", "AXBrowser", "AXSheet", "AXDrawer", "AXPopover":
            return .pane
        case "AXGroup":
            return .group
        case "AXList":
            return .list
        case "AXOutline":
            return .tree
        case "AXTable", "AXGrid":
            return .table
        case "AXTabGroup":
            return .tab
        case "AXToolbar":
            return .toolBar
        case "AXMenuBar":
            return .menuBar
        default:
            return .other
        }
    }
}
#endif

/// Finds areas inside a window from its visible edges, for Mac App Store builds. Each window is
/// captured once with ScreenCaptureKit (already permitted for region capture) and analyzed in the
/// background; until then the probe offers the whole window. Only one window is captured and
/// analyzed at a time: a request for another window cancels the running one, which stops before
/// its next step, and replaces any queued one, so sweeping across windows analyzes only the last.
/// Reaching a window that is already analyzed likewise cancels or drops work for other windows.
/// Thread-safe.
final class RegionSnapPixelSource: RegionSnapContentSource, @unchecked Sendable {
    typealias Analyzer = @Sendable (CGWindowID) async -> RegionSnapPixelAnalysis?

    private enum Entry {
        case ready(RegionSnapPixelAnalysis)
        case failed
    }

    private static let cachedWindowLimit = 3

    private let analyzer: Analyzer?
    private let lock = NSLock()
    private var readyHandler: (() -> Void)?
    private var entries: [CGWindowID: Entry] = [:]
    private var recent: [CGWindowID] = []
    private var running: (windowID: CGWindowID, task: Task<Void, Never>)?
    private var queued: CGWindowID?
    private var content: SCShareableContent?
    private var stopped = false

    /// `analyze` replaces the ScreenCaptureKit capture and analysis, for tests.
    init(analyze: Analyzer? = nil) {
        analyzer = analyze
    }

    var onReady: (() -> Void)? {
        get { lock.withLock { readyHandler } }
        set { lock.withLock { readyHandler = newValue } }
    }

    func chain(in window: RegionSnapWindow, at point: CGPoint) -> [RegionSnapElement]? {
        lock.lock()
        defer { lock.unlock() }
        guard !stopped else { return [] }
        switch entries[window.windowID] {
        case .ready(let analysis):
            touchLocked(window.windowID)
            supersedeLocked(by: window.windowID)
            return analysis.elements(at: point, windowFrame: window.frame)
        case .failed:
            supersedeLocked(by: window.windowID)
            return []
        case nil:
            requestLocked(window.windowID)
            return nil
        }
    }

    func stop() {
        lock.lock()
        stopped = true
        readyHandler = nil
        let task = running?.task
        running = nil
        queued = nil
        entries.removeAll()
        recent.removeAll()
        content = nil
        lock.unlock()
        task?.cancel()
    }

    private func requestLocked(_ windowID: CGWindowID) {
        guard let running else {
            startLocked(windowID)
            return
        }
        if running.windowID == windowID, !running.task.isCancelled {
            queued = nil
            return
        }
        queued = windowID
        running.task.cancel()
    }

    /// The pointer is over a window that needs no analysis, so work for any other window is obsolete.
    private func supersedeLocked(by windowID: CGWindowID) {
        queued = nil
        if let running, running.windowID != windowID {
            running.task.cancel()
        }
    }

    private func startLocked(_ windowID: CGWindowID) {
        let analyzer = analyzer
        let task = Task.detached(priority: .userInitiated) { [weak self] in
            let analysis: RegionSnapPixelAnalysis?
            if let analyzer {
                analysis = await analyzer(windowID)
            } else {
                analysis = await Self.analyze(windowID: windowID, source: self)
            }
            // A cancelled lookup is not a failure: the window is analyzed again if the pointer returns.
            self?.finish(windowID, analysis: analysis, cancelled: analysis == nil && Task.isCancelled)
        }
        running = (windowID, task)
    }

    private func finish(_ windowID: CGWindowID, analysis: RegionSnapPixelAnalysis?, cancelled: Bool) {
        lock.lock()
        guard !stopped else {
            lock.unlock()
            return
        }
        running = nil
        if !cancelled {
            entries[windowID] = analysis.map(Entry.ready) ?? .failed
            touchLocked(windowID)
            while recent.count > Self.cachedWindowLimit {
                entries[recent.removeFirst()] = nil
            }
        }
        if let next = queued {
            queued = nil
            if entries[next] == nil {
                startLocked(next)
            }
        }
        let handler = cancelled ? nil : readyHandler
        lock.unlock()
        handler?()
    }

    private func touchLocked(_ windowID: CGWindowID) {
        recent.removeAll { $0 == windowID }
        recent.append(windowID)
    }

    private func shareableContent(refresh: Bool) async throws -> SCShareableContent {
        if !refresh, let cached = lock.withLock({ content }) {
            return cached
        }
        let fresh = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        lock.withLock { content = fresh }
        return fresh
    }

    private static func analyze(windowID: CGWindowID, source: RegionSnapPixelSource?) async -> RegionSnapPixelAnalysis? {
        guard let source else { return nil }
        do {
            var window = try await source.shareableContent(refresh: false).windows
                .first { $0.windowID == windowID }
            if window == nil {
                window = try await source.shareableContent(refresh: true).windows
                    .first { $0.windowID == windowID }
            }
            guard let window, !Task.isCancelled else { return nil }
            let capture = try await ScreenshotCapture.captureWindowImage(window)
            guard !Task.isCancelled else { return nil }
            return RegionSnapPixelAnalysis(image: capture.image, scale: capture.scaleFactor)
        } catch {
            NSLog("Region snap could not read window %u: %@", windowID, error.localizedDescription)
            return nil
        }
    }
}
