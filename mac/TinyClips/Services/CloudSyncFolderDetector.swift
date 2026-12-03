import Darwin
import Foundation

/// A service that keeps a folder in sync with the cloud. Writing a large file into one of these
/// folders can fail when the sync client locks the file while TinyClips is still writing it.
enum CloudStorageProvider: String, CaseIterable, Sendable {
    case oneDrive
    case dropbox
    case googleDrive
    case iCloudDrive
    case box
    case other

    var displayName: String {
        switch self {
        case .oneDrive: return "OneDrive"
        case .dropbox: return "Dropbox"
        case .googleDrive: return "Google Drive"
        case .iCloudDrive: return "iCloud Drive"
        case .box: return "Box"
        case .other: return "a cloud storage service"
        }
    }
}

enum CloudSyncFolderDetector {
    /// The cloud service that syncs `path`, judged from where it is. `homeDirectory` is the
    /// user's real home folder. Matching is by whole path segment, so `~/DropboxNotes` is not
    /// Dropbox.
    static func provider(forPath path: String, homeDirectory: String) -> CloudStorageProvider? {
        let components = segments(of: path)
        let home = segments(of: homeDirectory)

        if components.count >= 2, components[0].caseInsensitiveCompare("Volumes") == .orderedSame {
            let volume = components[1].lowercased()
            if volume.hasPrefix("googledrive") || volume.hasPrefix("google drive") {
                return .googleDrive
            }
        }

        guard !home.isEmpty, components.count > home.count,
              zip(components, home).allSatisfy({ $0.caseInsensitiveCompare($1) == .orderedSame })
        else { return nil }
        let relative = Array(components[home.count...])
        let first = relative[0].lowercased()

        if first == "library", relative.count >= 2 {
            let second = relative[1].lowercased()
            if second == "mobile documents" {
                return .iCloudDrive
            }
            if second == "cloudstorage", relative.count >= 3 {
                let name = relative[2].lowercased()
                if name.hasPrefix("onedrive") { return .oneDrive }
                if name.hasPrefix("dropbox") { return .dropbox }
                if name.hasPrefix("googledrive") { return .googleDrive }
                if name.hasPrefix("box") { return .box }
                return .other
            }
            return nil
        }

        if first == "dropbox" || first.hasPrefix("dropbox (") {
            return .dropbox
        }
        if first == "google drive" || first.hasPrefix("google drive (") {
            return .googleDrive
        }
        if first == "onedrive" || first.hasPrefix("onedrive - ") || first.hasPrefix("onedrive (") {
            return .oneDrive
        }
        if first == "box" || first == "box sync" {
            return .box
        }
        return nil
    }

    /// The cloud service that syncs `url`, if any. Folders synced through iCloud Drive's
    /// Desktop & Documents option are caught by asking the file system.
    static func provider(for url: URL) -> CloudStorageProvider? {
        let home = realHomeDirectory
        let resolvedHome = URL(fileURLWithPath: home, isDirectory: true).resolvingSymlinksInPath().path
        let standardized = url.standardizedFileURL
        let resolved = standardized.resolvingSymlinksInPath()

        for path in [standardized.path, resolved.path] {
            for homePath in Set([home, resolvedHome]) {
                if let provider = provider(forPath: path, homeDirectory: homePath) {
                    return provider
                }
            }
        }

        var existing = resolved
        while !FileManager.default.fileExists(atPath: existing.path) {
            let parent = existing.deletingLastPathComponent()
            guard parent.path != existing.path, !parent.path.isEmpty else { return nil }
            existing = parent
        }
        if (try? existing.resourceValues(forKeys: [.isUbiquitousItemKey]))?.isUbiquitousItem == true {
            return .iCloudDrive
        }
        return nil
    }

    /// The user's home folder. In the App Store build `NSHomeDirectory()` is the app's
    /// container, so this asks the system for the account's home instead.
    static var realHomeDirectory: String {
        if let entry = getpwuid(getuid()), let directory = entry.pointee.pw_dir {
            return String(cString: directory)
        }
        return NSHomeDirectory()
    }

    private static func segments(of path: String) -> [String] {
        (path as NSString).standardizingPath
            .split(separator: "/", omittingEmptySubsequences: true)
            .map(String.init)
    }
}
