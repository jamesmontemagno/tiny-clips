import Foundation

/// The app-level phase of one video or GIF take. It changes only through
/// `RecordingLifecycle`, which rejects moves the take cannot make.
enum RecordingPhase: String, CaseIterable, Equatable {
    /// No take.
    case idle
    /// A take was asked for and its recorder is starting. Agents see idle and busy.
    case starting
    /// The countdown before the recorder starts.
    case countdown
    /// The recorder is running.
    case recording
    /// The recorder is running and paused.
    case paused
    /// The take stopped and is being finalized and saved. Agents see processing.
    case finalizing

    /// The `recording.status` state an agent sees for this phase.
    var contractState: String {
        switch self {
        case .countdown: return "countdown"
        case .recording: return "recording"
        case .paused: return "paused"
        case .finalizing: return "processing"
        case .idle, .starting: return "idle"
        }
    }
}

/// What moves a take from one `RecordingPhase` to the next.
enum RecordingTrigger: String, CaseIterable {
    /// A take was asked for: idle to starting.
    case prepare
    /// The countdown began: starting to countdown.
    case beginCountdown
    /// Setup owns a session, with any countdown now over.
    case reserve
    /// The recorder finished starting.
    case start
    /// A recorder callback ended the session during setup.
    case endSetup
    /// Recording to paused.
    case pause
    /// Paused to recording.
    case resume
    /// Stop, a limit, or the recorder stopping by itself: recording or paused to finalizing.
    case stop
    /// The take was thrown away to record it again: recording or paused to starting.
    case restart
    /// The take was saved or handed off: finalizing to idle.
    case finish
    /// Discard, cancel, or failure from any phase: back to idle. Idle stays idle.
    case abandon
}

/// The one owner of the app's recording phase and the session of the take in it. A move the
/// take cannot make leaves it unchanged and returns false, so callers guard on the result
/// instead of combining recorder flags.
struct RecordingLifecycle: Equatable {
    private(set) var phase: RecordingPhase = .idle
    /// The session reserved for setup, until that take is finished or abandoned.
    private(set) var sessionID: UInt64?

    /// True while a recorder is running, paused or not.
    var isRecorderRunning: Bool { phase == .recording || phase == .paused }

    /// Setup callbacks belong to this session too, but only a running recorder accepts controls.
    var activeSessionID: UInt64? { phase == .starting || isRecorderRunning ? sessionID : nil }

    /// The session being finalized after Stop.
    var finalizingSessionID: UInt64? { phase == .finalizing ? sessionID : nil }

    /// The phase a trigger leads to, or nil if the take cannot make that move.
    static func next(from phase: RecordingPhase, on trigger: RecordingTrigger) -> RecordingPhase? {
        switch (phase, trigger) {
        case (.idle, .prepare): return .starting
        case (.starting, .beginCountdown): return .countdown
        case (.starting, .reserve), (.countdown, .reserve): return .starting
        case (.starting, .start): return .recording
        case (.starting, .endSetup): return .finalizing
        case (.recording, .pause): return .paused
        case (.paused, .resume): return .recording
        case (.recording, .stop), (.paused, .stop): return .finalizing
        case (.recording, .restart), (.paused, .restart): return .starting
        case (.finalizing, .finish): return .idle
        case (_, .abandon): return .idle
        default: return nil
        }
    }

    func canApply(_ trigger: RecordingTrigger) -> Bool {
        Self.next(from: phase, on: trigger) != nil
    }

    /// Only the session that reserved setup can publish its successful start.
    @discardableResult
    mutating func apply(_ trigger: RecordingTrigger, sessionID id: UInt64? = nil) -> Bool {
        guard let next = Self.next(from: phase, on: trigger) else { return false }
        if trigger == .reserve && (sessionID != nil || id == nil) { return false }
        if trigger == .start && (sessionID == nil || sessionID != id) { return false }
        phase = next
        if next == .idle || next == .starting {
            sessionID = trigger == .reserve ? id : nil
        }
        return true
    }
}
