import Foundation

/// How long a GIF take may run. Manual runs until Stop or the capacity limit.
enum GifTakeDuration: String, CaseIterable, Identifiable, Sendable {
    case manual
    case fiveSeconds
    case tenSeconds

    var id: String { rawValue }

    var seconds: TimeInterval? {
        switch self {
        case .manual: return nil
        case .fiveSeconds: return 5
        case .tenSeconds: return 10
        }
    }
}

/// Why a GIF take ended without Stop being pressed.
enum GifLimitReason: Equatable, Sendable {
    /// The chosen 5 s or 10 s preset elapsed.
    case duration
    /// Manual reached its frame or memory capacity.
    case capacity
}

enum GifTakeError: LocalizedError {
    case capacity(String)

    var errorDescription: String? {
        switch self {
        case .capacity(let message): return message
        }
    }
}

/// How many native frames a GIF take may retain: at most 900, and at most one sixteenth of
/// physical memory capped at 1 GiB. This bounds retained frame data, not peak memory.
struct GifCapacity: Equatable, Sendable {
    static let maxFrames = 900
    static let maxByteBudget: Int64 = 1 << 30

    let slots: Int
    let framesPerSecond: Double
    let bytesPerFrame: Int64
    let byteBudget: Int64

    /// The Manual deadline: every slot at the capture cadence.
    var manualLimitSeconds: TimeInterval { Double(slots) / framesPerSecond }

    static func byteBudget(physicalMemory: UInt64) -> Int64 {
        Int64(min(physicalMemory / 16, UInt64(maxByteBudget)))
    }

    /// Bytes a converted BGRA frame keeps, with rows padded to 64 bytes as Core Image allocates them.
    static func estimatedBytesPerFrame(pixelWidth: Int, pixelHeight: Int) -> Int64 {
        guard pixelWidth > 0, pixelHeight > 0 else { return 0 }
        let rowBytes = (Int64(pixelWidth) * 4 + 63) / 64 * 64
        return rowBytes * Int64(pixelHeight)
    }

    static func calculate(
        pixelWidth: Int,
        pixelHeight: Int,
        framesPerSecond: Double,
        physicalMemory: UInt64 = ProcessInfo.processInfo.physicalMemory
    ) -> GifCapacity {
        calculate(
            bytesPerFrame: estimatedBytesPerFrame(pixelWidth: pixelWidth, pixelHeight: pixelHeight),
            framesPerSecond: framesPerSecond,
            physicalMemory: physicalMemory
        )
    }

    static func calculate(bytesPerFrame: Int64, framesPerSecond: Double, physicalMemory: UInt64) -> GifCapacity {
        precondition(framesPerSecond.isFinite && framesPerSecond > 0, "GIF frame rate must be positive.")
        let budget = byteBudget(physicalMemory: physicalMemory)
        let slots = bytesPerFrame > 0 ? Int(min(Int64(maxFrames), budget / bytesPerFrame)) : 0
        return GifCapacity(slots: slots, framesPerSecond: framesPerSecond, bytesPerFrame: max(0, bytesPerFrame), byteBudget: budget)
    }

    /// The whole frames per second ScreenCaptureKit is asked for (`CMTimeScale` truncates).
    static func captureFramesPerSecond(for setting: Double) -> Double {
        Double(max(1, Int(setting.isFinite ? setting : 10)))
    }

    /// Whole cadence slots a duration needs, rounded up.
    func slots(for seconds: TimeInterval) -> Int {
        Int((seconds * framesPerSecond - 1e-9).rounded(.up))
    }

    var canRecord: Bool { slots > 0 }

    func fits(_ duration: GifTakeDuration) -> Bool {
        guard canRecord else { return false }
        guard let seconds = duration.seconds else { return true }
        return slots(for: seconds) <= slots
    }

    /// The take's end and frame cap, or nil when it does not fit.
    func plan(for duration: GifTakeDuration) -> GifTakePlan? {
        guard fits(duration) else { return nil }
        if let seconds = duration.seconds {
            return GifTakePlan(duration: duration, limitSeconds: seconds, maxFrames: slots(for: seconds), framesPerSecond: framesPerSecond, byteBudget: byteBudget)
        }
        return GifTakePlan(duration: duration, limitSeconds: manualLimitSeconds, maxFrames: slots, framesPerSecond: framesPerSecond, byteBudget: byteBudget)
    }

    /// "Manual · up to 12.9 s".
    var manualLabel: String {
        canRecord ? "Manual · up to \(GifTakeText.seconds(manualLimitSeconds))" : "Manual"
    }

    /// Why a duration can't be chosen, or nil when it can.
    func unavailableReason(for duration: GifTakeDuration) -> String? {
        guard canRecord else {
            return "This area is too large for even one GIF frame. Select a smaller region or window."
        }
        guard !fits(duration), let seconds = duration.seconds else { return nil }
        return "Up to \(GifTakeText.seconds(manualLimitSeconds)) at \(GifTakeText.fps(framesPerSecond)). "
            + "For \(GifTakeText.seconds(seconds)), select a smaller region or lower the GIF frame rate."
    }
}

/// A take's snapshot: where it ends, how many frames it keeps and its byte allowance.
struct GifTakePlan: Equatable, Sendable {
    let duration: GifTakeDuration
    let limitSeconds: TimeInterval
    let maxFrames: Int
    let framesPerSecond: Double
    let byteBudget: Int64

    var isPreset: Bool { duration != .manual }
}

enum GifTakeText {
    private static func format(_ value: Double, minimumFractionDigits: Int, maximumFractionDigits: Int) -> String {
        let formatter = NumberFormatter()
        formatter.numberStyle = .decimal
        formatter.usesGroupingSeparator = false
        formatter.minimumFractionDigits = minimumFractionDigits
        formatter.maximumFractionDigits = maximumFractionDigits
        // Callers round to tenths first; this only renders them.
        formatter.roundingMode = .halfEven
        return formatter.string(from: NSNumber(value: value)) ?? String(value)
    }

    private static func floorTenths(_ seconds: Double) -> Double {
        ((max(0, seconds) * 10 + 1e-6).rounded(.down)) / 10
    }

    /// Tenths, rounded down so capacity is never overstated: 12.9 s, 90 s.
    static func seconds(_ seconds: TimeInterval) -> String {
        format(floorTenths(seconds), minimumFractionDigits: 0, maximumFractionDigits: 1) + " s"
    }

    static func fps(_ fps: Double) -> String {
        format(fps, minimumFractionDigits: 0, maximumFractionDigits: 1) + " fps"
    }

    /// Time left, rounded up so it never reads 0 while recording. Whole seconds, or tenths when
    /// the whole limit is under a second.
    static func remaining(_ remaining: TimeInterval, limit: TimeInterval) -> String {
        let seconds = max(0, remaining)
        if limit < 1 {
            let tenths = (seconds * 10 - 1e-6).rounded(.up) / 10
            return format(max(0, tenths), minimumFractionDigits: 1, maximumFractionDigits: 1) + " s"
        }
        return format(max(0, (seconds - 1e-6).rounded(.up)), minimumFractionDigits: 0, maximumFractionDigits: 0) + " s"
    }

    static func remainingLabel(_ remainingSeconds: TimeInterval, plan: GifTakePlan) -> String {
        let text = remaining(remainingSeconds, limit: plan.limitSeconds)
        return plan.isPreset ? "\(text) left" : "\(text) to limit"
    }

    static func finishingTitle(reason: GifLimitReason?, duration: GifTakeDuration) -> String {
        switch reason {
        case .duration:
            if let seconds = duration.seconds { return "\(Self.seconds(seconds)) complete" }
            return "Processing…"
        case .capacity:
            return "GIF limit reached"
        case nil:
            return "Processing…"
        }
    }

    /// "5 seconds", for VoiceOver, which would otherwise read "5 s".
    static func spokenSeconds(_ seconds: TimeInterval) -> String {
        let tenths = floorTenths(seconds)
        return format(tenths, minimumFractionDigits: 0, maximumFractionDigits: 1) + (tenths == 1 ? " second" : " seconds")
    }

    static func finishingAnnouncement(reason: GifLimitReason, duration: GifTakeDuration) -> String {
        if reason == .duration, let seconds = duration.seconds {
            return "\(spokenSeconds(seconds)) complete. Finishing GIF."
        }
        return "GIF limit reached. Finishing GIF."
    }
}

enum GifFrameDecision: Equatable {
    case reject
    /// Keep the frame, starting at this active time.
    case accept(TimeInterval)
    /// The take is over; the boundary is where its last frame ends.
    case limitReached(GifLimitReason, boundary: TimeInterval)
}

/// Admits at most one native frame per cadence slot, strictly before the take's end, within its
/// frame and byte allowance. Frames are stamped on the cadence when they arrive near it, and with
/// their own active time when late, so missed frames never stretch playback.
struct GifFrameGate {
    let plan: GifTakePlan
    private let interval: Double
    private var bytesUsed: Int64 = 0
    private(set) var count = 0
    private(set) var isClosed = false
    private(set) var lastStamp: TimeInterval = 0

    init(plan: GifTakePlan) {
        self.plan = plan
        interval = 1 / plan.framesPerSecond
    }

    /// Decides whether a frame arriving at `t` gets the next slot, without taking it. `.accept`
    /// carries the stamp to pass to `commit` once the frame is converted; nothing is consumed if
    /// conversion fails.
    mutating func propose(activeTime t: TimeInterval) -> GifFrameDecision {
        guard !isClosed else { return .reject }

        if t >= plan.limitSeconds {
            // A late deadline: finish at the planned end, never past it.
            isClosed = true
            return .limitReached(plan.isPreset ? .duration : .capacity, boundary: plan.limitSeconds)
        }

        let due = Double(count) * interval
        if count > 0, t < due - interval / 2 || t - lastStamp < interval / 2 {
            return .reject
        }
        return .accept(count == 0 ? 0 : (t < due + interval / 2 ? max(due, lastStamp) : t))
    }

    /// Takes the proposed slot with the frame's actual retained size. When the bytes don't fit,
    /// the take ends at `t`, holding the last kept frame.
    mutating func commit(stamp: TimeInterval, activeTime t: TimeInterval, frameBytes: Int64) -> GifFrameDecision {
        guard !isClosed else { return .reject }

        if frameBytes > plan.byteBudget - bytesUsed {
            isClosed = true
            return .limitReached(.capacity, boundary: max(t, lastStamp))
        }

        lastStamp = stamp
        bytesUsed += frameBytes
        count += 1
        if count >= plan.maxFrames {
            // The last slot is in; the take still ends at its planned time.
            isClosed = true
        }
        return .accept(stamp)
    }

    /// `propose` then `commit` for a frame whose size is known up front.
    mutating func offer(activeTime t: TimeInterval, frameBytes: Int64) -> GifFrameDecision {
        let proposed = propose(activeTime: t)
        guard case .accept(let stamp) = proposed else { return proposed }
        return commit(stamp: stamp, activeTime: t, frameBytes: frameBytes)
    }
}

/// Turns active frame start times and the frozen stop boundary into GIF delays. Cumulative
/// boundaries are rounded to centiseconds and then differenced, so many short frames add up to
/// the real duration. Frames shorter than the minimum delay are folded into the one before.
enum GifFrameTiming {
    struct Frame: Equatable {
        let sourceIndex: Int
        let delayCentiseconds: Int
    }

    /// Browsers play 0 and 1 cs GIF delays as 10 cs, so nothing shorter than 2 cs is written.
    static let minimumCentiseconds = 2

    static func delays(starts: [TimeInterval], boundary: TimeInterval, minimumCentiseconds: Int = GifFrameTiming.minimumCentiseconds) -> [Frame] {
        guard !starts.isEmpty else { return [] }

        func centiseconds(_ time: TimeInterval) -> Int {
            Int((time * 100).rounded(.toNearestOrAwayFromZero))
        }

        let end = centiseconds(boundary)
        var kept: [(index: Int, start: Int)] = [(0, 0)]
        for index in starts.indices.dropFirst() {
            let start = centiseconds(starts[index])
            if start >= end { break }
            if start - kept[kept.count - 1].start >= minimumCentiseconds {
                kept.append((index, start))
            }
        }

        if kept.count > 1, end - kept[kept.count - 1].start < minimumCentiseconds {
            kept.removeLast()
        }

        return kept.enumerated().map { position, frame in
            let next = position + 1 < kept.count ? kept[position + 1].start : end
            return Frame(sourceIndex: frame.index, delayCentiseconds: max(minimumCentiseconds, next - frame.start))
        }
    }
}
