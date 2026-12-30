import AppKit
import Combine
import SwiftUI

/// What the Studio section of Settings lists: the projects, and which of them are open in an
/// editor. An object of its own and not state of the view, so that it hears of a change whether
/// or not a row of the section is on the screen. A form may let go of rows that are scrolled
/// out of it, and with a row goes whatever listens on it.
@MainActor
private final class StudioSettingsProjects: ObservableObject {
    private let library = StudioLibraryProjects()
    var listing: StudioProjectListing { library.listing }
    @Published private(set) var storage = StudioStorageSummary(listing: .init())

    /// The projects that are open in an editor, as of the last reload. Kept here because the
    /// registry that knows them tells nobody when they change.
    @Published private(set) var openProjectIDs: Set<String> = []

    private var changes: AnyCancellable?

    init() {
        // The draft rows and the storage figures come from the same background scan.
        library.$listing.map(StudioStorageSummary.init(listing:)).assign(to: &$storage)

        // An editor opened or closed. While it was open it may have exported its project, or
        // deleted it, and nothing else tells this list.
        changes = NotificationCenter.default.publisher(for: .studioProjectsDidChange)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in
                self?.reload()
            }
    }

    @discardableResult
    func reload() -> Task<Void, Never>? {
        openProjectIDs = StudioWindowRegistry.shared.openProjectIDs
        return library.refresh()
    }
}

extension StudioStorageSummary {
    var storageText: String {
        guard projectCount > 0 else { return L10n.text("ExtraPrefNoProjects") }
        return L10n.format("ExtraPrefProjectSize", projectCount, sizeText(totalBytes))
    }

    func limitBreakdown(sizeCapBytes: Int64) -> String? {
        guard projectCount > 0, sizeCapBytes > 0 else { return nil }
        return L10n.format("ExtraPrefBreakdown", sizeText(countedBytes), sizeText(excludedBytes))
    }

    func nothingRemovedText(sizeCapBytes: Int64) -> String {
        guard sizeCapBytes > 0, totalBytes > sizeCapBytes else { return L10n.text("ExtraPrefNothing") }
        if countedBytes <= sizeCapBytes {
            return L10n.text("ExtraPrefProtected")
        }
        return L10n.text("ExtraPrefKept")
    }
}

private func sizeText(_ bytes: Int64) -> String {
    // Use the same 1,024-based units as StudioCleanupOptions.
    bytes == 0 ? "0 B" : ByteCountFormatter.string(fromByteCount: bytes, countStyle: .binary)
}

/// Settings for Tiny Clips Studio: project storage and drafts without an available exported video.
struct StudioSettingsSection: View {
    @ObservedObject var settings: CaptureSettings

    @StateObject private var studioProjects = StudioSettingsProjects()
    @State private var isCleaningUp = false
    @State private var cleanUpResult: String?
    @State private var savingRecordingIDs: Set<String> = []
    @State private var savedRecordingNote: SavedRecordingNote?

    /// What the last save of a screen recording said, and the draft it said it about. It is
    /// shown while that draft is in the list, and not after the draft has gone.
    private struct SavedRecordingNote {
        let projectID: String
        let text: String
    }

    /// One row of the drafts list, including edits to a video kept elsewhere.
    private struct DraftRow: Identifiable {
        let id: String
        let name: String

        /// When it was recorded and how much room it takes.
        let detail: String

        /// Why it is in the list although it is not a draft like the others, or nil.
        let note: String?
        let canOpen: Bool
        let canSaveRecording: Bool

        /// Added to the delete confirmation for a take or a project that has takes.
        var deletionNote: String? = nil
        /// What VoiceOver calls the row in the names of its buttons. Two recordings can have one
        /// name, and every project that cannot be read has the same one, so the date is in it.
        var spokenName: String { "\(name), \(detail)" }
    }

    /// Why a project whose video was exported is listed with the drafts again. A file of another
    /// size under the video's name counts as gone too. On the App Store build the app sees only
    /// the folders it was given, so a video in a folder that is no longer the chosen one looks
    /// the same as one that is gone.
    private static var exportMissingNote: String {
        #if APPSTORE
        return L10n.text("ExtraPrefMissingStore")
        #else
        return L10n.text("ExtraPrefMissing")
        #endif
    }

    private static let dateFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateStyle = .medium
        formatter.timeStyle = .short
        return formatter
    }()

    var body: some View {
        SettingsFormSection(
            L10n.text("ExtraPrefRecording"),
            searchID: "ExtraPrefRecording",
            icon: "square.stack.3d.up",
            footer: L10n.text("ExtraPrefRecordingFooter")
        ) {
            SettingsToggleRow(
                title: L10n.text("ExtraPrefAskStudio"),
                searchID: "ExtraPrefAskStudio",
                isOn: $settings.studioAskHowToStart,
                help: L10n.text("ExtraPrefAskStudioHelp")
            )
            .task { studioProjects.reload() }
        }

        SettingsFormSection(
            L10n.text("ExtraPrefProjects"),
            searchID: "ExtraPrefProjects",
            icon: "folder",
            footer: L10n.text("ExtraPrefProjectsFooter")
        ) {
            SettingsActionRow(
                title: L10n.text("ExtraPrefOpenProject"),
                searchID: "ExtraPrefOpenProject",
                description: L10n.text("ExtraPrefOpenProjectDetail")
            ) {
                Button(L10n.text("StudioOpenProject")) {
                    StudioWindowRegistry.shared.chooseProjectFileToOpen()
                }
                .help(L10n.text("ExtraPrefOpenProjectHelp"))
            }

            SettingsToggleRow(
                title: L10n.text("ExtraPrefShowProject"),
                searchID: "ExtraPrefShowProject",
                isOn: $settings.studioRevealAfterFirstSave
            )
        }

        SettingsFormSection(
            L10n.text("ExtraPrefStorage"),
            searchID: "ExtraPrefStorage",
            icon: "internaldrive",
            footer: L10n.text("ExtraPrefStorageFooter")
        ) {
            Picker(L10n.text("ExtraPrefRetention"), selection: $settings.studioSourceRetentionDays) {
                ForEach([7, 14, 30, 90], id: \.self) { days in
                    Text(L10n.format("ExtraPrefDays", days)).tag(days)
                }
                Text(L10n.text("ExtraPrefUntilDelete")).tag(0)
            }
            .help(L10n.text("ExtraPrefRetentionHelp"))
            .settingsSearchAnchor("ExtraPrefRetention")

            Picker(L10n.text("ExtraPrefLimit"), selection: $settings.studioStorageCapGigabytes) {
                ForEach([5, 10, 20, 50], id: \.self) { gigabytes in
                    Text(L10n.format("ExtraPrefGB", gigabytes)).tag(gigabytes)
                }
                Text(L10n.text("ExtraPrefNoLimit")).tag(0)
            }
            .help(L10n.text("ExtraPrefLimitHelp"))
            .settingsSearchAnchor("ExtraPrefLimit")

            LabeledContent {
                Text(studioProjects.storage.storageText)
            } label: {
                Text(L10n.text("ExtraPrefStorageUsed"))
                if let detail = studioProjects.storage.limitBreakdown(sizeCapBytes: settings.studioCleanupOptions.sizeCapBytes) {
                    Text(detail)
                }
            }
            .settingsSearchAnchor("ExtraPrefStorageUsed")

            SettingsActionRow(
                title: L10n.text("ExtraPrefClean"),
                searchID: "ExtraPrefClean",
                description: cleanUpResult ?? L10n.text("ExtraPrefCleanDetail")
            ) {
                Button(isCleaningUp ? L10n.text("ExtraPrefCleaning") : L10n.text("ExtraPrefCleanNow")) {
                    cleanUpNow()
                }
                .disabled(isCleaningUp)
                .help(L10n.text("ExtraPrefCleanHelp"))
            }
        }

        let rows = draftRows
        if !rows.isEmpty {
            SettingsFormSection(L10n.text("ExtraPrefDrafts"), searchID: "ExtraPrefDrafts", icon: "doc.on.doc", footer: savedRecordingNoteText(in: rows)) {
                ForEach(rows) { row in
                    draftRow(row)
                }
            }
        }
    }

    /// What the last save of a screen recording said, while its draft is still in the list.
    private func savedRecordingNoteText(in rows: [DraftRow]) -> String? {
        guard let note = savedRecordingNote, rows.contains(where: { $0.id == note.projectID }) else {
            return nil
        }
        return note.text
    }

    private func draftRow(_ row: DraftRow) -> some View {
        let isOpen = studioProjects.openProjectIDs.contains(row.id)
        let isSaving = savingRecordingIDs.contains(row.id)

        return HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 2) {
                Text(row.name)
                    .lineLimit(1)
                    .truncationMode(.middle)
                Text(row.detail)
                    .settingsDescription()
                if let note = row.note {
                    Text(note)
                        .settingsDescription()
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .accessibilityElement(children: .combine)

            Spacer()

            if row.canSaveRecording {
                Button {
                    saveRecording(row)
                } label: {
                    Image(systemName: "square.and.arrow.down")
                }
                .disabled(isSaving)
                .accessibilityLabel(L10n.format("ExtraPrefSaveDraftLabel", row.spokenName))
                .help(L10n.text("ExtraPrefSaveDraftHelp"))
            }

            if row.canOpen {
                Button(L10n.text("StudioOpen")) {
                    StudioWindowRegistry.shared.open(projectID: row.id)
                }
                .accessibilityLabel(L10n.format("MenuOpenInStudio", row.spokenName))
            }

            Button(L10n.text("LibraryDeleteAction"), role: .destructive) {
                confirmDelete(row)
            }
            .disabled(isOpen)
            .accessibilityLabel(L10n.format("MenuDeleteItem", row.spokenName))
            .help(isOpen ? L10n.text("ExtraPrefCloseDraft") : L10n.text("ExtraPrefDeleteDraftHelp"))
        }
    }

    // MARK: - Values

    /// Projects without an available export, newest first: the ones that were kept without
    /// exporting, the ones whose exported video is gone, and after them the ones Studio cannot
    /// read.
    private var draftRows: [DraftRow] {
        let drafts = studioProjects.listing.summaries
            .filter { $0.isDraftOrLostItsExport }
            .sorted { $0.createdAt > $1.createdAt }
            .map { project in
                DraftRow(
                    id: project.id,
                    name: displayName(project),
                    detail: detailText(createdAt: project.createdAt, bytes: project.sizeOnDisk),
                    note: Self.draftNote(for: project),
                    canOpen: true,
                    canSaveRecording: project.sourceExists && !project.isFlat && !project.isPlanOnly,
                    deletionNote: project.takeDeletionNote
                )
            }
        let unreadable = studioProjects.listing.unreadable
            .map { project in
                DraftRow(
                    id: project.id,
                    name: L10n.text("ExtraPrefUnreadable"),
                    detail: detailText(createdAt: project.createdAt, bytes: project.sizeOnDisk),
                    note: L10n.text("ExtraPrefUnreadableDetail"),
                    canOpen: false,
                    canSaveRecording: project.hasScreenRecording
                )
            }
        return drafts + unreadable
    }

    private static func draftNote(for project: StudioProjectSummary) -> String? {
        let notes = [
            project.exportMissing ? exportMissingNote : nil,
            project.takeOf.map { L10n.format("ExtraPrefRecordedFor", $0.libraryName) },
            project.isPlanOnly ? L10n.text("ExtraPrefPlanOnly") : nil,
        ].compactMap { $0 }
        return notes.isEmpty ? nil : notes.joined(separator: " ")
    }

    private func displayName(_ project: StudioProjectSummary) -> String {
        let name = project.name.trimmingCharacters(in: .whitespacesAndNewlines)
        return name.isEmpty ? L10n.text("MenuUntitledRecording") : name
    }

    private func detailText(createdAt: Date, bytes: Int64) -> String {
        "\(Self.dateFormatter.string(from: createdAt)), \(sizeText(bytes))"
    }

    // MARK: - Actions

    private func cleanUpNow() {
        isCleaningUp = true
        cleanUpResult = nil
        let sizeCapBytes = settings.studioCleanupOptions.sizeCapBytes
        StudioMaintenance.cleanUp { removed in
            Task {
                await studioProjects.reload()?.value
                isCleaningUp = false
                guard let removed else { return }
                let result = removed == 0
                    ? studioProjects.storage.nothingRemovedText(sizeCapBytes: sizeCapBytes)
                    : L10n.format("ExtraPrefRemoved", removed)
                cleanUpResult = result
                // The line appears beside a button that already has the focus, where VoiceOver
                // would not come by it.
                AccessibilityAnnouncementService.shared.announce(result, priority: .medium)
            }
        }
    }

    private func saveRecording(_ row: DraftRow) {
        guard !savingRecordingIDs.contains(row.id) else { return }
        savingRecordingIDs.insert(row.id)
        let id = row.id
        Task {
            do {
                // The saved video is announced the way every saved video is. With the settings
                // as they come that shows nothing on the screen, so it is said here as well.
                let url = try await StudioMaintenance.saveScreenRecording(projectID: id)
                savedRecordingNote = SavedRecordingNote(projectID: id, text: L10n.format("ExtraPrefSavedAs", url.lastPathComponent))
            } catch {
                savedRecordingNote = nil
                SaveService.shared.showError(L10n.format("ExtraPrefSaveFailed", error.studioDisplayMessage))
            }
            savingRecordingIDs.remove(id)
        }
    }

    /// Asks before a draft is deleted. An alert of the app's own and not a dialog hung on a row
    /// of this form, so that it does not depend on which rows are on the screen.
    private func confirmDelete(_ row: DraftRow) {
        guard !isOpenInStudio(row) else { return }

        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = L10n.text("ExtraPrefDeleteDraft")
        alert.informativeText = L10n.format("ExtraPrefDeleteWarning", row.name)
            + (row.deletionNote.map { " " + $0 } ?? "")
        // Use standard button contrast; destructive styling can hide Delete in dark mode.
        // Cancel comes first so Return never deletes a recording.
        let cancelButton = alert.addButton(withTitle: L10n.text("GeneralCancel"))
        alert.addButton(withTitle: L10n.text("LibraryDelete"))
        // With Keyboard Navigation switched on, Space presses the button that has the focus.
        // That is to be Cancel. The alert is laid out here, so that what is set after it is
        // what the alert opens with.
        alert.layout()
        alert.window.initialFirstResponder = cancelButton
        guard alert.runModal() == .alertSecondButtonReturn else { return }
        delete(row)
    }

    /// Says so when a draft is open in an editor, where it cannot be deleted from here.
    private func isOpenInStudio(_ row: DraftRow) -> Bool {
        guard StudioWindowRegistry.shared.openProjectIDs.contains(row.id) else { return false }
        SaveService.shared.showError(L10n.format("ExtraPrefDraftOpen", row.name))
        return true
    }

    private func delete(_ draft: DraftRow) {
        guard !isOpenInStudio(draft) else { return }
        do {
            try StudioProjectStore.shared.delete(id: draft.id)
        } catch {
            SaveService.shared.showError(L10n.format("ExtraPrefDeleteFailed", error.studioDisplayMessage))
        }
        studioProjects.reload()
    }
}
