import AppKit
import AVFoundation
import Carbon.HIToolbox
import CoreMedia

// MARK: - Studio Recording Coordinator

enum StudioRecordingCompletionError: LocalizedError {
    case audioTrackMismatch
    case pointerEvents(Error)

    var errorDescription: String? {
        switch self {
        case .audioTrackMismatch:
            return "The sound tracks could not be matched to the microphone and system audio inputs."
        case .pointerEvents(let error):
            return "The pointer could not be saved, so this recording has no pointer: \(error.localizedDescription)"
        }
    }
}

/// Owns the project folder and pointer samples for one Studio recording. `CaptureManager` points the
/// recorders at `screenURL` and `cameraURL`, then calls `completeRecording` once both are finalized.
@MainActor
final class StudioRecordingCoordinator {
    let paths: StudioProjectPaths

    private static let cursorSampleInterval: TimeInterval = 1.0 / 60.0

    private let store: StudioProjectStore
    private var captureRegion: CaptureRegion
    private let captureKind: StudioCaptureKind
    private let windowID: CGWindowID?
    private let initialCameraCorner: StudioAnchor
    private let clickVisualsEnabled: Bool
    private let configuredFrameRate: Double
    /// Whether the screen is recorded without the pointer, so Studio draws it from the samples
    /// and their pointer images (section 6.11 of the project format).
    let drawsPointer: Bool
    private let cursorShapes = StudioCursorShapeRecorder()
    private(set) var cursorTimer: Timer?
    private var cursorSamples: [StudioCaptureCursorSampleInput] = []
    private var shortcutTap: CFMachPort?
    private var shortcutSource: CFRunLoopSource?
    private var shortcutSamples: [StudioShortcutSample] = []
    private var shortcutTime: (() -> Double?)?
    var hasShortcutSamples: Bool { !shortcutSamples.isEmpty }
    private var completedProjectID: String?
    private var keepsUnfinishedFolder = false

    /// - Parameters:
    ///   - frameRate: The frame rate the screen recording is made at.
    ///   - drawsPointer: Whether the screen is recorded without the pointer. The coordinator then
    ///     records the pointer's images too.
    init(
        store: StudioProjectStore = .shared,
        captureRegion: CaptureRegion,
        captureKind: StudioCaptureKind,
        windowID: CGWindowID? = nil,
        initialCameraCorner: StudioAnchor,
        clickVisualsEnabled: Bool,
        frameRate: Int,
        drawsPointer: Bool = false
    ) throws {
        self.store = store
        self.captureRegion = captureRegion
        self.captureKind = captureKind
        self.windowID = windowID
        self.initialCameraCorner = initialCameraCorner
        self.clickVisualsEnabled = clickVisualsEnabled
        self.configuredFrameRate = Double(frameRate)
        self.drawsPointer = drawsPointer
        self.paths = try store.beginRecording()
        StudioMaintenance.recordingDidBegin(projectID: paths.id)
    }

    var screenURL: URL {
        paths.screenURL
    }

    var cameraURL: URL? {
        paths.cameraURL
    }

    /// Replaces the provisional region with the geometry the stream was actually configured from.
    func updateCaptureRegion(_ region: CaptureRegion) {
        captureRegion = region
    }

    /// - Parameters:
    ///   - timeProvider: The recording timeline time, or nil before the first frame is written.
    ///   - isPaused: Whether the recording is paused. Samples are skipped while it is.
    func startCursorSampling(
        timeProvider: @escaping () -> CMTime?,
        isPaused: @escaping () -> Bool
    ) {
        stopCursorSampling()
        cursorSamples = []
        cursorShapes.reset()

        let timer = Timer(timeInterval: Self.cursorSampleInterval, repeats: true) { [weak self] timer in
            MainActor.assumeIsolated {
                guard let self else {
                    timer.invalidate()
                    return
                }
                self.sampleCursor(timeProvider: timeProvider, isPaused: isPaused)
            }
        }
        // Common modes keep sampling while Tiny Clips itself is tracking a drag or a menu.
        RunLoop.main.add(timer, forMode: .common)
        cursorTimer = timer
    }

    func stopCursorSampling() {
        cursorTimer?.invalidate()
        cursorTimer = nil
    }

    // The listen-only tap runs on the main run loop and is invalidated before its owner is released.
    func startShortcutCapture(time: @escaping () -> Double?) -> Bool {
        guard CGPreflightListenEventAccess(), let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap, place: .tailAppendEventTap, options: .listenOnly,
            eventsOfInterest: CGEventMask(1) << CGEventType.keyDown.rawValue,
            callback: { _, type, event, context in
                guard let context else { return Unmanaged.passUnretained(event) }
                MainActor.assumeIsolated {
                    let coordinator = Unmanaged<StudioRecordingCoordinator>.fromOpaque(context).takeUnretainedValue()
                    if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
                        coordinator.stopShortcutCapture()
                        SaveService.shared.showNotice(L10n.text("ShortcutCaptureStopped"))
                    } else if type == .keyDown {
                        coordinator.collectShortcut(event)
                    }
                }
                return Unmanaged.passUnretained(event)
            },
            userInfo: Unmanaged.passUnretained(self).toOpaque()
        ) else { return false }
        guard let source = CFMachPortCreateRunLoopSource(nil, tap, 0) else {
            CFMachPortInvalidate(tap)
            return false
        }
        shortcutTime = time
        shortcutTap = tap
        shortcutSource = source
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        return true
    }

    func stopShortcutCapture() {
        if let source = shortcutSource {
            CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes)
        }
        if let tap = shortcutTap { CFMachPortInvalidate(tap) }
        shortcutSource = nil
        shortcutTap = nil
        shortcutTime = nil
    }

    private func collectShortcut(_ event: CGEvent) {
        guard !IsSecureEventInputEnabled(), event.getIntegerValueField(.keyboardEventAutorepeat) == 0,
              let label = Self.shortcutLabel(
                keyCode: Int(event.getIntegerValueField(.keyboardEventKeycode)), flags: event.flags
              ), let time = shortcutTime?(), time.isFinite, time >= 0 else { return }
        shortcutSamples.append(StudioShortcutSample(time: time, label: label))
    }

    static func shortcutLabel(keyCode: Int, flags: CGEventFlags) -> String? {
        let key: String
        switch keyCode {
        case kVK_Escape: key = "Esc"
        case kVK_Return, kVK_ANSI_KeypadEnter: key = "Return"
        case kVK_Tab: key = "Tab"
        case kVK_LeftArrow: key = "Left"
        case kVK_RightArrow: key = "Right"
        case kVK_UpArrow: key = "Up"
        case kVK_DownArrow: key = "Down"
        case kVK_F1, kVK_F2, kVK_F3, kVK_F4, kVK_F5, kVK_F6, kVK_F7, kVK_F8, kVK_F9, kVK_F10, kVK_F11, kVK_F12:
            guard let name = HotKeyBinding.keyCodeToDisplayString(keyCode) else { return nil }
            key = name
        case kVK_F13: key = "F13"
        case kVK_F14: key = "F14"
        case kVK_F15: key = "F15"
        case kVK_F16: key = "F16"
        case kVK_F17: key = "F17"
        case kVK_F18: key = "F18"
        case kVK_F19: key = "F19"
        case kVK_F20: key = "F20"
        default:
            // Shift and Option can produce ordinary text, even in combination.
            guard flags.contains(.maskCommand) || flags.contains(.maskControl),
                  let name = HotKeyBinding.keyCodeToDisplayString(keyCode),
                  name.count == 1 || name == "Space" else { return nil }
            key = name
        }
        var parts: [String] = []
        if flags.contains(.maskControl) { parts.append("Control") }
        if flags.contains(.maskAlternate) { parts.append("Option") }
        if flags.contains(.maskShift) { parts.append("Shift") }
        if flags.contains(.maskCommand) { parts.append("Command") }
        return (parts + [key]).joined(separator: "+")
    }

    func completeRecording(
        screenURL: URL,
        cameraURL: URL?,
        screenFirstSampleTime: CMTime?,
        cameraFirstSampleTime: CMTime?,
        recordedAudioTracks: [StudioAudioTrackKind],
        mouseClicks: [MouseClickEvent],
        cameraCornerChanges: [BrandingOverlayProcessor.WebcamPositionEvent],
        clickOverlayStyle: MouseClickOverlayStyle,
        branding: Bool,
        appVersion: String,
        style: StudioStyle?,
        recordingMoments: [Double] = [],
        requiresCompleteLayers: Bool = false
    ) async throws -> StudioProject {
        stopCursorSampling()
        stopShortcutCapture()
        let shortcuts = shortcutSamples
        shortcutSamples.removeAll()

        var screenInfo = try await Self.mediaInfo(for: screenURL, requiresAudioInfo: requiresCompleteLayers)
        screenInfo.frameRate = StudioCaptureEvents.projectFrameRate(
            configured: configuredFrameRate,
            measured: screenInfo.frameRate
        )
        var cameraInfo: StudioCaptureMediaInfo?
        if requiresCompleteLayers, let cameraURL {
            cameraInfo = try await Self.mediaInfo(for: cameraURL)
        } else if let cameraURL, FileManager.default.fileExists(atPath: cameraURL.path) {
            cameraInfo = try? await Self.mediaInfo(for: cameraURL)
        }

        let cameraStartOffset = Self.startOffset(
            screenFirstSampleTime: screenFirstSampleTime,
            cameraFirstSampleTime: cameraFirstSampleTime
        )
        let clickSamples = studioClickSamples(from: mouseClicks)
        let captureRect = CGRect(origin: .zero, size: captureRegion.sourceRect.size)
        let clicks = StudioCaptureEvents.normalizedClicks(clickSamples, captureRect: captureRect)
        let cursor = StudioCaptureEvents.normalizedCursorSamples(cursorSamples, captureRect: captureRect)
        // Section 4: a recording made without the pointer says so, even if no image was seen.
        let pointerShapes = drawsPointer ? cursorShapes.shapes : []
        if drawsPointer, pointerShapes.isEmpty {
            NSLog("TinyClips Studio recorded no pointer images for project \(paths.id); the recording has no pointer")
        }
        let cameraCorners = StudioCaptureEvents.cameraCornerEvents(
            initialCorner: initialCameraCorner,
            changes: studioCameraCornerEvents(from: cameraCornerChanges)
        )
        let events = StudioCaptureEvents.makeEvents(
            captureWidth: screenInfo.width,
            captureHeight: screenInfo.height,
            captureScale: Double(captureRegion.scaleFactor),
            captureKind: captureKind,
            clicks: clicks,
            cursor: cursor,
            cursorShapes: pointerShapes,
            cursorInVideo: drawsPointer ? false : nil,
            cameraCorners: cameraCorners
        )
        let audioTracks = StudioCaptureEvents.screenAudioTracks(
            recorded: recordedAudioTracks,
            trackCountInFile: screenInfo.audioTrackCount
        )
        if requiresCompleteLayers, screenInfo.audioTrackCount > 0, audioTracks == nil {
            throw StudioRecordingCompletionError.audioTrackMismatch
        }
        var request = StudioCaptureEvents.makeProjectCreationRequest(
            name: Self.recordingName(),
            screen: screenInfo,
            screenAudioTracks: audioTracks,
            camera: cameraInfo,
            cameraStartOffset: cameraStartOffset,
            bubbleAnchor: initialCameraCorner,
            clickOverlay: Self.clickOverlay(from: clickOverlayStyle, enabled: clickVisualsEnabled),
            branding: branding,
            appVersion: appVersion,
            style: style,
            cameraCorners: cameraCorners
        )
        request.annotations = StudioShortcutSample.annotations(shortcuts, duration: screenInfo.duration)
        request.moments = recordingMoments

        // An events file listed in the timeline registry is required on reopen. A recording made
        // without the pointer keeps its only copy of the pointer there, so it needs one too.
        do {
            do {
                try store.saveEvents(events, id: paths.id)
            } catch where drawsPointer {
                // The samples are still in memory; one retry covers a passing write failure.
                try store.saveEvents(events, id: paths.id)
            }
        } catch where drawsPointer && !requiresCompleteLayers {
            NSLog("TinyClips Studio could not save the pointer for project \(paths.id): \(error.localizedDescription)")
            throw StudioRecordingCompletionError.pointerEvents(error)
        } catch where !requiresCompleteLayers {
            // Standalone recordings with the pointer in their video can still open without events.
            NSLog("TinyClips Studio could not save events for project \(paths.id): \(error.localizedDescription)")
        }
        let project = try store.completeRecording(id: paths.id, request: request)
        completedProjectID = paths.id
        if cameraInfo == nil, let cameraURL {
            // Only discard an unreferenced track once the project no longer needs recovery.
            try? FileManager.default.removeItem(at: cameraURL)
        }
        cursorSamples = []
        cursorShapes.reset()
        // A finished project is a draft, which cleanup never removes by itself.
        StudioMaintenance.recordingDidEnd(projectID: paths.id)

        return project
    }

    /// Deletes the project folder unless the recording was completed or retained for recovery.
    /// Safe to call more than once.
    func deleteUnfinishedProject() {
        stopCursorSampling()
        stopShortcutCapture()
        shortcutSamples.removeAll()
        StudioMaintenance.recordingDidEnd(projectID: paths.id)
        guard completedProjectID == nil, !keepsUnfinishedFolder else { return }
        try? store.delete(id: paths.id)
    }

    /// Wait for both tracks before allowing cleanup to remove the project directory.
    func finishFailedRecording(keepingScreen: Bool, webcam: RecoveredWebcam?) {
        if keepingScreen || webcam?.isInSaveFolder == false {
            keepsUnfinishedFolder = true
        }
        deleteUnfinishedProject()
    }

    /// The webcam corner settings are compared case-insensitively everywhere else in the app.
    static func studioAnchor(from corner: String) -> StudioAnchor {
        switch corner.lowercased() {
        case "topleft":
            return .topLeft
        case "topright":
            return .topRight
        case "bottomleft":
            return .bottomLeft
        default:
            return .bottomRight
        }
    }

    // MARK: - Private

    private func sampleCursor(timeProvider: () -> CMTime?, isPaused: () -> Bool) {
        guard !isPaused(),
              let time = timeProvider()?.seconds,
              time.isFinite else { return }
        let location = NSEvent.mouseLocation
        let frame = windowID.flatMap { RecordingWindowGeometry.frame(at: location, windowID: $0) }
        guard let point = sourcePoint(forGlobalPoint: location, windowFrame: frame) else {
            if windowID != nil, cursorSamples.last?.hidden != true {
                cursorSamples.append(.init(t: max(0, time), point: cursorSamples.last?.point ?? .zero, hidden: true))
            }
            return
        }
        let moved = cursorSamples.last?.point != point
        let shape = drawsPointer ? cursorShapes.currentShapeID(pointerMoved: moved) : nil
        // A resting cursor adds nothing: samples are steps, so the last one still applies.
        if let last = cursorSamples.last, !moved, last.shape == shape, last.hidden != true {
            return
        }
        cursorSamples.append(StudioCaptureCursorSampleInput(t: max(0, time), point: point, shape: shape))
    }

    private func studioClickSamples(from events: [MouseClickEvent]) -> [StudioCaptureClickSample] {
        events.compactMap { event in
            guard let point = sourcePoint(forGlobalPoint: event.globalLocation, windowFrame: event.windowFrame) else {
                return nil
            }
            return StudioCaptureClickSample(t: event.timeOffset, point: point, button: event.button)
        }
    }

    private func studioCameraCornerEvents(from events: [BrandingOverlayProcessor.WebcamPositionEvent]) -> [StudioCameraCornerEvent] {
        events.compactMap { event in
            let seconds = event.time.seconds
            guard seconds.isFinite else { return nil }
            return StudioCameraCornerEvent(t: max(0, seconds), corner: Self.studioAnchor(from: event.corner))
        }
    }

    /// Converts a global AppKit point (bottom-left origin) to points inside the captured rectangle
    /// (top-left origin). The result may lie outside the rectangle.
    private func sourcePoint(forGlobalPoint globalPoint: CGPoint, windowFrame: CGRect?) -> CGPoint? {
        if windowID != nil {
            guard let windowFrame else { return nil }
            return RecordingWindowGeometry.point(globalPoint, in: windowFrame, outputSize: captureRegion.sourceRect.size)
        }
        guard let screen = NSScreen.screens.first(where: { screen in
            guard let displayID = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID else {
                return false
            }
            return displayID == captureRegion.displayID
        }) else {
            return nil
        }

        return StudioCaptureEvents.sourcePoint(
            forGlobalPoint: globalPoint,
            screenFrame: screen.frame,
            captureRect: captureRegion.sourceRect
        )
    }

    private static func mediaInfo(for url: URL, requiresAudioInfo: Bool = false) async throws -> StudioCaptureMediaInfo {
        let asset = AVURLAsset(url: url)
        guard let videoTrack = try await asset.loadTracks(withMediaType: .video).first else {
            throw CaptureError.noFrames
        }

        let naturalSize = try await videoTrack.load(.naturalSize)
        let preferredTransform = try await videoTrack.load(.preferredTransform)
        let transformedSize = naturalSize.applying(preferredTransform)
        let duration = try await asset.load(.duration)
        let nominalFrameRate = try await videoTrack.load(.nominalFrameRate)
        let audioTrackCount: Int
        if requiresAudioInfo {
            audioTrackCount = try await asset.loadTracks(withMediaType: .audio).count
        } else {
            // Older standalone captures can play their original sound even without routing labels.
            audioTrackCount = (try? await asset.loadTracks(withMediaType: .audio))?.count ?? 0
        }

        return StudioCaptureMediaInfo(
            width: max(1, Int(abs(transformedSize.width).rounded())),
            height: max(1, Int(abs(transformedSize.height).rounded())),
            duration: max(0, duration.seconds.isFinite ? duration.seconds : 0),
            frameRate: nominalFrameRate > 0 ? Double(nominalFrameRate) : 30,
            audioTrackCount: audioTrackCount
        )
    }

    private static func startOffset(
        screenFirstSampleTime: CMTime?,
        cameraFirstSampleTime: CMTime?
    ) -> Double {
        guard let screenFirstSampleTime,
              let cameraFirstSampleTime,
              screenFirstSampleTime.isNumeric,
              cameraFirstSampleTime.isNumeric
        else {
            return 0
        }

        let offset = CMTimeSubtract(cameraFirstSampleTime, screenFirstSampleTime).seconds
        return offset.isFinite ? offset : 0
    }

    private static func recordingName(date: Date = Date()) -> String {
        let filename = SaveService.shared.generatedFileName(
            for: .video,
            fileExtension: CaptureType.video.fileExtension,
            date: date
        )
        return (filename as NSString).deletingPathExtension
    }

    private static func clickOverlay(from style: MouseClickOverlayStyle, enabled: Bool) -> StudioClickOverlay {
        StudioClickOverlay(
            enabled: enabled,
            color: style.colorHex,
            size: Double(style.size),
            strokeWidth: Double(style.strokeWidth),
            opacity: Double(style.opacity),
            duration: style.duration
        )
    }
}
// MARK: - Pointer Images

/// Records each pointer image the system shows during a Studio recording, once, and names it
/// with a short id (section 4 of the project format).
///
/// It runs on every pointer sample, sixty times a second on the main run loop, so it stays cheap:
/// a resting pointer is looked at only every few samples, a shape is recognized by hashing the
/// pixels of its smallest image, and only a new shape is encoded as PNG.
@MainActor
final class StudioCursorShapeRecorder {
    /// A recording that sees more images than this, such as a long busy animation, keeps the
    /// last known one for the rest.
    static let maximumShapes = 64
    /// How often, in samples, a pointer that has not moved is looked at for a new image.
    static let restingProbeInterval = 4

    /// The factor the system draws the pointer larger by, from the stored Accessibility "Pointer
    /// size" setting: 1 is the standard size and 4 the largest. A missing or odd value is 1.
    nonisolated static func pointerScale(fromSetting setting: Any?) -> Double {
        guard let value = (setting as? NSNumber)?.doubleValue ?? (setting as? Double), value.isFinite else { return 1 }
        return min(max(value, 1), 4)
    }

    /// The setting as it is now. The window server draws the pointer at that size while
    /// `NSCursor.image` stays at the standard one, so the size Studio stores has to include it for
    /// 100% to be as large as the pointer looked. A sandboxed build that cannot read the setting
    /// stores the standard size.
    nonisolated static func systemPointerScale() -> Double {
        let setting = CFPreferencesCopyAppValue("mouseDriverCursorSize" as CFString, "com.apple.universalaccess" as CFString)
        return pointerScale(fromSetting: setting)
    }

    private struct Key: Hashable {
        var pixels: Int
        var pixelWidth: Int
        var pixelHeight: Int
        var width: Double
        var height: Double
        var hotX: Double
        var hotY: Double
    }

    private(set) var shapes: [StudioCursorShape] = []
    private var idsByKey: [Key: String] = [:]
    private var lastID: String?
    private var restingSamples = 0
    private var systemScale = StudioCursorShapeRecorder.systemPointerScale()

    func reset() {
        shapes = []
        idsByKey = [:]
        lastID = nil
        restingSamples = 0
        systemScale = Self.systemPointerScale()
    }

    /// The id of the pointer image showing now. When the system does not say, the last one
    /// carries on, and before any the standard arrow is assumed.
    func currentShapeID(pointerMoved: Bool) -> String? {
        if !pointerMoved, lastID != nil {
            restingSamples += 1
            if restingSamples < Self.restingProbeInterval { return lastID }
        }
        restingSamples = 0
        guard let cursor = NSCursor.currentSystem ?? (lastID == nil ? NSCursor.arrow : nil) else {
            return lastID
        }
        if let id = shapeID(for: cursor) {
            lastID = id
        }
        return lastID
    }

    private func shapeID(for cursor: NSCursor) -> String? {
        let image = cursor.image
        let size = image.size
        guard size.width > 0, size.height > 0 else { return nil }
        let bitmaps = image.representations.compactMap { $0 as? NSBitmapImageRep }
        guard let small = bitmaps.min(by: { $0.pixelsWide < $1.pixelsWide })?.cgImage
                ?? image.cgImage(forProposedRect: nil, context: nil, hints: nil),
              let data = small.dataProvider?.data
        else { return nil }

        var hasher = Hasher()
        hasher.combine(bytes: UnsafeRawBufferPointer(start: CFDataGetBytePtr(data), count: CFDataGetLength(data)))
        let hotSpot = cursor.hotSpot
        let scale = systemScale
        let key = Key(
            pixels: hasher.finalize(),
            pixelWidth: small.width,
            pixelHeight: small.height,
            width: Double(size.width) * scale,
            height: Double(size.height) * scale,
            hotX: Double(hotSpot.x) * scale,
            hotY: Double(hotSpot.y) * scale
        )
        if let id = idsByKey[key] { return id }
        guard shapes.count < Self.maximumShapes, let png = Self.png(of: image, scale: scale, bitmaps: bitmaps, fallback: small) else {
            return nil
        }

        let id = String(shapes.count + 1)
        // NSCursor's hot spot is in points from the image's top left, as section 4 wants. Width,
        // height and hot spot are as large as the system drew them, with the Pointer size setting.
        shapes.append(StudioCursorShape(
            id: id,
            image: png.base64EncodedString(),
            width: key.width,
            height: key.height,
            hotX: key.hotX,
            hotY: key.hotY
        ))
        idsByKey[key] = id
        return id
    }

    /// The image as PNG, at a size that still looks sharp on a Retina recording drawn larger:
    /// the smallest bitmap at least four pixels a point wide as drawn, or else the largest there is.
    private static func png(of image: NSImage, scale: Double, bitmaps: [NSBitmapImageRep], fallback: CGImage) -> Data? {
        let wanted = Int((Double(image.size.width) * scale * 4).rounded(.up))
        let sorted = bitmaps.sorted { $0.pixelsWide < $1.pixelsWide }
        let chosen = sorted.first(where: { $0.pixelsWide >= wanted }) ?? sorted.last
        let cgImage = chosen?.cgImage ?? fallback
        return NSBitmapImageRep(cgImage: cgImage).representation(using: .png, properties: [:])
    }
}
