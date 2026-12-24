import Foundation

/// Where a `studio.export.start` job is, as `studio.export.status` reports it.
enum AutomationExportJobState: String, CaseIterable {
    case running, succeeded, failed, cancelled

    /// The terminal state a running job moves to, or nil if the job cannot move.
    static func next(from state: Self, to target: Self) -> Self? {
        state == .running && target != .running ? target : nil
    }
}

/// The agent's Studio export jobs. A job runs in the background from `start` until its render
/// returns, fails, or stops after `cancel`. Only a running job changes, and only once, to a
/// terminal state. One job runs at a time, and the newest finished jobs are kept for status
/// until the app quits.
@MainActor
final class AutomationExportJobs {
    /// Reports render progress from 0 to 1, from any thread.
    typealias Progress = @Sendable (Double) -> Void
    typealias Render = @MainActor (_ progress: @escaping Progress) async throws -> [String: Any]
    typealias Publish = @MainActor () throws -> Void

    /// How many finished jobs are kept for status.
    static let retainedFinishedJobs = 20

    private final class Job {
        let id: String
        let projectID: String
        let outputPath: String
        var state = AutomationExportJobState.running
        var progress = 0.0
        var cancelRequested = false
        var result: [String: Any]?
        var error: AutomationError?
        var task: Task<Void, Never>?

        init(id: String, projectID: String, outputPath: String) {
            self.id = id
            self.projectID = projectID
            self.outputPath = outputPath
        }

        var json: [String: Any] {
            var json: [String: Any] = [
                "jobId": id,
                "projectId": projectID,
                "outputPath": outputPath,
                "state": state.rawValue,
                "progress": (progress * 10_000).rounded() / 10_000,
                "cancelRequested": cancelRequested,
            ]
            if let result { json["result"] = result }
            if let error { json["error"] = ["code": error.code.rawValue, "message": error.message] }
            return json
        }
    }

    private var jobs: [Job] = []
    private var shuttingDown = false

    /// True while a job is running, so `start` would return busy.
    var hasRunningJob: Bool { jobs.contains { $0.state == .running } }

    /// Starts `render` as a new job and returns its status. The render reports progress,
    /// honors task cancellation, and returns the result `studio.export` would.
    func start(projectID: String, outputPath: String, publish: @escaping Publish = {},
               render: @escaping Render) throws -> [String: Any] {
        guard !shuttingDown else { throw AutomationError(.busy, "Tiny Clips is quitting.") }
        guard !hasRunningJob else {
            throw AutomationError(.busy, "Another Studio export job is running. Wait for it with studio.export.status, or cancel it.")
        }
        let id = "export-" + UUID().uuidString.replacingOccurrences(of: "-", with: "").prefix(12).lowercased()
        let job = Job(id: id, projectID: projectID, outputPath: outputPath)
        jobs.append(job)
        let finished = jobs.filter { $0.state != .running }
        let evicted = Set(finished.prefix(max(0, finished.count - Self.retainedFinishedJobs)).map(\.id))
        jobs.removeAll { evicted.contains($0.id) }

        let progress: Progress = { [weak self] value in
            Task { @MainActor in self?.report(value, jobID: id) }
        }
        job.task = Task { @MainActor [weak self] in
            do {
                try Task.checkCancellation()
                let result = try await render(progress)
                // No suspension between the last cancellation check, publication and success.
                try Task.checkCancellation()
                try publish()
                self?.finish(job, .succeeded, result: result, error: nil)
            } catch {
                if job.cancelRequested {
                    // A render that stops after Cancel was asked for ended because of it.
                    self?.finish(job, .cancelled, result: nil, error: nil)
                } else {
                    let failure = error as? AutomationError
                        ?? AutomationError(.internal, "Studio export failed: \(error.localizedDescription)")
                    self?.finish(job, .failed, result: nil, error: failure)
                }
            }
        }
        return job.json
    }

    func status(jobID: String) throws -> [String: Any] {
        try job(jobID).json
    }

    /// Asks a running job to stop and returns its status, which stays running until the render
    /// stops. A job that already finished is returned unchanged.
    func cancel(jobID: String) throws -> [String: Any] {
        let job = try job(jobID)
        guard job.state == .running else { return job.json }
        requestCancellation(job)
        return job.json
    }

    private func requestCancellation(_ job: Job) {
        job.cancelRequested = true
        job.task?.cancel()
    }

    /// Stop admission synchronously. Quit waits for the renderer to release its staging files.
    func shutdown() -> Task<Void, Never>? {
        shuttingDown = true
        guard let running = jobs.first(where: { $0.state == .running }) else { return nil }
        requestCancellation(running)
        return running.task
    }

    /// Waits until the job has reached a terminal state.
    func waitUntilFinished(jobID: String) async throws {
        let task = try job(jobID).task
        await task?.value
    }

    private func report(_ value: Double, jobID: String) {
        guard let job = jobs.first(where: { $0.id == jobID }), job.state == .running, value.isFinite else { return }
        job.progress = min(1, max(job.progress, value))
    }

    private func finish(_ job: Job, _ target: AutomationExportJobState, result: [String: Any]?, error: AutomationError?) {
        guard let next = AutomationExportJobState.next(from: job.state, to: target) else { return }
        job.state = next
        job.result = result
        job.error = error
        if next == .succeeded { job.progress = 1 }
    }

    private func job(_ id: String) throws -> Job {
        guard let job = jobs.first(where: { $0.id == id }) else {
            throw AutomationError(.notFound, "No Studio export job \(id). Jobs last until Tiny Clips quits.")
        }
        return job
    }
}
