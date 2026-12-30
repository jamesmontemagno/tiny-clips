import SwiftUI
import AppKit
import AVFoundation
import Combine

enum SettingsTab: String, CaseIterable {
    case general = "General"
    case shortcuts = "Keyboard Shortcuts"

    case captureBehavior = "Capture Behavior"
    case screenshot = "Screenshot"
    case video = "Video"
    case gif = "GIF"

    case studio = "Studio"
    case styles = "Styles"
    case teleprompter = "Teleprompter"
    case mouseClicks = "Mouse Clicks"

    case filesAndSaving = "Files & Saving"
    case analytics = "Capture Stats"

    case agentControl = "Agent Control"
    case pro = "Support"
    case about = "About"

    var displayTitle: String {
        switch self {
        case .general: L10n.text("NavGeneral")
        case .shortcuts: L10n.text("NavShortcuts")
        case .captureBehavior: L10n.text("NavBehavior")
        case .screenshot: L10n.text("NavScreenshot")
        case .video: L10n.text("NavVideo")
        case .gif, .studio: rawValue
        case .styles: L10n.text("NavStyles")
        case .teleprompter: L10n.text("NavTeleprompter")
        case .mouseClicks: L10n.text("NavMouse")
        case .filesAndSaving: L10n.text("NavSaving")
        case .analytics: L10n.text("NavStats")
        case .agentControl: L10n.text("NavAgent")
        case .pro: L10n.text("NavSupport")
        case .about: L10n.text("NavAbout")
        }
    }

    var headingBefore: String? {
        switch self {
        case .captureBehavior: L10n.text("NavCapture")
        case .studio: L10n.text("NavEditing")
        case .filesAndSaving: L10n.text("NavActivity")
        default: nil
        }
    }

    var icon: String {
        switch self {
        case .general: return "gearshape"
        case .captureBehavior: return "camera.viewfinder"
        case .filesAndSaving: return "folder"
        case .analytics: return "chart.bar.xaxis"
        case .screenshot: return "camera"
        case .styles: return "paintpalette"
        case .video: return "video"
        case .studio: return "square.stack.3d.up"
        case .teleprompter: return "text.alignleft"
        case .gif: return "photo.on.rectangle"
        case .mouseClicks: return "cursorarrow.rays"
        case .shortcuts: return "command"
        case .agentControl: return "terminal"
        case .pro: return "star"
        case .about: return "info.circle"
        }
    }

    static var displayCases: [SettingsTab] {
#if APPSTORE
        return allCases
#else
        return allCases.filter { $0 != .pro }
#endif
    }
}

struct SettingsView: View {
    @ObservedObject var captureManager: CaptureManager
    @ObservedObject private var settings = CaptureSettings.shared
    @ObservedObject private var captureAnalytics = CaptureAnalyticsStore.shared
    @ObservedObject private var sparkleController = SparkleController.shared
    @ObservedObject private var launchAtLogin = LaunchAtLoginManager.shared
    @ObservedObject private var settingsWindowManager = SettingsWindowManager.shared
#if APPSTORE
    @ObservedObject private var storeService = StoreService.shared
#endif
    @Environment(\.openWindow) private var openWindow
    @State private var selectedTab: SettingsTab? = .general
    @State private var splitVisibility: NavigationSplitViewVisibility = .all
    @State private var showDisableDockWarning = false
    @State private var showQuickBugReportForm = false
    @State private var availableMicrophones: [MicrophoneDeviceOption] = []
    @State private var availableWebcams: [WebcamDeviceOption] = []
    @State private var searchText = ""
    @State private var selectedSearchResult: SettingsSearchEntry.ID?
    @State private var pendingSearchTarget: SettingsSearchEntry?
    @State private var searchHighlight: String?
    @State private var searchRevealGroup: String?
    @FocusState private var isSearchFocused: Bool

    private var searchResults: [SettingsSearchResult] {
        SettingsSearchCatalog.shared.search(searchText)
    }

    private var isSearching: Bool {
        !searchText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    private var settingsForm: some View {
        Form {
            switch selectedTab ?? .general {
            case .general:
                GeneralSettingsSection(
                    settings: settings,
                    launchAtLogin: launchAtLogin,
                    resetAllSettings: resetAllSettings,
                    showInDockBinding: showInDockBinding
                )
            case .captureBehavior:
                CaptureBehaviorSettingsSection(settings: settings)
            case .filesAndSaving:
                FilesAndSavingSettingsSection(settings: settings, chooseSaveDirectory: chooseSaveDirectory)
            case .analytics:
                AnalyticsSettingsSection(store: captureAnalytics)
            case .screenshot:
                ScreenshotSettingsSection(settings: settings)
            case .styles:
                StylesSettingsSection()
            case .video:
                VideoSettingsSection(
                    settings: settings,
                    availableMicrophones: availableMicrophones,
                    availableWebcams: availableWebcams,
                    selectedTab: $selectedTab
                )
            case .studio:
                // Its switch is always there. The rest shows once Studio is switched on.
                StudioSettingsSection(settings: settings)
            case .teleprompter:
                TeleprompterSettingsSection(settings: settings)
            case .gif:
                GifSettingsSection(
                    settings: settings,
                    selectedTab: $selectedTab,
                    gifMouseClickToggleBinding: gifMouseClickToggleBinding
                )
            case .mouseClicks:
                MouseClicksSettingsSection(settings: settings)
            case .shortcuts:
                ShortcutsSettingsSection(settings: settings, captureManager: captureManager)
            case .agentControl:
                AgentControlSettingsSection()
            case .pro:
#if APPSTORE
                ProSettingsSection()
#endif
            case .about:
                AboutSettingsSection(
                    sparkleController: sparkleController,
                    reportIssueURL: reportIssueURL,
                    onFileBug: { showQuickBugReportForm = true },
                    appVersion: appVersion,
                    appBuild: appBuild
                )
            }
        }
        .formStyle(.grouped)
        .environment(\.settingsSearchHighlight, searchHighlight)
        .environment(\.settingsSearchRevealGroup, searchRevealGroup)
    }

    private static let searchPrompt = L10n.text("SearchSettings")
    private static let maximumSidebarWidth: CGFloat = 260
    private static let minimumSidebarWidth: CGFloat = {
        // Allow for the native search field insets and the sidebar's icons and selected row weight.
        let searchFont = NSFont.systemFont(ofSize: NSFont.systemFontSize)
        let rowFont = NSFont.systemFont(ofSize: NSFont.systemFontSize, weight: .semibold)
        let searchWidth = searchPrompt.size(withAttributes: [.font: searchFont]).width + 60
        let rowWidth = SettingsTab.displayCases.reduce(CGFloat.zero) { width, tab in
            max(width, tab.displayTitle.size(withAttributes: [.font: rowFont]).width + 74)
        }
        return min(maximumSidebarWidth, ceil(max(208, searchWidth, rowWidth)))
    }()

    private var tabList: some View {
        List(selection: $selectedTab) {
            // Reserve the tab ID for the selectable row, not its preceding heading or divider.
            ForEach(SettingsTab.displayCases, id: \.rawValue) { tab in
                // Sidebar Sections get disclosure controls. Keep every page one click away.
                if let heading = tab.headingBefore {
                    Text(heading)
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.primary.opacity(0.65))
                        .padding(.top, 8)
                        .accessibilityAddTraits(.isHeader)
                        .selectionDisabled()
                } else if tab == .agentControl {
                    Divider()
                        .accessibilityHidden(true)
                        .selectionDisabled()
                }
                Label(tab.displayTitle, systemImage: tab.icon)
                    .tag(tab as SettingsTab?)
                    .id(tab)
            }
        }
    }

    private var searchResultsList: some View {
        let results = searchResults
        return List(selection: $selectedSearchResult) {
            if let first = results.first, first.isClosestMatch {
                Section {
                    searchResultRows(results)
                } header: {
                    Text(L10n.text("SearchClosest"))
                }
            } else {
                searchResultRows(results)
            }
        }
        .overlay {
            if results.isEmpty {
                ContentUnavailableView.search(text: searchText)
            }
        }
        .onChange(of: selectedSearchResult) { _, id in
            guard let id, let entry = results.first(where: { $0.entry.id == id })?.entry else { return }
            openSearchResult(entry)
        }
    }

    private func searchResultRows(_ results: [SettingsSearchResult]) -> some View {
        ForEach(results, id: \.entry.id) { result in
            Label {
                VStack(alignment: .leading, spacing: 1) {
                    Text(result.entry.title)
                        .lineLimit(1)
                    Text(result.entry.location)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            } icon: {
                Image(systemName: result.entry.iconName)
            }
            .tag(result.entry.id as SettingsSearchEntry.ID?)
            .accessibilityElement(children: .combine)
            .help(result.entry.detail ?? result.entry.location)
        }
    }

    /// Goes to a search result: its tab, then its group and row, which is highlighted briefly.
    /// The result stays selected, so the arrow keys move through the list.
    private func openSearchResult(_ entry: SettingsSearchEntry) {
        switch entry.destination {
        case .clipsLibrary:
            ClipsLibrarySettingsReveal.shared.show()
        case .tab(let tab):
            searchRevealGroup = entry.groupAnchor
            selectedTab = tab
            pendingSearchTarget = entry
        }
    }

    private func scrollToSearchTarget(_ entry: SettingsSearchEntry, proxy: ScrollViewProxy) {
        // Wait a turn so a newly selected tab, or a group just opened, has its rows.
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) {
            pendingSearchTarget = nil
            searchRevealGroup = nil
            guard let group = entry.groupAnchor else { return }
            withAnimation(.easeInOut(duration: 0.25)) {
                proxy.scrollTo(SettingsSearchAnchor.group(group), anchor: .top)
                if entry.anchorsRow {
                    proxy.scrollTo(SettingsSearchAnchor.row(group: group, title: entry.rowAnchor), anchor: .center)
                }
            }
            guard entry.anchorsRow else { return }
            let anchor = SettingsSearchAnchor.row(group: group, title: entry.rowAnchor)
            searchHighlight = anchor
            AccessibilityAnnouncementService.shared.announce("\(entry.title), \(entry.location)", priority: .medium)
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.6) {
                if searchHighlight == anchor {
                    searchHighlight = nil
                }
            }
        }
    }

    var body: some View {
        NavigationSplitView(columnVisibility: $splitVisibility) {
            Group {
                if isSearching {
                    searchResultsList
                } else {
                    ScrollViewReader { proxy in
                        tabList
                            .onChange(of: selectedTab, initial: true) { _, tab in
                                guard let tab else { return }
                                // After search, the list's insets are applied on the next turn.
                                DispatchQueue.main.async { proxy.scrollTo(tab) }
                            }
                    }
                }
            }
            .listStyle(.sidebar)
            .frame(minWidth: Self.minimumSidebarWidth)
            .navigationSplitViewColumnWidth(
                min: Self.minimumSidebarWidth, ideal: max(220, Self.minimumSidebarWidth), max: Self.maximumSidebarWidth
            )
            .searchable(text: $searchText, placement: .sidebar, prompt: Text(Self.searchPrompt))
            .searchFocused($isSearchFocused)
            .onChange(of: searchText) { _, _ in selectedSearchResult = nil }
            .background {
                // ⌘F moves to the search field, as in other Mac apps.
                Button(Self.searchPrompt) { isSearchFocused = true }
                    .keyboardShortcut("f", modifiers: .command)
                    .opacity(0)
                    .accessibilityHidden(true)
            }
        } detail: {
            ScrollViewReader { proxy in
                settingsForm
                    .onChange(of: pendingSearchTarget) { _, entry in
                        guard let entry else { return }
                        scrollToSearchTarget(entry, proxy: proxy)
                    }
                    .onChange(of: settingsWindowManager.styleFocusRequest, initial: true) { _, request in
                        guard let request else { return }
                        selectedTab = .styles
                        let target = switch request.kind {
                        case .screenshot: ScreenshotStyleSettings.focusTarget(for: request)
                        case .studio: StudioStyleSettings.focusTarget(for: request)
                        }
                        DispatchQueue.main.async {
                            proxy.scrollTo(target, anchor: .center)
                        }
                    }
            }
        }
        .navigationSplitViewStyle(.balanced)
        // The split view, not the sidebar list, receives Return from the search field.
        .onSubmit(of: .search) {
            guard let first = searchResults.first else { return }
            if selectedSearchResult == first.entry.id {
                openSearchResult(first.entry)
            } else {
                selectedSearchResult = first.entry.id
            }
        }
        .frame(
            minWidth: 820,
            idealWidth: 860,
            minHeight: 580,
            idealHeight: 720
        )
        .sheet(isPresented: $showQuickBugReportForm) {
            QuickBugReportFormView(context: quickBugReportContext) { type, title, description in
                let url = QuickBugReportURLBuilder.makeURL(
                    type: type,
                    title: title,
                    description: description,
                    context: quickBugReportContext
                )
                NSWorkspace.shared.open(url)
            }
        }
        .alert(L10n.text("GeneralHideQuestion"), isPresented: $showDisableDockWarning) {
            Button(L10n.text("GeneralCancel"), role: .cancel) {}
                .keyboardShortcut(.defaultAction)
                .help(L10n.text("GeneralKeepDock"))
            Button(L10n.text("GeneralHideDock")) {
                settings.showInDock = false
                applyDockVisibility(false)
                reopenSettingsWindow()
            }
            .help(L10n.text("GeneralHideHelp"))
        } message: {
            Text(L10n.text("GeneralHideWarning"))
        }
        .background(UserWindowPresentationObserver())
        .onAppear {
            PerformanceSignposts.endSettingsOpenIfNeeded()
            refreshCaptureDevicesIfNeeded()
        }
        .onChange(of: settingsWindowManager.selectedTab, initial: true) { _, requestedTab in
            guard let requestedTab else { return }
            searchText = ""
            selectedTab = requestedTab
            settingsWindowManager.selectedTab = nil
        }
        .onReceive(settingsWindowManager.$showQuickBugReportForm.filter { $0 }) { _ in
            showQuickBugReportForm = true
            settingsWindowManager.showQuickBugReportForm = false
        }
        .onChange(of: selectedTab) { _, newTab in
            if newTab == .video {
                PerformanceSignposts.markVideoTabOpened()
            }
            refreshCaptureDevicesIfNeeded()
        }
        .onReceive(NotificationCenter.default.publisher(for: AVCaptureDevice.wasConnectedNotification)) { _ in
            refreshCaptureDevicesIfNeeded()
        }
        .onReceive(NotificationCenter.default.publisher(for: AVCaptureDevice.wasDisconnectedNotification)) { _ in
            refreshCaptureDevicesIfNeeded()
        }
    }

    // MARK: - Helpers

    private func chooseSaveDirectory(for captureType: CaptureType) {
        DispatchQueue.main.async {
            let panel = NSOpenPanel()
            panel.canChooseFiles = false
            panel.canChooseDirectories = true
            panel.allowsMultipleSelection = false
            panel.canCreateDirectories = true
#if APPSTORE
            panel.directoryURL = captureType == .screenshot
                ? FileManager.default.urls(for: .picturesDirectory, in: .userDomainMask).first
                : FileManager.default.urls(for: .moviesDirectory, in: .userDomainMask).first
#endif
            guard let url = CloudFolderWarning.runPanel(panel, action: .save, checking: .chosen) else { return }
#if APPSTORE
            do {
                let bookmark = try url.bookmarkData(options: [.withSecurityScope], includingResourceValuesForKeys: nil, relativeTo: nil)
                settings.setSaveDirectoryBookmark(bookmark, displayPath: url.path, for: captureType)
                SaveService.shared.invalidateSaveDirectoryBookmark(for: captureType)
            } catch {
                SaveService.shared.showError(L10n.format("SettingsFolderError", error.localizedDescription))
            }
#else
            switch captureType {
            case .screenshot:
                settings.screenshotSaveDirectory = url.path
            case .video:
                settings.videoSaveDirectory = url.path
            case .gif:
                settings.gifSaveDirectory = url.path
            }
#endif
        }
    }

    private func resetAllSettings() {
        DispatchQueue.main.async {
            let alert = NSAlert()
            alert.messageText = L10n.text("GeneralResetQuestion")
            alert.informativeText = L10n.text("GeneralResetMessage")
            alert.alertStyle = .warning
            alert.addButton(withTitle: L10n.text("GeneralReset"))
            alert.addButton(withTitle: L10n.text("GeneralCancel"))

            guard alert.runModal() == .alertFirstButtonReturn else { return }
            let hotKeyResetError = captureManager.resetCaptureHotKeysToDefaults()
            settings.resetToDefaults(preservingHotKeys: true)
            if launchAtLogin.isEnabled { launchAtLogin.setEnabled(false) }
            sparkleController.resetPreferencesToDefaults()
            applyDockVisibility(settings.showInDock)

            if let hotKeyResetError {
                SaveService.shared.showError(hotKeyResetError)
            }
        }
    }

    private func applyDockVisibility(_ showInDock: Bool) {
        TinyClipsActivationPolicy.applyCurrent()
        if showInDock {
            NSRunningApplication.current.activate(options: [.activateAllWindows])
        }
    }

    private var showInDockBinding: Binding<Bool> {
        Binding(
            get: { settings.showInDock },
            set: { isEnabled in
                if isEnabled {
                    settings.showInDock = true
                    applyDockVisibility(true)
                } else {
                    showDisableDockWarning = true
                }
            }
        )
    }

    private func reopenSettingsWindow() {
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) {
            openWindow(id: "settings-window")
            NSRunningApplication.current.activate(options: [.activateAllWindows])
        }
    }

    private var appVersion: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "Unknown"
    }

    private var appBuild: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "Unknown"
    }

    private var distributionChannel: String {
#if APPSTORE
        return "Mac App Store"
#else
        return "Direct Download"
#endif
    }

    private var reportIssueURL: URL {
        var components = URLComponents(string: "https://github.com/jamesmontemagno/tiny-clips/issues/new")!
        components.queryItems = [
            URLQueryItem(name: "template", value: "bug_report.yml"),
            URLQueryItem(name: "labels", value: "bug"),
            URLQueryItem(name: "title", value: "[Bug]: "),
            URLQueryItem(name: "version", value: appVersion),
            URLQueryItem(name: "build", value: appBuild),
            URLQueryItem(name: "distribution", value: distributionChannel),
            URLQueryItem(name: "macos", value: ProcessInfo.processInfo.operatingSystemVersionString)
        ]
        return components.url!
    }

    private var quickBugReportContext: QuickBugReportContext {
        .current
    }

    private func refreshCaptureDevices() {
        availableMicrophones = PerformanceSignposts.measureMicrophoneEnumeration {
            MicrophoneDeviceCatalog.availableOptions()
        }
        availableWebcams = WebcamDeviceCatalog.availableOptions()
        if !settings.selectedMicrophoneID.isEmpty,
           !availableMicrophones.contains(where: { $0.id == settings.selectedMicrophoneID }) {
            settings.selectedMicrophoneID = ""
        }
        if !settings.selectedWebcamID.isEmpty, !availableWebcams.contains(where: { $0.id == settings.selectedWebcamID }) {
            settings.selectedWebcamID = ""
        }
    }

    private func refreshCaptureDevicesIfNeeded() {
        guard selectedTab == .video else { return }
        refreshCaptureDevices()
    }

    private var gifMouseClickToggleBinding: Binding<Bool> {
        Binding(
            get: { settings.shouldShowMouseClickVisuals(for: .gif) },
            set: { settings.setShowMouseClickVisuals($0, for: .gif) }
        )
    }
}
