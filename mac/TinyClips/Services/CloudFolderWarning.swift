import AppKit

/// Warns before saving into a folder a cloud service syncs, because the sync client can lock a
/// file while TinyClips is still writing it. Only a location the user has just chosen is checked.
@MainActor
enum CloudFolderWarning {
    enum Action {
        case export
        case save

        fileprivate func warning(provider: String) -> String {
            switch self {
            case .export: return L10n.format("SyncFolderExport", provider)
            case .save: return L10n.format("SyncFolderSave", provider)
            }
        }
    }

    enum Decision: Equatable {
        case proceed
        case chooseAgain
    }

    /// Which folder a panel's chosen URL is checked against.
    enum CheckedFolder {
        /// The folder the chosen file or new folder goes in.
        case parent
        /// The chosen folder itself.
        case chosen
    }

    /// Asks before saving into `directory` when a cloud service syncs it. Returns `.proceed`
    /// right away when the warning is off or the folder is not synced.
    static func confirm(directory: URL, action: Action) -> Decision {
        guard CaptureSettings.shared.warnAboutCloudSyncedFolders,
              let provider = CloudSyncFolderDetector.provider(for: directory)
        else { return .proceed }

        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = L10n.text("SyncFolderQuestion")
        alert.informativeText = action.warning(provider: provider.displayName)
        alert.addButton(withTitle: L10n.text("SyncFolderChoose"))
        alert.addButton(withTitle: L10n.text("SyncFolderProceed"))
        alert.showsSuppressionButton = true
        alert.suppressionButton?.title = L10n.text("SyncFolderSuppress")

        let response = alert.runModal()
        if alert.suppressionButton?.state == .on {
            CaptureSettings.shared.warnAboutCloudSyncedFolders = false
        }
        return response == .alertSecondButtonReturn ? .proceed : .chooseAgain
    }

    /// Runs `panel` until the user picks a location they accept or cancels. Returns the chosen
    /// URL, or nil when the panel was cancelled.
    static func runPanel(_ panel: NSSavePanel, action: Action, checking folder: CheckedFolder = .parent) -> URL? {
        while true {
            guard panel.runModal() == .OK, let url = panel.url else { return nil }
            let directory = folder == .parent ? url.deletingLastPathComponent() : url
            if confirm(directory: directory, action: action) == .proceed {
                return url
            }
        }
    }
}
