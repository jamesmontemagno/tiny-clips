import AppKit
import AVFoundation
import Darwin
import ImageIO
import Sentry
import SwiftUI
import UniformTypeIdentifiers

enum DiagnosticReporting {
    static let preferenceKey = "SendDiagnosticReports"

    static func isEnabled(in defaults: UserDefaults = .standard) -> Bool {
        guard let stored = defaults.object(forKey: preferenceKey) else { return true }
        return (stored as? Bool) == true
    }

    // Don't replay envelopes created before client-side scrubbing was added.
    private static let cache = URL.cachesDirectory
        .appending(path: Bundle.main.bundleIdentifier ?? "TinyClips", directoryHint: .isDirectory)
        .appending(path: "DiagnosticReporting", directoryHint: .isDirectory)
    @MainActor private static var transportSession: URLSession?

    @MainActor
    static func start() {
        guard isEnabled(), !SentrySDK.isEnabled else { return }
        let session = URLSession(configuration: .ephemeral)
        transportSession = session
        let buildDSN = Bundle.main.object(forInfoDictionaryKey: "TinyClipsSentryDSN") as? String
        SentrySDK.start { options in
            options.dsn = ProcessInfo.processInfo.environment["SENTRY_DSN"]
                ?? buildDSN.flatMap { $0.isEmpty ? nil : $0 }
                ?? "https://c15b401eac9d6c42508245ba11ec5b5d@o4512545015726080.ingest.us.sentry.io/4512696997969920"
            options.cacheDirectoryPath = cache.path
            options.urlSession = session
            options.shutdownTimeInterval = 0
            options.sendDefaultPii = false
            options.enableUncaughtNSExceptionReporting = true
            options.enableAutoSessionTracking = false
            options.enableScopePersistence = false
            options.enableAutoBreadcrumbTracking = false
            options.enableNetworkBreadcrumbs = false
            options.maxBreadcrumbs = 0
            options.enableAutoPerformanceTracing = false
            options.enableNetworkTracking = false
            options.enableCaptureFailedRequests = false
            options.enableFileIOTracing = false
            options.enableCoreDataTracing = false
            options.tracePropagationTargets = []
            options.enableLogs = false
            options.enableMetrics = false
            options.sendClientReports = false
            options.beforeSend = { event in
                guard isEnabled() else { return nil }
                if let transaction = event as? Sentry.Transaction {
                    guard transaction.transaction == startupTransactionName, transaction.spans.isEmpty else { return nil }
                } else if event.exceptions?.isEmpty != false {
                    return nil
                }
                return scrub(event)
            }
#if DEBUG
            options.environment = ProcessInfo.processInfo.environment["SENTRY_ENVIRONMENT"] ?? "development"
            options.tracesSampleRate = 1.0
#else
            options.environment = ProcessInfo.processInfo.environment["SENTRY_ENVIRONMENT"] ?? "production"
            options.tracesSampleRate = 0.1
#endif
        }
    }

    static let startupTransactionName = "Tiny Clips Startup"
    @MainActor private static var startupTransaction: Span?

    /// Times launch until the menu bar item can be used. Only the first call starts a measurement.
    @MainActor
    static func beginStartup(at launchStartedAt: Date) {
        guard SentrySDK.isEnabled, startupTransaction == nil else { return }
        startupTransaction = SentrySDK.startTransaction(name: startupTransactionName, operation: "app.startup")
        startupTransaction?.startTimestamp = launchStartedAt
    }

    @MainActor
    static func finishStartup() {
        startupTransaction?.finish()
        startupTransaction = nil
    }

    enum FailureOperation: String, CaseIterable {
        case recordingStart = "recording_start"
        case recordingFinish = "recording_finish"
        case studioExport = "studio_export"
    }

    enum FailureStage: String, CaseIterable {
        case start
        case stream
        case writer
        case finalize
        case camera
        case studioProject = "studio_project"
        case render
        case audioRender = "audio_render"
    }

    private static let failureThrottle = NSLock()
    nonisolated(unsafe) private static var lastFailureReports: [String: Date] = [:]
    private static let failureRepeatInterval: TimeInterval = 10 * 60

    /// Reports a failure the user saw, with fixed fields only: never its message, a path or media.
    /// Cancellations and permission denials are expected and are not reported.
    static func reportFailure(_ operation: FailureOperation, stage: FailureStage, error: Error) {
        guard isEnabled(), SentrySDK.isEnabled, let nsError = reportableFailure(error) else { return }
        let domain = reportableDomain(nsError.domain)
        guard shouldReportFailure(
            key: "\(operation.rawValue)|\(stage.rawValue)|\(domain)|\(nsError.code)", at: Date()
        ) else { return }
        SentrySDK.capture(error: nsError) { scope in
            scope.setTag(value: operation.rawValue, key: "operation")
            scope.setTag(value: stage.rawValue, key: "stage")
            scope.setTag(value: domain, key: "error_domain")
            scope.setTag(value: String(nsError.code), key: "error_code")
        }
    }

    static func reportableFailure(_ error: Error) -> NSError? {
        let cause: Error
        switch error {
        case let unfinished as UnfinishedRecordingError:
            cause = unfinished.underlyingError ?? error
        case StudioRecordingCompletionError.pointerEvents(let underlyingError):
            cause = underlyingError
        default:
            cause = error
        }
        return isExpectedFailure(cause) ? nil : cause as NSError
    }

    static func isExpectedFailure(_ error: Error) -> Bool {
        if error is CancellationError || error is AutomationError || error is StudioEditorInputError || error is GifTakeError {
            return true
        }
        if let captureError = error as? CaptureError {
            switch captureError {
            case .permissionDenied, .webcamPermissionDenied, .noFrames: return true
            default: return false
            }
        }
        let nsError = error as NSError
        switch (nsError.domain, nsError.code) {
        case (NSCocoaErrorDomain, NSUserCancelledError),
             (NSCocoaErrorDomain, NSFileReadNoPermissionError),
             (NSCocoaErrorDomain, NSFileWriteNoPermissionError),
             (NSURLErrorDomain, NSURLErrorCancelled),
             (NSPOSIXErrorDomain, Int(EACCES)),
             (NSPOSIXErrorDomain, Int(EPERM)),
             // ScreenCaptureKit: the user declined screen recording, or stopped it from the system UI.
             ("com.apple.ScreenCaptureKit.SCStreamErrorDomain", -3801),
             ("com.apple.ScreenCaptureKit.SCStreamErrorDomain", -3817),
             // AVFoundation: the app isn't authorized to use the camera or microphone.
             (AVFoundationErrorDomain, AVError.Code.applicationIsNotAuthorizedToUseDevice.rawValue):
            return true
        default:
            return false
        }
    }

    private static let allowedErrorDomains: Set<String> = [
        NSCocoaErrorDomain, NSPOSIXErrorDomain, NSOSStatusErrorDomain, NSURLErrorDomain,
        NSMachErrorDomain, AVFoundationErrorDomain, "com.apple.ScreenCaptureKit.SCStreamErrorDomain",
        String(reflecting: CaptureError.self), String(reflecting: StudioProjectError.self),
        String(reflecting: StudioRecordingCompletionError.self),
        String(reflecting: StudioExporter.Error.self), String(reflecting: StudioCompositionBuilder.Error.self),
    ]

    private static let allowedCrashTypes: Set<String> = [
        "NSException", "NSGenericException", "NSRangeException", "NSInvalidArgumentException",
        "NSInternalInconsistencyException", "C++ Exception", "Mach Exception", "Signal Exception",
        "EXC_BAD_ACCESS", "EXC_BAD_INSTRUCTION", "EXC_ARITHMETIC", "EXC_BREAKPOINT", "EXC_CRASH",
        "SIGABRT", "SIGBUS", "SIGFPE", "SIGILL", "SIGSEGV", "SIGTRAP",
    ]

    static func reportableDomain(_ domain: String) -> String {
        allowedErrorDomains.contains(domain) ? domain : "other"
    }

    static func shouldReportFailure(key: String, at now: Date) -> Bool {
        failureThrottle.lock()
        defer { failureThrottle.unlock() }
        if let last = lastFailureReports[key], now.timeIntervalSince(last) < failureRepeatInterval {
            return false
        }
        lastFailureReports[key] = now
        return true
    }

    /// The only tags a report may carry: the fixed failure fields set by `reportFailure`.
    static func allowedTags(_ tags: [String: String]?) -> [String: String]? {
        guard let tags else { return nil }
        let allowed = tags.filter { key, value in
            switch key {
            case "operation": return FailureOperation(rawValue: value) != nil
            case "stage": return FailureStage(rawValue: value) != nil
            case "error_domain": return reportableDomain(value) == value
            case "error_code": return Int(value) != nil
            default: return false
            }
        }
        return allowed.isEmpty ? nil : allowed
    }

    @MainActor
    static func setEnabled(_ enabled: Bool) {
        UserDefaults.standard.set(enabled, forKey: preferenceKey)
        if enabled {
            start()
        } else {
            startupTransaction = nil
            transportSession?.invalidateAndCancel()
            transportSession = nil
            if SentrySDK.isEnabled {
                SentrySDK.close()
            }
            do {
                try FileManager.default.removeItem(at: cache)
            } catch let error as NSError where error.domain == NSCocoaErrorDomain && error.code == NSFileNoSuchFileError {
                // No cached reports to discard.
            } catch {
                NSLog("Could not discard cached diagnostic reports: \(error)")
            }
        }
    }

    static func scrub(_ event: Event) -> Event {
        // Cocoa adds a per-install user ID even when sendDefaultPii is false.
        event.user = nil
        event.request = nil
        event.serverName = nil
        event.message = nil
        event.error = nil
        event.logger = nil
        event.extra = nil
        event.tags = allowedTags(event.tags)
        event.breadcrumbs = nil
        event.modules = nil
        event.context = event.context?["os"].map { os in
            ["os": os.filter { $0.key == "name" || $0.key == "version" }]
        }

        func scrubStack(_ stack: SentryStacktrace?) {
            stack?.registers = [:]
            for frame in stack?.frames ?? [] {
                frame.fileName = frame.fileName.map { ($0 as NSString).lastPathComponent }
                frame.package = frame.package.map { ($0 as NSString).lastPathComponent }
                frame.module = frame.module.map { ($0 as NSString).lastPathComponent }
                frame.vars = nil
                frame.contextLine = nil
                frame.preContext = nil
                frame.postContext = nil
            }
        }

        for exception in event.exceptions ?? [] {
            if let type = exception.type {
                exception.type = allowedCrashTypes.contains(type) ? type : reportableDomain(type)
            }
            exception.value = nil
            exception.module = exception.module.map { ($0 as NSString).lastPathComponent }
            exception.mechanism?.desc = nil
            exception.mechanism?.data = nil
            exception.mechanism?.meta = nil
            scrubStack(exception.stacktrace)
        }
        for thread in event.threads ?? [] {
            thread.name = nil
            scrubStack(thread.stacktrace)
        }
        scrubStack(event.stacktrace)
        for image in event.debugMeta ?? [] {
            image.codeFile = image.codeFile.map { ($0 as NSString).lastPathComponent }
        }
        return event
    }
}

enum TinyClipsRuntime {
    static var isRunningUnitTests: Bool {
        ProcessInfo.processInfo.environment["XCTestConfigurationFilePath"] != nil
    }
}

enum TinyClipsActivationPolicy {
    private static var appKitPresentationWindows: Set<ObjectIdentifier> = []

    static func resolve(
        showInDock: Bool,
        hasOpenEditors: Bool,
        hasOpenUserWindows: Bool = false
    ) -> NSApplication.ActivationPolicy {
        showInDock || hasOpenEditors || hasOpenUserWindows ? .regular : .accessory
    }

    /// Whether a screenshot editor or Studio window is open. While one is, Tiny Clips shows its
    /// Dock icon and menu bar so the window can be found again and its menus can be used.
    @MainActor
    static var hasOpenEditors: Bool {
        ScreenshotEditorRegistry.shared.hasOpenSessions || StudioWindowRegistry.shared.hasOpenWindows
    }

    @MainActor
    private static var hasOpenUserWindows: Bool {
        !appKitPresentationWindows.isEmpty
    }

    @MainActor
    static func beginPresentation(of window: NSWindow) {
        appKitPresentationWindows.insert(ObjectIdentifier(window))
        applyCurrent()
    }

    @MainActor
    static func endPresentation(of window: NSWindow) {
        appKitPresentationWindows.remove(ObjectIdentifier(window))
        applyCurrent()
    }

    @MainActor
    static func applyCurrent() {
        let application = NSApplication.shared
        let policy = resolve(
            showInDock: CaptureSettings.shared.showInDock,
            hasOpenEditors: hasOpenEditors,
            hasOpenUserWindows: hasOpenUserWindows
        )
        let changed = apply(policy, current: application.activationPolicy()) { requested in
#if DEBUG
            NSLog("Tiny Clips activation policy: \(application.activationPolicy().rawValue) -> \(requested.rawValue), editors=\(hasOpenEditors), userWindows=\(appKitPresentationWindows.count)")
#endif
            return application.setActivationPolicy(requested)
        }
        if !changed {
            NSLog("Could not change Tiny Clips activation policy to \(policy.rawValue).")
        }
    }

    static func apply(
        _ policy: NSApplication.ActivationPolicy,
        current: NSApplication.ActivationPolicy,
        change: (NSApplication.ActivationPolicy) -> Bool
    ) -> Bool {
        current == policy || change(policy)
    }
}

enum TinyClipsTerminationPolicy {
    static func resolve(explicitQuitRequested: Bool) -> NSApplication.TerminateReply {
        explicitQuitRequested ? .terminateNow : .terminateCancel
    }
}

final class TinyClipsAppDelegate: NSObject, NSApplicationDelegate {
    private static var permitsFullTermination = false

    @MainActor
    static func requestFullTermination() {
        permitsFullTermination = true
        NSApplication.shared.terminate(nil)
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        let reply = TinyClipsTerminationPolicy.resolve(
            explicitQuitRequested: Self.permitsFullTermination
        )
        if reply == .terminateNow {
            var drains = sender.windows.compactMap { ($0 as? VideoTrimmerWindow)?.drainEditorForQuit() }
            if let export = AutomationController.shared.shutdown() { drains.append(export) }
            guard !drains.isEmpty else { return reply }
            Task { @MainActor in
                for drain in drains { await drain.value }
                sender.reply(toApplicationShouldTerminate: true)
            }
            return .terminateLater
        }

        if let keyWindow = sender.keyWindow, keyWindow.isVisible {
            keyWindow.performClose(nil)
        }
        return .terminateCancel
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        open(urls)
    }

    func application(_ sender: NSApplication, openFile filename: String) -> Bool {
        open([URL(fileURLWithPath: filename)])
    }

    /// Studio opens project files and supported videos; images still open in the screenshot editor.
    @discardableResult
    private func open(_ urls: [URL]) -> Bool {
        var imageCandidates: [URL] = []
        var handled = false
        for url in urls {
            // The folder of a saved project, dropped on the app, opens as its file does.
            if url.isFileURL && (url.pathExtension.lowercased() == StudioProjectStore.projectFileExtension
                                 || StudioProjectStore.shared.isSavedProjectFolder(url)) {
                ExternalImageOpenCoordinator.shared.beginClipsManagerSuppressionWindow()
                MainActor.assumeIsolated {
                    StudioWindowRegistry.shared.openProjectFile(at: url)
                }
                handled = true
            } else if StudioVideoFile.supports(url) {
                ExternalImageOpenCoordinator.shared.beginClipsManagerSuppressionWindow()
#if APPSTORE
                let hasAccess = url.startAccessingSecurityScopedResource()
#endif
                Task { @MainActor in
#if APPSTORE
                    defer { if hasAccess { url.stopAccessingSecurityScopedResource() } }
#endif
                    await StudioWindowRegistry.shared.openVideo(at: url)
                }
                handled = true
            } else {
                imageCandidates.append(url)
            }
        }
        let openedImages = ExternalImageOpenCoordinator.shared.handleOpen(urls: imageCandidates)
        return handled || openedImages
    }

    func applicationWillTerminate(_ notification: Notification) {
        // Quitting closes no window, so an editor's last edit would otherwise be lost.
        MainActor.assumeIsolated {
            StudioWindowRegistry.shared.saveAllBeforeQuitting()
        }
        SingleInstanceCoordinator.shared.release()
    }
}

struct AppWindowCommands: Commands {
    var body: some Commands {
        CommandGroup(replacing: .newItem) {}
        CommandGroup(replacing: .appTermination) {
            Button(L10n.text("EditorCloseWindow")) {
                NSApp.keyWindow?.performClose(nil)
            }
            .keyboardShortcut("q", modifiers: .command)
        }
    }
}

@main
struct TinyClipsApp: App {
    private let launchStartedAt = Date()
    @NSApplicationDelegateAdaptor(TinyClipsAppDelegate.self) private var appDelegate
    @StateObject private var captureManager: CaptureManager
    @ObservedObject private var sparkleController = SparkleController.shared
    @ObservedObject private var singleInstanceCoordinator = SingleInstanceCoordinator.shared

    init() {
        _ = L10n.language
        if TinyClipsRuntime.isRunningUnitTests {
            _captureManager = StateObject(wrappedValue: CaptureManager())
            return
        }

        switch SingleInstanceCoordinator.shared.acquire() {
        case .primary:
            LegacyUploadcareData.remove()
            _ = try? TinyClipsTemporaryFiles.removeStaleFiles(
                olderThan: Date().addingTimeInterval(-24 * 60 * 60),
                avoiding: SaveService.shared.captureLibraryDirectories()
            )
            _ = SparkleController.shared
            NSApplication.shared.setActivationPolicy(
                TinyClipsActivationPolicy.resolve(
                    showInDock: CaptureSettings.shared.showInDock,
                    hasOpenEditors: false
                )
            )
        case .alreadyRunning:
            exit(EXIT_SUCCESS)
        case let .failure(error):
            NSAlert(error: error).runModal()
            exit(EXIT_FAILURE)
        }

        DiagnosticReporting.start()
        DiagnosticReporting.beginStartup(at: launchStartedAt)
        let captureManager = CaptureManager()
        AutomationController.shared.activate(captureManager: captureManager)
        _captureManager = StateObject(wrappedValue: captureManager)
    }

    var body: some Scene {
        MenuBarExtra {
            MenuBarContentView(captureManager: captureManager, sparkleController: sparkleController)
                .environment(\.locale, L10n.locale)
                .labelStyle(.titleAndIcon)
        } label: {
            MenuBarLabelView(captureManager: captureManager)
                .background(
                    SingleInstanceActivationHandler(coordinator: singleInstanceCoordinator)
                )
                // The menu bar item is on screen, so Tiny Clips can be used.
                .onAppear { DiagnosticReporting.finishStartup() }
        }

        Window(L10n.text("LibraryTitle"), id: "clips-manager") {
            clipsManagerRootView()
                .environment(\.locale, L10n.locale)
        }
        // Sidebar (~210) + two 220 pt grid columns + inspector (~320) fit comfortably at this size.
        .defaultSize(width: 1180, height: 680)
        .commands {
            AppWindowCommands()
        }

        Window(AppChannel.current.settingsWindowTitle, id: "settings-window") {
            SettingsView(captureManager: captureManager)
                .environment(\.locale, L10n.locale)
        }
        .defaultSize(width: 860, height: 720)
        .commands {
            AppWindowCommands()
        }

        ScreenshotEditorScene(captureManager: captureManager)
    }
}

private struct SingleInstanceActivationHandler: View {
    @ObservedObject var coordinator: SingleInstanceCoordinator
    @Environment(\.openWindow) private var openWindow
    @State private var handledActivationRequestID: UInt = 0

    var body: some View {
        Color.clear
            .frame(width: 0, height: 0)
            .onAppear {
                handleActivationRequestIfNeeded()
            }
            .onChange(of: coordinator.activationRequestID) {
                handleActivationRequestIfNeeded()
            }
    }

    private func handleActivationRequestIfNeeded() {
        guard handledActivationRequestID != coordinator.activationRequestID else { return }

        handledActivationRequestID = coordinator.activationRequestID
        openWindow(id: "settings-window")
        coordinator.bringSettingsWindowToFront()
    }
}

private final class ExternalImageOpenCoordinator {
    static let shared = ExternalImageOpenCoordinator()

    private var suppressClipsManagerUntil: Date = .distantPast

    private init() {
        NotificationCenter.default.addObserver(
            forName: NSWindow.didBecomeMainNotification,
            object: nil,
            queue: .main
        ) { [weak self] note in
            guard let self,
                  self.isSuppressingClipsManager,
                  let window = note.object as? NSWindow,
                  self.isClipsManagerWindow(window) else { return }
            window.close()
        }
        NotificationCenter.default.addObserver(
            forName: NSWindow.didBecomeKeyNotification,
            object: nil,
            queue: .main
        ) { [weak self] note in
            guard let self,
                  self.isSuppressingClipsManager,
                  let window = note.object as? NSWindow,
                  self.isClipsManagerWindow(window) else { return }
            window.close()
        }
    }

    private let alwaysSupportedExtensions: Set<String> = ["png", "jpg", "jpeg"]
    private let webpTypeIdentifier = "org.webmproject.webp"

    private var decodableTypeIdentifiers: Set<String> {
        Set((CGImageSourceCopyTypeIdentifiers() as? [String]) ?? [])
    }

    private var supportsHEIC: Bool {
        decodableTypeIdentifiers.contains(UTType.heic.identifier)
    }

    private var supportsWebP: Bool {
        decodableTypeIdentifiers.contains(webpTypeIdentifier)
    }

    private var supportedExtensionsDescription: String {
        var values = ["PNG", "JPG", "JPEG"]
        if supportsHEIC {
            values.append("HEIC")
        }
        if supportsWebP {
            values.append("WebP")
        }
        return values.joined(separator: ", ")
    }

    @discardableResult
    func handleOpen(urls: [URL]) -> Bool {
        var opened = false

        for url in urls where isSupportedExtension(url) {
            opened = true
            beginClipsManagerSuppressionWindow()
            openInScreenshotEditor(url)
        }

        if !opened, let firstURL = urls.first {
            presentError("Unsupported image format for editor: \(firstURL.lastPathComponent). Supported types: \(supportedExtensionsDescription).")
        }

        return opened
    }

    private func isSupportedExtension(_ url: URL) -> Bool {
        guard url.isFileURL else { return false }

        let ext = url.pathExtension.lowercased()
        if alwaysSupportedExtensions.contains(ext) {
            return true
        }

        if ext == "heic" {
            return supportsHEIC
        }

        if ext == "webp" {
            return supportsWebP
        }

        return false
    }

    private func openInScreenshotEditor(_ url: URL) {
        guard NSImage(contentsOf: url) != nil else {
            presentError("Could not open \(url.lastPathComponent). The file may be corrupted or unsupported on this macOS version.")
            return
        }

        DispatchQueue.main.async {
            self.closeClipsManagerWindowsIfNeeded()
            NSApp.activate(ignoringOtherApps: true)
            ScreenshotEditorRegistry.shared.present(imageURL: url) { _ in }
        }
    }

    private var isSuppressingClipsManager: Bool {
        Date() <= suppressClipsManagerUntil
    }

    /// Closes the Clips Library that the system opens for a file handed to the app, now and for
    /// the next moments. The file opens in an editor of its own.
    func beginClipsManagerSuppressionWindow() {
        suppressClipsManagerUntil = Date().addingTimeInterval(3)
        closeClipsManagerWindowsIfNeeded()
    }

    private func isClipsManagerWindow(_ window: NSWindow) -> Bool {
        window.identifier?.rawValue == "clips-manager" || window.title == L10n.text("LibraryTitle")
    }

    private func closeClipsManagerWindowsIfNeeded() {
        for window in NSApp.windows where isClipsManagerWindow(window) {
            window.close()
        }
    }

    private func presentError(_ message: String) {
        Task { @MainActor in
            SaveService.shared.showError(message)
        }
    }
}
