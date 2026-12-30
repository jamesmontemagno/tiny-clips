import AppKit
import SwiftUI

struct FilesAndSavingSettingsSection: View {
    @ObservedObject var settings: CaptureSettings
    let chooseSaveDirectory: (CaptureType) -> Void
    @State private var showPurgeConfirmation = false
    @State private var temporaryFilesSummary: TinyClipsTemporaryFiles.Summary?
    @State private var temporaryPurgeStatus: String?
    @State private var isLoadingTemporaryFiles = true
    // Read here, not through `settings`, so the row follows every writer of the key.
    @AppStorage(StudioProjectSaveLocation.settingsKey) private var studioProjectFolder = ""
    @AppStorage(CaptureSettings.warnAboutCloudSyncedFoldersKey) private var warnAboutCloudSyncedFolders = true

    var body: some View {
        SettingsFormSection(L10n.text("ExtraPrefSaveLocation"), searchID: "ExtraPrefSaveLocation", icon: "folder") {
            SettingsToggleRow(
                title: L10n.text("ExtraPrefDefaultFolders"),
                searchID: "ExtraPrefDefaultFolders",
                description: L10n.text("ExtraPrefDefaultFoldersDetail"),
                isOn: useDefaultFoldersBinding,
                accessibilityHint: L10n.text("ExtraPrefDefaultFoldersHint")
            )

            if !settings.useDefaultSaveDirectories {
                saveDirectoryRow(title: L10n.text("ExtraPrefScreenshotsFolder"), label: L10n.text("ExtraPrefChooseScreenshots"), type: .screenshot)
                    .settingsSearchAnchor("ExtraPrefScreenshotsFolder")
                saveDirectoryRow(title: L10n.text("ExtraPrefVideosFolder"), label: L10n.text("ExtraPrefChooseVideos"), type: .video)
                    .settingsSearchAnchor("ExtraPrefVideosFolder")
                saveDirectoryRow(title: L10n.text("ExtraPrefGifsFolder"), label: L10n.text("ExtraPrefChooseGifs"), type: .gif)
                    .settingsSearchAnchor("ExtraPrefGifsFolder")
                studioProjectFolderRow
            }

            SettingsToggleRow(
                title: L10n.text("ExtraPrefCloud"),
                searchID: "ExtraPrefCloud",
                isOn: $warnAboutCloudSyncedFolders,
                help: L10n.text("ExtraPrefCloudHelp"),
                accessibilityHint: L10n.text("ExtraPrefCloudHint")
            )
        }

        SettingsFormSection(
            L10n.text("ExtraPrefFileNames"),
            searchID: "ExtraPrefFileNames",
            icon: "textformat",
            footer: L10n.text("ExtraPrefTokens")
        ) {
            TextField(L10n.text("ExtraPrefTemplate"), text: $settings.fileNameTemplate)
                .settingsSearchAnchor("ExtraPrefTemplate")

            LabeledContent(L10n.text("ExtraPrefPresets")) {
                HStack(spacing: 8) {
                    Button(L10n.text("ExtraPrefClassic")) {
                        settings.fileNameTemplate = "TinyClips {date} at {time}"
                    }
                    Button(L10n.text("ExtraPrefTypeDate")) {
                        settings.fileNameTemplate = "{type} {date} at {time}"
                    }
                    Button(L10n.text("ExtraPrefDateFirst")) {
                        settings.fileNameTemplate = "{date} {time} {type}"
                    }
                }
                .controlSize(.small)
            }
            .settingsSearchAnchor("ExtraPrefPresets")

            LabeledContent(L10n.text("ExtraPrefPreview")) {
                Text(SaveService.shared.namingPreview(for: .screenshot))
                    .lineLimit(1)
                    .truncationMode(.middle)
            }
            .settingsSearchAnchor("ExtraPrefPreview")
        }

        SettingsFormSection(L10n.text("ExtraPrefAfterSave"), searchID: "ExtraPrefAfterSave", icon: "checkmark.circle") {
            SettingsToggleRow(
                title: L10n.text("ExtraPrefFinder"),
                searchID: "ExtraPrefFinder",
                isOn: $settings.showInFinder
            )

            SettingsToggleRow(
                title: L10n.text("ExtraPrefSaveNotice"),
                searchID: "ExtraPrefSaveNotice",
                isOn: $settings.showSaveNotifications,
                help: L10n.text("ExtraPrefSaveNoticeHelp"),
                accessibilityHint: L10n.text("ExtraPrefSaveNoticeHint")
            )
        }

        SettingsFormSection(L10n.text("ExtraPrefMaintenance"), searchID: "ExtraPrefMaintenance", icon: "wrench.and.screwdriver") {
            SettingsActionRow(title: L10n.text("ExtraPrefTemp"), searchID: "ExtraPrefTemp", description: temporaryFilesSummaryText) {
                Button(L10n.text("ExtraPrefOpenFolder")) {
                    NSWorkspace.shared.open(TinyClipsTemporaryFiles.directoryURL)
                }
                .help(L10n.text("ExtraPrefTempHelp"))
                .accessibilityLabel(L10n.text("ExtraPrefTempLabel"))
                .accessibilityHint(L10n.text("ExtraPrefTempHint"))

                Button(L10n.text("ExtraPrefPurgeButton"), role: .destructive) {
                    showPurgeConfirmation = true
                }
                .help(L10n.text("ExtraPrefPurgeHelp"))
                .accessibilityLabel(L10n.text("ExtraPrefPurgeLabel"))
                .accessibilityHint(L10n.text("ExtraPrefPurgeHint"))
            }
        }
        .confirmationDialog(
            L10n.text("ExtraPrefPurgeTitle"),
            isPresented: $showPurgeConfirmation,
            titleVisibility: .visible
        ) {
            Button(L10n.text("ExtraPrefPurge")) {
                do {
                    let report = try TinyClipsTemporaryFiles.purge(
                        avoiding: SaveService.shared.captureLibraryDirectories()
                    )
                    let status = L10n.format("ExtraPrefPurged", report.removedCount, report.protectedCount)
                    temporaryPurgeStatus = status
                    AccessibilityAnnouncementService.shared.announce(status, priority: .medium)
                    Task {
                        await loadTemporaryFilesSummary()
                    }
                } catch {
                    SaveService.shared.showError(L10n.format("ExtraPrefPurgeError", error.localizedDescription))
                }
            }
            Button(L10n.text("GeneralCancel"), role: .cancel) {}
                .keyboardShortcut(.defaultAction)
        } message: {
            Text(L10n.text("ExtraPrefPurgeDetail"))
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

    private func saveDirectoryRow(title: String, label: String, type: CaptureType) -> some View {
        LabeledContent {
            Button(L10n.text("ExtraPrefChooseButton")) {
                chooseSaveDirectory(type)
            }
            .accessibilityLabel(label)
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
        return path.isEmpty ? L10n.text("ExtraPrefNoFolder") : CaptureSettings.displayPath(for: URL(fileURLWithPath: path, isDirectory: true))
#else
        let path = settings.saveDirectoryPath(for: type)
        return path.isEmpty ? L10n.text("ExtraPrefNoFolder") : path
#endif
    }

    private var studioProjectFolderRow: some View {
        SettingsActionRow(
            title: L10n.text("ExtraPrefProjectsFolder"),
            searchID: "ExtraPrefProjectsFolder",
            description: studioProjectFolderDescription
        ) {
            if StudioProjectSaveLocation.isCustom(studioProjectFolder) {
                Button(L10n.text("ExtraPrefUseDefault")) {
                    studioProjectFolder = ""
                }
                .help(L10n.text("ExtraPrefProjectsDefaultHelp"))
                .accessibilityLabel(L10n.text("ExtraPrefProjectsDefaultLabel"))
            }
            Button(L10n.text("ExtraPrefChooseButton")) {
                chooseStudioProjectFolder()
            }
            .help(L10n.text("ExtraPrefProjectsChooseHelp"))
            .accessibilityLabel(L10n.text("ExtraPrefChooseProjects"))
        }
    }

    private var studioProjectFolderDescription: String {
        let folder = StudioProjectSaveLocation.resolve(
            configured: studioProjectFolder,
            videoFolder: SaveService.shared.outputDirectoryURL(for: .video)
        )
        let path = CaptureSettings.displayPath(for: folder)
        let display = StudioProjectSaveLocation.isCustom(studioProjectFolder) ? path : L10n.format("ExtraPrefDefaultPath", path)
        return display + "\n" + L10n.text("ExtraPrefProjectsDetail")
    }

    private func chooseStudioProjectFolder() {
        let panel = NSOpenPanel()
        panel.title = L10n.text("ExtraPrefChooseProjects")
        panel.message = L10n.text("ExtraPrefProjectsPrompt")
        panel.prompt = L10n.text("ExtraPrefChoose")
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
            return L10n.text("ExtraPrefCalculating")
        }
        guard let temporaryFilesSummary else {
            return L10n.text("ExtraPrefSizeError")
        }
        let size = ByteCountFormatter.string(fromByteCount: temporaryFilesSummary.totalSize, countStyle: .file)
        var text = temporaryFilesSummary.protectedCount > 0
            ? L10n.format("ExtraPrefProtectedSize", temporaryFilesSummary.fileCount, size, temporaryFilesSummary.protectedCount)
            : L10n.format("ExtraPrefFileSize", temporaryFilesSummary.fileCount, size)
        if let temporaryPurgeStatus {
            text += "\n" + temporaryPurgeStatus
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
}
