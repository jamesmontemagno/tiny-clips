import AppKit
import AVFoundation
import Carbon.HIToolbox
import SwiftUI
import UniformTypeIdentifiers

// MARK: - Registry

extension Notification.Name {
    /// Posted on the main thread when a Studio editor has opened, and again when it has closed.
    /// Between the two it may have exported its project, or deleted it.
    static let studioProjectsDidChange = Notification.Name("TinyClipsStudioProjectsDidChange")
}

enum StudioVideoOpenError: LocalizedError {
    case noVideoTrack

    var errorDescription: String? { L10n.text("ProjectUINoReadableVideo") }
}

struct StudioEditorInputError: LocalizedError {
    var errorDescription: String? { message }
    private let message: String
    init(_ message: String) { self.message = message }
}

struct StudioLibraryVideoSelection {
    let url: URL
    let recording: StudioProject?

    @MainActor
    static func resolve(
        url: URL, store: StudioProjectStore = .shared,
        openManifest: (String) throws -> StudioProject?
    ) async throws -> Self {
        let stored = try await Task.detached(priority: .userInitiated) { () throws -> StudioProject? in
            guard let id = try store.findProjectID(exportedPath: url.path) else { return nil }
            return try store.load(id: id)
        }.value
        guard let stored else { return Self(url: url, recording: nil) }
        let current = try openManifest(stored.id) ?? stored
        // Keep the full manifest until the store stages a single recording's layers.
        return Self(url: url, recording: StudioTimelineEditing.singleRecording(from: current) == nil ? nil : current)
    }
}

enum StudioVideoFile {
    #if APPSTORE
    static let needsOwnedSource = true
    #else
    static let needsOwnedSource = false
    #endif

    static func supports(_ url: URL) -> Bool {
        url.isFileURL && ["mp4", "mov"].contains(url.pathExtension.lowercased())
    }
}

/// Opens Studio editor windows, one per project, and knows which projects are open.
@MainActor
final class StudioWindowRegistry {
    static let shared = StudioWindowRegistry()

    private var windows: [String: StudioWindow] = [:]
    private var editorHiddenForRecording: StudioWindow?
    /// Run once when a project's window closes. Set for a window opened straight after a recording.
    private var closeHandlers: [String: @MainActor () -> Void] = [:]

    /// Projects open in an editor. Storage cleanup must leave these alone.
    var openProjectIDs: Set<String> {
        Set(windows.keys)
    }

    func automationViewModel(forProjectID id: String) -> StudioViewModel? {
        windows[id]?.automationViewModel
    }

    func recordSegment(forProjectID id: String, segment: StudioSegmentRecordingRequest? = nil) async throws -> StudioProject? {
        try await recordWithEditorHidden(forProjectID: id) { manager in
            try await manager.recordStudioSegment(segment)
        }
    }

    /// Records a camera-only take for a plan segment. The file is the caller's to import and delete.
    func recordCameraSegment(forProjectID id: String, segment: StudioSegmentRecordingRequest) async throws -> URL? {
        var recorded: URL?
        do {
            return try await recordWithEditorHidden(forProjectID: id) { manager in
                let url = try await manager.recordStudioCameraTake(segment)
                recorded = url
                return url
            }
        } catch {
            // The editor closed or the task was cancelled after the take finished: nobody is left to import it.
            if let recorded { try? FileManager.default.removeItem(at: recorded) }
            throw error
        }
    }

    private func recordWithEditorHidden<Output>(
        forProjectID id: String,
        _ record: (CaptureManager) async throws -> Output
    ) async throws -> Output {
        try Task.checkCancellation()
        guard let window = windows[id], let manager = CaptureManager.current else {
            throw StudioEditorInputError(L10n.text("ProjectUIOpenBeforeSegment"))
        }
        guard editorHiddenForRecording == nil, !manager.isAnyCaptureInProgress else {
            throw StudioEditorInputError(L10n.text("ProjectUIFinishCapture"))
        }
        window.automationViewModel.pause()
        // Ordering out, not closing, retains the project, selection and undo stack. The registry
        // continues protecting the working folder from cleanup throughout capture and finalization.
        editorHiddenForRecording = window
        window.orderOut(nil)
        defer {
            editorHiddenForRecording = nil
            if windows[id] === window { WindowPresenter.shared.present(window) }
        }
        let take = try await record(manager)
        try Task.checkCancellation()
        guard windows[id] === window else { throw CancellationError() }
        return take
    }

    func chooseLibraryVideo(forProjectID id: String) async throws -> StudioLibraryVideoSelection? {
        try Task.checkCancellation()
        guard let window = windows[id], window.attachedSheet == nil else {
            throw StudioEditorInputError(L10n.text("ProjectUIFinishDialog"))
        }
        guard let url = await ClipsLibraryVideoChooser.choose(attachedTo: window) else { return nil }
        try Task.checkCancellation()
        let selection = try await StudioLibraryVideoSelection.resolve(url: url) { linkedID in
            guard let model = automationViewModel(forProjectID: linkedID) else { return nil }
            guard let current = model.timelineImportSnapshot() else {
                throw StudioEditorInputError(L10n.text("ProjectUILinkedNotReady"))
            }
            return current
        }
        guard windows[id] === window else { throw CancellationError() }
        return selection
    }

    var hasOpenWindows: Bool {
        !windows.isEmpty
    }

    /// Writes the unsaved edits of every open editor. For the moment the app quits.
    func saveAllBeforeQuitting() {
        for window in windows.values {
            window.saveBeforeQuitting()
        }
    }

    /// Opens the project a video was exported from. Returns false when the video did not come
    /// from a project that is still stored.
    @discardableResult
    func openProject(forExportedVideoAt url: URL) -> Bool {
        guard let projectID = try? StudioProjectStore.shared.findProjectID(exportedPath: url.path)
        else {
            return false
        }
        open(projectID: projectID)
        return true
    }

    /// Opens an existing video in Studio as a flat project (one per video). Returns false when
    /// the video cannot be read.
    @discardableResult
    func openVideo(at url: URL) async -> Bool {
        (try? await openVideo(at: url, validateAccess: {})) ?? false
    }

    @discardableResult
    func openVideo(
        at url: URL,
        copyVideo: Bool = StudioVideoFile.needsOwnedSource,
        validateAccess: () throws -> Void,
        prepare: ((URL) async throws -> StudioFlatProjectRequest)? = nil
    ) async throws -> Bool {
        let exportedProjectID: String?
        do {
            exportedProjectID = try StudioProjectStore.shared.findProjectID(exportedPath: url.path)
        } catch {
            SaveService.shared.showError(L10n.format("ProjectUIOpenVideoError", error.studioDisplayMessage))
            return false
        }
        if let projectID = exportedProjectID {
            try validateAccess()
            open(projectID: projectID)
            return windows[projectID] != nil
        }
        var request: StudioFlatProjectRequest
        do {
            request = try await (prepare ?? Self.flatProjectRequest)(url)
        } catch {
            try validateAccess()
            SaveService.shared.showError(L10n.format("ProjectUIOpenVideoError", error.studioDisplayMessage))
            return false
        }
        try validateAccess()
        request.copyVideo = copyVideo
        let store = StudioProjectStore.shared
        let project: StudioProject
        var validationFailure: Error?
        func revalidate() throws {
            do { try validateAccess() } catch {
                validationFailure = error
                throw error
            }
        }
        do {
            if let owned = try store.existingOwnedFlatVideo(request: request, preferredID: frontmostStudioID,
                                                            validateAccess: revalidate) {
                project = owned
            } else {
                let prepared: StudioProjectStore.PreparedFlatVideo
                if copyVideo {
                    let copyRequest = request
                    prepared = try await Task.detached(priority: .userInitiated) {
                        try StudioProjectStore.shared.prepareFlatVideo(request: copyRequest)
                    }.value
                } else {
                    prepared = try store.prepareFlatVideo(request: request)
                }
                try revalidate()
                project = try store.commitFlatVideo(prepared, preferredID: frontmostStudioID, validateAccess: revalidate)
            }
        } catch {
            if let validationFailure { throw validationFailure }
            try validateAccess()
            SaveService.shared.showError(L10n.format("ProjectUIOpenVideoError", error.studioDisplayMessage))
            return false
        }
        if let model = windows[project.id]?.automationViewModel, !project.sources.screen.external,
           let paths = try? store.paths(for: project) {
            model.adoptOwnedScreen(of: project, paths: paths)
        }
        open(projectID: project.id)
        return windows[project.id] != nil
    }

    private var frontmostStudioID: String? {
        NSApp.orderedWindows.compactMap { ($0 as? StudioWindow)?.projectID }.first
    }

    /// Only a new draft whose preview has landed takes over from the trimmer.
    func continueTrimmer(_ handoff: StudioTrimmerHandoff, from trimmer: VideoTrimmerWindow) async throws -> String? {
        let store = StudioProjectStore.shared
        var draft = trimmer.committedDraft.flatMap {
            $0.matches(handoff) && store.exists(id: $0.project.id) ? $0 : nil
        }
        if draft == nil {
            var request = try await Self.flatProjectRequest(for: handoff.url)
            guard request.identityBeforeReadingMetadata == handoff.source else {
                throw StudioEditorInputError(L10n.text("ProjectUIVideoChanged"))
            }
            while draft == nil {
                try Task.checkCancellation()
                guard trimmer.isContinuing else { return nil }
                let match = try store.trimmerMatch(request: request, preferredID: frontmostStudioID)
                let choice = await trimmer.chooseStudioDraft(for: handoff, match: match)
                guard trimmer.isContinuing else { return nil }
                switch choice {
                case .back:
                    return nil
                case .openExisting:
                    guard let match,
                          try store.trimmerMatch(request: request, preferredID: frontmostStudioID)?.id == match.id
                    else { continue }
                    open(projectID: match.id)
                    return nil
                case .newDraft(let useSpeed):
                    request.copyVideo = !handoff.plan.sourceIsSaved || match != nil || StudioVideoFile.needsOwnedSource
                    let copyRequest = request
                    let prepared = try await Task.detached(priority: .userInitiated) {
                        try StudioProjectStore.shared.prepareFlatVideo(request: copyRequest, forTrimmer: true)
                    }.value
                    guard trimmer.isContinuing else { return nil }
                    draft = try store.commitTrimmerDraft(prepared, handoff: handoff, useSelectedSpeed: useSpeed,
                                                         expectedMatchID: match?.id, preferredID: frontmostStudioID)
                    if let draft { trimmer.committedDraft = draft }
                }
            }
        }

        guard let draft else { return nil }
        let id = draft.project.id
        if windows[id] != nil {
            open(projectID: id)
            return nil
        }
        let window = showEditor(projectID: id, loadsOnAppear: false)
        let model = window.automationViewModel
        await model.load(from: (draft, handoff.initialSourceTime))
        guard windows[id] === window else {
            throw StudioEditorInputError(L10n.text("ProjectUIClosedBeforePreview"))
        }
        guard model.isReady, model.player?.currentItem?.status == .readyToPlay else {
            window.close()
            if case .unavailable(let message) = model.state { throw StudioEditorInputError(message) }
            throw StudioEditorInputError(L10n.text("ProjectUIPreviewNotOpen"))
        }
        guard trimmer.isContinuing else { return nil }
        // The host removes the disposable take on completion. Never discard a replacement.
        if !handoff.plan.sourceIsSaved, try store.videoSourceIdentity(at: handoff.url) != handoff.source {
            throw StudioEditorInputError(L10n.text("ProjectUITemporaryChanged"))
        }
        WindowPresenter.shared.present(window)
        return id
    }

    private static func flatProjectRequest(for url: URL) async throws -> StudioFlatProjectRequest {
        let source = try StudioProjectStore.shared.videoSourceIdentity(at: url)
        let asset = AVURLAsset(url: url)
        guard let track = try await asset.loadTracks(withMediaType: .video).first else {
            throw StudioVideoOpenError.noVideoTrack
        }
        let (naturalSize, transform, nominalFrameRate) = try await track.load(.naturalSize, .preferredTransform, .nominalFrameRate)
        let duration = try await asset.load(.duration).seconds
        // A rotated video is shown, and so measured, after its transform.
        let size = CGRect(origin: .zero, size: naturalSize).applying(transform).size
        guard size.width.isFinite, size.height.isFinite,
              size.width >= 1, size.height >= 1,
              size.width < Double(Int.max), size.height < Double(Int.max),
              duration.isFinite, duration > 0 else {
            throw StudioVideoOpenError.noVideoTrack
        }
        let width = Int(size.width.rounded())
        let height = Int(size.height.rounded())
        var request = StudioFlatProjectRequest(
            videoURL: url,
            width: width,
            height: height,
            duration: duration,
            frameRate: nominalFrameRate > 0 ? Double(nominalFrameRate) : 30,
            appVersion: Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
        )
        request.identityBeforeReadingMetadata = source
        return request
    }

    /// Opens the editor for a project, or brings its window forward when it is already open.
    /// `onClose` runs once after that window has closed.
    func open(projectID: String, onClose: (@MainActor () -> Void)? = nil) {
        _ = showEditor(projectID: projectID, loadsOnAppear: true)
        if let onClose { afterClose(projectID: projectID, perform: onClose) }
    }

    func afterClose(projectID: String, perform: @escaping @MainActor () -> Void) {
        guard windows[projectID] != nil else { perform(); return }
        let previous = closeHandlers[projectID]
        closeHandlers[projectID] = { previous?(); perform() }
    }

    private func showEditor(projectID: String, loadsOnAppear: Bool) -> StudioWindow {
        let window: StudioWindow
        if let existing = windows[projectID] {
            window = existing
        } else {
            // Said before the window reads its project, so that a storage cleanup that is
            // under way cannot take the project's folder from under it.
            StudioProjectStore.shared.beginUse(id: projectID)
            window = StudioWindow(projectID: projectID, loadsOnAppear: loadsOnAppear) { [weak self] id in
                self?.windowDidClose(projectID: id)
            }
            windows[projectID] = window
            // An editor window gets a Dock icon and the menu bar, as the screenshot editor does.
            TinyClipsActivationPolicy.applyCurrent()
            NotificationCenter.default.post(name: .studioProjectsDidChange, object: nil)
        }
        // Shown on the next run loop turn so it does not fight menu tracking or a closing panel.
        DispatchQueue.main.async { [weak self] in
            guard self?.windows[projectID] === window, self?.editorHiddenForRecording !== window else { return }
            WindowPresenter.shared.present(window)
        }
        return window
    }

    // MARK: Project files

    /// Asks for a project that was saved as a folder, and opens it.
    func chooseProjectFileToOpen() {
        let panel = Self.makeOpenProjectPanel()
        guard panel.runModal() == .OK, let url = panel.url else { return }
        openProjectFile(at: url)
    }

    /// The open panel for a saved project, for `openProjectFile(at:)`.
    static func makeOpenProjectPanel() -> NSOpenPanel {
        let panel = NSOpenPanel()
        panel.title = L10n.text("StudioOpenTitle")
        panel.prompt = L10n.text("StudioOpen")
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = true
        #if APPSTORE
        // The App Store build may read only what was chosen. A `.tinyclips` file chosen by
        // itself would leave the recordings beside it out of reach, so the folder is chosen.
        panel.canChooseFiles = false
        panel.message = L10n.text("StudioChooseProjectFolder")
        #else
        panel.canChooseFiles = true
        panel.message = L10n.text("StudioChooseProjectFile")
        if let type = UTType(filenameExtension: StudioProjectStore.projectFileExtension) {
            panel.allowedContentTypes = [type, .folder]
        }
        #endif
        return panel
    }

    /// Opens a project from its `.tinyclips` file, or from the folder that holds one: the
    /// project is copied into Studio's own storage as a new draft, and that copy is opened. What
    /// was chosen is only read.
    func openProjectFile(at url: URL) {
        Task { [weak self] in
            let result: Result<String, Error> = await Task.detached(priority: .userInitiated) {
                Result {
                    let store = StudioProjectStore.shared
                    return try store.importProjectFolder(projectFile: store.projectFile(at: url)).id
                }
            }.value
            guard let self else { return }
            switch result {
            case .success(let projectID):
                #if APPSTORE
                do {
                    let store = StudioProjectStore.shared
                    let file = try store.projectFile(at: url)
                    let bookmark = try file.deletingLastPathComponent().bookmarkData(
                        options: [.withSecurityScope], includingResourceValuesForKeys: nil, relativeTo: nil)
                    try store.rememberDestination(id: projectID, file: file, bookmark: bookmark)
                } catch {
                    SaveService.shared.showError(L10n.format("ProjectUIRememberError", error.studioDisplayMessage))
                }
                #endif
                self.open(projectID: projectID)
            case .failure(let error):
                #if APPSTORE
                // Opened from the Finder, the file is all the app was given. Asking for its
                // folder gives it the recordings as well.
                if let folderError = error as? StudioProjectFolderError,
                   case .missingFile = folderError,
                   url.pathExtension.lowercased() == StudioProjectStore.projectFileExtension,
                   let folder = self.chooseFolder(of: url) {
                    self.openProjectFile(at: folder)
                    return
                }
                #endif
                SaveService.shared.showError(L10n.format("ProjectUIOpenFailure", error.studioDisplayMessage))
            }
        }
    }

    #if APPSTORE
    private func chooseFolder(of projectFile: URL) -> URL? {
        let panel = NSOpenPanel()
        panel.title = L10n.text("StudioOpenTitle")
        panel.message = L10n.format("ProjectUIContainingFolder", projectFile.lastPathComponent)
        panel.prompt = L10n.text("StudioOpen")
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.directoryURL = projectFile.deletingLastPathComponent()
        return panel.runModal() == .OK ? panel.url : nil
    }
    #endif

    private func windowDidClose(projectID: String) {
        guard let closed = windows.removeValue(forKey: projectID) else { return }
        StudioProjectStore.shared.endUse(id: projectID)
        let closeHandler = closeHandlers.removeValue(forKey: projectID)
        // Finished on the next run loop turn, so the window is not deallocated while it is closing.
        DispatchQueue.main.async {
            _ = closed
            TinyClipsActivationPolicy.applyCurrent()
            // The list in Settings hears now that the project is closed, and once more when a
            // cleanup that this starts has removed what it removes.
            NotificationCenter.default.post(name: .studioProjectsDidChange, object: nil)
            StudioMaintenance.cleanUp { removed in
                if let removed, removed > 0 {
                    NotificationCenter.default.post(name: .studioProjectsDidChange, object: nil)
                }
            }
            closeHandler?()
#if APPSTORE
            StoreReviewPromptCoordinator.shared.editorWindowClosed()
#endif
        }
    }
}

// MARK: - Menu

/// The Studio menu. Its items have no target, so they reach the key `StudioWindow` through the
/// responder chain and are disabled while another window is in front.
///
/// Only Export has a key equivalent here. The other shortcuts are single keys (Space, arrows, I, O,
/// S, X, R, Z, L, Shift-I, Shift-O, Delete, and 1 to 4), which as menu key equivalents would be taken from text fields in every
/// window, so `StudioWindow` handles them itself. That also keeps them working while Tiny Clips
/// runs without a Dock icon and its menu bar is not shown.
@MainActor
enum StudioMenuCommands {
    private static let menuTitle = "Studio"

    static func installIfNeeded() {
        guard let mainMenu = NSApp.mainMenu, mainMenu.item(withTitle: menuTitle) == nil else { return }

        let menu = NSMenu(title: menuTitle)
        let openItem = menuItem(L10n.text("StudioOpenProject"), action: "studioOpenProject:")
        openItem.keyEquivalent = "o"
        openItem.keyEquivalentModifierMask = [.command]
        menu.addItem(openItem)
        let recentItem = NSMenuItem(title: L10n.text("StudioOpenRecent"), action: nil, keyEquivalent: "")
        let recentMenu = NSMenu(title: L10n.text("StudioOpenRecent"))
        recentMenu.delegate = StudioRecentProjectsMenu.shared
        recentItem.submenu = recentMenu
        menu.addItem(recentItem)
        let saveItem = menuItem(L10n.text("StudioSaveProject"), action: "studioSaveProject:")
        saveItem.keyEquivalent = "s"
        saveItem.keyEquivalentModifierMask = [.command]
        menu.addItem(saveItem)
        let saveAsItem = menuItem(L10n.text("StudioSaveProjectAs"), action: "studioSaveProjectAs:")
        saveAsItem.keyEquivalent = "s"
        saveAsItem.keyEquivalentModifierMask = [.command, .shift]
        menu.addItem(saveAsItem)
        let exportItem = menuItem(L10n.text("StudioExport"), action: "studioExport:")
        exportItem.keyEquivalent = "e"
        exportItem.keyEquivalentModifierMask = [.command]
        menu.addItem(exportItem)
        menu.addItem(menuItem(L10n.text("StudioMakeGif"), action: "studioMakeGif:"))
        menu.addItem(menuItem(L10n.text("StudioExportHighlight"), action: "studioExportHighlightVideo:"))
        menu.addItem(menuItem(L10n.text("StudioDeleteProject"), action: "studioDeleteProject:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("StudioUndo"), action: "studioUndo:"))
        menu.addItem(menuItem(L10n.text("StudioRedo"), action: "studioRedo:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("ProjectUIAddVideoMenu"), action: "studioAddVideo:"))
        menu.addItem(menuItem(L10n.text("ProjectUISplitClip"), action: "studioSplitClip:"))
        menu.addItem(planMenuItem())
        menu.addItem(menuItem(L10n.text("ProjectUIHideControls"), action: "studioToggleInspector:"))
        let timelineItem = menuItem(L10n.text("ProjectUIHideTimeline"), action: "studioToggleTimeline:")
        timelineItem.keyEquivalent = "t"
        timelineItem.keyEquivalentModifierMask = [.command, .option]
        menu.addItem(timelineItem)
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("ProjectUIPlayPause"), action: "studioTogglePlayback:"))
        menu.addItem(menuItem(L10n.text("TrimPreviousFrameMenu"), action: "studioPreviousFrame:"))
        menu.addItem(menuItem(L10n.text("TrimNextFrameMenu"), action: "studioNextFrame:"))
        menu.addItem(menuItem(L10n.text("ProjectUIBackSecond"), action: "studioBackOneSecond:"))
        menu.addItem(menuItem(L10n.text("ProjectUIForwardSecond"), action: "studioForwardOneSecond:"))
        menu.addItem(menuItem(L10n.text("ProjectUIGoStart"), action: "studioGoToStart:"))
        menu.addItem(menuItem(L10n.text("ProjectUIGoEnd"), action: "studioGoToEnd:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("StudioLabelAnnotateThisFrame"), action: "studioAnnotateFrame:"))
        menu.addItem(menuItem(L10n.text("StudioLabelCopyFrame"), action: "studioCopyFrame:"))
        menu.addItem(menuItem(L10n.text("StudioLabelSaveFrameAsImage"), action: "studioSaveFrame:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("LaneUIStartHere"), action: "studioMarkIn:"))
        menu.addItem(menuItem(L10n.text("LaneUIEndHere"), action: "studioMarkOut:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("ProjectUIAddHighlight"), action: "studioAddHighlight:"))
        menu.addItem(menuItem(L10n.text("ProjectUIHighlightIn"), action: "studioHighlightIn:"))
        menu.addItem(menuItem(L10n.text("ProjectUIHighlightOut"), action: "studioHighlightOut:"))
        menu.addItem(menuItem(L10n.text("ProjectUILoopHighlight"), action: "studioLoopHighlight:"))
        menu.addItem(menuItem(L10n.text("ProjectUIRemoveHighlight"), action: "studioRemoveHighlight:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("StudioLabelAddZoom"), action: "studioAddZoom:"))
        menu.addItem(menuItem(L10n.text("StudioLabelDeleteZoom"), action: "studioDeleteZoom:"))
        menu.addItem(menuItem(L10n.text("StudioLabelPreviousZoom"), action: "studioPreviousZoom:"))
        menu.addItem(menuItem(L10n.text("StudioLabelNextZoom"), action: "studioNextZoom:"))
        menu.addItem(menuItem(L10n.text("StudioLabelSuggestZooms"), action: "studioSuggestZooms:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("StudioLabelSplitScene"), action: "studioSplitScene:"))
        menu.addItem(menuItem(L10n.text("StudioLabelDeleteScene"), action: "studioDeleteScene:"))
        menu.addItem(menuItem(L10n.text("StudioLabelPreviousScene"), action: "studioPreviousScene:"))
        menu.addItem(menuItem(L10n.text("StudioLabelNextScene"), action: "studioNextScene:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("StudioLabelAddCut"), action: "studioAddCut:"))
        menu.addItem(menuItem(L10n.text("StudioLabelDeleteCut"), action: "studioDeleteCut:"))
        menu.addItem(menuItem(L10n.text("StudioLabelPreviousCut"), action: "studioPreviousCut:"))
        menu.addItem(menuItem(L10n.text("StudioLabelNextCut"), action: "studioNextCut:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("StudioLabelAddSpeedChange"), action: "studioAddSpeed:"))
        menu.addItem(menuItem(L10n.text("StudioLabelDeleteSpeedChange"), action: "studioDeleteSpeed:"))
        menu.addItem(menuItem(L10n.text("StudioLabelPreviousSpeedChange"), action: "studioPreviousSpeed:"))
        menu.addItem(menuItem(L10n.text("StudioLabelNextSpeedChange"), action: "studioNextSpeed:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("ProjectUIAddArrow"), action: "studioAddArrow:"))
        menu.addItem(menuItem(L10n.text("ProjectUIAddCallout"), action: "studioAddCallout:"))
        menu.addItem(menuItem(L10n.text("ProjectUIAddText"), action: "studioAddText:"))
        menu.addItem(menuItem(L10n.text("ProjectUIAddRectangle"), action: "studioAddRectangle:"))
        menu.addItem(menuItem(L10n.text("ProjectUIAddEllipse"), action: "studioAddEllipse:"))
        menu.addItem(menuItem(L10n.text("ProjectUIAddRedaction"), action: "studioAddRedaction:"))
        menu.addItem(menuItem(L10n.text("ProjectUIAddEmoji"), action: "studioAddEmoji:"))
        menu.addItem(menuItem(L10n.text("ProjectUIAddLens"), action: "studioAddMagnify:"))
        menu.addItem(menuItem(L10n.text("StudioSpotlightAdd"), action: "studioAddSpotlight:"))
        menu.addItem(menuItem(L10n.text("StudioLabelCopyAnnotation"), action: "studioCopyAnnotation:"))
        menu.addItem(menuItem(L10n.text("StudioLabelPasteAnnotation"), action: "studioPasteAnnotation:"))
        let duplicateItem = menuItem(L10n.text("ProjectUIDuplicateAnnotation"), action: "studioDuplicateAnnotation:")
        duplicateItem.keyEquivalent = "d"
        duplicateItem.keyEquivalentModifierMask = [.command]
        menu.addItem(duplicateItem)
        menu.addItem(menuItem(L10n.text("StudioLabelDeleteAnnotation"), action: "studioDeleteAnnotation:"))
        menu.addItem(menuItem(L10n.text("ProjectUIPreviousAnnotation"), action: "studioPreviousAnnotation:"))
        menu.addItem(menuItem(L10n.text("ProjectUINextAnnotation"), action: "studioNextAnnotation:"))
        menu.addItem(menuItem(L10n.text("ProjectUIBringForward"), action: "studioBringAnnotationForward:"))
        menu.addItem(menuItem(L10n.text("ProjectUISendBack"), action: "studioSendAnnotationBack:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(StudioLaneText.layout(.screen), action: "studioLayoutScreen:"))
        menu.addItem(menuItem(StudioLaneText.layout(.bubble), action: "studioLayoutBubble:"))
        menu.addItem(menuItem(StudioLaneText.layout(.sideBySide), action: "studioLayoutSideBySide:"))
        menu.addItem(menuItem(StudioLaneText.layout(.camera), action: "studioLayoutCamera:"))

        let item = NSMenuItem(title: menuTitle, action: nil, keyEquivalent: "")
        item.submenu = menu
        mainMenu.addItem(item)
    }

    private static func menuItem(_ title: String, action: String) -> NSMenuItem {
        NSMenuItem(title: title, action: NSSelectorFromString(action), keyEquivalent: "")
    }

    /// Option-Command and an arrow move the chosen segment; `StudioWindow` handles them itself too.
    private static func planMenuItem() -> NSMenuItem {
        let menu = NSMenu(title: L10n.text("StudioPlan"))
        menu.addItem(menuItem(L10n.text("StudioShowPlan"), action: "studioTogglePlan:"))
        menu.addItem(menuItem(L10n.text("StudioCreatePlan"), action: "studioCreatePlan:"))
        menu.addItem(.separator())
        menu.addItem(menuItem(L10n.text("StudioLabelAddSegment"), action: "studioAddSegment:"))
        menu.addItem(menuItem(L10n.text("ProjectUIRecordSegment"), action: "studioRecordSegment:"))
        menu.addItem(menuItem(L10n.text("StudioLabelNextSegmentToRecord"), action: "studioNextSegment:"))
        let upItem = menuItem(L10n.text("ProjectUIMoveUp"), action: "studioMoveSegmentUp:")
        upItem.keyEquivalent = String(utf16CodeUnits: [unichar(NSUpArrowFunctionKey)], count: 1)
        upItem.keyEquivalentModifierMask = [.command, .option]
        menu.addItem(upItem)
        let downItem = menuItem(L10n.text("ProjectUIMoveDown"), action: "studioMoveSegmentDown:")
        downItem.keyEquivalent = String(utf16CodeUnits: [unichar(NSDownArrowFunctionKey)], count: 1)
        downItem.keyEquivalentModifierMask = [.command, .option]
        menu.addItem(downItem)
        let item = NSMenuItem(title: L10n.text("StudioPlan"), action: nil, keyEquivalent: "")
        item.submenu = menu
        return item
    }
}

/// Fills the Open Recent menu each time it opens, with what the front Studio window has read.
final class StudioRecentProjectsMenu: NSObject, NSMenuDelegate {
    static let shared = StudioRecentProjectsMenu()

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        let recent = (NSApp.keyWindow as? StudioWindow)?.recentProjects ?? []
        guard !recent.isEmpty else {
            let empty = NSMenuItem(title: L10n.text("StudioNoProjects"), action: nil, keyEquivalent: "")
            empty.isEnabled = false
            menu.addItem(empty)
            return
        }
        for summary in recent {
            let item = NSMenuItem(
                title: StudioRecentProjectsMenu.title(for: summary),
                action: #selector(StudioWindow.studioOpenRecent(_:)),
                keyEquivalent: ""
            )
            item.representedObject = summary.id
            menu.addItem(item)
        }
    }

    private static let dateFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateStyle = .medium
        formatter.timeStyle = .short
        return formatter
    }()

    /// A project's name with when it was recorded: two recordings can have one name.
    static func title(for summary: StudioProjectSummary) -> String {
        let name = summary.name.trimmingCharacters(in: .whitespacesAndNewlines)
        let shown = name.isEmpty ? L10n.text("MenuUntitledRecording") : name
        return "\(shown), \(dateFormatter.string(from: summary.createdAt))"
    }
}

// MARK: - Window

final class StudioWindow: NSWindow, NSWindowDelegate {
    fileprivate let projectID: String
    private let viewModel: StudioViewModel
    private var onClose: ((String) -> Void)?
    var automationViewModel: StudioViewModel { viewModel }

    init(projectID: String, loadsOnAppear: Bool = true, onClose: @escaping (String) -> Void) {
        self.projectID = projectID
        self.onClose = onClose
        self.viewModel = StudioViewModel(projectID: projectID)

        super.init(
            contentRect: NSRect(x: 0, y: 0, width: 1180, height: 760),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )

        title = "Tiny Clips Studio"
        isReleasedWhenClosed = false
        minSize = NSSize(width: 980, height: 672)
        delegate = self
        center()
        StudioMenuCommands.installIfNeeded()

        viewModel.audioPickerWindow = self
        viewModel.requestClose = { [weak self] in
            self?.close()
        }
        viewModel.presentWindow = { [weak self] in
            guard let self else { return }
            WindowPresenter.shared.present(self)
        }
        viewModel.isWindowInFront = { [weak self] in
            guard let self else { return false }
            return NSApp.isActive && (isKeyWindow || isMainWindow)
        }
        contentView = NSHostingView(rootView: StudioRootView(viewModel: viewModel, loadsOnAppear: loadsOnAppear))
    }

    // MARK: NSWindowDelegate

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        viewModel.shouldClose()
    }

    func windowDidBecomeKey(_ notification: Notification) {
        // The main menu is rebuilt when scenes change, which can drop the Studio menu.
        StudioMenuCommands.installIfNeeded()
        // Other projects may have been made, opened, or deleted while this window was behind.
        viewModel.refreshRecentProjects()
    }

    func windowWillClose(_ notification: Notification) {
        viewModel.audioPickerWindow = nil
        viewModel.requestClose = nil
        viewModel.presentWindow = nil
        viewModel.isWindowInFront = nil
        viewModel.tearDown()
        // Cleared before it is called, so a second close cannot report twice.
        let callback = onClose
        onClose = nil
        callback?(projectID)
    }

    // MARK: Menu actions

    func saveBeforeQuitting() { viewModel.saveBeforeQuitting() }

    /// The other projects, for the Open Recent menu.
    var recentProjects: [StudioProjectSummary] { viewModel.recentProjects }

    @objc func studioOpenProject(_ sender: Any?) { StudioWindowRegistry.shared.chooseProjectFileToOpen() }
    @objc func studioOpenRecent(_ sender: Any?) {
        guard let projectID = (sender as? NSMenuItem)?.representedObject as? String else { return }
        StudioWindowRegistry.shared.open(projectID: projectID)
    }
    @objc func studioSaveProject(_ sender: Any?) { viewModel.saveProjectFolder() }
    @objc func studioSaveProjectAs(_ sender: Any?) { viewModel.saveProjectFolder(saveAs: true) }
    @objc func studioDeleteProject(_ sender: Any?) { viewModel.deleteProject() }

    @objc func studioExport(_ sender: Any?) { viewModel.export() }
    @objc func studioMakeGif(_ sender: Any?) { viewModel.makeGif() }
    @objc func studioExportHighlightVideo(_ sender: Any?) { viewModel.exportHighlightVideo() }
    @objc func studioAddHighlight(_ sender: Any?) { viewModel.addHighlightAtPlayhead() }
    @objc func studioHighlightIn(_ sender: Any?) { viewModel.setHighlightInAtPlayhead() }
    @objc func studioHighlightOut(_ sender: Any?) { viewModel.setHighlightOutAtPlayhead() }
    @objc func studioLoopHighlight(_ sender: Any?) { viewModel.toggleHighlightLoop() }
    @objc func studioRemoveHighlight(_ sender: Any?) {
        if let item = viewModel.selectedHighlight { viewModel.removeHighlight(item) }
    }
    @objc func studioAnnotateFrame(_ sender: Any?) { viewModel.annotateFrame() }
    @objc func studioCopyFrame(_ sender: Any?) { viewModel.copyFrame() }
    @objc func studioSaveFrame(_ sender: Any?) { viewModel.saveFrame() }
    @objc func studioUndo(_ sender: Any?) { viewModel.undo() }
    @objc func studioRedo(_ sender: Any?) { viewModel.redo() }
    @objc func studioAddVideo(_ sender: Any?) { viewModel.addClip(.file, at: nil) }
    @objc func studioSplitClip(_ sender: Any?) { viewModel.splitTimelineClip() }
    @objc func studioTogglePlan(_ sender: Any?) { viewModel.togglePlanSidebar() }
    @objc func studioToggleInspector(_ sender: Any?) { viewModel.toggleInspector() }
    @objc func studioToggleTimeline(_ sender: Any?) { viewModel.toggleTimeline() }
    @objc func studioCreatePlan(_ sender: Any?) { viewModel.createPlanFromTimeline() }
    @objc func studioAddSegment(_ sender: Any?) { viewModel.addSegment() }
    @objc func studioRecordSegment(_ sender: Any?) {
        if let segmentID = recordableSegmentID { viewModel.recordSegment(segmentID) }
    }
    @objc func studioNextSegment(_ sender: Any?) { viewModel.focusNextOpenSegment() }
    @objc func studioMoveSegmentUp(_ sender: Any?) { moveSelectedSegment(by: -1) }
    @objc func studioMoveSegmentDown(_ sender: Any?) { moveSelectedSegment(by: 1) }
    @objc func studioTogglePlayback(_ sender: Any?) { viewModel.togglePlayback() }
    @objc func studioPreviousFrame(_ sender: Any?) { viewModel.stepFrame(by: -1) }
    @objc func studioNextFrame(_ sender: Any?) { viewModel.stepFrame(by: 1) }
    @objc func studioBackOneSecond(_ sender: Any?) { viewModel.stepSeconds(by: -1) }
    @objc func studioForwardOneSecond(_ sender: Any?) { viewModel.stepSeconds(by: 1) }
    @objc func studioGoToStart(_ sender: Any?) { viewModel.goToTrimStart() }
    @objc func studioGoToEnd(_ sender: Any?) { viewModel.goToTrimEnd() }
    @objc func studioMarkIn(_ sender: Any?) { viewModel.setTrimStartAtPlayhead() }
    @objc func studioMarkOut(_ sender: Any?) { viewModel.setTrimEndAtPlayhead() }
    @objc func studioAddZoom(_ sender: Any?) { viewModel.addZoomAtPlayhead() }
    @objc func studioDeleteZoom(_ sender: Any?) { viewModel.removeSelectedZoom() }
    @objc func studioPreviousZoom(_ sender: Any?) { viewModel.showPreviousZoom() }
    @objc func studioNextZoom(_ sender: Any?) { viewModel.showNextZoom() }
    @objc func studioSuggestZooms(_ sender: Any?) { viewModel.suggestZooms() }
    @objc func studioSplitScene(_ sender: Any?) { viewModel.splitSceneAtPlayhead() }
    @objc func studioDeleteScene(_ sender: Any?) { viewModel.removeCurrentScene() }
    @objc func studioPreviousScene(_ sender: Any?) { viewModel.stepToPreviousScene() }
    @objc func studioNextScene(_ sender: Any?) { viewModel.stepToNextScene() }
    @objc func studioAddCut(_ sender: Any?) { viewModel.addCutAtPlayhead() }
    @objc func studioDeleteCut(_ sender: Any?) { viewModel.removeSelectedCut() }
    @objc func studioPreviousCut(_ sender: Any?) { viewModel.showPreviousCut() }
    @objc func studioNextCut(_ sender: Any?) { viewModel.showNextCut() }
    @objc func studioAddSpeed(_ sender: Any?) { viewModel.addSpeedAtPlayhead() }
    @objc func studioDeleteSpeed(_ sender: Any?) { viewModel.removeSelectedSpeed() }
    @objc func studioPreviousSpeed(_ sender: Any?) { viewModel.showPreviousSpeed() }
    @objc func studioNextSpeed(_ sender: Any?) { viewModel.showNextSpeed() }
    @objc func studioAddArrow(_ sender: Any?) { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.arrow) }
    @objc func studioAddCallout(_ sender: Any?) { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.callout) }
    @objc func studioAddText(_ sender: Any?) { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.text) }
    @objc func studioAddRectangle(_ sender: Any?) { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.rectangle) }
    @objc func studioAddEllipse(_ sender: Any?) { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.ellipse) }
    @objc func studioAddRedaction(_ sender: Any?) { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.redact) }
    @objc func studioAddEmoji(_ sender: Any?) { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.emoji) }
    @objc func studioAddMagnify(_ sender: Any?) { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.magnify) }
    @objc func studioAddSpotlight(_ sender: Any?) { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.spotlight) }
    @objc func studioDuplicateAnnotation(_ sender: Any?) { viewModel.duplicateSelectedAnnotation() }
    @objc func studioCopyAnnotation(_ sender: Any?) { viewModel.copySelectedAnnotation() }
    @objc func studioPasteAnnotation(_ sender: Any?) { viewModel.pasteAnnotation() }
    @objc func copy(_ sender: Any?) { viewModel.copySelectedAnnotation() }
    @objc func paste(_ sender: Any?) { viewModel.pasteAnnotation() }
    @objc func studioDeleteAnnotation(_ sender: Any?) { viewModel.removeSelectedAnnotation() }
    @objc func studioPreviousAnnotation(_ sender: Any?) { viewModel.showPreviousAnnotation() }
    @objc func studioNextAnnotation(_ sender: Any?) { viewModel.showNextAnnotation() }
    @objc func studioBringAnnotationForward(_ sender: Any?) { viewModel.bringSelectedAnnotationForward() }
    @objc func studioSendAnnotationBack(_ sender: Any?) { viewModel.sendSelectedAnnotationBack() }
    @objc func studioLayoutScreen(_ sender: Any?) { viewModel.setLayout(.screen) }
    @objc func studioLayoutBubble(_ sender: Any?) { viewModel.setLayout(.bubble) }
    @objc func studioLayoutSideBySide(_ sender: Any?) { viewModel.setLayout(.sideBySide) }
    @objc func studioLayoutCamera(_ sender: Any?) { viewModel.setLayout(.camera) }

    override func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
        guard let action = menuItem.action else {
            return super.validateMenuItem(menuItem)
        }

        if let layout = layout(forMenuAction: action) {
            menuItem.state = viewModel.isReady && viewModel.editor?.effectiveLayout == layout ? .on : .off
            return viewModel.isEditable && (layout == .screen || viewModel.hasCamera)
        }

        switch action {
        case #selector(studioCopyAnnotation(_:)), #selector(copy(_:)):
            return viewModel.canCopySelectedAnnotation && attachedSheet == nil
        case #selector(studioPasteAnnotation(_:)), #selector(paste(_:)):
            return viewModel.canPasteAnnotation && attachedSheet == nil
        case #selector(studioOpenProject(_:)),
            #selector(studioOpenRecent(_:)):
            return !viewModel.isBusy
        case #selector(studioSaveProject(_:)), #selector(studioSaveProjectAs(_:)):
            return viewModel.canSaveProjectFolder
        case #selector(studioDeleteProject(_:)):
            return viewModel.canDeleteProject
        case #selector(studioExport(_:)):
            return viewModel.canExport
        case #selector(studioExportHighlightVideo(_:)):
            return viewModel.canExportHighlightVideo && attachedSheet == nil
        case #selector(studioAddHighlight(_:)), #selector(studioHighlightIn(_:)), #selector(studioHighlightOut(_:)):
            if let item = viewModel.selectedHighlight, menuItem.action != #selector(studioAddHighlight(_:)) {
                return viewModel.canEdit(item)
            }
            return viewModel.canEditHighlights
        case #selector(studioRemoveHighlight(_:)):
            return viewModel.selectedHighlight.map { viewModel.canEdit($0) } ?? false
        case #selector(studioLoopHighlight(_:)):
            menuItem.title = viewModel.isLoopingHighlight ? L10n.text("ProjectUIStopLoop") : L10n.text("ProjectUILoopHighlight")
            return viewModel.isLoopingHighlight || viewModel.selectedHighlight?.needsReview == false
        case #selector(studioMakeGif(_:)),
            #selector(studioAnnotateFrame(_:)),
            #selector(studioCopyFrame(_:)),
            #selector(studioSaveFrame(_:)):
            return viewModel.canUseFrame && attachedSheet == nil
        case #selector(studioUndo(_:)):
            return viewModel.canUndo
        case #selector(studioRedo(_:)):
            return viewModel.canRedo
        case #selector(studioAddVideo(_:)):
            return viewModel.canAssemble
        case #selector(studioSplitClip(_:)):
            return viewModel.canSplitTimelineClip
        case #selector(studioTogglePlan(_:)):
            menuItem.title = viewModel.isPlanned && viewModel.isPlanSidebarVisible ? L10n.text("StudioHidePlan") : L10n.text("StudioShowPlan")
            return viewModel.isPlanned
        case #selector(studioToggleInspector(_:)):
            menuItem.title = viewModel.inspectorToggleLabel
            return viewModel.isReady && !viewModel.isPlanOnly
        case #selector(studioToggleTimeline(_:)):
            menuItem.title = viewModel.timelineMenuTitle
            return viewModel.isReady && !viewModel.isPlanOnly
        case #selector(studioCreatePlan(_:)):
            return viewModel.canCreatePlan
        case #selector(studioAddSegment(_:)):
            return viewModel.canEditPlan && viewModel.planSegments.count < StudioPlanTemplate.maxSegments
        case #selector(studioRecordSegment(_:)):
            return viewModel.isPlanned && viewModel.canAssemble && recordableSegmentID != nil
        case #selector(studioNextSegment(_:)):
            return viewModel.isPlanned && viewModel.isReady && viewModel.hasOpenSegment
        case #selector(studioMoveSegmentUp(_:)):
            return canMoveSelectedSegment(by: -1)
        case #selector(studioMoveSegmentDown(_:)):
            return canMoveSelectedSegment(by: 1)
        case #selector(studioTogglePlayback(_:)),
            #selector(studioPreviousFrame(_:)),
            #selector(studioNextFrame(_:)),
            #selector(studioBackOneSecond(_:)),
            #selector(studioForwardOneSecond(_:)),
            #selector(studioGoToStart(_:)),
            #selector(studioGoToEnd(_:)),
            #selector(studioMarkIn(_:)),
            #selector(studioMarkOut(_:)):
            return viewModel.isEditable
        case #selector(studioAddZoom(_:)):
            return viewModel.canAddZoomAtPlayhead
        case #selector(studioDeleteZoom(_:)):
            return viewModel.isEditable && viewModel.selectedZoomIndex != nil
        case #selector(studioPreviousZoom(_:)),
            #selector(studioNextZoom(_:)):
            return viewModel.isEditable && !viewModel.zooms.isEmpty
        case #selector(studioSuggestZooms(_:)):
            return viewModel.canSuggestZooms
        case #selector(studioSplitScene(_:)):
            return viewModel.canSplitSceneAtPlayhead
        case #selector(studioDeleteScene(_:)):
            return viewModel.canRemoveCurrentScene
        case #selector(studioPreviousScene(_:)):
            return viewModel.isEditable && viewModel.currentSceneIndex > 0
        case #selector(studioNextScene(_:)):
            return viewModel.isEditable && viewModel.currentSceneIndex + 1 < viewModel.scenes.count
        case #selector(studioAddCut(_:)):
            return viewModel.canAddCutAtPlayhead
        case #selector(studioDeleteCut(_:)):
            return viewModel.isEditable && viewModel.selectedCutIndex != nil
        case #selector(studioPreviousCut(_:)),
            #selector(studioNextCut(_:)):
            return viewModel.isEditable && !viewModel.cuts.isEmpty
        case #selector(studioAddSpeed(_:)):
            return viewModel.canAddSpeedAtPlayhead
        case #selector(studioDeleteSpeed(_:)):
            return viewModel.isEditable && viewModel.selectedSpeedIndex != nil
        case #selector(studioPreviousSpeed(_:)),
            #selector(studioNextSpeed(_:)):
            return viewModel.isEditable && !viewModel.speedChanges.isEmpty
        case #selector(studioAddArrow(_:)),
            #selector(studioAddCallout(_:)),
            #selector(studioAddText(_:)),
            #selector(studioAddRectangle(_:)),
            #selector(studioAddEllipse(_:)),
            #selector(studioAddRedaction(_:)),
            #selector(studioAddEmoji(_:)),
            #selector(studioAddMagnify(_:)),
            #selector(studioAddSpotlight(_:)):
            return viewModel.canAddAnnotation
        case #selector(studioDuplicateAnnotation(_:)):
            // Not while text is being typed, which Command-D would otherwise leave for a copy.
            return viewModel.canDuplicateSelectedAnnotation && !(firstResponder is NSText)
        case #selector(studioDeleteAnnotation(_:)):
            return viewModel.isEditable && viewModel.selectedAnnotationIndex != nil
        case #selector(studioPreviousAnnotation(_:)):
            return viewModel.canSelectPreviousAnnotation
        case #selector(studioNextAnnotation(_:)):
            return viewModel.canSelectNextAnnotation
        case #selector(studioBringAnnotationForward(_:)):
            return viewModel.isEditable && viewModel.selectedAnnotationIndex.map { $0 + 1 < viewModel.annotations.count } == true
        case #selector(studioSendAnnotationBack(_:)):
            return viewModel.isEditable && (viewModel.selectedAnnotationIndex ?? 0) > 0
        default:
            return super.validateMenuItem(menuItem)
        }
    }

    private func layout(forMenuAction action: Selector) -> StudioLayout? {
        switch action {
        case #selector(studioLayoutScreen(_:)):
            return .screen
        case #selector(studioLayoutBubble(_:)):
            return .bubble
        case #selector(studioLayoutSideBySide(_:)):
            return .sideBySide
        case #selector(studioLayoutCamera(_:)):
            return .camera
        default:
            return nil
        }
    }

    /// The segment Record Segment is for: the chosen one, or else the next one to record.
    private var recordableSegmentID: String? {
        viewModel.selectedSegmentID ?? viewModel.planTargetSegment?.id
    }

    /// Not while text is being typed, where the arrows move the insertion point.
    private func canMoveSelectedSegment(by offset: Int) -> Bool {
        guard let segmentID = viewModel.selectedSegmentID, !(firstResponder is NSText) else { return false }
        return viewModel.canMoveSegment(segmentID, by: offset)
    }

    private func moveSelectedSegment(by offset: Int) {
        guard canMoveSelectedSegment(by: offset), let segmentID = viewModel.selectedSegmentID else { return }
        viewModel.moveSegment(segmentID, by: offset)
    }

    // MARK: Keys

    /// Key presses arrive here only after the focused control or text field has passed on them, so
    /// a focused slider keeps its arrow keys and a focused button keeps Space.
    override func keyDown(with event: NSEvent) {
        if handleKey(event) {
            return
        }
        super.keyDown(with: event)
    }

    /// Esc, or Command-Period. It reaches the window because no control in Studio uses it as a key
    /// equivalent. It stops a running export; with an annotation selected it lets go of the
    /// annotation, as clicking the picture away from it does; otherwise it closes the editor like
    /// the other Tiny Clips editors, asking first when that setting is on. A key that is being held
    /// does nothing: the press it belongs to has done what there was to do, perhaps in another
    /// window. Held a little too long, the Esc that closed a window in front would otherwise stop
    /// an export here, and the Esc that answered "Close Studio?" with Cancel would ask it again.
    override func cancelOperation(_ sender: Any?) {
        guard attachedSheet == nil else { return }
        if viewModel.isChoosingExportOptions {
            viewModel.cancelExportOptions()
            return
        }
        if viewModel.isChoosingAudioExportOptions {
            viewModel.cancelAudioExportOptions()
            return
        }
        if let event = NSApp.currentEvent, event.type == .keyDown, event.isARepeat {
            return
        }
        if viewModel.isPreparingGif {
            viewModel.cancelGifPreparation()
            return
        }
        if viewModel.isExporting {
            viewModel.cancelExport()
            return
        }
        if viewModel.selectedAnnotationIndex != nil {
            // Not in the middle of a drag of it, or while its text is being typed.
            if !isMouseButtonHeld, !(firstResponder is NSText) {
                viewModel.deselectAnnotation()
            }
            return
        }
        guard viewModel.confirmEscapeClose() else { return }
        performClose(nil)
    }

    /// The key window is asked before the menu bar, so these work even when the menu is not shown.
    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        let modifiers = event.modifierFlags.intersection([.command, .option, .control, .shift])
        if attachedSheet == nil, !(firstResponder is NSText), modifiers.isEmpty,
           Int(event.keyCode) == kVK_Delete || Int(event.keyCode) == kVK_ForwardDelete,
           viewModel.deleteSelectedElement(perform: !event.isARepeat && !isMouseButtonHeld) {
            return true
        }
        if handleCommandKey(event) {
            return true
        }
        return super.performKeyEquivalent(with: event)
    }

    /// True while a mouse button is held down, which is how every drag in the editor is made. A
    /// key that changes the project waits until it is let go: a layout key in the middle of a drag
    /// of the camera would take the handle away from under the pointer, and Delete would take
    /// away the zoom, cut, or speed change the pointer is holding.
    private var isMouseButtonHeld: Bool { NSEvent.pressedMouseButtons != 0 }

    private func handleCommandKey(_ event: NSEvent) -> Bool {
        // Text being edited keeps its own Undo and Redo.
        guard event.type == .keyDown, attachedSheet == nil, !(firstResponder is NSText) else {
            return false
        }
        let modifiers = event.modifierFlags.intersection([.command, .option, .control, .shift])
        let key = event.charactersIgnoringModifiers?.lowercased()

        if viewModel.canNavigateTimeline, !isMouseButtonHeld,
           modifiers == [.command] || (modifiers == [.command, .shift] && (key == "+" || key == "=")) {
            switch key {
            case "+", "=": viewModel.timelineZoomRequests.send(1); return true
            case "-": viewModel.timelineZoomRequests.send(-1); return true
            case "0": viewModel.timelineZoomRequests.send(0); return true
            default: break
            }
        }
        if (key == "c" || key == "v"), modifiers == [.command] {
            if !isMouseButtonHeld && !event.isARepeat {
                if key == "c" { viewModel.copySelectedAnnotation() }
                else if viewModel.canPasteAnnotation { viewModel.pasteAnnotation() }
            }
            return true
        }
        if key == "s", modifiers == [.command] || modifiers == [.command, .shift] {
            if !isMouseButtonHeld && !event.isARepeat {
                viewModel.saveProjectFolder(saveAs: modifiers.contains(.shift))
            }
            return true
        }

        // During a drag these keys are taken and do nothing, so that the menu does not act on
        // them either.
        if key == "z", modifiers == [.command] {
            if !isMouseButtonHeld { viewModel.undo() }
            return true
        }
        if key == "z", modifiers == [.command, .shift] {
            if !isMouseButtonHeld { viewModel.redo() }
            return true
        }
        if key == "e", modifiers == [.command] {
            if !isMouseButtonHeld { viewModel.export() }
            return true
        }
        if key == "d", modifiers == [.command], viewModel.canDuplicateSelectedAnnotation {
            if !isMouseButtonHeld && !event.isARepeat { viewModel.duplicateSelectedAnnotation() }
            return true
        }
        let keyCode = Int(event.keyCode)
        if modifiers == [.command, .option], keyCode == kVK_UpArrow || keyCode == kVK_DownArrow,
           viewModel.isPlanned, viewModel.selectedSegmentID != nil {
            if !isMouseButtonHeld && !event.isARepeat { moveSelectedSegment(by: keyCode == kVK_UpArrow ? -1 : 1) }
            return true
        }
        return false
    }

    private func handleKey(_ event: NSEvent) -> Bool {
        let modifiers = event.modifierFlags.intersection([.command, .option, .control, .shift])
        guard attachedSheet == nil else { return false }
        guard viewModel.isReady, !viewModel.isExporting, !viewModel.isChoosingExportOptions,
              !viewModel.isChoosingAudioExportOptions,
              !viewModel.isPreparingGif else { return false }
        let keyCode = Int(event.keyCode)

        if viewModel.isBusy {
            if viewModel.narrationPlayer != nil, modifiers.isEmpty {
                if keyCode == kVK_Escape { viewModel.cancelAssembly(); return true }
                if keyCode == kVK_Space { viewModel.stopNarration(); return true }
            }
            return false
        }

        // Shift and an arrow steps a whole second, and holding it keeps stepping.
        if modifiers == [.shift] {
            switch keyCode {
            case kVK_LeftArrow:
                viewModel.stepSeconds(by: -1)
                return true
            case kVK_RightArrow:
                viewModel.stepSeconds(by: 1)
                return true
            default:
                break
            }
            // Shift-I and Shift-O set the selected highlight's In and Out; I and O stay the trim.
            switch event.charactersIgnoringModifiers?.lowercased() {
            case "i":
                if !event.isARepeat, !isMouseButtonHeld { viewModel.setHighlightInAtPlayhead() }
                return true
            case "o":
                if !event.isARepeat, !isMouseButtonHeld { viewModel.setHighlightOutAtPlayhead() }
                return true
            default:
                return false
            }
        }
        guard modifiers.isEmpty else { return false }

        // Holding an arrow key keeps stepping through frames. The other keys act once per press.
        // Those that change the project are taken and do nothing while a drag is being made;
        // Space, the arrows, Home, and End only move the playhead, and still do.
        let isFirstPress = !event.isARepeat
        let changesProject = isFirstPress && !isMouseButtonHeld
        if keyCode == kVK_Delete || keyCode == kVK_ForwardDelete {
            return viewModel.deleteSelectedElement(perform: changesProject)
        }

        switch keyCode {
        case kVK_LeftArrow:
            viewModel.stepFrame(by: -1)
            return true
        case kVK_RightArrow:
            viewModel.stepFrame(by: 1)
            return true
        // Fn with Left and Right arrives as Home and End.
        case kVK_Home:
            if isFirstPress { viewModel.goToTrimStart() }
            return true
        case kVK_End:
            if isFirstPress { viewModel.goToTrimEnd() }
            return true
        case kVK_Space:
            if isFirstPress { viewModel.togglePlayback() }
            return true
        // The number row is matched by position, because some layouts need Shift to type a digit.
        case kVK_ANSI_1:
            if changesProject { viewModel.setLayout(.screen) }
            return true
        case kVK_ANSI_2:
            if changesProject { viewModel.setLayout(.bubble) }
            return true
        case kVK_ANSI_3:
            if changesProject { viewModel.setLayout(.sideBySide) }
            return true
        case kVK_ANSI_4:
            if changesProject { viewModel.setLayout(.camera) }
            return true
        default:
            break
        }

        // Letters are matched by what they type, so they follow the keyboard layout.
        switch event.charactersIgnoringModifiers?.lowercased() {
        case "a":
            if changesProject { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.arrow) }
            return true
        case "c":
            if changesProject { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.callout) }
            return true
        case "t":
            if changesProject { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.text) }
            return true
        case "h":
            if changesProject { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.rectangle) }
            return true
        case "e":
            if changesProject { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.ellipse) }
            return true
        case "b":
            if changesProject { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.redact) }
            return true
        case "m":
            if changesProject { viewModel.addAnnotationAtPlayhead(kind: StudioAnnotationKind.emoji) }
            return true
        case "i":
            if changesProject { viewModel.setTrimStartAtPlayhead() }
            return true
        case "o":
            if changesProject { viewModel.setTrimEndAtPlayhead() }
            return true
        case "l":
            if isFirstPress, viewModel.selectedHighlight != nil || viewModel.isLoopingHighlight {
                viewModel.toggleHighlightLoop()
                return true
            }
            return false
        case "s":
            if changesProject { viewModel.splitSceneAtPlayhead() }
            return true
        case "r":
            if changesProject { viewModel.addSpeedAtPlayhead() }
            return true
        case "x":
            if changesProject { viewModel.addCutAtPlayhead() }
            return true
        case "z":
            if changesProject { viewModel.addZoomAtPlayhead() }
            return true
        default:
            return false
        }
    }
}