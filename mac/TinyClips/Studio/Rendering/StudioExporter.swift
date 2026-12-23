import AVFoundation
import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

extension StudioAudioExportFormat {
    var fileType: AVFileType {
        switch self {
        case .m4a: return .m4a
        case .wav: return .wav
        }
    }

    var contentType: UTType {
        switch self {
        case .m4a: return .mpeg4Audio
        case .wav: return .wav
        }
    }
}

// MARK: - Exporter

enum StudioExporter {
    enum Error: LocalizedError {
        case nothingToExport
        case planOnly
        case staleFinishedCaptions
        case readerSetupFailed
        case writerSetupFailed
        case incompleteOutput
        case posterDestinationCreationFailed
        case posterWriteFailed
        case outputNameTaken(String)
        case sizeNotEncodable(width: Int, height: Int)
        case sizeNeedsHEVC(width: Int, height: Int)
        case noSound
        case wavTooLarge
        case audioWriterSetupFailed
        case incompleteAudio

        var errorDescription: String? {
            switch self {
            case .nothingToExport:
                return "There is nothing to export. The trimmed video is empty."
            case .planOnly:
                return "Record a segment of the plan before exporting."
            case .staleFinishedCaptions:
                return StudioFinishedCaptionTrack.reviewMessage
            case .readerSetupFailed:
                return "Could not read the Studio project's video to export it."
            case .writerSetupFailed:
                return "Could not create the exported video at this size and quality."
            case .incompleteOutput:
                return "The exported video could not be finished."
            case .posterDestinationCreationFailed:
                return "Could not create the Studio poster image destination."
            case .posterWriteFailed:
                return "Could not write the Studio poster image."
            case .outputNameTaken(let name):
                return "Another file was saved as \(name) in the meantime. Export again and choose another name."
            case .sizeNotEncodable(let width, let height):
                return "This Mac can't encode a \(width) × \(height) video. Choose 4K or a smaller resolution and export again."
            case .sizeNeedsHEVC(let width, let height):
                return "This Mac can't encode a \(width) × \(height) video as H.264. Choose 4K or a smaller resolution, or set the video codec to H.265 / HEVC in Settings, and export again."
            case .noSound:
                return "This project has no sound to export. Unmute a clip or add narration first."
            case .wavTooLarge:
                return "This video is too long for a WAV file, which can't pass 4 GB. Export the audio as M4A instead."
            case .audioWriterSetupFailed:
                return "Could not create the exported audio file in this format."
            case .incompleteAudio:
                return "The exported audio could not be finished."
            }
        }
    }

    /// A finished export: where it was saved, and the codec its video was written in. That is
    /// H.264 where HEVC was asked for but this Mac could not write it at that size.
    struct Output {
        let url: URL
        let codec: VideoCodec
    }

    @discardableResult
    static func export(
        project: StudioProject,
        events: StudioEvents,
        paths: StudioProjectPaths,
        outputURL: URL,
        renderSize: CGSize,
        codec: VideoCodec,
        quality: StudioExportQuality,
        onProgress: (@Sendable (Double) -> Void)? = nil,
        destination: StudioExportDestination? = nil,
        outputRange: Range<Double>? = nil,
        validateCommit: (@MainActor @Sendable () throws -> Void)? = nil
    ) async throws -> Output {
        guard !project.isPlanOnly else { throw Error.planOnly }
        guard !StudioFinishedCaptionTrack.wouldDrawStale(project) else { throw Error.staleFinishedCaptions }
        let replacementDirectory: URL?
        if destination != nil {
            replacementDirectory = try FileManager.default.url(
                for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: outputURL, create: true)
        } else {
            replacementDirectory = nil
        }
        let renderURL = replacementDirectory?.appendingPathComponent("export.mp4") ?? outputURL
        defer {
            if let replacementDirectory {
                do { try FileManager.default.removeItem(at: replacementDirectory) }
                catch { NSLog("Studio could not remove export staging folder: %@", error.localizedDescription) }
            }
        }
        let build = try await StudioCompositionBuilder.build(
            project: project,
            events: events,
            paths: paths,
            renderSize: renderSize
        )
        guard build.duration > .zero else {
            throw Error.nothingToExport
        }
        let timeRange: CMTimeRange
        if let outputRange {
            guard outputRange.lowerBound.isFinite, outputRange.upperBound.isFinite,
                  outputRange.lowerBound >= 0 else { throw Error.nothingToExport }
            let start = CMTime(seconds: outputRange.lowerBound, preferredTimescale: 600_000)
            let end = min(build.duration, CMTime(seconds: outputRange.upperBound, preferredTimescale: 600_000))
            guard end > start else { throw Error.nothingToExport }
            timeRange = CMTimeRange(start: start, end: end)
        } else {
            timeRange = CMTimeRange(start: .zero, duration: build.duration)
        }

        // The name was free when it was made for this video, a moment ago. A file that has it
        // now is something else that was saved since, and not this export's to remove.
        guard !FileManager.default.fileExists(atPath: renderURL.path) else {
            throw Error.outputNameTaken(outputURL.lastPathComponent)
        }

        let framesPerSecond = project.schemaVersion >= 2
            ? 1 / build.videoComposition.frameDuration.seconds : project.sources.screen.frameRate
        let codec = try await StudioExportWriteJob.codec(
            renderSize: renderSize,
            framesPerSecond: framesPerSecond,
            preferred: codec,
            quality: quality
        )

        // An export session has no setting for its bitrate, so the frames and the sound are read
        // and written here. The one sound track an export gets comes from the mix output either
        // way, as `exportAudioMix` describes.
        let job = try StudioExportWriteJob(
            build: build,
            timeRange: timeRange,
            audioMix: build.exportAudioMix(for: project),
            outputURL: renderURL,
            renderSize: renderSize,
            framesPerSecond: framesPerSecond,
            codec: codec,
            quality: quality,
            onProgress: onProgress
        )
        do {
            try await withTaskCancellationHandler {
                try await job.run()
                try Task.checkCancellation()
                if let destination {
                    if let validateCommit {
                        try await MainActor.run {
                            try Task.checkCancellation()
                            try validateCommit()
                            try destination.commit(staged: renderURL)
                        }
                    } else {
                        try destination.commit(staged: renderURL)
                    }
                }
            } onCancel: {
                job.cancel()
            }
            onProgress?(1)
            return Output(url: outputURL, codec: job.codec)
        } catch {
            // What this export wrote so far is removed. Not when it never began because a
            // file had taken the name in the last moment: that file is not this export's.
            if !isBecauseTheFileExists(error) {
                try? FileManager.default.removeItem(at: renderURL)
            }
            if Task.isCancelled {
                throw CancellationError()
            }
            // An encoder that gives up past the 4K frame says only that something went wrong.
            let nsError = error as NSError
            if !StudioExportPresets.fitsFourK(width: renderSize.width, height: renderSize.height),
               nsError.domain == AVFoundationErrorDomain, nsError.code == AVError.Code.unknown.rawValue {
                throw Error.sizeNotEncodable(width: Int(renderSize.width), height: Int(renderSize.height))
            }
            throw error
        }
    }

    /// Whether an export failed because a file already had its name.
    private static func isBecauseTheFileExists(_ error: any Swift.Error) -> Bool {
        let error = error as NSError
        return (error.domain == AVFoundationErrorDomain && error.code == AVError.Code.fileAlreadyExists.rawValue)
            || (error.domain == NSCocoaErrorDomain && error.code == CocoaError.Code.fileWriteFileExists.rawValue)
    }

    // MARK: Audio

    /// A finished audio export: where it was saved, and how many seconds it plays.
    struct AudioOutput {
        let url: URL
        let format: StudioAudioExportFormat
        let duration: Double
    }

    /// Writes only the sound of a full export: the same mix and length, with the original audio,
    /// narration, volumes, mutes, silences, voice cleanup, cuts, speed changes and transitions.
    /// Finished captions are not part of the sound, so they never stop it. Nothing is added to
    /// the project. With `destination`, the file is written beside it first and moved into place
    /// only once complete.
    @discardableResult
    static func exportAudio(
        project: StudioProject,
        events: StudioEvents,
        paths: StudioProjectPaths,
        outputURL: URL,
        format: StudioAudioExportFormat,
        quality: StudioExportQuality,
        onProgress: (@Sendable (Double) -> Void)? = nil,
        destination: StudioExportDestination? = nil
    ) async throws -> AudioOutput {
        guard !project.isPlanOnly else { throw Error.planOnly }
        guard StudioAudioExportPresets.hasSound(project) else { throw Error.noSound }
        let replacementDirectory: URL?
        if destination != nil {
            replacementDirectory = try FileManager.default.url(
                for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: outputURL, create: true)
        } else {
            replacementDirectory = nil
        }
        let renderURL = replacementDirectory?.appendingPathComponent("export.\(format.fileExtension)") ?? outputURL
        defer {
            if let replacementDirectory {
                do { try FileManager.default.removeItem(at: replacementDirectory) }
                catch { NSLog("Studio could not remove audio export staging folder: %@", error.localizedDescription) }
            }
        }
        // Only the sound is read, so the picture the composition describes is never drawn. It is
        // built small.
        let pictureSize = StudioExportPresets.size(project: project, resolution: .p480)
        let build = try await StudioCompositionBuilder.build(
            project: project,
            events: events,
            paths: paths,
            renderSize: CGSize(width: pictureSize.width, height: pictureSize.height)
        )
        guard build.duration > .zero else {
            throw Error.nothingToExport
        }
        guard !build.composition.tracks(withMediaType: .audio).isEmpty else {
            throw Error.noSound
        }
        if format == .wav, StudioAudioExportPresets.wavIsTooLarge(duration: build.duration.seconds) {
            throw Error.wavTooLarge
        }
        guard !FileManager.default.fileExists(atPath: renderURL.path) else {
            throw Error.outputNameTaken(outputURL.lastPathComponent)
        }

        let job = try StudioAudioExportWriteJob(
            build: build,
            audioMix: build.exportAudioMix(for: project),
            outputURL: renderURL,
            format: format,
            quality: quality,
            onProgress: onProgress
        )
        do {
            try await withTaskCancellationHandler {
                try await job.run()
                try Task.checkCancellation()
                try destination?.commit(staged: renderURL)
            } onCancel: {
                job.cancel()
            }
            onProgress?(1)
            return AudioOutput(url: outputURL, format: format, duration: build.duration.seconds)
        } catch {
            if !isBecauseTheFileExists(error) {
                try? FileManager.default.removeItem(at: renderURL)
            }
            if Task.isCancelled {
                throw CancellationError()
            }
            throw error
        }
    }

    static func writePoster(
        project: StudioProject,
        events: StudioEvents,
        paths: StudioProjectPaths,
        posterURL: URL,
        renderSize: CGSize,
        time: Double = 0
    ) async throws {
        let renderer = try await frameRenderer(project: project, events: events, paths: paths, renderSize: renderSize)
        let image = try await renderer.image(at: time)
        try? FileManager.default.removeItem(at: posterURL)
        guard let destination = CGImageDestinationCreateWithURL(
            posterURL as CFURL,
            UTType.jpeg.identifier as CFString,
            1,
            nil
        ) else {
            throw Error.posterDestinationCreationFailed
        }
        CGImageDestinationAddImage(destination, image, [
            kCGImageDestinationLossyCompressionQuality: 0.86,
        ] as CFDictionary)
        guard CGImageDestinationFinalize(destination) else {
            throw Error.posterWriteFailed
        }
    }

    static func frameRenderer(
        project: StudioProject,
        events: StudioEvents,
        paths: StudioProjectPaths,
        renderSize: CGSize
    ) async throws -> FrameRenderer {
        guard !project.isPlanOnly else { throw Error.planOnly }
        let build = try await StudioCompositionBuilder.build(
            project: project,
            events: events,
            paths: paths,
            renderSize: renderSize
        )
        guard build.duration > .zero else {
            throw Error.nothingToExport
        }
        let generator = AVAssetImageGenerator(asset: build.composition)
        generator.videoComposition = build.videoComposition
        generator.requestedTimeToleranceBefore = .zero
        generator.requestedTimeToleranceAfter = .zero
        return FrameRenderer(generator: generator, duration: build.duration,
                             frameDuration: project.schemaVersion >= 2 ? build.videoComposition.frameDuration : nil)
    }

    struct FrameRenderer {
        fileprivate let generator: AVAssetImageGenerator
        fileprivate let duration: CMTime
        fileprivate let frameDuration: CMTime?

        func image(at time: Double) async throws -> CGImage {
            // Stay a little inside the end, where there is still a frame to draw.
            let requestedTime: CMTime
            if let step = frameDuration {
                let frameCount = duration.convertScale(step.timescale, method: .roundTowardPositiveInfinity).value
                let last = CMTime(value: max(0, frameCount - 1), timescale: step.timescale)
                let t = CMTime(seconds: max(0, time), preferredTimescale: 48_000)
                requestedTime = min(last, t.convertScale(step.timescale, method: .roundTowardNegativeInfinity))
            } else {
                let lastFrameTime = max(0, duration.seconds - 0.05)
                requestedTime = CMTime(seconds: max(0, min(time, lastFrameTime)), preferredTimescale: 600)
            }
            return try await StudioExporter.cgImage(from: generator, at: requestedTime)
        }
    }

    private static func cgImage(from generator: AVAssetImageGenerator, at time: CMTime) async throws -> CGImage {
        try await withCheckedThrowingContinuation { continuation in
            generator.generateCGImageAsynchronously(for: time) { image, _, error in
                if let image {
                    continuation.resume(returning: image)
                } else {
                    continuation.resume(throwing: error ?? Error.posterWriteFailed)
                }
            }
        }
    }
}
