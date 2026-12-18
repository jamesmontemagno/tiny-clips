import ScreenCaptureKit
import CoreMedia
import CoreImage
import ImageIO

class GifWriter: NSObject, @unchecked Sendable {
    private let writerID = UUID().uuidString
    private var stream: SCStream?
    private var frames: [CGImage] = []
    private var frameStarts: [TimeInterval] = []
    private var maxWidth: CGFloat = 640
    private var didReportStreamFailure = false
    private let processingQueue = DispatchQueue(label: "com.tinyclips.gif-processing")
    private let ciContext = CIContext()
    var onStreamFailure: ((Error) -> Void)?
    /// Called once on the main queue when the take reaches its preset or its capacity. Treat it
    /// like the person pressing Stop.
    var onLimitReached: ((GifLimitReason) -> Void)?
    private(set) var resolvedRegion: CaptureRegion?

    // Take clock and limits. Guarded by `stateLock` so the stop panel can read them while frames
    // are being converted on `processingQueue`.
    private let stateLock = NSLock()
    private var plan: GifTakePlan?
    private var gate: GifFrameGate?
    private var clockStart: TimeInterval?
    private var pausedTotal: TimeInterval = 0
    private var pauseStartedAt: TimeInterval?
    private var boundary: TimeInterval?
    private var limitReason: GifLimitReason?
    private var deadlineTimer: DispatchSourceTimer?

    /// The duration and capacity the current take runs with.
    var activePlan: GifTakePlan? { locked { plan } }

    /// Active recorded time: excludes pauses and freezes where the take ends.
    var elapsed: TimeInterval { locked { activeTimeLocked(now: Self.hostNow()) } }

    /// Why the take ended on its own, or nil when it was stopped.
    var endReason: GifLimitReason? { locked { limitReason } }

    /// Active recorded time for a mouse click, or nil while paused or after the take ended.
    func timelineTime(forHostTime hostTime: TimeInterval = GifWriter.hostNow()) -> TimeInterval? {
        locked {
            guard clockStart != nil, pauseStartedAt == nil, boundary == nil else { return nil }
            return activeTimeLocked(now: hostTime)
        }
    }

    static func hostNow() -> TimeInterval {
        CMClockGetTime(CMClockGetHostTimeClock()).seconds
    }

    /// Measures what the target allows at the current GIF frame rate, before recording.
    static func capacity(pixelWidth: Int, pixelHeight: Int) -> GifCapacity {
        GifCapacity.calculate(
            pixelWidth: pixelWidth,
            pixelHeight: pixelHeight,
            framesPerSecond: GifCapacity.captureFramesPerSecond(for: CaptureSettings.shared.gifFrameRate)
        )
    }

    func start(target: CaptureTarget, duration: GifTakeDuration = .manual) async throws {
        debugLifecycle("start requested")
        let preparedTarget = try await target.prepare()
        let filter = preparedTarget.filter
        let config = preparedTarget.config
        resolvedRegion = preparedTarget.region

        let settings = CaptureSettings.shared
        self.maxWidth = CGFloat(settings.gifMaxWidth)

        // Recheck against the geometry the stream will actually deliver.
        let capacity = Self.capacity(pixelWidth: preparedTarget.pixelWidth, pixelHeight: preparedTarget.pixelHeight)
        guard let plan = capacity.plan(for: duration) else {
            throw GifTakeError.capacity(
                capacity.unavailableReason(for: duration)
                    ?? "This GIF no longer fits. Select a smaller region or lower the GIF frame rate."
            )
        }

        config.minimumFrameInterval = CMTime(value: 1, timescale: CMTimeScale(plan.framesPerSecond))
        config.showsCursor = true
        config.queueDepth = 5

        processingQueue.sync {
            frames = []
            frameStarts = []
            didReportStreamFailure = false
        }
        locked {
            self.plan = plan
            gate = GifFrameGate(plan: plan)
            clockStart = nil
            pausedTotal = 0
            pauseStartedAt = nil
            boundary = nil
            limitReason = nil
        }

        let stream = SCStream(filter: filter, configuration: config, delegate: self)
        try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: processingQueue)
        self.stream = stream
        do {
            try await stream.startCapture()
        } catch {
            self.stream = nil
            throw error
        }
        locked {
            if clockStart == nil { clockStart = Self.hostNow() }
            armDeadlineLocked()
        }
        debugLifecycle("stream started")
    }

    func stop(outputURL: URL) async throws {
        debugLifecycle("stop requested (write to file)")
        freezeBoundary()
        try await stream?.stopCapture()
        stream = nil
        debugLifecycle("stream stopped")

        try GifWriter.writeGIF(capturedData(), to: outputURL)
    }

    func stopAndReturnData() async throws -> GifCaptureData {
        debugLifecycle("stop requested (return data)")
        freezeBoundary()
        try await stream?.stopCapture()
        stream = nil
        debugLifecycle("stream stopped")

        return try capturedData()
    }

    func finishAfterStreamFailure() throws -> GifCaptureData {
        debugLifecycle("finalizing after stream failure")
        freezeBoundary()
        stream = nil

        return try capturedData()
    }

    func pause() {
        locked {
            guard boundary == nil, pauseStartedAt == nil else { return }
            pauseStartedAt = Self.hostNow()
            cancelDeadlineLocked()
        }
    }

    func resume() {
        locked {
            guard let pausedAt = pauseStartedAt else { return }
            pausedTotal += max(0, Self.hostNow() - pausedAt)
            pauseStartedAt = nil
            if boundary == nil { armDeadlineLocked() }
        }
    }

    func cancel() async {
        locked {
            cancelDeadlineLocked()
            boundary = boundary ?? 0
        }
        try? await stream?.stopCapture()
        stream = nil
        processingQueue.sync {
            frames.removeAll()
            frameStarts.removeAll()
            didReportStreamFailure = false
        }
    }

    // MARK: - Take clock

    private func locked<T>(_ body: () -> T) -> T {
        stateLock.lock()
        defer { stateLock.unlock() }
        return body()
    }

    private func activeTimeLocked(now: TimeInterval) -> TimeInterval {
        if let boundary { return boundary }
        guard let clockStart else { return 0 }
        let pausedNow = pauseStartedAt.map { max(0, now - $0) } ?? 0
        return max(0, now - clockStart - pausedTotal - pausedNow)
    }

    /// Ends the take where Stop landed, or at its planned end if Stop came late. Call it as Stop
    /// is pressed so finishing work afterwards doesn't lengthen the GIF.
    func markStopped() {
        freezeBoundary()
    }

    private func freezeBoundary() {
        locked {
            cancelDeadlineLocked()
            guard boundary == nil else { return }
            let active = activeTimeLocked(now: Self.hostNow())
            boundary = min(active, plan?.limitSeconds ?? active)
        }
    }

    private func armDeadlineLocked() {
        cancelDeadlineLocked()
        guard let plan, boundary == nil, pauseStartedAt == nil, clockStart != nil else { return }
        let remaining = max(0, plan.limitSeconds - activeTimeLocked(now: Self.hostNow()))
        let timer = DispatchSource.makeTimerSource(flags: .strict, queue: processingQueue)
        timer.schedule(deadline: .now() + remaining, leeway: .milliseconds(1))
        timer.setEventHandler { [weak self] in self?.deadlineFired() }
        deadlineTimer = timer
        timer.resume()
    }

    private func cancelDeadlineLocked() {
        deadlineTimer?.cancel()
        deadlineTimer = nil
    }

    private func deadlineFired() {
        let reached: GifLimitReason? = locked {
            guard let plan, boundary == nil, pauseStartedAt == nil else { return nil }
            if activeTimeLocked(now: Self.hostNow()) + 0.0005 < plan.limitSeconds {
                // Fired early; wait for the rest.
                armDeadlineLocked()
                return nil
            }
            return finishLocked(plan.isPreset ? .duration : .capacity, boundary: plan.limitSeconds)
        }
        if let reached { notifyLimit(reached) }
    }

    /// The first terminal event wins: it fixes the boundary and the reason.
    private func finishLocked(_ reason: GifLimitReason, boundary newBoundary: TimeInterval) -> GifLimitReason? {
        guard boundary == nil else { return nil }
        cancelDeadlineLocked()
        boundary = newBoundary
        limitReason = reason
        return reason
    }

    private func notifyLimit(_ reason: GifLimitReason) {
        debugLifecycle("limit reached: \(reason)")
        DispatchQueue.main.async { [weak self] in
            self?.onLimitReached?(reason)
        }
    }

    private func capturedData() throws -> GifCaptureData {
        let (capturedFrames, starts) = processingQueue.sync { (self.frames, self.frameStarts) }
        guard !capturedFrames.isEmpty else {
            throw CaptureError.noFrames
        }
        let end = locked { boundary ?? activeTimeLocked(now: Self.hostNow()) }
        let timed = GifFrameTiming.delays(starts: starts, boundary: end)
        return try GifCaptureData(
            frames: timed.map { capturedFrames[$0.sourceIndex] },
            frameDelays: timed.map { Double($0.delayCentiseconds) / 100 },
            maxWidth: maxWidth
        )
    }

    static func writeGIF(_ gifData: GifCaptureData, to url: URL) throws {
        let frames = gifData.frames
        let maxWidth = gifData.maxWidth
        guard maxWidth.isFinite, maxWidth >= 1 else { throw CaptureError.saveFailed }
        let outputSize: CGSize?
        if CGFloat(frames[0].width) > maxWidth {
            let scale = maxWidth / CGFloat(frames[0].width)
            let newWidth = Int(maxWidth)
            let newHeight = max(1, Int(CGFloat(frames[0].height) * scale))
            outputSize = CGSize(width: newWidth, height: newHeight)
        } else {
            outputSize = nil
        }

        // Finalize beside the destination before replacing an existing capture.
        let stagedURL = url.deletingLastPathComponent().appendingPathComponent(".\(UUID().uuidString).gif")
        defer {
            if FileManager.default.fileExists(atPath: stagedURL.path) {
                do {
                    try FileManager.default.removeItem(at: stagedURL)
                } catch {
                    NSLog("Could not remove temporary GIF: %@", error.localizedDescription)
                }
            }
        }
        guard let destination = CGImageDestinationCreateWithURL(
            stagedURL as CFURL,
            "com.compuserve.gif" as CFString,
            frames.count,
            nil
        ) else {
            throw CaptureError.saveFailed
        }

        let gifProperties: [String: Any] = [
            kCGImagePropertyGIFDictionary as String: [
                kCGImagePropertyGIFLoopCount: 0,
            ],
        ]
        CGImageDestinationSetProperties(destination, gifProperties as CFDictionary)

        for (index, frame) in frames.enumerated() {
            let processedFrame: CGImage
            if let outputSize {
                guard let scaled = GifWriter.downscale(frame, to: outputSize) else {
                    throw CaptureError.saveFailed
                }
                processedFrame = scaled
            } else {
                processedFrame = frame
            }
            let frameProperties: [String: Any] = [
                kCGImagePropertyGIFDictionary as String: [
                    kCGImagePropertyGIFDelayTime: gifData.timing.frameDelays[index],
                ],
            ]
            CGImageDestinationAddImage(destination, processedFrame, frameProperties as CFDictionary)
        }

        guard CGImageDestinationFinalize(destination) else {
            throw CaptureError.saveFailed
        }
        if FileManager.default.fileExists(atPath: url.path) {
            _ = try FileManager.default.replaceItemAt(url, withItemAt: stagedURL)
        } else {
            try FileManager.default.moveItem(at: stagedURL, to: url)
        }
    }

    private static func downscale(_ image: CGImage, to size: CGSize) -> CGImage? {
        guard let context = CGContext(
            data: nil,
            width: Int(size.width),
            height: Int(size.height),
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
        ) else { return nil }

        context.interpolationQuality = .high
        context.draw(image, in: CGRect(origin: .zero, size: size))
        return context.makeImage()
    }

    private func debugLifecycle(_ message: String) {
#if DEBUG
        print("[GifWriter \(writerID)] \(message)")
#endif
    }
}

extension GifWriter: SCStreamOutput, SCStreamDelegate {
    func stream(_ stream: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen, sampleBuffer.isValid else { return }
        guard let pixelBuffer = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }

        // Arrival time on the host clock; the same clock pauses, Stop and the deadline use.
        let hostTime = Self.hostNow()

        // Decide before converting so frames that won't be kept cost nothing.
        var reached: GifLimitReason?
        let proposal: (stamp: TimeInterval, activeTime: TimeInterval)? = locked {
            guard boundary == nil, pauseStartedAt == nil, plan != nil else { return nil }
            if clockStart == nil {
                // A frame that beats startCapture() returning starts the take.
                clockStart = hostTime
            }
            guard var gate else { return nil }
            let activeTime = activeTimeLocked(now: hostTime)
            let decision = gate.propose(activeTime: activeTime)
            self.gate = gate
            switch decision {
            case .reject:
                return nil
            case .accept(let stamp):
                return (stamp, activeTime)
            case .limitReached(let reason, let boundary):
                reached = finishLocked(reason, boundary: boundary)
                return nil
            }
        }
        if let reached { notifyLimit(reached) }
        guard let proposal else { return }

        // A failed conversion takes no slot and no bytes.
        let ciImage = CIImage(cvPixelBuffer: pixelBuffer)
        guard let cgImage = ciContext.createCGImage(ciImage, from: ciImage.extent) else { return }

        // Charge what the kept image actually holds, row padding included.
        let retainedBytes = Int64(cgImage.bytesPerRow) * Int64(cgImage.height)
        let kept: Bool = locked {
            guard var gate else { return false }
            let decision = gate.commit(stamp: proposal.stamp, activeTime: proposal.activeTime, frameBytes: retainedBytes)
            self.gate = gate
            switch decision {
            case .accept:
                return true
            case .limitReached(let reason, let boundary):
                reached = finishLocked(reason, boundary: boundary)
                return false
            case .reject:
                return false
            }
        }
        if let reached { notifyLimit(reached) }
        guard kept else { return }
        frames.append(cgImage)
        frameStarts.append(proposal.stamp)
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        processingQueue.async { [weak self] in
            guard let self, self.stream === stream, !self.didReportStreamFailure else { return }
            self.didReportStreamFailure = true
            self.debugLifecycle("stream stopped unexpectedly: \(error.localizedDescription)")
            self.onStreamFailure?(error)
        }
    }
}
