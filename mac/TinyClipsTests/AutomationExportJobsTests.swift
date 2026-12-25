import XCTest
@testable import TinyClips

@MainActor
final class AutomationExportJobsTests: XCTestCase {
    private static var repoRoot: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
    }

    private func jobID(_ status: [String: Any]) throws -> String {
        try XCTUnwrap(status["jobId"] as? String)
    }

    func testAJobReportsProgressAndEndsWithTheExportResult() async throws {
        let jobs = AutomationExportJobs()
        var finish: CheckedContinuation<Void, Never>?
        let id = try jobID(jobs.start(projectID: "project", outputPath: "/Movies/out.mp4") { progress in
            progress(0.5)
            progress(0.25)
            await withCheckedContinuation { finish = $0 }
            return ["path": "/Movies/out.mp4"]
        })
        while finish == nil { await Task.yield() }
        // Progress can arrive from any thread, so it reaches the job on a later main-actor turn.
        for _ in 0..<100 { await Task.yield() }

        let running = try jobs.status(jobID: id)
        XCTAssertEqual(running["state"] as? String, "running")
        XCTAssertEqual(running["progress"] as? Double, 0.5)
        XCTAssertNil(running["result"])

        finish?.resume()
        try await jobs.waitUntilFinished(jobID: id)
        let done = try jobs.status(jobID: id)
        XCTAssertEqual(done["state"] as? String, "succeeded")
        XCTAssertEqual(done["progress"] as? Double, 1)
        XCTAssertEqual((done["result"] as? [String: Any])?["path"] as? String, "/Movies/out.mp4")
    }

    func testCancelStopsTheRenderAndAFinishedJobIsReturnedUnchanged() async throws {
        let jobs = AutomationExportJobs()
        let id = try jobID(jobs.start(projectID: "project", outputPath: "/Movies/out.mp4") { _ in
            try await Task.sleep(nanoseconds: 60_000_000_000)
            return [:]
        })

        let cancelling = try jobs.cancel(jobID: id)
        XCTAssertEqual(cancelling["cancelRequested"] as? Bool, true)
        try await jobs.waitUntilFinished(jobID: id)
        XCTAssertEqual(try jobs.status(jobID: id)["state"] as? String, "cancelled")
        XCTAssertEqual(try jobs.cancel(jobID: id)["state"] as? String, "cancelled")
    }

    func testLateCancellationCannotPublishAnAlreadyRenderedMovie() async throws {
        let jobs = AutomationExportJobs()
        var rendered: CheckedContinuation<Void, Never>?
        var published = false
        let id = try jobID(jobs.start(projectID: "project", outputPath: "/Movies/out.mp4", publish: {
            published = true
        }) { _ in
            await withCheckedContinuation { rendered = $0 }
            return ["path": "/Movies/out.mp4"]
        })
        while rendered == nil { await Task.yield() }
        rendered?.resume()
        _ = try jobs.cancel(jobID: id)
        try await jobs.waitUntilFinished(jobID: id)
        XCTAssertFalse(published)
        XCTAssertEqual(try jobs.status(jobID: id)["state"] as? String, "cancelled")
    }

    func testShutdownStopsAdmissionAndDrainsCleanup() async throws {
        let jobs = AutomationExportJobs()
        var cleanup: CheckedContinuation<Void, Never>?
        var cleaned = false
        let id = try jobID(jobs.start(projectID: "project", outputPath: "/Movies/out.mp4") { _ in
            defer { cleaned = true }
            await withCheckedContinuation { cleanup = $0 }
            try Task.checkCancellation()
            return [:]
        })
        while cleanup == nil { await Task.yield() }
        let drain = try XCTUnwrap(jobs.shutdown())
        XCTAssertTrue(drain.isCancelled)
        XCTAssertFalse(cleaned)
        XCTAssertEqual(try jobs.status(jobID: id)["state"] as? String, "running")
        cleanup?.resume()
        await drain.value
        XCTAssertTrue(cleaned)
        XCTAssertEqual(try jobs.status(jobID: id)["state"] as? String, "cancelled")
        XCTAssertNil(jobs.shutdown())
        XCTAssertThrowsError(try jobs.start(projectID: "project", outputPath: "/Movies/next.mp4") { _ in [:] }) {
            XCTAssertEqual(($0 as? AutomationError)?.code, .busy)
        }
    }

    func testOneJobRunsAtATimeAndAFailureKeepsItsErrorCode() async throws {
        let jobs = AutomationExportJobs()
        var release: CheckedContinuation<Void, Never>?
        let id = try jobID(jobs.start(projectID: "project", outputPath: "/Movies/a.mp4") { _ in
            await withCheckedContinuation { release = $0 }
            throw AutomationError(.conflict, "Captions need review.")
        })

        XCTAssertThrowsError(try jobs.start(projectID: "project", outputPath: "/Movies/b.mp4") { _ in [:] }) {
            XCTAssertEqual(($0 as? AutomationError)?.code, .busy)
        }

        while release == nil { await Task.yield() }
        release?.resume()
        try await jobs.waitUntilFinished(jobID: id)
        let failed = try jobs.status(jobID: id)
        XCTAssertEqual(failed["state"] as? String, "failed")
        XCTAssertEqual((failed["error"] as? [String: Any])?["code"] as? String, "conflict")
    }

    func testOnlyTheNewestFinishedJobsAreKeptAndUnknownJobsAreNotFound() async throws {
        let jobs = AutomationExportJobs()
        var ids: [String] = []
        for index in 0...(AutomationExportJobs.retainedFinishedJobs + 1) {
            let id = try jobID(jobs.start(projectID: "project", outputPath: "/Movies/\(index).mp4") { _ in [:] })
            try await jobs.waitUntilFinished(jobID: id)
            ids.append(id)
        }

        XCTAssertThrowsError(try jobs.status(jobID: ids[0])) {
            XCTAssertEqual(($0 as? AutomationError)?.code, .notFound)
        }
        XCTAssertEqual(try jobs.status(jobID: ids[2])["state"] as? String, "succeeded")
    }

    func testJobStatesFollowTheContractLifecycle() throws {
        let contract = try AutomationContract.load(from: Self.repoRoot.appendingPathComponent("shared/automation/commands.json"))
        let lifecycle = try XCTUnwrap(contract.lifecycles?["studioExport"])
        XCTAssertEqual(Set(lifecycle.states), Set(AutomationExportJobState.allCases.map(\.rawValue)))
        XCTAssertEqual(Set(lifecycle.terminal ?? []), Set(AutomationExportJobState.allCases.filter { $0 != .running }.map(\.rawValue)))

        for transition in lifecycle.transitions where transition.event != nil {
            for from in transition.from {
                let source = try XCTUnwrap(AutomationExportJobState(rawValue: from))
                let target = try XCTUnwrap(AutomationExportJobState(rawValue: try XCTUnwrap(transition.to.first)))
                XCTAssertEqual(AutomationExportJobState.next(from: source, to: target), target)
            }
        }
        for terminal in lifecycle.terminal ?? [] {
            let source = try XCTUnwrap(AutomationExportJobState(rawValue: terminal))
            for target in AutomationExportJobState.allCases {
                XCTAssertNil(AutomationExportJobState.next(from: source, to: target))
            }
        }
    }
}
