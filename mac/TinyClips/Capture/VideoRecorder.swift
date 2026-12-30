import ScreenCaptureKit
import AVFoundation
import CoreMedia
import CoreVideo
import AudioToolbox
import VideoToolbox

enum RecordingTimelineMath {
    static func accumulatedPauseDuration(
        _ accumulated: CMTime,
        pauseStartedAt: CMTime?,
        resumedAt: CMTime
    ) -> CMTime {
        guard let pauseStartedAt else { return accumulated }
        return CMTimeAdd(accumulated, CMTimeSubtract(resumedAt, pauseStartedAt))
    }

    static func timelineTime(
        now: CMTime,
        firstSampleTime: CMTime?,
        totalPausedDuration: CMTime,
        pauseStartedAt: CMTime?
    ) -> CMTime {
        guard let firstSampleTime else { return .zero }
        let activePauseDuration = pauseStartedAt.map {
            CMTimeSubtract(now, $0)
        } ?? .zero
        return CMTimeMaximum(
            .zero,
            CMTimeSubtract(
                CMTimeSubtract(now, totalPausedDuration),
                CMTimeAdd(firstSampleTime, activePauseDuration)
            )
        )
    }

    /// Recording time a mark can point at: nil until a screen frame is in the file, since a
    /// dropped first sample still starts the clock but leaves nothing to show.
    static func playableTime(
        now: CMTime,
        firstSampleTime: CMTime?,
        hasWrittenVideoFrame: Bool,
        totalPausedDuration: CMTime,
        pauseStartedAt: CMTime?
    ) -> CMTime? {
        guard hasWrittenVideoFrame, let firstSampleTime else { return nil }
        return timelineTime(
            now: now,
            firstSampleTime: firstSampleTime,
            totalPausedDuration: totalPausedDuration,
            pauseStartedAt: pauseStartedAt
        )
    }

    static func adjustedTimestamp(_ timestamp: CMTime, totalPausedDuration: CMTime) -> CMTime {
        guard timestamp.isValid else { return timestamp }
        return CMTimeSubtract(timestamp, totalPausedDuration)
    }

    static func audioOffsetTime(milliseconds: Int) -> CMTime {
        CMTime(value: CMTimeValue(milliseconds), timescale: 1_000)
    }

    static func shiftedAudioTimestamp(_ timestamp: CMTime, offset: CMTime) -> CMTime {
        guard timestamp.isNumeric, offset.isNumeric else { return timestamp }
        return CMTimeAdd(timestamp, offset)
    }

    static func shouldWriteAudioTimestamp(_ timestamp: CMTime, atOrAfter origin: CMTime?) -> Bool {
        guard timestamp.isNumeric, let origin, origin.isNumeric else { return true }
        return CMTimeCompare(timestamp, origin) >= 0
    }

    static func microphoneTrackIsOverlong(_ duration: TimeInterval, recordingDuration: TimeInterval) -> Bool {
        guard recordingDuration.isFinite, recordingDuration > 0, duration.isFinite else { return false }
        // Allow for the audio offset, packet padding and small clock differences. A shorter
        // track is normal when the microphone starts late or the user mutes it.
        return duration - recordingDuration > max(1, recordingDuration * 0.1)
    }
}

private func isPositiveNumericTime(_ time: CMTime) -> Bool {
    time.isNumeric && CMTimeCompare(time, .zero) > 0
}

private func monotonicSampleBuffer(
    _ sampleBuffer: CMSampleBuffer,
    lastPresentationTime: inout CMTime?,
    fallbackStep: CMTime
) -> (sampleBuffer: CMSampleBuffer, didClamp: Bool)? {
    let sampleCount = max(1, CMSampleBufferGetNumSamples(sampleBuffer))
    var timing = Array(repeating: CMSampleTimingInfo(), count: sampleCount)
    var timingCount = 0
    let status = CMSampleBufferGetSampleTimingInfoArray(
        sampleBuffer,
        entryCount: timing.count,
        arrayToFill: &timing,
        entriesNeededOut: &timingCount
    )
    guard status == noErr, timingCount > 0 else { return nil }

    let defaultStep = isPositiveNumericTime(fallbackStep)
        ? fallbackStep
        : CMTime(value: 1, timescale: 600)
    let bufferDuration = CMSampleBufferGetDuration(sampleBuffer)
    let perSampleDuration = isPositiveNumericTime(bufferDuration)
        ? CMTimeMultiplyByRatio(bufferDuration, multiplier: 1, divisor: Int32(timingCount))
        : defaultStep
    var latestPresentationTime = lastPresentationTime
    var didClamp = false

    for index in 0..<timingCount {
        let presentationTime = timing[index].presentationTimeStamp
        if let latestPresentationTime, !latestPresentationTime.isNumeric {
            return nil
        }
        guard presentationTime.isNumeric || latestPresentationTime != nil else {
            return nil
        }

        let step = isPositiveNumericTime(timing[index].duration)
            ? timing[index].duration
            : perSampleDuration
        if let latestPresentationTime,
           !presentationTime.isNumeric || CMTimeCompare(presentationTime, latestPresentationTime) <= 0 {
            timing[index].presentationTimeStamp = CMTimeAdd(latestPresentationTime, step)
            didClamp = true
        }
        latestPresentationTime = timing[index].presentationTimeStamp
    }

    guard didClamp else {
        lastPresentationTime = latestPresentationTime
        return (sampleBuffer, false)
    }

    var correctedSampleBuffer: CMSampleBuffer?
    let copyStatus = CMSampleBufferCreateCopyWithNewTiming(
        allocator: kCFAllocatorDefault,
        sampleBuffer: sampleBuffer,
        sampleTimingEntryCount: timingCount,
        sampleTimingArray: timing,
        sampleBufferOut: &correctedSampleBuffer
    )
    guard copyStatus == noErr, let correctedSampleBuffer else { return nil }
    lastPresentationTime = latestPresentationTime
    return (correctedSampleBuffer, true)
}

struct RecordingVideoCodec {
    let requested: VideoCodec
    let actual: VideoCodec

    var didFallback: Bool {
        requested != actual
    }

    func fallbackMessage(context: String = L10n.text("RecoveryUIRecordingContext")) -> String? {
        guard didFallback else { return nil }
        return L10n.format("RecoveryUICodecFallback", requested.label, context, actual.label)
    }
}

enum RecordingVideoCodecResolver {
    static func resolve(requested: VideoCodec, width: Int, height: Int) -> RecordingVideoCodec {
        guard requested == .hevc else {
            return RecordingVideoCodec(requested: requested, actual: requested)
        }

        return resolved(
            requested: requested,
            hevcAvailable: canCreateHardwareEncoder(codec: .hevc, width: width, height: height)
        )
    }

    static func resolved(requested: VideoCodec, hevcAvailable: Bool) -> RecordingVideoCodec {
        guard requested == .hevc else {
            return RecordingVideoCodec(requested: requested, actual: requested)
        }

        return RecordingVideoCodec(requested: requested, actual: hevcAvailable ? .hevc : .h264)
    }

    static func exportPreset(for codec: VideoCodec) -> String {
        codec == .hevc ? AVAssetExportPresetHEVCHighestQuality : AVAssetExportPresetHighestQuality
    }

    static func makeVideoInput(codec: VideoCodec, width: Int, height: Int) -> AVAssetWriterInput {
        AVAssetWriterInput(mediaType: .video, outputSettings: videoOutputSettings(
            codec: codec,
            width: width,
            height: height
        ))
    }

    static func makeVideoInput(
        codec: VideoCodec,
        width: Int,
        height: Int,
        writer: AVAssetWriter
    ) -> (input: AVAssetWriterInput, codec: VideoCodec, fallback: RecordingVideoCodec?) {
        let input = makeVideoInput(codec: codec, width: width, height: height)
        guard codec == .hevc, !writer.canAdd(input) else {
            return (input, codec, nil)
        }

        let fallbackInput = makeVideoInput(codec: .h264, width: width, height: height)
        let fallback = RecordingVideoCodec(requested: .hevc, actual: .h264)
        return (fallbackInput, .h264, fallback)
    }

    private static func canCreateHardwareEncoder(codec: VideoCodec, width: Int, height: Int) -> Bool {
        let cacheKey = "\(codec.rawValue)-\(width)x\(height)"
        if let cachedResult = hardwareEncoderSupportCacheQueue.sync(execute: { hardwareEncoderSupportCache[cacheKey] }) {
            return cachedResult
        }

        let codecType: CMVideoCodecType
        switch codec {
        case .h264:
            codecType = kCMVideoCodecType_H264
        case .hevc:
            codecType = kCMVideoCodecType_HEVC
        }

        let encoderSpecification = [
            kVTVideoEncoderSpecification_RequireHardwareAcceleratedVideoEncoder: true
        ] as CFDictionary
        var compressionSession: VTCompressionSession?
        let status = VTCompressionSessionCreate(
            allocator: kCFAllocatorDefault,
            width: Int32(width),
            height: Int32(height),
            codecType: codecType,
            encoderSpecification: encoderSpecification,
            imageBufferAttributes: nil,
            compressedDataAllocator: nil,
            outputCallback: nil,
            refcon: nil,
            compressionSessionOut: &compressionSession
        )
        if let compressionSession {
            VTCompressionSessionInvalidate(compressionSession)
        }
        let isSupported = status == noErr
        if isSupported {
            hardwareEncoderSupportCacheQueue.sync {
                hardwareEncoderSupportCache[cacheKey] = true
            }
        }
        return isSupported
    }

    private static let hardwareEncoderSupportCacheQueue = DispatchQueue(
        label: "com.tinyclips.video-codec-hardware-support-cache"
    )
    private static var hardwareEncoderSupportCache: [String: Bool] = [:]

    private static func videoOutputSettings(codec: VideoCodec, width: Int, height: Int) -> [String: Any] {
        [
            AVVideoCodecKey: avVideoCodec(for: codec),
            AVVideoWidthKey: width,
            AVVideoHeightKey: height,
        ]
    }

    private static func avVideoCodec(for codec: VideoCodec) -> AVVideoCodecType {
        switch codec {
        case .h264: return .h264
        case .hevc: return .hevc
        }
    }
}

struct MicrophoneDeviceOption: Identifiable, Hashable {
    let id: String
    let name: String
}

enum MicrophoneDeviceCatalog {
    private static func audioDevices() -> [AVCaptureDevice] {
        AVCaptureDevice.DiscoverySession(deviceTypes: [.microphone, .external], mediaType: .audio, position: .unspecified).devices
    }

    static func availableOptions() -> [MicrophoneDeviceOption] {
        audioDevices()
            .map { MicrophoneDeviceOption(id: $0.uniqueID, name: $0.localizedName) }
            .sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }

    static func device(for uniqueID: String) -> AVCaptureDevice? {
        guard !uniqueID.isEmpty else { return nil }
        return audioDevices().first(where: { $0.uniqueID == uniqueID })
    }
}

struct WebcamDeviceOption: Identifiable, Hashable {
    let id: String
    let name: String
}

enum WebcamDeviceCatalog {
    private static func videoDevices() -> [AVCaptureDevice] {
        AVCaptureDevice.DiscoverySession(
            deviceTypes: [.builtInWideAngleCamera, .external, .continuityCamera],
            mediaType: .video,
            position: .unspecified
        ).devices
    }

    static func availableOptions() -> [WebcamDeviceOption] {
        videoDevices()
            .map { WebcamDeviceOption(id: $0.uniqueID, name: $0.localizedName) }
            .sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }

    static func device(for uniqueID: String) -> AVCaptureDevice? {
        guard !uniqueID.isEmpty else { return nil }
        return videoDevices().first(where: { $0.uniqueID == uniqueID })
    }
}

/// Thrown when a recording that already holds frames could not be finished. Its file stays
/// where it was being written, without the index a player needs, for the caller to keep.
struct UnfinishedRecordingError: LocalizedError {
    let fileURL: URL
    let underlyingError: Error?

    var errorDescription: String? {
        (underlyingError ?? CaptureError.saveFailed).localizedDescription
    }
}

/// Only the result, not the writer or its inputs, should survive until file recovery.
struct RecordingWriterResult {
    let status: AVAssetWriter.Status?
    let error: Error?

    static func release(_ writer: inout AVAssetWriter?) -> Self {
        let result = Self(status: writer?.status, error: writer?.error)
        if result.status == .writing {
            writer?.cancelWriting()
        }
        writer = nil
        return result
    }

    func savedURL(
        at url: URL?,
        hasWrittenVideoFrame: Bool,
        keepUnfinished: Bool,
        removeFile: (URL) -> Void
    ) throws -> URL {
        guard let url else { throw CaptureError.saveFailed }
        guard hasWrittenVideoFrame else {
            removeFile(url)
            throw error ?? (status == nil ? CaptureError.saveFailed : CaptureError.noFrames)
        }
        if status == .completed { return url }
        if keepUnfinished {
            throw UnfinishedRecordingError(fileURL: url, underlyingError: error)
        }
        removeFile(url)
        throw error ?? CaptureError.saveFailed
    }
}

/// A failed move must not cost either track its only copy. An unknown size may still hold data.
private func keepRecordingFile(at url: URL, movingTo destination: URL?, fileManager: FileManager = .default) -> URL? {
    do {
        let attributes = try fileManager.attributesOfItem(atPath: url.path)
        if let size = attributes[.size] as? NSNumber, size.int64Value == 0 {
            try? fileManager.removeItem(at: url)
            return nil
        }
    } catch CocoaError.fileReadNoSuchFile, CocoaError.fileNoSuchFile {
        return nil
    } catch {
        // The size is unknown, so the file is treated as holding the recording.
    }
    guard let destination else { return url }
    do {
        try fileManager.moveItem(at: url, to: destination)
        return destination
    } catch {
        return url
    }
}

/// A finalized camera track that survived a screen or Studio project save failure.
struct RecoveredWebcam: Equatable {
    let url: URL
    let isInSaveFolder: Bool

    /// A nil destination means Video already wrote the companion to the save folder.
    static func keep(fileAt url: URL, movingTo destination: URL?) -> RecoveredWebcam? {
        guard let kept = keepRecordingFile(at: url, movingTo: destination) else { return nil }
        return RecoveredWebcam(url: kept, isInSaveFolder: destination == nil || kept == destination)
    }

    func note(includingPath: Bool) -> String {
        guard includingPath else {
            return isInSaveFolder
                ? "The webcam recording was saved in the video save folder."
                : "The webcam recording was kept in temporary storage."
        }
        return isInSaveFolder
            ? L10n.format("RecoveryUIWebcamSaved", url.path)
            : L10n.format("RecoveryUIWebcamTemporary", url.path)
    }
}

/// The file of a recording that could not be finished, kept so that it is not lost.
struct KeptUnfinishedRecording: Equatable {
    let url: URL
    /// False when the file is still where cleanup removes it after a day.
    let isInSaveFolder: Bool

    /// Moves the unfinished file to `destination`, a new file in the save folder. A file that
    /// cannot be moved stays where it is; `isTemporary` says whether cleanup removes it there.
    static func keep(
        fileAt url: URL,
        movingTo destination: URL,
        isTemporary: Bool,
        fileManager: FileManager = .default
    ) -> KeptUnfinishedRecording? {
        guard let kept = keepRecordingFile(at: url, movingTo: destination, fileManager: fileManager) else { return nil }
        return KeptUnfinishedRecording(url: kept, isInSaveFolder: !isTemporary || kept == destination)
    }

    /// Says where the file is. It has no index, so it is not described as a saved video. An
    /// agent is told only the kind of place, never the path.
    func note(includingPath: Bool) -> String {
        if includingPath {
            return isInSaveFolder
                ? L10n.format("RecoveryUIUnfinishedSaved", url.path)
                : L10n.format("RecoveryUIUnfinishedTemporary", url.path)
        }
        let place = isInSaveFolder ? "in the video save folder" : "in temporary storage for a day"
        return "The unfinished file was kept \(place). It is incomplete, so it may need a video repair tool to open."
    }

    /// `text`, ended as a sentence, followed by where the file is.
    func appendingNote(to text: String, includingPath: Bool) -> String {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let last = trimmed.last else { return note(includingPath: includingPath) }
        let punctuation = includingPath ? ".!?。！？…" : ".!?"
        let sentence = punctuation.contains(last) ? trimmed : trimmed + "."
        return "\(sentence) \(note(includingPath: includingPath))"
    }

    /// What the person is told when a recording could not be saved. `stoppedByFailure` is true
    /// when the recording ended by itself because its file stopped accepting frames.
    static func saveFailureMessage(
        details: String,
        stoppedByFailure: Bool,
        kept: KeptUnfinishedRecording?,
        webcam: RecoveredWebcam? = nil
    ) -> String {
        guard stoppedByFailure || kept != nil || webcam != nil else {
            return L10n.format("RecoveryUIVideoSaveFailed", details)
        }
        let notes = [kept?.note(includingPath: true), webcam?.note(includingPath: true)].compactMap { $0 }
        let outcome = notes.isEmpty ? L10n.text("RecoveryUINothingSaved") : notes.joined(separator: " ")
        if stoppedByFailure {
            return L10n.format("RecoveryUIRecordingStopped", outcome, details)
        }
        return webcam == nil
            ? L10n.format("RecoveryUIVideoSaveOutcome", outcome, details)
            : L10n.format("RecoveryUIScreenSaveOutcome", outcome, details)
    }
}

/// Validate against the requested PCM, not the first buffer: a microphone can start
/// in Int16 and switch to Float32 after the writer has already configured its converter.
enum RecordingMicrophoneFormat {
    static let sampleRate: Double = 48_000
    static let channels: UInt32 = 1

    static var captureSettings: [String: Any] {
        [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVSampleRateKey: sampleRate,
            AVNumberOfChannelsKey: channels,
            AVLinearPCMBitDepthKey: 32,
            AVLinearPCMIsFloatKey: true,
            AVLinearPCMIsBigEndianKey: false,
            AVLinearPCMIsNonInterleaved: false,
        ]
    }

    static func matches(_ description: CMFormatDescription?) -> Bool {
        guard let description,
              let format = CMAudioFormatDescriptionGetStreamBasicDescription(description)?.pointee else { return false }
        return format.mFormatID == kAudioFormatLinearPCM
            && format.mSampleRate == sampleRate
            && format.mChannelsPerFrame == channels
            && format.mBitsPerChannel == 32
            && format.mFormatFlags & kAudioFormatFlagIsFloat != 0
            && format.mFormatFlags & (kAudioFormatFlagIsBigEndian | kAudioFormatFlagIsNonInterleaved) == 0
            && format.mBytesPerFrame == UInt32(MemoryLayout<Float>.stride)
            && format.mFramesPerPacket == 1
            && format.mBytesPerPacket == format.mBytesPerFrame
    }
}

/// One odd format or timestamp is dropped quietly; an unbroken run of bad samples
/// that lasts `tolerance` is reported once.
struct MicrophoneSampleWatch {
    static let tolerance: TimeInterval = 2
    /// Samples further apart than this are not one run. No samples are looked at while the
    /// recording is paused or the microphone is muted, so a run must not continue across that.
    static let longestGapInRun: TimeInterval = 1

    private var run: (start: TimeInterval, latest: TimeInterval)?
    private var didReport = false

    /// Stop may invalidate the session before the queued live alert reaches the main thread.
    func needsStopWarning(wroteAudio: Bool, showedAlert: Bool) -> Bool {
        !showedAlert && (didReport || (!wroteAudio && run != nil))
    }

    /// Returns true the one time the failure should be reported.
    mutating func shouldReport(sampleIsUsable: Bool, now: TimeInterval) -> Bool {
        guard !sampleIsUsable else {
            run = nil
            return false
        }
        guard let current = run, now - current.latest <= Self.longestGapInRun else {
            run = (start: now, latest: now)
            return false
        }
        run = (start: current.start, latest: now)
        guard !didReport, now - current.start >= Self.tolerance else { return false }
        didReport = true
        return true
    }
}

final class WebcamRecorder: NSObject, @unchecked Sendable {
    private let recorderID = UUID().uuidString
    private let writingQueue = DispatchQueue(label: "com.tinyclips.webcam-writing")
    private let captureQueue = DispatchQueue(label: "com.tinyclips.webcam-capture")
    private var session: AVCaptureSession?
    private var writer: AVAssetWriter?
    private var videoInput: AVAssetWriterInput?
    private var outputURL: URL?
    private var hasStartedWriting = false
    private var hasWrittenVideoFrame = false
    private var didReportWriterFailure = false
    private var isPaused = false
    private var pauseStartedAt: CMTime?
    private var totalPausedDuration = CMTime.zero
    private var lastPresentationTime: CMTime?
    private var fallbackFrameDuration = CMTime(value: 1, timescale: 60)
    /// Presentation timestamp (host-clock based) of the first webcam frame written.
    /// Compared against the screen recorder's first sample time to align the webcam
    /// overlay with the audio timeline. Intentionally preserved across `reset()`.
    private(set) var firstSampleTime: CMTime?

    var onWebcamDeviceName: ((String) -> Void)?
    var onWebcamError: ((String) -> Void)?
    var onVideoCodecFallback: ((String) -> Void)?
    var previewSession: AVCaptureSession? { session }

    func start(
        outputURL: URL,
        selectedWebcamID: String,
        videoCodec: VideoCodec,
        requestPermission: Bool = true
    ) async throws {
        if requestPermission {
            guard await PermissionManager.shared.requestCameraPermission() else {
                throw CaptureError.webcamPermissionDenied
            }
        } else {
            try await AutomationRecordingDevices(microphone: false, camera: true).requireCurrentAuthorization()
        }

        let device: AVCaptureDevice
        if let selected = WebcamDeviceCatalog.device(for: selectedWebcamID) {
            device = selected
        } else if selectedWebcamID.isEmpty {
            if let `default` = AVCaptureDevice.default(for: .video) {
                device = `default`
            } else if let first = WebcamDeviceCatalog.availableOptions().first,
                      let resolved = WebcamDeviceCatalog.device(for: first.id) {
                device = resolved
            } else {
                throw CaptureError.webcamUnavailable
            }
        } else {
            throw CaptureError.webcamUnavailable
        }

        onWebcamDeviceName?(device.localizedName)
        self.outputURL = outputURL

        let writer: AVAssetWriter
        do {
            writer = try AVAssetWriter(url: outputURL, fileType: .mp4)
        } catch {
            removeOutputFile(at: outputURL)
            reset()
            throw error
        }

        do {
            let dimensions = CMVideoFormatDescriptionGetDimensions(device.activeFormat.formatDescription)
            let width = max(1, Int(dimensions.width))
            let height = max(1, Int(dimensions.height))
            let activeFrameDuration = device.activeVideoMinFrameDuration
            if isPositiveNumericTime(activeFrameDuration) {
                fallbackFrameDuration = activeFrameDuration
            }
            let resolvedVideoCodec = RecordingVideoCodecResolver.resolve(
                requested: videoCodec,
                width: width,
                height: height
            )
            if let fallbackMessage = resolvedVideoCodec.fallbackMessage(context: L10n.text("RecoveryUIWebcamContext")) {
                onVideoCodecFallback?(fallbackMessage)
            }
            let videoInputResult = RecordingVideoCodecResolver.makeVideoInput(
                codec: resolvedVideoCodec.actual,
                width: width,
                height: height,
                writer: writer
            )
            let input = videoInputResult.input
            if let fallbackMessage = videoInputResult.fallback?.fallbackMessage(context: L10n.text("RecoveryUIWebcamContext")) {
                onVideoCodecFallback?(fallbackMessage)
            }
            input.expectsMediaDataInRealTime = true
            guard writer.canAdd(input) else {
                throw CaptureError.saveFailed
            }
            writer.add(input)

            let session = AVCaptureSession()
            session.sessionPreset = .high
            let cameraInput = try AVCaptureDeviceInput(device: device)
            guard session.canAddInput(cameraInput) else {
                throw CaptureError.webcamConnectionFailed
            }
            session.addInput(cameraInput)

            let output = AVCaptureVideoDataOutput()
            output.videoSettings = [
                kCVPixelBufferPixelFormatTypeKey as String: Int(kCVPixelFormatType_32BGRA)
            ]
            output.alwaysDiscardsLateVideoFrames = true
            output.setSampleBufferDelegate(self, queue: writingQueue)
            guard session.canAddOutput(output) else {
                throw CaptureError.webcamReadFailed
            }
            session.addOutput(output)

            self.writer = writer
            self.videoInput = input
            self.session = session
            hasStartedWriting = false
            hasWrittenVideoFrame = false
            didReportWriterFailure = false
            lastPresentationTime = nil

            captureQueue.sync {
                session.startRunning()
            }
        } catch {
            writer.cancelWriting()
            removeOutputFile(at: outputURL)
            reset()
            throw error
        }
        debugLifecycle("session started")
    }

    func stop() async throws -> URL {
        captureQueue.sync {
            if let session, session.isRunning {
                session.stopRunning()
            }
        }

        return try await withCheckedThrowingContinuation { continuation in
            writingQueue.async {
                guard self.hasWrittenVideoFrame, self.writer?.status == .writing,
                      let writer = self.writer else {
                    self.completeWriting(continuation)
                    return
                }

                self.videoInput?.markAsFinished()
                writer.finishWriting {
                    self.writingQueue.async {
                        self.completeWriting(continuation)
                    }
                }
            }
        }
    }

    private func completeWriting(_ continuation: CheckedContinuation<URL, Error>) {
        let result = RecordingWriterResult.release(&writer)
        let url = outputURL
        let hasFrames = hasWrittenVideoFrame
        reset()
        continuation.resume(with: Result {
            try result.savedURL(
                at: url, hasWrittenVideoFrame: hasFrames, keepUnfinished: false, removeFile: removeOutputFile
            )
        })
    }

    func pause() {
        writingQueue.async {
            guard !self.isPaused else { return }
            self.isPaused = true
            self.pauseStartedAt = CMClockGetTime(CMClockGetHostTimeClock())
        }
        captureQueue.async {
            if let session = self.session, session.isRunning {
                session.stopRunning()
            }
        }
    }

    func resume() {
        writingQueue.async {
            guard self.isPaused else { return }
            if let pauseStartedAt = self.pauseStartedAt {
                let now = CMClockGetTime(CMClockGetHostTimeClock())
                self.totalPausedDuration = RecordingTimelineMath.accumulatedPauseDuration(
                    self.totalPausedDuration,
                    pauseStartedAt: pauseStartedAt,
                    resumedAt: now
                )
            }
            self.pauseStartedAt = nil
            self.isPaused = false
        }
        captureQueue.async {
            self.session?.startRunning()
        }
    }

    func cancel() async {
        captureQueue.sync {
            if let session, session.isRunning {
                session.stopRunning()
            }
        }
        writingQueue.sync {
            writer?.cancelWriting()
            if let outputURL {
                removeOutputFile(at: outputURL)
            }
            reset()
        }
    }

    private func reset() {
        session = nil
        writer = nil
        videoInput = nil
        outputURL = nil
        hasStartedWriting = false
        hasWrittenVideoFrame = false
        didReportWriterFailure = false
        isPaused = false
        pauseStartedAt = nil
        totalPausedDuration = .zero
        lastPresentationTime = nil
    }

    /// Runs on the writing queue. A failed writer rejects every later frame, so the failure is
    /// reported once, when it is first seen, instead of only when the recording stops.
    private func reportWriterFailure(_ writer: AVAssetWriter) {
        guard !didReportWriterFailure else { return }
        didReportWriterFailure = true
        let message = writer.error?.localizedDescription ?? CaptureError.saveFailed.localizedDescription
        debugLifecycle("writer failed: \(message)")
        onWebcamError?(message)
    }

    private func removeOutputFile(at url: URL) {
        guard FileManager.default.fileExists(atPath: url.path) else { return }
        do {
            try FileManager.default.removeItem(at: url)
        } catch {
            debugLifecycle("failed to remove incomplete output: \(error.localizedDescription)")
        }
    }

    private func debugLifecycle(_ message: String) {
#if DEBUG
        print("[WebcamRecorder \(recorderID)] \(message)")
#endif
    }
}

extension WebcamRecorder: AVCaptureVideoDataOutputSampleBufferDelegate {
    func captureOutput(
        _ output: AVCaptureOutput,
        didOutput sampleBuffer: CMSampleBuffer,
        from connection: AVCaptureConnection
    ) {
        guard sampleBuffer.isValid else { return }
        guard let writer, let videoInput else { return }
        guard writer.status != .failed else {
            reportWriterFailure(writer)
            return
        }
        guard !isPaused else { return }

        let pauseAdjustedSampleBuffer = adjustedSampleBuffer(sampleBuffer) ?? sampleBuffer
        var proposedLastPresentationTime = lastPresentationTime
        guard let (adjustedSampleBuffer, didClamp) = monotonicSampleBuffer(
            pauseAdjustedSampleBuffer,
            lastPresentationTime: &proposedLastPresentationTime,
            fallbackStep: fallbackFrameDuration
        ) else {
            debugLifecycle("dropped webcam sample with unusable timing")
            return
        }
        if didClamp {
            debugLifecycle("clamped non-monotonic webcam presentation timestamp")
        }

        if !hasStartedWriting {
            guard writer.startWriting() else {
                reportWriterFailure(writer)
                return
            }
            writer.startSession(atSourceTime: adjustedSampleBuffer.presentationTimeStamp)
            firstSampleTime = adjustedSampleBuffer.presentationTimeStamp
            hasStartedWriting = true
        }

        guard videoInput.isReadyForMoreMediaData else { return }
        if videoInput.append(adjustedSampleBuffer) {
            hasWrittenVideoFrame = true
            lastPresentationTime = proposedLastPresentationTime
        } else if writer.status == .failed {
            reportWriterFailure(writer)
        }
    }

    private func adjustedSampleBuffer(_ sampleBuffer: CMSampleBuffer) -> CMSampleBuffer? {
        guard totalPausedDuration > .zero else { return sampleBuffer }
        var timing = CMSampleTimingInfo()
        guard CMSampleBufferGetSampleTimingInfo(sampleBuffer, at: 0, timingInfoOut: &timing) == noErr else {
            return sampleBuffer
        }
        if timing.presentationTimeStamp.isValid {
            timing.presentationTimeStamp = RecordingTimelineMath.adjustedTimestamp(
                timing.presentationTimeStamp,
                totalPausedDuration: totalPausedDuration
            )
        }
        if timing.decodeTimeStamp.isValid {
            timing.decodeTimeStamp = RecordingTimelineMath.adjustedTimestamp(
                timing.decodeTimeStamp,
                totalPausedDuration: totalPausedDuration
            )
        }
        var adjusted: CMSampleBuffer?
        let status = CMSampleBufferCreateCopyWithNewTiming(
            allocator: kCFAllocatorDefault,
            sampleBuffer: sampleBuffer,
            sampleTimingEntryCount: 1,
            sampleTimingArray: &timing,
            sampleBufferOut: &adjusted
        )
        return status == noErr ? adjusted : sampleBuffer
    }
}

class VideoRecorder: NSObject, @unchecked Sendable {
    private let recorderID = UUID().uuidString
    private let microphoneSignalThreshold = 0.01
    private let microphoneSignalTimeoutSeconds: TimeInterval = 2
    private let microphoneLimiterKnee: Float = 0.98
    private var stream: SCStream?
    private var writer: AVAssetWriter?
    private var videoInput: AVAssetWriterInput?
    private var systemAudioInput: AVAssetWriterInput?
    private var micAudioInput: AVAssetWriterInput?
    private var microphoneSession: AVCaptureSession?
    private var microphoneOutputDelegate: MicrophoneOutputDelegate?
    private var microphoneObservers: [NSObjectProtocol] = []
    private var lastMicSignalAt = CACurrentMediaTime()
    private var hasStartedWriting = false
    private var hasWrittenVideoFrame = false
    private var isPaused = false
    private var pauseStartedAt: CMTime?
    private var totalPausedDuration = CMTime.zero
    private var lastVideoPresentationTime: CMTime?
    private var keepsFinalScreenFrame = false
    private var finalScreenFrame: CMSampleBuffer?
    private var lastSystemAudioPresentationTime: CMTime?
    private var lastMicrophonePresentationTime: CMTime?
    private var videoFallbackFrameDuration = CMTime(value: 1, timescale: 60)
    private var recordSystemAudio = false
    private var recordMicrophone = false
    private var microphoneLimiterEnabled = true
    private var windNoiseRemovalEnabled = false
    private var audioOffsetTime = CMTime.zero
    private var systemAudioMuted = false
    private var microphoneMuted = false
    private var selectedMicrophoneID = ""
    private var reportsMicrophoneErrorsToAutomation = false
    private var resolvedVideoCodec: VideoCodec = .h264
    private var outputURL: URL?
    private var recordingStartedAtUptime: TimeInterval?
    private var didReportStreamFailure = false
    private var didReportWriterFailure = false
    private var microphoneFormatWatch = MicrophoneSampleWatch()
    private var microphoneTimingWatch = MicrophoneSampleWatch()
    private(set) var resolvedRegion: CaptureRegion?
    /// Presentation timestamp (host-clock based) of the first screen frame written.
    /// Used to align the separately-recorded webcam track to the audio timeline.
    private(set) var firstScreenSampleTime: CMTime?
    /// What the sound inputs given to the writer hold, in the order they were added, which is the
    /// order of the sound tracks in the file. A Studio project keeps it.
    private(set) var audioTrackKinds: [StudioAudioTrackKind] = []
    private var writerSessionStartTime: CMTime?
    private let writingQueue = DispatchQueue(label: "com.tinyclips.video-writing")
    private let microphoneQueue = DispatchQueue(label: "com.tinyclips.microphone-capture")
    var onMicrophoneLevel: ((Double) -> Void)?
    var onMicrophoneWarning: ((String?) -> Void)?
    var onMicrophoneDeviceName: ((String) -> Void)?
    var onMicrophoneError: ((String) -> Void)?
    var onStreamFailure: ((Error) -> Void)?
    /// Called on the writing queue, at most once, when the recording's file stops accepting
    /// samples. Nothing recorded after that can be saved, so the recording should end.
    var onWriterFailure: ((Error) -> Void)?
    var onVideoCodecFallback: ((String) -> Void)?

    var videoCodecForCompanionWriters: VideoCodec {
        resolvedVideoCodec
    }

    var isMicrophoneCaptureActive: Bool {
        microphoneSession != nil && recordMicrophone
    }

    var isMicrophoneCaptureRunning: Bool {
        microphoneSession?.isRunning == true && recordMicrophone
    }

    var isSystemAudioCaptureActive: Bool {
        systemAudioInput != nil && recordSystemAudio
    }

    var currentRecordingDuration: TimeInterval {
        guard let recordingStartedAtUptime else { return 0 }
        return max(0, ProcessInfo.processInfo.systemUptime - recordingStartedAtUptime)
    }

    func currentTimelineTime() -> CMTime {
        writingQueue.sync {
            let now = CMClockGetTime(CMClockGetHostTimeClock())
            return RecordingTimelineMath.timelineTime(
                now: now,
                firstSampleTime: firstScreenSampleTime,
                totalPausedDuration: totalPausedDuration,
                pauseStartedAt: pauseStartedAt
            )
        }
    }

    /// Like `currentTimelineTime()`, but nil until the first screen frame has been written, so
    /// callers can ignore events that happened before the recording has any content.
    func currentTimelineTimeIfStarted() -> CMTime? {
        writingQueue.sync { () -> CMTime? in
            guard let firstSampleTime = self.firstScreenSampleTime else { return nil }
            let now = CMClockGetTime(CMClockGetHostTimeClock())
            return RecordingTimelineMath.timelineTime(
                now: now,
                firstSampleTime: firstSampleTime,
                totalPausedDuration: self.totalPausedDuration,
                pauseStartedAt: self.pauseStartedAt
            )
        }
    }

    /// The playable recording time for a marked moment, or nil before a frame was written.
    func currentPlayableTime() -> CMTime? {
        writingQueue.sync { () -> CMTime? in
            RecordingTimelineMath.playableTime(
                now: CMClockGetTime(CMClockGetHostTimeClock()),
                firstSampleTime: self.firstScreenSampleTime,
                hasWrittenVideoFrame: self.hasWrittenVideoFrame,
                totalPausedDuration: self.totalPausedDuration,
                pauseStartedAt: self.pauseStartedAt
            )
        }
    }

    func start(
        target: CaptureTarget,
        alwaysExcludedWindows: [SCWindow],
        outputURL: URL,
        recordSystemAudio: Bool,
        recordMicrophone: Bool,
        selectedMicrophoneID: String,
        requestMicrophonePermission: Bool = true,
        showsCursor: Bool = true,
        keepsFinalScreenFrame: Bool = false
    ) async throws {
        debugLifecycle("start requested")
        let preparedTarget = try await target.prepare(alwaysExcluding: alwaysExcludedWindows)
        let filter = preparedTarget.filter
        let config = preparedTarget.config
        resolvedRegion = preparedTarget.region

        let settings = CaptureSettings.shared
        config.minimumFrameInterval = CMTime(value: 1, timescale: CMTimeScale(settings.videoFrameRate))
        videoFallbackFrameDuration = config.minimumFrameInterval
        // A Studio recording leaves the pointer out and Studio draws it from the recorded events.
        config.showsCursor = showsCursor
        config.queueDepth = 8
        config.pixelFormat = kCVPixelFormatType_32BGRA

        self.recordSystemAudio = recordSystemAudio
        self.recordMicrophone = recordMicrophone
        // Only preauthorized Agent Control takes skip the permission prompt. Their error
        // callbacks and post-stop warnings are also returned to the agent verbatim.
        self.reportsMicrophoneErrorsToAutomation = !requestMicrophonePermission
        self.microphoneLimiterEnabled = settings.microphoneLimiterEnabled
        self.windNoiseRemovalEnabled = settings.windNoiseRemovalEnabled
        self.audioOffsetTime = RecordingTimelineMath.audioOffsetTime(
            milliseconds: settings.audioOffsetMs
        )
        self.selectedMicrophoneID = selectedMicrophoneID
        let recordingVideoCodec = RecordingVideoCodecResolver.resolve(
            requested: settings.videoCodec,
            width: preparedTarget.pixelWidth,
            height: preparedTarget.pixelHeight
        )
        self.resolvedVideoCodec = recordingVideoCodec.actual
        if let fallbackMessage = recordingVideoCodec.fallbackMessage() {
            onVideoCodecFallback?(fallbackMessage)
        }

        if recordSystemAudio {
            config.capturesAudio = true
            config.sampleRate = 48000
            config.channelCount = 2
        }

        self.outputURL = outputURL

        let writer = try AVAssetWriter(url: outputURL, fileType: .mp4)
        let videoInputResult = RecordingVideoCodecResolver.makeVideoInput(
            codec: recordingVideoCodec.actual,
            width: preparedTarget.pixelWidth,
            height: preparedTarget.pixelHeight,
            writer: writer
        )
        self.resolvedVideoCodec = videoInputResult.codec
        if let fallbackMessage = videoInputResult.fallback?.fallbackMessage() {
            onVideoCodecFallback?(fallbackMessage)
        }
        let videoInput = videoInputResult.input
        videoInput.expectsMediaDataInRealTime = true
        guard writer.canAdd(videoInput) else {
            throw CaptureError.saveFailed
        }
        writer.add(videoInput)

        var audioTrackKinds: [StudioAudioTrackKind] = []
        if recordSystemAudio {
            let audioInput = AVAssetWriterInput(mediaType: .audio, outputSettings: [
                AVFormatIDKey: kAudioFormatMPEG4AAC,
                AVSampleRateKey: 48000,
                AVNumberOfChannelsKey: 2,
                AVEncoderBitRateKey: 128000,
            ])
            audioInput.expectsMediaDataInRealTime = true
            writer.add(audioInput)
            self.systemAudioInput = audioInput
            audioTrackKinds.append(.system)
        }

        if recordMicrophone {
            let micInput = AVAssetWriterInput(mediaType: .audio, outputSettings: [
                AVFormatIDKey: kAudioFormatMPEG4AAC,
                AVSampleRateKey: RecordingMicrophoneFormat.sampleRate,
                AVNumberOfChannelsKey: RecordingMicrophoneFormat.channels,
                AVEncoderBitRateKey: 128000,
            ])
            micInput.expectsMediaDataInRealTime = true
            writer.add(micInput)
            self.micAudioInput = micInput
            audioTrackKinds.append(.microphone)
        }
        self.audioTrackKinds = audioTrackKinds

        self.writer = writer
        self.videoInput = videoInput
        self.hasStartedWriting = false
        self.hasWrittenVideoFrame = false
        self.didReportStreamFailure = false
        self.didReportWriterFailure = false
        self.microphoneFormatWatch = MicrophoneSampleWatch()
        self.microphoneTimingWatch = MicrophoneSampleWatch()
        self.lastVideoPresentationTime = nil
        self.keepsFinalScreenFrame = keepsFinalScreenFrame
        self.finalScreenFrame = nil
        self.lastSystemAudioPresentationTime = nil
        self.lastMicrophonePresentationTime = nil
        self.writerSessionStartTime = nil

        do {
            let stream = SCStream(filter: filter, configuration: config, delegate: self)
            try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: writingQueue)
            if recordSystemAudio {
                try stream.addStreamOutput(self, type: .audio, sampleHandlerQueue: writingQueue)
            }
            self.stream = stream
            try await stream.startCapture()
            recordingStartedAtUptime = ProcessInfo.processInfo.systemUptime
            debugLifecycle("stream started")

            if recordMicrophone {
                let micGranted: Bool
                if requestMicrophonePermission {
                    micGranted = await AVCaptureDevice.requestAccess(for: .audio)
                } else {
                    try await AutomationRecordingDevices(microphone: true, camera: false).requireCurrentAuthorization()
                    micGranted = true
                }
                if micGranted {
                    try startMicCapture(selectedMicrophoneID: self.selectedMicrophoneID)
                } else {
                    self.recordMicrophone = false
                    self.micAudioInput = nil
                    onMicrophoneError?(L10n.text("NoticeMicrophonePermissionDenied"))
                }
            }
        } catch {
            debugLifecycle("start failed: \(error.localizedDescription)")
            await resetAfterFailedStart(removeOutputFile: true)
            throw error
        }
    }

    private func startMicCapture(selectedMicrophoneID: String) throws {
        let device: AVCaptureDevice
        if let selected = MicrophoneDeviceCatalog.device(for: selectedMicrophoneID) {
            device = selected
        } else if selectedMicrophoneID.isEmpty, let `default` = AVCaptureDevice.default(for: .audio) {
            device = `default`
        } else {
            throw CaptureError.microphoneUnavailable
        }

        onMicrophoneDeviceName?(device.localizedName)
        lastMicSignalAt = CACurrentMediaTime()

        let session = AVCaptureSession()
        let input = try AVCaptureDeviceInput(device: device)
        if windNoiseRemovalEnabled, input.isWindNoiseRemovalSupported {
            input.isWindNoiseRemovalEnabled = true
        }
        guard session.canAddInput(input) else {
            throw CaptureError.microphoneConnectionFailed
        }
        session.addInput(input)

        let output = AVCaptureAudioDataOutput()
        output.audioSettings = RecordingMicrophoneFormat.captureSettings
        let delegate = MicrophoneOutputDelegate { [weak self] sampleBuffer in
            self?.handleMicrophoneSampleBuffer(sampleBuffer)
        }
        output.setSampleBufferDelegate(delegate, queue: microphoneQueue)
        guard session.canAddOutput(output) else {
            throw CaptureError.microphoneReadFailed
        }
        session.addOutput(output)

        microphoneOutputDelegate = delegate
        microphoneSession = session
        observeMicrophoneSession(session)
        microphoneQueue.async {
            session.startRunning()
        }
    }

    private func handleMicrophoneSampleBuffer(_ sampleBuffer: CMSampleBuffer) {
        guard sampleBuffer.isValid else { return }

        let matchesFormat = RecordingMicrophoneFormat.matches(sampleBuffer.formatDescription)
        let level = matchesFormat ? rmsLevel(from: sampleBuffer) : 0
        onMicrophoneLevel?(level)

        let now = CACurrentMediaTime()
        if level > microphoneSignalThreshold {
            lastMicSignalAt = now
            onMicrophoneWarning?(nil)
        } else if matchesFormat, now - lastMicSignalAt > microphoneSignalTimeoutSeconds {
            onMicrophoneWarning?(L10n.text("RecoveryUINoMicrophoneInput"))
        }

        writingQueue.async { [weak self] in
            guard let self, !self.isPaused, !self.microphoneMuted, self.hasStartedWriting, let micAudioInput = self.micAudioInput, micAudioInput.isReadyForMoreMediaData else { return }
            if self.microphoneFormatWatch.shouldReport(sampleIsUsable: matchesFormat, now: now) {
                self.onMicrophoneError?(self.reportsMicrophoneErrorsToAutomation
                    ? "The microphone is sending an unexpected audio format. Recording continues without microphone audio until the expected format returns."
                    : L10n.text("RecoveryUIMicrophoneFormat"))
            }
            guard matchesFormat else { return }

            // A sample without a numeric timestamp has no place on the timeline. Re-stamping
            // it after the last sample, as the clamp below does for a late one, would write
            // its audio over what is already there, so it is dropped instead.
            let hasUsableTiming = CMSampleBufferGetPresentationTimeStamp(sampleBuffer).isNumeric
            if self.microphoneTimingWatch.shouldReport(sampleIsUsable: hasUsableTiming, now: CACurrentMediaTime()) {
                self.onMicrophoneError?(self.reportsMicrophoneErrorsToAutomation
                    ? "The microphone's audio has no usable timing, so it is not being recorded. The recording continues without it until the timing returns."
                    : L10n.text("RecoveryUIMicrophoneTiming"))
            }
            guard hasUsableTiming else {
                self.debugLifecycle("dropped microphone sample without a usable timestamp")
                return
            }
            let offsetSampleBuffer = self.offsetAudioSampleBuffer(sampleBuffer)
            let pauseAdjustedSampleBuffer = self.adjustedSampleBuffer(offsetSampleBuffer)
            guard self.shouldWriteAudioSampleBuffer(pauseAdjustedSampleBuffer) else {
                self.debugLifecycle("dropped microphone sample before writer session origin")
                return
            }
            let limitedSampleBuffer = self.limitedMicrophoneSampleBuffer(from: pauseAdjustedSampleBuffer)
            var proposedLastPresentationTime = self.lastMicrophonePresentationTime
            guard let (adjustedSampleBuffer, didClamp) = monotonicSampleBuffer(
                limitedSampleBuffer,
                lastPresentationTime: &proposedLastPresentationTime,
                fallbackStep: CMTime(value: 1024, timescale: 48_000)
            ) else {
                self.debugLifecycle("dropped microphone sample with unusable timing")
                return
            }
            if didClamp {
                self.debugLifecycle("clamped non-monotonic microphone presentation timestamp")
            }
            if micAudioInput.append(adjustedSampleBuffer) {
                self.lastMicrophonePresentationTime = proposedLastPresentationTime
            } else if let writer = self.writer, writer.status == .failed {
                self.reportWriterFailure(writer)
            }
        }
    }

    func limitedMicrophoneSampleBuffer(from sampleBuffer: CMSampleBuffer) -> CMSampleBuffer {
        guard microphoneLimiterEnabled,
              let formatDescription = CMSampleBufferGetFormatDescription(sampleBuffer),
              let streamDescriptionPointer = CMAudioFormatDescriptionGetStreamBasicDescription(formatDescription) else {
            return sampleBuffer
        }

        let streamDescription = streamDescriptionPointer.pointee
        guard streamDescription.mFormatID == kAudioFormatLinearPCM,
              streamDescription.mBitsPerChannel == 32,
              (streamDescription.mFormatFlags & kAudioFormatFlagIsFloat) != 0,
              (streamDescription.mFormatFlags & kAudioFormatFlagIsBigEndian) == 0 else {
            return sampleBuffer
        }

        let isNonInterleaved = (streamDescription.mFormatFlags & kAudioFormatFlagIsNonInterleaved) != 0
        let bufferCount = isNonInterleaved ? max(1, Int(streamDescription.mChannelsPerFrame)) : 1
        let audioBufferListSize = MemoryLayout<AudioBufferList>.size
            + max(0, bufferCount - 1) * MemoryLayout<AudioBuffer>.size
        let audioBufferListMemory = UnsafeMutableRawPointer.allocate(
            byteCount: audioBufferListSize,
            alignment: MemoryLayout<AudioBufferList>.alignment
        )
        defer { audioBufferListMemory.deallocate() }

        let audioBufferList = audioBufferListMemory.assumingMemoryBound(to: AudioBufferList.self)
        var sourceBlockBuffer: CMBlockBuffer?
        let audioBufferListStatus = CMSampleBufferGetAudioBufferListWithRetainedBlockBuffer(
            sampleBuffer,
            bufferListSizeNeededOut: nil,
            bufferListOut: audioBufferList,
            bufferListSize: audioBufferListSize,
            blockBufferAllocator: nil,
            blockBufferMemoryAllocator: nil,
            flags: UInt32(kCMSampleBufferFlag_AudioBufferList_Assure16ByteAlignment),
            blockBufferOut: &sourceBlockBuffer
        )
        guard audioBufferListStatus == noErr else {
            return sampleBuffer
        }
        defer { withExtendedLifetime(sourceBlockBuffer) {} }

        let audioBuffers = UnsafeMutableAudioBufferListPointer(audioBufferList)
        guard !audioBuffers.isEmpty else {
            return sampleBuffer
        }

        var totalByteCount = 0
        for audioBuffer in audioBuffers {
            let byteCount = Int(audioBuffer.mDataByteSize)
            guard audioBuffer.mData != nil,
                  byteCount > 0,
                  byteCount.isMultiple(of: MemoryLayout<Float>.stride) else {
                return sampleBuffer
            }
            totalByteCount += byteCount
        }

        var limitedBlockBuffer: CMBlockBuffer?
        let blockBufferStatus = CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault,
            memoryBlock: nil,
            blockLength: totalByteCount,
            blockAllocator: kCFAllocatorDefault,
            customBlockSource: nil,
            offsetToData: 0,
            dataLength: totalByteCount,
            flags: kCMBlockBufferAssureMemoryNowFlag,
            blockBufferOut: &limitedBlockBuffer
        )
        guard blockBufferStatus == noErr, let limitedBlockBuffer else {
            return sampleBuffer
        }

        var contiguousLength = 0
        var totalLength = 0
        var destinationData: UnsafeMutablePointer<Int8>?
        let dataPointerStatus = CMBlockBufferGetDataPointer(
            limitedBlockBuffer,
            atOffset: 0,
            lengthAtOffsetOut: &contiguousLength,
            totalLengthOut: &totalLength,
            dataPointerOut: &destinationData
        )
        guard dataPointerStatus == noErr,
              totalLength == totalByteCount,
              contiguousLength == totalByteCount,
              let destinationData else {
            return sampleBuffer
        }

        var destinationOffset = 0
        for audioBuffer in audioBuffers {
            guard let sourceData = audioBuffer.mData else {
                return sampleBuffer
            }

            let sampleCount = Int(audioBuffer.mDataByteSize) / MemoryLayout<Float>.stride
            let sourceSamples = sourceData.bindMemory(to: Float.self, capacity: sampleCount)
            let destinationSamples = UnsafeMutableRawPointer(destinationData.advanced(by: destinationOffset))
                .bindMemory(to: Float.self, capacity: sampleCount)

            for sampleIndex in 0..<sampleCount {
                let sample = sourceSamples[sampleIndex]
                guard sample.isFinite else {
                    return sampleBuffer
                }
                destinationSamples[sampleIndex] = softKneeLimitedSample(sample)
            }
            destinationOffset += Int(audioBuffer.mDataByteSize)
        }

        var limitedSampleBuffer: CMSampleBuffer?
        let sampleBufferStatus = CMAudioSampleBufferCreateWithPacketDescriptions(
            allocator: kCFAllocatorDefault,
            dataBuffer: limitedBlockBuffer,
            dataReady: true,
            makeDataReadyCallback: nil,
            refcon: nil,
            formatDescription: formatDescription,
            sampleCount: CMSampleBufferGetNumSamples(sampleBuffer),
            presentationTimeStamp: CMSampleBufferGetPresentationTimeStamp(sampleBuffer),
            packetDescriptions: nil,
            sampleBufferOut: &limitedSampleBuffer
        )
        guard sampleBufferStatus == noErr, let limitedSampleBuffer else {
            return sampleBuffer
        }

        let timingEntryCount = CMSampleBufferGetNumSamples(sampleBuffer)
        guard timingEntryCount > 0 else {
            return sampleBuffer
        }
        var timing = Array(repeating: CMSampleTimingInfo(), count: timingEntryCount)
        var timingCount = 0
        let timingStatus = CMSampleBufferGetSampleTimingInfoArray(
            sampleBuffer,
            entryCount: timing.count,
            arrayToFill: &timing,
            entriesNeededOut: &timingCount
        )
        guard timingStatus == noErr, timingCount > 0 else {
            return sampleBuffer
        }

        var timestampPreservingSampleBuffer: CMSampleBuffer?
        let copyStatus = CMSampleBufferCreateCopyWithNewTiming(
            allocator: kCFAllocatorDefault,
            sampleBuffer: limitedSampleBuffer,
            sampleTimingEntryCount: timingCount,
            sampleTimingArray: timing,
            sampleBufferOut: &timestampPreservingSampleBuffer
        )
        return copyStatus == noErr ? (timestampPreservingSampleBuffer ?? sampleBuffer) : sampleBuffer
    }

    private func softKneeLimitedSample(_ sample: Float) -> Float {
        let magnitude = abs(sample)
        guard magnitude > microphoneLimiterKnee else {
            return sample
        }

        let normalizedOverage = (magnitude - microphoneLimiterKnee) / (1 - microphoneLimiterKnee)
        let limitedMagnitude = microphoneLimiterKnee
            + (1 - microphoneLimiterKnee) * (2 / .pi) * atan(.pi / 2 * normalizedOverage)
        return sample.sign == .minus ? -limitedMagnitude : limitedMagnitude
    }

    private func rmsLevel(from sampleBuffer: CMSampleBuffer) -> Double {
        MicrophoneInputLevel.rms(from: sampleBuffer) ?? 0
    }

    private func observeMicrophoneSession(_ session: AVCaptureSession) {
        let runtimeObserver = NotificationCenter.default.addObserver(
            forName: AVCaptureSession.runtimeErrorNotification,
            object: session,
            queue: .main
        ) { [weak self] notification in
            guard let self else { return }
            let error = (notification.userInfo?[AVCaptureSessionErrorKey] as? NSError)?.localizedDescription
                ?? (self.reportsMicrophoneErrorsToAutomation
                    ? "Microphone became unavailable."
                    : L10n.text("RecoveryUIMicrophoneLost"))
            self.onMicrophoneError?(error)
        }
        microphoneObservers.append(runtimeObserver)

        let interruptedObserver = NotificationCenter.default.addObserver(
            forName: AVCaptureSession.wasInterruptedNotification,
            object: session,
            queue: .main
        ) { [weak self] _ in
            guard let self else { return }
            self.onMicrophoneError?(self.reportsMicrophoneErrorsToAutomation
                ? "Microphone input was interrupted."
                : L10n.text("RecoveryUIMicrophoneInterrupted"))
        }
        microphoneObservers.append(interruptedObserver)

        let interruptionEndedObserver = NotificationCenter.default.addObserver(
            forName: AVCaptureSession.interruptionEndedNotification,
            object: session,
            queue: .main
        ) { [weak self] _ in
            self?.onMicrophoneWarning?(nil)
        }
        microphoneObservers.append(interruptionEndedObserver)
    }

    func stop(holdingScreenThrough screenEnd: CMTime? = nil) async throws -> URL {
        defer { recordingStartedAtUptime = nil }
        debugLifecycle("stop requested")

        // Stop mic capture first
        stopMicrophoneCapture()

        do {
            try await stream?.stopCapture()
        } catch {
            // The stream may already have stopped. Still finish the frames we received.
            debugLifecycle("stopCapture failed: \(error.localizedDescription)")
            try? stream?.removeStreamOutput(self, type: .screen)
            if recordSystemAudio {
                try? stream?.removeStreamOutput(self, type: .audio)
            }
        }
        stream = nil
        debugLifecycle("stream stopped")

        if let screenEnd {
            // The stream has stopped, but the encoder can still be draining its last frames.
            for attempt in 0..<25 {
                if writingQueue.sync(execute: { finishScreenDuration(at: screenEnd) }) { break }
                if attempt == 24 {
                    NSLog("TinyClips could not extend the Studio screen track: the encoder was busy.")
                } else {
                    try? await Task.sleep(for: .milliseconds(10))
                }
            }
        }
        return try await finishWriting()
    }

    private func finishScreenDuration(at screenEnd: CMTime) -> Bool {
        guard let firstScreenSampleTime, let lastVideoPresentationTime,
              let finalScreenFrame, let videoInput, writer?.status == .writing else { return true }
        let end = CMTimeAdd(firstScreenSampleTime, screenEnd)
        guard end.isNumeric, end > CMTimeAdd(lastVideoPresentationTime, videoFallbackFrameDuration) else { return true }
        guard videoInput.isReadyForMoreMediaData else { return false }
        guard let hold = Self.screenEndFrame(finalScreenFrame, at: end, frameDuration: videoFallbackFrameDuration),
              videoInput.append(hold) else {
            NSLog("TinyClips could not extend the Studio screen track to the recording end.")
            return true
        }
        return true
    }

    static func screenEndFrame(_ frame: CMSampleBuffer, at end: CMTime, frameDuration: CMTime) -> CMSampleBuffer? {
        // A real sample extends the encoded video track without capping the audio session.
        var timing = CMSampleTimingInfo(duration: frameDuration, presentationTimeStamp: end, decodeTimeStamp: .invalid)
        var hold: CMSampleBuffer?
        let status = CMSampleBufferCreateCopyWithNewTiming(
            allocator: kCFAllocatorDefault, sampleBuffer: frame, sampleTimingEntryCount: 1,
            sampleTimingArray: &timing, sampleBufferOut: &hold
        )
        return status == noErr ? hold : nil
    }

    func finishAfterStreamFailure() async throws -> URL {
        defer { recordingStartedAtUptime = nil }
        debugLifecycle("finalizing after stream failure")

        stopMicrophoneCapture()
        stream = nil

        return try await finishWriting()
    }

    /// Inspect the writer's own file, before an overlay or mixdown combines the audio tracks.
    func microphoneWarningAfterStop(at url: URL, recordingDuration: TimeInterval, showedAlert: Bool) async -> String? {
        let wroteAudio = lastMicrophonePresentationTime != nil
        if microphoneFormatWatch.needsStopWarning(wroteAudio: wroteAudio, showedAlert: showedAlert) {
            return reportsMicrophoneErrorsToAutomation
                ? "Some or all microphone audio is missing because the microphone sent an unexpected audio format."
                : L10n.text("RecoveryUIMicrophoneMissingAudio")
        }
        // The microphone is added last. An empty system input may be omitted from the file.
        guard wroteAudio, audioTrackKinds.last == .microphone else { return nil }
        let asset = AVURLAsset(url: url)
        guard let tracks = try? await asset.loadTracks(withMediaType: .audio),
              tracks.count == audioTrackKinds.count || lastSystemAudioPresentationTime == nil,
              let microphone = tracks.last,
              let range = try? await microphone.load(.timeRange),
              RecordingTimelineMath.microphoneTrackIsOverlong(range.duration.seconds, recordingDuration: recordingDuration)
        else { return nil }
        return reportsMicrophoneErrorsToAutomation
            ? "The microphone track is much longer than the recording and may sound distorted. Check the audio before sharing."
            : L10n.text("RecoveryUIMicrophoneLongTrack")
    }

    private func finishWriting() async throws -> URL {
        return try await withCheckedThrowingContinuation { continuation in
            writingQueue.async {
                guard self.hasWrittenVideoFrame, self.writer?.status == .writing,
                      let writer = self.writer else {
                    self.completeWriting(continuation)
                    return
                }

                self.videoInput?.markAsFinished()
                self.systemAudioInput?.markAsFinished()
                self.micAudioInput?.markAsFinished()
                // Don't capture writer here: the caller may inspect or move the file as
                // soon as the continuation resumes, before the callback returns.
                writer.finishWriting {
                    self.writingQueue.async {
                        self.completeWriting(continuation)
                    }
                }
            }
        }
    }

    private func completeWriting(_ continuation: CheckedContinuation<URL, Error>) {
        let result = RecordingWriterResult.release(&writer)
        videoInput = nil
        finalScreenFrame = nil
        systemAudioInput = nil
        micAudioInput = nil
        // Studio still needs firstScreenSampleTime and audioTrackKinds after stop.
        let url = outputURL
        outputURL = nil
        continuation.resume(with: Result {
            try result.savedURL(
                at: url, hasWrittenVideoFrame: hasWrittenVideoFrame, keepUnfinished: true, removeFile: removeOutputFile
            )
        })
    }

    func pause() {
        // The microphone session keeps running through a pause, and the audio it delivers is
        // dropped while isPaused is set. Stopping the session here and starting it again on
        // resume was seen to rebase a USB microphone's clock after a long pause; the asset
        // writer then failed and the whole recording was lost.
        writingQueue.async {
            guard !self.isPaused else { return }
            self.isPaused = true
            self.pauseStartedAt = CMClockGetTime(CMClockGetHostTimeClock())
        }
    }

    func setSystemAudioMuted(_ muted: Bool) {
        writingQueue.async {
            guard self.systemAudioInput != nil else { return }
            self.systemAudioMuted = muted
        }
    }

    func setMicrophoneMuted(_ muted: Bool) {
        writingQueue.async {
            guard self.micAudioInput != nil else { return }
            self.microphoneMuted = muted
        }
    }

    func resume() {
        writingQueue.async {
            guard self.isPaused else { return }
            if let pauseStartedAt = self.pauseStartedAt {
                let now = CMClockGetTime(CMClockGetHostTimeClock())
                self.totalPausedDuration = RecordingTimelineMath.accumulatedPauseDuration(
                    self.totalPausedDuration,
                    pauseStartedAt: pauseStartedAt,
                    resumedAt: now
                )
            }
            self.pauseStartedAt = nil
            self.isPaused = false
        }
    }

    func cancel() async {
        await resetAfterFailedStart(removeOutputFile: true)
    }

    private func stopMicrophoneCapture() {
        if let session = microphoneSession {
            if session.isRunning {
                session.stopRunning()
            }
        }
        for observer in microphoneObservers {
            NotificationCenter.default.removeObserver(observer)
        }
        microphoneObservers.removeAll()
        microphoneOutputDelegate = nil
        microphoneSession = nil
    }

    private func resetAfterFailedStart(removeOutputFile shouldRemoveOutputFile: Bool) async {
        stopMicrophoneCapture()
        if let stream {
            try? await stream.stopCapture()
        }
        stream = nil
        writer?.cancelWriting()
        writer = nil
        videoInput = nil
        systemAudioInput = nil
        micAudioInput = nil
        audioTrackKinds = []
        hasStartedWriting = false
        hasWrittenVideoFrame = false
        isPaused = false
        pauseStartedAt = nil
        totalPausedDuration = .zero
        lastVideoPresentationTime = nil
        finalScreenFrame = nil
        keepsFinalScreenFrame = false
        lastSystemAudioPresentationTime = nil
        lastMicrophonePresentationTime = nil
        recordSystemAudio = false
        recordMicrophone = false
        microphoneLimiterEnabled = true
        windNoiseRemovalEnabled = false
        audioOffsetTime = .zero
        writerSessionStartTime = nil
        systemAudioMuted = false
        microphoneMuted = false
        selectedMicrophoneID = ""
        resolvedVideoCodec = .h264
        onMicrophoneWarning?(nil)
        onMicrophoneLevel?(0)
        onMicrophoneDeviceName?("")
        if shouldRemoveOutputFile, let outputURL {
            removeOutputFile(at: outputURL)
        }
        outputURL = nil
        recordingStartedAtUptime = nil
        didReportStreamFailure = false
        didReportWriterFailure = false
        microphoneFormatWatch = MicrophoneSampleWatch()
        microphoneTimingWatch = MicrophoneSampleWatch()
    }

    /// Runs on the writing queue. A failed writer rejects every later sample, so the failure is
    /// reported once, when it is first seen, for the recording to end instead of running on
    /// with nothing being saved.
    private func reportWriterFailure(_ writer: AVAssetWriter) {
        guard !didReportWriterFailure else { return }
        didReportWriterFailure = true
        let error = writer.error ?? CaptureError.saveFailed
        debugLifecycle("writer failed: \(error.localizedDescription)")
        onWriterFailure?(error)
    }

    private func removeOutputFile(at url: URL) {
        guard FileManager.default.fileExists(atPath: url.path) else { return }
        do {
            try FileManager.default.removeItem(at: url)
        } catch {
            debugLifecycle("failed to remove incomplete output: \(error.localizedDescription)")
        }
    }

    private func debugLifecycle(_ message: String) {
#if DEBUG
        print("[VideoRecorder \(recorderID)] \(message)")
#endif
    }
}

private final class MicrophoneOutputDelegate: NSObject, AVCaptureAudioDataOutputSampleBufferDelegate {
    private let onSampleBuffer: (CMSampleBuffer) -> Void

    init(onSampleBuffer: @escaping (CMSampleBuffer) -> Void) {
        self.onSampleBuffer = onSampleBuffer
    }

    func captureOutput(
        _ output: AVCaptureOutput,
        didOutput sampleBuffer: CMSampleBuffer,
        from connection: AVCaptureConnection
    ) {
        onSampleBuffer(sampleBuffer)
    }
}

extension VideoRecorder: SCStreamOutput, SCStreamDelegate {
    func stream(_ stream: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard sampleBuffer.isValid else { return }
        guard let writer else { return }
        guard writer.status != .failed else {
            reportWriterFailure(writer)
            return
        }
        guard !isPaused else { return }

        switch type {
        case .screen:
            // Only process frames with actual content
            guard let attachments = CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, createIfNecessary: false) as? [[SCStreamFrameInfo: Any]],
                  let statusValue = attachments.first?[.status] as? Int,
                  let status = SCFrameStatus(rawValue: statusValue),
                  status == .complete else {
                return
            }

            guard let videoInput else { return }

            let pauseAdjustedSampleBuffer = adjustedSampleBuffer(sampleBuffer)
            var proposedLastPresentationTime = lastVideoPresentationTime
            guard let (adjustedSampleBuffer, didClamp) = monotonicSampleBuffer(
                pauseAdjustedSampleBuffer,
                lastPresentationTime: &proposedLastPresentationTime,
                fallbackStep: videoFallbackFrameDuration
            ) else {
                debugLifecycle("dropped screen sample with unusable timing")
                return
            }
            if didClamp {
                debugLifecycle("clamped non-monotonic screen presentation timestamp")
            }

            if !hasStartedWriting {
                guard writer.startWriting() else {
                    reportWriterFailure(writer)
                    return
                }
                writer.startSession(atSourceTime: adjustedSampleBuffer.presentationTimeStamp)
                firstScreenSampleTime = adjustedSampleBuffer.presentationTimeStamp
                writerSessionStartTime = adjustedSampleBuffer.presentationTimeStamp
                hasStartedWriting = true
            }

            if videoInput.isReadyForMoreMediaData {
                if videoInput.append(adjustedSampleBuffer) {
                    hasWrittenVideoFrame = true
                    lastVideoPresentationTime = proposedLastPresentationTime
                    if keepsFinalScreenFrame { finalScreenFrame = adjustedSampleBuffer }
                } else if writer.status == .failed {
                    reportWriterFailure(writer)
                }
            }

        case .audio:
            guard !systemAudioMuted, hasStartedWriting, let systemAudioInput, systemAudioInput.isReadyForMoreMediaData else { return }
            let offsetSampleBuffer = offsetAudioSampleBuffer(sampleBuffer)
            let pauseAdjustedSampleBuffer = adjustedSampleBuffer(offsetSampleBuffer)
            guard shouldWriteAudioSampleBuffer(pauseAdjustedSampleBuffer) else {
                debugLifecycle("dropped system-audio sample before writer session origin")
                return
            }
            var proposedLastPresentationTime = lastSystemAudioPresentationTime
            guard let (adjustedSampleBuffer, didClamp) = monotonicSampleBuffer(
                pauseAdjustedSampleBuffer,
                lastPresentationTime: &proposedLastPresentationTime,
                fallbackStep: CMTime(value: 1024, timescale: 48_000)
            ) else {
                debugLifecycle("dropped system-audio sample with unusable timing")
                return
            }
            if didClamp {
                debugLifecycle("clamped non-monotonic system-audio presentation timestamp")
            }
            if systemAudioInput.append(adjustedSampleBuffer) {
                lastSystemAudioPresentationTime = proposedLastPresentationTime
            } else if writer.status == .failed {
                reportWriterFailure(writer)
            }

        case .microphone:
            break

        @unknown default:
            break
        }
    }

    private func adjustedSampleBuffer(_ sampleBuffer: CMSampleBuffer) -> CMSampleBuffer {
        guard totalPausedDuration > .zero else { return sampleBuffer }
        return sampleBufferByAdjustingTiming(sampleBuffer) {
            if $0.presentationTimeStamp.isValid {
                $0.presentationTimeStamp = RecordingTimelineMath.adjustedTimestamp(
                    $0.presentationTimeStamp,
                    totalPausedDuration: totalPausedDuration
                )
            }
            if $0.decodeTimeStamp.isValid {
                $0.decodeTimeStamp = RecordingTimelineMath.adjustedTimestamp(
                    $0.decodeTimeStamp,
                    totalPausedDuration: totalPausedDuration
                )
            }
        }
    }

    private func offsetAudioSampleBuffer(_ sampleBuffer: CMSampleBuffer) -> CMSampleBuffer {
        guard CMTimeCompare(audioOffsetTime, .zero) != 0 else { return sampleBuffer }
        return sampleBufferByAdjustingTiming(sampleBuffer) {
            $0.presentationTimeStamp = RecordingTimelineMath.shiftedAudioTimestamp(
                $0.presentationTimeStamp,
                offset: audioOffsetTime
            )
            $0.decodeTimeStamp = RecordingTimelineMath.shiftedAudioTimestamp(
                $0.decodeTimeStamp,
                offset: audioOffsetTime
            )
        }
    }

    private func shouldWriteAudioSampleBuffer(_ sampleBuffer: CMSampleBuffer) -> Bool {
        guard CMTimeCompare(audioOffsetTime, .zero) < 0,
              let writerSessionStartTime else { return true }
        // Dropping the complete leading buffer avoids retaining pre-session samples or
        // introducing duplicate audio by retimestamping a partially leading buffer.
        return RecordingTimelineMath.shouldWriteAudioTimestamp(
            CMSampleBufferGetPresentationTimeStamp(sampleBuffer),
            atOrAfter: writerSessionStartTime
        )
    }

    private func sampleBufferByAdjustingTiming(
        _ sampleBuffer: CMSampleBuffer,
        adjust: (inout CMSampleTimingInfo) -> Void
    ) -> CMSampleBuffer {
        let count = CMSampleBufferGetNumSamples(sampleBuffer)
        var timing = Array(repeating: CMSampleTimingInfo(), count: max(1, count))
        var timingCount = 0
        let status = CMSampleBufferGetSampleTimingInfoArray(
            sampleBuffer,
            entryCount: timing.count,
            arrayToFill: &timing,
            entriesNeededOut: &timingCount
        )
        guard status == noErr, timingCount > 0 else { return sampleBuffer }

        for index in 0..<timingCount {
            adjust(&timing[index])
        }

        var adjusted: CMSampleBuffer?
        let copyStatus = CMSampleBufferCreateCopyWithNewTiming(
            allocator: kCFAllocatorDefault,
            sampleBuffer: sampleBuffer,
            sampleTimingEntryCount: timingCount,
            sampleTimingArray: timing,
            sampleBufferOut: &adjusted
        )
        return copyStatus == noErr ? (adjusted ?? sampleBuffer) : sampleBuffer
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        writingQueue.async { [weak self] in
            guard let self, self.stream === stream, !self.didReportStreamFailure else { return }
            self.didReportStreamFailure = true
            self.debugLifecycle("stream stopped unexpectedly: \(error.localizedDescription)")
            self.onStreamFailure?(error)
        }
    }
}
