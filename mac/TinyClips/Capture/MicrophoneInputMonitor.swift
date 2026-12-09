import AppKit
import AVFoundation
import Combine
import SwiftUI

struct MicrophoneInputReading: Sendable {
    var level: Double = 0
    var status = "Starting microphone..."
    var failed = false
}

struct MicrophoneInputState {
    private var lastPacket: TimeInterval
    private var lastSignal: TimeInterval
    private var receivedPacket = false
    private var level: Double = 0

    init(now: TimeInterval) {
        lastPacket = now
        lastSignal = now
    }

    mutating func receive(rms: Double, now: TimeInterval) {
        lastPacket = now
        receivedPacket = true
        if rms > 0.00316227766 { // -50 dBFS.
            lastSignal = now
        }
        level = max(level, rms > 0 ? min(1, max(0, (20 * log10(rms) + 60) / 60)) : 0)
    }

    mutating func read(now: TimeInterval, running: Bool) -> MicrophoneInputReading {
        guard running, now - lastPacket < 2 else {
            return .init(status: "Microphone unavailable. Check its connection or choose another input.", failed: true)
        }
        guard receivedPacket else { return .init() }
        let current = level
        level *= 0.75
        return .init(level: current, status: now - lastSignal >= 3 ? "No input detected" : "Listening")
    }
}

enum MicrophoneInputLevel {
    static func rms(from sampleBuffer: CMSampleBuffer) -> Double? {
        guard sampleBuffer.isValid,
              let description = CMSampleBufferGetFormatDescription(sampleBuffer),
              let format = CMAudioFormatDescriptionGetStreamBasicDescription(description)?.pointee,
              format.mFormatID == kAudioFormatLinearPCM,
              format.mFormatFlags & kAudioFormatFlagIsNonInterleaved == 0,
              format.mFormatFlags & kAudioFormatFlagIsBigEndian == 0 else { return nil }
        let isFloat = format.mFormatFlags & kAudioFormatFlagIsFloat != 0
        guard (isFloat && format.mBitsPerChannel == 32)
                || (!isFloat && format.mBitsPerChannel == 16
                    && format.mFormatFlags & kAudioFormatFlagIsSignedInteger != 0) else { return nil }
        var buffers = AudioBufferList(
            mNumberBuffers: 1,
            mBuffers: AudioBuffer(mNumberChannels: 1, mDataByteSize: 0, mData: nil)
        )
        var retained: CMBlockBuffer?
        let result = CMSampleBufferGetAudioBufferListWithRetainedBlockBuffer(
            sampleBuffer,
            bufferListSizeNeededOut: nil,
            bufferListOut: &buffers,
            bufferListSize: MemoryLayout<AudioBufferList>.size,
            blockBufferAllocator: nil,
            blockBufferMemoryAllocator: nil,
            flags: UInt32(kCMSampleBufferFlag_AudioBufferList_Assure16ByteAlignment),
            blockBufferOut: &retained
        )
        guard result == noErr, buffers.mNumberBuffers == 1,
              let data = buffers.mBuffers.mData else { return nil }
        let count = Int(buffers.mBuffers.mDataByteSize) / (isFloat ? 4 : 2)
        guard count > 0 else { return nil }
        var squares = 0.0
        for index in 0..<count {
            let value = isFloat
                ? Double(data.assumingMemoryBound(to: Float.self)[index])
                : Double(data.assumingMemoryBound(to: Int16.self)[index]) / 32768
            guard value.isFinite else { return nil }
            squares += value * value
        }
        return min(1, sqrt(squares / Double(count)))
    }
}

@MainActor
final class MicrophoneSetupMonitor: ObservableObject {
    @Published private(set) var reading = MicrophoneInputReading()
    private let capture = MicrophonePreviewCapture()
    private var revision = 0
    private var finished = false
    private var request: String?

    func update(enabled: Bool, deviceID: String) {
        guard !finished else { return }
        let authorized = AVCaptureDevice.authorizationStatus(for: .audio)
        // System Default follows the current default input, so key on what it resolves to.
        let resolvedDevice = enabled && deviceID.isEmpty
            ? AVCaptureDevice.default(for: .audio)?.uniqueID ?? ""
            : deviceID
        let nextRequest = "\(enabled):\(authorized.rawValue):\(deviceID):\(resolvedDevice)"
        // A failed preview has released its session, so the same request may retry.
        guard nextRequest != request || reading.failed else { return }
        request = nextRequest
        revision += 1
        let currentRevision = revision
        reading = .init()
        if authorized != .authorized {
            reading = .init(
                status: authorized == .notDetermined
                    ? "Waiting for microphone access..."
                    : "Microphone access is off. Allow it in System Settings.",
                failed: authorized != .notDetermined
            )
        }
        capture.configure(deviceID: enabled && authorized == .authorized ? deviceID : nil) { [weak self] value in
            Task { @MainActor [weak self] in
                guard let self, !self.finished, self.revision == currentRevision else { return }
                self.reading = value
            }
        }
    }

    func finish() async {
        finished = true
        revision += 1
        await capture.stop()
    }
}

/// All AVFoundation state and callbacks are confined to this capture's serial queue.
private final class MicrophonePreviewCapture: NSObject, AVCaptureAudioDataOutputSampleBufferDelegate, @unchecked Sendable {
    private let queue = DispatchQueue(label: "com.tinyclips.microphone-setup-preview")
    private var session: AVCaptureSession?
    private var timer: DispatchSourceTimer?
    private var state = MicrophoneInputState(now: 0)
    private var failure: String?
    private let requestLock = NSLock()
    private var revision = 0

    func configure(deviceID: String?, publish: @escaping @Sendable (MicrophoneInputReading) -> Void) {
        let requestRevision = nextRevision()
        queue.async {
            guard self.requestLock.withLock({ self.revision == requestRevision }) else { return }
            self.releaseCapture()
            guard let deviceID else { return }
            do {
                guard let device = deviceID.isEmpty
                    ? AVCaptureDevice.default(for: .audio)
                    : MicrophoneDeviceCatalog.device(for: deviceID) else {
                    throw CaptureError.microphoneUnavailable
                }
                let session = AVCaptureSession()
                let input = try AVCaptureDeviceInput(device: device)
                guard session.canAddInput(input) else { throw CaptureError.microphoneConnectionFailed }
                session.addInput(input)
                let output = AVCaptureAudioDataOutput()
                output.audioSettings = [
                    AVFormatIDKey: kAudioFormatLinearPCM,
                    AVSampleRateKey: 48000,
                    AVNumberOfChannelsKey: 1,
                    AVLinearPCMBitDepthKey: 32,
                    AVLinearPCMIsFloatKey: true,
                    AVLinearPCMIsBigEndianKey: false,
                    AVLinearPCMIsNonInterleaved: false,
                ]
                output.setSampleBufferDelegate(self, queue: self.queue)
                guard session.canAddOutput(output) else { throw CaptureError.microphoneReadFailed }
                session.addOutput(output)
                self.session = session
                self.failure = nil
                self.state = MicrophoneInputState(now: ProcessInfo.processInfo.systemUptime)
                session.startRunning()
                let timer = DispatchSource.makeTimerSource(queue: self.queue)
                timer.schedule(deadline: .now(), repeating: .milliseconds(100))
                timer.setEventHandler { [weak self] in
                    guard let self else { return }
                    let reading = self.failure.map { MicrophoneInputReading(status: $0, failed: true) }
                        ?? self.state.read(
                            now: ProcessInfo.processInfo.systemUptime,
                            running: self.session?.isRunning == true
                        )
                    publish(reading)
                    if reading.failed {
                        NSLog("Microphone preview failed: %@", reading.status)
                        self.releaseCapture()
                    }
                }
                self.timer = timer
                timer.resume()
            } catch {
                self.releaseCapture()
                NSLog("Microphone preview failed: %@", error.localizedDescription)
                publish(.init(
                    status: "Microphone preview couldn't start. Check the device or choose another input.",
                    failed: true
                ))
            }
        }
    }

    func captureOutput(_ output: AVCaptureOutput, didOutput sampleBuffer: CMSampleBuffer, from connection: AVCaptureConnection) {
        guard let session, session.outputs.contains(where: { $0 === output }) else { return }
        guard let rms = MicrophoneInputLevel.rms(from: sampleBuffer) else {
            failure = "Microphone data couldn't be read. Choose another input."
            return
        }
        state.receive(rms: rms, now: ProcessInfo.processInfo.systemUptime)
    }

    func stop() async {
        _ = nextRevision()
        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            queue.async {
                self.releaseCapture()
                continuation.resume()
            }
        }
    }

    private func nextRevision() -> Int {
        requestLock.withLock {
            revision += 1
            return revision
        }
    }

    private func releaseCapture() {
        timer?.cancel()
        timer = nil
        if let session {
            for case let output as AVCaptureAudioDataOutput in session.outputs {
                output.setSampleBufferDelegate(nil, queue: nil)
            }
            if session.isRunning { session.stopRunning() }
            session.inputs.forEach(session.removeInput)
        }
        session = nil
    }
}

/// Slim vertical level bar shown beside a microphone toggle; status lives in its tooltip.
struct MicrophoneInputMeter: View {
    @ObservedObject var monitor: MicrophoneSetupMonitor
    var height: CGFloat = 20

    var body: some View {
        let reading = monitor.reading
        ZStack(alignment: .bottom) {
            Capsule()
                .fill(reading.failed ? Color.red : Color.primary.opacity(0.15))
            if !reading.failed {
                Capsule()
                    .fill(Color.accentColor)
                    .frame(height: height * min(1, max(0, reading.level)))
            }
        }
        .frame(width: 4, height: height)
        .animation(.linear(duration: 0.1), value: reading.level)
        .help(reading.status)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Microphone input level")
        .accessibilityValue("\(Int(reading.level * 100)) percent. \(reading.status)")
    }
}
