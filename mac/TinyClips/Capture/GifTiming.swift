import Foundation

enum GifTimingError: LocalizedError {
    case noFrames
    case misalignedFrames
    case invalidRange

    var errorDescription: String? {
        switch self {
        case .noFrames: return "The GIF contains no frames."
        case .misalignedFrames: return "The GIF frame timing does not match its images."
        case .invalidRange: return "The selected GIF frame range is invalid."
        }
    }
}

struct GifTiming: Equatable, Sendable {
    let frameDelays: [Double]
    private let frameStarts: [Double]

    init(frameDelays: [Double], frameCount: Int) throws {
        guard frameCount > 0 else { throw GifTimingError.noFrames }
        guard frameDelays.count == frameCount else { throw GifTimingError.misalignedFrames }
        self.init(normalizedDelays: frameDelays.map { Self.decodedDelay(unclamped: $0) })
    }

    init(frameCount: Int, frameDelay: Double) throws {
        guard frameCount > 0 else { throw GifTimingError.noFrames }
        try self.init(frameDelays: Array(repeating: frameDelay, count: frameCount), frameCount: frameCount)
    }

    private init(normalizedDelays: [Double]) {
        frameDelays = normalizedDelays
        var starts = [0.0]
        starts.reserveCapacity(normalizedDelays.count + 1)
        for delay in normalizedDelays {
            starts.append(starts[starts.count - 1] + delay)
        }
        frameStarts = starts
    }

    static func decodedDelay(unclamped: Double?, clamped: Double? = nil, fallback: Double = 0.1) -> Double {
        let delay = unclamped ?? clamped ?? fallback
        return max(0.01, delay.isFinite ? delay : fallback)
    }

    var duration: Double { frameStarts[frameDelays.count] }

    func startTime(of frame: Int) -> Double {
        frameStarts[frame]
    }

    func duration(in range: ClosedRange<Int>) -> Double {
        frameStarts[range.upperBound + 1] - frameStarts[range.lowerBound]
    }

    func selecting(_ range: ClosedRange<Int>) throws -> GifTiming {
        guard range.lowerBound >= 0, range.upperBound < frameDelays.count else {
            throw GifTimingError.invalidRange
        }
        return GifTiming(normalizedDelays: Array(frameDelays[range]))
    }

    func scaled(by speed: Double) -> GifTiming {
        precondition(speed.isFinite && speed > 0, "GIF speed must be finite and positive.")
        return GifTiming(normalizedDelays: frameDelays.map { max(0.01, $0 / speed) })
    }
}

/// Start and hold on the edited clock, in GIF centiseconds. The source frame number stays
/// unchanged through merging, motion sampling and splitting holds at the GIF field limit.
struct GifSample: Equatable, Sendable {
    let sourceIndex: Int
    let start: Int
    var duration: Int

    static func schedule(delays: [Double], range: ClosedRange<Int>, speed: Double, finalHold: Int = 0) -> [GifSample] {
        precondition(finalHold >= 0, "The final frame hold must not be negative.")
        var end = 0.0
        var start = 0
        return range.map { index in
            end += max(2, delays[index] * 100 / speed)
            let boundary = Int(end.rounded())
            let hold = index == range.upperBound ? finalHold : 0
            defer { start = boundary }
            return GifSample(sourceIndex: index, start: start, duration: boundary - start + hold)
        }
    }

    static func index(at time: Int, in samples: [GifSample]) -> Int {
        var low = 0
        var high = samples.count - 1
        while low < high {
            let mid = (low + high + 1) / 2
            if samples[mid].start <= time { low = mid } else { high = mid - 1 }
        }
        return low
    }

    static func encoded(_ samples: [GifSample], rate: Int = 0) -> [GifSample] {
        var result: [GifSample] = []
        var kept = samples[0]
        func appendHold(until end: Int) {
            var start = kept.start
            while start < end {
                let duration = min(Int(UInt16.max), end - start)
                result.append(GifSample(sourceIndex: kept.sourceIndex, start: start, duration: duration))
                start += duration
            }
        }
        for i in samples.indices.dropFirst() {
            let sample = samples[i]
            // Preserve both endpoints and pauses. Skipped time belongs to the previous image.
            if rate > 0, i < samples.count - 1, sample.duration * rate < 100,
               kept.start * rate / 100 == sample.start * rate / 100 { continue }
            appendHold(until: sample.start)
            kept = sample
        }
        appendHold(until: kept.start + kept.duration)
        return result
    }
}

enum GifFitPriority: String, CaseIterable, Sendable {
    case sharpText = "Sharp text"
    case smoothMotion = "Smooth motion"
}

struct GifFitLimit: Equatable, Sendable {
    let bytes: Int
    let priority: GifFitPriority

    /// Parse decimal units as digits rather than rounding a floating-point byte limit.
    static func parse(_ value: String, megabytes: Bool, locale: Locale = .current) -> Int? {
        let text = value.trimmingCharacters(in: .whitespacesAndNewlines)
        let parts = text.components(separatedBy: locale.decimalSeparator ?? ".")
        guard parts.count <= 2, parts.allSatisfy({ $0.allSatisfy(\.isNumber) }) else { return nil }
        let places = megabytes ? 6 : 3
        let fraction = parts.count == 2 ? parts[1] : ""
        guard fraction.dropFirst(places).allSatisfy({ $0.wholeNumberValue == 0 }) else { return nil }
        let digits = parts[0] + String(fraction.prefix(places)) + String(repeating: "0", count: max(0, places - fraction.count))
        var bytes = 0
        for character in digits {
            guard let digit = character.wholeNumberValue, (0...9).contains(digit),
                  bytes <= (Int.max - digit) / 10 else { return nil }
            bytes = bytes * 10 + digit
        }
        return bytes > 0 ? bytes : nil
    }
}
