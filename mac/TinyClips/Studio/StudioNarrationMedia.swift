import AVFoundation
import Foundation

struct StudioSourceAudioPeaks: Sendable {
    let tracks: [[Float]]
    let duration: Double

    func levels(project: StudioProject, start: Double, end: Double, count: Int) -> [Float] {
        guard count > 0 else { return [] }
        var result = Array(repeating: Float.zero, count: count)
        guard !project.audio.muted, duration > 0, end > start else { return result }
        let gains = StudioSound.trackGains(project: project, trackCount: tracks.count)
        let ranges = StudioTimeMap(sourceDuration: duration, edits: project.edits).pieces.filter { $0.rate == 1 }
            .flatMap { StudioTimelineSound.audible($0.start, $0.end, silences: project.audio.silences) }
        for i in 0..<count {
            let a = start + (end - start) * Double(i) / Double(count)
            let b = start + (end - start) * Double(i + 1) / Double(count)
            let time = (a + b) / 2
            guard ranges.contains(where: { time >= $0.start && time < $0.end }) else { continue }
            for (track, gain) in zip(tracks, gains) where !track.isEmpty && gain > 0 {
                let first = min(track.count - 1, max(0, Int(a / duration * Double(track.count))))
                let last = min(track.count - 1, max(first, Int(ceil(b / duration * Double(track.count))) - 1))
                result[i] += (track[first...last].max() ?? 0) * Float(gain)
            }
            result[i] = min(1, result[i])
        }
        return result
    }

    /// The loudest sample across every track, with no project edits applied.
    func envelope(count: Int) -> [Float] {
        guard count > 0 else { return [] }
        var result = Array(repeating: Float.zero, count: count)
        for track in tracks where !track.isEmpty {
            for i in 0..<count {
                let first = i * track.count / count
                let last = max(first, (i + 1) * track.count / count - 1)
                result[i] = max(result[i], min(1, track[first...min(last, track.count - 1)].max() ?? 0))
            }
        }
        return result
    }

    static func read(url: URL, duration: Double) async throws -> Self {
        guard duration.isFinite, duration > 0 else { throw StudioEditorInputError("The clip has no valid audio duration.") }
        let asset = AVURLAsset(url: url)
        let audio = try await asset.loadTracks(withMediaType: .audio)
        var tracks: [[Float]] = []
        for track in audio {
            try Task.checkCancellation()
            let reader = try AVAssetReader(asset: asset)
            defer { reader.cancelReading() }
            let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
                AVFormatIDKey: kAudioFormatLinearPCM,
                AVSampleRateKey: 48_000,
                AVNumberOfChannelsKey: 2,
                AVLinearPCMBitDepthKey: 16,
                AVLinearPCMIsFloatKey: false,
                AVLinearPCMIsBigEndianKey: false,
                AVLinearPCMIsNonInterleaved: false
            ])
            output.alwaysCopiesSampleData = false
            guard reader.canAdd(output) else { throw StudioEditorInputError("Cannot decode the clip's original audio.") }
            reader.add(output)
            guard reader.startReading() else { throw reader.error ?? StudioEditorInputError("Cannot read the clip's original audio.") }
            var peaks = Array(repeating: Float.zero, count: 8192)
            while let sample = output.copyNextSampleBuffer() {
                try Task.checkCancellation()
                let frames = CMSampleBufferGetNumSamples(sample)
                guard frames > 0 else { continue }
                guard let block = CMSampleBufferGetDataBuffer(sample),
                      CMBlockBufferGetDataLength(block) == frames * 4 else {
                    throw StudioEditorInputError("The clip's decoded audio is incomplete.")
                }
                var samples = Array(repeating: Int16.zero, count: frames * 2)
                let status = samples.withUnsafeMutableBytes {
                    CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: frames * 4, destination: $0.baseAddress!)
                }
                guard status == kCMBlockBufferNoErr else { throw StudioEditorInputError("Cannot read the clip's decoded audio.") }
                let start = CMSampleBufferGetPresentationTimeStamp(sample).seconds
                guard start.isFinite else { throw StudioEditorInputError("The clip's audio has an invalid timestamp.") }
                for frame in 0..<frames {
                    let time = start + Double(frame) / 48_000
                    guard time >= 0, time < duration else { continue }
                    let slot = min(peaks.count - 1, Int(time / duration * Double(peaks.count)))
                    let peak = Float(max(abs(Int(samples[frame * 2])), abs(Int(samples[frame * 2 + 1])))) / 32768
                    peaks[slot] = max(peaks[slot], peak)
                }
            }
            guard reader.status == .completed else {
                throw reader.error ?? StudioEditorInputError("Reading the clip's original audio did not finish.")
            }
            tracks.append(peaks)
        }
        return Self(tracks: tracks, duration: duration)
    }
}

/// Project-owned audio has one portable format, independent of the input device or decoder.
enum StudioNarrationMedia {
    static let rate = 48_000.0
    static let extensions = ["wav", "m4a", "aac", "mp3"]

    static func copy(from url: URL, into directory: URL, kind: String = "spoken recording") async throws -> StudioAudioSource {
        guard extensions.contains(url.pathExtension.lowercased()) else {
            throw StudioProjectError.invalidProject("Choose a WAV, M4A, AAC or MP3 \(kind).")
        }
        let asset = AVURLAsset(url: url)
        let tracks = try await asset.loadTracks(withMediaType: .audio)
        guard tracks.count == 1, try await asset.loadTracks(withMediaType: .video).isEmpty else {
            throw StudioProjectError.invalidProject("Choose an audio-only \(kind) with one audio track.")
        }
        let id = UUID().uuidString.lowercased()
        let name = "narration-\(id).wav"
        let writer = try NarrationWriter(url: directory.appendingPathComponent(name))
        defer { writer.file.close() }
        let reader = try AVAssetReader(asset: asset)
        let output = AVAssetReaderAudioMixOutput(audioTracks: tracks, audioSettings: writer.format.settings)
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { throw CaptureError.microphoneReadFailed }
        reader.add(output)
        guard reader.startReading() else { throw reader.error ?? StudioProjectError.invalidProject("Cannot decode the recording.") }
        while let sample = output.copyNextSampleBuffer() {
            try Task.checkCancellation()
            try writer.append(sample)
        }
        guard reader.status == .completed, writer.frames > 0 else {
            throw reader.error ?? StudioProjectError.invalidProject("The \(kind) is empty or incomplete.")
        }
        return StudioAudioSource(id: id, file: name, duration: Double(writer.frames) / rate)
    }

    static func peaks(for source: StudioAudioSource, directory: URL) async throws -> [Float] {
        let file = try AVAudioFile(forReading: source.url(in: directory), commonFormat: .pcmFormatInt16, interleaved: true)
        let frames = file.length
        guard file.processingFormat.sampleRate == rate, file.processingFormat.channelCount == 2,
              frames > 0, Double(frames) == (source.duration * rate).rounded(),
              let buffer = AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: 4096),
              let data = buffer.int16ChannelData?[0] else {
            throw StudioProjectError.invalidProject("The format or length of \(source.file) changed.")
        }
        var peaks = Array(repeating: Float.zero, count: min(1024, Int(frames)))
        var frame = 0
        while frame < frames {
            try Task.checkCancellation()
            try file.read(into: buffer)
            guard buffer.frameLength > 0 else { throw StudioProjectError.invalidProject("Incomplete narration: \(source.file).") }
            for i in 0..<Int(buffer.frameLength) {
                let slot = frame * peaks.count / Int(frames)
                let peak = max(abs(Float(data[i * 2])), abs(Float(data[i * 2 + 1]))) / 32768
                peaks[slot] = max(peaks[slot], peak)
                frame += 1
            }
        }
        return peaks
    }
}

private final class NarrationWriter {
    let file: AVAudioFile
    let format: AVAudioFormat
    private(set) var frames = 0
    private var buffer: AVAudioPCMBuffer?

    init(url: URL) throws {
        guard let format = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: StudioNarrationMedia.rate,
                                         channels: 2, interleaved: true) else { throw CaptureError.microphoneReadFailed }
        self.format = format
        file = try AVAudioFile(forWriting: url, settings: format.settings, commonFormat: .pcmFormatInt16, interleaved: true)
    }

    @discardableResult
    func append(_ sample: CMSampleBuffer, at position: Int? = nil, limit: Int = .max) throws -> Double {
        guard let block = CMSampleBufferGetDataBuffer(sample) else { throw CaptureError.microphoneReadFailed }
        let count = CMSampleBufferGetNumSamples(sample)
        guard CMBlockBufferGetDataLength(block) == count * 4 else { throw CaptureError.microphoneReadFailed }
        let start = position ?? frames
        let skip = max(0, frames - start)
        let pad = max(0, start - frames)
        let take = min(count - skip, limit - max(frames, start))
        guard take > 0 else { return 0 }
        guard pad < 48_000, frames + pad + take < Int(UInt32.max) / 4 - 1024 else {
            throw StudioProjectError.invalidProject("The recording was interrupted or is too long for a WAV file.")
        }
        let length = AVAudioFrameCount(pad + take)
        if length > (buffer?.frameCapacity ?? 0) { buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: length) }
        guard let buffer, let channel = buffer.int16ChannelData?[0] else { throw CaptureError.microphoneReadFailed }
        buffer.frameLength = length
        if pad > 0 { memset(channel, 0, pad * 4) }
        let status = CMBlockBufferCopyDataBytes(block, atOffset: skip * 4, dataLength: take * 4, destination: channel + pad * 2)
        guard status == kCMBlockBufferNoErr else { throw CaptureError.microphoneReadFailed }
        try file.write(from: buffer)
        frames += Int(length)
        guard position != nil else { return 0 }
        var peak = 0
        for index in (pad * 2)..<(Int(length) * 2) { peak = max(peak, abs(Int(channel[index]))) }
        return Double(peak) / 32768
    }
}

/// Only the serial audio queue touches the writer, clock or meter while capture is active.
final class StudioNarrationRecorder: NSObject, AVCaptureAudioDataOutputSampleBufferDelegate, @unchecked Sendable {
    private let queue = DispatchQueue(label: "TinyClips.Studio.Narration")
    private let session = AVCaptureSession()
    private let output = AVCaptureAudioDataOutput()
    private var writer: NarrationWriter?
    private var origin: CMTime?
    private var limit = 0
    private var failure: Error?
    private var peak = 0.0

    func prepare(deviceID: String, url: URL) async throws {
        let device = deviceID.isEmpty ? AVCaptureDevice.default(for: .audio) : MicrophoneDeviceCatalog.device(for: deviceID)
        guard AVCaptureDevice.authorizationStatus(for: .audio) == .authorized, let device else { throw CaptureError.microphoneUnavailable }
        let input = try AVCaptureDeviceInput(device: device)
        guard session.canAddInput(input) else { throw CaptureError.microphoneConnectionFailed }
        session.addInput(input)
        let file = try NarrationWriter(url: url)
        writer = file
        output.audioSettings = file.format.settings
        guard session.canAddOutput(output) else { throw CaptureError.microphoneReadFailed }
        session.addOutput(output)
        output.setSampleBufferDelegate(self, queue: queue)
        session.startRunning()
        guard session.isRunning else { throw CaptureError.microphoneUnavailable }
    }

    @MainActor
    static func countIn(show: (Int) -> Void) async throws {
        for seconds in (1...3).reversed() {
            try Task.checkCancellation()
            show(seconds)
            try await Task.sleep(for: .seconds(1))
        }
        try Task.checkCancellation()
    }

    func begin(duration: Double) throws -> CMTime {
        try queue.sync {
            guard session.isRunning else { throw CaptureError.microphoneUnavailable }
            let start = CMClockGetTime(CMClockGetHostTimeClock())
            origin = start
            limit = Int((duration * StudioNarrationMedia.rate).rounded(.down))
            return start
        }
    }

    func level(at elapsed: Double) throws -> Double {
        try queue.sync {
            if let failure { throw failure }
            guard session.isRunning, let writer, elapsed - Double(writer.frames) / StudioNarrationMedia.rate < 2 else {
                throw CaptureError.microphoneReadFailed
            }
            defer { peak = 0 }
            return peak
        }
    }

    func finish(at elapsed: Double) async throws {
        let end = queue.sync {
            limit = min(limit, max(0, Int((elapsed * StudioNarrationMedia.rate).rounded())))
            return limit
        }
        guard end > 0 else { throw StudioProjectError.invalidProject("No microphone audio was recorded.") }
        let deadline = ProcessInfo.processInfo.systemUptime + 1
        while queue.sync(execute: { (writer?.frames ?? 0) < end }) {
            _ = try level(at: elapsed)
            guard ProcessInfo.processInfo.systemUptime < deadline else { throw CaptureError.microphoneReadFailed }
            try await Task.sleep(nanoseconds: 10_000_000)
        }
    }

    func close() async {
        output.setSampleBufferDelegate(nil, queue: nil)
        if session.isRunning { session.stopRunning() }
        queue.sync {
            writer?.file.close()
            writer = nil
        }
    }

    func captureOutput(_ output: AVCaptureOutput, didOutput sampleBuffer: CMSampleBuffer, from connection: AVCaptureConnection) {
        guard failure == nil, let origin, let writer, writer.frames < limit else { return }
        let elapsed = (CMSampleBufferGetPresentationTimeStamp(sampleBuffer) - origin).seconds
        guard elapsed.isFinite, elapsed >= -2, elapsed < Double(limit) / StudioNarrationMedia.rate + 2 else {
            failure = CaptureError.microphoneReadFailed
            return
        }
        let frame = Int((elapsed * StudioNarrationMedia.rate).rounded())
        // Audio packets share the player's host clock. Count adjacent frames to avoid clock jitter.
        let aligned = writer.frames > 0 && abs(frame - writer.frames) < 480 ? writer.frames : frame
        do { peak = max(peak, try writer.append(sampleBuffer, at: aligned, limit: limit)) }
        catch { failure = error }
    }
}
