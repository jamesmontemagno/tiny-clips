import AppKit
import AVFoundation

/// One camera-only take for a plan segment: confirm the devices, open the recording panel, count down over
/// the live preview if the user's recording countdown is on, record, then stop or discard. Only the plan's
/// guided recording starts it.
@MainActor
final class CameraTakeSession {
    private enum SetupOutcome {
        case record(CameraTakeSetupChoice)
        case cancel
    }

    private enum RecordingOutcome {
        case stop
        case restart
        case discard
        case failed(Error)
    }

    /// Where the user last dragged the panels, kept for the rest of the app session like the other
    /// recording panels. Default placement and making room for the teleprompter are not kept.
    private static var setupPanelPosition: FloatingPanelPosition?
    private static var stopPanelPosition: FloatingPanelPosition?

    private let request: StudioSegmentRecordingRequest
    private let transcript: String?
    private var isAborted = false
    private var failure: Error?
    private var activeTakeID: UUID?
    /// What the plan says about the microphone. The toggle is only remembered when it says nothing.
    private var planRecordsMicrophone: Bool?

    private var setupPanel: CameraTakeSetupPanel?
    private var stopPanel: CameraTakeStopPanel?
    /// The same teleprompter as a screen recording, shown while preparing and recording the take.
    private var teleprompterPanel: TeleprompterPanel?

    private var pendingSetup: CheckedContinuation<SetupOutcome, Never>?
    private var pendingRecording: CheckedContinuation<RecordingOutcome, Never>?
    /// How the current attempt ended before anything waited on it: while the camera started or counted down.
    private var earlyOutcome: RecordingOutcome?
    private var countdownTask: Task<Bool, Never>?

    init(request: StudioSegmentRecordingRequest) {
        self.request = request
        let settings = CaptureSettings.shared
        transcript = RecordingTeleprompter.transcript(
            script: request.script,
            globalEnabled: settings.teleprompterEnabled,
            saved: settings.teleprompterTranscript
        )
    }

    /// The finished .mp4, or nil when the take was cancelled or discarded. The caller owns the file.
    func run() async throws -> URL? {
        defer { dismissTeleprompter() }
        return try await withTaskCancellationHandler {
            try await recordTake()
        } onCancel: { [weak self] in
            Task { @MainActor in
                self?.abort()
            }
        }
    }

    private func recordTake() async throws -> URL? {
        let setup = await askForSetup()
        await dismissSetupPanel()
        guard case .record(let choice) = setup, !isAborted else {
            dismissTeleprompter()
            return nil
        }

        let microphoneAllowed = AVCaptureDevice.authorizationStatus(for: .audio) == .authorized
        if planRecordsMicrophone == nil, microphoneAllowed {
            UserDefaults.standard.set(choice.microphoneEnabled, forKey: CameraTakeSetupDefaults.rememberedMicrophoneKey)
        }
        let microphoneID: String? = choice.microphoneEnabled && microphoneAllowed ? choice.microphoneID : nil

        while !isAborted {
            let outputURL = try CameraTakeFiles.prepareNewTakeURL()
            let recorder = CameraTakeRecorder()
            let takeID = UUID()
            activeTakeID = takeID
            defer { activeTakeID = nil }
            earlyOutcome = nil

            // The recording panel and teleprompter come up first; the camera, then the countdown, follow in it.
            let model = CameraTakeStopModel()
            showStopPanel(model: model, recordsMicrophone: microphoneID != nil, onSetPaused: recorder.setPaused)
            do {
                try await recorder.start(
                    outputURL: outputURL, cameraID: choice.cameraID, microphoneID: microphoneID, startPaused: true
                ) { [weak self] error in
                    Task { @MainActor in
                        guard let self, self.activeTakeID == takeID else { return }
                        self.recordingFailed(error)
                    }
                }
            } catch {
                try? FileManager.default.removeItem(at: outputURL)
                dismissStopPanel()
                throw error
            }
            guard let previewSession = recorder.session else {
                await recorder.cancel()
                dismissStopPanel()
                throw CaptureError.webcamConnectionFailed
            }
            model.previewSession = previewSession

            var counted = false
            if earlyOutcome == nil, failure == nil, !isAborted {
                counted = await runCountdown(model)
            }
            if counted, earlyOutcome == nil, failure == nil, !isAborted {
                recorder.setPaused(false)
                model.startedAt = Date()
                teleprompterPanel?.resume()
            }

            let outcome = await waitForOutcome()
            dismissStopPanel()
            activeTakeID = nil

            switch outcome {
            case .stop:
                guard model.startedAt != nil else {
                    await recorder.cancel()
                    return nil
                }
                do {
                    return try await recorder.stop()
                } catch {
                    try? FileManager.default.removeItem(at: outputURL)
                    throw error
                }
            case .restart:
                await recorder.cancel()
                if let failure { throw failure }
            case .discard:
                await recorder.cancel()
                return nil
            case .failed(let error):
                await recorder.cancel()
                throw error
            }
        }
        return nil
    }

    // MARK: - Setup

    private func askForSetup() async -> SetupOutcome {
        let cameras = WebcamDeviceCatalog.availableOptions()
        let microphones = MicrophoneDeviceCatalog.availableOptions()
        let resolution = StudioSegmentIntentResolver.resolve(
            request.segment,
            in: StudioSegmentEnvironment(
                displays: [],
                microphones: microphones.map { StudioDeviceCandidate(id: $0.id, name: $0.name) },
                cameras: cameras.map { StudioDeviceCandidate(id: $0.id, name: $0.name) }
            )
        )
        planRecordsMicrophone = resolution.recordMicrophone

        let settings = CaptureSettings.shared
        let remembered = UserDefaults.standard.object(forKey: CameraTakeSetupDefaults.rememberedMicrophoneKey) as? Bool
        let initial = CameraTakeSetupDefaults.choice(
            planCameraID: resolution.webcamDeviceID,
            planMicrophoneID: resolution.microphoneDeviceID,
            planRecordsMicrophone: resolution.recordMicrophone,
            savedCameraID: settings.selectedWebcamID,
            savedMicrophoneID: settings.selectedMicrophoneID,
            rememberedMicrophoneEnabled: remembered,
            availableCameraIDs: cameras.map { $0.id },
            availableMicrophoneIDs: microphones.map { $0.id }
        )

        return await withCheckedContinuation { (continuation: CheckedContinuation<SetupOutcome, Never>) in
            guard !isAborted else {
                continuation.resume(returning: .cancel)
                return
            }
            pendingSetup = continuation
            let panel = CameraTakeSetupPanel(
                cue: request.cue,
                hasScript: transcript != nil,
                notices: resolution.deviceNotices,
                cameras: cameras,
                microphones: microphones,
                initial: initial,
                onRecord: { [weak self] choice in
                    self?.resolveSetup(.record(choice))
                },
                onCancel: { [weak self] in
                    self?.resolveSetup(.cancel)
                }
            )
            setupPanel = panel
            panel.onDisplaysChanged = { [weak self, weak panel] in
                guard let self, let panel else { return }
                self.makeRoomForTeleprompter(panel)
            }
            panel.show(at: Self.setupPanelPosition)
            showTeleprompter(clearOf: panel)
        }
    }

    private func resolveSetup(_ outcome: SetupOutcome) {
        guard let continuation = pendingSetup else { return }
        pendingSetup = nil
        continuation.resume(returning: outcome)
    }

    private func dismissSetupPanel() async {
        guard let panel = setupPanel else { return }
        if let position = panel.movedPosition {
            Self.setupPanelPosition = position
        }
        await panel.dismiss()
        setupPanel = nil
    }

    // MARK: - Recording

    private func showStopPanel(model: CameraTakeStopModel, recordsMicrophone: Bool,
                               onSetPaused: @escaping (Bool) -> Void) {
        let panel = CameraTakeStopPanel(
            cue: request.cue,
            model: model,
            recordsMicrophone: recordsMicrophone,
            onSetPaused: { [weak self, weak model] paused in
                guard model?.startedAt != nil else { return }
                onSetPaused(paused)
                if paused {
                    self?.teleprompterPanel?.pause()
                } else {
                    self?.teleprompterPanel?.resume()
                }
            },
            onDiscard: { [weak self] in
                self?.resolveRecording(.discard)
            },
            onRestart: { [weak self] in
                self?.resolveRecording(.restart)
            },
            onStop: { [weak self] in
                self?.resolveRecording(.stop)
            }
        )
        stopPanel = panel
        panel.onDisplaysChanged = { [weak self, weak panel] in
            guard let self, let panel else { return }
            self.makeRoomForTeleprompter(panel)
        }
        panel.show(at: Self.stopPanelPosition)
        showTeleprompter(clearOf: panel)
    }

    /// Counts down over the live preview with the user's recording countdown. False when the take ended first.
    private func runCountdown(_ model: CameraTakeStopModel) async -> Bool {
        let settings = CaptureSettings.shared
        let duration = settings.videoCountdownEnabled ? settings.videoCountdownDuration : 0
        guard duration > 0 else { return true }
        let task = Task { @MainActor [weak model] () -> Bool in
            defer { model?.countdownRemaining = nil }
            for remaining in stride(from: duration, through: 1, by: -1) {
                model?.countdownRemaining = remaining
                do {
                    try await Task.sleep(for: .seconds(1))
                } catch {
                    return false
                }
            }
            return true
        }
        countdownTask = task
        let completed = await task.value
        countdownTask = nil
        return completed
    }

    private func waitForOutcome() async -> RecordingOutcome {
        if let earlyOutcome {
            self.earlyOutcome = nil
            return earlyOutcome
        }
        if let failure { return .failed(failure) }
        if isAborted { return .discard }
        return await withCheckedContinuation { (continuation: CheckedContinuation<RecordingOutcome, Never>) in
            pendingRecording = continuation
        }
    }

    /// Shows the teleprompter paused; it starts scrolling when recording begins.
    private func showTeleprompter(clearOf stopPanel: CaptureBarPanel) {
        guard let transcript else { return }
        let teleprompter: TeleprompterPanel
        if let existing = teleprompterPanel {
            teleprompter = existing
        } else {
            teleprompter = RecordingTeleprompter.makePanel(transcript: transcript)
            teleprompterPanel = teleprompter
            teleprompter.prepareHidden(relativeTo: nil)
        }
        makeRoomForTeleprompter(stopPanel)
        teleprompter.reveal()
    }

    /// Makes room for the teleprompter without covering the camera preview when possible.
    private func makeRoomForTeleprompter(_ panel: CaptureBarPanel) {
        guard let teleprompter = teleprompterPanel else { return }
        CameraTakePanelPlacement.move(panel, clearOf: teleprompter.frame)
    }

    private func dismissTeleprompter() {
        guard let panel = teleprompterPanel else { return }
        teleprompterPanel = nil
        panel.pause()
        panel.orderOut(nil)
        // Defer the final release so the panel isn't deallocated mid-callback.
        DispatchQueue.main.async {
            panel.close()
        }
    }

    private func resolveRecording(_ outcome: RecordingOutcome) {
        countdownTask?.cancel()
        guard let continuation = pendingRecording else {
            // The take ended while the camera was starting or counting down; the attempt picks this up.
            if earlyOutcome == nil { earlyOutcome = outcome }
            return
        }
        pendingRecording = nil
        continuation.resume(returning: outcome)
    }

    private func recordingFailed(_ error: Error) {
        if failure == nil { failure = error }
        resolveRecording(.failed(error))
    }

    private func dismissStopPanel() {
        dismissTeleprompter()
        guard let panel = stopPanel else { return }
        if let position = panel.movedPosition {
            Self.stopPanelPosition = position
        }
        panel.dismiss()
        stopPanel = nil
    }

    // MARK: - Cancellation

    /// The task running the take was cancelled: whichever step is waiting ends, and the take is discarded.
    private func abort() {
        isAborted = true
        resolveSetup(.cancel)
        resolveRecording(.discard)
    }
}
