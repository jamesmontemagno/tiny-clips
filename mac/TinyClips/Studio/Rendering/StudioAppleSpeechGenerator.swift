import AVFoundation
import Foundation
import Speech

/// A recording's sound as speech recognition wants it: one channel of floats at 16 kHz.
enum StudioCaptionSound {
    static let sampleRate = 16_000.0

    private enum Input {
        case recording(estimatedDuration: Double)
        case finished(pictureDuration: CMTime, mix: AVAudioMix?)
    }

    /// Writes the sound of the recording at `url` to a file in the temporary folder, for
    /// SpeechAnalyzer to read. Each piece goes to the file as it is read, so a long recording is
    /// never held in memory. The caller deletes the file.
    static func writeTemporaryFile(
        from url: URL,
        project: StudioProject,
        progress: @Sendable (Double) -> Void
    ) async throws -> URL {
        try Task.checkCancellation()
        guard FileManager.default.fileExists(atPath: url.path) else {
            throw StudioCaptionGenerationError.missingRecording
        }

        let asset = AVURLAsset(url: url)
        let tracks: [AVAssetTrack]
        do {
            tracks = try await asset.loadTracks(withMediaType: .audio)
        } catch {
            try Task.checkCancellation()
            throw StudioCaptionGenerationError.unreadableSound
        }
        let chosen = StudioSound.speechTrackIndexes(project: project, trackCount: tracks.count).map { tracks[$0] }
        return try writeTemporaryFile(asset: asset, tracks: chosen,
                                      input: .recording(estimatedDuration: project.sources.screen.duration), progress: progress)
    }

    /// Build the same edit lists as export, but read only audio. In particular, a v1 recording
    /// stays at its authorized URL while the user is deciding whether to apply the captions.
    static func writeFinishedFile(
        project: StudioProject,
        paths: StudioProjectPaths,
        progress: @Sendable (Double) -> Void
    ) async throws -> (url: URL, duration: Double) {
        try Task.checkCancellation()
        let screen = project.sources.screen
        let build = try await StudioCompositionBuilder.build(
            project: project, paths: paths, renderSize: CGSize(width: screen.width, height: screen.height)
        )
        try Task.checkCancellation()
        guard build.trackGains(for: project).joined().contains(where: { $0 > 0 }) else {
            throw StudioCaptionGenerationError.noSound
        }
        let tracks = try await build.composition.loadTracks(withMediaType: .audio)
        let sound = try writeTemporaryFile(
            asset: build.composition,
            tracks: tracks,
            input: .finished(pictureDuration: build.duration, mix: build.exportAudioMix(for: project)),
            progress: progress
        )
        return (sound, build.duration.seconds)
    }

    private static func writeTemporaryFile(
        asset: AVAsset,
        tracks: [AVAssetTrack],
        input: Input,
        progress: @Sendable (Double) -> Void
    ) throws -> URL {
        try Task.checkCancellation()
        guard !tracks.isEmpty else {
            throw StudioCaptionGenerationError.noSound
        }
        guard let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: sampleRate, channels: 1, interleaved: false) else {
            throw StudioCaptionGenerationError.unreadableSound
        }

        let sound = FileManager.default.temporaryDirectory
            .appendingPathComponent("tinyclips-captions-\(UUID().uuidString).wav")
        do {
            let reader = try AVAssetReader(asset: asset)
            let output = AVAssetReaderAudioMixOutput(audioTracks: tracks, audioSettings: [
                AVFormatIDKey: kAudioFormatLinearPCM,
                AVSampleRateKey: sampleRate,
                AVNumberOfChannelsKey: 1,
                AVLinearPCMBitDepthKey: 32,
                AVLinearPCMIsFloatKey: true,
                AVLinearPCMIsBigEndianKey: false,
                AVLinearPCMIsNonInterleaved: false,
            ])
            output.alwaysCopiesSampleData = false
            let limit: Int64?
            let expected: Double
            switch input {
            case .recording(let duration):
                limit = nil
                expected = duration * sampleRate
            case .finished(let duration, let mix):
                let frames = try frame(at: duration, rounding: .roundTowardZero)
                guard frames > 0 else { throw StudioCaptionGenerationError.noSound }
                limit = frames
                expected = Double(frames)
                reader.timeRange = CMTimeRange(start: .zero, duration: duration)
                output.audioMix = mix
            }
            guard reader.canAdd(output) else { throw StudioCaptionGenerationError.unreadableSound }
            reader.add(output)
            guard reader.startReading() else {
                throw StudioCaptionGenerationError.unreadableSound
            }
            defer { if reader.status == .reading { reader.cancelReading() } }

            let file: AVAudioFile
            do {
                file = try AVAudioFile(forWriting: sound, settings: format.settings, commonFormat: .pcmFormatFloat32, interleaved: false)
            } catch {
                throw unsaved(error)
            }
            defer { file.close() }
            try copySamples(reader: reader, output: output, file: file, limit: limit, expected: expected, progress: progress)
            try Task.checkCancellation()
            return sound
        } catch {
            try? FileManager.default.removeItem(at: sound)
            try Task.checkCancellation()
            switch error {
            case let error as StudioCaptionGenerationError:
                throw error
            case is CancellationError:
                throw CancellationError()
            default:
                throw StudioCaptionGenerationError.unreadableSound
            }
        }
    }

    private static func frame(at time: CMTime, rounding: CMTimeRoundingMethod = .roundHalfAwayFromZero) throws -> Int64 {
        let frame = time.convertScale(CMTimeScale(sampleRate), method: rounding)
        guard frame.isNumeric else { throw StudioCaptionGenerationError.unreadableSound }
        return frame.value
    }

    /// Source mode keeps the original contiguous decode. A mix is on the picture clock:
    /// empty edits need not produce samples, and rounded timestamps can overlap by a frame.
    private static func copySamples(
        reader: AVAssetReader, output: AVAssetReaderAudioMixOutput, file: AVAudioFile,
        limit: Int64?, expected: Double, progress: @Sendable (Double) -> Void
    ) throws {
        guard let pcm = AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: 4096),
              let channel = pcm.floatChannelData?[0] else { throw StudioCaptionGenerationError.unreadableSound }
        let stride = MemoryLayout<Float>.size
        var written: Int64 = 0
        var hasSound = false

        // Bound both the allocation and time between cancellation checks, even in a long gap.
        func append(_ block: CMBlockBuffer?, offset: Int = 0, count: Int64) throws {
            var remaining = count
            var first = offset
            while remaining > 0 {
                try Task.checkCancellation()
                let length = Int(min(remaining, Int64(pcm.frameCapacity)))
                if let block {
                    let status = CMBlockBufferCopyDataBytes(block, atOffset: first * stride,
                                                            dataLength: length * stride, destination: channel)
                    guard status == kCMBlockBufferNoErr else { throw StudioCaptionGenerationError.unreadableSound }
                    if !hasSound {
                        hasSound = limit == nil || UnsafeBufferPointer(start: channel, count: length).contains { $0.isFinite && $0 != 0 }
                    }
                } else {
                    memset(channel, 0, length * stride)
                }
                pcm.frameLength = AVAudioFrameCount(length)
                do {
                    try file.write(from: pcm)
                } catch {
                    throw unsaved(error)
                }
                first += length
                remaining -= Int64(length)
                written += Int64(length)
                if expected > 0 { progress(min(1, Double(written) / expected)) }
            }
        }

        while reader.status == .reading {
            try Task.checkCancellation()
            guard let sample = output.copyNextSampleBuffer() else { break }
            guard let block = CMSampleBufferGetDataBuffer(sample) else { continue }
            let count = Int64(block.dataLength / stride)
            guard count > 0 else { continue }
            guard block.dataLength.isMultiple(of: stride) else { throw StudioCaptionGenerationError.unreadableSound }
            var start = written
            if let limit {
                start = try frame(at: sample.presentationTimeStamp)
                guard start < limit, start > written - count else { continue }
                if start > written { try append(nil, count: start - written) }
            }
            let skip = written - start
            try append(block, offset: Int(skip), count: min(count - skip, (limit ?? Int64.max) - written))
        }
        try Task.checkCancellation()
        guard reader.status == .completed else { throw StudioCaptionGenerationError.unreadableSound }
        guard hasSound else { throw StudioCaptionGenerationError.noSound }
        if let limit { try append(nil, count: limit - written) }
    }

    private static func unsaved(_ error: Error) -> StudioCaptionGenerationError {
        StudioCaptionGenerationError(message: "The sound could not be saved for speech recognition: \(error.localizedDescription)")
    }
}

/// Passes on how far a stage is once for each percent. Reading the sound and recognizing speech
/// each say so thousands of times, and all of that would otherwise land on the main thread.
final class StudioCaptionPercentReports: @unchecked Sendable {
    private let lock = NSLock()
    private let stage: StudioCaptionProgress.Stage
    private let progress: @Sendable (StudioCaptionProgress) -> Void
    private var lastPercent = 0

    init(stage: StudioCaptionProgress.Stage, _ progress: @escaping @Sendable (StudioCaptionProgress) -> Void) {
        self.stage = stage
        self.progress = progress
    }

    func report(_ fraction: Double) {
        guard fraction.isFinite else { return }
        let percent = Int(min(1, max(0, fraction)) * 100)
        lock.lock()
        let isNews = percent > lastPercent
        if isNews {
            lastPercent = percent
        }
        lock.unlock()
        if isNews {
            progress(StudioCaptionProgress(stage: stage, fraction: Double(percent) / 100))
        }
    }

    func report(finalizedThrough time: CMTime, duration: Double) {
        guard time.isNumeric, duration.isFinite, duration > 0 else { return }
        report(time.seconds / duration)
    }
}

/// Ends a wait for a download with whichever comes first: the download, or being cancelled.
final class StudioCaptionWait: @unchecked Sendable {
    private let lock = NSLock()
    private var continuation: CheckedContinuation<Void, Error>?
    private var outcome: Result<Void, Error>?

    func begin(_ continuation: CheckedContinuation<Void, Error>) {
        lock.lock()
        if let outcome {
            lock.unlock()
            continuation.resume(with: outcome)
            return
        }
        self.continuation = continuation
        lock.unlock()
    }

    func finish(_ result: Result<Void, Error>) {
        lock.lock()
        guard outcome == nil else {
            lock.unlock()
            return
        }
        outcome = result
        let waiting = continuation
        continuation = nil
        lock.unlock()
        waiting?.resume(with: result)
    }
}

/// What the speech recognition built into macOS can do on this Mac. It is what makes captions, on
/// macOS 26 and later. Apple says whether a Mac has it depends on the hardware too, without listing
/// which. A Mac without it can do everything else with captions.
enum StudioAppleSpeech {
    /// What agents call it, in the place of the Whisper models Windows has.
    static let modelID = "AppleSpeech"

    static let isAvailable: Bool = {
        guard #available(macOS 26.0, *) else { return false }
        return SpeechTranscriber.isAvailable
    }()

    /// The languages it can listen for, by name. Empty on a Mac without it.
    static func languages() async -> [StudioCaptionLanguage] {
        guard #available(macOS 26.0, *), SpeechTranscriber.isAvailable else { return [] }
        let installed = Set(await SpeechTranscriber.installedLocales.map { $0.identifier(.bcp47) })
        return await SpeechTranscriber.supportedLocales
            .map { locale in
                let id = locale.identifier(.bcp47)
                return StudioCaptionLanguage(
                    id: id,
                    name: Locale.current.localizedString(forIdentifier: locale.identifier) ?? id,
                    isInstalled: installed.contains(id)
                )
            }
            .sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    /// The language it would listen for when asked for `id`, or for the system's with nil. It says
    /// nil when it cannot. Asked on a Mac without it, the system answers as if it could, so
    /// that is checked first.
    static func language(equivalentTo id: String?) async -> String? {
        guard #available(macOS 26.0, *), SpeechTranscriber.isAvailable else { return nil }
        let wanted = id.map { Locale(identifier: $0) } ?? Locale.current
        return await SpeechTranscriber.supportedLocale(equivalentTo: wanted)?.identifier(.bcp47)
    }
}

/// Turns what SpeechAnalyzer's modules report into stretches of speech. Pure, so that what they
/// look like, as read from a real run, can be tested without a model.
@available(macOS 26.0, *)
enum StudioAppleSpeechResults {
    /// A real result's runs look like `I `, `believe `, and `out of `: each has its own time, it
    /// ends with its space, and it can be more than one word. A run with no time cannot be a word
    /// of its own, so it joins the one before it, and so does punctuation with no space before it.
    /// Words in languages without spaces stay apart, so that a long result can be broken up.
    static func segment(text: AttributedString, range: CMTimeRange) -> StudioTranscriptSegment? {
        let whole = String(text.characters)
        guard whole.contains(where: { !$0.isWhitespace }) else { return nil }

        var words: [StudioCaptionWord] = []
        var afterSpace = true
        for run in text.runs {
            let piece = String(text[run.range].characters)
            guard let first = piece.first else { continue }
            let joinsLast = !words.isEmpty && !afterSpace && !first.isWhitespace && !first.isLetter && !first.isNumber
            let time = run.audioTimeRange
            if joinsLast || (time == nil && !words.isEmpty) {
                words[words.count - 1].text += piece
                if let time, time.end.isNumeric {
                    words[words.count - 1].end = max(words[words.count - 1].end, time.end.seconds)
                }
            } else if let time, time.start.isNumeric, time.end.isNumeric {
                words.append(StudioCaptionWord(start: time.start.seconds, end: time.end.seconds, text: piece))
            } else if !piece.allSatisfy(\.isWhitespace) {
                // Speech before anything has a time: there are no words to be had here.
                words = []
                break
            }
            afterSpace = piece.last?.isWhitespace == true
        }

        return StudioTranscriptSegment(
            start: range.start.seconds,
            end: range.end.seconds,
            text: whole,
            words: words
        )
    }
}

/// Listens to a recording with a SpeechAnalyzer module. Apart from the module, so that the same
/// steps can be run with another one on a machine where `SpeechTranscriber` is not available.
@available(macOS 26.0, *)
enum StudioSpeechAnalysis {
    /// - Parameter sound: A file as `StudioCaptionSound.writeTemporaryFile` writes it.
    static func segments<Results: AsyncSequence & Sendable>(
        module: any SpeechModule,
        results: Results,
        text: @escaping @Sendable (Results.Element) -> AttributedString,
        locale: Locale,
        sound: URL,
        allowLanguageDownload: Bool,
        progress: @escaping @Sendable (StudioCaptionProgress) -> Void
    ) async throws -> [StudioTranscriptSegment] where Results.Element: SpeechModuleResult {
        try await install(module, locale: locale, allowLanguageDownload: allowLanguageDownload, progress: progress)
        try Task.checkCancellation()

        let reports = StudioCaptionPercentReports(stage: .recognizingSpeech, progress)
        let analyzer = SpeechAnalyzer(modules: [module])
        let collecting = Task { () -> [StudioTranscriptSegment] in
            var segments: [StudioTranscriptSegment] = []
            for try await result in results {
                if result.isFinal, let segment = StudioAppleSpeechResults.segment(text: text(result), range: result.range) {
                    segments.append(segment)
                }
            }
            return segments
        }

        return try await withTaskCancellationHandler {
            do {
                // SpeechAnalyzer converts what it reads from a file, but not what it is handed
                // as buffers, and the helper for those needs macOS 27.
                let file = try AVAudioFile(forReading: sound)
                defer { file.close() }
                let soundDuration = Double(file.length) / file.processingFormat.sampleRate
                await analyzer.setVolatileRangeChangedHandler { range, changedStart, _ in
                    // The end is queued input, not completed work. The start advances as audio
                    // is finalized, including silence that produces no transcript results.
                    if changedStart {
                        reports.report(finalizedThrough: range.start, duration: soundDuration)
                    }
                }
                progress(StudioCaptionProgress(stage: .preparingSpeech))
                try await analyzer.prepareToAnalyze(in: file.processingFormat)
                try Task.checkCancellation()
                progress(StudioCaptionProgress(stage: .recognizingSpeech))
                if let last = try await analyzer.analyzeSequence(from: file) {
                    try Task.checkCancellation()
                    try await analyzer.finalizeAndFinish(through: last)
                } else {
                    await analyzer.cancelAndFinishNow()
                }
                return try await collecting.value
            } catch {
                await analyzer.cancelAndFinishNow()
                collecting.cancel()
                if Task.isCancelled {
                    throw CancellationError()
                }
                throw error
            }
        } onCancel: {
            Task { await analyzer.cancelAndFinishNow() }
        }
    }

    /// Has macOS get what the module needs. macOS keeps it and shares it between apps, so a language
    /// is usually only downloaded once, and it takes care of the download itself. That cannot be
    /// asked to stop, so cancelling ends the wait and leaves it to finish.
    private static func install(
        _ module: any SpeechModule,
        locale: Locale,
        allowLanguageDownload: Bool,
        progress: @escaping @Sendable (StudioCaptionProgress) -> Void
    ) async throws {
        guard await AssetInventory.status(forModules: [module]) != .installed else { return }
        try Task.checkCancellation()
        guard allowLanguageDownload else {
            throw StudioCaptionGenerationError(message: "This language isn't installed. Choose Download and Generate to install it.")
        }

        let reserved = await AssetInventory.reservedLocales
        try Task.checkCancellation()
        if let release = StudioCaptionLanguages.reservationToRelease(
            reserved: reserved.map { $0.identifier(.bcp47) },
            wanted: locale.identifier(.bcp47),
            maximum: AssetInventory.maximumReservedLocales
        ), let other = reserved.first(where: { $0.identifier(.bcp47) == release }) {
            await AssetInventory.release(reservedLocale: other)
        }

        guard let request = try await AssetInventory.assetInstallationRequest(supporting: [module]) else { return }
        try Task.checkCancellation()
        progress(StudioCaptionProgress(stage: .downloadingLanguage, fraction: 0))
        let reports = StudioCaptionPercentReports(stage: .downloadingLanguage, progress)
        let watching = request.progress.observe(\.fractionCompleted) { measure, _ in
            reports.report(measure.fractionCompleted)
        }
        defer { watching.invalidate() }

        let wait = StudioCaptionWait()
        let installing = StudioInstallRequest(request: request)
        try await withTaskCancellationHandler {
            try Task.checkCancellation()
            try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
                wait.begin(continuation)
                Task.detached {
                    do {
                        try await installing.request.downloadAndInstall()
                        wait.finish(.success(()))
                    } catch {
                        wait.finish(.failure(error))
                    }
                }
            }
        } onCancel: {
            wait.finish(.failure(CancellationError()))
        }
    }
}

/// Lets an install request go to the task that waits for it. Nothing else uses it meanwhile.
@available(macOS 26.0, *)
private struct StudioInstallRequest: @unchecked Sendable {
    let request: AssetInstallationRequest
}

/// Makes captions with the speech recognition built into macOS, on this Mac. Sound never leaves it.
struct StudioAppleSpeechCaptionGenerator: StudioCaptionGenerating {
    struct Recognizer: Sendable {
        let language: String?
        let listen: @Sendable (URL, @escaping StudioCaptionProgressHandler) async throws -> [StudioTranscriptSegment]
    }

    /// Check availability before reading any media. Don't request assets until there's sound.
    var recognizer: @Sendable (String?, Bool) async throws -> Recognizer = { language, allowLanguageDownload in
        guard #available(macOS 26.0, *), SpeechTranscriber.isAvailable else {
            throw StudioCaptionGenerationError(message: StudioCaptionText.needsNewerMac)
        }

        let wanted = language.map { Locale(identifier: $0) } ?? Locale.current
        guard let locale = await SpeechTranscriber.supportedLocale(equivalentTo: wanted) else {
            let name = Locale.current.localizedString(forIdentifier: wanted.identifier) ?? wanted.identifier
            throw StudioCaptionGenerationError(message: "Apple Speech cannot listen for \(name) on this Mac. Choose another language.")
        }
        return Recognizer(language: locale.identifier(.bcp47)) { sound, progress in
            let transcriber = SpeechTranscriber(
                locale: locale,
                transcriptionOptions: [],
                reportingOptions: [],
                attributeOptions: [.audioTimeRange]
            )
            return try await StudioSpeechAnalysis.segments(
                module: transcriber,
                results: transcriber.results,
                text: { $0.text },
                locale: locale,
                sound: sound,
                allowLanguageDownload: allowLanguageDownload,
                progress: progress
            )
        }
    }

    func generate(
        project: StudioProject, paths: StudioProjectPaths, language: String?,
        progress: @escaping StudioCaptionProgressHandler
    ) async throws -> StudioGeneratedCaptions {
        try await transcribe(language: language, allowLanguageDownload: true, progress: progress) { reading in
            let url = try await StudioCaptionSound.writeTemporaryFile(from: paths.screenURL, project: project, progress: reading)
            return (url, project.sources.screen.duration)
        }
    }

    func generateFinished(
        project: StudioProject, paths: StudioProjectPaths, language: String?,
        progress: @escaping StudioCaptionProgressHandler
    ) async throws -> StudioGeneratedCaptions {
        try await generateFinished(project: project, paths: paths, language: language, allowLanguageDownload: false, progress: progress)
    }

    func generateFinished(
        project: StudioProject, paths: StudioProjectPaths, language: String?, allowLanguageDownload: Bool,
        progress: @escaping StudioCaptionProgressHandler
    ) async throws -> StudioGeneratedCaptions {
        try await transcribe(language: language, allowLanguageDownload: allowLanguageDownload && language != nil, progress: progress) { reading in
            try await StudioCaptionSound.writeFinishedFile(project: project, paths: paths, progress: reading)
        }
    }

    private func transcribe(
        language: String?, allowLanguageDownload: Bool, progress: @escaping StudioCaptionProgressHandler,
        read: (@Sendable (Double) -> Void) async throws -> (url: URL, duration: Double)
    ) async throws -> StudioGeneratedCaptions {
        try Task.checkCancellation()
        let speech: Recognizer
        let input: (url: URL, duration: Double)
        do {
            speech = try await recognizer(language, allowLanguageDownload)
            let reading = StudioCaptionPercentReports(stage: .readingSound, progress)
            input = try await read { reading.report($0) }
        } catch {
            try Task.checkCancellation()
            throw error
        }
        defer { try? FileManager.default.removeItem(at: input.url) }
        try Task.checkCancellation()

        let segments: [StudioTranscriptSegment]
        do {
            segments = try await speech.listen(input.url, progress)
        } catch {
            try Task.checkCancellation()
            if error is CancellationError || error is StudioCaptionGenerationError { throw error }
            throw StudioCaptionGenerationError(message: "The speech could not be recognized: \(error.localizedDescription)")
        }

        try Task.checkCancellation()
        progress(StudioCaptionProgress(stage: .creatingCaptions))
        let cues = StudioCaptionTranscript.cues(from: segments, sourceDuration: input.duration)
        guard !cues.isEmpty else {
            throw StudioCaptionGenerationError.noSpeech
        }
        let fixed = StudioCaptionQuality.fix(cues, sourceDuration: input.duration).cues
        try Task.checkCancellation()
        return StudioGeneratedCaptions(language: speech.language, cues: fixed)
    }
}
