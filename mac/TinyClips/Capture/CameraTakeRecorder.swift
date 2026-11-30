import AVFoundation
import CoreMedia
import CoreVideo
import Foundation

/// Where a camera-only take is recorded until the editor has imported it, and how that folder is kept tidy.
enum CameraTakeFiles {
    static let folderName = "StudioCameraTakes"
    static let filePrefix = "camera-take-"
    static let fileExtension = "mp4"
    static let maximumAge: TimeInterval = 7 * 24 * 60 * 60

    struct Entry: Equatable {
        let url: URL
        let modified: Date
    }

    static func defaultDirectory(fileManager: FileManager = .default) -> URL {
        let base = fileManager.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? fileManager.temporaryDirectory
        return base
            .appendingPathComponent("TinyClips", isDirectory: true)
            .appendingPathComponent(folderName, isDirectory: true)
    }

    static func newFileName(id: UUID = UUID()) -> String {
        "\(filePrefix)\(id.uuidString.lowercased()).\(fileExtension)"
    }

    static func isTakeFile(_ name: String) -> Bool {
        name.hasPrefix(filePrefix) && name.hasSuffix(".\(fileExtension)")
    }

    /// Only files this recorder made, and only once they are older than `maxAge`.
    static func staleEntries(_ entries: [Entry], now: Date, maxAge: TimeInterval = CameraTakeFiles.maximumAge) -> [Entry] {
        entries.filter { isTakeFile($0.url.lastPathComponent) && now.timeIntervalSince($0.modified) > maxAge }
    }

    /// Makes sure the folder exists, removes stale takes from it, and returns the URL for a new take.
    static func prepareNewTakeURL(
        in directory: URL = CameraTakeFiles.defaultDirectory(),
        now: Date = Date(),
        fileManager: FileManager = .default
    ) throws -> URL {
        try fileManager.createDirectory(at: directory, withIntermediateDirectories: true)
        deleteStaleFiles(in: directory, now: now, fileManager: fileManager)
        return directory.appendingPathComponent(newFileName())
    }

    @discardableResult
    static func deleteStaleFiles(in directory: URL, now: Date = Date(), fileManager: FileManager = .default) -> [URL] {
        let keys: [URLResourceKey] = [.contentModificationDateKey, .isRegularFileKey]
        guard let urls = try? fileManager.contentsOfDirectory(
            at: directory,
            includingPropertiesForKeys: keys,
            options: [.skipsHiddenFiles]
        ) else { return [] }
        let entries = urls.compactMap { url -> Entry? in
            guard let values = try? url.resourceValues(forKeys: Set(keys)),
                  values.isRegularFile == true,
                  let modified = values.contentModificationDate else { return nil }
            return Entry(url: url, modified: modified)
        }
        var deleted: [URL] = []
        for entry in staleEntries(entries, now: now) {
            do {
                try fileManager.removeItem(at: entry.url)
                deleted.append(entry.url)
            } catch {
                continue
            }
        }
        return deleted
    }
}

/// The size a camera take is written at: the camera's picture, never larger than 1920 × 1080.
enum CameraTakeSizing {
    struct Dimensions: Equatable {
        let width: Int
        let height: Int
    }

    static let maximumLongEdge = 1920
    static let maximumShortEdge = 1080
    static let fallback = Dimensions(width: 1280, height: 720)

    static func outputSize(width: Int, height: Int) -> Dimensions {
        guard width > 0, height > 0 else { return fallback }
        let longEdge = Double(max(width, height))
        let shortEdge = Double(min(width, height))
        let scale = min(1, Double(maximumLongEdge) / longEdge, Double(maximumShortEdge) / shortEdge)
        return Dimensions(width: evenDimension(Double(width) * scale), height: evenDimension(Double(height) * scale))
    }

    private static func evenDimension(_ value: Double) -> Int {
        let rounded = Int(value.rounded())
        return max(2, rounded - rounded % 2)
    }
}

/// Elapsed time as shown on the camera take's stop panel: 0:07, 12:03, 1:02:03.
enum CameraTakeTime {
    static func format(_ elapsed: TimeInterval) -> String {
        let seconds = elapsed.isFinite ? Int(min(max(0, elapsed), 359_999)) : 0
        let hours = seconds / 3600
        let minutes = (seconds % 3600) / 60
        let remainder = seconds % 60
        if hours > 0 {
            return String(format: "%d:%02d:%02d", hours, minutes, remainder)
        }
        return String(format: "%d:%02d", minutes, remainder)
    }
}

/// Both tracks use the same host clock. A pause drops samples without turning off the live preview.
struct CameraTakePauseClock {
    private(set) var pauseStartedAt: CMTime?
    private(set) var pausedDuration = CMTime.zero

    mutating func setPaused(_ paused: Bool, at time: CMTime) {
        if paused {
            pauseStartedAt = pauseStartedAt ?? time
        } else if let start = pauseStartedAt {
            pausedDuration = RecordingTimelineMath.accumulatedPauseDuration(pausedDuration, pauseStartedAt: start, resumedAt: time)
            pauseStartedAt = nil
        }
    }

    func recordingSample(_ sample: CMSampleBuffer) -> CMSampleBuffer? {
        guard pauseStartedAt == nil else { return nil }
        guard pausedDuration > .zero else { return sample }
        var count = 0
        guard CMSampleBufferGetSampleTimingInfoArray(sample, entryCount: 0, arrayToFill: nil, entriesNeededOut: &count) == noErr,
              count > 0 else { return nil }
        var timing = Array(repeating: CMSampleTimingInfo(), count: count)
        guard CMSampleBufferGetSampleTimingInfoArray(sample, entryCount: timing.count, arrayToFill: &timing, entriesNeededOut: &count) == noErr else {
            return nil
        }
        for index in timing.indices {
            timing[index].presentationTimeStamp = RecordingTimelineMath.adjustedTimestamp(timing[index].presentationTimeStamp, totalPausedDuration: pausedDuration)
            timing[index].decodeTimeStamp = RecordingTimelineMath.adjustedTimestamp(timing[index].decodeTimeStamp, totalPausedDuration: pausedDuration)
        }
        var shifted: CMSampleBuffer?
        guard CMSampleBufferCreateCopyWithNewTiming(allocator: kCFAllocatorDefault, sampleBuffer: sample,
            sampleTimingEntryCount: count, sampleTimingArray: timing, sampleBufferOut: &shifted) == noErr else { return nil }
        return shifted
    }
}

/// What the camera take's setup panel starts with.
struct CameraTakeSetupChoice: Equatable {
    /// A camera's unique ID, or "" for the system default.
    var cameraID: String
    /// A microphone's unique ID, or "" for the system default.
    var microphoneID: String
    var microphoneEnabled: Bool
}

enum CameraTakeSetupDefaults {
    /// Remembers the microphone toggle between camera takes. A device the plan names is not remembered.
    static let rememberedMicrophoneKey = "studioCameraTakeMicrophoneEnabled"

    static func transcript(script: String?, globalEnabled: Bool, saved: String) -> String? {
        if let text = script?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty { return text }
        let fallback = saved.trimmingCharacters(in: .whitespacesAndNewlines)
        return globalEnabled && !fallback.isEmpty ? fallback : nil
    }

    /// A device the plan names and is here wins, then the saved one if it is here, then the system default.
    /// The microphone is on unless the plan or an earlier camera take turned it off.
    static func choice(
        planCameraID: String?,
        planMicrophoneID: String?,
        planRecordsMicrophone: Bool?,
        savedCameraID: String,
        savedMicrophoneID: String,
        rememberedMicrophoneEnabled: Bool?,
        availableCameraIDs: [String],
        availableMicrophoneIDs: [String]
    ) -> CameraTakeSetupChoice {
        CameraTakeSetupChoice(
            cameraID: pick(plan: planCameraID, saved: savedCameraID, available: availableCameraIDs),
            microphoneID: pick(plan: planMicrophoneID, saved: savedMicrophoneID, available: availableMicrophoneIDs),
            microphoneEnabled: planRecordsMicrophone ?? rememberedMicrophoneEnabled ?? true
        )
    }

    private static func pick(plan: String?, saved: String, available: [String]) -> String {
        if let plan, available.contains(plan) { return plan }
        if !saved.isEmpty, available.contains(saved) { return saved }
        return ""
    }
}

/// Records the camera, and optionally a microphone, to an H.264 + AAC .mp4. Used only by the plan's
/// camera-only segments. Call `stop()` for the finished file or `cancel()` to leave nothing behind.
final class CameraTakeRecorder: NSObject, @unchecked Sendable {
    private let writingQueue = DispatchQueue(label: "com.tinyclips.camera-take-writing")
    private let captureQueue = DispatchQueue(label: "com.tinyclips.camera-take-capture")
    private let observerLock = NSLock()
    private var observers: [NSObjectProtocol] = []

    private(set) var session: AVCaptureSession?
    private var videoOutput: AVCaptureVideoDataOutput?
    private var audioOutput: AVCaptureAudioDataOutput?
    private var writer: AVAssetWriter?
    private var videoInput: AVAssetWriterInput?
    private var audioInput: AVAssetWriterInput?
    private var outputURL: URL?
    private var recordsAudio = false
    private var hasStartedWriting = false
    private var hasWrittenVideoFrame = false
    private var pauseClock = CameraTakePauseClock()
    private var sessionStartTime: CMTime?
    private var lastVideoTime: CMTime?
    private var lastAudioTime: CMTime?
    private var didReportFailure = false
    private var failureHandler: (@Sendable (Error) -> Void)?

    /// `cameraID` and `microphoneID` are unique IDs; "" is the system default. A nil `microphoneID` records no sound.
    /// `onFailure` is called on the main queue, at most once, if the take stops working while it is being recorded.
    func start(
        outputURL: URL,
        cameraID: String,
        microphoneID: String?,
        onFailure: @escaping @Sendable (Error) -> Void
    ) async throws {
        guard AVCaptureDevice.authorizationStatus(for: .video) == .authorized else {
            throw CaptureError.webcamPermissionDenied
        }
        guard let camera = Self.camera(for: cameraID) else {
            throw CaptureError.webcamUnavailable
        }
        var microphone: AVCaptureDevice?
        if let microphoneID {
            guard AVCaptureDevice.authorizationStatus(for: .audio) == .authorized,
                  let device = Self.microphone(for: microphoneID) else {
                throw CaptureError.microphoneUnavailable
            }
            microphone = device
        }

        let writer = try AVAssetWriter(url: outputURL, fileType: .mp4)
        let session = AVCaptureSession()
        let video = AVCaptureVideoDataOutput()
        var audio: AVCaptureAudioDataOutput?
        do {
            let cameraInput = try AVCaptureDeviceInput(device: camera)
            guard session.canAddInput(cameraInput) else { throw CaptureError.webcamConnectionFailed }
            session.addInput(cameraInput)

            if let microphone {
                let microphoneInput = try AVCaptureDeviceInput(device: microphone)
                guard session.canAddInput(microphoneInput) else { throw CaptureError.microphoneConnectionFailed }
                session.addInput(microphoneInput)
            }

            // 1080p keeps a 4K camera from producing a huge file. A smaller camera keeps its own best size.
            session.sessionPreset = session.canSetSessionPreset(.hd1920x1080) ? .hd1920x1080 : .high

            video.videoSettings = [
                kCVPixelBufferPixelFormatTypeKey as String: Int(kCVPixelFormatType_32BGRA)
            ]
            video.alwaysDiscardsLateVideoFrames = true
            video.setSampleBufferDelegate(self, queue: writingQueue)
            guard session.canAddOutput(video) else { throw CaptureError.webcamReadFailed }
            session.addOutput(video)

            if microphone != nil {
                let output = AVCaptureAudioDataOutput()
                // One fixed format: with it unset the delivered format can change mid-stream and the writer fails.
                output.audioSettings = [
                    AVFormatIDKey: kAudioFormatLinearPCM,
                    AVSampleRateKey: 48000,
                    AVNumberOfChannelsKey: 1,
                    AVLinearPCMBitDepthKey: 32,
                    AVLinearPCMIsFloatKey: true,
                    AVLinearPCMIsBigEndianKey: false,
                    AVLinearPCMIsNonInterleaved: false,
                ]
                output.setSampleBufferDelegate(self, queue: writingQueue)
                guard session.canAddOutput(output) else { throw CaptureError.microphoneReadFailed }
                session.addOutput(output)
                audio = output
            }
        } catch {
            writer.cancelWriting()
            removeOutputFile(at: outputURL)
            throw error
        }

        self.outputURL = outputURL
        self.writer = writer
        self.session = session
        self.videoOutput = video
        self.audioOutput = audio
        self.recordsAudio = microphone != nil
        self.failureHandler = onFailure
        observe(session: session, camera: camera)

        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            captureQueue.async {
                session.startRunning()
                continuation.resume()
            }
        }
        guard session.isRunning else {
            await cancel()
            throw CaptureError.webcamConnectionFailed
        }
    }

    func setPaused(_ paused: Bool) {
        writingQueue.async {
            self.pauseClock.setPaused(paused, at: CMClockGetTime(CMClockGetHostTimeClock()))
        }
    }

    /// Finishes the file and returns it. Throws `CaptureError.noFrames`, leaving no file, when nothing was recorded.
    func stop() async throws -> URL {
        await stopCapturing()
        return try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<URL, Error>) in
            writingQueue.async {
                self.finishWriting(continuation)
            }
        }
    }

    /// Stops and deletes what was recorded.
    func cancel() async {
        await stopCapturing()
        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            writingQueue.async {
                self.writer?.cancelWriting()
                if let outputURL = self.outputURL {
                    self.removeOutputFile(at: outputURL)
                }
                self.reset()
                continuation.resume()
            }
        }
    }

    private static func camera(for id: String) -> AVCaptureDevice? {
        if let selected = WebcamDeviceCatalog.device(for: id) { return selected }
        guard id.isEmpty else { return nil }
        if let systemDefault = AVCaptureDevice.default(for: .video) { return systemDefault }
        guard let first = WebcamDeviceCatalog.availableOptions().first else { return nil }
        return WebcamDeviceCatalog.device(for: first.id)
    }

    private static func microphone(for id: String) -> AVCaptureDevice? {
        if let selected = MicrophoneDeviceCatalog.device(for: id) { return selected }
        guard id.isEmpty else { return nil }
        return AVCaptureDevice.default(for: .audio)
    }

    private func stopCapturing() async {
        guard let session else { return }
        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            captureQueue.async {
                if session.isRunning { session.stopRunning() }
                continuation.resume()
            }
        }
    }

    private func finishWriting(_ continuation: CheckedContinuation<URL, Error>) {
        guard let outputURL, let writer else {
            reset()
            continuation.resume(throwing: CaptureError.saveFailed)
            return
        }
        guard hasWrittenVideoFrame, let videoInput else {
            let writerError = writer.status == .failed ? writer.error : nil
            writer.cancelWriting()
            removeOutputFile(at: outputURL)
            reset()
            continuation.resume(throwing: writerError ?? CaptureError.noFrames)
            return
        }
        videoInput.markAsFinished()
        audioInput?.markAsFinished()
        writer.finishWriting {
            self.writingQueue.async {
                if writer.status == .completed {
                    self.reset()
                    continuation.resume(returning: outputURL)
                } else {
                    self.removeOutputFile(at: outputURL)
                    self.reset()
                    continuation.resume(throwing: writer.error ?? CaptureError.saveFailed)
                }
            }
        }
    }

    private func observe(session: AVCaptureSession, camera: AVCaptureDevice) {
        let runtimeObserver = NotificationCenter.default.addObserver(
            forName: AVCaptureSession.runtimeErrorNotification,
            object: session,
            queue: nil
        ) { [weak self] notification in
            let error: Error = (notification.userInfo?[AVCaptureSessionErrorKey] as? NSError) ?? CaptureError.webcamReadFailed
            self?.writingQueue.async { self?.fail(error) }
        }
        let disconnectObserver = NotificationCenter.default.addObserver(
            forName: AVCaptureDevice.wasDisconnectedNotification,
            object: camera,
            queue: nil
        ) { [weak self] _ in
            self?.writingQueue.async { self?.fail(CaptureError.webcamUnavailable) }
        }
        observerLock.lock()
        observers = [runtimeObserver, disconnectObserver]
        observerLock.unlock()
    }

    /// Runs on the writing queue. Reports a failure once.
    private func fail(_ error: Error) {
        guard !didReportFailure else { return }
        didReportFailure = true
        let handler = failureHandler
        DispatchQueue.main.async { handler?(error) }
    }

    /// Runs on the writing queue.
    private func reset() {
        observerLock.lock()
        let tokens = observers
        observers = []
        observerLock.unlock()
        tokens.forEach { NotificationCenter.default.removeObserver($0) }
        videoOutput?.setSampleBufferDelegate(nil, queue: nil)
        audioOutput?.setSampleBufferDelegate(nil, queue: nil)
        session = nil
        videoOutput = nil
        audioOutput = nil
        writer = nil
        videoInput = nil
        audioInput = nil
        outputURL = nil
        recordsAudio = false
        hasStartedWriting = false
        hasWrittenVideoFrame = false
        pauseClock = CameraTakePauseClock()
        sessionStartTime = nil
        lastVideoTime = nil
        lastAudioTime = nil
        failureHandler = nil
    }

    private func removeOutputFile(at url: URL) {
        guard FileManager.default.fileExists(atPath: url.path) else { return }
        try? FileManager.default.removeItem(at: url)
    }

    /// Runs on the writing queue. The writer starts with the first picture, sized from what the camera delivers.
    fileprivate func append(video sampleBuffer: CMSampleBuffer) {
        guard let writer, writer.status != .failed else { return }
        let time = sampleBuffer.presentationTimeStamp
        guard time.isValid else { return }
        if let lastVideoTime, CMTimeCompare(time, lastVideoTime) <= 0 { return }

        if !hasStartedWriting {
            guard let imageBuffer = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
            let size = CameraTakeSizing.outputSize(
                width: CVPixelBufferGetWidth(imageBuffer),
                height: CVPixelBufferGetHeight(imageBuffer)
            )
            let video = AVAssetWriterInput(mediaType: .video, outputSettings: [
                AVVideoCodecKey: AVVideoCodecType.h264,
                AVVideoWidthKey: size.width,
                AVVideoHeightKey: size.height,
            ])
            video.expectsMediaDataInRealTime = true
            guard writer.canAdd(video) else {
                fail(CaptureError.saveFailed)
                return
            }
            writer.add(video)
            videoInput = video

            if recordsAudio {
                let audio = AVAssetWriterInput(mediaType: .audio, outputSettings: [
                    AVFormatIDKey: kAudioFormatMPEG4AAC,
                    AVSampleRateKey: 48000,
                    AVNumberOfChannelsKey: 1,
                    AVEncoderBitRateKey: 128000,
                ])
                audio.expectsMediaDataInRealTime = true
                if writer.canAdd(audio) {
                    writer.add(audio)
                    audioInput = audio
                }
            }

            guard writer.startWriting() else {
                fail(writer.error ?? CaptureError.saveFailed)
                return
            }
            writer.startSession(atSourceTime: time)
            sessionStartTime = time
            hasStartedWriting = true
        }

        guard let videoInput, videoInput.isReadyForMoreMediaData else { return }
        if videoInput.append(sampleBuffer) {
            hasWrittenVideoFrame = true
            lastVideoTime = time
        } else if writer.status == .failed {
            fail(writer.error ?? CaptureError.saveFailed)
        }
    }

    /// Runs on the writing queue. Sound from before the first picture is dropped so both tracks start together.
    fileprivate func append(audio sampleBuffer: CMSampleBuffer) {
        guard hasStartedWriting, let writer, writer.status == .writing,
              let audioInput, audioInput.isReadyForMoreMediaData else { return }
        let time = sampleBuffer.presentationTimeStamp
        guard RecordingTimelineMath.shouldWriteAudioTimestamp(time, atOrAfter: sessionStartTime) else { return }
        if let lastAudioTime, CMTimeCompare(time, lastAudioTime) < 0 { return }
        if audioInput.append(sampleBuffer) {
            lastAudioTime = time
        } else if writer.status == .failed {
            fail(writer.error ?? CaptureError.saveFailed)
        }
    }
}

extension CameraTakeRecorder: AVCaptureVideoDataOutputSampleBufferDelegate, AVCaptureAudioDataOutputSampleBufferDelegate {
    func captureOutput(
        _ output: AVCaptureOutput,
        didOutput sampleBuffer: CMSampleBuffer,
        from connection: AVCaptureConnection
    ) {
        guard sampleBuffer.isValid else { return }
        guard let sample = pauseClock.recordingSample(sampleBuffer) else {
            if pauseClock.pauseStartedAt == nil { fail(CaptureError.saveFailed) }
            return
        }
        if output === audioOutput {
            append(audio: sample)
        } else if output === videoOutput {
            append(video: sample)
        }
    }
}
