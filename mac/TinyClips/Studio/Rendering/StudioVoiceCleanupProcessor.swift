import Accelerate
import AVFoundation
import Foundation
import MediaToolbox
import os

// MARK: - Parameters

/// The voice cleanup a stretch of one sound track gets, with strengths as the processor uses them.
struct StudioVoiceCleanupParameters: Equatable, Sendable {
    var reduceNoise: Bool
    var noiseStrength: Float
    var levelVoice: Bool
    var levelStrength: Float

    init?(_ cleanup: StudioVoiceCleanup?) {
        guard let cleanup, cleanup.isActive else { return nil }
        reduceNoise = cleanup.reduceNoise
        noiseStrength = Float(min(1, max(0, cleanup.noiseStrength.isFinite ? cleanup.noiseStrength : StudioVoiceCleanup.defaultStrength)))
        levelVoice = cleanup.levelVoice
        levelStrength = Float(min(1, max(0, cleanup.levelStrength.isFinite ? cleanup.levelStrength : StudioVoiceCleanup.defaultStrength)))
    }
}

// MARK: - Processor

/// Streaming on-device voice cleanup (section 18.1 of the project format): spectral noise
/// reduction with an adaptive noise floor, then a gated voice leveler and a peak limiter. It is
/// deterministic for a given start, needs no look at the rest of the recording, and allocates
/// nothing while processing, so it can run on the audio thread of a player or a reader.
final class StudioVoiceCleanupProcessor {
    static let frameLength = 512
    static let hop = 128
    /// Noise reduction delays its channel by this many samples (about 8 ms at 48 kHz).
    static let latency = frameLength - hop
    private static let meaningfulPower: Float = 1e-9

    let sampleRate: Double
    let channelCount: Int
    private var denoisers: [Denoiser]
    private var leveler: Leveler

    init(sampleRate: Double, channelCount: Int) {
        self.sampleRate = sampleRate > 0 ? sampleRate : 48_000
        self.channelCount = max(1, channelCount)
        denoisers = (0..<self.channelCount).map { _ in Denoiser(sampleRate: sampleRate > 0 ? sampleRate : 48_000) }
        leveler = Leveler(sampleRate: sampleRate > 0 ? sampleRate : 48_000)
    }

    /// Forgets what was heard: after a seek, or where a different clip starts.
    func reset() {
        for denoiser in denoisers { denoiser.reset() }
        leveler.reset()
    }

    /// Cleans `frameCount` samples of each channel in place, starting `offset` samples in.
    func process(_ channels: [UnsafeMutablePointer<Float>], offset: Int = 0, frameCount: Int,
                 parameters: StudioVoiceCleanupParameters) {
        guard frameCount > 0 else { return }
        let count = min(channels.count, channelCount)
        if parameters.reduceNoise {
            for index in 0..<count {
                denoisers[index].process(channels[index] + offset, count: frameCount, strength: parameters.noiseStrength)
            }
        }
        if parameters.levelVoice {
            leveler.process(channels, channelCount: count, offset: offset, count: frameCount, strength: parameters.levelStrength)
        }
    }

    // MARK: Noise reduction

    /// One channel's short-time Fourier transform with 75% overlapping square-root Hann windows.
    /// Each bin's noise floor follows the minimum of its smoothed power, rising slowly when the
    /// sound gets louder and falling at once when it gets quieter, so a steady fan or hum is
    /// learned within a moment and speech is not.
    private final class Denoiser {
        private let n = StudioVoiceCleanupProcessor.frameLength
        private let hop = StudioVoiceCleanupProcessor.hop
        private let bins = StudioVoiceCleanupProcessor.frameLength / 2 + 1
        private let forward: vDSP_DFT_Setup
        private let inverse: vDSP_DFT_Setup
        private let window: [Float]
        private var input: [Float]
        private var output: [Float]
        private var accumulator: [Float]
        private var frame: [Float]
        private var evenIn: [Float]
        private var oddIn: [Float]
        private var real: [Float]
        private var imaginary: [Float]
        private var smoothed: [Float]
        private var noise: [Float]
        private var power: [Float]
        private var voiceFloor: [Float]
        private var gains: [Float]
        private var shapedGains: [Float]
        private var rover: Int
        private var framesSinceReset = 0
        private let warmupFrames: Int
        private let lastVoiceBin: Int
        private let slowRise: Float
        private let fastRise: Float
        private let smoothing: Float

        init(sampleRate: Double) {
            let n = StudioVoiceCleanupProcessor.frameLength
            forward = vDSP_DFT_zrop_CreateSetup(nil, vDSP_Length(n), .FORWARD)!
            inverse = vDSP_DFT_zrop_CreateSetup(forward, vDSP_Length(n), .INVERSE)!
            window = (0..<n).map { Float(sin(Double.pi * Double($0) / Double(n))) }
            input = Array(repeating: 0, count: n)
            output = Array(repeating: 0, count: n)
            accumulator = Array(repeating: 0, count: 2 * n)
            frame = Array(repeating: 0, count: n)
            evenIn = Array(repeating: 0, count: n / 2)
            oddIn = Array(repeating: 0, count: n / 2)
            real = Array(repeating: 0, count: n / 2)
            imaginary = Array(repeating: 0, count: n / 2)
            smoothed = Array(repeating: 0, count: n / 2 + 1)
            noise = Array(repeating: 0, count: n / 2 + 1)
            power = Array(repeating: 0, count: n / 2 + 1)
            voiceFloor = Array(repeating: .infinity, count: n / 2 + 1)
            gains = Array(repeating: 1, count: n / 2 + 1)
            shapedGains = Array(repeating: 1, count: n / 2 + 1)
            rover = StudioVoiceCleanupProcessor.latency
            let framesPerSecond = sampleRate / Double(StudioVoiceCleanupProcessor.hop)
            warmupFrames = Int(framesPerSecond * 0.25)
            lastVoiceBin = min(n / 2 - 3, Int(4_000 * Double(n) / sampleRate))
            // Power ratios per analysis frame: 3 dB a second once settled, 80 dB a second for the
            // first quarter second, so a seek or a new clip hears its room within a moment.
            slowRise = Float(pow(10, 0.3 / framesPerSecond))
            fastRise = Float(pow(10, 8.0 / framesPerSecond))
            // The floor follows power averaged over about 80 ms, whose minimum sits near the noise's mean.
            smoothing = Float(exp(-1 / (0.08 * framesPerSecond)))
        }

        deinit {
            vDSP_DFT_DestroySetup(inverse)
            vDSP_DFT_DestroySetup(forward)
        }

        func reset() {
            for i in 0..<n { input[i] = 0; output[i] = 0 }
            for i in 0..<(2 * n) { accumulator[i] = 0 }
            for k in 0..<bins { smoothed[k] = 0; noise[k] = 0; gains[k] = 1 }
            rover = StudioVoiceCleanupProcessor.latency
            framesSinceReset = 0
        }

        func process(_ samples: UnsafeMutablePointer<Float>, count: Int, strength: Float) {
            let latency = StudioVoiceCleanupProcessor.latency
            for i in 0..<count {
                input[rover] = samples[i]
                samples[i] = output[rover - latency]
                rover += 1
                if rover >= n {
                    rover = latency
                    processFrame(strength: strength)
                }
            }
        }

        private func processFrame(strength: Float) {
            var energy: Float = 0
            for i in 0..<n {
                let sample = input[i] * window[i]
                frame[i] = sample
                energy += sample * sample
            }
            for i in 0..<(n / 2) {
                evenIn[i] = frame[2 * i]
                oddIn[i] = frame[2 * i + 1]
            }
            vDSP_DFT_Execute(forward, evenIn, oddIn, &real, &imaginary)

            if energy >= Float(n) * StudioVoiceCleanupProcessor.meaningfulPower {
                applyNoiseReduction(strength: strength)
            }
            vDSP_DFT_Execute(inverse, real, imaginary, &evenIn, &oddIn)

            // A forward and inverse transform scale by 2n; the squared windows overlap-add to 2.
            let scale = 1 / Float(2 * n) * 0.5
            for i in 0..<(n / 2) {
                accumulator[2 * i] += evenIn[i] * window[2 * i] * scale
                accumulator[2 * i + 1] += oddIn[i] * window[2 * i + 1] * scale
            }
            for i in 0..<hop { output[i] = accumulator[i] }
            for i in 0..<(2 * n - hop) { accumulator[i] = accumulator[i + hop] }
            for i in (2 * n - hop)..<(2 * n) { accumulator[i] = 0 }
            for i in 0..<StudioVoiceCleanupProcessor.latency { input[i] = input[i + hop] }
        }

        private func applyNoiseReduction(strength: Float) {
            for k in 0..<bins {
                let value: Float
                if k == 0 { value = real[0] * real[0] }
                else if k == bins - 1 { value = imaginary[0] * imaginary[0] }
                else { value = real[k] * real[k] + imaginary[k] * imaginary[k] }
                power[k] = value
                smoothed[k] = framesSinceReset == 0 ? value : smoothing * smoothed[k] + (1 - smoothing) * value
                voiceFloor[k] = .infinity
            }
            // Seed bins in a resolved harmonic series from the neighboring background rather
            // than learning a voice that is already sounding at the start of playback.
            if lastVoiceBin >= 3 {
                for k in 3...lastVoiceBin where isPeak(k) {
                    for order in 2...3 {
                        let first = k * order - 1
                        let last = min(lastVoiceBin, k * order + 1)
                        guard first <= last else { continue }
                        for harmonic in first...last where isPeak(harmonic) && smoothed[harmonic] >= smoothed[k] * 0.04 {
                            protectPeak(k)
                            protectPeak(harmonic)
                        }
                    }
                }
            }
            // Over-subtraction and the deepest cut both grow with strength: from 1x and -6 dB to
            // 3x and -24 dB.
            let overSubtraction = 1 + 2 * strength
            let floorGain = Float(pow(10, Double(-6 - 18 * strength) / 20))
            let rise = framesSinceReset < warmupFrames ? fastRise : slowRise
            for k in 0..<bins {
                let observed = min(smoothed[k], voiceFloor[k])
                noise[k] = framesSinceReset == 0 || noise[k] <= 1e-20 ? observed : min(noise[k] * rise, observed)
                // Even averaged, the minimum sits a little below the noise's mean.
                let estimate = 1.5 * noise[k] * overSubtraction
                let raw = power[k] > 1e-20 ? sqrt(max(0, 1 - estimate / power[k])) : 0
                let target = max(floorGain, raw)
                // Open at once for an onset, close more gently, which keeps tones from warbling.
                gains[k] = target > gains[k] ? target : 0.5 * gains[k] + 0.5 * target
            }
            if framesSinceReset < warmupFrames {
                // A lone peak gets only a short grace period; a steady whine must still be learned.
                if lastVoiceBin >= 3 {
                    for k in 3...lastVoiceBin where isPeak(k) {
                        for bin in (k - 1)...(k + 1) { gains[bin] = max(0.9, gains[bin]) }
                    }
                }
                framesSinceReset += 1
            }
            for k in 0..<bins {
                let left = gains[max(0, k - 1)]
                let right = gains[min(bins - 1, k + 1)]
                shapedGains[k] = 0.25 * left + 0.5 * gains[k] + 0.25 * right
            }
            real[0] *= shapedGains[0]
            imaginary[0] *= shapedGains[bins - 1]
            for k in 1..<(bins - 1) {
                real[k] *= shapedGains[k]
                imaginary[k] *= shapedGains[k]
            }
        }

        private func neighborhood(_ bin: Int) -> Float {
            max(smoothed[bin - 3], smoothed[bin + 3])
        }

        private func isPeak(_ bin: Int) -> Bool {
            smoothed[bin] >= smoothed[bin - 1] && smoothed[bin] >= smoothed[bin + 1]
                && smoothed[bin] > 8 * max(neighborhood(bin), 1e-12)
        }

        private func protectPeak(_ center: Int) {
            let background = neighborhood(center)
            for bin in (center - 1)...(center + 1) { voiceFloor[bin] = min(voiceFloor[bin], background) }
        }
    }

    // MARK: Leveling

    /// Brings speech toward one level: a 50 ms loudness follower sets a gain every block, capped
    /// at +18 dB and -10 dB and scaled by strength. Pauses and background noise hold the gain
    /// instead of raising it. All channels share one gain, then a limiter keeps peaks under -1 dBFS.
    private final class Leveler {
        private static let targetDecibels: Float = -20
        private static let maxBoost: Float = 18
        private static let maxCut: Float = 10
        private static let block = 64

        private let envelopeCoefficient: Float
        private let attack: Float
        private let release: Float
        private let floorRise: Float
        private let floorLearningBlocks: Int
        private let limiterRelease: Float
        private var envelope: Float = 0
        private var gainDecibels: Float = 0
        private var currentGain: Float = 1
        private var step: Float = 0
        private var floorDecibels: Float = 0
        private var limiterGain: Float = 1
        private var position = 0
        private var floorBlocks = 0

        init(sampleRate: Double) {
            func coefficient(_ seconds: Double, per samples: Double = 1) -> Float {
                Float(exp(-samples / (seconds * sampleRate)))
            }
            envelopeCoefficient = coefficient(0.05)
            attack = coefficient(0.03, per: Double(Self.block))
            release = coefficient(0.4, per: Double(Self.block))
            floorRise = Float(1.0 * Double(Self.block) / sampleRate)
            floorLearningBlocks = Int(ceil(0.2 * sampleRate / Double(Self.block)))
            limiterRelease = coefficient(0.05)
        }

        func reset() {
            envelope = 0
            gainDecibels = 0
            currentGain = 1
            step = 0
            floorDecibels = 0
            limiterGain = 1
            position = 0
            floorBlocks = 0
        }

        func process(_ channels: [UnsafeMutablePointer<Float>], channelCount: Int, offset: Int, count: Int, strength: Float) {
            let limit: Float = 0.891 // -1 dBFS
            let channelScale = 1 / Float(max(1, channelCount))
            for i in offset..<(offset + count) {
                if position == 0 {
                    let target = nextGainDecibels(strength: strength)
                    let goal = Float(pow(10, Double(target) / 20))
                    step = (goal - currentGain) / Float(Self.block)
                }
                var square: Float = 0
                for c in 0..<channelCount { square += channels[c][i] * channels[c][i] }
                envelope = envelopeCoefficient * envelope + (1 - envelopeCoefficient) * square * channelScale
                currentGain += step
                var peak: Float = 0
                for c in 0..<channelCount { peak = max(peak, abs(channels[c][i] * currentGain)) }
                let needed = peak > limit ? limit / peak : 1
                // Catch a peak at once, then let go over 50 ms.
                limiterGain = min(needed, limiterRelease * limiterGain + (1 - limiterRelease))
                let gain = currentGain * limiterGain
                for c in 0..<channelCount { channels[c][i] *= gain }
                position = (position + 1) % Self.block
            }
        }

        private func nextGainDecibels(strength: Float) -> Float {
            let level = 10 * log10(max(envelope, 1e-12))
            // Let the envelope settle on real input before opening the boost gate.
            if envelope >= StudioVoiceCleanupProcessor.meaningfulPower {
                if floorBlocks < floorLearningBlocks {
                    floorDecibels = level
                    floorBlocks += 1
                } else {
                    floorDecibels = min(level, floorDecibels + floorRise)
                }
            }
            let canBoost = floorBlocks >= floorLearningBlocks && level > -55 && level > floorDecibels + 8
            if level > Self.targetDecibels || canBoost {
                let wanted = min(Self.maxBoost, max(-Self.maxCut, Self.targetDecibels - level)) * strength
                let coefficient = wanted < gainDecibels ? attack : release
                gainDecibels = coefficient * gainDecibels + (1 - coefficient) * wanted
            }
            return gainDecibels
        }
    }
}

// MARK: - Tap

/// The cleanup schedule of one composition sound track. Its stretches can change while the track
/// plays, as a strength slider moves, without a new mix.
final class StudioVoiceCleanupTrack: @unchecked Sendable {
    struct Segment: Equatable, Sendable {
        var start: Double
        var end: Double
        /// Changes where a different clip starts, which resets what the processor has learned.
        var key: Int
        var parameters: StudioVoiceCleanupParameters?
    }

    private let segments = OSAllocatedUnfairLock(initialState: [Segment]())

    var isActive: Bool { segments.withLock { $0.contains { $0.parameters != nil } } }

    func update(_ newSegments: [Segment]) {
        segments.withLock { $0 = newSegments }
    }

    /// The stretch at `time`, or nil where the track is played as it is. Reads without waiting
    /// on an update, keeping what it had if one is under way.
    fileprivate func segment(at time: Double, previous: Segment?) -> (segment: Segment?, boundary: Double?) {
        segments.withLockIfAvailable { list -> (Segment?, Double?) in
            var found: Segment?
            var boundary: Double?
            for segment in list {
                if found == nil, time >= segment.start, time < segment.end { found = segment }
                if segment.start > time, segment.start < (boundary ?? .infinity) { boundary = segment.start }
                if segment.end > time, segment.end < (boundary ?? .infinity) { boundary = segment.end }
            }
            return (found, boundary)
        } ?? (previous, nil)
    }

    /// A tap for one audio mix input. Each mix gets its own, sharing this schedule.
    func makeTap() -> MTAudioProcessingTap? {
        let context = StudioVoiceCleanupTapContext(track: self)
        var callbacks = MTAudioProcessingTapCallbacks(
            version: kMTAudioProcessingTapCallbacksVersion_0,
            clientInfo: Unmanaged.passRetained(context).toOpaque(),
            init: { _, clientInfo, storage in storage.pointee = clientInfo },
            finalize: { tap in
                Unmanaged<StudioVoiceCleanupTapContext>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).release()
            },
            prepare: { tap, _, format in
                let context = Unmanaged<StudioVoiceCleanupTapContext>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).takeUnretainedValue()
                context.prepare(format.pointee)
            },
            unprepare: { tap in
                let context = Unmanaged<StudioVoiceCleanupTapContext>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).takeUnretainedValue()
                context.processor = nil
            },
            process: { tap, frameCount, _, buffers, framesOut, flagsOut in
                var range = CMTimeRange()
                guard MTAudioProcessingTapGetSourceAudio(tap, frameCount, buffers, flagsOut, &range, framesOut) == noErr else { return }
                let context = Unmanaged<StudioVoiceCleanupTapContext>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).takeUnretainedValue()
                context.process(buffers, frameCount: Int(framesOut.pointee), range: range)
            }
        )
        var tap: MTAudioProcessingTap?
        // Before the mix's volume, so leveling never undoes a volume the project sets.
        guard MTAudioProcessingTapCreate(kCFAllocatorDefault, &callbacks, kMTAudioProcessingTapCreationFlag_PreEffects, &tap) == noErr else {
            Unmanaged<StudioVoiceCleanupTapContext>.fromOpaque(callbacks.clientInfo!).release()
            return nil
        }
        return tap
    }
}

private final class StudioVoiceCleanupTapContext {
    let track: StudioVoiceCleanupTrack
    var processor: StudioVoiceCleanupProcessor?
    private var expected: Double?
    private var current: StudioVoiceCleanupTrack.Segment?
    private var channels: [UnsafeMutablePointer<Float>] = []

    init(track: StudioVoiceCleanupTrack) {
        self.track = track
    }

    func prepare(_ format: AudioStreamBasicDescription) {
        let isFloat = format.mFormatFlags & kAudioFormatFlagIsFloat != 0 && format.mBitsPerChannel == 32
        let isSplit = format.mFormatFlags & kAudioFormatFlagIsNonInterleaved != 0
        guard format.mFormatID == kAudioFormatLinearPCM, isFloat, isSplit, format.mChannelsPerFrame > 0 else {
            processor = nil
            return
        }
        processor = StudioVoiceCleanupProcessor(sampleRate: format.mSampleRate, channelCount: Int(format.mChannelsPerFrame))
        channels.reserveCapacity(Int(format.mChannelsPerFrame))
        expected = nil
        current = nil
    }

    func process(_ list: UnsafeMutablePointer<AudioBufferList>, frameCount: Int, range: CMTimeRange) {
        guard let processor, frameCount > 0 else { return }
        let buffers = UnsafeMutableAudioBufferListPointer(list)
        channels.removeAll(keepingCapacity: true)
        for buffer in buffers {
            guard let data = buffer.mData else { return }
            channels.append(data.assumingMemoryBound(to: Float.self))
        }
        let rate = processor.sampleRate
        var start = range.start.isNumeric ? range.start.seconds : (expected ?? 0)
        if let expected, abs(start - expected) > 0.002 {
            processor.reset()
            current = nil
        } else if !range.start.isNumeric, let expected {
            start = expected
        }
        var offset = 0
        while offset < frameCount {
            let time = start + Double(offset) / rate
            let (segment, edge) = track.segment(at: time, previous: current)
            let boundary = edge.map { Int((($0 - start) * rate).rounded(.up)) } ?? frameCount
            let end = min(frameCount, max(offset + 1, boundary))
            // A new clip, or an effect switched on or off, starts from nothing learned.
            if segment?.key != current?.key || segment?.parameters?.reduceNoise != current?.parameters?.reduceNoise
                || segment?.parameters?.levelVoice != current?.parameters?.levelVoice {
                processor.reset()
            }
            current = segment
            if let parameters = segment?.parameters {
                processor.process(channels, offset: offset, frameCount: end - offset, parameters: parameters)
            }
            offset = end
        }
        expected = start + Double(frameCount) / rate
    }
}
