import AppKit

/// Warns before saving into a folder a cloud service syncs, because the sync client can lock a
/// file while TinyClips is still writing it. Only a location the user has just chosen is checked.
@MainActor
enum CloudFolderWarning {
    enum Action {
        case export
        case save

        fileprivate var noun: String {
            switch self {
            case .export: return "export"
            case .save: return "save"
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
        alert.messageText = "Save to a cloud-synced folder?"
        alert.informativeText = "This folder is synced by \(provider.displayName). Saving here isn’t recommended — syncing can lock files while TinyClips is writing and cause the \(action.noun) to fail. Choose a local folder instead."
        alert.addButton(withTitle: "Choose Another Location")
        alert.addButton(withTitle: "Save Anyway")
        alert.showsSuppressionButton = true
        alert.suppressionButton?.title = "Don’t warn me again"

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
