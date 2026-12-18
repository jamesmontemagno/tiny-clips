import Foundation
import Security
import Combine
import AppKit

#if canImport(Sparkle)
import Sparkle
#endif

@MainActor
protocol UpdaterProviding: AnyObject {
    var automaticallyChecksForUpdates: Bool { get set }
    var automaticallyDownloadsUpdates: Bool { get set }
    var isAvailable: Bool { get }
    func checkForUpdates(_ sender: Any?)
}

final class DisabledUpdaterController: UpdaterProviding {
    var automaticallyChecksForUpdates: Bool = false
    var automaticallyDownloadsUpdates: Bool = false
    let isAvailable: Bool = false
    func checkForUpdates(_: Any?) {}
}

#if canImport(Sparkle)
extension SPUStandardUpdaterController: UpdaterProviding {
    var automaticallyChecksForUpdates: Bool {
        get { self.updater.automaticallyChecksForUpdates }
        set { self.updater.automaticallyChecksForUpdates = newValue }
    }

    var automaticallyDownloadsUpdates: Bool {
        get { self.updater.automaticallyDownloadsUpdates }
        set { self.updater.automaticallyDownloadsUpdates = newValue }
    }

    var isAvailable: Bool { true }
}
#endif

@MainActor
final class SparkleController: NSObject, ObservableObject {
    static let shared = SparkleController()

    private var updater: UpdaterProviding
    private let defaultsKey = "autoUpdateEnabled"
    private let defaultAutomaticallyChecksForUpdates = false

    @Published private(set) var isUpdateReady: Bool = false

    nonisolated(unsafe) private var updateStateSequence: Int = 0
    private let stateQueue = DispatchQueue(label: "com.tinyclips.sparkle.state")

    /// An install held back until capture (and, for a silent install, editing) is over.
    private var deferredInstall: (block: () -> Void, waitsForEditors: Bool)?
    private var deferredInstallTimer: Timer?

    var canCheckForUpdates: Bool {
        updater.isAvailable
    }

    var automaticallyChecksForUpdates: Bool {
        get { updater.automaticallyChecksForUpdates }
        set {
            // Manual send required: this is a computed property (not @Published),
            // so SwiftUI bindings won't re-evaluate without an explicit notification.
            objectWillChange.send()
            updater.automaticallyChecksForUpdates = newValue
            updater.automaticallyDownloadsUpdates = newValue
            UserDefaults.standard.set(newValue, forKey: defaultsKey)
        }
    }

    override private init() {
        #if canImport(Sparkle)
        let bundleURL = Bundle.main.bundleURL
        let isBundledApp = bundleURL.pathExtension == "app"
        let isDevelopmentBuild = SparkleController.isDevelopmentBuild(bundleURL: bundleURL)
        let isSigned = SparkleController.isDeveloperIDSigned(bundleURL: bundleURL)
        let canUseSparkle = isBundledApp && isSigned && !isDevelopmentBuild
        #else
        let canUseSparkle = false
        #endif

        self.updater = DisabledUpdaterController()
        super.init()

        #if canImport(Sparkle)
        guard canUseSparkle else {
            print("[SparkleController] Disabled - not a signed release build")
            return
        }

        let savedAutoCheck = (UserDefaults.standard.object(forKey: defaultsKey) as? Bool) ?? defaultAutomaticallyChecksForUpdates
        let controller = SPUStandardUpdaterController(
            startingUpdater: false,
            updaterDelegate: self,
            userDriverDelegate: nil
        )
        controller.automaticallyChecksForUpdates = savedAutoCheck
        controller.automaticallyDownloadsUpdates = savedAutoCheck
        controller.startUpdater()
        self.updater = controller
        print("[SparkleController] Started with auto-check: \(savedAutoCheck)")
        #endif
    }

    func checkForUpdates() {
        guard canCheckForUpdates else {
            print("[SparkleController] Cannot check for updates - not available")
            return
        }
        updater.checkForUpdates(nil)
    }

    func resetPreferencesToDefaults() {
        automaticallyChecksForUpdates = defaultAutomaticallyChecksForUpdates
    }

    /// A recording, screenshot, or other capture is being set up, running, or saved.
    var isCaptureActive: Bool {
        guard let manager = CaptureManager.current else { return false }
        return manager.isAnyCaptureInProgress
            || manager.isCaptureWorkActive
            || manager.isScreenshotRecoveryInProgress
    }

    /// An editor is open whose work a relaunch would close.
    private var hasOpenCaptureEditor: Bool {
        if ScreenshotEditorRegistry.shared.hasOpenSessions || StudioWindowRegistry.shared.hasOpenWindows {
            return true
        }
        return NSApp.windows.contains { window in
            window.isVisible && (window is VideoTrimmerWindow || window is GifTrimmerWindow)
        }
    }

    private func isInstallBlocked(waitsForEditors: Bool) -> Bool {
        isCaptureActive || (waitsForEditors && hasOpenCaptureEditor)
    }

    /// Runs `install` now, or once nothing it would interrupt is happening.
    private func installWhenIdle(waitsForEditors: Bool, _ install: @escaping () -> Void) {
        guard isInstallBlocked(waitsForEditors: waitsForEditors) else {
            install()
            return
        }

        print("[SparkleController] Deferring update install until capture work is finished")
        deferredInstall = (install, waitsForEditors)
        guard deferredInstallTimer == nil else { return }
        deferredInstallTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.runDeferredInstallIfIdle()
            }
        }
    }

    private func runDeferredInstallIfIdle() {
        guard let pending = deferredInstall else {
            deferredInstallTimer?.invalidate()
            deferredInstallTimer = nil
            return
        }
        guard !isInstallBlocked(waitsForEditors: pending.waitsForEditors) else { return }

        deferredInstall = nil
        deferredInstallTimer?.invalidate()
        deferredInstallTimer = nil
        pending.block()
    }

    private static func isDevelopmentBuild(bundleURL: URL) -> Bool {
        let path = bundleURL.path
        return path.contains("DerivedData") ||
               path.contains("Xcode") ||
               path.contains("Build/Products")
    }

    private static func isDeveloperIDSigned(bundleURL: URL) -> Bool {
        var staticCode: SecStaticCode?
        guard SecStaticCodeCreateWithPath(bundleURL as CFURL, SecCSFlags(), &staticCode) == errSecSuccess,
              let code = staticCode else {
            return false
        }

        var infoCF: CFDictionary?
        guard SecCodeCopySigningInformation(code, SecCSFlags(rawValue: kSecCSSigningInformation), &infoCF) == errSecSuccess else {
            return false
        }

        guard let info = infoCF as? [String: Any],
              let certs = info[kSecCodeInfoCertificates as String] as? [SecCertificate],
              let leaf = certs.first else {
            return false
        }

        if let summary = SecCertificateCopySubjectSummary(leaf) as String? {
            return summary.hasPrefix("Developer ID Application:")
        }
        return false
    }
}

#if canImport(Sparkle)
extension SparkleController: SPUUpdaterDelegate {
    /// Never checks while a capture is happening; a scheduled check is simply tried again later.
    nonisolated func updater(_ updater: SPUUpdater, mayPerform updateCheck: SPUUpdateCheck) throws {
        let isCaptureActive = MainActor.assumeIsolated { self.isCaptureActive }
        guard isCaptureActive else { return }
        throw NSError(
            domain: "com.tinyclips.updates",
            code: 1,
            userInfo: [NSLocalizedDescriptionKey: "Finish the current capture, then check for updates."]
        )
    }

    /// A capture can start while the appcast loads; Sparkle can't cancel that request, so the
    /// session ends here instead: nothing is shown, downloaded, or installed, and a scheduled
    /// check is tried again later. Sparkle ends a session quietly, even a manual one, only for
    /// its installation-cancelled error (`SUInstallationCanceledError`).
    nonisolated func updater(
        _ updater: SPUUpdater,
        shouldProceedWithUpdate updateItem: SUAppcastItem,
        updateCheck: SPUUpdateCheck
    ) throws {
        let isCaptureActive = MainActor.assumeIsolated { self.isCaptureActive }
        guard isCaptureActive else { return }
        throw NSError(
            domain: SUSparkleErrorDomain,
            code: 4007,
            userInfo: [NSLocalizedDescriptionKey: "A capture started, so the update check stopped. Check again when it's finished."]
        )
    }

    /// Someone chose to install and relaunch: wait for a capture that started meanwhile to finish.
    nonisolated func updater(
        _ updater: SPUUpdater,
        shouldPostponeRelaunchForUpdate item: SUAppcastItem,
        untilInvokingBlock installHandler: @escaping () -> Void
    ) -> Bool {
        MainActor.assumeIsolated {
            guard self.isCaptureActive else { return false }
            self.installWhenIdle(waitsForEditors: false, installHandler)
            return true
        }
    }

    nonisolated func updater(_ updater: SPUUpdater, didDownloadUpdate item: SUAppcastItem) {
        let sequence = self.stateQueue.sync { () -> Int in
            self.updateStateSequence += 1
            return self.updateStateSequence
        }
        Task { @MainActor in
            let currentSequence = self.stateQueue.sync { self.updateStateSequence }
            guard sequence == currentSequence else { return }
            self.isUpdateReady = true
        }
    }

    nonisolated func updater(_ updater: SPUUpdater, failedToDownloadUpdate item: SUAppcastItem, error: Error) {
        let sequence = self.stateQueue.sync { () -> Int in
            self.updateStateSequence += 1
            return self.updateStateSequence
        }
        Task { @MainActor in
            let currentSequence = self.stateQueue.sync { self.updateStateSequence }
            guard sequence == currentSequence else { return }
            self.isUpdateReady = false
        }
    }

    nonisolated func userDidCancelDownload(_ updater: SPUUpdater) {
        let sequence = self.stateQueue.sync { () -> Int in
            self.updateStateSequence += 1
            return self.updateStateSequence
        }
        Task { @MainActor in
            let currentSequence = self.stateQueue.sync { self.updateStateSequence }
            guard sequence == currentSequence else { return }
            self.isUpdateReady = false
        }
    }

    nonisolated func updater(
        _ updater: SPUUpdater,
        userDidMake choice: SPUUserUpdateChoice,
        forUpdate updateItem: SUAppcastItem,
        state: SPUUserUpdateState
    ) {
        let downloaded = state.stage == .downloaded
        let sequence = self.stateQueue.sync { () -> Int in
            self.updateStateSequence += 1
            return self.updateStateSequence
        }
        Task { @MainActor in
            let currentSequence = self.stateQueue.sync { self.updateStateSequence }
            guard sequence == currentSequence else { return }
            switch choice {
            case .install, .skip:
                self.isUpdateReady = false
            case .dismiss:
                self.isUpdateReady = downloaded
            @unknown default:
                self.isUpdateReady = false
            }
        }
    }

    nonisolated func updater(_ updater: SPUUpdater, willInstallUpdateOnQuit item: SUAppcastItem, immediateInstallationBlock: @escaping () -> Void) -> Bool {
        let autoUpdateEnabled = UserDefaults.standard.bool(forKey: defaultsKey)
        guard autoUpdateEnabled else { return true }
        // A silent install relaunches the app, so it waits for captures and open editors.
        // Returning true takes over the install, so Sparkle doesn't present it mid-capture instead.
        DispatchQueue.main.async {
            MainActor.assumeIsolated {
                self.installWhenIdle(waitsForEditors: true, immediateInstallationBlock)
            }
        }
        return true
    }

    nonisolated func updater(_ updater: SPUUpdater, willInstallUpdate item: SUAppcastItem) {
        print("[SparkleController] Installing update")
    }

    nonisolated func updaterShouldRelaunchApplication(_ updater: SPUUpdater) -> Bool {
        true
    }

    nonisolated func updaterWillRelaunchApplication(_ updater: SPUUpdater) {
        print("[SparkleController] Preparing for relaunch")
    }
}
#endif
