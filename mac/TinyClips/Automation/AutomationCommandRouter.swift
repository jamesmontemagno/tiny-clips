import AppKit
import AVFoundation
import CryptoKit
import Foundation
import ImageIO
import UniformTypeIdentifiers
import Darwin

/// Runs contract commands against the app's services. Policy and approval have already passed.
@MainActor
final class AutomationCommandRouter {
    /// Contract commands this build implements. Everything else returns `not_supported`.
    static let supportedCommands = Set<String>([
        "app.status", "app.open", "recording.status", "library.list", "library.preview", "settings.get",
        "notifications.status", "notifications.requestPermission", "notifications.openSettings",
        "capture.targets", "capture.screenshot", "capture.ocr",
        "capture.scrolling.start", "capture.scrolling.stop", "capture.scrolling.status", "capture.scrolling.cancel",
        "recording.startVideo", "recording.startGif", "recording.stop", "recording.togglePause",
        "recording.restart", "recording.discard",
        "editor.open", "editor.list", "editor.closeAll", "editor.annotate", "editor.trim", "editor.saveFrame", "library.reveal", "library.copy", "settings.set",
        "library.delete", "library.export", "studio.projects.list", "studio.project.open", "studio.project.get", "studio.project.saveCopy",
        "studio.project.openFolder", "studio.project.delete",
        "studio.project.edit", "studio.zoom.suggest", "studio.export.options", "studio.export", "studio.export.audio",
        "studio.export.frame", "studio.export.start", "studio.export.status", "studio.export.cancel",
        "studio.timeline.get", "studio.timeline.import", "studio.timeline.insert", "studio.timeline.move",
        "studio.timeline.split", "studio.timeline.trim", "studio.timeline.transition", "studio.timeline.remove", "studio.timeline.record", "studio.timeline.audio",
        "studio.annotation.media.add",
        "studio.highlight.list", "studio.highlight.set", "studio.highlight.delete", "studio.highlight.export",
        "studio.captions.check", "studio.captions.import", "studio.captions.fix", "studio.captions.export",
    ]).union(planCommands)
        .union(styleCommands)
        .union(StudioAppleSpeech.isAvailable ? ["studio.captions.models", "studio.captions.generate"] : [])

    static let planCommands: Set<String> = [
        "studio.plan.get", "studio.plan.next", "studio.plan.create", "studio.plan.edit",
        "studio.plan.take.select", "studio.plan.take.delete", "studio.plan.segment.record", "studio.plan.segment.import",
        "studio.plan.template.list", "studio.plan.template.get", "studio.plan.template.save",
        "studio.plan.template.import", "studio.plan.template.export", "studio.plan.template.delete",
    ]

    static let styleCommands: Set<String> = [
        "studio.style.list", "studio.style.get", "studio.style.save", "studio.style.apply", "studio.style.delete",
        "screenshot.style.list", "screenshot.style.get", "screenshot.style.save", "screenshot.style.delete",
    ]

    private unowned let controller: AutomationController
    let studioStore: StudioProjectStore
    private let templateStore: StudioPlanTemplateStore
    let studioStyles: StudioStyleCatalog
    let screenshotStyles: ScreenshotLookCatalog
    private let exportJobs = AutomationExportJobs()

    func drainExportForQuit() -> Task<Void, Never>? {
        exportJobs.shutdown()
    }

    init(
        controller: AutomationController,
        studioStore: StudioProjectStore = .shared,
        templateStore: StudioPlanTemplateStore = .makeDefault(),
        studioStyles: StudioStyleCatalog? = nil,
        screenshotStyles: ScreenshotLookCatalog? = nil
    ) {
        self.controller = controller
        self.studioStore = studioStore
        self.templateStore = templateStore
        self.studioStyles = studioStyles ?? .shared
        self.screenshotStyles = screenshotStyles ?? .shared
    }

    private func captureManager() throws -> CaptureManager {
        guard let manager = controller.captureManager else {
            throw AutomationError(.busy, "Tiny Clips is still starting.")
        }
        return manager
    }

    func execute(
        command: String,
        params: [String: Any],
        clientName: String? = nil,
        validateAccess: @escaping @MainActor () throws -> Void = { try Task.checkCancellation() }
    ) async throws -> [String: Any] {
        switch command {
        case "app.status": return try appStatus()
        case "app.open": return try openWindow(params)
        case "recording.status": return try recordingStatus()
        case "library.list": return try await listLibrary(params)
        case "library.preview": return try await previewLibraryImage(params, validateAccess: validateAccess)
        case "settings.get": return try getSettings(params)
        case "settings.set": return try setSetting(params)
        case "notifications.status": return await notificationStatus()
        case "notifications.requestPermission":
            guard await PermissionManager.shared.requestNotificationPermission() else {
                throw AutomationError(.permissionRequired, "Enable notifications for TinyClips in macOS System Settings.")
            }
            return await notificationStatus()
        case "notifications.openSettings":
            guard PermissionManager.shared.openNotificationSettings() else {
                throw AutomationError(.internal, "Could not open macOS Notification Settings.")
            }
            return ["opened": true]
        case "capture.screenshot": return try await screenshot(params)
        case "capture.targets": return try await captureTargets(params)
        case "capture.ocr": return try await ocr(params)
        case "recording.startVideo": return try await startVideo(params)
        case "recording.startGif": return try await startGif(params)
        case "capture.scrolling.start": return try await startScrollingCapture(params)
        case "capture.scrolling.stop": return try await stopScrollingCapture()
        case "capture.scrolling.status": return try scrollingCaptureStatus()
        case "capture.scrolling.cancel": return try cancelScrollingCapture()
        case "recording.stop": return try stop()
        case "recording.togglePause": return try togglePause()
        case "recording.restart": return try await restart()
        case "recording.discard": return try discard()
        case "editor.open": return try await openEditor(params, validateAccess: validateAccess)
        case "editor.list":
            guard params.isEmpty else { throw AutomationError(.invalidParams, "editor.list takes no parameters.") }
            return ["editors": ScreenshotEditorRegistry.shared.listEditors()]
        case "editor.closeAll":
            guard params.isEmpty else { throw AutomationError(.invalidParams, "editor.closeAll takes no parameters.") }
            let registry = ScreenshotEditorRegistry.shared
            let result = try await registry.closeAll(mode: .safeOnly, validateAccess: validateAccess)
            return ["closed": result.closed, "remaining": registry.listEditors()]
        case "studio.projects.list": return try listStudioProjects(params)
        case "studio.project.open": return try openStudioProject(params)
        case "studio.project.openFolder", "studio.project.delete":
            let id = try Self.requiredString(params, "projectId")
            try validateAccess()
            do {
                if command == "studio.project.openFolder" {
                    try StudioMaintenance.openLibraryFolder(id: id)
                    return ["projectId": id, "opened": true]
                }
                try await StudioMaintenance.deleteLibraryProject(id: id)
                return ["projectId": id, "deleted": true]
            } catch StudioLibraryActionError.inUse {
                throw AutomationError(.busy, StudioLibraryActionError.inUse.localizedDescription)
            } catch CocoaError.fileNoSuchFile {
                throw AutomationError(.notFound, "No Studio project with ID \(id).")
            } catch StudioProjectError.invalidProject(let message) {
                throw AutomationError(.invalidParams, message)
            }
        case "studio.project.get": return try getStudioProject(params)
        case "studio.timeline.get", "studio.timeline.import", "studio.timeline.insert", "studio.timeline.move",
             "studio.timeline.split", "studio.timeline.trim", "studio.timeline.transition", "studio.timeline.remove", "studio.timeline.record", "studio.timeline.audio":
            do {
                return try await studioTimeline(command, params, clientName: clientName, validateAccess: validateAccess)
            } catch StudioProjectError.invalidProject(let message) {
                throw AutomationError(.invalidParams, message)
            } catch StudioProjectFolderError.missingFile(let name) {
                throw AutomationError(.notFound, "Studio source file \(name) is missing.")
            }
        case "studio.annotation.media.add":
            return try await addStudioAnnotationMedia(params, locations: { [unowned self] in
                (self.libraryDirectories(), RecentCaptureStore.shared.items.map(\.path))
            }, validateAccess: validateAccess)
        case _ where Self.highlightCommands.contains(command):
            return try await studioHighlight(command, params, validateAccess: validateAccess)
        case _ where Self.planCommands.contains(command):
            do {
                return try await studioPlan(command, params, clientName: clientName, validateAccess: validateAccess)
            } catch StudioLibraryActionError.inUse {
                throw AutomationError(.busy, StudioLibraryActionError.inUse.localizedDescription)
            } catch StudioProjectError.invalidProject(let message) {
                throw AutomationError(.invalidParams, message)
            } catch StudioProjectFolderError.missingFile(let name) {
                throw AutomationError(.notFound, "Studio source file \(name) is missing.")
            } catch StudioProjectFolderError.staleEdit {
                throw AutomationError(.conflict, Self.staleProjectMessage)
            } catch let error as StudioPlanTemplateStoreError {
                throw Self.automationError(for: error)
            } catch let error as StudioPlanTemplateInvalid {
                throw AutomationError(.invalidParams, error.field.isEmpty ? error.message : "\(error.field): \(error.message)")
            }
        case _ where Self.styleCommands.contains(command):
            return try styleCommand(command, params, validateAccess: validateAccess)
        case "studio.project.edit": return try editStudioProject(params)
        case "studio.project.saveCopy":
            try validateAccess()
            return try await saveStudioProjectCopy(params)
        case "studio.zoom.suggest": return try suggestStudioZooms(params)
        case "studio.export.options": return try studioExportOptions(params)
        case "studio.export": return try await exportStudioProject(params)
        case "studio.export.start": return try startStudioExportJob(params)
        case "studio.export.status", "studio.export.cancel": return try studioExportJob(command, params)
        case "studio.export.audio": return try await exportStudioAudio(params)
        case "studio.export.frame": return try await exportStudioFrame(params)
        case "studio.captions.check": return try checkStudioCaptions(params)
        case "studio.captions.models": return try await listCaptionModels()
        case "studio.captions.generate": return try await generateStudioCaptions(params)
        case "studio.captions.import": return try importStudioCaptions(params)
        case "studio.captions.fix": return try fixStudioCaptions(params)
        case "studio.captions.export": return try exportStudioCaptions(params)
        case "editor.annotate": return try await annotate(params, validateAccess: validateAccess)
        case "editor.trim": return try await trim(params)
        case "editor.saveFrame": return try await saveFrame(params)
        case "library.reveal": return try reveal(params)
        case "library.copy": return try copy(params)
        case "library.delete": return try await delete(params)
        case "library.export": return try await exportLibraryFile(params)
        default: throw AutomationError(.notSupported)
        }
    }

    // MARK: - Read

    private func notificationStatus() async -> [String: Any] {
        let state = await PermissionManager.shared.notificationPermissionState()
        return [
            "status": state.status,
            "alertsEnabled": state.alertsEnabled,
            "canRequest": state.canRequest
        ]
    }

    private func appStatus() throws -> [String: Any] {
        let manager = try captureManager()
        return [
            "app": "TinyClips",
            "version": AutomationController.appVersion,
            "platform": "macos",
            "build": AutomationController.buildFlavor,
            "recording": Self.recordingState(manager),
            "busy": Self.isBusy(manager),
            "automationEnabled": controller.isEnabled,
            "screenRecordingPermission": PermissionManager.shared.hasScreenRecordingPermission()
        ]
    }

    private func recordingStatus() throws -> [String: Any] {
        let manager = try captureManager()
        var result: [String: Any] = [
            "state": Self.recordingState(manager),
            "busy": Self.isBusy(manager),
            "microphone": manager.automationRecordingDevices.microphone,
            "camera": manager.automationRecordingDevices.camera
        ]
        if let error = manager.automationRecordingError {
            result["error"] = ["code": error.code.rawValue, "message": error.message]
        }
        if let take = manager.automationStudioTake {
            var studioTake: [String: Any] = ["takeProjectId": take.takeProjectID, "inserted": take.inserted]
            if let segment = manager.automationStudioTakeSegment {
                studioTake["segmentId"] = segment.segmentID
                studioTake["takeId"] = take.inserted ? (segment.takeID ?? NSNull()) : NSNull()
            }
            result["studioTake"] = studioTake
        }
        if let type = manager.activeRecordingType {
            result["kind"] = type == .gif ? "gif" : "video"
        }
        return result
    }

    static func recordingState(_ manager: CaptureManager) -> String {
        let state = manager.recordingLifecycle.phase.contractState
        // A screenshot or scrolling capture countdown has no recording take.
        if state == "idle", manager.isCountdownActive { return "countdown" }
        return state
    }

    private static func isBusy(_ manager: CaptureManager) -> Bool {
        manager.recordingLifecycle.phase != .idle || manager.isCaptureActionInProgress
    }

    private func openWindow(_ params: [String: Any]) throws -> [String: Any] {
        let window = try Self.requiredString(params, "window")
        let topic = try Self.guideTopic(window: window, value: params["guideTopic"])
        switch window {
        case "settings":
            guard AutomationWindowOpener.shared.open(id: "settings-window", title: AppChannel.current.settingsWindowTitle) else {
                throw AutomationError(.busy, "Tiny Clips is still starting.")
            }
        case "library":
            guard AutomationWindowOpener.shared.open(id: "clips-manager", title: L10n.text("LibraryTitle")) else {
                throw AutomationError(.busy, "Tiny Clips is still starting.")
            }
        case "guide":
            let selected = try captureManager().showGuide(topic: topic)
            return ["opened": window, "guideTopic": selected.rawValue]
        default:
            throw AutomationError(.invalidParams, "window must be settings, library, or guide.")
        }
        return ["opened": window]
    }

    static func guideTopic(window: String, value: Any?) throws -> GuideSection? {
        guard let value else { return nil }
        guard window == "guide" else {
            throw AutomationError(.invalidParams, "guideTopic is valid only when window is guide.")
        }
        guard let name = value as? String, let topic = GuideSection(rawValue: name) else {
            throw AutomationError(.invalidParams, "guideTopic must be capture, editor, recording, studio, library, agents, or help.")
        }
        return topic
    }

    private func listLibrary(_ params: [String: Any]) async throws -> [String: Any] {
        let directories = libraryDirectories()
        let recentPaths = RecentCaptureStore.shared.items.map(\.path)
        let tinyClipsOnly = CaptureSettings.shared.clipsManagerIgnoreNonTinyClipsFiles
        let items = await Task.detached(priority: .userInitiated) {
            AutomationLibrary.scan(
                directories: directories,
                extraPaths: recentPaths,
                tinyClipsOnly: tinyClipsOnly
            )
        }.value
        try Task.checkCancellation()
        return try AutomationLibrary.query(items, params: params, roots: directories)
    }

    private func libraryDirectories() -> [URL] {
        var seen = Set<String>()
        return [CaptureType.screenshot, .video, .gif]
            .map { SaveService.shared.outputDirectoryURL(for: $0) }
            .filter { seen.insert($0.standardizedFileURL.path).inserted }
    }

    private func previewLibraryImage(
        _ params: [String: Any], validateAccess: @escaping @MainActor () throws -> Void
    ) async throws -> [String: Any] {
        let edge: Int
        if let raw = params["maxDimension"] {
            guard let value = AutomationValue.int(raw) else { throw AutomationError(.invalidParams, "maxDimension must be an integer.") }
            edge = value
        } else { edge = 1600 }
        guard (256...2048).contains(edge) else { throw AutomationError(.invalidParams, "maxDimension must be between 256 and 2048.") }
        let url = try libraryFile(params)
        guard AutomationLibrary.kind(forPath: url.path) == "screenshot" else {
            throw AutomationError(.invalidParams, "Preview requires a saved screenshot.")
        }
        let resolved = url.resolvingSymlinksInPath()
        let values = try url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
        guard values.isRegularFile == true, values.isSymbolicLink == false else {
            throw AutomationError(.notFound, "That file is not an accessible saved Library screenshot.")
        }
        try validateAccess()
        let task = Task.detached(priority: .userInitiated) {
            try AutomationLibrary.preview(resolved, maxDimension: edge)
        }
        let preview = try await withTaskCancellationHandler {
            try await task.value
        } onCancel: {
            task.cancel()
        }
        try Task.checkCancellation()
        try validateAccess()
        return [
            "path": url.path, "mimeType": "image/png", "sourceWidth": preview.sourceWidth,
            "sourceHeight": preview.sourceHeight, "width": preview.width, "height": preview.height,
            "scaleX": Double(preview.width) / Double(preview.sourceWidth),
            "scaleY": Double(preview.height) / Double(preview.sourceHeight),
            "downscaled": preview.width != preview.sourceWidth || preview.height != preview.sourceHeight,
            "byteLength": preview.data.count, "data": preview.data.base64EncodedString()
        ]
    }

    // MARK: - Settings

    private func getSettings(_ params: [String: Any]) throws -> [String: Any] {
        if let key = params["key"] as? String {
            guard let setting = AutomationSetting.named(key) else {
                throw AutomationError(.invalidParams, "Unknown setting \(key). Call settings.get without a key to list them.")
            }
            return ["key": key, "value": setting.read(), "writable": setting.writable]
        }
        var values: [String: Any] = [:]
        for setting in AutomationSetting.all {
            values[setting.key] = setting.read()
        }
        return ["settings": values, "writable": AutomationSetting.all.filter(\.writable).map(\.key)]
    }

    private func setSetting(_ params: [String: Any]) throws -> [String: Any] {
        let key = try Self.requiredString(params, "key")
        guard let setting = AutomationSetting.named(key) else {
            throw AutomationError(.invalidParams, "Unknown setting \(key).")
        }
        guard let value = params["value"], !(value is NSNull) else {
            throw AutomationError(.invalidParams, "value is required.")
        }
        try setting.write(value)
        return ["key": key, "value": setting.read()]
    }

    // MARK: - Capture and recording

    private func requireIdle(_ manager: CaptureManager) throws {
        guard !Self.isBusy(manager) else {
            throw AutomationError(.busy, "Tiny Clips is already capturing or recording.")
        }
    }

    private func requireScreenRecordingPermission() throws {
        guard PermissionManager.shared.hasScreenRecordingPermission() else {
            throw AutomationError(.permissionRequired, "Screen Recording permission is not granted. Grant it in System Settings → Privacy & Security → Screen & System Audio Recording.")
        }
    }

    private func captureTargets(_ params: [String: Any]) async throws -> [String: Any] {
        let kind: String
        switch params["kind"] {
        case nil, is NSNull: kind = "all"
        case let value as String where ["all", "displays", "windows"].contains(value): kind = value
        default: throw AutomationError(.invalidParams, "kind must be all, displays, or windows.")
        }
        var result: [String: Any] = [:]
        if kind != "windows" {
            result["displays"] = AutomationCaptureEnvironment.displays().map(AutomationCaptureTargets.displayJSON)
        }
        if kind != "displays" {
            try requireScreenRecordingPermission()
            result["windows"] = try await AutomationCaptureEnvironment.windows().map(AutomationCaptureEnvironment.windowJSON)
        }
        return result
    }

    /// Captures an agent target with no picker, countdown, or editor.
    private func captureTargetImage(
        _ params: [String: Any],
        allowWindowArea: Bool = false
    ) async throws -> (image: CGImage, scaleFactor: CGFloat, target: AutomationCaptureTarget, windowArea: [String: Any]?) {
        let target = try AutomationCaptureTargets.parse(params, allowWindowArea: allowWindowArea)
        let manager = try captureManager()
        try requireIdle(manager)
        try requireScreenRecordingPermission()
        do {
            let captured = try await manager.performAutomationCapture {
                try await AutomationCaptureEnvironment.captureImage(target)
            }
            return (captured.image, captured.scaleFactor, target, captured.windowArea)
        } catch let error as AutomationError {
            throw error
        } catch {
            throw AutomationError(.internal, "Capture failed: \(CaptureError.automationMessage(error))")
        }
    }

    private func screenshot(_ params: [String: Any]) async throws -> [String: Any] {
        let manager = try captureManager()
        defer { manager.notifyStoreReviewCaptureWorkBecameIdle() }
        let captured = try await captureTargetImage(params, allowWindowArea: true)
        let url: URL
        do {
            url = try ScreenshotCapture.saveImage(
                captured.image,
                to: SaveService.shared.generateURL(for: .screenshot),
                scaleFactor: captured.scaleFactor
            )
        } catch {
            throw AutomationError(.internal, "Could not save the screenshot: \(CaptureError.automationMessage(error))")
        }
        CaptureAnalyticsStore.shared.recordCapture(.screenshot)
        SaveService.shared.handleSavedFile(url: url, type: .screenshot)
        var result: [String: Any] = [
            "path": url.path,
            "mode": captured.target.modeName,
            "width": captured.image.width,
            "height": captured.image.height,
        ]
        if let windowArea = captured.windowArea {
            result["windowArea"] = windowArea
        }
        return result
    }

    private func ocr(_ params: [String: Any]) async throws -> [String: Any] {
        let manager = try captureManager()
        defer { manager.notifyStoreReviewCaptureWorkBecameIdle() }
        let captured = try await captureTargetImage(params)
        do {
            switch try await TextRecognitionService.recognizeText(in: captured.image) {
            case .success(let text): return ["text": text]
            case .noTextFound: return ["text": ""]
            }
        } catch {
            throw AutomationError(.internal, "Text recognition failed: \(error.localizedDescription)")
        }
    }

    private func annotate(_ params: [String: Any], validateAccess: @MainActor () throws -> Void) async throws -> [String: Any] {
        if let unknown = params.keys.first(where: { $0 != "path" && $0 != "annotations" }) {
            throw AutomationError(.invalidParams, "Unknown parameter \(unknown).")
        }
        func resolveImage(_ path: String) throws -> URL {
            guard !path.utf8.contains(0), ["png", "jpg", "jpeg", "webp"].contains((path as NSString).pathExtension.lowercased()) else {
                throw AutomationError(.invalidParams, "Use an absolute PNG, JPEG or WebP path.")
            }
            return try Self.studioOverlayMediaURL(path: path, kind: .image, directories: libraryDirectories(),
                                                  recentPaths: RecentCaptureStore.shared.items.map(\.path))
        }
        let hasImages = (params["annotations"] as? [[String: Any]])?.contains { $0["type"] as? String == "image" } == true
        let source = try hasImages ? resolveImage(Self.requiredString(params, "path")) : existingFile(params)
        guard AutomationLibrary.kind(forPath: source.path) == "screenshot" else {
            throw AutomationError(.invalidParams, "editor.annotate works on screenshot images only.")
        }
        let rendered = try await AutomationAnnotations.render(sourceURL: source, annotationsJSON: params["annotations"],
                                                               resolveImage: resolveImage, validateAccess: validateAccess) { fileExtension in
            SaveService.shared.generateURL(for: .screenshot, fileExtension: fileExtension, stemSuffix: "annotated")
        }
        SaveService.shared.handleSavedFile(url: rendered.url, type: .screenshot)
        return [
            "path": rendered.url.path,
            "sourcePath": source.path,
            "annotationsApplied": rendered.count,
        ]
    }

    private func trim(_ params: [String: Any]) async throws -> [String: Any] {
        if let unknown = params.keys.first(where: { !["path", "start", "end", "removeAudio"].contains($0) }) {
            throw AutomationError(.invalidParams, "Unknown parameter \(unknown).")
        }
        let source = try existingFile(params)
        guard let start = AutomationValue.double(params["start"]),
              let end = AutomationValue.double(params["end"]) else {
            throw AutomationError(.invalidParams, "start and end are required numbers of seconds.")
        }
        var removeAudio = false
        if let value = params["removeAudio"] {
            guard let bool = AutomationValue.bool(value) else {
                throw AutomationError(.invalidParams, "removeAudio must be true or false.")
            }
            removeAudio = bool
        }

        let result: AutomationMediaEditing.TrimResult
        let type: CaptureType
        switch AutomationLibrary.kind(forPath: source.path) {
        case "video":
            result = try await AutomationMediaEditing.trimVideo(source: source, start: start, end: end, removeAudio: removeAudio)
            type = .video
        case "gif":
            guard !removeAudio else {
                throw AutomationError(.invalidParams, "removeAudio applies to videos only.")
            }
            result = try AutomationMediaEditing.trimGif(source: source, start: start, end: end)
            type = .gif
        default:
            throw AutomationError(.invalidParams, "editor.trim works on videos and GIFs only.")
        }
        SaveService.shared.handleSavedFile(url: result.url, type: type)
        var response: [String: Any] = [
            "path": result.url.path,
            "sourcePath": source.path,
            "start": result.range.start,
            "end": result.range.end,
        ]
        if let frameCount = result.frameCount {
            response["frameCount"] = frameCount
        }
        return response
    }

    private func saveFrame(_ params: [String: Any]) async throws -> [String: Any] {
        if let unknown = params.keys.first(where: { !["path", "time", "frame"].contains($0) }) {
            throw AutomationError(.invalidParams, "Unknown parameter \(unknown).")
        }
        let source = try existingFile(params)
        let time = try params["time"].map { value -> Double in
            guard let number = AutomationValue.double(value) else {
                throw AutomationError(.invalidParams, "time must be a number of seconds.")
            }
            return number
        }
        let frame = try params["frame"].map { value -> Int in
            guard let number = AutomationValue.int(value) else {
                throw AutomationError(.invalidParams, "frame must be an integer.")
            }
            return number
        }
        guard (time == nil) != (frame == nil) else {
            throw AutomationError(.invalidParams, "Pass exactly one of time or frame.")
        }

        let result: AutomationMediaEditing.FrameResult
        switch AutomationLibrary.kind(forPath: source.path) {
        case "video":
            guard let time else {
                throw AutomationError(.invalidParams, "Videos take time in seconds; frame applies to GIFs only.")
            }
            result = try await AutomationMediaEditing.saveVideoFrame(source: source, time: time)
        case "gif":
            result = try AutomationMediaEditing.saveGifFrame(source: source, time: time, frame: frame)
        default:
            throw AutomationError(.invalidParams, "editor.saveFrame works on videos and GIFs only.")
        }
        SaveService.shared.handleSavedFile(url: result.url, type: .screenshot)
        var response: [String: Any] = [
            "path": result.url.path,
            "sourcePath": source.path,
            "time": result.time,
        ]
        if let index = result.frame {
            response["frame"] = index
        }
        return response
    }

    private func startVideo(
        _ params: [String: Any],
        validateStart: @escaping @MainActor () throws -> Void = {},
        segmentID: String? = nil,
        segmentScript: String? = nil,
        onStudioSegment: (@MainActor (String) async throws -> Void)? = nil
    ) async throws -> [String: Any] {
        var studio = false
        if let value = params["studio"] {
            guard let bool = AutomationValue.bool(value) else {
                throw AutomationError(.invalidParams, "studio must be true or false.")
            }
            studio = bool
        }
        let manager = try captureManager()
        try requireIdle(manager)
        try requireScreenRecordingPermission()
        let settings = CaptureSettings.shared
        let devices = try AutomationRecordingDevices.resolve(
            params,
            savedMicrophone: settings.recordMicrophone,
            savedCamera: settings.webcamEnabled,
            microphoneAuthorized: AVCaptureDevice.authorizationStatus(for: .audio) == .authorized,
            cameraAuthorized: AVCaptureDevice.authorizationStatus(for: .video) == .authorized
        )
        let targetRequest = try AutomationCaptureTargets.parse(
            AutomationRecordingDevices.targetParameters(from: params),
            allowWindowArea: true
        )
        let target = try await manager.resolveAutomationCaptureTarget(targetRequest)
        try validateStart()
        try await manager.startAutomationVideoRecording(forStudio: studio, target: target, devices: devices,
                                                        validateStart: validateStart, segmentID: segmentID,
                                                        segmentScript: segmentScript, onStudioSegment: onStudioSegment)
        var result: [String: Any] = ["started": true, "studio": studio]
        if let selection = target.windowAreaSelection {
            result["windowArea"] = AutomationCaptureTargets.windowAreaJSON(selection)
        }
        return result
    }

    private func startGif(_ params: [String: Any]) async throws -> [String: Any] {
        let manager = try captureManager()
        try requireIdle(manager)
        try requireScreenRecordingPermission()
        let targetRequest = try AutomationCaptureTargets.parse(params, allowWindowArea: true)
        let target = try await manager.resolveAutomationCaptureTarget(targetRequest)
        try await manager.startAutomationGifRecording(target: target)
        var result: [String: Any] = ["started": true]
        if let selection = target.windowAreaSelection {
            result["windowArea"] = AutomationCaptureTargets.windowAreaJSON(selection)
        }
        return result
    }

    private func startScrollingCapture(_ params: [String: Any]) async throws -> [String: Any] {
        let manager = try captureManager()
        try requireIdle(manager)
        try requireScreenRecordingPermission()
        var request = try AutomationCaptureTargets.parse(params)
        // Scrolling stitches visible display pixels, not a window's off-screen backing surface.
        if case .window(let id) = request { request = .windowArea(windowID: id) }
        let target = try await manager.resolveAutomationCaptureTarget(request)
        try await manager.startAutomationScrollingCapture(region: target.region)
        return ["started": true]
    }

    private func stopScrollingCapture() async throws -> [String: Any] {
        let manager = try captureManager()
        let url = try await manager.stopAutomationScrollingCapture()
        return ["path": url.path]
    }

    private func scrollingCaptureStatus() throws -> [String: Any] {
        let status = try captureManager().automationScrollingCaptureStatus
        return ["state": status.state, "active": status.active, "stopping": status.stopping, "frameCount": status.frameCount]
    }

    private func cancelScrollingCapture() throws -> [String: Any] {
        try captureManager().cancelAutomationScrollingCapture()
        return ["cancelled": true]
    }

    private func requireRecording(_ manager: CaptureManager) throws {
        guard manager.isRecording else {
            throw AutomationError(.busy, "No recording is in progress.")
        }
    }

    private func stop() throws -> [String: Any] {
        let manager = try captureManager()
        try requireRecording(manager)
        manager.stopRecording()
        return ["stopped": true]
    }

    private func togglePause() throws -> [String: Any] {
        let manager = try captureManager()
        try requireRecording(manager)
        try manager.togglePauseRecording(forAutomation: true)
        return ["paused": manager.isRecordingPaused]
    }

    private func restart() async throws -> [String: Any] {
        let manager = try captureManager()
        try requireRecording(manager)
        try await manager.restartRecording(forAutomation: true)
        return ["restarted": true]
    }

    private func discard() throws -> [String: Any] {
        let manager = try captureManager()
        if !manager.isStudioSegmentCountdown { try requireRecording(manager) }
        manager.discardRecording()
        return ["discarded": true]
    }

    // MARK: - Files

    private func existingFile(_ params: [String: Any]) throws -> URL {
        let path = try Self.requiredString(params, "path")
        let url = URL(fileURLWithPath: (path as NSString).expandingTildeInPath).standardizedFileURL
        guard FileManager.default.fileExists(atPath: url.path) else {
            throw AutomationError(.notFound, "No file at \(url.path).")
        }
        return url
    }

    /// Delete and export act only on captures the library shows, never on arbitrary files.
    private func libraryFile(_ params: [String: Any]) throws -> URL {
        let url = try existingFile(params)
        let resolved = url.resolvingSymlinksInPath().path
        let inLibraryFolder = libraryDirectories().contains { directory in
            let folder = directory.resolvingSymlinksInPath().path
            return (resolved as NSString).deletingLastPathComponent == folder
        }
        let isRecent = RecentCaptureStore.shared.items.contains {
            URL(fileURLWithPath: $0.path).resolvingSymlinksInPath().path == resolved
        }
        guard (inLibraryFolder || isRecent), AutomationLibrary.kind(forPath: resolved) != nil else {
            throw AutomationError(.notFound, "\(url.lastPathComponent) is not a capture in the Tiny Clips library.")
        }
        return url
    }

    private func openEditor(_ params: [String: Any], validateAccess: () throws -> Void) async throws -> [String: Any] {
        let standardResult = try Self.standardEditorOpenRequested(params["resultFormat"])
        if let value = params["studio"] {
            guard let studio = AutomationValue.bool(value) else {
                throw AutomationError(.invalidParams, "studio must be true or false.")
            }
            if studio {
                let path = try Self.requiredString(params, "path")
                let candidate = URL(fileURLWithPath: path)
                guard StudioVideoFile.supports(candidate) else {
                    throw AutomationError(.invalidParams, "studio=true requires an MP4 or MOV video.")
                }
                let url = try libraryFile(params)
                try validateAccess()
                guard try await StudioWindowRegistry.shared.openVideo(at: url, validateAccess: validateAccess) else {
                    throw AutomationError(.internal, "This video could not be opened in Studio.")
                }
                return Self.editorOpenResult(url, editor: "studio", standard: standardResult)
            }
        }
        let url = try existingFile(params)
        let manager = try captureManager()
        if url.pathExtension.lowercased() == StudioProjectStore.projectFileExtension
            || StudioProjectStore.shared.isSavedProjectFolder(url) {
            StudioWindowRegistry.shared.openProjectFile(at: url)
            return Self.editorOpenResult(url, editor: "studio", standard: standardResult)
        }
        let editor: String
        let type: CaptureType
        switch AutomationLibrary.kind(forPath: url.path) {
        case "screenshot": type = .screenshot; editor = "screenshot"
        case "video": type = .video; editor = "videoTrimmer"
        case "gif": type = .gif; editor = "gifTrimmer"
        default:
            throw AutomationError(.invalidParams, "Tiny Clips cannot edit .\(url.pathExtension) files.")
        }
        manager.openRecentCapture(RecentCaptureItem(path: url.path, type: type))
        return Self.editorOpenResult(url, editor: editor, standard: standardResult)
    }

    static func standardEditorOpenRequested(_ value: Any?) throws -> Bool {
        guard let value, !(value is NSNull) else { return false }
        switch value as? String {
        case "standard": return true
        case "legacy": return false
        default: throw AutomationError(.invalidParams, "resultFormat must be legacy or standard.")
        }
    }

    static func editorOpenResult(_ url: URL, editor: String, standard: Bool) -> [String: Any] {
        if standard { return ["opened": true, "path": url.path, "editor": editor] }
        return ["opened": url.path, "editor": editor]
    }

    // MARK: - Studio

    private func studioProject(_ id: String) throws -> StudioProject {
        guard studioStore.exists(id: id) else {
            throw AutomationError(.notFound, "No Studio project with ID \(id).")
        }
        return try studioStore.load(id: id)
    }

    func currentStudioProject(_ id: String) throws -> StudioProject {
        if let viewModel = StudioWindowRegistry.shared.automationViewModel(forProjectID: id) {
            guard let project = viewModel.automationProjectSnapshot() else {
                throw AutomationError(.busy, "The Studio project is not ready for agent control.")
            }
            return project
        }
        return try studioProject(id)
    }

    private func currentStudioTimelineImportSource(_ id: String) throws -> StudioProject {
        if let viewModel = StudioWindowRegistry.shared.automationViewModel(forProjectID: id) {
            guard let project = viewModel.timelineImportSnapshot() else {
                throw AutomationError(.busy, "The Studio project is not ready for agent control.")
            }
            return project
        }
        return try studioProject(id)
    }

    private func listStudioProjects(_ params: [String: Any]) throws -> [String: Any] {
        let limit = params["limit"] as? Int ?? 20
        guard (1...100).contains(limit) else {
            throw AutomationError(.invalidParams, "limit must be a whole number from 1 to 100.")
        }
        return Self.studioProjectListResult(from: try StudioProjectStore.shared.listLibraryProjects(), limit: limit)
    }

    static func studioProjectListResult(from listing: StudioProjectListing, limit: Int) -> [String: Any] {
        var projects: [(id: String, activity: Date, value: [String: Any])] = listing.summaries.map { summary in
            var value: [String: Any] = [
                "projectId": summary.id,
                "name": summary.name,
                "createdAt": StudioJSON.timestampString(from: summary.createdAt),
                "lastOpenedAt": StudioJSON.timestampString(from: summary.lastOpenedAt),
                "isDraft": summary.isDraft,
                "isFlat": summary.isFlat,
                "keepSources": summary.keepSources,
                "sourceExists": summary.sourceExists,
                "isPlanned": summary.isPlanned,
                "isPlanOnly": summary.isPlanOnly,
                "isReadable": true
            ]
            if let takeOf = summary.takeOf {
                value["takeOf"] = ["projectId": takeOf.projectID, "name": takeOf.name]
            }
            return (id: summary.id, activity: max(summary.createdAt, summary.lastOpenedAt), value: value)
        }
        projects.append(contentsOf: listing.unreadable.map { project in
            (
                id: project.id,
                activity: project.createdAt,
                value: [
                    "projectId": project.id,
                    "name": "Unreadable project",
                    "createdAt": StudioJSON.timestampString(from: project.createdAt),
                    "isReadable": false
                ]
            )
        })
        let ordered = projects
            .sorted {
                $0.activity == $1.activity ? $0.id < $1.id : $0.activity > $1.activity
            }
            .prefix(limit)
            .map(\.value)
        return ["projects": ordered]
    }

    private func getStudioProject(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let project = try currentStudioProject(id)
        return [
            "project": try studioProjectObject(project),
            "revision": try studioProjectRevision(project)
        ]
    }

    private func openStudioProject(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        if StudioWindowRegistry.shared.automationViewModel(forProjectID: id) == nil {
            _ = try currentStudioProject(id)
        }
        StudioWindowRegistry.shared.open(projectID: id)
        return ["projectId": id, "opened": true]
    }

    static func studioProjectCopyDestination(
        name: String,
        videoFolder: URL,
        projectDirectory: URL,
        fileManager: FileManager = .default
    ) throws -> URL {
        guard StudioJSON.isPlainFileName(name), !name.contains("\0") else {
            throw AutomationError(.invalidParams, "folderName must be a plain folder name.")
        }
        let root = videoFolder.standardizedFileURL.resolvingSymlinksInPath()
        let project = projectDirectory.standardizedFileURL.resolvingSymlinksInPath()
        var isDirectory: ObjCBool = false
        guard fileManager.fileExists(atPath: root.path, isDirectory: &isDirectory), isDirectory.boolValue else {
            throw AutomationError(.internal, "The configured video-save folder does not exist.")
        }
        guard root.path != project.path, !root.path.hasPrefix(project.path + "/") else {
            throw AutomationError(.invalidParams, "The video folder cannot be inside the Studio project.")
        }
        return root.appendingPathComponent(name, isDirectory: true)
    }

    private func saveStudioProjectCopy(_ params: [String: Any]) async throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let name = try Self.requiredString(params, "folderName")
        let store = StudioProjectStore.shared
        let project = try currentStudioProject(id)
        let paths = try store.paths(for: project)
        let folder = try Self.studioProjectCopyDestination(
            name: name,
            videoFolder: SaveService.shared.outputDirectoryURL(for: .video),
            projectDirectory: paths.projectDirectory
        )
        if let viewModel = StudioWindowRegistry.shared.automationViewModel(forProjectID: id),
           !viewModel.prepareAutomationProjectSave() {
            throw AutomationError(.busy, "The Studio project is not ready to save.")
        }
        do {
            try await Task.detached(priority: .utility) {
                try store.exportProjectFolder(id: id, to: folder)
            }.value
        } catch StudioProjectFolderError.destinationExists {
            throw AutomationError(.invalidParams, "The project folder already exists; choose a new name.")
        } catch {
            throw AutomationError(.internal, "Studio could not save this project: \(error.localizedDescription)")
        }
        let file = folder.appendingPathComponent(name).appendingPathExtension(StudioProjectStore.projectFileExtension)
        return ["projectId": id, "folderPath": folder.path, "projectFile": file.path]
    }

    private func editStudioProject(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let expectedModifiedAt = try Self.requiredString(params, "expectedModifiedAt")
        let expectedRevision = try Self.requiredString(params, "expectedRevision")
        guard let patch = params["patch"] as? [String: Any],
              !patch.isEmpty,
              Set(patch.keys).isSubset(of: Self.studioEditableProjectKeys)
        else {
            throw AutomationError(.invalidParams, "patch must contain editable Studio project properties only.")
        }

        let current = try currentStudioProject(id)
        guard StudioJSON.timestampString(from: current.modifiedAt) == expectedModifiedAt,
              try studioProjectRevision(current) == expectedRevision
        else {
            throw AutomationError(.conflict, "The Studio project changed since it was read. Get it again before editing.")
        }

        let recording = StudioTimelineEditing.singleRecording(from: current)
        if recording == nil && Set(patch.keys) != ["canvas"] {
            throw AutomationError(.notSupported, "Only the project canvas can be patched globally on a multi-clip project; other fields are clip-local.")
        }
        try Self.validateAnnotationLenses(in: patch)
        try Self.validatePointerEffects(in: patch)
        try Self.validateMarkDefaults(in: patch)
        let updated: StudioProject
        do {
            let edited: StudioProject
            if let recording, current.schemaVersion >= StudioOverlaySource.minimumSchemaVersion, current.overlaySources != nil {
                // A clip's view keeps the manifest's image and video overlays, which only v4 allows. It is
                // read back in the shape studio.project.get returns, then made the clip's view again.
                var local = try applyingStudioPatch(patch, to: current)
                local.schemaVersion = recording.schemaVersion
                local.mediaSources = nil
                local.timeline = nil
                local.plan = nil
                edited = local
            } else {
                edited = try applyingStudioPatch(patch, to: recording ?? current)
            }
            updated = Self.recordingEdit(edited, in: current)
            _ = try StudioTimelineMap(project: updated)
        } catch {
            throw AutomationError(.invalidParams, "The Studio patch is invalid: \(error.localizedDescription)")
        }
        let saved = try saveStudioEdit(updated, replacing: current)
        return [
            "project": try studioProjectObject(saved),
            "revision": try studioProjectRevision(saved)
        ]
    }

    /// Put a source-local edit back into its clip, keeping the manifest's defaults, IDs and media.
    private static func recordingEdit(_ edited: StudioProject, in manifest: StudioProject) -> StudioProject {
        guard manifest.schemaVersion >= 2, edited.schemaVersion == 1 else { return edited }
        var draft = StudioEditorModel(project: manifest)
        draft.applyWithoutUndoStep { $0 = edited }
        return draft.manifest
    }

    /// Saves an edit: through the undo history of an open editor, and directly otherwise.
    func saveStudioEdit(_ updated: StudioProject, replacing current: StudioProject) throws -> StudioProject {
        guard let viewModel = StudioWindowRegistry.shared.automationViewModel(forProjectID: current.id) else {
            guard let saved = try studioStore.save(updated, replacing: current) else {
                throw AutomationError(.conflict, "The Studio project changed while applying the edit. Read it again.")
            }
            return saved
        }
        guard viewModel.applyAutomationProject(updated, expectedModifiedAt: current.modifiedAt) else {
            throw AutomationError(.conflict, "The Studio project changed or became unavailable while applying the edit.")
        }
        // A successful commit owns staged files, even if the editor has started refreshing its preview.
        return viewModel.manifest ?? updated
    }

    /// The project an edit is to change, when it is still the one the agent read.
    func checkedStudioProject(_ params: [String: Any], id: String) throws -> StudioProject {
        let expectedModifiedAt = try Self.requiredString(params, "expectedModifiedAt")
        let expectedRevision = try Self.requiredString(params, "expectedRevision")
        let current = try currentStudioProject(id)
        guard StudioJSON.timestampString(from: current.modifiedAt) == expectedModifiedAt,
              try studioProjectRevision(current) == expectedRevision
        else {
            throw AutomationError(.conflict, Self.staleProjectMessage)
        }
        return current
    }

    static let staleProjectMessage = "The Studio project changed since it was read. Get it again before editing."

    private static func captionFindingsObject(_ findings: [StudioCaptionFinding]) -> [String: Any] {
        [
            "findings": findings.map { ["cue": $0.cue, "kind": $0.kind.rawValue, "canFix": $0.canFix] as [String: Any] },
            "summary": StudioCaptionQuality.summary(findings)
        ]
    }

    private func checkStudioCaptions(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let project = try Self.requireSingleSource(currentStudioProject(id))
        var result = Self.captionFindingsObject(
            StudioCaptionQuality.check(project.captions.cues, sourceDuration: project.sources.screen.duration)
        )
        result["projectId"] = id
        result["cueCount"] = project.captions.cues.count
        return result
    }

    /// What the times of imported captions count from: `recording` unless the agent says otherwise.
    nonisolated static func captionTiming(_ params: [String: Any]) throws -> StudioCaptionTiming {
        guard let value = params["timing"] else { return .recording }
        guard let name = value as? String, let timing = StudioCaptionTiming(rawValue: name) else {
            throw AutomationError(.invalidParams, "timing must be recording or editedVideo.")
        }
        return timing
    }

    private func importStudioCaptions(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let current = try checkedStudioProject(params, id: id)
        var recording = try Self.requireSingleSource(current)
        let contents = StudioCaptionFiles.read(
            try Self.requiredString(params, "text"),
            timing: try Self.captionTiming(params),
            timeMap: StudioTimeMap(sourceDuration: recording.sources.screen.duration, edits: recording.edits)
        )
        guard !contents.cues.isEmpty else {
            throw AutomationError(.invalidParams, "No captions could be read from that text.")
        }
        recording.captions.language = nil
        recording.captions.cues = contents.cues.inTimeOrder()
        let saved = try saveStudioEdit(Self.recordingEdit(recording, in: current), replacing: current)
        return [
            "project": try studioProjectObject(saved),
            "revision": try studioProjectRevision(saved),
            "cueCount": contents.cues.count,
            "skipped": contents.skippedBlocks
        ]
    }

    private func listCaptionModels() async throws -> [String: Any] {
        guard StudioAppleSpeech.isAvailable else {
            throw AutomationError(.notSupported, StudioCaptionText.needsNewerMac)
        }
        let languages = await StudioAppleSpeech.languages()
        let systemLanguage = await StudioAppleSpeech.language(equivalentTo: nil)
        return [
            "models": [[
                "id": StudioAppleSpeech.modelID,
                "name": "Apple Speech",
                "size": "built into macOS",
                "guidance": "For the language you choose",
                "installed": languages.first { $0.id == systemLanguage }?.isInstalled ?? false,
                "languages": languages.map { ["id": $0.id, "name": $0.name, "installed": $0.isInstalled] as [String: Any] },
                "systemLanguage": systemLanguage ?? NSNull(),
            ] as [String: Any]],
            "selected": StudioAppleSpeech.modelID,
        ]
    }

    private func generateStudioCaptions(_ params: [String: Any]) async throws -> [String: Any] {
        guard StudioAppleSpeech.isAvailable else {
            throw AutomationError(.notSupported, StudioCaptionText.needsNewerMac)
        }
        let id = try Self.requiredString(params, "projectId")
        let current = try checkedStudioProject(params, id: id)
        let recording = try Self.requireSingleSource(current)
        if let model = params["model"] as? String, model != StudioAppleSpeech.modelID {
            throw AutomationError(.invalidParams, "On a Mac, captions are generated with \(StudioAppleSpeech.modelID), and not \(model).")
        }

        let requestedLanguage = (params["language"] as? String).flatMap { $0.isEmpty ? nil : $0 }
        guard let language = await StudioAppleSpeech.language(equivalentTo: requestedLanguage) else {
            throw AutomationError(.invalidParams, "This Mac cannot listen for \(requestedLanguage ?? "the system's language"). Use studio.captions.models to see the languages it can.")
        }
        let isInstalled = await StudioAppleSpeech.languages().first { $0.id == language }?.isInstalled ?? false
        guard isInstalled || params["allowModelDownload"] as? Bool == true else {
            throw AutomationError(.invalidParams, "This Mac does not have \(language) yet. Set allowModelDownload to true to have macOS download it.")
        }

        let heard: StudioGeneratedCaptions
        do {
            let paths = try studioStore.paths(for: recording)
            if current.schemaVersion >= 2 { try Self.requireRecordingFile(paths.screenURL) }
            heard = try await StudioAppleSpeechCaptionGenerator().generate(
                project: recording,
                paths: paths,
                language: language,
                progress: { _ in }
            )
        } catch let error as StudioCaptionGenerationError {
            throw AutomationError(.internal, error.message)
        }
        // Nothing heard leaves the captions as they were, as in the editor.
        guard !heard.cues.isEmpty else {
            throw AutomationError(.internal, StudioCaptionGenerationError.noSpeech.message)
        }

        // It took a while. The cues are in source time, so an edit made meanwhile is kept: the
        // open editor's, with what is being typed in it, or else the saved project.
        StudioWindowRegistry.shared.automationViewModel(forProjectID: id)?.commitCaptionText()
        let latest = try currentStudioProject(id)
        var updated = try Self.requireSingleSource(latest)
        guard current.timeline?.clips.first?.sourceId == latest.timeline?.clips.first?.sourceId,
              recording.sources.screen.file == updated.sources.screen.file else {
            throw AutomationError(.conflict, "The recording changed during caption generation.")
        }
        updated.captions.language = heard.language
        updated.captions.cues = heard.cues.inTimeOrder()
        let saved = try saveStudioEdit(Self.recordingEdit(updated, in: latest), replacing: latest)
        return [
            "project": try studioProjectObject(saved),
            "revision": try studioProjectRevision(saved),
            "cueCount": heard.cues.count,
            "language": heard.language ?? NSNull(),
            "model": StudioAppleSpeech.modelID,
        ]
    }

    private func fixStudioCaptions(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let current = try checkedStudioProject(params, id: id)
        var recording = try Self.requireSingleSource(current)
        let duration = recording.sources.screen.duration
        let fixes = StudioCaptionQuality.fix(recording.captions.cues, sourceDuration: duration)
        var saved = current
        if fixes.applied > 0 {
            recording.captions.cues = fixes.cues
            saved = try saveStudioEdit(Self.recordingEdit(recording, in: current), replacing: current)
        }
        var result = Self.captionFindingsObject(StudioCaptionQuality.check(recording.captions.cues, sourceDuration: duration))
        result["project"] = try studioProjectObject(saved)
        result["revision"] = try studioProjectRevision(saved)
        result["applied"] = fixes.applied
        return result
    }

    private func exportStudioCaptions(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let rawPath = try Self.requiredString(params, "outputPath")
        let outputURL = URL(fileURLWithPath: (rawPath as NSString).expandingTildeInPath).standardizedFileURL
        let outputDirectory = SaveService.shared.outputDirectoryURL(for: .video).resolvingSymlinksInPath()
        guard let format = StudioCaptionFormat(path: outputURL.path),
              outputURL.deletingLastPathComponent().resolvingSymlinksInPath() == outputDirectory
        else {
            throw AutomationError(.invalidParams, "outputPath must be an .srt or .vtt file directly inside the configured video folder.")
        }
        guard FileManager.default.fileExists(atPath: outputDirectory.path) else {
            throw AutomationError(.internal, "The configured video-save folder does not exist.")
        }
        guard !FileManager.default.fileExists(atPath: outputURL.path) else {
            throw AutomationError(.invalidParams, "The export destination already exists; choose a new filename.")
        }

        StudioWindowRegistry.shared.automationViewModel(forProjectID: id)?.commitCaptionText()
        let project = try Self.requireSingleSource(currentStudioProject(id))
        let captions = StudioCaptionResolver.resolve(project: project)
        guard !captions.isEmpty else {
            throw AutomationError(.invalidParams, "This video has no captions to export.")
        }
        do {
            try Data(StudioCaptionFiles.write(format, captions).utf8).write(to: outputURL, options: .withoutOverwriting)
        } catch {
            throw AutomationError(.internal, "Captions could not be written: \(error.localizedDescription)")
        }
        return ["projectId": id, "path": outputURL.path, "captionCount": captions.count]
    }

    private func suggestStudioZooms(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let current = try currentStudioProject(id)
        let project = try Self.requireSingleSource(current)
        let events: StudioEvents
        if current.schemaVersion == 1 {
            events = try studioStore.loadEvents(id: id)
        } else if project.sources.events != nil {
            let url = try studioStore.paths(for: project).eventsURL
            try Self.requireRecordingFile(url)
            events = try StudioJSON.makeDecoder().decode(StudioEvents.self, from: Data(contentsOf: url))
        } else {
            events = StudioEvents()
        }
        let suggestions = StudioLayoutResolver.suggestZooms(project: project, events: events)
        return [
            "projectId": id,
            "suggestions": try studioJSONValue(suggestions),
            "count": suggestions.count
        ]
    }

    private static func requireRecordingFile(_ url: URL) throws {
        let values = try url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
        guard values.isRegularFile == true, values.isSymbolicLink == false,
              try url.deletingLastPathComponent().resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink == false else {
            throw AutomationError(.notFound, "The recording file is not available inside the project.")
        }
    }

    /// What was asked for, and for what was not (left out or null), the choice last made in the
    /// Export popover.
    static func studioExportChoice(_ params: [String: Any], saved: StudioExportChoice = CaptureSettings.shared.studioExportChoice) throws -> StudioExportChoice {
        var choice = saved
        if let asked = params["resolution"], !(asked is NSNull) {
            guard let id = asked as? String, let resolution = StudioExportResolution(rawValue: id) else {
                let ids = StudioExportResolution.allCases.map(\.rawValue).joined(separator: ", ")
                throw AutomationError(.invalidParams, "resolution must be one of: \(ids).")
            }
            choice.resolution = resolution
        }
        if let asked = params["quality"], !(asked is NSNull) {
            guard let id = asked as? String, let quality = StudioExportQuality(rawValue: id) else {
                let ids = StudioExportQuality.allCases.map(\.rawValue).joined(separator: ", ")
                throw AutomationError(.invalidParams, "quality must be one of: \(ids).")
            }
            choice.quality = quality
        }
        return choice
    }

    private func studioExportOptions(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let project = try currentStudioProject(id)
        let isHEVC = CaptureSettings.shared.videoCodec == .hevc
        let options = try StudioExportOptionsModel(project: project, timelineMap: StudioTimelineMap(project: project),
                                                   isHEVC: isHEVC, saved: Self.studioExportChoice(params))
        return [
            "projectId": id,
            "resolution": options.choice.resolution.rawValue,
            "quality": options.choice.quality.rawValue,
            "width": Int(options.size.width),
            "height": Int(options.size.height),
            "canvasWidth": Int(options.naturalWidth),
            "canvasHeight": Int(options.naturalHeight),
            "codec": isHEVC ? "hevc" : "h264",
            "resolutions": options.resolutions.map { option in
                [
                    "id": option.resolution.rawValue,
                    "label": option.resolution.label,
                    "width": Int(option.width),
                    "height": Int(option.height),
                ] as [String: Any]
            },
            "qualities": options.qualities.map { option in
                [
                    "id": option.quality.rawValue,
                    "label": option.quality.label,
                    "videoBitrate": option.videoBitrate,
                    "estimatedBytes": option.estimatedBytes,
                ] as [String: Any]
            },
        ]
    }

    /// An export whose parameters, project, and destination have been checked, and that renders
    /// when `render` is called. The project counts as in use until the render ends.
    private struct PreparedStudioExport {
        let projectID: String
        let outputPath: String
        let render: AutomationExportJobs.Render
        let publish: AutomationExportJobs.Publish
    }

    /// Both closures own this staging directory and the source lease, including when the job
    /// is rejected or cancelled before its first turn on the main actor.
    private final class StagedStudioMovie {
        private let lease: StudioProjectStore.ExportLease
        private let directory: URL
        var url: URL { directory.appendingPathComponent("export.mp4") }

        init(outputURL: URL, lease: StudioProjectStore.ExportLease) throws {
            self.lease = lease
            directory = try FileManager.default.url(
                for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: outputURL, create: true)
        }

        deinit {
            do { try FileManager.default.removeItem(at: directory) }
            catch { NSLog("Studio could not remove export staging folder: %@", error.localizedDescription) }
        }
    }

    private func exportStudioProject(_ params: [String: Any]) async throws -> [String: Any] {
        let export = try prepareStudioExport(params)
        let result = try await export.render { _ in }
        try Task.checkCancellation()
        try export.publish()
        return result
    }

    /// `studio.export.start`: checks the export as `studio.export` does, then renders it as a job.
    private func startStudioExportJob(_ params: [String: Any]) throws -> [String: Any] {
        // Check first: preparing an export saves the project in an open editor.
        guard !exportJobs.hasRunningJob else {
            throw AutomationError(.busy, "Another Studio export job is running. Wait for it with studio.export.status, or cancel it.")
        }
        let export = try prepareStudioExport(params)
        return try exportJobs.start(projectID: export.projectID, outputPath: export.outputPath,
                                    publish: export.publish, render: export.render)
    }

    private func prepareStudioExport(_ params: [String: Any]) throws -> PreparedStudioExport {
        let id = try Self.requiredString(params, "projectId")
        let store = studioStore
        let lease = store.acquireExportLease(id: id)
        let planOnlyMessage = "This plan has nothing recorded yet. Record a segment of the plan before exporting."
        if (try? currentStudioProject(id))?.isPlanOnly == true { throw AutomationError(.invalidParams, planOnlyMessage) }
        let choice = try Self.studioExportChoice(params)
        let rawPath = try Self.requiredString(params, "outputPath")
        let outputURL = URL(fileURLWithPath: (rawPath as NSString).expandingTildeInPath).standardizedFileURL
        let outputDirectory = SaveService.shared.outputDirectoryURL(for: .video).resolvingSymlinksInPath()
        guard outputURL.pathExtension.lowercased() == "mp4",
              outputURL.deletingLastPathComponent().resolvingSymlinksInPath() == outputDirectory
        else {
            throw AutomationError(.invalidParams, "outputPath must be an MP4 directly inside the configured video folder.")
        }
        guard FileManager.default.fileExists(atPath: outputDirectory.path) else {
            throw AutomationError(.internal, "The configured video-save folder does not exist.")
        }
        let destination = try StudioExportDestination(url: outputURL)
        guard destination.size == nil else {
            throw AutomationError(.invalidParams, "The export destination already exists; choose a new filename.")
        }

        let project: StudioProject
        let events: StudioEvents
        if let viewModel = StudioWindowRegistry.shared.automationViewModel(forProjectID: id) {
            guard let prepared = viewModel.prepareAutomationExport() else {
                throw AutomationError(.busy, "The Studio project is not ready to export.")
            }
            project = prepared.0
            events = prepared.1
        } else {
            project = try studioProject(id)
            events = try store.loadEvents(id: id)
        }
        guard !project.isPlanOnly else { throw AutomationError(.invalidParams, planOnlyMessage) }
        let step = try Self.automationStep(project, params)
        let movie = step?.movie ?? project
        guard !StudioFinishedCaptionTrack.wouldDrawStale(movie) else {
            throw AutomationError(.conflict, StudioFinishedCaptionTrack.reviewMessage)
        }
        let paths = try store.paths(for: project)
        let resolvedOutput = outputURL.resolvingSymlinksInPath()
        let sourcePaths = [paths.screenURL.resolvingSymlinksInPath().path]
            + [paths.cameraURL].compactMap { $0?.resolvingSymlinksInPath().path }
        guard !sourcePaths.contains(resolvedOutput.path),
              !resolvedOutput.path.hasPrefix(paths.projectDirectory.resolvingSymlinksInPath().path + "/")
        else {
            throw AutomationError(.invalidParams, "The export destination cannot be inside the Studio project or overwrite a source recording.")
        }

        let natural = StudioCanvasMath.naturalCanvas(project: movie)
        let size = StudioExportPresets.size(naturalWidth: natural.width, naturalHeight: natural.height, resolution: choice.resolution)
        let resolution = StudioExportPresets.effective(naturalWidth: natural.width, naturalHeight: natural.height, resolution: choice.resolution)
        let codec = CaptureSettings.shared.videoCodec
        let staged = try StagedStudioMovie(outputURL: outputURL, lease: lease)
        let render: AutomationExportJobs.Render = { progress in
            do {
                let exported = try await StudioExporter.export(
                    project: movie,
                    events: events,
                    paths: paths,
                    outputURL: staged.url,
                    renderSize: CGSize(width: size.width, height: size.height),
                    codec: codec,
                    quality: choice.quality,
                    onProgress: progress
                )
                var result: [String: Any] = [
                    "projectId": id,
                    "path": outputURL.path,
                    "resolution": resolution.rawValue,
                    "quality": choice.quality.rawValue,
                    "width": Int(size.width),
                    "height": Int(size.height),
                    "codec": exported.codec.rawValue,
                ]
                if let step {
                    result["segmentId"] = step.segmentID
                    result["narration"] = step.narrationIDs
                }
                return result
            } catch {
                throw AutomationError(.internal, "Studio export failed: \(error.localizedDescription)")
            }
        }
        let publish: AutomationExportJobs.Publish = {
            do {
                try destination.commit(staged: staged.url)
            } catch {
                guard FileManager.default.fileExists(atPath: outputURL.path) else { throw error }
                throw AutomationError(.invalidParams, "The export destination already exists; choose a new filename.")
            }
            // A step is not an export of the project's edit (studio-project-format.md section 17.7).
            if step == nil { _ = try store.recordExport(id: id, path: outputURL.path) }
            SaveService.shared.handleSavedFile(url: outputURL, type: .video)
        }
        return PreparedStudioExport(projectID: id, outputPath: outputURL.path, render: render, publish: publish)
    }

    /// `studio.export.status` and `studio.export.cancel`.
    private func studioExportJob(_ command: String, _ params: [String: Any]) throws -> [String: Any] {
        let jobID = try Self.requiredString(params, "jobId")
        return command == "studio.export.cancel"
            ? try exportJobs.cancel(jobID: jobID)
            : try exportJobs.status(jobID: jobID)
    }

    /// The format the extension of an audio export's path asks for. MP3 is written only on
    /// Windows: macOS has no MP3 encoder.
    static func studioAudioExportFormat(outputURL: URL) throws -> StudioAudioExportFormat {
        switch StudioAudioExportFileKind(pathExtension: outputURL.pathExtension) {
        case .format(let format):
            return format
        case .mp3:
            throw AutomationError(.notSupported, "MP3 export is available on Windows; use .m4a or .wav on a Mac.")
        case .unsupported:
            throw AutomationError(.invalidParams, "outputPath must be an M4A or WAV file directly inside the configured video folder.")
        }
    }

    /// The bitrate preset asked for, or for none (left out or null) the one last chosen in
    /// Export Audio.
    static func studioAudioExportQuality(
        _ params: [String: Any],
        saved: StudioExportQuality = CaptureSettings.shared.studioAudioExportChoice.quality
    ) throws -> StudioExportQuality {
        guard let asked = params["quality"], !(asked is NSNull) else { return saved }
        guard let id = asked as? String, let quality = StudioExportQuality(rawValue: id) else {
            let ids = StudioExportQuality.allCases.map(\.rawValue).joined(separator: ", ")
            throw AutomationError(.invalidParams, "quality must be one of: \(ids).")
        }
        return quality
    }

    /// `studio.export.audio`: the sound of a whole export, to a new M4A or WAV. The file is not
    /// recorded as an export of the project and is not added to the Library.
    private func exportStudioAudio(_ params: [String: Any]) async throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let planOnlyMessage = "This plan has nothing recorded yet. Record a segment of the plan before exporting."
        let noSoundMessage = StudioExporter.Error.noSound.errorDescription ?? "This project has no sound to export."
        if (try? currentStudioProject(id))?.isPlanOnly == true { throw AutomationError(.invalidParams, planOnlyMessage) }
        let rawPath = try Self.requiredString(params, "outputPath")
        let outputURL = URL(fileURLWithPath: (rawPath as NSString).expandingTildeInPath).standardizedFileURL
        let format = try Self.studioAudioExportFormat(outputURL: outputURL)
        let quality = try Self.studioAudioExportQuality(params)
        let outputDirectory = SaveService.shared.outputDirectoryURL(for: .video).resolvingSymlinksInPath()
        guard outputURL.deletingLastPathComponent().resolvingSymlinksInPath() == outputDirectory else {
            throw AutomationError(.invalidParams, "outputPath must be an M4A or WAV file directly inside the configured video folder.")
        }
        guard FileManager.default.fileExists(atPath: outputDirectory.path) else {
            throw AutomationError(.internal, "The configured video-save folder does not exist.")
        }
        guard !FileManager.default.fileExists(atPath: outputURL.path) else {
            throw AutomationError(.invalidParams, "The export destination already exists; choose a new filename.")
        }

        let project: StudioProject
        let events: StudioEvents
        if let viewModel = StudioWindowRegistry.shared.automationViewModel(forProjectID: id) {
            guard let prepared = viewModel.prepareAutomationExport() else {
                throw AutomationError(.busy, "The Studio project is not ready to export.")
            }
            project = prepared.0
            events = prepared.1
        } else {
            project = try studioProject(id)
            events = try StudioProjectStore.shared.loadEvents(id: id)
        }
        guard !project.isPlanOnly else { throw AutomationError(.invalidParams, planOnlyMessage) }
        guard StudioAudioExportPresets.hasSound(project) else { throw AutomationError(.invalidParams, noSoundMessage) }
        let store = StudioProjectStore.shared
        let paths = try store.paths(for: project)
        let resolvedOutput = outputURL.resolvingSymlinksInPath()
        let sourcePaths = [paths.screenURL.resolvingSymlinksInPath().path]
            + [paths.cameraURL].compactMap { $0?.resolvingSymlinksInPath().path }
        guard !sourcePaths.contains(resolvedOutput.path),
              !resolvedOutput.path.hasPrefix(paths.projectDirectory.resolvingSymlinksInPath().path + "/")
        else {
            throw AutomationError(.invalidParams, "The export destination cannot be inside the Studio project or overwrite a source recording.")
        }

        do {
            // Written beside the destination first and moved into place only when complete, and
            // never over a file that appeared in the meantime.
            let destination = try StudioExportDestination(url: outputURL)
            let exported = try await StudioExporter.exportAudio(
                project: project,
                events: events,
                paths: paths,
                outputURL: outputURL,
                format: format,
                quality: quality,
                destination: destination
            )
            let qualityID: String? = format.hasQuality ? quality.rawValue : nil
            let bitrate: Int? = format.hasQuality ? StudioAudioExportPresets.bitrate(quality) : nil
            return [
                "projectId": id,
                "path": outputURL.path,
                "format": format.rawValue,
                "quality": qualityID.map { $0 as Any } ?? NSNull(),
                "bitrate": bitrate.map { $0 as Any } ?? NSNull(),
                "durationSeconds": exported.duration,
                "sampleRate": StudioAudioExportPresets.sampleRate,
                "channels": StudioAudioExportPresets.channels,
            ]
        } catch StudioExporter.Error.noSound {
            throw AutomationError(.invalidParams, noSoundMessage)
        } catch StudioExporter.Error.wavTooLarge {
            throw AutomationError(.invalidParams, StudioExporter.Error.wavTooLarge.errorDescription ?? "")
        } catch {
            throw AutomationError(.internal, "Studio audio export failed: \(error.localizedDescription)")
        }
    }

    /// Where `studio.export.frame` writes its PNG: a .png directly inside the video folder that
    /// does not exist yet.
    static func studioFrameOutputURL(rawPath: String, videoFolder: URL) throws -> URL {
        let outputURL = URL(fileURLWithPath: (rawPath as NSString).expandingTildeInPath).standardizedFileURL
        guard outputURL.pathExtension.lowercased() == "png",
              outputURL.deletingLastPathComponent().resolvingSymlinksInPath() == videoFolder.resolvingSymlinksInPath()
        else {
            throw AutomationError(.invalidParams, "outputPath must be a PNG directly inside the configured video folder.")
        }
        guard !FileManager.default.fileExists(atPath: outputURL.path) else {
            throw AutomationError(.invalidParams, "The export destination already exists; choose a new filename.")
        }
        return outputURL
    }

    /// The `time` asked for `studio.export.frame`, seconds into a finished video of `duration`.
    static func studioFrameTime(_ value: Any?, duration: Double) throws -> Double {
        guard let time = AutomationValue.double(value), time.isFinite, time >= 0, time <= duration else {
            let length = String(format: "%.1f", duration.isFinite ? max(0, duration) : 0)
            throw AutomationError(.invalidParams, "time must be from 0 up to the video's length (\(length) s).")
        }
        return time
    }

    /// `studio.export.frame`: one finished frame, drawn as `studio.export` draws it, to a new PNG.
    /// The file is not recorded as an export of the project and is not added to the Library.
    private func exportStudioFrame(_ params: [String: Any]) async throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let planOnlyMessage = "This plan has nothing recorded yet. Record a segment of the plan before exporting."
        if (try? currentStudioProject(id))?.isPlanOnly == true { throw AutomationError(.invalidParams, planOnlyMessage) }
        let rawPath = try Self.requiredString(params, "outputPath")
        let outputDirectory = SaveService.shared.outputDirectoryURL(for: .video).resolvingSymlinksInPath()
        let outputURL = try Self.studioFrameOutputURL(rawPath: rawPath, videoFolder: outputDirectory)
        guard FileManager.default.fileExists(atPath: outputDirectory.path) else {
            throw AutomationError(.internal, "The configured video-save folder does not exist.")
        }

        let project: StudioProject
        let events: StudioEvents
        if let viewModel = StudioWindowRegistry.shared.automationViewModel(forProjectID: id) {
            guard let prepared = viewModel.prepareAutomationExport() else {
                throw AutomationError(.busy, "The Studio project is not ready to export.")
            }
            project = prepared.0
            events = prepared.1
        } else {
            project = try studioProject(id)
            events = try StudioProjectStore.shared.loadEvents(id: id)
        }
        guard !project.isPlanOnly else { throw AutomationError(.invalidParams, planOnlyMessage) }
        let store = StudioProjectStore.shared
        let paths = try store.paths(for: project)
        let time = try Self.studioFrameTime(
            params["time"], duration: StudioDemoKitSnapshot(project: project, events: events, paths: paths).duration
        )
        guard !StudioFinishedCaptionTrack.wouldDrawStale(project) else {
            throw AutomationError(.conflict, StudioFinishedCaptionTrack.reviewMessage)
        }
        let resolvedOutput = outputURL.resolvingSymlinksInPath()
        let sourcePaths = [paths.screenURL.resolvingSymlinksInPath().path]
            + [paths.cameraURL].compactMap { $0?.resolvingSymlinksInPath().path }
        guard !sourcePaths.contains(resolvedOutput.path),
              !resolvedOutput.path.hasPrefix(paths.projectDirectory.resolvingSymlinksInPath().path + "/")
        else {
            throw AutomationError(.invalidParams, "The export destination cannot be inside the Studio project or overwrite a source recording.")
        }

        // Written beside the destination first and moved into place only when complete, and
        // never over a file that appeared in the meantime.
        let staged = outputURL.deletingLastPathComponent().appendingPathComponent(".\(UUID().uuidString).png")
        defer { try? FileManager.default.removeItem(at: staged) }
        do {
            let destination = try StudioExportDestination(url: outputURL)
            let image = try await StudioFrameExport.frame(project: project, events: events, paths: paths, at: time)
            let data = try await StudioDemoKitFiles.png(image)
            try data.write(to: staged, options: .withoutOverwriting)
            do {
                try destination.commit(staged: staged)
            } catch {
                guard FileManager.default.fileExists(atPath: outputURL.path) else { throw error }
                throw AutomationError(.invalidParams, "The export destination already exists; choose a new filename.")
            }
            return [
                "projectId": id,
                "path": outputURL.path,
                "time": time,
                "width": image.width,
                "height": image.height,
            ]
        } catch let error as AutomationError {
            throw error
        } catch StudioExporter.Error.staleFinishedCaptions {
            throw AutomationError(.conflict, StudioFinishedCaptionTrack.reviewMessage)
        } catch StudioExporter.Error.planOnly {
            throw AutomationError(.invalidParams, planOnlyMessage)
        } catch {
            throw AutomationError(.internal, "Studio frame export failed: \(error.localizedDescription)")
        }
    }

    /// The movie for `studio.export` with a `segmentId`, or nil for the whole project.
    static func automationStep(
        _ project: StudioProject,
        _ params: [String: Any]
    ) throws -> (segmentID: String, narrationIDs: [String], movie: StudioProject)? {
        guard let raw = params["segmentId"] else {
            if params["captions"] != nil || params["includeNarration"] != nil {
                throw AutomationError(.invalidParams, "includeNarration and captions are only used with segmentId.")
            }
            return nil
        }
        guard let segmentID = raw as? String, !segmentID.isEmpty else {
            throw AutomationError(.invalidParams, "segmentId must be a non-empty string.")
        }
        guard let found = StudioSegmentExport.find(project, segmentID: segmentID) else {
            throw AutomationError(.invalidParams, StudioSegmentExport.ineligibleMessage)
        }
        let narration = params["includeNarration"] as? Bool == true ? found.overlappingNarration.map(\.id) : []
        var movie = try StudioSegmentExport.build(project, segmentID: segmentID, narrationIDs: Set(narration)).project
        if params["captions"] as? Bool == false {
            movie = StudioFinishedCaptionTrack.omittingForMovie(movie)
        } else if StudioFinishedCaptionTrack.wouldDrawStale(movie) {
            throw AutomationError(.conflict,
                "The finished captions were reviewed for the full video, not this step. Export it with captions false, or review the step in Studio.")
        }
        return (segmentID, narration, movie)
    }

    private static let studioEditableProjectKeys: Set<String> = [
        "canvas", "screen", "camera", "scenes", "zooms", "edits", "audio", "overlays", "captions"
    ]

    static func validatePointerEffects(in patch: [String: Any]) throws {
        guard let overlays = patch["overlays"] as? [String: Any] else { return }
        func validate(_ name: String, switches: [String], ranges: [String: ClosedRange<Double>]) throws {
            guard let raw = overlays[name] else { return }
            guard let settings = raw as? [String: Any] else {
                throw AutomationError(.invalidParams, "overlays.\(name) must be an object.")
            }
            for key in switches where settings[key] != nil && AutomationValue.bool(settings[key]) == nil {
                throw AutomationError(.invalidParams, "overlays.\(name).\(key) must be true or false.")
            }
            for (key, range) in ranges where settings[key] != nil {
                guard let value = AutomationValue.double(settings[key]), range.contains(value) else {
                    throw AutomationError(.invalidParams, "overlays.\(name).\(key) must be between \(range.lowerBound) and \(range.upperBound).")
                }
            }
        }
        try validate("cursor", switches: ["enabled", "clickBounce", "hideWhenIdle"], ranges: [
            "size": StudioPointer.smallestSize...StudioPointer.largestSize, "smoothing": 0...1,
            "idleDelay": StudioPointer.shortestIdleDelay...StudioPointer.longestIdleDelay,
            "clickBounceAmount": StudioPointer.smallestBounceAmount...StudioPointer.largestBounceAmount,
        ])
        try validate("clicks", switches: ["enabled"], ranges: [
            "size": StudioStyle.clickSizeRange, "strokeWidth": StudioStyle.clickStrokeWidthRange,
            "opacity": StudioStyle.clickOpacityRange, "duration": StudioStyle.clickDurationRange,
        ])
        func validateChoice(_ name: String, key: String, choices: [String]) throws {
            guard let settings = overlays[name] as? [String: Any], let raw = settings[key] else { return }
            guard let text = raw as? String, choices.contains(text) else {
                throw AutomationError(.invalidParams, "overlays.\(name).\(key) must be one of \(choices.joined(separator: ", ")).")
            }
        }
        try validateChoice("clicks", key: "style", choices: StudioClickStyle.allCases.map(\.rawValue))
        try validateChoice("cursor", key: "clickBounceStyle", choices: StudioClickBounceStyle.allCases.map(\.rawValue))
        if let clicks = overlays["clicks"] as? [String: Any], let color = clicks["color"] {
            guard let hex = color as? String, hex.utf8.count == 7, StudioMarkDefaults.normalizedColor(hex) != nil else {
                throw AutomationError(.invalidParams, "overlays.clicks.color must be a #RRGGBB color.")
            }
        }
    }

    static func validateAnnotationLenses(in patch: [String: Any]) throws {
        guard let overlays = patch["overlays"] as? [String: Any], let items = overlays["annotations"] as? [Any] else { return }
        var spotlights: [(start: Double, end: Double)] = []
        for case let item as [String: Any] in items {
            try validateSpotlight(item)
            if (item["kind"] as? String) == StudioAnnotationKind.spotlight {
                let start = AutomationValue.double(item["start"]) ?? 0
                let end = AutomationValue.double(item["end"]) ?? 0
                // Section 6.10: two spotlights of a clip never show at the same time.
                if spotlights.contains(where: { start < $0.end && $0.start < end }) {
                    throw AutomationError(.invalidParams, "Spotlights cannot overlap in time; only one spotlight can show at once.")
                }
                spotlights.append((start, end))
            }
            try validateAnnotationShape(item)
            guard item["zoom"] != nil || item["diameter"] != nil || item["glassOptics"] != nil else { continue }
            let kind = item["kind"] as? String ?? StudioAnnotationKind.arrow
            guard StudioAnnotationKind.isKnown(kind) else { continue }
            guard kind == StudioAnnotationKind.magnify else {
                throw AutomationError(.invalidParams, "zoom, diameter and glassOptics are only used by magnify.")
            }
            if let value = item["zoom"] {
                guard let zoom = AutomationValue.double(value), zoom.isFinite, MagnifyLens.zoomRange.contains(CGFloat(zoom)) else {
                    throw AutomationError(.invalidParams, "Lens zoom must be between 1 and 5.")
                }
            }
            if let value = item["diameter"] {
                guard let diameter = AutomationValue.double(value), diameter.isFinite, (StudioAnnotation.minimumLensDiameter...1).contains(diameter) else {
                    throw AutomationError(.invalidParams, "Lens diameter must be between 0.05 and 1.")
                }
            }
            if let value = item["glassOptics"], AutomationValue.bool(value) == nil {
                throw AutomationError(.invalidParams, "glassOptics must be true or false.")
            }
        }
    }

    /// A spotlight's opening is a rectangle or an ellipse, its tint `#RRGGBB`, how strongly it tints
    /// a number from 0 to 1, and whether it covers the background true or false. Only a spotlight uses them.
    private static func validateSpotlight(_ item: [String: Any]) throws {
        let keys = ["spotlightShape", "spotlightColor", "spotlightOpacity", "spotlightIncludeBackground"]
        let given = keys.filter { item[$0] != nil }
        guard !given.isEmpty else { return }
        let kind = item["kind"] as? String ?? StudioAnnotationKind.arrow
        if StudioAnnotationKind.isKnown(kind), kind != StudioAnnotationKind.spotlight {
            throw AutomationError(.invalidParams, "\(given[0]) is only used by spotlight.")
        }
        if let value = item["spotlightShape"] {
            guard let name = value as? String, StudioSpotlightShape(rawValue: name) != nil else {
                throw AutomationError(.invalidParams, "spotlightShape must be rectangle or ellipse.")
            }
        }
        if let value = item["spotlightColor"] {
            guard let hex = value as? String, hex.utf8.count == 7, StudioAnnotationGeometry.customColor(hex) != nil else {
                throw AutomationError(.invalidParams, "spotlightColor must be a #RRGGBB color.")
            }
        }
        if let value = item["spotlightOpacity"] {
            guard let opacity = AutomationValue.double(value), opacity.isFinite, (0...1).contains(opacity) else {
                throw AutomationError(.invalidParams, "spotlightOpacity must be a number from 0 to 1.")
            }
        }
        if let value = item["spotlightIncludeBackground"], AutomationValue.bool(value) == nil {
            throw AutomationError(.invalidParams, "spotlightIncludeBackground must be true or false.")
        }
    }

    /// A star's points and pointiness, a polygon's sides, and the fill opacity of text, a pointer and
    /// a line: numbers, on the kinds that use them. A pointer's style is one of its three looks, and a
    /// callout's shape one of its three outlines. A fade is 0 to 3 seconds on any kind; a redaction
    /// keeps it but never fades.
    /// Values out of range are clamped when the annotation is drawn.
    private static func validateAnnotationShape(_ item: [String: Any]) throws {
        let fields: [(key: String, kinds: [String], message: String)] = [
            ("starPoints", [StudioAnnotationKind.star], "star"),
            ("starInnerRatio", [StudioAnnotationKind.star], "star"),
            ("polygonSides", [StudioAnnotationKind.polygon], "polygon"),
            ("fillOpacity", [StudioAnnotationKind.text, StudioAnnotationKind.pointer, StudioAnnotationKind.line], "text, pointer and line"),
        ]
        let kind = item["kind"] as? String ?? StudioAnnotationKind.arrow
        _ = try AutomationAnnotations.gradient(item, "strokeGradient", in: kind,
                                               supported: StudioAnnotationKind.isShape(kind) || StudioAnnotationKind.isStroke(kind))
        _ = try AutomationAnnotations.gradient(item, "fillGradient", in: kind, supported: StudioAnnotationKind.isFillable(kind))
        if StudioAnnotationKind.isKnown(kind), let value = item["arrowBend"] {
            guard let bend = AutomationValue.double(value), bend.isFinite, (-1...1).contains(bend) else {
                throw AutomationError(.invalidParams, "arrowBend must be a number from -1 to 1.")
            }
        }
        for field in fields {
            guard let value = item[field.key], !(value is NSNull) else { continue }
            if StudioAnnotationKind.isKnown(kind), !field.kinds.contains(kind) {
                throw AutomationError(.invalidParams, "\(field.key) is only used by \(field.message).")
            }
            guard let number = AutomationValue.double(value), number.isFinite else {
                throw AutomationError(.invalidParams, "\(field.key) must be a number.")
            }
        }
        for key in ["fadeIn", "fadeOut"] {
            guard let value = item[key], !(value is NSNull) else { continue }
            guard let seconds = AutomationValue.double(value), seconds.isFinite,
                  (0...StudioAnnotationFade.maximum).contains(seconds) else {
                throw AutomationError(.invalidParams, "\(key) must be a number from 0 to 3 seconds.")
            }
        }
        if let style = item["pointerStyle"], !(style is NSNull) {
            if StudioAnnotationKind.isKnown(kind), kind != StudioAnnotationKind.pointer {
                throw AutomationError(.invalidParams, "pointerStyle is only used by pointer.")
            }
            guard let name = style as? String, PointerAnnotationStyle(rawValue: name) != nil else {
                throw AutomationError(.invalidParams, "pointerStyle must be arrow, hand or text.")
            }
        }
        // Only a callout has a shape: on any other kind it is left out of the project, not refused.
        if let shape = item["calloutShape"], !(shape is NSNull) {
            guard let name = shape as? String, CalloutShape(rawValue: name) != nil else {
                throw AutomationError(.invalidParams, "calloutShape must be rectangle, oval or thought.")
            }
        }
    }

    private func applyingStudioPatch(_ patch: [String: Any], to project: StudioProject) throws -> StudioProject {
        var object = try studioProjectObject(project)
        Self.clearEmptyMarkDefaults(in: patch, from: &object)
        Self.mergeStudioJSON(patch, into: &object)
        let data = try JSONSerialization.data(withJSONObject: object)
        return try StudioJSON.makeDecoder().decode(StudioProject.self, from: data)
    }

    private func studioProjectObject(_ project: StudioProject) throws -> [String: Any] {
        // Mirror the recording's effective settings for existing clients. The revision
        // always describes the original manifest, not this response.
        var response = project
        if project.schemaVersion >= 2, let recording = StudioTimelineEditing.singleRecording(from: project) {
            response = recording
            response.schemaVersion = project.schemaVersion
            response.mediaSources = project.mediaSources
            response.timeline = project.timeline
        }
        let data = try StudioJSON.makeEncoder().encode(response)
        guard let object = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            throw AutomationError(.internal, "Studio project serialization did not produce an object.")
        }
        return object
    }

    func studioProjectRevision(_ project: StudioProject) throws -> String {
        let data = try StudioJSON.makeEncoder().encode(project)
        return SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
    }

    private func studioJSONValue<T: Encodable>(_ value: T) throws -> Any {
        let data = try StudioJSON.makeEncoder().encode(value)
        return try JSONSerialization.jsonObject(with: data, options: [.fragmentsAllowed])
    }

    private static func mergeStudioJSON(_ patch: [String: Any], into target: inout [String: Any]) {
        for (key, value) in patch {
            if let patchObject = value as? [String: Any], var targetObject = target[key] as? [String: Any] {
                mergeStudioJSON(patchObject, into: &targetObject)
                target[key] = targetObject
            } else {
                target[key] = value
            }
        }
    }

    private func reveal(_ params: [String: Any]) throws -> [String: Any] {
        let url = try existingFile(params)
        NSWorkspace.shared.activateFileViewerSelecting([url])
        return ["revealed": url.path]
    }

    private func copy(_ params: [String: Any]) throws -> [String: Any] {
        let url = try existingFile(params)
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        guard pasteboard.writeObjects([url as NSURL]) else {
            throw AutomationError(.internal, "Could not copy the file to the clipboard.")
        }
        return ["copied": url.path]
    }

    private func delete(_ params: [String: Any]) async throws -> [String: Any] {
        let url = try libraryFile(params)
        do {
            let trashed = try await NSWorkspace.shared.recycle([url])
            RecentCaptureStore.shared.remove(url: url)
            ClipMetadataStore.shared.remove(path: url.path)
            return ["deleted": url.path, "trashPath": trashed[url]?.path ?? NSNull()]
        } catch {
            throw AutomationError(.internal, "Could not move \(url.lastPathComponent) to the Trash: \(error.localizedDescription)")
        }
    }

    private func exportLibraryFile(_ params: [String: Any]) async throws -> [String: Any] {
        let source = try libraryFile(params)
        let rawPath = try Self.requiredString(params, "outputPath")
        let folders = libraryDirectories()
        // Large recordings or slow capture folders must not block the main actor while copying.
        let destination = try await Task.detached(priority: .userInitiated) { () throws -> URL in
            let destination = try Self.libraryExportDestination(
                source: source,
                rawOutputPath: rawPath,
                folders: folders
            )
            do {
                try FileManager.default.copyItem(at: source, to: destination)
            } catch let error as CocoaError where error.code == .fileWriteFileExists {
                throw AutomationError(.conflict, "The export destination already exists; choose a new filename.")
            } catch {
                throw AutomationError(.internal, "Could not export \(source.lastPathComponent): \(error.localizedDescription)")
            }
            return destination
        }.value
        return ["path": source.path, "outputPath": destination.path]
    }

    /// Checks a `library.export` destination: a new file directly inside one of the capture
    /// `folders`, with the source's extension. Returns the standardized destination URL.
    nonisolated static func libraryExportDestination(
        source: URL,
        rawOutputPath: String,
        folders: [URL],
        itemExists: (String) -> Bool = { (try? FileManager.default.attributesOfItem(atPath: $0)) != nil }
    ) throws -> URL {
        let expanded = (rawOutputPath as NSString).expandingTildeInPath
        guard expanded.hasPrefix("/") else {
            throw AutomationError(.invalidParams, "outputPath must be an absolute path.")
        }
        let outputURL = URL(fileURLWithPath: expanded).standardizedFileURL
        let name = outputURL.lastPathComponent
        guard !expanded.hasSuffix("/"), !name.isEmpty, name != "/", !name.hasPrefix(".") else {
            throw AutomationError(.invalidParams, "outputPath must end in a file name.")
        }
        let sourceExtension = source.pathExtension.lowercased()
        guard !sourceExtension.isEmpty, outputURL.pathExtension.lowercased() == sourceExtension else {
            throw AutomationError(.invalidParams, "outputPath must keep the capture's .\(source.pathExtension) extension.")
        }
        // Compare directory identities, not lowercased paths: on a case-sensitive volume
        // `Clips` and `clips` are different folders, while symlinks resolve to the same one.
        func folderIdentity(_ url: URL) -> NSObject? {
            let directory = URL(fileURLWithPath: url.path).resolvingSymlinksInPath()
            return (try? directory.resourceValues(forKeys: [.fileResourceIdentifierKey]))?
                .fileResourceIdentifier as? NSObject
        }
        guard let parentIdentity = folderIdentity(outputURL.deletingLastPathComponent()),
              folders.contains(where: { folderIdentity($0)?.isEqual(parentIdentity) == true }) else {
            throw AutomationError(.invalidParams, "outputPath must be directly inside the configured screenshot, video, or GIF folder.")
        }
        let sameFolderAsSource = folderIdentity(source.deletingLastPathComponent())?.isEqual(parentIdentity) == true
        guard !(sameFolderAsSource && source.lastPathComponent == name) else {
            throw AutomationError(.invalidParams, "outputPath must differ from the capture's path.")
        }
        guard !itemExists(outputURL.path) else {
            throw AutomationError(.conflict, "The export destination already exists; choose a new filename.")
        }
        return outputURL
    }

    static func requiredString(_ params: [String: Any], _ key: String) throws -> String {
        guard let value = params[key] as? String, !value.isEmpty else {
            throw AutomationError(.invalidParams, "\(key) is required.")
        }
        return value
    }
}

// MARK: - Studio primary lane

extension AutomationCommandRouter {
    private static func requireSingleSource(_ project: StudioProject) throws -> StudioProject {
        guard let recording = StudioTimelineEditing.singleRecording(from: project) else {
            throw AutomationError(.notSupported, "This command works on a single recording, not an assembled timeline.")
        }
        return recording
    }

    private func studioTimeline(
        _ command: String, _ params: [String: Any], clientName: String?,
        validateAccess: @escaping @MainActor () throws -> Void
    ) async throws -> [String: Any] {
        guard let spec = AutomationContract.bundled?.command(named: command) else {
            throw AutomationError(.notSupported)
        }
        if let unknown = params.keys.first(where: { spec.params[$0] == nil }) {
            throw AutomationError(.invalidParams, "Unknown parameter \(unknown).")
        }
        let id = try Self.requiredString(params, "projectId")
        if command == "studio.timeline.get" {
            let current = try currentStudioProject(id)
            return try describeTimeline(current)
        }
        let current = try checkedStudioProject(params, id: id)
        let time = try Self.requestedProjectTime(params, in: current)
        func revalidate() throws {
            try validateAccess()
            _ = try checkedStudioProject(params, id: id)
        }

        switch command {
        case "studio.timeline.record":
            var capture = params.filter { !["projectId", "expectedModifiedAt", "expectedRevision", "projectTime"].contains($0.key) }
            capture["studio"] = true
            let audit = controller.auditLog
            var result = try await startVideo(capture, validateStart: revalidate) { recordingID in
                do {
                    _ = try await self.attachStudioTake(recordingID, params: params, validateAccess: validateAccess)
                    audit.record(client: clientName, command: command, outcome: "ok", detail: "Inserted take into \(id)")
                } catch {
                    let code = (error as? AutomationError)?.code ?? .internal
                    audit.record(client: clientName, command: command, outcome: code.rawValue,
                                 detail: "Take \(recordingID) was not inserted into \(id)")
                    throw AutomationError(code, "\(error.localizedDescription) The finished take was kept as Studio draft \(recordingID).")
                }
            }
            result["projectId"] = id
            return result

        case "studio.timeline.import":
            let source = try studioImportSource(params)
            let saved = try await insertStudioMedia(source.url, recording: source.linked, into: current, at: time,
                                                    expectedVideo: source.identity) {
                try revalidate()
                try source.recheck()
            }
            return try timelineEditResult(saved)

        default:
            let preview = StudioTimelineEditing.timelineProject(from: current)
            var updated = try Self.editLane(command, params: params, project: preview, time: time)
            // Reject an invalid or no-op edit before copying a legacy project's external original.
            guard updated != preview else { return try timelineEditResult(current) }
            var migrated: StudioPreparedTimelineBase?
            if current.schemaVersion == 1, command == "studio.timeline.audio", updated.schemaVersion == 2 {
                let audio = updated.timeline?.clips.first?.audio ?? current.audio
                updated = current
                updated.audio = audio
            } else if current.schemaVersion < 2 {
                let prepared = try await studioStore.prepareTimelineBase(destination: current)
                updated = try Self.editLane(command, params: params, project: prepared.base, time: time)
                migrated = prepared
            }
            try revalidate()
            let saved = try saveStudioEdit(updated, replacing: current)
            migrated?.finalize()
            return try timelineEditResult(saved)
        }
    }

    /// Resolves an import path the way studio.timeline.import does, with a check that it still names the same media.
    private func studioImportSource(_ params: [String: Any]) throws
        -> (url: URL, linked: StudioProject?, identity: StudioVideoSourceIdentity, recheck: () throws -> Void) {
        let path = try Self.requiredString(params, "path")
        guard let mode = (params["mode"] ?? "library") as? String, ["library", "file"].contains(mode) else {
            throw AutomationError(.invalidParams, "Import mode must be library or file.")
        }
        func importURL() throws -> URL {
            try Self.studioImportURL(path: path, directories: self.libraryDirectories(),
                                     recentPaths: RecentCaptureStore.shared.items.map(\.path))
        }
        let url = try importURL()
        let store = studioStore
        let identity = try store.videoSourceIdentity(at: url)
        guard try importURL() == url else { throw AutomationError(.conflict, "The import path changed.") }
        func sourceID() throws -> String? {
            guard mode == "library" else { return nil }
            let libraryPath = URL(fileURLWithPath: path).standardizedFileURL.path
            // A user's configured Library folder may itself be a symlink. Keep the path
            // used for the export link, but copy only from the authorized canonical URL.
            if libraryPath != url.path, let linked = try store.findProjectID(exportedPath: libraryPath) { return linked }
            return try store.findProjectID(exportedPath: url.path)
        }
        let linkedID = try sourceID()
        let linked = try linkedID.map { try currentStudioTimelineImportSource($0) }
        if let linked, StudioTimelineEditing.singleRecording(from: linked) == nil {
            throw AutomationError(.notSupported, "The linked project is not a single recording. Use mode=file to import its rendered video.")
        }
        let recheck: () throws -> Void = {
            guard try importURL() == url, try store.videoSourceIdentity(at: url) == identity, try sourceID() == linkedID,
                  try linkedID.map({ try self.currentStudioTimelineImportSource($0) }) == linked else {
                throw AutomationError(.conflict, "The Library source changed while importing. Read it again.")
            }
        }
        return (url, linked, identity, recheck)
    }

    /// The capture may finish long after the caller's start request returned. Both checks use
    /// that request's tokens and live grants, not the client (or user) who stopped the recording.
    func attachStudioTake(_ recordingID: String, params: [String: Any],
                          validateAccess: () throws -> Void) async throws -> StudioProject {
        let id = try Self.requiredString(params, "projectId")
        func checked() throws -> StudioProject {
            try validateAccess()
            return try checkedStudioProject(params, id: id)
        }
        let current = try checked()
        let recording = try currentStudioProject(recordingID)
        return try await insertStudioMedia(studioStore.paths(for: recording).screenURL, recording: recording,
                                           into: current, at: Self.requestedProjectTime(params, in: current),
                                           isRecordedTake: true) {
            _ = try checked()
        }
    }

    /// Discovery projects v1 into a stable lane for inspection, but never saves the projection.
    private func describeTimeline(_ project: StudioProject) throws -> [String: Any] {
        var base = StudioTimelineEditing.timelineProject(from: project)
        let store = studioStore
        if project.schemaVersion < 2 {
            if store.isKnownFlat(project) {
                base.mediaSources?[0].kind = .flatVideo
                base.mediaSources?[0].sources.camera = nil
                base.mediaSources?[0].sources.events = nil
            } else {
                let url = try store.paths(for: project).eventsURL
                base.mediaSources?[0].sources.events = FileManager.default.fileExists(atPath: url.path) ? url.lastPathComponent : nil
            }
        }
        let lane = base.timeline ?? StudioTimeline()
        let sources = base.mediaSources ?? []
        // A plan-only project has nothing on its lane yet.
        let map = lane.clips.isEmpty ? nil : try StudioTimelineMap(timeline: lane, sources: sources)
        let clips: [[String: Any]] = zip(lane.clips, map?.clips ?? []).map { clip, range in
            var item: [String: Any] = ["clipId": clip.id, "sourceId": clip.sourceId, "name": clip.name,
                                       "sourceStart": clip.sourceStart, "sourceEnd": clip.sourceEnd,
                                       "projectStart": range.projectStart, "projectEnd": range.projectEnd,
                                       "transitionIn": clip.transitionIn.rawValue]
            if let entry = range.entry {
                item["transitionStart"] = entry.start
                item["transitionEnd"] = entry.end
            }
            item["segmentId"] = clip.segmentId
            item["takeId"] = clip.takeId
            let audio = clip.audio ?? project.audio
            var sound: [String: Any] = ["muted": audio.muted, "volume": StudioSound.volume(audio.volume),
                                        "silences": audio.silences.map { ["start": $0.start, "end": $0.end] }]
            if let cleanup = audio.cleanup?.microphone { sound["voiceCleanup"] = Self.cleanupJSON(cleanup) }
            if let cleanup = audio.cleanup?.system { sound["systemCleanup"] = Self.cleanupJSON(cleanup) }
            item["audio"] = sound
            return item
        }
        // Music is added and edited only in Studio (section 18.2).
        let audioClips: [[String: Any]] = lane.audioClips.filter { !$0.isMusic }.map { clip in
            var item: [String: Any] = ["clipId": clip.id, "sourceId": clip.sourceId, "name": clip.name,
                                       "projectStart": clip.projectStart, "projectEnd": clip.projectEnd,
                                       "sourceStart": clip.sourceStart, "sourceEnd": clip.sourceEnd, "muted": clip.muted, "volume": clip.volume]
            if let cleanup = clip.cleanup { item["voiceCleanup"] = Self.cleanupJSON(cleanup) }
            return item
        }
        let audioSources: [[String: Any]] = lane.audioSources.map { ["sourceId": $0.id, "duration": $0.duration] }
        let media: [[String: Any]] = sources.map { source in
            var item: [String: Any] = ["sourceId": source.id, "kind": source.kind.rawValue, "duration": source.sources.screen.duration,
                                       "width": source.sources.screen.width, "height": source.sources.screen.height,
                                       "hasCamera": source.sources.camera != nil, "hasEvents": source.sources.events != nil]
            item["audioTracks"] = source.sources.screen.audioTracks
            item["takeProjectId"] = source.takeProjectID
            return item
        }
        return ["projectId": project.id, "modifiedAt": StudioJSON.timestampString(from: project.modifiedAt),
                "revision": try studioProjectRevision(project), "clips": clips, "sources": media, "duration": map?.duration ?? 0,
                "audioClips": audioClips, "audioSources": audioSources]
    }

    static func cleanupJSON(_ cleanup: StudioVoiceCleanup) -> [String: Any] {
        ["reduceNoise": cleanup.reduceNoise, "noiseStrength": cleanup.noiseStrength,
         "levelVoice": cleanup.levelVoice, "levelStrength": cleanup.levelStrength]
    }

    static func studioImportURL(path: String, directories: [URL], recentPaths: [String]) throws -> URL {
        let url = URL(fileURLWithPath: path).standardizedFileURL
        guard (path as NSString).isAbsolutePath, StudioVideoFile.supports(url) else {
            throw AutomationError(.invalidParams, "path must be an absolute MP4 or MOV path in a capture folder or the Library.")
        }
        return try eligibleCaptureFile(url, noun: "video", directories: directories, recentPaths: recentPaths)
    }

    /// A file an agent may name for studio.annotation.media.add: one studio.timeline.import could
    /// read, with an image's or a video's file name.
    static func studioOverlayMediaURL(path: String, kind: StudioOverlaySource.Kind, directories: [URL], recentPaths: [String]) throws -> URL {
        let url = URL(fileURLWithPath: path).standardizedFileURL
        let allowed = kind == .video ? StudioAnnotationVideoImporter.fileExtensions : StudioAnnotationImageImporter.fileExtensions
        guard (path as NSString).isAbsolutePath, allowed.contains(url.pathExtension.lowercased()) else {
            throw AutomationError(.invalidParams, kind == .video
                ? "path must be an absolute MP4, M4V or MOV path in a capture folder or the Library."
                : "path must be an absolute PNG, JPEG, HEIC or WebP path in a capture folder or the Library.")
        }
        return try eligibleCaptureFile(url, noun: kind.rawValue, directories: directories, recentPaths: recentPaths)
    }

    /// A regular file directly in a configured capture folder, or a Recent capture by its exact path.
    private static func eligibleCaptureFile(_ url: URL, noun: String, directories: [URL], recentPaths: [String]) throws -> URL {
        let resolved = url.resolvingSymlinksInPath()
        let parent = resolved.deletingLastPathComponent().path
        let inFolder = directories.contains { $0.standardizedFileURL.resolvingSymlinksInPath().path == parent }
        let isRecent = recentPaths.contains { URL(fileURLWithPath: $0).standardizedFileURL == url }
        guard inFolder || isRecent,
              let values = try? url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey]),
              values.isRegularFile == true, values.isSymbolicLink == false else {
            throw AutomationError(.notFound, "Choose a regular \(noun) directly in a configured capture folder or from the Clips Library.")
        }
        return resolved
    }

    private static func requestedProjectTime(_ params: [String: Any], in project: StudioProject) throws -> Double? {
        guard params["projectTime"] != nil else { return nil }
        let base = StudioTimelineEditing.timelineProject(from: project)
        let lane = base.timeline ?? StudioTimeline()
        let sources = base.mediaSources ?? []
        let duration = lane.clips.isEmpty ? 0 : try StudioTimelineMap(timeline: lane, sources: sources).duration
        guard let time = AutomationValue.double(params["projectTime"]), time.isFinite, time >= 0, time <= duration else {
            throw AutomationError(.invalidParams, "projectTime must be a position in the edited project, in seconds.")
        }
        return time
    }

    private func insertStudioMedia(_ url: URL, recording: StudioProject?, into current: StudioProject, at time: Double?,
                                   expectedVideo: StudioVideoSourceIdentity? = nil, isRecordedTake: Bool = false,
                                   revalidate: () throws -> Void) async throws -> StudioProject {
        try await landStudioMedia(url, recording: recording, into: current, at: time, expectedVideo: expectedVideo,
                                  isRecordedTake: isRecordedTake, segmentID: nil, revalidate: revalidate).project
    }

    /// In a planned project the media lands as a segment's take: `segmentID`'s new active take, or else
    /// a new recorded segment at the run boundary nearest `time`.
    private func landStudioMedia(_ url: URL, recording: StudioProject?, into current: StudioProject, at time: Double?,
                                 expectedVideo: StudioVideoSourceIdentity? = nil, isRecordedTake: Bool = false,
                                 segmentID: String?,
                                 revalidate: () throws -> Void) async throws -> (project: StudioProject, takeID: String?) {
        let planned = current.schemaVersion >= 2 && current.plan != nil
        if segmentID != nil && !planned { throw AutomationError(.invalidParams, "This project doesn't have a plan.") }
        if isRecordedTake, let recording, StudioTimelineEditing.singleRecording(from: recording) == nil {
            throw AutomationError(.conflict, "The finished recording is no longer a single take.")
        }
        let prepared = try await studioStore.prepareTimelineImport(destination: current, videoURL: url,
                                                                   recording: recording, expectedVideo: expectedVideo,
                                                                   isRecordedTake: isRecordedTake)
        var updated = prepared.base
        let lane = updated.timeline ?? StudioTimeline()
        var sources = updated.mediaSources ?? []
        sources.append(prepared.source)
        updated.mediaSources = sources
        var takeID: String?
        if planned {
            updated.timeline = lane
            if let segmentID {
                let landed = try StudioPlanEditing.landTake(updated, segmentID: segmentID, clips: [prepared.clip],
                                                            origin: isRecordedTake ? .recorded : .imported, createdAt: Date())
                updated = landed.project
                takeID = landed.takeID
            } else {
                let index = try time.map { try StudioPlanEditing.insertionIndex(atProjectTime: $0, in: updated) } ?? lane.clips.count
                updated = try StudioPlanEditing.placeImports(updated, imported: [prepared.clip], at: index, createdAt: Date())
            }
            updated = StudioPlanEditing.anchoringRootSources(updated, basis: prepared.base)
        } else {
            updated.timeline = try Self.inserting(prepared.clip, into: lane, sources: sources, at: time)
        }
        try revalidate()
        if isRecordedTake, let recording, try currentStudioProject(recording.id) != recording {
            throw AutomationError(.conflict, "The finished take changed before insertion.")
        }
        let saved = try saveStudioEdit(updated, replacing: current)
        prepared.finalize()
        return (saved, takeID)
    }

    private static func inserting(_ clip: StudioTimelineClip, into lane: StudioTimeline, sources: [StudioMediaSource],
                                  at time: Double?) throws -> StudioTimeline {
        if let time {
            return try StudioTimelineEditing.insert(clip, atProjectTime: time, in: lane, sources: sources)
        }
        return StudioTimelineEditing.append(clip, to: lane)
    }

    private static func editAudio(_ params: [String: Any], clipID: String, project: StudioProject) throws -> StudioProject {
        func number(_ key: String) throws -> Double? {
            guard let value = params[key] else { return nil }
            guard let n = AutomationValue.double(value), n.isFinite else {
                throw AutomationError(.invalidParams, "\(key) must be a finite number.")
            }
            return n
        }
        var silences: [StudioTimeRange]?
        if let value = params["silences"] {
            guard let ranges = value as? [[String: Any]] else { throw AutomationError(.invalidParams, "silences must be an array.") }
            silences = try ranges.map { range in
                guard range.count == 2, let start = AutomationValue.double(range["start"]), let end = AutomationValue.double(range["end"]) else {
                    throw AutomationError(.invalidParams, "Supply start and end for each silence.")
                }
                return StudioTimeRange(start: start, end: end)
            }
        }
        // Cleanup patches merge into the current setting, so an agent can change one effect.
        let narration = project.timeline?.audioClips.first { $0.id == clipID }
        let videoAudio = project.timeline?.clips.first { $0.id == clipID }.map { $0.audio ?? project.audio }
        func cleanup(_ key: String, current: StudioVoiceCleanup?) throws -> StudioVoiceCleanup? {
            guard let value = params[key] else { return nil }
            guard let patch = value as? [String: Any] else { throw AutomationError(.invalidParams, "\(key) must be an object.") }
            let known: Set<String> = ["reduceNoise", "noiseStrength", "levelVoice", "levelStrength"]
            guard !patch.isEmpty, Set(patch.keys).isSubset(of: known) else {
                throw AutomationError(.invalidParams, "\(key) accepts reduceNoise, noiseStrength, levelVoice and levelStrength.")
            }
            var result = current ?? StudioVoiceCleanup()
            for flag in ["reduceNoise", "levelVoice"] where patch[flag] != nil {
                guard let on = AutomationValue.bool(patch[flag]) else {
                    throw AutomationError(.invalidParams, "\(key).\(flag) must be true or false.")
                }
                if flag == "reduceNoise" { result.reduceNoise = on } else { result.levelVoice = on }
            }
            for strength in ["noiseStrength", "levelStrength"] where patch[strength] != nil {
                guard let n = AutomationValue.double(patch[strength]), StudioVoiceCleanup.isValidStrength(n) else {
                    throw AutomationError(.invalidParams, "\(key).\(strength) must be a number from 0 to 1.")
                }
                if strength == "noiseStrength" { result.noiseStrength = n } else { result.levelStrength = n }
            }
            return result
        }
        do {
            let voice = try cleanup("voiceCleanup", current: narration?.cleanup ?? videoAudio?.cleanup?.microphone)
            let system = try cleanup("systemCleanup", current: videoAudio?.cleanup?.system)
            return try StudioTimelineSound.edit(project, clipID: clipID, muted: optionalPlanBool(params, "muted"), volume: number("volume"),
                silences: silences, projectStart: number("projectStart"), sourceStart: number("sourceStart"), sourceEnd: number("sourceEnd"),
                voiceCleanup: voice, systemCleanup: system, remove: optionalPlanBool(params, "remove") ?? false)
        } catch let error as StudioProjectError { throw AutomationError(.invalidParams, error.localizedDescription) }
    }

    static func editLane(_ command: String, params: [String: Any], project: StudioProject, time: Double?) throws -> StudioProject {
        let id = try requiredString(params, "clipId")
        if command == "studio.timeline.audio", let lane = project.timeline,
           lane.clips.contains(where: { $0.id == id }) || lane.audioClips.contains(where: { $0.id == id && !$0.isMusic }) {
            return try editAudio(params, clipID: id, project: project)
        }
        guard let lane = project.timeline, let sources = project.mediaSources,
              let clip = lane.clips.first(where: { $0.id == id }) else {
            throw AutomationError(.notFound, "No timeline clip with ID \(id).")
        }
        let planned = project.schemaVersion >= 2 && project.plan != nil
        let run = planned ? clip.segmentId.flatMap { StudioPlanEditing.runRange(lane, segmentID: $0) } : nil
        let updated: StudioTimeline?
        switch command {
        case "studio.timeline.insert":
            var copy = clip
            copy.id = UUID().uuidString.lowercased()
            copy.transitionIn = .cut
            if let run {
                if let time {
                    let map = try StudioTimelineMap(timeline: lane, sources: sources)
                    guard time >= map.clips[run.lowerBound].projectStart, time <= map.clips[run.upperBound].projectEnd else {
                        throw AutomationError(.invalidParams, "In a planned project, choose a projectTime inside the clip's segment.")
                    }
                    updated = try inserting(copy, into: lane, sources: sources, at: time)
                } else {
                    updated = StudioTimelineEditing.insert(copy, at: run.upperBound + 1, into: lane)
                }
            } else {
                updated = try inserting(copy, into: lane, sources: sources, at: time)
            }
            if planned, let updated, segmentRunCount(updated) != segmentRunCount(lane) {
                throw AutomationError(.invalidParams, "In a planned project, the copy must stay inside its segment.")
            }
        case "studio.timeline.move":
            guard let index = AutomationValue.int(params["index"]), lane.clips.indices.contains(index) else {
                throw AutomationError(.invalidParams, "index must be the clip's zero-based final position.")
            }
            if let run, !run.contains(index) {
                throw AutomationError(.invalidParams,
                                      "In a planned project, a clip moves only among its segment's clips. Use studio.plan.edit to move the segment.")
            }
            updated = StudioTimelineEditing.moveClip(id: id, to: index, in: lane)
        case "studio.timeline.split":
            guard let sourceTime = AutomationValue.double(params["sourceTime"]) else {
                throw AutomationError(.invalidParams, "sourceTime must be a position inside the clip, in source seconds.")
            }
            updated = StudioTimelineEditing.splitClip(id: id, at: sourceTime, in: lane)
        case "studio.timeline.trim":
            guard let start = AutomationValue.double(params["sourceStart"]), let end = AutomationValue.double(params["sourceEnd"]) else {
                throw AutomationError(.invalidParams, "Supply sourceStart and sourceEnd in source seconds.")
            }
            updated = StudioTimelineEditing.trimClip(id: id, toStart: start, end: end, in: lane)
        case "studio.timeline.transition":
            guard let name = params["kind"] as? String, let kind = StudioClipTransition(rawValue: name) else {
                throw AutomationError(.invalidParams, "Choose cut, fadeThroughBlack, fadeThroughWhite, or crossDissolve.")
            }
            guard let changed = StudioTimelineEditing.setTransition(kind, before: id, in: lane) else {
                throw AutomationError(.invalidParams, "Choose a clip with a preceding clip.")
            }
            updated = changed
        case "studio.timeline.remove":
            if planned {
                // A segment left without clips goes back to not recorded and keeps its takes.
                var remaining = lane
                remaining.clips.removeAll { $0.id == id }
                updated = remaining
            } else {
                guard lane.clips.count > 1 else { throw AutomationError(.invalidParams, "The final clip cannot be removed.") }
                updated = StudioTimelineEditing.removeClip(id: id, from: lane)
            }
        default: throw AutomationError(.notSupported)
        }
        guard let updated else { throw AutomationError(.invalidParams, "The edit must leave playable clips inside their source ranges.") }
        if !updated.clips.isEmpty { _ = try StudioTimelineMap(timeline: updated, sources: sources) }
        var result = project
        result.timeline = updated
        return planned ? StudioPlanReconciler.reconcile(result) : result
    }

    private static func segmentRunCount(_ lane: StudioTimeline) -> Int {
        lane.clips.indices.filter { $0 == 0 || lane.clips[$0].segmentId != lane.clips[$0 - 1].segmentId }.count
    }

    private func timelineEditResult(_ project: StudioProject) throws -> [String: Any] {
        ["project": try studioProjectObject(project), "revision": try studioProjectRevision(project)]
    }
}

// MARK: - Studio media annotations

/// What studio.annotation.media.add asks for, checked before any file is copied.
struct StudioMediaAnnotationRequest: Equatable {
    var clipID: String
    var kind: StudioOverlaySource.Kind
    var start: Double
    var end: Double?
    var attach: StudioAnnotationAttach
    var x: Double
    var y: Double
    var width: Double
    var opacity: Double?
    var mediaStart: Double?
    var mediaLoop: Bool?
}

extension AutomationCommandRouter {
    /// Adds an image or a video annotation from an eligible file, as one edit. The file is copied
    /// into the project and checked first; a stale project or a changed file adds nothing.
    /// `locations` are the capture folders and Recent captures, read again at commit.
    func addStudioAnnotationMedia(
        _ params: [String: Any],
        locations: @escaping @MainActor () -> (directories: [URL], recentPaths: [String]),
        validateAccess: @escaping @MainActor () throws -> Void
    ) async throws -> [String: Any] {
        let command = "studio.annotation.media.add"
        guard let spec = AutomationContract.bundled?.command(named: command) else { throw AutomationError(.notSupported) }
        if let unknown = params.keys.first(where: { spec.params[$0] == nil }) {
            throw AutomationError(.invalidParams, "Unknown parameter \(unknown).")
        }
        let id = try Self.requiredString(params, "projectId")
        let current = try checkedStudioProject(params, id: id)
        let clipID = try Self.requiredString(params, "clipId")
        guard let clip = StudioTimelineEditing.timelineProject(from: current).timeline?.clips.first(where: { $0.id == clipID }) else {
            throw AutomationError(.notFound, "No timeline clip with ID \(clipID).")
        }
        let request = try Self.mediaAnnotationRequest(params, clip: clip)
        let path = try Self.requiredString(params, "path")
        func mediaURL() throws -> URL {
            let allowed = locations()
            return try Self.studioOverlayMediaURL(path: path, kind: request.kind, directories: allowed.directories,
                                                  recentPaths: allowed.recentPaths)
        }
        let url = try mediaURL()
        let store = studioStore
        let identity = try store.videoSourceIdentity(at: url)
        do {
            let prepared = try await store.prepareAnnotationMedia(destination: current, url: url, kind: request.kind, expected: identity)
            if let mediaStart = request.mediaStart, let duration = prepared.source.playableDuration,
               mediaStart > max(0, duration - StudioEditorModel.minimumAnnotationDuration) + 1e-9 {
                throw AutomationError(.invalidParams, "mediaStart must be before the last 0.1 seconds of the video.")
            }
            let (updated, annotation) = try Self.addingMediaAnnotation(request, source: prepared.source, to: prepared.base)
            try validateAccess()
            _ = try checkedStudioProject(params, id: id)
            guard try mediaURL() == url, try store.videoSourceIdentity(at: url) == identity else {
                throw AutomationError(.conflict, "The file changed while it was being added. Try again.")
            }
            let saved = try saveStudioEdit(updated, replacing: current)
            prepared.finalize()
            return [
                "projectId": saved.id, "clipId": clipID, "annotationId": annotation.id, "sourceId": prepared.source.id,
                "kind": request.kind.rawValue, "start": annotation.start, "end": annotation.end,
                "modifiedAt": StudioJSON.timestampString(from: saved.modifiedAt), "revision": try studioProjectRevision(saved),
            ]
        } catch StudioProjectError.invalidProject(let message) {
            throw AutomationError(.invalidParams, message)
        } catch StudioProjectFolderError.staleEdit {
            throw AutomationError(.conflict, "The file changed while it was being added. Try again.")
        } catch StudioProjectFolderError.missingFile {
            throw AutomationError(.notFound, "The file is no longer available.")
        } catch StudioProjectFolderError.notAProjectFile {
            throw AutomationError(.notFound, "The Studio project folder is unavailable.")
        }
    }

    static func mediaAnnotationRequest(_ params: [String: Any], clip: StudioTimelineClip) throws -> StudioMediaAnnotationRequest {
        guard let kindName = params["kind"] as? String, let kind = StudioOverlaySource.Kind(rawValue: kindName) else {
            throw AutomationError(.invalidParams, "kind must be image or video.")
        }
        /// A number of seconds when `range` is nil: finite and not negative.
        func number(_ key: String, in range: ClosedRange<Double>? = nil) throws -> Double? {
            guard let raw = params[key], !(raw is NSNull) else { return nil }
            guard let value = AutomationValue.double(raw), value.isFinite, range?.contains(value) ?? (value >= 0) else {
                throw AutomationError(.invalidParams, range.map { "\(key) must be a number from \($0.lowerBound) to \($0.upperBound)." }
                                      ?? "\(key) must be a number of seconds, 0 or more.")
            }
            return value
        }
        if kind == .image, params["mediaStart"] != nil || params["mediaLoop"] != nil {
            throw AutomationError(.invalidParams, "mediaStart and mediaLoop are only for a video.")
        }
        let attach: StudioAnnotationAttach
        if let raw = params["attach"], !(raw is NSNull) {
            guard let name = raw as? String, let value = StudioAnnotationAttach(rawValue: name) else {
                throw AutomationError(.invalidParams, "attach must be frame or screen.")
            }
            attach = value
        } else {
            attach = .frame
        }
        let shortest = StudioEditorModel.minimumAnnotationDuration
        let tolerance = 1e-9
        let start = try number("start") ?? clip.sourceStart
        guard start >= clip.sourceStart - tolerance, start <= clip.sourceEnd - shortest + tolerance else {
            throw AutomationError(.invalidParams, "start must be from the clip's sourceStart to 0.1 seconds before its sourceEnd.")
        }
        let end = try number("end")
        if let end, end < start + shortest - tolerance || end > clip.sourceEnd + tolerance {
            throw AutomationError(.invalidParams, "end must be at least 0.1 seconds after start and no later than the clip's sourceEnd.")
        }
        return StudioMediaAnnotationRequest(
            clipID: clip.id, kind: kind, start: start, end: end, attach: attach,
            x: try number("x", in: 0...1) ?? 0.5, y: try number("y", in: 0...1) ?? 0.5,
            width: try number("width", in: StudioEditorModel.minimumAreaSize...1) ?? 0.25,
            opacity: try number("opacity", in: 0...1),
            mediaStart: try number("mediaStart"),
            mediaLoop: try Self.optionalPlanBool(params, "mediaLoop")
        )
    }

    /// The project with the annotation added to its clip, placed as asked, through the editor's
    /// own edits: the registry entry, the format version and the defaults are the Image and Video tools'.
    static func addingMediaAnnotation(_ request: StudioMediaAnnotationRequest, source: StudioOverlaySource,
                                      to base: StudioProject) throws -> (project: StudioProject, annotation: StudioAnnotation) {
        var editor = StudioEditorModel(project: base)
        editor.selectClip(id: request.clipID)
        guard editor.selectedClip?.id == request.clipID else {
            throw AutomationError(.notFound, "No timeline clip with ID \(request.clipID).")
        }
        guard source.kind == request.kind,
              let index = editor.addAnnotation(kind: request.kind.rawValue, at: request.start, events: nil, mediaSource: source,
                                               mediaStart: request.mediaStart ?? 0).index else {
            throw AutomationError(.invalidParams, "Studio could not add the \(request.kind.rawValue) to this clip.")
        }
        if editor.project.overlays.annotations[index].attach != request.attach {
            _ = editor.setAnnotationAttach(at: index, to: request.attach, time: request.start, events: nil)
        }
        _ = editor.setAnnotationPoint(at: index, x: request.x, y: request.y)
        _ = editor.setAnnotationMediaWidth(at: index, to: request.width)
        if let end = request.end { _ = editor.setAnnotationEnd(at: index, to: end) }
        if let opacity = request.opacity { _ = editor.setAnnotationMediaOpacity(at: index, to: opacity) }
        if let mediaLoop = request.mediaLoop { _ = editor.setAnnotationMediaLoop(at: index, to: mediaLoop) }
        return (editor.manifest, editor.project.overlays.annotations[index])
    }
}

// MARK: - Studio plan

extension AutomationCommandRouter {
    private static let planOpKeys: Set<String> = [
        "op", "segmentId", "index", "title", "notes", "script", "layout", "capture", "recording", "clear", "inclusion", "templateId",
    ]
    private static let planOpFields: [String: Set<String>] = [
        "add": ["index", "title", "notes", "script", "layout", "capture", "recording"],
        "update": ["segmentId", "title", "notes", "script", "layout", "capture", "recording", "clear"],
        "move": ["segmentId", "index"],
        "remove": ["segmentId"],
        "setInclusion": ["segmentId", "inclusion"],
        "applyTemplate": ["templateId", "index"],
    ]
    private static let clearableSegmentFields = ["notes", "script", "capture", "recording", "layout"]

    static func automationError(for error: StudioPlanTemplateStoreError) -> AutomationError {
        switch error {
        case .notFound: return AutomationError(.notFound, "No plan template with that ID.")
        case .exists: return AutomationError(.conflict, "A template with that name already exists. Pass replace true to replace it.")
        case .builtInReadOnly: return AutomationError(.invalidParams, "Built-in templates can't be deleted.")
        case .notBuiltIn: return AutomationError(.invalidParams, "Only built-in templates can be hidden.")
        }
    }

    private func studioPlan(
        _ command: String, _ rawParams: [String: Any], clientName: String?,
        validateAccess: @escaping @MainActor () throws -> Void
    ) async throws -> [String: Any] {
        guard let spec = AutomationContract.bundled?.command(named: command) else {
            throw AutomationError(.notSupported)
        }
        // An explicit null means the parameter was left out, as it does for the Windows handlers.
        let params = rawParams.filter { !($0.value is NSNull) }
        if let unknown = params.keys.sorted().first(where: { spec.params[$0] == nil }) {
            throw AutomationError(.invalidParams, "Unknown parameter \(unknown).")
        }

        switch command {
        case "studio.plan.get":
            return try planPayload(currentStudioProject(Self.requiredString(params, "projectId")))
        case "studio.plan.next":
            return try nextSegmentPayload(currentStudioProject(Self.requiredString(params, "projectId")))
        case "studio.plan.create":
            return try await createStudioPlan(params, validateAccess: validateAccess)
        case "studio.plan.edit":
            let id = try Self.requiredString(params, "projectId")
            let current = try checkedStudioProject(params, id: id)
            _ = try Self.requirePlanned(current)
            let edited = try applyPlanOps(current, ops: params["ops"])
            let saved = try commitPlanEdit(edited.project, replacing: current, params: params, validateAccess: validateAccess)
            var result = try planPayload(saved)
            result["addedSegmentIds"] = edited.addedSegmentIDs
            return result
        case "studio.plan.take.select":
            let id = try Self.requiredString(params, "projectId")
            let segmentID = try Self.requiredString(params, "segmentId")
            let takeID = try Self.requiredString(params, "takeId")
            let current = try checkedStudioProject(params, id: id)
            _ = try Self.requireTake(Self.requireSegment(current, segmentID), takeID)
            let updated = try StudioPlanEditing.selectTake(current, segmentID: segmentID, takeID: takeID)
            return try planPayload(commitPlanEdit(updated, replacing: current, params: params, validateAccess: validateAccess))
        case "studio.plan.take.delete":
            return try deleteStudioPlanTake(params, validateAccess: validateAccess)
        case "studio.plan.segment.record":
            return try await recordStudioPlanSegment(params, clientName: clientName, validateAccess: validateAccess)
        case "studio.plan.segment.import":
            let id = try Self.requiredString(params, "projectId")
            let segmentID = try Self.requiredString(params, "segmentId")
            let current = try checkedStudioProject(params, id: id)
            _ = try Self.requireSegment(current, segmentID)
            let source = try studioImportSource(params)
            let landed = try await landStudioMedia(source.url, recording: source.linked, into: current, at: nil,
                                                   expectedVideo: source.identity, segmentID: segmentID) {
                try validateAccess()
                _ = try Self.requireSegment(self.checkedStudioProject(params, id: id), segmentID)
                try source.recheck()
            }
            var result = try planPayload(landed.project)
            result["takeId"] = Self.jsonValue(landed.takeID)
            return result
        case "studio.plan.template.list":
            return ["templates": templateStore.list().map { info -> [String: Any] in
                var item: [String: Any] = ["templateId": info.id, "name": info.name,
                                           "segmentCount": info.segmentCount, "builtIn": info.isBuiltIn]
                item["description"] = info.description
                item["error"] = info.error
                return item
            }]
        case "studio.plan.template.get":
            let templateID = try Self.requiredString(params, "templateId")
            let read = try planTemplate(templateID)
            let template = try JSONSerialization.jsonObject(with: Data(StudioPlanTemplateJSON.write(read.template).utf8))
            return ["templateId": templateID, "builtIn": StudioPlanTemplateStore.isBuiltIn(templateID),
                    "template": template, "warnings": read.warnings]
        case "studio.plan.template.save":
            let project = try currentStudioProject(Self.requiredString(params, "projectId"))
            let template = try Self.templateFromPlan(project, name: Self.requiredString(params, "name"),
                                                     description: Self.optionalPlanString(params, "description"))
            let replace = try Self.optionalPlanBool(params, "replace") ?? false
            try validateAccess()
            let templateID = try templateStore.save(template, replace: replace)
            return ["templateId": templateID, "name": template.name]
        case "studio.plan.template.import":
            let text = try Self.requiredString(params, "text")
            let replace = try Self.optionalPlanBool(params, "replace") ?? false
            guard text.utf8.count <= StudioPlanTemplate.maxFileBytes else {
                throw AutomationError(.invalidParams, "text can be at most 1 MB.")
            }
            let read = try StudioPlanTemplateJSON.read(text)
            try validateAccess()
            let templateID = try templateStore.save(read.template, replace: replace)
            return ["templateId": templateID, "name": read.template.name, "warnings": read.warnings]
        case "studio.plan.template.export":
            return try exportStudioPlanTemplate(params, validateAccess: validateAccess)
        case "studio.plan.template.delete":
            let templateID = try Self.requiredString(params, "templateId")
            guard !StudioPlanTemplateStore.isBuiltIn(templateID) else {
                throw AutomationError(.invalidParams, "Built-in templates can't be deleted.")
            }
            try validateAccess()
            try templateStore.delete(templateID)
            return ["templateId": templateID, "deleted": true]
        default:
            throw AutomationError(.notSupported)
        }
    }

    // MARK: Plan payloads

    private func planPayload(_ project: StudioProject) throws -> [String: Any] {
        let planned = project.schemaVersion >= 2 && project.plan != nil
        let segments = planned ? project.plan?.segments ?? [] : []
        let clips = project.timeline?.clips ?? []
        return [
            "projectId": project.id,
            "modifiedAt": StudioJSON.timestampString(from: project.modifiedAt),
            "revision": try studioProjectRevision(project),
            "planned": planned,
            "planOnly": planned && project.isPlanOnly,
            "nextSegmentId": Self.jsonValue(segments.first(where: { $0.status == .notRecorded })?.id),
            "openSegmentCount": segments.filter { $0.status == .notRecorded }.count,
            "segments": segments.map { Self.segmentPayload($0, clips: clips) },
        ]
    }

    private func nextSegmentPayload(_ project: StudioProject) throws -> [String: Any] {
        let segments = project.schemaVersion >= 2 ? project.plan?.segments ?? [] : []
        let clips = project.timeline?.clips ?? []
        let next = segments.first { $0.status == .notRecorded }
        return [
            "projectId": project.id,
            "modifiedAt": StudioJSON.timestampString(from: project.modifiedAt),
            "revision": try studioProjectRevision(project),
            "segment": Self.jsonValue(next.map { Self.segmentPayload($0, clips: clips) }),
            "openSegmentCount": segments.filter { $0.status == .notRecorded }.count,
        ]
    }

    private static func segmentPayload(_ segment: StudioPlanSegment, clips: [StudioTimelineClip]) -> [String: Any] {
        var item: [String: Any] = [
            "segmentId": segment.id,
            "title": segment.title,
            "status": segment.status.rawValue,
            "takes": segment.takes.map { take -> [String: Any] in
                [
                    "takeId": take.id,
                    "name": take.name,
                    "createdAt": StudioJSON.timestampString(from: take.createdAt),
                    "origin": take.origin.rawValue,
                    "sourceIds": take.sourceIds,
                    "stashed": !(segment.status == .recorded && take.id == segment.activeTakeId),
                ]
            },
            "clipIds": clips.filter { $0.segmentId == segment.id }.map(\.id),
        ]
        item["notes"] = segment.notes
        item["script"] = segment.script
        item["layout"] = segment.layout?.rawValue
        item["activeTakeId"] = segment.activeTakeId
        item["capture"] = segment.capture.map(captureObject)
        if let recording = segment.recording, !recording.isEmpty {
            item["recording"] = recordingObject(recording)
        }
        return item
    }

    private static func jsonValue(_ value: Any?) -> Any {
        value ?? NSNull()
    }

    private static func captureObject(_ capture: StudioPlanCapture) -> [String: Any] {
        var item: [String: Any] = ["mode": capture.mode.rawValue]
        if let display = capture.display {
            var value: [String: Any] = [:]
            value["name"] = display.name
            value["index"] = display.index
            item["display"] = value
        }
        if let window = capture.window {
            var value: [String: Any] = [:]
            value["appName"] = window.appName
            value["titleContains"] = window.titleContains
            item["window"] = value
        }
        if let region = capture.region {
            item["region"] = ["x": region.x, "y": region.y, "width": region.width, "height": region.height]
        }
        return item
    }

    private static func recordingObject(_ recording: StudioPlanRecording) -> [String: Any] {
        var item: [String: Any] = [:]
        item["microphone"] = recording.microphone
        item["microphoneDevice"] = recording.microphoneDevice
        item["systemAudio"] = recording.systemAudio
        item["camera"] = recording.camera
        item["cameraDevice"] = recording.cameraDevice
        return item
    }

    @discardableResult
    private static func requirePlanned(_ project: StudioProject) throws -> StudioPlan {
        guard project.schemaVersion >= 2, let plan = project.plan else {
            throw AutomationError(.invalidParams, "This project doesn't have a plan.")
        }
        return plan
    }

    private static func requireSegment(_ project: StudioProject, _ segmentID: String) throws -> StudioPlanSegment {
        guard let segment = try requirePlanned(project).segments.first(where: { $0.id == segmentID }) else {
            throw AutomationError(.notFound, "No segment with that ID in this plan.")
        }
        return segment
    }

    @discardableResult
    private static func requireTake(_ segment: StudioPlanSegment, _ takeID: String) throws -> StudioPlanTake {
        guard let take = segment.takes.first(where: { $0.id == takeID }) else {
            throw AutomationError(.notFound, "No take with that ID in this segment.")
        }
        return take
    }

    // MARK: Plan commands

    /// Saves a plan edit through an open editor's undo history, or directly. A no-op edit saves nothing.
    private func commitPlanEdit(_ updated: StudioProject, replacing current: StudioProject, params: [String: Any],
                                validateAccess: () throws -> Void) throws -> StudioProject {
        guard updated != current else { return current }
        try validateAccess()
        _ = try checkedStudioProject(params, id: current.id)
        return try saveStudioEdit(updated, replacing: current)
    }

    private func createStudioPlan(_ params: [String: Any], validateAccess: () throws -> Void) async throws -> [String: Any] {
        guard let rawID = params["projectId"] else {
            guard params["expectedModifiedAt"] == nil, params["expectedRevision"] == nil else {
                throw AutomationError(.invalidParams, "expectedModifiedAt and expectedRevision are only used with projectId.")
            }
            let name = try Self.optionalPlanString(params, "name") ?? ""
            let template = try Self.optionalPlanString(params, "templateId").map { try planTemplate($0).template }
            try validateAccess()
            let project = try studioStore.createPlannedProject(name: name, template: template,
                                                               style: StudioStyleCatalog.shared.defaultStyle()?.style,
                                                               appVersion: AutomationController.appVersion)
            var result = try planPayload(project)
            result["created"] = true
            return result
        }
        guard let id = rawID as? String, !id.isEmpty else { throw AutomationError(.invalidParams, "projectId is required.") }
        guard params["expectedModifiedAt"] != nil, params["expectedRevision"] != nil else {
            throw AutomationError(.invalidParams, "expectedModifiedAt and expectedRevision are required with projectId.")
        }
        guard params["name"] == nil, params["templateId"] == nil else {
            throw AutomationError(.invalidParams, "name and templateId can't be used with projectId.")
        }
        let current = try checkedStudioProject(params, id: id)
        guard current.plan == nil else { throw AutomationError(.invalidParams, "This project already has a plan.") }
        var base = current
        var migrated: StudioPreparedTimelineBase?
        if current.schemaVersion < 2 {
            let prepared = try await studioStore.prepareTimelineBase(destination: current)
            base = prepared.base
            migrated = prepared
        }
        let updated = try StudioPlanEditing.createPlan(base)
        try validateAccess()
        _ = try checkedStudioProject(params, id: id)
        let saved = try saveStudioEdit(updated, replacing: current)
        migrated?.finalize()
        var result = try planPayload(saved)
        result["created"] = false
        return result
    }

    private func deleteStudioPlanTake(_ params: [String: Any], validateAccess: () throws -> Void) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let segmentID = try Self.requiredString(params, "segmentId")
        let takeID = try Self.requiredString(params, "takeId")
        let current = try checkedStudioProject(params, id: id)
        try Self.requireTake(Self.requireSegment(current, segmentID), takeID)
        let removal = try StudioPlanEditing.deleteTake(current, segmentID: segmentID, takeID: takeID)
        try validateAccess()
        _ = try checkedStudioProject(params, id: id)
        let saved: StudioProject
        if let viewModel = StudioWindowRegistry.shared.automationViewModel(forProjectID: id) {
            guard let applied = try viewModel.applyAutomationTakeDeletion(removal.project, expectedModifiedAt: current.modifiedAt) else {
                throw AutomationError(.conflict, "The Studio project changed before the take could be deleted.")
            }
            saved = applied
        } else {
            saved = try studioStore.commitMediaRemoval(StudioEditableState(project: removal.project), id: id,
                                                       expected: StudioEditableState(project: current))
        }
        var result = try planPayload(saved)
        result["removedSourceIds"] = removal.removedSourceIDs
        return result
    }

    private func recordStudioPlanSegment(
        _ params: [String: Any], clientName: String?,
        validateAccess: @escaping @MainActor () throws -> Void
    ) async throws -> [String: Any] {
        let command = "studio.plan.segment.record"
        let id = try Self.requiredString(params, "projectId")
        let segmentID = try Self.requiredString(params, "segmentId")
        let current = try checkedStudioProject(params, id: id)
        let segment = try Self.requireSegment(current, segmentID)
        var capture = params.filter { !["projectId", "expectedModifiedAt", "expectedRevision", "segmentId"].contains($0.key) }
        capture["studio"] = true
        // The segment's recording intent stands in for an omitted choice; it still needs the same grants.
        if capture["microphone"] == nil, let microphone = segment.recording?.microphone {
            capture["microphone"] = NSNumber(value: microphone)
        }
        if capture["camera"] == nil, let camera = segment.recording?.camera {
            capture["camera"] = NSNumber(value: camera)
        }
        let revalidate: @MainActor () throws -> Void = {
            try validateAccess()
            _ = try Self.requireSegment(self.checkedStudioProject(params, id: id), segmentID)
        }
        let audit = controller.auditLog
        var result = try await startVideo(capture, validateStart: revalidate, segmentID: segmentID,
                                          segmentScript: segment.script) { recordingID in
            do {
                let landed = try await self.attachStudioSegmentTake(recordingID, params: params, segmentID: segmentID,
                                                                    validateAccess: validateAccess)
                (try? self.captureManager())?.noteAutomationStudioTakeSegment(segmentID: segmentID, takeID: landed.takeID)
                audit.record(client: clientName, command: command, outcome: "ok",
                             detail: "Recorded a take of segment \(segmentID) into \(id)")
            } catch {
                let code = (error as? AutomationError)?.code ?? .internal
                audit.record(client: clientName, command: command, outcome: code.rawValue,
                             detail: "Take \(recordingID) was not added to segment \(segmentID) of \(id)")
                throw AutomationError(code, "\(error.localizedDescription) The finished take was kept as Studio draft \(recordingID).")
            }
        }
        result["projectId"] = id
        result["segmentId"] = segmentID
        return result
    }

    /// Lands a finished recording as a segment's new active take, after the same checks a timeline take gets.
    func attachStudioSegmentTake(_ recordingID: String, params: [String: Any], segmentID: String,
                                 validateAccess: () throws -> Void) async throws -> (project: StudioProject, takeID: String?) {
        let id = try Self.requiredString(params, "projectId")
        func checked() throws -> StudioProject {
            try validateAccess()
            let project = try checkedStudioProject(params, id: id)
            _ = try Self.requireSegment(project, segmentID)
            return project
        }
        let current = try checked()
        let recording = try currentStudioProject(recordingID)
        return try await landStudioMedia(studioStore.paths(for: recording).screenURL, recording: recording,
                                         into: current, at: nil, isRecordedTake: true, segmentID: segmentID) {
            _ = try checked()
        }
    }

    private func exportStudioPlanTemplate(_ params: [String: Any], validateAccess: () throws -> Void) throws -> [String: Any] {
        let templateID = try Self.requiredString(params, "templateId")
        let rawPath = try Self.requiredString(params, "outputPath")
        let outputURL = URL(fileURLWithPath: (rawPath as NSString).expandingTildeInPath).standardizedFileURL
        let outputDirectory = SaveService.shared.outputDirectoryURL(for: .video).resolvingSymlinksInPath()
        let fileName = outputURL.lastPathComponent.lowercased()
        guard ((rawPath as NSString).expandingTildeInPath as NSString).isAbsolutePath,
              fileName.hasSuffix(StudioPlanTemplate.fileExtension),
              fileName.count > StudioPlanTemplate.fileExtension.count,
              outputURL.deletingLastPathComponent().resolvingSymlinksInPath() == outputDirectory
        else {
            throw AutomationError(.invalidParams, "outputPath must be a .tinyclips-plan.json file directly inside the configured video folder.")
        }
        guard FileManager.default.fileExists(atPath: outputDirectory.path) else {
            throw AutomationError(.internal, "The configured video-save folder does not exist.")
        }
        let exists = AutomationError(.conflict, "The export destination already exists; choose a new filename.")
        guard !FileManager.default.fileExists(atPath: outputURL.path) else { throw exists }
        _ = try planTemplate(templateID)
        try validateAccess()
        do {
            try templateStore.export(templateID, to: outputURL, replace: false)
        } catch {
            if FileManager.default.fileExists(atPath: outputURL.path) { throw exists }
            throw error
        }
        return ["templateId": templateID, "path": outputURL.path]
    }

    private func planTemplate(_ id: String) throws -> StudioPlanTemplateReadResult {
        do {
            return try templateStore.get(id)
        } catch let error as StudioPlanTemplateStoreError {
            throw Self.automationError(for: error)
        } catch let error as StudioPlanTemplateInvalid {
            throw AutomationError(.invalidParams, error.field.isEmpty ? error.message : "\(error.field): \(error.message)")
        } catch let error as CocoaError where error.code == .fileNoSuchFile || error.code == .fileReadNoSuchFile {
            throw AutomationError(.notFound, "No plan template with that ID.")
        }
    }

    // MARK: Plan params

    static func optionalPlanString(_ params: [String: Any], _ key: String) throws -> String? {
        guard let value = params[key], !(value is NSNull) else { return nil }
        guard let text = value as? String else { throw AutomationError(.invalidParams, "\(key) must be a string.") }
        return text
    }

    static func optionalPlanBool(_ params: [String: Any], _ key: String) throws -> Bool? {
        guard let value = params[key], !(value is NSNull) else { return nil }
        guard let flag = AutomationValue.bool(value) else { throw AutomationError(.invalidParams, "\(key) must be true or false.") }
        return flag
    }

    /// Applies every op to a copy; the caller saves only if all of them succeed.
    private func applyPlanOps(_ project: StudioProject, ops rawOps: Any?) throws
        -> (project: StudioProject, addedSegmentIDs: [String]) {
        guard let ops = rawOps as? [Any], !ops.isEmpty else {
            throw AutomationError(.invalidParams, "ops must be an array with at least one operation.")
        }
        var updated = project
        var added: [String] = []
        for (offset, raw) in ops.enumerated() {
            func invalid(_ message: String) -> AutomationError { AutomationError(.invalidParams, "ops[\(offset)] \(message)") }
            guard let op = raw as? [String: Any] else { throw invalid("must be an object.") }
            do {
                updated = try applyPlanOp(op, to: updated, added: &added)
            } catch StudioProjectError.invalidProject(let message) {
                throw invalid(message)
            } catch let error as AutomationError where error.code == .invalidParams {
                throw invalid(error.message)
            }
        }
        return (updated, added)
    }

    private func applyPlanOp(_ op: [String: Any], to project: StudioProject, added: inout [String]) throws -> StudioProject {
        if let key = op.keys.sorted().first(where: { !Self.planOpKeys.contains($0) || op[$0] is NSNull }) {
            throw AutomationError(.invalidParams, "has an unknown or null field: \(key).")
        }
        guard let name = op["op"] as? String, let fields = Self.planOpFields[name] else {
            throw AutomationError(.invalidParams, "op must be add, update, move, remove, setInclusion, or applyTemplate.")
        }
        if let key = op.keys.sorted().first(where: { $0 != "op" && !fields.contains($0) }) {
            throw AutomationError(.invalidParams, "\(key) doesn't apply to \(name).")
        }
        var index: Int?
        if let raw = op["index"] {
            guard let value = AutomationValue.int(raw), value >= 0 else {
                throw AutomationError(.invalidParams, "index must be a whole number of at least 0.")
            }
            index = value
        }
        func segment() throws -> StudioPlanSegment {
            guard let id = op["segmentId"] as? String, !id.isEmpty else {
                throw AutomationError(.invalidParams, "needs a segmentId.")
            }
            return try Self.requireSegment(project, id)
        }
        switch name {
        case "add":
            let details = try Self.planOpDetails(op, base: StudioSegmentDetails(), clear: [])
            let result = try StudioPlanEditing.addSegment(project, details: details, at: index)
            added.append(result.1)
            return result.0
        case "update":
            let existing = try segment()
            let details = try Self.planOpDetails(op, base: StudioSegmentDetails(existing), clear: Self.planOpClear(op))
            return try StudioPlanEditing.updateSegment(project, segmentID: existing.id, details: details)
        case "move":
            let existing = try segment()
            guard let index else { throw AutomationError(.invalidParams, "needs an index.") }
            return try StudioPlanEditing.moveSegment(project, segmentID: existing.id, to: index)
        case "remove":
            return try StudioPlanEditing.removeSegment(project, segmentID: segment().id)
        case "setInclusion":
            let existing = try segment()
            let inclusion: StudioSegmentInclusion
            switch op["inclusion"] as? String {
            case "include": inclusion = .include
            case "skip": inclusion = .skip
            case "exclude": inclusion = .exclude
            case nil where op["inclusion"] == nil: throw AutomationError(.invalidParams, "needs an inclusion.")
            default: throw AutomationError(.invalidParams, "inclusion must be include, skip, or exclude.")
            }
            return try StudioPlanEditing.setSegmentInclusion(project, segmentID: existing.id, inclusion: inclusion)
        default:
            guard let templateID = op["templateId"] as? String, !templateID.isEmpty else {
                throw AutomationError(.invalidParams, "needs a templateId.")
            }
            let template = try planTemplate(templateID).template
            let result = try StudioPlanEditing.applyTemplate(project, template: template, at: index)
            added.append(contentsOf: result.1)
            return result.0
        }
    }

    private static func planOpClear(_ op: [String: Any]) throws -> Set<String> {
        guard let raw = op["clear"] else { return [] }
        guard let names = raw as? [Any], names.allSatisfy({ $0 is String }) else {
            throw AutomationError(.invalidParams, "clear must be an array of field names.")
        }
        var result = Set<String>()
        for case let name as String in names {
            guard clearableSegmentFields.contains(name) else {
                throw AutomationError(.invalidParams, "clear can name notes, script, capture, recording, or layout.")
            }
            guard op[name] == nil else { throw AutomationError(.invalidParams, "can't both set and clear \(name).") }
            result.insert(name)
        }
        return result
    }

    private static func planOpDetails(_ op: [String: Any], base: StudioSegmentDetails, clear: Set<String>) throws -> StudioSegmentDetails {
        var details = base
        if let raw = op["title"] {
            guard let title = raw as? String else { throw AutomationError(.invalidParams, "title must be a string.") }
            details.title = title.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if let raw = op["notes"] { details.notes = try planText(raw, "notes") }
        if let raw = op["script"] { details.script = try planText(raw, "script") }
        if let raw = op["layout"] {
            guard let name = raw as? String, let layout = StudioLayout(rawValue: name) else {
                throw AutomationError(.invalidParams, "layout must be screen, bubble, sideBySide, or camera.")
            }
            details.layout = layout
        }
        if let raw = op["capture"] { details.capture = try planCapture(raw) }
        if let raw = op["recording"] { details.recording = try planRecording(raw) }
        if clear.contains("notes") { details.notes = nil }
        if clear.contains("script") { details.script = nil }
        if clear.contains("capture") { details.capture = nil }
        if clear.contains("recording") { details.recording = nil }
        if clear.contains("layout") { details.layout = nil }
        return details
    }

    /// Whitespace-only notes or script mean none.
    private static func planText(_ raw: Any, _ key: String) throws -> String? {
        guard let text = raw as? String else { throw AutomationError(.invalidParams, "\(key) must be a string.") }
        return text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? nil : text
    }

    private static func planObject(_ raw: Any, _ path: String, keys: Set<String>) throws -> [String: Any] {
        guard let object = raw as? [String: Any] else { throw AutomationError(.invalidParams, "\(path) must be an object.") }
        if let key = object.keys.sorted().first(where: { !keys.contains($0) || object[$0] is NSNull }) {
            throw AutomationError(.invalidParams, "\(path) has an unknown or null field: \(key).")
        }
        return object
    }

    private static func planString(_ object: [String: Any], _ key: String, _ path: String) throws -> String? {
        guard let raw = object[key] else { return nil }
        guard let text = raw as? String else { throw AutomationError(.invalidParams, "\(path).\(key) must be a string.") }
        return text
    }

    private static func planBool(_ object: [String: Any], _ key: String, _ path: String) throws -> Bool? {
        guard let raw = object[key] else { return nil }
        guard let flag = AutomationValue.bool(raw) else { throw AutomationError(.invalidParams, "\(path).\(key) must be true or false.") }
        return flag
    }

    private static func planCapture(_ raw: Any) throws -> StudioPlanCapture {
        let object = try planObject(raw, "capture", keys: ["mode", "display", "window", "region"])
        guard let name = object["mode"] as? String, let mode = StudioCaptureMode(rawValue: name) else {
            throw AutomationError(.invalidParams, "capture.mode must be ask, screen, window, region, or camera.")
        }
        var capture = StudioPlanCapture(mode: mode)
        if let raw = object["display"] {
            let display = try planObject(raw, "capture.display", keys: ["name", "index"])
            var value = StudioPlanDisplay(name: try planString(display, "name", "capture.display"))
            if let rawIndex = display["index"] {
                guard let index = AutomationValue.int(rawIndex), index >= 0 else {
                    throw AutomationError(.invalidParams, "capture.display.index must be a whole number of at least 0.")
                }
                value.index = index
            }
            capture.display = value
        }
        if let raw = object["window"] {
            let window = try planObject(raw, "capture.window", keys: ["appName", "titleContains"])
            capture.window = StudioPlanWindow(appName: try planString(window, "appName", "capture.window"),
                                              titleContains: try planString(window, "titleContains", "capture.window"))
        }
        if let raw = object["region"] {
            let region = try planObject(raw, "capture.region", keys: ["x", "y", "width", "height"])
            func edge(_ key: String) throws -> Double {
                guard let value = AutomationValue.double(region[key]), value.isFinite, value >= 0, value <= 1 else {
                    throw AutomationError(.invalidParams, "capture.region.\(key) must be a number from 0 to 1.")
                }
                return value
            }
            let (x, y, width, height) = (try edge("x"), try edge("y"), try edge("width"), try edge("height"))
            guard width > 0, height > 0 else {
                throw AutomationError(.invalidParams, "capture.region width and height must be greater than 0.")
            }
            capture.region = StudioPlanRegion(x: x, y: y, width: width, height: height)
        }
        return capture
    }

    private static func planRecording(_ raw: Any) throws -> StudioPlanRecording {
        let path = "recording"
        let object = try planObject(raw, path, keys: ["microphone", "microphoneDevice", "systemAudio", "camera", "cameraDevice"])
        return StudioPlanRecording(
            microphone: try planBool(object, "microphone", path),
            microphoneDevice: try planString(object, "microphoneDevice", path),
            systemAudio: try planBool(object, "systemAudio", path),
            camera: try planBool(object, "camera", path),
            cameraDevice: try planString(object, "cameraDevice", path)
        )
    }

    /// The same checks the editor's Save as Template makes.
    static func templateFromPlan(_ project: StudioProject, name: String, description: String?) throws -> StudioPlanTemplate {
        let plan = try requirePlanned(project)
        guard !plan.segments.isEmpty else {
            throw AutomationError(.invalidParams, "Add a segment to the plan before saving it as a template.")
        }
        let trimmed = description?.trimmingCharacters(in: .whitespacesAndNewlines)
        let description = trimmed?.isEmpty == false ? trimmed : nil
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        if let problem = StudioPlanTemplateStore.nameProblem(name) { throw AutomationError(.invalidParams, problem) }
        if let problem = StudioPlanTemplateStore.descriptionProblem(description) { throw AutomationError(.invalidParams, problem) }
        return StudioPlanTemplate.fromPlan(name: name, description: description, plan: plan)
    }
}

/// Finds capture files the same way the Clips Library does.
enum AutomationLibrary {
    static let queryFeature = "library.query.v1"
    struct ImagePreview: Sendable {
        let sourceWidth: Int
        let sourceHeight: Int
        let width: Int
        let height: Int
        let data: Data
    }

    static func preview(_ url: URL, maxDimension: Int) throws -> ImagePreview {
        try Task.checkCancellation()
        guard (256...2048).contains(maxDimension) else { throw AutomationError(.invalidParams, "Invalid preview dimension.") }
        if let type = UTType(filenameExtension: url.pathExtension),
           !(CGImageSourceCopyTypeIdentifiers() as NSArray).contains(type.identifier) {
            throw AutomationError(.notSupported, "The image decoder required for this screenshot is unavailable.")
        }
        let fd = open(url.path, O_RDONLY | O_NOFOLLOW | O_NONBLOCK)
        guard fd >= 0 else { throw AutomationError(.notFound, "Screenshot is not accessible.") }
        let file = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        defer { try? file.close() }
        var attributes = stat()
        guard fstat(fd, &attributes) == 0, attributes.st_mode & S_IFMT == S_IFREG else {
            throw AutomationError(.notFound, "Screenshot is not a regular file.")
        }
        var buffer = [CChar](repeating: 0, count: Int(MAXPATHLEN))
        guard fcntl(fd, F_GETPATH, &buffer) == 0 else {
            throw AutomationError(.notFound, "Screenshot location could not be verified.")
        }
        // Foundation removes system aliases such as /private/var; keep the validated input fixed.
        let openedPath = URL(fileURLWithPath: String(cString: buffer)).resolvingSymlinksInPath().path
        guard openedPath == url.path else {
            throw AutomationError(.notFound, "Screenshot location changed; refresh the Library.")
        }
        guard let data = try file.read(upToCount: 64 * 1024 * 1024 + 1), !data.isEmpty, data.count <= 64 * 1024 * 1024 else {
            throw AutomationError(.invalidParams, "Preview input must be between 1 byte and 64 MiB.")
        }
        guard let source = CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              CGImageSourceGetCount(source) == 1,
              let props = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let rawWidth = props[kCGImagePropertyPixelWidth] as? Int,
              let rawHeight = props[kCGImagePropertyPixelHeight] as? Int,
              rawWidth > 0, rawHeight > 0, rawWidth <= 64_000_000 / rawHeight else {
            throw AutomationError(.invalidParams, "Preview requires a decodable still screenshot of at most 64 megapixels.")
        }
        let orientation = props[kCGImagePropertyOrientation] as? Int ?? 1
        let sourceWidth = (5...8).contains(orientation) ? rawHeight : rawWidth
        let sourceHeight = (5...8).contains(orientation) ? rawWidth : rawHeight
        var edge = min(maxDimension, max(sourceWidth, sourceHeight))
        for _ in 0..<8 {
            try Task.checkCancellation()
            guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, [
                kCGImageSourceCreateThumbnailFromImageAlways: true,
                kCGImageSourceCreateThumbnailWithTransform: true,
                kCGImageSourceThumbnailMaxPixelSize: edge,
                kCGImageSourceShouldCacheImmediately: true
            ] as CFDictionary) else { throw AutomationError(.internal, "Could not decode the saved screenshot.") }
            let output = NSMutableData()
            guard let destination = CGImageDestinationCreateWithData(output, UTType.png.identifier as CFString, 1, nil) else {
                throw AutomationError(.internal, "PNG preview encoding is unavailable.")
            }
            CGImageDestinationAddImage(destination, image, nil)
            guard CGImageDestinationFinalize(destination) else { throw AutomationError(.internal, "Could not encode the screenshot preview.") }
            if output.length <= 2 * 1024 * 1024 {
                return ImagePreview(sourceWidth: sourceWidth, sourceHeight: sourceHeight,
                                    width: image.width, height: image.height, data: output as Data)
            }
            edge = max(1, edge / 2)
        }
        throw AutomationError(.internal, "Could not encode a preview within 2 MiB.")
    }
    struct Item: Equatable {
        var path: String
        var kind: String
        var createdAt: Date
        var sizeBytes: Int
    }

    static func query(_ items: [Item], params: [String: Any], roots: [URL]) throws -> [String: Any] {
        func invalid(_ message: String) -> AutomationError { AutomationError(.invalidParams, message) }
        func text(_ key: String) throws -> String? {
            guard let raw = params[key] else { return nil }
            // Before Library filters existed, a null kind meant all.
            if key == "kind", raw is NSNull { return nil }
            guard let value = raw as? String else { throw invalid("\(key) must be a string.") }
            return value
        }
        let limit: Int
        if let raw = params["limit"] {
            guard let value = AutomationValue.int(raw) else { throw invalid("limit must be an integer.") }
            limit = value
        } else { limit = 20 }
        guard (1...500).contains(limit) else { throw invalid("limit must be between 1 and 500.") }
        let kind = try text("kind") ?? "all"
        guard ["all", "screenshot", "video", "gif"].contains(kind) else { throw invalid("Invalid kind.") }
        let query = (try text("query") ?? "").precomposedStringWithCanonicalMapping.lowercased()
        func date(_ key: String) throws -> Int64? {
            guard let raw = try text(key) else { return nil }
            guard raw.count <= 40,
                  raw.range(of: #"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$"#,
                            options: .regularExpression) != nil else {
                throw invalid("\(key) must be an ISO-8601 timestamp with timezone.")
            }
            // ISO8601DateFormatter is limited to milliseconds, so parse whole seconds and add the digits exactly.
            let fraction = raw.range(of: #"\.\d{1,7}"#, options: .regularExpression)
            let formatter = ISO8601DateFormatter()
            formatter.formatOptions = [.withInternetDateTime]
            guard let parsed = formatter.date(from: fraction.map { raw.replacingCharacters(in: $0, with: "") } ?? raw) else {
                throw invalid("Invalid \(key) date.")
            }
            var offset = 0
            if !raw.hasSuffix("Z") {
                let zone = String(raw.suffix(6))
                let pieces = zone.dropFirst().split(separator: ":").compactMap { Int($0) }
                guard pieces.count == 2, pieces[0] <= 14, pieces[1] < 60,
                      pieces[0] != 14 || pieces[1] == 0 else { throw invalid("Invalid \(key) timezone.") }
                offset = (pieces[0] * 60 + pieces[1]) * 60 * (zone.hasPrefix("-") ? -1 : 1)
            }
            var calendar = Calendar(identifier: .gregorian)
            calendar.timeZone = TimeZone(secondsFromGMT: offset)!
            let parts = calendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: parsed)
            let supplied = raw.prefix(19).split { "-T:".contains($0) }.compactMap { Int($0) }
            guard supplied.count == 6, supplied[0] >= 1,
                  supplied == [parts.year, parts.month, parts.day, parts.hour, parts.minute, parts.second].compactMap({ $0 }) else {
                throw invalid("Invalid \(key) date.")
            }
            let digits = fraction.map { String(raw[$0].dropFirst()) } ?? ""
            let fractionTicks = Int64(digits + String(repeating: "0", count: 7 - digits.count)) ?? 0
            return Int64(parsed.timeIntervalSince1970) * 10_000_000 + fractionTicks
        }
        let since = try date("since"), before = try date("before")
        if let since, let before, since >= before { throw invalid("since must be earlier than before.") }
        let filters: [Any] = [kind, query, since.map { $0 as Any } ?? NSNull(), before.map { $0 as Any } ?? NSNull()]
        let filterData = try JSONSerialization.data(withJSONObject: filters, options: [.sortedKeys, .withoutEscapingSlashes])
        let filterKey = filterData.base64EncodedString()
        let rootData = roots.map { $0.standardizedFileURL.resolvingSymlinksInPath().path }.sorted().joined(separator: "\n")
        let rootKey = SHA256.hash(data: Data(rootData.utf8)).map { String(format: "%02x", $0) }.joined()
        var boundary: Int64?, boundaryPath: String?
        if let cursor = try text("cursor") {
            guard !cursor.isEmpty, cursor.utf8.count <= 16384, let data = Data(base64Encoded: cursor),
                  let decoded = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  decoded.count == 5, AutomationValue.int(decoded["v"]) == 1,
                  decoded["filters"] as? String == filterKey,
                  let cursorRoots = decoded["roots"] as? String,
                  let time = AutomationValue.double(decoded["time"]), let integerTime = Int64(exactly: time),
                  let path = decoded["path"] as? String else {
                throw invalid("Invalid cursor or changed filters; start a fresh query.")
            }
            guard cursorRoots == rootKey else {
                throw AutomationError(.conflict, "Library folders changed; start a fresh query.")
            }
            boundary = integerTime
            boundaryPath = path
        }
        func timestamp(_ item: Item) -> Int64 { Int64(floor(item.createdAt.timeIntervalSince1970 * 1000)) }
        // Filters compare 100 ns units since 1970; pagination keys stay in milliseconds.
        func ticks(_ item: Item) -> Int64 {
            let reference = item.createdAt.timeIntervalSinceReferenceDate
            let seconds = reference.rounded(.down)
            return (Int64(seconds) + Int64(Date.timeIntervalBetween1970AndReferenceDate)) * 10_000_000
                + Int64(((reference - seconds) * 10_000_000).rounded(.down))
        }
        let ordered = items.filter {
            (kind == "all" || $0.kind == kind)
                && (query.isEmpty || ($0.path as NSString).lastPathComponent.precomposedStringWithCanonicalMapping.lowercased().contains(query))
                && (since == nil || ticks($0) >= since!)
                && (before == nil || ticks($0) < before!)
        }.sorted {
            timestamp($0) == timestamp($1) ? $0.path.utf8.lexicographicallyPrecedes($1.path.utf8) : timestamp($0) > timestamp($1)
        }
        let page = Array(ordered.filter {
            guard let boundary, let boundaryPath else { return true }
            return timestamp($0) < boundary ||
                (timestamp($0) == boundary && boundaryPath.utf8.lexicographicallyPrecedes($0.path.utf8))
        }.prefix(limit + 1))
        let formatter = ISO8601DateFormatter()
        var result: [String: Any] = ["items": page.prefix(limit).map { item in
            ["path": item.path, "name": (item.path as NSString).lastPathComponent, "kind": item.kind,
             "createdAt": formatter.string(from: item.createdAt), "sizeBytes": item.sizeBytes] as [String: Any]
        }]
        if page.count > limit {
            let last = page[limit - 1]
            let token: [String: Any] = ["v": 1, "filters": filterKey, "roots": rootKey, "time": timestamp(last), "path": last.path]
            let cursor = try JSONSerialization.data(withJSONObject: token, options: [.sortedKeys]).base64EncodedString()
            guard cursor.utf8.count <= 16384 else { throw invalid("This filename is too long for a Library cursor.") }
            result["nextCursor"] = cursor
        }
        return result
    }

    static func kind(forPath path: String) -> String? {
        switch (path as NSString).pathExtension.lowercased() {
        case "png", "jpg", "jpeg", "webp", "heic": return "screenshot"
        case "mp4", "mov": return "video"
        case "gif": return "gif"
        default: return nil
        }
    }

    /// Newest first, without duplicates.
    static func scan(directories: [URL], extraPaths: [String], tinyClipsOnly: Bool) -> [Item] {
        let keys: [URLResourceKey] = [.isRegularFileKey, .fileSizeKey, .creationDateKey]
        var urls: [URL] = []
        for directory in directories {
            let contents = (try? FileManager.default.contentsOfDirectory(
                at: directory,
                includingPropertiesForKeys: keys,
                options: .skipsHiddenFiles
            )) ?? []
            urls.append(contentsOf: contents.filter {
                !tinyClipsOnly || $0.lastPathComponent.hasPrefix("TinyClips ")
            })
        }
        urls.append(contentsOf: extraPaths.map { URL(fileURLWithPath: $0) })

        var seen = Set<String>()
        var items: [Item] = []
        for url in urls {
            let path = url.standardizedFileURL.path
            guard seen.insert(path).inserted, let kind = kind(forPath: path),
                  let values = try? url.resourceValues(forKeys: Set(keys)),
                  values.isRegularFile == true,
                  let size = values.fileSize, size > 0 else { continue }
            items.append(Item(path: path, kind: kind, createdAt: values.creationDate ?? .distantPast, sizeBytes: size))
        }
        return items.sorted { $0.createdAt > $1.createdAt }
    }
}

// MARK: - Studio highlights

extension AutomationCommandRouter {
    static let highlightCommands: Set<String> = [
        "studio.highlight.list", "studio.highlight.set", "studio.highlight.delete", "studio.highlight.export",
    ]

    /// studio.highlight.*: named ranges of the finished video (studio-project-format.md section 20).
    func studioHighlight(
        _ command: String, _ params: [String: Any],
        validateAccess: @escaping @MainActor () throws -> Void
    ) async throws -> [String: Any] {
        guard let spec = AutomationContract.bundled?.command(named: command) else { throw AutomationError(.notSupported) }
        if let unknown = params.keys.first(where: { spec.params[$0] == nil }) {
            throw AutomationError(.invalidParams, "Unknown parameter \(unknown).")
        }
        do {
            switch command {
            case "studio.highlight.list": return try listStudioHighlights(params)
            case "studio.highlight.set": return try await setStudioHighlight(params, validateAccess: validateAccess)
            case "studio.highlight.delete": return try deleteStudioHighlight(params)
            default: return try await exportStudioHighlight(params)
            }
        } catch StudioProjectError.invalidProject(let message) {
            throw AutomationError(.invalidParams, message)
        } catch StudioProjectFolderError.staleEdit {
            throw AutomationError(.conflict, Self.staleProjectMessage)
        } catch StudioProjectFolderError.missingFile(let name) {
            throw AutomationError(.notFound, "Studio source file \(name) is missing.")
        } catch StudioProjectFolderError.notAProjectFile {
            throw AutomationError(.notFound, "The Studio project folder is unavailable.")
        }
    }

    /// The finished video's length in seconds.
    static func highlightVideoDuration(_ project: StudioProject) -> Double {
        if project.isPlanOnly { return 0 }
        if project.timeline == nil {
            return StudioTimeMap(sourceDuration: project.sources.screen.duration, edits: project.edits).outputDuration
        }
        return ((try? StudioTimelineMap(project: project)) ?? nil)?.duration ?? 0
    }

    static func highlightObject(_ item: StudioHighlightItem) -> [String: Any] {
        func value(_ number: Double?) -> Any { number.map { $0 as Any } ?? NSNull() }
        return [
            "id": item.key.id,
            "name": item.name,
            "tag": item.tag,
            "segmentId": item.key.segmentID.map { $0 as Any } ?? NSNull(),
            "takeId": item.takeID.map { $0 as Any } ?? NSNull(),
            "start": value(item.range?.lowerBound),
            "end": value(item.range?.upperBound),
            "duration": value(item.range.map { $0.upperBound - $0.lowerBound }),
            "needsReview": item.needsReview,
        ]
    }

    /// A non-blank string parameter, or nil when it is left out or null.
    private static func highlightString(_ params: [String: Any], _ key: String) throws -> String? {
        guard let text = try optionalPlanString(params, key) else { return nil }
        guard !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            throw AutomationError(.invalidParams, "\(key) must not be blank.")
        }
        return text
    }

    /// Seconds of the finished video, or nil when left out or null.
    static func highlightSeconds(_ params: [String: Any], _ key: String) throws -> Double? {
        guard let raw = params[key], !(raw is NSNull) else { return nil }
        guard let seconds = AutomationValue.double(raw), seconds.isFinite, seconds >= 0 else {
            throw AutomationError(.invalidParams, "\(key) must be a number of seconds, 0 or more.")
        }
        return seconds
    }

    /// The range `studio.highlight.set` asks for, from what was given and what the highlight
    /// already has. Neither start nor end, for a new highlight, is `fallback`.
    static func highlightSetRange(
        start: Double?, end: Double?, existing: StudioHighlightItem?, fallback: () -> Range<Double>?
    ) throws -> Range<Double> {
        let lower: Double
        let upper: Double
        if let existing {
            guard let from = start ?? existing.range?.lowerBound, let to = end ?? existing.range?.upperBound else {
                throw AutomationError(.invalidParams, "This highlight needs review. Give both start and end.")
            }
            lower = from
            upper = to
        } else if let start, let end {
            lower = start
            upper = end
        } else if start == nil, end == nil {
            guard let range = fallback() else {
                throw AutomationError(.invalidParams, "There is no video to add a highlight to.")
            }
            return range
        } else {
            throw AutomationError(.invalidParams, "Give both start and end, or neither.")
        }
        guard upper > lower else { throw AutomationError(.invalidParams, "end must be after start.") }
        return lower..<upper
    }

    private func highlightResult(_ saved: StudioProject, key: StudioHighlightKey, name: String,
                                 range: Range<Double>) throws -> [String: Any] {
        let item = StudioHighlights.items(in: saved).first { $0.key == key }
        let shown = item?.range ?? range
        return [
            "projectId": saved.id,
            "id": key.id,
            "segmentId": key.segmentID.map { $0 as Any } ?? NSNull(),
            "name": item?.name ?? name,
            "start": shown.lowerBound,
            "end": shown.upperBound,
            "schemaVersion": saved.schemaVersion,
            "modifiedAt": StudioJSON.timestampString(from: saved.modifiedAt),
            "revision": try studioProjectRevision(saved),
        ]
    }

    private func listStudioHighlights(_ params: [String: Any]) throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let project = try currentStudioProject(id)
        return [
            "schemaVersion": project.schemaVersion,
            "duration": Self.highlightVideoDuration(project),
            "highlights": StudioHighlights.items(in: project).map(Self.highlightObject),
            "modifiedAt": StudioJSON.timestampString(from: project.modifiedAt),
            "revision": try studioProjectRevision(project),
        ]
    }

    private func setStudioHighlight(
        _ params: [String: Any], validateAccess: @escaping @MainActor () throws -> Void
    ) async throws -> [String: Any] {
        let projectID = try Self.requiredString(params, "projectId")
        let current = try checkedStudioProject(params, id: projectID)
        let highlightID = try Self.highlightString(params, "id")
        let segmentID = try Self.highlightString(params, "segmentId")
        let askedName = try Self.highlightString(params, "name")?.trimmingCharacters(in: .whitespacesAndNewlines)
        let start = try Self.highlightSeconds(params, "start")
        let end = try Self.highlightSeconds(params, "end")
        guard !current.isPlanOnly else {
            throw AutomationError(.invalidParams, "This plan has nothing recorded yet. Record a segment of the plan before adding a highlight.")
        }
        let key = StudioHighlightKey(segmentID: segmentID, id: highlightID ?? UUID().uuidString)
        let items = StudioHighlights.items(in: current)
        let existing = highlightID == nil ? nil : items.first { $0.key == key }
        if highlightID != nil, existing == nil {
            throw AutomationError(.notFound, segmentID == nil ? "No highlight with ID \(key.id)." : "No highlight with ID \(key.id) in that step.")
        }
        let name = askedName ?? existing?.name ?? StudioHighlights.nextName(existing: StudioHighlights.names(in: current))

        if let segmentID {
            guard current.plan?.segments.contains(where: { $0.id == segmentID }) == true else {
                throw AutomationError(.notFound, "No plan step with ID \(segmentID).")
            }
            guard let step = StudioSegmentExport.find(current, segmentID: segmentID),
                  let segmentIndex = current.plan?.segments.firstIndex(where: { $0.id == segmentID }) else {
                throw AutomationError(.invalidParams, StudioSegmentExport.ineligibleMessage)
            }
            let range = try Self.highlightSetRange(start: start, end: end, existing: existing) {
                let stepMap = (try? StudioTimelineMap(project: step.project)) ?? nil
                return stepMap.flatMap {
                    StudioHighlights.defaultRange(in: step.project, map: $0, playhead: 0, frame: 1.0 / 60)
                }.map { ($0.lowerBound + step.origin)..<($0.upperBound + step.origin) }
            }
            let tolerance = 1e-6
            guard range.lowerBound >= step.origin - tolerance,
                  range.upperBound <= step.origin + step.duration + tolerance else {
                throw AutomationError(.invalidParams, String(
                    format: "start and end must be inside the step, from %.3f to %.3f seconds.",
                    step.origin, step.origin + step.duration))
            }
            let local = max(0, range.lowerBound - step.origin)..<min(step.duration, range.upperBound - step.origin)
            guard !local.isEmpty else { throw AutomationError(.invalidParams, "end must be after start.") }
            let highlight: StudioPlanHighlight
            do {
                highlight = try StudioSegmentExport.makeHighlight(step, id: key.id, name: name, range: local)
            } catch let error as AutomationError {
                throw error
            } catch {
                throw AutomationError(.invalidParams, error.localizedDescription)
            }
            var updated = current
            if let index = updated.plan?.segments[segmentIndex].highlights.firstIndex(where: { $0.id == key.id }) {
                updated.plan?.segments[segmentIndex].highlights[index] = highlight
            } else {
                updated.plan?.segments[segmentIndex].highlights.append(highlight)
            }
            let saved = try saveStudioEdit(updated, replacing: current)
            return try highlightResult(saved, key: key, name: highlight.name, range: range)
        }

        // A legacy recording becomes a one-clip timeline first, as the editor does it.
        var prepared: StudioPreparedTimelineBase?
        var base = current
        if current.timeline == nil {
            let made = try await studioStore.prepareTimelineBase(destination: current)
            prepared = made
            base = made.base
        }
        guard let map = (try? StudioTimelineMap(project: base)) ?? nil else {
            throw AutomationError(.invalidParams, "There is no video to add a highlight to.")
        }
        let range = try Self.highlightSetRange(start: start, end: end, existing: existing) {
            StudioHighlights.defaultRange(in: base, map: map, playhead: 0, frame: 1.0 / 60)
        }
        guard range.upperBound <= map.duration + 1e-6 else {
            throw AutomationError(.invalidParams, String(format: "end must be at most the video's length (%.3f s).", map.duration))
        }
        let index = base.highlights.firstIndex { $0.id == key.id }
        guard let highlight = StudioHighlights.makeProjectHighlight(
            id: key.id, name: name, range: range.lowerBound..<min(range.upperBound, map.duration), in: map,
            existing: index.map { base.highlights[$0] }
        ) else {
            throw AutomationError(.invalidParams, "Studio could not place a highlight from \(range.lowerBound) to \(range.upperBound) seconds.")
        }
        var updated = base
        if let index { updated.highlights[index] = highlight } else { updated.highlights.append(highlight) }
        if updated.schemaVersion < StudioProjectHighlight.minimumSchemaVersion {
            updated.schemaVersion = StudioProjectHighlight.minimumSchemaVersion
        }
        if prepared != nil {
            try validateAccess()
            _ = try checkedStudioProject(params, id: projectID)
        }
        let saved = try saveStudioEdit(updated, replacing: current)
        prepared?.finalize()
        return try highlightResult(saved, key: key, name: highlight.name, range: range)
    }

    private func deleteStudioHighlight(_ params: [String: Any]) throws -> [String: Any] {
        let projectID = try Self.requiredString(params, "projectId")
        let current = try checkedStudioProject(params, id: projectID)
        guard let highlightID = try Self.highlightString(params, "id") else {
            throw AutomationError(.invalidParams, "id is required.")
        }
        let segmentID = try Self.highlightString(params, "segmentId")
        var updated = current
        if let segmentID {
            guard let index = updated.plan?.segments.firstIndex(where: {
                $0.id == segmentID && $0.highlights.contains { $0.id == highlightID }
            }) else {
                throw AutomationError(.notFound, "No highlight with ID \(highlightID) in that step.")
            }
            updated.plan?.segments[index].highlights.removeAll { $0.id == highlightID }
        } else {
            guard updated.highlights.contains(where: { $0.id == highlightID }) else {
                throw AutomationError(.notFound, "No highlight with ID \(highlightID).")
            }
            updated.highlights.removeAll { $0.id == highlightID }
        }
        let saved = try saveStudioEdit(updated, replacing: current)
        return [
            "projectId": saved.id,
            "id": highlightID,
            "segmentId": segmentID.map { $0 as Any } ?? NSNull(),
            "modifiedAt": StudioJSON.timestampString(from: saved.modifiedAt),
            "revision": try studioProjectRevision(saved),
        ]
    }

    /// The GIF limit `studio.highlight.export` asks for: maxBytes (default 10,000,000) and priority.
    static func highlightGifLimit(_ params: [String: Any]) throws -> GifFitLimit {
        var bytes = 10_000_000
        if let raw = params["maxBytes"], !(raw is NSNull) {
            guard let value = AutomationValue.int(raw), (100_000...100_000_000).contains(value) else {
                throw AutomationError(.invalidParams, "maxBytes must be a whole number from 100000 to 100000000.")
            }
            bytes = value
        }
        var priority = GifFitPriority.sharpText
        if let raw = params["priority"], !(raw is NSNull) {
            switch raw as? String {
            case "sharpText": priority = .sharpText
            case "smoothMotion": priority = .smoothMotion
            default: throw AutomationError(.invalidParams, "priority must be sharpText or smoothMotion.")
            }
        }
        return GifFitLimit(bytes: bytes, priority: priority)
    }

    private func exportStudioHighlight(_ params: [String: Any]) async throws -> [String: Any] {
        let id = try Self.requiredString(params, "projectId")
        let planOnlyMessage = "This plan has nothing recorded yet. Record a segment of the plan before exporting."
        guard let highlightID = try Self.highlightString(params, "id") else {
            throw AutomationError(.invalidParams, "id is required.")
        }
        let segmentID = try Self.highlightString(params, "segmentId")
        let rawPath = try Self.requiredString(params, "outputPath")
        let outputURL = URL(fileURLWithPath: (rawPath as NSString).expandingTildeInPath).standardizedFileURL
        let outputDirectory = SaveService.shared.outputDirectoryURL(for: .video).resolvingSymlinksInPath()
        let format = outputURL.pathExtension.lowercased()
        guard format == "mp4" || format == "gif",
              outputURL.deletingLastPathComponent().resolvingSymlinksInPath() == outputDirectory else {
            throw AutomationError(.invalidParams, "outputPath must be an MP4 or GIF directly inside the configured video folder.")
        }
        let isGif = format == "gif"
        if isGif, params["resolution"] != nil || params["quality"] != nil {
            throw AutomationError(.invalidParams, "resolution and quality are only for an MP4.")
        }
        if !isGif, params["maxBytes"] != nil || params["priority"] != nil {
            throw AutomationError(.invalidParams, "maxBytes and priority are only for a GIF.")
        }
        let choice = try Self.studioExportChoice(params)
        let limit = try Self.highlightGifLimit(params)
        guard FileManager.default.fileExists(atPath: outputDirectory.path) else {
            throw AutomationError(.internal, "The configured video-save folder does not exist.")
        }
        guard !FileManager.default.fileExists(atPath: outputURL.path) else {
            throw AutomationError(.invalidParams, "The export destination already exists; choose a new filename.")
        }
        if (try? currentStudioProject(id))?.isPlanOnly == true { throw AutomationError(.invalidParams, planOnlyMessage) }

        let project: StudioProject
        let events: StudioEvents
        if let viewModel = StudioWindowRegistry.shared.automationViewModel(forProjectID: id) {
            guard let prepared = viewModel.prepareAutomationExport() else {
                throw AutomationError(.busy, "The Studio project is not ready to export.")
            }
            project = prepared.0
            events = prepared.1
        } else {
            project = try studioProject(id)
            events = try StudioProjectStore.shared.loadEvents(id: id)
        }
        guard !project.isPlanOnly else { throw AutomationError(.invalidParams, planOnlyMessage) }
        let key = StudioHighlightKey(segmentID: segmentID, id: highlightID)
        guard let item = StudioHighlights.items(in: project).first(where: { $0.key == key }) else {
            throw AutomationError(.notFound, segmentID == nil ? "No highlight with ID \(highlightID)." : "No highlight with ID \(highlightID) in that step.")
        }
        guard let range = item.range else { throw AutomationError(.conflict, StudioHighlightText.needsReviewMessage) }
        guard !StudioFinishedCaptionTrack.wouldDrawStale(project) else {
            throw AutomationError(.conflict, StudioFinishedCaptionTrack.reviewMessage)
        }
        let length = range.upperBound - range.lowerBound
        if isGif, length > StudioHighlights.defaultMaximumLength + 1e-6 {
            throw AutomationError(.invalidParams, StudioHighlightText.tooLongForGif)
        }
        let store = StudioProjectStore.shared
        let paths = try store.paths(for: project)
        let resolvedOutput = outputURL.resolvingSymlinksInPath()
        let sourcePaths = [paths.screenURL.resolvingSymlinksInPath().path]
            + [paths.cameraURL].compactMap { $0?.resolvingSymlinksInPath().path }
        guard !sourcePaths.contains(resolvedOutput.path),
              !resolvedOutput.path.hasPrefix(paths.projectDirectory.resolvingSymlinksInPath().path + "/")
        else {
            throw AutomationError(.invalidParams, "The export destination cannot be inside the Studio project or overwrite a source recording.")
        }

        do {
            if isGif {
                let gif = try await StudioDemoKitSnapshot.renderGif(
                    movie: project, events: events, paths: paths, range: range, cutsRange: true, limit: limit,
                    longSide: 640, framesPerSecond: 15
                )
                // Written beside the destination first and moved into place only when complete, and
                // never over a file that appeared in the meantime.
                let destination = try StudioExportDestination(url: outputURL)
                let staged = outputURL.deletingLastPathComponent().appendingPathComponent(".\(UUID().uuidString).gif")
                defer { try? FileManager.default.removeItem(at: staged) }
                try gif.file.data.write(to: staged, options: .withoutOverwriting)
                do {
                    try destination.commit(staged: staged)
                } catch {
                    guard FileManager.default.fileExists(atPath: outputURL.path) else { throw error }
                    throw AutomationError(.invalidParams, "The export destination already exists; choose a new filename.")
                }
                return [
                    "projectId": id, "path": outputURL.path, "format": "gif", "start": range.lowerBound, "end": range.upperBound,
                    "durationSeconds": length, "width": gif.file.width, "height": gif.file.height,
                    "bytes": gif.file.data.count,
                ]
            }
            let natural = StudioCanvasMath.naturalCanvas(project: project)
            let size = StudioExportPresets.size(naturalWidth: natural.width, naturalHeight: natural.height, resolution: choice.resolution)
            let destination = try StudioExportDestination(url: outputURL)
            try await StudioExporter.export(
                project: project, events: events, paths: paths, outputURL: outputURL,
                renderSize: CGSize(width: size.width, height: size.height),
                codec: CaptureSettings.shared.videoCodec, quality: choice.quality,
                destination: destination, outputRange: range
            )
            let bytes = ((try? FileManager.default.attributesOfItem(atPath: outputURL.path))?[.size] as? NSNumber)?.intValue ?? 0
            return [
                "projectId": id, "path": outputURL.path, "format": "mp4", "start": range.lowerBound, "end": range.upperBound,
                "durationSeconds": length, "width": Int(size.width), "height": Int(size.height), "bytes": bytes,
            ]
        } catch let error as AutomationError {
            throw error
        } catch StudioExporter.Error.staleFinishedCaptions {
            throw AutomationError(.conflict, StudioFinishedCaptionTrack.reviewMessage)
        } catch StudioExporter.Error.planOnly {
            throw AutomationError(.invalidParams, planOnlyMessage)
        } catch let error as StudioEditorInputError {
            throw AutomationError(.invalidParams, error.localizedDescription)
        } catch {
            throw AutomationError(.internal, "Highlight export failed: \(error.localizedDescription)")
        }
    }
}
