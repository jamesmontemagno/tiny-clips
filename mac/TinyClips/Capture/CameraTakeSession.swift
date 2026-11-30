import AppKit
import AVFoundation

/// One camera-only take for a plan segment: confirm the devices, count down if the user's recording
/// countdown is on, record, then stop or discard. Only the plan's guided recording starts it.
@MainActor
final class CameraTakeSession {
    private enum SetupOutcome {
        case record(CameraTakeSetupChoice)
        case cancel
    }

    private enum RecordingOutcome {
        case stop
        case discard
        case failed(Error)
    }

    /// Where the panels were last left, kept for the rest of the app session like the other recording panels.
    private static var setupPanelOrigin: NSPoint?
    private static var stopPanelOrigin: NSPoint?

    private let request: StudioSegmentRecordingRequest
    private var isAborted = false
    private var failure: Error?
    /// What the plan says about the microphone. The toggle is only remembered when it says nothing.
    private var planRecordsMicrophone: Bool?

    private var setupPanel: CameraTakeSetupPanel?
    private var countdownWindow: CountdownWindow?
    private var stopPanel: CameraTakeStopPanel?
    private var teleprompterPanel: TeleprompterPanel?

    private var pendingSetup: CheckedContinuation<SetupOutcome, Never>?
    private var pendingCountdown: CheckedContinuation<Bool, Never>?
    private var pendingRecording: CheckedContinuation<RecordingOutcome, Never>?

    init(request: StudioSegmentRecordingRequest) {
        self.request = request
    }

    /// The finished .mp4, or nil when the take was cancelled or discarded. The caller owns the file.
    func run() async throws -> URL? {
        try await withTaskCancellationHandler {
            try await recordTake()
        } onCancel: { [weak self] in
            Task { @MainActor in
                self?.abort()
            }
        }
    }

    private func recordTake() async throws -> URL? {
        let outputURL = try CameraTakeFiles.prepareNewTakeURL()

        let setup = await askForSetup()
        dismissSetupPanel()
        guard case .record(let choice) = setup, !isAborted else { return nil }

        let microphoneAllowed = AVCaptureDevice.authorizationStatus(for: .audio) == .authorized
        if planRecordsMicrophone == nil, microphoneAllowed {
            UserDefaults.standard.set(choice.microphoneEnabled, forKey: CameraTakeSetupDefaults.rememberedMicrophoneKey)
        }
        let microphoneID: String? = choice.microphoneEnabled && microphoneAllowed ? choice.microphoneID : nil

        let counted = await runCountdown()
        dismissCountdown()
        guard counted, !isAborted else { return nil }

        let recorder = CameraTakeRecorder()
        do {
            try await recorder.start(outputURL: outputURL, cameraID: choice.cameraID, microphoneID: microphoneID) { [weak self] error in
                Task { @MainActor in
                    self?.recordingFailed(error)
                }
            }
        } catch {
            try? FileManager.default.removeItem(at: outputURL)
            throw error
        }
        guard !isAborted else {
            await recorder.cancel()
            return nil
        }

        showTeleprompterIfNeeded()
        let outcome = await waitForStop(startedAt: Date(), recordsMicrophone: microphoneID != nil)
        dismissStopPanel()
        dismissTeleprompter()

        switch outcome {
        case .stop:
            do {
                return try await recorder.stop()
            } catch {
                try? FileManager.default.removeItem(at: outputURL)
                throw error
            }
        case .discard:
            await recorder.cancel()
            return nil
        case .failed(let error):
            await recorder.cancel()
            throw error
        }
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
            panel.show(at: Self.setupPanelOrigin)
        }
    }

    private func resolveSetup(_ outcome: SetupOutcome) {
        guard let continuation = pendingSetup else { return }
        pendingSetup = nil
        continuation.resume(returning: outcome)
    }

    private func dismissSetupPanel() {
        guard let panel = setupPanel else { return }
        Self.setupPanelOrigin = panel.frame.origin
        panel.dismiss()
        setupPanel = nil
    }

    // MARK: - Countdown

    /// False when the user cancelled the countdown.
    private func runCountdown() async -> Bool {
        let settings = CaptureSettings.shared
        guard settings.videoCountdownEnabled, settings.videoCountdownDuration > 0 else { return true }
        return await withCheckedContinuation { (continuation: CheckedContinuation<Bool, Never>) in
            guard !isAborted else {
                continuation.resume(returning: false)
                return
            }
            pendingCountdown = continuation
            let window = CountdownWindow(
                duration: settings.videoCountdownDuration,
                onCancel: { [weak self] in
                    self?.resolveCountdown(false)
                },
                completion: { [weak self] in
                    self?.resolveCountdown(true)
                }
            )
            countdownWindow = window
            window.show()
        }
    }

    private func resolveCountdown(_ completed: Bool) {
        guard let continuation = pendingCountdown else { return }
        pendingCountdown = nil
        continuation.resume(returning: completed)
    }

    private func dismissCountdown() {
        countdownWindow?.cancel()
        countdownWindow = nil
    }

    // MARK: - Recording

    private func waitForStop(startedAt: Date, recordsMicrophone: Bool) async -> RecordingOutcome {
        await withCheckedContinuation { (continuation: CheckedContinuation<RecordingOutcome, Never>) in
            if let failure {
                continuation.resume(returning: .failed(failure))
                return
            }
            guard !isAborted else {
                continuation.resume(returning: .discard)
                return
            }
            pendingRecording = continuation
            let panel = CameraTakeStopPanel(
                cue: request.cue,
                startedAt: startedAt,
                recordsMicrophone: recordsMicrophone,
                onDiscard: { [weak self] in
                    self?.resolveRecording(.discard)
                },
                onStop: { [weak self] in
                    self?.resolveRecording(.stop)
                }
            )
            stopPanel = panel
            panel.show(at: Self.stopPanelOrigin)
        }
    }

    private func resolveRecording(_ outcome: RecordingOutcome) {
        guard let continuation = pendingRecording else { return }
        pendingRecording = nil
        continuation.resume(returning: outcome)
    }

    private func recordingFailed(_ error: Error) {
        if failure == nil { failure = error }
        resolveRecording(.failed(error))
    }

    private func dismissStopPanel() {
        guard let panel = stopPanel else { return }
        Self.stopPanelOrigin = panel.frame.origin
        panel.dismiss()
        stopPanel = nil
    }

    // MARK: - Teleprompter

    /// Shown the way the screen recording shows it: the segment's script, or the saved transcript.
    private func showTeleprompterIfNeeded() {
        let settings = CaptureSettings.shared
        let script = request.script ?? settings.teleprompterTranscript
        let transcript = script.trimmingCharacters(in: .whitespacesAndNewlines)
        guard settings.teleprompterEnabled, !transcript.isEmpty else { return }

        dismissTeleprompter()
        let panel = TeleprompterPanel(
            transcript: transcript,
            scrollSpeed: settings.teleprompterScrollSpeed,
            fontSize: TeleprompterDisplaySize(rawValue: settings.teleprompterFontSize) ?? .medium,
            panelHeight: TeleprompterDisplaySize(rawValue: settings.teleprompterPanelHeight) ?? .medium
        )
        teleprompterPanel = panel
        panel.prepareHidden(relativeTo: nil)
        panel.reveal()
        panel.resume()
    }

    private func dismissTeleprompter() {
        let panel = teleprompterPanel
        teleprompterPanel = nil
        panel?.orderOut(nil)
        // Defer the final release so the panel isn't deallocated mid-callback.
        DispatchQueue.main.async {
            panel?.close()
        }
    }

    // MARK: - Cancellation

    /// The task running the take was cancelled: whichever step is waiting ends, and the take is discarded.
    private func abort() {
        isAborted = true
        resolveSetup(.cancel)
        dismissCountdown()
        resolveCountdown(false)
        resolveRecording(.discard)
    }
}
