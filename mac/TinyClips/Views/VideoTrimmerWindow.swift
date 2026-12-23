import AppKit
import SwiftUI
import AVFoundation
import AVKit
import ImageIO
import Carbon.HIToolbox

final class TrimmerMenuActions {
    var saveFrame: (() -> Void)?
    var copyFrame: (() -> Void)?
    var annotateFrame: (() -> Void)?
    var makeGif: (() -> Void)?
    var canUseVideoCommand: ((Selector?) -> Bool)?
    var saveTrimmed: (() -> Void)?
    var saveAllFrames: (() -> Void)?
    /// The video trimmer's one primary save action.
    var saveVideo: (() -> Void)?
    /// The current title of the video trimmer's primary action, for the Trim menu.
    var saveVideoTitle: (() -> String)?
    var togglePlayback: (() -> Void)?
    var previousFrame: (() -> Void)?
    var nextFrame: (() -> Void)?
    var previousMoment: (() -> Void)?
    var nextMoment: (() -> Void)?
    var stopPlayback: (() -> Void)?
    /// Esc, or Command-Period, was pressed in the trimmer window.
    var closeWithEscape: (() -> Void)?

    func handles(_ action: Selector?) -> Bool {
        switch action {
        case NSSelectorFromString("trimmerSaveFrame:"),
            NSSelectorFromString("trimmerCopyFrame:"),
            NSSelectorFromString("trimmerAnnotateFrame:"),
            NSSelectorFromString("trimmerMakeGif:"),
            NSSelectorFromString("trimmerSaveTrimmed:"),
            NSSelectorFromString("trimmerSaveAllFrames:"),
            NSSelectorFromString("trimmerSaveVideo:"),
            NSSelectorFromString("trimmerTogglePlayback:"),
            NSSelectorFromString("trimmerPreviousFrame:"),
            NSSelectorFromString("trimmerNextFrame:"),
            NSSelectorFromString("trimmerPreviousMoment:"),
            NSSelectorFromString("trimmerNextMoment:"):
            return true
        default:
            return false
        }
    }

    func canPerform(_ action: Selector?) -> Bool {
        guard canUseVideoCommand?(action) != false else { return false }
        switch action {
        case NSSelectorFromString("trimmerSaveFrame:"):
            return saveFrame != nil
        case NSSelectorFromString("trimmerCopyFrame:"):
            return copyFrame != nil
        case NSSelectorFromString("trimmerAnnotateFrame:"):
            return annotateFrame != nil
        case NSSelectorFromString("trimmerMakeGif:"):
            return makeGif != nil
        case NSSelectorFromString("trimmerSaveTrimmed:"):
            return saveTrimmed != nil
        case NSSelectorFromString("trimmerSaveAllFrames:"):
            return saveAllFrames != nil
        case NSSelectorFromString("trimmerSaveVideo:"):
            return saveVideo != nil
        case NSSelectorFromString("trimmerTogglePlayback:"):
            return togglePlayback != nil
        case NSSelectorFromString("trimmerPreviousFrame:"):
            return previousFrame != nil
        case NSSelectorFromString("trimmerNextFrame:"):
            return nextFrame != nil
        case NSSelectorFromString("trimmerPreviousMoment:"):
            return previousMoment != nil
        case NSSelectorFromString("trimmerNextMoment:"):
            return nextMoment != nil
        default:
            return false
        }
    }

    func clear() {
        saveFrame = nil
        copyFrame = nil
        annotateFrame = nil
        makeGif = nil
        canUseVideoCommand = nil
        saveTrimmed = nil
        saveAllFrames = nil
        saveVideo = nil
        saveVideoTitle = nil
        togglePlayback = nil
        previousFrame = nil
        nextFrame = nil
        previousMoment = nil
        nextMoment = nil
        stopPlayback = nil
        closeWithEscape = nil
    }
}

/// What a trimmer has to confirm before Esc closes it.
enum TrimmerEscapePrompt: Equatable {
    /// The recording has not been written to its final location, so closing throws it away.
    case discardUnsavedCapture
    case discardChanges
    case closeTrimmer

    enum Media {
        case video
        case gif

        fileprivate var name: String {
            switch self {
            case .video: "recording"
            case .gif: "GIF"
            }
        }
    }

    static func resolve(
        confirmOnEscape: Bool,
        hasUnsavedChanges: Bool,
        discardsUnsavedCapture: Bool
    ) -> TrimmerEscapePrompt? {
        guard confirmOnEscape else { return nil }
        if discardsUnsavedCapture { return .discardUnsavedCapture }
        return hasUnsavedChanges ? .discardChanges : .closeTrimmer
    }

    func title(for media: Media) -> String {
        switch self {
        case .discardUnsavedCapture: "Discard \(media.name)?"
        case .discardChanges: "Discard changes?"
        case .closeTrimmer: "Close the trimmer?"
        }
    }

    func message(for media: Media) -> String {
        switch self {
        case .discardUnsavedCapture:
            "This \(media.name) has not been saved. Closing the trimmer discards it."
        case .discardChanges:
            "Your changes in the trimmer have not been saved. Closing discards them and keeps the original \(media.name)."
        case .closeTrimmer:
            "This \(media.name) is saved and has no unsaved changes. You can turn off this confirmation in General settings."
        }
    }

    func confirmTitle(for media: Media) -> String {
        switch self {
        case .discardUnsavedCapture:
            switch media {
            case .video: "Discard Recording"
            case .gif: "Discard GIF"
            }
        case .discardChanges: "Discard Changes"
        case .closeTrimmer: "Close Trimmer"
        }
    }

    var isDestructive: Bool {
        self != .closeTrimmer
    }
}

extension View {
    func trimmerEscapeConfirmation(
        _ prompt: TrimmerEscapePrompt,
        media: TrimmerEscapePrompt.Media,
        isPresented: Binding<Bool>,
        onConfirm: @escaping () -> Void
    ) -> some View {
        confirmationDialog(prompt.title(for: media), isPresented: isPresented, titleVisibility: .visible) {
            if prompt.isDestructive {
                Button(prompt.confirmTitle(for: media), action: onConfirm)
            } else {
                Button(prompt.confirmTitle(for: media), action: onConfirm)
                    .keyboardShortcut(.defaultAction)
            }
            Button("Cancel", role: .cancel) {}
                .keyboardShortcut(prompt.isDestructive ? .defaultAction : .cancelAction)
        } message: {
            Text(prompt.message(for: media))
        }
    }
}

enum TrimmerMenuCommands {
    private static var isInstalled = false
    private static let videoOnlyTag = 1
    private static let gifOnlyTag = 2

    /// Shows each trimmer only the commands it has, so neither window lists the other's saves.
    private final class Visibility: NSObject, NSMenuDelegate {
        func menuNeedsUpdate(_ menu: NSMenu) {
            let isVideo = NSApp.keyWindow is VideoTrimmerWindow
            for item in menu.items {
                switch item.tag {
                case TrimmerMenuCommands.videoOnlyTag: item.isHidden = !isVideo
                case TrimmerMenuCommands.gifOnlyTag: item.isHidden = isVideo
                default: break
                }
            }
        }
    }

    private static let visibility = Visibility()

    static func installIfNeeded() {
        guard !isInstalled,
              let mainMenu = NSApp.mainMenu else {
            return
        }

        let trimMenu = NSMenu(title: "Trim")
        trimMenu.delegate = visibility
        trimMenu.addItem(menuItem("Annotate This Frame", action: "trimmerAnnotateFrame:", tag: videoOnlyTag))
        trimMenu.addItem(menuItem("Save Frame", action: "trimmerSaveFrame:"))
        trimMenu.addItem(menuItem("Copy Frame", action: "trimmerCopyFrame:"))
        trimMenu.addItem(.separator())
        trimMenu.addItem(menuItem("Make GIF from Selection", action: "trimmerMakeGif:", tag: videoOnlyTag))
        trimMenu.addItem(menuItem("Save Video", action: "trimmerSaveVideo:", tag: videoOnlyTag))
        trimMenu.addItem(menuItem("Save GIF", action: "trimmerSaveTrimmed:", tag: gifOnlyTag))
        trimMenu.addItem(menuItem("Save All Source Frames", action: "trimmerSaveAllFrames:", tag: gifOnlyTag))

        let playbackMenu = NSMenu(title: "Playback")
        playbackMenu.delegate = visibility
        playbackMenu.addItem(menuItem("Play/Pause Preview", action: "trimmerTogglePlayback:"))
        playbackMenu.addItem(menuItem("Previous Frame", action: "trimmerPreviousFrame:"))
        playbackMenu.addItem(menuItem("Next Frame", action: "trimmerNextFrame:"))
        playbackMenu.addItem(menuItem("Previous Marked Moment", action: "trimmerPreviousMoment:", tag: videoOnlyTag))
        playbackMenu.addItem(menuItem("Next Marked Moment", action: "trimmerNextMoment:", tag: videoOnlyTag))

        let playbackItem = NSMenuItem(title: "Playback", action: nil, keyEquivalent: "")
        playbackItem.submenu = playbackMenu
        trimMenu.addItem(.separator())
        trimMenu.addItem(playbackItem)

        let trimItem = NSMenuItem(title: "Trim", action: nil, keyEquivalent: "")
        trimItem.submenu = trimMenu
        mainMenu.addItem(trimItem)
        isInstalled = true
    }

    private static func menuItem(_ title: String, action: String, tag: Int = 0) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: NSSelectorFromString(action), keyEquivalent: "")
        item.tag = tag
        return item
    }
}

final class VideoTrimmerWindow: NSWindow, NSWindowDelegate {
    private var onComplete: ((VideoTrimmerResult) -> Void)?
    private var didComplete = false
    private let menuActions = TrimmerMenuActions()
    fileprivate let handoff = VideoEditorHandoff(registry: .shared)
    fileprivate var isOpeningStudio = false
    var isContinuing: Bool { isOpeningStudio && !didComplete }
    var committedDraft: StudioTrimmerDraft?
    /// Asked before the window closes. Returns false when the trimmer is saving or must confirm first.
    fileprivate var shouldClose: (() -> Bool)?

    /// - Parameter isUnsavedTake: The recording is still a temporary file. It is lost unless the
    ///   trimmer saves it, so every way of closing confirms first.
    /// - Parameter recordingMoments: Moments marked while recording, for jumping the playhead and
    ///   for Continue in Studio's draft.
    convenience init(
        videoURL: URL,
        isUnsavedTake: Bool = false,
        recordingMoments: [Double] = [],
        onComplete: @escaping (VideoTrimmerResult) -> Void
    ) {
        self.init(
            contentRect: NSRect(x: 0, y: 0, width: 780, height: 660),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        self.onComplete = onComplete
        self.title = "Trim Video"
        self.isReleasedWhenClosed = false
        self.delegate = self
        self.minSize = NSSize(width: 720, height: 620)
        self.center()
        TrimmerMenuCommands.installIfNeeded()

        let trimmerView = VideoTrimmerView(
            videoURL: videoURL,
            isUnsavedTake: isUnsavedTake,
            recordingMoments: recordingMoments,
            menuActions: menuActions,
            window: self,
            onDone: { [weak self] result in
                self?.completeWith(result)
            }
        )
        self.contentView = NSHostingView(rootView: trimmerView)
    }

    private func completeWith(_ result: VideoTrimmerResult) {
        guard !didComplete, !handoff.isBusy, let callback = onComplete else { return }
        didComplete = true
        onComplete = nil
        shouldClose = nil
        menuActions.stopPlayback?()
        TinyClipsActivationPolicy.endPresentation(of: self)
        callback(result)
        orderOut(nil)
#if APPSTORE
        if result.studioProjectID == nil {
            DispatchQueue.main.async {
                StoreReviewPromptCoordinator.shared.editorWindowClosed()
            }
        }
#endif
    }

    func chooseStudioDraft(for handoff: StudioTrimmerHandoff, match: StudioProject?) async -> StudioTrimmerChoice {
        let unsaved = !handoff.plan.sourceIsSaved
        guard unsaved || match != nil || handoff.needsSoundChoice || !handoff.canKeepSpeed else {
            return .newDraft(useSelectedSpeed: true)
        }

        let alert = NSAlert()
        alert.messageText = unsaved ? "Keep take in Studio?" : "Continue in Studio?"
        var details: [String] = []
        if let match {
            details.append("Open “\(match.name)” with its own edits and layers, leaving this trimmer open, or create a new draft from this video.")
        }
        if unsaved || match != nil {
            details.append("A new draft keeps the full original, including trimmed-out footage and any recorded audio, inside Studio. No separate movie is saved.")
        }
        var choices: [StudioTrimmerChoice] = []
        func add(_ title: String, _ choice: StudioTrimmerChoice) {
            alert.addButton(withTitle: title)
            choices.append(choice)
        }
        let speed = VideoTrimPlan.speedLabel(handoff.plan.speed)
        if !handoff.canKeepSpeed {
            details.append("At \(speed) the selection is too short for Studio. Continue at 1x or go back to adjust it.")
            add("New draft at 1x", .newDraft(useSelectedSpeed: false))
        } else if handoff.needsSoundChoice {
            details.append("Studio silences original audio at \(speed). Choose how to start the new draft, or save from the trimmer for retimed sound.")
            add("Keep sound at 1x", .newDraft(useSelectedSpeed: false))
            add("Use \(speed) without sound", .newDraft(useSelectedSpeed: true))
        } else {
            add(unsaved ? "Keep take in Studio" : "New draft from this video", .newDraft(useSelectedSpeed: true))
        }
        if match != nil { add("Open existing project unchanged", .openExisting) }
        add(unsaved || handoff.needsSoundChoice || !handoff.canKeepSpeed ? "Back to trimmer" : "Cancel", .back)
        alert.buttons.last?.keyEquivalent = "\u{1b}"
        alert.informativeText = details.joined(separator: "\n\n")
        let response = await alert.beginSheetModal(for: self)
        let index = response.rawValue - NSApplication.ModalResponse.alertFirstButtonReturn.rawValue
        return choices.indices.contains(index) ? choices[index] : .back
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        guard !isOpeningStudio else { return false }
        if handoff.isBusy {
            handoff.cancelOrFocus()
            return false
        }
        if didComplete { return true }
        return shouldClose?() ?? true
    }

    func windowDidBecomeKey(_ notification: Notification) {
        if handoff.phase == .presented { handoff.cancelOrFocus() }
    }

    func windowWillClose(_ notification: Notification) {
        _ = handoff.shutdown()
    }

    func drainEditorForQuit() -> Task<Void, Never>? {
        handoff.shutdown()
    }

    static func focusReturningEditor(for url: URL) -> Bool {
        guard let owner = NSApp.windows.compactMap({ $0 as? VideoTrimmerWindow }).first(where: {
            $0.handoff.sourceURL == url.standardizedFileURL
        }) else { return false }
        if owner.handoff.phase == .presented { owner.handoff.cancelOrFocus() }
        else { WindowPresenter.shared.present(owner) }
        return true
    }

    /// Esc reaches the window because no control in the trimmer uses it as a key equivalent.
    override func cancelOperation(_ sender: Any?) {
        guard attachedSheet == nil else { return }
        menuActions.closeWithEscape?()
    }

    @objc func trimmerSaveFrame(_ sender: Any?) { menuActions.saveFrame?() }
    @objc func trimmerCopyFrame(_ sender: Any?) { menuActions.copyFrame?() }
    @objc func trimmerAnnotateFrame(_ sender: Any?) { menuActions.annotateFrame?() }
    @objc func trimmerMakeGif(_ sender: Any?) { menuActions.makeGif?() }
    @objc func trimmerSaveVideo(_ sender: Any?) { menuActions.saveVideo?() }
    @objc func trimmerTogglePlayback(_ sender: Any?) { menuActions.togglePlayback?() }
    @objc func trimmerPreviousFrame(_ sender: Any?) { menuActions.previousFrame?() }
    @objc func trimmerNextFrame(_ sender: Any?) { menuActions.nextFrame?() }
    @objc func trimmerPreviousMoment(_ sender: Any?) { menuActions.previousMoment?() }
    @objc func trimmerNextMoment(_ sender: Any?) { menuActions.nextMoment?() }

    @objc func copy(_ sender: Any?) {
        menuActions.copyFrame?()
    }

    override func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
        let copy = menuItem.action == NSSelectorFromString("copy:")
        guard copy || menuActions.handles(menuItem.action) else { return super.validateMenuItem(menuItem) }
        guard isKeyWindow, attachedSheet == nil, !didComplete, !isOpeningStudio, !handoff.isBusy else { return false }
        if menuItem.action == NSSelectorFromString("trimmerSaveVideo:"),
           let title = menuActions.saveVideoTitle?() {
            menuItem.title = title
        }
        return menuActions.canPerform(copy ? NSSelectorFromString("trimmerCopyFrame:") : menuItem.action)
    }
}

/// One returning interaction belongs to one trimmer, whether opened from a take, Recent or the Library.
@MainActor
final class VideoEditorHandoff: ObservableObject {
    enum Phase { case idle, preparing, presented, terminating }

    enum Outcome {
        case returned, cancelled, failed(String)

        var announcement: String {
            switch self {
            case .returned: "Back to the video. Your selection is unchanged."
            case .cancelled: "Preparation cancelled. Your selection is unchanged."
            case .failed(let message): message
            }
        }

        var status: String {
            if case .failed(let message) = self { return message }
            return ""
        }
    }

    private enum Draft: Sendable {
        case frame(ScreenshotTemporaryFileLease)
        case gif(GifEditorSource)

        func release() {
            switch self {
            case .frame(let image): image.discard()
            case .gif(let source): source.close()
            }
        }
    }

    @Published private(set) var phase = Phase.idle
    var isBusy: Bool { phase != .idle }
    private(set) var sourceURL: URL?
    private let registry: ScreenshotEditorRegistry
    private var requestID: UUID?
    private var preparation: Task<Draft, Error>?
    private var frameID: UUID?
    private var gifWindow: GifTrimmerWindow?
    private var onReturn: ((Outcome) -> Void)?
    private var cancelled = false

    init(registry: ScreenshotEditorRegistry) {
        self.registry = registry
    }

    func start(input: VideoEditorInput, position: CMTime, selection: VideoEditorInput.Selection?, maxWidth: Int,
               onReturn: @escaping (Outcome) -> Void) {
        guard !isBusy else { return }
        let id = UUID()
        requestID = id
        sourceURL = input.url.standardizedFileURL
        self.onReturn = onReturn
        cancelled = false
        phase = .preparing
        let afterRelease: @Sendable () -> Void = { [weak self] in
            // The GIF editor closes the lease only after cancelling and draining preview and Fit reads.
            Task { @MainActor in
                guard let self, self.phase == .presented else { return }
                self.finish(id)
            }
        }
        let work = Task.detached(priority: .userInitiated) { () async throws -> Draft in
            if let selection {
                return .gif(try await input.gif(selection, maxWidth: maxWidth, onClose: afterRelease))
            }
            return .frame(try await input.annotation(at: position))
        }
        preparation = work
        Task { [weak self] in
            let result = await work.result
            guard let self, self.requestID == id else { return }
            self.preparation = nil
            do {
                let draft = try result.get()
                if self.cancelled {
                    draft.release()
                    self.finish(id)
                    return
                }
                switch draft {
                case .frame(let image):
                    self.presentFrame(image, id: id)
                case .gif(let source):
                    guard let manager = CaptureManager.current,
                          manager.openGifSelection(source, onOpen: { self.gifWindow = $0 }) else {
                        source.close()
                        self.finish(id, error: "Could not open the GIF editor. Check the GIF save folder and try again.")
                        return
                    }
                    self.phase = .presented
                }
            } catch let error as StudioEditorInputError {
                self.finish(id, error: error.localizedDescription)
            } catch {
                let name = selection == nil ? "frame" : "selection"
                self.finish(id, error: "Could not open the \(name). Check the recording and try again.")
            }
        }
    }

    private func presentFrame(_ image: ScreenshotTemporaryFileLease, id: UUID) {
        let suggested = SaveService.shared.outputDirectoryURL(for: .screenshot).appendingPathComponent("Video frame.png")
        frameID = registry.present(
            imageURL: image.url, initialSaveURL: suggested, deleteSourceAfterSave: true, isVideoFrame: true,
            onSaved: { SaveService.shared.handleSavedFile(url: $0, type: .screenshot) },
            onPresentationFailure: { [weak self] in
                image.discard()
                DispatchQueue.main.async {
                    self?.finish(id, error: "Could not open the screenshot editor. Try Annotate This Frame again.")
                }
            },
            onPresentationSuccess: { [weak self] in
                guard self?.requestID == id else { return }
                self?.phase = .presented
            }
        ) { [weak self] _ in
            image.discard()
            // The registry completes on native windowWillClose, not on Save or a dismissed prompt.
            DispatchQueue.main.async { self?.finish(id) }
        }
    }

    private func finish(_ id: UUID, error: String? = nil) {
        guard requestID == id else { return }
        requestID = nil
        sourceURL = nil
        frameID = nil
        gifWindow = nil
        let callback = onReturn
        onReturn = nil
        phase = .idle
        callback?(cancelled ? .cancelled : error.map(Outcome.failed) ?? .returned)
    }

    func cancelOrFocus() {
        if phase == .preparing {
            cancelled = true
            preparation?.cancel()
            if let frameID { registry.failPendingPresentation(frameID) }
        } else if phase == .presented {
            if let gifWindow, !gifWindow.didComplete {
                WindowPresenter.shared.present(gifWindow)
            } else if let frameID, let lifecycle = registry.session(for: frameID)?.lifecycle,
                      !lifecycle.isFinishing, let window = lifecycle.window {
                WindowPresenter.shared.present(window)
            }
        }
    }

    func shutdown() -> Task<Void, Never>? {
        guard isBusy, phase != .terminating else { return nil }
        phase = .terminating
        requestID = nil
        sourceURL = nil
        onReturn = nil
        let work = preparation
        preparation = nil
        work?.cancel()
        if let frameID {
            registry.failPendingPresentation(frameID)
            if let lifecycle = registry.session(for: frameID)?.lifecycle {
                lifecycle.isFinishing = true
                if let window = lifecycle.window as? NSWindow { window.close() }
                registry.finish(frameID, result: nil)
            }
            self.frameID = nil
        }
        if let drain = gifWindow?.stopSelectionForQuit() {
            gifWindow = nil
            return drain
        }
        guard let work else { return nil }
        return Task.detached {
            if case .success(let late) = await work.result { late.release() }
        }
    }
}

// MARK: - Trimmer View

private struct VideoTrimmerView: View {
    let menuActions: TrimmerMenuActions
    weak var window: VideoTrimmerWindow?
    let onDone: (VideoTrimmerResult) -> Void

    @StateObject private var viewModel: TrimmerViewModel
    @ObservedObject private var handoff: VideoEditorHandoff
    private enum EditorAction: Hashable { case frame, gif }
    @FocusState private var editorFocus: EditorAction?
    @State private var keyMonitor: Any?
    @State private var showDeleteConfirmation = false
    @State private var showEscapeConfirmation = false
    @State private var showDiscardConfirmation = false
    @State private var isOpeningStudio = false
    @State private var escapePrompt: TrimmerEscapePrompt = .closeTrimmer

    init(
        videoURL: URL,
        isUnsavedTake: Bool,
        recordingMoments: [Double],
        menuActions: TrimmerMenuActions,
        window: VideoTrimmerWindow,
        onDone: @escaping (VideoTrimmerResult) -> Void
    ) {
        self.menuActions = menuActions
        self.window = window
        self.handoff = window.handoff
        self.onDone = onDone
        _viewModel = StateObject(wrappedValue: TrimmerViewModel(
            url: videoURL, isUnsavedTake: isUnsavedTake, recordingMoments: recordingMoments
        ))
    }

    private var plan: VideoTrimPlan { viewModel.plan }
    private var isReady: Bool { viewModel.isReady && !handoff.isBusy }

    var body: some View {
        VStack(spacing: 10) {
            editTools
            preview
            footer
        }
        .padding(16)
        .frame(minWidth: 700, minHeight: 580)
        .disabled(isOpeningStudio || handoff.phase == .presented || handoff.phase == .terminating)
        .confirmationDialog("Discard unsaved recording?", isPresented: $showDiscardConfirmation, titleVisibility: .visible) {
            Button("Discard Recording", role: .destructive) { finish() }
            Button("Keep Editing", role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: {
            Text("This recording has not been saved. Discarding it cannot be undone.")
        }
        .trimmerEscapeConfirmation(
            escapePrompt,
            media: .video,
            isPresented: $showEscapeConfirmation,
            onConfirm: finish
        )
        .confirmationDialog(
            "Delete \(viewModel.sourceURL.lastPathComponent)?",
            isPresented: $showDeleteConfirmation,
            titleVisibility: .visible
        ) {
            Button("Delete Recording", role: .destructive) {
                deleteSource()
            }
            Button("Cancel", role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: {
            Text("This permanently deletes \(viewModel.sourceURL.lastPathComponent) and closes the trimmer. This cannot be undone.")
        }
        .onChange(of: viewModel.sourceLabel, initial: true) { _, source in
            window?.title = "Trim Video — \(source)"
        }
        .onChange(of: plan.previewNote) { _, note in
            if let note { viewModel.announce(note) }
        }
        .onAppear {
            configureMenuActions()
            installKeyMonitor()
            window?.shouldClose = { requestClose(fromEscape: false) }
        }
        .onDisappear {
            menuActions.clear()
            removeKeyMonitor()
            if !handoff.isBusy { viewModel.cleanup() }
        }
    }

    // MARK: Sections

    private var editTools: some View {
        HStack(spacing: 8) {
            frameMenu
            selectionMenu
            Divider().frame(height: 20)
            if plan.hasNoAudio {
                Label("No audio", systemImage: "speaker.slash")
                    .foregroundStyle(.secondary)
            } else {
                Toggle("Remove audio", isOn: $viewModel.removeAudio)
                    .toggleStyle(.checkbox)
                    .help("Mute the preview and save the movie without recorded sound.")
                    .accessibilityHint("Mutes the preview and removes audio from the saved movie.")
            }

            Spacer(minLength: 0)
            Button("Reset Edits", systemImage: "arrow.counterclockwise") { viewModel.resetEdits() }
                .disabled(!plan.isEdited)
                .help("Restore the full range, original sound, and normal speed.")
            if viewModel.openedSaved {
                Divider().frame(height: 20)
                Button("Delete Original…", systemImage: "trash", role: .destructive) {
                    viewModel.stopPlayback()
                    showDeleteConfirmation = true
                }
                .buttonStyle(.borderless)
                .disabled(viewModel.isBusy)
                .help("Ask before permanently deleting the original recording.")
            }
        }
        .labelStyle(.titleAndIcon)
        .padding(10)
        .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 10))
        .disabled(!isReady || viewModel.isSaving)
    }

    private var frameMenu: some View {
        Menu {
            Button("Annotate This Frame", systemImage: "pencil.tip") { openEditor(.frame) }
                .help("Open the picture at the playhead in the screenshot editor.")
            Divider()
            Button("Copy Frame", systemImage: "doc.on.doc") { viewModel.copyCurrentFrame() }
                .help("Copy the frame at the playhead to the clipboard.")
            Button("Save Frame as Image", systemImage: "square.and.arrow.down") { viewModel.exportCurrentFrame() }
                .help("Save the frame at the playhead as an image. The video is not saved.")
        } label: {
            Label("Frame", systemImage: "camera")
        }
        .focused($editorFocus, equals: .frame)
        .fixedSize()
        .help("Annotate, copy or save the frame at the playhead.")
        .disabled(!viewModel.canReadFrame)
    }

    private var selectionMenu: some View {
        Menu {
            Button("Make GIF from Selection", systemImage: "film") { openEditor(.gif) }
                .disabled(!viewModel.canReadFrame || viewModel.gifProblem != nil)
            if let problem = viewModel.gifProblem { Text(problem) }
            Divider()
            Button("Play from In", systemImage: "play.fill") { viewModel.playSelection() }
            Button("Go to In") { viewModel.seek(to: viewModel.trimStart) }
            Button("Go to Out") { viewModel.seek(to: viewModel.trimEnd) }
            Divider()
            Button("Move In to Start") { viewModel.adjustStart(to: 0) }
                .disabled(viewModel.trimStart <= VideoTrimRange.tolerance)
            Button("Move Out to End") { viewModel.adjustEnd(to: viewModel.duration) }
                .disabled(viewModel.trimEnd >= viewModel.duration - VideoTrimRange.tolerance)
        } label: {
            Label("Selection", systemImage: "scissors")
        }
        .focused($editorFocus, equals: .gif)
        .fixedSize()
        .help("Make a GIF, play from In, or adjust the selection.")
        .accessibilityHint(viewModel.gifProblem ?? "Open the silent selection at 1x in the GIF editor, play from In, or adjust the marks.")
    }

    private var preview: some View {
        VStack(spacing: 0) {
            PlayerView(player: viewModel.player)
                .frame(maxWidth: .infinity, minHeight: 140, maxHeight: .infinity)
                .allowsHitTesting(!handoff.isBusy)
                .disabled(handoff.isBusy)
                .task { await viewModel.load() }
                .accessibilityLabel("Video preview")
                .accessibilityValue(viewModel.sourceLabel)
            Divider()
            VStack(alignment: .leading, spacing: 6) {
                transportRow
                timeline
                marksRow
                if let note = plan.previewNote {
                    Label(note, systemImage: "speaker.slash")
                        .font(.callout)
                }
                if let loadError = viewModel.loadError {
                    Text(loadError).font(.callout)
                } else if !viewModel.isLoaded {
                    Text("Reading video…").font(.caption).foregroundStyle(.secondary)
                }
                if !viewModel.statusMessage.isEmpty {
                    Text(handoff.phase == .presented ? "Close the editor to return to the video." : viewModel.statusMessage)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                if let error = viewModel.saveError { errorBanner(error) }
            }
            .padding(12)
        }
        .background(.quaternary.opacity(0.5))
        .clipShape(RoundedRectangle(cornerRadius: 10))
    }

    private var transportRow: some View {
        HStack(spacing: 8) {
            Button { viewModel.stepFrame(by: -1) } label: {
                Image(systemName: "chevron.left")
            }
            .accessibilityLabel("Previous frame")
            .help("Move to the previous frame (Left Arrow).")

            Button { viewModel.togglePlayback() } label: {
                Image(systemName: viewModel.isPlaying ? "pause.fill" : "play.fill")
                    .frame(width: 16)
            }
            .accessibilityLabel(viewModel.isPlaying ? "Pause" : "Play selection")
            .help(viewModel.isPlaying ? "Pause (Space)." : "Play the selection from the playhead, or from In (Space).")

            Button { viewModel.stepFrame(by: 1) } label: {
                Image(systemName: "chevron.right")
            }
            .accessibilityLabel("Next frame")
            .help("Move to the next frame (Right Arrow).")

            if !viewModel.moments.isEmpty {
                momentButtons
            }

            Text("\(VideoTrimRange.formatTime(viewModel.currentTime)) / \(VideoTrimRange.formatTime(viewModel.duration))")
                .font(.system(.callout, design: .monospaced))
                .foregroundStyle(.secondary)
                .accessibilityLabel("Playhead \(VideoTrimRange.formatTime(viewModel.currentTime)) of \(VideoTrimRange.formatTime(viewModel.duration))")
                .padding(.leading, 4)

            Spacer()

            Text("Output speed")
                .foregroundStyle(.secondary)
            Picker("Output speed", selection: $viewModel.speed) {
                ForEach(VideoTrimPlan.speedOptions, id: \.self) { speed in
                    Text(VideoTrimPlan.speedLabel(speed)).tag(speed)
                }
            }
            .labelsHidden()
            .pickerStyle(.menu)
            .fixedSize()
            .accessibilityLabel("Output speed")
            .help("Changes playback and the saved movie. Sound is muted here at other speeds but retimed when saved.")
        }
        .disabled(!isReady || viewModel.isSaving)
    }

    /// Shown only for a take with marked moments. Jumping moves the playhead and nothing else.
    private var momentButtons: some View {
        HStack(spacing: 4) {
            Divider().frame(height: 16).padding(.horizontal, 2)
            Button { viewModel.jumpToMoment(forward: false) } label: {
                Image(systemName: "backward.end")
            }
            .accessibilityLabel("Previous moment")
            .help("Move the playhead to the previous marked moment (Up Arrow).")

            Image(systemName: "flag.fill")
                .foregroundStyle(.purple)
                .help(viewModel.moments.count == 1 ? "1 moment marked while recording." : "\(viewModel.moments.count) moments marked while recording.")
                .accessibilityHidden(true)

            Button { viewModel.jumpToMoment(forward: true) } label: {
                Image(systemName: "forward.end")
            }
            .accessibilityLabel("Next moment")
            .help("Move the playhead to the next marked moment (Down Arrow).")
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(viewModel.moments.count == 1 ? "1 marked moment" : "\(viewModel.moments.count) marked moments")
    }

    private var timeline: some View {
        TrimRangeSlider(
            trimStart: $viewModel.trimStart,
            trimEnd: $viewModel.trimEnd,
            currentTime: viewModel.currentTime,
            duration: viewModel.duration,
            waveform: viewModel.waveform,
            waveformSubdued: plan.removesAudio,
            frameStep: viewModel.frameStepDuration,
            moments: viewModel.moments,
            onSeek: { viewModel.seek(to: $0) },
            onLimit: { viewModel.announce($0.announcement) },
            onJumpToMoment: { viewModel.jumpToMoment(forward: $0) }
        )
        .frame(height: 44)
        .disabled(!isReady || viewModel.isSaving)
    }

    private var marksRow: some View {
        HStack(spacing: 10) {
            Button("Set In (I)") { viewModel.setIn() }
                .accessibilityLabel("Set In")
                .help("Start the selection at the playhead (I).")
                .accessibilityHint("Shortcut: I")

            Stepper(
                value: Binding(get: { viewModel.trimStart }, set: { viewModel.adjustStart(to: $0) }),
                in: 0...max(0, viewModel.duration),
                step: 0.1
            ) {
                Text(VideoTrimRange.formatTime(viewModel.trimStart))
                    .font(.system(.callout, design: .monospaced))
            }
            .fixedSize()
            .accessibilityLabel("In")
            .accessibilityValue(VideoTrimRange.formatTime(viewModel.trimStart))
            .help("Fine-tune In by 0.1 second.")

            VStack(spacing: 2) {
                if viewModel.isReady {
                    Text("\(VideoTrimRange.formatLength(plan.selectionLength)) selected")
                        .font(.callout.weight(.semibold))
                }
                if let status = viewModel.waveformStatus {
                    Text(status).font(.caption).foregroundStyle(.secondary)
                }
            }
            .frame(maxWidth: .infinity)

            Stepper(
                value: Binding(get: { viewModel.trimEnd }, set: { viewModel.adjustEnd(to: $0) }),
                in: 0...max(0, viewModel.duration),
                step: 0.1
            ) {
                Text(VideoTrimRange.formatTime(viewModel.trimEnd))
                    .font(.system(.callout, design: .monospaced))
            }
            .fixedSize()
            .accessibilityLabel("Out")
            .accessibilityValue(VideoTrimRange.formatTime(viewModel.trimEnd))
            .help("Fine-tune Out by 0.1 second. Out is not included in the saved video.")

            Button("Set Out (O)") { viewModel.setOut() }
                .accessibilityLabel("Set Out")
                .help("End the selection at the playhead (O). The frame at Out is not included.")
                .accessibilityHint("Shortcut: O")
        }
        .disabled(!isReady || viewModel.isSaving)
    }

    private func errorBanner(_ message: String) -> some View {
        HStack(alignment: .top, spacing: 8) {
            Image(systemName: "exclamationmark.triangle.fill")
                .foregroundStyle(.yellow)
                .accessibilityHidden(true)
            Text(message)
                .font(.callout)
                .fixedSize(horizontal: false, vertical: true)
            Spacer()
            Button("Retry") { save() }
                .disabled(viewModel.isSaving || handoff.isBusy)
        }
        .padding(10)
        .background(.yellow.opacity(0.12), in: RoundedRectangle(cornerRadius: 8))
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Save failed")
    }

    private var footer: some View {
        HStack(spacing: 12) {
            studioAction
            Divider()
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 12) {
                    movieResult.frame(idealWidth: 224, maxWidth: .infinity, alignment: .leading)
                    movieActions.fixedSize()
                }
                VStack(alignment: .leading, spacing: 8) {
                    movieResult
                    movieActions.frame(maxWidth: .infinity, alignment: .trailing)
                }
            }
        }
        .fixedSize(horizontal: false, vertical: true)
        .padding(12)
        .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 10))
    }

    private var movieResult: some View {
        VStack(alignment: .leading, spacing: 6) {
            VStack(alignment: .leading, spacing: 2) {
                Text(plan.resultSummary)
                    .font(.headline.monospacedDigit())
                Text(plan.originalPolicy)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(plan.sourceIsSaved || plan.action.keepsTake ? 3 : nil)
                    .truncationMode(.middle)
                    .help(plan.originalPolicy)
            }
            .accessibilityElement(children: .combine)
            if plan.offersKeepFullRecording {
                Toggle("Also keep full recording", isOn: $viewModel.keepFullRecording)
                    .toggleStyle(.checkbox)
                    .help("Save the whole take, including excluded footage and any recorded sound, next to the edited video.")
                    .disabled(viewModel.isSaving || handoff.isBusy)
            }
        }
    }

    private var studioAction: some View {
        let note = "Saves an editable draft, not an MP4."
        let detail = "\(note) Keeps the full video in one layer with editable trim and audio settings."
        return VStack(spacing: 4) {
            Button(action: continueInStudio) {
                if isOpeningStudio {
                    HStack {
                        ProgressView().controlSize(.small)
                        Text("Opening Studio…")
                    }
                } else {
                    Label("Continue in Studio", systemImage: "wand.and.stars")
                        .labelStyle(.titleAndIcon)
                }
            }
            .controlSize(.large)
            .disabled(!isReady || viewModel.isSaving || viewModel.isBusy)
            .help(detail)
            .accessibilityHint(detail)
            Text(note).font(.caption).foregroundStyle(.secondary).accessibilityHidden(true)
        }
        .fixedSize()
    }

    private var movieActions: some View {
        HStack(spacing: 8) {
            if viewModel.isSaving || handoff.phase == .preparing {
                ProgressView()
                    .controlSize(.small)
                    .accessibilityLabel(viewModel.isSaving ? "Saving" : "Preparing editor")
            }
            if handoff.phase == .preparing {
                Button("Cancel") { handoff.cancelOrFocus() }
                    .help("Cancel preparation and return to the video (Esc).")
            } else {
                if !viewModel.isSaving, let title = plan.closeTitle {
                    Button(title) { _ = requestClose(fromEscape: false, fromButton: true) }
                        .help(plan.sourceIsSaved ? "Close without saving edits. The original is kept." : "Ask before discarding this unsaved recording.")
                }
                Button(plan.primaryTitle) { save() }
                    .buttonStyle(.borderedProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(!viewModel.canSave || handoff.isBusy)
                    .help("\(plan.resultSummary). \(plan.originalPolicy)")
                    .accessibilityHint("\(plan.resultSummary). \(plan.originalPolicy)")
            }
        }
        .controlSize(.large)
    }

    // MARK: Actions

    private func openEditor(_ action: EditorAction) {
        guard let window, window.attachedSheet == nil, !window.isOpeningStudio,
              !handoff.isBusy, viewModel.canReadFrame else { return }
        do {
            let settings = CaptureSettings.shared
            let selection = action == .gif ? try VideoEditorInput.Selection(
                start: viewModel.trimStart, end: viewModel.trimEnd, duration: viewModel.duration,
                framesPerSecond: settings.gifFrameRate
            ) : nil
            let input = try viewModel.editorInput()
            let position = viewModel.pauseAtFrame()
            editorFocus = nil
            viewModel.holdingForEditor = true
            viewModel.statusMessage = action == .gif
                ? "Preparing silent GIF at 1x… Esc to cancel."
                : "Preparing frame… Esc to cancel."
            viewModel.announce(viewModel.statusMessage)
            handoff.start(input: input, position: position, selection: selection, maxWidth: settings.gifMaxWidth) { [weak window] outcome in
                guard let window else { return }
                viewModel.holdingForEditor = false
                viewModel.statusMessage = outcome.status
                WindowPresenter.shared.present(window)
                editorFocus = action
                viewModel.announce(outcome.announcement)
            }
        } catch {
            viewModel.statusMessage = error.localizedDescription
            viewModel.announce(viewModel.statusMessage)
        }
    }

    private func save() {
        guard !isOpeningStudio, !handoff.isBusy, viewModel.canSave else { return }
        if plan.action == .done {
            finish()
        } else {
            viewModel.save(onFinished: onDone)
        }
    }

    private func finish() {
        guard !isOpeningStudio, !handoff.isBusy, !viewModel.isSaving else { return }
        viewModel.cleanup()
        onDone(viewModel.result)
    }

    /// Returns whether the window may close now. An unsaved take always confirms first.
    private func requestClose(fromEscape: Bool, fromButton: Bool = false) -> Bool {
        guard !isOpeningStudio else { return false }
        if handoff.isBusy {
            handoff.cancelOrFocus()
            return false
        }
        if viewModel.isSaving {
            viewModel.announce("Saving. The trimmer closes when the video is saved.")
            return false
        }
        viewModel.stopPlayback()
        if !viewModel.sourceIsSaved {
            showDiscardConfirmation = true
            return false
        }
        if fromEscape || (fromButton && plan.isEdited) {
            let prompt = TrimmerEscapePrompt.resolve(
                confirmOnEscape: CaptureSettings.shared.confirmEditorEscape,
                hasUnsavedChanges: plan.isEdited,
                discardsUnsavedCapture: false
            )
            if let prompt {
                escapePrompt = prompt
                showEscapeConfirmation = true
                return false
            }
        }
        finish()
        return true
    }

    /// Deletes the opened recording and closes the trimmer, discarding any pending edits.
    private func deleteSource() {
        guard !isOpeningStudio, !handoff.isBusy, !viewModel.isSaving else { return }
        let url = viewModel.sourceURL
        do {
            try FileManager.default.removeItem(at: url)
        } catch let error as CocoaError where error.code == .fileNoSuchFile {
            // Already gone; fall through and close.
        } catch {
            viewModel.statusMessage = "Could not delete \(url.lastPathComponent): \(error.localizedDescription)"
            viewModel.announce(viewModel.statusMessage)
            return
        }

        RecentCaptureStore.shared.remove(url: url)
        viewModel.cleanup()
        onDone(.none)
    }

    private func continueInStudio() {
        guard let window, window.attachedSheet == nil, !window.isOpeningStudio,
              isReady, !viewModel.isBusy, !viewModel.isSaving else { return }
        let handoff: StudioTrimmerHandoff
        do {
            handoff = try viewModel.pauseForStudio()
        } catch {
            viewModel.statusMessage = error.localizedDescription
            viewModel.announce(viewModel.statusMessage)
            return
        }
        isOpeningStudio = true
        window.isOpeningStudio = true
        menuActions.clear()
        viewModel.statusMessage = ""
        Task { @MainActor in
            defer {
                if window.isContinuing {
                    isOpeningStudio = false
                    window.isOpeningStudio = false
                    configureMenuActions()
                }
            }
            do {
                guard let id = try await StudioWindowRegistry.shared.continueTrimmer(handoff, from: window),
                      window.isContinuing else { return }
                viewModel.cleanup()
                onDone(VideoTrimmerResult(studioProjectID: id))
            } catch {
                guard window.isContinuing else { return }
                let retry: String
                if let draft = window.committedDraft, draft.matches(handoff) {
                    retry = "Draft “\(draft.project.name)” was kept. Continue in Studio retries that draft."
                } else {
                    retry = "Your selection and recording are still here."
                }
                viewModel.statusMessage = "Could not continue in Studio: \(error.localizedDescription) \(retry)"
                viewModel.announce(viewModel.statusMessage)
                WindowPresenter.shared.present(window)
            }
        }
    }

    private func configureMenuActions() {
        menuActions.closeWithEscape = { _ = requestClose(fromEscape: true) }
        menuActions.canUseVideoCommand = { [viewModel, handoff] action in
            guard !handoff.isBusy, !viewModel.isSaving else { return false }
            switch action {
            case NSSelectorFromString("trimmerSaveVideo:"):
                return viewModel.canSave
            case NSSelectorFromString("trimmerMakeGif:"):
                return viewModel.canReadFrame && viewModel.gifProblem == nil
            case NSSelectorFromString("trimmerCopyFrame:"), NSSelectorFromString("trimmerSaveFrame:"),
                 NSSelectorFromString("trimmerAnnotateFrame:"):
                return viewModel.canReadFrame
            case NSSelectorFromString("trimmerPreviousMoment:"), NSSelectorFromString("trimmerNextMoment:"):
                return viewModel.isReady && !viewModel.moments.isEmpty
            default:
                return viewModel.isReady
            }
        }
        menuActions.annotateFrame = { openEditor(.frame) }
        menuActions.makeGif = { openEditor(.gif) }
        menuActions.saveFrame = { [viewModel] in viewModel.exportCurrentFrame() }
        menuActions.copyFrame = { [viewModel] in viewModel.copyCurrentFrame() }
        menuActions.saveVideo = { save() }
        menuActions.saveVideoTitle = { [viewModel] in viewModel.plan.primaryTitle }
        menuActions.togglePlayback = { [viewModel] in viewModel.togglePlayback() }
        menuActions.previousFrame = { [viewModel] in viewModel.stepFrame(by: -1) }
        menuActions.nextFrame = { [viewModel] in viewModel.stepFrame(by: 1) }
        menuActions.previousMoment = { [viewModel] in viewModel.jumpToMoment(forward: false) }
        menuActions.nextMoment = { [viewModel] in viewModel.jumpToMoment(forward: true) }
        menuActions.stopPlayback = { [viewModel] in viewModel.stopPlayback() }
    }

    private func installKeyMonitor() {
        guard keyMonitor == nil else { return }
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak window = self.window, viewModel] event in
            guard let window, event.window === window, !window.isOpeningStudio, window.attachedSheet == nil,
                  !viewModel.isSaving, viewModel.duration > 0 else { return event }
            if window.handoff.isBusy {
                if Int(event.keyCode) == kVK_Escape {
                    window.handoff.cancelOrFocus()
                    return nil
                }
                return event
            }
            let responder = window.firstResponder
            if responder is NSText || responder is NSTextView { return event }
            let modifiers = event.modifierFlags.intersection([.command, .option, .control, .shift])
            guard modifiers.isEmpty else { return event }

            switch Int(event.keyCode) {
            case kVK_LeftArrow:
                viewModel.stepFrame(by: -1)
                return nil
            case kVK_RightArrow:
                viewModel.stepFrame(by: 1)
                return nil
            case kVK_UpArrow, kVK_DownArrow:
                // A focused menu or stepper uses the arrows itself; a take without marks keeps them too.
                if viewModel.moments.isEmpty || responder is NSPopUpButton || responder is NSStepper { return event }
                viewModel.jumpToMoment(forward: Int(event.keyCode) == kVK_DownArrow)
                return nil
            case kVK_Space:
                // A focused button or menu uses Space to activate itself.
                if responder is NSButton || responder is NSPopUpButton { return event }
                viewModel.togglePlayback()
                return nil
            default:
                break
            }

            switch event.charactersIgnoringModifiers?.lowercased() {
            case "i":
                viewModel.setIn()
                return nil
            case "o":
                viewModel.setOut()
                return nil
            default:
                return event
            }
        }
    }

    private func removeKeyMonitor() {
        if let keyMonitor {
            NSEvent.removeMonitor(keyMonitor)
            self.keyMonitor = nil
        }
    }
}

// MARK: - Trim Range Slider

private struct TrimRangeSlider: View {
    @Binding var trimStart: Double
    @Binding var trimEnd: Double
    let currentTime: Double
    let duration: Double
    let waveform: [Float]?
    let waveformSubdued: Bool
    let frameStep: Double
    /// Moments marked while recording, drawn on the track. Decorative: the playhead reaches them.
    let moments: [Double]
    let onSeek: (Double) -> Void
    let onLimit: (VideoTrimLimit) -> Void
    let onJumpToMoment: (_ forward: Bool) -> Void

    @State private var dragStartValue: Double = 0
    @State private var dragEndValue: Double = 0
    @State private var draggingStart = false
    @State private var draggingEnd = false
    @State private var dragLimit: VideoTrimLimit?

    private let handleWidth: CGFloat = 12
    private let trackHeight: CGFloat = 32

    var body: some View {
        GeometryReader { geo in
            let usable = max(1, geo.size.width - handleWidth * 2)
            let startX = duration > 0 ? (trimStart / duration) * usable : 0
            let endX = duration > 0 ? (trimEnd / duration) * usable : usable
            let playheadX = duration > 0 ? handleWidth + (currentTime / duration) * usable : handleWidth

            ZStack(alignment: .leading) {
                // Excluded footage stays visible but dimmed.
                RoundedRectangle(cornerRadius: 4)
                    .fill(.primary.opacity(0.1))
                    .frame(height: trackHeight)

                RoundedRectangle(cornerRadius: 2)
                    .fill(.orange.opacity(0.18))
                    .frame(width: max(0, endX - startX + handleWidth * 2), height: trackHeight)
                    .offset(x: startX)

                if let waveform {
                    ZStack(alignment: .leading) {
                        TrimWaveform(levels: waveform)
                            .equatable()
                            .foregroundStyle(.primary.opacity(waveformSubdued ? 0.12 : 0.25))
                        TrimWaveform(levels: waveform)
                            .equatable()
                            .foregroundStyle(.orange.opacity(waveformSubdued ? 0.3 : 0.85))
                            .mask(alignment: .leading) {
                                Rectangle()
                                    .frame(width: max(0, endX - startX))
                                    .offset(x: startX)
                            }
                    }
                    .frame(width: usable, height: trackHeight)
                    .offset(x: handleWidth)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
                }

                if duration > 0 {
                    ForEach(moments, id: \.self) { moment in
                        TrimMomentMarker()
                            .fill(.purple)
                            .frame(width: 8, height: trackHeight + 8)
                            .offset(x: handleWidth + (min(moment, duration) / duration) * usable - 4)
                            .allowsHitTesting(false)
                            .accessibilityHidden(true)
                    }
                }

                trimHandle
                    .offset(x: startX)
                    .gesture(
                        DragGesture()
                            .onChanged { value in
                                if !draggingStart {
                                    draggingStart = true
                                    dragStartValue = trimStart
                                }
                                let delta = value.translation.width / usable * duration
                                let result = VideoTrimRange.clampStart(dragStartValue + delta, end: trimEnd, duration: duration)
                                trimStart = result.value
                                dragLimit = result.limit
                                onSeek(result.value)
                            }
                            .onEnded { _ in
                                draggingStart = false
                                if let dragLimit { onLimit(dragLimit) }
                                dragLimit = nil
                            }
                    )
                    .accessibilityHidden(true)

                trimHandle
                    .offset(x: endX + handleWidth)
                    .gesture(
                        DragGesture()
                            .onChanged { value in
                                if !draggingEnd {
                                    draggingEnd = true
                                    dragEndValue = trimEnd
                                }
                                let delta = value.translation.width / usable * duration
                                let result = VideoTrimRange.clampEnd(dragEndValue + delta, start: trimStart, duration: duration)
                                trimEnd = result.value
                                dragLimit = result.limit
                                onSeek(result.value)
                            }
                            .onEnded { _ in
                                draggingEnd = false
                                if let dragLimit { onLimit(dragLimit) }
                                dragLimit = nil
                            }
                    )
                    .accessibilityHidden(true)

                Rectangle()
                    .fill(.white)
                    .frame(width: 2, height: trackHeight + 8)
                    .shadow(color: .black.opacity(0.5), radius: 1)
                    .offset(x: playheadX - 1)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        seekPlayhead(to: value.location.x, usable: usable)
                    }
                    .onEnded { value in
                        seekPlayhead(to: value.location.x, usable: usable)
                    }
            )
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Playhead")
        .accessibilityValue("\(VideoTrimRange.formatTime(currentTime)) of \(VideoTrimRange.formatTime(duration))")
        .accessibilityHint(moments.isEmpty
            ? "Adjust to move by one frame. Use Set In and Set Out to mark the selection."
            : "Adjust to move by one frame. Use the Previous and Next moment actions to jump between marked moments.")
        .accessibilityActions {
            if !moments.isEmpty {
                Button("Previous moment") { onJumpToMoment(false) }
                Button("Next moment") { onJumpToMoment(true) }
            }
        }
        .accessibilityAdjustableAction { direction in
            switch direction {
            case .increment:
                onSeek(min(duration, currentTime + frameStep))
            case .decrement:
                onSeek(max(0, currentTime - frameStep))
            @unknown default:
                break
            }
        }
    }

    private func seekPlayhead(to x: CGFloat, usable: CGFloat) {
        guard duration > 0, !draggingStart, !draggingEnd else { return }
        let normalized = min(max(0, x - handleWidth), usable) / usable
        onSeek(Double(normalized) * duration)
    }

    private var trimHandle: some View {
        RoundedRectangle(cornerRadius: 3)
            .fill(.orange)
            .frame(width: handleWidth, height: trackHeight)
            .overlay {
                RoundedRectangle(cornerRadius: 2)
                    .fill(.white.opacity(0.6))
                    .frame(width: 3, height: 14)
            }
            .cursor(.resizeLeftRight)
    }
}

/// A pin for a marked moment: a small flag above the track and a thin line through it.
struct TrimMomentMarker: Shape {
    func path(in rect: CGRect) -> Path {
        var path = Path()
        path.move(to: CGPoint(x: rect.minX, y: rect.minY))
        path.addLine(to: CGPoint(x: rect.maxX, y: rect.minY))
        path.addLine(to: CGPoint(x: rect.midX, y: rect.minY + 6))
        path.closeSubpath()
        path.addRect(CGRect(x: rect.midX - 0.75, y: rect.minY, width: 1.5, height: rect.height))
        return path
    }
}

/// The recorded sound's outline. Equatable, so moving the playhead or handles does not redraw it.
private struct TrimWaveform: View, Equatable {
    let levels: [Float]

    var body: some View {
        Canvas { context, size in
            guard !levels.isEmpty, size.width > 0 else { return }
            // Scale to this clip's loudest moment so quiet recordings stay readable.
            let loudest = max(levels.max() ?? 0, 0.001)
            let columns = max(1, Int(size.width / 2))
            let columnWidth = size.width / CGFloat(columns)
            let middle = size.height / 2
            let amplitude = size.height / 2 - 4
            var path = Path()
            for column in 0..<columns {
                let first = column * levels.count / columns
                let last = min(levels.count - 1, max(first, (column + 1) * levels.count / columns - 1))
                let peak = levels[first...last].max() ?? 0
                let height = max(0.75, CGFloat(sqrt(Double(min(1, peak / loudest)))) * amplitude)
                path.addRect(CGRect(
                    x: CGFloat(column) * columnWidth,
                    y: middle - height,
                    width: max(1, columnWidth - 0.5),
                    height: height * 2
                ))
            }
            context.fill(path, with: .foreground)
        }
    }
}

// MARK: - ViewModel

@MainActor
private final class TrimmerViewModel: ObservableObject {
    let player: AVPlayer
    private let asset: AVURLAsset
    /// The file the trimmer reads. An unsaved take stays here until the trimmer closes.
    private let assetURL: URL
    private var studioSource: Result<StudioVideoSourceIdentity, Error>
    let openedSaved: Bool
    private var takeProtection: TemporaryEditorFileProtection?

    @Published private(set) var duration: Double = 0
    @Published private(set) var currentTime: Double = 0
    @Published var trimStart: Double = 0
    @Published var trimEnd: Double = 0
    @Published private(set) var isPlaying = false
    @Published private(set) var isBusy = false
    @Published private(set) var isSaving = false
    @Published var speed: Double = 1 { didSet { applyPreviewAudio() } }
    @Published var removeAudio = false { didSet { applyPreviewAudio() } }
    @Published var keepFullRecording = false
    @Published private(set) var hasAudioTrack = false
    @Published private(set) var audioKnown = false
    @Published private(set) var isLoaded = false
    @Published private(set) var loadError: String?
    @Published private(set) var waveform: [Float]?
    @Published private(set) var waveformStatus: String?
    @Published var statusMessage = ""
    @Published private(set) var saveError: String?
    @Published private(set) var frameStepDuration: Double = 1.0 / 30.0
    /// Moments marked while recording, each on a frame this movie shows. Never saved with the
    /// video; Continue in Studio passes them to its draft.
    @Published private(set) var moments: [Double] = []
    private let recordingMoments: [Double]
    /// Permanent files written so far. Saving both keeps the full take even if the edit then fails.
    @Published private(set) var result = VideoTrimmerResult.none

    private var timeObserver: Any?
    private var hasVideoTrack = false
    var holdingForEditor = false
    @Published private var isSeeking = false
    private var pendingSeek: Double?
    private var waveformTask: Task<[Float], Error>?
    private let folderName: String

    init(url: URL, isUnsavedTake: Bool, recordingMoments: [Double] = []) {
        assetURL = url
        self.recordingMoments = recordingMoments
        studioSource = Result { try StudioProjectStore.shared.videoSourceIdentity(at: url) }
        openedSaved = !isUnsavedTake
        let asset = AVURLAsset(url: url)
        self.asset = asset
        player = AVPlayer(playerItem: AVPlayerItem(asset: asset))
        if isUnsavedTake {
            takeProtection = TinyClipsTemporaryFiles.protectEditorFile(url)
        }
        let folder = SaveService.shared.outputDirectoryURL(for: .video)
        folderName = "\(folder.deletingLastPathComponent().lastPathComponent) / \(folder.lastPathComponent)"

        timeObserver = player.addPeriodicTimeObserver(
            forInterval: CMTime(value: 1, timescale: 30),
            queue: .main
        ) { [weak self] time in
            Task { @MainActor [weak self] in
                self?.playerTimeChanged(time.seconds)
            }
        }
    }

    var sourceIsSaved: Bool { openedSaved || result.savedTakeURL != nil }

    /// Metadata is loaded and the video can be edited.
    var isReady: Bool { isLoaded && duration > 0 }
    var canReadFrame: Bool { isReady && hasVideoTrack && !isBusy && !isSaving && !isSeeking && !holdingForEditor }
    var gifProblem: String? {
        VideoEditorInput.Selection.problem(start: trimStart, end: trimEnd, duration: duration)
    }

    /// Unreadable media can still be kept as captured or closed with Done.
    var canSave: Bool {
        !isSaving && isLoaded && (isReady || !plan.action.writesEdit)
    }

    /// The saved file the trimmer now stands for, or the take while it is still unsaved.
    var sourceURL: URL { result.savedTakeURL ?? assetURL }

    var sourceLabel: String {
        sourceIsSaved ? "\(sourceURL.lastPathComponent) · Saved" : "Unsaved recording"
    }

    var plan: VideoTrimPlan {
        VideoTrimPlan(
            duration: duration,
            start: trimStart,
            end: trimEnd,
            speed: speed,
            removeAudio: removeAudio,
            hasAudioTrack: hasAudioTrack,
            audioKnown: audioKnown,
            sourceIsSaved: sourceIsSaved,
            keepFullRecording: keepFullRecording,
            folderName: folderName
        )
    }

    func announce(_ message: String) {
        AccessibilityAnnouncementService.shared.announce(message, priority: .medium)
    }

    // MARK: Loading

    func load() async {
        guard !isLoaded else { return }
        do {
            let loaded = try await asset.load(.duration)
            guard loaded.seconds.isFinite, loaded.seconds > 0 else { throw CaptureError.saveFailed }
            if let track = try? await asset.loadTracks(withMediaType: .video).first {
                hasVideoTrack = true
                if let minFrameDuration = try? await track.load(.minFrameDuration),
                   minFrameDuration.isValid, minFrameDuration.seconds > 0 {
                    frameStepDuration = VideoTrimRange.frameDuration(minFrameDuration.seconds)
                } else if let rate = try? await track.load(.nominalFrameRate), rate > 0 {
                    frameStepDuration = VideoTrimRange.frameDuration(1.0 / Double(rate))
                }
            }
            if let tracks = try? await asset.loadTracks(withMediaType: .audio) {
                hasAudioTrack = !tracks.isEmpty
                audioKnown = true
            }
            duration = loaded.seconds
            trimEnd = loaded.seconds
            if !recordingMoments.isEmpty {
                let videoEnd = (try? await RecordingMoments.videoEnd(of: asset)) ?? duration
                moments = RecordingMoments.playable(recordingMoments, videoEnd: videoEnd, frame: frameStepDuration)
            }
        } catch {
            loadError = sourceIsSaved
                ? "Could not read this video: \(error.localizedDescription) It has not been changed."
                : "Could not read this recording: \(error.localizedDescription) You can still save it as captured, or discard it."
        }
        // Saving is offered only once every value the result describes is known.
        isLoaded = true
        applyPreviewAudio()
        if let loadError {
            announce(loadError)
            return
        }
        if audioKnown {
            await loadWaveform()
        } else {
            waveformStatus = "Waveform unavailable"
        }
    }

    private func loadWaveform() async {
        guard hasAudioTrack, duration > 0 else { return }
        waveformStatus = "Reading audio…"
        let url = assetURL
        let duration = duration
        let task = Task.detached(priority: .utility) {
            try await StudioSourceAudioPeaks.read(url: url, duration: duration).envelope(count: 640)
        }
        waveformTask = task
        do {
            waveform = try await task.value
            waveformStatus = nil
        } catch is CancellationError {
            waveformStatus = nil
        } catch {
            // Playback, marks, and saving do not depend on the outline.
            waveformStatus = "Waveform unavailable"
        }
    }

    func cleanup() {
        stopPlayback()
        waveformTask?.cancel()
        waveformTask = nil
        if let timeObserver {
            player.removeTimeObserver(timeObserver)
            self.timeObserver = nil
        }
        player.replaceCurrentItem(with: nil)
        takeProtection?.release()
        takeProtection = nil
    }

    // MARK: Playback

    private func playerTimeChanged(_ seconds: Double) {
        guard !holdingForEditor, seconds.isFinite, isPlaying || !isSeeking else { return }
        currentTime = seconds
        if isPlaying, seconds >= trimEnd - VideoTrimRange.tolerance {
            stopPlayback()
            seek(to: trimEnd)
        }
    }

    private func applyPreviewAudio() {
        player.isMuted = removeAudio || abs(speed - 1) > 0.0001
        if isPlaying {
            player.rate = Float(speed)
        }
        statusMessage = ""
    }

    func stopPlayback() {
        player.pause()
        isPlaying = false
    }

    func editorInput() throws -> VideoEditorInput {
        guard case .success(let identity) = studioSource else {
            throw StudioEditorInputError("Could not verify the recording. Reopen it and try again.")
        }
        return VideoEditorInput(url: sourceURL, identity: identity)
    }

    func pauseAtFrame() -> CMTime {
        stopPlayback()
        let paused = player.currentTime()
        guard paused.isNumeric, paused >= .zero else { return VideoEditorInput.time(currentTime) }
        currentTime = min(duration, paused.seconds)
        return paused
    }

    func pauseForStudio() throws -> StudioTrimmerHandoff {
        let wasPlaying = isPlaying
        stopPlayback()
        if wasPlaying && !isSeeking { currentTime = player.currentTime().seconds }
        return try StudioTrimmerHandoff(url: sourceURL, source: studioSource.get(), plan: plan,
                                       playhead: currentTime, frame: frameStepDuration, moments: moments)
    }

    /// Coalesces scrubbing: while a precise seek is running, only the newest position waits.
    func seek(to time: Double) {
        guard !holdingForEditor else { return }
        let clamped = min(max(0, time), duration)
        currentTime = clamped
        if isSeeking {
            pendingSeek = clamped
            return
        }
        isSeeking = true
        player.seek(
            to: VideoEditorInput.time(clamped),
            toleranceBefore: .zero,
            toleranceAfter: .zero
        ) { [weak self] _ in
            Task { @MainActor [weak self] in
                guard let self else { return }
                self.isSeeking = false
                if let next = self.pendingSeek {
                    self.pendingSeek = nil
                    self.seek(to: next)
                }
            }
        }
    }

    /// Moves only the playhead. In, Out, speed and sound stay as they are.
    func jumpToMoment(forward: Bool) {
        guard isReady, !holdingForEditor, !moments.isEmpty else { return }
        let wasPlaying = isPlaying
        stopPlayback()
        if wasPlaying && !isSeeking { currentTime = player.currentTime().seconds }
        let index = forward
            ? RecordingMoments.next(after: currentTime, in: moments)
            : RecordingMoments.previous(before: currentTime, in: moments)
        guard let index else {
            announce(forward ? "No later moment." : "No earlier moment.")
            return
        }
        seek(to: moments[index])
        announce(RecordingMoments.announcement(index: index, count: moments.count, at: moments[index]))
    }

    func stepFrame(by offset: Int) {
        guard duration > 0 else { return }
        stopPlayback()
        seek(to: VideoTrimRange.stepFrame(from: currentTime, by: offset, frame: frameStepDuration, duration: duration))
    }

    func togglePlayback() {
        guard duration > 0, !holdingForEditor else { return }
        if isPlaying {
            stopPlayback()
            return
        }
        let from = VideoTrimRange.playbackStart(position: currentTime, start: trimStart, end: trimEnd)
        if abs(from - currentTime) > VideoTrimRange.tolerance {
            seek(to: from)
        }
        isPlaying = true
        applyPreviewAudio()
        player.playImmediately(atRate: Float(speed))
    }

    func playSelection() {
        stopPlayback()
        seek(to: trimStart)
        togglePlayback()
    }

    // MARK: Marks

    func setIn() {
        stopPlayback()
        adjustStart(to: currentTime, announceSuccess: true)
    }

    func setOut() {
        stopPlayback()
        adjustEnd(to: currentTime, announceSuccess: true)
    }

    func adjustStart(to value: Double, announceSuccess: Bool = false) {
        let clamped = VideoTrimRange.clampStart(value, end: trimEnd, duration: duration)
        trimStart = clamped.value
        if let limit = clamped.limit {
            announce(limit.announcement)
        } else if announceSuccess {
            announce("In set to \(VideoTrimRange.formatTime(clamped.value)). \(VideoTrimRange.formatLength(plan.selectionLength)) selected.")
        }
        if currentTime < trimStart { seek(to: trimStart) }
        statusMessage = ""
    }

    func adjustEnd(to value: Double, announceSuccess: Bool = false) {
        let clamped = VideoTrimRange.clampEnd(value, start: trimStart, duration: duration)
        trimEnd = clamped.value
        if let limit = clamped.limit {
            announce(limit.announcement)
        } else if announceSuccess {
            announce("Out set to \(VideoTrimRange.formatTime(clamped.value)). \(VideoTrimRange.formatLength(plan.selectionLength)) selected.")
        }
        if currentTime > trimEnd { seek(to: trimEnd) }
        statusMessage = ""
    }

    func resetEdits() {
        stopPlayback()
        trimStart = 0
        trimEnd = duration
        speed = 1
        removeAudio = false
        keepFullRecording = false
        announce("Edits reset. Full recording selected.")
    }

    // MARK: Saving

    /// Saves from one snapshot. On failure the trimmer stays open with the same selection and a retry.
    func save(onFinished: @escaping (VideoTrimmerResult) -> Void) {
        guard canSave else { return }
        let plan = self.plan
        stopPlayback()
        saveError = nil
        isSaving = true
        announce("Saving…")

        Task { @MainActor in
            var tookSaved = false
            do {
                switch plan.action {
                case .done:
                    break
                case .saveRecording:
                    result.savedTakeURL = try Self.moveIntoPlace(assetURL, suffix: nil)
                case .saveBoth:
                    // Secure the full take first. If the edit then fails, a retry only saves the edit.
                    let saved = try Self.copyIntoPlace(assetURL)
                    result.savedTakeURL = saved
                    // A failed edit can leave the trimmer open on the now-saved full take.
                    studioSource = Result {
                        let store = StudioProjectStore.shared
                        guard try store.videoSourceIdentity(at: assetURL) == studioSource.get() else {
                            throw StudioEditorInputError("The recording changed. Reopen the saved video before continuing.")
                        }
                        return try store.videoSourceIdentity(at: saved)
                    }
                    tookSaved = true
                    result.editedURL = try await exportEdit(plan)
                case .saveCopy, .saveSelectionOnly, .saveEditedOnly:
                    result.editedURL = try await exportEdit(plan)
                }
                isSaving = false
                cleanup()
                onFinished(result)
            } catch {
                isSaving = false
                let details = error.localizedDescription
                if tookSaved {
                    saveError = "The full recording was saved, but the edited video could not be saved: \(details) Retry saves only the edit."
                } else if plan.action == .saveRecording {
                    saveError = "Could not save the recording: \(details) It is still open here."
                } else {
                    saveError = "Could not save the video: \(details) Your selection and the original recording are unchanged."
                }
                if let saveError { announce(saveError) }
            }
        }
    }

    private static func verify(_ url: URL) throws {
        let size = (try? FileManager.default.attributesOfItem(atPath: url.path)[.size] as? NSNumber)?.int64Value ?? 0
        guard size > 0 else { throw CaptureError.saveFailed }
    }

    /// Moves a file to a new, unique name in the save folder, never replacing an existing file.
    private static func moveIntoPlace(_ url: URL, suffix: String?) throws -> URL {
        let destination = SaveService.shared.generateURL(for: .video, stemSuffix: suffix)
        try FileManager.default.moveItem(at: url, to: destination)
        do {
            try verify(destination)
        } catch {
            try? FileManager.default.moveItem(at: destination, to: url)
            throw error
        }
        return destination
    }

    /// Copies the take so the trimmer can still read it to export the edit.
    private static func copyIntoPlace(_ url: URL) throws -> URL {
        let destination = SaveService.shared.generateURL(for: .video)
        try FileManager.default.copyItem(at: url, to: destination)
        do {
            try verify(destination)
        } catch {
            try? FileManager.default.removeItem(at: destination)
            throw error
        }
        return destination
    }

    /// Renders the selection to a staging file, then moves it into the save folder.
    private func exportEdit(_ plan: VideoTrimPlan) async throws -> URL {
        let staging = TinyClipsTemporaryFiles.makeURL(fileExtension: "mp4")
        let protection = TinyClipsTemporaryFiles.protectEditorFile(staging)
        defer {
            try? FileManager.default.removeItem(at: staging)
            protection.release()
        }

        let timeRange = CMTimeRange(
            start: CMTime(seconds: plan.start, preferredTimescale: 600),
            end: CMTime(seconds: plan.end, preferredTimescale: 600)
        )
        let composition = AVMutableComposition()
        guard let track = try await asset.loadTracks(withMediaType: .video).first,
              let compositionTrack = composition.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid) else {
            throw CaptureError.saveFailed
        }
        try compositionTrack.insertTimeRange(timeRange, of: track, at: .zero)
        compositionTrack.preferredTransform = try await track.load(.preferredTransform)

        let targetDuration = CMTimeMultiplyByFloat64(timeRange.duration, multiplier: 1.0 / plan.speed)
        compositionTrack.scaleTimeRange(CMTimeRange(start: .zero, duration: timeRange.duration), toDuration: targetDuration)

        // A recording with system audio and the microphone has a track for each. Every one is
        // kept and mixed into a single track; one that cannot be added fails the save rather than
        // producing a video that silently lost one of its sounds.
        if !plan.removesAudio {
            for audioTrack in try await asset.loadTracks(withMediaType: .audio) {
                guard let compositionAudio = composition.addMutableTrack(withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid) else {
                    throw CaptureError.saveFailed
                }
                try compositionAudio.insertTimeRange(timeRange, of: audioTrack, at: .zero)
                compositionAudio.scaleTimeRange(CMTimeRange(start: .zero, duration: timeRange.duration), toDuration: targetDuration)
            }
        }

        let formatDescriptions = try await track.load(.formatDescriptions)
        let codec: VideoCodec = formatDescriptions.first.map {
            CMFormatDescriptionGetMediaSubType($0) == kCMVideoCodecType_HEVC ? .hevc : .h264
        } ?? .h264
        guard let session = AVAssetExportSession(
            asset: composition,
            presetName: RecordingVideoCodecResolver.exportPreset(for: codec)
        ) else {
            throw CaptureError.saveFailed
        }
        session.audioMix = RecordingAudioMixdown.audioMix(for: composition)
        try await session.export(to: staging, as: .mp4)
        try Self.verify(staging)
        return try Self.moveIntoPlace(staging, suffix: plan.fileStemSuffix)
    }

    // MARK: Frames

    func exportCurrentFrame() {
        guard canReadFrame else { return }
        isBusy = true
        let requestedTime = pauseAtFrame()
        let outputURL = SaveService.shared.generateURL(for: .screenshot, stemSuffix: "Frame")

        Task {
            do {
                let frameCapture = try await editorInput().frame(at: requestedTime)
                _ = try ScreenshotCapture.saveImage(frameCapture.image, to: outputURL)
                seek(to: frameCapture.actualTime.seconds)
                isBusy = false
                SaveService.shared.handleSavedFile(url: outputURL, type: .screenshot)
            } catch {
                isBusy = false
                statusMessage = "Could not save the frame: \(error.localizedDescription)"
                announce(statusMessage)
            }
        }
    }

    func copyCurrentFrame() {
        guard canReadFrame else { return }
        isBusy = true
        let requestedTime = pauseAtFrame()

        Task {
            do {
                let frameCapture = try await editorInput().frame(at: requestedTime)
                seek(to: frameCapture.actualTime.seconds)
                let copied = SaveService.shared.copyImageToClipboard(NSImage(cgImage: frameCapture.image, size: .zero))
                isBusy = false
                statusMessage = copied ? "Frame copied to clipboard." : "Could not copy the frame to the clipboard."
                announce(statusMessage)
            } catch {
                isBusy = false
                statusMessage = "Could not copy the frame: \(error.localizedDescription)"
                announce(statusMessage)
            }
        }
    }

}

// MARK: - Player View (AVPlayerView wrapper)

private struct PlayerView: NSViewRepresentable {
    let player: AVPlayer

    func makeNSView(context: Context) -> AVPlayerView {
        let view = AVPlayerView()
        view.player = player
        view.controlsStyle = .none
        view.showsFullScreenToggleButton = false
        return view
    }

    func updateNSView(_ nsView: AVPlayerView, context: Context) {
        nsView.player = player
    }
}

// MARK: - Cursor modifier

private struct CursorModifier: ViewModifier {
    let cursor: NSCursor
    func body(content: Content) -> some View {
        content.onHover { inside in
            if inside { cursor.push() } else { NSCursor.pop() }
        }
    }
}

private extension View {
    func cursor(_ cursor: NSCursor) -> some View {
        modifier(CursorModifier(cursor: cursor))
    }
}
