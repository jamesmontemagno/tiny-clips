import SwiftUI
import os
import AppKit

// MARK: - Settings Window Manager

class SettingsWindowManager: ObservableObject {
    static let shared = SettingsWindowManager()
    struct StyleFocusRequest: Equatable {
        enum Kind: Equatable {
            case screenshot
            case studio
        }

        let id = UUID()
        let kind: Kind
        let styleID: UUID?

        init(kind: Kind = .screenshot, styleID: UUID? = nil) {
            self.kind = kind
            self.styleID = styleID
        }
    }

    @Published var styleFocusRequest: StyleFocusRequest?
    @Published var selectedTab: SettingsTab? = nil
    @Published var showQuickBugReportForm = false
    
    private init() {}
}

// MARK: - Menu Bar Content

struct MenuBarContentView: View {
    @ObservedObject var captureManager: CaptureManager
    @ObservedObject var sparkleController: SparkleController
    @ObservedObject private var settings = CaptureSettings.shared
    @ObservedObject private var recentCaptures = RecentCaptureStore.shared
    @ObservedObject private var screenshotPins = ScreenshotPins.shared
    @ObservedObject private var studioDrafts = StudioRecentDrafts.shared
    @ObservedObject private var automation = AutomationController.shared
    @ObservedObject private var screenshotEditors = ScreenshotEditorRegistry.shared
    @ObservedObject private var screenshotPreviews = ScreenshotPreviewStack.shared
    @AppStorage(StoreReviewPromptState.reviewLinkOpenedKey) private var reviewLinkOpened = false
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        if !captureManager.isRecording {
            Button {
                captureManager.takeScreenshot()
            } label: {
                Label(L10n.text("MenuTakeScreenshot"), systemImage: "camera")
            }
            .keyboardShortcut(settings.hotKeyBinding(for: .screenshot).swiftUIShortcut)
            .accessibilityHint(L10n.text("MenuScreenshotHint"))
            .disabled(captureManager.isCaptureActionBlocked(for: .screenshot))

            Button {
                captureManager.copyTextFromRegion()
            } label: {
                Label(L10n.text("MenuCopyText"), systemImage: "text.viewfinder")
            }
            .keyboardShortcut(settings.hotKeyBinding(for: .copyTextFromRegion).swiftUIShortcut)
            .accessibilityHint(L10n.text("MenuCopyTextHint"))
            .disabled(captureManager.isCaptureActionBlocked(for: nil))

            Button {
                captureManager.startVideoRecording()
            } label: {
                Label(L10n.text("MenuStartVideo"), systemImage: "video")
            }
            .keyboardShortcut(settings.hotKeyBinding(for: .recordVideo).swiftUIShortcut)
            .accessibilityHint(L10n.text("MenuVideoHint"))
            .disabled(captureManager.isCaptureActionBlocked(for: .video))

            Button {
                captureManager.startStudio()
            } label: {
                Label(L10n.text("MenuStartStudio"), systemImage: "square.stack.3d.up")
            }
            .keyboardShortcut(settings.hotKeyBinding(for: .studioRecording).swiftUIShortcut)
            .accessibilityHint(settings.studioAskHowToStart
                ? L10n.text("MenuStudioOptionsHint")
                : L10n.text("MenuStudioHint"))
            .disabled(captureManager.isCaptureActionBlocked(for: .studio))

            Button {
                captureManager.startGifRecording()
            } label: {
                Label(L10n.text("MenuStartGif"), systemImage: "photo.on.rectangle")
            }
            .keyboardShortcut(settings.hotKeyBinding(for: .recordGif).swiftUIShortcut)
            .accessibilityHint(L10n.text("MenuGifHint"))
            .disabled(captureManager.isCaptureActionBlocked(for: .gif))

            Divider()
        } else {
            Button {
                captureManager.stopRecording()
            } label: {
                Label(L10n.text("MenuStopRecording"), systemImage: "stop.circle")
            }
            .keyboardShortcut(settings.hotKeyBinding(for: .stopRecording).swiftUIShortcut)
            .accessibilityHint(L10n.text("MenuStopHint"))

            Divider()
        }

        Button {
            openWindow(id: "clips-manager")
            bringClipsManagerWindowToFront()
        } label: {
            Label(L10n.text("MenuLibrary"), systemImage: "film.stack")
        }

        folderActions

        if settings.screenshotPreviewMode != .never, !screenshotPreviews.previewIDs.isEmpty {
            Menu(L10n.text("MenuFocusPreview"), systemImage: "photo") {
                ForEach(Array(screenshotPreviews.previewIDs.enumerated()), id: \.element) { index, id in
                    Button {
                        DispatchQueue.main.async { screenshotPreviews.focus(id) }
                    } label: {
                        Text(index == 0 ? L10n.text("MenuNewestPreview") : L10n.format("MenuPreviewNumber", index + 1))
                    }
                }
            }
        }

        let recentEntries = RecentMenuEntry.merged(
            captures: Array(recentCaptures.items.prefix(RecentCaptureStore.menuDisplayLimit)),
            drafts: studioDrafts.drafts,
            limit: RecentCaptureStore.menuDisplayLimit
        )
        if !recentEntries.isEmpty {
            Button {
                DispatchQueue.main.async {
                    RecentCapturesPopoverController.shared.show(captureManager: captureManager)
                }
            } label: {
                Label(L10n.text("MenuRecent"), systemImage: "clock.arrow.circlepath")
            }
            .accessibilityHint(L10n.text("MenuRecentHint"))
        }

        if !screenshotPins.panels.isEmpty {
            Menu(L10n.text("MenuPinned"), systemImage: "pin") {
                ForEach(screenshotPins.panels, id: \.windowNumber) { panel in
                    Menu(panel.title) {
                        Button(L10n.text("MenuFocusPin")) { panel.restoreInteraction() }
                        Button(L10n.text("MenuClosePin")) { panel.close() }
                    }
                }
            }
        }

        Divider()
#if !APPSTORE
        Button {
            SettingsWindowManager.shared.selectedTab = .about
            // Open Settings first so Sparkle has a parent window for its update dialog.
            // Without a key window (which doesn't exist after the menu bar menu closes),
            // Sparkle cannot present its UI and shows "Update failed" instead.
            openWindow(id: "settings-window")
            bringSettingsWindowToFront()
            checkForUpdatesAfterSettingsWindowAppears()
        } label: {
            Label(L10n.text("MenuUpdates"), systemImage: "arrow.trianglehead.clockwise")
        }
#endif
        if !captureManager.isRecording {
            Menu(L10n.text("MenuPrecision"), systemImage: "eyedropper") {
                Button(L10n.text("MenuColor"), systemImage: "eyedropper") { captureManager.runPrecisionTool(.color) }
                    .keyboardShortcut(settings.hotKeyBinding(for: .pickScreenColor).swiftUIShortcut)
                Button(L10n.text("MenuMeasure"), systemImage: "ruler") { captureManager.runPrecisionTool(.measure) }
                Button(L10n.text("MenuBarcode"), systemImage: "qrcode.viewfinder") { captureManager.runPrecisionTool(.barcode) }
            }
            .disabled(captureManager.isCaptureActionBlocked(for: nil))
        }

        Button {
            screenshotEditors.closeAllInteractively()
        } label: {
            Label(L10n.text("MenuCloseEditors"), systemImage: "xmark.rectangle")
        }
        .disabled(!screenshotEditors.hasOpenSessions || screenshotEditors.isClosingAll)
        .accessibilityHint(L10n.text("MenuCloseEditorsHint"))

        Button {
            captureManager.showGuide()
        } label: {
            Label(L10n.text("MenuGuide"), systemImage: "book")
        }

        Button {
            SettingsWindowManager.shared.selectedTab = .about
            SettingsWindowManager.shared.showQuickBugReportForm = true
            openWindow(id: "settings-window")
            bringSettingsWindowToFront()
        } label: {
            Label(L10n.text("MenuFeedback"), systemImage: "bubble.left.and.bubble.right")
        }

#if APPSTORE
        if !reviewLinkOpened {
            Button {
                if !StoreReviewPromptState.shared.openReviewPage(using: NSWorkspace.shared.open) {
                    SaveService.shared.showError(L10n.text("MenuReviewError"))
                }
            } label: {
                Label(L10n.text("MenuRate"), systemImage: "star")
            }
        }

        Button {
            SettingsWindowManager.shared.selectedTab = .pro
            openWindow(id: "settings-window")
            bringSettingsWindowToFront()
        } label: {
            Label(L10n.text("MenuSupport"), systemImage: "heart")
        }
        .accessibilityHint(L10n.text("MenuSupportHint"))
#endif

        Button {
            PerformanceSignposts.beginSettingsOpen()
            openWindow(id: "settings-window")
            bringSettingsWindowToFront()
        } label: {
            Label(L10n.text("MenuSettings"), systemImage: "gearshape")
        }
        .keyboardShortcut(",", modifiers: .command)
        .accessibilityHint(L10n.text("MenuSettingsHint"))

        Divider()

        if automation.isEnabled {
            Label(L10n.text("MenuAgentOn"), systemImage: "terminal")
                .disabled(true)
                .accessibilityLabel(L10n.text("MenuAgentOnLabel"))

            Button {
                automation.setEnabled(false)
            } label: {
                Label(L10n.text("MenuAgentDisable"), systemImage: "xmark.circle")
            }
            .accessibilityHint(L10n.text("MenuAgentDisableHint"))
        } else {
            Button {
                if automation.setEnabled(true) {
                    SettingsWindowManager.shared.selectedTab = .agentControl
                    openWindow(id: "settings-window")
                    bringSettingsWindowToFront()
                }
            } label: {
                Label(L10n.text("MenuAgentEnable"), systemImage: "terminal")
            }
            .accessibilityHint(L10n.text("MenuAgentEnableHint"))
        }

        Divider()

        Button {
            TinyClipsAppDelegate.requestFullTermination()
        } label: {
            Label(L10n.text("MenuQuit"), systemImage: "power")
        }
        .keyboardShortcut("q", modifiers: .command)
        .onAppear {
            recentCaptures.pruneMissing()
            studioDrafts.reload()
        }
        .onChange(of: settings.recentCapturesLimit) {
            recentCaptures.refreshForDisplayLimit()
            studioDrafts.refreshForDisplayLimit()
        }
    }

    @ViewBuilder
    private var folderActions: some View {
        let types: [CaptureType] = [.screenshot, .video, .gif]
        let directories = types.map { SaveService.shared.outputDirectoryURL(for: $0) }
        Menu {
            if Set(directories.map { $0.standardizedFileURL.path }).count == 1,
               let directory = directories.first {
                Button(L10n.text("MenuSaveFolder")) { openDirectory(directory) }
            } else {
                ForEach(types, id: \.rawValue) { type in
                    let title = switch type {
                    case .screenshot: L10n.text("MenuScreenshotFolder")
                    case .video: L10n.text("MenuVideoFolder")
                    case .gif: L10n.text("MenuGifFolder")
                    }
                    Button(title) {
                        openDirectory(SaveService.shared.outputDirectoryURL(for: type))
                    }
                }
            }
            Button(L10n.text("MenuStudioFolder")) {
                #if APPSTORE
                let trustChosenFolder = true
                #else
                let trustChosenFolder = false
                #endif
                let folder = StudioProjectSaveLocation.prepare(
                    configured: settings.studioProjectFolder,
                    videoFolder: SaveService.shared.outputDirectoryURL(for: .video),
                    useDefaults: settings.useDefaultSaveDirectories,
                    trustChosenFolder: trustChosenFolder
                )
                revealDirectory(folder)
            }
        } label: {
            Label(L10n.text("MenuCaptureFolder"), systemImage: "folder")
        }
    }

    private func openDirectory(_ directory: URL) {
        do {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        } catch {
            SaveService.shared.showError(L10n.format("MenuPrepareFolderError", directory.lastPathComponent))
            return
        }
        revealDirectory(directory)
    }

    private func revealDirectory(_ directory: URL) {
        if !NSWorkspace.shared.open(directory) {
            SaveService.shared.showError(L10n.format("MenuOpenFolderError", directory.lastPathComponent))
        }
    }

    private func checkForUpdatesAfterSettingsWindowAppears() {
        // Poll until the Settings window becomes key (or a 2 s timeout elapses) so
        // Sparkle has a valid parent window for its update dialog. A menu bar app has
        // no key window after the menu closes, which causes Sparkle to show "Update
        // failed" when checkForUpdates is called immediately.
        let start = Date()
        let timeout: TimeInterval = 2.0
        func tryCheck() {
            let settingsIsKey = NSApp.keyWindow.map {
                $0.identifier?.rawValue == "settings-window" || $0.title == AppChannel.current.settingsWindowTitle
            } ?? false
            if settingsIsKey || Date().timeIntervalSince(start) >= timeout {
                sparkleController.checkForUpdates()
            } else {
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) { tryCheck() }
            }
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) { tryCheck() }
    }

    private func bringSettingsWindowToFront() {
        DispatchQueue.main.async {
            NSRunningApplication.current.activate(options: [.activateAllWindows])
            if let settingsWindow = NSApp.windows.first(where: {
                $0.identifier?.rawValue == "settings-window" || $0.title == AppChannel.current.settingsWindowTitle
            }) {
                settingsWindow.makeKeyAndOrderFront(nil)
                settingsWindow.orderFrontRegardless()
            }
        }

        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) {
            NSRunningApplication.current.activate(options: [.activateAllWindows])
            if let settingsWindow = NSApp.windows.first(where: {
                $0.identifier?.rawValue == "settings-window" || $0.title == AppChannel.current.settingsWindowTitle
            }) {
                settingsWindow.makeKeyAndOrderFront(nil)
                settingsWindow.orderFrontRegardless()
            }
        }
    }

    private func bringClipsManagerWindowToFront() {
        DispatchQueue.main.async {
            NSRunningApplication.current.activate(options: [.activateAllWindows])
            if let clipsWindow = NSApp.windows.first(where: { $0.identifier?.rawValue == "clips-manager" || $0.title == L10n.text("LibraryTitle") }) {
                clipsWindow.makeKeyAndOrderFront(nil)
                clipsWindow.orderFrontRegardless()
            }
        }

        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) {
            NSRunningApplication.current.activate(options: [.activateAllWindows])
            if let clipsWindow = NSApp.windows.first(where: { $0.identifier?.rawValue == "clips-manager" || $0.title == L10n.text("LibraryTitle") }) {
                clipsWindow.makeKeyAndOrderFront(nil)
                clipsWindow.orderFrontRegardless()
            }
        }
    }

}

// MARK: - Recent Captures Popover

struct RecentCapturePresentation: Equatable {
    let id: String
    let title: String
    let kind: String
    let date: String
    let symbol: String
    let accessibilityText: String

    init(_ entry: RecentMenuEntry) {
        let shownDate = entry.date.formatted(date: .abbreviated, time: .shortened)
        id = entry.id
        date = shownDate
        switch entry {
        case .capture(let item):
            title = item.url.lastPathComponent
            kind = switch item.type {
            case .screenshot: L10n.text("MenuScreenshot")
            case .video: L10n.text("MenuVideo")
            case .gif: L10n.text("MenuGif")
            }
            symbol = switch item.type {
            case .screenshot: "photo"
            case .video: "video"
            case .gif: "photo.stack"
            }
        case .studioDraft(let project):
            let projectName = project.name.trimmingCharacters(in: .whitespacesAndNewlines)
            title = projectName.isEmpty ? L10n.text("MenuUntitledRecording") : projectName
            kind = L10n.text("MenuStudioProject")
            symbol = "square.stack.3d.up"
        }
        accessibilityText = L10n.format("MenuRecentDescription", title, kind, shownDate)
    }
}

@MainActor
private final class RecentCapturesPopoverController: NSObject, NSWindowDelegate {
    static let shared = RecentCapturesPopoverController()

    private var panel: RecentCapturesPopoverPanel?
    private var globalMouseMonitor: Any?
    private var localKeyboardMonitor: Any?

    private override init() {
        super.init()
    }

    func show(captureManager: CaptureManager) {
        let panel = panel ?? {
            let created = RecentCapturesPopoverPanel()
            created.delegate = self
            self.panel = created
            return created
        }()
        panel.setContent(
            RecentCapturesPopoverView(
                captureManager: captureManager,
                dismiss: { [weak self] in self?.dismiss() }
            )
        )

        position(panel, near: NSEvent.mouseLocation)
        NSApp.activate(ignoringOtherApps: true)
        panel.makeKeyAndOrderFront(nil)
        panel.orderFrontRegardless()
        installDismissMonitors()
    }

    func dismiss() {
        if let globalMouseMonitor {
            NSEvent.removeMonitor(globalMouseMonitor)
            self.globalMouseMonitor = nil
        }
        if let localKeyboardMonitor {
            NSEvent.removeMonitor(localKeyboardMonitor)
            self.localKeyboardMonitor = nil
        }
        panel?.orderOut(nil)
    }

    func windowWillClose(_ notification: Notification) {
        dismiss()
    }

    func windowDidResignKey(_ notification: Notification) {
        guard NSApp.modalWindow == nil else { return }
        dismiss()
    }

    private func installDismissMonitors() {
        if globalMouseMonitor == nil {
            globalMouseMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown]) { [weak self] _ in
                Task { @MainActor in self?.dismiss() }
            }
        }
        if localKeyboardMonitor == nil {
            localKeyboardMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
                if event.keyCode == 53 {
                    self?.dismiss()
                    return nil
                }
                return event
            }
        }
    }

    private func position(_ panel: NSPanel, near point: NSPoint) {
        let screen = NSScreen.screens.first(where: { NSMouseInRect(point, $0.frame, false) }) ?? NSScreen.main
        guard let screen else { return }
        let bounds = screen.visibleFrame
        let margin: CGFloat = 12
        let size = panel.frame.size
        let x = min(max(point.x - size.width / 2, bounds.minX + margin), bounds.maxX - size.width - margin)
        let y = min(bounds.maxY - size.height - margin, max(bounds.minY + margin, point.y - size.height - 18))
        panel.setFrameOrigin(NSPoint(x: x, y: y))
    }
}

@MainActor
private final class RecentCapturesPopoverPanel: NSPanel {
    private let width: CGFloat = 568
    private let height: CGFloat = 218

    override var canBecomeKey: Bool { true }

    init() {
        super.init(
            contentRect: NSRect(x: 0, y: 0, width: width, height: height),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        isReleasedWhenClosed = false
        level = .popUpMenu
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
    }

    func setContent<Content: View>(_ content: Content) {
        let hostingView = NSHostingView(rootView: content.frame(width: width, height: height))
        hostingView.wantsLayer = true
        contentView = hostingView
    }

    override func sendEvent(_ event: NSEvent) {
        if event.type == .scrollWheel, attachedSheet == nil,
           let offset = RecentCaptureScrolling.horizontalOffset(
               deltaX: event.scrollingDeltaX, deltaY: event.scrollingDeltaY,
               precise: event.hasPreciseScrollingDeltas
           ),
           let scrollView = contentView?.hitTest(event.locationInWindow)?.enclosingScrollView {
            let clip = scrollView.contentView
            let target = clip.constrainBoundsRect(clip.bounds.offsetBy(dx: offset, dy: 0))
            clip.scroll(to: target.origin)
            scrollView.reflectScrolledClipView(clip)
            return
        }
        super.sendEvent(event)
    }

    override func cancelOperation(_ sender: Any?) {
        RecentCapturesPopoverController.shared.dismiss()
    }
}

enum RecentCaptureScrolling {
    static func horizontalOffset(deltaX: CGFloat, deltaY: CGFloat, precise: Bool) -> CGFloat? {
        // Leave horizontal gestures to AppKit. Wheel deltas are in lines, precise deltas in points.
        guard abs(deltaY) > abs(deltaX) else { return nil }
        return -deltaY * (precise ? 1 : 32)
    }
}

@MainActor
private struct RecentCapturesPopoverView: View {
    @ObservedObject private var recentCaptures = RecentCaptureStore.shared
    @ObservedObject private var studioDrafts = StudioRecentDrafts.shared
    @ObservedObject private var settings = CaptureSettings.shared
    let captureManager: CaptureManager
    let dismiss: () -> Void

    @State private var copiedEntryID: String?
    @State private var pendingDeleteEntry: RecentMenuEntry?
    @State private var deletePromptSuppressed = false
    @State private var deletePromptConfirmed = false
    @State private var hoveredEntryID: String?
    @FocusState private var focusedEntryID: String?

    private var entries: [RecentMenuEntry] {
        RecentMenuEntry.merged(
            captures: recentCaptures.items,
            drafts: studioDrafts.drafts,
            limit: settings.recentCapturesLimit
        )
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Label(L10n.text("MenuRecent"), systemImage: "clock.arrow.circlepath")
                    .font(.headline)
                Spacer()
                Text("\(entries.count)")
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
                    .accessibilityLabel(L10n.count("MenuRecentItems", entries.count))
                Button(action: dismiss) {
                    Label(L10n.text("MenuCloseRecent"), systemImage: "xmark")
                        .labelStyle(.iconOnly)
                        .frame(width: 24, height: 24)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.borderless)
                .help(L10n.text("MenuCloseRecentHelp"))
            }
            .padding(.horizontal, 2)

            ScrollView(.horizontal, showsIndicators: false) {
                LazyHStack(spacing: 12) {
                    ForEach(entries) { entry in
                        recentCard(entry)
                    }
                }
                .padding(.horizontal, 2)
                .padding(.vertical, 1)
            }
        }
        .padding(16)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 16, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: 16, style: .continuous)
                .stroke(.white.opacity(0.16))
        }
        .alert(L10n.text("MenuTrashQuestion"), isPresented: captureDeleteAlertBinding) {
            Button(L10n.text("MenuCancel"), role: .cancel) {
                pendingDeleteEntry = nil
            }
            Button(L10n.text("MenuTrash"), role: .destructive) {
                deletePromptConfirmed = true
                applyDeletePromptAnswer()
                if let pendingDeleteEntry {
                    performDelete(pendingDeleteEntry)
                }
                pendingDeleteEntry = nil
            }
        } message: {
            Text(deleteMessage)
        }
        .dialogSuppressionToggle(Text(L10n.text("MenuDontAsk")), isSuppressed: deletePromptSuppression)
        // Applied outside the suppression toggle: deleting a Studio project always asks.
        .alert(L10n.text("MenuDeleteStudioQuestion"), isPresented: studioDeleteAlertBinding) {
            Button(L10n.text("MenuCancel"), role: .cancel) {
                pendingDeleteEntry = nil
            }
            Button(L10n.text("MenuDeleteProject"), role: .destructive) {
                if let pendingDeleteEntry {
                    performDelete(pendingDeleteEntry)
                }
                pendingDeleteEntry = nil
            }
        } message: {
            Text(deleteMessage)
        }
        .onChange(of: settings.recentCapturesLimit) {
            recentCaptures.refreshForDisplayLimit()
            studioDrafts.refreshForDisplayLimit()
        }
    }

    @ViewBuilder
    private func recentCard(_ entry: RecentMenuEntry) -> some View {
        let presentation = RecentCapturePresentation(entry)
        VStack(spacing: 7) {
            ZStack(alignment: .top) {
                Button {
                    dismiss()
                    open(entry)
                } label: {
                    VStack(alignment: .leading, spacing: 5) {
                        thumbnail(entry, symbol: presentation.symbol)
                        Text(presentation.title)
                            .lineLimit(1)
                            .font(.subheadline.weight(.medium))
                            .truncationMode(.middle)
                        HStack(spacing: 5) {
                            Text(presentation.date)
                        }
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                    }
                    .frame(width: 160, alignment: .leading)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .focused($focusedEntryID, equals: entry.id)
                .help(presentation.accessibilityText)
                .accessibilityLabel(presentation.accessibilityText)
                .accessibilityHint(openHint(entry))

                HStack(spacing: 6) {
                    thumbnailActions(entry)
                }
                .padding(.top, 32)
                .frame(width: 160, alignment: .center)
                .opacity(hoveredEntryID == entry.id || focusedEntryID == entry.id ? 1 : 0)
                .allowsHitTesting(hoveredEntryID == entry.id || focusedEntryID == entry.id)
                .accessibilityHidden(hoveredEntryID != entry.id && focusedEntryID != entry.id)
                .animation(.easeOut(duration: 0.12), value: hoveredEntryID)
                .animation(.easeOut(duration: 0.12), value: focusedEntryID)
            }
            .onHover { hovering in
                hoveredEntryID = hovering ? entry.id : nil
            }
            .onAppear {
                switch entry {
                case .capture(let item):
                    recentCaptures.requestThumbnail(for: item)
                case .studioDraft(let project):
                    studioDrafts.requestThumbnail(for: project.id)
                }
            }
        }
        .padding(9)
        .frame(width: 176)
        .background(Color(nsColor: .controlBackgroundColor).opacity(0.78), in: RoundedRectangle(cornerRadius: 12))
        .overlay {
            RoundedRectangle(cornerRadius: 12)
                .stroke(Color.primary.opacity(0.08))
        }
    }

    @ViewBuilder
    private func thumbnail(_ entry: RecentMenuEntry, symbol: String) -> some View {
        let image: NSImage? = switch entry {
        case .capture(let item): recentCaptures.thumbnails[item.id]
        case .studioDraft(let project): studioDrafts.thumbnails[project.id]
        }
        ZStack(alignment: .bottomLeading) {
            if let image {
                Image(nsImage: image)
                    .resizable()
                    .scaledToFill()
            } else {
                ZStack {
                    Color.primary.opacity(0.04)
                    Image(systemName: symbol)
                        .font(.title2)
                        .foregroundStyle(.secondary)
                }
            }
            Image(systemName: symbol)
                .font(.caption.weight(.semibold))
                .padding(5)
                .foregroundStyle(.white)
                .background(.black.opacity(0.58), in: RoundedRectangle(cornerRadius: 5))
                .padding(6)

        }
        .frame(width: 160, height: 90)
        .clipShape(RoundedRectangle(cornerRadius: 8))
    }

    @ViewBuilder
    private func thumbnailActions(_ entry: RecentMenuEntry) -> some View {
        let presentation = RecentCapturePresentation(entry)
        switch entry {
        case .capture(let item):
            quickAction(copyFeedback(entry) ? "checkmark" : "doc.on.doc", L10n.format("MenuCopyItem", presentation.title),
                        copyFeedback(entry) ? L10n.text("MenuCopied") : L10n.text("MenuCopy"), entryID: entry.id) {
                copy(item, entryID: entry.id)
            }
            quickAction("pencil", L10n.format("MenuEditItem", presentation.title), L10n.text("MenuEdit"), entryID: entry.id) {
                dismiss()
                open(entry)
            }
            if item.type == .screenshot {
                quickAction("pin", L10n.format("MenuPinItem", presentation.title), L10n.text("MenuPin"), entryID: entry.id) {
                    dismiss()
                    ScreenshotPins.shared.pin(url: item.url)
                }
            }
            quickAction("folder", L10n.format("MenuRevealItem", presentation.title), L10n.text("MenuReveal"), entryID: entry.id) {
                dismiss()
                NSWorkspace.shared.activateFileViewerSelecting([item.url])
            }
            quickAction("trash", L10n.format("MenuDeleteItem", presentation.title), L10n.text("MenuDelete"), entryID: entry.id) {
                requestDelete(entry)
            }
            .tint(.red)
        case .studioDraft(let project):
            quickAction("pencil", L10n.format("MenuOpenInStudio", presentation.title), L10n.text("MenuEdit"), entryID: entry.id) {
                dismiss()
                open(entry)
            }
            quickAction("folder", L10n.format("MenuRevealItem", presentation.title), L10n.text("MenuReveal"), entryID: entry.id) {
                dismiss()
                reveal(project)
            }
            quickAction("trash", L10n.format("MenuDeleteStudioItem", presentation.title), L10n.text("MenuDelete"), entryID: entry.id) {
                requestDelete(entry)
            }
            .tint(.red)
        }
    }

    @ViewBuilder
    private func quickAction(
        _ symbol: String,
        _ accessibilityLabel: String,
        _ help: String,
        entryID: String,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.caption)
                .frame(width: 26, height: 26)
                .background(.regularMaterial, in: Circle())
                .overlay {
                    Circle().stroke(.white.opacity(0.18))
                }
        }
        .buttonStyle(.plain)
        .focused($focusedEntryID, equals: entryID)
        .help(help)
        .accessibilityLabel(accessibilityLabel)
    }

    private func openHint(_ entry: RecentMenuEntry) -> String {
        switch entry {
        case .capture(let item):
            switch item.type {
            case .screenshot: L10n.text("MenuOpenScreenshotHint")
            case .video: L10n.text("MenuOpenVideoHint")
            case .gif: L10n.text("MenuOpenGifHint")
            }
        case .studioDraft: L10n.text("MenuOpenStudioHint")
        }
    }

    private func open(_ entry: RecentMenuEntry) {
        switch entry {
        case .capture(let item):
            captureManager.openRecentCapture(item)
        case .studioDraft(let project):
            StudioWindowRegistry.shared.open(projectID: project.id)
        }
    }

    private func copy(_ item: RecentCaptureItem, entryID: String) {
        let copied: Bool
        switch item.type {
        case .screenshot:
            guard let image = ImagePixelDensity.loadImage(contentsOf: item.url) else {
                SaveService.shared.showError(L10n.text("MenuPrepareCopyError"))
                return
            }
            copied = SaveService.shared.copyImageToClipboard(image)
        case .video, .gif:
            let pasteboard = NSPasteboard.general
            pasteboard.clearContents()
            copied = pasteboard.writeObjects([item.url as NSURL])
        }
        guard copied else {
            SaveService.shared.showError(L10n.text("MenuCopyError"))
            return
        }
        copiedEntryID = entryID
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) { [entryID] in
            if copiedEntryID == entryID {
                copiedEntryID = nil
            }
        }
        AccessibilityAnnouncementService.shared.announce(L10n.format("MenuItemCopied", item.url.lastPathComponent), priority: .medium)
    }

    private func copyFeedback(_ entry: RecentMenuEntry) -> Bool {
        copiedEntryID == entry.id
    }

    private func reveal(_ project: StudioProjectSummary) {
        do {
            let directory = try StudioProjectStore.shared.paths(forID: project.id).projectDirectory
            NSWorkspace.shared.activateFileViewerSelecting([directory])
        } catch {
            SaveService.shared.showError(L10n.format("MenuRevealStudioError", error.localizedDescription))
        }
    }

    private func requestDelete(_ entry: RecentMenuEntry) {
        let isStudioProject: Bool
        switch entry {
        case .capture: isStudioProject = false
        case .studioDraft: isStudioProject = true
        }
        if ClipDeletePrompt.shouldAsk(
            confirmDelete: settings.clipsManagerConfirmDelete,
            isStudioProject: isStudioProject
        ) {
            deletePromptSuppressed = false
            deletePromptConfirmed = false
            pendingDeleteEntry = entry
        } else {
            performDelete(entry)
        }
    }

    /// "Don't ask again" turns off "Always confirm delete" only together with Move to Trash.
    /// SwiftUI may write the box before or after the button runs, so both paths call this.
    private func applyDeletePromptAnswer() {
        let outcome = ClipDeletePrompt.resolve(
            confirmed: deletePromptConfirmed,
            suppress: deletePromptSuppressed
        )
        if !outcome.confirmDelete, settings.clipsManagerConfirmDelete {
            settings.clipsManagerConfirmDelete = false
        }
    }

    private func performDelete(_ entry: RecentMenuEntry) {
        switch entry {
        case .capture(let item):
            do {
                var trashedURL: NSURL?
                try FileManager.default.trashItem(at: item.url, resultingItemURL: &trashedURL)
                recentCaptures.remove(item)
            } catch {
                SaveService.shared.showError(L10n.format("MenuTrashError", error.localizedDescription))
                return
            }
        case .studioDraft(let project):
            if StudioWindowRegistry.shared.openProjectIDs.contains(project.id) {
                SaveService.shared.showError(L10n.format("MenuStudioOpenError", RecentCapturePresentation(entry).title))
                return
            }
            do {
                try StudioProjectStore.shared.delete(id: project.id)
                studioDrafts.reload()
            } catch {
                SaveService.shared.showError(L10n.format("MenuDeleteStudioError", error.localizedDescription))
                return
            }
        }
        dismiss()
    }

    private var captureDeleteAlertBinding: Binding<Bool> {
        Binding(
            get: {
                if case .some(.capture) = pendingDeleteEntry { return true }
                return false
            },
            set: { if !$0 { pendingDeleteEntry = nil } }
        )
    }

    private var studioDeleteAlertBinding: Binding<Bool> {
        Binding(
            get: {
                if case .some(.studioDraft) = pendingDeleteEntry { return true }
                return false
            },
            set: { if !$0 { pendingDeleteEntry = nil } }
        )
    }

    private var deletePromptSuppression: Binding<Bool> {
        Binding(
            get: { deletePromptSuppressed },
            set: { isOn in
                guard isOn != deletePromptSuppressed else { return }
                deletePromptSuppressed = isOn
                applyDeletePromptAnswer()
            }
        )
    }

    private var deleteMessage: String {
        guard let pendingDeleteEntry else { return "" }
        let title = RecentCapturePresentation(pendingDeleteEntry).title
        return switch pendingDeleteEntry {
        case .capture: L10n.format("MenuTrashMessage", title)
        case .studioDraft: L10n.format("MenuDeleteStudioMessage", title)
        }
    }
}

// MARK: - Menu Bar Label

struct IdleMenuBarIcon: View {
    var body: some View {
        if AppChannel.current.isNightly {
            Image(nsImage: NSApp.applicationIconImage)
                .renderingMode(.original)
                .resizable()
                .frame(width: 18, height: 18)
                .accessibilityLabel(Text(AppChannel.current.displayName))
        } else {
            Image(systemName: "camera.viewfinder")
                .accessibilityLabel(Text(AppChannel.current.displayName))
        }
    }
}

struct MenuBarLabelView: View {
    @ObservedObject var captureManager: CaptureManager
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        Group {
            if captureManager.isRecording {
                Image(systemName: "record.circle.fill")
                    .foregroundStyle(.red)
                    .accessibilityLabel(L10n.format("MenuRecordingLabel", AppChannel.current.displayName))
            } else {
                IdleMenuBarIcon()
            }
        }
        .onAppear {
            ScreenshotEditorRegistry.shared.installOpener { sessionID in
                openWindow(id: ScreenshotEditorRegistry.windowID, value: sessionID)
            }
            AutomationWindowOpener.shared.install { windowID in
                openWindow(id: windowID)
            }
        }
    }
}

// MARK: - Performance Signposts

enum PerformanceSignposts {
    private static let signposter = OSSignposter(subsystem: Bundle.main.bundleIdentifier ?? "com.tinyclips.app", category: "Performance")
    private static let stateQueue = DispatchQueue(label: "com.tinyclips.performance-signposts")
    private static var pendingSettingsOpenState: OSSignpostIntervalState?

    static func beginSettingsOpen() {
        let state = signposter.beginInterval("SettingsOpen")
        stateQueue.sync {
            pendingSettingsOpenState = state
        }
    }

    static func endSettingsOpenIfNeeded() {
        let state: OSSignpostIntervalState? = stateQueue.sync {
            defer { pendingSettingsOpenState = nil }
            return pendingSettingsOpenState
        }

        guard let state else { return }
        signposter.endInterval("SettingsOpen", state)
    }

    static func markVideoTabOpened() {
        signposter.emitEvent("VideoSettingsTabOpened")
    }

    static func measureMicrophoneEnumeration<T>(_ operation: () -> T) -> T {
        let state = signposter.beginInterval("MicrophoneEnumeration")
        defer { signposter.endInterval("MicrophoneEnumeration", state) }
        return operation()
    }
}
