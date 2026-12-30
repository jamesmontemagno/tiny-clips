import AppKit
import AVFoundation
import Combine
import UniformTypeIdentifiers
import UserNotifications

struct RecentCaptureItem: Identifiable, Codable {
    let path: String
    let type: CaptureType
    let capturedAt: Date

    var id: String { path }
    var url: URL { URL(fileURLWithPath: path) }

    private enum CodingKeys: String, CodingKey {
        case path
        case type
        case capturedAt
    }

    init(path: String, type: CaptureType, capturedAt: Date = Date()) {
        self.path = path
        self.type = type
        self.capturedAt = capturedAt
    }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        path = try values.decode(String.self, forKey: .path)
        capturedAt = try values.decode(Date.self, forKey: .capturedAt)
        let rawType = try values.decode(String.self, forKey: .type)
        guard let decodedType = CaptureType(rawValue: rawType) else {
            throw DecodingError.dataCorruptedError(forKey: .type, in: values, debugDescription: "Unknown capture type")
        }
        type = decodedType
    }

    func encode(to encoder: Encoder) throws {
        var values = encoder.container(keyedBy: CodingKeys.self)
        try values.encode(path, forKey: .path)
        try values.encode(type.rawValue, forKey: .type)
        try values.encode(capturedAt, forKey: .capturedAt)
    }
}

@MainActor
final class RecentCaptureStore: ObservableObject {
    static let shared = RecentCaptureStore()

    /// Retained history supports the maximum configurable display size.
    private static let maximumStoredCount = 30
    /// The popover displays this many mixed captures and Studio drafts.
    static var menuDisplayLimit: Int { CaptureSettings.shared.recentCapturesLimit }

    @Published private(set) var items: [RecentCaptureItem] = []
    @Published private(set) var thumbnails: [String: NSImage] = [:]

    private let defaultsKey = "recentCapturesV1"
    private var pendingThumbnailIDs: Set<String> = []

    private init() {
        if let data = UserDefaults.standard.data(forKey: defaultsKey),
           let decoded = try? JSONDecoder().decode([RecentCaptureItem].self, from: data) {
            items = Array(decoded.prefix(Self.maximumStoredCount))
        }
        pruneMissing()
    }

    func record(url: URL, type: CaptureType) {
        guard (try? url.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) == true else {
            return
        }
        let path = url.standardizedFileURL.path
        items.removeAll { $0.path == path }
        items.insert(RecentCaptureItem(path: path, type: type), at: 0)
        items = Array(items.filter { FileManager.default.fileExists(atPath: $0.path) }.prefix(Self.maximumStoredCount))
        thumbnails.removeValue(forKey: path)
        pendingThumbnailIDs.remove(path)
        pruneThumbnails()
        persist()
    }

    func remove(_ item: RecentCaptureItem) {
        items.removeAll { $0.path == item.path }
        pruneThumbnails()
        persist()
    }

    func remove(url: URL) {
        let path = url.standardizedFileURL.path
        items.removeAll { URL(fileURLWithPath: $0.path).standardizedFileURL.path == path }
        pruneThumbnails()
        persist()
    }

    func pruneMissing() {
        let existing = items.filter { FileManager.default.fileExists(atPath: $0.path) }
        guard existing.count != items.count else { return }
        items = existing
        pruneThumbnails()
        persist()
    }

    private func persist() {
        if let data = try? JSONEncoder().encode(items) {
            UserDefaults.standard.set(data, forKey: defaultsKey)
        }
    }

    func refreshForDisplayLimit() {
        pruneThumbnails()
    }

    // MARK: - Thumbnails

    /// Requests a thumbnail when a card becomes visible. Repeated appearances share one decode.
    func requestThumbnail(for item: RecentCaptureItem) {
        guard thumbnails[item.id] == nil, pendingThumbnailIDs.insert(item.id).inserted else { return }
        let url = item.url
        let type = item.type
        let itemID = item.id
        let capturedAt = item.capturedAt
        Task.detached(priority: .utility) { [weak self] in
            let image = await Self.generateThumbnail(url: url, type: type)
            await MainActor.run { [weak self] in
                guard let self else { return }
                self.pendingThumbnailIDs.remove(itemID)
                guard let image,
                      self.items.prefix(Self.menuDisplayLimit).contains(where: {
                          $0.id == itemID && $0.type == type && $0.capturedAt == capturedAt
                      }) else {
                    return
                }
                self.thumbnails[itemID] = image
            }
        }
    }

    /// Keeps thumbnails only for entries the popover can currently display.
    private func pruneThumbnails() {
        let visibleIDs = Set(items.prefix(Self.menuDisplayLimit).map(\.id))
        thumbnails = thumbnails.filter { visibleIDs.contains($0.key) }
        pendingThumbnailIDs = pendingThumbnailIDs.intersection(visibleIDs)
    }

    nonisolated private static func generateThumbnail(url: URL, type: CaptureType) async -> NSImage? {
        switch type {
        case .screenshot, .gif:
            return NSImage(contentsOf: url)
        case .video:
            let asset = AVURLAsset(url: url)
            let generator = AVAssetImageGenerator(asset: asset)
            generator.appliesPreferredTrackTransform = true
            generator.maximumSize = CGSize(width: 96, height: 54)
            let time = CMTime(seconds: 0, preferredTimescale: 600)
            let cgImage = await withCheckedContinuation { (continuation: CheckedContinuation<CGImage?, Never>) in
                generator.generateCGImageAsynchronously(for: time) { image, _, _ in
                    continuation.resume(returning: image)
                }
            }
            guard let cgImage else {
                return nil
            }
            return NSImage(cgImage: cgImage, size: NSSize(width: cgImage.width, height: cgImage.height))
        }
    }
}

// MARK: - Recent Captures Menu

/// One line of the Recent Captures menu: a capture that was saved as a file, or a Studio
/// project that holds a recording no file has yet.
enum RecentMenuEntry: Identifiable {
    case capture(RecentCaptureItem)
    case studioDraft(StudioProjectSummary)

    var id: String {
        switch self {
        case .capture(let item): return "capture:\(item.id)"
        case .studioDraft(let project): return "studio:\(project.id)"
        }
    }

    /// When it was saved, or when the project was last worked on.
    var date: Date {
        switch self {
        case .capture(let item): return item.capturedAt
        case .studioDraft(let project): return project.lastUsedAt
        }
    }

    /// The menu's lines, the newest first. At the same instant a saved capture comes before a
    /// project, and otherwise each kind keeps the order it came in.
    static func merged(
        captures: [RecentCaptureItem],
        drafts: [StudioProjectSummary],
        limit: Int
    ) -> [RecentMenuEntry] {
        let all = captures.map(RecentMenuEntry.capture) + drafts.map(RecentMenuEntry.studioDraft)
        let sorted = all.enumerated().sorted { first, second in
            if first.element.date != second.element.date {
                return first.element.date > second.element.date
            }
            return first.offset < second.offset
        }
        return sorted.prefix(max(0, limit)).map(\.element)
    }
}

/// The Studio projects the Recent Captures menu lists, and a small picture of each. Read again
/// when an editor opens or closes, and when the menu is about to show.
@MainActor
final class StudioRecentDrafts: ObservableObject {
    static let shared = StudioRecentDrafts()

    @Published private(set) var drafts: [StudioProjectSummary] = []
    @Published private(set) var thumbnails: [String: NSImage] = [:]

    private var changes: AnyCancellable?
    private var isLoading = false
    private var needsReload = false
    private var pendingThumbnailIDs: Set<String> = []

    private init() {
        changes = NotificationCenter.default.publisher(for: .studioProjectsDidChange)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in
                self?.reload()
            }
        reload()
    }

    /// Reads the projects off the main thread: sizing each one reads the disk.
    func reload() {
        guard !TinyClipsRuntime.isRunningUnitTests else {
            if !drafts.isEmpty { drafts = [] }
            if !thumbnails.isEmpty { thumbnails = [:] }
            return
        }
        guard !isLoading else {
            needsReload = true
            return
        }
        isLoading = true
        Task { [weak self] in
            let loaded = await Task.detached(priority: .utility) {
                let store = StudioProjectStore.shared
                let drafts = StudioProjectSummary.menuDrafts(from: (try? store.listSummaries()) ?? [])
                    .sorted { $0.lastUsedAt > $1.lastUsedAt }
                return drafts
            }.value
            guard let self else { return }
            self.drafts = loaded
            self.refreshForDisplayLimit()
            self.isLoading = false
            if self.needsReload {
                self.needsReload = false
                self.reload()
            }
        }
    }

    func refreshForDisplayLimit() {
        let visibleIDs = Set(drafts.prefix(RecentCaptureStore.menuDisplayLimit).map(\.id))
        thumbnails = thumbnails.filter { visibleIDs.contains($0.key) }
        pendingThumbnailIDs = pendingThumbnailIDs.intersection(visibleIDs)
    }

    /// Requests a project poster only when its Recent card is visible.
    func requestThumbnail(for projectID: String) {
        guard thumbnails[projectID] == nil, pendingThumbnailIDs.insert(projectID).inserted else { return }
        Task.detached(priority: .utility) { [weak self] in
            let poster = try? StudioProjectStore.shared.paths(forID: projectID).posterURL
            let image = poster.flatMap(NSImage.init(contentsOf:))
            await MainActor.run { [weak self] in
                guard let self else { return }
                self.pendingThumbnailIDs.remove(projectID)
                guard let image,
                      self.drafts.prefix(RecentCaptureStore.menuDisplayLimit).contains(where: {
                          $0.id == projectID
                      }) else {
                    return
                }
                self.thumbnails[projectID] = image
            }
        }
    }
}

@MainActor
final class AccessibilityAnnouncementService {
    static let shared = AccessibilityAnnouncementService()

    private init() {}

    func announceCaptureStart(for type: CaptureType, countdownCompleted: Bool) {
        let message: String

        switch type {
        case .screenshot:
            message = countdownCompleted ? L10n.text("NoticeCountdownScreenshot") : L10n.text("NoticeTakingScreenshot")
        case .video:
            message = countdownCompleted ? L10n.text("NoticeCountdownVideo") : L10n.text("NoticeStartingVideo")
        case .gif:
            message = countdownCompleted ? L10n.text("NoticeCountdownGIF") : L10n.text("NoticeStartingGIF")
        }

        announce(message, priority: .high)
    }

    func announceRecordingStopped(for type: CaptureType) {
        let message = switch type {
        case .screenshot: L10n.text("NoticeScreenshotStopped")
        case .video: L10n.text("NoticeVideoStopped")
        case .gif: L10n.text("NoticeGIFStopped")
        }
        announce(message, priority: .high)
    }

    func announceSaveSuccess(for type: CaptureType, url: URL) {
        let message = switch type {
        case .screenshot: L10n.format("NoticeScreenshotSavedAs", url.lastPathComponent)
        case .video: L10n.format("NoticeVideoSavedAs", url.lastPathComponent)
        case .gif: L10n.format("NoticeGIFSavedAs", url.lastPathComponent)
        }
        announce(message, priority: .medium)
    }

    func announceError(_ message: String) {
        announce(L10n.format("NoticeErrorAnnouncement", message), priority: .high)
    }

    func announce(_ message: String, priority: NSAccessibilityPriorityLevel) {
        let userInfo: [NSAccessibility.NotificationUserInfoKey: Any] = [
            .announcement: message,
            .priority: priority.rawValue
        ]

        NSAccessibility.post(
            element: announcementElement(),
            notification: .announcementRequested,
            userInfo: userInfo
        )
    }

    private func announcementElement() -> Any {
        if let window = NSApp.mainWindow ?? NSApp.keyWindow ?? NSApp.windows.first {
            return window
        }
        return NSApp as Any
    }
}

private final class WeakSaveService: @unchecked Sendable {
    // The weak reference is only dereferenced on the main actor.
    weak var value: SaveService?

    init(_ value: SaveService) {
        self.value = value
    }
}

enum SavedCaptureNotification {
    enum Action: Equatable {
        case reveal(URL)
        case copy(URL, CaptureType)
        case saveAs(URL)
        case share(URL)
        case unavailable
    }

    private static let urlKey = "savedFileURL"
    private static let typeKey = "captureType"
    private static let modifiedKey = "savedFileModified"
    private static let copyID = "copySavedCapture"
    private static let saveAsID = "saveCaptureAs"
    private static let shareID = "shareSavedCapture"

    static let category = UNNotificationCategory(
        identifier: "savedCapture",
        actions: [
            UNNotificationAction(identifier: copyID, title: L10n.text("NoticeCopy"), options: .authenticationRequired),
            UNNotificationAction(identifier: saveAsID, title: L10n.text("NoticeSaveAsMac"), options: .foreground),
            UNNotificationAction(identifier: shareID, title: L10n.text("NoticeShare"), options: .foreground)
        ],
        intentIdentifiers: [],
        options: []
    )

    static func content(type: CaptureType, url: URL, detail: String? = nil) -> UNNotificationContent {
        let content = UNMutableNotificationContent()
        content.title = switch type {
        case .screenshot: L10n.text("NoticeScreenshotSaved")
        case .video: L10n.text("NoticeVideoSaved")
        case .gif: L10n.text("NoticeGIFSaved")
        }
        content.body = detail.map { "\(url.lastPathComponent)\n\($0)" } ?? url.lastPathComponent
        content.sound = .default
        content.userInfo = [urlKey: url.path]
        // Exporting all GIF frames reports a folder, which can only be revealed.
        if let modified = modificationDate(of: url) {
            content.categoryIdentifier = category.identifier
            content.userInfo[typeKey] = type.rawValue
            content.userInfo[modifiedKey] = modified.timeIntervalSinceReferenceDate
        }
        return content
    }

    struct FileVersion: Equatable, Sendable {
        let fileNumber: Int
        let size: Int
        let modified: Date

        init?(of url: URL) {
            guard let attributes = try? FileManager.default.attributesOfItem(atPath: url.path),
                  attributes[.type] as? FileAttributeType == .typeRegular,
                  let fileNumber = attributes[.systemFileNumber] as? Int,
                  let size = attributes[.size] as? Int,
                  let modified = attributes[.modificationDate] as? Date else { return nil }
            self.fileNumber = fileNumber
            self.size = size
            self.modified = modified
        }
    }

    static func modificationDate(of url: URL) -> Date? {
        guard let attributes = try? FileManager.default.attributesOfItem(atPath: url.path),
              attributes[.type] as? FileAttributeType == .typeRegular else { return nil }
        return attributes[.modificationDate] as? Date
    }

    static func action(for identifier: String, content: UNNotificationContent) -> Action? {
        guard let path = content.userInfo[urlKey] as? String, path.hasPrefix("/") else { return nil }
        let url = URL(fileURLWithPath: path)
        if identifier == UNNotificationDefaultActionIdentifier { return .reveal(url) }
        guard content.categoryIdentifier == category.identifier,
              category.actions.contains(where: { $0.identifier == identifier }),
              let rawType = content.userInfo[typeKey] as? String,
              let type = CaptureType(rawValue: rawType) else { return nil }
        // A later capture can reuse the filename after the original is removed.
        guard let modified = content.userInfo[modifiedKey] as? Double,
              modificationDate(of: url)?.timeIntervalSinceReferenceDate == modified,
              FileManager.default.isReadableFile(atPath: path) else { return .unavailable }
        switch identifier {
        case copyID: return .copy(url, type)
        case saveAsID: return .saveAs(url)
        case shareID: return .share(url)
        default: return nil
        }
    }
}

class SaveService: NSObject, UNUserNotificationCenterDelegate {
    static let shared = SaveService()
    private let notificationStudioProjectKey = "studioProjectID"
    @MainActor private var noticePanel: NSPanel?
    @MainActor private var notificationShare: (anchor: NSPanel, picker: NSSharingServicePicker)?
    @MainActor private var recordingAlerts: [ObjectIdentifier: (alert: NSAlert, observer: AnyCancellable)] = [:]

    override init() {
        super.init()
        let center = UNUserNotificationCenter.current()
        center.delegate = self
        center.setNotificationCategories([SavedCaptureNotification.category])
    }

#if APPSTORE
    private let saveDirectoryBookmarkKey = "saveDirectoryBookmark"
    private let screenshotSaveDirectoryBookmarkKey = "screenshotSaveDirectoryBookmark"
    private let videoSaveDirectoryBookmarkKey = "videoSaveDirectoryBookmark"
    private let gifSaveDirectoryBookmarkKey = "gifSaveDirectoryBookmark"
    private var activeSecurityScopedDirectoryURLs: [String: URL] = [:]
    private let bookmarkQueue = DispatchQueue(label: "com.tinyclips.save-service.bookmark")

    func invalidateSaveDirectoryBookmark(for type: CaptureType?) {
        let keys: [String]
        switch type {
        case .screenshot:
            keys = [screenshotSaveDirectoryBookmarkKey]
        case .video:
            keys = [videoSaveDirectoryBookmarkKey]
        case .gif:
            keys = [gifSaveDirectoryBookmarkKey]
        case nil:
            keys = [saveDirectoryBookmarkKey]
        }

        invalidateSaveDirectoryBookmarks(for: keys)
    }

    func invalidateAllSaveDirectoryBookmarks() {
        invalidateSaveDirectoryBookmarks(for: [
            saveDirectoryBookmarkKey,
            screenshotSaveDirectoryBookmarkKey,
            videoSaveDirectoryBookmarkKey,
            gifSaveDirectoryBookmarkKey
        ])
    }

    private func invalidateSaveDirectoryBookmarks(for keys: [String]) {
        bookmarkQueue.sync {
            for key in keys {
                activeSecurityScopedDirectoryURLs.removeValue(forKey: key)?
                    .stopAccessingSecurityScopedResource()
            }
        }
    }
#endif

    func generateURL(for type: CaptureType) -> URL {
        return generateURL(for: type, fileExtension: type.fileExtension)
    }

    func generateURL(for type: CaptureType, stemSuffix: String?) -> URL {
        return generateURL(for: type, fileExtension: type.fileExtension, stemSuffix: stemSuffix)
    }

    func generateURL(for type: CaptureType, fileExtension: String) -> URL {
        generateURL(for: type, fileExtension: fileExtension, stemSuffix: nil)
    }

    func generateURL(for type: CaptureType, fileExtension: String, stemSuffix: String?) -> URL {
        let directoryURL = outputDirectoryURL(for: type)

        try? FileManager.default.createDirectory(
            at: directoryURL,
            withIntermediateDirectories: true
        )

        var filename = generatedFileName(for: type, fileExtension: fileExtension)
        filename = Self.appendingStemSuffix(stemSuffix, to: filename)

        return Self.uniqueURL(in: directoryURL, filename: filename)
    }

    func outputDirectoryURL(for type: CaptureType) -> URL {
        outputDirectoryURL(
            for: type,
            useDefaultSaveDirectories: CaptureSettings.shared.useDefaultSaveDirectories
        )
    }

    private func outputDirectoryURL(for type: CaptureType, useDefaultSaveDirectories: Bool) -> URL {
        guard !useDefaultSaveDirectories else {
            return defaultDirectoryURL(for: type)
        }

#if APPSTORE
        return customDirectoryURLFromBookmark(for: type) ?? defaultDirectoryURL(for: type)
#else
        let directory = CaptureSettings.shared.saveDirectoryPath(for: type)
        return directory.isEmpty
            ? defaultDirectoryURL(for: type)
            : URL(fileURLWithPath: directory, isDirectory: true)
#endif
    }

    func captureLibraryDirectories(useDefaultSaveDirectories: Bool? = nil) -> [URL] {
        let useDefaults = useDefaultSaveDirectories ?? CaptureSettings.shared.useDefaultSaveDirectories
        return Self.captureLibraryDirectories {
            outputDirectoryURL(for: $0, useDefaultSaveDirectories: useDefaults)
        }
    }

    static func captureLibraryDirectories(resolving outputDirectory: (CaptureType) -> URL) -> [URL] {
        let types: [CaptureType] = [.screenshot, .video, .gif]
        var seen: Set<String> = []
        return types.map(outputDirectory)
            .filter { seen.insert($0.standardizedFileURL.path).inserted }
    }

    func generatedFileName(for type: CaptureType, fileExtension: String, date: Date = Date()) -> String {
        Self.generatedFileName(
            for: type,
            fileExtension: fileExtension,
            template: CaptureSettings.shared.fileNameTemplate,
            date: date
        )
    }

    static func generatedFileName(
        for type: CaptureType,
        fileExtension: String,
        template rawTemplate: String,
        date: Date
    ) -> String {
        let rawTemplate = rawTemplate.trimmingCharacters(in: .whitespacesAndNewlines)
        let template = rawTemplate.isEmpty ? "TinyClips {date} at {time}" : rawTemplate

        var stem = template
            .replacingOccurrences(of: "{app}", with: "TinyClips")
            .replacingOccurrences(of: "{type}", with: type.label)
            .replacingOccurrences(of: "{date}", with: formatted(date, format: "yyyy-MM-dd"))
            .replacingOccurrences(of: "{time}", with: formatted(date, format: "HH.mm.ss"))
            .replacingOccurrences(of: "{datetime}", with: formatted(date, format: "yyyy-MM-dd_HH.mm.ss"))

        stem = sanitizedFilenameStem(stem, fallbackDate: date)

        let cleanExtension = fileExtension
            .trimmingCharacters(in: CharacterSet(charactersIn: ". "))
            .lowercased()
        return cleanExtension.isEmpty ? stem : "\(stem).\(cleanExtension)"
    }

    static func appendingStemSuffix(_ suffix: String?, to filename: String) -> String {
        guard let suffix,
              !suffix.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return filename
        }

        let ext = (filename as NSString).pathExtension
        let stem = (filename as NSString).deletingPathExtension
        return ext.isEmpty ? "\(stem) \(suffix)" : "\(stem) \(suffix).\(ext)"
    }

    func namingPreview(for type: CaptureType = .screenshot) -> String {
        generatedFileName(for: type, fileExtension: type.fileExtension)
    }

    private static func formatted(_ date: Date, format: String) -> String {
        let formatter = DateFormatter()
        formatter.dateFormat = format
        return formatter.string(from: date)
    }

    private static func sanitizedFilenameStem(_ stem: String, fallbackDate: Date) -> String {
        let invalidCharacters = CharacterSet(charactersIn: "/\\:?*\"<>|")
        var cleaned = stem
            .components(separatedBy: invalidCharacters)
            .joined(separator: "-")
            .replacingOccurrences(of: "\\s+", with: " ", options: .regularExpression)
            .trimmingCharacters(in: CharacterSet(charactersIn: " .\n\t"))

        if cleaned.isEmpty {
            cleaned = "TinyClips \(formatted(fallbackDate, format: "yyyy-MM-dd_HH.mm.ss"))"
        }

        return cleaned
    }

    static func uniqueURL(in directoryURL: URL, filename: String) -> URL {
        let initialURL = directoryURL.appendingPathComponent(filename)
        guard FileManager.default.fileExists(atPath: initialURL.path) else {
            return initialURL
        }

        let ext = initialURL.pathExtension
        let stem = initialURL.deletingPathExtension().lastPathComponent
        var suffix = 2

        while true {
            let candidateName = ext.isEmpty ? "\(stem) \(suffix)" : "\(stem) \(suffix).\(ext)"
            let candidateURL = directoryURL.appendingPathComponent(candidateName)
            if !FileManager.default.fileExists(atPath: candidateURL.path) {
                return candidateURL
            }
            suffix += 1
        }
    }

    private func defaultDirectoryURL(for type: CaptureType) -> URL {
        CaptureSettings.defaultSaveDirectoryURL(for: type)
    }

#if APPSTORE
    private func customDirectoryURLFromBookmark(for type: CaptureType) -> URL? {
        bookmarkQueue.sync {
            for key in bookmarkKeys(for: type) {
                if let activeURL = activeSecurityScopedDirectoryURLs[key] {
                    return activeURL
                }

                guard let bookmarkData = UserDefaults.standard.data(forKey: key), !bookmarkData.isEmpty else {
                    continue
                }

                do {
                    var isStale = false
                    let url = try URL(
                        resolvingBookmarkData: bookmarkData,
                        options: [.withSecurityScope],
                        relativeTo: nil,
                        bookmarkDataIsStale: &isStale
                    )

                    if isStale,
                       let refreshedBookmark = try? url.bookmarkData(options: [.withSecurityScope], includingResourceValuesForKeys: nil, relativeTo: nil) {
                        UserDefaults.standard.set(refreshedBookmark, forKey: key)
                    }

                    guard url.startAccessingSecurityScopedResource() else {
                        clearBookmark(for: key)
                        continue
                    }

                    activeSecurityScopedDirectoryURLs[key] = url
                    return url
                } catch {
                    clearBookmark(for: key)
                }
            }
            return nil
        }
    }

    private func bookmarkKeys(for type: CaptureType) -> [String] {
        switch type {
        case .screenshot:
            return [screenshotSaveDirectoryBookmarkKey]
        case .video:
            return [videoSaveDirectoryBookmarkKey]
        case .gif:
            return [gifSaveDirectoryBookmarkKey]
        }
    }

    private func clearBookmark(for bookmarkKey: String) {
        UserDefaults.standard.removeObject(forKey: bookmarkKey)
        UserDefaults.standard.removeObject(forKey: displayPathKey(for: bookmarkKey))
    }

    private func displayPathKey(for bookmarkKey: String) -> String {
        switch bookmarkKey {
        case screenshotSaveDirectoryBookmarkKey:
            return "screenshotSaveDirectoryDisplayPath"
        case videoSaveDirectoryBookmarkKey:
            return "videoSaveDirectoryDisplayPath"
        case gifSaveDirectoryBookmarkKey:
            return "gifSaveDirectoryDisplayPath"
        default:
            return "saveDirectoryDisplayPath"
        }
    }
#endif

    @MainActor
    func handleSavedFile(url: URL, type: CaptureType, copyToClipboard: Bool = true, detail: String? = nil) {
        let settings = CaptureSettings.shared
        RecentCaptureStore.shared.record(url: url, type: type)

        if copyToClipboard {
            copyToClipboardIfEnabled(url: url, type: type)
        }

        AccessibilityAnnouncementService.shared.announceSaveSuccess(for: type, url: url)

        if settings.showInFinder {
            NSWorkspace.shared.activateFileViewerSelecting([url])
        }

        if settings.showSaveNotifications {
            showNotification(type: type, url: url, detail: detail)
        }
    }

    @MainActor
    func copyToClipboardIfEnabled(url: URL, type: CaptureType) {
        guard CaptureSettings.shared.shouldCopyToClipboard(for: type) else { return }
        copyToClipboard(url: url, type: type)
    }

    @MainActor
    func copyScreenshotToClipboard(from url: URL) -> Bool {
        guard let image = ImagePixelDensity.loadImage(contentsOf: url) else { return false }
        return copyImageToClipboard(image)
    }

    @MainActor
    private func copyToClipboard(url: URL, type: CaptureType) {
        switch type {
        case .screenshot:
            guard let image = ImagePixelDensity.loadImage(contentsOf: url) else {
                showError(L10n.text("NoticePrepareScreenshotFailed"))
                return
            }

            if !copyImageToClipboard(image) {
                showError(L10n.text("NoticeCopyScreenshotFailed"))
            }
        case .video, .gif:
            let pasteboard = NSPasteboard.general
            pasteboard.clearContents()
            if !pasteboard.writeObjects([url as NSURL]) {
                showNotice(L10n.text("NoticeCopyFileFailed"))
            }
        }
    }

    static func clipboardRepresentations(
        for image: NSImage
    ) -> (pngData: Data, tiffData: Data)? {
        guard let sourceTIFF = image.tiffRepresentation,
              let bitmap = NSBitmapImageRep(data: sourceTIFF) else {
            return nil
        }

        let scaleFactor = ImagePixelDensity.scaleFactor(for: image)
        bitmap.size = ImagePixelDensity.logicalSize(
            pixelWidth: bitmap.pixelsWide,
            pixelHeight: bitmap.pixelsHigh,
            scaleFactor: scaleFactor
        )

        let normalizedImage = NSImage(size: bitmap.size)
        normalizedImage.addRepresentation(bitmap)
        guard let pngData = bitmap.representation(using: .png, properties: [:]),
              let tiffData = normalizedImage.tiffRepresentation else {
            return nil
        }
        return (pngData, tiffData)
    }

    @MainActor
    func copyImageToClipboard(_ image: NSImage) -> Bool {
        guard let representations = Self.clipboardRepresentations(for: image) else {
            return false
        }

        let item = NSPasteboardItem()
        guard item.setData(representations.pngData, forType: .png),
              item.setData(representations.tiffData, forType: .tiff) else {
            return false
        }

        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        return pasteboard.writeObjects([item])
    }

    @MainActor
    func copyTextToClipboard(_ text: String, privateCopy: Bool = false) -> Bool {
        guard !text.isEmpty else { return false }

        let pasteboard = NSPasteboard.general
        let previousItems = pasteboard.pasteboardItems?.map { item in
            let copy = NSPasteboardItem()
            for type in item.types {
                if let data = item.data(forType: type) {
                    copy.setData(data, forType: type)
                }
            }
            return copy
        }
        let copied: Bool
        if privateCopy {
            let item = NSPasteboardItem()
            let transient = NSPasteboard.PasteboardType("org.nspasteboard.TransientType")
            guard item.setString(text, forType: .string), item.setData(Data(), forType: transient) else {
                return false
            }
            pasteboard.prepareForNewContents(with: .currentHostOnly)
            copied = pasteboard.writeObjects([item])
        } else {
            pasteboard.clearContents()
            copied = pasteboard.setString(text, forType: .string)
        }
        guard copied else {
            if let previousItems, !previousItems.isEmpty {
                pasteboard.clearContents()
                _ = pasteboard.writeObjects(previousItems)
            }
            return false
        }
        return true
    }

    private func showNotification(type: CaptureType, url: URL, detail: String? = nil) {
        let request = UNNotificationRequest(
            identifier: UUID().uuidString,
            content: SavedCaptureNotification.content(type: type, url: url, detail: detail),
            trigger: nil
        )

        UNUserNotificationCenter.current().add(request)
    }

    func userNotificationCenter(
        _ center: UNUserNotificationCenter,
        willPresent notification: UNNotification,
        withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void
    ) {
        completionHandler([.banner, .list, .sound])
    }

    func userNotificationCenter(
        _ center: UNUserNotificationCenter,
        didReceive response: UNNotificationResponse
    ) async {
        let content = response.notification.request.content
        if response.actionIdentifier == UNNotificationDefaultActionIdentifier,
           let studioProjectID = content.userInfo[notificationStudioProjectKey] as? String {
            await StudioWindowRegistry.shared.open(projectID: studioProjectID)
        } else if let action = SavedCaptureNotification.action(for: response.actionIdentifier, content: content) {
            await handleSavedCaptureAction(action)
        }
    }

    @MainActor
    private func handleSavedCaptureAction(_ action: SavedCaptureNotification.Action) async {
        switch action {
        case .reveal(let url):
            NSWorkspace.shared.activateFileViewerSelecting([url])
        case .copy(let url, let type):
            copyToClipboard(url: url, type: type)
        case .saveAs(let url):
            await saveCopy(of: url)
        case .share(let url):
            shareSavedCapture(url)
        case .unavailable:
            showNotice(L10n.text("NoticeCaptureUnavailable"))
        }
    }

    @MainActor
    private func saveCopy(of url: URL) async {
        let panel = NSSavePanel()
        panel.title = L10n.text("NoticeSaveAsTitle")
        panel.nameFieldStringValue = Self.appendingStemSuffix("copy", to: url.lastPathComponent)
        if let type = UTType(filenameExtension: url.pathExtension) {
            panel.allowedContentTypes = [type]
        }
        var destination: URL
        var replacing: SavedCaptureNotification.FileVersion?
        repeat {
            guard panel.runModal() == .OK, let chosen = panel.url else { return }
            destination = chosen
            // The panel's overwrite confirmation covers the file as it is now, not a later version.
            replacing = SavedCaptureNotification.FileVersion(of: chosen)
        } while CloudFolderWarning.confirm(directory: destination.deletingLastPathComponent(), action: .save) != .proceed
        guard TinyClipsTemporaryFiles.canSaveScreenshotPermanently(at: destination) else {
            showError(L10n.text("NoticeChoosePermanentFolder"))
            return
        }
        do {
            try await Task.detached(priority: .userInitiated) { [destination, replacing] in
                try Self.saveCopy(of: url, to: destination, replacing: replacing)
            }.value
            AccessibilityAnnouncementService.shared.announce(
                L10n.format("NoticeSavedFile", destination.lastPathComponent), priority: .medium
            )
        } catch {
            showError(L10n.format("NoticeSaveCopyFailed", error.localizedDescription))
        }
    }

    /// Copies `source` to `destination`. An existing destination is replaced only when it still
    /// matches `replacing`, the version the user confirmed; otherwise it is left untouched.
    static func saveCopy(
        of source: URL, to destination: URL, replacing: SavedCaptureNotification.FileVersion?
    ) throws {
        guard source.standardizedFileURL != destination.standardizedFileURL else { throw CaptureError.saveFailed }
        let files = FileManager.default
        let directory = try files.url(
            for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: destination, create: true
        )
        defer { try? files.removeItem(at: directory) }
        let staged = directory.appendingPathComponent(destination.lastPathComponent)
        try files.copyItem(at: source, to: staged)
        if let replacing {
            guard SavedCaptureNotification.FileVersion(of: destination) == replacing else {
                throw CaptureError.saveFailed
            }
            _ = try files.replaceItemAt(destination, withItemAt: staged)
        } else {
            try files.moveItem(at: staged, to: destination)
        }
    }

    @MainActor
    private func shareSavedCapture(_ url: URL) {
        notificationShare?.picker.close()
        // A menu-bar capture may have no window to anchor the system share picker.
        let anchor = NSPanel(
            contentRect: NSRect(origin: NSEvent.mouseLocation, size: NSSize(width: 1, height: 1)),
            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false
        )
        anchor.isReleasedWhenClosed = false
        anchor.isOpaque = false
        anchor.backgroundColor = .clear
        anchor.hasShadow = false
        anchor.ignoresMouseEvents = true
        anchor.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        guard let view = anchor.contentView else { return }
        let picker = NSSharingServicePicker(items: [url])
        picker.delegate = self
        notificationShare = (anchor, picker)
        anchor.orderFrontRegardless()
        picker.show(relativeTo: view.bounds, of: view, preferredEdge: .minY)
    }

    @MainActor
    func showError(_ message: String) {
        errorAlert(message).runModal()
    }

    @MainActor
    private func errorAlert(_ message: String) -> NSAlert {
        AccessibilityAnnouncementService.shared.announceError(message)
        let alert = NSAlert()
        alert.messageText = "TinyClips"
        alert.informativeText = message
        alert.alertStyle = .warning
        alert.addButton(withTitle: L10n.text("NoticeOK"))
        return alert
    }

    /// A recording may stop unattended, with no parent window for a sheet. Keep the
    /// recovery details visible without running a modal loop that blocks Agent Control.
    @MainActor
    func showRecordingError(_ message: String) {
        let alert = errorAlert(message)
        alert.layout()
        let window = alert.window
        window.isReleasedWhenClosed = false
        let ok = alert.buttons[0]
        ok.target = self
        ok.action = #selector(closeRecordingError(_:))
        ok.keyEquivalent = "\r"

        let id = ObjectIdentifier(window)
        let observer = NotificationCenter.default.publisher(for: NSWindow.willCloseNotification, object: window)
            .sink { [weak self] _ in
                DispatchQueue.main.async { [weak self] in self?.recordingAlerts[id] = nil }
            }
        recordingAlerts[id] = (alert, observer)
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    @MainActor @objc private func closeRecordingError(_ sender: NSButton) {
        sender.window?.close()
    }

    /// Tells the person something with a notification, or a panel when notifications are off.
    /// With `studioProjectID`, clicking the notification brings that project's editor forward.
    /// Background work can leave presentation entirely to the system by disallowing the panel.
    @MainActor
    func showNotice(
        _ message: String,
        title: String = "TinyClips",
        studioProjectID: String? = nil,
        allowsInAppFallback: Bool = true
    ) {
        AccessibilityAnnouncementService.shared.announce(message, priority: .medium)

        let service = WeakSaveService(self)
        let studioProjectKey = notificationStudioProjectKey
        UNUserNotificationCenter.current().getNotificationSettings { settings in
            guard settings.authorizationStatus == .authorized ||
                    settings.authorizationStatus == .provisional else {
                if allowsInAppFallback {
                    Task { @MainActor in service.value?.showInAppNotice(message) }
                }
                return
            }
            let showsBanner = settings.authorizationStatus == .authorized && settings.alertStyle != .none
            if !showsBanner && allowsInAppFallback {
                Task { @MainActor in service.value?.showInAppNotice(message) }
            }

            let content = UNMutableNotificationContent()
            content.title = title
            content.body = message
            if let studioProjectID {
                content.userInfo = [studioProjectKey: studioProjectID]
            }

            let request = UNNotificationRequest(
                identifier: UUID().uuidString,
                content: content,
                trigger: nil
            )
            UNUserNotificationCenter.current().add(request) { error in
                if let error {
                    NSLog("Unable to deliver TinyClips notification: %@", error.localizedDescription)
                    if showsBanner && allowsInAppFallback {
                        Task { @MainActor in service.value?.showInAppNotice(message) }
                    }
                }
            }
        }
    }

    @MainActor
    private func showInAppNotice(_ message: String) {
        guard let screen = NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) }) ?? NSScreen.main else {
            return
        }
        noticePanel?.orderOut(nil)

        let width = min(480, screen.visibleFrame.width - 32)
        let label = NSTextField(wrappingLabelWithString: message)
        label.font = .systemFont(ofSize: 13, weight: .medium)
        label.preferredMaxLayoutWidth = width - 32
        label.translatesAutoresizingMaskIntoConstraints = false
        let size = NSSize(width: width, height: max(64, ceil(label.fittingSize.height) + 32))
        let panel = NSPanel(
            contentRect: NSRect(origin: .zero, size: size),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.isReleasedWhenClosed = false
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true

        let background = NSVisualEffectView(frame: NSRect(origin: .zero, size: size))
        background.material = .popover
        background.state = .active
        background.wantsLayer = true
        background.layer?.cornerRadius = 12
        background.layer?.masksToBounds = true

        background.addSubview(label)
        NSLayoutConstraint.activate([
            label.leadingAnchor.constraint(equalTo: background.leadingAnchor, constant: 16),
            label.trailingAnchor.constraint(equalTo: background.trailingAnchor, constant: -16),
            label.centerYAnchor.constraint(equalTo: background.centerYAnchor)
        ])
        panel.contentView = background
        panel.setFrameOrigin(NSPoint(
            x: screen.visibleFrame.maxX - width - 16,
            y: screen.visibleFrame.maxY - size.height - 16
        ))
        noticePanel = panel
        panel.orderFrontRegardless()

        DispatchQueue.main.asyncAfter(deadline: .now() + 8) { [weak self, weak panel] in
            guard let panel, self?.noticePanel === panel else { return }
            panel.orderOut(nil)
            self?.noticePanel = nil
        }
    }
}

extension SaveService: NSSharingServicePickerDelegate {
    @MainActor
    func sharingServicePicker(_ sharingServicePicker: NSSharingServicePicker, didChoose service: NSSharingService?) {
        guard notificationShare?.picker === sharingServicePicker else { return }
        notificationShare?.anchor.orderOut(nil)
        notificationShare = nil
    }
}
