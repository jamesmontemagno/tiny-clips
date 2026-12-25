import AVFoundation
import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

enum StudioDemoKitOutput: String, CaseIterable, Identifiable, Sendable {
    case movie, subtitles, gif, still, chapters

    var id: Self { self }

    var title: String {
        switch self {
        case .movie: return "Video (MP4)"
        case .subtitles: return "Subtitles"
        case .gif: return "Loop (GIF)"
        case .still: return "Still (PNG)"
        case .chapters: return "Public chapters (TXT)"
        }
    }

    func filename(captionFormat: StudioCaptionFormat) -> String {
        switch self {
        case .movie: return "Demo.mp4"
        case .subtitles: return "Subtitles.\(captionFormat.fileExtension)"
        case .gif: return "Loop.gif"
        case .still: return "Still.png"
        case .chapters: return "Chapters.txt"
        }
    }
}

/// This is the only persisted kit data. Project content, review, selections, and destination
/// belong to one open kit, not to a reusable preset.
struct StudioDemoKitPreset: Codable {
    static let preferencesKey = "studioDemoKitOutputPreferences"
    static let gifLimits = [1, 2, 4, 8, 16]

    var outputNames = [StudioDemoKitOutput.movie.rawValue]
    var captionFormat = StudioCaptionFormat.srt.rawValue
    var gifMegabytes = 4
    var gifPriority = GifFitPriority.sharpText.rawValue

    var outputs: Set<StudioDemoKitOutput> {
        get { Set(outputNames.compactMap(StudioDemoKitOutput.init(rawValue:))) }
        set { outputNames = StudioDemoKitOutput.allCases.filter(newValue.contains).map(\.rawValue) }
    }

    static func load() -> Self {
        guard let data = UserDefaults.standard.data(forKey: preferencesKey),
              var preset = try? JSONDecoder().decode(Self.self, from: data) else { return Self() }
        preset.outputs = preset.outputs
        if StudioCaptionFormat(rawValue: preset.captionFormat) == nil { preset.captionFormat = StudioCaptionFormat.srt.rawValue }
        if !gifLimits.contains(preset.gifMegabytes) { preset.gifMegabytes = Self().gifMegabytes }
        if GifFitPriority(rawValue: preset.gifPriority) == nil { preset.gifPriority = Self().gifPriority }
        return preset
    }

    func remember() {
        if let data = try? JSONEncoder().encode(self) {
            UserDefaults.standard.set(data, forKey: Self.preferencesKey)
        }
    }
}

struct StudioDemoKitSnapshot: Equatable, Sendable {
    let project: StudioProject
    let events: StudioEvents
    let paths: StudioProjectPaths

    static func == (lhs: Self, rhs: Self) -> Bool {
        lhs.paths == rhs.paths && lhs.events == rhs.events &&
            StudioEditableState(project: lhs.project) == StudioEditableState(project: rhs.project)
    }

    var duration: Double {
        if project.timeline == nil { return StudioTimeMap(sourceDuration: project.sources.screen.duration, edits: project.edits).outputDuration }
        return (try? StudioTimelineMap(project: project))?.duration ?? 0
    }

    var chapters: [StudioPlanChapter] {
        StudioPlanChapters(manifest: project, map: try? StudioTimelineMap(project: project))?.rows ?? []
    }

    var needsCaptionReview: Bool {
        project.timeline?.finishedCaptions?.active == true && StudioFinishedCaptionTrack.isStale(project)
    }

    var wouldDrawStaleCaptions: Bool { StudioFinishedCaptionTrack.wouldDrawStale(project) }

    var subtitles: [StudioResolvedCaption] {
        // Clip captions use a clip-local clock. Only the finished track has the full movie clock.
        guard project.timeline?.finishedCaptions?.active == true, !needsCaptionReview else { return [] }
        return StudioCaptionResolver.resolve(project: project)
    }

    struct Loop: Equatable, Identifiable {
        struct ID: Hashable {
            /// The step, or nil for a highlight of the whole video.
            let segment: String?
            let highlight: String?
        }

        let id: ID
        let title: String
        /// The movie the loop is cut from: the step on its own clock, or the whole video.
        let source: StudioProject
        let duration: Double
        let range: Range<Double>?

        var problem: String? {
            guard let range else { return "Needs review. Fix this highlight on the Highlights lane." }
            return VideoEditorInput.Selection.problem(start: range.lowerBound, end: range.upperBound, duration: duration)
        }

        func movie() -> StudioProject {
            guard StudioFinishedCaptionTrack.wouldDrawStale(source) else { return source }
            return StudioFinishedCaptionTrack.omittingForMovie(source)
        }
    }

    var loops: [Loop] {
        projectHighlightLoops + stepLoops
    }

    private var projectHighlightLoops: [Loop] {
        guard !project.highlights.isEmpty, let map = try? StudioTimelineMap(project: project) else { return [] }
        return StudioHighlights.items(in: project, map: map).filter { !$0.isStep }.map { item in
            let name = StudioPlanChapters.publicTitle(item.name) ?? "Highlight"
            return Loop(id: .init(segment: nil, highlight: item.key.id), title: "Highlight \(item.tag) — \(name)",
                        source: project, duration: map.duration, range: item.range)
        }
    }

    private var stepLoops: [Loop] {
        project.plan?.segments.enumerated().flatMap { index, segment -> [Loop] in
            guard let base = StudioSegmentExport.find(project, segmentID: segment.id),
                  let step = try? StudioSegmentExport.build(
                    project, segmentID: segment.id, narrationIDs: Set(base.overlappingNarration.map(\.id))
                  ) else { return [] }
            let stepName = StudioPlanChapters.publicTitle(segment.title) ?? "Step \(index + 1)"
            let whole = Loop(id: .init(segment: segment.id, highlight: nil), title: "\(stepName) — Entire step",
                             source: step.project, duration: step.duration, range: 0..<step.duration)
            return [whole] + segment.highlights.map { highlight in
                let range = StudioSegmentExport.highlightRange(step, highlight: highlight)
                let name = StudioPlanChapters.publicTitle(highlight.name) ?? "Highlight"
                return Loop(id: .init(segment: segment.id, highlight: highlight.id), title: "\(stepName) — \(name)",
                            source: step.project, duration: step.duration, range: range)
            }
        } ?? []
    }

    func renderMovie(to target: StudioExportDestination, choice: StudioExportChoice, codec: VideoCodec,
                     validateCommit: @escaping @MainActor @Sendable () throws -> Void,
                     onProgress: @escaping @Sendable (Double) -> Void) async throws {
        let size = StudioExportPresets.size(project: project, resolution: choice.resolution)
        try await StudioExporter.export(project: project, events: events, paths: paths, outputURL: target.url,
                                        renderSize: CGSize(width: size.width, height: size.height),
                                        codec: codec, quality: choice.quality, onProgress: onProgress, destination: target,
                                        validateCommit: validateCommit)
    }

    func renderLoop(_ loop: Loop, limit: GifFitLimit) async throws -> Data {
        if let problem = loop.problem { throw StudioEditorInputError(problem) }
        guard let range = loop.range else { throw StudioEditorInputError("This highlight needs new bounds.") }
        let gif = try await Self.renderGif(movie: loop.movie(), events: events, paths: paths, range: range,
                                           cutsRange: loop.id.highlight != nil, limit: limit)
        return gif.file.data
    }

    /// A silent looping GIF of `range` of `movie`, fitted under `limit`. `cutsRange` renders only
    /// the range; otherwise `range` is the whole movie. At most `longSide` pixels on its long side,
    /// and at most `framesPerSecond` frames a second when given. The path Demo Kit and
    /// `studio.highlight.export` share.
    static func renderGif(movie: StudioProject, events: StudioEvents, paths: StudioProjectPaths, range: Range<Double>,
                          cutsRange: Bool, limit: GifFitLimit, longSide: Int = 720,
                          framesPerSecond: Double? = nil) async throws -> GifExport {
        let size = StudioCanvasMath.exportSize(project: movie, longSideLimit: Double(longSide))
        let url = TinyClipsTemporaryFiles.makeURL(fileExtension: "mp4")
        let protection = TinyClipsTemporaryFiles.protectEditorFile(url)
        defer {
            try? FileManager.default.removeItem(at: url)
            withExtendedLifetime(protection) {}
        }
        try await StudioExporter.export(
            project: movie, events: events, paths: paths, outputURL: url,
            renderSize: CGSize(width: size.width, height: size.height), codec: .h264, quality: .high,
            outputRange: cutsRange ? range : nil
        )
        let asset = AVURLAsset(url: url, options: [AVURLAssetPreferPreciseDurationAndTimingKey: true])
        let duration = try await asset.load(.duration).seconds
        guard let video = try await asset.loadTracks(withMediaType: .video).first else { throw GifEditorError.invalidVideo }
        let nominal = Double(try await video.load(.nominalFrameRate))
        let rate = framesPerSecond.map { min(nominal, $0) } ?? nominal
        let selection = try VideoEditorInput.Selection(
            start: 0, end: min(range.upperBound - range.lowerBound, duration),
            duration: duration, framesPerSecond: rate
        )
        let identity = try StudioProjectStore.shared.videoSourceIdentity(at: url)
        let source = try await VideoEditorInput(url: url, identity: identity).gif(selection, maxWidth: longSide, onClose: {})
        defer { source.close() }
        let edit = GifEdit(source: source, range: 0...(source.count - 1), speed: 1, crop: nil)
        switch try GifFitter.measure(edit, limit: limit) {
        case .winner(let winner):
            return winner
        case .missed(let smallest):
            let size = ByteCountFormatter.string(fromByteCount: Int64(smallest), countStyle: .file)
            throw StudioEditorInputError("The smallest GIF was \(size). Choose a higher limit or a shorter highlight.")
        }
    }
}

enum StudioDemoKitFiles {
    static func outputFolder(_ folder: URL, outside projectFolders: [URL]) throws -> URL {
        let resolved = folder.resolvingSymlinksInPath().standardizedFileURL
        for projectFolder in projectFolders {
            let project = projectFolder.resolvingSymlinksInPath().standardizedFileURL
            let projectPath = project.pathComponents
            let candidatePath = resolved.pathComponents
            let matches = candidatePath.count >= projectPath.count && zip(projectPath, candidatePath).allSatisfy {
                $0.caseInsensitiveCompare($1) == .orderedSame
            }
            var relationship = FileManager.URLRelationship.other
            try? FileManager.default.getRelationship(&relationship, ofDirectoryAt: project, toItemAt: resolved)
            guard !matches, relationship == .other else {
                throw StudioEditorInputError("Choose a folder outside the Studio project.")
            }
        }
        return resolved
    }

    static func destination(in folder: URL, filename: String) throws -> StudioExportDestination {
        let url = SaveService.uniqueURL(in: folder, filename: filename)
        let destination = try StudioExportDestination(url: url)
        // Never accept a replacement target even if the name was taken after uniqueURL checked.
        guard destination.size == nil else { throw StudioExporter.Error.outputNameTaken(url.lastPathComponent) }
        return destination
    }

    static func write(_ data: Data, to destination: StudioExportDestination) throws {
        let manager = FileManager.default
        let stagingFolder = destination.url.deletingLastPathComponent()
            .appendingPathComponent(".tinyclips-\(UUID().uuidString)", isDirectory: true)
        try manager.createDirectory(at: stagingFolder, withIntermediateDirectories: false)
        defer { try? manager.removeItem(at: stagingFolder) }
        let stage = stagingFolder.appendingPathComponent("output")
        try data.write(to: stage, options: .withoutOverwriting)
        try Task.checkCancellation()
        try destination.commit(staged: stage)
    }

    static func png(_ image: CGImage) async throws -> Data {
        try Task.checkCancellation()
        let data = NSMutableData()
        guard let encoder = CGImageDestinationCreateWithData(data, UTType.png.identifier as CFString, 1, nil) else {
            throw StudioEditorInputError("Could not prepare the PNG encoder.")
        }
        CGImageDestinationAddImage(encoder, image, nil)
        guard CGImageDestinationFinalize(encoder) else { throw StudioEditorInputError("Could not encode the PNG.") }
        return data as Data
    }
}
