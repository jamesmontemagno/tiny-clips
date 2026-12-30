import AppKit
import SwiftUI

@MainActor
final class GifTrimmerViewModel: ObservableObject {
    typealias PlaybackScheduler = (TimeInterval, @escaping @MainActor () -> Void) -> () -> Void
    static let speedOptions: [Double] = [0.5, 0.75, 1.0, 1.1, 1.25, 1.5, 2.0]
    static let presets = [1, 2, 5, 10]

    let source: GifEditorSource
    /// Confirms Copy Frame, a menu item with no button to flip, with a toast over the preview.
    let copyFeedback = CopyFeedback()
    // An immediately saved take still previews in-memory frames, but has an original on disk.
    private let sourceURL: URL?
    private let sourceReader: GifFrameReader
    private var fittedReader: GifFrameReader?
    private let schedulePlayback: PlaybackScheduler
    private var cancelPlayback: (() -> Void)?
    private var playbackGeneration = 0
    private var playingJoinHead = false
    private(set) var previewTask: Task<Void, Never>?
    private var measurementGeneration = 0
    private(set) var measurementTask: Task<Void, Never>?
    private var saveTask: Task<URL, Error>?
    private var releaseTask: Task<Void, Never>?
    private var closed = false
    private var restoreFitted = false
    private var previewedWinner = false

    @Published private(set) var edit: GifEdit
    @Published private(set) var instant = 0
    @Published private(set) var currentFrameCGImage: CGImage?
    @Published private(set) var isPlaying = false
    @Published private(set) var isPreviewingJoin = false
    @Published private(set) var isCropping = false
    @Published private(set) var showingFitted = false
    @Published private(set) var isMeasuring = false
    @Published private(set) var winner: GifExport?
    @Published private(set) var smallest: Int?
    @Published private(set) var fitError: String?
    @Published private(set) var previewError: String?
    @Published var saveError: String?
    @Published var isSaving = false
    @Published var draft: CGRect?
    @Published var trimStartFrame = 0 {
        didSet { if oldValue != trimStartFrame { changed(seek: trimStartFrame) } }
    }
    @Published var trimEndFrame: Int {
        didSet { if oldValue != trimEndFrame { changed(seek: trimEndFrame) } }
    }
    @Published var speed = 1.0 {
        didSet { if oldValue != speed { changed(seek: currentFrameIndex) } }
    }
    @Published var finalHold = 0 {
        didSet { if oldValue != finalHold { changed(seek: currentFrameIndex) } }
    }
    @Published var preset = 0 {
        didSet { if oldValue != preset { measure() } }
    }
    @Published var customAmount = "5" {
        didSet { if oldValue != customAmount, preset == -1 { measure() } }
    }
    @Published var megabytes = true {
        didSet { if oldValue != megabytes, preset == -1 { measure() } }
    }
    @Published var priority = GifFitPriority.sharpText {
        didSet { if oldValue != priority, preset != 0 { measure() } }
    }

    var totalFrames: Int { source.count }
    var activeSamples: [GifSample] { showingFitted ? winner?.samples ?? edit.samples : edit.samples }
    var previewIndex: Int { GifSample.index(at: instant, in: activeSamples) }
    var currentFrameIndex: Int { edit.samples[GifSample.index(at: instant, in: edit.samples)].sourceIndex }
    var trimmedDurationSeconds: Double { Double(edit.duration) / 100 }
    var currentDurationSeconds: Double {
        source.delays.prefix(edit.range.lowerBound).reduce(0.0) { $0 + max(0.01, $1 / speed) } + Double(instant) / 100
    }
    var hasUnsavedChanges: Bool { !edit.isOriginal || preset != 0 }
    var canSave: Bool {
        !closed && !isSaving && !isCropping && (preset == 0 || (winner != nil && previewedWinner))
    }
    var saveTitle: String {
        if preset != 0 { return L10n.text("TrimSaveFitted") }
        return sourceURL == nil ? L10n.text("TrimSaveGif") : L10n.text("TrimSaveCopy")
    }
    var limit: GifFitLimit? {
        if preset == 0 { return nil }
        let bytes = preset < 0 ? GifFitLimit.parse(customAmount, megabytes: megabytes) ?? 0 : preset * 1_000_000
        return GifFitLimit(bytes: bytes, priority: priority)
    }
    var limitLabel: String {
        if preset == 0 { return L10n.text("TrimOff") }
        if preset > 0 { return L10n.format("TrimUnderMB", preset) }
        if limit?.bytes == 0 { return L10n.text("TrimCustomLimit") }
        return L10n.format("TrimUnderAmount", customAmount, megabytes ? "MB" : "KB")
    }
    var selectionSummary: String {
        totalFrames == 1 ? L10n.text("TrimOneSourceFrame") : L10n.format("TrimSourceFrames", edit.samples.count, totalFrames)
    }
    var outputSummary: String {
        if let winner {
            let frames = L10n.count("TrimFrames", winner.samples.count)
            return "\(L10n.text("TrimFitted")) · \(winner.file.width) × \(winner.file.height) · \(frames) · \(durationLabel)"
        }
        return "\(preset == 0 ? "GIF" : L10n.text("TrimEdited")) · \(Int(edit.size.width)) × \(Int(edit.size.height)) · \(durationLabel)"
    }
    var status: String { statusMessage(includingBytes: false) }
    var statusDetail: String { statusMessage(includingBytes: true) }

    private func statusMessage(includingBytes: Bool) -> String {
        if let bytes = winner?.byteCount ?? smallest, let limit {
            let size = Self.fileSizeStatus(bytes, limit: limit.bytes, includingBytes: includingBytes)
            if let error = saveError ?? previewError { return "\(size)\n\(error)" }
            if winner != nil, !previewedWinner, !showingFitted { return "\(size) · \(L10n.text("TrimCheckFitted"))" }
            return size
        }
        if let error = saveError ?? previewError ?? fitError { return error }
        if isMeasuring { return L10n.text("TrimMeasuring") }
        if preset != 0 { return L10n.text("TrimCanceled") }
        guard source.isVideo else { return "" }
        return source.origin == .studio ? L10n.text("TrimSaveReturnStudio") : L10n.text("TrimSaveReturnVideo")
    }

    static func fileSizeStatus(_ bytes: Int, limit: Int, includingBytes: Bool = false) -> String {
        func size(_ count: Int, cap: Int? = nil) -> String {
            if count < 1_000 { return L10n.count("TrimBytes", count) }
            let mb = count >= 1_000_000
            let amount = Decimal(count) / Decimal(mb ? 1_000_000 : 1_000)
            // Within half a rounding step, keep enough digits to show which side of the limit we're on.
            let nearLimit = cap.map { abs(count - $0) <= (mb ? 5_000 : 50) } ?? false
            let digits = nearLimit ? 6 : (mb ? 2 : 1)
            let value = amount.formatted(.number.precision(.fractionLength(0...digits)))
            let label = "\(value) \(mb ? "MB" : "KB")"
            return includingBytes ? L10n.format("TrimByteDetails", label, count.formatted()) : label
        }

        let label = size(bytes, cap: limit)
        if bytes < limit { return L10n.format("TrimSize", label) }
        return bytes == limit
            ? L10n.format("TrimAtLimit", label)
            : L10n.format("TrimOverLimit", label, size(bytes - limit))
    }

    var durationLabel: String { String(format: "%.2f s", trimmedDurationSeconds) }

    convenience init(gifData: GifCaptureData, schedulePlayback: PlaybackScheduler? = nil) {
        self.init(source: GifEditorSource(capture: gifData), sourceURL: nil, schedulePlayback: schedulePlayback)
    }

    init(source: GifEditorSource, sourceURL: URL?, schedulePlayback: PlaybackScheduler? = nil) {
        self.source = source
        self.sourceURL = sourceURL
        sourceReader = source.reader()
        self.schedulePlayback = schedulePlayback ?? Self.scheduleTimer
        trimEndFrame = source.count - 1
        edit = GifEdit(source: source, range: 0...(source.count - 1), speed: 1, crop: nil)
        display()
    }

    private static func scheduleTimer(after delay: TimeInterval, action: @escaping @MainActor () -> Void) -> () -> Void {
        let timer = Timer.scheduledTimer(withTimeInterval: delay, repeats: false) { _ in
            DispatchQueue.main.async { action() }
        }
        return { timer.invalidate() }
    }

    private func changed(seek index: Int, crop: CGRect? = nil, applyingCrop: Bool = false) {
        if isPreviewingJoin { stopPlayback() }
        let range = trimStartFrame...trimEndFrame
        edit = GifEdit(source: source, range: range, speed: speed, crop: applyingCrop ? crop : edit.crop,
                       finalHold: finalHold)
        instant = edit.samples[min(max(index - trimStartFrame, 0), edit.samples.count - 1)].start
        measure()
    }

    func startCrop() {
        stopPlayback()
        restoreFitted = showingFitted
        showingFitted = false
        draft = edit.crop
        isCropping = true
        display()
    }

    func finishCrop(apply: Bool) {
        guard isCropping else { return }
        isCropping = false
        let crop = draft == source.canvas ? nil : draft
        draft = nil
        if apply, crop != edit.crop {
            changed(seek: currentFrameIndex, crop: crop, applyingCrop: true)
        } else {
            selectPreview(fitted: restoreFitted)
        }
    }

    func selectPreview(fitted: Bool) {
        showingFitted = fitted && winner != nil
        display()
    }

    func seekTo(frame: Int) {
        if isPreviewingJoin { stopPlayback() }
        instant = edit.samples[min(max(frame - trimStartFrame, 0), edit.samples.count - 1)].start
        display()
    }

    func stepFrame(by offset: Int) {
        stopPlayback()
        instant = activeSamples[min(max(previewIndex + offset, 0), activeSamples.count - 1)].start
        display()
    }

    func togglePlayback() {
        if isPlaying {
            stopPlayback()
        } else {
            instant = 0
            isPlaying = true
            display()
        }
    }

    func stopPlayback() {
        isPlaying = false
        if isPreviewingJoin { isPreviewingJoin = false }
        playingJoinHead = false
        cancelPlayback?()
        cancelPlayback = nil
        playbackGeneration += 1
        if previewTask != nil, !closed { display() }
    }

    func toggleJoinPreview() {
        if isPreviewingJoin {
            stopPlayback()
            return
        }
        instant = edit.joinTailStart
        isPreviewingJoin = true
        isPlaying = true
        display()
    }

    func display() {
        guard !closed else { return }
        cancelPlayback?()
        cancelPlayback = nil
        playbackGeneration += 1
        let generation = playbackGeneration
        previewTask?.cancel()
        previewTask = nil
        previewError = nil
        let index = previewIndex
        let sample = activeSamples[index]
        let reader = showingFitted ? fittedReader : nil
        let full = isCropping
        let edit = self.edit
        if reader == nil, let capture = source.capture, full || (edit.crop == nil && edit.size == source.canvas.size) {
            displayed(capture.frames[sample.sourceIndex], generation: generation)
            return
        }
        if !isPlaying { currentFrameCGImage = nil }
        let sourceReader = self.sourceReader
        previewTask = Task.detached(priority: .userInitiated) { [weak self] in
            do {
                let image: CGImage
                if let reader { image = try reader.read(index) }
                else if full { image = try sourceReader.read(sample.sourceIndex) }
                else { image = try edit.image(at: sample.sourceIndex, reader: sourceReader, size: edit.size) }
                try Task.checkCancellation()
                await self?.displayed(image, generation: generation)
            } catch {
                if !Task.isCancelled { await self?.previewFailed(error.localizedDescription, generation: generation) }
            }
        }
    }

    private func previewFailed(_ message: String, generation: Int) {
        guard !closed, playbackGeneration == generation else { return }
        previewTask = nil
        stopPlayback()
        currentFrameCGImage = nil
        previewError = "Could not preview this frame: \(message)"
    }

    private func displayed(_ image: CGImage, generation: Int) {
        guard !closed, playbackGeneration == generation else { return }
        previewTask = nil
        if showingFitted { previewedWinner = true }
        currentFrameCGImage = image
        guard isPlaying else { return }
        let index = previewIndex
        let sample = activeSamples[index]
        let frameEnd = sample.start + sample.duration
        let end = playingJoinHead ? min(frameEnd, edit.joinHeadEnd) : frameEnd
        let delay = Double(end - instant) / 100
        cancelPlayback = schedulePlayback(delay) { [weak self] in
            guard let self, self.isPlaying, self.playbackGeneration == generation else { return }
            if self.playingJoinHead && end == self.edit.joinHeadEnd {
                self.stopPlayback()
                return
            }
            if index + 1 == self.activeSamples.count {
                self.instant = 0
                self.playingJoinHead = self.isPreviewingJoin
            } else {
                self.instant = end
            }
            self.display()
        }
    }

    func cancelMeasurement() {
        measurementGeneration += 1
        measurementTask?.cancel()
        isMeasuring = false
    }

    func measure() {
        guard !closed else { return }
        cancelMeasurement()
        saveError = nil
        fitError = nil
        smallest = nil
        winner = nil
        fittedReader = nil
        previewedWinner = false
        showingFitted = false
        display()
        guard let limit else { return }
        guard limit.bytes > 0 else {
            fitError = GifEditorError.invalidLimit.localizedDescription
            return
        }
        isMeasuring = true
        let edit = self.edit
        let previous = measurementTask
        let generation = measurementGeneration
        // Do not overlap two native finalizations even if a canceled one takes time to drain.
        measurementTask = Task.detached(priority: .utility) { [weak self] in
            await previous?.value
            do {
                try await Task.sleep(for: .milliseconds(300))
                let result = try GifFitter.measure(edit, limit: limit)
                try Task.checkCancellation()
                await self?.measured(.success(result), generation: generation)
            } catch {
                if !Task.isCancelled { await self?.measured(.failure(error), generation: generation) }
            }
        }
    }

    private func measured(_ result: Result<GifFitResult, Error>, generation: Int) {
        guard !closed, generation == measurementGeneration else { return }
        isMeasuring = false
        switch result {
        case .failure(let error):
            fitError = L10n.format("TrimMeasureError", error.localizedDescription)
        case .success(.missed(let smallest)):
            self.smallest = smallest
        case .success(.winner(let output)):
            winner = output
            fittedReader = GifFrameReader(file: output.file)
            if isCropping { restoreFitted = true }
            else { selectPreview(fitted: true) }
        }
    }

    static func trimmedCopyURL(for url: URL) -> URL {
        let stem = url.deletingPathExtension().lastPathComponent
        return url.deletingLastPathComponent().appendingPathComponent(stem + " (trimmed).gif")
    }

    private func destination(for outputURL: URL) -> URL {
        if preset != 0 {
            let stem = (sourceURL ?? outputURL).deletingPathExtension().lastPathComponent
            return outputURL.deletingLastPathComponent().appendingPathComponent(stem + " (fitted).gif")
        }
        if sourceURL?.standardizedFileURL == outputURL.standardizedFileURL {
            return Self.trimmedCopyURL(for: outputURL)
        }
        return outputURL
    }

    func save(to outputURL: URL) async throws -> URL {
        guard canSave else { throw GifEditorError.invalidOutput }
        try Task.checkCancellation()
        isSaving = true
        defer { isSaving = false }
        saveError = nil
        stopPlayback()
        let edit = self.edit
        let approved = winner
        let target = destination(for: outputURL)
        let task = Task.detached(priority: .userInitiated) {
            let output = try approved ?? GifFitter.trim(edit)
            return try output.saveCopy(to: target)
        }
        saveTask = task
        defer { saveTask = nil }
        return try await withTaskCancellationHandler { try await task.value } onCancel: { task.cancel() }
    }

    @discardableResult
    func close() -> Task<Void, Never>? {
        guard !closed else { return releaseTask }
        closed = true
        cancelMeasurement()
        stopPlayback()
        previewTask?.cancel()
        guard source.isVideo else { return nil }
        let preview = previewTask
        let measurement = measurementTask
        let save = saveTask
        save?.cancel()
        let source = self.source
        releaseTask = Task.detached {
            await preview?.value
            await measurement?.value
            _ = await save?.result
            source.close()
        }
        return releaseTask
    }
}
