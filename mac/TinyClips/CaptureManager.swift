import SwiftUI
import ScreenCaptureKit
import AVFoundation
import Combine
import Darwin
import Vision

enum PrecisionBarcode {
    static func read(from image: CGImage) throws -> [String] {
        let request = VNDetectBarcodesRequest()
        try VNImageRequestHandler(cgImage: image).perform([request])
        var seen = Set<String>()
        return (request.results ?? []).compactMap(\.payloadStringValue)
            .filter { !$0.isEmpty && seen.insert($0).inserted }
    }

    static func webLink(in text: String) -> URL? {
        guard let url = URL(string: text), let scheme = url.scheme?.lowercased(),
              scheme == "http" || scheme == "https", let host = url.host, !host.isEmpty,
              url.user == nil, url.password == nil else { return nil }
        return url
    }
}

struct ScreenshotOutputPolicy: Equatable {
    enum Destination: Equatable {
        case saved
        case temporary
    }

    let saveToDisk: Bool
    let copyToClipboard: Bool
    let openEditor: Bool

    init(saveToDisk: Bool, copyToClipboard: Bool, openEditor: Bool) {
        self.saveToDisk = saveToDisk
        self.copyToClipboard = copyToClipboard
        self.openEditor = openEditor
    }

    init(settings: CaptureSettings) {
        self.init(
            saveToDisk: settings.screenshotOutputIsEnabled(.saveToDisk),
            copyToClipboard: settings.screenshotOutputIsEnabled(.copyToClipboard),
            openEditor: settings.screenshotOutputIsEnabled(.openEditor)
        )
    }

    var destination: Destination? {
        guard saveToDisk || copyToClipboard || openEditor else { return nil }
        return saveToDisk ? .saved : .temporary
    }
}

enum ScreenshotOutputPolicyError: LocalizedError {
    case noOutput

    var errorDescription: String? {
        switch self {
        case .noOutput:
            return L10n.text("CaptureFeedbackNoOutput")
        }
    }
}

enum ScreenshotCopyRecoveryResult {
    case available
    case retained
    case discarded
}

enum ScreenshotOutputRouter {
    static func deliver(
        policy: ScreenshotOutputPolicy,
        recordSaved: () -> Void,
        copy: () -> Bool,
        recoverCopy: () -> ScreenshotCopyRecoveryResult,
        openEditor: () -> Bool,
        releaseTemporary: () -> Void,
        outputSucceeded: () -> Void = {},
        previewWithoutEditor: () -> Void = {}
    ) throws -> Bool {
        guard policy.destination != nil else { throw ScreenshotOutputPolicyError.noOutput }
        var hasFileOutput = policy.saveToDisk
        if policy.saveToDisk {
            recordSaved()
            outputSucceeded()
        }
        if policy.copyToClipboard {
            if copy() {
                hasFileOutput = true
                outputSucceeded()
            } else {
                switch recoverCopy() {
                case .available:
                    hasFileOutput = true
                    outputSucceeded()
                case .retained:
                    if !policy.openEditor { return false }
                case .discarded:
                    return false
                }
            }
        }
        if policy.openEditor {
            return openEditor()
        }
        if hasFileOutput { previewWithoutEditor() }
        releaseTemporary()
        return false
    }
}

enum ScreenshotMemoryRecoveryAction {
    case retry
    case copy
    case saveAs
    case discard
    case showAgain
}

enum ScreenshotMemoryRecoveryResult<Source> {
    case useSource(Source, copied: Bool, saved: Bool)
    case finished
}

enum ScreenshotMemoryRecovery {
    static func recover<Source>(
        initialError: Error,
        requiresSave: Bool,
        requiresEditor: Bool,
        choose: (_ error: String, _ copied: Bool) -> ScreenshotMemoryRecoveryAction,
        retry: () throws -> Source,
        copy: () -> Bool,
        saveAs: () -> Source?
    ) -> ScreenshotMemoryRecoveryResult<Source> {
        var error = initialError.localizedDescription
        var copied = false
        while true {
            switch choose(error, copied) {
            case .retry:
                do {
                    return .useSource(try retry(), copied: copied, saved: false)
                } catch let retryError {
                    error = retryError.localizedDescription
                }
            case .copy:
                if copy() {
                    copied = true
                    if !requiresSave && !requiresEditor { return .finished }
                } else {
                    error = L10n.text("NoticeCopyScreenshotFailed")
                }
            case .saveAs:
                if let source = saveAs() {
                    return .useSource(source, copied: copied, saved: true)
                }
            case .discard:
                return .finished
            case .showAgain:
                break
            }
        }
    }
}

enum ScreenshotUnavailableSourceRecovery {
    static func ifMissing<Source>(
        sourceExists: Bool,
        saveToDisk: Bool,
        recover: () -> ScreenshotMemoryRecoveryResult<Source>,
        recordSavedRetry: (Source) -> Void
    ) -> ScreenshotMemoryRecoveryResult<Source>? {
        guard !sourceExists else { return nil }
        let result = recover()
        if case let .useSource(source, _, saved) = result, saveToDisk, !saved {
            recordSavedRetry(source)
        }
        return result
    }
}

struct ScreenshotCaptureRequest {
    let policy: ScreenshotOutputPolicy
    let encoding: ScreenshotEncodingOptions
    let temporaryFile: ScreenshotTemporaryFileLease?
    let temporaryRoot: URL

    init(
        settings: CaptureSettings,
        temporaryRoot: URL = TinyClipsTemporaryFiles.directoryURL
    ) throws {
        let policy = ScreenshotOutputPolicy(settings: settings)
        guard let destination = policy.destination else { throw ScreenshotOutputPolicyError.noOutput }
        let encoding = ScreenshotEncodingOptions(settings: settings)
        self.policy = policy
        self.encoding = encoding
        self.temporaryRoot = temporaryRoot
        switch destination {
        case .saved:
            temporaryFile = nil
        case .temporary:
            temporaryFile = try TinyClipsTemporaryFiles.makeScreenshotLease(
                fileExtension: encoding.format.rawValue,
                root: temporaryRoot
            )
        }
    }
}

@MainActor
final class ScreenshotOutputSuccess {
    private(set) var recorded = false
    private let record: () -> Void

    init(record: @escaping () -> Void) {
        self.record = record
    }

    func recordOnce() {
        guard !recorded else { return }
        recorded = true
        record()
    }
}

@MainActor
final class ScreenshotRecoveryFrame {
    var image: CGImage?
    let scaleFactor: CGFloat
    let displayID: CGDirectDisplayID?
    let request: ScreenshotCaptureRequest
    var previewPresented = false
    let outputSuccess = ScreenshotOutputSuccess {
        CaptureAnalyticsStore.shared.recordCapture(.screenshot)
    }

    init(image: CGImage, scaleFactor: CGFloat, displayID: CGDirectDisplayID? = nil, request: ScreenshotCaptureRequest) {
        self.image = image
        self.scaleFactor = scaleFactor
        self.displayID = displayID
        self.request = request
    }
}

enum ScreenshotTemporaryFileError: LocalizedError {
    case unsafeDirectory
    case invalidExtension
    case missingImage

    var errorDescription: String? {
        switch self {
        case .unsafeDirectory:
            return L10n.text("CaptureFeedbackTemporaryFolder")
        case .invalidExtension:
            return L10n.text("CaptureFeedbackTemporaryFormat")
        case .missingImage:
            return L10n.text("CaptureFeedbackTemporaryMissing")
        }
    }
}

final class ScreenshotTemporaryFileLease: @unchecked Sendable {
    let url: URL
    private let lock = NSLock()
    private var isActive = true
    private var isRetained = false

    fileprivate init(url: URL) {
        self.url = url
    }

    func keepForRecovery() throws {
        lock.lock()
        defer { lock.unlock() }
        guard isActive || isRetained,
              FileManager.default.fileExists(atPath: url.path) else {
            throw ScreenshotTemporaryFileError.missingImage
        }
        TinyClipsTemporaryFiles.retainScreenshot(url)
        isActive = false
        isRetained = true
    }

    func discard() {
        lock.lock()
        defer { lock.unlock() }
        guard isActive else { return }
        do {
            try TinyClipsTemporaryFiles.releaseScreenshot(url)
        } catch {
            TinyClipsTemporaryFiles.retainScreenshot(url)
            NSLog("Could not remove temporary screenshot \(url.path): \(error.localizedDescription)")
            isRetained = true
        }
        isActive = false
    }

    func discardExplicitly() throws {
        lock.lock()
        defer { lock.unlock() }
        guard isActive || isRetained else { return }
        try TinyClipsTemporaryFiles.releaseScreenshot(url)
        isActive = false
        isRetained = false
    }

    deinit {
        discard()
    }
}

final class TemporaryEditorFileProtection: @unchecked Sendable {
    private let path: String
    private let lock = NSLock()
    private var isActive = true

    fileprivate init(path: String) {
        self.path = path
    }

    func release() {
        lock.lock()
        let shouldRelease = isActive
        isActive = false
        lock.unlock()
        if shouldRelease {
            TinyClipsTemporaryFiles.releaseEditorProtection(path)
        }
    }

    deinit {
        release()
    }
}

enum TinyClipsTemporaryFiles {
    private static let filenamePrefix = AppChannel.current.temporaryPrefix
    private final class Ownership: @unchecked Sendable {
        let lock = NSLock()
        var activePaths: Set<String> = []
        var retainedPaths: Set<String> = []
        var editorPathCounts: [String: Int] = [:]
    }

    private static let ownership = Ownership()

    struct Summary: Sendable {
        let fileCount: Int
        let totalSize: Int64
        let protectedCount: Int
    }

    struct PurgeReport: Sendable {
        let removedCount: Int
        let protectedCount: Int
    }

    static var directoryURL: URL {
        FileManager.default.temporaryDirectory
    }

    private static func screenshotDirectory(in root: URL) -> URL {
        root.appendingPathComponent(AppChannel.current.screenshotDirectoryName, isDirectory: true)
    }

    static func makeURL(fileExtension: String) -> URL {
        directoryURL
            .appendingPathComponent("\(filenamePrefix)\(UUID().uuidString)")
            .appendingPathExtension(fileExtension)
    }

    static func makeScreenshotLease(
        fileExtension: String,
        root: URL = directoryURL
    ) throws -> ScreenshotTemporaryFileLease {
        let ext = fileExtension.lowercased()
        guard ["png", "jpg", "jpeg", "webp"].contains(ext) else {
            throw ScreenshotTemporaryFileError.invalidExtension
        }
        let directory = screenshotDirectory(in: root)
        try validateScreenshotDirectory(directory)
        try FileManager.default.createDirectory(
            at: directory,
            withIntermediateDirectories: true,
            attributes: [.posixPermissions: 0o700]
        )
        try validateScreenshotDirectory(directory)

        var url: URL
        repeat {
            url = directory
                .appendingPathComponent("\(filenamePrefix)\(UUID().uuidString)")
                .appendingPathExtension(ext)
        } while FileManager.default.fileExists(atPath: url.path)

        let ownershipPath = canonicalPath(url)
        ownership.lock.lock()
        ownership.activePaths.insert(ownershipPath)
        ownership.lock.unlock()
        return ScreenshotTemporaryFileLease(url: url)
    }

    private static func validateScreenshotDirectory(_ directory: URL) throws {
        if let attributes = try? FileManager.default.attributesOfItem(atPath: directory.path) {
            guard attributes[.type] as? FileAttributeType == .typeDirectory else {
                throw ScreenshotTemporaryFileError.unsafeDirectory
            }
        }
    }

    fileprivate static func retainScreenshot(_ url: URL) {
        ownership.lock.lock()
        defer { ownership.lock.unlock() }
        let path = canonicalPath(url)
        ownership.activePaths.remove(path)
        ownership.retainedPaths.insert(path)
    }

    fileprivate static func releaseScreenshot(_ url: URL) throws {
        ownership.lock.lock()
        defer { ownership.lock.unlock() }
        let path = canonicalPath(url)
        guard ownership.activePaths.contains(path) || ownership.retainedPaths.contains(path) else { return }
        do {
            try FileManager.default.removeItem(at: url)
        } catch {
            let fileError = error as NSError
            guard fileError.domain == NSCocoaErrorDomain,
                  fileError.code == NSFileNoSuchFileError || fileError.code == NSFileReadNoSuchFileError else {
                throw error
            }
        }
        ownership.activePaths.remove(path)
        ownership.retainedPaths.remove(path)
    }

    static func protectEditorFile(_ url: URL) -> TemporaryEditorFileProtection {
        let path = canonicalPath(url)
        ownership.lock.lock()
        ownership.editorPathCounts[path, default: 0] += 1
        ownership.lock.unlock()
        return TemporaryEditorFileProtection(path: path)
    }

    fileprivate static func releaseEditorProtection(_ path: String) {
        ownership.lock.lock()
        defer { ownership.lock.unlock() }
        guard let count = ownership.editorPathCounts[path] else { return }
        if count == 1 {
            ownership.editorPathCounts.removeValue(forKey: path)
        } else {
            ownership.editorPathCounts[path] = count - 1
        }
    }

    @discardableResult
    static func removeStaleFiles(
        olderThan date: Date,
        avoiding directories: [URL] = [],
        root: URL = directoryURL
    ) throws -> Int {
        try removeMatchingFiles(olderThan: date, avoiding: directories, root: root).removedCount
    }

    @discardableResult
    static func purge(
        avoiding directories: [URL] = [],
        root: URL = directoryURL
    ) throws -> PurgeReport {
        try removeMatchingFiles(olderThan: nil, avoiding: directories, root: root)
    }

    static func summary(
        avoiding directories: [URL] = [],
        root: URL = directoryURL
    ) throws -> Summary {
        var fileCount = 0
        var totalSize: Int64 = 0
        var protectedCount = 0
        for fileURL in try candidateFiles(in: root) {
            guard let values = try? fileURL.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey]),
                  values.isRegularFile == true, values.isSymbolicLink != true else { continue }
            fileCount += 1
            totalSize += Int64(values.fileSize ?? 0)
            ownership.lock.lock()
            let protected = isProtected(fileURL, root: root, avoiding: directories)
            ownership.lock.unlock()
            if protected {
                protectedCount += 1
            }
        }
        return Summary(fileCount: fileCount, totalSize: totalSize, protectedCount: protectedCount)
    }

    private static func removeMatchingFiles(
        olderThan date: Date?,
        avoiding directories: [URL],
        root: URL
    ) throws -> PurgeReport {
        let fileManager = FileManager.default
        var removedCount = 0
        var protectedCount = 0
        for fileURL in try candidateFiles(in: root) {
            guard let values = try? fileURL.resourceValues(
                forKeys: [.isRegularFileKey, .isSymbolicLinkKey, .contentModificationDateKey]
            ), values.isRegularFile == true, values.isSymbolicLink != true else { continue }
            if let date {
                guard let modified = values.contentModificationDate, modified < date else { continue }
            }
            ownership.lock.lock()
            if isProtected(fileURL, root: root, avoiding: directories) {
                protectedCount += 1
                ownership.lock.unlock()
                continue
            }
            do {
                try fileManager.removeItem(at: fileURL)
                removedCount += 1
                ownership.lock.unlock()
            } catch {
                ownership.lock.unlock()
                throw error
            }
        }
        return PurgeReport(removedCount: removedCount, protectedCount: protectedCount)
    }

    private static func candidateFiles(in root: URL) throws -> [URL] {
        let fileManager = FileManager.default
        let keys: [URLResourceKey] = [.isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey, .contentModificationDateKey]
        let rootFiles = try fileManager.contentsOfDirectory(
            at: root,
            includingPropertiesForKeys: keys,
            options: [.skipsHiddenFiles]
        ).filter(isTinyClipsTemporaryFile)
        let screenshots = screenshotDirectory(in: root)
        guard let attributes = try? fileManager.attributesOfItem(atPath: screenshots.path),
              attributes[.type] as? FileAttributeType == .typeDirectory else {
            return rootFiles
        }
        let screenshotFiles = try fileManager.contentsOfDirectory(
            at: screenshots,
            includingPropertiesForKeys: keys,
            options: [.skipsHiddenFiles]
        ).filter(isScreenshotTemporaryCandidate)
        return rootFiles + screenshotFiles
    }

    private static func isManagedScreenshotCandidate(_ url: URL, root: URL) -> Bool {
        isScreenshotTemporaryCandidate(url)
            && canonicalPath(url.deletingLastPathComponent()) == canonicalPath(screenshotDirectory(in: root))
    }

    private static func isProtected(
        _ url: URL,
        root: URL,
        avoiding directories: [URL]
    ) -> Bool {
        let path = canonicalPath(url)
        if ownership.activePaths.contains(path)
            || ownership.editorPathCounts[path] != nil
            || ownership.retainedPaths.contains(path) {
            return true
        }
        // Capture folders protect legacy root files, not the app-private screenshot directory.
        return !isManagedScreenshotCandidate(url, root: root)
            && isInsideAnyDirectory(url, directories: directories)
    }

    private static func canonicalPath(_ url: URL) -> String {
        CaptureSettings.resolvingSymlinksInExistingPath(url).standardizedFileURL.path
    }

    static func isInsideAnyDirectory(_ url: URL, directories: [URL]) -> Bool {
        let path = CaptureSettings.resolvingSymlinksInExistingPath(url).pathComponents.map { $0.lowercased() }
        return directories.contains { directory in
            let parent = CaptureSettings.resolvingSymlinksInExistingPath(directory).pathComponents.map { $0.lowercased() }
            return path.count >= parent.count && Array(path.prefix(parent.count)) == parent
        }
    }

    static func canSaveScreenshotPermanently(at url: URL, root: URL = directoryURL) -> Bool {
        // Neither app can promise a permanent save inside the other app's purgeable directory.
        !isInsideAnyDirectory(url, directories: [
            root.appendingPathComponent(AppChannel.releaseScreenshots, isDirectory: true),
            root.appendingPathComponent(AppChannel.nightlyScreenshots, isDirectory: true)
        ])
    }

    private static func isTinyClipsTemporaryFile(_ fileURL: URL) -> Bool {
        guard !fileURL.pathExtension.isEmpty else { return false }

        let stem = fileURL.deletingPathExtension().lastPathComponent
        guard stem.hasPrefix(filenamePrefix) else { return false }

        let identifier = String(stem.dropFirst(filenamePrefix.count))
        if UUID(uuidString: identifier) != nil {
            return true
        }

        let webcamSuffix = "-webcam"
        guard identifier.hasSuffix(webcamSuffix) else { return false }
        return UUID(uuidString: String(identifier.dropLast(webcamSuffix.count))) != nil
    }

    private static func isScreenshotTemporaryCandidate(_ fileURL: URL) -> Bool {
        guard ["png", "jpg", "jpeg", "webp"].contains(fileURL.pathExtension.lowercased()) else { return false }
        let stem = fileURL.deletingPathExtension().lastPathComponent
        guard stem.hasPrefix(filenamePrefix) else { return false }
        return UUID(uuidString: String(stem.dropFirst(filenamePrefix.count))) != nil
    }
}

struct VideoRecordingArtifacts {
    let screenRecordingURL: URL
    let webcamRecordingURL: URL?
}

enum RecordingStopPresentation {
    static let automationWriterFailure = AutomationError(.internal, "The recording stopped because its file could not be written.")
    private static let automationSaveFailure = AutomationError(.internal, "The video recording could not be saved.")

    // A Studio take reports its final error to the receiver, even if the writer already
    // reported it during capture. Never replace the agent's summary with a local file path.
    static func segmentSaveError(_ error: Error, forAutomation: Bool, stoppedByWriter: Bool = false) -> Error {
        guard forAutomation else { return error }
        return stoppedByWriter ? automationWriterFailure : automationSaveFailure
    }

    static func automationSaveError(previous: AutomationError?, kept: KeptUnfinishedRecording?) -> AutomationError {
        let failure = previous ?? automationSaveFailure
        guard let kept else { return failure }
        return AutomationError(failure.code, kept.appendingNote(to: failure.message, includingPath: false))
    }

    static func finish(
        errors: [String],
        dismissIndicator: (_ immediately: Bool) -> Void,
        showError: (String) -> Void
    ) {
        dismissIndicator(!errors.isEmpty)
        if !errors.isEmpty {
            showError(errors.joined(separator: "\n\n"))
        }
    }
}

private enum ActiveRecordingRequest {
    case video(
        target: CaptureTarget,
        systemAudio: Bool,
        microphone: Bool,
        selectedMicrophoneID: String,
        webcamSelection: StartRecordingPanel.WebcamSelection,
        mouseClicksEnabled: Bool,
        timeLimitMinutes: Int,
        studioModeEnabled: Bool,
        recordShortcuts: Bool,
        automationDevices: AutomationRecordingDevices?
    )
    case gif(target: CaptureTarget, mouseClicksEnabled: Bool, duration: GifTakeDuration)
}

private enum StudioSegmentReceiver {
    case editor(CheckedContinuation<StudioProject?, Error>)
    case automation(validate: @MainActor () throws -> Void, attach: @MainActor (String) async throws -> Void)

    var isAutomation: Bool {
        if case .automation = self { return true }
        return false
    }

    @MainActor
    func validateStart() throws {
        if case .automation(let validate, _) = self { try validate() }
    }
}

/// The displays a plan segment was matched against, kept to record the one it matched.
private struct StudioSegmentLiveEnvironment {
    var displays: [AutomationDisplayGeometry]
    var candidates: StudioSegmentEnvironment
}

@MainActor
class CaptureManager: ObservableObject {
    static weak var current: CaptureManager?

    /// The one owner of the video and GIF take's phase and session. `isRecording`,
    /// `isRecordingPaused`, `isStoppingRecording`, and the session IDs are views of it.
    @Published private(set) var recordingLifecycle = RecordingLifecycle() {
        didSet {
            if oldValue.isRecorderRunning != recordingLifecycle.isRecorderRunning {
                configureGlobalHotKeys()
            }
        }
    }
    var isRecording: Bool { recordingLifecycle.isRecorderRunning }
    var isRecordingPaused: Bool { recordingLifecycle.phase == .paused }
    /// Interactive Studio recordings and ordinary videos that open in the trimmer.
    @Published private(set) var canMarkRecordingMoments = false
    /// Moments marked in this take, in seconds of playable recording time.
    @Published private(set) var recordingMoments: [Double] = []
    @Published var recordingSystemAudioEnabled = false
    @Published var recordingMicrophoneEnabled = false
    @Published var isRecordingSystemAudioMuted = false
    @Published var isRecordingMicrophoneMuted = false
    @Published var activeMicrophoneName: String?
    @Published var activeWebcamName: String?
    @Published var microphoneLevel: Double = 0
    @Published var microphoneWarningMessage: String?
    @Published private(set) var isOCRInFlight = false {
        didSet {
            if oldValue && !isOCRInFlight {
                scheduleStoreReviewWhenCaptureIsIdle()
            }
        }
    }
    @Published private(set) var isCapturePreparationInProgress = false {
        didSet {
            if oldValue && !isCapturePreparationInProgress {
                scheduleStoreReviewWhenCaptureIsIdle()
            }
        }
    }
    @Published private(set) var isScreenshotCaptureInProgress = false
    private var screenshotRecoveryDepth = 0
    var isScreenshotRecoveryInProgress: Bool { screenshotRecoveryDepth > 0 }
    @Published private(set) var isRecordingSetupInProgress = false {
        didSet {
            if !isRecordingSetupInProgress {
                scheduleStoreReviewWhenCaptureIsIdle()
            }
        }
    }
    @Published private(set) var captureHotKeyRegistrationError: String?

    var hotKeyRegistrationError: String? {
        captureHotKeyRegistrationError
    }

    private(set) var isNarratingStudio = false

    func beginStudioNarration() throws {
        guard !isAnyCaptureInProgress else {
            throw StudioEditorInputError(L10n.text("CaptureFeedbackNarrationBusy"))
        }
        isNarratingStudio = true
    }

    func endStudioNarration() {
        isNarratingStudio = false
        scheduleStoreReviewWhenCaptureIsIdle()
    }

    var isCaptureActionInProgress: Bool {
        isCaptureActionInProgressIgnoringPickers
            || screenshotPickerPanel != nil
            || recordingPickerPanel != nil
    }

    private var isCaptureActionInProgressIgnoringPickers: Bool {
        isNarratingStudio
            || studioSegmentReceiver != nil
            || cameraTakeSession != nil
            || isDiscardingRecording
            || isOCRInFlight
            || isCapturePreparationInProgress
            || isScreenshotCaptureInProgress
            || isRecordingSetupInProgress
            || RegionSelector.isSelecting
            || WindowSelector.isSelecting
            || startPanel != nil
            || countdownWindow != nil
            || screenPickerWindow != nil
            || scrollingCapturePanel != nil
    }

    /// The kind of capture picker that is open, if any.
    var openCapturePickerIntent: CapturePickerIntent? {
        if screenshotPickerPanel != nil { return .screenshot }
        return recordingPickerPanel?.intent
    }

    /// Whether a capture command must be ignored. An idle capture picker only blocks a request
    /// for itself: any other capture replaces it. `intent` is nil for a capture that skips the
    /// picker, such as a direct screenshot mode or Copy Text from Region.
    func isCaptureActionBlocked(for intent: CapturePickerIntent?) -> Bool {
        guard isCaptureActionInProgress else { return false }
        return !canReplaceCapturePicker(with: intent)
    }

    private func canReplaceCapturePicker(with intent: CapturePickerIntent?) -> Bool {
        guard let open = openCapturePickerIntent, open != intent else { return false }
        return !isRecording && !isCaptureActionInProgressIgnoringPickers
    }

    /// Closes an idle capture picker so the capture asked for can start in its place.
    private func closeCapturePickerIfReplaced(by intent: CapturePickerIntent?) {
        guard canReplaceCapturePicker(with: intent) else { return }
        dismissScreenshotPicker()
        dismissRecordingPicker()
    }

    // MARK: - Automation state

    var isCountdownActive: Bool { countdownWindow != nil }
    var isStudioSegmentCountdown: Bool { studioSegmentReceiver != nil && isCountdownActive }

    /// True while a stopped recording is still being finalized and saved.
    var isFinalizingRecording: Bool { isStoppingRecording }
    var isAnyCaptureInProgress: Bool {
        isCaptureActionInProgress || isRecording || isFinalizingRecording
    }
    var isCaptureWorkActive: Bool {
        isNarratingStudio
            || isOCRInFlight
            || cameraTakeSession != nil
            || isCapturePreparationInProgress
            || isScreenshotCaptureInProgress
            || isRecordingSetupInProgress
            || isRecording
            || isFinalizingRecording
            || RegionSelector.isSelecting
            || WindowSelector.isSelecting
            || scrollingCaptureSession != nil
            || videoRecorder != nil
            || webcamRecorder != nil
            || gifWriter != nil
    }

    private(set) var automationRecordingError: AutomationError?

    /// The take a studio.timeline.record recording left, kept for recording.status until the next
    /// capture starts. The take is always a separate Library draft; inserted says whether the
    /// destination project received its own copy of it.
    private(set) var automationStudioTake: (takeProjectID: String, inserted: Bool)?

    /// The plan segment a studio.plan.segment.record recording is for, and the take it became once inserted.
    private(set) var automationStudioTakeSegment: (segmentID: String, takeID: String?)?

    /// The segment script an agent's plan recording shows in the teleprompter instead of the saved transcript.
    private var automationSegmentScript: String?

    func noteAutomationStudioTakeSegment(segmentID: String, takeID: String?) {
        automationStudioTakeSegment = (segmentID, takeID)
    }

    var automationRecordingDevices: AutomationRecordingDevices {
        AutomationRecordingDevices(
            microphone: isRecording && videoRecorder?.isMicrophoneCaptureRunning == true,
            camera: isRecording && webcamRecorder?.previewSession?.isRunning == true
        )
    }

    /// `state` is the contract's scrolling capture state: idle, capturing, or stopping.
    var automationScrollingCaptureStatus: (state: String, active: Bool, stopping: Bool, frameCount: Int) {
        let state = scrollingCaptureSession == nil ? "idle" : isStoppingScrollingCapture ? "stopping" : "capturing"
        return (state, scrollingCaptureSession != nil, isStoppingScrollingCapture, scrollingCaptureFrameCount)
    }

    var activeRecordingType: CaptureType? {
        switch activeRecordingRequest {
        case .video: return .video
        case .gif: return .gif
        case nil: return nil
        }
    }

    /// Runs an unattended agent capture while marking a screenshot as in progress, so other
    /// captures and agent commands see the app as busy.
    func performAutomationCapture<T>(_ work: () async throws -> T) async throws -> T {
        isScreenshotCaptureInProgress = true
        defer { isScreenshotCaptureInProgress = false }
        return try await work()
    }

    private func showVideoCodecFallbackNoticeOnce(_ message: String) {
        guard !didShowVideoCodecFallbackNotice else { return }
        didShowVideoCodecFallbackNotice = true
        SaveService.shared.showNotice(message)
    }

    private var videoRecorder: VideoRecorder?
    private var webcamRecorder: WebcamRecorder?
    private var gifWriter: GifWriter?
    private let idleSleepAssertion = IdleSleepAssertion()
    private(set) var lastVideoRecordingArtifacts: VideoRecordingArtifacts?
    private var didShowVideoCodecFallbackNotice = false
    private var didShowMicrophoneError = false
    @Published private var screenshotPickerPanel: CapturePickerPanel?
    private var screenshotPickerPosition: FloatingPanelPosition?
    @Published private var recordingPickerPanel: CapturePickerPanel?
    private var shouldReturnToPickerAfterRecording = false
    @Published private var startPanel: StartRecordingPanel?
    private var studioStartPanel: StudioStartPanel?
    private var stopPanel: StopRecordingPanel?
    private var teleprompterPanel: TeleprompterPanel?
    private var webcamPreviewPanel: WebcamPreviewPanel?
    private var regionIndicatorPanel: RegionIndicatorPanel?
    private var pendingRecordingTarget: CaptureTarget?
    private var pendingRecordingType: CaptureType?
    /// Whether the video recording being set up was started with Studio Recording. Set by
    /// `startVideoRecording(forStudio:)` and kept through the picker, the Record panel, and a
    /// picker that comes back after the recording, until a recording is asked for again.
    private var pendingVideoIsForStudio = false
    private var pendingRecordingCountdownEnabled: Bool = true
    private var pendingRecordingCountdownDuration: Int = 3
    private var pendingVideoTimeLimitMinutes: Int = 0
    private var recordPanelPosition: FloatingPanelPosition?
    private var trimmerWindows: [VideoTrimmerWindow] = []
    private var gifTrimmerWindows: [GifTrimmerWindow] = []
    @Published private var countdownWindow: CountdownWindow?
    private var processingIndicatorWindow: ProcessingIndicatorWindow?
    @Published private var scrollingCapturePanel: ScrollingCapturePanel?
    private var scrollingCaptureSession: ScrollingPanoramaCapture?
    private var scrollingCapturePanelPosition: FloatingPanelPosition?
    private var scrollingCaptureScaleFactor: CGFloat = 1
    private var scrollingCaptureDisplayID: CGDirectDisplayID?
    private var scrollingCaptureFrameCount = 0
    private var scrollingCaptureIsAutomation = false
    private var scrollingScreenshotRequest: ScreenshotCaptureRequest?
    private var isStoppingScrollingCapture = false
    private var processingIndicatorShownAt: Date?
    /// How long the processing indicator stays up at least, so a GIF that ended on its own can
    /// say why before the trimmer replaces it.
    private var processingIndicatorMinimumVisibleDuration: TimeInterval = 0.35
    /// Both labels must advance together on the GIF writer's pause-aware clock.
    @Published private(set) var gifClock: (elapsed: TimeInterval, remainingLabel: String)?
    private var gifLimitTimer: Timer?
    private var gifLimitWarningAnnounced = false
    private var isStoppingRecording: Bool { recordingLifecycle.phase == .finalizing }
    @Published private var isDiscardingRecording = false
    private var stopRecordingTask: Task<Void, Never>?
    private var videoAutoStopTask: Task<Void, Never>?
    private var recordingSessionCounter: UInt64 = 0
    private var activeRecordingSessionID: UInt64? { recordingLifecycle.activeSessionID }
    private var finalizingSessionID: UInt64? { recordingLifecycle.finalizingSessionID }
    private var activeRecordingRequest: ActiveRecordingRequest?
    private var activeRecordingWasStartedByAutomation = false
    private var onboardingWindow: OnboardingWizardWindow?
    private var whatsNewWindow: WhatsNewWindow?
    private var guideWindow: GuideWindow?
    @Published private var screenPickerWindow: ScreenPickerWindow?
    private var mouseClickMonitor: MouseClickMonitor?
    private var activeMouseClickRegion: CaptureRegion?
    private var activeMouseClickCaptureType: CaptureType?
    private var activeMouseClickCaptureEnabledOverride: Bool?
    private var studioRecordingCoordinator: StudioRecordingCoordinator?
    /// Reserved from target selection until every recorder has stopped. Other captures must not
    /// replace this request while a panel is handing off to the next step.
    @Published private var studioSegmentReceiver: StudioSegmentReceiver?
    private var studioSegmentInputError: Error?
    /// The camera-only take of a plan segment, from its confirmation panel until the file is returned.
    @Published private var cameraTakeSession: CameraTakeSession?
    /// The plan segment being recorded, from choosing its target until the take is returned.
    @Published private(set) var activeStudioSegment: StudioSegmentRecordingRequest?
    /// What the segment's intent matched on this Mac. Its device choices last for this recording only.
    private var studioSegmentResolution: StudioSegmentResolution?
    private var activeWebcamOverlaySelection: StartRecordingPanel.WebcamSelection?
    private var webcamPositionEvents: [BrandingOverlayProcessor.WebcamPositionEvent] = []
    private let hotKeyManager = HotKeyManager()
    private var hotKeySettingsCancellable: AnyCancellable?
    private var shouldIgnoreNextHotKeySettingsChange = false

    init() {
        guard !TinyClipsRuntime.isRunningUnitTests else { return }
        Self.current = self

        configureGlobalHotKeys()

        // Re-register capture hotkeys whenever shortcut settings change.
        hotKeySettingsCancellable = CaptureSettings.shared.objectWillChange
            .debounce(for: .milliseconds(100), scheduler: DispatchQueue.main)
            .sink { [weak self] in
                guard let self else { return }
                if self.shouldIgnoreNextHotKeySettingsChange {
                    self.shouldIgnoreNextHotKeySettingsChange = false
                    return
                }
                self.configureGlobalHotKeys()
            }

        DispatchQueue.main.async { [weak self] in
            self?.showOnboardingIfNeeded()
        }

        // Old Studio project sources are removed by the storage settings, shortly after launch.
        Task { @MainActor in
            try? await Task.sleep(nanoseconds: 10_000_000_000)
            StudioMaintenance.cleanUp()
        }
    }

    private func bringWindowToFront(_ window: NSWindow) {
        WindowPresenter.shared.present(window)
    }

    private func configureGlobalHotKeys() {
        let captureActions = HotKeyAction.allCases.filter { $0 != .stopRecording }
        let result: HotKeyManager.RegistrationResult

        if !isRecording {
            hotKeyManager.unregisterAction(.stopRecording)
            result = registerCaptureHotKeys(
                CaptureSettings.shared.hotKeyBindings,
                actions: captureActions
            )
        } else {
            let bindings = CaptureSettings.shared.hotKeyBindings
            let captureResult = registerCaptureHotKeys(bindings, actions: captureActions)
            let stopResult = registerCaptureHotKeys(bindings, actions: [.stopRecording])
            result = HotKeyManager.RegistrationResult(
                failures: captureResult.failures + stopResult.failures,
                restorationFailures: captureResult.restorationFailures + stopResult.restorationFailures
            )
        }

        if isRecording, let error = result.errorMessage, error != captureHotKeyRegistrationError {
            SaveService.shared.showError(L10n.format("CaptureFeedbackStopShortcut", error))
        }
        captureHotKeyRegistrationError = result.errorMessage
    }

    @discardableResult
    func applyCaptureHotKey(_ binding: HotKeyBinding, for action: HotKeyAction) -> String? {
        let settings = CaptureSettings.shared
        var bindings = settings.hotKeyBindings
        guard let currentBinding = bindings[action] else { return nil }

        if let validationError = HotKeyBinding.validationError(
            for: binding,
            action: action,
            bindings: bindings
        ) {
            captureHotKeyRegistrationError = validationError
            return validationError
        }

        if binding == currentBinding {
            let result = registerCaptureHotKeys(bindings)
            captureHotKeyRegistrationError = result.errorMessage
            return result.errorMessage
        }

        bindings[action] = binding
        let result = registerCaptureHotKeys(bindings)
        guard let registrationError = result.errorMessage else {
            persistCaptureHotKeys(bindings, settings: settings)
            captureHotKeyRegistrationError = nil
            return nil
        }

        captureHotKeyRegistrationError = registrationError
        return registrationError
    }

    @discardableResult
    func resetCaptureHotKeysToDefaults() -> String? {
        let bindings = Dictionary(
            uniqueKeysWithValues: HotKeyAction.allCases.map {
                ($0, HotKeyBinding.defaultBinding(for: $0))
            }
        )
        let result = registerCaptureHotKeys(bindings)

        guard let registrationError = result.errorMessage else {
            persistCaptureHotKeys(bindings, settings: CaptureSettings.shared)
            captureHotKeyRegistrationError = nil
            return nil
        }

        captureHotKeyRegistrationError = registrationError
        return registrationError
    }

    private func persistCaptureHotKeys(
        _ bindings: [HotKeyAction: HotKeyBinding],
        settings: CaptureSettings
    ) {
        shouldIgnoreNextHotKeySettingsChange = true
        for action in HotKeyAction.allCases {
            guard let binding = bindings[action] else { continue }
            settings.setHotKeyBinding(binding, for: action)
        }
    }

    private func registerCaptureHotKeys(
        _ bindings: [HotKeyAction: HotKeyBinding],
        actions: [HotKeyAction] = HotKeyAction.allCases
    ) -> HotKeyManager.RegistrationResult {
        let registrations = actions.compactMap { action -> HotKeyManager.ActionRegistration? in
            guard let binding = bindings[action] else { return nil }
            return HotKeyManager.ActionRegistration(
                action: action,
                binding: binding,
                isEnabled: action.isGloballyActive(isRecording: isRecording),
                handler: { [weak self] in
                    guard let self else { return }
                    if action != .stopRecording
                        && (self.isRecording || self.isCaptureActionBlocked(for: action.capturePickerIntent)) {
                        return
                    }
                    switch action {
                    case .screenshot:
                        self.takeScreenshot()
                    case .recordVideo:
                        self.startVideoRecording()
                    case .studioRecording:
                        self.startStudio()
                    case .recordGif:
                        self.startGifRecording()
                    case .copyTextFromRegion:
                        self.copyTextFromRegion()
                    case .pickScreenColor:
                        self.runPrecisionTool(.color)
                    case .screenshotRegion:
                        self.takeScreenshotInMode(.region)
                    case .screenshotWindow:
                        self.takeScreenshotInMode(.window)
                    case .screenshotScreen:
                        self.takeScreenshotInMode(.screen)
                    case .stopRecording:
                        if self.isRecording {
                            self.stopRecording()
                        }
                    }
                }
            )
        }
        return hotKeyManager.registerActionHotKeys(registrations)
    }

    func takeScreenshot() {
        closeCapturePickerIfReplaced(by: .screenshot)
        beginScreenshot(directMode: nil)
    }

    /// Takes a screenshot in the given mode without showing the capture picker.
    /// Used by the dedicated region/screen/window screenshot hotkeys.
    func takeScreenshotInMode(_ mode: CapturePickerMode) {
        closeCapturePickerIfReplaced(by: nil)
        beginScreenshot(directMode: mode)
    }

    /// Shared screenshot entry point. With `directMode == nil` the capture-picker setting decides
    /// between the picker and a direct region capture; a non-nil mode always bypasses the picker.
    private func beginScreenshot(directMode: CapturePickerMode?) {
        guard !isCaptureActionInProgress else { return }

        isCapturePreparationInProgress = true
        let cursorScreen = screenUnderMouseCursor()
        Task {
            defer { isCapturePreparationInProgress = false }
            guard await prepareForNewCaptureRequest() else { return }
            guard await PermissionManager.shared.checkPermission() else { return }
            guard !isOCRInFlight else { return }
            let settings = CaptureSettings.shared
            if directMode == nil, settings.shouldShowCapturePicker(for: .screenshot) {
                showScreenshotPicker(cursorScreen: cursorScreen)
            } else {
                await performScreenshotCapture(
                    mode: directMode ?? .region,
                    isRegionShortcut: directMode == .region,
                    countdownEnabled: settings.screenshotCountdownEnabled,
                    countdownDuration: settings.screenshotCountdownDuration,
                    shouldReturnToPicker: false,
                    cursorScreen: cursorScreen
                )
            }
        }
    }

    func copyTextFromRegion() {
        closeCapturePickerIfReplaced(by: nil)
        guard !isRecording, !isCaptureActionInProgress else { return }

        isOCRInFlight = true
        Task {
            defer {
                dismissProcessingIndicator()
                isOCRInFlight = false
            }

            guard await prepareForNewCaptureRequest(allowOCRInFlight: true) else { return }
            guard await PermissionManager.shared.checkPermission() else { return }
            guard let region = await RegionSelector.selectRegion(
                excludingApplications: CaptureSettings.shared.screenshotExcludedApplicationBundleIdentifiers
            ) else { return }

            do {
                let image = try await ScreenshotCapture.captureImage(region: region)
                AccessibilityAnnouncementService.shared.announce(
                    L10n.text("CaptureFeedbackRecognizingRegion"),
                    priority: .high
                )
                let status = L10n.text("CaptureFeedbackRecognizingText")
                showProcessingIndicator(message: L10n.text("CaptureFeedbackCopyingText"), status: status)
                updateProcessingProgress(0.5, status: status)

                switch try await TextRecognitionService.recognizeText(in: image) {
                case .success(let text):
                    guard SaveService.shared.copyTextToClipboard(text) else {
                        SaveService.shared.showError(L10n.text("CaptureFeedbackCopyTextFailed"))
                        return
                    }
                    AccessibilityAnnouncementService.shared.announce(
                        L10n.text("CaptureFeedbackTextCopied"),
                        priority: .medium
                    )
                case .noTextFound:
                    SaveService.shared.showError(L10n.text("CaptureFeedbackNoText"))
                }
            } catch {
                SaveService.shared.showError(L10n.format("CaptureFeedbackRecognitionFailed", error.localizedDescription))
            }
        }
    }

    private var precisionResultWindow: PrecisionResultWindow?

    func runPrecisionTool(_ tool: PrecisionTool) {
        closeCapturePickerIfReplaced(by: nil)
        guard !isRecording, !isCaptureActionInProgress else { return }

        isCapturePreparationInProgress = true
        Task {
            defer {
                isCapturePreparationInProgress = false
                scheduleStoreReviewWhenCaptureIsIdle()
            }
            guard await prepareForNewCaptureRequest(), await PermissionManager.shared.checkPermission() else { return }
            do {
                let frames = try await ScreenshotCapture.freezeDisplays()
                guard let region = await RegionSelector.selectRegion(
                    on: nil, excludingApplications: CaptureSettings.shared.screenshotExcludedApplicationBundleIdentifiers,
                    frozenFrames: frames, precisionTool: tool
                ) else { return }

                guard let frame = frames[region.displayID] else { throw CaptureError.displayNotFound }
                let screen = NSScreen.screens.first { CaptureRegion.fullScreen(for: $0)?.displayID == region.displayID }
                if case .measure = tool {
                    try frame.validate(region, currentScreenFrame: screen?.frame)
                    showPrecisionResult(.measurement(
                        region.precisionMeasurement(contentOrigin: frame.geometry.contentRect.origin)
                    ))
                    return
                }

                let image = try frame.crop(region, currentScreenFrame: screen?.frame)
                switch tool {
                case .color:
                    showPrecisionResult(.color(try SampledColor.sample(from: image)))
                case .barcode:
                    let values = try await Task.detached(priority: .userInitiated) {
                        try PrecisionBarcode.read(from: image)
                    }.value
                    if values.isEmpty {
                        SaveService.shared.showError(L10n.text("CaptureFeedbackNoBarcode"))
                    } else {
                        showPrecisionResult(.codes(values))
                    }
                case .measure:
                    break
                }
            } catch {
                SaveService.shared.showError(L10n.format("CaptureFeedbackPrecisionFailed", error.localizedDescription))
            }
        }
    }

    private func showPrecisionResult(_ result: PrecisionResultWindow.Result) {
        precisionResultWindow?.close()
        let window = PrecisionResultWindow(result: result) { [weak self] closed in
            DispatchQueue.main.async { [weak self] in
                if self?.precisionResultWindow === closed { self?.precisionResultWindow = nil }
            }
        }
        precisionResultWindow = window
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
    }

    private func showScreenshotPicker(cursorScreen: NSScreen? = nil) {
        // A previous editor's close callback may request its picker during a new Studio take.
        guard screenshotPickerPanel == nil, studioSegmentReceiver == nil, !isCapturingEditorImage else { return }
        dismissRecordingPicker()
        let settings = CaptureSettings.shared
        let panel = CapturePickerPanel(
            intent: .screenshot,
            countdownEnabled: settings.screenshotCountdownEnabled,
            countdownDuration: settings.screenshotCountdownDuration,
            freezeBeforeSelecting: settings.screenshotFreezeBeforeSelecting,
            onCapture: { [weak self] mode, countdownEnabled, countdownDuration, _ in
                guard let self else { return }
                self.dismissScreenshotPicker()
                Task {
                    await self.performScreenshotCapture(
                        mode: mode,
                        countdownEnabled: countdownEnabled,
                        countdownDuration: countdownDuration,
                        shouldReturnToPicker: true,
                        cursorScreen: cursorScreen
                    )
                }
            },
            onCancel: { [weak self] in
                self?.dismissScreenshotPicker()
                self?.scheduleStoreReviewWhenCaptureIsIdle()
            }
        )
        panel.show(at: screenshotPickerPosition)
        self.screenshotPickerPanel = panel
    }

    private func dismissScreenshotPicker() {
        if let origin = screenshotPickerPanel?.movedPosition {
            screenshotPickerPosition = origin
        }
        screenshotPickerPanel?.dismiss()
        screenshotPickerPanel = nil
    }

    private func performScreenshotCapture(
        mode: CapturePickerMode,
        isRegionShortcut: Bool = false,
        countdownEnabled: Bool,
        countdownDuration: Int,
        shouldReturnToPicker: Bool,
        cursorScreen: NSScreen? = nil
    ) async {
        let ownsPreparationState = !isCapturePreparationInProgress
        if ownsPreparationState {
            isCapturePreparationInProgress = true
        }
        defer {
            if ownsPreparationState {
                isCapturePreparationInProgress = false
            }
        }

        let request: ScreenshotCaptureRequest
        do {
            request = try ScreenshotCaptureRequest(
                settings: .shared
            )
        } catch {
            SaveService.shared.showError(L10n.format("NoticeScreenshotStartFailed", error.localizedDescription))
            if shouldReturnToPicker {
                showScreenshotPicker(cursorScreen: cursorScreen)
            }
            return
        }

        if mode == .scrolling {
            guard let region = await RegionSelector.selectRegion(
                excludingApplications: CaptureSettings.shared.screenshotExcludedApplicationBundleIdentifiers
            ) else {
                if shouldReturnToPicker {
                    showScreenshotPicker(cursorScreen: cursorScreen)
                }
                return
            }
            do {
                try await startScrollingCapture(
                    region: region,
                    shouldReturnToPickerAfterCapture: shouldReturnToPicker,
                    screenshotRequest: request
                )
            } catch {
                debugPrint("Scrolling capture could not start: \(error)")
            }
            return
        }

        defer {
            isScreenshotCaptureInProgress = false
            notifyStoreReviewCaptureWorkBecameIdle()
        }
        do {
            guard let frame = try await acquireScreenshot(
                mode: mode, isRegionShortcut: isRegionShortcut,
                countdown: countdownEnabled ? countdownDuration : 0, cursorScreen: cursorScreen
            ) else {
                if shouldReturnToPicker { showScreenshotPicker(cursorScreen: cursorScreen) }
                return
            }
            if try deliverScreenshot(frame.image, scaleFactor: frame.scaleFactor, displayID: frame.displayID, request: request,
                                     reopenPickerAfterClose: shouldReturnToPicker) { return }
        } catch {
            SaveService.shared.showError(L10n.format("NoticeScreenshotFailed", error.localizedDescription))
        }
        if shouldReturnToPicker && (!isScreenshotCaptureInProgress || CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: .screenshot)) {
            showScreenshotPicker(cursorScreen: cursorScreen)
        }
    }

    private func startScrollingCapture(
        region: CaptureRegion,
        shouldReturnToPickerAfterCapture: Bool,
        screenshotRequest: ScreenshotCaptureRequest? = nil,
        isAutomation: Bool = false
    ) async throws {
        guard scrollingCaptureSession == nil else {
            throw AutomationError(.busy, "A scrolling capture is already active.")
        }
        scrollingCaptureScaleFactor = region.scaleFactor
        scrollingCaptureDisplayID = region.displayID
        scrollingCaptureFrameCount = 0
        scrollingCaptureIsAutomation = isAutomation
        scrollingScreenshotRequest = screenshotRequest
        isScreenshotCaptureInProgress = true
        isStoppingScrollingCapture = false
        AccessibilityAnnouncementService.shared.announce(
            L10n.text("CaptureFeedbackScrollingStarted"),
            priority: .high
        )

        let session = ScrollingPanoramaCapture()
        scrollingCaptureSession = session
        session.onFailure = { [weak self, weak session] error in
            Task { @MainActor [weak self, weak session] in
                guard let self, self.scrollingCaptureSession === session else { return }
                session?.cancel()
                guard let session else { return }
                self.finishScrollingCapture(
                    session: session,
                    with: error,
                    shouldReturnToPicker: shouldReturnToPickerAfterCapture
                )
            }
        }
        session.onProgress = { [weak self, weak session] count in
            Task { @MainActor [weak self, weak session] in
                guard let self, let session, self.scrollingCaptureSession === session else { return }
                self.scrollingCaptureFrameCount = count
                self.scrollingCapturePanel?.updateFrameCount(count)
            }
        }
        session.onLimitReached = { [weak self, weak session] reason in
            Task { @MainActor [weak self, weak session] in
                guard let self, let session, self.scrollingCaptureSession === session else { return }
                self.scrollingCapturePanel?.showStatus(reason.message)
                AccessibilityAnnouncementService.shared.announce(reason.message, priority: .high)
                if self.scrollingCaptureIsAutomation {
                    do {
                        _ = try await self.stopAutomationScrollingCapture()
                    } catch {
                        SaveService.shared.showError(L10n.format("NoticeMacScrollingFailed", error.localizedDescription))
                    }
                    return
                }
                self.stopScrollingCapture(
                    session: session,
                    shouldReturnToPicker: shouldReturnToPickerAfterCapture
                )
            }
        }
        let panel = ScrollingCapturePanel(
            onStop: { [weak self, weak session] in
                guard let self, let session else { return }
                if self.scrollingCaptureIsAutomation {
                    Task {
                        do {
                            _ = try await self.stopAutomationScrollingCapture()
                        } catch {
                            SaveService.shared.showError(L10n.format("NoticeMacScrollingFailed", error.localizedDescription))
                        }
                    }
                    return
                }
                self.stopScrollingCapture(
                    session: session,
                    shouldReturnToPicker: shouldReturnToPickerAfterCapture
                )
            },
            onCancel: { [weak self, weak session] in
                guard let self, let session else { return }
                session.cancel()
                self.finishScrollingCapture(
                    session: session,
                    with: PanoramaCaptureError.cancelled,
                    shouldReturnToPicker: shouldReturnToPickerAfterCapture
                )
            }
        )
        scrollingCapturePanel = panel
        panel.show(at: scrollingCapturePanelPosition)

        dismissRegionIndicator()
        if CaptureSettings.shared.showRegionIndicator {
            let indicator = RegionIndicatorPanel(region: region)
            indicator.show()
            regionIndicatorPanel = indicator
        }

        do {
            try await session.start(region: region)
        } catch {
            finishScrollingCapture(
                session: session,
                with: error,
                shouldReturnToPicker: shouldReturnToPickerAfterCapture
            )
            throw AutomationError(.internal, "Scrolling capture failed to start: \(CaptureError.automationMessage(error))")
        }
    }

    func startAutomationScrollingCapture(region: CaptureRegion) async throws {
        guard !isCaptureActionInProgress else {
            throw AutomationError(.busy, "Tiny Clips is already capturing or recording.")
        }
        isCapturePreparationInProgress = true
        defer { isCapturePreparationInProgress = false }
        guard await prepareForNewCaptureRequest() else {
            throw AutomationError(.busy, "Tiny Clips is already capturing or recording.")
        }
        try await startScrollingCapture(
            region: region,
            shouldReturnToPickerAfterCapture: false,
            isAutomation: true
        )
    }

    func stopAutomationScrollingCapture() async throws -> URL {
        guard scrollingCaptureIsAutomation,
              let session = scrollingCaptureSession,
              !isStoppingScrollingCapture else {
            throw AutomationError(.busy, "No automated scrolling capture is active.")
        }
        isStoppingScrollingCapture = true
        scrollingCapturePanel?.markCompleted()
        let scaleFactor = scrollingCaptureScaleFactor
        do {
            let image = try await session.stop()
            finishScrollingCapture(session: session, shouldReturnToPicker: false)
            let outputURL = SaveService.shared.generateURL(for: .screenshot)
            let url = try ScreenshotCapture.saveImage(image, to: outputURL, scaleFactor: scaleFactor)
            CaptureAnalyticsStore.shared.recordCapture(.screenshot)
            SaveService.shared.handleSavedFile(url: url, type: .screenshot)
            isScreenshotCaptureInProgress = false
            notifyStoreReviewCaptureWorkBecameIdle()
            return url
        } catch {
            finishScrollingCapture(session: session, with: error, shouldReturnToPicker: false)
            isScreenshotCaptureInProgress = false
            notifyStoreReviewCaptureWorkBecameIdle()
            throw AutomationError(.internal, "Scrolling capture failed: \(CaptureError.automationMessage(error))")
        }
    }

    func cancelAutomationScrollingCapture() throws {
        guard scrollingCaptureIsAutomation, let session = scrollingCaptureSession else {
            throw AutomationError(.busy, "No automated scrolling capture is active.")
        }
        // Stitching has begun and its file will be saved; cancelling now would race it.
        guard !isStoppingScrollingCapture else {
            throw AutomationError(.busy, "The scrolling capture is stopping and will be saved.")
        }
        session.cancel()
        finishScrollingCapture(
            session: session,
            with: PanoramaCaptureError.cancelled,
            shouldReturnToPicker: false
        )
        isScreenshotCaptureInProgress = false
        notifyStoreReviewCaptureWorkBecameIdle()
    }

    @MainActor
    private func stopScrollingCapture(
        session: ScrollingPanoramaCapture,
        shouldReturnToPicker: Bool
    ) {
        guard scrollingCaptureSession === session, !isStoppingScrollingCapture else { return }
        isStoppingScrollingCapture = true
        scrollingCapturePanel?.markCompleted()
        Task {
            do {
                let image = try await session.stop()
                self.finishScrollingCapture(
                    session: session,
                    image: image,
                    shouldReturnToPicker: shouldReturnToPicker
                )
            } catch {
                self.finishScrollingCapture(
                    session: session,
                    with: error,
                    shouldReturnToPicker: shouldReturnToPicker
                )
            }
        }
    }

    @MainActor
    private func finishScrollingCapture(
        session: ScrollingPanoramaCapture,
        image: CGImage? = nil,
        with error: Error? = nil,
        shouldReturnToPicker: Bool
    ) {
        guard scrollingCaptureSession === session else { return }
        let wasAutomation = scrollingCaptureIsAutomation
        let imageScaleFactor = scrollingCaptureScaleFactor
        let displayID = scrollingCaptureDisplayID
        let request = scrollingScreenshotRequest
        if let origin = scrollingCapturePanel?.movedPosition {
            scrollingCapturePanelPosition = origin
        }
        scrollingCapturePanel?.dismiss()
        scrollingCapturePanel = nil
        dismissRegionIndicator()
        scrollingCaptureSession = nil
        scrollingCaptureScaleFactor = 1
        scrollingCaptureDisplayID = nil
        scrollingCaptureFrameCount = 0
        scrollingCaptureIsAutomation = false
        scrollingScreenshotRequest = nil
        isStoppingScrollingCapture = false
        if !wasAutomation, image == nil {
            isScreenshotCaptureInProgress = false
            notifyStoreReviewCaptureWorkBecameIdle()
        }

        if let error {
            let wasCancelled: Bool
            if let panoramaError = error as? PanoramaCaptureError {
                if case .cancelled = panoramaError {
                    wasCancelled = true
                } else {
                    wasCancelled = false
                }
            } else {
                wasCancelled = false
            }
            if !wasCancelled {
                let reason = (error as? PanoramaCaptureError)?.displayMessage ?? error.localizedDescription
                SaveService.shared.showError(L10n.format("NoticeMacScrollingFailed", reason))
            }
            if shouldReturnToPicker,
               CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: .screenshot) {
                showScreenshotPicker()
            }
            return
        }
        guard let image else { return }
        guard let request else {
            isScreenshotCaptureInProgress = false
            notifyStoreReviewCaptureWorkBecameIdle()
            SaveService.shared.showError(L10n.text("NoticeScrollingSettingsUnavailable"))
            if shouldReturnToPicker,
               CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: .screenshot) {
                showScreenshotPicker()
            }
            return
        }

        Task {
            defer {
                self.isScreenshotCaptureInProgress = false
                self.notifyStoreReviewCaptureWorkBecameIdle()
            }
            var didPresentEditor = false
            do {
                didPresentEditor = try self.deliverScreenshot(
                    image,
                    scaleFactor: imageScaleFactor,
                    displayID: displayID,
                    request: request,
                    reopenPickerAfterClose: shouldReturnToPicker
                )
            } catch {
                SaveService.shared.showError(L10n.format("NoticeMacScrollingFailed", error.localizedDescription))
            }
            if !didPresentEditor {
                if shouldReturnToPicker,
                   CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: .screenshot) {
                    self.showScreenshotPicker()
                }
            }
        }
    }

    private var isCapturingEditorImage = false

    func captureReplacement() async throws -> ScreenshotReplacement? {
        guard let frame = try await captureEditorImage(for: .replace) else { return nil }
        return try ScreenshotReplacement(image: frame.image, scale: frame.scaleFactor)
    }

    func captureEditorImage(for action: ScreenshotEditorCapture) async throws -> (image: CGImage, scaleFactor: CGFloat)? {
        try await performEditorCapture(for: action, checkPermission: { await PermissionManager.shared.checkPermission() }) {
            try await pickEditorImage(for: action)
        }
    }

    // Editor captures return pixels to the requesting draft, never to the screenshot output router.
    func performEditorCapture(
        for action: ScreenshotEditorCapture,
        checkPermission: @MainActor () async -> Bool,
        acquire: @MainActor () async throws -> (image: CGImage, scaleFactor: CGFloat)?
    ) async throws -> (image: CGImage, scaleFactor: CGFloat)? {
        guard !isAnyCaptureInProgress, !isScreenshotRecoveryInProgress else {
            throw ScreenshotReplacementError.busy
        }
        isCapturePreparationInProgress = true
        isCapturingEditorImage = true
        defer {
            isCapturingEditorImage = false
            isScreenshotCaptureInProgress = false
            isCapturePreparationInProgress = false
        }
        guard await checkPermission() else {
            if action == .add { throw ScreenshotImageInput.Failure.denied }
            return nil
        }
        guard let frame = try await acquire() else { return nil }
        try ScreenshotReplacement.validate(width: frame.image.width, height: frame.image.height)
        return frame
    }

    private func pickEditorImage(for action: ScreenshotEditorCapture) async throws -> (image: CGImage, scaleFactor: CGFloat)? {
        let screen = screenUnderMouseCursor()
        let settings = CaptureSettings.shared
        let pick: (CapturePickerMode, Int)? = await withCheckedContinuation { continuation in
            let panel = CapturePickerPanel(
                countdownEnabled: settings.screenshotCountdownEnabled,
                countdownDuration: settings.screenshotCountdownDuration,
                freezeBeforeSelecting: settings.screenshotFreezeBeforeSelecting,
                editorCapture: action,
                onCapture: { mode, enabled, duration, _ in
                    continuation.resume(returning: (mode, enabled ? duration : 0))
                },
                onCancel: { continuation.resume(returning: nil) }
            )
            screenshotPickerPanel = panel
            panel.show(at: screenshotPickerPosition)
        }
        dismissScreenshotPicker()
        guard let (mode, countdown) = pick,
              let frame = try await acquireScreenshot(mode: mode, countdown: countdown, cursorScreen: screen)
        else { return nil }
        return (frame.image, frame.scaleFactor)
    }

    // Acquisition has no output policy or file lease. Only the ordinary capture caller delivers it.
    private func acquireScreenshot(
        mode: CapturePickerMode, isRegionShortcut: Bool = false, countdown: Int, cursorScreen: NSScreen?
    ) async throws -> (image: CGImage, scaleFactor: CGFloat, displayID: CGDirectDisplayID?)? {
        let freeze = mode.shouldFreezeBeforeSelection(
            isRegionShortcut: isRegionShortcut, hasCountdown: countdown > 0,
            freezeAfterCountdown: CaptureSettings.shared.screenshotFreezeBeforeSelecting
        )
        var frames: [CGDirectDisplayID: FrozenDisplayFrame]?
        if freeze {
            if countdown > 0, !(await waitForScreenshotCountdown(duration: countdown, screen: cursorScreen)) { return nil }
            frames = try await ScreenshotCapture.freezeDisplays()
        }

        var region: CaptureRegion?
        var window: SCWindow?
        switch mode {
        case .region:
            region = await RegionSelector.selectRegion(
                on: nil, excludingApplications: CaptureSettings.shared.screenshotExcludedApplicationBundleIdentifiers,
                frozenFrames: frames
            )
        case .screen:
            if let screen = await chooseScreenForCapture(cursorScreen: cursorScreen, frozenFrames: frames) {
                region = CaptureRegion.fullScreen(for: screen)
            }
        case .window:
            window = await WindowSelector.selectWindow()
        case .windowArea:
            if let selected = await WindowSelector.selectWindowArea(frozenFrames: frames) {
                region = WindowAreaCaptureResolver.resolve(window: selected)?.region
            }
        case .scrolling:
            throw ScreenshotReplacementError.unsupported
        }
        guard region != nil || window != nil else { return nil }
        if !freeze && countdown > 0 {
            if let region, CaptureSettings.shared.showRegionIndicator {
                let panel = RegionIndicatorPanel(region: region)
                panel.show()
                regionIndicatorPanel = panel
            }
            let completed = await waitForScreenshotCountdown(duration: countdown, screen: nil)
            dismissRegionIndicator()
            guard completed else { return nil }
        }
        isScreenshotCaptureInProgress = true
        AccessibilityAnnouncementService.shared.announceCaptureStart(for: .screenshot, countdownCompleted: countdown > 0)
        if let window {
            let captured = try await ScreenshotCapture.captureWindowImage(window)
            return (captured.image, captured.scaleFactor, nil)
        }
        guard let region else { return nil }
        if let frames {
            guard let frame = frames[region.displayID] else { throw ScreenshotReplacementError.missingDisplay }
            let screen = NSScreen.screens.first { CaptureRegion.fullScreen(for: $0)?.displayID == region.displayID }
            return (try frame.crop(region, currentScreenFrame: screen?.frame), frame.geometry.scale, region.displayID)
        }
        let captured = try await ScreenshotCapture.captureImageWithScale(region: region)
        return (captured.image, captured.scaleFactor, region.displayID)
    }

    private func waitForScreenshotCountdown(duration: Int, screen: NSScreen?) async -> Bool {
        defer { countdownWindow = nil }
        return await withCheckedContinuation { continuation in
            let window = CountdownWindow(duration: duration, onCancel: {
                continuation.resume(returning: false)
            }) {
                continuation.resume(returning: true)
            }
            countdownWindow = window
            window.show(on: screen)
        }
    }

    private func deliverScreenshot(
        _ image: CGImage,
        scaleFactor: CGFloat,
        displayID: CGDirectDisplayID? = nil,
        request: ScreenshotCaptureRequest,
        reopenPickerAfterClose: Bool
    ) throws -> Bool {
        let frame = ScreenshotRecoveryFrame(image: image, scaleFactor: scaleFactor, displayID: displayID, request: request)
        var temporaryFile = request.temporaryFile
        var sourceURL: URL
        var copiedInRecovery = false
        var savedInRecovery = false
        do {
            sourceURL = try writeScreenshot(
                image,
                scaleFactor: scaleFactor,
                encoding: request.encoding,
                temporaryFile: temporaryFile
            )
        } catch {
            temporaryFile?.discard()
            temporaryFile = nil
            let recovery = recoverScreenshotInMemory(
                image, scaleFactor: scaleFactor, request: request,
                initialError: error, requiresEditor: request.policy.openEditor,
                frame: frame
            )
            switch recovery {
            case let .useSource(source, copied, saved):
                sourceURL = source.0
                temporaryFile = source.1
                copiedInRecovery = copied
                savedInRecovery = saved
            case .finished:
                return false
            }
        }

        let remainingPolicy = ScreenshotOutputPolicy(
            saveToDisk: request.policy.saveToDisk && !savedInRecovery,
            copyToClipboard: request.policy.copyToClipboard && !copiedInRecovery,
            openEditor: request.policy.openEditor
        )
        guard remainingPolicy.destination != nil else {
            if savedInRecovery || copiedInRecovery {
                showScreenshotPreview(sourceURL: sourceURL, isTemporary: temporaryFile != nil, frame: frame)
            }
            temporaryFile?.discard()
            return false
        }

        return try ScreenshotOutputRouter.deliver(
            policy: remainingPolicy,
            recordSaved: {
                SaveService.shared.handleSavedFile(url: sourceURL, type: .screenshot, copyToClipboard: false)
            },
            copy: {
                self.copyScreenshotOutput(from: sourceURL, frame: frame)
            },
            recoverCopy: {
                self.recoverScreenshotCopy(
                    sourceURL: &sourceURL,
                    temporaryFile: &temporaryFile,
                    format: request.encoding.format,
                    willOpenEditor: remainingPolicy.openEditor,
                    frame: frame
                )
            },
            openEditor: {
                self.presentScreenshotEditorOrRecover(
                    sourceURL: sourceURL,
                    temporaryFile: temporaryFile,
                    format: request.encoding.format,
                    reopenPickerAfterClose: reopenPickerAfterClose,
                    frame: frame
                )
            },
            releaseTemporary: {
                temporaryFile?.discard()
                temporaryFile = nil
            },
            outputSucceeded: { frame.outputSuccess.recordOnce() },
            previewWithoutEditor: {
                self.showScreenshotPreview(sourceURL: sourceURL, isTemporary: temporaryFile != nil, frame: frame)
            }
        )
    }

    private func recoverScreenshotInMemory(
        _ image: CGImage,
        scaleFactor: CGFloat,
        request: ScreenshotCaptureRequest,
        initialError: Error,
        requiresEditor: Bool,
        frame: ScreenshotRecoveryFrame
    ) -> ScreenshotMemoryRecoveryResult<(URL, ScreenshotTemporaryFileLease?)> {
        screenshotRecoveryDepth += 1
        defer { finishScreenshotRecovery() }
        return ScreenshotMemoryRecovery.recover(
            initialError: initialError,
            requiresSave: request.policy.saveToDisk,
            requiresEditor: requiresEditor,
            choose: { error, copied in
                self.screenshotMemoryRecoveryAction(
                    error: error,
                    copied: copied,
                    requiresSave: request.policy.saveToDisk,
                    requiresEditor: requiresEditor
                )
            },
            retry: {
                let replacement: ScreenshotTemporaryFileLease?
                if request.policy.saveToDisk {
                    replacement = nil
                } else {
                    replacement = try TinyClipsTemporaryFiles.makeScreenshotLease(
                        fileExtension: request.encoding.format.rawValue,
                        root: request.temporaryRoot
                    )
                }
                do {
                    let url = try self.writeScreenshot(
                        image,
                        scaleFactor: scaleFactor,
                        encoding: request.encoding,
                        temporaryFile: replacement
                    )
                    if request.policy.saveToDisk { frame.outputSuccess.recordOnce() }
                    return (url, replacement)
                } catch {
                    replacement?.discard()
                    throw error
                }
            },
            copy: {
                let copied = SaveService.shared.copyImageToClipboard(ScreenshotCapture.clipboardImage(
                    image,
                    scaleFactor: scaleFactor,
                    options: request.encoding
                ))
                if copied { frame.outputSuccess.recordOnce() }
                return copied
            },
            saveAs: {
                guard let url = self.saveScreenshotRecoveryImage(
                    image,
                    scaleFactor: scaleFactor,
                    encoding: request.encoding,
                    frame: frame
                ) else { return nil }
                return (url, nil)
            }
        )
    }

    private func writeScreenshot(
        _ image: CGImage,
        scaleFactor: CGFloat,
        encoding: ScreenshotEncodingOptions,
        temporaryFile: ScreenshotTemporaryFileLease?
    ) throws -> URL {
        if let temporaryFile {
            return try ScreenshotCapture.saveImage(
                image, to: temporaryFile.url, scaleFactor: scaleFactor, options: encoding
            )
        }
        let outputURL = SaveService.shared.generateURL(
            for: .screenshot,
            fileExtension: encoding.format.rawValue
        )
        return try ScreenshotCapture.saveImage(
            image,
            to: outputURL,
            scaleFactor: scaleFactor,
            options: encoding
        )
    }

    private func screenshotMemoryRecoveryAction(
        error: String,
        copied: Bool,
        requiresSave: Bool,
        requiresEditor: Bool
    ) -> ScreenshotMemoryRecoveryAction {
        let problem = L10n.text("CaptureFeedbackPrepareFailed")
        AccessibilityAnnouncementService.shared.announceError(problem)
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = problem
        var detail = L10n.format("CaptureFeedbackInMemory", error)
        if copied {
            detail += "\n\n" + (requiresSave || requiresEditor
                ? L10n.text("CaptureFeedbackCopiedRetry")
                : L10n.text("CaptureFeedbackCopied"))
        } else if requiresEditor {
            detail += "\n\n" + L10n.text("CaptureFeedbackRetryToOpen")
        }
        alert.informativeText = detail
        _ = alert.addButton(withTitle: L10n.text("TrimRetry"))
        _ = alert.addButton(withTitle: L10n.text("NoticeCopy"))
        _ = alert.addButton(withTitle: L10n.text("NoticeSaveAsMac"))
        _ = alert.addButton(withTitle: L10n.text("EditorDiscardCapture"))
        let response = alert.runModal()
        switch response {
        case .alertFirstButtonReturn:
            return .retry
        case .alertSecondButtonReturn:
            return .copy
        case .alertThirdButtonReturn:
            return .saveAs
        case NSApplication.ModalResponse(
            rawValue: NSApplication.ModalResponse.alertFirstButtonReturn.rawValue + 3
        ):
            return .discard
        default:
            return .showAgain
        }
    }

    private enum ScreenshotRecoveryAction {
        case retry
        case saveAs
        case keep
        case discard
    }

    private func screenshotRecoveryAction(
        forEditor: Bool,
        sourceURL: URL,
        isTemporary: Bool,
        willOpenEditor: Bool = false
    ) -> ScreenshotRecoveryAction {
        let problem = forEditor
            ? L10n.text("CaptureFeedbackEditorFailed")
            : L10n.text("CaptureFeedbackClipboardFailed")
        AccessibilityAnnouncementService.shared.announceError(problem)
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = problem
        var detail = isTemporary
            ? L10n.format("CaptureFeedbackTemporaryOptions", sourceURL.path)
            : L10n.format("CaptureFeedbackSavedOptions", sourceURL.path)
        if willOpenEditor {
            detail += "\n\n" + L10n.text("CaptureFeedbackEditorWillOpen")
        }
        alert.informativeText = detail
        _ = alert.addButton(withTitle: forEditor
            ? L10n.text("CaptureFeedbackRetryEditor") : L10n.text("CaptureFeedbackRetryCopy"))
        _ = alert.addButton(withTitle: L10n.text("NoticeSaveAsMac"))
        let keepButton = alert.addButton(withTitle: isTemporary
            ? L10n.text("CaptureFeedbackKeepRecovery") : L10n.text("CaptureFeedbackKeepSaved"))
        keepButton.keyEquivalent = "\u{1b}"
        if isTemporary {
            _ = alert.addButton(withTitle: L10n.text("EditorDiscardCapture"))
        }
        switch alert.runModal() {
        case .alertFirstButtonReturn:
            return .retry
        case .alertSecondButtonReturn:
            return .saveAs
        case NSApplication.ModalResponse(
            rawValue: NSApplication.ModalResponse.alertFirstButtonReturn.rawValue + 3
        ) where isTemporary:
            return .discard
        default:
            return .keep
        }
    }

    private func keepScreenshotForRecovery(_ temporaryFile: ScreenshotTemporaryFileLease?) -> Bool {
        guard let temporaryFile else { return true }
        do {
            try temporaryFile.keepForRecovery()
            return true
        } catch {
            SaveService.shared.showError(L10n.format("CaptureFeedbackKeepFailed", error.localizedDescription))
            return false
        }
    }

    private func discardScreenshotForRecovery(_ temporaryFile: ScreenshotTemporaryFileLease?) -> Bool {
        guard let temporaryFile else { return false }
        do {
            try temporaryFile.discardExplicitly()
            return true
        } catch {
            SaveService.shared.showError(L10n.format("CaptureFeedbackDiscardFailed", error.localizedDescription))
            return false
        }
    }

    private func chooseScreenshotRecoveryDestination(
        format: ImageFormat, message: String = L10n.text("CaptureFeedbackChooseRecovery")
    ) -> URL? {
        let panel = NSSavePanel()
        panel.title = L10n.text("CaptureFeedbackSaveScreenshot")
        panel.message = message
        panel.nameFieldLabel = L10n.text("EditorFilename")
        panel.canCreateDirectories = true
        panel.allowedContentTypes = [format.utType]
        panel.directoryURL = SaveService.shared.outputDirectoryURL(for: .screenshot)
        panel.nameFieldStringValue = SaveService.shared.generatedFileName(
            for: .screenshot,
            fileExtension: format.rawValue
        )
        guard panel.runModal() == .OK, var destination = panel.url else { return nil }
        if destination.pathExtension.isEmpty {
            destination.appendPathExtension(format.rawValue)
        }
        guard TinyClipsTemporaryFiles.canSaveScreenshotPermanently(at: destination) else {
            SaveService.shared.showError(L10n.text("NoticeChoosePermanentFolder"))
            return nil
        }
        return destination
    }

    private func saveScreenshotRecoveryCopy(
        sourceURL: URL, format: ImageFormat, frame: ScreenshotRecoveryFrame? = nil
    ) -> URL? {
        guard let destination = chooseScreenshotRecoveryDestination(format: format) else { return nil }
        do {
            let data = try Data(contentsOf: sourceURL, options: .mappedIfSafe)
            try data.write(to: destination, options: .atomic)
            frame?.outputSuccess.recordOnce()
            SaveService.shared.handleSavedFile(url: destination, type: .screenshot, copyToClipboard: false)
            return destination
        } catch {
            SaveService.shared.showError(L10n.format("NoticeSaveScreenshotFailed", error.localizedDescription))
            return nil
        }
    }

    private func saveScreenshotRecoveryImage(
        _ image: CGImage,
        scaleFactor: CGFloat,
        encoding: ScreenshotEncodingOptions,
        frame: ScreenshotRecoveryFrame
    ) -> URL? {
        guard let destination = chooseScreenshotRecoveryDestination(format: encoding.format) else { return nil }
        do {
            let url = try ScreenshotCapture.saveImage(
                image, to: destination, scaleFactor: scaleFactor, options: encoding
            )
            frame.outputSuccess.recordOnce()
            SaveService.shared.handleSavedFile(url: url, type: .screenshot, copyToClipboard: false)
            return url
        } catch {
            SaveService.shared.showError(L10n.format("NoticeSaveScreenshotFailed", error.localizedDescription))
            return nil
        }
    }

    private func recoverScreenshotCopy(
        sourceURL: inout URL,
        temporaryFile: inout ScreenshotTemporaryFileLease?,
        format: ImageFormat,
        willOpenEditor: Bool = false,
        frame: ScreenshotRecoveryFrame? = nil
    ) -> ScreenshotCopyRecoveryResult {
        screenshotRecoveryDepth += 1
        defer { finishScreenshotRecovery() }
        while true {
            if let recovery = recoverUnavailableScreenshotSource(
                sourceURL: sourceURL, frame: frame,
                temporaryFile: temporaryFile, requiresEditor: willOpenEditor
            ) {
                temporaryFile = nil
                switch recovery {
                case .finished:
                    return .discarded
                case let .useSource(source, copied, saved):
                    sourceURL = source.0
                    temporaryFile = source.1
                    if copied || saved || copyScreenshotOutput(from: sourceURL, frame: frame) {
                        return .available
                    }
                    continue
                }
            }
            switch screenshotRecoveryAction(
                forEditor: false,
                sourceURL: sourceURL,
                isTemporary: temporaryFile != nil,
                willOpenEditor: willOpenEditor
            ) {
            case .retry:
                if copyScreenshotOutput(from: sourceURL, frame: frame) {
                    return .available
                }
            case .saveAs:
                if let savedURL = saveScreenshotRecoveryCopy(sourceURL: sourceURL, format: format, frame: frame) {
                    temporaryFile?.discard()
                    temporaryFile = nil
                    sourceURL = savedURL
                    return .available
                }
            case .keep:
                if keepScreenshotForRecovery(temporaryFile) {
                    return .retained
                }
            case .discard:
                if discardScreenshotForRecovery(temporaryFile) {
                    temporaryFile = nil
                    return .discarded
                }
            }
        }
    }

    private func presentScreenshotEditorOrRecover(
        sourceURL: URL,
        temporaryFile: ScreenshotTemporaryFileLease?,
        format: ImageFormat,
        reopenPickerAfterClose: Bool,
        frame: ScreenshotRecoveryFrame
    ) -> Bool {
        if tryShowScreenshotEditor(
            sourceURL: sourceURL,
            temporaryFile: temporaryFile,
            format: format,
            reopenPickerAfterClose: reopenPickerAfterClose,
            frame: frame
        ) {
            return true
        }
        return recoverScreenshotEditor(
            sourceURL: sourceURL,
            temporaryFile: temporaryFile,
            format: format,
            reopenPickerAfterClose: reopenPickerAfterClose,
            frame: frame
        )
    }

    private func tryShowScreenshotEditor(
        sourceURL: URL,
        temporaryFile: ScreenshotTemporaryFileLease?,
        format: ImageFormat,
        reopenPickerAfterClose: Bool,
        frame: ScreenshotRecoveryFrame
    ) -> Bool {
        guard let image = ImagePixelDensity.loadImage(contentsOf: sourceURL),
              image.cgImage(forProposedRect: nil, context: nil, hints: nil) != nil else {
            return false
        }
        let initialSaveURL: URL
        if let temporaryFile {
            initialSaveURL = temporaryFile.url.deletingLastPathComponent().appendingPathComponent(
                SaveService.shared.generatedFileName(for: .screenshot, fileExtension: format.rawValue)
            )
        } else {
            initialSaveURL = sourceURL
        }
        showScreenshotEditor(
            for: sourceURL,
            initialSaveURL: initialSaveURL,
            deleteSourceOnCancel: temporaryFile != nil,
            reopenPickerAfterClose: reopenPickerAfterClose,
            temporaryFile: temporaryFile,
            onPresentationFailure: { [self] in
                let presented = self.recoverScreenshotEditor(
                    sourceURL: sourceURL,
                    temporaryFile: temporaryFile,
                    format: format,
                    reopenPickerAfterClose: reopenPickerAfterClose,
                    frame: frame
                )
                if !presented {
                    self.editorWindowClosed { [weak self] in
                        if reopenPickerAfterClose,
                           CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: .screenshot) {
                            self?.showScreenshotPicker()
                        }
                    }
                }
            },
            onPresentationSuccess: { [weak self] in
                frame.outputSuccess.recordOnce()
                frame.image = nil
                self?.showScreenshotPreview(sourceURL: sourceURL, isTemporary: temporaryFile != nil, frame: frame, editorOpened: true)
            }
        )
        return true
    }

    private func showScreenshotPreview(sourceURL: URL, isTemporary: Bool, frame: ScreenshotRecoveryFrame, editorOpened: Bool = false) {
        let settings = CaptureSettings.shared
        guard settings.screenshotPreviewMode.shouldShow(editorOpened: editorOpened),
              !frame.previewPresented, !isRecording, scrollingCaptureSession == nil else {
            return
        }
        frame.previewPresented = true
        let format = frame.request.encoding.format
        let lease: ScreenshotTemporaryFileLease?
        do {
            if isTemporary {
                // The editor can delete its source on save or close. The preview owns a separate snapshot.
                let snapshot = try TinyClipsTemporaryFiles.makeScreenshotLease(fileExtension: format.rawValue)
                try FileManager.default.copyItem(at: sourceURL, to: snapshot.url)
                lease = snapshot
            } else {
                lease = nil
            }
        } catch {
            NSLog("Could not prepare screenshot preview: %@", error.localizedDescription)
            return
        }
        let url = lease?.url ?? sourceURL
        ScreenshotPreviewStack.shared.show(url: url, lease: lease, canAnnotate: true, displayID: frame.displayID,
                                           timeout: settings.screenshotPreviewTimeout, annotate: { [weak self] in
            guard let self else { return }
            // Focus the auto-opened editor if it still exists; otherwise open the preview's source.
            if ScreenshotEditorRegistry.shared.focusEditor(for: sourceURL) { return }
            guard FileManager.default.fileExists(atPath: url.path) else {
                SaveService.shared.showError(L10n.text("NoticeScreenshotUnavailable"))
                return
            }
            self.showScreenshotEditor(
                for: url,
                initialSaveURL: lease == nil ? url : url.deletingLastPathComponent().appendingPathComponent(
                    SaveService.shared.generatedFileName(for: .screenshot, fileExtension: format.rawValue)
                ),
                deleteSourceOnCancel: lease != nil,
                reopenPickerAfterClose: false,
                temporaryFile: lease
            )
        }, saveOrShow: { [weak self] in
            guard FileManager.default.fileExists(atPath: url.path) else {
                SaveService.shared.showError(L10n.text("NoticeScreenshotUnavailable"))
                return false
            }
            if lease == nil {
                NSWorkspace.shared.activateFileViewerSelecting([url])
                return true
            }
            guard let destination = self?.chooseScreenshotRecoveryDestination(
                format: format, message: L10n.text("CaptureFeedbackChooseCopy")
            ) else { return false }
            guard UTType(filenameExtension: destination.pathExtension.lowercased()) == format.utType else {
                SaveService.shared.showError(L10n.format("CaptureFeedbackChooseExtension", format.rawValue))
                return false
            }
            do {
                try Data(contentsOf: url, options: .mappedIfSafe).write(to: destination, options: .atomic)
                return true
            } catch {
                SaveService.shared.showError(L10n.format("NoticeSaveScreenshotFailed", error.localizedDescription))
                return false
            }
        })
    }

    private func recoverScreenshotEditor(
        sourceURL: URL,
        temporaryFile: ScreenshotTemporaryFileLease?,
        format: ImageFormat,
        reopenPickerAfterClose: Bool,
        frame: ScreenshotRecoveryFrame
    ) -> Bool {
        screenshotRecoveryDepth += 1
        defer { finishScreenshotRecovery() }
        while true {
            if let recovery = recoverUnavailableScreenshotSource(
                sourceURL: sourceURL, frame: frame, temporaryFile: temporaryFile, requiresEditor: true
            ) {
                switch recovery {
                case .finished:
                    return false
                case let .useSource(source, _, _):
                    return presentScreenshotEditorOrRecover(
                        sourceURL: source.0,
                        temporaryFile: source.1,
                        format: format,
                        reopenPickerAfterClose: reopenPickerAfterClose,
                        frame: frame
                    )
                }
            }
            switch screenshotRecoveryAction(
                forEditor: true,
                sourceURL: sourceURL,
                isTemporary: temporaryFile != nil
            ) {
            case .retry:
                if tryShowScreenshotEditor(
                    sourceURL: sourceURL,
                    temporaryFile: temporaryFile,
                    format: format,
                    reopenPickerAfterClose: reopenPickerAfterClose,
                    frame: frame
                ) {
                    return true
                }
            case .saveAs:
                if let saved = saveScreenshotRecoveryCopy(sourceURL: sourceURL, format: format, frame: frame) {
                    temporaryFile?.discard()
                    showScreenshotPreview(sourceURL: saved, isTemporary: false, frame: frame)
                    return false
                }
            case .keep:
                if keepScreenshotForRecovery(temporaryFile) {
                    if frame.outputSuccess.recorded {
                        showScreenshotPreview(sourceURL: sourceURL, isTemporary: temporaryFile != nil, frame: frame)
                    }
                    return false
                }
            case .discard:
                if discardScreenshotForRecovery(temporaryFile) {
                    return false
                }
            }
        }
    }

    private func recoverUnavailableScreenshotSource(
        sourceURL: URL,
        frame: ScreenshotRecoveryFrame?,
        temporaryFile: ScreenshotTemporaryFileLease?,
        requiresEditor: Bool
    ) -> ScreenshotMemoryRecoveryResult<(URL, ScreenshotTemporaryFileLease?)>? {
        ScreenshotUnavailableSourceRecovery.ifMissing(
            sourceExists: FileManager.default.fileExists(atPath: sourceURL.path),
            saveToDisk: frame?.request.policy.saveToDisk == true,
            recover: {
                temporaryFile?.discard()
                guard let frame, let image = frame.image else {
                    SaveService.shared.showError(L10n.text("CaptureFeedbackRecoveryUnavailable"))
                    return .finished
                }
                return recoverScreenshotInMemory(
                    image,
                    scaleFactor: frame.scaleFactor,
                    request: frame.request,
                    initialError: ScreenshotTemporaryFileError.missingImage,
                    requiresEditor: requiresEditor,
                    frame: frame
                )
            },
            recordSavedRetry: { source in
                SaveService.shared.handleSavedFile(
                    url: source.0, type: .screenshot, copyToClipboard: false
                )
            }
        )
    }

    private func retainScreenshotAfterUnexpectedClose(
        _ temporaryFile: ScreenshotTemporaryFileLease,
        format: ImageFormat
    ) {
        screenshotRecoveryDepth += 1
        defer { finishScreenshotRecovery() }
        while FileManager.default.fileExists(atPath: temporaryFile.url.path) {
            do {
                try temporaryFile.keepForRecovery()
                let message = L10n.format("NoticeScreenshotKept", temporaryFile.url.path)
                AccessibilityAnnouncementService.shared.announce(message, priority: .high)
                SaveService.shared.showNotice(message)
                return
            } catch {
                let problem = L10n.text("CaptureFeedbackRecoveryFailed")
                AccessibilityAnnouncementService.shared.announceError(problem)
                let alert = NSAlert()
                alert.alertStyle = .warning
                alert.messageText = problem
                alert.informativeText = L10n.format("CaptureFeedbackRecoveryOptions", error.localizedDescription)
                _ = alert.addButton(withTitle: L10n.text("TrimRetry"))
                _ = alert.addButton(withTitle: L10n.text("NoticeSaveAsMac"))
                _ = alert.addButton(withTitle: L10n.text("EditorDiscardCapture"))
                switch alert.runModal() {
                case .alertSecondButtonReturn:
                    if saveScreenshotRecoveryCopy(sourceURL: temporaryFile.url, format: format) != nil {
                        temporaryFile.discard()
                        return
                    }
                case .alertThirdButtonReturn:
                    if discardScreenshotForRecovery(temporaryFile) { return }
                default:
                    break
                }
            }
        }
        SaveService.shared.showError(L10n.text("CaptureFeedbackRecoveryUnavailable"))
    }

    private func copyScreenshotOutput(from url: URL, frame: ScreenshotRecoveryFrame?) -> Bool {
        let copied = SaveService.shared.copyScreenshotToClipboard(from: url)
        if copied { frame?.outputSuccess.recordOnce() }
        return copied
    }

    private func finishScreenshotRecovery() {
        screenshotRecoveryDepth -= 1
        scheduleStoreReviewWhenCaptureIsIdle()
    }

    /// Starts setting up a video recording. `forStudio` makes it a Studio recording: the screen
    /// and the camera are kept as separate layers and the Studio editor opens when it ends.
    func startVideoRecording(forStudio: Bool = false) {
        closeCapturePickerIfReplaced(by: forStudio ? .studio : .video)
        guard !isCaptureActionInProgress else { return }
        setUpVideoRecording(forStudio: forStudio)
    }

    /// Studio Recording…, from the menu bar or its hotkey. Unless the user said not to ask, it
    /// first asks how to start: record now, plan a video, start a plan from a template, or
    /// continue a planned project. Agent commands start recordings directly and never ask.
    func startStudio() {
        closeCapturePickerIfReplaced(by: .studio)
        guard !isRecording, !isCaptureActionInProgress else { return }
        guard CaptureSettings.shared.studioAskHowToStart else {
            startVideoRecording(forStudio: true)
            return
        }
        if let open = studioStartPanel {
            open.present()
            return
        }
        let panel = StudioStartPanel { [weak self] result in
            // The chooser closes once this returns; act on the choice after that.
            DispatchQueue.main.async {
                guard let self else { return }
                self.studioStartPanel = nil
                guard let result else { return }
                if result.dontAskAgain {
                    CaptureSettings.shared.studioAskHowToStart = false
                }
                self.startStudio(result.choice)
            }
        }
        studioStartPanel = panel
        panel.present()
    }

    private func startStudio(_ choice: StudioStartChoice) {
        let templateID: String?
        let notice: String?
        switch choice {
        case .recordNow:
            // A recording may have started while the chooser was open.
            guard !isRecording, !isCaptureActionInProgress else { return }
            startVideoRecording(forStudio: true)
            return
        case .continuePlan(let projectID):
            StudioWindowRegistry.shared.open(projectID: projectID)
            return
        case .openProject(let url):
            StudioWindowRegistry.shared.openProjectFile(at: url)
            return
        case .planBlank:
            (templateID, notice) = (nil, nil)
        case .template(let id, let templateNotice):
            (templateID, notice) = (id, templateNotice)
        }
        let style = StudioStyleCatalog.shared.defaultStyle()?.style
        let version = Self.appVersionString()
        Task { @MainActor in
            let result: Result<(String, String?), Error> = await Task.detached(priority: .userInitiated) {
                Result {
                    let read = try templateID.map { try StudioPlanTemplateStore.makeDefault().get($0) }
                    let project = try StudioProjectStore.shared.createPlannedProject(
                        name: "", template: read?.template, style: style, appVersion: version)
                    return (project.id, notice ?? read?.warningMessage)
                }
            }.value
            switch result {
            case .success(let (projectID, message)):
                StudioWindowRegistry.shared.open(projectID: projectID)
                if let message {
                    SaveService.shared.showNotice(message, studioProjectID: projectID)
                }
            case .failure(let error):
                SaveService.shared.showError(templateID == nil
                    ? L10n.format("CaptureFeedbackPlanFailed", error.localizedDescription)
                    : L10n.format("CaptureFeedbackTemplateFailed", error.localizedDescription))
            }
        }
    }

    /// Uses the interactive Studio setup, but returns the take instead of opening another editor.
    /// With a plan segment, its capture intent picks the target when it matches exactly one, its
    /// script feeds the teleprompter, and its device choices apply to this recording only.
    func recordStudioSegment(_ segment: StudioSegmentRecordingRequest? = nil) async throws -> StudioProject? {
        guard !isAnyCaptureInProgress, !isCaptureWorkActive else {
            throw StudioEditorInputError(L10n.text("CaptureFeedbackSegmentBusy"))
        }
        return try await withCheckedThrowingContinuation { continuation in
            studioSegmentReceiver = .editor(continuation)
            activeStudioSegment = segment
            studioSegmentResolution = nil
            setUpVideoRecording(forStudio: true)
        }
    }

    /// Records a camera-only take of a plan segment: the user confirms the camera and microphone
    /// first, and the finished .mp4 is returned (nil when cancelled or discarded). The caller owns
    /// the file. It needs no screen target and no Screen Recording permission.
    func recordStudioCameraTake(_ request: StudioSegmentRecordingRequest) async throws -> URL? {
        guard !isAnyCaptureInProgress, !isCaptureWorkActive else {
            throw StudioEditorInputError(L10n.text("CaptureFeedbackSegmentBusy"))
        }
        let session = CameraTakeSession(request: request)
        cameraTakeSession = session
        defer { cameraTakeSession = nil }
        return try await session.run()
    }

    private static func automationRecordingFailure(_ error: Error) -> AutomationError {
        if case CaptureError.windowUnavailable = error {
            return AutomationError(.notFound, CaptureError.automationMessage(error))
        }
        return error as? AutomationError ?? AutomationError(.internal, CaptureError.automationMessage(error))
    }

    private func finishStudioSegment(_ result: Result<StudioProject?, Error>) {
        guard let receiver = studioSegmentReceiver else { return }
        studioSegmentReceiver = nil
        studioSegmentInputError = nil
        activeStudioSegment = nil
        studioSegmentResolution = nil
        automationSegmentScript = nil
        switch receiver {
        case .editor(let continuation):
            continuation.resume(with: result)
        case .automation:
            if case .failure(let error) = result {
                automationRecordingError = Self.automationRecordingFailure(error)
            }
        }
    }

    private func setUpVideoRecording(forStudio: Bool) {
        activeRecordingWasStartedByAutomation = false
        pendingVideoIsForStudio = forStudio

        isCapturePreparationInProgress = true
        let cursorScreen = screenUnderMouseCursor()
        Task {
            defer { isCapturePreparationInProgress = false }
            guard await prepareForNewCaptureRequest() else {
                finishStudioSegment(.failure(StudioEditorInputError(L10n.text("CaptureFeedbackCaptureBusy"))))
                return
            }
            guard await PermissionManager.shared.checkPermission() else {
                finishStudioSegment(.failure(StudioEditorInputError(L10n.text("NoticeEnableScreenRecording"))))
                return
            }
            guard !isOCRInFlight else {
                finishStudioSegment(.failure(StudioEditorInputError(L10n.text("CaptureFeedbackTextBusy"))))
                return
            }
            let settings = CaptureSettings.shared
            if let segment = activeStudioSegment, studioSegmentReceiver != nil {
                let environment = studioSegmentEnvironment(for: segment.segment)
                let resolution = StudioSegmentIntentResolver.resolve(segment.segment, in: environment.candidates)
                studioSegmentResolution = resolution
                // A camera segment has no screen target: this screen flow treats it as "ask".
                if resolution.mode != .ask, resolution.mode != .camera {
                    await performStudioSegmentSetup(resolution, environment: environment, cursorScreen: cursorScreen)
                    return
                }
            }
            if settings.shouldShowCapturePicker(for: .video) {
                showRecordingPicker(for: .video, cursorScreen: cursorScreen, forSegment: studioSegmentReceiver != nil)
            } else {
                await performRecordingSetup(
                    type: .video,
                    mode: .region,
                    countdownEnabled: settings.videoCountdownEnabled,
                    countdownDuration: settings.videoCountdownDuration,
                    videoTimeLimitMinutes: settings.videoRecordingTimeLimitMinutes,
                    shouldReturnToPicker: false,
                    cursorScreen: cursorScreen
                )
            }
        }
    }

    func startAutomationVideoRecording(
        forStudio: Bool,
        target: CaptureTarget,
        devices: AutomationRecordingDevices,
        validateStart: @escaping @MainActor () throws -> Void = {},
        segmentID: String? = nil,
        segmentScript: String? = nil,
        onStudioSegment: (@MainActor (String) async throws -> Void)? = nil
    ) async throws {
        guard !isCaptureActionInProgress, onStudioSegment == nil || !isAnyCaptureInProgress else {
            throw AutomationError(.busy, "Tiny Clips is already capturing or recording.")
        }
        if onStudioSegment != nil, !forStudio {
            throw AutomationError(.invalidParams, "Recording a timeline segment requires Studio recording.")
        }
        isCapturePreparationInProgress = true
        defer { isCapturePreparationInProgress = false }
        guard await prepareForNewCaptureRequest() else {
            throw AutomationError(.busy, "Tiny Clips is already capturing or recording.")
        }
        try validateStart()
        guard PermissionManager.shared.hasScreenRecordingPermission() else {
            throw AutomationError(.permissionRequired, "Screen Recording permission is not granted.")
        }
        try devices.requireCurrentAuthorization()
        automationRecordingError = nil
        automationStudioTake = nil
        automationStudioTakeSegment = nil
        if let segmentID { automationStudioTakeSegment = (segmentID: segmentID, takeID: nil) }
        automationSegmentScript = onStudioSegment == nil ? nil : segmentScript

        let settings = CaptureSettings.shared
        pendingVideoIsForStudio = forStudio
        shouldReturnToPickerAfterRecording = false
        showRecordingOutline(for: target)

        let microphones = devices.microphone ? MicrophoneDeviceCatalog.availableOptions() : []
        let microphoneID = settings.selectedMicrophoneID.isEmpty
            || microphones.contains(where: { $0.id == settings.selectedMicrophoneID })
            ? settings.selectedMicrophoneID
            : ""
        let webcams = devices.camera ? WebcamDeviceCatalog.availableOptions() : []
        let webcamID = settings.selectedWebcamID.isEmpty
            || webcams.contains(where: { $0.id == settings.selectedWebcamID })
            ? settings.selectedWebcamID
            : ""
        activeRecordingWasStartedByAutomation = true
        studioSegmentReceiver = onStudioSegment.map { .automation(validate: validateStart, attach: $0) }
        beginVideoRecording(
            target: target,
            systemAudio: settings.recordAudio,
            microphone: devices.microphone,
            selectedMicrophoneID: microphoneID,
            webcamSelection: StartRecordingPanel.WebcamSelection(
                enabled: devices.camera,
                deviceID: webcamID,
                shape: settings.webcamShape,
                corner: settings.webcamCorner,
                size: settings.webcamSize
            ),
            mouseClicksEnabled: pendingVideoIsForStudio
                ? settings.studioShowClickHighlights
                : settings.shouldShowMouseClickVisuals(for: .video),
            timeLimitMinutes: settings.videoRecordingTimeLimitMinutes,
            countdownEnabled: settings.videoCountdownEnabled,
            countdownDuration: settings.videoCountdownDuration,
            studioModeEnabled: pendingVideoIsForStudio,
            automationDevices: devices
        )
    }

    func startAutomationGifRecording(target: CaptureTarget) async throws {
        guard !isCaptureActionInProgress else {
            throw AutomationError(.busy, "Tiny Clips is already capturing or recording.")
        }
        isCapturePreparationInProgress = true
        defer { isCapturePreparationInProgress = false }
        guard await prepareForNewCaptureRequest() else {
            throw AutomationError(.busy, "Tiny Clips is already capturing or recording.")
        }
        guard PermissionManager.shared.hasScreenRecordingPermission() else {
            throw AutomationError(.permissionRequired, "Screen Recording permission is not granted.")
        }

        let settings = CaptureSettings.shared
        shouldReturnToPickerAfterRecording = false
        showRecordingOutline(for: target)
        activeRecordingWasStartedByAutomation = true
        // Agents stop GIFs themselves; Manual still ends at the capacity limit.
        beginGifRecording(
            target: target,
            mouseClicksEnabled: settings.shouldShowMouseClickVisuals(for: .gif),
            duration: .manual,
            countdownEnabled: settings.gifCountdownEnabled,
            countdownDuration: settings.gifCountdownDuration
        )
    }

    func resolveAutomationCaptureTarget(_ target: AutomationCaptureTarget) async throws -> CaptureTarget {
        switch target {
        case .screen(let displayID):
            let display = try AutomationCaptureEnvironment.display(displayID)
            return CaptureTarget(
                region: CaptureRegion(
                    sourceRect: CGRect(origin: .zero, size: display.pointSize),
                    displayID: display.displayID,
                    scaleFactor: display.scaleFactor
                ),
                studioCaptureKind: .display
            )
        case .region(let displayID, let pixelRect):
            let display = try AutomationCaptureEnvironment.display(displayID)
            let sourceRect = try AutomationCaptureTargets.sourceRect(forPixelRect: pixelRect, on: display)
            return CaptureTarget(
                region: CaptureRegion(
                    sourceRect: sourceRect,
                    displayID: display.displayID,
                    scaleFactor: display.scaleFactor
                ).pixelAligned(),
                studioCaptureKind: .region
            )
        case .window(let windowID):
            let window = try await AutomationCaptureEnvironment.window(windowID)
            guard let target = CaptureTarget(window: window) else {
                throw AutomationError(.notFound, "That window is not on a capturable display.")
            }
            return target
        case .windowArea(let windowID):
            let window = try await AutomationCaptureEnvironment.window(windowID)
            guard let selection = WindowAreaCaptureResolver.resolve(window: window) else {
                throw AutomationError(.notFound, "That window does not overlap a capturable display.")
            }
            return CaptureTarget(
                region: selection.region,
                studioCaptureKind: .window,
                windowAreaSelection: selection
            )
        }
    }

    private func beginVideoRecording(
        target: CaptureTarget,
        systemAudio: Bool,
        microphone: Bool,
        selectedMicrophoneID: String,
        webcamSelection: StartRecordingPanel.WebcamSelection,
        mouseClicksEnabled: Bool,
        timeLimitMinutes: Int,
        countdownEnabled: Bool,
        countdownDuration: Int,
        studioModeEnabled: Bool = false,
        recordShortcuts: Bool = false,
        automationDevices: AutomationRecordingDevices? = nil
    ) {
        let settings = CaptureSettings.shared
        let doRecord = { [weak self] in
            guard let self, let sessionID = self.reserveRecordingSession() else { return }
            self.isRecordingSetupInProgress = true
            AccessibilityAnnouncementService.shared.announceCaptureStart(
                for: .video,
                countdownCompleted: countdownEnabled
            )
            Task {
                defer {
                    if !self.isRecording {
                        self.isRecordingSetupInProgress = false
                    }
                }
                let webcamEnabled = webcamSelection.enabled
                let isStudioRecording = studioModeEnabled
                let studioCoordinator: StudioRecordingCoordinator?
                do {
                    try self.studioSegmentReceiver?.validateStart()
                    try automationDevices?.requireCurrentAuthorization()
                    if isStudioRecording {
                        studioCoordinator = try StudioRecordingCoordinator(
                            captureRegion: target.region,
                            captureKind: target.studioCaptureKind,
                            windowID: target.window?.windowID,
                            initialCameraCorner: StudioRecordingCoordinator.studioAnchor(from: webcamSelection.corner),
                            clickVisualsEnabled: mouseClicksEnabled,
                            frameRate: settings.videoFrameRate,
                            drawsPointer: true
                        )
                    } else {
                        studioCoordinator = nil
                    }
                } catch {
                    if automationDevices != nil {
                        self.automationRecordingError = error as? AutomationError
                            ?? AutomationError(.internal, CaptureError.automationMessage(error))
                    }
                    self.activeRecordingWasStartedByAutomation = false
                    self.applyRecordingTrigger(.abandon)
                    if self.studioSegmentReceiver != nil {
                        self.finishStudioSegment(.failure(error))
                    } else {
                        SaveService.shared.showError(L10n.format("NoticeVideoStartFailed", error.localizedDescription))
                    }
                    // Nothing is being recorded, so the outline of the region must not stay up.
                    self.dismissRegionIndicator()
                    return
                }

                let shouldSaveImmediately = !settings.showTrimmer || settings.saveImmediatelyVideo
                let url: URL
                if let studioCoordinator {
                    url = studioCoordinator.screenURL
                } else if shouldSaveImmediately {
                    url = SaveService.shared.generateURL(for: .video)
                } else {
                    url = TinyClipsTemporaryFiles.makeURL(fileExtension: CaptureType.video.fileExtension)
                }
                let webcamOutputURL = webcamEnabled
                    ? (studioCoordinator?.cameraURL ?? self.webcamCompanionURL(for: url))
                    : nil
                self.activeWebcamOverlaySelection = webcamEnabled ? webcamSelection : nil
                self.webcamPositionEvents = webcamEnabled
                    ? [.init(time: .zero, corner: webcamSelection.corner)]
                    : []

                let recorder = VideoRecorder()
                let webcamRecorder = WebcamRecorder()
                do {
                    self.didShowVideoCodecFallbackNotice = false
                    self.didShowMicrophoneError = false
                    self.debugRecordingLifecycle("Starting video session \(sessionID)")
                    let captureManager = self
                    recorder.onStreamFailure = { [weak captureManager] error in
                        DiagnosticReporting.reportFailure(.recordingFinish, stage: .stream, error: error)
                        let message = error.localizedDescription
                        Task { @MainActor [weak captureManager] in
                            captureManager?.handleStreamFailure(
                                for: sessionID,
                                type: .video,
                                message: message
                            )
                        }
                    }
                    recorder.onWriterFailure = { [weak captureManager] error in
                        DiagnosticReporting.reportFailure(.recordingFinish, stage: .writer, error: error)
                        let message = error.localizedDescription
                        Task { @MainActor [weak captureManager] in
                            captureManager?.handleWriterFailure(for: sessionID, message: message)
                        }
                    }
                    recorder.onMicrophoneLevel = { [weak captureManager] level in
                        DispatchQueue.main.async { [weak captureManager] in
                            captureManager?.microphoneLevel = level
                        }
                    }
                    recorder.onMicrophoneWarning = { [weak captureManager] warning in
                        DispatchQueue.main.async { [weak captureManager] in
                            captureManager?.microphoneWarningMessage = warning
                        }
                    }
                    recorder.onMicrophoneDeviceName = { [weak captureManager] name in
                        DispatchQueue.main.async { [weak captureManager] in
                            captureManager?.activeMicrophoneName = name.isEmpty ? nil : name
                        }
                    }
                    recorder.onMicrophoneError = { [weak captureManager] message in
                        DispatchQueue.main.async { [weak captureManager] in
                            guard let captureManager, captureManager.activeRecordingSessionID == sessionID else { return }
                            captureManager.didShowMicrophoneError = true
                            captureManager.microphoneWarningMessage = message
                            if automationDevices != nil {
                                captureManager.automationRecordingError = AutomationError(.internal, message)
                            }
                            if let receiver = captureManager.studioSegmentReceiver {
                                captureManager.studioSegmentInputError = StudioEditorInputError(
                                    receiver.isAutomation
                                        ? "The microphone recording failed: \(message)"
                                        : L10n.format("NoticeMicrophoneRecordingFailed", message)
                                )
                            }
                            SaveService.shared.showRecordingError(L10n.format("NoticeMicrophoneError", message))
                        }
                    }
                    recorder.onVideoCodecFallback = { [weak captureManager] message in
                        Task { @MainActor [weak captureManager] in
                            captureManager?.showVideoCodecFallbackNoticeOnce(message)
                        }
                    }
                    webcamRecorder.onWebcamDeviceName = { [weak captureManager] name in
                        DispatchQueue.main.async { [weak captureManager] in
                            captureManager?.activeWebcamName = name.isEmpty ? nil : name
                        }
                    }
                    webcamRecorder.onWebcamError = { [weak captureManager] message in
                        DispatchQueue.main.async { [weak captureManager] in
                            // Once Stop owns the session, it reports the webcam writer's result.
                            guard let captureManager, captureManager.activeRecordingSessionID == sessionID else { return }
                            if let receiver = captureManager.studioSegmentReceiver {
                                captureManager.studioSegmentInputError = StudioEditorInputError(
                                    receiver.isAutomation
                                        ? "The camera recording failed."
                                        : L10n.format("NoticeCameraRecordingFailed", message)
                                )
                            }
                            SaveService.shared.showRecordingError(L10n.format("NoticeWebcamError", message))
                        }
                    }
                    webcamRecorder.onVideoCodecFallback = { [weak captureManager] message in
                        Task { @MainActor [weak captureManager] in
                            captureManager?.showVideoCodecFallbackNoticeOnce(message)
                        }
                    }

                    self.videoRecorder = recorder
                    self.webcamRecorder = nil
                    self.studioRecordingCoordinator = studioCoordinator
                    self.recordingMoments = []
                    self.canMarkRecordingMoments = !self.activeRecordingWasStartedByAutomation
                        && (isStudioRecording || (self.studioSegmentReceiver == nil && CaptureSettings.shared.showTrimmer))
                    self.activeRecordingRequest = .video(
                        target: target,
                        systemAudio: systemAudio,
                        microphone: microphone,
                        selectedMicrophoneID: selectedMicrophoneID,
                        webcamSelection: webcamSelection,
                        mouseClicksEnabled: mouseClicksEnabled,
                        timeLimitMinutes: timeLimitMinutes,
                        studioModeEnabled: isStudioRecording,
                        recordShortcuts: recordShortcuts && automationDevices == nil,
                        automationDevices: automationDevices
                    )
                    self.activeMouseClickCaptureEnabledOverride = isStudioRecording || mouseClicksEnabled
                    self.startMouseClickMonitoringIfNeeded(for: .video, target: target)
                    studioCoordinator?.startCursorSampling(
                        timeProvider: { recorder.currentTimelineTimeIfStarted() },
                        isPaused: { [weak self = self] in self?.isRecordingPaused ?? true }
                    )
                    let captureShortcuts = recordShortcuts && automationDevices == nil
                        && (studioCoordinator?.startShortcutCapture(time: { [weak self = self, weak recorder] in
                           guard let self, self.activeRecordingSessionID == sessionID, !self.isRecordingPaused else { return nil }
                           return recorder?.currentTimelineTimeIfStarted()?.seconds
                       }) == true)
                    if recordShortcuts, studioCoordinator != nil, !captureShortcuts {
                        SaveService.shared.showNotice(L10n.text("CaptureFeedbackShortcutUnavailable"))
                    }
                    self.recordingMicrophoneEnabled = false
                    self.recordingSystemAudioEnabled = false
                    self.isRecordingSystemAudioMuted = false
                    self.isRecordingMicrophoneMuted = false
                    self.microphoneWarningMessage = nil
                    self.microphoneLevel = 0
                    self.activeMicrophoneName = nil
                    self.activeWebcamName = nil
                    self.lastVideoRecordingArtifacts = nil

                    let teleprompterWindow = await self.prepareTeleprompterIfNeeded(
                        region: target.region,
                        sessionID: sessionID
                    )
                    let stopPanelWindow = await self.prepareStopPanelExclusionIfNeeded(sessionID: sessionID)
                    guard self.activeRecordingSessionID == sessionID,
                          self.videoRecorder === recorder else {
                        return
                    }
                    try self.studioSegmentReceiver?.validateStart()
                    try automationDevices?.requireCurrentAuthorization()
                    try await recorder.start(
                        target: target,
                        alwaysExcludedWindows: [teleprompterWindow, stopPanelWindow].compactMap { $0 },
                        outputURL: url,
                        recordSystemAudio: systemAudio,
                        recordMicrophone: microphone,
                        selectedMicrophoneID: selectedMicrophoneID,
                        requestMicrophonePermission: automationDevices == nil,
                        showsCursor: !(studioCoordinator?.drawsPointer ?? false),
                        keepsFinalScreenFrame: captureShortcuts
                    )
                    guard self.activeRecordingSessionID == sessionID,
                          self.videoRecorder === recorder else {
                        return
                    }
                    self.adoptResolvedRecordingRegion(recorder.resolvedRegion)
                    if CaptureSettings.shared.preventDisplaySleepWhileRecording {
                        try self.idleSleepAssertion.begin()
                    }
                    self.debugRecordingLifecycle("Video session \(sessionID) started")
                    self.recordingSystemAudioEnabled = recorder.isSystemAudioCaptureActive
                    self.recordingMicrophoneEnabled = recorder.isMicrophoneCaptureActive
                    self.teleprompterPanel?.reveal()
                    if self.isRecordingPaused {
                        self.teleprompterPanel?.pause()
                    } else {
                        self.teleprompterPanel?.resume()
                    }

                    if webcamEnabled, let webcamOutputURL {
                        do {
                            let companionVideoCodec = recorder.videoCodecForCompanionWriters
                            try await webcamRecorder.start(
                                outputURL: webcamOutputURL,
                                selectedWebcamID: webcamSelection.deviceID,
                                // Keep the companion webcam track aligned with the completed screen writer setup.
                                videoCodec: companionVideoCodec,
                                requestPermission: automationDevices == nil
                            )
                            guard self.activeRecordingSessionID == sessionID else {
                                await webcamRecorder.cancel()
                                return
                            }
                            self.webcamRecorder = webcamRecorder
                            self.showWebcamPreview(
                                session: webcamRecorder.previewSession,
                                selection: webcamSelection,
                                region: target.region
                            )
                            self.debugRecordingLifecycle("Webcam session started at \(webcamOutputURL.path)")
                        } catch {
                            guard self.activeRecordingSessionID == sessionID else {
                                return
                            }
                            self.webcamRecorder = nil
                            self.activeWebcamName = nil
                            self.activeWebcamOverlaySelection = nil
                            self.webcamPositionEvents = []
                            if automationDevices != nil {
                                self.automationRecordingError = error as? AutomationError
                                    ?? AutomationError(.internal, CaptureError.automationMessage(error))
                            }
                            if self.studioSegmentReceiver != nil {
                                self.studioSegmentInputError = error
                            }
                            SaveService.shared.showError(L10n.format("NoticeWebcamStartFailed", error.localizedDescription))
                        }
                    }

                    guard self.recordingLifecycle.apply(.start, sessionID: sessionID) else { return }
                    self.isRecordingSetupInProgress = false
                    self.showStopPanel()
                    self.scheduleVideoAutoStopIfNeeded(timeLimitMinutes: timeLimitMinutes, sessionID: sessionID)
                } catch {
                    // A stop, discard or restart already owns cleanup for this recorder.
                    guard self.activeRecordingSessionID == sessionID else { return }
                    DiagnosticReporting.reportFailure(.recordingStart, stage: .start, error: error)
                    if automationDevices != nil {
                        self.automationRecordingError = Self.automationRecordingFailure(error)
                    }
                    self.endIdleSleepAssertion()
                    self.isRecordingSetupInProgress = true
                    self.cancelVideoAutoStopTask()
                    _ = self.stopMouseClickMonitoring()
                    self.activeMouseClickCaptureEnabledOverride = nil
                    self.resetRecordingAudioStatus()
                    self.activeWebcamName = nil
                    self.applyRecordingTrigger(.abandon)
                    _ = self.takeRecordingMoments()
                    self.activeRecordingRequest = nil
                    self.activeRecordingWasStartedByAutomation = false
                    self.dismissRegionIndicator()
                    self.dismissTeleprompter()
                    self.dismissStopPanel()
                    self.videoRecorder = nil
                    self.webcamRecorder = nil
                    self.studioRecordingCoordinator = nil
                    self.activeWebcamOverlaySelection = nil
                    self.webcamPositionEvents = []
                    self.debugRecordingLifecycle("Video session failed to start: \(error.localizedDescription)")
                    await recorder.cancel()
                    await webcamRecorder.cancel()
                    studioCoordinator?.deleteUnfinishedProject()
                    if self.studioSegmentReceiver != nil {
                        self.finishStudioSegment(.failure(error))
                    } else {
                        SaveService.shared.showError(L10n.format("NoticeVideoFailed", error.localizedDescription))
                    }
                }
            }
        }

        beginRecordingTake(countdown: countdownEnabled)
        showCountdownThen(
            for: .video,
            countdownEnabled: countdownEnabled,
            countdownDuration: countdownDuration,
            action: doRecord
        )
    }

    func startGifRecording() {
        closeCapturePickerIfReplaced(by: .gif)
        guard !isCaptureActionInProgress else { return }
        activeRecordingWasStartedByAutomation = false

        isCapturePreparationInProgress = true
        let cursorScreen = screenUnderMouseCursor()
        Task {
            defer { isCapturePreparationInProgress = false }
            guard await prepareForNewCaptureRequest() else { return }
            guard await PermissionManager.shared.checkPermission() else { return }
            guard !isOCRInFlight else { return }
            let settings = CaptureSettings.shared
            if settings.shouldShowCapturePicker(for: .gif) {
                showRecordingPicker(for: .gif, cursorScreen: cursorScreen)
            } else {
                await performRecordingSetup(
                    type: .gif,
                    mode: .region,
                    countdownEnabled: settings.gifCountdownEnabled,
                    countdownDuration: settings.gifCountdownDuration,
                    videoTimeLimitMinutes: settings.videoRecordingTimeLimitMinutes,
                    shouldReturnToPicker: false,
                    cursorScreen: cursorScreen
                )
            }
        }
    }

    private func beginGifRecording(
        target: CaptureTarget,
        mouseClicksEnabled: Bool,
        duration: GifTakeDuration,
        countdownEnabled: Bool,
        countdownDuration: Int
    ) {
        resetRecordingAudioStatus()
        let doRecord = { [weak self] in
            guard let self, let sessionID = self.reserveRecordingSession() else { return }
            self.isRecordingSetupInProgress = true
            AccessibilityAnnouncementService.shared.announceCaptureStart(
                for: .gif,
                countdownCompleted: countdownEnabled
            )
            Task {
                defer {
                    if !self.isRecording {
                        self.isRecordingSetupInProgress = false
                    }
                }
                let writer = GifWriter()
                do {
                    self.debugRecordingLifecycle("Starting GIF session \(sessionID)")
                    let captureManager = self
                    writer.onStreamFailure = { [weak captureManager] error in
                        DiagnosticReporting.reportFailure(.recordingFinish, stage: .stream, error: error)
                        let message = error.localizedDescription
                        Task { @MainActor [weak captureManager] in
                            captureManager?.handleStreamFailure(
                                for: sessionID,
                                type: .gif,
                                message: message
                            )
                        }
                    }
                    writer.onLimitReached = { [weak captureManager, weak writer] reason in
                        MainActor.assumeIsolated {
                            guard let captureManager, let writer else { return }
                            captureManager.handleGifLimitReached(for: sessionID, writer: writer, reason: reason)
                        }
                    }
                    self.gifWriter = writer
                    self.activeRecordingRequest = .gif(target: target, mouseClicksEnabled: mouseClicksEnabled, duration: duration)
                    self.activeMouseClickCaptureEnabledOverride = mouseClicksEnabled
                    self.startMouseClickMonitoringIfNeeded(for: .gif, target: target)

                    try await writer.start(target: target, duration: duration)
                    guard self.gifWriter === writer, self.activeRecordingSessionID == sessionID else { return }
                    self.adoptResolvedRecordingRegion(writer.resolvedRegion)
                    if CaptureSettings.shared.preventDisplaySleepWhileRecording {
                        try self.idleSleepAssertion.begin()
                    }
                    guard self.recordingLifecycle.apply(.start, sessionID: sessionID) else { return }
                    self.isRecordingSetupInProgress = false
                    self.startGifLimitUpdates(for: writer)
                    if let plan = writer.activePlan {
                        AccessibilityAnnouncementService.shared.announce(
                            Self.gifStartAnnouncement(for: plan), priority: .medium
                        )
                    }
                    self.debugRecordingLifecycle("GIF session \(sessionID) started")
                    self.showStopPanel()
                } catch {
                    // A stop, or a restart's new writer, already owns cleanup for this take.
                    guard self.activeRecordingSessionID == sessionID, self.gifWriter === writer else {
                        await writer.cancel()
                        return
                    }
                    DiagnosticReporting.reportFailure(.recordingStart, stage: .start, error: error)
                    self.endIdleSleepAssertion()
                    await writer.cancel()
                    guard self.activeRecordingSessionID == sessionID, self.gifWriter === writer else { return }
                    if self.activeRecordingWasStartedByAutomation {
                        self.automationRecordingError = Self.automationRecordingFailure(error)
                    }
                    _ = self.stopMouseClickMonitoring()
                    self.activeMouseClickCaptureEnabledOverride = nil
                    self.applyRecordingTrigger(.abandon)
                    _ = self.takeRecordingMoments()
                    self.activeRecordingRequest = nil
                    self.activeRecordingWasStartedByAutomation = false
                    self.dismissRegionIndicator()
                    self.gifWriter = nil
                    self.stopGifLimitUpdates()
                    self.debugRecordingLifecycle("GIF session failed to start: \(error.localizedDescription)")
                    if let takeError = error as? GifTakeError, case .capacity(let message) = takeError {
                        let reason = duration == .manual ? L10n.text("RecoveryUIGIFAreaTooLarge") : message
                        SaveService.shared.showError(L10n.format("NoticeMacGIFStartFailed", reason))
                    } else {
                        SaveService.shared.showError(L10n.format("NoticeMacGIFFailed", error.localizedDescription))
                    }
                }
            }
        }

        beginRecordingTake(countdown: countdownEnabled)
        showCountdownThen(
            for: .gif,
            countdownEnabled: countdownEnabled,
            countdownDuration: countdownDuration,
            action: doRecord
        )
    }

    func stopRecording() {
        stopRecording(streamFailureMessage: nil)
    }

    /// A GIF reached its preset or capacity: finish it exactly as if Stop were pressed.
    private func handleGifLimitReached(for sessionID: UInt64, writer: GifWriter, reason: GifLimitReason) {
        guard activeRecordingSessionID == sessionID,
              gifWriter === writer,
              !isStoppingRecording else {
            debugRecordingLifecycle("Ignored stale GIF limit for session \(sessionID)")
            return
        }
        debugRecordingLifecycle("GIF session \(sessionID) reached its limit (\(reason))")
        stopRecording()
    }

    private static func gifStartAnnouncement(for plan: GifTakePlan) -> String {
        let seconds = Int(plan.limitSeconds.rounded(.down))
        if plan.isPreset { return L10n.format("CaptureFeedbackGIFPreset", seconds) }
        if seconds < 1 { return L10n.text("CaptureFeedbackGIFSubsecond") }
        if seconds == 1 { return L10n.text("CaptureFeedbackGIFOneSecond") }
        return L10n.format("CaptureFeedbackGIFManual", seconds)
    }

    private func startGifLimitUpdates(for writer: GifWriter) {
        stopGifLimitUpdates()
        updateGifRemaining(for: writer)
        let timer = Timer(timeInterval: 0.2, repeats: true) { [weak self, weak writer] _ in
            MainActor.assumeIsolated {
                guard let self, let writer, self.gifWriter === writer, self.isRecording else {
                    self?.stopGifLimitUpdates()
                    return
                }
                self.updateGifRemaining(for: writer)
            }
        }
        RunLoop.main.add(timer, forMode: .common)
        gifLimitTimer = timer
    }

    private func updateGifRemaining(for writer: GifWriter) {
        guard let plan = writer.activePlan else { return }
        let elapsed = writer.elapsed
        let remaining = max(0, plan.limitSeconds - elapsed)
        let label = GifTakeText.remainingLabel(elapsed: elapsed, plan: plan)
        if gifClock?.remainingLabel != label {
            gifClock = (elapsed, label)
        }
        // One warning near the end, never during a pause.
        if !gifLimitWarningAnnounced, !isRecordingPaused, plan.limitSeconds > 3, remaining <= 3, remaining > 0 {
            gifLimitWarningAnnounced = true
            AccessibilityAnnouncementService.shared.announce(
                plan.isPreset ? L10n.text("CaptureFeedbackGIFRemaining") : L10n.text("CaptureFeedbackGIFLimit"),
                priority: .medium
            )
        }
    }

    private func stopGifLimitUpdates() {
        gifLimitTimer?.invalidate()
        gifLimitTimer = nil
        gifLimitWarningAnnounced = false
        if gifClock != nil {
            gifClock = nil
        }
    }

    private func stopRecording(streamFailureMessage: String?, writerFailureMessage: String? = nil) {
        // Tear down all recording UI synchronously so the user sees an
        // immediate response (menu bar icon flips, stop panel, webcam preview,
        // and region indicator disappear, stop hotkey unregisters) regardless of
        // whatever the async export flow does next. If the export later
        // hangs, the user can still interact with the app.
        dismissWebcamPreview()
        dismissRegionIndicator()
        guard !isStoppingRecording else { return }
        guard isRecording || videoRecorder != nil || webcamRecorder != nil || gifWriter != nil else { return }

        let stoppingSessionID = activeRecordingSessionID
        beginFinalizingRecordingTake()
        cancelVideoAutoStopTask()
        gifWriter?.markStopped()
        stopGifLimitUpdates()

        dismissStopPanel()
        dismissTeleprompter()
        resetRecordingAudioStatus()
        if let receiver = studioSegmentReceiver, studioSegmentInputError == nil,
           case .video(_, _, _, _, let webcam, _, _, _, _, _) = activeRecordingRequest,
           webcam.enabled && webcamRecorder == nil {
            studioSegmentInputError = StudioEditorInputError(receiver.isAutomation
                ? "Recording stopped before the camera was ready."
                : L10n.text("CaptureFeedbackCameraNotReady"))
        }
        studioRecordingCoordinator?.stopShortcutCapture()
        activeRecordingRequest = nil
        endIdleSleepAssertion()
        let momentsAtStop = takeRecordingMoments()
        if let streamFailureMessage {
            debugRecordingLifecycle("Stopping session \(stoppingSessionID.map(String.init) ?? "unknown") after stream failure: \(streamFailureMessage)")
        } else if let writerFailureMessage {
            debugRecordingLifecycle("Stopping session \(stoppingSessionID.map(String.init) ?? "unknown") after writer failure: \(writerFailureMessage)")
        } else {
            debugRecordingLifecycle("Stopping session \(stoppingSessionID.map(String.init) ?? "unknown")")
        }

        let task = Task<Void, Never> { [weak self] in
            guard let self else { return }
            await self.stopRecordingFlow(
                stoppingSessionID: stoppingSessionID,
                streamFailureMessage: streamFailureMessage,
                writerFailureMessage: writerFailureMessage,
                recordingMoments: momentsAtStop
            )
        }
        stopRecordingTask = task
    }

    private func handleStreamFailure(for sessionID: UInt64, type: CaptureType, message: String) {
        guard activeRecordingSessionID == sessionID, !isStoppingRecording, finalizingSessionID != sessionID else {
            debugRecordingLifecycle("Ignored stale \(type.label.lowercased()) stream failure for session \(sessionID)")
            return
        }

        debugRecordingLifecycle("\(type.label) stream failed for session \(sessionID): \(message)")
        stopRecording(streamFailureMessage: message)
    }

    /// The recording's file stopped accepting frames. Nothing recorded from here on can be
    /// saved, so the recording ends now instead of running on until the person stops it.
    private func handleWriterFailure(for sessionID: UInt64, message: String) {
        guard activeRecordingSessionID == sessionID, !isStoppingRecording, finalizingSessionID != sessionID else {
            debugRecordingLifecycle("Ignored stale video writer failure for session \(sessionID)")
            return
        }

        debugRecordingLifecycle("Video writer failed for session \(sessionID): \(message)")
        if activeRecordingWasStartedByAutomation {
            automationRecordingError = RecordingStopPresentation.automationWriterFailure
        }
        stopRecording(streamFailureMessage: nil, writerFailureMessage: message)
    }

    private func authorizedContinuationDevices(forAutomation: Bool) throws -> AutomationRecordingDevices? {
        guard case let .video(_, _, mic, _, webcam, _, _, _, _, original) = activeRecordingRequest else { return nil }
        do {
            return try AutomationRecordingDevices.forContinuation(
                original: original, initiatedByAgent: forAutomation,
                takeDevices: .init(microphone: mic, camera: webcam.enabled)
            ) { try $0.requireCurrentAuthorization() }
        } catch let error as AutomationError {
            automationRecordingError = error
            throw error
        }
    }

    func togglePauseRecording(forAutomation: Bool = false) throws {
        guard isRecording else { return }
        if isRecordingPaused {
            try studioSegmentReceiver?.validateStart()
            _ = try authorizedContinuationDevices(forAutomation: forAutomation)
            if automationRecordingError?.code == .permissionRequired { automationRecordingError = nil }
            videoRecorder?.resume()
            webcamRecorder?.resume()
            gifWriter?.resume()
            teleprompterPanel?.resume()
            applyRecordingTrigger(.resume)
        } else {
            videoRecorder?.pause()
            webcamRecorder?.pause()
            gifWriter?.pause()
            teleprompterPanel?.pause()
            applyRecordingTrigger(.pause)
        }
    }

    /// Notes the playable recording time for the editor. Nothing is added to the picture or sound,
    /// and a mark before the first frame or during a pause is ignored.
    func markRecordingMoment() {
        guard isRecording, canMarkRecordingMoments, !isStoppingRecording else { return }
        let announcer = AccessibilityAnnouncementService.shared
        guard !isRecordingPaused else {
            announcer.announce(L10n.text("CaptureFeedbackMarkPaused"), priority: .medium)
            return
        }
        guard let seconds = videoRecorder?.currentPlayableTime()?.seconds,
              seconds.isFinite, seconds >= 0 else {
            announcer.announce(L10n.text("CaptureFeedbackMarkNotStarted"), priority: .medium)
            return
        }
        recordingMoments.append(seconds)
        announcer.announce(
            L10n.format("CaptureFeedbackMomentMarked", recordingMoments.count, VideoTrimRange.formatTime(seconds)),
            priority: .medium
        )
    }

    private func takeRecordingMoments() -> [Double] {
        let moments = canMarkRecordingMoments ? recordingMoments : []
        recordingMoments = []
        canMarkRecordingMoments = false
        return moments
    }

    func toggleRecordingSystemAudioMute() {
        guard recordingSystemAudioEnabled else { return }
        isRecordingSystemAudioMuted.toggle()
        videoRecorder?.setSystemAudioMuted(isRecordingSystemAudioMuted)
    }

    func toggleRecordingMicrophoneMute() {
        guard recordingMicrophoneEnabled else { return }
        isRecordingMicrophoneMuted.toggle()
        videoRecorder?.setMicrophoneMuted(isRecordingMicrophoneMuted)
    }

    func restartRecording(forAutomation: Bool = false) async throws {
        guard isRecording, !isDiscardingRecording, let request = activeRecordingRequest else { return }
        try studioSegmentReceiver?.validateStart()
        let devices = try authorizedContinuationDevices(forAutomation: forAutomation)
        let draggedWebcamSelection = activeWebcamOverlaySelection
        isDiscardingRecording = true
        defer { isDiscardingRecording = false }
        await discardRecording(clearActiveRequest: false)
        if forAutomation {
            activeRecordingWasStartedByAutomation = true
        }
        automationRecordingError = nil
        switch request {
        case let .video(target, systemAudio, microphone, selectedMicrophoneID, webcamSelection, mouseClicksEnabled, timeLimitMinutes, studioModeEnabled, recordShortcuts, _):
            automationStudioTake = nil
            if let segment = automationStudioTakeSegment {
                automationStudioTakeSegment = (segmentID: segment.segmentID, takeID: nil)
            }
            beginVideoRecording(
                target: target,
                systemAudio: systemAudio,
                microphone: microphone,
                selectedMicrophoneID: selectedMicrophoneID,
                webcamSelection: draggedWebcamSelection ?? webcamSelection,
                mouseClicksEnabled: mouseClicksEnabled,
                timeLimitMinutes: timeLimitMinutes,
                countdownEnabled: false,
                countdownDuration: 0,
                studioModeEnabled: studioModeEnabled,
                recordShortcuts: recordShortcuts && !forAutomation,
                automationDevices: devices
            )
        case let .gif(target, mouseClicksEnabled, duration):
            beginGifRecording(
                target: target,
                mouseClicksEnabled: mouseClicksEnabled,
                duration: duration,
                countdownEnabled: false,
                countdownDuration: 0
            )
        }
    }

    func discardRecording() {
        if isStudioSegmentCountdown {
            countdownWindow?.cancel()
            return
        }
        guard isRecording, !isDiscardingRecording, let sessionID = activeRecordingSessionID else { return }
        isDiscardingRecording = true
        Task {
            defer { isDiscardingRecording = false }
            guard activeRecordingSessionID == sessionID else { return }
            await discardRecording(clearActiveRequest: true)
        }
    }

    private func discardRecording(clearActiveRequest: Bool) async {
        defer { notifyStoreReviewCaptureWorkBecameIdle() }
        dismissWebcamPreview()
        dismissRegionIndicator()
        endIdleSleepAssertion()
        guard isRecording || videoRecorder != nil || webcamRecorder != nil || gifWriter != nil else { return }
        cancelVideoAutoStopTask()
        stopGifLimitUpdates()
        dismissStopPanel()
        dismissTeleprompter()
        _ = stopMouseClickMonitoring()
        activeMouseClickCaptureEnabledOverride = nil
        activeWebcamOverlaySelection = nil
        self.webcamPositionEvents = []
        resetRecordingAudioStatus()
        // A restart keeps the take, which begins again from starting.
        applyRecordingTrigger(clearActiveRequest ? .abandon : .restart)
        studioRecordingCoordinator?.stopShortcutCapture()
        _ = takeRecordingMoments()

        let recorder = videoRecorder
        let webcam = webcamRecorder
        let writer = gifWriter
        let studioCoordinator = studioRecordingCoordinator
        videoRecorder = nil
        webcamRecorder = nil
        gifWriter = nil
        studioRecordingCoordinator = nil
        lastVideoRecordingArtifacts = nil

        if clearActiveRequest {
            activeRecordingRequest = nil
        }

        await recorder?.cancel()
        await webcam?.cancel()
        await writer?.cancel()
        studioCoordinator?.deleteUnfinishedProject()
        if clearActiveRequest {
            finishStudioSegment(.success(nil))
        } else {
            studioSegmentInputError = nil
        }
    }

    private func stopRecordingFlow(
        stoppingSessionID: UInt64?,
        streamFailureMessage: String? = nil,
        writerFailureMessage: String? = nil,
        recordingMoments: [Double] = []
    ) async {
        var recordingMoments = recordingMoments
        defer {
            // Only a take still being finalized becomes idle; one that began meanwhile keeps its phase.
            if recordingLifecycle.phase == .finalizing {
                recordingLifecycle.apply(.finish)
            }
            activeRecordingWasStartedByAutomation = false
            stopRecordingTask = nil
            debugRecordingLifecycle("Finished finalizing session \(stoppingSessionID.map(String.init) ?? "unknown")")
            notifyStoreReviewCaptureWorkBecameIdle()
        }
        defer { activeMouseClickCaptureEnabledOverride = nil }

        let videoRecorderAtStop = videoRecorder
        let webcamRecorderAtStop = webcamRecorder
        let gifWriterAtStop = gifWriter
        let studioCoordinatorAtStop = studioRecordingCoordinator
        studioCoordinatorAtStop?.stopCursorSampling()
        studioCoordinatorAtStop?.stopShortcutCapture()
        let shortcutScreenEnd = studioCoordinatorAtStop?.hasShortcutSamples == true
            ? videoRecorderAtStop?.currentTimelineTimeIfStarted() : nil

        let capturedMouseClickData = stopMouseClickMonitoring()
        let shortVideoIndicatorBypassThreshold: TimeInterval = 120

        let stoppedRecordingType: CaptureType?
        if videoRecorderAtStop != nil || webcamRecorderAtStop != nil {
            stoppedRecordingType = .video
        } else if gifWriterAtStop != nil {
            stoppedRecordingType = .gif
        } else {
            stoppedRecordingType = nil
        }

        let shouldShowProcessingIndicator: Bool = {
            guard let videoRecorderAtStop, gifWriterAtStop == nil else { return true }
            if studioCoordinatorAtStop != nil {
                return true
            }
            let mouseClicksEnabled = shouldCaptureMouseClicks(for: .video)
            if mouseClicksEnabled {
                return true
            }
            if CaptureSettings.shared.showBrandingOverlay {
                return true
            }
            return videoRecorderAtStop.currentRecordingDuration >= shortVideoIndicatorBypassThreshold
        }()

        if shouldShowProcessingIndicator {
            showProcessingIndicator()
            updateProcessingMessage(L10n.text("CaptureFeedbackProcessing"))
            updateProcessingProgress(0.05, status: L10n.text("CaptureFeedbackPreparingExport"))
        }
        if let gifWriterAtStop, let reason = gifWriterAtStop.endReason {
            let duration = gifWriterAtStop.activePlan?.duration ?? .manual
            updateProcessingMessage(GifTakeText.finishingTitle(reason: reason, duration: duration))
            updateProcessingProgress(0.05, status: L10n.text("CaptureFeedbackFinishingGIF"))
            processingIndicatorMinimumVisibleDuration = 1.5
            AccessibilityAnnouncementService.shared.announce(
                GifTakeText.finishingAnnouncement(reason: reason, duration: duration),
                priority: .high
            )
        }

        // Snapshot video settings before any suspension so that overlay output URL
        // selection and downstream trimmer/save decisions stay consistent even if
        // the user changes preferences while export is in progress.
        let isStudioSegment = studioSegmentReceiver != nil
        let isAutomationSegment = studioSegmentReceiver?.isAutomation == true
        let videoShowTrimmer = !isStudioSegment && streamFailureMessage == nil
            && !activeRecordingWasStartedByAutomation
            && CaptureSettings.shared.showTrimmer
        let videoShouldSaveImmediately = streamFailureMessage != nil || !videoShowTrimmer || CaptureSettings.shared.saveImmediatelyVideo
        let shouldReturnToPickerAfterRecording = streamFailureMessage == nil && self.shouldReturnToPickerAfterRecording
        let videoOverlayStyle = CaptureSettings.shared.mouseClickOverlayStyle(for: .video)
        let showBrandingOverlay = CaptureSettings.shared.showBrandingOverlay
        let webcamShapeSetting = CaptureSettings.shared.webcamShape
        let webcamCornerSetting = CaptureSettings.shared.webcamCorner
        let webcamSizeSetting = CaptureSettings.shared.webcamSize
        let webcamCornerRadiusSetting = CaptureSettings.shared.webcamCornerRadius
        let webcamOverlaySelection = activeWebcamOverlaySelection
        let webcamPositionEvents = self.webcamPositionEvents
        let videoCodec = videoRecorderAtStop?.videoCodecForCompanionWriters ?? .h264

        var savedVideoURL: URL?
        var savedWebcamURL: URL?
        var completedStudioProject: StudioProject?
        var segmentError = studioSegmentInputError
        if let streamFailureMessage {
            segmentError = StudioEditorInputError(isAutomationSegment
                ? "Screen capture stopped unexpectedly. Check Screen Recording permission and try again. \(streamFailureMessage)"
                : L10n.format("NoticeCheckScreenRecording", streamFailureMessage))
        } else if let writerFailureMessage {
            segmentError = RecordingStopPresentation.segmentSaveError(
                StudioEditorInputError(L10n.format("CaptureFeedbackWriterFailure", writerFailureMessage)),
                forAutomation: isAutomationSegment, stoppedByWriter: true
            )
        }
        var videoSaveFailureDetails: String?
        var partialOutputSaveError: String?
        var noPartialFramesWereCaptured = false
        var keptUnfinishedRecording: KeptUnfinishedRecording?
        // Finish every recorder and any file recovery before presenting a single warning.
        var alertsAfterRecordersStop: [String] = []

        // A Studio recording's camera goes on until its screen track is finished. Outside the
        // camera track's own time the camera is not drawn, so a camera that stopped first, as it
        // does in an ordinary recording, would be missing from the last moments of every Studio
        // recording, for as long as its file took to finish.
        let stopsCameraAfterScreen = studioCoordinatorAtStop != nil && videoRecorderAtStop != nil

        if !stopsCameraAfterScreen, let recorder = webcamRecorderAtStop {
            do {
                savedWebcamURL = try await recorder.stop()
            } catch {
                DiagnosticReporting.reportFailure(.recordingFinish, stage: .camera, error: error)
                alertsAfterRecordersStop.append(L10n.format("CaptureFeedbackWebcamExportFailed", error.localizedDescription))
            }

            if webcamRecorder === recorder {
                webcamRecorder = nil
            } else {
                debugRecordingLifecycle("Skipped clearing stale webcam recorder reference")
            }
        }

        if let recorder = videoRecorderAtStop {
            do {
                updateProcessingProgress(0.15, status: L10n.text("CaptureFeedbackExportingVideo"))
                // A still screen can stop producing frames well before the microphone stops.
                // Compare with elapsed, unpaused capture time, not the last video frame.
                let recordingDuration = recorder.isMicrophoneCaptureActive ? recorder.currentTimelineTime().seconds : 0
                savedVideoURL = try await (
                    streamFailureMessage == nil
                        ? recorder.stop(holdingScreenThrough: shortcutScreenEnd)
                        : recorder.finishAfterStreamFailure()
                )
                if let savedVideoURL, let warning = await recorder.microphoneWarningAfterStop(
                    at: savedVideoURL, recordingDuration: recordingDuration, showedAlert: didShowMicrophoneError
                ) {
                    if isStudioSegment {
                        segmentError = segmentError ?? StudioEditorInputError(warning)
                    } else {
                        alertsAfterRecordersStop.append(warning)
                        if activeRecordingWasStartedByAutomation, automationRecordingError == nil {
                            automationRecordingError = AutomationError(.internal, warning)
                        }
                    }
                }
                updateProcessingProgress(
                    0.55,
                    status: studioCoordinatorAtStop == nil
                        ? L10n.text("CaptureFeedbackOverlays") : L10n.text("CaptureFeedbackSavingStudio")
                )
            } catch {
                if streamFailureMessage == nil, writerFailureMessage == nil {
                    DiagnosticReporting.reportFailure(.recordingFinish, stage: .finalize, error: error)
                }
                if let unfinished = error as? UnfinishedRecordingError {
                    // The recording could not be finished, so its file is all that is left of
                    // it. It moves to the save folder, where cleanup does not remove it.
                    let isTemporary = studioCoordinatorAtStop != nil
                        || unfinished.fileURL.deletingLastPathComponent().standardizedFileURL
                            == TinyClipsTemporaryFiles.directoryURL.standardizedFileURL
                    let destination = SaveService.shared.generateURL(for: .video, stemSuffix: "(unfinished)")
                    keptUnfinishedRecording = try? await Self.runOffMainThrowing {
                        KeptUnfinishedRecording.keep(
                            fileAt: unfinished.fileURL,
                            movingTo: destination,
                            isTemporary: isTemporary
                        )
                    }
                }
                if activeRecordingWasStartedByAutomation, !isStudioSegment {
                    automationRecordingError = RecordingStopPresentation.automationSaveError(
                        previous: automationRecordingError, kept: keptUnfinishedRecording
                    )
                }
                if isStudioSegment {
                    if segmentError == nil {
                        segmentError = RecordingStopPresentation.segmentSaveError(error, forAutomation: isAutomationSegment)
                    }
                } else if streamFailureMessage == nil {
                    // Studio's camera is still recording. Report both outcomes together.
                    videoSaveFailureDetails = writerFailureMessage ?? error.localizedDescription
                } else if let captureError = error as? CaptureError, case .noFrames = captureError {
                    noPartialFramesWereCaptured = true
                } else {
                    partialOutputSaveError = error.localizedDescription
                }
            }

            if studioCoordinatorAtStop == nil,
               let currentURL = savedVideoURL,
               let capturedMouseClickData,
               capturedMouseClickData.type == .video,
               !capturedMouseClickData.events.isEmpty {
                let overlayOutputURL = videoShouldSaveImmediately
                    ? SaveService.shared.generateURL(for: .video)
                    : TinyClipsTemporaryFiles.makeURL(fileExtension: "mp4")
                do {
                    // Use the final save URL as the overlay output when saving immediately,
                    // so the processed file lands in the user's save directory rather than
                    // a temp location that the OS can delete.
                    savedVideoURL = try await Self.overlayVideoOffMain(
                        sourceURL: currentURL,
                        region: capturedMouseClickData.region,
                        events: capturedMouseClickData.events,
                        outputURL: overlayOutputURL,
                        style: videoOverlayStyle,
                        codec: videoCodec,
                        onProgress: { [weak self] overlayProgress in
                            guard let self else { return }
                            // Map exporter 0...1 progress into the overlay phase range.
                            let normalized = min(max(overlayProgress, 0), 1)
                            let mapped = 0.55 + (normalized * 0.29)
                            Task { @MainActor in
                                self.updateProcessingProgress(mapped, status: L10n.text("CaptureFeedbackOverlays"))
                            }
                        }
                    )
                    updateProcessingProgress(0.85, status: L10n.text("CaptureFeedbackFinalizing"))
                } catch {
                    try? FileManager.default.removeItem(at: overlayOutputURL)
                    alertsAfterRecordersStop.append(L10n.format("CaptureFeedbackVideoClicksFailed", error.localizedDescription))
                }
            }

            if studioCoordinatorAtStop == nil, let currentURL = savedVideoURL {
                let webcamOverlayOptions: BrandingOverlayProcessor.WebcamOverlayOptions? = {
                    guard let savedWebcamURL, FileManager.default.fileExists(atPath: savedWebcamURL.path) else {
                        return nil
                    }

                    let shape = webcamOverlaySelection?.shape ?? webcamShapeSetting
                    let corner = webcamOverlaySelection?.corner ?? webcamCornerSetting
                    let size = webcamOverlaySelection?.size ?? webcamSizeSetting
                    let cornerRadiusOverride: CGFloat? = webcamCornerRadiusSetting >= 0
                        ? CGFloat(webcamCornerRadiusSetting)
                        : nil

                    // Align the webcam track to the audio/screen timeline using the
                    // host-clock timestamps of each source's first captured frame. The
                    // webcam camera typically warms up later than ScreenCaptureKit, so
                    // without this offset the overlay drifts out of sync with the audio.
                    var webcamStartOffset = CMTime.zero
                    if let webcamFirst = webcamRecorderAtStop?.firstSampleTime,
                       let screenFirst = videoRecorderAtStop?.firstScreenSampleTime {
                        webcamStartOffset = CMTimeSubtract(webcamFirst, screenFirst)
                    }

                    return BrandingOverlayProcessor.WebcamOverlayOptions(
                        videoURL: savedWebcamURL,
                        shape: shape,
                        corner: corner,
                        size: size,
                        cornerRadiusOverride: cornerRadiusOverride,
                        startOffset: webcamStartOffset,
                        positionEvents: webcamPositionEvents
                    )
                }()

                if showBrandingOverlay || webcamOverlayOptions != nil {
                    let brandingOutputURL = videoShouldSaveImmediately
                        ? SaveService.shared.generateURL(for: .video)
                        : TinyClipsTemporaryFiles.makeURL(fileExtension: "mp4")
                    do {
                        savedVideoURL = try await Self.overlayBrandingVideoOffMain(
                            sourceURL: currentURL,
                            outputURL: brandingOutputURL,
                            includeBranding: showBrandingOverlay,
                            webcamOverlay: webcamOverlayOptions,
                            codec: videoCodec,
                            onProgress: { [weak self] overlayProgress in
                                guard let self else { return }
                                let normalized = min(max(overlayProgress, 0), 1)
                                let mapped = 0.85 + (normalized * 0.1)
                                Task { @MainActor in
                                    let status = showBrandingOverlay
                                        ? (webcamOverlayOptions == nil
                                            ? L10n.text("CaptureFeedbackBranding")
                                            : L10n.text("CaptureFeedbackBrandingWebcam"))
                                        : L10n.text("CaptureFeedbackWebcamOverlay")
                                    self.updateProcessingProgress(mapped, status: status)
                                }
                            }
                        )
                        // The composite starts once the camera is rolling, so marks move with it.
                        if let leadingTrim = webcamOverlayOptions?.leadingTrim.seconds {
                            recordingMoments = RecordingMoments.rebased(recordingMoments, leadingTrim: leadingTrim)
                        }
                        updateProcessingProgress(0.95, status: L10n.text("CaptureFeedbackFinalizing"))
                    } catch {
                        try? FileManager.default.removeItem(at: brandingOutputURL)
                        alertsAfterRecordersStop.append(L10n.format("CaptureFeedbackCompositingFailed", error.localizedDescription))
                    }
                }

                // The passes above mix the sounds as they export. A recording that went through
                // neither is still the recorder's own file, with a track for each sound.
                if let recordedURL = savedVideoURL {
                    updateProcessingProgress(0.97, status: L10n.text("CaptureFeedbackFinalizing"))
                    if await Self.mixDownAudioOffMain(at: recordedURL) == .failed {
                        alertsAfterRecordersStop.append(L10n.text("CaptureFeedbackAudioMixFailed"))
                    }
                }
            }

            if studioCoordinatorAtStop == nil, savedVideoURL != nil {
                updateProcessingProgress(1.0, status: L10n.text("TrimDone"))
            }
            if videoRecorder === recorder {
                videoRecorder = nil
            } else {
                debugRecordingLifecycle("Skipped clearing stale video recorder reference")
            }
        }

        if stopsCameraAfterScreen, let recorder = webcamRecorderAtStop {
            do {
                savedWebcamURL = try await recorder.stop()
            } catch {
                DiagnosticReporting.reportFailure(.recordingFinish, stage: .camera, error: error)
                if isStudioSegment {
                    segmentError = StudioEditorInputError(isAutomationSegment
                        ? "The camera recording could not be saved."
                        : L10n.format("CaptureFeedbackCameraSaveFailed", error.localizedDescription))
                } else {
                    alertsAfterRecordersStop.append(L10n.format("CaptureFeedbackStudioWebcamFailed", error.localizedDescription))
                }
            }

            if webcamRecorder === recorder {
                webcamRecorder = nil
            } else {
                debugRecordingLifecycle("Skipped clearing stale webcam recorder reference")
            }
        }

        var shouldRecoverWebcam = savedVideoURL == nil
        var keepingStudioScreen = keptUnfinishedRecording?.isInSaveFolder == false
        if let studioCoordinatorAtStop {
            if let studioScreenURL = savedVideoURL {
                do {
                    updateProcessingProgress(0.75, status: L10n.text("CaptureFeedbackSavingStudio"))
                    completedStudioProject = try await studioCoordinatorAtStop.completeRecording(
                        screenURL: studioScreenURL,
                        cameraURL: savedWebcamURL,
                        screenFirstSampleTime: videoRecorderAtStop?.firstScreenSampleTime,
                        cameraFirstSampleTime: webcamRecorderAtStop?.firstSampleTime,
                        recordedAudioTracks: videoRecorderAtStop?.audioTrackKinds ?? [],
                        mouseClicks: capturedMouseClickData?.events ?? [],
                        cameraCornerChanges: webcamPositionEvents,
                        clickOverlayStyle: videoOverlayStyle,
                        branding: showBrandingOverlay,
                        appVersion: Self.appVersionString(),
                        style: StudioStyleCatalog.shared.defaultStyle()?.style,
                        recordingMoments: recordingMoments,
                        requiresCompleteLayers: isStudioSegment
                    )
                } catch where isStudioSegment {
                    DiagnosticReporting.reportFailure(.recordingFinish, stage: .studioProject, error: error)
                    // The caller needs the native take, never a flattened substitute. Preserve the
                    // separate recordings in place if a project or its event file could not be saved.
                    keepingStudioScreen = true
                    if case .editor = studioSegmentReceiver {
                        segmentError = StudioEditorInputError(L10n.format(
                            "CaptureFeedbackStudioRecordingFailed", error.localizedDescription,
                            studioCoordinatorAtStop.paths.projectDirectory.path
                        ))
                    } else {
                        segmentError = StudioEditorInputError(
                            "The Studio recording could not be saved: \(CaptureError.automationMessage(error)) The source recordings are kept in Studio storage for a day."
                        )
                    }
                    savedVideoURL = nil
                } catch {
                    DiagnosticReporting.reportFailure(.recordingFinish, stage: .studioProject, error: error)
                    // Rescue the two recordings independently before cleaning up the project.
                    shouldRecoverWebcam = true
                    let rescueURL = videoShouldSaveImmediately
                        ? SaveService.shared.generateURL(for: .video)
                        : TinyClipsTemporaryFiles.makeURL(fileExtension: CaptureType.video.fileExtension)
                    do {
                        try FileManager.default.moveItem(at: studioScreenURL, to: rescueURL)
                        savedVideoURL = rescueURL
                        alertsAfterRecordersStop.append(L10n.format("CaptureFeedbackStudioVideoKept", error.localizedDescription))
                        if activeRecordingWasStartedByAutomation, automationRecordingError == nil {
                            automationRecordingError = AutomationError(
                                .internal,
                                "The Studio project could not be saved. The screen recording was saved as a regular video."
                            )
                        }
                    } catch {
                        savedVideoURL = nil
                        keepingStudioScreen = true
                        alertsAfterRecordersStop.append(L10n.format(
                            "CaptureFeedbackStudioScreenKept", error.localizedDescription, studioScreenURL.path
                        ))
                        if activeRecordingWasStartedByAutomation {
                            automationRecordingError = AutomationError(
                                .internal,
                                "The Studio project could not be saved. The screen recording was kept in Studio storage for a day."
                            )
                        }
                    }
                }
            }
            if completedStudioProject != nil {
                updateProcessingProgress(1.0, status: L10n.text("TrimDone"))
            }
            if studioRecordingCoordinator === studioCoordinatorAtStop {
                studioRecordingCoordinator = nil
            }
        }

        if streamFailureMessage != nil,
           studioCoordinatorAtStop == nil,
           let currentURL = savedVideoURL,
           currentURL.deletingLastPathComponent().standardizedFileURL == TinyClipsTemporaryFiles.directoryURL.standardizedFileURL {
            let recoveryURL = SaveService.shared.generateURL(for: .video)
            do {
                try FileManager.default.moveItem(at: currentURL, to: recoveryURL)
                savedVideoURL = recoveryURL
            } catch {
                savedVideoURL = nil
                shouldRecoverWebcam = true
                partialOutputSaveError = error.localizedDescription
            }
        }

        var recoveredWebcam: RecoveredWebcam?
        if shouldRecoverWebcam, let cameraURL = savedWebcamURL {
            recoveredWebcam = await recoverWebcam(
                at: cameraURL,
                fromStudio: studioCoordinatorAtStop != nil,
                beside: videoShouldSaveImmediately ? savedVideoURL : nil
            )
            savedWebcamURL = recoveredWebcam?.url
        }
        if completedStudioProject == nil {
            studioCoordinatorAtStop?.finishFailedRecording(keepingScreen: keepingStudioScreen, webcam: recoveredWebcam)
        }

        if let completedStudioProject {
            CaptureAnalyticsStore.shared.recordCapture(.video)
            if let savedVideoURL {
                lastVideoRecordingArtifacts = VideoRecordingArtifacts(
                    screenRecordingURL: savedVideoURL,
                    webcamRecordingURL: savedWebcamURL
                )
            } else {
                lastVideoRecordingArtifacts = nil
            }
            if isStudioSegment {
                NotificationCenter.default.post(name: .studioProjectsDidChange, object: nil)
            } else {
                openStudio(
                    projectID: completedStudioProject.id,
                    reopenPickerAfterClose: shouldReturnToPickerAfterRecording
                )
            }
        } else if let savedVideoURL {
            CaptureAnalyticsStore.shared.recordCapture(.video)
            lastVideoRecordingArtifacts = VideoRecordingArtifacts(
                screenRecordingURL: savedVideoURL,
                webcamRecordingURL: savedWebcamURL
            )
        } else if videoRecorderAtStop != nil || webcamRecorderAtStop != nil {
            lastVideoRecordingArtifacts = nil
        }

        activeWebcamOverlaySelection = nil
        self.webcamPositionEvents = []

        var savedGifURL: URL?
        var completedCaptureWithoutEditor: CaptureType?
        if let writer = gifWriterAtStop {
            let url = SaveService.shared.generateURL(for: .gif)
            do {
                let settings = CaptureSettings.shared
                let gifShowTrimmer = streamFailureMessage == nil
                    && !activeRecordingWasStartedByAutomation
                    && settings.showGifTrimmer
                let shouldSaveImmediately = streamFailureMessage != nil || !gifShowTrimmer || settings.saveImmediatelyGif

                updateProcessingProgress(0.1, status: L10n.text("CaptureFeedbackExportingGIF"))

                if gifShowTrimmer {
                    var gifData = try await writer.stopAndReturnData()
                    updateProcessingProgress(0.5, status: L10n.text("CaptureFeedbackOverlays"))

                    if let capturedMouseClickData,
                       capturedMouseClickData.type == .gif,
                       !capturedMouseClickData.events.isEmpty {
                        let inputGifData = gifData
                        let overlayStyle = settings.mouseClickOverlayStyle(for: .gif)
                        let region = capturedMouseClickData.region
                        let events = capturedMouseClickData.events
                        gifData = try await Self.runOffMainThrowing {
                            try MouseClickOverlayProcessor.overlayOnGif(
                                gifData: inputGifData,
                                region: region,
                                events: events,
                                style: overlayStyle
                            )
                        }
                    }

                    if settings.showBrandingOverlay {
                        let inputGifData = gifData
                        gifData = try await Self.runOffMainThrowing {
                            try BrandingOverlayProcessor.applyToGifData(inputGifData)
                        }
                    }

                    updateProcessingProgress(0.8, status: shouldSaveImmediately
                        ? L10n.text("TrimSavingProgress") : L10n.text("CaptureFeedbackOpeningTrimmer"))

                    if shouldSaveImmediately {
                        let dataToWrite = gifData
                        try await Self.runOffMainThrowing {
                            try GifWriter.writeGIF(dataToWrite, to: url)
                        }
                        SaveService.shared.handleSavedFile(url: url, type: .gif)
                    }

                    updateProcessingProgress(1.0, status: L10n.text("TrimDone"))
                    CaptureAnalyticsStore.shared.recordCapture(.gif)
                    showGifTrimmer(
                        source: GifEditorSource(capture: gifData, suggestedName: url.lastPathComponent),
                        outputURL: url,
                        discardsCaptureOnCancel: !shouldSaveImmediately,
                        reopenPickerAfterClose: shouldReturnToPickerAfterRecording
                    )
                } else {
                    if streamFailureMessage == nil {
                        try await writer.stop(outputURL: url)
                    } else {
                        let gifData = try writer.finishAfterStreamFailure()
                        try await Self.runOffMainThrowing {
                            try GifWriter.writeGIF(gifData, to: url)
                        }
                    }
                    savedGifURL = url
                    updateProcessingProgress(0.5, status: L10n.text("CaptureFeedbackOverlays"))

                    if let capturedMouseClickData,
                       capturedMouseClickData.type == .gif,
                       !capturedMouseClickData.events.isEmpty {
                        do {
                            let overlayStyle = settings.mouseClickOverlayStyle(for: .gif)
                            let region = capturedMouseClickData.region
                            let events = capturedMouseClickData.events
                            let tempURL = TinyClipsTemporaryFiles.makeURL(fileExtension: "gif")
                            defer { try? FileManager.default.removeItem(at: tempURL) }

                            try await Self.runOffMainThrowing {
                                let gifData = try MouseClickOverlayProcessor.loadGifCaptureData(from: url)
                                let processedGifData = try MouseClickOverlayProcessor.overlayOnGif(
                                    gifData: gifData,
                                    region: region,
                                    events: events,
                                    style: overlayStyle
                                )
                                try GifWriter.writeGIF(processedGifData, to: tempURL)
                            }

                            if FileManager.default.fileExists(atPath: tempURL.path) {
                                _ = try FileManager.default.replaceItemAt(url, withItemAt: tempURL)
                            }
                        } catch {
                            alertsAfterRecordersStop.append(L10n.format("CaptureFeedbackGIFClicksFailed", error.localizedDescription))
                        }
                    }

                    if settings.showBrandingOverlay {
                        do {
                            let tempURL = TinyClipsTemporaryFiles.makeURL(fileExtension: "gif")
                            defer { try? FileManager.default.removeItem(at: tempURL) }

                            try await Self.runOffMainThrowing {
                                let gifData = try MouseClickOverlayProcessor.loadGifCaptureData(from: url)
                                let processedGifData = try BrandingOverlayProcessor.applyToGifData(gifData)
                                try GifWriter.writeGIF(processedGifData, to: tempURL)
                            }

                            if FileManager.default.fileExists(atPath: tempURL.path) {
                                _ = try FileManager.default.replaceItemAt(url, withItemAt: tempURL)
                            }
                        } catch {
                            alertsAfterRecordersStop.append(L10n.format("CaptureFeedbackGIFBrandingFailed", error.localizedDescription))
                        }
                    }

                    updateProcessingProgress(0.9, status: L10n.text("CaptureFeedbackFinalizing"))
                    CaptureAnalyticsStore.shared.recordCapture(.gif)
                    SaveService.shared.handleSavedFile(url: url, type: .gif)
                    updateProcessingProgress(1.0, status: L10n.text("TrimDone"))
                    completedCaptureWithoutEditor = .gif
                }
            } catch {
                if streamFailureMessage == nil {
                    DiagnosticReporting.reportFailure(.recordingFinish, stage: .finalize, error: error)
                    alertsAfterRecordersStop.append(L10n.format("CaptureFeedbackGIFSaveFailed", error.localizedDescription))
                } else if let captureError = error as? CaptureError, case .noFrames = captureError {
                    noPartialFramesWereCaptured = true
                } else {
                    partialOutputSaveError = error.localizedDescription
                }
            }
            if gifWriter === writer {
                gifWriter = nil
            } else {
                debugRecordingLifecycle("Skipped clearing stale GIF writer reference")
            }
        }

        if let stoppedRecordingType {
            AccessibilityAnnouncementService.shared.announceRecordingStopped(for: stoppedRecordingType)
        }

        // Show editor windows AFTER all recording resources are released
        // and UI state is cleaned up, so AVPlayer doesn't contend with
        // AVAssetWriter for the same file.
        // The processing indicator is dismissed here, after trimmer/save calls,
        // so there is no blank gap between the indicator closing and the trimmer appearing.
        if !isStudioSegment, completedStudioProject == nil, let savedVideoURL {
            if videoShowTrimmer {
                if videoShouldSaveImmediately {
                    SaveService.shared.handleSavedFile(url: savedVideoURL, type: .video)
                }

                showTrimmer(
                    for: savedVideoURL,
                    saveImmediately: videoShouldSaveImmediately,
                    reopenPickerAfterClose: shouldReturnToPickerAfterRecording,
                    recordingMoments: recordingMoments
                )
            } else {
                SaveService.shared.handleSavedFile(url: savedVideoURL, type: .video)
                completedCaptureWithoutEditor = .video
            }
        }

        if isStudioSegment {
            dismissProcessingIndicator(immediately: segmentError != nil || completedStudioProject == nil)
            if let completedStudioProject, case .automation = studioSegmentReceiver {
                automationStudioTake = (completedStudioProject.id, false)
            }
            if let segmentError {
                var reason = isAutomationSegment ? CaptureError.automationMessage(segmentError) : segmentError.localizedDescription
                if completedStudioProject != nil {
                    reason = isAutomationSegment
                        ? "\(reason) The partial take is available in Studio drafts."
                        : L10n.format("CaptureFeedbackPartialTake", reason)
                }
                if let keptUnfinishedRecording {
                    // An agent is told that the unfinished file was kept, but not its path.
                    let includesPath: Bool
                    if case .editor = studioSegmentReceiver { includesPath = true } else { includesPath = false }
                    reason = keptUnfinishedRecording.appendingNote(to: reason, includingPath: includesPath)
                }
                if let recoveredWebcam {
                    reason += " \(recoveredWebcam.note(includingPath: !isAutomationSegment))"
                }
                if let error = segmentError as? AutomationError {
                    finishStudioSegment(.failure(AutomationError(error.code, reason)))
                } else {
                    finishStudioSegment(.failure(StudioEditorInputError(reason)))
                }
            } else if let completedStudioProject {
                do {
                    if case .automation(_, let attach) = studioSegmentReceiver {
                        try await attach(completedStudioProject.id)
                        automationStudioTake = (completedStudioProject.id, true)
                    }
                    finishStudioSegment(.success(completedStudioProject))
                } catch {
                    let code = (error as? AutomationError)?.code ?? .internal
                    finishStudioSegment(.failure(AutomationError(code, "\(error.localizedDescription) The recording was kept as a Studio draft.")))
                }
            } else {
                finishStudioSegment(.failure(StudioEditorInputError(isAutomationSegment
                    ? "No recording was saved. Check available disk space and try again."
                    : L10n.text("CaptureFeedbackNoRecording"))))
            }
            return
        }

        if let videoSaveFailureDetails {
            alertsAfterRecordersStop.append(KeptUnfinishedRecording.saveFailureMessage(
                details: videoSaveFailureDetails,
                stoppedByFailure: writerFailureMessage != nil,
                kept: keptUnfinishedRecording,
                webcam: recoveredWebcam
            ))
        }
        if let streamFailureMessage {
            let didSavePartialOutput = savedVideoURL != nil || savedGifURL != nil
            let partialOutputMessage: String
            if didSavePartialOutput {
                partialOutputMessage = L10n.text("NoticePartialSaved")
            } else if let keptUnfinishedRecording {
                partialOutputMessage = L10n.format("NoticePartialUnfinished", keptUnfinishedRecording.note(includingPath: true))
            } else if let partialOutputSaveError {
                partialOutputMessage = L10n.format("NoticePartialSaveFailed", partialOutputSaveError)
            } else if recoveredWebcam != nil {
                partialOutputMessage = L10n.text("NoticeNoPartialScreen")
            } else if noPartialFramesWereCaptured {
                partialOutputMessage = L10n.text("NoticeNoFramesSaved")
            } else {
                partialOutputMessage = L10n.text("NoticeNoPartial")
            }
            alertsAfterRecordersStop.append(
                L10n.format("NoticeUnexpectedStop", partialOutputMessage, streamFailureMessage)
            )
        }

        if let recoveredWebcam {
            if videoSaveFailureDetails == nil {
                alertsAfterRecordersStop.append(recoveredWebcam.note(includingPath: true))
            }
            if activeRecordingWasStartedByAutomation, let failure = automationRecordingError {
                automationRecordingError = AutomationError(failure.code, "\(failure.message) \(recoveredWebcam.note(includingPath: false))")
            }
        }

        RecordingStopPresentation.finish(
            errors: alertsAfterRecordersStop,
            dismissIndicator: dismissProcessingIndicator,
            showError: SaveService.shared.showRecordingError
        )

        if let completedCaptureWithoutEditor {
            if shouldReturnToPickerAfterRecording,
               CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: completedCaptureWithoutEditor) {
                self.showRecordingPicker(for: completedCaptureWithoutEditor)
            }
        }
    }

    private func prepareForNewCaptureRequest(allowOCRInFlight: Bool = false) async -> Bool {
        guard allowOCRInFlight || !isOCRInFlight else { return false }

        if let stopRecordingTask {
            debugRecordingLifecycle("Waiting for ongoing finalize before new capture")
            await stopRecordingTask.value
        }

        dismissScreenshotPicker()
        dismissRecordingPicker()
        dismissStartPanel()
        countdownWindow?.cancel()
        countdownWindow = nil
        dismissWebcamPreview()
        dismissRegionIndicator()

        pendingRecordingTarget = nil
        pendingRecordingType = nil
        shouldReturnToPickerAfterRecording = false
        lastVideoRecordingArtifacts = nil
        activeWebcamOverlaySelection = nil
        webcamPositionEvents = []
        activeRecordingRequest = nil
        activeRecordingWasStartedByAutomation = false
        automationRecordingError = nil
        automationStudioTake = nil
        automationStudioTakeSegment = nil
        automationSegmentScript = nil

        _ = stopMouseClickMonitoring()

        if isStoppingRecording {
            debugRecordingLifecycle("Capture request blocked while finalize in progress")
            return false
        }

        if videoRecorder != nil || webcamRecorder != nil || gifWriter != nil || isRecording {
            endIdleSleepAssertion()
            let stoppingSessionID = activeRecordingSessionID
            beginFinalizingRecordingTake()
            debugRecordingLifecycle("Stopping existing session before new capture")
            await stopRecordingFlow(stoppingSessionID: stoppingSessionID)
        } else {
            dismissStopPanel()
        }

        return true
    }

    private func endIdleSleepAssertion() {
        do {
            try idleSleepAssertion.end()
        } catch {
            NSLog("Unable to release TinyClips idle sleep assertion: \(error.localizedDescription)")
        }
    }

    private func editorWindowClosed(
        continuingWith continuation: @escaping @MainActor () -> Void = {}
    ) {
#if APPSTORE
        StoreReviewPromptCoordinator.shared.editorWindowClosed(continuingWith: continuation)
#else
        continuation()
#endif
    }

    func notifyStoreReviewCaptureWorkBecameIdle() {
#if APPSTORE
        StoreReviewPromptCoordinator.shared.captureWorkBecameIdle()
#endif
    }

    private func scheduleStoreReviewWhenCaptureIsIdle() {
#if APPSTORE
        DispatchQueue.main.async { [weak self] in
            guard let self, !self.isAnyCaptureInProgress, !self.isCaptureWorkActive else { return }
            self.notifyStoreReviewCaptureWorkBecameIdle()
        }
#endif
    }

    private func showScreenshotEditor(
        for url: URL,
        initialSaveURL: URL,
        deleteSourceOnCancel: Bool,
        reopenPickerAfterClose: Bool,
        temporaryFile: ScreenshotTemporaryFileLease? = nil,
        onPresentationFailure: (() -> Void)? = nil,
        onPresentationSuccess: (() -> Void)? = nil
    ) {
        let onSaved: ((URL) -> Void)?
        let onUnexpectedClose: (() -> Void)?
        if let temporaryFile {
            onSaved = { [weak self] savedURL in
                temporaryFile.discard()
                if let self {
                    self.handleEditedScreenshotSave(savedURL)
                } else {
                    SaveService.shared.handleSavedFile(url: savedURL, type: .screenshot)
                }
            }
            onUnexpectedClose = { [self] in
                retainScreenshotAfterUnexpectedClose(
                    temporaryFile,
                    format: ImageFormat(rawValue: temporaryFile.url.pathExtension.lowercased()) ?? .png
                )
            }
        } else {
            onSaved = nil
            onUnexpectedClose = nil
        }
        ScreenshotEditorRegistry.shared.present(
            imageURL: url,
            initialSaveURL: initialSaveURL,
            deleteSourceAfterSave: deleteSourceOnCancel,
            onSaved: onSaved,
            onPresentationFailure: onPresentationFailure,
            onPresentationSuccess: onPresentationSuccess,
            onUnexpectedClose: onUnexpectedClose
        ) { [weak self] resultURL in
            if let resultURL, temporaryFile == nil {
                if let self {
                    self.handleEditedScreenshotSave(resultURL)
                } else {
                    SaveService.shared.handleSavedFile(url: resultURL, type: .screenshot)
                }
            }
            if let temporaryFile {
                temporaryFile.discard()
            } else if resultURL == nil && deleteSourceOnCancel {
                try? FileManager.default.removeItem(at: url)
            }
            DispatchQueue.main.async { [weak self] in
                self?.editorWindowClosed { [weak self] in
                    if reopenPickerAfterClose,
                       CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: .screenshot) {
                        self?.showScreenshotPicker()
                    }
                }
            }
        }
    }

    private func handleEditedScreenshotSave(_ url: URL) {
        SaveService.shared.handleSavedFile(url: url, type: .screenshot, copyToClipboard: false)
        guard CaptureSettings.shared.shouldCopyToClipboard(for: .screenshot),
              !SaveService.shared.copyScreenshotToClipboard(from: url) else { return }
        var sourceURL = url
        var temporaryFile: ScreenshotTemporaryFileLease? = nil
        let ext = url.pathExtension.lowercased()
        let format = ext == "jpeg" ? ImageFormat.jpeg : ImageFormat(rawValue: ext) ?? .png
        _ = recoverScreenshotCopy(sourceURL: &sourceURL, temporaryFile: &temporaryFile, format: format)
    }

    func openRecentCapture(_ item: RecentCaptureItem) {
        guard FileManager.default.fileExists(atPath: item.path) else {
            RecentCaptureStore.shared.remove(item)
            return
        }

        switch item.type {
        case .screenshot:
            showScreenshotEditor(
                for: item.url,
                initialSaveURL: item.url,
                deleteSourceOnCancel: false,
                reopenPickerAfterClose: false
            )
        case .video:
            // A video exported from Studio reopens its project, which is still editable.
            if StudioWindowRegistry.shared.openProject(forExportedVideoAt: item.url) {
                return
            }
            showTrimmer(for: item.url, saveImmediately: true)
        case .gif:
            showGifTrimmer(outputURL: item.url)
        }
    }

    private func showTrimmer(
        for url: URL, saveImmediately: Bool, reopenPickerAfterClose: Bool = false,
        recordingMoments: [Double] = []
    ) {
        if saveImmediately, VideoTrimmerWindow.focusReturningEditor(for: url) { return }
        // Each trimmer owns its take. Opening another never closes or replaces a live one,
        // which may hold the only copy of an unsaved recording or be saving it.
        var windowRef: VideoTrimmerWindow?
        let window = VideoTrimmerWindow(
            videoURL: url,
            isUnsavedTake: !saveImmediately,
            recordingMoments: recordingMoments
        ) { [weak self] result in
            guard let self else { return }
            // Studio takes over the picker return without a movie save or original-file follow-up.
            if let editedURL = result.editedURL {
                SaveService.shared.handleSavedFile(
                    url: editedURL,
                    type: .video,
                    detail: saveImmediately || result.savedTakeURL != nil ? L10n.text("NoticeOriginalKept") : nil
                )
                if let takeURL = result.savedTakeURL {
                    RecentCaptureStore.shared.record(url: takeURL, type: .video)
                }
            } else if let takeURL = result.savedTakeURL {
                SaveService.shared.handleSavedFile(url: takeURL, type: .video)
            }
            if !saveImmediately {
                // A Studio continuation arrives only after the owned copy and its preview are ready.
                try? FileManager.default.removeItem(at: url)
            }
            // Defer release so the window isn't deallocated mid-callback. Only this window is
            // released; a newer trimmer stays referenced.
            let closed = windowRef
            DispatchQueue.main.async { [self] in
                self.trimmerWindows.removeAll { $0 === closed }
                let finished: @MainActor () -> Void = { [weak self] in
                    self?.editorWindowClosed { [weak self] in
                        if reopenPickerAfterClose,
                           CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: .video) {
                            self?.showRecordingPicker(for: .video)
                        }
                    }
                }
                if let projectID = result.studioProjectID {
                    StudioWindowRegistry.shared.afterClose(projectID: projectID, perform: finished)
                } else {
                    finished()
                }
            }
        }
        windowRef = window
        trimmerWindows.append(window)
        // Defer showing to next run loop to avoid issues with menu tracking
        DispatchQueue.main.async {
            self.bringWindowToFront(window)
        }
    }

    private func openStudio(projectID: String, reopenPickerAfterClose: Bool = false) {
        StudioWindowRegistry.shared.open(projectID: projectID) { [weak self] in
            self?.editorWindowClosed { [weak self] in
                if reopenPickerAfterClose,
                   CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: .video) {
                    self?.showRecordingPicker(for: .video)
                }
            }
        }
    }

    /// A separate document: neither Save nor Cancel calls the originating video trimmer.
    @discardableResult
    func openGifSelection(_ source: GifEditorSource, onOpen: (GifTrimmerWindow) -> Void = { _ in }) -> Bool {
        guard source.isVideo else { return false }
        let folder = SaveService.shared.generateURL(for: .gif).deletingLastPathComponent()
        guard !TinyClipsTemporaryFiles.isInsideAnyDirectory(folder, directories: [TinyClipsTemporaryFiles.directoryURL]) else {
            return false
        }
        let stem = (source.suggestedName as NSString).deletingPathExtension
        onOpen(showGifTrimmer(source: source, outputURL: folder.appendingPathComponent(stem + ".gif")))
        return true
    }

    @discardableResult
    private func showGifTrimmer(
        source: GifEditorSource? = nil,
        outputURL: URL,
        discardsCaptureOnCancel: Bool = false,
        reopenPickerAfterClose: Bool = false
    ) -> GifTrimmerWindow {
        var windowRef: GifTrimmerWindow?
        let isSelection = source?.isVideo == true
        let window = GifTrimmerWindow(
            source: source,
            outputURL: outputURL,
            discardsCaptureOnCancel: discardsCaptureOnCancel
        ) { [weak self] resultURL in
            guard let self else { return }
            if let resultURL {
                SaveService.shared.handleSavedFile(url: resultURL, type: .gif)
            }
            let closed = windowRef
            DispatchQueue.main.async { [self] in
                self.gifTrimmerWindows.removeAll { $0 === closed }
                guard !isSelection else { return }
                self.editorWindowClosed { [weak self] in
                    if reopenPickerAfterClose,
                       CaptureSettings.shared.shouldShowCapturePickerAfterCapture(for: .gif) {
                        self?.showRecordingPicker(for: .gif)
                    }
                }
            }
        }
        windowRef = window
        gifTrimmerWindows.append(window)
        DispatchQueue.main.async {
            if !window.didComplete { self.bringWindowToFront(window) }
        }
        return window
    }

    private func pendingGifCapacity() -> GifCapacity? {
        guard pendingRecordingType == .gif, let target = pendingRecordingTarget else { return nil }
        return GifWriter.capacity(pixelWidth: target.region.pixelWidth, pixelHeight: target.region.pixelHeight)
    }

    private func showStartPanel(gifNotice: String? = nil) {
        let panel = StartRecordingPanel(
            captureType: pendingRecordingType ?? .video,
            forStudio: pendingVideoIsForStudio,
            target: pendingRecordingTarget,
            segment: pendingVideoIsForStudio ? studioSegmentSetup : nil,
            gifCapacity: pendingGifCapacity(),
            gifNotice: gifNotice,
            onStart: { [weak self] systemAudio, microphoneSelection, webcamSelection, mouseClicksEnabled, recordShortcuts, _, gifDuration in
                guard
                    let self,
                    let target = self.pendingRecordingTarget,
                    let type = self.pendingRecordingType
                else { return }

                if type == .gif, let capacity = self.pendingGifCapacity(), !capacity.fits(gifDuration) {
                    // The GIF frame rate changed while the panel was open; choose again.
                    self.dismissStartPanel()
                    self.showStartPanel(
                        gifNotice: gifDuration == .manual ? L10n.text("RecoveryUIGIFAreaTooLarge") : capacity.unavailableReason(for: gifDuration)
                            ?? L10n.text("CaptureFeedbackGIFLength")
                    )
                    return
                }

                let countdownEnabled = self.pendingRecordingCountdownEnabled
                let countdownDuration = self.pendingRecordingCountdownDuration
                let videoTimeLimitMinutes = self.pendingVideoTimeLimitMinutes

                self.pendingRecordingTarget = nil
                self.pendingRecordingType = nil
                self.dismissStartPanel()

                switch type {
                case .video:
                    if self.pendingVideoIsForStudio {
                        CaptureSettings.shared.studioShowClickHighlights = mouseClicksEnabled
                    }
                    self.beginVideoRecording(
                        target: target,
                        systemAudio: systemAudio,
                        microphone: microphoneSelection.enabled,
                        selectedMicrophoneID: microphoneSelection.deviceID,
                        webcamSelection: webcamSelection,
                        mouseClicksEnabled: mouseClicksEnabled,
                        timeLimitMinutes: videoTimeLimitMinutes,
                        countdownEnabled: countdownEnabled,
                        countdownDuration: countdownDuration,
                        studioModeEnabled: self.pendingVideoIsForStudio,
                        recordShortcuts: recordShortcuts
                    )
                case .gif:
                    self.beginGifRecording(
                        target: target,
                        mouseClicksEnabled: mouseClicksEnabled,
                        duration: gifDuration,
                        countdownEnabled: countdownEnabled,
                        countdownDuration: countdownDuration
                    )
                case .screenshot:
                    break
                }
            },
            onCancel: { [weak self] in
                self?.pendingRecordingTarget = nil
                self?.pendingRecordingType = nil
                self?.pendingVideoTimeLimitMinutes = CaptureSettings.shared.videoRecordingTimeLimitMinutes
                self?.dismissStartPanel()
                self?.dismissRegionIndicator()
                self?.finishStudioSegment(.success(nil))
                self?.scheduleStoreReviewWhenCaptureIsIdle()
            }
        )
        panel.show(at: recordPanelPosition)
        self.startPanel = panel
    }

    private func dismissStartPanel() {
        if let origin = startPanel?.movedPosition {
            recordPanelPosition = origin
        }
        startPanel?.dismiss()
        startPanel = nil
    }

    private func showStopPanel() {
        // A panel prepared before the recording started is already left out of it.
        if let panel = stopPanel {
            panel.show(at: recordPanelPosition)
            return
        }
        let panel = makeStopPanel()
        panel.show(at: recordPanelPosition)
        self.stopPanel = panel
    }

    /// When Tiny Clips is included in captures, the stop panel would put the Mark moment count in
    /// the picture. It is made before the stream starts so its window can be left out from the
    /// first frame. If ScreenCaptureKit cannot name it, the take offers no Mark moment instead.
    private func prepareStopPanelExclusionIfNeeded(sessionID: UInt64) async -> SCWindow? {
        guard canMarkRecordingMoments, CaptureSettings.shared.includeTinyClipsInCapture else { return nil }
        dismissStopPanel()
        let panel = makeStopPanel()
        stopPanel = panel
        panel.prepareHidden(at: recordPanelPosition)

        let windowID = CGWindowID(panel.windowNumber)
        for attempt in 0..<3 {
            if let content = try? await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: false),
               let window = content.windows.first(where: { $0.windowID == windowID }) {
                guard stopPanel === panel, activeRecordingSessionID == sessionID else { return nil }
                return window
            }
            if attempt < 2 {
                try? await Task.sleep(nanoseconds: 50_000_000)
            }
        }

        if stopPanel === panel {
            dismissStopPanel()
            canMarkRecordingMoments = false
        }
        debugRecordingLifecycle("Mark moment was turned off because ScreenCaptureKit could not exclude the stop panel")
        return nil
    }

    private func makeStopPanel() -> StopRecordingPanel {
        let panel = StopRecordingPanel(
            captureManager: self,
            onPauseResume: { [weak self] in
                do { try self?.togglePauseRecording() }
                catch { SaveService.shared.showError(error.localizedDescription) }
            },
            onRestart: { [weak self] in
                Task { @MainActor [weak self] in
                    do { try await self?.restartRecording() }
                    catch { SaveService.shared.showError(error.localizedDescription) }
                }
            },
            onDiscard: { [weak self] in
                self?.discardRecording()
            },
            onStop: { [weak self] in
                self?.stopRecording()
            }
        )
        // Mark moment's count must never be recorded.
        if canMarkRecordingMoments {
            panel.sharingType = .none
        }
        return panel
    }

    private func dismissStopPanel() {
        if let panel = stopPanel, !panel.ignoresMouseEvents, let origin = panel.movedPosition {
            recordPanelPosition = origin
        }
        stopPanel?.close()
        stopPanel = nil
    }

    private func prepareTeleprompterIfNeeded(region: CaptureRegion, sessionID: UInt64) async -> SCWindow? {
        let settings = CaptureSettings.shared
        // A plan segment's script shows even when the teleprompter setting is off.
        guard let transcript = RecordingTeleprompter.transcript(
            script: activeStudioSegment?.script ?? automationSegmentScript,
            globalEnabled: settings.teleprompterEnabled,
            saved: settings.teleprompterTranscript
        ) else { return nil }

        dismissTeleprompter()
        let panel = RecordingTeleprompter.makePanel(transcript: transcript, settings: settings)
        teleprompterPanel = panel
        panel.prepareHidden(relativeTo: region)

        let windowID = CGWindowID(panel.windowNumber)
        for attempt in 0..<3 {
            if let content = try? await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: false),
               let window = content.windows.first(where: { $0.windowID == windowID }) {
                guard teleprompterPanel === panel,
                      activeRecordingSessionID == sessionID else {
                    return nil
                }
                return window
            }
            if attempt < 2 {
                try? await Task.sleep(nanoseconds: 50_000_000)
            }
        }

        if teleprompterPanel === panel {
            dismissTeleprompter()
        }
        debugRecordingLifecycle("Teleprompter was hidden because ScreenCaptureKit could not exclude its window")
        return nil
    }

    private func dismissTeleprompter() {
        teleprompterPanel?.orderOut(nil)
        let panel = teleprompterPanel
        teleprompterPanel = nil
        // Defer the final release so the panel isn't deallocated mid-callback.
        DispatchQueue.main.async {
            panel?.close()
        }
    }

    private func showWebcamPreview(
        session: AVCaptureSession?,
        selection: StartRecordingPanel.WebcamSelection,
        region: CaptureRegion
    ) {
        dismissWebcamPreview()
        guard let session else { return }

        let panel = WebcamPreviewPanel(
            session: session,
            selection: selection,
            region: region
        ) { [weak self] corner in
            guard let self, var selection = self.activeWebcamOverlaySelection else { return }
            selection.corner = corner
            self.activeWebcamOverlaySelection = selection
            if self.webcamPositionEvents.last?.corner.lowercased() != corner.lowercased() {
                self.webcamPositionEvents.append(.init(
                    time: self.videoRecorder?.currentTimelineTime() ?? .zero,
                    corner: corner
                ))
            }
            CaptureSettings.shared.webcamCorner = corner
        }
        panel.show()
        webcamPreviewPanel = panel
    }

    private func dismissWebcamPreview() {
        webcamPreviewPanel?.close()
        webcamPreviewPanel = nil
    }

    private func showProcessingIndicator(
        message: String = L10n.text("CaptureFeedbackProcessing"),
        status: String? = L10n.text("CaptureFeedbackPreparingExport")
    ) {
        guard processingIndicatorWindow == nil else { return }
        let window = ProcessingIndicatorWindow(message: message, status: status, progress: 0.0)
        processingIndicatorWindow = window
        processingIndicatorShownAt = Date()
        window.show()
    }

    private func updateProcessingProgress(_ progress: Double, status: String? = nil) {
        guard let window = processingIndicatorWindow else { return }
        let clampedProgress = min(max(progress, 0), 1)
        window.updateProgress(clampedProgress)
        if let status {
            window.updateStatus(status)
        }
    }

    private func updateProcessingMessage(_ message: String) {
        processingIndicatorWindow?.updateMessage(message)
    }

    private func dismissProcessingIndicator(immediately: Bool = false) {
        guard let window = processingIndicatorWindow else { return }

        func dismissNow() {
            guard self.processingIndicatorWindow === window else { return }
            window.close()
            processingIndicatorWindow = nil
            processingIndicatorShownAt = nil
        }

        if immediately {
            dismissNow()
            return
        }

        // Ensure users can see the bar reach completion before the panel closes.
        updateProcessingProgress(1.0, status: L10n.text("TrimDone"))

        let minimumVisibleDuration = processingIndicatorMinimumVisibleDuration
        processingIndicatorMinimumVisibleDuration = 0.35
        let minimumCompletionVisibleDuration: TimeInterval = 0.2
        let elapsed = Date().timeIntervalSince(processingIndicatorShownAt ?? .distantPast)
        let remaining = max(
            minimumCompletionVisibleDuration,
            max(0, minimumVisibleDuration - elapsed)
        )

        Task { @MainActor in
            try? await Task.sleep(nanoseconds: UInt64(remaining * 1_000_000_000))
            dismissNow()
        }
    }

    private func dismissRegionIndicator() {
        regionIndicatorPanel?.close()
        regionIndicatorPanel = nil
    }

    private func resetRecordingAudioStatus() {
        recordingSystemAudioEnabled = false
        recordingMicrophoneEnabled = false
        isRecordingSystemAudioMuted = false
        isRecordingMicrophoneMuted = false
        activeMicrophoneName = nil
        activeWebcamName = nil
        microphoneLevel = 0
        microphoneWarningMessage = nil
    }

    private func scheduleVideoAutoStopIfNeeded(timeLimitMinutes: Int, sessionID: UInt64) {
        cancelVideoAutoStopTask()

        guard timeLimitMinutes > 0 else { return }
        let durationInNanoseconds = UInt64(timeLimitMinutes) * 60 * 1_000_000_000

        videoAutoStopTask = Task { @MainActor [weak self] in
            guard let self else { return }
            try? await Task.sleep(nanoseconds: durationInNanoseconds)
            guard !Task.isCancelled else { return }
            guard self.isRecording, self.videoRecorder != nil, self.activeRecordingSessionID == sessionID else { return }
            self.stopRecording()
        }
    }

    private func cancelVideoAutoStopTask() {
        videoAutoStopTask?.cancel()
        videoAutoStopTask = nil
    }

    private func showCountdownThen(
        for type: CaptureType,
        countdownEnabled: Bool? = nil,
        countdownDuration: Int? = nil,
        action: @escaping () -> Void
    ) {
        let settings = CaptureSettings.shared
        let defaultEnabled: Bool
        let defaultDuration: Int

        switch type {
        case .video:
            defaultEnabled = settings.videoCountdownEnabled
            defaultDuration = settings.videoCountdownDuration
        case .gif:
            defaultEnabled = settings.gifCountdownEnabled
            defaultDuration = settings.gifCountdownDuration
        case .screenshot:
            defaultEnabled = settings.screenshotCountdownEnabled
            defaultDuration = settings.screenshotCountdownDuration
        }

        let enabled = countdownEnabled ?? defaultEnabled
        let duration = countdownDuration ?? defaultDuration

        guard enabled else {
            action()
            return
        }
        let window = CountdownWindow(duration: duration, onCancel: { [weak self] in
            guard let self else { return }
            self.countdownWindow = nil
            self.applyRecordingTrigger(.abandon)
            self.dismissRegionIndicator()
            self.finishStudioSegment(.success(nil))
            self.notifyStoreReviewCaptureWorkBecameIdle()
        }) { [weak self] in
            self?.countdownWindow = nil
            action()
        }
        self.countdownWindow = window
        window.show()
    }

    private func showOnboardingIfNeeded() {
        let settings = CaptureSettings.shared
        if settings.hasCompletedOnboarding {
            showWhatsNewIfNeeded()
            return
        }
        guard onboardingWindow == nil else { return }

        // New installations get the tour, not a second introduction on their next launch.
        CaptureSettings.markWhatsNewSeen()

        let window = OnboardingWizardWindow(applyShortcut: { [weak self] binding, action in
            guard let self else { return L10n.text("WelcomeShortcutUnavailable") }
            return self.applyCaptureHotKey(binding, for: action)
        }) { [weak self] completed in
            if completed {
                settings.hasCompletedOnboarding = true
            }
            DispatchQueue.main.async {
                self?.onboardingWindow = nil
            }
        }
        onboardingWindow = window

        DispatchQueue.main.async {
            self.bringWindowToFront(window)
        }
    }

    private func showWhatsNewIfNeeded() {
        guard whatsNewWindow == nil, CaptureSettings.shouldShowWhatsNew() else { return }
        let window = WhatsNewWindow { [weak self] in
            CaptureSettings.markWhatsNewSeen()
            DispatchQueue.main.async {
                self?.whatsNewWindow = nil
            }
        }
        whatsNewWindow = window
        DispatchQueue.main.async { [weak self] in
            self?.bringWindowToFront(window)
        }
    }

    func showGuide() {
        _ = showGuide(topic: nil)
    }

    func showGuide(topic: GuideSection?) -> GuideSection {
        if let guideWindow {
            if let topic { guideWindow.selectTopic(topic) }
            DispatchQueue.main.async {
                self.bringWindowToFront(guideWindow)
            }
            return guideWindow.selectedTopic
        }

        let window = GuideWindow(onDismiss: { [weak self] in
            DispatchQueue.main.async {
                self?.guideWindow = nil
            }
        })

        if let topic { window.selectTopic(topic) }
        self.guideWindow = window
        DispatchQueue.main.async {
            self.bringWindowToFront(window)
        }
        return window.selectedTopic
    }

    private func showRecordingPicker(for type: CaptureType, cursorScreen: NSScreen? = nil, forSegment: Bool = false) {
        guard studioSegmentReceiver == nil || forSegment else { return }
        dismissScreenshotPicker()
        dismissRecordingPicker()

        let settings = CaptureSettings.shared
        let countdownEnabled: Bool
        let countdownDuration: Int

        switch type {
        case .video:
            countdownEnabled = settings.videoCountdownEnabled
            countdownDuration = settings.videoCountdownDuration
        case .gif:
            countdownEnabled = settings.gifCountdownEnabled
            countdownDuration = settings.gifCountdownDuration
        case .screenshot:
            countdownEnabled = settings.screenshotCountdownEnabled
            countdownDuration = settings.screenshotCountdownDuration
        }

        let intent = CapturePickerIntent(
            captureType: type,
            forStudio: pendingVideoIsForStudio
        )
        let panel = CapturePickerPanel(
            intent: intent,
            countdownEnabled: countdownEnabled,
            countdownDuration: countdownDuration,
            videoTimeLimitMinutes: settings.videoRecordingTimeLimitMinutes,
            onCapture: { [weak self] mode, enabled, duration, videoTimeLimitMinutes in
                guard let self else { return }
                self.dismissRecordingPicker()
                if intent.captureType == .video {
                    settings.videoRecordingTimeLimitMinutes = videoTimeLimitMinutes
                }
                Task {
                    await self.performRecordingSetup(
                        type: intent.captureType,
                        mode: mode,
                        countdownEnabled: enabled,
                        countdownDuration: duration,
                        videoTimeLimitMinutes: videoTimeLimitMinutes,
                        shouldReturnToPicker: true,
                        cursorScreen: cursorScreen
                    )
                }
            },
            onCancel: { [weak self] in
                self?.dismissRecordingPicker()
                self?.finishStudioSegment(.success(nil))
                self?.scheduleStoreReviewWhenCaptureIsIdle()
            }
        )
        panel.show(at: recordPanelPosition)
        self.recordingPickerPanel = panel
    }

    private func dismissRecordingPicker() {
        if let origin = recordingPickerPanel?.movedPosition {
            recordPanelPosition = origin
        }
        recordingPickerPanel?.dismiss()
        recordingPickerPanel = nil
    }

    private func performRecordingSetup(
        type: CaptureType,
        mode: CapturePickerMode,
        countdownEnabled: Bool,
        countdownDuration: Int,
        videoTimeLimitMinutes: Int,
        shouldReturnToPicker: Bool,
        cursorScreen: NSScreen? = nil,
        chooseTarget: (() async -> CaptureTarget?)? = nil
    ) async {
        let ownsPreparationState = !isCapturePreparationInProgress
        if ownsPreparationState {
            isCapturePreparationInProgress = true
        }
        defer {
            if ownsPreparationState {
                isCapturePreparationInProgress = false
            }
        }

        let chosenTarget: CaptureTarget?
        if let chooseTarget {
            chosenTarget = await chooseTarget()
        } else {
            chosenTarget = await chooseCaptureTarget(for: mode, cursorScreen: cursorScreen)
        }
        guard let target = chosenTarget else {
            if studioSegmentReceiver != nil {
                finishStudioSegment(.success(nil))
            } else if shouldReturnToPicker {
                showRecordingPicker(for: type, cursorScreen: cursorScreen)
            }
            return
        }

        pendingRecordingTarget = target
        pendingRecordingType = type
        shouldReturnToPickerAfterRecording = shouldReturnToPicker && studioSegmentReceiver == nil
        pendingRecordingCountdownEnabled = countdownEnabled
        pendingRecordingCountdownDuration = countdownDuration
        pendingVideoTimeLimitMinutes = videoTimeLimitMinutes

        dismissRegionIndicator()

        showRecordingOutline(for: target)
        showStartPanel()
    }

    private func showRecordingOutline(for target: CaptureTarget) {
        guard target.showsRegionOutline, CaptureSettings.shared.showRegionIndicator else { return }
        let panel = RegionIndicatorPanel(region: target.region)
        panel.show()
        regionIndicatorPanel = panel
    }

    private func chooseCaptureTarget(for mode: CapturePickerMode, cursorScreen: NSScreen?) async -> CaptureTarget? {
        switch mode {
        case .region:
            guard let region = await RegionSelector.selectRegion() else { return nil }
            return CaptureTarget(region: region, studioCaptureKind: .region)
        case .screen:
            let screen = await chooseScreenForCapture(cursorScreen: cursorScreen)
            guard let screen else { return nil }
            guard let region = CaptureRegion.fullScreen(for: screen) else { return nil }
            return CaptureTarget(region: region, studioCaptureKind: .display)
        case .window:
            guard let window = await WindowSelector.selectWindow() else { return nil }
            guard let target = CaptureTarget(window: window) else {
                SaveService.shared.showError(CaptureError.windowUnavailable.localizedDescription)
                return nil
            }
            return target
        case .windowArea:
            guard let window = await WindowSelector.selectWindowArea(),
                  let selection = WindowAreaCaptureResolver.resolve(window: window)
            else {
                return nil
            }
            return CaptureTarget(
                region: selection.region,
                studioCaptureKind: .window,
                windowAreaSelection: selection
            )
        case .scrolling:
            return nil
        }
    }

    // MARK: - Plan Segments

    private func studioSegmentEnvironment(for segment: StudioPlanSegment) -> StudioSegmentLiveEnvironment {
        let displays = AutomationCaptureEnvironment.displays()
        func named(_ hint: String?) -> Bool {
            !(hint?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ?? true)
        }
        let microphones = named(segment.recording?.microphoneDevice)
            ? MicrophoneDeviceCatalog.availableOptions().map { StudioDeviceCandidate(id: $0.id, name: $0.name) }
            : []
        let cameras = named(segment.recording?.cameraDevice)
            ? WebcamDeviceCatalog.availableOptions().map { StudioDeviceCandidate(id: $0.id, name: $0.name) }
            : []
        let candidates = StudioSegmentEnvironment(
            displays: displays.enumerated().map { index, display in
                StudioDisplayCandidate(
                    names: StudioDisplayCandidate.names(
                        index: index,
                        localizedName: display.name,
                        isBuiltIn: CGDisplayIsBuiltin(display.displayID) != 0
                    ),
                    width: display.pixelWidth,
                    height: display.pixelHeight
                )
            },
            microphones: microphones,
            cameras: cameras
        )
        return StudioSegmentLiveEnvironment(displays: displays, candidates: candidates)
    }

    /// Records the target the segment names, or asks for one. A display that is not here is said
    /// first, so another display is never used without the user choosing it.
    private func performStudioSegmentSetup(
        _ resolution: StudioSegmentResolution,
        environment: StudioSegmentLiveEnvironment,
        cursorScreen: NSScreen?
    ) async {
        if let notice = resolution.targetNotice {
            SaveService.shared.showNotice(notice)
        }
        let settings = CaptureSettings.shared
        let pickerMode: CapturePickerMode
        switch resolution.mode {
        case .window: pickerMode = .window
        case .region: pickerMode = .region
        case .screen, .ask, .camera: pickerMode = .screen
        }
        await performRecordingSetup(
            type: .video,
            mode: pickerMode,
            countdownEnabled: settings.videoCountdownEnabled,
            countdownDuration: settings.videoCountdownDuration,
            videoTimeLimitMinutes: settings.videoRecordingTimeLimitMinutes,
            shouldReturnToPicker: false,
            cursorScreen: cursorScreen,
            chooseTarget: { [weak self] in
                await self?.studioSegmentTarget(for: resolution, environment: environment, cursorScreen: cursorScreen)
            }
        )
    }

    private func studioSegmentTarget(
        for resolution: StudioSegmentResolution,
        environment: StudioSegmentLiveEnvironment,
        cursorScreen: NSScreen?
    ) async -> CaptureTarget? {
        switch resolution.mode {
        case .screen:
            if let index = resolution.displayIndex {
                let display = environment.displays[index]
                return CaptureTarget(
                    region: CaptureRegion(
                        sourceRect: CGRect(origin: .zero, size: display.pointSize),
                        displayID: display.displayID,
                        scaleFactor: display.scaleFactor
                    ),
                    studioCaptureKind: .display
                )
            }
            guard resolution.targetUnavailable else {
                return await chooseCaptureTarget(for: .screen, cursorScreen: cursorScreen)
            }
            guard let screen = await askForStudioSegmentScreen(),
                  let region = CaptureRegion.fullScreen(for: screen) else { return nil }
            return CaptureTarget(region: region, studioCaptureKind: .display)
        case .window:
            return await chooseCaptureTarget(for: .window, cursorScreen: cursorScreen)
        case .region:
            if let index = resolution.displayIndex, let pixels = resolution.region,
               let target = studioSegmentRegionTarget(pixels, on: environment.displays[index]) {
                return target
            }
            // A planned region on a display that was not named or is not here: the user picks the
            // display, and the region is placed on it.
            guard resolution.displayIndex == nil,
                  let planned = activeStudioSegment?.segment.capture?.region, planned.isValid else {
                return await chooseCaptureTarget(for: .region, cursorScreen: cursorScreen)
            }
            guard let screen = await askForStudioSegmentScreen() else { return nil }
            let screenID = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID
            if let display = AutomationCaptureEnvironment.displays().first(where: { $0.displayID == screenID }),
               let pixels = StudioSegmentIntentResolver.pixels(of: planned, width: display.pixelWidth, height: display.pixelHeight),
               let target = studioSegmentRegionTarget(pixels, on: display) {
                return target
            }
            return await chooseCaptureTarget(for: .region, cursorScreen: cursorScreen)
        case .ask, .camera:
            return await chooseCaptureTarget(for: .region, cursorScreen: cursorScreen)
        }
    }

    private func askForStudioSegmentScreen() async -> NSScreen? {
        NSScreen.screens.count > 1 ? await pickScreen() : mainScreen()
    }

    private func studioSegmentRegionTarget(_ pixels: StudioPixelRect, on display: AutomationDisplayGeometry) -> CaptureTarget? {
        let pixelRect = CGRect(x: pixels.x, y: pixels.y, width: pixels.width, height: pixels.height)
        guard let sourceRect = try? AutomationCaptureTargets.sourceRect(forPixelRect: pixelRect, on: display) else {
            return nil
        }
        return CaptureTarget(
            region: CaptureRegion(
                sourceRect: sourceRect,
                displayID: display.displayID,
                scaleFactor: display.scaleFactor
            ).pixelAligned(),
            studioCaptureKind: .region
        )
    }

    /// The session-only overrides and notices the start panel shows for a plan segment.
    private var studioSegmentSetup: StartRecordingPanel.SegmentSetup? {
        guard let segment = activeStudioSegment, studioSegmentReceiver != nil else { return nil }
        let resolution = studioSegmentResolution
        return StartRecordingPanel.SegmentSetup(
            cue: segment.cue,
            systemAudio: resolution?.recordSystemAudio,
            microphone: resolution?.recordMicrophone,
            microphoneDeviceID: resolution?.microphoneDeviceID,
            webcam: resolution?.webcamEnabled,
            webcamDeviceID: resolution?.webcamDeviceID,
            notices: resolution?.deviceNotices ?? []
        )
    }

    private func pickScreen(frozenFrames: [CGDirectDisplayID: FrozenDisplayFrame]? = nil) async -> NSScreen? {
        let screen = await withCheckedContinuation { (continuation: CheckedContinuation<NSScreen?, Never>) in
            let picker = ScreenPickerWindow(frozenFrames: frozenFrames) { screen in
                continuation.resume(returning: screen)
            }
            self.screenPickerWindow = picker
            picker.show()
        }
        DispatchQueue.main.async {
            self.screenPickerWindow = nil
            self.scheduleStoreReviewWhenCaptureIsIdle()
        }
        return screen
    }

    private func chooseScreenForCapture(
        cursorScreen: NSScreen?,
        frozenFrames: [CGDirectDisplayID: FrozenDisplayFrame]? = nil
    ) async -> NSScreen? {
        switch CaptureSettings.shared.multiMonitorCaptureMode {
        case .askEveryTime:
            if NSScreen.screens.count > 1 {
                return await pickScreen(frozenFrames: frozenFrames)
            }
            return mainScreen()
        case .displayUnderCursor:
            return cursorScreen ?? screenUnderMouseCursor() ?? mainScreen()
        case .mainDisplay:
            return mainScreen()
        }
    }

    private func mainScreen() -> NSScreen? {
        let mainDisplayID = CGMainDisplayID()
        return NSScreen.screens.first {
            ($0.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) == mainDisplayID
        } ?? NSScreen.screens.first
    }

    private func screenUnderMouseCursor() -> NSScreen? {
        let mouseLocation = NSEvent.mouseLocation
        return NSScreen.screens.first(where: { $0.frame.contains(mouseLocation) })
    }

    /// Updates consumers that depend on the geometry the stream was actually configured from.
    private func adoptResolvedRecordingRegion(_ region: CaptureRegion?) {
        guard let region else { return }
        if activeMouseClickRegion != nil {
            activeMouseClickRegion = region
        }
        studioRecordingCoordinator?.updateCaptureRegion(region)
    }

    private func startMouseClickMonitoringIfNeeded(for type: CaptureType, target: CaptureTarget) {
        guard shouldCaptureMouseClicks(for: type) else {
            _ = stopMouseClickMonitoring()
            return
        }

        _ = stopMouseClickMonitoring()

        let monitor = MouseClickMonitor(windowID: target.window?.windowID)
        // Studio stores clicks on the recording timeline, and drops the ones made while paused or
        // before the first frame because nothing in the video corresponds to them.
        var timelineTimeProvider: (() -> TimeInterval?)?
        if type == .video, studioRecordingCoordinator != nil {
            timelineTimeProvider = { [weak self] in
                guard let self,
                      !self.isRecordingPaused,
                      let seconds = self.videoRecorder?.currentTimelineTimeIfStarted()?.seconds,
                      seconds.isFinite else {
                    return nil
                }
                return seconds
            }
        } else if type == .gif {
            timelineTimeProvider = { [weak self] in
                self?.gifWriter?.timelineTime()
            }
        }
        monitor.start(timelineTimeProvider: timelineTimeProvider)
        mouseClickMonitor = monitor
        activeMouseClickRegion = target.region
        activeMouseClickCaptureType = type
    }

    private func stopMouseClickMonitoring() -> (type: CaptureType, region: CaptureRegion, events: [MouseClickEvent])? {
        guard let mouseClickMonitor, let activeMouseClickRegion, let activeMouseClickCaptureType else {
            return nil
        }

        let events = mouseClickMonitor.stop()
        self.mouseClickMonitor = nil
        self.activeMouseClickRegion = nil
        self.activeMouseClickCaptureType = nil

        return (activeMouseClickCaptureType, activeMouseClickRegion, events)
    }

    private func shouldCaptureMouseClicks(for type: CaptureType) -> Bool {
        if let activeMouseClickCaptureEnabledOverride {
            return activeMouseClickCaptureEnabledOverride
        }
        return CaptureSettings.shared.shouldShowMouseClickVisuals(for: type)
    }

    private func webcamCompanionURL(for primaryVideoURL: URL) -> URL {
        let stem = primaryVideoURL.deletingPathExtension().lastPathComponent
        return SaveService.uniqueURL(in: primaryVideoURL.deletingLastPathComponent(), filename: "\(stem)-webcam.mp4")
    }

    func recoverWebcam(at cameraURL: URL, fromStudio: Bool, beside screenURL: URL?) async -> RecoveredWebcam? {
        let isTemporary = fromStudio
            || cameraURL.deletingLastPathComponent().standardizedFileURL == TinyClipsTemporaryFiles.directoryURL.standardizedFileURL
        let destination = isTemporary
            ? webcamCompanionURL(for: screenURL ?? SaveService.shared.generateURL(for: .video))
            : nil
        let webcam = await Task.detached(priority: .userInitiated) {
            RecoveredWebcam.keep(fileAt: cameraURL, movingTo: destination)
        }.value
        if let webcam, webcam.isInSaveFolder {
            RecentCaptureStore.shared.record(url: webcam.url, type: .video)
        }
        return webcam
    }

    private func nextRecordingSessionID() -> UInt64 {
        recordingSessionCounter += 1
        return recordingSessionCounter
    }

    /// Moves the take through its lifecycle. A move it cannot make is logged and ignored.
    @discardableResult
    private func applyRecordingTrigger(_ trigger: RecordingTrigger) -> Bool {
        guard recordingLifecycle.canApply(trigger) else {
            debugRecordingLifecycle("Ignored \(trigger.rawValue) while \(recordingLifecycle.phase.rawValue)")
            return false
        }
        recordingLifecycle.apply(trigger)
        return true
    }

    /// A video or GIF take was asked for: it is starting, or counting down first. A restarted
    /// take is already starting.
    private func beginRecordingTake(countdown: Bool) {
        switch recordingLifecycle.phase {
        case .idle:
            recordingLifecycle.apply(.prepare)
        case .starting:
            break
        default:
            debugRecordingLifecycle("A take began while the last one was \(recordingLifecycle.phase.rawValue)")
            recordingLifecycle.apply(.abandon)
            recordingLifecycle.apply(.prepare)
        }
        if countdown {
            recordingLifecycle.apply(.beginCountdown)
        }
    }

    private func reserveRecordingSession() -> UInt64? {
        let sessionID = nextRecordingSessionID()
        guard recordingLifecycle.apply(.reserve, sessionID: sessionID) else {
            debugRecordingLifecycle("Ignored session \(sessionID) while the take was \(recordingLifecycle.phase.rawValue)")
            return nil
        }
        return sessionID
    }

    /// The take stopped and is being finalized. Recorders left without a running take are
    /// finalized the same way, so a second Stop still sees one in progress.
    private func beginFinalizingRecordingTake() {
        if recordingLifecycle.apply(.stop) { return }
        if !recordingLifecycle.canApply(.endSetup) {
            debugRecordingLifecycle("Finalizing recorders while the take was \(recordingLifecycle.phase.rawValue)")
            recordingLifecycle.apply(.abandon)
            recordingLifecycle.apply(.prepare)
        }
        recordingLifecycle.apply(.endSetup)
    }

    private func debugRecordingLifecycle(_ message: String) {
#if DEBUG
        print("[CaptureManager] \(message)")
#endif
    }

    nonisolated private static func appVersionString() -> String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
    }

    // Bridges synchronous CPU-heavy work to a background queue so it does not
    // block the @MainActor run loop (which would freeze the processing indicator).
    nonisolated private static func runOffMainThrowing<T>(_ work: @escaping () throws -> T) async throws -> T {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<T, Error>) in
            DispatchQueue.global(qos: .userInitiated).async {
                do {
                    continuation.resume(returning: try work())
                } catch {
                    continuation.resume(throwing: error)
                }
            }
        }
    }

    nonisolated private static func overlayVideoOffMain(
        sourceURL: URL,
        region: CaptureRegion,
        events: [MouseClickEvent],
        outputURL: URL,
        style: MouseClickOverlayStyle,
        codec: VideoCodec,
        onProgress: ((Double) -> Void)? = nil
    ) async throws -> URL {
        try await Task.detached(priority: .userInitiated) {
            try await MouseClickOverlayProcessor.overlayOnVideo(
                sourceURL: sourceURL,
                region: region,
                events: events,
                outputURL: outputURL,
                style: style,
                codec: codec,
                onProgress: onProgress
            )
        }.value
    }

    nonisolated private static func mixDownAudioOffMain(at url: URL) async -> RecordingAudioMixdown.Outcome {
        await Task.detached(priority: .userInitiated) {
            await RecordingAudioMixdown.mixDownIfNeeded(at: url)
        }.value
    }

    nonisolated private static func overlayBrandingVideoOffMain(
        sourceURL: URL,
        outputURL: URL,
        includeBranding: Bool,
        webcamOverlay: BrandingOverlayProcessor.WebcamOverlayOptions?,
        codec: VideoCodec,
        onProgress: ((Double) -> Void)? = nil
    ) async throws -> URL {
        try await Task.detached(priority: .userInitiated) {
            try await BrandingOverlayProcessor.overlayOnVideo(
                sourceURL: sourceURL,
                outputURL: outputURL,
                includeBranding: includeBranding,
                webcamOverlay: webcamOverlay,
                codec: codec,
                onProgress: onProgress
            )
        }.value
    }
}
