import XCTest
@testable import TinyClips

final class RecordingLifecycleTests: XCTestCase {
    private static var repoRoot: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
    }

    private func contractLifecycle(_ name: String) throws -> AutomationContract.Lifecycle {
        let contract = try AutomationContract.load(from: Self.repoRoot.appendingPathComponent("shared/automation/commands.json"))
        return try XCTUnwrap(contract.lifecycles?[name], "commands.json has no \(name) lifecycle")
    }

    /// The native moves behind each contract command and event. A start ends in the countdown or
    /// the recording, whichever the countdown setting leads to.
    private func nativeMoves(for transition: AutomationContract.Lifecycle.Transition, from: String) -> [[RecordingTrigger]] {
        switch (transition.command, transition.event) {
        case ("recording.startVideo"?, _), ("recording.startGif"?, _), ("studio.timeline.record"?, _), ("studio.plan.segment.record"?, _):
            return [[.prepare, .beginCountdown], [.prepare, .start]]
        case ("recording.togglePause"?, _):
            return from == "recording" ? [[.pause]] : [[.resume]]
        case ("recording.stop"?, _): return [[.stop]]
        case ("recording.restart"?, _): return [[.restart, .start]]
        case ("recording.discard"?, _): return [[.abandon]]
        case (_, "countdownElapsed"?): return [[.start]]
        case (_, "stoppedByItself"?): return [[.stop]]
        case (_, "saved"?): return [[.finish]]
        case (_, "failed"?): return [[.abandon]]
        default:
            XCTFail("No native move for \(transition.command ?? transition.event ?? "?")")
            return []
        }
    }

    func testEveryContractTransitionIsANativeMoveThatEndsInTheStatesTheContractNames() throws {
        let lifecycle = try contractLifecycle("recording")
        XCTAssertEqual(Set(lifecycle.states), Set(RecordingPhase.allCases.map(\.contractState)))
        XCTAssertEqual(lifecycle.initial, RecordingLifecycle().phase.contractState)

        for transition in lifecycle.transitions {
            for from in transition.from {
                // A start needs idle with nothing else in progress: the native idle phase, not starting.
                let phases = RecordingPhase.allCases.filter {
                    $0.contractState == from && (transition.command == nil || $0 != .starting)
                }
                for phase in phases {
                    let reached = nativeMoves(for: transition, from: from).map { moves in
                        moves.reduce(Optional(phase)) { current, trigger in
                            current.flatMap { RecordingLifecycle.next(from: $0, on: trigger) }
                        }
                    }
                    let name = transition.command ?? transition.event ?? "?"
                    XCTAssertFalse(reached.contains(nil), "\(name) cannot move a take from \(phase)")
                    XCTAssertEqual(Set(reached.compactMap { $0?.contractState }), Set(transition.to), name)
                }
            }
        }
    }

    func testCommandsThatActOnATakeAreAcceptedOnlyInTheStatesTheContractAllows() throws {
        let transitions = try contractLifecycle("recording").transitions
        let cases: [(RecordingTrigger, String, String?)] = [
            (.pause, "recording.togglePause", "recording"),
            (.resume, "recording.togglePause", "paused"),
            (.stop, "recording.stop", nil),
            (.restart, "recording.restart", nil),
        ]
        for (trigger, command, onlyFrom) in cases {
            let allowed = Set(transitions.filter { $0.command == command }.flatMap(\.from).filter { onlyFrom == nil || $0 == onlyFrom })
            let accepted = Set(RecordingPhase.allCases.filter { RecordingLifecycle.next(from: $0, on: trigger) != nil }.map(\.contractState))
            XCTAssertEqual(accepted, allowed, "\(trigger)")
        }
    }

    func testStopDuringCountdownPauseWhileFinalizingAndASecondStopAreRejected() {
        var lifecycle = RecordingLifecycle()
        XCTAssertTrue(lifecycle.apply(.prepare))
        XCTAssertTrue(lifecycle.apply(.beginCountdown))
        XCTAssertFalse(lifecycle.apply(.stop))
        XCTAssertEqual(lifecycle.phase, .countdown)

        XCTAssertTrue(lifecycle.apply(.start, sessionID: 7))
        XCTAssertTrue(lifecycle.apply(.stop))
        XCTAssertFalse(lifecycle.apply(.stop))
        XCTAssertFalse(lifecycle.apply(.pause))
        XCTAssertFalse(lifecycle.apply(.prepare))
        XCTAssertEqual(lifecycle.phase, .finalizing)
    }

    func testSessionFollowsTheTakeFromStartThroughFinalizing() {
        var lifecycle = RecordingLifecycle()
        lifecycle.apply(.prepare)
        XCTAssertNil(lifecycle.activeSessionID)

        lifecycle.apply(.start, sessionID: 4)
        lifecycle.apply(.pause)
        lifecycle.apply(.resume)
        XCTAssertEqual(lifecycle.activeSessionID, 4)
        XCTAssertNil(lifecycle.finalizingSessionID)

        lifecycle.apply(.stop)
        XCTAssertNil(lifecycle.activeSessionID)
        XCTAssertEqual(lifecycle.finalizingSessionID, 4)
        XCTAssertFalse(lifecycle.isRecorderRunning)

        lifecycle.apply(.finish)
        XCTAssertEqual(lifecycle, RecordingLifecycle())
    }

    func testRestartDropsTheOldSessionUntilTheNewRecorderStarts() {
        var lifecycle = RecordingLifecycle()
        lifecycle.apply(.prepare)
        lifecycle.apply(.start, sessionID: 1)
        lifecycle.apply(.restart)
        XCTAssertEqual(lifecycle.phase, .starting)
        XCTAssertNil(lifecycle.sessionID)

        lifecycle.apply(.start, sessionID: 2)
        XCTAssertEqual(lifecycle.activeSessionID, 2)
        XCTAssertTrue(lifecycle.apply(.abandon))
        XCTAssertTrue(lifecycle.apply(.abandon))
        XCTAssertEqual(lifecycle, RecordingLifecycle())
    }
}
