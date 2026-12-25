import AVFoundation
import CoreImage
import Foundation

/// A video editor reads the source clock, not the MP4 export plan or the player's rate.
struct VideoEditorInput: Sendable {
    let url: URL
    let identity: StudioVideoSourceIdentity

    static func time(_ seconds: Double) -> CMTime {
        CMTime(seconds: seconds, preferredTimescale: 600_000_000)
    }

    struct Selection: Sendable {
        let start: Double
        let duration: Double
        let starts: [Double]

        static func problem(start: Double, end: Double, duration: Double) -> String? {
            guard start.isFinite, end.isFinite, duration.isFinite, start >= 0, start < end, end <= duration else {
                return "Set In before Out within the recording to make a GIF."
            }
            return end > start + 30 ? "Select 30 seconds or less to make a GIF." : nil
        }

        init(start: Double, end: Double, duration: Double, framesPerSecond: Double) throws {
            if let problem = Self.problem(start: start, end: end, duration: duration) {
                throw StudioEditorInputError(problem)
            }
            guard framesPerSecond.isFinite, framesPerSecond >= 1 else { throw GifEditorError.invalidVideo }
            let rate = min(framesPerSecond, 30)
            self.start = start
            self.duration = end - start
            var times: [Double] = []
            // Check Out before converting to media ticks. An apparent one-ulp hold at Out
            // can be addition noise (0.7 + 0.1 falls just short of 0.8).
            for index in 0...GifCapacity.maxFrames {
                let offset = Double(index) / rate
                guard index == 0 || start + offset < end.nextDown else { break }
                guard index < GifCapacity.maxFrames else {
                    throw StudioEditorInputError("Choose a shorter selection to stay within 900 GIF frames.")
                }
                times.append(offset)
            }
            starts = times
        }
    }

    func frame(at position: CMTime) async throws -> (image: CGImage, actualTime: CMTime) {
        let reader = VideoFrameCursor(input: self, maxWidth: nil)
        defer { reader.close() }
        try await reader.open()
        return try reader.frame(at: position.seconds)
    }

    func annotation(at position: CMTime, root: URL = TinyClipsTemporaryFiles.directoryURL) async throws -> ScreenshotTemporaryFileLease {
        let still = try await frame(at: position)
        try Task.checkCancellation()
        let lease = try TinyClipsTemporaryFiles.makeScreenshotLease(fileExtension: "png", root: root)
        do {
            let options = ScreenshotEncodingOptions(format: .png, quality: 1, brandingEnabled: false)
            _ = try ScreenshotCapture.saveImage(still.image, to: lease.url, options: options)
            try Task.checkCancellation()
            return lease
        } catch {
            lease.discard()
            throw error
        }
    }

    func gif(_ selection: Selection, maxWidth: Int, suggestedName: String = "Video selection.gif",
             origin: GifEditorSource.Origin = .video,
             onClose: @escaping @Sendable () -> Void) async throws -> GifEditorSource {
        guard maxWidth > 0 else { throw GifEditorError.invalidCanvas }
        let reader = VideoFrameCursor(input: self, maxWidth: maxWidth)
        do {
            try await reader.open()
            let first = try reader.frame(at: selection.start).image
            return try GifEditorSource.video(
                width: first.width, height: first.height,
                starts: selection.starts, duration: selection.duration,
                suggestedName: suggestedName, origin: origin,
                readFrame: { index in
                    try reader.frame(at: selection.start + selection.starts[index]).image
                },
                onClose: {
                    reader.close()
                    onClose()
                }
            )
        } catch {
            reader.close()
            throw error
        }
    }
}

/// Used by one preparation task, then exclusively under GifVideoLease's read/close lock.
/// Keep just the picture being held and one lookahead. A backward read restarts at the
/// sample covering the requested time, which can begin well before In on a static screen.
private final class VideoFrameCursor: @unchecked Sendable {
    private let input: VideoEditorInput
    private let maxWidth: Int?
    private let protection: TemporaryEditorFileProtection
#if APPSTORE
    private let hasAccess: Bool
#endif
    private let asset: AVURLAsset
    private var track: AVAssetTrack?
    private var transform = StudioRenderAffineTransform.identity
    private var reader: AVAssetReader?
    private var output: AVAssetReaderTrackOutput?
    private var current: CMSampleBuffer?
    private var next: CMSampleBuffer?
    private let context = CIContext(options: [.cacheIntermediates: false])

    init(input: VideoEditorInput, maxWidth: Int?) {
        self.input = input
        self.maxWidth = maxWidth
#if APPSTORE
        hasAccess = input.url.startAccessingSecurityScopedResource()
#endif
        protection = TinyClipsTemporaryFiles.protectEditorFile(input.url)
        asset = AVURLAsset(url: input.url, options: [AVURLAssetPreferPreciseDurationAndTimingKey: true])
    }

    private func checkSource() throws {
        try Task.checkCancellation()
        guard try StudioProjectStore.shared.videoSourceIdentity(at: input.url) == input.identity else {
            throw StudioEditorInputError("The recording changed. Reopen the video and try again.")
        }
    }

    func open() async throws {
        try checkSource()
        guard let track = try await asset.loadTracks(withMediaType: .video).first else {
            throw StudioEditorInputError("The recording has no readable video track.")
        }
        let t = try await track.load(.preferredTransform)
        transform = StudioRenderAffineTransform(a: t.a, b: t.b, c: t.c, d: t.d, tx: t.tx, ty: t.ty)
        self.track = track
    }

    func close() {
        reader?.cancelReading()
        current = nil
        next = nil
        output = nil
        reader = nil
        track = nil
        protection.release()
#if APPSTORE
        if hasAccess { input.url.stopAccessingSecurityScopedResource() }
#endif
    }

    private func restart(at time: Double) throws {
        guard let track else { throw CancellationError() }
        reader?.cancelReading()
        current = nil
        next = nil
        let reader = try AVAssetReader(asset: asset)
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
            kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA
        ])
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { throw GifEditorError.invalidVideo }
        reader.add(output)
        if let cursor = track.makeSampleCursor(presentationTimeStamp: VideoEditorInput.time(time)) {
            let stamp = cursor.presentationTimeStamp
            if stamp.isNumeric, stamp > .zero, stamp.seconds <= time {
                reader.timeRange = CMTimeRange(start: stamp, duration: .positiveInfinity)
            }
        }
        guard reader.startReading() else { throw reader.error ?? GifEditorError.invalidVideo }
        self.reader = reader
        self.output = output
        next = try readNext()
    }

    private func readNext() throws -> CMSampleBuffer? {
        guard let sample = output?.copyNextSampleBuffer() else {
            guard reader?.status == .completed else { throw reader?.error ?? GifEditorError.invalidVideo }
            return nil
        }
        guard sample.presentationTimeStamp.isNumeric else { throw GifEditorError.invalidVideo }
        return sample
    }

    func frame(at time: Double) throws -> (image: CGImage, actualTime: CMTime) {
        try autoreleasepool {
            try checkSource()
            guard time.isFinite, time >= 0 else { throw GifEditorError.invalidVideo }
            if current == nil || time < (current?.presentationTimeStamp.seconds ?? 0) {
                try restart(at: time)
            }
            while let sample = next, sample.presentationTimeStamp.seconds <= time {
                try Task.checkCancellation()
                current = sample
                next = try readNext()
            }
            guard let current, let buffer = CMSampleBufferGetImageBuffer(current) else {
                throw StudioEditorInputError("No picture is available at this position.")
            }
            let image = try uprightImage(buffer)
            try checkSource()
            return (image, current.presentationTimeStamp)
        }
    }

    private func uprightImage(_ buffer: CVPixelBuffer) throws -> CGImage {
        let raw = CIImage(cvPixelBuffer: buffer)
        let clean = raw.extent.intersection(CVImageBufferGetCleanRect(buffer))
        guard !clean.isEmpty else { throw GifEditorError.invalidCanvas }
        let t = StudioRenderGeometry.sourceOrientationTransform(preferred: transform, sourceSize: clean.size)
        let upright = raw.cropped(to: clean)
            .transformed(by: CGAffineTransform(translationX: -clean.minX, y: -clean.minY))
            .transformed(by: CGAffineTransform(a: t.a, b: t.b, c: t.c, d: t.d, tx: t.tx, ty: t.ty))
        let size = upright.extent.size
        guard size.width.isFinite, size.height.isFinite, size.width >= 1, size.height >= 1,
              size.width * size.height <= CGFloat(Int32.max / 4) else { throw GifEditorError.invalidCanvas }
        let width = min(size.width.rounded(), CGFloat(maxWidth ?? Int.max))
        let height = max(1, (size.height * width / size.width).rounded())
        let scaled = upright.transformed(by: CGAffineTransform(scaleX: width / size.width, y: height / size.height))
        guard let image = context.createCGImage(scaled, from: CGRect(x: 0, y: 0, width: width, height: height)) else {
            throw GifEditorError.invalidCanvas
        }
        return image
    }
}
