import AppKit
import AVFoundation
import CoreGraphics
import ImageIO
import QuartzCore

struct MouseClickEvent: Sendable {
    let timeOffset: TimeInterval
    let globalLocation: CGPoint
    let button: StudioMouseButton
    // Clicks are rendered after Stop, when the window may have moved or closed.
    var windowFrame: CGRect? = nil
}

enum RecordingWindowGeometry {
    @MainActor
    static func frame(at point: CGPoint, windowID: CGWindowID) -> CGRect? {
        guard NSWindow.windowNumber(at: point, belowWindowWithWindowNumber: 0) == Int(windowID),
              let info = CGWindowListCopyWindowInfo(.optionIncludingWindow, windowID) as? [[String: Any]],
              let bounds = info.first?[kCGWindowBounds as String] as? NSDictionary,
              let frame = CGRect(dictionaryRepresentation: bounds as CFDictionary) else { return nil }
        return CaptureCoordinateMath.appKitFrame(for: frame, primaryDisplayHeight: CGDisplayBounds(CGMainDisplayID()).height)
    }

    static func point(_ globalPoint: CGPoint, in frame: CGRect, outputSize: CGSize) -> CGPoint? {
        guard !frame.isEmpty, frame.contains(globalPoint) else { return nil }
        // ScreenCaptureKit fits a resized window against the top-left of the original stream.
        let scale = min(outputSize.width / frame.width, outputSize.height / frame.height)
        return CGPoint(x: (globalPoint.x - frame.minX) * scale, y: (frame.maxY - globalPoint.y) * scale)
    }
}

private struct MappedMouseClickEvent: Sendable {
    let timeOffset: TimeInterval
    let point: CGPoint
}

@MainActor
final class MouseClickMonitor {
    private var globalMonitor: Any?
    private var localMonitor: Any?
    private var startTimestamp: TimeInterval = 0
    private var timelineTimeProvider: (() -> TimeInterval?)?
    private var events: [MouseClickEvent] = []
    private let windowID: CGWindowID?

    init(windowID: CGWindowID?) {
        self.windowID = windowID
    }

    /// - Parameter timelineTimeProvider: When set, each click is stamped with the time it returns
    ///   instead of the time since `start()`. Returning nil drops the click.
    func start(timelineTimeProvider: (() -> TimeInterval?)? = nil) {
        stop()
        startTimestamp = ProcessInfo.processInfo.systemUptime
        self.timelineTimeProvider = timelineTimeProvider
        events = []

        globalMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown]) { [weak self] event in
            self?.record(event)
        }
        localMonitor = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown]) { [weak self] event in
            self?.record(event)
            return event
        }
    }

    @discardableResult
    func stop() -> [MouseClickEvent] {
        if let globalMonitor {
            NSEvent.removeMonitor(globalMonitor)
            self.globalMonitor = nil
        }
        if let localMonitor {
            NSEvent.removeMonitor(localMonitor)
            self.localMonitor = nil
        }

        let captured = events
        events = []
        timelineTimeProvider = nil
        return captured
    }

    private func record(_ event: NSEvent) {
        // In a Studio recording a press on one of Tiny Clips' own panels (Stop, Pause, the camera
        // bubble) is not a click of the recording. Those windows are not in the picture, so the
        // press would get a ring, and a suggested zoom, on a spot where nothing was pressed. A
        // press on one of the app's own windows comes with its window; any other comes without.
        if timelineTimeProvider != nil, event.window != nil, !CaptureSettings.shared.includeTinyClipsInCapture {
            return
        }
        // The recording controls are never a click in the picture when they are left out of it,
        // so Mark moment, Pause and Stop add no ring to an ordinary recording either.
        if let panel = event.window as? StopRecordingPanel, panel.isOutsideCapture {
            return
        }

        let offset: TimeInterval
        if let timelineTimeProvider {
            guard let timelineTime = timelineTimeProvider() else { return }
            offset = max(0, timelineTime)
        } else {
            offset = max(0, event.timestamp - startTimestamp)
        }
        let location = NSEvent.mouseLocation
        var click = MouseClickEvent(timeOffset: offset, globalLocation: location, button: mouseButton(for: event))
        if let windowID {
            guard let frame = RecordingWindowGeometry.frame(at: location, windowID: windowID) else { return }
            click.windowFrame = frame
        }
        events.append(click)
    }

    private func mouseButton(for event: NSEvent) -> StudioMouseButton {
        switch event.type {
        case .leftMouseDown:
            return .left
        case .rightMouseDown:
            return .right
        case .otherMouseDown:
            switch event.buttonNumber {
            case 2:
                return .middle
            default:
                return .other
            }
        default:
            return .other
        }
    }
}

enum MouseClickOverlayProcessor {
    static func overlayOnVideo(
        sourceURL: URL,
        region: CaptureRegion,
        events: [MouseClickEvent],
        outputURL: URL,
        style: MouseClickOverlayStyle,
        codec: VideoCodec = .h264,
        onProgress: ((Double) -> Void)? = nil
    ) async throws -> URL {
        let mappedEvents = mapMouseClickEvents(events, for: region)
        guard !mappedEvents.isEmpty else {
            return sourceURL
        }

        let asset = AVURLAsset(url: sourceURL)
        onProgress?(0.1)
        guard let videoTrack = try await asset.loadTracks(withMediaType: .video).first else {
            return sourceURL
        }
        let assetDuration = try await asset.load(.duration)
        let preferredTransform = try await videoTrack.load(.preferredTransform)
        onProgress?(0.25)

        let composition = AVMutableComposition()
        guard let compositionVideoTrack = composition.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid) else {
            return sourceURL
        }

        try compositionVideoTrack.insertTimeRange(CMTimeRange(start: .zero, duration: assetDuration), of: videoTrack, at: .zero)
        compositionVideoTrack.preferredTransform = preferredTransform

        for audioTrack in try await asset.loadTracks(withMediaType: .audio) {
            if let compositionAudioTrack = composition.addMutableTrack(withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid) {
                try compositionAudioTrack.insertTimeRange(CMTimeRange(start: .zero, duration: assetDuration), of: audioTrack, at: .zero)
            }
        }

        let naturalSize = try await videoTrack.load(.naturalSize)
        let transformedSize = naturalSize.applying(preferredTransform)
        let renderSize = CGSize(width: abs(transformedSize.width), height: abs(transformedSize.height))

        let videoComposition = AVMutableVideoComposition()
        videoComposition.renderSize = renderSize
        let nominalFrameRate = try await videoTrack.load(.nominalFrameRate)
        let sourceTimescale = max(30, Int32(nominalFrameRate.rounded(.up)))
        videoComposition.frameDuration = CMTime(value: 1, timescale: sourceTimescale)

        let instruction = AVMutableVideoCompositionInstruction()
        instruction.timeRange = CMTimeRange(start: .zero, duration: assetDuration)

        let layerInstruction = AVMutableVideoCompositionLayerInstruction(assetTrack: compositionVideoTrack)
        layerInstruction.setTransform(preferredTransform, at: .zero)
        instruction.layerInstructions = [layerInstruction]
        videoComposition.instructions = [instruction]

        let parentLayer = CALayer()
        parentLayer.frame = CGRect(origin: .zero, size: renderSize)
        parentLayer.isGeometryFlipped = true

        let videoLayer = CALayer()
        videoLayer.frame = CGRect(origin: .zero, size: renderSize)
        parentLayer.addSublayer(videoLayer)

        let clickColor = style.color.cgColor
        onProgress?(0.55)

        for event in mappedEvents where event.timeOffset <= assetDuration.seconds {
            let ringLayer = CAShapeLayer()
            let diameter = style.size
            ringLayer.path = CGPath(ellipseIn: CGRect(x: 0, y: 0, width: diameter, height: diameter), transform: nil)
            ringLayer.bounds = CGRect(x: 0, y: 0, width: diameter, height: diameter)
            ringLayer.position = event.point
            ringLayer.fillColor = NSColor.clear.cgColor
            ringLayer.strokeColor = clickColor
            ringLayer.lineWidth = style.strokeWidth
            ringLayer.opacity = 0

            let pulse = CAAnimationGroup()
            pulse.beginTime = AVCoreAnimationBeginTimeAtZero + event.timeOffset
            pulse.duration = style.duration
            pulse.isRemovedOnCompletion = false
            pulse.fillMode = .both
            pulse.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)

            let opacity = CAKeyframeAnimation(keyPath: "opacity")
            opacity.values = [0, style.opacity, 0]
            opacity.keyTimes = [0, 0.2, 1]

            let scale = CAKeyframeAnimation(keyPath: "transform.scale")
            scale.values = [0.65, 1.05, 1.35]
            scale.keyTimes = [0, 0.35, 1]

            pulse.animations = [opacity, scale]
            ringLayer.add(pulse, forKey: "mouse-click-pulse")

            parentLayer.addSublayer(ringLayer)
        }

        videoComposition.animationTool = AVVideoCompositionCoreAnimationTool(postProcessingAsVideoLayer: videoLayer, in: parentLayer)

        try? FileManager.default.removeItem(at: outputURL)

        guard let exportSession = AVAssetExportSession(
            asset: composition,
            presetName: RecordingVideoCodecResolver.exportPreset(for: codec)
        ) else {
            return sourceURL
        }

        exportSession.outputURL = outputURL
        exportSession.outputFileType = .mp4
        exportSession.videoComposition = videoComposition
        exportSession.audioMix = RecordingAudioMixdown.audioMix(for: composition)
        exportSession.shouldOptimizeForNetworkUse = true

        onProgress?(0.8)
        try await exportSession.export(to: outputURL, as: .mp4)

        if FileManager.default.fileExists(atPath: outputURL.path) {
            try? FileManager.default.removeItem(at: sourceURL)
        }
        onProgress?(1.0)
        return outputURL
    }

    static func loadGifCaptureData(from url: URL) throws -> GifCaptureData {
        try GifCaptureData(contentsOf: url)
    }

    static func overlayOnGif(
        gifData: GifCaptureData,
        region: CaptureRegion,
        events: [MouseClickEvent],
        style: MouseClickOverlayStyle
    ) throws -> GifCaptureData {
        let mappedEvents = mapMouseClickEvents(events, for: region)
        guard !mappedEvents.isEmpty else {
            return gifData
        }

        var processedFrames: [CGImage] = []
        processedFrames.reserveCapacity(gifData.frames.count)

        let captureSize = CGSize(width: region.pixelWidth, height: region.pixelHeight)
        for (index, frame) in gifData.frames.enumerated() {
            let frameTime = gifData.timing.startTime(of: index)
            processedFrames.append(try drawMouseClickPulseOverlay(on: frame, at: frameTime, captureSize: captureSize,
                                                                 events: mappedEvents, style: style))
        }

        return try gifData.replacingFrames(processedFrames)
    }

    private static func drawMouseClickPulseOverlay(
        on image: CGImage,
        at frameTime: TimeInterval,
        captureSize: CGSize,
        events: [MappedMouseClickEvent],
        style: MouseClickOverlayStyle
    ) throws -> CGImage {
        guard let context = CGContext(
            data: nil,
            width: image.width,
            height: image.height,
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
        ) else {
            throw CaptureError.saveFailed
        }

        context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        context.setBlendMode(.normal)
        // Without the trimmer the GIF is already downscaled, but clicks are in capture pixels.
        context.scaleBy(x: CGFloat(image.width) / captureSize.width, y: CGFloat(image.height) / captureSize.height)

        for event in events {
            let elapsed = frameTime - event.timeOffset
            guard elapsed >= 0, elapsed <= style.duration else { continue }

            let progress = elapsed / style.duration
            let alpha = max(0, (1 - progress) * style.opacity)
            let radius = (style.size / 2.0) + (style.size * 0.58 * progress)

            context.setStrokeColor(style.color.withAlphaComponent(alpha).cgColor)
            context.setLineWidth(style.strokeWidth)

            let centerY = captureSize.height - event.point.y
            let circleRect = CGRect(
                x: event.point.x - radius,
                y: centerY - radius,
                width: radius * 2,
                height: radius * 2
            )
            context.strokeEllipse(in: circleRect)
        }

        guard let result = context.makeImage() else { throw CaptureError.saveFailed }
        return result
    }

    private static func mapMouseClickEvents(_ events: [MouseClickEvent], for region: CaptureRegion) -> [MappedMouseClickEvent] {
        events.compactMap { event in
            let point: CGPoint?
            if let frame = event.windowFrame {
                point = RecordingWindowGeometry.point(event.globalLocation, in: frame,
                                                      outputSize: CGSize(width: region.pixelWidth, height: region.pixelHeight))
            } else {
                point = capturePoint(for: event.globalLocation, in: region)
            }
            guard let point else { return nil }
            return MappedMouseClickEvent(timeOffset: event.timeOffset, point: point)
        }
    }

    private static func capturePoint(for globalPoint: CGPoint, in region: CaptureRegion) -> CGPoint? {
        guard let screen = screen(for: region.displayID) else {
            return nil
        }

        return CaptureCoordinateMath.capturePoint(
            for: globalPoint,
            screenFrame: screen.frame,
            sourceRect: region.sourceRect,
            scaleFactor: region.scaleFactor
        )
    }

    private static func screen(for displayID: CGDirectDisplayID) -> NSScreen? {
        NSScreen.screens.first { screen in
            guard let candidateID = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID else {
                return false
            }
            return candidateID == displayID
        }
    }
}
