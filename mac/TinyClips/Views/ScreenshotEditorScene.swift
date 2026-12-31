import AppKit
import Combine
import SwiftUI

struct ScreenshotEditorCommandActions {
    let close: () -> Void
    let deleteSource: (() -> Void)?
    let save: () -> Void
    let saveAs: () -> Void
    let chooseReplacement: () -> Void
    let captureReplacement: () -> Void
    let addImage: (ScreenshotImageInput) -> Void
    let isBusy: Bool
    let canReplace: Bool
    let canSave: Bool
    let revealInFinder: () -> Void
    let undo: () -> Void
    let redo: () -> Void
    let duplicateAnnotation: () -> Void
    let deleteSelectedAnnotation: () -> Void
    let clearAnnotations: () -> Void
    let applyCrop: () -> Void
    let findSensitiveText: () -> Void
    let findNameOrPhrase: () -> Void
    let showsToolOptions: Binding<Bool>
    let zoomIn: () -> Void
    let zoomOut: () -> Void
    let fitZoom: () -> Void
    let nativeSizeZoom: () -> Void
    let canUndo: Bool
    let canRedo: Bool
    let canDuplicateAnnotation: Bool
    let canDeleteSelectedAnnotation: Bool
    let hasAnnotations: Bool
    let canApplyCrop: Bool
    let canFindSensitiveText: Bool
    let isEditingText: Bool
    let canZoomIn: Bool
    let canZoomOut: Bool
}

private struct ScreenshotEditorCommandActionsKey: FocusedValueKey {
    typealias Value = ScreenshotEditorCommandActions
}

extension FocusedValues {
    var screenshotEditorCommandActions: ScreenshotEditorCommandActions? {
        get { self[ScreenshotEditorCommandActionsKey.self] }
        set { self[ScreenshotEditorCommandActionsKey.self] = newValue }
    }
}

private struct ScreenshotEditorMenuCommands: Commands {
    @FocusedValue(\.screenshotEditorCommandActions) private var focusedEditor
    @ObservedObject private var registry = ScreenshotEditorRegistry.shared
    private var editor: ScreenshotEditorCommandActions? {
        focusedEditor?.isBusy == true ? nil : focusedEditor
    }

    var body: some Commands {
        CommandGroup(replacing: .appTermination) {
            Button(L10n.text("EditorCloseWindow")) {
                if let editor {
                    editor.close()
                } else {
                    NSApp.keyWindow?.performClose(nil)
                }
            }
            .disabled(editor == nil)
            .keyboardShortcut("q", modifiers: .command)
        }

        CommandGroup(replacing: .saveItem) {
            // Replacing `.saveItem` removes SwiftUI's default Close item app-wide, and a separate
            // `before: .saveItem` group never reaches the menu, so Close has to live in this group.
            // The editor routes through its unsaved-changes prompt; other windows close normally.
            Button(L10n.text("EditorClose")) {
                if let editor {
                    editor.close()
                } else {
                    NSApp.keyWindow?.performClose(nil)
                }
            }
            .keyboardShortcut("w", modifiers: .command)

            Button(L10n.text("EditorCloseAll")) {
                registry.closeAllInteractively()
            }
            .disabled(!registry.hasOpenSessions || registry.isClosingAll)
            .keyboardShortcut("w", modifiers: [.command, .option])

            Divider()

            Menu(L10n.text("ShotImageAdd")) {
                ForEach(ScreenshotImageInput.allCases, id: \.self) { input in
                    Button(input.label, systemImage: input.symbol) { editor?.addImage(input) }
                }
            }
            .disabled(editor?.canReplace != true)

            Menu(L10n.text("EditorReplace")) {
                Button(L10n.text("EditorChooseFile")) { editor?.chooseReplacement() }
                Button(L10n.text("EditorCaptureReplacement")) { editor?.captureReplacement() }
            }
            .disabled(editor?.canReplace != true)

            Button(L10n.text("EditorSave")) {
                editor?.save()
            }
            .disabled(editor?.canSave != true)
            .keyboardShortcut("s", modifiers: .command)

            Button(L10n.text("EditorSaveAs")) {
                editor?.saveAs()
            }
            .disabled(editor?.canSave != true)
            .keyboardShortcut("s", modifiers: [.command, .shift])

            Divider()

            Button(L10n.text("EditorReveal")) {
                editor?.revealInFinder()
            }
            .disabled(editor == nil)
            .keyboardShortcut("r", modifiers: [.command, .shift])
        }

        CommandGroup(after: .saveItem) {
            Button(L10n.text("EditorDeleteMenu"), role: .destructive) {
                editor?.deleteSource?()
            }
            .disabled(editor?.deleteSource == nil)
        }

        CommandGroup(replacing: .undoRedo) {
            Button(L10n.text("EditorUndo")) {
                if editor?.isEditingText == true {
                    performTextAction("undo:")
                } else {
                    editor?.undo()
                }
            }
            .disabled(editor == nil || (editor?.isEditingText != true && editor?.canUndo != true))
            .keyboardShortcut("z", modifiers: .command)

            Button(L10n.text("EditorRedo")) {
                if editor?.isEditingText == true {
                    performTextAction("redo:")
                } else {
                    editor?.redo()
                }
            }
            .disabled(editor == nil || (editor?.isEditingText != true && editor?.canRedo != true))
            .keyboardShortcut("z", modifiers: [.command, .shift])
        }

        CommandGroup(after: .pasteboard) {
            Button(L10n.text("EditorDuplicateAnnotation")) {
                editor?.duplicateAnnotation()
            }
            .disabled(editor?.canDuplicateAnnotation != true)
            .keyboardShortcut("d", modifiers: .command)

            Button(L10n.text("EditorDeleteAnnotation"), role: .destructive) {
                editor?.deleteSelectedAnnotation()
            }
            .disabled(editor?.canDeleteSelectedAnnotation != true || editor?.isEditingText == true)

            Button(L10n.text("EditorClearMenu")) {
                editor?.clearAnnotations()
            }
            .disabled(editor?.hasAnnotations != true)

            Divider()
            Button(L10n.text("EditorFindSensitive")) { editor?.findSensitiveText() }
                .disabled(editor?.canFindSensitiveText != true)
            Button(L10n.text("EditorFindPhrase")) { editor?.findNameOrPhrase() }
                .disabled(editor?.canFindSensitiveText != true)
        }

        CommandGroup(after: .toolbar) {
            if let editor {
                Toggle(L10n.text("EditorShowOptionsMenu"), isOn: editor.showsToolOptions)
                    .keyboardShortcut("s", modifiers: [.control, .command])
            }

            Button(L10n.text("EditorApplyCrop")) {
                editor?.applyCrop()
            }
            .disabled(editor?.canApplyCrop != true)

            Divider()

            Button(L10n.text("EditorZoomInMenu")) {
                editor?.zoomIn()
            }
            .disabled(editor?.canZoomIn != true)
            .keyboardShortcut("+", modifiers: .command)

            Button(L10n.text("EditorZoomOutMenu")) {
                editor?.zoomOut()
            }
            .disabled(editor?.canZoomOut != true)
            .keyboardShortcut("-", modifiers: .command)

            Button(L10n.text("EditorFitMenu")) {
                editor?.fitZoom()
            }
            .disabled(editor == nil)
            .keyboardShortcut("0", modifiers: .command)

            Button(L10n.text("EditorActualSizeMenu")) {
                editor?.nativeSizeZoom()
            }
            .disabled(editor == nil)
        }
    }

    private func performTextAction(_ selectorName: String) {
        NSApp.sendAction(NSSelectorFromString(selectorName), to: nil, from: nil)
    }
}

struct ScreenshotEditorScene: Scene {
    let captureManager: CaptureManager

    var body: some Scene {
        WindowGroup(L10n.text("EditorTitle"), id: ScreenshotEditorRegistry.windowID, for: UUID.self) { $sessionID in
            ScreenshotEditorSceneRoot(sessionID: sessionID)
                .environmentObject(captureManager)
        }
        .defaultSize(width: 1040, height: 720)
        .commands {
            AppWindowCommands()
            ScreenshotEditorMenuCommands()
        }
    }
}

private final class ScreenshotEditorCopyResponder: NSResponder, NSMenuItemValidation {
    weak var editorWindow: NSWindow?
    weak var lifecycle: ScreenshotEditorLifecycle?

    private var canCopy: Bool {
        guard let editorWindow, NSApp.keyWindow === editorWindow, editorWindow.attachedSheet == nil else {
            return false
        }
        return lifecycle?.canCopyImage == true
    }

    @objc func copy(_ sender: Any?) {
        guard canCopy else { return }
        lifecycle?.copyImage()
    }

    func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
        menuItem.action != #selector(copy(_:)) || canCopy
    }
}

private final class ScreenshotEditorWindowObserverView: NSView {
    var onAttach: ((NSWindow) -> Void)?
    var onClose: (() -> Void)?
    var onRequestClose: (() -> Bool)?
    let copyResponder = ScreenshotEditorCopyResponder()
    private weak var responderWindow: NSWindow?
    private var closeObserver: AnyCancellable?
    private weak var closeButton: NSButton?
    private weak var previousCloseTarget: AnyObject?
    private var previousCloseAction: Selector?

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        restoreCloseButton()
        restoreResponder()
        closeObserver = nil
        guard let window else { return }
        // Keep the native pasteboard menu; text controls get copy first, then the editor image.
        copyResponder.editorWindow = window
        copyResponder.nextResponder = window.nextResponder
        window.nextResponder = copyResponder
        responderWindow = window
        if let button = window.standardWindowButton(.closeButton) {
            closeButton = button
            previousCloseTarget = button.target as AnyObject?
            previousCloseAction = button.action
            button.target = self
            button.action = #selector(requestWindowClose(_:))
        }
        closeObserver = NotificationCenter.default.publisher(for: NSWindow.willCloseNotification, object: window)
            .sink { [weak self, weak window] _ in
                MainActor.assumeIsolated {
                    self?.onClose?()
                }
                // SwiftUI's focus responder keeps a strong reference to the window from inside the
                // window's own view graph, so a closed editor never deallocates its window, view
                // model, or decoded image. Detaching the hosting view after the close breaks the cycle.
                DispatchQueue.main.async {
                    guard let window, !window.isVisible else { return }
                    window.contentView = nil
                }
            }
        DispatchQueue.main.async { [weak self, weak window] in
            guard let self, let window, self.window === window else { return }
            self.onAttach?(window)
        }
    }

    @objc private func requestWindowClose(_ sender: Any?) {
        if onRequestClose?() != true {
            window?.close()
        }
    }

    private func restoreCloseButton() {
        if let closeButton, closeButton.target === self {
            closeButton.target = previousCloseTarget
            closeButton.action = previousCloseAction
        }
        closeButton = nil
        previousCloseTarget = nil
        previousCloseAction = nil
    }

    private func restoreResponder() {
        if let responderWindow, responderWindow.nextResponder === copyResponder {
            responderWindow.nextResponder = copyResponder.nextResponder
        }
        responderWindow = nil
        copyResponder.editorWindow = nil
        copyResponder.nextResponder = nil
    }
}

private struct ScreenshotEditorWindowObserver: NSViewRepresentable {
    let sessionID: UUID

    func makeNSView(context: Context) -> ScreenshotEditorWindowObserverView {
        let view = ScreenshotEditorWindowObserverView()
        updateNSView(view, context: context)
        return view
    }

    func updateNSView(_ view: ScreenshotEditorWindowObserverView, context: Context) {
        view.copyResponder.lifecycle = ScreenshotEditorRegistry.shared.session(for: sessionID)?.lifecycle
        view.onAttach = { window in
            ScreenshotEditorRegistry.shared.windowDidAttach(window, for: sessionID)
        }
        view.onClose = {
            ScreenshotEditorRegistry.shared.windowWillClose(for: sessionID)
        }
        view.onRequestClose = {
            ScreenshotEditorRegistry.shared.requestWindowClose(for: sessionID)
        }
    }
}

private struct ScreenshotEditorSceneRoot: View {
    let sessionID: UUID?
    @Environment(\.dismissWindow) private var dismissWindow
    @State private var resolvedSession: ScreenshotEditorRegistry.Session?

    var body: some View {
        ZStack {
            if let session = resolvedSession, let sessionID {
                ScreenshotEditorView(
                    imageURL: session.imageURL,
                    initialSaveURL: session.initialSaveURL,
                    deleteSourceAfterSave: session.deleteSourceAfterSave,
                    lifecycle: session.lifecycle,
                    onSaved: session.onSaved
                ) { resultURL in
                    guard !session.lifecycle.isFinishing else { return }
                    session.lifecycle.isFinishing = true
                    session.lifecycle.completionResult = resultURL
                    // `dismissWindow` is ignored while a sheet is attached, and a confirmation dialog
                    // runs its button action before detaching, so close on the next main-loop turn.
                    DispatchQueue.main.async {
                        dismissWindow(id: ScreenshotEditorRegistry.windowID, value: sessionID)
                    }
                }
            } else {
                Color(NSColor.windowBackgroundColor)
            }
        }
        .frame(minWidth: 700, minHeight: 520)
        .background {
            if let sessionID {
                ScreenshotEditorWindowObserver(sessionID: sessionID)
                    .allowsHitTesting(false)
            }
        }
        .onAppear {
            guard let sessionID else { return }
            if let session = ScreenshotEditorRegistry.shared.session(for: sessionID) {
                resolvedSession = session
            } else {
                dismissWindow(id: ScreenshotEditorRegistry.windowID, value: sessionID)
            }
        }
    }
}

@MainActor
final class ScreenshotEditorLifecycle: ObservableObject {
    enum CloseMode: Equatable {
        case interactive
        case safeOnly
    }

    enum BlockReason: String {
        case unsavedChanges, unsavedCapture, saving, notReady, busy

        /// The user can answer a prompt to close anyway.
        var needsConfirmation: Bool {
            self == .unsavedChanges || self == .unsavedCapture
        }
    }

    enum CloseOutcome: Equatable {
        case closed
        case cancelled
        case blocked(BlockReason)
    }

    struct CloseRequest: Equatable {
        let id = UUID()
        let mode: CloseMode
    }

    @Published var isSaving = false
    @Published var lastSavedURL: URL?
    @Published var isFinishing = false
    @Published private(set) var closeRequest: CloseRequest?
    var completionResult: URL?
    weak var window: (any WindowPresentationTarget)?
    private weak var viewModel: ScreenshotEditorViewModel?
    private let deleteSourceAfterSave: Bool
    let isVideoFrame: Bool
    var frameLoadFailed = false
    private var completion: CheckedContinuation<CloseOutcome, Never>?

    init(deleteSourceAfterSave: Bool, isVideoFrame: Bool = false) {
        self.deleteSourceAfterSave = deleteSourceAfterSave
        self.isVideoFrame = isVideoFrame
    }

    func attach(_ viewModel: ScreenshotEditorViewModel) {
        self.viewModel = viewModel
    }

    var isReplacingImage: Bool { viewModel?.isReplacingImage == true }

    /// Keep capture, file and clipboard imports under the same close/reopen guard as Replace.
    func addImage(loading load: @MainActor () async throws -> CGImage?) async throws {
        guard let window, let viewModel, !isFinishing, !isSaving,
              !viewModel.isReplacingImage, viewModel.canApplyLook else { return }
        viewModel.isReplacingImage = true
        defer { viewModel.isReplacingImage = false }
        guard let pixels = try await load(), !Task.isCancelled, !isFinishing,
              self.window === window, self.viewModel === viewModel, viewModel.canApplyLook else { return }
        viewModel.placeImageAnnotation(pixels)
    }

    var canCopyImage: Bool {
        guard let viewModel else { return false }
        return !isFinishing && !viewModel.isEditingText && viewModel.canPublishImage
    }

    func copyImage() {
        viewModel?.copyToClipboard()
    }

    var blockReason: BlockReason? {
        guard let viewModel, window != nil else { return .notReady }
        if isSaving { return .saving }
        // A shape or pen stroke still being drawn is not saved and not yet counted as a change.
        if isFinishing || viewModel.isReplacingImage || window?.hasAttachedSheet == true || viewModel.currentAnnotation != nil { return .busy }
        if deleteSourceAfterSave && lastSavedURL == nil { return .unsavedCapture }
        if viewModel.hasUnsavedChanges || viewModel.isEditingText { return .unsavedChanges }
        return nil
    }

    /// Why the editor cannot close in `mode`, or nil when it can close or ask the user first.
    func blockReason(for mode: CloseMode) -> BlockReason? {
        guard let reason = blockReason else { return nil }
        return mode == .interactive && reason.needsConfirmation ? nil : reason
    }

    func requestClose(mode: CloseMode) async -> CloseOutcome {
        guard completion == nil else { return .blocked(.busy) }
        if let reason = blockReason(for: mode) {
            return .blocked(reason)
        }
        return await withCheckedContinuation { continuation in
            completion = continuation
            closeRequest = CloseRequest(mode: mode)
        }
    }

    func resolve(_ outcome: CloseOutcome) {
        let pending = completion
        completion = nil
        closeRequest = nil
        pending?.resume(returning: outcome)
    }

    func finish() {
        resolve(.closed)
        viewModel = nil
        window = nil
    }
}

@MainActor
final class ScreenshotEditorRegistry: ObservableObject {
    static let shared = ScreenshotEditorRegistry()
    static let windowID = "screenshot-editor"

    struct Session {
        let imageURL: URL
        /// `imageURL` with symlinks resolved, so one file reached by two paths is one session.
        let identity: URL
        let initialSaveURL: URL
        let deleteSourceAfterSave: Bool
        let onSaved: ((URL) -> Void)?
        let onPresentationFailure: (() -> Void)?
        let onPresentationSuccess: (() -> Void)?
        let onUnexpectedClose: (() -> Void)?
        let onComplete: (URL?) -> Void
        let lifecycle: ScreenshotEditorLifecycle
        let sourceProtection: TemporaryEditorFileProtection
    }

    @Published private var sessions: [UUID: Session] = [:]
    @Published private(set) var isClosingAll = false
    private var sessionOrder: [UUID] = []
    private var pendingOpens: [UUID] = []
    private var pendingWindowPresentations: Set<UUID> = []
    private var opener: ((UUID) -> Void)?
    private let presentWindow: @MainActor (any WindowPresentationTarget) -> Void
    private let applyActivationPolicy: @MainActor () -> Void

    init(
        presentWindow: @escaping @MainActor (any WindowPresentationTarget) -> Void = { WindowPresenter.shared.present($0) },
        applyActivationPolicy: @escaping @MainActor () -> Void = { TinyClipsActivationPolicy.applyCurrent() }
    ) {
        self.presentWindow = presentWindow
        self.applyActivationPolicy = applyActivationPolicy
    }

    var hasOpenSessions: Bool {
        !sessions.isEmpty
    }

    func focusEditor(for url: URL) -> Bool {
        let identity = url.standardizedFileURL.resolvingSymlinksInPath()
        guard let session = sessions.values.first(where: {
            $0.identity == identity && !$0.lifecycle.isFinishing
        }) else { return false }
        if !session.lifecycle.isReplacingImage, let window = session.lifecycle.window {
            presentWindow(window)
        }
        return true
    }

    func installOpener(_ opener: @escaping (UUID) -> Void) {
        self.opener = opener
        let pending = pendingOpens
        pendingOpens.removeAll()
        for id in pending {
            opener(id)
        }
    }

    @discardableResult
    func present(
        imageURL: URL,
        initialSaveURL: URL? = nil,
        deleteSourceAfterSave: Bool = false,
        isVideoFrame: Bool = false,
        onSaved: ((URL) -> Void)? = nil,
        onPresentationFailure: (() -> Void)? = nil,
        onPresentationSuccess: (() -> Void)? = nil,
        onUnexpectedClose: (() -> Void)? = nil,
        onComplete: @escaping (URL?) -> Void
    ) -> UUID {
        let identity = imageURL.standardizedFileURL.resolvingSymlinksInPath()
        if let (id, session) = sessions.first(where: { $0.value.identity == identity && !$0.value.lifecycle.isFinishing }) {
            if !session.lifecycle.isReplacingImage, let window = session.lifecycle.window {
                presentWindow(window)
            }
            return id
        }
        let id = UUID()
        sessions[id] = Session(
            imageURL: imageURL,
            identity: identity,
            initialSaveURL: initialSaveURL ?? imageURL,
            deleteSourceAfterSave: deleteSourceAfterSave,
            onSaved: onSaved,
            onPresentationFailure: onPresentationFailure,
            onPresentationSuccess: onPresentationSuccess,
            onUnexpectedClose: onUnexpectedClose,
            onComplete: onComplete,
            lifecycle: ScreenshotEditorLifecycle(deleteSourceAfterSave: deleteSourceAfterSave, isVideoFrame: isVideoFrame),
            sourceProtection: TinyClipsTemporaryFiles.protectEditorFile(imageURL)
        )
        sessionOrder.append(id)
        pendingWindowPresentations.insert(id)
        applyActivationPolicy()
        if let opener {
            opener(id)
        } else {
            pendingOpens.append(id)
        }
        if onPresentationFailure != nil {
            Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: 10_000_000_000)
                self?.failPendingPresentation(id)
            }
        }
        return id
    }

    func session(for id: UUID) -> Session? {
        sessions[id]
    }

    func windowDidAttach(_ window: any WindowPresentationTarget, for id: UUID) {
        guard sessions[id] != nil else {
            // Optional chaining on this existential cast crashes Swift 6.2.3's Release optimizer.
            if let nsWindow = window as? NSWindow {
                nsWindow.close()
            }
            return
        }
        guard pendingWindowPresentations.remove(id) != nil else { return }
        sessions[id]?.lifecycle.window = window
        sessions[id]?.onPresentationSuccess?()
        presentWindow(window)
    }

    func windowWillClose(for id: UUID) {
        guard let session = sessions[id] else { return }
        if pendingWindowPresentations.contains(id), session.onPresentationFailure != nil {
            failPendingPresentation(id)
            return
        }
        finish(
            id,
            result: session.lifecycle.completionResult,
            recoverUnexpectedClose: !session.lifecycle.isFinishing
        )
    }

    /// Routes the window's close button through the editor's close flow.
    /// Returns false when the window should close directly: SwiftUI's `dismissWindow` presses the
    /// same button once the editor has decided to close, and an unregistered window has no flow.
    @discardableResult
    func requestWindowClose(for id: UUID) -> Bool {
        guard let lifecycle = sessions[id]?.lifecycle, !lifecycle.isFinishing else { return false }
        Task { @MainActor in
            _ = await lifecycle.requestClose(mode: .interactive)
        }
        return true
    }

    func failPendingPresentation(_ id: UUID) {
        guard pendingWindowPresentations.contains(id),
              let session = sessions[id],
              let onPresentationFailure = session.onPresentationFailure else { return }
        sessions.removeValue(forKey: id)
        sessionOrder.removeAll { $0 == id }
        pendingOpens.removeAll { $0 == id }
        pendingWindowPresentations.remove(id)
        session.lifecycle.finish()
        applyActivationPolicy()
        onPresentationFailure()
        session.sourceProtection.release()
    }

    func finish(_ id: UUID, result: URL?) {
        finish(id, result: result, recoverUnexpectedClose: false)
    }

    private func finish(_ id: UUID, result: URL?, recoverUnexpectedClose: Bool) {
        guard let session = sessions.removeValue(forKey: id) else { return }
        sessionOrder.removeAll { $0 == id }
        pendingOpens.removeAll { $0 == id }
        pendingWindowPresentations.remove(id)
        if let window = session.lifecycle.window as? NSWindow {
            TinyClipsActivationPolicy.endPresentation(of: window)
        }
        if recoverUnexpectedClose, session.deleteSourceAfterSave, session.lifecycle.lastSavedURL == nil {
            session.onUnexpectedClose?()
        }
        session.lifecycle.finish()
        if session.lifecycle.frameLoadFailed, let failure = session.onPresentationFailure {
            failure()
        } else {
            session.onComplete(result)
        }
        session.sourceProtection.release()
        applyActivationPolicy()
#if APPSTORE
        guard !session.lifecycle.isVideoFrame else { return }
        DispatchQueue.main.async {
            StoreReviewPromptCoordinator.shared.editorWindowClosed()
        }
#endif
    }

    func listEditors() -> [[String: Any]] {
        sessionOrder.compactMap { id in
            guard let session = sessions[id], !session.lifecycle.isVideoFrame else { return nil }
            let reason = session.lifecycle.blockReason
            var result: [String: Any] = [
                "id": id.uuidString,
                "path": session.imageURL.path,
                "canCloseSafely": reason == nil
            ]
            if let reason { result["reason"] = reason.rawValue }
            return result
        }
    }

    func closeAll(
        mode: ScreenshotEditorLifecycle.CloseMode,
        validateAccess: () throws -> Void = { try Task.checkCancellation() }
    ) async throws -> (closed: [String], cancelled: Bool, blocked: Bool) {
        guard !isClosingAll else {
            throw AutomationError(.busy, "Screenshot editors are already being closed.")
        }
        isClosingAll = true
        defer { isClosingAll = false }
        let targets = sessionOrder
        var closed: [String] = []
        var blocked = false
        for id in targets {
            try validateAccess()
            guard let session = sessions[id] else { continue }
            if mode == .safeOnly && session.lifecycle.isVideoFrame { continue }
            if mode == .interactive, let window = session.lifecycle.window,
               session.lifecycle.blockReason?.needsConfirmation == true {
                // The prompt is attached to this window, which may be minimized or behind others.
                presentWindow(window)
            }
            switch await session.lifecycle.requestClose(mode: mode) {
            case .closed:
                closed.append(id.uuidString)
            case .cancelled:
                return (closed, true, blocked)
            case .blocked:
                blocked = true
            }
        }
        try validateAccess()
        return (closed, false, blocked)
    }

    func closeAllInteractively() {
        guard !isClosingAll else { return }
        Task {
            guard let result = try? await closeAll(mode: .interactive) else { return }
            if !result.cancelled, result.blocked {
                SaveService.shared.showError(L10n.text("EditorCloseAllBusy"))
            }
        }
    }
}
