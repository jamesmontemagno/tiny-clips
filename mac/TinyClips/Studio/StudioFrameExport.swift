import AVFoundation
import CoreGraphics
import Foundation

/// The part of the finished video Studio's Make GIF turns into a GIF, in seconds: a highlight's
/// edited range.
struct StudioGifRange: Equatable, Sendable {
    static let longest = StudioHighlights.defaultMaximumLength

    var start: Double
    var end: Double

    var length: Double { max(0, end - start) }

    init(start: Double, end: Double) {
        self.start = start
        self.end = end
    }

    init(_ range: Range<Double>) {
        self.init(start: range.lowerBound, end: range.upperBound)
    }

    /// The range kept inside a video of duration seconds.
    func clamped(to duration: Double) -> StudioGifRange {
        let duration = Self.nonNegative(duration)
        return StudioGifRange(start: min(Self.nonNegative(start), duration), end: min(Self.nonNegative(end), duration))
    }

    /// Why the range can't be made into a GIF, or nil.
    var problem: String? {
        guard start.isFinite, end.isFinite, end > start else { return "Set the end after the start." }
        return length > Self.longest + 1e-9 ? "Choose 30 seconds or less." : nil
    }

    private static func nonNegative(_ value: Double) -> Double {
        value.isFinite ? max(0, value) : 0
    }
}

/// Stills and GIFs of a Studio project's finished video, drawn as export draws it: background,
/// zooms, camera, annotations with their fades, pointer and click effects, and finished captions.
enum StudioFrameExport {
    /// The longest side a frame is drawn at, as on Windows.
    static let longSideLimit = 3840.0

    /// The canvas at its own size, never scaled up and at most `longSideLimit` on its long side.
    static func frameSize(for project: StudioProject) -> CGSize {
        let size = StudioCanvasMath.exportSize(project: project, longSideLimit: longSideLimit)
        return CGSize(width: size.width, height: size.height)
    }

    /// The finished frame `time` seconds into the video. The video's length draws its last frame.
    static func frame(project: StudioProject, events: StudioEvents, paths: StudioProjectPaths,
                      at time: Double) async throws -> CGImage {
        guard !project.isPlanOnly else { throw StudioExporter.Error.planOnly }
        guard !StudioFinishedCaptionTrack.wouldDrawStale(project) else { throw StudioExporter.Error.staleFinishedCaptions }
        let renderer = try await StudioExporter.frameRenderer(
            project: project, events: events, paths: paths, renderSize: frameSize(for: project)
        )
        try Task.checkCancellation()
        let image = try await renderer.image(at: time)
        try Task.checkCancellation()
        return image
    }

    /// Renders `range` of the finished video, silent at 1x, and opens its frames as a video
    /// selection for the GIF editor. Closing the source removes the temporary movie, then calls
    /// `onClose`.
    static func gifSource(
        project: StudioProject, events: StudioEvents, paths: StudioProjectPaths,
        range: StudioGifRange, framesPerSecond: Double, maxWidth: Int, suggestedName: String,
        onClose: @escaping @Sendable () -> Void
    ) async throws -> GifEditorSource {
        if let problem = range.problem { throw StudioEditorInputError(problem) }
        guard maxWidth > 0 else { throw GifEditorError.invalidCanvas }
        guard !project.isPlanOnly else { throw StudioExporter.Error.planOnly }
        guard !StudioFinishedCaptionTrack.wouldDrawStale(project) else { throw StudioExporter.Error.staleFinishedCaptions }

        // Drawn no wider than the GIF, which keeps the movie small without losing detail.
        let natural = StudioCanvasMath.naturalCanvas(project: project)
        let scale = min(1, Double(maxWidth) / max(1, natural.width))
        let limit = min(longSideLimit, max(natural.width, natural.height) * scale)
        let size = StudioCanvasMath.exportSize(project: project, longSideLimit: limit)

        let url = TinyClipsTemporaryFiles.makeURL(fileExtension: "mp4")
        let protection = TinyClipsTemporaryFiles.protectEditorFile(url)
        let release: @Sendable () -> Void = {
            try? FileManager.default.removeItem(at: url)
            protection.release()
        }
        do {
            try await StudioExporter.export(
                project: project, events: events, paths: paths, outputURL: url,
                renderSize: CGSize(width: size.width, height: size.height), codec: .h264, quality: .high,
                outputRange: range.start..<range.end
            )
            try Task.checkCancellation()
            let asset = AVURLAsset(url: url, options: [AVURLAssetPreferPreciseDurationAndTimingKey: true])
            let duration = try await asset.load(.duration).seconds
            let selection = try VideoEditorInput.Selection(
                start: 0, end: min(range.length, StudioGifRange.longest, duration),
                duration: duration, framesPerSecond: framesPerSecond
            )
            let identity = try StudioProjectStore.shared.videoSourceIdentity(at: url)
            try Task.checkCancellation()
            // From here the source owns the movie: closing it removes the file.
            return try await VideoEditorInput(url: url, identity: identity).gif(
                selection, maxWidth: maxWidth, suggestedName: suggestedName, origin: .studio,
                onClose: {
                    release()
                    onClose()
                }
            )
        } catch {
            release()
            throw error
        }
    }
}
