import AppKit
import SwiftUI

struct GeneralSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    @ObservedObject var launchAtLogin: LaunchAtLoginManager
    let chooseSaveDirectory: (CaptureType) -> Void
    let resetAllSettings: () -> Void
    let showInDockBinding: Binding<Bool>
    @State private var showPurgeConfirmation = false
    @State private var temporaryFilesSummary: TinyClipsTemporaryFiles.Summary?
    @State private var temporaryPurgeStatus: String?
    @State private var isLoadingTemporaryFiles = true
    @State private var notificationPermission: NotificationPermissionState?
    @State private var isRequestingNotifications = false
    #if !APPSTORE
    @State private var accessibilityGranted = PermissionManager.shared.accessibilityAccessGranted()
    #endif
    // Read here, not through `settings`, so the row follows every writer of the key.
    @AppStorage(StudioProjectSaveLocation.settingsKey) private var studioProjectFolder = ""
    @AppStorage(CaptureSettings.warnAboutCloudSyncedFoldersKey) private var warnAboutCloudSyncedFolders = true

    var body: some View {
        SettingsFormSection("Save Location", icon: "folder") {
            SettingsToggleRow(
                title: "Use default folders",
                description: "Screenshots go to Pictures/TinyClips. Videos and GIFs go to Movies/TinyClips; Studio projects start in its Studio folder.",
                isOn: useDefaultFoldersBinding,
                accessibilityHint: "Use the default folders for captures and Studio projects."
            )

            if !settings.useDefaultSaveDirectories {
                saveDirectoryRow(title: "Screenshots folder", type: .screenshot)
                saveDirectoryRow(title: "Videos folder", type: .video)
                saveDirectoryRow(title: "GIFs folder", type: .gif)
                studioProjectFolderRow
            }

            SettingsToggleRow(
                title: "Show in Finder after save",
                isOn: $settings.showInFinder
            )

            SettingsToggleRow(
                title: "Warn when saving to cloud-synced folders",
                isOn: $warnAboutCloudSyncedFolders,
                help: "When you choose a folder synced by OneDrive, Dropbox, Google Drive, iCloud Drive, or Box, TinyClips warns first. Syncing can lock files while TinyClips is writing and cause a save or export to fail.",
                accessibilityHint: "Warn before saving or exporting into a folder a cloud service syncs."
            )
        }

        SettingsFormSection(
            "File Names",
            icon: "textformat",
            footer: "Tokens: {app}, {type}, {date}, {time}, {datetime}"
        ) {
            TextField("File name template", text: $settings.fileNameTemplate)

            LabeledContent("Presets") {
                HStack(spacing: 8) {
                    Button("Classic") {
                        settings.fileNameTemplate = "TinyClips {date} at {time}"
                    }
                    Button("Type + Date") {
                        settings.fileNameTemplate = "{type} {date} at {time}"
                    }
                    Button("Date First") {
                        settings.fileNameTemplate = "{date} {time} {type}"
                    }
                }
                .controlSize(.small)
            }

            LabeledContent("Preview") {
                Text(SaveService.shared.namingPreview(for: .screenshot))
                    .lineLimit(1)
                    .truncationMode(.middle)
            }
        }

        SettingsFormSection(
            "Notifications",
            icon: "bell",
            footer: "System permission allows notifications for saved captures and background tasks, including Studio captions. macOS controls how they are delivered."
        ) {
            SettingsActionRow(
                title: "System notifications",
                description: notificationPermission?.summary ?? "Checking…"
            ) {
                if let notificationPermission {
                    if notificationPermission.canRequest {
                        Button("Enable…") {
                            isRequestingNotifications = true
                            Task {
                                defer { isRequestingNotifications = false }
                                _ = await PermissionManager.shared.requestNotificationPermission()
                                await refreshNotificationPermission()
                                if self.notificationPermission?.canRequest == true {
                                    SaveService.shared.showError("Could not request notification permission. Please try again or enable TinyClips notifications in macOS System Settings.")
                                }
                            }
                        }
                        .disabled(isRequestingNotifications)
                        .accessibilityLabel("Enable notifications")
                        .accessibilityHint("Requests macOS permission for TinyClips notifications.")
                    } else {
                        Button("Open Settings…") {
                            guard PermissionManager.shared.openNotificationSettings() else {
                                SaveService.shared.showError("Could not open macOS Notification Settings.")
                                return
                            }
                        }
                        .accessibilityLabel("Open notification settings")
                        .accessibilityHint("Opens macOS notification settings to manage TinyClips alerts.")
                    }
                }
            }

            SettingsToggleRow(
                title: "Show notification after save",
                isOn: $settings.showSaveNotifications,
                help: "Only controls save notifications. Does not grant system permission or change background-task notifications.",
                accessibilityHint: "Show a notification after saving a capture."
            )
        }
        .task {
            await refreshNotificationPermission()
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            Task { await refreshNotificationPermission() }
        }

        SettingsFormSection("Capture", icon: "camera.viewfinder") {
            Picker("When capturing a display", selection: $settings.multiMonitorCaptureMode) {
                ForEach(MultiMonitorCaptureMode.allCases, id: \.self) { mode in
                    Text(mode.label).tag(mode)
                }
            }
            .help("Choose whether TinyClips asks for a display or captures one automatically when multiple monitors are connected.")

            SettingsToggleRow(
                title: "Show region capture instructions",
                description: "Show keyboard hints, coordinates, and dimensions while selecting a region.",
                isOn: $settings.showRegionCaptureInstructions,
                help: "Turn off to hide instruction and coordinate labels. The crosshair, selection border, and magnifier remain visible."
            )

            SettingsToggleRow(
                title: "Confirm region selection after dragging",
                description: "Review a mouse-dragged region and press Return to capture it.",
                isOn: $settings.confirmRegionSelectionAfterDragging,
                help: "When off, mouse-dragged regions capture immediately. Keyboard-selected regions always wait for Return."
            )

            SettingsToggleRow(
                title: "Include TinyClips in captures",
                description: "For demos and development. TinyClips windows can appear in captures and in window selection.",
                isOn: $settings.includeTinyClipsInCapture,
                help: "For developer/demo use. When enabled, TinyClips windows can appear in screenshots, recordings, and window selection."
            )

            #if !APPSTORE
            SettingsActionRow(
                title: "Snap to areas inside apps",
                description: accessibilityGranted
                    ? "On. Press S while selecting a region to snap to panes, web content, or the whole window."
                    : "Allow Accessibility so S can snap to panes and web content, not just whole windows."
            ) {
                if !accessibilityGranted {
                    Button("Allow…") {
                        PermissionManager.shared.requestAccessibilityAccess()
                        accessibilityGranted = PermissionManager.shared.accessibilityAccessGranted()
                    }
                    .help("Opens Privacy & Security › Accessibility in System Settings, where you can switch on TinyClips. TinyClips only reads where panes are; it never controls other apps.")
                    .accessibilityLabel("Allow Accessibility for snapping inside apps")
                    .accessibilityHint("Opens macOS Accessibility settings to turn on TinyClips.")
                }
            }
            .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
                accessibilityGranted = PermissionManager.shared.accessibilityAccessGranted()
            }
            #endif
        }

        SettingsFormSection("App Behavior", icon: "macwindow") {
            SettingsToggleRow(
                title: "Launch at login",
                isOn: Binding(
                    get: { launchAtLogin.isEnabled },
                    set: { launchAtLogin.setEnabled($0) }
                )
            )
            SettingsToggleRow(
                title: "Show TinyClips in Dock",
                description: "Also adds TinyClips to the ⌘⇥ app switcher.",
                isOn: showInDockBinding,
                help: "When enabled, TinyClips appears in Command-Tab and can participate in normal app/window switching."
            )
            Stepper(value: $settings.recentCapturesLimit, in: 5...30) {
                Text("Recent captures to show (\(settings.recentCapturesLimit))")
            }
            .accessibilityLabel("Recent captures to show")
            .accessibilityValue("\(settings.recentCapturesLimit)")
            .help("Choose how many saved captures and Studio drafts appear in the menu bar’s Recent Captures popover.")
            SettingsToggleRow(
                title: "Confirm before closing editors with Esc",
                description: "Ask before Esc closes an editor with unsaved work.",
                isOn: $settings.confirmEditorEscape,
                help: "Ask before Esc closes the screenshot editor, video trimmer, or GIF trimmer. Turn off to close them right away, discarding anything unsaved."
            )
        }

        SettingsFormSection("Maintenance", icon: "wrench.and.screwdriver") {
            SettingsActionRow(title: "Temporary files", description: temporaryFilesSummaryText) {
                Button("Open Folder") {
                    NSWorkspace.shared.open(TinyClipsTemporaryFiles.directoryURL)
                }
                .help("Open the temporary folder where TinyClips processes captures.")
                .accessibilityLabel("Open TinyClips temp folder")
                .accessibilityHint("Opens the temporary folder containing TinyClips processing files in Finder.")

                Button("Purge…", role: .destructive) {
                    showPurgeConfirmation = true
                }
                .help("Delete unprotected temporary files created by TinyClips.")
                .accessibilityLabel("Purge temp files now")
                .accessibilityHint("Deletes unprotected TinyClips temporary files after confirmation.")
            }

            SettingsActionRow(title: "Reset all settings", description: "Return every setting to its default.") {
                Button("Reset…") {
                    resetAllSettings()
                }
                .accessibilityLabel("Reset all settings to defaults")
            }
        }
        .confirmationDialog(
            "Purge TinyClips temporary files?",
            isPresented: $showPurgeConfirmation,
            titleVisibility: .visible
        ) {
            Button("Purge") {
                do {
                    let report = try TinyClipsTemporaryFiles.purge(
                        avoiding: SaveService.shared.captureLibraryDirectories()
                    )
                    let removed = report.removedCount == 1 ? "file" : "files"
                    let status = "Removed \(report.removedCount) \(removed); kept \(report.protectedCount) protected."
                    temporaryPurgeStatus = status
                    AccessibilityAnnouncementService.shared.announce(status, priority: .medium)
                    Task {
                        await loadTemporaryFilesSummary()
                    }
                } catch {
                    SaveService.shared.showError("Could not purge temporary files: \(error.localizedDescription)")
                }
            }
            Button("Cancel", role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: {
            Text("This permanently deletes unprotected temporary files created by TinyClips. Open editors, screenshots kept for recovery this session, and legacy processing files in capture folders are kept. Close active recordings before continuing.")
        }
        .task {
            await loadTemporaryFilesSummary()
        }
    }

    private var useDefaultFoldersBinding: Binding<Bool> {
        Binding(
            get: { settings.useDefaultSaveDirectories },
            set: { useDefaults in
                guard useDefaults != settings.useDefaultSaveDirectories else { return }
                settings.useDefaultSaveDirectories = useDefaults
            }
        )
    }

    private func saveDirectoryRow(title: String, type: CaptureType) -> some View {
        LabeledContent {
            Button("Choose…") {
                chooseSaveDirectory(type)
            }
            .accessibilityLabel("Choose \(title.lowercased())")
        } label: {
            Text(title)
            Text(saveDirectoryPath(for: type))
                .lineLimit(1)
                .truncationMode(.middle)
        }
    }

    private func saveDirectoryPath(for type: CaptureType) -> String {
#if APPSTORE
        let path = settings.saveDirectoryDisplayPath(for: type)
        return path.isEmpty ? "No folder selected" : CaptureSettings.displayPath(for: URL(fileURLWithPath: path, isDirectory: true))
#else
        let path = settings.saveDirectoryPath(for: type)
        return path.isEmpty ? "No folder selected" : path
#endif
    }

    /// Its own setting, shown whether or not the default folders are used: its default follows
    /// the videos folder.
    private var studioProjectFolderRow: some View {
        SettingsActionRow(
            title: "Studio projects folder",
            description: studioProjectFolderDescription
        ) {
            if StudioProjectSaveLocation.isCustom(studioProjectFolder) {
                Button("Use Default") {
                    studioProjectFolder = ""
                }
                .help("Start Save Project in the Studio folder inside your video folder.")
                .accessibilityLabel("Use the default Studio projects folder")
            }
            Button("Choose…") {
                chooseStudioProjectFolder()
            }
            .help("Choose where Studio's Save Project and Save Project As start.")
            .accessibilityLabel("Choose Studio projects folder")
        }
    }

    private var studioProjectFolderDescription: String {
        let folder = StudioProjectSaveLocation.resolve(
            configured: studioProjectFolder,
            videoFolder: SaveService.shared.outputDirectoryURL(for: .video)
        )
        let suffix = StudioProjectSaveLocation.isCustom(studioProjectFolder) ? "" : " (default)"
        return "\(CaptureSettings.displayPath(for: folder))\(suffix)\nWhere Save Project and Save Project As start. A project already saved to a folder keeps saving there."
    }

    private func chooseStudioProjectFolder() {
        let panel = NSOpenPanel()
        panel.title = "Choose Studio Projects Folder"
        panel.message = "Save Project and Save Project As will start in this folder."
        panel.prompt = "Choose"
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.directoryURL = StudioProjectSaveLocation.resolve(
            configured: studioProjectFolder,
            videoFolder: SaveService.shared.outputDirectoryURL(for: .video)
        )
        guard let url = CloudFolderWarning.runPanel(panel, action: .save, checking: .chosen) else { return }
        studioProjectFolder = url.path
    }

    private var temporaryFilesSummaryText: String {
        if isLoadingTemporaryFiles {
            return "Calculating…"
        }
        guard let temporaryFilesSummary else {
            return "Could not calculate the size."
        }
        let fileLabel = temporaryFilesSummary.fileCount == 1 ? "file" : "files"
        let size = ByteCountFormatter.string(fromByteCount: temporaryFilesSummary.totalSize, countStyle: .file)
        var text = "\(temporaryFilesSummary.fileCount) \(fileLabel) using \(size)"
        if temporaryFilesSummary.protectedCount > 0 {
            text += " · \(temporaryFilesSummary.protectedCount) protected"
        }
        if let temporaryPurgeStatus {
            text += ". \(temporaryPurgeStatus)"
        }
        return text
    }

    private func loadTemporaryFilesSummary() async {
        isLoadingTemporaryFiles = true
        let directories = SaveService.shared.captureLibraryDirectories()
        temporaryFilesSummary = await Task.detached(priority: .utility) {
            try? TinyClipsTemporaryFiles.summary(avoiding: directories)
        }.value
        isLoadingTemporaryFiles = false
    }

    private func refreshNotificationPermission() async {
        notificationPermission = await PermissionManager.shared.notificationPermissionState()
    }
}

struct BrandingSettingsSection: View {
    @ObservedObject var settings: CaptureSettings

    var body: some View {
        SettingsFormSection("Branding", icon: "flag") {
            SettingsToggleRow(
                title: "Show 'Captured on Tiny Clips' overlay",
                description: "Adds a small watermark to the bottom-right corner of screenshots, recordings, and GIFs.",
                isOn: $settings.showBrandingOverlay,
                help: "Adds a 'Captured on Tiny Clips' watermark to the bottom-right corner of screenshots, recordings, and GIFs."
            )
        }
    }
}
