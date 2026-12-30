import Foundation

/// The distribution channel a build belongs to.
///
/// The release app has no channel and keeps every path and name it has always had. A nightly is
/// a side-by-side app, so everything it would otherwise share with the release app (Application
/// Support, the automation socket, the default capture folders) lives under its own name.
/// The nightly workflow writes the channel into the app's Info.plist.
struct AppChannel: Equatable {
    static let infoKey = "TinyClipsChannel"
    static let commitInfoKey = "TinyClipsCommit"
    static let nightlyValue = "nightly"

    static let current = AppChannel(infoDictionary: Bundle.main.infoDictionary)

    let isNightly: Bool
    let commit: String?

    init(infoDictionary: [String: Any]?) {
        isNightly = infoDictionary?[Self.infoKey] as? String == Self.nightlyValue
        let commit = (infoDictionary?[Self.commitInfoKey] as? String)?
            .trimmingCharacters(in: .whitespacesAndNewlines)
        self.commit = commit?.isEmpty == false ? commit : nil
    }

    var displayName: String { isNightly ? "Tiny Clips - Nightly" : "Tiny Clips" }
    var settingsWindowTitle: String { L10n.format("SettingsWindowTitle", displayName) }

    /// The folder this app uses under Application Support, Pictures and Movies.
    var folderName: String { isNightly ? "TinyClips Nightly" : "TinyClips" }

    var temporaryPrefix: String { folderName + "-" }
    static let releaseScreenshots = "TinyClips-Screenshots"
    static let nightlyScreenshots = "TinyClips Nightly-Screenshots"
    var screenshotDirectoryName: String { isNightly ? Self.nightlyScreenshots : Self.releaseScreenshots }

    var shortCommit: String? { commit.map { String($0.prefix(7)) } }
}
