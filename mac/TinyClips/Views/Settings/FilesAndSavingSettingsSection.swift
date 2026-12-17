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

        SettingsFormSection("After Saving", icon: "checkmark.circle") {
            SettingsToggleRow(
                title: "Show in Finder after save",
                isOn: $settings.showInFinder
            )

            SettingsToggleRow(
                title: "Show notification after save",
                isOn: $settings.showSaveNotifications,
                help: "Only controls save notifications. Does not grant system permission or change background-task notifications.",
                accessibilityHint: "Show a notification after saving a capture."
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
}
