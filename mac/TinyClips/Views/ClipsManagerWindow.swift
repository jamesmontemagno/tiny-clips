import AppKit
import Combine
import SwiftUI
import AVFoundation
import AVKit
import SwiftData
import ImageIO

// MARK: - Root View

private struct ClipsManagerRootView: View {
    var body: some View {
        ClipsManagerContentView()
            .background(UserWindowPresentationObserver())
    }
}

@MainActor
func clipsManagerRootView() -> some View {
    ClipsManagerRootView()
        .frame(minWidth: 760, minHeight: 480)
}

// MARK: - Delete Prompt

/// When deleting asks first, and what its "Don't ask again" box changes.
/// Clips follow "Always confirm delete"; Studio projects always ask and never offer the box.
enum ClipDeletePrompt {
    struct Outcome: Equatable {
        let delete: Bool
        /// The new value of "Always confirm delete".
        let confirmDelete: Bool
    }

    static func shouldAsk(confirmDelete: Bool, isStudioProject: Bool = false) -> Bool {
        isStudioProject || confirmDelete
    }

    /// Deletes only when confirmed. The box turns confirmation off only together with a
    /// confirmed delete, so Cancel never changes the setting.
    static func resolve(confirmed: Bool, suppress: Bool) -> Outcome {
        Outcome(delete: confirmed, confirmDelete: !(confirmed && suppress))
    }
}

// MARK: - Clip Item Model

struct ClipItem: Identifiable {
    let url: URL
    let type: CaptureType
    let date: Date
    let fileSize: Int64

    init?(url: URL) {
        let ext = url.pathExtension.lowercased()
        switch ext {
        case "png", "jpg", "jpeg", "webp": self.type = .screenshot
        case "mp4": self.type = .video
        case "gif": self.type = .gif
        default: return nil
        }
        let resources = try? url.resourceValues(forKeys: [.creationDateKey, .fileSizeKey])
        self.date = resources?.creationDate ?? Date()
        self.fileSize = Int64(resources?.fileSize ?? 0)
        self.url = url
    }

    var typeLabel: String { type.label }

    var formattedSize: String {
        let bytes = Double(fileSize)
        if bytes < 1_024 { return "\(fileSize) B" }
        if bytes < 1_048_576 { return String(format: "%.1f KB", bytes / 1_024) }
        return String(format: "%.1f MB", bytes / 1_048_576)
    }

    var typeIcon: String {
        switch type {
        case .screenshot: return "photo"
        case .video: return "video"
        case .gif: return "photo.on.rectangle"
        }
    }

    var filePath: String { url.path }
    var id: String { filePath }

    static func files(in directory: URL, extensions: Set<String>, onlyTinyClips: Bool) throws -> [URL] {
        let keys: Set<URLResourceKey> = [.creationDateKey, .fileSizeKey, .isRegularFileKey]
        let contents = try FileManager.default.contentsOfDirectory(
            at: directory, includingPropertiesForKeys: Array(keys), options: .skipsHiddenFiles
        )
        return contents.filter { url in
            guard extensions.contains(url.pathExtension.lowercased()),
                  !onlyTinyClips || url.lastPathComponent.hasPrefix("TinyClips "),
                  let values = try? url.resourceValues(forKeys: keys) else { return false }
            return values.isRegularFile == true && (values.fileSize ?? 0) > 0
        }
    }
}

// MARK: - Read-only video chooser

enum ClipsLibraryVideoChooser {
    /// Deliberately does not run the Library's archive job, which would move the files being chosen.
    static func videos(in directory: URL, onlyTinyClips: Bool) throws -> [ClipItem] {
        try ClipItem.files(in: directory, extensions: ["mp4"], onlyTinyClips: onlyTinyClips).compactMap(ClipItem.init)
    }

    @MainActor
    static func choose(attachedTo parent: NSWindow) async -> URL? {
        let sheet = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 500, height: 390),
                             styleMask: [.titled], backing: .buffered, defer: false)
        sheet.title = "Add from Clips Library"
        sheet.isReleasedWhenClosed = false
        var selection: URL?
        var didEnd = false
        sheet.contentView = NSHostingView(rootView: LibraryVideoChooserView { [weak parent, weak sheet] url in
            guard !didEnd, let parent, let sheet, parent.attachedSheet === sheet else { return }
            didEnd = true
            selection = url
            parent.endSheet(sheet, returnCode: url == nil ? .cancel : .OK)
        })
        let closing = NotificationCenter.default.addObserver(forName: NSWindow.willCloseNotification,
                                                             object: parent, queue: .main) { [weak parent, weak sheet] _ in
            MainActor.assumeIsolated {
                guard let parent, let sheet, parent.attachedSheet === sheet else { return }
                parent.endSheet(sheet, returnCode: .cancel)
            }
        }
        defer { NotificationCenter.default.removeObserver(closing) }
        let response = await withCheckedContinuation { continuation in
            parent.beginSheet(sheet) { continuation.resume(returning: $0) }
        }
        return response == .OK ? selection : nil
    }
}

private struct LibraryVideoChooserView: View {
    let finish: (URL?) -> Void
    @State private var videos: [ClipItem]?
    @State private var names: [String: String] = [:]
    @State private var errorMessage: String?
    @State private var query = ""
    @State private var selectedID: String?

    private func name(for item: ClipItem) -> String {
        guard let name = names[item.id], !name.isEmpty else { return item.url.lastPathComponent }
        return name
    }

    private var results: [ClipItem] {
        (videos ?? []).filter {
            query.isEmpty || name(for: $0).localizedStandardContains(query) || $0.url.lastPathComponent.localizedStandardContains(query)
        }
    }

    var body: some View {
        let matches = results
        let selection = matches.first { $0.id == selectedID }
        VStack(alignment: .leading, spacing: 12) {
            Text("Add from Clips Library").font(.headline)
            TextField("Search videos", text: $query)
                .textFieldStyle(.roundedBorder)
                .accessibilityLabel("Search library videos")
            List(matches, selection: $selectedID) { item in
                HStack {
                    Image(systemName: "film").foregroundStyle(.secondary).accessibilityHidden(true)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(name(for: item)).lineLimit(1)
                        Text("\(item.date.formatted(date: .abbreviated, time: .shortened)) · \(item.formattedSize)")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
                .tag(item.id)
                .help(item.url.path)
            }
            .accessibilityLabel("Library videos")
            .overlay {
                if videos == nil {
                    ProgressView("Loading videos…")
                } else if matches.isEmpty {
                    ContentUnavailableView(
                        query.isEmpty ? "No library videos" : "No matching videos",
                        systemImage: "film",
                        description: Text(query.isEmpty ? "Record a video or add a video file from Studio." : "Try a different name.")
                    )
                }
            }
            if let errorMessage {
                Text(errorMessage).font(.callout).foregroundStyle(.secondary)
            }
            Text("Videos linked to a single recording keep their Studio edits. Other videos use the exported picture and sound.")
                .font(.callout).foregroundStyle(.secondary)
            HStack {
                Spacer()
                Button("Cancel") { finish(nil) }.keyboardShortcut(.cancelAction)
                Button("Add Video") { if let selection { finish(selection.url) } }
                    .keyboardShortcut(.defaultAction)
                    .disabled(selection == nil)
            }
        }
        .padding(20)
        .frame(minWidth: 480, minHeight: 360)
        .task {
            let directories = SaveService.shared.captureLibraryDirectories()
            let onlyTinyClips = CaptureSettings.shared.clipsManagerIgnoreNonTinyClipsFiles
            names = ClipMetadataStore.shared.metadataMap().compactMapValues(\.displayName)
            let (items, problems) = await Task.detached(priority: .userInitiated) {
                var items: [ClipItem] = []
                var problems: [String] = []
                for directory in directories {
                    do {
                        items += try ClipsLibraryVideoChooser.videos(in: directory, onlyTinyClips: onlyTinyClips)
                    } catch let error as CocoaError where error.code == .fileReadNoSuchFile {
                        continue // A capture directory may not have been created yet.
                    } catch {
                        problems.append("Couldn’t read \(directory.lastPathComponent): \(error.localizedDescription)")
                    }
                }
                return (items.sorted { $0.date == $1.date ? $0.id < $1.id : $0.date > $1.date }, problems)
            }.value
            guard !Task.isCancelled else { return }
            videos = items
            errorMessage = problems.isEmpty ? nil : problems.joined(separator: "\n")
        }
    }
}

// MARK: - Metadata

struct ClipMetadata {
    var displayName: String?
    var tags: [String]
    var isFavorite: Bool
    var notes: String
    var collection: String?
    var uploadcareURL: String?
}

@Model
final class ClipMetadataRecord {
    @Attribute(.unique) var clipPath: String
    var displayName: String?
    var tagsBlob: String
    var isFavorite: Bool
    var notes: String
    var collection: String?
    var uploadcareURL: String?

    init(
        clipPath: String,
        displayName: String? = nil,
        tags: [String] = [],
        isFavorite: Bool = false,
        notes: String = "",
        collection: String? = nil,
        uploadcareURL: String? = nil
    ) {
        self.clipPath = clipPath
        self.displayName = displayName
        self.tagsBlob = tags.joined(separator: "\n")
        self.isFavorite = isFavorite
        self.notes = notes
        self.collection = collection
        self.uploadcareURL = uploadcareURL
    }

    var tags: [String] {
        get {
            tagsBlob
                .split(separator: "\n")
                .map { String($0).trimmingCharacters(in: .whitespacesAndNewlines) }
                .filter { !$0.isEmpty }
        }
        set {
            tagsBlob = newValue.joined(separator: "\n")
        }
    }
}

@MainActor
final class ClipMetadataStore {
    static let shared = ClipMetadataStore()

    private let modelContext: ModelContext?

    private init() {
        do {
            let container = try ModelContainer(for: ClipMetadataRecord.self)
            modelContext = ModelContext(container)
        } catch {
            modelContext = nil
        }
    }

    func metadataMap() -> [String: ClipMetadata] {
        guard let modelContext else { return [:] }

        let descriptor = FetchDescriptor<ClipMetadataRecord>()
        guard let records = try? modelContext.fetch(descriptor) else { return [:] }

        return records.reduce(into: [String: ClipMetadata]()) { partial, record in
            partial[record.clipPath] = ClipMetadata(
                displayName: record.displayName,
                tags: record.tags,
                isFavorite: record.isFavorite,
                notes: record.notes,
                collection: record.collection,
                uploadcareURL: record.uploadcareURL
            )
        }
    }

    func upsert(path: String, mutate: (inout ClipMetadata) -> Void) {
        guard let modelContext else { return }

        var descriptor = FetchDescriptor<ClipMetadataRecord>(
            predicate: #Predicate { $0.clipPath == path }
        )
        descriptor.fetchLimit = 1

        let record = (try? modelContext.fetch(descriptor).first) ?? ClipMetadataRecord(clipPath: path)
        if record.modelContext == nil {
            modelContext.insert(record)
        }

        var metadata = ClipMetadata(
            displayName: record.displayName,
            tags: record.tags,
            isFavorite: record.isFavorite,
            notes: record.notes,
            collection: record.collection,
            uploadcareURL: record.uploadcareURL
        )
        mutate(&metadata)

        record.displayName = metadata.displayName?.trimmingCharacters(in: .whitespacesAndNewlines)
        record.tags = metadata.tags
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
        record.isFavorite = metadata.isFavorite
        record.notes = metadata.notes.trimmingCharacters(in: .whitespacesAndNewlines)
        let trimmedCollection = metadata.collection?.trimmingCharacters(in: .whitespacesAndNewlines)
        record.collection = (trimmedCollection?.isEmpty == false) ? trimmedCollection : nil
        record.uploadcareURL = metadata.uploadcareURL?.trimmingCharacters(in: .whitespacesAndNewlines)

        try? modelContext.save()
    }

    func remove(path: String) {
        guard let modelContext else { return }

        var descriptor = FetchDescriptor<ClipMetadataRecord>(
            predicate: #Predicate { $0.clipPath == path }
        )
        descriptor.fetchLimit = 1

        if let record = try? modelContext.fetch(descriptor).first {
            modelContext.delete(record)
            try? modelContext.save()
        }
    }
}

// MARK: - Clips View Model

/// Asks the Clips Library to show one Studio project, from outside the window.
@MainActor
final class StudioLibraryReveal: ObservableObject {
    static let shared = StudioLibraryReveal()

    /// The name of the project to search for in the Studio list, until the Library shows it.
    @Published var pendingName: String?

    func show(projectName: String) {
        pendingName = projectName
        _ = AutomationWindowOpener.shared.open(id: "clips-manager", title: "Clips Library")
    }
}

/// Asks the Clips Library to open its settings sheet, from a Settings search result.
@MainActor
final class ClipsLibrarySettingsReveal: ObservableObject {
    static let shared = ClipsLibrarySettingsReveal()

    @Published var isPending = false

    func show() {
        isPending = true
        _ = AutomationWindowOpener.shared.open(id: "clips-manager", title: "Clips Library")
    }
}

@MainActor
final class StudioLibraryProjects: ObservableObject {
    @Published private(set) var listing = StudioProjectListing()
    @Published private(set) var loadError: String?
    @Published private(set) var isLoading = false

    private let read: @MainActor () async throws -> StudioProjectListing
    private var readTask: Task<Void, Never>?
    private var needsRead = false

    init(read: @escaping @MainActor () async throws -> StudioProjectListing = {
        _ = SaveService.shared.outputDirectoryURL(for: .video)
        return try await Task.detached(priority: .utility) {
            var result = try StudioProjectStore.shared.listLibraryProjects()
            result.unreadable.sort { $0.createdAt > $1.createdAt }
            return result
        }.value
    }) {
        self.read = read
    }

    @discardableResult
    func refresh(invalidate: Bool = true) -> Task<Void, Never>? {
        // A change during a scan needs one trailing read. Other requests can share the scan.
        needsRead = needsRead || invalidate || !isLoading
        if !isLoading { isLoading = true }
        if let readTask { return readTask }
        readTask = Task {
            while needsRead {
                needsRead = false
                do {
                    let result = try await read()
                    guard isLoading, !needsRead else { continue }
                    listing = result
                    loadError = nil
                } catch {
                    guard isLoading, !needsRead else { continue }
                    loadError = "Couldn't read Studio projects: \(error.localizedDescription)"
                }
            }
            readTask = nil
            isLoading = false
        }
        return readTask
    }
}

@MainActor
private class ClipsViewModel: ObservableObject {
    @Published var clips: [ClipItem] = []
    /// Videos exported from a Tiny Clips Studio project, keyed by
    /// `StudioProjectStore.exportKey(forPath:)`, with the id of that project.
    @Published private(set) var studioProjectIDs: [String: String] = [:]
    @Published var thumbnails: [String: NSImage] = [:]
    @Published var isLoading = false
    @Published var sortOption: SortOption = .newest { didSet { persistUIStateIfNeeded() } }
    @Published var filterType: FilterType = .all { didSet { persistUIStateIfNeeded() } }
    @Published var smartCollection: SmartCollection = .all { didSet { persistUIStateIfNeeded() } }
    @Published var dateFilter: DateFilter = .allTime { didSet { persistUIStateIfNeeded() } }
    @Published var viewMode: ViewMode = .grid { didSet { persistUIStateIfNeeded() } }
    @Published var searchText = "" { didSet { persistUIStateIfNeeded() } }
    @Published var selectedTag: String = "" { didSet { persistUIStateIfNeeded() } }
    @Published var selectedCollection: String = "" { didSet { persistUIStateIfNeeded() } }
    @Published var selectionMode = false
    @Published var selectedClipIDs: Set<String> = []
    /// The clip shown in the inspector pane (independent of multi-selection).
    @Published var inspectedClipID: String?
    @Published private var metadataByPath: [String: ClipMetadata] = [:]

    private let metadataStore = ClipMetadataStore.shared
    private let defaults = UserDefaults.standard
    private var isApplyingStatePreferences = false

    private var editorWindows: [NSWindow] = []

    enum SortOption: String, CaseIterable {
        case newest = "Newest First"
        case oldest = "Oldest First"
        case largest = "Largest"
        case name = "Name"
        case favoritesFirst = "Favorites First"
    }

    enum FilterType: String, CaseIterable {
        case all = "All"
        case screenshots = "Screenshots"
        case videos = "Videos"
        case gifs = "GIFs"
        case favorites = "Favorites"
    }

    enum SmartCollection: String, CaseIterable {
        case all = "All Clips"
        case recent = "Recent"
        case thisWeek = "This Week"
        case thisMonth = "This Month"
        case largeFiles = "Large Files"
        case favorites = "Favorites"
        case screenshots = "Screenshots"
        case videos = "Videos"
        case gifs = "GIFs"

        var icon: String {
            switch self {
            case .all: return "tray.2"
            case .recent: return "clock"
            case .thisWeek: return "calendar"
            case .thisMonth: return "calendar.badge.clock"
            case .largeFiles: return "externaldrive"
            case .favorites: return "star"
            case .screenshots: return "camera"
            case .videos: return "video"
            case .gifs: return "photo.on.rectangle"
            }
        }
    }

    enum DateFilter: String, CaseIterable {
        case allTime = "Any Date"
        case today = "Today"
        case last7Days = "Last 7 Days"
        case last30Days = "Last 30 Days"
    }

    enum ViewMode: String {
        case grid, list
    }

    init() {
        applyInitialPreferences()
    }

    /// The clip currently shown in the inspector, or nil when it was deleted or filtered away.
    var inspectedItem: ClipItem? {
        guard let inspectedClipID else { return nil }
        return filteredSortedClips.first { $0.id == inspectedClipID }
    }

    func inspect(_ item: ClipItem) {
        inspectedClipID = item.id
    }

    func isInspected(_ item: ClipItem) -> Bool {
        inspectedClipID == item.id
    }

    var filteredSortedClips: [ClipItem] {
        var result = clips.filter { matches($0, smartCollection: smartCollection) }

        // Type filter (additional, on top of smart collection)
        switch filterType {
        case .all: break
        case .screenshots: result = result.filter { $0.type == .screenshot }
        case .videos: result = result.filter { $0.type == .video }
        case .gifs: result = result.filter { $0.type == .gif }
        case .favorites: result = result.filter { isFavorite($0) }
        }

        if dateFilter != .allTime {
            let now = Date()
            result = result.filter { item in
                switch dateFilter {
                case .allTime:
                    return true
                case .today:
                    return Calendar.current.isDateInToday(item.date)
                case .last7Days:
                    guard let threshold = Calendar.current.date(byAdding: .day, value: -7, to: now) else { return true }
                    return item.date >= threshold
                case .last30Days:
                    guard let threshold = Calendar.current.date(byAdding: .day, value: -30, to: now) else { return true }
                    return item.date >= threshold
                }
            }
        }

        if !selectedTag.isEmpty {
            result = result.filter { allTags(for: $0).contains(selectedTag) }
        }

        if !selectedCollection.isEmpty {
            result = result.filter { collection(for: $0) == selectedCollection }
        }

        if !searchText.isEmpty {
            result = result.filter { matchesSearch(item: $0, query: searchText) }
        }

        switch sortOption {
        case .newest: result = result.sorted { $0.date > $1.date }
        case .oldest: result = result.sorted { $0.date < $1.date }
        case .largest: result = result.sorted { $0.fileSize > $1.fileSize }
        case .name: result = result.sorted {
                displayName(for: $0).localizedCaseInsensitiveCompare(displayName(for: $1)) == .orderedAscending
            }
        case .favoritesFirst:
            result = result.sorted {
                if isFavorite($0) == isFavorite($1) {
                    return $0.date > $1.date
                }
                return isFavorite($0)
            }
        }

        return result
    }

    /// Whether `item` belongs to `collection`; shared by filtering and the sidebar badges.
    func matches(_ item: ClipItem, smartCollection collection: SmartCollection) -> Bool {
        let now = Date()
        switch collection {
        case .all:
            return true
        case .recent:
            guard let threshold = Calendar.current.date(byAdding: .day, value: -1, to: now) else { return true }
            return item.date >= threshold
        case .thisWeek:
            guard let threshold = Calendar.current.date(byAdding: .day, value: -7, to: now) else { return true }
            return item.date >= threshold
        case .thisMonth:
            guard let threshold = Calendar.current.date(byAdding: .day, value: -30, to: now) else { return true }
            return item.date >= threshold
        case .largeFiles:
            return item.fileSize > 5_242_880
        case .favorites:
            return isFavorite(item)
        case .screenshots:
            return item.type == .screenshot
        case .videos:
            return item.type == .video
        case .gifs:
            return item.type == .gif
        }
    }

    func count(for collection: SmartCollection) -> Int {
        clips.reduce(into: 0) { total, item in
            if matches(item, smartCollection: collection) { total += 1 }
        }
    }

    /// True when anything beyond the default "All Clips" view narrows the list.
    var hasActiveFilters: Bool {
        filterType != .all
            || dateFilter != .allTime
            || smartCollection != .all
            || !selectedTag.isEmpty
            || !selectedCollection.isEmpty
            || !searchText.isEmpty
    }

    func clearFilters() {
        filterType = .all
        dateFilter = .allTime
        smartCollection = .all
        selectedTag = ""
        selectedCollection = ""
        searchText = ""
    }

    // MARK: - Loading

    func load() {
        isLoading = true
        selectedClipIDs = []
        metadataByPath = metadataStore.metadataMap()
        Task {
            let urls = await scanForClips()
            self.clips = urls.compactMap { ClipItem(url: $0) }
            self.isLoading = false
            loadThumbnails()
            await loadStudioLinks()
        }
    }

    private func loadStudioLinks() async {
        // Reads every project file, so it stays off the main thread.
        studioProjectIDs = await Task.detached(priority: .utility) {
            (try? StudioProjectStore.shared.exportedPathIndex()) ?? [:]
        }.value
    }

    /// The Studio project a video was exported from, when it is still stored.
    func studioProjectID(for item: ClipItem) -> String? {
        // Asked for every video that is drawn. Without links there is nothing to find, and making
        // the key asks the file system about the path.
        guard item.type == .video, !studioProjectIDs.isEmpty else { return nil }
        return studioProjectIDs[StudioProjectStore.exportKey(forPath: item.url.path)]
    }

    func openInStudio(_ item: ClipItem) {
        if item.type == .video {
            let url = item.url
            Task { await StudioWindowRegistry.shared.openVideo(at: url) }
        }
    }

    private func scanForClips() async -> [URL] {
        let directories = clipDirectories()
        archiveOldClipsIfNeeded(in: directories)
        var urls: [URL] = []
        for dir in directories {
            urls.append(contentsOf: filesInDirectory(dir))
        }
        // Deduplicate by path
        var seen = Set<String>()
        return urls.filter { seen.insert($0.path).inserted }
    }

    private func clipDirectories() -> [URL] {
        SaveService.shared.captureLibraryDirectories()
    }

    private func filesInDirectory(_ dir: URL) -> [URL] {
        (try? ClipItem.files(
            in: dir, extensions: ["png", "jpg", "jpeg", "webp", "mp4", "gif"],
            onlyTinyClips: CaptureSettings.shared.clipsManagerIgnoreNonTinyClipsFiles
        )) ?? []
    }

    func archiveOldClipsNow() {
        archiveOldClipsIfNeeded(in: clipDirectories())
        load()
    }

    func applyStatePreferences() {
        let settings = CaptureSettings.shared

        isApplyingStatePreferences = true
        defer { isApplyingStatePreferences = false }

        // Start from defaults.
        var resolvedViewMode = ViewMode(rawValue: settings.clipsManagerDefaultViewMode) ?? .grid
        var resolvedSortOption = SortOption(rawValue: settings.clipsManagerDefaultSortOption) ?? .newest
        var resolvedFilterType = FilterType(rawValue: settings.clipsManagerDefaultFilterType) ?? .all
        var resolvedDateFilter = DateFilter(rawValue: settings.clipsManagerDefaultDateFilter) ?? .allTime
        var resolvedSmartCollection: SmartCollection = .all
        var resolvedSearchText = ""
        var resolvedSelectedTag = ""
        var resolvedSelectedCollection = ""

        // If enabled, overlay all last-used values.
        if settings.clipsManagerRememberLastState {
            if let savedViewMode = ViewMode(rawValue: defaults.string(forKey: "clipsManagerLastViewMode") ?? "") {
                resolvedViewMode = savedViewMode
            }
            if let savedSort = SortOption(rawValue: defaults.string(forKey: "clipsManagerLastSortOption") ?? "") {
                resolvedSortOption = savedSort
            }
            if let savedType = FilterType(rawValue: defaults.string(forKey: "clipsManagerLastFilterType") ?? "") {
                resolvedFilterType = savedType
            }
            if let savedDate = DateFilter(rawValue: defaults.string(forKey: "clipsManagerLastDateFilter") ?? "") {
                resolvedDateFilter = savedDate
            }
            if let savedCollection = SmartCollection(rawValue: defaults.string(forKey: "clipsManagerLastSmartCollection") ?? "") {
                resolvedSmartCollection = savedCollection
            }
            resolvedSearchText = defaults.string(forKey: "clipsManagerLastSearchText") ?? ""
            resolvedSelectedTag = defaults.string(forKey: "clipsManagerLastSelectedTag") ?? ""
            resolvedSelectedCollection = defaults.string(forKey: "clipsManagerLastSelectedCollection") ?? ""
        }

        viewMode = resolvedViewMode
        sortOption = resolvedSortOption
        filterType = resolvedFilterType
        dateFilter = resolvedDateFilter
        smartCollection = resolvedSmartCollection
        searchText = resolvedSearchText
        selectedTag = resolvedSelectedTag
        selectedCollection = resolvedSelectedCollection
    }

    func persistUIStateIfNeeded() {
        guard !isApplyingStatePreferences else { return }
        defaults.set(viewMode.rawValue, forKey: "clipsManagerLastViewMode")
        defaults.set(sortOption.rawValue, forKey: "clipsManagerLastSortOption")
        defaults.set(filterType.rawValue, forKey: "clipsManagerLastFilterType")
        defaults.set(dateFilter.rawValue, forKey: "clipsManagerLastDateFilter")
        defaults.set(smartCollection.rawValue, forKey: "clipsManagerLastSmartCollection")
        defaults.set(searchText, forKey: "clipsManagerLastSearchText")
        defaults.set(selectedTag, forKey: "clipsManagerLastSelectedTag")
        defaults.set(selectedCollection, forKey: "clipsManagerLastSelectedCollection")
    }

    private func applyInitialPreferences() {
        applyStatePreferences()
    }

    private func archiveOldClipsIfNeeded(in directories: [URL]) {
        let settings = CaptureSettings.shared
        guard settings.clipsManagerArchiveOldClips else { return }
        guard settings.clipsManagerArchiveAfterDays > 0 else { return }

        let cutoff = Calendar.current.date(byAdding: .day, value: -settings.clipsManagerArchiveAfterDays, to: Date()) ?? .distantPast
        for directory in directories {
            let archiveDirectory = directory.appendingPathComponent("Archive", isDirectory: true)
            try? FileManager.default.createDirectory(at: archiveDirectory, withIntermediateDirectories: true)

            let candidates = filesInDirectory(directory).filter { url in
                let created = (try? url.resourceValues(forKeys: [.creationDateKey]).creationDate) ?? .distantFuture
                return created < cutoff
            }

            for url in candidates {
                let targetURL = uniqueArchivedURL(in: archiveDirectory, originalName: url.lastPathComponent)
                do {
                    try FileManager.default.moveItem(at: url, to: targetURL)
                    // Imported sources have no export link, but must follow the move too.
                    if ClipItem(url: targetURL)?.type == .video {
                        _ = try StudioProjectStore.shared.updateExportPath(from: url.path, to: targetURL.path)
                    }
                } catch {
                    SaveService.shared.showError("Could not archive \(url.lastPathComponent): \(error.localizedDescription)")
                }
            }
        }
    }

    private func uniqueArchivedURL(in directory: URL, originalName: String) -> URL {
        let initial = directory.appendingPathComponent(originalName)
        if !FileManager.default.fileExists(atPath: initial.path) {
            return initial
        }

        let ext = initial.pathExtension
        let stem = initial.deletingPathExtension().lastPathComponent
        var suffix = 2
        while true {
            let candidateName = ext.isEmpty ? "\(stem) \(suffix)" : "\(stem) \(suffix).\(ext)"
            let candidateURL = directory.appendingPathComponent(candidateName)
            if !FileManager.default.fileExists(atPath: candidateURL.path) {
                return candidateURL
            }
            suffix += 1
        }
    }

    // MARK: - Thumbnails

    private func loadThumbnails() {
        let items = self.clips
        for item in items {
            let url = item.url
            let type = item.type
            let itemID = item.id
            DispatchQueue.global(qos: .utility).async { [weak self] in
                let image: NSImage?
                switch type {
                case .screenshot, .gif:
                    image = NSImage(contentsOf: url)
                case .video:
                    let asset = AVURLAsset(url: url)
                    let generator = AVAssetImageGenerator(asset: asset)
                    generator.appliesPreferredTrackTransform = true
                    // 2x the 220×135 grid tile so thumbnails stay crisp on Retina displays.
                    generator.maximumSize = CGSize(width: 440, height: 270)
                    let time = CMTime(seconds: 0, preferredTimescale: 600)
                    var generatedImage: CGImage?
                    let semaphore = DispatchSemaphore(value: 0)
                    generator.generateCGImagesAsynchronously(forTimes: [NSValue(time: time)]) { _, cgImage, _, result, _ in
                        if result == .succeeded {
                            generatedImage = cgImage
                        }
                        semaphore.signal()
                    }
                    _ = semaphore.wait(timeout: .now() + 2)
                    if let cgImage = generatedImage {
                        image = NSImage(cgImage: cgImage, size: NSSize(width: cgImage.width, height: cgImage.height))
                    } else {
                        image = nil
                    }
                }
                DispatchQueue.main.async { [weak self] in
                    self?.thumbnails[itemID] = image
                }
            }
        }
    }

    // MARK: - Actions

    /// Moves clips to the Trash. A clip that can't be moved stays in the library,
    /// and one error is shown for the whole batch.
    func delete(_ items: [ClipItem]) {
        var failures: [Error] = []
        for item in items {
            do {
                var trashedURL: NSURL?
                try FileManager.default.trashItem(at: item.url, resultingItemURL: &trashedURL)
                clips.removeAll { $0.id == item.id }
                thumbnails.removeValue(forKey: item.id)
                selectedClipIDs.remove(item.id)
                if inspectedClipID == item.id {
                    inspectedClipID = nil
                }
                metadataStore.remove(path: item.filePath)
                metadataByPath.removeValue(forKey: item.filePath)
            } catch {
                failures.append(error)
            }
        }
        guard let firstFailure = failures.first else { return }
        if failures.count == 1 {
            SaveService.shared.showError("Could not move the clip to the Trash: \(firstFailure.localizedDescription)")
        } else {
            SaveService.shared.showError("Could not move \(failures.count) clips to the Trash: \(firstFailure.localizedDescription)")
        }
    }

    @discardableResult
    func copyToClipboard(_ item: ClipItem) -> Bool {
        switch item.type {
        case .screenshot:
            guard let image = ImagePixelDensity.loadImage(contentsOf: item.url) else {
                SaveService.shared.showError("Could not prepare the screenshot for the clipboard.")
                return false
            }
            guard SaveService.shared.copyImageToClipboard(image) else {
                SaveService.shared.showError("Could not copy the screenshot to the clipboard.")
                return false
            }
            return true
        case .video, .gif:
            let pasteboard = NSPasteboard.general
            pasteboard.clearContents()
            guard pasteboard.writeObjects([item.url as NSURL]) else {
                SaveService.shared.showError("Could not copy the clip to the clipboard.")
                return false
            }
            return true
        }
    }

    func revealInFinder(_ item: ClipItem) {
        NSWorkspace.shared.activateFileViewerSelecting([item.url])
    }

    func displayName(for item: ClipItem) -> String {
        let customName = metadataByPath[item.filePath]?.displayName?.trimmingCharacters(in: .whitespacesAndNewlines)
        if let customName, !customName.isEmpty {
            return customName
        }
        return item.url.lastPathComponent
    }

    func note(for item: ClipItem) -> String {
        metadataByPath[item.filePath]?.notes ?? ""
    }

    /// The link a clip got when it was uploaded by an earlier version, kept so it can still be
    /// copied or opened. New clips never get one.
    func uploadLink(for item: ClipItem) -> String? {
        guard let link = metadataByPath[item.filePath]?.uploadcareURL?
            .trimmingCharacters(in: .whitespacesAndNewlines), !link.isEmpty else { return nil }
        return link
    }

    @discardableResult
    func copyUploadLink(_ item: ClipItem) -> Bool {
        guard let link = uploadLink(for: item) else {
            SaveService.shared.showError("This clip has no upload link.")
            return false
        }
        guard SaveService.shared.copyTextToClipboard(link) else {
            SaveService.shared.showError("Could not copy the upload link to the clipboard.")
            return false
        }
        return true
    }

    func isFavorite(_ item: ClipItem) -> Bool {
        metadataByPath[item.filePath]?.isFavorite ?? false
    }

    func tags(for item: ClipItem) -> [String] {
        metadataByPath[item.filePath]?.tags ?? []
    }

    func autoTags(for item: ClipItem) -> [String] {
        var tags: [String] = []
        tags.append(item.type.rawValue)

        let hour = Calendar.current.component(.hour, from: item.date)
        switch hour {
        case 5..<12: tags.append("morning")
        case 12..<17: tags.append("afternoon")
        case 17..<21: tags.append("evening")
        default: tags.append("night")
        }

        let weekday = Calendar.current.component(.weekday, from: item.date)
        tags.append((weekday == 1 || weekday == 7) ? "weekend" : "weekday")

        switch item.fileSize {
        case ..<102_400: tags.append("small")
        case 102_400..<5_242_880: tags.append("medium")
        default: tags.append("large")
        }

        return tags
    }

    func allTags(for item: ClipItem) -> [String] {
        tags(for: item) + autoTags(for: item)
    }

    func setDisplayName(_ item: ClipItem, name: String) {
        metadataStore.upsert(path: item.filePath) { metadata in
            let trimmedName = name.trimmingCharacters(in: .whitespacesAndNewlines)
            metadata.displayName = trimmedName.isEmpty ? nil : trimmedName
        }
        metadataByPath = metadataStore.metadataMap()
    }

    func toggleFavorite(_ item: ClipItem) {
        metadataStore.upsert(path: item.filePath) { metadata in
            metadata.isFavorite.toggle()
        }
        metadataByPath = metadataStore.metadataMap()
    }

    func setTags(_ item: ClipItem, tags: [String]) {
        metadataStore.upsert(path: item.filePath) { metadata in
            metadata.tags = tags
        }
        metadataByPath = metadataStore.metadataMap()
    }

    func setNotes(_ item: ClipItem, notes: String) {
        metadataStore.upsert(path: item.filePath) { metadata in
            metadata.notes = notes
        }
        metadataByPath = metadataStore.metadataMap()
    }

    func collection(for item: ClipItem) -> String {
        metadataByPath[item.filePath]?.collection ?? ""
    }

    func setCollection(_ item: ClipItem, collection: String) {
        metadataStore.upsert(path: item.filePath) { metadata in
            let trimmed = collection.trimmingCharacters(in: .whitespacesAndNewlines)
            metadata.collection = trimmed.isEmpty ? nil : trimmed
        }
        metadataByPath = metadataStore.metadataMap()
    }

    var availableTags: [String] {
        let userTags = clips.flatMap { self.tags(for: $0) }
        let autoTags = clips.flatMap { self.autoTags(for: $0) }
        return Array(Set(userTags + autoTags)).sorted()
    }

    var availableCollections: [String] {
        let values = clips.map { collection(for: $0) }.filter { !$0.isEmpty }
        return Array(Set(values)).sorted()
    }

    func isSelected(_ item: ClipItem) -> Bool {
        selectedClipIDs.contains(item.id)
    }

    func toggleSelection(_ item: ClipItem) {
        if selectedClipIDs.contains(item.id) {
            selectedClipIDs.remove(item.id)
        } else {
            selectedClipIDs.insert(item.id)
        }
    }

    func clearSelection() {
        selectedClipIDs.removeAll()
    }

    func selectAllVisible() {
        selectedClipIDs = Set(filteredSortedClips.map(\.id))
    }

    var canSelectAllVisible: Bool {
        let visibleIDs = Set(filteredSortedClips.map(\.id))
        return !visibleIDs.isEmpty && !visibleIDs.isSubset(of: selectedClipIDs)
    }

    var selectedItems: [ClipItem] {
        clips.filter { selectedClipIDs.contains($0.id) }
    }

    func favoriteSelected() {
        for item in selectedItems where !isFavorite(item) {
            toggleFavorite(item)
        }
    }

    func addTagToSelected(_ tag: String) {
        let cleaned = tag.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !cleaned.isEmpty else { return }
        for item in selectedItems {
            var current = tags(for: item)
            if !current.contains(cleaned) {
                current.append(cleaned)
                setTags(item, tags: current)
            }
        }
    }

    func editClip(_ item: ClipItem) {
        switch item.type {
        case .screenshot:
            presentScreenshotEditor(item)
        case .video:
            presentVideoTrimmer(item)
        case .gif:
            presentGifTrimmer(item)
        }
    }

    private func presentScreenshotEditor(_ item: ClipItem) {
        ScreenshotEditorRegistry.shared.present(imageURL: item.url) { [weak self] _ in
            DispatchQueue.main.async {
                self?.load()
            }
        }
    }

    private func presentVideoTrimmer(_ item: ClipItem) {
        if VideoTrimmerWindow.focusReturningEditor(for: item.url) { return }
        var windowRef: VideoTrimmerWindow?
        let window = VideoTrimmerWindow(videoURL: item.url) { [weak self] result in
            if let editedURL = result.editedURL {
                SaveService.shared.handleSavedFile(url: editedURL, type: .video, detail: "New copy. Original kept unchanged.")
            }
            DispatchQueue.main.async {
                if let windowRef {
                    self?.releaseEditorWindow(windowRef)
                }
                self?.load()
            }
        }
        windowRef = window
        retainEditorWindow(window)
    }

    private func presentGifTrimmer(_ item: ClipItem) {
        let outputURL = GifTrimmerViewModel.trimmedCopyURL(for: item.url)
        var windowRef: GifTrimmerWindow?
        let window = GifTrimmerWindow(outputURL: outputURL, sourceURL: item.url, defaultFrameDelay: 0.08) { [weak self] result in
            if let result {
                SaveService.shared.handleSavedFile(url: result, type: .gif)
            }
            DispatchQueue.main.async {
                if let windowRef {
                    self?.releaseEditorWindow(windowRef)
                }
                self?.load()
            }
        }
        windowRef = window
        retainEditorWindow(window)
    }

    private func retainEditorWindow(_ window: NSWindow) {
        editorWindows.append(window)
        DispatchQueue.main.async {
            WindowPresenter.shared.present(window)
        }
    }

    private func releaseEditorWindow(_ window: NSWindow) {
        editorWindows.removeAll { $0 === window }
    }

    private func matchesSearch(item: ClipItem, query: String) -> Bool {
        let loweredQuery = query.lowercased()
        let tokens = loweredQuery.split(separator: " ").map(String.init)
        let itemTags = allTags(for: item)
        let itemNote = note(for: item).lowercased()
        let itemName = displayName(for: item).lowercased()

        for token in tokens where token.contains(":") {
            if token.hasPrefix("type:") {
                let value = String(token.dropFirst(5))
                if value == "video" && item.type != .video { return false }
                if value == "gif" && item.type != .gif { return false }
                if (value == "shot" || value == "screenshot" || value == "image") && item.type != .screenshot { return false }
            } else if token.hasPrefix("tag:") {
                let value = String(token.dropFirst(4))
                if !itemTags.contains(where: { $0.lowercased() == value }) { return false }
            }
        }

        if loweredQuery.contains("fav") || loweredQuery.contains("favorite") {
            if !isFavorite(item) { return false }
        }

        if loweredQuery.contains("today") && !Calendar.current.isDateInToday(item.date) {
            return false
        }

        let plainTerms = tokens.filter { !$0.contains(":") }
        if plainTerms.isEmpty { return true }

        let searchable = [itemName, item.url.lastPathComponent.lowercased(), itemTags.joined(separator: " ").lowercased(), itemNote]
            .joined(separator: " ")
        return plainTerms.allSatisfy { searchable.localizedCaseInsensitiveContains($0) }
    }
}

// MARK: - Delete Key

/// The Clips Library window, kept so delete prompts can open as a sheet on it.
private final class ClipsLibraryWindowLink {
    weak var window: NSWindow?
}

/// Handles ⌘⌫ in the Clips Library window. A local monitor sees the key before any key
/// equivalent, so it can leave the key to a focused text field (search, tag, notes, rename),
/// where ⌘⌫ deletes to the start of the line.
private struct ClipsLibraryDeleteKeyMonitor: NSViewRepresentable {
    let windowLink: ClipsLibraryWindowLink
    /// Returns false when there is nothing to delete, so the key passes through.
    let onCommandDelete: () -> Bool

    final class Coordinator {
        var monitor: Any?
        var onCommandDelete: () -> Bool = { false }
    }

    final class WindowTrackingView: NSView {
        var windowLink: ClipsLibraryWindowLink?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let window {
                windowLink?.window = window
            }
        }
    }

    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeNSView(context: Context) -> WindowTrackingView {
        let view = WindowTrackingView()
        view.windowLink = windowLink
        let coordinator = context.coordinator
        coordinator.onCommandDelete = onCommandDelete
        coordinator.monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak view, weak coordinator] event in
            guard let view, let coordinator, let window = view.window, event.window === window,
                  window.attachedSheet == nil,
                  event.keyCode == 51, // Delete (Backspace)
                  event.modifierFlags.intersection([.command, .option, .control, .shift]) == .command,
                  !(window.firstResponder is NSText) else { return event }
            if event.isARepeat { return nil }
            return coordinator.onCommandDelete() ? nil : event
        }
        return view
    }

    func updateNSView(_ view: WindowTrackingView, context: Context) {
        view.windowLink = windowLink
        context.coordinator.onCommandDelete = onCommandDelete
    }

    static func dismantleNSView(_ view: WindowTrackingView, coordinator: Coordinator) {
        if let monitor = coordinator.monitor { NSEvent.removeMonitor(monitor) }
        coordinator.monitor = nil
    }
}

// MARK: - Clips Library Content View

private struct ClipsManagerContentView: View {
    @ObservedObject private var settings = CaptureSettings.shared
    @StateObject private var viewModel = ClipsViewModel()
    @StateObject private var studioLibrary = StudioLibraryProjects()
    @StateObject private var copyFeedback = CopyFeedback()
    @State private var renameClip: ClipItem?
    @State private var tagEditorClip: ClipItem?
    @State private var notesClip: ClipItem?
    @State private var collectionClip: ClipItem?
    @State private var batchTag = ""
    @State private var showLibrarySettings = false
    @State private var sidebarVisibility: NavigationSplitViewVisibility = .automatic
    @State private var windowLink = ClipsLibraryWindowLink()
    @State private var showStudio = false
    @State private var studioSearch = ""
    @ObservedObject private var studioReveal = StudioLibraryReveal.shared
    @ObservedObject private var librarySettingsReveal = ClipsLibrarySettingsReveal.shared

    private enum SidebarSelection: Hashable {
        case collection(ClipsViewModel.SmartCollection)
        case studio
    }

    private var sidebarSelection: Binding<SidebarSelection?> {
        Binding(
            get: { showStudio ? .studio : .collection(viewModel.smartCollection) },
            set: { selection in
                switch selection {
                case .studio:
                    studioLibrary.refresh(invalidate: !showStudio)
                    showStudio = true
                case .collection(let collection):
                    showStudio = false
                    viewModel.smartCollection = collection
                case nil:
                    break
                }
            }
        )
    }

    private let gridColumns = [
        GridItem(.adaptive(minimum: 220, maximum: 220), spacing: 12)
    ]

    var body: some View {
        NavigationSplitView(columnVisibility: $sidebarVisibility) {
            sidebar
                .navigationSplitViewColumnWidth(min: 170, ideal: 210, max: 280)
        } detail: {
            VStack(spacing: 0) {
                if !showStudio && viewModel.selectionMode {
                    batchToolbar
                }
                if showStudio {
                    studioContent
                } else {
                    content
                }
            }
            .copyToast(copyFeedback)
            .inspector(isPresented: Binding(
                get: { !showStudio && settings.clipsManagerShowInspector },
                set: { if !showStudio { settings.clipsManagerShowInspector = $0 } }
            )) {
                ClipInspectorView(
                    viewModel: viewModel,
                    copyFeedback: copyFeedback,
                    item: viewModel.inspectedItem,
                    onEditMedia: { item in viewModel.editClip(item) },
                    onReveal: { item in viewModel.revealInFinder(item) },
                    onCopy: { item, source in copy(.clip, item, from: source) },
                    onDelete: { item in requestDelete(item) },
                    onCopyUploadLink: { item, source in copy(.link, item, from: source) }
                )
                .inspectorColumnWidth(min: 280, ideal: 320, max: 440)
            }
        }
        .searchable(text: showStudio ? $studioSearch : $viewModel.searchText, placement: .toolbar, prompt: showStudio ? "Search Studio projects" : "Search names, tags, notes")
        .navigationSubtitle(countSubtitle)
        .toolbar {
            ToolbarItemGroup(placement: .primaryAction) {
                if !showStudio {
                // Sort & Filter menu
                Menu {
                    Picker("Sort", selection: $viewModel.sortOption) {
                        ForEach(ClipsViewModel.SortOption.allCases, id: \.self) { opt in
                            Text(opt.rawValue).tag(opt)
                        }
                    }

                    Divider()

                    Picker("Type", selection: $viewModel.filterType) {
                        ForEach(ClipsViewModel.FilterType.allCases, id: \.self) { type in
                            Text(type.rawValue).tag(type)
                        }
                    }

                    Divider()

                    Picker("Date", selection: $viewModel.dateFilter) {
                        ForEach(ClipsViewModel.DateFilter.allCases, id: \.self) { opt in
                            Text(opt.rawValue).tag(opt)
                        }
                    }

                    Divider()

                    Picker("Tag", selection: $viewModel.selectedTag) {
                        Text("All Tags").tag("")
                        ForEach(viewModel.availableTags, id: \.self) { tag in
                            Text(tag).tag(tag)
                        }
                    }
                } label: {
                    Label("Sort & Filter", systemImage: "line.3.horizontal.decrease.circle")
                }

                if viewModel.hasActiveFilters {
                    Button {
                        viewModel.clearFilters()
                    } label: {
                        Image(systemName: "xmark.circle.fill")
                    }
                    .help("Clear filters")
                    .accessibilityLabel("Clear filters")
                    .accessibilityHint("Resets search, type, date, tag, and collection filters.")
                }

                // View mode toggle
                Picker(selection: $viewModel.viewMode) {
                    Image(systemName: "square.grid.2x2").tag(ClipsViewModel.ViewMode.grid)
                    Image(systemName: "list.bullet").tag(ClipsViewModel.ViewMode.list)
                } label: {
                    EmptyView()
                }
                .pickerStyle(.segmented)
                .frame(width: 64)
                .accessibilityLabel("View mode")
                .accessibilityValue(viewModel.viewMode == .grid ? "Grid" : "List")
                .help("Switch between grid and list views.")

                Button {
                    viewModel.load()
                } label: {
                    Image(systemName: "arrow.clockwise")
                }
                .help("Refresh")
                .accessibilityLabel("Refresh clips")
                .accessibilityHint("Reloads clips from disk.")

                Button(viewModel.selectionMode ? "Done" : "Select") {
                    viewModel.selectionMode.toggle()
                    if !viewModel.selectionMode {
                        viewModel.clearSelection()
                    }
                }
                .help(viewModel.selectionMode ? "Exit selection mode." : "Select multiple clips.")

                Toggle(isOn: $settings.clipsManagerShowInspector) {
                    Image(systemName: "info.circle")
                }
                .toggleStyle(.button)
                .keyboardShortcut("i", modifiers: [.command, .option])
                .help(settings.clipsManagerShowInspector ? "Hide the details pane (⌥⌘I)" : "Show the details pane (⌥⌘I)")
                .accessibilityLabel("Details pane")
                .accessibilityValue(settings.clipsManagerShowInspector ? "Shown" : "Hidden")
                .accessibilityHint("Shows a pane with a preview and editable details for the selected clip.")
                }

                Button {
                    showLibrarySettings = true
                } label: {
                    Image(systemName: "gearshape")
                }
                .help("Clip Manager settings")
                .accessibilityLabel("Clip Manager settings")
            }
        }
        .onAppear {
            viewModel.applyStatePreferences()
            viewModel.load()
            revealPendingStudioProject()
        }
        .onChange(of: studioReveal.pendingName) { _, _ in revealPendingStudioProject() }
        .onChange(of: librarySettingsReveal.isPending, initial: true) { _, isPending in
            guard isPending else { return }
            librarySettingsReveal.isPending = false
            showLibrarySettings = true
        }
        .onReceive(NotificationCenter.default.publisher(for: .studioProjectsDidChange).receive(on: DispatchQueue.main)) { _ in
            if showStudio { studioLibrary.refresh() }
        }
        .task(id: settings.clipsManagerAutoRefreshSeconds) {
            let interval = settings.clipsManagerAutoRefreshSeconds
            guard interval > 0 else { return }
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: UInt64(interval) * 1_000_000_000)
                if Task.isCancelled { break }
                await MainActor.run {
                    viewModel.load()
                }
            }
        }
        .sheet(isPresented: $showLibrarySettings) {
            ClipManagerSettingsView(onRunArchiveNow: {
                viewModel.archiveOldClipsNow()
            })
                .frame(width: 500, height: 460)
        }
        .sheet(item: $renameClip) { item in
            ClipRenamePopover(
                currentName: viewModel.displayName(for: item),
                onSave: { newName in
                    viewModel.setDisplayName(item, name: newName)
                    renameClip = nil
                },
                onCancel: {
                    renameClip = nil
                }
            )
        }
        .sheet(item: $tagEditorClip) { item in
            ClipTagEditorPopover(
                initialTags: viewModel.tags(for: item),
                onSave: { tags in
                    viewModel.setTags(item, tags: tags)
                    tagEditorClip = nil
                },
                onCancel: {
                    tagEditorClip = nil
                }
            )
        }
        .sheet(item: $notesClip) { item in
            ClipNotesPopover(
                initialNotes: viewModel.note(for: item),
                onSave: { notes in
                    viewModel.setNotes(item, notes: notes)
                    notesClip = nil
                },
                onCancel: {
                    notesClip = nil
                }
            )
        }
        .sheet(item: $collectionClip) { item in
            ClipCollectionPopover(
                initialCollection: viewModel.collection(for: item),
                suggestions: viewModel.availableCollections,
                onSave: { value in
                    viewModel.setCollection(item, collection: value)
                    collectionClip = nil
                },
                onCancel: {
                    collectionClip = nil
                }
            )
        }
        .background(ClipsLibraryDeleteKeyMonitor(windowLink: windowLink, onCommandDelete: { deleteFromKeyboard() }))
    }

    // MARK: - Copy

    /// Copies a clip or its upload link, then confirms it: on the copy button that was clicked,
    /// or with a toast for a menu item.
    private func copy(_ kind: ClipCopyKind, _ item: ClipItem, from source: ClipCopySource) {
        let copied = kind == .clip ? viewModel.copyToClipboard(item) : viewModel.copyUploadLink(item)
        guard copied else { return }
        switch source {
        case .menu:
            copyFeedback.showToast(kind == .clip ? String(localized: "Copied") : String(localized: "Copied link"))
        case .row, .inspector:
            copyFeedback.didCopy(CopyFeedback.clipKey(kind, item, from: source))
        }
    }

    // MARK: - Delete

    private func requestDelete(_ item: ClipItem) {
        confirmAndDelete(
            [item],
            title: "Move “\(item.url.lastPathComponent)” to the Trash?",
            message: "You can restore it from the Trash in Finder."
        )
    }

    private func requestDeleteSelection() {
        let items = viewModel.selectedItems
        confirmAndDelete(
            items,
            title: items.count == 1 ? "Move 1 clip to the Trash?" : "Move \(items.count) clips to the Trash?",
            message: items.count == 1
                ? "You can restore it from the Trash in Finder."
                : "You can restore them from the Trash in Finder."
        )
    }

    /// ⌘⌫ moves the selected clips to the Trash in selection mode, otherwise the highlighted
    /// clip shown in the details pane. Returns false when there is nothing to delete so the key passes through.
    private func deleteFromKeyboard() -> Bool {
        guard !showStudio else { return false }
        if viewModel.selectionMode, !viewModel.selectedItems.isEmpty {
            requestDeleteSelection()
            return true
        }
        guard let item = viewModel.inspectedItem else { return false }
        requestDelete(item)
        return true
    }

    /// Asks first when "Always confirm delete" is on. The items are captured now because a
    /// refresh can replace the selection while the prompt is open.
    private func confirmAndDelete(_ items: [ClipItem], title: String, message: String) {
        guard !items.isEmpty else { return }
        guard ClipDeletePrompt.shouldAsk(confirmDelete: settings.clipsManagerConfirmDelete) else {
            viewModel.delete(items)
            return
        }

        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = title
        alert.informativeText = message
        // Cancel comes first so it is the default button: Return or Space never deletes.
        let cancel = alert.addButton(withTitle: "Cancel")
        alert.addButton(withTitle: "Move to Trash")
        alert.showsSuppressionButton = true
        alert.suppressionButton?.title = "Don’t ask again"
        alert.layout()
        alert.window.initialFirstResponder = cancel

        let model = viewModel
        let captureSettings = settings
        if let window = windowLink.window, window.isVisible, window.attachedSheet == nil {
            Task { @MainActor in
                let response = await alert.beginSheetModal(for: window)
                Self.finishDeletePrompt(alert, response: response, items: items, viewModel: model, settings: captureSettings)
            }
        } else {
            Self.finishDeletePrompt(alert, response: alert.runModal(), items: items, viewModel: model, settings: captureSettings)
        }
    }

    @MainActor
    private static func finishDeletePrompt(
        _ alert: NSAlert,
        response: NSApplication.ModalResponse,
        items: [ClipItem],
        viewModel: ClipsViewModel,
        settings: CaptureSettings
    ) {
        let outcome = ClipDeletePrompt.resolve(
            confirmed: response == .alertSecondButtonReturn,
            suppress: alert.suppressionButton?.state == .on
        )
        if !outcome.confirmDelete {
            settings.clipsManagerConfirmDelete = false
        }
        if outcome.delete {
            viewModel.delete(items)
        }
    }

    /// Selects the clip for the inspector and makes sure the pane is visible.
    private func openDetails(for item: ClipItem) {
        viewModel.inspect(item)
        if !settings.clipsManagerShowInspector {
            settings.clipsManagerShowInspector = true
        }
    }

    private func colorForTag(_ tag: String) -> Color {
        let palette: [Color] = [.blue, .purple, .pink, .orange, .green, .teal, .indigo]
        let hash = tag.unicodeScalars.reduce(0) { $0 + Int($1.value) }
        return palette[hash % palette.count]
    }

    private var countSubtitle: String {
        if showStudio { return "Studio" }
        let visible = viewModel.filteredSortedClips.count
        let total = viewModel.clips.count
        if total == 0 { return "" }
        if visible == total { return clipCountLabel(total) }
        return "\(visible) of \(total) clips"
    }

    private func clipCountLabel(_ count: Int) -> String {
        count == 1 ? "1 clip" : "\(count) clips"
    }

    private var studioContent: some View {
        let query = studioSearch.trimmingCharacters(in: .whitespacesAndNewlines)
        let projects = StudioProjectSummary.libraryProjects(from: studioLibrary.listing.summaries, matching: query)
        let unreadable = studioLibrary.listing.unreadable.filter { _ in
            query.isEmpty || "Unreadable Project".localizedStandardContains(query)
        }
        return VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("Studio Projects").font(.title2.weight(.semibold))
                Spacer()
                Button {
                    studioLibrary.refresh()
                } label: {
                    Label("Refresh", systemImage: "arrow.clockwise")
                }
                .disabled(studioLibrary.isLoading)
            }
            if let error = studioLibrary.loadError {
                Text(error).foregroundStyle(.secondary)
            } else if studioLibrary.isLoading && studioLibrary.listing.summaries.isEmpty && studioLibrary.listing.unreadable.isEmpty {
                ProgressView("Loading Studio projects…")
            } else if projects.isEmpty && unreadable.isEmpty {
                Text(query.isEmpty ? "No Studio projects yet." : "No Studio projects match your search.")
                    .foregroundStyle(.secondary)
            } else {
                List {
                    ForEach(projects, id: \.id) { project in
                        let date = project.lastUsedAt.formatted(date: .abbreviated, time: .shortened)
                        let continues = project.isPlanned && project.openSegmentCount > 0
                        HStack {
                            VStack(alignment: .leading, spacing: 4) {
                                HStack(spacing: 6) {
                                    Text(project.libraryName)
                                    if project.isPlanned {
                                        Text("Planned")
                                            .font(.caption2.weight(.semibold))
                                            .padding(.horizontal, 6)
                                            .padding(.vertical, 1)
                                            .background(Color.accentColor.opacity(0.15), in: Capsule())
                                            .foregroundStyle(Color.accentColor)
                                    }
                                }
                                .accessibilityElement(children: .combine)
                                Text(project.libraryDetail(date: date))
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                if !project.sourceExists && !project.isPlanOnly {
                                    Text("Recording is missing.").font(.caption).foregroundStyle(.secondary)
                                }
                            }
                            Spacer()
                            Button(continues ? "Continue" : "Open in Studio") {
                                StudioWindowRegistry.shared.open(projectID: project.id)
                            }
                            .help(continues ? "Open the plan on its next segment to record" : "Open the project in Studio")
                            .accessibilityLabel(continues
                                ? "Continue \(project.libraryName), \(date), in Studio"
                                : "Open \(project.libraryName), \(date), in Studio")
                            studioRowActions(id: project.id, name: project.libraryName, date: project.lastUsedAt,
                                             deletionNote: project.takeDeletionNote)
                        }
                    }
                    ForEach(unreadable, id: \.id) { project in
                        HStack {
                            VStack(alignment: .leading, spacing: 4) {
                                Text("Unreadable Project")
                                Text("Studio cannot read this project from \(project.createdAt.formatted(date: .abbreviated, time: .shortened)). It may be damaged or made by a newer version.")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                            Spacer()
                            studioRowActions(id: project.id, name: "Unreadable Project", date: project.createdAt)
                        }
                    }
                }
                .buttonStyle(.bordered)
            }
            Spacer(minLength: 0)
        }
        .padding()
    }

    private func revealPendingStudioProject() {
        guard let name = studioReveal.pendingName else { return }
        studioReveal.pendingName = nil
        studioLibrary.refresh(invalidate: true)
        showStudio = true
        studioSearch = name
    }

    @ViewBuilder
    private func studioRowActions(id: String, name: String, date: Date, deletionNote: String? = nil) -> some View {
        let label = "\(name), \(date.formatted(date: .abbreviated, time: .shortened))"
        Button {
            do { try StudioMaintenance.openLibraryFolder(id: id) }
            catch { SaveService.shared.showError(error.localizedDescription) }
        } label: { Image(systemName: "folder") }
        .help("Open project folder in Finder")
        .accessibilityLabel("Open folder for \(label)")

        Button {
            let alert = NSAlert()
            alert.alertStyle = .warning
            alert.messageText = "Delete “\(name)”?"
            alert.informativeText = "The recording and edits in Tiny Clips Studio will be permanently deleted. Exported videos and separately saved project folders are kept."
                + (deletionNote.map { " " + $0 } ?? "")
            let cancel = alert.addButton(withTitle: "Cancel")
            alert.addButton(withTitle: "Delete")
            alert.layout()
            alert.window.initialFirstResponder = cancel
            guard alert.runModal() == .alertSecondButtonReturn else { return }
            Task {
                do { try await StudioMaintenance.deleteLibraryProject(id: id) }
                catch { SaveService.shared.showError(error.localizedDescription) }
            }
        } label: { Image(systemName: "trash") }
        .help("Delete project from Studio")
        .accessibilityLabel("Delete \(label) from Studio")
    }

    // MARK: - Sidebar

    private var sidebar: some View {
        List(selection: sidebarSelection) {
            Section("Smart Collections") {
                ForEach(ClipsViewModel.SmartCollection.allCases, id: \.self) { collection in
                    Label(collection.rawValue, systemImage: collection.icon)
                        .badge(viewModel.count(for: collection))
                        .tag(SidebarSelection.collection(collection))
                        .accessibilityLabel("\(collection.rawValue), \(clipCountLabel(viewModel.count(for: collection)))")
                }
            }

            Section("Studio") {
                Label("Projects", systemImage: "square.stack.3d.up")
                    .tag(SidebarSelection.studio)
            }

            if !viewModel.availableCollections.isEmpty {
                Section("Collections") {
                    Button {
                        showStudio = false
                        viewModel.selectedCollection = ""
                    } label: {
                        Label("All", systemImage: "folder")
                    }
                    .buttonStyle(.plain)
                    .foregroundStyle(viewModel.selectedCollection.isEmpty ? .primary : .secondary)

                    ForEach(viewModel.availableCollections, id: \.self) { collection in
                        Button {
                            showStudio = false
                            viewModel.selectedCollection = collection
                        } label: {
                            Label(collection, systemImage: "folder.fill")
                        }
                        .buttonStyle(.plain)
                        .foregroundStyle(viewModel.selectedCollection == collection ? .primary : .secondary)
                    }
                }
            }

            if !viewModel.availableTags.isEmpty {
                Section("Tags") {
                    Button {
                        showStudio = false
                        viewModel.selectedTag = ""
                    } label: {
                        HStack(spacing: 8) {
                            Label("All Tags", systemImage: "tag")
                            Spacer(minLength: 0)
                        }
                        .padding(.horizontal, 8)
                        .padding(.vertical, 4)
                        .background(
                            viewModel.selectedTag.isEmpty ? Color.accentColor.opacity(0.24) : Color.clear,
                            in: Capsule()
                        )
                    }
                    .buttonStyle(.plain)
                    .foregroundStyle(viewModel.selectedTag.isEmpty ? Color.accentColor : .secondary)

                    ForEach(viewModel.availableTags, id: \.self) { tag in
                        Button {
                            showStudio = false
                            viewModel.selectedTag = tag
                        } label: {
                            HStack(spacing: 8) {
                                Circle()
                                    .fill(colorForTag(tag))
                                    .frame(width: 8, height: 8)
                                Text(tag)
                                Spacer(minLength: 0)
                            }
                            .padding(.horizontal, 8)
                            .padding(.vertical, 4)
                            .background(
                                viewModel.selectedTag == tag ? Color.accentColor.opacity(0.24) : Color.clear,
                                in: Capsule()
                            )
                        }
                        .buttonStyle(.plain)
                        .foregroundStyle(viewModel.selectedTag == tag ? Color.accentColor : .secondary)
                    }
                }
            }
        }
        .listStyle(.sidebar)
    }

    // MARK: - Batch Toolbar

    private var batchToolbar: some View {
        HStack(spacing: 8) {
            Text("\(viewModel.selectedItems.count) selected")
                .font(.caption)
                .foregroundStyle(.secondary)

            Spacer()

            Button("Select All") { viewModel.selectAllVisible() }
                .disabled(!viewModel.canSelectAllVisible)
            Button("Favorite") { viewModel.favoriteSelected() }
                .disabled(viewModel.selectedItems.isEmpty)
            Button("Delete", role: .destructive) {
                requestDeleteSelection()
            }
                .disabled(viewModel.selectedItems.isEmpty)
                .help("Move selected clips to the Trash (⌘⌫)")

            TextField("Tag", text: $batchTag)
                .textFieldStyle(.roundedBorder)
                .frame(width: 100)
            Button("Add Tag") {
                viewModel.addTagToSelected(batchTag)
                batchTag = ""
            }
            .disabled(viewModel.selectedItems.isEmpty || batchTag.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 6)
        .background(.quaternary.opacity(0.5))
    }

    // MARK: - Content

    @ViewBuilder
    private var content: some View {
        if viewModel.isLoading {
            ProgressView("Loading clips…")
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else if viewModel.filteredSortedClips.isEmpty {
            emptyState
        } else {
            switch viewModel.viewMode {
            case .grid:
                gridContent
            case .list:
                listContent
            }
        }
    }

    private var emptyState: some View {
        VStack(spacing: 12) {
            Image(systemName: viewModel.hasActiveFilters ? "magnifyingglass" : "photo.on.rectangle")
                .font(.system(size: 40))
                .foregroundStyle(.secondary)
            Text(viewModel.hasActiveFilters ? "No clips match your filters" : "No clips yet")
                .font(.headline)
                .foregroundStyle(.secondary)
            if viewModel.hasActiveFilters {
                Text("Try a different search, or clear the filters to see everything.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 300)
                Button("Clear Filters") { viewModel.clearFilters() }
                    .keyboardShortcut(.cancelAction)
            } else {
                Text("Captures will appear here after you take screenshots, record videos, or create GIFs.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 300)
                Button("Open Save Folder") {
                    NSWorkspace.shared.open(SaveService.shared.outputDirectoryURL(for: .screenshot))
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .accessibilityElement(children: .contain)
    }

    /// The action for a video: its project, or a new one made from the video.
    private func openInStudioAction(for item: ClipItem) -> (() -> Void)? {
        guard item.type == .video else { return nil }
        return { viewModel.openInStudio(item) }
    }

    // MARK: - Grid View

    private var gridContent: some View {
        ScrollView {
            LazyVGrid(columns: gridColumns, spacing: 12) {
                ForEach(viewModel.filteredSortedClips) { item in
                    ClipGridCell(
                        item: item,
                        title: viewModel.displayName(for: item),
                        tags: viewModel.tags(for: item),
                        autoTags: viewModel.autoTags(for: item),
                        notes: viewModel.note(for: item),
                        showAutoTags: settings.clipsManagerShowAutoTags,
                        showNotesPreview: settings.clipsManagerShowNotesPreview,
                        hasUploadLink: viewModel.uploadLink(for: item) != nil,
                        isFavorite: viewModel.isFavorite(item),
                        isSelectionMode: viewModel.selectionMode,
                        isSelected: viewModel.isSelected(item),
                        isInspected: viewModel.isInspected(item),
                        rowTapSelectsInSelectionMode: settings.clipsManagerSelectionRowTapSelects,
                        isCopied: copyFeedback.isCopied(.clip, item, from: .row),
                        thumbnail: viewModel.thumbnails[item.id],
                        onDelete: { requestDelete(item) },
                        onCopy: { source in copy(.clip, item, from: source) },
                        onReveal: { viewModel.revealInFinder(item) },
                        onToggleFavorite: { viewModel.toggleFavorite(item) },
                        onRename: { renameClip = item },
                        onEditTags: { tagEditorClip = item },
                        onEditNotes: { notesClip = item },
                        onEditCollection: { collectionClip = item },
                        onOpenDetails: { openDetails(for: item) },
                        onEditMedia: { viewModel.editClip(item) },
                        onOpenInStudio: openInStudioAction(for: item),
                        onCopyUploadLink: { source in copy(.link, item, from: source) },
                        onToggleSelection: { viewModel.toggleSelection(item) }
                    )
                }
            }
            .padding(16)
        }
    }

    // MARK: - List View

    private var listContent: some View {
        List(viewModel.filteredSortedClips) { item in
            ClipListRow(
                item: item,
                title: viewModel.displayName(for: item),
                tags: viewModel.tags(for: item),
                autoTags: viewModel.autoTags(for: item),
                notes: viewModel.note(for: item),
                showAutoTags: settings.clipsManagerShowAutoTags,
                showNotesPreview: settings.clipsManagerShowNotesPreview,
                showQuickActions: settings.clipsManagerShowQuickActions,
                compactDensity: settings.clipsManagerCompactListDensity,
                rowTapSelectsInSelectionMode: settings.clipsManagerSelectionRowTapSelects,
                hasUploadLink: viewModel.uploadLink(for: item) != nil,
                isFavorite: viewModel.isFavorite(item),
                isSelectionMode: viewModel.selectionMode,
                isSelected: viewModel.isSelected(item),
                isInspected: viewModel.isInspected(item),
                isCopied: copyFeedback.isCopied(.clip, item, from: .row),
                isLinkCopied: copyFeedback.isCopied(.link, item, from: .row),
                thumbnail: viewModel.thumbnails[item.id],
                onDelete: { requestDelete(item) },
                onCopy: { source in copy(.clip, item, from: source) },
                onReveal: { viewModel.revealInFinder(item) },
                onToggleFavorite: { viewModel.toggleFavorite(item) },
                onRename: { renameClip = item },
                onEditTags: { tagEditorClip = item },
                onEditNotes: { notesClip = item },
                onEditCollection: { collectionClip = item },
                onOpenDetails: { openDetails(for: item) },
                onEditMedia: { viewModel.editClip(item) },
                onOpenInStudio: openInStudioAction(for: item),
                onCopyUploadLink: { source in copy(.link, item, from: source) },
                onToggleSelection: { viewModel.toggleSelection(item) }
            )
        }
        .listStyle(.plain)
    }
}

// MARK: - Copy Feedback

/// Where a Library copy came from: a copy button flips, while a menu item shows a toast.
private enum ClipCopySource: String {
    case row
    case inspector
    case menu
}

private enum ClipCopyKind: String {
    case clip
    case link
}

private extension CopyFeedback {
    nonisolated static func clipKey(_ kind: ClipCopyKind, _ item: ClipItem, from source: ClipCopySource) -> String {
        "\(source.rawValue).\(kind.rawValue).\(item.id)"
    }

    func isCopied(_ kind: ClipCopyKind, _ item: ClipItem, from source: ClipCopySource) -> Bool {
        isCopied(CopyFeedback.clipKey(kind, item, from: source))
    }
}

// MARK: - Grid Cell

private struct ClipGridCell: View {
    let item: ClipItem
    let title: String
    let tags: [String]
    let autoTags: [String]
    let notes: String
    let showAutoTags: Bool
    let showNotesPreview: Bool
    let hasUploadLink: Bool
    let isFavorite: Bool
    let isSelectionMode: Bool
    let isSelected: Bool
    let isInspected: Bool
    let rowTapSelectsInSelectionMode: Bool
    let isCopied: Bool
    let thumbnail: NSImage?
    let onDelete: () -> Void
    let onCopy: (ClipCopySource) -> Void
    let onReveal: () -> Void
    let onToggleFavorite: () -> Void
    let onRename: () -> Void
    let onEditTags: () -> Void
    let onEditNotes: () -> Void
    let onEditCollection: () -> Void
    let onOpenDetails: () -> Void
    let onEditMedia: () -> Void
    let onOpenInStudio: (() -> Void)?
    let onCopyUploadLink: (ClipCopySource) -> Void
    let onToggleSelection: () -> Void

    @State private var isHovered = false

    var body: some View {
        VStack(spacing: 6) {
            ZStack {
                RoundedRectangle(cornerRadius: 8)
                    .fill(.quaternary)

                if let thumbnail {
                    Image(nsImage: thumbnail)
                        .resizable()
                        .scaledToFill()
                        .frame(width: 220, height: 135)
                } else {
                    Image(systemName: item.typeIcon)
                        .font(.system(size: 28))
                        .foregroundStyle(.secondary)
                }

                // Hover overlay
                if isHovered {
                    RoundedRectangle(cornerRadius: 8)
                        .fill(.black.opacity(0.4))
                    HStack(spacing: 12) {
                        cellButton(help: "Copy", action: { onCopy(.row) }) {
                            CopyFeedbackIcon(isCopied: isCopied)
                        }
                        cellButton(icon: "folder", help: "Reveal in Finder", action: onReveal)
                        cellButton(icon: "pencil", help: item.type == .screenshot ? "Edit Screenshot" : "Trim Clip", action: onEditMedia)
                        Spacer(minLength: 0)
                        cellButton(icon: "trash", help: "Move to Trash", accessibilityLabel: "Delete", action: onDelete)
                    }
                    .frame(maxWidth: .infinity)
                    .padding(.horizontal, 10)
                }
            }
            .frame(width: 220, height: 135)
            .clipShape(RoundedRectangle(cornerRadius: 8))
            .contentShape(RoundedRectangle(cornerRadius: 8))
            .overlay {
                if isInspected {
                    RoundedRectangle(cornerRadius: 8)
                        .strokeBorder(Color.accentColor, lineWidth: 2)
                }
            }
            .overlay(alignment: .topLeading) {
                Button(action: onToggleFavorite) {
                    Image(systemName: isFavorite ? "star.fill" : "star")
                        .font(.caption.weight(.bold))
                        .foregroundStyle(isFavorite ? .yellow : .white.opacity(0.85))
                        .padding(6)
                        .background(.ultraThinMaterial, in: Circle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(isFavorite ? "Remove favorite" : "Add favorite")
                .accessibilityHint("Toggles favorite state for this clip.")
                .padding(8)
            }
            .overlay(alignment: .topTrailing) {
                if isSelectionMode {
                    Button(action: onToggleSelection) {
                        Image(systemName: isSelected ? "checkmark.circle.fill" : "circle")
                            .foregroundStyle(isSelected ? .green : .white.opacity(0.9))
                            .padding(6)
                            .background(.ultraThinMaterial, in: Circle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(isSelected ? "Deselect clip" : "Select clip")
                    .accessibilityHint("Toggles clip selection.")
                    .padding(8)
                } else {
                    Text(item.typeLabel)
                        .font(.caption2.weight(.semibold))
                        .lineLimit(1)
                        .minimumScaleFactor(0.8)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(.ultraThinMaterial, in: Capsule())
                        .padding(8)
                }
            }
            .onHover { isHovered = $0 }
            .onTapGesture(count: 2) {
                if !isSelectionMode {
                    onEditMedia()
                }
            }
            .onTapGesture {
                if isSelectionMode {
                    if rowTapSelectsInSelectionMode {
                        onToggleSelection()
                    }
                } else {
                    onOpenDetails()
                }
            }

            VStack(spacing: 2) {
                Text(title)
                    .font(.caption)
                    .lineLimit(1)
                    .truncationMode(.middle)
                if !tags.isEmpty || (showAutoTags && !autoTags.isEmpty) {
                    HStack(spacing: 4) {
                        ForEach(tags.prefix(2), id: \.self) { tag in
                            Text(tag)
                                .font(.caption2)
                                .padding(.horizontal, 4)
                                .padding(.vertical, 1)
                                .background(.blue.opacity(0.15), in: Capsule())
                        }
                        if showAutoTags {
                            ForEach(autoTags.prefix(2), id: \.self) { tag in
                                Text(tag)
                                    .font(.caption2)
                                    .foregroundStyle(.tertiary)
                            }
                        }
                    }
                    .lineLimit(1)
                }
                if showNotesPreview && !notes.isEmpty {
                    Text(notes)
                        .font(.caption2)
                        .lineLimit(1)
                        .foregroundStyle(.tertiary)
                }
                Text(item.date, style: .date)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
            }
        }
        .frame(width: 220, alignment: .top)
        .accessibilityElement(children: .contain)
        .accessibilityLabel("\(title), \(item.typeLabel)")
        .accessibilityAddTraits(isInspected ? .isSelected : [])
        .contextMenu {
            Button(isFavorite ? "Remove Favorite" : "Add Favorite") { onToggleFavorite() }
            Button("Rename…") { onRename() }
            Button("Edit Tags…") { onEditTags() }
            Button("Edit Notes…") { onEditNotes() }
            Button("Set Collection…") { onEditCollection() }
            Button("Details…") { onOpenDetails() }
            Button(item.type == .screenshot ? "Edit Screenshot…" : "Trim Clip…") { onEditMedia() }
            if item.type == .screenshot {
                Button("Pin to Screen") { ScreenshotPins.shared.pin(url: item.url) }
            }
            if let onOpenInStudio {
                Button("Open in Studio…") { onOpenInStudio() }
            }
            Divider()
            Button("Open in Finder") { onReveal() }
            Button("Copy") { onCopy(.menu) }
            Divider()
            ShareLink(item: item.url) {
                Label("Share…", systemImage: "square.and.arrow.up")
            }
            if hasUploadLink {
                Divider()
                Button("Copy Upload Link") { onCopyUploadLink(.menu) }
            }
            Divider()
            Button("Delete", role: .destructive) { onDelete() }
        }
    }

    private func cellButton(icon: String, help: String, accessibilityLabel: String? = nil, action: @escaping () -> Void) -> some View {
        cellButton(help: help, accessibilityLabel: accessibilityLabel, action: action) {
            Image(systemName: icon)
        }
    }

    private func cellButton<Icon: View>(
        help: String,
        accessibilityLabel: String? = nil,
        action: @escaping () -> Void,
        @ViewBuilder label: () -> Icon
    ) -> some View {
        let icon = label()
        return Button(action: action) {
            icon
                .font(.system(size: 16, weight: .semibold))
                .foregroundStyle(.white)
                .frame(width: 32, height: 32)
                .background(.ultraThinMaterial, in: Circle())
        }
        .buttonStyle(.plain)
        .help(help)
        .accessibilityLabel(accessibilityLabel ?? help)
    }
}

// MARK: - List Row

private struct ClipListRow: View {
    let item: ClipItem
    let title: String
    let tags: [String]
    let autoTags: [String]
    let notes: String
    let showAutoTags: Bool
    let showNotesPreview: Bool
    let showQuickActions: Bool
    let compactDensity: Bool
    let rowTapSelectsInSelectionMode: Bool
    let hasUploadLink: Bool
    let isFavorite: Bool
    let isSelectionMode: Bool
    let isSelected: Bool
    let isInspected: Bool
    let isCopied: Bool
    let isLinkCopied: Bool
    let thumbnail: NSImage?
    let onDelete: () -> Void
    let onCopy: (ClipCopySource) -> Void
    let onReveal: () -> Void
    let onToggleFavorite: () -> Void
    let onRename: () -> Void
    let onEditTags: () -> Void
    let onEditNotes: () -> Void
    let onEditCollection: () -> Void
    let onOpenDetails: () -> Void
    let onEditMedia: () -> Void
    let onOpenInStudio: (() -> Void)?
    let onCopyUploadLink: (ClipCopySource) -> Void
    let onToggleSelection: () -> Void

    private static let dateFormatter: DateFormatter = {
        let f = DateFormatter()
        f.dateStyle = .medium
        f.timeStyle = .short
        return f
    }()
    private var thumbnailSize: CGSize {
        compactDensity ? CGSize(width: 52, height: 39) : CGSize(width: 60, height: 45)
    }

    var body: some View {
        HStack(spacing: 12) {
            if isSelectionMode {
                Button(action: onToggleSelection) {
                    Image(systemName: isSelected ? "checkmark.circle.fill" : "circle")
                        .foregroundStyle(isSelected ? .green : .secondary)
                }
                .buttonStyle(.plain)
                .frame(width: 22, height: 22)
                .contentShape(Rectangle())
                .accessibilityLabel(isSelected ? "Deselect clip" : "Select clip")
            }

            // Thumbnail
            ZStack {
                RoundedRectangle(cornerRadius: 6)
                    .fill(.quaternary)
                    .frame(width: thumbnailSize.width, height: thumbnailSize.height)
                if let thumbnail {
                    Image(nsImage: thumbnail)
                        .resizable()
                        .scaledToFill()
                        .frame(width: thumbnailSize.width, height: thumbnailSize.height)
                        .clipShape(RoundedRectangle(cornerRadius: 6))
                } else {
                    Image(systemName: item.typeIcon)
                        .foregroundStyle(.secondary)
                }
            }

            // Info
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(title)
                        .lineLimit(1)
                        .truncationMode(.middle)
                    if isFavorite {
                        Image(systemName: "star.fill")
                            .font(.caption)
                            .foregroundStyle(.yellow)
                    }
                }
                HStack(spacing: 8) {
                    Label(item.typeLabel, systemImage: item.typeIcon)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    Text("·")
                        .foregroundStyle(.secondary)
                    Text(Self.dateFormatter.string(from: item.date))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    Text("·")
                        .foregroundStyle(.secondary)
                    Text(item.formattedSize)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                if !tags.isEmpty || (showAutoTags && !autoTags.isEmpty) {
                    HStack(spacing: 4) {
                        ForEach(tags, id: \.self) { tag in
                            Text(tag)
                                .font(.caption2)
                                .padding(.horizontal, 4)
                                .padding(.vertical, 1)
                                .background(.blue.opacity(0.15), in: Capsule())
                        }
                        if showAutoTags {
                            ForEach(autoTags.prefix(3), id: \.self) { tag in
                                Text(tag)
                                    .font(.caption2)
                                    .foregroundStyle(.tertiary)
                            }
                        }
                    }
                    .lineLimit(1)
                }
                if showNotesPreview && !notes.isEmpty {
                    Text(notes)
                        .font(.caption2)
                        .lineLimit(1)
                        .truncationMode(.tail)
                        .foregroundStyle(.tertiary)
                }
            }

            Spacer()

            if showQuickActions {
                // Actions
                HStack(spacing: 8) {
                    Button { onToggleFavorite() } label: {
                        Image(systemName: isFavorite ? "star.fill" : "star")
                            .foregroundStyle(isFavorite ? .yellow : .secondary)
                    }
                    .buttonStyle(.borderless)
                    .help(isFavorite ? "Remove Favorite" : "Add Favorite")
                    .accessibilityLabel(isFavorite ? "Remove favorite" : "Add favorite")

                    Button { onOpenDetails() } label: {
                        Image(systemName: "info.circle")
                    }
                    .buttonStyle(.borderless)
                    .help("Details")
                    .accessibilityLabel("Show details")

                    Button { onCopy(.row) } label: {
                        CopyFeedbackIcon(isCopied: isCopied)
                    }
                    .buttonStyle(.borderless)
                    .help("Copy")
                    .accessibilityLabel("Copy clip")

                    Button { onReveal() } label: {
                        Image(systemName: "folder.badge.questionmark")
                    }
                    .buttonStyle(.borderless)
                    .help("Show in Finder")
                    .accessibilityLabel("Show in Finder")

                    ShareLink(item: item.url) {
                        Image(systemName: "square.and.arrow.up")
                    }
                    .buttonStyle(.borderless)
                    .help("Share")
                    .accessibilityLabel("Share clip")

                    if hasUploadLink {
                        Button { onCopyUploadLink(.row) } label: {
                            CopyFeedbackIcon(systemImage: "link", isCopied: isLinkCopied)
                        }
                        .buttonStyle(.borderless)
                        .help("Copy Upload Link")
                        .accessibilityLabel("Copy upload link")
                    }

                    Button(role: .destructive) { onDelete() } label: {
                        Image(systemName: "trash")
                            .foregroundStyle(.red)
                    }
                    .buttonStyle(.borderless)
                    .help("Move to Trash")
                    .accessibilityLabel("Delete clip")
                }
            }
        }
        .padding(.vertical, compactDensity ? 2 : 4)
        .padding(.horizontal, 6)
        .background(
            RoundedRectangle(cornerRadius: 6)
                .fill(isInspected ? Color.accentColor.opacity(0.12) : Color.clear)
        )
        .contentShape(Rectangle())
        .accessibilityAddTraits(isInspected ? .isSelected : [])
        .onTapGesture(count: 2) {
            if !isSelectionMode {
                onEditMedia()
            }
        }
        .onTapGesture {
            if isSelectionMode {
                if rowTapSelectsInSelectionMode {
                    onToggleSelection()
                }
            } else {
                onOpenDetails()
            }
        }
        .contextMenu {
            Button(isFavorite ? "Remove Favorite" : "Add Favorite") { onToggleFavorite() }
            Button("Rename…") { onRename() }
            Button("Edit Tags…") { onEditTags() }
            Button("Edit Notes…") { onEditNotes() }
            Button("Set Collection…") { onEditCollection() }
            Button("Details…") { onOpenDetails() }
            Button(item.type == .screenshot ? "Edit Screenshot…" : "Trim Clip…") { onEditMedia() }
            if item.type == .screenshot {
                Button("Pin to Screen") { ScreenshotPins.shared.pin(url: item.url) }
            }
            if let onOpenInStudio {
                Button("Open in Studio…") { onOpenInStudio() }
            }
            Divider()
            Button("Open in Finder") { onReveal() }
            Button("Copy") { onCopy(.menu) }
            Divider()
            ShareLink(item: item.url) {
                Label("Share…", systemImage: "square.and.arrow.up")
            }
            if hasUploadLink {
                Divider()
                Button("Copy Upload Link") { onCopyUploadLink(.menu) }
            }
            Divider()
            Button("Delete", role: .destructive) { onDelete() }
        }
    }
}

// MARK: - Metadata Popovers

private struct ClipRenamePopover: View {
    let currentName: String
    let onSave: (String) -> Void
    let onCancel: () -> Void

    @State private var newName = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Rename Clip")
                .font(.headline)
            TextField("Clip Name", text: $newName)
                .textFieldStyle(.roundedBorder)
            HStack {
                Spacer()
                Button("Cancel") { onCancel() }
                Button("Save") { onSave(newName) }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(14)
        .frame(width: 280)
        .onAppear {
            newName = currentName
        }
    }
}

private struct ClipTagEditorPopover: View {
    let initialTags: [String]
    let onSave: ([String]) -> Void
    let onCancel: () -> Void

    @State private var draftTags: [String] = []
    @State private var newTag = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Edit Tags")
                .font(.headline)

            if !draftTags.isEmpty {
                FlowTagWrap(tags: draftTags) { tag in
                    draftTags.removeAll { $0 == tag }
                }
            }

            HStack {
                TextField("Add tag", text: $newTag)
                    .textFieldStyle(.roundedBorder)
                Button("Add") {
                    addTag()
                }
                .disabled(newTag.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }

            HStack {
                Spacer()
                Button("Cancel") { onCancel() }
                Button("Save") { onSave(draftTags) }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(14)
        .frame(width: 320)
        .onAppear {
            draftTags = initialTags
        }
    }

    private func addTag() {
        let normalized = newTag
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .lowercased()
        guard !normalized.isEmpty else { return }
        if !draftTags.contains(normalized) {
            draftTags.append(normalized)
        }
        newTag = ""
    }
}

private struct FlowTagWrap: View {
    let tags: [String]
    let onRemove: (String) -> Void

    var body: some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 80), spacing: 6)], spacing: 6) {
            ForEach(tags, id: \.self) { tag in
                HStack(spacing: 6) {
                    Text(tag)
                        .lineLimit(1)
                    Button {
                        onRemove(tag)
                    } label: {
                        Image(systemName: "xmark.circle.fill")
                            .foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("Remove tag")
                }
                .font(.caption)
                .padding(.horizontal, 8)
                .padding(.vertical, 4)
                .background(.quaternary, in: Capsule())
            }
        }
    }
}

private struct ClipNotesPopover: View {
    let initialNotes: String
    let onSave: (String) -> Void
    let onCancel: () -> Void

    @State private var draft = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Clip Notes")
                .font(.headline)
            TextEditor(text: $draft)
                .font(.body)
                .frame(height: 120)
                .overlay(RoundedRectangle(cornerRadius: 6).stroke(.quaternary, lineWidth: 1))
            HStack {
                Spacer()
                Button("Cancel") { onCancel() }
                Button("Save") { onSave(draft) }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(14)
        .frame(width: 340)
        .onAppear {
            draft = initialNotes
        }
    }
}

// MARK: - Inspector

/// Right-hand details pane: preview, primary actions, editable metadata and file facts for the
/// clip selected in the grid or list. Mirrors the Windows Library's details pane.
private struct ClipInspectorView: View {
    @ObservedObject var viewModel: ClipsViewModel
    @ObservedObject var copyFeedback: CopyFeedback
    let item: ClipItem?
    let onEditMedia: (ClipItem) -> Void
    let onReveal: (ClipItem) -> Void
    let onCopy: (ClipItem, ClipCopySource) -> Void
    let onDelete: (ClipItem) -> Void
    let onCopyUploadLink: (ClipItem, ClipCopySource) -> Void

    @State private var draftTitle = ""
    @State private var draftTagInput = ""
    @State private var draftTagList: [String] = []
    @State private var draftNotes = ""
    @State private var draftCollection = ""
    @State private var previewImage: NSImage?
    @State private var player: AVPlayer?
    @State private var pixelSize: CGSize?
    @State private var duration: Double?

    private static let dateFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateStyle = .medium
        formatter.timeStyle = .short
        return formatter
    }()

    private static let durationFormatter: DateComponentsFormatter = {
        let formatter = DateComponentsFormatter()
        formatter.allowedUnits = [.minute, .second]
        formatter.zeroFormattingBehavior = .pad
        return formatter
    }()

    var body: some View {
        Group {
            if let item {
                inspector(for: item)
            } else {
                placeholder
            }
        }
        .onChange(of: item?.id, initial: true) { _, _ in
            resetDrafts()
        }
        .task(id: item?.id) {
            await loadPreview()
        }
        .onDisappear {
            player?.pause()
        }
    }

    // MARK: Placeholder

    private var placeholder: some View {
        VStack(spacing: 10) {
            Image(systemName: "sidebar.trailing")
                .font(.system(size: 34))
                .foregroundStyle(.tertiary)
            Text("Select a clip to preview it")
                .font(.headline)
                .foregroundStyle(.secondary)
            Text("Edit its name, tags, notes and collection here.")
                .font(.caption)
                .foregroundStyle(.tertiary)
                .multilineTextAlignment(.center)
        }
        .padding(24)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .accessibilityElement(children: .combine)
    }

    // MARK: Inspector

    private func inspector(for item: ClipItem) -> some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                preview(for: item)
                primaryActions(for: item)
                secondaryActions(for: item)
                metadataEditor(for: item)
                if let link = viewModel.uploadLink(for: item) {
                    uploadLinkSection(link, item: item)
                }
                fileFacts(for: item)
            }
            .padding(16)
        }
        .accessibilityLabel("Clip details")
    }

    @ViewBuilder
    private func preview(for item: ClipItem) -> some View {
        ZStack {
            RoundedRectangle(cornerRadius: 10)
                .fill(.quaternary)

            if item.type == .video, let player {
                VideoPlayer(player: player)
                    .clipShape(RoundedRectangle(cornerRadius: 10))
                    .accessibilityLabel("Video preview")
            } else if let previewImage {
                Image(nsImage: previewImage)
                    .resizable()
                    .scaledToFit()
                    .clipShape(RoundedRectangle(cornerRadius: 10))
                    .accessibilityLabel("\(item.typeLabel) preview")
            } else if let thumbnail = viewModel.thumbnails[item.id] {
                Image(nsImage: thumbnail)
                    .resizable()
                    .scaledToFit()
                    .clipShape(RoundedRectangle(cornerRadius: 10))
                    .accessibilityLabel("\(item.typeLabel) preview")
            } else {
                Image(systemName: item.typeIcon)
                    .font(.system(size: 32))
                    .foregroundStyle(.secondary)
            }
        }
        .frame(maxWidth: .infinity)
        .frame(height: 180)
        .overlay(alignment: .topLeading) {
            Text(item.typeLabel)
                .font(.caption2.weight(.semibold))
                .padding(.horizontal, 6)
                .padding(.vertical, 2)
                .background(.ultraThinMaterial, in: Capsule())
                .padding(8)
        }
    }

    private func primaryActions(for item: ClipItem) -> some View {
        HStack(spacing: 8) {
            inspectorActionButton(
                item.type == .screenshot ? "Edit" : "Trim",
                systemImage: item.type == .screenshot ? "slider.horizontal.3" : "scissors",
                prominent: true
            ) { onEditMedia(item) }
            inspectorActionButton(
                "Copy",
                systemImage: "doc.on.doc",
                isCopied: copyFeedback.isCopied(.clip, item, from: .inspector)
            ) { onCopy(item, .inspector) }
            ShareLink(item: item.url) {
                VStack(spacing: 4) {
                    Image(systemName: "square.and.arrow.up")
                        .font(.callout.weight(.semibold))
                    Text("Share")
                        .font(.caption2)
                }
                .frame(maxWidth: .infinity)
                .padding(.vertical, 6)
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
            .help("Share this clip")
            inspectorActionButton("Show", systemImage: "folder") { onReveal(item) }
        }
    }

    private func secondaryActions(for item: ClipItem) -> some View {
        HStack(spacing: 8) {
            Button {
                viewModel.toggleFavorite(item)
            } label: {
                Label("Favorite", systemImage: viewModel.isFavorite(item) ? "star.fill" : "star")
                    .foregroundStyle(viewModel.isFavorite(item) ? .yellow : .primary)
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
            .help(viewModel.isFavorite(item) ? "Remove from favorites" : "Add to favorites")
            .accessibilityLabel(viewModel.isFavorite(item) ? "Remove favorite" : "Add favorite")

            if viewModel.studioProjectID(for: item) != nil {
                Button {
                    viewModel.openInStudio(item)
                } label: {
                    Label("Studio", systemImage: "square.stack.3d.up")
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .help("Open the Studio project this video was exported from")
                .accessibilityLabel("Open in Studio")
            }

            Menu {
                if viewModel.uploadLink(for: item) != nil {
                    Button("Copy Upload Link") { onCopyUploadLink(item, .menu) }
                    Divider()
                }
                Button("Delete…", role: .destructive) { onDelete(item) }
                    .help("Move to Trash (⌘⌫)")
            } label: {
                Label("More", systemImage: "ellipsis.circle")
            }
            .menuStyle(.button)
            .buttonStyle(.bordered)
            .controlSize(.small)
            .fixedSize()
            .help("More actions")

            Spacer()
        }
    }

    private func metadataEditor(for item: ClipItem) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            LabeledContent("Name") {
                TextField(item.url.lastPathComponent, text: $draftTitle)
                    .textFieldStyle(.roundedBorder)
                    .accessibilityLabel("Clip name")
            }
            .labeledContentStyle(.inspectorField)

            VStack(alignment: .leading, spacing: 6) {
                Text("Tags")
                    .font(.caption)
                    .foregroundStyle(.secondary)

                if !draftTagList.isEmpty {
                    FlowTagWrap(tags: draftTagList) { tag in
                        draftTagList.removeAll { $0 == tag }
                    }
                }

                HStack(spacing: 8) {
                    TextField("Add a tag", text: $draftTagInput)
                        .textFieldStyle(.roundedBorder)
                        .onSubmit {
                            addDraftTag(draftTagInput)
                            draftTagInput = ""
                        }
                        .accessibilityLabel("Add tag")
                    Button("Add") {
                        addDraftTag(draftTagInput)
                        draftTagInput = ""
                    }
                    .disabled(draftTagInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }

                if !normalizedTagSuggestions.isEmpty {
                    ScrollView(.horizontal, showsIndicators: false) {
                        HStack(spacing: 6) {
                            ForEach(normalizedTagSuggestions, id: \.self) { suggestion in
                                Button {
                                    toggleDraftTag(suggestion)
                                } label: {
                                    Text(suggestion)
                                        .font(.caption2)
                                        .padding(.horizontal, 8)
                                        .padding(.vertical, 3)
                                        .background(
                                            draftTagList.contains(suggestion) ? Color.accentColor.opacity(0.24) : Color.secondary.opacity(0.14),
                                            in: Capsule()
                                        )
                                }
                                .buttonStyle(.plain)
                                .foregroundStyle(draftTagList.contains(suggestion) ? Color.accentColor : .primary)
                                .accessibilityLabel("\(draftTagList.contains(suggestion) ? "Remove" : "Add") tag \(suggestion)")
                            }
                        }
                    }
                }
            }

            VStack(alignment: .leading, spacing: 6) {
                Text("Collection")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                TextField("None", text: $draftCollection)
                    .textFieldStyle(.roundedBorder)
                    .accessibilityLabel("Collection")
                if !normalizedCollectionSuggestions.isEmpty {
                    ScrollView(.horizontal, showsIndicators: false) {
                        HStack(spacing: 6) {
                            ForEach(normalizedCollectionSuggestions, id: \.self) { suggestion in
                                Button(suggestion) { draftCollection = suggestion }
                                    .buttonStyle(.plain)
                                    .font(.caption2)
                                    .padding(.horizontal, 8)
                                    .padding(.vertical, 3)
                                    .background(
                                        trimmedDraftCollection == suggestion ? Color.accentColor.opacity(0.24) : Color.secondary.opacity(0.14),
                                        in: Capsule()
                                    )
                                    .foregroundStyle(trimmedDraftCollection == suggestion ? Color.accentColor : .primary)
                            }
                        }
                    }
                }
            }

            VStack(alignment: .leading, spacing: 6) {
                Text("Notes")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                TextEditor(text: $draftNotes)
                    .font(.body)
                    .frame(minHeight: 72)
                    .scrollContentBackground(.hidden)
                    .padding(4)
                    .background(.background.opacity(0.6), in: RoundedRectangle(cornerRadius: 6))
                    .overlay(RoundedRectangle(cornerRadius: 6).stroke(.quaternary, lineWidth: 1))
                    .accessibilityLabel("Notes")
            }

            HStack {
                Spacer()
                Button("Revert") { resetDrafts() }
                    .disabled(!isDirty(item))
                Button("Save") { save(item) }
                    .keyboardShortcut(.defaultAction)
                    .disabled(!isDirty(item))
            }
        }
    }

    private func uploadLinkSection(_ link: String, item: ClipItem) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("Upload link")
                .font(.caption)
                .foregroundStyle(.secondary)
            HStack(spacing: 6) {
                Text(link)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .textSelection(.enabled)
                Spacer(minLength: 0)
                Button { onCopyUploadLink(item, .inspector) } label: {
                    CopyFeedbackIcon(systemImage: "link", isCopied: copyFeedback.isCopied(.link, item, from: .inspector))
                }
                .buttonStyle(.borderless)
                .help("Copy link")
                .accessibilityLabel("Copy upload link")
                if let url = URL(string: link) {
                    Link(destination: url) {
                        Image(systemName: "arrow.up.right.square")
                    }
                    .help("Open link")
                    .accessibilityLabel("Open upload link")
                }
            }
        }
    }

    private func fileFacts(for item: ClipItem) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("File")
                .font(.caption)
                .foregroundStyle(.secondary)
            Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 4) {
                factRow("Type", item.typeLabel)
                factRow("Captured", Self.dateFormatter.string(from: item.date))
                factRow("Size", item.formattedSize)
                if let pixelSize {
                    factRow("Dimensions", "\(Int(pixelSize.width)) × \(Int(pixelSize.height))")
                }
                if let duration, duration > 0 {
                    factRow("Duration", Self.durationFormatter.string(from: duration) ?? "")
                }
                GridRow(alignment: .top) {
                    Text("Location")
                        .foregroundStyle(.secondary)
                    Text(item.url.path)
                        .textSelection(.enabled)
                        .lineLimit(3)
                        .truncationMode(.middle)
                }
            }
            .font(.caption)
        }
    }

    private func factRow(_ label: String, _ value: String) -> some View {
        GridRow {
            Text(label)
                .foregroundStyle(.secondary)
            Text(value)
                .textSelection(.enabled)
        }
    }

    private func inspectorActionButton(
        _ title: String,
        systemImage: String,
        prominent: Bool = false,
        isCopied: Bool? = nil,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            VStack(spacing: 4) {
                Group {
                    if let isCopied {
                        CopyFeedbackIcon(systemImage: systemImage, isCopied: isCopied, tintsCheckmark: false)
                    } else {
                        Image(systemName: systemImage)
                    }
                }
                .font(.callout.weight(.semibold))
                Group {
                    if let isCopied {
                        CopyFeedbackText(verbatim: title, isCopied: isCopied)
                    } else {
                        Text(title)
                    }
                }
                .font(.caption2)
                .lineLimit(1)
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 6)
        }
        .buttonStyle(.bordered)
        .tint(prominent ? Color.accentColor : nil)
        .controlSize(.small)
        .help(title)
    }

    // MARK: Drafts

    private func resetDrafts() {
        guard let item else {
            draftTitle = ""
            draftTagList = []
            draftNotes = ""
            draftCollection = ""
            draftTagInput = ""
            return
        }
        draftTitle = viewModel.displayName(for: item)
        draftTagList = viewModel.tags(for: item)
        draftNotes = viewModel.note(for: item)
        draftCollection = viewModel.collection(for: item)
        draftTagInput = ""
    }

    private func isDirty(_ item: ClipItem) -> Bool {
        draftTitle.trimmingCharacters(in: .whitespacesAndNewlines) != viewModel.displayName(for: item)
            || draftTagList != viewModel.tags(for: item)
            || draftNotes != viewModel.note(for: item)
            || trimmedDraftCollection != viewModel.collection(for: item)
    }

    private func save(_ item: ClipItem) {
        let name = draftTitle.trimmingCharacters(in: .whitespacesAndNewlines)
        // Typing the file name back means "no custom name".
        viewModel.setDisplayName(item, name: name == item.url.lastPathComponent ? "" : name)
        viewModel.setTags(item, tags: draftTagList)
        viewModel.setNotes(item, notes: draftNotes)
        viewModel.setCollection(item, collection: trimmedDraftCollection)
        resetDrafts()
    }

    private var trimmedDraftCollection: String {
        draftCollection.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private func addDraftTag(_ rawTag: String) {
        let normalized = rawTag.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !normalized.isEmpty else { return }
        if !draftTagList.contains(normalized) {
            draftTagList.append(normalized)
        }
    }

    private func toggleDraftTag(_ tag: String) {
        if draftTagList.contains(tag) {
            draftTagList.removeAll { $0 == tag }
        } else {
            draftTagList.append(tag)
        }
    }

    private var normalizedTagSuggestions: [String] {
        viewModel.availableTags
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() }
            .filter { !$0.isEmpty }
            .reduce(into: [String]()) { acc, tag in
                if !acc.contains(tag) { acc.append(tag) }
            }
            .sorted()
    }

    private var normalizedCollectionSuggestions: [String] {
        viewModel.availableCollections
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
            .reduce(into: [String]()) { acc, value in
                if !acc.contains(value) { acc.append(value) }
            }
            .sorted()
    }

    // MARK: Preview + file facts

    @MainActor
    private func loadPreview() async {
        player?.pause()
        player = nil
        previewImage = nil
        pixelSize = nil
        duration = nil

        guard let item else { return }
        let url = item.url

        switch item.type {
        case .video:
            let asset = AVURLAsset(url: url)
            let newPlayer = AVPlayer(playerItem: AVPlayerItem(asset: asset))
            newPlayer.actionAtItemEnd = .pause
            player = newPlayer
            if let loadedDuration = try? await asset.load(.duration) {
                duration = CMTimeGetSeconds(loadedDuration)
            }
            if let track = (try? await asset.loadTracks(withMediaType: .video))?.first,
               let size = try? await track.load(.naturalSize),
               let transform = try? await track.load(.preferredTransform) {
                let transformed = size.applying(transform)
                pixelSize = CGSize(width: abs(transformed.width), height: abs(transformed.height))
            }
        case .screenshot, .gif:
            let result = await Task.detached(priority: .userInitiated) { () -> (NSImage?, CGSize?) in
                guard let source = CGImageSourceCreateWithURL(url as CFURL, nil) else { return (nil, nil) }
                var size: CGSize?
                if let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
                   let width = properties[kCGImagePropertyPixelWidth] as? CGFloat,
                   let height = properties[kCGImagePropertyPixelHeight] as? CGFloat {
                    size = CGSize(width: width, height: height)
                }
                let options: [CFString: Any] = [
                    kCGImageSourceCreateThumbnailFromImageAlways: true,
                    kCGImageSourceCreateThumbnailWithTransform: true,
                    kCGImageSourceThumbnailMaxPixelSize: 1200,
                ]
                guard let cgImage = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else {
                    return (nil, size)
                }
                return (NSImage(cgImage: cgImage, size: NSSize(width: cgImage.width, height: cgImage.height)), size)
            }.value
            guard !Task.isCancelled, self.item?.id == item.id else { return }
            previewImage = result.0
            pixelSize = result.1
        }
    }
}

/// Compact "label above field" layout used by the inspector's name field.
private struct InspectorFieldLabeledContentStyle: LabeledContentStyle {
    func makeBody(configuration: Configuration) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            configuration.label
                .font(.caption)
                .foregroundStyle(.secondary)
            configuration.content
        }
    }
}

private extension LabeledContentStyle where Self == InspectorFieldLabeledContentStyle {
    static var inspectorField: InspectorFieldLabeledContentStyle { InspectorFieldLabeledContentStyle() }
}

private struct ClipCollectionPopover: View {
    let initialCollection: String
    let suggestions: [String]
    let onSave: (String) -> Void
    let onCancel: () -> Void

    @State private var draft = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Set Collection")
                .font(.headline)
            TextField("Collection name", text: $draft)
                .textFieldStyle(.roundedBorder)

            if !suggestions.isEmpty {
                Text("Existing")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                ScrollView {
                    VStack(alignment: .leading, spacing: 4) {
                        ForEach(suggestions, id: \.self) { suggestion in
                            Button(suggestion) {
                                draft = suggestion
                            }
                            .buttonStyle(.plain)
                            .frame(maxWidth: .infinity, alignment: .leading)
                        }
                    }
                }
                .frame(height: 80)
            }

            HStack {
                Spacer()
                Button("Clear") { onSave("") }
                Button("Cancel") { onCancel() }
                Button("Save") { onSave(draft) }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(14)
        .frame(width: 320)
        .onAppear {
            draft = initialCollection
        }
    }
}

private struct ClipManagerSettingsView: View {
    @ObservedObject private var settings = CaptureSettings.shared
    @Environment(\.dismiss) private var dismiss
    let onRunArchiveNow: () -> Void

    private let refreshIntervals = [0, 15, 30, 60, 120, 300]

    var body: some View {
        VStack(spacing: 0) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Clips Library Settings")
                    .font(.title3.weight(.semibold))
                Text("Configure Clips Library behavior.")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 16)
            .padding(.top, 14)
            .padding(.bottom, 6)

            Form {
                Section("Display") {
                    Toggle("Show auto-tags in clips", isOn: $settings.clipsManagerShowAutoTags)
                    Toggle("Show notes preview in clips", isOn: $settings.clipsManagerShowNotesPreview)
                    Toggle("Show quick action buttons in list view", isOn: $settings.clipsManagerShowQuickActions)
                    Toggle("Use compact list density", isOn: $settings.clipsManagerCompactListDensity)
                }

                Section("Behavior") {
                    Toggle("Always confirm delete", isOn: $settings.clipsManagerConfirmDelete)
                    Toggle("Row tap selects in selection mode", isOn: $settings.clipsManagerSelectionRowTapSelects)
                    Toggle("Ignore non-TinyClips files", isOn: $settings.clipsManagerIgnoreNonTinyClipsFiles)
                }

                Section("Defaults") {
                    Toggle("Remember last used manager settings", isOn: $settings.clipsManagerRememberLastState)

                    Picker("Default view", selection: $settings.clipsManagerDefaultViewMode) {
                        Text("Grid").tag("grid")
                        Text("List").tag("list")
                    }
                    .disabled(settings.clipsManagerRememberLastState)

                    Picker("Default sort", selection: $settings.clipsManagerDefaultSortOption) {
                        ForEach(ClipsViewModel.SortOption.allCases, id: \.self) { option in
                            Text(option.rawValue).tag(option.rawValue)
                        }
                    }
                    .disabled(settings.clipsManagerRememberLastState)

                    Picker("Default type filter", selection: $settings.clipsManagerDefaultFilterType) {
                        ForEach(ClipsViewModel.FilterType.allCases, id: \.self) { option in
                            Text(option.rawValue).tag(option.rawValue)
                        }
                    }
                    .disabled(settings.clipsManagerRememberLastState)

                    Picker("Default date filter", selection: $settings.clipsManagerDefaultDateFilter) {
                        ForEach(ClipsViewModel.DateFilter.allCases, id: \.self) { option in
                            Text(option.rawValue).tag(option.rawValue)
                        }
                    }
                    .disabled(settings.clipsManagerRememberLastState)
                }

                Section("Automation") {
                    Picker("Auto-refresh interval", selection: $settings.clipsManagerAutoRefreshSeconds) {
                        ForEach(refreshIntervals, id: \.self) { seconds in
                            Text(refreshIntervalLabel(seconds)).tag(seconds)
                        }
                    }

                    Toggle("Archive old clips automatically", isOn: $settings.clipsManagerArchiveOldClips)
                    if settings.clipsManagerArchiveOldClips {
                        Stepper(value: $settings.clipsManagerArchiveAfterDays, in: 1...365) {
                            Text("Archive clips older than \(settings.clipsManagerArchiveAfterDays) day(s)")
                        }
                        Button("Archive Now") {
                            onRunArchiveNow()
                        }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                    }
                }
            }
            .formStyle(.grouped)
            .frame(maxWidth: .infinity, maxHeight: .infinity)

            Divider()

            HStack {
                Spacer()
                Button("Done") {
                    dismiss()
                }
                .keyboardShortcut(.defaultAction)
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
            .background(.bar)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private func refreshIntervalLabel(_ seconds: Int) -> String {
        if seconds == 0 { return "Off" }
        return "\(seconds) seconds"
    }

}
